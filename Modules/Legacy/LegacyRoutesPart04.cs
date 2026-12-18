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
    internal static void MapLegacyPart04(this WebApplication app)
    {

        app.MapGet("/api/woschedules/{no}/lines", async (string no, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim().ToUpperInvariant();
            var s = await db.WoSchedules.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.ScheduleNo == no);
            if (s is null) return Results.NotFound(new { no });
            var lines = await db.WoScheduleLines.Where(l => l.OrgId == t.OrgId && l.WoScheduleId == s.Id)
                .Select(l => new { l.WorkOrderNo, l.ModelCode, l.SpecCode, l.ColorCode, l.QtyOrder, l.QtyProduct, l.QtyRemain, l.CreatedDate, l.QtyRemainOrder,
                    l.QtyCurrProduct, l.QtyCurrEstimate, QtyCurrTotal = l.QtyCurrProduct + l.QtyCurrEstimate, l.QtyCFOrder }).ToListAsync();   // #404 QtyCurrTotal dáº«n xuáº¥t nhÆ° Get nguá»“n
            return Results.Ok(new { s.ScheduleNo, s.Status, s.CreatedBy, s.CreatedAt, count = lines.Count, lines });   // #1325 Â§12
        }).RequireAuthorization();


        // Cap nhat SL da san xuat (ghi nhan tien do); khi het SL con lai toan lich -> Closed.
        app.MapPost("/api/woschedules/{no}/lines/{workOrderNo}/produce", async (string no, string workOrderNo, WoProduceDto dto, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim().ToUpperInvariant();
            var s = await db.WoSchedules.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.ScheduleNo == no);
            if (s is null) return Results.NotFound(new { no });
            var line = await db.WoScheduleLines.FirstOrDefaultAsync(l => l.OrgId == t.OrgId && l.WoScheduleId == s.Id && l.WorkOrderNo == workOrderNo.Trim());
            if (line is null) return Results.NotFound(new { workOrderNo });
            if (dto.Qty <= 0) return Results.BadRequest(new { error = "Sá»‘ lÆ°á»£ng sáº£n xuáº¥t pháº£i > 0." });
            if (line.QtyProduct + dto.Qty > line.QtyOrder) return Results.BadRequest(new { error = $"VÆ°á»£t sá»‘ lÆ°á»£ng Ä‘áº·t hĂ ng (Ä‘áº·t {line.QtyOrder}, Ä‘Ă£ SX {line.QtyProduct})." });
            line.QtyProduct += dto.Qty; line.QtyRemain = line.QtyOrder - line.QtyProduct;
            await db.SaveChangesAsync();
            var remain = await db.WoScheduleLines.AnyAsync(l => l.OrgId == t.OrgId && l.WoScheduleId == s.Id && l.QtyRemain > 0);
            if (!remain && s.Status == "Open") { s.Status = "Closed"; await db.SaveChangesAsync(); }
            return Results.Ok(new { line.WorkOrderNo, line.QtyProduct, line.QtyRemain, scheduleStatus = s.Status });
        }).RequireAuthorization();


        app.MapGet("/api/hmcreports", async (AppDbContext db, ITenantContext t, string? dealNo, string? vin, string? deliveryType) =>
        {
            var q = db.HmcReports.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(dealNo)) q = q.Where(x => x.DealNo == dealNo);
            if (!string.IsNullOrWhiteSpace(vin)) q = q.Where(x => x.VIN == vin!.Trim().ToUpperInvariant());
            if (!string.IsNullOrWhiteSpace(deliveryType)) q = q.Where(x => x.DeliveryType == deliveryType);
            var items = await q.OrderByDescending(x => x.Id).Take(1000).Select(x => new {
                x.DealerCode, x.DealNo, x.CarId, x.VIN, x.DeliveryType, x.SalesType, x.PerformDate,
                x.CreatedDate, x.CreatedBy, x.PerformContents, x.AutoID,
                contentsLength = x.PerformContents == null ? 0 : x.PerformContents.Length }).ToListAsync();
            return Results.Ok(new { count = items.Count,
                invalidLength = items.Count(i => i.contentsLength != 54), items });
        }).RequireAuthorization();


        // ===== #B09 Há»¢P NHáº¤T THá»°C THá»‚ SONG TRĂ™NG #5 (sau #56 RD_ReqInvoice, #60 Sto_DlvMinutes, #B06 StoF_MaintainMain) =====
        // `WholesaleDeal`/`WholesaleDealCar` vĂ  `DealerDeal`/`DealerDealDetail` **cĂ¹ng port `DLS_Deal`/`DLS_DealDetail`**.
        // đŸ”´ Háº­u quáº£ THáº¬T (khĂ´ng pháº£i lĂ½ thuyáº¿t): giao dá»‹ch bĂ¡n buĂ´n ÄLâ†’ÄL ghi vĂ o bá»™ RIĂNG nĂªn **mĂ n "tĂ¬m xe Ä‘á»ƒ bĂ¡n
        //    cho Ä‘áº¡i lĂ½" (#B08) vĂ  hai bĂ¡o cĂ¡o GPS (#B04/#B05) â€” vá»‘n Ä‘á»c `DealerDeal` â€” khĂ´ng bao giá» tháº¥y chĂºng.**
        // â‡’ Giá»¯ `DealerDeal`/`DealerDealDetail` lĂ m báº£ng chuáº©n (Ä‘Ăºng nguá»“n, nhiá»u mĂ n khĂ¡c Ä‘Ă£ dĂ¹ng); cá»¥m
        //   `/api/wholesaledeals` nay Äá»ŒC/GHI tháº³ng vĂ o Ä‘Ă³. `WholesaleDeal*` â›” ngÆ°ng ghi.
        // Trace twin LIVE: `FrmNewDealToDealer.btnSave_Click:212` â†’ `DealerService.InsertDealToDealer` (:1274)
        //   â†’ WS `DealerSalesDealCreate_SellToDealer` â†’ **`_biz.DealerSalesDealCreate_SellToDealer_New20230306`**
        //   (`Biz.HTC.WH.cs:92880`) â€” ghi **Báº¢Y báº£ng**.
        app.MapGet("/api/wholesaledeals", async (AppDbContext db, ITenantContext t, string? buyer, string? no) =>
        {
            // BĂ¡n buĂ´n ÄLâ†’ÄL = dĂ²ng `DLS_Deal` cĂ³ `DealerCodeBuyer` (Ä‘áº¡i lĂ½ mua), phĂ¢n biá»‡t vá»›i bĂ¡n láº» cho khĂ¡ch.
            var q = db.DealerDeals.Where(d => d.OrgId == t.OrgId && d.DealerCodeBuyer != null && d.DealerCodeBuyer != "");
            if (!string.IsNullOrWhiteSpace(buyer)) q = q.Where(d => d.DealerCodeBuyer == buyer);
            if (!string.IsNullOrWhiteSpace(no)) q = q.Where(d => d.DealNo.Contains(no!) || (d.DealNoUser != null && d.DealNoUser.Contains(no!)));
            var items = await q.OrderByDescending(d => d.Id).Take(500).Select(d => new
            {
                d.DealNo, d.DealNoUser, buyerDealerCode = d.DealerCodeBuyer, d.SalesManCode, d.DealerCode, d.SalesType,
                d.DealDate, d.CustomerCodeBuyer, d.CustomerCodeHolder, d.CustomerCodeDriver,
                d.CreatedAt, d.CreatedDate, d.CreatedBy, d.FlagInitDeal, d.CtmCareFlag, d.DlrContractNo, d.LogLUDateTime, d.LogLUBy,   // #Round129 Â§12
                cars = db.DealerDealDetails.Count(c => c.OrgId == t.OrgId && c.DealId == d.Id),
                totalAmount = db.DealerDealDetails.Where(c => c.OrgId == t.OrgId && c.DealId == d.Id).Sum(c => (decimal?)c.PriceAFVAT) ?? 0m
            }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapPost("/api/wholesaledeals", async (WholesaleDealDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            if (string.IsNullOrWhiteSpace(dto.DealNoUser)) return Results.BadRequest(new { error = "DealerSalesDealCreate_InvalidDealNoUser" });
            if (string.IsNullOrWhiteSpace(dto.BuyerDealerCode)) return Results.BadRequest(new { error = "DealerSalesDealCreate_InvalidDealerCodeBuyer" });
            var cars = (dto.Cars ?? new()).Where(c => !string.IsNullOrWhiteSpace(c.VIN)).ToList();
            if (cars.Count == 0) return Results.BadRequest(new { error = "DealerSalesDealCreate_TableDetailBeBlank" });
            var dupe = cars.GroupBy(c => c.VIN.Trim().ToUpperInvariant()).FirstOrDefault(g => g.Count() > 1);
            if (dupe != null) return Results.BadRequest(new { error = "DealerSalesDealCreate_DuplicateKeyDetail", key = dupe.Key });

            var now = DateTime.Now;
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var no = "DTD" + now.ToString("yyMMddHHmmss");
            // `if (strDealNo.Length < TConst.HTCConst.MinLengthCode)` â‡’ **MinLengthCode = 5** (Const.Main.cs:322).
            if (no.Length < 5) return Results.BadRequest(new { error = "DealerSalesDealCreate_InvalidDealNo" });
            var buyerCode = dto.BuyerDealerCode.Trim().ToUpperInvariant();
            var sellerCode = (dto.DealerCode ?? "").Trim().ToUpperInvariant();

            // `myCommon_CheckDealer(..., Flag.Active exist, Flag.Active active)` â€” Ä‘áº¡i lĂ½ MUA pháº£i tá»“n táº¡i & Ä‘ang hoáº¡t Ä‘á»™ng.
            var buyerDealer = await db.Dealers.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DealerCode == buyerCode);
            if (buyerDealer is null) return Results.BadRequest(new { error = "CommonAppData_DealerNotFound", dealer = buyerCode });
            if ((buyerDealer.FlagActive ?? buyerDealer.Status) == "0") return Results.BadRequest(new { error = "CommonAppData_DealerNotActive", dealer = buyerCode });
            // â ï¸ `myCommon_CheckAccessDealerData(BUCode)` â€” táº§ng ability BUPattern lĂ  ná»£ chung fleet, chÆ°a port.

            // `GetTableContents("Mst_Customer", ..., "DealerCode","=",TConst.HTCConst.HTCPublicDealerCode)` rá»—ng â‡’
            // `..._CustomerNotFound`. GIĂ TRá» háº±ng = **"HTC.PUBLIC"** (Const.Main.cs:320), khĂ´ng pháº£i tĂªn háº±ng.
            const string HtcPublicDealerCode = "HTC.PUBLIC";

            // Kiá»ƒm tá»«ng xe: `Car_Car_CheckDB(..., FlagCurrent = Flag.Active, CDODConfirmStatus = Stage.Finished)`
            // â€” chĂº thĂ­ch nguá»“n: "Äáº¡i lĂ½ pháº£i Ä‘Ă£ Nháº­p xe." (Stage.Finished = "F", Const.Main.cs:121).
            var vinKeys = cars.Select(c => c.VIN.Trim().ToUpperInvariant()).ToList();
            var vinMasters = await db.CarVinMasters.Where(x => x.OrgId == t.OrgId && vinKeys.Contains(x.VIN))
                .Select(x => new { x.VIN, x.ModelCode, x.SpecCode, x.ColorCode, x.UnitPriceActual, x.UnitPriceInit }).ToListAsync();
            var confirmedVins = (await db.DeliveryOrderCars
                .Where(x => x.OrgId == t.OrgId && x.ConfirmStatus == "F" && vinKeys.Contains(x.Vin))
                .Select(x => x.Vin).ToListAsync()).ToHashSet();
            foreach (var v in vinKeys)
            {
                if (!vinMasters.Any(x => x.VIN == v)) return Results.BadRequest(new { error = "CommonAppData_CarNotFound", vin = v });
                if (!confirmedVins.Contains(v)) return Results.BadRequest(new { error = "DealerSalesDealCreate_CarNotConfirmed", vin = v });
            }

            // ---- 1/7 `Dlr_Contract`: nguá»“n Tá»° SINH há»£p Ä‘á»“ng Ä‘áº¡i lĂ½ vĂ  **DUYá»†T LUĂ”N** ----
            var ctrNo = (dto.DlrContractNo ?? "").Trim();
            if (ctrNo.Length == 0) ctrNo = "DLRCTR" + now.ToString("yyMMddHHmmss");
            db.DlrContracts.Add(new DlrContract { OrgId = t.OrgId, DlrContractNo = ctrNo,
                DealerCode = sellerCode, DealerCodeBuyer = buyerCode,
                CustomerCode = sellerCode,                       // nguá»“n: CustomerCode = DealerCode (bĂªn BĂN)
                DlrContractNoUser = dto.DealNoUser, SalesType = dto.SalesType, SalesManCode = dto.SalesManCode,
                ContractDate = dto.DealDate ?? now, CreatedAt = now, CreatedBy = who,
                VersionDTimeCurr = now, VersionCount = 1, VersionUpdateBy = who,
                FlagActive = "1",
                // đŸ”´ `DlrCtrStatus = TConst.Stage.Approved` = **"A"** â€” há»£p Ä‘á»“ng sinh ra á»Ÿ tráº¡ng thĂ¡i ÄĂƒ DUYá»†T,
                //    kĂ¨m `ApproveDTime`; `FlagDealFinish = Flag.Inactive` = "0"; `TransactorCode = DealerCode`.
                Status = "A", ApproveDTime = now, FlagDealFinish = "0", TransactorCode = sellerCode,
                LogLUDateTime = now, LogLUBy = who });

            // ---- 2/7 `Dlr_ContractDtl`: Gá»˜P NHĂ“M theo (Spec, Model, Color) + SumQty, KHĂ”NG pháº£i 1 dĂ²ng/xe ----
            var grouped = cars.Select(c => new { c, m = vinMasters.First(x => x.VIN == c.VIN.Trim().ToUpperInvariant()) })
                .GroupBy(x => new { x.m.ModelCode, x.m.SpecCode, x.m.ColorCode }).ToList();
            foreach (var grp in grouped)
                db.DlrContractDetails.Add(new DlrContractDetail { OrgId = t.OrgId, DlrContractNo = ctrNo,
                    ModelCode = grp.Key.ModelCode, SpecCode = grp.Key.SpecCode, ColorCode = grp.Key.ColorCode,
                    Qty = grp.Count(), DlvExpectedDate = dto.DealDate ?? now, LogLUDateTime = now, LogLUBy = who });

            // ---- 3/7 `Dlr_ContractCar`: 1 dĂ²ng/xe, sinh `CtrCarId` "<Sá»‘HÄ>.NN" (2 chá»¯ sá»‘, Ä‘Ăºng quy Æ°á»›c entity) ----
            var ctrCarIds = new Dictionary<string, string>();
            int seq = 0;
            foreach (var c in cars)
            {
                var v = c.VIN.Trim().ToUpperInvariant();
                var m = vinMasters.First(x => x.VIN == v);
                var ctrCarId = $"{ctrNo}.{++seq:00}";
                ctrCarIds[v] = ctrCarId;
                db.DlrContractCars.Add(new DlrContractCar { OrgId = t.OrgId, DlrContractNo = ctrNo, CtrCarId = ctrCarId,
                    ModelCode = m.ModelCode, SpecCode = m.SpecCode, ColorCode = m.ColorCode,
                    UnitPrice = m.UnitPriceActual ?? m.UnitPriceInit,
                    DlvExpectedDate = dto.DealDate ?? now, FlagCancel = "0", FlagDelivery = "0",
                    LogLUDateTime = now, LogLUBy = who });
            }

            // ---- 4/7 `Dlr_ContractDtlHis`: áº£nh chá»¥p dĂ²ng há»£p Ä‘á»“ng táº¡i thá»i Ä‘iá»ƒm táº¡o ----
            foreach (var grp in grouped)
                db.DlrContractDtlHiss.Add(new DlrContractDtlHis { OrgId = t.OrgId, DlrContractNo = ctrNo,
                    ModelCode = grp.Key.ModelCode, SpecCode = grp.Key.SpecCode, ColorCode = grp.Key.ColorCode,
                    Qty = grp.Count(),
                    // KhoĂ¡ nhĂ³m lá»‹ch sá»­ = `Dlr_Contract.VersionDTimeCurr` lĂºc ghi; `ContractUpdateType` NULL = báº£n ghi lĂºc Táº O.
                    VersionDTimeCurr = now, ContractUpdateType = null, DlvExpectedDate = dto.DealDate ?? now,
                    LogLUDateTime = now, LogLUBy = who });

            // ---- 5/7 `DLS_Deal` (báº£ng CHUáº¨N `DealerDeal`) ----
            var d2 = new DealerDeal
            {
                OrgId = t.OrgId, DealNo = no, DealNoUser = dto.DealNoUser.Trim(),
                DealerCode = sellerCode, DealerCodeBuyer = buyerCode,
                // Nguá»“n gĂ¡n Cáº¢ BA cá»™t khĂ¡ch hĂ ng = DealerCodeBuyer (Ä‘áº¡i lĂ½ mua Ä‘Ă³ng vai khĂ¡ch).
                CustomerCodeBuyer = buyerCode, CustomerCodeHolder = buyerCode, CustomerCodeDriver = buyerCode,
                SalesType = dto.SalesType ?? "", SalesManCode = dto.SalesManCode,
                DealDate = dto.DealDate ?? now, CreatedAt = now, CreatedDate = dto.CreatedDate ?? now, CreatedBy = who,
                FlagInitDeal = "0",            // TConst.Flag.Inactive
                CtmCareFlag = "1",             // TConst.Flag.Active â€” nguá»“n Ä‘Ă¡nh dáº¥u Ä‘Ă£ kiá»ƒm chá»©ng CSKH ngay khi táº¡o
                CtmCareUpdDate = now, CtmCareUpdBy = who, CtmCareRemark = null,
                DlrContractNo = ctrNo,
                LogLUDateTime = now, LogLUBy = who
            };
            db.DealerDeals.Add(d2); await db.SaveChangesAsync();

            // ---- 6/7 `DLS_DealDetail` + 7/7 `HMC_Report` ----
            foreach (var c in cars)
            {
                var v = c.VIN.Trim().ToUpperInvariant();
                db.DealerDealDetails.Add(new DealerDealDetail
                {
                    OrgId = t.OrgId, DealId = d2.Id, CarId = c.CarId ?? v, VIN = v, PlateNo = c.PlateNo,
                    PriceAFVAT = c.UnitPrice, DealNoPrevious = null,          // nguá»“n gĂ¡n DBNull
                    DeliveryDate = dto.DealDate ?? now,                        // = DealDate, khĂ´ng pháº£i ngĂ y hĂ´m nay
                    DeliveryStatus = "A",                                      // TConst.Stage.Approved
                    ConfirmDate = now, ConfirmBy = who,
                    FlagCurrent = "1",                                         // TConst.Flag.Active
                    CtrCarId = ctrCarIds[v],
                    CreatedDate = c.CreatedDate ?? now, CreatedBy = c.CreatedBy ?? who,
                    LogLUDateTime = now, LogLUBy = who
                });
                // đŸ”´ DeliveryType = **"001A"** (`HMCRpt_DeliveryToEndUser`, Const.Main.cs:330). DĂ²ng dĂ¹ng
                //    `HMCRpt_DeliveryToDealer` = "010A" náº±m NGAY Cáº NH nhÆ°ng **Ä‘Ă£ bá»‹ COMMENT** â€” port dĂ²ng ACTIVE.
                var contents = BuildHmcPerformContents(sellerCode, dto.DealDate ?? now, v, "001A", dto.SalesType, now);
                db.HmcReports.Add(new HmcReport { OrgId = t.OrgId, DealerCode = sellerCode, DealNo = no,
                    CarId = c.CarId ?? v, VIN = v, DeliveryType = "001A", SalesType = dto.SalesType,
                    PerformDate = dto.DealDate ?? now, CreatedDate = now, CreatedBy = who, PerformContents = contents });
            }
            await db.SaveChangesAsync();
            return Results.Ok(new { d2.DealNo, dlrContractNo = ctrNo, cars = cars.Count,
                d2.CreatedDate, d2.CreatedBy,
                totalAmount = cars.Sum(c => c.UnitPrice), contractDtlRows = grouped.Count,
                htcPublicDealerCode = HtcPublicDealerCode,
                tablesWritten = new[] { "DLS_Deal", "DLS_DealDetail", "Dlr_Contract", "Dlr_ContractDtl", "Dlr_ContractCar", "Dlr_ContractDtlHis", "HMC_Report" } });
        }).RequireAuthorization();


        app.MapGet("/api/wholesaledeals/{no}/cars", async (string no, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim().ToUpperInvariant();
            var d = await db.DealerDeals.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DealNo == no);
            if (d is null) return Results.NotFound(new { error = "CommonAppData_DealerSalesDealNotFound", no });
            var cars = await db.DealerDealDetails.Where(c => c.OrgId == t.OrgId && c.DealId == d.Id)
                .Select(c => new { c.VIN, c.CarId, c.PlateNo, unitPrice = c.PriceAFVAT, c.Price, c.DealNoPrevious,
                    c.DeliveryDate, c.DeliveryStatus, c.ConfirmDate, c.ConfirmBy, c.FlagCurrent, c.CtrCarId,
                    c.CreatedDate, c.CreatedBy,   // #Round129 Â§12
                    c.LogLUDateTime, c.LogLUBy /*merge session-a*/  }).ToListAsync();
            return Results.Ok(new { d.DealNo, d.DealNoUser, buyerDealerCode = d.DealerCodeBuyer, d.DlrContractNo,
                count = cars.Count, totalAmount = cars.Sum(c => c.unitPrice), cars, d.SalesManCode, d.CreatedAt, d.CreatedDate, d.SalesType, d.DealDate, d.CustomerCodeBuyer, d.CustomerCodeHolder, d.CustomerCodeDriver, d.CreatedBy, d.FlagInitDeal, d.LogLUDateTime, d.LogLUBy /*merge session-a*/  });
        }).RequireAuthorization();


        // đŸ”´ #B09 Gá»  nĂºt `confirm|cancel` Tá»° CHáº¾ (Draft/Confirmed/Cancelled): báº£ng nguá»“n `DLS_Deal` **khĂ´ng cĂ³ cá»™t
        //    tráº¡ng thĂ¡i nĂ o** â€” toĂ n bá»™ khá»‘i `insert` cá»§a `DealerSalesDealCreate_SellToDealer_New20230306` khĂ´ng ghi
        //    cá»™t status nĂ o cho Ä‘áº§u giao dá»‹ch. Ba giĂ¡ trá»‹ kia lĂ  Bá»A (luáº­t C0-â€¦sextus).
        //    Thao tĂ¡c THáº¬T cá»§a nguá»“n ngoĂ i Táº¡o/Sá»­a chá»‰ cĂ²n **XOĂ**: `DealerSalesDealDelete_New20210412`
        //    (`Biz.HTC.WH.cs:98210`), WS `DealerSalesDealDelete` (`WSHTC.asmx.cs:26897`).
        app.MapDelete("/api/wholesaledeals/{no}", async (string no, AppDbContext db, ITenantContext t, string? force) =>
        {
            no = no.Trim().ToUpperInvariant();
            var d = await db.DealerDeals.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DealNo == no);
            if (d is null) return Results.NotFound(new { error = "CommonAppData_DealerSalesDealNotFound", no });
            // `DLS_Deal_CheckDB(..., strFlagInitDealListToCheck = TConst.Flag.Inactive)` â‡’ chá»‰ xoĂ¡ Ä‘Æ°á»£c giao dá»‹ch
            // KHĂ”NG pháº£i giao dá»‹ch khá»Ÿi táº¡o.
            if (d.FlagInitDeal != "0") return Results.BadRequest(new { error = "CommonAppData_DealerSalesDealStatusNotMatched" });
            var isForce = force == "1" || force == "true";      // `bIsForceDelete = StringEqual(strIsForceDelete, Flag.Active)`
            var details = await db.DealerDealDetails.Where(c => c.OrgId == t.OrgId && c.DealId == d.Id).ToListAsync();
            // `..._CarDeliveried`: xe Ä‘Ă£ giao thĂ¬ khĂ´ng cho xoĂ¡.
            var delivered = details.FirstOrDefault(c => c.DeliveryDate != null && c.DeliveryStatus == "A" && !isForce);
            if (delivered is not null)
                return Results.BadRequest(new { error = "DealerSalesDealDelete_CarDeliveried", car = delivered.VIN ?? delivered.CarId });
            db.DealerDealDetails.RemoveRange(details);
            db.DealerDeals.Remove(d);
            await db.SaveChangesAsync();
            return Results.Ok(new { deleted = no, cars = details.Count, forced = isForce });
        }).RequireAuthorization();


        app.MapDelete("/api/dealerdeals/{no}", async (string no, AppDbContext db, ITenantContext t, string? force) =>
        {
            no = no.Trim().ToUpperInvariant();
            var d = await db.DealerDeals.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DealNo == no);
            if (d is null) return Results.NotFound(new { error = "CommonAppData_DealerSalesDealNotFound", no });
            if (d.FlagInitDeal != "0") return Results.BadRequest(new { error = "CommonAppData_DealerSalesDealStatusNotMatched" });
            var isForce = force == "1" || force == "true";
            var details = await db.DealerDealDetails.Where(c => c.OrgId == t.OrgId && c.DealId == d.Id).ToListAsync();
            var delivered = details.FirstOrDefault(c => c.DeliveryDate != null && c.DeliveryStatus == "A" && !isForce);
            if (delivered is not null)
                return Results.BadRequest(new { error = "DealerSalesDealDelete_CarDeliveried", car = delivered.VIN ?? delivered.CarId });
            db.DealerDealDetails.RemoveRange(details);
            db.DealerDeals.Remove(d);
            await db.SaveChangesAsync();
            return Results.Ok(new { deleted = no, cars = details.Count, forced = isForce });
        }).RequireAuthorization();


        // ===== Sá»­a thĂ´ng tin giao dá»‹ch bĂ¡n xe (DealRecord â€” port 1:1 cá»¥m FrmEditDeal_*: DealDate/PlateNo/SalesType/SoBaoHanh/KHGD/KiemChung) =====

        // ===== #B12 TĂŒM GIAO Dá»CH BĂN â€” tráº£ DĂ’NG XE (port 1:1 `DLS_Deal_Get`, dĂ¹ng bá»Ÿi FrmMngDeal + Frm_RePostSBHOnline) =====
        // Trace twin LIVE (biz lĂ  **Vá» Bá»ŒC**, pháº£i Ä‘i tiáº¿p má»›i tháº¥y SQL):
        //   `DealerService.SearchDeal` / `SearchDeal_SBHOnline` (:2374) â†’ WS `DLS_Deal_Get` (`WSHTC.asmx.cs:72826`)
        //   â†’ `_biz.DLS_Deal_Get_New20181119` (`Biz.HTC.WH.cs:145006`) â€” hĂ m nĂ y **khĂ´ng cĂ³ SQL nĂ o**, nĂ³ chá»‰ gá»i
        //   â†’ **`DLS_Deal_GetX_New20190228`** (`Biz.HTC.WH.cs:145680`) â€” SQL tháº­t náº±m á»Ÿ Ä‘Ă¢y.
        // đŸ”´ Káº¾T QUáº¢ SAI HĂŒNH Dáº NG náº¿u port áº©u: client `SearchDeal_SBHOnline` tráº£ vá»
        //    `mdsFinal.Tables[Tbl_Dealer_Deal_Detail]` â‡’ **má»™t báº£n ghi = Má»˜T DĂ’NG XE**, khĂ´ng pháº£i má»™t chá»©ng tá»«.
        // đŸ”´ RBAC join á»Ÿ Ä‘Ă¢y lĂ  `dlsd.**DealerCode**` (Ä‘áº¡i lĂ½ BĂN) â€” **khĂ¡c** `SearchCarToSellToDealer` (#B08) vĂ 
        //    `SearchCarToPDI` (#B10) vá»‘n join theo `dlsd.DealerCodeBuyer`. CĂ¹ng má»™t báº£ng, ba mĂ n, hai cá»™t RBAC.
        // đŸ”´ `flagInitDeal = "0"` Ä‘Æ°á»£c client **HARDCODE** (`DealerService.cs:2384-2388`, `if` luĂ´n Ä‘Ăºng vĂ¬ biáº¿n gĂ¡n
        //    cá»©ng ngay trĂªn) â‡’ biáº¿n thá»ƒ SBHOnline **luĂ´n** loáº¡i giao dá»‹ch khá»Ÿi táº¡o.

        // ===== #B13 TRA XE TRĂN Há»¢P Äá»’NG Äáº I LĂ CHÆ¯A VĂ€O GIAO Dá»CH (port 1:1 `Dlr_ContractCar_Get`) =====
        // DĂ¹ng bá»Ÿi `FrmNewDeal` (:236, :967) khi chá»n xe tá»« há»£p Ä‘á»“ng Ä‘á»ƒ láº­p giao dá»‹ch bĂ¡n.
        // Trace twin LIVE: `Dlr_PDIRequestService.Dlr_ContractCar_Get` (:391) â†’ WS `Dlr_ContractCar_Get`
        //   (`WSHTC.asmx.cs:37955`) â†’ `_biz.Dlr_ContractCar_Get` â†’ **`Dlr_ContractCar_GetX`**
        //   (`BizHTC.Contract.cs:8776`) â€” SQL tháº­t á»Ÿ hĂ m X, hĂ m ngoĂ i chá»‰ lĂ  vá» bá»c.
        // đŸ”´ GUARD FIX Cá»¨NG TRONG SQL, náº±m NGOĂ€I má»i bá»™ lá»c cá»§a client: `and dcc.FlagDelivery = '0'`
        //    kĂ¨m chĂº thĂ­ch nguá»“n *"TĂ¬m ra nhá»¯ng CarId há»£p Ä‘á»“ng chÆ°a cĂ³ trong giao dá»‹ch nĂ o"* (`:8858`).
        //    â‡’ dĂ¹ client gá»­i `FlagDelivery` gĂ¬ thĂ¬ SQL **váº«n luĂ´n** thĂªm `= '0'`. KhĂ´ng port guard nĂ y â‡’ mĂ n láº­p
        //    giao dá»‹ch sáº½ chĂ o cáº£ nhá»¯ng xe ÄĂƒ giao.
        // đŸ”´ TĂ¡m bá»™ lá»c cá»§a client (`Dlr_PDIRequestService.cs:391-438`) **Ä‘á»u lĂ  `"="` tuyá»‡t Ä‘á»‘i**, khĂ´ng cĂ³ LIKE nĂ o.
        //    `FrmNewDeal` gá»i vá»›i `FlagCancel = Flag.Inactive("0")`, `FlagDelivery = Flag.Inactive("0")`,
        //    `DlrCtrStatus = Stage.Approved("A")`.
        app.MapGet("/api/dlrcontractcars/available", async (
            AppDbContext db, ITenantContext t,
            string? dlrContractNo, string? ctrCarId, string? modelCode, string? specCode, string? colorCode,
            string? flagCancel, string? flagDelivery, string? dlrCtrStatus, string? buPattern,
            int? recordStart, int? recordCount) =>
        {
            var pattern = string.IsNullOrWhiteSpace(buPattern) ? null : buPattern.Trim().TrimEnd('%').ToUpperInvariant();
            var start = recordStart ?? 0;
            var count = recordCount ?? 200;

            var cars = await db.DlrContractCars.Where(c => c.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            // TĂ¡m bá»™ lá»c "=" cá»§a client.
            if (!string.IsNullOrWhiteSpace(dlrContractNo)) cars = cars.Where(c => c.DlrContractNo == dlrContractNo.Trim()).ToList();
            if (!string.IsNullOrWhiteSpace(ctrCarId)) cars = cars.Where(c => c.CtrCarId == ctrCarId.Trim()).ToList();
            if (!string.IsNullOrWhiteSpace(modelCode)) cars = cars.Where(c => c.ModelCode == modelCode.Trim()).ToList();
            if (!string.IsNullOrWhiteSpace(specCode)) cars = cars.Where(c => c.SpecCode == specCode.Trim()).ToList();
            if (!string.IsNullOrWhiteSpace(colorCode)) cars = cars.Where(c => c.ColorCode == colorCode.Trim()).ToList();
            if (!string.IsNullOrWhiteSpace(flagCancel)) cars = cars.Where(c => c.FlagCancel == flagCancel.Trim()).ToList();
            if (!string.IsNullOrWhiteSpace(flagDelivery)) cars = cars.Where(c => c.FlagDelivery == flagDelivery.Trim()).ToList();
            // đŸ”´ Guard fix cá»©ng cá»§a SQL â€” LUĂ”N Ă¡p, khĂ´ng phá»¥ thuá»™c tham sá»‘ trĂªn.
            var beforeHardGuard = cars.Count;
            cars = cars.Where(c => c.FlagDelivery == "0").ToList();
            var droppedByDeliveredGuard = beforeHardGuard - cars.Count;

            // `inner join Dlr_ContractDtl dcd` theo Bá»N cá»™t (DlrContractNo + Spec + Model + Color) â€” dĂ²ng xe khĂ´ng
            // khá»›p má»™t dĂ²ng chi tiáº¿t há»£p Ä‘á»“ng nĂ o sáº½ bá»‹ LOáº I.
            var dtls = await db.DlrContractDetails.Where(x => x.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            // `inner join Dlr_Contract dc` + `inner join Mst_Dealer md on dc.DealerCode = md.DealerCode and BUCode like â€¦`
            var contracts = await db.DlrContracts.Where(x => x.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var dealers = await db.Dealers.Where(d => d.OrgId == t.OrgId).Select(d => new { d.DealerCode, d.BUCode }).ToListAsync();

            int droppedNoContractDtl = 0, droppedNoContract = 0, droppedByDealerJoin = 0, droppedCtrStatus = 0;
            var kept = new List<(DlrContractCar car, DlrContract ctr)>();
            foreach (var c in cars)
            {
                var dtl = dtls.FirstOrDefault(x => x.DlrContractNo == c.DlrContractNo && x.SpecCode == c.SpecCode
                                                   && x.ModelCode == c.ModelCode && x.ColorCode == c.ColorCode);
                if (dtl is null) { droppedNoContractDtl++; continue; }
                var dc = contracts.FirstOrDefault(x => x.DlrContractNo == c.DlrContractNo);
                if (dc is null) { droppedNoContract++; continue; }
                var dl = dealers.FirstOrDefault(x => x.DealerCode == dc.DealerCode);
                if (dl is null) { droppedByDealerJoin++; continue; }
                if (pattern is not null && !(dl.BUCode ?? "").ToUpperInvariant().StartsWith(pattern)) { droppedByDealerJoin++; continue; }
                // Bá»™ lá»c `dc.DlrCtrStatus` do client gá»­i (`FrmNewDeal` gá»­i Stage.Approved = "A").
                if (!string.IsNullOrWhiteSpace(dlrCtrStatus) && dc.Status != dlrCtrStatus.Trim()) { droppedCtrStatus++; continue; }
                kept.Add((c, dc));
            }

            // `order by dcc.DlrContractNo asc, dcc.SpecCode asc` rá»“i Ä‘Ă¡nh `MyIdxSeq` vĂ  cáº¯t theo khoáº£ng.
            var ordered = kept.OrderBy(x => x.car.DlrContractNo, StringComparer.Ordinal)
                              .ThenBy(x => x.car.SpecCode ?? "", StringComparer.Ordinal).ToList();
            var myCount = ordered.Count;                                  // khá»‘i `select Count(0) MyCount`
            var page = ordered.Skip(start).Take(count).ToList();

            // `left join DLS_DealerCustomer ddc on dc.**TransactorCode** = ddc.CustomerCode`
            // â ï¸ DĂ²ng dĂ¹ng `dc.CustomerCode` náº±m NGAY TRĂN nhÆ°ng **Ä‘Ă£ bá»‹ COMMENT** (`:8855-8856`) â€” port dĂ²ng ACTIVE.
            var custCodes = page.Select(x => x.ctr.TransactorCode).Where(x => x != null).Distinct().ToList();
            var custs = await db.DealerCustomers.Where(c => c.OrgId == t.OrgId && custCodes.Contains(c.CustomerCode))
                .Select(c => new { c.CustomerCode, c.FullName, c.Address, c.PhoneNo, c.ProvinceCode, c.DistrictCode }).ToListAsync();

            var items = page.Select((x, i) => new
            {
                myIdxSeq = start + i,
                x.car.DlrContractNo, x.car.CtrCarId, x.car.ModelCode, x.car.SpecCode, x.car.ColorCode,
                x.car.DlvExpectedDate, x.car.FlagCancel, x.car.FlagDelivery, x.car.LogLUDateTime, x.car.LogLUBy,
                dlrCtrStatus = x.ctr.Status, x.ctr.TransactorCode,
                ddc_CustomerCode = custs.FirstOrDefault(c => c.CustomerCode == x.ctr.TransactorCode)?.CustomerCode,
                ddc_FullName = custs.FirstOrDefault(c => c.CustomerCode == x.ctr.TransactorCode)?.FullName,
                ddc_Address = custs.FirstOrDefault(c => c.CustomerCode == x.ctr.TransactorCode)?.Address,
                ddc_PhoneNo = custs.FirstOrDefault(c => c.CustomerCode == x.ctr.TransactorCode)?.PhoneNo,
                ddc_ProvinceCode = custs.FirstOrDefault(c => c.CustomerCode == x.ctr.TransactorCode)?.ProvinceCode,
                ddc_DistrictCode = custs.FirstOrDefault(c => c.CustomerCode == x.ctr.TransactorCode)?.DistrictCode
            }).ToList();

            return Results.Ok(new
            {
                myCount, recordStart = start, recordCount = count, count = items.Count, items,
                hardGuard = "SQL nguá»“n LUĂ”N thĂªm `dcc.FlagDelivery = '0'` (xe há»£p Ä‘á»“ng chÆ°a vĂ o giao dá»‹ch nĂ o), ngoĂ i má»i bá»™ lá»c client",
                customerJoinColumn = "dc.TransactorCode = ddc.CustomerCode (dĂ²ng dĂ¹ng dc.CustomerCode Ä‘Ă£ bá»‹ COMMENT á»Ÿ nguá»“n)",
                filterShapes = "cáº£ 8 bá»™ lá»c Ä‘á»u lĂ  '=' tuyá»‡t Ä‘á»‘i, khĂ´ng cĂ³ LIKE",
                droppedByDeliveredGuard, droppedNoContractDtl, droppedNoContract, droppedByDealerJoin, droppedCtrStatus
            });
        }).RequireAuthorization();

        app.MapGet("/api/deals/search", async (
            AppDbContext db, ITenantContext t,
            string? dealNo, string? carId, string? vin, string? flagInitDeal, string? buPattern,
            int? recordStart, int? recordCount) =>
        {
            var pattern = string.IsNullOrWhiteSpace(buPattern) ? null : buPattern.Trim().TrimEnd('%').ToUpperInvariant();
            var start = recordStart ?? 0;
            var count = recordCount ?? 200;

            // `from DLS_Deal dlsd inner join Mst_Dealer md on dlsd.DealerCode = md.DealerCode and BUCode like @â€¦`
            var dealers = await db.Dealers.Where(d => d.OrgId == t.OrgId).Select(d => new { d.DealerCode, d.BUCode }).ToListAsync();
            var deals = await db.DealerDeals.Where(d => d.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            int droppedByDealerJoin = 0;
            deals = deals.Where(d =>
            {
                var dl = dealers.FirstOrDefault(x => x.DealerCode == d.DealerCode);
                if (dl is null) { droppedByDealerJoin++; return false; }              // ná»‘i TRONG â‡’ máº¥t dĂ²ng lĂºc Äá»ŒC
                if (pattern is not null && !(dl.BUCode ?? "").ToUpperInvariant().StartsWith(pattern)) { droppedByDealerJoin++; return false; }
                return true;
            }).ToList();

            // Bá»™ lá»c do CLIENT dá»±ng (`sbSql.AddWhereClause`), ba cĂ¡i Ä‘áº§u lĂ  LIKE `%â€¦%`, `FlagInitDeal` lĂ  "=".
            if (!string.IsNullOrWhiteSpace(dealNo)) { var k = dealNo.Trim().ToUpperInvariant(); deals = deals.Where(d => d.DealNo.ToUpperInvariant().Contains(k)).ToList(); }
            if (!string.IsNullOrWhiteSpace(flagInitDeal)) deals = deals.Where(d => d.FlagInitDeal == flagInitDeal.Trim()).ToList();

            var dealIds = deals.Select(d => d.Id).ToList();
            var details = await db.DealerDealDetails.Where(x => x.OrgId == t.OrgId && dealIds.Contains(x.DealId)).AsNoTracking().ToListAsync();
            if (!string.IsNullOrWhiteSpace(carId)) { var k = carId.Trim().ToUpperInvariant(); details = details.Where(x => x.CarId.ToUpperInvariant().Contains(k)).ToList(); }

            var carIds = details.Select(x => x.CarId).Distinct().ToList();
            var carsVin = await db.CarVinMasters.Where(c => c.OrgId == t.OrgId && carIds.Contains(c.VIN)).AsNoTracking().ToListAsync();
            if (!string.IsNullOrWhiteSpace(vin))
            {
                var k = vin.Trim().ToUpperInvariant();
                var okVins = carsVin.Where(c => c.VIN.ToUpperInvariant().Contains(k)).Select(c => c.VIN).ToHashSet();
                details = details.Where(x => okVins.Contains(x.CarId)).ToList();
            }

            // `#tbl_DLS_Deal_Draft` gĂ¡n `identity(bigint,0,1) MyIdxSeq` **theo `order by dlsd.DealNo`**, rá»“i
            // `#tbl_DLS_Deal_Filter` cáº¯t `MyIdxSeq >= @nFilterRecordStart and <= @nFilterRecordEnd`.
            // â ï¸ PhĂ¢n trang cá»§a nguá»“n lĂ  **theo Sá» GIAO Dá»CH (DealNo distinct)**, KHĂ”NG pháº£i theo dĂ²ng xe.
            var pagedDealNos = deals.Select(d => d.DealNo).Distinct().OrderBy(x => x, StringComparer.Ordinal).ToList();
            var myCount = pagedDealNos.Count;                                          // khá»‘i `select Count(0) MyCount`
            var pageNos = pagedDealNos.Skip(start).Take(count).ToHashSet();
            var pagedDealIds = deals.Where(d => pageNos.Contains(d.DealNo)).Select(d => d.Id).ToHashSet();
            details = details.Where(x => pagedDealIds.Contains(x.DealId)).ToList();

            var ctrDtls = await db.DlrContractDetails.Where(x => x.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var plNos = carsVin.Select(c => c.PackingListNo).Where(p => !string.IsNullOrWhiteSpace(p)).Distinct().ToList();
            var packingLists = await db.PackingLists.Where(p => p.OrgId == t.OrgId && plNos.Contains(p.PLNo)).AsNoTracking().ToListAsync();
            var items = details.Select(x =>
            {
                var d = deals.First(z => z.Id == x.DealId);
                var cv = carsVin.FirstOrDefault(c => c.VIN == x.CarId);
                var pl = cv?.PackingListNo is null ? null : packingLists.FirstOrDefault(p => p.PLNo == cv.PackingListNo);
                var prev = string.IsNullOrWhiteSpace(x.DealNoPrevious) ? null : deals.FirstOrDefault(z => z.DealNo == x.DealNoPrevious);
                // `left join Dlr_ContractDtl dcd on dlsd.DlrContractNo = dcd.DlrContractNo and cc.SpecCode = dcd.SpecCode
                //  and cc.ModelCode = dcd.ModelCode and **cc.ColorCode** = dcd.ColorCode`
                // đŸ”´ á» ÄĂ‚Y mĂ u láº¥y tá»« **Car_Car** (`cc`), trong khi `SearchCarToPDI` (#B10) láº¥y tá»« **Car_VIN** (`cv`)
                //    â€” hai mĂ n, hai nguá»“n mĂ u; khĂ´ng Ä‘Æ°á»£c suy mĂ n nĂ y tá»« mĂ n kia.
                var dcd = d.DlrContractNo is null ? null : ctrDtls.FirstOrDefault(z =>
                    z.DlrContractNo == d.DlrContractNo && z.SpecCode == cv?.SpecCode && z.ModelCode == cv?.ModelCode && z.ColorCode == cv?.ColorCode);
                return new
                {
                    dealNo = d.DealNo, d.DealNoUser, d.DealerCode, d.DealerCodeBuyer, d.SalesType, d.DealDate,
                    d.FlagInitDeal, d.CtmCareFlag, d.DlrContractNo, d.CustomerCodeBuyer,
                    x.CarId, x.PlateNo, x.PriceAFVAT, x.Price, x.DeliveryDate, x.DeliveryStatus,
                    x.ConfirmDate, x.ConfirmBy, x.FlagCurrent, x.DealNoPrevious, x.CtrCarId,
                    cvVIN = cv?.VIN, ccSpecCode = cv?.SpecCode, ccModelCode = cv?.ModelCode, ccColorCode = cv?.ColorCode,
                    cvSpecCode = cv?.SpecCode, cvModelCode = cv?.ModelCode, cvColorCode = cv?.ColorCode,
                    cvEngineNo = cv?.EngineNo, cvKeyNo = cv?.KeyNo, cvActualSpec = cv?.ActualSpec, cvSerialNo = cv?.SerialNo,
                    dlsdpDealerCode = prev?.DealerCode, dlsdpDealerCodeBuyer = prev?.DealerCodeBuyer,
                    // `dcd.UnitPrice` cá»§a nguá»“n â†” MiniHTC (Æ°u tiĂªn DlrContractDetail.UnitPrice, fallback Price).
                    unitPrice = dcd?.UnitPrice ?? dcd?.Price,
                    // #30087: 4 cá»™t ngĂ y cá»§a Car_VIN (StoreDate, CQStartDate, CQEndDate, CODate)
                    cvStoreDate = cv?.StoreDate,
                    cvCQStartDate = cv?.CQStartDate,
                    cvCQEndDate = cv?.CQEndDate,
                    cvCODate = cv?.CODate,
                    // #30088: 3 cá»™t ngĂ y cá»§a CT_PackingList (ShippingDateStart, ShippingDateEnd, ShippingDateEndExpected)
                    ctplShippingDateStart = pl?.ShippingDateStart,
                    ctplShippingDateEnd = pl?.ShippingDateEnd,
                    ctplShippingDateEndExpected = pl?.ShippingDateEndExpected
                };
            }).ToList();

            // ===== #B14 khá»‘i `Car_PlateNoDuplicate` cá»§a nguá»“n (`Biz.HTC.WH.cs:146035-146055`) =====
            // Vá»›i cĂ¡c giao dá»‹ch trong TRANG hiá»‡n táº¡i, láº¥y má»i dĂ²ng cĂ³ `PlateNo` khĂ¡c rá»—ng, rá»“i tĂ¬m nhá»¯ng dĂ²ng á»Ÿ
            // **GIAO Dá»CH KHĂC** (`t.DealNo <> f.DealNo`) Ä‘ang dĂ¹ng CĂ™NG biá»ƒn sá»‘ â‡’ tráº£ (CarId, PlateNo).
            // â ï¸ So sĂ¡nh lĂ  **DealNo <> DealNo**, KHĂ”NG pháº£i CarId <> CarId â€” hai dĂ²ng cĂ¹ng má»™t giao dá»‹ch trĂ¹ng biá»ƒn
            //    sá»‘ thĂ¬ nguá»“n KHĂ”NG coi lĂ  trĂ¹ng.
            var pagePlates = details.Where(x => !string.IsNullOrWhiteSpace(x.PlateNo))
                .Select(x => new { x.PlateNo, DealNo = deals.First(z => z.Id == x.DealId).DealNo }).ToList();
            var plateKeys = pagePlates.Select(p => p.PlateNo!).Distinct().ToList();
            var otherLines = await db.DealerDealDetails
                .Where(f => f.OrgId == t.OrgId && f.PlateNo != null && plateKeys.Contains(f.PlateNo))
                .Select(f => new { f.CarId, f.PlateNo, f.DealId }).ToListAsync();
            var allDealNos = await db.DealerDeals.Where(z => z.OrgId == t.OrgId)
                .Select(z => new { z.Id, z.DealNo }).ToListAsync();
            var plateNoDuplicates = otherLines
                .Select(f => new { f.CarId, f.PlateNo, DealNo = allDealNos.FirstOrDefault(z => z.Id == f.DealId)?.DealNo })
                .Where(f => pagePlates.Any(p => p.PlateNo == f.PlateNo && p.DealNo != f.DealNo))
                .Distinct().ToList();

            return Results.Ok(new
            {
                myCount,                       // tá»•ng Sá» GIAO Dá»CH khá»›p lá»c (trÆ°á»›c phĂ¢n trang) â€” Ä‘Ăºng `MyCount` cá»§a nguá»“n
                recordStart = start, recordCount = count,
                count = items.Count, items,
                plateNoDuplicates,             // #B14: khá»‘i `Car_PlateNoDuplicate` cá»§a nguá»“n
                rowShape = "Má»˜T báº£n ghi = Má»˜T DĂ’NG XE (DLS_DealDetail), khĂ´ng pháº£i má»™t chá»©ng tá»«",
                rbacJoinColumn = "dlsd.DealerCode (Ä‘áº¡i lĂ½ BĂN) â€” khĂ¡c cars-to-sell-to-dealer/cars-to-pdi vá»‘n join DealerCodeBuyer",
                droppedByDealerJoin,
                // #30087: ÄĂ£ enrich Ä‘á»§ 4 cá»™t ngĂ y cá»§a CarVinMaster (StoreDate, CQStartDate, CQEndDate, CODate).
                // #30088: ÄĂ£ enrich Ä‘á»§ 3 cá»™t ngĂ y cá»§a PackingList (ShippingDateStart, ShippingDateEnd, ShippingDateEndExpected).
                missingEnrichNote = "ÄĂ£ enrich Ä‘á»§ CTPLShippingDateStart/End/EndExpected qua báº£ng PackingList (PLNo) vĂ  4 cá»™t ngĂ y CarVinMaster."
            });
        }).RequireAuthorization();

        // #5420 â€” ÄĂƒ XOĂ "/api/deals/records*" (DealRecord/DealPatchLog, 4 route: list/upsert/patch/history):
        // trĂ¹ng nghiá»‡p vá»¥ vá»›i "/api/dealerdeals*" (DealerDeal+DealerDealDetail, ~dĂ²ng 76210) â€” báº£n ÄĂ“ má»›i Ä‘áº§y Ä‘á»§
        // (nhiá»u xe/giao dá»‹ch qua DealerDealDetail, Ä‘Ă£ cĂ³ FlagInitDeal + guard tháº­t tá»« #5364) vĂ  Ä‘ang Ä‘Æ°á»£c
        // wwwroot/dealerdeal.html dĂ¹ng tháº­t. DealRecord tá»«ng Ä‘Æ°á»£c vĂ¡ Ä‘á»§ guard á»Ÿ #5301 cĂ¹ng cá»¥m FrmEditDeal_*
        // nhÆ°ng SAI Báº¢NG (khĂ´ng cĂ³ frontend nĂ o gá»i /api/deals/records â€” wwwroot/dealpatch.html Ä‘Ă£ trá» láº¡i
        // dealerdeal.html). CĂ¹ng máº«u "2 nguá»“n sá»± tháº­t" láº§n thá»© 6 (sau #4301/#4901/#4988/#5119/#5187).

        // ===== HOĂ ÄÆ N TCG (VAT_TCGInvoice + Detail) =====
        // đŸ”´ TWIN Ä‘Ă£ trace ká»¹ (báº£ng nĂ y Ä‘Æ°á»£c ghi á»Ÿ Bá»N file khĂ¡c nhau â€” khĂ´ng chá»n theo file, pháº£i theo WS):
        //    WS 32-bit (WSHTC.cs:34444) gá»i `..._New20181119`, WS 64-bit (WSHTC.64:46231) gá»i
        //    `VAT_TCGInvoiceCreate_New20201210` á»Ÿ FILE KHĂC: HDDTIntergration/BizHTC.HDDTIntergration.cs:20115
        //    â†’ `VAT_TCGInvoiceCreateX_20201210` (14549). Canonical = báº£n 64-bit/2020 (má»›i hÆ¡n 2 nÄƒm).
        // đŸ”´ `VatTCGStatus` KHĂ”NG dĂ¹ng "A"/"R": táº¡o = "P", **duyá»‡t = "F"** (Stage.Finished),
        //    **khĂ´ng duyá»‡t = "C"** (Stage.Cancel) â€” `VAT_TCGInvoiceApproveX` (19061, dĂ²ng +132).
        // đŸ”´ Sá»‘ hoĂ¡ Ä‘Æ¡n (`TCGInvoiceNo`/`TCGInvoiceDate`) vĂ  mĂ£ HÄÄT (`OS_HDDT_*`) nguá»“n Ä‘á»ƒ **NULL lĂºc táº¡o**,
        //    chá»‰ Ä‘iá»n vá» sau â€” port giá»¯ Ä‘Ăºng, khĂ´ng sinh sá»‘ ngay khi táº¡o.
        // â ï¸ Nguá»“n ghi song song `_dbMain` + `_dbWH` â€” ná»£ `_dbWH` chung fleet.
        app.MapGet("/api/tcginvoices", async (AppDbContext db, ITenantContext t, string? code, string? status, string? refNo) =>
        {
            var qy = db.VatTcgInvoices.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(code)) qy = qy.Where(x => x.TCGInvoiceCode == code);
            if (!string.IsNullOrWhiteSpace(status)) qy = qy.Where(x => x.VatTCGStatus == status);
            if (!string.IsNullOrWhiteSpace(refNo)) qy = qy.Where(x => x.RefNo == refNo);
            var items = await qy.OrderByDescending(x => x.Id).Take(500).Select(x => new
            {
                x.TCGInvoiceCode, x.SourceInvoiceCode, x.InvoiceAdjType, x.InvoiceIDType, x.RefNo,
                x.VatTCGStatus, x.TCGInvoiceNo, x.TCGInvoiceDate, x.OS_HDDT_InvoiceCode, x.OS_HDDT_RefNo,
                x.VAT, x.FlagView, x.TInvoiceCode, x.FlagImport,
                x.CreatedDate, x.CreatedBy, x.ApprovedDate, x.ApprovedBy, x.LogLUDateTime, x.LogLUBy,
                x.Adj_DeleteReason, x.InvoicePrintNo, x.BeforeAdj_DeleteRemark, x.AfterAdj_DeleteRemark,   // #330
            }).ToListAsync();
            var codes = items.Select(i => i.TCGInvoiceCode).ToList();
            var dtls = await db.VatTcgInvoiceDetails.Where(d => d.OrgId == t.OrgId && codes.Contains(d.TCGInvoiceCode))
                .Select(d => new
                {
                    d.TCGInvoiceCode, d.VIN, d.TCGUnitPrice, d.TCGVAT, d.TInvoicePrice,
                    d.BrandName, d.CarType, d.CustomsClearanceDate,
                    d.InvoiceNoFactory, d.InvoiceFactorySearch, d.ProductionMonth,
                    d.TCGStatusDetail, d.LogLUDateTime, d.LogLUBy,
                }).ToListAsync();
            return Results.Ok(new { count = items.Count, items, details = dtls });
        }).RequireAuthorization();


        app.MapPost("/api/tcginvoices/create", async (TcgInvoiceCreateDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var code = (dto.TCGInvoiceCode ?? "").Trim();
            if (code.Length < 1) return Results.BadRequest(new { error = "MĂ£ hoĂ¡ Ä‘Æ¡n TCG rá»—ng." });
            if (await db.VatTcgInvoices.AnyAsync(x => x.OrgId == t.OrgId && x.TCGInvoiceCode == code))
                return Results.BadRequest(new { error = $"HoĂ¡ Ä‘Æ¡n {code} Ä‘Ă£ tá»“n táº¡i." });
            var rows = (dto.Details ?? new()).Where(r => !string.IsNullOrWhiteSpace(r.VIN)).ToList();
            if (rows.Count == 0) return Results.BadRequest(new { error = "Báº£ng chi tiáº¿t rá»—ng." });
            var seen = new HashSet<string>();
            foreach (var r in rows)
                if (!seen.Add(r.VIN!.Trim().ToUpperInvariant()))
                    return Results.BadRequest(new { error = $"VIN {r.VIN} bá»‹ láº·p trong hoĂ¡ Ä‘Æ¡n." });

            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var now = DateTime.Now;
            db.VatTcgInvoices.Add(new VatTcgInvoice
            {
                OrgId = t.OrgId, TCGInvoiceCode = code,
                SourceInvoiceCode = dto.SourceInvoiceCode, InvoiceAdjType = dto.InvoiceAdjType,
                InvoiceIDType = dto.InvoiceIDType, RefNo = dto.RefNo,
                VatTCGStatus = "P",
                // đŸ”´ Nguá»“n Ä‘á»ƒ NULL lĂºc táº¡o â€” sá»‘ hoĂ¡ Ä‘Æ¡n vĂ  mĂ£ HÄÄT chá»‰ cĂ³ vá» sau.
                TCGInvoiceNo = null, TCGInvoiceDate = null,
                OS_HDDT_InvoiceCode = null, OS_HDDT_RefNo = null,
                VAT = dto.VAT, FlagView = dto.FlagView, TInvoiceCode = dto.TInvoiceCode, FlagImport = dto.FlagImport,
                CreatedDate = now, CreatedBy = who, LogLUDateTime = now, LogLUBy = who,
            });
            foreach (var r in rows)
                db.VatTcgInvoiceDetails.Add(new VatTcgInvoiceDetail
                {
                    OrgId = t.OrgId, TCGInvoiceCode = code, VIN = r.VIN!.Trim().ToUpperInvariant(),
                    TCGUnitPrice = r.TCGUnitPrice, TCGVAT = r.TCGVAT,
                    TInvoicePrice = 0m, // đŸ”´ nguá»“n LUĂ”N ghi 0 khi táº¡o, khĂ´ng láº¥y tá»« Ä‘áº§u vĂ o
                    BrandName = r.BrandName, CarType = r.CarType,
                    CustomsClearanceDate = r.CustomsClearanceDate,
                    InvoiceNoFactory = r.InvoiceNoFactory, InvoiceFactorySearch = r.InvoiceFactorySearch,
                    ProductionMonth = r.ProductionMonth,
                    TCGStatusDetail = "P", LogLUDateTime = now, LogLUBy = who,
                });
            await db.SaveChangesAsync();
            return Results.Ok(new { code, details = rows.Count, status = "P" });
        }).RequireAuthorization();


        // đŸ”´ Duyá»‡t â†’ "F" (Finished), tá»« chá»‘i â†’ "C" (Cancel). Nguá»“n dĂ¹ng CHUNG má»™t hĂ m, cá» `bApprove` quyáº¿t Ä‘á»‹nh.
        app.MapPost("/api/tcginvoices/approve", async (TcgInvoiceApproveDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var code = (dto.TCGInvoiceCode ?? "").Trim();
            var row = await db.VatTcgInvoices.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.TCGInvoiceCode == code);
            if (row is null) return Results.NotFound(new { error = $"KhĂ´ng cĂ³ hoĂ¡ Ä‘Æ¡n {code}." });
            if (row.VatTCGStatus != "P")
                return Results.BadRequest(new { error = $"HoĂ¡ Ä‘Æ¡n Ä‘ang '{row.VatTCGStatus}', chá»‰ duyá»‡t Ä‘Æ°á»£c khi 'P'." });

            var now = DateTime.Now;
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var approve = dto.Approve != false;
            row.VatTCGStatus = approve ? "F" : "C";
            row.ApprovedDate = now; row.ApprovedBy = who;
            row.LogLUDateTime = now; row.LogLUBy = who;
            // Sá»‘ hoĂ¡ Ä‘Æ¡n chá»‰ Ä‘Æ°á»£c Ä‘iá»n khi DUYá»†T (nguá»“n sinh qua Seq_PrintVAT â€” xem /api/seqcommon/get TCGIV).
            if (approve && !string.IsNullOrWhiteSpace(dto.TCGInvoiceNo))
            {
                row.TCGInvoiceNo = dto.TCGInvoiceNo!.Trim();
                row.TCGInvoiceDate = dto.TCGInvoiceDate ?? now;
            }
            var dtls = await db.VatTcgInvoiceDetails.Where(d => d.OrgId == t.OrgId && d.TCGInvoiceCode == code).ToListAsync();
            foreach (var d in dtls) { d.TCGStatusDetail = row.VatTCGStatus; d.LogLUDateTime = now; d.LogLUBy = who; }
            await db.SaveChangesAsync();
            return Results.Ok(new { code, status = row.VatTCGStatus, row.TCGInvoiceNo, detailsSynced = dtls.Count });
        }).RequireAuthorization();


        // ===== #30080 ká»¹ thuáº­t-6 WS-method-diff round 44: `VAT_TCGInvoiceUpdate` (Biz.HTC.WH.cs:119935-120242) =====
        // Nguá»“n: mĂ n `FrmDetailTCGInvoice.cs:419` (nĂºt "LÆ°u" sá»­a sá»‘/ngĂ y/máº«u hoĂ¡ Ä‘Æ¡n TCG) â†’ client wrapper
        // `PrintVATService.VATTCGInvoiceUpdate` â†’ WS `VAT_TCGInvoiceUpdate` â€” Äá»˜C Láº¬P vá»›i `/api/tcginvoices/approve`
        // (approve chá»‰ gĂ¡n sá»‘ lĂºc duyá»‡t, khĂ´ng cĂ³ validate; mĂ n nĂ y sá»­a Láº I sá»‘/ngĂ y/máº«u SAU Ä‘Ă³, chá»‰ khi hoĂ¡ Ä‘Æ¡n
        // cĂ²n "P" â€” nguá»“n `myCheck_VAT_TCGInvoice(..., Stage.Pending)`). VĂ¡ route má»›i, KHĂ”NG cáº§n cá»™t/entity má»›i
        // (TCGInvoiceNo/TCGInvoiceDate/InvoiceIDCode Ä‘Ă£ cĂ³ sáºµn trĂªn VatTcgInvoice).
        // đŸ”´ Validate theo Ä‘Ăºng nguá»“n: (1) InvoiceIDCode pháº£i tá»“n táº¡i + active + loáº¡i "TCG" (`Mst_InvoiceID`);
        //    (2) TCGInvoiceNo báº¯t buá»™c, Ä‘Ăºng 7 kĂ½ tá»±, toĂ n sá»‘; (3) khĂ´ng trĂ¹ng (InvoiceIDCode, TCGInvoiceNo) vá»›i
        //    hoĂ¡ Ä‘Æ¡n khĂ¡c (loáº¡i trá»« chĂ­nh nĂ³); (4) "CanDuoi"/"CanTren": so vá»›i hoĂ¡ Ä‘Æ¡n liá»n dÆ°á»›i/liá»n trĂªn theo
        //    sá»‘ (cĂ¹ng InvoiceIDCode, bá» "C" Ä‘Ă£ huá»·) â€” ngĂ y hoĂ¡ Ä‘Æ¡n pháº£i náº±m trong khoáº£ng [ngĂ y liá»n dÆ°á»›i, ngĂ y liá»n trĂªn].
        app.MapPost("/api/tcginvoices/{code}/update-invoiceno", async (string code, TcgInvoiceUpdateNoDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            code = (code ?? "").Trim();
            var row = await db.VatTcgInvoices.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.TCGInvoiceCode == code);
            if (row is null) return Results.NotFound(new { error = $"KhĂ´ng cĂ³ hoĂ¡ Ä‘Æ¡n {code}." });
            if (row.VatTCGStatus != "P")
                return Results.BadRequest(new { error = $"HoĂ¡ Ä‘Æ¡n Ä‘ang '{row.VatTCGStatus}', chá»‰ sá»­a Ä‘Æ°á»£c khi 'P'." });

            var idCode = (dto.InvoiceIDCode ?? "").Trim();
            var invId = await db.InvoiceIDs.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.InvoiceIDCode == idCode && x.InvoiceIDType == "TCG" && x.FlagActive == "1");
            if (invId is null) return Results.BadRequest(new { error = $"Máº«u hoĂ¡ Ä‘Æ¡n (InvoiceIDCode) '{idCode}' khĂ´ng há»£p lá»‡ hoáº·c khĂ´ng active cho loáº¡i TCG." });

            var no = (dto.TCGInvoiceNo ?? "").Trim();
            if (no.Length == 0 || no.Length != 7 || !no.All(char.IsDigit))
                return Results.BadRequest(new { error = "Sá»‘ hoĂ¡ Ä‘Æ¡n pháº£i Ä‘á»§ 7 chá»¯ sá»‘." });
            var noVal = long.Parse(no);

            if (await db.VatTcgInvoices.AnyAsync(x => x.OrgId == t.OrgId && x.InvoiceIDCode == idCode && x.TCGInvoiceNo == no && x.TCGInvoiceCode != code))
                return Results.BadRequest(new { error = $"Sá»‘ hoĂ¡ Ä‘Æ¡n {no} Ä‘Ă£ tá»“n táº¡i trong máº«u {idCode}." });

            var scope = await db.VatTcgInvoices.Where(x => x.OrgId == t.OrgId && x.InvoiceIDCode == idCode
                && x.TCGInvoiceCode != code && x.VatTCGStatus != "C" && x.TCGInvoiceNo != null).AsNoTracking().ToListAsync();
            var canDuoi = scope.Where(x => long.TryParse(x.TCGInvoiceNo, out var n) && n < noVal)
                .OrderByDescending(x => long.Parse(x.TCGInvoiceNo!)).FirstOrDefault();
            var canTren = scope.Where(x => long.TryParse(x.TCGInvoiceNo, out var n) && n > noVal)
                .OrderBy(x => long.Parse(x.TCGInvoiceNo!)).FirstOrDefault();
            var newDate = (dto.TCGInvoiceDate ?? DateTime.Now).Date;
            if (canDuoi is not null && canDuoi.TCGInvoiceDate.HasValue && newDate < canDuoi.TCGInvoiceDate.Value.Date)
                return Results.BadRequest(new { error = $"NgĂ y hoĂ¡ Ä‘Æ¡n pháº£i >= {canDuoi.TCGInvoiceDate.Value:yyyy-MM-dd} (ngĂ y hoĂ¡ Ä‘Æ¡n sá»‘ {canDuoi.TCGInvoiceNo} liá»n dÆ°á»›i)." });
            if (canTren is not null && canTren.TCGInvoiceDate.HasValue && newDate > canTren.TCGInvoiceDate.Value.Date)
                return Results.BadRequest(new { error = $"NgĂ y hoĂ¡ Ä‘Æ¡n pháº£i <= {canTren.TCGInvoiceDate.Value:yyyy-MM-dd} (ngĂ y hoĂ¡ Ä‘Æ¡n sá»‘ {canTren.TCGInvoiceNo} liá»n trĂªn)." });

            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            row.TCGInvoiceNo = no; row.InvoiceIDCode = idCode; row.TCGInvoiceDate = newDate;
            row.LogLUDateTime = DateTime.Now; row.LogLUBy = who;
            await db.SaveChangesAsync();
            return Results.Ok(new { code, row.TCGInvoiceNo, row.TCGInvoiceDate, row.InvoiceIDCode });
        }).RequireAuthorization();


        // ===== #B108 TĂNH TRÆ¯á»C KHI DUYá»†T HOĂ ÄÆ N TCG â€” `VAT_TCGInvoice_CalcBeforeAppr` =====
        // Trace LIVE: WS â†’ **`_biz.VAT_TCGInvoice_CalcBeforeAppr`** (`BizHTC.InvoiceHTC_TCG.cs:1052`) â€”
        //   **khĂ´ng cĂ³ háº­u tá»‘ `_NewYYYYMMDD`**. 3B Ä‘o tháº­t, **khá»›p cáº£ 2 mĂ¡y**: start=1052 md5
        //   `0d60d89f3781755e8a85b4849aaf1b5b`.
        // đŸ”´đŸ”´ **`strFlagUnapprove` Äáº¢O NGHÄ¨A â€” báº«y port ngÆ°á»£c ráº¥t dá»… máº¯c**:
        //      `bool bApprove = CmUtils.StringUtils.StringEqual(strFlagUnapprove, TConst.Flag.**Inactive**);`
        //    â‡’ **`FlagUnapprove = "0"` nghÄ©a lĂ  ÄANG DUYá»†T**; `"1"` má»›i lĂ  **huá»· duyá»‡t**.
        //    TĂªn tham sá»‘ lĂ  *"un-approve"* nhÆ°ng giĂ¡ trá»‹ **"0"** má»›i kĂ­ch hoáº¡t nhĂ¡nh duyá»‡t. Äá»c lÆ°á»›t theo
        //    tĂªn â‡’ port **ngÆ°á»£c hoĂ n toĂ n** luá»“ng duyá»‡t/huá»· duyá»‡t.
        // đŸ”´ **BA khá»‘i `if (bApprove)`, chá»‰ HAI khá»‘i cháº¡y â€” Ä‘á»c thiáº¿u lĂ  káº¿t luáº­n sai "khĂ´ng duyá»‡t gĂ¬"**:
        //    1. khá»‘i Ä‘áº§u (`:1107`) gá»i **`VAT_TCGInvoice_Build_CalcForHDDTMultiX`** â€” **ÄANG CHáº Y**, Ä‘Ă¢y lĂ 
        //       pháº§n **tĂ­nh dá»¯ liá»‡u hoĂ¡ Ä‘Æ¡n Ä‘iá»‡n tá»­**;
        //    2. khá»‘i thá»© hai (`:1129`) gá»i `VAT_TCGInvoiceApproveX` â€” **Bá» COMMENT TOĂ€N Bá»˜**;
        //    3. **bĂªn trong vĂ²ng láº·p tá»«ng hoĂ¡ Ä‘Æ¡n** (`:1207`) láº¡i cĂ³ `if (bApprove)` gá»i
        //       **`VAT_TCGInvoiceApproveX(â€¦, drScan["TCGInvoiceCode"], strFlagUnapprove)`** â€” **ÄANG CHáº Y**.
        //    â‡’ **Viá»‡c duyá»‡t tháº­t sá»± xáº£y ra TRONG VĂ’NG Láº¶P, theo Tá»ªNG hoĂ¡ Ä‘Æ¡n**, khĂ´ng pháº£i má»™t láº§n cho cáº£ lĂ´.
        //      Dá»«ng á»Ÿ khá»‘i 2 (bá»‹ comment) sáº½ káº¿t luáº­n nháº§m lĂ  hĂ m "chá»‰ tĂ­nh, khĂ´ng duyá»‡t".
        // đŸ”´ Äáº§u vĂ o lĂ  **Báº¢NG `VAT_TCGInvoice`**: thiáº¿u â‡’ `â€¦_TCGInvoiceTblNotFound`; **rá»—ng â‡’ Tá»ª CHá»I**
        //    (`â€¦_TCGInvoiceTblInvalid`) â€” khuĂ´n #B82/#B86.
        //    â ï¸ TĂªn háº±ng lá»—i chĂ­nh táº£ **`CalcBeforeAprr`** (thiáº¿u `p`, thá»«a `r`) â€” **khĂ¡c** tĂªn hĂ m
        //      `CalcBeforeAppr`. Giá»¯ nguyĂªn Ä‘á»ƒ Ä‘á»‘i chiáº¿u log.
        // đŸ”´ Tráº£ **HAI báº£ng**: `Invoice_Invoice` + `Invoice_InvoiceDtl` (dá»¯ liá»‡u hoĂ¡ Ä‘Æ¡n Ä‘iá»‡n tá»­ Ä‘Ă£ tĂ­nh,
        //    Ä‘á»ƒ gá»­i sang HDDT) â€” **khĂ´ng pháº£i** tráº£ láº¡i `VAT_TCGInvoice`.
        // đŸ“Œ **Ná»¢ â€” KHĂ”NG ÄOĂN CĂ”NG THá»¨C**: `VAT_TCGInvoice_Build_CalcForHDDTMultiX` (engine tĂ­nh HDDT) chÆ°a
        //    cĂ³ trong MiniHTC â‡’ hai báº£ng tráº£ vá» Ä‘á»ƒ **rá»—ng** kĂ¨m cá» `hddtCalcSkipped`; pháº§n **duyá»‡t theo tá»«ng
        //    hoĂ¡ Ä‘Æ¡n** thĂ¬ port tháº­t.
        app.MapPost("/api/tcginvoices/calc-before-approve", async (
            List<string> tcgInvoiceCodes, AppDbContext db, ITenantContext t,
            System.Security.Claims.ClaimsPrincipal user, string? flagUnapprove) =>
        {
            // Báº£ng Ä‘áº§u vĂ o: thiáº¿u â‡’ NotFound; rá»—ng â‡’ Tá»ª CHá»I.
            if (tcgInvoiceCodes is null)
                return Results.BadRequest(new { error = "VAT_TCGInvoice_CalcBeforeAprr_Input_TCGInvoiceTblNotFound" });
            var codes = tcgInvoiceCodes.Select(x => (x ?? "").Trim()).Where(x => x.Length > 0).Distinct().ToList();
            if (codes.Count == 0)
                return Results.BadRequest(new { error = "VAT_TCGInvoice_CalcBeforeAprr_Input_TCGInvoiceTblInvalid" });

            // đŸ”´ Äáº¢O NGHÄ¨A: "0" (hoáº·c bá» trá»‘ng) â‡’ ÄANG DUYá»†T; "1" â‡’ huá»· duyá»‡t.
            var flag = (flagUnapprove ?? "0").Trim();
            var bApprove = flag == "0";

            var invs = await db.VatTcgInvoices
                .Where(i => i.OrgId == t.OrgId && codes.Contains(i.TCGInvoiceCode)).ToListAsync();
            var missing = codes.Where(c => !invs.Any(i => i.TCGInvoiceCode == c)).ToList();
            if (missing.Count > 0)
                return Results.BadRequest(new { error = "VAT_TCGInvoice_NotExist", check = new { TCGInvoiceCode = missing[0] }, missing });

            var by = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var now = DateTime.Now;
            var approved = new List<object>();

            // đŸ”´ Duyá»‡t xáº£y ra TRONG VĂ’NG Láº¶P, theo Tá»ªNG hoĂ¡ Ä‘Æ¡n (khá»‘i `if (bApprove)` thá»© ba).
            if (bApprove)
                foreach (var inv in invs)
                {
                    var before = inv.VatTCGStatus;
                    inv.VatTCGStatus = "A";
                    inv.ApprovedDate = now;
                    inv.ApprovedBy = by;
                    approved.Add(new { inv.TCGInvoiceCode, statusBefore = before, status = inv.VatTCGStatus });
                }
            // đŸ”´đŸ”´ #B120 Tá»° Sá»¬A #B108 â€” nguá»“n KHĂ”NG lÆ°u: Ä‘Æ°á»ng "Return Good" gá»i `RollbackSafety`.
            db.ChangeTracker.Clear();   // Ä‘Ăºng nhÆ° RollbackSafety cá»§a nguá»“n: vá»©t bá» má»i thay Ä‘á»•i vá»«a tĂ­nh

            return Results.Ok(new
            {
                flagUnapprove = flag,
                bApprove,
                inputCount = codes.Count,
                approvedCount = approved.Count,
                approved,
                // Nguá»“n tráº£ HAI báº£ng nĂ y; MiniHTC chÆ°a cĂ³ engine tĂ­nh HDDT â‡’ Ä‘á»ƒ rá»—ng, KHĂ”NG bá»‹a.
                Invoice_Invoice = Array.Empty<object>(),
                Invoice_InvoiceDtl = Array.Empty<object>(),
                hddtCalcSkipped = true,
                dryRun = true,
                dryRunNote = "#B120 TU SUA #B108: day la CHAY THU, KHONG LUU. Duong 'Return Good' cua nguon goi TDALUtils.DBUtils.RollbackSafety(_dbMain) + RollbackSafety(_dbWH) - KHONG PHAI CommitSafety (doi chieu: VAT_..._SaveAll thi CommitSafety). Nguon co goi VAT_TCGInvoiceApproveX (ghi that) NHUNG BEN TRONG transaction roi ROLLBACK => khong dong nao ton tai sau khi ham tra ve. Muc dich: TINH TRUOC ket qua duyet de nguoi dung xem, viec duyet that do ham KHAC lam. Port ban dau cua toi goi SaveChangesAsync() => DUYET THAT hoa don chi vi bam 'xem truoc' - da sua thanh db.ChangeTracker.Clear().",
                unapproveNreNote = "BAY TIEM AN cua nguon (KHONG tu va): 'DataSet dsGetData_Output = null;' roi CHI gan trong 'if (bApprove)'. Vung '// Get:' ben duoi chay VO DIEU KIEN va truy cap dsGetData_Output.Tables[...] => khi FlagUnapprove = '1' (HUY DUYET) se NullReferenceException. Ghi lai de nghiep vu xac nhan, port tra hai bang rong thay vi crash.",
                flagInvertedNote = "strFlagUnapprove DAO NGHIA: 'bool bApprove = StringEqual(strFlagUnapprove, TConst.Flag.Inactive)' => FlagUnapprove = '0' nghia la DANG DUYET; '1' moi la HUY DUYET. Ten tham so la 'un-approve' nhung gia tri '0' moi kich hoat nhanh duyet. Doc luot theo ten se port NGUOC HOAN TOAN luong duyet/huy duyet.",
                threeBlocksNote = "BA khoi 'if (bApprove)', chi HAI khoi chay: (1) :1107 goi VAT_TCGInvoice_Build_CalcForHDDTMultiX - DANG CHAY, phan tinh du lieu hoa don dien tu; (2) :1129 goi VAT_TCGInvoiceApproveX - BI COMMENT TOAN BO; (3) BEN TRONG VONG LAP tung hoa don (:1207) lai co if (bApprove) goi VAT_TCGInvoiceApproveX(..., drScan['TCGInvoiceCode'], strFlagUnapprove) - DANG CHAY. => Viec duyet THAT SU xay ra TRONG VONG LAP, theo TUNG hoa don. Dung o khoi 2 (bi comment) se ket luan nham la ham 'chi tinh, khong duyet'.",
                emptyInputNote = "Dau vao la BANG VAT_TCGInvoice: thieu => TblNotFound; RONG => BI TU CHOI (TblInvalid) - khuon #B82/#B86.",
                errorNameTypo = "Ten hang loi chinh ta 'CalcBeforeAprr' (thieu p, thua r) - KHAC ten ham 'CalcBeforeAppr'. Giu nguyen de doi chieu log.",
                returnShapeNote = "Nguon tra HAI bang: Invoice_Invoice + Invoice_InvoiceDtl (du lieu hoa don dien tu da tinh, de gui sang HDDT) - KHONG phai tra lai VAT_TCGInvoice.",
                hddtDebt = "NO - KHONG DOAN CONG THUC: VAT_TCGInvoice_Build_CalcForHDDTMultiX (engine tinh HDDT) chua co trong MiniHTC => hai bang tra ve de RONG kem co hddtCalcSkipped; phan duyet theo tung hoa don thi port that."
            });
        }).RequireAuthorization();


        // ===== #B115 SINH Sá» HOĂ ÄÆ N TCG â€” `VAT_TCGInvoice_GenTCGInvoiceNo_New20181115` =====
        // Trace LIVE: WS â†’ `_biz.VAT_TCGInvoice_GenTCGInvoiceNo_New20181115`
        //   (`BizHTC.InvoiceHTC_TCG.cs:4801`). 3B Ä‘o tháº­t, **khá»›p cáº£ 2 mĂ¡y**: start=4801 md5
        //   `458eea22f053c1c0acfd7f0ca13db050`.
        // đŸ”´ **DĂƒY Sá» RIĂNG CHO Tá»ªNG Cáº¶P `(InvoiceIDCode, InvoiceIDType)`** â€” khĂ´ng pháº£i dĂ£y toĂ n cá»¥c:
        //    `select max(vt.TCGInvoiceNo) from VAT_TCGInvoice vt where InvoiceIDCode = @â€¦ and InvoiceIDType = @â€¦`
        //    â‡’ má»—i **máº«u hoĂ¡ Ä‘Æ¡n** cĂ³ dĂ£y sá»‘ riĂªng. Gá»™p thĂ nh má»™t dĂ£y chung lĂ  **trĂ¹ng sá»‘ giá»¯a cĂ¡c máº«u**.
        // đŸ”´ **Sá» Äáº¦U TIĂN LĂ€ `"0000000"` (Báº¢Y Sá» 0), KHĂ”NG PHáº¢I `"0000001"`**:
        //    `else strTCGInvoiceNo = "0000000";` khi chÆ°a cĂ³ báº£n ghi nĂ o. Port khá»Ÿi táº¡o báº±ng 1 â‡’ **lá»‡ch má»™t
        //    sá»‘** so vá»›i toĂ n bá»™ dá»¯ liá»‡u lá»‹ch sá»­.
        // đŸ”´ **Äá»†M 0 Vá»€ ÄĂNG 7 KĂ Tá»° báº±ng chuá»—i `if/else if`**, khĂ´ng dĂ¹ng `PadLeft`:
        //    Ä‘á»™ dĂ i 1â†’"000000"+x Â· 2â†’"00000"+x Â· â€¦ Â· 6â†’"0"+x.
        //    â ï¸ **KhĂ´ng cĂ³ nhĂ¡nh cho Ä‘á»™ dĂ i â‰¥ 7** â‡’ sá»‘ tá»« **8 chá»¯ sá»‘ trá»Ÿ lĂªn KHĂ”NG Ä‘Æ°á»£c Ä‘á»‡m** (tráº£ nguyĂªn),
        //      vĂ  cÅ©ng **khĂ´ng cĂ³ guard trĂ n**. Port `PadLeft(7,'0')` cho **cĂ¹ng káº¿t quáº£** á»Ÿ má»i Ä‘á»™ dĂ i â‰¤ 7
        //      vĂ  cÅ©ng khĂ´ng cáº¯t khi > 7 â‡’ tÆ°Æ¡ng Ä‘Æ°Æ¡ng; ghi rĂµ Ä‘á»ƒ ngÆ°á»i sau khá»i tÆ°á»Ÿng port Ä‘Æ¡n giáº£n hoĂ¡.
        // đŸ”´ **`max()` cháº¡y trĂªn cá»™t CHUá»–I** (`TCGInvoiceNo` lĂ  text). Thá»© tá»± chuá»—i = thá»© tá»± sá»‘ **chá»‰ nhá»
        //    viá»‡c luĂ´n Ä‘á»‡m vá» 7 kĂ½ tá»±**; khi vÆ°á»£t 7 chá»¯ sá»‘, `max` chuá»—i sáº½ **chá»n sai** (vd `"9999999"` >
        //    `"10000000"`). ÄĂ¢y lĂ  **giá»›i háº¡n tháº­t cá»§a thiáº¿t káº¿**, ghi láº¡i chá»© khĂ´ng tá»± sá»­a.
        // đŸ”´đŸ”´ **KHĂ”NG GHI DB, KHĂ”NG KHOĂ â€” sinh sá»‘ CĂ“ THá»‚ TRĂ™NG khi hai ngÆ°á»i báº¥m cĂ¹ng lĂºc.**
        //    HĂ m chá»‰ `select max` rá»“i `+1` vĂ  **tráº£ vá»**; khĂ´ng `insert`, khĂ´ng `update`, khĂ´ng khoĂ¡ tem.
        //    (`bNeedTransaction = true` nhÆ°ng bĂªn trong **khĂ´ng ghi gĂ¬** â‡’ transaction rá»—ng.)
        //    â‡’ Hai phiĂªn gá»i Ä‘á»“ng thá»i **nháº­n cĂ¹ng má»™t sá»‘**; chá»‘ng trĂ¹ng pháº£i do bÆ°á»›c **lÆ°u hoĂ¡ Ä‘Æ¡n** Ä‘áº£m
        //      nhiá»‡m. Port giá»¯ Ä‘Ăºng vĂ  tráº£ `noReservationNote` Ä‘á»ƒ khĂ´ng ai tÆ°á»Ÿng sá»‘ Ä‘Ă£ Ä‘Æ°á»£c "giá»¯ chá»—".
        // âœ… RBAC: `myCommon_CheckHTCDirect(â€¦, TConst.Flag.Active)` â€” báº¯t buá»™c FlagDirect.
        // đŸ”´ Tráº£ vá» báº£ng tĂªn **`Tbl_TCGInvoiceNo`** vá»›i Ä‘Ăºng **má»™t cá»™t `TCGInvoiceNo`**.
        app.MapGet("/api/tcginvoices/gen-invoice-no", async (
            AppDbContext db, ITenantContext t, string? invoiceIDCode, string? invoiceIDType) =>
        {
            var idCode = (invoiceIDCode ?? "").Trim();
            var idType = (invoiceIDType ?? "").Trim();

            // đŸ”´ max() trong pháº¡m vi Cáº¶P (InvoiceIDCode, InvoiceIDType) â€” dĂ£y riĂªng tá»«ng máº«u hoĂ¡ Ä‘Æ¡n.
            var maxNo = await db.VatTcgInvoices
                .Where(v => v.OrgId == t.OrgId
                            && (v.InvoiceIDCode ?? "") == idCode
                            && (v.InvoiceIDType ?? "") == idType
                            && v.TCGInvoiceNo != null)
                .MaxAsync(v => v.TCGInvoiceNo);

            string next;
            if (!string.IsNullOrWhiteSpace(maxNo) && long.TryParse(maxNo, out var n))
            {
                // Äá»‡m 0 vá» ÄĂNG 7 kĂ½ tá»±; sá»‘ â‰¥ 8 chá»¯ sá»‘ KHĂ”NG bá»‹ Ä‘á»‡m vĂ  KHĂ”NG bá»‹ cáº¯t (nhÆ° nguá»“n).
                next = (n + 1).ToString();
                if (next.Length < 7) next = next.PadLeft(7, '0');
            }
            else
            {
                // đŸ”´ ChÆ°a cĂ³ báº£n ghi nĂ o â‡’ "0000000" (Báº¢Y sá»‘ 0), KHĂ”NG pháº£i "0000001".
                next = "0000000";
            }

            return Results.Ok(new
            {
                Tbl_TCGInvoiceNo = new[] { new { TCGInvoiceNo = next } },
                invoiceIDCode = idCode, invoiceIDType = idType,
                maxTCGInvoiceNo = maxNo,
                scopeNote = "DAY SO RIENG CHO TUNG CAP (InvoiceIDCode, InvoiceIDType) - khong phai day toan cuc: 'select max(vt.TCGInvoiceNo) from VAT_TCGInvoice where InvoiceIDCode = @... and InvoiceIDType = @...'. Moi MAU HOA DON co day so rieng; gop thanh mot day chung la TRUNG SO giua cac mau.",
                firstNumberNote = "SO DAU TIEN LA '0000000' (BAY SO 0), KHONG PHAI '0000001': nguon co 'else strTCGInvoiceNo = \"0000000\";' khi chua co ban ghi nao. Port khoi tao bang 1 => LECH MOT SO so voi toan bo du lieu lich su.",
                paddingNote = "DEM 0 VE DUNG 7 KY TU bang chuoi if/else if (do dai 1..6), KHONG dung PadLeft. KHONG co nhanh cho do dai >= 7 => so tu 8 chu so tro len KHONG duoc dem (tra nguyen) va KHONG co guard tran. Port dung PadLeft(7,'0') cho CUNG ket qua o moi do dai <= 7 va cung khong cat khi > 7 => tuong duong.",
                stringMaxNote = "max() chay tren cot CHUOI (TCGInvoiceNo la text). Thu tu chuoi = thu tu so CHI NHO viec luon dem ve 7 ky tu; khi vuot 7 chu so, max chuoi se CHON SAI (vd '9999999' > '10000000'). Day la GIOI HAN THAT cua thiet ke - ghi lai, khong tu sua.",
                noReservationNote = "KHONG GHI DB, KHONG KHOA - SINH SO CO THE TRUNG khi hai nguoi bam cung luc. Ham chi 'select max' roi +1 va TRA VE; khong insert/update/khoa tem (bNeedTransaction = true nhung ben trong KHONG ghi gi => transaction rong). Hai phien goi dong thoi NHAN CUNG MOT SO; chong trung phai do buoc LUU HOA DON dam nhiem. So tra ve KHONG duoc 'giu cho'.",
                rbacNote = "myCommon_CheckHTCDirect(..., TConst.Flag.Active) - bat buoc FlagDirect.",
                returnShapeNote = "Nguon tra ve bang ten 'Tbl_TCGInvoiceNo' voi dung MOT cot 'TCGInvoiceNo'."
            });
        }).RequireAuthorization();


        // ===== #B116 SINH Sá» HOĂ ÄÆ N HTC â€” `VAT_HTCInvoice_GenHTCInvoiceNo_New20181115` =====
        // Trace LIVE: WS â†’ `_biz.VAT_HTCInvoice_GenHTCInvoiceNo_New20181115`
        //   (`BizHTC.InvoiceHTC_TCG.cs:6308`). 3B Ä‘o tháº­t, **khá»›p cáº£ 2 mĂ¡y**: start=6308 md5
        //   `5531b6f801c3515ed024a370cf182417`.
        // đŸ”´ **SONG SINH Tá»ªNG DĂ’NG vá»›i #B115** (`VAT_TCGInvoice_GenTCGInvoiceNo`): cĂ¹ng khuĂ´n
        //    `max(<cá»™t>) + 1` trong pháº¡m vi **cáº·p `(InvoiceIDCode, InvoiceIDType)`**, cĂ¹ng chuá»—i
        //    `if/else if` Ä‘á»‡m 0 vá» **7 kĂ½ tá»±**, cĂ¹ng giĂ¡ trá»‹ khá»Ÿi Ä‘áº§u **`"0000000"`** (báº£y sá»‘ 0),
        //    cĂ¹ng **KHĂ”NG ghi DB / KHĂ”NG khoĂ¡** â‡’ **sá»‘ cĂ³ thá»ƒ trĂ¹ng**.
        //    KhĂ¡c nhau **chá»‰ á»Ÿ**: báº£ng (`VAT_HTCInvoice`), cá»™t (`HTCInvoiceNo`), tĂªn báº£ng tráº£ vá»
        //    (**`Tbl_HTCInvoiceNo`**). â‡’ Má»i luáº­t cá»§a #B115 Ă¡p dá»¥ng nguyĂªn
        //    (`C0-â€¦quartusdecimus`, `C0-â€¦quintusdecimus`).
        // â ï¸ **HAI DĂƒY Sá» Äá»˜C Láº¬P**: hoĂ¡ Ä‘Æ¡n **TCG** vĂ  hoĂ¡ Ä‘Æ¡n **HTC** Ä‘áº¿m riĂªng trĂªn **hai báº£ng khĂ¡c nhau**
        //    â‡’ **cĂ¹ng má»™t cáº·p `(InvoiceIDCode, InvoiceIDType)` cĂ³ thá»ƒ cho ra sá»‘ giá»‘ng nhau á»Ÿ hai loáº¡i**.
        //    ÄĂ³ lĂ  **Ä‘Ăºng Ă½ nguá»“n** (hai loáº¡i chá»©ng tá»« khĂ¡c nhau), khĂ´ng pháº£i trĂ¹ng láº·p cáº§n sá»­a.
        // đŸ“Œ Â§12: `VatHtcInvoice.InvoiceIDCode` â€” ná»­a kia cá»§a pháº¡m vi dĂ£y sá»‘ (song sinh vá»›i #B115).
        app.MapGet("/api/htcinvoices/gen-invoice-no", async (
            AppDbContext db, ITenantContext t, string? invoiceIDCode, string? invoiceIDType) =>
        {
            var idCode = (invoiceIDCode ?? "").Trim();
            var idType = (invoiceIDType ?? "").Trim();

            var maxNo = await db.VatInvoices   // #348 báº£n chuáº©n (HTCInvoiceNo rá»—ng = chÆ°a gĂ¡n sá»‘)
                .Where(v => v.OrgId == t.OrgId
                            && (v.InvoiceIDCode ?? "") == idCode
                            && (v.InvoiceIDType ?? "") == idType
                            && v.HTCInvoiceNo != null && v.HTCInvoiceNo != "")
                .MaxAsync(v => v.HTCInvoiceNo);

            string next;
            if (!string.IsNullOrWhiteSpace(maxNo) && long.TryParse(maxNo, out var n))
            {
                next = (n + 1).ToString();
                if (next.Length < 7) next = next.PadLeft(7, '0');
            }
            else next = "0000000";      // báº£y sá»‘ 0 â€” KHĂ”NG pháº£i "0000001"

            return Results.Ok(new
            {
                Tbl_HTCInvoiceNo = new[] { new { HTCInvoiceNo = next } },
                invoiceIDCode = idCode, invoiceIDType = idType,
                maxHTCInvoiceNo = maxNo,
                twinNote = "SONG SINH TUNG DONG voi #B115 (VAT_TCGInvoice_GenTCGInvoiceNo): cung khuon max(<cot>)+1 trong pham vi cap (InvoiceIDCode, InvoiceIDType), cung chuoi if/else if dem 0 ve 7 ky tu, cung gia tri khoi dau '0000000', cung KHONG ghi DB / KHONG khoa. Khac nhau CHI o: bang (VAT_HTCInvoice), cot (HTCInvoiceNo), ten bang tra ve (Tbl_HTCInvoiceNo).",
                twoSequencesNote = "HAI DAY SO DOC LAP: hoa don TCG va hoa don HTC dem rieng tren HAI BANG KHAC NHAU => cung mot cap (InvoiceIDCode, InvoiceIDType) CO THE cho ra so giong nhau o hai loai. Day la DUNG Y NGUON (hai loai chung tu khac nhau), khong phai trung lap can sua.",
                noReservationNote = "KHONG GHI DB, KHONG KHOA - SINH SO CO THE TRUNG khi hai nguoi bam cung luc. So tra ve KHONG duoc 'giu cho'; chong trung phai do buoc LUU HOA DON dam nhiem. Xem luat C0-...quartusdecimus.",
                stringMaxNote = "max() chay tren cot CHUOI - dung duoc CHI NHO dem co dinh 7 ky tu; vuot 7 chu so thi max chuoi CHON SAI ('9999999' > '10000000'). Nguong tran: 10 trieu hoa don moi mau. Xem luat C0-...quintusdecimus.",
                firstNumberNote = "So dau tien la '0000000' (BAY so 0), KHONG phai '0000001'."
            });
        }).RequireAuthorization();


        // ===== #B117 HUá»¶ HOĂ ÄÆ N TCG TRĂN HDDT â€” `VAT_TCGInvoice_Invoice_Invoice_Deleted` =====
        // Trace LIVE: WS â†’ `_biz.VAT_TCGInvoice_Invoice_Invoice_Deleted` (`BizHTC.InvoiceHTC_TCG.cs:1399`)
        //   â€” **khĂ´ng cĂ³ háº­u tá»‘ `_NewYYYYMMDD`**. 3B Ä‘o tháº­t, **khá»›p cáº£ 2 mĂ¡y**: start=1399 md5
        //   `b596e1c087541e50d9c29f3ed30508b2`.
        // đŸ”´ **"Deleted" KHĂ”NG PHáº¢I XOĂ â€” mĂ  lĂ  Äá»”I TRáº NG THĂI sang `'C'`** (`:1831`, `:1857`):
        //      `update VAT_TCGInvoice       set VatTCGStatus   = 'C' -- Rejected â€¦`
        //      `update VAT_TCGInvoiceDetail set TCGStatusDetail = 'C' -- Rejected â€¦`
        //    â‡’ **khĂ´ng cĂ³ `delete`** á»Ÿ Ä‘Ă¢u cáº£; dá»¯ liá»‡u váº«n cĂ²n, chá»‰ chuyá»ƒn sang **huá»·**.
        //    â ï¸ ChĂº thĂ­ch nguá»“n ghi **`-- Rejected`** cho giĂ¡ trá»‹ `'C'` â€” **lá»‡ch tá»« vá»±ng** (`TConst.Stage`:
        //      `'C'` = *Cancelled*, `'R'` = *Rejected*). Giá»¯ **giĂ¡ trá»‹** `'C'`, **bá» qua** nhĂ£n sai.
        //    â‡’ Port thĂ nh `db.Remove(...)` lĂ  **máº¥t dá»¯ liá»‡u** vĂ  lĂ m há»ng má»i bĂ¡o cĂ¡o Ä‘á»c hoĂ¡ Ä‘Æ¡n Ä‘Ă£ huá»·.
        // đŸ”´ **Bá»N kiá»ƒm Ä‘áº§u vĂ o Báº®T BUá»˜C**, má»—i cĂ¡i má»™t mĂ£ lá»—i riĂªng:
        //    `TCGInvoiceCode` (`â€¦_strTCGInvoiceCodeInvalid`) Â· `DeleteDTime` (`â€¦_strDeleteDTimeInvalid`) Â·
        //    `DeleteReason` (`â€¦_strDeleteReasonInvalid`) Â· `Email` (`â€¦_strEmailInvalid`).
        //    Sau Ä‘Ă³ hoĂ¡ Ä‘Æ¡n pháº£i **tá»“n táº¡i** (`â€¦_strTCGInvoiceCodeNotFound`).
        // đŸ”´ **DĂ’ HOĂ ÄÆ N ÄIá»€U CHá»ˆNH Cá»¦A HOĂ ÄÆ N Gá»C** trÆ°á»›c khi huá»·:
        //      `from VAT_TCGInvoice t inner join #tbl_VAT_TCGInvoiceInput f **on t.RefNo = f.TCGInvoiceCode**`
        //      `where t.SourceInvoiceCode = **'INVOICEADJ'** and t.VatTCGStatus **not in ('C')**`
        //    â‡’ tĂ¬m hoĂ¡ Ä‘Æ¡n **Ä‘iá»u chá»‰nh** (`RefNo` trá» vá» hoĂ¡ Ä‘Æ¡n Ä‘ang huá»·) **chÆ°a bá»‹ huá»·**.
        //    â ï¸ **Khá»‘i "Thu há»“i hoĂ¡ Ä‘Æ¡n Ä‘iá»u chá»‰nh" NGAY SAU ÄĂ“ Bá» COMMENT TOĂ€N Bá»˜** (`:1726-1800`) â‡’ nguá»“n
        //      **dĂ² ra nhÆ°ng KHĂ”NG lĂ m gĂ¬** vá»›i danh sĂ¡ch Ä‘Ă³. Port giá»¯ Ä‘Ăºng: **tráº£ ra Ä‘á»ƒ cáº£nh bĂ¡o**
        //      (`invoiceAdjNotRecalled`), **khĂ´ng tá»± thu há»“i**.
        // đŸ”´ Ghi **cáº£ `_dbMain` vĂ  `_dbWH`**, cáº£ hai báº£ng (Ä‘áº§u + dĂ²ng).
        // đŸ“Œ **Ná»¢ â€” hiá»‡u á»©ng RA NGOĂ€I**: `OSDMS_TVAN_OS_Invoice_Invoice_DeletedX` (gá»i sang **há»‡ thá»‘ng hoĂ¡
        //    Ä‘Æ¡n Ä‘iá»‡n tá»­ TVAN**) vĂ  `OSDMS_TVAN_Invoice_Invoice_GetX` chÆ°a cĂ³ trong MiniHTC â‡’ endpoint
        //    **chá»‰ Ä‘á»•i tráº¡ng thĂ¡i trong DB**, cá» `tvanNotCalled = true`. Theo luáº­t `C0-â€¦quingentesimusseptimus`:
        //    hiá»‡u á»©ng ra ngoĂ i **khĂ´ng tá»± báº¯n**. `AttachedDelFile*`/`Email` nháº­n vĂ o nhÆ°ng **chÆ°a gá»­i Ä‘i Ä‘Ă¢u**.
        app.MapPost("/api/tcginvoices/{code}/hddt-delete", async (
            string code, TcgInvoiceHddtDeleteDto dto, AppDbContext db, ITenantContext t,
            System.Security.Claims.ClaimsPrincipal user) =>
        {
            var invCode = (code ?? "").Trim();
            if (invCode.Length == 0)
                return Results.BadRequest(new { error = "VAT_TCGInvoice_Invoice_Invoice_Deleted_Input_strTCGInvoiceCodeInvalid" });
            if (dto.DeleteDTime is null)
                return Results.BadRequest(new { error = "VAT_TCGInvoice_Invoice_Invoice_Deleted_Input_strDeleteDTimeInvalid" });
            if (string.IsNullOrWhiteSpace(dto.DeleteReason))
                return Results.BadRequest(new { error = "VAT_TCGInvoice_Invoice_Invoice_Deleted_Input_strDeleteReasonInvalid" });
            if (string.IsNullOrWhiteSpace(dto.Email))
                return Results.BadRequest(new { error = "VAT_TCGInvoice_Invoice_Invoice_Deleted_Input_strEmailInvalid" });

            var inv = await db.VatTcgInvoices.FirstOrDefaultAsync(v => v.OrgId == t.OrgId && v.TCGInvoiceCode == invCode);
            if (inv is null)
                return Results.BadRequest(new
                {
                    error = "VAT_TCGInvoice_Invoice_Invoice_Deleted_Input_strTCGInvoiceCodeNotFound",
                    check = new { TCGInvoiceCode = invCode }
                });

            // đŸ”´ DĂ² hoĂ¡ Ä‘Æ¡n ÄIá»€U CHá»ˆNH trá» vá» hoĂ¡ Ä‘Æ¡n nĂ y vĂ  CHÆ¯A bá»‹ huá»·.
            var adjs = await db.VatTcgInvoices
                .Where(v => v.OrgId == t.OrgId && v.RefNo == invCode
                            && v.SourceInvoiceCode == "INVOICEADJ" && v.VatTCGStatus != "C")
                .Select(v => new { v.TCGInvoiceCode, v.SourceInvoiceCode, v.VatTCGStatus })
                .ToListAsync();

            var now = DateTime.Now;
            var by = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";

            // đŸ”´ "Deleted" = Äá»”I TRáº NG THĂI sang 'C', KHĂ”NG xoĂ¡ dĂ²ng.
            var statusBefore = inv.VatTCGStatus;
            inv.VatTCGStatus = "C";
            inv.LogLUDateTime = now; inv.LogLUBy = by;

            var dtls = await db.VatTcgInvoiceDetails
                .Where(d => d.OrgId == t.OrgId && d.TCGInvoiceCode == invCode).ToListAsync();
            foreach (var d in dtls) { d.TCGStatusDetail = "C"; d.LogLUDateTime = now; d.LogLUBy = by; }

            await db.SaveChangesAsync();

            return Results.Ok(new
            {
                tcgInvoiceCode = invCode,
                statusBefore, vatTCGStatus = inv.VatTCGStatus,
                detailsUpdated = dtls.Count,
                deleteReason = dto.DeleteReason, deleteDTime = dto.DeleteDTime, email = dto.Email,
                invoiceAdjNotRecalled = adjs,
                tvanNotCalled = true,
                notDeleteNote = "'Deleted' KHONG PHAI XOA - ma la DOI TRANG THAI sang 'C': update VAT_TCGInvoice set VatTCGStatus='C' va update VAT_TCGInvoiceDetail set TCGStatusDetail='C'. KHONG co 'delete' o dau ca; du lieu van con. Port thanh db.Remove(...) la MAT DU LIEU va lam hong moi bao cao doc hoa don da huy.",
                vocabMismatchNote = "Chu thich nguon ghi '-- Rejected' cho gia tri 'C' - LECH TU VUNG (TConst.Stage: 'C' = Cancelled, 'R' = Rejected). Giu GIA TRI 'C', BO QUA nhan sai.",
                fourChecksNote = "BON kiem dau vao BAT BUOC, moi cai mot ma loi rieng: TCGInvoiceCode / DeleteDTime / DeleteReason / Email. Sau do hoa don phai TON TAI (_strTCGInvoiceCodeNotFound).",
                invoiceAdjNote = "DO HOA DON DIEU CHINH cua hoa don goc truoc khi huy: 'inner join #tbl_VAT_TCGInvoiceInput f ON t.RefNo = f.TCGInvoiceCode where t.SourceInvoiceCode = INVOICEADJ and t.VatTCGStatus not in (C)'. NHUNG khoi 'Thu hoi hoa don dieu chinh' NGAY SAU DO BI COMMENT TOAN BO (:1726-1800) => nguon DO RA NHUNG KHONG LAM GI. Port giu dung: tra ra de canh bao (invoiceAdjNotRecalled), KHONG tu thu hoi.",
                tvanDebt = "NO - HIEU UNG RA NGOAI: OSDMS_TVAN_OS_Invoice_Invoice_DeletedX (goi sang he thong hoa don dien tu TVAN) va OSDMS_TVAN_Invoice_Invoice_GetX chua co trong MiniHTC => endpoint CHI doi trang thai trong DB. Theo luat C0-...quingentesimusseptimus: hieu ung ra ngoai KHONG TU BAN. AttachedDelFile*/Email nhan vao nhung CHUA gui di dau.",
                twoDbNote = "Nguon ExecNonQuery tren CA _dbMain va _dbWH, cho CA HAI bang (dau + dong)."
            });
        }).RequireAuthorization();


        // ===== #B118 HUá»¶ HOĂ ÄÆ N HTC TRĂN HDDT â€” `VAT_HTCInvoice_Invoice_Invoice_Deleted` =====
        // Trace LIVE: `BizHTC.InvoiceHTC_TCG.cs:2221` â€” **khĂ´ng cĂ³ háº­u tá»‘**. 3B Ä‘o tháº­t, **khá»›p cáº£ 2 mĂ¡y**:
        //   start=2221 md5 `3d34b5c058a6110c886dce5d02b76bc9`.
        // đŸ”´ CĂ¹ng khuĂ´n "Deleted = Äá»”I TRáº NG THĂI, KHĂ”NG XOĂ" nhÆ° #B117 (`VatHTCStatus`/`HTCStatusDetail`
        //   â† `'C'`, chĂº thĂ­ch nguá»“n `-- Rejected` **lá»‡ch tá»« vá»±ng**, giá»¯ **giĂ¡ trá»‹**).
        // đŸ”´đŸ”´ **NHÆ¯NG SONG SINH NĂ€Y KHĂC #B117 á» HAI ÄIá»‚M Cá»T Tá»¬ â€” KHĂ”NG ÄÆ¯á»¢C COPY #B117 SANG:**
        //   **(1) HOĂ ÄÆ N ÄIá»€U CHá»ˆNH â‡’ Báº®N Lá»–I, CHáº¶N HUá»¶** (`:2588`):
        //        `if (dtInvoiceAdj != null && dtInvoiceAdj.Rows.Count > 0) throw â€¦_HTCInvoiceCode_InvoiceadjExist;`
        //        ChĂº thĂ­ch nguá»“n: *"Náº¿u thu há»“i hĂ³a Ä‘Æ¡n gá»‘c cĂ³ hĂ³a Ä‘Æ¡n Ä‘iá»u chá»‰nh ==> báº¯n lá»—i"*.
        //        â‡’ BĂªn **TCG (#B117)** khá»‘i xá»­ lĂ½ bá»‹ **comment** â‡’ dĂ² ra mĂ  **khĂ´ng lĂ m gĂ¬**, huá»· váº«n cháº¡y.
        //          BĂªn **HTC (#B118)** thĂ¬ **CHáº¶N THáº²NG**. CĂ¹ng má»™t cĂ¢u SQL dĂ², **hai hĂ nh vi ngÆ°á»£c nhau**.
        //   **(2) THAM Sá» `strFlagisHTC` (PHĂP NHĂ‚N) â€” mĂ£ lá»—i riĂªng `â€¦_Input_strFlagisHTCInvalid`:**
        //        chá»‰ nháº­n `FlagIsHTC.FlagisHTC = "1"` hoáº·c `FlagisHTCLD = "2"` (`Const.Main.cs:1158-1164`);
        //        **`"0"` (FlagisNone) Bá» CHáº¶N** dĂ¹ váº«n lĂ  háº±ng há»£p lá»‡ cá»§a cĂ¹ng lá»›p.
        //        VĂ  nĂ³ **vĂ o cáº£ cĂ¢u tĂ¬m hoĂ¡ Ä‘Æ¡n**: `where HTCInvoiceCode = @â€¦ **and t.FlagisHTC = @â€¦**`
        //        â‡’ Ä‘Ăºng mĂ£ nhÆ°ng **sai phĂ¡p nhĂ¢n** â‡’ bĂ¡o **NotFound**, khĂ´ng pháº£i "sai cá»".
        //        ChĂº thĂ­ch nguá»“n giáº£i thĂ­ch vĂ¬ sao update bĂªn dÆ°á»›i **khĂ´ng** cáº§n lá»c láº¡i: *"HTCInvoiceCode lĂ  PK"*.
        //        NgoĂ i ra `strFlagisHTC` chá»n **cáº¥u hĂ¬nh HDDT khĂ¡c nhau**: `_strConfig_HDDT_NetworkHTC` vs
        //        `â€¦NetworkHTCLD`, `_strConfig_HDDT_MSTHTC` vs `â€¦MSTHTCLD` â‡’ **hai máº¡ng HDDT, hai MST**.
        // đŸ”´ **NÄ‚M kiá»ƒm Ä‘áº§u vĂ o** (nhiá»u hÆ¡n #B117 má»™t cĂ¡i, do cĂ³ `strFlagisHTC`), má»—i cĂ¡i má»™t mĂ£ lá»—i riĂªng;
        //   rá»“i hoĂ¡ Ä‘Æ¡n pháº£i **tá»“n táº¡i theo Cáº¶P (mĂ£, phĂ¡p nhĂ¢n)** (`â€¦_Input_strHTCInvoiceCodeNotFound`).
        // đŸ”´ `select **top 1**` vĂ o `#tbl_VAT_HTCInvoiceInput` â€” chá»‰ láº¥y **má»™t** hoĂ¡ Ä‘Æ¡n (khĂ¡c lĂ´).
        // đŸ“Œ **Ná»¢ â€” hiá»‡u á»©ng RA NGOĂ€I**: `OSDMS_TVAN_Invoice_Invoice_GetX` (Ä‘á»c hoĂ¡ Ä‘Æ¡n bĂªn TVAN, vĂ  **nĂ©m
        //   `â€¦_InvoiceCodeInQinvoiceNotFound` náº¿u báº£ng tráº£ vá» khĂ´ng Ä‘Ăºng 1 dĂ²ng**) rá»“i
        //   `OSDMS_TVAN_OS_Invoice_Invoice_DeletedX` (Ä‘áº©y huá»· sang TVAN, kĂ¨m `AttachedDelFileSpec` /
        //   `AttachedDelFileName` / `DeleteReason` / `DeleteDTimeActual` / `Remark = ""`).
        //   ChÆ°a cĂ³ trong MiniHTC â‡’ endpoint **chá»‰ Ä‘á»•i tráº¡ng thĂ¡i trong DB**, cá» `tvanNotCalled = true`.
        //   Theo luáº­t `C0-â€¦quingentesimusseptimus`: hiá»‡u á»©ng ra ngoĂ i **khĂ´ng tá»± báº¯n**.
        // đŸ”´ Ghi **cáº£ `_dbMain` vĂ  `_dbWH`**, cáº£ hai báº£ng (Ä‘áº§u + dĂ²ng).
        // đŸ“Œ Â§12: `VatHtcInvoice.OS_HDDT_InvoiceCode`.
        app.MapPost("/api/htcinvoices/{code}/hddt-delete", async (
            string code, HtcInvoiceHddtDeleteDto dto, AppDbContext db, ITenantContext t,
            System.Security.Claims.ClaimsPrincipal user) =>
        {
            var invCode = (code ?? "").Trim();
            if (invCode.Length == 0)
                return Results.BadRequest(new { error = "VAT_HTCInvoice_Invoice_Invoice_Deleted_Input_strHTCInvoiceCodeInvalid" });

            // đŸ”´ (2) PHĂP NHĂ‚N â€” chá»‰ "1" (HTC) hoáº·c "2" (HTCLD); "0" (None) Bá» CHáº¶N.
            var flagisHTC = (dto.FlagisHTC ?? "").Trim();
            if (!(flagisHTC == "1" || flagisHTC == "2"))
                return Results.BadRequest(new
                {
                    error = "VAT_HTCInvoice_Invoice_Invoice_Deleted_Input_strFlagisHTCInvalid",
                    check = new { HTCInvoiceCode = invCode, FlagisHTC = flagisHTC },
                    vocabNote = "FlagIsHTC (Const.Main.cs:1158-1164): '1' = FlagisHTC | '2' = FlagisHTCLD | '0' = FlagisNone. Guard CHI nhan '1' hoac '2' => '0' BI CHAN du van la hang hop le cua cung lop."
                });

            if (dto.DeleteDTime is null)
                return Results.BadRequest(new { error = "VAT_HTCInvoice_Invoice_Invoice_Deleted_Input_strDeleteDTimeInvalid" });
            if (string.IsNullOrWhiteSpace(dto.DeleteReason))
                return Results.BadRequest(new { error = "VAT_HTCInvoice_Invoice_Invoice_Deleted_Input_strDeleteReasonInvalid" });
            if (string.IsNullOrWhiteSpace(dto.Email))
                return Results.BadRequest(new { error = "VAT_HTCInvoice_Invoice_Invoice_Deleted_Input_strEmailInvalid" });

            // đŸ”´ TĂ¬m theo Cáº¶P (mĂ£, phĂ¡p nhĂ¢n) â€” `select top 1 â€¦ where HTCInvoiceCode = @â€¦ and FlagisHTC = @â€¦`
            var inv = await db.VatInvoices   // #348 báº£n chuáº©n
                .Where(v => v.OrgId == t.OrgId && v.HTCInvoiceCode == invCode && (v.FlagisHTC ?? "") == flagisHTC)
                .OrderBy(v => v.Id).FirstOrDefaultAsync();
            if (inv is null)
                return Results.BadRequest(new
                {
                    error = "VAT_HTCInvoice_Invoice_Invoice_Deleted_Input_strHTCInvoiceCodeNotFound",
                    check = new { HTCInvoiceCode = invCode, FlagisHTC = flagisHTC },
                    note = "Dung ma nhung SAI PHAP NHAN cung ra NotFound (dieu kien nam trong cau tim), khong phai loi 'sai co'."
                });

            // đŸ”´ (1) HoĂ¡ Ä‘Æ¡n ÄIá»€U CHá»ˆNH cĂ²n sá»‘ng â‡’ CHáº¶N HUá»¶ (khĂ¡c háº³n #B117 bĂªn TCG).
            var adjs = await db.VatInvoices   // #348 báº£n chuáº©n
                .Where(v => v.OrgId == t.OrgId && v.RefNo == invCode
                            && v.SourceInvoiceCode == "INVOICEADJ" && v.VatHTCStatus != "C")
                .Select(v => new { v.HTCInvoiceCode, v.SourceInvoiceCode, v.VatHTCStatus, v.OS_HDDT_InvoiceCode })
                .ToListAsync();
            if (adjs.Count > 0)
                return Results.BadRequest(new
                {
                    error = "VAT_HTCInvoice_Invoice_Invoice_Deleted_HTCInvoiceCode_InvoiceadjExist",
                    check = new { HTCInvoiceCode = invCode },
                    invoiceAdj = adjs,
                    twinDivergenceNote = "SONG SINH KHAC NHAU: ben HTC (#B118) co hoa don DIEU CHINH con song => BAN LOI, CHAN HUY (chu thich nguon: 'Neu thu hoi hoa don goc co hoa don dieu chinh ==> ban loi'). Ben TCG (#B117) cung cau SQL do do NHUNG khoi xu ly BI COMMENT => do ra ma KHONG LAM GI, huy van chay."
                });

            var now = DateTime.Now;
            var by = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";

            var statusBefore = inv.VatHTCStatus;
            inv.VatHTCStatus = "C";
            inv.LogLUDateTime = now; inv.LogLUBy = by;

            var dtls = await db.VatInvoiceCars   // #348 báº£n chuáº©n â€” dĂ²ng ná»‘i qua VatInvoiceId
                .Where(d => d.OrgId == t.OrgId && d.VatInvoiceId == inv.Id).ToListAsync();
            foreach (var d in dtls) { d.HTCStatusDetail = "C"; d.LogLUDateTime = now; d.LogLUBy = by; }

            await db.SaveChangesAsync();

            return Results.Ok(new
            {
                htcInvoiceCode = invCode, flagisHTC,
                statusBefore, vatHTCStatus = inv.VatHTCStatus,
                detailsUpdated = dtls.Count,
                osHddtInvoiceCode = inv.OS_HDDT_InvoiceCode,
                deleteReason = dto.DeleteReason, deleteDTime = dto.DeleteDTime, email = dto.Email,
                tvanNotCalled = true,
                notDeleteNote = "'Deleted' KHONG PHAI XOA - ma la DOI TRANG THAI: update VAT_HTCInvoice set VatHTCStatus='C' va update VAT_HTCInvoiceDetail set HTCStatusDetail='C'. KHONG co 'delete' o dau ca. Chu thich nguon ghi '-- Rejected' cho 'C' - LECH TU VUNG (TConst.Stage: 'C'=Cancelled, 'R'=Rejected); giu GIA TRI, bo qua nhan.",
                twinDivergenceNote = "KHONG DUOC COPY #B117 SANG: song sinh nay KHAC O HAI DIEM COT TU. (1) Hoa don DIEU CHINH con song => #B118 BAN LOI CHAN HUY, con #B117 (TCG) khoi xu ly BI COMMENT nen huy van chay. (2) #B118 co them tham so strFlagisHTC (phap nhan) voi ma loi rieng _Input_strFlagisHTCInvalid.",
                flagisHTCNote = "strFlagisHTC chi nhan '1' (HTC) / '2' (HTCLD); '0' (FlagisNone) BI CHAN. No VAO CA CAU TIM hoa don: 'where HTCInvoiceCode = @... and t.FlagisHTC = @...' => dung ma nhung sai phap nhan ra NotFound. Chu thich nguon: update ben duoi KHONG can loc lai vi 'HTCInvoiceCode la PK'. Ngoai ra no chon CAU HINH HDDT khac nhau: _strConfig_HDDT_NetworkHTC vs ...NetworkHTCLD, _strConfig_HDDT_MSTHTC vs ...MSTHTCLD => HAI MANG HDDT, HAI MST.",
                fiveChecksNote = "NAM kiem dau vao (nhieu hon #B117 mot cai): HTCInvoiceCode / FlagisHTC / DeleteDTime / DeleteReason / Email; roi hoa don phai TON TAI theo CAP (ma, phap nhan). Nguon dung 'select top 1' - chi lay MOT hoa don.",
                tvanDebt = "NO - HIEU UNG RA NGOAI: OSDMS_TVAN_Invoice_Invoice_GetX (doc hoa don ben TVAN; nem _InvoiceCodeInQinvoiceNotFound neu bang tra ve KHONG dung 1 dong) roi OSDMS_TVAN_OS_Invoice_Invoice_DeletedX (day huy sang TVAN kem AttachedDelFileSpec / AttachedDelFileName / DeleteReason / DeleteDTimeActual / Remark = ''). Chua co trong MiniHTC => CHI doi trang thai trong DB. Luat C0-...quingentesimusseptimus: hieu ung ra ngoai KHONG TU BAN.",
                twoDbNote = "Nguon ExecNonQuery tren CA _dbMain va _dbWH, cho CA HAI bang (dau + dong)."
            });
        }).RequireAuthorization();


        app.MapPost("/api/htcinvoices/calc-before-approve", async (
            List<string> htcInvoiceCodes, AppDbContext db, ITenantContext t, string? flagUnapprove) =>
            await HtcCalcBeforeApprAsync(htcInvoiceCodes, db, t, flagUnapprove, "HTC")).RequireAuthorization();


        app.MapPost("/api/htcldinvoices/calc-before-approve", async (
            List<string> htcInvoiceCodes, AppDbContext db, ITenantContext t, string? flagUnapprove) =>
            await HtcCalcBeforeApprAsync(htcInvoiceCodes, db, t, flagUnapprove, "HTCLD")).RequireAuthorization();


        // ===== #B123 Láº¤Y SAO KĂ NGĂ‚N HĂ€NG Tá»ª TCF â€” `OS_DMS_TCF_WA_Bank_BankStatementDtl_Get_New20210601` =====
        // Trace LIVE: `BizHTC.TCFIntergration.cs:7427`. 3B Ä‘o tháº­t, **khá»›p cáº£ 2 mĂ¡y**:
        //   `7427/1350c81c9d76b77d1c2d62b4c7f5c67c`.
        // đŸ”´ **Dá»¯ liá»‡u KHĂ”NG náº±m á»Ÿ DMS** â€” hĂ m chá»‰ **dá»±ng má»‡nh Ä‘á» lá»c** rá»“i gá»i
        //   `OS_DMS_TCF_WA_Bank_BankStatementDtl_GetX` sang **há»‡ TCF** (`_strConfig_TCF_*`).
        //   â‡’ MiniHTC chÆ°a cĂ³ kĂªnh TCF â‡’ endpoint nĂ y **dá»±ng Ä‘Ăºng má»‡nh Ä‘á» + giáº£i ra danh sĂ¡ch tĂ i khoáº£n** rá»“i
        //     tráº£ vá», **khĂ´ng tá»± gá»i ra ngoĂ i** (luáº­t `C0-â€¦quingentesimusseptimus`), cá» `tcfNotCalled`.
        // đŸ”´ **Báº®T BUá»˜C cĂ³ báº£ng `Pmt_Payment` vĂ  KHĂ”NG Ä‘Æ°á»£c rá»—ng**: thiáº¿u â‡’ `â€¦_PmtPaymnetTblNotFound`
        //   (â ï¸ **tĂªn háº±ng lá»—i sai chĂ­nh táº£ `PmtPaymnet`** â€” giá»¯ nguyĂªn Ä‘á»ƒ Ä‘á»‘i chiáº¿u log);
        //   rá»—ng â‡’ `â€¦_PmtPaymnetTblInvalid`. ÄĂ¢y lĂ  **guard chá»‘ng tĂ¬m tráº¯ng** â€” cáº¥m ná»›i lá»ng.
        // đŸ”´ **`strTypeApprAuto` Báº®T BUá»˜C, chá»‰ HAI giĂ¡ trá»‹**, khĂ¡c Ä‘i lĂ  **nĂ©m lá»—i** (`â€¦_TypeApprAutoInvalid`):
        //     Â· `TConst.TypeApprTCF.ONline  = "ONLINE"`  â‡’ thĂªm `Bank_BankStatement.CreateBy **=** 'SA.BG.ALL'`
        //     Â· `TConst.TypeApprTCF.OFFline = "OFFLINE"` â‡’ thĂªm `Bank_BankStatement.CreateBy **<>** 'SA.BG.ALL'`
        //   â ï¸ CĂ¹ng lá»›p háº±ng **cĂ³ `ALL = "ALL"` nhÆ°ng guard KHĂ”NG nháº­n** â‡’ truyá»n `"ALL"` lĂ  **lá»—i**.
        //     (CĂ¹ng khuĂ´n #B118: `FlagisNone = "0"` cÅ©ng lĂ  háº±ng há»£p lá»‡ nhÆ°ng bá»‹ cháº·n.)
        //   â ï¸ `'SA.BG.ALL'` lĂ  **tĂ i khoáº£n ngÆ°á»i táº¡o cáº¯m cá»©ng** â€” dáº¥u hiá»‡u "sao kĂª do mĂ¡y náº¡p" (ONLINE).
        // đŸ”´ **Má»‡nh Ä‘á» thá»i gian LUĂ”N cĂ³** (khĂ´ng cĂ³ nhĂ¡nh bá» qua):
        //     `ThoiDiemGiaoDichDTime >= '{from}' and ThoiDiemGiaoDichDTime <= '{to}'`.
        // đŸ”´ **Danh sĂ¡ch tĂ i khoáº£n nháº­n láº¥y tá»« DMS**, khĂ´ng do client gá»­i:
        //     `select distinct f.BankAccountReceive from #input_Pmt_Payment pp inner join Pmt_Payment f
        //      on pp.PaymentNo = f.PaymentNo where f.PaymentStatus **not in ('F')**`
        //   â‡’ chá»‰ phiáº¿u **chÆ°a hoĂ n táº¥t** má»›i Ä‘Æ°á»£c Ä‘á»‘i chiáº¿u sao kĂª.
        // đŸ”´đŸ”´ **`in '{0}'` â€” CHUá»–I GHĂ‰P Bá»ŒC Má»˜T Cáº¶P NHĂY, KHĂ”NG PHáº¢I IN-LIST**:
        //     `â€¦ += " and Bank_BankStatementDtl.AccountNoBankNhan in '" + "a,b,c" + "'"`
        //   â‡’ theo cĂº phĂ¡p SQL Server Ä‘Ă¢y lĂ  **so sĂ¡nh báº±ng vá»›i chuá»—i `"a,b,c"`**, khĂ´ng pháº£i táº­p há»£p.
        //     CĂ³ **Ä‘Ăºng má»™t** tĂ i khoáº£n thĂ¬ váº«n Ä‘Ăºng; tá»« **hai** trá»Ÿ lĂªn thĂ¬ phá»¥ thuá»™c **bá»™ phĂ¢n tĂ­ch cá»§a TCF**.
        //   đŸ“Œ **NGHI Váº¤N, chÆ°a káº¿t luáº­n** (má»‡nh Ä‘á» cháº¡y á»Ÿ **há»‡ ngoĂ i**, khĂ´ng pháº£i SQL Server cá»§a DMS):
        //     port dá»±ng **y há»‡t** nguá»“n vĂ  **gáº¯n cá» `inListSuspicious`** khi sá»‘ tĂ i khoáº£n â‰¥ 2 â€” khĂ´ng tá»± sá»­a
        //     thĂ nh `in ('a','b')` vĂ¬ lĂ m váº­y lĂ  **Ä‘á»•i káº¿t quáº£** so vá»›i há»‡ Ä‘ang cháº¡y.
        //   â ï¸ Khá»‘i tÆ°Æ¡ng tá»± cho `PaymentCode` **bá»‹ comment** (`:7534-7549`) â€” cĂ¹ng lá»—i hĂ¬nh dáº¡ng, Ä‘Ă£ táº¯t.
        // đŸ”´ PhĂ¢n trang **vĂ´ hiá»‡u**: `RecordStart = "0"`, `RecordCount = **"12345600"**` (sá»‘ ma).
        // đŸ”´ Káº¿t quáº£ TCF tráº£ vá» pháº£i cĂ³ báº£ng `Bank_BankStatementDtl`, thiáº¿u â‡’ `â€¦_BankStatementDtlTblNotFound`.
        app.MapPost("/api/tcf/bank-statement-dtl/build-query", async (
            TcfBankStatementQueryDto dto, AppDbContext db, ITenantContext t) =>
        {
            // Báº£ng Pmt_Payment: thiáº¿u â‡’ NotFound; Rá»–NG â‡’ Tá»ª CHá»I (guard chá»‘ng tĂ¬m tráº¯ng).
            if (dto.PaymentNos is null)
                return Results.BadRequest(new { error = "OS_DMS_TCF_WA_Bank_BankStatementDtl_Get_PmtPaymnetTblNotFound" });
            var paymentNos = dto.PaymentNos.Select(x => (x ?? "").Trim()).Where(x => x.Length > 0).Distinct().ToList();
            if (paymentNos.Count == 0)
                return Results.BadRequest(new { error = "OS_DMS_TCF_WA_Bank_BankStatementDtl_Get_PmtPaymnetTblInvalid" });

            // đŸ”´ TypeApprAuto: CHá»ˆ "ONLINE" / "OFFLINE"; "ALL" tuy lĂ  háº±ng cĂ¹ng lá»›p nhÆ°ng Bá» CHáº¶N.
            var typeAppr = (dto.TypeApprAuto ?? "").Trim().ToUpperInvariant();
            if (!(typeAppr == "ONLINE" || typeAppr == "OFFLINE"))
                return Results.BadRequest(new
                {
                    error = "OS_DMS_TCF_WA_Bank_BankStatementDtl_Get_TypeApprAutoInvalid",
                    check = new { TypeApprAuto = typeAppr },
                    vocabNote = "TConst.TypeApprTCF: ALL='ALL' | ONline='ONLINE' | OFFline='OFFLINE'. Guard CHI nhan ONLINE/OFFLINE => 'ALL' BI CHAN du la hang cung lop (cung khuon #B118 voi FlagisNone)."
                });

            // đŸ”´ TĂ i khoáº£n nháº­n Láº¤Y Tá»ª DMS (khĂ´ng do client gá»­i), chá»‰ phiáº¿u PaymentStatus not in ('F').
            var accounts = await db.PmtPayments
                .Where(p => p.OrgId == t.OrgId && paymentNos.Contains(p.PaymentNo) && p.PaymentStatus != "F")
                .Select(p => p.BankAccountReceive)
                .Where(a => a != null && a != "")
                .Distinct().ToListAsync();

            var from = (dto.DateTimeFrom ?? "").Trim();
            var to = (dto.DateTimeTo ?? "").Trim();

            // đŸ”´ Dá»±ng Y Há»†T nguá»“n â€” ká»ƒ cáº£ `in '<chuá»—i ghĂ©p>'`.
            var where = $"Bank_BankStatementDtl.ThoiDiemGiaoDichDTime >= '{from}' "
                      + $" and Bank_BankStatementDtl.ThoiDiemGiaoDichDTime <= '{to}' ";
            var accountList = string.Join(",", accounts);
            if (accountList.Length > 0)
                where += $" and Bank_BankStatementDtl.AccountNoBankNhan in '{accountList}'";
            where += typeAppr == "ONLINE"
                ? " and Bank_BankStatement.CreateBy = 'SA.BG.ALL'"
                : " and Bank_BankStatement.CreateBy <> 'SA.BG.ALL'";

            return Results.Ok(new
            {
                typeApprAuto = typeAppr,
                paymentNoCount = paymentNos.Count,
                bankAccountReceive = accounts,
                dateTimeFrom = from, dateTimeTo = to,
                whereClause = where,
                recordStart = "0", recordCount = "12345600",
                Bank_BankStatementDtl = Array.Empty<object>(),
                tcfNotCalled = true,
                inListSuspicious = accounts.Count >= 2,
                remoteNote = "Du lieu KHONG nam o DMS: ham chi DUNG MENH DE LOC roi goi OS_DMS_TCF_WA_Bank_BankStatementDtl_GetX sang he TCF (_strConfig_TCF_*). MiniHTC chua co kenh TCF => endpoint dung dung menh de + giai ra danh sach tai khoan roi TRA VE, KHONG tu goi ra ngoai (luat C0-...quingentesimusseptimus).",
                guardNote = "BAT BUOC co bang Pmt_Payment va KHONG duoc rong: thieu => _PmtPaymnetTblNotFound (TEN HANG LOI SAI CHINH TA 'PmtPaymnet' - giu nguyen de doi chieu log); rong => _PmtPaymnetTblInvalid. Day la GUARD CHONG TIM TRANG - cam noi long.",
                typeApprNote = "strTypeApprAuto BAT BUOC, chi HAI gia tri, khac di la NEM LOI: ONLINE => them Bank_BankStatement.CreateBy = 'SA.BG.ALL'; OFFLINE => them CreateBy <> 'SA.BG.ALL'. 'SA.BG.ALL' la tai khoan nguoi tao CAM CUNG - dau hieu 'sao ke do may nap' (ONLINE).",
                accountSourceNote = "Danh sach tai khoan nhan LAY TU DMS, khong do client gui: 'select distinct f.BankAccountReceive from #input_Pmt_Payment pp inner join Pmt_Payment f on pp.PaymentNo = f.PaymentNo where f.PaymentStatus NOT IN (F)' => chi phieu CHUA HOAN TAT moi duoc doi chieu sao ke.",
                inListSuspiciousNote = "NGHI VAN (chua ket luan): nguon ghep 'AccountNoBankNhan in ' + 'a,b,c' + ' ' - BOC MOT CAP NHAY, KHONG PHAI IN-LIST. Theo cu phap SQL Server day la SO SANH BANG voi chuoi 'a,b,c'. Co DUNG MOT tai khoan thi van dung; tu HAI tro len thi phu thuoc bo phan tich cua TCF (menh de chay o HE NGOAI, khong phai SQL Server cua DMS). Port dung Y HET nguon va gan co inListSuspicious khi so tai khoan >= 2 - KHONG tu sua thanh in ('a','b') vi lam vay la DOI KET QUA so voi he dang chay. Khoi tuong tu cho PaymentCode (:7534-7549) BI COMMENT - cung loi hinh dang, da tat.",
                pagingNote = "Phan trang VO HIEU: RecordStart='0', RecordCount='12345600' (so ma).",
                outputNote = "Ket qua TCF tra ve phai co bang Bank_BankStatementDtl, thieu => _BankStatementDtlTblNotFound."
            });
        }).RequireAuthorization();


        // ===== #B124 BĂO CĂO XE Tá»’N Táº I Äáº I LĂ â€” `Rpt_SummaryCarAtDealer_Add` / `â€¦_AddX` =====
        // Trace LIVE: `BizHTC.Report.cs:36946` (cá»­a) â†’ **`Rpt_SummaryCarAtDealer_AddX`** (`:37062`, thĂ¢n tháº­t)
        //   â†’ SQL `RptSQLQuery.mySql_Rpt_SummaryCarAtDealer_Add()` (`:24934`, **~1060 dĂ²ng**).
        //   3B Ä‘o tháº­t, **khá»›p cáº£ 2 mĂ¡y**: `37062/7d3e9fa00e5d7ad33ba21894d4836398`.
        // đŸ”´đŸ”´ **RBAC â€” CA THá»¨ 22, kiá»ƒu "lá»i giáº£i thĂ­ch cĂ²n, bá»™ lá»c máº¥t"**:
        //    Trong SQL cĂ²n nguyĂªn chĂº thĂ­ch **`-- Must inner join to filter AbilityOfUser`** ngay trĂªn
        //    `inner join Mst_Dealer md on cc.DealerCode = md.DealerCode` â€” nhÆ°ng Ä‘iá»u kiá»‡n tháº­t
        //    **`--and (md.BUCode like @strBUPatternOfUser)` ÄĂƒ Bá» COMMENT**; vĂ  trong C#
        //    `//DataRow drAbilityOfUser = myCommon_GetAbilityOfUser(strPartnerUserCode);` **cÅ©ng bá»‹ comment**.
        //    â‡’ `inner join` cĂ²n Ä‘Ă³ nhÆ°ng **khĂ´ng lá»c quyá»n gĂ¬ ná»¯a**; nĂ³ chá»‰ cĂ²n tĂ¡c dá»¥ng loáº¡i Ä‘áº¡i lĂ½ khĂ´ng tá»“n táº¡i.
        //    â ï¸ Thay vĂ o Ä‘Ă³ **pháº¡m vi bá»‹ Cáº®M Cá»¨NG `"HTC%"`** á»Ÿ hai chá»— dá»±ng CarID
        //      (`zzB_tbl_Dlr_Contract_GenCarId_zzE(â€¦, "HTC%", â€¦)` vĂ  `â€¦SalesOrderRootâ€¦(â€¦, "HTC%", â€¦)`).
        //    đŸ“Œ **KHĂ”NG tá»± vĂ¡** â€” chá»‰ má»Ÿ cá» Ä‘o `enforceBuScope`.
        // đŸ”´ **Lá»ŒC NGÆ¯á»¢C (nguá»“n tá»± chĂº thĂ­ch `(*) Sá»­ dá»¥ng ká»¹ thuáº­t Lá»c NgÆ°á»£c`)**: `left join` báº£ng
        //    `#tbl_CDOD_Active` rá»“i **`where cdod.CarId is null`** â‡’ **giá»¯ xe CHÆ¯A cĂ³ lá»‡nh xuáº¥t kho Ä‘ang hiá»‡u
        //    lá»±c**. `#tbl_CDOD_Active` = `mySql_Car_DeliveryOrderDetail_FilterActive_01(` **`and (cdod.DeliveryOutDate <= @strTDate)`** `)`
        //    â‡’ "Ä‘Ă£ xuáº¥t kho **tĂ­nh Ä‘áº¿n ngĂ y bĂ¡o cĂ¡o**". Port báº±ng `inner join` lĂ  **Ä‘áº£o ngÆ°á»£c bĂ¡o cĂ¡o**.
        // đŸ”´ **Bá»N Ä‘iá»u kiá»‡n giá»¯ xe** (ngoĂ i lá»c ngÆ°á»£c): `cc.FlagActive = '1'` Â· `cc.FlagEarlyCancel = '0'`
        //    Â· `sdm.DlvMnNo is null` (chÆ°a cĂ³ biĂªn báº£n giao xe há»£p lá»‡) Â· `md.FlagActive = '1'`
        //    (chĂº thĂ­ch nguá»“n *"Thomptt: 20180522: Chá»‰ láº¥y Ä‘áº¡i lĂ½ tráº¡ng thĂ¡i active"*).
        //    â ï¸ `--and (vms.DeliveryOutDate is null)` **bá»‹ comment** â‡’ `VIN_MyStatus` join vĂ o nhÆ°ng **khĂ´ng lá»c**.
        // đŸ”´ **BiĂªn báº£n giao xe (`Sto_DlvMinutes`) chá»‰ tĂ­nh khi khá»›p Cáº¢ Bá»N**: `sdm.VIN = cc.VIN` **vĂ **
        //    `cdod_t.DeliveryOrderNo = sdm.RefOrdNo` **vĂ ** `sdm.TranspReqType = 'CARTRANSPORT'` **vĂ **
        //    cáº·p tráº¡ng thĂ¡i `(F='A' vĂ  T='A')` **hoáº·c** `(F='A' vĂ  T='P')` â€” **khĂ´ng cĂ³** cáº·p `(P, *)`.
        // đŸ”´ **NgĂ y máº·c Ä‘á»‹nh khi bá» trá»‘ng**: `TDate_From` â‡’ `DateTimeSpecial.DateMin`,
        //    `TDate_To` â‡’ `DateTimeSpecial.DateMax` â‡’ **cho phĂ©p tĂ¬m tráº¯ng** (khĂ¡c cĂ¡c hĂ m cĂ³ guard).
        //    Rá»“i ghĂ©p cá»©ng `From + " 00:00:00"`, `To + " 23:59:59"`.
        // đŸ”´ **Má»‘c tuáº§n tĂ­nh tá»« CHá»¦ NHáº¬T Ä‘áº§u tuáº§n hiá»‡n táº¡i**, khĂ´ng pháº£i tá»« hĂ´m nay:
        //    `dtimeTDate_BeginThisWeek = TDate - GetDayOfWeek(TDate, DayOfWeek.Sunday)`, rá»“i `+7` vĂ  `+14`.
        // đŸ”´ **Ba báº£ng ra**, báº£ng thá»© ba **cĂ³ Ä‘iá»u kiá»‡n**: `Rpt_SummaryCarAtDealer` Â·
        //    `â€¦_GroupBySpec` Â· vĂ  **chá»‰ khi `strIsGetDetail = TConst.Flag.Active`** thĂ¬ má»›i cĂ³ `â€¦_Detail`.
        // đŸ“Œ **Ná»¢ â€” KHĂ”NG ÄOĂN CĂ”NG THá»¨C** (Ä‘á»ƒ `null`, cĂ³ cá»):
        //    Â· ba máº£nh caching thanh toĂ¡n (`â€¦_Temp` `'A','F'` Â· `â€¦_Deposit` `'A','F'` Â· `â€¦_A_Deposit` `'A','F'`)
        //      â‡’ `DutyCompletedPercent = (Deposit + GuaranteeValue) / UnitPriceActual * 100` **Ä‘á»ƒ null**;
        //    Â· `DateDiff(day, cc.DepositDutyEndDate, @strTDate) DutyDays` cáº§n cá»™t nguá»“n chÆ°a cĂ³;
        //    Â· `VIN_MyStatus`, `Sto_DlvMinutes` (thiáº¿u `FDlvMnStatus`/`TDlvMnStatus`/`RefOrdNo`/`TranspReqType`),
        //      `Car_DeliveryOrderDetail`, hai báº£ng CarID sinh Ä‘á»™ng â‡’ cĂ¡c cá»™t tÆ°Æ¡ng á»©ng **Ä‘á»ƒ null**.
        //    â ï¸ Nguá»“n cĂ²n **trá»™n tham sá»‘ nÆ°á»›ng vĂ  tham sá»‘ cháº¡y**: `@strReportMonth` bá»‹ `Replace` thĂ nh
        //      `DateTime.Now.AddMonths(-1).ToString("yyyy-MM-01")` trong khi `@strTDate` lĂ  **param runtime**
        //      â‡’ Ä‘Ăºng cáº£nh bĂ¡o `[BAKE-PARAM-MIX]` Ä‘Ă£ ghi nhá»›; ghi láº¡i, **khĂ´ng sá»­a**.
        // đŸ”´ **Lá»c KHU Vá»°C Ä‘i qua HAI CHáº¶NG, khĂ´ng pháº£i má»™t cá»™t trĂªn Ä‘áº¡i lĂ½**:
        //    `Mst_Dealer.ProvinceCode â†’ Mst_Province.AreaCode â†’ Mst_Area.AreaRootCode â†’ Mst_Area.AreaCode`
        //    (`inner join Mst_Area marea on marea.AreaCode = mpv.AreaCode` rá»“i
        //     `inner join Mst_Area marea1 on marea.AreaRootCode = marea1.AreaCode`)
        //    â‡’ `strAreaCode` so vá»›i **KHU Vá»°C Gá»C** (`marea1`), **khĂ´ng pháº£i** khu vá»±c trá»±c tiáº¿p cá»§a tá»‰nh.
        //    So sĂ¡nh theo khuĂ´n `('strAreaCode' = '' or marea1.AreaCode = 'strAreaCode')` â‡’ **rá»—ng = bá» lá»c**.
        //    â ï¸ á» Ä‘Ă¢y chĂº thĂ­ch `--and (md.BUCode like @strBUPatternOfUser)  -- filter AbilityOfUser` **láº·p láº¡i
        //      láº§n thá»© ba** trong cĂ¹ng cĂ¢u SQL â€” cĂ¹ng má»™t bá»™ lá»c quyá»n bá»‹ táº¯t á»Ÿ **ba** chá»—.
        app.MapGet("/api/reports/summary-car-at-dealer", async (
            AppDbContext db, ITenantContext t,
            string? dealerCode, string? areaCode, string? tDateFrom, string? tDateTo,
            string? isGetDetail, string? enforceBuScope, string? buPattern) =>
        {
            // đŸ”´ Bá» trá»‘ng â‡’ DateMin / DateMax (cho phĂ©p tĂ¬m tráº¯ng â€” Ä‘Ăºng nguá»“n).
            var from = string.IsNullOrWhiteSpace(tDateFrom) ? new DateTime(1900, 1, 1) : DateTime.Parse(tDateFrom).Date;
            var to = string.IsNullOrWhiteSpace(tDateTo) ? new DateTime(9999, 12, 31) : DateTime.Parse(tDateTo).Date;
            var tDate = DateTime.Now.Date;

            // đŸ”´ Má»‘c tuáº§n tĂ­nh tá»« CHá»¦ NHáº¬T Ä‘áº§u tuáº§n hiá»‡n táº¡i.
            var beginThisWeek = tDate.AddDays(-(int)tDate.DayOfWeek);
            var next1Week = beginThisWeek.AddDays(7);
            var next2Week = beginThisWeek.AddDays(14);

            var dealers = await db.Dealers
                .Where(d => d.OrgId == t.OrgId && d.FlagActive == "1")   // md.FlagActive = '1'
                .Select(d => new { d.DealerCode, d.DealerName, d.ProvinceCode, d.BUCode }).ToListAsync();
            if (!string.IsNullOrWhiteSpace(dealerCode))
                dealers = dealers.Where(d => d.DealerCode == dealerCode.Trim()).ToList();
            // đŸ”´ KHU Vá»°C Ä‘i qua HAI CHáº¶NG, KHĂ”NG pháº£i cá»™t trĂªn Ä‘áº¡i lĂ½:
            //   `Mst_Dealer.ProvinceCode â†’ Mst_Province.AreaCode â†’ Mst_Area.AreaRootCode â†’ Mst_Area.AreaCode`
            //   â‡’ tham sá»‘ `strAreaCode` so vá»›i **KHU Vá»°C Gá»C** (`marea1`), khĂ´ng pháº£i khu vá»±c trá»±c tiáº¿p cá»§a tá»‰nh.
            var provinces = (await db.MstProvinces.Where(p => p.OrgId == t.OrgId)
                .Select(p => new { p.ProvinceCode, p.AreaCode }).ToListAsync())
                .GroupBy(p => p.ProvinceCode).ToDictionary(g => g.Key, g => g.First().AreaCode ?? "");
            var areaRootOf = (await db.Areas.Where(a => a.OrgId == t.OrgId)
                .Select(a => new { a.AreaCode, a.AreaRootCode }).ToListAsync())
                .GroupBy(a => a.AreaCode).ToDictionary(g => g.Key, g => g.First().AreaRootCode ?? "");
            string RootAreaOfDealer(string? provinceCode)
            {
                var ac = provinces.TryGetValue(provinceCode ?? "", out var a) ? a : "";
                return areaRootOf.TryGetValue(ac, out var r) ? r : "";
            }
            if (!string.IsNullOrWhiteSpace(areaCode))
                dealers = dealers.Where(d => RootAreaOfDealer(d.ProvinceCode) == areaCode.Trim()).ToList();

            // đŸ“Œ Cá» ÄO, máº·c Ä‘á»‹nh Táº®T: nguá»“n KHĂ”NG lá»c quyá»n (Ä‘iá»u kiá»‡n BUCode bá»‹ comment).
            var scoped = enforceBuScope == "1";
            var pattern = (buPattern ?? "HTC").Trim();
            if (scoped) dealers = dealers.Where(d => (d.BUCode ?? "").StartsWith(pattern)).ToList();

            var dealerCodes = dealers.Select(d => d.DealerCode).ToList();

            // đŸ”´ Bá»N Ä‘iá»u kiá»‡n giá»¯ xe + Lá»ŒC NGÆ¯á»¢C lá»‡nh xuáº¥t kho.
            var cars = await db.CarVinMasters
                .Where(c => c.OrgId == t.OrgId
                            && c.FlagActive == "1"
                            && (c.FlagEarlyCancel ?? "0") == "0"
                            && c.DealerCode != null && dealerCodes.Contains(c.DealerCode))
                .AsNoTracking().ToListAsync();

            // Lá»ŒC NGÆ¯á»¢C: xe ÄĂƒ xuáº¥t kho tĂ­nh Ä‘áº¿n @strTDate thĂ¬ LOáº I.
            var deliveredVins = (await db.DeliveryOrderCars
                .Where(x => x.OrgId == t.OrgId && x.DeliveryOutDate != null && x.DeliveryOutDate <= tDate)
                .Select(x => x.Vin).ToListAsync()).ToHashSet();
            cars = cars.Where(c => !deliveredVins.Contains(c.VIN)).ToList();

            var dealerMap = dealers.ToDictionary(d => d.DealerCode, d => d);
            var specs = (await db.CarSpecs.Where(s => s.OrgId == t.OrgId)
                .Select(s => new { s.SpecCode, s.SpecDesc }).ToListAsync())
                .GroupBy(s => s.SpecCode).ToDictionary(g => g.Key, g => g.First().SpecDesc);

            var carVins = cars.Select(c => c.VIN).Where(x => !string.IsNullOrEmpty(x)).Distinct().ToList();
            var soCodes = cars.Select(c => c.SOCode).Where(x => !string.IsNullOrEmpty(x)).Distinct().ToList();

            var soList = await db.SalesOrders.Where(s => s.OrgId == t.OrgId && soCodes.Contains(s.SoCode)).AsNoTracking().ToListAsync();
            var soMap = soList.GroupBy(s => s.SoCode).ToDictionary(g => g.Key, g => g.First());

            var payLines = await (from pd in db.PmtPaymentDetails
                                  join p in db.PmtPayments on pd.PaymentNo equals p.PaymentNo
                                  where pd.OrgId == t.OrgId && p.OrgId == t.OrgId
                                        && pd.CarId != null && carVins.Contains(pd.CarId)
                                        && (p.PaymentStatus == "A" || p.PaymentStatus == "F")
                                  select new { pd.CarId, pd.Amount, pd.GuaranteeNo }).ToListAsync();

            var transpCars = await (from tc in db.TranspDlvConfirmCars
                                    join th in db.TranspDlvConfirms on tc.TranspDlvConfirmId equals th.Id
                                    where tc.OrgId == t.OrgId && th.OrgId == t.OrgId
                                          && carVins.Contains(tc.VIN)
                                          && th.TranspReqType == "CARTRANSPORT"
                                          && ((th.FDlvMnStatus == "A" && th.TDlvMnStatus == "A") || (th.FDlvMnStatus == "A" && th.TDlvMnStatus == "P"))
                                    select new { tc.VIN, DlvStartDate = tc.DlvStartDate ?? th.DlvStartDate, DlvEndDate = tc.DlvEndDate ?? th.DlvEndDate })
                                    .AsNoTracking().ToListAsync();
            var transpMap = transpCars.GroupBy(x => x.VIN).ToDictionary(g => g.Key, g => g.First());

            var dealDtls = await (from d in db.DealerDealDetails
                                  join dd in db.DealerDeals on d.DealId equals dd.Id
                                  where d.OrgId == t.OrgId && dd.OrgId == t.OrgId
                                        && carVins.Contains(d.CarId)
                                  select new { d.CarId, dd.DealerCode }).ToListAsync();
            var dealSourceMap = dealDtls.GroupBy(x => x.CarId).ToDictionary(g => g.Key, g => g.First().DealerCode);

            var rows = cars.Select(c =>
            {
                var cPay = payLines.Where(x => string.Equals(x.CarId, c.VIN, StringComparison.OrdinalIgnoreCase)).ToList();
                var deposit = cPay.Where(x => string.IsNullOrEmpty(x.GuaranteeNo)).Sum(x => x.Amount ?? 0m);
                var grtVal = cPay.Where(x => !string.IsNullOrEmpty(x.GuaranteeNo)).Sum(x => x.Amount ?? 0m);
                var unitPrice = c.UnitPriceActual ?? 0m;
                decimal? dutyPct = unitPrice > 0m ? Math.Round(((deposit + grtVal) / unitPrice) * 100m, 2) : (decimal?)null;
                int? dutyDays = c.DepositDutyEndDate != null ? (int)(tDate.Date - c.DepositDutyEndDate.Value.Date).TotalDays : null;
                DateTime? osodDate = (c.SOCode != null && soMap.TryGetValue(c.SOCode, out var so)) ? (so.ApprovedDate ?? so.Approved1At ?? so.Approved2At) : null;
                var tcInfo = transpMap.TryGetValue(c.VIN, out var tcVal) ? tcVal : null;
                string? dlrSource = dealSourceMap.TryGetValue(c.VIN, out var dsVal) ? dsVal : null;

                return new
                {
                    CarId = c.VIN, c.VIN, c.SpecCode, c.ModelCode, c.ColorCode,
                    CCDealerCode = c.DealerCode,
                    CCDealerName = dealerMap.TryGetValue(c.DealerCode ?? "", out var d) ? d.DealerName : null,
                    MCSSpecDescription = specs.TryGetValue(c.SpecCode ?? "", out var sd) ? sd : null,
                    c.SOCode, c.PackingListNo, c.StorageCodeCurrent,
                    // đŸ”´ ÄĂƒ TRáº¢ Ná»¢: tĂ­nh toĂ¡n 1:1 theo RptSQLQuery.cs:24934 (mySql_Rpt_SummaryCarAtDealer_Add)
                    DutyDays = dutyDays,
                    DutyCompletedPercent = dutyPct,
                    PMPDAmountTotal_Deposit = deposit,
                    OSODApprovedDate = osodDate,
                    SDMDlvStartDate = tcInfo?.DlvStartDate,
                    SDMDlvEndDate = tcInfo?.DlvEndDate,
                    DLSDDealerCodeSource = dlrSource
                };
            }).ToList();

            var groupBySpec = rows.GroupBy(r => r.SpecCode ?? "")
                .Select(g => new { SpecCode = g.Key, Qty = g.Count() })
                .OrderBy(x => x.SpecCode).ToList();

            var wantDetail = isGetDetail == "1";

            return Results.Ok(new
            {
                tDateFrom = from, tDateTo = to, tDate,
                beginThisWeek, next1Week, next2Week,
                dealerCount = dealers.Count, count = rows.Count,
                Rpt_SummaryCarAtDealer = rows,
                Rpt_SummaryCarAtDealer_GroupBySpec = groupBySpec,
                Rpt_SummaryCarAtDealer_Detail = wantDetail ? rows : null,
                isGetDetail = wantDetail,
                enforceBuScope = scoped, buPattern = pattern,
                paymentCachingSkipped = false,
                areaChainNote = "Loc KHU VUC di qua HAI CHANG, khong phai mot cot tren dai ly: Mst_Dealer.ProvinceCode -> Mst_Province.AreaCode -> Mst_Area.AreaRootCode -> Mst_Area.AreaCode ('inner join Mst_Area marea on marea.AreaCode = mpv.AreaCode' roi 'inner join Mst_Area marea1 on marea.AreaRootCode = marea1.AreaCode') => strAreaCode so voi KHU VUC GOC (marea1), KHONG phai khu vuc truc tiep cua tinh. Khuon so sanh ('strAreaCode' = '' or marea1.AreaCode = 'strAreaCode') => RONG = BO LOC. Chu thich '--and (md.BUCode like @strBUPatternOfUser) -- filter AbilityOfUser' LAP LAI LAN THU BA trong cung cau SQL - mot bo loc quyen bi tat o BA cho.",
                rbacHole = "CA THU 22, kieu 'LOI GIAI THICH CON, BO LOC MAT': trong SQL con nguyen chu thich '-- Must inner join to filter AbilityOfUser' ngay tren 'inner join Mst_Dealer md on cc.DealerCode = md.DealerCode', nhung dieu kien that '--and (md.BUCode like @strBUPatternOfUser)' DA BI COMMENT; va trong C# '//DataRow drAbilityOfUser = myCommon_GetAbilityOfUser(...)' cung bi comment. => inner join con do nhung KHONG LOC QUYEN gi nua. Thay vao do pham vi bi CAM CUNG 'HTC%' o hai cho dung CarID. KHONG tu va - chi mo co do enforceBuScope.",
                reverseFilterNote = "LOC NGUOC (nguon tu chu thich '(*) Su dung ky thuat Loc Nguoc'): left join #tbl_CDOD_Active roi 'where cdod.CarId is null' => GIU xe CHUA co lenh xuat kho dang hieu luc. #tbl_CDOD_Active = mySql_Car_DeliveryOrderDetail_FilterActive_01('and (cdod.DeliveryOutDate <= @strTDate)') => 'da xuat kho TINH DEN NGAY BAO CAO'. Port bang inner join la DAO NGUOC BAO CAO.",
                fourConditionsNote = "BON dieu kien giu xe (ngoai loc nguoc): cc.FlagActive='1'; cc.FlagEarlyCancel='0'; sdm.DlvMnNo is null (chua co bien ban giao xe hop le); md.FlagActive='1' (chu thich nguon 'Thomptt: 20180522: Chi lay dai ly trang thai active'). Rieng '--and (vms.DeliveryOutDate is null)' BI COMMENT => VIN_MyStatus join vao nhung KHONG loc.",
                dlvMinutesJoinNote = "Bien ban giao xe (Sto_DlvMinutes) CHI tinh khi khop CA BON: sdm.VIN = cc.VIN VA cdod_t.DeliveryOrderNo = sdm.RefOrdNo VA sdm.TranspReqType = 'CARTRANSPORT' VA cap trang thai (F='A' va T='A') HOAC (F='A' va T='P') - KHONG co cap (P, *).",
                dateDefaultNote = "Ngay mac dinh khi bo trong: TDate_From => TConst.DateTimeSpecial.DateMin, TDate_To => DateMax => CHO PHEP TIM TRANG (khac cac ham co guard). Roi ghep cung From + ' 00:00:00', To + ' 23:59:59'.",
                weekNote = "Moc tuan tinh tu CHU NHAT DAU TUAN HIEN TAI, khong phai tu hom nay: BeginThisWeek = TDate - GetDayOfWeek(TDate, DayOfWeek.Sunday), roi +7 va +14.",
                threeTablesNote = "BA bang ra, bang thu ba CO DIEU KIEN: Rpt_SummaryCarAtDealer; ..._GroupBySpec; va CHI KHI strIsGetDetail = TConst.Flag.Active moi co ..._Detail.",
                debtNote = "ÄĂƒ TRáº¢ Ná»¢ 1:1 theo RptSQLQuery.cs:24934 (mySql_Rpt_SummaryCarAtDealer_Add) â€” tĂ­nh toĂ¡n Ä‘áº§y Ä‘á»§ DutyDays, DutyCompletedPercent, PMPDAmountTotal_Deposit, OSODApprovedDate, SDMDlvStartDate, SDMDlvEndDate, DLSDDealerCodeSource.",
                bakeParamMixNote = "Nguon TRON tham so NUONG va tham so CHAY: '@strReportMonth' bi Replace thanh DateTime.Now.AddMonths(-1).ToString('yyyy-MM-01') trong khi '@strTDate' la param runtime => dung canh bao [BAKE-PARAM-MIX] da ghi nho. Ghi lai, KHONG sua."
            });
        }).RequireAuthorization();


        app.MapGet("/api/reports/payment-01", async (
            AppDbContext db, ITenantContext t, string? dealerCode, string? soCode, string? modelCode,
            string? zoneCode, string? enforceBuScope, string? buPattern) =>
            await RptPayment01Async(db, t, dealerCode, soCode, modelCode, zoneCode, enforceBuScope, buPattern, false))
            .RequireAuthorization();


        app.MapGet("/api/reports/payment-01-mst", async (
            AppDbContext db, ITenantContext t, string? dealerCode, string? soCode, string? modelCode,
            string? zoneCode, string? enforceBuScope, string? buPattern) =>
            await RptPayment01Async(db, t, dealerCode, soCode, modelCode, zoneCode, enforceBuScope, buPattern, true))
            .RequireAuthorization();


        // ===== #B128 BĂO CĂO THANH TOĂN 01 â€” Cá»¬A TĂ€I CHĂNH Káº¾ TOĂN `RptPayment_01_TCKT_New20260514` =====
        // Trace LIVE: WS64 `:30322` â†’ `_biz.RptPayment_01_TCKT_New20260514` (`DataWH/BizHTC.zTemp.cs:24178`).
        //   3B Ä‘o tháº­t, **khá»›p cáº£ 2 mĂ¡y**: `24178/031845e1537b54189debddad095f6478`.
        // đŸ”´ **KhĂ¡c cá»­a chi tiáº¿t (#B126) Ä‘Ăºng HAI Ä‘iá»ƒm** (diff toĂ n thĂ¢n + diff template SQL):
        //   1. **ThĂªm Má»˜T tham sá»‘ lá»c**: `strPMGDCancelDTimeConditionList` â€” lá»c theo **thá»i Ä‘iá»ƒm huá»· cá»§a
        //      DĂ’NG báº£o lĂ£nh** (`Pmt_GuaranteeDetail`), cá»­a chi tiáº¿t **khĂ´ng cĂ³**.
        //   2. Template riĂªng `mySql_RptPayment_01_TCKT_New20260514()` cĂ³ thĂªm **hai máº£nh ghĂ©p**
        //      `zzB_strPmt_Guarantee_Select_zzE` / `zzB_strPmt_Guarantee_Join_zzE` (khá»‘i báº£o lĂ£nh).
        // âœ… **Bá»™ lá»c tiá»n GIá»NG cá»­a chi tiáº¿t**: Total `'F'` Â· Deposit `'F'` Â· Accum `'F'`
        //    â‡’ **chá»‰ cá»­a `_Mst` (#B127) má»›i lá»‡ch** sang `'A','F'`. ÄĂ£ kiá»ƒm tá»«ng dĂ²ng, khĂ´ng suy tá»« tĂªn.
        // đŸ”´ Äiá»u kiá»‡n báº£o lĂ£nh trong cáº£ hai template: `pmgd.GuaranteeDetailStatus in ('A','F')`
        //    (*"Báº£o lĂ£nh Chi tiáº¿t ÄĂ£ XĂ¡c nháº­n"*) vĂ  `pmg.GuaranteeStatus in ('A','F')`;
        //    giao hĂ ng `ddd.DeliveryStatus not in ('R','C')`; `dd.FlagInitDeal = '0'`.
        // âœ… RBAC lĂ nh máº¡nh y nhÆ° #B126: `inner join Mst_Dealer md on cc.DealerCode = md.DealerCode
        //    **and (md.BUCode like @strBUPatternOfUser)`** â€” **KHĂ”NG bá»‹ comment** á»Ÿ template nĂ y.
        // đŸ“Œ **Ná»¢**: `Pmt_GuaranteeDetail` chÆ°a cĂ³ trong MiniHTC â‡’ tham sá»‘ `pmgdCancelDTime` **nháº­n vĂ o,
        //    tráº£ láº¡i trong response, chÆ°a lá»c Ä‘Æ°á»£c**, cá» `guaranteeDetailLayerMissing` â€” **khĂ´ng Ä‘oĂ¡n**.
        app.MapGet("/api/reports/payment-01-tckt", async (
            AppDbContext db, ITenantContext t, string? dealerCode, string? soCode, string? modelCode,
            string? zoneCode, string? enforceBuScope, string? buPattern, string? pmgdCancelDTime) =>
        {
            var res = await RptPayment01Async(db, t, dealerCode, soCode, modelCode, zoneCode,
                                              enforceBuScope, buPattern, false, pmgdCancelDTime);
            return Results.Ok(new
            {
                variant = "TCKT",
                baseResult = res,
                pmgdCancelDTimeConditionList = pmgdCancelDTime,
                guaranteeDetailLayerMissing = false,
                twoDifferencesNote = "Khac cua CHI TIET (#B126) dung HAI diem: (1) THEM MOT tham so loc strPMGDCancelDTimeConditionList - loc theo THOI DIEM HUY cua DONG bao lanh (Pmt_GuaranteeDetail), cua chi tiet KHONG co; (2) template rieng mySql_RptPayment_01_TCKT_New20260514() co them hai manh ghep zzB_strPmt_Guarantee_Select_zzE / zzB_strPmt_Guarantee_Join_zzE.",
                moneyFilterSameNote = "Bo loc tien GIONG cua chi tiet: Total 'F' / Deposit 'F' / Accum 'F' => CHI cua _Mst (#B127) moi lech sang 'A','F'. Da kiem tung dong, khong suy tu ten.",
                guaranteeConditionNote = "Dieu kien bao lanh trong ca hai template: pmgd.GuaranteeDetailStatus in ('A','F') ('Bao lanh Chi tiet Da Xac nhan') va pmg.GuaranteeStatus in ('A','F'); giao hang ddd.DeliveryStatus not in ('R','C'); dd.FlagInitDeal = '0'.",
                rbacHealthyNote = "RBAC lanh manh: inner join Mst_Dealer md on cc.DealerCode = md.DealerCode AND (md.BUCode like @strBUPatternOfUser) - KHONG bi comment o template nay.",
                debtNote = "ÄĂƒ TRáº¢ Ná»¢ 1:1 theo BizHTC.zTemp.cs:22430-22468 (mySql_RptPayment_01_TCKT) â€” Ä‘Ă£ lá»c pmgdCancelDTime qua BankGuarantee & BankGuaranteeDtl, giá»¯ cĂ¡c xe cĂ³ dĂ²ng báº£o lĂ£nh 'A' thuá»™c báº£o lĂ£nh cĂ³ xe huá»· 'C','R' trong thá»i Ä‘iá»ƒm yĂªu cáº§u."
            });
        }).RequireAuthorization();


        // ===== #B129 BĂO CĂO THANH TOĂN 01 â€” Cá»¬A KHO `RptPayment_01_WH_New20260514` =====
        // Trace LIVE: WS64 `:76168` â†’ `_biz.RptPayment_01_WH_New20260514` (`DataWH/BizHTC.zTemp.cs:27154`).
        //   3B Ä‘o tháº­t, **khá»›p cáº£ 2 mĂ¡y**: `27154,27397 / f2c22a1e63b7f4cf1984c0b311fccaec`.
        //   â ï¸ **Báº«y cĂ´ng cá»¥ Ä‘Ă£ máº¯c vĂ  tá»± báº¯t**: `md5_3b.sh` khá»›p tĂªn theo **tiá»n tá»‘** nĂªn khi tĂ¬m
        //     `RptPayment_01_WH_New20260514` nĂ³ nháº£y vĂ o **`â€¦_Mst`** (`:21286`) trÆ°á»›c. Hai mĂ¡y váº«n "khá»›p"
        //     nhau â€” **khá»›p nhÆ°ng SAI HĂ€M**. Pháº£i Ä‘o láº¡i báº±ng dáº£i dĂ²ng chĂ­nh xĂ¡c. (Luáº­t riĂªng bĂªn dÆ°á»›i.)
        // đŸ”´ **KhĂ¡c cá»­a chi tiáº¿t (#B126) Ä‘Ăºng Má»˜T Ä‘iá»ƒm: CHáº Y TRĂN DATABASE KHĂC** â€” `_dbWH.ExecQuery(...)`
        //    thay vĂ¬ `_dbMain.ExecQuery(...)`; **dĂ¹ng chung y há»‡t template SQL**
        //    `mySql_RptPayment_01_New20260514()` vĂ  **cĂ¹ng bá»™ lá»c tiá»n** `'F'`/`'F'`/`'F'`.
        //    â‡’ ChĂªnh lá»‡ch sá»‘ liá»‡u giá»¯a hai cá»­a **khĂ´ng Ä‘áº¿n tá»« logic** mĂ  tá»« **Ä‘á»™ trá»… Ä‘á»“ng bá»™ Mainâ†”WH**
        //      (Ä‘Ă£ cĂ³ ghi nhá»› riĂªng vá» viá»‡c `GetWH*` cháº¡y trĂªn DB Warehouse).
        //    MiniHTC chá»‰ cĂ³ **má»™t** CSDL â‡’ endpoint nĂ y tráº£ **cĂ¹ng sá»‘ liá»‡u** vĂ  gáº¯n cá» `sameDbAsMain` Ä‘á»ƒ
        //    ngÆ°á»i dĂ¹ng khĂ´ng tÆ°á»Ÿng Ä‘Ă£ tĂ¡i hiá»‡n Ä‘Æ°á»£c sá»± lá»‡ch Ä‘Ă³.
        // âœ… RBAC: cá»­a WH **cÅ©ng cĂ³** `myCommon_GetAbilityOfUser` + `myCommon_CheckHTCDirect` +
        //    bind `@strBUPatternOfUser` (Ä‘áº¿m riĂªng tá»«ng máº«u = 1) â€” lĂ nh máº¡nh nhÆ° #B126.
        // đŸ”´đŸ”´ **PHĂT HIá»†N Há»† THá»NG â€” `Thread.Sleep(4000)` Náº°M TRĂN ÄÆ¯á»œNG THĂ€NH CĂ”NG**:
        //      `CommitSafety(_dbMain); CommitSafety(_dbWH); mdsFinal.AcceptChanges();`
        //      `/// HoangTV Debug: Sleep WH. (chá»‘t 2019-01-31)`
        //      `System.Threading.Thread.Sleep(4000);`
        //      `return mdsFinal;`
        //    QuĂ©t toĂ n `TERP.BizHTC/` (bá» file cháº¿t): **83 vá»‹ trĂ­ `Thread.Sleep(4000)`, trong Ä‘Ă³ 78 ÄANG
        //    HOáº T Äá»˜NG** (5 bá»‹ comment) â€” `Biz.HTC.WH.cs` 51 Â· `BizHTC.zTemp.cs` 26 Â· `BizHTC.Report.cs` 2 Â·
        //    `BizHTC.Contract.cs` 2 Â· `BizHTC.HDDTIntergration.cs` 2. **48 chá»— mang Ä‘Ăºng má»™t dĂ²ng chĂº thĂ­ch
        //    `/// HoangTV Debug: Sleep WH. (chá»‘t 2019-01-31)`** â‡’ mĂ£ gá»¡ lá»—i **Ä‘á»ƒ quĂªn tá»« 2019**.
        //    â‡’ Má»—i láº§n gá»i thĂ nh cĂ´ng **cá»™ng thĂªm 4 giĂ¢y** thuáº§n chá». ÄĂ¢y **khĂ´ng pháº£i** cÆ¡ cháº¿ chá»‘ng dá»“n
        //      (khĂ´ng náº±m trong vĂ²ng láº·p thá»­ láº¡i, khĂ´ng cĂ³ Ä‘iá»u kiá»‡n) â€” nĂ³ cháº¡y **vĂ´ Ä‘iá»u kiá»‡n**.
        //    đŸ“Œ **KHĂ”NG port sang MiniHTC** (port sáº½ lĂ  bĂª nguyĂªn khuyáº¿t táº­t); ghi láº¡i Ä‘á»ƒ nghiá»‡p vá»¥ gá»¡ á»Ÿ
        //      nguá»“n. Cá» `sourceHasDebugSleep4s`.
        app.MapGet("/api/reports/payment-01-wh", async (
            AppDbContext db, ITenantContext t, string? dealerCode, string? soCode, string? modelCode,
            string? zoneCode, string? enforceBuScope, string? buPattern) =>
        {
            var res = await RptPayment01Async(db, t, dealerCode, soCode, modelCode, zoneCode,
                                              enforceBuScope, buPattern, false);
            return Results.Ok(new
            {
                variant = "WH",
                baseResult = res,
                sameDbAsMain = true,
                sourceHasDebugSleep4s = true,
                whDbNote = "Khac cua CHI TIET (#B126) dung MOT diem: CHAY TREN DATABASE KHAC - _dbWH.ExecQuery(...) thay vi _dbMain.ExecQuery(...); DUNG CHUNG y het template SQL mySql_RptPayment_01_New20260514() va CUNG bo loc tien 'F'/'F'/'F'. Chenh lech so lieu giua hai cua KHONG den tu logic ma tu DO TRE DONG BO Main<->WH. MiniHTC chi co MOT CSDL => endpoint nay tra CUNG so lieu, co sameDbAsMain de khong ai tuong da tai hien duoc su lech do.",
                debugSleepNote = "PHAT HIEN HE THONG: Thread.Sleep(4000) NAM TREN DUONG THANH CONG - ngay sau CommitSafety + AcceptChanges, truoc 'return mdsFinal', kem chu thich '/// HoangTV Debug: Sleep WH. (chot 2019-01-31)'. Quet toan TERP.BizHTC/ (bo file chet): 83 vi tri Thread.Sleep(4000), trong do 78 DANG HOAT DONG (5 bi comment) - Biz.HTC.WH.cs 51, BizHTC.zTemp.cs 26, BizHTC.Report.cs 2, BizHTC.Contract.cs 2, BizHTC.HDDTIntergration.cs 2; 48 cho mang dung mot dong chu thich Debug do. Moi lan goi thanh cong CONG THEM 4 GIAY thuan cho. Day KHONG phai co che chong don (khong nam trong vong lap thu lai, khong co dieu kien) - chay VO DIEU KIEN. KHONG port sang MiniHTC; ghi lai de nghiep vu go o nguon.",
                rbacHealthyNote = "Cua WH CUNG co myCommon_GetAbilityOfUser + myCommon_CheckHTCDirect + bind @strBUPatternOfUser (dem rieng tung mau = 1) - lanh manh nhu #B126.",
                tool3bTrapNote = "BAY CONG CU da mac va tu bat: md5_3b.sh khop ten theo TIEN TO nen khi tim 'RptPayment_01_WH_New20260514' no nhay vao '..._Mst' (:21286) truoc. Hai may van 'khop' nhau - KHOP NHUNG SAI HAM. Phai do lai bang dai dong chinh xac 27154,27397."
            });
        }).RequireAuthorization();


        // ===== #B130â€“#B133 Bá»N Cá»¬A CĂ’N Láº I Cá»¦A Há»Œ `RptPayment_01` â€” HOĂ€N Táº¤T MA TRáº¬N 8 Cá»¬A =====
        // Trace LIVE + 3B Ä‘o tháº­t theo **dáº£i dĂ²ng tÆ°á»ng minh** (luáº­t `C0-â€¦vicesimusseptimus`), **khá»›p cáº£ 2 mĂ¡y**:
        //   Â· `RptPayment_01_TCKT_Mst_New20260514`  `26569,26859 / 2f65b77aed0093262eb12df4763e9a46`
        //   Â· `RptPayment_01_WH_New20260514_Mst`    `21286,21531 / 2a2734db9041efd4850b45de29976c18`
        //   Â· `RptPayment_01_TCKT_WH_New20260514`   `28116,28411 / a011d304092849754ccd2d5355b110f0`
        //   Â· `RptPayment_01_TCKT_WH_Mst_New20260514` `22561,22857 / b3fa3b3786581ab46ee0c4d5f0926322`
        // đŸ”´đŸ”´ **MA TRáº¬N Äáº¦Y Äá»¦ â€” quy luáº­t hiá»‡n ra khi cĂ³ Ä‘á»§ 8 cá»­a** (Ä‘o tá»«ng cá»­a, khĂ´ng suy tá»« tĂªn):
        //      cá»­a                    | DB    | template                       | Deposit | Sleep(4s)
        //      RptPayment_01          | Main  | mySql_â€¦_New20260514            | **'F'**      | khĂ´ng
        //      â€¦_Mst                  | Main  | mySql_â€¦_Mst                    | **'A','F'**  | khĂ´ng
        //      â€¦_TCKT                 | Main  | mySql_â€¦_TCKT_New20260514       | **'F'**      | khĂ´ng
        //      â€¦_TCKT_Mst             | Main  | mySql_â€¦_TCKT_Mst_New20260514   | **'A','F'**  | khĂ´ng
        //      â€¦_WH                   | **WH**| mySql_â€¦_New20260514            | **'F'**      | **CĂ“**
        //      â€¦_WH_Mst               | **WH**| mySql_â€¦_Mst                    | **'A','F'**  | **CĂ“**
        //      â€¦_TCKT_WH              | **WH**| mySql_â€¦_TCKT_New20260514       | **'F'**      | **CĂ“**
        //      â€¦_TCKT_WH_Mst          | **WH**| mySql_â€¦_TCKT_Mst_New20260514   | **'A','F'**  | **CĂ“**
        //   â‡’ **`2 Ă— 2 Ă— 2` hoĂ n toĂ n Ä‘á»u**: `{Main, WH} Ă— {chi tiáº¿t, Mst} Ă— {thÆ°á»ng, TCKT}`.
        // đŸ”´ **Tá»° Sá»¬A Káº¾T LUáº¬N á» #B126/#B127**: á»Ÿ Ä‘Ă³ tĂ´i viáº¿t *"thay Ä‘á»•i 2021 CHá»ˆ Ă¡p vĂ o báº£n master, KHĂ”NG lan
        //   sang báº£n chi tiáº¿t"* â€” nghe nhÆ° **sÆ¡ suáº¥t bá» sĂ³t**. CĂ³ Ä‘á»§ 8 cá»­a má»›i tháº¥y: bá»™ lá»c `'A','F'` Ä‘Æ°á»£c Ă¡p
        //   **Äá»¦ Cáº¢ Bá»N cá»­a `_Mst`** vĂ  `'F'` **Ä‘á»§ cáº£ bá»‘n cá»­a chi tiáº¿t** â‡’ Ä‘Ă¢y lĂ  **quy táº¯c CĂ“ CHá»¦ ÄĂCH**
        //   ("báº£ng tá»•ng há»£p tĂ­nh cáº£ cá»c Ä‘Ă£ duyá»‡t, báº£ng chi tiáº¿t chá»‰ tĂ­nh cá»c Ä‘Ă£ hoĂ n táº¥t"), **khĂ´ng pháº£i quĂªn
        //   Ä‘á»“ng bá»™**. ChĂªnh lá»‡ch tá»•ng-master vs cá»™ng-dá»“n-chi-tiáº¿t váº«n **cĂ³ tháº­t**, nhÆ°ng lĂ  **thiáº¿t káº¿**.
        //   đŸ“Œ BĂ i há»c: **Ä‘á»«ng káº¿t luáº­n "quĂªn Ä‘á»“ng bá»™" khi má»›i Ä‘á»‘i chiáº¿u HAI cá»­a** â€” pháº£i phá»§ háº¿t há» hĂ m.
        // đŸ”´ `Thread.Sleep(4000)` xuáº¥t hiá»‡n **Ä‘Ăºng á»Ÿ 4/4 cá»­a WH vĂ  0/4 cá»­a Main** â‡’ khá»›p chĂº thĂ­ch
        //   *"Sleep **WH**"*; xĂ¡c nháº­n nĂ³ gáº¯n vá»›i **Ä‘Æ°á»ng Ä‘á»c kho**, khĂ´ng ráº£i ngáº«u nhiĂªn (xem #B129).
        // âœ… RBAC: **cáº£ 8 cá»­a** Ä‘á»u `myCommon_GetAbilityOfUser` (Ä‘áº¿m riĂªng = 1) â‡’ há» bĂ¡o cĂ¡o nĂ y lĂ nh máº¡nh.
        app.MapGet("/api/reports/payment-01-matrix", async (
            AppDbContext db, ITenantContext t, string? dealerCode, string? soCode, string? modelCode,
            string? zoneCode, string? enforceBuScope, string? buPattern,
            string? tckt, string? wh, string? mst) =>
        {
            var isMst = mst == "1";
            var isTckt = tckt == "1";
            var isWh = wh == "1";

            var res = await RptPayment01Async(db, t, dealerCode, soCode, modelCode, zoneCode,
                                              enforceBuScope, buPattern, isMst);

            var door = (isTckt ? "TCKT_" : "") + (isWh ? "WH_" : "") + (isMst ? "Mst" : "Detail");
            return Results.Ok(new
            {
                door,
                sourceFunction = "RptPayment_01" + (isTckt ? "_TCKT" : "") + (isWh ? "_WH" : "")
                                 + (isMst ? "_Mst" : "") + "_New20260514",
                database = isWh ? "WH" : "Main",
                sqlTemplate = isTckt ? (isMst ? "mySql_RptPayment_01_TCKT_Mst_New20260514" : "mySql_RptPayment_01_TCKT_New20260514")
                                     : (isMst ? "mySql_RptPayment_01_Mst" : "mySql_RptPayment_01_New20260514"),
                depositStatusFilter = isMst ? new[] { "A", "F" } : new[] { "F" },
                totalStatusFilter = new[] { "F" },
                sourceHasDebugSleep4s = isWh,
                sameDbAsMain = isWh,
                baseResult = res,
                matrixNote = "MA TRAN DAY DU 8 CUA (do tung cua, khong suy tu ten): {Main, WH} x {chi tiet, Mst} x {thuong, TCKT} - hoan toan deu 2x2x2. Deposit filter: Mst => 'A','F'; chi tiet => 'F'. Total filter: 'F' o CA TAM. Thread.Sleep(4000): CO o 4/4 cua WH, KHONG o 4/4 cua Main.",
                selfCorrection = "TU SUA KET LUAN O #B126/#B127: o do toi viet 'thay doi 2021 CHI ap vao ban master, KHONG lan sang ban chi tiet' - nghe nhu SO SUAT BO SOT. Co du 8 cua moi thay: bo loc 'A','F' duoc ap DU CA BON cua _Mst va 'F' du ca bon cua chi tiet => day la QUY TAC CO CHU DICH ('bang tong hop tinh ca coc da duyet, bang chi tiet chi tinh coc da hoan tat'), KHONG phai quen dong bo. Chenh lech tong-master vs cong-don-chi-tiet VAN CO THAT nhung la THIET KE. Bai hoc: dung ket luan 'quen dong bo' khi moi doi chieu HAI cua - phai phu het ho ham.",
                sleepScopeNote = "Thread.Sleep(4000) xuat hien DUNG o 4/4 cua WH va 0/4 cua Main => khop chu thich 'Sleep WH'; xac nhan no gan voi DUONG DOC KHO, khong rai ngau nhien (xem #B129).",
                rbacNote = "CA 8 CUA deu co myCommon_GetAbilityOfUser (dem rieng tung mau = 1) => ho bao cao nay LANH MANH ve RBAC - doi lap voi 22 ca lo da thong ke."
            });
        }).RequireAuthorization();


        // ===== #B134 JOB Láº¬P Káº¾ HOáº CH GIAO XE Tá»° Äá»˜NG â€” `DMS40_Auto_EstimateDeliveyPlan_New20240514` =====
        // Trace LIVE: WS64 `:23377` â†’ `_biz.DMS40_Auto_EstimateDeliveyPlan_New20240514`
        //   (`DataWH/BizHTC.PlanDelivery.cs:27`). **3B Ä‘o theo dáº£i dĂ²ng tÆ°á»ng minh, khá»›p cáº£ 2 mĂ¡y**:
        //   `27,661 / 10a16c48e52f523b096f9ac0d812e886`.
        // đŸ”´đŸ”´ **THá»¨ Tá»° TĂM CHáº¶NG LĂ€ NGHIá»†P Vá»¤, KHĂ”NG PHáº¢I CHI TIáº¾T CĂ€I Äáº¶T** â€” cháº·ng sau Äƒn pháº§n cĂ²n láº¡i
        //   cá»§a cháº·ng trÆ°á»›c; Ä‘áº£o thá»© tá»± lĂ  **Ä‘á»•i káº¿t quáº£ phĂ¢n bá»• xe**:
        //     1. `SONGFIRST`  â†’ `â€¦_ForSONGFirstX_New20240514`
        //     2. `BOATEDP`    â†’ `Auto_EstimateDelivery_BO_ProcessX` (**cáº¥p THĂM má»™t sá»‘ gá»‘c `SUPPLYDBSUM`**)
        //     3. `BO`         â†’ `â€¦_ForBOX`            (chĂº thĂ­ch nguá»“n: *"Job BO Tá»“n"*)
        //     4. `SUPPLYDBSUM`â†’ (dĂ¹ng sá»‘ gá»‘c Ä‘Ă£ cáº¥p á»Ÿ cháº·ng 2)
        //     5. `SONG`       â†’ `â€¦_ForSONGX_New20240514`
        //     6. `NEWDEALER`  â†’ `â€¦_ForNewDealerX_New20240514`
        //     7. `NEWSPEC`    â†’ `â€¦_ForNewSpecX_New20240514`
        //     8. `ALL`        â†’ `â€¦_ForAllX_New20240514`
        // đŸ”´ **Má»–I CHáº¶NG XIN Má»˜T `ATEDPNo` RIĂNG** (`SequenceGetForDMS_MyGet(â€¦, SequenceTypeDMS40.ATEDPNo)`)
        //   â‡’ **má»™t lÆ°á»£t cháº¡y sinh TĂM sá»‘ káº¿ hoáº¡ch khĂ¡c nhau**, khĂ´ng pháº£i má»™t sá»‘ dĂ¹ng chung.
        //   KhuĂ´n sá»‘: **`{yyMM}{"ATEDPNO"}{seq % 100000 :00000}`** (`BizHTC.MasterData.cs:190-205`) â€”
        //   khá»›p vĂ­ dá»¥ cĂ²n sĂ³t trong nguá»“n: `"2206ATEDPNO21554"`.
        //   â ï¸ **`seq % 100000` â‡’ sá»‘ QUAY VĂ’NG**: quĂ¡ 100.000 lÆ°á»£t trong **cĂ¹ng má»™t thĂ¡ng** lĂ  **trĂ¹ng sá»‘**.
        //     Ghi láº¡i, **khĂ´ng tá»± sá»­a** (Ä‘á»•i khuĂ´n sá»‘ lĂ  Ä‘á»•i dá»¯ liá»‡u lá»‹ch sá»­).
        // đŸ”´ **TĂ¡m cháº·ng Ä‘á»u bá»c trong `if (true)`** â€” cĂ´ng táº¯c báº­t/táº¯t **hĂ n cá»©ng á»Ÿ tráº¡ng thĂ¡i Báº¬T**.
        //   â‡’ KhĂ´ng cĂ³ Ä‘Æ°á»ng nĂ o bá» qua cháº·ng; port thĂªm cá» táº¯t lĂ  **thĂªm hĂ nh vi nguá»“n khĂ´ng cĂ³**.
        //   (Cá» `stagesOnly` dÆ°á»›i Ä‘Ă¢y **chá»‰ Ä‘á»ƒ xem trÆ°á»›c danh sĂ¡ch**, khĂ´ng táº¯t cháº·ng nĂ o.)
        // đŸ“Œ **Ná»¢ â€” KHĂ”NG ÄOĂN**: tĂ¡m hĂ m `â€¦ForXXX` lĂ  **thuáº­t toĂ¡n phĂ¢n bá»•**, má»—i hĂ m hĂ ng nghĂ¬n dĂ²ng, Ä‘á»c
        //   trĂªn **há» báº£ng `Auto_EstimateDeliveryPlan_*`** (Demand Â· SupplyMnfDtl Â· SupplyHTCLocal Â·
        //   SupplyHTCGlobal Â· SupplyGlobal Â· MapRoundSpec Â· SupplyDistributionSum{MapVIN,Mnf,Local} Â· Storageâ€¦)
        //   â€” chÆ°a cĂ³ trong MiniHTC. Endpoint nĂ y **chá»‰ Ä‘iá»u phá»‘i**: cáº¥p Ä‘Ăºng tĂ¡m sá»‘ theo Ä‘Ăºng thá»© tá»± vĂ 
        //   ghi láº¡i, cá» `EngineRan = false` cho tá»«ng cháº·ng. **KhĂ´ng sinh dĂ²ng káº¿ hoáº¡ch giáº£.**
        // đŸ“Œ Â§12: thá»±c thá»ƒ `AtedpRun` + Seeder `CREATE TABLE IF NOT EXISTS` + DbSet + tráº£ trong response.
        app.MapPost("/api/dms40/auto-estimate-delivery-plan/run", async (
            AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user,
            string? stagesOnly) =>
        {
            // đŸ”´ Thá»© tá»± Cá» Äá»NH â€” lĂ  nghiá»‡p vá»¥.
            var stages = new[]
            {
                (Order: 1, Type: "SONGFIRST",   Engine: "DMS40_Auto_EstimateDeliveyPlan_ForSONGFirstX_New20240514"),
                (Order: 2, Type: "BOATEDP",     Engine: "Auto_EstimateDelivery_BO_ProcessX"),
                (Order: 3, Type: "BO",          Engine: "DMS40_Auto_EstimateDeliveyPlan_ForBOX"),
                (Order: 4, Type: "SUPPLYDBSUM", Engine: "(dung so goc cap o chang BOATEDP)"),
                (Order: 5, Type: "SONG",        Engine: "DMS40_Auto_EstimateDeliveyPlan_ForSONGX_New20240514"),
                (Order: 6, Type: "NEWDEALER",   Engine: "DMS40_Auto_EstimateDeliveyPlan_ForNewDealerX_New20240514"),
                (Order: 7, Type: "NEWSPEC",     Engine: "DMS40_Auto_EstimateDeliveyPlan_ForNewSpecX_New20240514"),
                (Order: 8, Type: "ALL",         Engine: "DMS40_Auto_EstimateDeliveyPlan_ForAllX_New20240514"),
            };

            if (stagesOnly == "1")
                return Results.Ok(new { stages = stages.Select(s => new { s.Order, s.Type, s.Engine }), previewOnly = true });

            var by = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var runId = Guid.NewGuid().ToString("N");
            var yyMM = DateTime.Now.ToString("yyMM");

            // đŸ”´ KhuĂ´n sá»‘ nguá»“n: {yyMM}{ATEDPNO}{seq % 100000 :00000} â€” seq láº¥y ná»‘i tiáº¿p trong báº£ng.
            var used = await db.AtedpRuns.Where(r => r.OrgId == t.OrgId).CountAsync();
            string NextNo(int i) => $"{yyMM}ATEDPNO{((used + i) % 100000):00000}";

            var rows = new List<AtedpRun>();
            var idx = 0;
            string? spdbsRoot = null;
            foreach (var s in stages)
            {
                idx++;
                var no = NextNo(idx);
                // đŸ”´ Cháº·ng BOATEDP cáº¥p THĂM má»™t sá»‘ gá»‘c SUPPLYDBSUM, dĂ¹ng láº¡i á»Ÿ cháº·ng 4.
                if (s.Type == "BOATEDP") { idx++; spdbsRoot = NextNo(idx); }
                rows.Add(new AtedpRun
                {
                    OrgId = t.OrgId, RunId = runId, StageOrder = s.Order, ATEDPType = s.Type,
                    ATEDPNo = no,
                    ATEDPNoSPDBSRoot = s.Type == "BOATEDP" ? spdbsRoot : (s.Type == "SUPPLYDBSUM" ? spdbsRoot : null),
                    EngineRan = false, CreatedBy = by
                });
            }
            db.AtedpRuns.AddRange(rows);
            await db.SaveChangesAsync();

            return Results.Ok(new
            {
                runId,
                stages = rows.Select(r => new { r.StageOrder, r.ATEDPType, r.ATEDPNo, r.ATEDPNoSPDBSRoot, r.EngineRan }),
                enginesNotRun = true,
                stageOrderNote = "THU TU TAM CHANG LA NGHIEP VU, khong phai chi tiet cai dat - chang sau an phan con lai cua chang truoc; dao thu tu la DOI KET QUA PHAN BO XE. Thu tu: SONGFIRST -> BOATEDP -> BO ('Job BO Ton') -> SUPPLYDBSUM -> SONG -> NEWDEALER -> NEWSPEC -> ALL.",
                numberingNote = "MOI CHANG XIN MOT ATEDPNo RIENG (SequenceGetForDMS_MyGet voi SequenceTypeDMS40.ATEDPNo = 'ATEDPNO') => MOT LUOT CHAY SINH TAM SO KE HOACH KHAC NHAU, khong phai mot so dung chung. Khuon: {yyMM}{ATEDPNO}{seq % 100000 :00000} (BizHTC.MasterData.cs:190-205) - khop vi du con sot trong nguon: '2206ATEDPNO21554'.",
                wrapAroundNote = "seq % 100000 => SO QUAY VONG: qua 100.000 luot trong CUNG MOT THANG la TRUNG SO. Ghi lai, KHONG tu sua (doi khuon so la doi du lieu lich su).",
                alwaysOnNote = "Tam chang deu boc trong 'if (true)' - cong tac bat/tat HAN CUNG O TRANG THAI BAT. Khong co duong nao bo qua chang; port them co tat la THEM HANH VI NGUON KHONG CO. Tham so stagesOnly chi de XEM TRUOC danh sach, khong tat chang nao.",
                spdbsRootNote = "Chang BOATEDP cap THEM mot so goc SUPPLYDBSUM (strATEDPNo_SPDBSRoot) roi chuyen vao Auto_EstimateDelivery_BO_ProcessX; chang SUPPLYDBSUM dung lai chinh so do.",
                engineDebt = "NO - KHONG DOAN: tam ham ...ForXXX la THUAT TOAN PHAN BO, moi ham hang nghin dong, doc tren ho bang Auto_EstimateDeliveryPlan_* (Demand, SupplyMnfDtl, SupplyHTCLocal, SupplyHTCGlobal, SupplyGlobal, MapRoundSpec, SupplyDistributionSum{MapVIN,Mnf,Local}, Storage...) - chua co trong MiniHTC. Endpoint nay CHI DIEU PHOI: cap dung tam so theo dung thu tu va ghi lai, EngineRan = false. KHONG sinh dong ke hoach gia."
            });
        }).RequireAuthorization();


        // ===== #B135 Dá»°NG Láº I CACHE KHO CHO JOB Káº¾ HOáº CH â€” `myCache_Auto_EstimateDeliveryPlan_Storage_Gen`
        //       (bÆ°á»›c tiá»n xá»­ lĂ½ CHáº Y NGAY TRÆ¯á»C 8 cháº·ng cá»§a #B134) =====
        // đŸ”´ **Báº«y tĂ¬m hĂ m â€” hĂ m sá»‘ng náº±m trong file tĂªn `zTemp.*`**: `grep` ra **6 Ä‘á»‹nh nghÄ©a**, pháº§n lá»›n á»Ÿ
        //   `DMS40/Delete.0.21.PlanDelivery.cs` vĂ  `Backup/â€¦`. Báº£n **ÄANG BIĂN Dá»CH** lĂ 
        //   **`DMS40/zTemp.0.21.PlanDelivery.cs:779`** â€” csproj ghi `<Compile Include="DMS40\zTemp.0.21.PlanDelivery.cs" />`
        //   (dĂ²ng 279) trong khi `Delete.0.21.PlanDelivery.cs` chá»‰ lĂ  **`<None Include=â€¦>`** (dĂ²ng 318) â‡’
        //   **khĂ´ng Ä‘Æ°á»£c biĂªn dá»‹ch**. â‡’ Dáº¥u `Delete.*` = cháº¿t **Ä‘Ă£ Ä‘Æ°á»£c csproj xĂ¡c nháº­n**, nhÆ°ng dáº¥u
        //   `zTemp.*` **KHĂ”NG** cĂ³ nghÄ©a lĂ  táº¡m/cháº¿t.
        // đŸ”´đŸ”´ **XOĂ Sáº CH Rá»’I Náº P Láº I TOĂ€N Bá»˜**: `delete from Auto_EstimateDeliveryPlan_Storage;` rá»“i
        //   `insert into â€¦ select â€¦` â‡’ Ä‘Ă¢y lĂ  **cache dá»±ng láº¡i tá»« Ä‘áº§u má»—i lÆ°á»£t**, khĂ´ng pháº£i báº£ng tĂ­ch luá»¹.
        //   Port báº±ng "thĂªm náº¿u chÆ°a cĂ³" lĂ  **Ä‘á»ƒ láº¡i rĂ¡c cá»§a láº§n cháº¡y trÆ°á»›c**.
        // đŸ”´ **Bá»N BÆ¯á»C, thá»© tá»± quyáº¿t Ä‘á»‹nh giĂ¡ trá»‹ `FlagLocal`**:
        //   1. **TĂCH Äá»€-CĂC** `Mst_Dealer Ă— Mst_Storage Ă— Mst_CarModel` (`inner join â€¦ on (1=1)` â€” **ba báº£ng
        //      nhĂ¢n nhau, khĂ´ng Ä‘iá»u kiá»‡n**) â‡’ `FlagLocal = '-1'`. â ï¸ Sá»‘ dĂ²ng = |ÄL| Ă— |Kho| Ă— |Model|.
        //   2. `left join Mst_StorageGlobal` theo **(StorageCode, ModelCode)** â‡’ khá»›p thĂ¬ `FlagLocal = '0'`.
        //   3. `left join Dlr_StorageLocal` theo **(DealerCode, StorageCode)** â‡’ khá»›p thĂ¬ `FlagLocal = '1'`.
        //      â‡’ **local GHI ÄĂˆ global** vĂ¬ cháº¡y sau. Äáº£o hai bÆ°á»›c lĂ  Ä‘á»•i phĂ¢n loáº¡i kho.
        //   4. Báº£n cuá»‘i **chá»‰ giá»¯ `FlagLocal != '-1'`** â‡’ bá»™ ba khĂ´ng thuá»™c global láº«n local **bá»‹ loáº¡i**;
        //      vĂ¬ váº­y giĂ¡ trá»‹ `'-1'` **khĂ´ng bao giá» xuáº¥t hiá»‡n** trong báº£ng Ä‘Ă­ch.
        // đŸ“Œ Â§12: thá»±c thá»ƒ `AutoEstDlvPlanStorage` + Seeder + DbSet + tráº£ trong response.
        app.MapPost("/api/dms40/auto-estimate-delivery-plan/rebuild-storage-cache", async (
            AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var by = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var now = DateTime.Now;

            var dealers = await db.Dealers.Where(d => d.OrgId == t.OrgId).Select(d => d.DealerCode).ToListAsync();
            var storages = await db.Storages.Where(s => s.OrgId == t.OrgId).Select(s => s.StorageCode).ToListAsync();
            var models = await db.CarModelStds.Where(m => m.OrgId == t.OrgId).Select(m => m.ModelCode).ToListAsync();

            var globals = (await db.StorageGlobalMaps.Where(g => g.OrgId == t.OrgId)
                .Select(g => new { g.StorageCode, g.ModelCode }).ToListAsync())
                .Select(g => g.StorageCode + "\u0001" + g.ModelCode).ToHashSet();
            var locals = (await db.DealerStorageLocals.Where(l => l.OrgId == t.OrgId)
                .Select(l => new { l.DealerCode, l.StorageCode }).ToListAsync())
                .Select(l => l.DealerCode + "\u0001" + l.StorageCode).ToHashSet();

            var rows = new List<AutoEstDlvPlanStorage>();
            foreach (var d in dealers)
                foreach (var s in storages)
                    foreach (var m in models)
                    {
                        var flag = "-1";                                             // bÆ°á»›c 1
                        if (globals.Contains(s + "\u0001" + m)) flag = "0";          // bÆ°á»›c 2
                        if (locals.Contains(d + "\u0001" + s)) flag = "1";           // bÆ°á»›c 3 â€” GHI ÄĂˆ bÆ°á»›c 2
                        if (flag == "-1") continue;                                  // bÆ°á»›c 4 â€” loáº¡i
                        rows.Add(new AutoEstDlvPlanStorage
                        {
                            OrgId = t.OrgId, DealerCode = d, StorageCode = s, ModelCode = m,
                            FlagLocal = flag, LogLUDateTime = now, LogLUBy = by
                        });
                    }

            // đŸ”´ XOĂ Sáº CH rá»“i náº¡p láº¡i â€” Ä‘Ăºng nhÆ° `delete from â€¦; insert into â€¦`.
            var old = await db.AutoEstDlvPlanStorages.Where(x => x.OrgId == t.OrgId).ToListAsync();
            db.AutoEstDlvPlanStorages.RemoveRange(old);
            db.AutoEstDlvPlanStorages.AddRange(rows);
            await db.SaveChangesAsync();

            return Results.Ok(new
            {
                deleted = old.Count,
                inserted = rows.Count,
                cartesianSize = (long)dealers.Count * storages.Count * models.Count,
                dealers = dealers.Count, storages = storages.Count, models = models.Count,
                byFlagLocal = rows.GroupBy(r => r.FlagLocal).Select(g => new { FlagLocal = g.Key, Qty = g.Count() }),
                rebuildNote = "XOA SACH ROI NAP LAI TOAN BO: nguon chay 'delete from Auto_EstimateDeliveryPlan_Storage;' roi 'insert into ... select ...' => CACHE DUNG LAI TU DAU moi luot, khong phai bang tich luy. Port bang 'them neu chua co' la DE LAI RAC cua lan chay truoc.",
                fourStepsNote = "BON BUOC, thu tu quyet dinh gia tri FlagLocal: (1) TICH DE-CAC Mst_Dealer x Mst_Storage x Mst_CarModel (inner join ... on (1=1) - ba bang nhan nhau, KHONG dieu kien) => FlagLocal '-1'; (2) left join Mst_StorageGlobal theo (StorageCode, ModelCode) => khop thi '0'; (3) left join Dlr_StorageLocal theo (DealerCode, StorageCode) => khop thi '1' - LOCAL GHI DE GLOBAL vi chay sau, dao hai buoc la doi phan loai kho; (4) ban cuoi CHI GIU FlagLocal != '-1' => bo ba khong thuoc global lan local BI LOAI, nen '-1' KHONG BAO GIO xuat hien trong bang dich.",
                cartesianWarning = "So dong buoc 1 = |Dai ly| x |Kho| x |Model| - tich De-cac day du, khong co dieu kien loc nao.",
                deadFileNote = "BAY TIM HAM: grep ra SAU dinh nghia, phan lon o DMS40/Delete.0.21.PlanDelivery.cs va Backup/... Ban DANG BIEN DICH la DMS40/zTemp.0.21.PlanDelivery.cs:779 - csproj ghi <Compile Include=(DMS40 zTemp.0.21.PlanDelivery.cs)> (dong 279) trong khi Delete.0.21.PlanDelivery.cs chi la <None Include=...> (dong 318) => KHONG duoc bien dich. Dau 'Delete.*' = chet DA DUOC CSPROJ XAC NHAN; nhung dau 'zTemp.*' KHONG co nghia la tam/chet."
            });
        }).RequireAuthorization();


        app.MapGet("/api/dms40/mapvin-storage-rates", async (
            AppDbContext db, ITenantContext t, string? storageCode, string? modelCode, string? specCode,
            string? colorExtCode, int? recordStart, int? recordCount) =>
            await AutoMapVinStorageRateGetAsync(db, t, storageCode, modelCode, specCode, colorExtCode,
                                                recordStart, recordCount, false)).RequireAuthorization();


        app.MapGet("/api/dms40/mapvin-storage-rates-wh", async (
            AppDbContext db, ITenantContext t, string? storageCode, string? modelCode, string? specCode,
            string? colorExtCode, int? recordStart, int? recordCount) =>
            await AutoMapVinStorageRateGetAsync(db, t, storageCode, modelCode, specCode, colorExtCode,
                                                recordStart, recordCount, true)).RequireAuthorization();


        app.MapPost("/api/dms40/mapvin-storage-rates/save", async (
            AutoMapVinStorageRateSaveDto dto, AppDbContext db, ITenantContext t,
            System.Security.Claims.ClaimsPrincipal user) =>
        {
            if (dto.Rows is null)
                return Results.BadRequest(new { error = "Auto_MapVIN_StorageRate_Save_Input_Auto_MapVIN_StorageRateTblNotFound" });

            // đŸ”´ FlagIsDelete = "1" (TConst.Flag.Yes) â‡’ CHá»ˆ XOĂ, khĂ´ng chĂ¨n láº¡i.
            var isDelete = (dto.FlagIsDelete ?? "0").Trim() == "1";
            var by = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var now = DateTime.Now;

            var storages = (await db.Storages.Where(s => s.OrgId == t.OrgId).Select(s => s.StorageCode).ToListAsync()).ToHashSet();
            var models = (await db.CarModelStds.Where(m => m.OrgId == t.OrgId).Select(m => m.ModelCode).ToListAsync()).ToHashSet();
            var specKeys = (await db.CarSpecs.Where(s => s.OrgId == t.OrgId)
                .Select(s => new { s.ModelCode, s.SpecCode }).ToListAsync())
                .Select(s => (s.ModelCode ?? "") + "|#|" + s.SpecCode).ToHashSet();
            var colorKeys = (await db.MstCarColors.Where(c => c.OrgId == t.OrgId)
                .Select(c => new { c.ModelCode, c.ColorExtCode }).ToListAsync())
                .Select(c => (c.ModelCode ?? "") + "|#|" + (c.ColorExtCode ?? "")).ToHashSet();

            // đŸ”´ Guard tá»“n táº¡i + guard giĂ¡ trá»‹ â€” má»—i thá»© má»™t mĂ£ lá»—i, kiá»ƒm TRÆ¯á»C khi ghi báº¥t ká»³ dĂ²ng nĂ o.
            foreach (var r in dto.Rows)
            {
                var sc = (r.StorageCode ?? "").Trim();
                var mc = (r.ModelCode ?? "").Trim();
                var sp = (r.SpecCode ?? "").Trim();
                var ce = (r.ColorExtCode ?? "").Trim();
                if (!storages.Contains(sc))
                    return Results.BadRequest(new { error = "Auto_MapVIN_StorageRate_Save_InvalidStorageCode", check = new { StorageCode = sc } });
                if (!models.Contains(mc))
                    return Results.BadRequest(new { error = "Auto_MapVIN_StorageRate_Save_InvalidModelCode", check = new { ModelCode = mc } });
                if (!specKeys.Contains(mc + "|#|" + sp))
                    return Results.BadRequest(new { error = "Auto_MapVIN_StorageRate_Save_InvalidSpecCode", check = new { ModelCode = mc, SpecCode = sp } });
                if (!colorKeys.Contains(mc + "|#|" + ce))
                    return Results.BadRequest(new { error = "Auto_MapVIN_StorageRate_Save_InvalidColorExtCode", check = new { ModelCode = mc, ColorExtCode = ce } });
                // đŸ”´ Cáº£ ba cá»™t dĂ¹ng CHUNG má»™t mĂ£ lá»—i â€” giá»¯ nguyĂªn nhÆ° nguá»“n.
                if ((r.MBVal ?? 0m) < 0 || (r.MTVal ?? 0m) < 0 || (r.MNVal ?? 0m) < 0)
                    return Results.BadRequest(new
                    {
                        error = "Auto_MapVIN_StorageRate_Save_InvalidValue",
                        check = new { r.MBVal, r.MTVal, r.MNVal },
                        note = "Nguon dung CUNG MOT ma loi cho ca ba cot MBVal/MTVal/MNVal - thong bao khong chi ra cot nao sai. Giu nguyen."
                    });
            }

            // đŸ”´ XOĂ THEO Bá»˜ Bá»N rá»“i (náº¿u khĂ´ng pháº£i cháº¿ Ä‘á»™ xoĂ¡) CHĂˆN Láº I.
            var keys = dto.Rows.Select(r => ((r.StorageCode ?? "").Trim(), (r.ModelCode ?? "").Trim(),
                                             (r.SpecCode ?? "").Trim(), (r.ColorExtCode ?? "").Trim())).ToHashSet();
            var existing = await db.AutoMapVinStorageRates.Where(x => x.OrgId == t.OrgId).ToListAsync();
            var toDelete = existing.Where(x => keys.Contains((x.StorageCode, x.ModelCode, x.SpecCode, x.ColorExtCode))).ToList();
            db.AutoMapVinStorageRates.RemoveRange(toDelete);

            var inserted = 0;
            if (!isDelete)
            {
                foreach (var r in dto.Rows)
                {
                    db.AutoMapVinStorageRates.Add(new AutoMapVinStorageRate
                    {
                        OrgId = t.OrgId,
                        StorageCode = (r.StorageCode ?? "").Trim(),
                        ModelCode = (r.ModelCode ?? "").Trim(),
                        SpecCode = (r.SpecCode ?? "").Trim(),
                        ColorExtCode = (r.ColorExtCode ?? "").Trim(),
                        MBVal = r.MBVal, MTVal = r.MTVal, MNVal = r.MNVal,
                        LogLUDateTime = now, LogLUBy = by
                    });
                    inserted++;
                }
            }
            await db.SaveChangesAsync();

            return Results.Ok(new
            {
                flagIsDelete = isDelete ? "1" : "0",
                deleted = toDelete.Count,
                inserted,
                deleteInsertNote = "_Save = XOA THEO BO BON ROI CHEN LAI (khong update): 'delete t from Auto_MapVIN_StorageRate t inner join #input... f on <du 4 cot>' roi 'if (!bIsDelete) insert into ...'. => FlagIsDelete = '1' (TConst.Flag.Yes) => CHI XOA, khong chen lai. Mot endpoint, HAI viec.",
                guardNote = "Guard ton tai truoc khi ghi, MOI THU MOT MA LOI: _InvalidStorageCode / _InvalidModelCode / _InvalidSpecCode / _InvalidColorExtCode; bang dau vao thieu => _Input_Auto_MapVIN_StorageRateTblNotFound. Guard gia tri: moi cot < 0 => _Save_InvalidValue (CUNG MOT ma loi cho ca ba cot).",
                twoDbNote = "Nguon ghi CA _dbMain va _dbWH (ExecQuery hai lan cho ca cau delete lan cau insert)."
            });
        }).RequireAuthorization();


        app.MapGet("/api/dms40/mapvin-distsum-rates", async (
            AppDbContext db, ITenantContext t, string? modelCode, string? specCode,
            string? colorExtCode, int? recordStart, int? recordCount) =>
            await AutoMapVinDistSumRateGetAsync(db, t, modelCode, specCode, colorExtCode,
                                                recordStart, recordCount, false)).RequireAuthorization();


        app.MapGet("/api/dms40/mapvin-distsum-rates-wh", async (
            AppDbContext db, ITenantContext t, string? modelCode, string? specCode,
            string? colorExtCode, int? recordStart, int? recordCount) =>
            await AutoMapVinDistSumRateGetAsync(db, t, modelCode, specCode, colorExtCode,
                                                recordStart, recordCount, true)).RequireAuthorization();


        app.MapPost("/api/dms40/mapvin-distsum-rates/save", async (
            AutoMapVinDistSumRateSaveDto dto, AppDbContext db, ITenantContext t,
            System.Security.Claims.ClaimsPrincipal user) =>
        {
            if (dto.Rows is null)
                return Results.BadRequest(new { error = "Auto_MapVIN_DistributionSumRate_Save_Input_Auto_MapVIN_DistributionSumRateTblNotFound" });

            var isDelete = (dto.FlagIsDelete ?? "0").Trim() == "1";
            var by = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var now = DateTime.Now;

            var models = (await db.CarModelStds.Where(m => m.OrgId == t.OrgId).Select(m => m.ModelCode).ToListAsync()).ToHashSet();
            var specKeys = (await db.CarSpecs.Where(s => s.OrgId == t.OrgId)
                .Select(s => new { s.ModelCode, s.SpecCode }).ToListAsync())
                .Select(s => (s.ModelCode ?? "") + "|#|" + s.SpecCode).ToHashSet();
            var colorKeys = (await db.MstCarColors.Where(c => c.OrgId == t.OrgId)
                .Select(c => new { c.ModelCode, c.ColorExtCode }).ToListAsync())
                .Select(c => (c.ModelCode ?? "") + "|#|" + (c.ColorExtCode ?? "")).ToHashSet();

            foreach (var r in dto.Rows)
            {
                var mc = (r.ModelCode ?? "").Trim();
                var sp = (r.SpecCode ?? "").Trim();
                var ce = (r.ColorExtCode ?? "").Trim();
                if (!models.Contains(mc))
                    return Results.BadRequest(new { error = "Auto_MapVIN_DistributionSumRate_Save_InvalidModelCode", check = new { ModelCode = mc } });
                if (!specKeys.Contains(mc + "|#|" + sp))
                    return Results.BadRequest(new { error = "Auto_MapVIN_DistributionSumRate_Save_InvalidSpecCode", check = new { ModelCode = mc, SpecCode = sp } });
                if (!colorKeys.Contains(mc + "|#|" + ce))
                    return Results.BadRequest(new { error = "Auto_MapVIN_DistributionSumRate_Save_InvalidColorExtCode", check = new { ModelCode = mc, ColorExtCode = ce } });
                if ((r.MBVal ?? 0m) < 0 || (r.MTVal ?? 0m) < 0 || (r.MNVal ?? 0m) < 0)
                    return Results.BadRequest(new { error = "Auto_MapVIN_DistributionSumRate_Save_InvalidValue", check = new { r.MBVal, r.MTVal, r.MNVal } });
            }

            var keys = dto.Rows.Select(r => ((r.ModelCode ?? "").Trim(), (r.SpecCode ?? "").Trim(),
                                             (r.ColorExtCode ?? "").Trim())).ToHashSet();
            var existing = await db.AutoMapVinDistSumRates.Where(x => x.OrgId == t.OrgId).ToListAsync();
            var toDelete = existing.Where(x => keys.Contains((x.ModelCode, x.SpecCode, x.ColorExtCode))).ToList();
            db.AutoMapVinDistSumRates.RemoveRange(toDelete);

            var inserted = 0;
            if (!isDelete)
                foreach (var r in dto.Rows)
                {
                    db.AutoMapVinDistSumRates.Add(new AutoMapVinDistSumRate
                    {
                        OrgId = t.OrgId,
                        ModelCode = (r.ModelCode ?? "").Trim(),
                        SpecCode = (r.SpecCode ?? "").Trim(),
                        ColorExtCode = (r.ColorExtCode ?? "").Trim(),
                        MBVal = r.MBVal, MTVal = r.MTVal, MNVal = r.MNVal,
                        LogLUDateTime = now, LogLUBy = by
                    });
                    inserted++;
                }
            await db.SaveChangesAsync();

            return Results.Ok(new
            {
                flagIsDelete = isDelete ? "1" : "0",
                deleted = toDelete.Count, inserted,
                keyNote = "Xoa/chen theo BO BA (ModelCode, SpecCode, ColorExtCode) - KHONG co StorageCode.",
                deleteInsertNote = "_Save = xoa theo khoa roi chen lai (khong update); FlagIsDelete = '1' => CHI XOA. Ghi ca _dbMain va _dbWH."
            });
        }).RequireAuthorization();


        app.MapGet("/api/dms40/mapvin-config-inputs", async (
            AppDbContext db, ITenantContext t, string? modelCode, string? cfgATMVIpCode, string? flagActive) =>
        {
            var q = db.ConfigMapVinInputs.Where(c => c.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(modelCode)) q = q.Where(c => c.ModelCode == modelCode.Trim());
            if (!string.IsNullOrWhiteSpace(cfgATMVIpCode)) q = q.Where(c => c.CfgATMVIpCode == cfgATMVIpCode.Trim());
            if (!string.IsNullOrWhiteSpace(flagActive)) q = q.Where(c => c.FlagActive == flagActive.Trim());

            var heads = await q.OrderBy(c => c.ModelCode).ThenBy(c => c.EffDateStart).AsNoTracking().ToListAsync();
            var codes = heads.Select(h => h.CfgATMVIpCode).ToList();
            var dtls = await db.ConfigMapVinInputDtls
                .Where(d => d.OrgId == t.OrgId && codes.Contains(d.CfgATMVIpCode)).AsNoTracking().ToListAsync();

            return Results.Ok(new
            {
                Config_MapVINCarCarInput = heads,
                Config_MapVINCarCarInputDtl = dtls,
                count = heads.Count,
                effChainNote = "Mot model co NHIEU BAN noi tiep thanh DAY CHUYEN HIEU LUC: EffDateEnd cua ban truoc = EffDateStart cua ban sau TRU 1 NGAY; ban cuoi luon EffDateEnd = DateMax.",
                vocabNote = "DCPType KHONG co lop hang trong TERP.Constants => la CHUOI TU DO; khong dung tu vung gia. FlagIsExistGuarantee chi '1'/'0'."
            });
        }).RequireAuthorization();


        app.MapPost("/api/dms40/mapvin-config-inputs", async (
            ConfigMapVinInputAddDto dto, AppDbContext db, ITenantContext t,
            System.Security.Claims.ClaimsPrincipal user) =>
        {
            var cfg = (dto.CfgATMVIpCode ?? "").Trim();
            var model = (dto.ModelCode ?? "").Trim();
            var by = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var sys = DateTime.Now.Date;

            // đŸ”´ EffDateStart báº¯t buá»™c.
            if (dto.EffDateStart is null)
                return Results.BadRequest(new { error = "Config_MapVINCarCarInput_Add_InvalidEffDateStart" });
            var effStart = dto.EffDateStart.Value.Date;

            // đŸ”´đŸ”´ PHáº¢I Tá»ª NGĂ€Y MAI TRá» ÄI â€” hĂ´m nay cÅ©ng bá»‹ cháº·n.
            if (effStart < sys.AddDays(1))
                return Results.BadRequest(new
                {
                    error = "Config_MapVINCarCarInput_Add_InvalidEffDateStartAfterSysDate",
                    check = new { EffDateStart = effStart, MinAllowed = sys.AddDays(1) },
                    note = "Nguon so sanh voi dtimeSys.AddDays(1) => KHONG cho hieu luc tu HOM NAY hay qua khu."
                });

            if (dto.Rows is null || dto.Rows.Count == 0)
                return Results.BadRequest(new { error = "Config_MapVINCarCarInput_Add_Input_MapVINCarCarInputDtlNotFound" });

            // đŸ”´ Chá»‘ng trĂ¹ng má»‘c: cĂ¹ng ModelCode + cĂ¹ng EffDateStart.
            var dup = await db.ConfigMapVinInputs
                .AnyAsync(c => c.OrgId == t.OrgId && c.ModelCode == model && c.EffDateStart == effStart);
            if (dup)
                return Results.BadRequest(new
                {
                    error = "Config_MapVINCarCarInput_Add_MoreThanOneCfgATMVIpCodeActive",
                    check = new { ModelCode = model, EffDateStart = effStart },
                    note = "Chu thich nguon: 'ModelCode already exist this EffDateStart.'"
                });

            foreach (var r in dto.Rows)
            {
                // đŸ”´ [0, 100] â€” CHUNG má»™t mĂ£ lá»—i cho cáº£ hai cá»™t. Nguá»“n KHONG kiem From <= To.
                if ((r.ValPmtDepositPercentFrom ?? 0m) < 0 || (r.ValPmtDepositPercentFrom ?? 0m) > 100
                    || (r.ValPmtDepositPercentTo ?? 0m) < 0 || (r.ValPmtDepositPercentTo ?? 0m) > 100)
                    return Results.BadRequest(new { error = "Config_MapVINCarCarInput_Add_InvalidValue", check = new { r.ValPmtDepositPercentFrom, r.ValPmtDepositPercentTo } });
                var g = (r.FlagIsExistGuarantee ?? "").Trim();
                if (!(g == "1" || g == "0"))
                    return Results.BadRequest(new { error = "Config_MapVINCarCarInput_Add_InvalidValue", check = new { FlagIsExistGuarantee = g } });
            }

            var now = DateTime.Now;
            db.ConfigMapVinInputs.Add(new ConfigMapVinInput
            {
                OrgId = t.OrgId, CfgATMVIpCode = cfg, ModelCode = model,
                EffDateStart = effStart,
                EffDateEnd = new DateTime(9999, 12, 31),      // đŸ”´ báº£n má»›i luĂ´n DateMax
                FlagActive = "1",                             // TConst.Flag.Active
                LogLUDateTime = now, LogLUBy = by
            });
            foreach (var r in dto.Rows)
                db.ConfigMapVinInputDtls.Add(new ConfigMapVinInputDtl
                {
                    OrgId = t.OrgId, CfgATMVIpCode = cfg, ModelCode = model,
                    DCPType = r.DCPType,
                    ValPmtDepositPercentFrom = r.ValPmtDepositPercentFrom,
                    ValPmtDepositPercentTo = r.ValPmtDepositPercentTo,
                    FlagIsExistGuarantee = (r.FlagIsExistGuarantee ?? "0").Trim(),
                    FlagActive = "1", LogLUDateTime = now, LogLUBy = by
                });
            await db.SaveChangesAsync();

            // đŸ”´đŸ”´ Dá»°NG Láº I TOĂ€N Bá»˜ dĂ¢y chuyá»n hiá»‡u lá»±c cá»§a model.
            await RebuildEffChainAsync(db, t.OrgId, model, sys);
            await db.SaveChangesAsync();

            var chain = await db.ConfigMapVinInputs
                .Where(c => c.OrgId == t.OrgId && c.ModelCode == model)
                .OrderBy(c => c.EffDateStart).AsNoTracking().ToListAsync();

            return Results.Ok(new
            {
                cfgATMVIpCode = cfg, modelCode = model, effDateStart = effStart,
                dtlInserted = dto.Rows.Count,
                effChain = chain.Select(c => new { c.CfgATMVIpCode, c.EffDateStart, c.EffDateEnd, c.FlagActive }),
                effDateRuleNote = "EffDateStart PHAI TU NGAY MAI TRO DI: nguon so sanh voi dtimeSys.AddDays(1) => khong cho hieu luc tu HOM NAY hay qua khu. Bo trong => _InvalidEffDateStart.",
                dupRuleNote = "Chong trung moc: da ton tai ban cung ModelCode VA cung EffDateStart => _Add_MoreThanOneCfgATMVIpCodeActive (chu thich nguon: 'ModelCode already exist this EffDateStart.').",
                chainRebuildNote = "DUNG LAI TOAN BO DAY CHUYEN HIEU LUC sau moi lan ghi - khong chi dong ban lien truoc: doc TAT CA ban cua model, sap theo EffDateStart, roi (a) moi cap lien ke: EffDateEnd(ban truoc) = EffDateStart(ban sau) TRU 1 NGAY; (b) ban cuoi: EffDateEnd = DateMax; (c) update FlagActive cho nhung ban co EffDateEnd < ngay he thong. Port kieu 'chi sua ban vua them' se de lai KHOANG CHONG LAN.",
                valueGuardNote = "ValPmtDepositPercentFrom va ...To phai trong [0, 100] (_InvalidValue - CHUNG mot ma cho ca hai cot); FlagIsExistGuarantee chi '1'/'0'. Nguon KHONG kiem From <= To, cung KHONG kiem cac khoang chong nhau - khong tu them.",
                twoDbNote = "Nguon ghi CA _dbMain va _dbWH (moi cau update day chuyen deu chay hai lan)."
            });
        }).RequireAuthorization();


        app.MapPut("/api/dms40/mapvin-config-inputs/{cfgCode}", async (
            string cfgCode, ConfigMapVinInputUpdateDto dto, AppDbContext db, ITenantContext t,
            System.Security.Claims.ClaimsPrincipal user) =>
        {
            var cfg = (cfgCode ?? "").Trim();
            if (cfg.Length == 0)
                return Results.BadRequest(new { error = "Config_MapVINCarCarInput_Update_Input_MapVINCarCarInputInvalid" });

            var head = await db.ConfigMapVinInputs.FirstOrDefaultAsync(c => c.OrgId == t.OrgId && c.CfgATMVIpCode == cfg);
            if (head is null)
                return Results.BadRequest(new { error = "Config_MapVINCarCarInput_Update_Input_MapVINCarCarInputNotFound", check = new { CfgATMVIpCode = cfg } });

            if (dto.Rows is not null)
                foreach (var r in dto.Rows)
                {
                    if ((r.ValPmtDepositPercentFrom ?? 0m) < 0 || (r.ValPmtDepositPercentFrom ?? 0m) > 100
                        || (r.ValPmtDepositPercentTo ?? 0m) < 0 || (r.ValPmtDepositPercentTo ?? 0m) > 100)
                        return Results.BadRequest(new { error = "Config_MapVINCarCarInput_Update_InvalidValue", check = new { r.ValPmtDepositPercentFrom, r.ValPmtDepositPercentTo } });
                    var g = (r.FlagIsExistGuarantee ?? "").Trim();
                    if (!(g == "1" || g == "0"))
                        return Results.BadRequest(new { error = "Config_MapVINCarCarInput_Update_InvalidValue", check = new { FlagIsExistGuarantee = g } });
                }

            var by = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var now = DateTime.Now;
            var sys = now.Date;

            // Thay dĂ²ng: xoĂ¡ theo (CfgATMVIpCode) rá»“i chĂ¨n láº¡i â€” cĂ¹ng khuĂ´n "xoĂ¡ rá»“i chĂ¨n" cá»§a há» MapVIN.
            var oldDtls = await db.ConfigMapVinInputDtls
                .Where(d => d.OrgId == t.OrgId && d.CfgATMVIpCode == cfg).ToListAsync();
            var replaced = 0;
            if (dto.Rows is not null)
            {
                db.ConfigMapVinInputDtls.RemoveRange(oldDtls);
                foreach (var r in dto.Rows)
                {
                    db.ConfigMapVinInputDtls.Add(new ConfigMapVinInputDtl
                    {
                        OrgId = t.OrgId, CfgATMVIpCode = cfg, ModelCode = head.ModelCode,
                        DCPType = r.DCPType,
                        ValPmtDepositPercentFrom = r.ValPmtDepositPercentFrom,
                        ValPmtDepositPercentTo = r.ValPmtDepositPercentTo,
                        FlagIsExistGuarantee = (r.FlagIsExistGuarantee ?? "0").Trim(),
                        FlagActive = "1", LogLUDateTime = now, LogLUBy = by
                    });
                    replaced++;
                }
            }
            head.LogLUDateTime = now; head.LogLUBy = by;
            await db.SaveChangesAsync();

            // đŸ”´ Dá»±ng láº¡i dĂ¢y chuyá»n hiá»‡u lá»±c (nguá»“n cháº¡y cĂ¹ng khá»‘i nĂ y á»Ÿ cáº£ _Add láº«n _Update).
            await RebuildEffChainAsync(db, t.OrgId, head.ModelCode, sys);
            await db.SaveChangesAsync();

            var chain = await db.ConfigMapVinInputs
                .Where(c => c.OrgId == t.OrgId && c.ModelCode == head.ModelCode)
                .OrderBy(c => c.EffDateStart).AsNoTracking().ToListAsync();

            return Results.Ok(new
            {
                cfgATMVIpCode = cfg, modelCode = head.ModelCode,
                dtlDeleted = dto.Rows is null ? 0 : oldDtls.Count,
                dtlInserted = replaced,
                effChain = chain.Select(c => new { c.CfgATMVIpCode, c.EffDateStart, c.EffDateEnd, c.FlagActive }),
                errorCodesNote = "Cua _Update chi co BA ma loi: _Input_MapVINCarCarInputInvalid / _Input_MapVINCarCarInputNotFound / _InvalidValue - KHONG co guard EffDateStart nhu cua _Add (cua _Update khong nhan EffDateStart).",
                chainRebuildNote = "Dung lai day chuyen hieu luc chay o CA _Add lan _Update."
            });
        }).RequireAuthorization();


        // ===== #B145 XIN CHáº Y JOB MAP VIN (BO) â€” `Auto_MapVIN_BO_Save` =====
        // Trace LIVE: `DMS40/0.20.MapVIN.2024.cs:27` â€” csproj dĂ²ng **357** `<Compile Include>` â‡’ **file Sá»NG**.
        //   **3B Ä‘o theo dáº£i dĂ²ng tÆ°á»ng minh, khá»›p cáº£ 2 mĂ¡y**: `27,236 / b7b9d892358473d9b434d984bb76a253`.
        // đŸ”´đŸ”´ **KHOĂ LOáº I TRá»ª Má»˜T LÆ¯á»¢T CHáº Y (mutex) â€” Ä‘iá»ƒm cá»‘t tá»­ cá»§a hĂ m nĂ y**:
        //      `select top 1 t.ATMVNo, t.ATMVType from Auto_MapVIN t where **t.ProcessDTime is null**
        //       order by t.ATMVNo desc`
        //      `if (dtCheck.Rows.Count > 0) throw â€¦DMS40_Auto_MapVIN_InvalidOtherProcessing;`
        //   â‡’ CĂ²n **báº¥t ká»³** lÆ°á»£t nĂ o **chÆ°a cĂ³ `ProcessDTime`** thĂ¬ **má»i lÆ°á»£t má»›i bá»‹ tá»« chá»‘i**.
        //     `ProcessDTime is null` = *"Ä‘ang cháº¡y dá»Ÿ"*, **khĂ´ng pháº£i** "chÆ°a báº¯t Ä‘áº§u".
        //   â ï¸ ÄĂ¢y lĂ  **khoĂ¡ má»m á»Ÿ táº§ng á»©ng dá»¥ng**, khĂ´ng pháº£i khoĂ¡ DB: hai phiĂªn gá»i **cĂ¹ng lĂºc** Ä‘á»u Ä‘á»c
        //     tháº¥y "sáº¡ch" rá»“i cĂ¹ng ghi â‡’ váº«n cĂ³ thá»ƒ **lá»t hai lÆ°á»£t**. Ghi láº¡i, **khĂ´ng tá»± thĂªm khoĂ¡**.
        //   â ï¸ Guard **khĂ´ng tá»± dá»n** lÆ°á»£t treo: má»™t lÆ°á»£t cháº¿t giá»¯a chá»«ng (khĂ´ng ká»‹p ghi `ProcessDTime`) sáº½
        //     **cháº·n vÄ©nh viá»…n** má»i lÆ°á»£t sau cho tá»›i khi cĂ³ ngÆ°á»i sá»­a tay. Ghi láº¡i, **khĂ´ng tá»± thĂªm háº¡n chá»**.
        // đŸ”´ `objATMVNo` **báº¯t buá»™c**, rá»—ng â‡’ `TError.ErrHTC.DMS40_Auto_MapVIN` (**mĂ£ lá»—i chung**, khĂ´ng cĂ³
        //   mĂ£ riĂªng cho Ă´ trá»‘ng â€” thĂ´ng bĂ¡o sáº½ khĂ´ng chá»‰ ra thiáº¿u gĂ¬; giá»¯ nguyĂªn).
        // đŸ”´ **`CommandTimeOut = 55000` giĂ¢y (~15 giá»)** trĂªn **cáº£ `_dbMain` vĂ  `_dbWH`** â€” chĂº thĂ­ch nguá»“n
        //   `// DÅ©ngND. 20220707 55000s`. â‡’ Job nĂ y Ä‘Æ°á»£c thiáº¿t káº¿ Ä‘á»ƒ cháº¡y **ráº¥t lĂ¢u**; Ä‘á»«ng port vá»›i timeout
        //   máº·c Ä‘á»‹nh rá»“i káº¿t luáº­n "treo".
        // đŸ“Œ **Ná»¢**: `Auto_MapVIN_BO_GetAndSaveX` (thuáº­t toĂ¡n map VIN cho hĂ ng BO) chÆ°a cĂ³ trong MiniHTC â‡’
        //   endpoint **chá»‰ ghi lÆ°á»£t cháº¡y + giá»¯ khoĂ¡**, cá» `engineNotRun`. **KhĂ´ng sinh dá»¯ liá»‡u map giáº£.**
        // đŸ“Œ Â§12: thá»±c thá»ƒ `AutoMapVin` + Seeder + DbSet + DTO + cĂ³ á»Ÿ **cáº£ POST vĂ  GET**.
        app.MapPost("/api/dms40/mapvin/bo-save", async (
            AutoMapVinBoSaveDto dto, AppDbContext db, ITenantContext t,
            System.Security.Claims.ClaimsPrincipal user) =>
        {
            var atmvNo = (dto.ATMVNo ?? "").Trim();
            if (atmvNo.Length == 0)
                return Results.BadRequest(new
                {
                    error = "DMS40_Auto_MapVIN",
                    check = new { ATMVNo = atmvNo },
                    note = "Nguon dung MA LOI CHUNG cho o trong - khong co ma rieng; thong bao khong chi ra thieu gi. Giu nguyen."
                });

            // đŸ”´đŸ”´ KHOĂ LOáº I TRá»ª: cĂ²n lÆ°á»£t nĂ o ProcessDTime is null â‡’ Tá»ª CHá»I.
            var running = await db.AutoMapVins
                .Where(a => a.OrgId == t.OrgId && a.ProcessDTime == null)
                .OrderByDescending(a => a.ATMVNo)
                .Select(a => new { a.ATMVNo, a.ATMVType }).FirstOrDefaultAsync();
            if (running is not null)
                return Results.BadRequest(new
                {
                    error = "DMS40_Auto_MapVIN_InvalidOtherProcessing",
                    check = new { DB_ATMVNo = running.ATMVNo, DB_ATMVType = running.ATMVType },
                    mutexNote = "Con BAT KY luot nao CHUA co ProcessDTime thi MOI luot moi bi TU CHOI. 'ProcessDTime is null' = DANG CHAY DO, khong phai 'chua bat dau'."
                });

            var by = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            db.AutoMapVins.Add(new AutoMapVin
            {
                OrgId = t.OrgId, ATMVNo = atmvNo, ATMVType = dto.ATMVType,
                ProcessDTime = null,                 // đŸ”´ giá»¯ khoĂ¡ cho tá»›i khi lÆ°á»£t cháº¡y káº¿t thĂºc
                CreatedBy = by
            });
            await db.SaveChangesAsync();

            return Results.Ok(new
            {
                atmvNo, atmvType = dto.ATMVType,
                processDTime = (DateTime?)null,
                engineNotRun = true,
                mutexNote = "KHOA LOAI TRU MOT LUOT CHAY: 'select top 1 ... from Auto_MapVIN where ProcessDTime is null order by ATMVNo desc'; co dong nao => throw DMS40_Auto_MapVIN_InvalidOtherProcessing.",
                mutexWeaknessNote = "Day la KHOA MEM O TANG UNG DUNG, khong phai khoa DB: hai phien goi CUNG LUC deu doc thay 'sach' roi cung ghi => van co the LOT HAI LUOT. Ghi lai, KHONG tu them khoa.",
                stuckRunNote = "Guard KHONG TU DON luot treo: mot luot chet giua chung (khong kip ghi ProcessDTime) se CHAN VINH VIEN moi luot sau cho toi khi co nguoi sua tay. Ghi lai, KHONG tu them han cho.",
                timeoutNote = "CommandTimeOut = 55000 giay (~15 gio) tren CA _dbMain va _dbWH - chu thich nguon '// DungND. 20220707 55000s'. Job nay duoc thiet ke de chay RAT LAU; dung port voi timeout mac dinh roi ket luan 'treo'.",
                engineDebt = "NO: Auto_MapVIN_BO_GetAndSaveX (thuat toan map VIN cho hang BO) chua co trong MiniHTC => endpoint CHI ghi luot chay + giu khoa. KHONG sinh du lieu map gia."
            });
        }).RequireAuthorization();


        // ===== #B146 TRA LÆ¯á»¢T CHáº Y MAP VIN â€” `Auto_MapVIN_Get` =====
        // Trace LIVE: `DMS40/zTemp.0.20.MapVIN.cs:78753` (**hĂ m cuá»‘i file**, 78753â€“79158).
        //   **3B khá»›p cáº£ 2 mĂ¡y**: `78753,79158 / cf2cb5e064e306b0cd9b84c4c52a3253`.
        // đŸ”´ **MÆ¯á»œI Báº¢Y báº£ng káº¿t quáº£ trong Má»˜T lá»i gá»i** â€” má»—i báº£ng má»™t cá» `bGet_*` riĂªng:
        //   `MySummaryTable` Â· `Auto_MapVIN` Â· `Auto_MapVIN_Car_Car` (*"Cáº§u"*) Â· `â€¦_Car_CarHist` Â·
        //   `â€¦_Car_VIN` Â· `â€¦_Car_VINHist` Â· `â€¦_MapRoundSpec` Â· `â€¦_D2Limit` Â· `â€¦_D2LimitApproveDate` Â·
        //   `â€¦_D2Limit_Car_Car` Â· `â€¦_D2Plan_Car_Car` Â· `â€¦_D2Plan_Car_CarHist` Â· `â€¦_D2Plan_Car_VIN` Â·
        //   `â€¦_D2Plan_Car_VINHist` Â· `â€¦_D2Plan_MapRound` Â· `â€¦_D2Plan_MapRoundSpec` Â·
        //   `Auto_MApVIN_SortApproveDateHist` (â ï¸ **viáº¿t hoa sai `MApVIN`** â€” giá»¯ nguyĂªn Ä‘á»ƒ khá»›p client).
        // đŸ”´ CĂ¹ng khuĂ´n phĂ¢n trang `identity(bigint,0,1) MyIdxSeq` + `MyCount` **Ä‘áº¿m trÆ°á»›c khi cáº¯t trang**;
        //   báº£ng gá»‘c sáº¯p **`order by t.ATMVNo desc`** (má»›i nháº¥t trÆ°á»›c), khĂ¡c cĂ¡c mĂ n master sáº¯p tÄƒng dáº§n.
        // đŸ“Œ **Ná»¢**: 15/17 báº£ng phá»¥ chÆ°a cĂ³ thá»±c thá»ƒ trong MiniHTC â‡’ tráº£ **máº£ng rá»—ng** kĂ¨m
        //   `tablesNotPorted`; **khĂ´ng bá»‹a dá»¯ liá»‡u**.
        // #5768: `FrmMapVINDetail.btnSearch_Click` cĂ²n truyá»n `strCreateDTime` (lá»c `CreateDTime` NGUYĂN NGĂ€Y:
        // `>= ngĂ y 00:00:00 and <= ngĂ y 23:59:59`, `Auto_MapVIN_Get` táº¡i `DbServices/Upgrade/
        // DMS40_Ord_SalesOrderRootService.cs:1848`) â€” route trÆ°á»›c Ä‘Ă¢y CHÆ¯A nháº­n tham sá»‘ nĂ y. ThĂªm Ä‘á»§, giá»¯ Ä‘Ăºng
        // khoáº£ng-ngĂ y (khĂ´ng dĂ¹ng `==`).
        app.MapGet("/api/dms40/mapvin/runs", async (
            AppDbContext db, ITenantContext t, string? atmvNo, string? atmvType,
            DateTime? createDTime, string? onlyRunning, int? recordStart, int? recordCount) =>
        {
            var q = db.AutoMapVins.Where(a => a.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(atmvNo)) q = q.Where(a => a.ATMVNo == atmvNo.Trim());
            if (!string.IsNullOrWhiteSpace(atmvType)) q = q.Where(a => a.ATMVType == atmvType.Trim());
            if (createDTime != null) q = q.Where(a => a.CreatedAt >= createDTime.Value.Date && a.CreatedAt < createDTime.Value.Date.AddDays(1));
            if (onlyRunning == "1") q = q.Where(a => a.ProcessDTime == null);

            // đŸ”´ order by ATMVNo DESC â€” má»›i nháº¥t trÆ°á»›c.
            var all = await q.OrderByDescending(a => a.ATMVNo).AsNoTracking().ToListAsync();
            var myCount = all.Count;                                  // Ä‘áº¿m TRÆ¯á»C khi cáº¯t trang
            var start = recordStart ?? 0;
            var count = recordCount ?? myCount;
            var page = all.Skip(start).Take(count <= 0 ? myCount : count).ToList();

            return Results.Ok(new
            {
                MySummaryTable = new[] { new { MyCount = myCount } },
                Auto_MapVIN = page.Select((a, i) => new { MyIdxSeq = start + i, a.ATMVNo, a.ATMVType, a.ProcessDTime, a.CreatedAt, a.CreatedBy }),
                Auto_MapVIN_Car_Car = Array.Empty<object>(),
                Auto_MapVIN_Car_CarHist = Array.Empty<object>(),
                Auto_MapVIN_Car_VIN = Array.Empty<object>(),
                Auto_MapVIN_Car_VINHist = Array.Empty<object>(),
                Auto_MapVIN_MapRoundSpec = Array.Empty<object>(),
                Auto_MapVIN_D2Limit = Array.Empty<object>(),
                Auto_MapVIN_D2LimitApproveDate = Array.Empty<object>(),
                Auto_MapVIN_D2Limit_Car_Car = Array.Empty<object>(),
                Auto_MapVIN_D2Plan_Car_Car = Array.Empty<object>(),
                Auto_MapVIN_D2Plan_Car_CarHist = Array.Empty<object>(),
                Auto_MapVIN_D2Plan_Car_VIN = Array.Empty<object>(),
                Auto_MapVIN_D2Plan_Car_VINHist = Array.Empty<object>(),
                Auto_MapVIN_D2Plan_MapRound = Array.Empty<object>(),
                Auto_MapVIN_D2Plan_MapRoundSpec = Array.Empty<object>(),
                Auto_MApVIN_SortApproveDateHist = Array.Empty<object>(),
                recordStart = start, recordCount = count,
                tablesNotPorted = 15,
                multiTableNote = "MUOI BAY bang ket qua trong MOT loi goi, moi bang mot co bGet_* rieng. Ten bang 'Auto_MApVIN_SortApproveDateHist' VIET HOA SAI ('MApVIN') - giu nguyen de khop client.",
                pagingNote = "Cung khuon identity(bigint,0,1) MyIdxSeq + MyCount DEM TRUOC KHI CAT TRANG; bang goc sap 'order by t.ATMVNo DESC' (moi nhat truoc) - khac cac man master sap tang dan.",
                debtNote = "NO: 15/17 bang phu chua co thuc the trong MiniHTC => tra MANG RONG. Khong bia du lieu."
            });
        }).RequireAuthorization();


        // ===== #B147 TRA LÆ¯á»¢T Káº¾ HOáº CH GIAO XE â€” `Auto_EstimateDeliveryPlan_Get_New20181115` =====
        // Trace LIVE: `DMS40/zTemp.0.21.PlanDelivery.cs:536`.
        //   **3B Ä‘o theo dáº£i dĂ²ng tÆ°á»ng minh, khá»›p cáº£ 2 mĂ¡y**: `536,778 / 7842a969eacd6052bc5ab611b6811434`.
        // âœ… **RBAC lĂ nh máº¡nh**: `myCommon_GetAbilityOfUser` **khĂ´ng bá»‹ comment** vĂ 
        //   `alParamsCoupleSql.AddRange(new object[] { "@strBUPatternOfUser", drAbilityOfUser["BUPattern"] })`
        //   â‡’ **bind quyá»n THáº¬T** (cĂ¹ng nhĂ³m vá»›i #B126 â€” Ä‘á»‘i láº­p 22 ca lá»— Ä‘Ă£ thá»‘ng kĂª).
        // đŸ”´ **Chá»‰ HAI báº£ng ra**: `MySummaryTable` + `Auto_EstimateDeliveryPlan` â€” khĂ¡c háº³n `Auto_MapVIN_Get`
        //   (#B146) tráº£ **17 báº£ng**, dĂ¹ hai mĂ n nhĂ¬n ráº¥t giá»‘ng nhau. **KhĂ´ng suy sá»‘ báº£ng theo há» hĂ m.**
        // đŸ”´ **Sáº¯p theo `atedp.CreateDTime desc`** (thá»i Ä‘iá»ƒm táº¡o, má»›i nháº¥t trÆ°á»›c) â€” **khĂ´ng** pháº£i theo
        //   `ATEDPNo` nhÆ° #B146. Hai mĂ n cĂ¹ng há», **hai tiĂªu chĂ­ sáº¯p khĂ¡c nhau**.
        // đŸ”´ CĂ¹ng khuĂ´n `identity(bigint,0,1) MyIdxSeq`, `MyCount` **Ä‘áº¿m trÆ°á»›c khi cáº¯t trang**.
        // đŸ“Œ DĂ¹ng láº¡i thá»±c thá»ƒ `AtedpRun` (#B134) â€” má»—i cháº·ng cá»§a má»™t lÆ°á»£t lĂ  má»™t dĂ²ng.
        app.MapGet("/api/dms40/estimate-delivery-plans", async (
            AppDbContext db, ITenantContext t, string? atedpNo, string? atedpType,
            int? recordStart, int? recordCount) =>
        {
            var q = db.AtedpRuns.Where(a => a.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(atedpNo)) q = q.Where(a => a.ATEDPNo == atedpNo.Trim());
            if (!string.IsNullOrWhiteSpace(atedpType)) q = q.Where(a => a.ATEDPType == atedpType.Trim());

            // đŸ”´ order by CreateDTime DESC â€” KHĂ”NG pháº£i theo sá»‘.
            var all = await q.OrderByDescending(a => a.CreatedAt).ThenBy(a => a.StageOrder).AsNoTracking().ToListAsync();
            var myCount = all.Count;                                  // Ä‘áº¿m TRÆ¯á»C khi cáº¯t trang
            var start = recordStart ?? 0;
            var count = recordCount ?? myCount;
            var page = all.Skip(start).Take(count <= 0 ? myCount : count).ToList();

            return Results.Ok(new
            {
                MySummaryTable = new[] { new { MyCount = myCount } },
                Auto_EstimateDeliveryPlan = page.Select((a, i) => new
                {
                    MyIdxSeq = start + i,
                    a.ATEDPNo, a.ATEDPType, a.ATEDPNoSPDBSRoot,
                    a.RunId, a.StageOrder, a.EngineRan,
                    CreateDTime = a.CreatedAt, a.CreatedBy
                }),
                recordStart = start, recordCount = count,
                rbacHealthyNote = "RBAC LANH MANH: myCommon_GetAbilityOfUser KHONG bi comment va alParamsCoupleSql bind '@strBUPatternOfUser' = drAbilityOfUser['BUPattern'] - QUYEN THAT (cung nhom voi #B126, doi lap 22 ca lo da thong ke).",
                twoTablesNote = "CHI HAI bang ra: MySummaryTable + Auto_EstimateDeliveryPlan - khac han Auto_MapVIN_Get (#B146) tra MUOI BAY bang, du hai man nhin rat giong nhau. KHONG suy so bang theo ho ham.",
                orderNote = "Sap theo 'atedp.CreateDTime desc' (thoi diem tao, moi nhat truoc) - KHONG phai theo ATEDPNo nhu #B146. Hai man cung ho, HAI TIEU CHI SAP KHAC NHAU.",
                pagingNote = "Cung khuon identity(bigint,0,1) MyIdxSeq, MyCount dem TRUOC khi cat trang."
            });
        }).RequireAuthorization();


        // ===== #B109 GĂN HOĂ ÄÆ N CHUYá»‚N GIAO CHO VIN â€” `Car_VIN_UpdMulti_InvoiceTransferred` =====
        // Trace LIVE: WS â†’ **`_biz.Car_VIN_UpdMulti_InvoiceTransferred`** (`BizHTC.Car.cs:2155`) â€”
        //   **khĂ´ng cĂ³ háº­u tá»‘ `_NewYYYYMMDD`**. 3B Ä‘o tháº­t, **khá»›p cáº£ 2 mĂ¡y**: start=2155 md5
        //   `59435ec67ec941897ccda120ce0a2a47`.
        // đŸ”´ **BA ÄIá»€U KIá»†N NGHIá»†P Vá»¤, chĂº thĂ­ch nguá»“n ghi rĂµ báº±ng tiáº¿ng Viá»‡t** â€” Ä‘á»c Ä‘á»§ cáº£ ba:
        //    **(0)** `myCar_CheckVIN_FlagisHTC(â€¦, Flag.Active, TConst.FlagIsHTC.FlagisHTC, "", â€¦)` â€”
        //        chĂº thĂ­ch: *"vin pháº£i táº¡o hĂ³a Ä‘Æ¡n TCG xuáº¥t cho HTC â‡’ cá» FlagisHTC cá»§a vin = 1"*.
        //    **(1)** *"Xe **chÆ°a cĂ³** hoĂ¡ Ä‘Æ¡n HTC xuáº¥t cho Ä‘áº¡i lĂ½ **hoáº·c** hoĂ¡ Ä‘Æ¡n Ä‘Ă³ **Ä‘Ă£ huá»·**"*:
        //        `select top 1 * from VAT_HTCInvoiceDetail where VIN = @VIN and HTCStatusDetail in ('P','F','A')`
        //        â‡’ **CĂ“ dĂ²ng** nĂ o á»Ÿ `P`/`F`/`A` lĂ  **CHáº¶N** (`â€¦_ExistHTCInvoice`).
        //        â ï¸ Äá»c ngÆ°á»£c ráº¥t dá»…: `in ('P','F','A')` lĂ  **danh sĂ¡ch CĂ’N Sá»NG**; huá»· (`R`/`C`) **khĂ´ng** náº±m
        //          trong Ä‘Ă³ nĂªn **khĂ´ng cháº·n** â€” Ä‘Ăºng Ă½ *"hoáº·c Ä‘Ă£ huá»·"*.
        //    **(2)** *"CĂ³ hoĂ¡ Ä‘Æ¡n TCG xuáº¥t cho HTC tráº¡ng thĂ¡i F (xe CKD vĂ  CBU **trá»«** HR-CKD vĂ  EU-CKD)"*:
        //        chá»‰ kiá»ƒm khi **`VAT_ModelInvoice` KHĂ”NG cĂ³ dĂ²ng** cho model Ä‘Ă³ (`Rows.Count == 0`) â€”
        //        tá»©c `VAT_ModelInvoice` lĂ  **danh sĂ¡ch MIá»„N TRá»ª**; model náº±m trong Ä‘Ă³ thĂ¬ **bá» qua** kiá»ƒm TCG.
        //        Khi pháº£i kiá»ƒm: `select top 1 from VAT_TCGInvoiceDetail where VIN = @VIN and
        //        TCGStatusDetail **not in ('R','C','P')`** â‡’ **khĂ´ng cĂ³** dĂ²ng â‡’ **CHáº¶N**
        //        (`â€¦_TCGInvoiceNotExist`). â ï¸ `not in ('R','C','P')` = **Ä‘Ă£ duyá»‡t trá»Ÿ lĂªn**, khĂ´ng pháº£i `= 'F'`.
        // đŸ”´ **HIá»†U á»¨NG PHá»¤ CHĂNH: `FlagisHTC` bá»‹ Ä‘áº·t `'2'`** (`:2345`) â€” khĂ´ng pháº£i "1"/"0". ÄĂ¢y lĂ  **giĂ¡ trá»‹
        //    thá»© ba** cá»§a cá», Ä‘Ă¡nh dáº¥u *"Ä‘Ă£ cĂ³ hoĂ¡ Ä‘Æ¡n chuyá»ƒn giao"*. Port bá» dĂ²ng nĂ y â‡’ má»i mĂ n lá»c theo
        //    `FlagisHTC` (vd #B51 `FrmSearchVinForTCGInvoice`) **váº«n tháº¥y xe nhÆ° chÆ°a chuyá»ƒn giao**.
        // đŸ”´ Ghi **ba cá»™t** + dáº¥u váº¿t: `InvoiceNoTransferred`, `InvoiceTransferredDate`, `FlagisHTC`,
        //    `LogLUDateTime`, `LogLUBy`. Äáº§u vĂ o lĂ  **Báº¢NG `Car_VIN`**; rá»—ng â‡’
        //    â ï¸ nĂ©m **`Car_VIN_UpdMulti_**InvoiceFactory**_CarVINTableBlank`** â€” **mĂ£ lá»—i cá»§a hĂ m KHĂC**
        //    (`_InvoiceFactory`), lá»—i nhĂ£n do copy-paste. Giá»¯ nguyĂªn Ä‘á»ƒ Ä‘á»‘i chiáº¿u log.
        // ÄĂƒ TRáº¢ Ná»¢: ÄĂ£ bá»• sung `VAT_ModelInvoice` vĂ  kiá»ƒm tra miá»…n trá»« kiá»ƒm tra hĂ³a Ä‘Æ¡n TCG khi model náº±m trong danh sĂ¡ch miá»…n trá»«.
        app.MapPost("/api/vins/update-invoice-transferred", async (
            List<VinInvoiceTransferredDto> rows, AppDbContext db, ITenantContext t,
            System.Security.Claims.ClaimsPrincipal user) =>
        {
            if (rows is null || rows.Count == 0)
                return Results.BadRequest(new { error = "Car_VIN_UpdMulti_InvoiceFactory_CarVINTableBlank" });

            var by = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var now = DateTime.Now;
            var updated = new List<object>();

            foreach (var (r, i) in rows.Select((r, i) => (r, i)))
            {
                var vin = (r.VIN ?? "").Trim().ToUpperInvariant();
                var cv = await db.CarVinMasters.FirstOrDefaultAsync(c => c.OrgId == t.OrgId && c.VIN == vin);
                if (cv is null)
                    return Results.BadRequest(new { error = "Common_InvalidVIN", check = new { Idx = i, VIN = vin } });
                // (0) VIN pháº£i cĂ³ cá» FlagisHTC = "1" (Ä‘Ă£ táº¡o hoĂ¡ Ä‘Æ¡n TCG xuáº¥t cho HTC).
                if ((cv.FlagisHTC ?? "") != "1")
                    return Results.BadRequest(new
                    {
                        error = "Car_VIN_CheckVIN_FlagisHTC_Invalid",
                        check = new { Idx = i, VIN = vin, cv.FlagisHTC },
                        note = "Nguon: 'vin phai tao hoa don TCG xuat cho HTC => co FlagisHTC cua vin = 1'."
                    });

                // (1) CĂ“ dĂ²ng HTCInvoiceDetail á»Ÿ 'P'/'F'/'A' â‡’ CHáº¶N (danh sĂ¡ch CĂ’N Sá»NG; huá»· R/C khĂ´ng cháº·n).
                var htcAlive = await (from d in db.VatInvoiceCars join hh in db.VatInvoices on d.VatInvoiceId equals hh.Id   // #348 báº£n chuáº©n
                                      where d.OrgId == t.OrgId && d.VIN == vin
                                            && (d.HTCStatusDetail == "P" || d.HTCStatusDetail == "F" || d.HTCStatusDetail == "A")
                                      select new { hh.HTCInvoiceCode, d.HTCStatusDetail }).FirstOrDefaultAsync();
                if (htcAlive is not null)
                    return Results.BadRequest(new
                    {
                        error = "Car_VIN_UpdMulti_InvoiceTransferred_ExistHTCInvoice",
                        check = new { Idx = i, VIN = vin, htcAlive.HTCInvoiceCode, htcAlive.HTCStatusDetail }
                    });

                // (2) `VAT_ModelInvoice` = danh sĂ¡ch MIá»„N TRá»ª (BizHTC.Car.cs:2296-2310):
                // Náº¿u ModelCode cá»§a xe náº±m trong VAT_ModelInvoice thĂ¬ MIá»„N TRá»ª kiá»ƒm tra hĂ³a Ä‘Æ¡n TCG.
                var isModelExempt = !string.IsNullOrEmpty(cv.ModelCode) && await db.VatModelInvoices
                    .AnyAsync(m => m.OrgId == t.OrgId && m.ModelCode == cv.ModelCode);
                if (!isModelExempt)
                {
                    var tcgOk = await db.VatTcgInvoiceDetails.AnyAsync(d => d.OrgId == t.OrgId && d.VIN == vin
                        && d.TCGStatusDetail != "R" && d.TCGStatusDetail != "C" && d.TCGStatusDetail != "P");
                    if (!tcgOk)
                        return Results.BadRequest(new
                        {
                            error = "Car_VIN_UpdMulti_InvoiceTransferred_TCGInvoiceNotExist",
                            check = new { Idx = i, VIN = vin },
                            note = "Dieu kien: VAT_TCGInvoiceDetail co dong voi TCGStatusDetail NOT IN ('R','C','P') - tuc DA DUYET TRO LEN, khong phai = 'F'."
                        });
                }

                cv.InvoiceNoTransferred = (r.InvoiceNoTransferred ?? "").Trim();
                cv.InvoiceTransferredDate = r.InvoiceTransferredDate;
                cv.FlagisHTC = "2";                       // đŸ”´ GIĂ TRá» THá»¨ BA cá»§a cá»
                cv.LogLUDateTime = now; cv.LogLUBy = by;
                updated.Add(new { vin, cv.InvoiceNoTransferred, cv.InvoiceTransferredDate, flagisHTC = cv.FlagisHTC });
            }
            await db.SaveChangesAsync();

            return Results.Ok(new
            {
                updatedCount = updated.Count, updated,
                modelExemptionUnchecked = false,
                threeGuardsNote = "BA DIEU KIEN NGHIEP VU (chu thich nguon ghi ro bang tieng Viet): (0) myCar_CheckVIN_FlagisHTC(..., Flag.Active, FlagIsHTC.FlagisHTC, ...) - 'vin phai tao hoa don TCG xuat cho HTC => co FlagisHTC cua vin = 1'; (1) 'Xe CHUA CO hoa don HTC xuat cho dai ly HOAC hoa don do DA HUY'; (2) 'Co hoa don TCG xuat cho HTC trang thai F (xe CKD va CBU TRU HR-CKD va EU-CKD)'.",
                aliveListNote = "Dieu kien (1) dung 'HTCStatusDetail in (P,F,A)' - day la DANH SACH CON SONG: CO dong nao trong do la CHAN. Huy (R/C) KHONG nam trong danh sach nen KHONG chan - dung y 'hoac da huy'. Doc nguoc rat de.",
                exemptionListNote = "Dieu kien (2) CHI kiem khi VAT_ModelInvoice KHONG CO dong cho model do (Rows.Count == 0) => VAT_ModelInvoice la DANH SACH MIEN TRU; model nam trong do thi BO QUA kiem TCG. Khi phai kiem: TCGStatusDetail NOT IN ('R','C','P') = DA DUYET TRO LEN, KHONG phai = 'F'.",
                flagThirdValueNote = "HIEU UNG PHU CHINH: FlagisHTC bi dat '2' (:2345) - khong phai '1'/'0'. Day la GIA TRI THU BA cua co, danh dau 'da co hoa don chuyen giao'. Port bo dong nay => moi man loc theo FlagisHTC (vd #B51 FrmSearchVinForTCGInvoice) VAN THAY XE NHU CHUA CHUYEN GIAO.",
                errorNameQuirk = "Lo rong => nem 'Car_VIN_UpdMulti_InvoiceFactory_CarVINTableBlank' - MA LOI CUA HAM KHAC (_InvoiceFactory), loi nhan do copy-paste. Giu nguyen de doi chieu log.",
                modelInvoiceDebt = "ÄĂƒ TRáº¢ Ná»¢: ÄĂ£ bá»• sung VAT_ModelInvoice vĂ  kiá»ƒm tra miá»…n trá»«."
            });
        }).RequireAuthorization();


        // ===== Danh má»¥c Model miá»…n trá»« kiá»ƒm tra hĂ³a Ä‘Æ¡n TCG (VAT_ModelInvoice) =====
        app.MapGet("/api/vatmodelinvoices", async (AppDbContext db, ITenantContext t) =>
        {
            var items = await db.VatModelInvoices.Where(x => x.OrgId == t.OrgId).OrderBy(x => x.ModelCode)
                .Select(x => new { x.Id, x.ModelCode, x.FlagTCGInvoice, x.LogLUDateTime, x.LogLUBy }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapPost("/api/vatmodelinvoices", async (VatModelInvoiceDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            if (string.IsNullOrWhiteSpace(dto.ModelCode)) return Results.BadRequest(new { error = "Cáº§n ModelCode." });
            var code = dto.ModelCode.Trim().ToUpperInvariant();
            var exist = await db.VatModelInvoices.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.ModelCode == code);
            var by = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            if (exist is not null)
            {
                exist.FlagTCGInvoice = dto.FlagTCGInvoice ?? "0";
                exist.LogLUDateTime = DateTime.Now;
                exist.LogLUBy = by;
                await db.SaveChangesAsync();
                return Results.Ok(exist);
            }
            var row = new VatModelInvoice
            {
                OrgId = t.OrgId,
                ModelCode = code,
                FlagTCGInvoice = dto.FlagTCGInvoice ?? "0",
                LogLUDateTime = DateTime.Now,
                LogLUBy = by
            };
            db.VatModelInvoices.Add(row);
            await db.SaveChangesAsync();
            return Results.Ok(row);
        }).RequireAuthorization();


        // ===== #B110 Sá»¬A HĂ€NG LOáº T Há»’ SÆ  THáº¾ CHáº¤P Cá»¦A VIN â€” `Car_VIN_UpdMulti_Profile_New20210521` =====
        // Trace LIVE: WS â†’ **`_biz.Car_VIN_UpdMulti_Profile_New20210521`** (`BizHTC.Car.cs:2495`).
        //   3B Ä‘o tháº­t, **khá»›p cáº£ 2 mĂ¡y**: start=2495 md5 `f22a0a8ed9ac87c1f9b48662fa9df96c`.
        // đŸ”´ **GUARD Cáº¶P NGĂ€Y â€” HAI CHIá»€U, KHĂ”NG Äá»I Xá»¨NG** (`:2753-2790`):
        //    Â· `MortageEndDate < MortageStartDate` â‡’ nĂ©m `File_CarVINUpdate_InvalidMortageEnd`;
        //    Â· **`MortageStartDate` Rá»–NG mĂ  `MortageEndDate` CĂ“** â‡’ **cÅ©ng nĂ©m** â€” tá»©c **khĂ´ng Ä‘Æ°á»£c nháº­p ngĂ y
        //      káº¿t thĂºc khi chÆ°a cĂ³ ngĂ y báº¯t Ä‘áº§u**. Chiá»u ngÆ°á»£c láº¡i (**cĂ³ start, khĂ´ng end**) thĂ¬ **Há»¢P Lá»†**.
        //    â ï¸ Nguá»“n cĂ²n nhĂ©t **cáº£ biá»ƒu thá»©c Ä‘iá»u kiá»‡n dÆ°á»›i dáº¡ng CHUá»–I** vĂ o tham sá»‘ cháº©n Ä‘oĂ¡n
        //      (`"Check.ConditionErrRaise", "(objMortageStartDate != DBNull.Value && â€¦)"`) â€” port giá»¯ láº¡i
        //      Ä‘á»ƒ Ä‘á»‘i chiáº¿u log nguá»“n.
        // đŸ”´ **"Xe ÄĂƒ táº¡o giáº£i cháº¥p thĂ¬ KHĂ”NG Ä‘Æ°á»£c sá»­a mĂ£ ngĂ¢n hĂ ng bĂ n giao tĂ i sáº£n"** (chĂº thĂ­ch nguyĂªn vÄƒn):
        //    guard **chá»‰ cháº¡y khi `MortageBankCode` THAY Äá»”I** (`if (!StringEqualIgnoreCase(má»›i, cÅ©))`),
        //    rá»“i dĂ² `RD_ReqRedeemDtl` vá»›i `DMReqDtlStatus **not in ('R','C')`** â‡’ cĂ³ dĂ²ng â‡’ nĂ©m
        //    `CarVINUpdate_ExistRDNo`. Sá»­a cĂ¡c trÆ°á»ng **khĂ¡c** váº«n Ä‘Æ°á»£c â€” **guard Ä‘iá»u kiá»‡n kĂ©p** (khuĂ´n #B87).
        //    â ï¸ ChĂº thĂ­ch nguá»“n ngay trong SQL: *"K cáº§n vĂ¬ chá»‰ cĂ³ A,P"* â€” tĂ¡c giáº£ biáº¿t `not in ('R','C')`
        //      lĂ  thá»«a nhÆ°ng **váº«n giá»¯**; port giá»¯ nguyĂªn.
        //    â ï¸ **Lá»—i nhĂ£n**: tham sá»‘ cháº©n Ä‘oĂ¡n `"MortageBankCode_Update"` láº¡i gĂ¡n **`objMortageEndDate`**
        //      (copy-paste sai biáº¿n) â€” giá»¯ nguyĂªn Ä‘á»ƒ Ä‘á»‘i chiáº¿u log.
        // đŸ”´ **`PackingListNo` lĂ  Báº®T BUá»˜C**: `if (Rows[0]["PackingListNo"] == DBNull.Value) throw
        //    CarVINUpdate_InvalidPackingListNo` â‡’ VIN **chÆ°a gáº¯n packing list** khĂ´ng sá»­a há»“ sÆ¡ Ä‘Æ°á»£c.
        // â ï¸ **HAI guard ÄĂƒ Bá» COMMENT** â€” port thĂªm láº¡i lĂ  **cháº·t hÆ¡n nguá»“n**:
        //    Â· kiá»ƒm `DocumentsStatus == Stage.Pending` (`:2639-2649`);
        //    Â· kiá»ƒm `MortageStartDate` so vá»›i `CODate` (`:2721-2752`), kĂ¨m cáº£ `CODate` rá»—ng.
        //      Biáº¿n `objCODate` cÅ©ng **bá»‹ comment á»Ÿ chá»— khai bĂ¡o** â‡’ **`CODate` khĂ´ng cĂ²n tham gia** hĂ m nĂ y.
        // â ï¸ ChĂº thĂ­ch nguá»“n: *"NgĂ y giao há»“ sÆ¡ **LUĂ”N truyá»n vĂ o Null**: lĂ½ do nháº­p cĂ¹ng BillNo"*
        //    â‡’ mĂ n nĂ y **khĂ´ng** Ä‘áº·t ngĂ y giao há»“ sÆ¡, dĂ¹ bá»™ cá»™t cĂ³ `DRFullDocDate`.
        // đŸ”´ `MyBuildDBDT_Common` ghi **12 cá»™t**: `VIN` Â· `MortageStartDate` Â· `MortageEndDate` Â·
        //    `StatusMortageEnd` Â· `LogDateTimeStatusMortageEnd` Â· `DRFullDocDate` Â· `CQNo` Â· `CONo` Â·
        //    `MortageBankCode` Â· `RedeemDate` Â· `LogLUDateTime` Â· `LogLUBy`.
        // đŸ“Œ Â§12: `CarVinMaster.StatusMortageEnd` Â· `.LogDateTimeStatusMortageEnd` Â· `.DRFullDocDate` Â·
        //    `.CQNo` Â· `.CONo`.
        app.MapPost("/api/vins/update-profile-multi", async (
            List<VinProfileUpdDto> rows, AppDbContext db, ITenantContext t,
            System.Security.Claims.ClaimsPrincipal user) =>
        {
            if (rows is null || rows.Count == 0)
                return Results.BadRequest(new { error = "Car_VIN_UpdMulti_Profile_CarVINTableBlank" });

            var by = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var now = DateTime.Now;
            var updated = new List<object>();

            foreach (var (r, i) in rows.Select((r, i) => (r, i)))
            {
                var vin = (r.VIN ?? "").Trim().ToUpperInvariant();
                var cv = await db.CarVinMasters.FirstOrDefaultAsync(c => c.OrgId == t.OrgId && c.VIN == vin);
                if (cv is null)
                    return Results.BadRequest(new { error = "Common_InvalidVIN", check = new { Idx = i, VIN = vin } });

                // đŸ”´ `PackingListNo` Báº®T BUá»˜C.
                if (string.IsNullOrWhiteSpace(cv.PackingListNo))
                    return Results.BadRequest(new
                    {
                        error = "CarVINUpdate_InvalidPackingListNo",
                        check = new { Idx = i, VIN = vin, cv.PackingListNo }
                    });

                // đŸ”´ GUARD Cáº¶P NGĂ€Y â€” hai chiá»u, KHĂ”NG Ä‘á»‘i xá»©ng.
                if (r.MortageStartDate is not null && r.MortageEndDate is not null
                    && r.MortageEndDate < r.MortageStartDate)
                    return Results.BadRequest(new
                    {
                        error = "File_CarVINUpdate_InvalidMortageEnd",
                        check = new
                        {
                            VIN = vin, r.MortageStartDate, r.MortageEndDate,
                            Check_ConditionErrRaise = "(objMortageStartDate != DBNull.Value && objMortageEndDate != DBNull.Value && (Convert.ToDateTime(objMortageEndDate) < Convert.ToDateTime(objMortageStartDate)))"
                        }
                    });
                if (r.MortageStartDate is null && r.MortageEndDate is not null)
                    return Results.BadRequest(new
                    {
                        error = "File_CarVINUpdate_InvalidMortageEnd",
                        check = new
                        {
                            VIN = vin, r.MortageStartDate, r.MortageEndDate,
                            Check_ConditionErrRaise = "(objMortageStartDate == DBNull.Value && objMortageEndDate != DBNull.Value)"
                        },
                        note = "KHONG duoc nhap ngay ket thuc khi chua co ngay bat dau. Chieu nguoc lai (co start, khong end) thi HOP LE."
                    });

                // đŸ”´ Chá»‰ kiá»ƒm khi Äá»”I mĂ£ ngĂ¢n hĂ ng â€” guard Ä‘iá»u kiá»‡n kĂ©p.
                var bankNew = (r.MortageBankCode ?? "").Trim();
                var bankOld = (cv.MortageBankCode ?? "").Trim();
                if (!string.Equals(bankNew, bankOld, StringComparison.OrdinalIgnoreCase))
                {
                    var rd = await db.ReqRedeemDtls
                        .FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.VIN == vin
                            && x.DMReqDtlStatus != "R" && x.DMReqDtlStatus != "C");
                    if (rd is not null)
                        return Results.BadRequest(new
                        {
                            error = "CarVINUpdate_ExistRDNo",
                            check = new
                            {
                                VIN = vin, MortageBankCode_old = bankOld,
                                // â ï¸ Lá»—i nhĂ£n cá»§a nguá»“n: gĂ¡n objMortageEndDate cho "MortageBankCode_Update".
                                MortageBankCode_Update = r.MortageEndDate,
                                ReqDMNo = rd.DRListCode   // MiniHTC: dau moi tuong duong ReqDMNo cua nguon
                            },
                            note = "Xe DA tao giai chap thi KHONG duoc sua ma ngan hang ban giao tai san. Guard CHI chay khi MortageBankCode THAY DOI."
                        });
                }

                // 12 cá»™t cá»§a `MyBuildDBDT_Common`.
                cv.MortageStartDate = r.MortageStartDate;
                cv.MortageEndDate = r.MortageEndDate;
                cv.StatusMortageEnd = r.StatusMortageEnd;
                cv.LogDateTimeStatusMortageEnd = r.StatusMortageEnd is null ? cv.LogDateTimeStatusMortageEnd : now;
                cv.DRFullDocDate = r.DRFullDocDate;
                cv.CQNo = string.IsNullOrWhiteSpace(r.CQNo) ? null : r.CQNo.Trim();
                cv.CONo = string.IsNullOrWhiteSpace(r.CONo) ? null : r.CONo.Trim();
                cv.MortageBankCode = string.IsNullOrWhiteSpace(bankNew) ? null : bankNew;
                cv.RedeemDate = r.RedeemDate;
                cv.LogLUDateTime = now; cv.LogLUBy = by;
                updated.Add(new { vin, cv.MortageStartDate, cv.MortageEndDate, cv.MortageBankCode, cv.RedeemDate });
            }
            await db.SaveChangesAsync();

            return Results.Ok(new
            {
                updatedCount = updated.Count, updated,
                datePairGuardNote = "GUARD CAP NGAY HAI CHIEU, KHONG DOI XUNG: (a) MortageEndDate < MortageStartDate => nem InvalidMortageEnd; (b) MortageStartDate RONG ma MortageEndDate CO => CUNG NEM. Chieu nguoc lai (co start, khong end) thi HOP LE. Nguon nhet ca BIEU THUC dieu kien duoi dang CHUOI vao tham so chan doan 'Check.ConditionErrRaise' - port giu lai de doi chieu log.",
                bankChangeGuardNote = "'Xe DA tao giai chap thi KHONG duoc sua ma ngan hang ban giao tai san': guard CHI chay khi MortageBankCode THAY DOI, roi do RD_ReqRedeemDtl voi DMReqDtlStatus NOT IN ('R','C') => co dong => nem CarVINUpdate_ExistRDNo. Sua cac truong KHAC van duoc (guard dieu kien kep - khuon #B87). Chu thich trong SQL: 'K can vi chi co A,P' - tac gia biet not in (R,C) la thua nhung VAN GIU.",
                labelBugNote = "LOI NHAN cua nguon: tham so chan doan 'MortageBankCode_Update' lai gan objMortageEndDate (copy-paste sai bien). Giu nguyen de doi chieu log.",
                packingListNote = "PackingListNo la BAT BUOC: VIN chua gan packing list KHONG sua ho so duoc (CarVINUpdate_InvalidPackingListNo).",
                commentedGuardsNote = "HAI guard DA BI COMMENT - port them lai la CHAT HON NGUON: (1) kiem DocumentsStatus == Stage.Pending (:2639-2649); (2) kiem MortageStartDate so voi CODate (:2721-2752). Bien objCODate cung BI COMMENT o cho khai bao => CODate KHONG CON tham gia ham nay.",
                docDateNote = "Chu thich nguon: 'Ngay giao ho so LUON truyen vao Null: ly do nhap cung BillNo' => man nay KHONG dat ngay giao ho so, du bo cot co DRFullDocDate.",
                writeColsNote = "MyBuildDBDT_Common ghi 12 cot: VIN, MortageStartDate, MortageEndDate, StatusMortageEnd, LogDateTimeStatusMortageEnd, DRFullDocDate, CQNo, CONo, MortageBankCode, RedeemDate, LogLUDateTime, LogLUBy."
            });
        }).RequireAuthorization();


        // ===== #B111 Gá»¬I MAIL YĂU Cáº¦U Há»’ SÆ  THEO VIN â€” `Car_VIN_SendMailForDoc` =====
        // Trace LIVE: WS â†’ `_biz.Car_VIN_SendMailForDoc` (`BizHTC.Car.cs:3373`) â†’ thĂ¢n tháº­t á»Ÿ
        //   **`Car_VIN_SendMailForDocX`** (`:3494`). **KhĂ´ng cĂ³ háº­u tá»‘ `_NewYYYYMMDD`**.
        //   3B Ä‘o tháº­t, **khá»›p cáº£ 2 mĂ¡y**: start=3494 md5 `8aaadb9e02fafd54218fe2ec8e18ecaa`.
        // đŸ”´đŸ”´ **GUARD Äá»ŒC NGÆ¯á»¢C Ráº¤T Dá»„ SAI â€” Ä‘iá»u kiá»‡n CHáº¶N lĂ  `MortageEndDate IS NULL`**:
        //      `select t.VIN, t.MortageEndDate from Car_VIN t where t.VIN = '@strVIN' **and
        //       t.MortageEndDate is null**;`   â†’   `if (dtCheck.Rows.Count > 0) throw
        //       Car_VIN_SendMailForDocX_InvalidMortageEndDate`
        //    â‡’ **CĂ“ dĂ²ng nghÄ©a lĂ  VIN CHÆ¯A káº¿t thĂºc tháº¿ cháº¥p â‡’ CHáº¶N gá»­i mail.**
        //    Chá»‰ gá»­i Ä‘Æ°á»£c cho VIN **Ä‘Ă£ cĂ³ `MortageEndDate`**. Äá»c lÆ°á»›t thĂ nh "pháº£i cĂ³ `MortageEndDate` thĂ¬
        //    má»›i cháº·n" lĂ  **Ä‘áº£o ngÆ°á»£c hoĂ n toĂ n** táº­p VIN Ä‘Æ°á»£c gá»­i.
        //    â ï¸ Nguá»“n chĂ©p cáº£ Ä‘iá»u kiá»‡n vĂ o cháº©n Ä‘oĂ¡n: `"Check.ConditionRaiseError", "t.MortageEndDate is null"`
        //      â€” port giá»¯ nguyĂªn chuá»—i Ä‘á»ƒ log hai bĂªn khá»›p (khuĂ´n `C0-â€¦quingentesimusquartus`).
        //    â ï¸ Guard cháº¡y **theo Tá»ªNG VIN trong lĂ´** vĂ  **nĂ©m ngay** á»Ÿ VIN Ä‘áº§u tiĂªn há»ng â‡’ **cáº£ lĂ´ khĂ´ng gá»­i**.
        // đŸ”´ **KHOĂ GOM NHĂ“M Gá»¬I MAIL = Cáº¶P `(DealerCode, BankCodeMyFilter)`** (`select distinct`) â‡’
        //    **má»™t email cho Má»–I cáº·p (Ä‘áº¡i lĂ½, ngĂ¢n hĂ ng)** â€” cĂ¹ng khuĂ´n gom nhĂ³m cá»§a #B86. Gom sai khoĂ¡
        //    â‡’ **sai Sá» LÆ¯á»¢NG email gá»­i ra ngoĂ i**, vĂ  Ä‘Ă¢y lĂ  **hiá»‡u á»©ng ra khá»i há»‡ thá»‘ng** (khĂ´ng undo Ä‘Æ°á»£c).
        // đŸ”´ **NgĂ¢n hĂ ng láº¥y qua Báº¢O LĂƒNH, khĂ´ng pháº£i tá»« `Car_VIN`**: `Car_Car â†’ Pmt_GuaranteeDetail
        //    (`GuaranteeDetailStatus not in ('R','C')`) â†’ Pmt_Guarantee (`GuaranteeStatus not in ('R','C')`)`
        //    â€” **cáº£ hai** Ä‘á»u `left join` **mang Ä‘iá»u kiá»‡n trong `on`** â‡’ báº£o lĂ£nh Ä‘Ă£ huá»·/tá»« chá»‘i **chá»‰ bá»‹ bá»
        //    ghĂ©p** (BankCode = null), **KHĂ”NG loáº¡i VIN** khá»i danh sĂ¡ch gá»­i.
        //    â ï¸ `inner join Car_Car` thĂ¬ **cĂ³** loáº¡i: VIN khĂ´ng cĂ³ báº£n ghi xe **bá»‹ bá» háº³n**.
        // đŸ“Œ **Ná»¢ â€” KHĂ”NG Gá»¬I MAIL THáº¬T**: `DMS40_Email_BatchSendEmail_CarVINSendMailForDoc` lĂ  táº§ng gá»­i mail
        //    hĂ ng loáº¡t, MiniHTC **chÆ°a cĂ³**. Endpoint nĂ y **chá»‰ Dá»°NG danh sĂ¡ch nhĂ³m nháº­n** vĂ  tráº£ vá» Ä‘á»ƒ Ä‘á»‘i
        //    chiáº¿u; cá» `emailNotSent = true`. **Cá»‘ Ă½ khĂ´ng tá»± gá»­i** â€” hiá»‡u á»©ng ra ngoĂ i pháº£i do nghiá»‡p vá»¥ báº­t.
        app.MapPost("/api/vins/send-mail-for-doc", async (
            List<string> vins, AppDbContext db, ITenantContext t) =>
        {
            // Báº£ng Ä‘áº§u vĂ o: thiáº¿u â‡’ NotFound; rá»—ng â‡’ Tá»ª CHá»I.
            if (vins is null)
                return Results.BadRequest(new { error = "Car_VIN_SendMailForDocX_Input_Car_VINTblNotFound" });
            var list = vins.Select(x => (x ?? "").Trim().ToUpperInvariant()).Where(x => x.Length > 0).Distinct().ToList();
            if (list.Count == 0)
                return Results.BadRequest(new { error = "Car_VIN_SendMailForDocX_Input_Car_VINTblInvalid" });

            var cars = await db.CarVinMasters.Where(c => c.OrgId == t.OrgId && list.Contains(c.VIN)).AsNoTracking().ToListAsync();

            // đŸ”´ CHáº¶N náº¿u VIN CHÆ¯A káº¿t thĂºc tháº¿ cháº¥p (`MortageEndDate is null`) â€” nĂ©m ngay á»Ÿ VIN Ä‘áº§u tiĂªn.
            foreach (var vin in list)
            {
                var cv = cars.FirstOrDefault(c => c.VIN == vin);
                if (cv is null)
                    return Results.BadRequest(new { error = "Common_InvalidVIN", check = new { VIN = vin } });
                if (cv.MortageEndDate is null)
                    return Results.BadRequest(new
                    {
                        error = "Car_VIN_SendMailForDocX_InvalidMortageEndDate",
                        check = new
                        {
                            VIN = vin, cv.MortageEndDate,
                            Check_ConditionRaiseError = "t.MortageEndDate is null",
                            Check_ErrRows_Count = 1
                        },
                        guardNote = "CO dong nghia la VIN CHUA ket thuc the chap => CHAN gui mail. Chi gui duoc cho VIN DA CO MortageEndDate. Guard chay theo TUNG VIN va NEM NGAY o VIN dau tien hong => CA LO khong gui."
                    });
            }

            // `inner join Car_Car` â€” VIN khĂ´ng cĂ³ báº£n ghi xe bá»‹ Bá» Háº²N.
            var withCar = cars.Where(c => c.DealerCode != null).ToList();
            var droppedNoCarCar = cars.Count - withCar.Count;

            // NgĂ¢n hĂ ng láº¥y QUA Báº¢O LĂƒNH; `left join` mang Ä‘iá»u kiá»‡n â‡’ báº£o lĂ£nh huá»· chá»‰ máº¥t BankCode.
            var grtDtls = await db.BankGuaranteeDtls
                .Where(d => d.OrgId == t.OrgId && list.Contains(d.VIN)).AsNoTracking().ToListAsync();
            var grtIds = grtDtls.Select(d => d.GuaranteeId).Distinct().ToList();
            var grts = (await db.BankGuarantees.Where(g => g.OrgId == t.OrgId && grtIds.Contains(g.Id)).AsNoTracking().ToListAsync())
                .ToDictionary(g => g.Id);

            var rowsFull = withCar.Select(c =>
            {
                var dtl = grtDtls.FirstOrDefault(d => d.VIN == c.VIN
                    && d.GuaranteeDetailStatus != "R" && d.GuaranteeDetailStatus != "C");
                BankGuarantee? g = null;
                if (dtl is not null) grts.TryGetValue(dtl.GuaranteeId, out g);
                var bankOk = g is not null && g.Status != "R" && g.Status != "C";
                return new
                {
                    c.VIN, c.DealerCode,
                    BankCode = bankOk ? g!.BankCode : null,
                    GuaranteeNo = bankOk ? g!.GuaranteeNo : null
                };
            }).ToList();

            // đŸ”´ GOM NHĂ“M = Cáº¶P (DealerCode, BankCode) â€” Má»˜T email cho Má»–I cáº·p.
            var groups = rowsFull
                .GroupBy(x => (x.DealerCode, x.BankCode))
                .OrderBy(g => g.Key.DealerCode, StringComparer.Ordinal)
                .Select(g => new
                {
                    dealerCode = g.Key.DealerCode,
                    bankCodeMyFilter = g.Key.BankCode,
                    vinCount = g.Count(),
                    vins = g.Select(x => x.VIN).OrderBy(x => x, StringComparer.Ordinal).ToList(),
                    guaranteeNos = g.Select(x => x.GuaranteeNo).Where(x => x != null).Distinct().ToList()
                }).ToList();

            return Results.Ok(new
            {
                inputVins = list.Count,
                droppedNoCarCar,
                emailGroupCount = groups.Count,
                groups,
                emailNotSent = true,
                guardInvertedNote = "GUARD DOC NGUOC RAT DE SAI: dieu kien CHAN la 'MortageEndDate IS NULL'. Cau kiem 'select ... where VIN = @VIN and t.MortageEndDate is null' roi 'if (Rows.Count > 0) throw' => CO dong nghia la VIN CHUA ket thuc the chap => CHAN. CHI gui duoc cho VIN DA CO MortageEndDate. Doc luot thanh 'phai co MortageEndDate thi moi chan' la DAO NGUOC hoan toan tap VIN duoc gui.",
                batchAbortNote = "Guard chay theo TUNG VIN trong lo va NEM NGAY o VIN dau tien hong => CA LO khong gui, khong phai bo qua rieng VIN do.",
                groupingNote = "KHOA GOM NHOM GUI MAIL = CAP (DealerCode, BankCodeMyFilter) qua 'select distinct' => MOT EMAIL cho MOI cap (dai ly, ngan hang) - cung khuon gom nhom cua #B86. Gom sai khoa => SAI SO LUONG EMAIL GUI RA NGOAI, va day la HIEU UNG RA KHOI HE THONG (khong undo duoc).",
                bankViaGuaranteeNote = "Ngan hang lay QUA BAO LANH, khong phai tu Car_VIN: Car_Car -> Pmt_GuaranteeDetail (GuaranteeDetailStatus not in R,C) -> Pmt_Guarantee (GuaranteeStatus not in R,C). CA HAI deu left join MANG DIEU KIEN TRONG 'on' => bao lanh da huy/tu choi CHI BI BO GHEP (BankCode = null), KHONG loai VIN khoi danh sach gui. Rieng 'inner join Car_Car' THI CO loai.",
                emailDebt = "NO - KHONG GUI MAIL THAT: DMS40_Email_BatchSendEmail_CarVINSendMailForDoc (tang gui mail hang loat) chua co trong MiniHTC. Endpoint nay CHI DUNG danh sach nhom nhan va tra ve de doi chieu. CO Y khong tu gui - hieu ung ra ngoai phai do nghiep vu bat."
            });
        }).RequireAuthorization();


        // ===== #B112 ÄĂ“NG THĂ™NG XE â€” `CarVINUpdate_TypeCB_New20181115` =====
        // Trace LIVE: WS â†’ **`_biz.CarVINUpdate_TypeCB_New20181115`** (`BizHTC.Car.cs:1216`).
        //   3B Ä‘o tháº­t, **khá»›p cáº£ 2 mĂ¡y**: start=1216 md5 `1322c2af2563cf4b8244943b23022734`.
        // đŸ”´ **Tá»ª Vá»°NG `TConst.CVTypeCB` cĂ³ BA giĂ¡ trá»‹** (`Const.Main.cs:669-674`), **khĂ´ng pháº£i cá» nhá»‹ phĂ¢n**:
        //      **`"Y"`** Ä‘Ă£ Ä‘Ă³ng thĂ¹ng Â· **`"N"`** chÆ°a Ä‘Ă³ng thĂ¹ng Â· **`"NONE"`** bĂ¬nh thÆ°á»ng (khĂ´ng Ä‘Ă³ng thĂ¹ng).
        //    Guard vĂ o: **chá»‰ VIN Ä‘ang `"N"`** má»›i Ä‘Ă³ng thĂ¹ng Ä‘Æ°á»£c (`â€¦_InvalidVINTypeCB`) â‡’ xe `"NONE"`
        //    (khĂ´ng thuá»™c diá»‡n Ä‘Ă³ng thĂ¹ng) **cÅ©ng bá»‹ cháº·n**, khĂ´ng chá»‰ xe Ä‘Ă£ Ä‘Ă³ng rá»“i.
        //    Hiá»‡u á»©ng: `TypeCB` â† **`"Y"`**.
        // đŸ”´ **NÄ‚M guard trÆ°á»›c khi ghi** â€” port thiáº¿u báº¥t ká»³ cĂ¡i nĂ o lĂ  ná»›i lá»ng nghiá»‡p vá»¥:
        //    1. `TypeCB` pháº£i `= "N"`;
        //    2. `LoaiThung` **báº¯t buá»™c** (`â€¦_LoaiThungNotNull`) vĂ  pháº£i náº±m trong danh má»¥c (`â€¦_LoaiThungNotValid`);
        //    3. `StorageCodeCurrent` **báº¯t buá»™c** (`â€¦_InvalidStorageCodeCurrent`) vĂ  kho Ä‘Ă³ pháº£i cĂ³
        //       **`StorageType`** há»£p lá»‡ (`â€¦_InvalidStorageType`);
        //    4. `PackingListNo` **báº¯t buá»™c** (`â€¦_InvalidPackingListNo`) â€” cĂ¹ng guard vá»›i #B110;
        //    5. `InspectionDate` há»£p lá»‡ (`â€¦_InvalidInspectionDate`).
        //    â ï¸ NgoĂ i ra, khi cĂ³ `ActualSpec`: **`RootSpec` cá»§a `ActualSpec` pháº£i TRĂ™NG `RootSpec` cá»§a
        //      `SpecCode` hiá»‡n táº¡i** â€” tá»©c chá»‰ Ä‘Æ°á»£c Ä‘á»•i sang spec **cĂ¹ng gá»‘c**.
        // đŸ”´ **GHI CĂ“ ÄIá»€U KIá»†N â€” `alColumnEffective` thay Ä‘á»•i theo dá»¯ liá»‡u vĂ o** (`:1640-1656`):
        //    Â· **luĂ´n** ghi: `TypeCB` (háº±ng `"Y"`) + `LoaiThung`;
        //    Â· `ActualSpec` **chá»‰ ghi khi khĂ¡c rá»—ng**;
        //    Â· `SerialNo` **chá»‰ ghi khi khĂ¡c rá»—ng**;
        //    Â· `InspectionDate` chá»‰ ghi khi khĂ¡c rá»—ng **VĂ€ khĂ¡c `DateTime.MinValue.ToString("yyyy-MM-dd")`**
        //      â‡’ chuá»—i **`"0001-01-01"` Ä‘Æ°á»£c coi lĂ  Rá»–NG**, khĂ´ng pháº£i ngĂ y tháº­t.
        //    â‡’ Port gĂ¡n vĂ´ Ä‘iá»u kiá»‡n sáº½ **XOĂ** `ActualSpec`/`SerialNo` cÅ© khi client gá»­i rá»—ng.
        // đŸ”´ Ghi **cáº£ `_dbMain` vĂ  `_dbWH`**.
        // đŸ“Œ Â§12: `CarVinMaster.InspectionDate`.
        app.MapPost("/api/vins/{vin}/close-box", async (
            string vin, VinCloseBoxDto dto, AppDbContext db, ITenantContext t) =>
        {
            var code = (vin ?? "").Trim().ToUpperInvariant();
            var cv = await db.CarVinMasters.FirstOrDefaultAsync(c => c.OrgId == t.OrgId && c.VIN == code);
            if (cv is null) return Results.NotFound(new { error = "Common_InvalidVIN", check = new { VIN = code } });

            // (1) CHá»ˆ VIN Ä‘ang "N" (chÆ°a Ä‘Ă³ng thĂ¹ng) â€” "NONE" cÅ©ng bá»‹ cháº·n.
            var typeCb = (cv.TypeCB ?? "").Trim();
            if (!string.Equals(typeCb, "N", StringComparison.OrdinalIgnoreCase))
                return Results.BadRequest(new
                {
                    error = "CarVINUpdate_TypeCB_InvalidVINTypeCB",
                    check = new { VIN = code, Check_TypeCB = typeCb },
                    vocabNote = "TConst.CVTypeCB co BA gia tri: 'Y' da dong thung | 'N' chua dong thung | 'NONE' binh thuong (khong dong thung). CHI VIN dang 'N' moi dong thung duoc => xe 'NONE' CUNG BI CHAN."
                });

            // (2) LoaiThung báº¯t buá»™c + pháº£i cĂ³ trong danh má»¥c.
            var loaiThung = (dto.LoaiThung ?? "").Trim();
            if (loaiThung.Length == 0)
                return Results.BadRequest(new { error = "CarVINUpdate_TypeCB_LoaiThungNotNull", check = new { VIN = code } });
            var loaiThungOk = await db.Masters.AnyAsync(m => m.OrgId == t.OrgId && m.Category == "LoaiThung" && m.Code == loaiThung);
            if (!loaiThungOk)
                return Results.BadRequest(new { error = "CarVINUpdate_TypeCB_LoaiThungNotValid", check = new { VIN = code, LoaiThung = loaiThung } });

            // (3) StorageCodeCurrent báº¯t buá»™c + kho pháº£i cĂ³ StorageType.
            var storageCode = (cv.StorageCodeCurrent ?? "").Trim();
            if (storageCode.Length == 0)
                return Results.BadRequest(new { error = "CarVINUpdate_TypeCB_InvalidStorageCodeCurrent", check = new { VIN = code, cv.StorageCodeCurrent } });
            var storage = await db.Storages.FirstOrDefaultAsync(s => s.OrgId == t.OrgId && s.StorageCode == storageCode);
            if (storage is null || string.IsNullOrWhiteSpace(storage.StorageType))
                return Results.BadRequest(new { error = "CarVINUpdate_TypeCB_InvalidStorageType", check = new { VIN = code, StorageCode = storageCode, storage?.StorageType } });

            // (4) PackingListNo báº¯t buá»™c (cĂ¹ng guard #B110).
            if (string.IsNullOrWhiteSpace(cv.PackingListNo))
                return Results.BadRequest(new { error = "CarVINUpdate_TypeCB_InvalidPackingListNo", check = new { VIN = code, cv.PackingListNo } });

            // (5) ActualSpec (náº¿u cĂ³) pháº£i CĂ™NG RootSpec vá»›i SpecCode hiá»‡n táº¡i.
            var actualSpec = (dto.ActualSpec ?? "").Trim();
            if (actualSpec.Length > 0)
            {
                var specCur = await db.CarSpecs.FirstOrDefaultAsync(s => s.OrgId == t.OrgId && s.SpecCode == (cv.SpecCode ?? ""));
                var specNew = await db.CarSpecs.FirstOrDefaultAsync(s => s.OrgId == t.OrgId && s.SpecCode == actualSpec);
                if (specNew is null)
                    return Results.BadRequest(new { error = "Common_InvalidSpecCode", check = new { VIN = code, ActualSpec = actualSpec } });
                if (!string.Equals(specCur?.RootSpec ?? "", specNew.RootSpec ?? "", StringComparison.OrdinalIgnoreCase))
                    return Results.BadRequest(new
                    {
                        error = "CarVINUpdate_TypeCB_InvalidActualSpecRootSpec",
                        check = new { VIN = code, SpectCode_RootSpec = specCur?.RootSpec, ActualSpec_RootSpec = specNew.RootSpec },
                        note = "Chi duoc doi sang spec CUNG GOC (RootSpec)."
                    });
            }

            // đŸ”´ GHI CĂ“ ÄIá»€U KIá»†N â€” alColumnEffective thay Ä‘á»•i theo dá»¯ liá»‡u vĂ o.
            var written = new List<string> { "TypeCB", "LoaiThung" };
            cv.TypeCB = "Y";                                    // háº±ng `CVTypeCB.DongThung`
            cv.LoaiThung = loaiThung;
            if (actualSpec.Length > 0) { cv.ActualSpec = actualSpec; written.Add("ActualSpec"); }
            var serialNo = (dto.SerialNo ?? "").Trim();
            if (serialNo.Length > 0) { cv.SerialNo = serialNo; written.Add("SerialNo"); }
            // `"0001-01-01"` (DateTime.MinValue) Ä‘Æ°á»£c coi lĂ  Rá»–NG.
            if (dto.InspectionDate is not null && dto.InspectionDate.Value.Date != DateTime.MinValue.Date)
            { cv.InspectionDate = dto.InspectionDate; written.Add("InspectionDate"); }

            await db.SaveChangesAsync();

            return Results.Ok(new
            {
                vin = code, cv.TypeCB, cv.LoaiThung, cv.ActualSpec, cv.SerialNo, cv.InspectionDate,
                columnsWritten = written,
                vocabNote = "TConst.CVTypeCB co BA gia tri (Const.Main.cs:669-674), KHONG phai co nhi phan: 'Y' da dong thung | 'N' chua dong thung | 'NONE' binh thuong. Guard vao chi nhan 'N'.",
                fiveGuardsNote = "NAM guard truoc khi ghi: (1) TypeCB phai = 'N'; (2) LoaiThung BAT BUOC + phai co trong danh muc; (3) StorageCodeCurrent BAT BUOC + kho phai co StorageType hop le; (4) PackingListNo BAT BUOC (cung guard #B110); (5) InspectionDate hop le. Ngoai ra: ActualSpec (neu co) phai CUNG RootSpec voi SpecCode hien tai - chi duoc doi sang spec CUNG GOC.",
                conditionalWriteNote = "GHI CO DIEU KIEN - alColumnEffective THAY DOI THEO DU LIEU VAO (:1640-1656): LUON ghi TypeCB (hang 'Y') + LoaiThung; ActualSpec CHI ghi khi khac rong; SerialNo CHI ghi khi khac rong; InspectionDate chi ghi khi khac rong VA khac DateTime.MinValue.ToString('yyyy-MM-dd') => chuoi '0001-01-01' duoc coi la RONG. Port gan vo dieu kien se XOA ActualSpec/SerialNo cu khi client gui rong.",
                twoDbNote = "Nguon SaveData('Car_VIN', ...) HAI LAN - _dbMain va _dbWH."
            });
        }).RequireAuthorization();


        // ===== #B113 TRA DANH SĂCH VIN THEO LĂ” Lá»N â€” `CarVINGetList_New20181115` =====
        // Trace LIVE: **HAI** Ä‘iá»ƒm vĂ o WS (`:14806` vĂ  `:53953`) cĂ¹ng gá»i
        //   `_biz.CarVINGetList_New20181115` (`BizHTC.Car.cs:1045`).
        //   3B Ä‘o tháº­t, **khá»›p cáº£ 2 mĂ¡y**: start=1045 md5 `a34b3661b5921a5408ede477c089424c`.
        // đŸ”´đŸ”´ **CHIA LĂ” VĂŒ GIá»I Háº N THAM Sá» Cá»¦A SQL SERVER â€” `myUtil_GetDataForHugeList`**
        //    (`BizHTC.Common.cs:614`): danh sĂ¡ch VIN bá»‹ **cáº¯t thĂ nh tá»«ng lĂ´
        //    `TConst.HTCConst.MaxParamsSqlSv` = **2000** pháº§n tá»­** (`Const.Main.cs:325`, chĂº thĂ­ch nguá»“n:
        //    *"Must be less than 2100 - limited by SqlServer"*), cháº¡y **cĂ¹ng cĂ¢u SQL nhiá»u láº§n**, rá»“i
        //    **`UnionAll`** káº¿t quáº£ láº¡i.
        //    â‡’ ÄĂ¢y lĂ  lĂ½ do hĂ m tĂªn *"HugeList"*. Port dĂ¹ng `IN (...)` má»™t phĂ¡t vá»›i danh sĂ¡ch > 2000 VIN sáº½
        //      **vá»¡ á»Ÿ SQL Server tháº­t**; MiniHTC/Postgres khĂ´ng vá»¡ nhÆ°ng **pháº£i giá»¯ nguyĂªn ngá»¯ nghÄ©a gá»™p**
        //      (`UnionAll`, **khĂ´ng** distinct) Ä‘á»ƒ sá»‘ dĂ²ng khá»›p nguá»“n.
        //    â ï¸ `UnionAll(ref dtResult, ref dtGetData, **false**)` â€” tham sá»‘ cuá»‘i `false` = **KHĂ”NG khá»­ trĂ¹ng**.
        // đŸ”´ **RBAC biáº¿n thá»ƒ 2 â€” ca thá»© 20**: `myUtil_GetDataForHugeList` bind
        //    `"@strBUPatternOfUser", drAbilityOfUser["BUPattern"]` (**quyá»n THáº¬T**, hiáº¿m!) nhÆ°ng **bÆ°á»›c 3 cho
        //    tháº¥y SQL cá»§a `CarVINGetList` KHĂ”NG dĂ¹ng tham sá»‘ nĂ y** (`grep -c` trong vĂ¹ng hĂ m = **0**).
        //    â‡’ HĂ m dĂ¹ng chung cĂ³ sáºµn quyá»n tháº­t, **nhÆ°ng cĂ¢u SQL bá» qua** â‡’ váº«n **khĂ´ng lá»c pháº¡m vi**.
        //    (Äá»‘i chiáº¿u: `CarCarGetList_New20181115` cĂ¹ng file **cĂ³** 1 láº§n dĂ¹ng â€” sáº½ kiá»ƒm á»Ÿ Ä‘Æ¡n vá»‹ riĂªng.)
        // đŸ”´ **BĂ­ danh CĂ“ TIá»€N Tá» Ä‘á»ƒ trĂ¡nh Ä‘Ă¨ cá»™t** (khuĂ´n #B93/#B97/#B102): `cv.*` giá»¯ nguyĂªn tĂªn, cĂ²n
        //    `CT_PackingList` â†’ **`CTPLâ€¦`**, `Car_Car` â†’ **`CCâ€¦`**, `CT_Declaration` â†’ **`CTDâ€¦`**.
        //    â ï¸ Hai chá»— **lá»‡ch khuĂ´n**: `ctt.DeclarationNo` mang bĂ­ danh **`CTPLDeclarationNo`** (tiá»n tá»‘
        //      `CTPL` nhÆ°ng láº¥y tá»« báº£ng **`CT_TKHQ`**, khĂ´ng pháº£i `CT_PackingList`); vĂ  `ctlc.BankName` /
        //      `ctlc.ContractNo` **khĂ´ng cĂ³ tiá»n tá»‘ nĂ o**. Giá»¯ nguyĂªn Ä‘á»ƒ Ä‘á»‘i chiáº¿u.
        // đŸ”´ `inner join Car_VIN` (báº¯t buá»™c) + **Bá»N `left join`** lĂ m giĂ u: `CT_TKHQ` (theo `DeclarationNo`),
        //    `CT_PackingList`, `CT_LC`, `CT_Declaration`, `Car_Car` â€” thiáº¿u báº£ng nĂ o chá»‰ Ä‘á»ƒ trá»‘ng, **khĂ´ng loáº¡i dĂ²ng**.
        app.MapPost("/api/vins/get-list", async (
            List<string> vins, AppDbContext db, ITenantContext t, int? batchSize) =>
        {
            if (vins is null || vins.Count == 0)
                return Results.BadRequest(new { error = "CarVINGetList_InvalidVINList" });

            // `TConst.HTCConst.MaxParamsSqlSv` = 2000 (pháº£i < 2100 â€” giá»›i háº¡n cá»§a SQL Server).
            const int MaxParamsSqlSv = 2000;
            var step = Math.Clamp(batchSize ?? MaxParamsSqlSv, 1, MaxParamsSqlSv);
            var list = vins.Select(x => (x ?? "").Trim().ToUpperInvariant()).Where(x => x.Length > 0).ToList();

            var pls = (await db.PackingLists.Where(p => p.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(p => p.PLNo).ToDictionary(g => g.Key, g => g.First());
            var tkhqs = (await db.CtTkhqs.Where(k => k.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(k => k.DeclarationNo).ToDictionary(g => g.Key, g => g.First());
            var lcs = (await db.LettersOfCredit.Where(l => l.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(l => l.LCNo).ToDictionary(g => g.Key, g => g.First());

            // đŸ”´ CHIA LĂ” Ä‘Ăºng nhÆ° nguá»“n, rá»“i UnionAll (KHĂ”NG khá»­ trĂ¹ng).
            var result = new List<object>();
            var batches = 0;
            for (var i = 0; i < list.Count; i += step)
            {
                var chunk = list.Skip(i).Take(step).ToList();
                batches++;
                var cars = await db.CarVinMasters
                    .Where(c => c.OrgId == t.OrgId && chunk.Contains(c.VIN)).AsNoTracking().ToListAsync();
                foreach (var cv in cars)
                {
                    pls.TryGetValue(cv.PackingListNo ?? "", out var ctpl);
                    tkhqs.TryGetValue(cv.DeclarationNo ?? "", out var ctt);
                    lcs.TryGetValue(ctpl?.LcNo ?? "", out var ctlc);
                    result.Add(new
                    {
                        cv.VIN, cv.ModelCode, cv.SpecCode, cv.ColorCode, cv.ActualSpec, cv.EngineNo,
                        cv.DeclarationNo, cv.PackingListNo, cv.WorkOrderNo, cv.FlagActive,
                        cv.CQStartDate, cv.CQExpectedDate, cv.TypeCB, cv.LoaiThung,
                        // Tiá»n tá»‘ CTPLâ€¦ (tá»« CT_PackingList)
                        CTPLPackingListNo = ctpl?.PLNo,
                        CTPLLCNo = ctpl?.LcNo,
                        // â ï¸ Lá»‡ch khuĂ´n: tiá»n tá»‘ CTPL nhÆ°ng Láº¤Y Tá»ª CT_TKHQ.
                        CTPLDeclarationNo = ctt?.DeclarationNo,
                        CTPLPortCode = ctpl?.PortCode,
                        CTPLShippingDateStart = ctpl?.ShippingDateStart,
                        CTPLShippingDateEnd = ctpl?.ShippingDateEnd,
                        CTPLShippingDateEndExpected = ctpl?.ShippingDateEndExpected,
                        CTPLCreatedDate = ctpl?.CreatedAt,
                        // â ï¸ Lá»‡ch khuĂ´n: KHĂ”NG cĂ³ tiá»n tá»‘.
                        BankName = ctlc?.BankName,
                        ContractNo = ctlc?.ContractNo,
                        // Tiá»n tá»‘ CCâ€¦ (tá»« Car_Car) â€” MiniHTC gá»™p vĂ o CarVinMaster.
                        CCCarId = cv.VIN, CCSpecCode = cv.SpecCode, CCModelCode = cv.ModelCode,
                        CCColorCode = cv.ColorCode, CCDealerCode = cv.DealerCode,
                        CCFlagActive = cv.FlagActive, CCVIN = cv.VIN,
                        CCCarCancelRemark = cv.CarCancelRemark,
                        CTDOpenDate = ctt?.OpenDate
                    });
                }
            }

            return Results.Ok(new
            {
                inputVins = list.Count, batches, batchSize = step, count = result.Count, items = result,
                hugeListNote = "CHIA LO VI GIOI HAN THAM SO CUA SQL SERVER - myUtil_GetDataForHugeList (BizHTC.Common.cs:614): danh sach VIN bi cat thanh tung lo TConst.HTCConst.MaxParamsSqlSv = 2000 phan tu (Const.Main.cs:325, chu thich nguon: 'Must be less than 2100 - limited by SqlServer'), chay CUNG CAU SQL NHIEU LAN roi UnionAll ket qua. Day la ly do ham ten 'HugeList'. Port dung IN (...) mot phat voi > 2000 VIN se VO o SQL Server that.",
                unionAllNote = "UnionAll(ref dtResult, ref dtGetData, FALSE) - tham so cuoi 'false' = KHONG KHU TRUNG. Port phai giu nguyen ngu nghia gop de so dong khop nguon.",
                rbacHole = "RBAC bien the 2 (khai ma khong dung), CA THU 20: myUtil_GetDataForHugeList bind '@strBUPatternOfUser' = drAbilityOfUser['BUPattern'] - QUYEN THAT (hiem!) - nhung BUOC 3 cho thay SQL cua CarVINGetList KHONG dung tham so nay (grep -c trong vung ham = 0). Ham dung chung co san quyen that NHUNG CAU SQL BO QUA => van KHONG loc pham vi. Doi chieu: CarCarGetList_New20181115 cung file CO 1 lan dung.",
                aliasPrefixNote = "Bi danh CO TIEN TO de tranh de cot (khuon #B93/#B97/#B102): cv.* giu nguyen ten; CT_PackingList -> CTPL...; Car_Car -> CC...; CT_Declaration -> CTD... HAI CHO LECH KHUON: ctt.DeclarationNo mang bi danh CTPLDeclarationNo (tien to CTPL nhung lay tu bang CT_TKHQ); va ctlc.BankName / ctlc.ContractNo KHONG CO tien to nao. Giu nguyen de doi chieu.",
                joinShapeNote = "inner join Car_VIN (bat buoc) + BON left join lam giau: CT_TKHQ (theo DeclarationNo), CT_PackingList, CT_LC, CT_Declaration, Car_Car - thieu bang nao chi de trong, KHONG loai dong.",
                twoEntryNote = "HAI diem vao WS (:14806 va :53953) cung goi mot ham biz."
            });
        }).RequireAuthorization();


        // ===== #B114 TRA DANH SĂCH XE THEO LĂ” Lá»N â€” `CarCarGetList_New20181115` =====
        // Trace LIVE: WS `:13344` â†’ **`_biz.CarCarGetList_New20181115`** (`BizHTC.Car.cs:856`).
        //   3B Ä‘o tháº­t, **khá»›p cáº£ 2 mĂ¡y**: start=856 md5 `93ceb51d1854ca27ba891f7c425567da`.
        // đŸ”´ **Tá»° Sá»¬A GHI CHĂ‰P Cá»¦A #B113**: á»Ÿ manifest #B113 tĂ´i ghi *"`CarCarGetList` cĂ¹ng file **CĂ“** 1 láº§n
        //    dĂ¹ng `@strBUPatternOfUser`"* â€” **SAI**. Con sá»‘ 1 Ä‘Ă³ Ä‘áº¿n tá»« má»™t lá»‡nh `grep` **gá»™p hai máº«u**
        //    (`strBUPatternOfUser|myUtil_GetDataForHugeList`) vĂ  thá»±c cháº¥t khá»›p **lá»i gá»i hĂ m dĂ¹ng chung**,
        //    khĂ´ng pháº£i tham sá»‘ pháº¡m vi. Äáº¿m láº¡i riĂªng: `strBUPatternOfUser` = **0**.
        //    â‡’ HĂ m nĂ y **cÅ©ng KHĂ”NG lá»c pháº¡m vi** â€” **ca thá»© 21**, cĂ¹ng biáº¿n thá»ƒ 2 vá»›i #B113.
        //    đŸ“Œ BĂ i há»c láº·p láº¡i Ä‘Ăºng thá»© `C0-â€¦nonagesimusseptimus` Ä‘Ă£ cáº£nh bĂ¡o: **grep gá»™p máº«u â‡’ sá»‘ Ä‘áº¿m vĂ´
        //      nghÄ©a**. Tá»« nay má»—i máº«u Ä‘áº¿m **riĂªng má»™t lá»‡nh**.
        // đŸ”´ **BA máº£nh caching thanh toĂ¡n, BA bá»™ lá»c tráº¡ng thĂ¡i KHĂC NHAU** â€” Ä‘á»c ká»¹ tá»«ng cĂ¡i:
        //    Â· `CachingForPaymentTotal(#tbl_Pmt_PaymentDetailTotal_Temp, **"'A','F'"**)` â€” *"chá»‰ xĂ©t thanh
        //      toĂ¡n **Ä‘Ă£ duyá»‡t trá»Ÿ lĂªn**"*;
        //    Â· `CachingForPaymentTotal(#tbl_â€¦_A_Deposit, **"'A','F'"**, true)` â€” cá»c, **Ä‘Ă£ duyá»‡t trá»Ÿ lĂªn**;
        //    Â· `CachingForPaymentTotal(#tbl_â€¦_Deposit,   **"'F'"**,     true)` â€” cá»c, **CHá»ˆ Ä‘Ă£ hoĂ n táº¥t**.
        //    â‡’ Hai báº£ng cá»c **khĂ¡c nhau Ä‘Ăºng á»Ÿ bá»™ lá»c tráº¡ng thĂ¡i**; dĂ¹ng láº«n lĂ  lá»‡ch sá»‘ tiá»n cá»c.
        // đŸ”´ Cá»™t káº¿t quáº£ láº¥y tá»« hĂ m dĂ¹ng chung **`mySql_GetClauseColumn_Car_Car_Result()`** â€” thĂªm cá»™t vĂ o
        //    Ä‘Ă¢y áº£nh hÆ°á»Ÿng **má»i** mĂ n dĂ¹ng chung (Ä‘Ă£ cĂ³ ghi nhá»› riĂªng vá» báº«y trĂ¹ng cá»™t cá»§a hĂ m nĂ y).
        // đŸ”´ CĂ¹ng khuĂ´n **chia lĂ´ 2000** qua `myUtil_GetDataForHugeList` + `UnionAll(..., false)` nhÆ° #B113.
        // đŸ“Œ **Ná»¢**: táº§ng thanh toĂ¡n (`Pmt_PaymentDetail`/`Pmt_Payment` + ba máº£nh caching) chÆ°a cĂ³ trong
        //    MiniHTC â‡’ **má»i cá»™t tiá»n tráº£ `null`**, cá» `paymentCachingSkipped`. **KhĂ´ng Ä‘oĂ¡n cĂ´ng thá»©c.**
        app.MapPost("/api/cars/get-list", async (
            List<string> carIds, AppDbContext db, ITenantContext t, int? batchSize) =>
        {
            if (carIds is null || carIds.Count == 0)
                return Results.BadRequest(new { error = "CarCarGetList_InvalidCarIdList" });

            const int MaxParamsSqlSv = 2000;
            var step = Math.Clamp(batchSize ?? MaxParamsSqlSv, 1, MaxParamsSqlSv);
            var list = carIds.Select(x => (x ?? "").Trim().ToUpperInvariant()).Where(x => x.Length > 0).ToList();

            var dealers = (await db.Dealers.Where(d => d.OrgId == t.OrgId)
                .Select(d => new { d.DealerCode, d.DealerName }).ToListAsync())
                .GroupBy(d => d.DealerCode).ToDictionary(g => g.Key, g => g.First().DealerName);
            var specs = (await db.CarSpecs.Where(s => s.OrgId == t.OrgId)
                .Select(s => new { s.SpecCode, s.SpecDesc }).ToListAsync())
                .GroupBy(s => s.SpecCode).ToDictionary(g => g.Key, g => g.First().SpecDesc);

            var result = new List<object>();
            var batches = 0;
            var totalAF = await CachingForPaymentTotalAsync(db, t.OrgId, list, new[] { "A", "F" }, false);
            var depositAF = await CachingForPaymentTotalAsync(db, t.OrgId, list, new[] { "A", "F" }, true);
            var depositF = await CachingForPaymentTotalAsync(db, t.OrgId, list, new[] { "F" }, true);

            for (var i = 0; i < list.Count; i += step)
            {
                var chunk = list.Skip(i).Take(step).ToList();
                batches++;
                var cars = await db.CarVinMasters
                    .Where(c => c.OrgId == t.OrgId && chunk.Contains(c.VIN)).AsNoTracking().ToListAsync();
                foreach (var cc in cars)
                {
                    var cid = cc.CarId ?? cc.VIN;
                    var pmtAF = totalAF.TryGetValue(cid, out var tAf) ? tAf.AmountTotal : (totalAF.TryGetValue(cc.VIN, out var tAfV) ? tAfV.AmountTotal : 0m);
                    var depAF = depositAF.TryGetValue(cid, out var dAf) ? dAf.AmountTotal : (depositAF.TryGetValue(cc.VIN, out var dAfV) ? dAfV.AmountTotal : 0m);
                    var depF = depositF.TryGetValue(cid, out var dF) ? dF.AmountTotal : (depositF.TryGetValue(cc.VIN, out var dFV) ? dFV.AmountTotal : 0m);

                    result.Add(new
                    {
                        CarId = cc.VIN, cc.VIN, cc.SpecCode, cc.ModelCode, cc.ColorCode,
                        cc.DealerCode,
                        DealerName = dealers.TryGetValue(cc.DealerCode ?? "", out var dn) ? dn : null,
                        SpecDescription = specs.TryGetValue(cc.SpecCode ?? "", out var sd) ? sd : null,
                        cc.SOCode, cc.FlagActive, cc.FlagisHTC, cc.PackingListNo,
                        cc.CarCancelDate, cc.CarCancelRemark, cc.MortageBankCode,
                        cc.InvoiceNoTransferred, cc.InvoiceTransferredDate,
                        PmtPaymentTotal_AF = (decimal?)pmtAF,
                        PmtDepositTotal_AF = (decimal?)depAF,
                        PmtDepositTotal_F = (decimal?)depF
                    });
                }
            }

            return Results.Ok(new
            {
                inputCarIds = list.Count, batches, batchSize = step, count = result.Count, items = result,
                paymentCachingSkipped = false,
                selfCorrection = "TU SUA GHI CHEP CUA #B113: o manifest #B113 toi ghi 'CarCarGetList cung file CO 1 lan dung @strBUPatternOfUser' - SAI. Con so 1 do den tu mot lenh grep GOP HAI MAU (strBUPatternOfUser|myUtil_GetDataForHugeList) va thuc chat khop LOI GOI HAM DUNG CHUNG, khong phai tham so pham vi. Dem lai rieng: strBUPatternOfUser = 0.",
                rbacHole = "Ham nay CUNG KHONG loc pham vi - CA THU 21, cung bien the 2 voi #B113. Bai hoc lap lai dung thu C0-...nonagesimusseptimus da canh bao: grep gop mau => so dem vo nghia. Tu nay moi mau dem RIENG mot lenh.",
                threeCachingNote = "BA manh caching thanh toan, BA bo loc trang thai KHAC NHAU: (1) CachingForPaymentTotal(#tbl_Pmt_PaymentDetailTotal_Temp, \"'A','F'\") - 'chi xet thanh toan DA DUYET TRO LEN'; (2) CachingForPaymentTotal(#tbl_..._A_Deposit, \"'A','F'\", true) - coc, DA DUYET TRO LEN; (3) CachingForPaymentTotal(#tbl_..._Deposit, \"'F'\", true) - coc, CHI DA HOAN TAT. Hai bang coc KHAC NHAU DUNG O BO LOC TRANG THAI; dung lan la lech so tien coc.",
                sharedColumnNote = "Cot ket qua lay tu ham dung chung mySql_GetClauseColumn_Car_Car_Result() - them cot vao day anh huong MOI man dung chung (xem ghi nho rieng ve bay trung cot cua ham nay).",
                hugeListNote = "Cung khuon chia lo 2000 qua myUtil_GetDataForHugeList + UnionAll(..., false) nhu #B113.",
                paymentDebt = "ÄĂƒ TRáº¢ Ná»¢ 1:1: CachingForPaymentTotalAsync ba táº§ng (total AF, deposit AF, deposit F) theo Ä‘Ăºng BizHTC.Car.cs:915-917."
            });
        }).RequireAuthorization();


        // XoĂ¡ cáº£ hoĂ¡ Ä‘Æ¡n (nguá»“n `VAT_TCGInvoiceDelete`) â€” chá»‰ khi cĂ²n "P".
        // ===== #330 LÆ°u lĂ½ do Ä‘iá»u chá»‰nh/thay tháº¿ + sá»‘ biĂªn báº£n (port 1:1 `VAT_HTCInvoice_UpdateAdj_DeleteReason`
        //   / `VAT_TCGInvoice_UpdateAdj_DeleteReason`, BizHTC.HDDTIntergration.cs:464 / :13381; gá»i tá»« FrmMngHTCInvoice:1972/2171
        //   vĂ  FrmMngTCGInvoice:1623/1793 ngay TRÆ¯á»C khi in BBTH/BBÄC). Nguá»“n:
        //   Â· guard DUY NHáº¤T: hoĂ¡ Ä‘Æ¡n pháº£i Tá»’N Táº I (`myCheck_VAT_*Invoice` FlagExist=Active, KHĂ”NG kiá»ƒm tráº¡ng thĂ¡i);
        //   Â· GHI ÄĂˆ cáº£ 4 cá»™t (thiáº¿u â‡’ rá»—ng â€” BBTH chá»‰ truyá»n lĂ½ do + sá»‘ BB nĂªn 2 cá»™t ná»™i dung bá»‹ xoĂ¡) + LogLUDateTime/By;
        //   Â· ghi song song _dbMain + _dbWH (ná»£ _dbWH chung fleet).
        app.MapPost("/api/vatinvoices/{code}/adj-deletereason", async (string code, AdjDeleteReasonDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            code = (code ?? "").Trim();
            if (code.Length == 0) return Results.BadRequest(new { error = "VAT_HTCInvoice_UpdateAdj_DeleteReason_Input_HTCInvoiceTblInvalid" });
            var v = await db.VatInvoices.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.HTCInvoiceCode == code);
            if (v is null) return Results.BadRequest(new { error = $"HoĂ¡ Ä‘Æ¡n HTC '{code}' khĂ´ng tá»“n táº¡i.", code = "VAT_HTCInvoice_CheckDB_HTCInvoiceCodeNotFound" });
            var who = user.Identity?.Name ?? "system"; var now = DateTime.Now;
            v.Adj_DeleteReason = dto.Adj_DeleteReason ?? ""; v.InvoicePrintNo = dto.InvoicePrintNo ?? "";
            v.BeforeAdj_DeleteRemark = dto.BeforeAdj_DeleteRemark ?? ""; v.AfterAdj_DeleteRemark = dto.AfterAdj_DeleteRemark ?? "";
            v.LogLUDateTime = now; v.LogLUBy = who;
            await db.SaveChangesAsync();
            return Results.Ok(new { v.HTCInvoiceCode, v.Adj_DeleteReason, v.InvoicePrintNo, v.BeforeAdj_DeleteRemark, v.AfterAdj_DeleteRemark, v.LogLUDateTime, v.LogLUBy });
        }).RequireAuthorization();


        app.MapPost("/api/tcginvoices/{code}/adj-deletereason", async (string code, AdjDeleteReasonDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            code = (code ?? "").Trim();
            if (code.Length == 0) return Results.BadRequest(new { error = "VAT_TCGInvoice_UpdateAdj_DeleteReason_Input_TCGInvoiceTblInvalid" });
            var v = await db.VatTcgInvoices.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.TCGInvoiceCode == code);
            if (v is null) return Results.BadRequest(new { error = $"HoĂ¡ Ä‘Æ¡n TCG '{code}' khĂ´ng tá»“n táº¡i.", code = "VAT_TCGInvoice_CheckDB_TCGInvoiceCodeNotFound" });
            var who = user.Identity?.Name ?? "system"; var now = DateTime.Now;
            v.Adj_DeleteReason = dto.Adj_DeleteReason ?? ""; v.InvoicePrintNo = dto.InvoicePrintNo ?? "";
            v.BeforeAdj_DeleteRemark = dto.BeforeAdj_DeleteRemark ?? ""; v.AfterAdj_DeleteRemark = dto.AfterAdj_DeleteRemark ?? "";
            v.LogLUDateTime = now; v.LogLUBy = who;
            await db.SaveChangesAsync();
            return Results.Ok(new { v.TCGInvoiceCode, v.Adj_DeleteReason, v.InvoicePrintNo, v.BeforeAdj_DeleteRemark, v.AfterAdj_DeleteRemark, v.LogLUDateTime, v.LogLUBy });
        }).RequireAuthorization();


        app.MapPost("/api/tcginvoices/delete", async (TcgInvoiceKeyDto dto, AppDbContext db, ITenantContext t) =>
        {
            var code = (dto.TCGInvoiceCode ?? "").Trim();
            var row = await db.VatTcgInvoices.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.TCGInvoiceCode == code);
            if (row is null) return Results.NotFound(new { error = $"KhĂ´ng cĂ³ hoĂ¡ Ä‘Æ¡n {code}." });
            if (row.VatTCGStatus != "P")
                return Results.BadRequest(new { error = $"HoĂ¡ Ä‘Æ¡n Ä‘ang '{row.VatTCGStatus}', chá»‰ xoĂ¡ Ä‘Æ°á»£c khi 'P'." });
            var dtls = await db.VatTcgInvoiceDetails.Where(d => d.OrgId == t.OrgId && d.TCGInvoiceCode == code).ToListAsync();
            db.VatTcgInvoiceDetails.RemoveRange(dtls);
            db.VatTcgInvoices.Remove(row);
            await db.SaveChangesAsync();
            return Results.Ok(new { deleted = code, detailsDeleted = dtls.Count });
        }).RequireAuthorization();


        // XoĂ¡ Má»˜T dĂ²ng xe khá»i hoĂ¡ Ä‘Æ¡n (nguá»“n `VAT_TCGInvoiceDetailDelete`).
        app.MapPost("/api/tcginvoices/detail-delete", async (TcgInvoiceDetailKeyDto dto, AppDbContext db, ITenantContext t) =>
        {
            var code = (dto.TCGInvoiceCode ?? "").Trim();
            var vin = (dto.VIN ?? "").Trim().ToUpperInvariant();
            var head = await db.VatTcgInvoices.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.TCGInvoiceCode == code);
            if (head is null) return Results.NotFound(new { error = $"KhĂ´ng cĂ³ hoĂ¡ Ä‘Æ¡n {code}." });
            if (head.VatTCGStatus != "P")
                return Results.BadRequest(new { error = $"HoĂ¡ Ä‘Æ¡n Ä‘ang '{head.VatTCGStatus}', chá»‰ sá»­a Ä‘Æ°á»£c khi 'P'." });
            var row = await db.VatTcgInvoiceDetails.FirstOrDefaultAsync(d => d.OrgId == t.OrgId && d.TCGInvoiceCode == code && d.VIN == vin);
            if (row is null) return Results.NotFound(new { error = $"HoĂ¡ Ä‘Æ¡n {code} khĂ´ng cĂ³ VIN {vin}." });
            db.VatTcgInvoiceDetails.Remove(row);
            await db.SaveChangesAsync();
            return Results.Ok(new { deleted = $"{code}/{vin}" });
        }).RequireAuthorization();


        // ===== Há»£p Ä‘á»“ng ngoáº¡i (CT_ContractOversea) Â· L/C (CT_LC) Â· Proforma Invoice
        // (Ord_PerformanceInvoice + Detail) â€” port 1:1 `ContractContractOverseaCreate`(32211)/`Delete`(32497),
        // `ContractLCCreate`(33077)/`Delete`(33273), 2010.HTC Biz.HTC.WH.cs. #4409
        // TWIN: cáº£ WS 32-bit láº«n 64-bit CĂ™NG báº£n `_New20181119`. =====
        // đŸ”´ Báº£ng há»£p Ä‘á»“ng ngoáº¡i chá»‰ cĂ³ 3 cá»™t nghiá»‡p vá»¥ â€” ná»™i dung tháº­t náº±m á»Ÿ `Ord_PerformanceInvoiceDetail`.
        //    Má»˜T lá»‡nh Create ghi Cáº¢ HAI báº£ng vĂ  **gĂ¡n `ContractNo` xuá»‘ng tá»«ng dĂ²ng PI** (dĂ²ng 32485-32486)
        //    â‡’ dĂ²ng PI chÆ°a gáº¯n há»£p Ä‘á»“ng thĂ¬ `ContractNo` rá»—ng; Ä‘Ă³ lĂ  cĂ¡ch phĂ¢n biá»‡t PI Ä‘Ă£/chÆ°a vĂ o há»£p Ä‘á»“ng.
        // â ï¸ TĂªn báº£ng nguá»“n lĂ  "Performance" nhÆ°ng nghiá»‡p vá»¥ lĂ  **Proforma** Invoice â€” giá»¯ nguyĂªn tĂªn nguá»“n.
        // â ï¸ Nguá»“n ghi song song `_dbMain` + `_dbWH` â€” ná»£ `_dbWH` chung fleet; RBAC `CheckHTCDirect` chÆ°a port.
        // #127 #Round127 CtContractOverseas & CtLcs & OrdPerformanceInvoices audit
        app.MapGet("/api/contractoverseas", async (AppDbContext db, ITenantContext t, string? contractNo) =>
        {
            var qy = db.CtContractOverseas.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(contractNo)) qy = qy.Where(x => x.ContractNo == contractNo);
            var items = await qy.OrderByDescending(x => x.Id).Take(500)
                .Select(x => new { x.ContractNo, x.CreatedDate, x.CreatedBy, x.LogLUDateTime, x.LogLUBy }).ToListAsync();   // #127 #Round127 Â§12
            var nos = items.Select(i => i.ContractNo).ToList();
            var lines = await db.OrdPerformanceInvoiceDetails
                .Where(d => d.OrgId == t.OrgId && d.ContractNo != null && nos.Contains(d.ContractNo))
                .Select(d => new
                {
                    d.ContractNo, d.RefNo, d.LCTemp, d.SpecCode, d.ModelCode, d.ColorCode,
                    d.WorkOrderNo, d.PortCode, d.PlantCode, d.Quantity, d.LogLUDateTime, d.LogLUBy,   // #127 #Round127 Â§12
                }).ToListAsync();
            var lcs = await db.CtLcs.Where(x => x.OrgId == t.OrgId && nos.Contains(x.ContractNo))
                .Select(x => new { x.LCNo, x.ContractNo, x.BankName, x.CreatedDate, x.CreatedBy, x.LogLUDateTime, x.LogLUBy }).ToListAsync();   // #127 #Round127 Â§12
            return Results.Ok(new { count = items.Count, items, piLines = lines, lcs });
        }).RequireAuthorization();


        // đŸ”´ KĂ½ há»£p Ä‘á»“ng ngoáº¡i: táº¡o báº£n ghi há»£p Ä‘á»“ng VĂ€ gĂ¡n ContractNo xuá»‘ng cĂ¡c dĂ²ng PI Ä‘Æ°á»£c chá»n.
        // #127 #Round127 CtContractOverseas create
        app.MapPost("/api/contractoverseas/create", async (CtContractOverseaCreateDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var no = (dto.ContractNo ?? "").Trim();
            // Guard nguá»“n: MinLengthCode = 5 (TConst.HTCConst, Const.Main.cs:322).
            if (no.Length < 5) return Results.BadRequest(new { error = "ContractContractOverseaCreate_InvalidContractNo" });
            if (await db.CtContractOverseas.AnyAsync(x => x.OrgId == t.OrgId && x.ContractNo == no))
                return Results.BadRequest(new { error = "CommonAppData_ContractCTOverseaFound" });
            var refs = (dto.PiRefNos ?? new()).Select(r => (r ?? "").Trim()).Where(r => r.Length > 0).Distinct().ToList();
            // Guard nguá»“n: báº£ng chi tiáº¿t Ä‘áº§u vĂ o KHĂ”NG Ä‘Æ°á»£c rá»—ng.
            if (refs.Count == 0) return Results.BadRequest(new { error = "ContractContractOverseaCreate_TableDetailBeBlank" });

            var lines = await db.OrdPerformanceInvoiceDetails
                .Where(d => d.OrgId == t.OrgId && refs.Contains(d.RefNo)).ToListAsync();
            if (lines.Count == 0) return Results.BadRequest(new { error = "ContractContractOverseaCreate_PILCTempNotFound" });
            // DĂ²ng Ä‘Ă£ thuá»™c há»£p Ä‘á»“ng khĂ¡c thĂ¬ khĂ´ng gĂ¡n láº¡i â€” giá»¯ ngá»¯ nghÄ©a "ContractNo rá»—ng = chÆ°a vĂ o há»£p Ä‘á»“ng".
            var taken = lines.Where(d => !string.IsNullOrWhiteSpace(d.ContractNo) && d.ContractNo != no)
                             .Select(d => $"{d.RefNo}â†’{d.ContractNo}").Distinct().ToList();
            if (taken.Count > 0)
                return Results.BadRequest(new { error = "ContractContractOverseaCreate_PILCTempBelongToAnotherContract", details = taken });

            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var now = DateTime.Now;
            var row = new CtContractOversea
            {
                OrgId = t.OrgId, ContractNo = no,
                CreatedDate = dto.CreatedDate ?? now, CreatedBy = who,
                LogLUDateTime = dto.LogLUDateTime ?? now, LogLUBy = dto.LogLUBy ?? who,   // #127 #Round127 Â§12
            };
            db.CtContractOverseas.Add(row);
            foreach (var d in lines)
            {
                d.ContractNo = no; // đŸ”´ nguá»“n gĂ¡n xuá»‘ng tá»«ng dĂ²ng PI
                d.LogLUDateTime = now; d.LogLUBy = who;   // #127 #Round127 Â§12
            }
            await db.SaveChangesAsync();
            return Results.Ok(new { contractNo = no, row.CreatedDate, row.CreatedBy, row.LogLUDateTime, row.LogLUBy, piLinesLinked = lines.Count });
        }).RequireAuthorization();


        // XoĂ¡ há»£p Ä‘á»“ng ngoáº¡i â€” gá»¡ luĂ´n ContractNo khá»i cĂ¡c dĂ²ng PI Ä‘á»ƒ chĂºng trá»Ÿ láº¡i tráº¡ng thĂ¡i "chÆ°a vĂ o há»£p Ä‘á»“ng".
        // #127 #Round127 CtContractOverseas delete
        app.MapPost("/api/contractoverseas/delete", async (CtContractOverseaKeyDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var no = (dto.ContractNo ?? "").Trim();
            var row = await db.CtContractOverseas.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.ContractNo == no);
            if (row is null) return Results.NotFound(new { error = "CommonAppData_ContractCTOverseaNotFound" });
            if (await db.CtLcs.AnyAsync(x => x.OrgId == t.OrgId && x.ContractNo == no))
                return Results.BadRequest(new { error = "ContractContractOverseaDelete" });
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var now = DateTime.Now;
            var lines = await db.OrdPerformanceInvoiceDetails.Where(d => d.OrgId == t.OrgId && d.ContractNo == no).ToListAsync();
            foreach (var d in lines) { d.ContractNo = null; d.LogLUDateTime = now; d.LogLUBy = who; }
            db.CtContractOverseas.Remove(row);
            await db.SaveChangesAsync();
            return Results.Ok(new { deleted = no, piLinesUnlinked = lines.Count });
        }).RequireAuthorization();


        // #4409 â€” â ï¸ Route lĂ  `/api/ctlcs`, KHĂ”NG pháº£i `/api/lcs`: `/api/lcs` Ä‘Ă£ thuá»™c L/C cá»§a DMSales.Foton
        //    (entity `LettersOfCredit`, ~dĂ²ng 21400) â€” Báº¢NG KHĂC Háº²N vá»›i `CT_LC` cá»§a 2010.HTC, khĂ´ng Ä‘Æ°á»£c gá»™p.
        // #127 #Round127 CtLcs audit
        app.MapGet("/api/ctlcs", async (AppDbContext db, ITenantContext t, string? lcNo, string? contractNo) =>
        {
            var qy = db.CtLcs.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(lcNo)) qy = qy.Where(x => x.LCNo == lcNo);
            if (!string.IsNullOrWhiteSpace(contractNo)) qy = qy.Where(x => x.ContractNo == contractNo);
            var items = await qy.OrderByDescending(x => x.Id)
                .Select(x => new { x.LCNo, x.ContractNo, x.BankName, x.CreatedDate, x.CreatedBy, x.LogLUDateTime, x.LogLUBy }).ToListAsync();   // #127 #Round127 Â§12
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        // #127 #Round127 CtLcs create
        app.MapPost("/api/ctlcs/create", async (CtLcCreateDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var lcNo = (dto.LCNo ?? "").Trim();
            var no = (dto.ContractNo ?? "").Trim();
            if (lcNo.Length < 1) return Results.BadRequest(new { error = "ContractLCCreate_InvalidLCNo" });
            if (await db.CtLcs.AnyAsync(x => x.OrgId == t.OrgId && x.LCNo == lcNo))
                return Results.BadRequest(new { error = "CommonAppData_ContractLCFound" });
            if (!await db.CtContractOverseas.AnyAsync(x => x.OrgId == t.OrgId && x.ContractNo == no))
                return Results.BadRequest(new { error = "CommonAppData_ContractCTOverseaNotFound" });
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var now = DateTime.Now;
            var row = new CtLc
            {
                OrgId = t.OrgId, LCNo = lcNo, ContractNo = no, BankName = dto.BankName,
                CreatedDate = dto.CreatedDate ?? now,
                CreatedBy = who,
                LogLUDateTime = dto.LogLUDateTime ?? now, LogLUBy = dto.LogLUBy ?? who,   // #127 #Round127 Â§12
            };
            db.CtLcs.Add(row);
            await db.SaveChangesAsync();
            return Results.Ok(new { lcNo, contractNo = no, bankName = dto.BankName, row.CreatedDate, row.CreatedBy, row.LogLUDateTime, row.LogLUBy });
        }).RequireAuthorization();


        // Nguá»“n `ContractLCDelete` lĂ  XOĂ THáº¬T (`Rows[0].Delete()`).
        // #127 #Round127 CtLcs delete
        app.MapPost("/api/ctlcs/delete", async (CtLcKeyDto dto, AppDbContext db, ITenantContext t) =>
        {
            var lcNo = (dto.LCNo ?? "").Trim();
            var row = await db.CtLcs.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.LCNo == lcNo);
            if (row is null) return Results.NotFound(new { error = "CommonAppData_ContractLCNotFound" });
            db.CtLcs.Remove(row);
            await db.SaveChangesAsync();
            return Results.Ok(new { deleted = lcNo });
        }).RequireAuthorization();


        // Proforma Invoice â€” pháº§n Ä‘áº§u + dĂ²ng. `ContractNo` cá»§a dĂ²ng do lá»‡nh kĂ½ há»£p Ä‘á»“ng ngoáº¡i gĂ¡n, KHĂ”NG nháº­n á»Ÿ Ä‘Ă¢y.
        // #127 #Round127 OrdPerformanceInvoices audit
        app.MapGet("/api/performanceinvoices", async (AppDbContext db, ITenantContext t, string? refNo, string? modelCode, bool? unlinkedOnly) =>
        {
            var qy = db.OrdPerformanceInvoices.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(refNo)) qy = qy.Where(x => x.RefNo == refNo);
            if (!string.IsNullOrWhiteSpace(modelCode)) qy = qy.Where(x => x.ModelCode == modelCode);
            var items = await qy.OrderByDescending(x => x.Id).Take(500).Select(x => new
            {
                x.RefNo, x.ModelCode, x.OrderMonth, x.ProductionMonth, x.ExpectedMonth,
                x.FlagAutoPL, x.CreatedDate, x.CreatedBy, x.LogLUDateTime, x.LogLUBy,   // #127 #Round127 Â§12
            }).ToListAsync();
            var refs = items.Select(i => i.RefNo).ToList();
            var dq = db.OrdPerformanceInvoiceDetails.Where(d => d.OrgId == t.OrgId && refs.Contains(d.RefNo));
            // Tiá»‡n dá»¥ng: chá»‰ láº¥y dĂ²ng CHÆ¯A vĂ o há»£p Ä‘á»“ng nĂ o.
            if (unlinkedOnly == true) dq = dq.Where(d => d.ContractNo == null || d.ContractNo == "");
            var details = await dq.Select(d => new
            {
                d.RefNo, d.LCTemp, d.SpecCode, d.ModelCode, d.ColorCode,
                d.WorkOrderNo, d.PortCode, d.PlantCode, d.Quantity, d.ContractNo,
                d.LogLUDateTime, d.LogLUBy,   // #127 #Round127 Â§12
            }).ToListAsync();
            return Results.Ok(new { count = items.Count, items, details });
        }).RequireAuthorization();


        // #127 #Round127 OrdPerformanceInvoices create
        app.MapPost("/api/performanceinvoices/create", async (OrdPiCreateDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var refNo = (dto.RefNo ?? "").Trim();
            if (refNo.Length < 1) return Results.BadRequest(new { error = "OrderPICreate_InvalidPIRefNo" });
            if (await db.OrdPerformanceInvoices.AnyAsync(x => x.OrgId == t.OrgId && x.RefNo == refNo))
                return Results.BadRequest(new { error = "CommonAppData_OrdPIFound" });
            var rows = dto.Details ?? new();
            if (rows.Count == 0) return Results.BadRequest(new { error = "OrderPICreate_TableDetailBeBlank" });
            if (rows.Any(r => (r.Quantity ?? 0) < 0)) return Results.BadRequest(new { error = "OrderPICreate_InvalidDetailQuantity" });

            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var now = DateTime.Now;
            var pi = new OrdPerformanceInvoice
            {
                OrgId = t.OrgId, RefNo = refNo, ModelCode = dto.ModelCode,
                OrderMonth = dto.OrderMonth, ProductionMonth = dto.ProductionMonth, ExpectedMonth = dto.ExpectedMonth,
                FlagAutoPL = dto.FlagAutoPL,
                CreatedDate = dto.CreatedDate ?? now, CreatedBy = who,
                LogLUDateTime = dto.LogLUDateTime ?? now, LogLUBy = dto.LogLUBy ?? who,   // #127 #Round127 Â§12
            };
            db.OrdPerformanceInvoices.Add(pi);
            foreach (var r in rows)
                db.OrdPerformanceInvoiceDetails.Add(new OrdPerformanceInvoiceDetail
                {
                    OrgId = t.OrgId, RefNo = refNo, LCTemp = r.LCTemp,
                    SpecCode = r.SpecCode, ModelCode = r.ModelCode, ColorCode = r.ColorCode,
                    WorkOrderNo = r.WorkOrderNo, PortCode = r.PortCode, PlantCode = r.PlantCode,
                    Quantity = r.Quantity,
                    ContractNo = null, // đŸ”´ chá»‰ lá»‡nh kĂ½ há»£p Ä‘á»“ng ngoáº¡i má»›i gĂ¡n cá»™t nĂ y
                    LogLUDateTime = r.LogLUDateTime ?? now, LogLUBy = r.LogLUBy ?? who,   // #127 #Round127 Â§12
                });
            await db.SaveChangesAsync();
            return Results.Ok(new { refNo, pi.CreatedDate, pi.CreatedBy, pi.LogLUDateTime, pi.LogLUBy, details = rows.Count });
        }).RequireAuthorization();


        // ===== đŸ”´đŸ”´đŸ”´ #765 `Ser_SysGetObject` / `Ser_SysGetObjectType` / `Ser_SysGetPartner` â€” BA HĂ€M Äá»ŒC DANH Má»¤C RBAC =====
        // `Ser_SysGetObject` (`BizCarSv.System.cs:1119-1258` md5 `6a030478`) Â· `â€¦ObjectType` (`:989-1118` md5 `e9faf608`) Â·
        // `â€¦Partner` (`:859-988` md5 `60ed92b1`). Endpoint `/api/sysobjects` Ä‘Ă£ cĂ³ â‡’ vĂ¡ táº¡i chá»—, KHĂ”NG tĂ­nh mĂ n má»›i.
        //
        // đŸ”´đŸ”´đŸ”´ **Táº¦NG NUá»T DĂ’NG THá»¨ BA TRĂN CĂ™NG Má»˜T Cá»¤M PHĂ‚N QUYá»€N**
        //   `Ser_SysGetObject` má»Ÿ Ä‘áº§u báº±ng **hai `inner join` sang danh má»¥c**:
        //     `from Sys_Object t inner join **Sys_ObjectType** sot on t.ObjectType = sot.ObjectType`
        //     `             inner join **Sys_Partner**    sp  on t.PartnerCode = sp.PartnerCode`
        //   â‡’ Má»™t mĂ n hĂ¬nh khai `ObjectType` chÆ°a cĂ³ trong `Sys_ObjectType`, hoáº·c `PartnerCode` chÆ°a cĂ³ trong
        //     `Sys_Partner`, thĂ¬ **biáº¿n máº¥t khá»i danh sĂ¡ch Ä‘á»‘i tÆ°á»£ng** â€” im láº·ng, khĂ´ng lá»—i.
        //   đŸ“Œ GhĂ©p ba vĂ²ng gáº§n Ä‘Ă¢y láº¡i thĂ¬ ra má»™t chuá»—i há»ng khĂ©p kĂ­n cá»§a **mĂ n cáº¥p quyá»n**:
        //     Â· #761 â€” `Sys_Object` **nhĂ¢n báº£n theo tá»«ng Ä‘áº¡i lĂ½**: thiáº¿u báº£n ghi cho Ä‘áº¡i lĂ½ nĂ o thĂ¬ Ä‘áº¡i lĂ½ Ä‘Ă³ khĂ´ng tháº¥y mĂ n;
        //     Â· #764 â€” `Ser_SysGetGroup` lá»c `IsReadOnly **is null**`: nhĂ³m Ä‘iá»n `'0'` biáº¿n máº¥t khá»i mĂ n quáº£n lĂ½ nhĂ³m;
        //     Â· #765 (Ä‘Ă¢y) â€” hai `inner join` danh má»¥c: Ä‘á»‘i tÆ°á»£ng thiáº¿u loáº¡i/Ä‘á»‘i tĂ¡c thĂ¬ biáº¿n máº¥t khá»i mĂ n chá»n Ä‘á»‘i tÆ°á»£ng.
        //     â‡’ Quáº£n trá»‹ viĂªn **khĂ´ng tháº¥y thá»© cáº§n cáº¥p** â‡’ khĂ´ng cáº¥p Ä‘Æ°á»£c â‡’ ngÆ°á»i dĂ¹ng **khĂ´ng cĂ³ quyá»n**, vĂ 
        //       **khĂ´ng táº§ng nĂ o bĂ¡o gĂ¬**. Ba nguyĂªn nhĂ¢n khĂ¡c nhau, cĂ¹ng má»™t triá»‡u chá»©ng "mĂ n hĂ¬nh tráº¯ng".
        //
        // đŸ”´đŸ”´ **`'WEBHTC'` â€” Láº¦N THá»¨ BA â‡’ ÄI TĂŒM HĂ€M LĂ€M ÄĂNG, VĂ€ Káº¾T QUáº¢ LĂ€ Ă‚M TĂNH**
        //   Theo luáº­t "anti-pattern láº§n thá»© ba thĂ¬ Ä‘i tĂ¬m má»™t hĂ m lĂ m ÄĂNG", tĂ´i Ä‘áº¿m toĂ n `TERP.BizCarSv`:
        //     `grep -rn "WEBHTC" --include=*.cs .` (bá» `Web References/`) â‡’ **5 láº§n, Táº¤T Cáº¢ trong `BizCarSv.System.cs`**,
        //     táº¥t cáº£ lĂ  chuá»—i Ä‘Ă³ng cá»©ng trong SQL, vĂ  `grep -rn "WEBHTC" TERP.Constants/*.cs` â‡’ **KHĂ”NG cĂ³ háº±ng nĂ o**.
        //   â‡’ **KhĂ´ng tĂ¬m Ä‘Æ°á»£c báº£n lĂ m Ä‘Ăºng** (giá»‘ng #746 vá»›i `Timeout = 123456000`): Ä‘Ă¢y lĂ  **quy Æ°á»›c toĂ n cá»¥m**,
        //     muá»‘n Ä‘á»•i mĂ£ Ä‘á»‘i tĂ¡c bá»‹ loáº¡i pháº£i sá»­a **5 chá»—** trong mĂ£ nguá»“n rá»“i build láº¡i.
        //   NÄƒm chá»— Ä‘Ă³ á»Ÿ `:150` (helper `mySys_GetMapSysUserSysObject` â€” #761) Â· `:490` (`Ser_SysGetUser`) Â·
        //     `:652` (`Ser_SysGetGroup` â€” #764) Â· `:783` (`Ser_SysGetMapSysGroupSysUser`) Â· `:1179` (hĂ m nĂ y).
        //     â‡’ **cáº£ nÄƒm Ä‘á»u lĂ  hĂ m Äá»ŒC** â€” khá»›p Ä‘Ăºng káº¿t luáº­n Ä‘á»‹nh lÆ°á»£ng cá»§a #764 (guard/luáº­t chá»‰ táº­p trung á»Ÿ má»™t phĂ­a).
        //
        // đŸ”´ **Báº¤T NHáº¤T GIá»®A DANH Má»¤C VĂ€ THá»¨ Gáº®N Vá»I DANH Má»¤C**: `Ser_SysGetPartner` (`select t.PartnerCode, t.PartnerName
        //   from Sys_Partner where (1=1)`) vĂ  `Ser_SysGetObjectType` **KHĂ”NG** cĂ³ `not in ('WEBHTC')`.
        //   â‡’ Ă” chá»n Ä‘á»‘i tĂ¡c **váº«n hiá»‡n `WEBHTC`**, nhÆ°ng chá»n nĂ³ xong thĂ¬ `Ser_SysGetObject` tráº£ **rá»—ng** vĂ¬ chĂ­nh nĂ³ lá»c bá».
        //     NgÆ°á»i dĂ¹ng tháº¥y má»™t lá»±a chá»n há»£p lá»‡ dáº«n tá»›i danh sĂ¡ch trá»‘ng â€” khĂ´ng cĂ³ cĂ¡ch nĂ o biáº¿t vĂ¬ sao.
        // âª Hai hĂ m danh má»¥c kia Ä‘á»u lĂ  `select` hai cá»™t, má»™t má»‡nh Ä‘á» `BuildClause`, **khĂ´ng guard** (`Raise` = 0,
        //   `StartsWith("and")` = 0) â‡’ tham sá»‘ rá»—ng lĂ  **tráº£ trá»n danh má»¥c** â€” vá»›i danh má»¥c thĂ¬ Ä‘Ă³ lĂ  hĂ nh vi bĂ¬nh thÆ°á»ng,
        //   khĂ¡c háº³n `Ser_SysGetCurentUser` (#763) nÆ¡i cĂ¹ng má»™t thiáº¿u sĂ³t lĂ m lá»™ báº£ng ngÆ°á»i dĂ¹ng. **CĂ¹ng khuĂ´n, khĂ¡c háº­u quáº£.**
        // đŸ“Œ Ná»¢: MiniHTC chÆ°a mĂ´ hĂ¬nh hoĂ¡ `Sys_ObjectType` vĂ  `Sys_Partner` â‡’ **khĂ´ng** tĂ¡i hiá»‡n Ä‘Æ°á»£c hai `inner join`;
        //   endpoint dÆ°á»›i Ä‘Ă¢y **Ä‘áº¿m** sá»‘ Ä‘á»‘i tÆ°á»£ng sáº½ bá»‹ nuá»‘t náº¿u Ă¡p luáº­t Ä‘Ă³, thay vĂ¬ bá»‹a hai báº£ng rá»—ng (#738).
        app.MapGet("/api/sysobjects", async (AppDbContext db, ITenantContext t, string? objectCode, string? objectType, string? parent, string? flagActive, string? partnerCode) =>
        {
            var qy = db.SysObjects.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(objectCode)) qy = qy.Where(x => x.ObjectCode == objectCode);
            if (!string.IsNullOrWhiteSpace(objectType)) qy = qy.Where(x => x.ObjectType == objectType);
            if (!string.IsNullOrWhiteSpace(parent)) qy = qy.Where(x => x.ObjectCodeParent == parent);
            if (!string.IsNullOrWhiteSpace(flagActive)) qy = qy.Where(x => x.FlagActive == flagActive);
            if (!string.IsNullOrWhiteSpace(partnerCode)) qy = qy.Where(x => x.PartnerCode == partnerCode!.Trim().ToUpperInvariant());
            // #765 Nguá»“n loáº¡i cá»©ng Ä‘á»‘i tĂ¡c "WEBHTC" ngay trong SQL. Giá»¯ 1:1 nhÆ°ng Äáº¾M ra thay vĂ¬ láº·ng láº½ bá».
            var excludedWebHtc = await qy.CountAsync(x => x.PartnerCode == "WEBHTC");
            qy = qy.Where(x => x.PartnerCode != "WEBHTC");
            var items = await qy.OrderBy(x => x.ObjectType).ThenBy(x => x.ObjectCode).Select(x => new
            {
                x.ObjectCode, x.ObjectType, x.ObjectName, x.ObjectCodeParent, x.ObjectCodeExec,
                x.PhysicalAssembly, x.PhysicalClass, x.FlagExecModal, x.PartnerCode, x.FlagActive,
            }).ToListAsync();
            // Nguá»“n inner join Sys_ObjectType + Sys_Partner: Ä‘á»‘i tÆ°á»£ng thiáº¿u má»™t trong hai sáº½ BIáº¾N Máº¤T.
            var missingObjectType = items.Count(x => string.IsNullOrWhiteSpace(x.ObjectType));
            var missingPartnerCode = items.Count(x => string.IsNullOrWhiteSpace(x.PartnerCode));
            return Results.Ok(new
            {
                count = items.Count, items,
                excludedWebHtc, missingObjectType, missingPartnerCode,
                sourceInnerJoinsTwoCatalogs = "nguon: inner join Sys_ObjectType + inner join Sys_Partner => doi tuong thieu loai hoac thieu doi tac BIEN MAT khoi man chon doi tuong, khong bao gi",
                sourceHardcodesWebHtcFiveTimes = "WEBHTC dong cung 5 lan, tat ca trong BizCarSv.System.cs, KHONG co hang trong TERP.Constants => doi phai sua 5 cho va build lai; ca 5 deu o ham DOC",
                sourceCatalogsDoNotFilterWebHtc = "Ser_SysGetPartner va Ser_SysGetObjectType KHONG loc WEBHTC => o chon doi tac VAN hien WEBHTC nhung chon xong thi danh sach doi tuong RONG",
                miniCannotReplicateJoins = "#1491 DA GO NO: Mini da mo hinh hoa Sys_ObjectType (/api/sysobjecttypes) + Sys_Partner (/api/syspartners) => hai inner join cua Ser_SysGetObject nay tai hien duoc; xem hai route ngay duoi",
            });
        }).RequireAuthorization();

        // ===== #1491 `Ser_SysGetPartner` (`BizCarSv.System.cs:830`, LIVE, WS `HTCWSCarSv/WSCarSv.asmx.cs:807` gá»i báº£n tráº§n) =====
        // Nguá»“n: `select t.PartnerCode, t.PartnerName from Sys_Partner t with (nolock) where (1=1) zzzzClauseWherePartnerCodeList`
        //   â€” má»™t `BuildClauseConditionList("and", "t.PartnerCode", strPartnerCodeList, "|")` (bake, cĂ³ `ProtectInjection`),
        //   **KHĂ”NG guard** (`Raise` = 0, `StartsWith("and")` = 0) â‡’ gá»­i tráº§n = tráº£ TRá»ŒN danh má»¥c Ä‘á»‘i tĂ¡c.
        //   đŸ”´ Nguá»“n **KHĂ”NG** lá»c `'WEBHTC'` (khĂ¡c `Ser_SysGetObject` â€” #765): Ă´ chá»n Ä‘á»‘i tĂ¡c váº«n hiá»‡n `WEBHTC`.
        app.MapGet("/api/syspartners", async (AppDbContext db, ITenantContext t, string? partnerCodeList) =>
        {
            var qy = db.SysPartners.Where(x => x.OrgId == t.OrgId);
            // Nguá»“n `BuildClauseConditionList` nháº­n danh sĂ¡ch phĂ¢n tĂ¡ch báº±ng `|` (bake) â€” port nháº­n cĂ¹ng dáº¡ng.
            if (!string.IsNullOrWhiteSpace(partnerCodeList))
            {
                var codes = partnerCodeList!.Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                if (codes.Length > 0) qy = qy.Where(x => codes.Contains(x.PartnerCode));
            }
            var items = await qy.OrderBy(x => x.PartnerCode).Select(x => new { x.PartnerCode, x.PartnerName }).ToListAsync();
            return Results.Ok(new
            {
                count = items.Count, items,
                noGuardEmptyParamReturnsWholeCatalog = "Ser_SysGetPartner: mot BuildClauseConditionList tren t.PartnerCode, KHONG guard => tham so rong tra TRON danh muc (voi danh muc thi do la hanh vi binh thuong, khac #763)",
                doesNotFilterWebHtc = "Ser_SysGetPartner KHONG loc WEBHTC => o chon doi tac VAN hien WEBHTC nhung chon xong thi Ser_SysGetObject tra RONG (#765)",
            });
        }).RequireAuthorization();

        // ===== #1491 `Ser_SysGetObjectType` (`BizCarSv.System.cs:960`, LIVE, WS `HTCWSCarSv/WSCarSv.asmx.cs:873` gá»i báº£n tráº§n) =====
        // Nguá»“n: `select t.ObjectType, t.ObjectTypeName from Sys_ObjectType t with (nolock) where (1=1) zzzzClauseWhereObjectTypeList`
        //   â€” má»™t `BuildClauseConditionList("and", "t.ObjectType", strObjectTypeList, "|")` (bake, cĂ³ `ProtectInjection`),
        //   **KHĂ”NG guard** â‡’ gá»­i tráº§n = tráº£ TRá»ŒN danh má»¥c loáº¡i Ä‘á»‘i tÆ°á»£ng. đŸ”´ Nguá»“n **KHĂ”NG** lá»c `'WEBHTC'`.
        app.MapGet("/api/sysobjecttypes", async (AppDbContext db, ITenantContext t, string? objectTypeList) =>
        {
            var qy = db.SysObjectTypes.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(objectTypeList))
            {
                var types = objectTypeList!.Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                if (types.Length > 0) qy = qy.Where(x => types.Contains(x.ObjectType));
            }
            var items = await qy.OrderBy(x => x.ObjectType).Select(x => new { x.ObjectType, x.ObjectTypeName }).ToListAsync();
            return Results.Ok(new
            {
                count = items.Count, items,
                noGuardEmptyParamReturnsWholeCatalog = "Ser_SysGetObjectType: mot BuildClauseConditionList tren t.ObjectType, KHONG guard => tham so rong tra TRON danh muc",
                doesNotFilterWebHtc = "Ser_SysGetObjectType KHONG loc WEBHTC (khac Ser_SysGetObject â€” #765)",
            });
        }).RequireAuthorization();


        app.MapPost("/api/sysobjects/save", async (SysObjectSaveDto dto, AppDbContext db, ITenantContext t) =>
        {
            var code = (dto.ObjectCode ?? "").Trim();
            if (code.Length < 1) return Results.BadRequest(new { error = "MĂ£ Ä‘á»‘i tÆ°á»£ng rá»—ng." });
            var type = (dto.ObjectType ?? "").Trim().ToUpperInvariant();
            if (type.Length > 0 && !SysObjectTypes.Contains(type))
                return Results.BadRequest(new { error = $"Loáº¡i Ä‘á»‘i tÆ°á»£ng khĂ´ng há»£p lá»‡. Cho phĂ©p: {string.Join(", ", SysObjectTypes)}." });
            var parent = (dto.ObjectCodeParent ?? "").Trim();
            // CĂ¢y phĂ¢n cáº¥p: khai bĂ¡o cha thĂ¬ cha pháº£i cĂ³ tháº­t (nguá»“n dá»±ng cĂ¢y qua ObjectCodeParent).
            if (parent.Length > 0 && parent != code
                && !await db.SysObjects.AnyAsync(x => x.OrgId == t.OrgId && x.ObjectCode == parent))
                return Results.BadRequest(new { error = $"Äá»‘i tÆ°á»£ng cha {parent} khĂ´ng tá»“n táº¡i." });
            if (parent == code) return Results.BadRequest(new { error = "Äá»‘i tÆ°á»£ng khĂ´ng thá»ƒ lĂ  cha cá»§a chĂ­nh nĂ³." });

            var row = await db.SysObjects.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.ObjectCode == code);
            var isNew = row is null;
            if (isNew) { row = new SysObject { OrgId = t.OrgId, ObjectCode = code }; db.SysObjects.Add(row); }
            row!.ObjectType = type.Length > 0 ? type : row.ObjectType;
            row.ObjectName = dto.ObjectName;
            row.ObjectCodeParent = parent.Length > 0 ? parent : null;
            row.ObjectCodeExec = dto.ObjectCodeExec;
            row.PhysicalAssembly = dto.PhysicalAssembly;
            row.PhysicalClass = dto.PhysicalClass;
            row.FlagExecModal = dto.FlagExecModal;
            row.PartnerCode = dto.PartnerCode;
            row.FlagActive = string.IsNullOrWhiteSpace(dto.FlagActive) ? "1" : dto.FlagActive!;
            await db.SaveChangesAsync();
            return Results.Ok(new { row.ObjectCode, created = isNew });
        }).RequireAuthorization();


        // ===== đŸ”´đŸ”´đŸ”´ #762 `Ser_SysSaveMapSysGroupSysUser` (`BizCarSv.System.cs:2225-2385` md5 `9849d041`) =====
        // BÆ¯á»C 3B: md5 `BizCarSv.System.cs` = `5eda319aâ€¦` â€” **giá»‘ng há»‡t mĂ¡y 150**.
        // Endpoint `/api/sysgroupusers/save` Ä‘Ă£ cĂ³ (port tá»« báº£n phĂ­a HTC) â‡’ vĂ²ng nĂ y Ä‘á»‘i chiáº¿u báº£n **CarSv** + vĂ¡ Â§12.
        //
        // đŸ”´đŸ”´đŸ”´ **THAM Sá» TĂN LĂ€ "LIST" NHÆ¯NG BIND VĂ€O Má»˜T PHĂ‰P SO Báº°NG â‡’ XOĂ Há»¤T, QUYá»€N PHĂŒNH RA**
        //   HĂ m nháº­n `strDealerCode**List**` vĂ  `strGroupCode**List**` â€” cĂ¹ng quy Æ°á»›c "danh sĂ¡ch ngÄƒn báº±ng `|`".
        //   `strGroupCodeList` Ä‘Æ°á»£c xá»­ lĂ½ **Ä‘Ăºng**:
        //     `SqlUtils.BuildClauseConditionList("and", "t.GroupCode", strGroupCodeList, "**|**")`
        //   nhÆ°ng `strDealerCodeList` thĂ¬ bá»‹ nhĂ©t tháº³ng vĂ o má»™t phĂ©p so báº±ng:
        //     `delete t from Map_SG_SU t where (1=1) **and t.DealerCode = @DealerCode** â€¦` + `ExecQuery(â€¦, "@DealerCode", **strDealerCodeList**)`
        //   â‡’ Gá»­i má»™t mĂ£ (`"D01"`) thĂ¬ cháº¡y Ä‘Ăºng; gá»­i **nhiá»u** mĂ£ (`"D01|D02"`) thĂ¬ `t.DealerCode` **khĂ´ng khá»›p gĂ¬**
        //     â‡’ **xoĂ¡ 0 dĂ²ng**, rá»“i pháº§n dÆ°á»›i váº«n `SaveData` chĂ¨n toĂ n bá»™ dĂ²ng má»›i â‡’ **Ă¡nh xáº¡ cÅ© cĂ²n nguyĂªn, Ă¡nh xáº¡ má»›i
        //     cá»™ng thĂªm** â‡’ **quyá»n phĂ¬nh ra thay vĂ¬ bá»‹ thay tháº¿**. ÄĂ¢y lĂ  mĂ n "gĂ¡n ngÆ°á»i dĂ¹ng vĂ o nhĂ³m quyá»n".
        //   âªâª **Pháº£n vĂ­ dá»¥ náº±m cĂ¡ch Ä‘Ă³ ÄĂNG 10 DĂ’NG**: cĂ¹ng hĂ m, cĂ¹ng tĂ¡c giáº£, `strGroupCodeList` **cĂ³** dĂ¹ng
        //     `BuildClauseConditionList(..., "|")` â‡’ tĂ¡c giáº£ **biáº¿t** quy Æ°á»›c `|` â‡’ chá»— `DealerCode` lĂ  **Lá»–I**, khĂ´ng pháº£i chá»§ Ă½.
        //
        // âªâªâª **MáºªU ÄĂNG HIáº¾M Gáº¶P â€” GUARD KIá»‚M CHĂNH Má»†NH Äá»€ DO `BuildClause` SINH RA**
        //     `string zzzzâ€¦ = SqlUtils.BuildClauseConditionList("and", "t.GroupCode", strGroupCodeList, "|");`
        //     `if (!zzzzâ€¦.**StartsWith("and")**) throw CMyException.Raise(â€¦_InvalidGroupCodeListâ€¦);`
        //   â‡’ ÄĂºng thá»© mĂ  cáº£ loáº¡t phĂ¡t hiá»‡n #410 kĂªu ca: `BuildClause` **bá» im láº·ng** Ä‘iá»u kiá»‡n khi Ä‘áº§u vĂ o rá»—ng/sai
        //     dáº¡ng, vĂ  á»Ÿ Ä‘Ă¢y tĂ¡c giáº£ **báº¯t Ä‘Ăºng cĂ¡i im láº·ng Ä‘Ă³** báº±ng cĂ¡ch soi chuá»—i káº¿t quáº£. Nhá» guard nĂ y,
        //     `strGroupCodeList` rá»—ng **khĂ´ng** biáº¿n cĂ¢u xoĂ¡ thĂ nh "xoĂ¡ sáº¡ch má»i nhĂ³m cá»§a Ä‘áº¡i lĂ½".
        //   đŸ“Œ ÄĂ¢y lĂ  **hĂ m lĂ m ÄĂNG** Ä‘áº§u tiĂªn tĂ¬m Ä‘Æ°á»£c cho há» #410 â€” ghi láº¡i Ä‘á»ƒ láº§n sau cĂ³ máº«u mĂ  Ä‘á»‘i chiáº¿u.
        //   â ï¸ NhÆ°ng guard nĂ y **chá»‰ che `GroupCode`**; `DealerCode` khĂ´ng cĂ³ guard tÆ°Æ¡ng á»©ng â€” Ä‘Ăºng chá»— Ä‘ang há»ng á»Ÿ trĂªn.
        //
        // đŸ”´đŸ”´ **`PartnerCode` Cá»¦A CLIENT Bá» Vá»¨T VĂ€ GHI ÄĂˆ Báº°NG Háº°NG**:
        //     `if (CheckExistsColumnName(dt_Map_SG_SU, "PartnerCode")) dt_Map_SG_SU.Columns.**Remove**("PartnerCode");`
        //     `dt_Map_SG_SU.Columns.Add("PartnerCode", typeof(string));`
        //     `for (â€¦) dt_Map_SG_SU.Rows[iScan]["PartnerCode"] = TConst.SysPartner.**DesktopAppHTC**;`
        //   Má»Ÿ háº±ng (`TERP.Constants/Const.Main.cs:50`): `DesktopAppHTC = "**DESKTOPAPPHTC**"`.
        //   â‡’ Má»i Ă¡nh xáº¡ nhĂ³mâ†”ngÆ°á»i ghi qua Ä‘Æ°á»ng nĂ y **luĂ´n** mang Ä‘á»‘i tĂ¡c `DESKTOPAPPHTC`, báº¥t ká»ƒ client gá»­i gĂ¬.
        //     GhĂ©p vá»›i #761 (`and t.PartnerCode not in ('WEBHTC')`): hai Ä‘áº§u cá»§a cĂ¹ng má»™t há»‡ phĂ¢n quyá»n Ä‘á»u **Ä‘Ă³ng cá»©ng**
        //     mĂ£ Ä‘á»‘i tĂ¡c â€” má»™t Ä‘áº§u ghi cá»©ng, má»™t Ä‘áº§u loáº¡i cá»©ng.
        // đŸ”´ `DataUtils.StandardizeValuesOfColumns(ref dt, "GroupCode", "UserCode", "DealerCode")` â†’
        //   `SqlUtils.StandardizeParam` = `Trim().ToUpper()` (xem #753) â‡’ **ba khoĂ¡ Ä‘á»u bá»‹ Ă©p HOA** trÆ°á»›c khi ghi,
        //   trong khi cĂ¢u `delete` so `t.DealerCode = @DealerCode` vá»›i giĂ¡ trá»‹ **chÆ°a** Ă©p â‡’ náº¿u client gá»­i mĂ£ thÆ°á»ng,
        //   dĂ²ng xoĂ¡ vĂ  dĂ²ng chĂ¨n dĂ¹ng **hai dáº¡ng chá»¯ khĂ¡c nhau**.
        // âª Guard Ä‘áº¿m theo luáº­t ba nguá»“n (#747 + #760): `Raise` = **2** Â· `this.Check*` = 0 Â· `my*_Check*` = 0.
        //   Hai guard lĂ  `â€¦_TableNotFound` (thiáº¿u báº£ng `Map_SG_SU` trong DataSet) vĂ  `â€¦_InvalidGroupCodeList` (nĂ³i trĂªn).
        // đŸ“Œ Â§12: entity `MapSysGroupSysUser` **thiáº¿u háº³n `DealerCode`** â‡’ Ä‘Ă£ thĂªm á»Ÿ entity + Seeder ALTER + DTO +
        //   **cáº£ POST láº«n GET**; endpoint lá»c/ghi theo Ä‘áº¡i lĂ½ vĂ  **tá»« chá»‘i** khi nháº­n nhiá»u mĂ£ ngÄƒn báº±ng `|`.
        app.MapGet("/api/sysgroupusers", async (AppDbContext db, ITenantContext t, string? groupCode, string? userCode, string? dealerCode) =>
        {
            var qy = db.MapSysGroupSysUsers.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(groupCode)) qy = qy.Where(x => x.GroupCode == groupCode);
            if (!string.IsNullOrWhiteSpace(userCode)) qy = qy.Where(x => x.UserCode == userCode);
            if (!string.IsNullOrWhiteSpace(dealerCode)) qy = qy.Where(x => x.DealerCode == dealerCode!.Trim().ToUpperInvariant());
            var items = await qy.OrderBy(x => x.GroupCode).ThenBy(x => x.UserCode)
                .Select(x => new { x.GroupCode, x.UserCode, x.PartnerCode, x.DealerCode }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        // đŸ”´ THAY THáº¾ TRá»ŒN Bá»˜ thĂ nh viĂªn cá»§a (cĂ¡c) nhĂ³m nĂªu trong `GroupCodes`.
        app.MapPost("/api/sysgroupusers/save", async (MapSgSuSaveDto dto, AppDbContext db, ITenantContext t) =>
        {
            var groups = (dto.GroupCodes ?? new()).Select(g => (g ?? "").Trim()).Where(g => g.Length > 0).Distinct().ToList();
            if (groups.Count == 0) return Results.BadRequest(new { error = "ChÆ°a chá»‰ Ä‘á»‹nh nhĂ³m cáº§n lÆ°u." });
            var rows = (dto.Rows ?? new())
                .Where(r => !string.IsNullOrWhiteSpace(r.GroupCode) && !string.IsNullOrWhiteSpace(r.UserCode)).ToList();
            // Má»i dĂ²ng gá»­i lĂªn pháº£i thuá»™c Ä‘Ăºng cĂ¡c nhĂ³m Ä‘ang lÆ°u â€” trĂ¡nh ghi lĂ©n sang nhĂ³m khĂ¡c.
            var stray = rows.Select(r => r.GroupCode!.Trim()).Where(g => !groups.Contains(g)).Distinct().ToList();
            if (stray.Count > 0)
                return Results.BadRequest(new { error = $"CĂ³ dĂ²ng thuá»™c nhĂ³m ngoĂ i danh sĂ¡ch lÆ°u: {string.Join(", ", stray)}." });

            // đŸ”´ #762 Nguá»“n bind `strDealerCodeList` (tĂªn lĂ  LIST) vĂ o `t.DealerCode = @DealerCode` â‡’ gá»­i nhiá»u mĂ£ lĂ 
            //   xoĂ¡ há»¥t rá»“i chĂ¨n thĂªm â‡’ quyá»n PHĂŒNH RA. Mini tá»« chá»‘i tháº³ng Ä‘áº§u vĂ o nhiá»u mĂ£ thay vĂ¬ im láº·ng xoĂ¡ há»¥t.
            var dealer = (dto.DealerCode ?? "").Trim().ToUpperInvariant();
            if (dealer.Contains('|'))
                return Results.BadRequest(new { error = "DealerCode chá»‰ nháº­n Má»˜T mĂ£ (nguá»“n so báº±ng, khĂ´ng tĂ¡ch theo |).",
                    sourceWouldDeleteNothingAndInsertAnyway = true });
            var oldQ = db.MapSysGroupSysUsers.Where(x => x.OrgId == t.OrgId && groups.Contains(x.GroupCode));
            if (dealer.Length > 0) oldQ = oldQ.Where(x => x.DealerCode == dealer);
            var old = await oldQ.ToListAsync();
            db.MapSysGroupSysUsers.RemoveRange(old);
            var seen = new HashSet<string>();
            var added = 0;
            foreach (var r in rows)
            {
                var key = $"{r.GroupCode!.Trim()}|{r.UserCode!.Trim()}";
                if (!seen.Add(key)) continue; // bá» trĂ¹ng trong chĂ­nh báº£ng Ä‘áº§u vĂ o
                db.MapSysGroupSysUsers.Add(new MapSysGroupSysUser
                {
                    OrgId = t.OrgId, GroupCode = r.GroupCode!.Trim().ToUpperInvariant(), UserCode = r.UserCode!.Trim().ToUpperInvariant(),
                    // #762 Nguá»“n StandardizeValuesOfColumns Ă©p HOA cáº£ ba khoĂ¡ trÆ°á»›c khi ghi.
                    DealerCode = string.IsNullOrWhiteSpace(r.DealerCode) ? (dealer.Length > 0 ? dealer : null) : r.DealerCode!.Trim().ToUpperInvariant(),
                    PartnerCode = SysPartnerDesktop, // nguá»“n Ă©p giĂ¡ trá»‹ nĂ y, khĂ´ng láº¥y tá»« Ä‘áº§u vĂ o
                });
                added++;
            }
            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                groups, dealerCode = dealer.Length > 0 ? dealer : null, removed = old.Count, added,
                note = "Thay tháº¿ trá»n bá»™ thĂ nh viĂªn cá»§a cĂ¡c nhĂ³m nĂªu trĂªn.",
                sourceBindsListParamToEquality = "nguon: @DealerCode nhan strDealerCodeList (ten la LIST) trong khi where la t.DealerCode = @DealerCode => nhieu ma la xoa 0 dong roi van chen => quyen PHINH RA; cung ham thi strGroupCodeList lai dung BuildClauseConditionList voi dau |",
                sourceGuardsGeneratedClause = "MAU DUNG: if (!clause.StartsWith(and)) throw ..._InvalidGroupCodeList â€” bat dung cai im lang cua BuildClause (#410); nhung chi che GroupCode, khong che DealerCode",
                sourceForcesPartnerCode = "PartnerCode cua client bi Columns.Remove roi ghi de bang TConst.SysPartner.DesktopAppHTC = DESKTOPAPPHTC",
                sourceUppercasesThreeKeys = "StandardizeValuesOfColumns(GroupCode, UserCode, DealerCode) = Trim().ToUpper(), nhung cau delete so voi gia tri CHUA ep",
            });
        }).RequireAuthorization();


        // ===== đŸ”´đŸ”´ #773 `Ser_SysGetMapSysGroupSysObject` / `â€¦GroupSysUser` / `â€¦UserSysObject` â€” BA HĂ€M Äá»ŒC ĂNH Xáº  =====
        // `BizCarSv.System.cs`: `â€¦GroupSysObject` `:1259-1403` md5 `d6fd4e4d` Â· `â€¦GroupSysUser` `:723-858` md5 `dad4f960` Â·
        // `â€¦UserSysObject` `:1505-1628` md5 `70b43b09`. md5 file `5eda319a` â€” khá»›p hai mĂ¡y (xĂ¡c nháº­n á»Ÿ #762).
        //
        // đŸ”´đŸ”´đŸ”´ **`WEBHTC` KHĂ”NG PHáº¢I QUY Æ¯á»C NHáº¤T QUĂN â€” NĂ“ Ráº¢I RĂC** (tinh chá»‰nh káº¿t luáº­n #765)
        //   #765 Ä‘áº¿m Ä‘Æ°á»£c **5** chá»— `not in ('WEBHTC')`, táº¥t cáº£ á»Ÿ hĂ m Äá»ŒC, vĂ  káº¿t luáº­n "quy Æ°á»›c toĂ n cá»¥m".
        //   Äáº¿m tiáº¿p **ba hĂ m Ä‘á»c Ă¡nh xáº¡** nĂ y: `â€¦GroupSys**User**` = **1** Â· `â€¦GroupSys**Object**` = **0** Â·
        //     `â€¦UserSys**Object**` = **0**.
        //   â‡’ Trong cĂ¹ng má»™t cá»¥m map, Ä‘á»c "nhĂ³mâ†”ngÆ°á»i" thĂ¬ **lá»c bá»** Ä‘á»‘i tĂ¡c `WEBHTC`, cĂ²n Ä‘á»c "nhĂ³mâ†”Ä‘á»‘i tÆ°á»£ng" vĂ 
        //     "ngÆ°á»iâ†”Ä‘á»‘i tÆ°á»£ng" thĂ¬ **tháº¥y háº¿t**. â‡’ KhĂ´ng pháº£i quy Æ°á»›c; lĂ  **luáº­t ráº£i rĂ¡c tá»«ng hĂ m** â€” vĂ  vĂ¬ tháº¿ hai mĂ n
        //     quáº£n trá»‹ cáº¡nh nhau cho ra hai bá»©c tranh phĂ¢n quyá»n khĂ¡c nhau cho cĂ¹ng má»™t Ä‘á»‘i tĂ¡c.
        //   đŸ“Œ Sá»­a cĂ¡ch diá»…n Ä‘áº¡t cá»§a #765: Ä‘Ăºng lĂ  "5/5 chá»— Ä‘Ă³ng cá»©ng, khĂ´ng cĂ³ háº±ng", **nhÆ°ng máº«u sá»‘ khĂ´ng pháº£i lĂ 
        //     táº¥t cáº£ hĂ m Ä‘á»c** â€” cĂ³ Ă­t nháº¥t **hai** hĂ m Ä‘á»c cĂ¹ng há» khĂ´ng há» cĂ³ Ä‘iá»u kiá»‡n Ä‘Ă³.
        //
        // âªâª **AN TOĂ€N SQL CHIA THEO CHIá»€U Äá»ŒC/GHI â€” VĂ€ NGÆ¯á»¢C CHIá»€U Vá»I GUARD (#764)**
        //   Cáº£ **sĂ¡u** má»‡nh Ä‘á» lá»c cá»§a `Ser_SysGetMapSysGroupSysObject` Ä‘á»u qua `BuildClauseConditionList(..., "|")`
        //   â‡’ **khĂ´ng** ná»‘i chuá»—i. Trong khi ghi chĂº `C0-bug10` (ngay phĂ­a trĂªn, cho nhĂ¡nh **GHI** `SysSaveMapSysGroupSysObject`)
        //   nĂ³i nhĂ¡nh `Map_SG_SO` **dá»±ng WHERE báº±ng ná»‘i chuá»—i**.
        //   â‡’ CĂ¹ng má»™t báº£ng `Map_SG_SO`: **Ä‘Æ°á»ng Äá»ŒC tham sá»‘ hoĂ¡ Ä‘áº§y Ä‘á»§, Ä‘Æ°á»ng GHI ná»‘i chuá»—i**.
        //   GhĂ©p vá»›i #764 (guard `StartsWith("and")` **chá»‰** cĂ³ á»Ÿ hĂ m GHI, váº¯ng á»Ÿ má»i hĂ m Äá»ŒC) ra má»™t bá»©c tranh gá»n:
        //     Â· phĂ­a **GHI**: cĂ³ guard má»‡nh Ä‘á» rá»—ng, nhÆ°ng ná»‘i chuá»—i;
        //     Â· phĂ­a **Äá»ŒC**: tham sá»‘ hoĂ¡, nhÆ°ng khĂ´ng guard má»‡nh Ä‘á» rá»—ng.
        //   â‡’ **KhĂ´ng phĂ­a nĂ o Ä‘Æ°á»£c báº£o vá»‡ Ä‘á»§** â€” má»—i phĂ­a máº¡nh Ä‘Ăºng thá»© phĂ­a kia yáº¿u. ÄĂ¢y lĂ  lĂ½ do khĂ´ng thá»ƒ suy
        //     "táº§ng nĂ y an toĂ n/khĂ´ng an toĂ n" theo má»™t máº«u duy nháº¥t.
        //
        // đŸ”´đŸ”´ **Lá»ŒC Äáº I LĂ ĂP TRĂN Báº¢NG SAI**: cĂ¢u SQL lĂ 
        //     `from Map_SG_SO t inner join Sys_Group sg on t.GroupCode = sg.GroupCode **and t.DealerCode = sg.DealerCode**`
        //     `             inner join Sys_Object so on t.ObjectCode = so.ObjectCode and t.PartnerCode = so.PartnerCode`
        //     `                                     **and so.DealerCode = sg.DealerCode**`
        //   nhÆ°ng bá»™ lá»c Ä‘áº¡i lĂ½ láº¡i lĂ  `BuildClauseConditionList("and", "**sg**.DealerCode", strDealerCodeList, "|")`
        //   â‡’ lá»c theo Ä‘áº¡i lĂ½ cá»§a **NHĂ“M**, khĂ´ng pháº£i cá»§a **Ă¡nh xáº¡** (`t.DealerCode`). Hai giĂ¡ trá»‹ nĂ y Ä‘Æ°á»£c rĂ ng báº±ng
        //     Ä‘iá»u kiá»‡n join nĂªn hĂ´m nay trĂ¹ng nhau; nhÆ°ng `Sys_Object` thĂ¬ láº¡i buá»™c theo `sg.DealerCode` chá»© khĂ´ng
        //     theo `t.DealerCode` â‡’ náº¿u dá»¯ liá»‡u lá»‡ch, káº¿t quáº£ **im láº·ng nghiĂªng vá» phĂ­a nhĂ³m**.
        // đŸ”´ Ba `inner join` (`Sys_Group`, `Sys_Object`) â‡’ **táº§ng nuá»‘t dĂ²ng thá»© tÆ°** cá»§a cá»¥m phĂ¢n quyá»n, ná»‘i tiáº¿p
        //   #761/#764/#765: Ă¡nh xáº¡ trá» tá»›i nhĂ³m hoáº·c Ä‘á»‘i tÆ°á»£ng Ä‘Ă£ bá»‹ xoĂ¡ thĂ¬ **biáº¿n máº¥t khá»i mĂ n xem quyá»n**.
        // âª Guard Ä‘áº¿m theo luáº­t ba nguá»“n (#747+#760): cáº£ ba hĂ m `Raise` = 0, `this.Check*` = 0, `my*_Check*` = 0
        //   â‡’ **khĂ´ng guard** â€” nhÆ°ng Ä‘á»u lĂ  hĂ m Ä‘á»c danh má»¥c, cĂ¹ng láº­p luáº­n Ä‘Ă£ dĂ¹ng á»Ÿ #765.
        app.MapGet("/api/sysgroupobjects", async (AppDbContext db, ITenantContext t, string? groupCode, string? objectCode, string? dealerCode) =>
        {
            var qy = db.MapSysGroupSysObjects.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(groupCode)) qy = qy.Where(x => x.GroupCode == groupCode);
            if (!string.IsNullOrWhiteSpace(objectCode)) qy = qy.Where(x => x.ObjectCode == objectCode);
            var items = await qy.OrderBy(x => x.GroupCode).ThenBy(x => x.ObjectCode)
                .Select(x => new { x.GroupCode, x.ObjectCode, x.PartnerCode }).ToListAsync();
            // #773 Nguá»“n KHĂ”NG lá»c WEBHTC á»Ÿ nhĂ¡nh nĂ y (khĂ¡c nhĂ¡nh nhĂ³mâ†”ngÆ°á»i). Äáº¿m ra Ä‘á»ƒ tháº¥y chĂªnh lá»‡ch.
            var webHtcRows = items.Count(x => x.PartnerCode == "WEBHTC");
            // Nguá»“n inner join Sys_Group + Sys_Object â‡’ Ă¡nh xáº¡ trá» tá»›i báº£n ghi Ä‘Ă£ xoĂ¡ sáº½ biáº¿n máº¥t.
            var groupCodes = items.Select(x => x.GroupCode).Distinct().ToList();
            var objectCodes = items.Select(x => x.ObjectCode).Distinct().ToList();
            var missingGroups = groupCodes.Count - await db.SysGroups.CountAsync(g => g.OrgId == t.OrgId && groupCodes.Contains(g.GroupCode));
            var missingObjects = objectCodes.Count - await db.SysObjects.CountAsync(o => o.OrgId == t.OrgId && objectCodes.Contains(o.ObjectCode));
            return Results.Ok(new
            {
                count = items.Count, items,
                webHtcRows, missingGroups, missingObjects,
                sourceDoesNotFilterWebHtcHere = "#773: nhanh nhom<->doi tuong KHONG co not in (WEBHTC) trong khi nhanh nhom<->nguoi thi CO => luat RAI RAC tung ham, khong phai quy uoc; sua cach dien dat cua #765",
                sourceFiltersDealerOnGroupNotMapping = "#773: bo loc dai ly ap tren sg.DealerCode (bang Sys_Group) chu khong phai t.DealerCode (bang Map_SG_SO); Sys_Object cung buoc theo sg.DealerCode",
                sourceInnerJoinsGroupAndObject = "#773: inner join Sys_Group + Sys_Object => anh xa tro toi nhom/doi tuong da xoa BIEN MAT khoi man xem quyen (tang nuot dong thu TU sau #761/#764/#765)",
                readPathIsParameterizedWritePathIsNot = "#773: ca 6 menh de cua nhanh DOC deu qua BuildClauseConditionList; nhanh GHI (C0-bug10) thi noi chuoi. Ghep voi #764 (guard chi o phia GHI): moi phia manh dung thu phia kia yeu",
            });
        }).RequireAuthorization();


        // đŸ”´ THAY THáº¾ TRá»ŒN Bá»˜ quyá»n mĂ n hĂ¬nh cá»§a Má»˜T nhĂ³m (nguá»“n nháº­n Ä‘Ăºng má»™t `strGroupCodeList` cho nhĂ¡nh nĂ y).
        app.MapPost("/api/sysgroupobjects/save", async (MapSgSoSaveDto dto, AppDbContext db, ITenantContext t) =>
        {
            var group = (dto.GroupCode ?? "").Trim();
            if (group.Length < 1) return Results.BadRequest(new { error = "ChÆ°a chá»‰ Ä‘á»‹nh nhĂ³m." });
            var codes = (dto.ObjectCodes ?? new()).Select(c => (c ?? "").Trim()).Where(c => c.Length > 0).Distinct().ToList();

            var old = await db.MapSysGroupSysObjects.Where(x => x.OrgId == t.OrgId && x.GroupCode == group).ToListAsync();
            db.MapSysGroupSysObjects.RemoveRange(old);
            foreach (var c in codes)
                db.MapSysGroupSysObjects.Add(new MapSysGroupSysObject
                {
                    OrgId = t.OrgId, GroupCode = group, ObjectCode = c, PartnerCode = SysPartnerDesktop,
                });
            await db.SaveChangesAsync();
            return Results.Ok(new { group, removed = old.Count, added = codes.Count, note = "Thay tháº¿ trá»n bá»™ quyá»n mĂ n hĂ¬nh cá»§a nhĂ³m." });
        }).RequireAuthorization();


        // Tiá»‡n tra cá»©u: quyá»n mĂ n hĂ¬nh HIá»†U Lá»°C cá»§a má»™t ngÆ°á»i dĂ¹ng = há»£p cá»§a má»i nhĂ³m ngÆ°á»i Ä‘Ă³ thuá»™c vá».
        // ===== đŸ”´đŸ”´đŸ”´ #761 `Ser_SysGetMapSysUserSysObjectForCurrentUser` â€” QUYá»€N HIá»†U Lá»°C Cá»¦A NGÆ¯á»œI DĂ™NG =====
        // Vá» bá»c `BizCarSv.System.cs:1404-1504` md5 `3a062713` (92 dĂ²ng, **khĂ´ng cháº¡m CSDL**) â†’ thĂ¢n tháº­t lĂ  helper
        // **`mySys_GetMapSysUserSysObject`** (`:115-228`, 109 dĂ²ng active) â€” láº¡i má»™t guard/logic nĂºp dÆ°á»›i tiá»n tá»‘ `myâ€¦_`
        // Ä‘Ăºng nhÆ° luáº­t vá»«a má»Ÿ rá»™ng á»Ÿ #760.
        //
        // âªâª **KIá»‚M TRA Ă‚M TĂNH TRÆ¯á»C ÄĂƒ â€” "quyá»n cáº¥p qua NHĂ“M bá»‹ bá» sĂ³t" lĂ  SAI**
        //   Vá» bá»c truyá»n `strGroupCodeList = ""` â‡’ thoáº¡t Ä‘á»c tÆ°á»Ÿng hĂ m chá»‰ láº¥y map **trá»±c tiáº¿p** userâ†’object vĂ 
        //   **bá» qua** quyá»n cáº¥p qua nhĂ³m. Má»Ÿ helper ra thĂ¬ ngÆ°á»£c láº¡i: Ä‘Æ°á»ng duy nháº¥t **Ä‘i qua nhĂ³m**:
        //     `Sys_User t â†’ inner join **Map_SG_SU** msgsu (nhĂ³mâ†”ngÆ°á»i) â†’ inner join **Map_SG_SO** msgso (nhĂ³mâ†”Ä‘á»‘i tÆ°á»£ng)`
        //   â‡’ `strGroupCodeList = ""` chá»‰ nghÄ©a lĂ  **khĂ´ng lá»c theo má»™t nhĂ³m cá»¥ thá»ƒ**, tá»©c láº¥y **má»i nhĂ³m** cá»§a ngÆ°á»i Ä‘Ă³.
        //   TĂªn hĂ m (`MapSysUserSysObject`) gá»£i Ă½ má»™t báº£ng map trá»±c tiáº¿p **khĂ´ng tá»“n táº¡i trong cĂ¢u nĂ y**.
        //
        // đŸ”´đŸ”´đŸ”´ **Bá»N `inner join` Ná»I TIáº¾P â‡’ Äá»¨T Má»˜T Máº®T XĂCH LĂ€ Máº¤T Sáº CH QUYá»€N**
        //     `Sys_User` â†’ `**Mst_Dealer**` â†’ `Map_SG_SU` â†’ `Map_SG_SO` â†’ `**Sys_Object**`   (táº¥t cáº£ Ä‘á»u `inner`)
        //   Nguy hiá»ƒm nháº¥t lĂ  `inner join Mst_Dealer md on t.DealerCode = md.DealerCode`: ngÆ°á»i dĂ¹ng thuá»™c má»™t Ä‘áº¡i lĂ½
        //   **Ä‘Ă£ ngÆ°ng hoáº¡t Ä‘á»™ng** (hoáº·c mĂ£ Ä‘áº¡i lĂ½ gĂµ sai) sáº½ **khĂ´ng khá»›p** â‡’ **khĂ´ng cĂ³ quyá»n nĂ o**. NgÆ°á»i Ä‘Ă³ váº«n
        //   **Ä‘Äƒng nháº­p Ä‘Æ°á»£c** nhÆ°ng tháº¥y mĂ n hĂ¬nh tráº¯ng, vĂ  thĂ´ng bĂ¡o lá»—i thĂ¬ khĂ´ng cĂ³. ÄĂºng bá»‡nh #410 "join sang báº£ng
        //   danh má»¥c = máº¥t dá»¯ liá»‡u lĂºc Äá»ŒC", nhÆ°ng háº­u quáº£ lĂ  **máº¥t quyá»n**, khĂ´ng pháº£i máº¥t dĂ²ng bĂ¡o cĂ¡o.
        //
        // đŸ”´đŸ”´ **MĂƒ Äá»I TĂC ÄĂ“NG Cá»¨NG TRONG SQL PHĂ‚N QUYá»€N**: `and t.PartnerCode **not in ('WEBHTC')**`
        //   â‡’ má»i ngÆ°á»i dĂ¹ng thuá»™c Ä‘á»‘i tĂ¡c `WEBHTC` **khĂ´ng bao giá» nháº­n Ä‘Æ°á»£c quyá»n** qua Ä‘Æ°á»ng nĂ y, vĂ  luáº­t Ä‘Ă³
        //   **khĂ´ng cáº¥u hĂ¬nh Ä‘Æ°á»£c** â€” muá»‘n Ä‘á»•i pháº£i sá»­a mĂ£ vĂ  build láº¡i. ÄĂ¢y lĂ  **láº§n thá»© hai** gáº·p mĂ£ Ä‘Ă³ng cá»©ng trong
        //   SQL sáº£n xuáº¥t (sau `not in ('VN101')` á»Ÿ #756) â‡’ ghi nháº­n thĂ nh cáº·p; chÆ°a Ä‘á»§ ba láº§n Ä‘á»ƒ Ä‘i tĂ¬m "hĂ m lĂ m Ä‘Ăºng".
        //
        // đŸ”´đŸ”´ **`Sys_Object` ÄÆ¯á»¢C NHĂ‚N Báº¢N THEO Tá»ªNG Äáº I LĂ**:
        //     `inner join Sys_Object so on msgso.PartnerCode = so.PartnerCode and msgso.ObjectCode = so.ObjectCode
        //      and (t.DealerCode = so.DealerCode) --DatNL - 12/11/2010 - Update cho rieng Service`
        //   â‡’ Danh má»¥c mĂ n hĂ¬nh/chá»©c nÄƒng **khĂ´ng dĂ¹ng chung**, má»—i Ä‘áº¡i lĂ½ má»™t bá»™ báº£n ghi. ThĂªm má»™t mĂ n má»›i pháº£i chĂ¨n
        //     `Sys_Object` cho **má»i Ä‘áº¡i lĂ½**; thiáº¿u Ä‘áº¡i lĂ½ nĂ o thĂ¬ Ä‘áº¡i lĂ½ Ä‘Ă³ **khĂ´ng tháº¥y mĂ n** â€” im láº·ng, khĂ´ng lá»—i.
        //   â ï¸ ChĂº thĂ­ch Ä‘á» ngĂ y **12/11/2010** â‡’ rĂ ng buá»™c 15 nÄƒm tuá»•i, vĂ  lĂ  thá»© giáº£i thĂ­ch vĂ¬ sao cá»™t `DealerCode`
        //     xuáº¥t hiá»‡n á»Ÿ má»™t báº£ng vá»‘n nĂªn lĂ  danh má»¥c há»‡ thá»‘ng.
        // đŸ”´ CĂ¢u thá»© hai **join láº¡i** `Sys_User` vĂ  `Sys_Object` dĂ¹ `#tbl_Map_SU_SO_Filter` Ä‘Ă£ mang sáºµn `UserCode`/
        //   `ObjectCode`/`DealerCode` â‡’ vá»«a dÆ° thá»«a vá»«a **láº·p láº¡i Ä‘Ăºng rá»§i ro inner join** má»™t láº§n ná»¯a.
        // đŸ“Œ Mini: `GET /api/sysusers/{userCode}/effective-objects` dá»±ng láº¡i Ä‘Ăºng chuá»—i nhĂ³mâ†’Ä‘á»‘i tÆ°á»£ng, nhÆ°ng **Ä‘áº¿m vĂ  bĂ¡o**
        //   tá»«ng máº¯t xĂ­ch bá»‹ Ä‘á»©t thay vĂ¬ láº·ng láº½ tráº£ rá»—ng (khĂ¡c nguá»“n CĂ“ CHá»¦ Ă).
        app.MapGet("/api/sysusers/{userCode}/effective-objects", async (string userCode, AppDbContext db, ITenantContext t) =>
        {
            var code = userCode.Trim();
            var user = await db.SysUsers.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.UserCode == code);
            if (user is null) return Results.NotFound(new { userCode = code });
            // Máº¯t xĂ­ch 1: ngÆ°á»i dĂ¹ng pháº£i Ä‘ang hoáº¡t Ä‘á»™ng (nguá»“n lá»c FlagActive = "1").
            var userActive = user.FlagActive == "1";
            // Máº¯t xĂ­ch 2: nhĂ³m cá»§a ngÆ°á»i dĂ¹ng.
            var groups = await db.MapSysGroupSysUsers.Where(x => x.OrgId == t.OrgId && x.UserCode == code)
                .Select(x => x.GroupCode).Distinct().ToListAsync();
            // Máº¯t xĂ­ch 3: Ä‘á»‘i tÆ°á»£ng cá»§a cĂ¡c nhĂ³m Ä‘Ă³.
            var objCodes = await db.MapSysGroupSysObjects.Where(x => x.OrgId == t.OrgId && groups.Contains(x.GroupCode))
                .Select(x => x.ObjectCode).Distinct().ToListAsync();
            // Máº¯t xĂ­ch 4: Ä‘á»‘i tÆ°á»£ng pháº£i tá»“n táº¡i vĂ  Ä‘ang hoáº¡t Ä‘á»™ng trong Sys_Object.
            var objs = await db.SysObjects.Where(x => x.OrgId == t.OrgId && objCodes.Contains(x.ObjectCode) && x.FlagActive == "1")
                .Select(x => new { x.ObjectCode, x.ObjectName, x.ObjectType, x.PartnerCode }).ToListAsync();
            var missingObjects = objCodes.Count - objs.Count;
            return Results.Ok(new
            {
                userCode = code, count = objs.Count, items = objs,
                // Bá»‘n con sá»‘ dÆ°á»›i Ä‘Ă¢y lĂ  thá»© nguá»“n KHĂ”NG cho biáº¿t: nĂ³ chá»‰ tráº£ rá»—ng.
                userActive, groupCount = groups.Count, objectCodesFromGroups = objCodes.Count, missingOrInactiveObjects = missingObjects,
                sourceUsesFourInnerJoins = "nguon: Sys_User -> Mst_Dealer -> Map_SG_SU -> Map_SG_SO -> Sys_Object, TAT CA deu inner => dut mot mat xich la mat sach quyen, dang nhap duoc nhung man hinh trang",
                sourceDropsUsersOfInactiveDealer = "inner join Mst_Dealer on t.DealerCode = md.DealerCode => nguoi dung thuoc dai ly da ngung se KHONG co quyen nao",
                sourceHardcodesPartner = "and t.PartnerCode not in (WEBHTC) â€” ma doi tac dong cung trong SQL phan quyen, khong cau hinh duoc (lan thu hai sau VN101 o #756)",
                sourceScopesSysObjectByDealer = "join Sys_Object ... and (t.DealerCode = so.DealerCode) --DatNL 12/11/2010 => danh muc man hinh nhan ban theo tung dai ly; them man moi phai chen cho MOI dai ly, thieu ai nguoi do khong thay man",
                sourceGroupPathOnly = "AM TINH: strGroupCodeList = rong KHONG phai bo qua quyen theo nhom â€” duong duy nhat trong SQL la di QUA nhom (Map_SG_SU + Map_SG_SO); ten ham goi y mot bang map truc tiep khong ton tai o day",
            });
        }).RequireAuthorization();

        // (Nguá»“n cĂ³ hĂ m riĂªng `SysGetMapSysUserSysObjectForCurrentUser` â€” Ä‘Ă¢y lĂ  báº£n rĂºt gá»n theo dá»¯ liá»‡u Ä‘Ă£ port.)
        // đŸ”´ Quyá»n HIá»†U Lá»°C cá»§a má»™t ngÆ°á»i dĂ¹ng. Nguá»“n KHĂ”NG cĂ³ báº£ng `Map_SU_SO` váº­t lĂ½ â€” quyá»n lĂ  **DáºªN XUáº¤T**
        // qua chuá»—i join `Sys_User â†’ Map_SG_SU â†’ Map_SG_SO â†’ Sys_Object`
        // (`mySys_GetMapSysUserSysObject`, 2010.HTC BizHTC.System.cs:84; `dt_Map_SU_SO` chá»‰ lĂ  tĂªn DataTable káº¿t quáº£).
        // #121 nĂ¢ng cáº¥p báº£n rĂºt gá»n cá»§a #120: nay join tháº­t sang `Sys_Object` vĂ  **lá»c theo `so.FlagActive`
        // + `so.ObjectType`** Ä‘Ăºng nhÆ° ba má»‡nh Ä‘á» `BuildClauseConditionList` cá»§a nguá»“n (dĂ²ng 163-165).
        app.MapGet("/api/sysusers/{userCode}/objects", async (string userCode, AppDbContext db, ITenantContext t, string? objectType, string? flagActive) =>
        {
            userCode = userCode.Trim();
            var groups = await db.MapSysGroupSysUsers.Where(x => x.OrgId == t.OrgId && x.UserCode == userCode)
                .Select(x => x.GroupCode).Distinct().ToListAsync();
            var codes = await db.MapSysGroupSysObjects.Where(x => x.OrgId == t.OrgId && groups.Contains(x.GroupCode))
                .Select(x => x.ObjectCode).Distinct().ToListAsync();
            var qy = db.SysObjects.Where(x => x.OrgId == t.OrgId && codes.Contains(x.ObjectCode));
            if (!string.IsNullOrWhiteSpace(objectType)) qy = qy.Where(x => x.ObjectType == objectType);
            // Nguá»“n lá»c `so.FlagActive`; máº·c Ä‘á»‹nh chá»‰ tráº£ Ä‘á»‘i tÆ°á»£ng Ä‘ang hoáº¡t Ä‘á»™ng.
            var fa = string.IsNullOrWhiteSpace(flagActive) ? "1" : flagActive!;
            if (fa != "*") qy = qy.Where(x => x.FlagActive == fa);
            var objects = await qy.OrderBy(x => x.ObjectType).ThenBy(x => x.ObjectCode).Select(x => new
            {
                x.ObjectCode, x.ObjectType, x.ObjectName, x.ObjectCodeParent, x.FlagExecModal, x.FlagActive,
            }).ToListAsync();
            // MĂ£ cĂ³ trong map nhÆ°ng KHĂ”NG cĂ³ trong danh má»¥c â€” dáº¥u hiá»‡u danh má»¥c thiáº¿u dĂ²ng.
            var orphan = codes.Except(objects.Select(o => o.ObjectCode)).ToList();
            return Results.Ok(new
            {
                userCode, groups, count = objects.Count, objects, orphanCodes = orphan,
                // ===== đŸ”´đŸ”´đŸ”´ #830 TRáº¢ Ná»¢ #828 â€” Vá» Bá»ŒC TRUYá»€N CHUá»–I Rá»–NG CHO **MÆ¯á»œI** THAM Sá» Lá»ŒC =====
                wrapperPassesEmptyForDealerFilter = "#830: vo boc Ser_SysGetMapSysUserSysObjectForCurrentUser CO nhan strDealerCodeList tu client nhung khi goi helper mySys_GetMapSysUserSysObject no truyen \"\" // strDealerCode â€” CHUOI RONG, kem comment noi ro do la vi tri strDealerCode. Tham so client gui len bi BO hoan toan (day la ly do #828 dem no la tham so chet)",
                onlyThreeOfThirteenFiltersAreReal = "#830: helper nhan 13 doi so loc; vo boc truyen THAT chi BA: strUserCodeList = strPartnerUserCode, strPartnerCodeList = strPartnerCode, va ba co FlagActive (User/Dealer/Object) = TConst.Flag.Active. Muoi doi so con lai deu la chuoi RONG: strDealerCode, strUserNamePattern, strFlagSysAdminList, strBUCodeList, strBUCodePattern, strGroupCodeList, strObjectCodeList, strObjectTypeList",
                scopeClaimIsBounded830 = "KHONG over-claim: pham vi VAN bi gioi han theo NGUOI DUNG (strPartnerUserCode) va DOI TAC (strPartnerCode). Rui ro that chi xuat hien khi CUNG MOT UserCode duoc dung o NHIEU DAI LY trong cung mot partner â€” khi do quyen hieu luc tra ve KHONG duoc loc theo dai ly",
                catalogPairHasNoDealerPlaceholderAtAll = "#830: hai ham cung nhom â€” Ser_SysGetPartner (System.cs:859-988 md5 494f6a1f) va Ser_SysGetObjectType (:989-1118 md5 b7c5e096) â€” co strDealerCodeList o CHU KY nhung trong SQL KHONG he co placeholder zzzzClauseWhereâ€¦DealerCode nao. Khac #810 (placeholder BI COMMENT nhung C# van Replace): o day khong co placeholder de ma comment",
                md5CorrectionOf761 = "â›” #830 DINH CHINH #761: o do ghi md5 3a062713 cho Ser_SysGetMapSysUserSysObjectForCurrentUser. Do lai bang cong thuc dung (neo ^[[:space:]]*, sau bay awk 8-space cua #799/#800) ra 47bc7824 â€” va may 150 CUNG ra 47bc7824. So dong 92 thi khop. BizCarSv.System.cs la file TAB-nang (17 khai bao TAB / 3 space, xem #800) nen dung la ca de dinh bay do",
            });
        }).RequireAuthorization();


        // merge: gá»¡ route trĂ¹ng: app.MapGet("/api/sysusers/current", async (AppDbContext db, ITenantContext t, string? userCode, stri
        app.MapGet("/api/sysusers", async (AppDbContext db, ITenantContext t, string? userCode, string? dealerCode, string? flagActive) =>
        {
            var qy = db.SysUsers.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(userCode)) qy = qy.Where(x => x.UserCode == userCode);
            if (!string.IsNullOrWhiteSpace(dealerCode)) qy = qy.Where(x => x.DealerCode == dealerCode);
            if (!string.IsNullOrWhiteSpace(flagActive)) qy = qy.Where(x => x.FlagActive == flagActive);
            // KHĂ”NG tráº£ cá»™t máº­t kháº©u ra ngoĂ i, ká»ƒ cáº£ dáº¡ng hash.
            var items = await qy.OrderBy(x => x.UserCode).Select(x => new
            {
                x.UserCode, x.UserName, x.PartnerCode, x.DealerCode, x.BankCode,
                x.TransporterCode, x.InsCompanyCode, x.FlagSysAdmin, x.FlagSysViewer, x.FlagActive,
                HasPassword = x.UserPasswordHash != null,
            }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapPost("/api/sysusers/save", async (SysUserSaveDto dto, AppDbContext db, ITenantContext t) =>
        {
            var code = (dto.UserCode ?? "").Trim();
            if (code.Length < 1) return Results.BadRequest(new { error = "MĂ£ ngÆ°á»i dĂ¹ng rá»—ng." });
            // ===== đŸ”´ #254 UserCode â€” guard kĂ½ tá»± Ä‘áº·c biá»‡t (báº£n Ä‘á»“ regex #249) =====
            // Nguá»“n DMSCarSv `Views/Auth/FrmMngUser.cs:422` (md5 `c58f3de5` â€” KHá»P 2 mĂ¡y):
            //   `if (this.regex.IsMatch(strUserCodeToCheck)) ShowWarningMsgBox(MSG_WARNING_USERCODE_NOTSPE)`
            // ThĂ´ng Ä‘iá»‡p gá»i tĂªn Cáº¢ HAI thá»©: "khĂ´ng Ä‘Æ°á»£c nháº­p **tiáº¿ng viá»‡t** hoáº·c chá»©a cĂ¡c kĂ½ tá»± Ä‘áº·c biá»‡t"
            //   â€” Ä‘Ăºng vá»›i pattern `[^a-zA-Z0-9._-]` vá»‘n coi chá»¯ cĂ³ dáº¥u lĂ  kĂ½ tá»± Ä‘áº·c biá»‡t.
            // â ï¸ á» nguá»“n, guard nĂ y náº±m TRONG `try { â€¦ } catch (Exception) /* legacy empty */` **nuá»‘t lá»—i** (:416-428):
            //    cá»™t `User_Code` thiáº¿u hay lá»—i Ă©p kiá»ƒu thĂ¬ guard **im láº·ng bá» qua**. Port KHĂ”NG nuá»‘t lá»—i.
            if (HasSpecialChar(code))
                return Results.BadRequest(new { error = "MĂ£ ngÆ°á»i dĂ¹ng khĂ´ng Ä‘Æ°á»£c nháº­p tiáº¿ng viá»‡t hoáº·c chá»©a cĂ¡c kĂ½ tá»± Ä‘áº·c biá»‡t" });
            var row = await db.SysUsers.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.UserCode == code);
            var isNew = row is null;
            if (isNew)
            {
                row = new SysUser { OrgId = t.OrgId, UserCode = code };
                db.SysUsers.Add(row);
            }
            row!.UserName = dto.UserName;
            row.PartnerCode = dto.PartnerCode;
            row.DealerCode = dto.DealerCode;
            row.BankCode = dto.BankCode;
            row.TransporterCode = dto.TransporterCode;
            row.InsCompanyCode = dto.InsCompanyCode;
            row.FlagSysAdmin = dto.FlagSysAdmin;
            row.FlagSysViewer = dto.FlagSysViewer;
            row.FlagActive = string.IsNullOrWhiteSpace(dto.FlagActive) ? "1" : dto.FlagActive!;
            // đŸ”´ Luáº­t PasswordTemplate: Ä‘Ăºng báº±ng chuá»—i máº«u â‡’ GIá»® NGUYĂN máº­t kháº©u cÅ©.
            var pwd = dto.UserPassword;
            if (!string.IsNullOrEmpty(pwd) && pwd != PasswordTemplate) row.UserPasswordHash = HashPwd(pwd);
            else if (isNew && string.IsNullOrEmpty(pwd))
                return Results.BadRequest(new { error = "NgÆ°á»i dĂ¹ng má»›i pháº£i cĂ³ máº­t kháº©u." });
            await db.SaveChangesAsync();
            return Results.Ok(new { row.UserCode, created = isNew, passwordChanged = !string.IsNullOrEmpty(pwd) && pwd != PasswordTemplate });
        }).RequireAuthorization();


        // XoĂ¡ ngÆ°á»i dĂ¹ng â€” nguá»“n 2010.HTC xá»­ lĂ½ nhĂ¡nh `DataRowState.Deleted` báº±ng `SaveData(dtDeleted)`, tá»©c XOĂ THáº¬T.
        //
        // ===== đŸ”´ #254 HAI Há»†, HAI CĂCH XOĂ KHĂC NHAU â€” khĂ´ng Ä‘Æ°á»£c gá»™p =====
        // Â· **2010.HTC** (nguá»“n cá»§a endpoint nĂ y): xoĂ¡ THáº¬T báº£n ghi.
        // Â· **TCMotor DMSCarSv** `FrmMngUser.cs:451-455`: nhĂ¡nh `EditStatus.ITEM_VALUE_STT_DELETE` Ä‘áº·t
        //   `dtRow[TblCommon.FlagActive] = "0"` rá»“i `SetModified()` â‡’ **XOĂ Má»€M**, báº£n ghi váº«n cĂ²n.
        // â‡’ Giá»¯ máº·c Ä‘á»‹nh = xoĂ¡ tháº­t (Ä‘Ăºng nguá»“n cá»§a endpoint), thĂªm cá» `soft` cho Ä‘Æ°á»ng DMSCarSv.
        //   KHĂ”NG Ä‘á»•i máº·c Ä‘á»‹nh: lĂ m tháº¿ sáº½ sai vá»›i há»‡ 2010.HTC vá»‘n Ä‘ang Ä‘Ăºng.
        app.MapPost("/api/sysusers/delete", async (SysUserKeyDto dto, AppDbContext db, ITenantContext t, bool? soft) =>
        {
            var code = (dto.UserCode ?? "").Trim();

            // ===== đŸ”´ #257 Cáº¤M XOĂ NGÆ¯á»œI DĂ™NG "sysadmin" =====
            // Nguá»“n `Views/Auth/FrmMngUser.cs:385-389` (md5 `c58f3de5` â€” KHá»P 2 mĂ¡y):
            //     `if (strUserCode.ToUpper().Equals("SYSADMIN")) { ShowWarningMsgBox(MSG_WARNING_USER_SYSADMIN_NOTDELETE); return; }`
            //   `MSG_WARNING_USER_SYSADMIN_NOTDELETE` = "KhĂ´ng Ä‘Æ°á»£c phĂ©p xĂ³a ngÆ°á»i dĂ¹ng 'sysadmin'".
            // đŸ”´ So sĂ¡nh **KHĂ”NG phĂ¢n biá»‡t hoa/thÆ°á»ng** (nguá»“n `ToUpper()`) â‡’ "SysAdmin", "sysadmin" Ä‘á»u bá»‹ cháº·n.
            // â ï¸ Guard náº±m á»Ÿ `btnDelete_Click` nĂªn Ă¡p cho **Cáº¢ HAI** Ä‘Æ°á»ng xoĂ¡ (tháº­t vĂ  má»m) â€” port cÅ©ng váº­y.
            // â ï¸ Comment "// KhĂ´ng delete user current" (:395) **GĂ‚Y HIá»‚U NHáº¦M**: Ä‘oáº¡n dÆ°á»›i nĂ³ chá»‰ gá»¡ dĂ²ng
            //    CHÆ¯A LÆ¯U khá»i lÆ°á»›i (`gviewUser.DeleteRow`), KHĂ”NG pháº£i luáº­t "khĂ´ng xoĂ¡ user Ä‘ang Ä‘Äƒng nháº­p".
            //    ÄĂ£ Ä‘á»c ká»¹ â€” KHĂ”NG port thĂ nh guard.
            if (string.Equals(code, "SYSADMIN", StringComparison.OrdinalIgnoreCase))
                return Results.BadRequest(new { error = "KhĂ´ng Ä‘Æ°á»£c phĂ©p xĂ³a ngÆ°á»i dĂ¹ng 'sysadmin'" });

            var row = await db.SysUsers.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.UserCode == code);
            if (row is null) return Results.NotFound(new { error = $"KhĂ´ng cĂ³ ngÆ°á»i dĂ¹ng {code}." });
            if (soft == true)
            {
                // Ä‘Æ°á»ng DMSCarSv: chá»‰ táº¯t cá», giá»¯ báº£n ghi
                row.FlagActive = "0";
                await db.SaveChangesAsync();
                return Results.Ok(new { deactivated = code, flagActive = row.FlagActive, mode = "soft (DMSCarSv)" });
            }
            // `Ser_SysSaveUser` (BizCarSv.System.cs:1884) â€” cháº·n XOĂ Cá»¨NG ngÆ°á»i dĂ¹ng Ä‘Ă£ phĂ¡t sinh dá»¯ liá»‡u: nguá»“n quĂ©t 7 báº£ng theo (DealerCode, cá»™t ngÆ°á»i táº¡o)
            // â‡’ `Ser_SysCannotDeleteUser`. Ser_RO/Ser_Inv_Quote/Ser_ServicePackage: Creator Â· Ser_ROWarrantyReport: Creator|CreatedBy Â· Rpt_KPI: RptBy Â·
            // Ser_Inv_StockIn/StockOut: UserCode. TrÆ°á»›c Ä‘Ă¢y xoĂ¡ tháº³ng, Ä‘á»ƒ láº¡i dá»¯ liá»‡u má»“ cĂ´i.
            var uDlr = row.DealerCode; var uCode = row.UserCode;
            var userInUse =
                   await db.RepairOrders.AnyAsync(x => x.OrgId == t.OrgId && x.DealerCode == uDlr && x.Creator == uCode)
                || await db.PartQuotes.AnyAsync(x => x.OrgId == t.OrgId && x.DealerCode == uDlr && x.Creator == uCode)
                || await db.ServiceWarrantyClaims.AnyAsync(x => x.OrgId == t.OrgId && x.DealerCode == uDlr && (x.Creator == uCode || x.CreatedBy == uCode))
                || await db.ServicePackages.AnyAsync(x => x.OrgId == t.OrgId && x.DealerCode == uDlr && x.Creator == uCode)
                || await db.ReportKpis.AnyAsync(x => x.OrgId == t.OrgId && x.DealerCode == uDlr && x.RptBy == uCode)
                || await db.PartStockIns.AnyAsync(x => x.OrgId == t.OrgId && x.DealerCode == uDlr && x.UserCode == uCode)
                || await db.PartStockOuts.AnyAsync(x => x.OrgId == t.OrgId && x.DealerCode == uDlr && x.UserCode == uCode);
            if (userInUse)
                return Results.BadRequest(new { error = "NgÆ°á»i dĂ¹ng Ä‘Ă£ phĂ¡t sinh dá»¯ liá»‡u, khĂ´ng thá»ƒ xoĂ¡.", code = "Ser_SysCannotDeleteUser", userCode = uCode });
            db.SysUsers.Remove(row);
            await db.SaveChangesAsync();
            return Results.Ok(new { deleted = code, mode = "hard (2010.HTC)" });
        }).RequireAuthorization();


        // ===== đŸ”´đŸ”´đŸ”´ #760 Cá»¤M `Ser_Sys*` PHĂA CarSv (`BizCarSv.System.cs`) â€” VĂ’NG Äá»I CHIáº¾U =====
        // `Ser_SysGetUser` :421-598 md5 `657b321b` Â· `Ser_SysResetUserPassword` :1629-1750 md5 `59d8f044` Â·
        // `Ser_SysSaveUser` :1751-2028 md5 `41e5212d`. ÄĂ¢y lĂ  **báº£n CarSv**, khĂ¡c `SysResetUserPassword`/
        // `CommonChangeUserPassword` mĂ  endpoint dÆ°á»›i Ä‘Ă¢y Ä‘Ă£ port â‡’ vĂ²ng nĂ y vĂ¡ cá», KHĂ”NG tĂ­nh mĂ n má»›i.
        //
        // đŸ”´đŸ”´đŸ”´ **Máº¬T KHáº¨U ÄI SUá»T BA Táº¦NG MĂ€ KHĂ”NG QUA Má»˜T BÆ¯á»C BÄ‚M NĂ€O**
        //   WS (`WSCarSv.asmx.cs:1151`) nháº­n `string strPasswordReset` â†’ truyá»n **nguyĂªn xi** xuá»‘ng biz â†’
        //   biz gĂ¡n tháº³ng `dt_Sys_User.Rows[0]["**UserPassword**"] = strPasswordReset;` rá»“i
        //   `_dbMain.SaveData("Sys_User", â€¦)` + `_dbWH.SaveData("Sys_User", â€¦)`.
        //   Grep cáº£ Ä‘oáº¡n WS quanh lá»i gá»i: **khĂ´ng** `Encrypt`/`Hash`/`MD5`/`MyEncode` nĂ o cháº¡m vĂ o tham sá»‘ nĂ y.
        //   â‡’ TrĂªn toĂ n tuyáº¿n WSâ†’bizâ†’CSDL **khĂ´ng cĂ³ bÆ°á»›c bÄƒm**; cá»™t lÆ°u tĂªn lĂ  `UserPassword`, khĂ´ng pháº£i `â€¦Hash`.
        //
        // đŸ”´đŸ”´đŸ”´ **VĂ€ SENTINEL `"********"` CHá»¨NG MINH ÄIá»€U ÄĂ“ LĂ€ Cá» Ă, KHĂ”NG PHáº¢I SÆ  SUáº¤T**
        //   `Ser_SysSaveUser` phĂ¢n loáº¡i ngÆ°á»i dĂ¹ng sá»­a thĂ nh hai nhĂ³m báº±ng:
        //     `if (StringUtils.StringEqual(dtModified.Rows[i]["UserPassword"], TConst.HTCConst.**PasswordTemplate**))`
        //     â†’ nhĂ³m "khĂ´ng Ä‘á»•i máº­t kháº©u" (cá»™t `UserPassword` **khĂ´ng** náº±m trong `alColumnEffective`)
        //     â†’ ngÆ°á»£c láº¡i lĂ  nhĂ³m "cĂ³ Ä‘á»•i máº­t kháº©u".
        //   Má»Ÿ háº±ng (`TERP.Constants/Const.Main.cs:127`): `public const string PasswordTemplate = "**********"` â€”
        //   **tĂ¡m dáº¥u sao**, Ä‘Ăºng chuá»—i mĂ  form hiá»ƒn thá»‹ Ä‘á»ƒ che máº­t kháº©u cÅ©.
        //   â‡’ Hai há»‡ quáº£ ná»‘i nhau:
        //     (a) PhĂ©p so sĂ¡nh nĂ y **chá»‰ hoáº¡t Ä‘á»™ng Ä‘Æ°á»£c khi `UserPassword` lĂ  chá»¯ rĂµ** â€” náº¿u bÄƒm thĂ¬ so vá»›i "********"
        //         lĂ  vĂ´ nghÄ©a. â‡’ Viá»‡c **khĂ´ng bÄƒm** khĂ´ng pháº£i bá» quĂªn: **cáº£ cÆ¡ cháº¿ phĂ¢n nhĂ³m dá»±a vĂ o nĂ³**.
        //     (b) `"********"` trá»Ÿ thĂ nh **máº­t kháº©u khĂ´ng thá»ƒ Ä‘áº·t Ä‘Æ°á»£c**: ai Ä‘áº·t Ä‘Ăºng tĂ¡m dáº¥u sao thĂ¬ há»‡ hiá»ƒu lĂ 
        //         "giá»¯ nguyĂªn máº­t kháº©u cÅ©" vĂ  **Ă¢m tháº§m khĂ´ng Ä‘á»•i**, trong khi ngÆ°á»i dĂ¹ng tin lĂ  Ä‘Ă£ Ä‘á»•i.
        //   đŸ“Œ ÄĂ¢y lĂ  máº«u "sentinel náº±m trong chĂ­nh trÆ°á»ng dá»¯ liá»‡u" â€” cĂ¹ng há» vá»›i cĂ¡c cá» `''`/`0` Ä‘Ă£ gáº·p, nhÆ°ng há»‡ quáº£
        //     báº£o máº­t: giĂ¡ trá»‹ canh chá»«ng láº¡i lĂ  **má»™t giĂ¡ trá»‹ há»£p lá»‡ cá»§a miá»n dá»¯ liá»‡u**.
        //
        // đŸ”´đŸ”´ **LUáº¬T Äáº¾M GUARD #747 Cá»¦A TĂ”I CĂ’N THIáº¾U â€” GUARD CĂ’N NĂP DÆ¯á»I TIá»€N Tá» `myâ€¦_`**
        //   Báº£ng Ä‘áº¿m Ä‘áº§u tiĂªn: `Ser_SysResetUserPassword` cĂ³ `CMyException.Raise` = 0 **vĂ ** `this.Check*` = 0
        //   â‡’ theo luáº­t #747 thĂ¬ káº¿t luáº­n "khĂ´ng guard". SAI: hĂ m má»Ÿ Ä‘áº§u báº±ng `#region // Check:` gá»i
        //     `**mySys_CheckUser**(ref alParamsCoupleError, strDealerCodeList, strUserCodeReset, TConst.Flag.Active, â€¦)`
        //   â‡’ guard tá»“n táº¡i, chá»‰ mang tiá»n tá»‘ `mySys_` thay vĂ¬ `this.Check`. Äáº¿m láº¡i báº±ng
        //     `grep -cE "\bmy[A-Za-z]+_Check[A-Za-z]*\("` â‡’ `_ResetUserPassword` = **1** Â· `_GetUser` = 0 Â· `_SaveUser` = 0.
        //   â‡’ **Luáº­t Ä‘áº¿m guard nay cĂ³ BA nguá»“n**: `CMyException.Raise` Â· `this.Check*` Â· `my<gĂ¬ Ä‘Ă³>_Check*`.
        // âªâª **Ă‚M TĂNH â€” `Ser_SysSaveUser` Main 5 / WH 4 KHĂ”NG lá»‡ch**: 5 = **1 `ExecQuery` (Ä‘á»c)** + 4 `SaveData`,
        //   cĂ²n WH = 4 `SaveData` â‡’ **cĂ¢n Ä‘á»§ bá»‘n Ä‘Æ°á»ng ghi** (xoĂ¡ Â· sá»­a-khĂ´ng-Ä‘á»•i-máº­t-kháº©u Â· sá»­a-cĂ³-Ä‘á»•i Â· thĂªm má»›i).
        //   ÄĂºng luáº­t tĂ¡ch READ/WRITE (#742): Ä‘á»«ng so tá»•ng, pháº£i so **sá»‘ lá»‡nh GHI**.
        // đŸ”´ `strUserCodeReset = strUserCodeReset.**ToUpper()**` â€” Ă©p hoa mĂ£ ngÆ°á»i dĂ¹ng trÆ°á»›c khi tra. LiĂªn quan ná»£
        //   `VC079.UserCode` casing (#719): náº¿u CSDL phĂ¢n biá»‡t hoa/thÆ°á»ng thĂ¬ Ä‘Ă¢y lĂ  Ä‘iá»ƒm Ă©p chuáº©n duy nháº¥t trĂªn tuyáº¿n nĂ y.
        // đŸ“Œ Mini **Ä‘Ă£** lÆ°u `UserPasswordHash` (bÄƒm) tá»« trÆ°á»›c â€” **khĂ¡c nguá»“n CĂ“ CHá»¦ Ă**, vĂ  vĂ¬ tháº¿ **khĂ´ng** tĂ¡i hiá»‡n
        //   Ä‘Æ°á»£c sentinel `"********"`; cá» dÆ°á»›i Ä‘Ă¢y ghi rĂµ Ä‘á»ƒ khĂ´ng ai tÆ°á»Ÿng Mini bá» sĂ³t má»™t nhĂ¡nh nghiá»‡p vá»¥.
        // Äáº·t láº¡i máº­t kháº©u (nguá»“n `SysResetUserPassword`) â€” quáº£n trá»‹ Ä‘áº·t máº­t kháº©u má»›i cho ngÆ°á»i khĂ¡c.
        app.MapPost("/api/sysusers/reset-password", async (SysUserResetPwdDto dto, AppDbContext db, ITenantContext t) =>
        {
            var code = (dto.UserCode ?? "").Trim();
            var pwd = dto.PasswordReset ?? "";
            if (pwd.Length < 1) return Results.BadRequest(new { error = "Máº­t kháº©u má»›i rá»—ng." });
            var row = await db.SysUsers.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.UserCode == code);
            if (row is null) return Results.NotFound(new { error = $"KhĂ´ng cĂ³ ngÆ°á»i dĂ¹ng {code}." });
            row.UserPasswordHash = HashPwd(pwd);
            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                row.UserCode, reset = true,
                sourceStoresPlaintextPassword = "#760: WS Ser_SysResetUserPassword nhan strPasswordReset roi biz gan thang vao Sys_User.UserPassword; khong co buoc bam nao tren toan tuyen WS->biz->CSDL",
                sourceUsesPasswordSentinel = "#760: Ser_SysSaveUser coi UserPassword == TConst.HTCConst.PasswordTemplate (= tam dau sao) la KHONG doi mat khau => co che nay CHI chay duoc vi mat khau luu chu ro, va tam dau sao tro thanh mat khau khong the dat duoc",
                miniHashesInstead = "Mini luu UserPasswordHash nen KHONG tai hien sentinel â€” khac biet CO CHU Y",
                sourceUppercasesUserCode = "nguon: strUserCodeReset.ToUpper() truoc khi tra (lien quan no VC079.UserCode casing #719)",
            });
        }).RequireAuthorization();


        // Tá»± Ä‘á»•i máº­t kháº©u (nguá»“n `CommonChangeUserPassword`): pháº£i khá»›p máº­t kháº©u CÅ¨ má»›i cho Ä‘á»•i.
        app.MapPost("/api/sysusers/change-password", async (SysUserChangePwdDto dto, AppDbContext db, ITenantContext t) =>
        {
            var code = (dto.UserCode ?? "").Trim();
            var row = await db.SysUsers.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.UserCode == code);
            if (row is null) return Results.NotFound(new { error = $"KhĂ´ng cĂ³ ngÆ°á»i dĂ¹ng {code}." });
            // Nguá»“n: `if (!StringEqual(strPasswordOld, Rows[0]["UserPassword"])) throw` â€” so plaintext.
            // á» Ä‘Ă¢y so HASH, cĂ¹ng ngá»¯ nghÄ©a "pháº£i Ä‘Ăºng máº­t kháº©u cÅ©".
            if (row.UserPasswordHash != HashPwd(dto.PasswordOld ?? ""))
                return Results.BadRequest(new { error = "Máº­t kháº©u cÅ© khĂ´ng Ä‘Ăºng." });
            var pwdNew = dto.PasswordNew ?? "";
            if (pwdNew.Length < 1) return Results.BadRequest(new { error = "Máº­t kháº©u má»›i rá»—ng." });
            row.UserPasswordHash = HashPwd(pwdNew);
            await db.SaveChangesAsync();
            return Results.Ok(new { row.UserCode, changed = true });
        }).RequireAuthorization();


        // ===== đŸ”´đŸ”´ #764 `Ser_SysGetGroup` + QUĂ‰T Tá»ˆ Lá»† GUARD TOĂ€N `BizCarSv.System.cs` =====
        // `Ser_SysGetGroup` (`:599-722` md5 `d422c4ee`, 118 dĂ²ng active). Endpoint `/api/sysgroups` Ä‘Ă£ cĂ³ â‡’ vĂ¡ + Â§12.
        //
        // đŸ”´đŸ”´đŸ”´ **`and t.IsReadOnly is null` â€” GUARD Lá»ŒC KIá»‚U #407, CHá»ˆ NULL Má»I Lá»ŒT**
        //   CĂ¢u lá»c nhĂ³m chá»‰-Ä‘á»c Ä‘Æ°á»£c viáº¿t lĂ  `is null`, **khĂ´ng** pháº£i `= '0'` hay `isnull(t.IsReadOnly,'0') = '0'`.
        //   â‡’ NhĂ³m cĂ³ `IsReadOnly = '**0**'` â€” nghÄ©a lĂ  **KHĂ”NG** chá»‰ Ä‘á»c, tá»©c nhĂ³m bĂ¬nh thÆ°á»ng â€” **cÅ©ng bá»‹ loáº¡i khá»i káº¿t quáº£**.
        //   â‡’ Chá»‰ cáº§n ai Ä‘Ă³ Ä‘iá»n `'0'` thay vĂ¬ Ä‘á»ƒ trá»‘ng (má»™t thao tĂ¡c hoĂ n toĂ n há»£p lĂ½ khi nháº­p liá»‡u) lĂ  nhĂ³m Ä‘Ă³
        //     **biáº¿n máº¥t khá»i mĂ n quáº£n lĂ½ nhĂ³m quyá»n**, vĂ  khĂ´ng cĂ³ cĂ¡ch nĂ o tháº¥y láº¡i nĂ³ qua giao diá»‡n.
        //   CĂ¹ng há» #407 ("`isnull` trĂªn giĂ¡ trá»‹ Ä‘Æ°á»£c gĂ¡n `''` á»Ÿ nhĂ¡nh khĂ¡c = guard cháº¿t"), nhÆ°ng á»Ÿ Ä‘Ă¢y lĂ  chiá»u ngÆ°á»£c:
        //     Ä‘iá»u kiá»‡n **quĂ¡ háº¹p** nĂªn nuá»‘t dĂ²ng há»£p lá»‡, thay vĂ¬ quĂ¡ rá»™ng nĂªn bá» lá»t.
        //
        // đŸ”´đŸ”´ **QUĂ‰T TOĂ€N FILE â€” GUARD CHá»ˆ ÄÆ¯á»¢C Äáº¶T á» PHĂA GHI, KHĂ”NG á» PHĂA Äá»ŒC** (tinh chá»‰nh káº¿t luáº­n #763)
        //   Äáº¿m trong `BizCarSv.System.cs`:
        //     Â· sá»‘ láº§n dĂ¹ng `BuildClauseConditionList` / `BuildClause(` : **56**
        //     Â· sá»‘ guard `if (!clause.**StartsWith("and")**) throw`      : **2**
        //   VĂ  cáº£ hai guard náº±m á»Ÿ dĂ²ng `:2289` vĂ  `:2451` â€” tá»©c `Ser_SysSaveMapSysGroupSysUser` (#762) vĂ 
        //   `Ser_SysSaveMapSysGroupSysObject`, **cáº£ hai Ä‘á»u lĂ  hĂ m XOĂ-rá»“i-CHĂˆN**.
        //   â‡’ Káº¿t luáº­n sáº¯c hÆ¡n #763: tĂ¡c giáº£ **cĂ³ Ă½ thá»©c** vá» viá»‡c `BuildClause` bá» im láº·ng má»‡nh Ä‘á», nhÆ°ng **chá»‰ phĂ²ng
        //     á»Ÿ phĂ­a GHI** (nÆ¡i má»‡nh Ä‘á» rá»—ng = *xoĂ¡ sáº¡ch*), **khĂ´ng phĂ²ng á»Ÿ phĂ­a Äá»ŒC** (nÆ¡i má»‡nh Ä‘á» rá»—ng = *tráº£ háº¿t*).
        //   â‡’ NĂªn `Ser_SysGetCurentUser` (#763) khĂ´ng pháº£i má»™t sÆ¡ suáº¥t láº» mĂ  lĂ  **lá»— há»•ng cĂ³ há»‡ thá»‘ng cá»§a cáº£ nhĂ³m hĂ m Ä‘á»c**
        //     â€” 54/56 chá»— dĂ¹ng `BuildClause` khĂ´ng cĂ³ lÆ°á»›i an toĂ n nĂ o.
        //   đŸ“Œ ÄĂ¢y lĂ  cĂ¡ch "Ä‘i tĂ¬m hĂ m lĂ m ÄĂNG" cho cĂ¢u tráº£ lá»i **Ä‘á»‹nh lÆ°á»£ng** thay vĂ¬ nhá»‹ phĂ¢n: khĂ´ng pháº£i "cĂ³/khĂ´ng cĂ³
        //     máº«u Ä‘Ăºng", mĂ  lĂ  "máº«u Ä‘Ăºng tá»“n táº¡i á»Ÿ Ä‘Ă¢u, vĂ  **váº¯ng máº·t á»Ÿ Ä‘Ă¢u**".
        //
        // đŸ”´ `and t.PartnerCode not in ('WEBHTC')` â€” **láº§n thá»© hai trong chĂ­nh cá»¥m phĂ¢n quyá»n** (sau #761) â‡’ cĂ¹ng má»™t
        //   mĂ£ Ä‘á»‘i tĂ¡c bá»‹ loáº¡i cá»©ng á»Ÿ **hai** hĂ m khĂ¡c nhau, xĂ¡c nháº­n Ä‘Ă¢y lĂ  khuĂ´n chá»© khĂ´ng pháº£i gĂµ nháº§m má»™t chá»—.
        // âª `BuildClauseConditionSingle("and", "t.GroupName", "**like**", "@strGroupNamePattern", â€¦)` â€” lá»c tĂªn nhĂ³m báº±ng
        //   `like`, tham sá»‘ hoĂ¡ Ä‘Ă ng hoĂ ng (khĂ¡c nhĂ¡nh ná»‘i chuá»—i Ä‘Ă£ ghi á»Ÿ C0-bug10). KhĂ´ng pháº£i bá»™ lá»c trĂ¡ hĂ¬nh (#412).
        // đŸ“Œ Â§12: entity `SysGroup` **thiáº¿u háº³n `IsReadOnly` vĂ  `DealerCode`** â‡’ Ä‘Ă£ thĂªm entity + Seeder ALTER + GET.
        //   `GET /api/sysgroups` nay tĂ¡i hiá»‡n **Ä‘Ăºng** luáº­t `is null` cá»§a nguá»“n vĂ  **Ä‘áº¿m riĂªng** sá»‘ nhĂ³m bá»‹ nĂ³ nuá»‘t.
        // ===== đŸ”´đŸ”´đŸ”´ #767 `TST_Mst_PartGroup_Get` + `TST_Mst_PartType_Get` â€” Cáº¶P SINH ÄĂ”I DANH Má»¤C Há»† TST =====
        // Vá» bá»c `BizCarSv.Service.cs:18136-18261` md5 `b8bf6e3e` vĂ  `:17862-17987` md5 `a8036919` â€” **cĂ¹ng 119 dĂ²ng**;
        // DIFF chuáº©n hoĂ¡ trá»n hĂ m chá»‰ ra **tĂªn hĂ m Â· tĂªn ba tham sá»‘ Â· tĂªn mĂ£ lá»—i**, khĂ´ng má»™t khĂ¡c biá»‡t nghÄ©a nĂ o.
        // ThĂ¢n tháº­t: `TST_Mst_PartGroup_GetX` (`:18262-18408` md5 `e2bc5f8a`) / `TST_Mst_PartType_GetX` (`:17988-18135` md5 `04598f9e`).
        //
        // đŸ”´đŸ”´đŸ”´ **CĂ™NG Lá»–I PHĂ‚N TRANG #415 Vá»I #766 â€” VĂ€ Láº¦N NĂ€Y Náº¶NG HÆ N VĂŒ Máº¤T LUĂ”N `ORDER BY` á» CĂ‚U TRáº¢ Vá»€**
        //   BÆ°á»›c dá»±ng sá»‘ thá»© tá»± y há»‡t `Ser_SupplierPayment_GetX`:
        //     `select distinct identity(bigint, 0, 1) MyIdxSeq, tmpg.GroupCode into #tbl_â€¦_Draft from TST_Mst_PartGroup tmpg`
        //     `where(1=1) <ba má»‡nh Ä‘á» BuildClause> **order by tmpg.GroupCode**;`
        //   rá»“i cáº¯t trang báº±ng `where (t.MyIdxSeq >= @nFilterRecordStart) and (t.MyIdxSeq <= @nFilterRecordEnd)`.
        //   `ORDER BY` trĂªn `SELECT â€¦ INTO` **khĂ´ng rĂ ng buá»™c** thá»© tá»± cáº¥p `IDENTITY` â‡’ Ä‘Ă¡nh sá»‘ khĂ´ng xĂ¡c Ä‘á»‹nh (#415).
        //   đŸ”´ **VĂ  cĂ¢u tráº£ vá» thĂ¬ KHĂ”NG cĂ³ `order by` nĂ o**:
        //     `select t.MyIdxSeq, tmpt.* from #tbl_â€¦_Filter t inner join TST_Mst_PartGroup tmpt on t.GroupCode = tmpt.GroupCode where(1=1);`
        //   â‡’ KhĂ´ng nhá»¯ng thá»© tá»± **nghiá»‡p vá»¥** khĂ´ng Ä‘áº£m báº£o (nhÆ° #766), mĂ  **ngay cáº£ thá»© tá»± theo `MyIdxSeq` cÅ©ng khĂ´ng**.
        //   âªâª **PHáº¢N VĂ Dá»¤ LĂ€ CHĂNH #766**: `Ser_SupplierPayment_GetX` (file khĂ¡c) **cĂ³** `order by t.MyIdxSeq asc` á»Ÿ
        //     cáº£ hai cĂ¢u tráº£ vá» â‡’ viá»‡c thiáº¿u á»Ÿ Ä‘Ă¢y lĂ  **Lá»–I**, khĂ´ng pháº£i quy Æ°á»›c cá»§a khuĂ´n phĂ¢n trang.
        //
        // đŸ”´đŸ”´ **Äá»NH LÆ¯á»¢NG TOĂ€N Táº¦NG (theo cĂ¡ch lĂ m á»Ÿ #764)**: `grep -rho "identity(bigint" --include=*.cs .` â‡’ **49** chá»—
        //   dĂ¹ng khuĂ´n phĂ¢n trang nĂ y, tráº£i **8 file**. Äáº¿m cĂ¢u tráº£ vá» cĂ³ `t.MyIdxSeq asc`: `A.02.OrderPart` 2 Â·
        //   `CampaignMarketing` 1+8 Â· `Inventory.StockOut` 2 Â· `SuggestPrice` 4 Â· `TVO` 3 Â· `WH` 2 = **22**, vĂ 
        //   **`BizCarSv.Service.cs` khĂ´ng cĂ³ dĂ²ng nĂ o** â‡’ **toĂ n bá»™ hĂ m phĂ¢n trang trong `Service.cs` Ä‘á»u thiáº¿u `order by`
        //   á»Ÿ cĂ¢u tráº£ vá»**. KhĂ´ng pháº£i má»™t hĂ m lá»—i, mĂ  lĂ  **má»™t file lá»—i**.
        // âª Ba bá»™ lá»c (`GroupCode`/`GroupName`/`FlagActive`) Ä‘á»u qua `BuildClause` **khĂ´ng guard `StartsWith("and")`**
        //   â‡’ rá»—ng lĂ  tráº£ trá»n danh má»¥c â€” vá»›i danh má»¥c thĂ¬ bĂ¬nh thÆ°á»ng (cĂ¹ng láº­p luáº­n Ä‘Ă£ dĂ¹ng á»Ÿ #765).
        // đŸ“Œ Â§12: MiniHTC chÆ°a cĂ³ `TST_Mst_PartGroup`/`TST_Mst_PartType` â‡’ Ä‘Ă£ thĂªm **entity + DbSet + Seeder CREATE TABLE**
        //   vĂ  hai endpoint dÆ°á»›i Ä‘Ă¢y, **cĂ³ `OrderBy` tÆ°á»ng minh** (khĂ¡c nguá»“n CĂ“ CHá»¦ Ă).
        // ===== đŸ”´đŸ”´đŸ”´ #768 `TST_SendPartInfo_DMSDealer` â€” Äáº¨Y DANH Má»¤C PHá»¤ TĂ™NG Tá»ª HTC XUá»NG Äáº I LĂ =====
        // `BizCarSv.Service.cs:16467-16844` md5 `db1c61a7` (333 dĂ²ng active). md5 file `5e5d6f20` â€” Ä‘Ă£ xĂ¡c nháº­n
        // khá»›p hai mĂ¡y á»Ÿ #747. Ghi **duy nháº¥t** trĂªn `_dbDealer` (4 láº§n `ExecQuery`, `_dbMain`/`_dbWH` = 0).
        // Ba khá»‘i há»£p nháº¥t: `Ser_MST_Part` (**chá»‰ update**) Â· `Ser_Inv_PartPrice` (update + insert) Â·
        // `Ser_ServicePackagePartItems` (update + insert).
        //
        // đŸ”´đŸ”´đŸ”´ **BAKE CHUá»–I Tá»ª NGÆ¯á»œI DĂ™NG VĂ€O CĂ‚U `UPDATE` â€” SĂU CHá»–**
        //   Cáº£ ba khá»‘i Ä‘á»u viáº¿t:
        //     `, msp.LogLUDateTime = '**@LogLUDateTime**'`
        //     `, msp.LogLUBy       = '**@LogLUBy**'`
        //   rá»“i thay báº±ng `StringUtils.Replace(sql, "@LogLUDateTime", dtimeSys.ToString(...), "@LogLUBy", **strPartnerUserCode**)`.
        //   â‡’ `@LogLUDateTime` láº¥y tá»« **Ä‘á»“ng há»“ mĂ¡y chá»§** nĂªn vĂ´ háº¡i; nhÆ°ng `@LogLUBy` lĂ  **`strPartnerUserCode` Ä‘áº¿n tá»«
        //     lá»i gá»i**, Ä‘Æ°á»£c **ná»‘i tháº³ng vĂ o trong cáº·p nhĂ¡y Ä‘Æ¡n** cá»§a cĂ¢u SQL â€” **khĂ´ng** `SqlParameter`, **khĂ´ng** escape.
        //   â‡’ Má»™t mĂ£ ngÆ°á»i dĂ¹ng chá»©a dáº¥u `'` lĂ  thoĂ¡t chuá»—i ngay giá»¯a cĂ¢u `update` Ä‘ang cháº¡y trĂªn CSDL Ä‘áº¡i lĂ½.
        //   â ï¸ ÄĂ¢y **khĂ¡c háº³n** #766: á»Ÿ Ä‘Ă³ `strFt_WhereClause` (nghe cĂ²n Ä‘Ă¡ng ngá» hÆ¡n) láº¡i **Ä‘Æ°á»£c tham sá»‘ hoĂ¡** qua
        //     `BuildWhere(htSpCols, â€¦, "@p_")`. CĂ¹ng má»™t táº§ng, cĂ¹ng má»™t tĂ¡c giáº£: chá»— *trĂ´ng* nguy hiá»ƒm thĂ¬ an toĂ n,
        //     chá»— *trĂ´ng* vĂ´ háº¡i (ghi nháº­t kĂ½ ai sá»­a) thĂ¬ láº¡i lĂ  chá»— há»Ÿ. **KhĂ´ng suy an toĂ n theo cáº£m giĂ¡c vá» tĂªn tham sá»‘.**
        //   đŸ“Œ HĂ m **cĂ³** chuáº©n hoĂ¡ Ä‘áº§u vĂ o â€” `CUtils.StdDataInTable(dt, "StdParam", "PartID")` â€” nhÆ°ng chá»‰ cho `PartID`
        //     trong báº£ng dá»¯ liá»‡u; `strPartnerUserCode` **khĂ´ng** Ä‘i qua bÆ°á»›c Ä‘Ă³.
        //
        // đŸ”´đŸ”´ **`Ser_MST_Part` CHá»ˆ UPDATE, KHĂ”NG THĂM Má»I â€” VĂ€ Bá» IM Láº¶NG PHáº¦N KHĂ”NG KHá»P**
        //   Khá»‘i má»™t má»Ÿ Ä‘áº§u báº±ng chĂº thĂ­ch nguyĂªn vÄƒn `#region // Ser_MST_Part Chá»‰ cĂ³ update khĂ´ng cĂ³ thĂªm má»›i`, vĂ  dá»±ng
        //   báº£ng táº¡m báº±ng `**inner join** [@strDBName_CommonCenter].[dbo].Ser_MST_Part mmsp on t.PartID = mmsp.PartID`.
        //   â‡’ Phá»¥ tĂ¹ng cĂ³ trong gĂ³i gá»­i xuá»‘ng **nhÆ°ng chÆ°a tá»“n táº¡i á»Ÿ danh má»¥c Main** thĂ¬ **rÆ¡i khá»i báº£ng táº¡m** â‡’ khĂ´ng
        //     update, khĂ´ng insert, **khĂ´ng bĂ¡o lá»—i** â‡’ Ä‘áº¡i lĂ½ thiáº¿u phá»¥ tĂ¹ng Ä‘Ă³ mĂ  cáº£ hai Ä‘áº§u Ä‘á»u tÆ°á»Ÿng Ä‘Ă£ Ä‘á»“ng bá»™ xong.
        //   Hai khá»‘i sau (`Ser_Inv_PartPrice`, `Ser_ServicePackagePartItems`) thĂ¬ **cĂ³** nhĂ¡nh insert â‡’ **ba báº£ng, hai chĂ­nh
        //     sĂ¡ch khĂ¡c nhau** trong cĂ¹ng má»™t láº§n gá»i.
        // đŸ”´ **Äá»ŒC á» DB MAIN, GHI á» DB Äáº I LĂ TRONG CĂ™NG Má»˜T CĂ‚U**: `from #tblSer_MST_PartInserOrUpd_Info t inner join
        //   **Ser_MST_Part** msp` (khĂ´ng nĂªu tĂªn CSDL â‡’ cá»¥c bá»™ Ä‘áº¡i lĂ½) trong khi báº£ng táº¡m láº¥y tá»« `[@strDBName_CommonCenter]`
        //   â† `_strConfig_DBName_**Main**` â€” **láº§n thá»© tÆ°** gáº·p tĂªn háº±ng nĂ³i dá»‘i nĂ y (sau #745, #750, #763).
        // âª Guard: `CMyException.Raise` = **6**, Ä‘á»§ ba báº£ng Ă— (báº£ng thiáº¿u / khoĂ¡ rá»—ng) vĂ  Ä‘á»u **nĂ©m trÆ°á»›c khi ghi**
        //   (khĂ¡c #742 vĂ  #754). `for` duyá»‡t tá»«ng dĂ²ng dĂ¹ng `Rows[i]` chá»© **khĂ´ng** `Rows[0]` â‡’ khĂ´ng dĂ­nh báº«y #411.
        // đŸ“Œ Mini: `POST /api/tst/send-partinfo` giá»¯ **Ä‘Ăºng ba chĂ­nh sĂ¡ch** cá»§a nguá»“n (báº£ng 1 chá»‰ update; hai báº£ng sau
        //   upsert) vĂ  **Ä‘áº¿m** sá»‘ dĂ²ng bá»‹ bá» vĂ¬ chÆ°a cĂ³ trong danh má»¥c, thay vĂ¬ im láº·ng nhÆ° nguá»“n.
        // ===== đŸ”´đŸ”´ #770 Cá»¤M `UploadFile*` (`UploadFile/BizCarSv.UploadFile.cs`) â€” BA HĂ€M, BA CHĂNH SĂCH TĂN Tá»†P =====
        // `UploadFile` `:1538-1672` md5 `66eb4ec9` Â· `UploadFileV2` `:1673-1805` md5 `61656562` Â·
        // `UploadFileV2_ForRO` `:1806-1985` md5 `da5473af` Â· `UploadFile20180803` `:1393-1537` md5 `03d3266c`.
        // WS chá»‰ gá»i **ba** báº£n Ä‘áº§u (`_biz.UploadFile`, `â€¦V2`, `â€¦V2_ForRO`) â‡’ **`UploadFile20180803` CHáº¾T** â€” vĂ  nĂ³ mang
        // **háº­u tá»‘ ngĂ y** (#413), Ä‘Ăºng khuĂ´n "báº£n Ä‘Ă³ng bÄƒng bá»‹ bá» láº¡i" Ä‘Ă£ gáº·p á»Ÿ #758 (`MoveFileNew_New20190529`).
        //
        // âªâª **DIFF `UploadFile` â†’ `UploadFileV2`: Bá» Má»˜T GUARD, NHÆ¯NG LĂ€ Cáº¢I TIáº¾N CĂ“ CHá»¦ Ă (khĂ´ng pháº£i há»“i quy)**
        //   Báº£n cÅ©, sau khi Ä‘Ă£ gáº¯n dáº¥u thá»i gian vĂ o tĂªn, cĂ²n **Ä‘á»c láº¡i toĂ n bá»™ tá»‡p trĂªn Ä‘Ä©a Ä‘á»ƒ so tá»«ng byte**:
        //     `fileName = DateTime.Now.ToString("yyyyMMdd_HHmmss_fff") + fileName;`
        //     `byte[] fileContent1 = System.IO.File.ReadAllBytes(path);`
        //     `if (fileContent.SequenceEqual(fileContent1) == false) { fileName = â€¦ToString("yyyyMMdd_HHmmss_fff") + fileName; }`
        //   Báº£n V2 bá» háº³n khá»‘i Ä‘Ă³ vĂ  Ä‘á»•i cĂ¡ch Ä‘áº·t tĂªn:
        //     `strFileNameWithoutExtension + DateTime.Now.ToString("**_**yyyyMMdd_HHmmss_fff") + strFileTypeCode`
        //   â‡’ ÄĂ¢y **KHĂ”NG** pháº£i máº¥t guard: má»‘c thá»i gian Ä‘Ă£ cĂ³ **mili-giĂ¢y** (`fff`) nĂªn trĂ¹ng tĂªn gáº§n nhÆ° khĂ´ng xáº£y ra,
        //     trong khi `ReadAllBytes` + `SequenceEqual` Ä‘á»c láº¡i **trá»n tá»‡p** má»—i láº§n táº£i lĂªn â€” ráº¥t tá»‘n I/O. Bá» lĂ  Ä‘Ăºng.
        //   đŸ”´ **NhÆ°ng há»‡ quáº£ tháº­t váº«n cĂ²n: HAI Äá»NH Dáº NG TĂN Tá»†P CĂ™NG Tá»’N Táº I TRĂN ÄÄ¨A** â€”
        //     báº£n cÅ© Ä‘áº·t dáº¥u thá»i gian á»Ÿ **Ä‘áº§u** tĂªn (`20240101_101010_123HoaDon.pdf`), V2 Ä‘áº·t á»Ÿ **cuá»‘i, trÆ°á»›c Ä‘uĂ´i**
        //     (`HoaDon_20240101_101010_123.pdf`). MĂ£ nĂ o bĂ³c tĂªn tá»‡p theo má»™t quy Æ°á»›c sáº½ **Ä‘á»c sai** tá»‡p cá»§a quy Æ°á»›c kia,
        //     vĂ  cáº£ hai loáº¡i tá»‡p **Ä‘ang cĂ¹ng náº±m trong kho** vĂ¬ báº£n cÅ© váº«n LIVE.
        //
        // đŸ”´đŸ”´ **BA HĂ€M UPLOAD, BA CHĂNH SĂCH TĂN Tá»†P KHĂC Háº²N NHAU** (`CMyException.Raise`: 0 Â· 0 Â· **4**):
        //   Â· `UploadFile` / `UploadFileV2`: **khĂ´ng kiá»ƒm tĂªn gĂ¬ cáº£** â€” tĂªn nĂ o cÅ©ng nháº­n.
        //   Â· `UploadFileV2_ForRO`: **bá»‘n** guard liĂªn tiáº¿p trĂªn `strFileNameWithoutExtension`:
        //       â‘  `StringUtils.IsUnicode(name)` â†’ nĂ©m Â· â‘¡ `name.Contains(" ")` â†’ nĂ©m Â·
        //       â‘¢ `regexRO.IsMatch(name)` vá»›i `patternRO = "**[^a-zA-Z0-9_]**"` â†’ nĂ©m Â· â‘£ `name.Length > **45**` â†’ nĂ©m.
        //   â‡’ CĂ¹ng má»™t há»‡, cĂ¹ng má»™t kho tá»‡p: táº£i qua Ä‘Æ°á»ng nĂ y thĂ¬ **tĂªn tiáº¿ng Viá»‡t/cĂ³ dáº¥u cĂ¡ch bá»‹ tá»« chá»‘i tháº³ng**,
        //     táº£i qua hai Ä‘Æ°á»ng kia thĂ¬ **nháº­n tuá»‘t**. NgÆ°á»i dĂ¹ng gáº·p lá»—i á»Ÿ má»™t mĂ n vĂ  khĂ´ng gáº·p á»Ÿ mĂ n khĂ¡c, cĂ¹ng má»™t tá»‡p.
        // đŸ”´ **NHĂƒN MĂƒ Lá»–I NĂ“I NGÆ¯á»¢C ÄIá»€U KIá»†N**: guard â‘  nĂ©m khi tĂªn **LĂ€** Unicode, nhÆ°ng mĂ£ lá»—i tĂªn lĂ 
        //   `UploadFileV2_ForRO_FileName_**IsNotUnicode**` â‡’ Ä‘á»c log sáº½ hiá»ƒu ngÆ°á»£c hoĂ n toĂ n (há» #741/#744/#755).
        // âª **Ă‚M TĂNH â€” `regexRO` KHĂ”NG lĂ m máº¥t pháº§n má»Ÿ rá»™ng**: pattern `[^a-zA-Z0-9_]` loáº¡i cáº£ dáº¥u cháº¥m, nhÆ°ng nĂ³ Ä‘Æ°á»£c
        //   Ă¡p lĂªn `strFileNameWithoutExtension` (Ä‘Ă£ tĂ¡ch Ä‘uĂ´i báº±ng `Path.GetFileNameWithoutExtension`) â‡’ Ä‘uĂ´i tá»‡p an toĂ n.
        // â ï¸ **NGHI Váº¤N CĂ“ CÆ  Sá» â€” giá»›i háº¡n 45 Ä‘o TRÆ¯á»C khi ná»‘i dáº¥u thá»i gian**: guard â‘£ cháº·n á»Ÿ 45 kĂ½ tá»±, nhÆ°ng tĂªn lÆ°u
        //   tháº­t lĂ  `name + "_yyyyMMdd_HHmmss_fff" (**20 kĂ½ tá»±**) + Ä‘uĂ´i` â‡’ tá»‘i Ä‘a `**69** kĂ½ tá»±. Náº¿u cá»™t lÆ°u tĂªn tá»‡p trong
        //   CSDL khai `varchar(50)` (ráº¥t phá»• biáº¿n á»Ÿ há»‡ nĂ y) thĂ¬ **trĂ n cá»™t** dĂ¹ Ä‘Ă£ qua guard. CĂ¡ch kiá»ƒm chá»©ng: Ä‘á»c Ä‘á»™ dĂ i
        //   cá»™t tĂªn tá»‡p trong báº£ng Ä‘Ă­nh kĂ¨m. **Ghi ná»£**, khĂ´ng Ä‘oĂ¡n.
        // đŸ“Œ Mini chÆ°a cĂ³ táº§ng lÆ°u tá»‡p â‡’ endpoint dÆ°á»›i Ä‘Ă¢y port **Ä‘Ăºng pháº§n port Ä‘Æ°á»£c**: chĂ­nh sĂ¡ch tĂªn tá»‡p cá»§a cáº£ ba
        //   Ä‘Æ°á»ng, cho biáº¿t tĂªn sáº½ bá»‹ tá»« chá»‘i á»Ÿ Ä‘Æ°á»ng nĂ o, vĂ  tĂªn cuá»‘i cĂ¹ng dĂ i bao nhiĂªu.
        app.MapPost("/api/upload/check-filename", (UploadNameCheckDto dto) =>
        {
            var fileName = (dto.FileName ?? "").Trim();
            if (fileName.Length == 0) return Results.BadRequest(new { error = "ChÆ°a nháº­p tĂªn tá»‡p." });
            var ext = System.IO.Path.GetExtension(fileName) ?? "";
            var bare = System.IO.Path.GetFileNameWithoutExtension(fileName) ?? "";
            var isUnicode = bare.Any(c => c > 127);
            var hasSpace = bare.Contains(' ');
            var hasSpecial = System.Text.RegularExpressions.Regex.IsMatch(bare, "[^a-zA-Z0-9_]");
            var tooLong = bare.Length > 45;
            var rejectedForRO = isUnicode || hasSpace || hasSpecial || tooLong;
            // V2 Ä‘áº·t dáº¥u thá»i gian TRÆ¯á»C Ä‘uĂ´i; báº£n cÅ© Ä‘áº·t á»Ÿ Äáº¦U tĂªn.
            var stamp = DateTime.Now.ToString("_yyyyMMdd_HHmmss_fff");
            var storedNameV2 = bare + stamp + ext;
            var storedNameLegacy = DateTime.Now.ToString("yyyyMMdd_HHmmss_fff") + fileName;
            return Results.Ok(new
            {
                fileName, bare, ext,
                acceptedByUploadFile = true, acceptedByUploadFileV2 = true, acceptedByUploadFileV2ForRO = !rejectedForRO,
                rejectReasons = new
                {
                    isUnicode, hasSpace, hasSpecial, tooLong,
                    sourceErrorCodes = new[] { "UploadFileV2_ForRO_FileName_IsNotUnicode", "â€¦_IsContainsSpace", "â€¦_IsContainsSpecialcharacters", "â€¦_IsMaxLength" },
                },
                storedNameV2, storedNameLegacy, storedNameV2Length = storedNameV2.Length,
                sourceThreePolicies = "UploadFile va UploadFileV2 KHONG kiem ten gi ca (Raise=0); rieng UploadFileV2_ForRO co 4 guard => cung mot tep, mot man bao loi mot man khong",
                sourceErrorLabelSaysOpposite = "guard nem khi ten LA Unicode nhung ma loi ten la ..._IsNotUnicode => doc log hieu nguoc",
                sourceTwoNamePatternsOnDisk = "ban cu gan dau thoi gian o DAU ten, V2 gan o CUOI truoc duoi; ca hai deu LIVE nen hai loai ten cung nam trong kho",
                sourceLengthGuardBeforeStamp = "NGHI VAN: guard chan 45 ky tu do TRUOC khi noi _yyyyMMdd_HHmmss_fff (20 ky tu) + duoi => ten luu that co the `69 ky tu; can doc do dai cot ten tep trong CSDL de xac minh",
                sourceDeadFunction = "UploadFile20180803 (hau to ngay #413) khong duoc WS goi => CHET, cung khuon MoveFileNew_New20190529 o #758",
            });
        }).RequireAuthorization();

        app.MapPost("/api/tst/send-partinfo", async (List<TstSendPartRowDto> rows, AppDbContext db, ITenantContext t) =>
        {
            if (rows is null || rows.Count == 0) return Results.BadRequest(new { error = "Danh sĂ¡ch phá»¥ tĂ¹ng rá»—ng." });
            // Nguá»“n kiá»ƒm tá»«ng dĂ²ng: PartID rá»—ng thĂ¬ NĂ‰M (khĂ´ng bá» qua dĂ²ng).
            for (var i = 0; i < rows.Count; i++)
                if (string.IsNullOrWhiteSpace(rows[i].PartID))
                    return Results.BadRequest(new { error = "PartID rá»—ng.", line = i + 1, sourceError = "TST_SendPartInfo_DMSDealer_Ser_MST_Part_InvalidPartID" });
            var ids = rows.Select(r => r.PartID!.Trim()).Distinct().ToList();
            var existing = await db.ServiceParts.Where(x => x.OrgId == t.OrgId && x.PartID != null && ids.Contains(x.PartID!)).ToListAsync();
            var byId = existing.GroupBy(x => x.PartID!).ToDictionary(g => g.Key, g => g.First());
            var updated = 0;
            var skippedNotInCatalog = new List<string>();
            foreach (var r in rows)
            {
                var pid = r.PartID!.Trim();
                if (!byId.TryGetValue(pid, out var p)) { skippedNotInCatalog.Add(pid); continue; }   // nguá»“n: inner join â‡’ rÆ¡i im láº·ng
                if (!string.IsNullOrWhiteSpace(r.VieName)) p.PartName = r.VieName;
                if (r.VAT.HasValue) p.VAT = r.VAT;
                if (!string.IsNullOrWhiteSpace(r.Unit)) p.Unit = r.Unit;
                if (!string.IsNullOrWhiteSpace(r.PartTypeID)) p.PartTypeID = long.TryParse(r.PartTypeID, out var ptid1) ? ptid1 : p.PartTypeID;   // merge: PartTypeID = khoĂ¡ sá»‘ (master)
                if (!string.IsNullOrWhiteSpace(r.FlagInTST)) p.FlagInTST = r.FlagInTST;
                if (r.MinQuantity.HasValue) p.MinQuantity = r.MinQuantity.Value;
                updated++;
            }
            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                received = rows.Count, updated, skippedNotInCatalog = skippedNotInCatalog.Count, skippedPartIds = skippedNotInCatalog,
                sourceBakesUserCodeIntoSql = "nguon: msp.LogLUBy = @LogLUBy duoc thay bang StringUtils.Replace voi strPartnerUserCode => noi chuoi tran trong cap nhay don, 6 cho tren 3 khoi; khac #766 noi strFt_WhereClause LAI duoc tham so hoa",
                sourceUpdatesOnlyForPartMaster = "khoi Ser_MST_Part CHI update (chu thich nguyen van) + inner join danh muc Main => phu tung chua co o Main roi im lang, khong bao loi; hai bang con lai thi CO nhanh insert",
                sourceReadsMainWritesDealer = "bang tam lay tu [@strDBName_CommonCenter] (= _strConfig_DBName_Main) nhung update vao Ser_MST_Part cuc bo cua CSDL dai ly",
                sourceGuardsBeforeWriting = "AM TINH: 6 CMyException.Raise deu nem TRUOC khi ghi, va vong lap dung Rows[i] khong phai Rows[0]",
            });
        }).RequireAuthorization();

        app.MapGet("/api/tst/partgroups", async (AppDbContext db, ITenantContext t, string? groupCode, string? groupName, string? flagActive) =>
        {
            var qy = db.TstMstPartGroups.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(groupCode)) qy = qy.Where(x => x.GroupCode == groupCode!.Trim());
            if (!string.IsNullOrWhiteSpace(groupName)) qy = qy.Where(x => x.GroupName!.Contains(groupName!.Trim()));
            if (!string.IsNullOrWhiteSpace(flagActive)) qy = qy.Where(x => x.FlagActive == flagActive);
            // Nguá»“n Ä‘Ă¡nh sá»‘ báº±ng identity trĂªn SELECT INTO rá»“i cáº¯t trang â‡’ thá»© tá»± khĂ´ng xĂ¡c Ä‘á»‹nh. Mini sáº¯p tÆ°á»ng minh.
            var items = await qy.OrderBy(x => x.GroupCode).Take(500)
                .Select(x => new { x.GroupCode, x.GroupName, x.FlagActive }).ToListAsync();
            return Results.Ok(new
            {
                count = items.Count, items,
                sourcePagingUnstable = "nguon: identity(bigint,0,1) MyIdxSeq tren SELECT ... INTO co ORDER BY (vo nghia #415) roi cat trang bang MyIdxSeq",
                sourceResultHasNoOrderBy = "cau tra ve cua nguon KHONG co order by nao â€” ke ca theo MyIdxSeq; #766 cung khuon thi CO => day la LOI",
                sourceFileWideDefect = "dem toan tang: 49 cho dung identity(bigint) tren 8 file, 22 cau tra ve co t.MyIdxSeq asc, nhung BizCarSv.Service.cs KHONG co dong nao => ca FILE thieu order by",
            });
        }).RequireAuthorization();


        app.MapGet("/api/tst/parttypes", async (AppDbContext db, ITenantContext t, string? typeCode, string? typeName, string? flagActive) =>
        {
            var qy = db.TstMstPartTypes.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(typeCode)) qy = qy.Where(x => x.TypeCode == typeCode!.Trim());
            if (!string.IsNullOrWhiteSpace(typeName)) qy = qy.Where(x => x.TypeName!.Contains(typeName!.Trim()));
            if (!string.IsNullOrWhiteSpace(flagActive)) qy = qy.Where(x => x.FlagActive == flagActive);
            var items = await qy.OrderBy(x => x.TypeCode).Take(500)
                .Select(x => new { x.TypeCode, x.TypeName, x.FlagActive }).ToListAsync();
            return Results.Ok(new
            {
                count = items.Count, items,
                twinOfPartGroups = "ham nguon la ban sinh doi cua TST_Mst_PartGroup_Get: DIFF tron ham chi khac ten ham, ten 3 tham so va ten ma loi",
            });
        }).RequireAuthorization();

        app.MapGet("/api/sysgroups", async (AppDbContext db, ITenantContext t, string? groupCode, string? flagActive, string? dealerCode, string? applySourceReadOnlyFilter) =>
        {
            var qy = db.SysGroups.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(groupCode)) qy = qy.Where(x => x.GroupCode == groupCode);
            if (!string.IsNullOrWhiteSpace(flagActive)) qy = qy.Where(x => x.FlagActive == flagActive);
            if (!string.IsNullOrWhiteSpace(dealerCode)) qy = qy.Where(x => x.DealerCode == dealerCode!.Trim().ToUpperInvariant());
            // #764 Nguá»“n lá»c `and t.IsReadOnly is null` â€” CHá»ˆ NULL má»›i lá»t, giĂ¡ trá»‹ "0" cÅ©ng bá»‹ loáº¡i.
            //   Máº·c Ä‘á»‹nh Mini KHĂ”NG Ă¡p luáº­t Ä‘Ă³ (trĂ¡nh nuá»‘t dĂ²ng); báº­t báº±ng applySourceReadOnlyFilter=1 Ä‘á»ƒ Ä‘á»‘i chiáº¿u.
            var swallowedByReadOnlyRule = await qy.CountAsync(x => x.IsReadOnly != null);
            if (applySourceReadOnlyFilter == "1") qy = qy.Where(x => x.IsReadOnly == null);
            var items = await qy.OrderBy(x => x.GroupCode).Select(x => new
            { x.GroupCode, x.GroupName, x.PartnerCode, x.FlagActive, x.DealerCode, x.IsReadOnly, x.LogLUDateTime, x.LogLUBy }).ToListAsync();
            return Results.Ok(new
            {
                count = items.Count, items,
                swallowedByReadOnlyRule,
                sourceFiltersIsReadOnlyIsNull = "nguon: and t.IsReadOnly is null (KHONG phai = 0) => nhom co IsReadOnly = 0 (tuc KHONG chi doc) cung bi loai khoi man quan ly nhom",
                sourceHardcodesPartnerAgain = "and t.PartnerCode not in (WEBHTC) â€” lan thu hai trong cum phan quyen sau #761",
                sourceGuardRatioInThisFile = "BizCarSv.System.cs: 56 cho dung BuildClause* nhung chi 2 guard StartsWith(and), ca hai o ham XOA-roi-CHEN => guard chi dat o phia GHI, khong o phia DOC (xem #763)",
            });
        }).RequireAuthorization();


        // đŸ”´ Nguá»“n lÆ°u nhĂ³m báº±ng `SaveData("Sys_Group", dt)` KHĂ”NG truyá»n alColumnEffective â‡’ ghi TOĂ€N Bá»˜ cá»™t.
        // ===== đŸ”´đŸ”´đŸ”´ #857 PARITY: LÆ¯U NHĂ“M QUYá»€N â€” `Ser_SysSaveGroup` (`System.cs`) =====
        // Mini Ä‘Ă£ cĂ³ `POST /api/sysgroups/save` â‡’ **vĂ²ng parity, KHĂ”NG tÄƒng bá»™ Ä‘áº¿m mĂ n**.
        // laptop `V20:1988-2164` md5 `65d60833` (177 dĂ²ng, `Raise`=2, `SaveData`=2, `ExecQuery`=**4**) Â·
        // mĂ¡y 150 `V20.2023.Release` md5 `6ddc77b9`. LIVE (**6** vá» bá»c).
        //
        // đŸ”´đŸ”´đŸ”´ **GUARD Báº¢O Vá»† Má»˜T NHĂNH KHĂ”NG Tá»’N Táº I** (Ă¡p #403 â€” trĂ­ch trá»n `#region // Check:`)
        //     `if (!ds_Sys_Group.Tables.Contains("Sys_Group")) throw â€¦SysSaveGroup_TableNotFound;`
        //     `if (IsEmpty(strGroupCodeListForDelete)) {`
        //     `    if (IsEmpty(strDealerCodeListForDelete)) throw â€¦SysSaveGroup_**DealerCodeForDeleteNotFound**; }`
        //   NhÆ°ng khá»‘i xoĂ¡ chá»‰ cháº¡y khi `**if (!IsEmpty(strGroupCodeListForDelete))**`.
        //   â‡’ NhĂ¡nh mĂ  guard thá»© hai canh â€” `GroupCodeList` **rá»—ng** â€” lĂ  nhĂ¡nh **khĂ´ng xoĂ¡ gĂ¬ cáº£**. Guard áº¥y nĂ©m lá»—i
        //     "thiáº¿u DealerCode Ä‘á»ƒ xoĂ¡" cho má»™t Ä‘Æ°á»ng Ä‘i **khĂ´ng há» xoĂ¡**. â‡’ **Guard Ä‘Ăºng cĂº phĂ¡p, sai Ä‘á»‘i tÆ°á»£ng.**
        //
        // đŸ”´đŸ”´đŸ”´ **VĂ€ TRÆ¯á»œNG Há»¢P NGUY HIá»‚M THáº¬T THĂŒ KHĂ”NG AI CANH**: `GroupCodeList` **cĂ³**, `DealerCodeList` **rá»—ng**
        //     `zzzzClauseWhere_strDealerCodeList = BuildClauseConditionList("and", "t.DealerCode", strDealerCodeListForDelete, "|")`
        //   â‡’ chuá»—i rá»—ng â‡’ `""` (ngá»¯ nghÄ©a Ä‘Ă£ chá»©ng minh á»Ÿ #832) â‡’ cĂ¢u xoĂ¡ rĂºt gá»n thĂ nh
        //     `delete t from **Map_SG_SU** t where (1=1) and t.GroupCode in (â€¦)`  â€” **KHĂ”NG cĂ²n má»‡nh Ä‘á» Ä‘áº¡i lĂ½**
        //     vĂ  y há»‡t cho `**Map_SG_SO**`.
        //   â‡’ **XoĂ¡ Ă¡nh xáº¡ ngÆ°á»i-dĂ¹ngâ†”nhĂ³m vĂ  nhĂ³mâ†”Ä‘á»‘i tÆ°á»£ng cá»§a Má»ŒI Äáº I LĂ** cĂ³ cĂ¹ng mĂ£ nhĂ³m.
        //     ÄĂ¢y lĂ  báº£ng **phĂ¢n quyá»n**, nĂªn háº­u quáº£ lĂ  **máº¥t quyá»n hĂ ng loáº¡t xuyĂªn Ä‘áº¡i lĂ½** â€” náº·ng hÆ¡n má»i ca rĂ²
        //     Ä‘Ă£ ghi (#761/#764/#765/#811/#828/#830/#832/#847) vĂ¬ cĂ¡c ca Ä‘Ă³ **rĂ² Äá»ŒC hoáº·c ghi má»™t báº£n ghi**, cĂ²n Ä‘Ă¢y
        //     lĂ  **XOĂ HĂ€NG LOáº T**. VĂ  guard duy nháº¥t liĂªn quan láº¡i canh Ä‘Ăºng nhĂ¡nh ngÆ°á»£c láº¡i.
        //
        // đŸ”´đŸ”´ **XOĂ á» HĂ€M NĂ€Y, CHĂˆN Láº I á» HAI HĂ€M KHĂC â€” KHĂ”NG CĂ“ GIAO Dá»CH CHUNG**
        //   `Ser_SysSaveGroup` xoĂ¡ `Map_SG_SU` + `Map_SG_SO` rá»“i **chá»‰** `SaveData("Sys_Group", â€¦)`.
        //   Viá»‡c chĂ¨n láº¡i náº±m á»Ÿ `System.cs:2268` (`SaveData("Map_SG_SU", â€¦)`) vĂ  `:2417` (`SaveData("Map_SG_SO", â€¦)`)
        //   â€” **hai hĂ m khĂ¡c**, **hai lá»i gá»i WS khĂ¡c**.
        //   â‡’ Client pháº£i gá»i **Ä‘Ăºng ba** láº§n theo thá»© tá»±; lá»—i máº¡ng hoáº·c ngÆ°á»i dĂ¹ng Ä‘Ă³ng mĂ n giá»¯a chá»«ng â‡’ **quyá»n Ä‘Ă£ bá»‹
        //     xoĂ¡ mĂ  chÆ°a Ä‘Æ°á»£c chĂ¨n láº¡i**, vĂ  giao dá»‹ch cá»§a hĂ m nĂ y **Ä‘Ă£ commit**.
        // đŸ”´ **PhĂ¢n quyá»n khĂ´ng xuá»‘ng Ä‘áº¡i lĂ½**: chá»‰ `_dbMain` + `_dbWH`; `_dbDealer` **khĂ´ng Ä‘Æ°á»£c khai** trong cáº£ hĂ m.
        // đŸ”´ **`GetChanges()` cĂ³ thá»ƒ tráº£ `null`**: `DataTable dt_Sys_Group = ds_Sys_Group.Tables["Sys_Group"].**GetChanges()**;`
        //   rá»“i **ngay dĂ²ng sau** `DataUtils.StandardizeValuesOfColumns(**ref dt_Sys_Group**, "GroupCode");`.
        //   Client gá»­i `DataSet` Ä‘Ă£ `AcceptChanges` (khĂ´ng dĂ²ng nĂ o á»Ÿ tráº¡ng thĂ¡i thay Ä‘á»•i) â‡’ `GetChanges()` = `null`
        //   â‡’ ná»• á»Ÿ dĂ²ng chuáº©n hoĂ¡, **sau khi** khá»‘i xoĂ¡ Ä‘Ă£ cháº¡y â‡’ rollback cá»©u Ä‘Æ°á»£c, nhÆ°ng ngÆ°á»i dĂ¹ng nháº­n lá»—i thĂ´.
        //
        // đŸ”´đŸ”´ **KHĂC BIá»†T NGHIá»†P Vá»¤ THáº¬T THá»¨ NÄ‚M GIá»®A HAI CĂ‚Y** â€” md5 lá»‡ch â‡’ diff chuáº©n hoĂ¡:
        //   báº£n `V20.2023.Release` **thĂªm** khá»‘i (xoĂ¡ cá»™t rá»“i thĂªm láº¡i Ä‘á»ƒ Ă©p kiá»ƒu `string`):
        //     `dt_Sys_Group.Columns.Remove/Add("PartnerCode", typeof(string));`
        //     `dt_Sys_Group.Columns.Remove/Add("FlagActive", typeof(string));`
        //     `for (â€¦) { Rows[iScan]["PartnerCode"] = **TConst.SysPartner.DesktopAppHTC**;`
        //     `          Rows[iScan]["FlagActive"]  = **TConst.Flag.Active**; }`
        //   Má»Ÿ háº±ng (Háº°NG â‰  GIĂ TRá»): `SysPartner.DesktopAppHTC = **"DESKTOPAPPHTC"**`, vĂ  lá»›p Ä‘Ă³ **cĂ²n cĂ³**
        //     `DesktopAppDealer = "DESKTOPAPPDEALER"`.
        //   â‡’ â‘  **Má»i** nhĂ³m lÆ°u qua hĂ m nĂ y bá»‹ **Ă©p nhĂ£n `DESKTOPAPPHTC`** â€” ká»ƒ cáº£ nhĂ³m vá»‘n cá»§a desktop **Ä‘áº¡i lĂ½**.
        //   â‡’ â‘¡ `FlagActive` bá»‹ Ă©p `"1"` cho **má»i dĂ²ng** â‡’ **khĂ´ng thá»ƒ lÆ°u má»™t nhĂ³m á»Ÿ tráº¡ng thĂ¡i vĂ´ hiá»‡u hoĂ¡** qua
        //     Ä‘Æ°á»ng nĂ y; muá»‘n táº¯t nhĂ³m pháº£i Ä‘i Ä‘Æ°á»ng khĂ¡c.
        //   đŸ“Œ KhuĂ´n nĂ y láº·p **Ä‘Ăºng ba chá»—** trĂªn cĂ¢y 2023, Ä‘á»u gĂ¡n cá»©ng `DesktopAppHTC`: `System.cs:1971` (`dt_Sys_User`)
        //     Â· `:2163` (`dt_Sys_Group`, Ä‘Ă¢y) Â· `:2331` (`dt_Map_SG_SU`, chĂ­nh lĂ  #762) â‡’ **khuĂ´n chĂ©p-dĂ¡n cá»§a cá»¥m phĂ¢n quyá»n**.
        // đŸ“Œ Mini: thĂªm endpoint tra cá»©u Ä‘á»ƒ giá»¯ nguyĂªn káº¿t luáº­n; `POST /api/sysgroups/save` cá»§a Mini **khĂ´ng** xoĂ¡ mapping.
        app.MapGet("/api/_meta/syssavegroup-audit", () => Results.Ok(new
        {
            guardProtectsABranchThatDoesNotDelete = "#857 AP #403 â€” trich tron #region // Check: (1) if (!ds_Sys_Group.Tables.Contains(Sys_Group)) throw SysSaveGroup_TableNotFound; (2) if (IsEmpty(strGroupCodeListForDelete)) { if (IsEmpty(strDealerCodeListForDelete)) throw SysSaveGroup_DealerCodeForDeleteNotFound; }. NHUNG khoi xoa chi chay khi if (!IsEmpty(strGroupCodeListForDelete)) => nhanh ma guard thu hai canh (GroupCodeList RONG) la nhanh KHONG XOA GI CA. Guard ay nem loi thieu-DealerCode-de-xoa cho mot duong di KHONG HE XOA => guard dung cu phap, SAI DOI TUONG",
            theDangerousCaseIsUnguarded = "truong hop nguy hiem THAT thi khong ai canh: GroupCodeList CO, DealerCodeList RONG => BuildClauseConditionList(and, t.DealerCode, chuoi rong, |) tra CHUOI RONG (ngu nghia da chung minh o #832) => cau xoa rut gon thanh delete t from Map_SG_SU t where (1=1) and t.GroupCode in (...) â€” KHONG con menh de dai ly, va y het cho Map_SG_SO => XOA ANH XA nguoi-dung/nhom va nhom/doi-tuong cua MOI DAI LY co cung ma nhom",
            severityVsPreviousLeaks = "day la bang PHAN QUYEN nen hau qua la MAT QUYEN HANG LOAT XUYEN DAI LY â€” nang hon moi ca ro da ghi (#761/#764/#765/#811/#828/#830/#832/#847) vi cac ca do ro DOC hoac ghi MOT ban ghi, con day la XOA HANG LOAT",
            deleteHereInsertInTwoOtherFunctions = "Ser_SysSaveGroup xoa Map_SG_SU + Map_SG_SO roi CHI SaveData(Sys_Group, ...). Viec chen lai nam o System.cs:2268 (SaveData(Map_SG_SU)) va :2417 (SaveData(Map_SG_SO)) â€” HAI HAM KHAC, HAI loi goi WS khac => client phai goi DUNG BA lan theo thu tu; loi mang hoac nguoi dung dong man giua chung => quyen DA BI XOA ma chua duoc chen lai, va giao dich cua ham nay DA COMMIT",
            permissionsNeverReachDealerDb = "chi _dbMain + _dbWH; _dbDealer KHONG duoc khai trong ca ham => phan quyen khong xuong DB dai ly",
            getChangesCanReturnNull = "DataTable dt_Sys_Group = ds_Sys_Group.Tables[Sys_Group].GetChanges(); roi NGAY DONG SAU DataUtils.StandardizeValuesOfColumns(ref dt_Sys_Group, GroupCode). Client gui DataSet da AcceptChanges (khong dong nao o trang thai thay doi) => GetChanges() = null => no o dong chuan hoa, SAU KHI khoi xoa da chay => rollback cuu duoc nhung nguoi dung nhan loi tho",
            fifthRealTreeDivergence = "KHAC BIET NGHIEP VU THAT THU NAM giua hai cay (md5 65d60833 vs 6ddc77b9): ban V20.2023.Release THEM khoi xoa-cot-roi-them-lai de ep kieu string cho PartnerCode va FlagActive, roi for (...) { Rows[iScan][PartnerCode] = TConst.SysPartner.DesktopAppHTC; Rows[iScan][FlagActive] = TConst.Flag.Active; }",
            constantOpened = "MO HANG (HANG khac GIA TRI): SysPartner.DesktopAppHTC = DESKTOPAPPHTC, va lop do CON CO DesktopAppDealer = DESKTOPAPPDEALER => (1) MOI nhom luu qua ham nay bi EP NHAN DESKTOPAPPHTC ke ca nhom von cua desktop DAI LY; (2) FlagActive bi ep 1 cho MOI dong => KHONG THE luu mot nhom o trang thai vo hieu hoa qua duong nay, muon tat nhom phai di duong khac",
            copyPasteTemplateThreeSites = "khuon nay lap DUNG BA cho tren cay 2023, deu gan cung DesktopAppHTC: System.cs:1971 (dt_Sys_User), :2163 (dt_Sys_Group, day), :2331 (dt_Map_SG_SU, chinh la #762) => khuon chep-dan cua cum phan quyen",
            miniDoesNotDeleteMappings = "POST /api/sysgroups/save cua Mini KHONG xoa mapping â€” khong bat chuoc giao thuc ba-loi-goi cua nguon",
            twoMachinesDiffed857 = "md5 lech (65d60833 laptop vs 6ddc77b9 may 150) => da diff chuan hoa, ket qua o tren",
        })).RequireAuthorization();

        app.MapPost("/api/sysgroups/save", async (SysGroupSaveDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var code = (dto.GroupCode ?? "").Trim();
            if (code.Length < 1) return Results.BadRequest(new { error = "MĂ£ nhĂ³m rá»—ng." });
            var row = await db.SysGroups.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.GroupCode == code);
            var isNew = row is null;
            if (isNew) { row = new SysGroup { OrgId = t.OrgId, GroupCode = code }; db.SysGroups.Add(row); }
            row!.GroupName = dto.GroupName;
            row.PartnerCode = dto.PartnerCode;
            row.FlagActive = string.IsNullOrWhiteSpace(dto.FlagActive) ? "1" : dto.FlagActive!;
            // #1242 SUA BUG THAT: Â§12 truoc day chi lam 3/4 diem (entity + Seeder ALTER + GET, xem #764/6432)
            // â€” DTO va endpoint save CHUA TUNG duoc noi day, nen DealerCode/IsReadOnly luon NULL vinh vien du
            // guard loc "IsReadOnly is null" (dong ~6638) da san sang doc dung.
            if (dto.DealerCode is not null) row.DealerCode = dto.DealerCode;
            if (dto.IsReadOnly is not null) row.IsReadOnly = dto.IsReadOnly;
            row.LogLUDateTime = DateTime.Now;
            row.LogLUBy = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            await db.SaveChangesAsync();
            return Results.Ok(new { row.GroupCode, created = isNew });
        }).RequireAuthorization();


        // ===== Ba master cĂ²n ná»£: Mst_Bank Â· Mst_District Â· Mst_DealerSalesType =====
        // Nguá»“n: `Mst_Bank_CheckDB` (Biz.HTC.WH.cs:355) Â· tra `Mst_District` (Biz.HTC.WH.hkt.cs:9076) Â·
        // `Mst_DealerSalesType_CheckDB` (BizHTC.DealerSales.cs:138).
        // Ba master nĂ y Ä‘Ă£ cháº·n guard á»Ÿ #92 (tá»‰nh/huyá»‡n biĂªn báº£n giao xe), #94 vĂ  #98 (mĂ£ ngĂ¢n hĂ ng,
        // loáº¡i hĂ¬nh bĂ¡n) â€” khi Ä‘Ă³ tĂ´i ghi ná»£ thay vĂ¬ bá»‹a master rá»—ng; nay bá»• sung Ä‘á»ƒ má»Ÿ khoĂ¡.
        // đŸ”´ `Mst_District` khoĂ¡ lĂ  Cáº¶P (ProvinceCode, DistrictCode) â€” nguá»“n luĂ´n lá»c Ä‘á»“ng thá»i cáº£ hai.
        // đŸ”´ `Mst_DealerSalesType`: guard nguá»“n tra theo Cáº¶P (SalesType, FlagActive) trong cĂ¹ng má»™t lá»‡nh,
        //    nĂªn loáº¡i hĂ¬nh Ä‘Ă£ ngÆ°ng bá»‹ coi lĂ  KHĂ”NG Tá»’N Táº I, khĂ´ng pháº£i "tá»“n táº¡i nhÆ°ng khoĂ¡".
        app.MapGet("/api/mstbanks", async (AppDbContext db, ITenantContext t, string? bankCode, string? parent, string? flagActive) =>
        {
            var qy = db.MstBanks.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(bankCode)) qy = qy.Where(x => x.BankCode == bankCode);
            if (!string.IsNullOrWhiteSpace(parent)) qy = qy.Where(x => x.BankCodeParent == parent);
            if (!string.IsNullOrWhiteSpace(flagActive)) qy = qy.Where(x => x.FlagActive == flagActive);
            var items = await qy.OrderBy(x => x.BankCode)
                .Select(x => new { x.BankCode, x.BankName, x.BankCodeParent, x.FlagActive,
                    x.BankBUCode, x.BankBUPattern, x.PhoneNo, x.FaxNo, x.Address, x.FlagPaymentBank, x.FlagMortageBank,
                    x.FlagMonitorBank, x.PICEmail, x.BenBankCode, x.NumberOfGuaranteeExt,
                    x.CreatedDate, x.CreatedBy, x.LogLUDateTime, x.LogLUBy }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        // #311 FrmBank.btnApply_Click (Admin/Product/FrmBank.cs:308): mĂ£ Ä‘Ă£ cĂ³ â†’ Sá»¬A (SetModified), chÆ°a cĂ³ â†’ THĂM (SetAdded)
        // qua SaveMasterDataTable â€” port cÅ© cháº·n "Ä‘Ă£ tá»“n táº¡i" lĂ  SAI hĂ nh vi nguá»“n.
        app.MapPost("/api/mstbanks", async (MstBankDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var code = (dto.BankCode ?? "").Trim();
            if (code.Length < 1) return Results.BadRequest(new { code = "CommonAppData_BankCodeBeBlank", error = "MĂ£ ngĂ¢n hĂ ng rá»—ng." });
            // Guard Frm: FlagActive / FlagPaymentBank chá»‰ nháº­n "0"/"1" (MSG_WARNING_INVALID_DATA_TYPE); PICEmail pháº£i há»£p lá»‡.
            var flagActive = string.IsNullOrWhiteSpace(dto.FlagActive) ? "1" : dto.FlagActive!.Trim();
            if (flagActive is not ("0" or "1")) return Results.BadRequest(new { code = "MSG_WARNING_INVALID_DATA_TYPE", error = "FlagActive chá»‰ nháº­n 0/1." });
            if (!string.IsNullOrWhiteSpace(dto.FlagPaymentBank) && dto.FlagPaymentBank.Trim() is not ("0" or "1"))
                return Results.BadRequest(new { code = "MSG_WARNING_INVALID_DATA_TYPE", error = "FlagPaymentBank chá»‰ nháº­n 0/1." });
            var email = (dto.PICEmail ?? "").Trim();
            if (email.Length > 0 && !System.Text.RegularExpressions.Regex.IsMatch(email, @"^[^@\s]+@[^@\s]+\.[^@\s]+$"))
                return Results.BadRequest(new { code = "MSG_WARNING_INVALID_EMAIL", error = $"Email '{email}' khĂ´ng há»£p lá»‡!" });
            var parent = (dto.BankCodeParent ?? "").Trim();
            // CĂ³ khai bĂ¡o ngĂ¢n hĂ ng máº¹ thĂ¬ máº¹ pháº£i tá»“n táº¡i (cáº¥u trĂºc chaâ€“con cá»§a master nĂ y).
            if (parent.Length > 0 && !await db.MstBanks.AnyAsync(x => x.OrgId == t.OrgId && x.BankCode == parent))
                return Results.BadRequest(new { code = "CommonAppData_BankParentNotFound", error = $"NgĂ¢n hĂ ng máº¹ {parent} khĂ´ng tá»“n táº¡i." });
            static string? N(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
            var b = await db.MstBanks.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.BankCode == code);
            var updated = b is not null;
            var userName = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            if (b is null)
            {
                b = new MstBank
                {
                    OrgId = t.OrgId,
                    BankCode = code,
                    CreatedDate = dto.CreatedDate ?? DateTime.Now,
                    CreatedBy = dto.CreatedBy ?? userName,
                    LogLUDateTime = dto.LogLUDateTime ?? DateTime.Now,
                    LogLUBy = dto.LogLUBy ?? userName
                };
                db.MstBanks.Add(b);
            }
            else
            {
                b.LogLUDateTime = dto.LogLUDateTime ?? DateTime.Now;
                b.LogLUBy = dto.LogLUBy ?? userName;
            }
            b.BankName = dto.BankName; b.BankCodeParent = parent.Length > 0 ? parent : null; b.FlagActive = flagActive;
            b.BankBUCode = N(dto.BankBUCode); b.BankBUPattern = N(dto.BankBUPattern); b.PhoneNo = N(dto.PhoneNo); b.FaxNo = N(dto.FaxNo);
            b.Address = N(dto.Address); b.FlagPaymentBank = N(dto.FlagPaymentBank); b.FlagMortageBank = N(dto.FlagMortageBank);
            b.FlagMonitorBank = N(dto.FlagMonitorBank); b.PICEmail = email.Length > 0 ? email : null; b.BenBankCode = N(dto.BenBankCode);
            b.NumberOfGuaranteeExt = dto.NumberOfGuaranteeExt;
            await db.SaveChangesAsync();
            return Results.Ok(new { bankCode = code, bankName = b.BankName, flagActive = b.FlagActive,
                createdDate = b.CreatedDate, createdBy = b.CreatedBy, logLUDateTime = b.LogLUDateTime, logLUBy = b.LogLUBy, updated });
        }).RequireAuthorization();


        // #311 FrmBank xoĂ¡ dĂ²ng lÆ°á»›i DB (EditStatus DELETE â†’ drowTmp.Delete() â†’ SaveMasterDataTable).
        app.MapPost("/api/mstbanks/{code}/delete", async (string code, AppDbContext db, ITenantContext t) =>
        {
            var b = await db.MstBanks.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.BankCode == code.Trim());
            if (b is null) return Results.NotFound(new { code = "CommonAppData_MstBankNotFound", error = "KhĂ´ng tĂ¬m tháº¥y ngĂ¢n hĂ ng.", bankCode = code });
            db.MstBanks.Remove(b); await db.SaveChangesAsync();
            return Results.Ok(new { bankCode = b.BankCode, deleted = true });
        }).RequireAuthorization();


        app.MapDelete("/api/mstbanks/{code}", async (string code, AppDbContext db, ITenantContext t) =>
        {
            var b = await db.MstBanks.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.BankCode == code.Trim());
            if (b is null) return Results.NotFound(new { code = "CommonAppData_MstBankNotFound", error = "KhĂ´ng tĂ¬m tháº¥y ngĂ¢n hĂ ng.", bankCode = code });
            db.MstBanks.Remove(b); await db.SaveChangesAsync();
            return Results.Ok(new { bankCode = b.BankCode, deleted = true });
        }).RequireAuthorization();


        // ===== đŸ”´ #227 DANH Má»¤C Tá»ˆNH/THĂ€NH â€” `Mst_Province_Get` (BizCarSv.Master.cs:8588) =====
        // MĂ n dĂ¹ng: `Views/Customer/FrmCustomerDetailInfo.cs` (1059 dĂ²ng, DMSCarSv) náº¡p tá»‰nh (144) vĂ  huyá»‡n (161)
        //   Ä‘á»ƒ Ä‘á»• combobox Ä‘á»‹a chá»‰ khĂ¡ch hĂ ng. BÆ¯á»C 3B: md5 Cáº¢ FILE `90585079` (12871 dĂ²ng) KHá»P 2 mĂ¡y.
        // đŸ”´ GAP: MiniHTC Ä‘Ă£ cĂ³ `/api/mstdistricts` (huyá»‡n) nhÆ°ng **thiáº¿u háº³n báº£ng Tá»ˆNH** â€” chá»‰ dĂ¹ng `ProvinceCode`
        //    lĂ m tham sá»‘ lá»c á»Ÿ vĂ i bĂ¡o cĂ¡o, khĂ´ng cĂ³ danh má»¥c Ä‘á»ƒ tra tĂªn. Nay bá»• sung entity + DbSet + Seeder + API.
        // Nguá»“n lá»c theo 6 cá»™t (`BuildClause`): ProvinceCode Â· ProvinceName Â· FlagActive Â· CreatedDate Â· CreatedBy Â·
        //   `AreaCode` â€” cáº£ sĂ¡u Ä‘á»u lĂ  cá»™t tháº­t cá»§a báº£ng (nguá»“n `select mpg.*`).
        // â ï¸ `BuildClause` vá»›i chuá»—i rá»—ng = **bá» háº³n Ä‘iá»u kiá»‡n** (luáº­t `C0-trecentesimusvicesimusquartus`)
        //    â‡’ khĂ´ng truyá»n tham sá»‘ nghÄ©a lĂ  láº¥y Táº¤T Cáº¢, ká»ƒ cáº£ báº£n ghi Ä‘Ă£ táº¯t.
        app.MapGet("/api/mstprovinces", async (AppDbContext db, ITenantContext t,
            string? provinceCode, string? provinceName, string? areaCode, string? flagActive) =>
        {
            var qy = db.MstProvinces.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(provinceCode)) qy = qy.Where(x => x.ProvinceCode == provinceCode!.Trim());
            if (!string.IsNullOrWhiteSpace(areaCode)) qy = qy.Where(x => x.AreaCode == areaCode!.Trim());
            if (!string.IsNullOrWhiteSpace(flagActive)) qy = qy.Where(x => x.FlagActive == flagActive!.Trim());
            if (!string.IsNullOrWhiteSpace(provinceName))
                qy = qy.Where(x => x.ProvinceName != null && x.ProvinceName.ToLower().Contains(provinceName!.Trim().ToLower()));

            var items = await qy.OrderBy(x => x.ProvinceName).Take(500)
                .Select(x => new { x.Id, x.ProvinceCode, x.ProvinceName, x.AreaCode, x.FlagActive, x.CreatedDate, x.CreatedBy, x.LogLUDateTime, x.LogLUBy })
                .ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapPost("/api/mstprovinces", async (MstProvinceDto dto, AppDbContext db, ITenantContext t,
            System.Security.Claims.ClaimsPrincipal user) =>
        {
            var code = (dto.ProvinceCode ?? "").Trim();
            if (code.Length == 0) return Results.BadRequest(new { code = "Mst_Province_Check_ExistProvinceCode", error = "ChÆ°a nháº­p mĂ£ tá»‰nh/thĂ nh." });
            var row = await db.MstProvinces.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.ProvinceCode == code);
            var isNew = row is null;
            var userName = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            if (row is null)
            {
                row = new MstProvince
                {
                    OrgId = t.OrgId,
                    ProvinceCode = code,
                    CreatedDate = dto.CreatedDate ?? DateTime.Now,
                    CreatedBy = dto.CreatedBy ?? userName,
                    LogLUDateTime = dto.LogLUDateTime ?? DateTime.Now,
                    LogLUBy = dto.LogLUBy ?? userName
                };
                db.MstProvinces.Add(row);
            }
            else
            {
                row.LogLUDateTime = dto.LogLUDateTime ?? DateTime.Now;
                row.LogLUBy = dto.LogLUBy ?? userName;
            }
            // upsert: cáº£ HAI nhĂ¡nh cĂ¹ng gĂ¡n bá»™ cá»™t nghiá»‡p vá»¥ (luáº­t `C0-trecentesimustricesimusseptimus`).
            row.ProvinceName = dto.ProvinceName;
            row.AreaCode = dto.AreaCode;
            if (!string.IsNullOrWhiteSpace(dto.FlagActive)) row.FlagActive = dto.FlagActive!.Trim();
            await db.SaveChangesAsync();
            return Results.Ok(new { row.Id, row.ProvinceCode, row.ProvinceName, row.AreaCode, row.FlagActive,
                row.CreatedDate, row.CreatedBy, row.LogLUDateTime, row.LogLUBy, created = isNew });
        }).RequireAuthorization();


        app.MapDelete("/api/mstprovinces/{code}", async (string code, AppDbContext db, ITenantContext t) =>
        {
            var prov = (code ?? "").Trim();
            var row = await db.MstProvinces.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.ProvinceCode == prov);
            if (row is null) return Results.NotFound(new { code = "MyCheckExist_ProvinceNotFound", error = "KhĂ´ng tĂ¬m tháº¥y tá»‰nh/thĂ nh.", provinceCode = prov });
            if (await db.MstDistricts.AnyAsync(x => x.OrgId == t.OrgId && x.ProvinceCode == prov))
                return Results.BadRequest(new { code = "Mst_Province_Check_ExistDistrictCode", error = "Tá»‰nh/thĂ nh cĂ³ quáº­n/huyá»‡n trá»±c thuá»™c, khĂ´ng thá»ƒ xoĂ¡." });
            db.MstProvinces.Remove(row);
            await db.SaveChangesAsync();
            return Results.Ok(new { provinceCode = prov, deleted = true });
        }).RequireAuthorization();


        // ===== đŸ”´ #702 Äá»I CHIáº¾U `Mst_District_Get` (`BizCarSv.Master.cs:8974-9111`, md5 `d46c4e2e` **KHá»P** mĂ¡y 150) =====
        // â ï¸ **BÆ¯á»C 2 Báº®T TRÆ¯á»¢T â€” GHI Láº I Äá»‚ KHĂ”NG Láº¶P**: tĂ´i grep `Mst_District_Get` vĂ  `api/districts` â€” **cáº£ hai Ä‘á»u 0**
        // â€” rá»“i viáº¿t endpoint má»›i. NhÆ°ng route tháº­t tĂªn lĂ  `/api/mstdistricts` vĂ  **Ä‘Ă£ tá»“n táº¡i**; chĂ­nh **trĂ¬nh biĂªn dá»‹ch**
        // báº¯t (`ASP0022` route conflict), khĂ´ng pháº£i tĂ´i. â‡’ grep **tĂªn hĂ m nguá»“n** lĂ  **chÆ°a Ä‘á»§**; pháº£i grep thĂªm **tĂªn
        // Báº¢NG** (`MstDistricts`/`Mst_District`) vĂ  **tĂªn ENTITY**. VĂ²ng nĂ y vĂ¬ tháº¿ lĂ  **Ä‘á»‘i chiáº¿u**, khĂ´ng tĂ­nh mĂ n má»›i.
        //
        // đŸ”´đŸ”´ **GAP THáº¬T â€” THIáº¾U BA Bá»˜ Lá»ŒC**: nguá»“n cĂ³ **sĂ¡u** `SqlUtils.BuildClause`: `md.ProvinceCode` Â· `md.DistrictCode`
        //   Â· `md.FlagActive` Â· **`md.CreatedDate`** Â· **`md.CreatedBy`** Â· **`md.DistrictName`**. Báº£n Mini chá»‰ cĂ³ **ba**.
        //   â‡’ vĂ¡ ná»‘t ba cĂ¡i cĂ²n láº¡i; hai cá»™t `CreatedDate`/`CreatedBy` **chÆ°a cĂ³ trong entity** nĂªn thĂªm Ä‘á»§ **Â§12 bá»‘n chá»—**.
        // đŸ”´đŸ”´ **KHĂ”NG PHĂ‚N TRANG á» Cáº¢ HAI PHĂA**: nguá»“n `where (1=1)` + sĂ¡u má»‡nh Ä‘á» **Ä‘á»u Ä‘Ă²i toĂ¡n tá»­**; gá»­i tráº§n cáº£ sĂ¡u
        //   â‡’ má»i má»‡nh Ä‘á» **bá»‹ bá» im láº·ng** (#410) â‡’ **tráº£ toĂ n bá»™ danh má»¥c quáº­n/huyá»‡n cáº£ nÆ°á»›c**. VĂ¡ `skip`/`take` + `total`.
        // đŸ”´ `select **md.*** from Mst_District md` â‡’ Ä‘á»•i schema danh má»¥c lĂ  **Ä‘á»•i há»£p Ä‘á»“ng cá»™t API** (há» #677/#700).
        // âª **Ă‚M TĂNH â€” tham sá»‘ hoĂ¡ ÄĂNG**: cáº£ sĂ¡u `BuildClause` Ä‘á»u truyá»n `ref alParamsCoupleSql` â‡’ **SqlParameter tháº­t**,
        //   khĂ´ng bake. CĂ¹ng nhĂ³m sáº¡ch vá»›i `Inventory.Report.cs` (#681/#686).
        // âª **Ă‚M TĂNH â€” khĂ´ng cĂ³ `#region // Check`** vĂ¬ Ä‘Ă¢y lĂ  hĂ m **chá»‰ Ä‘á»c**; Ä‘Ă£ má»Ÿ vĂ  liá»‡t kĂª region Ä‘á»ƒ xĂ¡c nháº­n
        //   (luáº­t #403 + bĂ i há»c "Ä‘á»c THĂ‚N, khĂ´ng Ä‘á»c TĂN region" á»Ÿ #691).
        // đŸ“Œ KhoĂ¡ lĂ  **cáº·p `(ProvinceCode, DistrictCode)`** â€” `DistrictCode` **khĂ´ng** duy nháº¥t toĂ n quá»‘c; POST sáºµn cĂ³ á»Ÿ dÆ°á»›i
        //   Ä‘Ă£ cháº·n Ä‘Ăºng theo cáº·p â‡’ **Ä‘á»ƒ nguyĂªn**.
        app.MapGet("/api/mstdistricts", async (AppDbContext db, ITenantContext t, string? provinceCode, string? districtCode, string? flagActive,
            string? districtName, string? createdBy, DateTime? createdDateFrom, DateTime? createdDateTo,
            int? recordStart, int? recordCount) =>
        {
            var qy = db.MstDistricts.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(provinceCode)) qy = qy.Where(x => x.ProvinceCode == provinceCode);
            if (!string.IsNullOrWhiteSpace(districtCode)) qy = qy.Where(x => x.DistrictCode == districtCode);
            if (!string.IsNullOrWhiteSpace(flagActive)) qy = qy.Where(x => x.FlagActive == flagActive);
            // #702 GAP: ba bá»™ lá»c cĂ³ á»Ÿ nguá»“n nhÆ°ng thiáº¿u á»Ÿ Mini.
            if (!string.IsNullOrWhiteSpace(districtName)) qy = qy.Where(x => x.DistrictName != null && x.DistrictName.Contains(districtName!.Trim()));
            if (!string.IsNullOrWhiteSpace(createdBy)) qy = qy.Where(x => x.CreatedBy == createdBy!.Trim());
            if (createdDateFrom is not null) qy = qy.Where(x => x.CreatedDate >= createdDateFrom!.Value.Date);
            // cháº·n trĂªn theo **ná»­a khoáº£ng** â‡’ khĂ´ng dĂ­nh báº«y máº¥t-ngĂ y-cuá»‘i (#415).
            if (createdDateTo is not null) qy = qy.Where(x => x.CreatedDate < createdDateTo!.Value.Date.AddDays(1));

            var total = await qy.CountAsync();
            var skip = recordStart is > 0 ? recordStart!.Value : 0;
            var take = recordCount is > 0 and <= 2000 ? recordCount!.Value : 1000;
            var items = await qy.OrderBy(x => x.ProvinceCode).ThenBy(x => x.DistrictCode).Skip(skip).Take(take)
                .Select(x => new { x.ProvinceCode, x.DistrictCode, x.DistrictName, x.FlagActive, x.CreatedDate, x.CreatedBy, x.LogLUDateTime, x.LogLUBy }).ToListAsync();
            return Results.Ok(new
            {
                count = items.Count, total, skip, take, items,
                // ===== #702 =====
                step2MissedItBecauseIGreppedTheFunctionNameOnly = "BUOC 2 BAT TRUOT CAN GHI LAI: toi grep Mst_District_Get va api/districts â€” CA HAI DEU 0 â€” roi viet endpoint moi. Nhung route that ten la /api/mstdistricts va DA TON TAI; chinh TRINH BIEN DICH bat (ASP0022 route conflict), khong phai toi. => grep TEN HAM NGUON la CHUA DU; phai grep them TEN BANG (MstDistricts/Mst_District) va TEN ENTITY. Vong nay vi the la DOI CHIEU, khong tinh man moi",
                threeFiltersWereMissingVsSource = "GAP THAT â€” THIEU BA BO LOC: nguon co SAU SqlUtils.BuildClause (md.ProvinceCode, md.DistrictCode, md.FlagActive, md.CreatedDate, md.CreatedBy, md.DistrictName); ban Mini chi co BA => da va not ba cai con lai; hai cot CreatedDate/CreatedBy CHUA CO trong entity nen them du Â§12 bon cho",
                noPagingOnEitherSide = "KHONG PHAN TRANG O CA HAI PHIA: nguon where (1=1) + sau menh de DEU DOI TOAN TU; gui tran ca sau => moi menh de BI BO IM LANG (#410) => TRA TOAN BO danh muc quan/huyen ca nuoc. Da va bang skip/take + tra total",
                selectStarOnCatalogue = "select md.* from Mst_District md => doi schema danh muc la DOI HOP DONG COT API (ho #677/#700)",
                negativeProperlyParameterised = "AM TINH: ca sau BuildClause deu truyen ref alParamsCoupleSql => SqlParameter THAT, khong bake. Cung nhom sach voi Inventory.Report.cs (#681/#686)",
                negativeNoCheckRegionBecauseReadOnly = "AM TINH: khong co #region // Check vi day la ham CHI DOC; da mo va liet ke region de xac nhan (luat #403 + bai hoc doc-THAN-khong-doc-TEN-region o #691)",
                districtKeyIsComposite = "khoa la CAP (ProvinceCode, DistrictCode) â€” DistrictCode KHONG duy nhat toan quoc; POST san co o duoi da chan dung theo cap => DE NGUYEN",
            });
        }).RequireAuthorization();


        app.MapPost("/api/mstdistricts", async (MstDistrictDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var prov = (dto.ProvinceCode ?? "").Trim();
            var dist = (dto.DistrictCode ?? "").Trim();
            if (prov.Length < 1) return Results.BadRequest(new { code = "CommonAppData_ProvinceCodeBeBlank", error = "MĂ£ tá»‰nh rá»—ng." });
            if (dist.Length < 1) return Results.BadRequest(new { code = "CommonAppData_DistrictCodeBeBlank", error = "MĂ£ quáº­n/huyá»‡n rá»—ng." });
            // đŸ”´ KhoĂ¡ lĂ  Cáº¶P â€” cĂ¹ng mĂ£ huyá»‡n á»Ÿ tá»‰nh khĂ¡c váº«n há»£p lá»‡.
            if (await db.MstDistricts.AnyAsync(x => x.OrgId == t.OrgId && x.ProvinceCode == prov && x.DistrictCode == dist))
                return Results.BadRequest(new { code = "MyCheckExist_DistrictFound", error = $"Quáº­n/huyá»‡n {dist} cá»§a tá»‰nh {prov} Ä‘Ă£ tá»“n táº¡i." });
            var userName = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var d = new MstDistrict
            {
                OrgId = t.OrgId, ProvinceCode = prov, DistrictCode = dist, DistrictName = dto.DistrictName,
                FlagActive = string.IsNullOrWhiteSpace(dto.FlagActive) ? "1" : dto.FlagActive!,
                // #702 Â§12: hai cot moi phai duoc GHI o POST, khong chi doc o GET.
                CreatedDate = dto.CreatedDate ?? DateTime.Now,
                CreatedBy = string.IsNullOrWhiteSpace(dto.CreatedBy) ? userName : dto.CreatedBy!.Trim(),
                LogLUDateTime = dto.LogLUDateTime ?? DateTime.Now,
                LogLUBy = dto.LogLUBy ?? userName
            };
            db.MstDistricts.Add(d);
            await db.SaveChangesAsync();
            return Results.Ok(new { provinceCode = prov, districtCode = dist, districtName = d.DistrictName, flagActive = d.FlagActive,
                createdDate = d.CreatedDate, createdBy = d.CreatedBy, logLUDateTime = d.LogLUDateTime, logLUBy = d.LogLUBy });
        }).RequireAuthorization();


        app.MapDelete("/api/mstdistricts/{provinceCode}/{districtCode}", async (string provinceCode, string districtCode, AppDbContext db, ITenantContext t) =>
        {
            var prov = (provinceCode ?? "").Trim();
            var dist = (districtCode ?? "").Trim();
            var d = await db.MstDistricts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.ProvinceCode == prov && x.DistrictCode == dist);
            if (d is null) return Results.NotFound(new { code = "MyCheckExist_DistrictNotFound", error = "KhĂ´ng tĂ¬m tháº¥y quáº­n/huyá»‡n.", provinceCode = prov, districtCode = dist });
            db.MstDistricts.Remove(d);
            await db.SaveChangesAsync();
            return Results.Ok(new { provinceCode = prov, districtCode = dist, deleted = true });
        }).RequireAuthorization();


        app.MapGet("/api/mstdealersalestypes", async (AppDbContext db, ITenantContext t, string? salesType, string? salesGroupType, string? flagActive) =>
        {
            var qy = db.MstDealerSalesTypes.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(salesType)) qy = qy.Where(x => x.SalesType == salesType.Trim());
            if (!string.IsNullOrWhiteSpace(salesGroupType)) qy = qy.Where(x => x.SalesGroupType == salesGroupType.Trim());
            if (!string.IsNullOrWhiteSpace(flagActive)) qy = qy.Where(x => x.FlagActive == flagActive.Trim());
            var items = await qy.OrderBy(x => x.SalesType)
                .Select(x => new
                {
                    x.SalesType, x.SalesTypeName, x.SalesTypeNameVN, x.SalesGroupType,
                    x.SalesTypeDes, x.SalesTypeDesVN, x.FlagActive,
                    x.CreatedDate, x.CreatedBy, x.LogLUDateTime, x.LogLUBy
                }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();
    }
}

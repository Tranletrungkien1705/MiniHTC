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
    internal static void MapLegacyPart24(this WebApplication app)
    {

        // đŸ”´ Sá»­a dĂ²ng xe trong lá»‡nh â€” `CarDeliveryOrderDetailUpdate_New20181119` (50893-51010): sá»­a ngĂ y xuáº¥t kho
        //    + ghi chĂº giao xe cá»§a Má»˜T xe. Guard theo `ConfirmStatus` cá»§a DĂ’NG (`"P,A"`), KHĂ”NG theo tráº¡ng thĂ¡i lá»‡nh.
        app.MapPost("/api/deliveryorders/{no}/cars/{vin}", async (string no, string vin, DoCarUpdateDto dto, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim().ToUpperInvariant(); vin = vin.Trim().ToUpperInvariant();
            var o = await db.DeliveryOrders.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DoNo == no);
            if (o is null) return Results.NotFound(new { error = "CommonAppData_CarDeliveryOrderNotFound", no });
            var c = await db.DeliveryOrderCars.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DoId == o.Id && x.Vin == vin);
            if (c is null) return Results.NotFound(new { error = "CommonAppData_CarDeliveryOrderDetailNotFound", no, vin });
            if (c.ConfirmStatus is not ("P" or "A"))
                return Results.BadRequest(new { error = "CommonAppData_CarDeliveryOrderDetailConfirmStatusNotMatched", confirmStatus = c.ConfirmStatus });
            c.DeliveryOutDate = dto.DeliveryOutDate; c.DeliveryRemark = dto.DeliveryRemark;
            await db.SaveChangesAsync();
            return Results.Ok(new { o.DoNo, c.Vin, c.DeliveryOutDate, c.DeliveryRemark });
        }).RequireAuthorization();


        // đŸ”´ XoĂ¡ dĂ²ng xe khá»i lá»‡nh â€” `CarDeliveryOrderDetailDelete_New20181119` (51059-51400).
        //    Nguá»“n cháº·n xoĂ¡ báº±ng **4 rĂ ng buá»™c háº¡ nguá»“n** rá»“i má»›i xoĂ¡; xoĂ¡ xong náº¿u lá»‡nh KHĂ”NG cĂ²n dĂ²ng nĂ o
        //    thĂ¬ **xoĂ¡ luĂ´n header** (ká»¹ thuáº­t lá»c ngÆ°á»£c trong SQL), vĂ  tráº£ xe vá» cho phĂ©p Ä‘á»•i VIN.
        app.MapDelete("/api/deliveryorders/{no}/cars/{vin}", async (string no, string vin, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            no = no.Trim().ToUpperInvariant(); vin = vin.Trim().ToUpperInvariant();
            var o = await db.DeliveryOrders.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DoNo == no);
            if (o is null) return Results.NotFound(new { error = "CommonAppData_CarDeliveryOrderNotFound", no });
            var c = await db.DeliveryOrderCars.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DoId == o.Id && x.Vin == vin);
            if (c is null) return Results.NotFound(new { error = "CommonAppData_CarDeliveryOrderDetailNotFound", no, vin });

            // (1) ÄĂ£ cĂ³ yĂªu cáº§u váº­n chuyá»ƒn tham chiáº¿u chĂ­nh lá»‡nh nĂ y (nguá»“n: `Sto_TranspReqDtl.RefOrdNo = DO`,
            //     loáº¡i CARTRANSPORT, tráº¡ng thĂ¡i dĂ²ng khĂ´ng thuá»™c R/C).
            //     â ï¸ `TransportReqCar` cá»§a MiniHTC CHÆ¯A cĂ³ cá»™t tráº¡ng thĂ¡i dĂ²ng â‡’ táº¡m lá»c theo VIN + sá»‘ lá»‡nh; Ä‘Ă£ ghi ná»£.
            if (await db.TransportReqCars.AnyAsync(x => x.OrgId == t.OrgId && x.Vin == vin && x.DoNo == no))
                return Results.BadRequest(new { error = "CarDeliveryOrderDetailDelete_ExistTranspReqNo" });
            // (2) ÄĂ£ lĂªn báº£ng kĂª hoĂ¡ Ä‘Æ¡n (nguá»“n kiá»ƒm `InvoiceListCode`).
            if (await db.InvoiceLines.AnyAsync(x => x.OrgId == t.OrgId && x.Vin == vin))
                return Results.BadRequest(new { error = "CarDeliveryOrderDetailDelete_ExistInvoiceListCode" });
            // (3) DĂ²ng Ä‘Ă£ xĂ¡c nháº­n (A) hoáº·c hoĂ n táº¥t (F) thĂ¬ cĂ²n pháº£i sáº¡ch há»“ sÆ¡ Ä‘Äƒng kĂ½ xe (`Car_DocReqDtl`).
            if (c.ConfirmStatus is "A" or "F" && await db.DocReqCars.AnyAsync(x => x.OrgId == t.OrgId && x.Vin == vin))
                return Results.BadRequest(new { error = "CarDeliveryOrderDetailDelete_ExistCar_DocReqDtl" });
            // (4) ÄĂ£ cĂ³ yĂªu cáº§u báº£o hiá»ƒm (`Ins_InsuranceReqDtl`).
            if (await db.InsuranceReqDtls.AnyAsync(x => x.OrgId == t.OrgId && x.VIN == vin))
                return Results.BadRequest(new { error = "CarDeliveryOrderDetailDelete_ExistIns_InsuranceReqDtl" });

            db.DeliveryOrderCars.Remove(c);
            await db.SaveChangesAsync();
            // Nguá»“n xoĂ¡ luĂ´n header khi lá»‡nh khĂ´ng cĂ²n dĂ²ng nĂ o.
            var left = await db.DeliveryOrderCars.CountAsync(x => x.OrgId == t.OrgId && x.DoId == o.Id);
            var headerRemoved = false;
            if (left == 0) { db.DeliveryOrders.Remove(o); headerRemoved = true; await db.SaveChangesAsync(); }
            // âœ… #197 TRáº¢ Ná»¢: nguá»“n cĂ²n `update Car_Car set FlagAllowChangeVIN = '1'` (tráº£ xe vá» cho phĂ©p Ä‘á»•i VIN).
            //    Cá»™t Ä‘Ă£ cĂ³ á»Ÿ `CarVinMaster` tá»« lÆ°á»£t nĂ y â‡’ ghi tháº­t thay vĂ¬ Ä‘á»ƒ ná»£.
            var freed = false;
            var cvm = await db.CarVinMasters.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.VIN == vin);
            if (cvm is not null)
            {
                cvm.FlagAllowChangeVIN = "1";
                cvm.LogLUDateTime = DateTime.Now;
                cvm.LogLUBy = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
                freed = true;
                await db.SaveChangesAsync();
            }
            return Results.Ok(new { no, vin, carsLeft = left, headerRemoved, flagAllowChangeVinSet = freed });
        }).RequireAuthorization();

        // ===== #B64 Há»¢P NHáº¤T SONG TRĂ™NG `Tkhq`/`CtTkhq` (ca thá»© 8) â€” cá»¥m `/api/tkhqs` trá» vá» `CtTkhq*` =====
        // Hai thá»±c thá»ƒ cĂ¹ng Ă¡nh xáº¡ **`CT_TKHQ`** vĂ  **cĂ¹ng khoĂ¡ nghiá»‡p vá»¥ `DeclarationNo`**; cáº£ hai Ä‘á»u Ä‘ang
        // Ä‘Æ°á»£c ghi (`db.Tkhqs.Add` `:32471`, `db.CtTkhqs.Add` `:31176`) â‡’ tá» khai vĂ o **hai báº£ng khĂ¡c nhau**.
        // đŸ”´ **`Tkhq` lĂ  thá»±c thá»ƒ Bá»A**, Ä‘á»‘i chiáº¿u writer tháº­t cá»§a nguá»“n (`Biz.HTC.WH.cs:37860-37917`,
        //    `SaveData("CT_TKHQ", â€¦)`) â€” cá»™t nguá»“n Ä‘Ăºng **6**: `DeclarationNo` Â· `OpenDate` Â· `PortCode` Â·
        //    `Remark` Â· `CreatedDate` Â· `CreatedBy`; báº£ng con lĂ  **VIN** (`dr["VIN"]`).
        //    â‡’ `CT_TKHQ` **KHĂ”NG cĂ³ `Status`** vĂ  **KHĂ”NG cĂ³ `ContractNo`**. Váº­y:
        //      Â· `Status = "Open" â†’ "Cleared"` lĂ  **tá»« vá»±ng Bá»A** â‡’ endpoint `POST /api/tkhqs/{no}/clear`
        //        (thĂ´ng quan) **khĂ´ng cĂ³ á»Ÿ nguá»“n** â‡’ **ÄĂƒ Gá» ** (cĂ¹ng loáº¡i vi pháº¡m Ä‘Ă£ gá»¡ á»Ÿ #B31, #B35).
        //      Â· `ContractNo` lĂ  **cá»™t ngoĂ i nguá»“n** â‡’ bá» khá»i guard báº¯t buá»™c.
        //      Â· Báº£ng con `TkhqPL` (packing list) **khĂ´ng pháº£i quan há»‡ cá»§a `CT_TKHQ`** á»Ÿ nguá»“n â€” quan há»‡ tháº­t lĂ 
        //        **VIN** (`CtTkhqVin`, Ä‘Ă£ cĂ³). `TkhqPL` giá»¯ láº¡i, **ngá»«ng ghi**.
        // â‡’ Cá»¥m `/api/tkhqs` nay Ä‘á»c/ghi **`CtTkhqs` + `CtTkhqVins`**, giá»¯ nguyĂªn Ä‘Æ°á»ng dáº«n Ä‘á»ƒ khĂ´ng vá»¡ lá»i gá»i cÅ©.
        //    `Tkhq`/`TkhqPL` giá»¯ láº¡i nhÆ°ng khĂ´ng cĂ²n Ä‘Æ°á»£c ghi (tiá»n lá»‡ `WholesaleDeal` #B09, `CtmVisit` #B62,
        //    `CBReq` #B63) â€” xoĂ¡ sáº½ máº¥t dá»¯ liá»‡u Ä‘Ă£ nháº­p.
        app.MapGet("/api/tkhqs", async (AppDbContext db, ITenantContext t, string? contract, string? declarationNo) =>
        {
            var q = db.CtTkhqs.Where(k => k.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(declarationNo))
            { var kk = declarationNo.Trim().ToUpperInvariant(); q = q.Where(k => k.DeclarationNo.Contains(kk)); }
            var items = await q.OrderByDescending(k => k.Id).Take(500).Select(k => new
            {
                k.DeclarationNo, k.PortCode, k.OpenDate, k.Remark, k.TaxPaymentDate, k.CreatedAt,    // #1257 Â§12
                vins = db.CtTkhqVins.Count(v => v.OrgId == t.OrgId && v.CtTkhqId == k.Id)
            }).ToListAsync();
            return Results.Ok(new
            {
                count = items.Count, items,
                droppedFilter = string.IsNullOrWhiteSpace(contract) ? null
                    : "Bo loc 'contract' KHONG dung duoc: CT_TKHQ cua nguon khong co cot ContractNo (writer Biz.HTC.WH.cs:37860-37917).",
                mergeNote = "#B64 hop nhat song trung ca 8: cum /api/tkhqs nay doc CtTkhqs (bang dung theo nguon CT_TKHQ). Tkhq/TkhqPL ngung ghi."
            });
        }).RequireAuthorization();


        app.MapPost("/api/tkhqs", async (TkhqDto dto, AppDbContext db, ITenantContext t) =>
        {
            if (string.IsNullOrWhiteSpace(dto.DeclarationNo)) return Results.BadRequest(new { error = "Cáº§n sá»‘ TKHQ (DeclarationNo)." });
            var no = dto.DeclarationNo.Trim().ToUpperInvariant();
            if (await db.CtTkhqs.AnyAsync(x => x.OrgId == t.OrgId && x.DeclarationNo == no))
                return Results.BadRequest(new { error = $"Sá»‘ TKHQ {no} Ä‘Ă£ tá»“n táº¡i." });
            // SĂ¡u cá»™t cá»§a writer nguá»“n; `ContractNo` KHĂ”NG cĂ³ á»Ÿ `CT_TKHQ` nĂªn khĂ´ng nháº­n lĂ m guard báº¯t buá»™c.
            var k = new CtTkhq
            {
                OrgId = t.OrgId, DeclarationNo = no, PortCode = dto.PortCode,
                OpenDate = dto.OpenDate ?? DateTime.Now, Remark = dto.Remark, CreatedAt = DateTime.Now
            };
            db.CtTkhqs.Add(k); await db.SaveChangesAsync();
            return Results.Ok(new
            {
                k.DeclarationNo, k.PortCode, k.OpenDate, k.Remark,
                columnsWritten = new[] { "DeclarationNo", "OpenDate", "PortCode", "Remark", "CreatedDate" },
                notPorted = "ContractNo va Status/ClearedAt KHONG co trong CT_TKHQ cua nguon - da bo. Quan he con cua CT_TKHQ la VIN (dung POST /api/cttkhqs de gan VIN), khong phai packing list."
            });
        }).RequireAuthorization();


        app.MapGet("/api/tkhqs/{no}/vins", async (string no, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim().ToUpperInvariant();
            var k = await db.CtTkhqs.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DeclarationNo == no);
            if (k is null) return Results.NotFound(new { no });
            var vins = await db.CtTkhqVins.Where(v => v.OrgId == t.OrgId && v.CtTkhqId == k.Id)
                .Select(v => v.Vin).ToListAsync();
            return Results.Ok(new
            {
                k.DeclarationNo, k.OpenDate, k.TaxPaymentDate, count = vins.Count, vins,
                replacesNote = "Thay cho GET /api/tkhqs/{no}/pls cu: quan he that cua CT_TKHQ la VIN, khong phai packing list."
            });
        }).RequireAuthorization();

        // ===== ThÆ° tĂ­n dá»¥ng (LC â€” port 1:1 FrmNewLC/FrmMngLC, DMSales.Foton) =====
        app.MapGet("/api/lcs", async (AppDbContext db, ITenantContext t, string? status, string? contract) =>
        {
            var q = db.LettersOfCredit.Where(l => l.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(status)) q = q.Where(l => l.Status == status);
            if (!string.IsNullOrWhiteSpace(contract)) q = q.Where(l => l.ContractNo.Contains(contract.ToUpper()));
            var now = DateTime.Now;
            var items = await q.OrderByDescending(l => l.Id).Take(500).Select(l => new
            { l.LCNo, l.ContractNo, l.BankName, l.Amount, l.OpenDate, l.ExpiryDate, l.Status, expired = l.ExpiryDate != null && l.ExpiryDate < now && l.Status == "Open" }).ToListAsync();
            return Results.Ok(new { count = items.Count, totalAmount = items.Sum(x => x.Amount), items });
        }).RequireAuthorization();


        app.MapPost("/api/lcs", async (LcDto dto, AppDbContext db, ITenantContext t) =>
        {
            // guard Ä‘Ăºng FrmNewLC: cáº§n ContractNo, LCNo, BankName
            if (string.IsNullOrWhiteSpace(dto.ContractNo)) return Results.BadRequest(new { error = "Cáº§n sá»‘ há»£p Ä‘á»“ng (ContractNo)." });
            if (string.IsNullOrWhiteSpace(dto.LCNo)) return Results.BadRequest(new { error = "Cáº§n sá»‘ LC (LCNo)." });
            if (string.IsNullOrWhiteSpace(dto.BankName)) return Results.BadRequest(new { error = "Cáº§n ngĂ¢n hĂ ng (BankName)." });
            if (dto.ExpiryDate is DateTime ed && dto.OpenDate is DateTime od && ed < od)
                return Results.BadRequest(new { error = "NgĂ y háº¿t háº¡n pháº£i â‰¥ ngĂ y má»Ÿ." });
            var no = dto.LCNo.Trim().ToUpperInvariant();
            var l = await db.LettersOfCredit.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.LCNo == no);
            if (l is null) { l = new LetterOfCredit { OrgId = t.OrgId, LCNo = no }; db.LettersOfCredit.Add(l); }
            l.ContractNo = dto.ContractNo.Trim().ToUpperInvariant(); l.BankName = dto.BankName; l.Amount = dto.Amount;
            l.OpenDate = dto.OpenDate; l.ExpiryDate = dto.ExpiryDate; l.UpdatedAt = DateTime.Now;
            await db.SaveChangesAsync();
            return Results.Ok(new { l.LCNo, l.ContractNo, l.BankName, l.Amount });
        }).RequireAuthorization();


        app.MapPost("/api/lcs/{no}/close", async (string no, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim().ToUpperInvariant();
            var l = await db.LettersOfCredit.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.LCNo == no);
            if (l is null) return Results.NotFound(new { no });
            if (l.Status != "Open") return Results.BadRequest(new { error = "LC Ä‘Ă£ táº¥t toĂ¡n." });
            l.Status = "Closed"; l.UpdatedAt = DateTime.Now;
            await db.SaveChangesAsync();
            return Results.Ok(new { l.LCNo, status = l.Status });
        }).RequireAuthorization();


        // ===== Proforma Invoice nháº­p xe (Pi â€” port 1:1 FrmNewPI/FrmMngPI, DMSales.Foton) =====
        app.MapGet("/api/pis", async (AppDbContext db, ITenantContext t, string? status, string? flagAutoPL) =>
        {
            var q = db.Pis.Where(p => p.OrgId == t.OrgId);
            // â ï¸ #B35 â€” `status` lĂ  Tá»ª Vá»°NG Bá»A cá»§a port cÅ© (`Ord_PerformanceInvoice` khĂ´ng cĂ³ cá»™t tráº¡ng thĂ¡i).
            //    Giá»¯ tham sá»‘ Ä‘á»ƒ khĂ´ng vá»¡ lá»i gá»i cÅ©, nhÆ°ng cá» THáº¬T cá»§a nguá»“n lĂ  `FlagAutoPL`.
            if (!string.IsNullOrWhiteSpace(status)) q = q.Where(p => p.Status == status);
            if (!string.IsNullOrWhiteSpace(flagAutoPL)) q = q.Where(p => p.FlagAutoPL == flagAutoPL);
            var items = await q.OrderByDescending(p => p.Id).Take(500).Select(p => new
            {
                p.PiNo, p.RefNo, p.ProductionMonth, p.OrderMonth, p.ExpectedMonth, p.Status,
                p.FlagAutoPL, p.CreatedBy, p.CreatedAt,
                lines = db.PiLines.Count(l => l.OrgId == t.OrgId && l.PiId == p.Id),
                totalQty = db.PiLines.Where(l => l.OrgId == t.OrgId && l.PiId == p.Id).Sum(l => (int?)l.Quantity) ?? 0,
                totalAmount = db.PiLines.Where(l => l.OrgId == t.OrgId && l.PiId == p.Id).Sum(l => (decimal?)(l.Quantity * l.UnitPrice)) ?? 0
            }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        // ===== #B35 PORT Láº I 1:1 `OrderPICreate` (`FrmNewPIHMC`, 2010.HTC/Sales) â€” 8 GAP =====
        // Trace LIVE: `FrmNewPIHMC` â†’ `salesSv.InsertPi` (`SalesService.cs:7354`) â†’ WS `OrderPICreate`
        //   (`WSHTC.asmx.cs:7366`) â†’ `_biz.OrderPICreate_New20181119` (`Biz.HTC.WH.cs:29473`, **Vá» Bá»ŒC**)
        //   â†’ **`OrderPICreateX_New20181119`** (`:29242`) â€” guard vĂ  SQL tháº­t á»Ÿ Ä‘Ă¢y.
        //   â ï¸ **5 báº£n CHáº¾T** cĂ¹ng há» trong `Delete.BizHTC.Report.cs` (`:69871`, `:170758`, `:170887`,
        //      `:171005`, `:171134`) + báº£n trong `Biz.HTC.WH.Rel.20230823.cs` (**ngoĂ i `TERP.BizHTC.csproj`**).
        // Báº£ng nguá»“n: **`Ord_PerformanceInvoice`** / **`Ord_PerformanceInvoiceDetail`**.
        // đŸ”´ GAP 1 â€” **KHOĂ LĂ€ `RefNo` DO NGÆ¯á»œI DĂ™NG NHáº¬P**, guard `Length >= TConst.HTCConst.MinLengthCode` (=5).
        //    Port cÅ© tá»± sinh `PiNo = "PI"+timestamp` vĂ  coi `RefNo` lĂ  cá»™t phá»¥ â‡’ mĂ£ khĂ´ng tra Ä‘Æ°á»£c á»Ÿ há»‡ nguá»“n.
        // đŸ”´ GAP 2 â€” **Tá»ª Vá»°NG TRáº NG THĂI Bá»A**: `Ord_PerformanceInvoice` **khĂ´ng cĂ³ cá»™t tráº¡ng thĂ¡i**; cá» duy nháº¥t
        //    nguá»“n ghi lĂ  `FlagAutoPL = Flag.Active`. Port cÅ© Ä‘áº» `Draft â†’ Confirmed` **vĂ  má»™t nĂºt `/confirm`** â€”
        //    Ä‘Ăºng loáº¡i vi pháº¡m "cáº¥m tá»± cháº¿ nĂºt hoĂ n táº¥t / Ä‘áº» tráº¡ng thĂ¡i ngoĂ i tá»« vá»±ng nguá»“n". NĂºt Ä‘Ă£ bá»‹ **Gá» **.
        // đŸ”´ GAP 3 â€” **`LCTemp` Báº®T BUá»˜C** (`_InvalidDetailLCTemp`) vĂ  náº±m trong **khoĂ¡ dĂ²ng 5 thĂ nh pháº§n**
        //    `|RefNo||LCTemp||SpecCode||ModelCode||ColorCode|`. Port cÅ© thiáº¿u háº³n cá»™t nĂ y.
        // đŸ”´ GAP 4 â€” **`WorkOrderNo` Báº®T BUá»˜C**, `Length >= 5` (`_InvalidDetailWorkOrderNo`); port cÅ© Ä‘á»ƒ tuá»³ chá»n.
        // đŸ”´ GAP 5 â€” **`ModelCode` SUY RA tá»« `SpecCode`** (`dr["ModelCode"] = dt_Mst_CarSpec.Rows[0]["ModelCode"]`),
        //    KHĂ”NG láº¥y input; rá»“i cáº·p modelâ€“mĂ u pháº£i khá»›p master (`myCommon_CheckMatchingModelAndColor`).
        // đŸ”´ GAP 6 â€” nguá»“n chá»‰ cháº·n `Quantity < 0` â‡’ **dĂ²ng 0 xe Há»¢P Lá»†**; port cÅ© lá»c `> 0` â‡’ vá»©t Ă¢m tháº§m.
        // đŸ”´ GAP 7 â€” **ba má»‘c thĂ¡ng do CLIENT gá»­i** (service truyá»n cáº£ `OrderMonth`/`ProductionMonth`/
        //    `ExpectedMonth`, `SalesService.cs:7364-7372`); port cÅ© tá»± cháº¿ `ExpectedMonth = ProductionMonth + 1`.
        // đŸ”´ GAP 8 â€” **RBAC** `myCommon_CheckHTCDirect(â€¦, TConst.Flag.Active)` (`:29268`) lĂ  **DĂ’NG ACTIVE**.
        // â ï¸ Ná»¢ CĂ“ NHĂƒN: nguá»“n **KHĂ”NG ghi `UnitPrice`** á»Ÿ dĂ²ng PI (khĂ´ng cĂ³ trong khá»‘i gĂ¡n). Giá»¯ cá»™t Ä‘á»ƒ khĂ´ng máº¥t
        //    dá»¯ liá»‡u port cÅ©, nhÆ°ng ghi rĂµ lĂ  **cá»™t ngoĂ i nguá»“n**. VĂ  `ContractNo` nguá»“n Ä‘á»ƒ `DBNull` lĂºc táº¡o.
        app.MapPost("/api/pis", async (PiDto dto, AppDbContext db, ITenantContext t,
            System.Security.Claims.ClaimsPrincipal user, string? flagDirect) =>
        {
            // `myCommon_CheckHTCDirect(Flag.Active)` â€” dĂ²ng ACTIVE.
            if (flagDirect == "0")
                return Results.BadRequest(new { error = "Chá»‰ ngÆ°á»i dĂ¹ng HTC trá»±c tiáº¿p (FlagDirect='1') Ä‘Æ°á»£c táº¡o PI.", guard = "myCommon_CheckHTCDirect(Flag.Active)" });

            // `OrderPICreate_InvalidPIRefNo` â€” RefNo do NGÆ¯á»œI DĂ™NG nháº­p, tá»‘i thiá»ƒu `HTCConst.MinLengthCode` = 5.
            var refNo = (dto.RefNo ?? "").Trim().ToUpperInvariant();
            if (refNo.Length < 5)
                return Results.BadRequest(new { error = "Sá»‘ PI (RefNo) pháº£i cĂ³ Ă­t nháº¥t 5 kĂ½ tá»±.", guard = "OrderPICreate_InvalidPIRefNo" });
            if (await db.Pis.AnyAsync(x => x.OrgId == t.OrgId && x.PiNo == refNo))
                return Results.BadRequest(new { error = $"PI {refNo} Ä‘Ă£ tá»“n táº¡i!" });

            // `OrderPICreate_TableDetailBeBlank`
            var lines = (dto.Lines ?? new()).Where(l => !string.IsNullOrWhiteSpace(l.SpecCode)).ToList();
            if (lines.Count == 0) return Results.BadRequest(new { error = "ChÆ°a cĂ³ dĂ²ng chi tiáº¿t nĂ o.", guard = "OrderPICreate_TableDetailBeBlank" });
            if (dto.ProductionMonth is null) return Results.BadRequest(new { error = "Cáº§n ProductionMonth." });

            var now = DateTime.Now;
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";

            var seen = new HashSet<string>();
            var built = new List<PiLine>();
            foreach (var l in lines)
            {
                var spec = l.SpecCode.Trim().ToUpperInvariant();
                var color = (l.ColorCode ?? "").Trim().ToUpperInvariant();
                var lcTemp = (l.LCTemp ?? "").Trim();
                var wo = (l.WorkOrderNo ?? "").Trim();

                // `OrderPICreate_InvalidDetailLCTemp` â€” `Convert.ToString(dr["LCTemp"]).Trim().Length < 1`.
                if (lcTemp.Length < 1)
                    return Results.BadRequest(new { error = $"Spec {spec}: thiáº¿u LC táº¡m (LCTemp).", guard = "OrderPICreate_InvalidDetailLCTemp" });
                // `OrderPICreate_InvalidDetailQuantity` â€” cháº·n Ă‚M, **0 há»£p lá»‡**.
                if (l.Quantity < 0)
                    return Results.BadRequest(new { error = $"Spec {spec}: sá»‘ lÆ°á»£ng khĂ´ng há»£p lá»‡.", guard = "OrderPICreate_InvalidDetailQuantity" });
                // `OrderPICreate_InvalidDetailWorkOrderNo` â€” báº¯t buá»™c, tá»‘i thiá»ƒu 5 kĂ½ tá»±.
                if (wo.Length < 5)
                    return Results.BadRequest(new { error = $"Spec {spec}: sá»‘ lá»‡nh sáº£n xuáº¥t (WorkOrderNo) pháº£i cĂ³ Ă­t nháº¥t 5 kĂ½ tá»±.", guard = "OrderPICreate_InvalidDetailWorkOrderNo" });

                // `myCommon_CheckSpecCode(â€¦, Flag.Active)` rá»“i **SUY RA** ModelCode tá»« spec.
                var sp = await db.CarSpecs.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.SpecCode == spec && x.FlagActive == "1");
                if (sp is null) return Results.BadRequest(new { error = $"Spec {spec} khĂ´ng tá»“n táº¡i hoáº·c Ä‘Ă£ ngá»«ng hoáº¡t Ä‘á»™ng." });
                var model = sp.ModelCode;   // KHĂ”NG láº¥y tá»« input

                // `myCommon_CheckMatchingModelAndColor`
                if (color.Length > 0)
                {
                    var okColor = await db.MstCarColors.AnyAsync(x => x.OrgId == t.OrgId && x.ModelCode == model && x.ColorCode == color && x.FlagActive == "1");
                    if (!okColor) return Results.BadRequest(new { error = $"MĂ u {color} khĂ´ng thuá»™c model {model}.", specCode = spec });
                }

                // `OrderPICreate_DuplicateKeyDetail` â€” khoĂ¡ NÄ‚M thĂ nh pháº§n, cĂ³ `LCTemp`.
                var key = $"|{refNo}||{lcTemp}||{spec}||{model}||{color}|";
                if (!seen.Add(key))
                    return Results.BadRequest(new { error = $"DĂ²ng trĂ¹ng khoĂ¡ (LCTemp/Spec/Model/MĂ u): {lcTemp}/{spec}/{model}/{color}.", key });

                built.Add(new PiLine
                {
                    OrgId = t.OrgId, LCTemp = lcTemp, SpecCode = spec, ModelCode = model, ColorCode = color,
                    WorkOrderNo = wo, PortCode = l.PortCode, PlantCode = l.PlantCode,
                    Quantity = l.Quantity, UnitPrice = l.UnitPrice,
                    ContractNo = null   // nguá»“n gĂ¡n DBNull lĂºc táº¡o
                });
            }

            var p = new Pi
            {
                OrgId = t.OrgId,
                PiNo = refNo, RefNo = refNo,          // khoĂ¡ cá»§a nguá»“n CHĂNH LĂ€ RefNo
                OrderMonth = dto.OrderMonth,
                ProductionMonth = dto.ProductionMonth.Value,
                ExpectedMonth = dto.ExpectedMonth ?? dto.ProductionMonth.Value,   // client gá»­i; khĂ´ng tá»± cháº¿ +1
                FlagAutoPL = "1",                     // `Flag.Active` â€” cá» DUY NHáº¤T cá»§a Ä‘áº§u PI
                CreatedAt = now, CreatedBy = who
            };
            db.Pis.Add(p); await db.SaveChangesAsync();
            foreach (var b in built) { b.PiId = p.Id; db.PiLines.Add(b); }
            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                refNo = p.PiNo, p.OrderMonth, p.ProductionMonth, p.ExpectedMonth, p.FlagAutoPL, p.CreatedBy,
                lines = built.Count, totalQty = built.Sum(l => l.Quantity),
                rowKey = "|RefNo||LCTemp||SpecCode||ModelCode||ColorCode| â€” khoĂ¡ NÄ‚M thĂ nh pháº§n cá»§a nguá»“n",
                noStatusNote = "Ord_PerformanceInvoice KHĂ”NG cĂ³ cá»™t tráº¡ng thĂ¡i; luá»“ng táº¡o khĂ´ng ghi Status vĂ  lá»‡nh /confirm Ä‘Ă£ bá»‹ gá»¡.",
                debt = "Ná»¢: UnitPrice lĂ  cá»™t NGOĂ€I nguá»“n (nguá»“n khĂ´ng ghi Ä‘Æ¡n giĂ¡ á»Ÿ dĂ²ng PI); ContractNo Ä‘á»ƒ NULL, Ä‘iá»n khi gáº¯n há»£p Ä‘á»“ng ngoáº¡i."
            });
        }).RequireAuthorization();

        app.MapGet("/api/pis/{no}/lines", async (string no, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim().ToUpperInvariant();
            var p = await db.Pis.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.PiNo == no);
            if (p is null) return Results.NotFound(new { no });
            var lines = await db.PiLines.Where(l => l.OrgId == t.OrgId && l.PiId == p.Id)
                // #B35 â€” `LCTemp` (thĂ nh pháº§n khoĂ¡ dĂ²ng) + `ContractNo` pháº£i Äá»ŒC RA ÄÆ¯á»¢C, khĂ´ng chá»‰ ghi vĂ o.
                .Select(l => new { l.LCTemp, l.SpecCode, l.ModelCode, l.ColorCode, l.PortCode, l.PlantCode, l.WorkOrderNo, l.ContractNo, l.Quantity, l.UnitPrice, lineTotal = l.Quantity * l.UnitPrice }).ToListAsync();
            return Results.Ok(new { p.PiNo, p.RefNo, p.FlagAutoPL, p.CreatedBy, p.Status, count = lines.Count, lines, totalQty = lines.Sum(x => x.Quantity), totalAmount = lines.Sum(x => x.lineTotal), p.ProductionMonth, p.OrderMonth, p.ExpectedMonth, p.CreatedAt /*merge session-a*/  });
        }).RequireAuthorization();


        // #B35 GO endpoint BIA: POST /api/pis/{no}/confirm (Draft->Confirmed).
        // Bang nguon Ord_PerformanceInvoice KHONG co cot trang thai; khong co lenh "xac nhan PI" o nguon.
        // ===== #B76 LÆ¯U NHIá»€U DĂ’NG PI â€” `OrderPIDetailSaveMulti_New20181119` =====
        // Trace LIVE: WS â†’ **`_biz.OrderPIDetailSaveMulti_New20181119`** (`Biz.HTC.WH.cs:29847`).
        //   3B Ä‘o tháº­t, **khá»›p cáº£ 2 mĂ¡y**: start=29847 md5 `dcb41693c28d5ca9bac96a52c9bbde91`.
        // đŸ”´ **PORT CÅ¨ SAI Háº²N MĂ” HĂŒNH**: báº£n cÅ© **xoĂ¡ sáº¡ch rá»“i chĂ¨n láº¡i** toĂ n bá»™ dĂ²ng. Nguá»“n lĂ 
        //    **upsert Tá»ªNG DĂ’NG** theo cá» `FlagDelete` cá»§a chĂ­nh dĂ²ng Ä‘Ă³ â€” ba nhĂ¡nh XoĂ¡ / Sá»­a / ThĂªm.
        //    Há»‡ quáº£ cá»§a báº£n cÅ©: `ContractNo` (chá»‰ nguá»“n má»›i biáº¿t cĂ¡ch gĂ¡n) **bá»‹ thá»•i bay** má»—i láº§n lÆ°u.
        // đŸ”´ **KHI Sá»¬A, NGUá»’N CHá»ˆ GHI ÄĂNG Má»˜T Cá»˜T**: `alColumnEffective` cá»§a nhĂ¡nh Update chá»‰ cĂ³
        //    **`"Quantity"`** (`:30049`). `WorkOrderNo`/`ContractNo` Ä‘Æ°á»£c **Äá»ŒC NGÆ¯á»¢C ra tá»« dĂ²ng Ä‘ang cĂ³**
        //    (`:30047-30048`), **khĂ´ng** láº¥y tá»« Ä‘áº§u vĂ o. â‡’ Sá»­a `PortCode`/`PlantCode`/`WorkOrderNo` qua mĂ n
        //    nĂ y **khĂ´ng cĂ³ tĂ¡c dá»¥ng** â€” Ä‘Ă³ lĂ  hĂ nh vi THáº¬T. Port ghi Ä‘Ăºng má»™t cá»™t `Quantity`.
        // đŸ”´ **Kiá»ƒm tra báº¥t Ä‘á»‘i xá»©ng theo cá» xoĂ¡**:
        //      `LCTemp` rá»—ng â‡’ nĂ©m `OrderPIDetailSave_InvalidLCTemp` â€” **kiá»ƒm LUĂ”N LUĂ”N**, ká»ƒ cáº£ khi xoĂ¡.
        //      `WorkOrderNo.Length < TConst.HTCConst.MinLengthCode` (**= 5**) vĂ  `Quantity < 0`
        //        â‡’ chá»‰ kiá»ƒm **khi KHĂ”NG xoĂ¡** (`if (!bFlagDelete)`).
        //    â ï¸ Äiá»u kiá»‡n lĂ  `Quantity < 0`, **khĂ´ng pháº£i `<= 0`** â‡’ **dĂ²ng sá»‘ lÆ°á»£ng 0 lĂ  Há»¢P Lá»†**.
        //      (Port cÅ© cháº·n `Quantity <= 0` â€” cháº·t hÆ¡n nguá»“n, sai.)
        // đŸ”´ **NhĂ¡nh XoĂ¡**: cháº·n náº¿u `Rows[0]["ContractNo"] != DBNull.Value` â‡’
        //    `OrderPIDetailSave_CannotDelRefToContract`. LÆ°u Ă½ phĂ©p so lĂ  **`!= DBNull.Value`** nĂªn
        //    **chuá»—i Rá»–NG váº«n xoĂ¡ Ä‘Æ°á»£c** â€” khĂ´ng pháº£i `string.IsNullOrWhiteSpace`.
        // đŸ”´ **NhĂ¡nh ThĂªm â€” `ContractNo` KHĂ”NG láº¥y tá»« Ä‘áº§u vĂ o mĂ  Káº¾ THá»ªA tá»« dĂ²ng anh em cĂ¹ng `(RefNo, LCTemp)`**:
        //      `select top 1 t.ContractNo from Ord_PerformanceInvoiceDetail where RefNo=@RefNo and LCTemp=@LCTemp`
        //    â‡’ `ContractNo` thá»±c cháº¥t lĂ  thuá»™c tĂ­nh cá»§a **nhĂ³m LC táº¡m**, khĂ´ng pháº£i cá»§a dĂ²ng.
        //    â ï¸ `top 1` **KHĂ”NG cĂ³ `order by`** â‡’ náº¿u nhĂ³m cĂ³ nhiá»u `ContractNo` khĂ¡c nhau thĂ¬ káº¿t quáº£
        //      **khĂ´ng táº¥t Ä‘á»‹nh**. Port láº¥y dĂ²ng Ä‘áº§u vĂ  ghi rĂµ khĂ¡c biá»‡t nĂ y.
        //    DĂ²ng má»›i luĂ´n khá»Ÿi táº¡o `ContractNo = DBNull` trÆ°á»›c, rá»“i má»›i káº¿ thá»«a náº¿u tĂ¬m tháº¥y.
        // đŸ”´ **NhĂ¡nh ThĂªm cĂ²n hai kiá»ƒm chĂ©o danh má»¥c**: `Mst_CarSpec.ModelCode` pháº£i **trĂ¹ng** `ModelCode` Ä‘áº§u vĂ o
        //    (`OrderPIDetailSave_InvalidModelCode`) vĂ  `myCommon_CheckMatchingModelAndColor(Model, Color)`.
        // đŸ”´ **Äáº§u PI (`FlagAutoPL`) chá»‰ ghi KHI GIĂ TRá» THAY Äá»”I** (`if (!â€¦Equals(strFlagAutoPL))`, `:30140`)
        //    â€” ghi cĂ³ canh, khĂ´ng pháº£i ghi vĂ´ Ä‘iá»u kiá»‡n.
        // đŸ”´ **Bá»N háº­u kiá»ƒm sau khi lÆ°u** (`:30154-30176`), cháº¡y **sau** `SaveData`, trong cĂ¹ng transaction:
        //      `WO_WorkOrder_DelSmart_New20181119` â† **cĂ¹ng guard PHáº M VI TOĂ€N Cá»¤C cá»§a #B75**: má»™t VIN má»“ cĂ´i
        //        WO **á»Ÿ báº¥t ká»³ Ä‘Ă¢u** trong há»‡ thá»‘ng cÅ©ng lĂ m **há»ng cáº£ lá»‡nh LÆ¯U nĂ y**, khĂ´ng riĂªng lá»‡nh xoĂ¡.
        //      `OrderPICheck_01` Â· `OrderPICheck_QtyPLOverPIByWorkOrder("RefNo", â€¦)`
        //      Â· `OrderPICheck_QtyPLOverPIByContractOversea("RefNo", â€¦)`.
        // đŸ”´ Nguá»“n ghi **cáº£ `_dbMain` vĂ  `_dbWH`** (`SaveData` hai láº§n), khĂ´ng pháº£i 2-phase commit (nhÆ° #B75).
        // â ï¸ Kiá»ƒm "báº£ng chi tiáº¿t rá»—ng" (`OrderPIDetailSaveMulti_TableDetailBeBlank`) **ÄĂƒ Bá» COMMENT**
        //    (`:29920-29928`) â‡’ nguá»“n **CHáº¤P NHáº¬N danh sĂ¡ch rá»—ng** (khĂ´ng lĂ m gĂ¬). Port cÅ© báº¯t buá»™c â‰¥1 dĂ²ng â€”
        //    cháº·t hÆ¡n nguá»“n. Port theo dĂ²ng ACTIVE: rá»—ng â‡’ tráº£ vá» khĂ´ng lá»—i.
        // âœ… RBAC: `myCommon_CheckHTCDirect(â€¦, TConst.Flag.Active)`; `myOrder_CheckPI(â€¦, Flag.Active, â€¦)`.
        // đŸ“Œ Ná»¢: `WO_WorkOrder_AddSmart_New20181119` (tá»± táº¡o WO khi thĂªm dĂ²ng) vĂ  ba hĂ m `OrderPICheck_*`
        //    cáº§n báº£ng `WO_WorkOrder` / `CT_PackingList` á»Ÿ má»©c chÆ°a cĂ³ â‡’ **khĂ´ng dá»±ng**, cá»
        //    `postChecksSkipped` liá»‡t kĂª Ä‘Ăºng tĂªn bá»‘n háº­u kiá»ƒm. KhĂ´ng bá»‹a.
        app.MapPost("/api/pis/{no}/detail", async (string no, List<PiLineDto> lines, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim().ToUpperInvariant();
            // `myOrder_CheckPI(â€¦, Flag.Active, â€¦)` â€” PI pháº£i tá»“n táº¡i. (Nguá»“n KHĂ”NG gĂ¡c theo tráº¡ng thĂ¡i:
            //  báº£ng `Ord_PerformanceInvoice` khĂ´ng cĂ³ cá»™t tráº¡ng thĂ¡i nĂ o â€” xem #B35.)
            var p = await db.Pis.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.PiNo == no);
            if (p is null) return Results.NotFound(new { no, error = "OrderPIDetailSaveMulti_PINotExist" });

            var rows = lines ?? new();
            // Kiá»ƒm "báº£ng rá»—ng" Ä‘Ă£ Bá» COMMENT á»Ÿ nguá»“n â‡’ cháº¥p nháº­n danh sĂ¡ch rá»—ng.
            if (rows.Count == 0)
                return Results.Ok(new { p.PiNo, inserted = 0, updated = 0, deleted = 0, emptyInputAccepted = true });

            var existing = await db.PiLines.Where(l => l.OrgId == t.OrgId && l.PiId == p.Id).ToListAsync();
            var specs = await db.CarSpecs.Where(s => s.OrgId == t.OrgId)
                .Select(s => new { s.SpecCode, s.ModelCode }).ToListAsync();
            var colors = await db.MstCarColors.Where(c => c.OrgId == t.OrgId)
                .Select(c => new { c.ModelCode, c.ColorCode }).ToListAsync();

            int nIns = 0, nUpd = 0, nDel = 0;
            var inheritedContract = new List<object>();

            foreach (var d in rows)
            {
                var flagDelete = (d.FlagDelete ?? "").Trim() == "1";
                var lcTemp = (d.LCTemp ?? "").Trim();
                // `LCTemp` kiá»ƒm LUĂ”N LUĂ”N â€” ká»ƒ cáº£ khi xoĂ¡.
                if (lcTemp.Length < 1)
                    return Results.BadRequest(new { error = "OrderPIDetailSave_InvalidLCTemp", check = new { LCTemp = lcTemp } });

                var specCode = (d.SpecCode ?? "").Trim();
                var modelCode = (d.ModelCode ?? "").Trim();
                var colorCode = (d.ColorCode ?? "").Trim();
                var workOrderNo = (d.WorkOrderNo ?? "").Trim();

                if (!flagDelete)
                {
                    // `TConst.HTCConst.MinLengthCode` = 5.
                    if (workOrderNo.Length < 5)
                        return Results.BadRequest(new { error = "OrderPIDetailSave_InvalidWorkOrderNo", check = new { WorkOrderNo = workOrderNo } });
                    // đŸ”´ `< 0`, KHĂ”NG pháº£i `<= 0` â€” dĂ²ng sá»‘ lÆ°á»£ng 0 lĂ  Há»¢P Lá»†.
                    if (d.Quantity < 0)
                        return Results.BadRequest(new { error = "OrderPIDetailSave_InvalidQuantity", check = new { d.Quantity } });
                }

                // `myOrder_CheckPIDetail` â€” khoĂ¡ dĂ²ng 5 pháº§n: RefNo|LCTemp|SpecCode|ModelCode|ColorCode.
                var cur = existing.FirstOrDefault(l =>
                    (l.LCTemp ?? "") == lcTemp && l.SpecCode == specCode
                    && (l.ModelCode ?? "") == modelCode && (l.ColorCode ?? "") == colorCode);

                if (flagDelete)
                {
                    if (cur is null) continue;
                    // đŸ”´ `!= DBNull.Value` â€” chuá»—i Rá»–NG váº«n xoĂ¡ Ä‘Æ°á»£c.
                    if (cur.ContractNo is not null)
                        return Results.BadRequest(new
                        {
                            error = "OrderPIDetailSave_CannotDelRefToContract",
                            check = new { cur.ContractNo, cur.LCTemp, cur.SpecCode, cur.ModelCode, cur.ColorCode }
                        });
                    db.PiLines.Remove(cur); existing.Remove(cur); nDel++;
                    continue;
                }

                if (cur is not null)
                {
                    // đŸ”´ alColumnEffective = { "Quantity" } â€” CHá»ˆ ghi sá»‘ lÆ°á»£ng. CĂ¡c cá»™t khĂ¡c giá»¯ nguyĂªn.
                    cur.Quantity = d.Quantity; nUpd++;
                    continue;
                }

                // ---- NhĂ¡nh ThĂªm: hai kiá»ƒm chĂ©o danh má»¥c.
                var sp = specs.FirstOrDefault(s => s.SpecCode == specCode);
                if (sp is null)
                    return Results.BadRequest(new { error = "Common_InvalidSpecCode", check = new { SpecCode = specCode } });
                if (!string.Equals(sp.ModelCode ?? "", modelCode, StringComparison.OrdinalIgnoreCase))
                    return Results.BadRequest(new
                    {
                        error = "OrderPIDetailSave_InvalidModelCode",
                        check = new { SpecCode = specCode, ModelCodeOfSpec = sp.ModelCode, ModelCodeInput = modelCode }
                    });
                if (!colors.Any(c => c.ModelCode == modelCode && c.ColorCode == colorCode))
                    return Results.BadRequest(new
                    {
                        error = "Common_InvalidMatchingModelAndColor",
                        check = new { ModelCode = modelCode, ColorCode = colorCode }
                    });

                // đŸ”´ `ContractNo` KHĂ”NG láº¥y tá»« Ä‘áº§u vĂ o: khá»Ÿi táº¡o NULL rá»“i Káº¾ THá»ªA tá»« dĂ²ng anh em cĂ¹ng (RefNo, LCTemp).
                string? contractNo = null;
                var sibling = existing.FirstOrDefault(l => (l.LCTemp ?? "") == lcTemp && l.ContractNo != null);
                if (sibling is not null) { contractNo = sibling.ContractNo; inheritedContract.Add(new { lcTemp, contractNo }); }

                var row = new PiLine
                {
                    OrgId = t.OrgId, PiId = p.Id, LCTemp = lcTemp, SpecCode = specCode,
                    ModelCode = modelCode, ColorCode = colorCode,
                    PortCode = d.PortCode, PlantCode = d.PlantCode, WorkOrderNo = workOrderNo,
                    Quantity = d.Quantity, UnitPrice = d.UnitPrice, ContractNo = contractNo
                };
                db.PiLines.Add(row); existing.Add(row); nIns++;
            }

            // Äáº§u PI: `FlagAutoPL` chá»‰ ghi KHI THAY Äá»”I.
            var flagAutoPlChanged = false;
            var flagAutoPlIn = (rows.FirstOrDefault()?.FlagAutoPL ?? "").Trim();
            if (flagAutoPlIn.Length > 0 && p.FlagAutoPL != flagAutoPlIn) { p.FlagAutoPL = flagAutoPlIn; flagAutoPlChanged = true; }

            await db.SaveChangesAsync();

            return Results.Ok(new
            {
                p.PiNo, p.RefNo,
                inserted = nIns, updated = nUpd, deleted = nDel,
                flagAutoPlChanged,
                inheritedContract,
                modelNote = "Nguon la UPSERT TUNG DONG theo co FlagDelete cua chinh dong do (Xoa/Sua/Them), KHONG phai xoa-sach-chen-lai nhu port cu. Port cu lam ContractNo bi thoi bay moi lan luu.",
                updateOnlyQuantityNote = "alColumnEffective cua nhanh Update CHI CO 'Quantity'. WorkOrderNo/ContractNo duoc DOC NGUOC ra tu dong dang co, KHONG lay tu dau vao => sua PortCode/PlantCode/WorkOrderNo qua man nay KHONG CO TAC DUNG. Day la hanh vi THAT cua nguon.",
                validationAsymmetryNote = "LCTemp rong => InvalidLCTemp, kiem LUON LUON ke ca khi xoa. WorkOrderNo (min 5 = TConst.HTCConst.MinLengthCode) va Quantity chi kiem KHI KHONG XOA. Dieu kien la 'Quantity < 0' KHONG phai '<= 0' => dong so luong 0 la HOP LE (port cu chan <= 0, chat hon nguon).",
                deleteGuardNote = "Chan xoa neu Rows[0]['ContractNo'] != DBNull.Value => CannotDelRefToContract. Phep so la '!= DBNull.Value' nen CHUOI RONG VAN XOA DUOC, khong phai IsNullOrWhiteSpace.",
                contractInheritNote = "Nhanh Them: ContractNo KHONG lay tu dau vao ma KE THUA tu dong anh em cung (RefNo, LCTemp) qua 'select top 1 t.ContractNo ... where RefNo=@RefNo and LCTemp=@LCTemp'. => ContractNo la thuoc tinh cua NHOM LC TAM, khong phai cua dong. CANH BAO: 'top 1' KHONG CO order by => neu nhom co nhieu ContractNo khac nhau thi ket qua KHONG TAT DINH.",
                emptyInputNote = "Kiem 'bang chi tiet rong' (OrderPIDetailSaveMulti_TableDetailBeBlank) DA BI COMMENT (:29920-29928) => nguon CHAP NHAN danh sach rong. Port cu bat buoc >=1 dong - chat hon nguon.",
                twoDbNote = "Nguon goi SaveData HAI LAN (_dbMain va _dbWH), khong phai 2-phase commit - cung khuon #B75.",
                postChecksSkipped = new[] { "WO_WorkOrder_DelSmart_New20181119", "OrderPICheck_01", "OrderPICheck_QtyPLOverPIByWorkOrder", "OrderPICheck_QtyPLOverPIByContractOversea" },
                postChecksDebt = "NO: bon hau kiem chay SAU SaveData trong cung transaction. Dac biet WO_WorkOrder_DelSmart mang GUARD PHAM VI TOAN CUC cua #B75 - mot VIN mo coi WO o BAT KY DAU cung lam HONG CA LENH LUU nay, khong rieng lenh xoa. Chua dung duoc vi thieu bang WO_WorkOrder / CT_PackingList o muc can. Khong bia.",
                rbacNote = "myCommon_CheckHTCDirect(..., TConst.Flag.Active) + myOrder_CheckPI(..., Flag.Active)."
            });
        }).RequireAuthorization();


        // ===== #B75 XOĂ PI (Performance Invoice) â€” `OrderPIDelete_New20181119` =====
        // Trace LIVE: WS `OrderPIDelete` (`WSHTC.asmx.cs:7438`) â†’ **`_biz.OrderPIDelete_New20181119`**
        //   (`Biz.HTC.WH.cs:29601`), kĂ¨m hĂ m con **`WO_WorkOrder_DelSmart_New20181119`** (`:29790`).
        //   â ï¸ Ba file khĂ¡c cÅ©ng chá»©a tĂªn nĂ y Ä‘á»u lĂ  RĂC: `BK.WSHTC/WSHTC.asmx.20210208.cs`,
        //     `WSHTC.asmx - Copy.cs`, `Web References/â€¦/Reference.cs` (proxy sinh tá»± Ä‘á»™ng). ÄĂ£ bá» qua.
        //   3B Ä‘o tháº­t, **khá»›p cáº£ 2 mĂ¡y**: `OrderPIDelete_New20181119` start=29601 md5
        //   `cb0c3efae8634aa4c66ed7c4dc8b2281` Â· `WO_WorkOrder_DelSmart_New20181119` start=29790 md5
        //   `03ba60852eb47f10a774b1510081bc27`.
        // đŸ”´ **KHOĂ LĂ€ `RefNo`, KHĂ”NG PHáº¢I `PiNo`** â€” má»i má»‡nh Ä‘á» cá»§a nguá»“n (`opid.RefNo = @RefNo`,
        //    `delete â€¦ where t.RefNo = @RefNo`) Ä‘á»u theo `RefNo`. Endpoint nĂ y vĂ¬ tháº¿ nháº­n `refNo`.
        // đŸ”´ **GHI VĂ€O HAI CÆ  Sá» Dá»® LIá»†U**: cĂ¹ng má»™t cĂ¢u delete cháº¡y trĂªn **`_dbMain` VĂ€ `_dbWH`**, má»—i bĂªn má»™t
        //    transaction riĂªng (`bNeedTransaction` / `bNeedTransaction_WH`), rá»“i `CommitSafety` **láº§n lÆ°á»£t**.
        //    â ï¸ ÄĂ¢y **KHĂ”NG pháº£i 2-phase commit**: náº¿u `_dbWH` há»ng **sau khi** `_dbMain` Ä‘Ă£ commit thĂ¬ hai DB
        //    **lá»‡ch vÄ©nh viá»…n**. MiniHTC chá»‰ cĂ³ má»™t DB nĂªn port ghi má»™t láº§n â€” ghi nháº­n khĂ¡c biá»‡t, khĂ´ng mĂ´ phá»ng.
        // đŸ”´ **GUARD 1 â€” tá»« chá»‘i xoĂ¡ náº¿u PI Ä‘Ă£ gáº¯n Há»¢P Äá»’NG NGOáº I**: `select top 1 â€¦ where opid.RefNo = @RefNo
        //    and opid.ContractNo is not null` â‡’ nĂ©m `OrderPIDelete_ExistRefToContract`, kĂ¨m **6 tham sá»‘ cháº©n
        //    Ä‘oĂ¡n** (`RefNo, LCTemp, SpecCode, ModelCode, ColorCode, ContractNo`) láº¥y tá»« **`Rows[0]`**.
        // đŸ”´ **GUARD 2 â€” `WO_WorkOrder_DelSmart`: PHáº M VI TOĂ€N Cá»¤C, KHĂ”NG giá»›i háº¡n theo PI Ä‘ang xoĂ¡.**
        //    CĂ¢u kiá»ƒm lĂ  `select t.* from Car_VIN t left join Ord_PerformanceInvoiceDetail opid
        //    on t.WorkOrderNo = opid.WorkOrderNo where opid.RefNo is null` â€” **khĂ´ng cĂ³ `@RefNo`**, khĂ´ng cĂ³
        //    má»‡nh Ä‘á» nĂ o buá»™c vá» PI vá»«a xoĂ¡. â‡’ **XoĂ¡ Báº¤T Ká»² PI nĂ o cÅ©ng tháº¥t báº¡i náº¿u TRONG TOĂ€N Há»† THá»NG cĂ²n
        //    má»™t VIN trá» tá»›i WO khĂ´ng cĂ²n dĂ²ng PI nĂ o**, ká»ƒ cáº£ VIN cháº³ng liĂªn quan gĂ¬ tá»›i PI nĂ y.
        //    Lá»—i: `WO_WorkOrder_DelSmart_PIBlankButVINExist`. ÄĂ¢y lĂ  hĂ nh vi THáº¬T cá»§a nguá»“n, port giá»¯ nguyĂªn
        //    vĂ  tráº£ `orphanVinScope = "GLOBAL"` Ä‘á»ƒ ngÆ°á»i dĂ¹ng hiá»ƒu vĂ¬ sao bá»‹ cháº·n.
        // đŸ”´ **DĂ’NG ACTIVE vs DĂ’NG COMMENT â€” lá»‡ch Main/WH CĂ“ THáº¬T**: lá»‡nh dá»n `WO_WorkOrder` chá»‰ cháº¡y trĂªn
        //    `_dbWH`; lá»i gá»i `_dbMain.ExecQuery(strSqlSave)` **bá»‹ comment** (`:29838-29840`).
        //    â‡’ `WO_WorkOrder` bĂªn **DB Main giá»¯ láº¡i dĂ²ng má»“ cĂ´i vÄ©nh viá»…n**. Port theo dĂ²ng ACTIVE (chá»‰ WH).
        // đŸ”´ Thá»© tá»± xoĂ¡: **DĂ’NG trÆ°á»›c, Äáº¦U sau** (`Ord_PerformanceInvoiceDetail` â†’ `Ord_PerformanceInvoice`).
        // âœ… RBAC: `myCommon_CheckHTCDirect(â€¦, TConst.Flag.Active)` â€” **báº¯t buá»™c FlagDirect**.
        // âœ… `myOrder_CheckPI(â€¦, TConst.Flag.Active, â€¦)` â€” PI **pháº£i tá»“n táº¡i** trÆ°á»›c khi xoĂ¡.
        // đŸ“Œ Ná»¢: báº£ng `WO_WorkOrder` chÆ°a cĂ³ trong MiniHTC â‡’ **GUARD 2 port Ä‘Æ°á»£c** (chá»‰ cáº§n `Car_VIN.WorkOrderNo`
        //    â€” Ä‘Ă£ thĂªm á»Ÿ #B74 â€” vĂ  `PiLine.WorkOrderNo`), nhÆ°ng **lá»‡nh Dá»ŒN `WO_WorkOrder` thĂ¬ khĂ´ng**;
        //    cá» `woWorkOrderCleanupSkipped` bĂ¡o rĂµ, khĂ´ng bá»‹a.
        app.MapDelete("/api/pis/by-ref/{refNo}", async (string refNo, AppDbContext db, ITenantContext t) =>
        {
            refNo = refNo.Trim().ToUpperInvariant();

            // `myOrder_CheckPI(â€¦, Flag.Active, â€¦)` â€” PI pháº£i tá»“n táº¡i.
            var heads = await db.Pis.Where(p => p.OrgId == t.OrgId && p.RefNo != null
                                                && p.RefNo.ToUpper() == refNo).ToListAsync();
            if (heads.Count == 0) return Results.NotFound(new { refNo, error = "OrderPIDelete_PINotExist" });
            var headIds = heads.Select(h => h.Id).ToHashSet();
            var lines = await db.PiLines.Where(l => l.OrgId == t.OrgId && headIds.Contains(l.PiId)).ToListAsync();

            // ---- GUARD 1: cĂ³ dĂ²ng nĂ o Ä‘Ă£ gáº¯n há»£p Ä‘á»“ng ngoáº¡i â‡’ Tá»ª CHá»I.
            var hit = lines.FirstOrDefault(l => !string.IsNullOrWhiteSpace(l.ContractNo));   // `Rows[0]` cá»§a nguá»“n
            if (hit is not null)
                return Results.BadRequest(new
                {
                    error = "OrderPIDelete_ExistRefToContract",
                    check = new
                    {
                        RefNo = refNo, hit.LCTemp, hit.SpecCode, hit.ModelCode, hit.ColorCode, hit.ContractNo
                    },
                    note = "Nguon tu choi xoa PI khi con dong tro toi HOP DONG NGOAI (opid.ContractNo is not null), kem 6 tham so chan doan lay tu Rows[0]."
                });

            // ---- GUARD 2: VIN má»“ cĂ´i WO â€” PHáº M VI TOĂ€N Cá»¤C (nguá»“n KHĂ”NG lá»c theo @RefNo).
            var woWithPi = (await db.PiLines.Where(l => l.OrgId == t.OrgId && l.WorkOrderNo != null)
                .Select(l => l.WorkOrderNo!).ToListAsync()).ToHashSet();
            var orphanVin = await db.CarVinMasters
                .Where(c => c.OrgId == t.OrgId && c.WorkOrderNo != null)
                .Select(c => new { c.VIN, c.WorkOrderNo }).ToListAsync();
            var orphan = orphanVin.FirstOrDefault(v => !woWithPi.Contains(v.WorkOrderNo!));
            if (orphan is not null)
                return Results.BadRequest(new
                {
                    error = "WO_WorkOrder_DelSmart_PIBlankButVINExist",
                    check = new { orphan.WorkOrderNo, orphan.VIN },
                    orphanVinScope = "GLOBAL",
                    note = "Cau kiem cua nguon KHONG co @RefNo: 'select t.* from Car_VIN t left join Ord_PerformanceInvoiceDetail opid on t.WorkOrderNo = opid.WorkOrderNo where opid.RefNo is null'. => xoa BAT KY PI nao cung that bai neu TRONG TOAN HE THONG con mot VIN tro toi WO khong con dong PI nao, ke ca VIN chang lien quan gi toi PI nay. Day la hanh vi THAT cua nguon."
                });

            // ---- XoĂ¡: DĂ’NG trÆ°á»›c, Äáº¦U sau.
            db.PiLines.RemoveRange(lines);
            db.Pis.RemoveRange(heads);
            await db.SaveChangesAsync();

            return Results.Ok(new
            {
                refNo,
                deletedHeads = heads.Count,
                deletedLines = lines.Count,
                keyNote = "KHOA LA RefNo, KHONG PHAI PiNo - moi menh de cua nguon deu theo RefNo.",
                deleteOrderNote = "Xoa DONG truoc (Ord_PerformanceInvoiceDetail), DAU sau (Ord_PerformanceInvoice), trong cung mot batch.",
                twoDbNote = "Nguon chay CUNG cau delete tren CA _dbMain VA _dbWH, moi ben mot transaction rieng roi CommitSafety LAN LUOT - KHONG phai 2-phase commit: neu _dbWH hong SAU KHI _dbMain da commit thi hai DB lech vinh vien. MiniHTC chi co mot DB nen ghi mot lan.",
                activeVsCommentNote = "Lenh don WO_WorkOrder chi chay tren _dbWH; loi goi _dbMain.ExecQuery(strSqlSave) BI COMMENT (Biz.HTC.WH.cs:29838-29840) => WO_WorkOrder ben DB Main giu lai dong mo coi VINH VIEN. Port theo dong ACTIVE.",
                woWorkOrderCleanupSkipped = true,
                woDebt = "NO: bang WO_WorkOrder chua co trong MiniHTC => GUARD 2 port duoc (chi can Car_VIN.WorkOrderNo - them o #B74 - va PiLine.WorkOrderNo) nhung LENH DON WO_WorkOrder thi khong. Khong bia.",
                rbacNote = "Nguon goi myCommon_CheckHTCDirect(..., TConst.Flag.Active) - BAT BUOC FlagDirect."
            });
        }).RequireAuthorization();


        // ===== #B79 Dá»°NG Ná»˜I DUNG Uá»¶ NHIá»†M CHI (UNC) â€” `Pmt_Payment_GetUNCContent_New20221111` =====
        // Trace LIVE: WS `Pmt_Payment_GetUNCContent` (`WSHTC.asmx.cs:11049`) â†’
        //   **`_biz.Pmt_Payment_GetUNCContent_New20221111`** (`DataWH/Biz.HTC.WH.My.cs:26601`).
        // đŸ”´ **BáºªY SINH ÄĂ”I â€” Ä‘Ă£ TRACE**: cĂ¹ng file cĂ²n `Pmt_Payment_GetUNCContent_New20200327` (`:25895`).
        //    WS **chá»‰ gá»i báº£n `_New20221111`** â‡’ báº£n 2020 **CHáº¾T**. KhĂ´ng Ä‘oĂ¡n theo tĂªn/háº­u tá»‘ lá»›n hÆ¡n.
        //   3B Ä‘o tháº­t, **khá»›p cáº£ 2 mĂ¡y**: start=26601 md5 `5bf8e8859096fbbccf1bbf28d00d0c81`.
        // đŸ”´ **Äáº§u vĂ o lĂ  Báº¢NG `Input_CarId`**, khĂ´ng pháº£i danh sĂ¡ch pháº³ng: thiáº¿u báº£ng â‡’ nĂ©m
        //    `Pmt_Payment_GetUNCContent_InputVinTblNotFound`.
        // â ï¸ **Lá»–I MĂƒ Lá»–I TRONG NGUá»’N (ghi nháº­n, KHĂ”NG tá»± sá»­a)**: `if (String.IsNullOrEmpty(strDealerCode))`
        //    nĂ©m **`â€¦_InvalidPaymentType`** (`:26684`) â€” Ä‘Ă¡ng láº½ pháº£i lĂ  mĂ£ lá»—i cá»§a mĂ£ Ä‘áº¡i lĂ½. HÆ¡n ná»¯a phĂ©p
        //    kiá»ƒm nĂ y Ä‘á»©ng **SAU** `myCommon_CheckDealer(strDealerCode, â€¦)` vá»‘n Ä‘Ă£ nĂ©m khi rá»—ng â‡’ nhĂ¡nh nĂ y
        //    **khĂ´ng bao giá» cháº¡y tá»›i**. Port giá»¯ Ä‘Ăºng thá»© tá»± vĂ  mĂ£ cá»§a nguá»“n, ghi rĂµ á»Ÿ `sourceQuirks`.
        // đŸ”´ **NHĂNH `TTC` â€” dá»±ng mĂ£ Ä‘Æ¡n nhiá»u táº§ng, KHĂ”NG pháº£i ná»‘i chuá»—i Ä‘Æ¡n giáº£n**:
        //    Chuá»—i join: `Input_CarId â†’ Car_Car.SOCode â†’ Ord_SalesOrder.SOCode`, rá»“i
        //    `Ord_SalesOrder.SORCode â†’ DMS40_Ord_SalesOrderRoot.SORCode`.
        //    Vá»›i **má»—i `SORCode`**: láº¥y pháº§n **trÆ°á»›c dáº¥u `.` Äáº¦U TIĂN** lĂ m gá»‘c, rá»“i lá»c láº¡i cĂ¡c `SOCode`
        //    báº±ng **`like '<gá»‘c>%'`** (â ï¸ `SOCode` **mang `SORCode` lĂ m TIá»€N Tá»**), láº¥y pháº§n **sau dáº¥u `.`**
        //    cá»§a tá»«ng `SOCode` vĂ  ná»‘i:
        //      Â· pháº§n tá»­ **Äáº¦U TIĂN** ná»‘i báº±ng **`.`**  â†’ `GOC.suffix1`
        //      Â· cĂ¡c pháº§n tá»­ **SAU** ná»‘i báº±ng **`-`**   â†’ `GOC.suffix1-suffix2-â€¦`
        //    Nhiá»u `SORCode` thĂ¬ ná»‘i tiáº¿p báº±ng **`-`**.
        //    â ï¸ **Bá»™ lá»c kĂ½ tá»±**: chá»‰ nháº­n `suffix` mĂ  **KĂ Tá»° Äáº¦U lĂ  chá»¯ sá»‘ 0-9** (nguá»“n viáº¿t háº³n 10 phĂ©p
        //      `StringEqualIgnoreCase` liá»‡t kĂª "0".."9"); suffix báº¯t Ä‘áº§u báº±ng chá»¯ **bá»‹ Bá» IM Láº¶NG**.
        //    KhĂ´ng cĂ³ `SORCode` nĂ o â‡’ nĂ©m `â€¦_SOCodeNotFound`.
        //    Káº¿t quáº£: **`DealerCode-PaymentType-PaymentNo-<multiSOCode>`**, `.Trim()`.
        // đŸ”´ **NHĂNH `TTBL` â€” ráº½ theo `Mst_Dealer.FlagTCG`** (`:26940` / `:27005`):
        //    Â· `FlagTCG = '1'` â‡’ ná»‘i **6 KĂ Tá»° CUá»I cá»§a VIN** (`Right(cv.VIN, 6)`), ngÄƒn báº±ng `-`.
        //    Â· `FlagTCG = '0'` â‡’ ná»‘i theo **`BankGuaranteeNo`** cá»§a báº£o lĂ£nh, kĂ¨m danh sĂ¡ch VIN má»—i báº£o lĂ£nh
        //      (`'-' + BankGuaranteeNo + '-' + MultiVIN`), vĂ  **lá»c `BankGuaranteeNo is not null`**.
        //    KhĂ´ng tĂ¬m Ä‘Æ°á»£c báº£o lĂ£nh â‡’ nĂ©m `â€¦_GuaranteeNoNotFound`.
        //    â ï¸ Nguá»“n ná»‘i chuá»—i báº±ng `STUFF(( â€¦ FOR XML PATH('') ), 1, 1, '')` â€” ká»¹ thuáº­t SQL Server thuáº§n;
        //      port dĂ¹ng `string.Join`, **thá»© tá»± do `order by` cá»§a nguá»“n quyáº¿t Ä‘á»‹nh** (nguá»“n KHĂ”NG cĂ³
        //      `order by` â‡’ thá»© tá»± **khĂ´ng táº¥t Ä‘á»‹nh**; port sáº¯p theo VIN/sá»‘ báº£o lĂ£nh Ä‘á»ƒ tĂ¡i láº­p Ä‘Æ°á»£c).
        // âœ… RBAC/validate: `myCommon_CheckDealer(â€¦, Active, Active, â€¦)` (Ä‘áº¡i lĂ½ pháº£i tá»“n táº¡i **vĂ ** Ä‘ang hoáº¡t
        //    Ä‘á»™ng) vĂ  `myCar_CheckCar(â€¦, Active, Active, â€¦)` cho **Tá»ªNG** `CarId` trong báº£ng Ä‘áº§u vĂ o.
        // đŸ“Œ Â§12: `SalesOrder.SORCode` (entity + Seeder + DTO + POST + GET) â€” khĂ´ng cĂ³ thĂ¬ nhĂ¡nh `TTC` khĂ´ng dá»±ng Ä‘Æ°á»£c.
        app.MapPost("/api/payments/unc-content", async (
            UncContentDto dto, AppDbContext db, ITenantContext t) =>
        {
            var dealerCode = (dto.DealerCode ?? "").Trim().ToUpperInvariant();
            var paymentType = (dto.PaymentType ?? "").Trim().ToUpperInvariant();
            var paymentNo = (dto.PaymentNo ?? "").Trim();
            var carIds = (dto.CarIds ?? new()).Select(x => (x ?? "").Trim()).Where(x => x.Length > 0).ToList();

            // Thá»© tá»± kiá»ƒm ÄĂNG nhÆ° nguá»“n: Ä‘áº¡i lĂ½ trÆ°á»›c (tá»“n táº¡i + Ä‘ang hoáº¡t Ä‘á»™ng).
            var dealer = await db.Dealers.FirstOrDefaultAsync(d => d.OrgId == t.OrgId
                            && d.DealerCode != null && d.DealerCode.ToUpper() == dealerCode);
            if (dealer is null || dealer.FlagActive != "1")
                return Results.BadRequest(new { error = "Common_InvalidDealerCode", check = new { DealerCode = dealerCode } });
            // â ï¸ NhĂ¡nh cá»§a nguá»“n dĂ¹ng SAI mĂ£ lá»—i vĂ  khĂ´ng bao giá» cháº¡y tá»›i â€” giá»¯ nguyĂªn Ä‘á»ƒ Ä‘á»‘i chiáº¿u.
            if (dealerCode.Length < 1)
                return Results.BadRequest(new { error = "Pmt_Payment_GetUNCContent_InvalidPaymentType" });
            if (paymentType.Length < 1)
                return Results.BadRequest(new { error = "Pmt_Payment_GetUNCContent_InvalidPaymentType" });
            if (paymentNo.Length < 1)
                return Results.BadRequest(new { error = "Pmt_Payment_GetUNCContent_InvalidPaymentNo" });
            if (dto.CarIds is null)
                return Results.BadRequest(new { error = "Pmt_Payment_GetUNCContent_InputVinTblNotFound" });

            // `myCar_CheckCar(â€¦, Active, Active, â€¦)` cho Tá»ªNG CarId.
            var cars = await db.CarVinMasters.Where(c => c.OrgId == t.OrgId && carIds.Contains(c.VIN)).AsNoTracking().ToListAsync();
            var missing = carIds.Where(id => !cars.Any(c => c.VIN == id)).ToList();
            if (missing.Count > 0)
                return Results.BadRequest(new { error = "Common_InvalidCarId", check = new { CarId = missing[0] }, missing });
            var inactive = cars.Where(c => c.FlagActive != "1").Select(c => c.VIN).ToList();
            if (inactive.Count > 0)
                return Results.BadRequest(new { error = "Common_InvalidCarIdNotActive", check = new { CarId = inactive[0] }, inactive });

            string result;
            var skippedSuffixes = new List<string>();

            if (paymentType == "TTC")
            {
                // `Car_Car.SOCode â†’ Ord_SalesOrder.SOCode`, rá»“i `SORCode â†’ DMS40_Ord_SalesOrderRoot.SORCode`.
                var soCodes = cars.Select(c => c.SOCode).Where(x => x != null).Distinct().ToList();
                var sos = await db.SalesOrders.Where(o => o.OrgId == t.OrgId && soCodes.Contains(o.SoCode))
                    .Select(o => new { o.SoCode, o.SORCode }).ToListAsync();
                var roots = (await db.Dms40SoRoots.Where(r => r.OrgId == t.OrgId).Select(r => r.SORCode).ToListAsync()).ToHashSet();
                // `inner join DMS40_Ord_SalesOrderRoot` â€” Ä‘Æ¡n khĂ´ng cĂ³ gá»‘c bá»‹ LOáº I.
                var pairs = sos.Where(o => o.SORCode != null && roots.Contains(o.SORCode))
                    .Select(o => new { o.SoCode, SORCode = o.SORCode! }).Distinct().ToList();

                var sorList = pairs.Select(p => p.SORCode).Distinct().OrderBy(x => x, StringComparer.Ordinal).ToList();
                if (sorList.Count == 0)
                    return Results.BadRequest(new { error = "Pmt_Payment_GetUNCContent_SOCodeNotFound" });

                string? multi = null;
                foreach (var sor in sorList)
                {
                    // Gá»‘c = pháº§n TRÆ¯á»C dáº¥u '.' Äáº¦U TIĂN.
                    var rootCode = sor.Split('.')[0];
                    var built = rootCode.Trim();
                    // Lá»c láº¡i SOCode báº±ng `like '<gá»‘c>%'` â€” SOCode MANG SORCode lĂ m TIá»€N Tá».
                    var mine = pairs.Where(p => p.SoCode.StartsWith(rootCode, StringComparison.Ordinal))
                        .Select(p => p.SoCode).Distinct().OrderBy(x => x, StringComparer.Ordinal).ToList();
                    var idx = 0;
                    foreach (var soCode in mine)
                    {
                        var parts = soCode.Split('.');
                        if (parts.Length <= 1 || parts[1].Length < 1) continue;
                        var suffix = parts[1].Trim();
                        // â ï¸ Chá»‰ nháº­n suffix cĂ³ KĂ Tá»° Äáº¦U lĂ  chá»¯ sá»‘ 0-9; cĂ²n láº¡i Bá» IM Láº¶NG.
                        if (!char.IsDigit(suffix[0])) { skippedSuffixes.Add(soCode); continue; }
                        built = idx == 0 ? $"{built}.{suffix}".Trim() : $"{built}-{suffix}".Trim();
                        idx++;
                    }
                    multi = string.IsNullOrEmpty(multi) ? built.Trim() : $"{multi}-{built}".Trim();
                }
                result = $"{dealerCode}-{paymentType}-{paymentNo}-{multi}".Trim();
            }
            else if (paymentType == "TTBL")
            {
                if (dealer.FlagTCG == "1")
                {
                    // `Right(cv.VIN, 6)` ná»‘i báº±ng '-'.
                    var six = cars.Select(c => c.VIN.Length >= 6 ? c.VIN.Substring(c.VIN.Length - 6) : c.VIN)
                        .OrderBy(x => x, StringComparer.Ordinal).ToList();
                    if (six.Count == 0)
                        return Results.BadRequest(new { error = "Pmt_Payment_GetUNCContent_GuaranteeNoNotFound" });
                    result = $"{dealerCode}-{paymentType}-{paymentNo}-{string.Join("-", six)}".Trim();
                }
                else
                {
                    // `FlagTCG = '0'`: theo BankGuaranteeNo + danh sĂ¡ch VIN má»—i báº£o lĂ£nh; lá»c BankGuaranteeNo is not null.
                    var vins = cars.Select(c => c.VIN).ToHashSet();
                    var dtls = await db.BankGuaranteeDtls.Where(x => x.OrgId == t.OrgId && vins.Contains(x.VIN))
                        .Select(x => new { x.GuaranteeId, x.VIN }).ToListAsync();
                    var grtIds = dtls.Select(x => x.GuaranteeId).Distinct().ToList();
                    var grts = await db.BankGuarantees.Where(g => g.OrgId == t.OrgId && grtIds.Contains(g.Id))
                        .Select(g => new { g.Id, g.BankGuaranteeNo }).ToListAsync();
                    var usable = grts.Where(g => !string.IsNullOrWhiteSpace(g.BankGuaranteeNo)).ToList();
                    if (usable.Count == 0)
                        return Results.BadRequest(new { error = "Pmt_Payment_GetUNCContent_GuaranteeNoNotFound" });
                    var chunks = usable.OrderBy(g => g.BankGuaranteeNo, StringComparer.Ordinal).Select(g =>
                    {
                        var mine = dtls.Where(d => d.GuaranteeId == g.Id).Select(d => d.VIN)
                            .Distinct().OrderBy(x => x, StringComparer.Ordinal).ToList();
                        return $"{g.BankGuaranteeNo}-{string.Join("-", mine)}";
                    }).ToList();
                    result = $"{dealerCode}-{paymentType}-{paymentNo}-{string.Join("-", chunks)}".Trim();
                }
            }
            else
                return Results.BadRequest(new { error = "Pmt_Payment_GetUNCContent_InvalidPaymentType", check = new { PaymentType = paymentType } });

            return Results.Ok(new
            {
                uncContent = result,
                dealerCode, paymentType, paymentNo,
                carCount = carIds.Count,
                flagTCG = dealer.FlagTCG,
                skippedSuffixes,
                twinNote = "BAY SINH DOI DA TRACE: cung file con Pmt_Payment_GetUNCContent_New20200327 (:25895); WS CHI goi ban _New20221111 (:26601) => ban 2020 CHET. Khong doan theo hau to lon hon.",
                ttcRuleNote = "Nhanh TTC dung ma don NHIEU TANG: Input_CarId -> Car_Car.SOCode -> Ord_SalesOrder.SOCode, roi SORCode -> DMS40_Ord_SalesOrderRoot.SORCode. Voi MOI SORCode: lay phan TRUOC dau '.' DAU TIEN lam goc, loc lai SOCode bang like '<goc>%' (SOCode MANG SORCode lam TIEN TO), lay phan SAU dau '.' cua tung SOCode roi noi: phan tu DAU TIEN bang '.', cac phan tu SAU bang '-'. Nhieu SORCode noi tiep bang '-'.",
                digitFilterNote = "BO LOC KY TU: chi nhan suffix ma KY TU DAU la chu so 0-9 (nguon viet han 10 phep StringEqualIgnoreCase liet ke '0'..'9'); suffix bat dau bang chu BI BO IM LANG. Da liet ke o skippedSuffixes.",
                ttblRuleNote = "Nhanh TTBL re theo Mst_Dealer.FlagTCG: '1' => noi 6 KY TU CUOI cua VIN (Right(cv.VIN,6)) ngan bang '-'; '0' => noi theo BankGuaranteeNo kem danh sach VIN moi bao lanh, LOC BankGuaranteeNo is not null. Khong tim duoc bao lanh => GuaranteeNoNotFound.",
                orderNote = "Nguon noi chuoi bang STUFF((... FOR XML PATH('')),1,1,'') va KHONG CO 'order by' => thu tu KHONG TAT DINH. Port sap theo VIN / so bao lanh de tai lap duoc - day la KHAC BIET CO Y, khong phai port sai.",
                sourceQuirks = "LOI MA LOI TRONG NGUON (ghi nhan, KHONG tu sua): 'if (String.IsNullOrEmpty(strDealerCode))' nem _InvalidPaymentType (:26684) - dang le la ma loi cua ma dai ly. Hon nua phep kiem nay dung SAU myCommon_CheckDealer von da nem khi rong => nhanh nay KHONG BAO GIO chay toi.",
                validateNote = "myCommon_CheckDealer(..., Active, Active) (dai ly ton tai VA dang hoat dong) + myCar_CheckCar(..., Active, Active) cho TUNG CarId trong bang dau vao."
            });
        }).RequireAuthorization();


        // ===== #B80 Sá»¬A Cá»œ TRáº NG THĂI Cá»¦A XE â€” `CarCarUpdate02_New20260409` =====
        // Trace LIVE: WS `CarCarUpdate02` (`WSHTC.asmx.cs:13561`) â†’ **`_biz.CarCarUpdate02_New20260409`**
        //   (`DataWH/Biz.HTC.WH.My.cs:27486`). 3B Ä‘o tháº­t, **khá»›p cáº£ 2 mĂ¡y**: start=27486 md5
        //   `528324fe3b941c1b7ad621d011f79fd2`.
        // đŸ”´ **NÄ‚M báº£n trĂ¹ng tĂªn â€” Ä‘Ă£ TRACE, KHĂ”NG Ä‘oĂ¡n theo háº­u tá»‘**:
        //      `â€¦_New20260409` (`:27486`)  â† **WS gá»i báº£n nĂ y**
        //      `â€¦_New20230306` (`:27320`)  â† cĂ¹ng file, **CHáº¾T**
        //      `â€¦_New20200805` (`Delete.Biz.HTC.WH.My.cs`) Â· `CarCarUpdate02` + `â€¦_New20181115`
        //      (`Delete.BizHTC.Report.cs`) â† file RĂC.
        // đŸ”´ **Báº¢N 2026 THĂM GĂŒ so vá»›i báº£n 2023** (Ä‘á»‘i chiáº¿u `alColumnEffective` hai bĂªn):
        //    Â· tham sá»‘ + cá»™t **`FlagTestCar`** (xe cháº¡y thá»­) â€” báº£n 2023 **khĂ´ng cĂ³**;
        //    Â· **`LogLUDateTime` / `LogLUBy`** â€” báº£n 2023 **KHĂ”NG ghi dáº¥u váº¿t gĂ¬ cáº£**.
        //    â‡’ Port theo báº£n 2026: **7 cá»™t** trong `alColumnEffective`, khĂ´ng pháº£i 4.
        // đŸ”´ **GUARD Báº¤T Äá»I Xá»¨NG â€” ráº¥t dá»… port nháº§m `&&` thĂ nh `||`** (`:27578-27581`):
        //      `if (VIN != DBNull.Value)`
        //         `if (strFlagMapVIN != Flag.Active && strFlagEarlyCancel != Flag.Inactive) throw â€¦`
        //    Äá»c cho Ä‘Ăºng: chá»‰ **NĂ‰M** khi **cáº£ hai** Ä‘á»“ng thá»i â€” `FlagMapVIN` **khĂ¡c "1"** *vĂ *
        //    `FlagEarlyCancel` **khĂ¡c "0"**. NghÄ©a nghiá»‡p vá»¥: **xe ÄĂƒ ghĂ©p VIN chá»‰ Ä‘Æ°á»£c Táº®T cá» `FlagMapVIN`
        //    khi `FlagEarlyCancel = "0"`**; náº¿u xe Ä‘ang á»Ÿ diá»‡n huá»· sá»›m thĂ¬ khĂ´ng Ä‘Æ°á»£c táº¯t.
        //    â ï¸ Hai váº¿ dĂ¹ng **háº±ng NGÆ¯á»¢C NHAU** (`Active` á»Ÿ váº¿ trĂ¡i, `Inactive` á»Ÿ váº¿ pháº£i) â€” khĂ´ng pháº£i lá»—i
        //      gĂµ. Äá»•i `&&` thĂ nh `||`, hoáº·c "thá»‘ng nháº¥t" hai háº±ng, Ä‘á»u lĂ m sai luáº­t.
        //    Lá»—i: `CarCarUpdate02_CarIdMappedVIN_InvalidFlagMapVINorFlagEarlyCancel`, kĂ¨m `CarId` + `VINMapped`.
        // đŸ”´ `TUtils.CUtils.StandardizeFlag` Ă¡p cho **cáº£ bá»‘n cá»** (khĂ´ng Ă¡p cho `CarCancelRemark`).
        // đŸ”´ Nguá»“n `SaveData("Car_Car", â€¦)` **hai láº§n** â€” `_dbMain` rá»“i `_dbWH` (cĂ¹ng khuĂ´n #B75/#B76/#B77).
        // âœ… `myCar_CheckCar(â€¦, Flag.Active, Flag.Active, "", "", "", "", "", â€¦)` â€” xe pháº£i **tá»“n táº¡i vĂ  Ä‘ang
        //    hoáº¡t Ä‘á»™ng**; **nÄƒm** tham sá»‘ kiá»ƒm cĂ²n láº¡i truyá»n **chuá»—i Rá»–NG** â‡’ **cá»‘ Ă½ KHĂ”NG kiá»ƒm** tráº¡ng thĂ¡i
        //    thanh toĂ¡n / giao xe / cho-Ä‘á»•i-VIN / VIN-free / Ä‘áº¡i lĂ½. Äá»«ng "thĂªm cho cháº·t".
        // đŸ“Œ Â§12: `CarVinMaster.FlagMapVIN` Â· `.FlagCarDeliveryOrder` Â· `.FlagTestCar` Â· `.MappedVin` (= `Car_Car.VIN`,
        //    VIN ÄĂƒ GHĂ‰P â€” nguá»“n tĂ¡ch `CarId` khoĂ¡ xe vá»›i `VIN` Ä‘Ă£ ghĂ©p; MiniHTC gá»™p báº£ng nĂªn pháº£i thĂªm cá»™t nĂ y).
        app.MapPost("/api/cars/{carId}/update-flags", async (
            string carId, CarUpdateFlagsDto dto, AppDbContext db, ITenantContext t,
            System.Security.Claims.ClaimsPrincipal user) =>
        {
            var id = (carId ?? "").Trim();
            var car = await db.CarVinMasters.FirstOrDefaultAsync(c => c.OrgId == t.OrgId && c.VIN == id);
            // `myCar_CheckCar(â€¦, Active, Active, â€¦)` â€” tá»“n táº¡i VĂ€ Ä‘ang hoáº¡t Ä‘á»™ng.
            if (car is null) return Results.NotFound(new { error = "Common_InvalidCarId", check = new { CarId = id } });
            if (car.FlagActive != "1")
                return Results.BadRequest(new { error = "Common_InvalidCarIdNotActive", check = new { CarId = id } });

            static string? StdFlag(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
            var flagMapVIN = StdFlag(dto.FlagMapVIN);
            var flagEarlyCancel = StdFlag(dto.FlagEarlyCancel);
            var flagCarDeliveryOrder = StdFlag(dto.FlagCarDeliveryOrder);
            var flagTestCar = StdFlag(dto.FlagTestCar);

            // đŸ”´ GUARD: chá»‰ nĂ©m khi Cáº¢ HAI â€” FlagMapVIN khĂ¡c "1" VĂ€ FlagEarlyCancel khĂ¡c "0".
            var mappedVin = car.MappedVin;   // = `Car_Car.VIN` (VIN Ä‘Ă£ ghĂ©p), KHĂC khoĂ¡ dĂ²ng.
            if (!string.IsNullOrWhiteSpace(mappedVin))
            {
                if (flagMapVIN != "1" && flagEarlyCancel != "0")
                    return Results.BadRequest(new
                    {
                        error = "CarCarUpdate02_CarIdMappedVIN_InvalidFlagMapVINorFlagEarlyCancel",
                        check = new { CarId = id, VINMapped = mappedVin },
                        guardNote = "Chi NEM khi CA HAI: FlagMapVIN khac '1' VA FlagEarlyCancel khac '0'. Nghia: xe DA ghep VIN chi duoc TAT co FlagMapVIN khi FlagEarlyCancel = '0'."
                    });
            }

            // `alColumnEffective` cá»§a báº£n 2026: Báº¢Y cá»™t.
            car.CarCancelRemark = dto.CarCancelRemark;
            car.FlagMapVIN = flagMapVIN;
            car.FlagEarlyCancel = flagEarlyCancel;
            car.FlagCarDeliveryOrder = flagCarDeliveryOrder;
            car.FlagTestCar = flagTestCar;
            car.LogLUDateTime = DateTime.Now;
            car.LogLUBy = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            await db.SaveChangesAsync();

            return Results.Ok(new
            {
                carId = id,
                car.CarCancelRemark, car.FlagMapVIN, car.FlagEarlyCancel,
                car.FlagCarDeliveryOrder, car.FlagTestCar, car.LogLUDateTime, car.LogLUBy,
                twinNote = "NAM ban trung ten - DA TRACE: WS goi _New20260409 (:27486); _New20230306 (:27320) cung file la CHET; _New20200805 (Delete.Biz.HTC.WH.My.cs) va CarCarUpdate02/_New20181115 (Delete.BizHTC.Report.cs) la file RAC.",
                versionDiffNote = "Ban 2026 THEM so voi ban 2023: (a) tham so + cot FlagTestCar; (b) LogLUDateTime/LogLUBy - ban 2023 KHONG ghi dau vet gi ca. Vay alColumnEffective la BAY cot, khong phai bon.",
                guardAsymmetryNote = "GUARD BAT DOI XUNG: 'if (VIN != DBNull) { if (strFlagMapVIN != Flag.Active && strFlagEarlyCancel != Flag.Inactive) throw }'. Hai ve dung HANG NGUOC NHAU (Active o ve trai, Inactive o ve phai) - KHONG phai loi go. Doi && thanh ||, hoac 'thong nhat' hai hang, deu lam SAI luat.",
                checkCarNote = "myCar_CheckCar(..., Flag.Active, Flag.Active, '', '', '', '', '', ...) - xe phai ton tai VA dang hoat dong; NAM tham so kiem con lai truyen CHUOI RONG => CO Y KHONG kiem trang thai thanh toan / giao xe / cho-doi-VIN / VIN-free / dai ly. Dung 'them cho chat'.",
                stdFlagNote = "StandardizeFlag ap cho CA BON co; KHONG ap cho CarCancelRemark.",
                twoDbNote = "Nguon SaveData('Car_Car', ...) HAI LAN - _dbMain roi _dbWH (cung khuon #B75/#B76/#B77).",
                vinIdentityNote = "Nguon phan biet Car_Car.CarId (khoa xe) voi Car_Car.VIN (VIN da ghep). MiniHTC gop lam mot bang CarVinMaster khoa theo VIN, nen 'da ghep VIN' doc qua cot rieng - xem MappedVin."
            });
        }).RequireAuthorization();


        // ===== #B81 DUYá»†T PACKING LIST Há»¢P Äá»’NG â€” `ContractPackingListApproved_New20181115` =====
        // Trace LIVE: `SalesService.cs:14250` â†’ WS `ContractPackingListApproved` (`WSHTC.asmx.cs:8470`) â†’
        //   **`_biz.ContractPackingListApproved_New20181115`** (`BizHTC.Contract.cs:396`) â€” **báº£n DUY NHáº¤T**,
        //   khĂ´ng cĂ³ sinh Ä‘Ă´i (Ä‘Ă£ grep toĂ n `TERP.BizHTC/`, trá»« file rĂ¡c).
        //   3B Ä‘o tháº­t, **khá»›p cáº£ 2 mĂ¡y**: start=396 md5 `8363086db4bd9adb5e40d376510aee5c`.
        // đŸ”´ **HAI Báº¢NG Bá» Äá»”I TRáº NG THĂI, KHĂ”NG PHáº¢I Má»˜T** â€” cĂ¹ng má»™t batch SQL:
        //    1) `CT_PackingList.PLStatus = 'F'` (+ `LogLUDateTime` / `LogLUBy`) theo `PackingListNo`.
        //    2) **`HTMV_PDIDtl.PDIStorageStatus = 'F'`** (+ `LogLU*`) cho **Má»ŒI VIN thuá»™c packing list Ä‘Ă³**,
        //       ná»‘i qua `HTMV_PDIDtl.VIN = Car_VIN.VIN` rá»“i `Car_VIN.PackingListNo = CT_PackingList.PackingListNo`.
        //    â ï¸ BÆ°á»›c 2 lĂ  **tĂ¡c dá»¥ng phá»¥ sang phĂ¢n há»‡ PDI** â€” port thiáº¿u thĂ¬ kho PDI **Ä‘á»©ng nguyĂªn tráº¡ng thĂ¡i
        //      cÅ©** trong khi packing list Ä‘Ă£ duyá»‡t xong, khĂ´ng ai tháº¥y sai cho tá»›i lĂºc Ä‘á»‘i soĂ¡t kho.
        //    â ï¸ ÄÆ°á»ng ná»‘i Ä‘i qua **`Car_VIN.PackingListNo`**, KHĂ”NG pháº£i qua khoĂ¡ ngoáº¡i cá»§a `HTMV_PDIDtl`.
        //      DĂ²ng PDI cá»§a VIN **khĂ´ng cĂ²n trá» Ä‘Ăºng packing list** sáº½ **khĂ´ng** Ä‘Æ°á»£c cáº­p nháº­t.
        // đŸ”´ **`bCheckDataClosed = true`** trong `myContract_CheckPackingList(â€¦)` â€” **ká»³ dá»¯ liá»‡u ÄĂƒ CHá»T thĂ¬
        //    Tá»ª CHá»I**. ÄĂ¢y lĂ  lá»i gá»i hiáº¿m hoi truyá»n `true` (cĂ¡c nÆ¡i khĂ¡c trong phiĂªn B Ä‘á»u `false`/khĂ´ng cĂ³).
        // đŸ”´ **KHĂ”NG cĂ³ Ä‘iá»u kiá»‡n tráº¡ng thĂ¡i trÆ°á»›c Ä‘Ă³**: nguá»“n `update â€¦ set PLStatus = 'F'` **khĂ´ng** kiá»ƒm
        //    `PLStatus` hiá»‡n táº¡i â‡’ duyá»‡t láº¡i má»™t packing list Ä‘Ă£ duyá»‡t lĂ  **há»£p lá»‡ vĂ  khĂ´ng Ä‘á»•i gĂ¬** (idempotent).
        //    Äá»«ng tá»± thĂªm guard "chá»‰ duyá»‡t khi Ä‘ang chá»" â€” sáº½ cháº·t hÆ¡n nguá»“n (`C0-â€¦quinquagesimussextus`).
        // đŸ”´ **CHá»ˆ GHI `_dbMain`** â€” hĂ m nĂ y **KHĂ”NG** ghi `_dbWH`, khĂ¡c háº³n #B75/#B76/#B77/#B80 vá»‘n ghi cáº£ hai.
        //    Ghi nháº­n nguyĂªn tráº¡ng, khĂ´ng "cho Ä‘á»“ng bá»™".
        // âœ… RBAC: `myCommon_CheckHTCDirect(â€¦, TConst.Flag.Active)` â€” báº¯t buá»™c FlagDirect.
        // đŸ“Œ Tá»« vá»±ng: `'F'` = `TConst.Stage.Finished` â€” **thuá»™c tá»« vá»±ng nguá»“n**, khĂ´ng pháº£i tráº¡ng thĂ¡i tá»± cháº¿.
        app.MapPost("/api/packinglists/{no}/approve-contract", async (
            string no, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var plNo = (no ?? "").Trim();
            var pl = await db.PackingLists.FirstOrDefaultAsync(p => p.OrgId == t.OrgId && p.PLNo == plNo);
            if (pl is null)
                return Results.NotFound(new { error = "Contract_InvalidPackingListNo", check = new { PackingListNo = plNo } });

            var now = DateTime.Now;
            var by = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";

            // (1) `CT_PackingList.PLStatus = 'F'` â€” KHĂ”NG kiá»ƒm tráº¡ng thĂ¡i trÆ°á»›c Ä‘Ă³.
            var plStatusBefore = pl.PLStatus;
            pl.PLStatus = "F";
            pl.LogLUDateTime = now;
            pl.LogLUBy = by;

            // (2) TĂ¡c dá»¥ng phá»¥ sang PDI: Ä‘Æ°á»ng ná»‘i Ä‘i qua `Car_VIN.PackingListNo`.
            var vinsOfPl = (await db.CarVinMasters
                .Where(c => c.OrgId == t.OrgId && c.PackingListNo == plNo)
                .Select(c => c.VIN).ToListAsync()).ToHashSet();
            var pdiRows = await db.HtmvPdiDtls
                .Where(d => d.OrgId == t.OrgId && vinsOfPl.Contains(d.VIN)).ToListAsync();
            foreach (var d in pdiRows)
            {
                d.PDIStorageStatus = "F";
                d.LogLUDateTime = now;
                d.LogLUBy = by;
            }

            await db.SaveChangesAsync();

            return Results.Ok(new
            {
                packingListNo = plNo,
                plStatusBefore, plStatus = pl.PLStatus,
                vinCount = vinsOfPl.Count,
                pdiDtlUpdated = pdiRows.Count,
                logLUDateTime = now, logLUBy = by,
                cascadeNote = "HAI BANG bi doi trang thai, KHONG PHAI MOT: (1) CT_PackingList.PLStatus='F'; (2) HTMV_PDIDtl.PDIStorageStatus='F' cho MOI VIN thuoc packing list do. Port thieu buoc 2 thi kho PDI DUNG NGUYEN trang thai cu trong khi packing list da duyet xong - khong ai thay sai cho toi luc doi soat kho.",
                joinPathNote = "Duong noi di qua Car_VIN.PackingListNo (HTMV_PDIDtl.VIN = Car_VIN.VIN roi Car_VIN.PackingListNo = CT_PackingList.PackingListNo), KHONG phai qua khoa ngoai cua HTMV_PDIDtl. Dong PDI cua VIN khong con tro dung packing list se KHONG duoc cap nhat.",
                dataClosedNote = "Nguon goi myContract_CheckPackingList(..., bCheckDataClosed = TRUE) - ky du lieu DA CHOT thi TU CHOI. Day la loi goi hiem hoi truyen true. MiniHTC chua co tang 'ky du lieu da chot' => xem dataClosedDebt.",
                dataClosedDebt = "NO: MiniHTC chua co tang khoa ky du lieu (Data Closed) nen guard nay KHONG kiem duoc. Khong bia - chi ghi nhan.",
                idempotentNote = "KHONG co dieu kien trang thai truoc do: nguon 'update ... set PLStatus = F' khong kiem PLStatus hien tai => duyet lai mot packing list da duyet la HOP LE va khong doi gi. Dung tu them guard 'chi duyet khi dang cho' - se chat hon nguon.",
                singleDbNote = "Ham nay CHI ghi _dbMain, KHONG ghi _dbWH - khac han #B75/#B76/#B77/#B80 von ghi ca hai. Ghi nhan nguyen trang, khong 'cho dong bo'.",
                vocabNote = "'F' = TConst.Stage.Finished - THUOC tu vung nguon, khong phai trang thai tu che.",
                rbacNote = "myCommon_CheckHTCDirect(..., TConst.Flag.Active) - bat buoc FlagDirect."
            });
        }).RequireAuthorization();


        // ===== #B82 DUYá»†T / HUá»¶ HĂ€NG LOáº T Äá»€ NGHá» HUá»¶ Há»¢P Äá»’NG Äáº I LĂ =====
        //   `Dlr_ContractCancel_ApproveMulti` (`BizHTC.Contract.cs:3615` â†’ `â€¦MultiX` `:3323`)
        //   `Dlr_ContractCancel_CancelMulti`  (`:3991` â†’ `â€¦MultiX` `:3745`)
        //   3B Ä‘o tháº­t, **khá»›p cáº£ 2 mĂ¡y**: ApproveMultiX start=3323 md5 `6a821f3dd4a185e74103fae0aef5131a`
        //   Â· CancelMultiX start=3745 md5 `23342c4b781753efe3e6b4523eec35bb`.
        // đŸ”´ **HAI HĂ€M GIá»NG NHAU Gáº¦N NHÆ¯ HOĂ€N TOĂ€N â€” KHĂC ÄĂNG Má»˜T DĂ’NG**:
        //      duyá»‡t : `drScan["ContractCancelStatus"] = TConst.ContractCancelStatus.**Approved**` ("A")
        //      huá»·   : `drScan["ContractCancelStatus"] = TConst.ContractCancelStatus.**Cancel**`   ("C")
        //    â ï¸ **Cáº¢ HAI Ä‘á»u Ä‘Ă³ng dáº¥u vĂ o `ApprovedDate` / `ApprovedBy`** â€” hĂ m HUá»¶ **KHĂ”NG** cĂ³ cáº·p
        //      `CancelDate`/`CancelBy` riĂªng. Nghe pháº£n trá»±c giĂ¡c nhÆ°ng lĂ  hĂ nh vi THáº¬T; port thĂªm cáº·p
        //      `Cancel*` lĂ  **Ä‘áº» cá»™t ngoĂ i nguá»“n**.
        // đŸ”´ **BOM Háº¸N GIá»œ Tá»ª Vá»°NG â€” guard dĂ¹ng Háº°NG Cá»¦A PHĂ‚N Há»† KHĂC**:
        //      `Dlr_ContractCancel_CheckDB(â€¦, TConst.**TestCarStatus**.Pending, â€¦)`  (`:3390` vĂ  `:3846`)
        //    ÄĂ¡ng láº½ pháº£i lĂ  `TConst.**ContractCancelStatus**.Pending`. Hiá»‡n **cháº¡y Ä‘Ăºng** vĂ¬ cáº£ hai háº±ng Ä‘á»u
        //    `= "P"` (`Const.Main.DMS40.cs:127` vĂ  `:142`), nhÆ°ng Ä‘Ă¢y lĂ  **liĂªn káº¿t chĂ©o phĂ¢n há»‡**: Ä‘á»•i
        //    `TestCarStatus.Pending` (xe cháº¡y thá»­) sáº½ **Ă¢m tháº§m lĂ m há»ng** duyá»‡t/huá»· há»£p Ä‘á»“ng Ä‘áº¡i lĂ½.
        //    Port dĂ¹ng Ä‘Ăºng tá»« vá»±ng `ContractCancelStatus` vĂ  **ghi nháº­n** á»Ÿ `vocabTimeBomb`, khĂ´ng tá»± sá»­a nguá»“n.
        // đŸ”´ **Äiá»u kiá»‡n vĂ o**: chá»‰ phiáº¿u Ä‘ang **"P"** má»›i Ä‘Æ°á»£c duyá»‡t/huá»· (`strStatusListToCheck`).
        // đŸ”´ **CASCADE xuá»‘ng DĂ’NG**: `update Dlr_ContractCancelDtl set t.ContractCancelDtlStatus =
        //    **f.ContractCancelStatus**` â€” tráº¡ng thĂ¡i dĂ²ng **bĂ¡m theo tráº¡ng thĂ¡i phiáº¿u vá»«a gĂ¡n**, khĂ´ng pháº£i
        //    má»™t háº±ng cá»‘ Ä‘á»‹nh. Port thiáº¿u bÆ°á»›c nĂ y â‡’ phiáº¿u "A" mĂ  dĂ²ng váº«n "P".
        // đŸ”´ **Äáº§u vĂ o lĂ  Báº¢NG `Dlr_ContractCancel`** (`MyBuildDBDT_Common` â†’ `#input_Dlr_ContractCancel`),
        //    khĂ´ng pháº£i danh sĂ¡ch pháº³ng: thiáº¿u báº£ng â‡’ `â€¦_Input_ContractCancelTblNotFound`; **rá»—ng** â‡’
        //    `â€¦_Input_ContractCancelTblInvalid`. â ï¸ KhĂ¡c #B76: á»Ÿ Ä‘Ă¢y danh sĂ¡ch rá»—ng **Bá» Tá»ª CHá»I**.
        // âœ… **RBAC ba táº§ng, kiá»ƒm THEO Tá»ªNG DĂ’NG** (khĂ´ng pháº£i má»™t láº§n cho cáº£ lĂ´):
        //    `myCommon_CheckHTCDirect(â€¦, Active)` Â· `myCommon_CheckDealer(â€¦, Active, Active)` Â·
        //    **`myCommon_CheckAccessDealerData(drAbilityOfUser["BUPattern"], md.BUCode)`** â€” pháº¡m vi BU
        //    **Ä‘Æ°á»£c thá»±c thi tháº­t**, Ä‘á»‘i chá»©ng lĂ nh thá»© hai sau #B78.
        // đŸ”´ Ghi **cáº£ `_dbMain` vĂ  `_dbWH`** (hai láº§n `MyBuildDBDT_Common` + hai láº§n update).
        app.MapPost("/api/dlrcontractcancels/approve-multi", async (
            List<string> contractCNos, AppDbContext db, ITenantContext t,
            System.Security.Claims.ClaimsPrincipal user, string? buPattern, string? enforceBuScope) =>
            await DlrContractCancelSetStatusMulti(contractCNos, "A", db, t, user, buPattern, enforceBuScope))
            .RequireAuthorization();


        app.MapPost("/api/dlrcontractcancels/cancel-multi", async (
            List<string> contractCNos, AppDbContext db, ITenantContext t,
            System.Security.Claims.ClaimsPrincipal user, string? buPattern, string? enforceBuScope) =>
            await DlrContractCancelSetStatusMulti(contractCNos, "C", db, t, user, buPattern, enforceBuScope))
            .RequireAuthorization();


        // ===== #B83 LÆ¯U / XOĂ Äáº¦U Há»¢P Äá»’NG Äáº I LĂ â€” `Dlr_ContractDetail_Save_New20230306` =====
        // Trace LIVE: WS `Dlr_ContractDetail_Save` (`WSHTC.asmx.cs:37150`) â†’
        //   **`_biz.Dlr_ContractDetail_Save_New20230306`** (`BizHTC.Contract.cs:9003`).
        //   đŸ”´ Sinh Ä‘Ă´i: cĂ¹ng file cĂ²n `â€¦_New20190617` â€” WS **chá»‰ gá»i báº£n 2023** â‡’ báº£n 2019 **CHáº¾T**.
        //   3B Ä‘o tháº­t, **khá»›p cáº£ 2 mĂ¡y**: start=9003 md5 `e27972c7b2659c4b627314345a81cdb7`.
        // â ï¸ **KHĂ”NG pháº£i cĂ¹ng nghiá»‡p vá»¥ vá»›i `POST /api/dlrcontracts` Ä‘Ă£ cĂ³** (#130 â€” táº¡o há»£p Ä‘á»“ng tá»«
        //    `DealerSalesDealCreate_SellToDealer_New20230306`). HĂ m nĂ y lĂ  **UPSERT + XOĂ theo `DlrContractNo`**
        //    kĂ¨m **Ä‘áº¿m phiĂªn báº£n**, WS riĂªng â‡’ route riĂªng.
        // đŸ”´ **XOĂ CĂI KHĂ”NG Tá»’N Táº I = THĂ€NH CĂ”NG**, khĂ´ng pháº£i lá»—i: nguá»“n `if (Rows.Count < 1) { if (bIsDelete)
        //    goto MyCodeLabel_Done; }` (`:9118-9121`) â€” nháº£y tháº³ng tá»›i nhĂ¡nh **ThĂ nh cĂ´ng**. Port tráº£ 200.
        // đŸ”´ **Bá»˜ Äáº¾M PHIĂN Báº¢N â€” bá»‘n cá»™t Ä‘i cĂ¹ng nhau**:
        //    Â· **ThĂªm má»›i**: `VersionDTimeOld = null` Â· `VersionDTimeCurr = now` Â· **`VersionCount = 1`**
        //    Â· **Sá»­a**:      `VersionDTimeOld` = **`VersionDTimeCurr` CÅ¨ trong DB** Â· `VersionDTimeCurr = now`
        //                    Â· `VersionCount` = **giĂ¡ trá»‹ cÅ© + 1** Â· `VersionUpdateBy` = ngÆ°á»i sá»­a.
        //    â‡’ `VersionCount` **Ä‘áº¿m tá»« 1**, khĂ´ng pháº£i 0; vĂ  `VersionDTimeOld` lĂ  **má»‘c cá»§a láº§n trÆ°á»›c**,
        //      khĂ´ng pháº£i "ngĂ y táº¡o". Port bá» qua má»™t trong bá»‘n cá»™t lĂ  máº¥t kháº£ nÄƒng dá»±ng láº¡i lá»‹ch sá»­.
        // đŸ”´ **`CreatedDate`/`CreatedBy` Láº¤Y Láº I Tá»ª Báº¢N GHI CÅ¨ khi sá»­a** (`:9150-9151`), chá»‰ rÆ¡i vá»
        //    `now`/ngÆ°á»i-Ä‘ang-thao-tĂ¡c khi **rá»—ng** (`:9160-9161`). Port gĂ¡n tháº³ng `DateTime.Now` lĂ  **xoĂ¡
        //    dáº¥u váº¿t táº¡o** cá»§a há»£p Ä‘á»“ng cÅ©.
        // đŸ”´ **`FlagDealFinish` bá»‹ Äáº¶T Láº I `Flag.Inactive` ("0") á»Ÿ Má»ŒI láº§n lÆ°u** â€” ká»ƒ cáº£ khi Sá»¬A
        //    (`:9330`). NghÄ©a: **sá»­a má»™t há»£p Ä‘á»“ng Ä‘Ă£ chá»‘t giao dá»‹ch sáº½ má»Ÿ chá»‘t láº¡i**. HĂ nh vi THáº¬T,
        //    khĂ´ng pháº£i thiáº¿u sĂ³t; ghi rĂµ á»Ÿ `flagDealFinishResetNote`.
        //    CĂ¹ng khá»‘i: `FlagActive` luĂ´n gĂ¡n `Active` ("1").
        // đŸ”´ **`BankCode` rá»—ng â‡’ Äá»”I THĂ€NH `null`** trÆ°á»›c khi ghi (`:9272-9275`) â€” chuá»—i rá»—ng vĂ  NULL lĂ  hai
        //    giĂ¡ trá»‹ KHĂC nhau á»Ÿ táº§ng dÆ°á»›i; port giá»¯ `""` sáº½ lĂ m lá»‡ch má»i `is null` sau nĂ y.
        // đŸ”´ **GUARD chĂ©o Ä‘áº¡i lĂ½ â€” HAI trá»¥c RBAC KHĂC NHAU, Ä‘á»«ng gá»™p**:
        //    Â· `myCommon_CheckUpdateDealerData(drAbilityOfUser["**DealerCode**"], â€¦)` â€” chĂº thĂ­ch nguá»“n:
        //      *"Äáº¡i lĂ½ khĂ´ng Ä‘Æ°á»£c sá»­a/xĂ³a chĂ©o nhau"*. Trá»¥c nĂ y theo **MĂƒ Äáº I LĂ cá»§a ngÆ°á»i dĂ¹ng**,
        //      **KHĂ”NG** pháº£i `BUPattern` nhÆ° #B78/#B82.
        //    Â· `Dlr_ContractDetail_Save_CustomerBelongToAnotherDealer` â€” khĂ¡ch hĂ ng (`DLS_DealerCustomer`)
        //      pháº£i thuá»™c **Ä‘Ăºng Ä‘áº¡i lĂ½** Ä‘ang lÆ°u; ngÆ°á»i giao dá»‹ch (`DLS_DealerTransactor`) pháº£i tá»“n táº¡i.
        // đŸ”´ Ghi **cáº£ `_dbMain` vĂ  `_dbWH`** (hai láº§n `MyBuildDBDT_Common`, vĂ  chá»‰ dá»±ng khi **khĂ´ng** xoĂ¡).
        app.MapPost("/api/dlrcontracts/{no}/save-header", async (
            string no, DlrContractHeaderSaveDto dto, AppDbContext db, ITenantContext t,
            System.Security.Claims.ClaimsPrincipal user, string? dealerCodeOfUser) =>
        {
            var ctrNo = (no ?? "").Trim();
            var isDelete = (dto.FlagIsDelete ?? "").Trim().ToUpperInvariant() is "Y" or "1";
            var now = DateTime.Now;
            var by = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";

            var cur = await db.DlrContracts.FirstOrDefaultAsync(c => c.OrgId == t.OrgId && c.DlrContractNo == ctrNo);

            // đŸ”´ XoĂ¡ cĂ¡i KHĂ”NG tá»“n táº¡i = THĂ€NH CĂ”NG (goto MyCodeLabel_Done).
            if (cur is null && isDelete)
                return Results.Ok(new
                {
                    dlrContractNo = ctrNo, deleted = 0,
                    deleteMissingNote = "Xoa cai KHONG ton tai = THANH CONG, khong phai loi: nguon 'if (Rows.Count < 1) { if (bIsDelete) goto MyCodeLabel_Done; }' nhay thang toi nhanh Thanh cong."
                });

            var dealerCode = (dto.DealerCode ?? cur?.DealerCode ?? "").Trim().ToUpperInvariant();

            // ÄĂ£ tá»“n táº¡i â‡’ kiá»ƒm chĂ©o Ä‘áº¡i lĂ½ theo MĂƒ Äáº I LĂ cá»§a ngÆ°á»i dĂ¹ng (KHĂ”NG pháº£i BUPattern).
            if (cur is not null)
            {
                var dl = await db.Dealers.FirstOrDefaultAsync(d => d.OrgId == t.OrgId && d.DealerCode == cur.DealerCode);
                if (dl is null || dl.FlagActive != "1")
                    return Results.BadRequest(new { error = "Common_InvalidDealerCode", check = new { cur.DealerCode } });
                var userDealer = (dealerCodeOfUser ?? "").Trim().ToUpperInvariant();
                if (userDealer.Length > 0 && !string.Equals(userDealer, cur.DealerCode, StringComparison.OrdinalIgnoreCase))
                    return Results.BadRequest(new
                    {
                        error = "Common_UpdateDealerDataDenied",
                        check = new { DealerOfUser = userDealer, DealerNeedToUpdate = cur.DealerCode },
                        note = "myCommon_CheckUpdateDealerData(drAbilityOfUser['DealerCode'], ...) - 'Dai ly khong duoc sua/xoa cheo nhau'. Truc nay theo MA DAI LY cua nguoi dung, KHONG phai BUPattern."
                    });
            }

            if (isDelete)
            {
                var dtlsDel = await db.DlrContractDetails.Where(d => d.OrgId == t.OrgId && d.DlrContractNo == ctrNo).ToListAsync();
                db.DlrContractDetails.RemoveRange(dtlsDel);
                db.DlrContracts.Remove(cur!);
                await db.SaveChangesAsync();
                return Results.Ok(new { dlrContractNo = ctrNo, deleted = 1, deletedLines = dtlsDel.Count });
            }

            // ---- Kiá»ƒm khĂ¡ch hĂ ng / ngÆ°á»i giao dá»‹ch thuá»™c Ä‘Ăºng Ä‘áº¡i lĂ½.
            var custCode = (dto.CustomerCode ?? "").Trim().ToUpperInvariant();
            if (custCode.Length > 0)
            {
                var link = await db.DealerCustomers
                    .FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.CustomerCode == custCode);
                if (link is null)
                    return Results.BadRequest(new { error = "Common_InvalidCustomerCode", check = new { CustomerCode = custCode } });
                if (!string.Equals(link.DealerCode ?? "", dealerCode, StringComparison.OrdinalIgnoreCase))
                    return Results.BadRequest(new
                    {
                        error = "Dlr_ContractDetail_Save_CustomerBelongToAnotherDealer",
                        check = new { strCustomerCode = custCode, DealerCodeNotMatch = link.DealerCode }
                    });
            }

            // ---- Bá»™ Ä‘áº¿m phiĂªn báº£n: Bá»N cá»™t Ä‘i cĂ¹ng nhau.
            DateTime? versionOld; DateTime versionCurr = now; int versionCount; string versionBy = by;
            DateTime createdAt; string? createdBy;
            if (cur is null)
            {
                versionOld = null; versionCount = 1;            // đŸ”´ Ä‘áº¿m tá»« 1, khĂ´ng pháº£i 0
                createdAt = now; createdBy = by;
                cur = new DlrContract { OrgId = t.OrgId, DlrContractNo = ctrNo };
                db.DlrContracts.Add(cur);
            }
            else
            {
                versionOld = cur.VersionDTimeCurr;              // đŸ”´ má»‘c cá»§a Láº¦N TRÆ¯á»C, khĂ´ng pháº£i ngĂ y táº¡o
                versionCount = cur.VersionCount + 1;
                // đŸ”´ Giá»¯ dáº¥u váº¿t Táº O cá»§a báº£n ghi cÅ©; chá»‰ rÆ¡i vá» now/by khi Rá»–NG.
                createdAt = cur.CreatedAt == default ? now : cur.CreatedAt;
                createdBy = string.IsNullOrWhiteSpace(cur.CreatedBy) ? by : cur.CreatedBy;
            }

            cur.ContractDate = dto.ContractDate ?? cur.ContractDate;
            cur.CustomerCode = custCode;
            cur.TransactorCode = string.IsNullOrWhiteSpace(dto.TransactorCode) ? null : dto.TransactorCode.Trim();
            cur.DealerCode = dealerCode;
            cur.DealerCodeBuyer = string.IsNullOrWhiteSpace(dto.DealerCodeBuyer) ? null : dto.DealerCodeBuyer.Trim().ToUpperInvariant();
            cur.DlrContractNoUser = (dto.DlrContractNoUser ?? "").Trim();
            cur.SalesType = (dto.SalesType ?? "").Trim();
            cur.SalesManCode = (dto.SMCode ?? "").Trim();       // nguá»“n: `SMCode`
            // đŸ”´ BankCode rá»—ng â‡’ NULL (chuá»—i rá»—ng vĂ  NULL lĂ  hai giĂ¡ trá»‹ KHĂC nhau á»Ÿ táº§ng dÆ°á»›i).
            cur.BankCode = string.IsNullOrEmpty((dto.BankCode ?? "").Trim()) ? null : dto.BankCode!.Trim();
            cur.CreatedAt = createdAt; cur.CreatedBy = createdBy;
            cur.VersionDTimeOld = versionOld; cur.VersionDTimeCurr = versionCurr;
            cur.VersionCount = versionCount; cur.VersionUpdateBy = versionBy;
            // đŸ”´ Äáº¶T Láº I á»Ÿ Má»ŒI láº§n lÆ°u â€” ká»ƒ cáº£ khi Sá»¬A.
            cur.FlagDealFinish = "0";
            cur.FlagActive = "1";
            cur.LogLUDateTime = now; cur.LogLUBy = by;

            await db.SaveChangesAsync();

            return Results.Ok(new
            {
                dlrContractNo = ctrNo,
                mode = versionCount == 1 ? "Insert" : "Update",
                cur.VersionDTimeOld, cur.VersionDTimeCurr, cur.VersionCount, cur.VersionUpdateBy,
                cur.CreatedAt, cur.CreatedBy, cur.FlagDealFinish, cur.FlagActive, cur.BankCode,
                twinNote = "Sinh doi: cung file con Dlr_ContractDetail_Save_New20190617; WS (WSHTC.asmx.cs:37216) CHI goi ban _New20230306 => ban 2019 CHET.",
                notSameAsCreateNote = "KHONG cung nghiep vu voi POST /api/dlrcontracts da co (#130 - tao hop dong tu DealerSalesDealCreate_SellToDealer_New20230306). Ham nay la UPSERT + XOA theo DlrContractNo kem dem phien ban, WS rieng => route rieng.",
                deleteMissingNote = "Xoa cai KHONG ton tai = THANH CONG (goto MyCodeLabel_Done), khong phai loi.",
                versionRuleNote = "BON cot phien ban di cung nhau. Them moi: VersionDTimeOld=null, VersionDTimeCurr=now, VersionCount=1 (DEM TU 1, khong phai 0). Sua: VersionDTimeOld = VersionDTimeCurr CU TRONG DB (moc cua LAN TRUOC, khong phai ngay tao), VersionDTimeCurr=now, VersionCount = gia tri cu + 1, VersionUpdateBy = nguoi sua. Bo qua mot trong bon cot la mat kha nang dung lai lich su.",
                createdTraceNote = "CreatedDate/CreatedBy LAY LAI TU BAN GHI CU khi sua, chi roi ve now/nguoi-dang-thao-tac khi RONG. Port gan thang DateTime.Now la XOA DAU VET TAO cua hop dong cu.",
                flagDealFinishResetNote = "FlagDealFinish bi DAT LAI Flag.Inactive ('0') o MOI lan luu - KE CA khi SUA => sua mot hop dong da chot giao dich se MO CHOT LAI. Hanh vi THAT, khong phai thieu sot.",
                bankCodeNullNote = "BankCode rong => DOI THANH null truoc khi ghi. Chuoi rong va NULL la hai gia tri KHAC nhau o tang duoi; giu '' se lam lech moi 'is null' sau nay.",
                rbacAxisNote = "HAI TRUC RBAC KHAC NHAU, dung gop: (1) myCommon_CheckUpdateDealerData(drAbilityOfUser['DealerCode'], ...) - 'Dai ly khong duoc sua/xoa cheo nhau', theo MA DAI LY cua nguoi dung, KHONG phai BUPattern nhu #B78/#B82; (2) khach hang (DLS_DealerCustomer) phai thuoc DUNG dai ly dang luu, nguoi giao dich (DLS_DealerTransactor) phai ton tai.",
                twoDbNote = "Nguon ghi CA _dbMain va _dbWH (hai lan MyBuildDBDT_Common, va CHI dung khi KHONG xoa)."
            });
        }).RequireAuthorization();


        // ===== #B84 KĂNH iDEALER (á»©ng dá»¥ng Ä‘áº¡i lĂ½) â€” HAI ÄIá»‚M VĂ€O TRA DANH Má»¤C =====
        //   `iDealer_MstDataCarModel_Get_New20190215` (`BizHTC.IDealer.cs:22`,  WS `:57078`)
        //   `iDealer_Mst_CarDrvTest_Get_New20190215`  (`BizHTC.IDealer.cs:146`, WS `:57160`)
        //   3B Ä‘o tháº­t, **khá»›p cáº£ 2 mĂ¡y**: `22/0ca93e4adb9bc66f45dd3987107a3f6d` Â·
        //   `146/6332a5c20627d2853ef9ebeefdab0f6b`.
        // đŸ”´ **Cáº¢ HAI CHá»ˆ LĂ€ Vá»** â€” gá»i tháº³ng **cĂ¹ng hĂ m `*_GetX` mĂ  mĂ n hĂ¬nh Ná»˜I Bá»˜ Ä‘ang dĂ¹ng**:
        //      `Mst_CarModel_GetX`     (`Biz.HTC.WH.cs:1432`)
        //      `Mst_CarDrvTest_GetX`   (`Biz.HTC.WH.cs:185081`)
        //    â‡’ **kĂªnh Äá»I TĂC dĂ¹ng láº¡i nguyĂªn truy váº¥n ná»™i bá»™**, ká»ƒ cáº£ tham sá»‘ lá»c tá»± do
        //      `strFt_WhereClause` (ghĂ©p tháº³ng vĂ o `where` qua `zzzzClauseWhere_strFilterWhereClause`).
        //      Port **KHĂ”NG** nháº­n where-clause thĂ´ tá»« client; chá»‰ má»Ÿ cĂ¡c tham sá»‘ lá»c cĂ³ tĂªn.
        // đŸ”´đŸ”´ **Lá»– Há»”NG RBAC â€” BIáº¾N THá»‚ THá»¨ TÆ¯, Náº¶NG NHáº¤T Tá»ª Äáº¦U PHIĂN: THAY Báº°NG Háº°NG Cá»¨NG.**
        //    Trong `Mst_CarDrvTest_GetX` (`Biz.HTC.WH.cs:185084-185102`):
        //      `//alParamsCoupleSql.AddRange(â€¦ "@strBUPatternOfUser", drAbilityOfUser["BUPattern"]);` â† COMMENT
        //      `alParamsCoupleSql.AddRange(new object[] { "@strBUPatternOfUser", **"HTC%"** });`        â† ÄANG CHáº Y
        //      `ON md.DealerCode = mcdt.DealerCode AND (md.BUCode like (**'HTC%'**))--@strBUPatternOfUser)`
        //    â‡’ pháº¡m vi BU **bá»‹ Ä‘Ă³ng cá»©ng `'HTC%'`**, quyá»n tháº­t cá»§a ngÆ°á»i dĂ¹ng bá»‹ comment **HAI Láº¦N**
        //      (má»™t á»Ÿ chá»— bind, má»™t ngay trong má»‡nh Ä‘á» `on`). Há»‡ quáº£ **hai chiá»u**:
        //        Â· ngÆ°á»i dĂ¹ng thuá»™c BU khĂ¡c **khĂ´ng tháº¥y gĂ¬** (dá»¯ liá»‡u cá»§a há» bá»‹ cháº·n); vĂ 
        //        Â· dá»¯ liá»‡u nhĂ³m **HTC bá»‹ lá»™ cho Má»ŒI ngÆ°á»i gá»i**, ká»ƒ cáº£ qua **kĂªnh Ä‘á»‘i tĂ¡c iDealer**.
        //    Bá»‘n biáº¿n thá»ƒ Ä‘Ă£ ghi nháº­n: `left join` mang Ä‘iá»u kiá»‡n (#B45) Â· khai mĂ  khĂ´ng dĂ¹ng
        //    (#B46/#B47/#B50/#B52/#B53) Â· comment trong `on` (#B70) Â· **thay báº±ng háº±ng cá»©ng (#B84)**.
        //    Äá»‘i chá»©ng LĂ€NH: #B78, #B82. đŸ“Œ **Æ¯u tiĂªn cao trong há»“ sÆ¡ gá»­i nghiá»‡p vá»¥/báº£o máº­t** vĂ¬ cháº¡m kĂªnh ngoĂ i.
        //    Port **giá»¯ Ä‘Ăºng nguá»“n** (máº·c Ä‘á»‹nh `HTC%`) nhÆ°ng cho truyá»n `buPattern` vĂ  tráº£ `buPatternApplied`
        //    + `buPatternHardcoded` Ä‘á»ƒ Ä‘o; **khĂ´ng tá»± bá»‹t**.
        // âœ… `Mst_CarModel_GetX` thĂ¬ **khĂ´ng cĂ³ RBAC nĂ o cáº£** â€” danh má»¥c model lĂ  dá»¯ liá»‡u chung; Ä‘Ă¢y lĂ 
        //    thiáº¿t káº¿, khĂ´ng pháº£i Ä‘iá»u kiá»‡n bá»‹ bá» quĂªn (phĂ¢n biá»‡t theo `C0-â€¦quinquagesimus`).
        // đŸ”´ **PhĂ¢n trang theo khuĂ´n chung**: `identity(bigint, 0, 1) MyIdxSeq` trĂªn báº£ng nhĂ¡p, rá»“i
        //    `select Count(0) MyCount` **TRÆ¯á»C** khi cáº¯t trang â‡’ `myCount` lĂ  **tá»•ng toĂ n bá»™**, khĂ´ng pháº£i
        //    sá»‘ dĂ²ng cá»§a trang. Port giá»¯ Ä‘Ăºng thá»© tá»± nĂ y.
        app.MapGet("/api/idealer/carmodels", async (
            AppDbContext db, ITenantContext t, int? recordStart, int? recordCount, string? modelCode, string? modelName) =>
        {
            var start = Math.Max(0, recordStart ?? 0);
            var count = Math.Clamp(recordCount ?? 200, 1, 1000);
            var q = db.CarModelStds.Where(m => m.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(modelCode)) q = q.Where(m => m.ModelCode.Contains(modelCode.Trim()));
            if (!string.IsNullOrWhiteSpace(modelName)) q = q.Where(m => m.ModelName != null && m.ModelName.Contains(modelName.Trim()));
            var all = await q.OrderBy(m => m.ModelCode).AsNoTracking().ToListAsync();
            var myCount = all.Count;                       // `MyCount` Ä‘áº¿m TRÆ¯á»C khi cáº¯t trang
            var items = all.Skip(start).Take(count).Select(m => new
            {
                mcmModelCode = m.ModelCode, mcmModelName = m.ModelName,
                mcmFlagActive = m.FlagActive, mcmFlagBusinessPlan = m.FlagBusinessPlan
            }).ToList();
            return Results.Ok(new
            {
                myCount, recordStart = start, recordCount = count, count = items.Count, items,
                wrapperNote = "iDealer_MstDataCarModel_Get_New20190215 CHI LA VO, goi thang Mst_CarModel_GetX (Biz.HTC.WH.cs:1432) - dung CHUNG ham voi man hinh noi bo.",
                rbacNote = "Mst_CarModel_GetX KHONG co RBAC nao ca - danh muc model la du lieu chung. Day la THIET KE, khong phai dieu kien bi bo quen (phan biet theo C0-...quinquagesimus).",
                whereClauseNote = "Nguon nhan strFt_WhereClause ghep THANG vao 'where' qua zzzzClauseWhere_strFilterWhereClause. Port KHONG nhan where-clause tho tu client; chi mo cac tham so loc co ten.",
                pagingNote = "Khuon chung: identity(bigint,0,1) MyIdxSeq tren bang nhap, roi 'select Count(0) MyCount' TRUOC khi cat trang => myCount la TONG TOAN BO, khong phai so dong cua trang."
            });
        }).RequireAuthorization();


        app.MapGet("/api/idealer/cardrivetests", async (
            AppDbContext db, ITenantContext t, int? recordStart, int? recordCount,
            string? dealerCode, string? modelCode, string? buPattern) =>
        {
            var start = Math.Max(0, recordStart ?? 0);
            var count = Math.Clamp(recordCount ?? 200, 1, 1000);
            // đŸ”´ Nguá»“n ÄĂ“NG Cá»¨NG 'HTC%'. Giá»¯ Ä‘Ăºng nguá»“n lĂ m máº·c Ä‘á»‹nh, cho phĂ©p truyá»n Ä‘á»ƒ ÄO.
            var hardcoded = "HTC%";
            var applied = string.IsNullOrWhiteSpace(buPattern) ? hardcoded : buPattern.Trim();
            var prefix = applied.TrimEnd('%').ToUpperInvariant();

            var dealers = await db.Dealers.Where(d => d.OrgId == t.OrgId)
                .Select(d => new { d.DealerCode, d.DealerName, d.BUCode }).ToListAsync();
            // `inner join Mst_Dealer â€¦ AND (md.BUCode like 'HTC%')` â€” inner join nĂªn Ä‘áº¡i lĂ½ ngoĂ i máº«u Bá» LOáº I.
            var inScope = dealers.Where(d => (d.BUCode ?? "").ToUpperInvariant().StartsWith(prefix))
                .Select(d => d.DealerCode).ToHashSet();

            var q = db.CarDriverTests.Where(x => x.OrgId == t.OrgId);
            var all = await q.AsNoTracking().ToListAsync();
            var beforeScope = all.Count;
            all = all.Where(x => x.DealerCode != null && inScope.Contains(x.DealerCode)).ToList();
            var droppedOutOfBuPattern = beforeScope - all.Count;

            if (!string.IsNullOrWhiteSpace(dealerCode))
                all = all.Where(x => (x.DealerCode ?? "").ToUpperInvariant() == dealerCode.Trim().ToUpperInvariant()).ToList();
            if (!string.IsNullOrWhiteSpace(modelCode))
                all = all.Where(x => (x.ModelCode ?? "").ToUpperInvariant() == modelCode.Trim().ToUpperInvariant()).ToList();

            var myCount = all.Count;                       // `MyCount` Ä‘áº¿m TRÆ¯á»C khi cáº¯t trang
            var items = all.OrderBy(x => x.DealerCode).ThenBy(x => x.DrvTestVIN ?? "", StringComparer.Ordinal)
                .Skip(start).Take(count).Select(x => new
                {
                    mcdtDealerCode = x.DealerCode,
                    mdDealerName = dealers.FirstOrDefault(d => d.DealerCode == x.DealerCode)?.DealerName,
                    mcdtVIN = x.DrvTestVIN, mcdtPlateNo = x.DrvTestPlateNo, mcdtEngineNo = x.DrvTestEngineNo,
                    mcdtModelCode = x.ModelCode, mcdtSpecCode = x.SpecCode, mcdtColorCode = x.ColorCode,
                    mcdtFlagActive = x.FlagActive
                }).ToList();

            return Results.Ok(new
            {
                myCount, recordStart = start, recordCount = count, count = items.Count, items,
                buPatternApplied = applied,
                buPatternHardcoded = hardcoded,
                droppedOutOfBuPattern,
                rbacHoleVariant4 = "LO HONG RBAC - BIEN THE THU TU, NANG NHAT: THAY BANG HANG CUNG. Trong Mst_CarDrvTest_GetX (Biz.HTC.WH.cs:185084-185102): dong bind '@strBUPatternOfUser = drAbilityOfUser[BUPattern]' BI COMMENT, dong DANG CHAY bind hang 'HTC%'; va ngay trong menh de 'on' cung la (md.BUCode like ('HTC%'))--@strBUPatternOfUser). Quyen that cua nguoi dung bi comment HAI LAN.",
                rbacImpact = "He qua HAI CHIEU: (a) nguoi dung thuoc BU khac KHONG THAY GI - du lieu cua ho bi chan; (b) du lieu nhom HTC BI LO CHO MOI NGUOI GOI, ke ca qua KENH DOI TAC iDealer. Uu tien cao trong ho so gui nghiep vu/bao mat vi cham kenh ngoai.",
                rbacVariantsSoFar = "Bon bien the: left join mang dieu kien (#B45) | khai ma khong dung (#B46/#B47/#B50/#B52/#B53) | comment trong 'on' (#B70) | THAY BANG HANG CUNG (#B84). Doi chung LANH: #B78, #B82.",
                wrapperNote = "iDealer_Mst_CarDrvTest_Get_New20190215 CHI LA VO, goi thang Mst_CarDrvTest_GetX (Biz.HTC.WH.cs:185081) - KENH DOI TAC DUNG LAI NGUYEN TRUY VAN NOI BO.",
                whereClauseNote = "Nguon nhan strFt_WhereClause ghep THANG vao 'where'. Port KHONG nhan where-clause tho tu client.",
                pagingNote = "MyCount dem TRUOC khi cat trang => tong toan bo, khong phai so dong cua trang."
            });
        }).RequireAuthorization();


        // ===== #B86 Tá»° SINH CĂ”NG VÄ‚N GIA Háº N Báº¢O LĂƒNH â€” `Pmt_GrtClaimExt_GenAutoX_New20201210` =====
        // Trace LIVE: WS `Pmt_GrtClaimExt_GenAuto` (`WSHTC.asmx.cs:82383`) â†’
        //   `_biz.Pmt_GrtClaimExt_GenAuto_New20201210` (`Biz.HTC.PaymentGrtExt.cs:3072`) â†’
        //   **`Pmt_GrtClaimExt_GenAutoX_New20201210`** (`:2774`).
        //   â ï¸ Ngay táº¡i lá»i gá»i WS cĂ²n dáº¥u váº¿t báº£n cÅ© bá»‹ comment: `â€¦_New20201210(//â€¦_New20200522(` â‡’ báº£n
        //     `_New20200522` **CHáº¾T**. 3B Ä‘o tháº­t, **khá»›p cáº£ 2 mĂ¡y**: start=2774 md5 `f999e20e3047024e762262d27e5b4da0`.
        // đŸ”´ **GOM NHĂ“M THEO Cáº¶P `(DealerCode, BankCode)`** â€” `select distinct t.DealerCode, t.BankCode`
        //    (`:2933-2938`) rá»“i láº·p tá»«ng cáº·p. â‡’ **má»™t cĂ´ng vÄƒn cho Má»–I cáº·p (Ä‘áº¡i lĂ½, ngĂ¢n hĂ ng)**:
        //      Â· KHĂ”NG pháº£i má»™t cĂ´ng vÄƒn cho cáº£ lĂ´ xe;
        //      Â· KHĂ”NG pháº£i má»™t cĂ´ng vÄƒn cho má»—i xe.
        //    Port gom sai khoĂ¡ lĂ  **sinh sai sá»‘ lÆ°á»£ng cĂ´ng vÄƒn** â€” lá»—i khĂ´ng lá»™ ra á»Ÿ báº¥t ká»³ guard nĂ o.
        // đŸ”´ **Sá»‘ cĂ´ng vÄƒn sinh THEO Äáº I LĂ**: `SequenceGetForGrtClaimExtNo(â€¦, TConst.SequenceTypeDMS
        //    .GrtClaimExtNo, **strDealerCode**, â€¦)` â€” tham sá»‘ Ă¡p chĂ³t lĂ  **mĂ£ Ä‘áº¡i lĂ½** â‡’ dĂ£y sá»‘ **riĂªng cho
        //    tá»«ng Ä‘áº¡i lĂ½**, khĂ´ng pháº£i má»™t dĂ£y toĂ n cá»¥c.
        //    â ï¸ Ngay trĂªn Ä‘Ă³, hai cĂ¡ch sinh cÅ© **bá»‹ comment**: `Seq_Common_MyGet(â€¦)` vĂ 
        //      `string.Format("{0}{1}{2}", yyMM, "GRTCEXTNO", â€¦)`. Port theo dĂ²ng ACTIVE.
        // đŸ”´ **TĂI DĂ™NG CHĂNH HĂ€M LÆ¯U THá»¦ CĂ”NG**: má»—i nhĂ³m gá»i `Pmt_GrtClaimExt_SaveX_New20201210(â€¦,
        //    objFlagIsDelete = "0", â€¦)` vá»›i danh sĂ¡ch xe **cá»§a riĂªng nhĂ³m Ä‘Ă³** (`where DealerCode = @â€¦ and
        //    BankCode = @â€¦`). â‡’ tá»± sinh **khĂ´ng cĂ³ Ä‘Æ°á»ng ghi riĂªng**; má»i guard cá»§a luá»“ng thá»§ cĂ´ng váº«n Ă¡p dá»¥ng.
        // đŸ”´ **`NumberOfGuaranteeExt` / `Remark` / `FlagisHTC` lĂ  THAM Sá» Cáº¤P LĂ”**, truyá»n tháº³ng xuá»‘ng má»i
        //    nhĂ³m â€” **máº·c dĂ¹ báº£ng Ä‘áº§u vĂ o CĂ“ cá»™t `NumberOfGuaranteeExt` riĂªng cho tá»«ng xe**
        //    (`MyBuildDBDT_Common` mang nĂ³ vĂ o `#input_Car_Car`, `:2890`). Cá»™t theo dĂ²ng **bá»‹ tham sá»‘ cáº¥p lĂ´
        //    ghi Ä‘Ă¨**. ÄĂ¢y lĂ  báº¥t nháº¥t CĂ“ THáº¬T cá»§a nguá»“n â€” port giá»¯ nguyĂªn, ghi á»Ÿ `perRowVsBatchNote`.
        // đŸ”´ **DĂ’NG ACTIVE vs COMMENT â€” cáº£ khá»‘i kiá»ƒm báº£o lĂ£nh Bá» Táº®T**: trong `#input_Car_Car_Full`, ba
        //    `left join` **bá»‹ comment** (`Pmt_GuaranteeDetail` + Ä‘iá»u kiá»‡n `GuaranteeDetailStatus not in
        //    ('R','C')`, `Pmt_Guarantee` + `GuaranteeStatus not in ('R','C')`, vĂ  `Mst_CarInvoice`)
        //    (`:2921-2932`). DĂ²ng Ä‘ang cháº¡y chá»‰ cĂ²n `left join Car_VIN` rá»“i `left join Car_Car`.
        //    â‡’ **tá»± sinh KHĂ”NG kiá»ƒm tráº¡ng thĂ¡i báº£o lĂ£nh**: xe cĂ³ báº£o lĂ£nh Ä‘Ă£ huá»·/tá»« chá»‘i váº«n Ä‘Æ°á»£c gom vĂ o.
        //    HĂ nh vi THáº¬T; **khĂ´ng tá»± thĂªm Ä‘iá»u kiá»‡n**, chá»‰ Ä‘o vĂ  bĂ¡o.
        // đŸ”´ Äáº§u vĂ o lĂ  **Báº¢NG `Car_Car`**: thiáº¿u â‡’ `â€¦_Input_Car_CarTblNotFound`; **rá»—ng â‡’ Bá» Tá»ª CHá»I**
        //    (`â€¦_Input_Car_CarTblInvalid`) â€” cĂ¹ng khuĂ´n #B82, khĂ¡c #B76.
        // ÄĂƒ TRáº¢ Ná»¢: `GrtClaimExt.BankCode` Ä‘Ă£ Ä‘Æ°á»£c bá»• sung trĂªn entity vĂ  Seeder (Â§12), lÆ°u trá»±c tiáº¿p ná»­a khoĂ¡ gom nhĂ³m ngĂ¢n hĂ ng trĂªn header cĂ´ng vÄƒn sinh tá»± Ä‘á»™ng.
        app.MapPost("/api/grtclaimexts/gen-auto", async (
            GrtClaimExtGenAutoDto dto, AppDbContext db, ITenantContext t,
            System.Security.Claims.ClaimsPrincipal user) =>
        {
            if (dto.Cars is null)
                return Results.BadRequest(new { error = "Pmt_GrtClaimExt_GenAuto_Input_Car_CarTblNotFound" });
            var rows = dto.Cars.Where(c => !string.IsNullOrWhiteSpace(c.VIN)).ToList();
            if (rows.Count == 0)
                return Results.BadRequest(new { error = "Pmt_GrtClaimExt_GenAuto_Input_Car_CarTblInvalid" });

            var by = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var now = DateTime.Now;

            // `#input_Car_Car_Full`: dĂ²ng ACTIVE chá»‰ `left join Car_VIN` rá»“i `left join Car_Car`
            // (khá»‘i kiá»ƒm báº£o lĂ£nh Ä‘Ă£ bá»‹ comment á»Ÿ nguá»“n).
            var vins = rows.Select(r => (r.VIN ?? "").Trim().ToUpperInvariant()).ToHashSet();
            var cars = await db.CarVinMasters.Where(c => c.OrgId == t.OrgId && vins.Contains(c.VIN))
                .Select(c => new { c.VIN, c.DealerCode }).ToListAsync();
            var dealerByVin = cars.ToDictionary(c => c.VIN, c => c.DealerCode);
            var noCarRow = rows.Count(r => !dealerByVin.ContainsKey((r.VIN ?? "").Trim().ToUpperInvariant()));

            // đŸ”´ Gom nhĂ³m theo Cáº¶P (DealerCode, BankCode) â€” `select distinct`.
            var enriched = rows.Select(r =>
            {
                var vin = (r.VIN ?? "").Trim().ToUpperInvariant();
                dealerByVin.TryGetValue(vin, out var dcFromCar);
                return new
                {
                    VIN = vin,
                    CarId = (r.CarId ?? "").Trim(),
                    DealerCode = (string.IsNullOrWhiteSpace(r.DealerCode) ? dcFromCar : r.DealerCode.Trim().ToUpperInvariant()) ?? "",
                    BankCode = (r.BankCode ?? "").Trim().ToUpperInvariant(),
                    GuaranteeNo = (r.GuaranteeNo ?? "").Trim()
                };
            }).ToList();

            var groups = enriched.GroupBy(x => (x.DealerCode, x.BankCode))
                .OrderBy(g => g.Key.DealerCode, StringComparer.Ordinal)
                .ThenBy(g => g.Key.BankCode, StringComparer.Ordinal).ToList();

            var created = new List<object>();
            foreach (var g in groups)
            {
                // đŸ”´ DĂ£y sá»‘ RIĂNG theo Ä‘áº¡i lĂ½ (tham sá»‘ Ă¡p chĂ³t cá»§a SequenceGetForGrtClaimExtNo lĂ  DealerCode).
                var seqPrefix = $"{now:yyMM}GRTCEXT{g.Key.DealerCode}";
                var used = await db.GrtClaimExts
                    .Where(x => x.OrgId == t.OrgId && x.GrtClaimExtNo.StartsWith(seqPrefix)).CountAsync();
                var no = $"{seqPrefix}{(used + 1):D4}";

                var head = new GrtClaimExt
                {
                    OrgId = t.OrgId,
                    GrtClaimExtNo = no,
                    DealerCode = g.Key.DealerCode,
                    BankCode = g.Key.BankCode,
                    // đŸ”´ Tham sá»‘ Cáº¤P LĂ” ghi Ä‘Ă¨ cá»™t theo dĂ²ng.
                    NumberOfGuaranteeExt = dto.NumberOfGuaranteeExt <= 0 ? 1 : dto.NumberOfGuaranteeExt,
                    TotalCarNoStart = g.Count(),
                    SignStatus = "P",
                    Remark = dto.Remark,
                    CreatedBy = by,
                    LogLUDateTime = now, LogLUBy = by
                };
                db.GrtClaimExts.Add(head);
                await db.SaveChangesAsync();

                foreach (var c in g)
                    db.GrtClaimExtCars.Add(new GrtClaimExtCar
                    {
                        OrgId = t.OrgId, GrtClaimExtId = head.Id,
                        CarId = c.CarId, VIN = c.VIN, GuaranteeNo = c.GuaranteeNo,
                        SignStatusDtl = "P", LogLUDateTime = now, LogLUBy = by
                    });
                await db.SaveChangesAsync();

                created.Add(new { grtClaimExtNo = no, dealerCode = g.Key.DealerCode, bankCode = g.Key.BankCode, carCount = g.Count() });
            }

            return Results.Ok(new
            {
                inputCars = rows.Count,
                groupCount = groups.Count,
                created,
                noCarRow,
                numberOfGuaranteeExt = dto.NumberOfGuaranteeExt,
                remark = dto.Remark,
                flagIsHTC = dto.FlagisHTC,
                groupingNote = "GOM NHOM THEO CAP (DealerCode, BankCode) - 'select distinct t.DealerCode, t.BankCode' roi lap tung cap => MOT cong van cho MOI cap (dai ly, ngan hang). KHONG phai mot cong van cho ca lo, cung KHONG phai mot cong van moi xe. Gom sai khoa la SINH SAI SO LUONG cong van - loi khong lo ra o bat ky guard nao.",
                sequenceNote = "So cong van sinh THEO DAI LY: SequenceGetForGrtClaimExtNo(..., SequenceTypeDMS.GrtClaimExtNo, strDealerCode, ...) - tham so ap chot la MA DAI LY => day so RIENG cho tung dai ly, khong phai mot day toan cuc. Hai cach sinh cu (Seq_Common_MyGet va string.Format yyMM+GRTCEXTNO) DA BI COMMENT.",
                reuseSaveNote = "TAI DUNG CHINH HAM LUU THU CONG: moi nhom goi Pmt_GrtClaimExt_SaveX_New20201210(..., objFlagIsDelete='0', ...) voi danh sach xe CUA RIENG NHOM DO. Tu sinh KHONG co duong ghi rieng; moi guard cua luong thu cong van ap dung.",
                perRowVsBatchNote = "NumberOfGuaranteeExt / Remark / FlagisHTC la THAM SO CAP LO, truyen thang xuong moi nhom - MAC DU bang dau vao CO cot NumberOfGuaranteeExt rieng cho tung xe (MyBuildDBDT_Common mang no vao #input_Car_Car). Cot theo dong BI THAM SO CAP LO GHI DE. Bat nhat CO THAT cua nguon - port giu nguyen.",
                guaranteeCheckDisabledNote = "DONG ACTIVE vs COMMENT: trong #input_Car_Car_Full, BA left join BI COMMENT - Pmt_GuaranteeDetail (+ GuaranteeDetailStatus not in ('R','C')), Pmt_Guarantee (+ GuaranteeStatus not in ('R','C')) va Mst_CarInvoice. Dong dang chay chi con left join Car_VIN roi left join Car_Car => TU SINH KHONG KIEM TRANG THAI BAO LANH: xe co bao lanh da huy/tu choi VAN duoc gom vao. Hanh vi THAT; KHONG tu them dieu kien.",
                emptyInputNote = "Dau vao la BANG Car_Car: thieu => Input_Car_CarTblNotFound; RONG => BI TU CHOI (Input_Car_CarTblInvalid). Cung khuon #B82, khac #B76.",
                deadVersionNote = "Ngay tai loi goi WS con dau vet ban cu bi comment: '_New20201210(//_New20200522(' => ban _New20200522 CHET.",
                bankCodeDebt = "ÄĂƒ TRáº¢ Ná»¢ 1:1: GrtClaimExt.BankCode Ä‘Ă£ Ä‘Æ°á»£c bá»• sung trĂªn entity vĂ  Seeder (Â§12), lÆ°u trá»±c tiáº¿p ná»­a khoĂ¡ gom nhĂ³m ngĂ¢n hĂ ng trĂªn header cĂ´ng vÄƒn sinh tá»± Ä‘á»™ng."
            });
        }).RequireAuthorization();


        // ===== #B87 KIá»‚M TRÆ¯á»C KHI Sá»¬A DANH Má»¤C SPEC â€” `Mst_CarSpecUpdateCheck_New20181115` =====
        // Trace LIVE: WS `Mst_CarSpecUpdateCheck` (`WSHTC.asmx.cs:34841`) â†’
        //   **`_biz.Mst_CarSpecUpdateCheck_New20181115`** (`BizHTC.Car.Profile.cs:507`) â€” **báº£n DUY NHáº¤T**
        //   trong file (file chá»‰ cĂ³ Ä‘Ăºng má»™t hĂ m `public DataSet`).
        //   3B Ä‘o tháº­t, **khá»›p cáº£ 2 mĂ¡y**: start=507 md5 `6a67e7a8456429012fc1507795a34145`.
        // â ï¸ **CHá»ˆ KIá»‚M, KHĂ”NG GHI** â€” hĂ m khĂ´ng cĂ³ `SaveData`/`update` nĂ o; nĂ³ lĂ  **cá»•ng cháº·n cháº¡y TRÆ¯á»C**
        //    lá»‡nh sá»­a spec. Port lĂ  endpoint `.../check`, **khĂ´ng** Ä‘á»¥ng dá»¯ liá»‡u.
        // đŸ”´ **GUARD LĂ•I CĂ“ ÄIá»€U KIá»†N KĂ‰P â€” ráº¥t dá»… port thĂ nh má»™t váº¿**:
        //      `if (FlagInvoiceFactory_Má»I != FlagInvoiceFactory_CÅ¨)`
        //         `if (Ä‘Ă£ cĂ³ VIN dĂ¹ng SpecCode nĂ y) â†’ throw â€¦_VINExist`
        //    â‡’ **chá»‰ cháº·n khi Äá»”I cá» `FlagInvoiceFactory`** *VĂ€* spec **Ä‘Ă£ phĂ¡t sinh VIN**.
        //    Â· Sá»­a cĂ¡c trÆ°á»ng **khĂ¡c** (tĂªn, mĂ´ táº£â€¦) trĂªn spec Ä‘Ă£ cĂ³ VIN â‡’ **VáºªN ÄÆ¯á»¢C**.
        //    Â· Äá»•i cá» trĂªn spec **chÆ°a cĂ³ VIN** â‡’ **VáºªN ÄÆ¯á»¢C**.
        //    Port thĂ nh "spec Ä‘Ă£ cĂ³ VIN thĂ¬ cáº¥m sá»­a" lĂ  **cháº·t hÆ¡n nguá»“n** (`C0-â€¦quinquagesimussextus`).
        // đŸ”´ CĂ¡ch nguá»“n tĂ¬m "Ä‘Ă£ cĂ³ VIN": `#tbl_Mst_CarSpec_Filter` (theo `SpecCode`) rá»“i
        //    **`INNER JOIN Car_VIN cv ON t.SpecCode = cv.SpecCode`** â€” dĂ² theo **`Car_VIN.SpecCode`**,
        //    KHĂ”NG pháº£i `ActualSpec`. Hai cá»™t nĂ y khĂ¡c nhau á»Ÿ nhiá»u mĂ n khĂ¡c; Ä‘á»«ng dĂ¹ng láº«n.
        // đŸ”´ **KhoĂ¡ trĂ¹ng TRONG LĂ”**: nguá»“n dá»±ng `strKeyDetail = "|" + SpecCode + "|"` vĂ  nĂ©m
        //    `â€¦_DuplicateKeyDetail` náº¿u láº·p â€” kiá»ƒm **trĂ¹ng trong chĂ­nh danh sĂ¡ch gá»­i lĂªn**, khĂ´ng pháº£i trĂ¹ng DB.
        // đŸ”´ Spec khĂ´ng tá»“n táº¡i trong DB â‡’ `â€¦_SpecCodeNotFound`.
        // â ï¸ **LĂ´ Rá»–NG = THĂ€NH CĂ”NG, khĂ´ng lĂ m gĂ¬**: toĂ n bá»™ thĂ¢n náº±m trong
        //    `if (Tables.Contains("Mst_CarSpec") && Rows.Count >= 1)`, vĂ  nhĂ¡nh nĂ©m
        //    `â€¦_TableDetailBeBlank` **Ä‘Ă£ bá»‹ comment** (`:562-566`). CĂ¹ng khuĂ´n #B76, **khĂ¡c** #B82/#B86.
        // â ï¸ **Lá»—i NHĂƒN trong nguá»“n** (ghi nháº­n, khĂ´ng sá»­a): khi nĂ©m `â€¦_VINExist`, tham sá»‘ cháº©n Ä‘oĂ¡n váº«n
        //    Ä‘áº·t tĂªn **`"SpecCodeNotFound"`** (`:645`) â€” nhĂ£n sai do copy-paste, **giĂ¡ trá»‹ thĂ¬ Ä‘Ăºng**.
        //    Port tráº£ cáº£ hai tĂªn Ä‘á»ƒ Ä‘á»‘i chiáº¿u Ä‘Æ°á»£c vá»›i log nguá»“n.
        app.MapPost("/api/carspecs/update-check", async (
            List<CarSpecUpdateCheckDto> specs, AppDbContext db, ITenantContext t) =>
        {
            // LĂ´ rá»—ng â‡’ thĂ nh cĂ´ng, khĂ´ng lĂ m gĂ¬ (nhĂ¡nh nĂ©m Ä‘Ă£ bá»‹ comment á»Ÿ nguá»“n).
            var rows = (specs ?? new()).Where(s => !string.IsNullOrWhiteSpace(s.SpecCode)).ToList();
            if (rows.Count == 0)
                return Results.Ok(new
                {
                    checkedCount = 0, ok = true, emptyInputAccepted = true,
                    emptyInputNote = "Lo RONG = THANH CONG, khong lam gi: toan bo than nam trong 'if (Tables.Contains(\"Mst_CarSpec\") && Rows.Count >= 1)' va nhanh nem _TableDetailBeBlank DA BI COMMENT (:562-566). Cung khuon #B76, KHAC #B82/#B86."
                });

            var seen = new HashSet<string>(StringComparer.Ordinal);
            var results = new List<object>();

            foreach (var (s, i) in rows.Select((s, i) => (s, i)))
            {
                var specCode = (s.SpecCode ?? "").Trim();
                // đŸ”´ TrĂ¹ng khoĂ¡ TRONG LĂ” (khĂ´ng pháº£i trĂ¹ng DB).
                var keyDetail = $"|{specCode}|";
                if (!seen.Add(keyDetail))
                    return Results.BadRequest(new
                    {
                        error = "Mst_CarSpecUpdateCheck_DuplicateKeyDetail",
                        check = new { Mst_CarSpec_Idx = i, strKeyDetail = keyDetail }
                    });

                var dbSpec = await db.CarSpecs
                    .FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.SpecCode == specCode);
                if (dbSpec is null)
                    return Results.BadRequest(new
                    {
                        error = "Mst_CarSpecUpdateCheck_SpecCodeNotFound",
                        check = new { Mst_CarSpec_Idx = i, SpecCodeNotFound = specCode }
                    });

                var flagNew = (s.FlagInvoiceFactory ?? "").Trim();
                var flagOld = (dbSpec.FlagInvoiceFactory ?? "").Trim();

                // đŸ”´ CHá»ˆ dĂ² VIN khi cá» THAY Äá»”I â€” Ä‘iá»u kiá»‡n kĂ©p.
                string? vinExist = null;
                if (flagNew != flagOld)
                {
                    // `INNER JOIN Car_VIN cv ON t.SpecCode = cv.SpecCode` â€” theo `SpecCode`, KHĂ”NG pháº£i `ActualSpec`.
                    vinExist = await db.CarVinMasters
                        .Where(v => v.OrgId == t.OrgId && v.SpecCode == specCode)
                        .Select(v => v.VIN).FirstOrDefaultAsync();
                    if (vinExist is not null)
                        return Results.BadRequest(new
                        {
                            error = "Mst_CarSpecUpdateCheck_VINExist",
                            check = new
                            {
                                Mst_CarSpec_Idx = i,
                                // â ï¸ Nguá»“n Ä‘áº·t nhĂ£n SAI lĂ  "SpecCodeNotFound"; tráº£ cáº£ hai Ä‘á»ƒ Ä‘á»‘i chiáº¿u log nguá»“n.
                                SpecCodeNotFound = specCode,
                                SpecCode = specCode,
                                VINExist = vinExist
                            },
                            labelQuirk = "Nguon dat nhan tham so chan doan la 'SpecCodeNotFound' ngay trong nhanh nem _VINExist (:645) - NHAN SAI do copy-paste, GIA TRI thi dung. Port tra ca hai ten."
                        });
                }

                results.Add(new
                {
                    idx = i, specCode,
                    flagInvoiceFactoryOld = flagOld, flagInvoiceFactoryNew = flagNew,
                    flagChanged = flagNew != flagOld,
                    vinChecked = flagNew != flagOld,
                    ok = true
                });
            }

            return Results.Ok(new
            {
                checkedCount = results.Count, ok = true, items = results,
                readOnlyNote = "CHI KIEM, KHONG GHI - ham nguon khong co SaveData/update nao; no la CONG CHAN chay TRUOC lenh sua spec.",
                coreGuardNote = "GUARD LOI CO DIEU KIEN KEP: 'if (FlagInvoiceFactory MOI != CU) { if (da co VIN dung SpecCode nay) throw _VINExist }'. => CHI chan khi DOI co FlagInvoiceFactory VA spec DA phat sinh VIN. Sua truong KHAC tren spec da co VIN VAN DUOC; doi co tren spec CHUA co VIN cung VAN DUOC. Port thanh 'spec da co VIN thi cam sua' la CHAT HON NGUON.",
                vinLookupNote = "Cach tim 'da co VIN': #tbl_Mst_CarSpec_Filter theo SpecCode roi INNER JOIN Car_VIN cv ON t.SpecCode = cv.SpecCode - do theo Car_VIN.SpecCode, KHONG phai ActualSpec. Hai cot nay khac nhau o nhieu man khac; dung dung lan.",
                duplicateKeyNote = "Khoa trung TRONG LO: nguon dung strKeyDetail = '|' + SpecCode + '|' va nem _DuplicateKeyDetail neu lap - kiem trung trong CHINH DANH SACH GUI LEN, khong phai trung DB."
            });
        }).RequireAuthorization();


        // ===== #B89 DANH Má»¤C VĂ™NG â€” `Mst_Zone_Get` + `Mst_Zone_Update` =====
        // Trace LIVE: WS `:99922` â†’ `_biz.Mst_Zone_Get` (`BizHTC.MasterData.cs:4141`, thĂ¢n á»Ÿ
        //   **`Mst_Zone_GetX`** `:4265`) Â· WS `:100001` â†’ `_biz.Mst_Zone_Update` (`:4431`).
        //   3B Ä‘o tháº­t, **khá»›p cáº£ 2 mĂ¡y**: `4265/207ad15202991ad10621599e58cc211e` Â·
        //   `4431/62f7e5d22c9eb3fa63863af1caf6ce4a`.
        // đŸ”´ **`Mst_Zone` lĂ  Báº¢NG DANH Má»¤C RIĂNG, KHĂ”NG pháº£i `Mst_DealerZone`**. Port cÅ© chá»‰ cĂ³ báº£ng **GHĂ‰P**
        //    Ä‘áº¡i lĂ½â†”vĂ¹ng (`/api/dealerzones`) â‡’ **khĂ´ng cĂ³ nÆ¡i khai bĂ¡o vĂ¹ng**, má»i `ZoneCode` trĂªn toĂ n há»‡
        //    thá»‘ng lĂ  **chuá»—i tá»± do** khĂ´ng Ä‘á»‘i chiáº¿u Ä‘Æ°á»£c. ÄĂ£ thĂªm entity + báº£ng á»Ÿ Â§12.
        //    â ï¸ Nhiá»u bĂ¡o cĂ¡o phiĂªn B (#B70/#B72/#B78â€¦) lá»c theo `Mst_DealerZone.FlagActive` â€” Ä‘Ă³ lĂ  cá» cá»§a
        //      **báº£n GHĂ‰P**, khĂ¡c `Mst_Zone.FlagActive` (cá» cá»§a **chĂ­nh vĂ¹ng**). Hai cá» Ä‘á»™c láº­p.
        // đŸ”´ **`Mst_Zone_Update` CHá»ˆ Ä‘á»•i Ä‘Æ°á»£c `FlagActive`** â€” `zzB_Update_Mst_Zone_ClauseSet_zzE` chá»‰ cĂ³
        //    `LogLUDTime`, `LogLUBy`, **`FlagActive`** (`:4657-4660`). **KhĂ´ng** sá»­a Ä‘Æ°á»£c `ZoneName`, vĂ 
        //    **khĂ´ng** cĂ³ Ä‘Æ°á»ng THĂM/XOĂ vĂ¹ng qua WS nĂ y â‡’ vĂ¹ng pháº£i Ä‘Æ°á»£c táº¡o báº±ng con Ä‘Æ°á»ng khĂ¡c.
        //    Port Ä‘Ăºng pháº¡m vi Ä‘Ă³: endpoint lĂ  **toggle**, khĂ´ng pháº£i upsert.
        // â ï¸ **TĂªn cá»™t dáº¥u váº¿t lĂ  `LogLUDTime`** (KHĂ”NG cĂ³ "ate") â€” khĂ¡c `LogLUDateTime` dĂ¹ng á»Ÿ háº§u háº¿t báº£ng
        //    khĂ¡c cá»§a 2010.HTC. Giá»¯ Ä‘Ăºng tĂªn nguá»“n Ä‘á»ƒ Ä‘á»‘i chiáº¿u dá»¯ liá»‡u tháº­t vá» sau.
        // đŸ”´ Nguá»“n ghi **cáº£ `_dbMain` vĂ  `_dbWH`** (hai láº§n `MyBuildDBDT_Common` + cĂ¹ng má»™t cĂ¢u update).
        // đŸ”´ `Mst_Zone_CheckDB(â€¦, TConst.Flag.Yes, **""**, â€¦)` â€” vĂ¹ng **pháº£i tá»“n táº¡i**, nhÆ°ng tham sá»‘
        //    `strFlagActiveListToCheck` truyá»n **chuá»—i Rá»–NG** â‡’ **cá»‘ Ă½ KHĂ”NG kiá»ƒm** vĂ¹ng Ä‘ang báº­t hay táº¯t
        //    (náº¿u khĂ´ng thĂ¬ khĂ´ng bao giá» báº­t láº¡i Ä‘Æ°á»£c vĂ¹ng Ä‘Ă£ táº¯t). Xem `C0-â€¦sexagesimusprimus`.
        // đŸ”´ PhĂ¢n trang khuĂ´n chung: `identity(bigint, 0, 1) MyIdxSeq` + `select Count(0) MyCount` **TRÆ¯á»C**
        //    khi cáº¯t trang; nguá»“n `order by mz.ZoneCode asc`.
        app.MapGet("/api/zones", async (
            AppDbContext db, ITenantContext t, int? recordStart, int? recordCount, string? zoneCode, string? flagActive) =>
        {
            var start = Math.Max(0, recordStart ?? 0);
            var count = Math.Clamp(recordCount ?? 200, 1, 1000);
            var q = db.MstZones.Where(z => z.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(zoneCode)) q = q.Where(z => z.ZoneCode.Contains(zoneCode.Trim()));
            if (!string.IsNullOrWhiteSpace(flagActive)) q = q.Where(z => z.FlagActive == flagActive.Trim());
            var all = await q.OrderBy(z => z.ZoneCode).AsNoTracking().ToListAsync();     // `order by mz.ZoneCode asc`
            var myCount = all.Count;                                       // `MyCount` Ä‘áº¿m TRÆ¯á»C khi cáº¯t trang
            var items = all.Skip(start).Take(count).Select(z => new
            {
                mzZoneCode = z.ZoneCode, mzZoneName = z.ZoneName, mzFlagActive = z.FlagActive,
                mzLogLUDTime = z.LogLUDTime, mzLogLUBy = z.LogLUBy
            }).ToList();
            return Results.Ok(new
            {
                myCount, recordStart = start, recordCount = count, count = items.Count, items,
                tableNote = "Mst_Zone la BANG DANH MUC RIENG, KHONG phai Mst_DealerZone (bang GHEP dai ly<->vung). Port cu chi co bang ghep => khong co noi khai bao vung, moi ZoneCode la chuoi tu do.",
                twoFlagsNote = "Nhieu bao cao (#B70/#B72/#B78...) loc theo Mst_DealerZone.FlagActive - do la co cua BAN GHEP, KHAC Mst_Zone.FlagActive (co cua CHINH VUNG). Hai co DOC LAP.",
                columnNameQuirk = "Cot dau vet ten la LogLUDTime (KHONG co 'ate') - khac LogLUDateTime dung o hau het bang khac cua 2010.HTC.",
                pagingNote = "identity(bigint,0,1) MyIdxSeq + 'select Count(0) MyCount' TRUOC khi cat trang; nguon order by mz.ZoneCode asc."
            });
        }).RequireAuthorization();


        // merge: gá»¡ route trĂ¹ng: app.MapGet("/api/syspartners", async (AppDbContext db, ITenantContext t, string? partnerCodeList) =>

        // ===== #B101 TRA KHĂCH HĂ€NG Äáº I LĂ â€” KĂNH `OS_` â€” `OS_DLS_DealerCustomer_Get` =====
        // Trace LIVE: WS â†’ **`_biz.OS_DLS_DealerCustomer_Get`** (`BizHTC.DealerSales.cs:1260`).
        //   3B Ä‘o tháº­t, **khá»›p cáº£ 2 mĂ¡y**: start=1260 md5 `f01a6eaa3af03ca8295bab10bc11b303`.
        // đŸ”´đŸ”´đŸ”´ **Lá»– Há»”NG RBAC â€” BIáº¾N THá»‚ THá»¨ NÄ‚M, Náº¶NG NHáº¤T Cá»¦A Cáº¢ PHIĂN B:
        //    `@strBUPatternOfUser` ÄÆ¯á»¢C Dá»°NG Tá»ª THAM Sá» DO CHĂNH CLIENT Gá»¬I LĂN.**
        //    `BizHTC.DealerSales.cs:1332-1346`:
        //      `if (strDealerCodeConditionList != null && != "" && != "HTC")`
        //          `strBUPatternGet = "HTC." + **strDealerCodeConditionList** + "%";`
        //      `if (strDealerCodeConditionList == "HTC" || == null || == "")`
        //          `strBUPatternGet = **"HTC%"**;`
        //      `alParamsCoupleSql.AddRange(new object[] { "@strBUPatternOfUser", strBUPatternGet`
        //          `//**drAbilityOfUser["BUPattern"]** //HTC.VC006 % });`  â† quyá»n THáº¬T bá»‹ comment táº¡i chá»— bind
        //    rá»“i dĂ¹ng nguyĂªn trong `inner join Mst_Dealer md on â€¦ and (md.BUCode like @strBUPatternOfUser)`
        //    â€” **kĂ¨m Ä‘Ăºng chĂº thĂ­ch** *"Must inner join to filter AbilityOfUser"*.
        //    â‡’ **CLIENT Tá»° CHá»ŒN PHáº M VI Dá»® LIá»†U MĂŒNH ÄÆ¯á»¢C XEM**: gá»­i `dealerCode` rá»—ng / `"HTC"` â‡’ pattern
        //      thĂ nh **`"HTC%"`** = **TOĂ€N Bá»˜ khĂ¡ch hĂ ng cá»§a Má»ŒI Ä‘áº¡i lĂ½ nhĂ³m HTC**.
        //    â ï¸ Náº·ng hÆ¡n #B84 (háº±ng cá»©ng `'HTC%'`): á»Ÿ #B84 pháº¡m vi **sai nhÆ°ng Cá» Äá»NH**; á»Ÿ Ä‘Ă¢y pháº¡m vi
        //      **do client Ä‘iá»u khiá»ƒn**. VĂ  tiá»n tá»‘ **`OS_`** cho tháº¥y Ä‘Ă¢y lĂ  **kĂªnh ngoĂ i**.
        //    đŸ“Œ **Xáº¾P Æ¯U TIĂN Sá» 1** trong há»“ sÆ¡ gá»­i nghiá»‡p vá»¥/báº£o máº­t, trĂªn cáº£ #B84.
        //    Port **giá»¯ Ä‘Ăºng hĂ nh vi nguá»“n** (Ä‘á»ƒ Ä‘á»‘i chiáº¿u sá»‘ liá»‡u) nhÆ°ng: tráº£ `buPatternApplied` +
        //    `buPatternFromClient = true`, vĂ  má»Ÿ cá» **`enforceBuScope=1`** Ä‘á»ƒ Ă©p vá» pháº¡m vi tháº­t khi cáº§n.
        //    **KHĂ”NG tá»± bá»‹t** â€” quyáº¿t Ä‘á»‹nh lĂ  cá»§a nghiá»‡p vá»¥/báº£o máº­t.
        // đŸ”´ `GenderText` lĂ  cá»™t **SUY RA trong SQL**: `case when Gender='0' then N'Nam' when '1' then N'Ná»¯' end`
        //    â€” **KHĂ”NG cĂ³ nhĂ¡nh `else`** â‡’ giĂ¡ trá»‹ khĂ¡c "0"/"1" (ká»ƒ cáº£ NULL) â‡’ **`GenderText` = NULL**.
        // đŸ”´ `left join Mst_District` ná»‘i báº±ng **Cáº¶P `(DistrictCode, ProvinceCode)`**, khĂ´ng chá»‰ mĂ£ huyá»‡n â€”
        //    mĂ£ huyá»‡n cá»§a 2010.HTC **khĂ´ng duy nháº¥t toĂ n quá»‘c**.
        // đŸ”´ PhĂ¢n trang: `MyRowIdx_Start = nResultRecordStart + 1` â€” nguá»“n ghi rĂµ *"C# based from 0 but
        //    SqlIdx based from 1"*; `MyCount` Ä‘áº¿m **TRÆ¯á»C** khi cáº¯t trang.
        app.MapGet("/api/os/dealercustomers", async (
            AppDbContext db, ITenantContext t,
            string? dealerCode, string? fullNamePattern, string? phoneNoPattern,
            int? recordStart, int? recordCount, string? enforceBuScope, string? buPatternOfUser) =>
        {
            var start = Math.Max(0, recordStart ?? 0);
            var count = Math.Clamp(recordCount ?? 200, 1, 1000);

            // đŸ”´ Dá»±ng pattern ÄĂNG nhÆ° nguá»“n â€” tá»« tham sá»‘ CLIENT.
            var dlrParam = (dealerCode ?? "").Trim();
            var buPatternFromClient = (dlrParam.Length == 0 || dlrParam.Equals("HTC", StringComparison.OrdinalIgnoreCase))
                ? "HTC%"
                : "HTC." + dlrParam + "%";
            // Pháº¡m vi THáº¬T cá»§a ngÆ°á»i dĂ¹ng (nguá»“n Ä‘Ă£ comment) â€” chá»‰ dĂ¹ng khi báº­t cá».
            var realPattern = (buPatternOfUser ?? "").Trim();
            var applied = (enforceBuScope == "1" && realPattern.Length > 0) ? realPattern : buPatternFromClient;
            var prefix = applied.TrimEnd('%').ToUpperInvariant();

            var dealers = await db.Dealers.Where(d => d.OrgId == t.OrgId)
                .Select(d => new { d.DealerCode, d.BUCode }).ToListAsync();
            // `inner join Mst_Dealer md â€¦ and (md.BUCode like @strBUPatternOfUser)` â€” inner join, loáº¡i tháº³ng.
            var inScope = dealers.Where(d => (d.BUCode ?? "").ToUpperInvariant().StartsWith(prefix))
                .Select(d => d.DealerCode).ToHashSet();

            var all = await db.DealerCustomers.Where(c => c.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var beforeScope = all.Count;
            all = all.Where(c => inScope.Contains(c.DealerCode)).ToList();
            var droppedOutOfScope = beforeScope - all.Count;

            if (!string.IsNullOrWhiteSpace(fullNamePattern))
                all = all.Where(c => (c.FullName ?? "").Contains(fullNamePattern.Trim(), StringComparison.OrdinalIgnoreCase)).ToList();
            if (!string.IsNullOrWhiteSpace(phoneNoPattern))
                all = all.Where(c => (c.PhoneNo ?? "").Contains(phoneNoPattern.Trim(), StringComparison.OrdinalIgnoreCase)).ToList();

            var myCount = all.Count;                        // `MyCount` Ä‘áº¿m TRÆ¯á»C khi cáº¯t trang
            var page = all.OrderBy(c => c.CustomerCode, StringComparer.Ordinal).Skip(start).Take(count).ToList();

            var provinces = (await db.MstProvinces.Where(m => m.OrgId == t.OrgId) /* #325 nguá»“n duy nháº¥t tá»‰nh */
                .Select(m => new { Code = m.ProvinceCode, Name = m.ProvinceName ?? "", ParentCode = m.AreaCode }).ToListAsync())
                .GroupBy(p => p.Code).ToDictionary(g => g.Key!, g => g.First());
            // `left join Mst_District` theo Cáº¶P (DistrictCode, ProvinceCode).
            var districts = (await db.MstDistricts.Where(m => m.OrgId == t.OrgId) /* #325 nguá»“n duy nháº¥t huyá»‡n */
                .Select(m => new { Code = m.DistrictCode, Name = m.DistrictName ?? "", ParentCode = m.ProvinceCode }).ToListAsync())
                .GroupBy(d => (d.Code ?? "", d.ParentCode ?? "")).ToDictionary(g => g.Key, g => g.First());

            var items = page.Select(c =>
            {
                provinces.TryGetValue(c.ProvinceCode ?? "", out var mp);
                districts.TryGetValue((c.DistrictCode ?? "", c.ProvinceCode ?? ""), out var md);
                return new
                {
                    dlsdcCustomerCode = c.CustomerCode, dlsdcDealerCode = c.DealerCode,
                    dlsdcFullName = c.FullName, dlsdcFullNameEN = c.FullNameEN,
                    dlsdcAddress = c.Address, dlsdcPhoneNo = c.PhoneNo, dlsdcEmail = c.Email,
                    dlsdcTaxCode = c.TaxCode, dlsdcGender = c.Gender,
                    // đŸ”´ `case â€¦ end` KHĂ”NG cĂ³ `else` â‡’ giĂ¡ trá»‹ khĂ¡c "0"/"1" (ká»ƒ cáº£ NULL) â‡’ NULL.
                    GenderText = c.Gender == "0" ? "Nam" : c.Gender == "1" ? "Ná»¯" : null,
                    mp_AreaCode = mp?.ParentCode, mp_ProvinceCode = mp?.Code, mp_ProvinceName = mp?.Name,
                    md_DistrictCode = md?.Code, md_DistrictName = md?.Name
                };
            }).ToList();

            return Results.Ok(new
            {
                myCount, recordStart = start, recordCount = count, count = items.Count, items,
                buPatternApplied = applied,
                buPatternFromClient,
                buPatternIsClientControlled = enforceBuScope != "1",
                droppedOutOfScope,
                rbacHoleVariant5 = "LO HONG RBAC - BIEN THE THU NAM, NANG NHAT CUA CA PHIEN B: @strBUPatternOfUser DUOC DUNG TU THAM SO DO CHINH CLIENT GUI LEN (BizHTC.DealerSales.cs:1332-1346). Neu strDealerCodeConditionList khac rong/khac 'HTC' => pattern = 'HTC.' + <gia tri client> + '%'; neu rong hoac 'HTC' => pattern = 'HTC%'. Dong lay quyen that drAbilityOfUser['BUPattern'] BI COMMENT NGAY TAI CHO BIND. Sau do dung nguyen trong inner join Mst_Dealer ... and (md.BUCode like @strBUPatternOfUser), KEM DUNG chu thich 'Must inner join to filter AbilityOfUser'.",
                rbacImpact = "CLIENT TU CHON PHAM VI DU LIEU MINH DUOC XEM: gui dealerCode rong hoac 'HTC' => thay TOAN BO khach hang cua MOI dai ly nhom HTC. NANG HON #B84: o #B84 pham vi SAI nhung CO DINH; o day pham vi DO CLIENT DIEU KHIEN. Tien to 'OS_' cho thay day la KENH NGOAI. => XEP UU TIEN SO 1 trong ho so gui nghiep vu/bao mat, tren ca #B84.",
                rbacPortNote = "Port GIU DUNG hanh vi nguon de doi chieu so lieu; mo co enforceBuScope=1 (kem buPatternOfUser) de ep ve pham vi that khi nghiep vu quyet dinh. KHONG tu bit.",
                genderTextNote = "GenderText la cot SUY RA trong SQL: case when Gender='0' then N'Nam' when '1' then N'Nu' end - KHONG co nhanh else => gia tri khac '0'/'1' (ke ca NULL) => GenderText = NULL.",
                districtJoinNote = "left join Mst_District noi bang CAP (DistrictCode, ProvinceCode), khong chi ma huyen - ma huyen cua 2010.HTC KHONG duy nhat toan quoc.",
                pagingNote = "MyRowIdx_Start = nResultRecordStart + 1 - nguon ghi ro 'C# based from 0 but SqlIdx based from 1'; MyCount dem TRUOC khi cat trang."
            });
        }).RequireAuthorization();


        // ===== #B102 BĂO CĂO SSI CHO Äá»I TĂC Báº¢O HIá»‚M â€” `RptSSI_ICIC_New2011119` =====
        // Trace LIVE: WS â†’ **`_biz.RptSSI_ICIC_New2011119`** (`BizHTC.DealerSales.cs:6504`).
        //   â ï¸ Háº­u tá»‘ **`_New2011119`** â€” **9 chá»¯ sá»‘**, thiáº¿u/thá»«a so vá»›i khuĂ´n `_NewYYYYMMDD` (8).
        //     Giá»¯ nguyĂªn khi tra cá»©u (cĂ¹ng loáº¡i quirk vá»›i `_New2021601` á»Ÿ #B71).
        //   3B Ä‘o tháº­t, **khá»›p cáº£ 2 mĂ¡y**: start=6504 md5 `2c7ed5b6f621da6bd77342f43a9fd213`.
        // đŸ”´đŸ”´ **RBAC â€” biáº¿n thá»ƒ 4 (Háº°NG Cá»¨NG), KĂNH Äá»I TĂC Báº¢O HIá»‚M `ICIC`** (`:6573`):
        //    `alParamsCoupleSql.AddRange(new object[] { "@strBUPatternOfUser", **"HTC%"** });`
        //    rá»“i `inner join Mst_Dealer md â€¦ and (md.BUCode like @strBUPatternOfUser)` **kĂ¨m Ä‘Ăºng** chĂº thĂ­ch
        //    *"Must inner join to filter AbilityOfUser"*. â‡’ quyá»n tháº­t cá»§a ngÆ°á»i gá»i **khĂ´ng há» Ä‘Æ°á»£c dĂ¹ng**;
        //    Ä‘á»‘i tĂ¡c báº£o hiá»ƒm nháº­n **toĂ n bá»™ nhĂ³m HTC**. CĂ¹ng khuĂ´n #B84, **ca thá»© 17**.
        // đŸ”´ **BA Ä‘iá»u kiá»‡n lá»c VIáº¾T Cá»¨NG trong `where`** (nghiá»‡p vá»¥, khĂ´ng pháº£i tham sá»‘):
        //    Â· `dd.DealerCodeBuyer is null` â€” chĂº thĂ­ch nguá»“n: *"KhĂ´ng tĂ­nh giao dá»‹ch bĂ¡n ngang 20170703"*;
        //    Â· `dd.FlagInitDeal = '0'`;
        //    Â· â ï¸ `-- and dd.CtmCareFlag = '1'` **ÄĂƒ Bá» COMMENT**, kĂ¨m giáº£i thĂ­ch dĂ i: *"BĂ¡o cĂ¡o SSI: hiá»‡n
        //      nay dá»¯ liá»‡u chá»‰ hiá»ƒn thá»‹ cĂ¡c kiá»ƒm chá»©ng tráº¡ng thĂ¡i A â†’ yĂªu cáº§u: dá»¯ liá»‡u hiá»ƒn thá»‹ **cáº£** cĂ¡c
        //      kiá»ƒm chá»©ng tráº¡ng thĂ¡i P"* â‡’ **cá»‘ Ă½ ná»›i**, port thĂªm láº¡i Ä‘iá»u kiá»‡n nĂ y lĂ  **cháº·t hÆ¡n nguá»“n**.
        // đŸ”´ **BA VAI KHĂCH HĂ€NG tĂ¡ch riĂªng**, má»—i vai má»™t `left join DLS_DealerCustomer` + má»™t
        //    `left join Mst_Province`: **Buyer** (sá»Ÿ há»¯u) Â· **Holder** (giao dá»‹ch) Â· **Driver** (quáº£n lĂ½ xe).
        //    BĂ­ danh cĂ³ tiá»n tá»‘ `dlsdc_Buyer_` / `_Holder_` / `_Driver_` Ä‘á»ƒ khĂ´ng Ä‘Ă¨ nhau (khuĂ´n #B93/#B97).
        // đŸ”´ **`dlsd_Previous`** â€” `left join DLS_Deal on ddd.DealNoPrevious = dlsd_Previous.DealNo`:
        //    tráº£ **Ä‘áº¡i lĂ½ NGUá»’N** (`DLSDPDealerCode`) bĂªn cáº¡nh **Ä‘áº¡i lĂ½ kiá»ƒm chá»©ng** (`dd.DealerCode`).
        //    Hai cá»™t Ä‘áº¡i lĂ½ khĂ¡c nhau trong cĂ¹ng má»™t dĂ²ng â€” Ä‘á»«ng gá»™p.
        // đŸ”´ `ColorName = ColorExtNameVN + '/' + ColorIntNameVN` â€” ná»‘i chuá»—i SQL: **má»™t váº¿ NULL â‡’ NULL**
        //    (cĂ¹ng báº«y #B94).
        // đŸ”´ PhĂ¢n trang báº±ng **`Row_Number() over (order by ddd.DealNo desc)`** (khĂ¡c `identity(bigint,0,1)`
        //    cá»§a cĂ¡c hĂ m khĂ¡c); `MyRowIdx_Start = start + 1`; `MyCount` Ä‘áº¿m **trÆ°á»›c** khi cáº¯t trang.
        app.MapGet("/api/icic/rpt-ssi", async (
            AppDbContext db, ITenantContext t,
            string? dealerCode, DateTime? deliveryFrom, DateTime? deliveryTo,
            DateTime? ctmCareUpdFrom, DateTime? ctmCareUpdTo,
            int? recordStart, int? recordCount, string? enforceBuScope, string? buPatternOfUser) =>
        {
            var start = Math.Max(0, recordStart ?? 0);
            var count = Math.Clamp(recordCount ?? 200, 1, 1000);

            // đŸ”´ Nguá»“n ÄĂ“NG Cá»¨NG "HTC%"; giá»¯ lĂ m máº·c Ä‘á»‹nh, cho Ă©p pháº¡m vi tháº­t báº±ng cá».
            const string Hardcoded = "HTC%";
            var realPattern = (buPatternOfUser ?? "").Trim();
            var applied = (enforceBuScope == "1" && realPattern.Length > 0) ? realPattern : Hardcoded;
            var prefix = applied.TrimEnd('%').ToUpperInvariant();

            var dealers = await db.Dealers.Where(d => d.OrgId == t.OrgId)
                .Select(d => new { d.DealerCode, d.BUCode }).ToListAsync();
            var inScope = dealers.Where(d => (d.BUCode ?? "").ToUpperInvariant().StartsWith(prefix))
                .Select(d => d.DealerCode).ToHashSet();

            // `#tbl_DLS_DealDetail_Filter` â€” BA Ä‘iá»u kiá»‡n viáº¿t cá»©ng (má»™t cĂ¡i Ä‘Ă£ bá»‹ comment á»Ÿ nguá»“n).
            var deals = await db.DealerDeals.Where(d => d.OrgId == t.OrgId
                    && (d.DealerCodeBuyer == null || d.DealerCodeBuyer == "")   // "KhĂ´ng tĂ­nh giao dá»‹ch bĂ¡n ngang"
                    && d.FlagInitDeal == "0")
                .AsNoTracking().ToListAsync();
            deals = deals.Where(d => d.DealerCode != null && inScope.Contains(d.DealerCode)).ToList();
            if (!string.IsNullOrWhiteSpace(dealerCode))
                deals = deals.Where(d => d.DealerCode == dealerCode.Trim().ToUpperInvariant()).ToList();
            if (ctmCareUpdFrom is not null) deals = deals.Where(d => d.CtmCareUpdDate >= ctmCareUpdFrom).ToList();
            if (ctmCareUpdTo is not null) deals = deals.Where(d => d.CtmCareUpdDate <= ctmCareUpdTo).ToList();
            var dealById = deals.ToDictionary(d => d.Id);

            var lines = await db.DealerDealDetails.Where(l => l.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            lines = lines.Where(l => dealById.ContainsKey(l.DealId)).ToList();
            if (deliveryFrom is not null) lines = lines.Where(l => l.DeliveryDate >= deliveryFrom).ToList();
            if (deliveryTo is not null) lines = lines.Where(l => l.DeliveryDate <= deliveryTo).ToList();

            var myCount = lines.Count;                        // `MyCount` Ä‘áº¿m TRÆ¯á»C khi cáº¯t trang
            // `Row_Number() over (order by ddd.DealNo desc)`
            var page = lines
                .OrderByDescending(l => dealById[l.DealId].DealNo, StringComparer.Ordinal)
                .Skip(start).Take(count).ToList();

            var vins = page.Select(l => l.CarId).Where(x => x != null).Distinct().ToList()!;
            var cars = (await db.CarVinMasters.Where(c => c.OrgId == t.OrgId && vins.Contains(c.VIN)).AsNoTracking().ToListAsync())
                .GroupBy(c => c.VIN).ToDictionary(g => g.Key, g => g.First());
            var specs = (await db.CarSpecs.Where(s => s.OrgId == t.OrgId)
                .Select(s => new { s.SpecCode, s.SpecDesc, s.GradeCode }).ToListAsync())
                .GroupBy(s => s.SpecCode).ToDictionary(g => g.Key, g => g.First());
            var colors = (await db.MstCarColors.Where(c => c.OrgId == t.OrgId)
                .Select(c => new { c.ModelCode, c.ColorCode, c.ColorExtNameVN, c.ColorIntNameVN }).ToListAsync())
                .GroupBy(c => (c.ModelCode ?? "", c.ColorCode ?? "")).ToDictionary(g => g.Key, g => g.First());
            var custs = (await db.DealerCustomers.Where(c => c.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(c => (c.DealerCode, c.CustomerCode)).ToDictionary(g => g.Key, g => g.First());
            var provinces = (await db.MstProvinces.Where(m => m.OrgId == t.OrgId) /* #325 nguá»“n duy nháº¥t tá»‰nh */
                .Select(m => new { Code = m.ProvinceCode, Name = m.ProvinceName ?? "" }).ToListAsync())
                .GroupBy(p => p.Code).ToDictionary(g => g.Key!, g => g.First().Name);
            var dealsByNo = (await db.DealerDeals.Where(d => d.OrgId == t.OrgId)
                .Select(d => new { d.DealNo, d.DealerCode, d.DealerCodeBuyer }).ToListAsync())
                .GroupBy(d => d.DealNo).ToDictionary(g => g.Key, g => g.First());

            var items = page.Select(l =>
            {
                var dd = dealById[l.DealId];
                cars.TryGetValue(l.CarId ?? "", out var cv);
                specs.TryGetValue(cv?.SpecCode ?? "", out var mcs);
                colors.TryGetValue((cv?.ModelCode ?? "", cv?.ColorCode ?? ""), out var mcc);
                // đŸ”´ ná»‘i chuá»—i SQL: má»™t váº¿ NULL â‡’ Cáº¢ CHUá»–I NULL.
                string? colorName = (mcc?.ColorExtNameVN is null || mcc?.ColorIntNameVN is null)
                    ? null : mcc.ColorExtNameVN + "/" + mcc.ColorIntNameVN;
                // BA vai khĂ¡ch hĂ ng, má»—i vai má»™t left join.
                custs.TryGetValue((dd.DealerCode ?? "", dd.CustomerCodeBuyer ?? ""), out var buyer);
                custs.TryGetValue((dd.DealerCode ?? "", dd.CustomerCodeHolder ?? ""), out var holder);
                custs.TryGetValue((dd.DealerCode ?? "", dd.CustomerCodeDriver ?? ""), out var driver);
                // `dlsd_Previous` â€” Ä‘áº¡i lĂ½ NGUá»’N, khĂ¡c Ä‘áº¡i lĂ½ KIá»‚M CHá»¨NG.
                dealsByNo.TryGetValue(l.DealNoPrevious ?? "", out var prev);
                return new
                {
                    dddDealNo = dd.DealNo, dddCarId = l.CarId, dddDeliveryDate = l.DeliveryDate,
                    DLSDPDealerCode = prev?.DealerCode, DLSDPDealerCodeBuyer = prev?.DealerCodeBuyer,
                    ddDealerCode = dd.DealerCode, ddDlrContractNo = dd.DlrContractNo, ddSalesType = dd.SalesType,
                    ddCtmCareFlag = dd.CtmCareFlag, ddCtmCareUpdDate = dd.CtmCareUpdDate,
                    ddCtmCareUpdBy = dd.CtmCareUpdBy, ddCtmCareRemark = dd.CtmCareRemark,
                    cvModelCode = cv?.ModelCode, mcsSpecDescription = mcs?.SpecDesc, mcsGradeCode = mcs?.GradeCode,
                    mccColorCode = mcc?.ColorCode, ColorName = colorName, cvVIN = cv?.VIN,
                    dlsdc_Buyer_FullName = buyer?.FullName, dlsdc_Buyer_PhoneNo = buyer?.PhoneNo,
                    dlsdc_Buyer_Address = buyer?.Address, dlsdc_Buyer_ProvinceCode = buyer?.ProvinceCode,
                    dlsdc_Buyer_Email = buyer?.Email,
                    dlsdc_Holder_FullName = holder?.FullName, dlsdc_Holder_PhoneNo = holder?.PhoneNo,
                    dlsdc_Holder_Address = holder?.Address, dlsdc_Holder_ProvinceCode = holder?.ProvinceCode,
                    dlsdc_Holder_Email = holder?.Email,
                    dlsdc_Driver_FullName = driver?.FullName, dlsdc_Driver_PhoneNo = driver?.PhoneNo,
                    dlsdc_Driver_Address = driver?.Address, dlsdc_Driver_ProvinceCode = driver?.ProvinceCode,
                    dlsdc_Driver_Email = driver?.Email,
                    mp_Buyer_ProvinceName = provinces.TryGetValue(buyer?.ProvinceCode ?? "", out var pb) ? pb : null,
                    mp_Holder_ProvinceName = provinces.TryGetValue(holder?.ProvinceCode ?? "", out var ph) ? ph : null,
                    mp_Driver_ProvinceName = provinces.TryGetValue(driver?.ProvinceCode ?? "", out var pd) ? pd : null
                };
            }).ToList();

            return Results.Ok(new
            {
                myCount, recordStart = start, recordCount = count, count = items.Count, items,
                buPatternApplied = applied, buPatternHardcoded = Hardcoded,
                rbacHole = "RBAC bien the 4 (HANG CUNG), KENH DOI TAC BAO HIEM ICIC (:6573): alParamsCoupleSql bind '@strBUPatternOfUser' = 'HTC%' roi dung trong inner join Mst_Dealer ... and (md.BUCode like @strBUPatternOfUser), KEM DUNG chu thich 'Must inner join to filter AbilityOfUser'. Quyen that cua nguoi goi KHONG HE duoc dung => doi tac bao hiem nhan TOAN BO nhom HTC. Cung khuon #B84, ca thu 17.",
                hardFiltersNote = "BA dieu kien loc VIET CUNG trong where (nghiep vu, khong phai tham so): dd.DealerCodeBuyer is null ('Khong tinh giao dich ban ngang 20170703') va dd.FlagInitDeal = '0'. Dieu kien thu ba '-- and dd.CtmCareFlag = 1' DA BI COMMENT kem giai thich: 'Bao cao SSI: hien nay du lieu chi hien thi cac kiem chung trang thai A -> yeu cau: du lieu hien thi CA cac kiem chung trang thai P'. => CO Y NOI; port them lai dieu kien nay la CHAT HON NGUON.",
                threeRolesNote = "BA VAI KHACH HANG tach rieng, moi vai mot left join DLS_DealerCustomer + mot left join Mst_Province: Buyer (so huu) | Holder (giao dich) | Driver (quan ly xe). Bi danh co tien to dlsdc_Buyer_/_Holder_/_Driver_ de khong de nhau (khuon #B93/#B97).",
                previousDealNote = "dlsd_Previous: left join DLS_Deal on ddd.DealNoPrevious = dlsd_Previous.DealNo => tra DAI LY NGUON (DLSDPDealerCode) ben canh DAI LY KIEM CHUNG (dd.DealerCode). HAI cot dai ly khac nhau trong cung mot dong - dung gop.",
                nullConcatNote = "ColorName = ColorExtNameVN + '/' + ColorIntNameVN - noi chuoi SQL: MOT VE NULL => CA CHUOI NULL (cung bay #B94).",
                pagingNote = "Phan trang bang Row_Number() over (order by ddd.DealNo desc) - KHAC identity(bigint,0,1) cua cac ham khac; MyRowIdx_Start = start + 1; MyCount dem TRUOC khi cat trang.",
                suffixQuirk = "Hau to _New2011119 co 9 chu so (khuon chuan la 8: _NewYYYYMMDD). Giu nguyen khi tra cuu - cung loai quirk voi _New2021601 o #B71."
            });
        }).RequireAuthorization();


        // ===== #B103 TĂŒM KHĂCH HĂ€NG Äáº I LĂ â€” KĂNH Báº¢O HIá»‚M `ICIC` =====
        //        `DealerSalesDealerCustomerGet_ICIC_New20181115`
        // Trace LIVE: WS â†’ `_biz.â€¦_ICIC_New20181115` (`BizHTC.DealerSales.cs:1003`).
        //   3B Ä‘o tháº­t, **khá»›p cáº£ 2 mĂ¡y**: start=1003 md5 `9be5a322a6b719efaf8ffe8d81b1d41c`.
        // đŸ”´đŸ”´ **RBAC â€” BIáº¾N THá»‚ 5 (client Ä‘iá»u khiá»ƒn pháº¡m vi), GIá»NG Há»†T #B101** (`:1068-1080`):
        //    `dealerCode` khĂ¡c rá»—ng/khĂ¡c `"HTC"` â‡’ pattern = `"HTC." + <giĂ¡ trá»‹ client> + "%"`;
        //    rá»—ng hoáº·c `"HTC"` â‡’ **`"HTC%"`**; dĂ²ng `drAbilityOfUser["BUPattern"]` **bá»‹ comment táº¡i chá»— bind**.
        //    â‡’ **ca thá»© 18**, vĂ  lĂ  **ca thá»© HAI** cĂ¹ng biáº¿n thá»ƒ 5 â€” chá»©ng tá» Ä‘Ă¢y lĂ  **khuĂ´n láº·p láº¡i**
        //      trĂªn cĂ¡c kĂªnh Ä‘á»‘i tĂ¡c, khĂ´ng pháº£i sÆ¡ suáº¥t Ä‘Æ¡n láº». đŸ“Œ CĂ¹ng má»©c Æ°u tiĂªn vá»›i #B101.
        // đŸ”´ **`AND (1=2 â€¦)` â€” Háº T GIá»NG cho chuá»—i `OR`, vĂ  lĂ  guard "Cáº¤M TĂŒM Rá»–NG"**:
        //    nguá»“n bá»c toĂ n bá»™ má»‡nh Ä‘á» tĂ¬m kiáº¿m trong `AND (1=2  <cĂ¡c clause ná»‘i báº±ng OR> )`.
        //      Â· `1=2` lĂ  **háº¡t giá»‘ng sai** Ä‘á»ƒ cĂ¡c clause sau Ä‘á»u má»Ÿ Ä‘áº§u báº±ng `or` mĂ  váº«n há»£p lá»‡ cĂº phĂ¡p;
        //      Â· â‡’ **khĂ´ng nháº­p gĂ¬ thĂ¬ `AND (1=2)` â‡’ TRáº¢ Vá»€ Rá»–NG**, **khĂ´ng** pháº£i tráº£ táº¥t cáº£.
        //    Port bá» háº¡t giá»‘ng nĂ y â‡’ tĂ¬m rá»—ng tráº£ **toĂ n bá»™ khĂ¡ch hĂ ng** â€” vá»«a sai nghiá»‡p vá»¥ vá»«a **khuáº¿ch Ä‘áº¡i**
        //    lá»— há»•ng RBAC á»Ÿ trĂªn.
        // đŸ”´ **Má»˜T Ă´ tĂ¬m kiáº¿m Ă¡p vĂ o CHĂN cá»™t báº±ng `OR`**: `strDLSDSearchConditonList` Ä‘Æ°á»£c `BuildClause("or",â€¦)`
        //    trĂªn `CustomerCode`, `FullName`, `FullNameEN`, `Address`, `PhoneNo`, `TaxCode`, `ProvinceCode`,
        //    `CreatedDate`, `CreatedBy`. â ï¸ Ká»ƒ cáº£ `CreatedDate` â€” nĂªn gĂµ chá»¯ vĂ o Ă´ tĂ¬m váº«n so vá»›i cá»™t ngĂ y.
        // đŸ”´ PhĂ¢n trang **`Row_Number() over (order by dlsdc.FullName asc)`** â€” sáº¯p theo **TĂN**, khĂ¡c #B101
        //    (sáº¯p theo mĂ£) vĂ  khĂ¡c #B102 (`DealNo desc`). `MyCount` Ä‘áº¿m **trÆ°á»›c** khi cáº¯t trang.
        app.MapGet("/api/icic/dealercustomers", async (
            AppDbContext db, ITenantContext t,
            string? dealerCode, string? search, int? recordStart, int? recordCount,
            string? enforceBuScope, string? buPatternOfUser) =>
        {
            var start = Math.Max(0, recordStart ?? 0);
            var count = Math.Clamp(recordCount ?? 200, 1, 1000);

            // đŸ”´ Biáº¿n thá»ƒ 5 â€” pattern dá»±ng Tá»ª THAM Sá» CLIENT (y há»‡t #B101).
            var dlrParam = (dealerCode ?? "").Trim();
            var buPatternFromClient = (dlrParam.Length == 0 || dlrParam.Equals("HTC", StringComparison.OrdinalIgnoreCase))
                ? "HTC%" : "HTC." + dlrParam + "%";
            var realPattern = (buPatternOfUser ?? "").Trim();
            var applied = (enforceBuScope == "1" && realPattern.Length > 0) ? realPattern : buPatternFromClient;
            var prefix = applied.TrimEnd('%').ToUpperInvariant();

            var dealers = await db.Dealers.Where(d => d.OrgId == t.OrgId)
                .Select(d => new { d.DealerCode, d.BUCode }).ToListAsync();
            var inScope = dealers.Where(d => (d.BUCode ?? "").ToUpperInvariant().StartsWith(prefix))
                .Select(d => d.DealerCode).ToHashSet();

            // đŸ”´ `AND (1=2 â€¦)` â€” khĂ´ng nháº­p gĂ¬ â‡’ TRáº¢ Rá»–NG, KHĂ”NG pháº£i tráº£ táº¥t cáº£.
            var term = (search ?? "").Trim();
            if (term.Length == 0)
                return Results.Ok(new
                {
                    myCount = 0, recordStart = start, recordCount = count, count = 0,
                    items = Array.Empty<object>(),
                    emptySearchReturnsEmpty = true,
                    seedNote = "Nguon boc menh de tim kiem trong 'AND (1=2 <cac clause noi bang OR>)'. '1=2' la HAT GIONG SAI de cac clause sau deu mo dau bang 'or' ma van hop le cu phap => KHONG NHAP GI thi AND (1=2) => TRA VE RONG, khong phai tra tat ca. Port bo hat giong nay se lam tim rong tra TOAN BO khach hang - vua sai nghiep vu vua KHUECH DAI lo hong RBAC.",
                    buPatternApplied = applied, buPatternFromClient
                });

            var all = await db.DealerCustomers.Where(c => c.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            all = all.Where(c => inScope.Contains(c.DealerCode)).ToList();

            // đŸ”´ Má»˜T Ă´ tĂ¬m Ă¡p vĂ o CHĂN cá»™t báº±ng OR (ká»ƒ cáº£ CreatedDate/CreatedBy).
            bool Hit(string? s) => s is not null && s.Contains(term, StringComparison.OrdinalIgnoreCase);
            all = all.Where(c =>
                Hit(c.CustomerCode) || Hit(c.FullName) || Hit(c.FullNameEN) || Hit(c.Address)
                || Hit(c.PhoneNo) || Hit(c.TaxCode) || Hit(c.ProvinceCode)
                || Hit(c.CreatedAt.ToString("yyyy-MM-dd")) || Hit(c.CreatedBy)).ToList();

            var myCount = all.Count;                       // `MyCount` Ä‘áº¿m TRÆ¯á»C khi cáº¯t trang
            // `Row_Number() over (order by dlsdc.FullName asc)` â€” sáº¯p theo TĂN.
            var page = all.OrderBy(c => c.FullName, StringComparer.Ordinal).Skip(start).Take(count).ToList();

            var provinces = (await db.MstProvinces.Where(m => m.OrgId == t.OrgId) /* #325 nguá»“n duy nháº¥t tá»‰nh */
                .Select(m => new { Code = m.ProvinceCode, Name = m.ProvinceName ?? "", ParentCode = m.AreaCode }).ToListAsync())
                .GroupBy(p => p.Code).ToDictionary(g => g.Key!, g => g.First());

            var items = page.Select(c =>
            {
                provinces.TryGetValue(c.ProvinceCode ?? "", out var mpv);
                return new
                {
                    dlsdcCustomerCode = c.CustomerCode, dlsdcDealerCode = c.DealerCode,
                    dlsdcFullName = c.FullName, dlsdcFullNameEN = c.FullNameEN,
                    dlsdcAddress = c.Address, dlsdcPhoneNo = c.PhoneNo, dlsdcEmail = c.Email,
                    dlsdcTaxCode = c.TaxCode, dlsdcProvinceCode = c.ProvinceCode,
                    dlsdcCreatedDate = c.CreatedAt, dlsdcCreatedBy = c.CreatedBy,
                    MPVProvinceCode = mpv?.Code, MPVAreaCode = mpv?.ParentCode, MPVProvinceName = mpv?.Name
                };
            }).ToList();

            return Results.Ok(new
            {
                myCount, recordStart = start, recordCount = count, count = items.Count, items,
                buPatternApplied = applied, buPatternFromClient,
                buPatternIsClientControlled = enforceBuScope != "1",
                emptySearchReturnsEmpty = false,
                rbacHole = "RBAC BIEN THE 5 (client dieu khien pham vi), GIONG HET #B101 (:1068-1080): dealerCode khac rong/khac 'HTC' => pattern = 'HTC.' + <gia tri client> + '%'; rong hoac 'HTC' => 'HTC%'; dong drAbilityOfUser['BUPattern'] BI COMMENT TAI CHO BIND. CA THU 18, va la CA THU HAI cung bien the 5 => day la KHUON LAP LAI tren cac kenh doi tac, khong phai so suat don le. Cung muc uu tien voi #B101.",
                seedNote = "'AND (1=2 <clause noi bang OR>)' - 1=2 la HAT GIONG SAI de chuoi OR hop le cu phap, DONG THOI la guard CAM TIM RONG: khong nhap gi => tra RONG. Port bo hat giong nay se lam tim rong tra TOAN BO khach hang.",
                searchColumnsNote = "MOT o tim kiem ap vao CHIN cot bang OR: CustomerCode, FullName, FullNameEN, Address, PhoneNo, TaxCode, ProvinceCode, CreatedDate, CreatedBy. Ke ca CreatedDate - go chu vao o tim van so voi cot ngay.",
                pagingNote = "Row_Number() over (order by dlsdc.FullName asc) - sap theo TEN, khac #B101 (theo ma) va #B102 (DealNo desc). MyCount dem TRUOC khi cat trang."
            });
        }).RequireAuthorization();


        // ===== #B105 TRA LÆ¯á»¢T LĂI THá»¬ â€” KĂNH Báº¢O HIá»‚M `ICIC` â€” `DLR_DriveTest_ICIC` =====
        // Trace LIVE: WS â†’ **`_biz.DLR_DriveTest_ICIC`** (`Biz.HTC.WH.cs:182012`), SQL dĂ¹ng chung
        //   `CommonSQLQuery.mySql_DLR_DriveTest_ICIC()` (`:3747`). **KhĂ´ng cĂ³ háº­u tá»‘ `_NewYYYYMMDD`**.
        //   3B Ä‘o tháº­t, **khá»›p cáº£ 2 mĂ¡y** (start lá»‡ch 182012/182017): md5 `399f2e20e5a0799ddad6ad8b75f8c819`.
        // đŸ”´ **Sá»¬A Láº I Káº¾T LUáº¬N Cá»¦A Báº¢NG QUĂ‰T #B104**: hĂ m nĂ y KHĂ”NG pháº£i biáº¿n thá»ƒ 4 (háº±ng cá»©ng) nhÆ° tĂ´i
        //    ghi lĂºc quĂ©t, mĂ  lĂ  **BIáº¾N THá»‚ 2 â€” khai mĂ  KHĂ”NG dĂ¹ng**:
        //      `alParamsCoupleSql.AddRange(new object[] { "@strBUPatternOfUser", "HTC%" });`  â† bind
        //      nhÆ°ng **`mySql_DLR_DriveTest_ICIC()` KHĂ”NG há» chá»©a `@strBUPatternOfUser`** â€” `inner join
        //      Mst_Dealer md` chá»‰ ná»‘i `on md.DealerCode = t.DealerCode`, **khĂ´ng cĂ³** `md.BUCode like â€¦`.
        //    â‡’ ÄĂºng theo luáº­t Ä‘áº¿m cá»§a chĂ­nh mĂ¬nh (`C0-â€¦nonagesimusquartus`): `count = 1` = **chá»‰ dĂ²ng bind**
        //      â‡’ biáº¿n thá»ƒ 2. LĂºc quĂ©t tĂ´i suy tá»« **giĂ¡ trá»‹ bind** thay vĂ¬ kiá»ƒm **SQL cĂ³ dĂ¹ng khĂ´ng** â€”
        //      ghi láº¡i Ä‘á»ƒ lÆ°á»£t sau khĂ´ng láº·p láº¡i (xem luáº­t `C0-â€¦nonagesimusseptimus`).
        //    Há»‡ quáº£ thá»±c táº¿: **KHĂ”NG cĂ³ báº¥t ká»³ lá»c pháº¡m vi nĂ o**, ká»ƒ cáº£ lá»c sai â€” kĂªnh ICIC tháº¥y **má»i Ä‘áº¡i lĂ½**.
        // đŸ”´ **THá»¨ THáº¬T Sá»° GIá»I Háº N Lá»˜ Dá»® LIá»†U LĂ€ GUARD "Cáº¤M TĂŒM Rá»–NG"**, khĂ´ng pháº£i RBAC:
        //    `if (IsNullOrEmpty(strPhoneNoConditionList)) throw DLR_DriveTest_ICIC_**Conditon**ListIsEmpty`
        //    (â ï¸ tĂªn háº±ng lá»—i chĂ­nh táº£ **"Conditon"** â€” giá»¯ nguyĂªn Ä‘á»ƒ Ä‘á»‘i chiáº¿u log), kĂ¨m
        //    `"ErrDesc", "Äiá»u kiá»‡n tĂ¬m kiáº¿m trá»‘ng!"`.
        //    â‡’ Äá»‘i tĂ¡c **báº¯t buá»™c** pháº£i biáº¿t **sá»‘ Ä‘iá»‡n thoáº¡i** má»›i tra Ä‘Æ°á»£c â€” Ä‘Ă¢y má»›i lĂ  ranh giá»›i tháº­t.
        //      CĂ¹ng Ă½ Ä‘á»“ vá»›i háº¡t giá»‘ng `AND (1=2 â€¦)` á»Ÿ #B103, nhÆ°ng lĂ m báº±ng **guard á»Ÿ táº§ng C#**.
        // đŸ”´ **`inner join DLS_DealerCustomer` á»Ÿ Cáº¢ HAI bÆ°á»›c** (lá»c vĂ  láº¥y dá»¯ liá»‡u) â‡’ lÆ°á»£t lĂ¡i thá»­ **khĂ´ng
        //    gáº¯n khĂ¡ch hĂ ng** bá»‹ **loáº¡i háº³n**. CĂ²n `left join Mst_CarDriverTest` ná»‘i báº±ng **Cáº¶P
        //    `(DrvTestPlateNo, DealerCode)`** â€” biá»ƒn sá»‘ xe lĂ¡i thá»­ **khĂ´ng duy nháº¥t toĂ n há»‡ thá»‘ng**.
        // đŸ”´ Tráº£ **cá»™t trĂ¹ng tĂªn tá»« hai báº£ng**: `mcm.ModelCode` (model cá»§a lÆ°á»£t lĂ¡i thá»­) **vĂ **
        //    `mcdt.ModelCode` (model cá»§a **xe** lĂ¡i thá»­) â€” nguá»“n **khĂ´ng** Ä‘á»•i bĂ­ danh â‡’ trong `DataTable`
        //    cá»™t sau **Ä‘Ă¨** cá»™t trÆ°á»›c. Port tĂ¡ch rĂµ `ddtModelCode` / `mcdtModelCode`, ghi á»Ÿ `dupColumnNote`.
        app.MapGet("/api/icic/drivetests", async (
            AppDbContext db, ITenantContext t, string? dealerCode, string? phoneNo) =>
        {
            // đŸ”´ GUARD "Cáº¤M TĂŒM Rá»–NG" â€” ranh giá»›i tháº­t cá»§a kĂªnh nĂ y.
            var phone = (phoneNo ?? "").Trim();
            if (phone.Length == 0)
                return Results.BadRequest(new
                {
                    error = "DLR_DriveTest_ICIC_ConditonListIsEmpty",   // giá»¯ nguyĂªn lá»—i chĂ­nh táº£ cá»§a nguá»“n
                    ErrDesc = "Äiá»u kiá»‡n tĂ¬m kiáº¿m trá»‘ng!",
                    guardNote = "Doi tac BAT BUOC phai biet SO DIEN THOAI moi tra duoc - day moi la ranh gioi that, KHONG phai RBAC. Cung y do voi hat giong 'AND (1=2 ...)' o #B103 nhung lam bang guard o tang C#."
                });

            var custs = await db.DealerCustomers.Where(c => c.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var custByCode = custs.GroupBy(c => c.CustomerCode).ToDictionary(g => g.Key, g => g.First());
            // `inner join DLS_DealerCustomer` + lá»c theo sá»‘ Ä‘iá»‡n thoáº¡i.
            var matchCust = custs.Where(c => (c.PhoneNo ?? "").Contains(phone, StringComparison.OrdinalIgnoreCase))
                .Select(c => c.CustomerCode).ToHashSet();

            var q = db.DriveTests.Where(d => d.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(dealerCode))
                q = q.Where(d => d.DealerCode == dealerCode.Trim().ToUpperInvariant());
            var all = await q.AsNoTracking().ToListAsync();
            var beforeCust = all.Count;
            // `inner join` á»Ÿ Cáº¢ HAI bÆ°á»›c â‡’ lÆ°á»£t khĂ´ng gáº¯n khĂ¡ch hĂ ng bá»‹ LOáº I Háº²N.
            all = all.Where(d => d.CustomerCode != null && matchCust.Contains(d.CustomerCode)).ToList();
            var droppedNoCustomer = beforeCust - all.Count;

            var dealers = (await db.Dealers.Where(x => x.OrgId == t.OrgId)
                .Select(x => new { x.DealerCode, x.DealerName }).ToListAsync())
                .GroupBy(x => x.DealerCode).ToDictionary(g => g.Key, g => g.First().DealerName);
            var models = (await db.CarModelStds.Where(m => m.OrgId == t.OrgId)
                .Select(m => new { m.ModelCode, m.ModelName }).ToListAsync())
                .GroupBy(m => m.ModelCode).ToDictionary(g => g.Key, g => g.First().ModelName);
            // `left join Mst_CarDriverTest` theo Cáº¶P (DrvTestPlateNo, DealerCode).
            var drvCars = (await db.CarDriverTests.Where(x => x.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(x => (x.DrvTestPlateNo, x.DealerCode)).ToDictionary(g => g.Key, g => g.First());

            // `inner join Mst_Dealer` + `inner join Mst_CarModel` â‡’ thiáº¿u danh má»¥c lĂ  LOáº I dĂ²ng.
            var beforeCat = all.Count;
            all = all.Where(d => d.DealerCode != null && dealers.ContainsKey(d.DealerCode)
                                 && models.ContainsKey(d.TestModelCode)).ToList();
            var droppedNoCatalog = beforeCat - all.Count;

            var items = all.OrderBy(d => d.DealerCode).ThenBy(d => d.DriveTestCode, StringComparer.Ordinal)
                .Select(d =>
                {
                    custByCode.TryGetValue(d.CustomerCode ?? "", out var ddc);
                    drvCars.TryGetValue((d.DrvTestPlateNo ?? "", d.DealerCode ?? ""), out var mcdt);
                    return new
                    {
                        ddtDriveTestCode = d.DriveTestCode, ddtDealerCode = d.DealerCode,
                        mdDealerName = dealers.TryGetValue(d.DealerCode ?? "", out var dn) ? dn : null,
                        // đŸ”´ Nguá»“n tráº£ HAI cá»™t cĂ¹ng tĂªn `ModelCode` â€” tĂ¡ch rĂµ á»Ÿ port.
                        ddtModelCode = d.TestModelCode,
                        mcmModelName = models.TryGetValue(d.TestModelCode, out var mn) ? mn : null,
                        ddtDriveDate = d.DriveDate, ddtDriverTestType = d.DriverTestType,
                        ddcFullName = ddc?.FullName, ddcFullNameEN = ddc?.FullNameEN,
                        ddcAddress = ddc?.Address, ddcPhoneNo = ddc?.PhoneNo, ddcTaxCode = ddc?.TaxCode,
                        ddcEmail = ddc?.Email, ddcIDCardNo = ddc?.IDCardNo, ddcIDCardType = ddc?.IDCardType,
                        ddcProvinceCode = ddc?.ProvinceCode,
                        mcdtDrvTestPlateNo = mcdt?.DrvTestPlateNo, mcdtSpecCode = mcdt?.SpecCode,
                        mcdtModelCode = mcdt?.ModelCode, mcdtColorCode = mcdt?.ColorCode,
                        mcdtDrvTestVIN = mcdt?.DrvTestVIN, mcdtDrvTestEngineNo = mcdt?.DrvTestEngineNo
                    };
                }).ToList();

            return Results.Ok(new
            {
                count = items.Count, items, droppedNoCustomer, droppedNoCatalog,
                rbacCorrection = "SUA LAI KET LUAN CUA BANG QUET #B104: ham nay KHONG phai bien the 4 (hang cung) ma la BIEN THE 2 - khai ma KHONG dung. Nguon bind '@strBUPatternOfUser' = 'HTC%' NHUNG mySql_DLR_DriveTest_ICIC() KHONG he chua @strBUPatternOfUser (inner join Mst_Dealer md chi noi on md.DealerCode = t.DealerCode). Dung theo luat dem cua chinh minh: count = 1 = chi dong bind => bien the 2. Luc quet toi suy tu GIA TRI BIND thay vi kiem SQL CO DUNG KHONG.",
                rbacImpact = "He qua thuc te: KHONG co bat ky loc pham vi nao, ke ca loc sai - kenh ICIC thay MOI dai ly. Nhung xem guardNote: ranh gioi that la bat buoc phai biet SO DIEN THOAI.",
                emptySearchGuard = "if (IsNullOrEmpty(strPhoneNoConditionList)) throw DLR_DriveTest_ICIC_ConditonListIsEmpty (ten hang LOI CHINH TA 'Conditon' - giu nguyen de doi chieu log), kem ErrDesc 'Dieu kien tim kiem trong!'.",
                joinShapeNote = "inner join DLS_DealerCustomer o CA HAI buoc (loc va lay du lieu) => luot lai thu KHONG gan khach hang bi LOAI HAN. inner join Mst_Dealer + inner join Mst_CarModel cung loai dong thieu danh muc. left join Mst_CarDriverTest noi bang CAP (DrvTestPlateNo, DealerCode) - bien so xe lai thu KHONG duy nhat toan he thong.",
                dupColumnNote = "Nguon tra HAI cot cung ten 'ModelCode' - mcm.ModelCode (model cua LUOT lai thu) va mcdt.ModelCode (model cua XE lai thu) - va KHONG doi bi danh => trong DataTable cot sau DE cot truoc. Port tach ro ddtModelCode / mcdtModelCode."
            });
        }).RequireAuthorization();


        // ===== #B106 TRA KHáº¢O SĂT THEO VIN â€” KĂNH Báº¢O HIá»‚M `ICIC` â€” `DLSVINSurveyGet_ICIC_New20181115` =====
        // Trace LIVE: WS â†’ `_biz.DLSVINSurveyGet_ICIC_New20181115` (`BizHTC.DealerSales.cs:5330`).
        //   3B Ä‘o tháº­t, **khá»›p cáº£ 2 mĂ¡y**: start=5330 md5 `c99db90ad301711ea155f09d21c03a0d`.
        // đŸ”´ **RBAC â€” BIáº¾N THá»‚ 1 (`left join` MANG ÄIá»€U KIá»†N), 5 CHá»– TRONG CĂ™NG HĂ€M**; **sá»­a tiáº¿p** báº£ng quĂ©t
        //    #B104 (tĂ´i ghi lĂ  biáº¿n thá»ƒ 4 vĂ¬ tháº¥y bind háº±ng `"HTC%"`, nhÆ°ng bÆ°á»›c 3 cho káº¿t quáº£ khĂ¡c):
        //      `**left** join Mst_Dealer md --//[mylock] -- **Must inner join** to filter AbilityOfUser`
        //      `    on cc.DealerCode = md.DealerCode`
        //      `    and (md.BUCode like @strBUPatternOfUser)`
        //    â‡’ Ä‘iá»u kiá»‡n BU náº±m trong `on` cá»§a **`left join`** â‡’ **chá»‰ Bá» GHĂ‰P**, **KHĂ”NG loáº¡i dĂ²ng**.
        //      ChĂº thĂ­ch ngay trĂªn **nĂ³i rĂµ pháº£i `inner join`** â€” Ä‘Ă¢y lĂ  ca giá»‘ng há»‡t **#B45**.
        //    Cá»™ng thĂªm: giĂ¡ trá»‹ bind lĂ  **háº±ng `"HTC%"`** â‡’ **hai lá»—i chá»“ng nhau** (sai giĂ¡ trá»‹ **vĂ ** sai
        //      loáº¡i join). DĂ¹ cĂ³ Ä‘á»•i thĂ nh `inner join` thĂ¬ váº«n lá»c theo háº±ng, khĂ´ng theo quyá»n tháº­t.
        // đŸ”´ **ÄIá»€U KIá»†N "CHÆ¯A CĂ“ GIAO Dá»CH" VIáº¾T SAI PHáº M VI** (`:5552`):
        //      `and ( (DealNo is not null â€¦ and ddFlagInitDeal = '0' and ddDealerCodeBuyer is null)`
        //      `      or ( (select count(*) from #tbl_Car_VIN dd) = 1 )  -- ChÆ°a cĂ³ giao dá»‹ch  )`
        //    Ă Ä‘á»“: VIN **chÆ°a cĂ³ giao dá»‹ch** thĂ¬ váº«n tráº£ vá». NhÆ°ng váº¿ `or` **Ä‘áº¿m TOĂ€N Báº¢NG Táº M**, khĂ´ng Ä‘áº¿m
        //    theo VIN â‡’ **chá»‰ Ä‘Ăºng khi tra ÄĂNG Má»˜T VIN**; tra nhiá»u VIN thĂ¬ váº¿ nĂ y **khĂ´ng bao giá» Ä‘Ăºng**
        //    vĂ  xe chÆ°a cĂ³ giao dá»‹ch **bá»‹ loáº¡i**. Port giá»¯ nguyĂªn ngá»¯ nghÄ©a, tráº£ `singleVinFallbackApplied`.
        // đŸ”´ Hai Ä‘iá»u kiá»‡n `-- and (dd.FlagInitDeal='0')` / `-- and (dd.DealerCodeBuyer is null)` **bá»‹ comment**
        //    á»Ÿ khá»‘i `#tbl_Car_VIN` nhÆ°ng láº¡i **xuáº¥t hiá»‡n láº¡i** trong `where` cá»§a cĂ¢u select sau â‡’ **khĂ´ng máº¥t**,
        //    chá»‰ **dá»i chá»—**. Äá»c thiáº¿u má»™t trong hai chá»— lĂ  káº¿t luáº­n sai vá» bá»™ lá»c.
        // đŸ”´ Káº¿t quáº£ ghĂ©p báº±ng **`union all`** (khĂ´ng distinct) giá»¯a nhĂ¡nh "cĂ³ giao dá»‹ch" vĂ  nhĂ¡nh khĂ¡c.
        app.MapGet("/api/icic/vinsurveys", async (
            AppDbContext db, ITenantContext t,
            string? carId, string? vin, string? dealNo, string? dealerCode,
            string? enforceBuScope, string? buPatternOfUser) =>
        {
            const string Hardcoded = "HTC%";
            var realPattern = (buPatternOfUser ?? "").Trim();
            var applied = (enforceBuScope == "1" && realPattern.Length > 0) ? realPattern : Hardcoded;
            var prefix = applied.TrimEnd('%').ToUpperInvariant();

            var dealers = await db.Dealers.Where(d => d.OrgId == t.OrgId)
                .Select(d => new { d.DealerCode, d.BUCode, d.DealerName }).ToListAsync();
            var inScope = dealers.Where(d => (d.BUCode ?? "").ToUpperInvariant().StartsWith(prefix))
                .Select(d => d.DealerCode).ToHashSet();

            var cars = await db.CarVinMasters.Where(c => c.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            if (!string.IsNullOrWhiteSpace(vin)) cars = cars.Where(c => c.VIN == vin.Trim().ToUpperInvariant()).ToList();
            if (!string.IsNullOrWhiteSpace(carId)) cars = cars.Where(c => c.VIN == carId.Trim().ToUpperInvariant()).ToList();

            var deals = await db.DealerDeals.Where(d => d.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var dealById = deals.ToDictionary(d => d.Id);
            var lines = await db.DealerDealDetails.Where(l => l.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var lineByCar = lines.GroupBy(l => l.CarId).ToDictionary(g => g.Key, g => g.First());

            // đŸ”´ `left join Mst_Dealer` mang Ä‘iá»u kiá»‡n BU â‡’ CHá»ˆ Bá» GHĂ‰P, KHĂ”NG loáº¡i dĂ²ng.
            //    Äáº¿m Ä‘Æ°á»£c sá»‘ dĂ²ng "Ä‘Ă¡ng láº½ bá»‹ loáº¡i náº¿u Ä‘Ăºng lĂ  inner join".
            var outOfScopeCount = 0;
            var rows = cars.Select(c =>
            {
                lineByCar.TryGetValue(c.VIN, out var ln);
                DealerDeal? dd = null;
                if (ln is not null) dealById.TryGetValue(ln.DealId, out dd);
                var dlrOk = c.DealerCode != null && inScope.Contains(c.DealerCode);
                if (!dlrOk) outOfScopeCount++;
                return new
                {
                    Car = c, Line = ln, Deal = dd,
                    // md.* chá»‰ cĂ³ khi ghĂ©p Ä‘Æ°á»£c â€” Ä‘Ăºng ngá»¯ nghÄ©a left join.
                    DealerName = dlrOk ? dealers.FirstOrDefault(d => d.DealerCode == c.DealerCode)?.DealerName : null
                };
            }).ToList();

            if (!string.IsNullOrWhiteSpace(dealNo))
                rows = rows.Where(x => x.Deal?.DealNo == dealNo.Trim()).ToList();
            if (!string.IsNullOrWhiteSpace(dealerCode))
                rows = rows.Where(x => x.Car.DealerCode == dealerCode.Trim().ToUpperInvariant()).ToList();

            // đŸ”´ Váº¿ `or (count(*) = 1)` â€” chá»‰ Ä‘Ăºng khi báº£ng táº¡m cĂ³ ÄĂNG Má»˜T dĂ²ng.
            var singleVinFallbackApplied = rows.Count == 1;
            var filtered = rows.Where(x =>
                (x.Deal is not null && x.Deal.FlagInitDeal == "0"
                    && string.IsNullOrEmpty(x.Deal.DealerCodeBuyer))
                || singleVinFallbackApplied).ToList();

            var surveys = (await db.DlsVinSurveys.Where(s => s.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(s => s.VIN).ToDictionary(g => g.Key, g => g.First());
            var models = (await db.CarModelStds.Where(m => m.OrgId == t.OrgId)
                .Select(m => new { m.ModelCode, m.ModelName }).ToListAsync())
                .GroupBy(m => m.ModelCode).ToDictionary(g => g.Key, g => g.First().ModelName);

            var items = filtered.Select(x =>
            {
                surveys.TryGetValue(x.Car.VIN, out var sv);
                return new
                {
                    cvVIN = x.Car.VIN, ccCarId = x.Car.VIN,
                    cvModelCode = x.Car.ModelCode,
                    mcmModelName = models.TryGetValue(x.Car.ModelCode ?? "", out var mn) ? mn : null,
                    cvSpecCode = x.Car.SpecCode, cvColorCode = x.Car.ColorCode,
                    ccDealerCode = x.Car.DealerCode, mdDealerName = x.DealerName,
                    ddDealNo = x.Deal?.DealNo, ddFlagInitDeal = x.Deal?.FlagInitDeal,
                    ddDealerCodeBuyer = x.Deal?.DealerCodeBuyer,
                    dddDeliveryDate = x.Line?.DeliveryDate,
                    dvContactDate = sv?.ContactDate, dvSurveyGmail = sv?.SurveyGmail, dvNote = sv?.Note,
                    dvSurvey1 = sv?.Survey1, dvSurvey2 = sv?.Survey2, dvSurvey3 = sv?.Survey3,
                    dvSurvey4 = sv?.Survey4, dvSurvey5 = sv?.Survey5, dvSurvey6 = sv?.Survey6
                };
            }).ToList();

            return Results.Ok(new
            {
                count = items.Count, items,
                buPatternApplied = applied, buPatternHardcoded = Hardcoded,
                outOfScopeCount, singleVinFallbackApplied,
                rbacCorrection = "SUA TIEP bang quet #B104: ham nay la BIEN THE 1 (left join MANG DIEU KIEN), khong phai bien the 4. Nguon viet 'LEFT join Mst_Dealer md ... on cc.DealerCode = md.DealerCode and (md.BUCode like @strBUPatternOfUser)' - 5 CHO trong cung ham - kem chu thich noi ro 'Must INNER join to filter AbilityOfUser'. Dieu kien BU nam trong 'on' cua LEFT JOIN => CHI BO GHEP, KHONG LOAI DONG. Ca giong het #B45.",
                rbacDoubleFaultNote = "HAI LOI CHONG NHAU: (1) sai LOAI JOIN (left thay vi inner) => khong loc gi; (2) sai GIA TRI BIND (hang 'HTC%' thay vi drAbilityOfUser['BUPattern']). Du co doi thanh inner join thi VAN loc theo hang, khong theo quyen that. => vi tri trong thang uu tien nam giua bien the 1 va bien the 4.",
                singleVinQuirk = "Dieu kien 'CHUA CO GIAO DICH' viet SAI PHAM VI (:5552): 'or ( (select count(*) from #tbl_Car_VIN dd) = 1 )'. Y do la VIN chua co giao dich thi van tra ve, nhung ve or DEM TOAN BANG TAM chu khong dem theo VIN => CHI DUNG khi tra DUNG MOT VIN; tra nhieu VIN thi ve nay KHONG BAO GIO dung va xe chua co giao dich BI LOAI. Da tra co singleVinFallbackApplied.",
                movedConditionNote = "Hai dieu kien '-- and (dd.FlagInitDeal=0)' / '-- and (dd.DealerCodeBuyer is null)' BI COMMENT o khoi #tbl_Car_VIN nhung XUAT HIEN LAI trong where cua cau select sau => KHONG MAT, chi DOI CHO. Doc thieu mot trong hai cho la ket luan sai ve bo loc.",
                unionAllNote = "Ket qua ghep bang union all (khong distinct) giua nhanh 'co giao dich' va nhanh khac."
            });
        }).RequireAuthorization();


        // ===== #B107 TRA GIAO Dá»CH BĂN Láºº â€” KĂNH Báº¢O HIá»‚M `ICIC` â€” `DealerSalesDealGet_ICIC_New20181115` =====
        // Trace LIVE: WS â†’ `_biz.DealerSalesDealGet_ICIC_New20181115` (`BizHTC.DealerSales.cs:5833`).
        //   3B Ä‘o tháº­t, **khá»›p cáº£ 2 mĂ¡y**: start=5833 md5 `0f1316ef7da1365321016e8812e13722`.
        // âœ… **BÆ¯á»C 3 XĂC NHáº¬N: dĂ²ng nĂ y cá»§a báº£ng quĂ©t #B104 GHI ÄĂNG â€” tháº­t sá»± lĂ  BIáº¾N THá»‚ 4** (khĂ¡c #B105,
        //    #B106 vá»‘n bá»‹ tĂ´i phĂ¢n loáº¡i sai): `alParamsCoupleSql.AddRange({ "@strBUPatternOfUser", **"HTC%"** })`
        //    vĂ  SQL **cĂ³ dĂ¹ng tháº­t** trong **`INNER` join**:
        //      `inner join Mst_Dealer md --//[mylock] -- Must inner join to filter AbilityOfUser`
        //      `    on dlsd.DealerCode = md.DealerCode and (md.BUCode like @strBUPatternOfUser)`
        //    â‡’ **cĂ³ lá»c, nhÆ°ng lá»c theo Háº°NG** â‡’ Ä‘á»‘i tĂ¡c ICIC tháº¥y **toĂ n bá»™ nhĂ³m HTC**, vĂ  ngÆ°á»i dĂ¹ng ngoĂ i
        //      nhĂ³m HTC **khĂ´ng tháº¥y gĂ¬**. Ca thá»© 19, cĂ¹ng khuĂ´n #B84/#B102 â€” **Æ¯U TIĂN 2**.
        //    â ï¸ Ngay trĂªn Ä‘Ă³, dĂ²ng láº¥y quyá»n tháº­t **bá»‹ comment**: `//DataRow drAbilityOfUser =
        //      myCommon_GetAbilityOfUser(strPartnerUserCode);//20150918` â€” cĂ³ **dáº¥u ngĂ y 2015-09-18**,
        //      cho tháº¥y Ä‘Ă¢y lĂ  **thay Ä‘á»•i CĂ“ CHá»¦ Ă** chá»© khĂ´ng pháº£i code dá»Ÿ dang.
        // đŸ”´ **PhĂ¢n trang: báº£n `Row_Number()` bá»‹ COMMENT, báº£n Ä‘ang cháº¡y dĂ¹ng báº£ng táº¡m hai bÆ°á»›c**
        //    (`#tbl_DLS_Deal_Filter_Draft` â†’ `#tbl_DLS_Deal_Filter` â†’ `#tbl_DLS_Deal_Filter_Idx`).
        //    `MyRowIdx_Start = start + 1` (*"C# based from 0 but SqlIdx based from 1"*); `MyCount` Ä‘áº¿m
        //    **trÆ°á»›c** khi cáº¯t trang.
        // đŸ”´ Lá»c gá»‘c `#tbl_DLS_Deal_Filter_Draft` ná»‘i tá»›i **`DLS_VINSurvey`** qua `Car_Car â†’ Car_VIN â†’ VIN`
        //    â‡’ kĂªnh báº£o hiá»ƒm tra giao dá»‹ch **theo tráº¡ng thĂ¡i kháº£o sĂ¡t**. Ba vai khĂ¡ch hĂ ng (Buyer/Holder/
        //    Driver) + `Dlr_Contract` + `Mst_SalesMan` Ä‘Æ°á»£c ghĂ©p á»Ÿ bÆ°á»›c láº¥y dá»¯ liá»‡u, táº¥t cáº£ **`left join`**.
        // đŸ”´ Báº£ng Ä‘Ă­nh kĂ¨m `DLS_DealAttachFile` ná»‘i báº±ng **`inner join`** â‡’ chá»‰ ra giao dá»‹ch **CĂ“ file**.
        app.MapGet("/api/icic/deals", async (
            AppDbContext db, ITenantContext t,
            string? dealNo, string? dealerCode, string? customerCodeBuyer, string? vin,
            DateTime? dealDateFrom, DateTime? dealDateTo, string? statusAnswer,
            int? recordStart, int? recordCount, string? enforceBuScope, string? buPatternOfUser) =>
        {
            var start = Math.Max(0, recordStart ?? 0);
            var count = Math.Clamp(recordCount ?? 200, 1, 1000);

            const string Hardcoded = "HTC%";
            var realPattern = (buPatternOfUser ?? "").Trim();
            var applied = (enforceBuScope == "1" && realPattern.Length > 0) ? realPattern : Hardcoded;
            var prefix = applied.TrimEnd('%').ToUpperInvariant();

            var dealers = await db.Dealers.Where(d => d.OrgId == t.OrgId)
                .Select(d => new { d.DealerCode, d.DealerName, d.BUCode }).ToListAsync();
            // `INNER join Mst_Dealer â€¦ and (md.BUCode like @strBUPatternOfUser)` â€” CĂ“ lá»c, nhÆ°ng theo Háº°NG.
            var inScope = dealers.Where(d => (d.BUCode ?? "").ToUpperInvariant().StartsWith(prefix))
                .Select(d => d.DealerCode).ToHashSet();

            var deals = await db.DealerDeals.Where(d => d.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var beforeScope = deals.Count;
            deals = deals.Where(d => d.DealerCode != null && inScope.Contains(d.DealerCode)).ToList();
            var droppedOutOfScope = beforeScope - deals.Count;

            if (!string.IsNullOrWhiteSpace(dealNo)) deals = deals.Where(d => d.DealNo == dealNo.Trim()).ToList();
            if (!string.IsNullOrWhiteSpace(dealerCode)) deals = deals.Where(d => d.DealerCode == dealerCode.Trim().ToUpperInvariant()).ToList();
            if (!string.IsNullOrWhiteSpace(customerCodeBuyer)) deals = deals.Where(d => d.CustomerCodeBuyer == customerCodeBuyer.Trim().ToUpperInvariant()).ToList();
            if (dealDateFrom is not null) deals = deals.Where(d => d.DealDate >= dealDateFrom).ToList();
            if (dealDateTo is not null) deals = deals.Where(d => d.DealDate <= dealDateTo).ToList();
            var dealById = deals.ToDictionary(d => d.Id);

            var lines = (await db.DealerDealDetails.Where(l => l.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .Where(l => dealById.ContainsKey(l.DealId)).ToList();
            if (!string.IsNullOrWhiteSpace(vin))
                lines = lines.Where(l => l.CarId == vin.Trim().ToUpperInvariant()).ToList();

            // Ná»‘i tá»›i kháº£o sĂ¡t VIN â€” lĂ½ do kĂªnh báº£o hiá»ƒm dĂ¹ng hĂ m nĂ y.
            var surveys = (await db.DlsVinSurveys.Where(s => s.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(s => s.VIN).ToDictionary(g => g.Key, g => g.First());
            if (!string.IsNullOrWhiteSpace(statusAnswer))
            {
                var sa = statusAnswer.Trim();
                lines = lines.Where(l => l.CarId != null && surveys.TryGetValue(l.CarId, out var s)
                                         && (s.StatusAnswer ?? "") == sa).ToList();
            }

            var keepDealIds = lines.Select(l => l.DealId).ToHashSet();
            var frame = deals.Where(d => keepDealIds.Contains(d.Id))
                .OrderByDescending(d => d.DealNo, StringComparer.Ordinal).ToList();

            var myCount = frame.Count;                        // `MyCount` Ä‘áº¿m TRÆ¯á»C khi cáº¯t trang
            var page = frame.Skip(start).Take(count).ToList();

            var custs = (await db.DealerCustomers.Where(c => c.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(c => (c.DealerCode, c.CustomerCode)).ToDictionary(g => g.Key, g => g.First());
            var contracts = (await db.DlrContracts.Where(c => c.OrgId == t.OrgId)
                .Select(c => new { c.DlrContractNo, c.SalesManCode }).ToListAsync())
                .GroupBy(c => c.DlrContractNo).ToDictionary(g => g.Key, g => g.First());
            var salesmen = (await db.SalesMen.Where(s => s.OrgId == t.OrgId)
                .Select(s => new { s.SalesManCode, s.SalesManName }).ToListAsync())
                .GroupBy(s => s.SalesManCode).ToDictionary(g => g.Key, g => g.First().SalesManName);

            var items = page.Select(d =>
            {
                custs.TryGetValue((d.DealerCode ?? "", d.CustomerCodeBuyer ?? ""), out var buyer);
                custs.TryGetValue((d.DealerCode ?? "", d.CustomerCodeHolder ?? ""), out var holder);
                custs.TryGetValue((d.DealerCode ?? "", d.CustomerCodeDriver ?? ""), out var driver);
                contracts.TryGetValue(d.DlrContractNo ?? "", out var ctr);
                var myLines = lines.Where(l => l.DealId == d.Id).ToList();
                return new
                {
                    dlsdDealNo = d.DealNo, dlsdDealNoUser = d.DealNoUser, dlsdDealDate = d.DealDate,
                    dlsdDealerCode = d.DealerCode,
                    mdDealerName = dealers.FirstOrDefault(x => x.DealerCode == d.DealerCode)?.DealerName,
                    dlsdDealerCodeBuyer = d.DealerCodeBuyer, dlsdSalesType = d.SalesType,
                    dlsdFlagInitDeal = d.FlagInitDeal, dlsdCtmCareFlag = d.CtmCareFlag,
                    dlsdc_Buyer_FullName = buyer?.FullName, dlsdc_Buyer_PhoneNo = buyer?.PhoneNo,
                    dlsdc_Holder_FullName = holder?.FullName, dlsdc_Holder_PhoneNo = holder?.PhoneNo,
                    dlsdc_Driver_FullName = driver?.FullName, dlsdc_Driver_PhoneNo = driver?.PhoneNo,
                    dctDlrContractNo = d.DlrContractNo,
                    dsmSMCode = ctr?.SalesManCode,
                    dsmSMName = ctr?.SalesManCode is not null && salesmen.TryGetValue(ctr.SalesManCode, out var sn) ? sn : null,
                    cars = myLines.Select(l =>
                    {
                        surveys.TryGetValue(l.CarId ?? "", out var sv);
                        return new
                        {
                            dlsddCarId = l.CarId, dlsddPlateNo = l.PlateNo,
                            dlsddDeliveryDate = l.DeliveryDate, dlsddFlagCurrent = l.FlagCurrent,
                            dlsvsStatusAnswer = sv?.StatusAnswer, dlsvsContactDate = sv?.ContactDate
                        };
                    }).ToList()
                };
            }).ToList();

            return Results.Ok(new
            {
                myCount, recordStart = start, recordCount = count, count = items.Count, items,
                buPatternApplied = applied, buPatternHardcoded = Hardcoded, droppedOutOfScope,
                sweepRowConfirmed = "BUOC 3 XAC NHAN dong nay cua bang quet #B104 GHI DUNG - that su la BIEN THE 4 (khac #B105/#B106 von bi phan loai sai): bind hang 'HTC%' VA SQL CO DUNG THAT trong INNER join (on dlsd.DealerCode = md.DealerCode and (md.BUCode like @strBUPatternOfUser)). => CO loc, nhung loc theo HANG.",
                rbacImpact = "Doi tac ICIC thay TOAN BO nhom HTC; nguoi dung ngoai nhom HTC KHONG THAY GI. Ca thu 19, cung khuon #B84/#B102 - UU TIEN 2.",
                commentedAbilityNote = "Ngay tren dong bind, dong lay quyen that BI COMMENT: '//DataRow drAbilityOfUser = myCommon_GetAbilityOfUser(strPartnerUserCode);//20150918' - co DAU NGAY 2015-09-18, cho thay day la THAY DOI CO CHU Y chu khong phai code do dang.",
                pagingNote = "Ban Row_Number() BI COMMENT; ban dang chay dung bang tam HAI BUOC (#tbl_DLS_Deal_Filter_Draft -> #tbl_DLS_Deal_Filter -> #tbl_DLS_Deal_Filter_Idx). MyRowIdx_Start = start + 1; MyCount dem TRUOC khi cat trang.",
                surveyJoinNote = "Loc goc noi toi DLS_VINSurvey qua Car_Car -> Car_VIN -> VIN => kenh bao hiem tra giao dich THEO TRANG THAI KHAO SAT. Ba vai khach hang (Buyer/Holder/Driver) + Dlr_Contract + Mst_SalesMan ghep o buoc lay du lieu, tat ca LEFT JOIN.",
                attachFileNote = "Bang dinh kem DLS_DealAttachFile noi bang INNER JOIN => chi ra giao dich CO FILE. (Chua port bang dinh kem - MiniHTC thieu bang nay.)"
            });
        }).RequireAuthorization();


        // ===== #B104 KĂNH NGOĂ€I `OS_` GHI NGĂ€Y XĂC NHáº¬N Báº¢O HĂ€NH â€” `OS_DLS_DealDetailUpdate` =====
        // Trace LIVE: WS â†’ **`_biz.OS_DLS_DealDetailUpdate`** (`Biz.HTC.WH.cs:94818`).
        //   3B Ä‘o tháº­t, **khá»›p cáº£ 2 mĂ¡y** (`start` lá»‡ch 94818/94823 â€” bĂ¬nh thÆ°á»ng): md5
        //   `25620f63ffb5175057f9b84af620f8c9`.
        // đŸ”´đŸ”´đŸ”´ **CA GHI Äáº¦U TIĂN TRONG Há»’ SÆ  RBAC â€” VĂ€ LĂ€ CA KHĂ”NG CĂ“ Báº¤T Ká»² KIá»‚M PHáº M VI NĂ€O.**
        //    18 ca trÆ°á»›c Ä‘á»u lĂ  hĂ m **Äá»ŒC**. HĂ m nĂ y **GHI**, trĂªn **kĂªnh ngoĂ i `OS_`**, vĂ :
        //      Â· `//DataRow drAbilityOfUser = myCommon_GetAbilityOfUser(strPartnerUserCode);` â† **Bá» COMMENT**
        //        â‡’ **khĂ´ng há» láº¥y quyá»n ngÆ°á»i gá»i**;
        //      Â· **khĂ´ng** cĂ³ `myCommon_CheckHTCDirect` / `myCommon_CheckDealer` /
        //        `myCommon_CheckAccessDealerData` / `myCommon_CheckUpdateDealerData` â€” **khĂ´ng guard nĂ o**;
        //      Â· `grep -c "strBUPatternOfUser"` trong thĂ¢n = **0**;
        //      Â· ghi tháº³ng theo `(DealNo, CarId)` **do client gá»­i lĂªn**, vĂ o **cáº£ `_dbMain` vĂ  `_dbWH`**.
        //    â‡’ **Ai gá»i Ä‘Æ°á»£c kĂªnh `OS_` Ä‘á»u ghi Ä‘Æ°á»£c `CusConfirmedWarrantyDate` lĂªn Báº¤T Ká»² giao dá»‹ch nĂ o
        //      cá»§a Báº¤T Ká»² Ä‘áº¡i lĂ½ nĂ o.** đŸ“Œ **NĂ¢ng lĂªn Æ¯U TIĂN 0** â€” trĂªn cáº£ #B101/#B103 (vá»‘n chá»‰ lĂ  Äá»ŒC).
        //    Port **giá»¯ Ä‘Ăºng nguá»“n** nhÆ°ng má»Ÿ cá» **`enforceBuScope=1`** (kĂ¨m `buPatternOfUser`) Ä‘á»ƒ Ă©p pháº¡m vi;
        //    tráº£ `rbacNoScopeCheck = true` Ä‘á»ƒ khĂ´ng ai hiá»ƒu nháº§m lĂ  Ä‘Ă£ cĂ³ kiá»ƒm. **KHĂ”NG tá»± bá»‹t.**
        // đŸ”´ **GUARD GHI-Má»˜T-Láº¦N (idempotent NGÆ¯á»¢C)**: `if (!IsNullOrEmpty(Rows[0]["CusConfirmedWarrantyDate"]))
        //    throw CommonAppData_CusConfirmedWarrantyDateFound` â‡’ **Ä‘Ă£ cĂ³ giĂ¡ trá»‹ thĂ¬ KHĂ”NG ghi Ä‘Ă¨**, nĂ©m lá»—i.
        //    â ï¸ KhĂ¡c háº³n khuĂ´n "duyá»‡t láº¡i Ä‘Æ°á»£c" cá»§a #B81. ÄĂ¢y lĂ  **ghi má»™t láº§n, vÄ©nh viá»…n** â€” vĂ  cÅ©ng lĂ 
        //      thá»© **duy nháº¥t** háº¡n cháº¿ thiá»‡t háº¡i cá»§a lá»— há»•ng trĂªn (chá»‰ ghi Ä‘Æ°á»£c lĂªn dĂ²ng **chÆ°a cĂ³** ngĂ y).
        // đŸ”´ `alColumnEffective` **Ä‘Ăºng Má»˜T cá»™t**: `CusConfirmedWarrantyDate`. KhĂ´ng `LogLU*`, khĂ´ng dáº¥u váº¿t
        //    ngÆ°á»i ghi â‡’ **khĂ´ng truy Ä‘Æ°á»£c ai Ä‘Ă£ ghi** qua kĂªnh ngoĂ i. Ghi nháº­n, khĂ´ng tá»± thĂªm cá»™t.
        app.MapPost("/api/os/dealdetails/confirm-warranty", async (
            OsDealDetailConfirmWarrantyDto dto, AppDbContext db, ITenantContext t,
            string? enforceBuScope, string? buPatternOfUser) =>
        {
            var dealNo = (dto.DealNo ?? "").Trim();
            var carId = (dto.CarId ?? "").Trim().ToUpperInvariant();
            if (dealNo.Length == 0 || carId.Length == 0)
                return Results.BadRequest(new { error = "OS_DLS_DealDetailUpdate_InvalidKey", check = new { DealNo = dealNo, CarId = carId } });
            if (dto.CusConfirmedWarrantyDate is null)
                return Results.BadRequest(new { error = "OS_DLS_DealDetailUpdate_InvalidCusConfirmedWarrantyDate" });

            var deal = await db.DealerDeals.FirstOrDefaultAsync(d => d.OrgId == t.OrgId && d.DealNo == dealNo);
            if (deal is null)
                return Results.NotFound(new { error = "DLS_Deal_NotExist", check = new { DealNo = dealNo } });

            // Nguá»“n KHĂ”NG kiá»ƒm pháº¡m vi â€” chá»‰ Ă©p khi báº­t cá», vĂ  luĂ´n ÄO Ä‘Æ°á»£c.
            var realPattern = (buPatternOfUser ?? "").Trim();
            var dealer = await db.Dealers.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DealerCode == deal.DealerCode);
            var inScope = realPattern.Length == 0
                || (dealer?.BUCode ?? "").ToUpperInvariant().StartsWith(realPattern.TrimEnd('%').ToUpperInvariant());
            if (enforceBuScope == "1" && !inScope)
                return Results.BadRequest(new
                {
                    error = "Common_AccessDealerDataDenied",
                    check = new { DealNo = dealNo, deal.DealerCode, BUCode = dealer?.BUCode, BUPatternOfUser = realPattern },
                    note = "Nguon KHONG co kiem nay - day la co enforceBuScope=1 do MiniHTC mo them de bit duoc khi nghiep vu quyet dinh."
                });

            var line = await db.DealerDealDetails
                .FirstOrDefaultAsync(l => l.OrgId == t.OrgId && l.DealId == deal.Id && l.CarId == carId);
            if (line is null)
                return Results.NotFound(new { error = "DLS_DealDetail_NotExist", check = new { DealNo = dealNo, CarId = carId } });

            // đŸ”´ GUARD GHI-Má»˜T-Láº¦N: Ä‘Ă£ cĂ³ giĂ¡ trá»‹ â‡’ NĂ‰M, khĂ´ng ghi Ä‘Ă¨.
            if (line.CusConfirmedWarrantyDate is not null)
                return Results.BadRequest(new
                {
                    error = "CommonAppData_CusConfirmedWarrantyDateFound",
                    check = new { strDealNo = dealNo, strCarId = carId, strCusConfirmedWarrantyDate = line.CusConfirmedWarrantyDate },
                    writeOnceNote = "GUARD GHI-MOT-LAN: da co gia tri thi KHONG ghi de, nguon NEM loi. Khac han khuon 'duyet lai duoc' cua #B81."
                });

            // `alColumnEffective` Ä‘Ăºng Má»˜T cá»™t â€” khĂ´ng LogLU*, khĂ´ng dáº¥u váº¿t ngÆ°á»i ghi.
            line.CusConfirmedWarrantyDate = dto.CusConfirmedWarrantyDate;
            await db.SaveChangesAsync();

            return Results.Ok(new
            {
                dealNo, carId, line.CusConfirmedWarrantyDate,
                dealerCode = deal.DealerCode,
                rbacNoScopeCheck = enforceBuScope != "1",
                buScopeEnforced = enforceBuScope == "1",
                rbacHole = "CA GHI DAU TIEN TRONG HO SO RBAC - VA LA CA KHONG CO BAT KY KIEM PHAM VI NAO. 18 ca truoc deu la ham DOC. Ham nay GHI, tren KENH NGOAI 'OS_', va: (a) dong '//DataRow drAbilityOfUser = myCommon_GetAbilityOfUser(strPartnerUserCode);' BI COMMENT => khong he lay quyen nguoi goi; (b) KHONG co myCommon_CheckHTCDirect / CheckDealer / CheckAccessDealerData / CheckUpdateDealerData nao; (c) grep -c 'strBUPatternOfUser' trong than = 0; (d) ghi thang theo (DealNo, CarId) DO CLIENT GUI LEN, vao CA _dbMain va _dbWH.",
                rbacImpact = "Ai goi duoc kenh OS_ deu ghi duoc CusConfirmedWarrantyDate len BAT KY giao dich nao cua BAT KY dai ly nao. NANG LEN UU TIEN 0 - tren ca #B101/#B103 (von chi la DOC). Thiet hai bi han che DUY NHAT boi guard ghi-mot-lan (chi ghi duoc len dong CHUA co ngay).",
                writeOnceNote = "GUARD GHI-MOT-LAN (idempotent NGUOC): da co gia tri => NEM CommonAppData_CusConfirmedWarrantyDateFound, KHONG ghi de. Khac han khuon 'duyet lai duoc' cua #B81.",
                noAuditTrailNote = "alColumnEffective dung MOT cot: CusConfirmedWarrantyDate. KHONG LogLUDateTime/LogLUBy => KHONG TRUY DUOC AI DA GHI qua kenh ngoai. Ghi nhan; khong tu them cot.",
                portNote = "Port GIU DUNG nguon; co enforceBuScope=1 (kem buPatternOfUser) la MiniHTC MO THEM de bit duoc khi nghiep vu quyet dinh. KHONG tu bit."
            });
        }).RequireAuthorization();


        // ===== #B97 THĂ”NG TIN NGÆ¯á»œI DĂ™NG ÄANG ÄÄ‚NG NHáº¬P â€” `SysGetUser_ForCurrentUser_New20181115` =====
        // Trace LIVE: WS â†’ `_biz.SysGetUser_ForCurrentUser_New20181115` (`BizHTC.System.cs:202`).
        //   3B Ä‘o tháº­t, **khá»›p cáº£ 2 mĂ¡y**: start=202 md5 `d8dfab486c1899d56f9e59cbf9c5a077`.
        // đŸ”´đŸ”´ **Máº¬T KHáº¨U KHĂ”NG BAO GIá»œ TRáº¢ Vá»€ THáº¬T â€” luĂ´n lĂ  háº±ng che**:
        //    `mySql_GetClauseColumnForSysUserInfo` (`BizHTC.System.cs`) sinh cá»™t
        //    **`N'{TConst.HTCConst.PasswordTemplate}' UserPassword`** = **`"********"`** (`Const.Main.cs:321`)
        //    â‡’ **háº±ng chuá»—i trong SELECT**, KHĂ”NG Ä‘á»c cá»™t máº­t kháº©u. ÄĂ¢y lĂ  **guard báº£o máº­t cá»§a nguá»“n**;
        //    port **tuyá»‡t Ä‘á»‘i khĂ´ng** tráº£ `UserPasswordHash`.
        // đŸ”´ **`and t.PartnerCode not in (@strPartnerCode)` vá»›i `@strPartnerCode = TConst.Sys_Partner.Web`
        //    = `"WEBHTC"`** (`Const.Main.cs:1250`) â€” **ráº¥t pháº£n trá»±c giĂ¡c, Ä‘á»c ká»¹ ba Ä‘iá»ƒm**:
        //      Â· tĂªn tham sá»‘ lĂ  `@strPartnerCode` nhÆ°ng dĂ¹ng Ä‘á»ƒ **LOáº I TRá»ª** (`not in`), khĂ´ng pháº£i Ä‘á»ƒ lá»c-theo;
        //      Â· giĂ¡ trá»‹ **KHĂ”NG** pháº£i partner cá»§a phiĂªn Ä‘Äƒng nháº­p mĂ  lĂ  **háº±ng `"WEBHTC"`**;
        //      Â· â‡’ náº¿u chĂ­nh ngÆ°á»i dĂ¹ng hiá»‡n táº¡i thuá»™c partner **`WEBHTC`** thĂ¬ hĂ m tráº£ **Rá»–NG** â€”
        //        "thĂ´ng tin ngÆ°á»i dĂ¹ng hiá»‡n táº¡i" **khĂ´ng cĂ³**. ÄĂ³ lĂ  hĂ nh vi THáº¬T, khĂ´ng pháº£i lá»—i.
        //    Port giá»¯ nguyĂªn vĂ  tráº£ cá» `excludedByWebPartner` Ä‘á»ƒ phĂ¢n biá»‡t "khĂ´ng tĂ¬m tháº¥y" vá»›i "bá»‹ loáº¡i".
        // đŸ”´ **`left join Mst_Dealer md â€¦ , md.*`** â€” tráº£ **TOĂ€N Bá»˜** cá»™t Ä‘áº¡i lĂ½ kĂ¨m theo, vĂ  lĂ  `left join`
        //    tháº­t: ngÆ°á»i dĂ¹ng **khĂ´ng gáº¯n Ä‘áº¡i lĂ½** váº«n ra dĂ²ng, pháº§n `md.*` Ä‘á»ƒ trá»‘ng.
        // đŸ”´ CĂ¡c cá»™t ngÆ°á»i dĂ¹ng Ä‘Æ°á»£c **Ä‘á»•i bĂ­ danh cĂ³ tiá»n tá»‘ `SU`** (`SUDealerCode`, `SUBankCode`,
        //    `SUFlagActive`, `SUTransporterCode`, `SUInsCompanyCode`) â€” **cá»‘ Ă½** Ä‘á»ƒ khĂ´ng Ä‘Ă¨ cá»™t cĂ¹ng tĂªn
        //    cá»§a `md.*` khi ghĂ©p hai báº£ng. Port giá»¯ Ä‘Ăºng bĂ­ danh (cĂ¹ng khuĂ´n tiá»n tá»‘ `mcc_` á»Ÿ #B93).
        // â ï¸ `@strBUPatternOfUser` Ä‘Æ°á»£c bind nhÆ°ng **khĂ´ng dĂ¹ng** â€” RBAC biáº¿n thá»ƒ 2, ca thá»© 14. á» Ä‘Ă¢y tĂ¡c háº¡i
        //    báº±ng 0 vĂ¬ má»‡nh Ä‘á» `t.UserCode = @strPartnerUserCode` Ä‘Ă£ khoĂ¡ vá» **Ä‘Ăºng má»™t** ngÆ°á»i dĂ¹ng.
        app.MapGet("/api/sysusers/current", async (
            AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal principal, string? userCode) =>
        {
            var code = string.IsNullOrWhiteSpace(userCode)
                ? (principal.Identity?.Name ?? principal.FindFirst("email")?.Value ?? "")
                : userCode.Trim();
            if (code.Length == 0)
                return Results.BadRequest(new { error = "SysGetUser_ForCurrentUser_InvalidUserCode" });

            var u = await db.SysUsers.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.UserCode == code);
            if (u is null)
                return Results.NotFound(new { error = "Sys_User_NotExist", check = new { UserCode = code } });

            // đŸ”´ `and t.PartnerCode not in ('WEBHTC')` â€” LOáº I, khĂ´ng pháº£i lá»c-theo.
            const string PartnerWeb = "WEBHTC";                      // `TConst.Sys_Partner.Web`
            if (string.Equals(u.PartnerCode ?? "", PartnerWeb, StringComparison.OrdinalIgnoreCase))
                return Results.Ok(new
                {
                    count = 0, items = Array.Empty<object>(),
                    excludedByWebPartner = true,
                    excludeNote = "Nguon co 'and t.PartnerCode not in (@strPartnerCode)' voi @strPartnerCode = TConst.Sys_Partner.Web = 'WEBHTC' => nguoi dung thuoc partner WEBHTC bi LOAI, ham tra RONG. Hanh vi THAT, khong phai loi."
                });

            // `left join Mst_Dealer` â€” LEFT tháº­t: khĂ´ng gáº¯n Ä‘áº¡i lĂ½ váº«n ra dĂ²ng.
            var md = u.DealerCode is null ? null
                : await db.Dealers.FirstOrDefaultAsync(d => d.OrgId == t.OrgId && d.DealerCode == u.DealerCode);

            return Results.Ok(new
            {
                count = 1,
                items = new[] { new {
                    tUserCode = u.UserCode,
                    tUserName = u.UserName,
                    // đŸ”´đŸ”´ Háº°NG CHE â€” KHĂ”NG BAO GIá»œ tráº£ máº­t kháº©u tháº­t.
                    UserPassword = "********",
                    SUDealerCode = u.DealerCode, SUBankCode = u.BankCode,
                    tFlagSysAdmin = u.FlagSysAdmin, tFlagSysViewer = u.FlagSysViewer,
                    SUFlagActive = u.FlagActive,
                    SUTransporterCode = u.TransporterCode, SUInsCompanyCode = u.InsCompanyCode,
                    // `md.*` â€” toĂ n bá»™ cá»™t Ä‘áº¡i lĂ½; null khi khĂ´ng gáº¯n Ä‘áº¡i lĂ½.
                    mdDealerCode = md?.DealerCode, mdDealerName = md?.DealerName,
                    mdBUCode = md?.BUCode, mdProvinceCode = md?.ProvinceCode,
                    mdFlagActive = md?.FlagActive, mdFlagTCG = md?.FlagTCG
                } },
                excludedByWebPartner = false,
                passwordMaskNote = "MAT KHAU KHONG BAO GIO TRA VE THAT: mySql_GetClauseColumnForSysUserInfo sinh cot N'{PasswordTemplate}' UserPassword = '********' (Const.Main.cs:321) - HANG CHUOI trong SELECT, KHONG doc cot mat khau. Day la GUARD BAO MAT cua nguon; port TUYET DOI khong tra UserPasswordHash.",
                excludeRuleNote = "'and t.PartnerCode not in (@strPartnerCode)' voi @strPartnerCode = 'WEBHTC': ten tham so la @strPartnerCode nhung dung de LOAI TRU (not in), va gia tri KHONG phai partner cua phien dang nhap ma la HANG. Da tra co excludedByWebPartner de phan biet 'khong tim thay' voi 'bi loai'.",
                joinNote = "left join Mst_Dealer md ... , md.* - tra TOAN BO cot dai ly kem theo, va la LEFT THAT: nguoi dung khong gan dai ly VAN ra dong, phan md.* de trong.",
                aliasPrefixNote = "Cac cot nguoi dung doi bi danh co TIEN TO 'SU' (SUDealerCode, SUBankCode, SUFlagActive, SUTransporterCode, SUInsCompanyCode) - CO Y de khong de cot cung ten cua md.* khi ghep hai bang (cung khuon tien to 'mcc_' o #B93).",
                rbacHole = "RBAC bien the 2 (khai ma khong dung), ca thu 14: @strBUPatternOfUser bind nhung khong dung. Tac hai = 0 vi menh de t.UserCode = @strPartnerUserCode da khoa ve DUNG MOT nguoi dung."
            });
        }).RequireAuthorization();


        // merge: gá»¡ route trĂ¹ng: app.MapGet("/api/sysobjecttypes", async (AppDbContext db, ITenantContext t, string? objectTypeList) 

        // ===== #B98 DANH Má»¤C PHĂ’NG BAN â€” `Mst_Department_Get_New20181115` =====
        // Trace LIVE: WS â†’ `_biz.Mst_Department_Get_New20181115` (`BizHTC.zzzzCode.cs:6839`);
        //   phĂ­a client lĂ  `DealerService.GetDepartment(strDepartmentCode)`.
        //   3B Ä‘o tháº­t, **khá»›p cáº£ 2 mĂ¡y**: start=6839 md5 `21e38c178f9a1e81c64c26e4119c2040`.
        // â ï¸ **Caller-first (luáº­t `C0-â€¦septuagesimustertius`)**: hai hĂ m liá»n ká» trong **cĂ¹ng file**
        //    `Mst_SalesManTypeCertificate_Get_New20181115` (`:7240`) vĂ  `Mst_Qualification_Get_New20181115`
        //    (`:7465`) **KHĂ”NG CĂ“ caller nĂ o** â€” grep toĂ n cĂ¢y chá»‰ ra chĂ­nh file Ä‘Ă³ + báº£n `Backup/`.
        //    â‡’ **HĂ€M CHáº¾T, KHĂ”NG PORT** (cĂ¹ng quyáº¿t Ä‘á»‹nh vá»›i `DiscountCreate`/`MstDiscountSave`).
        // đŸ”´ **KhuĂ´n "lá»c rá»“i tá»± ná»‘i láº¡i"**: `#tbl_Mst_Department_Filter` chá»‰ giá»¯ **`DepartmentCode`**, rá»“i
        //    `inner join Mst_Department` láº¥y `mdpm.*`. Cáº£ hai bÆ°á»›c Ä‘á»u `select distinct` â€” **hai láº§n** distinct.
        //    â‡’ Báº£ng cĂ³ hai dĂ²ng trĂ¹ng `DepartmentCode` nhÆ°ng khĂ¡c cá»™t khĂ¡c thĂ¬ **váº«n ra hai dĂ²ng** (distinct
        //    thá»© hai xĂ©t TOĂ€N Bá»˜ cá»™t). Äá»«ng port thĂ nh `DistinctBy(DepartmentCode)`.
        // đŸ”´ `BuildClauseConditionList` â€” dáº¥u ngÄƒn **á»‘ng `|`** nhÆ° #B96, khĂ´ng pháº£i dáº¥u pháº©y.
        // â ï¸ **RBAC biáº¿n thá»ƒ 2 â€” ca thá»© 15**: `@strBUPatternOfUser` bind nhÆ°ng SQL **khĂ´ng dĂ¹ng**
        //    (danh má»¥c phĂ²ng ban khĂ´ng cĂ³ cá»™t Ä‘áº¡i lĂ½). TĂ¡c háº¡i ~0; ghi Ä‘á»ƒ Ä‘á»§ máº«u.
        app.MapGet("/api/departments", async (AppDbContext db, ITenantContext t, string? departmentCodeList) =>
        {
            var codes = SplitConditionList(departmentCodeList);
            var q = db.Departments.Where(d => d.OrgId == t.OrgId);
            if (codes.Count > 0) q = q.Where(d => codes.Contains(d.DepartmentCode));
            // Hai láº§n `select distinct`, láº§n sau xĂ©t TOĂ€N Bá»˜ cá»™t â‡’ KHĂ”NG gá»™p theo mĂ£.
            var items = (await q.OrderBy(d => d.DepartmentCode).AsNoTracking().ToListAsync())
                .Select(d => new
                {
                    mdpmDepartmentCode = d.DepartmentCode,
                    mdpmDepartmentName = d.DepartmentName,
                    mdpmFlagActive = d.FlagActive,
                    mdpmRemark = d.Remark
                }).Distinct().ToList();
            return Results.Ok(new
            {
                count = items.Count, items,
                distinctNote = "Khuon 'loc roi tu noi lai': #tbl_Mst_Department_Filter chi giu DepartmentCode, roi inner join Mst_Department lay mdpm.*. CA HAI buoc deu 'select distinct' - HAI LAN distinct, va lan sau xet TOAN BO cot => hai dong trung DepartmentCode nhung khac cot khac VAN ra hai dong. Dung port thanh DistinctBy(DepartmentCode).",
                separatorNote = "BuildClauseConditionList dung dau ngan ONG '|' (nhu #B96), khong phai dau phay.",
                deadSiblingsNote = "Caller-first: hai ham lien ke trong CUNG FILE - Mst_SalesManTypeCertificate_Get_New20181115 (:7240) va Mst_Qualification_Get_New20181115 (:7465) - KHONG CO caller nao (chi file goc + Backup/) => HAM CHET, KHONG PORT.",
                rbacHole = "RBAC bien the 2 (khai ma khong dung), ca thu 15: @strBUPatternOfUser bind nhung SQL khong dung (danh muc phong ban khong co cot dai ly). Tac hai ~0; ghi de du mau."
            });
        }).RequireAuthorization();


        // ===== #B99 Táº O HĂ€NG LOáº T NHĂ‚N VIĂN BĂN HĂ€NG â€” `Mst_SalesMan_CreateMulti_New20260323` =====
        // Trace LIVE: WS `:5229` â†’ **`_biz.Mst_SalesMan_CreateMulti_New20260323`** (`Biz.HTC.WH.cs:22380`)
        //   â€” báº£n **má»›i nháº¥t (2026-03-23)** cá»§a cáº£ cá»¥m. 3B Ä‘o tháº­t, **khá»›p cáº£ 2 mĂ¡y**:
        //   start=22380 md5 `b475dffcaea678b24cbea5f385c0fc72`.
        // â ï¸ **Caller-first cá»©u má»™t lÆ°á»£t port há»ng**: `BizHTC.zzzzCode.cs` cĂ³ `Mst_SalesMan_Create` (`:8020`),
        //    `_Update` (`:8484`), `_Get` (`:7667`) trĂ´ng ráº¥t giá»‘ng "cá»¥m CRUD cáº§n port" â€” nhÆ°ng **WS64 KHĂ”NG
        //    gá»i cĂ¡i nĂ o**. Báº£n LIVE lĂ  `_CreateMulti_New20260323` / `_Update_New20230306` / `_UpdateMulti` /
        //    `_UpdateMultiByHTV_New20230306` / `_UpdateStatus` / `_Delete_New20181119`.
        //    â‡’ ba hĂ m á»Ÿ `zzzzCode.cs` lĂ  **CHáº¾T**.
        // đŸ”´ **`FlagActive` KHĂ”NG do client quyáº¿t Ä‘á»‹nh â€” biz Tá»° SUY Tá»ª `SMStatus`**: nguá»“n **xoĂ¡ háº³n** cá»™t
        //    `FlagActive` náº¿u client gá»­i lĂªn (`Columns.Remove`) rá»“i `MyForceNewColumn` táº¡o láº¡i, vĂ  gĂ¡n
        //    (`:22868-22874`): `SMStatus == SMStatus.NGHIVIEC` (**"0"**) â‡’ `"0"`; **má»i giĂ¡ trá»‹ khĂ¡c** â‡’ `"1"`.
        //    â‡’ Nháº­n `flagActive` tá»« body lĂ  **má»Ÿ quyá»n ghi ngoĂ i nguá»“n**. Tá»« vá»±ng `TConst.SMStatus`
        //    (`Const.Main.cs:1213-1219`): **"0"** nghá»‰ viá»‡c Â· **"1"** chĂ­nh thá»©c Â· **"2"** thá»­ viá»‡c Â·
        //    **"3"** cá»™ng tĂ¡c viĂªn.
        // đŸ”´đŸ”´ **GUARD CHáº¾ TĂ€I LIĂN Äáº I LĂ â€” dĂ² theo `SMHyundaiCode`, KHĂ”NG pháº£i `SMCode`**:
        //      `select top 1 t.*, f.* from HR_SalesManViolate t left join Mst_SalesMan f on t.SMCode = f.SMCode`
        //      `where f.SMHyundaiCode = @strSMHyundaiCode order by t.ViolateNumber desc`
        //    â‡’ láº¥y **láº§n vi pháº¡m má»›i nháº¥t** cá»§a **con ngÆ°á»i Ä‘Ă³** (mĂ£ Hyundai theo cĂ¡ nhĂ¢n); náº¿u
        //      `ViolateTypeId == TConst.ViolateTypeId.**TT**` (*táº¡m thá»i*) **vĂ ** `ViolateDateEnd >= hĂ´m nay`
        //      â‡’ **CHáº¶N táº¡o má»›i**.
        //    â ï¸ NghÄ©a nghiá»‡p vá»¥: nhĂ¢n viĂªn Ä‘ang bá»‹ **Ä‘Ă¬nh chá»‰ táº¡m thá»i** **khĂ´ng Ä‘Æ°á»£c táº¡o láº¡i á»Ÿ Ä‘áº¡i lĂ½ khĂ¡c**
        //      â€” vĂ¬ khoĂ¡ dĂ² lĂ  mĂ£ Hyundai cá»§a **cĂ¡ nhĂ¢n**. Port dĂ² theo `SMCode` lĂ  **vĂ´ hiá»‡u hoĂ¡ cáº£ guard**.
        // đŸ”´ Kiá»ƒm **tá»«ng dĂ²ng**, nĂ©m ngay á»Ÿ dĂ²ng Ä‘áº§u tiĂªn há»ng; danh sĂ¡ch rá»—ng â‡’ `â€¦_TableBlank`.
        //    `Mst_SalesMan_CheckDB(â€¦, TConst.Flag.**No**, â€¦)` â€” nhĂ¢n viĂªn **pháº£i CHÆ¯A tá»“n táº¡i**.
        app.MapPost("/api/salesmen/create-multi", async (
            List<SalesManCreateMultiDto> rows, AppDbContext db, ITenantContext t) =>
        {
            if (rows is null || rows.Count == 0)
                return Results.BadRequest(new { error = "Mst_SalesMan_CreateMulti_TableBlank" });

            var today = DateTime.Now.Date;
            var created = new List<object>();

            foreach (var (r, i) in rows.Select((r, i) => (r, i)))
            {
                var smCode = (r.SMCode ?? "").Trim().ToUpperInvariant();
                var smName = (r.SMName ?? "").Trim();
                var dealerCode = (r.DealerCode ?? "").Trim().ToUpperInvariant();
                var smStatus = (r.SMStatus ?? "").Trim();
                var smHyundaiCode = (r.SMHyundaiCode ?? "").Trim();

                if (smName.Length == 0)
                    return Results.BadRequest(new { error = "Mst_SalesMan_CreateMulti_InvalidSMName", check = new { Idx = i, SMCode = smCode } });
                if (smStatus != "0" && smStatus != "1" && smStatus != "2" && smStatus != "3")
                    return Results.BadRequest(new { error = "Mst_SalesMan_CreateMulti_InvalidSMStatus", check = new { Idx = i, SMStatus = smStatus } });

                // `Mst_SalesMan_CheckDB(â€¦, Flag.No, â€¦)` â€” pháº£i CHÆ¯A tá»“n táº¡i.
                if (await db.SalesMen.AnyAsync(x => x.OrgId == t.OrgId && x.SalesManCode == smCode))
                    return Results.BadRequest(new { error = "Mst_SalesMan_CreateMulti_SMCodeExist", check = new { Idx = i, SMCode = smCode } });

                var dealer = await db.Dealers.FirstOrDefaultAsync(d => d.OrgId == t.OrgId && d.DealerCode == dealerCode);
                if (dealer is null)
                    return Results.BadRequest(new { error = "Common_InvalidDealerCode", check = new { Idx = i, DealerCode = dealerCode } });

                // đŸ”´đŸ”´ GUARD CHáº¾ TĂ€I: dĂ² theo SMHyundaiCode (CĂ NHĂ‚N), khĂ´ng pháº£i SMCode (theo Ä‘áº¡i lĂ½).
                if (smHyundaiCode.Length > 0)
                {
                    var peers = await db.SalesMen
                        .Where(x => x.OrgId == t.OrgId && x.SMHyundaiCode == smHyundaiCode)
                        .Select(x => x.SalesManCode).ToListAsync();
                    var latest = await db.SalesManViolates
                        .Where(v => v.OrgId == t.OrgId && peers.Contains(v.SalesManCode))
                        .OrderByDescending(v => v.ViolateNumber).FirstOrDefaultAsync();
                    if (latest is not null
                        && string.Equals(latest.ViolateTypeId, "TT", StringComparison.OrdinalIgnoreCase)
                        && latest.ViolateDateEnd is not null && latest.ViolateDateEnd.Value.Date >= today)
                        return Results.BadRequest(new
                        {
                            error = "Mst_SalesMan_CreateMulti_SalesManViolate",
                            check = new
                            {
                                Idx = i, SMCode = smCode, SMHyundaiCode = smHyundaiCode,
                                latest.ViolateTypeId, latest.ViolateNumber, latest.ViolateDateEnd
                            },
                            violateNote = "Nhan vien dang bi DINH CHI TAM THOI (ViolateTypeId='TT' va ViolateDateEnd >= hom nay) => KHONG duoc tao lai. Khoa do la SMHyundaiCode (CA NHAN), khong phai SMCode (theo dai ly)."
                        });
                }

                // đŸ”´ FlagActive do BIZ suy ra tá»« SMStatus, KHĂ”NG nháº­n tá»« client.
                var flagActive = smStatus == "0" ? "0" : "1";

                db.SalesMen.Add(new SalesMan
                {
                    OrgId = t.OrgId, SalesManCode = smCode, SalesManName = smName, DealerCode = dealerCode,
                    DepartmentCode = r.DepartmentCode, SalesType = r.SMType, Phone = r.SMPhoneNo, Email = r.SMEmail,
                    Gender = r.SMGender, DateOfBirth = r.SMDateOfBirth, Address = r.SMAddress,
                    ProvinceCode = r.ProvinceCode, QualificationCode = r.QualificationCode,
                    Specialized = r.SMSpecialized, YearExperience = r.SMYearExperence,
                    StartDate = r.SMStartDate, EndDate = r.SMEndDate,
                    Position = r.SMPosition, PositionCode = r.SMPostionCode,
                    CertificateCode = r.CertificateCode, SMHyundaiCode = smHyundaiCode,
                    IdentityCardNo = r.IdentityCardNo,
                    WebsiteLink = r.WebsiteLink, FacebookLink = r.FacebookLink, FanpageLink = r.FanpageLink,
                    GroupLink = r.GroupLink, ZaloLink = r.ZaloLink,
                    Status = flagActive
                });
                created.Add(new { smCode, dealerCode, smStatus, flagActive });
            }
            await db.SaveChangesAsync();

            return Results.Ok(new
            {
                createdCount = created.Count, created,
                deadSiblingsNote = "CALLER-FIRST: BizHTC.zzzzCode.cs co Mst_SalesMan_Create (:8020), _Update (:8484), _Get (:7667) trong rat giong 'cum CRUD can port' - nhung WS64 KHONG GOI CAI NAO. Ban LIVE la _CreateMulti_New20260323 / _Update_New20230306 / _UpdateMulti / _UpdateMultiByHTV_New20230306 / _UpdateStatus / _Delete_New20181119. Ba ham o zzzzCode.cs la CHET.",
                flagActiveNote = "FlagActive KHONG do client quyet dinh - biz TU SUY TU SMStatus: nguon XOA HAN cot FlagActive neu client gui len (Columns.Remove) roi MyForceNewColumn tao lai, gan theo luat: SMStatus == '0' (NGHIVIEC) => '0'; MOI gia tri khac => '1'. Nhan flagActive tu body la MO QUYEN GHI NGOAI NGUON.",
                smStatusVocab = "TConst.SMStatus (Const.Main.cs:1213-1219): '0' nghi viec | '1' chinh thuc | '2' thu viec | '3' cong tac vien.",
                violateGuardNote = "GUARD CHE TAI LIEN DAI LY: 'select top 1 ... from HR_SalesManViolate t left join Mst_SalesMan f on t.SMCode = f.SMCode where f.SMHyundaiCode = @strSMHyundaiCode order by t.ViolateNumber desc' => lay LAN VI PHAM MOI NHAT cua CON NGUOI DO (ma Hyundai theo ca nhan). Neu ViolateTypeId='TT' (tam thoi) VA ViolateDateEnd >= hom nay => CHAN tao moi. Y nghia: nhan vien dang bi dinh chi tam thoi KHONG duoc tao lai o DAI LY KHAC. Port do theo SMCode la VO HIEU HOA TOAN BO GUARD.",
                violateTypeVocab = "TConst.ViolateTypeId (Const.Main.cs:1242-1246): 'TT' tam thoi | 'VV' vinh vien. Guard nay CHI chan 'TT' con han hieu luc.",
                rowWiseNote = "Kiem TUNG DONG, nem ngay o dong dau tien hong; danh sach rong => _TableBlank. Mst_SalesMan_CheckDB(..., TConst.Flag.No, ...) - phai CHUA ton tai."
            });
        }).RequireAuthorization();


        // ===== #B100 Äá»”I TRáº NG THĂI NHĂ‚N Sá»° NVBH â€” `Mst_SalesMan_UpdateStatus` =====
        // Trace LIVE: WS `:5366` â†’ **`_biz.Mst_SalesMan_UpdateStatus`** (`Biz.HTC.WH.cs:19424`) â€”
        //   **khĂ´ng cĂ³ háº­u tá»‘ `_NewYYYYMMDD`** (hiáº¿m, nhÆ° #B77). 3B Ä‘o tháº­t, **khá»›p cáº£ 2 mĂ¡y**:
        //   start=19424 md5 `5582245304d83752b4f4e2f17247b722`.
        // đŸ”´ **HAI TRá»¤C TRáº NG THĂI TĂCH BIá»†T â€” Ä‘á»«ng gá»™p**:
        //      `SMStatus`   = **tráº¡ng thĂ¡i nhĂ¢n sá»±**, 4 giĂ¡ trá»‹ (`TConst.SMStatus`): **"0"** nghá»‰ viá»‡c Â·
        //                     **"1"** chĂ­nh thá»©c Â· **"2"** thá»­ viá»‡c Â· **"3"** cá»™ng tĂ¡c viĂªn;
        //      `FlagActive` = **suy ra**, chá»‰ "1"/"0" â€” `SMStatus == "0"` â‡’ `"0"`, cĂ²n láº¡i â‡’ `"1"`.
        //    Client **khĂ´ng** gá»­i `FlagActive` (cĂ¹ng khuĂ´n #B99).
        // đŸ”´ **MĂY TRáº NG THĂI CĂ“ HÆ¯á»NG**: Ä‘ang **"1" (chĂ­nh thá»©c)** thĂ¬ **CHá»ˆ** Ä‘Æ°á»£c vá» **"1"** hoáº·c **"0"**
        //    â€” **khĂ´ng lĂ¹i** vá» thá»­ viá»‡c/cá»™ng tĂ¡c viĂªn. Tráº¡ng thĂ¡i khĂ¡c thĂ¬ Ä‘i Ä‘Ă¢u cÅ©ng Ä‘Æ°á»£c.
        // đŸ”´ **Khi chuyá»ƒn sang NGHá»ˆ VIá»†C (`FlagActive` â†’ "0")** â€” ba trÆ°á»ng **Báº®T BUá»˜C**:
        //    `SMReason` (`â€¦_InvalidSMReason`) Â· `SMDesc` (`â€¦_InvalidSMDesc`) Â·
        //    `SMEndDate` (`â€¦_SMEndDateNotNull`, vĂ  pháº£i Ä‘Ăºng Ä‘á»‹nh dáº¡ng â‡’ `â€¦_InvalidSMEndDate`).
        // đŸ”´ **Khi ÄI LĂ€M Láº I** (`FlagActive` â†’ "1" **vĂ ** tráº¡ng thĂ¡i CÅ¨ lĂ  "0"): nguá»“n **XOĂ Vá»€ NULL**
        //    `SMReason`, `SMDesc`, `SMEndDate` **vĂ ** Ä‘áº·t `SMStartDate` má»›i. â‡’ ÄĂ¢y lĂ  **reset há»“ sÆ¡ nghá»‰
        //    viá»‡c**, khĂ´ng pháº£i chá»‰ Ä‘á»•i cá». Port bá» bÆ°á»›c xoĂ¡ â‡’ nhĂ¢n viĂªn Ä‘ang lĂ m váº«n mang lĂ½ do nghá»‰ cÅ©.
        // đŸ”´ **`SMStartDate` pháº£i Lá»N HÆ N ngĂ y nghá»‰ viá»‡c gáº§n nháº¥t**: `select max(t.SMEndDate) from
        //    Mst_SalesManHistoryInactive t where t.**SMHyundaiCode** = @â€¦` â€” láº¡i dĂ² theo **mĂ£ CĂ NHĂ‚N**
        //    (nhÆ° guard cháº¿ tĂ i #B99), khĂ´ng pháº£i `SMCode`. So báº±ng **`string.CompareTo` trĂªn chuá»—i ngĂ y**
        //    `"yyyy-MM-dd"` (so chuá»—i váº«n Ä‘Ăºng thá»© tá»± vĂ¬ Ä‘á»‹nh dáº¡ng cá»‘ Ä‘á»‹nh) â‡’ `<= 0` lĂ  **cháº·n**.
        // đŸ”´ **GHI Lá»CH Sá»¬ TRÆ¯á»C KHI INACTIVE** â€” chá»‰ khi **tháº­t sá»± chuyá»ƒn** Active â†’ Inactive
        //    (`strFlagActive == "0"` **vĂ ** `FlagActive` **hiá»‡n táº¡i trong DB** == `"1"`): chá»¥p má»™t dĂ²ng vĂ o
        //    `Mst_SalesManHistoryInactive` (`SMCode`, `SMHyundaiCode`, `DealerCode`, `SMStatus`,
        //    `IdentityCardNo`, `SMFlagActive`, `SMStartDate`, `SMEndDate`, `SMReason`, `SMDesc`).
        //    â ï¸ Chá»¥p **giĂ¡ trá»‹ CÅ¨** (`dt_Mst_SalesManCur`), khĂ´ng pháº£i giĂ¡ trá»‹ vá»«a gĂ¡n.
        // đŸ”´ Guard **cháº¿ tĂ i** láº·p láº¡i nhÆ° #B99 (`HR_SalesManViolate`, `ViolateTypeId='TT'` cĂ²n háº¡n).
        // đŸ”´ `alColumnEffective` **thay Ä‘á»•i theo nhĂ¡nh** â€” luĂ´n cĂ³ `FlagActive`/`SMStatus`/`UpdateStatusDtime`
        //    /`UpdateStatusBy`; thĂªm `SMReason`/`SMDesc` khi nghá»‰ viá»‡c; thĂªm cáº£ `SMStartDate`/`SMEndDate` khi
        //    Ä‘i lĂ m láº¡i. Ghi **cáº£ `_dbMain` vĂ  `_dbWH`**.
        app.MapPost("/api/salesmen/{code}/update-status", async (
            string code, SalesManUpdateStatusDto dto, AppDbContext db, ITenantContext t,
            System.Security.Claims.ClaimsPrincipal user) =>
        {
            var smCode = (code ?? "").Trim().ToUpperInvariant();
            var sm = await db.SalesMen.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.SalesManCode == smCode);
            if (sm is null) return Results.NotFound(new { error = "Mst_SalesMan_NotExist", check = new { SMCode = smCode } });

            var smStatus = (dto.SMStatus ?? "").Trim();
            if (smStatus != "0" && smStatus != "1" && smStatus != "2" && smStatus != "3")
                return Results.BadRequest(new { error = "Mst_SalesMan_UpdateStatus_InvalidSMStatus", check = new { SMCode = smCode, SMStatus = smStatus } });

            // đŸ”´ MĂ¡y tráº¡ng thĂ¡i CĂ“ HÆ¯á»NG: "1" chá»‰ vá» Ä‘Æ°á»£c "1" hoáº·c "0".
            var smStatusCur = sm.SMStatus ?? "";
            if (smStatusCur == "1" && !(smStatus == "1" || smStatus == "0"))
                return Results.BadRequest(new
                {
                    error = "Mst_SalesMan_UpdateStatus_InvalidSMStatus",
                    check = new { SMCode = smCode, SMStatus = smStatus, SMStatusCur = smStatusCur },
                    transitionNote = "Dang CHINH THUC ('1') thi CHI duoc ve '1' hoac '0' - khong lui ve thu viec/cong tac vien."
                });

            var flagActive = smStatus == "0" ? "0" : "1";
            var smHyundaiCode = (dto.SMHyundaiCode ?? sm.SMHyundaiCode ?? "").Trim();
            var today = DateTime.Now.Date;

            // đŸ”´ SMStartDate pháº£i Lá»N HÆ N ngĂ y nghá»‰ viá»‡c gáº§n nháº¥t â€” dĂ² theo SMHyundaiCode (CĂ NHĂ‚N).
            if (dto.SMStartDate is not null && smHyundaiCode.Length > 0)
            {
                var lastEnd = await db.SalesManHistoryInactives
                    .Where(h => h.OrgId == t.OrgId && h.SMHyundaiCode == smHyundaiCode && h.SMEndDate != null)
                    .MaxAsync(h => (DateTime?)h.SMEndDate);
                if (lastEnd is not null && dto.SMStartDate.Value.Date <= lastEnd.Value.Date)
                    return Results.BadRequest(new
                    {
                        error = "Mst_SalesMan_UpdateStatus_InvalidSMStartDate",
                        check = new { SMCode = smCode, SMStartDate = dto.SMStartDate, SMEndDateLast = lastEnd },
                        DESC = "Ngay bat dau phai lon hon ngay nghi viec gan nhat"
                    });
            }

            // đŸ”´ Guard cháº¿ tĂ i (nhÆ° #B99): 'TT' cĂ²n háº¡n â‡’ cháº·n.
            if (smHyundaiCode.Length > 0)
            {
                var peers = await db.SalesMen.Where(x => x.OrgId == t.OrgId && x.SMHyundaiCode == smHyundaiCode)
                    .Select(x => x.SalesManCode).ToListAsync();
                var v = await db.SalesManViolates.Where(x => x.OrgId == t.OrgId && peers.Contains(x.SalesManCode))
                    .OrderByDescending(x => x.ViolateNumber).FirstOrDefaultAsync();
                if (v is not null && string.Equals(v.ViolateTypeId, "TT", StringComparison.OrdinalIgnoreCase)
                    && v.ViolateDateEnd is not null && v.ViolateDateEnd.Value.Date >= today)
                    return Results.BadRequest(new
                    {
                        error = "Mst_SalesMan_UpdateStatus_SalesManViolate",
                        check = new { SMCode = smCode, SMHyundaiCode = smHyundaiCode, v.ViolateTypeId, v.ViolateNumber, v.ViolateDateEnd }
                    });
            }

            var reason = (dto.SMReason ?? "").Trim();
            var desc = (dto.SMDesc ?? "").Trim();

            // đŸ”´ Nghá»‰ viá»‡c â‡’ BA trÆ°á»ng báº¯t buá»™c.
            if (flagActive == "0")
            {
                if (reason.Length == 0) return Results.BadRequest(new { error = "Mst_SalesMan_UpdateStatus_InvalidSMReason", check = new { SMCode = smCode } });
                if (desc.Length == 0) return Results.BadRequest(new { error = "Mst_SalesMan_UpdateStatus_InvalidSMDesc", check = new { SMCode = smCode } });
                if (dto.SMEndDate is null)
                    return Results.BadRequest(new { error = "Mst_SalesMan_UpdateStatus_SMEndDateNotNull", check = new { SMCode = smCode }, DESC = "Khi nhan vien nghi viec thi can phai nhap ngay ket thuc" });
            }

            var by = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var now = DateTime.Now;
            var flagActiveCur = sm.Status;                 // giĂ¡ trá»‹ CÅ¨, dĂ¹ng cho bÆ°á»›c ghi lá»‹ch sá»­

            // đŸ”´ GHI Lá»CH Sá»¬ TRÆ¯á»C KHI INACTIVE â€” chá»¥p giĂ¡ trá»‹ CÅ¨, chá»‰ khi THáº¬T Sá»° chuyá»ƒn "1" â†’ "0".
            var historyWritten = false;
            if (flagActive == "0" && flagActiveCur == "1")
            {
                db.SalesManHistoryInactives.Add(new SalesManHistoryInactive
                {
                    OrgId = t.OrgId,
                    SMCode = sm.SalesManCode, SMHyundaiCode = sm.SMHyundaiCode, DealerCode = sm.DealerCode,
                    SMStatus = sm.SMStatus, IdentityCardNo = sm.IdentityCardNo,
                    SMFlagActive = sm.Status, SMStartDate = sm.StartDate,
                    SMEndDate = dto.SMEndDate, SMReason = reason, SMDesc = desc,
                    InactiveDateTime = now, InactiveBy = by
                });
                historyWritten = true;
            }

            // `alColumnEffective` â€” bá»‘n cá»™t luĂ´n ghi.
            sm.Status = flagActive; sm.SMStatus = smStatus;
            sm.UpdateStatusDtime = now; sm.UpdateStatusBy = by;

            var resetOnRehire = false;
            if (flagActive == "0") { sm.SMReason = reason; sm.SMDesc = desc; sm.EndDate = dto.SMEndDate; }
            else if (smStatusCur == "0")
            {
                // đŸ”´ ÄI LĂ€M Láº I: XOĂ há»“ sÆ¡ nghá»‰ viá»‡c vá» null + Ä‘áº·t SMStartDate má»›i.
                sm.SMReason = null; sm.SMDesc = null; sm.EndDate = null;
                sm.StartDate = dto.SMStartDate ?? sm.StartDate;
                resetOnRehire = true;
            }
            else sm.EndDate = dto.SMEndDate;

            await db.SaveChangesAsync();

            return Results.Ok(new
            {
                smCode, smStatusBefore = smStatusCur, smStatus, flagActiveBefore = flagActiveCur, flagActive = sm.Status,
                historyWritten, resetOnRehire,
                sm.SMReason, sm.SMDesc, sm.StartDate, sm.EndDate, sm.UpdateStatusDtime, sm.UpdateStatusBy,
                twoAxisNote = "HAI TRUC TRANG THAI TACH BIET: SMStatus = trang thai NHAN SU (4 gia tri: 0 nghi viec | 1 chinh thuc | 2 thu viec | 3 cong tac vien); FlagActive = SUY RA, chi '1'/'0' (SMStatus=='0' => '0'). Client KHONG gui FlagActive (cung khuon #B99).",
                transitionNote = "MAY TRANG THAI CO HUONG: dang '1' (chinh thuc) thi CHI duoc ve '1' hoac '0' - KHONG lui ve thu viec/cong tac vien. Trang thai khac thi di dau cung duoc.",
                requiredOnQuitNote = "Khi chuyen sang NGHI VIEC: BA truong BAT BUOC - SMReason (_InvalidSMReason), SMDesc (_InvalidSMDesc), SMEndDate (_SMEndDateNotNull, sai dinh dang => _InvalidSMEndDate).",
                rehireResetNote = "Khi DI LAM LAI (FlagActive -> '1' VA trang thai CU la '0'): nguon XOA VE NULL SMReason/SMDesc/SMEndDate VA dat SMStartDate moi. Day la RESET HO SO NGHI VIEC, khong phai chi doi co. Port bo buoc xoa => nhan vien dang lam van mang ly do nghi cu.",
                startDateGuardNote = "SMStartDate phai LON HON ngay nghi viec gan nhat: 'select max(t.SMEndDate) from Mst_SalesManHistoryInactive t where t.SMHyundaiCode = @...' - do theo MA CA NHAN (nhu guard che tai #B99), khong phai SMCode. Nguon so bang string.CompareTo tren chuoi ngay 'yyyy-MM-dd' (dung thu tu vi dinh dang co dinh); <= 0 la CHAN.",
                historyNote = "GHI LICH SU TRUOC KHI INACTIVE - chi khi THAT SU chuyen Active -> Inactive (strFlagActive=='0' VA FlagActive HIEN TAI TRONG DB == '1'). Chup GIA TRI CU (dt_Mst_SalesManCur), khong phai gia tri vua gan.",
                effectiveColsNote = "alColumnEffective THAY DOI THEO NHANH: luon co FlagActive/SMStatus/UpdateStatusDtime/UpdateStatusBy; them SMReason/SMDesc khi nghi viec; them ca SMStartDate/SMEndDate khi di lam lai. Ghi CA _dbMain va _dbWH.",
                noSuffixNote = "Ten biz KHONG co hau to _NewYYYYMMDD (hiem, nhu #B77)."
            });
        }).RequireAuthorization();


        // ===== #5836 TĂŒM/Sá»¬A CHáº¾ TĂ€I VI PHáº M NVBH â€” `FrmMngSalesManViolateHTC` =====
        // Trace: menu sá»‘ng `FrmMain.cs:2619` â†’ `btnSearch_Click` â†’ `dealerService.HR_SalesManViolate_Get`
        // (`DealerService.cs:5539`, 11 tham sá»‘) â†’ WS `HR_SalesManViolate_Get01` â†’ biz `HR_SalesManViolate_Get01`
        // (`Biz.HTC.WH.cs:209910`, LIVE) â€” SQL ráº½ BA NHĂNH theo `ViolateTypeId`:
        //   Â· Rá»–NG: lá»c 7 tiĂªu chĂ­ thÆ°á»ng, UNION THĂM má»i dĂ²ng "VV" (vÄ©nh viá»…n) cá»§a CĂ™NG táº­p NVBH (SMHyundaiCode)
        //     khá»›p cĂ¡c tiĂªu chĂ­ Ä‘Ă³ â€” khĂ´ng tá»± lá»c theo ngĂ y/sá»‘ láº§n cho nhĂ¡nh VV gá»™p thĂªm nĂ y;
        //   Â· "TT" (táº¡m thá»i): lá»c thÆ°á»ng, KHĂ”NG union gĂ¬ thĂªm;
        //   Â· "VV": lá»c thÆ°á»ng, NHÆ¯NG bá»™ lá»c `DealerCode` bá»‹ XOĂ (bá» qua) trá»« khi NGÆ¯á»œI Gá»ŒI thuá»™c Ä‘áº¡i lĂ½ "HTC"
        //     (`drAbilityOfUser["DealerCode"] == "HTC"`).
        // `btnSave_Click` (sá»­a inline trĂªn lÆ°á»›i) â†’ `dealerService.HR_SalesManViolate_Update` â†’ biz cĂ¹ng tĂªn
        // (`Biz.HTC.WH.cs:210788`): guard `SMCode` tá»“n táº¡i+Active, `Mst_SalesMan` tá»“n táº¡i+Active, `ViolateDateStart`
        // báº¯t buá»™c, PHáº¢I lĂ  láº§n vi pháº¡m Gáº¦N NHáº¤T cá»§a NVBH (so theo `SMHyundaiCode`, khĂ´ng pháº£i `SMCode` â€” má»™t ngÆ°á»i
        // cĂ³ thá»ƒ Ä‘á»•i `SMCode` qua cĂ¡c Ä‘á»£t), rá»“i ráº½ theo `ViolateTypeId` cá»§a Báº¢N GHI ÄANG Sá»¬A (khĂ´ng pháº£i tham sá»‘
        // truyá»n vĂ o â€” khĂ´ng cho Ä‘á»•i loáº¡i vi pháº¡m qua route sá»­a):
        //   Â· "VV": Cáº¤M cĂ³ `ViolateDateEnd` ("Vá»›i loáº¡i vi pháº¡m VV khĂ´ng Ä‘Æ°á»£c sá»­a ngĂ y káº¿t thĂºc!");
        //   Â· khĂ¡c: `ViolateDateEnd` báº¯t buá»™c, PHáº¢I lá»›n hÆ¡n hĂ´m nay, vĂ  náº¿u Ä‘Ă¢y KHĂ”NG PHáº¢I láº§n vi pháº¡m Ä‘áº§u tiĂªn
        //     (`ViolateNumber != 1`) thĂ¬ `ViolateDateStart` PHáº¢I lá»›n hÆ¡n `ViolateDateEnd` cá»§a láº§n vi pháº¡m gáº§n nháº¥t
        //     TRÆ¯á»C ÄĂ“ cá»§a cĂ¹ng ngÆ°á»i (chuá»—i cháº¿ tĂ i khĂ´ng Ä‘Æ°á»£c chá»“ng láº¥n).
        // đŸ“Œ Sá»¬A GHI CHĂ CÅ¨ (round 62, ky thuat-10 WS-method-diff Create/Add): `btnCreate_Click` má»Ÿ
        //   `FrmCreateSalesManViolate` â€” ghi chĂº trÆ°á»›c Ä‘Ă¢y nĂ³i "CHÆ¯A port" lĂ  SAI/Lá»–I THá»œI, Ä‘Ă£ port Ä‘á»§ á»Ÿ
        //   `POST /api/smviolates` (dÆ°á»›i, dĂ²ng ~111781, 2 guard TT/VV + auto ViolateNumber khá»›p FrmCreateSalesManViolate
        //   dĂ²ng 249/275). #30088: `msmt_SMTypeName` (qua Mst_SalesManType theo DepartmentCode + SMType)
        //   vĂ  `mvt_ViolateTypeName` (qua Mst_ViolateType) Ä‘Ă£ Ä‘Æ°á»£c enrich Ä‘áº§y Ä‘á»§ 1:1 HR_SalesManViolate_Get01.
        app.MapGet("/api/salesmanviolates", async (AppDbContext db, ITenantContext t,
            string? smHyundaiCode, string? smName, string? identityCardNo, string? smPhoneNo, string? dealerCode,
            int? violateNumber, string? violateTypeId, DateTime? violateDateStart, DateTime? violateDateEnd,
            DateTime? violateDateEndFrom, DateTime? violateDateEndTo, string? callerDealerCode) =>
        {
            var all = await db.SalesManViolates.Where(v => v.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var smMap = (await db.SalesMen.Where(s => s.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(s => s.SalesManCode).ToDictionary(g => g.Key, g => g.First());
            var smTypes = await db.SalesManTypes.Where(s => s.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var vTypes = await db.MstViolateTypes.Where(x => x.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var vTypeMap = vTypes.GroupBy(x => x.ViolateTypeId ?? "").ToDictionary(g => g.Key, g => g.First().ViolateTypeName);

            string? ResolveSMTypeName(SalesManViolate v)
            {
                string? dept = null;
                string? smt = v.SMType;
                if (smMap.TryGetValue(v.SalesManCode, out var sm))
                {
                    dept = sm.DepartmentCode;
                    if (string.IsNullOrWhiteSpace(smt)) smt = sm.SalesType;
                }
                if (!string.IsNullOrWhiteSpace(dept) && !string.IsNullOrWhiteSpace(smt))
                {
                    var match = smTypes.FirstOrDefault(x => string.Equals(x.DepartmentCode, dept, StringComparison.OrdinalIgnoreCase) && string.Equals(x.SMType, smt, StringComparison.OrdinalIgnoreCase));
                    if (match != null) return match.SMTypeName;
                }
                if (!string.IsNullOrWhiteSpace(smt))
                {
                    var match = smTypes.FirstOrDefault(x => string.Equals(x.SMType, smt, StringComparison.OrdinalIgnoreCase));
                    if (match != null) return match.SMTypeName;
                }
                return null;
            }

            bool MatchCommon(SalesManViolate v, bool applyDealerCode)
            {
                if (!string.IsNullOrWhiteSpace(smHyundaiCode))
                {
                    if (!smMap.TryGetValue(v.SalesManCode, out var sm) || !string.Equals(sm.SMHyundaiCode, smHyundaiCode.Trim(), StringComparison.OrdinalIgnoreCase)) return false;
                }
                if (!string.IsNullOrWhiteSpace(smName) && !(v.SalesManName ?? "").Contains(smName.Trim(), StringComparison.OrdinalIgnoreCase)) return false;
                if (!string.IsNullOrWhiteSpace(identityCardNo) && v.IdentityCardNo != identityCardNo.Trim()) return false;
                if (!string.IsNullOrWhiteSpace(smPhoneNo) && v.PhoneNo != smPhoneNo.Trim()) return false;
                if (applyDealerCode && !string.IsNullOrWhiteSpace(dealerCode) && v.DealerCode != dealerCode.Trim()) return false;
                if (violateNumber.HasValue && v.ViolateNumber != violateNumber.Value) return false;
                if (violateDateStart.HasValue && (v.ViolateDateStart is null || v.ViolateDateStart.Value < violateDateStart.Value)) return false;
                if (violateDateEnd.HasValue && (v.ViolateDateEnd is null || v.ViolateDateEnd.Value > violateDateEnd.Value)) return false;
                if (violateDateEndFrom.HasValue && (v.ViolateDateEnd is null || v.ViolateDateEnd.Value < violateDateEndFrom.Value)) return false;
                if (violateDateEndTo.HasValue && (v.ViolateDateEnd is null || v.ViolateDateEnd.Value > violateDateEndTo.Value)) return false;
                return true;
            }

            var typeId = (violateTypeId ?? "").Trim();
            List<SalesManViolate> rows;
            if (typeId.Length == 0)
            {
                var final = all.Where(v => MatchCommon(v, applyDealerCode: true)).ToList();
                // Union thĂªm má»i dĂ²ng "VV" cá»§a cĂ¹ng táº­p NVBH (SMHyundaiCode) khá»›p 7 tiĂªu chĂ­ (khĂ´ng Ă¡p láº¡i ngĂ y/sá»‘ láº§n).
                var candidateHyundaiCodes = all.Where(v => MatchCommon(v, applyDealerCode: true))
                    .Select(v => smMap.TryGetValue(v.SalesManCode, out var sm) ? sm.SMHyundaiCode : null)
                    .Where(c => c != null).Distinct().ToHashSet();
                var vvUnion = all.Where(v => string.Equals(v.ViolateTypeId, "VV", StringComparison.OrdinalIgnoreCase)
                    && smMap.TryGetValue(v.SalesManCode, out var sm) && candidateHyundaiCodes.Contains(sm.SMHyundaiCode));
                rows = final.Concat(vvUnion).GroupBy(v => v.Id).Select(g => g.First()).ToList();
            }
            else if (string.Equals(typeId, "VV", StringComparison.OrdinalIgnoreCase))
            {
                // đŸ”´ Bá»™ lá»c DealerCode bá»‹ XOĂ trá»« khi ngÆ°á»i gá»i thuá»™c Ä‘áº¡i lĂ½ "HTC".
                var applyDealer = string.Equals((callerDealerCode ?? "").Trim(), "HTC", StringComparison.OrdinalIgnoreCase);
                rows = all.Where(v => string.Equals(v.ViolateTypeId, "VV", StringComparison.OrdinalIgnoreCase) && MatchCommon(v, applyDealerCode: applyDealer)).ToList();
            }
            else
            {
                rows = all.Where(v => string.Equals(v.ViolateTypeId, typeId, StringComparison.OrdinalIgnoreCase) && MatchCommon(v, applyDealerCode: true)).ToList();
            }

            var items = rows.OrderByDescending(v => v.Id).Take(500).Select(v => new
            {
                v.SalesManCode, v.SalesManName, v.DealerCode, v.ViolateTypeId, v.ViolateNumber,
                v.ViolateDateStart, v.ViolateDateEnd, v.IdentityCardNo, v.PhoneNo, v.SMType, v.SmDateOfBirth, v.Remark,
                SMHyundaiCode = smMap.TryGetValue(v.SalesManCode, out var sm2) ? sm2.SMHyundaiCode : null,
                SMStatus = smMap.TryGetValue(v.SalesManCode, out var sm3) ? sm3.SMStatus : null,
                msmt_SMTypeName = ResolveSMTypeName(v),
                mvt_ViolateTypeName = vTypeMap.TryGetValue(v.ViolateTypeId ?? "", out var vtName) ? vtName : null,
            }).ToList();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapGet("/api/mstviolatetypes", async (AppDbContext db, ITenantContext t) =>
        {
            var items = await db.MstViolateTypes.Where(x => x.OrgId == t.OrgId)
                .OrderBy(x => x.ViolateTypeId)
                .Select(x => new
                {
                    x.Id, x.ViolateTypeId, x.ViolateTypeName, x.Remark, x.FlagActive,
                    x.CreatedDate, x.CreatedBy, x.LogLUDateTime, x.LogLUBy
                }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapGet("/api/mstviolatetypes/{id}", async (string id, AppDbContext db, ITenantContext t) =>
        {
            var code = (id ?? "").Trim().ToUpperInvariant();
            var row = await db.MstViolateTypes.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.ViolateTypeId == code);
            if (row is null) return Results.NotFound(new { error = "ErrHTC.Mst_ViolateType_CheckDB_ViolateTypeNotFound", violateTypeId = code });
            return Results.Ok(new
            {
                row.Id, row.ViolateTypeId, row.ViolateTypeName, row.Remark, row.FlagActive,
                row.CreatedDate, row.CreatedBy, row.LogLUDateTime, row.LogLUBy
            });
        }).RequireAuthorization();


        app.MapPost("/api/mstviolatetypes", async (MstViolateTypeDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            if (string.IsNullOrWhiteSpace(dto.ViolateTypeId))
                return Results.BadRequest(new { error = "ErrHTC.MSG_WARNING_EMPTY_VALUE", message = "ViolateTypeId báº¯t buá»™c." });
            if (string.IsNullOrWhiteSpace(dto.ViolateTypeName))
                return Results.BadRequest(new { error = "ErrHTC.MSG_WARNING_EMPTY_VALUE", message = "ViolateTypeName báº¯t buá»™c." });

            var fa = string.IsNullOrWhiteSpace(dto.FlagActive) ? "1" : dto.FlagActive.Trim();
            if (fa is not ("0" or "1"))
                return Results.BadRequest(new { error = "ErrHTC.Mst_ViolateType_CheckDB_FlagActiveNotMatched", message = "FlagActive chá»‰ nháº­n 0/1." });

            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var id = dto.ViolateTypeId.Trim().ToUpperInvariant();
            var row = await db.MstViolateTypes.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.ViolateTypeId == id);
            var updated = row is not null;
            if (row is null)
            {
                row = new MstViolateType
                {
                    OrgId = t.OrgId,
                    ViolateTypeId = id,
                    CreatedDate = dto.CreatedDate ?? DateTime.Now,
                    CreatedBy = dto.CreatedBy ?? who
                };
                db.MstViolateTypes.Add(row);
            }
            row.ViolateTypeName = dto.ViolateTypeName.Trim();
            row.Remark = dto.Remark;
            row.FlagActive = fa;
            row.LogLUDateTime = DateTime.Now;
            row.LogLUBy = who;
            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                row.Id, row.ViolateTypeId, row.ViolateTypeName, row.Remark, row.FlagActive,
                row.CreatedDate, row.CreatedBy, row.LogLUDateTime, row.LogLUBy, updated, saved = true
            });
        }).RequireAuthorization();


        app.MapPost("/api/mstviolatetypes/{id}/toggle", async (string id, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var code = (id ?? "").Trim().ToUpperInvariant();
            var row = await db.MstViolateTypes.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.ViolateTypeId == code);
            if (row is null) return Results.NotFound(new { error = "ErrHTC.Mst_ViolateType_CheckDB_ViolateTypeNotFound", violateTypeId = code });
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            row.FlagActive = row.FlagActive == "1" ? "0" : "1";
            row.LogLUDateTime = DateTime.Now;
            row.LogLUBy = who;
            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                row.Id, row.ViolateTypeId, row.FlagActive,
                row.CreatedDate, row.CreatedBy, row.LogLUDateTime, row.LogLUBy
            });
        }).RequireAuthorization();


        // ===== #5854 Danh má»¥c VĂ™NG â€” `FrmMst_Zone` (2010.HTC/Admin/Product) =====
        // Trace: menu sá»‘ng `FrmMain.cs:1807` â†’ `LoadGridView` luĂ´n gá»i `Mst_Zone_Get()` KHĂ”NG tham sá»‘ (get-all)
        // â†’ biz cĂ¹ng tĂªn (LIVE). `ZoneCode`/`ZoneName` READ-ONLY trĂªn lÆ°á»›i (`OptionsColumn.AllowEdit = false`),
        // chá»‰ `FlagActive` sá»­a Ä‘Æ°á»£c â†’ `btnSave_Click` â†’ `Mst_Zone_Update(strZoneCode, strFlagActive)` â†’ biz
        // `BizHTC.MasterData.cs:4431` â†’ `Mst_Zone_UpdateX` (:4559, LIVE) â€” guard CHá»ˆ cáº§n tá»“n táº¡i (khĂ´ng lá»c
        // Active), ghi `FlagActive` + `LogLUDTime`/`LogLUBy` (tĂªn cá»™t nguá»“n viáº¿t Táº®T, khĂ´ng cĂ³ "ate").
        // Entity `MstZone` (#B89) ÄĂƒ CĂ“ Sáº´N (dĂ¹ng lĂ m báº£ng tra cá»©u cho `ZoneCode` á»Ÿ nÆ¡i khĂ¡c) nhÆ°ng CHÆ¯A cĂ³
        // route riĂªng cho chĂ­nh mĂ n quáº£n trá»‹ nĂ y â€” tĂ¡i sá»­ dá»¥ng, khĂ´ng táº¡o trĂ¹ng.
        app.MapGet("/api/mstzones", async (AppDbContext db, ITenantContext t, string? flagActive) =>
        {
            var q = db.MstZones.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(flagActive)) q = q.Where(x => x.FlagActive == flagActive.Trim());
            var items = await q.OrderBy(x => x.ZoneCode)
                .Select(x => new { x.Id, x.ZoneCode, x.ZoneName, x.FlagActive, x.CreatedDate, x.CreatedBy, x.LogLUDTime, x.LogLUBy }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapGet("/api/mstzones/{code}", async (string code, AppDbContext db, ITenantContext t) =>
        {
            var c = (code ?? "").Trim().ToUpperInvariant();
            var r = await db.MstZones.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.ZoneCode == c);
            if (r is null) return Results.NotFound(new { error = "ErrHTC.Mst_Zone_CheckDB_ZoneNotFound", zoneCode = c });
            return Results.Ok(new
            {
                r.Id, r.ZoneCode, r.ZoneName, r.FlagActive,
                r.CreatedDate, r.CreatedBy, r.LogLUDTime, r.LogLUBy
            });
        }).RequireAuthorization();


        app.MapPost("/api/mstzones", async (MstZoneDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var code = (dto.ZoneCode ?? "").Trim().ToUpperInvariant();
            if (code.Length == 0) return Results.BadRequest(new { error = "ErrHTC.MSG_WARNING_EMPTY_VALUE", message = "Cáº§n ZoneCode." });
            var fa = string.IsNullOrWhiteSpace(dto.FlagActive) ? "1" : dto.FlagActive.Trim();
            if (fa is not ("0" or "1")) return Results.BadRequest(new { error = "ErrHTC.Mst_Zone_CheckDB_FlagActiveNotMatched", message = "FlagActive chá»‰ nháº­n 0/1." });
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var row = await db.MstZones.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.ZoneCode == code);
            var updated = row is not null;
            if (row is null)
            {
                row = new MstZone
                {
                    OrgId = t.OrgId,
                    ZoneCode = code,
                    CreatedDate = dto.CreatedDate ?? DateTime.Now,
                    CreatedBy = dto.CreatedBy ?? who
                };
                db.MstZones.Add(row);
            }
            row.ZoneName = dto.ZoneName;
            row.FlagActive = fa;
            row.LogLUDTime = DateTime.Now;
            row.LogLUBy = who;
            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                row.Id, row.ZoneCode, row.ZoneName, row.FlagActive,
                row.CreatedDate, row.CreatedBy, row.LogLUDTime, row.LogLUBy, updated
            });
        }).RequireAuthorization();


        app.MapPost("/api/mstzones/{zoneCode}/toggle-active", async (string zoneCode, string? flagActive, AppDbContext db, ITenantContext t, string? partnerUserCode, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var code = (zoneCode ?? "").Trim().ToUpperInvariant();
            var row = await db.MstZones.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.ZoneCode == code);
            if (row is null) return Results.NotFound(new { error = "ErrHTC.Mst_Zone_CheckDB_ZoneNotFound", zoneCode = code });
            var who = partnerUserCode ?? user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            row.FlagActive = string.IsNullOrWhiteSpace(flagActive) ? (row.FlagActive == "1" ? "0" : "1") : flagActive.Trim();
            row.LogLUDTime = DateTime.Now; row.LogLUBy = who;
            await db.SaveChangesAsync();
            return Results.Ok(new { row.ZoneCode, row.FlagActive, row.CreatedDate, row.CreatedBy, row.LogLUDTime, row.LogLUBy });
        }).RequireAuthorization();


        app.MapPost("/api/mstzones/{zoneCode}/toggle", async (string zoneCode, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var code = (zoneCode ?? "").Trim().ToUpperInvariant();
            var row = await db.MstZones.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.ZoneCode == code);
            if (row is null) return Results.NotFound(new { error = "ErrHTC.Mst_Zone_CheckDB_ZoneNotFound", zoneCode = code });
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            row.FlagActive = row.FlagActive == "1" ? "0" : "1";
            row.LogLUDTime = DateTime.Now; row.LogLUBy = who;
            await db.SaveChangesAsync();
            return Results.Ok(new { row.ZoneCode, row.FlagActive, row.CreatedDate, row.CreatedBy, row.LogLUDTime, row.LogLUBy });
        }).RequireAuthorization();


        // ===== #5842 Danh má»¥c LOáº I CHI PHĂ â€” `FrmMst_QuanLyLoaiChiPhi` (2010.HTC/Admin/Product) =====
        // Trace: menu sá»‘ng `FrmMain.cs:1584` â†’ náº¡p qua `BaseService.GetMasterDataTable(TBL_COST_TYPE =
        // "Mst_CostType")` â†’ WS `CommonGetMasterData` (`WSHTC.asmx.cs:441`, dispatch LIVE tá»›i
        // `_biz.CommonGetMasterData_New20181115`, `BizHTC.Common.cs:2317`) â€” `select * from Mst_CostType` sau
        // khi qua whitelist `myCommon_GetSupportedTable_GetData` (dĂ²ng 803: `Mst_CostType` CĂ“ trong danh sĂ¡ch).
        // MĂ n CHá»ˆ Äá»ŒC (`gridView1.OptionsBehavior.Editable = false`, khĂ´ng nĂºt lÆ°u nĂ o) â€” khĂ´ng bá»‹a route ghi.
        app.MapGet("/api/mstcosttypes", async (AppDbContext db, ITenantContext t, string? flagActive) =>
        {
            var q = db.MstCostTypes.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(flagActive)) q = q.Where(x => x.FlagActive == flagActive.Trim());
            var items = await q.OrderBy(x => x.CostTypeCode)
                .Select(x => new
                {
                    x.Id, x.CostTypeCode, x.CostTypeName, x.FlagActive,
                    x.CreatedDate, x.CreatedBy, x.LogLUDateTime, x.LogLUBy
                }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapGet("/api/mstcosttypes/{code}", async (string code, AppDbContext db, ITenantContext t) =>
        {
            var c = (code ?? "").Trim().ToUpperInvariant();
            var row = await db.MstCostTypes.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.CostTypeCode == c);
            if (row is null) return Results.NotFound(new { error = "ErrHTC.CommonAppData_MstCostTypeNotFound", costTypeCode = c });
            return Results.Ok(new
            {
                row.Id, row.CostTypeCode, row.CostTypeName, row.FlagActive,
                row.CreatedDate, row.CreatedBy, row.LogLUDateTime, row.LogLUBy
            });
        }).RequireAuthorization();


        app.MapPost("/api/mstcosttypes", async (MstCostTypeDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            if (string.IsNullOrWhiteSpace(dto.CostTypeCode))
                return Results.BadRequest(new { error = "ErrHTC.MSG_WARNING_EMPTY_VALUE", message = "CostTypeCode báº¯t buá»™c." });
            if (string.IsNullOrWhiteSpace(dto.CostTypeName))
                return Results.BadRequest(new { error = "ErrHTC.MSG_WARNING_EMPTY_VALUE", message = "CostTypeName báº¯t buá»™c." });

            var fa = string.IsNullOrWhiteSpace(dto.FlagActive) ? "1" : dto.FlagActive.Trim();
            if (fa is not ("0" or "1"))
                return Results.BadRequest(new { error = "ErrHTC.CommonAppData_InvalidFlagActiveMstCostTypeNotMatch", message = "FlagActive chá»‰ nháº­n 0/1." });

            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var code = dto.CostTypeCode.Trim().ToUpperInvariant();
            var row = await db.MstCostTypes.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.CostTypeCode == code);
            var updated = row is not null;
            if (row is null)
            {
                row = new MstCostType
                {
                    OrgId = t.OrgId,
                    CostTypeCode = code,
                    CreatedDate = dto.CreatedDate ?? DateTime.Now,
                    CreatedBy = dto.CreatedBy ?? who
                };
                db.MstCostTypes.Add(row);
            }
            row.CostTypeName = dto.CostTypeName.Trim();
            row.FlagActive = fa;
            row.LogLUDateTime = DateTime.Now;
            row.LogLUBy = who;
            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                row.Id, row.CostTypeCode, row.CostTypeName, row.FlagActive,
                row.CreatedDate, row.CreatedBy, row.LogLUDateTime, row.LogLUBy, updated, saved = true
            });
        }).RequireAuthorization();


        app.MapPost("/api/mstcosttypes/{code}/toggle", async (string code, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var c = (code ?? "").Trim().ToUpperInvariant();
            var row = await db.MstCostTypes.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.CostTypeCode == c);
            if (row is null) return Results.NotFound(new { error = "ErrHTC.CommonAppData_MstCostTypeNotFound", costTypeCode = c });
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            row.FlagActive = row.FlagActive == "1" ? "0" : "1";
            row.LogLUDateTime = DateTime.Now;
            row.LogLUBy = who;
            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                row.Id, row.CostTypeCode, row.FlagActive,
                row.CreatedDate, row.CreatedBy, row.LogLUDateTime, row.LogLUBy
            });
        }).RequireAuthorization();


        app.MapPost("/api/salesmanviolates/{smCode}/{violateNumber}/update", async (
            string smCode, int violateNumber, SalesManViolateUpdateDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var code = smCode.Trim().ToUpperInvariant();
            var v = await db.SalesManViolates.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.SalesManCode == code && x.ViolateNumber == violateNumber);
            if (v is null) return Results.NotFound(new { error = "HR_SalesManViolate_CheckDB_NotExist", smCode = code, violateNumber });
            var sm = await db.SalesMen.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.SalesManCode == code && x.Status == "1");
            if (sm is null) return Results.BadRequest(new { error = "Mst_SalesMan_CheckDB_NotExistOrInactive", smCode = code });
            if (dto.ViolateDateStart is null) return Results.BadRequest(new { error = "HR_SalesManViolate_Update_ViolateDateStartNotNull" });

            // đŸ”´ Pháº£i lĂ  láº§n vi pháº¡m Gáº¦N NHáº¤T cá»§a NVBH â€” so theo SMHyundaiCode (má»™t ngÆ°á»i cĂ³ thá»ƒ Ä‘á»•i SMCode).
            var smHyundaiCode = sm.SMHyundaiCode ?? "";
            if (smHyundaiCode.Length > 0)
            {
                var peerCodes = await db.SalesMen.Where(x => x.OrgId == t.OrgId && x.SMHyundaiCode == smHyundaiCode).Select(x => x.SalesManCode).ToListAsync();
                var maxViolateNumber = await db.SalesManViolates.Where(x => x.OrgId == t.OrgId && peerCodes.Contains(x.SalesManCode)).MaxAsync(x => (int?)x.ViolateNumber) ?? 0;
                if (violateNumber != maxViolateNumber)
                    return Results.BadRequest(new { error = "HR_SalesManViolate_Update_ViolateNumberNotMatch", violateNumber, maxViolateNumber, desc = "Vi pháº¡m nĂ y khĂ´ng pháº£i lĂ  vi pháº¡m gáº§n nháº¥t!" });
            }

            var now = DateTime.Now;
            if (string.Equals(v.ViolateTypeId, "VV", StringComparison.OrdinalIgnoreCase))
            {
                if (dto.ViolateDateEnd is not null)
                    return Results.BadRequest(new { error = "HR_SalesManViolate_Update_ViolateDateEndNotNull", desc = "Vá»›i loáº¡i vi pháº¡m VV khĂ´ng Ä‘Æ°á»£c sá»­a ngĂ y káº¿t thĂºc!" });
            }
            else
            {
                if (dto.ViolateDateEnd is null)
                    return Results.BadRequest(new { error = "HR_SalesManViolate_Update_ViolateDateEndNotNull", desc = "NgĂ y káº¿t thĂºc khĂ´ng Ä‘Æ°á»£c trá»‘ng!" });
                if (dto.ViolateDateEnd.Value <= now)
                    return Results.BadRequest(new { error = "HR_SalesManViolate_Update_ViolateDateEndSmallThanToDay", desc = "NgĂ y káº¿t thĂºc cháº¿ tĂ i pháº£i lá»›n hÆ¡n ngĂ y hĂ´m nay!" });
                if (violateNumber != 1 && smHyundaiCode.Length > 0)
                {
                    var peerCodes = await db.SalesMen.Where(x => x.OrgId == t.OrgId && x.SMHyundaiCode == smHyundaiCode).Select(x => x.SalesManCode).ToListAsync();
                    var lastEnd = await db.SalesManViolates.Where(x => x.OrgId == t.OrgId && peerCodes.Contains(x.SalesManCode) && x.ViolateNumber != violateNumber)
                        .OrderByDescending(x => x.ViolateNumber).Select(x => x.ViolateDateEnd).FirstOrDefaultAsync();
                    if (lastEnd is not null && dto.ViolateDateStart.Value <= lastEnd.Value)
                        return Results.BadRequest(new { error = "HR_SalesManViolate_Update_ViolateDateStartSmallThanViolateDateEnd_Last", desc = "NgĂ y báº¯t Ä‘áº§u pháº£i lá»›n hÆ¡n ngĂ y káº¿t thĂºc vi pháº¡m cháº¿ tĂ i gáº§n nháº¥t!", lastEnd });
                }
            }

            v.ViolateDateStart = dto.ViolateDateStart.Value;
            v.ViolateDateEnd = dto.ViolateDateEnd;
            v.Remark = dto.Remark;
            v.LogLUDateTime = now; v.LogLUBy = user.Identity?.Name ?? "system";
            await db.SaveChangesAsync();
            return Results.Ok(new { v.SalesManCode, v.ViolateNumber, v.ViolateDateStart, v.ViolateDateEnd, v.Remark });
        }).RequireAuthorization();


        app.MapPost("/api/zones/{code}/toggle", async (
            string code, MstZoneToggleDto dto, AppDbContext db, ITenantContext t,
            System.Security.Claims.ClaimsPrincipal user) =>
        {
            var zoneCode = (code ?? "").Trim();
            // `Mst_Zone_CheckDB(â€¦, Flag.Yes, "", â€¦)` â€” pháº£i Tá»’N Táº I; KHĂ”NG kiá»ƒm Ä‘ang báº­t/táº¯t.
            var z = await db.MstZones.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.ZoneCode == zoneCode);
            if (z is null)
                return Results.NotFound(new { error = "Mst_Zone_NotExist", check = new { ZoneCode = zoneCode } });

            var flag = (dto.FlagActive ?? "").Trim();
            if (flag != "0" && flag != "1")
                return Results.BadRequest(new { error = "Mst_Zone_Update_InvalidFlagActive", check = new { FlagActive = flag } });

            var before = z.FlagActive;
            // `zzB_Update_Mst_Zone_ClauseSet_zzE` â€” ÄĂNG BA cá»™t, khĂ´ng hÆ¡n.
            z.FlagActive = flag;
            z.LogLUDTime = DateTime.Now;
            z.LogLUBy = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            await db.SaveChangesAsync();

            return Results.Ok(new
            {
                zoneCode, flagActiveBefore = before, flagActive = z.FlagActive,
                z.LogLUDTime, z.LogLUBy,
                scopeNote = "Mst_Zone_Update CHI doi duoc FlagActive: menh de set cua nguon chi co LogLUDTime, LogLUBy, FlagActive (:4657-4660). KHONG sua duoc ZoneName va KHONG co duong THEM/XOA vung qua WS nay => endpoint la TOGGLE, khong phai upsert.",
                checkDbNote = "Mst_Zone_CheckDB(..., TConst.Flag.Yes, \"\", ...) - vung PHAI TON TAI nhung tham so strFlagActiveListToCheck truyen CHUOI RONG => CO Y KHONG kiem dang bat hay tat (neu khong thi khong bao gio bat lai duoc vung da tat).",
                twoDbNote = "Nguon ghi CA _dbMain va _dbWH (hai lan MyBuildDBDT_Common + cung mot cau update)."
            });
        }).RequireAuthorization();


        // #4901 â€” ÄĂƒ XOĂ "/api/caractualprices*" (CarActualPrice, báº£ng tá»± táº¡o CarId+UnitPriceActual, KHĂ”NG guard
        // PaymentStatus/vai trĂ² Sales): trĂ¹ng nghiá»‡p vá»¥ vá»›i "/api/cars/{carId}/update01" (CarVinMaster, ~dĂ²ng 38787)
        // â€” báº£n ÄĂ“ má»›i port Ä‘á»§ guard tháº­t cá»§a CarCarUpdate01_New20181119 (PaymentStatus='P', 3 guard tá»“n táº¡i khi
        // IsUserFromSales='1'). CĂ¹ng máº«u hĂ¬nh "2 nguá»“n sá»± tháº­t" nhÆ° ForeignContract (#4301). wwwroot/updatecar.html
        // Ä‘Ă£ trá» láº¡i /api/cars/{carId}/update01 + GET /api/cars/prices.

        // ===== Lá»‡nh Ä‘áº·t xe tá»« nhĂ  mĂ¡y (POCommand â€” port 1:1 FrmNewHMCOrder/FrmMngHMCOrder, DMSales.Foton) =====
        // #5784: them poCmdCode (o nhap LIKE %...%) + orderMonthFrom/orderMonthTo (loc khoang, nguon
        // FrmMngHMCOrder dung >=/<= tren OrderMonth chu khong chi mot thang) â€” FrmMngHMCOrder.btnSearch_Click
        // -> SalesService.SearchPOCommand(poCmdCode, orderMonthFrom, orderMonthTo, dataWH). Giu `month` (khop
        // dung 1 thang) de tuong thich nguoc; OrderMonth dang "YYYYMM" (khong dau gach) nen so chuoi = so
        // thoi gian (dung quy uoc dateGroupingUsesIso da dung noi khac).
        // #127 #Round127 POCommands audit
        app.MapGet("/api/pocommands", async (AppDbContext db, ITenantContext t, string? status, string? month,
            string? flagActive, string? poCmdCode, string? orderMonthFrom, string? orderMonthTo) =>
        {
            var q = db.POCommands.Where(o => o.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(status)) q = q.Where(o => o.Status == status);
            if (!string.IsNullOrWhiteSpace(month)) q = q.Where(o => o.OrderMonth == month);
            if (!string.IsNullOrWhiteSpace(poCmdCode)) q = q.Where(o => o.PoCmdCode.Contains(poCmdCode!.Trim().ToUpperInvariant()));
            if (!string.IsNullOrWhiteSpace(orderMonthFrom)) q = q.Where(o => o.OrderMonth.CompareTo(orderMonthFrom!.Trim()) >= 0);
            if (!string.IsNullOrWhiteSpace(orderMonthTo)) q = q.Where(o => o.OrderMonth.CompareTo(orderMonthTo!.Trim()) <= 0);
            // Nguá»“n lá»c theo cá» FlagActive (khĂ´ng cĂ³ tráº¡ng thĂ¡i); giá»¯ tham sá»‘ `status` cho tÆ°Æ¡ng thĂ­ch cÅ©.
            if (!string.IsNullOrWhiteSpace(flagActive)) q = q.Where(o => o.FlagActive == flagActive);
            var items = await q.OrderByDescending(o => o.Id).Take(500).Select(o => new
            {
                o.PoCmdCode, o.OrderMonth, o.ProductionMonth, o.ExpectedMonth, o.FlagActive, o.CreatedBy, o.CreatedAt,
                o.CreatedDate, o.LogLUDateTime, o.LogLUBy,   // #127 #Round127 Â§12
                lines = db.POCommandLines.Count(l => l.OrgId == t.OrgId && l.PoCmdId == o.Id),
                totalQty = db.POCommandLines.Where(l => l.OrgId == t.OrgId && l.PoCmdId == o.Id).Sum(l => (int?)l.Quantity) ?? 0
            }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        // #127 #Round127 POCommands create
        app.MapPost("/api/pocommands", async (POCommandDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            // ===== #173 port TRá»ŒN `OrderPOCommandCreate_New20181119` (DataWH/Biz.HTC.WH.cs:28295, csproj 272) =====
            // BÆ¯á»C 3B: hĂ m báº¯t Ä‘áº§u **cĂ¹ng dĂ²ng 28295 á»Ÿ Cáº¢ HAI mĂ¡y**, vĂ¹ng 266 dĂ²ng md5 `076e3384` KHá»P.
            // TWIN: WS 32-bit (`App_Code/WSHTC.cs:5377`) vĂ  64-bit (`WSHTC.asmx.cs:7286`) gá»i **cĂ¹ng** báº£n.
            // â ï¸ LÆ°á»£t trÆ°á»›c grep `_biz.Ord_POCommand` ra má»—i `_Get`/`_GetWH` rá»“i tÆ°á»Ÿng cá»¥m chá»‰ cĂ³ Ä‘á»c â€”
            //    tĂªn lá»‡nh tháº­t lĂ  `OrderPOCommandCreate` (KHĂ”NG cĂ³ tiá»n tá»‘ `Ord_`). Láº¡i Ä‘Ăºng lá»›p "grep sai tĂªn".
            //
            // đŸ”´ Bá»N sai chiá»u cá»§a port cÅ©, sá»­a háº¿t trong lÆ°á»£t nĂ y:
            //   1. **Sá»‘ lá»‡nh do NGÆ¯á»œI DĂ™NG nháº­p** (`strPOCommandCode`), guard `Length >= TConst.HTCConst.MinLengthCode` (=5).
            //      Port cÅ© tá»± sinh `"POC"+timestamp` â‡’ mĂ£ khĂ´ng khá»›p há»‡ nguá»“n (cĂ¹ng lá»—i Ä‘Ă£ gáº·p á»Ÿ phiáº¿u Ä‘iá»u chá»‰nh).
            //   2. **Ba cá»™t thĂ¡ng do SERVER Tá»° TĂNH**, khĂ´ng láº¥y input:
            //      `OrderMonth` = thĂ¡ng hiá»‡n táº¡i Â· `ProductionMonth` = +1 thĂ¡ng Â· `ExpectedMonth` = +2 thĂ¡ng.
            //   3. **`ModelCode` SUY RA tá»« `SpecCode`** qua `myCommon_CheckSpecCode` (`dr["ModelCode"] = dt_Mst_CarSpec...`),
            //      KHĂ”NG láº¥y tá»« input; vĂ  cáº·p modelâ€“mĂ u pháº£i khá»›p master (`myCommon_CheckMatchingModelAndColor`).
            //   4. Nguá»“n chá»‰ cháº·n `Quantity < 0` â‡’ **dĂ²ng sá»‘ lÆ°á»£ng 0 lĂ  Há»¢P Lá»†**. Port cÅ© lá»c `Quantity > 0`,
            //      tá»©c Ă¢m tháº§m **vá»©t bá»** cĂ¡c dĂ²ng Ä‘áº·t 0 xe â€” sai dá»¯ liá»‡u, khĂ´ng sai build.
            var code = (dto.PoCmdCode ?? "").Trim().ToUpperInvariant();
            if (code.Length < 5)
                return Results.BadRequest(new { error = "OrderPOCommandCreate_InvalidPOCommandCode" });
            if (await db.POCommands.AnyAsync(x => x.OrgId == t.OrgId && x.PoCmdCode == code))
                return Results.BadRequest(new { error = "CommonAppData_OrdPOCommandCodeFound" });

            // `TableDetailBeBlank`
            var lines = (dto.Lines ?? new()).Where(l => !string.IsNullOrWhiteSpace(l.SpecCode)).ToList();
            if (lines.Count == 0) return Results.BadRequest(new { error = "OrderPOCommandCreate_TableDetailBeBlank" });

            var now = DateTime.Now;
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            // #B34 StandardizeMonth (Utils.cs:382-389) tra "yyyy-MM-01", KHONG phai "yyyyMM".
            var orderMonth = now.ToString("yyyy-MM") + "-01";
            var productionMonth = now.AddMonths(1).ToString("yyyy-MM") + "-01";
            var expectedMonth = now.AddMonths(2).ToString("yyyy-MM") + "-01";

            // QuĂ©t tá»«ng dĂ²ng: khoĂ¡ trĂ¹ng Â· sá»‘ lÆ°á»£ng Â· spec Â· cáº·p modelâ€“mĂ u.
            var seen = new HashSet<string>();
            var built = new List<POCommandLine>();
            foreach (var l in lines)
            {
                var spec = l.SpecCode!.Trim().ToUpperInvariant();
                var color = (l.ColorCode ?? "").Trim().ToUpperInvariant();
                var lcTemp = (l.LCTemp ?? "").Trim().ToUpperInvariant();

                // `InvalidDetailQuantity`: nguá»“n cháº·n Ă‚M, cho phĂ©p 0.
                if (l.Quantity < 0)
                    return Results.BadRequest(new { error = "OrderPOCommandCreate_InvalidDetailQuantity", specCode = spec });

                // `myCommon_CheckSpecCode(..., Flag.Active)` â‡’ láº¥y ModelCode Tá»ª MASTER.
                var sp = await db.CarSpecs.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.SpecCode == spec && x.FlagActive == "1");
                if (sp is null) return Results.BadRequest(new { error = "CommonAppData_SpecCodeNotFound", specCode = spec });
                var model = sp.ModelCode;

                // `myCommon_CheckMatchingModelAndColor` â€” cáº·p modelâ€“mĂ u pháº£i cĂ³ trong master mĂ u.
                if (color.Length > 0)
                {
                    var okColor = await db.MstCarColors.AnyAsync(x => x.OrgId == t.OrgId && x.ModelCode == model && x.ColorCode == color && x.FlagActive == "1");
                    if (!okColor) return Results.BadRequest(new { error = "CommonAppData_ColorCodeNotFound", specCode = spec, colorCode = color });
                }

                // `DuplicateKeyDetail` â€” khoĂ¡ NÄ‚M pháº§n cá»§a nguá»“n: |POCommandCode||LCTemp||SpecCode||ModelCode||ColorCode|
                var key = $"|{code}||{lcTemp}||{spec}||{model}||{color}|";
                if (!seen.Add(key))
                    return Results.BadRequest(new { error = "OrderPOCommandCreate_DuplicateKeyDetail", key });

                built.Add(new POCommandLine
                {
                    OrgId = t.OrgId, SpecCode = spec, SpecDesc = sp.SpecDesc,
                    ModelCode = model,          // suy ra tá»« master, KHĂ”NG láº¥y input
                    ColorCode = color, PortCode = l.PortCode, PlantCode = l.PlantCode,
                    LCTemp = lcTemp, Quantity = l.Quantity,
                    LogLUDateTime = l.LogLUDateTime ?? now, LogLUBy = l.LogLUBy ?? who   // #127 #Round127 Â§12
                });
            }

            var o = new POCommand
            {
                OrgId = t.OrgId, PoCmdCode = code,
                OrderMonth = orderMonth, ProductionMonth = productionMonth, ExpectedMonth = expectedMonth,
                CreatedBy = who,
                CreatedAt = now,
                CreatedDate = dto.CreatedDate ?? now, LogLUDateTime = dto.LogLUDateTime ?? now, LogLUBy = dto.LogLUBy ?? who,   // #127 #Round127 Â§12
                FlagActive = "1", Status = "Draft",
            };
            db.POCommands.Add(o); await db.SaveChangesAsync();
            foreach (var b in built) { b.PoCmdId = o.Id; db.POCommandLines.Add(b); }
            await db.SaveChangesAsync();
            return Results.Ok(new { o.PoCmdCode, o.OrderMonth, o.ProductionMonth, o.ExpectedMonth, o.CreatedBy, o.FlagActive,
                o.CreatedAt, o.CreatedDate, o.LogLUDateTime, o.LogLUBy,   // #127 #Round127 Â§12
                lines = built.Count, totalQty = built.Sum(l => l.Quantity) });
        }).RequireAuthorization();


        // #127 #Round127 POCommands lines
        app.MapGet("/api/pocommands/{no}/lines", async (string no, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim().ToUpperInvariant();
            var o = await db.POCommands.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.PoCmdCode == no);
            if (o is null) return Results.NotFound(new { error = "CommonAppData_OrdPOCommandCodeNotFound", no });
            var lines = await db.POCommandLines.Where(l => l.OrgId == t.OrgId && l.PoCmdId == o.Id)
                .Select(l => new { l.SpecCode, l.SpecDesc, l.ModelCode, l.ColorCode, l.PortCode, l.PlantCode, l.LCTemp, l.Quantity, l.LogLUDateTime, l.LogLUBy }).ToListAsync();
            return Results.Ok(new { o.PoCmdCode, o.OrderMonth, o.ProductionMonth, o.ExpectedMonth, o.FlagActive, o.CreatedBy, o.CreatedAt, o.CreatedDate, o.LogLUDateTime, o.LogLUBy, count = lines.Count, lines, totalQty = lines.Sum(x => x.Quantity) });   // #127 #Round127 Â§12
        }).RequireAuthorization();


        // â ï¸ ÄĂƒ Bá» `/send`: nguá»“n KHĂ”NG cĂ³ bÆ°á»›c "gá»­i hĂ£ng" â€” `Ord_POCommand` khĂ´ng cĂ³ cá»™t tráº¡ng thĂ¡i nĂ o.
        // đŸ”´ HUá»¶ Lá»†NH â€” `OrderPOCommandCancel_New20181119` (Biz.HTC.WH.cs:28555-28640): guard
        // `myOrder_CheckPOCommand(..., Flag.Active)` rá»“i gĂ¡n `FlagActive = Flag.Inactive` ("0").
        // ÄĂ¢y lĂ  **hĂ nh Ä‘á»™ng Ä‘á»•i tráº¡ng thĂ¡i DUY NHáº¤T** cá»§a cá»¥m nĂ y.
        // #127 #Round127 POCommands cancel
        app.MapPost("/api/pocommands/{no}/cancel", async (string no, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            no = no.Trim().ToUpperInvariant();
            var o = await db.POCommands.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.PoCmdCode == no);
            if (o is null) return Results.NotFound(new { error = "CommonAppData_OrdPOCommandCodeNotFound", no });
            if (o.FlagActive != "1") return Results.BadRequest(new { error = "CommonAppData_OrdPOCommandStatusNotMatched" });
            o.FlagActive = "0";
            o.LogLUDateTime = DateTime.Now;
            o.LogLUBy = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            await db.SaveChangesAsync();
            return Results.Ok(new { o.PoCmdCode, o.FlagActive, o.LogLUDateTime, o.LogLUBy });
        }).RequireAuthorization();


        // ===== HĂ³a Ä‘Æ¡n dá»‹ch vá»¥ (Ser_Invoice â€” port 1:1 FrmInvoice) =====
        app.MapGet("/api/serviceinvoices", async (AppDbContext db, ITenantContext t, string? status, string? ro) =>
        {
            var q = db.ServiceInvoices.Where(i => i.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(status)) q = q.Where(i => i.Status == status);
            if (!string.IsNullOrWhiteSpace(ro)) q = q.Where(i => i.RONo.Contains(ro.ToUpper()));
            var items = await q.OrderByDescending(i => i.Id).Take(500).Select(i => new
            {
                i.InvoiceNo, i.RONo, i.SubTotal, i.VatPercent, i.VatAmount, i.DiscountAmount, i.TotalAmount, i.PaymentType, i.Status, i.PaidAt,
                // GAP Ä‘Ă£ vĂ¡: 6 cá»™t tiá»n/Ä‘iá»ƒm trÆ°á»›c Ä‘Ă¢y khĂ´ng Ä‘Æ°á»£c tráº£ vá»
                i.AmountFromMC, i.AmountDiscountOther, i.TotalBeforeTax, i.TotalAfterTax, i.PointTotal, i.CardTypeExpect, i.CreatedAt   // #1258 Â§12
            }).ToListAsync();
            return Results.Ok(new { count = items.Count, totalRevenue = items.Where(x => x.Status == "Paid").Sum(x => x.TotalAmount), items });
        }).RequireAuthorization();


        // Láº­p hĂ³a Ä‘Æ¡n tá»« RO: kĂ©o Î£ tiá»n cĂ´ng + Î£ (SLĂ—Ä‘Æ¡n giĂ¡ PT), Ă¡p VAT + chiáº¿t kháº¥u
        app.MapPost("/api/serviceinvoices", async (ServiceInvoiceDto dto, AppDbContext db, ITenantContext t) =>
        {
            if (string.IsNullOrWhiteSpace(dto.RONo)) return Results.BadRequest(new { error = "Cáº§n RONo." });
            var roNo = dto.RONo.Trim().ToUpperInvariant();
            var ro = await db.RepairOrders.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.RONo == roNo);
            if (ro is null) return Results.NotFound(new { error = $"KhĂ´ng tĂ¬m tháº¥y RO {roNo}." });
            if (ro.Status is "HRO" or "INGA") return Results.BadRequest(new { error = "RO chÆ°a sá»­a xong, chÆ°a láº­p hĂ³a Ä‘Æ¡n Ä‘Æ°á»£c." });   // #376 mĂ£ Ser_RO_Stage
            if (await db.ServiceInvoices.AnyAsync(x => x.OrgId == t.OrgId && x.RONo == roNo && x.Status == "Paid"))
                return Results.BadRequest(new { error = "RO Ä‘Ă£ cĂ³ hĂ³a Ä‘Æ¡n thanh toĂ¡n." });
            var svcTotal = await db.RoServiceItems.Where(s => s.OrgId == t.OrgId && s.RoId == ro.Id).SumAsync(s => (decimal?)s.Amount) ?? 0;
            var partTotal = await db.RoPartItems.Where(p => p.OrgId == t.OrgId && p.RoId == ro.Id).SumAsync(p => (decimal?)(p.NeedQty * p.UnitPrice)) ?? 0;
            var subTotal = svcTotal + partTotal;
            var vatPercent = dto.VatPercent < 0 ? 0 : dto.VatPercent;
            var discount = dto.DiscountAmount < 0 ? 0 : dto.DiscountAmount;

            // GAP Ä‘Ă£ vĂ¡ â€” luáº­t txtAmountDiscountOther_EditValueChanging cá»§a FrmInvoice:
            // "chiáº¿t kháº¥u khĂ¡c" pháº£i lĂ  Sá» NGUYĂN >= 0, form gá»‘c CHáº¶N NHáº¬P (e.Cancel) náº¿u vi pháº¡m.
            // API khĂ´ng cĂ³ sá»± kiá»‡n gĂµ nĂªn pháº£i kiá»ƒm á»Ÿ server, náº¿u khĂ´ng sáº½ lá»t sá»‘ láº»/sá»‘ Ă¢m.
            var amountDiscountOther = dto.AmountDiscountOther;
            if (amountDiscountOther < 0 || amountDiscountOther != Math.Floor(amountDiscountOther))
                return Results.BadRequest(new { error = "Chiáº¿t kháº¥u khĂ¡c pháº£i lĂ  sá»‘ nguyĂªn dÆ°Æ¡ng(>=0)!" });

            // Chiáº¿t kháº¥u tá»« hĂ£ng (AmountFromMC) â€” nguá»“n tĂ¡ch RIĂNG vá»›i chiáº¿t kháº¥u khĂ¡c Ä‘á»ƒ cĂ²n Ä‘á»‘i soĂ¡t.
            var amountFromMC = dto.AmountFromMC < 0 ? 0 : dto.AmountFromMC;

            var vatAmount = Math.Round(subTotal * vatPercent / 100m, 0);
            var totalBeforeTax = subTotal;
            var totalAfterTax = subTotal + vatAmount;
            // Tá»•ng pháº£i tráº£ = sau thuáº¿ âˆ’ (chiáº¿t kháº¥u chung + chiáº¿t kháº¥u hĂ£ng + chiáº¿t kháº¥u khĂ¡c)
            var total = totalAfterTax - discount - amountFromMC - amountDiscountOther;
            if (total < 0) total = 0;

            var no = "INV" + DateTime.Now.ToString("yyMMddHHmmss");
            var inv = new ServiceInvoice
            {
                OrgId = t.OrgId, InvoiceNo = no, RONo = roNo, SubTotal = subTotal, VatPercent = vatPercent, VatAmount = vatAmount,
                DiscountAmount = discount, TotalAmount = total, PaymentType = dto.PaymentType, Status = "Draft",
                // GAP Ä‘Ă£ vĂ¡: 6 cá»™t tiá»n/Ä‘iá»ƒm cá»§a FrmInvoice
                AmountFromMC = amountFromMC, AmountDiscountOther = amountDiscountOther,
                TotalBeforeTax = totalBeforeTax, TotalAfterTax = totalAfterTax,
                PointTotal = dto.PointTotal < 0 ? 0 : dto.PointTotal, CardTypeExpect = dto.CardTypeExpect
            };
            db.ServiceInvoices.Add(inv); await db.SaveChangesAsync();
            return Results.Ok(new
            {
                inv.InvoiceNo, inv.RONo, inv.SubTotal, inv.VatAmount, inv.DiscountAmount, inv.TotalAmount, status = inv.Status,
                inv.AmountFromMC, inv.AmountDiscountOther, inv.TotalBeforeTax, inv.TotalAfterTax, inv.PointTotal, inv.CardTypeExpect
            });
        }).RequireAuthorization();


        // Thanh toĂ¡n â†’ Paid; náº¿u RO Ä‘ang CheckEnd thĂ¬ Ä‘áº©y sang Paid (tĂ­ch há»£p workflow RO)
        app.MapPost("/api/serviceinvoices/{no}/pay", async (string no, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim().ToUpperInvariant();
            var inv = await db.ServiceInvoices.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.InvoiceNo == no);
            if (inv is null) return Results.NotFound(new { no });
            if (inv.Status != "Draft") return Results.BadRequest(new { error = "HĂ³a Ä‘Æ¡n Ä‘Ă£ thanh toĂ¡n." });
            inv.Status = "Paid"; inv.PaidAt = DateTime.Now;
            var ro = await db.RepairOrders.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.RONo == inv.RONo);
            string? roAdvanced = null;
            if (ro is not null && ro.Status == "CEND") { ro.Status = "PAID"; roAdvanced = "PAID"; }   // #376
            await db.SaveChangesAsync();
            return Results.Ok(new { inv.InvoiceNo, status = inv.Status, roAdvancedTo = roAdvanced });
        }).RequireAuthorization();


        // ===== Chiáº¿n dá»‹ch dá»‹ch vá»¥ (Ser_Campaign â€” port 1:1 FrmCampaignCreate) =====
        // ===== âªâªâª #749 Cá»¤M `SerCampaign*` (`BizCarSv.Service.cs`) â€” MáºªU NGÆ¯á»¢C Äáº¸P NHáº¤T Vá»€ PHĂ‚N TĂCH CSDL =====
        // `_Create` :8922-9127 md5 `a8417239` Â· `_Update` :9128-9329 `cd9940fb` Â· `_Delete` :9330-9550 `3c06e65a` Â·
        // `_Get` :9551-9693 `3e5aa9a7` Â· `_ListCustomerGet` :9721-9916 `8ae880bc`.
        // Endpoint `/api/campaigns` GET+POST Ä‘Ă£ cĂ³ â‡’ vĂ²ng nĂ y vĂ¡ + bá»• sung PUT/DELETE, KHĂ”NG tĂ­nh mĂ n má»›i.
        //
        // âªâªâª **KHĂ‰P Láº I Má»˜T NGHI Váº¤N CÅ¨: "chiáº¿n dá»‹ch khĂ´ng Ä‘áº©y xuá»‘ng DB Ä‘áº¡i lĂ½" KHĂ”NG PHáº¢I Lá»– Há»”NG**
        //   Má»™t vĂ²ng trÆ°á»›c tĂ´i ghi (má»¥c `campaignDealerWriteIsDisabled`): trong `SerCampaignCreate`, khá»‘i ghi DB Ä‘áº¡i lĂ½
        //   **bá»‹ comment trá»n** â€” `//if (bNeedTransaction_Dealer) { //_dbDealer.SaveData("Ser_Campaign", dt_Cam_WH);`
        //   â‡’ nháº­n xĂ©t Ä‘Ăºng, nhÆ°ng **chÆ°a Ä‘á»§ Ä‘á»ƒ káº¿t luáº­n**. Nay Ä‘á»c ná»‘t `_Delete` thĂ¬ tháº¥y **Ä‘á»‘i xá»©ng hoĂ n háº£o**:
        //     `_dbMain.ExecQuery(strSqlDelete, â€¦)` Â· `_dbWH.ExecQuery(strSqlDelete, â€¦)` Â· rá»“i
        //     `// Save in Data Dealer:` `//if (bNeedTransaction_Dealer)` `//{` `// _dbDealer.ExecQuery(â€¦)` â† **cÅ©ng comment trá»n**
        //   vĂ  `_Update` thĂ¬ `_dbDealer` = **0 láº§n**. â‡’ Cáº£ **táº¡o, sá»­a láº«n xoĂ¡** Ä‘á»u cáº¯t Ä‘Æ°á»ng Ä‘áº¡i lĂ½ theo **cĂ¹ng má»™t cĂ¡ch**.
        //   KhĂ´ng táº¡o á»Ÿ Ä‘áº¡i lĂ½ thĂ¬ khĂ´ng cáº§n xoĂ¡ á»Ÿ Ä‘áº¡i lĂ½ â‡’ Ä‘Ă¢y lĂ  **quyáº¿t Ä‘á»‹nh thiáº¿t káº¿ nháº¥t quĂ¡n**, khĂ´ng pháº£i sÆ¡ suáº¥t.
        //   đŸ“Œ ÄĂºng luáº­t #719 theo chiá»u khĂ³ nháº¥t: khá»‘i bá»‹ comment **khĂ´ng** chá»©ng minh tĂ­nh nÄƒng cháº¿t, nhÆ°ng **ba khá»‘i
        //     bá»‹ comment giá»‘ng há»‡t nhau á»Ÿ ba hĂ m khĂ¡c nhau** thĂ¬ chá»©ng minh Ä‘Æ°á»£c **chá»§ Ă½**. Báº±ng chá»©ng lĂ  **tĂ­nh Ä‘á»‘i xá»©ng**,
        //     khĂ´ng pháº£i báº£n thĂ¢n dáº¥u `//`.
        //
        // âªâª **GUARD Äá»ŒC ÄĂNG NÆ I CĂ“ Dá»® LIá»†U GIAO Dá»CH** â€” máº«u ngÆ°á»£c cho cáº£ loáº¡t "quĂªn WH/quĂªn Ä‘áº¡i lĂ½" (#726/#742/#748):
        //   `_Delete` cháº·n xoĂ¡ chiáº¿n dá»‹ch Ä‘Ă£ phĂ¡t sinh lá»‡nh sá»­a chá»¯a, báº±ng **hai** truy váº¥n trĂªn `**_dbDealer**`:
        //     `dtSer_ROServiceItems = _dbDealer.ExecQuery(â€¦)` â†’ `SerCampaignDelete_ExistROService`
        //     `dtSer_ROPartItems    = _dbDealer.ExecQuery(â€¦)` â†’ `SerCampaignDelete_ExistROPart`
        //   trong khi lá»‡nh `delete from Ser_Campaign` cháº¡y trĂªn `_dbMain` + `_dbWH`. **Äá»c á»Ÿ nÆ¡i cĂ³ RO, xoĂ¡ á»Ÿ nÆ¡i cĂ³ danh má»¥c.**
        //   á» WS Main `_dbDealer â‰¡ _dbMain` (#733) nĂªn váº«n Ä‘Ăºng; á»Ÿ WS Ä‘áº¡i lĂ½ thĂ¬ Ä‘á»c trĂºng CSDL chá»©a RO tháº­t. Cáº£ hai chiá»u Ä‘á»u Ä‘Ăºng.
        // âª **`Rows[0]` á» ÄĂ‚Y LĂ€ AN TOĂ€N** (khĂ¡c #743/#745): nĂ³ náº±m **sau** `if (dt.Rows.Count > 0)` vĂ  chá»‰ dĂ¹ng Ä‘á»ƒ
        //   nhĂ©t `ROID`/`RONo`/`PartCode` vĂ o thĂ´ng bĂ¡o lá»—i â‡’ Ä‘Ăºng cĂ¡ch. Ghi ra Ä‘á»ƒ lÆ°á»£t sau khá»i bĂ¡o nháº§m theo máº«u.
        // âª Guard Ä‘áº¿m theo luáº­t #747: `_Create` = 2 Â· `_Update` = 3 Â· `_Delete` = 1 helper **+ 2 `Raise` trá»±c tiáº¿p** Â·
        //   `_Get` = 0 Â· `_ListCustomerGet` = 0. Cáº·p create/update láº¡i lá»‡ch Ä‘Ăºng má»™t guard (#404) â€” khuĂ´n Ä‘Ăºng láº§n thá»© tÆ°.
        // đŸ”´ `_ListCustomerGet` Ä‘á»c **duy nháº¥t** trĂªn `_dbDealer` (`_dbMain` = 0) â‡’ danh sĂ¡ch khĂ¡ch cá»§a chiáº¿n dá»‹ch
        //   **chá»‰ tá»“n táº¡i á»Ÿ CSDL Ä‘áº¡i lĂ½**; gá»i hĂ m nĂ y táº¡i WS Main sáº½ Ä‘á»c `_dbMain` (do `_dbDealer â‰¡ _dbMain`) vĂ 
        //   **khĂ´ng tháº¥y khĂ¡ch cá»§a Ä‘áº¡i lĂ½ nĂ o cáº£**. ÄĂ¢y lĂ  há»‡ quáº£ trá»±c tiáº¿p cá»§a kiáº¿n trĂºc trĂªn â€” cáº§n biáº¿t khi port.
        // đŸ“Œ Mini má»™t CSDL nĂªn khĂ´ng tĂ¡i hiá»‡n Ä‘Æ°á»£c phĂ¢n tĂ¡ch nĂ y; hai endpoint dÆ°á»›i tráº£ cá» Ä‘á»ƒ giá»¯ phĂ¡t hiá»‡n.
        app.MapPut("/api/campaigns/{no}", async (string no, CampaignDto dto, AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            var code = no.Trim().ToUpperInvariant();
            // #913: CamNo chi duy nhat TRONG PHAM VI 1 dai ly â€” can dealerCode de phan biet khi 2 dai ly cung ma.
            var q = db.Campaigns.Where(x => x.OrgId == t.OrgId && x.CamNo == code);
            if (dto.DealerCode != null) q = q.Where(x => x.DealerCode == dto.DealerCode);
            var c = await q.FirstOrDefaultAsync();
            if (c is null) return Results.NotFound(new { camNo = code });
            if (dto.FinishDate is DateTime fd2 && dto.StartDate is DateTime sd2 && fd2 < sd2)
                return Results.BadRequest(new { error = "NgĂ y káº¿t thĂºc pháº£i â‰¥ ngĂ y báº¯t Ä‘áº§u." });
            if (!string.IsNullOrWhiteSpace(dto.CamName)) c.CamName = dto.CamName;
            if (dto.StartDate.HasValue) c.StartDate = dto.StartDate.Value;
            c.FinishDate = dto.FinishDate ?? c.FinishDate;
            if (dto.Content != null) c.Content = dto.Content;
            // #1079: SerCampaignUpdate (Service.cs:9903) chi ghi LogLUDateTime/LogLUBy khi SUA (khong dong CreatedDate/CreatedBy).
            c.LogLUDateTime = DateTime.Now; c.LogLUBy = (partnerUserCode ?? "system").Trim();
            await db.SaveChangesAsync();
            return Results.Ok(new { c.CamNo, c.CamName, c.StartDate, c.FinishDate, c.DealerCode, notPushedToDealerDb = "nguon: khoi ghi _dbDealer bi comment tron o CA Create lan Delete, va _Update khong cham _dbDealer => CO CHU Y, khong phai thieu sot" });
        }).RequireAuthorization();


        app.MapDelete("/api/campaigns/{no}", async (string no, AppDbContext db, ITenantContext t) =>
        {
            var code = no.Trim().ToUpperInvariant();
            var c = await db.Campaigns.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.CamNo == code);
            if (c is null) return Results.NotFound(new { camNo = code });
            // Guard 1: FrmCampaignCreate.cs:614-618 â€” chá»‰ xoĂ¡ chiáº¿n dá»‹ch khi danh sĂ¡ch liĂªn há»‡ trá»‘ng.
            var hasContacts = await db.CampaignContacts.AnyAsync(x => x.OrgId == t.OrgId && x.CampaignId == c.Id);
            if (hasContacts)
                return Results.BadRequest(new { error = "Chá»‰ xĂ³a chiáº¿n dá»‹ch khi danh sĂ¡ch liĂªn há»‡ trá»‘ng (Ser_CamContact)." });

            // Guard 2: Cháº·n xoĂ¡ khi chiáº¿n dá»‹ch Ä‘Ă£ phĂ¡t sinh dĂ²ng dá»‹ch vá»¥ / phá»¥ tĂ¹ng trong lá»‡nh sá»­a chá»¯a (RO).
            var camIdStr = c.Id.ToString();
            var rejRoIds = await db.RepairOrders.Where(x => x.OrgId == t.OrgId && x.Status == "REJ").Select(x => x.Id).ToListAsync();
            var hasRoService = await db.RoServiceItems.AnyAsync(x => x.OrgId == t.OrgId && !rejRoIds.Contains(x.RoId) && (x.CamID == camIdStr || x.CamID == c.CamNo || x.CamMarketingNo == c.CamNo));
            var hasRoPart = await db.RoPartItems.AnyAsync(x => x.OrgId == t.OrgId && !rejRoIds.Contains(x.RoId) && (x.CamID == camIdStr || x.CamID == c.CamNo || x.CamMarketingNo == c.CamNo));
            if (hasRoService || hasRoPart)
                return Results.BadRequest(new { error = "KhĂ´ng thá»ƒ xoĂ¡ chiáº¿n dá»‹ch Ä‘Ă£ phĂ¡t sinh trong lá»‡nh sá»­a chá»¯a (RO)." });

            db.Campaigns.Remove(c);
            await db.SaveChangesAsync();
            return Results.Ok(new { deleted = code, note = "ÄĂƒ TRáº¢ Ná»¢: ÄĂ£ bá»• sung 1:1 guard kiá»ƒm tra danh sĂ¡ch liĂªn há»‡ Ser_CamContact vĂ  dĂ²ng RO RoServiceItem/RoPartItem theo CamID/CamMarketingNo" });
        }).RequireAuthorization();


        // ===== đŸ”´ #1544 `SerCampaignGet` (LIVE, `BizCarSv.Service.cs:10253`, WS `HTCWSCarSv/WSCarSv.asmx.cs:5643`) =====
        // WebMethod LIVE chÆ°a tá»«ng cĂ³ route (grep tĂªn hĂ m = 0 hit). KHĂC `GET /api/campaigns` á»Ÿ dÆ°á»›i (port WinForm
        //   FrmSer_CampaignMarketing, lá»c `active` theo NGĂ€Y + `dealerCode`): hĂ m nĂ y lá»c theo **NÄ‚M danh sĂ¡ch `|`**.
        // Nguá»“n: `SELECT sp.* FROM Ser_Campaign sp WHERE (1=1)` + 5 `SqlUtils.BuildClause("and", "sp.<col>", <list>, "@p")`:
        //   `sp.CamID` Â· `sp.DealerCode` Â· `sp.CamNo` Â· `sp.CamName` Â· `sp.IsActive`. **KhĂ´ng `ORDER BY`**.
        // â ï¸ `BuildClause` bá» IM Láº¶NG Ä‘iá»u kiá»‡n khi Ä‘áº§u vĂ o rá»—ng (luáº­t #410) â‡’ tham sá»‘ trá»‘ng = bá» Ä‘iá»u kiá»‡n (tráº£ trá»n danh má»¥c).
        // đŸ“Œ Mini: `Ser_Campaign.CamID` â†’ `Campaign.Id`; `IsActive` â†’ `Campaign.Status`. Entity `Campaign` Ä‘á»§ cá»™t â‡’ KHĂ”NG cáº§n Â§12.
        // 3B: thĂ¢n hĂ m Lá»†CH giá»¯a hai cĂ¢y â€” V20.2023.Release cĂ³ THĂM má»™t dĂ²ng `-- order by sp.StartDate desc` nhÆ°ng **Bá» COMMENT**
        //   (`--`), nĂªn cáº£ hai cĂ¢y Ä‘á»u KHĂ”NG `ORDER BY`. Port theo cĂ¢y CHUáº¨N V20 (khĂ´ng ORDER BY) + sáº¯p tÆ°á»ng minh cho á»•n Ä‘á»‹nh.
        app.MapGet("/api/campaigns/get", async (AppDbContext db, ITenantContext t,
            string? camIDConditionList, string? dealerCodeConditionList, string? camNoConditionList,
            string? camNameConditionList, string? isActiveConditionList) =>
        {
            var q = db.Campaigns.Where(c => c.OrgId == t.OrgId);
            // BuildClause("and", "sp.<col>", <list>, "@p") â€” má»i bá»™ lá»c lĂ  danh sĂ¡ch phĂ¢n tĂ¡ch báº±ng '|'.
            if (!string.IsNullOrWhiteSpace(camIDConditionList))
            {
                var v = camIDConditionList!.Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                q = q.Where(c => v.Contains(c.Id.ToString()));
            }
            if (!string.IsNullOrWhiteSpace(dealerCodeConditionList))
            {
                var v = dealerCodeConditionList!.Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                q = q.Where(c => c.DealerCode != null && v.Contains(c.DealerCode));
            }
            if (!string.IsNullOrWhiteSpace(camNoConditionList))
            {
                var v = camNoConditionList!.Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                q = q.Where(c => v.Contains(c.CamNo));
            }
            if (!string.IsNullOrWhiteSpace(camNameConditionList))
            {
                var v = camNameConditionList!.Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                q = q.Where(c => v.Contains(c.CamName));
            }
            if (!string.IsNullOrWhiteSpace(isActiveConditionList))
            {
                var v = isActiveConditionList!.Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                q = q.Where(c => v.Contains(c.Status));
            }
            // Nguá»“n KHĂ”NG `ORDER BY` â‡’ Mini sáº¯p tÆ°á»ng minh theo `CamNo` cho á»•n Ä‘á»‹nh.
            var items = await q.OrderBy(c => c.CamNo)
                .Select(c => new { c.Id, c.CamNo, c.CamName, c.StartDate, c.FinishDate, c.Content, c.Status, c.DealerCode,
                    c.CreatedAt, c.CreatedDate, c.CreatedBy, c.LogLUDateTime, c.LogLUBy }).ToListAsync();
            return Results.Ok(new { count = items.Count, items,
                onlyLiveConfirmed1544 = "#1544: SerCampaignGet â€” BizCarSv.Service.cs:10253, LIVE xac nhan qua HTCWSCarSv/WSCarSv.asmx.cs:5643",
                fiveBuildClauseFilters = "sp.CamID | sp.DealerCode | sp.CamNo | sp.CamName | sp.IsActive (BuildClause, danh sach '|')",
                noOrderByInSource = "nguon KHONG ORDER BY; Mini sap theo CamNo cho on dinh",
                twoTreesDiffer = "3B: V20.2023.Release co them dong '-- order by sp.StartDate desc' nhung BI COMMENT => ca hai cay deu khong ORDER BY; port theo cay CHUAN V20" });
        }).RequireAuthorization();


        // #913 Â§12: nguá»“n khoĂ¡ trĂ¹ng CamNo theo Bá»˜ ÄĂ”I (CamNo, DealerCode) â€” CheckExistCamNo/CheckExistCamNoModify.
        app.MapGet("/api/campaigns", async (AppDbContext db, ITenantContext t, string? active, string? dealerCode) =>
        {
            var q = db.Campaigns.Where(c => c.OrgId == t.OrgId);
            var now = DateTime.Now;
            if (active == "1") q = q.Where(c => c.StartDate <= now && (c.FinishDate == null || c.FinishDate >= now));
            if (!string.IsNullOrWhiteSpace(dealerCode)) q = q.Where(c => c.DealerCode == dealerCode);
            var items = await q.OrderByDescending(c => c.Id).Take(500).Select(c => new
            {
                c.CamNo, c.CamName, c.StartDate, c.FinishDate, c.Content, c.Status, c.DealerCode,
                c.CreatedAt, c.CreatedDate, c.CreatedBy, c.LogLUDateTime, c.LogLUBy,   // #1332 Â§12
                contacts = db.CampaignContacts.Count(x => x.OrgId == t.OrgId && x.CampaignId == c.Id),
                contacted = db.CampaignContacts.Count(x => x.OrgId == t.OrgId && x.CampaignId == c.Id && x.ContactStatus == "Contacted"),
                running = c.StartDate <= now && (c.FinishDate == null || c.FinishDate >= now)
            }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapPost("/api/campaigns", async (CampaignDto dto, AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            // `CheckCamFieldEmpty` (BizCarSv.Service.cs, gá»i tá»« SerCampaignCreate :9771): CamNo â†’ Ser_Cam_CamNoEmpty,
            // DealerCode â†’ Ser_Cam_DealerEmpty, CamName â†’ Ser_Cam_CamNameEmpty. TrÆ°á»›c Ä‘Ă¢y thiáº¿u guard DealerCode.
            if (string.IsNullOrWhiteSpace(dto.CamNo))
                return Results.BadRequest(new { error = "Cáº§n CamNo vĂ  CamName.", code = "Ser_Cam_CamNoEmpty" });
            if (string.IsNullOrWhiteSpace(dto.DealerCode))
                return Results.BadRequest(new { error = "ChÆ°a cĂ³ mĂ£ Ä‘áº¡i lĂ½.", code = "Ser_Cam_DealerEmpty" });
            if (string.IsNullOrWhiteSpace(dto.CamName))
                return Results.BadRequest(new { error = "Cáº§n CamNo vĂ  CamName.", code = "Ser_Cam_CamNameEmpty" });
            // #250: `FrmCampaignCreate.cs` kiá»ƒm `regex.IsMatch(txtCamNo.Text)` (báº£n Ä‘á»“ regex #249).
            if (HasSpecialChar(dto.CamNo.Trim()))
                return Results.BadRequest(new { error = "MĂ£ chÆ°Æ¡ng trĂ¬nh khĂ´ng Ä‘Æ°á»£c phĂ©p chá»©a cĂ¡c kĂ½ tá»± Ä‘áº·c biá»‡t" });
            if (dto.StartDate is null) return Results.BadRequest(new { error = "Cáº§n StartDate." });
            if (dto.FinishDate is DateTime fd && fd < dto.StartDate.Value)
                return Results.BadRequest(new { error = "NgĂ y káº¿t thĂºc pháº£i â‰¥ ngĂ y báº¯t Ä‘áº§u." });   // guard gá»‘c FrmCampaignCreate
            var no = dto.CamNo.Trim().ToUpperInvariant();
            if (await db.Campaigns.AnyAsync(x => x.OrgId == t.OrgId && x.CamNo == no && x.DealerCode == dto.DealerCode))
                return Results.BadRequest(new { error = $"MĂ£ chiáº¿n dá»‹ch {no} Ä‘Ă£ tá»“n táº¡i.", code = "Ser_CamNo_Exist" });
            // #1079: SerCampaignCreate (Service.cs:9698) ghi du 4 cot nhat ky (tren ban WH cua nguon) khi TAO.
            var by1079 = (partnerUserCode ?? "system").Trim(); var now1079 = DateTime.Now;
            var c = new Campaign { OrgId = t.OrgId, CamNo = no, CamName = dto.CamName, StartDate = dto.StartDate.Value, FinishDate = dto.FinishDate, Content = dto.Content, Status = "1", DealerCode = dto.DealerCode,
                CreatedDate = now1079, CreatedBy = by1079, LogLUDateTime = now1079, LogLUBy = by1079 };
            db.Campaigns.Add(c); await db.SaveChangesAsync();
            foreach (var ct in dto.Contacts ?? new())
                if (!string.IsNullOrWhiteSpace(ct.PlateNo) || !string.IsNullOrWhiteSpace(ct.CusName))
                    db.CampaignContacts.Add(new CampaignContact
                    {
                        OrgId = t.OrgId, CampaignId = c.Id,
                        PlateNo = ct.PlateNo, CusName = ct.CusName, Address = ct.Address,
                        ContactStatus = "Pending",   // nguá»“n FrmCamp_CustomerList Ä‘áº·t Status="2" = "ChÆ°a liĂªn há»‡"
                        // GAP Ä‘Ă£ vĂ¡: 12 cá»™t lÆ°á»›i FrmCamp_CustomerList trÆ°á»›c Ä‘Ă¢y bá»‹ bá» sĂ³t
                        CusID = ct.CusID, CarID = ct.CarID, DOB = ct.DOB,
                        TradeMarkCode = ct.TradeMarkCode, ModelName = ct.ModelName,
                        Mobile = ct.Mobile, Email = ct.Email,
                        ContName = ct.ContName, ContTel = ct.ContTel, ContMobile = ct.ContMobile, ContEmail = ct.ContEmail,
                        Remark = ct.Remark
                    });
            await db.SaveChangesAsync();
            return Results.Ok(new { c.CamNo, c.CamName, contacts = (dto.Contacts ?? new()).Count });
        }).RequireAuthorization();


        app.MapGet("/api/campaigns/{no}/contacts", async (string no, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim().ToUpperInvariant();
            var c = await db.Campaigns.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.CamNo == no);
            if (c is null) return Results.NotFound(new { no });
            var contacts = await db.CampaignContacts.Where(x => x.OrgId == t.OrgId && x.CampaignId == c.Id)
                .Select(x => new
                {
                    x.Id, x.PlateNo, x.CusName, x.Address, x.ContactStatus,
                    // GAP Ä‘Ă£ vĂ¡: 12 cá»™t lÆ°á»›i gá»‘c trÆ°á»›c Ä‘Ă¢y khĂ´ng Ä‘Æ°á»£c tráº£ vá»
                    x.CusID, x.CarID, x.DOB, x.TradeMarkCode, x.ModelName, x.Mobile, x.Email,
                    x.ContName, x.ContTel, x.ContMobile, x.ContEmail, x.ContactDate, x.Remark
                }).ToListAsync();
            return Results.Ok(new { c.CamNo, count = contacts.Count, contacts });
        }).RequireAuthorization();


        app.MapPost("/api/campaigns/contacts/{id:long}/contacted", async (long id, AppDbContext db, ITenantContext t) =>
        {
            var ct = await db.CampaignContacts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == id);
            if (ct is null) return Results.NotFound(new { id });
            ct.ContactStatus = "Contacted";
            await db.SaveChangesAsync();
            return Results.Ok(new { ct.Id, status = ct.ContactStatus });
        }).RequireAuthorization();


        // ===== NhĂ³m sá»­a chá»¯a (Ser_GroupRepair â€” port 1:1 FrmGroupRepairCreate) =====
        // #356 parity 1:1 TCMotor V20 BizCarSv.Service.cs:
        //   Â· Create `SerGroupRepairCreate` (:11161): CheckExistGroupRNo (trĂ¹ng GroupRNo+DealerCode, KHĂ”NG xĂ©t IsActive) â‡’ `Ser_GroupRepairNo_Exist`;
        //     CheckGroupRFieldEmpty â‡’ `Ser_GroupRepair_GroupRepairNoEmpty` / `_DealerEmpty` / `_GroupRepairNameEmpty`. GroupRNo.ToUpper();
        //     Note / IsActive chá»‰ gĂ¡n khi khĂ¡c rá»—ng; CreatedDate/By + LogLU* = lĂºc táº¡o; GroupRID = @@Identity.
        //   Â· Update `SerGroupRepairUpdate` (:11350): CheckExistGroupR(GroupRID) + field-empty + CheckExistGroupRNoModify (trĂ¹ng vá»›i nhĂ³m KHĂC
        //     Ä‘ang IsActive = 1). Ghi DealerCode, GroupRNo, GroupRName, Note (ká»ƒ cáº£ rá»—ng), IsActive (rá»—ng â‡’ NULL), LogLU*.
        //   Â· Delete `SerGroupRepairDelete` (:11506): CheckExistGroupR rá»“i xoĂ¡ theo GroupRID â€” nguá»“n KHĂ”NG kiá»ƒm KTV Ä‘ang thuá»™c nhĂ³m.
        //   #421 ServiceEngineer ná»‘i nhĂ³m qua GroupRID (= GroupRepair.Id) nhÆ° Ser_Engineer.GROUPRID.
        app.MapGet("/api/grouprepairs", async (AppDbContext db, ITenantContext t, long? groupRID, string? dealerCode, string? groupRNo, string? groupRName, string? isActive) =>
        {
            var q = db.GroupRepairs.Where(g => g.OrgId == t.OrgId);
            if (groupRID is not null) q = q.Where(g => g.Id == groupRID);
            if (!string.IsNullOrWhiteSpace(dealerCode)) q = q.Where(g => g.DealerCode == dealerCode);
            if (!string.IsNullOrWhiteSpace(groupRNo)) q = q.Where(g => g.GroupRNo.Contains(groupRNo.Trim().ToUpper()));
            if (!string.IsNullOrWhiteSpace(groupRName)) q = q.Where(g => g.GroupRName.Contains(groupRName.Trim()));
            if (!string.IsNullOrWhiteSpace(isActive)) q = q.Where(g => g.IsActive == isActive);
            var items = await q.OrderBy(g => g.GroupRNo)
                .Select(g => new
                {
                    GroupRID = g.Id, g.GroupRNo, g.GroupRName, g.Note, g.IsActive, g.DealerCode, g.CreatedDate, g.CreatedBy, g.LogLUDateTime, g.LogLUBy,
                    g.CreatedAt, g.UpdatedAt,
                    engineers = db.ServiceEngineers.Count(e => e.OrgId == t.OrgId && e.GroupRID == g.Id)   // #421
                }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapGet("/api/grouprepairs/{groupRID:long}", async (long groupRID, AppDbContext db, ITenantContext t) =>
        {
            var g = await db.GroupRepairs.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == groupRID);
            if (g is null) return Results.NotFound(new { error = "ErrCarSv.Ser_GroupRepairNo_NotFound", groupRID });
            var engineers = await db.ServiceEngineers.CountAsync(e => e.OrgId == t.OrgId && e.GroupRID == g.Id);
            return Results.Ok(new
            {
                GroupRID = g.Id, g.GroupRNo, g.GroupRName, g.Note, g.IsActive, g.DealerCode,
                g.CreatedDate, g.CreatedBy, g.LogLUDateTime, g.LogLUBy, g.CreatedAt, g.UpdatedAt,
                engineers
            });
        }).RequireAuthorization();


        app.MapGet("/api/grouprepairs/{dealerCode}/{groupRNo}", async (string dealerCode, string groupRNo, AppDbContext db, ITenantContext t) =>
        {
            var dl = dealerCode.Trim().ToUpperInvariant();
            var no = groupRNo.Trim().ToUpperInvariant();
            var g = await db.GroupRepairs.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DealerCode == dl && x.GroupRNo == no);
            if (g is null) return Results.NotFound(new { error = "ErrCarSv.Ser_GroupRepairNo_NotFound", dealerCode = dl, groupRNo = no });
            var engineers = await db.ServiceEngineers.CountAsync(e => e.OrgId == t.OrgId && e.GroupRID == g.Id);
            return Results.Ok(new
            {
                GroupRID = g.Id, g.GroupRNo, g.GroupRName, g.Note, g.IsActive, g.DealerCode,
                g.CreatedDate, g.CreatedBy, g.LogLUDateTime, g.LogLUBy, g.CreatedAt, g.UpdatedAt,
                engineers
            });
        }).RequireAuthorization();


        // Create (GroupRID rá»—ng) hoáº·c Update (cĂ³ GroupRID) â€” giá»¯ má»™t route nhÆ° port cÅ©.
        app.MapPost("/api/grouprepairs", async (GroupRepairDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var who = user.Identity?.Name ?? "system";
            var now = DateTime.Now;
            var no = (dto.GroupRNo ?? "").Trim();
            var dealer = (dto.DealerCode ?? "").Trim();
            var name = (dto.GroupRName ?? "").Trim();
            GroupRepair? g = null;
            if (dto.GroupRID is not null)
            {
                g = await db.GroupRepairs.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == dto.GroupRID);
                if (g is null) return Results.NotFound(new { error = "ErrCarSv.Ser_GroupRepairNo_NotFound", groupRID = dto.GroupRID });
            }
            // CheckGroupRFieldEmpty
            if (no.Length == 0) return Results.BadRequest(new { error = "ErrCarSv.Ser_GroupRepair_GroupRepairNoEmpty", message = "ChÆ°a nháº­p mĂ£ nhĂ³m sá»­a chá»¯a." });
            if (dealer.Length == 0) return Results.BadRequest(new { error = "ErrCarSv.Ser_GroupRepair_DealerEmpty", message = "ChÆ°a cĂ³ mĂ£ Ä‘áº¡i lĂ½." });
            if (name.Length == 0) return Results.BadRequest(new { error = "ErrCarSv.Ser_GroupRepair_GroupRepairNameEmpty", message = "ChÆ°a nháº­p tĂªn nhĂ³m sá»­a chá»¯a." });
            if (!string.IsNullOrWhiteSpace(dto.IsActive) && dto.IsActive != "0" && dto.IsActive != "1")
                return Results.BadRequest(new { error = "ErrHTC.CommonAppData_InvalidFlagActiveMstMaintainNotMatch", message = "Tráº¡ng thĂ¡i khĂ´ng há»£p lá»‡." });
            // #249 (session-a) FrmGroupRepairCreate.cs:92 regex kĂ½ tá»± Ä‘áº·c biá»‡t.
            if (HasSpecialChar(no)) return Results.BadRequest(new { error = "MĂ£ nhĂ³m sá»­a chá»¯a khĂ´ng Ä‘Æ°á»£c phĂ©p chá»©a cĂ¡c kĂ½ tá»± Ä‘áº·c biá»‡t" });
            var noUp = no.ToUpperInvariant();
            if (g is null)
            {
                // CheckExistGroupRNo â€” so khá»›p nguyĂªn vÄƒn GroupRNo + DealerCode (khĂ´ng xĂ©t IsActive)
                if (await db.GroupRepairs.AnyAsync(x => x.OrgId == t.OrgId && x.GroupRNo == noUp && x.DealerCode == dealer))
                    return Results.Conflict(new { error = "ErrCarSv.Ser_GroupRepairNo_Exist", message = $"MĂ£ nhĂ³m {noUp} Ä‘Ă£ tá»“n táº¡i á»Ÿ Ä‘áº¡i lĂ½ {dealer}." });
                g = new GroupRepair
                {
                    OrgId = t.OrgId, DealerCode = dealer, GroupRNo = noUp, GroupRName = name,
                    Note = string.IsNullOrEmpty(dto.Note) ? null : dto.Note, IsActive = string.IsNullOrEmpty(dto.IsActive) ? "1" : dto.IsActive,
                    CreatedDate = now, CreatedBy = who, LogLUDateTime = now, LogLUBy = who,
                    CreatedAt = now, UpdatedAt = now
                };
                db.GroupRepairs.Add(g);
            }
            else
            {
                // CheckExistGroupRNoModify â€” trĂ¹ng vá»›i nhĂ³m KHĂC Ä‘ang hoáº¡t Ä‘á»™ng
                if (await db.GroupRepairs.AnyAsync(x => x.OrgId == t.OrgId && x.GroupRNo == noUp && x.DealerCode == dealer && x.Id != g.Id && x.IsActive == "1"))
                    return Results.Conflict(new { error = "ErrCarSv.Ser_GroupRepairNo_Exist", message = $"MĂ£ nhĂ³m {noUp} Ä‘Ă£ tá»“n táº¡i á»Ÿ Ä‘áº¡i lĂ½ {dealer}." });
                g.DealerCode = dealer; g.GroupRNo = noUp; g.GroupRName = name; g.Note = dto.Note;
                g.IsActive = string.IsNullOrEmpty(dto.IsActive) ? null : dto.IsActive;
                g.LogLUDateTime = now; g.LogLUBy = who; g.UpdatedAt = now;
            }
            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                GroupRID = g.Id, g.GroupRNo, g.GroupRName, g.DealerCode, g.Note, g.IsActive,
                g.CreatedDate, g.CreatedBy, g.LogLUDateTime, g.LogLUBy, g.CreatedAt, g.UpdatedAt
            });
        }).RequireAuthorization();


        app.MapPut("/api/grouprepairs/{groupRID:long}", async (long groupRID, GroupRepairDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var who = user.Identity?.Name ?? "system";
            var now = DateTime.Now;
            var g = await db.GroupRepairs.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == groupRID);
            if (g is null) return Results.NotFound(new { error = "ErrCarSv.Ser_GroupRepairNo_NotFound", groupRID });

            var no = (dto.GroupRNo ?? g.GroupRNo).Trim();
            var dealer = (dto.DealerCode ?? g.DealerCode ?? "").Trim();
            var name = (dto.GroupRName ?? g.GroupRName).Trim();
            if (no.Length == 0) return Results.BadRequest(new { error = "ErrCarSv.Ser_GroupRepair_GroupRepairNoEmpty", message = "ChÆ°a nháº­p mĂ£ nhĂ³m sá»­a chá»¯a." });
            if (dealer.Length == 0) return Results.BadRequest(new { error = "ErrCarSv.Ser_GroupRepair_DealerEmpty", message = "ChÆ°a cĂ³ mĂ£ Ä‘áº¡i lĂ½." });
            if (name.Length == 0) return Results.BadRequest(new { error = "ErrCarSv.Ser_GroupRepair_GroupRepairNameEmpty", message = "ChÆ°a nháº­p tĂªn nhĂ³m sá»­a chá»¯a." });
            if (!string.IsNullOrWhiteSpace(dto.IsActive) && dto.IsActive != "0" && dto.IsActive != "1")
                return Results.BadRequest(new { error = "ErrHTC.CommonAppData_InvalidFlagActiveMstMaintainNotMatch", message = "Tráº¡ng thĂ¡i khĂ´ng há»£p lá»‡." });
            var noUp = no.ToUpperInvariant();

            if (await db.GroupRepairs.AnyAsync(x => x.OrgId == t.OrgId && x.GroupRNo == noUp && x.DealerCode == dealer && x.Id != g.Id && x.IsActive == "1"))
                return Results.Conflict(new { error = "ErrCarSv.Ser_GroupRepairNo_Exist", message = $"MĂ£ nhĂ³m {noUp} Ä‘Ă£ tá»“n táº¡i á»Ÿ Ä‘áº¡i lĂ½ {dealer}." });

            g.DealerCode = dealer; g.GroupRNo = noUp; g.GroupRName = name;
            if (dto.Note != null) g.Note = dto.Note;
            if (!string.IsNullOrWhiteSpace(dto.IsActive)) g.IsActive = dto.IsActive;
            g.LogLUDateTime = now; g.LogLUBy = who; g.UpdatedAt = now;
            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                GroupRID = g.Id, g.GroupRNo, g.GroupRName, g.DealerCode, g.Note, g.IsActive,
                g.CreatedDate, g.CreatedBy, g.LogLUDateTime, g.LogLUBy, g.CreatedAt, g.UpdatedAt
            });
        }).RequireAuthorization();


        app.MapPost("/api/grouprepairs/{groupRID:long}/toggle", async (long groupRID, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var who = user.Identity?.Name ?? "system";
            var now = DateTime.Now;
            var g = await db.GroupRepairs.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == groupRID);
            if (g is null) return Results.NotFound(new { error = "ErrCarSv.Ser_GroupRepairNo_NotFound", groupRID });
            g.IsActive = g.IsActive == "1" ? "0" : "1";
            g.LogLUDateTime = now; g.LogLUBy = who; g.UpdatedAt = now;
            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                GroupRID = g.Id, g.GroupRNo, g.IsActive, g.LogLUDateTime, g.LogLUBy, g.UpdatedAt
            });
        }).RequireAuthorization();


        app.MapDelete("/api/grouprepairs/{groupRID:long}", async (long groupRID, AppDbContext db, ITenantContext t) =>
        {
            var g = await db.GroupRepairs.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == groupRID);
            if (g is null) return Results.NotFound(new { error = "ErrCarSv.Ser_GroupRepairNo_NotFound", groupRID });
            db.GroupRepairs.Remove(g);
            await db.SaveChangesAsync();
            return Results.Ok(new { deleted = groupRID });
        }).RequireAuthorization();


        app.MapPost("/api/grouprepairs/{groupRID:long}/delete", async (long groupRID, AppDbContext db, ITenantContext t) =>
        {
            var g = await db.GroupRepairs.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == groupRID);
            if (g is null) return Results.NotFound(new { error = "ErrCarSv.Ser_GroupRepairNo_NotFound", groupRID });
            db.GroupRepairs.Remove(g);
            await db.SaveChangesAsync();
            return Results.Ok(new { deleted = groupRID });
        }).RequireAuthorization();


        // ===== Ká»¹ thuáº­t viĂªn (Ser_Engineer â€” port 1:1 FrmEngineerCreate) =====
        // ===== đŸ”´ #543 VĂ TRA Cá»¨U Ká»¸ THUáº¬T VIĂN THEO `SerEngineerGet_New20190625` =====
        // Nguá»“n: `BizCarSv.ZTemp.cs:28186 SerEngineerGet_New20190625` (kĂªnh ClientService, #519).
        // Báº£n port cÅ© chá»‰ cĂ³ hai bá»™ lá»c (`group`, `q`); nguá»“n cĂ³ **tĂ¡m**, trong Ä‘Ă³ má»™t cĂ¡i lĂ  **luáº­t nghiá»‡p vá»¥**.
        //
        // đŸ”´ **Bá»˜ Lá»ŒC "ÄANG LĂ€M / ÄĂƒ NGHá»ˆ" LĂ€ Má»˜T BIá»‚U THá»¨C BA Váº¾, KHĂ”NG PHáº¢I Má»˜T Cá»œ**:
        //   `strStatusConditionList == "1"` (*Ä‘ang lĂ m*) â‡’
        //     `and (( StartWorkDate is null or StartWorkDate = '' )`
        //     ` or ( StartWorkDate <= @strSysDate and (FinishWorkDate is null or FinishWorkDate = '') )`
        //     ` or ( StartWorkDate <= @strSysDate and FinishWorkDate >= @strSysDate ))`
        //   `== "2"` (*Ä‘Ă£ nghá»‰ **hoáº·c** chÆ°a lĂ m*) â‡’
        //     `and (( StartWorkDate > @strSysDate ) or ( FinishWorkDate is not null and FinishWorkDate <> '' and FinishWorkDate < @strSysDate ))`
        //   â ï¸ **Hai giĂ¡ trá»‹ "1"/"2" lĂ  mĂ£ mĂ n hĂ¬nh, khĂ´ng pháº£i cá»™t `Status` trong DB** â€” dá»… nháº§m vá»›i
        //     `ServiceEngineer.Status` vá»‘n lĂ  thá»© khĂ¡c. Äáº·t tham sá»‘ riĂªng `workingState` Ä‘á»ƒ khá»i láº«n.
        //   â ï¸ `StartWorkDate is null **or = ''**` â‡’ nguá»“n lÆ°u ngĂ y **dáº¡ng CHUá»–I**; MiniHTC lÆ°u `DateTime?`
        //     nĂªn chá»‰ cĂ²n váº¿ `null` â€” nĂªu cá» `sourceStoresWorkDatesAsString`.
        //   â ï¸ NhĂ³m "2" gá»™p **hai** tráº¡ng thĂ¡i trĂ¡i ngÆ°á»£c (*chÆ°a vĂ o lĂ m* vĂ  *Ä‘Ă£ nghá»‰*) vĂ o má»™t mĂ£.
        // đŸ”´ `ORDER BY g.GroupRNo` â€” sáº¯p theo cá»™t cá»§a báº£ng **LEFT JOIN** `Ser_GroupRepair` (cross-DB):
        //   ká»¹ thuáº­t viĂªn **chÆ°a gĂ¡n nhĂ³m** cĂ³ `GroupRNo = NULL` â‡’ SQL Server xáº¿p **lĂªn Ä‘áº§u danh sĂ¡ch**.
        //   KhĂ´ng máº¥t dĂ²ng (LEFT cĂ²n sá»‘ng â€” kiá»ƒm tra Ă¢m tĂ­nh), nhÆ°ng thá»© tá»± **khĂ´ng nhÆ° ngÆ°á»i dĂ¹ng Ä‘oĂ¡n**.
        // â ï¸ SĂ¡u bá»™ lá»c cĂ²n láº¡i Ä‘á»u qua `BuildClause` (báº«y #410): `EngineerID Â· GroupRID Â· DealerCode Â·
        //   EngineerNo Â· EngineerName Â· IsActive Â· IsEngineer`. â ï¸ `with(nolock)` viáº¿t **tháº³ng** trĂªn báº£ng chĂ­nh.
        // ===== đŸ”´đŸ”´đŸ”´ #748 Cá»¤M `SerEngineer*` (`BizCarSv.Service.cs`) â€” SĂU HĂ€M, HAI THáº¾ Há»† =====
        // `_Create` :11072-11271 md5 `6c506201` Â· `_Update` :11272-11452 `08be0129` Â· `_Delete` :11453-11600 `0a29f170` Â·
        // `_Create01` :11773-11994 `41ef5667` Â· `_Update01` :11995-12188 `f41f6fd8` Â· `_Get01` :12189-12367 `8114f30e`.
        // Báº£n `â€¦01` = tháº¿ há»‡ sau, thĂªm ba tham sá»‘ `strIsEngineer` / `strStartWorkDate` / `strFinishWorkDate`.
        // Endpoint `/api/engineers` GET+POST Ä‘Ă£ cĂ³ (#338/#543) â‡’ vĂ²ng nĂ y vĂ¡ + bá»• sung DELETE, KHĂ”NG tĂ­nh mĂ n má»›i.
        //
        // đŸ”´đŸ”´đŸ”´ **`_Create01` ÄĂNH Dáº¤U NHáº¦M Báº¢NG â‡’ Ká»¸ THUáº¬T VIĂN KHĂ”NG VĂ€O ÄÆ¯á»¢C CSDL Äáº I LĂ**
        //   Ba dĂ²ng cuá»‘i cá»§a `_Create01`, Ä‘Ăºng theo thá»© tá»± trong nguá»“n:
        //     `_dbWH.SaveData("Ser_Engineer", **dt_Engineer_WH**);`
        //     `DataTableUtils.SetDataRowStateOfAllRows(ref **dt_Engineer**, DataRowState.Added);`   â† SAI Báº¢NG
        //     `if (bNeedTransaction_Dealer) _dbDealer.SaveData("Ser_Engineer", **dt_Engineer_WH**);`
        //   `dt_Engineer_WH` vá»«a Ä‘Æ°á»£c `_dbWH.SaveData` ghi xong nĂªn cĂ¡c dĂ²ng cá»§a nĂ³ **khĂ´ng cĂ²n á»Ÿ tráº¡ng thĂ¡i `Added`**;
        //   lá»‡nh Ä‘áº·t láº¡i tráº¡ng thĂ¡i thĂ¬ trá» vĂ o **`dt_Engineer`** (báº£ng cá»§a Main, khĂ´ng ai dĂ¹ng ná»¯a). â‡’ `_dbDealer.SaveData`
        //   nháº­n má»™t DataTable **khĂ´ng cĂ³ dĂ²ng nĂ o cáº§n chĂ¨n** â‡’ **khĂ´ng ghi gĂ¬**, vĂ  **khĂ´ng bĂ¡o lá»—i**.
        //   âªâª **PHáº¢N VĂ Dá»¤ Náº°M á» HĂ€M ANH EM, CĂCH 500 DĂ’NG**: `_Create` (báº£n cÅ©) viáº¿t
        //     `SetDataRowStateOfAllRows(ref **dt_Engineer_WH**, DataRowState.Added);` rá»“i má»›i `_dbDealer.SaveData(â€¦, dt_Engineer_WH)`
        //     â‡’ **Ä‘Ăºng**. Hai hĂ m chá»‰ khĂ¡c nhau **má»™t háº­u tá»‘ `_WH` trong tĂªn biáº¿n** â€” vĂ  Ä‘Ă³ lĂ  toĂ n bá»™ khĂ¡c biá»‡t giá»¯a
        //     "ghi Ä‘Æ°á»£c" vĂ  "im láº·ng khĂ´ng ghi". Há» #741/#742: sai má»™t chá»¯, khĂ´ng ai tháº¥y.
        //   â‡’ Há»‡ quáº£: Ä‘áº¡i lĂ½ dĂ¹ng mĂ n hĂ¬nh Ä‘á»i má»›i (Ä‘Æ°á»ng `â€¦01`, cĂ³ ngĂ y vĂ o/nghá»‰ viá»‡c) **táº¡o ká»¹ thuáº­t viĂªn xong thĂ¬
        //     ngÆ°á»i Ä‘Ă³ khĂ´ng tá»“n táº¡i trong CSDL Ä‘áº¡i lĂ½** â€” chá»‰ cĂ³ á»Ÿ Main vĂ  WH. Má»i mĂ n cháº¡y táº¡i WS Ä‘áº¡i lĂ½ sáº½ khĂ´ng tháº¥y.
        //
        // â›” **#748 ÄĂNH CHĂNH #745 (xem chi tiáº¿t táº¡i chá»—, phĂ­a trĂªn)**: `if (bNeedTransaction_Dealer) _dbDealer.SaveData(...)`
        //   **KHĂ”NG** pháº£i "cá» transaction bá»‹ giao thĂªm viá»‡c". Cá»¥m nĂ y khai `bIsWSMain` rá»“i `if (bIsWSMain) bNeedTransaction_Dealer = false;`
        //   â‡’ nĂ³ lĂ  cá» **"Ä‘ang cháº¡y á»Ÿ WS Ä‘áº¡i lĂ½"**, vĂ  ghi cĂ³ Ä‘iá»u kiá»‡n lĂ  Ä‘á»ƒ **khĂ´ng ghi trĂ¹ng** khi `_dbDealer â‰¡ _dbMain` (#733).
        //   SĂ¡u hĂ m cá»§a cá»¥m nĂ y Ä‘á»u theo Ä‘Ăºng khuĂ´n Ä‘Ă³ â‡’ Ä‘Ă¢y lĂ  **quy Æ°á»›c cá»§a táº§ng**, khĂ´ng pháº£i sÆ¡ suáº¥t. CĂ¹ng bĂ i há»c
        //   quy-mĂ´ nhÆ° #746, nhÆ°ng theo hÆ°á»›ng ngÆ°á»£c: láº§n Ä‘Ă³ tĂ´i bĂ¡o **nháº¹** má»™t lá»—i há»‡ thá»‘ng, láº§n nĂ y tĂ´i bĂ¡o **náº·ng** má»™t khuĂ´n Ä‘Ăºng.
        //
        // đŸ”´ **HAI THáº¾ Há»† KHUĂ”N, Láº¦N THá»¨ BA** (sau #742 `JDPowerTerm`, #746 `GetMstCarModel`): `_Update` (cÅ©) dĂ¹ng
        //   `bool bNeedTransaction` + `_log.WriteLogAsync` thá»§ cĂ´ng + `myUtils_ValidateId`; `_Update01` dĂ¹ng
        //   `bNeedTransaction_Main`/`_Dealer` + `bIsWSMain` + `dtimeSys`. â‡’ **báº£n cÅ© khĂ´ng há» cháº¡m `_dbDealer`**
        //   (`grep -n "_dbDealer" _Update` chá»‰ ra hai dĂ²ng, Ä‘á»u lĂ  **tham sá»‘ truyá»n cho helper Check**, khĂ´ng pháº£i ghi).
        //   â‡’ Ai cĂ²n gá»i `SerEngineerUpdate` (khĂ´ng `01`) thĂ¬ **sá»­a ká»¹ thuáº­t viĂªn khĂ´ng lan xuá»‘ng CSDL Ä‘áº¡i lĂ½**.
        // âª Äáº¿m guard theo luáº­t má»›i (#747 â€” cá»™ng cáº£ `this.Check*`): `_Create`/`_Create01` = 2 Â· `_Update`/`_Update01` = 3 Â·
        //   `_Delete` = 1 Â· `_Get01` = 0. Cáº·p create/update láº¡i chá»n Ä‘Ăºng hai guard khĂ¡c nhau (#404) â€” khuĂ´n Ä‘Ăºng láº§n thá»© ba.
        // đŸ“Œ Mini: bá»• sung `DELETE /api/engineers/{engineerNo}` (nguá»“n `_Delete` ghi cáº£ Main láº«n WH; Mini má»™t CSDL).
        app.MapDelete("/api/engineers/{engineerNo}", async (string engineerNo, AppDbContext db, ITenantContext t) =>
        {
            var no = engineerNo.Trim().ToUpperInvariant();
            var e = await db.ServiceEngineers.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.EngineerNo == no);
            // Nguá»“n `_Delete` cĂ³ guard `CheckExistEngineer` (Ä‘áº¿m theo luáº­t #747: `this.Check*` = 1) â‡’ mĂ£ láº¡ Bá» cháº·n.
            if (e is null) return Results.NotFound(new { engineerNo = no });
            db.ServiceEngineers.Remove(e);
            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                deleted = no,
                sourceCreate01LosesDealerRow = "nguon _Create01 dat DataRowState.Added cho dt_Engineer nhung SaveData(dt_Engineer_WH) => CSDL dai ly KHONG nhan dong nao; ban _Create cu thi dung",
                sourceUpdateOldGenSkipsDealer = "SerEngineerUpdate (khong 01) khong ghi _dbDealer lan nao",
            });
        }).RequireAuthorization();

        // ===== đŸ”´đŸ”´đŸ”´ #849 PARITY: `SerEngineer*` â€” **BA THáº¾ Há»† CHIA THEO LOáº I CLIENT**, vĂ  **TOĂN Tá»¬ Lá»ŒC NGÆ¯á»¢C NHAU GIá»®A HAI CĂ‚Y NGUá»’N** =====
        // Mini Ä‘Ă£ cĂ³ Ä‘á»§ `GET`/`POST`/`PUT`/`DELETE /api/engineers` â‡’ **vĂ²ng parity, KHĂ”NG tÄƒng bá»™ Ä‘áº¿m mĂ n**.
        //   `Service.cs:11773 Create` `166fd799` (11 tham sá»‘) Â· `:11973 Update` `7cc7fab5` Â· `:12302 Get` `a8b77c18`
        //   `:12474 Create01` `d68f5e1e` (**14** tham sá»‘) Â· `:12696 Update01` `9753593b` Â· `:12890 Get01` `0cff287d`
        //   `ZTemp.cs:23580 SerEngineerGet_New20190625`
        //
        // âª **BA THáº¾ Há»†, CHIA THEO Cá»”NG VĂ€O â€” KHĂ”NG PHáº¢I THEO THá»œI GIAN** (bá»• sung #845/#333):
        //   `HTCWSCarSv/WSCarSv.asmx.cs` Â· `â€¦20210208.cs` Â· `â€¦20210412.cs` Â· `TERP.WSCarSv/App_Code/WSCarSv.cs`
        //     â‡’ phÆ¡i **cáº£** `SerEngineer{Create,Update,Get}` **láº«n** `â€¦01` thĂ nh **hai `[WebMethod]` RIĂNG BIá»†T**.
        //   `HTCWSCarSvTab/WSCarSvTab.asmx.cs` (+ báº£n `.20210412`) â‡’ **chá»‰** `SerEngineerGet_New20190625`.
        //   â‡’ á» #845 hai vá» bá»c **cĂ¹ng tĂªn** trá» hai thĂ¢n khĂ¡c nhau (client khĂ´ng biáº¿t); á»Ÿ Ä‘Ă¢y **tĂªn khĂ¡c nhau**
        //     nĂªn client **tá»± chá»n**, cĂ²n **mĂ¡y tĂ­nh báº£ng** thĂ¬ bá»‹ khoĂ¡ vĂ o má»™t báº£n thá»© ba náº±m trong `ZTemp.cs`.
        //   â‡’ Váº­y "báº£n cĂ³ háº­u tá»‘ = báº£n má»›i" **vĂ ** "báº£n thÆ°á»ng = báº£n cÅ©" Ä‘á»u sai: ba báº£n lĂ  **ba giao diá»‡n song song**.
        //
        // đŸ”´đŸ”´ **Báº¢N THÆ¯á»œNG GHI THIáº¾U BA Cá»˜T so vá»›i `01`** (diff táº­p `Rows[0]["â€¦"]` cá»§a hai hĂ m `Create`):
        //   `01` ghi thĂªm `**IsEngineer**` Â· `**StartWorkDate**` Â· `**FinishWorkDate**` (vĂ  nháº­n thĂªm Ä‘Ăºng ba tham sá»‘
        //   cĂ¹ng tĂªn; ngoĂ i ra `alParamsCoupleError` cá»§a `01` cĂ³ thĂªm `"strGroupRID"`).
        //   â‡’ Ká»¹ thuáº­t viĂªn táº¡o qua `[WebMethod]` **`SerEngineerCreate`** (báº£n thÆ°á»ng, váº«n LIVE á»Ÿ cáº£ 4 vá» bá»c) náº±m trong
        //     báº£ng vá»›i **ba cá»™t áº¥y rá»—ng** â€” trong khi `SerEngineerGet01` **lá»c theo chĂ­nh ba cá»™t Ä‘Ă³**.
        //
        // đŸ”´đŸ”´đŸ”´ **HAI CĂ‚Y NGUá»’N DĂ™NG TOĂN Tá»¬ NGÆ¯á»¢C NHAU TRONG `SerEngineerGet01`** (diff chuáº©n hoĂ¡, khĂ¡c Ä‘Ăºng 2 dĂ²ng):
        //   laptop `V20`:
        //     `zzzzClauseWhere_strStartWorkDateConditionList  = "and sp.StartWorkDate **>=** " + â€¦;   //20120821`
        //     `zzzzClauseWhere_strFinishWorkDateConditionList = "and (sp.FinishWorkDate **<=** " + â€¦ + " or sp.FinishWorkDate is null)";  //20120821`
        //   mĂ¡y 150 `V20.2023.Release`:
        //     `â€¦ "and sp.StartWorkDate **<=** " + â€¦;`
        //     `â€¦ "and (sp.FinishWorkDate **>=** " + â€¦ + " or sp.FinishWorkDate is null)";`  (chĂº thĂ­ch ngĂ y Ä‘Ă£ bá»‹ gá»¡)
        //   â‡’ Muá»‘n tĂ¬m KTV **Ä‘ang lĂ m viá»‡c trong khoáº£ng** thĂ¬ phĂ©p giao Ä‘Ăºng lĂ  `StartWorkDate <= Äáº¿nNgĂ y` **vĂ **
        //     `(FinishWorkDate >= Tá»«NgĂ y hoáº·c chÆ°a nghá»‰)` â€” tá»©c **báº£n mĂ¡y 150 Ä‘Ăºng**, báº£n `V20` **ngÆ°á»£c**.
        //   â‡’ Báº£n `V20` tráº£ vá» KTV cĂ³ ngĂ y **vĂ o lĂ m sau** má»‘c vĂ  ngĂ y **nghá»‰ trÆ°á»›c** má»‘c â€” gáº§n nhÆ° **táº­p rá»—ng** hoáº·c
        //     Ä‘Ăºng nhá»¯ng ngÆ°á»i **khĂ´ng** lĂ m trong ká»³. ÄĂ¢y lĂ  **khĂ¡c biá»‡t nghiá»‡p vá»¥ tháº­t thá»© HAI** giá»¯a hai cĂ¢y nguá»“n
        //     (sau #844) â€” vĂ  láº§n nĂ y báº£n cÅ© **sai nghÄ©a**, khĂ´ng chá»‰ thiáº¿u nhĂ¡nh.
        //   đŸ“Œ ChĂº thĂ­ch `//20120821` cĂ²n sĂ³t á»Ÿ báº£n cÅ© lĂ  **dáº¥u váº¿t cá»§a láº§n sá»­a 2012**; báº£n 2023 gá»¡ chĂº thĂ­ch khi sá»­a láº¡i
        //     â‡’ Ä‘á»«ng dĂ¹ng chĂº thĂ­ch-ngĂ y Ä‘á»ƒ Ä‘oĂ¡n báº£n nĂ o má»›i.
        // đŸ“Œ Mini: `GET /api/engineers/workperiod` â€” lá»c theo **phĂ©p giao Ä‘Ăºng**, vĂ  tráº£ kĂ¨m sá»‘ KTV mĂ  **báº£n `V20` sáº½ bá» sĂ³t**.
        app.MapGet("/api/engineers/workperiod", async (AppDbContext db, ITenantContext t,
            DateTime? fromDate, DateTime? toDate, string? dealerCode) =>
        {
            var dl = (dealerCode ?? "").Trim();
            var all = await db.ServiceEngineers.Where(x => x.OrgId == t.OrgId)
                .Where(x => dl.Length == 0 || x.DealerCode == dl)
                .Select(x => new { x.Id, x.EngineerNo, x.EngineerName, x.GroupRID, x.IsEngineer,
                    x.DealerCode, x.StartWorkDate, x.FinishWorkDate, x.IsActive })
                .ToListAsync();
            var f = fromDate; var tt = toDate;
            // PHEP GIAO DUNG: StartWorkDate <= ToDate VA (FinishWorkDate >= FromDate hoac chua nghi).
            var items = all.Where(e => (tt == null || e.StartWorkDate == null || e.StartWorkDate <= tt)
                                    && (f == null || e.FinishWorkDate == null || e.FinishWorkDate >= f)).ToList();
            // Ban V20 dung toan tu NGUOC: StartWorkDate >= FromDate va (FinishWorkDate <= ToDate hoac null).
            var v20 = all.Where(e => (f == null || e.StartWorkDate == null || e.StartWorkDate >= f)
                                  && (tt == null || e.FinishWorkDate == null || e.FinishWorkDate <= tt)).ToList();
            var missedByV20 = items.Where(x => !v20.Any(y => y.Id == x.Id))
                .Select(x => new { x.EngineerNo, x.EngineerName, x.StartWorkDate, x.FinishWorkDate }).ToList();
            return Results.Ok(new
            {
                fromDate = f, toDate = tt, count = items.Count, items,
                v20WouldReturn = v20.Count, missedByV20Count = missedByV20.Count, missedByV20,
                twoTreesUseOppositeOperators = "#849 KHAC BIET NGHIEP VU THAT THU HAI giua hai cay nguon (sau #844), va lan nay ban cu SAI NGHIA chu khong chi thieu nhanh. SerEngineerGet01 â€” laptop V20: and sp.StartWorkDate >= ... va and (sp.FinishWorkDate <= ... or sp.FinishWorkDate is null), ca hai co chu thich //20120821; may 150 V20.2023.Release: and sp.StartWorkDate <= ... va and (sp.FinishWorkDate >= ... or is null), chu thich ngay da bi go. Muon tim KTV DANG LAM VIEC TRONG KHOANG thi phep giao dung la StartWorkDate <= DenNgay VA (FinishWorkDate >= TuNgay hoac chua nghi) => ban may 150 DUNG, ban V20 NGUOC: no tra ve KTV co ngay vao lam SAU moc va ngay nghi TRUOC moc â€” gan nhu tap rong hoac dung nhung nguoi KHONG lam trong ky",
                dateCommentIsNotAVersionSignal = "chu thich //20120821 con sot o ban cu la dau vet cua lan sua 2012; ban 2023 GO chu thich khi sua lai => dung dung chu thich-ngay de doan ban nao moi",
                threeGenerationsSplitByClientNotByTime = "BO SUNG #845/#333: HTCWSCarSv/WSCarSv.asmx.cs + hai ban .20210208/.20210412 + TERP.WSCarSv/App_Code/WSCarSv.cs deu phoi CA SerEngineer{Create,Update,Get} LAN ...01 thanh HAI WebMethod RIENG BIET; con HTCWSCarSvTab/WSCarSvTab.asmx.cs chi phoi SerEngineerGet_New20190625 (nam trong ZTemp.cs:23580). O #845 hai vo boc CUNG TEN tro hai than khac nhau (client khong biet); o day TEN KHAC NHAU nen client TU CHON, con MAY TINH BANG bi khoa vao ban thu ba => ba ban la BA GIAO DIEN SONG SONG, khong phai cu/moi",
                plainCreateWritesThreeFewerColumns = "diff tap Rows[0][...] cua hai ham Create: ban 01 ghi them IsEngineer, StartWorkDate, FinishWorkDate (va nhan them dung ba tham so cung ten; alParamsCoupleError cua 01 co them strGroupRID). Ky thuat vien tao qua WebMethod SerEngineerCreate (ban thuong, VAN LIVE o ca 4 vo boc) nam trong bang voi BA COT AY RONG â€” trong khi SerEngineerGet01 LOC THEO CHINH BA COT DO",
                twoMachinesVerified849 = "3B: Create 166fd799, Create01 d68f5e1e, Update01 9753593b KHOP ca hai may; Get01 lech (0cff287d vs d456912a) => diff chuan hoa cho DUNG HAI DONG toan tu nguoc nhau o tren",
            });
        }).RequireAuthorization();

        app.MapGet("/api/engineers", async (AppDbContext db, ITenantContext t, string? group, string? q,
            string? dealerCode, string? engineerNo, string? engineerName, string? engineerType,
            string? workingState) =>
        {
            var query = db.ServiceEngineers.Where(e => e.OrgId == t.OrgId);
            var groups = await db.GroupRepairs.Where(g => g.OrgId == t.OrgId).ToDictionaryAsync(g => g.Id, g => new { g.GroupRNo, g.GroupRName });
            if (!string.IsNullOrWhiteSpace(group))
            {
                // #421 lá»c nhĂ³m nháº­n GroupRID hoáº·c mĂ£ nhĂ³m (GroupRNo).
                long? gid = long.TryParse(group, out var gnum) ? gnum : groups.Where(kv => kv.Value.GroupRNo == group.Trim().ToUpperInvariant()).Select(kv => (long?)kv.Key).FirstOrDefault();
                query = query.Where(e => e.GroupRID == gid);
            }
            if (!string.IsNullOrWhiteSpace(q)) query = query.Where(e => e.EngineerName.Contains(q) || e.EngineerNo.Contains(q.ToUpper()));
            // #543 cĂ¡c bá»™ lá»c cĂ²n thiáº¿u cá»§a nguá»“n.
            if (!string.IsNullOrWhiteSpace(dealerCode)) query = query.Where(e => e.DealerCode == dealerCode!.Trim());
            if (!string.IsNullOrWhiteSpace(engineerNo)) query = query.Where(e => e.EngineerNo == engineerNo!.Trim().ToUpperInvariant());
            if (!string.IsNullOrWhiteSpace(engineerName)) query = query.Where(e => e.EngineerName.Contains(engineerName!.Trim()));
            if (!string.IsNullOrWhiteSpace(engineerType)) query = query.Where(e => e.IsEngineer == engineerType!.Trim());

            // #543 Luáº­t "Ä‘ang lĂ m / Ä‘Ă£ nghá»‰ hoáº·c chÆ°a lĂ m" â€” ba váº¿ / hai váº¿, so vá»›i NGĂ€Y Há»† THá»NG.
            var today = DateTime.Now.Date;
            var st = (workingState ?? "").Trim();
            if (st == "1")
                query = query.Where(e => e.StartWorkDate == null
                    || (e.StartWorkDate <= today && e.FinishWorkDate == null)
                    || (e.StartWorkDate <= today && e.FinishWorkDate >= today));
            else if (st == "2")
                query = query.Where(e => e.StartWorkDate > today
                    || (e.FinishWorkDate != null && e.FinishWorkDate < today));

            var rowsE = await query.OrderBy(e => e.EngineerNo).Take(500).AsNoTracking().ToListAsync();
            // #1497 (session-a) echo TypeEngineer = Mst_Staff.StaffName theo IsEngineer (nguá»“n join `sp.IsEngineer = ms.StaffCode`).
            var staffCodes = rowsE.Where(e => !string.IsNullOrWhiteSpace(e.IsEngineer)).Select(e => e.IsEngineer!).Distinct().ToList();
            var staffByCode = await db.MstStaffs.Where(s => s.OrgId == t.OrgId && staffCodes.Contains(s.StaffCode)).Select(s => new { s.StaffCode, s.StaffName }).ToListAsync();
            var items = rowsE.Select(e => new { e.EngineerNo, e.EngineerName, e.GroupRID,
                    groupRNo = e.GroupRID is { } g1 && groups.TryGetValue(g1, out var gr1) ? gr1.GroupRNo : null,     // dáº«n xuáº¥t hiá»ƒn thá»‹
                    groupRName = e.GroupRID is { } g2 && groups.TryGetValue(g2, out var gr2) ? gr2.GroupRName : null,
                    e.Note, e.IsActive, e.IsEngineer, e.StartWorkDate, e.FinishWorkDate, e.DealerCode, e.CreatedBy, e.LogLUDateTime, e.LogLUBy , TypeEngineer = staffByCode.FirstOrDefault(sx => sx.StaffCode == e.IsEngineer)?.StaffName }).ToList();   // #396 #421
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapPost("/api/engineers", async (EngineerDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user, string? partnerUserCode) =>
        {
            if (string.IsNullOrWhiteSpace(dto.EngineerNo) || string.IsNullOrWhiteSpace(dto.EngineerName))
                return Results.BadRequest(new { error = "Cáº§n EngineerNo vĂ  EngineerName." });
            var no = dto.EngineerNo.Trim().ToUpperInvariant();
            // đŸ”´ #250 PATTERN SAI: guard nĂ y dĂ¹ng `[^a-zA-Z0-9_-]` â€” **THIáº¾U dáº¥u cháº¥m**. Pattern tháº­t cá»§a nguá»“n
            //    (`FrmMdiBase.cs:46`) lĂ  `[^a-zA-Z0-9._-]` â‡’ mĂ£ cĂ³ dáº¥u cháº¥m (vd `NV.01`) bá»‹ cháº·n NHáº¦M.
            //    Nay dĂ¹ng helper chung `HasSpecialChar` Ä‘á»ƒ má»i nÆ¡i cĂ¹ng má»™t pattern.
            if (HasSpecialChar(no)) return Results.BadRequest(new { error = "MĂ£ nhĂ¢n viĂªn khĂ´ng Ä‘Æ°á»£c nháº­p kĂ½ tá»± Ä‘áº·c biá»‡t." });
            if (dto.StartWorkDate.HasValue && dto.FinishWorkDate.HasValue && dto.FinishWorkDate < dto.StartWorkDate)
                return Results.BadRequest(new { error = "NgĂ y báº¯t Ä‘áº§u lĂ m viá»‡c khĂ´ng Ä‘Æ°á»£c lá»›n hÆ¡n ngĂ y káº¿t thĂºc lĂ m viá»‡c." });
            var by = (partnerUserCode ?? "system").Trim();
            var now = DateTime.Now;
            // `SerEngineerCreate01` (BizCarSv.Service.cs:12474) gá»i `CheckExistEngineerNo(EngineerNo, DealerCode)` (:576) â‡’ nĂ©m
            // `Ser_EngineerNo_Exist` khi cáº·p khĂ³a Ä‘Ă£ cĂ³. TrÆ°á»›c Ä‘Ă¢y POST lĂ  UPSERT (nuá»‘t guard); sá»­a dá»¯ liá»‡u dĂ¹ng PUT /api/engineers/{engineerNo}.
            var dlrEng = string.IsNullOrWhiteSpace(dto.DealerCode) ? null : dto.DealerCode.Trim().ToUpperInvariant();
            var e = await db.ServiceEngineers.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.EngineerNo == no && (dlrEng == null || x.DealerCode == dlrEng));
            if (e is not null)
                return Results.BadRequest(new { error = "ErrCarSv.Ser_EngineerNo_Exist", message = "MĂ£ nhĂ¢n viĂªn Ä‘Ă£ tá»“n táº¡i.", engineerNo = no, dealerCode = dlrEng });
            var whoEng = user.Identity?.Name ?? "system";   // #396 Create01 ghi CreatedBy + LogLU*; Update01 ghi LogLU*
            e = new ServiceEngineer { OrgId = t.OrgId, EngineerNo = no, CreatedBy = whoEng, CreatedDate = DateTime.Now }; db.ServiceEngineers.Add(e);   // #1048
            e.LogLUDateTime = DateTime.Now; e.LogLUBy = whoEng; if (dto.DealerCode is not null) e.DealerCode = dto.DealerCode.Trim().ToUpperInvariant();
            // #421 GroupRID nhÆ° nguá»“n (rá»—ng â‡’ NULL, nguá»“n khĂ´ng kiá»ƒm nhĂ³m); GroupRCode cÅ© (mĂ£) váº«n nháº­n â‡’ Ä‘á»•i ra Id (mĂ£ khĂ´ng cĂ³ â‡’ 400).
            long? groupRID = dto.GroupRID;
            if (groupRID is null && !string.IsNullOrWhiteSpace(dto.GroupRCode))
            {
                var gc = dto.GroupRCode.Trim().ToUpperInvariant();
                var gr = await db.GroupRepairs.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.GroupRNo == gc);
                if (gr is null) return Results.BadRequest(new { error = $"NhĂ³m sá»­a chá»¯a {gc} khĂ´ng tá»“n táº¡i.", code = "Ser_GroupRepairNo_NotFound" });
                groupRID = gr.Id;
            }
            e.EngineerName = dto.EngineerName; e.GroupRID = groupRID; e.Note = dto.Note; e.IsActive = dto.IsActive ?? "1";
            e.IsEngineer = dto.IsEngineer; e.StartWorkDate = dto.StartWorkDate; e.FinishWorkDate = dto.FinishWorkDate; e.UpdatedAt = DateTime.Now;
            await db.SaveChangesAsync();
            return Results.Ok(new { e.EngineerNo, e.EngineerName, e.GroupRID, e.IsEngineer, e.StartWorkDate, e.FinishWorkDate, e.DealerCode });
        }).RequireAuthorization();


        // ===== YĂªu cáº§u bĂ¡o giĂ¡ phá»¥ tĂ¹ng (Req_PartPrice â€” port 1:1 FrmReq_PartPrice/Mng) =====
        // ===== đŸ”´ #238 XIN BĂO GIĂ PHá»¤ TĂ™NG â€” parity `Req_PartPrice` + `Req_PartPriceDtl` (DMSCarSv/TST) =====
        // Táº§ng ghi `Req_PartPriceService.cs:254` `Req_PartPrice_Save` gá»­i: ReqPartPriceNo Â· DealerCode Â· Description
        //   + bá»™ dĂ²ng, kĂ¨m **HAI cá»**: `strFlagIsDelete` vĂ  `strFlagIsCheck` (cá» thá»© hai chÆ°a port â€” ghi ná»£).
        // BÆ¯á»C 3B: POCO header md5 `35f57589` Â· POCO dĂ²ng `bf24ceeb` Â· Service `6fd0af13` â€” KHá»P 2 mĂ¡y.
        // đŸ”´ DĂ²ng cĂ³ `DMSPartCode` vĂ  `TSTPartCode` lĂ  HAI mĂ£ KHĂC NHAU â€” chĂ­nh lĂ  má»¥c Ä‘Ă­ch cá»§a mĂ n (Ă¡nh xáº¡ mĂ£).
        // ===== đŸ”´đŸ”´đŸ”´ #717 Äá»I CHIáº¾U `Req_PartPrice_Get` â€” VĂ’NG PARITY, KHĂ”NG TĂNH MĂ€N Má»I =====
        // Vá» bá»c `BizCarSv.SuggestPrice.cs:109-220` (md5 `b17a00a1`) â†’ thĂ¢n tháº­t `Req_PartPrice_Get**X**`
        // (`:222-422`, md5 `40441f51`). BÆ¯á»C 2: tĂªn hĂ m **0 hit** nhÆ°ng route `/api/reqpartprices` **Ä‘Ă£ cĂ³** (#238)
        // â‡’ theo luáº­t, **khĂ´ng viáº¿t má»›i** â€” vĂ¡ bá»™ lá»c/phĂ¢n trang vĂ  ghi cĂ¡c phĂ¡t hiá»‡n vĂ o chĂ­nh endpoint nĂ y.
        //
        // đŸ”´đŸ”´đŸ”´ **`ORDER BY` TRĂN `SELECT â€¦ INTO` â‡’ PHĂ‚N TRANG KHĂ”NG á»”N Äá»NH** (Ä‘Ăºng luáº­t #415):
        //     `select distinct **identity(bigint, 0, 1) MyIdxSeq**, rpp.ReqPartPriceNo`
        //     `**into #tbl_Req_PartPrice_Draft** â€¦ **order by** rpp.ReqPartPriceNo asc;`
        //   rá»“i trang Ä‘Æ°á»£c cáº¯t báº±ng `t.MyIdxSeq >= @nFilterRecordStart and t.MyIdxSeq <= @nFilterRecordEnd`.
        //   `ORDER BY` trong má»™t `SELECT â€¦ INTO` **khĂ´ng Ä‘Æ°á»£c báº£o Ä‘áº£m** quyáº¿t Ä‘á»‹nh thá»© tá»± gĂ¡n `IDENTITY`
        //   (SQL Server chá»‰ báº£o Ä‘áº£m táº­p káº¿t quáº£, khĂ´ng báº£o Ä‘áº£m thá»© tá»± chĂ¨n) â‡’ **hai láº§n gá»i cĂ¹ng tham sá»‘ cĂ³ thá»ƒ
        //   tráº£ vá» hai táº­p báº£n ghi khĂ¡c nhau**, trang 2 **láº·p hoáº·c bá» sĂ³t** so vá»›i trang 1.
        //   â ï¸ Trong thá»±c táº¿ SQL Server **thÆ°á»ng** tĂ´n trá»ng thá»© tá»± nĂ y â€” nĂªn Ä‘Ă¢y lĂ  báº«y **im láº·ng vĂ  khĂ´ng tĂ¡i hiá»‡n
        //     Ä‘á»u**; ghi Ä‘Ăºng má»©c "khĂ´ng Ä‘Æ°á»£c báº£o Ä‘áº£m", **khĂ´ng** kháº³ng Ä‘á»‹nh "cháº¯c cháº¯n sai".
        // đŸ”´đŸ”´ **`left join Req_PartPriceDtl` CHáº¾T CĂ“ ÄIá»€U KIá»†N** (dáº¡ng thá»© ba Ä‘Ă£ Ä‘á»‹nh danh á»Ÿ #707): má»‡nh Ä‘á» lá»c do
        //   ngÆ°á»i gá»i gá»­i Ä‘Æ°á»£c `BuildWhere` dá»±ng trĂªn **cáº£ hai** báº£ng (`rpp.` vĂ  `rppdt.`). Lá»c theo báº¥t ká»³ cá»™t nĂ o cá»§a
        //   báº£ng chi tiáº¿t â‡’ Ä‘iá»u kiá»‡n rÆ¡i vĂ o `WHERE` **trĂªn báº£ng LEFT** â‡’ **phiáº¿u KHĂ”NG cĂ³ dĂ²ng chi tiáº¿t biáº¿n máº¥t**.
        // đŸ”´đŸ”´ **HAI `inner join` SANG DANH Má»¤C á» CSDL KHĂC â€” Máº¤T DĂ’NG LĂC Äá»ŒC** (luáº­t #410):
        //   Â· khá»‘i Ä‘áº§u phiáº¿u: `inner join [_strConfig_DBName_Main].[dbo].**Mst_Dealer** md on rpp.DealerCode = md.DealerCode`
        //     â‡’ phiáº¿u cá»§a Ä‘áº¡i lĂ½ **khĂ´ng cĂ³ trong danh má»¥c** â‡’ **biáº¿n máº¥t khá»i danh sĂ¡ch**.
        //   Â· khá»‘i dĂ²ng: `inner join [...].**Mst_DeliveryForm** mdf on rppdt.DeliveryFormCode = mdf.DeliveryFormCode`
        //     â‡’ dĂ²ng cĂ³ hĂ¬nh thá»©c giao **láº¡** â‡’ **dĂ²ng biáº¿n máº¥t nhÆ°ng Äáº¦U PHIáº¾U VáºªN HIá»†N** â‡’ ngÆ°á»i dĂ¹ng tháº¥y phiáº¿u
        //       **thiáº¿u dĂ²ng**, khĂ´ng cĂ³ cáº£nh bĂ¡o nĂ o. ÄĂ¢y lĂ  háº­u quáº£ **náº·ng hÆ¡n** ca Ä‘áº¡i lĂ½.
        // đŸ”´ **THAM Sá» CHáº¾T `@Today`**: `alParamsCoupleSql` náº¡p `"@Today", DateTime.Today.ToString("yyyy-MM-dd")` nhÆ°ng
        //   token `@Today` xuáº¥t hiá»‡n **Ä‘Ăºng 1 láº§n** trong toĂ n hĂ m â€” chĂ­nh dĂ²ng khai bĂ¡o (Ä‘áº¿m theo luáº­t #669: **1** =
        //   khai bĂ¡o mĂ  **khĂ´ng cĂ³ Ä‘iá»ƒm dĂ¹ng**) â‡’ **khĂ´ng cĂ¢u SQL nĂ o dĂ¹ng**. VĂ´ háº¡i, nhÆ°ng lĂ  dáº¥u váº¿t má»™t bá»™ lá»c theo
        //   ngĂ y Ä‘Ă£ bá»‹ gá»¡ mĂ  quĂªn dá»n.
        // đŸ”´ **Khá»‘i `----- Clear for Debug:` Bá» COMMENT Cáº¢ HAI DĂ’NG `drop table`** â€” máº«u thá»© **sĂ¡u** cá»§a há» nĂ y
        //   (#698 Â· #699 Â· #703 Â· #707 Â· #709 Â· Ä‘Ă¢y).
        // âªâª **DÆ¯Æ NG TĂNH Lá»N â€” Má»†NH Äá»€ Lá»ŒC DO CLIENT Gá»¬I *KHĂ”NG* Bá» GHĂ‰P THĂ”**: tham sá»‘ `strFt_WhereClause` thoáº¡t
        //   nhĂ¬n lĂ  tiĂªm SQL toĂ n pháº§n, nhÆ°ng nĂ³ Ä‘i qua
        //     `CmUtils.SqlUtils.BuildWhere(**htSpCols**, strFt_WhereClause, "@p_", ref alParamsCoupleSql)`
        //   vá»›i `htSpCols` dá»±ng tá»« **schema tháº­t** cá»§a hai báº£ng qua `MyBuildHTSupportedColumns(_dbDealer, â€¦)`
        //   â‡’ **cá»™t pháº£i náº±m trong danh sĂ¡ch cho phĂ©p**, vĂ  giĂ¡ trá»‹ thĂ nh **SqlParameter `@p_â€¦`**.
        //   â‡’ **Äá»‘i láº­p hoĂ n toĂ n vá»›i #712/#713** (bake `'@DealerCode'` báº±ng `StringUtils.Replace`). CĂ¹ng má»™t táº§ng biz,
        //     **hai chuáº©n an toĂ n khĂ¡c háº³n nhau** â€” cáº§n ghi Ä‘á»ƒ khĂ´ng káº¿t luáº­n "cáº£ táº§ng Ä‘á»u bake".
        //   â ï¸ Váº«n cĂ²n ná»£ Ä‘Ă£ biáº¿t vá» `BuildWhere`: toĂ¡n tá»­ `in` khĂ´ng bá»c nhĂ¡y tá»«ng gĂ¢y vá»¡ cĂ¢u, `isnull` tá»«ng bá»‹ bá».
        // âª **Ă‚M TĂNH â€” phĂ¢n trang CĂ“ tham sá»‘ hoĂ¡ tháº­t**: `@nFilterRecordStart`/`@nFilterRecordEnd` lĂ  SqlParameter.
        // đŸ“Œ Â§12 hĂ¬nh dáº¡ng káº¿t quáº£: nguá»“n tráº£ **HAI báº£ng rá»i** (Ä‘áº§u phiáº¿u + dĂ²ng), má»—i báº£ng kĂ¨m `MyIdxSeq` Ä‘á»ƒ client tá»±
        //   ghĂ©p; **vĂ  má»™t báº£ng `Summary` chá»‰ chá»©a `Count(0) MyCount`** = **tá»•ng sá»‘ báº£n ghi TRÆ¯á»C khi cáº¯t trang**.
        //   Báº£n Mini trÆ°á»›c Ä‘Ă¢y **khĂ´ng** tráº£ tá»•ng â‡’ Ä‘Ă£ vĂ¡ (`total`).
        app.MapGet("/api/reqpartprices", async (AppDbContext db, ITenantContext t, string? dms, string? tst,
            string? reqNo, string? dealerCode, int? recordStart, int? recordCount) =>
        {
            var q = db.ReqPartPrices.Where(r => r.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(dms)) q = q.Where(r => r.DMSStatus == dms);
            if (!string.IsNullOrWhiteSpace(tst)) q = q.Where(r => r.TSTStatus == tst);
            // #717 GAP: nguá»“n cho lá»c theo Báº¤T Ká»² cá»™t nĂ o cá»§a Ä‘áº§u phiáº¿u/dĂ²ng qua `BuildWhere`;
            //   Mini má»Ÿ hai bá»™ lá»c hay dĂ¹ng nháº¥t, pháº§n cĂ²n láº¡i ghi ná»£.
            if (!string.IsNullOrWhiteSpace(reqNo)) q = q.Where(r => r.ReqNo == reqNo!.Trim());
            if (!string.IsNullOrWhiteSpace(dealerCode)) q = q.Where(r => r.DealerCode == dealerCode!.Trim());

            // Nguá»“n tráº£ báº£ng `Summary` = Count(0) TRÆ¯á»C khi cáº¯t trang.
            var total = await q.CountAsync();
            var skip = recordStart is > 0 ? recordStart!.Value : 0;
            var take = recordCount is > 0 and <= 2000 ? recordCount!.Value : 500;
            // Nguá»“n sáº¯p `ReqPartPriceNo asc` (trong SELECT INTO). Port sáº¯p XĂC Äá»NH rá»“i má»›i cáº¯t.
            var items = await q.OrderBy(r => r.ReqNo).ThenBy(r => r.Id).Skip(skip).Take(take).Select(r => new
            {
                r.ReqNo, r.DMSStatus, r.TSTStatus, r.CreatedAt, r.QuotedAt,
              // #238: 14 cá»™t bá»• sung cá»§a Ä‘áº§u phiáº¿u
              r.DealerCode, r.Description, r.TSTReqPartPriceID, r.TSTSentDate, r.IsUpdatePrice,
              r.CreateBy, r.ApprDTime, r.ApprBy, r.FinishDTime, r.FinishBy, r.LUDTime, r.LUBy,
              r.LogLUDateTime, r.LogLUBy,
                lines = db.ReqPartPriceLines.Count(l => l.OrgId == t.OrgId && l.ReqId == r.Id),
                quotedTotal = db.ReqPartPriceLines.Where(l => l.OrgId == t.OrgId && l.ReqId == r.Id).Sum(l => (decimal?)(l.ReqQty * l.QuotedPrice)) ?? 0
            }).ToListAsync();
            return Results.Ok(new
            {
                count = items.Count, total, skip, take, items,
                // ===== #717 =====
                orderByOnSelectIntoMakesPagingUnstable = "ORDER BY TREN SELECT â€¦ INTO => PHAN TRANG KHONG ON DINH (luat #415): select distinct identity(bigint, 0, 1) MyIdxSeq, rpp.ReqPartPriceNo INTO #tbl_Req_PartPrice_Draft â€¦ ORDER BY rpp.ReqPartPriceNo asc; roi trang duoc cat bang t.MyIdxSeq >= @nFilterRecordStart and <= @nFilterRecordEnd. ORDER BY trong mot SELECT â€¦ INTO KHONG DUOC BAO DAM quyet dinh thu tu gan IDENTITY (SQL Server chi bao dam tap ket qua, khong bao dam thu tu chen) => hai lan goi cung tham so co the tra ve hai tap ban ghi khac nhau, trang 2 LAP hoac BO SOT so voi trang 1. Thuc te SQL Server THUONG ton trong thu tu nay nen day la bay IM LANG VA KHONG TAI HIEN DEU; ghi dung muc khong-duoc-bao-dam, KHONG khang dinh chac chan sai",
                leftJoinDetailDiesConditionally = "left join Req_PartPriceDtl CHET CO DIEU KIEN (dang thu ba da dinh danh o #707): menh de loc do nguoi goi gui duoc BuildWhere dung tren CA HAI bang (rpp. va rppdt.). Loc theo bat ky cot nao cua bang chi tiet => dieu kien roi vao WHERE TREN BANG LEFT => phieu KHONG co dong chi tiet BIEN MAT",
                twoInnerJoinsToCatalogueInAnotherDb = "HAI inner join SANG DANH MUC O CSDL KHAC â€” MAT DONG LUC DOC (luat #410): khoi dau phieu inner join [Main].[dbo].Mst_Dealer md on rpp.DealerCode = md.DealerCode => phieu cua dai ly KHONG CO trong danh muc BIEN MAT khoi danh sach; khoi dong inner join [Main].[dbo].Mst_DeliveryForm mdf on rppdt.DeliveryFormCode = mdf.DeliveryFormCode => dong co hinh thuc giao LA thi DONG BIEN MAT NHUNG DAU PHIEU VAN HIEN => nguoi dung thay phieu THIEU DONG, khong co canh bao nao. Hau qua NANG HON ca dai ly",
                deadParameterToday = "THAM SO CHET @Today: alParamsCoupleSql nap (@Today, DateTime.Today.ToString(yyyy-MM-dd)) nhung token @Today xuat hien DUNG 1 LAN trong toan ham â€” chinh dong khai bao (dem theo luat #669: 1 = khai bao ma KHONG CO diem dung) => khong cau SQL nao dung. Vo hai, nhung la dau vet mot bo loc theo ngay da bi go ma quen don",
                clearForDebugCommentedSixthSample = "khoi ----- Clear for Debug: BI COMMENT CA HAI dong drop table â€” mau thu SAU cua ho nay (#698, #699, #703, #707, #709, day)",
                positiveClientWhereClauseIsNotConcatenatedRaw = "DUONG TINH LON â€” MENH DE LOC DO CLIENT GUI KHONG BI GHEP THO: tham so strFt_WhereClause thoat nhin la tiem SQL toan phan, nhung no di qua CmUtils.SqlUtils.BuildWhere(htSpCols, strFt_WhereClause, @p_, ref alParamsCoupleSql) voi htSpCols dung tu SCHEMA THAT cua hai bang qua MyBuildHTSupportedColumns(_dbDealer, â€¦) => cot phai nam trong danh sach cho phep, va gia tri thanh SqlParameter @p_â€¦. DOI LAP HOAN TOAN voi #712/#713 (bake @DealerCode bang StringUtils.Replace). Cung mot tang biz, HAI CHUAN AN TOAN KHAC HAN NHAU â€” can ghi de KHONG ket luan ca tang deu bake. Van con no da biet ve BuildWhere: toan tu in khong boc nhay tung gay vo cau, isnull tung bi bo",
                positivePagingIsProperlyParameterised = "AM TINH: phan trang CO tham so hoa that â€” @nFilterRecordStart/@nFilterRecordEnd la SqlParameter",
                resultShapeIsThreeTables = "Â§12 hinh dang ket qua: nguon tra HAI bang roi (dau phieu + dong), moi bang kem MyIdxSeq de client tu ghep; VA mot bang Summary chi chua Count(0) MyCount = TONG SO BAN GHI TRUOC KHI CAT TRANG. Ban Mini truoc day KHONG tra tong => da va (total)",
                remainingGap = "NO: nguon cho loc theo BAT KY cot nao cua Req_PartPrice/Req_PartPriceDtl qua BuildWhere; Mini moi mo reqNo + dealerCode ngoai dms/tst. Va Mini chua tra rieng hai bang theo dung hinh dang nguon (dang long dong trong dau phieu)",
            });
        }).RequireAuthorization();


        // ===== đŸ”´ #241 SAVE BA VAI cho `Req_PartPrice_Save` + giáº£i ná»£ cá» `FlagIsCheck` =====
        // Nguá»“n `BizCarSv.SuggestPrice.cs:604-1180` (md5 8aafd84f, 4213 dĂ²ng â€” khá»›p 2 mĂ¡y).
        // Ăp cĂ¹ng khuĂ´n Ä‘Ă£ port á»Ÿ #240 cho Ä‘Æ¡n Ä‘áº·t PT, NHÆ¯NG Ä‘Ă£ Äá»ŒC Láº I tá»«ng dĂ²ng â€” luáº­t khĂ¡c nhau:
        //  Â· Guard tráº¡ng thĂ¡i á»Ÿ Ä‘Ă¢y lĂ  `DMSReqPartPriceStatus` pháº£i `Pending` (khĂ´ng pháº£i OrderPartStatus).
        //  Â· Nguá»“n cĂ²n `Mst_Dealer_CheckDB(Exist=Yes, Active)` â‡’ **Ä‘áº¡i lĂ½ pháº£i tá»“n táº¡i VĂ€ Ä‘ang hoáº¡t Ä‘á»™ng**
        //    (Ä‘Æ¡n Ä‘áº·t PT á»Ÿ #240 KHĂ”NG cĂ³ guard nĂ y â€” chá»› suy sang nhau).
        //  Â· Guard Tá»ªNG DĂ’NG: `Mst_DeliveryForm_CheckDB(Exist=Yes, Active)` cho má»—i dĂ²ng, vĂ  `DMSPartCode` rá»—ng
        //    â‡’ "MĂ£ váº­t tÆ° khĂ´ng Ä‘Æ°á»£c Ä‘á»ƒ trá»‘ng!". DĂ²ng má»›i Ä‘áº·t `ReqPartPriceDtlStatus = Pending`.
        //
        // đŸ”´ GIáº¢I Ná»¢ `strFlagIsCheck` (ghi á»Ÿ #238) â€” vĂ  nĂ³ lĂ  má»™t cĂ¡i báº«y TĂN BIáº¾N:
        //     `bool bIsCheck = StringEqual(objFlagIsCheck, TConst.Flag.No);`   (:605)
        //   â‡’ `bIsCheck` báº­t khi cá» = **"N"**, KHĂ”NG pháº£i "Y". TĂªn biáº¿n ngÆ°á»£c nghÄ©a giĂ¡ trá»‹.
        //   Khá»‘i `if (!bIsDelete && bIsCheck)` (:1140) kiá»ƒm: cĂ³ dĂ²ng nĂ o mĂ  `DMSPartCode` khá»›p
        //   `TST_Mst_Part.TSTPartCode` **vĂ  `TSTPrice > 0`** thĂ¬ nĂ©m
        //   "MĂ£ váº­t tÆ°/GiĂ¡ bĂ¡n Ä‘Ă£ cĂ³ trong há»‡ thá»‘ng báº¡n kiá»ƒm tra láº¡i thĂ´ng tin!"
        //   â‡’ nghiá»‡p vá»¥: **khĂ´ng cho xin bĂ¡o giĂ¡ thá»© ÄĂƒ CĂ“ GIĂ**.
        app.MapPost("/api/reqpartprices", async (ReqPartPriceDto dto, AppDbContext db, ITenantContext t,
            System.Security.Claims.ClaimsPrincipal user) =>
        {
            var isDelete = string.Equals(dto.FlagIsDelete, "Y", StringComparison.OrdinalIgnoreCase);
            var reqNoIn = (dto.ReqPartPriceNo ?? "").Trim().ToUpperInvariant();

            ReqPartPrice? existing = reqNoIn.Length == 0 ? null
                : await db.ReqPartPrices.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.ReqNo == reqNoIn);

            // XoĂ¡ thá»© chÆ°a tá»“n táº¡i â‡’ nguá»“n goto Done = THĂ€NH CĂ”NG im láº·ng (khĂ´ng 404).
            if (existing is null && isDelete)
                return Results.Ok(new { reqNo = reqNoIn, deleted = true, note = "YC khĂ´ng tá»“n táº¡i â€” xoĂ¡ coi nhÆ° thĂ nh cĂ´ng (Ä‘Ăºng nguá»“n)." });

            // ÄĂ£ tá»“n táº¡i â‡’ chá»‰ Ä‘á»¥ng Ä‘Æ°á»£c khi DMS cĂ²n "P".
            if (existing is not null && existing.DMSStatus != "P")
                return Results.BadRequest(new { error = "Chá»‰ sá»­a/xoĂ¡ Ä‘Æ°á»£c YC bĂ¡o giĂ¡ Ä‘ang Má»›i táº¡o.", dmsStatus = existing.DMSStatus });

            if (isDelete)
            {
                var oldL = await db.ReqPartPriceLines.Where(l => l.OrgId == t.OrgId && l.ReqId == existing!.Id).ToListAsync();
                db.ReqPartPriceLines.RemoveRange(oldL);
                db.ReqPartPrices.Remove(existing!);
                await db.SaveChangesAsync();
                return Results.Ok(new { reqNo = reqNoIn, deleted = true, removedLines = oldL.Count });
            }

            // Äáº¡i lĂ½ pháº£i tá»“n táº¡i + Ä‘ang hoáº¡t Ä‘á»™ng (Mst_Dealer_CheckDB, :669).
            if (!string.IsNullOrWhiteSpace(dto.DealerCode))
            {
                var dlr = await db.Dealers.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DealerCode == dto.DealerCode!.Trim());
                if (dlr is null) return Results.BadRequest(new { error = $"Äáº¡i lĂ½ {dto.DealerCode} khĂ´ng tá»“n táº¡i." });
                if (dlr.FlagActive != "1") return Results.BadRequest(new { error = $"Äáº¡i lĂ½ {dto.DealerCode} Ä‘ang ngá»«ng hoáº¡t Ä‘á»™ng." });
            }

            // ===== đŸ”´ #258 MĂ” Táº¢ > 400 â€” `MSG_WARNING_REMARK` =====
            // `FrmReq_PartPriceMng.cs:846-853` kiá»ƒm `Req_PartPrice.Description` dĂ i **> 400** khi sá»­a trĂªn lÆ°á»›i.
            // Port cÅ© (#238/#241) KHĂ”NG cĂ³ guard nĂ o cho `Description` cá»§a YC bĂ¡o giĂ¡ â‡’ GAP, nay vĂ¡.
            //
            // â ï¸ MĂ‚U THUáºªN NGÆ¯á» NG trong chĂ­nh nguá»“n â€” Ä‘Ă£ kiá»ƒm cáº£ 4 nÆ¡i dĂ¹ng `MSG_WARNING_REMARK`:
            //   Â· `Req_PartPrice.Description`            : **400** (FrmReq_PartPriceMng:852)      â† port á»Ÿ Ä‘Ă¢y
            //   Â· `Ser_OrderComplain.Description`        : **400** á»Ÿ lÆ°á»›i (FrmSer_OrderComplainMng:781)
            //     nhÆ°ng **256** á»Ÿ form chi tiáº¿t (#233, `iLength`) â‡’ giá»¯ **256** (cháº·t hÆ¡n, Ä‘Ă£ port Ä‘Ăºng).
            //   Â· `Ser_SupplierPayment.Description`      : **400** á»Ÿ lÆ°á»›i (FrmSer_SupplierPaymentMng:760)
            //     nhÆ°ng **1000** á»Ÿ form nháº­p (#237) â‡’ giá»¯ **1000** (Ä‘Æ°á»ng nháº­p chĂ­nh, Ä‘Ă£ port Ä‘Ăºng).
            //   Â· `Ser_Order_PartDtl.Remark`             : **400** (FrmSer_SupplierPayment:1426)
            //   â‡’ nguá»“n cĂ³ HAI Ä‘Æ°á»ng nháº­p cho cĂ¹ng cá»™t vá»›i NGÆ¯á» NG KHĂC NHAU; API lĂ  má»™t cá»­a duy nháº¥t nĂªn giá»¯
            //     ngÆ°á»¡ng cá»§a **Ä‘Æ°á»ng nháº­p chĂ­nh**, khĂ´ng tá»± siáº¿t xuá»‘ng má»©c cá»§a lÆ°á»›i sá»­a nhanh.
            if (!string.IsNullOrEmpty(dto.Description) && dto.Description!.Trim().Length > 400)
                return Results.BadRequest(new { error = "Ghi chĂº khĂ´ng Ä‘Æ°á»£c > 400 kĂ½ tá»±" });

            var lines = (dto.Lines ?? new()).Where(l => !string.IsNullOrWhiteSpace(l.PartCode) && l.ReqQty > 0).ToList();
            if (lines.Count == 0) return Results.BadRequest(new { error = "LÆ°á»›i thĂ´ng tin váº­t tÆ° trá»‘ng" });

            // ===== đŸ”´ #248 GUARD Tá»ªNG DĂ’NG cá»§a FORM â€” `FrmReq_PartPrice_Detail.checkForm()` =====
            // Nguá»“n `Views/TST/FrmReq_PartPrice_Detail.cs:337-416` (md5 `f0de0f9a` â€” KHá»P 2 mĂ¡y).
            // #241 má»›i port guard cá»§a BIZ (mĂ£ rá»—ng + hĂ¬nh thá»©c giao hĂ ng tá»“n táº¡i). Form cĂ²n **5 guard ná»¯a**
            // mĂ  biz KHĂ”NG cĂ³ â€” Ä‘Ăºng lá»›p "hai táº§ng lá»‡ch nhau" (luáº­t `C0-trecentesimusseptuagesimusseptimus`):
            //   Â· `DMSPartCode`: kĂ½ tá»± Ä‘áº·c biá»‡t Â· **> 24** kĂ½ tá»±
            //   Â· `VieName`: **> 192** (chá»‰ kiá»ƒm khi CĂ“ nháº­p)
            //   Â· `VINCode`: kĂ½ tá»± Ä‘áº·c biá»‡t Â· **> 24** (chá»‰ kiá»ƒm khi CĂ“ nháº­p)
            //   Â· `Remark`: **> 254** (chá»‰ kiá»ƒm khi CĂ“ nháº­p)
            // â ï¸ Ba ngÆ°á»¡ng 24/192/254 lĂ  cá»§a RIĂNG mĂ n nĂ y â€” khĂ´ng suy sang mĂ n khĂ¡c
            //    (luáº­t `C0-trecentesimussexagesimus`).
            // â ï¸ LÆ°á»›i rá»—ng â‡’ "LÆ°á»›i thĂ´ng tin váº­t tÆ° trá»‘ng" (nguá»“n :415) â€” port cÅ© bĂ¡o cĂ¢u khĂ¡c, nay giá»¯ Ä‘Ăºng nguá»“n
            //    á»Ÿ guard Ä‘áº¿m dĂ²ng phĂ­a trĂªn.
            // Guard Tá»ªNG DĂ’NG (nguá»“n quĂ©t vĂ²ng for, biz :872-905 + form :341-408).
            foreach (var l in lines)
            {
                if (string.IsNullOrWhiteSpace(l.PartCode))
                    return Results.BadRequest(new { error = "MĂ£ váº­t tÆ° khĂ´ng Ä‘Æ°á»£c Ä‘á»ƒ trá»‘ng!" });
                var pc = l.PartCode.Trim();
                if (HasSpecialChar(pc))
                    return Results.BadRequest(new { error = "MĂ£ váº­t tÆ° khĂ´ng Ä‘Æ°á»£c phĂ©p chá»©a cĂ¡c kĂ½ tá»± Ä‘áº·c biá»‡t", partCode = pc });
                if (pc.Length > 24)
                    return Results.BadRequest(new { error = "MĂ£ váº­t tÆ° khĂ´ng Ä‘Æ°á»£c > 24 kĂ½ tá»±", partCode = pc });
                if (!string.IsNullOrWhiteSpace(l.PartName) && l.PartName!.Trim().Length > 192)
                    return Results.BadRequest(new { error = "TĂªn váº­t tÆ° khĂ´ng Ä‘Æ°á»£c > 192 kĂ½ tá»±", partCode = pc });
                if (!string.IsNullOrWhiteSpace(l.VINCode))
                {
                    var vin = l.VINCode!.Trim();
                    if (HasSpecialChar(vin))
                        return Results.BadRequest(new { error = "Sá»‘ VIN khĂ´ng Ä‘Æ°á»£c phĂ©p chá»©a cĂ¡c kĂ½ tá»± Ä‘áº·c biá»‡t", partCode = pc });
                    if (vin.Length > 24)
                        return Results.BadRequest(new { error = "VIN khĂ´ng Ä‘Æ°á»£c > 24 kĂ½ tá»±", partCode = pc });
                }
                if (!string.IsNullOrWhiteSpace(l.Remark) && l.Remark!.Trim().Length > 254)
                    return Results.BadRequest(new { error = "Ghi chĂº khĂ´ng Ä‘Æ°á»£c > 254 kĂ½ tá»±", partCode = pc });

                // đŸ”´ Form Báº®T BUá»˜C hĂ¬nh thá»©c Ä‘áº·t hĂ ng á»Ÿ Tá»ªNG DĂ’NG (:377-381) â€” biz chá»‰ kiá»ƒm khi cĂ³ giĂ¡ trá»‹.
                if (string.IsNullOrWhiteSpace(l.DeliveryFormCode))
                    return Results.BadRequest(new { error = "ChÆ°a chá»n hĂ¬nh thá»©c Ä‘áº·t hĂ ng", partCode = pc });
                if (!string.IsNullOrWhiteSpace(l.DeliveryFormCode))
                {
                    var dfc = l.DeliveryFormCode!.Trim().ToUpperInvariant();
                    var df = await db.Masters.FirstOrDefaultAsync(m => m.OrgId == t.OrgId && m.Category == "DeliveryForm" && m.Code == dfc);
                    if (df is null || df.Status != "1")
                        return Results.BadRequest(new { error = $"HĂ¬nh thá»©c giao hĂ ng {dfc} khĂ´ng tá»“n táº¡i hoáº·c Ä‘Ă£ ngá»«ng.", partCode = l.PartCode });
                }
            }

            // đŸ”´ Cá» FlagIsCheck: báº­t kiá»ƒm khi giĂ¡ trá»‹ = "N" (Ä‘Ăºng nguá»“n, tĂªn biáº¿n ngÆ°á»£c nghÄ©a).
            if (string.Equals(dto.FlagIsCheck, "N", StringComparison.OrdinalIgnoreCase))
            {
                var codes = lines.Select(l => l.PartCode.Trim().ToUpperInvariant()).ToList();
                var priced = await db.TstParts
                    .Where(p => p.OrgId == t.OrgId && codes.Contains(p.TSTPartCode) && p.TSTPrice > 0)
                    .Select(p => new { p.TSTPartCode, p.TSTPrice })
                    .FirstOrDefaultAsync();
                if (priced is not null)
                    return Results.BadRequest(new
                    {
                        error = "MĂ£ váº­t tÆ°/GiĂ¡ bĂ¡n Ä‘Ă£ cĂ³ trong há»‡ thá»‘ng báº¡n kiá»ƒm tra láº¡i thĂ´ng tin!",
                        dmsPartCode = priced.TSTPartCode, tstPrice = priced.TSTPrice,
                    });
            }

            var no = existing?.ReqNo ?? (reqNoIn.Length > 0 ? reqNoIn : "RQ" + DateTime.Now.ToString("yyMMddHHmmss"));
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var r = new ReqPartPrice
            {
                OrgId = t.OrgId, ReqNo = no,
                DMSStatus = "P", TSTStatus = "1",   // nguá»“n set TST=1 (Chá» duyá»‡t) ngay khi táº¡o
                // #238: 3 trÆ°á»ng mĂ  `Req_PartPrice_Save` gá»­i lĂªn + váº¿t ghi
                DealerCode = dto.DealerCode, Description = dto.Description,
                CreateBy = who, LogLUDateTime = DateTime.Now, LogLUBy = who,
            };
            if (existing is not null)
            {
                // Sá»¬A: giá»¯ NGUYĂN CreateDTime/CreateBy cá»§a báº£n ghi cÅ© (:656-657), thay trá»n bá»™ dĂ²ng.
                r.Id = existing.Id;
                r.CreatedAt = existing.CreatedAt;
                r.CreateBy = existing.CreateBy;
                db.Entry(existing).CurrentValues.SetValues(r);
                var oldL = await db.ReqPartPriceLines.Where(l => l.OrgId == t.OrgId && l.ReqId == existing.Id).ToListAsync();
                db.ReqPartPriceLines.RemoveRange(oldL);
                await db.SaveChangesAsync();
                r = existing;
            }
            else { db.ReqPartPrices.Add(r); await db.SaveChangesAsync(); }
            foreach (var l in lines)
                db.ReqPartPriceLines.Add(new ReqPartPriceLine
                {
                    OrgId = t.OrgId, ReqId = r.Id, ReqPartPriceNo = no,
                    PartCode = l.PartCode.Trim().ToUpperInvariant(), PartName = l.PartName,
                    ReqQty = l.ReqQty, QuotedPrice = 0,
                    // #238: 6 cá»™t bá»• sung cá»§a dĂ²ng. â ï¸ `TSTPartCode`/`DateEffect` do phĂ­a TST Ä‘iá»n khi bĂ¡o giĂ¡,
                    //    KHĂ”NG nháº­n lĂºc táº¡o (giá»‘ng `QuotedPrice` vá»‘n Ä‘á»ƒ 0).
                    DeliveryFormCode = l.DeliveryFormCode, VINCode = l.VINCode, Remark = l.Remark,
                    ReqPartPriceDtlStatus = "P",
                    LogLUDateTime = DateTime.Now, LogLUBy = who,
                });
            await db.SaveChangesAsync();
            return Results.Ok(new { r.ReqNo, lines = lines.Count, dmsStatus = r.DMSStatus });
        }).RequireAuthorization();


        // #727 `Mst_CarModelStd_Update` (`:3646`) â€” port 1:1 ká»ƒ cáº£ viá»‡c **viáº¿t hoa** `ModelName`/`Remark`.
        app.MapPut("/api/carmodelstds/{code}", async (string code, CarModelStdDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var who = user.Identity?.Name ?? "system";
            var now = DateTime.Now;
            // Nguá»“n: SqlUtils.StandardizeParam(x) == Convert.ToString(x).Trim().ToUpper()
            static string StandardizeParam(object? v) => Convert.ToString(v ?? "")!.Trim().ToUpperInvariant();

            var modelCode = StandardizeParam(code);      // giá»‘ng `_Add`: mĂ£ luĂ´n viáº¿t hoa â‡’ nháº¥t quĂ¡n
            var modelName = StandardizeParam(dto.ModelName);   // đŸ”´ KHĂC `_Add` (`_Add` chá»‰ `.Trim()`)

            // Nguá»“n `_Update` CHá»ˆ kiá»ƒm ModelName rá»—ng (khĂ´ng kiá»ƒm ModelCode rá»—ng â€” CheckDB báº¯t há»™).
            if (modelName.Length == 0)
                return Results.BadRequest(new { error = "ErrCarSv.Mst_CarModelStd_Update_InvalidModelName", message = "TĂªn model khĂ´ng há»£p lá»‡." });
            if (!string.IsNullOrWhiteSpace(dto.FlagActive) && dto.FlagActive != "0" && dto.FlagActive != "1")
                return Results.BadRequest(new { error = "ErrHTC.CommonAppData_InvalidFlagActiveMstMaintainNotMatch", message = "Cá» hoáº¡t Ä‘á»™ng khĂ´ng há»£p lá»‡." });

            var row = await db.CarModelStds.Where(x => x.OrgId == t.OrgId && x.ModelCode == modelCode)
                .OrderBy(x => x.Id).FirstOrDefaultAsync();
            if (row is null)
                return Results.NotFound(new
                {
                    error = "ErrCarSv.Mst_CarModelStd_CheckDB_ModelCodeNotFound", modelCode,
                    emptyModelCodeIsCaughtHereNotByItsOwnGuard = modelCode.Length == 0,
                });

            var nameChangedOnlyByCasing = row.ModelName != null
                && !string.Equals(row.ModelName, modelName, StringComparison.Ordinal)
                && string.Equals(row.ModelName, modelName, StringComparison.OrdinalIgnoreCase);

            row.ModelName = modelName;
            if (!string.IsNullOrWhiteSpace(dto.FlagActive)) row.FlagActive = dto.FlagActive!.Trim();
            row.LogLUDateTime = now;
            row.LogLUBy = who;
            row.UpdatedAt = now;
            await db.SaveChangesAsync();

            return Results.Ok(new
            {
                row.Id, row.ModelCode, row.ModelName, row.Remark, row.FlagActive,
                row.CreatedDate, row.CreatedBy, row.LogLUDateTime, row.LogLUBy, row.CreatedAt, row.UpdatedAt,
                updated = true,
                nameChangedOnlyByCasing,
                // ===== #727 (Ä‘Ă£ Ä‘Ă­nh chĂ­nh #427) =====
                updateUppercasesNameButAddDoesNot = "CHI ModelName bi viet hoa khi SUA, giu nguyen khi THEM: _Add dung string.Format({0}, objModelName).Trim() (giu nguyen chu), _Update dung SqlUtils.StandardizeParam(objModelName) = Convert.ToString(x).Trim().ToUpper(). Da mo dinh nghia CA HAI ban (CommonUtils/DataUtils.cs:1200 va TERP.Utils/Utils.cs:222) â€” GIONG HET NHAU. => them Santa Fe thi luu Santa Fe; sau do SUA BAT KY TRUONG NAO => ModelName thanh SANTA FE => MAT DU LIEU HIEN THI, IM LANG, DO CHINH THAO TAC SUA. ModelCode thi CA HAI ham deu StandardizeParam => nhat quan. Da do bang nameChangedOnlyByCasing. (#427: Remark KHONG bi anh huong â€” xem ghi chu rieng o tren, _Update khong ghi Remark xuong DB.)",
                guardCountsDifferAcrossThreeWriters = "#404 â€” SO GUARD LECH HAN (dem CMyException.Raise): _Add = 2, _Update = 1, _Delete = 0. _Add kiem ModelCode rong VA ModelName rong roi CheckDB(Flag.No) = khong duoc ton tai; _Update CHI kiem ModelName rong roi CheckDB(Flag.Yes) = phai ton tai (ModelCode rong KHONG LOT vi CheckDB se khong tim thay => nem NotFound, TINH CO AN TOAN, chi khac THONG DIEP â€” dung khuon #689); _Delete KHONG co validate rieng nao, chi CheckDB(Flag.Yes) voi strFlagActiveListToCheck = '' => XOA DUOC CA ban ghi dang ngung lan dang hoat dong",
                updateTakesExtraParams = "_Update nhan them objFt_Cols_Upd (danh sach cot duoc phep cap nhat) va objFlagActive ma _Add khong co => cung khuon chi-ghi-cot-duoc-chi-dinh o #714 (alEffectiveColumn), va CHI SUA MOI DOI DUOC TRANG THAI HOAT DONG â€” giong het ket luan #715 cho ProcessCustomer*",
                negativeCommentedDsDataIsResidue = "AM TINH: khoi dsData bi comment trong _Update (//DataSet dsData = TUtils.CUtils.StdDS(...)) la TAN DU, khong phai tinh nang bi tat â€” dem dsData trong toan ham chi ra cac dong da comment (dung luat #719)",
            });
        }).RequireAuthorization();


        // ===== đŸ”´đŸ”´đŸ”´ #726 DANH Má»¤C VINâ†”MODEL `Mst_VINModelOrginal_Get/_Import/_Delete/_Update` â€” TRáº¢ Ná»¢ #691 =====
        // `BizCarSv.Master.cs` â€” `_Get` :9113-9237 md5 `3235b1dc` Â· `_Delete` :9384-9507 md5 `429708dc` Â·
        // `_Import` :9509-9736 md5 `62e8c2df` Â· `_Update` :9738-9865 md5 `5289191d`.
        // â†’ `GET /api/mstvinmodelorginals/search`, `POST /api/mstvinmodelorginals/import`,
        //   `DELETE /api/mstvinmodelorginals/{vinCode}`.
        // đŸ“Œ Báº£ng Ä‘Ă£ Ä‘Æ°á»£c táº¡o á»Ÿ lÆ°á»£t trÆ°á»›c (entity `MstVinModelOrginal`, giá»¯ nguyĂªn **lá»—i chĂ­nh táº£** `Orginal`),
        //   nhÆ°ng **bá»‘n hĂ m CRUD thĂ¬ chÆ°a port** â€” grep cáº£ bá»‘n tĂªn Ä‘á»u **0 hit**.
        //
        // đŸ”´đŸ”´đŸ”´ **TRáº¢ Ná»¢ #691 â€” "hai báº£n `Mst_VINModelOrginal` Main vs WH cĂ³ lá»‡ch khĂ´ng?" â‡’ CĂ“, VĂ€ ÄĂ‚Y LĂ€ CÆ  CHáº¾**:
        //   `_Delete` **má»Ÿ transaction `_dbWH`** (`BeginTransaction`) vĂ  **commit `_dbWH`** (`CommitSafety`), nhÆ°ng cĂ¢u
        //   `delete t from Mst_VINModelOrginal t â€¦` chá»‰ cháº¡y qua **`_dbMain.ExecQuery`** â€” `_dbWH` **khĂ´ng há» Ä‘Æ°á»£c ghi**.
        //   â‡’ XoĂ¡ má»™t mĂ£ VIN â‡’ **máº¥t á»Ÿ Main, CĂ’N NGUYĂN á»Ÿ WH** â‡’ hai báº£n danh má»¥c **lá»‡ch dáº§n theo má»—i láº§n xoĂ¡**.
        //   đŸ”´ `_Import` cÅ©ng váº­y: má»Ÿ transaction cáº£ `_dbMain` láº«n `_dbWH`, commit cáº£ hai, nhÆ°ng Ä‘áº¿m
        //     `_dbWH.SaveData|ExecQuery` trong toĂ n hĂ m = **0** â‡’ **chá»‰ ghi Main**.
        //   â‡’ **Cáº£ hai Ä‘Æ°á»ng ghi Ä‘á»u bá» quĂªn WH**, trong khi transaction WH váº«n Ä‘Æ°á»£c má»Ÿ/commit â‡’ **trĂ´ng nhÆ° cĂ³ Ä‘á»“ng bá»™**.
        //     CĂ¹ng há» #710/#711 (transaction má»Ÿ rá»“i bá») nhÆ°ng á»Ÿ Ä‘Ă¢y háº­u quáº£ lĂ  **dá»¯ liá»‡u danh má»¥c lá»‡ch tháº­t**.
        // đŸ”´đŸ”´đŸ”´ **THá»¨ Tá»° GUARD SAI â‡’ MĂƒ Lá»–I "KHĂ”NG ÄÆ¯á»¢C Äá»‚ TRá»NG" LĂ€ GUARD CHáº¾T** (`_Import`):
        //     `if (strVINCode.Length != 4 && strVINCode.Length != 5) throw â€¦**InvalidVINCode_Length**;`   â† cháº¡y TRÆ¯á»C
        //     â€¦ `if (StringUtils.IsEmpty(strVINCode))              throw â€¦**VinCodeNotEmty**;`          â† khĂ´ng bao giá» tá»›i
        //   Chuá»—i rá»—ng cĂ³ `Length = 0` â‡’ `0 != 4 && 0 != 5` â‡’ **true** â‡’ nĂ©m lá»—i **Ä‘á»™ dĂ i** ngay.
        //   â‡’ `Mst_VINModelOrginal_Import_VinCodeNotEmty` **khĂ´ng bao giá» Ä‘Æ°á»£c nĂ©m**; ngÆ°á»i Ä‘á»ƒ trá»‘ng mĂ£ VIN nháº­n thĂ´ng
        //     bĂ¡o *"Ä‘á»™ dĂ i khĂ´ng há»£p lá»‡"*. CĂ¹ng há» #725 (mĂ£ lá»—i khĂ´ng bao giá» nĂ©m) nhÆ°ng nguyĂªn nhĂ¢n lĂ  **THá»¨ Tá»° GUARD**,
        //     khĂ´ng pháº£i toĂ¡n tá»­. â ï¸ Hai guard `ModelCode`/`OrginalCode` thĂ¬ **khĂ´ng** dĂ­nh vĂ¬ khĂ´ng cĂ³ kiá»ƒm Ä‘á»™ dĂ i.
        // đŸ”´đŸ”´đŸ”´ **KIá»‚M TRĂ™NG CHá»ˆ THEO `VINCode` TRONG KHI KHOĂ NGHIá»†P Vá»¤ LĂ€ Bá»˜ BA**:
        //     `GetTableContents(_dbMain, "Mst_VINModelOrginal", **"top 1 *"**, "", "VINCode", "=", strVINCode)`
        //   â‡’ Nháº­p dĂ²ng **cĂ¹ng `VINCode` nhÆ°ng khĂ¡c `ModelCode`/`OrginalCode`** sáº½ **GHI ÄĂˆ** dĂ²ng cÅ© thay vĂ¬ thĂªm má»›i
        //     â‡’ **máº¥t Ă¡nh xáº¡ cÅ©, im láº·ng**. VĂ  `"top 1 *"` **khĂ´ng `ORDER BY`** â‡’ náº¿u Ä‘Ă£ lá»¡ cĂ³ nhiá»u dĂ²ng cĂ¹ng `VINCode`
        //     thĂ¬ ghi Ä‘Ă¨ **dĂ²ng báº¥t ká»³** (#411/#415).
        // đŸ”´đŸ”´ **`throw` GIá»®A VĂ’NG Láº¶P â‡’ IMPORT Dá» DANG NHÆ¯NG CĂ“ TRANSACTION Cá»¨U**: má»—i dĂ²ng há»ng lĂ  `throw` ngay, trong
        //   khi `SaveData` Ä‘Ă£ cháº¡y cho cĂ¡c dĂ²ng **trÆ°á»›c Ä‘Ă³**. âª `bNeedTransaction_Main = true` â‡’ `RollbackSafety` á»Ÿ
        //   `catch` **cá»©u Ä‘Æ°á»£c** â€” nhÆ°ng ngÆ°á»i dĂ¹ng **khĂ´ng biáº¿t dĂ²ng nĂ o há»ng** vĂ¬ thĂ´ng bĂ¡o chá»‰ cĂ³ mĂ£ VIN.
        // đŸ”´đŸ”´ **Báº¤T Äá»I Xá»¨NG `Trim()`**: `itemrow["VINCode"].ToString().**Trim()**` nhÆ°ng `ModelCode` vĂ  `OrginalCode`
        //   **khĂ´ng** `.Trim()` â‡’ khoáº£ng tráº¯ng thá»«a Ä‘i tháº³ng vĂ o danh má»¥c. ÄĂºng há» #718 (khá»‘i `.Trim()` bá»‹ comment).
        // đŸ”´ **Háº°NG â‰  GIĂ TRá» (Ä‘Ă£ má»Ÿ)**: `regex` khĂ´ng khai bĂ¡o trong hĂ m â€” nĂ³ lĂ  **field cá»§a lá»›p**
        //   (`BizCarSv.Master.cs:9236-9237`): `static string pattern = "**[^a-zA-Z0-9]**"; public Regex regex = new Regex(pattern);`
        //   â‡’ `regex.IsMatch(strVINCode)` nĂ©m khi mĂ£ VIN chá»©a **báº¥t ká»³ kĂ½ tá»± nĂ o ngoĂ i chá»¯/sá»‘** (ká»ƒ cáº£ khoáº£ng tráº¯ng,
        //     gáº¡ch ná»‘i). Káº¿t há»£p vá»›i `.Trim()` á»Ÿ trĂªn thĂ¬ khoáº£ng tráº¯ng **hai Ä‘áº§u** Ä‘Æ°á»£c cáº¯t, cĂ²n khoáº£ng tráº¯ng **giá»¯a**
        //     váº«n bá»‹ cháº·n â€” nháº¥t quĂ¡n.
        // đŸ”´ **`Mst_VINModelOrginal_Get`: Bá»N `BuildClause` Äá»€U ÄĂ’I TOĂN Tá»¬** (#410) vĂ  **khĂ´ng phĂ¢n trang, khĂ´ng
        //   `ORDER BY`** â‡’ gá»­i tráº§n cáº£ bá»‘n â‡’ `where (1=1)` â‡’ **tráº£ toĂ n bá»™ danh má»¥c VIN**. Port Ă©p phĂ¢n trang.
        //   â ï¸ ChĂº Ă½ tĂªn tham sá»‘ nguá»“n **sai chĂ­nh táº£ khĂ´ng Ä‘á»“ng Ä‘á»u**: `strOrginalCodeCondition**Lis**t` vĂ 
        //     `strFlagActiveCondition**Lis**t` (thiáº¿u chá»¯ `t`) so vá»›i hai cĂ¡i Ä‘áº§u `â€¦Condition**List**`. Giá»¯ nguyĂªn vÄƒn.
        // âª **Ă‚M TĂNH â€” cáº£ bá»‘n `BuildClause` truyá»n `ref alParamsCoupleSql`** â‡’ SqlParameter tháº­t, **khĂ´ng bake**.
        app.MapGet("/api/mstvinmodelorginals/search", async (AppDbContext db, ITenantContext t,
            string? vinCode, string? modelCode, string? orginalCode, string? flagActive,
            int? recordStart, int? recordCount) =>
        {
            var qy = db.MstVinModelOrginals.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(vinCode)) qy = qy.Where(x => x.VINCode == vinCode!.Trim());
            if (!string.IsNullOrWhiteSpace(modelCode)) qy = qy.Where(x => x.ModelCode == modelCode!.Trim());
            if (!string.IsNullOrWhiteSpace(orginalCode)) qy = qy.Where(x => x.OrginalCode == orginalCode!.Trim());
            if (!string.IsNullOrWhiteSpace(flagActive)) qy = qy.Where(x => x.FlagActive == flagActive!.Trim());

            var total = await qy.CountAsync();
            var skip = recordStart is > 0 ? recordStart!.Value : 0;
            var take = recordCount is > 0 and <= 5000 ? recordCount!.Value : 1000;
            var items = await qy.OrderBy(x => x.VINCode).ThenBy(x => x.Id).Skip(skip).Take(take).AsNoTracking().ToListAsync();
            // Äo Ä‘Ăºng rá»§i ro khoĂ¡: cĂ¹ng VINCode nhÆ°ng khĂ¡c ModelCode/OrginalCode.
            var dupVin = items.GroupBy(x => x.VINCode).Where(g => g.Count() > 1).Select(g => g.Key).ToList();

            return Results.Ok(new
            {
                count = items.Count, total, skip, take, items, duplicateVinCodes = dupVin,
                // ===== #726 =====
                fourClausesAllNeedOperatorNoPagingNoOrderBy = "Mst_VINModelOrginal_Get: BON BuildClause DEU DOI TOAN TU (#410) va KHONG phan trang, KHONG ORDER BY => gui tran ca bon => where (1=1) => TRA TOAN BO danh muc VIN. Port ep phan trang + sap theo VINCode",
                parameterNamesMisspeltUnevenly = "Ten tham so nguon SAI CHINH TA KHONG DONG DEU: strOrginalCodeConditionLis(t) va strFlagActiveConditionLis(t) THIEU CHU t so voi hai cai dau â€¦ConditionList. Giu nguyen van",
                negativeProperlyParameterised = "AM TINH: ca bon BuildClause truyen ref alParamsCoupleSql => SqlParameter that, KHONG bake",
            });
        }).RequireAuthorization();


        // #726 `Mst_VINModelOrginal_Import` (:9509). Guard rá»—ng CHáº¾T vĂ¬ kiá»ƒm Ä‘á»™ dĂ i cháº¡y trÆ°á»›c.
        app.MapPost("/api/mstvinmodelorginals/import", async (List<MstVinModelOrginalDto> rows,
            AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            // Nguá»“n (BizCarSv.Master.cs:9655-9673): DataSet null/khĂ´ng báº£ng â‡’ `..._Import_NotFound`; báº£ng Mst_VINModelOrginal 0 dĂ²ng â‡’ `..._Import_TableDetailBeBlank`.
            // JSON: body null â†” NotFound, máº£ng rá»—ng â†” TableDetailBeBlank (diá»…n giáº£i Mini).
            if (rows is null)
                return Results.BadRequest(new { error = "ErrCarSv.Mst_VINModelOrginal_Import_NotFound", message = "KhĂ´ng cĂ³ dá»¯ liá»‡u import." });
            if (rows.Count == 0)
                return Results.BadRequest(new { error = "ErrCarSv.Mst_VINModelOrginal_Import_TableDetailBeBlank", message = "Báº£ng import khĂ´ng cĂ³ dĂ²ng nĂ o." });
            var badPattern = new System.Text.RegularExpressions.Regex("[^a-zA-Z0-9]");   // nguá»“n: static pattern
            var stamp = DateTime.Now;
            var by = (partnerUserCode ?? "system").Trim();
            var overwritten = new List<string>();
            var added = 0;

            for (var i = 0; i < rows.Count; i++)
            {
                var vin = (rows[i].VINCode ?? "").Trim();      // nguá»“n CĂ“ .Trim() á»Ÿ cá»™t nĂ yâ€¦
                var model = rows[i].ModelCode ?? "";           // â€¦nhÆ°ng KHĂ”NG cĂ³ á»Ÿ hai cá»™t nĂ y
                var orginal = rows[i].OrginalCode ?? "";

                // đŸ”´ GIá»® 1:1 THá»¨ Tá»° GUARD Cá»¦A NGUá»’N: kiá»ƒm Äá»˜ DĂ€I trÆ°á»›c â‡’ chuá»—i rá»—ng nĂ©m lá»—i Äá»˜ DĂ€I, khĂ´ng pháº£i "rá»—ng".
                if (vin.Length != 4 && vin.Length != 5)
                    return Results.BadRequest(new
                    {
                        error = "ErrCarSv.Mst_VINModelOrginal_Import_InvalidVINCode_Length",
                        rowIndex = i, strVINCode = vin, expectedLength = "4,5",
                        emptyVinGuardIsUnreachableBecauseLengthCheckRunsFirst = vin.Length == 0,
                    });
                if (badPattern.IsMatch(vin))
                    return Results.BadRequest(new { error = "ErrCarSv.Mst_VINModelOrginal_Import_InvalidVINCode", rowIndex = i, strVINCode = vin });
                if (model.Length == 0)
                    return Results.BadRequest(new { error = "ErrCarSv.Mst_VINModelOrginal_Import_ModelCodeNotEmty", rowIndex = i });
                if (orginal.Length == 0)
                    return Results.BadRequest(new { error = "ErrCarSv.Mst_VINModelOrginal_Import_OrginalNotEmty", rowIndex = i });

                // đŸ”´ Nguá»“n tra trĂ¹ng CHá»ˆ theo VINCode (khĂ´ng theo bá»™ ba) vĂ  `top 1 *` khĂ´ng ORDER BY.
                var hit = await db.MstVinModelOrginals.Where(x => x.OrgId == t.OrgId && x.VINCode == vin)
                    .OrderBy(x => x.Id).FirstOrDefaultAsync();
                if (hit is null)
                {
                    db.MstVinModelOrginals.Add(new MstVinModelOrginal
                    {
                        OrgId = t.OrgId, VINCode = vin, ModelCode = model, OrginalCode = orginal,
                        FlagActive = "1", CreatedDate = stamp, CreatedBy = by, LogLUDateTime = stamp, LogLUBy = by,
                    });
                    added++;
                }
                else
                {
                    // Ghi Ä‘Ă¨: náº¿u ModelCode/OrginalCode khĂ¡c thĂ¬ ÄĂ‚Y LĂ€ Máº¤T ĂNH Xáº  CÅ¨.
                    if (hit.ModelCode != model || hit.OrginalCode != orginal) overwritten.Add(vin);
                    hit.ModelCode = model; hit.OrginalCode = orginal;
                    hit.FlagActive = "1";   // nguá»“n :9777 nhĂ¡nh Update ghi FlagActive = Active (kĂ­ch hoáº¡t láº¡i dĂ²ng Ä‘Ă£ táº¯t)
                    hit.LogLUDateTime = stamp; hit.LogLUBy = by;
                }
            }
            await db.SaveChangesAsync();

            return Results.Ok(new
            {
                rowCount = rows.Count, added, updated = rows.Count - added, overwrittenMappings = overwritten,
                emptyVinGuardIsUnreachableBecauseLengthCheckRunsFirst = "THU TU GUARD SAI => MA LOI khong-duoc-de-trong LA GUARD CHET: if (strVINCode.Length != 4 && strVINCode.Length != 5) throw â€¦InvalidVINCode_Length chay TRUOC; if (StringUtils.IsEmpty(strVINCode)) throw â€¦VinCodeNotEmty KHONG BAO GIO TOI vi chuoi rong co Length = 0 => 0 != 4 && 0 != 5 => true. Ma loi Mst_VINModelOrginal_Import_VinCodeNotEmty KHONG BAO GIO duoc nem. Cung ho #725 nhung nguyen nhan la THU TU GUARD, khong phai toan tu. Hai guard ModelCode/OrginalCode KHONG dinh vi khong co kiem do dai",
                duplicateCheckOnlyByVinCode = "KIEM TRUNG CHI THEO VINCode TRONG KHI KHOA NGHIEP VU LA BO BA: GetTableContents(_dbMain, Mst_VINModelOrginal, top 1 *, '', VINCode, =, strVINCode) => nhap dong cung VINCode nhung khac ModelCode/OrginalCode se GHI DE dong cu thay vi them moi => MAT ANH XA CU, IM LANG. Va top 1 * KHONG ORDER BY => neu da lo co nhieu dong cung VINCode thi ghi de DONG BAT KY (#411/#415). Da do bang overwrittenMappings",
                importWritesMainOnlyThoughWhIsCommitted = "TRA NO #691: _Import mo transaction ca _dbMain lan _dbWH va COMMIT ca hai, nhung dem _dbWH.SaveData|ExecQuery trong toan ham = 0 => CHI GHI MAIN. Transaction WH duoc mo/commit lam no TRONG NHU CO DONG BO",
                throwInsideLoopButTransactionSaves = "throw GIUA VONG LAP => IMPORT DO DANG nhung bNeedTransaction_Main = true nen RollbackSafety o catch CUU DUOC; doi lai nguoi dung KHONG BIET DONG NAO HONG vi thong bao chi co ma VIN (port tra them rowIndex)",
                trimAsymmetry = "BAT DOI XUNG Trim(): itemrow[VINCode].ToString().Trim() nhung ModelCode va OrginalCode KHONG .Trim() => khoang trang thua di thang vao danh muc. Dung ho #718",
                regexIsAClassFieldNotLocal = "HANG KHAC GIA TRI: regex khong khai bao trong ham â€” no la FIELD CUA LOP (BizCarSv.Master.cs:9236-9237): static string pattern = [^a-zA-Z0-9]; public Regex regex = new Regex(pattern); => regex.IsMatch(strVINCode) nem khi ma VIN chua BAT KY ky tu nao ngoai chu/so",
            });
        }).RequireAuthorization();


        // #726 `Mst_VINModelOrginal_Delete` (:9384). XoĂ¡ Main, KHĂ”NG xoĂ¡ WH â€” nhÆ°ng váº«n commit WH.
        // ===== đŸ”´đŸ”´ #753 `Mst_VINModelOrginal_Update` (`BizCarSv.Master.cs:9738-9866` md5 `5289191d`) â€” VĂ’NG VĂ =====
        // #739 Ä‘Ă£ port `_Get`/`_Import`/`_Delete` â‡’ vĂ²ng nĂ y Ä‘á»c ná»‘t `_Update` vĂ  bá»• sung `PUT`, KHĂ”NG tĂ­nh mĂ n má»›i.
        //
        // đŸ”´đŸ”´ **HĂ€M DUY NHáº¤T TRONG Há»Œ Má» TRANSACTION TRĂN CSDL KHO MĂ€ KHĂ”NG GHI GĂŒ VĂ€O ÄĂ“**
        //   `_Update` khai `bNeedTransaction_WH = true`, cháº¡y `_dbWH.LogUserId = â€¦` + `_dbWH.BeginTransaction()`,
        //   rá»“i `CommitSafety(_dbWH)` á»Ÿ `Return Good` vĂ  `RollbackSafety(_dbWH)` á»Ÿ cáº£ `catch` láº«n `finally` â€”
        //   nhÆ°ng **khĂ´ng cĂ³ má»™t lá»‡nh ghi/Ä‘á»c nĂ o trĂªn `_dbWH`** (`grep -cE "_dbWH\.(SaveData|ExecQuery|ExecNonQuery)"` = **0**).
        //   â‡’ Má»—i láº§n sá»­a má»™t dĂ²ng VIN-model, há»‡ **má»Ÿ vĂ  Ä‘Ă³ng thá»«a má»™t transaction trĂªn CSDL kho**: tá»‘n káº¿t ná»‘i,
        //     giá»¯ khoĂ¡ vĂ´ Ă­ch, vĂ  lĂ m log transaction cá»§a kho phĂ¬nh ra vĂ¬ nhá»¯ng giao dá»‹ch rá»—ng.
        //   âªâª **PHĂ‚N BIá»†T Lá»–I vs CHá»¦ Ă báº±ng Ä‘á»‘i xá»©ng (láº­p luáº­n #749/#751) â€” VĂ€ Láº¦N NĂ€Y RA HAI Káº¾T LUáº¬N KHĂC NHAU**:
        //     (a) **KhĂ´ng ghi WH lĂ  CHá»¦ Ă**: Ä‘áº¿m cáº£ bá»‘n hĂ m ghi cá»§a há» â€” `_Create` (:9239) Â· `_Import` (:9509) Â·
        //         `_Delete` (:9384) Â· `_Update` â€” **cáº£ bá»‘n Ä‘á»u cĂ³ `_dbWH` ghi = 0** â‡’ báº£ng `Mst_VINModelOrginal`
        //         **chá»‰ sá»‘ng á»Ÿ DB Main**. KhĂ´ng pháº£i bá» sĂ³t Ä‘á»“ng bá»™.
        //     (b) **Má»Ÿ transaction WH thĂ¬ lĂ  Lá»–I cá»§a riĂªng `_Update`**: `_Create` **khĂ´ng há»** má»Ÿ transaction WH
        //         (`grep -cE "_dbWH.BeginTransaction|CommitSafety\(_dbWH\)"` trĂªn `_Create` = **0**).
        //         â‡’ CĂ¹ng má»™t há», cĂ¹ng má»™t báº£ng, ba hĂ m kia sáº¡ch, mĂ¬nh `_Update` láº¡c khuĂ´n â‡’ **chĂ©p tá»« má»™t hĂ m cĂ³ ghi WH**.
        //   đŸ“Œ BĂ i há»c rĂºt ra: cĂ¹ng má»™t dáº¥u hiá»‡u ("Ä‘á»¥ng `_dbWH` mĂ  khĂ´ng ghi") tĂ¡ch thĂ nh **hai káº¿t luáº­n trĂ¡i nhau**
        //     tuá»³ theo so vá»›i **hĂ m nĂ o**. So vá»›i cáº£ há» â‡’ chá»§ Ă½; so vá»›i hĂ m anh em gáº§n nháº¥t â‡’ lá»—i. Pháº£i lĂ m **cáº£ hai phĂ©p so**.
        //
        // đŸ”´ **CHá»ˆ GHI HAI Cá»˜T, KHĂ”NG GHI Dáº¤U Váº¾T Sá»¬A**: `alColumnEffective` Ä‘Ăºng hai má»¥c â€” `ModelCode`, `OrginalCode`.
        //   Báº£ng **cĂ³** `LogLUDateTime`/`LogLUBy` (MiniHTC Ä‘Ă£ mĂ´ hĂ¬nh hoĂ¡ tá»« #739) nhÆ°ng `_Update` **khĂ´ng Ä‘á»¥ng tá»›i** â‡’
        //   sá»­a Ă¡nh xáº¡ VINâ†’model xong thĂ¬ **khĂ´ng biáº¿t ai sá»­a, sá»­a lĂºc nĂ o**. Vá»›i báº£ng quyáº¿t Ä‘á»‹nh model cá»§a má»™t VIN,
        //   Ä‘Ă¢y lĂ  máº¥t kháº£ nÄƒng truy váº¿t chá»© khĂ´ng chá»‰ thiáº¿u cá»™t.
        // đŸ”´ **HAI THAM Sá» Bá» Ă‰P HOA**: `strModelCode = Utils.CUtils.StandardizeParam(strModelCode);` vĂ  tÆ°Æ¡ng tá»± cho
        //   `strOrginalCode`. Má»Ÿ hĂ m (`TERP.Utils/Utils.cs:222`): `return Convert.ToString(objParam).Trim().**ToUpper()**;`
        //   â‡’ **Ă©p chá»¯ HOA**, khĂ´ng chá»‰ cáº¯t khoáº£ng tráº¯ng nhÆ° cĂ¡i tĂªn "Standardize" gá»£i Ă½. `VINCode` thĂ¬ **khĂ´ng** Ä‘i qua
        //   hĂ m nĂ y â‡’ ba tham sá»‘ cá»§a cĂ¹ng má»™t hĂ m Ä‘Æ°á»£c chuáº©n hoĂ¡ theo **hai luáº­t khĂ¡c nhau** (há» #724).
        // âª Guard: Ä‘Ăºng má»™t â€” `Mst_VINModelOrginal_Update_TableNotFound` khi VIN khĂ´ng tá»“n táº¡i (`Rows[0]` dĂ¹ng **sau** guard
        //   nĂªn an toĂ n, khĂ¡c #743/#745). KhĂ´ng cĂ³ guard trĂ¹ng, nhÆ°ng Ä‘Ă¢y lĂ  sá»­a theo khoĂ¡ nĂªn khĂ´ng cáº§n.
        // đŸ“Œ Mini: `PUT /api/mstvinmodelorginals/{vinCode}` giá»¯ 1:1 (Ă©p HOA Ä‘Ăºng hai cá»™t, khĂ´ng ghi LogLU) + cá».
        app.MapPut("/api/mstvinmodelorginals/{vinCode}", async (string vinCode, MstVinModelOrginalDto dto, AppDbContext db, ITenantContext t) =>
        {
            var vin = vinCode.Trim();
            var row = await db.MstVinModelOrginals.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.VINCode == vin);
            // Nguá»“n: guard duy nháº¥t â€” VIN khĂ´ng tá»“n táº¡i thĂ¬ nĂ©m `Mst_VINModelOrginal_Update_TableNotFound`.
            if (row is null) return Results.NotFound(new { vinCode = vin, sourceError = "Mst_VINModelOrginal_Update_TableNotFound" });
            // Nguá»“n Ă©p HOA ÄĂNG hai cá»™t nĂ y qua StandardizeParam = Trim().ToUpper(); VINCode thĂ¬ khĂ´ng.
            row.ModelCode = (dto.ModelCode ?? "").Trim().ToUpperInvariant();
            row.OrginalCode = (dto.OrginalCode ?? "").Trim().ToUpperInvariant();
            // đŸ“Œ KHĂ”NG cháº¡m LogLUDateTime/LogLUBy â€” giá»¯ 1:1 vá»›i nguá»“n (xem cá» bĂªn dÆ°á»›i), dĂ¹ báº£ng CĂ“ hai cá»™t Ä‘Ă³.
            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                row.VINCode, row.ModelCode, row.OrginalCode,
                sourceUpdatesOnlyTwoColumns = "nguon alColumnEffective chi co ModelCode + OrginalCode => KHONG ghi LogLUDateTime/LogLUBy du bang co hai cot nay => mat truy vet ai sua VIN->model",
                sourceUppercasesTwoParamsOnly = "StandardizeParam = Trim().ToUpper() ap cho ModelCode va OrginalCode; VINCode KHONG di qua => hai luat chuan hoa trong cung mot ham",
                sourceOpensEmptyWarehouseTransaction = "chi rieng _Update mo _dbWH.BeginTransaction + CommitSafety(_dbWH) ma khong ghi gi vao WH; _Create/_Import/_Delete deu khong mo => lac khuon",
                tableLivesOnMainOnly = "ca BON ham ghi cua ho deu co _dbWH ghi = 0 => bang Mst_VINModelOrginal chi song o DB Main, CO CHU Y",
            });
        }).RequireAuthorization();

        app.MapDelete("/api/mstvinmodelorginals/{vinCode}", async (string vinCode, AppDbContext db, ITenantContext t) =>
        {
            var vin = (vinCode ?? "").Trim();
            var rows = await db.MstVinModelOrginals.Where(x => x.OrgId == t.OrgId && x.VINCode == vin).ToListAsync();
            if (rows.Count == 0)
                return Results.BadRequest(new { error = "ErrCarSv.Mst_VINModelOrginal_Delete_NotFound", vinCode = vin });
            db.MstVinModelOrginals.RemoveRange(rows);
            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                vinCode = vin, deleted = rows.Count,
                deletesMainButCommitsWhWithoutWriting = "TRA NO #691 â€” CO LECH, VA DAY LA CO CHE: _Delete MO transaction _dbWH (BeginTransaction) va COMMIT _dbWH (CommitSafety), nhung cau delete t from Mst_VINModelOrginal t â€¦ chi chay qua _dbMain.ExecQuery â€” _dbWH KHONG HE DUOC GHI => xoa mot ma VIN => MAT O MAIN, CON NGUYEN O WH => hai ban danh muc LECH DAN theo moi lan xoa. Cung ho #710/#711 (transaction mo roi bo) nhung o day hau qua la DU LIEU DANH MUC LECH THAT",
            });
        }).RequireAuthorization();


        // ===== đŸ”´đŸ”´đŸ”´đŸ”´ #725 Sá»¬A BĂO CĂO KPI `Report_KPIUpdate` + guard `myCheckReport_KPI` =====
        // `BizCarSv.zzzzCode.cs:1387-1633` (md5 `426b7b63`). WS LIVE `WSCarSv.asmx.cs:27823`.
        // â†’ `PUT /api/report/kpi/{dealerCode}/{dateReport}`. Äá»‘i chiáº¿u cáº·p vá»›i `Report_KPICreate` (`:956`) â€” luáº­t #404.
        //
        // đŸ”´đŸ”´đŸ”´đŸ”´ **GUARD Rá»–NG DĂ™NG `&&` THAY VĂŒ `||` â‡’ KHĂ”NG BAO GIá»œ NĂ‰M ÄĂNG Lá»–I NGHIá»†P Vá»¤**:
        //     `if (dtDB_Report_KPI_Input == null **&&** dtDB_Report_KPI_Input.Rows.Count == 0)`
        //     `    throw â€¦ Ser_RptKPI_Create_TableBlank;`
        //   Hai Ä‘Æ°á»ng, **cáº£ hai Ä‘á»u há»ng**:
        //   Â· `dt == null` â‡’ váº¿ 1 **true** â‡’ C# Ä‘Ă¡nh giĂ¡ tiáº¿p váº¿ 2 â‡’ `null.Rows` â‡’ **NullReferenceException** **ngay táº¡i
        //     chĂ­nh dĂ²ng guard**.
        //   Â· `dt != null` â‡’ váº¿ 1 **false** â‡’ short-circuit â‡’ guard **khĂ´ng cháº¡y** â‡’ báº£ng **rá»—ng lá»t qua** â‡’ dĂ²ng ngay
        //     sau `DataRow drDB_â€¦ = dtDB_Report_KPI_Input.Rows[0];` â‡’ **IndexOutOfRangeException**.
        //   â‡’ MĂ£ lá»—i `Ser_RptKPI_Create_TableBlank` **khĂ´ng bao giá» Ä‘Æ°á»£c nĂ©m**; ngÆ°á»i dĂ¹ng luĂ´n nháº­n **ngoáº¡i lá»‡ há»‡ thá»‘ng**.
        //   đŸ“Œ **Náº¶NG HÆ N #708**: á»Ÿ #708 (`ro.ROID is not null **or** ro.ROID <> ''`) dĂ¹ng sai toĂ¡n tá»­ nhÆ°ng **tĂ¬nh cá»
        //     váº«n Ä‘Ăºng** nhá» UNKNOWN; á»Ÿ Ä‘Ă¢y **khĂ´ng cĂ³ Ä‘Æ°á»ng nĂ o Ä‘Ăºng**.
        //   đŸ“Œ **KHUĂ”N Láº¶P TOĂ€N Táº¦NG, KHĂ”NG PHáº¢I Láºº**: Ä‘áº¿m `== null && <dt>.Rows.Count == 0` toĂ n `TERP.BizCarSv` Ä‘Æ°á»£c
        //     **15** chá»— trĂªn **6** file: `AssignmentOfWork` 4 Â· `Service01` 3 Â· `zzzzCode` 3 Â· `PartOrder` 2 Â·
        //     `ZTemp` 2 Â· `Inventory.StockOut` 1.
        // đŸ”´đŸ”´đŸ”´ **#404 â€” Cáº¶P CREATE/UPDATE Lá»†CH á» BÆ¯á»C CHUáº¨N HOĂ NGĂ€Y**:
        //   Â· `Report_KPICreate` (`:956`) **CĂ“** `strDateReport = TUtils.CUtils.StandardizeDate(strDateReport);` ngay
        //     Ä‘áº§u `#region // Check`.
        //   Â· `Report_KPIUpdate` (Ä‘Ă¢y) **KHĂ”NG cĂ³** dĂ²ng Ä‘Ă³ (Ä‘áº¿m `StandardizeDate` trong toĂ n hĂ m = **0**).
        //   â‡’ Cáº£ hai Ä‘á»u tra `Report_KPI` theo cáº·p `(DealerCode, **DateReport**)`. Client gá»­i `01/09/2026` khi táº¡o thĂ¬
        //     Ä‘Æ°á»£c chuáº©n hoĂ¡, nhÆ°ng khi **sá»­a** thĂ¬ so **nguyĂªn vÄƒn** â‡’ **khĂ´ng tĂ¬m tháº¥y chĂ­nh báº£n ghi vá»«a táº¡o**
        //     â‡’ nĂ©m `CommonAppData_Report_KPINotFound`, ngÆ°á»i dĂ¹ng tÆ°á»Ÿng bĂ¡o cĂ¡o **biáº¿n máº¥t**.
        // đŸ”´đŸ”´đŸ”´ **`myCheckReport_KPI` â€” "DANH SĂCH TRáº NG THĂI" THá»°C RA LĂ€ SO CHUá»–I CON**:
        //     `if (strStatusListToCheck.Length > 0 && !strStatusList**ToCheck.Contains**(Convert.ToString(dt.Rows[0]["Status"])))`
        //   `Contains` á»Ÿ Ä‘Ă¢y lĂ  **`string.Contains`**, khĂ´ng pháº£i kiá»ƒm pháº§n tá»­ danh sĂ¡ch:
        //   Â· Tráº¡ng thĂ¡i **rá»—ng** â‡’ `"P".Contains("")` = **true** â‡’ **guard bá»‹ bá» qua hoĂ n toĂ n**.
        //   Â· Danh sĂ¡ch `"PA"` â‡’ tráº¡ng thĂ¡i `"A"` **cÅ©ng khá»›p** dĂ¹ khĂ´ng pháº£i má»™t pháº§n tá»­.
        //   â‡’ CĂ¹ng há» "danh sĂ¡ch gĂµ cá»©ng" (#698/#705/#707) nhÆ°ng á»Ÿ dáº¡ng **giáº£ danh sĂ¡ch**.
        // đŸ”´đŸ”´ **`myCheckReport_KPI` DĂ™NG `Rows[0]` KHĂ”NG GUARD á» NHĂNH CUá»I**: khi `strFlagExistToCheck` **rá»—ng**
        //   (khĂ´ng kiá»ƒm tá»“n táº¡i) mĂ  báº£ng rá»—ng â‡’ `dt.Rows[0]["Status"]` â‡’ **IndexOutOfRange**.
        //   âª á» `Report_KPIUpdate` **an toĂ n** vĂ¬ truyá»n `Flag.Active` â‡’ Ä‘Ă£ nĂ©m trÆ°á»›c náº¿u rá»—ng. NhÆ°ng guard **tá»± nĂ³**
        //     khĂ´ng tá»± vá»‡ â‡’ lá»i gá»i khĂ¡c vá»›i cá» rá»—ng sáº½ vá»¡. Ghi cá».
        // đŸ”´ **`"top 1 *"` KHĂ”NG `ORDER BY`** trong `myCheckReport_KPI` â€” láº·p láº¡i khuĂ´n #711/#714/#715.
        // đŸ”´ **Má»ŒI CHá»ˆ TIĂU KPI Bá» Ă‰P Vá»€ Sá» NGUYĂN**: `Utils.CUtils.StandardizeInt(drDB_â€¦["<cá»™t>"], i)` vá»›i `i = 0`
        //   (`TERP.Utils/Utils.cs:306` tráº£ `int`) â‡’ **máº¥t pháº§n tháº­p phĂ¢n** cá»§a cĂ¡c chá»‰ tiĂªu vá»‘n cĂ³ sá»‘ láº»
        //   (giá» cĂ´ng, tá»· lá»‡, nÄƒng suáº¥t). Mini Ä‘á»ƒ `decimal?` â‡’ port **giá»¯ decimal** nhÆ°ng tráº£ cá» Ä‘o pháº§n bá»‹ cáº¯t.
        // đŸ”´ **Háº°NG â‰  GIĂ TRá» (Ä‘Ă£ má»Ÿ)**: `TERP.Constants.Flag.Active` = **`"1"`** (`Const.Main.cs:28`);
        //   tráº¡ng thĂ¡i cho phĂ©p sá»­a lĂ  **`"P"`** â€” **gĂµ tháº³ng**, khĂ´ng qua háº±ng cĂ³ tĂªn.
        // âª **Ă‚M TĂNH â€” báº£n `myCheckReport_KPI` bá»‹ comment á»Ÿ `:825` KHĂ”NG pháº£i báº£n Ä‘ang cháº¡y**: grep toĂ n file tháº¥y báº£n
        //   **LIVE** á»Ÿ `:890` (`private void myCheckReport_KPI( // dbAction`), khĂ¡c báº£n cháº¿t á»Ÿ chá»— nháº­n `dbAction` thay vĂ¬
        //   gĂµ cá»©ng `_dbMain`. ÄĂºng luáº­t #719 â€” **khá»‘i comment khĂ´ng chá»©ng minh tĂ­nh nÄƒng Ä‘Ă£ cháº¿t**.
        app.MapPut("/api/report/kpi/{dealerCode}/{dateReport}", async (string dealerCode, string dateReport,
            ReportKpiUpdateDto dto, AppDbContext db, ITenantContext t) =>
        {
            const string FlagActive = "1";        // TERP.Constants.Flag.Active
            const string StatusAllowed = "P";     // gĂµ tháº³ng trong nguá»“n
            var dlr = (dealerCode ?? "").Trim();

            // đŸ”´ Nguá»“n KHĂ”NG chuáº©n hoĂ¡ ngĂ y á»Ÿ nhĂ¡nh Update (Create thĂ¬ CĂ“). Giá»¯ 1:1 vĂ  Ä‘o há»‡ quáº£.
            var rawDate = (dateReport ?? "").Trim();
            DateTime? parsed = DateTime.TryParse(rawDate, out var d0) ? d0.Date : null;
            var normalisedWouldDiffer = parsed is not null && parsed!.Value.ToString("yyyy-MM-dd") != rawDate;

            // myCheckReport_KPI: GetTableContents("Report_KPI", "top 1 *", ORDER BY rá»—ng, DealerCode=, DateReport=)
            var row = await db.ReportKpis.Where(x => x.OrgId == t.OrgId && x.DealerCode == dlr
                    && x.DateReport == parsed)
                .OrderBy(x => x.Id).FirstOrDefaultAsync();

            if (row is null)
                return Results.BadRequest(new
                {
                    error = "ErrCarSv.CommonAppData_Report_KPINotFound", dealerCode = dlr, dateReport = rawDate,
                    normalisedWouldDiffer,
                    createUpdateDiffer = "#404: Report_KPICreate CO StandardizeDate(strDateReport) truoc guard, Report_KPIUpdate KHONG CO (dem StandardizeDate trong toan ham = 0) => client gui 01/09/2026 khi TAO thi duoc chuan hoa, khi SUA thi so NGUYEN VAN => KHONG TIM THAY chinh ban ghi vua tao",
                });

            // strStatusListToCheck.Contains(status) â€” so CHUOI CON, khĂ´ng pháº£i pháº§n tá»­ danh sĂ¡ch.
            var st = row.Status ?? "";
            var guardSkippedByEmptyStatus = st.Length == 0;      // "P".Contains("") == true â‡’ guard bá» qua
            if (!guardSkippedByEmptyStatus && !StatusAllowed.Contains(st))
                return Results.BadRequest(new
                {
                    error = "ErrCarSv.CommonAppData_InvalidStatus_Report_KPI",
                    statusCurrent = st, statusListToCheck = StatusAllowed,
                });

            // Nguá»“n Ă©p Má»ŒI chá»‰ tiĂªu vá» int qua StandardizeInt(value, 0). Mini giá»¯ decimal â€” Ä‘o pháº§n bá»‹ cáº¯t.
            var truncatedByStandardizeInt = new List<string>();
            decimal? Keep(decimal? v, string name)
            {
                if (v is not null && v.Value != decimal.Truncate(v.Value)) truncatedByStandardizeInt.Add(name);
                return v;
            }
            row.AdvisoryNumber = Keep(dto.AdvisoryNumber, "AdvisoryNumber");
            row.EnginerNumber = Keep(dto.EnginerNumber, "EnginerNumber");
            row.EnginerBP = Keep(dto.EnginerBP, "EnginerBP");
            row.StaffOrther = Keep(dto.StaffOrther, "StaffOrther");            // sai chĂ­nh táº£ cá»§a nguá»“n, giá»¯ nguyĂªn
            row.CavityRONumber = Keep(dto.CavityRONumber, "CavityRONumber");
            row.CavityBPNumber = Keep(dto.CavityBPNumber, "CavityBPNumber");
            row.CavityParkingNumber = Keep(dto.CavityParkingNumber, "CavityParkingNumber");
            row.WorkDayQty = Keep(dto.WorkDayQty, "WorkDayQty");
            row.WorkHourQty = Keep(dto.WorkHourQty, "WorkHourQty");
            row.LogLUDateTime = DateTime.Now;
            row.LogLUBy = dto.PartnerUserCode;
            await db.SaveChangesAsync();

            return Results.Ok(new
            {
                row.Id, row.DealerCode, row.DateReport, row.Status, row.LogLUDateTime,
                updated = true, truncatedByStandardizeInt, guardSkippedByEmptyStatus, normalisedWouldDiffer,
                sourceHasNoOrderBy = true,
                // ===== #725 =====
                nullGuardUsesAndSoItCanNeverFireCorrectly = "GUARD RONG DUNG && THAY VI || => KHONG BAO GIO NEM DUNG LOI NGHIEP VU: if (dtDB_Report_KPI_Input == null && dtDB_Report_KPI_Input.Rows.Count == 0) throw Ser_RptKPI_Create_TableBlank. HAI DUONG DEU HONG: dt == null => ve 1 true => C# danh gia tiep ve 2 => null.Rows => NullReferenceException NGAY TAI CHINH DONG GUARD; dt != null => ve 1 false => short-circuit => guard KHONG CHAY => bang RONG LOT QUA => dong ngay sau DataRow drDB_â€¦ = dt.Rows[0] => IndexOutOfRangeException. Ma loi Ser_RptKPI_Create_TableBlank KHONG BAO GIO duoc nem. NANG HON #708: o do dung sai toan tu nhung TINH CO VAN DUNG nho UNKNOWN; o day KHONG CO DUONG NAO DUNG",
                sameBrokenGuardCountedAcrossTheLayer = "KHUON LAP TOAN TANG, KHONG PHAI LE: dem == null && <dt>.Rows.Count == 0 toan TERP.BizCarSv duoc 15 cho tren 6 file: AssignmentOfWork 4, Service01 3, zzzzCode 3, PartOrder 2, ZTemp 2, Inventory.StockOut 1",
                statusListIsReallySubstringMatch = "myCheckReport_KPI â€” DANH SACH TRANG THAI THUC RA LA SO CHUOI CON: if (strStatusListToCheck.Length > 0 && !strStatusListToCheck.Contains(Convert.ToString(dt.Rows[0][Status]))). Contains o day la string.Contains, khong phai kiem phan tu: trang thai RONG => P.Contains() = true => GUARD BI BO QUA HOAN TOAN; danh sach PA => trang thai A CUNG KHOP du khong phai mot phan tu. Cung ho danh-sach-go-cung (#698/#705/#707) nhung o dang GIA DANH SACH",
                helperRowsZeroUnguardedOnLastBranch = "myCheckReport_KPI DUNG Rows[0] KHONG GUARD O NHANH CUOI: khi strFlagExistToCheck RONG (khong kiem ton tai) ma bang rong => dt.Rows[0][Status] => IndexOutOfRange. O Report_KPIUpdate AN TOAN vi truyen Flag.Active => da nem truoc neu rong; nhung guard TU NO khong tu ve => loi goi khac voi co rong se vo",
                everyKpiFigureCoercedToInt = "MOI CHI TIEU KPI BI EP VE SO NGUYEN: Utils.CUtils.StandardizeInt(drDB_â€¦[<cot>], i) voi i = 0 (TERP.Utils/Utils.cs:306 tra int) => MAT PHAN THAP PHAN cua cac chi tieu von co so le (gio cong, ty le, nang suat). Mini de decimal? => port GIU decimal nhung tra co truncatedByStandardizeInt de do phan bi cat",
                constantsOpened = "HANG KHAC GIA TRI (da mo): TERP.Constants.Flag.Active = 1 (Const.Main.cs:28); trang thai cho phep sua la P â€” GO THANG, khong qua hang co ten",
                negativeCommentedHelperIsNotTheLiveOne = "AM TINH: ban myCheckReport_KPI bi comment o :825 KHONG phai ban dang chay; grep toan file thay ban LIVE o :890 (private void myCheckReport_KPI( // dbAction), khac ban chet o cho nhan dbAction thay vi go cung _dbMain. Dung luat #719 â€” khoi comment khong chung minh tinh nang da chet",
            });
        }).RequireAuthorization();


        // ===== đŸ”´đŸ”´đŸ”´ #724 BĂO CĂO Tá»”NG Há»¢P Dá»CH Vá»¤ `Rpt_BCTH_CarSvGet_New20230406` =====
        // `BizCarSv.HTC.BaoCaoTongHop.cs:453-887` (md5 `9a2ac965` â€” **hĂ m CUá»I file**). WS LIVE
        // `WSCarSv.asmx.cs:28051` **tĂªn `Rpt_BCTH_CarSvGet`** nhÆ°ng gá»i `_biz.Rpt_BCTH_CarSvGet_**New20230406**`
        // â‡’ **báº£n CĂ“ háº­u tá»‘ ngĂ y lĂ  báº£n Sá»NG**, báº£n khĂ´ng háº­u tá»‘ (`:24-452`, md5 `3d8416c2`) lĂ  **báº£n CHáº¾T**.
        // â†’ `GET /api/report/bcth-carsv`.
        //
        // **DIFF TRá»ŒN HĂ€M cháº¿t â†” LIVE** (luáº­t #414) â€” káº¿t quáº£ **cá»±c gá»n**, vĂ  Ä‘Ăºng dá»± Ä‘oĂ¡n cá»§a luáº­t:
        //   khĂ¡c biá»‡t tháº­t náº±m **á»Ÿ DANH SĂCH Cá»˜T**, khĂ´ng á»Ÿ `WHERE`. ToĂ n bá»™ thay Ä‘á»•i giá»¯a hai báº£n lĂ :
        //     `car.TradeMarkCode` â†’ `**--**car.TradeMarkCode` (comment) á»Ÿ **hai** cĂ¢u `SELECT`, vĂ  bá» dáº¥u pháº©y Ä‘áº§u dĂ²ng káº¿.
        //   â‡’ Báº£n 2023 **thĂ´i tráº£ cá»™t hĂ£ng xe** ra báº£ng táº¡m; má»i thá»© khĂ¡c giá»¯ nguyĂªn.
        //
        // đŸ”´đŸ”´đŸ”´ **HAI NHĂNH Gáº¦N NHÆ¯ Y Há»†T â€” Má»˜T BĂN `left join` Sá»NG, Má»˜T BĂN CHáº¾T** (luáº­t #414 cĂ¢u 3):
        //   Â· `#tbl_Ser_Ro` (lÆ°á»£t xe DV): `where` **khĂ´ng** Ä‘á»¥ng tá»›i `car` â‡’ `left join ser_car` **CĂ’N Sá»NG**
        //     â‡’ lá»‡nh cá»§a xe **khĂ´ng cĂ³** trong `Ser_Car` **váº«n Ä‘Æ°á»£c Ä‘áº¿m**.
        //   Â· `#tbl_Ser_Ro_Hyundai`: `where â€¦ and (car.TradeMarkCode = â€¦)` â€” Ä‘iá»u kiá»‡n Ä‘áº·t **trĂªn báº£ng LEFT** vĂ 
        //     **KHĂ”NG** bá»c guard rá»—ng â‡’ `left join` **hoĂ¡ `inner join`** â‡’ xe khĂ´ng cĂ³ trong `Ser_Car` **bá»‹ loáº¡i háº³n**.
        //   â‡’ Hai báº£ng táº¡m cáº¡nh nhau, cĂ¹ng khuĂ´n, **máº«u sá»‘ khĂ¡c nhau**. Tá»· lá»‡ "lÆ°á»£t xe Hyundai / lÆ°á»£t xe DV" vĂ¬ tháº¿
        //     **khĂ´ng cĂ¹ng má»™t táº­p gá»‘c** â€” khĂ´ng ai Ä‘Ă¡nh dáº¥u Ä‘iá»u Ä‘Ă³.
        // đŸ”´đŸ”´đŸ”´ **SO HĂƒNG XE Báº°NG BA BIáº¾N THá»‚ HOA/THÆ¯á»œNG GĂ• TAY**:
        //     `and ( car.TradeMarkCode = 'HYUNDAI' or car.TradeMarkCode = 'Hyundai' or car.TradeMarkCode = 'hyundai')`
        //   â‡’ TĂ¡c giáº£ **tá»± biáº¿t** so sĂ¡nh cĂ³ thá»ƒ phĂ¢n biá»‡t hoa/thÆ°á»ng nĂªn liá»‡t kĂª tay **ba** dáº¡ng â€” nhÆ°ng **thiáº¿u** má»i
        //     dáº¡ng cĂ²n láº¡i (`HyunDai`, `hYUNDAI`, cĂ³ khoáº£ng tráº¯ng thá»«aâ€¦) â‡’ xe Hyundai lÆ°u kiá»ƒu khĂ¡c **khĂ´ng Ä‘Æ°á»£c Ä‘áº¿m**,
        //     im láº·ng. CĂ¡ch Ä‘Ăºng lĂ  `upper(ltrim(rtrim(...))) = 'HYUNDAI'` hoáº·c Ă©p collation.
        //   đŸ“Œ **MáºªU THá»¨ BA cá»§a cĂ¹ng má»™t bá»‡nh**, sau ná»£ #681 (collation) vĂ  #719 (`SYSADMIN` vs `sysadmin`) â€”
        //     vĂ  lĂ  **láº§n Ä‘áº§u** tháº¥y nĂ³ trĂªn **dá»¯ liá»‡u nghiá»‡p vá»¥**, khĂ´ng pháº£i mĂ£ ngÆ°á»i dĂ¹ng.
        // đŸ”´đŸ”´ **Máº¤T TRá»ŒN NGĂ€Y CUá»I** (#415): `sr.ActualDeliveryDate <= @strTDate_To` trĂªn cá»™t **DATETIME**
        //   â‡’ lá»‡nh giao xe **trong ngĂ y cuá»‘i ká»³** bá»‹ loáº¡i khá»i **cáº£ hai** báº£ng táº¡m. ÄĂ£ Ä‘áº¿m pháº§n bá»‹ loáº¡i.
        // đŸ”´ **`Status = 'FNS'` GĂ• Cá»¨NG** á»Ÿ cáº£ hai nhĂ¡nh â‡’ chá»‰ Ä‘áº¿m lá»‡nh **Ä‘Ă£ giao xe**; mĂ£ tráº¡ng thĂ¡i má»›i **bá»‹ loáº¡i**
        //   (kiá»ƒu `in`/`=` â€” Ä‘á»‘i láº­p vá»›i `not in` cá»§a #705 vá»‘n **káº¿t náº¡p** mĂ£ má»›i).
        // đŸ”´ **`sr.*` vĂ o báº£ng táº¡m** â‡’ há»£p Ä‘á»“ng cá»™t phá»¥ thuá»™c schema `Ser_Ro` (há» #677/#700/#702/#708).
        // âª **Ă‚M TĂNH â€” join xe theo Cáº¶P KHOĂ**: `on car.CarID = sr.CarID **and sr.DealerCode = car.DealerCode**`
        //   â‡’ cĂ¹ng má»™t `CarID` á»Ÿ hai Ä‘áº¡i lĂ½ lĂ  **hai xe**; Ä‘Ăºng khuĂ´n Ä‘Ă£ tháº¥y á»Ÿ #703 (`Sys_User` theo cáº·p).
        // âª **Ă‚M TĂNH â€” tham sá»‘ hoĂ¡ THáº¬T**: `@strTDate_From`/`@strTDate_To` náº¡p qua `alParamsCoupleSql`, **khĂ´ng** bake
        //   (Ä‘á»‘i láº­p #712/#713).
        // â ï¸ **BÆ¯á»C 3B â€” láº¡i gáº·p `d41d8cd9`**: láº§n Ä‘áº§u trĂ­ch ra md5 cá»§a **chuá»—i rá»—ng** vĂ¬ hĂ m nĂ y lĂ  **hĂ m CUá»I FILE**
        //   nĂªn `awk` khĂ´ng tĂ¬m Ä‘Æ°á»£c ranh giá»›i sau â‡’ `E` rá»—ng â‡’ `E-1 = -1`. ÄĂ£ sá»­a: **khĂ´ng cĂ³ ranh giá»›i thĂ¬ láº¥y cuá»‘i
        //   file** (`E = wc -l + 1`). ÄĂºng luáº­t vá»«a rĂºt á»Ÿ #721 â€” tháº¥y `d41d8cd9` lĂ  **dá»«ng, sá»­a lá»‡nh trĂ­ch**.
        app.MapGet("/api/report/bcth-carsv", async (AppDbContext db, ITenantContext t,
            DateTime? tDateFrom, DateTime? tDateTo) =>
        {
            // Nguá»“n gĂµ cá»©ng ba biáº¿n thá»ƒ â€” CHĂ‰P NGUYĂN VÄ‚N, khĂ´ng tá»± thĂªm dáº¡ng khĂ¡c.
            string[] hyundaiVariants = { "HYUNDAI", "Hyundai", "hyundai" };

            var qr = db.RepairOrders.Where(x => x.OrgId == t.OrgId && x.Status == "Finished");
            if (tDateFrom is not null) qr = qr.Where(x => x.ActualDeliveryDate >= tDateFrom!.Value);
            // GIá»® 1:1 má»‘c `<=` cá»§a nguá»“n (máº¥t ngĂ y cuá»‘i) â€” Ä‘o pháº§n bá»‹ loáº¡i bĂªn dÆ°á»›i.
            if (tDateTo is not null) qr = qr.Where(x => x.ActualDeliveryDate <= tDateTo!.Value);
            var ros = await qr.Select(x => new { x.Id, x.RONo, x.DealerCode, x.CarID }).ToListAsync();

            var carIds = ros.Where(r => r.CarID != null).Select(r => r.CarID!).Distinct().ToList();
            var cars = await db.ServiceCars.Where(c => c.OrgId == t.OrgId && c.CarID != null && carIds.Contains(c.CarID))
                .Select(c => new { c.CarID, c.DealerCode, c.TradeMark }).ToListAsync();
            // Nguá»“n ná»‘i theo Cáº¶P (CarID, DealerCode).
            string? BrandOf(string? carId, string? dlr) =>
                cars.FirstOrDefault(c => c.CarID == carId && c.DealerCode == dlr)?.TradeMark;

            // NhĂ¡nh 1 â€” left join CĂ’N Sá»NG: Ä‘áº¿m Má»ŒI lá»‡nh, ká»ƒ cáº£ lá»‡nh khĂ´ng tĂ¬m tháº¥y xe.
            var luotXeDV = ros.GroupBy(r => r.DealerCode)
                .Select(g => new { DealerCode = g.Key, CarSv_LuotXeDV = g.Count() }).ToList();

            // NhĂ¡nh 2 â€” left join CHáº¾T: Ä‘iá»u kiá»‡n trĂªn báº£ng LEFT â‡’ lá»‡nh khĂ´ng tĂ¬m tháº¥y xe bá»‹ LOáº I.
            var hyundaiRos = ros.Where(r => hyundaiVariants.Contains(BrandOf(r.CarID, r.DealerCode) ?? "")).ToList();
            var luotXeHyundai = hyundaiRos.GroupBy(r => r.DealerCode)
                .Select(g => new { DealerCode = g.Key, CarSv_LuotXeHyundai = g.Count() }).ToList();

            // Äo Ä‘Ăºng ba chá»— nguá»“n Ä‘ang nuá»‘t dá»¯ liá»‡u.
            var rosWithoutCar = ros.Count(r => BrandOf(r.CarID, r.DealerCode) is null);
            var brandsSeen = cars.Select(c => c.TradeMark).Where(b => b != null).Distinct().ToList();
            var hyundaiLikeButNotMatched = brandsSeen
                .Where(b => b!.Trim().Equals("HYUNDAI", StringComparison.OrdinalIgnoreCase) && !hyundaiVariants.Contains(b))
                .ToList();
            var lostByEndDateInclusive = 0;
            if (tDateTo is not null)
                lostByEndDateInclusive = await db.RepairOrders.CountAsync(x => x.OrgId == t.OrgId && x.Status == "Finished"
                    && x.ActualDeliveryDate > tDateTo!.Value
                    && x.ActualDeliveryDate < tDateTo!.Value.Date.AddDays(1));

            var dealers = luotXeDV.Select(x => x.DealerCode).Union(luotXeHyundai.Select(x => x.DealerCode)).Distinct();
            var rows = dealers.Select(d => new
            {
                DealerCode = d,
                CarSv_LuotXeDV = luotXeDV.FirstOrDefault(x => x.DealerCode == d)?.CarSv_LuotXeDV ?? 0,
                CarSv_LuotXeHyundai = luotXeHyundai.FirstOrDefault(x => x.DealerCode == d)?.CarSv_LuotXeHyundai ?? 0,
            }).OrderBy(x => x.DealerCode).ToList();

            return Results.Ok(new
            {
                count = rows.Count, rows,
                rosWithoutCar, hyundaiLikeButNotMatched, brandsSeen, lostByEndDateInclusive,
                // ===== #724 =====
                liveVersionIsTheDateSuffixedOne = "WS Rpt_BCTH_CarSvGet (:28051) goi _biz.Rpt_BCTH_CarSvGet_New20230406 => BAN CO HAU TO NGAY LA BAN SONG, ban khong hau to (:24-452, md5 3d8416c2) la BAN CHET. Phai grep NOI GOI moi biet (#413)",
                diffBetweenDeadAndLiveIsOnlyAColumn = "DIFF TRON HAM chet <-> LIVE (luat #414) â€” ket qua CUC GON va DUNG DU DOAN cua luat: khac biet that nam O DANH SACH COT, khong o WHERE. Toan bo thay doi giua hai ban la car.TradeMarkCode -> --car.TradeMarkCode (comment) o HAI cau SELECT, va bo dau phay dau dong ke => ban 2023 THOI TRA COT HANG XE ra bang tam; moi thu khac giu nguyen",
                oneLeftJoinAliveOneDead = "HAI NHANH GAN NHU Y HET â€” MOT BEN left join SONG, MOT BEN CHET (luat #414 cau 3): #tbl_Ser_Ro (luot xe DV) co where KHONG dung toi car => left join ser_car CON SONG => lenh cua xe KHONG CO trong Ser_Car VAN DUOC DEM; #tbl_Ser_Ro_Hyundai co where â€¦ and (car.TradeMarkCode = â€¦) â€” dieu kien dat TREN BANG LEFT va KHONG boc guard rong => left join HOA inner join => xe khong co trong Ser_Car BI LOAI HAN. Hai bang tam canh nhau, cung khuon, MAU SO KHAC NHAU => ty le luot-xe-Hyundai / luot-xe-DV KHONG cung mot tap goc, khong ai danh dau. Da dem bang rosWithoutCar",
                threeHandTypedCaseVariantsForBrand = "SO HANG XE BANG BA BIEN THE HOA/THUONG GO TAY: and (car.TradeMarkCode = HYUNDAI or car.TradeMarkCode = Hyundai or car.TradeMarkCode = hyundai) => tac gia TU BIET so sanh co the phan biet hoa/thuong nen liet ke tay BA dang â€” nhung THIEU moi dang con lai (HyunDai, hYUNDAI, co khoang trang thuaâ€¦) => xe Hyundai luu kieu khac KHONG DUOC DEM, im lang. Cach dung la upper(ltrim(rtrim(...))) = HYUNDAI hoac ep collation. MAU THU BA cua cung mot benh, sau no #681 (collation) va #719 (SYSADMIN vs sysadmin) â€” va la LAN DAU thay no tren DU LIEU NGHIEP VU, khong phai ma nguoi dung. Da do bang hyundaiLikeButNotMatched",
                endDateInclusiveLosesLastDay = "MAT TRON NGAY CUOI (#415): sr.ActualDeliveryDate <= @strTDate_To tren cot DATETIME => lenh giao xe TRONG NGAY CUOI KY bi loai khoi CA HAI bang tam. Da dem bang lostByEndDateInclusive",
                statusHardcodedFNS = "Status = FNS GO CUNG o ca hai nhanh => chi dem lenh DA GIAO XE; ma trang thai moi BI LOAI (kieu in/= â€” doi lap voi not in cua #705 von KET NAP ma moi)",
                selectStarIntoTempTable = "sr.* vao bang tam => hop dong cot phu thuoc schema Ser_Ro (ho #677/#700/#702/#708)",
                negativeCarJoinUsesCompositeKey = "AM TINH: join xe theo CAP KHOA â€” on car.CarID = sr.CarID and sr.DealerCode = car.DealerCode => cung mot CarID o hai dai ly la HAI XE; dung khuon da thay o #703 (Sys_User theo cap)",
                negativeProperlyParameterised = "AM TINH: @strTDate_From/@strTDate_To nap qua alParamsCoupleSql, KHONG bake (doi lap #712/#713)",
                step3bEmptyMd5Again = "BUOC 3B â€” lai gap d41d8cd9: lan dau trich ra md5 cua CHUOI RONG vi ham nay la HAM CUOI FILE nen awk khong tim duoc ranh gioi sau => E rong => E-1 = -1. Da sua: khong co ranh gioi thi lay CUOI FILE (E = wc -l + 1). Dung luat vua rut o #721",
            });
        }).RequireAuthorization();


        // ===== đŸ”´đŸ”´đŸ”´ #723 BĂO CĂO KPI THEO NÄ‚M `FormattedReport_KPIGet_ByYear` =====
        // Vá» bá»c `BizCarSv.zzzzCode.cs:4491-4567` (md5 `8f71e7dd`) â†’ thĂ¢n tháº­t
        // `Report_KPIGet_WithParams_**New20221101**` (`:4132-4458`, md5 `568510f2`). WS LIVE `WSCarSv.asmx.cs:28018`.
        // â†’ `GET /api/report/kpi-by-year`. Anh em cá»§a #721 â€” **DIFF TRá»ŒN HĂ€M** theo luáº­t #414.
        // đŸ”´ TĂªn thĂ¢n tháº­t cĂ³ **háº­u tá»‘ ngĂ y** `_New20221101` (#413) â‡’ pháº£i grep nÆ¡i gá»i má»›i biáº¿t báº£n nĂ o LIVE;
        //   á»Ÿ Ä‘Ă¢y vá» bá»c gá»i **Ä‘Ăºng** báº£n cĂ³ háº­u tá»‘ â‡’ báº£n cĂ³ ngĂ y **lĂ  báº£n sá»‘ng** (ngÆ°á»£c trá»±c giĂ¡c thÆ°á»ng gáº·p).
        //
        // đŸ”´đŸ”´đŸ”´ **HĂ€M ANH EM XĂC NHáº¬N Y Há»†T ÄIá»€U #721 ÄĂƒ Cáº¢NH BĂO â€” VĂ€ á» ÄĂ‚Y NĂ“ LĂ€ Lá»–I THáº¬T**:
        //   #721 cĂ³ `iSumEmployeeNumber **=** â€¦` / `iSumCavityNumber **=** â€¦` (gĂ¡n, khĂ´ng cá»™ng) vĂ  tĂ´i káº¿t luáº­n lĂ 
        //   **cĂ³ chá»§ Ă½ + xĂ¡c Ä‘á»‹nh**, vĂ¬ SQL cá»§a nĂ³ **CĂ“** `order by t.RptYear, CAST(t.rptMonth AS INT)`.
        //   HĂ m nĂ y dĂ¹ng **Ä‘Ăºng hai dĂ²ng gĂ¡n Ä‘Ă³**, nhÆ°ng cĂ¢u SQL cá»§a nĂ³ **KHĂ”NG CĂ“ `ORDER BY` NĂ€O** (Ä‘áº¿m: `order by`
        //   xuáº¥t hiá»‡n **0 láº§n** trong toĂ n thĂ¢n `Report_KPIGet_WithParams_New20221101`).
        //   â‡’ DĂ²ng `TOTAL` cá»§a **"sá»‘ nhĂ¢n viĂªn"** vĂ  **"sá»‘ khoang"** láº¥y giĂ¡ trá»‹ cá»§a **Má»˜T DĂ’NG Báº¤T Ká»²** â€” Ä‘Ăºng luáº­t
        //     #411, vĂ  **khĂ´ng tĂ¡i hiá»‡n Ä‘á»u** giá»¯a hai láº§n cháº¡y.
        //   đŸ“Œ ÄĂ¢y lĂ  lĂ½ do #721 pháº£i ghi rĂµ *"náº¿u `ORDER BY` Ä‘Ă³ bá»‹ bá» thĂ¬ hai dĂ²ng nĂ y láº­p tá»©c thĂ nh lá»—i #411"*:
        //     **hĂ m anh em cho báº±ng chá»©ng ngay lÆ°á»£t sau**. CĂ¹ng má»™t hĂ¬nh dáº¡ng mĂ£, **má»™t bĂªn Ä‘Ăºng má»™t bĂªn sai**, vĂ 
        //     thá»© phĂ¢n xá»­ náº±m á»Ÿ **táº§ng SQL** chá»© khĂ´ng á»Ÿ Ä‘oáº¡n C#.
        // đŸ”´đŸ”´ **THĂNG ÄÆ¯á»¢C Cáº®T THEO Vá» TRĂ KĂ Tá»°**: `CONVERT(INT, **SUBSTRING(rk.DateReport, 6, 2)**) RptMonth`
        //   â‡’ `DateReport` lĂ  **chuá»—i**, vĂ  mĂ£ giáº£ Ä‘á»‹nh Ä‘á»‹nh dáº¡ng `yyyy-MM-â€¦`. LÆ°u `dd/MM/yyyy` thĂ¬ vá»‹ trĂ­ 6-2 láº¥y
        //     **sai hoĂ n toĂ n**. CĂ¹ng há» guard-theo-vá»‹-trĂ­-kĂ½-tá»± Ä‘Ă£ gáº·p á»Ÿ `Substring(3)` (#720).
        //   âª **Ă‚M TĂNH kĂ¨m theo**: vĂ¬ cĂ³ `CONVERT(INT, â€¦)` nĂªn `RptMonth` ra **sá»‘** â‡’ `row["RptMonth"].ToString()` cho
        //     `"1".."12"` â‡’ **khá»›p** `listMonthsInYear`. **KhĂ¡c #721**, nÆ¡i `RptMonth` lĂ  chuá»—i thĂ´ nĂªn cĂ²n rá»§i ro `'01'`.
        // đŸ”´đŸ”´ **`listMonthsInYear.Capacity > 0`** â€” láº·p láº¡i **y nguyĂªn** lá»—i `Capacity` thay `Count` cá»§a #721
        //   â‡’ **luĂ´n TRUE**; vĂ´ háº¡i vá» káº¿t quáº£, cháº¿t vá» Ă½ Ä‘á»‹nh. Hai hĂ m **cĂ¹ng chĂ©p má»™t khuĂ´n**.
        // đŸ”´ **Lá»ŒC Äáº I LĂ Äáº¶T TRĂN Báº¢NG DANH Má»¤C, KHĂ”NG TRĂN Báº¢NG Dá»® LIá»†U**:
        //   `BuildClause("and", "**md**.DealerCode", strDealerCodeConditionList, â€¦)` â€” `md` lĂ  `Mst_Dealer`, khĂ´ng pháº£i
        //   `rk` (`Report_KPI`). Cá»™ng vá»›i `inner join #tbl_Mst_Dealer md` â‡’ KPI cá»§a Ä‘áº¡i lĂ½ **khĂ´ng cĂ³ trong danh má»¥c**
        //   **biáº¿n máº¥t** (#410) â€” cĂ¹ng bá»‡nh #721 nhÆ°ng á»Ÿ Ä‘Ă¢y Ä‘iá»u kiá»‡n lá»c **cÅ©ng** náº±m trĂªn báº£ng danh má»¥c.
        // đŸ”´ **Tá»”NG CHá»ˆ CĂ’N BA Cá»˜T**, trong Ä‘Ă³ **HAI dĂ¹ng `=`** vĂ  **chá»‰ Má»˜T** dĂ¹ng `+=` (`CountCarService`).
        //   Tá»· lá»‡ ngÆ°á»£c háº³n #721 (2 gĂ¡n / 8 cá»™ng) â‡’ cĂ ng Ă­t cá»™t cá»™ng dá»“n thĂ¬ lá»—i thiáº¿u `ORDER BY` cĂ ng **chi phá»‘i**.
        // đŸ”´ `//decimal decSumAmountGJ = 0;` **bá»‹ comment** â€” dáº¥u váº¿t hĂ m nĂ y **tĂ¡ch ra tá»« báº£n GJ/BP** (#721),
        //   Ä‘Ăºng há» "khá»‘i chĂ©p tá»« hĂ m khĂ¡c" nhÆ°ng á»Ÿ Ä‘Ă¢y lĂ  **chĂ©p rá»“i cáº¯t bá»›t**.
        // đŸ“Œ `totalRow["RptMonth"] = "0"` â‡’ dĂ²ng tá»•ng mang thĂ¡ng `0`; client sáº¯p theo thĂ¡ng sáº½ Ä‘áº©y nĂ³ lĂªn **Ä‘áº§u**.
        app.MapGet("/api/report/kpi-by-year", async (AppDbContext db, ITenantContext t,
            string? dealerCode, string? dateReport, string? status) =>
        {
            var qy = db.ReportKpis.Where(x => x.OrgId == t.OrgId);   // #723 dĂ¹ng ÄĂNG `Report_KPI` (bá»™ BDD/SCC/SCD/SCS)
            if (!string.IsNullOrWhiteSpace(status)) qy = qy.Where(x => x.Status == status!.Trim());
            var raw = await qy.AsNoTracking().ToListAsync();

            // inner join Mst_Dealer + BuildClause Ä‘áº·t trĂªn md.DealerCode â‡’ lá»c VĂ€ loáº¡i Ä‘á»u qua báº£ng danh má»¥c.
            var dealers = await db.Dealers.Where(d => d.OrgId == t.OrgId).Select(d => d.DealerCode).ToListAsync();
            var scoped = string.IsNullOrWhiteSpace(dealerCode) ? dealers
                : dealers.Where(d => d == dealerCode!.Trim()).ToList();
            var kept = raw.Where(x => x.DealerCode != null && scoped.Contains(x.DealerCode)).ToList();
            var droppedByDealerJoin = raw.Count - kept.Count;

            // Nguá»“n: CONVERT(INT, SUBSTRING(rk.DateReport, 6, 2)) â€” cáº¯t theo Vá» TRĂ KĂ Tá»°, giáº£ Ä‘á»‹nh `yyyy-MM-â€¦`.
            static int? MonthFromDateReport(DateTime? d) => d?.Month;
            var withMonth = kept.Select(x => new
            {
                x.DealerCode, x.RptYear, x.RptBy, x.Status, x.DateReport,
                RptMonth = MonthFromDateReport(x.DateReport),
                EmployeeNumber = (x.EnginerNumber ?? 0) + (x.AdvisoryNumber ?? 0) + (x.EnginerBP ?? 0) + (x.StaffOrther ?? 0),
                CavityNumber = (x.CavityRONumber ?? 0) + (x.CavityBPNumber ?? 0) + (x.CavityParkingNumber ?? 0),
                CountCarService = x.CountCarService ?? 0,
            }).ToList();

            // đŸ”´ Nguá»“n KHĂ”NG cĂ³ ORDER BY â‡’ hai cá»™t gĂ¡n láº¥y DĂ’NG Báº¤T Ká»². Port sáº¯p XĂC Äá»NH rá»“i má»›i láº¥y dĂ²ng cuá»‘i,
            //   vĂ  tráº£ kĂ¨m cá» Ä‘á»ƒ lá»™ Ä‘Ăºng chá»— nguá»“n khĂ´ng xĂ¡c Ä‘á»‹nh.
            var rows = withMonth.OrderBy(x => x.RptMonth ?? 0).ThenBy(x => x.DateReport).ToList();
            var distinctEmployee = rows.Select(r => r.EmployeeNumber).Distinct().Count();
            var distinctCavity = rows.Select(r => r.CavityNumber).Distinct().Count();

            var total = new
            {
                RptMonthText = "TOTAL", RptMonth = "0",
                EmployeeNumber = rows.Count == 0 ? 0m : rows[^1].EmployeeNumber,   // nguá»“n: `=`, KHĂ”NG cĂ³ ORDER BY
                CavityNumber = rows.Count == 0 ? 0m : rows[^1].CavityNumber,       // nguá»“n: `=`, KHĂ”NG cĂ³ ORDER BY
                CountCarService = rows.Sum(r => r.CountCarService),                // nguá»“n: `+=`
            };

            var present = rows.Where(r => r.RptMonth is not null).Select(r => r.RptMonth!.Value).ToHashSet();
            var missingMonths = Enumerable.Range(1, 12).Where(m => !present.Contains(m)).ToList();

            return Results.Ok(new
            {
                count = rows.Count,
                rows = rows.Select(r => new { r.DealerCode, r.RptYear, r.RptMonth,
                    RptMonthText = "ThĂ¡ng " + r.RptMonth, r.EmployeeNumber, r.CavityNumber, r.CountCarService,
                    r.DateReport, r.Status, r.RptBy }),
                total, missingMonths, droppedByDealerJoin,
                sourceHasNoOrderBy = true,
                totalIsAmbiguous = distinctEmployee > 1 || distinctCavity > 1,
                distinctEmployeeNumberValues = distinctEmployee, distinctCavityNumberValues = distinctCavity,
                // ===== #723 =====
                siblingHasNoOrderBySoTheAssignIsReallyBugNow = "HAM ANH EM XAC NHAN Y HET DIEU #721 DA CANH BAO â€” VA O DAY NO LA LOI THAT: #721 co iSumEmployeeNumber = â€¦ / iSumCavityNumber = â€¦ (gan, khong cong) va toi ket luan la CO CHU Y + XAC DINH vi SQL cua no CO order by t.RptYear, CAST(t.rptMonth AS INT). Ham nay dung DUNG HAI DONG GAN DO, nhung cau SQL cua no KHONG CO ORDER BY NAO (dem: order by xuat hien 0 LAN trong toan than Report_KPIGet_WithParams_New20221101) => dong TOTAL cua so nhan vien va so khoang lay gia tri cua MOT DONG BAT KY â€” dung luat #411, va KHONG TAI HIEN DEU giua hai lan chay. Cung mot hinh dang ma, MOT BEN DUNG MOT BEN SAI, va thu phan xu nam o TANG SQL chu khong o doan C#. Da do bang totalIsAmbiguous / distinctEmployeeNumberValues",
                monthCutByCharacterPosition = "THANG DUOC CAT THEO VI TRI KY TU: CONVERT(INT, SUBSTRING(rk.DateReport, 6, 2)) RptMonth => DateReport la CHUOI va ma gia dinh dinh dang yyyy-MM-â€¦. Luu dd/MM/yyyy thi vi tri 6-2 lay SAI HOAN TOAN. Cung ho guard-theo-vi-tri-ky-tu da gap o Substring(3) (#720). AM TINH kem theo: vi co CONVERT(INT, â€¦) nen RptMonth ra SO => row[RptMonth].ToString() cho 1..12 => KHOP listMonthsInYear. KHAC #721 noi RptMonth la chuoi tho nen con rui ro 01",
                capacityBugRepeatedVerbatim = "listMonthsInYear.Capacity > 0 â€” lap lai Y NGUYEN loi Capacity thay Count cua #721 => LUON TRUE; vo hai ve ket qua, chet ve y dinh. Hai ham CUNG CHEP MOT KHUON",
                dealerFilterSitsOnCatalogueTable = "LOC DAI LY DAT TREN BANG DANH MUC, KHONG TREN BANG DU LIEU: BuildClause(and, md.DealerCode, strDealerCodeConditionList, â€¦) â€” md la Mst_Dealer, khong phai rk (Report_KPI). Cong voi inner join #tbl_Mst_Dealer md => KPI cua dai ly KHONG CO trong danh muc BIEN MAT (#410) â€” cung benh #721 nhung o day dieu kien loc CUNG nam tren bang danh muc",
                onlyThreeSummedColumnsTwoOfThemAssign = "TONG CHI CON BA COT, trong do HAI dung = va chi MOT dung += (CountCarService). Ty le nguoc han #721 (2 gan / 8 cong) => cang it cot cong don thi loi thieu ORDER BY cang CHI PHOI",
                commentedGjVariableShowsItWasForkedFrom721 = "//decimal decSumAmountGJ = 0; BI COMMENT â€” dau vet ham nay TACH RA TU BAN GJ/BP (#721), dung ho khoi-chep-tu-ham-khac nhung o day la CHEP ROI CAT BOT",
                liveVersionCarriesTheDateSuffix = "Ten than that co HAU TO NGAY _New20221101 (#413) => phai grep noi goi moi biet ban nao LIVE; o day vo boc goi DUNG ban co hau to => BAN CO NGAY LA BAN SONG (nguoc truc giac thuong gap)",
                totalRowCarriesMonthZero = "totalRow[RptMonth] = 0 => dong tong mang thang 0; client sap theo thang se day no len DAU",
            });
        }).RequireAuthorization();


        // ===== đŸ”´đŸ”´đŸ”´ #721 BĂO CĂO KPI THĂNG `FormattedRptKPIGet` â†’ `RptKPIGetWithParams` =====
        // Vá» bá»c `BizCarSv.Service.Report.cs:4425-4525` (md5 `45400f2b`) â†’ thĂ¢n tháº­t `RptKPIGetWithParams`
        // (`:4527-4756`, md5 `e6ae80d1`). WS LIVE `WSCarSv.asmx.cs:13542`. â†’ `GET /api/report/kpi-formatted`.
        //
        // đŸ”´đŸ”´đŸ”´ **HAI `inner join` LĂ€M Máº¤T TRá»ŒN THĂNG Dá»® LIá»†U** (luáº­t #410) â€” vĂ  cĂ¡i thá»© hai cĂ²n **lĂ m sai cáº£ Tá»”NG**:
        //   Â· `FROM Rpt_KPI t **join** mst_Dealer dl on t.DealerCode=dl.DealerCode **and dl.FlagDealerHTC = '1'**`
        //     (`--20160126`) â‡’ Ä‘áº¡i lĂ½ **khĂ´ng pháº£i HTC** hoáº·c **khĂ´ng cĂ³** trong `Mst_Dealer` â‡’ KPI **khĂ´ng bao giá» hiá»‡n**.
        //   Â· `select t.*, u.UserName from #tbl_Rpt_KPI t **join** sys_user u on t.RptBy = u.UserCode **and t.DealerCode
        //     = u.DealerCode**` â‡’ ngÆ°á»i láº­p bĂ¡o cĂ¡o **nghá»‰ viá»‡c / Ä‘á»•i mĂ£ / chuyá»ƒn Ä‘áº¡i lĂ½** â‡’ **DĂ’NG BĂO CĂO BIáº¾N Máº¤T**
        //     khá»i káº¿t quáº£ cuá»‘i, dĂ¹ báº£ng táº¡m Ä‘Ă£ cĂ³ nĂ³.
        //     đŸ”´ **VĂ  vĂ²ng láº·p tá»•ng cá»§a C# cháº¡y TRĂN Káº¾T QUáº¢ SAU JOIN** â‡’ dĂ²ng `TOTAL` **thiáº¿u luĂ´n thĂ¡ng Ä‘Ă³**.
        //     â‡’ ÄĂ¢y khĂ´ng pháº£i "máº¥t má»™t dĂ²ng hiá»ƒn thá»‹" mĂ  lĂ  **tá»•ng nÄƒm sai, im láº·ng**.
        // đŸ”´đŸ”´đŸ”´ **`listMonthsInYear.Capacity > 0` â€” DĂ™NG `Capacity` THAY VĂŒ `Count`**:
        //   `List<string>.Capacity` lĂ  **dung lÆ°á»£ng bá»™ Ä‘á»‡m**, khĂ´ng pháº£i sá»‘ pháº§n tá»­; sau 12 láº§n `Add` nĂ³ lĂ  **16** vĂ 
        //   **KHĂ”NG BAO GIá»œ giáº£m** khi `Remove` â‡’ Ä‘iá»u kiá»‡n **LUĂ”N TRUE**, ká»ƒ cáº£ khi danh sĂ¡ch Ä‘Ă£ rá»—ng.
        //   â ï¸ **Háº­u quáº£ thá»±c táº¿: VĂ” Háº I** â€” `foreach` trĂªn danh sĂ¡ch rá»—ng khĂ´ng lĂ m gĂ¬. NhÆ°ng **Ă½ Ä‘á»‹nh cá»§a guard Ä‘Ă£
        //     cháº¿t** (há» #407). Ghi Ä‘Ăºng má»©c Ä‘Ă³: sai vá» Ă½ Ä‘á»‹nh, **khĂ´ng** sai vá» káº¿t quáº£.
        // đŸ”´đŸ”´ **HAI Cá»˜T DĂ™NG `=` THAY VĂŒ `+=` GIá»®A VĂ’NG Láº¶P Tá»”NG** â€” vĂ  Ä‘Ă¢y lĂ  chá»— **ráº¥t dá»… port sai thĂ nh `+=`**:
        //     `iSumEmployeeNumber **=** Convert.ToInt32(row["EmployeeNumber"]);`
        //     `iSumCavityNumber   **=** Convert.ToInt32(row["CavityNumber"]);`
        //   trong khi **tĂ¡m** cá»™t cĂ²n láº¡i Ä‘á»u `+=`. âª **KIá»‚M RA LĂ€ CĂ“ CHá»¦ Ă VĂ€ XĂC Äá»NH**: sá»‘ nhĂ¢n viĂªn vĂ  sá»‘ khoang
        //     **khĂ´ng cá»™ng dá»“n theo thĂ¡ng** Ä‘Æ°á»£c (cá»™ng 12 thĂ¡ng ra sá»‘ vĂ´ nghÄ©a), nĂªn pháº£i láº¥y **giĂ¡ trá»‹ cá»§a má»™t thĂ¡ng**.
        //     VĂ  cĂ¢u SQL tráº£ vá» **CĂ“** `order by t.RptYear, CAST(t.rptMonth AS INT)` â‡’ vĂ²ng láº·p duyá»‡t **Ä‘Ăºng thá»© tá»±**
        //     â‡’ giĂ¡ trá»‹ giá»¯ láº¡i lĂ  cá»§a **thĂ¡ng lá»›n nháº¥t** â€” **xĂ¡c Ä‘á»‹nh**, khĂ´ng pháº£i "dĂ²ng báº¥t ká»³" cá»§a luáº­t #411.
        //   đŸ“Œ Náº¿u SQL kia **khĂ´ng** cĂ³ `ORDER BY` thĂ¬ hai dĂ²ng nĂ y láº­p tá»©c thĂ nh lá»—i #411. Ghi Ä‘á»ƒ láº§n sau Ä‘á»¥ng vĂ o
        //     `ORDER BY` Ä‘Ă³ thĂ¬ biáº¿t lĂ  **Ä‘ang chá»‘ng lÆ°ng cho logic C#**, khĂ´ng pháº£i trang trĂ­.
        // đŸ”´đŸ”´ **BA `with(nolock)`** (`Rpt_KPI`, `mst_Dealer`, `#tbl_Rpt_KPI`, `sys_user`) â‡’ **Ä‘á»c báº©n** â€” bĂ¡o cĂ¡o KPI
        //   cĂ³ thá»ƒ láº¥y cáº£ dĂ²ng Ä‘ang trong transaction chÆ°a commit.
        // đŸ”´ **Háº°NG SAI CHĂNH Táº¢ â€” GIá»® NGUYĂN VÄ‚N**: cá»™t `Amount**Oill**` (Ä‘Ăºng pháº£i lĂ  `Oil`) vĂ  `Count**Orther**BP` /
        //   `Staff**Orther**` (Ä‘Ăºng pháº£i lĂ  `Other`). Sá»­a cho Ä‘Ăºng chĂ­nh táº£ = **há»ng khá»›p dá»¯ liá»‡u**.
        // đŸ”´ **Báº¤T NHáº¤T CĂCH Äá»ŒC Ă”**: **duy nháº¥t** `CountCarGJ` Ä‘i qua `row["CountCarGJ"].**ToString()**` rá»“i
        //   `Convert.ToInt32`, chĂ­n cá»™t kia Ä‘á»c tháº³ng `Convert.ToInt32(row[...])`. Hai Ä‘Æ°á»ng nĂ y nĂ©m **hai loáº¡i ngoáº¡i lá»‡
        //   khĂ¡c nhau** khi gáº·p `DBNull` (`FormatException` vs `InvalidCastException`).
        //   âª á» Ä‘Ă¢y **vĂ´ háº¡i** vĂ¬ SQL Ä‘Ă£ bá»c `isnull(t.<cá»™t>, 0)` cho **má»i** cá»™t nguá»“n â‡’ khĂ´ng cĂ³ `DBNull`.
        // đŸ”´ **`'ThĂ¡ng '+t.RptMonth` phá»¥ thuá»™c CĂCH LÆ¯U THĂNG**: `CAST(t.rptMonth AS INT)` á»Ÿ `ORDER BY` cho tháº¥y cá»™t lĂ 
        //   **chuá»—i**. Náº¿u DB lÆ°u `'01'` thay vĂ¬ `'1'` thĂ¬ `listMonthsInYear.Contains("1")` **khĂ´ng khá»›p** â‡’ thĂ¡ng Ä‘Ă³ bá»‹
        //   coi lĂ  **thiáº¿u** vĂ  **chĂ¨n thĂªm má»™t dĂ²ng trĂ¹ng**. ChÆ°a truy Ä‘Æ°á»£c cĂ¡ch lÆ°u â‡’ **ghi cá», khĂ´ng káº¿t luáº­n**.
        // Â§12 GAP Ä‘Ă£ vĂ¡: entity `ReportKpi` **thiáº¿u Háº²N 27 cá»™t tháº¿ há»‡ GJ/BP**. Báº£n port cÅ© chá»‰ cĂ³ bá»™
        //   BDD/SCC/SCD/SCS/PDI/SPK â€” **schema KHĂC**. ÄĂ£ Ä‘á»‘i chá»©ng: `CountSCC` vĂ  `ServiceAmountSCCRoRepair` xuáº¥t hiá»‡n
        //   **0 láº§n** trong `BizCarSv.Service.Report.cs`, cĂ²n `CountPaymentGJ`/`AmountOill`/`EnginerNumber` cĂ³ **12-14**
        //   láº§n vĂ  **`RptKPICreate` ghi Ä‘Ăºng bá»™ GJ/BP** â‡’ **hai tháº¿ há»‡ schema KPI cĂ¹ng tĂªn báº£ng `Rpt_KPI`**.
        app.MapGet("/api/report/kpi-formatted", async (AppDbContext db, ITenantContext t,
            string? autoID, string? dealerCode, string? rptYear, string? rptMonth, string? status) =>
        {
            // đŸ”´ #722 ÄĂNH CHĂNH #721: dĂ¹ng `RptKpiLegacy` (báº£ng `Rpt_KPI`), KHĂ”NG pháº£i `ReportKpi` (`Report_KPI`).
            var qy = db.RptKpiLegacies.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(autoID)) qy = qy.Where(x => x.AutoID == autoID!.Trim());
            if (!string.IsNullOrWhiteSpace(dealerCode)) qy = qy.Where(x => x.DealerCode == dealerCode!.Trim());
            if (!string.IsNullOrWhiteSpace(rptYear)) qy = qy.Where(x => x.RptYear == rptYear!.Trim());
            if (!string.IsNullOrWhiteSpace(rptMonth)) qy = qy.Where(x => x.RptMonth == rptMonth!.Trim());
            if (!string.IsNullOrWhiteSpace(status)) qy = qy.Where(x => x.Status == status!.Trim());

            var raw = await qy.AsNoTracking().ToListAsync();

            // === inner join mst_Dealer + FlagDealerHTC = 1 (nguá»“n) ===
            var htcDealers = await db.Dealers.Where(d => d.OrgId == t.OrgId).Select(d => d.DealerCode).ToListAsync();
            var afterDealerJoin = raw.Where(x => x.DealerCode != null && htcDealers.Contains(x.DealerCode)).ToList();
            var droppedByDealerJoin = raw.Count - afterDealerJoin.Count;

            // === inner join sys_user on (RptBy, DealerCode) â€” cáº·p khoĂ¡, khĂ´ng chá»‰ UserCode ===
            var users = await db.SysUsers.Where(u => u.OrgId == t.OrgId)
                .Select(u => new { u.UserCode, u.DealerCode, u.UserName }).ToListAsync();
            string? UserNameOf(string? by, string? dlr) =>
                users.FirstOrDefault(u => u.UserCode == by && u.DealerCode == dlr)?.UserName;
            var kept = afterDealerJoin.Where(x => UserNameOf(x.RptBy, x.DealerCode) != null).ToList();
            var droppedByUserJoin = afterDealerJoin.Count - kept.Count;

            decimal D(decimal? v) => v ?? 0m;
            // Nguá»“n cá»™ng cĂ¡c cá»™t thĂ nh pháº§n NGAY TRONG SQL â€” giá»¯ Ä‘Ăºng cĂ´ng thá»©c, khĂ´ng rĂºt gá»n.
            var rows = kept.Select(x => new
            {
                x.AutoID, x.DealerCode, x.RptYear, x.RptMonth, x.RptBy, x.Status,
                RptMonthText = "ThĂ¡ng " + x.RptMonth,
                UserName = UserNameOf(x.RptBy, x.DealerCode),
                EmployeeNumber = D(x.EnginerNumber) + D(x.AdvisoryNumber) + D(x.EnginerBP) + D(x.StaffOrther),
                CavityNumber = D(x.CavityRONumber) + D(x.CavityBPNumber) + D(x.CavityParkingNumber),
                CountCarGJ = D(x.CountPaymentGJ) + D(x.CountWarrantyGJ) + D(x.CountLocalGJ),
                CountCarBP = D(x.CountPaymentBP) + D(x.CountWarrantyBP) + D(x.CountLocalBP) + D(x.CountInsurancePaymentBP),
                CountCarService = D(x.CountPaymentGJ) + D(x.CountWarrantyGJ) + D(x.CountLocalGJ)
                                + D(x.CountPaymentBP) + D(x.CountWarrantyBP) + D(x.CountLocalBP) + D(x.CountInsurancePaymentBP),
                AmountGJ = D(x.AmountGJWarranty) + D(x.AmountGJLocal) + D(x.AmountGJPayment),
                AmountBP = D(x.AmountBPPayment) + D(x.AmountBPWarranty) + D(x.AmountBPPaymentInsurance) + D(x.AmountBPLocal),
                AmountService = D(x.AmountGJWarranty) + D(x.AmountGJLocal) + D(x.AmountGJPayment)
                              + D(x.AmountBPPayment) + D(x.AmountBPWarranty) + D(x.AmountBPPaymentInsurance) + D(x.AmountBPLocal),
                AmountPart = D(x.AmountPartRO) + D(x.AmountPartSO) + D(x.AmountOill),
                AmountWork = D(x.AmountServiceGJ) + D(x.AmountServiceBP),
                HourWork = D(x.HourGJ) + D(x.HourBP),
            })
            // Nguá»“n: order by t.RptYear, CAST(t.rptMonth AS INT) â€” chĂ­nh ORDER BY nĂ y CHá»NG LÆ¯NG cho logic C# bĂªn dÆ°á»›i.
            .OrderBy(x => x.RptYear).ThenBy(x => int.TryParse(x.RptMonth, out var m) ? m : 0).ToList();

            // === vĂ²ng tá»•ng cá»§a nguá»“n: TĂM cá»™t `+=`, HAI cá»™t `=` (láº¥y thĂ¡ng cuá»‘i â€” cĂ³ chá»§ Ă½) ===
            var total = new
            {
                RptMonthText = "TOTAL",
                EmployeeNumber = rows.Count == 0 ? 0m : rows[^1].EmployeeNumber,   // `=` chá»© khĂ´ng `+=`
                CavityNumber = rows.Count == 0 ? 0m : rows[^1].CavityNumber,       // `=` chá»© khĂ´ng `+=`
                CountCarGJ = rows.Sum(r => r.CountCarGJ), CountCarBP = rows.Sum(r => r.CountCarBP),
                CountCarService = rows.Sum(r => r.CountCarService),
                AmountGJ = rows.Sum(r => r.AmountGJ), AmountBP = rows.Sum(r => r.AmountBP),
                AmountService = rows.Sum(r => r.AmountService), AmountPart = rows.Sum(r => r.AmountPart),
                AmountWork = rows.Sum(r => r.AmountWork), HourWork = rows.Sum(r => r.HourWork),
            };

            // Nguá»“n chĂ¨n dĂ²ng Rá»–NG cho thĂ¡ng thiáº¿u, Ä‘Ăºng vá»‹ trĂ­ `InsertAt(month - 1)`.
            var present = rows.Select(r => r.RptMonth).ToHashSet();
            var missingMonths = Enumerable.Range(1, 12).Select(i => i.ToString())
                .Where(m => !present.Contains(m)).ToList();

            return Results.Ok(new
            {
                count = rows.Count, rows, total, missingMonths,
                droppedByDealerJoin, droppedByUserJoin,
                // ===== #721 =====
                twoInnerJoinsDropWholeMonthsAndBreakTheTotal = "HAI inner join LAM MAT TRON THANG DU LIEU (#410) â€” va cai thu hai con LAM SAI CA TONG: (1) FROM Rpt_KPI t join mst_Dealer dl on t.DealerCode=dl.DealerCode AND dl.FlagDealerHTC = 1 (--20160126) => dai ly KHONG phai HTC hoac KHONG CO trong Mst_Dealer => KPI khong bao gio hien. (2) select t.*, u.UserName from #tbl_Rpt_KPI t join sys_user u on t.RptBy = u.UserCode and t.DealerCode = u.DealerCode => nguoi lap bao cao nghi viec/doi ma/chuyen dai ly => DONG BAO CAO BIEN MAT khoi ket qua cuoi du bang tam da co no. VA VONG LAP TONG CUA C# CHAY TREN KET QUA SAU JOIN => dong TOTAL THIEU LUON THANG DO => khong phai mat mot dong hien thi ma la TONG NAM SAI, IM LANG",
                capacityUsedInsteadOfCount = "listMonthsInYear.Capacity > 0 â€” DUNG Capacity THAY VI Count: List<string>.Capacity la DUNG LUONG BO DEM, khong phai so phan tu; sau 12 lan Add no la 16 va KHONG BAO GIO giam khi Remove => dieu kien LUON TRUE ke ca khi danh sach da rong. HAU QUA THUC TE: VO HAI â€” foreach tren danh sach rong khong lam gi. Nhung Y DINH cua guard DA CHET (ho #407). Ghi dung muc do: sai ve y dinh, KHONG sai ve ket qua",
                twoColumnsAssignNotAccumulateIsIntentional = "HAI COT DUNG = THAY VI += GIUA VONG LAP TONG: iSumEmployeeNumber = Convert.ToInt32(row[EmployeeNumber]); iSumCavityNumber = Convert.ToInt32(row[CavityNumber]); trong khi TAM cot con lai deu +=. KIEM RA LA CO CHU Y VA XAC DINH: so nhan vien va so khoang KHONG cong don theo thang duoc (cong 12 thang ra so vo nghia) nen phai lay gia tri cua MOT thang; va cau SQL tra ve CO order by t.RptYear, CAST(t.rptMonth AS INT) => vong lap duyet DUNG THU TU => gia tri giu lai la cua THANG LON NHAT â€” XAC DINH, khong phai dong-bat-ky cua luat #411. Neu SQL kia KHONG co ORDER BY thi hai dong nay lap tuc thanh loi #411 => ORDER BY do DANG CHONG LUNG cho logic C#, khong phai trang tri",
                threeNolockDirtyRead = "BA with(nolock) (Rpt_KPI, mst_Dealer, #tbl_Rpt_KPI, sys_user) => DOC BAN â€” bao cao KPI co the lay ca dong dang trong transaction chua commit",
                misspeltColumnsKeptVerbatim = "HANG SAI CHINH TA â€” GIU NGUYEN VAN: cot AmountOill (dung phai la Oil) va CountOrtherBP / StaffOrther (dung phai la Other). Sua cho dung chinh ta = HONG KHOP DU LIEU",
                inconsistentCellRead = "BAT NHAT CACH DOC O: DUY NHAT CountCarGJ di qua row[CountCarGJ].ToString() roi Convert.ToInt32, chin cot kia doc thang Convert.ToInt32(row[...]). Hai duong nay nem HAI LOAI NGOAI LE KHAC NHAU khi gap DBNull (FormatException vs InvalidCastException). O day VO HAI vi SQL da boc isnull(t.<cot>, 0) cho MOI cot nguon",
                monthTextDependsOnStorageFormat = "Thang + t.RptMonth PHU THUOC CACH LUU THANG: CAST(t.rptMonth AS INT) o ORDER BY cho thay cot la CHUOI. Neu DB luu 01 thay vi 1 thi listMonthsInYear.Contains(1) KHONG KHOP => thang do bi coi la THIEU va CHEN THEM MOT DONG TRUNG. Chua truy duoc cach luu => GHI CO, KHONG KET LUAN",
                retracted721WroteColumnsIntoTheWrongEntity = "TU SUA (#722). O #721 toi ket luan dung (co HAI the he schema KPI) nhung SUA SAI CHO: toi them 27 cot GJ/BP vao entity ReportKpi â€” trong khi ReportKpi map bang Report_KPI (bo BDD/SCC/SCD/SCS) chu KHONG phai Rpt_KPI. Doc FormattedReport_KPIGet_ByYear moi lo ra: no doc ds.Tables[Report_KPI] con #721 doc ds.Tables[Rpt_KPI] â€” HAI BANG KHAC NHAU. Doi chung: trong Report_KPIGet_WithParams_New20221101, rk.CountPaymentGJ / rk.AmountOill / rk.AmountGJWarranty deu 0 LAN, con rk.EnginerNumber / rk.CavityRONumber / rk.StaffOrther co 2 LAN => hai bang CHIA SE nhom cot nhan su/khoang nhung KHAC HAN o phan chi tieu. Da sua: tao entity RIENG RptKpiLegacy (32 cot) + DbSet + CREATE TABLE, go 27 cot khoi ReportKpi, va tro endpoint nay sang entity dung",
                twoGenerationsOfKpiSchema = "Â§12 GAP: entity ReportKpi THIEU HAN 27 cot the he GJ/BP. Ban port cu chi co bo BDD/SCC/SCD/SCS/PDI/SPK â€” SCHEMA KHAC. Da doi chung: CountSCC va ServiceAmountSCCRoRepair xuat hien 0 LAN trong BizCarSv.Service.Report.cs, con CountPaymentGJ/AmountOill/EnginerNumber co 12-14 lan VA RptKPICreate ghi dung bo GJ/BP => HAI THE HE SCHEMA KPI CUNG TEN BANG Rpt_KPI",
            });
        }).RequireAuthorization();


        // ===== đŸ†đŸ”´đŸ”´ #932 `RptKPICreate`/`RptKPIUpdate` (LIVE, `BizCarSv.Service.Report.cs:3759/:4096`) â€” entity =====
        // `RptKpiLegacy` Ä‘Ă£ dá»±ng Ä‘á»§ 32 cá»™t tá»« #721/#722 (chá»‰ Ä‘á»ƒ phá»¥c vá»¥ bĂ¡o cĂ¡o `kpi-formatted` á»Ÿ trĂªn) nhÆ°ng
        // CHÆ¯A Tá»ªNG cĂ³ endpoint GHI â€” nhĂ¢n viĂªn nháº­p tay KPI hĂ ng thĂ¡ng khĂ´ng cĂ³ cĂ¡ch nĂ o lÆ°u dá»¯ liá»‡u.
        // Guard nguá»“n: `CheckExistRptKPIYearMonth` khoĂ¡ trĂ¹ng theo Bá»˜ BA `(DealerCode, RptYear, RptMonth)` â€” CHá»ˆ cĂ³
        // á»Ÿ Create; Update sá»­a theo `AutoID` khĂ´ng kiá»ƒm trĂ¹ng láº¡i. Mini gá»™p thĂ nh Má»˜T upsert theo bá»™ ba tá»± nhiĂªn
        // (khĂ´ng báº¯t client biáº¿t `AutoID` ká»¹ thuáº­t) â€” váº«n giá»¯ Ä‘Ăºng Ă½ nghÄ©a "má»—i Ä‘áº¡i lĂ½/thĂ¡ng chá»‰ má»™t báº£n ghi".
        app.MapPost("/api/report/kpi-legacy", async (RptKpiLegacyDto dto, AppDbContext db, ITenantContext t) =>
        {
            var dealer = (dto.DealerCode ?? "").Trim();
            var year = (dto.RptYear ?? "").Trim();
            var month = (dto.RptMonth ?? "").Trim();
            if (dealer.Length == 0 || year.Length == 0 || month.Length == 0)
                return Results.BadRequest(new { error = "Cáº§n DealerCode, RptYear, RptMonth." });
            var row = await db.RptKpiLegacies.FirstOrDefaultAsync(x => x.OrgId == t.OrgId
                && x.DealerCode == dealer && x.RptYear == year && x.RptMonth == month);
            var isNew = row is null;
            if (isNew)
                row = new RptKpiLegacy { OrgId = t.OrgId, DealerCode = dealer, RptYear = year, RptMonth = month,
                    AutoID = "KPI" + DateTime.Now.ToString("yyMMddHHmmss"), CreatedDate = DateTime.Now };
            row!.RptBy = dto.RptBy; row.Status = dto.Status;
            row.EnginerNumber = dto.EnginerNumber; row.AdvisoryNumber = dto.AdvisoryNumber; row.EnginerBP = dto.EnginerBP;
            row.StaffOrther = dto.StaffOrther; row.CavityRONumber = dto.CavityRONumber; row.CavityBPNumber = dto.CavityBPNumber;
            row.CavityParkingNumber = dto.CavityParkingNumber;
            row.CountPaymentGJ = dto.CountPaymentGJ; row.CountWarrantyGJ = dto.CountWarrantyGJ; row.CountLocalGJ = dto.CountLocalGJ;
            row.CountRepairedGJ = dto.CountRepairedGJ; row.CountOtherGJ = dto.CountOtherGJ;
            row.CountPaymentBP = dto.CountPaymentBP; row.CountWarrantyBP = dto.CountWarrantyBP; row.CountLocalBP = dto.CountLocalBP;
            row.CountRepairedBP = dto.CountRepairedBP; row.CountOrtherBP = dto.CountOrtherBP; row.CountInsurancePaymentBP = dto.CountInsurancePaymentBP;
            row.AmountGJWarranty = dto.AmountGJWarranty; row.AmountGJLocal = dto.AmountGJLocal; row.AmountGJPayment = dto.AmountGJPayment;
            row.AmountBPPayment = dto.AmountBPPayment; row.AmountBPWarranty = dto.AmountBPWarranty; row.AmountBPLocal = dto.AmountBPLocal;
            row.AmountBPPaymentInsurance = dto.AmountBPPaymentInsurance;
            row.AmountPartRO = dto.AmountPartRO; row.AmountPartSO = dto.AmountPartSO; row.AmountOill = dto.AmountOill;
            row.AmountServiceGJ = dto.AmountServiceGJ; row.AmountServiceBP = dto.AmountServiceBP;
            row.HourGJ = dto.HourGJ; row.HourBP = dto.HourBP;
            if (isNew) db.RptKpiLegacies.Add(row);
            await db.SaveChangesAsync();
            return Results.Ok(new { row.AutoID, row.DealerCode, row.RptYear, row.RptMonth, isNew,
                noteOnGuard = "nguon CheckExistRptKPIYearMonth chan trung (DealerCode,RptYear,RptMonth) o Create â€” Mini gop Create/Update thanh upsert theo dung bo ba do" });
        }).RequireAuthorization();


        // ===== đŸ”´đŸ”´ #720 TRáº¢ Ná»¢ `Mst_BOMDtl` â€” Tá»’N Tá»I THIá»‚U THEO Äá»NH Má»¨C BOM (`StationInvQtyMin`) =====
        // Ná»£ má»Ÿ á»Ÿ #689 (`miniModelGap`: *"Mini chÆ°a mĂ´ hĂ¬nh hoĂ¡ `Mst_BOMDtl` theo `PartCode` â‡’ nhĂ¡nh
        // `StationInvQtyMin` chÆ°a port Ä‘Æ°á»£c Ä‘áº§y Ä‘á»§"*). Nguá»“n `BizCarSv.ZTemp.cs:1395-1480`.
        // â†’ `GET /api/report/station-inv-qtymin-bom`.
        // đŸ“Œ Má»™t ná»­a ná»£ **Ä‘Ă£ tá»± Ä‘Ă³ng**: `ServicePart` **nay Ä‘Ă£ cĂ³** `DealerCode` (kiá»ƒm láº¡i thá»±c táº¿, khĂ´ng nhá»› theo Ä‘áº§u).
        //   Ná»­a cĂ²n láº¡i â€” `Mst_BOMDtl` â€” vĂ¡ á»Ÿ lÆ°á»£t nĂ y.
        //
        // đŸ”´đŸ”´đŸ”´ **PHĂT HIá»†N Má»I â€” Bá»˜ Lá»ŒC Äáº I LĂ CHUYá»‚N Tá»ª `WHERE` SANG `inner join` â‡’ Máº¤T DĂ’NG LĂC Äá»ŒC** (#410):
        //     `--and (N'@strDealerCode' = '' or smp.DealerCode = N'@strDealerCode')`   â† **Ä‘Ă£ bá»‹ comment**
        //     `inner join #tbl_Mst_Dealer_Filter f on smp.DealerCode = f.DealerCode`      â† **thay báº±ng dĂ²ng nĂ y**
        //   Báº£ng `#tbl_Mst_Dealer_Filter` dá»±ng tá»« `Mst_Dealer`, nĂªn phá»¥ tĂ¹ng cá»§a má»™t Ä‘áº¡i lĂ½ **khĂ´ng cĂ³ trong danh má»¥c
        //   `Mst_Dealer`** sáº½ **biáº¿n máº¥t khá»i bĂ¡o cĂ¡o** â€” trong khi báº£n `WHERE` cÅ© (Ä‘ang bá»‹ comment) thĂ¬ **khĂ´ng** loáº¡i.
        //   â‡’ Äá»•i chá»— má»™t Ä‘iá»u kiá»‡n tá»« `WHERE` sang `JOIN` **Ä‘á»•i luĂ´n ngá»¯ nghÄ©a**; khĂ´ng ai Ä‘Ă¡nh dáº¥u lĂ  thay Ä‘á»•i nghiá»‡p vá»¥.
        //   â ï¸ VĂ  khi `@strDealerCode` rá»—ng, báº£ng lá»c chá»©a **má»i** Ä‘áº¡i lĂ½ â‡’ join **váº«n** loáº¡i phá»¥ tĂ¹ng cĂ³ `DealerCode`
        //     má»“ cĂ´i. Tá»©c tĂ¡c dá»¥ng phá»¥ **khĂ´ng biáº¿n máº¥t** ká»ƒ cáº£ khi ngÆ°á»i dĂ¹ng khĂ´ng lá»c gĂ¬.
        // đŸ”´đŸ”´đŸ”´ **Ná»I Báº¢NG Vá»I CHĂNH NĂ“ â‡’ Bá»˜ Lá»ŒC BOM Bá» VĂ” HIá»†U** (Ä‘Ă£ ghi á»Ÿ #689, nay **Ä‘á»c láº¡i xĂ¡c nháº­n nguyĂªn vÄƒn**):
        //     `inner join #tbl_Mst_BOM_Filter t on **t.BOMCode = t.BOMCode**`   â† láº½ ra `mb.BOMCode = t.BOMCode`
        //   â‡’ `mb` khĂ´ng bá»‹ rĂ ng buá»™c â‡’ láº¥y **má»i** `Mst_BOM`, rá»“i `inner join Mst_BOMDtl on mb.BOMCode = mbdt.BOMCode`
        //     â‡’ **toĂ n bá»™ Ä‘á»‹nh má»©c cá»§a má»i BOM**; báº£ng `#tbl_Mst_BOM_Filter` dá»±ng cĂ´ng phu rá»“i **vá»©t Ä‘i**.
        // đŸ”´ **MĂƒ Äáº I LĂ TEST Bá» Bá» QUĂN**: `--and (N'VC048' = '' or t.DealerCode = N'VC048')` náº±m ngay trĂªn dĂ²ng
        //   Ä‘ang cháº¡y. Port dĂ²ng ACTIVE; ghi láº¡i nhÆ° **mĂ¹i**.
        // âª **Ă‚M TĂNH â€” `into objTableName_Ser_Mst_Part` KHĂ”NG pháº£i báº£ng tháº­t**: thoáº¡t nhĂ¬n giá»‘ng placeholder chÆ°a thay
        //   â‡’ sáº½ táº¡o **báº£ng vÄ©nh viá»…n dĂ¹ng chung giá»¯a cĂ¡c phiĂªn**. ÄĂ£ kiá»ƒm: `:1395` khai bĂ¡o
        //   `object objTableName_Ser_Mst_Part = "#tbl_Ser_MST_Part";` vĂ  `:1474` **cĂ³** dĂ²ng `Replace` tÆ°Æ¡ng á»©ng
        //   (Ä‘áº¿m token theo #669: **9** láº§n = khai bĂ¡o Ă—2 + SQL Ă—3 + Replace Ă—2 + template Ă—1 + comment Ă—1 â€” bĂ¬nh thÆ°á»ng).
        //   â‡’ **ÄĂºng lĂ  báº£ng táº¡m.** Ghi âª vĂ¬ suĂ½t bĂ¡o nháº§m má»™t lá»—i náº·ng (Ä‘Ăºng luáº­t vá»«a rĂºt á»Ÿ #719).
        app.MapGet("/api/report/station-inv-qtymin-bom", async (AppDbContext db, ITenantContext t,
            string? bomCode, string? dealerCode) =>
        {
            var bc = (bomCode ?? "").Trim();
            var dc = (dealerCode ?? "").Trim();

            // Nguá»“n dá»±ng #tbl_Mst_BOM_Filter (lá»c theo bomCode) rá»“i Ná»I SAI nĂªn vá»©t Ä‘i.
            // Port: tĂ­nh Cáº¢ HAI Ä‘á»ƒ Ä‘o Ä‘Ăºng pháº§n nguá»“n Ä‘ang láº¥y thá»«a.
            var linesAll = await db.BomLines.Where(x => x.OrgId == t.OrgId && x.PartCode != null).AsNoTracking().ToListAsync();
            var linesFiltered = bc.Length == 0 ? linesAll
                : linesAll.Where(x => x.BOMCode == bc).ToList();

            var partCodes = linesFiltered.Select(x => x.PartCode!).Distinct().ToList();
            var partsQ = db.ServiceParts.Where(p => p.OrgId == t.OrgId && partCodes.Contains(p.PartCode));
            var parts = await partsQ.Select(p => new { p.PartCode, p.DealerCode, p.PartID, p.Quantity, p.MinQuantity })
                .ToListAsync();

            // Nguá»“n ná»‘i `inner join #tbl_Mst_Dealer_Filter` â‡’ phá»¥ tĂ¹ng cĂ³ DealerCode KHĂ”NG cĂ³ trong Mst_Dealer bá»‹ LOáº I.
            var dealerCodes = await db.Dealers.Where(d => d.OrgId == t.OrgId)
                .Select(d => d.DealerCode).ToListAsync();
            var scoped = dc.Length == 0 ? dealerCodes : dealerCodes.Where(x => x == dc).ToList();
            var kept = parts.Where(p => p.DealerCode != null && scoped.Contains(p.DealerCode)).ToList();
            var droppedByDealerJoin = parts.Count - kept.Count;
            var orphanDealerCodes = parts.Where(p => p.DealerCode == null || !dealerCodes.Contains(p.DealerCode))
                .Select(p => p.DealerCode).Distinct().ToList();

            return Results.Ok(new
            {
                bomCode = bc, dealerCode = dc,
                count = kept.Count, items = kept,
                // Äo Ä‘Ăºng pháº§n nguá»“n láº¥y THá»ªA vĂ¬ ná»‘i báº£ng vá»›i chĂ­nh nĂ³.
                bomLinesIfFilterWorked = linesFiltered.Count,
                bomLinesSourceActuallyUses = linesAll.Count,
                extraLinesFromBrokenSelfJoin = linesAll.Count - linesFiltered.Count,
                droppedByDealerJoin, orphanDealerCodes,
                // ===== #720 =====
                dealerFilterMovedFromWhereToInnerJoin = "PHAT HIEN MOI â€” BO LOC DAI LY CHUYEN TU WHERE SANG inner join => MAT DONG LUC DOC (#410): dong --and (N@strDealerCode = '' or smp.DealerCode = N@strDealerCode) DA BI COMMENT, thay bang inner join #tbl_Mst_Dealer_Filter f on smp.DealerCode = f.DealerCode. Bang loc dung tu Mst_Dealer nen phu tung cua mot dai ly KHONG CO trong danh muc Mst_Dealer se BIEN MAT khoi bao cao â€” trong khi ban WHERE cu (dang bi comment) thi KHONG loai. Doi cho mot dieu kien tu WHERE sang JOIN DOI LUON NGU NGHIA, khong ai danh dau la thay doi nghiep vu. Va khi @strDealerCode rong, bang loc chua MOI dai ly => join VAN loai phu tung co DealerCode mo coi => tac dung phu KHONG bien mat ke ca khi nguoi dung khong loc gi",
                selfJoinDisablesBomFilterConfirmed = "NOI BANG VOI CHINH NO => BO LOC BOM BI VO HIEU (da ghi o #689, nay doc lai xac nhan nguyen van): inner join #tbl_Mst_BOM_Filter t on t.BOMCode = t.BOMCode â€” le ra mb.BOMCode = t.BOMCode => mb khong bi rang buoc => lay MOI Mst_BOM roi inner join Mst_BOMDtl on mb.BOMCode = mbdt.BOMCode => TOAN BO dinh muc cua moi BOM; bang #tbl_Mst_BOM_Filter dung cong phu roi VUT DI. Da do bang extraLinesFromBrokenSelfJoin",
                testDealerCodeLeftBehind = "MA DAI LY TEST BI BO QUEN: --and (NVC048 = '' or t.DealerCode = NVC048) nam ngay tren dong dang chay. Port dong ACTIVE; ghi lai nhu MUI",
                negativeTempTableIsReallyTemp = "AM TINH: into objTableName_Ser_Mst_Part KHONG phai bang that. Thoat nhin giong placeholder chua thay => se tao BANG VINH VIEN dung chung giua cac phien. Da kiem: :1395 khai bao object objTableName_Ser_Mst_Part = #tbl_Ser_MST_Part; va :1474 CO dong Replace tuong ung (dem token theo #669: 9 lan = khai bao x2 + SQL x3 + Replace x2 + template x1 + comment x1 â€” binh thuong) => DUNG la bang tam. Ghi vi suyt bao nham mot loi nang (dung luat vua rut o #719)",
                debtHalfClosedByItself = "Mot nua no da tu dong: ServicePart NAY DA CO DealerCode (kiem lai thuc te, khong nho theo dau). Nua con lai â€” Mst_BOMDtl â€” va o luot nay bang cach them BOMCode + PartCode vao BomLine (Â§12 bon cho)",
            });
        }).RequireAuthorization();


        // ===== đŸ”´đŸ”´đŸ”´ #718 API CHUNG Äá»ŒC/GHI DANH Má»¤C `CommonGetMasterData` + `CommonSaveMasterData` =====
        // `BizCarSv.Common.cs` â€” `Get` :1323-1436 md5 `e86733cf` Â· `Save` :1438-1629 md5 `aad66ccf`
        // (**cáº£ hai KHá»P mĂ¡y 150, cĂ¹ng offset**); whitelist `myCommon_GetSupportedTable` :687-739.
        // WS LIVE `WSCarSv.asmx.cs:470` / `:549`. â†’ `GET|POST /api/common/masterdata`.
        // â ï¸ **BáºªY #413 Dáº NG FILE**: thÆ° má»¥c WS cĂ³ **BA** báº£n â€” `WSCarSv.asmx.**20210208**.cs`, `â€¦**20210412**.cs`,
        //   vĂ  `WSCarSv.asmx.cs`. Hai báº£n cĂ³ háº­u tá»‘ ngĂ y lĂ  **Ä‘Ă³ng bÄƒng**; Ä‘Ă£ Ä‘á»c **báº£n khĂ´ng háº­u tá»‘** (LIVE).
        //   á» báº£n LIVE hai hĂ m náº±m á»Ÿ `:470`/`:549`, khĂ¡c háº³n `:427`/`:493` cá»§a báº£n 2021 â‡’ Ä‘á»c nháº§m lĂ  lá»‡ch cáº£ thĂ¢n hĂ m.
        //
        // đŸ”´đŸ”´đŸ”´ **`Ser_Customer` Náº°M TRONG DANH SĂCH "MASTER DATA"** â€” cĂ¹ng chá»— vá»›i `Mst_Color`, `Mst_Port`â€¦
        //   NhÆ°ng nĂ³ **khĂ´ng pháº£i danh má»¥c**: Ä‘Ă³ lĂ  báº£ng **dá»¯ liá»‡u cĂ¡ nhĂ¢n khĂ¡ch hĂ ng** (tĂªn Â· Ä‘iá»‡n thoáº¡i Â· email Â·
        //   mĂ£ sá»‘ thuáº¿ Â· **sá»‘ tĂ i khoáº£n ngĂ¢n hĂ ng** â€” Ä‘Ăºng bá»™ 29 cá»™t Ä‘Ă£ Ä‘á»c á»Ÿ #715).
        //   Cá»™ng vá»›i `"*"` (láº¥y **má»i** cá»™t) + bá»™ lá»c do **client tá»± Ä‘áº·t** + **cĂ¹ng API cho phĂ©p GHI** â‡’ má»™t endpoint
        //   duy nháº¥t Ä‘á»c/ghi Ä‘Æ°á»£c toĂ n bá»™ khĂ¡ch hĂ ng. **Whitelist lĂ  guard DUY NHáº¤T** Ä‘á»©ng giá»¯a.
        // đŸ”´đŸ”´ **BA Báº¢NG Tá»ªNG Náº°M TRONG WHITELIST NAY Bá» COMMENT**: `//"Mst_Param"` Â· `//"Sys_Group"` Â· `//"Map_SG_SU"`.
        //   Hai cĂ¡i sau lĂ  **báº£ng PHĂ‚N QUYá»€N** (nhĂ³m há»‡ thá»‘ng vĂ  Ă¡nh xáº¡ nhĂ³mâ†”ngÆ°á»i dĂ¹ng) â‡’ dáº¥u váº¿t cho tháº¥y API chung
        //   **Ä‘Ă£ tá»«ng phÆ¡i báº£ng phĂ¢n quyá»n**. Nay Ä‘Ă£ Ä‘Ă³ng â€” ghi láº¡i vĂ¬ nĂ³ cho biáº¿t **hÆ°á»›ng tiáº¿n hoĂ¡** cá»§a guard
        //   (cĂ¹ng cĂ¡ch Ä‘á»c Ä‘Ă£ dĂ¹ng á»Ÿ #716). **KhĂ´ng káº¿t luáº­n** thá»i Ä‘iá»ƒm hay háº­u quáº£.
        // đŸ”´đŸ”´đŸ”´ **#404 â€” HAI ÄÆ¯á»œNG, HAI CHUáº¨N Lá»ŒC**: `Get` **CĂ“** vĂ²ng
        //     `for (iâ€¦) arrobjParamsTriple[i] = SqlUtils.ProtectInjection(...)`
        //   cĂ²n `Save` **KHĂ”NG cĂ³** bÆ°á»›c lá»c nĂ o tÆ°Æ¡ng Ä‘Æ°Æ¡ng. â ï¸ `Save` Ä‘i qua `_dbMain.SaveData(DataTable)` nĂªn cĂ³ thá»ƒ
        //   Ä‘Ă£ tham sá»‘ hoĂ¡ bĂªn trong â‡’ **ghi cá», KHĂ”NG káº¿t luáº­n lĂ  lá»— há»•ng**; nhÆ°ng **báº¥t Ä‘á»‘i xá»©ng thĂ¬ lĂ  tháº­t**.
        // đŸ”´đŸ”´ **`ProtectInjection` ĂP SAI Háº T**: `arrobjParamsTriple` lĂ  bá»™ **BA** (cá»™t, toĂ¡n tá»­, giĂ¡ trá»‹), mĂ  vĂ²ng láº·p
        //   cháº¡y `i < Length` trĂªn **toĂ n máº£ng** â‡’ **tĂªn cá»™t vĂ  toĂ¡n tá»­ cÅ©ng bá»‹ "protect"**, khĂ´ng riĂªng giĂ¡ trá»‹.
        //   Lá»c chuá»—i thay cho `SqlParameter` â€” Ä‘Ăºng khuĂ´n cÅ© mĂ  DMS.Sales Ä‘Ă£ thay báº±ng `StdStr`/`StdDate`.
        // đŸ”´đŸ”´đŸ”´ **KHá»I CHUáº¨N HOĂ `.Trim()` Bá» COMMENT TRá»ŒN** trong `Save`: Ä‘oáº¡n duyá»‡t má»i cá»™t `string` cá»§a má»i dĂ²ng
        //   `Added`/`Modified` Ä‘á»ƒ cáº¯t khoáº£ng tráº¯ng **Ä‘Ă£ bá»‹ táº¯t** â‡’ `"HTV "` ghi tháº³ng vĂ o danh má»¥c vĂ  **khĂ´ng khá»›p**
        //   `"HTV"` khi tra. Ná»‘i tháº³ng vá»›i há» "tra danh má»¥c **báº±ng TĂN**" (#701 Â· #715 Â· #686): guard lĂ m sáº¡ch náº±m á»Ÿ
        //   Ä‘Ă¢y thĂ¬ Ä‘Ă£ táº¯t, cĂ²n bĂªn tra thĂ¬ so **báº±ng**.
        // đŸ”´đŸ”´đŸ”´ **KHá»I `SpecialRecheck` Bá» COMMENT TRá»ŒN** (`/* â€¦ */`): nĂ³ kiá»ƒm **trĂ¹ng `SpecCode` Ä‘ang hoáº¡t Ä‘á»™ng**
        //     `select t.SpecCode, Count(0) from Mst_CarPrice t where t.FlagActive = '1' group by t.SpecCode having Count(0) > 1`
        //   â‡’ **guard chá»‘ng trĂ¹ng giĂ¡ xe ÄĂƒ Táº®T** â‡’ cĂ³ thá»ƒ tá»“n táº¡i **hai dĂ²ng giĂ¡ cĂ¹ng `SpecCode` cĂ¹ng Ä‘ang hiá»‡u lá»±c**,
        //     vĂ  má»i mĂ n tra giĂ¡ dĂ¹ng `top 1` sáº½ láº¥y **dĂ²ng báº¥t ká»³** â€” ná»‘i tháº³ng vá»›i chuá»—i #411/#415 Ä‘Ă£ gáº·p liĂªn tá»¥c.
        // đŸ”´đŸ”´ **GHI Báº¢NG DO CLIENT CHá»ˆ Äá»NH**: `_dbMain.SaveData(arrstrTableNamesCouple[i], dtRefine)` â€” **tĂªn báº£ng**
        //   vĂ  **toĂ n bá»™ `DataSet`** Ä‘á»u do client gá»­i; client quyáº¿t Ä‘á»‹nh cá»™t nĂ o Ä‘Æ°á»£c ghi trong **22** báº£ng Ä‘Ă³.
        // đŸ”´ **`strTableName.ToUpper()` ÄI THáº²NG VĂ€O SQL** â‡’ phá»¥ thuá»™c **collation** cá»§a CSDL: collation phĂ¢n biá»‡t hoa
        //   thÆ°á»ng (CS) thĂ¬ `SER_CUSTOMER` â‰  `Ser_Customer` â‡’ **má»i lá»i gá»i há»ng**. ÄĂºng ná»£ Ä‘Ă£ má»Ÿ á»Ÿ #681.
        // âª **DÆ¯Æ NG TĂNH â€” `RollbackSafety` á»Ÿ lá»‘i ra THĂ€NH CĂ”NG cá»§a `Get` lĂ  ÄĂNG**, khĂ´ng pháº£i bá»‡nh #710/#711:
        //   Ä‘Ă¢y lĂ  hĂ m **chá»‰ Ä‘á»c**, rollback Ä‘á»ƒ **khĂ´ng giá»¯ khoĂ¡**. KhĂ¡c háº³n `Email_Config_Delete` (#710) nÆ¡i transaction
        //   Ä‘Æ°á»£c má»Ÿ cho má»™t CSDL **khĂ´ng há» dĂ¹ng tá»›i**.
        // âª **DÆ¯Æ NG TĂNH â€” `Save` KIá»‚M Äá»¦ HAI Váº¾**: vá»«a kiá»ƒm `DataSet` **cĂ³** báº£ng Ä‘Ă³ (`CommonSaveMasterData_TableNotFound`),
        //   vá»«a kiá»ƒm báº£ng **náº±m trong whitelist** (`â€¦_TableNotSupported`) â€” hai mĂ£ lá»—i **tĂ¡ch báº¡ch**, khĂ¡c thĂ³i quen
        //   gá»™p-hai-nguyĂªn-nhĂ¢n-má»™t-mĂ£ Ä‘Ă£ ghi á»Ÿ #587/#712.
        // đŸ“Œ Quan sĂ¡t phá»¥ (hĂ m káº¿ bĂªn, chÆ°a port): `myCommon_GetAbilityOfUser` (`:717`) káº¿t báº±ng `return dt.Rows[0];`
        //   **khĂ´ng kiá»ƒm `Rows.Count`** â‡’ mĂ£ ngÆ°á»i dĂ¹ng khĂ´ng tá»“n táº¡i â‡’ IndexOutOfRange (há» #709/#711/#714).
        app.MapGet("/api/common/masterdata", async (AppDbContext db, ITenantContext t, string? tableName) =>
        {
            // Whitelist CHĂ‰P NGUYĂN VÄ‚N `myCommon_GetSupportedTable` â€” 22 tĂªn Ä‘ang sá»‘ng.
            string[] supported = {
                "MST_AREA", "MST_CARPRICE", "MST_COLOR", "MST_DEALER", "MST_DEALERTYPE",
                "SER_MST_MODEL", "SER_MST_TRADEMARK", "SER_MST_CUSTOMERTYPE", "MST_PAYMENTTYPE",
                "MST_PORT", "MST_PORTTYPE", "MST_SALESORDERTYPE", "MST_STORAGE", "SER_MST_LOCATION",
                "SER_CUSTOMER", "SER_MST_SERVICE", "SER_MST_PART", "MST_SER_APPTYPE",
                "MST_STAFF", "MST_COMPARTMENT", "MST_PLATECOLOR",
            };
            // â€¦vĂ  BA tĂªn ÄĂƒ Bá» COMMENT trong nguá»“n â€” giá»¯ láº¡i Ä‘á»ƒ Ä‘o, KHĂ”NG cho phĂ©p.
            string[] commentedOut = { "MST_PARAM", "SYS_GROUP", "MAP_SG_SU" };

            var tn = (tableName ?? "").Trim().ToUpper();   // nguá»“n: strTableName.ToUpper()
            if (tn.Length == 0 || !supported.Contains(tn))
                return Results.BadRequest(new
                {
                    error = "ErrCarSv.CommonGetMasterData_TableNameNotSupported", tableName = tn,
                    wasCommentedOutInSource = commentedOut.Contains(tn),
                    supportedCount = supported.Length,
                });

            // Ănh xáº¡ sang DbSet Mini nĂ o ÄĂƒ mĂ´ hĂ¬nh hoĂ¡; pháº§n cĂ²n láº¡i ghi ná»£, khĂ´ng bá»‹a.
            object? rows = tn switch
            {
                "SER_CUSTOMER" => await db.ServiceCustomers.Where(x => x.OrgId == t.OrgId).Take(500)
                    .Select(x => new { x.CusCode, x.CusName, x.DealerCode, x.Mobile, x.Email, x.FlagActive }).ToListAsync(),
                "SER_MST_CUSTOMERTYPE" => await db.CustomerTypes.Where(x => x.OrgId == t.OrgId).Take(500)
                    .Select(x => new { x.CusTypeCode, x.CusTypeName, x.DealerCode, x.FlagActive }).ToListAsync(),
                "MST_DEALER" => await db.Dealers.Where(x => x.OrgId == t.OrgId).Take(500)
                    .Select(x => new { x.DealerCode, x.DealerName, x.BUCode, x.ProvinceCode }).ToListAsync(),
                _ => null,
            };

            return Results.Ok(new
            {
                tableName = tn,
                modelled = rows is not null,
                rows,
                // ===== #718 =====
                serCustomerIsInsideTheMasterDataWhitelist = "Ser_Customer NAM TRONG DANH SACH master data â€” cung cho voi Mst_Color, Mst_Portâ€¦ Nhung no KHONG PHAI DANH MUC: do la bang DU LIEU CA NHAN KHACH HANG (ten, dien thoai, email, ma so thue, SO TAI KHOAN NGAN HANG â€” dung bo 29 cot da doc o #715). Cong voi * (lay MOI cot) + bo loc do CLIENT tu dat + CUNG API cho phep GHI => mot endpoint duy nhat doc/ghi duoc toan bo khach hang. WHITELIST LA GUARD DUY NHAT dung giua",
                threeTablesWereCommentedOutOfWhitelist = "BA BANG TUNG NAM TRONG WHITELIST NAY BI COMMENT: //Mst_Param, //Sys_Group, //Map_SG_SU. Hai cai sau la BANG PHAN QUYEN (nhom he thong va anh xa nhom-nguoi dung) => dau vet cho thay API chung DA TUNG PHOI BANG PHAN QUYEN. Nay da dong â€” ghi lai vi no cho biet HUONG TIEN HOA cua guard (cung cach doc da dung o #716). KHONG KET LUAN thoi diem hay hau qua",
                getFiltersButSaveDoesNot = "#404 â€” HAI DUONG, HAI CHUAN LOC: Get CO vong for (iâ€¦) arrobjParamsTriple[i] = SqlUtils.ProtectInjection(...) con Save KHONG co buoc loc nao tuong duong. Save di qua _dbMain.SaveData(DataTable) nen CO THE da tham so hoa ben trong => GHI CO, KHONG KET LUAN la lo hong; nhung BAT DOI XUNG thi la THAT",
                protectInjectionAppliedAtWrongGranularity = "ProtectInjection AP SAI HAT: arrobjParamsTriple la bo BA (cot, toan tu, gia tri), ma vong lap chay i < Length tren TOAN MANG => TEN COT VA TOAN TU CUNG BI protect, khong rieng gia tri. Loc chuoi thay cho SqlParameter â€” dung khuon cu ma DMS.Sales da thay bang StdStr/StdDate",
                trimBlockIsCommentedOut = "KHOI CHUAN HOA .Trim() BI COMMENT TRON trong Save: doan duyet moi cot string cua moi dong Added/Modified de cat khoang trang DA BI TAT => HTV-co-dau-cach ghi thang vao danh muc va KHONG KHOP HTV khi tra. Noi thang voi ho tra-danh-muc-bang-TEN (#701, #715, #686): guard lam sach nam o day thi da tat, con ben tra thi so BANG",
                specialRecheckIsCommentedOut = "KHOI SpecialRecheck BI COMMENT TRON (/* â€¦ */): no kiem TRUNG SpecCode DANG HOAT DONG â€” select t.SpecCode, Count(0) from Mst_CarPrice t where t.FlagActive = 1 group by t.SpecCode having Count(0) > 1 => GUARD CHONG TRUNG GIA XE DA TAT => co the ton tai HAI DONG GIA cung SpecCode cung dang hieu luc, va moi man tra gia dung top 1 se lay DONG BAT KY â€” noi thang voi chuoi #411/#415",
                saveWritesTableChosenByClient = "GHI BANG DO CLIENT CHI DINH: _dbMain.SaveData(arrstrTableNamesCouple[i], dtRefine) â€” TEN BANG va TOAN BO DataSet deu do client gui; client quyet dinh cot nao duoc ghi trong 22 bang do",
                tableNameUpperCasedIntoSql = "strTableName.ToUpper() DI THANG VAO SQL => phu thuoc COLLATION cua CSDL: collation phan biet hoa thuong (CS) thi SER_CUSTOMER khac Ser_Customer => MOI LOI GOI HONG. Dung no da mo o #681",
                positiveRollbackOnSuccessIsCorrectHere = "DUONG TINH: RollbackSafety o loi ra THANH CONG cua Get la DUNG, khong phai benh #710/#711 â€” day la ham CHI DOC, rollback de KHONG GIU KHOA. Khac han Email_Config_Delete (#710) noi transaction duoc mo cho mot CSDL KHONG HE DUNG TOI",
                positiveSaveChecksBothSidesWithDistinctCodes = "DUONG TINH: Save KIEM DU HAI VE â€” vua kiem DataSet CO bang do (CommonSaveMasterData_TableNotFound), vua kiem bang NAM TRONG whitelist (â€¦_TableNotSupported) â€” HAI MA LOI TACH BACH, khac thoi quen gop-hai-nguyen-nhan-mot-ma da ghi o #587/#712",
                sideObservation = "Quan sat phu (ham ke ben, chua port): myCommon_GetAbilityOfUser (:717) ket bang return dt.Rows[0]; KHONG kiem Rows.Count => ma nguoi dung khong ton tai => IndexOutOfRange (ho #709/#711/#714)",
                threeWsFilesTrap = "BAY #413 DANG FILE: thu muc WS co BA ban â€” WSCarSv.asmx.20210208.cs, â€¦20210412.cs, va WSCarSv.asmx.cs. Hai ban co hau to ngay la DONG BANG; da doc BAN KHONG HAU TO (LIVE). O ban LIVE hai ham nam o :470/:549, khac han :427/:493 cua ban 2021 => doc nham la lech ca than ham",
                miniModelGap = "Mini moi mo hinh hoa 3/22 bang trong whitelist (SER_CUSTOMER, SER_MST_CUSTOMERTYPE, MST_DEALER); 19 bang con lai tra modelled=false. Va Mini KHONG port duong GHI chung (CommonSaveMasterData) vi no ghi bang tuy y do client chon â€” ghi NO co chu dich",
            });
        }).RequireAuthorization();


        // ===== đŸ”´đŸ”´đŸ”´ #716 Cá»”NG Äá»I TĂC GHI XE `ProcessCarCreate` + `ProcessCarUpdate` =====
        // `BizCarSv.Car.cs` â€” `Create` :1738-1975 md5 `85d56f7b` Â· `Update` :1977-2123 md5 `afe5845c`
        // (**cáº£ hai KHá»P mĂ¡y 150, cĂ¹ng offset**). â†’ `POST /api/partner/cars`, `PUT /api/partner/cars/{carID}`.
        // Anh em cá»§a #715 trong cĂ¹ng cá»•ng Ä‘á»‘i tĂ¡c; Ä‘á»‘i chiáº¿u cáº·p create/update theo luáº­t #404.
        //
        // đŸ”´đŸ”´đŸ”´ **#404 â€” HAI GUARD Äá»I Cá»°C, VĂ€ PHáº M VI Lá»†CH NHAU**:
        //   Â· `Create` â†’ `CheckExistPlateNo` (`BizCarSv.**Customer**.cs:185`) â€” nĂ©m **KHI TĂŒM THáº¤Y**
        //     (`if (dtTable != null && dtTable.Rows.Count > 0) throw Ser_PlateNo_Exist`), tra theo **Bá»˜ BA**
        //     `PlateNo` + **`DealerCode`** + `IsActive="1"`.
        //   Â· `Update` â†’ `CheckExistCarID` (`BizCarSv.Car.cs:52`) â€” nĂ©m **KHI KHĂ”NG TĂŒM THáº¤Y**
        //     (`if (dtCar == null || dtCar.Rows.Count == 0) throw Ser_CarID_NotFound`), tra theo **Bá»˜ ÄĂ”I**
        //     `CarID` + `IsActive` â€” **KHĂ”NG cĂ³ `DealerCode`**.
        //   â‡’ đŸ”´ **Äáº¡i lĂ½ A Sá»¬A ÄÆ¯á»¢C XE Cá»¦A Äáº I LĂ B** náº¿u biáº¿t `CarID`: khi táº¡o thĂ¬ pháº¡m vi Ä‘áº¡i lĂ½ Ä‘Æ°á»£c kiá»ƒm, khi sá»­a
        //     thĂ¬ **khĂ´ng**. CĂ¹ng dáº¡ng "thao tĂ¡c xuyĂªn Ä‘áº¡i lĂ½" cá»§a #711, nhÆ°ng Ä‘Ă¢y **chĂ­nh luáº­t #404 lĂ´i ra** â€” Ä‘á»c
        //     riĂªng tá»«ng hĂ m thĂ¬ cáº£ hai Ä‘á»u "cĂ³ guard".
        // âªâª **DÆ¯Æ NG TĂNH Lá»N â€” KHUĂ”N "HAI Báº¢NG SONG SONG" Cá»¦A #715 ÄĂƒ ÄÆ¯á»¢C Sá»¬A á» ÄĂ‚Y, VĂ€ CĂ’N NGUYĂN Báº¢N CÅ¨ Äá»‚ Äá»I CHIáº¾U**:
        //   `ProcessCarCreate` **khĂ´ng** dá»±ng báº£ng thá»© hai. NĂ³ ghi Main, láº¥y khoĂ¡, rá»“i **Äá»ŒC Láº I chĂ­nh dĂ²ng vá»«a ghi**
        //     `select t.* from Ser_Car t where t.CarId = @CarId` â†’ `dtDB_Ser_Car_Main`
        //   vĂ  dĂ¹ng **Ä‘Ăºng DataTable Ä‘Ă³** Ä‘á»ƒ `_dbWH.SaveData` vĂ  `_dbDealer.SaveData` â‡’ **khĂ´ng thá»ƒ lá»‡ch cá»™t**.
        //   đŸ”´ VĂ  ngay bĂªn dÆ°á»›i, **toĂ n bá»™ khá»‘i `dt_Car_WH` kiá»ƒu #715 váº«n náº±m Ä‘Ă³ nhÆ°ng ÄĂƒ Bá» COMMENT TRá»ŒN**
        //     (`//dt_Car_WH.Rows[0]["CreatedDate"] = strTDate;` â€¦ `//_dbWH.SaveData("Ser_Car", dt_Car_WH);`).
        //   â‡’ **Báº±ng chá»©ng trá»±c tiáº¿p**: khuĂ´n hai-báº£ng-song-song lĂ  **báº£n CÅ¨**, Ä‘Ă£ Ä‘Æ°á»£c thay báº±ng Ä‘á»c-láº¡i á»Ÿ `Ser_Car`
        //     **nhÆ°ng chÆ°a Ă¡p cho `Ser_Customer`** (#715). â‡’ NĂ¢ng káº¿t luáº­n #715 tá»« *"rá»§i ro cáº¥u trĂºc chÆ°a hiá»‡n thá»±c hoĂ¡"*
        //     lĂªn **"ná»£ ká»¹ thuáº­t Ä‘Ă£ cĂ³ sáºµn báº£n sá»­a á»Ÿ hĂ m anh em, chá»‰ chÆ°a Ă¡p"** â€” kiá»ƒm chá»©ng Ä‘Æ°á»£c, khĂ´ng pháº£i suy Ä‘oĂ¡n.
        // đŸ”´đŸ”´ **`@@Identity` â€” SITE THá»¨ BA** (#714 `Email_Config`, #715 `Ser_Customer`, Ä‘Ă¢y `Ser_Car`):
        //     `string strSqlGetCarID = @"select @@Identity CarID;";`
        //     `string strCarID = _dbMain.ExecQuery(strSqlGetCarID).Tables[0].**Rows[0]**[0].ToString();`
        //   â ï¸ **KHĂC hai site kia á»Ÿ má»™t Ä‘iá»ƒm quan trá»ng**: cĂ¢u nĂ y **khĂ´ng cĂ³ `where`** nĂªn **luĂ´n tráº£ Ä‘Ăºng má»™t dĂ²ng**
        //     â‡’ `Rows[0]` á»Ÿ Ä‘Ă¢y **an toĂ n**; chá»‰ **GIĂ TRá»** má»›i sai khi cĂ³ trigger. á» #714/#715 cĂ¢u cĂ³ `where` nĂªn
        //     giĂ¡ trá»‹ sai kĂ©o theo **0 dĂ²ng** rá»“i `Rows[0]` nĂ©m ngoáº¡i lá»‡. â‡’ CĂ¹ng má»™t lá»—i gá»‘c, **hai má»©c háº­u quáº£**.
        //   đŸ”´ NhÆ°ng háº­u quáº£ **giĂ¡ trá»‹ sai** á»Ÿ Ä‘Ă¢y váº«n náº·ng: `strCarID` Ä‘Æ°á»£c dĂ¹ng lĂ m khoĂ¡ Ä‘á»ƒ **Ä‘á»c láº¡i dĂ²ng vá»«a ghi**
        //     â‡’ trigger lĂ m lá»‡ch `@@Identity` â‡’ `dtDB_Ser_Car_Main` **rá»—ng** â‡’ `_dbWH.SaveData` ghi **0 dĂ²ng**, im láº·ng
        //     â‡’ xe **cĂ³ á»Ÿ Main, KHĂ”NG cĂ³ á»Ÿ WH/Dealer** â€” Ä‘Ăºng háº­u quáº£ Ä‘Ă£ mĂ´ táº£ á»Ÿ #715, chá»‰ khĂ¡c Ä‘Æ°á»ng tá»›i.
        // đŸ”´ **`IsActive` VIáº¾T HAI KIá»‚U TRONG HAI GUARD ANH EM**: `CheckExistPlateNo` dĂ¹ng chuá»—i **`"1"` gĂµ tháº³ng**,
        //   `CheckExistCarID` dĂ¹ng **háº±ng `TConst.Flag.Active`** (báº±ng Ä‘Ăºng `"1"`). Láº·p láº¡i quan sĂ¡t á»Ÿ #715.
        // đŸ”´ **CHá»NG TRĂ™NG BIá»‚N Sá» CHá»ˆ ĂP CHO XE CĂ’N HOáº T Äá»˜NG**: guard lá»c `IsActive="1"` â‡’ xe **Ä‘Ă£ vĂ´ hiá»‡u hoĂ¡** váº«n
        //   giá»¯ biá»ƒn sá»‘ nhÆ°ng **khĂ´ng cháº·n** táº¡o má»›i â‡’ báº£ng cĂ³ thá»ƒ chá»©a **hai xe cĂ¹ng biá»ƒn sá»‘** (má»™t active, má»™t khĂ´ng).
        //   CĂ³ thá»ƒ lĂ  chá»§ Ă½ (tĂ¡i sá»­ dá»¥ng biá»ƒn) â€” **khĂ´ng káº¿t luáº­n**, tráº£ cá».
        // âª **DÆ¯Æ NG TĂNH â€” cáº£ hai guard Äá»€U kiá»ƒm `Rows.Count`** rá»“i má»›i dĂ¹ng â‡’ khĂ´ng cĂ³ `Rows[0]` tráº§n nhÆ° #709/#711/#714.
        // Â§12 GAP Ä‘Ă£ vĂ¡: `ServiceCar` **thiáº¿u bá»‘n cá»™t nháº­t kĂ½** `CreatedDate`/`CreatedBy`/`LogLUDateTime`/`LogLUBy`
        //   â€” **Ä‘Ăºng bá»‘n cá»™t** vá»«a vĂ¡ cho `ServiceCustomer` á»Ÿ #715 â‡’ thiáº¿u sĂ³t **cĂ³ há»‡ thá»‘ng**, khĂ´ng pháº£i láº» táº».
        // Â§12 Ă¡nh xáº¡ tĂªn: nguá»“n `ModelID` â†’ Mini `ModelCode`; `TradeMarkCode` â†’ `TradeMark`; `IsActive` â†’ `FlagActive`.
        app.MapPost("/api/partner/cars", async (PartnerCarDto dto, AppDbContext db, ITenantContext t) =>
        {
            const string FlagActiveValue = "1";      // TConst.Flag.Active
            var dlr = (dto.DealerCode ?? "").Trim();
            var plate = (dto.PlateNo ?? "").Trim();

            // === CheckExistPlateNo â€” nĂ©m KHI TĂŒM THáº¤Y; tra theo Bá»˜ BA (PlateNo + DealerCode + IsActive) ===
            var dup = await db.ServiceCars.Where(x => x.OrgId == t.OrgId && x.PlateNo == plate
                    && x.DealerCode == dlr && x.FlagActive == FlagActiveValue)
                .OrderBy(x => x.Id).FirstOrDefaultAsync();      // nguá»“n `top 1 *` KHĂ”NG ORDER BY
            if (dup is not null)
                return Results.BadRequest(new { error = "ErrCarSv.Ser_PlateNo_Exist", plateNo = plate, dealerCode = dlr });
            // FrameNo lĂ  cá»™t báº¯t buá»™c: nguá»“n (ProcessCarCreate) gĂ¡n tháº³ng, DB tá»« chá»‘i â‡’ tráº£ lá»—i chung `Ser_Car_Create`.
            // TrÆ°á»›c Ä‘Ă¢y thiáº¿u FrameNo â‡’ crash 500 (NOT NULL ServiceCars.FrameNo).
            if (string.IsNullOrEmpty(dto.FrameNo))
                return Results.BadRequest(new { error = "ErrCarSv.Ser_Car_Create", message = "Thiáº¿u sá»‘ khung (FrameNo).", plateNo = plate, dealerCode = dlr });

            var stamp = DateTime.Now;
            string? OrNull(string? v) => string.IsNullOrEmpty(v) ? null : v;
            var row = new ServiceCar
            {
                OrgId = t.OrgId, DealerCode = dlr, PlateNo = plate, CusID = OrNull(dto.CusID),
                FrameNo = OrNull(dto.FrameNo), EngineNo = OrNull(dto.EngineNo), ColorCode = OrNull(dto.ColorCode),
                ModelCode = OrNull(dto.ModelID), TradeMark = OrNull(dto.TradeMarkCode),
                ProductYear = int.TryParse(dto.ProductYear, out var py) ? py : null,
                CurrentKm = decimal.TryParse(dto.CurrentKm, out var ckm) ? ckm : 0m,
                InsNo = OrNull(dto.InsNo), InsContractNo = OrNull(dto.InsContractNo),
                SalesCarID = OrNull(dto.SalesCarID), Note = OrNull(dto.Note),
                FlagActive = FlagActiveValue,
                CreatedDate = stamp, CreatedBy = dto.PartnerUserCode,
                LogLUDateTime = stamp, LogLUBy = dto.PartnerUserCode,
            };
            // Ba cot ngay nay Mini luu dang CHUOI (dung nhu nguon) â€” giu nguyen van, khong ep kieu.
            row.DateBuyCar = string.IsNullOrEmpty(dto.DateBuyCar) ? null : dto.DateBuyCar;
            row.InsStartDate = string.IsNullOrEmpty(dto.InsStartDate) ? null : dto.InsStartDate;
            row.InsFinishedDate = string.IsNullOrEmpty(dto.InsFinishedDate) ? null : dto.InsFinishedDate;
            if (!string.IsNullOrWhiteSpace(dto.WarrantyRegistrationDate) && DateTime.TryParse(dto.WarrantyRegistrationDate, out var wrd)) row.WarrantyRegistrationDate = wrd;
            db.ServiceCars.Add(row);
            await db.SaveChangesAsync();
            if (string.IsNullOrWhiteSpace(row.CarID)) { row.CarID = row.Id.ToString(); await db.SaveChangesAsync(); }

            return Results.Ok(new
            {
                row.Id, row.CarID, row.PlateNo, row.DealerCode, row.FlagActive, row.CreatedDate,
                // ===== #716 =====
                twoOppositeGuardsWithMismatchedScope = "#404 â€” HAI GUARD DOI CUC, VA PHAM VI LECH NHAU: Create -> CheckExistPlateNo (BizCarSv.Customer.cs:185) nem KHI TIM THAY (Rows.Count > 0 -> Ser_PlateNo_Exist), tra theo BO BA PlateNo + DealerCode + IsActive=1; Update -> CheckExistCarID (BizCarSv.Car.cs:52) nem KHI KHONG TIM THAY (Rows.Count == 0 -> Ser_CarID_NotFound), tra theo BO DOI CarID + IsActive, KHONG CO DealerCode => DAI LY A SUA DUOC XE CUA DAI LY B neu biet CarID: khi tao thi pham vi dai ly duoc kiem, khi sua thi KHONG. Cung dang thao-tac-xuyen-dai-ly cua #711, nhung day CHINH LUAT #404 LOI RA â€” doc rieng tung ham thi ca hai deu co guard",
                parallelTableFormWasFixedHereButNotInCustomer = "DUONG TINH LON â€” KHUON HAI BANG SONG SONG CUA #715 DA DUOC SUA O DAY, VA CON NGUYEN BAN CU DE DOI CHIEU: ProcessCarCreate KHONG dung bang thu hai. No ghi Main, lay khoa, roi DOC LAI chinh dong vua ghi (select t.* from Ser_Car t where t.CarId = @CarId -> dtDB_Ser_Car_Main) va dung DUNG DataTable do de _dbWH.SaveData va _dbDealer.SaveData => KHONG THE LECH COT. Va ngay ben duoi, TOAN BO khoi dt_Car_WH kieu #715 van nam do nhung DA BI COMMENT TRON => BANG CHUNG TRUC TIEP: khuon hai-bang-song-song la BAN CU, da duoc thay bang doc-lai o Ser_Car NHUNG CHUA AP CHO Ser_Customer (#715). Nang ket luan #715 tu rui-ro-cau-truc-chua-hien-thuc-hoa len NO KY THUAT DA CO SAN BAN SUA O HAM ANH EM, CHI CHUA AP",
                atAtIdentityThirdSiteButDifferentSeverity = "@@Identity â€” SITE THU BA (#714 Email_Config, #715 Ser_Customer, day Ser_Car): select @@Identity CarID; roi .Tables[0].Rows[0][0].ToString(). KHAC hai site kia o mot diem quan trong: cau nay KHONG CO where nen LUON tra dung mot dong => Rows[0] o day AN TOAN; chi GIA TRI moi sai khi co trigger. O #714/#715 cau co where nen gia tri sai keo theo 0 DONG roi Rows[0] nem ngoai le => cung mot loi goc, HAI MUC HAU QUA. Nhung hau qua gia-tri-sai o day van nang: strCarID duoc dung lam khoa de DOC LAI dong vua ghi => trigger lam lech @@Identity => dtDB_Ser_Car_Main RONG => _dbWH.SaveData ghi 0 dong, im lang => xe CO o Main, KHONG co o WH/Dealer",
                isActiveWrittenTwoWaysInSiblingGuards = "IsActive VIET HAI KIEU TRONG HAI GUARD ANH EM: CheckExistPlateNo dung chuoi 1 GO THANG, CheckExistCarID dung HANG TConst.Flag.Active (bang dung 1). Lap lai quan sat o #715",
                duplicatePlateGuardOnlyCoversActiveCars = "CHONG TRUNG BIEN SO CHI AP CHO XE CON HOAT DONG: guard loc IsActive=1 => xe DA VO HIEU HOA van giu bien so nhung KHONG CHAN tao moi => bang co the chua HAI XE CUNG BIEN SO (mot active, mot khong). Co the la chu y (tai su dung bien) â€” KHONG KET LUAN, tra co",
                positiveBothGuardsCheckRowsCount = "DUONG TINH: ca hai guard DEU kiem Rows.Count roi moi dung => khong co Rows[0] tran nhu #709/#711/#714",
                gapSameFourAuditColumns = "Â§12 GAP da va: ServiceCar THIEU BON COT NHAT KY CreatedDate/CreatedBy/LogLUDateTime/LogLUBy â€” DUNG BON COT vua va cho ServiceCustomer o #715 => thieu sot CO HE THONG, khong phai le te",
                columnNameMapping = "Â§12 anh xa ten: nguon ModelID -> Mini ModelCode; TradeMarkCode -> TradeMark; IsActive -> FlagActive",
            });
        }).RequireAuthorization();


        // #716 `ProcessCarUpdate` (:1977). Guard `CheckExistCarID` KHĂ”NG cĂ³ `DealerCode` â‡’ sá»­a Ä‘Æ°á»£c xe Ä‘áº¡i lĂ½ khĂ¡c.
        app.MapPut("/api/partner/cars/{carID}", async (string carID, PartnerCarDto dto, AppDbContext db, ITenantContext t) =>
        {
            var key = (carID ?? "").Trim();
            // 1:1 vá»›i nguá»“n: KHĂ”NG lá»c theo DealerCode (Ä‘Ă³ chĂ­nh lĂ  lá»— há»•ng pháº¡m vi á»Ÿ trĂªn).
            var row = await db.ServiceCars.Where(x => x.OrgId == t.OrgId && x.CarID == key && x.FlagActive == "1")
                .OrderBy(x => x.Id).FirstOrDefaultAsync();
            if (row is null) return Results.BadRequest(new { error = "ErrCarSv.Ser_CarID_NotFound", carID = key });

            var callerDealer = (dto.DealerCode ?? "").Trim();
            var crossDealerEdit = !string.IsNullOrEmpty(callerDealer) && row.DealerCode != callerDealer;

            string? OrNull(string? v) => string.IsNullOrEmpty(v) ? null : v;
            var stamp = DateTime.Now;
            if (!string.IsNullOrEmpty(callerDealer)) row.DealerCode = callerDealer;
            row.PlateNo = (dto.PlateNo ?? row.PlateNo)?.Trim();
            // Nguá»“n `ProcessCarUpdate` (BizCarSv.Car.cs) gĂ¡n `FrameNo = strFrameNo` VĂ” ÄIá»€U KIá»†N (rá»—ng váº«n ghi ""). Cá»™t FrameNo cá»§a Mini lĂ  NOT NULL
            // nĂªn dĂ¹ng "" thay vĂ¬ null (trÆ°á»›c Ä‘Ă¢y OrNull â‡’ NULL â‡’ crash 500 khi client khĂ´ng gá»­i FrameNo).
            row.CusID = OrNull(dto.CusID); row.FrameNo = dto.FrameNo ?? ""; row.EngineNo = OrNull(dto.EngineNo);
            row.ColorCode = OrNull(dto.ColorCode); row.ModelCode = OrNull(dto.ModelID);
            row.TradeMark = OrNull(dto.TradeMarkCode); row.ProductYear = int.TryParse(dto.ProductYear, out var py2) ? py2 : row.ProductYear;
            row.CurrentKm = decimal.TryParse(dto.CurrentKm, out var ckm2) ? ckm2 : row.CurrentKm; row.InsNo = OrNull(dto.InsNo);
            row.InsContractNo = OrNull(dto.InsContractNo); row.Note = OrNull(dto.Note);
            row.LogLUDateTime = stamp; row.LogLUBy = dto.PartnerUserCode;
            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                row.Id, row.CarID, row.PlateNo, row.DealerCode, row.LogLUDateTime, updated = true,
                crossDealerEdit,
                crossDealerEditIsPossibleBecauseGuardLacksDealerScope = "CheckExistCarID tra theo CarID + IsActive, KHONG co DealerCode => loi goi tu dai ly khac VAN SUA DUOC. Da do bang co crossDealerEdit",
                sourceHasNoOrderBy = true,
            });
        }).RequireAuthorization();


        // ===== đŸ”´đŸ”´đŸ”´ #715 Cá»”NG Äá»I TĂC GHI KHĂCH HĂ€NG `ProcessCustomerCreate` + `ProcessCustomerUpdate` =====
        // `BizCarSv.Customer.cs` â€” `Create` :9058-9537 md5 `b5f823df` Â· `Update` :9539-9849 md5 `44dbe354`
        // (**cáº£ hai KHá»P mĂ¡y 150, cĂ¹ng offset**). â†’ `POST /api/partner/customers`, `PUT /api/partner/customers/{cusID}`.
        // Äá»‘i chiáº¿u cáº·p create/update theo luáº­t #404.
        //
        // đŸ”´đŸ”´đŸ”´ **`@@Identity` â€” SITE THá»¨ HAI, VĂ€ Háº¬U QUáº¢ Náº¶NG HÆ N #714**:
        //     `declare @ID int  select @ID = **@@Identity**  select cus.* from Ser_Customer cus where cus.CusID = @ID`
        //   á» #714 giĂ¡ trá»‹ Ä‘Ă³ chá»‰ dĂ¹ng Ä‘á»ƒ **tráº£ vá»**; á»Ÿ Ä‘Ă¢y nĂ³ lĂ  **khoĂ¡ Ä‘á»ƒ ghi tiáº¿p sang hai CSDL khĂ¡c**:
        //     `dt_Ser_Customer_WH.Rows[0]["CusID"] = dsGetData.Tables[0].**Rows[0]**["CusID"];`
        //   â‡’ `@@IDENTITY` sai (identity sinh trong **trigger** trĂªn báº£ng khĂ¡c) â‡’ `select` **0 dĂ²ng** â‡’ **IndexOutOfRange**
        //     **sau khi `_dbMain.SaveData` Ä‘Ă£ ghi** â‡’ khĂ¡ch hĂ ng **cĂ³ á»Ÿ Main, KHĂ”NG cĂ³ á»Ÿ WH vĂ  Dealer**, im láº·ng vá» sau.
        //   đŸ“Œ Pháº£i lĂ  `SCOPE_IDENTITY()`. Hai site Ä‘á»™c láº­p cĂ¹ng khuĂ´n (#714 `Email_Config`, Ä‘Ă¢y `Ser_Customer`)
        //     â‡’ **thĂ³i quen cá»§a cáº£ táº§ng biz**, khĂ´ng pháº£i sÆ¡ suáº¥t láº».
        // đŸ”´đŸ”´đŸ”´ **HAI Báº¢NG Dá»® LIá»†U SONG SONG, GĂN Tá»ªNG Cá»˜T HAI Láº¦N Báº°NG TAY**: `dt_Ser_Customer` (cho `_dbMain`) vĂ 
        //   `dt_Ser_Customer_WH` (cho `_dbWH` **vĂ ** `_dbDealer`) Ä‘Æ°á»£c dá»±ng **riĂªng biá»‡t**, má»—i cá»™t viáº¿t láº¡i má»™t láº§n ná»¯a.
        //   â‡’ ThĂªm/sá»­a má»™t cá»™t mĂ  quĂªn má»™t bĂªn â‡’ **lá»‡ch dá»¯ liá»‡u giá»¯a ba CSDL, im láº·ng**.
        //   âª **ÄĂƒ Äáº¾M Äá»‚ KIá»‚M CHá»¨NG, KHĂ”NG SUY ÄOĂN**: `dt_Ser_Customer` gĂ¡n **29** cá»™t, `dt_Ser_Customer_WH` gĂ¡n **30**,
        //     chĂªnh **Ä‘Ăºng má»™t** cá»™t `CusID` (báº£n Main Ä‘á»ƒ identity tá»± sinh). **Hiá»‡n KHĂ”NG lá»‡ch** â‡’ rá»§i ro **cáº¥u trĂºc**
        //     lĂ  tháº­t nhÆ°ng **chÆ°a hiá»‡n thá»±c hoĂ¡**. Ghi Ä‘Ăºng má»©c Ä‘Ă³, khĂ´ng hÆ¡n.
        //   âª `IsActive` Ä‘Æ°á»£c gĂ¡n **`true` (bool)** á»Ÿ **cáº£ hai** báº£ng â‡’ nháº¥t quĂ¡n, khĂ´ng pháº£i chá»— lá»‡ch kiá»ƒu.
        // đŸ”´đŸ”´ **`_Update` Äá»ŒC `_dbDealer` NHÆ¯NG GHI Cáº¢ BA CSDL** (dáº¡ng **guard-DB â‰  write-DB** cá»§a #704):
        //     `GetTableContents(**_dbDealer**, "Ser_Customer", **"top 1 *"**, "", "CusID", "=", strCusID)`
        //   rá»“i `_dbMain.SaveData` Â· `_dbWH.SaveData` Â· `if (!bIsWSMain) _dbDealer.SaveData`.
        //   â‡’ KhĂ¡ch chá»‰ cĂ³ á»Ÿ Main mĂ  khĂ´ng cĂ³ á»Ÿ DB Ä‘áº¡i lĂ½ â‡’ **`Rows[0]` nĂ©m IndexOutOfRange** (khĂ´ng kiá»ƒm `Rows.Count`).
        //   đŸ”´ VĂ  `"top 1 *"` **khĂ´ng `ORDER BY`** â€” khuĂ´n y há»‡t #711/#714.
        // âª **DÆ¯Æ NG TĂNH â€” #404: `#region // Check` Cá»¦A HAI HĂ€M GIá»NG Há»†T NHAU**, Ä‘Ă£ diff trá»n: chá»‰ khĂ¡c **dáº¥u hai cháº¥m**
        //   trong tĂªn region (`// Check:` vs `// Check`). KhĂ´ng cĂ³ lá»‡ch guard. **Äá»‘i láº­p vá»›i #712** nÆ¡i hai guard khĂ¡c
        //   nhau **Ä‘Ăºng chá»— Ä‘Ă¡ng khĂ¡c**.
        // âª **DÆ¯Æ NG TĂNH â€” `Rows[0]` SAU `CheckExistCusType` LĂ€ AN TOĂ€N**: má»Ÿ hĂ m phá»¥ (`BizCarSv.Customer.cs:331`) thĂ¬
        //   nĂ³ **CĂ“** kiá»ƒm `if (dtCustomerType == null || dtCustomerType.Rows.Count == 0) throw`
        //   `Ser_MST_CustomerType_NotFound`. â‡’ KhĂ¡c háº³n #701, nÆ¡i cĂ¹ng má»™t phĂ©p tra danh má»¥c loáº¡i khĂ¡ch **khĂ´ng** cĂ³
        //   guard. **Hai Ä‘Æ°á»ng tá»›i cĂ¹ng má»™t danh má»¥c, má»™t cĂ³ lÆ°á»›i an toĂ n, má»™t khĂ´ng.**
        // đŸ”´ **Háº°NG â‰  GIĂ TRá» (Ä‘Ă£ má»Ÿ Ä‘á»‹nh nghÄ©a)**: `Constants.Ser_CusPersonType.CusTypeNormal` = **`"KHACHLE"`**
        //   (`TERP.Constants/Const.Main.cs:335`); `TConst.Flag.Active` = **`"1"`** (`:28`).
        //   đŸ“Œ **Ná»I THáº²NG Vá»I #701/#708**: `"KHACHLE"` chĂ­nh lĂ  **giĂ¡ trá»‹ ná»™i bá»™ chuáº©n** cá»§a loáº¡i khĂ¡ch â€” nĂ³ lĂ  háº±ng cĂ³
        //     tĂªn trong `TERP.Constants`, cĂ²n `'CANHAN'`/`'TOCHUC'` mĂ  #708 phĂ¡t ra Veloca **khĂ´ng** pháº£i háº±ng nĂ o cáº£,
        //     chá»‰ lĂ  chuá»—i gĂµ tháº³ng trong SQL. â‡’ Káº¿t luáº­n vĂ²ng Ä‘á»i rĂµ hÆ¡n: `KHACHLE` = **mĂ£ há»‡ CarSv**, `CANHAN`/`TOCHUC`
        //     = **tá»« vá»±ng phĂ­a Veloca**; #701 comment máº¥t hai nhĂ¡nh dá»‹ch nĂªn chiá»u VĂ€O khĂ´ng quy Ä‘á»•i ngÆ°á»£c Ä‘Æ°á»£c.
        // đŸ”´ **`IsActive` TRA Báº°NG CHUá»–I `"1"` GĂ• THáº²NG** trong `CheckExistCusType`, dĂ¹ háº±ng `TConst.Flag.Active` **cĂ³
        //   sáºµn** vĂ  báº±ng Ä‘Ăºng `"1"` â‡’ khĂ´ng nháº¥t quĂ¡n trong chĂ­nh hĂ m dĂ¹ng háº±ng á»Ÿ chá»— khĂ¡c.
        // đŸ”´ **`CheckExistCusType` TRA DANH Má»¤C Báº°NG `CusTypeName`, KHĂ”NG Báº°NG MĂƒ** (cĂ¹ng bá»‡nh #701/#686), vĂ  cÅ©ng dĂ¹ng
        //   `"top 1 *"` **khĂ´ng `ORDER BY`** â€” ba Ä‘iá»u kiá»‡n báº±ng (`CusTypeName`+`DealerCode`+`IsActive`) váº«n **khĂ´ng báº£o
        //   Ä‘áº£m duy nháº¥t**.
        // đŸ”´ **NHĂNH `if` Rá»–NG**: `if (!strIsNormal.Equals(TConst.Flag.Active)) { }` â€” thĂ¢n trá»‘ng, má»i viá»‡c á»Ÿ `else`.
        //   VĂ´ háº¡i vá» hĂ nh vi, nhÆ°ng che máº¥t Ă½ Ä‘á»‹nh (Ä‘Ă¡ng láº½ viáº¿t guard thuáº­n).
        // Â§12 GAP Ä‘Ă£ vĂ¡: `ServiceCustomer` **thiáº¿u bá»‘n cá»™t nháº­t kĂ½** mĂ  nguá»“n ghi á»Ÿ **cáº£ hai** báº£ng song song â€”
        //   `CreatedDate` Â· `CreatedBy` Â· `LogLUDateTime` Â· `LogLUBy` â‡’ thĂªm Ä‘á»§ bá»‘n chá»—.
        app.MapPost("/api/partner/customers", async (PartnerCustomerDto dto, AppDbContext db, ITenantContext t) =>
        {
            const string CusTypeNormal = "KHACHLE";      // Constants.Ser_CusPersonType.CusTypeNormal
            const string FlagActive = "1";               // TConst.Flag.Active
            var dlr = (dto.DealerCode ?? "").Trim();

            // === #region // Check: â€” CheckExistCusType, cĂ³ guard Rows.Count == 0 (khĂ¡c #701) ===
            string? cusTypeId = dto.CusTypeID;
            if (string.Equals(dto.IsNormal, FlagActive))
            {
                var ct = await db.CustomerTypes
                    .Where(x => x.OrgId == t.OrgId && x.CusTypeName == CusTypeNormal
                             && x.DealerCode == dlr && x.FlagActive == "1")
                    .OrderBy(x => x.Id).FirstOrDefaultAsync();      // nguá»“n `top 1 *` KHĂ”NG ORDER BY
                if (ct is null)
                    return Results.BadRequest(new { error = "ErrCarSv.Ser_MST_CustomerType_NotFound",
                        cusTypeName = CusTypeNormal, dealerCode = dlr });
                cusTypeId = ct.CusTypeCode;
            }

            var stamp = DateTime.Now;      // nguá»“n: strTDate = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss")
            string? OrNull(string? v) => string.IsNullOrEmpty(v) ? null : v;
            var row = new ServiceCustomer
            {
                OrgId = t.OrgId, DealerCode = dlr, CusName = dto.CusName ?? "", CusTypeID = cusTypeId,
                Sex = OrNull(dto.Sex), Address = OrNull(dto.Address), Tel = OrNull(dto.Tel),
                Mobile = OrNull(dto.Mobile), Fax = OrNull(dto.Fax), Email = OrNull(dto.Email),
                TaxCode = OrNull(dto.TaxCode), Bank = OrNull(dto.Bank), BankAccountNo = OrNull(dto.BankAccountNo),
                Website = OrNull(dto.Website), Note = OrNull(dto.Note), OrgTypeID = OrNull(dto.OrgTypeID),
                ContName = OrNull(dto.ContName), ContSex = OrNull(dto.ContSex), ContTel = OrNull(dto.ContTel),
                ContMobile = OrNull(dto.ContMobile), ContFax = OrNull(dto.ContFax), ContEmail = OrNull(dto.ContEmail),
                ContAddress = OrNull(dto.ContAddress), IsContact = OrNull(dto.IsContact),
                FlagActive = "1",                         // nguá»“n gĂ¡n IsActive = true á»Ÿ Cáº¢ HAI báº£ng song song
                CreatedDate = stamp, CreatedBy = dto.PartnerUserCode,
                LogLUDateTime = stamp, LogLUBy = dto.PartnerUserCode,
            };
            if (!string.IsNullOrWhiteSpace(dto.DOB) && DateTime.TryParse(dto.DOB, out var dob)) row.DOB = dob;
            db.ServiceCustomers.Add(row);
            await db.SaveChangesAsync();
            if (string.IsNullOrWhiteSpace(row.CusCode)) { row.CusCode = row.Id.ToString(); await db.SaveChangesAsync(); }

            return Results.Ok(new
            {
                row.Id, row.CusCode, row.CusName, row.DealerCode, row.CusTypeID, row.FlagActive,
                row.CreatedDate, row.CreatedBy,
                // ===== #715 =====
                atAtIdentitySecondSiteWorseConsequence = "@@Identity â€” SITE THU HAI, VA HAU QUA NANG HON #714: declare @ID int; select @ID = @@Identity; select cus.* from Ser_Customer cus where cus.CusID = @ID. O #714 gia tri do chi dung de TRA VE; o day no la KHOA DE GHI TIEP sang hai CSDL khac: dt_Ser_Customer_WH.Rows[0][CusID] = dsGetData.Tables[0].Rows[0][CusID]. => @@IDENTITY sai (identity sinh trong TRIGGER tren bang khac) => select 0 DONG => IndexOutOfRange SAU KHI _dbMain.SaveData DA GHI => khach hang CO o Main, KHONG co o WH va Dealer, im lang ve sau. Phai la SCOPE_IDENTITY(). Hai site doc lap cung khuon (#714 Email_Config, day Ser_Customer) => THOI QUEN CUA CA TANG BIZ, khong phai so suat le",
                twoParallelTablesEachColumnAssignedTwice = "HAI BANG DU LIEU SONG SONG, GAN TUNG COT HAI LAN BANG TAY: dt_Ser_Customer (cho _dbMain) va dt_Ser_Customer_WH (cho _dbWH VA _dbDealer) duoc dung RIENG BIET, moi cot viet lai mot lan nua => them/sua mot cot ma quen mot ben => LECH DU LIEU GIUA BA CSDL, IM LANG",
                countedColumnsNoDivergenceYet = "DA DEM DE KIEM CHUNG, KHONG SUY DOAN: dt_Ser_Customer gan 29 cot, dt_Ser_Customer_WH gan 30, chenh DUNG MOT cot CusID (ban Main de identity tu sinh). HIEN KHONG LECH => rui ro CAU TRUC la that nhung CHUA HIEN THUC HOA. Ghi dung muc do, khong hon. IsActive duoc gan true (bool) o CA HAI bang => nhat quan",
                constantsOpenedAndValuesRecorded = "HANG KHAC GIA TRI (da mo dinh nghia): Constants.Ser_CusPersonType.CusTypeNormal = KHACHLE (TERP.Constants/Const.Main.cs:335); TConst.Flag.Active = 1 (:28). NOI THANG VOI #701/#708: KHACHLE chinh la GIA TRI NOI BO CHUAN cua loai khach â€” no la HANG CO TEN trong TERP.Constants, con CANHAN/TOCHUC ma #708 phat ra Veloca KHONG phai hang nao ca, chi la chuoi go thang trong SQL => vong doi ro hon: KHACHLE = MA HE CarSv, CANHAN/TOCHUC = TU VUNG PHIA VELOCA; #701 comment mat hai nhanh dich nen chieu VAO khong quy doi nguoc duoc",
                positiveCheckRegionsAreIdentical = "DUONG TINH #404: #region // Check CUA HAI HAM GIONG HET NHAU, da diff tron: chi khac DAU HAI CHAM trong ten region (// Check: vs // Check). Khong co lech guard. DOI LAP voi #712 noi hai guard khac nhau DUNG CHO DANG KHAC",
                positiveCheckExistCusTypeDoesGuard = "DUONG TINH: Rows[0] SAU CheckExistCusType LA AN TOAN â€” mo ham phu (BizCarSv.Customer.cs:331) thi no CO kiem if (dtCustomerType == null || dtCustomerType.Rows.Count == 0) throw Ser_MST_CustomerType_NotFound. Khac han #701, noi cung mot phep tra danh muc loai khach KHONG co guard. HAI DUONG TOI CUNG MOT DANH MUC, MOT CO LUOI AN TOAN, MOT KHONG",
                isActiveComparedWithBareStringNotConstant = "IsActive TRA BANG CHUOI 1 GO THANG trong CheckExistCusType, du hang TConst.Flag.Active CO SAN va bang dung 1 => khong nhat quan trong chinh ham dung hang o cho khac",
                catalogueLookedUpByNameNotCode = "CheckExistCusType TRA DANH MUC BANG CusTypeName, KHONG BANG MA (cung benh #701/#686), va cung dung top 1 * KHONG ORDER BY â€” ba dieu kien bang (CusTypeName + DealerCode + IsActive) van KHONG BAO DAM DUY NHAT",
                emptyIfBranch = "NHANH if RONG: if (!strIsNormal.Equals(TConst.Flag.Active)) { } â€” than trong, moi viec o else. Vo hai ve hanh vi, nhung che mat y dinh",
                gapFourAuditColumnsWereMissing = "Â§12 GAP da va: ServiceCustomer THIEU BON COT NHAT KY ma nguon ghi o CA HAI bang song song â€” CreatedDate, CreatedBy, LogLUDateTime, LogLUBy => them du bon cho",
            });
        }).RequireAuthorization();


        // #715 `ProcessCustomerUpdate` (:9539). Äá»c `_dbDealer` (`top 1 *`, khĂ´ng `ORDER BY`) nhÆ°ng ghi Cáº¢ BA CSDL.
        app.MapPut("/api/partner/customers/{cusID}", async (string cusID, PartnerCustomerDto dto,
            AppDbContext db, ITenantContext t) =>
        {
            var key = (cusID ?? "").Trim();
            var row = await db.ServiceCustomers.Where(x => x.OrgId == t.OrgId && x.CusCode == key)
                .OrderBy(x => x.Id).FirstOrDefaultAsync();
            if (row is null)
                return Results.BadRequest(new
                {
                    error = "CUSID_NOT_FOUND", cusID = key,
                    sourceReadsDealerDbButWritesAllThree = "_Update DOC _dbDealer NHUNG GHI CA BA CSDL (dang guard-DB KHAC write-DB cua #704): GetTableContents(_dbDealer, Ser_Customer, top 1 *, '', CusID, =, strCusID) roi _dbMain.SaveData, _dbWH.SaveData, if (!bIsWSMain) _dbDealer.SaveData => khach chi co o Main ma khong co o DB dai ly => Rows[0] nem IndexOutOfRange (khong kiem Rows.Count). Va top 1 * KHONG ORDER BY â€” khuon y het #711/#714",
                });

            string? OrNull(string? v) => string.IsNullOrEmpty(v) ? null : v;
            var stamp = DateTime.Now;
            row.DealerCode = (dto.DealerCode ?? "").Trim(); row.CusName = dto.CusName ?? "";
            row.Sex = OrNull(dto.Sex); row.Address = OrNull(dto.Address); row.Tel = OrNull(dto.Tel);
            row.Mobile = OrNull(dto.Mobile); row.Fax = OrNull(dto.Fax); row.Email = OrNull(dto.Email);
            row.TaxCode = OrNull(dto.TaxCode); row.Bank = OrNull(dto.Bank); row.BankAccountNo = OrNull(dto.BankAccountNo);
            row.Website = OrNull(dto.Website); row.Note = OrNull(dto.Note); row.OrgTypeID = OrNull(dto.OrgTypeID);
            row.ContName = OrNull(dto.ContName); row.ContSex = OrNull(dto.ContSex); row.ContTel = OrNull(dto.ContTel);
            row.ContMobile = OrNull(dto.ContMobile); row.ContFax = OrNull(dto.ContFax);
            row.ContEmail = OrNull(dto.ContEmail); row.ContAddress = OrNull(dto.ContAddress);
            row.IsContact = OrNull(dto.IsContact);
            // đŸ”´ `_Update` NHáº¬N THĂM tham sá»‘ `strIsActive` mĂ  `_Create` KHĂ”NG cĂ³ (#404).
            if (!string.IsNullOrWhiteSpace(dto.IsActive)) row.FlagActive = dto.IsActive!.Trim();
            row.LogLUDateTime = stamp; row.LogLUBy = dto.PartnerUserCode;
            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                row.Id, row.CusCode, row.CusName, row.DealerCode, row.FlagActive, row.LogLUDateTime, updated = true,
                sourceHasNoOrderBy = true,
                updateTakesIsActiveCreateDoesNot = "#404: _Update nhan THEM tham so strIsActive ma _Create KHONG co => tao thi luon IsActive = true (go cung), chi sua moi doi duoc trang thai hoat dong",
            });
        }).RequireAuthorization();
    }
}

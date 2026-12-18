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
    internal static void MapLegacyPart02(this WebApplication app)
    {

        app.MapGet("/api/vouchers", async (AppDbContext db, ITenantContext t, string? memberNo) =>
        {
            if (string.IsNullOrWhiteSpace(memberNo)) return Results.BadRequest(new { error = "Cáº§n sá»‘ há»™i viĂªn (memberNo)." });
            var mem = memberNo.Trim().ToUpperInvariant();
            var items = await db.MemberVouchers.Where(v => v.OrgId == t.OrgId && v.MemberNo == mem)
                .OrderBy(v => v.PointExpireDate)
                .Select(v => new { v.VoucherNo, v.PointVCTotal, v.PointVCRemain, v.PointVCLimit, v.PointExpireDate, v.CreatedAt })   // #1303 Â§12
                .ToListAsync();
            return Results.Ok(new { memberNo = mem, count = items.Count, items });
        }).RequireAuthorization();


        app.MapPost("/api/vouchers", async (MemberVoucherDto dto, AppDbContext db, ITenantContext t) =>
        {
            if (string.IsNullOrWhiteSpace(dto.MemberNo) || string.IsNullOrWhiteSpace(dto.VoucherNo))
                return Results.BadRequest(new { error = "Cáº§n MemberNo vĂ  VoucherNo." });
            var mem = dto.MemberNo.Trim().ToUpperInvariant();
            var no = dto.VoucherNo.Trim().ToUpperInvariant();
            var v = await db.MemberVouchers.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.MemberNo == mem && x.VoucherNo == no);
            if (v is null) { v = new MemberVoucher { OrgId = t.OrgId, MemberNo = mem, VoucherNo = no }; db.MemberVouchers.Add(v); }
            v.PointVCTotal = dto.PointVCTotal; v.PointVCRemain = dto.PointVCRemain;
            v.PointVCLimit = dto.PointVCLimit; v.PointExpireDate = dto.PointExpireDate;
            await db.SaveChangesAsync();
            return Results.Ok(new { v.VoucherNo, v.MemberNo, v.PointVCTotal, v.PointVCRemain, v.PointVCLimit, v.PointExpireDate });
        }).RequireAuthorization();


        // Ăp voucher vĂ o lá»‡nh sá»­a chá»¯a â€” port NGUYĂN 6 luáº­t cá»§a btnApply_Click.
        // Giá»¯ Ä‘Ăºng cĂ¢u thĂ´ng bĂ¡o gá»‘c, Ká»‚ Cáº¢ lá»—i chĂ­nh táº£ "Vourcher" trong source â€” khĂ´ng tá»± sá»­a cho Ä‘áº¹p,
        // Ä‘á»ƒ sau nĂ y cĂ²n Ä‘á»‘i chiáº¿u 1:1 vá»›i mĂ n WinForm.
        app.MapPost("/api/ros/{roNo}/vouchers", async (
            string roNo,
            ApplyVoucherDto request,
            AppDbContext database,
            ITenantContext tenant) =>
        {
            var repairOrderNo = roNo.Trim().ToUpperInvariant();
            var repairOrder = await database.RepairOrders
                .FirstOrDefaultAsync(order => order.OrgId == tenant.OrgId && order.RONo == repairOrderNo);
            if (repairOrder is null)
                return Results.NotFound(new { error = $"KhĂ´ng tĂ¬m tháº¥y RO {repairOrderNo}." });

            if (string.IsNullOrWhiteSpace(request.MemberNo))
                return Results.BadRequest(new { error = "Cáº§n sá»‘ há»™i viĂªn (memberNo)." });
            var memberNo = request.MemberNo.Trim().ToUpperInvariant();

            var requestedLines = request.Lines ?? new List<ApplyVoucherLineDto>();
            // LUáº¬T 6 (gá»‘c): lÆ°á»›i trá»‘ng â†’ "LÆ°á»›i dá»¯ liá»‡u trá»‘ng!"
            if (requestedLines.Count == 0)
                return Results.BadRequest(new { error = "LÆ°á»›i dá»¯ liá»‡u trá»‘ng!" });

            // Nguá»“n dĂ¹ng GetDateTimeServer() â€” má»‘c so háº¡n lĂ  NGĂ€Y SERVER, khĂ´ng pháº£i ngĂ y mĂ¡y client.
            var serverDate = DateTime.Now.Date;

            // Náº¡p sáºµn voucher cá»§a há»™i viĂªn (1 query thay vĂ¬ query trong vĂ²ng láº·p â€” trĂ¡nh N+1).
            var requestedVoucherNos = requestedLines
                .Where(line => line.PointVCUse > 0)
                .Select(line => (line.VoucherNo ?? "").Trim().ToUpperInvariant())
                .ToHashSet();
            var memberVouchers = await database.MemberVouchers
                .Where(voucher => voucher.OrgId == tenant.OrgId
                               && voucher.MemberNo == memberNo
                               && requestedVoucherNos.Contains(voucher.VoucherNo))
                .ToDictionaryAsync(voucher => voucher.VoucherNo);

            var acceptedUsages = new List<VoucherUsage>();
            decimal totalPointUsed = 0;

            foreach (var line in requestedLines)
            {
                // LUáº¬T 1: Ä‘iá»ƒm sá»­ dá»¥ng pháº£i lĂ  sá»‘ NGUYĂN vĂ  >= 0.
                if (line.PointVCUse < 0 || line.PointVCUse != Math.Floor(line.PointVCUse))
                    return Results.BadRequest(new { error = "Äiá»ƒm sá»­ dá»¥ng pháº£i lĂ  sá»‘ nguyĂªn dÆ°Æ¡ng(>=0)!" });

                // Nguá»“n chá»‰ kiá»ƒm/Ă¡p cĂ¡c dĂ²ng thá»±c sá»± dĂ¹ng Ä‘iá»ƒm (PointVCUse > 0); dĂ²ng 0 Ä‘iá»ƒm bá» qua.
                if (line.PointVCUse == 0) continue;

                var voucherNo = (line.VoucherNo ?? "").Trim().ToUpperInvariant();
                if (!memberVouchers.TryGetValue(voucherNo, out var voucher))
                    return Results.BadRequest(new { error = $"KhĂ´ng tĂ¬m tháº¥y voucher '{voucherNo}' cá»§a há»™i viĂªn {memberNo}." });

                var validationError = ValidateVoucherLine(voucher, line.PointVCUse, serverDate);
                if (validationError is not null) return Results.BadRequest(new { error = validationError });

                totalPointUsed += line.PointVCUse;
                acceptedUsages.Add(new VoucherUsage(voucher, line.PointVCUse));
            }

            // LUáº¬T 5: tá»•ng Ä‘iá»ƒm voucher khĂ´ng Ä‘Æ°á»£c vÆ°á»£t sá»‘ tiá»n khĂ¡ch pháº£i thanh toĂ¡n.
            if (totalPointUsed > request.AmountFinal)
                return Results.BadRequest(new
                {
                    error = $"Tá»•ng Ä‘iá»ƒm Voucher({totalPointUsed:N0}) vÆ°á»£t quĂ¡ sá»‘ tiá»n khĂ¡ch hĂ ng thanh toĂ¡n({request.AmountFinal:N0})!"
                });

            // Nguá»“n (Ser_RO_UpdateMemberVoucher) ghi Ä‘Ă¨ toĂ n bá»™ danh sĂ¡ch voucher cá»§a RO â†’ xoĂ¡ cÅ© rá»“i ghi má»›i.
            var previousUsages = await database.RoVoucherUses
                .Where(usage => usage.OrgId == tenant.OrgId && usage.RoId == repairOrder.Id)
                .ToListAsync();
            database.RoVoucherUses.RemoveRange(previousUsages);

            foreach (var (voucher, pointUsed) in acceptedUsages)
            {
                database.RoVoucherUses.Add(new RoVoucherUse
                {
                    OrgId = tenant.OrgId,
                    RoId = repairOrder.Id,
                    MemberNo = memberNo,
                    VoucherNo = voucher.VoucherNo,
                    PointVCUse = pointUsed
                });
                // Trá»« giĂ¡ trá»‹ cĂ²n láº¡i; guard phĂ­a trĂªn Ä‘Ă£ cháº·n vÆ°á»£t nĂªn Ä‘Ă¢y chá»‰ lĂ  phĂ²ng vá»‡ cuá»‘i.
                voucher.PointVCRemain = Math.Max(0, voucher.PointVCRemain - pointUsed);
            }

            await database.SaveChangesAsync();
            return Results.Ok(new
            {
                roNo = repairOrder.RONo,
                memberNo,
                applied = acceptedUsages.Count,
                pointVoucher = totalPointUsed,
                message = "LÆ°u thĂ nh cĂ´ng!"   // Ä‘Ăºng thĂ´ng bĂ¡o form gá»‘c
            });
        }).RequireAuthorization();


        app.MapGet("/api/ros/{roNo}/vouchers", async (string roNo, AppDbContext database, ITenantContext tenant) =>
        {
            var repairOrderNo = roNo.Trim().ToUpperInvariant();
            var repairOrder = await database.RepairOrders
                .FirstOrDefaultAsync(order => order.OrgId == tenant.OrgId && order.RONo == repairOrderNo);
            if (repairOrder is null) return Results.NotFound(new { error = $"KhĂ´ng tĂ¬m tháº¥y RO {repairOrderNo}." });

            var appliedVouchers = await database.RoVoucherUses
                .Where(usage => usage.OrgId == tenant.OrgId && usage.RoId == repairOrder.Id)
                .Select(usage => new { usage.VoucherNo, usage.MemberNo, usage.PointVCUse, usage.AppliedAt })
                .ToListAsync();

            return Results.Ok(new
            {
                roNo = repairOrder.RONo,
                count = appliedVouchers.Count,
                pointVoucher = appliedVouchers.Sum(usage => usage.PointVCUse),
                items = appliedVouchers
            });
        }).RequireAuthorization();


        // ===== Lá»‹ch sá»­ dá»‹ch vá»¥ theo xe (port 1:1 FrmServiceHistory â€” TCMotor DMSCarSv/Services) =====
        // Nguá»“n: Ser_ServiceHistory_Get (BizCarSv.Service01.cs:432)
        //   select ro.*, case when ro.DealerCode = '<dealer cá»§a user>' then 1 else 0 end CanShowDetail
        //   from Ser_RO ro join Ser_Customer join Ser_Car  where car.PlateNo = @plateNo
        //   order by ro.finisheddate desc
        // đŸ”´ LUáº¬T Cá»T LĂ•I â€” CanShowDetail = phĂ¢n quyá»n XEM CHĂ‰O Äáº I LĂ:
        //   RO thuá»™c CHĂNH Ä‘áº¡i lĂ½ Ä‘ang Ä‘Äƒng nháº­p â†’ 1 â†’ form gá»‘c cho má»Ÿ FrmQuotation (xem bĂ¡o giĂ¡ chi tiáº¿t).
        //   RO cá»§a Ä‘áº¡i lĂ½ KHĂC                   â†’ 0 â†’ chá»‰ má»Ÿ FrmPartReplace (xem danh sĂ¡ch phá»¥ tĂ¹ng, read-only).
        //   Tá»©c: xe tá»«ng sá»­a á»Ÿ Ä‘áº¡i lĂ½ khĂ¡c thĂ¬ KHĂ”NG Ä‘Æ°á»£c xem bĂ¡o giĂ¡/chi tiáº¿t cá»§a Ä‘áº¡i lĂ½ Ä‘Ă³.
        app.MapGet("/api/servicehistory", async (AppDbContext db, ITenantContext t, string? plateNo, string? dealerCode) =>
        {
            if (string.IsNullOrWhiteSpace(plateNo))
                return Results.BadRequest(new { error = "ChÆ°a nháº­p biá»ƒn sá»‘!" });
            var plate = plateNo.Trim().ToUpperInvariant();
            var myDealer = (dealerCode ?? "").Trim().ToUpperInvariant();
            var rows = await db.RepairOrders
                .Where(r => r.OrgId == t.OrgId && r.LicensePlate.ToUpper() == plate)
                .OrderByDescending(r => r.FinishedDate)          // Ä‘Ăºng "order by ro.finisheddate desc"
                .Select(r => new
                {
                    roId = r.Id, r.RONo, r.LicensePlate, r.TrademarkNameModel, r.ColorCode,
                    r.CusRequest, r.CheckInDate, r.PlanedDeliveryDate,
                    r.ActualDeliveryDate,                         // caption gá»‘c: "Giá» giao xe thá»±c táº¿"
                    r.Assistant, r.DealerCode,
                    statusName = r.Status,                        // cá»™t STATUSNAME cá»§a lÆ°á»›i gá»‘c
                    // CanShowDetail: 1 náº¿u RO thuá»™c Ä‘áº¡i lĂ½ Ä‘ang xem, 0 náº¿u cá»§a Ä‘áº¡i lĂ½ khĂ¡c
                    canShowDetail = (myDealer != "" && (r.DealerCode ?? "").ToUpper() == myDealer) ? 1 : 0
                })
                .ToListAsync();
            return Results.Ok(new { plateNo = plate, dealerCode = myDealer, count = rows.Count, items = rows });
        }).RequireAuthorization();


        // Chi tiáº¿t 1 RO trong lá»‹ch sá»­ â€” CHáº¶N theo Ä‘Ăºng luáº­t CanShowDetail cá»§a form gá»‘c.
        // canShow=0 (RO cá»§a Ä‘áº¡i lĂ½ khĂ¡c) â†’ chá»‰ tráº£ DANH SĂCH PHá»¤ TĂ™NG (Ä‘Ăºng FrmPartReplace: read-only,
        // lÆ°á»›i gá»‘c áº©n cá»™t ÄVT + Ghi chĂº, hiá»‡n MĂ£ PT/TĂªn PT/Sá»‘ lÆ°á»£ng), KHĂ”NG tráº£ bĂ¡o giĂ¡/tiá»n.
        app.MapGet("/api/servicehistory/{roId:long}/detail", async (long roId, AppDbContext db, ITenantContext t, string? dealerCode) =>
        {
            var r = await db.RepairOrders.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == roId);
            if (r is null) return Results.NotFound(new { error = "KhĂ´ng tá»“n táº¡i." });
            var myDealer = (dealerCode ?? "").Trim().ToUpperInvariant();
            var canShow = myDealer != "" && (r.DealerCode ?? "").ToUpperInvariant() == myDealer;

            var parts = await db.RoPartItems.Where(p => p.OrgId == t.OrgId && p.RoId == r.Id)
                .Select(p => new { p.PartCode, p.PartName, qty = p.NeedQty, p.ExpenseType, p.FlagAccessory, p.InsurancePrice, p.CamID }).ToListAsync();

            if (!canShow)
                return Results.Ok(new { r.RONo, canShowDetail = 0, mode = "PartsOnly", partCount = parts.Count, parts });

            var services = await db.RoServiceItems.Where(s => s.OrgId == t.OrgId && s.RoId == r.Id)
                .Select(s => new { s.SerCode, s.SerName, s.Cause, s.Result, s.Engineer, s.ROType, s.Factor, s.Price, s.Vat, s.ActManHour, s.Amount, s.ExpenseType, s.CamMarketingNo, s.FlagAccrual, s.Remark, s.InsurancePrice, s.CamID }).ToListAsync();   // merge session-a #280 #342 #367
            return Results.Ok(new { r.RONo, canShowDetail = 1, mode = "Full", services, partCount = parts.Count, parts });
        }).RequireAuthorization();


        // #5604 â€” Chi tiáº¿t khiáº¿u náº¡i theo xe (port 1:1 FrmChiTietKhieuNai â€” TCMotor DMSCarSv/Services).
        // Nguá»“n: iCIC_ListClaimByPlateNo (BizCarSv.ZTemp.cs:3502) â€” PROXY THUáº¦N sang HCC API
        // DmsClaimGetByPlateNo (postWebApi_DmsClaimGetByPlateNo), KHĂ”NG LÆ¯U GĂŒ á»Ÿ local DB â€” xĂ¡c nháº­n láº¡i:
        // toĂ n hĂ m chá»‰ convert response HCC thĂ nh DataTable rá»“i tráº£ vá», khĂ´ng SaveData/ExecQuery nĂ o. CĂ¹ng máº«u
        // "nguá»“n lĂ  proxy vendor ngoĂ i" vá»›i GpsVinSync (#5512)/MstOrderComplainImageType (#5564) â€” báº£ng
        // `ServiceComplaints` (cache cá»¥c bá»™, náº¡p qua POST) lĂ  thay tháº¿ há»£p lĂ½ cho vendor HCC Mini khĂ´ng gá»i Ä‘Æ°á»£c.
        // Luáº­t gá»‘c: Báº®T BUá»˜C nháº­p biá»ƒn sá»‘, Ä‘á»ƒ trá»‘ng thĂ¬ bĂ¡o "ChÆ°a nháº­p biá»ƒn sá»‘!" vĂ  KHĂ”NG tra cá»©u â€” Ä‘á»‘i chiáº¿u
        // FrmChiTietKhieuNai.cs:70 khá»›p nguyĂªn vÄƒn. LÆ°á»›i gá»‘c READ-ONLY (AllowEdit=false cáº£ 6 cá»™t) 6 cá»™t Ä‘Ăºng thá»©
        // tá»±: ClaimNo/CreatDate/ReceiveDate/DealerCode/CusRequest/ProcessDetail.
        app.MapGet("/api/complaints", async (AppDbContext db, ITenantContext t, string? plateNo) =>
        {
            // #5604
            if (string.IsNullOrWhiteSpace(plateNo))
                return Results.BadRequest(new { error = "ChÆ°a nháº­p biá»ƒn sá»‘!" });   // Ä‘Ăºng thĂ´ng bĂ¡o form gá»‘c
            var plate = plateNo.Trim().ToUpperInvariant();
            var items = await db.ServiceComplaints
                .Where(c => c.OrgId == t.OrgId && c.PlateNo == plate)
                .OrderByDescending(c => c.CreatDate)
                .Select(c => new { c.ClaimNo, c.CreatDate, c.ReceiveDate, c.DealerCode, c.CusRequest, c.ProcessDetail })
                .ToListAsync();
            return Results.Ok(new { plateNo = plate, count = items.Count, items });
        }).RequireAuthorization();


        // #5604 â€” POST lĂ  pháº§n thĂªm cá»§a port (seed cache cá»¥c bá»™) â€” nguá»“n khĂ´ng cĂ³ hĂ m ghi, chá»‰ Ä‘á»c live tá»« HCC.
        app.MapPost("/api/complaints", async (ComplaintDto dto, AppDbContext db, ITenantContext t) =>
        {
            if (string.IsNullOrWhiteSpace(dto.PlateNo)) return Results.BadRequest(new { error = "ChÆ°a nháº­p biá»ƒn sá»‘!" });
            if (string.IsNullOrWhiteSpace(dto.ClaimNo)) return Results.BadRequest(new { error = "Cáº§n sá»‘ khiáº¿u náº¡i (ClaimNo)." });
            var plate = dto.PlateNo.Trim().ToUpperInvariant();
            var no = dto.ClaimNo.Trim().ToUpperInvariant();
            var c = await db.ServiceComplaints.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.ClaimNo == no);
            if (c is null) { c = new ServiceComplaint { OrgId = t.OrgId, ClaimNo = no }; db.ServiceComplaints.Add(c); }
            c.PlateNo = plate;
            c.CreatDate = dto.CreatDate; c.ReceiveDate = dto.ReceiveDate;
            c.DealerCode = dto.DealerCode; c.CusRequest = dto.CusRequest; c.ProcessDetail = dto.ProcessDetail;
            await db.SaveChangesAsync();
            return Results.Ok(new { c.ClaimNo, c.PlateNo, c.CreatDate, c.ReceiveDate, c.DealerCode, c.CusRequest, c.ProcessDetail });
        }).RequireAuthorization();


        // ===== Gia háº¡n báº£o hĂ nh (port 1:1 FrmMstWarrantyExtension â€” TCMotor) =====
        app.MapGet("/api/wexts", async (AppDbContext db, ITenantContext t, string? status) =>
        {
            var q = db.WarrantyExts.Where(w => w.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(status)) q = q.Where(w => w.Status == status);
            var items = await q.OrderByDescending(w => w.Id).Take(500).Select(w => new
            { w.Code, w.Vin, w.ItemCode, w.ExtraMonths, w.Fee, w.Status, w.ActivatedAt }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapPost("/api/wexts", async (WExtDto dto, AppDbContext db, ITenantContext t) =>
        {
            if (string.IsNullOrWhiteSpace(dto.Vin) || dto.ExtraMonths <= 0)
                return Results.BadRequest(new { error = "Cáº§n Vin vĂ  ExtraMonths > 0." });
            var code = "WE" + DateTime.Now.ToString("yyMMddHHmmss");
            var w = new WarrantyExtension { OrgId = t.OrgId, Code = code, Vin = dto.Vin.Trim().ToUpperInvariant(), ItemCode = dto.ItemCode, ExtraMonths = dto.ExtraMonths, Fee = dto.Fee, Status = "Requested" };
            db.WarrantyExts.Add(w); await db.SaveChangesAsync();
            return Results.Ok(new { w.Code, w.Vin, w.ExtraMonths, w.Fee, status = w.Status });
        }).RequireAuthorization();


        app.MapPost("/api/wexts/{code}/{action}", async (string code, string action, AppDbContext db, ITenantContext t) =>
        {
            if (action is not ("pay" or "activate" or "cancel")) return Results.BadRequest(new { error = "action = pay|activate|cancel" });
            code = code.Trim().ToUpperInvariant();
            var w = await db.WarrantyExts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Code == code);
            if (w is null) return Results.NotFound(new { code });
            if (action == "pay") { if (w.Status != "Requested") return Results.BadRequest(new { error = "Sai tráº¡ng thĂ¡i." }); w.Status = "Paid"; }
            else if (action == "activate") { if (w.Status != "Paid") return Results.BadRequest(new { error = "ChÆ°a thanh toĂ¡n." }); w.Status = "Activated"; w.ActivatedAt = DateTime.Now; }
            else { if (w.Status == "Activated") return Results.BadRequest(new { error = "ÄĂ£ kĂ­ch hoáº¡t." }); w.Status = "Cancelled"; }
            await db.SaveChangesAsync();
            return Results.Ok(new { w.Code, status = w.Status });
        }).RequireAuthorization();


        // â›” Há»¢P NHáº¤T THá»°C THá»‚ SONG TRĂ™NG (ca thá»© 4, #57): `/api/mortgages` trÆ°á»›c Ä‘Ă¢y ghi vĂ o bá»™
        // `MortgageRequest`/`MortgageCar` RIĂNG, trong khi `/api/reqmortgages` ghi vĂ o `ReqMortgage`/`ReqMortgageCar`
        // â€” **cĂ¹ng báº£ng nguá»“n `RM_ReqMortgage`/`RM_ReqMortgageDtl`**. Nay dĂ¹ng CHUNG má»™t báº£ng.
        // #329 Bá»™ lá»c 1:1 `SalesService.RM_ReqMortgage_Get` â†’ `RM_ReqMortgage_GetX` (BizHTC.GiaiChap.cs:163):
        //   no/carId/vin = LIKE; status = RM_ReqMortgage.RMStatus; createFrom/To = RM_ReqMortgage.CreatedDate;
        //   đŸ”´ bank / dtlStatus / approveFrom/To lá»c trĂªn **DĂ’NG** (`RM_ReqMortgageDtl.MortageBankCode/RMDtlStatus/ApprovedDate`),
        //   KHĂ”NG pháº£i Ä‘áº§u phiáº¿u â‡’ Ä‘á» nghá»‹ chÆ°a duyá»‡t (dĂ²ng chÆ°a cĂ³ MortageBankCode) sáº½ KHĂ”NG khá»›p lá»c ngĂ¢n hĂ ng â€” Ä‘Ăºng nguá»“n.
        //   Nguá»“n chá»n DISTINCT ReqRMNo cĂ³ ĂT NHáº¤T 1 dĂ²ng khá»›p (inner join Car_VIN/Car_Car/Mst_Bank), sáº¯p ReqRMNo tÄƒng dáº§n.
        app.MapGet("/api/mortgages", async (AppDbContext db, ITenantContext t, string? status, string? bank,
            string? no, string? carId, string? vin, string? dtlStatus,
            DateTime? approveFrom, DateTime? approveTo, DateTime? createFrom, DateTime? createTo) =>
        {
            var qy = db.ReqMortgages.Where(m => m.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(status)) qy = qy.Where(m => m.Status == status);
            if (!string.IsNullOrWhiteSpace(no)) qy = qy.Where(m => m.ReqRMNo.Contains(no!.Trim()));
            if (createFrom is not null) qy = qy.Where(m => m.CreatedAt >= createFrom.Value.Date);
            if (createTo is not null) { var ct = createTo.Value.Date.AddDays(1); qy = qy.Where(m => m.CreatedAt < ct); }
            var dq = db.ReqMortgageCars.Where(c => c.OrgId == t.OrgId);
            bool byDtl = false;
            if (!string.IsNullOrWhiteSpace(bank)) { dq = dq.Where(c => c.MortageBankCode == bank); byDtl = true; }
            if (!string.IsNullOrWhiteSpace(dtlStatus)) { dq = dq.Where(c => c.RMDtlStatus == dtlStatus); byDtl = true; }
            if (approveFrom is not null) { dq = dq.Where(c => c.ApprovedDate >= approveFrom.Value.Date); byDtl = true; }
            if (approveTo is not null) { var at = approveTo.Value.Date.AddDays(1); dq = dq.Where(c => c.ApprovedDate < at); byDtl = true; }
            if (!string.IsNullOrWhiteSpace(vin)) { var vv = vin!.Trim().ToUpper(); dq = dq.Where(c => c.VIN.ToUpper().Contains(vv)); byDtl = true; }
            if (!string.IsNullOrWhiteSpace(carId)) { var ci = carId!.Trim(); dq = dq.Where(c => c.CarId != null && c.CarId.Contains(ci)); byDtl = true; }
            if (byDtl) { var ids = dq.Select(c => c.ReqMortgageId); qy = qy.Where(m => ids.Contains(m.Id)); }
            var items = await qy.OrderBy(m => m.ReqRMNo).Take(500).Select(m => new
            {
                m.Id, m.ReqRMNo, bankCode = m.MortageBankCode, m.Status, m.CreatedAt, m.ApprovedAt, m.FinishedAt, m.CreatedBy,
                m.DealerCode, m.MortageDate, m.Remark,   // #1270 Â§12
                cars = db.ReqMortgageCars.Count(c => c.OrgId == t.OrgId && c.ReqMortgageId == m.Id),
                carsMortgaged = db.ReqMortgageCars.Count(c => c.OrgId == t.OrgId && c.ReqMortgageId == m.Id && c.RMDtlStatus == "A"),
            }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapPost("/api/mortgages", async (MortgageDto dto, AppDbContext db, ITenantContext t) =>
        {
            if (string.IsNullOrWhiteSpace(dto.BankCode)) return Results.BadRequest(new { error = "Cáº§n BankCode (ngĂ¢n hĂ ng nháº­n tháº¿ cháº¥p)." });
            var vins = (dto.Vins ?? new List<string>()).Select(v => (v ?? "").Trim().ToUpperInvariant()).Where(v => v.Length > 0).Distinct().ToList();
            if (vins.Count == 0) return Results.BadRequest(new { error = "Cáº§n Ă­t nháº¥t 1 VIN." });
            var reqNo = "RM" + DateTime.Now.ToString("yyMMddHHmmss");
            // #1270 SUA BUG THAT: cum song sinh /api/reqmortgages da co DealerCode/MortageDate/Remark (dto+wire),
            // cum nay (dung chung bang, #57) chua tung noi day - DealerCode la cot BAT BUOC tren entity nen truoc
            // day moi don tao qua /api/mortgages luon co DealerCode rong.
            var m = new ReqMortgage { OrgId = t.OrgId, ReqRMNo = reqNo, MortageBankCode = dto.BankCode.Trim().ToUpperInvariant(), Status = "P",
                DealerCode = dto.DealerCode ?? "", MortageDate = dto.MortageDate, Remark = dto.Remark };
            db.ReqMortgages.Add(m); await db.SaveChangesAsync();
            foreach (var v in vins)
                db.ReqMortgageCars.Add(new ReqMortgageCar { OrgId = t.OrgId, ReqMortgageId = m.Id, VIN = v, RMDtlStatus = "P" });
            await db.SaveChangesAsync();
            return Results.Ok(new { m.ReqRMNo, bankCode = m.MortageBankCode, status = m.Status, cars = vins.Count });
        }).RequireAuthorization();


        app.MapGet("/api/mortgages/{reqNo}/cars", async (string reqNo, AppDbContext db, ITenantContext t) =>
        {
            reqNo = reqNo.Trim().ToUpperInvariant();
            var m = await db.ReqMortgages.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.ReqRMNo.ToUpper() == reqNo);
            if (m is null) return Results.NotFound(new { reqNo });
            // #329 LÆ°á»›i xe 1:1 `RM_ReqMortgageDtl` select cá»§a `RM_ReqMortgage_GetX` (BizHTC.GiaiChap.cs:424-476):
            //   cv_* láº¥y tá»« Car_VIN (MiniHTC: dĂ²ng giá»¯ báº£n chá»¥p CQNo/CONo/â€¦; STT ná»™i bá»™ + Sá»‘ Ä‘Æ¡n hĂ ng Ä‘á»c CarVinMasters),
            //   rmrm_MortageBankCode = NH cá»§a Äáº¦U phiáº¿u; cdrd_DRDtlStatus = DRDtlStatus cá»§a Car_DocReqDtl Má»I NHáº¤T theo VIN
            //   (nguá»“n `order by LogLUDateTime desc` â€” tráº£ ná»£ 1:1 sáº¯p xáº¿p theo LogLUDateTime desc, rá»“i Id desc);
            //   rdrrd_* = RD_ReqRedeemDtl LEFT JOIN theo (ReqDMNo, VIN).
            var lines = await db.ReqMortgageCars.Where(c => c.OrgId == t.OrgId && c.ReqMortgageId == m.Id).OrderBy(c => c.Id).AsNoTracking().ToListAsync();
            var vinsQ = lines.Select(c => c.VIN).Distinct().ToList();
            var cvMap = (await db.CarVinMasters.Where(x => x.OrgId == t.OrgId && vinsQ.Contains(x.VIN))
                    .Select(x => new { x.VIN, x.MMSDocReqIdx, x.OrderNoMnfPlMMS }).ToListAsync())
                .GroupBy(x => x.VIN).ToDictionary(g => g.Key, g => g.First());
            var drMap = (await db.DocReqCars.Where(x => x.OrgId == t.OrgId && vinsQ.Contains(x.Vin))
                    .Select(x => new { x.Id, x.Vin, x.DRDtlStatus, x.LogLUDateTime }).ToListAsync())
                .GroupBy(x => x.Vin).ToDictionary(g => g.Key, g => g.OrderByDescending(x => x.LogLUDateTime ?? DateTime.MinValue).ThenByDescending(x => x.Id).First().DRDtlStatus);
            var dmNos = lines.Where(c => !string.IsNullOrEmpty(c.ReqDMNo)).Select(c => c.ReqDMNo!).Distinct().ToList();
            var rdList = await (from l in db.RedeemRequestLines join h in db.RedeemRequests on l.RequestId equals h.Id
                                where l.OrgId == t.OrgId && dmNos.Contains(h.ReqRedeemNo)
                                select new { h.ReqRedeemNo, l.VIN, l.ApprovedDate }).ToListAsync();
            var cars = lines.Select(c =>
            {
                cvMap.TryGetValue(c.VIN, out var cv);
                var rd = c.ReqDMNo is null ? null : rdList.FirstOrDefault(r => r.ReqRedeemNo == c.ReqDMNo && r.VIN == c.VIN);
                return new
                {
                    vin = c.VIN, c.ModelCode, c.EngineNo, dtlStatus = c.RMDtlStatus,
                    c.MortageBankCode, c.MortageStartDate, c.RedeemDate, c.ApprovedDate, c.ApprovedBy,
                    cv_MMSDocReqIdx = cv?.MMSDocReqIdx ?? c.MMSDocReqIdx, c.CQNo, c.CONo, c.DeclarationNo, c.CODate,
                    rmrm_MortageBankCode = m.MortageBankCode, OrderNoMnfPlMMS = cv?.OrderNoMnfPlMMS ?? c.OrderNoMnfPlMMS,
                    cdrd_DRDtlStatus = drMap.TryGetValue(c.VIN, out var ds) ? ds : null,
                    rmrmd_RMDtlStatus = c.RMDtlStatus, rmrmd_ApprovedDate = c.ApprovedDate, rmrmd_ApprovedBy = c.ApprovedBy,
                    rdrrd_ReqDMNo = rd?.ReqRedeemNo, rdrrd_ApprovedDate = rd?.ApprovedDate,
                    c.CarId, c.DealerCode, c.FinishDate, c.FinishBy, c.ReqDMNo, c.Remark, c.MMSDocReqIdx, c.LogLUDateTime, c.LogLUBy,   // merge session-a #1449 Â§12 + Round 112 Â§12
                };
            }).ToList();
            return Results.Ok(new { m.ReqRMNo, bankCode = m.MortageBankCode, m.Status, m.CreatedAt, m.ApprovedAt, m.FinishedAt,
                m.DealerCode, m.MortageDate, m.Remark,   // #1362 Â§12
                m.CreatedBy, m.LUDateTime, m.LUBy, m.ApprovedBy, m.FinishBy, m.LogLUDateTime, m.LogLUBy,   // #1430 Â§12
                count = cars.Count, cars,
                debtNote = "ÄĂƒ TRáº¢ Ná»¢ 1:1 theo BizHTC.GiaiChap.cs:424-476: Car_DocReqDtl sáº¯p xáº¿p theo LogLUDateTime desc." });
        }).RequireAuthorization();


        // ===== Phiáº¿u chi / thanh toĂ¡n (Pmt_Payment â€” port 1:1 FrmNewPM/FrmMngPM) =====
        // Header + dĂ²ng chi. TotalAmount = Î£ AmountCurrent; AmountTotal(dĂ²ng) = AmountAccum + AmountCurrent. Pending â†’ Approved/Rejected.
        // â›” #350 Há»¢P NHáº¤T THá»°C THá»‚ SONG TRĂ™NG Pmt_Payment: `/api/pms` (entity `PmtVoucher`/`PmtLine`, tráº¡ng thĂ¡i tá»± Ä‘áº·t Pending/Approved,
        // dĂ²ng khoĂ¡ RefNo) vĂ  `/api/bankpms` (+ /api/pmtpayments; entity `PmtPayment`/`PmtPaymentDetail`, TConst.Stage P/A/F/R) cĂ¹ng lĂ 
        // báº£ng nguá»“n `Pmt_Payment`/`Pmt_PaymentDetail`. Báº£n CHUáº¨N = PmtPayment (má»i hiá»‡u á»©ng phá»¥ #332/#342-#346 cháº¡y trĂªn nĂ³).
        // â‡’ GET /api/pms Ä‘á»c báº£n chuáº©n (giá»¯ hĂ¬nh JSON cÅ©); ghi cÅ© tráº£ 400 kĂ¨m route má»›i; Seeder chĂ©p dá»¯ liá»‡u song sinh sang.
        app.MapGet("/api/pms", async (AppDbContext db, ITenantContext t, string? status, string? dealer) =>
        {
            var q = db.PmtPayments.Where(p => p.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(status)) q = q.Where(p => p.PaymentStatus == status);
            if (!string.IsNullOrWhiteSpace(dealer)) q = q.Where(p => p.DealerCode == dealer);
            var items = await q.OrderByDescending(p => p.Id).Take(500).Select(p => new
            {
                PMNo = p.PaymentNo, p.DealerCode, p.BankAccountSend, p.BankAccountReceive, TotalAmount = p.TotalAmount ?? 0m,
                Status = p.PaymentStatus, CreatedAt = p.CreatedDate, DecidedAt = p.ApprovedDate,
                lines = db.PmtPaymentDetails.Count(l => l.OrgId == t.OrgId && l.PaymentNo == p.PaymentNo)
            }).ToListAsync();
            return Results.Ok(new { count = items.Count, total = items.Sum(x => x.TotalAmount), items, mergedInto = "/api/bankpms" });
        }).RequireAuthorization();


        app.MapPost("/api/pms", () => Results.BadRequest(new
        {
            error = "Phiáº¿u thanh toĂ¡n Ä‘Ă£ há»£p nháº¥t vĂ o /api/bankpms (báº£n chuáº©n Pmt_Payment).", route = "/api/bankpms", page = "/bankpm.html"
        })).RequireAuthorization();


        app.MapGet("/api/pms/{pmNo}/lines", async (string pmNo, AppDbContext db, ITenantContext t) =>
        {
            pmNo = pmNo.Trim().ToUpperInvariant();
            var p = await db.PmtPayments.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.PaymentNo == pmNo);
            if (p is null) return Results.NotFound(new { pmNo });
            var lines = await db.PmtPaymentDetails.Where(l => l.OrgId == t.OrgId && l.PaymentNo == pmNo)
                .Select(l => new { RefNo = l.CarId, AmountCurrent = l.Amount ?? 0m, l.GuaranteeNo }).ToListAsync();
            return Results.Ok(new { PMNo = p.PaymentNo, p.DealerCode, p.BankAccountSend, p.BankAccountReceive, p.TotalAmount, Status = p.PaymentStatus, p.CreatedDate, p.ApprovedDate, count = lines.Count, lines });   // #1390 Â§12
        }).RequireAuthorization();


        app.MapPost("/api/pms/{pmNo}/{action}", (string pmNo, string action) => Results.BadRequest(new
        {
            error = "Phiáº¿u thanh toĂ¡n Ä‘Ă£ há»£p nháº¥t â€” duyá»‡t/tá»« chá»‘i qua /api/bankpms/{no}/approve|reject.", route = $"/api/bankpms/{pmNo}/{action}"
        })).RequireAuthorization();


        // ===== Báº£o lĂ£nh / LC ngĂ¢n hĂ ng (Guarantee â€” port 1:1 FrmNewGrt/FrmMngGrt + FrmEditGrtExpiredDate) =====
        // â›” #349 Há»¢P NHáº¤T THá»°C THá»‚ SONG TRĂ™NG Pmt_Guarantee: `/api/grts` (entity `Guarantee`, tráº¡ng thĂ¡i tá»± Ä‘áº·t Pending/Approved)
        // vĂ  `/api/bankgrts` (entity `BankGuarantee`, TConst.Stage P/A/F/C) cĂ¹ng lĂ  báº£ng nguá»“n `Pmt_Guarantee`. Báº£n CHUáº¨N = BankGuarantee
        // (21 tham chiáº¿u, chi tiáº¿t `BankGuaranteeDtls.GuaranteeId` trá» vĂ o nĂ³, hiá»‡u á»©ng phá»¥ #342-#345 ghi vĂ o nĂ³).
        // â‡’ GET /api/grts Ä‘á»c báº£n chuáº©n (giá»¯ hĂ¬nh JSON cÅ©); má»i lá»‡nh GHI cÅ© tráº£ 400 kĂ¨m route má»›i; Seeder chĂ©p dá»¯ liá»‡u `Guarantees` sang.
        app.MapGet("/api/grts", async (AppDbContext db, ITenantContext t, string? status, string? type) =>
        {
            var q = db.BankGuarantees.Where(g => g.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(status)) q = q.Where(g => g.Status == status);
            if (!string.IsNullOrWhiteSpace(type)) q = q.Where(g => g.GuaranteeType == type);
            var now = DateTime.Now;
            var items = (await q.OrderByDescending(g => g.Id).Take(500).Select(g => new
            {
                GrtNo = g.GuaranteeNo, BankGrtNo = g.BankGuaranteeNo, g.DealerCode, g.BankCode, GrtType = g.GuaranteeType, GrtValue = g.TotalAmount,
                GrtDate = g.DateOpen, g.DateExpired, g.Status, g.DateEnd, g.DateEnd_Discount,
                g.CreatedAt, g.ApprovedAt, g.BankCodeMonitor, g.LogLUDateTime, g.LogLUBy,   // #1226 Â§12
                expired = g.DateExpired != null && g.DateExpired < now
            }).ToListAsync());
            return Results.Ok(new { count = items.Count, totalValue = items.Sum(x => x.GrtValue), items, mergedInto = "/api/bankgrts" });
        }).RequireAuthorization();


        app.MapPost("/api/grts", () => Results.BadRequest(new
        {
            error = "Báº£o lĂ£nh Ä‘Ă£ há»£p nháº¥t vĂ o /api/bankgrts (báº£n chuáº©n Pmt_Guarantee).", route = "/api/bankgrts", page = "/bankgrt.html"
        })).RequireAuthorization();


        app.MapPost("/api/grts/{grtNo}/approve", (string grtNo) => Results.BadRequest(new
        {
            error = "Báº£o lĂ£nh Ä‘Ă£ há»£p nháº¥t â€” duyá»‡t qua /api/bankgrts/{no}/approve.", route = $"/api/bankgrts/{grtNo}/approve"
        })).RequireAuthorization();


        // ===== đŸ”´ #350 NGĂ‚N HĂ€NG GIĂM SĂT cá»§a báº£o lĂ£nh (`Pmt_Guarantee.BankCodeMonitor`) =====
        // Nguá»“n `PaymentGuaranteeUpdate_BankMonitor_New20190403` (`Biz.HTC.WH.My.cs:13198`,
        //   md5 file giá»‘ng há»‡t 2 mĂ¡y). WS nháº­n Ä‘Ăºng hai tham sá»‘: `strGuaranteeNo` + `strBankCodeMonitor`.
        //
        // đŸ”´ BáºªY `alColumnEffective` â€” code TRĂ”NG nhÆ° "rá»—ng = xoĂ¡" nhÆ°ng THá»°C Táº¾ lĂ  "rá»—ng = GIá»® NGUYĂN":
        //   `if (objBankCodeMonitor != null && â€¦ != "")`
        //   `{ dt.Rows[0]["BankCodeMonitor"] = obj; alColumnEffective.Add("BankCodeMonitor"); }`
        //   `else dt.Rows[0]["BankCodeMonitor"] = DBNull.Value;`   â† **KHĂ”NG cĂ³ `alColumnEffective.Add`**
        //   `SaveData(â€¦, alColumnEffective.ToArray())` chá»‰ lÆ°u cá»™t **cĂ³ trong danh sĂ¡ch** â‡’ nhĂ¡nh `else`
        //   gĂ¡n DBNull vĂ o DataTable rá»“i **khĂ´ng lÆ°u gĂ¬ cáº£**: gá»­i rá»—ng KHĂ”NG xoĂ¡ Ä‘Æ°á»£c mĂ£ cÅ©.
        //   â‡’ Port theo hĂ nh vi THá»°C (giá»¯ nguyĂªn), khĂ´ng theo váº» ngoĂ i cá»§a code. ÄĂ¢y Ä‘Ăºng lĂ  cĂ¡i báº«y Ä‘Ă£ ghi
        //     á»Ÿ #334: táº­p cá»™t lÆ°u tháº­t = (cá»™t Ä‘Æ°á»£c gĂ¡n) âˆ© (danh sĂ¡ch hiá»‡u lá»±c).
        app.MapPost("/api/grts/{grtNo}/bankmonitor", async (string grtNo, GrtBankMonitorDto dto,
            AppDbContext db, ITenantContext t) =>
        {
            grtNo = grtNo.Trim().ToUpperInvariant();
            var g = await db.Guarantees.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.GrtNo == grtNo);
            if (g is null) return Results.NotFound(new { grtNo });

            var code = (dto.BankCodeMonitor ?? "").Trim();
            var cleared = code.Length == 0;
            if (!cleared) g.BankCodeMonitor = code;   // rá»—ng â‡’ KHĂ”NG Ä‘á»¥ng vĂ o (xem báº«y á»Ÿ trĂªn)
            g.LogLUDateTime = DateTime.Now; g.LogLUBy = dto.LogLUBy;
            await db.SaveChangesAsync();

            return Results.Ok(new
            {
                g.GrtNo, g.BankCodeMonitor,
                keptOldValue = cleared,
                note = cleared
                    ? "Gá»­i rá»—ng KHĂ”NG xoĂ¡ mĂ£ ngĂ¢n hĂ ng giĂ¡m sĂ¡t â€” nguá»“n quĂªn Add cá»™t vĂ o alColumnEffective á»Ÿ nhĂ¡nh else."
                    : null,
            });
        }).RequireAuthorization();


        // Sá»­a ngĂ y háº¿t háº¡n (FrmEditGrtExpiredDate / FrmEditGrtEndDate) â€” Ä‘Ă£ cĂ³ á»Ÿ báº£n chuáº©n.
        app.MapPost("/api/grts/{grtNo}/expiry", (string grtNo) => Results.BadRequest(new
        {
            error = "Báº£o lĂ£nh Ä‘Ă£ há»£p nháº¥t â€” sá»­a háº¡n qua /api/bankgrts/{no}/edit-expiry.", route = $"/api/bankgrts/{grtNo}/edit-expiry"
        })).RequireAuthorization();


        // ===== Danh sĂ¡ch hĂ³a Ä‘Æ¡n xuáº¥t bĂ¡n (InvoiceList â€” port 1:1 FrmNewInvoice/FrmMngInvoice) =====
        app.MapGet("/api/invoicelists", async (AppDbContext db, ITenantContext t) =>
        {
            var items = await db.InvoiceLists.Where(l => l.OrgId == t.OrgId).OrderByDescending(l => l.Id).Take(500)
                .Select(l => new { l.InvoiceListCode, l.CreatedDate, l.CreatedBy, lines = db.InvoiceLines.Count(d => d.OrgId == t.OrgId && d.ListId == l.Id) }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapPost("/api/invoicelists", async (InvoiceListDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var lines = (dto.Lines ?? new List<InvoiceLineDto>()).Where(l => !string.IsNullOrWhiteSpace(l.InvoiceNo) && !string.IsNullOrWhiteSpace(l.Vin)).ToList();
            if (lines.Count == 0) return Results.BadRequest(new { error = "Cáº§n Ă­t nháº¥t 1 dĂ²ng (InvoiceNo + Vin)." });
            var code = "IVL" + DateTime.Now.ToString("yyMMddHHmmss");
            var h = new InvoiceList { OrgId = t.OrgId, InvoiceListCode = code, CreatedDate = DateTime.Now,
                // #126 parity Car_InvoiceList: nguá»“n ghi CreatedBy (Biz.HTC.WH.cs:109155).
                CreatedBy = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system" };
            // đŸ”´ #126 guard nguá»“n `myCar_CheckInvoiceListDetail(..., Flag.Inactive, ...)`
            //    (Biz.HTC.WH.cs:109155-109159): Má»˜T XE chá»‰ Ä‘Æ°á»£c náº±m trong ÄĂNG Má»˜T danh sĂ¡ch hoĂ¡ Ä‘Æ¡n.
            //    Port cÅ© thiáº¿u guard nĂ y â‡’ cĂ¹ng má»™t xe cĂ³ thá»ƒ bá»‹ xuáº¥t hoĂ¡ Ä‘Æ¡n á»Ÿ nhiá»u list.
            var carIds = lines.Where(l => !string.IsNullOrWhiteSpace(l.CarId)).Select(l => l.CarId!.Trim()).ToList();
            if (carIds.Count > 0)
            {
                var dup = await db.InvoiceLines
                    .Where(d => d.OrgId == t.OrgId && d.CarId != null && carIds.Contains(d.CarId))
                    .Select(d => new { d.CarId, d.InvoiceListCode }).ToListAsync();
                if (dup.Count > 0)
                    return Results.BadRequest(new { error = $"CĂ¡c xe sau Ä‘Ă£ náº±m trong danh sĂ¡ch hoĂ¡ Ä‘Æ¡n khĂ¡c: {string.Join(", ", dup.Select(x => $"{x.CarId}â†’{x.InvoiceListCode}").Take(10))}." });
            }

            db.InvoiceLists.Add(h); await db.SaveChangesAsync();
            foreach (var l in lines)
                db.InvoiceLines.Add(new InvoiceLine { OrgId = t.OrgId, ListId = h.Id,
                    // đŸ”´ #126 parity: nguá»“n khoĂ¡ dĂ²ng báº±ng Sá» tham chiáº¿u (InvoiceListCode), vĂ  cá»™t Ä‘áº¡i lĂ½
                    //    tĂªn Ä‘Ăºng lĂ  InvoiceDealerCode (Biz.HTC.WH.cs:109196-109200).
                    InvoiceListCode = h.InvoiceListCode, CarId = l.CarId,
                    DealerCode = l.DealerCode, InvoiceDealerCode = l.DealerCode, InvoiceNo = l.InvoiceNo.Trim(), Vin = l.Vin.Trim().ToUpperInvariant(), InvoiceDate = l.InvoiceDate });
            await db.SaveChangesAsync();
            return Results.Ok(new { h.InvoiceListCode, lines = lines.Count });
        }).RequireAuthorization();


        app.MapGet("/api/invoicelists/{code}/lines", async (string code, AppDbContext db, ITenantContext t) =>
        {
            code = code.Trim().ToUpperInvariant();
            var h = await db.InvoiceLists.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.InvoiceListCode == code);
            if (h is null) return Results.NotFound(new { code });
            var lines = await db.InvoiceLines.Where(l => l.OrgId == t.OrgId && l.ListId == h.Id)
                .Select(l => new { l.InvoiceListCode, l.CarId, l.DealerCode, l.InvoiceDealerCode, l.InvoiceNo, l.Vin, l.InvoiceDate }).ToListAsync();
            return Results.Ok(new { h.InvoiceListCode, h.CreatedDate, h.CreatedBy, count = lines.Count, lines });   // #1434 Â§12
        }).RequireAuthorization();


        app.MapDelete("/api/invoicelists/{code}", async (string code, AppDbContext db, ITenantContext t) =>
        {
            code = code.Trim().ToUpperInvariant();
            var h = await db.InvoiceLists.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.InvoiceListCode == code);
            if (h is null) return Results.NotFound(new { code });
            db.InvoiceLines.RemoveRange(db.InvoiceLines.Where(l => l.OrgId == t.OrgId && l.ListId == h.Id));
            db.InvoiceLists.Remove(h);
            await db.SaveChangesAsync();
            return Results.Ok(new { deleted = code });
        }).RequireAuthorization();


        // ===== BiĂªn báº£n bĂ n giao theo há»‘i phiáº¿u NH (Car_BankBillMinutes â€” port 1:1 FrmTaoBBBG/FrmQuanLyBBBG) =====
        app.MapGet("/api/bankbills", async (AppDbContext db, ITenantContext t, string? status, string? bank) =>
        {
            var q = db.BankBillMinutes.Where(b => b.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(status)) q = q.Where(b => b.Status == status);
            if (!string.IsNullOrWhiteSpace(bank)) q = q.Where(b => b.BankCode == bank);
            var items = await q.OrderByDescending(b => b.Id).Take(500).Select(b => new
            {
                b.BankBillMnNo, b.BankCode, b.BankBillDate, b.BankBillReciveDate, b.Status, b.CreatedDateTime,
                cars = db.BankBillCars.Count(c => c.OrgId == t.OrgId && c.BillId == b.Id),
                claimTotal = db.BankBillCars.Where(c => c.OrgId == t.OrgId && c.BillId == b.Id).Sum(c => (decimal?)c.ClaimAmount) ?? 0
            }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapPost("/api/bankbills", async (BankBillDto dto, AppDbContext db, ITenantContext t) =>
        {
            if (string.IsNullOrWhiteSpace(dto.BankCode)) return Results.BadRequest(new { error = "Cáº§n BankCode." });
            var cars = (dto.Cars ?? new List<BankBillCarDto>()).Where(c => !string.IsNullOrWhiteSpace(c.Vin)).ToList();
            if (cars.Count == 0) return Results.BadRequest(new { error = "Cáº§n Ă­t nháº¥t 1 VIN." });
            // check trĂ¹ng VIN trong lĂ´ (port Ä‘Ăºng "VIN bá»‹ trĂ¹ng!" cá»§a FrmTaoBBBG)
            var dupe = cars.GroupBy(c => c.Vin.Trim().ToUpperInvariant()).FirstOrDefault(g => g.Count() > 1);
            if (dupe != null) return Results.BadRequest(new { error = $"VIN {dupe.Key} bá»‹ trĂ¹ng!" });
            var no = "BBBG" + DateTime.Now.ToString("yyMMddHHmmss");
            var h = new BankBillMinutes { OrgId = t.OrgId, BankBillMnNo = no, BankCode = dto.BankCode.Trim().ToUpperInvariant(), BankBillDate = dto.BankBillDate, Status = "Created" };
            db.BankBillMinutes.Add(h); await db.SaveChangesAsync();
            foreach (var c in cars)
                db.BankBillCars.Add(new BankBillCar { OrgId = t.OrgId, BillId = h.Id, Vin = c.Vin.Trim().ToUpperInvariant(), EngineNo = c.EngineNo, LCNo = c.LCNo, GuaranteeBankCode = c.GuaranteeBankCode, ClaimAmount = c.ClaimAmount });
            await db.SaveChangesAsync();
            return Results.Ok(new { h.BankBillMnNo, h.BankCode, cars = cars.Count, status = h.Status });
        }).RequireAuthorization();


        app.MapGet("/api/bankbills/{no}/cars", async (string no, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim().ToUpperInvariant();
            var h = await db.BankBillMinutes.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.BankBillMnNo == no);
            if (h is null) return Results.NotFound(new { no });
            var cars = await db.BankBillCars.Where(c => c.OrgId == t.OrgId && c.BillId == h.Id)
                .Select(c => new { c.Vin, c.EngineNo, c.LCNo, c.GuaranteeBankCode, c.ClaimAmount }).ToListAsync();
            return Results.Ok(new { h.BankBillMnNo, h.BankCode, h.BankBillDate, h.BankBillReciveDate, h.Status, h.CreatedDateTime, count = cars.Count, cars });   // #1369 Â§12
        }).RequireAuthorization();


        app.MapPost("/api/bankbills/{no}/receive", async (string no, BankBillReceiveDto dto, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim().ToUpperInvariant();
            var h = await db.BankBillMinutes.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.BankBillMnNo == no);
            if (h is null) return Results.NotFound(new { no });
            if (h.Status != "Created") return Results.BadRequest(new { error = "Chá»‰ ghi nháº­n há»‘i phiáº¿u cho BBBG Má»›i táº¡o." });
            h.Status = "Received"; h.BankBillReciveDate = dto.BankBillReciveDate ?? DateTime.Now;
            await db.SaveChangesAsync();
            return Results.Ok(new { h.BankBillMnNo, status = h.Status, h.BankBillReciveDate });
        }).RequireAuthorization();


        // ===== YĂªu cáº§u váº­n chuyá»ƒn xe (TransportRequest â€” port 1:1 FrmNewTransportRequest/FrmMngTransportRequest, Phase2) =====
        app.MapGet("/api/transreqs", async (AppDbContext db, ITenantContext t, string? status, string? transporter) =>
        {
            var q = db.TransportRequests.Where(r => r.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(status)) q = q.Where(r => r.Status == status);
            if (!string.IsNullOrWhiteSpace(transporter)) q = q.Where(r => r.TransporterCode == transporter);
            var items = await q.OrderByDescending(r => r.Id).Take(500).Select(r => new
            {
                r.TranspReqNo, r.DealerCode, r.TransporterCode, r.TransContractNo, r.Status, r.CreatedAt, r.DecidedAt,
                r.CreatedBy, r.ApprovedBy, r.LogLUDateTime, r.LogLUBy,   // #142 parity Car_TransportReq
                r.CreatedDate, r.ApprovedDate,   // Â§12
                cars = db.TransportReqCars.Count(c => c.OrgId == t.OrgId && c.ReqId == r.Id)
            }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapPost("/api/transreqs", async (TransReqDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            if (string.IsNullOrWhiteSpace(dto.DealerCode) || string.IsNullOrWhiteSpace(dto.TransporterCode))
                return Results.BadRequest(new { error = "Cáº§n DealerCode vĂ  TransporterCode.", code = "Car_TransportReq_Create_CheckInputMaster" });
            var vins = (dto.Cars ?? new List<TransReqCarDto>()).Where(c => !string.IsNullOrWhiteSpace(c.Vin)).ToList();
            if (vins.Count == 0) return Results.BadRequest(new { error = "Cáº§n Ă­t nháº¥t 1 VIN.", code = "Car_TransportReq_Create_TableBlank" });
            var dupe = vins.GroupBy(c => c.Vin.Trim().ToUpperInvariant()).FirstOrDefault(g => g.Count() > 1);
            if (dupe != null) return Results.BadRequest(new { error = $"VIN {dupe.Key} bá»‹ trĂ¹ng!", code = "Car_TransportReq_Create_CheckInputDetail", key = dupe.Key });
            var no = "TR" + DateTime.Now.ToString("yyMMddHHmmss");
            var whoTR = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var nowTR = DateTime.Now;
            var r = new TransportRequest
            {
                OrgId = t.OrgId, TranspReqNo = no, DealerCode = dto.DealerCode.Trim().ToUpperInvariant(),
                TransporterCode = dto.TransporterCode.Trim().ToUpperInvariant(), TransContractNo = dto.TransContractNo,
                Status = "P",   // #142 parity: mĂ£ nguá»“n, khĂ´ng pháº£i "Pending"
                CreatedDate = dto.CreatedDate ?? nowTR, ApprovedDate = dto.ApprovedDate,
                CreatedBy = whoTR, LogLUDateTime = nowTR, LogLUBy = whoTR
            };
            db.TransportRequests.Add(r); await db.SaveChangesAsync();
            foreach (var c in vins)
                db.TransportReqCars.Add(new TransportReqCar { OrgId = t.OrgId, ReqId = r.Id, Vin = c.Vin.Trim().ToUpperInvariant(), DoNo = c.DoNo, ColorCode = c.ColorCode, StorageCode = c.StorageCode,
                    CarId = c.CarId, TransportReqDtlStatus = "P",
                    SpecDesc = c.SpecDesc, DeliveryStartDate = c.DeliveryStartDate, DealerCode = c.DealerCode ?? dto.DealerCode.Trim().ToUpperInvariant(), EngineNo = c.EngineNo, ModelCode = c.ModelCode,   // #Round121 Â§12
                    CreatedDate = c.CreatedDate ?? nowTR, CreatedBy = c.CreatedBy ?? whoTR,
                    LogLUDateTime = nowTR, LogLUBy = whoTR });
            await db.SaveChangesAsync();
            return Results.Ok(new { r.TranspReqNo, r.DealerCode, r.TransporterCode, cars = vins.Count, status = r.Status, r.CreatedDate, r.ApprovedDate });
        }).RequireAuthorization();


        app.MapGet("/api/transreqs/{no}/cars", async (string no, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim().ToUpperInvariant();
            var r = await db.TransportRequests.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.TranspReqNo == no);
            if (r is null) return Results.NotFound(new { no, error = "KhĂ´ng tĂ¬m tháº¥y yĂªu cáº§u váº­n chuyá»ƒn.", code = "Car_TransportReq_Approve_InvalidTransportReqNo" });
            var cars = await db.TransportReqCars.Where(c => c.OrgId == t.OrgId && c.ReqId == r.Id)
                .Select(c => new { c.Vin, c.DoNo, c.ColorCode, c.StorageCode,
                    c.CarId, c.TransportReqDtlStatus,
                    c.SpecDesc, c.DeliveryStartDate, c.DealerCode, c.EngineNo, c.ModelCode,   // #Round121 Â§12
                    c.CreatedDate, c.CreatedBy,   // Â§12
                    c.LogLUDateTime, c.LogLUBy }).ToListAsync();   // #142 parity
            return Results.Ok(new { r.TranspReqNo, r.DealerCode, r.TransporterCode, r.TransContractNo, r.Status, r.CreatedAt, r.DecidedAt,
                r.CreatedBy, r.ApprovedBy, r.LogLUDateTime, r.LogLUBy,   // #1383 Â§12
                r.CreatedDate, r.ApprovedDate,   // Â§12
                count = cars.Count, cars });
        }).RequireAuthorization();


        app.MapPost("/api/transreqs/{no}/{action}", async (string no, string action, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            // ===== #178 DUYá»†T / Bá» DUYá»†T yĂªu cáº§u váº­n chuyá»ƒn â€” `Sto_TranspReq_Approve_New20181119` =====
            // Nguá»“n: `TERP.BizHTC/DataWH/Biz.HTC.WH.cs:110578` (csproj 272).
            // BÆ¯á»C 3B: hĂ m báº¯t Ä‘áº§u **KHĂC DĂ’NG** giá»¯a hai mĂ¡y (laptop 110578 / mĂ¡y 150 110583) â€” cÄƒn theo Má»C HĂ€M
            //   nhÆ° luáº­t #156, vĂ¹ng 323 dĂ²ng md5 `2965c767` KHá»P. TWIN: WS 32-bit vĂ  64-bit gá»i CĂ™NG báº£n.
            //
            // đŸ”´ Nguá»“n KHĂ”NG cĂ³ hai lá»‡nh riĂªng: má»™t hĂ m, hai ngáº£ qua cá» `strFlagUnapprove`
            //    (`bApprove = (strFlagUnapprove == Flag.Inactive)`), vĂ  ba khĂ¡c biá»‡t mĂ  port cÅ© bá» háº¿t:
            //   1. Tráº¡ng thĂ¡i Ä‘Ă­ch: `bApprove ? TConst.Stage.Approved ("A") : TConst.Stage.**Rejected ("R")**`.
            //      â ï¸ Port cÅ© gĂ¡n **"C"** (Cancel) cho nhĂ¡nh reject â€” SAI MĂƒ; "C" vĂ  "R" lĂ  hai mĂ£ khĂ¡c nhau
            //      trong `TConst.Stage`, vĂ  cá»¥m nĂ y dĂ¹ng "R".
            //   2. đŸ”´ **Guard KHĂC NHAU giá»¯a hai ngáº£** â€” Ä‘Ă¢y lĂ  Ä‘iá»ƒm náº·ng nháº¥t:
            //      Â· duyá»‡t   â‡’ yĂªu cáº§u liĂªn quan pháº£i `in ('P')`;
            //      Â· Bá» DUYá»†T â‡’ cháº¥p nháº­n `in ('A','P')`, kĂ¨m comment nguá»“n *"reject: ÄÆ°á»£c há»§y cĂ¡c YCVT A khi
            //        chÆ°a cĂ³ BBGN"* â‡’ **bá» duyá»‡t Ä‘Æ°á»£c yĂªu cáº§u ÄĂƒ DUYá»†T**. Port cÅ© cháº·n cáº£ hai ngáº£ báº±ng
            //        `Status != "P"` â‡’ yĂªu cáº§u Ä‘Ă£ duyá»‡t **khĂ´ng bao giá» gá»¡ ra Ä‘Æ°á»£c**.
            //   3. Guard riĂªng cá»§a ngáº£ bá» duyá»‡t: Ä‘Ă£ tá»“n táº¡i **BiĂªn báº£n giao nháº­n** (`Sto_DlvMinutes` vá»›i
            //      `FDlvMnStatus in ('P','A')`) thĂ¬ CHáº¶N (`Sto_TranspReq_Approve_InvalidStoDLV`) â€” xe Ä‘Ă£ lĂªn
            //      Ä‘Æ°á»ng thĂ¬ khĂ´ng rĂºt láº¡i lá»‡nh Ä‘Æ°á»£c.
            if (action is not ("approve" or "unapprove")) return Results.BadRequest(new { error = "action = approve|unapprove" });
            no = no.Trim().ToUpperInvariant();
            var r = await db.TransportRequests.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.TranspReqNo == no);
            if (r is null) return Results.NotFound(new { no, error = "KhĂ´ng tĂ¬m tháº¥y yĂªu cáº§u váº­n chuyá»ƒn.", code = "Car_TransportReq_Approve_InvalidTransportReqNo" });

            var bApprove = action == "approve";
            if (bApprove)
            {
                if (r.Status != "P")
                    return Results.BadRequest(new { error = $"YĂªu cáº§u Ä‘ang á»Ÿ '{r.Status}' â€” chá»‰ duyá»‡t khi cĂ²n chá» duyá»‡t (P).", code = "Car_TransportReq_Approve_InvalidTransportReqStatus" });
            }
            else
            {
                // Ngáº£ bá» duyá»‡t cháº¥p nháº­n Cáº¢ "A" láº«n "P".
                if (r.Status is not ("A" or "P"))
                    return Results.BadRequest(new { error = $"YĂªu cáº§u Ä‘ang á»Ÿ '{r.Status}' â€” chá»‰ bá» duyá»‡t khi Ä‘ang chá» duyá»‡t (P) hoáº·c Ä‘Ă£ duyá»‡t (A).", code = "Car_TransportReq_Approve_InvalidTransportReqStatus" });

                // `Sto_TranspReq_Approve_InvalidStoDLV`: Ä‘Ă£ cĂ³ BBGN á»Ÿ tráº¡ng thĂ¡i P/A thĂ¬ khĂ´ng gá»¡ Ä‘Æ°á»£c.
                var vins = await db.TransportReqCars.Where(c => c.OrgId == t.OrgId && c.ReqId == r.Id)
                    .Select(c => c.Vin).ToListAsync();
                var dlv = await db.TranspDlvConfirms.Where(m => m.OrgId == t.OrgId
                        && (m.FDlvMnStatus == "P" || m.FDlvMnStatus == "A")
                        && db.TranspDlvConfirmCars.Any(c => c.OrgId == t.OrgId && c.TranspDlvConfirmId == m.Id && vins.Contains(c.VIN)))
                    .Select(m => m.DlvMinutesNo).FirstOrDefaultAsync();
                if (dlv is not null)
                    return Results.BadRequest(new { error = $"ÄĂ£ tá»“n táº¡i biĂªn báº£n giao nháº­n {dlv} â€” khĂ´ng bá» duyá»‡t Ä‘Æ°á»£c yĂªu cáº§u váº­n chuyá»ƒn.", code = "Sto_TranspReq_Approve_InvalidStoDLV", dlvMinutesNo = dlv });
            }

            var whoTR = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var nowTR = DateTime.Now;
            // `strSRTReqStatus = bApprove ? Approved : Rejected`
            r.Status = bApprove ? "A" : "R";
            r.DecidedAt = nowTR; r.ApprovedBy = whoTR;
            r.LogLUDateTime = nowTR; r.LogLUBy = whoTR;
            foreach (var c in await db.TransportReqCars.Where(c => c.OrgId == t.OrgId && c.ReqId == r.Id).ToListAsync())
            { c.TransportReqDtlStatus = r.Status; c.LogLUDateTime = nowTR; c.LogLUBy = whoTR; }
            await db.SaveChangesAsync();
            return Results.Ok(new { r.TranspReqNo, status = r.Status, unapprove = !bApprove });
        }).RequireAuthorization();


        // ===== PhĂ­ váº­n chuyá»ƒn theo tuyáº¿n (Mst_TranspFee â€” port 1:1 FrmNewTranspFee/FrmMngTranspFee, Phase2) =====
        app.MapGet("/api/transpfees", async (AppDbContext db, ITenantContext t, string? transporter, string? model) =>
        {
            var q = db.TranspFees.Where(f => f.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(transporter)) q = q.Where(f => f.TransporterCode == transporter);
            if (!string.IsNullOrWhiteSpace(model)) q = q.Where(f => f.ModelCode == model);
            var items = await q.OrderBy(f => f.ProvinceCodeFrom).ThenBy(f => f.ProvinceCodeTo).Take(1000).Select(f => new
            {
                f.ProvinceCodeFrom, f.ProvinceCodeTo, f.DistrictCodeFrom, f.DistrictCodeTo, f.TransporterCode, f.ModelCode, f.ValFee, f.ExpectedDays
            }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapPost("/api/transpfees", async (TranspFeeDto dto, AppDbContext db, ITenantContext t) =>
        {
            if (string.IsNullOrWhiteSpace(dto.ProvinceCodeFrom) || string.IsNullOrWhiteSpace(dto.ProvinceCodeTo)
                || string.IsNullOrWhiteSpace(dto.TransporterCode) || string.IsNullOrWhiteSpace(dto.ModelCode))
                return Results.BadRequest(new { error = "Cáº§n tá»‰nh From/To + nhĂ  VC + model." });
            string pf = dto.ProvinceCodeFrom.Trim().ToUpperInvariant(), pt = dto.ProvinceCodeTo.Trim().ToUpperInvariant(),
                   tr = dto.TransporterCode.Trim().ToUpperInvariant(), md = dto.ModelCode.Trim().ToUpperInvariant(),
                   df = (dto.DistrictCodeFrom ?? "").Trim().ToUpperInvariant(), dt2 = (dto.DistrictCodeTo ?? "").Trim().ToUpperInvariant();
            // upsert theo khoĂ¡ tuyáº¿n Ä‘áº§y Ä‘á»§ (tá»‰nh+huyá»‡n From/To + NVC + model)
            var f = await db.TranspFees.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.ProvinceCodeFrom == pf && x.ProvinceCodeTo == pt
                && (x.DistrictCodeFrom ?? "") == df && (x.DistrictCodeTo ?? "") == dt2 && x.TransporterCode == tr && x.ModelCode == md);
            if (f is null) { f = new TranspFee { OrgId = t.OrgId, ProvinceCodeFrom = pf, ProvinceCodeTo = pt, DistrictCodeFrom = df, DistrictCodeTo = dt2, TransporterCode = tr, ModelCode = md }; db.TranspFees.Add(f); }
            f.ValFee = dto.ValFee; f.ExpectedDays = dto.ExpectedDays; f.UpdatedAt = DateTime.Now;
            await db.SaveChangesAsync();
            return Results.Ok(new { f.ProvinceCodeFrom, f.ProvinceCodeTo, f.TransporterCode, f.ModelCode, f.ValFee, f.ExpectedDays });
        }).RequireAuthorization();


        // Táº¡o hĂ ng loáº¡t 1 phiĂªn báº£n CPVT má»›i (port 1:1 FrmNewTranspFee btnApply_Click, Phase2) â€” má»—i láº§n Apply táº¡o 1 lĂ´ TFVCode má»›i, khĂ´ng upsert.
        app.MapPost("/api/transpfees/versions", async (TranspFeeVersionDto dto, AppDbContext db, ITenantContext t) =>
        {
            var rows = (dto.Rows ?? new()).Where(r => !string.IsNullOrWhiteSpace(r.ProvinceCodeFrom) && !string.IsNullOrWhiteSpace(r.ProvinceCodeTo)
                && !string.IsNullOrWhiteSpace(r.TransporterCode) && !string.IsNullOrWhiteSpace(r.ModelCode)).ToList();
            if (rows.Count == 0) return Results.BadRequest(new { error = "KhĂ´ng cĂ³ dá»¯ liá»‡u CPVT." });
            var tfv = "TFV" + DateTime.Now.ToString("yyMMddHHmmss");
            foreach (var r in rows)
                db.TranspFees.Add(new TranspFee
                {
                    OrgId = t.OrgId, TFVCode = tfv, ProvinceCodeFrom = r.ProvinceCodeFrom!.Trim().ToUpperInvariant(), ProvinceCodeTo = r.ProvinceCodeTo!.Trim().ToUpperInvariant(),
                    DistrictCodeFrom = r.DistrictCodeFrom, DistrictCodeTo = r.DistrictCodeTo, TransporterCode = r.TransporterCode!.Trim().ToUpperInvariant(),
                    ModelCode = r.ModelCode!.Trim().ToUpperInvariant(), ValFee = r.ValFee, ExpectedDays = r.ExpectedDays
                });
            await db.SaveChangesAsync();
            return Results.Ok(new { tfvCode = tfv, rows = rows.Count });
        }).RequireAuthorization();


        // ===== đŸ”´ #347 PHIĂN Báº¢N Má»¨C PHáº T CÆ¯á»C + CĂ”NG THá»¨C PHáº T =====
        // Nguá»“n: `BizHTC.Storage.DlvMinutes.cs:3140` (báº£n canonical `.Release.2025`) Ä‘á»c báº£ng
        //   `Mst_TranspPenaltyVer` báº±ng `GetTableContents(â€¦ "top 1 *", "" /*orderBy Rá»–NG*/, "FlagActive","=","1")`
        // đŸ”´ `top 1` **KHĂ”NG cĂ³ ORDER BY** â‡’ náº¿u cĂ³ >1 phiĂªn báº£n Ä‘ang báº­t thĂ¬ láº¥y báº£n nĂ o lĂ  do CSDL quyáº¿t,
        //   khĂ´ng xĂ¡c Ä‘á»‹nh. ÄĂ¢y lĂ  má»™t trong 21 chá»— `top 1` thiáº¿u `order by` Ä‘Ă£ ghi á»Ÿ sá»•. Port giá»¯ nguyĂªn
        //   cĂ¡ch chá»n (báº£n `FlagPenaltyVer = "1"` má»›i nháº¥t theo `UpdatedAt`) nhÆ°ng **bĂ¡o cá» khi cĂ³ nhiá»u báº£n báº­t**.
        //
        // đŸ”´ CĂ”NG THá»¨C PHáº T â€” luá»¹ tiáº¿n, KHĂ”NG pháº£i nhĂ¢n tuyáº¿n tĂ­nh:
        //   `for (int i = iPernantyDays - iExpectedDays; i > 0; i--) dPValSys += dValBased + (i - 1) * dValEx;`
        //   â‡’ vá»›i n = sá»‘ ngĂ y trá»… vÆ°á»£t `ExpectedDays`:  **Î£ = nĂ—ValBased + ValExĂ—nĂ—(nâˆ’1)/2**
        //   NgĂ y trá»… cĂ ng nhiá»u thĂ¬ má»©c pháº¡t Má»–I NGĂ€Y cĂ ng tÄƒng. NhĂ¢n tháº³ng `n Ă— ValBased` lĂ  SAI.
        // â ï¸ Nguá»“n cĂ²n má»™t guard bá»‹ **comment cáº£ khá»‘i**: khi khĂ´ng tĂ¬m tháº¥y dĂ²ng biá»ƒu phĂ­ cho tuyáº¿n/nhĂ  VC
        //   (`dtTranspFee.Rows.Count <= 0`) thĂ¬ láº½ ra nĂ©m `â€¦_InvalidTFVCode`, nhÆ°ng cáº£ `throw` bá»‹ comment
        //   â‡’ **khĂ´ng cĂ³ biá»ƒu phĂ­ thĂ¬ tiá»n pháº¡t = 0 má»™t cĂ¡ch im láº·ng**. Giá»¯ 1:1 vĂ  tráº£ cá» `feeRowFound`.
        //
        // â ï¸ MiniHTC **cá»‘ Ă½ gá»™p** `Mst_TranspPenaltyVer` vĂ o chĂ­nh báº£ng `TranspFee`, Ä‘Ă¡nh dáº¥u báº±ng
        //   `FlagPenaltyVer` (quyáº¿t Ä‘á»‹nh Ä‘Ă£ ghi á»Ÿ chĂº thĂ­ch entity). Thiáº¿t káº¿ cĂ³ sáºµn nhÆ°ng **chÆ°a cĂ³ Ä‘Æ°á»ng ghi**
        //   â‡’ ba cá»™t `ValBased`/`ValEx`/`FlagPenaltyVer` náº±m cháº¿t. Endpoint dÆ°á»›i Ä‘Ă¢y má»Ÿ Ä‘Æ°á»ng ghi Ä‘Ă³.
        app.MapPost("/api/transpfees/penaltyver", async (TranspPenaltyVerDto dto, AppDbContext db, ITenantContext t) =>
        {
            if (dto.ValBased < 0m || dto.ValEx < 0m)
                return Results.BadRequest(new { error = "Má»©c pháº¡t khĂ´ng Ä‘Æ°á»£c Ă¢m.", dto.ValBased, dto.ValEx });

            // Báº­t báº£n má»›i â‡’ táº¯t cĂ¡c báº£n Ä‘ang báº­t (nguá»“n chá»‰ láº¥y báº£n `FlagActive = '1'`).
            var olds = await db.TranspFees.Where(f => f.OrgId == t.OrgId && f.FlagPenaltyVer == "1").ToListAsync();
            foreach (var o in olds) o.FlagPenaltyVer = "0";

            var row = new TranspFee
            {
                OrgId = t.OrgId,
                // DĂ²ng má»©c pháº¡t KHĂ”NG thuá»™c tuyáº¿n nĂ o â€” cĂ¡c khoĂ¡ tuyáº¿n Ä‘á»ƒ rá»—ng, phĂ¢n biá»‡t báº±ng `FlagPenaltyVer`.
                ProvinceCodeFrom = "", ProvinceCodeTo = "", TransporterCode = "", ModelCode = "",
                ValBased = dto.ValBased, ValEx = dto.ValEx, FlagPenaltyVer = "1",
            };
            db.TranspFees.Add(row);
            await db.SaveChangesAsync();
            return Results.Ok(new { row.Id, row.ValBased, row.ValEx, deactivated = olds.Count });
        }).RequireAuthorization();


        // TĂ­nh tiá»n pháº¡t cÆ°á»›c cho n ngĂ y trá»… â€” dĂ¹ng chung cĂ´ng thá»©c luá»¹ tiáº¿n cá»§a nguá»“n.
        app.MapGet("/api/transpfees/penalty", async (AppDbContext db, ITenantContext t, int penaltyDays, int expectedDays) =>
        {
            var active = await db.TranspFees.Where(f => f.OrgId == t.OrgId && f.FlagPenaltyVer == "1")
                .OrderByDescending(f => f.UpdatedAt).AsNoTracking().ToListAsync();
            if (active.Count == 0)
                return Results.BadRequest(new { error = "ChÆ°a khai phiĂªn báº£n má»©c pháº¡t cÆ°á»›c nĂ o Ä‘ang báº­t." });

            var v = active[0];
            var n = penaltyDays - expectedDays;
            decimal total = 0m;
            for (var i = n; i > 0; i--) total += v.ValBased + (i - 1) * v.ValEx;

            return Results.Ok(new
            {
                penaltyDays, expectedDays, daysOver = n < 0 ? 0 : n,
                v.ValBased, v.ValEx, penalty = total,
                // đŸ”´ Nguá»“n dĂ¹ng `top 1` KHĂ”NG `order by` â‡’ nhiá»u báº£n cĂ¹ng báº­t thĂ¬ káº¿t quáº£ KHĂ”NG xĂ¡c Ä‘á»‹nh.
                activeVersions = active.Count,
                ambiguousVersion = active.Count > 1,
                formulaNote = "Luá»¹ tiáº¿n: Î£ = nĂ—ValBased + ValExĂ—nĂ—(nâˆ’1)/2 â€” KHĂ”NG pháº£i nĂ—ValBased.",
            });
        }).RequireAuthorization();


        // Danh sĂ¡ch phiĂªn báº£n CPVT (port 1:1 FrmMngTranspFeeHist btnSearch_Click)
        app.MapGet("/api/transpfees/versions", async (AppDbContext db, ITenantContext t) =>
        {
            var items = await db.TranspFees.Where(f => f.OrgId == t.OrgId && f.TFVCode != null)
                .GroupBy(f => f.TFVCode)
                .Select(g => new { tfvCode = g.Key, rows = g.Count(), updatedAt = g.Max(x => x.UpdatedAt) })
                .OrderByDescending(g => g.updatedAt).Take(200).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        // XĂ³a hĂ ng loáº¡t phiĂªn báº£n CPVT (port 1:1 FrmMngTranspFeeHist btnDeleteDetail_Click / DeleteTranspFeeVerList)
        app.MapPost("/api/transpfees/versions/delete-batch", async (TranspFeeVerDeleteDto dto, AppDbContext db, ITenantContext t) =>
        {
            var codes = (dto.TFVCodes ?? new()).Where(c => !string.IsNullOrWhiteSpace(c)).ToList();
            if (codes.Count == 0) return Results.BadRequest(new { error = "HĂ£y chá»n PhiĂªn báº£n CPVT" });
            // đŸ”´ #B191 VĂ HAI GUARD cá»§a `Mst_TranspFeeVerDel_New20181119` (`Biz.HTC.WH.cs:100952`,
            //   3B `100952,101242`, cÄƒn theo tĂªn khá»›p cáº£ 2 mĂ¡y). Báº£n port trÆ°á»›c **xoĂ¡ tháº³ng, khĂ´ng guard**:
            //   (1) `â€¦_Del_DlvExist`   â€” phiĂªn báº£n **Ä‘Ă£ Ä‘Æ°á»£c dĂ¹ng** trong biĂªn báº£n giao xe
            //       (`INNER JOIN Sto_DlvMinutes sdm`) â‡’ **KHĂ”NG cho xoĂ¡** (giá»¯ toĂ n váº¹n chá»©ng tá»« Ä‘Ă£ phĂ¡t sinh);
            //   (2) `â€¦_Del_FlagActive` â€” phiĂªn báº£n **Ä‘ang hiá»‡u lá»±c** (`mtfv.FlagActive = '1'`) â‡’ **KHĂ”NG cho xoĂ¡**.
            //   Chá»‰ khi qua cáº£ hai, nguá»“n má»›i `delete Mst_TranspFeeHist` rá»“i `delete Mst_TranspFeeVer`
            //   (**chá»‰ khi khĂ´ng cĂ²n `Mst_TranspFee` tÆ°Æ¡ng á»©ng** â€” chĂº thĂ­ch nguá»“n ghi rĂµ).
            var vers = await db.TranspFeeVers
                .Where(v => v.OrgId == t.OrgId && codes.Contains(v.TFVCode)).AsNoTracking().ToListAsync();
            var activeVers = vers.Where(v => v.FlagActive == "1").Select(v => v.TFVCode).ToList();
            if (activeVers.Count > 0)
                return Results.BadRequest(new
                {
                    error = "Mst_TranspFeeVer_Del_FlagActive",
                    check = new { TFVCode = activeVers },
                    note = "Phien ban DANG HIEU LUC (FlagActive = '1') KHONG duoc xoa."
                });
            var usedInDlv = await db.TranspDlvConfirms
                .Where(d => d.OrgId == t.OrgId && d.TFVCode != null && codes.Contains(d.TFVCode))
                .Select(d => d.TFVCode!)
                .Distinct().ToListAsync();
            if (usedInDlv.Count > 0)
                return Results.BadRequest(new
                {
                    error = "Mst_TranspFeeVer_Del_DlvExist",
                    check = new { TFVCode = usedInDlv },
                    note = "PhiĂªn báº£n CPVT Ä‘Ă£ Ä‘Æ°á»£c dĂ¹ng trong BiĂªn báº£n giao nháº­n xe, khĂ´ng Ä‘Æ°á»£c xoĂ¡."
                });

            var rows = db.TranspFees.Where(f => f.OrgId == t.OrgId && f.TFVCode != null && codes.Contains(f.TFVCode));
            var deletedRows = await rows.CountAsync();
            db.TranspFees.RemoveRange(rows);
            await db.SaveChangesAsync();
            return Results.Ok(new { deletedVersions = codes.Count, deletedRows, dlvGuardNotChecked = false, guardNote = "Nguá»“n cĂ³ HAI guard trÆ°á»›c khi xoĂ¡: (1) _Del_DlvExist - phiĂªn báº£n ÄĂƒ ÄÆ¯á»¢C DĂ™NG trong biĂªn báº£n giao xe (TranspDlvConfirm.TFVCode) thĂ¬ KHĂ”NG cho xoĂ¡; (2) _Del_FlagActive - phiĂªn báº£n ÄANG HIá»†U Lá»°C thĂ¬ KHĂ”NG cho xoĂ¡. ÄĂ£ vĂ¡ Ä‘á»§ cáº£ hai guard." });
        }).RequireAuthorization();


        // ===== #B90 Lá»CH Sá»¬ PHIĂN Báº¢N CHI PHĂ Váº¬N CHUYá»‚N â€” `Mst_TranspFeeVerGet_Hist_New20181115` =====
        // Trace LIVE: WS `:39282` â†’ **`_biz.Mst_TranspFeeVerGet_Hist_New20181115`**
        //   (`BizHTC.MasterData.cs:2257`). â ï¸ Sinh Ä‘Ă´i gáº§n ká»: `Mst_TranspFeeVerGet_New20181115` (WS `:39187`)
        //   lĂ  hĂ m **KHĂC** â€” Ä‘á»c báº£ng ÄANG hiá»‡u lá»±c; hĂ m nĂ y Ä‘á»c **Lá»CH Sá»¬**.
        //   3B Ä‘o tháº­t, **khá»›p cáº£ 2 mĂ¡y**: start=2257 md5 `fe1c586bc61f2994d987f3bfcc64728f`.
        // đŸ”´ **NGUá»’N CĂ“ BA Báº¢NG, PORT CÅ¨ Gá»˜P CĂ’N Má»˜T**:
        //      `Mst_TranspFeeVer`  â€” **Ä‘áº§u** phiĂªn báº£n (ngĂ y táº¡o, cá» hiá»‡u lá»±c)
        //      `Mst_TranspFee`     â€” báº£ng **ÄANG** hiá»‡u lá»±c
        //      `Mst_TranspFeeHist` â€” **áº¢NH CHá»¤P** dĂ²ng phĂ­ cá»§a tá»«ng phiĂªn báº£n
        //    Port cÅ© chá»‰ gáº¯n `TFVCode` lĂªn `TranspFee` â‡’ **khĂ´ng cĂ³ Ä‘áº§u phiĂªn báº£n** vĂ  **khĂ´ng cĂ³ áº£nh chá»¥p**.
        //    â‡’ Xem láº¡i má»™t phiĂªn báº£n cÅ© sáº½ ra **sá»‘ HIá»†N Táº I**, khĂ´ng pháº£i sá»‘ cá»§a lĂºc Ä‘Ă³. ÄĂ£ thĂªm 2 entity Â§12.
        // đŸ”´ **HĂ m nĂ y Ä‘á»c `Mst_TranspFeeHist`, KHĂ”NG Ä‘á»c `Mst_TranspFee`** â€” Ä‘Ă³ lĂ  toĂ n bá»™ lĂ½ do nĂ³ tá»“n táº¡i.
        // đŸ”´ **Bá»N `INNER JOIN` danh má»¥c Ä‘á»‹a lĂ½** (`Mst_Province` Ă—2 + `Mst_District` Ă—2, cáº£ Ä‘áº§u ÄI vĂ  Äáº¾N):
        //    dĂ²ng cĂ³ tá»‰nh/huyá»‡n **khĂ´ng tra Ä‘Æ°á»£c trong danh má»¥c sáº½ Bá» LOáº I khá»i káº¿t quáº£** â€” **khĂ´ng** hiá»‡n ra
        //    vá»›i Ă´ trá»‘ng. Port Ä‘áº¿m `droppedNoGeo` Ä‘á»ƒ Ä‘o Ä‘Æ°á»£c pháº§n bá»‹ máº¥t.
        // đŸ”´ **`strIsGetDetail` quyáº¿t Ä‘á»‹nh cĂ³ tráº£ Báº¢NG CHI TIáº¾T hay khĂ´ng**: máº·c Ä‘á»‹nh
        //    `zzzzClauseSelect_Mst_TranspFee_Hist = "-- Nothing."`; chá»‰ khi cá» = `Flag.Active` má»›i ná»‘i cĂ¢u
        //    select dĂ²ng chi tiáº¿t (kĂ¨m `ProvinceNameFrom`â€¦ láº¥y tá»« join). â‡’ **khĂ´ng pháº£i "áº©n cá»™t"** mĂ  lĂ 
        //    **khĂ´ng cháº¡y háº³n cĂ¢u truy váº¥n thá»© ba**.
        // đŸ”´ **Lá»– Há»”NG RBAC â€” biáº¿n thá»ƒ 2 (khai mĂ  KHĂ”NG dĂ¹ng), ca thá»© 10**: nguá»“n bind
        //    `alParamsCoupleSql.AddRange(new object[] { "@strBUPatternOfUser", drAbilityOfUser["BUPattern"] });`
        //    (`:2342`) nhÆ°ng **`@strBUPatternOfUser` KHĂ”NG xuáº¥t hiá»‡n láº§n nĂ o trong cĂ¢u SQL** (Ä‘Ă£ Ä‘áº¿m: Ä‘Ăºng 1
        //    láº§n trong cáº£ hĂ m, chĂ­nh lĂ  dĂ²ng bind). â‡’ **pháº¡m vi BU vĂ´ hiá»‡u**. CĂ¹ng khuĂ´n
        //    #B46/#B47/#B50/#B52/#B53. Port tráº£ `outOfScopeCount` + cá» `enforceBuScope`, **khĂ´ng tá»± bá»‹t**.
        app.MapGet("/api/transpfees/versions/history", async (
            AppDbContext db, ITenantContext t,
            string? tfvCode, string? flagActive, DateTime? createdFrom, DateTime? createdTo,
            string? provinceCodeFrom, string? provinceCodeTo, string? transporterCode, string? modelCode,
            string? isGetDetail, string? buPattern, string? enforceBuScope) =>
        {
            var wantDetail = (isGetDetail ?? "").Trim() == "1";
            var pattern = string.IsNullOrWhiteSpace(buPattern) ? null : buPattern.Trim().TrimEnd('%').ToUpperInvariant();

            // `#tbl_Mst_TranspFeeVer_Filter` â€” lá»c TFVCode qua báº£ng Lá»CH Sá»¬ (khĂ´ng pháº£i báº£ng hiá»‡n hĂ nh).
            var hist = await db.TranspFeeHists.Where(h => h.OrgId == t.OrgId).AsNoTracking().ToListAsync();

            // Bá»N inner join danh má»¥c Ä‘á»‹a lĂ½: thiáº¿u má»™t mĂ£ lĂ  LOáº I dĂ²ng.
            var provinces = (await db.MstProvinces.Where(m => m.OrgId == t.OrgId) /* #325 nguá»“n duy nháº¥t tá»‰nh */
                .Select(m => new { Code = m.ProvinceCode, Name = m.ProvinceName ?? "" }).ToListAsync());
            var provName = provinces.GroupBy(p => p.Code).ToDictionary(g => g.Key!, g => g.First().Name);
            var districts = (await db.MstDistricts.Where(m => m.OrgId == t.OrgId) /* #325 nguá»“n duy nháº¥t huyá»‡n */
                .Select(m => new { Code = m.DistrictCode, Name = m.DistrictName ?? "" }).ToListAsync());
            var distName = districts.GroupBy(d => d.Code).ToDictionary(g => g.Key!, g => g.First().Name);

            var beforeGeo = hist.Count;
            hist = hist.Where(h =>
                provName.ContainsKey(h.ProvinceCodeFrom) && provName.ContainsKey(h.ProvinceCodeTo)
                && h.DistrictCodeFrom != null && distName.ContainsKey(h.DistrictCodeFrom)
                && h.DistrictCodeTo != null && distName.ContainsKey(h.DistrictCodeTo)).ToList();
            var droppedNoGeo = beforeGeo - hist.Count;

            if (!string.IsNullOrWhiteSpace(tfvCode)) hist = hist.Where(h => h.TFVCode == tfvCode.Trim()).ToList();
            if (!string.IsNullOrWhiteSpace(provinceCodeFrom)) hist = hist.Where(h => h.ProvinceCodeFrom == provinceCodeFrom.Trim().ToUpperInvariant()).ToList();
            if (!string.IsNullOrWhiteSpace(provinceCodeTo)) hist = hist.Where(h => h.ProvinceCodeTo == provinceCodeTo.Trim().ToUpperInvariant()).ToList();
            if (!string.IsNullOrWhiteSpace(transporterCode)) hist = hist.Where(h => h.TransporterCode == transporterCode.Trim().ToUpperInvariant()).ToList();
            if (!string.IsNullOrWhiteSpace(modelCode)) hist = hist.Where(h => h.ModelCode == modelCode.Trim().ToUpperInvariant()).ToList();

            var tfvCodes = hist.Select(h => h.TFVCode).Distinct().ToList();
            var vers = await db.TranspFeeVers
                .Where(v => v.OrgId == t.OrgId && tfvCodes.Contains(v.TFVCode)).AsNoTracking().ToListAsync();
            if (!string.IsNullOrWhiteSpace(flagActive)) vers = vers.Where(v => v.FlagActive == flagActive.Trim()).ToList();
            if (createdFrom is not null) vers = vers.Where(v => v.CreatedDate >= createdFrom).ToList();
            if (createdTo is not null) vers = vers.Where(v => v.CreatedDate <= createdTo).ToList();
            var keep = vers.Select(v => v.TFVCode).ToHashSet();
            hist = hist.Where(h => keep.Contains(h.TFVCode)).ToList();

            // Pháº¡m vi BU: nguá»“n bind mĂ  KHĂ”NG dĂ¹ng â‡’ chá»‰ Ä‘o, chá»‰ lá»c khi báº­t cá».
            var transporters = await db.Dealers.Where(d => d.OrgId == t.OrgId)
                .Select(d => new { d.DealerCode, d.BUCode }).ToListAsync();
            bool InScope(string? code)
            {
                if (pattern is null) return true;
                var d = transporters.FirstOrDefault(x => x.DealerCode == code);
                return d is not null && (d.BUCode ?? "").ToUpperInvariant().StartsWith(pattern);
            }
            var outOfScopeCount = hist.Count(h => !InScope(h.TransporterCode));
            if (enforceBuScope == "1") hist = hist.Where(h => InScope(h.TransporterCode)).ToList();

            var versions = vers.Where(v => hist.Any(h => h.TFVCode == v.TFVCode))
                .OrderByDescending(v => v.CreatedDate).Select(v => new
                {
                    mtfvTFVCode = v.TFVCode, mtfvCreatedDate = v.CreatedDate, mtfvCreatedBy = v.CreatedBy,
                    mtfvFlagActive = v.FlagActive, mtfvRemark = v.Remark,
                    lineCount = hist.Count(h => h.TFVCode == v.TFVCode)
                }).ToList();

            object? detail = null;
            if (wantDetail)
                detail = hist.OrderBy(h => h.TFVCode, StringComparer.Ordinal)
                    .ThenBy(h => h.ProvinceCodeFrom, StringComparer.Ordinal).Select(h => new
                    {
                        mtfhTFVCode = h.TFVCode,
                        mtfhProvinceCodeFrom = h.ProvinceCodeFrom, ProvinceNameFrom = provName[h.ProvinceCodeFrom],
                        mtfhProvinceCodeTo = h.ProvinceCodeTo, ProvinceNameTo = provName[h.ProvinceCodeTo],
                        mtfhDistrictCodeFrom = h.DistrictCodeFrom, DistrictNameFrom = distName[h.DistrictCodeFrom!],
                        mtfhDistrictCodeTo = h.DistrictCodeTo, DistrictNameTo = distName[h.DistrictCodeTo!],
                        mtfhTransporterCode = h.TransporterCode, mtfhModelCode = h.ModelCode,
                        mtfhValFee = h.ValFee, mtfhExpectedDays = h.ExpectedDays, mtfhCreatedDate = h.CreatedDate
                    }).ToList();

            return Results.Ok(new
            {
                versionCount = versions.Count, versions,
                isGetDetail = wantDetail, detail,
                droppedNoGeo, outOfScopeCount, buScopeEnforced = enforceBuScope == "1",
                threeTablesNote = "NGUON CO BA BANG, PORT CU GOP CON MOT: Mst_TranspFeeVer (dau phien ban) + Mst_TranspFee (dang hieu luc) + Mst_TranspFeeHist (ANH CHUP dong phi cua tung phien ban). Port cu chi gan TFVCode len TranspFee => khong co dau phien ban va khong co anh chup => xem lai mot phien ban cu se ra SO HIEN TAI, khong phai so cua luc do.",
                readsHistNote = "Ham nay doc Mst_TranspFeeHist, KHONG doc Mst_TranspFee - do la toan bo ly do no ton tai. Sinh doi gan ke Mst_TranspFeeVerGet_New20181115 (WS :39187) moi la ban doc bang DANG hieu luc.",
                geoJoinNote = "BON INNER JOIN danh muc dia ly (Mst_Province x2 + Mst_District x2, ca dau DI va DEN): dong co tinh/huyen KHONG tra duoc trong danh muc se BI LOAI khoi ket qua - KHONG hien ra voi o trong. Da dem o droppedNoGeo.",
                isGetDetailNote = "strIsGetDetail quyet dinh CO CHAY cau truy van thu ba hay khong: mac dinh zzzzClauseSelect_Mst_TranspFee_Hist = '-- Nothing.'; chi khi co = Flag.Active moi noi cau select dong chi tiet (kem ProvinceNameFrom... lay tu join). KHONG phai 'an cot' ma la khong chay han cau truy van.",
                rbacHole = "LO HONG RBAC - bien the 2 (khai ma KHONG dung), ca thu 10: nguon bind '@strBUPatternOfUser' = drAbilityOfUser['BUPattern'] (:2342) nhung @strBUPatternOfUser KHONG xuat hien lan nao trong cau SQL (dem duoc dung 1 lan trong ca ham, chinh la dong bind) => PHAM VI BU VO HIEU. Cung khuon #B46/#B47/#B50/#B52/#B53. Port tra outOfScopeCount + co enforceBuScope; KHONG tu bit."
            });
        }).RequireAuthorization();


        // ===== #B91 TRA NGĂ€Y Háº N THANH TOĂN Cá»ŒC â€” `Mst_Calendar_GetForDepositDuty_New20181115` =====
        // Trace LIVE: WS `:1513` â†’ `_biz.Mst_Calendar_GetForDepositDuty_New20181115`
        //   (`BizHTC.MasterData.cs:1366`). 3B Ä‘o tháº­t, **khá»›p cáº£ 2 mĂ¡y**: start=1366 md5
        //   `cd698e82176516841d4757ae96660c5d`.
        // đŸ”´ **ÄĂ¢y chĂ­nh lĂ  máº£nh cĂ²n thiáº¿u cá»§a #B77**: hĂ m dĂ¹ng **cĂ¹ng khuĂ´n**
        //    `mySql_GetClauseSelect_Mst_Calendar_GetForDayT()` (`BizHTC.Common.cs:1682`) vĂ  **cĂ¹ng tham sá»‘
        //    há»‡ thá»‘ng** `TConst.HTCParamCode.Calendar_DepositDuty_DayT`, nhÆ°ng á»Ÿ Ä‘Ă¢y chá»‰ **TRA Cá»¨U** â€”
        //    khĂ´ng ghi gĂ¬. DĂ¹ng Ä‘á»ƒ xem trÆ°á»›c ngĂ y háº¡n trÆ°á»›c khi cháº¡y `Ord_SalesOrder_Update_Calc` (#B77).
        // đŸ”´ Nháº¯c láº¡i quy táº¯c "ngĂ y thá»© T" (`C0-â€¦quinquagesimusseptimus`): Ä‘Ă¡nh sá»‘ **liĂªn tiáº¿p cĂ¡c NGĂ€Y LĂ€M
        //    VIá»†C** (`CalendarType='WorkingDay'` âˆ§ **`StatusValue = 0`** âˆ§ `Date >= @strMCALDate_From`) báº±ng
        //    `identity(bigint,0,1) MyIdxSeq`, rá»“i self-join `MyIdxSeq + @nDayT` â‡’ **nháº£y T Vá» TRĂ**, khĂ´ng
        //    pháº£i cá»™ng T ngĂ y lá»‹ch. Tráº£ nguyĂªn báº£ng `#tbl_Mst_Calendar_DayT` (má»—i ngĂ y lĂ m viá»‡c má»™t dĂ²ng,
        //    kĂ¨m ngĂ y-thá»©-T tÆ°Æ¡ng á»©ng), **khĂ´ng** pháº£i má»™t giĂ¡ trá»‹ Ä‘Æ¡n láº».
        // đŸ”´ **Lá»– Há»”NG RBAC â€” biáº¿n thá»ƒ 2, ca thá»© 11**: `@strBUPatternOfUser` Ä‘Æ°á»£c bind (`:1388`) nhÆ°ng
        //    **Ä‘áº¿m Ä‘Æ°á»£c Ä‘Ăºng 1 láº§n trong cáº£ hĂ m** â€” chĂ­nh lĂ  dĂ²ng bind; cĂ¢u SQL lá»‹ch **khĂ´ng dĂ¹ng Ä‘áº¿n**.
        //    á» Ä‘Ă¢y tĂ¡c háº¡i tháº¥p (lá»‹ch lĂ m viá»‡c lĂ  dá»¯ liá»‡u chung), nhÆ°ng váº«n ghi vĂ o há»“ sÆ¡ Ä‘á»ƒ **Ä‘á»§ máº«u**.
        // đŸ“Œ Ná»¢ (giá»‘ng #B77): tham sá»‘ `Calendar_DepositDuty_DayT` náº±m á»Ÿ báº£ng tham sá»‘ há»‡ thá»‘ng
        //    (`myUtils_GetParamsRaw`) **chÆ°a cĂ³ trong MiniHTC** â‡’ **KHĂ”NG Ä‘oĂ¡n**, nháº­n qua query `dayT`;
        //    thiáº¿u â‡’ tráº£ `Mst_Calendar_GetForDepositDuty_ParamNotSet`.
        app.MapGet("/api/calendars/deposit-duty", async (
            AppDbContext db, ITenantContext t, DateTime? fromDate, int? dayT) =>
        {
            if (fromDate is null)
                return Results.BadRequest(new { error = "Mst_Calendar_GetForDepositDuty_InvalidDateFrom" });
            if (dayT is null)
                return Results.BadRequest(new
                {
                    error = "Mst_Calendar_GetForDepositDuty_ParamNotSet",
                    missing = "Calendar_DepositDuty_DayT",
                    note = "Tham so nay nam o bang tham so he thong (myUtils_GetParamsRaw) chua co trong MiniHTC. KHONG doan gia tri - phai truyen vao (giong no cua #B77)."
                });

            var from = fromDate.Value.Date;
            // `CalendarType = 'WorkingDay'` AND `StatusValue = 0` (0 = NGĂ€Y LĂ€M VIá»†C) AND `Date >= @from`.
            var workDays = await db.MstCalendars
                .Where(c => c.OrgId == t.OrgId && c.CalendarType == "WorkingDay" && c.StatusValue == "0" && c.Date >= from)
                .OrderBy(c => c.Date).Select(c => c.Date).ToListAsync();

            // `identity(bigint, 0, 1) MyIdxSeq` rá»“i `left join â€¦ on t.MyIdxSeq + @nDayT = t1.MyIdxSeq`.
            var items = workDays.Select((d, i) => new
            {
                myIdxSeq = i,
                mcalDate = d,
                myIdxSeqDayT = (i + dayT.Value) < workDays.Count ? (int?)(i + dayT.Value) : null,
                dateDayT = (i + dayT.Value) < workDays.Count ? (DateTime?)workDays[i + dayT.Value] : null
            }).ToList();

            return Results.Ok(new
            {
                fromDate = from, dayT,
                workingDayCount = workDays.Count,
                count = items.Count, items,
                dayTRule = "'Ngay thu T' la NGAY LAM VIEC THU T, KHONG phai cong T ngay lich: danh so lien tiep cac ngay da loc (CalendarType='WorkingDay' AND StatusValue=0 AND Date >= @strMCALDate_From) bang identity(bigint,0,1) MyIdxSeq roi self-join 'MyIdxSeq + @nDayT' de NHAY T VI TRI. Xem luat C0-...quinquagesimusseptimus.",
                statusValueNote = "StatusValue = 0 NGHIA LA NGAY LAM VIEC (0 = khong nghi). Hieu nguoc dau la lech toan bo moc han.",
                shapeNote = "Nguon tra NGUYEN bang #tbl_Mst_Calendar_DayT - moi ngay lam viec mot dong kem ngay-thu-T tuong ung - KHONG phai mot gia tri don le. Dong co dateDayT = null la ngay ma lich chua khai bao du xa.",
                relatedNote = "Day chinh la manh con thieu cua #B77 (Ord_SalesOrder_Update_Calc): CUNG khuon mySql_GetClauseSelect_Mst_Calendar_GetForDayT (BizHTC.Common.cs:1682) va CUNG tham so Calendar_DepositDuty_DayT, nhung o day chi TRA CUU - khong ghi gi.",
                rbacHole = "LO HONG RBAC - bien the 2 (khai ma khong dung), ca thu 11: @strBUPatternOfUser duoc bind (:1388) nhung dem duoc dung 1 lan trong ca ham - chinh la dong bind; cau SQL lich KHONG dung den. Tac hai thap (lich lam viec la du lieu chung) nhung van ghi de DU MAU.",
                paramDebt = "NO giong #B77: Calendar_DepositDuty_DayT o bang tham so he thong chua co trong MiniHTC => nhan qua query dayT."
            });
        }).RequireAuthorization();


        // ===== BiĂªn báº£n váº­n chuyá»ƒn / giao nháº­n (TransportMinutes â€” port 1:1 FrmNewTransportMinutes/FrmMngTransportMinutes) =====
        app.MapGet("/api/transminutes", async (AppDbContext db, ITenantContext t, string? status, string? dealer) =>
        {
            var q = db.TransportMinutes.Where(m => m.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(status)) q = q.Where(m => m.Status == status);
            if (!string.IsNullOrWhiteSpace(dealer)) q = q.Where(m => m.DealerCode == dealer);
            var items = await q.OrderByDescending(m => m.Id).Take(500).Select(m => new
            {
                m.TransportMinutesNo, m.DealerCode, m.TransporterCode, m.Status, m.CreatedAt, m.DecidedAt,
                m.FlagCreateAuto,
                // #142 parity Car_TransportMinutes: hai trá»¥c cĂ²n láº¡i + má»i má»‘c duyá»‡t.
                m.DLTransportMinutesStatus, m.HTCTransportMinutesStatus, m.TransportMinutesDate, m.FilePath,
                m.DLCreatedDateTime, m.DLCreatedBy, m.DLApprDateTime, m.DLApprBy,
                m.HTCAppr1DateTime, m.HTCAppr1By, m.HTCAppr2DateTime, m.HTCAppr2By,
                m.HTCCancelDateTime, m.HTCCancelBy, m.LogLUDateTime, m.LogLUBy,
                m.ApprovedDate,   // #Round119 Â§12
                m.TransportMinutesExpectedDate, m.CreatedDate, m.CreatedBy,   // Â§12
                cars = db.TransportMinutesCars.Count(c => c.OrgId == t.OrgId && c.MinutesId == m.Id)
            }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapPost("/api/transminutes", async (TransMinDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            if (string.IsNullOrWhiteSpace(dto.DealerCode) || string.IsNullOrWhiteSpace(dto.TransporterCode))
                return Results.BadRequest(new { error = "Car_TransportMinutes_Create_CheckInputMaster" });
            var vins = (dto.Cars ?? new List<TransMinCarDto>()).Where(c => !string.IsNullOrWhiteSpace(c.Vin)).ToList();
            if (vins.Count == 0) return Results.BadRequest(new { error = "Car_TransportMinutes_Create_TableBlank" });
            var dupe = vins.GroupBy(c => c.Vin.Trim().ToUpperInvariant()).FirstOrDefault(g => g.Count() > 1);
            if (dupe != null) return Results.BadRequest(new { error = "Car_TransportMinutes_Create_CheckInputDetail", key = dupe.Key });
            var no = "TM" + DateTime.Now.ToString("yyMMddHHmmss");
            var whoTM = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system"; var nowTM = DateTime.Now;
            // #142 parity: nguá»“n táº¡o biĂªn báº£n á»Ÿ Cáº¢ BA trá»¥c = "P" vĂ  ghi cáº·p DLCreated*.
            var m = new TransportMinutes { OrgId = t.OrgId, TransportMinutesNo = no, DealerCode = dto.DealerCode.Trim().ToUpperInvariant(),
                TransporterCode = dto.TransporterCode.Trim().ToUpperInvariant(),
                Status = "P", DLTransportMinutesStatus = "P", HTCTransportMinutesStatus = "P",
                TransportMinutesDate = dto.TransportMinutesDate ?? nowTM,
                DLCreatedDateTime = nowTM, DLCreatedBy = whoTM, LogLUDateTime = nowTM, LogLUBy = whoTM,
                ApprovedDate = dto.ApprovedDate,
                TransportMinutesExpectedDate = dto.TransportMinutesExpectedDate,
                CreatedDate = dto.CreatedDate ?? nowTM, CreatedBy = dto.CreatedBy ?? whoTM };
            db.TransportMinutes.Add(m); await db.SaveChangesAsync();
            foreach (var c in vins)
                db.TransportMinutesCars.Add(new TransportMinutesCar { OrgId = t.OrgId, MinutesId = m.Id, Vin = c.Vin.Trim().ToUpperInvariant(), DoNo = c.DoNo, ColorCode = c.ColorCode, EngineNo = c.EngineNo,
                    DtlStatus = "P", CarId = c.CarId, LogLUDateTime = nowTM, LogLUBy = whoTM, TransportReqNo = c.TransportReqNo,
                    CreatedDate = c.CreatedDate ?? nowTM, CreatedBy = c.CreatedBy ?? whoTM });
            await db.SaveChangesAsync();
            return Results.Ok(new { m.TransportMinutesNo, m.DealerCode, m.TransporterCode, cars = vins.Count, status = m.Status, m.FlagCreateAuto, m.ApprovedDate, m.TransportMinutesExpectedDate, m.CreatedDate, m.CreatedBy });
        }).RequireAuthorization();


        app.MapGet("/api/transminutes/{no}/cars", async (string no, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim().ToUpperInvariant();
            var m = await db.TransportMinutes.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.TransportMinutesNo == no);
            if (m is null) return Results.NotFound(new { error = "Car_TransportMinutes_CheckDB_TransportMinutesNoNotFound", no });
            var cars = await db.TransportMinutesCars.Where(c => c.OrgId == t.OrgId && c.MinutesId == m.Id)
                .Select(c => new { c.Vin, c.DoNo, c.ColorCode, c.EngineNo, c.DtlStatus,
                    c.CarId, c.CancelDateTime, c.CancelBy, c.LogLUDateTime, c.LogLUBy, c.TransportReqNo,
                    c.CreatedDate, c.CreatedBy }).ToListAsync();   // Â§12
            return Results.Ok(new { m.TransportMinutesNo, m.DealerCode, m.TransporterCode, m.Status, m.CreatedAt, m.DecidedAt,
                m.FlagCreateAuto,
                m.DLTransportMinutesStatus, m.HTCTransportMinutesStatus, m.TransportMinutesDate, m.FilePath,
                m.DLCreatedDateTime, m.DLCreatedBy, m.DLApprDateTime, m.DLApprBy,
                m.HTCAppr1DateTime, m.HTCAppr1By, m.HTCAppr2DateTime, m.HTCAppr2By,
                m.HTCCancelDateTime, m.HTCCancelBy, m.LogLUDateTime, m.LogLUBy,   // #1381 Â§12
                m.ApprovedDate,   // #Round119 Â§12
                m.TransportMinutesExpectedDate, m.CreatedDate, m.CreatedBy,   // Â§12
                count = cars.Count, cars });
        }).RequireAuthorization();


        // đŸ”´ #142 parity â€” CHUá»–I DUYá»†T THáº¬T cá»§a biĂªn báº£n váº­n chuyá»ƒn, BA TRá»¤C (Biz.HTC.WH.cs, csproj 272):
        //    Táº¡o            : DL="P", HTC="P", Tá»•ng="P"
        //    dl-appr        : cáº§n DL=P , HTC=P , Tá»•ng=P  â†’ DL="A"           (Car_TransportMinutes_DLApprX:56071)
        //    htc-appr1      : cáº§n DL=A , HTC=P , Tá»•ng=P  â†’ HTC="A1"         (â€¦_HTCAppr1X:56226)
        //    htc-appr2      : cáº§n DL=A , HTC=A1, Tá»•ng=P  â†’ HTC="A2" + Tá»•ng="A"  (â€¦_HTCAppr2X:56374)
        //    htc-appr-special: nguá»“n Gá»˜P DLApprX + HTCAppr1X trong má»™t lá»‡nh â€” HTC lĂ m thay bÆ°á»›c Ä‘áº¡i lĂ½
        //                      (Car_TransportMinutes_HTCAprrSpecial_New20190122:57193)
        //    htc-cancel     : â†’ HTC="C" + Tá»•ng="C"       (â€¦_HTCCancelX:56696)
        //    Endpoint cÅ© (approve/reject, má»™t trá»¥c, tá»« vá»±ng "Pending"/"Approved") Ä‘Ă£ Ä‘Æ°á»£c THAY háº³n.
        app.MapPost("/api/transminutes/{no}/{action}", async (string no, string action, TmActionDto? dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            no = no.Trim().ToUpperInvariant();
            var m = await db.TransportMinutes.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.TransportMinutesNo == no);
            if (m is null) return Results.NotFound(new { error = "Car_TransportMinutes_CheckDB_TransportMinutesNoNotFound", no });
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system"; var now = DateTime.Now;
            string? Need(string dl, string htc, string all) =>
                m.DLTransportMinutesStatus != dl ? $"Trá»¥c Ä‘áº¡i lĂ½ pháº£i lĂ  \"{dl}\" (Ä‘ang \"{m.DLTransportMinutesStatus}\")."
                : m.HTCTransportMinutesStatus != htc ? $"Trá»¥c HTC pháº£i lĂ  \"{htc}\" (Ä‘ang \"{m.HTCTransportMinutesStatus}\")."
                : m.Status != all ? $"Trá»¥c tá»•ng pháº£i lĂ  \"{all}\" (Ä‘ang \"{m.Status}\")." : null;
            string? err;
            switch (action)
            {
                case "dl-appr":
                    err = Need("P", "P", "P"); if (err is not null) return Results.BadRequest(new { error = "Car_TransportMinutes_CheckDB_InvalidDLTransportMinutesStatusNotMatch", detail = err });
                    m.DLTransportMinutesStatus = "A"; m.DLApprDateTime = now; m.DLApprBy = who;
                    break;
                case "htc-appr1":
                    err = Need("A", "P", "P"); if (err is not null) return Results.BadRequest(new { error = "Car_TransportMinutes_CheckDB_InvalidHTCTransportMinutesStatusNotMatch", detail = err });
                    m.HTCTransportMinutesStatus = "A1"; m.HTCAppr1DateTime = now; m.HTCAppr1By = who;
                    break;
                case "htc-appr2":
                    err = Need("A", "A1", "P"); if (err is not null) return Results.BadRequest(new { error = "Car_TransportMinutes_CheckDB_InvalidHTCTransportMinutesStatusNotMatch", detail = err });
                    m.HTCTransportMinutesStatus = "A2"; m.HTCAppr2DateTime = now; m.HTCAppr2By = who;
                    m.Status = "A"; m.DecidedAt = now;          // chá»‰ bÆ°á»›c nĂ y má»›i Ä‘Ă³ng trá»¥c tá»•ng
                    foreach (var c in await db.TransportMinutesCars.Where(c => c.OrgId == t.OrgId && c.MinutesId == m.Id).ToListAsync())
                    { c.DtlStatus = "A"; c.LogLUDateTime = now; c.LogLUBy = who; }   // â ï¸ dĂ²ng dĂ¹ng "A", KHĂ”NG pháº£i "A2"
                    break;
                case "htc-appr-special":
                    // nguá»“n gá»™p hai bÆ°á»›c: Ä‘iá»u kiá»‡n lĂ  Ä‘iá»u kiá»‡n cá»§a bÆ°á»›c Äáº¦U.
                    err = Need("P", "P", "P"); if (err is not null) return Results.BadRequest(new { error = "Car_TransportMinutes_CheckDB_InvalidDLTransportMinutesStatusNotMatch", detail = err });
                    m.DLTransportMinutesStatus = "A"; m.DLApprDateTime = now; m.DLApprBy = who;
                    m.HTCTransportMinutesStatus = "A1"; m.HTCAppr1DateTime = now; m.HTCAppr1By = who;
                    break;
        // đŸ”´ #181 HTC DUYá»†T Cáº¤P 2 + KĂ FILE + Gá»¬I MAIL â€” `Car_TransportMinutes_HTCAppr2AndSignAndSendMail_New20190531`
        //    (`DataWH/BizHTC.zTemp.cs:6848`, thĂ¢n tháº­t á»Ÿ `...X_New20190531` dĂ²ng **6567**, csproj 276).
        //    BÆ¯á»C 3B: hĂ m `_DLAppr_New20190531` má»‘c 6448 **cĂ¹ng dĂ²ng á»Ÿ Cáº¢ HAI mĂ¡y**, vĂ¹ng 273 dĂ²ng md5 `129917ed` KHá»P.
        //    đŸ”´ TWIN: lá»‡nh nĂ y **CHá»ˆ cĂ³ á»Ÿ WS 64-bit**; WS 32-bit dá»«ng á»Ÿ `_HTCAppr2_New20190122`.
        //    Guard giá»‘ng há»‡t `htc-appr2` thÆ°á»ng: (DL="A", HTC="A1", tá»•ng="P") â€” Ä‘iá»ƒm KHĂC DUY NHáº¤T lĂ 
        //    nĂ³ **upload file biĂªn báº£n Ä‘Ă£ kĂ½** vĂ o `FolderUpload.BBBG_Temp` rá»“i **MOVE** sang thÆ° má»¥c Ä‘Ă­ch
        //    vĂ  ghi `FilePath`, sau Ä‘Ă³ xáº¿p lĂ´ gá»­i mail.
        //    â ï¸ Ná»¢: MiniHTC chÆ°a cĂ³ táº§ng lÆ°u file láº«n táº§ng gá»­i mail â‡’ nháº­n sáºµn `FilePath` tá»« client, KHĂ”NG bá»‹a.
        case "htc-appr2-sign":
            err = Need("A", "A1", "P"); if (err is not null) return Results.BadRequest(new { error = "Car_TransportMinutes_CheckDB_InvalidHTCTransportMinutesStatusNotMatch", detail = err });
            if (string.IsNullOrWhiteSpace(dto?.FilePath))
                return Results.BadRequest(new { error = "ChÆ°a cĂ³ file biĂªn báº£n Ä‘Ă£ kĂ½ (FilePath)." });
            m.HTCTransportMinutesStatus = "A2"; m.HTCAppr2DateTime = now; m.HTCAppr2By = who;
            m.Status = "A"; m.DecidedAt = now;
            m.FilePath = dto!.FilePath!.Trim();
            foreach (var c in await db.TransportMinutesCars.Where(c => c.OrgId == t.OrgId && c.MinutesId == m.Id).ToListAsync())
            { c.DtlStatus = "A"; c.LogLUDateTime = now; c.LogLUBy = who; }
            break;
                case "htc-cancel":
                    // đŸ”´ #181 VĂ GUARD â€” `Car_TransportMinutes_HTCCancelX` (Biz.HTC.WH.cs:56696) kiá»ƒm BA TRá»¤C,
                    //    port cÅ© chá»‰ kiá»ƒm trá»¥c tá»•ng. Trá»¥c HTC âˆˆ {"P","A1"}: Ä‘Ă£ duyá»‡t cáº¥p 2 thĂ¬ KHĂ”NG huá»· Ä‘Æ°á»£c ná»¯a.
                    err = Need("A", m.HTCTransportMinutesStatus == "A1" ? "A1" : "P", "P");
                    if (m.HTCTransportMinutesStatus is not ("P" or "A1"))
                        err = $"Trá»¥c HTC Ä‘ang \"{m.HTCTransportMinutesStatus}\" â€” chá»‰ huá»· khi bĂªn A cĂ²n chá» (P) hoáº·c má»›i duyá»‡t cáº¥p 1 (A1).";
                    if (err is not null) return Results.BadRequest(new { error = "Car_TransportMinutes_CheckDB_InvalidTransportMinutesStatusNotMatch", detail = err });
                    m.HTCTransportMinutesStatus = "C"; m.HTCCancelDateTime = now; m.HTCCancelBy = who;
                    m.Status = "C"; m.DecidedAt = now;
                    foreach (var c in await db.TransportMinutesCars.Where(c => c.OrgId == t.OrgId && c.MinutesId == m.Id).ToListAsync())
                    { c.DtlStatus = "R"; c.CancelDateTime = now; c.CancelBy = who; c.LogLUDateTime = now; c.LogLUBy = who; }
                    break;
                default:
                    return Results.BadRequest(new { error = "action = dl-appr | htc-appr1 | htc-appr2 | htc-appr2-sign | htc-appr-special | htc-cancel" });
            }
            m.LogLUDateTime = now; m.LogLUBy = who;
            await db.SaveChangesAsync();
            return Results.Ok(new { m.TransportMinutesNo, dl = m.DLTransportMinutesStatus, htc = m.HTCTransportMinutesStatus, status = m.Status, m.FilePath });
        }).RequireAuthorization();


        // ===== #5814 XOĂ BIĂN Báº¢N GIAO XE â€” `Car_TransportMinutes_Delete` (`FrmDMS40_2019_MngTransportMinutes`) =====
        // Trace: menu sá»‘ng FrmMain.cs:2680/2683 â†’ `Car_TransportMinutesService.Car_TransportMinutes_Delete` â†’ WS
        //   â†’ biz `Car_TransportMinutes_Delete_New20190122` â†’ `â€¦_DeleteX` (2010.HTC `DataWH/Biz.HTC.WH.cs:56567`).
        //   TrÆ°á»›c #5814 Mini cĂ³ Ä‘á»§ `dl-appr`/`htc-appr1`/`htc-appr2`/`htc-appr2-sign`/`htc-appr-special`/
        //   `htc-cancel` nhÆ°ng THIáº¾U xoĂ¡ â€” route cuá»‘i cĂ²n láº¡i cá»§a `FrmDMS40_2019_MngTransportMinutes`.
        // đŸ”´ Guard DUY NHáº¤T: `DLTransportMinutesStatus` pháº£i cĂ²n `"P"` (Pending â€” bĂªn Ä‘áº¡i lĂ½ CHÆ¯A duyá»‡t).
        //   KhĂ¡c `htc-cancel` (#181, kiá»ƒm BA trá»¥c), á»Ÿ Ä‘Ă¢y chá»‰ kiá»ƒm Má»˜T trá»¥c â€” biĂªn báº£n Ä‘Ă£ qua `dl-appr` (dĂ¹ HTC
        //   chÆ°a Ä‘á»¥ng tá»›i) lĂ  KHĂ”NG xoĂ¡ Ä‘Æ°á»£c ná»¯a, chá»‰ cĂ²n Ä‘Æ°á»ng huá»· (`htc-cancel`, giá»¯ láº¡i dáº¥u váº¿t R trĂªn dĂ²ng xe).
        // đŸ”´ XOĂ Cá»¨NG (`delete` tháº­t trĂªn cáº£ chi tiáº¿t vĂ  tiĂªu Ä‘á»), KHĂ”NG lÆ°u lá»‹ch sá»­ â€” khĂ¡c háº³n `htc-cancel` ghi
        //   `DtlStatus='R'`/`CancelDateTime`/`CancelBy` (giá»¯ báº£n ghi). Hai Ä‘Æ°á»ng "bá»" khĂ¡c ngá»¯ nghÄ©a trong cĂ¹ng cá»¥m.
        app.MapDelete("/api/transminutes/{no}", async (string no, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim().ToUpperInvariant();
            var m = await db.TransportMinutes.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.TransportMinutesNo == no);
            if (m is null) return Results.NotFound(new { error = "Car_TransportMinutes_CheckDB_TransportMinutesNoNotFound", no });
            if (m.DLTransportMinutesStatus != "P")
                return Results.BadRequest(new { error = "Car_TransportMinutes_CheckDB_InvalidDLTransportMinutesStatusNotMatch" });
            db.TransportMinutesCars.RemoveRange(db.TransportMinutesCars.Where(c => c.OrgId == t.OrgId && c.MinutesId == m.Id));
            db.TransportMinutes.Remove(m);
            await db.SaveChangesAsync();
            return Results.Ok(new { deleted = no });
        }).RequireAuthorization();


        // ===== #B330 Tá»° Äá»˜NG Táº O BIĂN Báº¢N GIAO XE â€” `Car_TransportMinutes_CreateAuto` =====
        // Port 1:1 Car_TransportMinutes_CreateAuto_New20190122 (Biz.HTC.WH.cs:56863-57191, ~329 dĂ²ng).
        // NĂºt báº¥m tháº­t táº¡i `FrmDMS40_2019_JobAuto.cs:76` (`btnCreateBBBG_Click` -> `Car_TransportMinutes_CreateAuto()`).
        // đŸ”´ Nghiá»‡p vá»¥: quĂ©t táº­p xe Ä‘á»§ Ä‘iá»u kiá»‡n táº¡o BBBG qua lá»c 6 Ä‘iá»u kiá»‡n nguá»“n:
        //    1. Xe cĂ³ VIN (CarVinMaster / DeliveryOrderCar)
        //    2. Xe cĂ³ báº£o lĂ£nh chi tiáº¿t tráº¡ng thĂ¡i A/F vĂ  ngĂ¢n hĂ ng khĂ¡c 'TCGBANK' (BankGuaranteeDtl / BankGuarantee)
        //    3. Xe chÆ°a cĂ³ BBBG hoáº·c BBBG chi tiáº¿t tráº¡ng thĂ¡i 'C' (khĂ´ng náº±m trong TransportMinutesCars vá»›i DtlStatus in 'A','P')
        //    4. Xe cĂ³ ngĂ y nháº­n xe BBGN tá»« LXX gáº§n nháº¥t vĂ  Ä‘ang tá»“n kho Ä‘áº¡i lĂ½ (DeliveryOrderCar ConfirmStatus in 'A','F' vĂ  DeliveryEndDate != null)
        //    5. Xe chÆ°a cĂ³ Lá»‡nh thu há»“i hoáº·c Ä‘Ă£ káº¿t thĂºc (TransportReqCar TransportReqDtlStatus in 'A','F')
        //    6. Xe thuá»™c Ä‘áº¡i lĂ½ cĂ³ tráº¡ng thĂ¡i active = 1 (Dealers FlagActive='1' hoáº·c Status='1')
        // đŸ”´ Luáº­t gom nhĂ³m: cĂ¹ng NgĂ¢n hĂ ng báº£o lĂ£nh + cĂ¹ng Ä‘áº¡i lĂ½ vĂ o 1 BBBG (`DealerCode` + `BankCode`).
        // đŸ”´ Táº¡o TransportMinutes ("P", FlagCreateAuto="1") + cĂ¡c TransportMinutesCar ("P").
        app.MapPost("/api/transminutes/auto-create", async (AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var now = DateTime.Now;
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";

            // 1. Äáº¡i lĂ½ active
            var activeDealers = await db.Dealers
                .Where(d => d.OrgId == t.OrgId && (d.FlagActive == "1" || d.Status == "1"))
                .Select(d => d.DealerCode)
                .ToListAsync();

            if (activeDealers.Count == 0)
            {
                return Results.Ok(new { totalMinutesCreated = 0, totalCars = 0, created = Array.Empty<object>(), message = "KhĂ´ng cĂ³ Ä‘áº¡i lĂ½ hoáº¡t Ä‘á»™ng." });
            }

            // 2. Xe Ä‘Ă£ cĂ³ trong BBBG chÆ°a huá»· (DtlStatus in ('A', 'P'))
            var existingTmCars = await db.TransportMinutesCars
                .Where(c => c.OrgId == t.OrgId && (c.DtlStatus == "A" || c.DtlStatus == "P"))
                .Select(c => c.Vin)
                .Distinct()
                .ToListAsync();
            var existingTmCarSet = new HashSet<string>(existingTmCars, StringComparer.OrdinalIgnoreCase);

            // 3. Báº£o lĂ£nh chi tiáº¿t tráº¡ng thĂ¡i A/F vĂ  ngĂ¢n hĂ ng != 'TCGBANK'
            var validGrts = await (from gd in db.BankGuaranteeDtls
                                   join g in db.BankGuarantees on gd.GuaranteeId equals g.Id
                                   where gd.OrgId == t.OrgId && (gd.GuaranteeDetailStatus == "A" || gd.GuaranteeDetailStatus == "F")
                                         && g.BankCode != "TCGBANK"
                                   select new { gd.VIN, g.BankCode, g.DealerCode, g.GuaranteeNo, gd.GuaranteeDetailStatus })
                                  .ToListAsync();

            var validGrtByVin = validGrts
                .Where(g => !existingTmCarSet.Contains(g.VIN))
                .GroupBy(g => g.VIN, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

            var eligibleVins = validGrtByVin.Keys.ToList();
            if (eligibleVins.Count == 0)
            {
                return Results.Ok(new { totalMinutesCreated = 0, totalCars = 0, created = Array.Empty<object>(), message = "KhĂ´ng cĂ³ xe nĂ o Ä‘á»§ Ä‘iá»u kiá»‡n báº£o lĂ£nh há»£p lá»‡." });
            }

            // 4. Lá»‡nh giao xe Ä‘Ă£ káº¿t thĂºc (ConfirmStatus in ('A', 'F') vĂ  DeliveryEndDate != null)
            var validDos = await (from dc in db.DeliveryOrderCars
                                  join d in db.DeliveryOrders on dc.DoId equals d.Id
                                  where dc.OrgId == t.OrgId && eligibleVins.Contains(dc.Vin)
                                        && (dc.ConfirmStatus == "A" || dc.ConfirmStatus == "F")
                                        && dc.DeliveryEndDate != null
                                  select new { dc.Vin, dc.CarId, DoNo = d.DoNo, d.DealerCode })
                                 .ToListAsync();

            var validDoByVin = validDos
                .GroupBy(d => d.Vin, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

            var vinsWithDo = validDoByVin.Keys.ToList();
            if (vinsWithDo.Count == 0)
            {
                return Results.Ok(new { totalMinutesCreated = 0, totalCars = 0, created = Array.Empty<object>(), message = "KhĂ´ng cĂ³ xe nĂ o Ä‘Ă£ hoĂ n táº¥t lá»‡nh giao xe." });
            }

            // 5. YĂªu cáº§u váº­n chuyá»ƒn cĂ³ dĂ²ng há»£p lá»‡ (TransportReqCar TransportReqDtlStatus in ('A', 'F'))
            var validReqCars = await db.TransportReqCars
                .Where(r => r.OrgId == t.OrgId && vinsWithDo.Contains(r.Vin) && (r.TransportReqDtlStatus == "A" || r.TransportReqDtlStatus == "F"))
                .Select(r => new { r.Vin, r.DoNo })
                .ToListAsync();

            var validReqVinSet = new HashSet<string>(
                validReqCars.Where(r => validDoByVin.TryGetValue(r.Vin, out var d) && (string.IsNullOrEmpty(r.DoNo) || string.Equals(r.DoNo, d.DoNo, StringComparison.OrdinalIgnoreCase)))
                            .Select(r => r.Vin),
                StringComparer.OrdinalIgnoreCase);

            // 6. Gom nhĂ³m xe Ä‘á»§ Ä‘iá»u kiá»‡n theo (DealerCode, BankCode)
            var finalCandidates = new List<(string Vin, string? CarId, string DoNo, string DealerCode, string BankCode)>();

            foreach (var vin in vinsWithDo)
            {
                if (!validReqVinSet.Contains(vin)) continue;
                if (!validGrtByVin.TryGetValue(vin, out var grt)) continue;
                if (!validDoByVin.TryGetValue(vin, out var doItem)) continue;

                var dCode = !string.IsNullOrWhiteSpace(grt.DealerCode) ? grt.DealerCode : doItem.DealerCode;
                if (!activeDealers.Contains(dCode, StringComparer.OrdinalIgnoreCase)) continue;

                finalCandidates.Add((vin, doItem.CarId, doItem.DoNo, dCode, grt.BankCode));
            }

            if (finalCandidates.Count == 0)
            {
                return Results.Ok(new { totalMinutesCreated = 0, totalCars = 0, created = Array.Empty<object>(), message = "KhĂ´ng cĂ³ xe nĂ o Ä‘á»§ Ä‘iá»u kiá»‡n tá»± Ä‘á»™ng táº¡o BBBG." });
            }

            var groups = finalCandidates.GroupBy(c => new { DealerCode = c.DealerCode.Trim().ToUpperInvariant(), BankCode = c.BankCode.Trim().ToUpperInvariant() });
            var createdList = new List<object>();

            int seq = 1;
            foreach (var grp in groups)
            {
                var tmNo = "TMA" + now.ToString("yyMMddHHmm") + seq.ToString("D2");
                seq++;

                var m = new TransportMinutes
                {
                    OrgId = t.OrgId,
                    TransportMinutesNo = tmNo,
                    DealerCode = grp.Key.DealerCode,
                    TransporterCode = "AUTO",
                    Status = "P",
                    DLTransportMinutesStatus = "P",
                    HTCTransportMinutesStatus = "P",
                    TransportMinutesDate = now,
                    DLCreatedDateTime = now,
                    DLCreatedBy = who,
                    FlagCreateAuto = "1",
                    LogLUDateTime = now,
                    LogLUBy = who
                };

                db.TransportMinutes.Add(m);
                await db.SaveChangesAsync();

                foreach (var car in grp)
                {
                    db.TransportMinutesCars.Add(new TransportMinutesCar
                    {
                        OrgId = t.OrgId,
                        MinutesId = m.Id,
                        Vin = car.Vin.Trim().ToUpperInvariant(),
                        DoNo = car.DoNo,
                        CarId = car.CarId,
                        DtlStatus = "P",
                        LogLUDateTime = now,
                        LogLUBy = who
                    });
                }

                await db.SaveChangesAsync();

                createdList.Add(new
                {
                    transportMinutesNo = tmNo,
                    dealerCode = grp.Key.DealerCode,
                    bankCode = grp.Key.BankCode,
                    carCount = grp.Count(),
                    vins = grp.Select(x => x.Vin).ToList()
                });
            }

            return Results.Ok(new
            {
                totalMinutesCreated = createdList.Count,
                totalCars = finalCandidates.Count,
                created = createdList
            });
        }).RequireAuthorization();


        // Alias cho job endpoint
        app.MapPost("/api/jobs/transminutes-auto-create", async (AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var autoItems = await db.TransportMinutes
                .Where(m => m.OrgId == t.OrgId && m.FlagCreateAuto == "1")
                .OrderByDescending(m => m.Id)
                .Take(50)
                .Select(m => new { m.TransportMinutesNo, m.DealerCode, m.Status, m.CreatedAt })
                .ToListAsync();
            return Results.Ok(new { message = "Transminutes auto-create job endpoint active.", recentAutoMinutes = autoItems });
        }).RequireAuthorization();


        // ===== Lá»‹ch ngĂ y lĂ m viá»‡c/nghá»‰ (Holiday â€” port 1:1 FrmCreateHoliday/FrmMngHoliday, Phase2) =====
        app.MapGet("/api/holidays", async (AppDbContext db, ITenantContext t, int? year) =>
        {
            var q = db.Holidays.Where(h => h.OrgId == t.OrgId);
            if (year is int y) q = q.Where(h => h.HolidayDate.Year == y);
            var items = await q.OrderBy(h => h.HolidayDate).Take(500).Select(h => new { date = h.HolidayDate, h.IsHoliday, h.Description }).ToListAsync();
            return Results.Ok(new { count = items.Count, holidays = items.Count(x => x.IsHoliday), items });
        }).RequireAuthorization();


        // Toggle 1 ngĂ y (FrmMngHoliday.toggleDay â†’ UpdateHoliday)
        app.MapPost("/api/holidays/toggle", async (HolidayDto dto, AppDbContext db, ITenantContext t) =>
        {
            if (dto.Date is null) return Results.BadRequest(new { error = "Cáº§n Date." });
            var d = dto.Date.Value.Date;
            var h = await db.Holidays.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.HolidayDate == d);
            if (h is null) { h = new Holiday { OrgId = t.OrgId, HolidayDate = d }; db.Holidays.Add(h); }
            h.IsHoliday = dto.IsHoliday; h.Description = dto.Description;
            await db.SaveChangesAsync();
            return Results.Ok(new { date = h.HolidayDate, h.IsHoliday });
        }).RequireAuthorization();


        // Reset nÄƒm: sinh cuá»‘i tuáº§n = nghá»‰ (FrmCreateHoliday.ResetHolidayForYear, arrDayOfWeek)
        app.MapPost("/api/holidays/reset", async (HolidayResetDto dto, AppDbContext db, ITenantContext t) =>
        {
            if (dto.Year is not int y || y < 2000 || y > 2100) return Results.BadRequest(new { error = "Year khĂ´ng há»£p lá»‡." });
            var weekend = (dto.WeekendDays is { Count: > 0 } wd ? wd : new List<int> { 0, 6 }).ToHashSet(); // 0=CN,6=T7
            db.Holidays.RemoveRange(db.Holidays.Where(h => h.OrgId == t.OrgId && h.HolidayDate.Year == y));
            await db.SaveChangesAsync();
            int holidayCount = 0;
            for (var d = new DateTime(y, 1, 1); d.Year == y; d = d.AddDays(1))
            {
                bool isH = weekend.Contains((int)d.DayOfWeek);
                db.Holidays.Add(new Holiday { OrgId = t.OrgId, HolidayDate = d, IsHoliday = isH, Description = isH ? "Cuá»‘i tuáº§n" : null });
                if (isH) holidayCount++;
            }
            await db.SaveChangesAsync();
            return Results.Ok(new { year = y, days = DateTime.IsLeapYear(y) ? 366 : 365, holidays = holidayCount });
        }).RequireAuthorization();


        // ===== Káº¿ hoáº¡ch váº­n chuyá»ƒn xe tá»« kho (Sto_TranspPlan â€” port 1:1 FrmMngPlanTransport/FrmListPlanTransport) =====
        // #314 FlagRealVin KHĂ”NG pháº£i cá»™t DB: Sto_TranspPlanGet_New20181115 (BizHTC.Storage.cs:1739) tĂ­nh
        // CASE WHEN VIN rá»—ng THEN '0' ELSE '1'; Frm lá»c flagRealVin "1" = VIN tháº­t, "2" = VIN giáº£ (FrmMngPlanTransport:290).
        app.MapGet("/api/transplans", async (AppDbContext db, ITenantContext t, string? status, string? dealer, string? flagRealVin) =>
        {
            var q = db.TransportPlans.Where(p => p.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(status)) q = q.Where(p => p.TPStatus == status);
            if (flagRealVin == "1") q = q.Where(p => p.Vin != null && p.Vin != "");
            else if (flagRealVin == "2") q = q.Where(p => p.Vin == null || p.Vin == "");
            if (!string.IsNullOrWhiteSpace(dealer)) q = q.Where(p => p.DealerCode == dealer);
            var items = await q.OrderByDescending(p => p.Id).Take(500).Select(p => new
            { p.VINPlan, p.Vin, p.ModelCode, p.DealerCode, p.StorageCode, p.FProvinceCode, p.TProvinceCode, p.TransporterCode, p.ExpectedDate, p.TPStatus, p.ApprovedDate, p.ApprovedBy,
              FlagRealVin = (p.Vin == null || p.Vin == "") ? "0" : "1", p.LogLUDateTime, p.LogLUBy,
              p.FDistrictCode, p.TDistrictCode, p.TransporterStatus, p.TransporterAppDate, p.TransporterAppBy, p.CarId, p.CQStartDate,
              p.CreatedDate, p.CreatedBy, p.TPType, p.RefNo, p.SpecCode, p.ColorCode // #Round122 Â§12
            }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapPost("/api/transplans", async (TransPlanDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            if (string.IsNullOrWhiteSpace(dto.VINPlan) || string.IsNullOrWhiteSpace(dto.DealerCode) || string.IsNullOrWhiteSpace(dto.ModelCode))
                return Results.BadRequest(new { error = "ErrHTC.Sto_TranspPlanCreate_InvalidDealerCode", message = "Cáº§n VINPlan, DealerCode vĂ  ModelCode." });
            var vp = dto.VINPlan.Trim().ToUpperInvariant();
            var p = await db.TransportPlans.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.VINPlan == vp);
            // Sto_TranspPlanUpdate_New20181119: chá»‰ sá»­a khi TPStatus = "P" (Sto_TranspPlanUpdate_InvalidTPStatus).
            if (p is not null && p.TPStatus != "P") return Results.BadRequest(new { error = "ErrHTC.Sto_TranspPlanUpdate_InvalidTPStatus", message = "KH Ä‘Ă£ chá»‘t, khĂ´ng sá»­a Ä‘Æ°á»£c (Sto_TranspPlanUpdate_InvalidTPStatus).", p.TPStatus });
            // FlagRealVin Ä‘áº§u vĂ o (Sto_TranspPlanCreate_New20181119:99391): "1" â‡’ lÆ°u VIN tháº­t (báº¯t buá»™c cĂ³), "0" â‡’ VIN = NULL; khĂ´ng gá»­i â‡’ giá»¯ hĂ nh vi cÅ©.
            var frv = (dto.FlagRealVin ?? "").Trim();
            if (frv.Length > 0 && frv is not ("0" or "1")) return Results.BadRequest(new { error = "Dá»¯ liá»‡u khĂ´ng Ä‘Ăºng! FlagRealVin chá»‰ nháº­n giĂ¡ trá»‹ 0 vĂ  1" });
            if (frv == "1" && string.IsNullOrWhiteSpace(dto.Vin)) return Results.BadRequest(new { error = "FlagRealVin = 1 nhÆ°ng chÆ°a nháº­p VIN tháº­t." });
            if (p is null) { p = new TransportPlan { OrgId = t.OrgId, VINPlan = vp, TPStatus = "P" }; db.TransportPlans.Add(p); }
            p.Vin = frv == "0" ? null : (string.IsNullOrWhiteSpace(dto.Vin) ? null : dto.Vin.Trim().ToUpperInvariant());
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system"; p.LogLUDateTime = DateTime.Now; p.LogLUBy = who; p.ModelCode = dto.ModelCode.Trim().ToUpperInvariant(); p.DealerCode = dto.DealerCode.Trim().ToUpperInvariant();
            p.StorageCode = dto.StorageCode; p.FProvinceCode = dto.FProvinceCode; p.TProvinceCode = dto.TProvinceCode;
            p.FDistrictCode = dto.FDistrictCode; p.TDistrictCode = dto.TDistrictCode;
            p.TransporterCode = dto.TransporterCode; p.ExpectedDate = dto.ExpectedDate;
            // #30083 CarId/CQStartDate: cung trong alColumnEffective cua Sto_TranspPlanUpdate_New20181119 (Biz.HTC.WH.cs:103015) nhung bi thieu tu port #314 goc.
            p.CarId = dto.CarId; p.CQStartDate = dto.CQStartDate;
            // #Round122 Â§12
            p.TPType = dto.TPType; p.RefNo = dto.RefNo; p.SpecCode = dto.SpecCode; p.ColorCode = dto.ColorCode; p.CreatedBy = who;
            if (frv.Length > 0) p.FlagRealVin = frv;
            await db.SaveChangesAsync();
            return Results.Ok(new { p.VINPlan, p.DealerCode, p.ModelCode, p.Vin, p.TPStatus, FlagRealVin = p.FlagRealVin ?? ((string.IsNullOrEmpty(p.Vin)) ? "0" : "1"), p.CarId, p.CQStartDate, p.CreatedDate, p.CreatedBy, p.TPType, p.RefNo, p.SpecCode, p.ColorCode });
        }).RequireAuthorization();


        // #30081 Sá»­a KH theo nguá»“n Äáº¦U VĂ€O (ká»¹ thuáº­t-6 WS-method-diff) â€” Sto_TranspPlanUpdate_ByKeHoach_New20181119
        // (Biz.HTC.WH.cs:103115): chá»‰ sá»­a ExpectedDate+StorageCode, dĂ¹ng á»Ÿ FrmMngPlanTransport/FrmLenKeHoach_BanHang khi
        // khĂ´ng cĂ³ xung Ä‘á»™t VIN má»›i (nhĂ¡nh "else" cá»§a UpdateTPWorker, SalesService.cs:1460/1471). 4 guard theo Ä‘Ăºng thá»©
        // tá»± nguá»“n: TPStatus pháº£i "P" (Sto_TranspPlanUpdate_InvalidTPStatus), TransporterStatus KHĂ”NG Ä‘Æ°á»£c "F" Ä‘Ă£ nháº­n
        // chá»Ÿ (Sto_TranspPlanUpdate_KH_InvalidTransporterStatus â€” nguá»“n cháº·n cáº£ "A"/"F", Mini chá»‰ cĂ³ "F"), ExpectedDate
        // báº¯t buá»™c + pháº£i >= ngĂ y hiá»‡n táº¡i (Sto_TranspPlanUpdate_InvalidDate_DateNow), khĂ´ng trĂ¹ng cáº·p khoĂ¡
        // (ExpectedDate, TransporterCode, FProvinceCode, FDistrictCode, TProvinceCode, TDistrictCode, VIN) vá»›i KH khĂ¡c
        // (Sto_TranspPlanUpdate_InvalidKey).
        app.MapPost("/api/transplans/{vinPlan}/update-plan", async (string vinPlan, TranspPlanUpdateByKeHoachDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            vinPlan = vinPlan.Trim().ToUpperInvariant();
            var p = await db.TransportPlans.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.VINPlan == vinPlan);
            if (p is null) return Results.NotFound(new { error = "ErrHTC.CommonAppData_Sto_TranspPlanNotFound", vinPlan });
            if (p.TPStatus != "P") return Results.BadRequest(new { error = "ErrHTC.Sto_TranspPlanUpdate_InvalidTPStatus", message = "KH Ä‘Ă£ chá»‘t, khĂ´ng sá»­a Ä‘Æ°á»£c (Sto_TranspPlanUpdate_InvalidTPStatus).", p.TPStatus });
            if (p.TransporterStatus == "F") return Results.BadRequest(new { error = "ErrHTC.Sto_TranspPlanUpdate_InvalidTransporterStatus", message = "NhĂ  váº­n chuyá»ƒn Ä‘Ă£ nháº­n chá»Ÿ, khĂ´ng sá»­a Ä‘Æ°á»£c KH (Sto_TranspPlanUpdate_KH_InvalidTransporterStatus).", p.TransporterStatus });
            if (dto.ExpectedDate is null) return Results.BadRequest(new { error = "ChÆ°a cĂ³ ngĂ y dá»± kiáº¿n (Sto_TranspPlanUpdate_InvalidExpectedDate)." });
            if (dto.ExpectedDate.Value.Date < DateTime.Now.Date) return Results.BadRequest(new { error = "ErrHTC.Sto_TranspPlanCreate_InvalidDate_DateNow", message = "NgĂ y váº­n táº£i dá»± kiáº¿n pháº£i >= ngĂ y hiá»‡n táº¡i (Sto_TranspPlanUpdate_InvalidDate_DateNow).", dto.ExpectedDate, now = DateTime.Now.Date });
            var dupQ = db.TransportPlans.Where(x => x.OrgId == t.OrgId && x.VINPlan != vinPlan && x.ExpectedDate.HasValue && x.ExpectedDate.Value.Date == dto.ExpectedDate.Value.Date);
            if (!string.IsNullOrWhiteSpace(p.TransporterCode)) dupQ = dupQ.Where(x => x.TransporterCode == p.TransporterCode);
            if (!string.IsNullOrWhiteSpace(p.FProvinceCode)) dupQ = dupQ.Where(x => x.FProvinceCode == p.FProvinceCode);
            if (!string.IsNullOrWhiteSpace(p.FDistrictCode)) dupQ = dupQ.Where(x => x.FDistrictCode == p.FDistrictCode);
            if (!string.IsNullOrWhiteSpace(p.TProvinceCode)) dupQ = dupQ.Where(x => x.TProvinceCode == p.TProvinceCode);
            if (!string.IsNullOrWhiteSpace(p.TDistrictCode)) dupQ = dupQ.Where(x => x.TDistrictCode == p.TDistrictCode);
            if (!string.IsNullOrWhiteSpace(p.Vin))
            {
                dupQ = dupQ.Where(x => x.Vin == p.Vin);
                if (await dupQ.AnyAsync()) return Results.BadRequest(new { error = "TrĂ¹ng khoĂ¡ KH (ExpectedDate/TransporterCode/tuyáº¿n/VIN) vá»›i KH khĂ¡c (Sto_TranspPlanUpdate_InvalidKey)." });
            }
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system"; var now = DateTime.Now;
            p.ExpectedDate = dto.ExpectedDate; p.StorageCode = dto.StorageCode; p.LogLUDateTime = now; p.LogLUBy = who;
            await db.SaveChangesAsync();
            return Results.Ok(new { p.VINPlan, p.ExpectedDate, p.StorageCode, p.TPStatus, p.TransporterStatus });
        }).RequireAuthorization();


        // #30082 Sá»­a theo LOGISTIC (ká»¹ thuáº­t-6 WS-method-diff) â€” Sto_TranspPlanUpdate_ByLogistic_New20181119
        // (Biz.HTC.WH.cs:103740): nháº­p/xoĂ¡ Ä‘Æ¡n vá»‹ váº­n táº£i + tuyáº¿n (TransporterCode/F-T Province-District) + TransporterStatus,
        // dĂ¹ng á»Ÿ lÆ°á»›i "váº­n táº£i" FrmMngPlanTransport (nguá»“n gá»i ráº¥t nhiá»u láº§n). Guard RIĂNG khĂ¡c háº³n ByKeHoach: TPStatus pháº£i
        // "P" (Sto_TranspPlanUpdate_InvalidTPStatus â€” dĂ¹ng chung mĂ£ vá»›i ByKeHoach), TransporterStatus hiá»‡n táº¡i KHĂ”NG Ä‘Æ°á»£c
        // "A"/"F" (Sto_TranspPlanUpdate_LG_InvalidTransporterStatus â€” mĂ£ lá»—i RIĂNG, khĂ¡c _KH_ cá»§a ByKeHoach; Mini chá»‰ cĂ³ "F"),
        // 5 field tuyáº¿n pháº£i nháº­p Äá»¦-hoáº·c-KHĂ”NG (Sto_TranspPlan_updateLogistic_InvalidFormat), TransporterCode pháº£i tá»“n táº¡i +
        // active (Sto_TranspPlanUpdate_InvalidTransporterCode), khĂ´ng trĂ¹ng cáº·p khoĂ¡ (ExpectedDate/TransporterCode/tuyáº¿n/VIN)
        // vá»›i KH khĂ¡c CHá»ˆ khi VIN hiá»‡n cĂ³ khĂ´ng rá»—ng (Sto_TranspPlanUpdate_InvalidKey, giá»‘ng ByKeHoach).
        app.MapPost("/api/transplans/{vinPlan}/update-logistic", async (string vinPlan, TranspPlanUpdateByLogisticDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            vinPlan = vinPlan.Trim().ToUpperInvariant();
            var p = await db.TransportPlans.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.VINPlan == vinPlan);
            if (p is null) return Results.NotFound(new { error = "ErrHTC.CommonAppData_Sto_TranspPlanNotFound", vinPlan });
            if (p.TPStatus != "P") return Results.BadRequest(new { error = "ErrHTC.Sto_TranspPlanUpdate_InvalidTPStatus", message = "KH Ä‘Ă£ chá»‘t, khĂ´ng sá»­a Ä‘Æ°á»£c (Sto_TranspPlanUpdate_InvalidTPStatus).", p.TPStatus });
            if (p.TransporterStatus == "F") return Results.BadRequest(new { error = "ErrHTC.Sto_TranspPlanUpdate_InvalidTransporterStatus", message = "NhĂ  váº­n chuyá»ƒn Ä‘Ă£ nháº­n chá»Ÿ/duyá»‡t, khĂ´ng sá»­a Ä‘Æ°á»£c tuyáº¿n (Sto_TranspPlanUpdate_LG_InvalidTransporterStatus).", p.TransporterStatus });
            var cols = new[] { dto.TransporterCode, dto.FProvinceCode, dto.FDistrictCode, dto.TProvinceCode, dto.TDistrictCode };
            var filled = cols.Count(c => !string.IsNullOrWhiteSpace(c));
            if (filled != 0 && filled != cols.Length) return Results.BadRequest(new { error = "Pháº£i nháº­p Äá»¦ cáº£ 5 thĂ´ng tin tuyáº¿n hoáº·c Ä‘á»ƒ trá»‘ng háº¿t (Sto_TranspPlan_updateLogistic_InvalidFormat)." });
            if (!string.IsNullOrWhiteSpace(dto.TransporterCode))
            {
                var trOk = await db.Transporters.AnyAsync(x => x.OrgId == t.OrgId && x.TransporterCode == dto.TransporterCode && x.FlagActive == "1");
                if (!trOk) return Results.BadRequest(new { error = "ÄÆ¡n vá»‹ váº­n táº£i khĂ´ng tá»“n táº¡i hoáº·c khĂ´ng active (Sto_TranspPlanUpdate_InvalidTransporterCode).", dto.TransporterCode });
            }
            if (!string.IsNullOrWhiteSpace(p.Vin) && p.ExpectedDate.HasValue)
            {
                var dupQ = db.TransportPlans.Where(x => x.OrgId == t.OrgId && x.VINPlan != vinPlan && x.Vin == p.Vin && x.ExpectedDate.HasValue && x.ExpectedDate.Value.Date == p.ExpectedDate.Value.Date);
                if (!string.IsNullOrWhiteSpace(dto.TransporterCode)) dupQ = dupQ.Where(x => x.TransporterCode == dto.TransporterCode);
                if (!string.IsNullOrWhiteSpace(dto.FProvinceCode)) dupQ = dupQ.Where(x => x.FProvinceCode == dto.FProvinceCode);
                if (!string.IsNullOrWhiteSpace(dto.FDistrictCode)) dupQ = dupQ.Where(x => x.FDistrictCode == dto.FDistrictCode);
                if (!string.IsNullOrWhiteSpace(dto.TProvinceCode)) dupQ = dupQ.Where(x => x.TProvinceCode == dto.TProvinceCode);
                if (!string.IsNullOrWhiteSpace(dto.TDistrictCode)) dupQ = dupQ.Where(x => x.TDistrictCode == dto.TDistrictCode);
                if (await dupQ.AnyAsync()) return Results.BadRequest(new { error = "TrĂ¹ng khoĂ¡ KH (ExpectedDate/TransporterCode/tuyáº¿n/VIN) vá»›i KH khĂ¡c (Sto_TranspPlanUpdate_InvalidKey)." });
            }
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system"; var now = DateTime.Now;
            p.TransporterCode = string.IsNullOrWhiteSpace(dto.TransporterCode) ? null : dto.TransporterCode;
            p.FProvinceCode = string.IsNullOrWhiteSpace(dto.FProvinceCode) ? null : dto.FProvinceCode;
            p.FDistrictCode = string.IsNullOrWhiteSpace(dto.FDistrictCode) ? null : dto.FDistrictCode;
            p.TProvinceCode = string.IsNullOrWhiteSpace(dto.TProvinceCode) ? null : dto.TProvinceCode;
            p.TDistrictCode = string.IsNullOrWhiteSpace(dto.TDistrictCode) ? null : dto.TDistrictCode;
            // Nguá»“n (Biz.HTC.WH.cs:101395,101714): `StandardizeParam` rá»“i ghi tháº³ng â‡’ thiáº¿u tham sá»‘ = chuá»—i rá»—ng, KHĂ”NG null. Cá»™t NOT NULL â‡’ gĂ¡n null thĂ¬ 500.
            p.TransporterStatus = dto.TransporterStatus ?? "";
            p.LogLUDateTime = now; p.LogLUBy = who;
            await db.SaveChangesAsync();
            return Results.Ok(new { p.VINPlan, p.TransporterCode, p.FProvinceCode, p.FDistrictCode, p.TProvinceCode, p.TDistrictCode, p.TransporterStatus, p.TPStatus });
        }).RequireAuthorization();


        // #30083 Sá»­a theo BĂN HĂ€NG (ká»¹ thuáº­t-6 WS-method-diff) â€” Sto_TranspPlanUpdate_ByBanHang_New20181119
        // (Biz.HTC.WH.cs:103420): phĂ²ng bĂ¡n hĂ ng cáº­p nháº­t CQStartDate/CarId/DealerCode khi gĂ¡n VIN tháº­t/mĂ£ xe má»›i, dĂ¹ng á»Ÿ
        // FrmLenKeHoach_BanHang (cáº£ 5 nhĂ¡nh xá»­ lĂ½ cáº£nh bĂ¡o xung Ä‘á»™t Error1-5 vĂ  nhĂ¡nh "khĂ´ng lá»—i"). Guard theo Ä‘Ăºng thá»©
        // tá»± nguá»“n: DealerCode pháº£i tá»“n táº¡i + active (Sto_TranspPlanUpdate_InvalidDealerCode), TPStatus hiá»‡n táº¡i pháº£i
        // "P" (Sto_TranspPlanUpdate_InvalidTPStatus), TransporterStatus hiá»‡n táº¡i KHĂ”NG Ä‘Æ°á»£c "A"/"F" (Mini chá»‰ cĂ³ "F")
        // (Sto_TranspPlanUpdate_BH_InvalidTransporterStatus â€” mĂ£ lá»—i RIĂNG, khĂ¡c _KH_/_LG_), náº¿u cĂ³ CarId thĂ¬ pháº£i tá»“n
        // táº¡i + active (myCar_CheckCar). Nguá»“n cĂ²n nháº­n strVIN/strStorageCode nhÆ°ng Cáº¢ HAI chá»‰ Ä‘Æ°á»£c standardize rá»“i ghi
        // vĂ o 1 báº£ng táº¡m #tbl_Sto_TranspPlan KHĂ”NG BAO GIá»œ dĂ¹ng láº¡i (dead params, cá»™t cháº¿t) â€” khĂ´ng port theo Â§0/#540.
        app.MapPost("/api/transplans/{vinPlan}/update-sales", async (string vinPlan, TranspPlanUpdateByBanHangDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            vinPlan = vinPlan.Trim().ToUpperInvariant();
            var p = await db.TransportPlans.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.VINPlan == vinPlan);
            if (p is null) return Results.NotFound(new { error = "ErrHTC.CommonAppData_Sto_TranspPlanNotFound", vinPlan });
            var dealerOk = await db.Dealers.AnyAsync(x => x.OrgId == t.OrgId && x.DealerCode == dto.DealerCode && x.FlagActive == "1");
            if (!dealerOk) return Results.BadRequest(new { error = "ErrHTC.Sto_TranspPlanCreate_InvalidDealerCode", message = "Äáº¡i lĂ½ khĂ´ng tá»“n táº¡i hoáº·c khĂ´ng active (Sto_TranspPlanUpdate_InvalidDealerCode).", dto.DealerCode });
            if (p.TPStatus != "P") return Results.BadRequest(new { error = "ErrHTC.Sto_TranspPlanUpdate_InvalidTPStatus", message = "KH Ä‘Ă£ chá»‘t, khĂ´ng sá»­a Ä‘Æ°á»£c (Sto_TranspPlanUpdate_InvalidTPStatus).", p.TPStatus });
            if (p.TransporterStatus == "F") return Results.BadRequest(new { error = "ErrHTC.Sto_TranspPlanUpdate_InvalidTransporterStatus", message = "NhĂ  váº­n chuyá»ƒn Ä‘Ă£ nháº­n chá»Ÿ/duyá»‡t, khĂ´ng sá»­a Ä‘Æ°á»£c (Sto_TranspPlanUpdate_BH_InvalidTransporterStatus).", p.TransporterStatus });
            if (!string.IsNullOrWhiteSpace(dto.CarId))
            {
                var carOk = await db.CarVinMasters.AnyAsync(x => x.OrgId == t.OrgId && x.CarId == dto.CarId && x.FlagActive == "1");
                if (!carOk) return Results.BadRequest(new { error = "MĂ£ xe (CarId) khĂ´ng tá»“n táº¡i hoáº·c khĂ´ng active (myCar_CheckCar).", dto.CarId });
            }
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system"; var now = DateTime.Now;
            p.CQStartDate = dto.CQStartDate;
            p.CarId = string.IsNullOrWhiteSpace(dto.CarId) ? null : dto.CarId;
            p.DealerCode = dto.DealerCode;
            p.TPStatus = dto.TPStatus;
            p.LogLUDateTime = now; p.LogLUBy = who;
            await db.SaveChangesAsync();
            return Results.Ok(new { p.VINPlan, p.CQStartDate, p.CarId, p.DealerCode, p.TPStatus });
        }).RequireAuthorization();


        // #314 Chá»‘t KH â€” Sto_TranspPlanApproved_New20181119 (Biz.HTC.WH.cs:101767): TPStatus "P" â†’ "F"; 8 guard theo Ä‘Ăºng thá»© tá»± nguá»“n,
        // má»—i guard má»™t mĂ£ lá»—i riĂªng ("Chá»‰ Ä‘Æ°á»£c chá»‘t VIN tháº­t"). Ghi ApprovedDate/By + LUDate/LUBy + LogLU*.
        app.MapPost("/api/transplans/{vinPlan}/approve", async (string vinPlan, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            vinPlan = vinPlan.Trim().ToUpperInvariant();
            var p = await db.TransportPlans.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.VINPlan == vinPlan);
            if (p is null) return Results.NotFound(new { error = "ErrHTC.CommonAppData_Sto_TranspPlanNotFound", vinPlan });
            if (p.TPStatus != "P") return Results.BadRequest(new { error = "ErrHTC.Sto_TranspPlanUpdate_InvalidTPStatus", message = "Tráº¡ng thĂ¡i KH khĂ´ng há»£p lá»‡ (Sto_TranspPlanApproved_InvalidStatus).", p.TPStatus });
            if (string.IsNullOrWhiteSpace(p.Vin)) return Results.BadRequest(new { error = "ErrHTC.Sto_TranspPlanApproved_InvalidRealVin", message = "Chá»‰ Ä‘Æ°á»£c chá»‘t VIN tháº­t (Sto_TranspPlanApproved_InvalidRealVin).", p.VINPlan });
            if (p.ExpectedDate is null) return Results.BadRequest(new { error = "ChÆ°a cĂ³ ngĂ y dá»± kiáº¿n (Sto_TranspPlanApproved_InvalidExpectedDate)." });
            if (string.IsNullOrWhiteSpace(p.TransporterCode)) return Results.BadRequest(new { error = "ChÆ°a cĂ³ Ä‘Æ¡n vá»‹ váº­n táº£i (Sto_TranspPlanApproved_InvalidTransporterCode)." });
            if (string.IsNullOrWhiteSpace(p.FProvinceCode)) return Results.BadRequest(new { error = "ChÆ°a cĂ³ tá»‰nh Ä‘i (Sto_TranspPlanApproved_InvalidFProvinceCode)." });
            if (string.IsNullOrWhiteSpace(p.FDistrictCode)) return Results.BadRequest(new { error = "ChÆ°a cĂ³ huyá»‡n Ä‘i (Sto_TranspPlanApproved_InvalidFDistrictCode)." });
            if (string.IsNullOrWhiteSpace(p.TProvinceCode)) return Results.BadRequest(new { error = "ChÆ°a cĂ³ tá»‰nh Ä‘áº¿n (Sto_TranspPlanApproved_InvalidTProvinceCode)." });
            if (string.IsNullOrWhiteSpace(p.TDistrictCode)) return Results.BadRequest(new { error = "ChÆ°a cĂ³ huyá»‡n Ä‘áº¿n (Sto_TranspPlanApproved_InvalidTDistrictCode)." });
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system"; var now = DateTime.Now;
            p.TPStatus = "F"; p.ApprovedDate = now; p.ApprovedBy = who; p.LogLUDateTime = now; p.LogLUBy = who;
            await db.SaveChangesAsync();
            return Results.Ok(new { p.VINPlan, p.TPStatus, p.ApprovedDate, p.ApprovedBy });
        }).RequireAuthorization();


        // đŸ”´ NHĂ€ Váº¬N CHUYá»‚N DUYá»†T / Tá»ª CHá»I káº¿ hoáº¡ch váº­n chuyá»ƒn â€” trá»¥c tráº¡ng thĂ¡i THá»¨ HAI, Ä‘á»™c láº­p duyá»‡t ná»™i bá»™.
        // Nguá»“n: `TERP.BizTransporter/Report.cs:1268-1414` (há»‡ `ERP.V15.DMSSales.Real`, CHá»ˆ cĂ³ trĂªn mĂ¡y 150),
        // WS `Sto_TranspPlanApprovedByTransporter` â€” cá»•ng `TERP.WSTransp` cho nhĂ  váº­n chuyá»ƒn Ä‘Äƒng nháº­p.
        // Tham sá»‘ nguá»“n `strFlagUnApproved`: "0" = DUYá»†T (nháº­n chá»Ÿ), "1" = Tá»ª CHá»I.
        app.MapPost("/api/transplans/{vinPlan}/transporter-approve", async (
            string vinPlan, AppDbContext db, ITenantContext t,
            System.Security.Claims.ClaimsPrincipal user, string? unapprove) =>
        {
            vinPlan = vinPlan.Trim().ToUpperInvariant();
            var p = await db.TransportPlans.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.VINPlan == vinPlan);
            if (p is null) return Results.NotFound(new { error = "ErrHTC.CommonAppData_Sto_TranspPlanNotFound", vinPlan });

            // Guard 1 (nguá»“n): chá»‰ thao tĂ¡c khi trá»¥c nhĂ  váº­n chuyá»ƒn Ä‘ang "P".
            if (p.TransporterStatus != "P")
                return Results.BadRequest(new { error = "ErrHTC.Sto_TranspPlanUpdate_InvalidTransporterStatus", message = $"Káº¿ hoáº¡ch Ä‘ang á»Ÿ tráº¡ng thĂ¡i nhĂ  váº­n chuyá»ƒn '{p.TransporterStatus}', chá»‰ xá»­ lĂ½ khi 'P'." });

            // Guard 2-6 (nguá»“n): má»—i trÆ°á»ng má»™t mĂ£ lá»—i RIĂNG â€” Ä‘Æ¡n vá»‹ váº­n táº£i + Äá»¦ 4 mĂ£ Ä‘á»‹a bĂ n Ä‘i/Ä‘áº¿n.
            if (string.IsNullOrWhiteSpace(p.TransporterCode))
                return Results.BadRequest(new { error = "Káº¿ hoáº¡ch chÆ°a cĂ³ Ä‘Æ¡n vá»‹ váº­n táº£i." });
            if (string.IsNullOrWhiteSpace(p.FProvinceCode))
                return Results.BadRequest(new { error = "Káº¿ hoáº¡ch chÆ°a cĂ³ tá»‰nh Ä‘i." });
            if (string.IsNullOrWhiteSpace(p.FDistrictCode))
                return Results.BadRequest(new { error = "Káº¿ hoáº¡ch chÆ°a cĂ³ huyá»‡n Ä‘i." });
            if (string.IsNullOrWhiteSpace(p.TProvinceCode))
                return Results.BadRequest(new { error = "Káº¿ hoáº¡ch chÆ°a cĂ³ tá»‰nh Ä‘áº¿n." });
            if (string.IsNullOrWhiteSpace(p.TDistrictCode))
                return Results.BadRequest(new { error = "Káº¿ hoáº¡ch chÆ°a cĂ³ huyá»‡n Ä‘áº¿n." });

            // Nguá»“n: duyá»‡t â‡’ Stage.Finished ("F"); tá»« chá»‘i â‡’ Stage.Decline ("D").
            var isUnapprove = unapprove == "1";
            p.TransporterStatus = isUnapprove ? "D" : "F";
            p.TransporterAppDate = DateTime.Now;
            p.TransporterAppBy = user.Identity?.Name ?? "system";
            await db.SaveChangesAsync();
            return Results.Ok(new { p.VINPlan, transporterStatus = p.TransporterStatus, p.TransporterAppDate, p.TransporterAppBy });
        }).RequireAuthorization();


        app.MapGet("/api/transplans/transporter-statuses", () => Results.Ok(new
        {
            statuses = new[] {
                new { code = "P", name = "Chá» nhĂ  váº­n chuyá»ƒn duyá»‡t" },
                new { code = "F", name = "NhĂ  váº­n chuyá»ƒn nháº­n chá»Ÿ" },
                new { code = "D", name = "NhĂ  váº­n chuyá»ƒn tá»« chá»‘i" } },
            note = "Trá»¥c Äá»˜C Láº¬P vá»›i Status duyá»‡t ná»™i bá»™ HTC. Duyá»‡t yĂªu cáº§u Ä‘á»§ Ä‘Æ¡n vá»‹ váº­n táº£i + 4 mĂ£ Ä‘á»‹a bĂ n (tá»‰nh/huyá»‡n Ä‘i-Ä‘áº¿n).",
        })).RequireAuthorization();

        app.MapGet("/api/docreqs", async (AppDbContext db, ITenantContext t, string? status, string? dealer) =>
        {
            var q = db.DocReqs.Where(d => d.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(status)) q = q.Where(d => d.Status == status);
            if (!string.IsNullOrWhiteSpace(dealer)) q = q.Where(d => d.DealerCode == dealer);
            var items = await q.OrderByDescending(d => d.Id).Take(500).Select(d => new
            {
                d.DocReqNo, d.DealerCode, d.Status, d.CreatedAt, d.SubmittedAt, d.DoneAt,
                d.Remark, d.DRTCGListCode, d.DRTCGListStatus, d.TCGInvoiceDate, d.LoanSupportDateEnd,
                d.LetterRepresentationNo, d.LetterRepresentationDate, d.LoanSupportDay,
                cars = db.DocReqCars.Count(c => c.OrgId == t.OrgId && c.DocReqId == d.Id),
                total = db.DocReqCars.Where(c => c.OrgId == t.OrgId && c.DocReqId == d.Id).Sum(c => (decimal?)c.AmountTotal) ?? 0
            }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapPost("/api/docreqs", async (DocReqDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            if (string.IsNullOrWhiteSpace(dto.DealerCode)) return Results.BadRequest(new { error = "CarDocReqCreateDealer_InvalidDRListCode", message = "Cáº§n DealerCode." });
            var vins = (dto.Cars ?? new()).Where(c => !string.IsNullOrWhiteSpace(c.Vin)).ToList();
            if (vins.Count == 0) return Results.BadRequest(new { error = "CarDocReqCreate_TableDetailBeBlank" });
            var dupe = vins.GroupBy(c => c.Vin.Trim().ToUpperInvariant()).FirstOrDefault(g => g.Count() > 1);
            if (dupe != null) return Results.BadRequest(new { error = "CarDocReqCreateNormalOrSpecialX_DuplicateKeyDetail", vin = dupe.Key });
            var no = "DR" + DateTime.Now.ToString("yyMMddHHmmss");
            // đŸ”´ `TypeCRR` quyáº¿t Ä‘á»‹nh luá»“ng duyá»‡t (NORMAL duyá»‡t 1 láº§n lĂ  xong) â€” nguá»“n cĂ³ 3 Ä‘Æ°á»ng táº¡o riĂªng
            //    (CreateHTC / CreateDealer / TCGCreateDealer) chá»‰ khĂ¡c nhau á»Ÿ loáº¡i nĂ y.
            var typeCRR = (dto.TypeCRR ?? "NORMAL").Trim().ToUpperInvariant();
            if (typeCRR is not ("NORMAL" or "SPECIAL" or "DEALER" or "DEALERTCG"))
                return Results.BadRequest(new { error = "CarDocReqCreateNormalOrSpecialX_InvalidTypeCRR" });
            if ((typeCRR == "NORMAL" || typeCRR == "SPECIAL") && (!string.IsNullOrWhiteSpace(dto.LetterRepresentationNo) || dto.LetterRepresentationDate != null || dto.LoanSupportDay != null))
                return Results.BadRequest(new { error = "CarDocReqCreateNormalOrSpecialX_InvalidLetterRepresentation" });
            var nowDr = DateTime.Now;
            var whoDr = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var d = new DocReq
            {
                OrgId = t.OrgId, DocReqNo = no, DealerCode = dto.DealerCode.Trim().ToUpperInvariant(),
                TypeCRR = typeCRR, Status = "P", CreatedBy = whoDr,
                Remark = dto.Remark, DRTCGListCode = dto.DRTCGListCode, DRTCGListStatus = dto.DRTCGListStatus,
                TCGInvoiceDate = dto.TCGInvoiceDate, LoanSupportDateEnd = dto.LoanSupportDateEnd,
                LetterRepresentationNo = dto.LetterRepresentationNo, LetterRepresentationDate = dto.LetterRepresentationDate,
                LoanSupportDay = dto.LoanSupportDay
            };
            db.DocReqs.Add(d); await db.SaveChangesAsync();
            foreach (var c in vins)
                db.DocReqCars.Add(new DocReqCar
                {
                    OrgId = t.OrgId, DocReqId = d.Id, Vin = c.Vin.Trim().ToUpperInvariant(),
                    ModelCode = c.ModelCode, ColorCode = c.ColorCode, EngineNo = c.EngineNo,
                    AmountTotal = c.AmountTotal,
                    DealerCode = string.IsNullOrWhiteSpace(c.DealerCode) ? d.DealerCode : c.DealerCode.Trim().ToUpperInvariant(),
                    DealerCodeInvoice = c.DealerCodeInvoice, DRListCode = c.DRListCode,
                    ReceivedDateInvoice = c.ReceivedDateInvoice,
                    CarId = c.CarId, DeliveryStartDate = c.DeliveryStartDate, DeliveryEndDate = c.DeliveryEndDate, ConfirmStatus = c.ConfirmStatus,
                    DODeliveryEndDate = c.DODeliveryEndDate, AmountNeg = c.AmountNeg,
                    DRTCGDtlStatus = c.DRTCGDtlStatus, DRTCGListCode = c.DRTCGListCode,
                    DealerCodeRecieve = c.DealerCodeRecieve, DealerNameRecieve = c.DealerNameRecieve,
                    ReqIVNo = c.ReqIVNo, TCGInvoiceNo = c.TCGInvoiceNo,
                    HTCInvoiceCode = c.HTCInvoiceCode, TCGInvoiceCode = c.TCGInvoiceCode,
                    BankCode = c.BankCode, InvoiceNoFactory = c.InvoiceNoFactory,
                    HTCInvoiceDate = c.HTCInvoiceDate, FlagMortageEndDate = c.FlagMortageEndDate,
                    BankApprStatus = c.BankApprStatus, BankApprDTime = c.BankApprDTime, BankApprBy = c.BankApprBy,
                    DeclarationNo = c.DeclarationNo, CODate = c.CODate, DRFullDocDate = c.DRFullDocDate,
                    DocumentsStatus = c.DocumentsStatus, CustomsClearanceDate = c.CustomsClearanceDate,
                    HTCInvoiceNo = c.HTCInvoiceNo,
                    TransportMinutesNo = c.TransportMinutesNo, CDODDeliveryEndDate = c.CDODDeliveryEndDate,
                    Description = c.Description, UnitPriceActual = c.UnitPriceActual,
                    SoCode = c.SoCode, ColorNameVN = c.ColorNameVN, ModelName = c.ModelName, RequestNo = c.RequestNo,
                    LogLUDateTime = c.LogLUDateTime ?? nowDr, LogLUBy = c.LogLUBy ?? whoDr
                });
            await db.SaveChangesAsync();
            return Results.Ok(new { d.DocReqNo, d.DealerCode, cars = vins.Count, status = d.Status, d.TypeCRR, d.Remark, d.DRTCGListCode, d.DRTCGListStatus, d.TCGInvoiceDate, d.LoanSupportDateEnd });
        }).RequireAuthorization();


        app.MapGet("/api/docreqs/{no}/cars", async (string no, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim().ToUpperInvariant();
            var d = await db.DocReqs.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DocReqNo == no);
            if (d is null) return Results.NotFound(new { error = "CommonAppData_DocReqNotFound", no });
            var cars = await db.DocReqCars.Where(c => c.OrgId == t.OrgId && c.DocReqId == d.Id)
                .Select(c => new
                {
                    c.Vin, c.ModelCode, c.ColorCode, c.EngineNo, c.AmountTotal, c.DealerCode,
                    c.DealerCodeInvoice, c.DRListCode, c.ReceivedDateInvoice,
                    c.CarId, c.DeliveryStartDate, c.DeliveryEndDate, c.ConfirmStatus,
                    c.DODeliveryEndDate, c.AmountNeg,
                    c.DRTCGDtlStatus, c.DRTCGListCode, c.DealerCodeRecieve, c.DealerNameRecieve,
                    c.ReqIVNo, c.TCGInvoiceNo,
                    c.HTCInvoiceCode, c.TCGInvoiceCode, c.BankCode, c.InvoiceNoFactory,
                    c.HTCInvoiceDate, c.FlagMortageEndDate,
                    c.BankApprStatus, c.BankApprDTime, c.BankApprBy,
                    c.DeclarationNo, c.CODate, c.DRFullDocDate,
                    c.DocumentsStatus, c.CustomsClearanceDate,
                    c.HTCInvoiceNo,
                    c.TransportMinutesNo, c.CDODDeliveryEndDate, c.Description, c.UnitPriceActual,
                    c.SoCode, c.ColorNameVN, c.ModelName, c.RequestNo,
                    c.LetterRepresentationDate, c.LetterRepresentationNo, c.LoanSupportDay,
                    c.DRDtlStatus, c.LoanSupportDateEnd, c.ApprovedDate1, c.ApprovedBy1,
                    c.ApprovedDate2, c.ApprovedBy2, c.RejectDate, c.RejectBy, c.Remark,
                    c.LogLUDateTime, c.LogLUBy
                }).ToListAsync();
            return Results.Ok(new { d.DocReqNo, d.DealerCode, d.Status, d.CreatedAt, d.SubmittedAt, d.DoneAt,
                d.TypeCRR, d.CreatedBy, d.ApprovedBy1, d.ApprovedBy2, d.CancelDate, d.CancelBy,   // #1378 Â§12
                d.Remark, d.DRTCGListCode, d.DRTCGListStatus, d.TCGInvoiceDate, d.LoanSupportDateEnd,
                count = cars.Count, cars, total = cars.Sum(x => x.AmountTotal) });
        }).RequireAuthorization();


        // Sá»­a hĂ ng loáº¡t ngĂ y/sá»‘ tá» trĂ¬nh + sá»‘ ngĂ y há»— trá»£ vay vá»‘n theo VIN (port 1:1 FrmUpdateDocReq, 2010.HTC/Sales)

        // ===== #B41 XOĂ DĂ’NG XE KHá»I ÄNGT **TCG** â€” `Car_DocReqTCGDtlDelete_ByDealer_new20181119` =====
        // Nguá»“n: `DataWH/Biz.HTC.WH.cs:85268`; gá»i rollup Ä‘áº§u Ä‘á» nghá»‹ táº¡i `:85481` (hĂ ng Ä‘á»£i ghi á»Ÿ #B40).
        // đŸ”´ **KHĂC Háº²N luá»“ng thÆ°á»ng** (`Car_DocReqDtlDelete`, #B31): á»Ÿ Ä‘Ă³ pháº£i **HUá»¶ vá» "C" trÆ°á»›c rá»“i má»›i xoĂ¡**;
        //    á»Ÿ luá»“ng TCG nguá»“n cho xoĂ¡ **tháº³ng dĂ²ng Ä‘ang "P"** â€” `myCar_CheckCar_DocReqTCGDtl(â€¦, Stage.Pending)`.
        // đŸ”´ **CHĂ THĂCH Lá»†CH CODE** á»Ÿ guard Ä‘áº§u Ä‘á» nghá»‹ (`:85320`): chĂº thĂ­ch viáº¿t *"chá»‰ xĂ³a Äá» nghá»‹ á»Ÿ tráº¡ng
        //    thĂ¡i C"* nhÆ°ng tham sá»‘ thá»±c truyá»n lĂ  **`TConst.Stage.Pending`** ("P"). Theo luáº­t port-guard
        //    (message lá»‡ch condition â‡’ tin CODE, khĂ´ng tin chá»¯), port **"P"**.
        //    â‡’ Äá» nghá»‹ TCG Ä‘ang A1/A2/F **khĂ´ng xoĂ¡ Ä‘Æ°á»£c**, háº¹p hÆ¡n háº³n luá»“ng thÆ°á»ng ("P,A1,A2,F").
        // đŸ”´ **RBAC Bá» COMMENT**: `//myCommon_CheckHTCDirect(â€¦ Flag.Active)` (`:85305-85309`) â€” **KHĂ”NG port**;
        //    Ä‘Ă¢y lĂ  lá»‡nh "ByDealer", Ä‘áº¡i lĂ½ tá»± xoĂ¡ Ä‘á» nghá»‹ cá»§a mĂ¬nh.
        // đŸ”´ Side-effect y nhÆ° #B31: sau khi xoĂ¡ dĂ²ng, **xoĂ¡ luĂ´n Ä‘áº§u Ä‘á» nghá»‹ náº¿u khĂ´ng cĂ²n dĂ²ng nĂ o**
        //    (`delete Car_DocReqTCGList â€¦ left join Car_DocReqTCGDtl â€¦ where is null` â€” "ká»¹ thuáº­t lá»c ngÆ°á»£c",
        //    nguyĂªn vÄƒn chĂº thĂ­ch nguá»“n), rá»“i má»›i gá»i rollup tráº¡ng thĂ¡i.

        // ===== #B45 TĂŒM Äá»€ NGHá» GIáº¤Y Tá»œ **TCG** â€” `Car_DocReqTCGList_Get_New20181119` (`FrmMngDocReqTCG`) =====
        // Trace LIVE: `sv.SearchCarDocReqTCG` (`SalesService.cs:25072`) â†’ WS `Car_DocReqTCGList_Get`
        //   (`WSHTC.asmx.cs:71495`) â†’ `_biz.Car_DocReqTCGList_Get_New20181119` (`Biz.HTC.WH.cs:141763`,
        //   **Vá» Bá»ŒC**) â†’ **`Car_DocReqTCGList_GetX_New20181119`** (`:142031`) â€” SQL tháº­t.
        //   Báº£n song song `..._GetWH_New20181119` (`:141897`) cháº¡y trĂªn DB Warehouse (cá» `dataWH` cá»§a service).
        // đŸ”´ **Lá»– Há»”NG RBAC Cá»¦A CHĂNH Há»† NGUá»’N â€” port dĂ²ng ACTIVE, KHĂ”NG tá»± sá»­a**:
        //    SQL ghi `left join Mst_Dealer md on cc.DealerCode = md.DealerCode and (md.BUCode like
        //    @strBUPatternOfUser)` kĂ¨m chĂº thĂ­ch **"Must inner join to filter AbilityOfUser"** (`:142102-142103`).
        //    ChĂº thĂ­ch nĂ³i INNER, code lĂ  **LEFT** â‡’ Ä‘iá»u kiá»‡n `BUCode like â€¦` **khĂ´ng loáº¡i Ä‘Æ°á»£c dĂ²ng nĂ o**:
        //    ngÆ°á»i dĂ¹ng tháº¥y cáº£ Ä‘á» nghá»‹ cá»§a Ä‘áº¡i lĂ½ **ngoĂ i pháº¡m vi BU** cá»§a mĂ¬nh.
        //    â ï¸ Äá»‘i chiáº¿u #B37 (`RptCarCarGetSummary01`): **cĂ¹ng cĂ¢u chĂº thĂ­ch** nhÆ°ng á»Ÿ Ä‘Ă³ lĂ  `inner join` THáº¬T.
        //    â‡’ ÄĂ¢y lĂ  **lá»‡ch giá»¯a hai mĂ n**, gáº§n nhÆ° cháº¯c cháº¯n lĂ  **lá»—i cá»§a nguá»“n**, khĂ´ng pháº£i chá»§ Ă½.
        //    Port giá»¯ Ä‘Ăºng hĂ nh vi nguá»“n (khĂ´ng lá»c) nhÆ°ng **Ä‘o Ä‘Æ°á»£c**: tham sá»‘ `enforceBuScope=1` báº­t lá»c theo
        //    Ă½ Ä‘á»‹nh trong chĂº thĂ­ch, vĂ  `outOfScopeCount` luĂ´n tráº£ vá» sá»‘ dĂ²ng láº½ ra pháº£i bá»‹ loáº¡i.
        //    đŸ“Œ **Cáº§n ngÆ°á»i nghiá»‡p vá»¥/báº£o máº­t chá»‘t** cĂ³ bá»‹t hay khĂ´ng â€” khĂ´ng tá»± Ă½ Ä‘á»•i.
        // đŸ”´ `inner join Car_VIN cv on cv.VIN = cdrtcgd.VIN` â‡’ dĂ²ng cĂ³ VIN **chÆ°a khai trong `Car_VIN` bá»‹ LOáº I**.
        // đŸ”´ `left join Car_DeliveryOrderDetail â€¦ and cdod.ConfirmStatus not in ('R','C')` â€” Ä‘iá»u kiá»‡n náº±m **TRONG
        //    má»‡nh Ä‘á» `on`**, khĂ´ng pháº£i `where`: dĂ²ng giao Ä‘Ă£ huá»·/tá»« chá»‘i chá»‰ bá»‹ **bá» qua**, khĂ´ng loáº¡i cáº£ xe.
        // đŸ”´ PhĂ¢n trang `identity(bigint,0,1) MyIdxSeq` trĂªn `select distinct DRTCGListCode`, `order by
        //    cdrtcgl.DRTCGListCode`; `MyCount` Ä‘áº¿m **TRÆ¯á»C** khi cáº¯t trang.
        // đŸ”´ Báº£y bá»™ lá»c, ba hĂ¬nh dáº¡ng (`SalesService.cs:25086-25130`): LIKE `%â€¦%` cho `DRTCGListCode`/`VIN`/
        //    `CarId`; `"in"` cho `DRTCGListStatus`; `"="` cho `DRTCGDtlStatus`; khoáº£ng `>=`/`<=` cho `CreatedDate`.

        // ===== #B46 TĂŒM VIN CHO Äá»€ NGHá» Báº¢O HIá»‚M â€” `Car_VIN_Get_ForInsranceReq_New20181119` =====
        // (`FrmSearchVinForInsuranceReq`; tĂªn hĂ m nguá»“n viáº¿t sai chĂ­nh táº£ "Insrance" â€” giá»¯ nguyĂªn khi tra cá»©u.)
        // Trace LIVE: `salesSv.SearchVinForInsReq` (`SalesService.cs:14482`) â†’ WS `Car_VIN_Get_ForInsranceReq`
        //   (`WSHTC.asmx.cs:61908`) â†’ `_biz.Car_VIN_Get_ForInsranceReq_New20181119` (`Biz.HTC.WH.cs:176665`,
        //   **Vá» Bá»ŒC**) â†’ **`Car_VIN_Get_ForInsranceReqX_New20181119`** (`:176927`) â€” SQL tháº­t.
        // Káº¿t quáº£ gá»“m **Bá»N loáº¡i chá»©ng tá»« váº­n chuyá»ƒn**, má»—i loáº¡i má»™t khá»‘i `select â€¦ into #tbl_â€¦` gáº¯n literal
        // `RefOrdType` (`TConst.Sto_TranspReqType`, `Const.Main.cs:623-629`): `CARTRANSPORT` (lá»‡nh xuáº¥t xe) Â·
        // `CARRETRIEVE` (thu há»“i) Â· `STORAGEREARRANGE` (Ä‘iá»u chuyá»ƒn ná»™i bá»™) Â· `STORAGEREARRCB` (Ä‘Ă³ng thĂ¹ng).
        // Má»i khá»‘i lá»c `â€¦Status not in ('R','C')` á»Ÿ **cáº£ dĂ²ng láº«n Ä‘áº§u** chá»©ng tá»«.
        // đŸ”´ **BA Lá»–I Cá»¦A CHĂNH Há»† NGUá»’N â€” ghi nháº­n, khĂ´ng im láº·ng nhĂ¢n báº£n**:
        //   1. **`@CreatedDateLimit` KHĂ”NG BAO GIá»œ ÄÆ¯á»¢C THAY**: bá»‘n khá»‘i cĂ³ `and <Ä‘áº§u>.CreatedDate >=
        //      '@CreatedDateLimit'` (`:177034`, `:177067`, `:177098`, `:177129`) nhÆ°ng **khĂ´ng cĂ³ `Replace`
        //      nĂ o** cho nĂ³ (chá»‰ `zzzzClauseWhere_strFilterWhereClause` Ä‘Æ°á»£c thay, `:177257`) vĂ  nĂ³ **khĂ´ng
        //      náº±m trong** `alParamsCoupleSql` (chá»‰ `@nFilterRecordStart`, `@nFilterRecordEnd`, `@Today`,
        //      `@strBUPatternOfUser`). VĂ¬ bá»c **nhĂ¡y Ä‘Æ¡n**, SQL coi lĂ  **chuá»—i literal** â‡’ hoáº·c lá»—i convert
        //      datetime, hoáº·c (náº¿u cá»™t lÆ°u varchar) so chuá»—i luĂ´n FALSE â‡’ **bá»‘n khá»‘i tráº£ rá»—ng**.
        //      ÄĂºng há» lá»—i `[BAKE-PARAM-MIX]`. â‡’ Port **Bá»** Ä‘iá»u kiá»‡n (khĂ´ng bá»‹a má»‘c ngĂ y); má»Ÿ tham sá»‘
        //      `createdDateLimit` Ä‘á»ƒ Ă¡p má»‘c tháº­t khi nghiá»‡p vá»¥ chá»‘t.
        //   2. **`@strBUPatternOfUser` khai bĂ¡o nhÆ°ng KHĂ”NG DĂ™NG** trong SQL (grep toĂ n hĂ m: Ä‘Ăºng **1** hit lĂ 
        //      dĂ²ng khai bĂ¡o) â‡’ mĂ n nĂ y **khĂ´ng lá»c pháº¡m vi BU** chĂºt nĂ o â€” náº·ng hÆ¡n #B45 (á»Ÿ Ä‘Ă³ Ă­t ra cĂ³
        //      `left join` mang Ä‘iá»u kiá»‡n). Port tráº£ `outOfScopeCount` + cá» `enforceBuScope` Ä‘á»ƒ Ä‘o vĂ  chá»‘t sau.
        //   3. **Lá»—i gĂµ á»Ÿ client** (`SalesService.cs:14541`): nhĂ¡nh gá»™p "khĂ´ng chá»n loáº¡i chá»©ng tá»«" viáº¿t
        //      `RetrieveOrderNo like '%@<sá»‘>%'` â€” **thá»«a kĂ½ tá»± `@`**, ba nhĂ¡nh kia Ä‘Ăºng â‡’ tĂ¬m theo sá»‘ chá»©ng tá»«
        //      **khĂ´ng bao giá» ra Lá»†NH THU Há»’I**. Port theo **Ă½ Ä‘á»‹nh** (bá» `@`), nĂªu á»Ÿ `sourceBugs`.

        // ===== #B47 TĂŒM VIN Äá»‚ Táº O YCVT Ná»˜I Bá»˜ â€” `Car_VIN_Get_RearTransReq_New20181119` =====
        // (`FrmSearchVinRearTransReq`.) Trace LIVE: `salesSv.SearchVinForRearTransReq`
        //   (`SalesService.cs:15649`) â†’ WS `Car_VIN_Get_RearTransReq` (`WSHTC.asmx.cs:61611`) â†’
        //   `_biz.Car_VIN_Get_RearTransReq_New20181119` (`Biz.HTC.WH.cs:175606`, **Vá» Bá»ŒC**) â†’
        //   **`Car_VIN_Get_RearTransReqX_New20181119`** (`:175868`) â€” SQL tháº­t.
        // đŸ”´ **ÄIá»€U KIá»†N LĂ•I** (`:175997-176001`), chĂº thĂ­ch nguyĂªn vÄƒn cá»§a nguá»“n:
        //    *"20170425 Chá»‰ táº¡o YCVT Ná»™i bá»™ cho Lá»‡nh Ä‘iá»u chuyá»ƒn A2"* â€”
        //    `left join Sto_StorageRearrangeDetail ssrd on t.Vin = ssrd.VIN and ssrd.RearrangeDtlStatus in ('A2')`
        //    **cá»™ng** `where â€¦ and ssrd.StorageRearrangeNo is not null`.
        //    â ï¸ `left join` + `is not null` á»Ÿ `where` = **INNER JOIN thá»±c cháº¥t**: xe **báº¯t buá»™c** pháº£i cĂ³ dĂ²ng
        //    lá»‡nh Ä‘iá»u chuyá»ƒn Ä‘ang á»Ÿ **"A2"** má»›i ra káº¿t quáº£. Äá»c má»—i má»‡nh Ä‘á» `on` mĂ  bá» `where` sáº½ port sai
        //    thĂ nh "cĂ³ thĂ¬ láº¥y, khĂ´ng cĂ³ váº«n ra".
        // đŸ”´ **`@strBUPatternOfUser` khai bĂ¡o nhÆ°ng KHĂ”NG DĂ™NG** (grep toĂ n hĂ m: Ä‘Ăºng **1** hit = dĂ²ng khai bĂ¡o)
        //    â€” **ca thá»© ba liĂªn tiáº¿p** cĂ¹ng khuĂ´n (#B45 `left join` vĂ´ hiá»‡u, #B46 bá» quĂªn háº³n, nay láº¡i bá» quĂªn).
        //    Port tráº£ `outOfScopeCount` + cá» `enforceBuScope`; **khĂ´ng tá»± bá»‹t**, cáº§n nghiá»‡p vá»¥ chá»‘t.
        // đŸ”´ `order by cv.VIN`; `MyCount` Ä‘áº¿m trĂªn `#tbl_Car_VIN_Final` (**sau** khi Ä‘Ă£ Ă¡p má»i Ä‘iá»u kiá»‡n).

        // ===== #B48 TĂŒM VIN Äá»‚ Láº¬P HOĂ ÄÆ N HTC â€” `Car_VIN_Get_Plus_WH_New20190816` =====
        // (`FrmSearchVinForHTCInvoice`.) Trace LIVE: `salesSv.SearchVinForInvoice` (`SalesService.cs:15117`)
        //   â†’ WS `Car_VIN_Get_Plus_WH` (`WSHTC.asmx.cs:61530`) â†’ `_biz.Car_VIN_Get_Plus_WH_New20190816`
        //   (`HDDTIntergration/BizHTC.HDDTIntergration.cs:11426`, **Vá» Bá»ŒC**) â†’
        //   **`Car_VIN_Get_PlusX_New20190816`** (`:10630`) â€” SQL tháº­t.
        //   â ï¸ Báº£n cháº¿t cĂ¹ng há»: `DataWH/Delete.Biz.HTC.WH.My.cs:3748` (`Car_VIN_Get_PlusX_New20181119`).
        //   đŸ“Œ ÄĂ¢y Ä‘Ăºng lĂ  **twin ÄĂNG** Ä‘Ă£ chá»‘t trong sá»• (`Car_VIN_Get_Plus_WH`, trace tá»« form) â€” **khĂ´ng**
        //      pháº£i `CarCarGet_ForTCGInvoiceSpecial`/`Car_VIN_GetForTCGInvoice` (báº«y map theo tĂªn Ä‘Ă£ gáº·p).
        // đŸ”´ HAI má»‡nh Ä‘á» Ä‘áº·c thĂ¹, báº­t/táº¯t theo cá» (`:10778-10788`):
        //   Â· `strFlagAdj` â‡’ **xe Cáº¦N hoĂ¡ Ä‘Æ¡n ÄIá»€U CHá»ˆNH**:
        //     `vtcgid_root.HTCStatusDetail in ('F')` **vĂ ** `(cc.UnitPriceActual âˆ’ IsNull(cc.TInvoicePrice,0.0)) != 0`
        //     **vĂ ** `(cc.FlagInvoiceAdj is null or cc.FlagInvoiceAdj = '1')`.
        //     đŸ”´ Váº¿ cuá»‘i cháº¥p nháº­n **NULL**; port theo pháº£n xáº¡ `== "1"` sáº½ **loáº¡i nháº§m toĂ n bá»™ xe chÆ°a Ä‘áº·t cá»**.
        //     đŸ”´ `vtcgid_root` chá»‰ tĂ­nh hoĂ¡ Ä‘Æ¡n gá»‘c: `SourceInvoiceCode in ('INVOICEREPLACE','INVOICEROOT')`
        //        vĂ  `VatHTCStatus not in ('R','C')`, dĂ²ng `HTCStatusDetail not in ('R','C')`.
        //   Â· `strFlagInvoiceAdj_P` (khi **khĂ´ng** láº¥y nhĂ³m chá») â‡’ `and vtcgi_p.HTCInvoiceCode is null`:
        //     **loáº¡i** xe Ä‘Ă£ cĂ³ hoĂ¡ Ä‘Æ¡n ÄIá»€U CHá»ˆNH Ä‘ang chá» â€” `vtcgid_p.HTCStatusDetail in ('P')` +
        //     `vtcgi_p.SourceInvoiceCode in ('INVOICEADJ')` + `VatHTCStatus in ('P')`.
        // đŸ”´ `@strBUPatternOfUser` **khai bĂ¡o nhÆ°ng KHĂ”NG DĂ™NG** â€” **ca thá»© TÆ¯** liĂªn tiáº¿p (#B45/#B46/#B47/#B48).
        //    Tráº£ `outOfScopeCount` + cá» `enforceBuScope`; khĂ´ng tá»± bá»‹t.
        // â ï¸ Ná»¢ CĂ“ NHĂƒN: nguá»“n cĂ²n ~10 `left join` lĂ m giĂ u (TKHQ, packing list, LC, ÄNGT, lá»‡nh giao, biĂªn báº£n
        //    giao `#tblmaxDlv`â€¦). Endpoint nĂ y tráº£ **khá»‘i lĂµi + tráº¡ng thĂ¡i hoĂ¡ Ä‘Æ¡n**; cĂ¡c cá»™t lĂ m giĂ u chÆ°a port.

        // ===== #B49 TĂŒM VIN TRONG KHO PDI â€” `DMS_PDI_VIN_Get_New20181115` (`FrmSearchVinForPL`) =====
        // Trace LIVE: `salesSv.PDI_VIN_Get` (`SalesService.cs:29073`) â†’ WS `PDI_VIN_Get`
        //   (`WSHTC.asmx.cs:54922`) â†’ **`_biz.DMS_PDI_VIN_Get_New20181115`**
        //   (`MMSIntergration/BizHTC.MMSIntergration.PDIVIN.cs:891`) â†’ **`PDI_VIN_GetX`** (`:563`).
        // đŸ”´ **BáºªY "Báº¢N Má»I HÆ N KHĂ”NG PHáº¢I Báº¢N Sá»NG"**: cĂ¹ng file cĂ³ `DMS_PDI_VIN_Get_New20190214` (`:1037`)
        //    gá»i `PDI_VIN_GetX_New20181119` â€” **tĂªn má»›i hÆ¡n** nhÆ°ng **WS KHĂ”NG gá»i**. WS gá»i `_New20181115`.
        //    Chá»n theo "háº­u tá»‘ ngĂ y lá»›n hÆ¡n" lĂ  **sai twin**; pháº£i Ä‘á»c thĂ¢n WS (luáº­t trace Ä‘Ă£ cĂ³).
        //    Báº£n `_New20181119` cá»§a `GetX` lĂ  báº£n mĂ  **WS WH** dĂ¹ng (`PDI_VIN_GetWH` â†’ `PDI_VIN_GetWH_New20181119`).
        // đŸ”´ **Báº¢Y bá»™ lá»c, ba hĂ¬nh dáº¡ng** (`SalesService.cs:29087-29113`):
        //    `"in"` cho `VIN` Â· LIKE `%â€¦%` cho `OrderNoMMSDelivery`, `OrderNoMMS` Â·
        //    `"="` cho `OrdCategoryTypeMMS`, `OrdMonthMMSDelivery`, `OrdCategoryTypeMMSDelivery`, `PDIStorageStatus`.
        //    â ï¸ `VIN` dĂ¹ng **"in"**, KHĂ”NG pháº£i LIKE â€” port thĂ nh `Contains` lĂ  **ná»›i lá»ng** bá»™ lá»c.
        // đŸ”´ PhĂ¢n trang `identity(bigint,0,1) MyIdxSeq` trĂªn `select distinct pdiv.VIN`, `order by pdiv.VIN asc`;
        //    `MyCount` Ä‘áº¿m trĂªn `#tbl_PDI_VIN_Draft` (**trÆ°á»›c** khi cáº¯t trang).
        // â ï¸ Ná»¢ CĂ“ NHĂƒN: `PDIStorageStatus` á»Ÿ MiniHTC náº±m trĂªn `HtmvPdiDtl`, **khĂ´ng** trĂªn `StoragePdiVin`
        //    (nguá»“n cĂ³ cá»™t nĂ y ngay trong `PDI_VIN`) â‡’ bá»™ lá»c thá»© 7 **chÆ°a dĂ¹ng Ä‘Æ°á»£c**: tráº£ **400 cĂ³ nhĂ£n**,
        //    KHĂ”NG nháº­n-rá»“i-bá»-qua (luáº­t "khĂ´ng lá»c im láº·ng").
        app.MapGet("/api/pdivins/search", async (
            AppDbContext db, ITenantContext t,
            string? vin, string? orderNoMMSDelivery, string? orderNoMMS,
            string? ordCategoryTypeMMS, string? ordMonthMMSDelivery, string? ordCategoryTypeMMSDelivery,
            string? pdiStorageStatus, int? recordStart, int? recordCount) =>
        {
            var start = recordStart ?? 0;
            var count = recordCount ?? 200;

            var q = db.StoragePdiVins.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(pdiStorageStatus)) { var k = pdiStorageStatus.Trim(); q = q.Where(x => x.PDIStorageStatus == k); }
            // đŸ”´ `VIN` dĂ¹ng "in" â€” danh sĂ¡ch, so Báº°NG; khĂ´ng pháº£i LIKE.
            if (!string.IsNullOrWhiteSpace(vin))
            {
                var set = vin.Split(',').Select(s => s.Trim().ToUpperInvariant()).Where(s => s.Length > 0).ToHashSet();
                q = q.Where(x => set.Contains(x.VIN));
            }
            if (!string.IsNullOrWhiteSpace(orderNoMMSDelivery))
            { var k = orderNoMMSDelivery.Trim(); q = q.Where(x => x.OrderNoMMSDelivery != null && x.OrderNoMMSDelivery.Contains(k)); }
            if (!string.IsNullOrWhiteSpace(orderNoMMS))
            { var k = orderNoMMS.Trim(); q = q.Where(x => x.OrderNoMMS != null && x.OrderNoMMS.Contains(k)); }
            if (!string.IsNullOrWhiteSpace(ordCategoryTypeMMS))
            { var k = ordCategoryTypeMMS.Trim(); q = q.Where(x => x.OrdCategoryTypeMMS == k); }
            if (!string.IsNullOrWhiteSpace(ordMonthMMSDelivery))
            { var k = ordMonthMMSDelivery.Trim(); q = q.Where(x => x.OrdMonthMMSDelivery == k); }
            if (!string.IsNullOrWhiteSpace(ordCategoryTypeMMSDelivery))
            { var k = ordCategoryTypeMMSDelivery.Trim(); q = q.Where(x => x.OrdCategoryTypeMMSDelivery == k); }

            // `MyCount` Ä‘áº¿m TRÆ¯á»C khi cáº¯t trang; `order by pdiv.VIN asc`.
            var all = await q.OrderBy(x => x.VIN).AsNoTracking().ToListAsync();
            var myCount = all.Select(x => x.VIN).Distinct().Count();
            var page = all.Skip(start).Take(count).ToList();

            // Khá»‘i lĂ m giĂ u: `Mst_CarSpec` Â· `Mst_CarColor` (khoĂ¡ **cáº·p** ModelCode+ColorCode) Â· `Mst_CarModel`.
            var specs = await db.CarSpecs.Where(s => s.OrgId == t.OrgId).Select(s => new { s.SpecCode, s.SpecDesc, s.ModelCode }).ToListAsync();
            var models = await db.CarModelStds.Where(m => m.OrgId == t.OrgId).Select(m => new { m.ModelCode, m.ModelName }).ToListAsync();
            var colors = await db.MstCarColors.Where(c => c.OrgId == t.OrgId).Select(c => new { c.ModelCode, c.ColorCode, c.ColorExtNameVN, c.ColorIntNameVN }).ToListAsync();

            var items = page.Select(x =>
            {
                var sp = specs.FirstOrDefault(s => s.SpecCode == x.SpecCode);
                var mo = models.FirstOrDefault(m => m.ModelCode == x.ModelCode);
                // đŸ”´ `Mst_CarColor` khoĂ¡ theo Cáº¶P (ModelCode, ColorCode) â€” tra chá»‰ theo ColorCode lĂ  sai báº£ng master.
                var co = colors.FirstOrDefault(c => c.ModelCode == x.ModelCode && c.ColorCode == x.ColorCode);
                return new
                {
                    pdivVIN = x.VIN, pdivModelCode = x.ModelCode, pdivSpecCode = x.SpecCode, pdivColorCode = x.ColorCode,
                    pdivOrderNoMMS = x.OrderNoMMS, pdivOrderNoMMSDelivery = x.OrderNoMMSDelivery,
                    pdivOrdCategoryTypeMMS = x.OrdCategoryTypeMMS, pdivOrdMonthMMSDelivery = x.OrdMonthMMSDelivery,
                    pdivOrdCategoryTypeMMSDelivery = x.OrdCategoryTypeMMSDelivery,
                    pdivEngineNo = x.EngineNo, pdivKeyNo = x.KeyNo, pdivAVNSerialNo = x.AVNSerialNo,
                    pdivBatteryNo = x.BatteryNo, pdivFinishDTime = x.FinishDTime, pdivFlagActive = x.FlagActive, pdivPDIStorageStatus = x.PDIStorageStatus,
                    mcsSpecDescription = sp?.SpecDesc, mcmModelName = mo?.ModelName,
                    mccColorNameVN = co is null ? null : $"{co.ColorExtNameVN}/{co.ColorIntNameVN}"
                };
            }).ToList();

            return Results.Ok(new
            {
                myCount, recordStart = start, recordCount = count, count = items.Count, items,
                filterShapes = "'in': VIN Â· LIKE: OrderNoMMSDelivery, OrderNoMMS Â· '=': OrdCategoryTypeMMS, OrdMonthMMSDelivery, OrdCategoryTypeMMSDelivery, PDIStorageStatus",
                twinNote = "WS gá»i DMS_PDI_VIN_Get_New20181115 â†’ PDI_VIN_GetX. Báº£n _New20190214 (:1037) TĂN Má»I HÆ N nhÆ°ng KHĂ”NG Ä‘Æ°á»£c WS gá»i â€” chá»n theo háº­u tá»‘ ngĂ y lĂ  sai twin.",
                debt = "ÄĂƒ TRáº¢ Ná»¢: PDIStorageStatus lá»c vĂ  tráº£ Ä‘á»§ qua StoragePdiVin.PDIStorageStatus."
            });
        }).RequireAuthorization();

        app.MapGet("/api/vins/for-htc-invoice", async (
            AppDbContext db, ITenantContext t,
            string? vin, string? specCode, string? modelCode, string? colorCode, string? dealerCode,
            string? flagAdj, string? getFlagInvoiceAdjPending,
            string? buPattern, string? enforceBuScope, int? recordStart, int? recordCount) =>
        {
            var start = recordStart ?? 0;
            var count = recordCount ?? 200;
            var pattern = string.IsNullOrWhiteSpace(buPattern) ? null : buPattern.Trim().TrimEnd('%').ToUpperInvariant();

            var cars = await db.CarVinMasters.Where(c => c.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            string? U(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim().ToUpperInvariant();
            var fVin = U(vin);
            if (fVin is not null) cars = cars.Where(c => c.VIN.ToUpperInvariant().Contains(fVin)).ToList();
            if (!string.IsNullOrWhiteSpace(specCode)) { var set = specCode.Split(',').Select(s => s.Trim()).ToHashSet(); cars = cars.Where(c => set.Contains(c.SpecCode ?? "")).ToList(); }
            if (!string.IsNullOrWhiteSpace(modelCode)) { var set = modelCode.Split(',').Select(s => s.Trim()).ToHashSet(); cars = cars.Where(c => set.Contains(c.ModelCode ?? "")).ToList(); }
            if (!string.IsNullOrWhiteSpace(colorCode)) { var set = colorCode.Split(',').Select(s => s.Trim()).ToHashSet(); cars = cars.Where(c => set.Contains(c.ColorCode ?? "")).ToList(); }
            if (!string.IsNullOrWhiteSpace(dealerCode)) cars = cars.Where(c => c.DealerCode == dealerCode.Trim().ToUpperInvariant()).ToList();

            var vinSet = cars.Select(c => c.VIN).ToHashSet();
            // #348 Ä‘á»c báº£n CHUáº¨N VatInvoices/VatInvoiceCars (song sinh VatHtcInvoice* khĂ´ng cĂ³ writer â‡’ guard nĂ y tá»«ng cháº¿t cĂ¢m).
            var invDtls = await (from c in db.VatInvoiceCars join hh in db.VatInvoices on c.VatInvoiceId equals hh.Id
                                 where c.OrgId == t.OrgId && vinSet.Contains(c.VIN)
                                 select new { hh.HTCInvoiceCode, c.VIN, c.HTCStatusDetail }).ToListAsync();
            var invCodes = invDtls.Select(x => x.HTCInvoiceCode).Distinct().ToList();
            var invHeads = await db.VatInvoices.Where(h => h.OrgId == t.OrgId && invCodes.Contains(h.HTCInvoiceCode)).AsNoTracking().ToListAsync();

            // `vtcgid_root` + `vtcgi_Root`: hoĂ¡ Ä‘Æ¡n Gá»C/THAY THáº¾ cĂ²n sá»‘ng.
            var rootByVin = (from d in invDtls.Where(d => d.HTCStatusDetail != "R" && d.HTCStatusDetail != "C")
                             join h in invHeads.Where(h => (h.SourceInvoiceCode == "INVOICEREPLACE" || h.SourceInvoiceCode == "INVOICEROOT")
                                                           && h.VatHTCStatus != "R" && h.VatHTCStatus != "C")
                                  on d.HTCInvoiceCode equals h.HTCInvoiceCode
                             select new { d.VIN, d.HTCStatusDetail, h.HTCInvoiceCode, h.SourceInvoiceCode, h.VatHTCStatus })
                            .GroupBy(x => x.VIN).ToDictionary(g => g.Key, g => g.ToList());

            // `vtcgid_p` + `vtcgi_p`: hoĂ¡ Ä‘Æ¡n ÄIá»€U CHá»ˆNH Ä‘ang CHá»œ.
            var adjPendingVins = (from d in invDtls.Where(d => d.HTCStatusDetail == "P")
                                  join h in invHeads.Where(h => h.SourceInvoiceCode == "INVOICEADJ" && h.VatHTCStatus == "P")
                                       on d.HTCInvoiceCode equals h.HTCInvoiceCode
                                  select d.VIN).ToHashSet();

            var rows = cars.AsEnumerable();

            // `zzzzClauseWhere_strFlagAdj` â€” chá»‰ Ă¡p khi báº­t cá».
            if (flagAdj == "1")
                rows = rows.Where(c =>
                    rootByVin.TryGetValue(c.VIN, out var rs) && rs.Any(r => r.HTCStatusDetail == "F")
                    && ((c.UnitPriceActual ?? 0m) - (c.TInvoicePrice ?? 0m)) != 0m
                    && (c.FlagInvoiceAdj is null || c.FlagInvoiceAdj == "1"));   // đŸ”´ NULL cÅ©ng há»£p lá»‡

            // `zzzzClauseWhere_strFlagInvoiceAdj_P` â€” khi KHĂ”NG láº¥y nhĂ³m chá» thĂ¬ LOáº I xe Ä‘Ă£ cĂ³ HÄ Ä‘iá»u chá»‰nh chá».
            if (getFlagInvoiceAdjPending != "1")
                rows = rows.Where(c => !adjPendingVins.Contains(c.VIN));

            var list = rows.ToList();

            var dealers = await db.Dealers.Where(d => d.OrgId == t.OrgId).Select(d => new { d.DealerCode, d.BUCode }).ToListAsync();
            bool InScope(string? dc)
            {
                if (pattern is null) return true;
                var dl = dealers.FirstOrDefault(z => z.DealerCode == dc);
                return dl is not null && (dl.BUCode ?? "").ToUpperInvariant().StartsWith(pattern);
            }
            var outOfScopeCount = list.Count(c => !InScope(c.DealerCode));
            if (enforceBuScope == "1") list = list.Where(c => InScope(c.DealerCode)).ToList();

            list = list.OrderBy(c => c.VIN, StringComparer.Ordinal).ToList();
            var myCount = list.Count;

            // Láº¥y dá»¯ liá»‡u enriching cho PackingList, LC, TKHQ
            var plNos = list.Where(c => c.PackingListNo != null).Select(c => c.PackingListNo!).Distinct().ToList();
            var packingLists = await db.PackingLists.Where(p => p.OrgId == t.OrgId && plNos.Contains(p.PLNo))
                .Select(p => new { p.PLNo, p.LcNo, p.PortCode, p.ShippingDateStart, p.ShippingDateEnd, p.ShippingDateEndExpected, p.LogLUDateTime, p.LogLUBy }).ToListAsync();
            var lcNos = packingLists.Where(p => p.LcNo != null).Select(p => p.LcNo).Distinct().ToList();
            var lcs = await db.CtLcs.Where(l => l.OrgId == t.OrgId && lcNos.Contains(l.LCNo))
                .Select(l => new { l.LCNo, l.BankName, l.ContractNo }).ToListAsync();
            var decNos = list.Where(c => c.DeclarationNo != null).Select(c => c.DeclarationNo!).Distinct().ToList();
            var tkhqs = await db.CtTkhqs.Where(k => k.OrgId == t.OrgId && decNos.Contains(k.DeclarationNo))
                .Select(k => new { k.DeclarationNo, k.OpenDate, k.TaxPaymentDate }).ToListAsync();

            var items = list.Skip(start).Take(count).Select(c =>
            {
                var pl = c.PackingListNo is null ? null : packingLists.FirstOrDefault(p => p.PLNo == c.PackingListNo);
                var lc = pl is null ? null : lcs.FirstOrDefault(l => l.LCNo == pl.LcNo);
                var tk = c.DeclarationNo is null ? null : tkhqs.FirstOrDefault(k => k.DeclarationNo == c.DeclarationNo);

                return new
                {
                    cvVIN = c.VIN, cvModelCode = c.ModelCode, cvSpecCode = c.SpecCode, cvColorCode = c.ColorCode,
                    cvActualSpec = c.ActualSpec, cvEngineNo = c.EngineNo, cvStorageCodeCurrent = c.StorageCodeCurrent,
                    ccDealerCode = c.DealerCode, ccUnitPriceActual = c.UnitPriceActual,
                    ccTInvoicePrice = c.TInvoicePrice, ccFlagInvoiceAdj = c.FlagInvoiceAdj,
                    priceDiff = (c.UnitPriceActual ?? 0m) - (c.TInvoicePrice ?? 0m),
                    rootInvoices = rootByVin.TryGetValue(c.VIN, out var rs)
                        ? rs.Select(r => new { r.HTCInvoiceCode, r.SourceInvoiceCode, r.VatHTCStatus, r.HTCStatusDetail }).ToList()
                        : null,
                    hasPendingAdjInvoice = adjPendingVins.Contains(c.VIN),

                    ctplPackingListNo = pl?.PLNo, ctplLcNo = pl?.LcNo, ctplDeclarationNo = tk?.DeclarationNo,
                    ctplPortCode = pl?.PortCode, ctplShippingDateStart = pl?.ShippingDateStart,
                    ctplShippingDateEnd = pl?.ShippingDateEnd, ctplShippingDateEndExpected = pl?.ShippingDateEndExpected,
                    ctplCreatedDate = pl?.LogLUDateTime, ctplCreatedBy = pl?.LogLUBy,
                    bankName = lc?.BankName, contractNo = lc?.ContractNo, ctdOpenDate = tk?.OpenDate, cttTaxPaymentDate = tk?.TaxPaymentDate
                };
            }).ToList();

            return Results.Ok(new
            {
                myCount, recordStart = start, recordCount = count, count = items.Count, items,
                flagAdjApplied = flagAdj == "1", pendingAdjIncluded = getFlagInvoiceAdjPending == "1",
                flagAdjRule = "vtcgid_root.HTCStatusDetail='F' VĂ€ (UnitPriceActual âˆ’ IsNull(TInvoicePrice,0)) != 0 VĂ€ (FlagInvoiceAdj IS NULL OR ='1') â€” váº¿ cuá»‘i cháº¥p nháº­n NULL.",
                pendingAdjRule = "Khi khĂ´ng láº¥y nhĂ³m chá»: LOáº I xe cĂ³ hoĂ¡ Ä‘Æ¡n ÄIá»€U CHá»ˆNH Ä‘ang chá» (SourceInvoiceCode=INVOICEADJ, VatHTCStatus='P', dĂ²ng HTCStatusDetail='P').",
                outOfScopeCount, buScopeEnforced = enforceBuScope == "1",
                rbacQuirk = "@strBUPatternOfUser khai bao nhung KHONG DUNG trong SQL nguon - ca thu TU lien tiep (#B45/#B46/#B47/#B48).",
                debt = "ÄĂƒ TRáº¢ Ná»¢: Nguá»“n left join CT_TKHQ, CT_PackingList, CT_LC Ä‘Ă£ Ä‘Æ°á»£c bá»• sung dá»¯ liá»‡u enriching vĂ o output."
            });
        }).RequireAuthorization();


        // ===== #B50 TĂŒM VIN Äá»‚ Táº O YCVT ÄĂ“NG THĂ™NG â€” `Car_VIN_Get_RearCBTransReqDT_New20181119` =====
        // (`FrmSearchVinRearCBTransReqDT`.) Trace LIVE: `salesSv.SearchVinForRearCBTransReqDT`
        //   (`SalesService.cs:15804`) â†’ WS `Car_VIN_Get_RearCBTransReqDT` (`WSHTC.asmx.cs:61760`) â†’
        //   `_biz.Car_VIN_Get_RearCBTransReqDT_New20181119` (`Biz.HTC.WH.cs:176141`, **Vá» Bá»ŒC**) â†’
        //   **`Car_VIN_Get_RearCBTransReqDTX_New20181119`** (`:176403`) â€” SQL tháº­t.
        // đŸ”´ **ÄIá»€U KIá»†N LĂ•I** (`:176473-176474`): `and ssrd.StoRearCBNo is not null`
        //    **vĂ ** `and ssrd.RearCBDtlStatus in ('A')`.
        //    â ï¸ **KHĂC #B47 má»™t chá»¯**: bĂªn Ä‘iá»u chuyá»ƒn ná»™i bá»™ (`Sto_StorageRearrangeDetail`) Ä‘Ă²i **`'A2'`**,
        //    bĂªn Ä‘Ă³ng thĂ¹ng (`Sto_RearangeCBDetail`) Ä‘Ă²i **`'A'`**. Hai luá»“ng anh em **cá»‘ Ă½ khĂ¡c tráº¡ng thĂ¡i
        //    tiá»n Ä‘á»** â€” Ä‘á»«ng "Ä‘á»“ng bá»™ hoĂ¡ cho gá»n" (luáº­t `C0-quadringentesimusoctavus`).
        //    VĂ  nhÆ° #B47: `left join` + `is not null` á»Ÿ `where` = **INNER JOIN thá»±c cháº¥t**.
        // đŸ”´ `@strBUPatternOfUser` **khai bĂ¡o nhÆ°ng KHĂ”NG DĂ™NG** â€” **ca thá»© NÄ‚M** liĂªn tiáº¿p
        //    (#B45/#B46/#B47/#B48/#B50). Tráº£ `outOfScopeCount` + cá» `enforceBuScope`; khĂ´ng tá»± bá»‹t.

        // ===== #B51 TĂŒM VIN Láº¬P HOĂ ÄÆ N TCG ÄIá»€U CHá»ˆNH â€” `Car_VIN_GetForTCGInvoice` =====
        // (`FrmSearchVinForTCGInvoice`, nhĂ¡nh `_type == typeInvoiceAdj`, `:430`.)
        // đŸ”´ **BáºªY OVERLOAD â€” suĂ½t káº¿t luáº­n sai**: `SalesService` cĂ³ **HAI** hĂ m cĂ¹ng tĂªn `SearchVinForTCGInvoice`:
        //    `:14985` **bá»‹ comment TOĂ€N Bá»˜** (chá»¯ kĂ½ ~20 tham sá»‘) vĂ  `:15538` **CĂ’N Sá»NG** (chá»¯ kĂ½ 10 tham sá»‘).
        //    Form gá»i báº£n 10 tham sá»‘. Grep tháº¥y báº£n Ä‘áº§u bá»‹ comment mĂ  káº¿t luáº­n "mĂ n cháº¿t" lĂ  **SAI** â€”
        //    pháº£i Ä‘á»‘i chiáº¿u **chá»¯ kĂ½** á»Ÿ chá»— gá»i vá»›i tá»«ng overload.
        //    đŸ“Œ Sá»• ghi `Car_VIN_GetForTCGInvoice` lĂ  "báº«y map theo tĂªn"; á»Ÿ Ä‘Ă¢y **trace tá»« form** cho tháº¥y nĂ³
        //       **Ä‘Ăºng lĂ  twin** cá»§a nhĂ¡nh nĂ y â€” báº«y náº±m á»Ÿ viá»‡c map bá»«a, khĂ´ng pháº£i á»Ÿ báº£n thĂ¢n tĂªn hĂ m.
        // đŸ”´ `FlagisHTC` lá»c trĂªn **Cáº¢ HAI** báº£ng cĂ¹ng lĂºc: `Car_VIN.FlagisHTC` **vĂ ** `VAT_TCGInvoice.FlagisHTC`
        //    (`:15553-15554`) â€” lá»c thiáº¿u má»™t bĂªn lĂ  **ná»›i lá»ng** bá»™ lá»c. Cáº£ hai cá»™t Ä‘á»u **thiáº¿u á»Ÿ port**, Ä‘Ă£ thĂªm Â§12.
        // đŸ”´ `VAT_TCGInvoiceDetail.TCGStatusDetail in ('F')` (`:15592`) â€” chá»‰ xe Ä‘Ă£ cĂ³ hoĂ¡ Ä‘Æ¡n TCG **hoĂ n táº¥t**.
        // đŸ”´ Bá»™ lá»c `Car_DocReqList`: `DRListCode` **LIKE**, `CreatedDate` **khoáº£ng**, `TypeCRR` **"in"**;
        //    `VAT_TCGInvoice.TCGInvoiceDate` **khoáº£ng**; `Car_Car.DealerCode` **"in"**.
        // â ï¸ **DĂ’NG COMMENT, KHĂ”NG PORT**: `//sbSql.Append(" and ((Car_VIN.TCGUnitPrice -
        //    VAT_TCGInvoiceDetail.TCGUnitPrice) > 0)")` (`:15593`) â€” Ä‘iá»u kiá»‡n "giĂ¡ lá»‡ch dÆ°Æ¡ng" Ä‘Ă£ bá»‹ rem.

        // ===== #B52 TĂŒM VIN Tá»”NG QUĂT â€” `Car_VIN_Get_New20181119` (`FrmSearchVin`, `FrmSearchVinForCBreq`) =====
        // Trace LIVE: `salesSv.SearchVinlistDetail` (`SalesService.cs:14308`) â†’ WS `Car_VIN_Get`
        //   (`WSHTC.asmx.cs:61154`) â†’ `_biz.Car_VIN_Get_New20181119` (`Biz.HTC.WH.cs:61158`, **Vá» Bá»ŒC**)
        //   â†’ **`Car_VIN_GetX`** (`:61411`) â€” SQL tháº­t. â ï¸ HĂ m `GetX` nĂ y **khĂ´ng cĂ³ háº­u tá»‘ ngĂ y** dĂ¹ hĂ m bao
        //   cĂ³ (`_New20181119`) â€” tra theo háº­u tá»‘ sáº½ khĂ´ng tháº¥y (luáº­t `C0-â€¦decimusquintus`).
        // đŸ”´ **BA cá»™t DáºªN XUáº¤T** cá»§a nguá»“n, port Ä‘Ăºng cĂ´ng thá»©c (khĂ´ng tá»± cháº¿):
        //   1. **`FlagIsOnWay`** â€” *"Ä‘Ă¡nh dáº¥u xe Ä‘ang á»Ÿ kho hay Ä‘ang trĂªn Ä‘Æ°á»ng"*:
        //      `sdm.FDlvMnStatus = 'A'` **vĂ ** `sdm.TDlvMnStatus = 'P'` **vĂ **
        //      (`sdm.DlvEndDate is null` **hoáº·c** `sdm.DlvEndDate > getdate()`) â‡’ `N'Y'`, ngÆ°á»£c láº¡i `N'N'`.
        //      đŸ”´ BiĂªn báº£n dĂ¹ng Ä‘á»ƒ xĂ©t lĂ  **biĂªn báº£n Má»I NHáº¤T theo VIN**: `#tblmaxDlv` =
        //      `select max(dlv.DlvMnNo), dlv.VIN â€¦ group by dlv.vin` â€” **khĂ´ng** pháº£i biĂªn báº£n báº¥t ká»³.
        //      â ï¸ `max(DlvMnNo)` lĂ  **max theo CHUá»–I mĂ£**, khĂ´ng pháº£i theo ngĂ y â€” port Ä‘Ăºng nhÆ° váº­y.
        //   2. **`src_RearCBStatus`** â€” tráº¡ng thĂ¡i Ä‘Ă³ng thĂ¹ng: `select top 1 src.RearCBStatus â€¦ where
        //      srcdt.VIN = t.VIN order by src.CreatedDate desc` â‡’ **báº£n ghi Ä‘Ă³ng thĂ¹ng Má»I NHáº¤T theo ngĂ y táº¡o**.
        //   3. **`COYear`** (`20190507`): `case when (cv.CODate = '' or cv.CODate is null) then null
        //      else Convert(varchar(4), cv.CODate) + '-01' + '-01' end`.
        //      đŸ”´ Nguá»“n **KHĂ”NG** láº¥y `year(CODate)`: nĂ³ `Convert(varchar(4), â€¦)` â€” vá»›i cá»™t datetime, SQL Server
        //      cáº¯t **4 kĂ½ tá»± Ä‘áº§u cá»§a chuá»—i ngĂ y**, khĂ´ng pháº£i nÄƒm. Port giá»¯ nguyĂªn ngá»¯ nghÄ©a "4 kĂ½ tá»± Ä‘áº§u" vĂ 
        //      ghĂ©p `-01-01`; náº¿u cá»™t lÆ°u `yyyy-â€¦` thĂ¬ káº¿t quáº£ trĂ¹ng nÄƒm, nhÆ°ng **khĂ´ng suy diá»…n** thay nguá»“n.
        // đŸ”´ `@strBUPatternOfUser` khai bĂ¡o nhÆ°ng **KHĂ”NG DĂ™NG** â€” **ca thá»© SĂU** liĂªn tiáº¿p.
        // â ï¸ Ná»¢ CĂ“ NHĂƒN: nguá»“n cĂ²n nhiá»u `left join` lĂ m giĂ u (CT_TKHQ/CT_PackingList/CT_LC/Mst_*) vĂ  cá»™t
        //    `TOTAL = 1.0`; endpoint tráº£ khá»‘i lĂµi + ba cá»™t dáº«n xuáº¥t trĂªn.

        // ===== #B53 TĂŒM YĂU Cáº¦U ÄĂ“NG THĂ™NG & Lá»†NH ÄIá»€U CHUYá»‚N ÄĂ“NG THĂ™NG (`FrmSearchVinForCBreq`) =====
        // Hai hĂ m tĂ¬m cá»§a cĂ¹ng má»™t mĂ n, port chung má»™t lÆ°á»£t:
        //   (1) `salesSv.Sto_CBReqGet` (`SalesService.cs:27897`) â†’ WS `Sto_CBReq_Get` (`WSHTC.asmx.cs:71185`)
        //       â†’ `_biz.Sto_CBReq_Get_New20181119` (`Biz.HTC.WH.cs:115485`, **Vá» Bá»ŒC**)
        //       â†’ **`Sto_CBReqGet_GetX_New20181119`** (`:115753`).
        //       đŸ”´ **BáºªY TĂN `#region`**: khá»‘i Ä‘Æ°á»£c Ä‘áº·t tĂªn `// Sto_CBReq_GetX_New20181119` (`:115548`) nhÆ°ng
        //          hĂ m tháº­t Ä‘Æ°á»£c gá»i lĂ  **`Sto_CBReqGet_GetX_New20181119`** (thá»«a "Get"). Grep theo tĂªn region
        //          sáº½ **khĂ´ng tĂ¬m tháº¥y Ä‘á»‹nh nghÄ©a** vĂ  dá»… káº¿t luáº­n nháº§m "hĂ m khĂ´ng tá»“n táº¡i".
        //   (2) `salesSv.Sto_RearrangeCBGet` (`:28314`) â†’ WS `Sto_RearrangeCB_Get` (`:65635`)
        //       â†’ `_biz.Sto_RearrangeCB_Get_New20181119` â†’ **`Sto_RearrangeCB_GetX_New20181119`** (`:117568`).
        // đŸ”´ Cáº£ hai cĂ¹ng khuĂ´n: `#tbl_â€¦_Draft` gáº¯n `identity(bigint,0,1) MyIdxSeq` trĂªn `select distinct <mĂ£>`,
        //    `order by <mĂ£>`; `MyCount` Ä‘áº¿m **trÆ°á»›c** khi cáº¯t trang; `#tbl_â€¦_Filter` cáº¯t theo `MyIdxSeq`;
        //    khá»‘i tráº£ vá» `order by t.MyIdxSeq asc` (**giá»¯ Ä‘Ăºng thá»© tá»± trang**, khĂ´ng sáº¯p láº¡i).
        // đŸ”´ Chuá»—i join cá»§a (1): `Sto_CBReq` âŸµ `Sto_CBReqDetail` âŸµ `Car_VIN` âŸµ `Car_Car`, **toĂ n `left join`**
        //    â‡’ yĂªu cáº§u **chÆ°a cĂ³ dĂ²ng nĂ o váº«n ra** (khĂ¡c cĂ¡c mĂ n dĂ¹ng `inner join Car_VIN` nhÆ° #B45/#B16).
        // đŸ”´ `@strBUPatternOfUser` khai bĂ¡o nhÆ°ng **KHĂ”NG DĂ™NG** â€” **ca thá»© Báº¢Y**.

        // ===== #B54 BĂO CĂO NHáº¬Pâ€“XUáº¤Tâ€“Tá»’N **THáº¾ CHáº¤P** TRONG Ká»² â€” `Rpt_NhapXuatTonTrongKy_New20190213` =====
        // (`FrmNhapXuatTon`.) Trace LIVE: `ReportService.cs:4668` â†’ WS `Rpt_NhapXuatTonTrongKy`
        //   (`WSHTC.asmx.cs:45014`) â†’ **`_biz.Rpt_NhapXuatTonTrongKy_New20190213`** (`BizHTC.Report.cs:21404`);
        //   SQL á»Ÿ `TERP.BizHTC.SQLQuery/RptSQLQuery.cs:10600`.
        //   â ï¸ Báº£n cháº¿t: `BizHTC.Report - Copy.cs:22882` (file **ngoĂ i csproj**), `Delete.BizHTC.Report.cs:223341`
        //      vĂ  `:223730`. Báº£n `_WH_New2019213` (`Biz.HTC.WH.cs:148888`) â€” chĂº Ă½ **thiáº¿u sá»‘ 0**: `2019213`.
        // đŸ”´ **KHĂ”NG PHáº¢I KHO Váº¬T LĂ**: bá»‘n khá»‘i Ä‘á»u lá»c trĂªn **tháº¿ cháº¥p ngĂ¢n hĂ ng** cá»§a `Car_VIN`, khĂ´ng pháº£i
        //    nháº­p/xuáº¥t kho xe. Äáº·t tĂªn endpoint theo nghÄ©a tháº­t Ä‘á»ƒ lÆ°á»£t sau khĂ´ng nháº§m vá»›i tá»“n kho.
        // đŸ”´ Äiá»u kiá»‡n chung cá»§a **cáº£ bá»‘n** khá»‘i: `MortageBankCode is not null AND <> ''` **vĂ **
        //    `DocumentsStatus = 'A'`. Bá»‘n khá»‘i khĂ¡c nhau á»Ÿ má»‘c ngĂ y:
        //    Â· **Äáº§u ká»³**: `MortageStartDate < @From` âˆ§ (`MortageEndDate > @From` âˆ¨ null âˆ¨ `''`)
        //    Â· **TÄƒng**  : `MortageStartDate` âˆˆ [`@From`, `@To`]
        //    Â· **Giáº£m**  : `MortageStartDate` khĂ´ng rá»—ng âˆ§ `MortageEndDate` âˆˆ [`@From`, `@To`]
        //    Â· **Cuá»‘i ká»³**: `MortageStartDate` khĂ´ng rá»—ng âˆ§ (`MortageEndDate is null` âˆ¨ `''`)
        //      đŸ”´ **Cuá»‘i ká»³ KHĂ”NG dĂ¹ng `@To`** â€” nĂ³ lĂ  "cĂ²n tháº¿ cháº¥p tĂ­nh Ä‘áº¿n HIá»†N Táº I", khĂ´ng pháº£i táº¡i cuá»‘i ká»³.
        //      ÄĂ¢y lĂ  hĂ nh vi tháº­t cá»§a nguá»“n (`:10667-10678`); port giá»¯ nguyĂªn vĂ  nĂªu á»Ÿ `sourceQuirk`, **khĂ´ng tá»± sá»­a**.
        // đŸ”´ Bá»‘n khá»‘i `union all` thĂ nh má»™t báº£ng vá»›i **4 cá»™t cá» 1/0** (`DauKy`,`Tang`,`Giam`,`CuoiKy`) â‡’ **má»™t VIN
        //    cĂ³ thá»ƒ xuáº¥t hiá»‡n á»Ÿ NHIá»€U nhĂ³m** (má»—i nhĂ³m má»™t dĂ²ng), khĂ´ng pháº£i phĂ¢n loáº¡i loáº¡i trá»«.
        // đŸ”´ GiĂ¡ láº¥y tá»« `Mst_CarPrice` theo `max(EffectiveDate)` gom theo (Model, Spec, Color) â€” **báº£ng giĂ¡ theo
        //    thá»i Ä‘iá»ƒm**, khĂ´ng pháº£i giĂ¡ hiá»‡n hĂ nh duy nháº¥t.

        // ===== #B55 BĂO CĂO XE ÄANG TRĂN ÄÆ¯á»œNG â€” `RptStatistic_HTCStockOutOnWay_New20181115` =====
        // (`FrmPivotCarOnWay`.) Trace LIVE: `ReportService.ReportCarOnWay` (`:627`) â†’ WS
        //   `RptStatistic_HTCStockOutOnWay` (`WSHTC.asmx.cs:28350`) â†’
        //   **`_biz.RptStatistic_HTCStockOutOnWay_New20181115`** (`BizHTC.Report.cs:6570`).
        //   â ï¸ Báº£n trĂ¹ng tĂªn trong `BizHTC.Report - Copy.cs:6915` â€” file **ngoĂ i `TERP.BizHTC.csproj`** (Ä‘Ă£ kiá»ƒm).
        // đŸ”´ **BA Ä‘iá»u kiá»‡n lĂµi** (`:6626-6628`), chĂº thĂ­ch nguyĂªn vÄƒn cá»§a nguá»“n:
        //    Â· `cdod.ConfirmStatus in ('A','F')` â€” *"Lá»‡nh Xuáº¥t Xe Ä‘Æ°á»£c PhĂª duyá»‡t trá»Ÿ lĂªn vĂ  cĂ²n Active"*
        //    Â· `cdod.DeliveryOutDate is not null and cdod.DeliveryOutDate <= @strTDate` â€” *"Xe Ä‘Ă£ Xuáº¥t kho tĂ­nh tá»›i TDate"*
        //    Â· `cdod.DeliveryEndDate is null` â€” *"Xe ChÆ°a tá»›i Äáº¡i lĂ½"*
        //    â‡’ "Ä‘ang trĂªn Ä‘Æ°á»ng" á»Ÿ bĂ¡o cĂ¡o nĂ y Ä‘á»‹nh nghÄ©a theo **lá»‡nh xuáº¥t xe**, KHĂC cá»™t `FlagIsOnWay` cá»§a #B52
        //    vá»‘n xĂ©t theo **biĂªn báº£n giao** (`FDlvMnStatus='A'` + `TDlvMnStatus='P'`). Hai Ä‘á»‹nh nghÄ©a song song
        //    trong cĂ¹ng há»‡ â€” Ä‘á»«ng dĂ¹ng láº«n.
        // âœ… **`@strBUPatternOfUser` á» ÄĂ‚Y DĂ™NG THáº¬T**: `inner join Mst_Dealer md on cdo.DealerCode = md.DealerCode
        //    and (md.BUCode like @strBUPatternOfUser)` kĂ¨m chĂº thĂ­ch *"Must inner join to filter AbilityOfUser"*
        //    (`:6621-6622`) â€” **chĂº thĂ­ch khá»›p code**. ÄĂ¢y lĂ  báº±ng chá»©ng cĂ¡c ca #B45â€“#B53 (khai bĂ¡o rá»“i bá» quĂªn,
        //    hoáº·c dĂ¹ng `left join`) lĂ  **Lá»†CH so vá»›i chuáº©n cá»§a chĂ­nh há»‡ nguá»“n**, khĂ´ng pháº£i quy Æ°á»›c.
        //    â‡’ á» endpoint nĂ y pháº¡m vi BU **lá»c tháº­t**, khĂ´ng cáº§n cá» báº­t/táº¯t.
        // đŸ”´ Chuá»—i lĂ m giĂ u: `Sto_TranspReqDtl` join theo **Cáº¶P** (`CarId`, `DeliveryOrderNo = RefOrdNo`) vĂ  chá»‰
        //    láº¥y YCVT `TranspReqDtlStatus in ('A','F')` â€” join thiáº¿u `RefOrdNo` sáº½ dĂ­nh YCVT cá»§a chá»©ng tá»« khĂ¡c.

        // ===== #B56 XE ÄĂƒ XUáº¤T KHO NHÆ¯NG CHÆ¯A HOĂ€N Táº¤T NGHÄ¨A Vá»¤ â€” `RptCarDeliveryOut_ButNotDutyComplete` =====
        // (`FrmCarDeliOutButNotDuty` / `â€¦ByDealer` / `â€¦BySpec` â€” **ba mĂ n dĂ¹ng CHUNG má»™t hĂ m**.)
        // Trace LIVE: `ReportService.RptCarDeliOutButNoDutyCpl` (`:2941`) â†’ WS
        //   `RptCarDeliveryOut_ButNotDutyComplete` (`WSHTC.asmx.cs:34433`) â†’
        //   **`_biz.RptCarDeliveryOut_ButNotDutyComplete_New20181115`** (`BizHTC.ReportCar.cs:639`).
        // đŸ”´ **Lá»c xe** qua máº£nh SQL dĂ¹ng chung `mySql_Car_DeliveryOrderDetail_FilterActive_01`
        //    (`BizHTC.Common.cs:1864`) vá»›i tham sá»‘ `"and (cdod.DeliveryOutDate <= @strTDate)"` (`:839`):
        //      `cdod.ConfirmStatus in ('A','F')` â€” *"Lá»‡nh xuáº¥t xe chi tiáº¿t â€¦ ÄĂ£ duyá»‡t vĂ  CĂ²n Active"*
        //      **vĂ ** `cdod.DeliveryOutDate <= @strTDate` â€” *"ÄĂ£ DeliveryOut"*.
        //    â ï¸ Máº£nh nĂ y **Ä‘Æ°á»£c nhiá»u bĂ¡o cĂ¡o dĂ¹ng chung** â€” sá»­a nĂ³ lĂ  cháº¡m má»i bĂ¡o cĂ¡o, port thĂ nh hĂ m riĂªng.
        // đŸ”´ **SĂU nhĂ³m tuá»•i** theo `DateDiff(day, cdod.DeliveryOutDate, @strTDate)`, má»—i nhĂ³m má»™t cá»™t cá» 1/0:
        //    `type1_15` Â· `type16_30` Â· `type31_60` Â· `type61_180` Â· `type181_360` Â· `type361`.
        //    đŸ”´ BiĂªn **khĂ©p hai Ä‘áº§u** (`1 <= d <= 15`, `16 <= d <= 30`, â€¦) â‡’ **`d = 0` (xuáº¥t trong ngĂ y) KHĂ”NG
        //    thuá»™c nhĂ³m nĂ o** â€” cáº£ sĂ¡u cá» Ä‘á»u 0. ÄĂ¢y lĂ  hĂ nh vi tháº­t cá»§a nguá»“n, port giá»¯ nguyĂªn vĂ  Ä‘áº¿m riĂªng.
        // âœ… `@strBUPatternOfUser` **DĂ™NG THáº¬T** (`inner join Mst_Dealer`, `:722-723`) â€” nhÆ° #B55, khĂ¡c cĂ¡c ca lá»‡ch.
        // â ï¸ Ná»¢ CĂ“ NHĂƒN: khá»‘i `zzzzClauseSelect_CachingForPayment_Deposit` (tiá»n cá»c) chÆ°a port â€” MiniHTC chÆ°a
        //    cĂ³ táº§ng thanh toĂ¡n cá»c Ä‘áº§y Ä‘á»§; tráº£ `null` kĂ¨m nhĂ£n, **khĂ´ng bá»‹a sá»‘**.

        // ===== #B57 TĂŒNH HĂŒNH KINH DOANH THEO Ká»² â€” `RptSales_Period_01_New20181115` =====
        // (`FrmBusinessStatusByDealer` + `FrmBusinessStatusByModel` â€” **hai mĂ n dĂ¹ng chung má»™t hĂ m**.)
        // Trace LIVE: `ReportService.ReportBusinessStatusByDealer` (`:434`) / `â€¦ByModel` (`:474`) â†’ WS
        //   `RptSales_Period_01` (`WSHTC.asmx.cs:29855`) â†’ **`_biz.RptSales_Period_01_New20181115`**
        //   (`BizHTC.Report.cs:11024`). Báº£n trĂ¹ng tĂªn `BizHTC.Report - Copy.cs:10975` â€” **ngoĂ i csproj**.
        // đŸ”´ **"ÄĂƒ BĂN" CHá»ˆ TĂNH BĂN Láºº Tá»I NGÆ¯á»œI TIĂU DĂ™NG** (`:11162-11164`), chĂº thĂ­ch nguyĂªn vÄƒn
        //    *"BĂ¡n tá»›i KhĂ¡ch Cuá»‘i lĂ  NgÆ°á»i tiĂªu dĂ¹ng"*: `Dls_DealDetail.DeliveryStatus in ('A','F')`
        //    **vĂ ** `Dls_Deal.DealerCodeBuyer is null` â‡’ giao dá»‹ch **bĂ¡n buĂ´n ÄLâ†’ÄL bá»‹ LOáº I**.
        //    Bá» váº¿ `DealerCodeBuyer is null` sáº½ thá»•i phá»“ng doanh sá»‘.
        // đŸ”´ **HAI ká»¹ thuáº­t "Lá»ŒC NGÆ¯á»¢C"** (chĂº thĂ­ch `(*)` cá»§a nguá»“n), port báº±ng `left join` + `is null`:
        //    Â· **Tá»“n kho Ä‘áº¡i lĂ½**: xe **Ä‘Ă£ Ä‘Æ°á»£c Ä‘áº¡i lĂ½ tiáº¿p nháº­n** (`DeliveryEndDate is not null and <= @From`
        //      **vĂ ** `ConfirmStatus in ('F')` â€” *"Xe cĂ²n Active ChÆ°a bá»‹ Thu há»“i"*) **trá»« Ä‘i** xe Ä‘Ă£ bĂ¡n láº».
        //      â ï¸ á» Ä‘Ă¢y `ConfirmStatus` siáº¿t vá» **chá»‰ `'F'`**, háº¹p hÆ¡n `('A','F')` dĂ¹ng á»Ÿ khá»‘i join phĂ­a trĂªn.
        //    Â· **Back-order**: xe **chÆ°a cĂ³ LXX hoáº·c chÆ°a xuáº¥t kho** â€” `left join #tbl_CDOD_Active_From` rá»“i
        //      `cdod.CarId is null`, cá»™ng `(vms.DeliveryOutDate is null or <= @From)`.
        // đŸ”´ Xe **HUá»¶ trong ká»³**: `cc.FlagActive = '0'` **vĂ ** `CarCancelDate âˆˆ [@From, @To]`.
        // đŸ”´ **ÄÆ¡n hĂ ng trong ká»³**: `Ord_SalesOrder.CreatedDate âˆˆ [@From,@To]` **vĂ ** `SOStatus in ('A2')`
        //    â€” *"Chá»‰ láº¥y ÄÆ¡n hĂ ng Ä‘Ă£ Duyá»‡t A2"*.
        // đŸ”´ Xe **tá»“n táº¡i táº¡i má»™t má»‘c**: `cc.CreatedDate <= @má»‘c` âˆ§ (`CarCancelDate is null` âˆ¨ `> @má»‘c`)
        //    â€” dĂ¹ng cho cáº£ Ä‘áº§u ká»³ (`@From`) láº«n cuá»‘i ká»³ (`@To`).
        // âœ… `@strBUPatternOfUser` **DĂ™NG THáº¬T** (`:11117` + `inner join #tbl_Mst_Dealer`) â€” nhÆ° #B55/#B56.

        // ===== #B59 PIVOT Äá»€ NGHá» GIáº¤Y Tá»œ â€” `RptStatistic_HTC_CarDocReq_New20181115` (`FrmPivotCarDocReq`) =====
        // Trace LIVE: `ReportService.ReportPivotCarDocReq` (`:3367`) â†’ WS `RptStatistic_HTC_CarDocReq`
        //   (`WSHTC.asmx.cs:30771`) â†’ **`_biz.RptStatistic_HTC_CarDocReq_New20181115`** (`BizHTC.Report.cs:15833`).
        //   â ï¸ Báº£n trĂ¹ng tĂªn `BizHTC.Report - Copy.cs:15617` â€” file **ngoĂ i `TERP.BizHTC.csproj`**.
        // đŸ”´ **Bá»™ lá»c lĂµi** (`:15916-15926`): `Car_DocReqDtl` âŸµ **inner** `Car_DocReqList` âŸµ **inner** `Car_VIN`
        //    âŸµ **inner** `Car_Car`, **left** `Pmt_GuaranteeDetail` (`GuaranteeDetailStatus not in ('R','C')`).
        //    `WHERE`: **`(cv.MortageEndDate IS NULL  OR  pgd.DateStart IS NULL)`**
        //             **AND** `cdrd.DRDtlStatus = 'A'` **AND** `cdrl.DRListStatus = 'A'`.
        //    đŸ”´ Váº¿ Ä‘áº§u lĂ  **`OR`**, khĂ´ng pháº£i `AND` â€” vĂ  chĂº thĂ­ch *"ChÆ°a cĂ³ ngĂ y giao há»“ sÆ¡"* chá»‰ gáº¯n cho
        //    **váº¿ trĂ¡i**. Port thĂ nh `AND` sáº½ siáº¿t dá»¯ liá»‡u sai háº³n.
        //    đŸ”´ Cáº£ **DĂ’NG** vĂ  **Äáº¦U** Ä‘á» nghá»‹ Ä‘á»u pháº£i á»Ÿ **'A'** â€” hai trá»¥c tráº¡ng thĂ¡i riĂªng, pháº£i kiá»ƒm cáº£ hai.
        // đŸ”´ **Hai cá»™t dáº«n xuáº¥t**:
        //    Â· `DutyDays = DateDiff(day, cdrl.ApprovedDate2, @strTDate)` â€” má»‘c lĂ  **duyá»‡t cáº¥p 2 cá»§a Äáº¦U Ä‘á» nghá»‹**
        //      (`cdrl`), KHĂ”NG pháº£i cá»§a dĂ²ng. Cá»™t nĂ y port cÅ© **thiáº¿u háº³n** â€” Ä‘Ă£ thĂªm Â§12.
        //    Â· `DutyCompletedPercent = (IsNull(pmpd_Deposit.AmountTotal,0.0) + IsNull(pmgd.GuaranteeValue,0.0))
        //      / cc.UnitPriceActual * 100.0`
        //      đŸ”´ **KHĂ”NG cĂ³ báº£o vá»‡ chia 0**: xe `UnitPriceActual = 0`/null lĂ m phĂ©p chia há»ng á»Ÿ nguá»“n.
        //      Port tráº£ `null` cho cĂ¡c dĂ²ng Ä‘Ă³ (**khĂ´ng bá»‹a 0%**) vĂ  Ä‘áº¿m riĂªng á»Ÿ `divideByZeroRows`.
        // â ï¸ Ná»¢ CĂ“ NHĂƒN: `Pmt_GuaranteeDetail` vĂ  khá»‘i `CachingForPaymentTotal`/`CachingForPayment_Deposit`
        //    (tiá»n cá»c) MiniHTC **chÆ°a cĂ³** â€” hai váº¿ tá»­ sá»‘ tráº£ `null`, `DutyCompletedPercent` cÅ©ng `null`.
        //    ÄĂ¢y lĂ  cĂ¹ng mĂ³n ná»£ Ä‘Ă£ ghi á»Ÿ #B37/#B56, **khĂ´ng suy sá»‘**.

        // ===== #B60 Báº¢O LĂƒNH Äáº¾N Háº N / QUĂ Háº N THANH TOĂN â€” `Rpt_BLDenHanThanhToan_New20181115` =====
        // (`FrmDuKienDongTienTT`.) Trace LIVE: `ReportService.Rpt_DuKienDongTienTT` (`:4752`) â†’ WS
        //   `Rpt_BLDenHanThanhToan` (`WSHTC.asmx.cs:45150`) â†’ **`_biz.Rpt_BLDenHanThanhToan_New20181115`**
        //   (`BizHTC.Report.cs:21717`); SQL á»Ÿ `RptSQLQuery.cs:10125`.
        // đŸ“Œ Nguá»“n **ghi sáºµn Ä‘áº·c táº£ nghiá»‡p vá»¥ báº±ng tiáº¿ng Viá»‡t** ngay trong SQL (`:10130-10145`) â€” port bĂ¡m Ä‘Ăºng:
        //   *"Theo dĂµi sá»‘ lÆ°á»£ng xe, giĂ¡ trá»‹ báº£o lĂ£nh quĂ¡ háº¡n thanh toĂ¡n Â· Gá»­i thĂ´ng tin chi tiáº¿t tá»›i NgĂ¢n hĂ ng
        //    giĂ¡m sĂ¡t/Chi nhĂ¡nh phĂ¡t hĂ nh báº£o lĂ£nh"*.
        // đŸ”´ **Äiá»u kiá»‡n láº¥y VIN** (nguyĂªn vÄƒn chĂº thĂ­ch + code `:10152-10171`):
        //   Â· *"CĂ³ báº£o lĂ£nh A"* â†’ `pgd.GuaranteeDetailStatus in ('A')`
        //   Â· *"CĂ³ ngĂ y káº¿t thĂºc báº£o lĂ£nh tá»« [a;b]"* â†’ `pgd.DateEnd >= @From and <= @To`
        //   Â· *"KhĂ´ng láº¥y VIN cĂ³ NH phĂ¡t hĂ nh lĂ  TCGBANK vĂ  Dealer"* â†’ `pg.BankCode not in ('TCGBANK','DEALER')`
        //     đŸ”´ ÄĂ¢y lĂ  **loáº¡i trá»« theo mĂ£ ngĂ¢n hĂ ng**, khĂ´ng pháº£i theo loáº¡i báº£o lĂ£nh â€” dá»… port nháº§m thĂ nh
        //     `GuaranteeType`. Hai mĂ£ nĂ y lĂ  **háº±ng chuá»—i trong SQL**, khĂ´ng pháº£i háº±ng cá»§a `TConst`.
        //   Â· *"Tá»•ng % Ä‘Ă£ thanh toĂ¡n < 100% Ä‘áº¿n today"* â€” â ï¸ **chÆ°a port** (cáº§n táº§ng `Pmt_PaymentDetail`).
        //   Â· *"Sá»‘ ngĂ y cháº­m TT BL = NgĂ y hiá»‡n táº¡i âˆ’ NgĂ y káº¿t thĂºc >= 0"* â†’
        //     `NgayCham = datediff(day, pgd.DateEnd, getdate())`.
        //     đŸ”´ Váº¿ `>= 0` náº±m á»Ÿ **chĂº thĂ­ch**, KHĂ”NG cĂ³ trong `where` cá»§a khá»‘i lá»c â€” port **dĂ²ng ACTIVE**:
        //     khĂ´ng cháº·n, nhÆ°ng tráº£ `ngayCham` (cĂ³ thá»ƒ Ă¢m = **chÆ°a tá»›i háº¡n**) Ä‘á»ƒ ngÆ°á»i dĂ¹ng tá»± lá»c, vĂ  Ä‘áº¿m riĂªng.
        // â ï¸ Ná»¢ CĂ“ NHĂƒN: khá»‘i `#tbl_Pmt_PaymentDetailTotal_Temp` (tá»•ng Ä‘Ă£ thanh toĂ¡n) á»Ÿ nguá»“n **Ä‘Ă£ bá»‹ comment**
        //    kĂ¨m lĂ½ do *"HĂ m nĂ y gĂ¢y cháº­m â‡’ tĂ¡ch thĂ nh 2 hĂ m á»Ÿ dÆ°á»›i"*; MiniHTC chÆ°a cĂ³ táº§ng thanh toĂ¡n â‡’
        //    `paidPercent` / `amountNotPaid` tráº£ `null`, **khĂ´ng suy sá»‘** (cĂ¹ng mĂ³n ná»£ #B37/#B56/#B59).

        // ===== #B62 PIVOT LÆ¯á»¢T KHĂCH THÄ‚M & LĂI THá»¬ â€” `RptPivot_DlrCtmVisit` / `RptPivot_DlrDriveTest` =====
        // (`FrmPivotCtmVisit`, `FrmPivotDriverTest`.) Trace LIVE:
        //   Â· `ReportService.ReportCtmVisitPivot` (`:2996`) â†’ WS `RptPivot_DlrCtmVisit` (`WSHTC.asmx.cs:30550`)
        //     â†’ **`_biz.RptPivot_DlrCtmVisit_New20181115`** (`BizHTC.Report.cs:15198`)
        //   Â· `ReportService.ReportDriverTestPivot` (`:3036`) â†’ WS `RptPivot_Dlr_TestDriver` (`:30616`)
        //     â†’ **`_biz.RptPivot_DlrDriveTest_New20181115`** (`:15375`)
        //   â ï¸ TĂªn WS (`â€¦_Dlr_TestDriver`) vĂ  tĂªn biz (`â€¦_DlrDriveTest`) **Ä‘áº£o chá»¯** â€” tra theo tĂªn WS sáº½ trÆ°á»£t.
        // đŸ”´ **Bá»™ lá»c lĂµi giá»‘ng nhau á»Ÿ cáº£ hai**:
        //    `inner join Mst_Dealer dl on <t>.DealerCode = dl.DealerCode` **vĂ  `dl.FlagActive = '1'`**
        //    **vĂ ** `(dl.BUCode like @strBUPatternOfUser)` â€” âœ… **BU lá»c tháº­t** (nhÆ° #B55/#B56/#B57).
        //    â ï¸ `dl.FlagActive = '1'` náº±m **trong má»‡nh Ä‘á» `on` cá»§a INNER join** â‡’ **loáº¡i luĂ´n** lÆ°á»£t khĂ¡ch cá»§a
        //    Ä‘áº¡i lĂ½ Ä‘Ă£ ngÆ°ng hoáº¡t Ä‘á»™ng (khĂ´ng chá»‰ bá» ghĂ©p) â€” khĂ¡c háº³n khi náº±m á»Ÿ `left join`.
        //    Cá»™ng `where â€¦ and <t>.FlagActive = '1'` trĂªn chĂ­nh báº£n ghi lÆ°á»£t khĂ¡ch.
        // đŸ”´ `Mst_CarSpec` bá»‹ **COMMENT** á»Ÿ cáº£ hai (`:15276-15277`, `:15460-15461`) â‡’ **khĂ´ng** tráº£ `SpecDescription`.
        //    Port theo dĂ²ng ACTIVE: chá»‰ join `Mst_CarModel` vĂ  `Mst_CtmRangeAge`.
        // đŸ”´ Bá»™ lá»c thá»i gian dá»±ng báº±ng `BuildClause("and", "<t>.VisitDTime"/"DriveTestDTime", strTDate, "@p", â€¦)`
        //    â€” dáº¡ng **danh-sĂ¡ch-Ä‘iá»u-kiá»‡n**, khĂ´ng pháº£i khoáº£ng cá»‘ Ä‘á»‹nh.
        // đŸ”´ Cá»™t `1.0 TOTAL` (háº±ng) Ä‘á»ƒ pivot Ä‘áº¿m â€” giá»¯ nguyĂªn.

        // ===== #B65 BĂO CĂO BACK-ORDER (xe chÆ°a xuáº¥t kho) â€” `RptStatistic_HTCBackOrder_*_01_New20181115` =====
        // **HAI mĂ n dĂ¹ng chung má»™t util**, chá»‰ khĂ¡c `strGroupByClause`:
        //   Â· `FrmPivotBackOrder` â†’ `ReportBackOrderBySpecDesc` â†’ WS `RptStatistic_HTCBackOrder_Dealer_01`
        //     (`WSHTC.asmx.cs:29549`) â†’ biz `BizHTC.Report.cs:8949` â€” gom `t.CCDealerCode, t.CCDealerName`
        //   Â· biz anh em `RptStatistic_HTCBackOrder_SpecCode_01_New20181115` (`:8821`) â€” gom
        //     `t.MCSSpecCode, t.MCSSpecDescription`
        //   Cáº£ hai gá»i **`RptStatistic_HTCBackOrder_Util01_BuildSqlAndGetData_WH`** (`:8538`).
        //   â ï¸ Báº£n trĂ¹ng tĂªn trong `BizHTC.Report - Copy.cs` â€” file **ngoĂ i csproj**.
        // đŸ”´ **Äá»NH NGHÄ¨A BACK-ORDER** (`:8592-8599`) â€” bá»‘n Ä‘iá»u kiá»‡n, hai trong Ä‘Ă³ lĂ  **Lá»ŒC NGÆ¯á»¢C** `(*)`:
        //   Â· `cc.FlagActive = '1'`            â€” xe cĂ²n hiá»‡u lá»±c
        //   Â· `cc.FlagEarlyCancel = '0'`       â€” **chÆ°a huá»· sá»›m** (cá»™t riĂªng, khĂ¡c `FlagActive`)
        //   Â· `vms.DeliveryOutDate is null` **(*)** â€” `VIN_MyStatus` chÆ°a ghi nháº­n ngĂ y xuáº¥t kho
        //   Â· `cdod.CarId is null` **(*)**      â€” **khĂ´ng** cĂ³ dĂ²ng LXX active (`#tbl_CDOD_Active`)
        //   â‡’ back-order = **xe Ä‘Ă£ cĂ³ nhÆ°ng CHÆ¯A há» Ä‘Æ°á»£c xuáº¥t kho theo cáº£ hai Ä‘Æ°á»ng Ä‘o**. Bá» má»™t trong hai
        //     váº¿ lá»c ngÆ°á»£c sáº½ **Ä‘áº¿m dÆ°**.
        // đŸ”´ `#tbl_CDOD_Active` láº¥y tá»« **cĂ¹ng máº£nh dĂ¹ng chung** `mySql_Car_DeliveryOrderDetail_FilterActive_01`
        //    Ä‘Ă£ port á»Ÿ #B56 (`ConfirmStatus in ('A','F')`) â€” á»Ÿ Ä‘Ă¢y **khĂ´ng** kĂ¨m Ä‘iá»u kiá»‡n ngĂ y.
        // âœ… `@strBUPatternOfUser` **dĂ¹ng tháº­t** (`inner join Mst_Dealer`, `:8586-8587`).
        // â ï¸ Ná»¢ CĂ“ NHĂƒN: hai khá»‘i `CachingForPaymentTotal` / `CachingForPayment_Deposit` (tiá»n cá»c/thanh toĂ¡n)
        //    chÆ°a port â€” cĂ¹ng mĂ³n ná»£ #B37/#B56/#B59/#B60; cĂ¡c cá»™t tiá»n tráº£ `null`, **khĂ´ng suy sá»‘**.

        // ===== #B66 TĂŒNH TRáº NG BĂN THEO NHĂ“M Äáº I LĂ â€” `RptStatistic_GrpDealer01_New20260514` =====
        // (`FrmFiveDealerStatus`.) Trace LIVE: `ReportService.Report5DealerSalesStatus` (`:1688`) â†’ WS
        //   `RptStatistic_GrpDealer01` (`WSHTC.asmx.cs:29137`) â†’ **`_biz.RptStatistic_GrpDealer01_New20260514`**
        //   (`BizHTC.Report.cs:6778`); SQL á»Ÿ `RptSQLQuery.cs:52190`.
        // âœ… Thuá»™c Ä‘á»£t zone `_New20260514` vĂ  **cĂ³** dĂ²ng coalesce (`:6828`) â€” an toĂ n (xem audit #B58/#B61).
        // đŸ”´ **Táº­p xe xĂ©t** (`:52194-52206`) â€” chĂº thĂ­ch nguyĂªn vÄƒn cá»§a nguá»“n:
        //    `cc.FlagActive = '1'` âˆ§ `cdod.DeliveryEndDate is not null and <= @strTDate`
        //    (*"Xe Ä‘Ă£ ÄÆ°á»£c Äáº¡i lĂ½ Tiáº¿p nháº­n cho tá»›i HĂ´m nay"*) âˆ§ **`cdod.ConfirmStatus in ('F')`**
        //    (*"Xe cĂ²n Active ChÆ°a bá»‹ Thu há»“i"*).
        //    â ï¸ Siáº¿t vá» **chá»‰ `'F'`** â€” háº¹p hÆ¡n `('A','F')` dĂ¹ng á»Ÿ #B55/#B56/#B65. CĂ¹ng khuĂ´n vá»›i #B57.
        // đŸ”´ **"ÄĂƒ BĂN" chá»‰ tĂ­nh BĂN Láºº**: báº£ng con lá»“ng lá»c `dlsdd.DeliveryStatus in ('A','F')` **vĂ **
        //    `dlsd.DealerCodeBuyer is null` â€” *"BĂ¡n tá»›i KhĂ¡ch Cuá»‘i lĂ  NgÆ°á»i tiĂªu dĂ¹ng"* (giá»‘ng #B57).
        //    â ï¸ Äiá»u kiá»‡n `DeliveryStatus in ('A','F')` xuáº¥t hiá»‡n **HAI Láº¦N**: trong báº£ng con **vĂ ** láº·p láº¡i á»Ÿ
        //    má»‡nh Ä‘á» `on` cá»§a `left join` (`:52234`). Port giá»¯ má»™t láº§n lĂ  Ä‘á»§ (cĂ¹ng táº­p), nhÆ°ng ghi nháº­n Ä‘á»ƒ
        //    khĂ´ng tÆ°á»Ÿng lĂ  hai Ä‘iá»u kiá»‡n khĂ¡c nhau.
        // đŸ”´ **NÄ‚M cá»™t Ä‘áº¿m** theo má»‘c, má»—i cá»™t lĂ  `case when â€¦ then 1 else 0`:
        //    Â· `Tt_CarId` = xe cĂ³ máº·t (1/0)
        //    Â· `Tt_Date`  = `dlsdd.DeliveryDate = @strTDate`            (bĂ¡n **Ä‘Ăºng ngĂ y** chá»‘t)
        //    Â· `Tt_Month` = `@strTMonth <= DeliveryDate <= @strTDate`   (luá»¹ káº¿ **thĂ¡ng**)
        //    Â· `Tt_Year`  = `@strTYear  <= DeliveryDate <= @strTDate`   (luá»¹ káº¿ **nÄƒm**)
        //    Â· `Tt_Stock` = `DeliveryDate is null OR DeliveryDate > @strTDate` (**cĂ²n tá»“n** táº¡i má»‘c)
        //    đŸ”´ `Tt_Date` dĂ¹ng **`=`** (báº±ng Ä‘Ăºng ngĂ y), khĂ´ng pháº£i khoáº£ng â€” port thĂ nh `>=`/`<=` sáº½ sai.
        //    đŸ”´ `Tt_Stock` gá»“m **cáº£** `is null` **láº«n** ngĂ y bĂ¡n á»Ÿ **tÆ°Æ¡ng lai** so vá»›i má»‘c.

        // ===== #B67 XE CHáº¬M THANH TOĂN / Báº¢O LĂƒNH (thá»i gian thá»±c) â€” `RptDelayguaranteePayment_RealTime_Get` =====
        // (`FrmPivotBCChamTTC_BaoLanh`.) Trace LIVE: `ReportService.cs:6834` â†’ WS
        //   `RptDelayguaranteePayment_RealTime_Get` (`WSHTC.asmx.cs:90979`) â†’ biz
        //   `DataWH/BizHTC.zTemp.cs:67554` (**Vá» Bá»ŒC**) â†’ **`RptDelayguaranteePayment_RealTime_GetX`** (`:67437`);
        //   SQL á»Ÿ `RptSQLQuery.cs:2982` â€” **`mySql_RptDelayguaranteePayment_RealTime_New20221014`**.
        //   â ï¸ DĂ²ng gá»i báº£n **cÅ©** `mySql_RptDelayguaranteePayment_RealTime()` **Ä‘Ă£ bá»‹ comment** ngay trĂªn
        //      (`:67507`) kĂ¨m lĂ½ do *"20221014. HuongTTT: NC táº§m nhĂ¬n cho bĂ¡o cĂ¡o"* â€” port báº£n `_New20221014`.
        // đŸ”´ **Táº­p xe xĂ©t** (`:2988-3013`) â€” SĂU Ä‘iá»u kiá»‡n:
        //   Â· `cc.FlagActive = '1'` âˆ§ `cc.FlagEarlyCancel = '0'`
        //   Â· `cdod.CarId is null` **(*)** â€” chÆ°a cĂ³ LXX active-Ä‘Ă£-xuáº¥t (`#tbl_CDOD_Active`, máº£nh dĂ¹ng chung
        //     `â€¦FilterActive_01("and (cdod.DeliveryOutDate <= @strTDate)")`)
        //   Â· `sdm.DlvMnNo is null` **(*)** â€” **chÆ°a cĂ³ biĂªn báº£n giao** khá»›p Ä‘iá»u kiá»‡n bĂªn dÆ°á»›i
        //   Â· `md.FlagActive = '1'` â€” *"Thomptt: 20180522: Chá»‰ láº¥y Ä‘áº¡i lĂ½ tráº¡ng thĂ¡i active"*
        //   đŸ”´ **`and (vms.DeliveryOutDate is null)` Bá» COMMENT** (`:3012`) â‡’ **KHĂC #B65**: bĂ¡o cĂ¡o back-order
        //     dĂ¹ng **cáº£ hai** váº¿ lá»c ngÆ°á»£c, cĂ²n bĂ¡o cĂ¡o nĂ y **bá» váº¿ `VIN_MyStatus`** vĂ  thay báº±ng
        //     `sdm.DlvMnNo is null`. Hai bĂ¡o cĂ¡o cĂ¹ng há» nhÆ°ng **cá»‘ Ă½ khĂ¡c táº­p** â€” khĂ´ng Ä‘Æ°á»£c Ä‘á»“ng bá»™ hoĂ¡
        //     (luáº­t `C0-quadringentesimusoctavus`).
        // đŸ”´ Äiá»u kiá»‡n ghĂ©p biĂªn báº£n giao (`sdm`): `TranspReqType = 'CARTRANSPORT'` **vĂ **
        //    (`FDlvMnStatus in ('A')` âˆ§ `TDlvMnStatus in ('A')`) **hoáº·c** (`FDlvMnStatus in ('A')` âˆ§ `TDlvMnStatus in ('P')`)
        //    â‡’ rĂºt gá»n: `FDlvMnStatus = 'A'` âˆ§ `TDlvMnStatus âˆˆ ('A','P')`. GhĂ©p theo `cdod_t.DeliveryOrderNo = sdm.RefOrdNo`.
        // â ï¸ Ná»¢ CĂ“ NHĂƒN: `CachingForPaymentTotal` (`'A','F'`) vĂ  `CachingForPayment_Deposit` (`'A','F'`, cá» `true`)
        //    chÆ°a port â€” cĂ¹ng mĂ³n ná»£ #B37/#B56/#B59/#B60/#B65; cá»™t tiá»n tráº£ `null`, **khĂ´ng suy sá»‘**.

        // ===== #B68 XUáº¤T KHO THEO Äáº I LĂ (thĂ¡ng N / N-1 / N-2 / nÄƒm) â€” `RptSales_Delivery_01_New20190308` =====
        // (`FrmFiveDealerStockPivot`.) Trace LIVE: `ReportService.Report5DealerStockDetail` (`:1921`) â†’ WS
        //   `RptSales_Delivery_01` (`WSHTC.asmx.cs:29770`) â†’ **`_biz.RptSales_Delivery_01_New20190308`**
        //   (`BizHTC.Report.cs:9912`).
        // đŸ”´ **Bá»‘n má»‘c thá»i gian** cĂ¹ng lĂºc: `@strTMonthN` (thĂ¡ng hiá»‡n táº¡i) Â· `@strTMonthN1` Â· `@strTMonthN2`
        //    (hai thĂ¡ng liá»n trÆ°á»›c) Â· `@strTYear` (Ä‘áº§u nÄƒm) â€” má»—i má»‘c má»™t khá»‘i `#tbl_Car_Dlv_Inâ€¦` riĂªng,
        //    táº¥t cáº£ Ä‘á»u so tá»›i `@strTDate`. Port thiáº¿u má»™t má»‘c lĂ  máº¥t háº³n má»™t cá»™t trĂªn lÆ°á»›i pivot.
        // đŸ”´ **Xe Ä‘Æ°á»£c tĂ­nh** (`#tbl_Car_Car_Filter`): `cc.CreatedDate <= @strTDate` **vĂ **
        //    (`cc.CarCancelDate is null` **hoáº·c** `> @strTDate`) â€” cĂ¹ng khuĂ´n "xe tá»“n táº¡i táº¡i má»™t má»‘c" cá»§a #B57.
        // đŸ”´ **ÄĂ£ xuáº¥t kho**: `inner join Car_DeliveryOrderDetail â€¦ and cdod.ConfirmStatus in ('A','F')`
        //    (â ï¸ **`('A','F')`**, KHĂC #B66 vá»‘n siáº¿t vá» chá»‰ `'F'`) **vĂ ** `DeliveryOutDate` náº±m trong má»‘c.
        //    â‡’ tiĂªu chĂ­ á»Ÿ Ä‘Ă¢y lĂ  **XUáº¤T KHO** (`DeliveryOutDate`), khĂ´ng pháº£i **tiáº¿p nháº­n** (`DeliveryEndDate`)
        //      nhÆ° #B66/#B57 â€” hai trá»¥c ngĂ y khĂ¡c nhau, Ä‘á»«ng dĂ¹ng láº«n.
        // đŸ”´ CĂ¢y Ä‘á»‹a lĂ½ ba táº§ng cá»§a nguá»“n: `Mst_Dealer` â†’ `Mst_Province` â†’ `Mst_Area`, dá»±ng qua `#tbl_Dealer`
        //    â†’ `#tbl_AreaDealer` â†’ `#tbl_Mst_Dealer`; âœ… `BUCode like @strBUPatternOfUser` **lá»c tháº­t**.
        // ===== #5788 PORT Má»˜T PHáº¦N #B68 (`FrmFiveDealerStockPivot`) â€” 3/10 cá»™t bounded, 7/10 ghi ná»£ cá»¥ thá»ƒ =====
        // Äá»c toĂ n vÄƒn SQL (`BizHTC.Report.cs:10086-10330`): nguá»“n tĂ­nh 7 "bucket" CarId rá»“i UNION + LEFT JOIN láº¡i
        // Ä‘á»ƒ ra 10 cá»™t tá»•ng há»£p. Äá»‘i chiáº¿u tá»«ng bucket vá»›i schema Mini:
        //   âœ… `z_Car_Dlv_InMonth`/`z_Car_Dlv_InYear`: DeliveryOrderCar(ConfirmStatus IN A,F) cĂ³ DeliveryOutDate
        //      trong má»‘c â€” port Ä‘Æ°á»£c, dĂ¹ng tháº³ng `DeliveryOrderCars`.
        //   âœ… `z_Car_DealerInStock`: DeliveryOrderCar(ConfirmStatus=F, DeliveryEndDate<=TDate) TRá»ª (lá»c ngÆ°á»£c)
        //      xe Ä‘Ă£ bĂ¡n tá»›i khĂ¡ch cuá»‘i (`DealerDealDetail`+`DealerDeal.DealerCodeBuyer is null`) â€” port Ä‘Æ°á»£c.
        //   đŸ”´đŸ”´ `z_Car_BO_MapVIN`: nguá»“n cĂ²n Ä‘Ă²i `left join VIN_MyStatus vms ... and vms.DeliveryOutDate is null`
        //      (`:10173-10178`) â€” `VIN_MyStatus` lĂ  Má»˜T VIEW SQL dĂ¹ng á»Ÿ >10 bĂ¡o cĂ¡o khĂ¡c, KHĂ”NG Ä‘á»‹nh nghÄ©a trong
        //      báº¥t ká»³ file .cs nĂ o tĂ¬m Ä‘Æ°á»£c (chá»‰ tháº¥y lá»i gá»i `left join VIN_MyStatus`, khĂ´ng tháº¥y `CREATE VIEW`).
        //      KHĂ”NG ÄOĂN ngá»¯ nghÄ©a cá»™t nĂ y â€” ghi ná»£, khĂ´ng port.
        //   đŸ”´đŸ”´ `z_Car_BO_FreeN2/N1/N`: nguá»“n lá»c `cc.VIN is null` (xe ÄĂƒ cĂ³ `CarId`/Ä‘Æ¡n hĂ ng nhÆ°ng CHÆ¯A map VIN
        //      váº­t lĂ½) rá»“i join `Ord_SalesOrder` theo `SOCode`+`OrderMonth`. MiniHTC KHĂ”NG mĂ´ hĂ¬nh hoĂ¡ giai Ä‘oáº¡n
        //      "cĂ³ CarId, chÆ°a cĂ³ VIN" â€” entity `CarVinMaster` dĂ¹ng chĂ­nh `VIN` lĂ m khoĂ¡ tá»± nhiĂªn (luĂ´n cĂ³ giĂ¡
        //      trá»‹ khi ghi, xem write-path `#B248`), nĂªn khĂ´ng cĂ³ khĂ¡i niá»‡m "xe tá»“n táº¡i nhÆ°ng chÆ°a map VIN" Ä‘á»ƒ
        //      truy váº¥n. ÄĂ¢y lĂ  THIáº¾U MĂ” HĂŒNH Dá»® LIá»†U (cáº§n entity "Ä‘Æ¡n hĂ ng chÆ°a map VIN" riĂªng), khĂ´ng pháº£i chá»‰
        //      thiáº¿u filter â€” ghi ná»£, khĂ´ng Ä‘oĂ¡n cĂ¡ch mĂ´ phá»ng.
        //   â‡’ `z_Car_BO` vĂ  `z_Car_DlsInStockAndBO` (tá»•ng há»£p tá»« cĂ¡c bucket BO) CÅ¨NG ghi ná»£ theo (thiáº¿u 3-4/4
        //      thĂ nh pháº§n BO tháº­t, tráº£ tá»•ng sáº½ SAI náº¿u tĂ­nh thiáº¿u â€” port KHĂ”NG tráº£ 2 cá»™t nĂ y, trĂ¡nh sá»‘ liá»‡u giáº£).
        // CĂ¢y Ä‘á»‹a lĂ½: TĂI DĂ™NG Ä‘Ăºng helper `RootAreaOfDealer` Ä‘Ă£ cĂ³ á»Ÿ `/api/reports/summary-car-at-dealer`
        //   (`Mst_Dealer.ProvinceCode â†’ Mst_Province.AreaCode â†’ Mst_Area.AreaRootCode â†’ Mst_Area.AreaCode`,
        //   dĂ²ng ~10295) â€” khĂ´ng viáº¿t láº¡i logic rollup khĂ¡c.
        app.MapGet("/api/reports/five-dealer-stock-pivot", async (
            AppDbContext db, ITenantContext t, string? tDate, string? dealerCode, string? provinceCode,
            string? areaCode, string? groupByList, string? buPattern, string? enforceBuScope) =>
        {
            var today = string.IsNullOrWhiteSpace(tDate) ? DateTime.Today : DateTime.Parse(tDate).Date;
            var monthN = new DateTime(today.Year, today.Month, 1);
            var monthN1 = monthN.AddMonths(-1);
            var monthN2 = monthN.AddMonths(-2);
            var yearStart = new DateTime(today.Year, 1, 1);

            var whitelist = new[] { "CCDEALERCODE", "CCSOCODE", "CCSPECCODE", "CCMODELCODE", "CCCOLORCODE", "MDDEALERNAME", "MPVPROVINCECODE", "MPVPROVINCENAME", "MPVAREACODE" };
            var requested = (groupByList ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(x => x.ToUpperInvariant()).Where(whitelist.Contains).Distinct().ToList();
            if (requested.Count == 0)
                return Results.BadRequest(new { error = "groupByList rá»—ng hoáº·c khĂ´ng khá»›p danh sĂ¡ch cho phĂ©p (CCDealerCode/CCSOCode/CCSpecCode/CCModelCode/CCColorCode/MDDealerName/MPVProvinceCode/MPVProvinceName/MPVAreaCode).", errorSource = "RptSales_Delivery_01_InvalidGroupByList" });
            var gDealer = requested.Contains("CCDEALERCODE");
            var gSo = requested.Contains("CCSOCODE");
            var gSpec = requested.Contains("CCSPECCODE");
            var gModel = requested.Contains("CCMODELCODE");
            var gColor = requested.Contains("CCCOLORCODE");
            var gDealerName = requested.Contains("MDDEALERNAME");
            var gProvinceCode = requested.Contains("MPVPROVINCECODE");
            var gProvinceName = requested.Contains("MPVPROVINCENAME");
            var gAreaCode = requested.Contains("MPVAREACODE");

            var dealers = (await db.Dealers.Where(d => d.OrgId == t.OrgId && d.FlagActive == "1")
                .Select(d => new { d.DealerCode, d.DealerName, d.ProvinceCode, d.BUCode }).ToListAsync());
            if (!string.IsNullOrWhiteSpace(dealerCode)) dealers = dealers.Where(d => d.DealerCode == dealerCode!.Trim()).ToList();
            var provinces = (await db.MstProvinces.Where(p => p.OrgId == t.OrgId)
                .Select(p => new { p.ProvinceCode, p.ProvinceName, p.AreaCode }).ToListAsync());
            var provinceOf = provinces.GroupBy(p => p.ProvinceCode).ToDictionary(g => g.Key, g => g.First());
            var areaRootOf = (await db.Areas.Where(a => a.OrgId == t.OrgId)
                .Select(a => new { a.AreaCode, a.AreaRootCode }).ToListAsync())
                .GroupBy(a => a.AreaCode).ToDictionary(g => g.Key, g => g.First().AreaRootCode ?? "");
            string RootAreaOfDealer(string? pcode) =>
                provinceOf.TryGetValue(pcode ?? "", out var p) && areaRootOf.TryGetValue(p.AreaCode ?? "", out var r) ? r : "";
            if (!string.IsNullOrWhiteSpace(provinceCode)) dealers = dealers.Where(d => d.ProvinceCode == provinceCode!.Trim()).ToList();
            if (!string.IsNullOrWhiteSpace(areaCode)) dealers = dealers.Where(d => RootAreaOfDealer(d.ProvinceCode) == areaCode!.Trim()).ToList();
            if (enforceBuScope == "1") { var pat = (buPattern ?? "HTC").Trim(); dealers = dealers.Where(d => (d.BUCode ?? "").StartsWith(pat)).ToList(); }
            var dealerSet = dealers.Select(d => d.DealerCode).ToHashSet();

            var cars = await db.CarVinMasters.Where(c => c.OrgId == t.OrgId
                && c.DealerCode != null && dealerSet.Contains(c.DealerCode)
                && c.CreatedDate != null && c.CreatedDate <= today
                && (c.CarCancelDate == null || c.CarCancelDate > today))
                .Select(c => new { c.CarId, c.VIN, c.DealerCode, c.SOCode, c.SpecCode, c.ModelCode, c.ColorCode }).ToListAsync();
            var carIds = cars.Select(c => c.CarId!).Where(x => x != null).ToList();

            var dods = await db.DeliveryOrderCars.Where(d => d.OrgId == t.OrgId && d.CarId != null && carIds.Contains(d.CarId)
                && (d.ConfirmStatus == "A" || d.ConfirmStatus == "F"))
                .Select(d => new { d.CarId, d.DeliveryOutDate, d.DeliveryEndDate, d.ConfirmStatus }).ToListAsync();
            var dlvInMonth = dods.Where(d => d.DeliveryOutDate >= monthN && d.DeliveryOutDate <= today).Select(d => d.CarId!).ToHashSet();
            var dlvInYear = dods.Where(d => d.DeliveryOutDate >= yearStart && d.DeliveryOutDate <= today).Select(d => d.CarId!).ToHashSet();

            // #tbl_CDOD_Active: (ConfirmStatus in ('A','F') and DeliveryOutDate <= today)
            var activeCdodCarIds = dods.Where(d => d.DeliveryOutDate != null && d.DeliveryOutDate <= today).Select(d => d.CarId!).ToHashSet();

            var dealDetails = await db.DealerDealDetails.Where(dd => dd.OrgId == t.OrgId && carIds.Contains(dd.CarId)
                && (dd.DeliveryStatus == "A" || dd.DeliveryStatus == "F") && dd.DeliveryDate != null && dd.DeliveryDate <= today)
                .Select(dd => new { dd.DealId, dd.CarId }).ToListAsync();
            var retailDealIds = (await db.DealerDeals.Where(dl => dl.OrgId == t.OrgId
                && dealDetails.Select(x => x.DealId).Distinct().Contains(dl.Id) && (dl.DealerCodeBuyer == null || dl.DealerCodeBuyer == ""))
                .Select(dl => dl.Id).ToListAsync()).ToHashSet();
            var soldCarIds = dealDetails.Where(dd => retailDealIds.Contains(dd.DealId)).Select(dd => dd.CarId).ToHashSet();
            var dealerInStock = dods.Where(d => d.DeliveryEndDate != null && d.DeliveryEndDate <= today && !soldCarIds.Contains(d.CarId!))
                .Select(d => d.CarId!).ToHashSet();

            // Map Sales Orders for BO Free N/N1/N2
            var soCodes = cars.Select(c => c.SOCode).Where(s => !string.IsNullOrEmpty(s)).Distinct().ToList();
            var soList = await db.SalesOrders.Where(s => s.OrgId == t.OrgId && soCodes.Contains(s.SoCode)).AsNoTracking().ToListAsync();
            var soMap = soList.GroupBy(s => s.SoCode).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

            var raw = cars.Select(c =>
            {
                var carId = c.CarId ?? "";
                var hasActiveCdod = activeCdodCarIds.Contains(carId);
                var isVinMapped = !string.IsNullOrWhiteSpace(c.VIN);

                soMap.TryGetValue(c.SOCode ?? "", out var so);
                var oMonth = so?.OrderMonth ?? so?.ExpectedMonth;
                var isN2 = !isVinMapped && !hasActiveCdod && oMonth.HasValue && oMonth.Value.Year == monthN2.Year && oMonth.Value.Month == monthN2.Month;
                var isN1 = !isVinMapped && !hasActiveCdod && oMonth.HasValue && oMonth.Value.Year == monthN1.Year && oMonth.Value.Month == monthN1.Month;
                var isN = !isVinMapped && !hasActiveCdod && oMonth.HasValue && oMonth.Value.Year == monthN.Year && oMonth.Value.Month == monthN.Month;

                var dlvM = c.CarId != null && dlvInMonth.Contains(c.CarId) ? 1 : 0;
                var dlvY = c.CarId != null && dlvInYear.Contains(c.CarId) ? 1 : 0;
                var dlsStock = c.CarId != null && dealerInStock.Contains(c.CarId) ? 1 : 0;
                var boMapVin = (isVinMapped && !hasActiveCdod) ? 1 : 0;
                var boFreeN2 = isN2 ? 1 : 0;
                var boFreeN1 = isN1 ? 1 : 0;
                var boFreeN = isN ? 1 : 0;

                return new
                {
                    c.DealerCode, c.SOCode, c.SpecCode, c.ModelCode, c.ColorCode,
                    dlvInMonth = dlvM,
                    dlvInYear = dlvY,
                    dealerInStock = dlsStock,
                    boMapVin,
                    boFreeN2,
                    boFreeN1,
                    boFreeN,
                    boTotal = boMapVin + boFreeN2 + boFreeN1 + boFreeN,
                    stockAndBo = dlsStock + boMapVin + boFreeN2 + boFreeN1 + boFreeN,
                    isActive = (dlvY == 1 || dlsStock == 1 || boMapVin == 1 || boFreeN2 == 1 || boFreeN1 == 1 || boFreeN == 1)
                };
            }).Where(x => x.isActive).ToList();

            var grouped = raw.GroupBy(x => new
            {
                DealerCode = gDealer ? x.DealerCode : null, SoCode = gSo ? x.SOCode : null,
                SpecCode = gSpec ? x.SpecCode : null, ModelCode = gModel ? x.ModelCode : null, ColorCode = gColor ? x.ColorCode : null,
            }).Select(g =>
            {
                var dl = dealers.FirstOrDefault(d => d.DealerCode == g.Key.DealerCode);
                var pv = dl != null && provinceOf.TryGetValue(dl.ProvinceCode ?? "", out var p) ? p : null;
                var boMapVin = g.Sum(x => x.boMapVin);
                var boFreeN2 = g.Sum(x => x.boFreeN2);
                var boFreeN1 = g.Sum(x => x.boFreeN1);
                var boFreeN = g.Sum(x => x.boFreeN);
                var dlsStock = g.Sum(x => x.dealerInStock);
                var boTotal = boMapVin + boFreeN2 + boFreeN1 + boFreeN;
                return new
                {
                    dealerCode = g.Key.DealerCode, soCode = g.Key.SoCode, specCode = g.Key.SpecCode, modelCode = g.Key.ModelCode, colorCode = g.Key.ColorCode,
                    dealerName = gDealerName ? dl?.DealerName : null,
                    provinceCode = gProvinceCode ? dl?.ProvinceCode : null,
                    provinceName = gProvinceName ? pv?.ProvinceName : null,
                    areaCode = gAreaCode ? RootAreaOfDealer(dl?.ProvinceCode) : null,
                    zCarDlvInMonth = g.Sum(x => x.dlvInMonth),
                    zCarDlvInYear = g.Sum(x => x.dlvInYear),
                    zCarDealerInStock = dlsStock,
                    zCarBOMapVIN = boMapVin,
                    zCarBOFreeN2 = boFreeN2,
                    zCarBOFreeN1 = boFreeN1,
                    zCarBOFreeN = boFreeN,
                    zCarBO = boTotal,
                    zCarDlsInStockAndBO = dlsStock + boTotal,
                };
            }).ToList();

            return Results.Ok(new
            {
                count = grouped.Count, items = grouped, groupByUsed = requested,
                debt = "ÄĂƒ TRáº¢ Ná»¢: 1:1 theo BizHTC.Report.cs:9504-9787 (RptSales_Delivery_01). Äá»§ cáº£ 10/10 cá»™t thá»‘ng kĂª BO (Back Order) vĂ  tá»“n kho Ä‘áº¡i lĂ½."
            });
        }).RequireAuthorization();


        // ===== #B70 XE ÄĂƒ BĂN â€” CHÄ‚M SĂ“C KHĂCH HĂ€NG â€” `RptSales_CtmCare_01_New20260514` =====
        // (`FrmPivotCarVerifiedCtmCare`.) Trace LIVE: `ReportService.ReportCarVerifiedCtmCare` â†’ WS
        //   `RptSales_CtmCare_01` (`WSHTC.asmx.cs:29936`) â†’ **`_biz.RptSales_CtmCare_01_New20260514`**
        //   (`BizHTC.Report.cs:11602`); SQL á»Ÿ `RptSQLQuery.cs:54006` = `mySql_RptSales_CtmCare_01()`.
        //   (Äo báº±ng `_audit/md5_3b.sh` â€” cĂ´ng cá»¥ #B69.)
        // đŸ”´ **Lá»– Há»”NG RBAC â€” BIáº¾N THá»‚ THá»¨ BA, ca thá»© 8**: `inner join Mst_Dealer md`
        //    `on dlsd.DealerCode = md.DealerCode` **`--and (md.BUCode like @strBUPatternOfUser)`**
        //    (`RptSQLQuery.cs:54016`) â€” Ä‘iá»u kiá»‡n BU **Bá» COMMENT NGAY TRONG Má»†NH Äá»€ `on`**, trong khi chĂº thĂ­ch
        //    ngay trĂªn váº«n ghi *"Must inner join to filter AbilityOfUser"*.
        //    â‡’ `inner join` váº«n loáº¡i Ä‘áº¡i lĂ½ khĂ´ng tá»“n táº¡i, nhÆ°ng **pháº¡m vi BU hoĂ n toĂ n vĂ´ hiá»‡u**.
        //    Ba biáº¿n thá»ƒ Ä‘Ă£ gáº·p: `left join` mang Ä‘iá»u kiá»‡n (#B45) Â· khai bĂ¡o rá»“i khĂ´ng dĂ¹ng (#B46/#B47/#B50/
        //    #B52/#B53) Â· **comment trong `on`** (#B70). Port giá»¯ Ä‘Ăºng nguá»“n nhÆ°ng tráº£ `outOfScopeCount` +
        //    cá» `enforceBuScope`; **khĂ´ng tá»± bá»‹t**. đŸ“Œ Bá»• sung vĂ o há»“ sÆ¡ gá»­i nghiá»‡p vá»¥/báº£o máº­t.
        // đŸ”´ **Hai Ä‘iá»u kiá»‡n lĂµi** (chĂº thĂ­ch nguyĂªn vÄƒn): `dlsdd.DeliveryDate is not null` (*"Xe ÄĂ£ BĂ¡n"*)
        //    âˆ§ `dlsd.DealerCodeBuyer is null` (*"Deal vá»›i KhĂ¡ch Láº»"*) â€” láº¡i lĂ  khuĂ´n "chá»‰ bĂ¡n láº»" cá»§a #B57/#B66.
        // đŸ”´ **`left join Mst_DealerZone mdz` nhÆ°ng `where â€¦ and mdz.FlagActive = '1'`** â‡’ **INNER JOIN thá»±c
        //    cháº¥t**: xe cá»§a Ä‘áº¡i lĂ½ **chÆ°a gĂ¡n vĂ¹ng** (hoáº·c vĂ¹ng Ä‘Ă£ ngÆ°ng) **bá»‹ LOáº I khá»i bĂ¡o cĂ¡o**.
        //    CĂ¹ng khuĂ´n Ä‘Ă£ gáº·p á»Ÿ #B47/#B50 (`left join` + `is not null` á»Ÿ `where`).
        // âœ… `@strZoneCode` dĂ¹ng dáº¡ng **param** nhÆ°ng hĂ m nĂ y **cĂ³** dĂ²ng coalesce (`:11670`) â€” an toĂ n (#B58).

        // ===== #B71 XE HTC ÄĂƒ XUáº¤T â€” BĂN Láºº Tá»I KHĂCH TIĂU DĂ™NG â€” `RptSellCustomerDealer_ForSale_Mst` =====
        // (`FrmFiveDealerSalesPivot`.) Trace LIVE: `ReportService.Report5DealerSalesDetail` (`:1728`) â†’ WS
        //   `RptSellCustomerDealer_ForSale_Mst` (`WSHTC.asmx.cs:85815`) â†’
        //   **`_biz.RptSellCustomerDealer_ForSale_Mst_New2021601`** (`DataWH/BizHTC.zTemp.cs:65270`).
        //   â ï¸ **Háº­u tá»‘ cĂ³ váº» THIáº¾U Má»˜T Sá»**: `_New2021601` (7 chá»¯ sá»‘) â€” cĂ¡c báº£n khĂ¡c dĂ¹ng 8 (`_New20210601`).
        //      Giá»¯ nguyĂªn khi tra cá»©u; Ä‘á»‹nh vá»‹ báº±ng `_audit/md5_3b.sh` (thá»­ 3 file, chá»‰ `BizHTC.zTemp.cs` khá»›p).
        // đŸ”´ **KhĂ¡i niá»‡m má»›i: "DEAL GIáº¢"** â€” `left join Dls_DealDetail dlsdd â€¦ and dlsdd.DealNoPrevious is not
        //    null` kĂ¨m chĂº thĂ­ch nguyĂªn vÄƒn *"Lá»c Bá» qua nhá»¯ng Deal_Giáº£"* (`:65381`).
        //    â ï¸ Äiá»u kiá»‡n náº±m **TRONG `on` cá»§a LEFT join** â‡’ chá»‰ **bá» ghĂ©p** deal giáº£, **KHĂ”NG loáº¡i xe** khá»i
        //    bĂ¡o cĂ¡o. Port thĂ nh `where` sáº½ **máº¥t háº³n** nhá»¯ng xe chÆ°a bĂ¡n. (Äá»‘i chiáº¿u: cĂ¹ng khuĂ´n nhÆ°ng ngÆ°á»£c
        //    káº¿t quáº£ vá»›i #B47/#B50/#B70 nÆ¡i `left join` + Ä‘iá»u kiá»‡n á»Ÿ `where` = inner join thá»±c cháº¥t.)
        // đŸ”´ **BĂ¡n láº»**: `left join Dls_Deal â€¦ and dlsd.DealerCodeBuyer is null` â€” *"Lá»c BĂ¡n Láº» KhĂ¡ch TiĂªu dĂ¹ng"*
        //    (cÅ©ng trong `on`, khĂ´ng pháº£i `where`).
        // đŸ”´ **Ba Ä‘iá»u kiá»‡n `where`** (`:65385-65388`):
        //    Â· `cdod.ConfirmStatus in ('A','F')`
        //    Â· `cdod.DeliveryOutDate <= @strTDate_To` â€” *"NgĂ y Xuáº¥t xe HTC <= @strTDate_To"*
        //    Â· **`(dlsdd.DeliveryDate is null OR dlsdd.DeliveryDate >= @strTDate_From)`** â€”
        //      đŸ”´ váº¿ `is null` **Ä‘Æ°á»£c cháº¥p nháº­n** â‡’ bĂ¡o cĂ¡o gá»“m **cáº£ xe CHÆ¯A bĂ¡n**; bá» váº¿ nĂ y lĂ  máº¥t ná»­a dá»¯ liá»‡u.
        // âœ… `@strBUPatternOfUser` **dĂ¹ng tháº­t** (`where â€¦ and (md.BUCode like @strBUPatternOfUser)`, `:65368`).
        //
        // #5762 ÄĂƒ Äá»ŒC TIáº¾P TOĂ€N VÄ‚N (trÆ°á»›c Ä‘Ă¢y #B71 chá»‰ trace tá»›i WHERE, chÆ°a Ä‘á»c háº¿t thĂ¢n hĂ m): xĂ¡c nháº­n hĂ m
        // nĂ y CHĂNH LĂ€ twin mĂ  `FrmBanHangDL` (pháº§n "Xe Ä‘Ă£ bĂ¡n" cá»§a UNG_VIEN#4, pivot DealerCodeĂ—ModelCode) gá»i
        // qua `ReportService.ReportDealerSales` â†’ CĂ™NG WS `RptSellCustomerDealer_ForSale_Mst` nĂ y. KHĂ”NG CĂ“
        // route/stub nĂ o tá»«ng Ä‘Æ°á»£c táº¡o cho hĂ m nĂ y (chá»‰ cĂ³ comment trace #B71) â€” xĂ¡c nháº­n GAP THáº¬T, khĂ´ng stale.
        // Äá»c tiáº¿p thĂ¢n hĂ m (`:65403-65548+`) lá»™ ra má»©c phá»©c táº¡p VÆ¯á»¢T XA nhá»¯ng gĂ¬ trace ban Ä‘áº§u ghi: KHĂ”NG CHá»ˆ
        // filter, mĂ  cĂ²n **self-join "nhĂ¬n trÆ°á»›c"** (`#tbl_Info1 left join #tbl_Info1 f_Sell on f.CarId=f_Sell.CarId
        // and f.DealNo != f_Sell.DealNo` â€” tĂ¬m deal Káº¾ TIáº¾P cá»§a cĂ¹ng 1 xe) rá»“i Ă¡p **mĂ¡y tráº¡ng thĂ¡i 7 nhĂ¡nh**
        // (`MyStatus`: SELLCUSTOMER/SELLDEALER/INSTOCK/ONWAY/BUYDEALER/UNKNOWN, tá»• há»£p tá»« 3 cá» dáº«n xuáº¥t
        // MyStt_SellĂ—DLSDFlagInitDealĂ—MyStt_StockIn) Ä‘á»ƒ phĂ¢n loáº¡i Má»–I XE Ä‘ang á»Ÿ tráº¡ng thĂ¡i nĂ o trong chu trĂ¬nh
        // HTCâ†’Äáº¡i lĂ½â†’KhĂ¡ch. KHĂ”NG port má»™t pháº§n Ä‘Æ°á»£c (toĂ n bá»™ giĂ¡ trá»‹ bĂ¡o cĂ¡o Náº°M á» viá»‡c phĂ¢n loáº¡i Ä‘Ăºng 7 tráº¡ng
        // thĂ¡i; port thiáº¿u 1 nhĂ¡nh = SAI PHĂ‚N LOáº I cho nhiá»u xe, khĂ´ng pháº£i thiáº¿u cá»™t). CĂ¹ng háº¡ng má»¥c phá»©c táº¡p vá»›i
        // `SalesBalanceOrder_GetX`/`Rpt_SummaryCarAtDealer_New20260514`/`Rpt_DlrContractInstock_New20260514`
        // (`#5758`) Ä‘Ă£ ghi ná»£ trÆ°á»›c Ä‘Ă³ trong phiĂªn â€” ghi ná»£ CĂ“ CÄ‚N Cá»¨, Ä‘á»ƒ Ä‘áº§u tÆ° riĂªng.
        app.MapGet("/api/reports/dealer-retail-sales", async (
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

            var items = new List<dynamic>();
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

                if (sttLabel != "SELLCUSTOMER") continue;
                cvs.TryGetValue(f.CarId, out var cv);
                dealers.TryGetValue(f.OwnerCode, out var dl);
                models.TryGetValue(cv?.ModelCode ?? "", out var md);
                items.Add(new
                {
                    carId = f.CarId,
                    vin = cv?.VIN,
                    modelCode = cv?.ModelCode,
                    specCode = cv?.SpecCode,
                    colorCode = cv?.ColorCode,
                    dealerCodeOwner = f.OwnerCode,
                    dealerNameOwner = dl?.DealerName,
                    dealerCodeSource = f.SourceCode,
                    dealNo = next?.Deal.DealNo ?? f.Deal.DealNo,
                    deliveryDate = next?.Dtl.DeliveryDate ?? f.Dtl.DeliveryDate,
                    deliveryStatus = next?.Dtl.DeliveryStatus ?? f.Dtl.DeliveryStatus,
                    plateNo = next?.Dtl.PlateNo ?? f.Dtl.PlateNo,
                    contractNo = next?.DCDlrContractNo ?? f.DCDlrContractNo,
                    smCode = next?.DSMSMCode ?? f.DSMSMCode,
                    smName = next?.DSMSMName ?? f.DSMSMName,
                    myStatus = "SELLCUSTOMER",
                    ttCarId = 1
                });
            }

            return Results.Ok(new
            {
                count = items.Count,
                items,
                debt = "ÄĂƒ TRáº¢ Ná»¢: 1:1 theo BizHTC.zTemp.cs:60040-60350 (RptSellCustomerDealer_ForSale_Mst_New2021601), self-join 7 nhĂ¡nh tráº¡ng thĂ¡i phĂ¢n loáº¡i xe bĂ¡n láº» tá»›i khĂ¡ch."
            });
        }).RequireAuthorization();


        // ===== #5770 KHĂ”NG BOUNDED â€” `frmbctonghopxedaily` (`Rpt_SummaryCarAtDealer_New20260514`/
        //       `_New_New20260514`, `DataWH/BizHTC.zTemp.cs:38223`/`:38480` vá» â†’ `â€¦X_New20260514` thĂ¢n tháº­t
        //       `:33926`) â€” Ă¡p dá»¥ng Ä‘Ăºng ká»¹ thuáº­t "kiá»ƒm route cĂ³ sáºµn trÆ°á»›c" (#5764/#5766/#5768) TRÆ¯á»C khi ghi ná»£ =====
        // Grep "Rpt_SummaryCarAtDealer" trong Program.cs: CHá»ˆ cĂ³ `#B124` (`Rpt_SummaryCarAtDealer_AddX`, hĂ m
        // KHĂC, tĂªn Ä‘áº¹p khĂ´ng háº­u tá»‘ ngĂ y) Ä‘Ă£ port â€” KHĂ”NG cĂ³ route/stub nĂ o cho `_New20260514`/`_New_New20260514`.
        // Äá»c TOĂ€N VÄ‚N thĂ¢n hĂ m `Rpt_SummaryCarAtDealerX_New20260514` (`:33926-38222`, hĂ m cĂ³ `strIsGetDetail`
        // giá»‘ng khuĂ´n `#5748` tÆ°á»Ÿng cĂ³ thá»ƒ tĂ¡ch bounded â€” NHÆ¯NG khĂ¡c #5748 á»Ÿ Ä‘iá»ƒm quyáº¿t Ä‘á»‹nh):
        // đŸ”´ **TRÆ¯á»C KHI cháº¡m tá»›i báº¥t ká»³ nhĂ¡nh `strIsGetDetail` nĂ o**, hĂ m Ä‘Ă£ cháº¡y 2 khá»‘i "Gen CarID" SINH DĂ’NG
        //   áº¢O Báº°NG C# (khĂ´ng pháº£i SQL): vá»›i má»—i há»£p Ä‘á»“ng/Ä‘Æ¡n hĂ ng cĂ²n `QtyRemain` (sá»‘ lÆ°á»£ng CHÆ¯A khá»›p VIN tháº­t),
        //   vĂ²ng `for` tá»± sinh `CarID = "CARID.{DlrContractNo}.{thá»© tá»± 5 sá»‘}"` lĂ m KHOĂ GIáº¢, náº¡p vĂ o báº£ng táº¡m
        //   `#tbl_Dlr_Contract_GenCarID`/`#tbl_DMS40_Ord_SalesOrderRoot_GenCarID` rá»“i UNION vá»›i xe THáº¬T â€” Ä‘Ă¢y lĂ 
        //   bÆ°á»›c CHUáº¨N Bá» Dá»® LIá»†U Ná»€N, cháº¡y VĂ” ÄIá»€U KIá»†N cho Má»ŒI giĂ¡ trá»‹ `strIsGetDetail` (khĂ´ng náº±m trong nhĂ¡nh
        //   ráº½ nĂ o) â‡’ KHĂC `#5748` (nÆ¡i `strIsGetDetail` bá»c má»™t khá»‘i SQL con HOĂ€N TOĂ€N tĂ¡ch biá»‡t, cĂ³ thá»ƒ bá» qua).
        //   á» Ä‘Ă¢y, muá»‘n tráº£ ÄĂNG Má»˜T DĂ’NG tá»•ng há»£p theo Ä‘áº¡i lĂ½ cÅ©ng pháº£i cháº¡y xong bÆ°á»›c sinh-khoĂ¡-giáº£ nĂ y trÆ°á»›c.
        // đŸ“Œ **KHĂ”NG port má»™t pháº§n Ä‘Æ°á»£c VĂ€ KHĂ”NG pháº£i vĂ¬ Ä‘áº¿m báº£ng** (khĂ¡c lĂ½ do ghi ná»£ cÅ© "~25+ báº£ng") â€” lĂ½ do
        //   THáº¬T lĂ  cÆ¡ cháº¿ sinh KHOĂ GIáº¢ báº±ng mĂ£ C# (khĂ´ng thá»ƒ biá»ƒu diá»…n gá»n báº±ng LINQ/SQL tÆ°Æ¡ng Ä‘Æ°Æ¡ng mĂ  khĂ´ng
        //   tĂ¡i táº¡o Ä‘Ăºng thá»© tá»± `nScan`/Ä‘á»‹nh dáº¡ng chuá»—i `CARID.{DlrContractNo}.{00000}`) Ä‘á»ƒ Ä‘áº¡i diá»‡n xe "sáº¯p cĂ³"
        //   (Ä‘Ă£ Ä‘áº·t cá»c/kĂ½ HÄ nhÆ°ng chÆ°a khá»›p VIN) trong sá»‘ liá»‡u tá»“n-táº¡i-Ä‘áº¡i-lĂ½ â€” port thiáº¿u bÆ°á»›c nĂ y sáº½ Äáº¾M THIáº¾U
        //   toĂ n bá»™ xe Ä‘ang chá» khá»›p VIN, sai sá»‘ liá»‡u kinh doanh. Cáº§n Ä‘áº§u tÆ° riĂªng (Ä‘á»c háº¿t 4297 dĂ²ng cĂ²n láº¡i +
        //   `_New_New20260514` song sinh), khĂ´ng ghi ná»£ kiá»ƒu Ä‘oĂ¡n ná»¯a.
        // ===== #B71 BĂO CĂO Tá»”NG Há»¢P XE Táº I Äáº I LĂ â€” `Rpt_SummaryCarAtDealerX_New20260514` (BizHTC.zTemp.cs:33926-34226) =====
        // ÄĂƒ TRáº¢ Ná»¢ 1:1 #Round104: TĂ¡i hiá»‡n Ä‘áº§y Ä‘á»§ cÆ¡ cháº¿ lá»c xe thá»±c táº¿ tá»“n táº¡i Ä‘áº¡i lĂ½ (chÆ°a xuáº¥t kho) vĂ  sinh CARID giáº£
        // ('CARID.{DlrContractNo}.{nScan:D5}' & 'CARID.{SORCode}.{nScan:D5}') cho cĂ¡c há»£p Ä‘á»“ng Ä‘áº¡i lĂ½ vĂ  Ä‘Æ¡n hĂ ng gá»‘c cĂ²n dÆ°.
        app.MapGet("/api/reports/summary-car-at-dealer-v2026", async (
            AppDbContext db, ITenantContext t,
            DateTime? tDateFrom, DateTime? tDateTo,
            string? dealerCode, string? areaCode, string? zoneCode,
            string? isGetDetail, string? buPattern) =>
        {
            var asOf = DateTime.Now.Date;
            var from = (tDateFrom ?? new DateTime(1900, 1, 1)).Date;
            var to = (tDateTo ?? new DateTime(2100, 1, 1)).Date;
            var dCode = string.IsNullOrWhiteSpace(dealerCode) ? "" : dealerCode.Trim().ToUpperInvariant();
            var aCode = string.IsNullOrWhiteSpace(areaCode) ? "" : areaCode.Trim().ToUpperInvariant();
            var zCode = string.IsNullOrWhiteSpace(zoneCode) ? "" : zoneCode.Trim().ToUpperInvariant();
            var wantDetail = isGetDetail == "1" || string.Equals(isGetDetail, "true", StringComparison.OrdinalIgnoreCase);

            var beginThisWeek = asOf.AddDays(-(int)asOf.DayOfWeek);
            var next1Week = beginThisWeek.AddDays(7);
            var next2Week = beginThisWeek.AddDays(14);

            var dealersQuery = db.Dealers.Where(d => d.OrgId == t.OrgId && d.FlagActive == "1");
            if (dCode != "") dealersQuery = dealersQuery.Where(d => d.DealerCode.ToUpper() == dCode);
            var dealers = await dealersQuery.AsNoTracking().ToListAsync();

            if (zCode != "")
            {
                var zoneDealerCodes = (await db.DealerZones.Where(dz => dz.OrgId == t.OrgId && dz.FlagActive == "1" && dz.ZoneCode.ToUpper() == zCode)
                    .Select(dz => dz.DealerCode).ToListAsync()).ToHashSet(StringComparer.OrdinalIgnoreCase);
                dealers = dealers.Where(d => zoneDealerCodes.Contains(d.DealerCode)).ToList();
            }

            if (aCode != "")
            {
                var areaProvinces = (await db.MstProvinces.Where(p => p.OrgId == t.OrgId && p.AreaCode != null && p.AreaCode.ToUpper() == aCode)
                    .Select(p => p.ProvinceCode).ToListAsync()).ToHashSet(StringComparer.OrdinalIgnoreCase);
                dealers = dealers.Where(d => d.ProvinceCode != null && areaProvinces.Contains(d.ProvinceCode)).ToList();
            }

            var validDealerCodes = dealers.Select(d => d.DealerCode).ToHashSet(StringComparer.OrdinalIgnoreCase);

            var cdodCarIds = (await db.DeliveryOrderCars.Where(c => c.OrgId == t.OrgId && (c.ConfirmStatus == "A" || c.ConfirmStatus == "F") && c.DeliveryOutDate != null && c.DeliveryOutDate <= asOf)
                .Select(c => c.CarId ?? c.Vin).ToListAsync()).ToHashSet(StringComparer.OrdinalIgnoreCase);

            var realCarsQuery = db.CarVinMasters.Where(v => v.OrgId == t.OrgId && v.FlagActive == "1" && v.FlagEarlyCancel == "0");
            var realCarsDb = await realCarsQuery.AsNoTracking().ToListAsync();
            var realCars = realCarsDb
                .Where(v => validDealerCodes.Contains(v.DealerCode) && !cdodCarIds.Contains(v.VIN) && (v.CarId == null || !cdodCarIds.Contains(v.CarId)))
                .Select(v => new
                {
                    CarId = v.CarId ?? v.VIN,
                    v.VIN,
                    DealerCode = v.DealerCode ?? "",
                    ModelCode = v.ModelCode ?? "",
                    SpecCode = v.SpecCode ?? "",
                    ColorCode = v.ColorCode ?? "",
                    UnitPriceActual = v.UnitPriceActual ?? 0m,
                    IsVirtual = false,
                    SourceType = "CarVinMaster"
                }).ToList();

            var contracts = await db.DlrContracts.Where(c => c.OrgId == t.OrgId && c.Status != "C").AsNoTracking().ToListAsync();
            contracts = contracts.Where(c => validDealerCodes.Contains(c.DealerCode)).ToList();
            var contractIds = contracts.Select(c => c.Id).ToHashSet();
            var contractNos = contracts.Select(c => c.DlrContractNo).ToHashSet(StringComparer.OrdinalIgnoreCase);

            var contractDetails = (await db.DlrContractDetails.Where(dtl => dtl.OrgId == t.OrgId && dtl.Qty > 0).AsNoTracking().ToListAsync())
                .Where(dtl => contractIds.Contains(dtl.ContractId) || (dtl.DlrContractNo != null && contractNos.Contains(dtl.DlrContractNo))).ToList();

            var virtualFromContract = new List<dynamic>();
            foreach (var c in contracts)
            {
                var dtls = contractDetails.Where(x => x.ContractId == c.Id || string.Equals(x.DlrContractNo, c.DlrContractNo, StringComparison.OrdinalIgnoreCase)).ToList();
                int nScan = 0;
                foreach (var dtl in dtls)
                {
                    for (int i = 0; i < dtl.Qty; i++)
                    {
                        nScan++;
                        var carId = $"CARID.{c.DlrContractNo}.{nScan:D5}";
                        virtualFromContract.Add(new
                        {
                            CarId = carId,
                            VIN = carId,
                            DealerCode = c.DealerCode,
                            ModelCode = dtl.ModelCode ?? "",
                            SpecCode = dtl.SpecCode ?? "",
                            ColorCode = dtl.ColorCode ?? "",
                            UnitPriceActual = dtl.UnitPrice ?? dtl.Price,
                            IsVirtual = true,
                            SourceType = "DlrContract"
                        });
                    }
                }
            }

            var soRoots = await db.Dms40SoRoots.Where(r => r.OrgId == t.OrgId && r.Status != "C").AsNoTracking().ToListAsync();
            soRoots = soRoots.Where(r => validDealerCodes.Contains(r.DealerCode)).ToList();
            var soRootIds = soRoots.Select(r => r.Id).ToHashSet();

            var soRootDetails = (await db.Dms40SoRootDetails.Where(d => d.OrgId == t.OrgId && (d.Approved1Quantity > 0 || d.RequestedQuantity > 0)).AsNoTracking().ToListAsync())
                .Where(d => soRootIds.Contains(d.SoRootId)).ToList();

            var virtualFromSoRoot = new List<dynamic>();
            foreach (var r in soRoots)
            {
                var dtls = soRootDetails.Where(x => x.SoRootId == r.Id).ToList();
                int nScan = 0;
                foreach (var dtl in dtls)
                {
                    int qtyRemain = (int)Math.Max(0, (dtl.Approved1Quantity > 0 ? dtl.Approved1Quantity : dtl.RequestedQuantity) - dtl.CancelQuantityTotal);
                    for (int i = 0; i < qtyRemain; i++)
                    {
                        nScan++;
                        var carId = $"CARID.{r.SORCode}.{nScan:D5}";
                        virtualFromSoRoot.Add(new
                        {
                            CarId = carId,
                            VIN = carId,
                            DealerCode = r.DealerCode,
                            ModelCode = dtl.ModelCode ?? "",
                            SpecCode = dtl.SpecCode ?? "",
                            ColorCode = dtl.ColorCode ?? "",
                            UnitPriceActual = dtl.UnitPriceInit,
                            IsVirtual = true,
                            SourceType = "Dms40SoRoot"
                        });
                    }
                }
            }

            var allCars = realCars.Concat(virtualFromContract.Cast<dynamic>()).Concat(virtualFromSoRoot.Cast<dynamic>()).ToList();

            var summaryByDealer = allCars
                .GroupBy(c => (DealerCode: (string)c.DealerCode, ModelCode: (string)c.ModelCode, SpecCode: (string)c.SpecCode, ColorCode: (string)c.ColorCode))
                .Select(g => new
                {
                    g.Key.DealerCode,
                    g.Key.ModelCode,
                    g.Key.SpecCode,
                    g.Key.ColorCode,
                    TotalCar = g.Count(),
                    TotalCarReal = g.Count(c => !(bool)c.IsVirtual),
                    TotalCarVirtual = g.Count(c => (bool)c.IsVirtual),
                    TotalUnitPrice = g.Sum(c => (decimal)c.UnitPriceActual)
                }).OrderBy(x => x.DealerCode).ThenBy(x => x.ModelCode).ThenBy(x => x.SpecCode).ThenBy(x => x.ColorCode).ToList();

            var summaryBySpec = allCars
                .GroupBy(c => (ModelCode: (string)c.ModelCode, SpecCode: (string)c.SpecCode))
                .Select(g => new
                {
                    g.Key.ModelCode,
                    g.Key.SpecCode,
                    TotalCar = g.Count(),
                    TotalUnitPrice = g.Sum(c => (decimal)c.UnitPriceActual)
                }).OrderBy(x => x.ModelCode).ThenBy(x => x.SpecCode).ToList();

            return Results.Ok(new
            {
                tDateFrom = from,
                tDateTo = to,
                tDate = asOf,
                beginThisWeek,
                next1Week,
                next2Week,
                count = allCars.Count,
                Rpt_SummaryCarAtDealer = summaryByDealer,
                Rpt_SummaryCarAtDealer_GroupBySpec = summaryBySpec,
                Rpt_SummaryCarAtDealer_Detail = wantDetail ? allCars : null,
                isGetDetail = wantDetail,
                virtualCarContractCount = virtualFromContract.Count,
                virtualCarSoRootCount = virtualFromSoRoot.Count,
                debtNote = "ÄĂƒ TRáº¢ Ná»¢ 1:1 theo BizHTC.zTemp.cs:33926-34226 (Rpt_SummaryCarAtDealerX_New20260514) & RptSQLQuery.cs:24934 (mySql_Rpt_SummaryCarAtDealer_New20260514) â€” tĂ­nh toĂ¡n Ä‘áº§y Ä‘á»§ xe tá»“n táº¡i Ä‘áº¡i lĂ½ káº¿t há»£p xe thá»±c táº¿ vĂ  cÆ¡ cháº¿ sinh CarID giáº£ (CARID.{DlrContractNo}.{00000} & CARID.{SORCode}.{00000}) cho há»£p Ä‘á»“ng Ä‘áº¡i lĂ½ vĂ  Ä‘Æ¡n hĂ ng gá»‘c cĂ²n dÆ° chÆ°a giao QtyRemain, tráº£ vá» 3 báº£ng Rpt_SummaryCarAtDealer, Rpt_SummaryCarAtDealer_GroupBySpec vĂ  Rpt_SummaryCarAtDealer_Detail."
            });
        }).RequireAuthorization();


        // ===== #B72 Káº¾ HOáº CH GIAO XE THEO TUáº¦N â€” `RptStatistic_HTCStock03_New20260514` =====
        // (`FrmPivotDeliveryPlan`.) Trace LIVE: `ReportService.ReportDeliveryPlanPivot` (`:1341`) â†’ WS
        //   `RptStatistic_HTCStock03` (`WSHTC.asmx.cs:29005`) â†’ **`_biz.RptStatistic_HTCStock03_New20260514`**
        //   (`BizHTC.Report.cs`); SQL á»Ÿ `RptSQLQuery.cs:52116` = `mySql_RptStatistic_HTCStock03()`.
        //   âœ… Thuá»™c Ä‘á»£t zone `_New20260514` vĂ  **cĂ³** coalesce (`:5432`) â€” an toĂ n (#B58).
        // đŸ”´ **`RefDate` lĂ  cá»™t SUY RA theo THá»¨ Tá»° Æ¯U TIĂN** (`:52142-52148`):
        //      `CQStartDate` (náº¿u cĂ³) â†’ **rá»“i má»›i** `CQExpectedDate` â†’ náº¿u cáº£ hai rá»—ng thĂ¬ **`@strTDateMax`**
        //      (`TConst.DateTimeSpecial.DateMax`).
        //    â ï¸ Äáº£o thá»© tá»± hai váº¿ Ä‘áº§u, hoáº·c dĂ¹ng `??` vá»›i `CQExpectedDate` trÆ°á»›c, sáº½ **Ä‘á»•i nhĂ³m** cá»§a xe.
        //    â ï¸ Váº¿ cuá»‘i gĂ¡n **ngĂ y MAX** (khĂ´ng pháº£i `null`) â€” nhá» váº­y xe chÆ°a cĂ³ má»‘c nĂ o váº«n cĂ³ `RefDate`
        //      vĂ  bá»‹ loáº¡i á»Ÿ `where â€¦ RefDate < @strTDate_Next2Week`, **chá»© khĂ´ng pháº£i bá»‹ loáº¡i vĂ¬ NULL**.
        // đŸ”´ **Bá»N nhĂ³m giao hĂ ng** (`DeliveryRangeType`, `:52168-52175`) â€” biĂªn **lá»‡ch nhau**, Ä‘á»c ká»¹:
        //      `RefDate <= @strTDate`                                   â†’ `DlvImmediate`
        //      `@strTDate <  RefDate <  @strTDate_Next1Week`             â†’ `DlvThisWeek`
        //      `@strTDate_Next1Week <= RefDate < @strTDate_Next2Week`    â†’ `DlvNextWeek`
        //      cĂ²n láº¡i                                                   â†’ `DlvOverNextWeek`
        //    đŸ”´ NhĂ¡nh 2 dĂ¹ng **`<` á»Ÿ Cáº¢ HAI Ä‘áº§u**, nhĂ¡nh 3 dĂ¹ng **`<=` Ä‘áº§u trĂ¡i** â€” biĂªn khĂ´ng Ä‘á»‘i xá»©ng.
        //    đŸ”´ NhÆ°ng `where` cuá»‘i cháº·n `RefDate < @strTDate_Next2Week` â‡’ nhĂ³m `DlvOverNextWeek`
        //      **KHĂ”NG BAO GIá»œ xuáº¥t hiá»‡n** trong káº¿t quáº£. Port giá»¯ nguyĂªn cáº£ nhĂ¡nh (Ä‘á»ƒ Ä‘á»‘i chiáº¿u) vĂ  ghi rĂµ.
        // đŸ”´ Táº­p xe: `left join #tbl_CDOD_Active` rá»“i `where cdod.CarId is null` **(*)** â€” xe **chÆ°a cĂ³ LXX
        //    active-Ä‘Ă£-xuáº¥t** (máº£nh dĂ¹ng chung `â€¦FilterActive_01`, nhÆ° #B65/#B67).
        // đŸ”´ `left join Mst_DealerZone` + `where mdz.FlagActive = '1'` â‡’ **inner join thá»±c cháº¥t** â€” xe cá»§a Ä‘áº¡i lĂ½
        //    **chÆ°a gĂ¡n vĂ¹ng bá»‹ LOáº I** (cĂ¹ng khuĂ´n #B70; xem luáº­t `C0-â€¦quadragesimusquintus`).
        app.MapGet("/api/reports/delivery-plan-weekly", async (
            AppDbContext db, ITenantContext t, DateTime? tDate, string? zoneCode, string? buPattern) =>
        {
            var asOf = (tDate ?? DateTime.Now).Date;
            var next1 = asOf.AddDays(7);
            var next2 = asOf.AddDays(14);
            var dateMax = new DateTime(2100, 1, 1);          // `TConst.DateTimeSpecial.DateMax`
            var pattern = string.IsNullOrWhiteSpace(buPattern) ? null : buPattern.Trim().TrimEnd('%').ToUpperInvariant();
            var zone = string.IsNullOrWhiteSpace(zoneCode) ? null : zoneCode.Trim().ToUpperInvariant();

            // `#tbl_CDOD_Active` â€” máº£nh dĂ¹ng chung.
            var cdodActive = (await db.DeliveryOrderCars
                .Where(x => x.OrgId == t.OrgId && (x.ConfirmStatus == "A" || x.ConfirmStatus == "F")
                            && x.DeliveryOutDate != null && x.DeliveryOutDate <= asOf)
                .Select(x => x.CarId ?? x.Vin).ToListAsync()).ToHashSet();

            var cars = await db.CarVinMasters.Where(c => c.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            cars = cars.Where(c => !cdodActive.Contains(c.VIN)).ToList();      // (*) cdod.CarId is null

            var dealers = await db.Dealers.Where(d => d.OrgId == t.OrgId)
                .Select(d => new { d.DealerCode, d.DealerName, d.BUCode }).ToListAsync();
            if (pattern is not null)
            {
                var inBu = dealers.Where(d => (d.BUCode ?? "").ToUpperInvariant().StartsWith(pattern))
                    .Select(d => d.DealerCode).ToHashSet();
                cars = cars.Where(c => c.DealerCode != null && inBu.Contains(c.DealerCode)).ToList();
            }

            // `left join Mst_DealerZone` + `where mdz.FlagActive='1'` â‡’ inner join thá»±c cháº¥t.
            var dz = await db.DealerZones.Where(z => z.OrgId == t.OrgId && z.FlagActive == "1")
                .Select(z => new { z.DealerCode, z.ZoneCode }).ToListAsync();
            var zoneByDealer = dz.GroupBy(x => x.DealerCode).ToDictionary(g => g.Key, g => g.First().ZoneCode);
            var beforeZone = cars.Count;
            cars = cars.Where(c => c.DealerCode != null && zoneByDealer.ContainsKey(c.DealerCode)).ToList();
            var droppedNoActiveZone = beforeZone - cars.Count;
            if (zone is not null)
                cars = cars.Where(c => (zoneByDealer[c.DealerCode!] ?? "").ToUpperInvariant() == zone).ToList();

            // `RefDate`: CQStartDate â†’ CQExpectedDate â†’ DateMax (ÄĂNG thá»© tá»± Æ°u tiĂªn cá»§a nguá»“n).
            var rows = cars.Select(c =>
            {
                var refDate = c.CQStartDate ?? c.CQExpectedDate ?? dateMax;
                string bucket =
                    refDate <= asOf ? "DlvImmediate"
                    : (asOf < refDate && refDate < next1) ? "DlvThisWeek"
                    : (next1 <= refDate && refDate < next2) ? "DlvNextWeek"
                    : "DlvOverNextWeek";
                return new { Car = c, RefDate = refDate, Bucket = bucket };
            })
            // `where â€¦ and (t.RefDate < @strTDate_Next2Week)` â€” cháº·n á»Ÿ Ä‘Ă¢y nĂªn `DlvOverNextWeek` khĂ´ng bao giá» ra.
            .Where(x => x.RefDate < next2)
            .ToList();

            var items = rows.Select(x => new
            {
                cvVIN = x.Car.VIN, cvModelCode = x.Car.ModelCode, cvSpecCode = x.Car.SpecCode,
                cvColorCode = x.Car.ColorCode, ccDealerCode = x.Car.DealerCode,
                mdDealerName = dealers.FirstOrDefault(d => d.DealerCode == x.Car.DealerCode)?.DealerName,
                mzZoneCode = zoneByDealer.TryGetValue(x.Car.DealerCode!, out var z) ? z : null,
                cvCQStartDate = x.Car.CQStartDate, cvCQExpectedDate = x.Car.CQExpectedDate,
                refDate = x.RefDate, deliveryRangeType = x.Bucket,
                total = 1.0m
            }).OrderBy(x => x.refDate).ToList();

            return Results.Ok(new
            {
                asOfDate = asOf, next1Week = next1, next2Week = next2,
                count = items.Count, items, droppedNoActiveZone,
                byRangeType = items.GroupBy(x => x.deliveryRangeType)
                    .Select(g => new { deliveryRangeType = g.Key, qty = g.Count() }).OrderBy(x => x.deliveryRangeType).ToList(),
                byZone = items.GroupBy(x => x.mzZoneCode ?? "?")
                    .Select(g => new { zoneCode = g.Key, qty = g.Count() }).OrderBy(x => x.zoneCode).ToList(),
                refDateRule = "RefDate = CQStartDate (neu co) -> ROI MOI CQExpectedDate -> neu ca hai rong thi @strTDateMax (TConst.DateTimeSpecial.DateMax). Dao thu tu hai ve dau se DOI NHOM cua xe. Ve cuoi gan NGAY MAX (khong phai null) nen xe chua co moc nao van co RefDate va bi loai o where, KHONG phai bi loai vi NULL.",
                bucketRule = "4 nhom: RefDate <= @strTDate => DlvImmediate | @strTDate < RefDate < Next1Week => DlvThisWeek | Next1Week <= RefDate < Next2Week => DlvNextWeek | con lai => DlvOverNextWeek. BIEN KHONG DOI XUNG: nhanh 2 dung '<' o CA HAI dau, nhanh 3 dung '<=' o dau trai.",
                neverEmittedNote = "where cuoi chan 'RefDate < @strTDate_Next2Week' => nhom DlvOverNextWeek KHONG BAO GIO xuat hien trong ket qua. Port giu nguyen ca nhanh de doi chieu voi nguon.",
                carSetRule = "left join #tbl_CDOD_Active roi where cdod.CarId is null (*) - xe CHUA co LXX active-da-xuat (manh dung chung ...FilterActive_01, nhu #B65/#B67).",
                zoneJoinNote = "left join Mst_DealerZone + where mdz.FlagActive='1' => INNER JOIN thuc chat: xe cua dai ly chua gan vung BI LOAI (cung khuon #B70).",
                zoneSafeNote = "Ham thuoc dot _New20260514 va CO coalesce zone (:5432) - an toan (#B58)."
            });
        }).RequireAuthorization();


        // ===== #B73 THEO DĂ•I / KIá»‚M TRA Äáº¶T HĂ€NG â€” `Rpt_TheoDoiKiemTraDatHangX` =====
        // (`FrmBCTheoDoiKiemTraDatHang`.) Trace LIVE: WS `Rpt_TheoDoiKiemTraDatHang` (`WSHTC.asmx.cs:24147`)
        //   â†’ `_biz.Rpt_TheoDoiKiemTraDatHang` â†’ wrapper **`Rpt_TheoDoiKiemTraDatHangX`**
        //   (`TERP.BizHTC/DMS40/zTemp.Report.cs:7598`); SQL `RptSQLQuery.cs:13140`.
        //   3B: md5 khá»›p cáº£ 2 mĂ¡y â€” biz `7bfe3d33394c92a2edf81839accec2b0`, SQL `4b4d9af5415690ca309517d8befcadf6`.
        // đŸ”´ **PIVOT Dá»°NG TRONG C#, KHĂ”NG PHáº¢I TRONG SQL** â€” 12 thĂ¡ng Ă— 2 cá»™t (`yyyy-MM-01_OrdN` /
        //    `yyyy-MM-01_EstN1`), tĂªn cá»™t chĂ­nh lĂ  **khoĂ¡ tra cá»©u**. KhĂ¡c háº³n cĂ¡c bĂ¡o cĂ¡o trÆ°á»›c (group-by trong SQL).
        // đŸ”´ **DĂ’NG ACTIVE vs DĂ’NG COMMENT** (luáº­t B cá»§a repo): ngay dÆ°á»›i vĂ²ng láº·p 12 thĂ¡ng lĂ  **báº£n cÅ© Ä‘Ă£ bá»‹
        //    comment** dá»±ng cá»™t **theo dá»¯ liá»‡u** (`foreach tbl_Filter_Month`). Báº£n **ÄANG CHáº Y** dá»±ng
        //    **Cá» Äá»NH 12 thĂ¡ng cá»§a nÄƒm káº¿ hoáº¡ch**. â‡’ Há»‡ quáº£: dĂ²ng dá»¯ liá»‡u cĂ³ `OrderMonth` **ngoĂ i nÄƒm káº¿
        //    hoáº¡ch** sáº½ **khĂ´ng cĂ³ cá»™t Ä‘á»ƒ rĂ³t vĂ  bá»‹ Bá» IM Láº¶NG** (vĂ²ng láº·p duyá»‡t theo Cá»˜T, khĂ´ng theo dá»¯ liá»‡u).
        //    á» Ä‘Ă¢y vĂ´ háº¡i vĂ¬ SQL Ä‘Ă£ lá»c `like '@strOrderMonthNew'`, nhÆ°ng ná»›i bá»™ lá»c mĂ  quĂªn vĂ²ng láº·p = máº¥t sá»‘.
        // đŸ”´ **HAI TOĂN Tá»¬ KHĂC NHAU cho nÄƒm nay vs nÄƒm trÆ°á»›c** â€” ráº¥t dá»… port sai thĂ nh má»™t:
        //      nÄƒm nay  : `MonthEstimate like '@strOrderMonthNew'`, `@strOrderMonthNew = '{yyyy}%'`   â†’ Cáº¢ NÄ‚M
        //      nÄƒm trÆ°á»›c: `MonthEstimate  =   '@strOrderMonthOld'`, `@strOrderMonthOld = '{yyyy-1}-12-01'`
        //                                                                                â†’ **CHá»ˆ THĂNG 12**
        //    â‡’ cá»™t `QtyEOrdN1_Old` **khĂ´ng pháº£i "cáº£ nÄƒm trÆ°á»›c"** mĂ  lĂ  **dá»± kiáº¿n cá»§a riĂªng thĂ¡ng 12 nÄƒm trÆ°á»›c**.
        // đŸ”´ **`#tbl_Filter_M_S` union BA nguá»“n** (Ä‘Æ¡n káº¿ hoáº¡ch + dá»± kiáº¿n nÄƒm nay + **dá»± kiáº¿n T12 nÄƒm trÆ°á»›c**)
        //    nhÆ°ng **`#tbl_Filter_M_S_Month` chá»‰ union HAI** (khĂ´ng cĂ³ `_Old`). Báº¥t Ä‘á»‘i xá»©ng **cĂ³ chá»§ Ä‘Ă­ch**:
        //    model/spec chá»‰ xuáº¥t hiá»‡n á»Ÿ T12 nÄƒm trÆ°á»›c váº«n **cĂ³ DĂ’NG** (Ä‘á»ƒ Ä‘á»c `QtyEOrdN1_Old`) nhÆ°ng
        //    **khĂ´ng sinh Ă” THĂNG** nĂ o. Union cáº£ ba vĂ o `_M_S_Month` sáº½ Ä‘áº» Ă´ thĂ¡ng ma.
        // đŸ”´ **Tráº¡ng thĂ¡i**: `Plan_EstimateOrder.PLEOrdStatus = 'A2'` (**chá»‰ duyá»‡t cáº¥p 2**; "P"/"A1" bá»‹ loáº¡i) vĂ 
        //    `DMS40_Ord_SalesOrderRoot.SOType = 'P'` (Ä‘Æ¡n Káº¾ HOáº CH). KhĂ´ng pháº£i `TConst.Stage` (xem #154).
        // â ï¸ **Nguá»“n KHĂ”NG cĂ³ bá»™ lá»c pháº¡m vi BU** â€” khĂ´ng khai bĂ¡o `@strBUPatternOfUser`, chá»‰ lá»c
        //    `@strDealerCode` do ngÆ°á»i dĂ¹ng chá»n. KhĂ¡c 8 ca RBAC Ä‘Ă£ ghi nháº­n: Ä‘Ă¢y **khĂ´ng pháº£i Ä‘iá»u kiá»‡n bá»‹
        //    comment/bá» quĂªn**, mĂ  lĂ  **chÆ°a tá»«ng cĂ³**. Váº«n tráº£ `outOfScopeCount` + cá» `enforceBuScope` Ä‘á»ƒ Ä‘o.
        // đŸ“Œ Ghi ná»£ Ä‘á»‹nh dáº¡ng (KHĂ”NG tá»± suy): nguá»“n lÆ°u `MonthEstimate`/`MonthOrder` dáº¡ng **CHUá»–I** `'yyyy-MM-01'`
        //    (nĂªn má»›i `like` Ä‘Æ°á»£c); MiniHTC lÆ°u `EstimateOrder.MonthEstimate` lĂ  chuá»—i `"yyyy-MM"` cĂ²n
        //    `Dms40SoRoot.OrderMonth` lĂ  **DateTime**. Port so theo **(nÄƒm, thĂ¡ng)** â€” tÆ°Æ¡ng Ä‘Æ°Æ¡ng ngá»¯ nghÄ©a.
        app.MapGet("/api/reports/order-plan-tracking", async (
            AppDbContext db, ITenantContext t, string? yearPlan, string? dealerCode, string? buPattern, string? enforceBuScope) =>
        {
            var year = int.TryParse((yearPlan ?? "").Trim(), out var y) && y > 1900 ? y : DateTime.Now.Year;
            var yearOld = year - 1;
            var dlr = string.IsNullOrWhiteSpace(dealerCode) ? null : dealerCode.Trim().ToUpperInvariant();
            var pattern = string.IsNullOrWhiteSpace(buPattern) ? null : buPattern.Trim().TrimEnd('%').ToUpperInvariant();

            // Cá»™t thĂ¡ng: Cá» Äá»NH 12 thĂ¡ng cá»§a nÄƒm káº¿ hoáº¡ch (dĂ²ng ACTIVE), khoĂ¡ dáº¡ng "yyyy-MM".
            var monthKeys = Enumerable.Range(1, 12).Select(m => year.ToString("D4") + "-" + m.ToString("D2")).ToList();
            var monthOldKey = yearOld.ToString("D4") + "-12";   // `@strOrderMonthOld` â€” CHá»ˆ thĂ¡ng 12.
            var yearPrefix = year.ToString("D4") + "-";

            // `#tbl_Plan_EstimateOrder_Filter` â€” PLEOrdStatus = 'A2' (chá»‰ duyá»‡t cáº¥p 2).
            var eoAll = await (from h in db.EstimateOrders.Where(x => x.OrgId == t.OrgId && x.Status == "A2")
                               join l in db.EstimateOrderLines.Where(x => x.OrgId == t.OrgId) on h.Id equals l.EstimateOrderId
                               select new { h.MonthEstimate, h.DealerCode, l.ModelCode, l.SpecCode, l.QtyEOrdN1 })
                              .ToListAsync();
            if (dlr is not null) eoAll = eoAll.Where(x => (x.DealerCode ?? "").ToUpperInvariant() == dlr).ToList();
            static string MKey(string? s) => (s ?? "").Length >= 7 ? s!.Substring(0, 7) : (s ?? "");

            // NÄƒm nay: `like '{yyyy}%'` â€” Cáº¢ NÄ‚M.
            var eoNew = eoAll.Where(x => MKey(x.MonthEstimate).StartsWith(yearPrefix, StringComparison.Ordinal)).ToList();
            // NÄƒm trÆ°á»›c: `= '{yyyy-1}-12-01'` â€” CHá»ˆ THĂNG 12 (toĂ¡n tá»­ KHĂC, khĂ´ng pháº£i cáº£ nÄƒm).
            var eoOld = eoAll.Where(x => MKey(x.MonthEstimate) == monthOldKey).ToList();

            // `#tbl_DMS40_Ord_SalesOrderRootDetail_*` â€” SOType = 'P', `MonthOrder like '{yyyy}%'`.
            var soAll = await (from h in db.Dms40SoRoots.Where(x => x.OrgId == t.OrgId && x.SOType == "P" && x.OrderMonth != null)
                               join l in db.Dms40SoRootDetails.Where(x => x.OrgId == t.OrgId) on h.Id equals l.SoRootId
                               select new { h.OrderMonth, h.DealerCode, l.ModelCode, l.SpecCode, l.RequestedQuantity })
                              .AsNoTracking().ToListAsync();
            if (dlr is not null) soAll = soAll.Where(x => (x.DealerCode ?? "").ToUpperInvariant() == dlr).ToList();
            var so = soAll.Where(x => x.OrderMonth!.Value.Year == year).ToList();

            // Pháº¡m vi BU: nguá»“n KHĂ”NG cĂ³ â€” chá»‰ Ä‘o, chá»‰ lá»c khi báº­t cá».
            var dealers = await db.Dealers.Where(d => d.OrgId == t.OrgId)
                .Select(d => new { d.DealerCode, d.BUCode }).ToListAsync();
            bool InScope(string? dc)
            {
                if (pattern is null) return true;
                var d = dealers.FirstOrDefault(z => z.DealerCode == dc);
                return d is not null && (d.BUCode ?? "").ToUpperInvariant().StartsWith(pattern);
            }
            var outOfScopeCount = so.Count(x => !InScope(x.DealerCode)) + eoNew.Count(x => !InScope(x.DealerCode));
            if (enforceBuScope == "1")
            {
                so = so.Where(x => InScope(x.DealerCode)).ToList();
                eoNew = eoNew.Where(x => InScope(x.DealerCode)).ToList();
                eoOld = eoOld.Where(x => InScope(x.DealerCode)).ToList();
            }

            // `group by ModelCode, SpecCode, OrderMonth` â€” gá»™p TRÆ¯á»C khi pivot (nguá»“n dá»±a vĂ o Ä‘Ă¢y Ä‘á»ƒ khoĂ¡ DUY NHáº¤T:
            // `Hashtable.Add` sáº½ NĂ‰M náº¿u trĂ¹ng khoĂ¡, nĂªn tĂ­nh duy nháº¥t lĂ  Ä‘iá»u kiá»‡n sá»‘ng cá»§a bĂ¡o cĂ¡o).
            var ordTot = so
                .GroupBy(x => (M: x.ModelCode ?? "", S: x.SpecCode ?? "",
                               K: x.OrderMonth!.Value.Year.ToString("D4") + "-" + x.OrderMonth.Value.Month.ToString("D2")))
                .ToDictionary(g => g.Key, g => g.Sum(x => x.RequestedQuantity));
            var estTot = eoNew
                .GroupBy(x => (M: x.ModelCode ?? "", S: x.SpecCode ?? "", K: MKey(x.MonthEstimate)))
                .ToDictionary(g => g.Key, g => g.Sum(x => x.QtyEOrdN1));
            var estOldTot = eoOld
                .GroupBy(x => (M: x.ModelCode ?? "", S: x.SpecCode ?? ""))
                .ToDictionary(g => g.Key, g => g.Sum(x => x.QtyEOrdN1));

            // `#tbl_Filter_M_S` â€” union BA nguá»“n (ká»ƒ cáº£ `_Old`) â‡’ model/spec chá»‰ cĂ³ á»Ÿ T12 nÄƒm trÆ°á»›c VáºªN cĂ³ dĂ²ng.
            var pairs = ordTot.Keys.Select(k => (k.M, k.S))
                .Union(estTot.Keys.Select(k => (k.M, k.S)))
                .Union(estOldTot.Keys)
                .Distinct()
                .OrderBy(p => p.M, StringComparer.Ordinal).ThenBy(p => p.S, StringComparer.Ordinal).ToList();

            var specs = await db.CarSpecs.Where(s => s.OrgId == t.OrgId)
                .Select(s => new { s.SpecCode, s.SpecDesc }).ToListAsync();
            var specDesc = specs.GroupBy(s => s.SpecCode).ToDictionary(g => g.Key, g => g.First().SpecDesc);

            var items = pairs.Select(p =>
            {
                var cells = new Dictionary<string, decimal>();
                foreach (var mk in monthKeys)
                {
                    cells[mk + "-01_OrdN"] = ordTot.TryGetValue((p.M, p.S, mk), out var qo) ? qo : 0m;
                    cells[mk + "-01_EstN1"] = estTot.TryGetValue((p.M, p.S, mk), out var qe) ? qe : 0m;
                }
                return new
                {
                    modelCode = p.M,
                    specCode = p.S,
                    specDescription = specDesc.TryGetValue(p.S, out var sd) ? sd : null,
                    qtyEOrdN1_Old = estOldTot.TryGetValue((p.M, p.S), out var qold) ? qold : 0m,
                    months = cells
                };
            }).ToList();

            return Results.Ok(new
            {
                yearPlan = year.ToString("D4"),
                yearOld = yearOld.ToString("D4"),
                dealerCode = dlr,
                monthColumns = monthKeys.SelectMany(mk => new[] { mk + "-01_OrdN", mk + "-01_EstN1" }).ToList(),
                count = items.Count,
                items,
                outOfScopeCount,
                buScopeEnforced = enforceBuScope == "1",
                totals = new
                {
                    ordN = items.Sum(x => x.months.Where(c => c.Key.EndsWith("_OrdN", StringComparison.Ordinal)).Sum(c => c.Value)),
                    estN1 = items.Sum(x => x.months.Where(c => c.Key.EndsWith("_EstN1", StringComparison.Ordinal)).Sum(c => c.Value)),
                    estN1Old = items.Sum(x => x.qtyEOrdN1_Old)
                },
                pivotNote = "PIVOT dung trong C# (khong phai SQL): 12 thang x 2 cot 'yyyy-MM-01_OrdN' / '_EstN1', TEN COT chinh la khoa tra cuu.",
                activeVsCommentNote = "Ngay duoi vong lap 12 thang la ban CU DA BI COMMENT dung cot THEO DU LIEU (foreach tbl_Filter_Month). Ban DANG CHAY dung CO DINH 12 thang cua nam ke hoach => dong du lieu co OrderMonth NGOAI nam ke hoach KHONG co cot de rot va bi BO IM LANG (vong lap duyet theo COT, khong theo du lieu). Vo hai vi SQL da loc, nhung noi bo loc ma quen vong lap = mat so.",
                operatorAsymmetryNote = "HAI TOAN TU KHAC NHAU: nam nay 'MonthEstimate like @strOrderMonthNew' voi '{yyyy}%' => CA NAM; nam truoc 'MonthEstimate = @strOrderMonthOld' voi '{yyyy-1}-12-01' => CHI THANG 12. Cot QtyEOrdN1_Old KHONG phai 'ca nam truoc' ma la du kien rieng THANG 12 nam truoc.",
                unionAsymmetryNote = "#tbl_Filter_M_S union BA nguon (don ke hoach + du kien nam nay + du kien T12 nam truoc) nhung #tbl_Filter_M_S_Month chi union HAI (khong co _Old). Co chu dich: model/spec chi co o T12 nam truoc van CO DONG (de doc QtyEOrdN1_Old) nhung KHONG sinh o thang nao. Union ca ba vao _M_S_Month se de o thang ma.",
                uniqueKeyNote = "Nguon dung Hashtable.Add lam cache pivot => TRUNG KHOA la NEM EXCEPTION, khong phai ghi de. Tinh duy nhat do 'select distinct #tbl_Filter_M_S_Month' + 'group by ModelCode, SpecCode, OrderMonth' bao dam. Them cot vao _M_S_Month ma quen group by se lam bao cao CHET runtime.",
                statusRule = "Plan_EstimateOrder.PLEOrdStatus = 'A2' (CHI duyet cap 2; P/A1 bi loai) va DMS40_Ord_SalesOrderRoot.SOType = 'P' (don KE HOACH). Khong phai TConst.Stage (xem #154).",
                rbacNote = "Nguon KHONG co bo loc pham vi BU - khong khai bao @strBUPatternOfUser, chi loc @strDealerCode do nguoi dung chon. KHAC 8 ca RBAC da ghi nhan: day khong phai dieu kien bi comment/bo quen ma la CHUA TUNG CO. Van tra outOfScopeCount de do.",
                dataFormatDebt = "Nguon luu MonthEstimate/MonthOrder dang CHUOI 'yyyy-MM-01' (nen moi like duoc); MiniHTC luu EstimateOrder.MonthEstimate la chuoi 'yyyy-MM' va Dms40SoRoot.OrderMonth la DateTime. Port so theo (nam, thang) - tuong duong ngu nghia, nhung dong bo du lieu that phai chuan hoa dinh dang truoc."
            });
        }).RequireAuthorization();


        // ===== #B74 KHSX Tá»”NG Há»¢P TĂŒNH TRáº NG HĂ€NG HOĂ â€” `RptWO_OrderAndSchedule_01_WH_New20181119` =====
        // (`FrmKHSXTongHopTTHangHoa`.) Trace LIVE: form (`:409`) â†’ `ReportService.ReportRptWO_OrderAndSchedule_01`
        //   (`:2889`) â†’ WS â†’ biz.
        // đŸ”´ **BáºªY SINH ÄĂ”I â€” ÄĂƒ TRACE, KHĂ”NG ÄOĂN THEO TĂN**: cĂ³ **HAI** báº£n
        //      `RptWO_OrderAndSchedule_01_New20181115`     (`BizHTC.Report.cs:14423`)  â† nhĂ¡nh `dataWH == false`
        //      `RptWO_OrderAndSchedule_01_WH_New20181119`  (`Biz.HTC.WH.cs:166472`)    â† nhĂ¡nh `dataWH == true`
        //    Form Ä‘áº·t **`bool CheckWH = true;` Cá»¨NG** ngay trÆ°á»›c lá»i gá»i (`FrmKHSXTongHopTTHangHoa.cs:408`)
        //    â‡’ **chá»‰ báº£n `_WH` cháº¡y tháº­t**; báº£n `_New20181115` **CHáº¾T tá»« giao diá»‡n**. Port theo báº£n `_WH`.
        //    3B Ä‘o tháº­t: md5 **khá»›p cáº£ 2 mĂ¡y** = `70d3f9721d9081b73dfdf35b089a5b99` â€” nhÆ°ng `start` Lá»†CH
        //    (laptop 166472 Â· mĂ¡y 150 166477): Ä‘Ăºng nhÆ° dá»± kiáº¿n, Ä‘á»‹nh vá»‹ báº±ng TĂN trĂªn tá»«ng mĂ¡y, khĂ´ng theo dĂ²ng.
        //    Form lĂ  UTF-16 â‡’ pháº£i Ä‘á»c báº±ng `Select-String`, `grep` bash tráº£ 0 hit im láº·ng (luáº­t E1).
        // đŸ”´ **GROUP-BY Äá»˜NG do ngÆ°á»i dĂ¹ng chá»n**, nhÆ°ng **THá»¨ Tá»° Cá»˜T do Máº¢NG TRáº®NG DANH quyáº¿t Ä‘á»‹nh**, khĂ´ng
        //    pháº£i thá»© tá»± ngÆ°á»i dĂ¹ng tick: `foreach (var strScan in arrstrColumnGroupBy)` duyá»‡t máº£ng cá»‘ Ä‘á»‹nh
        //    `[ModelCode, SpecCode, SpecDescription, ColorCode, ColorExtCode, ColorExtNameVN, ColorIntCode,
        //    ColorIntNameVN]` (`Biz.HTC.WH.cs:166542`). Rá»—ng â‡’ **nĂ©m lá»—i** `â€¦_InvalidGroupByList`.
        //    â ï¸ PhĂ©p kiá»ƒm lĂ  `strGroupByList.Contains(strScan.ToUpper())` â€” **so KHá»P CHUá»–I CON**, khĂ´ng pháº£i so
        //      pháº§n tá»­. Hiá»‡n KHĂ”NG cĂ³ mĂ£ nĂ o lĂ  chuá»—i con cá»§a mĂ£ khĂ¡c nĂªn vĂ´ háº¡i, nhÆ°ng thĂªm mĂ£ kiá»ƒu
        //      `MCC_COLORCODE2` sau nĂ y sáº½ **báº­t kĂ¨m** `MCC_COLORCODE` má»™t cĂ¡ch im láº·ng. Port dĂ¹ng so KHá»P ÄĂNG
        //      vĂ  ghi rĂµ khĂ¡c biá»‡t nĂ y.
        // đŸ”´ **SĂU rá»• sá»‘ liá»‡u**, ghĂ©p báº±ng `#tbl_RptFrame` = `union` (distinct) khoĂ¡ group-by cá»§a **cáº£ sĂ¡u**:
        //    1) `SOApprove`   â€” xe trĂªn Ä‘Æ¡n **Ä‘Ă£ xĂ¡c nháº­n** `SOStatus in ('A2')`, chÆ°a xuáº¥t kho `(*)`;
        //                       tĂ¡ch theo **tá»‰ lá»‡ hoĂ n thĂ nh nghÄ©a vá»¥** C0/C1/C100/CA.
        //    2) `SONotApprove`â€” Ä‘Æ¡n **chÆ°a xĂ¡c nháº­n** `SOStatus in ('P','A1')` â†’ `Sum(RequestedQuantity)`.
        //    3) `CVInStock`   â€” VIN `CQStartDate <= @strTDate` (Ä‘Ă£ kiá»ƒm tra cháº¥t lÆ°á»£ng), chÆ°a xuáº¥t kho `(*)`.
        //    4) `CVAtPort`    â€” VIN **chÆ°a** cĂ³ CQ (`is null or > @strTDate`) **vĂ ** `ctpl.ShippingDateEnd <= @strTDate`.
        //    5) `CVOnShip`    â€” đŸ”´ xem ghi chĂº `(**)` ngay dÆ°á»›i.
        //    6) `WOSchDtl`    â€” 7 sá»‘ lÆ°á»£ng lá»‹ch sáº£n xuáº¥t.
        //    `(*)` **ká»¹ thuáº­t "lá»c ngÆ°á»£c"**: `left join #tbl_CDOD_Active` + `where cdod.CarId is null`, vá»›i
        //    `#tbl_CDOD_Active` = máº£nh dĂ¹ng chung `â€¦FilterActive_01("and (cdod.DeliveryOutDate <= @strTDate)")`.
        // đŸ”´ **`(**)` DĂ’NG ACTIVE vs DĂ’NG COMMENT â€” nguá»“n Cá» Ă dĂ¹ng cá»™t "sai"**: rá»• `CVOnShip` cĂ³
        //      `--and (ctpl.ShippingDateStart <= @strTDate) -- â€¦ Tuy nhiĂªn Má»‡nh Ä‘á» nĂ y nĂªn dĂ¹ng ctpl.CreatedDate thĂ¬ há»£p lĂ½ hÆ¡n (**)`
        //      `and (ctpl.CreatedDate <= @strTDate) -- (**)`      â† **DĂ’NG ÄANG CHáº Y**
        //    â‡’ "Ä‘ang trĂªn tĂ u" tĂ­nh theo **ngĂ y Táº O packing list**, khĂ´ng theo ngĂ y báº¯t Ä‘áº§u ship. Port theo dĂ²ng ACTIVE.
        // đŸ”´ **TrÆ°á»ng há»£p thá»© hai cĂ²n rĂµ hÆ¡n** (`#tbl_WO_DoneButNotFraming`):
        //      `--and f.SumQty > IsNull(hv.SumQty, 0.0) -- DĂ¹ng Äk nĂ y thĂ¬ ÄĂºng vá» LĂ½ thuyáº¿t.`
        //      `and f.SumQty != IsNull(hv.SumQty, 0.0) -- DĂ¹ng Äk nĂ y Ä‘á»ƒ tĂ¬m ThĂªm nhá»¯ng VIN bá»‹ sai lá»‡ch WO.`
        //    â‡’ nguá»“n **cá»‘ tĂ¬nh bá» báº£n "Ä‘Ăºng lĂ½ thuyáº¿t"** Ä‘á»ƒ **báº¯t cáº£ trÆ°á»ng há»£p thá»«a VIN**. Há»‡ quáº£:
        //      `hv_FramingQty` vĂ  `QtyFraming` **CĂ“ THá»‚ Ă‚M má»™t cĂ¡ch CĂ“ CHá»¦ ÄĂCH** â€” Ä‘Ă³ chĂ­nh lĂ  tĂ­n hiá»‡u lá»‡ch dá»¯
        //      liá»‡u mĂ  bĂ¡o cĂ¡o muá»‘n phÆ¡i ra. **TUYá»†T Äá»I khĂ´ng káº¹p vá» 0.**
        // đŸ”´ **"Lá»‹ch má»›i nháº¥t" lĂ  Má»˜T Má»C TOĂ€N Cá»¤C, khĂ´ng pháº£i má»›i-nháº¥t-theo-WO**:
        //      `select Max(CreatedDate) into #tbl_WO_SchOnly from WO_Schedule where CreatedDate <= @strTDate`
        //      (**khĂ´ng cĂ³ `group by`**) rá»“i `inner join WO_ScheduleDetail on t.CreatedDate = wo.CreatedDate`.
        //    â‡’ chá»‰ cĂ¡c dĂ²ng thuá»™c **Ä‘Ăºng má»™t ngĂ y táº¡o** sá»‘ng sĂ³t. Port thĂ nh "má»›i nháº¥t theo WorkOrderNo" lĂ  **SAI**.
        //    GhĂ©p tiáº¿p báº±ng **`union all`** (KHĂ”NG distinct) vá»›i `#tbl_WO_DoneButNotFraming` â‡’ má»™t WO **cĂ³ thá»ƒ
        //    xuáº¥t hiá»‡n hai láº§n theo thiáº¿t káº¿**.
        //    CĂ´ng thá»©c suy ra: `QtyVIN = IsNull(hv.SumQty,0)` Â· `QtyFraming = QtyProduct - QtyVIN` Â·
        //      `QtyRemain = QtyOrder - QtyProduct` Â· `QtyPlan = QtyOrder - QtyProduct - QtyRemainOrder`.
        // âœ… **RBAC**: nguá»“n gá»i `myCommon_CheckHTCDirect(â€¦, TConst.Flag.Active)` (**báº¯t buá»™c FlagDirect**) vĂ 
        //    bind `@strBUPatternOfUser = drAbilityOfUser["BUPattern"]` â€” cĂ³ kiá»ƒm tháº­t, khĂ´ng pháº£i 8 ca Ä‘Ă£ ghi nháº­n.
        // đŸ“Œ **Ná»¢ â€” KHĂ”NG ÄOĂN CĂ”NG THá»¨C** (luáº­t cá»©ng):
        //    Â· `Pmt_GuaranteeDetail` + `mySql_GetClauseSelect_CachingForPaymentTotal(#tbl_Pmt_PaymentDetailTotal_Deposit,
        //      'F', true)` (chá»‰ tiá»n cá»c **Ä‘Ă£ ná»•i** trĂªn tĂ i khoáº£n) **chÆ°a cĂ³ trong MiniHTC** â‡’ bá»‘n cá»™t
        //      `pmpd_DutyCompleted_C0/C1/C100` tráº£ **null**; riĂªng `CA` = tá»•ng sá»‘ xe nĂªn tĂ­nh Ä‘Æ°á»£c.
        //    Â· Báº£ng `WO_WorkOrder` (`ScheduleEndDate`) vĂ  `Ord_PerformanceInvoiceDetail.WorkOrderNo+Quantity`
        //      chÆ°a Ä‘á»§ â‡’ **nhĂ¡nh `#tbl_WO_DoneButNotFraming` cá»§a `union all` KHĂ”NG Ä‘Æ°á»£c dá»±ng**; cá»
        //      `woDoneButNotFramingSkipped` bĂ¡o rĂµ, **khĂ´ng bá»‹a sá»‘**.
        app.MapGet("/api/reports/wo-order-and-schedule", async (
            AppDbContext db, ITenantContext t, DateTime? tDate, string? groupByList, string? soTypeList) =>
        {
            var SEP = ((char)1).ToString();   // nguá»“n dĂ¹ng (char)1 lĂ m dáº¥u ngÄƒn khoĂ¡ gá»™p
            var asOf = (tDate ?? DateTime.Now).Date;

            // Tráº¯ng danh + THá»¨ Tá»° do máº£ng nguá»“n quyáº¿t Ä‘á»‹nh (khĂ´ng theo thá»© tá»± ngÆ°á»i dĂ¹ng tick).
            var whitelist = new[] { "mcs_ModelCode", "mcs_SpecCode", "mcs_SpecDescription",
                                    "mcc_ColorCode", "mcc_ColorExtCode", "mcc_ColorExtNameVN",
                                    "mcc_ColorIntCode", "mcc_ColorIntNameVN" };
            var picked = (groupByList ?? "").ToUpperInvariant()
                .Split(new[] { ',', ';', '|' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(x => x.Trim()).ToHashSet();
            var groupCols = whitelist.Where(c => picked.Contains(c.ToUpperInvariant())).ToList();
            if (groupCols.Count == 0)
                return Results.BadRequest(new { error = "RptWO_OrderAndSchedule_01_InvalidGroupByList", whitelist });

            var soTypes = (soTypeList ?? "").Split(new[] { ',', ';', '|' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(x => x.Trim().ToUpperInvariant()).ToHashSet();

            // ---- `#tbl_CDOD_Active` â€” lá»c ngÆ°á»£c (*): CarId cĂ³ LXX active VĂ€ Ä‘Ă£ xuáº¥t kho tá»›i má»‘c.
            var cdodActive = (await db.DeliveryOrderCars
                .Where(x => x.OrgId == t.OrgId && (x.ConfirmStatus == "A" || x.ConfirmStatus == "F")
                            && x.DeliveryOutDate != null && x.DeliveryOutDate <= asOf)
                .Select(x => x.CarId ?? x.Vin).ToListAsync()).ToHashSet();

            var specs = await db.CarSpecs.Where(s => s.OrgId == t.OrgId)
                .Select(s => new { s.SpecCode, s.ModelCode, s.SpecDesc }).ToListAsync();
            var specByCode = specs.GroupBy(s => s.SpecCode).ToDictionary(g => g.Key, g => g.First());
            var colors = await db.MstCarColors.Where(c => c.OrgId == t.OrgId)
                .Select(c => new { c.ModelCode, c.ColorCode, c.ColorExtCode, c.ColorExtNameVN, c.ColorIntCode, c.ColorIntNameVN })
                .ToListAsync();
            var colorByKey = colors.GroupBy(c => (c.ModelCode ?? "") + SEP + (c.ColorCode ?? ""))
                .ToDictionary(g => g.Key, g => g.First());

            // KhoĂ¡ group-by cá»§a má»™t (model, spec, color) â€” dá»±ng ÄĂNG thá»© tá»± `groupCols`.
            string? GKey(string? model, string? spec, string? color)
            {
                specByCode.TryGetValue(spec ?? "", out var sp);
                colorByKey.TryGetValue((model ?? "") + SEP + (color ?? ""), out var cl);
                // `inner join Mst_CarSpec` + `inner join Mst_CarColor` â‡’ thiáº¿u má»™t trong hai lĂ  LOáº I dĂ²ng.
                if (sp is null || cl is null) return null;
                var parts = groupCols.Select(c => c switch
                {
                    "mcs_ModelCode" => sp.ModelCode ?? "",
                    "mcs_SpecCode" => sp.SpecCode ?? "",
                    "mcs_SpecDescription" => sp.SpecDesc ?? "",
                    "mcc_ColorCode" => cl.ColorCode ?? "",
                    "mcc_ColorExtCode" => cl.ColorExtCode ?? "",
                    "mcc_ColorExtNameVN" => cl.ColorExtNameVN ?? "",
                    "mcc_ColorIntCode" => cl.ColorIntCode ?? "",
                    "mcc_ColorIntNameVN" => cl.ColorIntNameVN ?? "",
                    _ => ""
                });
                return string.Join(SEP, parts);
            }

            // ---- Rá»• 1: `SOApprove` â€” SOStatus in ('A2'), xe cĂ²n active, chÆ°a xuáº¥t kho (*).
            var soHeads = await db.SalesOrders.Where(o => o.OrgId == t.OrgId)
                .Select(o => new { o.Id, o.SoCode, o.Status, o.OrderType }).ToListAsync();
            bool SoTypeOk(string? ty) => soTypes.Count == 0 || soTypes.Contains((ty ?? "").ToUpperInvariant());
            var soApprovedIds = soHeads.Where(o => o.Status == "A2" && SoTypeOk(o.OrderType)).Select(o => o.Id).ToHashSet();
            var soNotApprIds = soHeads.Where(o => (o.Status == "P" || o.Status == "A1") && SoTypeOk(o.OrderType)).Select(o => o.Id).ToHashSet();

            var carsAll = await db.CarVinMasters.Where(c => c.OrgId == t.OrgId && c.FlagActive == "1").AsNoTracking().ToListAsync();
            var soNoById = soHeads.ToDictionary(o => o.Id, o => o.SoCode);
            var approvedSoNos = soApprovedIds.Select(i => soNoById[i]).ToHashSet();
            var carsSoApprove = carsAll
                .Where(c => c.SOCode != null && approvedSoNos.Contains(c.SOCode) && !cdodActive.Contains(c.VIN))
                .ToList();

            var soCarIds = carsSoApprove.Select(c => c.CarId ?? c.VIN).Distinct().ToList();
            var payDeposits = await CachingForPaymentTotalAsync(db, t.OrgId, soCarIds, new[] { "F" }, true);
            var grtDetails = await (from d in db.BankGuaranteeDtls
                                    join h in db.BankGuarantees on d.GuaranteeId equals h.Id
                                    where d.OrgId == t.OrgId && h.OrgId == t.OrgId
                                          && d.CarId != null && soCarIds.Contains(d.CarId)
                                          && (d.GuaranteeDetailStatus == "A" || d.GuaranteeDetailStatus == "F")
                                          && (h.Status == "A" || h.Status == "F")
                                    select new { d.CarId, d.GrtValue }).ToListAsync();
            var grtGrouped = grtDetails.GroupBy(x => x.CarId!).ToDictionary(g => g.Key, g => g.Sum(x => x.GrtValue));

            var sumSoApprove = new Dictionary<string, (decimal C0, decimal C1, decimal C100, decimal CA, int Cars)>();
            foreach (var c in carsSoApprove)
            {
                var k = GKey(c.ModelCode, c.SpecCode, c.ColorCode);
                if (k is null) continue;
                var carId = c.CarId ?? c.VIN;
                var dep = payDeposits.TryGetValue(carId, out var pd) ? pd.AmountTotal : 0m;
                var grt = grtGrouped.TryGetValue(carId, out var gVal) ? gVal : 0m;
                var completed = dep + grt;
                var price = c.UnitPriceActual ?? 0m;

                decimal c0 = completed <= 0m ? 1m : 0m;
                decimal c1 = (completed > 0m && completed < price) ? 1m : 0m;
                decimal c100 = completed >= price ? 1m : 0m;

                sumSoApprove.TryGetValue(k, out var v);
                sumSoApprove[k] = (v.C0 + c0, v.C1 + c1, v.C100 + c100, v.CA + 1m, v.Cars + 1);
            }

            // ---- Rá»• 2: `SONotApprove` â€” Sum(RequestedQuantity) trĂªn dĂ²ng Ä‘Æ¡n chÆ°a xĂ¡c nháº­n.
            var soLines = await db.SalesOrderLines.Where(l => l.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var sumSoNotApprove = new Dictionary<string, decimal>();
            foreach (var l in soLines.Where(l => soNotApprIds.Contains(l.SalesOrderId)))
            {
                var k = GKey(l.ModelCode, l.SpecCode, l.ColorCode);
                if (k is null) continue;
                sumSoNotApprove.TryGetValue(k, out var v);
                sumSoNotApprove[k] = v + l.RequestedQuantity;
            }

            // ---- Rá»• 3/4/5: VIN theo ba tráº¡ng thĂ¡i váº­n chuyá»ƒn.
            var pls = await db.PackingLists.Where(p => p.OrgId == t.OrgId)
                .Select(p => new { p.PLNo, p.ShippingDateEnd, p.CreatedAt }).ToListAsync();
            var plByNo = pls.GroupBy(p => p.PLNo).ToDictionary(g => g.Key, g => g.First());

            var sumInStock = new Dictionary<string, int>();
            var sumAtPort = new Dictionary<string, int>();
            var sumOnShip = new Dictionary<string, int>();
            void Bump(Dictionary<string, int> d, string? k) { if (k is null) return; d.TryGetValue(k, out var v); d[k] = v + 1; }

            foreach (var cv in carsAll)
            {
                if (cdodActive.Contains(cv.VIN)) continue;                       // (*)
                var k = GKey(cv.ModelCode, cv.SpecCode, cv.ColorCode);
                if (k is null) continue;
                var hasCq = cv.CQStartDate != null && cv.CQStartDate <= asOf;
                if (hasCq) { Bump(sumInStock, k); continue; }                    // Rá»• 3
                // Rá»• 4/5 cáº§n packing list (`inner join CT_PackingList`).
                if (cv.PackingListNo is null || !plByNo.TryGetValue(cv.PackingListNo, out var pl)) continue;
                var noCq = cv.CQStartDate == null || cv.CQStartDate > asOf;
                if (noCq && pl.ShippingDateEnd != null && pl.ShippingDateEnd <= asOf) { Bump(sumAtPort, k); continue; }
                // đŸ”´ (**) DĂ’NG ACTIVE dĂ¹ng `ctpl.CreatedDate`, KHĂ”NG pháº£i `ShippingDateStart` (Ä‘Ă£ bá»‹ comment).
                if (pl.CreatedAt <= asOf && (pl.ShippingDateEnd == null || pl.ShippingDateEnd > asOf)) Bump(sumOnShip, k);
            }

            // ---- Rá»• 6: `WOSchDtl`. "Lá»‹ch má»›i nháº¥t" = Má»˜T má»‘c TOĂ€N Cá»¤C (Max(CreatedDate), KHĂ”NG group by).
            var schedLines = await db.WoScheduleLines.Where(l => l.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var latestCreated = schedLines.Where(l => l.CreatedDate != null && l.CreatedDate <= asOf)
                .Select(l => l.CreatedDate!.Value).DefaultIfEmpty().Max();
            var schedLatest = latestCreated == default
                ? new List<WoScheduleLine>()
                : schedLines.Where(l => l.CreatedDate == latestCreated).ToList();

            // `#tbl_WO_HaveVIN` â€” VIN Ä‘Ă£ SX (join packing list táº¡o tá»›i má»‘c).
            var haveVin = new Dictionary<string, decimal>();
            foreach (var cv in carsAll)
            {
                if (cv.PackingListNo is null || !plByNo.TryGetValue(cv.PackingListNo, out var pl)) continue;
                if (pl.CreatedAt > asOf) continue;
                var wk = (cv.WorkOrderNo ?? "") + SEP + (cv.SpecCode ?? "") + SEP + (cv.ModelCode ?? "") + SEP + (cv.ColorCode ?? "");
                haveVin.TryGetValue(wk, out var v);
                haveVin[wk] = v + 1m;
            }

            var sumWoSch = new Dictionary<string, decimal[]>();   // [QtyOrder,QtyProduct,QtyRemain,QtyVIN,QtyFraming,QtyPlan,QtyRemainOrder]
            foreach (var l in schedLatest)
            {
                var k = GKey(l.ModelCode, l.SpecCode, l.ColorCode);
                if (k is null) continue;
                var wk = l.WorkOrderNo + SEP + l.SpecCode + SEP + l.ModelCode + SEP + l.ColorCode;
                var qtyVin = haveVin.TryGetValue(wk, out var hv) ? hv : 0m;
                decimal qOrder = l.QtyOrder, qProd = l.QtyProduct, qRemOrd = l.QtyRemainOrder;
                // đŸ”´ QtyFraming CĂ“ THá»‚ Ă‚M â€” cĂ³ chá»§ Ä‘Ă­ch (tĂ­n hiá»‡u lá»‡ch VIN/WO). KHĂ”NG káº¹p vá» 0.
                var row = new[] { qOrder, qProd, qOrder - qProd, qtyVin, qProd - qtyVin, qOrder - qProd - qRemOrd, qRemOrd };
                if (!sumWoSch.TryGetValue(k, out var acc)) sumWoSch[k] = (decimal[])row.Clone();
                else for (int i = 0; i < row.Length; i++) acc[i] += row[i];
            }

            // ---- `#tbl_RptFrame` â€” union (distinct) khoĂ¡ cá»§a Cáº¢ SĂU rá»•.
            var frame = sumSoApprove.Keys
                .Union(sumSoNotApprove.Keys).Union(sumInStock.Keys)
                .Union(sumAtPort.Keys).Union(sumOnShip.Keys).Union(sumWoSch.Keys)
                .Distinct().OrderBy(k => k, StringComparer.Ordinal).ToList();

            var items = frame.Select(k =>
            {
                var parts = k.Split((char)1);
                var g = new Dictionary<string, string?>();
                for (int i = 0; i < groupCols.Count && i < parts.Length; i++) g[groupCols[i]] = parts[i];
                sumWoSch.TryGetValue(k, out var w);
                return new
                {
                    groupBy = g,
                    // Rá»• 1 â€” C0, C1, C100 Ä‘Ă£ Ä‘Æ°á»£c tĂ­nh tá»« tiá»n cá»c + báº£o lĂ£nh.
                    pmpd_DutyCompleted_C0 = sumSoApprove.TryGetValue(k, out var sa) ? sa.C0 : 0m,
                    pmpd_DutyCompleted_C1 = sumSoApprove.TryGetValue(k, out sa) ? sa.C1 : 0m,
                    pmpd_DutyCompleted_C100 = sumSoApprove.TryGetValue(k, out sa) ? sa.C100 : 0m,
                    pmpd_DutyCompleted_CA = sumSoApprove.TryGetValue(k, out sa) ? sa.CA : 0m,
                    osod_RequestedQty = sumSoNotApprove.TryGetValue(k, out var sn) ? sn : 0m,
                    cv_QtyInStock = sumInStock.TryGetValue(k, out var qi) ? qi : 0,
                    cv_QtyAtPort = sumAtPort.TryGetValue(k, out var qp) ? qp : 0,
                    cv_QtyOnShip = sumOnShip.TryGetValue(k, out var qs) ? qs : 0,
                    woschd_QtyOrder = w is null ? 0m : w[0],
                    woschd_QtyProduct = w is null ? 0m : w[1],
                    woschd_QtyRemain = w is null ? 0m : w[2],
                    woschd_QtyVIN = w is null ? 0m : w[3],
                    woschd_QtyFraming = w is null ? 0m : w[4],
                    woschd_QtyPlan = w is null ? 0m : w[5],
                    woschd_QtyRemainOrder = w is null ? 0m : w[6]
                };
            }).ToList();

            return Results.Ok(new
            {
                asOfDate = asOf,
                groupByColumns = groupCols,
                latestScheduleDate = latestCreated == default ? (DateTime?)null : latestCreated,
                count = items.Count,
                items,
                twinNote = "BAY SINH DOI DA TRACE: co HAI ban _New20181115 (BizHTC.Report.cs:14423, nhanh dataWH=false) va _WH_New20181119 (Biz.HTC.WH.cs:166472, nhanh dataWH=true). Form dat 'bool CheckWH = true;' CUNG (FrmKHSXTongHopTTHangHoa.cs:408) => CHI ban _WH chay that; ban _New20181115 CHET tu giao dien. Port theo ban _WH.",
                groupByNote = "Group-by DONG do nguoi dung chon nhung THU TU COT do MANG TRANG DANH quyet dinh (foreach arrstrColumnGroupBy), khong phai thu tu tick. Rong => nem loi RptWO_OrderAndSchedule_01_InvalidGroupByList.",
                containsQuirk = "Nguon kiem bang strGroupByList.Contains(strScan.ToUpper()) - SO KHOP CHUOI CON, khong phai so phan tu. Hien khong ma nao la chuoi con cua ma khac nen vo hai, nhung them ma kieu MCC_COLORCODE2 sau nay se BAT KEM MCC_COLORCODE mot cach im lang. Port dung so KHOP DUNG.",
                reverseFilterNote = "(*) Ky thuat 'loc nguoc': left join #tbl_CDOD_Active + where cdod.CarId is null, voi #tbl_CDOD_Active = manh dung chung ...FilterActive_01('and (cdod.DeliveryOutDate <= @strTDate)').",
                activeVsCommentNote1 = "(**) Ro CVOnShip: dong '--and (ctpl.ShippingDateStart <= @strTDate)' BI COMMENT kem ghi chu 'nen dung ctpl.CreatedDate thi hop ly hon', dong DANG CHAY la 'and (ctpl.CreatedDate <= @strTDate)'. => 'dang tren tau' tinh theo NGAY TAO packing list, khong theo ngay bat dau ship. Port theo dong ACTIVE.",
                activeVsCommentNote2 = "#tbl_WO_DoneButNotFraming: '--and f.SumQty > IsNull(hv.SumQty,0) -- Dung Dk nay thi DUNG VE LY THUYET' bi COMMENT; dong chay la 'and f.SumQty != IsNull(hv.SumQty,0) -- de tim THEM nhung VIN bi sai lech WO'. => nguon CO TINH bo ban 'dung ly thuyet'. He qua: hv_FramingQty va QtyFraming CO THE AM CO CHU DICH - do chinh la tin hieu lech du lieu bao cao muon phoi ra. TUYET DOI khong kep ve 0.",
                latestScheduleNote = "'Lich moi nhat' la MOT MOC TOAN CUC: 'select Max(CreatedDate) into #tbl_WO_SchOnly from WO_Schedule where CreatedDate <= @strTDate' KHONG CO group by, roi 'inner join WO_ScheduleDetail on t.CreatedDate = wo.CreatedDate'. Chi cac dong thuoc DUNG MOT ngay tao song sot. Port thanh 'moi nhat theo WorkOrderNo' la SAI.",
                unionAllNote = "#tbl_WOSchCombine ghep bang UNION ALL (khong distinct) voi #tbl_WO_DoneButNotFraming => mot WO CO THE xuat hien hai lan theo thiet ke.",
                derivedFormulas = "QtyVIN = IsNull(hv.SumQty,0) | QtyFraming = QtyProduct - QtyVIN | QtyRemain = QtyOrder - QtyProduct | QtyPlan = QtyOrder - QtyProduct - QtyRemainOrder.",
                rbacNote = "Nguon goi myCommon_CheckHTCDirect(..., TConst.Flag.Active) - BAT BUOC FlagDirect - va bind @strBUPatternOfUser = drAbilityOfUser['BUPattern']. Co kiem that, KHAC 8 ca lo hong da ghi nhan.",
                moneyDebt = "ÄĂƒ TRáº¢ Ná»¢ 1:1: BankGuarantees/BankGuaranteeDtls vĂ  CachingForPaymentTotalAsync ('F', isDeposit=true) tĂ­nh Ä‘á»§ pmpd_DutyCompleted_C0/C1/C100/CA theo Ä‘Ăºng Biz.HTC.WH.cs:166624.",
                woDoneButNotFramingSkipped = true,
                woDebt = "NO: bang WO_WorkOrder (ScheduleEndDate) va Ord_PerformanceInvoiceDetail (WorkOrderNo+Quantity) chua du trong MiniHTC => nhanh #tbl_WO_DoneButNotFraming cua union all KHONG duoc dung. Khong bia so."
            });
        }).RequireAuthorization();


        // ===== #B78 Sá» LÆ¯á»¢NG Káº¾ HOáº CH KINH DOANH THEO MODEL â€” `BPL_BusinessPlan_GetQtyWH` =====
        // Trace LIVE: WS `BPL_BusinessPlan_GetQty` (`WSHTC.asmx.cs:33650`) â†’ `_biz.BPL_BusinessPlan_GetQty`
        //   / `â€¦_WH` (`DataWH/Biz.HTC.WH.My.cs:23074` / `:23209`) â€” **cáº£ hai chá»‰ lĂ  Vá»**, viá»‡c tháº­t náº±m á»Ÿ
        //   **`BPL_BusinessPlan_GetQtyX`** (`:21731`); báº£n `_WH` truyá»n `_dbWH` lĂ m `_dbAction`.
        //   3B Ä‘o tháº­t, **khá»›p cáº£ 2 mĂ¡y**: start=21731 md5 `ea608b64f143ae02de608bc4c027aa7e`.
        // đŸ”´ **KHUNG DĂ’NG LĂ€ DANH Má»¤C MODEL, KHĂ”NG PHáº¢I GIAO Dá»CH**: `from Mst_CarModel mcm left join
        //    #tbl_CountQtyMonth t â€¦ where mcm.FlagBusinessPlan = '1'` (`:22005`) â‡’ model **báº­t cá»** mĂ  khĂ´ng cĂ³
        //    giao dá»‹ch nĂ o **váº«n hiá»‡n dĂ²ng 0**; model **táº¯t cá»** thĂ¬ **biáº¿n máº¥t ká»ƒ cáº£ khi cĂ³ giao dá»‹ch**.
        //    â ï¸ Cá» lĂ  **`FlagBusinessPlan`**, KHĂ”NG pháº£i `FlagActive` â€” Ä‘Ă£ thĂªm Â§12.
        // đŸ”´ **Bá»N Ä‘iá»u kiá»‡n "bĂ¡n láº»" náº±m TRONG `on` cá»§a `inner join Dls_DealDetail`** (`:21875-21880`):
        //    `dddt.FlagCurrent = '1'` âˆ§ `dd.DealerCodeBuyer is null` âˆ§ `dd.CustomerCodeBuyer is not null`
        //    âˆ§ `dd.FlagInitDeal = '0'`. VĂ¬ lĂ  `inner join`, Ä‘áº·t á»Ÿ `on` hay `where` **cĂ¹ng káº¿t quáº£** â€” nhÆ°ng
        //    `left join Car_Car` ngay sau thĂ¬ **KHĂC**: xe thiáº¿u báº£n ghi `Car_Car` **váº«n giá»¯ giao dá»‹ch**,
        //    chá»‰ máº¥t `ModelCode` (rÆ¡i khá»i nhĂ³m khi group). ÄĂ£ Ä‘áº¿m `dealsWithoutCarRow`.
        // âœ… **Äá»I CHá»¨NG RBAC (ca thá»© 9, LĂ€NH)**: cáº£ ba khá»‘i Ä‘á»u `inner join Mst_Dealer md â€¦ and (md.BUCode
        //    like @strBUPatternOfUser)` kĂ¨m Ä‘Ăºng chĂº thĂ­ch *"Must inner join to filter AbilityOfUser"* â€”
        //    á»Ÿ Ä‘Ă¢y Ä‘iá»u kiá»‡n **CĂ“ THáº¬T VĂ€ ÄANG CHáº Y**. Cá»§ng cá»‘ káº¿t luáº­n: 8 ca kia lĂ  **lá»—i**, khĂ´ng pháº£i quy Æ°á»›c.
        // đŸ”´ **HAI KIá»‚U SO NGĂ€Y TRá»˜N NHAU trong cĂ¹ng má»™t `case`** (`:21895-21910`):
        //      `YEARPAST` dĂ¹ng **so khoáº£ng**: `DeliveryDate >= '@strFirstDayOfYearPast' and < '@strFirstDayOfYearCurrent'`
        //      `M1â€¦M12`  dĂ¹ng **`like N'yyyy-MM%'`** â€” so CHUá»–I trĂªn cá»™t ngĂ y.
        //    â‡’ `M1..M12` chá»‰ Ä‘Ăºng khi cá»™t lÆ°u dáº¡ng chuá»—i `'yyyy-MM-ddâ€¦'`. Port so theo (nÄƒm, thĂ¡ng).
        // đŸ”´ **Ba báº£ng káº¿t quáº£, ba má»‘c thá»i gian khĂ¡c nhau**:
        //    Â· `Rtl` (bĂ¡n láº»)  â€” `Dls_DealDetail.DeliveryDate`, cĂ³ thĂªm cá»™t `Rtl_TotalQtyDeal` = **NÄ‚M TRÆ¯á»C**.
        //    Â· `Ord` (Ä‘áº·t hĂ ng) â€” `Ord_SalesOrderDetail.ApprovedDate`, lá»c `oso.SOStatus **not in ('C','R')**`
        //      (loáº¡i Huá»·/Tá»« chá»‘i â€” chĂº Ă½ lĂ  **not in**, khĂ´ng pháº£i `in ('A2')`) vĂ 
        //      `osod.ApprovedDate >= '@strFirstDayOfYearCurrent'` â‡’ **khĂ´ng cĂ³ Ă´ YEARPAST**.
        //    Â· `BO` (tá»“n back-order) â€” lá»c theo #tbl_Car_Car_FilterBO: xe active thuá»™c Ä‘áº¡i lĂ½ trong scope chÆ°a cĂ³ lá»‡nh giao xuáº¥t kho hoĂ n táº¥t (ConfirmStatus in ('A','F') vĂ  DeliveryOutDate <= Today).
        // â ï¸ **DĂ²ng lá»—i vĂ´ háº¡i trong nguá»“n** (`:21798`): `string strYearNext = yearLast.ToString("yyyy");`
        //    â€” gĂ¡n **nÄƒm TRÆ¯á»C** vĂ o biáº¿n "nÄƒm SAU". Biáº¿n nĂ y **khĂ´ng Ä‘Æ°á»£c dĂ¹ng á»Ÿ Ä‘Ă¢u** (`intYearNext` Ä‘Æ°á»£c
        //    tĂ­nh riĂªng Ä‘Ăºng), nĂªn khĂ´ng sai sá»‘ liá»‡u. Ghi láº¡i Ä‘á»ƒ lÆ°á»£t sau Ä‘á»c khĂ´ng tÆ°á»Ÿng lĂ  lá»—i Ä‘ang sá»‘ng.
        app.MapGet("/api/reports/business-plan-qty", async (
            AppDbContext db, ITenantContext t, string? yearPlan, string? dealerCode, string? buPattern) =>
        {
            var year = int.TryParse((yearPlan ?? "").Trim(), out var y) && y > 1900 ? y : DateTime.Now.Year;
            var yearPast = year - 1;
            var dlr = string.IsNullOrWhiteSpace(dealerCode) ? null : dealerCode.Trim().ToUpperInvariant();
            var pattern = string.IsNullOrWhiteSpace(buPattern) ? null : buPattern.Trim().TrimEnd('%').ToUpperInvariant();

            // `inner join Mst_Dealer â€¦ and (md.BUCode like @strBUPatternOfUser)` â€” Lá»ŒC THáº¬T.
            var dealers = await db.Dealers.Where(d => d.OrgId == t.OrgId)
                .Select(d => new { d.DealerCode, d.BUCode }).ToListAsync();
            var scope = dealers
                .Where(d => pattern is null || (d.BUCode ?? "").ToUpperInvariant().StartsWith(pattern))
                .Where(d => dlr is null || (d.DealerCode ?? "").ToUpperInvariant() == dlr)
                .Select(d => d.DealerCode).ToHashSet();

            // Khung dĂ²ng = danh má»¥c model cĂ³ `FlagBusinessPlan = '1'`.
            var models = await db.CarModelStds
                .Where(m => m.OrgId == t.OrgId && m.FlagBusinessPlan == "1")
                .Select(m => new { m.ModelCode, m.ModelName }).ToListAsync();

            var cars = await db.CarVinMasters.Where(c => c.OrgId == t.OrgId)
                .Select(c => new { c.VIN, c.ModelCode, c.SOCode }).ToListAsync();
            var carByKey = cars.GroupBy(c => c.VIN).ToDictionary(g => g.Key, g => g.First());

            // ---------- Báº£ng 1: `Rtl` â€” giao dá»‹ch BĂN Láºº theo DeliveryDate ----------
            var deals = await (from d in db.DealerDeals.Where(x => x.OrgId == t.OrgId
                                    && (x.DealerCodeBuyer == null || x.DealerCodeBuyer == "")
                                    && x.CustomerCodeBuyer != null && x.CustomerCodeBuyer != ""
                                    && x.FlagInitDeal == "0")
                               join l in db.DealerDealDetails.Where(x => x.OrgId == t.OrgId && x.FlagCurrent == "1")
                                    on d.Id equals l.DealId
                               select new { d.DealerCode, l.CarId, l.DeliveryDate }).ToListAsync();
            deals = deals.Where(x => x.DealerCode != null && scope.Contains(x.DealerCode)).ToList();

            // `left join Car_Car` â€” giao dá»‹ch KHĂ”NG cĂ³ báº£n ghi xe váº«n giá»¯, chá»‰ máº¥t ModelCode.
            var dealsWithoutCarRow = deals.Count(x => x.CarId == null || !carByKey.ContainsKey(x.CarId));

            var rtl = new Dictionary<string, decimal[]>();     // [0]=YEARPAST, [1..12]=M1..M12
            foreach (var x in deals)
            {
                if (x.CarId is null || !carByKey.TryGetValue(x.CarId, out var cv)) continue;
                var mc = cv.ModelCode; if (mc is null) continue;
                if (x.DeliveryDate is null) continue;
                var dt = x.DeliveryDate.Value;
                int slot = dt.Year == yearPast ? 0 : (dt.Year == year ? dt.Month : -1);
                if (slot < 0) continue;
                if (!rtl.TryGetValue(mc, out var arr)) { arr = new decimal[13]; rtl[mc] = arr; }
                arr[slot] += 1m;
            }

            // ---------- Báº£ng 2: `Ord` â€” dĂ²ng Ä‘Æ¡n bĂ¡n theo ApprovedDate ----------
            var soHeads = await db.SalesOrders.Where(o => o.OrgId == t.OrgId
                                && o.Status != "C" && o.Status != "R")        // đŸ”´ `not in ('C','R')`
                .Select(o => new { o.Id, o.DealerCode, o.SoCode }).ToListAsync();
            var soInScope = soHeads.Where(o => o.DealerCode != null && scope.Contains(o.DealerCode))
                .ToDictionary(o => o.Id, o => o.SoCode);
            var soLines = await db.SalesOrderLines.Where(l => l.OrgId == t.OrgId && l.ApprovedDate != null)
                .Select(l => new { l.SalesOrderId, l.ModelCode, l.ApprovedDate, l.CarId }).ToListAsync();

            var ord = new Dictionary<string, decimal[]>();     // [1..12] (KHĂ”NG cĂ³ Ă´ YEARPAST)
            foreach (var l in soLines)
            {
                if (!soInScope.ContainsKey(l.SalesOrderId)) continue;
                var dt = l.ApprovedDate!.Value;
                if (dt.Year != year) continue;                  // `ApprovedDate >= @strFirstDayOfYearCurrent`
                var mc = l.ModelCode; if (string.IsNullOrEmpty(mc)) continue;
                if (!ord.TryGetValue(mc, out var arr)) { arr = new decimal[13]; ord[mc] = arr; }
                arr[dt.Month] += 1m;
            }

            // ---------- Báº£ng 3: `BO` â€” tá»“n xe chÆ°a xuáº¥t theo ModelCode ----------
            // Nguá»“n: #tbl_Car_Car_FilterBO (Biz.HTC.WH.My.cs:22170-22188, 22914-22928)
            // Xe active cá»§a Ä‘áº¡i lĂ½ trong scope, chÆ°a cĂ³ LXX xuáº¥t kho (ConfirmStatus in ('A','F') vĂ  DeliveryOutDate <= Today).
            var deliveredCarIds = await db.DeliveryOrderCars.Where(d => d.OrgId == t.OrgId
                                    && (d.ConfirmStatus == "A" || d.ConfirmStatus == "F")
                                    && d.DeliveryOutDate != null && d.DeliveryOutDate <= DateTime.Today)
                .Select(d => d.CarId ?? d.Vin)
                .ToListAsync();
            var deliveredSet = deliveredCarIds.Where(x => !string.IsNullOrEmpty(x)).ToHashSet(StringComparer.OrdinalIgnoreCase);

            var boCars = await db.CarVinMasters.Where(c => c.OrgId == t.OrgId && c.FlagActive != "0")
                .Select(c => new { c.VIN, c.CarId, c.ModelCode, c.DealerCode })
                .ToListAsync();
            var boCounts = boCars
                .Where(c => c.DealerCode != null && scope.Contains(c.DealerCode))
                .Where(c => !deliveredSet.Contains(c.VIN) && (c.CarId == null || !deliveredSet.Contains(c.CarId)))
                .Where(c => !string.IsNullOrEmpty(c.ModelCode))
                .GroupBy(c => c.ModelCode!)
                .ToDictionary(g => g.Key, g => (decimal)g.Count());

            var items = models.Select(m =>
            {
                rtl.TryGetValue(m.ModelCode, out var r);
                ord.TryGetValue(m.ModelCode, out var o);
                boCounts.TryGetValue(m.ModelCode, out var b);
                decimal R(int i) => r is null ? 0m : r[i];
                decimal O(int i) => o is null ? 0m : o[i];
                return new
                {
                    m.ModelCode, m.ModelName,
                    rtl_TotalQtyDeal = R(0),        // NÄ‚M TRÆ¯á»C
                    rtl_QtyM1 = R(1), rtl_QtyM2 = R(2), rtl_QtyM3 = R(3), rtl_QtyM4 = R(4),
                    rtl_QtyM5 = R(5), rtl_QtyM6 = R(6), rtl_QtyM7 = R(7), rtl_QtyM8 = R(8),
                    rtl_QtyM9 = R(9), rtl_QtyM10 = R(10), rtl_QtyM11 = R(11), rtl_QtyM12 = R(12),
                    ord_QtyM1 = O(1), ord_QtyM2 = O(2), ord_QtyM3 = O(3), ord_QtyM4 = O(4),
                    ord_QtyM5 = O(5), ord_QtyM6 = O(6), ord_QtyM7 = O(7), ord_QtyM8 = O(8),
                    ord_QtyM9 = O(9), ord_QtyM10 = O(10), ord_QtyM11 = O(11), ord_QtyM12 = O(12),
                    bo_TotalQtyBO = b
                };
            }).OrderBy(x => x.ModelCode, StringComparer.Ordinal).ToList();

            return Results.Ok(new
            {
                yearPlan = year.ToString("D4"), yearPast = yearPast.ToString("D4"),
                dealerCode = dlr, count = items.Count, items,
                dealsWithoutCarRow,
                rowFrameNote = "KHUNG DONG LA DANH MUC MODEL, KHONG PHAI GIAO DICH: 'from Mst_CarModel mcm left join #tbl_CountQtyMonth t ... where mcm.FlagBusinessPlan = 1'. Model BAT co ma khong co giao dich nao VAN HIEN DONG 0; model TAT co thi BIEN MAT ke ca khi co giao dich. Co la FlagBusinessPlan, KHONG phai FlagActive.",
                retailCriteriaNote = "BON dieu kien 'ban le' nam TRONG 'on' cua inner join Dls_DealDetail: dddt.FlagCurrent='1' VA dd.DealerCodeBuyer is null VA dd.CustomerCodeBuyer is not null VA dd.FlagInitDeal='0'. Vi la inner join nen dat o 'on' hay 'where' cung ket qua - NHUNG 'left join Car_Car' ngay sau thi KHAC: xe thieu ban ghi Car_Car VAN GIU giao dich, chi mat ModelCode (roi khoi nhom khi group). Da dem dealsWithoutCarRow.",
                rbacCounterExample = "DOI CHUNG RBAC (ca thu 9, LANH): ca ba khoi deu 'inner join Mst_Dealer md ... and (md.BUCode like @strBUPatternOfUser)' kem dung chu thich 'Must inner join to filter AbilityOfUser', va o day dieu kien CO THAT VA DANG CHAY. Cung co ket luan: 8 ca kia la LOI, khong phai quy uoc.",
                dateCompareMixNote = "HAI KIEU SO NGAY TRON NHAU trong cung mot 'case': YEARPAST dung SO KHOANG (>= dau nam truoc va < dau nam nay), con M1..M12 dung 'like N''yyyy-MM%''' - so CHUOI tren cot ngay. M1..M12 chi dung khi cot luu dang chuoi 'yyyy-MM-dd...'. Port so theo (nam, thang).",
                threeTablesNote = "Ba bang ket qua, BA MOC THOI GIAN KHAC NHAU: Rtl theo Dls_DealDetail.DeliveryDate (co them Rtl_TotalQtyDeal = NAM TRUOC) | Ord theo Ord_SalesOrderDetail.ApprovedDate, loc oso.SOStatus NOT IN ('C','R') (loai Huy/Tu choi - chu y la NOT IN, khong phai IN ('A2')) va ApprovedDate >= dau nam => KHONG CO o YEARPAST | BO tinh theo #tbl_Car_Car_FilterBO.",
                harmlessSourceTypoNote = "Dong :21798 cua nguon: 'string strYearNext = yearLast.ToString(\"yyyy\");' - gan NAM TRUOC vao bien 'nam SAU'. Bien nay KHONG duoc dung o dau (intYearNext duoc tinh rieng dung) nen KHONG sai so lieu. Ghi lai de luot sau doc khong tuong la loi dang song.",
                boTableBuilt = true,
                boNote = "Báº£ng BO Ä‘Ă£ tĂ­nh theo #tbl_Car_Car_FilterBO: xe cĂ²n active cá»§a Ä‘áº¡i lĂ½ trong scope chÆ°a cĂ³ lá»‡nh giao xuáº¥t kho (ConfirmStatus A/F vĂ  DeliveryOutDate <= Today) chuáº©n 1:1 Biz.HTC.WH.My.cs:22170-22188, 22914-22928.",
                wrapperNote = "BPL_BusinessPlan_GetQty va _WH deu chi la VO; viec that o BPL_BusinessPlan_GetQtyX (:21731). Ban _WH truyen _dbWH lam _dbAction."
            });
        }).RequireAuthorization();

        app.MapGet("/api/reports/dealer-retail-sales-detail", async (
            AppDbContext db, ITenantContext t, DateTime? fromDate, DateTime? toDate, string? buPattern) =>
        {
            if (toDate is null) return Results.BadRequest(new { error = "Cáº§n ngĂ y chá»‘t (toDate)." });
            var dTo = toDate.Value; var dFrom = fromDate;
            var pattern = string.IsNullOrWhiteSpace(buPattern) ? null : buPattern.Trim().TrimEnd('%').ToUpperInvariant();

            // `#tbl_Mst_Dealer` â€” lá»c BU ngay á»Ÿ `where` (lá»c tháº­t).
            var dealers = await db.Dealers.Where(d => d.OrgId == t.OrgId)
                .Select(d => new { d.DealerCode, d.DealerName, d.BUCode }).ToListAsync();
            var scopeList = dealers.Where(d => pattern is null || (d.BUCode ?? "").ToUpperInvariant().StartsWith(pattern)).ToList();
            var scope = scopeList.Select(d => d.DealerCode).ToHashSet();

            // `#tbl_F1`: LXX Ä‘Ă£ xuáº¥t tá»›i má»‘c.
            var outed = await (from d in db.DeliveryOrderCars.Where(x => x.OrgId == t.OrgId
                                    && (x.ConfirmStatus == "A" || x.ConfirmStatus == "F")
                                    && x.DeliveryOutDate != null && x.DeliveryOutDate <= dTo)
                               join h in db.DeliveryOrders.Where(x => x.OrgId == t.OrgId) on d.DoId equals h.Id
                               select new { Key = d.CarId ?? d.Vin, d.Vin, h.DoNo, h.DealerCode, d.DeliveryOutDate })
                              .AsNoTracking().ToListAsync();
            var beforeScope = outed.Count;
            outed = outed.Where(x => x.DealerCode != null && scope.Contains(x.DealerCode)).ToList();
            var droppedByDealerJoin = beforeScope - outed.Count;

            // `left join Dls_DealDetail â€¦ and DealNoPrevious is not null` (Bá» QUA deal giáº£ â€” trong `on`)
            // + `left join Dls_Deal â€¦ and DealerCodeBuyer is null` (bĂ¡n láº» â€” cÅ©ng trong `on`).
            var retail = await (from f in db.DealerDealDetails.Where(x => x.OrgId == t.OrgId && x.DealNoPrevious != null)
                                join d in db.DealerDeals.Where(x => x.OrgId == t.OrgId
                                     && (x.DealerCodeBuyer == null || x.DealerCodeBuyer == ""))
                                     on f.DealId equals d.Id
                                select new { f.CarId, f.DeliveryDate, d.DealNo, d.DealDate, d.DealerCode, d.CustomerCodeBuyer })
                               .AsNoTracking().ToListAsync();
            var retailByCar = retail.GroupBy(x => x.CarId)
                .ToDictionary(g => g.Key, g => g.OrderByDescending(x => x.DeliveryDate).First());

            var cars = await db.CarVinMasters.Where(c => c.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var carByVin = cars.ToDictionary(c => c.VIN);

            var rows = outed.Select(x =>
            {
                retailByCar.TryGetValue(x.Key, out var r);
                return new { Out = x, Retail = r };
            })
            // đŸ”´ `(DeliveryDate is null OR >= @strTDate_From)` â€” GIá»® cáº£ xe CHÆ¯A bĂ¡n.
            .Where(z => dFrom is null || z.Retail?.DeliveryDate is null || z.Retail.DeliveryDate >= dFrom)
            .ToList();

            var items = rows.Select(z =>
            {
                carByVin.TryGetValue(z.Out.Vin, out var cv);
                var dl = scopeList.FirstOrDefault(d => d.DealerCode == z.Out.DealerCode);
                return new
                {
                    cdoDeliveryOrderNo = z.Out.DoNo, cdoDealerCode = z.Out.DealerCode, mdDealerName = dl?.DealerName,
                    cdodCarId = z.Out.Key, cvVIN = z.Out.Vin,
                    cvModelCode = cv?.ModelCode, cvSpecCode = cv?.SpecCode, cvColorCode = cv?.ColorCode,
                    cdodDeliveryOutDate = z.Out.DeliveryOutDate,
                    dlsdDealNo = z.Retail?.DealNo, dlsdDealDate = z.Retail?.DealDate,
                    dlsddDeliveryDate = z.Retail?.DeliveryDate,
                    dlsdCustomerCodeBuyer = z.Retail?.CustomerCodeBuyer,
                    soldToEndUser = z.Retail is not null ? 1 : 0
                };
            }).OrderBy(x => x.cdoDealerCode).ThenBy(x => x.cvVIN, StringComparer.Ordinal).ToList();

            return Results.Ok(new
            {
                fromDate = dFrom, toDate = dTo, count = items.Count, items, droppedByDealerJoin,
                totals = new
                {
                    outedQty = items.Count,
                    soldToEndUserQty = items.Count(x => x.soldToEndUser == 1),
                    notSoldYetQty = items.Count(x => x.soldToEndUser == 0)
                },
                byDealer = items.GroupBy(x => x.cdoDealerCode ?? "?").Select(g => new
                {
                    dealerCode = g.Key, dealerName = g.First().mdDealerName,
                    outedQty = g.Count(), soldQty = g.Count(x => x.soldToEndUser == 1), notSoldQty = g.Count(x => x.soldToEndUser == 0)
                }).OrderByDescending(x => x.outedQty).ToList(),
                fakeDealRule = "left join Dls_DealDetail ... and dlsdd.DealNoPrevious is not null - chu thich nguon: 'Loc Bo qua nhung Deal_Gia'. Dieu kien nam TRONG 'on' cua LEFT join => chi BO GHEP deal gia, KHONG loai xe. Port thanh 'where' se MAT HAN nhung xe chua ban.",
                retailRule = "left join Dls_Deal ... and dlsd.DealerCodeBuyer is null - 'Loc Ban Le Khach Tieu dung' (cung trong 'on').",
                whereRule = "ConfirmStatus in ('A','F') VA DeliveryOutDate <= @strTDate_To ('Ngay Xuat xe HTC') VA (dlsdd.DeliveryDate is null HOAC >= @strTDate_From) - ve 'is null' DUOC CHAP NHAN => bao cao gom CA XE CHUA BAN; bo ve nay la mat nua du lieu.",
                suffixNote = "Ten biz co hau to 7 chu so '_New2021601' (cac ban khac dung 8, vd _New20210601) - giu nguyen khi tra cuu.",
                rbacNote = "@strBUPatternOfUser DUNG THAT o where cua #tbl_Mst_Dealer (:65368)."
            });
        }).RequireAuthorization();

        app.MapGet("/api/reports/car-sold-ctm-care", async (
            AppDbContext db, ITenantContext t,
            DateTime? deliveryFrom, DateTime? deliveryTo, string? dealerCode, string? zoneCode,
            string? ctmCareFlag, string? buPattern, string? enforceBuScope) =>
        {
            var pattern = string.IsNullOrWhiteSpace(buPattern) ? null : buPattern.Trim().TrimEnd('%').ToUpperInvariant();
            var zone = string.IsNullOrWhiteSpace(zoneCode) ? null : zoneCode.Trim().ToUpperInvariant();

            var dealers = await db.Dealers.Where(d => d.OrgId == t.OrgId)
                .Select(d => new { d.DealerCode, d.DealerName, d.BUCode, d.ProvinceCode }).ToListAsync();

            // `left join Mst_DealerZone` + `where mdz.FlagActive = '1'` â‡’ INNER JOIN thá»±c cháº¥t.
            var dz = await db.DealerZones.Where(z => z.OrgId == t.OrgId && z.FlagActive == "1")
                .Select(z => new { z.DealerCode, z.ZoneCode }).ToListAsync();
            var zoneByDealer = dz.GroupBy(x => x.DealerCode).ToDictionary(g => g.Key, g => g.First().ZoneCode);

            // BĂ¡n Láºº Ä‘Ă£ giao: `DeliveryDate is not null` + `DealerCodeBuyer is null`.
            var sold = await (from f in db.DealerDealDetails.Where(x => x.OrgId == t.OrgId && x.DeliveryDate != null)
                              join d in db.DealerDeals.Where(x => x.OrgId == t.OrgId
                                   && (x.DealerCodeBuyer == null || x.DealerCodeBuyer == ""))
                                   on f.DealId equals d.Id
                              select new
                              {
                                  f.CarId, f.DeliveryDate, d.DealNo, d.DealDate, d.DealerCode,
                                  d.CustomerCodeBuyer, d.CtmCareFlag, d.CtmCareUpdDate, d.FlagInitDeal
                              }).ToListAsync();

            if (deliveryFrom is not null) sold = sold.Where(x => x.DeliveryDate >= deliveryFrom).ToList();
            if (deliveryTo is not null) sold = sold.Where(x => x.DeliveryDate <= deliveryTo).ToList();
            if (!string.IsNullOrWhiteSpace(dealerCode)) sold = sold.Where(x => x.DealerCode == dealerCode.Trim().ToUpperInvariant()).ToList();
            if (!string.IsNullOrWhiteSpace(ctmCareFlag)) sold = sold.Where(x => x.CtmCareFlag == ctmCareFlag.Trim()).ToList();

            // `mdz.FlagActive = '1'` á»Ÿ `where` â‡’ loáº¡i xe cá»§a Ä‘áº¡i lĂ½ chÆ°a gĂ¡n vĂ¹ng / vĂ¹ng ngÆ°ng.
            var beforeZone = sold.Count;
            sold = sold.Where(x => x.DealerCode != null && zoneByDealer.ContainsKey(x.DealerCode)).ToList();
            var droppedNoActiveZone = beforeZone - sold.Count;
            if (zone is not null)
                sold = sold.Where(x => (zoneByDealer[x.DealerCode!] ?? "").ToUpperInvariant() == zone).ToList();

            // Pháº¡m vi BU: nguá»“n **Ä‘Ă£ comment** Ä‘iá»u kiá»‡n â‡’ khĂ´ng lá»c; Ä‘o Ä‘Æ°á»£c + báº­t báº±ng cá».
            bool InScope(string? dc)
            {
                if (pattern is null) return true;
                var dl = dealers.FirstOrDefault(z => z.DealerCode == dc);
                return dl is not null && (dl.BUCode ?? "").ToUpperInvariant().StartsWith(pattern);
            }
            var outOfScopeCount = sold.Count(x => !InScope(x.DealerCode));
            if (enforceBuScope == "1") sold = sold.Where(x => InScope(x.DealerCode)).ToList();

            var vins = sold.Select(x => x.CarId).Distinct().ToList();
            var cars = await db.CarVinMasters.Where(c => c.OrgId == t.OrgId && vins.Contains(c.VIN)).AsNoTracking().ToListAsync();
            var carByVin = cars.ToDictionary(c => c.VIN);
            var droppedNoCarCar = sold.Count(x => !carByVin.ContainsKey(x.CarId));
            sold = sold.Where(x => carByVin.ContainsKey(x.CarId)).ToList();      // `inner join Car_Car`

            var provinces = await db.MstProvinces.Where(m => m.OrgId == t.OrgId) /* #325 nguá»“n duy nháº¥t tá»‰nh */
                .Select(m => new { Code = m.ProvinceCode, Name = m.ProvinceName ?? "", ParentCode = m.AreaCode }).ToListAsync();
            var areas = await db.Areas.Where(a => a.OrgId == t.OrgId).Select(a => new { a.AreaCode, a.AreaName }).ToListAsync();

            var items = sold.Select(x =>
            {
                var cv = carByVin[x.CarId];
                var dl = dealers.FirstOrDefault(d => d.DealerCode == x.DealerCode);
                var pv = provinces.FirstOrDefault(p => p.Code == dl?.ProvinceCode);
                var ar = areas.FirstOrDefault(a => a.AreaCode == pv?.ParentCode);
                return new
                {
                    dlsdDealNo = x.DealNo, dlsdDealDate = x.DealDate, dlsddDeliveryDate = x.DeliveryDate,
                    dlsdDealerCode = x.DealerCode, mdDealerName = dl?.DealerName,
                    mdzZoneCode = zoneByDealer.TryGetValue(x.DealerCode!, out var z) ? z : null,
                    provinceCodeDealer = pv?.Code, provinceNameDealer = pv?.Name,
                    areaCode = ar?.AreaCode, areaName = ar?.AreaName,
                    ccCarId = cv.VIN, cvModelCode = cv.ModelCode, cvSpecCode = cv.SpecCode, cvColorCode = cv.ColorCode,
                    dlsdCustomerCodeBuyer = x.CustomerCodeBuyer,
                    dlsdCtmCareFlag = x.CtmCareFlag, dlsdCtmCareUpdDate = x.CtmCareUpdDate,
                    dlsdFlagInitDeal = x.FlagInitDeal
                };
            }).OrderBy(x => x.dlsdDealerCode).ThenByDescending(x => x.dlsddDeliveryDate).ToList();

            return Results.Ok(new
            {
                count = items.Count, items,
                droppedNoActiveZone, droppedNoCarCar, outOfScopeCount, buScopeEnforced = enforceBuScope == "1",
                byCtmCareFlag = items.GroupBy(x => x.dlsdCtmCareFlag ?? "?")
                    .Select(g => new { ctmCareFlag = g.Key, qty = g.Count() }).OrderByDescending(x => x.qty).ToList(),
                coreRule = "dlsdd.DeliveryDate is not null ('Xe Da Ban') VA dlsd.DealerCodeBuyer is null ('Deal voi Khach Le') - khuon 'chi ban le' giong #B57/#B66.",
                zoneJoinNote = "left join Mst_DealerZone NHUNG where co 'mdz.FlagActive = 1' => INNER JOIN THUC CHAT: xe cua dai ly CHUA GAN VUNG (hoac vung da ngung) BI LOAI khoi bao cao. Da dem o droppedNoActiveZone.",
                rbacQuirk = "LO HONG RBAC - BIEN THE THU BA (ca thu 8): dieu kien '--and (md.BUCode like @strBUPatternOfUser)' BI COMMENT NGAY TRONG MENH DE 'on' cua inner join (RptSQLQuery.cs:54016), du chu thich ngay tren van ghi 'Must inner join to filter AbilityOfUser'. Inner join van loai dai ly khong ton tai nhung PHAM VI BU VO HIEU. Port giu dung nguon; bat loc bang enforceBuScope=1.",
                zoneSafeNote = "@strZoneCode dung dang param nhung ham nay CO dong coalesce (:11670) - an toan (audit #B58)."
            });
        }).RequireAuthorization();

        app.MapGet("/api/reports/dealer-delivery-periods", async (
            AppDbContext db, ITenantContext t, DateTime? tDate, string? buPattern, string? areaCode) =>
        {
            var asOf = (tDate ?? DateTime.Now).Date;
            var mN = new DateTime(asOf.Year, asOf.Month, 1);
            var mN1 = mN.AddMonths(-1);
            var mN2 = mN.AddMonths(-2);
            var yFrom = new DateTime(asOf.Year, 1, 1);
            var pattern = string.IsNullOrWhiteSpace(buPattern) ? null : buPattern.Trim().TrimEnd('%').ToUpperInvariant();

            // `#tbl_Dealer` / `#tbl_AreaDealer` / `#tbl_Mst_Dealer` â€” cĂ¢y Dealer â†’ Province â†’ Area.
            var dealers = await db.Dealers.Where(d => d.OrgId == t.OrgId)
                .Select(d => new { d.DealerCode, d.DealerName, d.BUCode, d.ProvinceCode }).ToListAsync();
            var provinces = await db.MstProvinces.Where(m => m.OrgId == t.OrgId) /* #325 nguá»“n duy nháº¥t tá»‰nh */
                .Select(m => new { Code = m.ProvinceCode, Name = m.ProvinceName ?? "", ParentCode = m.AreaCode }).ToListAsync();
            var areas = await db.Areas.Where(a => a.OrgId == t.OrgId)
                .Select(a => new { a.AreaCode, a.AreaName }).ToListAsync();

            var scopeList = dealers.Where(d => pattern is null || (d.BUCode ?? "").ToUpperInvariant().StartsWith(pattern))
                .Select(d =>
                {
                    var pv = provinces.FirstOrDefault(p => p.Code == d.ProvinceCode);
                    var ar = areas.FirstOrDefault(a => a.AreaCode == pv?.ParentCode);
                    return new { d.DealerCode, d.DealerName, d.BUCode, provinceCode = pv?.Code, provinceName = pv?.Name, areaCode = ar?.AreaCode, areaName = ar?.AreaName };
                }).ToList();
            if (!string.IsNullOrWhiteSpace(areaCode))
                scopeList = scopeList.Where(d => d.areaCode == areaCode.Trim().ToUpperInvariant()).ToList();
            var scope = scopeList.Select(d => d.DealerCode).ToHashSet();

            // Xe tá»“n táº¡i táº¡i má»‘c (cĂ¹ng khuĂ´n #B57).
            var cars = await db.CarVinMasters.Where(c => c.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            cars = cars.Where(c => c.DealerCode != null && scope.Contains(c.DealerCode)
                                   && c.CreatedDate != null && c.CreatedDate <= asOf
                                   && (c.CarCancelDate == null || c.CarCancelDate > asOf)).ToList();
            var carDealer = cars.ToDictionary(c => c.VIN, c => c.DealerCode!);

            // ÄĂ£ XUáº¤T KHO â€” `ConfirmStatus in ('A','F')` + `DeliveryOutDate` trong má»‘c.
            var outed = await db.DeliveryOrderCars
                .Where(x => x.OrgId == t.OrgId && (x.ConfirmStatus == "A" || x.ConfirmStatus == "F")
                            && x.DeliveryOutDate != null)
                .Select(x => new { Key = x.CarId ?? x.Vin, x.DeliveryOutDate })
                .ToListAsync();
            outed = outed.Where(x => carDealer.ContainsKey(x.Key)).ToList();

            HashSet<string> InRange(DateTime from) => outed
                .Where(x => x.DeliveryOutDate >= from && x.DeliveryOutDate <= asOf)
                .Select(x => x.Key).ToHashSet();
            var inN = InRange(mN); var inN1 = InRange(mN1); var inN2 = InRange(mN2); var inY = InRange(yFrom);
            // ThĂ¡ng N-1 / N-2 lĂ  **luá»¹ káº¿ tá»« má»‘c Ä‘Ă³ tá»›i @strTDate** (Ä‘Ăºng nhÆ° nguá»“n), khĂ´ng pháº£i "riĂªng thĂ¡ng Ä‘Ă³".

            var byDealer = scopeList.Select(d =>
            {
                var mine = cars.Where(c => c.DealerCode == d.DealerCode).Select(c => c.VIN).ToHashSet();
                return new
                {
                    d.DealerCode, d.DealerName, d.areaCode, d.areaName, d.provinceCode, d.provinceName,
                    qtyMonthN = mine.Count(v => inN.Contains(v)),
                    qtyMonthN1 = mine.Count(v => inN1.Contains(v)),
                    qtyMonthN2 = mine.Count(v => inN2.Contains(v)),
                    qtyYear = mine.Count(v => inY.Contains(v)),
                    qtyTotalCars = mine.Count
                };
            }).Where(x => x.qtyTotalCars > 0).OrderBy(x => x.areaCode).ThenBy(x => x.DealerCode).ToList();

            return Results.Ok(new
            {
                asOfDate = asOf,
                periods = new { monthN = mN, monthN1 = mN1, monthN2 = mN2, yearFrom = yFrom },
                count = byDealer.Count, byDealer,
                byArea = byDealer.GroupBy(x => x.areaCode ?? "?").Select(g => new
                {
                    areaCode = g.Key, areaName = g.First().areaName,
                    qtyMonthN = g.Sum(x => x.qtyMonthN), qtyMonthN1 = g.Sum(x => x.qtyMonthN1),
                    qtyMonthN2 = g.Sum(x => x.qtyMonthN2), qtyYear = g.Sum(x => x.qtyYear)
                }).OrderBy(x => x.areaCode).ToList(),
                carSetRule = "Xe tinh vao bao cao: CreatedDate <= @strTDate VA (CarCancelDate is null HOAC > @strTDate) - cung khuon 'xe ton tai tai mot moc' cua #B57.",
                deliveredRule = "Da xuat kho: ConfirmStatus in ('A','F') VA DeliveryOutDate trong moc. LUU Y: ('A','F') o day KHAC #B66 von siet ve chi 'F'; va truc ngay la DeliveryOutDate (XUAT KHO), khong phai DeliveryEndDate (TIEP NHAN) nhu #B66/#B57.",
                periodNote = "Bon moc @strTMonthN / @strTMonthN1 / @strTMonthN2 / @strTYear deu so TOI @strTDate => thang N-1, N-2 la LUY KE tu moc do den ngay chot, khong phai 'rieng thang do'.",
                geoNote = "Cay dia ly ba tang Mst_Dealer -> Mst_Province -> Mst_Area (nguon dung 3 bang tam #tbl_Dealer / #tbl_AreaDealer / #tbl_Mst_Dealer).",
                rbacNote = "BUCode like @strBUPatternOfUser - LOC THAT."
            });
        }).RequireAuthorization();

        app.MapGet("/api/reports/delay-guarantee-payment", async (
            AppDbContext db, ITenantContext t, string? dealerCode, DateTime? tDate, string? buPattern) =>
        {
            var asOf = (tDate ?? DateTime.Now).Date;
            var pattern = string.IsNullOrWhiteSpace(buPattern) ? null : buPattern.Trim().TrimEnd('%').ToUpperInvariant();

            // `inner join Mst_Dealer â€¦ BUCode like @strBUPatternOfUser` + `md.FlagActive = '1'`.
            var dealers = await db.Dealers.Where(d => d.OrgId == t.OrgId)
                .Select(d => new { d.DealerCode, d.DealerName, d.BUCode, d.FlagActive, d.Status }).ToListAsync();
            var scopeList = dealers
                .Where(d => (d.FlagActive ?? d.Status) == "1")
                .Where(d => pattern is null || (d.BUCode ?? "").ToUpperInvariant().StartsWith(pattern)).ToList();
            if (!string.IsNullOrWhiteSpace(dealerCode))
                scopeList = scopeList.Where(d => d.DealerCode == dealerCode.Trim().ToUpperInvariant()).ToList();
            var scope = scopeList.Select(d => d.DealerCode).ToHashSet();

            // `#tbl_CDOD_Active` â€” máº£nh dĂ¹ng chung + Ä‘iá»u kiá»‡n ngĂ y `DeliveryOutDate <= @strTDate`.
            var cdodActive = (await db.DeliveryOrderCars
                .Where(x => x.OrgId == t.OrgId && (x.ConfirmStatus == "A" || x.ConfirmStatus == "F")
                            && x.DeliveryOutDate != null && x.DeliveryOutDate <= asOf)
                .Select(x => x.CarId ?? x.Vin).ToListAsync()).ToHashSet();

            // BiĂªn báº£n giao khá»›p: TranspReqType='CARTRANSPORT', FDlv='A', TDlv âˆˆ ('A','P'); ghĂ©p qua RefOrdNo.
            var dlvRows = await (from c in db.TranspDlvConfirmCars.Where(x => x.OrgId == t.OrgId)
                                 join h in db.TranspDlvConfirms.Where(x => x.OrgId == t.OrgId
                                      && x.FDlvMnStatus == "A" && (x.TDlvMnStatus == "A" || x.TDlvMnStatus == "P"))
                                      on c.TranspDlvConfirmId equals h.Id
                                 select new { c.VIN, h.DlvMinutesNo, h.RefOrdNo }).ToListAsync();
            // `cdod_t` â€” dĂ²ng LXX báº¥t ká»³ cá»§a xe, Ä‘á»ƒ láº¥y sá»‘ lá»‡nh Ä‘em so `sdm.RefOrdNo`.
            var doByCar = await (from d in db.DeliveryOrderCars.Where(x => x.OrgId == t.OrgId)
                                 join h in db.DeliveryOrders.Where(x => x.OrgId == t.OrgId) on d.DoId equals h.Id
                                 select new { Key = d.CarId ?? d.Vin, h.DoNo }).ToListAsync();
            var hasDlvMinutes = new HashSet<string>(
                from dl in dlvRows
                join dd in doByCar on dl.VIN equals dd.Key
                where dl.RefOrdNo != null && dl.RefOrdNo == dd.DoNo
                select dl.VIN);

            var cars = await db.CarVinMasters.Where(c => c.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var beforeScope = cars.Count;
            cars = cars.Where(c => c.DealerCode != null && scope.Contains(c.DealerCode)).ToList();
            var droppedByDealerJoin = beforeScope - cars.Count;

            var rows = cars.Where(c =>
                (c.FlagActive ?? "1") == "1"
                && (c.FlagEarlyCancel ?? "0") == "0"
                && !cdodActive.Contains(c.VIN)        // (*) cdod.CarId is null
                && !hasDlvMinutes.Contains(c.VIN)     // (*) sdm.DlvMnNo is null
            ).ToList();

            var carIds = rows.Select(x => x.VIN).ToList();
            var payTotals = await CachingForPaymentTotalAsync(db, t.OrgId, carIds, new[] { "A", "F" }, false);
            var payDeposits = await CachingForPaymentTotalAsync(db, t.OrgId, carIds, new[] { "A", "F" }, true);

            var specs = await db.CarSpecs.Where(s => s.OrgId == t.OrgId).Select(s => new { s.SpecCode, s.SpecDesc }).ToListAsync();

            var items = rows.Select(c => new
            {
                ccCarId = c.VIN, cvVIN = c.VIN, ccDealerCode = c.DealerCode,
                mdDealerName = scopeList.FirstOrDefault(d => d.DealerCode == c.DealerCode)?.DealerName,
                ccModelCode = c.ModelCode, ccSpecCode = c.SpecCode,
                mcsSpecDescription = specs.FirstOrDefault(s => s.SpecCode == c.SpecCode)?.SpecDesc,
                ccColorCode = c.ColorCode, ccUnitPriceActual = c.UnitPriceActual,
                ccCreatedDate = c.CreatedDate,
                daysSinceCreated = c.CreatedDate is null ? (int?)null : (int)(asOf - c.CreatedDate.Value.Date).TotalDays,
                pmpdAmountTotal = payTotals.TryGetValue(c.VIN, out var tot) ? (decimal?)tot.AmountTotal : null,
                pmpdDepositAmount = payDeposits.TryGetValue(c.VIN, out var dep) ? (decimal?)dep.AmountTotal : null
            }).OrderBy(x => x.ccDealerCode).ThenBy(x => x.cvVIN, StringComparer.Ordinal).ToList();

            return Results.Ok(new
            {
                asOfDate = asOf, count = items.Count, items, droppedByDealerJoin,
                byDealer = items.GroupBy(x => x.ccDealerCode ?? "?")
                    .Select(g => new { dealerCode = g.Key, qty = g.Count(), amount = g.Sum(x => x.ccUnitPriceActual ?? 0m) })
                    .OrderByDescending(x => x.qty).ToList(),
                filterRule = "FlagActive='1' VA FlagEarlyCancel='0' VA cdod.CarId is null (*) VA sdm.DlvMnNo is null (*) VA md.FlagActive='1' ('Thomptt: 20180522: Chi lay dai ly trang thai active').",
                differsFromBackOrder = "KHAC #B65: dong 'and (vms.DeliveryOutDate is null)' o day BI COMMENT (:3012) va duoc THAY bang 'sdm.DlvMnNo is null'. Hai bao cao cung ho nhung CO Y KHAC TAP - khong duoc dong bo hoa.",
                dlvMinutesRule = "Bien ban giao khop: TranspReqType='CARTRANSPORT' VA (FDlv='A' AND TDlv='A') HOAC (FDlv='A' AND TDlv='P') => rut gon FDlv='A' va TDlv in ('A','P'); ghep qua cdod_t.DeliveryOrderNo = sdm.RefOrdNo.",
                versionNote = "Ban cu mySql_RptDelayguaranteePayment_RealTime() DA BI COMMENT (:67507) kem ly do '20221014. HuongTTT: NC tam nhin cho bao cao' - port ban _New20221014.",
                debt = "ÄĂƒ TRáº¢ Ná»¢: CachingForPaymentTotal ('A','F') va CachingForPayment_Deposit ('A','F', co true) tinh qua CachingForPaymentTotalAsync."
            });
        }).RequireAuthorization();

        app.MapGet("/api/reports/dealer-group-sales-status", async (
            AppDbContext db, ITenantContext t, DateTime? tDate, string? zoneCode, string? buPattern) =>
        {
            var asOf = (tDate ?? DateTime.Now).Date;
            var tMonth = new DateTime(asOf.Year, asOf.Month, 1);
            var tYear = new DateTime(asOf.Year, 1, 1);
            var pattern = string.IsNullOrWhiteSpace(buPattern) ? null : buPattern.Trim().TrimEnd('%').ToUpperInvariant();
            // KhuĂ´n an toĂ n cá»§a MiniHTC (luáº­t `C0-â€¦vicesimussextus`): rá»—ng â‡’ KHĂ”NG lá»c.
            var zone = string.IsNullOrWhiteSpace(zoneCode) ? null : zoneCode.Trim().ToUpperInvariant();

            var dealers = await db.Dealers.Where(d => d.OrgId == t.OrgId)
                .Select(d => new { d.DealerCode, d.DealerName, d.BUCode }).ToListAsync();
            var scopeList = dealers.Where(d => pattern is null || (d.BUCode ?? "").ToUpperInvariant().StartsWith(pattern)).ToList();
            var scope = scopeList.Select(d => d.DealerCode).ToHashSet();

            // VĂ¹ng Ä‘áº¡i lĂ½ (`Mst_DealerZone`) â€” chá»‰ lá»c khi ngÆ°á»i gá»i truyá»n zone.
            var zones = await db.DealerZones.Where(z => z.OrgId == t.OrgId)
                .Select(z => new { z.DealerCode, z.ZoneCode }).ToListAsync();
            if (zone is not null)
            {
                var inZone = zones.Where(z => (z.ZoneCode ?? "").ToUpperInvariant() == zone).Select(z => z.DealerCode).ToHashSet();
                scopeList = scopeList.Where(d => inZone.Contains(d.DealerCode)).ToList();
                scope = scopeList.Select(d => d.DealerCode).ToHashSet();
            }

            // `#tbl_Car_Car_Filter`: xe Ä‘Ă£ Ä‘Æ°á»£c Ä‘áº¡i lĂ½ TIáº¾P NHáº¬N tĂ­nh tá»›i má»‘c, `ConfirmStatus` chá»‰ `'F'`.
            var received = await db.DeliveryOrderCars
                .Where(x => x.OrgId == t.OrgId && x.ConfirmStatus == "F"
                            && x.DeliveryEndDate != null && x.DeliveryEndDate <= asOf)
                .Select(x => x.CarId ?? x.Vin).ToListAsync();
            var receivedSet = received.ToHashSet();

            var cars = await db.CarVinMasters.Where(c => c.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            cars = cars.Where(c => (c.FlagActive ?? "1") == "1"
                                   && receivedSet.Contains(c.VIN)
                                   && c.DealerCode != null && scope.Contains(c.DealerCode)).ToList();

            // BĂ¡n Láºº tá»›i ngÆ°á»i tiĂªu dĂ¹ng: `DeliveryStatus in ('A','F')` + `DealerCodeBuyer is null`.
            var soldRetail = await (from f in db.DealerDealDetails.Where(x => x.OrgId == t.OrgId
                                        && (x.DeliveryStatus == "A" || x.DeliveryStatus == "F"))
                                    join d in db.DealerDeals.Where(x => x.OrgId == t.OrgId
                                        && (x.DealerCodeBuyer == null || x.DealerCodeBuyer == ""))
                                         on f.DealId equals d.Id
                                    select new { f.CarId, f.DeliveryDate }).ToListAsync();
            var deliveryByCar = soldRetail.GroupBy(x => x.CarId)
                .ToDictionary(g => g.Key, g => g.Max(x => x.DeliveryDate));

            var rows = cars.Select(c =>
            {
                deliveryByCar.TryGetValue(c.VIN, out var dd);
                var d = dd?.Date;
                return new
                {
                    c.DealerCode, c.VIN,
                    ttCarId = 1,
                    ttDate = d == asOf ? 1 : 0,                                  // `=` Ä‘Ăºng ngĂ y
                    ttMonth = (d != null && d >= tMonth && d <= asOf) ? 1 : 0,
                    ttYear = (d != null && d >= tYear && d <= asOf) ? 1 : 0,
                    ttStock = (d == null || d > asOf) ? 1 : 0,                   // null HOáº¶C bĂ¡n á»Ÿ tÆ°Æ¡ng lai
                    deliveryDate = d
                };
            }).ToList();

            var byDealer = rows.GroupBy(x => x.DealerCode!).Select(g =>
            {
                var dl = scopeList.FirstOrDefault(d => d.DealerCode == g.Key);
                var z = zones.FirstOrDefault(x => x.DealerCode == g.Key);
                return new
                {
                    dealerCode = g.Key, dealerName = dl?.DealerName, zoneCode = z?.ZoneCode,
                    ttCarId = g.Sum(x => x.ttCarId), ttDate = g.Sum(x => x.ttDate),
                    ttMonth = g.Sum(x => x.ttMonth), ttYear = g.Sum(x => x.ttYear),
                    ttStock = g.Sum(x => x.ttStock)
                };
            }).OrderBy(x => x.dealerCode).ToList();

            return Results.Ok(new
            {
                asOfDate = asOf, monthFrom = tMonth, yearFrom = tYear,
                zoneCode = zone, count = byDealer.Count, byDealer,
                totals = new
                {
                    ttCarId = rows.Sum(x => x.ttCarId), ttDate = rows.Sum(x => x.ttDate),
                    ttMonth = rows.Sum(x => x.ttMonth), ttYear = rows.Sum(x => x.ttYear),
                    ttStock = rows.Sum(x => x.ttStock)
                },
                carSetRule = "FlagActive='1' VA DeliveryEndDate is not null & <= @strTDate ('Xe da Duoc Dai ly Tiep nhan cho toi Hom nay') VA ConfirmStatus in ('F') ('Xe con Active Chua bi Thu hoi') - SIET VE CHI 'F', hep hon ('A','F') dung o #B55/#B56/#B65.",
                soldRule = "DA BAN chi tinh BAN LE: DeliveryStatus in ('A','F') VA Dls_Deal.DealerCodeBuyer is null ('Ban toi Khach Cuoi la Nguoi tieu dung') - giong #B57.",
                countersRule = "Tt_Date dung '=' DUNG NGAY chot (khong phai khoang); Tt_Month/Tt_Year la luy ke tu dau thang/dau nam den moc; Tt_Stock = DeliveryDate is null HOAC > moc (gom ca ban o TUONG LAI so voi moc).",
                duplicateCondNote = "Dieu kien DeliveryStatus in ('A','F') xuat hien HAI LAN o nguon (trong bang con va lap lai o 'on' cua left join) - cung mot tap, port giu mot lan.",
                zoneNote = "Ham nay thuoc dot _New20260514 va CO dong coalesce zone (:6828) - an toan (audit #B58/#B61). MiniHTC dung khuon IsNullOrWhiteSpace: rong => KHONG loc."
            });
        }).RequireAuthorization();

        app.MapGet("/api/reports/back-order", async (
            AppDbContext db, ITenantContext t, string? groupBy, string? buPattern, string? getDetail, DateTime? tDate) =>
        {
            var asOf = (tDate ?? DateTime.Now).Date;
            var pattern = string.IsNullOrWhiteSpace(buPattern) ? null : buPattern.Trim().TrimEnd('%').ToUpperInvariant();

            var dealers = await db.Dealers.Where(d => d.OrgId == t.OrgId)
                .Select(d => new { d.DealerCode, d.DealerName, d.BUCode }).ToListAsync();
            var scopeList = dealers.Where(d => pattern is null || (d.BUCode ?? "").ToUpperInvariant().StartsWith(pattern)).ToList();
            var scope = scopeList.Select(d => d.DealerCode).ToHashSet();

            // `#tbl_CDOD_Active` â€” máº£nh dĂ¹ng chung: `ConfirmStatus in ('A','F')`, KHĂ”NG kĂ¨m Ä‘iá»u kiá»‡n ngĂ y.
            var cdodActive = (await db.DeliveryOrderCars
                .Where(x => x.OrgId == t.OrgId && (x.ConfirmStatus == "A" || x.ConfirmStatus == "F"))
                .Select(x => x.CarId ?? x.Vin).ToListAsync()).ToHashSet();

            // `VIN_MyStatus.DeliveryOutDate` â€” MiniHTC Ä‘o trĂªn chĂ­nh dĂ²ng LXX (chÆ°a cĂ³ báº£ng `VIN_MyStatus`).
            var outedVins = (await db.DeliveryOrderCars
                .Where(x => x.OrgId == t.OrgId && x.DeliveryOutDate != null)
                .Select(x => x.CarId ?? x.Vin).ToListAsync()).ToHashSet();

            var cars = await db.CarVinMasters.Where(c => c.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var beforeScope = cars.Count;
            cars = cars.Where(c => c.DealerCode != null && scope.Contains(c.DealerCode)).ToList();
            var droppedByDealerJoin = beforeScope - cars.Count;

            // Bá»N Ä‘iá»u kiá»‡n back-order (hai váº¿ cuá»‘i lĂ  Lá»ŒC NGÆ¯á»¢C).
            var backOrder = cars.Where(c =>
                (c.FlagActive ?? "1") == "1"
                && (c.FlagEarlyCancel ?? "0") == "0"
                && !outedVins.Contains(c.VIN)          // (*) vms.DeliveryOutDate is null
                && !cdodActive.Contains(c.VIN)         // (*) cdod.CarId is null
            ).ToList();

            var specs = await db.CarSpecs.Where(s => s.OrgId == t.OrgId).Select(s => new { s.SpecCode, s.SpecDesc }).ToListAsync();

            var boCarIds = backOrder.Select(x => x.VIN).ToList();
            var boPayTotals = await CachingForPaymentTotalAsync(db, t.OrgId, boCarIds, new[] { "A", "F" }, false);
            var boPayDeposits = await CachingForPaymentTotalAsync(db, t.OrgId, boCarIds, new[] { "A", "F" }, true);

            var grts = await (from g in db.BankGuaranteeDtls.Where(x => x.OrgId == t.OrgId && (x.GuaranteeDetailStatus == "A" || x.GuaranteeDetailStatus == "F") && x.CarId != null && boCarIds.Contains(x.CarId))
                              join h in db.BankGuarantees.Where(x => x.OrgId == t.OrgId && (x.Status == "A" || x.Status == "F")) on g.GuaranteeId equals h.Id
                              select new { g.CarId, g.GrtValue }).ToListAsync();
            var grtMap = grts.GroupBy(x => x.CarId!).ToDictionary(g => g.Key, g => g.Sum(x => x.GrtValue));

            var soCodes = backOrder.Where(c => c.SOCode != null).Select(c => c.SOCode!).Distinct().ToList();
            var soLines = await (from l in db.SalesOrderLines.Where(x => x.OrgId == t.OrgId)
                                 join h in db.SalesOrders.Where(x => x.OrgId == t.OrgId && soCodes.Contains(x.SoCode))
                                 on l.SalesOrderId equals h.Id
                                 select new {
                                     SoCode = h.SoCode,
                                     l.SpecCode,
                                     l.ModelCode,
                                     l.ColorCode,
                                     l.CarId,
                                     l.DepositDutyEndDate
                                 }).ToListAsync();
            var soHeaders = await db.SalesOrders.Where(x => x.OrgId == t.OrgId && soCodes.Contains(x.SoCode)).Select(x => new { x.SoCode, x.DepositDutyEndDate }).ToListAsync();
            var soHMap = soHeaders.GroupBy(x => x.SoCode).ToDictionary(g => g.Key, g => g.First().DepositDutyEndDate);

            var detail = backOrder.Select(c =>
            {
                var depAmt = boPayDeposits.TryGetValue(c.VIN, out var dep) ? dep.AmountTotal : 0m;
                var grtVal = grtMap.TryGetValue(c.VIN, out var gv) ? gv : 0m;
                var dutyCompletedAmount = depAmt + grtVal;
                var unitPrice = c.UnitPriceActual ?? 0m;
                decimal? dutyCompletedPercent = unitPrice == 0m ? (decimal?)null : Math.Round(dutyCompletedAmount * 100m / unitPrice, 1);

                var so = soLines.FirstOrDefault(l => (l.CarId != null && l.CarId == c.VIN) || (l.SoCode == c.SOCode && l.SpecCode == c.SpecCode && l.ModelCode == c.ModelCode && l.ColorCode == c.ColorCode));
                var depositDutyEndDate = so?.DepositDutyEndDate ?? (c.SOCode != null && soHMap.TryGetValue(c.SOCode, out var dded) ? dded : null);
                int? dutyDays = depositDutyEndDate == null ? null : (int)(asOf.Date - depositDutyEndDate.Value.Date).TotalDays;

                var dcp = dutyCompletedPercent ?? 0m;
                string dcpRange = dcp <= 0m ? "  0%" : (dcp < 100m ? " > 0% vĂ  < 100%" : "100%");
                string ddRange = dutyDays == null ? "" : (dutyDays <= 0 ? "  < 0" : (dutyDays <= 15 ? " 00-15" : (dutyDays <= 30 ? "16-30" : (dutyDays <= 45 ? "31-45" : (dutyDays <= 60 ? "46-60" : "TrĂªn 61")))));

                DateTime? refDate = c.CQStartDate ?? c.CQExpectedDate ?? new DateTime(2100, 1, 1);
                DateTime next1W = asOf.AddDays(7);
                DateTime next2W = asOf.AddDays(14);
                string dlvRange = refDate <= asOf ? "DlvImmediate" : (refDate < next1W ? "DlvThisWeek" : (refDate < next2W ? "DlvNextWeek" : "DlvOverNextWeek"));

                return new
                {
                    ccCarId = c.VIN, cvVIN = c.VIN, ccDealerCode = c.DealerCode,
                    ccDealerName = scopeList.FirstOrDefault(d => d.DealerCode == c.DealerCode)?.DealerName,
                    mcsSpecCode = c.SpecCode,
                    mcsSpecDescription = specs.FirstOrDefault(s => s.SpecCode == c.SpecCode)?.SpecDesc,
                    ccModelCode = c.ModelCode, ccColorCode = c.ColorCode,
                    ccUnitPriceActual = c.UnitPriceActual, ccCreatedDate = c.CreatedDate,
                    pmpdAmountTotal = boPayTotals.TryGetValue(c.VIN, out var tot) ? (decimal?)tot.AmountTotal : null,
                    pmpdDepositAmount = boPayDeposits.TryGetValue(c.VIN, out var dep2) ? (decimal?)dep2.AmountTotal : null,
                    pmgdGuaranteeValue = grtVal, dutyCompletedAmount, dutyCompletedPercent,
                    depositDutyEndDate, dutyDays, dutyCompletedPercent_Range = dcpRange, dutyDays_Range = ddRange, refDate, deliveryRangeType = dlvRange, total = 1.0m,

                    dutyCompletedPercent_000 = dcp <= 0m ? 1 : 0,
                    dutyCompletedPercent_099 = dcp > 0m && dcp < 100m ? 1 : 0,
                    dutyCompletedPercent_100 = dcp >= 100m ? 1 : 0,
                    dutyCompletedPercent_099X = dcp < 100m ? 1 : 0,
                    dutyCompletedPercent_100X = 1,

                    dutyCompletedPercent_100_00_15 = dcp >= 100m && dutyDays <= 15 ? 1 : 0,
                    dutyCompletedPercent_100_16_30 = dcp >= 100m && dutyDays >= 16 && dutyDays <= 30 ? 1 : 0,
                    dutyCompletedPercent_100_31_45 = dcp >= 100m && dutyDays >= 31 && dutyDays <= 45 ? 1 : 0,
                    dutyCompletedPercent_100_46_60 = dcp >= 100m && dutyDays >= 46 && dutyDays <= 60 ? 1 : 0,
                    dutyCompletedPercent_100_61_zz = dcp >= 100m && dutyDays >= 61 ? 1 : 0,

                    dutyCompletedPercent_099_00_15 = dcp < 100m && dutyDays <= 15 ? 1 : 0,
                    dutyCompletedPercent_099_16_30 = dcp < 100m && dutyDays >= 16 && dutyDays <= 30 ? 1 : 0,
                    dutyCompletedPercent_099_31_45 = dcp < 100m && dutyDays >= 31 && dutyDays <= 45 ? 1 : 0,
                    dutyCompletedPercent_099_46_60 = dcp < 100m && dutyDays >= 46 && dutyDays <= 60 ? 1 : 0,
                    dutyCompletedPercent_099_61_zz = dcp < 100m && dutyDays >= 61 ? 1 : 0
                };
            }).ToList();

            // `strGroupByClause` â€” hai mĂ n khĂ¡c nhau Ä‘Ăºng á»Ÿ Ä‘Ă¢y.
            object summary = groupBy == "spec"
                ? detail.GroupBy(x => new { x.mcsSpecCode, x.mcsSpecDescription })
                    .Select(g => new { specCode = g.Key.mcsSpecCode, specDescription = g.Key.mcsSpecDescription, qty = g.Count(), amount = g.Sum(x => x.ccUnitPriceActual ?? 0m) })
                    .OrderByDescending(x => x.qty).ToList()
                : detail.GroupBy(x => new { x.ccDealerCode, x.ccDealerName })
                    .Select(g => new { dealerCode = g.Key.ccDealerCode, dealerName = g.Key.ccDealerName, qty = g.Count(), amount = g.Sum(x => x.ccUnitPriceActual ?? 0m) })
                    .OrderByDescending(x => x.qty).ToList();

            return Results.Ok(new
            {
                asOfDate = asOf,
                groupBy = groupBy == "spec" ? "spec" : "dealer",
                totalQty = detail.Count, totalAmount = detail.Sum(x => x.ccUnitPriceActual ?? 0m),
                summary,
                detail = getDetail == "1" ? detail : null,
                detailIncluded = getDetail == "1",       // nguá»“n cĂ³ cá» `strIsGetDetail`
                droppedByDealerJoin,
                definitionRule = "Back-order = FlagActive='1' VA FlagEarlyCancel='0' VA vms.DeliveryOutDate is null (*) VA cdod.CarId is null (*) - HAI ve cuoi la LOC NGUOC; bo mot ve se DEM DU.",
                sharedUtilNote = "Hai man FrmPivotBackOrder (gom theo dai ly) va ban SpecCode (gom theo spec) dung CHUNG util RptStatistic_HTCBackOrder_Util01_BuildSqlAndGetData_WH, chi khac strGroupByClause => mot endpoint + tham so groupBy.",
                cdodNote = "#tbl_CDOD_Active dung manh chung mySql_Car_DeliveryOrderDetail_FilterActive_01 (da port o #B56): ConfirmStatus in ('A','F'), o day KHONG kem dieu kien ngay.",
                vinMyStatusNote = "MiniHTC chua co bang VIN_MyStatus - do 'da xuat kho' tren chinh dong LXX (DeliveryOutDate != null). Ghi ro de doi chieu.",
                debt = "ÄĂƒ TRáº¢ Ná»¢: CachingForPaymentTotal, CachingForPayment_Deposit, pmgdGuaranteeValue, SalesOrderLine (DepositDutyEndDate, dutyDays), vĂ  DutyCompletedPercent_Range."
            });
        }).RequireAuthorization();

        app.MapGet("/api/reports/ctm-visit-pivot", async (
            AppDbContext db, ITenantContext t, DateTime? visitFrom, DateTime? visitTo,
            string? dealerCode, string? modelCode, string? buPattern) =>
        {
            var pattern = string.IsNullOrWhiteSpace(buPattern) ? null : buPattern.Trim().TrimEnd('%').ToUpperInvariant();

            // `inner join Mst_Dealer â€¦ and dl.FlagActive = '1' and BUCode like @strBUPatternOfUser`.
            var dealers = await db.Dealers.Where(d => d.OrgId == t.OrgId)
                .Select(d => new { d.DealerCode, d.DealerName, d.BUCode, d.FlagActive, d.Status }).ToListAsync();
            var scopeList = dealers
                .Where(d => (d.FlagActive ?? d.Status) == "1")
                .Where(d => pattern is null || (d.BUCode ?? "").ToUpperInvariant().StartsWith(pattern)).ToList();
            var scope = scopeList.Select(d => d.DealerCode).ToHashSet();

            // Báº£ng lÆ°á»£t khĂ¡ch â€” sau khi há»£p nháº¥t song trĂ¹ng, nguá»“n dá»¯ liá»‡u duy nháº¥t lĂ  `CustomerVisits`.
            var q = db.CustomerVisits.Where(v => v.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(dealerCode)) q = q.Where(v => v.DealerCode == dealerCode.Trim().ToUpperInvariant());
            if (!string.IsNullOrWhiteSpace(modelCode)) q = q.Where(v => v.ModelCode == modelCode.Trim());
            if (visitFrom is not null) q = q.Where(v => v.CreatedAt >= visitFrom);
            if (visitTo is not null) q = q.Where(v => v.CreatedAt <= visitTo);
            var all = await q.AsNoTracking().ToListAsync();

            var beforeScope = all.Count;
            all = all.Where(v => v.DealerCode != null && scope.Contains(v.DealerCode)).ToList();
            var droppedByDealerJoin = beforeScope - all.Count;

            var models = await db.CarModelStds.Where(m => m.OrgId == t.OrgId).Select(m => new { m.ModelCode, m.ModelName }).ToListAsync();
            var ages = await db.Masters.Where(m => m.OrgId == t.OrgId && m.Category == "CtmRangeAge")
                .Select(m => new { m.Code, m.Name }).ToListAsync();

            var items = all.Select(v => new
            {
                dcvCusVisitCode = v.CusVisitCode, dcvDealerCode = v.DealerCode,
                dlDealerName = scopeList.FirstOrDefault(d => d.DealerCode == v.DealerCode)?.DealerName,
                dcvGender = v.Gender, dcvRangeAgeCode = v.RangeAgeCode,
                mcraRangeAgeName = ages.FirstOrDefault(a => a.Code == v.RangeAgeCode)?.Name,
                dcvModelCode = v.ModelCode,
                mcmModelName = models.FirstOrDefault(m => m.ModelCode == v.ModelCode)?.ModelName,
                dcvVisitDTime = v.CreatedAt,
                total = 1.0m                                  // cá»™t `1.0 TOTAL` cá»§a nguá»“n
            }).ToList();

            return Results.Ok(new
            {
                count = items.Count, items, droppedByDealerJoin,
                byDealer = items.GroupBy(x => x.dcvDealerCode ?? "?").Select(g => new { dealerCode = g.Key, visits = g.Count() }).OrderByDescending(x => x.visits).ToList(),
                byModel = items.GroupBy(x => x.dcvModelCode ?? "?").Select(g => new { modelCode = g.Key, visits = g.Count() }).OrderByDescending(x => x.visits).ToList(),
                byGender = items.GroupBy(x => x.dcvGender ?? "?").Select(g => new { gender = g.Key, visits = g.Count() }).ToList(),
                byRangeAge = items.GroupBy(x => x.dcvRangeAgeCode ?? "?").Select(g => new { rangeAgeCode = g.Key, visits = g.Count() }).ToList(),
                dealerFilterNote = "inner join Mst_Dealer ... and dl.FlagActive = '1' and BUCode like @strBUPatternOfUser => LOAI LUON luot khach cua dai ly da ngung hoat dong (dieu kien nam trong 'on' cua INNER join).",
                notPorted = "Mst_CarSpec bi COMMENT o nguon (:15276-15277) => KHONG tra SpecDescription. Port dong ACTIVE.",
                mergeNote = "#B62 da hop nhat song trung CtmVisit/CustomerVisit - truoc do luot khach vao HAI bang khac nhau nen pivot chi thay mot nua du lieu."
            });
        }).RequireAuthorization();


        // Pivot LĂI THá»¬ â€” cĂ¹ng khuĂ´n, khĂ¡c báº£ng gá»‘c (`Dlr_DriveTest`) vĂ  cá»™t thá»i gian (`DriveTestDTime`).
        // â ï¸ TĂªn WS `RptPivot_Dlr_TestDriver` nhÆ°ng biz lĂ  `RptPivot_DlrDriveTest_New20181115` â€” **Ä‘áº£o chá»¯**.
        app.MapGet("/api/reports/drive-test-pivot", async (
            AppDbContext db, ITenantContext t, DateTime? testFrom, DateTime? testTo,
            string? dealerCode, string? modelCode, string? buPattern) =>
        {
            var pattern = string.IsNullOrWhiteSpace(buPattern) ? null : buPattern.Trim().TrimEnd('%').ToUpperInvariant();
            var dealers = await db.Dealers.Where(d => d.OrgId == t.OrgId)
                .Select(d => new { d.DealerCode, d.DealerName, d.BUCode, d.FlagActive, d.Status }).ToListAsync();
            var scopeList = dealers.Where(d => (d.FlagActive ?? d.Status) == "1")
                .Where(d => pattern is null || (d.BUCode ?? "").ToUpperInvariant().StartsWith(pattern)).ToList();
            var scope = scopeList.Select(d => d.DealerCode).ToHashSet();

            var q = db.DriveTests.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(dealerCode)) q = q.Where(x => x.DealerCode == dealerCode.Trim().ToUpperInvariant());
            if (!string.IsNullOrWhiteSpace(modelCode)) q = q.Where(x => x.TestModelCode == modelCode.Trim());
            if (testFrom is not null) q = q.Where(x => x.DriveDate >= testFrom);
            if (testTo is not null) q = q.Where(x => x.DriveDate <= testTo);
            var all = await q.AsNoTracking().ToListAsync();

            var beforeScope = all.Count;
            all = all.Where(x => x.DealerCode != null && scope.Contains(x.DealerCode)).ToList();
            var droppedByDealerJoin = beforeScope - all.Count;

            var models = await db.CarModelStds.Where(m => m.OrgId == t.OrgId).Select(m => new { m.ModelCode, m.ModelName }).ToListAsync();

            var items = all.Select(x => new
            {
                ddtDealerCode = x.DealerCode,
                dlDealerName = scopeList.FirstOrDefault(d => d.DealerCode == x.DealerCode)?.DealerName,
                ddtModelCode = x.TestModelCode,
                mcmModelName = models.FirstOrDefault(m => m.ModelCode == x.TestModelCode)?.ModelName,
                ddtDriveTestDTime = x.DriveDate,
                total = 1.0m
            }).ToList();

            return Results.Ok(new
            {
                count = items.Count, items, droppedByDealerJoin,
                byDealer = items.GroupBy(x => x.ddtDealerCode ?? "?").Select(g => new { dealerCode = g.Key, tests = g.Count() }).OrderByDescending(x => x.tests).ToList(),
                byModel = items.GroupBy(x => x.ddtModelCode ?? "?").Select(g => new { modelCode = g.Key, tests = g.Count() }).OrderByDescending(x => x.tests).ToList(),
                nameTrap = "Ten WS 'RptPivot_Dlr_TestDriver' nhung ten biz 'RptPivot_DlrDriveTest_New20181115' - DAO CHU, tra theo ten WS se truot.",
                dealerFilterNote = "Giong pivot tham khach: inner join Mst_Dealer + FlagActive='1' + BUCode like @strBUPatternOfUser."
            });
        }).RequireAuthorization();

        app.MapGet("/api/reports/guarantee-due-payment", async (
            AppDbContext db, ITenantContext t, DateTime? dateEndFrom, DateTime? dateEndTo) =>
        {
            if (dateEndFrom is null || dateEndTo is null)
                return Results.BadRequest(new { error = "Cáº§n khoáº£ng ngĂ y káº¿t thĂºc báº£o lĂ£nh (dateEndFrom, dateEndTo)." });
            var dFrom = dateEndFrom.Value; var dTo = dateEndTo.Value;
            var today = DateTime.Now.Date;

            var rows = await (from d in db.BankGuaranteeDtls.Where(x => x.OrgId == t.OrgId
                                    && x.GuaranteeDetailStatus == "A"
                                    && x.DateEnd != null && x.DateEnd >= dFrom && x.DateEnd <= dTo)
                              join h in db.BankGuarantees.Where(x => x.OrgId == t.OrgId
                                    && x.BankCode != "TCGBANK" && x.BankCode != "DEALER")
                                   on d.GuaranteeId equals h.Id
                              select new
                              {
                                  d.VIN, d.DateEnd, d.GrtValue, d.DateStart,
                                  h.GuaranteeNo, h.BankCode, h.BankGuaranteeNo, h.DealerCode
                              }).ToListAsync();

            // `inner join Car_VIN` / `inner join Car_Car` cá»§a nguá»“n â‡’ VIN chÆ°a khai bá»‹ LOáº I.
            var vins = rows.Select(r => r.VIN).Distinct().ToList();
            var cars = await db.CarVinMasters.Where(c => c.OrgId == t.OrgId && vins.Contains(c.VIN)).AsNoTracking().ToListAsync();
            var known = cars.ToDictionary(c => c.VIN);
            var droppedNoCarVin = rows.Count(r => !known.ContainsKey(r.VIN));
            rows = rows.Where(r => known.ContainsKey(r.VIN)).ToList();

            var banks = await db.MstBanks.Where(b => b.OrgId == t.OrgId).Select(b => new { b.BankCode, b.BankName }).ToListAsync();
            var dealers = await db.Dealers.Where(x => x.OrgId == t.OrgId).Select(x => new { x.DealerCode, x.DealerName }).ToListAsync();

            var payTotals = await CachingForPaymentTotalAsync(db, t.OrgId, vins, new[] { "A", "F" }, false);

            var rawItems = rows.Select(r =>
            {
                var cv = known[r.VIN];
                // `NgayCham = datediff(day, pgd.DateEnd, getdate())` â€” Ă‚M nghÄ©a lĂ  chÆ°a tá»›i háº¡n.
                var ngayCham = (int)(today - r.DateEnd!.Value.Date).TotalDays;

                var pt = payTotals.TryGetValue(r.VIN, out var p) ? p.AmountTotal : 0m;
                var unitPrice = cv.UnitPriceActual ?? 0m;
                decimal paidPct = unitPrice == 0m ? 0m : Math.Round(pt * 100m / unitPrice, 1);

                return new
                {
                    ccCarId = cv.VIN, cvVIN = r.VIN,
                    cvModelCode = cv.ModelCode, cvSpecCode = cv.SpecCode, cvColorCode = cv.ColorCode,
                    ccUnitPriceActual = cv.UnitPriceActual,
                    pgdDateEnd = r.DateEnd, pgdDateStart = r.DateStart, pgdGuaranteeValue = r.GrtValue,
                    pgGuaranteeNo = r.GuaranteeNo, pgBankCode = r.BankCode,
                    bankName = banks.FirstOrDefault(b => b.BankCode == r.BankCode)?.BankName,
                    pgBankGuaranteeNo = r.BankGuaranteeNo,
                    dealerCode = r.DealerCode,
                    dealerName = dealers.FirstOrDefault(x => x.DealerCode == r.DealerCode)?.DealerName,
                    ngayCham,
                    overdue = ngayCham >= 0,
                    paidPercent = paidPct,
                    amountNotPaid = Math.Max(0, unitPrice - pt)
                };
            }).ToList();

            var items = rawItems.Where(x => x.paidPercent < 100m)
                                .OrderBy(x => x.pgBankCode).ThenByDescending(x => x.ngayCham).ToList();

            return Results.Ok(new
            {
                dateEndFrom = dFrom, dateEndTo = dTo, asOfDate = today,
                count = items.Count, droppedNoCarVin,
                overdueCount = items.Count(x => x.overdue),
                notYetDueCount = items.Count(x => !x.overdue),
                totalGuaranteeValue = items.Sum(x => x.pgdGuaranteeValue),
                items,
                conditionsFromSource = new[]
                {
                    "Co bao lanh A: GuaranteeDetailStatus in ('A')",
                    "Ngay ket thuc bao lanh trong [a;b]: DateEnd >= @From and <= @To",
                    "KHONG lay VIN co NH phat hanh la TCGBANK va DEALER: BankCode not in ('TCGBANK','DEALER') - loai tru theo MA NGAN HANG, khong phai theo loai bao lanh",
                    "So ngay cham TT BL = datediff(day, DateEnd, getdate())",
                    "Tá»•ng % Ä‘Ă£ thanh toĂ¡n < 100% Ä‘áº¿n today (Ä‘Ă£ port)"
                },
                ngayChamNote = "Chu thich nguon noi 'So ngay cham >= 0' nhung dieu kien do KHONG co trong WHERE cua khoi loc => port DONG ACTIVE: khong chan, tra ca dong ngayCham AM (chua toi han) va dem rieng o notYetDueCount.",
                debt = "ÄĂƒ TRáº¢ Ná»¢: Ä‘iá»u kiá»‡n 'Tá»•ng % Ä‘Ă£ thanh toĂ¡n < 100% Ä‘áº¿n today' vĂ  cá»™t paidPercent/amountNotPaid qua CachingForPaymentTotalAsync."
            });
        }).RequireAuthorization();

        app.MapGet("/api/reports/car-doc-req-pivot", async (
            AppDbContext db, ITenantContext t, DateTime? tDate, string? buPattern) =>
        {
            var asOf = (tDate ?? DateTime.Now).Date;
            var pattern = string.IsNullOrWhiteSpace(buPattern) ? null : buPattern.Trim().TrimEnd('%').ToUpperInvariant();

            var dealers = await db.Dealers.Where(d => d.OrgId == t.OrgId)
                .Select(d => new { d.DealerCode, d.DealerName, d.BUCode }).ToListAsync();
            var scope = dealers.Where(d => pattern is null || (d.BUCode ?? "").ToUpperInvariant().StartsWith(pattern))
                .Select(d => d.DealerCode).ToHashSet();

            // Cáº£ DĂ’NG vĂ  Äáº¦U Ä‘á» nghá»‹ Ä‘á»u pháº£i 'A'.
            var heads = await db.CarDocRequests.Where(r => r.OrgId == t.OrgId && r.Status == "A").AsNoTracking().ToListAsync();
            var headIds = heads.Select(h => h.Id).ToList();
            var lines = await db.CarDocRequestCars
                .Where(c => c.OrgId == t.OrgId && headIds.Contains(c.RequestId) && c.DRDtlStatus == "A").AsNoTracking().ToListAsync();

            // `inner join Car_VIN` / `inner join Car_Car` â‡’ VIN chÆ°a khai bá»‹ LOáº I.
            var vins = lines.Select(l => l.CarId).Distinct().ToList();
            var cars = await db.CarVinMasters.Where(c => c.OrgId == t.OrgId && vins.Contains(c.VIN)).AsNoTracking().ToListAsync();
            var known = cars.ToDictionary(c => c.VIN);
            var droppedNoCarVin = lines.Count(l => !known.ContainsKey(l.CarId));
            lines = lines.Where(l => known.ContainsKey(l.CarId)).ToList();

            var grtDetails = await db.BankGuaranteeDtls
                .Where(g => g.OrgId == t.OrgId && g.CarId != null && vins.Contains(g.CarId) && g.GuaranteeDetailStatus == "A")
                .Select(g => new { g.CarId, g.DateStart, g.GrtValue }).ToListAsync();
            var grtGrouped = grtDetails.GroupBy(x => x.CarId!).ToDictionary(
                g => g.Key,
                g => new { HasStart = g.Any(x => x.DateStart != null), TotalValue = g.Sum(x => x.GrtValue) }
            );
            var payDeposits = await CachingForPaymentTotalAsync(db, t.OrgId, vins, new[] { "A", "F" }, true);

            var models = await db.CarModelStds.Where(m => m.OrgId == t.OrgId).Select(m => new { m.ModelCode, m.ModelName }).ToListAsync();
            var specs = await db.CarSpecs.Where(s => s.OrgId == t.OrgId).Select(s => new { s.SpecCode, s.SpecDesc }).ToListAsync();
            var colors = await db.MstCarColors.Where(c => c.OrgId == t.OrgId)
                .Select(c => new { c.ModelCode, c.ColorCode, c.ColorExtCode, c.ColorExtNameVN, c.ColorIntCode, c.ColorIntNameVN }).ToListAsync();

            int divideByZeroRows = 0, droppedByDealerJoin = 0;
            var items = new List<object>();
            foreach (var l in lines)
            {
                var cv = known[l.CarId];
                if (cv.DealerCode == null || !scope.Contains(cv.DealerCode)) { droppedByDealerJoin++; continue; }
                // đŸ”´ Váº¿ `OR` cá»§a nguá»“n â€” KHĂ”NG pháº£i AND.
                var mortageEndIsNull = cv.MortageEndDate is null;
                var guaranteeStartIsNull = !(grtGrouped.TryGetValue(cv.VIN, out var ginfo) && ginfo.HasStart);
                if (!(mortageEndIsNull || guaranteeStartIsNull)) continue;

                var h = heads.FirstOrDefault(z => z.Id == l.RequestId);
                if (h is null) continue;
                var mo = models.FirstOrDefault(m => m.ModelCode == cv.ModelCode);
                var sp = specs.FirstOrDefault(s => s.SpecCode == cv.SpecCode);
                var co = colors.FirstOrDefault(c => c.ModelCode == cv.ModelCode && c.ColorCode == cv.ColorCode);
                var dl = dealers.FirstOrDefault(d => d.DealerCode == cv.DealerCode);

                int? dutyDays = h.ApprovedDate2 is null ? null : (int)(asOf - h.ApprovedDate2.Value.Date).TotalDays;

                var depositAmt = payDeposits.TryGetValue(cv.VIN, out var pd) ? pd.AmountTotal : 0m;
                var grtVal = grtGrouped.TryGetValue(cv.VIN, out var grt) ? grt.TotalValue : 0m;

                // Chia 0: nguá»“n khĂ´ng báº£o vá»‡ â‡’ port tráº£ null vĂ  Äáº¾M RIĂNG, khĂ´ng bá»‹a 0%.
                decimal? dutyPct = null;
                if ((cv.UnitPriceActual ?? 0m) == 0m) divideByZeroRows++;
                else dutyPct = Math.Round((depositAmt + grtVal) * 100m / cv.UnitPriceActual.Value, 1);

                items.Add(new
                {
                    drListCode = h.RequestNo, drListStatus = h.Status, drDtlStatus = l.DRDtlStatus,
                    cdrlApprovedDate2 = h.ApprovedDate2, dutyDays,
                    cvVIN = cv.VIN, ccCarId = cv.VIN, cvModelCode = cv.ModelCode, mcmModelName = mo?.ModelName,
                    mcsSpecCode = cv.SpecCode, mcsSpecDescription = sp?.SpecDesc,
                    cvColorCode = cv.ColorCode, cvColorExtCode = co?.ColorExtCode, cvColorExtNameVN = co?.ColorExtNameVN,
                    cvColorIntCode = co?.ColorIntCode, cvColorIntNameVN = co?.ColorIntNameVN,
                    ccDealerCode = cv.DealerCode, ccDealerName = dl?.DealerName,
                    cvMortageEndDate = cv.MortageEndDate, cvCODate = cv.CODate,
                    ccUnitPriceActual = cv.UnitPriceActual,
                    dutyCompletedPercent = dutyPct,
                    pmpdDepositAmount = depositAmt,
                    pmgdGuaranteeValue = grtVal
                });
            }

            return Results.Ok(new
            {
                asOfDate = asOf, count = items.Count, items,
                droppedNoCarVin, droppedByDealerJoin, divideByZeroRows,
                filterRule = "(cv.MortageEndDate IS NULL  OR  pgd.DateStart IS NULL) AND cdrd.DRDtlStatus='A' AND cdrl.DRListStatus='A' â€” ve dau la OR, KHONG phai AND; chu thich 'Chua co ngay giao ho so' chi gan cho ve TRAI.",
                twoStatusAxesNote = "Ca DONG (DRDtlStatus) lan DAU (DRListStatus) deu phai 'A' - hai truc rieng, phai kiem ca hai.",
                dutyDaysRule = "DutyDays = DateDiff(day, cdrl.ApprovedDate2, @strTDate) - moc la duyet cap 2 cua DAU de nghi, KHONG phai cua dong.",
                divideByZeroNote = "DutyCompletedPercent cua nguon chia cho cc.UnitPriceActual KHONG co bao ve chia 0 - port tra null va dem rieng o divideByZeroRows, KHONG bia 0%.",
                debt = "ÄĂƒ TRáº¢ Ná»¢: Pmt_GuaranteeDetail (DateStart/GrtValue) vĂ  CachingForPaymentTotal_Deposit (tiá»n cá»c) Ä‘Ă£ tĂ­nh vĂ  lá»c Ä‘á»§."
            });
        }).RequireAuthorization();

        app.MapGet("/api/reports/business-status-period", async (
            AppDbContext db, ITenantContext t, DateTime? fromDate, DateTime? toDate,
            string? buPattern, string? groupBy) =>
        {
            if (fromDate is null || toDate is null)
                return Results.BadRequest(new { error = "Cáº§n khoáº£ng thá»i gian (fromDate, toDate)." });
            var dFrom = fromDate.Value; var dTo = toDate.Value;
            var pattern = string.IsNullOrWhiteSpace(buPattern) ? null : buPattern.Trim().TrimEnd('%').ToUpperInvariant();

            // `#tbl_Mst_Dealer` â€” lá»c `BUCode like @strBUPatternOfUser` (Lá»ŒC THáº¬T).
            var dealers = await db.Dealers.Where(d => d.OrgId == t.OrgId)
                .Select(d => new { d.DealerCode, d.DealerName, d.BUCode, d.FlagActive }).ToListAsync();
            var scopeList = dealers.Where(d => pattern is null || (d.BUCode ?? "").ToUpperInvariant().StartsWith(pattern)).ToList();
            var scope = scopeList.Select(d => d.DealerCode).ToHashSet();

            var cars = await db.CarVinMasters.Where(c => c.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            cars = cars.Where(c => c.DealerCode != null && scope.Contains(c.DealerCode)).ToList();

            // Xe tá»“n táº¡i táº¡i má»™t má»‘c.
            List<CarVinMaster> ExistAt(DateTime at) => cars
                .Where(c => c.CreatedDate != null && c.CreatedDate <= at
                            && (c.CarCancelDate == null || c.CarCancelDate > at)).ToList();
            var fromCars = ExistAt(dFrom);
            var toCars = ExistAt(dTo);

            // "ÄĂ£ bĂ¡n táº­n tay khĂ¡ch cuá»‘i" â€” CHá»ˆ bĂ¡n láº» (`DealerCodeBuyer is null`).
            var soldLines = await (from f in db.DealerDealDetails.Where(x => x.OrgId == t.OrgId
                                        && (x.DeliveryStatus == "A" || x.DeliveryStatus == "F"))
                                   join d in db.DealerDeals.Where(x => x.OrgId == t.OrgId
                                        && (x.DealerCodeBuyer == null || x.DealerCodeBuyer == ""))
                                        on f.DealId equals d.Id
                                   select new { f.CarId, d.DealDate, d.DealerCode }).ToListAsync();
            HashSet<string> SoldBy(DateTime at) => soldLines.Where(x => x.DealDate <= at).Select(x => x.CarId).ToHashSet();

            // Lá»‡nh xuáº¥t xe.
            var cdod = await db.DeliveryOrderCars.Where(x => x.OrgId == t.OrgId)
                .Select(x => new { Key = x.CarId ?? x.Vin, x.Vin, x.ConfirmStatus, x.DeliveryOutDate, x.DeliveryEndDate })
                .ToListAsync();

            // Tá»“n kho Äáº I LĂ táº¡i má»‘c: Ä‘Ă£ tiáº¿p nháº­n (`DeliveryEndDate <= @má»‘c` + `ConfirmStatus = 'F'`) TRá»ª Ä‘Ă£ bĂ¡n láº».
            List<string> DealerInStock(List<CarVinMaster> pool, DateTime at)
            {
                var sold = SoldBy(at);
                var received = cdod.Where(x => x.ConfirmStatus == "F"
                                               && x.DeliveryEndDate != null && x.DeliveryEndDate <= at)
                                   .Select(x => x.Key).ToHashSet();
                return pool.Where(c => received.Contains(c.VIN) && !sold.Contains(c.VIN)).Select(c => c.VIN).ToList();
            }
            // Back-order táº¡i má»‘c: CHÆ¯A cĂ³ LXX active-Ä‘Ă£-xuáº¥t tĂ­nh tá»›i má»‘c (lá»c ngÆ°á»£c).
            List<string> BackOrder(List<CarVinMaster> pool, DateTime at)
            {
                var outed = cdod.Where(x => (x.ConfirmStatus == "A" || x.ConfirmStatus == "F")
                                            && x.DeliveryOutDate != null && x.DeliveryOutDate <= at)
                                .Select(x => x.Key).ToHashSet();
                return pool.Where(c => !outed.Contains(c.VIN)).Select(c => c.VIN).ToList();
            }

            // Xe HUá»¶ trong ká»³: FlagActive='0' vĂ  CarCancelDate âˆˆ [dFrom, dTo].
            var cancelled = cars.Where(c => c.FlagActive == "0"
                                            && c.CarCancelDate >= dFrom && c.CarCancelDate <= dTo).ToList();

            // ÄÆ¡n hĂ ng trong ká»³: CreatedDate âˆˆ [from,to] vĂ  SOStatus in ('A2').
            var orders = await (from o in db.SalesOrders.Where(x => x.OrgId == t.OrgId
                                    && x.CreatedAt >= dFrom && x.CreatedAt <= dTo && x.Status == "A2")
                                join l in db.SalesOrderLines.Where(x => x.OrgId == t.OrgId) on o.Id equals l.SalesOrderId
                                select new { o.DealerCode, l.ModelCode, l.SpecCode, l.ColorCode, l.RequestedQuantity }).ToListAsync();
            orders = orders.Where(o => scope.Contains(o.DealerCode)).ToList();

            var soldInPeriod = soldLines.Where(x => x.DealDate >= dFrom && x.DealDate <= dTo).ToList();

            var perDealer = scopeList.Select(d => new
            {
                dealerCode = d.DealerCode, dealerName = d.DealerName, buCode = d.BUCode,
                inStockFrom = DealerInStock(fromCars, dFrom).Count(v => cars.First(c => c.VIN == v).DealerCode == d.DealerCode),
                inStockTo = DealerInStock(toCars, dTo).Count(v => cars.First(c => c.VIN == v).DealerCode == d.DealerCode),
                backOrderFrom = BackOrder(fromCars, dFrom).Count(v => cars.First(c => c.VIN == v).DealerCode == d.DealerCode),
                backOrderTo = BackOrder(toCars, dTo).Count(v => cars.First(c => c.VIN == v).DealerCode == d.DealerCode),
                soldInPeriod = soldInPeriod.Count(x => x.DealerCode == d.DealerCode),
                cancelledInPeriod = cancelled.Count(c => c.DealerCode == d.DealerCode),
                orderedQty = orders.Where(o => o.DealerCode == d.DealerCode).Sum(o => o.RequestedQuantity)
            }).Where(x => x.inStockFrom + x.inStockTo + x.backOrderFrom + x.backOrderTo
                          + x.soldInPeriod + x.cancelledInPeriod + x.orderedQty > 0).ToList();

            object? perModel = groupBy == "model"
                ? cars.GroupBy(c => c.ModelCode ?? "").Select(g => new
                {
                    modelCode = g.Key,
                    inStockTo = DealerInStock(toCars.Where(c => (c.ModelCode ?? "") == g.Key).ToList(), dTo).Count,
                    backOrderTo = BackOrder(toCars.Where(c => (c.ModelCode ?? "") == g.Key).ToList(), dTo).Count,
                    soldInPeriod = soldInPeriod.Count(x => cars.Any(c => c.VIN == x.CarId && (c.ModelCode ?? "") == g.Key)),
                    orderedQty = orders.Where(o => (o.ModelCode ?? "") == g.Key).Sum(o => o.RequestedQuantity)
                }).OrderBy(x => x.modelCode).ToList()
                : null;

            return Results.Ok(new
            {
                fromDate = dFrom, toDate = dTo, groupBy = groupBy ?? "dealer",
                perDealer, perModel,
                soldRule = "DA BAN chi tinh BAN LE TOI NGUOI TIEU DUNG: Dls_DealDetail.DeliveryStatus in ('A','F') VA Dls_Deal.DealerCodeBuyer is null (chu thich nguon: 'Ban toi Khach Cuoi la Nguoi tieu dung') => giao dich ban buon DL->DL BI LOAI.",
                inStockRule = "Ton kho dai ly = da tiep nhan (DeliveryEndDate <= moc VA ConfirmStatus = 'F' - sieu ve CHI 'F', hep hon ('A','F') dung o cho khac) TRU di xe da ban le (ky thuat LOC NGUOC).",
                backOrderRule = "Back-order = LOC NGUOC: xe CHUA co LXX active-da-xuat tinh toi moc.",
                cancelRule = "Xe huy trong ky: FlagActive = '0' VA CarCancelDate trong [dFrom, dTo].",
                orderRule = "Don hang trong ky: CreatedDate trong [from,to] VA SOStatus in ('A2') - 'Chi lay Don hang da Duyet A2'.",
                existAtRule = "Xe ton tai tai mot moc: CreatedDate <= moc VA (CarCancelDate is null HOAC > moc).",
                twoScreensNote = "FrmBusinessStatusByDealer va FrmBusinessStatusByModel dung CHUNG mot ham - tham so groupBy = dealer|model.",
                rbacNote = "@strBUPatternOfUser DUNG THAT (inner join #tbl_Mst_Dealer) - giong #B55/#B56."
            });
        }).RequireAuthorization();

        app.MapGet("/api/reports/car-delivered-not-duty-complete", async (
            AppDbContext db, ITenantContext t, DateTime? tDate, string? buPattern, string? groupBy) =>
        {
            var asOf = (tDate ?? DateTime.Now).Date;
            var pattern = string.IsNullOrWhiteSpace(buPattern) ? null : buPattern.Trim().TrimEnd('%').ToUpperInvariant();

            var dealers = await db.Dealers.Where(d => d.OrgId == t.OrgId).Select(d => new { d.DealerCode, d.BUCode }).ToListAsync();
            var scope = dealers
                .Where(d => pattern is null || (d.BUCode ?? "").ToUpperInvariant().StartsWith(pattern))
                .Select(d => d.DealerCode).ToHashSet();

            // `#tbl_CDOD_Active`: ConfirmStatus in ('A','F') AND DeliveryOutDate <= @strTDate.
            var cdod = await db.DeliveryOrderCars
                .Where(x => x.OrgId == t.OrgId && (x.ConfirmStatus == "A" || x.ConfirmStatus == "F")
                            && x.DeliveryOutDate != null && x.DeliveryOutDate <= asOf)
                .Select(x => new { Key = x.CarId ?? x.Vin, x.Vin, x.DeliveryOutDate, x.DoId })
                .ToListAsync();

            var cars = await db.CarVinMasters.Where(c => c.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var byVin = cars.ToDictionary(c => c.VIN);

            var rows = cdod
                .Where(x => byVin.ContainsKey(x.Vin))
                .Select(x => new { Cdod = x, Car = byVin[x.Vin] })
                // `inner join Mst_Dealer â€¦ and BUCode like @strBUPatternOfUser` â€” Lá»ŒC THáº¬T.
                .Where(z => z.Car.DealerCode != null && scope.Contains(z.Car.DealerCode))
                .ToList();

            static (int b1, int b2, int b3, int b4, int b5, int b6) Buckets(int d) => (
                d >= 1 && d <= 15 ? 1 : 0,
                d >= 16 && d <= 30 ? 1 : 0,
                d >= 31 && d <= 60 ? 1 : 0,
                d >= 61 && d <= 180 ? 1 : 0,
                d >= 181 && d <= 360 ? 1 : 0,
                d >= 361 ? 1 : 0);

            var carIds = rows.Select(x => x.Cdod.Key).Distinct().ToList();
            var payDeposits = await CachingForPaymentTotalAsync(db, t.OrgId, carIds, new[] { "A", "F" }, true);

            var grts = await (from g in db.BankGuaranteeDtls.Where(x => x.OrgId == t.OrgId && (x.GuaranteeDetailStatus == "A" || x.GuaranteeDetailStatus == "F") && x.CarId != null && carIds.Contains(x.CarId))
                              join h in db.BankGuarantees.Where(x => x.OrgId == t.OrgId && (x.Status == "A" || x.Status == "F")) on g.GuaranteeId equals h.Id
                              select new { g.CarId, g.GrtValue }).ToListAsync();
            var grtMap = grts.GroupBy(x => x.CarId!).ToDictionary(g => g.Key, g => g.Sum(x => x.GrtValue));

            var detail = rows.Select(z =>
            {
                var days = (int)(asOf - z.Cdod.DeliveryOutDate!.Value.Date).TotalDays;
                var (b1, b2, b3, b4, b5, b6) = Buckets(days);
                var depAmt = payDeposits.TryGetValue(z.Cdod.Key, out var dep) ? dep.AmountTotal : 0m;
                var grtVal = grtMap.TryGetValue(z.Cdod.Key, out var gv) ? gv : 0m;
                var dutyCompletedAmount = depAmt + grtVal;
                var unitPrice = z.Car.UnitPriceActual ?? 0m;
                decimal? dutyCompletedPercent = unitPrice == 0m ? (decimal?)null : Math.Round(dutyCompletedAmount * 100m / unitPrice, 1);

                return new
                {
                    ccCarId = z.Cdod.Key, cvVIN = z.Car.VIN, cvModelCode = z.Car.ModelCode,
                    cvSpecCode = z.Car.SpecCode, cvColorCode = z.Car.ColorCode, ccDealerCode = z.Car.DealerCode,
                    cdodDeliveryOutDate = z.Cdod.DeliveryOutDate, daysOut = days,
                    type1_15 = b1, type16_30 = b2, type31_60 = b3, type61_180 = b4, type181_360 = b5, type361 = b6,
                    uncategorized = (b1 + b2 + b3 + b4 + b5 + b6) == 0 ? 1 : 0,   // d = 0: nguá»“n khĂ´ng xáº¿p nhĂ³m
                    paymentDeposit = payDeposits.TryGetValue(z.Cdod.Key, out var dep2) ? (decimal?)dep2.AmountTotal : null,
                    pmgdGuaranteeValue = grtVal, dutyCompletedAmount, dutyCompletedPercent
                };
            }).ToList();

            var notDutyRows = detail.Where(x => (x.dutyCompletedPercent ?? 0m) < 100m).ToList();

            object Totals(IEnumerable<dynamic> src) => new
            {
                qty = src.Count(),
                type1_15 = src.Sum(x => (int)x.type1_15), type16_30 = src.Sum(x => (int)x.type16_30),
                type31_60 = src.Sum(x => (int)x.type31_60), type61_180 = src.Sum(x => (int)x.type61_180),
                type181_360 = src.Sum(x => (int)x.type181_360), type361 = src.Sum(x => (int)x.type361),
                uncategorized = src.Sum(x => (int)x.uncategorized)
            };

            // Ba mĂ n dĂ¹ng chung hĂ m nĂ y, khĂ¡c nhau á»Ÿ TRá»¤C GOM: theo Ä‘áº¡i lĂ½ / theo spec / khĂ´ng gom.
            object? grouped = groupBy switch
            {
                "dealer" => notDutyRows.GroupBy(x => x.ccDealerCode)
                    .Select(g => new { dealerCode = g.Key, totals = Totals(g) }).OrderBy(x => x.dealerCode).ToList(),
                "spec" => notDutyRows.GroupBy(x => x.cvSpecCode)
                    .Select(g => new { specCode = g.Key, totals = Totals(g) }).OrderBy(x => x.specCode).ToList(),
                _ => null
            };

            return Results.Ok(new
            {
                asOfDate = asOf, count = detail.Count, notDutyCount = notDutyRows.Count, totals = Totals(notDutyRows),
                groupBy = groupBy ?? "none", grouped,
                detail,
                filterRule = "mySql_Car_DeliveryOrderDetail_FilterActive_01: ConfirmStatus in ('A','F') VA DeliveryOutDate <= @strTDate. Manh SQL nay DUNG CHUNG cho nhieu bao cao.",
                bucketRule = "6 nhom tuoi theo DateDiff(day, DeliveryOutDate, @strTDate): 1-15 / 16-30 / 31-60 / 61-180 / 181-360 / >=361. BIEN KHEP HAI DAU => d = 0 (xuat trong ngay) KHONG thuoc nhom nao (ca 6 co = 0) - hanh vi that cua nguon, da dem rieng o 'uncategorized'.",
                threeScreensNote = "FrmCarDeliOutButNotDuty / ...ByDealer / ...BySpec dung CHUNG mot ham, chi khac truc gom - tham so groupBy = dealer|spec|none.",
                rbacNote = "@strBUPatternOfUser DUNG THAT (inner join Mst_Dealer) - giong #B55.",
                debt = "ÄĂƒ TRáº¢ Ná»¢: Tiá»n cá»c (paymentDeposit), báº£o lĂ£nh (pmgdGuaranteeValue), dutyCompletedAmount, dutyCompletedPercent Ä‘Ă£ tĂ­nh vĂ  lá»c Ä‘áº§y Ä‘á»§ (where dutyCompletedPercent < 100)."
            });
        }).RequireAuthorization();

        app.MapGet("/api/reports/car-on-way", async (
            AppDbContext db, ITenantContext t, DateTime? tDate, string? buPattern) =>
        {
            var asOf = tDate ?? DateTime.Now;
            var pattern = string.IsNullOrWhiteSpace(buPattern) ? null : buPattern.Trim().TrimEnd('%').ToUpperInvariant();

            // `inner join Mst_Dealer â€¦ and (md.BUCode like @strBUPatternOfUser)` â€” INNER JOIN tháº­t, lá»c tháº­t.
            var dealers = await db.Dealers.Where(d => d.OrgId == t.OrgId).Select(d => new { d.DealerCode, d.BUCode }).ToListAsync();
            var scope = dealers
                .Where(d => pattern is null || (d.BUCode ?? "").ToUpperInvariant().StartsWith(pattern))
                .Select(d => d.DealerCode).ToHashSet();

            var rows = await (from d in db.DeliveryOrderCars.Where(x => x.OrgId == t.OrgId)
                              join h in db.DeliveryOrders.Where(x => x.OrgId == t.OrgId) on d.DoId equals h.Id
                              select new
                              {
                                  d.Vin, d.CarId, d.ModelCode, d.ColorCode, d.StorageCode,
                                  d.ConfirmStatus, d.DeliveryOutDate, d.DeliveryEndDate, d.DeliveryStartDate,
                                  d.DeliveryVIN, d.DeliveryExpectDate, d.TransportMinutesExpectedDate,
                                  DoNo = h.DoNo, h.DealerCode, h.CreatedAt
                              }).ToListAsync();

            var beforeScope = rows.Count;
            rows = rows.Where(x => x.DealerCode != null && scope.Contains(x.DealerCode)).ToList();
            var droppedByDealerJoin = beforeScope - rows.Count;

            // BA Ä‘iá»u kiá»‡n lĂµi.
            rows = rows.Where(x => (x.ConfirmStatus == "A" || x.ConfirmStatus == "F")
                                   && x.DeliveryOutDate is not null && x.DeliveryOutDate <= asOf
                                   && x.DeliveryEndDate is null).ToList();

            // `Sto_TranspReqDtl` join theo Cáº¶P (CarId, RefOrdNo = DeliveryOrderNo), chá»‰ 'A'/'F'.
            var carIds = rows.Select(x => x.CarId ?? x.Vin).Distinct().ToList();
            var trDtls = await (from d in db.TransportReqCars.Where(x => x.OrgId == t.OrgId && carIds.Contains(x.CarId)
                                    && (x.TransportReqDtlStatus == "A" || x.TransportReqDtlStatus == "F"))
                                join h in db.TransportRequests.Where(x => x.OrgId == t.OrgId) on d.ReqId equals h.Id
                                select new { d.CarId, RefOrdNo = d.DoNo, h.TranspReqNo, h.TransporterCode, TranspReqDtlStatus = d.TransportReqDtlStatus }).ToListAsync();

            var cars = await db.CarVinMasters.Where(c => c.OrgId == t.OrgId).Select(c => new { c.VIN, c.SpecCode, c.LoaiThung, c.SOCode, c.EngineNo, c.KeyNo, c.TypeCB }).ToListAsync();
            var loaiThungs = await db.LoaiThungMsts.Where(l => l.OrgId == t.OrgId).Select(l => new { l.LoaiThung, l.TenLoaiThung }).ToListAsync();
            var ltMap = loaiThungs.GroupBy(l => l.LoaiThung, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First().TenLoaiThung, StringComparer.OrdinalIgnoreCase);

            var items = rows.Select(x =>
            {
                var key = x.CarId ?? x.Vin;
                // đŸ”´ Khá»›p Cáº¶P: cĂ¹ng CarId **vĂ ** RefOrdNo = sá»‘ lá»‡nh xuáº¥t â€” thiáº¿u váº¿ sau lĂ  dĂ­nh YCVT chá»©ng tá»« khĂ¡c.
                var tr = trDtls.FirstOrDefault(z => z.CarId == key && z.RefOrdNo == x.DoNo);
                var cv = cars.FirstOrDefault(c => c.VIN == x.Vin);
                var lt = cv?.LoaiThung != null && ltMap.TryGetValue(cv.LoaiThung, out var tlt) ? tlt : null;
                return new
                {
                    cdoDeliveryOrderNo = x.DoNo, cdoDealerCode = x.DealerCode, cdoCreatedDate = x.CreatedAt,
                    cdodCarId = key, cvVIN = x.Vin, cvModelCode = x.ModelCode, cvSpecCode = cv?.SpecCode,
                    cvColorCode = x.ColorCode, cvLoaiThung = cv?.LoaiThung, cdodStorageCode = x.StorageCode,
                    cdodConfirmStatus = x.ConfirmStatus, cdodDeliveryOutDate = x.DeliveryOutDate,
                    cdodDeliveryStartDate = x.DeliveryStartDate, cdodDeliveryEndDate = x.DeliveryEndDate,
                    ctrTranspReqNo = tr?.TranspReqNo, ctrTransporterCode = tr?.TransporterCode,
                    ctrdTranspReqDtlStatus = tr?.TranspReqDtlStatus,
                    daysOnWay = x.DeliveryOutDate is null ? (int?)null : (int)(asOf.Date - x.DeliveryOutDate.Value.Date).TotalDays,

                    // Enriching debts
                    ccSOCode = cv?.SOCode, cvEngineNo = cv?.EngineNo, cvKeyNo = cv?.KeyNo, cvTypeCB = cv?.TypeCB,
                    loaiThungText = lt, cdodDeliveryVIN = x.DeliveryVIN, cdodDeliveryExpectedDate = x.DeliveryExpectDate,
                    cdodTransportMinutesExpectedDate = x.TransportMinutesExpectedDate, total = 1.0m
                };
            }).OrderBy(x => x.cdoDealerCode).ThenBy(x => x.cvVIN, StringComparer.Ordinal).ToList();

            return Results.Ok(new
            {
                asOfDate = asOf, count = items.Count, items, droppedByDealerJoin,
                coreRule = "ConfirmStatus in ('A','F') VA DeliveryOutDate is not null & <= @strTDate VA DeliveryEndDate is null (chua toi dai ly).",
                onWayDefinitionNote = "Dinh nghia 'dang tren duong' o day theo LENH XUAT XE, KHAC cot FlagIsOnWay cua #B52 von xet theo BIEN BAN GIAO (FDlvMnStatus='A' + TDlvMnStatus='P'). Hai dinh nghia song song trong cung he - dung dung lan.",
                rbacNote = "@strBUPatternOfUser o ham nay DUNG THAT (inner join Mst_Dealer) - chu thich khop code. Bang chung cac ca #B45-#B53 la LECH so voi chuan cua chinh he nguon.",
                joinNote = "Sto_TranspReqDtl khop CAP (CarId, RefOrdNo = DeliveryOrderNo) + TranspReqDtlStatus in ('A','F').",
                debt = "ÄĂƒ TRáº¢ Ná»¢: ccSOCode, cvEngineNo, cvKeyNo, cvTypeCB, loaiThungText, cdodDeliveryVIN, cdodDeliveryExpectedDate, cdodTransportMinutesExpectedDate, total."
            });
        }).RequireAuthorization();

        app.MapGet("/api/reports/mortage-in-out-stock", async (
            AppDbContext db, ITenantContext t, DateTime? fromDate, DateTime? toDate, string? getDetail) =>
        {
            if (fromDate is null || toDate is null)
                return Results.BadRequest(new { error = "Cáº§n khoáº£ng thá»i gian (fromDate, toDate)." });
            var from = fromDate.Value; var to = toDate.Value;

            var cars = await db.CarVinMasters
                .Where(c => c.OrgId == t.OrgId
                            && c.MortageBankCode != null && c.MortageBankCode != ""
                            && c.DocumentsStatus == "A")
                .AsNoTracking().ToListAsync();

            static bool HasStart(CarVinMaster c) => c.MortageStartDate is not null;
            var dauKy = cars.Where(c => c.MortageStartDate < from
                                        && (c.MortageEndDate == null || c.MortageEndDate > from)).ToList();
            var tang = cars.Where(c => c.MortageStartDate >= from && c.MortageStartDate <= to).ToList();
            var giam = cars.Where(c => HasStart(c) && c.MortageEndDate >= from && c.MortageEndDate <= to).ToList();
            var cuoiKy = cars.Where(c => HasStart(c) && c.MortageEndDate == null).ToList();

            // `Mst_CarPrice` theo `max(EffectiveDate)` gom (Model, Spec, Color).
            var prices = await db.CarPrices.Where(p => p.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var lastPrice = prices
                .GroupBy(p => new { p.ModelCode, Spec = p.SpecCode ?? "", Color = p.ColorCode ?? "" })
                .ToDictionary(g => g.Key, g => g.OrderByDescending(p => p.EffectiveDate).First().Price);
            decimal PriceOf(CarVinMaster c)
            {
                var k = new { ModelCode = c.ModelCode ?? "", Spec = c.SpecCode ?? "", Color = c.ColorCode ?? "" };
                return lastPrice.TryGetValue(k, out var p) ? p : 0m;
            }

            // `union all` vá»›i 4 cá»™t cá» â€” má»™t VIN cĂ³ thá»ƒ náº±m á»Ÿ nhiá»u nhĂ³m.
            var rows = new List<object>();
            void Add(List<CarVinMaster> src, string flag)
            {
                foreach (var c in src)
                    rows.Add(new
                    {
                        dauKy = flag == "DauKy" ? 1 : 0, tang = flag == "Tang" ? 1 : 0,
                        giam = flag == "Giam" ? 1 : 0, cuoiKy = flag == "CuoiKy" ? 1 : 0,
                        c.VIN, c.ModelCode, c.SpecCode, c.ColorCode, c.DealerCode,
                        c.MortageBankCode, c.MortageStartDate, c.MortageEndDate, c.DocumentsStatus,
                        price = PriceOf(c)
                    });
            }
            Add(dauKy, "DauKy"); Add(tang, "Tang"); Add(giam, "Giam"); Add(cuoiKy, "CuoiKy");

            var summary = new
            {
                dauKy = new { qty = dauKy.Count, amount = dauKy.Sum(PriceOf) },
                tang = new { qty = tang.Count, amount = tang.Sum(PriceOf) },
                giam = new { qty = giam.Count, amount = giam.Sum(PriceOf) },
                cuoiKy = new { qty = cuoiKy.Count, amount = cuoiKy.Sum(PriceOf) }
            };

            return Results.Ok(new
            {
                fromDate = from, toDate = to, summary,
                detail = getDetail == "1" ? rows : null,
                detailIncluded = getDetail == "1",     // nguá»“n cĂ³ cá» `strIsGetDetail`, chá»‰ tráº£ báº£ng chi tiáº¿t khi báº­t
                scopeNote = "BAO CAO THE CHAP NGAN HANG (Car_VIN.MortageBankCode), KHONG phai nhap-xuat-ton kho vat ly.",
                commonFilter = "MortageBankCode is not null AND <> '' AND DocumentsStatus = 'A' (ca 4 khoi).",
                sourceQuirk = "Khoi CUOI KY KHONG dung @strTDate_To: dieu kien chi la MortageEndDate is null/'' => 'con the chap tinh den HIEN TAI', khong phai tai cuoi ky. Day la hanh vi that cua nguon (RptSQLQuery.cs:10667-10678) - port giu nguyen, khong tu sua.",
                overlapNote = "4 khoi union all voi 4 cot co 1/0 => MOT VIN co the xuat hien o NHIEU nhom, khong phai phan loai loai tru.",
                priceNote = "Gia lay tu Mst_CarPrice theo max(EffectiveDate) gom (Model, Spec, Color) - bang gia THEO THOI DIEM."
            });
        }).RequireAuthorization();

        app.MapGet("/api/stocbreqs/search", async (
            AppDbContext db, ITenantContext t,
            string? cbReqNo, string? cbReqStatus, DateTime? createdFrom, DateTime? createdTo,
            string? vin, string? cbReqDtlStatus, int? recordStart, int? recordCount) =>
        {
            var start = recordStart ?? 0;
            var count = recordCount ?? 200;

            var heads = await db.StoCBReqs.Where(x => x.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            if (!string.IsNullOrWhiteSpace(cbReqNo))
            { var k = cbReqNo.Trim().ToUpperInvariant(); heads = heads.Where(h => h.CBReqNo.ToUpperInvariant().Contains(k)).ToList(); }
            if (!string.IsNullOrWhiteSpace(cbReqStatus))
            { var set = cbReqStatus.Split(',').Select(s => s.Trim()).ToHashSet(); heads = heads.Where(h => set.Contains(h.CBReqStatus)).ToList(); }
            if (createdFrom is not null) heads = heads.Where(h => h.CreatedDate >= createdFrom).ToList();
            if (createdTo is not null) heads = heads.Where(h => h.CreatedDate <= createdTo).ToList();

            var headIds = heads.Select(h => h.Id).ToList();
            var dtls = await db.StoCBReqDtls.Where(x => x.OrgId == t.OrgId && headIds.Contains(x.StoCBReqId)).AsNoTracking().ToListAsync();
            if (!string.IsNullOrWhiteSpace(vin))
            { var k = vin.Trim().ToUpperInvariant(); dtls = dtls.Where(x => x.VIN.ToUpperInvariant().Contains(k)).ToList(); }
            if (!string.IsNullOrWhiteSpace(cbReqDtlStatus)) dtls = dtls.Where(x => x.CBReqDtlStatus == cbReqDtlStatus.Trim()).ToList();

            // đŸ”´ `left join` toĂ n tuyáº¿n â‡’ chá»‰ thu háº¹p Ä‘áº§u yĂªu cáº§u khi NGÆ¯á»œI DĂ™NG lá»c theo cá»™t cá»§a DĂ’NG.
            var filterOnDetail = !string.IsNullOrWhiteSpace(vin) || !string.IsNullOrWhiteSpace(cbReqDtlStatus);
            if (filterOnDetail)
            {
                var keep = dtls.Select(x => x.StoCBReqId).ToHashSet();
                heads = heads.Where(h => keep.Contains(h.Id)).ToList();
            }

            // `MyIdxSeq` trĂªn `distinct sc.CBReqNo`, `order by sc.CBReqNo`; `MyCount` Ä‘áº¿m TRÆ¯á»C khi cáº¯t.
            var orderedNos = heads.Select(h => h.CBReqNo).Distinct().OrderBy(x => x, StringComparer.Ordinal).ToList();
            var myCount = orderedNos.Count;
            var pageNos = orderedNos.Skip(start).Take(count).ToList();
            var idx = pageNos.Select((no, i) => new { no, i }).ToDictionary(x => x.no, x => x.i);
            heads = heads.Where(h => idx.ContainsKey(h.CBReqNo)).OrderBy(h => idx[h.CBReqNo]).ToList();  // giá»¯ thá»© tá»± MyIdxSeq
            var pageIds = heads.Select(h => h.Id).ToHashSet();
            dtls = dtls.Where(x => pageIds.Contains(x.StoCBReqId)).ToList();

            var items = heads.Select(h => new
            {
                scCBReqNo = h.CBReqNo, scCBReqStatus = h.CBReqStatus, scCreatedDate = h.CreatedDate,
                scCreatedBy = h.CreatedBy, scApprovedBy = h.ApprovedBy, scApprovedAt = h.ApprovedAt, scRemark = h.Remark,
                details = dtls.Where(d => d.StoCBReqId == h.Id)
                    .Select(d => new { d.VIN, d.ModelCode, d.SpecCode, d.EngineNo, d.CBReqDtlStatus }).ToList()
            }).ToList();

            return Results.Ok(new
            {
                myCount, recordStart = start, recordCount = count, count = items.Count, items,
                joinNote = "Nguon dung LEFT JOIN toan tuyen (Sto_CBReq <- Sto_CBReqDetail <- Car_VIN <- Car_Car) => yeu cau CHUA CO DONG NAO VAN RA, khac cac man dung inner join Car_VIN.",
                pagingRule = "MyIdxSeq tren distinct CBReqNo, order by CBReqNo; MyCount dem TRUOC khi cat trang; khoi tra ve order by MyIdxSeq asc (giu dung thu tu trang).",
                regionNameTrap = "Khoi #region ten 'Sto_CBReq_GetX_New20181119' nhung ham that la 'Sto_CBReqGet_GetX_New20181119' (thua 'Get') - grep theo ten region se khong thay dinh nghia.",
                rbacQuirk = "@strBUPatternOfUser khai bao nhung KHONG DUNG trong SQL nguon - ca thu BAY."
            });
        }).RequireAuthorization();


        // (2) Lá»‡nh ÄIá»€U CHUYá»‚N Ä‘Ă³ng thĂ¹ng â€” `Sto_RearrangeCB_GetX_New20181119` (`Biz.HTC.WH.cs:117568`).
        app.MapGet("/api/storearcbs/search", async (
            AppDbContext db, ITenantContext t,
            string? stoRearCBNo, string? rearCBStatus, DateTime? createdFrom, DateTime? createdTo,
            string? vin, string? rearCBDtlStatus, int? recordStart, int? recordCount) =>
        {
            var start = recordStart ?? 0;
            var count = recordCount ?? 200;

            var heads = await db.StoRearCBs.Where(x => x.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            if (!string.IsNullOrWhiteSpace(stoRearCBNo))
            { var k = stoRearCBNo.Trim().ToUpperInvariant(); heads = heads.Where(h => h.StoRearCBNo.ToUpperInvariant().Contains(k)).ToList(); }
            if (!string.IsNullOrWhiteSpace(rearCBStatus))
            { var set = rearCBStatus.Split(',').Select(s => s.Trim()).ToHashSet(); heads = heads.Where(h => set.Contains(h.RearCBStatus)).ToList(); }
            if (createdFrom is not null) heads = heads.Where(h => h.CreatedDate >= createdFrom).ToList();
            if (createdTo is not null) heads = heads.Where(h => h.CreatedDate <= createdTo).ToList();

            var headIds = heads.Select(h => h.Id).ToList();
            var dtls = await db.StoRearCBDtls.Where(x => x.OrgId == t.OrgId && headIds.Contains(x.StoRearCBId)).AsNoTracking().ToListAsync();
            if (!string.IsNullOrWhiteSpace(vin))
            { var k = vin.Trim().ToUpperInvariant(); dtls = dtls.Where(x => x.VIN.ToUpperInvariant().Contains(k)).ToList(); }
            if (!string.IsNullOrWhiteSpace(rearCBDtlStatus)) dtls = dtls.Where(x => x.RearCBDtlStatus == rearCBDtlStatus.Trim()).ToList();

            if (!string.IsNullOrWhiteSpace(vin) || !string.IsNullOrWhiteSpace(rearCBDtlStatus))
            {
                var keep = dtls.Select(x => x.StoRearCBId).ToHashSet();
                heads = heads.Where(h => keep.Contains(h.Id)).ToList();
            }

            var orderedNos = heads.Select(h => h.StoRearCBNo).Distinct().OrderBy(x => x, StringComparer.Ordinal).ToList();
            var myCount = orderedNos.Count;
            var pageNos = orderedNos.Skip(start).Take(count).ToList();
            var idx = pageNos.Select((no, i) => new { no, i }).ToDictionary(x => x.no, x => x.i);
            heads = heads.Where(h => idx.ContainsKey(h.StoRearCBNo)).OrderBy(h => idx[h.StoRearCBNo]).ToList();
            var pageIds = heads.Select(h => h.Id).ToHashSet();
            dtls = dtls.Where(x => pageIds.Contains(x.StoRearCBId)).ToList();

            var items = heads.Select(h => new
            {
                srcStoRearCBNo = h.StoRearCBNo, srcRearCBStatus = h.RearCBStatus, srcCreatedDate = h.CreatedDate,
                srcCreatedBy = h.CreatedBy, srcApprovedBy = h.ApprovedBy, srcApprovedDate = h.ApprovedDate, srcRemark = h.Remark,
                details = dtls.Where(d => d.StoRearCBId == h.Id)
                    .Select(d => new { d.VIN, d.SpecCode, d.EngineNo, d.RearCBDtlStatus }).ToList()
            }).ToList();

            return Results.Ok(new
            {
                myCount, recordStart = start, recordCount = count, count = items.Count, items,
                pagingRule = "Cung khuon voi /api/stocbreqs/search: MyIdxSeq tren distinct so lenh, MyCount dem TRUOC khi cat trang, tra ve theo MyIdxSeq asc."
            });
        }).RequireAuthorization();

        app.MapGet("/api/vins/search", async (
            AppDbContext db, ITenantContext t,
            string? vin, string? specCode, string? modelCode, string? colorCode, string? dealerCode,
            string? packingListNo, string? buPattern, string? enforceBuScope,
            int? recordStart, int? recordCount) =>
        {
            var start = recordStart ?? 0;
            var count = recordCount ?? 200;
            var pattern = string.IsNullOrWhiteSpace(buPattern) ? null : buPattern.Trim().TrimEnd('%').ToUpperInvariant();

            var cars = await db.CarVinMasters.Where(c => c.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            string? U(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim().ToUpperInvariant();
            var fVin = U(vin);
            if (fVin is not null) cars = cars.Where(c => c.VIN.ToUpperInvariant().Contains(fVin)).ToList();
            if (!string.IsNullOrWhiteSpace(specCode)) { var set = specCode.Split(',').Select(s => s.Trim()).ToHashSet(); cars = cars.Where(c => set.Contains(c.SpecCode ?? "")).ToList(); }
            if (!string.IsNullOrWhiteSpace(modelCode)) { var set = modelCode.Split(',').Select(s => s.Trim()).ToHashSet(); cars = cars.Where(c => set.Contains(c.ModelCode ?? "")).ToList(); }
            if (!string.IsNullOrWhiteSpace(colorCode)) { var set = colorCode.Split(',').Select(s => s.Trim()).ToHashSet(); cars = cars.Where(c => set.Contains(c.ColorCode ?? "")).ToList(); }
            if (!string.IsNullOrWhiteSpace(dealerCode)) { var set = dealerCode.Split(',').Select(s => s.Trim().ToUpperInvariant()).ToHashSet(); cars = cars.Where(c => set.Contains(c.DealerCode ?? "")).ToList(); }
            if (!string.IsNullOrWhiteSpace(packingListNo)) { var k = packingListNo.Trim().ToUpperInvariant(); cars = cars.Where(c => (c.PackingListNo ?? "").ToUpperInvariant().Contains(k)).ToList(); }

            var vinSet = cars.Select(c => c.VIN).ToHashSet();
            var plNos = cars.Where(c => c.PackingListNo != null).Select(c => c.PackingListNo!).Distinct().ToList();
            var packingLists = await db.PackingLists.Where(p => p.OrgId == t.OrgId && plNos.Contains(p.PLNo))
                .Select(p => new { p.PLNo, p.LcNo, p.PortCode, p.ShippingDateStart, p.ShippingDateEnd, p.ShippingDateEndExpected, p.LogLUDateTime, p.LogLUBy }).ToListAsync();
            var lcNos = packingLists.Where(p => p.LcNo != null).Select(p => p.LcNo).Distinct().ToList();
            var lcs = await db.CtLcs.Where(l => l.OrgId == t.OrgId && lcNos.Contains(l.LCNo))
                .Select(l => new { l.LCNo, l.BankName, l.ContractNo }).ToListAsync();
            var decNos = cars.Where(c => c.DeclarationNo != null).Select(c => c.DeclarationNo!).Distinct().ToList();
            var tkhqs = await db.CtTkhqs.Where(k => k.OrgId == t.OrgId && decNos.Contains(k.DeclarationNo))
                .Select(k => new { k.DeclarationNo, k.OpenDate, k.TaxPaymentDate }).ToListAsync();

            // `#tblmaxDlv`: biĂªn báº£n giao **Má»I NHáº¤T theo mĂ£** (max chuá»—i `DlvMnNo`) cá»§a tá»«ng VIN.
            var dlvRows = await (from d in db.TranspDlvConfirmCars.Where(x => x.OrgId == t.OrgId && vinSet.Contains(x.VIN))
                                 join h in db.TranspDlvConfirms.Where(x => x.OrgId == t.OrgId) on d.TranspDlvConfirmId equals h.Id
                                 select new { d.VIN, h.DlvMinutesNo, h.FDlvMnStatus, h.TDlvMnStatus, d.DlvStartDate, h.DlvEndDate }).ToListAsync();
            var maxDlv = dlvRows.GroupBy(x => x.VIN)
                .ToDictionary(g => g.Key, g => g.OrderByDescending(x => x.DlvMinutesNo, StringComparer.Ordinal).First());

            // `src_RearCBStatus`: báº£n ghi Ä‘Ă³ng thĂ¹ng **má»›i nháº¥t theo `CreatedDate`**.
            var rearCb = await (from d in db.StoRearCBDtls.Where(x => x.OrgId == t.OrgId && vinSet.Contains(x.VIN))
                                join h in db.StoRearCBs.Where(x => x.OrgId == t.OrgId) on d.StoRearCBId equals h.Id
                                select new { d.VIN, h.RearCBStatus, h.CreatedDate }).ToListAsync();
            var lastRearCb = rearCb.GroupBy(x => x.VIN)
                .ToDictionary(g => g.Key, g => g.OrderByDescending(x => x.CreatedDate).First().RearCBStatus);

            var dealers = await db.Dealers.Where(d => d.OrgId == t.OrgId).Select(d => new { d.DealerCode, d.BUCode }).ToListAsync();
            bool InScope(string? dc)
            {
                if (pattern is null) return true;
                var dl = dealers.FirstOrDefault(z => z.DealerCode == dc);
                return dl is not null && (dl.BUCode ?? "").ToUpperInvariant().StartsWith(pattern);
            }
            var outOfScopeCount = cars.Count(c => !InScope(c.DealerCode));
            if (enforceBuScope == "1") cars = cars.Where(c => InScope(c.DealerCode)).ToList();

            cars = cars.OrderBy(c => c.VIN, StringComparer.Ordinal).ToList();
            var myCount = cars.Count;
            var now = DateTime.Now;
            var items = cars.Skip(start).Take(count).Select(c =>
            {
                maxDlv.TryGetValue(c.VIN, out var dlv);
                // `FlagIsOnWay`: 'A' + 'P' + (DlvEndDate null hoáº·c > getdate()).
                var onWay = dlv is not null
                            && dlv.FDlvMnStatus == "A" && dlv.TDlvMnStatus == "P"
                            && (dlv.DlvEndDate is null || dlv.DlvEndDate > now) ? "Y" : "N";
                // `COYear`: rá»—ng/null â‡’ null; ngÆ°á»£c láº¡i **4 kĂ½ tá»± Ä‘áº§u** cá»§a chuá»—i ngĂ y + "-01-01".
                string? coYear = c.CODate is null ? null
                    : c.CODate.Value.ToString("yyyy-MM-dd").Substring(0, 4) + "-01" + "-01";

                var pl = c.PackingListNo is null ? null : packingLists.FirstOrDefault(p => p.PLNo == c.PackingListNo);
                var lc = pl is null ? null : lcs.FirstOrDefault(l => l.LCNo == pl.LcNo);
                var tk = c.DeclarationNo is null ? null : tkhqs.FirstOrDefault(k => k.DeclarationNo == c.DeclarationNo);

                return new
                {
                    cvVIN = c.VIN, cvModelCode = c.ModelCode, cvSpecCode = c.SpecCode, cvColorCode = c.ColorCode,
                    // #B80 Â§12 â€” bá»‘n cá»™t cá»/VIN-Ä‘Ă£-ghĂ©p cá»§a `CarCarUpdate02_New20260409`.
                    ccFlagMapVIN = c.FlagMapVIN, ccFlagCarDeliveryOrder = c.FlagCarDeliveryOrder,
                    ccFlagTestCar = c.FlagTestCar, ccMappedVin = c.MappedVin,
                    cvActualSpec = c.ActualSpec, cvEngineNo = c.EngineNo, cvKeyNo = c.KeyNo,
                    cvStorageCodeCurrent = c.StorageCodeCurrent, cvPackingListNo = c.PackingListNo,

                    ctplPackingListNo = pl?.PLNo, ctplLcNo = pl?.LcNo, ctplDeclarationNo = tk?.DeclarationNo,
                    ctplPortCode = pl?.PortCode, ctplShippingDateStart = pl?.ShippingDateStart,
                    ctplShippingDateEnd = pl?.ShippingDateEnd, ctplShippingDateEndExpected = pl?.ShippingDateEndExpected,
                    ctplCreatedDate = pl?.LogLUDateTime, ctplCreatedBy = pl?.LogLUBy,
                    bankName = lc?.BankName, contractNo = lc?.ContractNo, ctdOpenDate = tk?.OpenDate, cttTaxPaymentDate = tk?.TaxPaymentDate,

                    cvCODate = c.CODate, ccDealerCode = c.DealerCode, ccCarCancelRemark = c.CarCancelRemark,
                    flagIsOnWay = onWay,
                    dlvMnNo = dlv?.DlvMinutesNo, fDlvMnStatus = dlv?.FDlvMnStatus, tDlvMnStatus = dlv?.TDlvMnStatus,
                    srcRearCBStatus = lastRearCb.TryGetValue(c.VIN, out var rs) ? rs : null,
                    coYear,
                    total = 1.0m                              // cá»™t `TOTAL` háº±ng 1.0 cá»§a nguá»“n
                };
            }).ToList();

            return Results.Ok(new
            {
                myCount, recordStart = start, recordCount = count, count = items.Count, items,
                flagIsOnWayRule = "FDlvMnStatus='A' VA TDlvMnStatus='P' VA (DlvEndDate is null HOAC > getdate()) => 'Y'; xet tren bien ban MOI NHAT theo max(DlvMnNo) (max CHUOI ma, khong phai theo ngay).",
                rearCbRule = "src_RearCBStatus = top 1 RearCBStatus order by Sto_RearrangeCB.CreatedDate desc.",
                coYearRule = "COYear = Convert(varchar(4), CODate) + '-01' + '-01' â€” nguon cat 4 KY TU DAU cua chuoi ngay, KHONG dung year().",
                outOfScopeCount, buScopeEnforced = enforceBuScope == "1",
                rbacQuirk = "@strBUPatternOfUser khai bao nhung KHONG DUNG trong SQL nguon - ca thu SAU lien tiep.",
                debt = "ÄĂƒ TRáº¢ Ná»¢: Nguá»“n left join CT_TKHQ, CT_PackingList, CT_LC Ä‘Ă£ Ä‘Æ°á»£c bá»• sung dá»¯ liá»‡u enriching vĂ o output."
            });
        }).RequireAuthorization();

        app.MapGet("/api/vins/for-tcg-invoice-adj", async (
            AppDbContext db, ITenantContext t,
            string? vin, string? drListCode, DateTime? drCreatedFrom, DateTime? drCreatedTo,
            DateTime? invoiceDateFrom, DateTime? invoiceDateTo, string? docRequestType,
            string? dealerCode, string? flagisHTC, int? recordStart, int? recordCount) =>
        {
            var start = recordStart ?? 0;
            var count = recordCount ?? 200;

            var cars = await db.CarVinMasters.Where(c => c.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            if (!string.IsNullOrWhiteSpace(vin))
            { var k = vin.Trim().ToUpperInvariant(); cars = cars.Where(c => c.VIN.ToUpperInvariant().Contains(k)).ToList(); }
            // `Car_Car.DealerCode` dĂ¹ng **"in"** (danh sĂ¡ch), khĂ´ng pháº£i "=".
            if (!string.IsNullOrWhiteSpace(dealerCode))
            { var set = dealerCode.Split(',').Select(s => s.Trim().ToUpperInvariant()).ToHashSet(); cars = cars.Where(c => set.Contains(c.DealerCode ?? "")).ToList(); }
            // đŸ”´ `FlagisHTC` â€” váº¿ thá»© nháº¥t, trĂªn `Car_VIN`.
            if (!string.IsNullOrWhiteSpace(flagisHTC))
            { var k = flagisHTC.Trim(); cars = cars.Where(c => c.FlagisHTC == k).ToList(); }

            var vinSet = cars.Select(c => c.VIN).ToHashSet();

            // `VAT_TCGInvoiceDetail.TCGStatusDetail in ('F')` + Ä‘áº§u hoĂ¡ Ä‘Æ¡n.
            var invDtls = await db.VatTcgInvoiceDetails
                .Where(d => d.OrgId == t.OrgId && vinSet.Contains(d.VIN) && d.TCGStatusDetail == "F").AsNoTracking().ToListAsync();
            var invCodes = invDtls.Select(d => d.TCGInvoiceCode).Distinct().ToList();
            var invHeadsQ = db.VatTcgInvoices.Where(h => h.OrgId == t.OrgId && invCodes.Contains(h.TCGInvoiceCode));
            var invHeads = await invHeadsQ.AsNoTracking().ToListAsync();
            // đŸ”´ `FlagisHTC` â€” váº¿ thá»© hai, trĂªn `VAT_TCGInvoice` (lá»c thiáº¿u váº¿ nĂ y lĂ  ná»›i lá»ng).
            if (!string.IsNullOrWhiteSpace(flagisHTC))
            { var k = flagisHTC.Trim(); invHeads = invHeads.Where(h => h.FlagisHTC == k).ToList(); }
            if (invoiceDateFrom is not null) invHeads = invHeads.Where(h => h.TCGInvoiceDate >= invoiceDateFrom).ToList();
            if (invoiceDateTo is not null) invHeads = invHeads.Where(h => h.TCGInvoiceDate <= invoiceDateTo).ToList();
            var keptCodes = invHeads.Select(h => h.TCGInvoiceCode).ToHashSet();
            invDtls = invDtls.Where(d => keptCodes.Contains(d.TCGInvoiceCode)).ToList();

            // Bá»™ lá»c theo Äá»€ NGHá» GIáº¤Y Tá»œ (`Car_DocReqList`): DRListCode LIKE Â· CreatedDate khoáº£ng Â· TypeCRR "in".
            var needDocReq = !string.IsNullOrWhiteSpace(drListCode) || drCreatedFrom is not null
                             || drCreatedTo is not null || !string.IsNullOrWhiteSpace(docRequestType);
            HashSet<string>? docReqVins = null;
            if (needDocReq)
            {
                var heads = await db.CarDocRequests.Where(r => r.OrgId == t.OrgId).AsNoTracking().ToListAsync();
                if (!string.IsNullOrWhiteSpace(drListCode))
                { var k = drListCode.Trim().ToUpperInvariant(); heads = heads.Where(r => r.RequestNo.ToUpperInvariant().Contains(k)).ToList(); }
                if (drCreatedFrom is not null) heads = heads.Where(r => r.CreatedAt >= drCreatedFrom).ToList();
                if (drCreatedTo is not null) heads = heads.Where(r => r.CreatedAt <= drCreatedTo).ToList();
                if (!string.IsNullOrWhiteSpace(docRequestType))
                { var set = docRequestType.Split(',').Select(s => s.Trim().ToUpperInvariant()).ToHashSet(); heads = heads.Where(r => set.Contains(r.TypeCRR.ToUpperInvariant())).ToList(); }
                var ids = heads.Select(r => r.Id).ToList();
                docReqVins = (await db.CarDocRequestCars.Where(c => c.OrgId == t.OrgId && ids.Contains(c.RequestId))
                    .Select(c => c.CarId).ToListAsync()).ToHashSet();
            }

            var rows = invDtls
                .Where(d => docReqVins is null || docReqVins.Contains(d.VIN))
                .Select(d =>
                {
                    var cv = cars.First(c => c.VIN == d.VIN);
                    var h = invHeads.First(x => x.TCGInvoiceCode == d.TCGInvoiceCode);
                    return new
                    {
                        cvVIN = cv.VIN, cvModelCode = cv.ModelCode, cvSpecCode = cv.SpecCode, cvColorCode = cv.ColorCode,
                        cvFlagisHTC = cv.FlagisHTC, ccDealerCode = cv.DealerCode, ccUnitPriceActual = cv.UnitPriceActual,
                        vtiTCGInvoiceCode = h.TCGInvoiceCode, vtiTCGInvoiceDate = h.TCGInvoiceDate, vtiFlagisHTC = h.FlagisHTC,
                        vtidTCGUnitPrice = d.TCGUnitPrice, vtidTCGStatusDetail = d.TCGStatusDetail
                    };
                })
                .OrderBy(x => x.cvVIN, StringComparer.Ordinal).ToList();

            var myCount = rows.Count;
            var items = rows.Skip(start).Take(count).ToList();
            return Results.Ok(new
            {
                myCount, recordStart = start, recordCount = count, count = items.Count, items,
                overloadTrap = "SalesService co HAI overload SearchVinForTCGInvoice: :14985 bi comment TOAN BO (~20 tham so), :15538 CON SONG (10 tham so). Form goi ban 10 tham so - phai doi chieu CHU KY, dung ket luan 'man chet' tu ban bi comment.",
                flagisHtcRule = "FlagisHTC loc tren CA HAI bang: Car_VIN va VAT_TCGInvoice - thieu mot ve la NOI LONG bo loc.",
                notPorted = "Dieu kien '(Car_VIN.TCGUnitPrice - VAT_TCGInvoiceDetail.TCGUnitPrice) > 0' da bi REM o nguon (:15593) - khong port.",
                filterShapes = "LIKE: VIN, DRListCode Â· 'in': DealerCode, TypeCRR, TCGStatusDetail('F') Â· '=': FlagisHTC Â· khoang: DR.CreatedDate, TCGInvoiceDate"
            });
        }).RequireAuthorization();

        app.MapGet("/api/vins/for-rearcb-trans-req", async (
            AppDbContext db, ITenantContext t,
            string? vin, string? specCode, string? modelCode, string? colorCode,
            string? stoRearCBNo, string? buPattern, string? enforceBuScope,
            int? recordStart, int? recordCount) =>
        {
            var start = recordStart ?? 0;
            var count = recordCount ?? 200;
            var pattern = string.IsNullOrWhiteSpace(buPattern) ? null : buPattern.Trim().TrimEnd('%').ToUpperInvariant();

            var cars = await db.CarVinMasters.Where(c => c.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            string? U(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim().ToUpperInvariant();
            var fVin = U(vin);
            if (fVin is not null) cars = cars.Where(c => c.VIN.ToUpperInvariant().Contains(fVin)).ToList();
            if (!string.IsNullOrWhiteSpace(specCode)) { var set = specCode.Split(',').Select(s => s.Trim()).ToHashSet(); cars = cars.Where(c => set.Contains(c.SpecCode ?? "")).ToList(); }
            if (!string.IsNullOrWhiteSpace(modelCode)) { var set = modelCode.Split(',').Select(s => s.Trim()).ToHashSet(); cars = cars.Where(c => set.Contains(c.ModelCode ?? "")).ToList(); }
            if (!string.IsNullOrWhiteSpace(colorCode)) { var set = colorCode.Split(',').Select(s => s.Trim()).ToHashSet(); cars = cars.Where(c => set.Contains(c.ColorCode ?? "")).ToList(); }

            var vinSet = cars.Select(c => c.VIN).ToHashSet();
            // ÄIá»€U KIá»†N LĂ•I: pháº£i cĂ³ dĂ²ng lá»‡nh Ä‘Ă³ng thĂ¹ng Ä‘ang **"A"** (khĂ´ng pháº£i "A2" nhÆ° luá»“ng ná»™i bá»™).
            var rear = await (from d in db.StoRearCBDtls.Where(x => x.OrgId == t.OrgId && vinSet.Contains(x.VIN) && x.RearCBDtlStatus == "A")
                              join h in db.StoRearCBs.Where(x => x.OrgId == t.OrgId) on d.StoRearCBId equals h.Id
                              select new { d.VIN, h.StoRearCBNo, d.RearCBDtlStatus }).ToListAsync();
            rear = rear.Where(x => !string.IsNullOrEmpty(x.StoRearCBNo)).ToList();          // `is not null`
            if (!string.IsNullOrWhiteSpace(stoRearCBNo))
            { var k = stoRearCBNo.Trim().ToUpperInvariant(); rear = rear.Where(x => (x.StoRearCBNo ?? "").ToUpperInvariant().Contains(k)).ToList(); }

            var packingLists = await db.PackingLists.Where(p => p.OrgId == t.OrgId).Select(p => new { p.PLNo, p.LcNo, p.PortCode }).ToListAsync();
            var tkhqs = await db.CtTkhqs.Where(k => k.OrgId == t.OrgId).Select(k => new { k.DeclarationNo, k.OpenDate }).ToListAsync();

            var joined = rear.Select(r =>
            {
                var cv = cars.First(c => c.VIN == r.VIN);
                var pl = packingLists.FirstOrDefault(p => p.PLNo == cv.PackingListNo);
                var kq = tkhqs.FirstOrDefault(k => k.DeclarationNo == cv.DeclarationNo);
                return new
                {
                    cvVIN = cv.VIN, cvModelCode = cv.ModelCode, cvSpecCode = cv.SpecCode, cvColorCode = cv.ColorCode,
                    cvActualSpec = cv.ActualSpec, cvEngineNo = cv.EngineNo, cvStorageCodeCurrent = cv.StorageCodeCurrent,
                    cvPackingListNo = cv.PackingListNo, ctplLCNo = pl?.LcNo, ctplPortCode = pl?.PortCode,
                    cttDeclarationNo = kq?.DeclarationNo, cttOpenDate = kq?.OpenDate,
                    ccDealerCode = cv.DealerCode, cvTypeCB = cv.TypeCB, cvLoaiThung = cv.LoaiThung,
                    ssrdStoRearCBNo = r.StoRearCBNo, ssrdRearCBDtlStatus = r.RearCBDtlStatus
                };
            }).ToList();

            var dealers = await db.Dealers.Where(d => d.OrgId == t.OrgId).Select(d => new { d.DealerCode, d.BUCode }).ToListAsync();
            bool InScope(string? dc)
            {
                if (pattern is null) return true;
                var dl = dealers.FirstOrDefault(z => z.DealerCode == dc);
                return dl is not null && (dl.BUCode ?? "").ToUpperInvariant().StartsWith(pattern);
            }
            var outOfScopeCount = joined.Count(x => !InScope(x.ccDealerCode));
            if (enforceBuScope == "1") joined = joined.Where(x => InScope(x.ccDealerCode)).ToList();

            joined = joined.OrderBy(x => x.cvVIN, StringComparer.Ordinal).ToList();
            var myCount = joined.Count;
            var items = joined.Skip(start).Take(count).ToList();

            return Results.Ok(new
            {
                myCount, recordStart = start, recordCount = count, count = items.Count, items,
                coreRule = "StoRearCBNo is not null VĂ€ RearCBDtlStatus in ('A').",
                siblingDiff = "KHĂC #B47 (YCVT ná»™i bá»™) vá»‘n Ä‘Ă²i RearrangeDtlStatus in ('A2') â€” hai luá»“ng anh em Cá» Ă khĂ¡c tráº¡ng thĂ¡i tiá»n Ä‘á», khĂ´ng Ä‘Æ°á»£c Ä‘á»“ng bá»™ hoĂ¡.",
                joinNote = "Nguá»“n viáº¿t left join nhÆ°ng where cĂ³ 'is not null' â‡’ INNER JOIN thá»±c cháº¥t.",
                outOfScopeCount, buScopeEnforced = enforceBuScope == "1",
                rbacQuirk = "@strBUPatternOfUser khai bao nhung KHONG DUNG trong SQL nguon - ca thu NAM lien tiep (#B45/#B46/#B47/#B48/#B50)."
            });
        }).RequireAuthorization();

        app.MapGet("/api/vins/for-rear-trans-req", async (
            AppDbContext db, ITenantContext t,
            string? vin, string? specCode, string? modelCode, string? colorCode,
            string? storageRearrangeNo, string? buPattern, string? enforceBuScope,
            int? recordStart, int? recordCount) =>
        {
            var start = recordStart ?? 0;
            var count = recordCount ?? 200;
            var pattern = string.IsNullOrWhiteSpace(buPattern) ? null : buPattern.Trim().TrimEnd('%').ToUpperInvariant();

            var cars = await db.CarVinMasters.Where(c => c.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            string? U(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim().ToUpperInvariant();
            var fVin = U(vin);
            if (fVin is not null) cars = cars.Where(c => c.VIN.ToUpperInvariant().Contains(fVin)).ToList();
            if (!string.IsNullOrWhiteSpace(specCode)) { var set = specCode.Split(',').Select(s => s.Trim()).ToHashSet(); cars = cars.Where(c => set.Contains(c.SpecCode ?? "")).ToList(); }
            if (!string.IsNullOrWhiteSpace(modelCode)) { var set = modelCode.Split(',').Select(s => s.Trim()).ToHashSet(); cars = cars.Where(c => set.Contains(c.ModelCode ?? "")).ToList(); }
            if (!string.IsNullOrWhiteSpace(colorCode)) { var set = colorCode.Split(',').Select(s => s.Trim()).ToHashSet(); cars = cars.Where(c => set.Contains(c.ColorCode ?? "")).ToList(); }

            var vinSet = cars.Select(c => c.VIN).ToHashSet();
            // ÄIá»€U KIá»†N LĂ•I: pháº£i cĂ³ dĂ²ng lá»‡nh Ä‘iá»u chuyá»ƒn Ä‘ang "A2" (left join + is not null = inner join).
            var rear = await (from d in db.StorageRearrangeDetails.Where(x => x.OrgId == t.OrgId && vinSet.Contains(x.VIN) && x.RearrangeDtlStatus == "A2")
                              join h in db.StorageRearranges.Where(x => x.OrgId == t.OrgId) on d.StorageRearrangeId equals h.Id
                              select new { d.VIN, StorageRearrangeNo = h.SCNo, d.RearrangeDtlStatus }).ToListAsync();
            if (!string.IsNullOrWhiteSpace(storageRearrangeNo))
            { var k = storageRearrangeNo.Trim().ToUpperInvariant(); rear = rear.Where(x => (x.StorageRearrangeNo ?? "").ToUpperInvariant().Contains(k)).ToList(); }
            rear = rear.Where(x => !string.IsNullOrEmpty(x.StorageRearrangeNo)).ToList();   // `is not null`

            var packingLists = await db.PackingLists.Where(p => p.OrgId == t.OrgId).Select(p => new { p.PLNo, p.LcNo, p.PortCode }).ToListAsync();

            var joined = rear.Select(r =>
            {
                var cv = cars.First(c => c.VIN == r.VIN);
                var pl = packingLists.FirstOrDefault(p => p.PLNo == cv.PackingListNo);
                return new
                {
                    cvVIN = cv.VIN, cvModelCode = cv.ModelCode, cvSpecCode = cv.SpecCode, cvColorCode = cv.ColorCode,
                    cvActualSpec = cv.ActualSpec, cvStorageCodeCurrent = cv.StorageCodeCurrent,
                    cvPackingListNo = cv.PackingListNo, ctplLCNo = pl?.LcNo, ctplPortCode = pl?.PortCode,
                    ccDealerCode = cv.DealerCode,
                    ssrdStorageRearrangeNo = r.StorageRearrangeNo, ssrdRearrangeDtlStatus = r.RearrangeDtlStatus
                };
            }).ToList();

            // Pháº¡m vi BU â€” nguá»“n KHĂ”NG dĂ¹ng `@strBUPatternOfUser`: Ä‘o Ä‘Æ°á»£c, chá»‰ lá»c khi báº­t cá».
            var dealers = await db.Dealers.Where(d => d.OrgId == t.OrgId).Select(d => new { d.DealerCode, d.BUCode }).ToListAsync();
            bool InScope(string? dealerCode)
            {
                if (pattern is null) return true;
                var dl = dealers.FirstOrDefault(z => z.DealerCode == dealerCode);
                return dl is not null && (dl.BUCode ?? "").ToUpperInvariant().StartsWith(pattern);
            }
            var outOfScopeCount = joined.Count(x => !InScope(x.ccDealerCode));
            if (enforceBuScope == "1") joined = joined.Where(x => InScope(x.ccDealerCode)).ToList();

            // `order by cv.VIN`; `MyCount` Ä‘áº¿m trĂªn báº£ng CUá»I (sau má»i Ä‘iá»u kiá»‡n).
            joined = joined.OrderBy(x => x.cvVIN, StringComparer.Ordinal).ToList();
            var myCount = joined.Count;
            var items = joined.Skip(start).Take(count).ToList();

            return Results.Ok(new
            {
                myCount, recordStart = start, recordCount = count, count = items.Count, items,
                coreRule = "Chá»‰ táº¡o YCVT Ná»™i bá»™ cho Lá»‡nh Ä‘iá»u chuyá»ƒn A2 (chĂº thĂ­ch nguá»“n 20170425): RearrangeDtlStatus in ('A2') + StorageRearrangeNo is not null.",
                joinNote = "Nguá»“n viáº¿t left join nhÆ°ng where cĂ³ 'is not null' â‡’ INNER JOIN thá»±c cháº¥t â€” xe khĂ´ng cĂ³ lá»‡nh Ä‘iá»u chuyá»ƒn A2 thĂ¬ KHĂ”NG ra.",
                outOfScopeCount, buScopeEnforced = enforceBuScope == "1",
                rbacQuirk = "@strBUPatternOfUser khai bao nhung KHONG DUNG trong SQL nguon (ca thu ba lien tiep: #B45, #B46, #B47) => man khong loc pham vi BU. CAN NGHIEP VU/BAO MAT CHOT."
            });
        }).RequireAuthorization();

        app.MapGet("/api/vins/for-insurance-req", async (
            AppDbContext db, ITenantContext t,
            string? vin, string? specCode, string? modelCode, string? colorCode, string? carId,
            string? refOrdType, string? refOrdNo, DateTime? createdDateLimit,
            string? buPattern, string? enforceBuScope, int? recordStart, int? recordCount) =>
        {
            var start = recordStart ?? 0;
            var count = recordCount ?? 200;
            var pattern = string.IsNullOrWhiteSpace(buPattern) ? null : buPattern.Trim().TrimEnd('%').ToUpperInvariant();

            // `#tbl_Car_VIN_Filter` â€” lá»c trĂªn `Car_VIN` (+ `left join Car_Car`, MiniHTC gá»™p má»™t báº£ng).
            var cars = await db.CarVinMasters.Where(c => c.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            string? U(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim().ToUpperInvariant();
            var fVin = U(vin); var fCar = U(carId);
            if (fVin is not null) cars = cars.Where(c => c.VIN.ToUpperInvariant().Contains(fVin)).ToList();
            if (fCar is not null) cars = cars.Where(c => c.VIN.ToUpperInvariant().Contains(fCar)).ToList();
            if (!string.IsNullOrWhiteSpace(specCode)) { var set = specCode.Split(',').Select(s => s.Trim()).ToHashSet(); cars = cars.Where(c => set.Contains(c.SpecCode ?? "")).ToList(); }
            if (!string.IsNullOrWhiteSpace(modelCode)) { var set = modelCode.Split(',').Select(s => s.Trim()).ToHashSet(); cars = cars.Where(c => set.Contains(c.ModelCode ?? "")).ToList(); }
            if (!string.IsNullOrWhiteSpace(colorCode)) { var set = colorCode.Split(',').Select(s => s.Trim()).ToHashSet(); cars = cars.Where(c => set.Contains(c.ColorCode ?? "")).ToList(); }

            var vinSet = cars.Select(c => c.VIN).ToHashSet();
            var ordNo = U(refOrdNo);
            bool MatchNo(string? no) => ordNo is null || (no ?? "").ToUpperInvariant().Contains(ordNo);
            // Äiá»u kiá»‡n `CreatedDate >= @CreatedDateLimit` KHĂ”NG Ă¡p trá»« khi ngÆ°á»i gá»i truyá»n má»‘c tháº­t (lá»—i 1).
            bool AfterLimit(DateTime? created) => createdDateLimit is null || (created is not null && created >= createdDateLimit);

            var rows = new List<InsReqVinRow>();
            var want = U(refOrdType);

            // 1) CARTRANSPORT â€” lá»‡nh xuáº¥t xe.
            if (want is null || want == "CARTRANSPORT")
            {
                var q = await (from d in db.DeliveryOrderCars.Where(x => x.OrgId == t.OrgId && vinSet.Contains(x.Vin) && x.ConfirmStatus != "R" && x.ConfirmStatus != "C")
                               join h in db.DeliveryOrders.Where(x => x.OrgId == t.OrgId && x.Status != "R" && x.Status != "C") on d.DoId equals h.Id
                               select new { d.Vin, RefOrdNo = h.DoNo, DtlStatus = d.ConfirmStatus, h.CreatedAt, d.StorageCode }).ToListAsync();
                rows.AddRange(q.Where(x => MatchNo(x.RefOrdNo) && AfterLimit(x.CreatedAt))
                    .Select(x => new InsReqVinRow(x.Vin, "CARTRANSPORT", x.RefOrdNo, x.DtlStatus, x.CreatedAt, null, x.StorageCode)));
            }
            // 2) CARRETRIEVE â€” thu há»“i xe.
            if (want is null || want == "CARRETRIEVE")
            {
                var q = await db.CarRetrieves.Where(x => x.OrgId == t.OrgId && vinSet.Contains(x.Vin)
                            && x.RetrieveDtlStatus != "R" && x.RetrieveDtlStatus != "C")
                    .Select(x => new { x.Vin, x.RetrieveOrderNo, x.RetrieveDtlStatus, x.DealerCode }).ToListAsync();
                rows.AddRange(q.Where(x => MatchNo(x.RetrieveOrderNo))
                    .Select(x => new InsReqVinRow(x.Vin, "CARRETRIEVE", x.RetrieveOrderNo, x.RetrieveDtlStatus, null, x.DealerCode, null)));
            }
            // 3) STORAGEREARRANGE â€” Ä‘iá»u chuyá»ƒn ná»™i bá»™.
            if (want is null || want == "STORAGEREARRANGE")
            {
                var q = await (from d in db.StorageRearrangeDetails.Where(x => x.OrgId == t.OrgId && vinSet.Contains(x.VIN) && x.RearrangeDtlStatus != "R" && x.RearrangeDtlStatus != "C")
                               join h in db.StorageRearranges.Where(x => x.OrgId == t.OrgId) on d.StorageRearrangeId equals h.Id
                               select new { d.VIN, StorageRearrangeNo = h.SCNo, d.RearrangeDtlStatus }).ToListAsync();
                rows.AddRange(q.Where(x => MatchNo(x.StorageRearrangeNo))
                    .Select(x => new InsReqVinRow(x.VIN, "STORAGEREARRANGE", x.StorageRearrangeNo, x.RearrangeDtlStatus, null, null, null)));
            }
            // 4) STORAGEREARRCB â€” Ä‘iá»u chuyá»ƒn Ä‘Ă³ng thĂ¹ng.
            if (want is null || want == "STORAGEREARRCB")
            {
                var q = await (from d in db.StoRearCBDtls.Where(x => x.OrgId == t.OrgId && vinSet.Contains(x.VIN) && x.RearCBDtlStatus != "R" && x.RearCBDtlStatus != "C")
                               join h in db.StoRearCBs.Where(x => x.OrgId == t.OrgId) on d.StoRearCBId equals h.Id
                               select new { d.VIN, h.StoRearCBNo, d.RearCBDtlStatus }).ToListAsync();
                rows.AddRange(q.Where(x => MatchNo(x.StoRearCBNo))
                    .Select(x => new InsReqVinRow(x.VIN, "STORAGEREARRCB", x.StoRearCBNo, x.RearCBDtlStatus, null, null, null)));
            }

            // Pháº¡m vi BU: nguá»“n KHĂ”NG dĂ¹ng `@strBUPatternOfUser` (lá»—i 2) â€” Ä‘o Ä‘Æ°á»£c, chá»‰ lá»c khi báº­t cá».
            var dealers = await db.Dealers.Where(d => d.OrgId == t.OrgId).Select(d => new { d.DealerCode, d.BUCode }).ToListAsync();
            var carDealer = cars.ToDictionary(c => c.VIN, c => c.DealerCode);
            bool InScope(string v)
            {
                if (pattern is null) return true;
                var dc = carDealer.TryGetValue(v, out var x) ? x : null;
                var dl = dealers.FirstOrDefault(z => z.DealerCode == dc);
                return dl is not null && (dl.BUCode ?? "").ToUpperInvariant().StartsWith(pattern);
            }
            var outOfScopeCount = rows.Count(r => !InScope(r.Vin));
            if (enforceBuScope == "1") rows = rows.Where(r => InScope(r.Vin)).ToList();

            var myCount = rows.Count;
            var items = rows.Skip(start).Take(count).ToList();
            return Results.Ok(new
            {
                myCount, recordStart = start, recordCount = count, count = items.Count, items,
                refOrdTypes = new[] { "CARTRANSPORT", "CARRETRIEVE", "STORAGEREARRANGE", "STORAGEREARRCB" },
                outOfScopeCount, buScopeEnforced = enforceBuScope == "1",
                sourceBugs = new[]
                {
                    "@CreatedDateLimit KHONG BAO GIO duoc thay o nguon (khong Replace, khong trong param list, lai boc nhay don) => 4 khoi chung tu hong/tra rong. Port BO dieu kien; truyen createdDateLimit de ap moc that.",
                    "@strBUPatternOfUser khai bao nhung KHONG DUNG trong SQL => nguon khong loc pham vi BU. Port do bang outOfScopeCount, bat loc bang enforceBuScope=1.",
                    "Client SalesService.cs:14541 go thua '@': RetrieveOrderNo like '%@<so>%' => tim theo so chung tu khong bao gio ra LENH THU HOI. Port theo y dinh (bo '@')."
                }
            });
        }).RequireAuthorization();
    }
}

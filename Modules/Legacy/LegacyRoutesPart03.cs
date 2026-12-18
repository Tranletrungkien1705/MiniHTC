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
    internal static void MapLegacyPart03(this WebApplication app)
    {
        app.MapGet("/api/docreqs/search-tcg", async (
            AppDbContext db, ITenantContext t,
            string? drTcgListCode, string? drTcgListStatus, DateTime? createdFrom, DateTime? createdTo,
            string? carId, string? vin, string? drTcgDtlStatus,
            string? buPattern, string? enforceBuScope, int? recordStart, int? recordCount) =>
        {
            var start = recordStart ?? 0;
            var count = recordCount ?? 200;
            var pattern = string.IsNullOrWhiteSpace(buPattern) ? null : buPattern.Trim().TrimEnd('%').ToUpperInvariant();

            // Luá»“ng TCG náº±m cĂ¹ng báº£ng vá»›i ÄNGT thÆ°á»ng, phĂ¢n biá»‡t báº±ng `TypeCRR` (ná»£ mĂ´ hĂ¬nh Ä‘Ă£ ghi á»Ÿ #B40).
            var heads = await db.DocReqs.Where(x => x.OrgId == t.OrgId && x.TypeCRR == "DEALERTCG").AsNoTracking().ToListAsync();
            if (!string.IsNullOrWhiteSpace(drTcgListCode))
            { var k = drTcgListCode.Trim().ToUpperInvariant(); heads = heads.Where(h => h.DocReqNo.ToUpperInvariant().Contains(k)).ToList(); }
            if (!string.IsNullOrWhiteSpace(drTcgListStatus))
            { var set = drTcgListStatus.Split(',').Select(s => s.Trim()).Where(s => s.Length > 0).ToHashSet(); heads = heads.Where(h => set.Contains(h.Status)).ToList(); }
            if (createdFrom is not null) heads = heads.Where(h => h.CreatedAt >= createdFrom).ToList();
            if (createdTo is not null) heads = heads.Where(h => h.CreatedAt <= createdTo).ToList();

            var headIds = heads.Select(h => h.Id).ToList();
            var dtls = await db.DocReqCars.Where(x => x.OrgId == t.OrgId && headIds.Contains(x.DocReqId)).AsNoTracking().ToListAsync();
            if (!string.IsNullOrWhiteSpace(vin))
            { var k = vin.Trim().ToUpperInvariant(); dtls = dtls.Where(x => x.Vin.ToUpperInvariant().Contains(k)).ToList(); }
            if (!string.IsNullOrWhiteSpace(drTcgDtlStatus)) dtls = dtls.Where(x => x.DRDtlStatus == drTcgDtlStatus.Trim()).ToList();

            // `inner join Car_VIN` â€” VIN chÆ°a khai bá»‹ LOáº I.
            var vinKeys = dtls.Select(x => x.Vin).Distinct().ToList();
            var cars = await db.CarVinMasters.Where(c => c.OrgId == t.OrgId && vinKeys.Contains(c.VIN)).AsNoTracking().ToListAsync();
            var known = cars.Select(c => c.VIN).ToHashSet();
            var droppedNoCarVin = dtls.Count(x => !known.Contains(x.Vin));
            dtls = dtls.Where(x => known.Contains(x.Vin)).ToList();
            if (!string.IsNullOrWhiteSpace(carId))
            { var k = carId.Trim().ToUpperInvariant(); dtls = dtls.Where(x => x.Vin.ToUpperInvariant().Contains(k)).ToList(); }

            // Pháº¡m vi BU: nguá»“n dĂ¹ng LEFT JOIN â‡’ **khĂ´ng loáº¡i**. Äo sá»‘ dĂ²ng láº½ ra bá»‹ loáº¡i; chá»‰ lá»c khi báº­t cá».
            var dealers = await db.Dealers.Where(d => d.OrgId == t.OrgId).Select(d => new { d.DealerCode, d.BUCode }).ToListAsync();
            bool InScope(string? dealerCode)
            {
                if (pattern is null) return true;
                var dl = dealers.FirstOrDefault(x => x.DealerCode == dealerCode);
                return dl is not null && (dl.BUCode ?? "").ToUpperInvariant().StartsWith(pattern);
            }
            var carDealer = cars.ToDictionary(c => c.VIN, c => c.DealerCode);
            var outOfScopeCount = dtls.Count(x => !InScope(carDealer.TryGetValue(x.Vin, out var dc) ? dc : null));
            if (enforceBuScope == "1")
                dtls = dtls.Where(x => InScope(carDealer.TryGetValue(x.Vin, out var dc) ? dc : null)).ToList();

            // PhĂ¢n trang trĂªn `distinct DRTCGListCode`, `order by DRTCGListCode`; MyCount Ä‘áº¿m TRÆ¯á»C khi cáº¯t.
            var keptHeadIds = dtls.Select(x => x.DocReqId).ToHashSet();
            heads = heads.Where(h => keptHeadIds.Contains(h.Id)).ToList();
            var orderedNos = heads.Select(h => h.DocReqNo).Distinct().OrderBy(x => x, StringComparer.Ordinal).ToList();
            var myCount = orderedNos.Count;
            var pageNos = orderedNos.Skip(start).Take(count).ToHashSet();
            heads = heads.Where(h => pageNos.Contains(h.DocReqNo)).ToList();
            var pageIds = heads.Select(h => h.Id).ToHashSet();
            dtls = dtls.Where(x => pageIds.Contains(x.DocReqId)).ToList();

            var items = dtls.Select(x =>
            {
                var h = heads.First(z => z.Id == x.DocReqId);
                var cv = cars.First(c => c.VIN == x.Vin);
                return new
                {
                    drTcgListCode = h.DocReqNo, drTcgListStatus = h.Status, cdrtcglCreatedDate = h.CreatedAt,
                    cdrtcgdVIN = x.Vin, drTcgDtlStatus = x.DRDtlStatus,
                    x.CancelDate, x.CancelBy, x.Remark, x.ApprovedDate1, x.ApprovedBy1, x.ApprovedDate2, x.ApprovedBy2,
                    cvModelCode = cv.ModelCode, cvSpecCode = cv.SpecCode, cvColorCode = cv.ColorCode,
                    ccDealerCode = cv.DealerCode
                };
            }).ToList();

            return Results.Ok(new
            {
                myCount, recordStart = start, recordCount = count, count = items.Count, items,
                droppedNoCarVin,
                outOfScopeCount, buScopeEnforced = enforceBuScope == "1",
                rbacQuirk = "Nguá»“n dĂ¹ng LEFT JOIN Mst_Dealer nhÆ°ng chĂº thĂ­ch ghi 'Must inner join to filter AbilityOfUser' â‡’ pháº¡m vi BU KHĂ”NG lá»c Ä‘Æ°á»£c. Port giá»¯ Ä‘Ăºng nguá»“n; báº­t enforceBuScope=1 Ä‘á»ƒ lá»c theo Ă½ Ä‘á»‹nh trong chĂº thĂ­ch. Cáº¦N NGHIá»†P Vá»¤ CHá»T.",
                filterShapes = "LIKE: DRTCGListCode/VIN/CarId Â· 'in': DRTCGListStatus Â· '=': DRTCGDtlStatus Â· khoáº£ng: CreatedDate",
                joinNote = "inner join Car_VIN â‡’ VIN chÆ°a khai bá»‹ LOáº I; Ä‘iá»u kiá»‡n ConfirmStatus not in ('R','C') náº±m TRONG má»‡nh Ä‘á» on, khĂ´ng loáº¡i cáº£ xe."
            });
        }).RequireAuthorization();

        app.MapPost("/api/docreqs/{no}/cars/delete-tcg", async (string no, CdrCancelDto dto,
            AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim().ToUpperInvariant();
            // `..._TableDetailBeBlank`
            var vins = (dto.Vins ?? new()).Where(v => !string.IsNullOrWhiteSpace(v))
                .Select(v => v.Trim().ToUpperInvariant()).ToList();
            if (vins.Count == 0) return Results.BadRequest(new { error = "Car_DocReqTCGDtlDelete_ByDealer_TableDetailBeBlank", message = "ChÆ°a chá»n xe nĂ o Ä‘á»ƒ xoĂ¡." });
            // `..._DuplicateKeyDetail`
            var dup = vins.GroupBy(v => v).FirstOrDefault(g => g.Count() > 1);
            if (dup != null) return Results.BadRequest(new { error = "Car_DocReqTCGDtlDelete_ByDealer_DuplicateKeyDetail", vin = dup.Key, message = $"VIN {dup.Key} bá»‹ trĂ¹ng trong danh sĂ¡ch!" });
            vins = vins.Distinct().ToList();

            var d = await db.DocReqs.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DocReqNo == no);
            if (d is null) return Results.NotFound(new { error = "CommonAppData_Car_DocReqDtlNotFound", no });
            // `myCar_CheckCar_DocReqTCGList(â€¦, Flag.Active, Stage.Pending)` â€” theo CODE lĂ  "P", khĂ´ng pháº£i "C".
            if (d.Status != "P")
                return Results.BadRequest(new
                {
                    error = "CommonAppData_Car_DocReqDtl_DRDtlStatusNotMatched",
                    message = $"Äá» nghá»‹ TCG Ä‘ang á»Ÿ '{d.Status}' â€” chá»‰ xoĂ¡ Ä‘Æ°á»£c khi Ä‘ang chá» duyá»‡t 'P'.",
                    guard = "myCar_CheckCar_DocReqTCGList(Stage.Pending)",
                    sourceQuirk = "ChĂº thĂ­ch nguá»“n viáº¿t 'chá»‰ xĂ³a Äá» nghá»‹ á»Ÿ tráº¡ng thĂ¡i C' nhÆ°ng THAM Sá» thá»±c lĂ  Stage.Pending â€” port theo CODE."
                });

            var lines = await db.DocReqCars.Where(x => x.OrgId == t.OrgId && x.DocReqId == d.Id && vins.Contains(x.Vin)).ToListAsync();
            foreach (var vin in vins)
            {
                // `myCar_CheckCar_DocReqTCGDtl(â€¦, Flag.Active, Stage.Pending)`
                var line = lines.FirstOrDefault(x => x.Vin == vin);
                if (line is null) return Results.BadRequest(new { error = "CommonAppData_Car_DocReqDtlNotFound", vin, message = $"Xe {vin} khĂ´ng náº±m trong Ä‘á» nghá»‹ {no}." });
                if (line.DRDtlStatus != "P")
                    return Results.BadRequest(new { error = "CommonAppData_Car_DocReqDtl_DRDtlStatusNotMatched", vin, message = $"Xe {vin} Ä‘ang á»Ÿ '{line.DRDtlStatus}' â€” luá»“ng TCG chá»‰ xoĂ¡ Ä‘Æ°á»£c dĂ²ng Ä‘ang 'P'.", note = "KhĂ¡c luá»“ng thÆ°á»ng: á»Ÿ Ä‘Ă³ pháº£i HUá»¶ vá» 'C' trÆ°á»›c rá»“i má»›i xoĂ¡ (#B31)." });
            }

            db.DocReqCars.RemoveRange(lines);
            await db.SaveChangesAsync();

            // "Ká»¹ thuáº­t lá»c ngÆ°á»£c": háº¿t dĂ²ng thĂ¬ xoĂ¡ luĂ´n Ä‘áº§u Ä‘á» nghá»‹.
            var remain = await db.DocReqCars.CountAsync(x => x.OrgId == t.OrgId && x.DocReqId == d.Id);
            var headerDeleted = false;
            string? headerStatusNew = null;
            if (remain == 0) { db.DocReqs.Remove(d); await db.SaveChangesAsync(); headerDeleted = true; }
            else
            {
                // `SetStatusCar_DocReqTCGList_New20181119(â€¦)` táº¡i `:85481` â€” cĂ¹ng hĂ m rollup cá»§a #B40.
                var allDtl = await db.DocReqCars.Where(x => x.OrgId == t.OrgId && x.DocReqId == d.Id)
                    .Select(x => x.DRDtlStatus).ToListAsync();
                headerStatusNew = RollupDocReqTcgListStatus(allDtl);
                if (headerStatusNew is not null) { d.Status = headerStatusNew; await db.SaveChangesAsync(); }
            }

            return Results.Ok(new
            {
                requestNo = no, deleted = vins.Count, vins, remainingCars = remain, headerDeleted,
                headerStatus = headerDeleted ? null : d.Status, headerStatusChanged = headerStatusNew is not null,
                rbacNote = "myCommon_CheckHTCDirect á»Ÿ nguá»“n Bá» COMMENT â€” khĂ´ng port (lá»‡nh ByDealer).",
                headerDeleteRule = "Nguá»“n xoĂ¡ luĂ´n Car_DocReqTCGList khi khĂ´ng cĂ²n Car_DocReqTCGDtl tÆ°Æ¡ng á»©ng."
            });
        }).RequireAuthorization();

        app.MapPost("/api/docreqs/{no}/edit-support", async (string no, DocReqSupportDto dto, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim().ToUpperInvariant();
            var d = await db.DocReqs.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DocReqNo == no);
            if (d is null) return Results.NotFound(new { error = "CommonAppData_DocReqNotFound", no });
            var rows = (dto.Rows ?? new()).Where(r => !string.IsNullOrWhiteSpace(r.Vin)).ToList();
            if (rows.Count == 0) return Results.BadRequest(new { error = "KhĂ´ng cĂ³ dá»¯ liá»‡u Ä‘Æ°á»£c thay Ä‘á»•i" });
            int updated = 0; var notFound = new List<string>();
            foreach (var r in rows)
            {
                var vin = r.Vin!.Trim().ToUpperInvariant();
                var c = await db.DocReqCars.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DocReqId == d.Id && x.Vin == vin);
                if (c is null) { notFound.Add(vin); continue; }
                c.LetterRepresentationDate = r.LetterRepresentationDate; c.LetterRepresentationNo = r.LetterRepresentationNo; c.LoanSupportDay = r.LoanSupportDay;
                updated++;
            }
            await db.SaveChangesAsync();
            return Results.Ok(new { updated, notFound = notFound.Distinct().Take(20) });
        }).RequireAuthorization();


        // đŸ”´ DUYá»†T Cáº¤P 1 á»Ÿ HEADER â€” `CarDocReqApprove1_New20181119` (Biz.HTC.WH.cs:82296-82380). VĂ o tá»« "P".
        //    â ï¸ Luáº­t ráº½ nhĂ¡nh theo LOáº I Äá»€ NGHá»: `TypeCRR == "NORMAL"` â‡’ **nháº£y tháº³ng "A2"** vĂ  ghi luĂ´n
        //    ApprovedDate2/By2 (Ä‘á» nghá»‹ thÆ°á»ng duyá»‡t má»™t láº§n lĂ  xong); loáº¡i khĂ¡c chá»‰ lĂªn "A1", cĂ²n pháº£i
        //    duyá»‡t cáº¥p 2 **theo Tá»ªNG XE**. Port cÅ© cĂ³ submit/complete pháº³ng â€” máº¥t háº³n nhĂ¡nh nĂ y.
        app.MapPost("/api/docreqs/{no}/approve1", async (string no, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            no = no.Trim().ToUpperInvariant();
            var d = await db.DocReqs.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DocReqNo == no);
            if (d is null) return Results.NotFound(new { error = "CommonAppData_DocReqNotFound", no });
            if (d.Status != "P") return Results.BadRequest(new { error = "CommonAppData_DRListStatusNotMatched", message = "Chá»‰ duyá»‡t cáº¥p 1 Ä‘á» nghá»‹ Ä‘ang chá» duyá»‡t (P)." });
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var now = DateTime.Now;
            d.ApprovedDate1 = now; d.ApprovedBy1 = who;
            if (string.Equals(d.TypeCRR, "NORMAL", StringComparison.OrdinalIgnoreCase))
            { d.Status = "A2"; d.ApprovedDate2 = now; d.ApprovedBy2 = who; }
            else d.Status = "A1";
            // DĂ²ng Ä‘i theo header á»Ÿ bÆ°á»›c nĂ y (nguá»“n duyá»‡t cáº¥p 2 vĂ o tá»« "A1" cá»§a DĂ’NG).
            foreach (var c in await db.DocReqCars.Where(x => x.OrgId == t.OrgId && x.DocReqId == d.Id && x.DRDtlStatus == "P").ToListAsync())
                c.DRDtlStatus = d.Status;
            await db.SaveChangesAsync();
            return Results.Ok(new { d.DocReqNo, status = d.Status, d.TypeCRR, oneStep = d.Status == "A2" });
        }).RequireAuthorization();


        // đŸ”´ HUá»¶ Cáº¢ Äá»€ NGHá» â€” `CarDocReqListCancel_New20181119` (Biz.HTC.WH.cs:84912-85170).
        // KhĂ¡c háº³n huá»· tá»«ng xe: chá»‰ vĂ o tá»« **"P"** (Ä‘á» nghá»‹ chÆ°a duyá»‡t), vĂ  **lan tráº¡ng thĂ¡i "C" xuá»‘ng Má»ŒI dĂ²ng**.
        app.MapPost("/api/docreqs/{no}/cancel", async (string no, DocReqCarActionDto? dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            no = no.Trim().ToUpperInvariant();
            var d = await db.DocReqs.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DocReqNo == no);
            if (d is null) return Results.NotFound(new { error = "CommonAppData_DocReqNotFound", no });
            if (d.Status != "P") return Results.BadRequest(new { error = "CommonAppData_DRListStatusNotMatched", message = "Chá»‰ huá»· Ä‘Æ°á»£c Ä‘á» nghá»‹ Ä‘ang chá» duyá»‡t (P)." });
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";

            // đŸ”´ RBAC theo NGÆ¯á»œI Táº O, khĂ´ng theo Ä‘áº¡i lĂ½ ghi trĂªn Ä‘á» nghá»‹: nguá»“n láº¥y `CreatedBy` â†’ Ä‘áº¡i lĂ½ cá»§a
            //    ngÆ°á»i Ä‘Ă³ â†’ `myCommon_CheckAccessDealerData(BUPattern, BUCode)`. NguyĂªn vÄƒn comment nguá»“n:
            //    "Äáº¡i lĂ½ Ä‘Æ°á»£c Há»§y Ä‘á» nghá»‹ do Äáº¡i lĂ½ táº¡o ra. KhĂ´ng Ä‘Æ°á»£c há»§y Ä‘á» nghá»‹ do HTC táº¡o há»™".
            //    â ï¸ MiniHTC chÆ°a cĂ³ táº§ng BUPattern/ability â‡’ táº¡m kiá»ƒm báº±ng chĂ­nh ngÆ°á»i táº¡o; Ä‘Ă£ ghi ná»£ RBAC.
            if (!string.IsNullOrWhiteSpace(d.CreatedBy) && !string.Equals(d.CreatedBy, who, StringComparison.OrdinalIgnoreCase))
                return Results.BadRequest(new { error = $"Äá» nghá»‹ do '{d.CreatedBy}' táº¡o â€” báº¡n khĂ´ng huá»· Ä‘Æ°á»£c Ä‘á» nghá»‹ ngÆ°á»i khĂ¡c táº¡o há»™." });

            var cars = await db.DocReqCars.Where(x => x.OrgId == t.OrgId && x.DocReqId == d.Id).ToListAsync();
            var vins = cars.Select(x => x.Vin).ToList();

            // Huá»· Ä‘á» nghá»‹ NORMAL thĂ¬ pháº£i huá»· Ä‘á» nghá»‹ SPECIAL cá»§a cĂ¹ng xe TRÆ¯á»C (nguá»“n kiá»ƒm tá»«ng VIN).
            if (string.Equals(d.TypeCRR, "NORMAL", StringComparison.OrdinalIgnoreCase))
            {
                var specialIds = db.DocReqs.Where(x => x.OrgId == t.OrgId && x.TypeCRR == "SPECIAL" && x.Id != d.Id).Select(x => x.Id);
                var blocked = await db.DocReqCars.Where(x => x.OrgId == t.OrgId && vins.Contains(x.Vin) && specialIds.Contains(x.DocReqId))
                    .Select(x => x.Vin).FirstOrDefaultAsync();
                if (blocked != null)
                    return Results.BadRequest(new { error = "CarDocReqListCancel_ExistAnotherSpecial", vin = blocked, message = $"Xe {blocked} cĂ²n Ä‘á» nghá»‹ loáº¡i Ä‘áº·c biá»‡t â€” pháº£i huá»· Ä‘á» nghá»‹ Ä‘áº·c biá»‡t trÆ°á»›c." });
            }
            // Guard háº¡ nguá»“n: Ä‘á» nghá»‹ giáº£i cháº¥p (ReqDMNo) vĂ  Ä‘á» nghá»‹ hoĂ¡ Ä‘Æ¡n (ReqIVNo).
            var dm = await db.RedeemRequestLines.Where(x => x.OrgId == t.OrgId && vins.Contains(x.VIN!)).Select(x => x.VIN).FirstOrDefaultAsync();
            if (dm != null) return Results.BadRequest(new { error = "CarDocReqListCancel_ExistRedeem", vin = dm, message = $"Xe {dm} Ä‘Ă£ cĂ³ Ä‘á» nghá»‹ giáº£i cháº¥p â€” khĂ´ng huá»· Ä‘Æ°á»£c Ä‘á» nghá»‹ há»“ sÆ¡." });
            var iv = await db.RedeemInvoiceRequestLines.Where(x => x.OrgId == t.OrgId && vins.Contains(x.VIN!)).Select(x => x.VIN).FirstOrDefaultAsync();
            if (iv != null) return Results.BadRequest(new { error = "CarDocReqListCancel_ExistRDInvoice", vin = iv, message = $"Xe {iv} Ä‘Ă£ cĂ³ Ä‘á» nghá»‹ hoĂ¡ Ä‘Æ¡n â€” khĂ´ng huá»· Ä‘Æ°á»£c Ä‘á» nghá»‹ há»“ sÆ¡." });

            var now = DateTime.Now;
            d.Status = "C"; d.CancelDate = now; d.CancelBy = who;
            // Nguá»“n lan xuá»‘ng Má»ŒI dĂ²ng báº±ng má»™t cĂ¢u update (khĂ´ng lá»c theo tráº¡ng thĂ¡i dĂ²ng).
            // #B45 SS12 - ghi luon CancelDate/CancelBy cho DONG (nguon Car_DocReqTCGDtl co hai cot nay)
            foreach (var c in cars) { c.DRDtlStatus = "C"; c.CancelDate = now; c.CancelBy = who; }

            // Nguá»“n gá»­i email thĂ´ng bĂ¡o khi Ä‘á» nghá»‹ do Äáº I LĂ táº¡o (`TypeCRR == DEALER`) â€” nhĂ¡nh dá»… bá»‹ bá» sĂ³t.
            var mailed = false;
            if (string.Equals(d.TypeCRR, "DEALER", StringComparison.OrdinalIgnoreCase))
            {
                db.EmailSends.Add(new EmailSend
                {
                    OrgId = t.OrgId,
                    BatchNo = "DRCANCEL" + now.ToString("yyMMddHHmmss"),
                    Email = "",
                    EmailType = "DOCREQ_CANCEL",
                    Subject = $"Huá»· Ä‘á» nghá»‹ giáº¥y tá» {d.DocReqNo}",
                    Body = $"Äá» nghá»‹ {d.DocReqNo} (Ä‘áº¡i lĂ½ {d.DealerCode}, {cars.Count} xe) Ä‘Ă£ bá»‹ huá»· bá»Ÿi {who}." + (dto?.Remark is null ? "" : $" LĂ½ do: {dto.Remark}"),
                    DealerCode = d.DealerCode,
                    Status = "0",   // hĂ ng Ä‘á»£i â€” Ä‘Ăºng cá» nguá»“n, chÆ°a gá»­i
                });
                mailed = true;
            }
            await db.SaveChangesAsync();
            return Results.Ok(new { d.DocReqNo, status = d.Status, statusName = "Huá»·", carsCancelled = cars.Count, mailQueued = mailed });
        }).RequireAuthorization();


        // đŸ”´ DUYá»†T Cáº¤P 2 / Tá»ª CHá»I / HUá»¶ â€” nguá»“n thao tĂ¡c theo **Tá»ªNG XE**, khĂ´ng theo cáº£ Ä‘á» nghá»‹:
        //    `CarDocReqDtlApprove2_New20181119` (82492) Â· `CarDocReqDtlReject_New20181119` (83426) Â·
        //    `CarDocReqDtlCancel_New20210223` (82986).
        //    â ï¸ TWIN: WS 32-bit gá»i báº£n Cancel `_New20181119`, cĂ²n **`TERP.WSHTC.64` gá»i `_New20210223`**
        //    (báº£n 64-bit lĂ  báº£n CI/CD Ä‘ang cháº¡y) â‡’ port theo `_New20210223`.
        app.MapPost("/api/docreqs/{no}/cars/{vin}/{action}", async (string no, string vin, string action, DocReqCarActionDto? dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            if (action is not ("approve2" or "reject" or "cancel"))
                return Results.BadRequest(new { error = "action = approve2|reject|cancel" });
            no = no.Trim().ToUpperInvariant(); vin = vin.Trim().ToUpperInvariant();
            var d = await db.DocReqs.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DocReqNo == no);
            if (d is null) return Results.NotFound(new { error = "CommonAppData_DocReqNotFound", no });
            var c = await db.DocReqCars.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DocReqId == d.Id && x.Vin == vin);
            if (c is null) return Results.NotFound(new { error = "CommonAppData_Car_DocReqDtlNotFound", no, vin });
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var now = DateTime.Now;

            if (action == "approve2")
            {
                // đŸ”´ Luá»“ng TCG dĂ¹ng hĂ m RIĂNG `CarDocReqTCGDtlApprove2_New20181119` (Biz.HTC.WH.cs:82847-82931):
                //    vĂ o tá»« **"P"** (khĂ´ng pháº£i "A1") rá»“i lĂªn tháº³ng "A2", vĂ  ghi **Cáº¢ Bá»N** cá»™t duyá»‡t cĂ¹ng lĂºc â€”
                //    duyá»‡t má»™t láº§n lĂ  qua cáº£ hai cáº¥p.
                //    â ï¸ Ná»£ cáº¥u trĂºc: nguá»“n Ä‘á»ƒ luá»“ng TCG á»Ÿ **báº£ng RIĂNG** `Car_DocReqTCGList`/`Car_DocReqTCGDtl`
                //    (cá»™t tráº¡ng thĂ¡i `DRTCGDtlStatus`), MiniHTC Ä‘ang gá»™p chung vĂ  phĂ¢n biá»‡t báº±ng `TypeCRR`.
                if (string.Equals(d.TypeCRR, "DEALERTCG", StringComparison.OrdinalIgnoreCase))
                {
                    if (c.DRDtlStatus != "P") return Results.BadRequest(new { error = "CommonAppData_Car_DocReqDtl_DRDtlStatusNotMatched", message = $"Xe {vin} (luá»“ng TCG) pháº£i Ä‘ang chá» duyá»‡t (P)." });
                    c.DRDtlStatus = "A2";
                    c.ApprovedDate1 = now; c.ApprovedBy1 = who; c.ApprovedDate2 = now; c.ApprovedBy2 = who;
                    await db.SaveChangesAsync();

                    // ===== #B40 GAP â€” SIDE-EFFECT `SetStatusCar_DocReqTCGList_New20181119` (`Biz.HTC.WH.cs:82627`) =====
                    // Nguá»“n gá»i ngay sau khi ghi dĂ²ng (`:82936`) Ä‘á»ƒ **TĂNH Láº I tráº¡ng thĂ¡i Äáº¦U Ä‘á» nghá»‹** tá»« tráº¡ng thĂ¡i
                    // cá»§a Táº¤T Cáº¢ cĂ¡c dĂ²ng. Port cÅ© thiáº¿u háº³n â‡’ Ä‘áº§u Ä‘á» nghá»‹ **Ä‘á»©ng nguyĂªn tráº¡ng thĂ¡i cÅ© mĂ£i mĂ£i**,
                    // dĂ¹ má»i dĂ²ng Ä‘Ă£ duyá»‡t xong. Chuá»—i `if / else if` â€” **nhĂ¡nh Ä‘áº§u khá»›p lĂ  dá»«ng**, Ä‘Ăºng thá»© tá»±:
                    //   1. cĂ³ **Báº¤T Ká»²** dĂ²ng "A1"            â†’ "A1"   (má»™t dĂ²ng A1 tháº¯ng táº¥t cáº£)
                    //   2. `countF + countC == countAll && countF > 0` â†’ "F"
                    //   3. `countC == countAll`               â†’ "C"
                    //   4. `countP == countAll`               â†’ "P"
                    //   5. `countA2 == countAll`              â†’ "A2"
                    //   6. `countAll == countF + countA2`     â†’ "A2"
                    //   7. `else`                             â†’ **KHĂ”NG LĂ€M GĂŒ** (thĂ¢n Ä‘Ă£ bá»‹ comment sáº¡ch á»Ÿ nguá»“n)
                    var allDtl = await db.DocReqCars.Where(x => x.OrgId == t.OrgId && x.DocReqId == d.Id)
                        .Select(x => x.DRDtlStatus).ToListAsync();
                    var headerStatusNew = RollupDocReqTcgListStatus(allDtl);
                    if (headerStatusNew is not null) { d.Status = headerStatusNew; await db.SaveChangesAsync(); }
                    return Results.Ok(new
                    {
                        no, vin, status = c.DRDtlStatus, statusName = "Duyá»‡t cáº¥p 2 (TCG, má»™t bÆ°á»›c)",
                        headerStatus = d.Status, headerStatusChanged = headerStatusNew is not null,
                        rollupRule = "SetStatusCar_DocReqTCGList: A1 náº¿u cĂ³ báº¥t ká»³ dĂ²ng A1; F náº¿u F+C=All vĂ  F>0; C náº¿u toĂ n C; P náº¿u toĂ n P; A2 náº¿u toĂ n A2 hoáº·c F+A2=All; else GIá»® NGUYĂN."
                    });
                }
                // Nguá»“n: `strRequestStatusListToCheck = Stage.Approved1` â‡’ CHá»ˆ tá»« "A1".
                if (c.DRDtlStatus != "A1") return Results.BadRequest(new { error = "CommonAppData_Car_DocReqDtl_DRDtlStatusNotMatched", message = $"Xe {vin} pháº£i á»Ÿ tráº¡ng thĂ¡i duyá»‡t cáº¥p 1 (A1)." });
                c.DRDtlStatus = "A2"; c.ApprovedDate2 = now; c.ApprovedBy2 = who;
                await db.SaveChangesAsync();
                return Results.Ok(new { no, vin, status = c.DRDtlStatus, statusName = "Duyá»‡t cáº¥p 2" });
            }

            // Hai nhĂ¡nh cĂ²n láº¡i Ä‘á»u yĂªu cáº§u HEADER thuá»™c "P,A1,A2,F" (nguá»“n guard cáº£ hai táº§ng).
            if (d.Status is not ("P" or "A1" or "A2" or "F"))
                return Results.BadRequest(new { error = "CommonAppData_DRListStatusNotMatched", message = $"Äá» nghá»‹ Ä‘ang á»Ÿ tráº¡ng thĂ¡i '{d.Status}' â€” khĂ´ng thao tĂ¡c Ä‘Æ°á»£c." });

            if (action == "reject")
            {
                // đŸ”´ Nguá»“n cho tá»« chá»‘i CHá»ˆ tá»« "A2" â€” tá»©c lĂ  **tá»« chá»‘i SAU khi Ä‘Ă£ duyá»‡t cáº¥p 2**, khĂ´ng pháº£i trÆ°á»›c.
                if (c.DRDtlStatus != "A2") return Results.BadRequest(new { error = "CommonAppData_Car_DocReqDtl_DRDtlStatusNotMatched", message = $"Xe {vin} chá»‰ tá»« chá»‘i Ä‘Æ°á»£c sau khi Ä‘Ă£ duyá»‡t cáº¥p 2 (A2)." });
                c.DRDtlStatus = "R"; c.RejectDate = now; c.RejectBy = who; c.Remark = dto?.Remark;
                await db.SaveChangesAsync();
                return Results.Ok(new { no, vin, status = c.DRDtlStatus, statusName = "Tá»« chá»‘i" });
            }

            // cancel: dĂ²ng pháº£i thuá»™c "A1,A2" + 3 rĂ ng buá»™c háº¡ nguá»“n cá»§a nguá»“n.
            if (c.DRDtlStatus is not ("A1" or "A2"))
                return Results.BadRequest(new { error = "CommonAppData_Car_DocReqDtl_DRDtlStatusNotMatched", message = $"Xe {vin} chá»‰ huá»· Ä‘Æ°á»£c khi Ä‘ang á»Ÿ A1 hoáº·c A2." });
            // (1) ÄĂ£ phĂ¡t hĂ nh hoĂ¡ Ä‘Æ¡n HTC hoáº·c TCG cho xe â‡’ cáº¥m huá»·.
            if (await db.InvoiceLines.AnyAsync(x => x.OrgId == t.OrgId && x.Vin == vin))
                return Results.BadRequest(new { error = "CarDocReqDtlCancel_ExistInvoice", message = $"Xe {vin} Ä‘Ă£ cĂ³ hoĂ¡ Ä‘Æ¡n â€” khĂ´ng huá»· Ä‘Æ°á»£c Ä‘á» nghá»‹ há»“ sÆ¡." });
            // (2) ÄĂ£ cĂ³ Ä‘á» nghá»‹ giáº£i cháº¥p (`ReqDMNo`) â‡’ cáº¥m.
            if (await db.RedeemRequestLines.AnyAsync(x => x.OrgId == t.OrgId && x.VIN == vin))
                return Results.BadRequest(new { error = "CarDocReqDtlCancel_ExistRedeem", message = $"Xe {vin} Ä‘Ă£ cĂ³ Ä‘á» nghá»‹ giáº£i cháº¥p â€” khĂ´ng huá»· Ä‘Æ°á»£c." });
            // (3) Xe Ä‘ang náº±m trong má»™t Ä‘á» nghá»‹ loáº¡i SPECIAL khĂ¡c â‡’ cáº¥m.
            var specialIds = db.DocReqs.Where(x => x.OrgId == t.OrgId && x.TypeCRR == "SPECIAL" && x.Id != d.Id).Select(x => x.Id);
            if (await db.DocReqCars.AnyAsync(x => x.OrgId == t.OrgId && x.Vin == vin && specialIds.Contains(x.DocReqId)))
                return Results.BadRequest(new { error = "CarDocReqDtlCancel_ExistAnotherSpecial", message = $"Xe {vin} Ä‘ang thuá»™c má»™t Ä‘á» nghá»‹ loáº¡i Ä‘áº·c biá»‡t khĂ¡c â€” khĂ´ng huá»· Ä‘Æ°á»£c." });
            c.DRDtlStatus = "C"; c.Remark = dto?.Remark; c.CancelDate = DateTime.Now; c.CancelBy = user.Identity?.Name ?? "system";   // #B45 SS12
            await db.SaveChangesAsync();
            return Results.Ok(new { no, vin, status = c.DRDtlStatus, statusName = "Huá»·" });
        }).RequireAuthorization();


        // ===== Thiáº¿t láº­p hĂ³a Ä‘Æ¡n theo model (InvoiceSetup â€” port 1:1 FrmMst_InvoiceSetup, 2010.HTC/Admin/Product) =====
        app.MapGet("/api/invoicesetups", async (AppDbContext db, ITenantContext t, string? active, string? model) =>
        {
            var q = db.InvoiceSetups.Where(s => s.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(active)) q = q.Where(s => s.FlagActive == active);
            if (!string.IsNullOrWhiteSpace(model)) q = q.Where(s => s.ModelCode == model);
            var items = await q.OrderByDescending(s => s.Id).Take(500).Select(s => new { s.ModelCode, s.FlagInvoiceHTMV, s.FlagInvoiceTCG, s.FlagActive, s.LogLUDateTime, s.LogLUBy, s.CreatedAt }).ToListAsync();   // #1254 Â§12
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapPost("/api/invoicesetups", async (InvoiceSetupDto dto, AppDbContext db, ITenantContext t) =>
        {
            if (string.IsNullOrWhiteSpace(dto.ModelCode)) return Results.BadRequest(new { error = "ChÆ°a nháº­p model." });
            var md = dto.ModelCode.Trim().ToUpperInvariant();
            var ex = await db.InvoiceSetups.FirstOrDefaultAsync(s => s.OrgId == t.OrgId && s.ModelCode == md);
            if (ex is not null) { ex.FlagInvoiceHTMV = dto.FlagInvoiceHTMV == "1" ? "1" : "0"; ex.FlagInvoiceTCG = dto.FlagInvoiceTCG == "1" ? "1" : "0"; ex.FlagActive = "1"; await db.SaveChangesAsync(); return Results.Ok(new { ex.ModelCode, updated = true }); }
            var s2 = new InvoiceSetup { OrgId = t.OrgId, ModelCode = md, FlagInvoiceHTMV = dto.FlagInvoiceHTMV == "1" ? "1" : "0", FlagInvoiceTCG = dto.FlagInvoiceTCG == "1" ? "1" : "0", FlagActive = "1" };
            db.InvoiceSetups.Add(s2); await db.SaveChangesAsync();
            return Results.Ok(new { s2.ModelCode, updated = false });
        }).RequireAuthorization();


        // ===== #185 THIáº¾T Láº¬P HOĂ ÄÆ N theo model â€” cá»¥m `Mst_InvoiceSetup_*` =====
        // Nguá»“n: `TERP.BizHTC/DataWH/Biz.HTC.WH.cs` (csproj 272) â€” `_CreateMulti` (206588), `_Update` (207257).
        // BÆ¯á»C 3B: hĂ m `_Update` báº¯t Ä‘áº§u **KHĂC DĂ’NG** (laptop 207257 / mĂ¡y 150 207262) â€” cÄƒn theo Má»C HĂ€M
        //   (luáº­t #156), vĂ¹ng 160 dĂ²ng md5 `5cdaec42` KHá»P. ÄĂ£ liá»‡t kĂª ranh giá»›i hĂ m: 207257 â†’ 207415.
        // đŸ”´ TWIN: cá»¥m nĂ y **CHá»ˆ cĂ³ á»Ÿ WS 64-bit** (`_CreateMulti` Â· `_Get` Â· `_Update`); WS 32-bit **khĂ´ng cĂ³ hĂ m nĂ o**.
        //
        // đŸ”´ CĂ¡ch tĂ¬m ra: danh sĂ¡ch 36 hĂ m field-mask (#184). ÄĂ¢y lĂ  hĂ m thá»© BA Ä‘Æ°á»£c port.
        //    Port cÅ© chá»‰ cĂ³ POST upsert Ä‘Æ¡n â€” **ghi Cáº¢ HAI cá» má»—i láº§n gá»i**, tá»©c rá»™ng hÆ¡n nguá»“n.
        //
        // đŸ”´ `_CreateMulti` â€” táº¡o HĂ€NG LOáº T, ba guard má»—i dĂ²ng:
        //    Â· `Mst_InvoiceSetup_CheckDB(..., Flag.No)` â€” model **CHÆ¯A cĂ³** thiáº¿t láº­p (cháº·n trĂ¹ng);
        //    Â· `Mst_CarModel_CheckDB_New20210604(..., Flag.Yes)` â€” model pháº£i Tá»’N Táº I trong master xe;
        //    Â· hai cá» pháº£i lĂ  **Ä‘Ăºng "0" hoáº·c "1"**, rá»—ng cÅ©ng lĂ  lá»—i
        //      (`CreateMulti_InvalidFlagInvoiceHTMV` / `_InvalidFlagInvoiceTCG`).
        //      â ï¸ Port cÅ© dĂ¹ng `dto.X == "1" ? "1" : "0"` â‡’ **nuá»‘t má»i giĂ¡ trá»‹ rĂ¡c thĂ nh "0"** thay vĂ¬ bĂ¡o lá»—i.
        app.MapPost("/api/invoicesetups/create-multi", async (InvoiceSetupMultiDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var rows = (dto.Items ?? new()).Where(x => !string.IsNullOrWhiteSpace(x.ModelCode)).ToList();
            if (rows.Count == 0) return Results.BadRequest(new { error = "ChÆ°a cĂ³ dĂ²ng thiáº¿t láº­p nĂ o." });   // CreateMulti_TableBlank
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var now = DateTime.Now;
            var built = new List<InvoiceSetup>();
            foreach (var r in rows)
            {
                var md = r.ModelCode!.Trim().ToUpperInvariant();
                if (await db.InvoiceSetups.AnyAsync(s => s.OrgId == t.OrgId && s.ModelCode == md))
                    return Results.BadRequest(new { error = $"Model {md} Ä‘Ă£ cĂ³ thiáº¿t láº­p hoĂ¡ Ä‘Æ¡n.", modelCode = md });
                if (!await db.CarModelStds.AnyAsync(m => m.OrgId == t.OrgId && m.ModelCode == md))
                    return Results.BadRequest(new { error = $"Model {md} khĂ´ng tá»“n táº¡i trong danh má»¥c xe.", modelCode = md });
                // Hai cá» PHáº¢I lĂ  "0" hoáº·c "1" â€” rá»—ng/giĂ¡ trá»‹ láº¡ Ä‘á»u lĂ  Lá»–I, khĂ´ng tá»± quy vá» "0".
                if (r.FlagInvoiceHTMV is not ("0" or "1"))
                    return Results.BadRequest(new { error = $"Model {md}: cá» hoĂ¡ Ä‘Æ¡n HTMV pháº£i lĂ  \"0\" hoáº·c \"1\".", modelCode = md });
                if (r.FlagInvoiceTCG is not ("0" or "1"))
                    return Results.BadRequest(new { error = $"Model {md}: cá» hoĂ¡ Ä‘Æ¡n TCG pháº£i lĂ  \"0\" hoáº·c \"1\".", modelCode = md });
                built.Add(new InvoiceSetup { OrgId = t.OrgId, ModelCode = md,
                    FlagInvoiceHTMV = r.FlagInvoiceHTMV!, FlagInvoiceTCG = r.FlagInvoiceTCG!,
                    FlagActive = "1", CreatedAt = now, LogLUDateTime = now, LogLUBy = who });
            }
            db.InvoiceSetups.AddRange(built);
            await db.SaveChangesAsync();
            return Results.Ok(new { created = built.Count, models = built.Select(x => x.ModelCode) });
        }).RequireAuthorization();


        // đŸ”´ `_Update` (207257) â€” FIELD-MASK hai cá»:
        //    `bUpd_FlagInvoiceHTMV = mask.Contains("Mst_InvoiceSetup.FlagInvoiceHTMV".ToUpper())`
        //    `bUpd_FlagInvoiceTCG  = mask.Contains("Mst_InvoiceSetup.FlagInvoiceTCG".ToUpper())`
        //    Chá»‰ cá» cĂ³ trong mask má»›i Ä‘Æ°á»£c ghi; `LogLUDateTime`/`LogLUBy` **luĂ´n** ghi.
        //    Guard duy nháº¥t: `Mst_InvoiceSetup_CheckDB(..., Flag.Yes)` â€” báº£n ghi pháº£i tá»“n táº¡i.
        //    â ï¸ **KHĂ”NG cĂ³ guard theo cá»™t** á»Ÿ lá»‡nh nĂ y (khĂ¡c #184) â€” mask chá»‰ chá»n cá»™t, khĂ´ng kĂ©o theo kiá»ƒm tra.
        // â ï¸ Lá»†CH CĂ“ CHá»¦ ÄĂCH: nguá»“n ghi `LogLUDateTime` vá»›i format **"yyyyMMddHH:mm:ss"** (thiáº¿u dáº¥u gáº¡ch/khoáº£ng
        //    tráº¯ng) â€” toĂ n há»‡ dĂ¹ng "yyyy-MM-dd HH:mm:ss" á»Ÿ **671** chá»—, format kia chá»‰ **10** chá»— â‡’ lá»—i gĂµ cá»§a nguá»“n,
        //    khĂ´ng pháº£i quy Æ°á»›c. Ghi má»‘c báº±ng `DateTime` chuáº©n (luáº­t `C0-ducentesimustricesimussecundus`).
        app.MapPost("/api/invoicesetups/{model}/update", async (string model, InvoiceSetupUpdateDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            model = model.Trim().ToUpperInvariant();
            var s = await db.InvoiceSetups.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.ModelCode == model);
            if (s is null) return Results.NotFound(new { model });

            var mask = (dto.FtColsUpd ?? "").ToUpperInvariant();
            var updHTMV = mask.Contains("MST_INVOICESETUP.FLAGINVOICEHTMV");
            var updTCG = mask.Contains("MST_INVOICESETUP.FLAGINVOICETCG");

            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            if (updHTMV) s.FlagInvoiceHTMV = (dto.FlagInvoiceHTMV ?? "").Trim();
            if (updTCG) s.FlagInvoiceTCG = (dto.FlagInvoiceTCG ?? "").Trim();
            s.LogLUDateTime = DateTime.Now; s.LogLUBy = who;
            await db.SaveChangesAsync();
            return Results.Ok(new { s.ModelCode, updatedHTMV = updHTMV, updatedTCG = updTCG,
                s.FlagInvoiceHTMV, s.FlagInvoiceTCG, s.LogLUDateTime, s.LogLUBy });
        }).RequireAuthorization();


        app.MapPost("/api/invoicesetups/{model}/toggle", async (string model, AppDbContext db, ITenantContext t) =>
        {
            model = model.Trim().ToUpperInvariant();
            var s = await db.InvoiceSetups.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.ModelCode == model);
            if (s is null) return Results.NotFound(new { model });
            s.FlagActive = s.FlagActive == "1" ? "0" : "1";
            await db.SaveChangesAsync();
            return Results.Ok(new { s.ModelCode, flagActive = s.FlagActive });
        }).RequireAuthorization();


        // ===== NgÆ°á»¡ng bĂ¡n hĂ ng â€” â›” #389 Há»¢P NHáº¤T SONG SINH Mst_MngRateTonKhoBanHang: SalesInventoryThreshold â‰¡ MngRateTonKhoBanHang. Báº£n chuáº©n port Ä‘Ăºng
        // `_Get`/`_Save` (/api/dms40/mngrate-tonkho-banhang). Route nĂ y lĂ  BĂ DANH: GET Ä‘á»c báº£n chuáº©n (FlagActive luĂ´n "1" â€” nguá»“n khĂ´ng cĂ³ cá»);
        // POST = _Save má»™t dĂ²ng (xoĂ¡ theo khoĂ¡ Ä‘Ă´i rá»“i chĂ¨n, guard nguá»“n ModelCode pháº£i tá»“n táº¡i); /toggle â‡’ 400 (nguá»“n khĂ´ng cĂ³ "táº¯t" â€” muá»‘n bá» thĂ¬ xoĂ¡).
        app.MapGet("/api/salesinvthresholds", async (AppDbContext db, ITenantContext t, string? dealer, string? model, string? active) =>
        {
            var q = db.MngRateTonKhoBanHangs.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(dealer)) q = q.Where(x => x.DealerCode == dealer);
            if (!string.IsNullOrWhiteSpace(model)) q = q.Where(x => x.ModelCode == model);
            if (active == "0") q = q.Where(x => false);
            var items = await q.OrderBy(x => x.DealerCode).ThenBy(x => x.ModelCode).Take(500).Select(x => new { x.DealerCode, x.ModelCode, x.NguongBH, FlagActive = "1", x.Remark, x.CreatedDate, x.CreatedBy, x.LogLUDateTime, x.LogLUBy }).ToListAsync();   // #1254 & #Round129 Â§12
            return Results.Ok(new { count = items.Count, items, mergedInto = "/api/dms40/mngrate-tonkho-banhang" });
        }).RequireAuthorization();


        app.MapPost("/api/salesinvthresholds", async (SalesInvThresholdDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            if (string.IsNullOrWhiteSpace(dto.DealerCode)) return Results.BadRequest(new { error = "Mst_MngRateTonKhoBanHang_Create_InvalidDealerCode" });
            if (string.IsNullOrWhiteSpace(dto.ModelCode)) return Results.BadRequest(new { error = "Mst_MngRateTonKhoBanHang_Create_InvalidModelCode" });
            if (dto.NguongBH < 0) return Results.BadRequest(new { error = "Mst_MngRateTonKhoBanHang_Create_InvalidNguongBH" });
            var dl = dto.DealerCode.Trim().ToUpperInvariant(); var md = dto.ModelCode.Trim().ToUpperInvariant();
            if (!await db.CarModelStds.AnyAsync(m => m.OrgId == t.OrgId && m.ModelCode == md))
                return Results.BadRequest(new { error = "Mst_MngRateTonKhoBanHang_Create_InvalidModelCode", check = new { ModelCode = md } });
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var now = DateTime.Now;
            var ex = await db.MngRateTonKhoBanHangs.Where(x => x.OrgId == t.OrgId && x.DealerCode == dl && x.ModelCode == md).ToListAsync();
            db.MngRateTonKhoBanHangs.RemoveRange(ex);   // _Save: xoĂ¡ theo khoĂ¡ Ä‘Ă´i rá»“i chĂ¨n láº¡i
            var item = new MngRateTonKhoBanHang { OrgId = t.OrgId, DealerCode = dl, ModelCode = md, NguongBH = dto.NguongBH, Remark = dto.Remark,
                CreatedDate = dto.CreatedDate ?? now, CreatedBy = dto.CreatedBy ?? who,
                LogLUDateTime = now, LogLUBy = who };
            db.MngRateTonKhoBanHangs.Add(item);
            await db.SaveChangesAsync();
            return Results.Ok(new { DealerCode = dl, ModelCode = md, dto.NguongBH, item.CreatedDate, item.CreatedBy, updated = ex.Count > 0 });
        }).RequireAuthorization();


        app.MapPost("/api/salesinvthresholds/{dealer}/{model}/toggle", (string dealer, string model) =>
            Results.BadRequest(new { error = "Mst_MngRateTonKhoBanHang khĂ´ng cĂ³ cá» hiá»‡u lá»±c â€” muá»‘n bá» thĂ¬ XOĂ (_Save FlagIsDelete=1).", route = "/api/dms40/mngrate-tonkho-banhang/save" })).RequireAuthorization();


        // ===== Xe tháº¿ cháº¥p táº¡i ngĂ¢n hĂ ng (BankCarMortage â€” port 1:1 FrmBankCarMortage + FrmDeliveryPlan, cá»¥m Bank) =====
        // MĂ n 1: tra cá»©u list xe Ä‘ang tháº¿ cháº¥p (dealer/bank/vin/socode/ngĂ y giao tĂ i sáº£n).
        app.MapGet("/api/bankmortages", async (AppDbContext db, ITenantContext t, string? dealer, string? bank, string? vin, string? soCode, string? guaranteeType, string? active, string? mortageBankPattern) =>
        {
            var q = db.BankCarMortages.Where(m => m.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(dealer)) q = q.Where(m => m.DealerCode == dealer);
            if (!string.IsNullOrWhiteSpace(bank)) q = q.Where(m => m.BankCode == bank || m.MortageBankCode == bank);
            if (!string.IsNullOrWhiteSpace(vin)) q = q.Where(m => m.VIN.Contains(vin!));
            // đŸ”´ RBAC cá»§a `Bank_CarVIN_Mortage_Get` (TERP.BizBank/Report.cs:1527+) dĂ¹ng BIáº¾N THá»‚ KHĂC:
            // pattern láº¥y tá»« **`MBBankBUPattern`** (KHĂ”NG pháº£i `MBBankCode`) vĂ  lá»c theo **ngĂ¢n hĂ ng Ä‘ang nháº­n
            // tháº¿ cháº¥p Cá»¦A XE** (`mb.BankCode = cv.MortageBankCode`) â€” KHĂ”NG ráº½ nhĂ¡nh theo vai trĂ².
            if (!string.IsNullOrWhiteSpace(mortageBankPattern))
            { var pmb = mortageBankPattern!.Trim().Replace("%", ""); q = q.Where(m => m.MortageBankCode.Contains(pmb)); }
            if (!string.IsNullOrWhiteSpace(soCode)) q = q.Where(m => m.SOCode == soCode);
            if (!string.IsNullOrWhiteSpace(guaranteeType)) q = q.Where(m => m.GuaranteeType == guaranteeType);
            if (!string.IsNullOrWhiteSpace(active)) q = q.Where(m => m.FlagActive == active);
            var items = await q.OrderByDescending(m => m.Id).Take(500)
                .Select(m => new { m.VIN, m.CarId, m.SOCode, m.DealerCode, m.BankCode, m.MortageBankCode, m.ModelCode, m.SpecCode, m.GuaranteeType, m.DeliveryRangeType, m.MortageStartDate, m.DlvStartDate, m.DlvEndDate, m.FlagActive, m.CreatedAt }).ToListAsync();   // #1254 Â§12
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        // ÄÄƒng kĂ½/cáº­p nháº­t xe tháº¿ cháº¥p (upsert theo VIN).
        app.MapPost("/api/bankmortages", async (BankMortageDto dto, AppDbContext db, ITenantContext t) =>
        {
            if (string.IsNullOrWhiteSpace(dto.VIN)) return Results.BadRequest(new { error = "ChÆ°a nháº­p sá»‘ khung (VIN)." });
            if (string.IsNullOrWhiteSpace(dto.MortageBankCode)) return Results.BadRequest(new { error = "ChÆ°a chá»n ngĂ¢n hĂ ng nháº­n tháº¿ cháº¥p." });
            // đŸ”´ #186 Sá»¬A BUG Dá»® LIá»†U: `GuaranteeType` KHĂ”NG pháº£i cá» 0/1 mĂ  lĂ  **loáº¡i báº£o lĂ£nh**
            //    (`TConst.GuaranteeType`, Const.Main.cs:1139): **"BL"** báº£o lĂ£nh Â· **"LCTC"** LC tráº£ cháº­m
            //    Â· **"LCUP"** LC Upas Â· **"EPLC"**. Port cÅ© Ă©p `dto.GuaranteeType == "1" ? "1" : "0"`
            //    â‡’ Má»ŒI loáº¡i báº£o lĂ£nh Ä‘á»u thĂ nh "0"/"1" vĂ  guard á»Ÿ #161 (`grtType == "BL"` â‡’ BANKBL,
            //    `LCTC`/`LCUP` â‡’ BANKLC) **KHĂ”NG BAO GIá»œ khá»›p** â€” bug cĂ¢m LIĂN Cá»¤M.
            var gtIn = (dto.GuaranteeType ?? "").Trim().ToUpperInvariant();
            if (gtIn is not ("BL" or "LCTC" or "LCUP" or "EPLC"))
                return Results.BadRequest(new { error = "Loáº¡i báº£o lĂ£nh pháº£i lĂ  BL | LCTC | LCUP | EPLC." });
            var gt = gtIn;
            var range = dto.DeliveryRangeType is "DlvThisWeek" or "DlvNextWeek" ? dto.DeliveryRangeType : "DlvImmediate";
            var vin = dto.VIN.Trim().ToUpperInvariant();
            var ex = await db.BankCarMortages.FirstOrDefaultAsync(m => m.OrgId == t.OrgId && m.VIN == vin);
            if (ex is not null)
            {
                ex.CarId = dto.CarId ?? ""; ex.SOCode = dto.SOCode ?? ""; ex.DealerCode = dto.DealerCode ?? "";
                ex.BankCode = dto.BankCode ?? ""; ex.MortageBankCode = dto.MortageBankCode; ex.ModelCode = dto.ModelCode ?? ""; ex.SpecCode = dto.SpecCode ?? "";
                ex.GuaranteeType = gt; ex.DeliveryRangeType = range;
                ex.MortageStartDate = dto.MortageStartDate; ex.DlvStartDate = dto.DlvStartDate; ex.DlvEndDate = dto.DlvEndDate; ex.FlagActive = "1";
                await db.SaveChangesAsync();
                return Results.Ok(new { ex.VIN, updated = true });
            }
            var m2 = new BankCarMortage
            {
                OrgId = t.OrgId, VIN = vin, CarId = dto.CarId ?? "", SOCode = dto.SOCode ?? "", DealerCode = dto.DealerCode ?? "",
                BankCode = dto.BankCode ?? "", MortageBankCode = dto.MortageBankCode, ModelCode = dto.ModelCode ?? "", SpecCode = dto.SpecCode ?? "",
                GuaranteeType = gt, DeliveryRangeType = range, MortageStartDate = dto.MortageStartDate, DlvStartDate = dto.DlvStartDate, DlvEndDate = dto.DlvEndDate, FlagActive = "1"
            };
            db.BankCarMortages.Add(m2); await db.SaveChangesAsync();
            return Results.Ok(new { m2.VIN, updated = false });
        }).RequireAuthorization();


        app.MapPost("/api/bankmortages/{vin}/toggle", async (string vin, AppDbContext db, ITenantContext t) =>
        {
            vin = vin.Trim().ToUpperInvariant();
            var m = await db.BankCarMortages.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.VIN == vin);
            if (m is null) return Results.NotFound(new { vin });
            m.FlagActive = m.FlagActive == "1" ? "0" : "1";
            await db.SaveChangesAsync();
            return Results.Ok(new { m.VIN, flagActive = m.FlagActive });
        }).RequireAuthorization();


        // MĂ n 2: Káº¿ hoáº¡ch giao xe (FrmDeliveryPlan) â€” pivot Ä‘áº¿m xe theo khoáº£ng giao Ă— model, lá»c dealer/bank/loáº¡i BL.
        app.MapGet("/api/bankmortages/deliveryplan", async (AppDbContext db, ITenantContext t, string? dealer, string? bank, string? guaranteeType, string? mortageBankPattern) =>
        {
            var q = db.BankCarMortages.Where(m => m.OrgId == t.OrgId && m.FlagActive == "1");
            // đŸ”´ RBAC cá»§a `Bank_CarVIN_Mortage_Get` (TERP.BizBank/Report.cs:1527+) dĂ¹ng BIáº¾N THá»‚ KHĂC:
            // pattern láº¥y tá»« **`MBBankBUPattern`** (KHĂ”NG pháº£i `MBBankCode`) vĂ  lá»c theo **ngĂ¢n hĂ ng Ä‘ang nháº­n
            // tháº¿ cháº¥p Cá»¦A XE** (`mb.BankCode = cv.MortageBankCode`) â€” KHĂ”NG ráº½ nhĂ¡nh theo vai trĂ².
            if (!string.IsNullOrWhiteSpace(mortageBankPattern))
            { var pmb = mortageBankPattern!.Trim().Replace("%", ""); q = q.Where(m => m.MortageBankCode.Contains(pmb)); }
            if (!string.IsNullOrWhiteSpace(dealer)) q = q.Where(m => m.DealerCode == dealer);
            if (!string.IsNullOrWhiteSpace(bank)) q = q.Where(m => m.BankCode == bank || m.MortageBankCode == bank);
            if (!string.IsNullOrWhiteSpace(guaranteeType)) q = q.Where(m => m.GuaranteeType == guaranteeType);
            var rows = await q.Select(m => new { m.ModelCode, m.DeliveryRangeType }).ToListAsync();
            var pivot = rows.GroupBy(r => r.ModelCode)
                .Select(g => new
                {
                    modelCode = string.IsNullOrEmpty(g.Key) ? "(chÆ°a rĂµ)" : g.Key,
                    giaoNgay = g.Count(x => x.DeliveryRangeType == "DlvImmediate"),
                    trongTuan = g.Count(x => x.DeliveryRangeType == "DlvThisWeek"),
                    tuanToi = g.Count(x => x.DeliveryRangeType == "DlvNextWeek"),
                    total = g.Count()
                })
                .OrderByDescending(x => x.total).ToList();
            return Results.Ok(new { total = rows.Count, byRange = new[] { new { key = "Giao ngay", value = rows.Count(r => r.DeliveryRangeType == "DlvImmediate") }, new { key = "Trong tuáº§n", value = rows.Count(r => r.DeliveryRangeType == "DlvThisWeek") }, new { key = "Tuáº§n tá»›i", value = rows.Count(r => r.DeliveryRangeType == "DlvNextWeek") } }, pivot });
        }).RequireAuthorization();


        app.MapGet("/api/bank/rbac-note", () => Results.Ok(new { note = BankRbacFilterNote })).RequireAuthorization();


        app.MapGet("/api/bankgrts/rbac", () => Results.Ok(new
        {
            roles = new[] {
                new { guaranteeType = "0", name = "NgĂ¢n hĂ ng GIĂM SĂT", filterColumn = "BankCodeMonitor", param = "bankAbilityPattern" },
                new { guaranteeType = "1", name = "NgĂ¢n hĂ ng PHĂT HĂ€NH", filterColumn = "BankBUCode", param = "buAbilityPattern" } },
            note = "Nguá»“n Ráº¼ NHĂNH táº§ng lá»c theo vai trĂ² ngĂ¢n hĂ ng (TERP.BizBank/Report.cs:703-713); pattern rá»—ng = xem táº¥t cáº£ (ná»™i bá»™ HTC).",
        })).RequireAuthorization();

        app.MapGet("/api/bankgrts/statuses", () => Results.Ok(new
        {
            guaranteeTypes = new[] { "BL", "LCTC", "LCUP", "EPLC" }.Select(c => new { GuaranteeType = c, GuaranteeTypeName = GuaranteeTypeName(c) }),
            statuses = new[] {
                new { code = "P", name = "Chá» duyá»‡t" },
                new { code = "A", name = "ÄĂ£ duyá»‡t" },
                new { code = "R", name = "Bá»‹ tá»« chá»‘i" } },
            warningPeriod = BankGrtWarningPeriod,
            note = "Duyá»‡t yĂªu cáº§u Term vĂ  TermActual Ä‘á»u >= WarningPeriod; TermWarning = TermActual - WarningPeriod.",
        })).RequireAuthorization();


        app.MapGet("/api/bankgrts", async (AppDbContext db, ITenantContext t, string? dealer, string? bank, string? grtNo, string? status, string? type, string? settled,
            string? bankAbilityPattern, string? buAbilityPattern) =>
        {
            var q = db.BankGuarantees.Where(g => g.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(dealer)) q = q.Where(g => g.DealerCode == dealer);
            if (!string.IsNullOrWhiteSpace(bank)) q = q.Where(g => g.BankCode == bank);
            if (!string.IsNullOrWhiteSpace(grtNo)) q = q.Where(g => g.GuaranteeNo.Contains(grtNo!) || g.BankGuaranteeNo.Contains(grtNo!));
            if (!string.IsNullOrWhiteSpace(status)) q = q.Where(g => g.Status == status);
            if (!string.IsNullOrWhiteSpace(type)) q = q.Where(g => g.GuaranteeType == type);
            if (!string.IsNullOrWhiteSpace(settled)) q = q.Where(g => g.FlagSettled == settled);
            // đŸ”´ RBAC cá»§a cá»•ng ngĂ¢n hĂ ng (`TERP.BizBank/Report.cs:703-713`) â€” **Ráº¼ NHĂNH THEO VAI TRĂ’**:
            //   GuaranteeType "0" (NH GIĂM SĂT)  â‡’ lá»c `BankCodeMonitor like @strAbilityOfBank`
            //   GuaranteeType "1" (NH PHĂT HĂ€NH) â‡’ lá»c `BankBUCode      like @strAbilityOfUser`
            // Port cÅ© KHĂ”NG cĂ³ táº§ng lá»c nĂ y â‡’ má»™t ngĂ¢n hĂ ng Ä‘Äƒng nháº­p **tháº¥y báº£o lĂ£nh cá»§a má»i ngĂ¢n hĂ ng khĂ¡c**.
            // Truyá»n pattern rá»—ng = xem táº¥t cáº£ (ngÆ°á»i dĂ¹ng ná»™i bá»™ HTC).
            if (!string.IsNullOrWhiteSpace(bankAbilityPattern))
            {
                var pm = bankAbilityPattern!.Trim().Replace("%", "");
                q = q.Where(g => g.GuaranteeType != "0" || g.BankCodeMonitor.Contains(pm));
            }
            if (!string.IsNullOrWhiteSpace(buAbilityPattern))
            {
                var pu = buAbilityPattern!.Trim().Replace("%", "");
                q = q.Where(g => g.GuaranteeType != "1" || (g.BankBUCode != null && g.BankBUCode.Contains(pu)));
            }
            var items = await q.OrderByDescending(g => g.Id).Take(500).Select(g => new
            {
                g.GuaranteeNo, g.DealerCode, g.BankCode, g.BankGuaranteeNo, g.GuaranteeType, // biá»ƒu thá»©c CASE (EF khĂ´ng dá»‹ch Ä‘Æ°á»£c local function) â€” cĂ¹ng báº£ng mĂ£ vá»›i GuaranteeTypeName()
                GuaranteeTypeName = g.GuaranteeType == "BL" ? "Báº£o lĂ£nh" : g.GuaranteeType == "LCTC" ? "LC tráº£ cháº­m" : g.GuaranteeType == "LCUP" ? "LC Upas" : g.GuaranteeType == "EPLC" ? "EPLC" : g.GuaranteeType, g.Term, g.DateOpen, g.DateExpired, g.DateEnd, g.DateRecieveGrtRoot, g.TotalAmount, g.Status, g.FlagSettled, g.CreatedAt,
                g.CreatedDate, g.CreatedBy,   // #Round124 Â§12: TblGuarantee.CreatedDate/CreatedBy
                g.ApprovedAt,
                g.DiscountPmtDate, g.DiscountPmtValue, g.Fee,
                g.DateEnd_Discount, g.LogLUDateTime, g.LogLUBy,   // #342
                cars = db.BankGuaranteeDtls.Count(c => c.OrgId == t.OrgId && c.GuaranteeId == g.Id)
            }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        // ===== #5830 TĂŒM Báº¢O LĂƒNH Má»¨C CHI TIáº¾T (theo xe) â€” `FrmMngGrtDetail` (2021.1.TCMotor) =====
        // Trace: menu sá»‘ng `FrmMain.cs:1818` â†’ `btnSearch_Click` â†’ `salesSv.Pmt_GuaranteeDetailGet(...)` (13 tham
        // sá»‘ bá» máº·t client) â†’ `SalesService.cs:6966` xĂ¢y CHUá»–I ÄIá»€U KIá»†N rá»“i gá»i `_dbService.PaymentGuaranteeGet`
        // (báº£n dá»‹ch vá»¥ chá»‰ CĂ“ á» CĂ‚Y TCMotor â€” `TERP.WSHTC.64/WSHTC.asmx.cs:8433` â†’ biz
        // `TERP.BizHTC/BizHTC.Payment.cs:1176`, hĂ m "BuildWhere" khá»•ng lá»“ ~45 tham sá»‘ 7 báº£ng, CHá»ˆ má»™t overload).
        // `/api/bankgrts` (phĂ­a trĂªn) tráº£ HEADER (Ä‘áº¿m `cars`), cĂ²n mĂ n nĂ y cáº§n DĂ’NG CHI TIáº¾T THEO XE â€” khĂ¡c má»©c
        // dá»¯ liá»‡u, khĂ´ng pháº£i chá»‰ thiáº¿u filter.
        // Báº£y tham sá»‘ THá»°C Sá»° Ä‘Æ°á»£c client truyá»n (pháº§n cĂ²n láº¡i trong ~45 tham sá»‘ luĂ´n truyá»n rá»—ng, bá» qua, khĂ´ng
        // bá»‹a thĂªm filter nguá»“n khĂ´ng há» dĂ¹ng á»Ÿ mĂ n nĂ y):
        //   `grtNo/dealerCode/bankCode/grtBankNo` â†’ `Pmt_Guarantee` (header); `status` LUĂ”N hardcode **"A"**
        //   (nguá»“n comment dĂ²ng gĂ¡n Ä‘á»™ng, chá»‰ cĂ²n gĂ¡n cá»©ng â€” mĂ n nĂ y CHá»ˆ xem báº£o lĂ£nh Ä‘Ă£ duyá»‡t);
        //   `dateFrom/dateTo` â†’ khoáº£ng `Pmt_Guarantee.CreatedDate`; `grtType` â†’ `Pmt_Guarantee.GuaranteeType`;
        //   `tatToan` (0=táº¥t cáº£ Â· 1=Ä‘Ă£ táº¥t toĂ¡n Â· 2=chÆ°a) â†’ `Pmt_Guarantee.DateEnd` is/is not null;
        //   `carId`/`vin` â†’ **`Car_Car.CarID`/`Car_Car.VIN`** (KHĂ”NG pháº£i cá»™t trĂªn `Pmt_GuaranteeDetail` â€” tham sá»‘
        //   `strPMGDCarIdConditionList` cá»§a detail luĂ´n truyá»n rá»—ng, dá»… nháº§m);
        //   `soCode` â†’ `Ord_SalesOrder.SOCode` (qua VIN â†’ `CarVinMaster.SOCode`);
        //   `actRecordNo` â†’ `Pmt_Payment.AccountingRecordNo` (qua `Pmt_PaymentDetail.GuaranteeNo` rá»“i `PaymentNo`).
        app.MapGet("/api/bankgrts/detail-search", async (AppDbContext db, ITenantContext t,
            string? grtNo, string? dealerCode, string? bankCode, string? grtBankNo, string? soCode,
            string? actRecordNo, DateTime? dateFrom, DateTime? dateTo, string? carId, string? vin,
            int tatToan, string? grtType) =>
        {
            var gq = db.BankGuarantees.Where(g => g.OrgId == t.OrgId && g.Status == "A");
            if (!string.IsNullOrWhiteSpace(grtNo)) gq = gq.Where(g => g.GuaranteeNo.Contains(grtNo.Trim()));
            if (!string.IsNullOrWhiteSpace(dealerCode)) gq = gq.Where(g => g.DealerCode == dealerCode.Trim());
            if (!string.IsNullOrWhiteSpace(bankCode)) gq = gq.Where(g => g.BankCode.Contains(bankCode.Trim()));
            if (!string.IsNullOrWhiteSpace(grtBankNo)) gq = gq.Where(g => g.BankGuaranteeNo.Contains(grtBankNo.Trim()));
            if (!string.IsNullOrWhiteSpace(grtType)) gq = gq.Where(g => g.GuaranteeType == grtType.Trim());
            if (dateFrom.HasValue) gq = gq.Where(g => g.CreatedAt >= dateFrom.Value);
            if (dateTo.HasValue) gq = gq.Where(g => g.CreatedAt <= dateTo.Value);
            if (tatToan == 1) gq = gq.Where(g => g.DateEnd != null);
            else if (tatToan == 2) gq = gq.Where(g => g.DateEnd == null);
            var headers = await gq.AsNoTracking().ToListAsync();
            var headerByNo = headers.ToDictionary(g => g.GuaranteeNo);
            var headerIds = headers.Select(g => g.Id).ToList();

            var dtls = await db.BankGuaranteeDtls.Where(d => d.OrgId == t.OrgId && headerIds.Contains(d.GuaranteeId)).AsNoTracking().ToListAsync();
            if (!string.IsNullOrWhiteSpace(vin))
            { var k = vin.Trim().ToUpperInvariant(); dtls = dtls.Where(d => d.VIN.ToUpperInvariant().Contains(k)).ToList(); }

            var vins = dtls.Select(d => d.VIN).Distinct().ToList();
            var cars = (await db.CarVinMasters.Where(c => c.OrgId == t.OrgId && vins.Contains(c.VIN)).AsNoTracking().ToListAsync())
                .ToDictionary(c => c.VIN);
            if (!string.IsNullOrWhiteSpace(carId))
            {
                var k = carId.Trim().ToUpperInvariant();
                dtls = dtls.Where(d => cars.TryGetValue(d.VIN, out var cc) && (cc.CarId ?? "").ToUpperInvariant().Contains(k)).ToList();
            }
            if (!string.IsNullOrWhiteSpace(soCode))
            {
                var k = soCode.Trim().ToUpperInvariant();
                dtls = dtls.Where(d => cars.TryGetValue(d.VIN, out var cc) && (cc.SOCode ?? "").ToUpperInvariant().Contains(k)).ToList();
            }

            if (!string.IsNullOrWhiteSpace(actRecordNo))
            {
                var k = actRecordNo.Trim().ToUpperInvariant();
                var grtNosWithRecord = (from pd in db.PmtPaymentDetails.Where(x => x.OrgId == t.OrgId && x.GuaranteeNo != null)
                                         join p in db.PmtPayments.Where(x => x.OrgId == t.OrgId && x.AccountingRecordNo != null)
                                            on pd.PaymentNo equals p.PaymentNo
                                         where p.AccountingRecordNo!.ToUpper().Contains(k)
                                         select pd.GuaranteeNo!).Distinct().ToList();
                var set = grtNosWithRecord.ToHashSet();
                dtls = dtls.Where(d => headerByNo.TryGetValue(
                    headers.First(h => h.Id == d.GuaranteeId).GuaranteeNo, out _) &&
                    set.Contains(headers.First(h => h.Id == d.GuaranteeId).GuaranteeNo)).ToList();
            }

            var items = dtls.OrderByDescending(d => d.Id).Take(500).Select(d =>
            {
                var g = headers.First(h => h.Id == d.GuaranteeId);
                cars.TryGetValue(d.VIN, out var cc);
                return new
                {
                    g.GuaranteeNo, g.DealerCode, g.BankCode, g.BankGuaranteeNo, g.GuaranteeType, g.Term, g.TermActual,
                    PGDateOpen = g.DateOpen, PGDateExpired = g.DateExpired, PGDDateEnd = g.DateEnd, g.DateEnd_Discount, g.DiscountPmtValue, g.DiscountPmtDate,
                    g.BankCodeMonitor, g.CreatedAt,
                    d.VIN, CarId = cc?.CarId, SOCode = cc?.SOCode, ModelCode = cc?.ModelCode, ColorCode = cc?.ColorCode,
                    d.GrtValue, d.GrtPercent, d.DiscountValue, d.DiscountPercent, d.DateStart, d.DateWarning, DtlDateExpired = d.DateExpired,
                    d.GuaranteeDetailStatus,
                };
            }).ToList();
            return Results.Ok(new { count = items.Count, items,
                realFiltersNote = "7 tham sá»‘ tháº­t dĂ¹ng á»Ÿ mĂ n nĂ y: grtNo/dealerCode/bankCode/grtBankNo (header), " +
                    "status luĂ´n 'A', dateFrom/to (CreatedDate), grtType, tatToan (DateEnd is/isnot null), " +
                    "carId/vin (Car_Car, KHĂ”NG pháº£i Pmt_GuaranteeDetail), soCode (Ord_SalesOrder qua VIN), " +
                    "actRecordNo (Pmt_Payment.AccountingRecordNo qua Pmt_PaymentDetail.GuaranteeNo)." });
        }).RequireAuthorization();


        app.MapPost("/api/bankgrts", async (BankGrtDto dto, AppDbContext db, ITenantContext t) =>
        {
            if (string.IsNullOrWhiteSpace(dto.DealerCode)) return Results.BadRequest(new { error = "PaymentGuaranteeCreate_InvalidDetailDealerCode", message = "ChÆ°a chá»n Ä‘áº¡i lĂ½." });
            if (string.IsNullOrWhiteSpace(dto.BankCode)) return Results.BadRequest(new { error = "PaymentGuaranteeCreate_InvalidBankCode", message = "ChÆ°a chá»n ngĂ¢n hĂ ng báº£o lĂ£nh." });
            var cars = (dto.Cars ?? new()).Where(c => !string.IsNullOrWhiteSpace(c.VIN)).ToList();
            if (cars.Count == 0) return Results.BadRequest(new { error = "PaymentGuaranteeCreate_TableDetailBeBlank", message = "ChÆ°a cĂ³ chi tiáº¿t xe báº£o lĂ£nh." });
            var dupe = cars.GroupBy(c => c.VIN.Trim().ToUpperInvariant()).FirstOrDefault(g => g.Count() > 1);
            if (dupe != null) return Results.BadRequest(new { error = "PaymentGuaranteeCreate_DuplicateKeyDetail", vin = dupe.Key, message = $"VIN {dupe.Key} bá»‹ trĂ¹ng!" });
            // đŸ”´ #186 Sá»¬A BUG Dá»® LIá»†U: `GuaranteeType` KHĂ”NG pháº£i cá» 0/1 mĂ  lĂ  **loáº¡i báº£o lĂ£nh**
            //    (`TConst.GuaranteeType`, Const.Main.cs:1139): **"BL"** báº£o lĂ£nh Â· **"LCTC"** LC tráº£ cháº­m
            //    Â· **"LCUP"** LC Upas Â· **"EPLC"**. Port cÅ© Ă©p `dto.GuaranteeType == "1" ? "1" : "0"`
            //    â‡’ Má»ŒI loáº¡i báº£o lĂ£nh Ä‘á»u thĂ nh "0"/"1" vĂ  guard á»Ÿ #161 (`grtType == "BL"` â‡’ BANKBL,
            //    `LCTC`/`LCUP` â‡’ BANKLC) **KHĂ”NG BAO GIá»œ khá»›p** â€” bug cĂ¢m LIĂN Cá»¤M.
            var gtIn = (dto.GuaranteeType ?? "").Trim().ToUpperInvariant();
            if (gtIn is not ("BL" or "LCTC" or "LCUP" or "EPLC"))
                return Results.BadRequest(new { error = "PaymentGuaranteeCreate_InvalidGuaranteeType", message = "Loáº¡i báº£o lĂ£nh pháº£i lĂ  BL | LCTC | LCUP | EPLC." });
            var gtype = gtIn;
            // đŸ”´ `LCUP` Báº®T BUá»˜C cĂ³ sá»‘ ngĂ y tráº£ cháº­m >= 0 (`_InvalidNumberOfDaysDeferredPayment`).
            if (gtype == "LCUP" && (dto.NumberOfDaysDeferredPayment is null || dto.NumberOfDaysDeferredPayment < 0))
                return Results.BadRequest(new { error = "PaymentGuaranteeCreate_InvalidNumberOfDaysDeferredPayment", message = "Báº£o lĂ£nh LC Upas (LCUP) pháº£i cĂ³ sá»‘ ngĂ y tráº£ cháº­m >= 0." });
            var no = "BLNH" + DateTime.Now.ToString("yyMMddHHmmss");
            var nowB = DateTime.Now;
            var g2 = new BankGuarantee
            {
                OrgId = t.OrgId, GuaranteeNo = no, DealerCode = dto.DealerCode.Trim(), BankCode = dto.BankCode.Trim(),
                NumberOfDaysDeferredPayment = dto.NumberOfDaysDeferredPayment,
                BankGuaranteeNo = dto.BankGuaranteeNo ?? "", GuaranteeType = gtype, Term = dto.Term,
                BankCodeMonitor = dto.BankCodeMonitor ?? "", BankBUCode = dto.BankBUCode,
                DateOpen = dto.DateOpen, DateExpired = dto.DateExpired, DateEnd = dto.DateEnd, Remark = dto.Remark ?? "",
                TypeFee = dto.TypeFee, NumberOfGuaranteeExt = dto.NumberOfGuaranteeExt,
                CreatedDate = dto.CreatedDate ?? nowB, CreatedBy = dto.CreatedBy ?? "system",   // #Round124 Â§12
                LogLUDateTime = nowB, LogLUBy = "system",
                // Nguá»“n táº¡o á»Ÿ "P" (TConst.Stage.Pending) â€” BizHTC.zTemp.cs:14542.
                Status = "P", FlagSettled = "0", TotalAmount = cars.Sum(c => c.GrtValue)
            };
            db.BankGuarantees.Add(g2); await db.SaveChangesAsync();
            foreach (var c in cars)
                // #318 GuaranteeValueOrg = GuaranteeValue lĂºc táº¡o (PaymentGuaranteeCreate_New20230306, TCFIntergration.cs:527).
                db.BankGuaranteeDtls.Add(new BankGuaranteeDtl { OrgId = t.OrgId, GuaranteeId = g2.Id, VIN = c.VIN.Trim().ToUpperInvariant(), CarId = c.CarId?.Trim(), GrtValue = c.GrtValue, GrtValueOrg = c.GrtValue, GrtPercent = c.GrtPercent, DiscountValue = c.DiscountValue, DiscountPercent = c.DiscountPercent, DateStart = c.DateStart, DateWarning = c.DateWarning, DateExpired = c.DateExpired,
                    GuaranteeDetailStatus = "P", TotalCompletedDate = c.TotalCompletedDate, DiscountDays = c.DiscountDays,
                    DateRecieveGrtRoot = c.DateRecieveGrtRoot, OSODGrtEndDate = c.OSODGrtEndDate, SOCode = c.SOCode, DlrCtrNo = c.DlrCtrNo,
                    NumberOfDaysDeferredPayment = c.NumberOfDaysDeferredPayment, FlagDealerContractDMS40 = c.FlagDealerContractDMS40,
                    GrtClaimExtType = c.GrtClaimExtType, GrtDateExpired = c.GrtDateExpired, GrtDateStart = c.GrtDateStart,
                    GrtDateEnd = c.GrtDateEnd, VHHTCInvoiceDate = c.VHHTCInvoiceDate,
                    DateStartUpdateDTime = c.DateStartUpdateDTime, DCPType = c.DCPType, DCPTypeName = c.DCPTypeName,
                    CreatedDate = c.CreatedDate ?? nowB, CreatedBy = c.CreatedBy ?? "system" });   // #Round124 Â§12
            await db.SaveChangesAsync();
            return Results.Ok(new { g2.GuaranteeNo, cars = cars.Count, totalAmount = g2.TotalAmount, g2.TypeFee, g2.NumberOfGuaranteeExt, g2.CreatedDate, g2.CreatedBy });
        }).RequireAuthorization();


        app.MapGet("/api/bankgrts/{no}/cars", async (string no, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim().ToUpperInvariant();
            var g = await db.BankGuarantees.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.GuaranteeNo == no);
            if (g is null) return Results.NotFound(new { error = "CommonAppData_PaymentGuaranteeNotFound", no });
            var cars = await db.BankGuaranteeDtls.Where(c => c.OrgId == t.OrgId && c.GuaranteeId == g.Id)
                .Select(c => new { c.VIN, c.GrtValue, c.GrtValueOrg, c.GrtPercent, c.DiscountValue, c.DiscountPercent, c.DateStart, c.DateWarning, c.DateExpired, c.GuaranteeDetailStatus, c.DateEnd, c.DeferredPaymentDays, c.FlagDtlDiscount, c.CarId, c.RemarkCancel, c.CancelDTime, c.CancelBy, c.TotalCompletedDate, c.DiscountDays, c.DateRecieveGrtRoot, c.OSODGrtEndDate, c.SOCode, c.DlrCtrNo, c.NumberOfDaysDeferredPayment, c.FlagDealerContractDMS40, c.GrtClaimExtType, c.GrtDateExpired, c.GrtDateStart, c.GrtDateEnd, c.VHHTCInvoiceDate, c.DateStartUpdateDTime, c.DCPType, c.DCPTypeName, c.CreatedDate, c.CreatedBy }).ToListAsync();   // #Round124 Â§12
            return Results.Ok(new { g.GuaranteeNo, g.DealerCode, g.BankCode, g.BankGuaranteeNo, g.GuaranteeType, g.Term, g.TermActual, g.TermWarning, g.DateOpen, g.DateExpired, g.DateEnd, g.DateRecieveGrtRoot,
                g.Status, g.FlagSettled, g.TotalAmount, g.Fee, g.DiscountPmtValue, g.DiscountPmtDate, g.Remark, g.RemarkReject, g.CreatedAt, g.CreatedDate, g.CreatedBy, g.ApprovedAt, g.ApprovedBy, g.SettledAt, g.CancelDate, g.CancelBy, g.TypeFee, g.NumberOfGuaranteeExt,   // #1371 Â§12 + #30084, Â§12 TotalCompletedDate, DiscountDays, TypeFee, NumberOfGuaranteeExt, #Round124 Â§12
                count = cars.Count, cars });
        }).RequireAuthorization();


        // Sá»­a báº£o lĂ£nh â€” cáº­p nháº­t ngĂ y háº¿t háº¡n + ngĂ y káº¿t thĂºc theo VIN (port 1:1 FrmEditGrtExpiredDate, TCMotor/Sales/Payment).
        app.MapPost("/api/bankgrts/{no}/edit-expiry", async (string no, GrtExpiryEditDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            no = no.Trim().ToUpperInvariant();
            var g = await db.BankGuarantees.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.GuaranteeNo == no);
            if (g is null) return Results.NotFound(new { error = "CommonAppData_PaymentGuaranteeNotFound", no });
            var lines = (dto.Lines ?? new()).Where(l => !string.IsNullOrWhiteSpace(l.VIN)).ToList();
            if (lines.Count == 0) return Results.BadRequest(new { error = "PaymentGuaranteeCreate_TableDetailBeBlank", message = "KhĂ´ng cĂ³ xe thay Ä‘á»•i." });
            foreach (var l in lines)
                if (l.DateExpired.HasValue && l.DateEnd.HasValue && l.DateEnd < l.DateExpired)
                    return Results.BadRequest(new { error = "PaymentGuaranteeDetailUpdate_InvalidDateParams", message = $"VIN {l.VIN}: ngĂ y káº¿t thĂºc pháº£i >= ngĂ y háº¿t háº¡n." });
            var cars = await db.BankGuaranteeDtls.Where(c => c.OrgId == t.OrgId && c.GuaranteeId == g.Id).ToListAsync();
            var byVin = cars.ToDictionary(c => c.VIN.ToUpperInvariant(), c => c);
            int updated = 0; var notFound = new List<string>();
            foreach (var l in lines)
            {
                var key = l.VIN!.Trim().ToUpperInvariant();
                if (!byVin.TryGetValue(key, out var c)) { notFound.Add(l.VIN!.Trim()); continue; }
                if (l.DateExpired.HasValue) c.DateExpired = l.DateExpired;
                if (l.DateEnd.HasValue) c.DateEnd = l.DateEnd;
                updated++;
            }
            await db.SaveChangesAsync();
            // #352 hiá»‡u á»©ng phá»¥ nguá»“n (lá»‘i vĂ o theo GuaranteeNo): myPmt_Guarantee_Upd_DateEnd_01 + _DateEnd_Discount â€” cĂ³ á»Ÿ
            //   PaymentGuaranteeApprove_*_20210111 (Biz.HTC.WH.My.cs:10861/11319), PaymentGuaranteeDetailUpdate_New20191225 (TCF :1936),
            //   Pmt_GuaranteeDetail_UpdateDateExpired_Cal/_20210111 (TCF :2405/:3399), PaymentGuaranteeDetailCancel_New20230306 (WH :42505).
            await GrtDiscount.UpdDateEnd01(db, t.OrgId, new[] { no }, user.Identity?.Name ?? "system");
            await GrtDiscount.UpdDateEndDiscount(db, t.OrgId, new[] { no }, user.Identity?.Name ?? "system");
            await db.SaveChangesAsync();
            return Results.Ok(new { updated, notFound = notFound.Distinct().Take(20) });
        }).RequireAuthorization();


        // Cáº­p nháº­t giĂ¡ trá»‹ báº£o lĂ£nh theo VIN (port 1:1 FrmEditGrtValue, 2010.HTC).
        app.MapPost("/api/bankgrts/{no}/edit-value", async (string no, GrtValueEditDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            no = no.Trim().ToUpperInvariant();
            var g = await db.BankGuarantees.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.GuaranteeNo == no);
            if (g is null) return Results.NotFound(new { error = "CommonAppData_PaymentGuaranteeNotFound", no });
            var lines = (dto.Lines ?? new()).Where(l => !string.IsNullOrWhiteSpace(l.VIN)).ToList();
            if (lines.Count == 0) return Results.BadRequest(new { error = "PaymentGuaranteeCreate_TableDetailBeBlank", message = "KhĂ´ng cĂ³ xe thay Ä‘á»•i." });
            if (lines.Any(l => l.GrtValue < 0)) return Results.BadRequest(new { error = "PaymentGuaranteeDetailUpdate_InvalidGrtValNew", message = "GiĂ¡ trá»‹ báº£o lĂ£nh khĂ´ng Ä‘Æ°á»£c Ă¢m." });
            var cars = await db.BankGuaranteeDtls.Where(c => c.OrgId == t.OrgId && c.GuaranteeId == g.Id).ToListAsync();
            var byVin = cars.ToDictionary(c => c.VIN.ToUpperInvariant(), c => c);
            int updated = 0; var notFound = new List<string>();
            foreach (var l in lines)
            {
                var key = l.VIN!.Trim().ToUpperInvariant();
                if (!byVin.TryGetValue(key, out var c)) { notFound.Add(l.VIN!.Trim()); continue; }
                // #318 sá»­a giĂ¡ trá»‹ KHĂ”NG Ä‘á»¥ng GrtValueOrg (giĂ¡ trá»‹ gá»‘c) â€” PaymentGuaranteeDetailUpdateMulti_GuaranteeValue chá»‰ ghi GuaranteeValue.
                c.GrtValue = l.GrtValue; updated++;
            }
            // cáº­p nháº­t láº¡i tá»•ng giĂ¡ trá»‹ báº£o lĂ£nh trĂªn header
            g.TotalAmount = cars.Sum(c => c.GrtValue);
            await db.SaveChangesAsync();
            // #352 hiá»‡u á»©ng phá»¥ nguá»“n (lá»‘i vĂ o theo GuaranteeNo): myPmt_Guarantee_Upd_DateEnd_01 + _DateEnd_Discount â€” cĂ³ á»Ÿ
            //   PaymentGuaranteeApprove_*_20210111 (Biz.HTC.WH.My.cs:10861/11319), PaymentGuaranteeDetailUpdate_New20191225 (TCF :1936),
            //   Pmt_GuaranteeDetail_UpdateDateExpired_Cal/_20210111 (TCF :2405/:3399), PaymentGuaranteeDetailCancel_New20230306 (WH :42505).
            await GrtDiscount.UpdDateEnd01(db, t.OrgId, new[] { g.GuaranteeNo }, user.Identity?.Name ?? "system");
            await GrtDiscount.UpdDateEndDiscount(db, t.OrgId, new[] { g.GuaranteeNo }, user.Identity?.Name ?? "system");
            await db.SaveChangesAsync();
            return Results.Ok(new { updated, totalAmount = g.TotalAmount, notFound = notFound.Distinct().Take(20) });
        }).RequireAuthorization();


        // Sá»­a báº£o lĂ£nh: ngĂ y hiá»‡u lá»±c + giĂ¡ trá»‹ + cá» chiáº¿t kháº¥u theo VIN (port 1:1 FrmEditGrt, 2010.HTC) â€” khá»›p btnApply_Click gá»‘c (chá»‰ dĂ²ng EDIT status má»›i gá»­i).
        app.MapPost("/api/bankgrts/{no}/edit-start", async (string no, GrtStartEditDto dto, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim().ToUpperInvariant();
            var g = await db.BankGuarantees.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.GuaranteeNo == no);
            if (g is null) return Results.NotFound(new { error = "CommonAppData_PaymentGuaranteeNotFound", no });
            var lines = (dto.Lines ?? new()).Where(l => !string.IsNullOrWhiteSpace(l.VIN)).ToList();
            if (lines.Count == 0) return Results.BadRequest(new { error = "PaymentGuaranteeCreate_TableDetailBeBlank", message = "KhĂ´ng cĂ³ dá»¯ liá»‡u Ä‘Æ°á»£c thay Ä‘á»•i." });
            var cars = await db.BankGuaranteeDtls.Where(c => c.OrgId == t.OrgId && c.GuaranteeId == g.Id).ToListAsync();
            var byVin = cars.ToDictionary(c => c.VIN.ToUpperInvariant(), c => c);
            int updated = 0; var notFound = new List<string>();
            foreach (var l in lines)
            {
                var key = l.VIN!.Trim().ToUpperInvariant();
                if (!byVin.TryGetValue(key, out var c)) { notFound.Add(l.VIN!.Trim()); continue; }
                if (l.DateStart.HasValue) c.DateStart = l.DateStart;
                if (l.DateExpired.HasValue) c.DateExpired = l.DateExpired;
                if (l.GrtValue.HasValue) c.GrtValue = l.GrtValue.Value;
                c.FlagDtlDiscount = l.FlagDtlDiscount;
                updated++;
            }
            if (lines.Any(l => l.GrtValue.HasValue)) g.TotalAmount = cars.Sum(c => c.GrtValue);
            await db.SaveChangesAsync();
            return Results.Ok(new { updated, notFound = notFound.Distinct().Take(20) });
        }).RequireAuthorization();


        // Cáº­p nháº­t sá»‘ ngĂ y tráº£ cháº­m (TCLC) theo VIN (port 1:1 FrmEditGrtSoNgayTCLC, 2010.HTC).
        app.MapPost("/api/bankgrts/{no}/edit-deferred", async (string no, GrtDeferredEditDto dto, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim().ToUpperInvariant();
            var g = await db.BankGuarantees.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.GuaranteeNo == no);
            if (g is null) return Results.NotFound(new { error = "CommonAppData_PaymentGuaranteeNotFound", no });
            var lines = (dto.Lines ?? new()).Where(l => !string.IsNullOrWhiteSpace(l.VIN)).ToList();
            if (lines.Count == 0) return Results.BadRequest(new { error = "PaymentGuaranteeCreate_TableDetailBeBlank", message = "KhĂ´ng cĂ³ xe thay Ä‘á»•i." });
            if (lines.Any(l => l.DeferredPaymentDays < 0)) return Results.BadRequest(new { error = "Pmt_Guarantee_UpdateNumberOfDaysDeferredPayment_InvalidNumberOfDaysDeferredPayment", message = "Sá»‘ ngĂ y tráº£ cháº­m khĂ´ng Ä‘Æ°á»£c Ă¢m." });
            var cars = await db.BankGuaranteeDtls.Where(c => c.OrgId == t.OrgId && c.GuaranteeId == g.Id).ToListAsync();
            var byVin = cars.ToDictionary(c => c.VIN.ToUpperInvariant(), c => c);
            int updated = 0; var notFound = new List<string>();
            foreach (var l in lines)
            {
                var key = l.VIN!.Trim().ToUpperInvariant();
                if (!byVin.TryGetValue(key, out var c)) { notFound.Add(l.VIN!.Trim()); continue; }
                c.DeferredPaymentDays = l.DeferredPaymentDays; updated++;
            }
            await db.SaveChangesAsync();
            return Results.Ok(new { updated, notFound = notFound.Distinct().Take(20) });
        }).RequireAuthorization();


        // Cáº­p nháº­t hĂ ng loáº¡t "NgĂ y nháº­n LC/BL gá»‘c" theo sá»‘ báº£o lĂ£nh NH (port 1:1 FrmEditDateRecieveGrtRoot/FrmUpdateGrtDate, 2010.HTC/Sales/Payment).
        // Khá»›p gá»‘c: khĂ³a theo BankGuaranteeNo (khĂ´ng pháº£i VIN) â€” 1 dĂ²ng lÆ°á»›i = 1 báº£o lĂ£nh; cáº£nh bĂ¡o (khĂ´ng cháº·n) náº¿u BankGuaranteeNo trĂ¹ng nhiá»u báº£n ghi, Ă¡p dá»¥ng cho táº¥t cáº£ báº£n trĂ¹ng.
        app.MapPost("/api/bankgrts/date-recieve-root", async (GrtDateRecieveRootDto dto, AppDbContext db, ITenantContext t) =>
        {
            var rows = (dto.Rows ?? new()).Where(r => !string.IsNullOrWhiteSpace(r.BankGuaranteeNo)).ToList();
            if (rows.Count == 0) return Results.BadRequest(new { error = "KhĂ´ng cĂ³ dá»¯ liá»‡u Ä‘Æ°á»£c thay Ä‘á»•i." });
            if (rows.Any(r => r.DateRecieveGrtRoot is null)) return Results.BadRequest(new { error = "NgĂ y nháº­n LC/BL gá»‘c khĂ´ng Ä‘Æ°á»£c trá»‘ng!" });
            int updated = 0; var notFound = new List<string>();
            foreach (var r in rows)
            {
                var no = r.BankGuaranteeNo!.Trim();
                var matches = await db.BankGuarantees.Where(g => g.OrgId == t.OrgId && g.BankGuaranteeNo == no).ToListAsync();
                if (matches.Count == 0) { notFound.Add(no); continue; }
                foreach (var g in matches) { g.DateRecieveGrtRoot = r.DateRecieveGrtRoot; updated++; }
            }
            await db.SaveChangesAsync();
            return Results.Ok(new { updated, notFound = notFound.Distinct().Take(20) });
        }).RequireAuthorization();


        // #316 Cáº­p nháº­t báº£o lĂ£nh â€” PaymentGuaranteeUpdate_New20221212 (Biz.HTC.WH.cs, LIVE WSHTC.64:9171) â† FrmMngGrt.UpdateGrtWorker:2120.
        // Guard: báº£o lĂ£nh pháº£i tá»“n táº¡i + Ä‘Ă£ duyá»‡t "A" (myPayment_CheckGuarantee); ngĂ y & giĂ¡ trá»‹ CK thá»±c tráº£ Ä‘i Cáº¶P
        // (InvalidDiscountPmtDate / InvalidDiscountPmtValue). Ghi: BankGuaranteeNo, DateExpired, DiscountPmtDate/Value, DateRecieveGrtRoot, Fee.
        // #317 má»Ÿ BLOCKED #316: guard Invalid_Req_PaymentDiscount (cĂ³ cáº£ ngĂ y + giĂ¡ trá»‹ CK â‡’ Báº®T BUá»˜C cĂ³ dĂ²ng ÄNCK 'A2' thuá»™c ÄNCK 'S'
        //    cĂ¹ng GuaranteeNo, xe cĂ²n trong BL â€” GuaranteeDetailStatus âˆ‰ {R,C}) + háº­u xá»­ lĂ½ "má»i BL trong ÄNCK Ä‘Ă£ nháº­p CK â‡’ ÄNCK â†’ 'F'".
        //    â ï¸ Pháº§n Gá»¬I EMAIL (DMS40_Email_BatchSendEmail) chÆ°a port â€” Mini chÆ°a cĂ³ háº¡ táº§ng email batch.
        app.MapPost("/api/bankgrts/{no}/update", async (string no, GrtUpdateDto dto, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim().ToUpperInvariant();
            var g = await db.BankGuarantees.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.GuaranteeNo == no);
            if (g is null) return Results.NotFound(new { error = "CommonAppData_PaymentGuaranteeNotFound", no });
            if (g.Status != "A") return Results.BadRequest(new { error = "CommonAppData_PaymentGuaranteeStatusNotMatched", status = g.Status, message = $"Chá»‰ cáº­p nháº­t báº£o lĂ£nh Ä‘Ă£ duyá»‡t (Ä‘ang: {g.Status})." });
            var hasVal = dto.DiscountPmtValue is not null; var hasDate = dto.DiscountPmtDate is not null;
            if (hasVal && !hasDate) return Results.BadRequest(new { error = "PaymentGuaranteeUpdate_InvalidDiscountPmtDate", message = "CĂ³ giĂ¡ trá»‹ chiáº¿t kháº¥u thá»±c tráº£ nhÆ°ng thiáº¿u ngĂ y." });
            if (!hasVal && hasDate) return Results.BadRequest(new { error = "PaymentGuaranteeUpdate_InvalidDiscountPmtValue", message = "CĂ³ ngĂ y chiáº¿t kháº¥u thá»±c tráº£ nhÆ°ng thiáº¿u giĂ¡ trá»‹." });
            if (hasVal && hasDate)
            {
                var grtVins = await db.BankGuaranteeDtls.Where(d => d.OrgId == t.OrgId && d.GuaranteeId == g.Id && d.GuaranteeDetailStatus != "R" && d.GuaranteeDetailStatus != "C")
                    .Select(d => d.VIN).ToListAsync();
                var okDnck = await (from l in db.ReqPaymentDiscountLines
                                    join h in db.ReqPaymentDiscounts on l.ReqId equals h.Id
                                    where l.OrgId == t.OrgId && l.GuaranteeNo == no && l.PmtDctDtlStatus == "A2" && h.PmtDctStatus == "S" && grtVins.Contains(l.VIN)
                                    select l.Id).AnyAsync();
                if (!okDnck) return Results.BadRequest(new { error = "PaymentGuaranteeUpdate_Invalid_Req_PaymentDiscount", message = "Báº£o lĂ£nh chÆ°a cĂ³ Äá» nghá»‹ chiáº¿t kháº¥u Ä‘Ă£ kĂ½.", no });
            }
            // Nguá»“n ghi Ä‘Ă¨ cáº£ 6 cá»™t theo Ä‘Ăºng giĂ¡ trá»‹ gá»­i lĂªn (rá»—ng â‡’ NULL).
            g.BankGuaranteeNo = (dto.BankGuaranteeNo ?? "").Trim();
            g.DateExpired = dto.DateExpired;
            g.DiscountPmtDate = dto.DiscountPmtDate?.Date;
            g.DiscountPmtValue = dto.DiscountPmtValue;
            g.DateRecieveGrtRoot = dto.DateRecieveGrtRoot;
            g.Fee = dto.Fee;
            await db.SaveChangesAsync();
            // Háº­u xá»­ lĂ½: má»—i ÄNCK 'S' cĂ³ chá»©a BL nĂ y â€” náº¿u Má»ŒI BL trong ÄNCK Ä‘á»u Ä‘Ă£ cĂ³ DiscountPmtValue â‡’ PmtDctStatus = 'F'.
            var finished = new List<string>();
            if (hasVal)
            {
                var reqIds = await (from l in db.ReqPaymentDiscountLines join h in db.ReqPaymentDiscounts on l.ReqId equals h.Id
                                    where l.OrgId == t.OrgId && l.GuaranteeNo == no && h.PmtDctStatus == "S" select h.Id).Distinct().ToListAsync();
                foreach (var rid in reqIds)
                {
                    var grtNos = await db.ReqPaymentDiscountLines.Where(l => l.OrgId == t.OrgId && l.ReqId == rid && l.GuaranteeNo != null)
                        .Select(l => l.GuaranteeNo!).Distinct().ToListAsync();
                    var vals = await db.BankGuarantees.Where(x => x.OrgId == t.OrgId && grtNos.Contains(x.GuaranteeNo)).Select(x => x.DiscountPmtValue).ToListAsync();
                    if (vals.Count > 0 && vals.All(v => v != null))
                    {
                        var h = await db.ReqPaymentDiscounts.FirstAsync(x => x.Id == rid);
                        h.PmtDctStatus = "F"; finished.Add(h.PaymentDiscountNo);
                    }
                }
                if (finished.Count > 0) await db.SaveChangesAsync();
            }
            return Results.Ok(new { g.GuaranteeNo, g.BankGuaranteeNo, g.DateExpired, g.DiscountPmtDate, g.DiscountPmtValue, g.DateRecieveGrtRoot, g.Fee, finishedPaymentDiscounts = finished });
        }).RequireAuthorization();


        app.MapPost("/api/bankgrts/{no}/{action}", async (
            string no, string action, AppDbContext db, ITenantContext t,
            System.Security.Claims.ClaimsPrincipal user, int? termActualQ, string? remark) =>
        {
            if (action is not ("approve" or "reject" or "settle")) return Results.BadRequest(new { error = "action = approve|reject|settle" });
            no = no.Trim().ToUpperInvariant();
            var g = await db.BankGuarantees.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.GuaranteeNo == no);
            if (g is null) return Results.NotFound(new { error = "CommonAppData_PaymentGuaranteeNotFound", no });
            if (action is "approve" or "reject")
            {
                if (g.Status != "P") return Results.BadRequest(new { error = "CommonAppData_PaymentGuaranteeStatusNotMatched", status = g.Status, message = $"Báº£o lĂ£nh khĂ´ng á»Ÿ tráº¡ng thĂ¡i chá» duyá»‡t (Ä‘ang: {g.Status})." });
                if (action == "approve")
                {
                    // Guard cá»§a nguá»“n (Biz.HTC.WH.My.cs:10600-10630): Cáº¢ ká»³ háº¡n Ä‘Äƒng kĂ½ LáºªN ká»³ háº¡n thá»±c táº¿
                    // pháº£i >= WarningPeriod, má»—i cĂ¡i má»™t mĂ£ lá»—i riĂªng.
                    var termActual = termActualQ ?? g.TermActual;
                    if (g.Term < BankGrtWarningPeriod)
                        return Results.BadRequest(new { error = "PaymentGuaranteeApprove_InvalidTerm", term = g.Term, minTerm = BankGrtWarningPeriod, message = $"Ká»³ háº¡n báº£o lĂ£nh pháº£i >= {BankGrtWarningPeriod} (Ä‘ang: {g.Term})." });
                    if (termActual < BankGrtWarningPeriod)
                        return Results.BadRequest(new { error = "PaymentGuaranteeApprove_InvalidTermActual", termActual, minTerm = BankGrtWarningPeriod, message = $"Ká»³ háº¡n thá»±c táº¿ pháº£i >= {BankGrtWarningPeriod} (Ä‘ang: {termActual})." });
                    g.Status = "A"; g.ApprovedAt = DateTime.Now;
                    g.TermActual = termActual;
                    // GiĂ¡ trá»‹ DáºªN XUáº¤T cá»§a nguá»“n â€” khĂ´ng pháº£i nháº­p tay.
                    g.TermWarning = termActual - BankGrtWarningPeriod;
                }
                else
                {
                    g.Status = "R";
                    if (!string.IsNullOrWhiteSpace(remark)) g.RemarkReject = remark!.Trim();
                }
                g.ApprovedBy = user.Identity?.Name ?? "system";

                // đŸ”´ Nguá»“n LAN tráº¡ng thĂ¡i xuá»‘ng Táº¤T Cáº¢ dĂ²ng chi tiáº¿t (Biz.HTC.WH.My.cs:10675-10681).
                var dtls = await db.BankGuaranteeDtls.Where(x => x.OrgId == t.OrgId && x.GuaranteeId == g.Id).ToListAsync();
                foreach (var d in dtls) d.GuaranteeDetailStatus = g.Status;
            }
            else // settle = táº¥t toĂ¡n
            {
                if (g.Status != "A") return Results.BadRequest(new { error = "CommonAppData_PaymentGuaranteeStatusNotMatched", status = g.Status, message = "Chá»‰ táº¥t toĂ¡n báº£o lĂ£nh Ä‘Ă£ duyá»‡t." });
                if (g.FlagSettled == "1") return Results.BadRequest(new { error = "PaymentGuaranteeSettle_AlreadySettled", message = "Báº£o lĂ£nh Ä‘Ă£ táº¥t toĂ¡n." });
                g.FlagSettled = "1"; g.SettledAt = DateTime.Now;
            }
            await db.SaveChangesAsync();
            if (action is "approve" or "reject")
            {
            // #352 hiá»‡u á»©ng phá»¥ nguá»“n (lá»‘i vĂ o theo GuaranteeNo): myPmt_Guarantee_Upd_DateEnd_01 + _DateEnd_Discount â€” cĂ³ á»Ÿ
            //   PaymentGuaranteeApprove_*_20210111 (Biz.HTC.WH.My.cs:10861/11319), PaymentGuaranteeDetailUpdate_New20191225 (TCF :1936),
            //   Pmt_GuaranteeDetail_UpdateDateExpired_Cal/_20210111 (TCF :2405/:3399), PaymentGuaranteeDetailCancel_New20230306 (WH :42505).
                await GrtDiscount.UpdDateEnd01(db, t.OrgId, new[] { g.GuaranteeNo }, user.Identity?.Name ?? "system");
                await GrtDiscount.UpdDateEndDiscount(db, t.OrgId, new[] { g.GuaranteeNo }, user.Identity?.Name ?? "system");
                await db.SaveChangesAsync();
            }
            return Results.Ok(new { g.GuaranteeNo, g.Status, g.FlagSettled, g.TermActual, g.TermWarning, g.RemarkReject, g.DateEnd, g.DateEnd_Discount });
        }).RequireAuthorization();


        // #30084 Ná»£ lá»›n: Huá»· dĂ²ng xe trong báº£o lĂ£nh (PaymentGuaranteeDetailCancel_New20230306)
        app.MapPost("/api/bankgrts/{no}/cancel-car", async (
            string no, BankGrtCancelCarDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            if (string.IsNullOrWhiteSpace(dto.RemarkCancel)) return Results.BadRequest(new { error = "PaymentGuaranteeDetailCancel_InvalidRemarkCancel" });
            no = no.Trim().ToUpperInvariant();
            var g = await db.BankGuarantees.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.GuaranteeNo == no);
            if (g is null) return Results.NotFound(new { error = "CommonAppData_PaymentGuaranteeNotFound", no });

            var vin = dto.Vin?.Trim().ToUpperInvariant();
            var carId = dto.CarId?.Trim();
            var dtl = await db.BankGuaranteeDtls.FirstOrDefaultAsync(c => c.OrgId == t.OrgId && c.GuaranteeId == g.Id
                && (c.VIN == vin || (carId != null && c.CarId == carId)));
            if (dtl is null) return Results.NotFound(new { error = "CommonAppData_PaymentGuaranteeDetailNotFound", no, vin });

            if (dtl.GuaranteeDetailStatus != "A")
                return Results.BadRequest(new { error = "PaymentGuaranteeDetailCancel_GrtDtlStatusNotApproved" });

            // Guard 1: YĂªu cáº§u há»“ sÆ¡ xe (DocReqCar)
            var docReqs = await db.DocReqCars.Where(x => x.OrgId == t.OrgId && (x.Vin == dtl.VIN || (dtl.CarId != null && x.Vin == dtl.CarId))).AsNoTracking().ToListAsync();
            if (docReqs.Any(x => x.DRDtlStatus != "C" && x.DRDtlStatus != "R"))
                return Results.BadRequest(new { error = "PaymentGuaranteeDetailCancel_InvalidDRDtlStatus" });

            // Guard 2: Tá»•ng thanh toĂ¡n cho xe nĂ y pháº£i = 0
            var pmtDetails = await (from pd in db.PmtPaymentDetails
                                    join p in db.PmtPayments on pd.PaymentNo equals p.PaymentNo
                                    where pd.OrgId == t.OrgId && p.OrgId == t.OrgId
                                       && pd.GuaranteeNo == g.GuaranteeNo
                                       && (pd.CarId == dtl.VIN || (dtl.CarId != null && pd.CarId == dtl.CarId))
                                       && (p.PaymentStatus == "P" || p.PaymentStatus == "A" || p.PaymentStatus == "F")
                                    select pd.Amount).ToListAsync();
            decimal sumPmt = pmtDetails.Sum(a => a ?? 0m);
            if (sumPmt > 0)
                return Results.BadRequest(new { error = "PaymentGuaranteeDetailCancel_AccumulatePaymentNotZero" });

            // Update detail
            dtl.GuaranteeDetailStatus = "C";
            dtl.RemarkCancel = dto.RemarkCancel.Trim();
            dtl.CancelDTime = DateTime.Now;
            dtl.CancelBy = user.Identity?.Name ?? "system";
            dtl.GrtValue = 0; // Tráº£ láº¡i háº¡n má»©c (BizHTC.WH.cs:40003 myPmt_GuaranteeDetail_Upd_GuaranteeValue)

            // Cascade update header (myPmt_Guarantee_Upd_GrtStatus01_New20181119)
            var allDtls = await db.BankGuaranteeDtls.Where(c => c.OrgId == t.OrgId && c.GuaranteeId == g.Id).ToListAsync();
            var activeStatuses = new[] { "P", "A", "A1", "A2", "F" };
            if (!allDtls.Any(d => activeStatuses.Contains(d.GuaranteeDetailStatus)))
            {
                g.Status = "C";
                g.CancelDate = DateTime.Now;
                g.CancelBy = user.Identity?.Name ?? "system";
            }
            // Update TotalAmount
            g.TotalAmount = allDtls.Sum(d => d.GrtValue);

            await db.SaveChangesAsync();

            // Hiá»‡u á»©ng phá»¥: tĂ­nh láº¡i ngĂ y káº¿t thĂºc
            await GrtDiscount.UpdDateEnd01(db, t.OrgId, new[] { g.GuaranteeNo }, user.Identity?.Name ?? "system");
            await GrtDiscount.UpdDateEndDiscount(db, t.OrgId, new[] { g.GuaranteeNo }, user.Identity?.Name ?? "system");

            await db.SaveChangesAsync();

            return Results.Ok(new {
                g.GuaranteeNo, g.Status, g.TotalAmount, g.CancelDate,
                dtl.VIN, dtl.GuaranteeDetailStatus, dtl.RemarkCancel, dtl.CancelDTime
            });
        }).RequireAuthorization();


        // ===== Lá»‡nh xuáº¥t xe - NH xĂ¡c nháº­n nháº­n xe (BankDeliveryOrder â€” port 1:1 FrmBankDO, cá»¥m Bank) =====
        app.MapGet("/api/bankdos", async (AppDbContext db, ITenantContext t, string? dealer, string? doNo, string? status,
            string? bankAbilityPattern, string? buAbilityPattern) =>
        {
            var q = db.BankDeliveryOrders.Where(d => d.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(dealer)) q = q.Where(d => d.DealerCode == dealer);
            if (!string.IsNullOrWhiteSpace(doNo)) q = q.Where(d => d.DONo.Contains(doNo!) || d.SOCode.Contains(doNo!));
            if (!string.IsNullOrWhiteSpace(status)) q = q.Where(d => d.Status == status);
            // đŸ”´ RBAC cá»•ng ngĂ¢n hĂ ng â€” Ráº¼ NHĂNH THEO VAI TRĂ’ (TERP.BizBank/Report.cs:282-294).
            // Port cÅ© KHĂ”NG cĂ³ táº§ng lá»c â‡’ ngĂ¢n hĂ ng Ä‘Äƒng nháº­p tháº¥y DO cá»§a má»i ngĂ¢n hĂ ng khĂ¡c.
            if (!string.IsNullOrWhiteSpace(bankAbilityPattern))
            { var pm = bankAbilityPattern!.Trim().Replace("%", ""); q = q.Where(d => d.GuaranteeType != "0" || d.BankCodeMonitor.Contains(pm)); }
            if (!string.IsNullOrWhiteSpace(buAbilityPattern))
            { var pu = buAbilityPattern!.Trim().Replace("%", ""); q = q.Where(d => d.GuaranteeType != "1" || (d.BankBUCode != null && d.BankBUCode.Contains(pu))); }
            var items = await q.OrderByDescending(d => d.Id).Take(500).Select(d => new
            {
                d.DONo, d.DealerCode, d.SOCode, d.Status, d.CreatedAt, d.ConfirmedAt,
                d.BankCode, d.BankCodeMonitor, d.BankBUCode, d.GuaranteeType,
                d.DealerName, d.DeliveryAddress, d.ApprovedDate, d.ApprovedBy, d.CreatedBy,   // #Round119 Â§12
                cars = db.BankDoCars.Count(c => c.OrgId == t.OrgId && c.DeliveryOrderId == d.Id),
                confirmed = db.BankDoCars.Count(c => c.OrgId == t.OrgId && c.DeliveryOrderId == d.Id && c.ConfirmStatus == "1")
            }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapPost("/api/bankdos", async (BankDoDto dto, AppDbContext db, ITenantContext t) =>
        {
            if (string.IsNullOrWhiteSpace(dto.DealerCode)) return Results.BadRequest(new { error = "CarDeliveryOrderCreate_InvalidDealerCode" });
            var cars = (dto.Cars ?? new()).Where(c => !string.IsNullOrWhiteSpace(c.VIN)).ToList();
            if (cars.Count == 0) return Results.BadRequest(new { error = "CarDeliveryOrderCreate_TableDetailBeBlank" });
            var dupe = cars.GroupBy(c => c.VIN.Trim().ToUpperInvariant()).FirstOrDefault(g => g.Count() > 1);
            if (dupe != null) return Results.BadRequest(new { error = "CarDeliveryOrderCreate_DuplicateKeyDetail", key = dupe.Key });
            var no = "DO" + DateTime.Now.ToString("yyMMddHHmmss");
            var d2 = new BankDeliveryOrder { OrgId = t.OrgId, DONo = no, BankCode = dto.BankCode ?? "", BankCodeMonitor = dto.BankCodeMonitor ?? "", BankBUCode = dto.BankBUCode, GuaranteeType = (dto.GuaranteeType ?? "").Trim().ToUpperInvariant(), DealerCode = dto.DealerCode.Trim(), SOCode = dto.SOCode ?? "", Status = "Open",
                DealerName = dto.DealerName, DeliveryAddress = dto.DeliveryAddress, ApprovedDate = dto.ApprovedDate, ApprovedBy = dto.ApprovedBy, CreatedBy = dto.CreatedBy };
            db.BankDeliveryOrders.Add(d2); await db.SaveChangesAsync();
            foreach (var c in cars)
                db.BankDoCars.Add(new BankDoCar { OrgId = t.OrgId, DeliveryOrderId = d2.Id, VIN = c.VIN.Trim().ToUpperInvariant(), CarId = c.CarId ?? "", BankGrtNo = c.BankGrtNo ?? "", SpecCode = c.SpecCode ?? "", ColorCode = c.ColorCode ?? "", DeliveryExpectedDate = c.DeliveryExpectedDate, DeliveryOutDate = c.DeliveryOutDate, ConfirmStatus = "0",
                    StorageCode = c.StorageCode, DeliveryStartDate = c.DeliveryStartDate, DeliveryEndDate = c.DeliveryEndDate, DeliveryRemark = c.DeliveryRemark, ConfirmBy = c.ConfirmBy, DlrCtrNo = c.DlrCtrNo });
            await db.SaveChangesAsync();
            return Results.Ok(new { d2.DONo, cars = cars.Count, d2.DealerName, d2.DeliveryAddress, d2.ApprovedDate, d2.ApprovedBy, d2.CreatedBy });
        }).RequireAuthorization();


        app.MapGet("/api/bankdos/{no}/cars", async (string no, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim().ToUpperInvariant();
            var d = await db.BankDeliveryOrders.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DONo == no);
            if (d is null) return Results.NotFound(new { error = "CommonAppData_CarDeliveryOrderNotFound", no });
            var cars = await db.BankDoCars.Where(c => c.OrgId == t.OrgId && c.DeliveryOrderId == d.Id)
                .Select(c => new { c.VIN, c.CarId, c.BankGrtNo, c.SpecCode, c.ColorCode, c.DeliveryExpectedDate, c.DeliveryOutDate, c.ConfirmStatus, c.ConfirmRemark, c.ConfirmedAt,
                    c.StorageCode, c.DeliveryStartDate, c.DeliveryEndDate, c.DeliveryRemark, c.ConfirmBy, c.DlrCtrNo }).ToListAsync();   // #Round119 Â§12
            return Results.Ok(new { d.DONo, d.DealerCode, d.SOCode, d.Status, d.CreatedAt, d.ConfirmedAt,
                d.BankCode, d.BankCodeMonitor, d.BankBUCode, d.GuaranteeType,   // #1370 Â§12
                d.DealerName, d.DeliveryAddress, d.ApprovedDate, d.ApprovedBy, d.CreatedBy,   // #Round119 Â§12
                count = cars.Count, cars });
        }).RequireAuthorization();


        // NH xĂ¡c nháº­n nháº­n 1 xe; khi táº¥t cáº£ xe Ä‘Ă£ nháº­n -> header Confirmed.
        app.MapPost("/api/bankdos/{no}/cars/{vin}/confirm", async (string no, string vin, BankDoConfirmDto? body, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim().ToUpperInvariant(); vin = vin.Trim().ToUpperInvariant();
            var d = await db.BankDeliveryOrders.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DONo == no);
            if (d is null) return Results.NotFound(new { error = "CommonAppData_CarDeliveryOrderNotFound", no });
            var car = await db.BankDoCars.FirstOrDefaultAsync(c => c.OrgId == t.OrgId && c.DeliveryOrderId == d.Id && c.VIN == vin);
            if (car is null) return Results.NotFound(new { error = "CommonAppData_CarDeliveryOrderDetailNotFound", vin });
            if (car.ConfirmStatus == "1") return Results.BadRequest(new { error = "CommonAppData_CarDeliveryOrderDetailConfirmStatusNotMatched" });
            car.ConfirmStatus = "1"; car.ConfirmRemark = body?.Remark ?? ""; car.ConfirmedAt = DateTime.Now;
            await db.SaveChangesAsync();
            var remain = await db.BankDoCars.CountAsync(c => c.OrgId == t.OrgId && c.DeliveryOrderId == d.Id && c.ConfirmStatus != "1");
            if (remain == 0 && d.Status == "Open") { d.Status = "Confirmed"; d.ConfirmedAt = DateTime.Now; await db.SaveChangesAsync(); }
            return Results.Ok(new { car.VIN, confirmStatus = car.ConfirmStatus, doStatus = d.Status, remain });
        }).RequireAuthorization();


        app.MapPost("/api/bankdos/{no}/confirmall", async (string no, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim().ToUpperInvariant();
            var d = await db.BankDeliveryOrders.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DONo == no);
            if (d is null) return Results.NotFound(new { error = "CommonAppData_CarDeliveryOrderNotFound", no });
            var pending = await db.BankDoCars.Where(c => c.OrgId == t.OrgId && c.DeliveryOrderId == d.Id && c.ConfirmStatus != "1").ToListAsync();
            if (pending.Count == 0) return Results.BadRequest(new { error = "CommonAppData_CarDeliveryOrderDetailConfirmStatusNotMatched" });
            foreach (var c in pending) { c.ConfirmStatus = "1"; c.ConfirmedAt = DateTime.Now; }
            d.Status = "Confirmed"; d.ConfirmedAt = DateTime.Now;
            await db.SaveChangesAsync();
            return Results.Ok(new { d.DONo, status = d.Status, confirmed = pending.Count });
        }).RequireAuthorization();


        // ===== BiĂªn báº£n váº­n chuyá»ƒn (BankTransportMinute â€” port 1:1 FrmBankTransportMinutes, cá»¥m Bank) =====
        app.MapGet("/api/banktms", async (AppDbContext db, ITenantContext t, string? dealer, string? bank, string? tmNo, string? status,
            string? bankAbilityPattern, string? buAbilityPattern) =>
        {
            var q = db.BankTransportMinutes.Where(m => m.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(dealer)) q = q.Where(m => m.DealerCode == dealer);
            if (!string.IsNullOrWhiteSpace(bank)) q = q.Where(m => m.BankCode == bank || m.BankCodeMonitor == bank);
            if (!string.IsNullOrWhiteSpace(tmNo)) q = q.Where(m => m.TransportMinutesNo.Contains(tmNo!));
            if (!string.IsNullOrWhiteSpace(status)) q = q.Where(m => m.Status == status);
            if (!string.IsNullOrWhiteSpace(bankAbilityPattern))
            { var pm = bankAbilityPattern!.Trim().Replace("%", ""); q = q.Where(m => m.GuaranteeType != "0" || m.BankCodeMonitor.Contains(pm)); }
            if (!string.IsNullOrWhiteSpace(buAbilityPattern))
            { var pu = buAbilityPattern!.Trim().Replace("%", ""); q = q.Where(m => m.GuaranteeType != "1" || (m.BankBUCode != null && m.BankBUCode.Contains(pu))); }
            var items = await q.OrderByDescending(m => m.Id).Take(500).Select(m => new
            {
            // đŸ”´ RBAC cá»•ng ngĂ¢n hĂ ng â€” cĂ¹ng máº«u ráº½ nhĂ¡nh vai trĂ² (TERP.BizBank/Report.cs:690-713).
                m.TransportMinutesNo, m.DealerCode, m.BankCode, m.BankCodeMonitor, m.Status, m.DLApprDateTime, m.HTCAppr2DateTime, m.CreatedAt,
                m.BankBUCode, m.GuaranteeType,
                m.DLApprBy, m.HTCAppr2By, m.HTCCancelDateTime, m.HTCCancelBy, m.DLTransportMinutesStatus, m.HTCTransportMinutesStatus, m.FilePath,   // #Round119 Â§12
                cars = db.BankTmCars.Count(c => c.OrgId == t.OrgId && c.TransportMinuteId == m.Id)
            }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapPost("/api/banktms", async (BankTmDto dto, AppDbContext db, ITenantContext t) =>
        {
            if (string.IsNullOrWhiteSpace(dto.DealerCode)) return Results.BadRequest(new { error = "Car_TransportMinutes_Create_CheckInputMaster" });
            var cars = (dto.Cars ?? new()).Where(c => !string.IsNullOrWhiteSpace(c.VIN)).ToList();
            if (cars.Count == 0) return Results.BadRequest(new { error = "Car_TransportMinutes_Create_TableBlank" });
            var dupe = cars.GroupBy(c => c.VIN.Trim().ToUpperInvariant()).FirstOrDefault(g => g.Count() > 1);
            if (dupe != null) return Results.BadRequest(new { error = "Car_TransportMinutes_Create_CheckInputDetail", key = dupe.Key });
            var no = "BBVC" + DateTime.Now.ToString("yyMMddHHmmss");
            var m2 = new BankTransportMinute { OrgId = t.OrgId, TransportMinutesNo = no, DealerCode = dto.DealerCode.Trim(), BankCode = dto.BankCode ?? "", BankCodeMonitor = dto.BankCodeMonitor ?? "", Status = "Draft",
                DLApprBy = dto.DLApprBy, HTCAppr2By = dto.HTCAppr2By, HTCCancelDateTime = dto.HTCCancelDateTime, HTCCancelBy = dto.HTCCancelBy, DLTransportMinutesStatus = dto.DLTransportMinutesStatus ?? "P", HTCTransportMinutesStatus = dto.HTCTransportMinutesStatus ?? "P", FilePath = dto.FilePath };
            db.BankTransportMinutes.Add(m2); await db.SaveChangesAsync();
            foreach (var c in cars)
                db.BankTmCars.Add(new BankTmCar { OrgId = t.OrgId, TransportMinuteId = m2.Id, VIN = c.VIN.Trim().ToUpperInvariant(), CarId = c.CarId ?? "", EngineNo = c.EngineNo ?? "", SOCode = c.SOCode ?? "", GuaranteeNo = c.GuaranteeNo ?? "", DlrCtrNo = c.DlrCtrNo ?? "", ColorCode = c.ColorCode ?? "",
                    DeliveryOrderNo = c.DeliveryOrderNo, TransportReqNo = c.TransportReqNo, TransportMinutesDtlStatus = c.TransportMinutesDtlStatus ?? "P" });
            await db.SaveChangesAsync();
            return Results.Ok(new { m2.TransportMinutesNo, cars = cars.Count, m2.DLApprBy, m2.HTCAppr2By, m2.HTCCancelDateTime, m2.HTCCancelBy, m2.DLTransportMinutesStatus, m2.HTCTransportMinutesStatus, m2.FilePath });
        }).RequireAuthorization();


        app.MapGet("/api/banktms/{no}/cars", async (string no, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim().ToUpperInvariant();
            var m = await db.BankTransportMinutes.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.TransportMinutesNo == no);
            if (m is null) return Results.NotFound(new { error = "Car_TransportMinutes_CheckDB_TransportMinutesNoNotFound", no });
            var cars = await db.BankTmCars.Where(c => c.OrgId == t.OrgId && c.TransportMinuteId == m.Id)
                .Select(c => new { c.VIN, c.CarId, c.EngineNo, c.SOCode, c.GuaranteeNo, c.DlrCtrNo, c.ColorCode,
                    c.DeliveryOrderNo, c.TransportReqNo, c.TransportMinutesDtlStatus }).ToListAsync();   // #Round119 Â§12
            return Results.Ok(new { m.TransportMinutesNo, m.DealerCode, m.BankCode, m.BankCodeMonitor, m.Status, m.DLApprDateTime, m.HTCAppr2DateTime, m.CreatedAt,
                m.BankBUCode, m.GuaranteeType,   // #1373 Â§12
                m.DLApprBy, m.HTCAppr2By, m.HTCCancelDateTime, m.HTCCancelBy, m.DLTransportMinutesStatus, m.HTCTransportMinutesStatus, m.FilePath,   // #Round119 Â§12
                count = cars.Count, cars });
        }).RequireAuthorization();


        // KĂ½ kĂ©p: ÄL kĂ½ (dealer) + HTC kĂ½ (htc); Ä‘á»§ 2 chá»¯ kĂ½ -> Approved (ÄĂ£ kĂ½).
        app.MapPost("/api/banktms/{no}/sign/{side}", async (string no, string side, AppDbContext db, ITenantContext t) =>
        {
            if (side is not ("dealer" or "htc")) return Results.BadRequest(new { error = "side = dealer|htc" });
            no = no.Trim().ToUpperInvariant();
            var m = await db.BankTransportMinutes.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.TransportMinutesNo == no);
            if (m is null) return Results.NotFound(new { error = "Car_TransportMinutes_CheckDB_TransportMinutesNoNotFound", no });
            if (m.Status == "Cancel") return Results.BadRequest(new { error = "Car_TransportMinutes_CheckDB_InvalidTransportMinutesStatusNotMatch" });
            if (m.Status == "Approved") return Results.BadRequest(new { error = "Car_TransportMinutes_CheckDB_InvalidTransportMinutesStatusNotMatch" });
            if (side == "dealer")
            {
                if (m.DLApprDateTime != null) return Results.BadRequest(new { error = "Car_TransportMinutes_CheckDB_InvalidDLTransportMinutesStatusNotMatch" });
                m.DLApprDateTime = DateTime.Now;
            }
            else
            {
                if (m.HTCAppr2DateTime != null) return Results.BadRequest(new { error = "Car_TransportMinutes_CheckDB_InvalidHTCTransportMinutesStatusNotMatch" });
                m.HTCAppr2DateTime = DateTime.Now;
            }
            if (m.DLApprDateTime != null && m.HTCAppr2DateTime != null) m.Status = "Approved";
            await db.SaveChangesAsync();
            return Results.Ok(new { m.TransportMinutesNo, m.Status, dlSigned = m.DLApprDateTime != null, htcSigned = m.HTCAppr2DateTime != null });
        }).RequireAuthorization();


        app.MapPost("/api/banktms/{no}/cancel", async (string no, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim().ToUpperInvariant();
            var m = await db.BankTransportMinutes.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.TransportMinutesNo == no);
            if (m is null) return Results.NotFound(new { error = "Car_TransportMinutes_CheckDB_TransportMinutesNoNotFound", no });
            if (m.Status == "Approved") return Results.BadRequest(new { error = "Car_TransportMinutes_CheckDB_InvalidTransportMinutesStatusNotMatch" });
            m.Status = "Cancel";
            await db.SaveChangesAsync();
            return Results.Ok(new { m.TransportMinutesNo, m.Status });
        }).RequireAuthorization();


        // ===== Phiáº¿u thanh toĂ¡n ngĂ¢n hĂ ng (BankPayment â€” port 1:1 FrmMngPM, cá»¥m Bank) =====
        // ===== đŸ”´ #203 Há»¢P NHáº¤T `/api/bankpms` vá» Ä‘Ăºng báº£ng nguá»“n `Pmt_Payment` =====
        // Tiáº¿p ná»£ #202 (Ä‘Ă£ ghi CĂ“ DANH SĂCH). Äá»‘i chiáº¿u nguá»“n xong:
        //  Â· `PaymentPaymentCreate_New20191202` (BankIntergration/BizHTC.MBBank.cs:446-460) ghi `Pmt_PaymentDetail`
        //    Ä‘Ăºng **5 cá»™t**: `PaymentNo` Â· `CarId` Â· `GuaranteeNo` Â· `DlrCtrNo` Â· `Amount`. KhĂ´ng hÆ¡n.
        //  Â· 11 cá»™t "thá»«a" cá»§a `BankPaymentCar` KHĂ”NG thuá»™c báº£ng chi tiáº¿t mĂ  lĂ  **dá»¯ liá»‡u DáºªN XUáº¤T / cá»§a báº£ng khĂ¡c**:
        //    `AmountAccum` = `Sum(pmpd_Accum.Amount)` trong bĂ¡o cĂ¡o (DataWH/Biz.HTC.WH.My.cs:1871);
        //    `UnitPriceActual` lĂ  cá»™t cá»§a `Car_Car` (`cc.UnitPriceActual`); VIN/ModelCode/SpecCode/ColorCode láº¥y báº±ng
        //    JOIN `Car_Car`â†’`Car_VIN`. Port cÅ© Ä‘Ă£ **lÆ°u cá»©ng dá»¯ liá»‡u dáº«n xuáº¥t vĂ o báº£ng chi tiáº¿t**.
        //  â‡’ `PmtPayment`/`PmtPaymentDetail` (#155) lĂ  báº£n ÄĂNG; cá»¥m nĂ y chuyá»ƒn sang dĂ¹ng chĂºng.
        //    `BankPayment`/`BankPaymentCar` trá»Ÿ thĂ nh entity CHáº¾T (giá»¯ class Ä‘á»ƒ khĂ´ng phĂ¡ dá»¯ liá»‡u cÅ©).
        app.MapGet("/api/bankpms", async (AppDbContext db, ITenantContext t, string? dealer, string? pmNo, string? status) =>
        {
            var q = db.PmtPayments.Where(p => p.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(dealer)) q = q.Where(p => p.DealerCode == dealer);
            if (!string.IsNullOrWhiteSpace(pmNo)) q = q.Where(p => p.PaymentNo.Contains(pmNo!) || (p.BankPaymentNo != null && p.BankPaymentNo.Contains(pmNo!)));
            if (!string.IsNullOrWhiteSpace(status)) q = q.Where(p => p.PaymentStatus == status);
            var items = await q.OrderByDescending(p => p.Id).Take(500).Select(p => new
            {
                p.PaymentNo, p.BankPaymentNo, p.DealerCode, p.BankCodeSend, p.BankCodeReceive, p.Funds, p.TotalAmount,
                p.PaymentStatus, p.AccountingRecordNo, p.CreatedDate, p.ApprovedDate, p.InterestRate, p.LoanPeriod,
                p.PaymentEndDate, p.TCF_MaGiaoDich, p.TCF_RemarkTranfer, p.TCF_AutoId, p.TCF_BSInputNo, p.FlagDMS_TCF, p.LogLUDateTime, p.LogLUBy,   // #332
                p.BulkInfo, p.StatusMapTCF, p.NewAccountingRecordNo, // #Round122 Â§12
                cars = db.PmtPaymentDetails.Count(c => c.OrgId == t.OrgId && c.PaymentNo == p.PaymentNo)
            }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapPost("/api/bankpms", async (BankPmDto dto, AppDbContext db, ITenantContext t) =>
        {
            if (string.IsNullOrWhiteSpace(dto.DealerCode)) return Results.BadRequest(new { error = "ErrHTC.CommonAppData_InvalidDealerCode", message = "ChÆ°a chá»n Ä‘áº¡i lĂ½." });
            if (string.IsNullOrWhiteSpace(dto.BankCodeReceive)) return Results.BadRequest(new { error = "ErrHTC.PaymentPaymentCreate_BankCodeReceiveIsEmpty", message = "ChÆ°a chá»n ngĂ¢n hĂ ng nháº­n." });
            var cars = (dto.Cars ?? new()).Where(c => !string.IsNullOrWhiteSpace(c.VIN)).ToList();
            if (cars.Count == 0) return Results.BadRequest(new { error = "ErrHTC.PaymentPaymentCreate_TableDetailBeBlank", message = "ChÆ°a cĂ³ xe trĂªn phiáº¿u thanh toĂ¡n." });
            var dupe = cars.GroupBy(c => c.VIN.Trim().ToUpperInvariant()).FirstOrDefault(g => g.Count() > 1);
            if (dupe != null) return Results.BadRequest(new { error = "ErrHTC.PaymentPaymentCreate_DuplicateKeyDetail", message = $"VIN {dupe.Key} bá»‹ trĂ¹ng!" });
            // #30077 guard nguá»“n `myCar_CheckDlrCtrNo` â€” thĂªm má»›i á»Ÿ báº£n 2025 (BankIntergration/BizHTC.MBBank.cs:239-300,
            // gá»i táº¡i :3302 trong `Pmt_Payment_Save_New20230306`), KHĂ”NG cĂ³ á»Ÿ báº£n 20220125 (diff 2 cĂ¢y nguá»“n cĂ¹ng brand).
            // ÄĂ²i DlrCtrNo khĂ´ng rá»—ng VĂ€ pháº£i khá»›p Ä‘Ăºng `Car_Car.DlrCtrNo` hiá»‡n táº¡i cá»§a xe + xe FlagActive="1" â€”
            // cháº·n phiáº¿u thanh toĂ¡n ghi nháº§m sá»‘ há»£p Ä‘á»“ng Ä‘áº¡i lĂ½.
            foreach (var c in cars)
            {
                if (string.IsNullOrWhiteSpace(c.DlrCtrNo)) return Results.BadRequest(new { error = "ErrHTC.PaymentPaymentCreate_DlrCtrNoIsEmpty", message = $"Xe {c.VIN}: chÆ°a cĂ³ sá»‘ há»£p Ä‘á»“ng Ä‘áº¡i lĂ½ (DlrCtrNo)." });
                var carIdResolved = string.IsNullOrWhiteSpace(c.CarId) ? c.VIN.Trim().ToUpperInvariant() : c.CarId!.Trim();
                var carDlr = await db.CarVinMasters.Where(v => v.OrgId == t.OrgId && v.VIN == carIdResolved)
                    .Select(v => new { v.DlrCtrNo, v.FlagActive }).FirstOrDefaultAsync();
                if (carDlr is null || carDlr.FlagActive != "1") return Results.BadRequest(new { error = "ErrHTC.PaymentPaymentApprove_CarBeInactive", message = $"Xe {c.VIN}: khĂ´ng tá»“n táº¡i hoáº·c khĂ´ng active.", carId = carIdResolved });
                if (carDlr.DlrCtrNo != c.DlrCtrNo.Trim()) return Results.BadRequest(new { error = $"Xe {c.VIN}: sá»‘ há»£p Ä‘á»“ng {c.DlrCtrNo} khĂ´ng khá»›p há»£p Ä‘á»“ng hiá»‡n táº¡i cá»§a xe ({carDlr.DlrCtrNo}).", carId = carIdResolved });
            }
            var no = "PTT" + DateTime.Now.ToString("yyMMddHHmmss");
            var p2 = new PmtPayment
            {
                OrgId = t.OrgId, PaymentNo = no, BankPaymentNo = dto.BankPaymentNo, DealerCode = dto.DealerCode.Trim(),
                BankCodeSend = dto.BankCodeSend, BankCodeReceive = dto.BankCodeReceive.Trim(),
                BankAccountSend = dto.BankAccountSend, BankAccountReceive = dto.BankAccountReceive,
                Funds = dto.Funds, BankLending = dto.BankLending, Remark = dto.Remark,
                PaymentStatus = "P",                      // TConst.Stage.Pending
                TotalAmount = cars.Sum(c => c.AmountCurrent),
                TransferType = dto.TransferType,
                LoanPeriod = dto.LoanPeriod,
                InterestRate = dto.InterestRate,
                PaymentType_TTCORTTBL = dto.PaymentType_TTCORTTBL, // #Round113 Â§12
                BulkInfo = dto.BulkInfo, StatusMapTCF = dto.StatusMapTCF, NewAccountingRecordNo = dto.NewAccountingRecordNo // #Round122 Â§12
            };
            db.PmtPayments.Add(p2);
            foreach (var c in cars)
                // #203: chi tiáº¿t chá»‰ giá»¯ ÄĂNG 5 cá»™t cá»§a `Pmt_PaymentDetail`. CĂ¡c trÆ°á»ng VIN/ModelCode/SpecCode/
                //   ColorCode/SOCode/AmountAccum/PercentAccum/UnitPriceActual/PercentCurrent/BankGuaranteeNo mĂ  DTO
                //   cĂ²n nháº­n lĂ  **dá»¯ liá»‡u dáº«n xuáº¥t** â€” nguá»“n KHĂ”NG lÆ°u á»Ÿ Ä‘Ă¢y, GET dá»±ng láº¡i báº±ng join (xem `/cars`).
                db.PmtPaymentDetails.Add(new PmtPaymentDetail
                {
                    OrgId = t.OrgId, PaymentNo = no,
                    CarId = string.IsNullOrWhiteSpace(c.CarId) ? c.VIN.Trim().ToUpperInvariant() : c.CarId!.Trim(),
                    GuaranteeNo = c.GuaranteeNo, DlrCtrNo = c.DlrCtrNo, Amount = c.AmountCurrent,
                    PMGBankCode = c.PMGBankCode, // #Round113 Â§12
                    AmountAccum = c.AmountAccum, PercentAccum = c.PercentAccum, AmountTotal = c.AmountTotal, PaymentTotalPercent = c.PaymentTotalPercent // #Round122 Â§12
                });
            // #344 PostCheck `myPmt_Payment_CheckTotalValue` (Pmt_Payment_Save_* MBBank.cs:3650) â€” vi pháº¡m â‡’ rollback.
            await using (var tx344b = await db.Database.BeginTransactionAsync())
            {
                await db.SaveChangesAsync();
                var bad344b = await PmtCheck.OverDeposit(db, t.OrgId, no);
                if (bad344b is not null) { await tx344b.RollbackAsync(); return Results.BadRequest(bad344b); }
                await tx344b.CommitAsync();
            }
            return Results.Ok(new { p2.PaymentNo, cars = cars.Count, totalAmount = p2.TotalAmount, p2.PaymentType_TTCORTTBL, p2.BulkInfo, p2.StatusMapTCF, p2.NewAccountingRecordNo });
        }).RequireAuthorization();


        app.MapGet("/api/bankpms/{no}/cars", async (string no, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim().ToUpperInvariant();
            var p = await db.PmtPayments.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.PaymentNo == no);
            if (p is null) return Results.NotFound(new { error = "ErrHTC.CommonAppData_PaymentPaymentNotFound", no });
            // #203: 5 cá»™t tháº­t cá»§a `Pmt_PaymentDetail`; ModelCode/SpecCode láº¥y báº±ng JOIN Ä‘Ăºng nhÆ° nguá»“n
            //   (`Pmt_PaymentDetail.CarId` â†’ `Car_Car` â†’ `Car_VIN`), KHĂ”NG lÆ°u cá»©ng trong báº£ng chi tiáº¿t.
            var cars = await db.PmtPaymentDetails.Where(c => c.OrgId == t.OrgId && c.PaymentNo == no)
                .Select(c => new
                {
                    c.CarId, c.GuaranteeNo, c.DlrCtrNo, c.Amount, c.PMGBankCode, // #Round113 Â§12
                    c.AmountAccum, c.PercentAccum, c.AmountTotal, c.PaymentTotalPercent, // #Round122 Â§12
                    vin       = db.CarVinMasters.Where(m => m.OrgId == t.OrgId && m.VIN == c.CarId).Select(m => m.VIN).FirstOrDefault(),
                    modelCode = db.CarVinMasters.Where(m => m.OrgId == t.OrgId && m.VIN == c.CarId).Select(m => m.ModelCode).FirstOrDefault(),
                    specCode  = db.CarVinMasters.Where(m => m.OrgId == t.OrgId && m.VIN == c.CarId).Select(m => m.SpecCode).FirstOrDefault()
                }).ToListAsync();
            return Results.Ok(new { p.PaymentNo, p.BankPaymentNo, p.DealerCode, p.BankCodeSend, p.BankCodeReceive, p.Funds,
                p.PaymentStatus, p.TotalAmount, p.AccountingRecordNo, p.CreatedDate, p.ApprovedDate, p.InterestRate, p.LoanPeriod, p.PaymentType_TTCORTTBL,   // #1372 #Round113 Â§12
                p.BulkInfo, p.StatusMapTCF, p.NewAccountingRecordNo, // #Round122 Â§12
                count = cars.Count, cars });
        }).RequireAuthorization();


        // Duyá»‡t phiáº¿u TT: Draft -> Approved (gĂ¡n sá»‘ ghi sá»• káº¿ toĂ¡n) / Rejected.
        app.MapPost("/api/bankpms/{no}/{action}", async (string no, string action, string? accNo, AppDbContext db, ITenantContext t) =>
        {
            if (action is not ("approve" or "reject")) return Results.BadRequest(new { error = "action = approve|reject" });
            no = no.Trim().ToUpperInvariant();
            var p = await db.PmtPayments.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.PaymentNo == no);
            if (p is null) return Results.NotFound(new { error = "ErrHTC.CommonAppData_PaymentPaymentNotFound", no });
            // đŸ”´ #202 Tá»ª Vá»°NG: nguá»“n ghi `PaymentStatus` báº±ng `TConst.Stage` (P/A/R/C) â€” Ä‘Ă£ grep má»i chá»— gĂ¡n
            //    `["PaymentStatus"] =` trong `TERP.BizHTC`: táº¥t cáº£ Ä‘á»u lĂ  `TConst.Stage.*`. Bá»™ Draft/Approved/Rejected
            //    cá»§a port cÅ© KHĂ”NG cĂ³ á»Ÿ nguá»“n â‡’ Ä‘á»•i + migration trong Seeder.
            //    Lá»‡nh nguá»“n tÆ°Æ¡ng á»©ng cĂ³ tháº­t á»Ÿ cá»•ng WSHTC (cáº£ 32 láº«n 64 bit):
            //    `PaymentPaymentApprove_Approve_New20210601` / `PaymentPaymentApprove_Reject_new20200130`.
            if (p.PaymentStatus != "P") return Results.BadRequest(new { error = "ErrHTC.CommonAppData_PaymentPaymentStatusNotMatched", message = "Phiáº¿u thanh toĂ¡n khĂ´ng á»Ÿ tráº¡ng thĂ¡i chá» duyá»‡t.", current = p.PaymentStatus });
            if (action == "approve")
            {
                p.PaymentStatus = "A"; p.ApprovedDate = DateTime.Now;   // #203: tĂªn cá»™t Ä‘Ăºng nguá»“n
                p.AccountingRecordNo = string.IsNullOrWhiteSpace(accNo) ? "GS" + DateTime.Now.ToString("yyMMddHHmmss") : accNo!.Trim();
            }
            else p.PaymentStatus = "R";
            await db.SaveChangesAsync();
            return Results.Ok(new { p.PaymentNo, p.PaymentStatus, p.AccountingRecordNo });
        }).RequireAuthorization();


        // ===== #5832 DUYá»†T Tá»° Äá»˜NG A (Ä‘á»‘i soĂ¡t TCF) â€” `FrmMngPM.btnAutoAppA_Click` =====
        // Trace: menu sá»‘ng qua `FrmMngPM` (`FrmMain.cs:1946/1955`) â†’ `FrmMngPM_ApproveAuto` (dialog gom tham sá»‘,
        // KHĂ”NG tá»± gá»i biz) â†’ vĂ²ng láº·p gá»i `sv.PaymentPaymentApprove_Approve(...)` má»—i dĂ²ng (`SalesService.cs:34108`)
        // â†’ WS `PaymentPaymentApprove_Approve` (`WSHTC.asmx.cs:10631`) â†’ biz
        // `_biz.PaymentPaymentApprove_Approve_New20210601` (`TCFIntergration/BizHTC.TCFIntergration.cs:7119`) â†’
        // `PaymentPaymentApprove_New20210601` (`DataWH/BizHTC.zTemp.cs:63579`, PRIVATE â€” chá»‰ gá»i Ä‘Æ°á»£c qua lá»›p vá»
        // trĂªn) â†’ `PaymentPaymentApproveX_20210601` (:63781, báº£n `_New20210601`, KHĂC `_X_20191223` cÅ© hÆ¡n cĂ¹ng
        // tĂªn gá»‘c â€” dá»… nháº§m, Ä‘Ă£ Ä‘á»c Ä‘Ăºng báº£n dispatch qua WS). Route `/approve` phĂ­a trĂªn lĂ  duyá»‡t THá»¦ CĂ”NG Ä‘Æ¡n
        // giáº£n (Pâ†’A + AccountingRecordNo); route nĂ y lĂ  duyá»‡t Tá»° Äá»˜NG qua Ä‘á»‘i soĂ¡t sá»• phá»¥ ngĂ¢n hĂ ng (TCF), ghi
        // THĂM 5 cá»™t TCF + PaymentEndDate â€” khĂ¡c háº³n bá»™ cá»™t, khĂ´ng pháº£i chá»‰ thiáº¿u filter.
        // đŸ”´ PHĂT HIá»†N â€” NÄ‚M THAM Sá» TRUYá»€N XUYĂN QUA WS NHÆ¯NG Bá» BIZ Ă‚M THáº¦M Bá» RÆ I: chá»¯ kĂ½ WS
        // `PaymentPaymentApprove_Approve` CĂ“ nháº­n `strTCF_PaymentType/strTCF_BankCodeReceive/strTCF_DealerCode/
        // strTCF_TotalAmount/strTCF_MaGiaoDich`, nhÆ°ng lá»‡nh gá»i `_biz.PaymentPaymentApprove_Approve_New20210601(...)`
        // (`WSHTC.asmx.cs:10699-10712`) KHĂ”NG truyá»n 5 tham sá»‘ nĂ y xuá»‘ng â€” client gá»­i lĂªn nhÆ°ng server khĂ´ng
        // dĂ¹ng. Port CHá»ˆ nháº­n vĂ  Bá» QUA, khĂ´ng bá»‹a cá»™t lÆ°u cho chĂºng (Ä‘Ăºng máº«u #5820).
        // đŸ”´ `ApprovedBy` KHĂ”NG LUĂ”N lĂ  ngÆ°á»i Ä‘Äƒng nháº­p: náº¿u `FlagDMS_TCF == "1"` (khá»›p tá»± Ä‘á»™ng vá»›i sá»• phá»¥),
        // nguá»“n ghi cá»©ng `ApprovedBy = "WSHTC"` (váº¿t kiá»ƒm toĂ¡n lĂ  tĂ i khoáº£n há»‡ thá»‘ng, khĂ´ng pháº£i ngÆ°á»i báº¥m nĂºt).
        // đŸ”´ Guard RIĂNG trÆ°á»›c khi vĂ o biz chĂ­nh: `FlagDMS_TCF` khĂ´ng rá»—ng VĂ€ báº±ng "0" (Inactive) â‡’ lá»—i
        // `PaymentPaymentApprove_DataTCFInvalid` â€” ngÄƒn duyá»‡t khi dá»¯ liá»‡u TCF Ä‘Æ°á»£c Ä‘Ă¡nh dáº¥u "chÆ°a khá»›p".
        // đŸ“Œ Ná»¢ â€” HIá»†U á»¨NG RA NGOĂ€I (khĂ´ng bá»‹a): (1) file Excel Ä‘Ă­nh kĂ¨m (`objFileName`/base64) Ä‘Æ°á»£c NHáº¬N nhÆ°ng
        // KHĂ”NG lÆ°u â€” nguá»“n cĂ²n ná»‘i `DMS40_Email_BatchSendEmail_PmtPmtApproveSendMail` gá»­i mail kĂ¨m file, MiniHTC
        // khĂ´ng gá»­i mail. #Round113: ÄĂ£ tráº£ ná»£ (2) `myPmt_Payment_CheckTotalValue` (PostCheck rĂ ng buá»™c giĂ¡ trá»‹).
        app.MapPost("/api/bankpms/{no}/approve-tcf", async (string no, BankPmApproveTcfDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            no = no.Trim().ToUpperInvariant();
            var p = await db.PmtPayments.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.PaymentNo == no);
            if (p is null) return Results.NotFound(new { no });
            if (p.PaymentStatus != "P") return Results.BadRequest(new { error = "Phiáº¿u thanh toĂ¡n khĂ´ng á»Ÿ tráº¡ng thĂ¡i chá» duyá»‡t.", code = "myPayment_CheckPayment_StatusNotMatched", current = p.PaymentStatus });
            var flagTcf = (dto.FlagDMS_TCF ?? "").Trim();
            if (flagTcf.Length > 0 && flagTcf == "0")
                return Results.BadRequest(new { error = "Dá»¯ liá»‡u TCF Ä‘Æ°á»£c Ä‘Ă¡nh dáº¥u chÆ°a khá»›p (FlagDMS_TCF=0) â€” khĂ´ng thá»ƒ duyá»‡t tá»± Ä‘á»™ng.", code = "PaymentPaymentApprove_DataTCFInvalid" });

            var now = DateTime.Now;
            p.PaymentStatus = "A";
            p.AccountingRecordNo = (dto.AccountingRecordNo ?? "").Trim();
            p.TCF_RemarkTranfer = dto.TCF_RemarkTranfer;
            p.TCF_AutoId = (dto.TCF_AutoId ?? "").Trim();
            p.TCF_BSInputNo = (dto.TCF_BSInputNo ?? "").Trim();
            p.FlagDMS_TCF = flagTcf;
            p.PaymentEndDate = dto.PaymentEndDate;
            p.ApprovedDate = now;
            p.ApprovedBy = string.Equals(flagTcf, "1", StringComparison.OrdinalIgnoreCase) ? "WSHTC" : (user.Identity?.Name ?? "system");
            p.RemarkReason = "";   // nguá»“n luĂ´n truyá»n rá»—ng á»Ÿ luá»“ng duyá»‡t tá»± Ä‘á»™ng nĂ y

            // #Round113 Tráº£ ná»£ 1:1 PostCheck myPmt_Payment_CheckTotalValue (PmtCheck.OverDeposit) trÆ°á»›c khi commit
            await using (var tx = await db.Database.BeginTransactionAsync())
            {
                await db.SaveChangesAsync();
                var bad = await PmtCheck.OverDeposit(db, t.OrgId, no);
                if (bad is not null) { await tx.RollbackAsync(); return Results.BadRequest(bad); }
                await tx.CommitAsync();
            }
            return Results.Ok(new { p.PaymentNo, p.PaymentStatus, p.AccountingRecordNo, p.ApprovedBy, p.ApprovedDate, p.PaymentEndDate,
                p.TCF_RemarkTranfer, p.TCF_AutoId, p.TCF_BSInputNo, p.FlagDMS_TCF,
                droppedParamsNote = "TCF_PaymentType/TCF_BankCodeReceive/TCF_DealerCode/TCF_TotalAmount/TCF_MaGiaoDich " +
                    "nguá»“n nháº­n á»Ÿ WS nhÆ°ng KHĂ”NG truyá»n xuá»‘ng biz â€” nháº­n vĂ  bá» qua, khĂ´ng bá»‹a cá»™t lÆ°u (#5832).",
                fileAndMailDebtNote = "Ná»¢: file Excel Ä‘Ă­nh kĂ¨m khĂ´ng lÆ°u, mail duyá»‡t khĂ´ng gá»­i (PostCheck myPmt_Payment_CheckTotalValue Ä‘Ă£ tráº£ ná»£ 1:1 #Round113)." });
        }).RequireAuthorization();


        // Cáº­p nháº­t sá»‘ chá»©ng tá»« káº¿ toĂ¡n trĂªn phiáº¿u TT (port 1:1 FrmUpdateChungTuKT, Sales/Payment) â€” ghi old->new.
        // #333 Trace: FrmUpdateChungTuKT.btnSave â†’ SalesService.UpdateCTKT (map NewAccountingRecordNo â†’ AccountingRecordNo)
        //   â†’ WS `Pmt_Payment_UpdateFinancial` (TCFIntergration.cs:2771) â€” CĂ™NG hĂ m vá»›i /api/payments/update-financial.
        //   đŸ”´ Guard nguá»“n = `Pmt_Payment_CheckDB(â€¦, TConst.Stage.Finished)` â‡’ CHá»ˆ phiáº¿u "F". Báº£n cÅ© so vá»›i chuá»—i
        //   "Approved" (tá»« vá»±ng cÅ©; PaymentStatus nay lĂ  P/A/R/F/C) â‡’ KHĂ”NG BAO GIá»œ qua Ä‘Æ°á»£c. Ghi 3 cá»™t nhÆ° nguá»“n
        //   (AccountingRecordNo + LogLUDateTime/LogLUBy).
        app.MapPost("/api/bankpms/{no}/ctkt", async (string no, BankPmCtktDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            no = no.Trim().ToUpperInvariant();
            var p = await db.PmtPayments.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.PaymentNo == no);
            if (p is null) return Results.NotFound(new { no });
            if (string.IsNullOrWhiteSpace(dto.NewAccountingRecordNo)) return Results.BadRequest(new { error = "ChÆ°a nháº­p sá»‘ chá»©ng tá»« káº¿ toĂ¡n má»›i." });
            if (p.PaymentStatus != "F") return Results.BadRequest(new { error = "Chá»‰ cáº­p nháº­t chá»©ng tá»« trĂªn phiáº¿u thanh toĂ¡n Ä‘Ă£ hoĂ n táº¥t (F).", code = "Pmt_Payment_CheckDB_StatusNotMatched", current = p.PaymentStatus });
            var oldNo = p.AccountingRecordNo;
            p.AccountingRecordNo = dto.NewAccountingRecordNo.Trim();
            p.LogLUDateTime = DateTime.Now; p.LogLUBy = user.Identity?.Name ?? "system";
            await db.SaveChangesAsync();
            return Results.Ok(new { p.PaymentNo, oldAccountingRecordNo = oldNo, newAccountingRecordNo = p.AccountingRecordNo });
        }).RequireAuthorization();


        // Sá»­a lĂ£i suáº¥t + ká»³ háº¡n vay theo lĂ´ (port 1:1 FrmUpdate_Pmt_Payment, Sales/Payment) â€” guard: cáº£ 2 báº¯t buá»™c + sá»‘; lĂ£i suáº¥t 0-100; ká»³ háº¡n > 0.
        app.MapPost("/api/bankpms/interest-rate", async (BankPmInterestDto dto, AppDbContext db, ITenantContext t) =>
        {
            var rows = (dto.Rows ?? new()).Where(r => !string.IsNullOrWhiteSpace(r.PaymentNo)).ToList();
            if (rows.Count == 0) return Results.BadRequest(new { error = "KhĂ´ng cĂ³ dá»¯ liá»‡u Ä‘Æ°á»£c thay Ä‘á»•i" });
            foreach (var r in rows)
            {
                if (r.InterestRate is null || r.LoanPeriod is null)
                    return Results.BadRequest(new { error = $"Cáº§n nháº­p Ä‘á»§ thĂ´ng tin lĂ£i suáº¥t vĂ  ká»³ háº¡n cho thanh toĂ¡n {r.PaymentNo}!" });
                if (r.InterestRate < 0 || r.InterestRate > 100)
                    return Results.BadRequest(new { error = $"ThĂ´ng tin lĂ£i suáº¥t cá»§a thanh toĂ¡n {r.PaymentNo} pháº£i lá»›n hÆ¡n báº±ng 0(>=0) vĂ  nhá» hÆ¡n báº±ng 100(<=100)!" });
                if (r.LoanPeriod < 0)
                    return Results.BadRequest(new { error = $"ThĂ´ng tin ká»³ háº¡n cá»§a thanh toĂ¡n {r.PaymentNo} pháº£i lá»›n hÆ¡n 0(>0)!" });
            }
            int updated = 0; var notFound = new List<string>();
            foreach (var r in rows)
            {
                var no = r.PaymentNo!.Trim().ToUpperInvariant();
                var p = await db.PmtPayments.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.PaymentNo == no);
                if (p is null) { notFound.Add(no); continue; }
                p.InterestRate = r.InterestRate; p.LoanPeriod = r.LoanPeriod;
                updated++;
            }
            await db.SaveChangesAsync();
            return Results.Ok(new { updated, notFound = notFound.Distinct().Take(20) });
        }).RequireAuthorization();


        // Sá»­a thanh toĂ¡n â€” xĂ¡c nháº­n ngĂ y háº¿t háº¡n TT + sá»‘ ghi sá»• theo lĂ´ (port 1:1 FrmEditPMPayEndDate, Sales/Payment; PmConfirmDateEnd).
        // Import danh sĂ¡ch (PaymentNo, AccountingRecordNo, PaymentEndDate) -> cáº­p nháº­t tá»«ng phiáº¿u tĂ¬m theo PaymentNo; bĂ¡o matched/notFound.
        // ===== #332 XĂC NHáº¬N THANH TOĂN + Ä‘á»‘i soĂ¡t TCF (port 1:1 `PaymentPaymentConfirm_MultiAndpushTCF` â†’
        //   `PaymentPaymentConfirm_MultiX`, TCFIntergration/BizHTC.TCFIntergration.cs:6626/6740). Nguá»“n cháº¡y trong Má»˜T
        //   giao dá»‹ch, lá»—i báº¥t ká»³ dĂ²ng nĂ o â‡’ rollback cáº£ lĂ´ â‡’ á»Ÿ Ä‘Ă¢y KIá»‚M Háº¾T rá»“i má»›i ghi. Guard theo thá»© tá»± nguá»“n:
        //   1) báº£ng rá»—ng â‡’ `_PaymentInvalid`; 2) phiáº¿u tá»“n táº¡i & Ä‘ang **A** (`myPayment_CheckPayment` Stage.Approved);
        //   3) AccountingRecordNo rá»—ng â‡’ `_AccountingRecordNoInvalid`; 4) PaymentEndDate rá»—ng â‡’ `_PaymentEndDateInvalid`;
        //   5) "Check TCF": TCF_AutoId / TCF_BSInputNo / PaymentEndDate rá»—ng HOáº¶C FlagDMS_TCF != '1' â‡’ `_DataTCFInvalid`.
        //   Ghi: PaymentStatus = **F** + AccountingRecordNo/PaymentEndDate + 5 cá»™t TCF + LogLU.
        //   â ï¸ 1:1 nguá»“n: `ConfirmDate`/`ConfirmBy` Ä‘Æ°á»£c Ă‰P thĂªm cá»™t nhÆ°ng KHĂ”NG gĂ¡n â‡’ cĂ¢u update ghi **NULL** (giá»¯ Ä‘Ăºng).
        //   đŸ”´ Ná»¢ hiá»‡u á»©ng phá»¥ chÆ°a port: myPayment_UpdateCarPaymentStatus_New20181119 (Car_Car), myPmt_Guarantee_Upd_DateEnd_01 /
        //   _DateEnd_Discount, PostCheck myPmt_Payment_CheckTotalValue, vĂ  Ä‘áº©y sang TCF `OS_DMS_TCF_WA_OSDMS_Bank_BankStatementDtl_UpdateX`
        //   (hiá»‡u á»©ng RA NGOĂ€I â€” khĂ´ng tá»± báº¯n). Nguá»“n ghi song song _dbMain + _dbWH.
        app.MapPost("/api/bankpms/confirm-tcf", async (BankPmConfirmTcfDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var rows = (dto.Rows ?? new()).ToList();
            if (rows.Count == 0) return Results.BadRequest(new { error = "PaymentPaymentConfirm_MultiAndpushTCF_PaymentInvalid" });
            var plan = new List<(PmtPayment p, BankPmConfirmTcfRowDto r)>();
            foreach (var r in rows)
            {
                var no = (r.PaymentNo ?? "").Trim().ToUpperInvariant();
                var p = await db.PmtPayments.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.PaymentNo == no);
                if (p is null) return Results.BadRequest(new { error = $"Phiáº¿u thanh toĂ¡n '{no}' khĂ´ng tá»“n táº¡i.", code = "Payment_CheckPayment_PaymentNoNotFound" });
                if (p.PaymentStatus != "A") return Results.BadRequest(new { error = $"Phiáº¿u thanh toĂ¡n '{no}' khĂ´ng á»Ÿ tráº¡ng thĂ¡i Ä‘Ă£ duyá»‡t (A).", code = "Payment_CheckPayment_StatusNotMatched", current = p.PaymentStatus });
                if (string.IsNullOrWhiteSpace(r.AccountingRecordNo)) return Results.BadRequest(new { error = "PaymentPaymentConfirm_MultiAndpushTCF_AccountingRecordNoInvalid", paymentNo = no });
                if (r.PaymentEndDate is null) return Results.BadRequest(new { error = "PaymentPaymentConfirm_MultiAndpushTCF_PaymentEndDateInvalid", paymentNo = no });
                plan.Add((p, r));
            }
            var bad = plan.FirstOrDefault(x => string.IsNullOrWhiteSpace(x.r.TCF_AutoId) || string.IsNullOrWhiteSpace(x.r.TCF_BSInputNo) || x.r.FlagDMS_TCF != "1");
            if (bad.p is not null) return Results.BadRequest(new { error = "PaymentPaymentConfirm_MultiAndpushTCF_DataTCFInvalid", paymentNo = bad.p.PaymentNo,
                rule = "TCF_AutoId / TCF_BSInputNo / PaymentEndDate khĂ´ng Ä‘Æ°á»£c rá»—ng vĂ  FlagDMS_TCF pháº£i = '1'" });
            var who = user.Identity?.Name ?? "system"; var now = DateTime.Now;
            await using var txTcf = await db.Database.BeginTransactionAsync();   // #344 nguá»“n má»™t giao dá»‹ch â€” PostCheck lá»—i â‡’ rollback cáº£ lĂ´
            foreach (var (p, r) in plan)
            {
                p.PaymentStatus = "F";
                p.AccountingRecordNo = r.AccountingRecordNo!.Trim(); p.PaymentEndDate = r.PaymentEndDate!.Value.Date;
                p.TCF_MaGiaoDich = r.TCF_MaGiaoDich?.Trim(); p.TCF_RemarkTranfer = r.TCF_RemarkTranfer;
                p.TCF_AutoId = r.TCF_AutoId!.Trim(); p.TCF_BSInputNo = r.TCF_BSInputNo!.Trim(); p.FlagDMS_TCF = r.FlagDMS_TCF;
                p.ConfirmDate = null; p.ConfirmBy = null;   // 1:1 nguá»“n (xem ghi chĂº Ä‘áº§u khá»‘i)
                p.LogLUDateTime = now; p.LogLUBy = who;
            }
            await db.SaveChangesAsync();
            // #342 hiá»‡u á»©ng phá»¥ nguá»“n: myPmt_Guarantee_Upd_DateEnd_Discount_New20181119(strPaymentNo) cho tá»«ng phiáº¿u
            //   â‡’ #tbl_Grt_Id = distinct GuaranteeNo cá»§a Pmt_PaymentDetail thuá»™c phiáº¿u.
            var confirmedNos = plan.Select(x => x.p.PaymentNo).ToList();
            // #345 thá»© tá»± nguá»“n (TCFIntergration.cs:6964): Car_Car.PaymentStatus TRÆ¯á»C, rá»“i DateEnd_01/_Discount, rá»“i PostCheck.
            var carsUpdated = 0;
            foreach (var pn in confirmedNos) carsUpdated += await PmtCheck.UpdCarPaymentStatus(db, t.OrgId, pn, who);
            var grtNosTcf = await db.PmtPaymentDetails.Where(d => d.OrgId == t.OrgId && confirmedNos.Contains(d.PaymentNo) && d.GuaranteeNo != null)
                .Select(d => d.GuaranteeNo!).Distinct().ToListAsync();
            // #343 thá»© tá»± nguá»“n (TCFIntergration.cs:6973-6990): DateEnd_01 rá»“i DateEnd_Discount.
            await GrtDiscount.UpdDateEnd01(db, t.OrgId, grtNosTcf, who);
            var grtUpdated = await GrtDiscount.UpdDateEndDiscount(db, t.OrgId, grtNosTcf, who);
            await db.SaveChangesAsync();
            // #344 PostCheck nguá»“n (TCFIntergration.cs:6996) cháº¡y cho Tá»ªNG phiáº¿u, sau cĂ¡c cáº­p nháº­t.
            foreach (var pn in confirmedNos)
            {
                var bad344 = await PmtCheck.OverDeposit(db, t.OrgId, pn);
                if (bad344 is not null) { await txTcf.RollbackAsync(); return Results.BadRequest(bad344); }
            }
            await txTcf.CommitAsync();
            return Results.Ok(new { confirmed = plan.Count, paymentNos = confirmedNos, carsUpdated, guaranteesRecalculated = grtUpdated,
                debt = "ChÆ°a cháº¡y: Ä‘áº©y sao kĂª sang TCF (hiá»‡u á»©ng ra ngoĂ i, khĂ´ng tá»± báº¯n)." });
        }).RequireAuthorization();


        // ===== #346 XĂC NHáº¬N thanh toĂ¡n ÄÆ N Láºº + Há»¦Y XĂC NHáº¬N (port 1:1 `PaymentPaymentConfirm_New20181119` /
        //   `PaymentPaymentUndoConfirm_New20181119`, 2010.HTC Biz.HTC.WH.cs:45650 / 45855; WS WSHTC.asmx.cs:10763 / 10893). =====
        //   Confirm: guard phiáº¿u tá»“n táº¡i + **A**; AccountingRecordNo dĂ i < `TConst.HTCConst.MinLengthCode` (=5) â‡’
        //     `PaymentPaymentConfirm_InvalidAccountingRecordNo` (guard ngĂ y háº¿t háº¡n cá»§a nguá»“n ÄĂƒ COMMENT â‡’ khĂ´ng port);
        //     ghi PaymentStatus=F + AccountingRecordNo + PaymentEndDate + **ConfirmDate = hĂ´m nay, ConfirmBy = ngÆ°á»i dĂ¹ng**
        //     (KHĂC báº£n TCF #332 vá»‘n ghi NULL); rá»“i Car_Car.PaymentStatus â†’ DateEnd_01 â†’ DateEnd_Discount â†’ PostCheck CheckTotalValue.
        //   UndoConfirm: guard phiáº¿u **F**; CHá»ˆ Ä‘áº·t láº¡i PaymentStatus=A (ConfirmDate/By giá»¯ nguyĂªn â€” dĂ²ng gĂ¡n Ä‘Ă£ comment; KHĂ”NG LogLU);
        //     rá»“i Car_Car.PaymentStatus â†’ DateEnd_01 â†’ DateEnd_Discount; KHĂ”NG PostCheck.
        //   â ï¸ Ná»¢ RBAC: nguá»“n gá»i `myCommon_CheckHTCDirect(FlagDirect=Active)` â€” MiniHTC chÆ°a cĂ³ mĂ´ hĂ¬nh ability ngÆ°á»i dĂ¹ng.
        app.MapPost("/api/bankpms/{no}/confirm", async (string no, BankPmConfirmDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            no = (no ?? "").Trim().ToUpperInvariant();
            var p = await db.PmtPayments.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.PaymentNo == no);
            if (p is null) return Results.NotFound(new { error = "ErrHTC.CommonAppData_PaymentPaymentNotFound", code = "Payment_CheckPayment_PaymentNoNotFound", message = $"Phiáº¿u thanh toĂ¡n '{no}' khĂ´ng tá»“n táº¡i." });
            if (p.PaymentStatus != "A") return Results.BadRequest(new { error = "ErrHTC.CommonAppData_PaymentPaymentStatusNotMatched", code = "Payment_CheckPayment_StatusNotMatched", message = $"Phiáº¿u thanh toĂ¡n '{no}' khĂ´ng á»Ÿ tráº¡ng thĂ¡i Ä‘Ă£ duyá»‡t (A).", current = p.PaymentStatus });
            var acc = (dto.AccountingRecordNo ?? "").Trim();
            if (acc.Length < 5) return Results.BadRequest(new { error = "ErrHTC.PaymentPaymentConfirm_InvalidAccountingRecordNo", minLength = 5 });
            var who = user.Identity?.Name ?? "system"; var now = DateTime.Now;
            await using var tx = await db.Database.BeginTransactionAsync();
            p.PaymentStatus = "F"; p.AccountingRecordNo = acc; p.PaymentEndDate = dto.PaymentEndDate?.Date;
            p.ConfirmDate = now.Date; p.ConfirmBy = who;
            await db.SaveChangesAsync();
            var cars = await PmtCheck.UpdCarPaymentStatus(db, t.OrgId, no, who);
            var grtNos = await db.PmtPaymentDetails.Where(d => d.OrgId == t.OrgId && d.PaymentNo == no && d.GuaranteeNo != null).Select(d => d.GuaranteeNo!).Distinct().ToListAsync();
            await GrtDiscount.UpdDateEnd01(db, t.OrgId, grtNos, who);
            await GrtDiscount.UpdDateEndDiscount(db, t.OrgId, grtNos, who);
            await db.SaveChangesAsync();
            var bad = await PmtCheck.OverDeposit(db, t.OrgId, no);
            if (bad is not null) { await tx.RollbackAsync(); return Results.BadRequest(bad); }
            await tx.CommitAsync();
            return Results.Ok(new { p.PaymentNo, p.PaymentStatus, p.AccountingRecordNo, p.PaymentEndDate, p.ConfirmDate, p.ConfirmBy, carsUpdated = cars, guarantees = grtNos.Count });
        }).RequireAuthorization();


        app.MapPost("/api/bankpms/{no}/undo-confirm", async (string no, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            no = (no ?? "").Trim().ToUpperInvariant();
            var p = await db.PmtPayments.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.PaymentNo == no);
            if (p is null) return Results.NotFound(new { error = "ErrHTC.CommonAppData_PaymentPaymentNotFound", code = "Payment_CheckPayment_PaymentNoNotFound", message = $"Phiáº¿u thanh toĂ¡n '{no}' khĂ´ng tá»“n táº¡i." });
            if (p.PaymentStatus != "F") return Results.BadRequest(new { error = "ErrHTC.CommonAppData_PaymentPaymentStatusNotMatched", code = "Payment_CheckPayment_StatusNotMatched", message = $"Phiáº¿u thanh toĂ¡n '{no}' chÆ°a xĂ¡c nháº­n (F) nĂªn khĂ´ng há»§y xĂ¡c nháº­n Ä‘Æ°á»£c.", current = p.PaymentStatus });
            var who = user.Identity?.Name ?? "system";
            await using var tx = await db.Database.BeginTransactionAsync();
            p.PaymentStatus = "A";   // 1:1 nguá»“n: ConfirmDate/ConfirmBy giá»¯ nguyĂªn, khĂ´ng ghi LogLU trĂªn phiáº¿u
            await db.SaveChangesAsync();
            var cars = await PmtCheck.UpdCarPaymentStatus(db, t.OrgId, no, who);
            var grtNos = await db.PmtPaymentDetails.Where(d => d.OrgId == t.OrgId && d.PaymentNo == no && d.GuaranteeNo != null).Select(d => d.GuaranteeNo!).Distinct().ToListAsync();
            await GrtDiscount.UpdDateEnd01(db, t.OrgId, grtNos, who);
            await GrtDiscount.UpdDateEndDiscount(db, t.OrgId, grtNos, who);
            await db.SaveChangesAsync();
            await tx.CommitAsync();
            return Results.Ok(new { p.PaymentNo, p.PaymentStatus, carsUpdated = cars, guarantees = grtNos.Count });
        }).RequireAuthorization();


        app.MapGet("/api/bankpms/enddate", async (AppDbContext db, ITenantContext t, string? q) =>
        {
            var qry = db.PmtPayments.Where(p => p.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(q)) qry = qry.Where(p => p.PaymentNo.Contains(q!) || p.AccountingRecordNo.Contains(q!));
            var items = await qry.OrderByDescending(p => p.Id).Take(500)
                .Select(p => new { p.PaymentNo, p.DealerCode, p.TotalAmount, p.PaymentStatus, p.AccountingRecordNo, p.PaymentEndDate }).ToListAsync();
            return Results.Ok(new { count = items.Count, withEndDate = items.Count(x => x.PaymentEndDate != null), items });
        }).RequireAuthorization();


        app.MapPost("/api/bankpms/confirm-enddate", async (PmConfirmEndDateDto dto, AppDbContext db, ITenantContext t) =>
        {
            var lines = (dto.Lines ?? new List<PmEndDateRowDto>()).Where(l => !string.IsNullOrWhiteSpace(l.PaymentNo)).ToList();
            if (lines.Count == 0) return Results.BadRequest(new { error = "Pháº£i cĂ³ Ă­t nháº¥t 1 dĂ²ng." });
            var nos = lines.Select(l => l.PaymentNo!.Trim().ToUpperInvariant()).ToHashSet();
            var rows = await db.PmtPayments.Where(p => p.OrgId == t.OrgId && nos.Contains(p.PaymentNo)).ToListAsync();
            var byNo = rows.ToDictionary(p => p.PaymentNo.ToUpperInvariant(), p => p);
            int matched = 0; var notFound = new List<string>();
            foreach (var l in lines)
            {
                var key = l.PaymentNo!.Trim().ToUpperInvariant();
                if (!byNo.TryGetValue(key, out var p)) { notFound.Add(l.PaymentNo!.Trim()); continue; }
                if (l.PaymentEndDate.HasValue) p.PaymentEndDate = l.PaymentEndDate;
                if (!string.IsNullOrWhiteSpace(l.AccountingRecordNo)) p.AccountingRecordNo = l.AccountingRecordNo!.Trim();
                matched++;
            }
            await db.SaveChangesAsync();
            return Results.Ok(new { matched, notFound = notFound.Distinct().Take(20) });
        }).RequireAuthorization();


        // ===== HĂ³a Ä‘Æ¡n VAT HTC (VatInvoice â€” port 1:1 FrmMngInvoice, cá»¥m Bank) =====
        app.MapGet("/api/vatinvoices", async (AppDbContext db, ITenantContext t, string? dealer, string? invNo, string? status, string? adjType) =>
        {
            var q = db.VatInvoices.Where(v => v.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(dealer)) q = q.Where(v => v.DealerCode == dealer);
            if (!string.IsNullOrWhiteSpace(invNo)) q = q.Where(v => v.HTCInvoiceCode.Contains(invNo!) || v.HTCInvoiceNo.Contains(invNo!));
            if (!string.IsNullOrWhiteSpace(status)) q = q.Where(v => v.VatHTCStatus == status);
            if (adjType == "adj") q = q.Where(v => v.InvoiceAdjType != "");
            else if (adjType == "root") q = q.Where(v => v.InvoiceAdjType == "");
            var items = await q.OrderByDescending(v => v.Id).Take(500).Select(v => new
            {
                v.HTCInvoiceCode, v.HTCInvoiceNo, v.InvoiceIDCode, v.InvoiceIDType, v.HTCInvoiceDate, v.VAT, v.DealerCode, v.BankCode, v.SourceInvoiceName, v.InvoiceAdjType, v.RootHTCInvoiceNo, v.OS_HDDT_InvoiceCode, v.VatHTCStatus, v.CreatedAt,   // #274 Â§12
                v.CreatedDate, v.CreatedBy,   // #Round124 Â§12: TblVAT_HTCInvoice.CreatedDate/CreatedBy
                v.ApprovedDate, v.ApprovedBy,  v.FlagisHTC,   // #348
                v.Adj_DeleteReason, v.InvoicePrintNo, v.BeforeAdj_DeleteRemark, v.AfterAdj_DeleteRemark, v.LogLUDateTime, v.LogLUBy,   // #330
                v.OS_HDDT_RefNo, v.HddtSyncedAt, v.PaymentMethodCode, v.SourceInvoiceCode, v.RefNo,   // #195 Â§12
                v.ValGoodsNotTaxable, v.ValGoodsNotChargeTax, v.ValGoodsVAT5, v.ValVAT5, v.ValGoodsVAT10, v.ValVAT10,
                v.TotalValInvoice, v.TotalValVAT, v.TotalValPmt, v.CurrencyCode, v.CurrencyRate,
                  v.DeleteReason,   // #1225 Â§12: co duong ghi (huy/tu choi) nhung chua tung chieu o day
                cars = db.VatInvoiceCars.Count(c => c.OrgId == t.OrgId && c.VatInvoiceId == v.Id),
                totalPrice = db.VatInvoiceCars.Where(c => c.OrgId == t.OrgId && c.VatInvoiceId == v.Id).Sum(c => (decimal?)c.HTCUnitPrice) ?? 0
            }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapPost("/api/vatinvoices", async (VatInvoiceDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            if (string.IsNullOrWhiteSpace(dto.DealerCode)) return Results.BadRequest(new { error = "ChÆ°a chá»n Ä‘áº¡i lĂ½.", errorCode = "VAT_HTCInvoiceCreate_InvalidDealerCode" });
            if (string.IsNullOrWhiteSpace(dto.InvoiceIDCode)) return Results.BadRequest(new { error = "ChÆ°a nháº­p kĂ½ hiá»‡u hĂ³a Ä‘Æ¡n.", errorCode = "VAT_HTCInvoiceCreate_InvalidInvoiceIDCode" });
            var cars = (dto.Cars ?? new()).Where(c => !string.IsNullOrWhiteSpace(c.VIN)).ToList();
            if (cars.Count == 0) return Results.BadRequest(new { error = "ChÆ°a cĂ³ xe trĂªn hĂ³a Ä‘Æ¡n.", errorCode = "VAT_HTCInvoiceCreate_TableDetailBeBlank" });
            var dupe = cars.GroupBy(c => c.VIN.Trim().ToUpperInvariant()).FirstOrDefault(g => g.Count() > 1);
            if (dupe != null) return Results.BadRequest(new { error = $"VIN {dupe.Key} bá»‹ trĂ¹ng!", errorCode = "VAT_HTCInvoiceCreate_DuplicateKeyDetail", vin = dupe.Key });
            // ===== đŸ”´ #195 HOĂ ÄÆ N THAY THáº¾ / ÄIá»€U CHá»ˆNH â€” `VAT_HTCInvoiceCreate_Special_New20190816` (8329) =====
            var srcCode = (dto.SourceInvoiceCode ?? "").Trim().ToUpperInvariant();
            if (srcCode.Length > 0 && srcCode is not ("INVOICEROOT" or "INVOICEADJ" or "INVOICEREPLACE"))
                return Results.BadRequest(new { error = "SourceInvoiceCode pháº£i lĂ  INVOICEROOT | INVOICEADJ | INVOICEREPLACE.", errorCode = "VAT_HTCInvoiceImportNew_InvalidSourceInvoiceCode" });

            // ===== đŸ”´ #274 hai guard ná»¯a cá»§a Ä‘Æ°á»ng NHáº¬P (`VAT_HTCInvoiceImportNew_New20190816`, :9038 vĂ  :9109) =====
            var idType = string.IsNullOrWhiteSpace(dto.InvoiceIDType) ? "HTC" : dto.InvoiceIDType!.Trim().ToUpperInvariant();
            if (idType != "HTC")
                return Results.BadRequest(new { error = "InvoiceIDType pháº£i lĂ  HTC (nguá»“n: ..._InvalidInvoiceIDType).", errorCode = "VAT_HTCInvoiceCreate_InvalidInvoiceIDType", invoiceIDType = idType });

            // Nguá»“n liá»‡t kĂª nguyĂªn vÄƒn ba giĂ¡ trá»‹ há»£p lá»‡ trong tham sá»‘ lá»—i: "NORMAL, ADJINCREASE, ADJDESCREASE".
            var adjType = (dto.InvoiceAdjType ?? "").Trim().ToUpperInvariant();
            if (adjType.Length > 0 && adjType is not ("NORMAL" or "ADJINCREASE" or "ADJDESCREASE"))
                return Results.BadRequest(new { error = "InvoiceAdjType pháº£i lĂ  NORMAL | ADJINCREASE | ADJDESCREASE.", errorCode = "VAT_HTCInvoiceCreate_InvalidInvoiceAdjType" });

            var refNo = (dto.RefNo ?? "").Trim().ToUpperInvariant();
            VatInvoice? rootInv = null;
            if (srcCode == "INVOICEREPLACE")
            {
                if (refNo.Length == 0)
                    return Results.BadRequest(new { error = "HoĂ¡ Ä‘Æ¡n thay tháº¿ pháº£i chá»‰ ra mĂ£ hoĂ¡ Ä‘Æ¡n gá»‘c (RefNo).", errorCode = "VAT_HTCInvoiceCreate_InvalidRefNo" });
                rootInv = await db.VatInvoices.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.HTCInvoiceCode == refNo);
                if (rootInv is null) return Results.NotFound(new { error = $"KhĂ´ng tĂ¬m tháº¥y hoĂ¡ Ä‘Æ¡n gá»‘c {refNo}.", errorCode = "CommonAppData_VAT_HTCInvoiceNotFound", refNo });
            }

            var code = "HDVAT" + DateTime.Now.ToString("yyMMddHHmmss");
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var now = DateTime.Now;
            var v2 = new VatInvoice
            {
                OrgId = t.OrgId, HTCInvoiceCode = code, InvoiceIDCode = dto.InvoiceIDCode.Trim(), InvoiceIDType = idType, VAT = dto.VAT <= 0 ? 10 : dto.VAT, DealerCode = dto.DealerCode.Trim(), BankCode = dto.BankCode ?? "",
                SourceInvoiceName = dto.SourceInvoiceName ?? "", InvoiceAdjType = dto.InvoiceAdjType ?? "", RootHTCInvoiceNo = dto.RootHTCInvoiceNo ?? "",
                SourceInvoiceCode = srcCode, RefNo = refNo,      // #195
                FlagisHTC = dto.FlagisHTC?.Trim(),   // #348 (nguá»“n ghi lĂºc táº¡o; trÆ°á»›c chá»‰ cĂ³ á»Ÿ song sinh VatHtcInvoice)
                CreatedDate = dto.CreatedDate ?? now, CreatedBy = dto.CreatedBy ?? who,   // #Round124 Â§12
                LogLUDateTime = now, LogLUBy = who,
                VatHTCStatus = "P",
                OS_HDDT_RefNo = dto.OS_HDDT_RefNo,
                PaymentMethodCode = string.IsNullOrWhiteSpace(dto.PaymentMethodCode) ? "CK" : dto.PaymentMethodCode!.Trim().ToUpperInvariant(),
                ValGoodsNotTaxable = 0m, ValGoodsNotChargeTax = 0m,
                ValGoodsVAT5 = 0m, ValVAT5 = 0m,
                ValGoodsVAT10 = 0m, ValVAT10 = 0m,
                TotalValInvoice = 0m, TotalValVAT = 0m, TotalValPmt = 0m,
                CurrencyCode = string.IsNullOrWhiteSpace(dto.CurrencyCode) ? "VND" : dto.CurrencyCode!.Trim().ToUpperInvariant(),
                CurrencyRate = dto.CurrencyRate <= 0 ? 1 : dto.CurrencyRate
            };
            db.VatInvoices.Add(v2); await db.SaveChangesAsync();
            foreach (var c in cars)
            {
                var htcVat = c.HTCVAT ?? Math.Round(c.HTCUnitPrice * v2.VAT / 100m, 0);
                db.VatInvoiceCars.Add(new VatInvoiceCar {
                    OrgId = t.OrgId, VatInvoiceId = v2.Id, VIN = c.VIN.Trim().ToUpperInvariant(),
                    ModelCode = c.ModelCode ?? "", SpecCode = c.SpecCode ?? "", EngineNo = c.EngineNo ?? "",
                    BrandName = c.BrandName ?? "", CarType = c.CarType ?? "", InvoiceNoFactory = c.InvoiceNoFactory ?? "",
                    ProductionYear = c.ProductionYear ?? "", HTCUnitPrice = c.HTCUnitPrice, CustomsClearanceDate = c.CustomsClearanceDate,
                    InvoiceNoFactoryDate = c.InvoiceNoFactoryDate, ProductionMonth = c.ProductionMonth ?? "",
                    HTCVAT = htcVat, ActualSpec = c.ActualSpec ?? c.SpecCode ?? "",   // #Round124 Â§12
                    LogLUDateTime = now, LogLUBy = who
                });
            }
            // đŸ”´ #195: huá»· hoĂ¡ Ä‘Æ¡n Gá»C â€” Ä‘Ăºng khá»‘i `if (â€¦InvoiceReplace)` cá»§a nguá»“n.
            if (rootInv is not null)
            {
                rootInv.VatHTCStatus = "C";
                rootInv.LogLUDateTime = DateTime.Now;
                rootInv.LogLUBy = who;
            }
            var goods = cars.Sum(c => c.HTCUnitPrice);
            var rate = v2.VAT;
            decimal tax = Math.Round(goods * rate / 100m, 0);
            if (rate == 10m) { v2.ValGoodsVAT10 = goods; v2.ValVAT10 = tax; }
            else if (rate == 5m) { v2.ValGoodsVAT5 = goods; v2.ValVAT5 = tax; }
            else if (rate == 0m) { v2.ValGoodsNotChargeTax = goods; tax = 0m; }   // VAT0: CĂ“ chá»‹u thuáº¿, suáº¥t 0%
            else { v2.ValGoodsNotTaxable = goods; tax = 0m; }                     // NULL: KHĂ”NG chá»‹u thuáº¿
            v2.TotalValInvoice = goods;
            v2.TotalValVAT = tax;
            v2.TotalValPmt = goods + tax;

            await db.SaveChangesAsync();
            return Results.Ok(new { v2.HTCInvoiceCode, cars = cars.Count, sourceInvoiceCode = srcCode, refNo,
                v2.CreatedDate, v2.CreatedBy,   // #Round124 Â§12
                v2.TotalValInvoice, v2.TotalValVAT, v2.TotalValPmt,
                amountsDerived = true,
                amountsNote = "ChĂ­n cá»™t tiá»n do MĂY CHá»¦ tĂ­nh tá»« dĂ²ng chi tiáº¿t; nguá»“n khĂ´ng lÆ°u chĂºng vĂ  khĂ´ng nháº­n tá»« client.",
                notTaxableVsZeroRateNote = "KHĂ”NG chá»‹u thuáº¿ (VATRateCode NULL) vĂ  thuáº¿ suáº¥t 0% (VAT0) lĂ  HAI Ă´ khĂ¡c nhau â€” nguá»“n tĂ¡ch riĂªng.",
                perLineVatRateNotModelled = true,
                perLineNote = "Nguá»“n gom theo thuáº¿ suáº¥t Tá»ªNG DĂ’NG; MiniHTC chÆ°a cĂ³ cá»™t thuáº¿ suáº¥t trĂªn dĂ²ng nĂªn dĂ¹ng thuáº¿ suáº¥t cá»§a Äáº¦U hoĂ¡ Ä‘Æ¡n.",
                cancelledRootInvoice = rootInv?.HTCInvoiceCode });
        }).RequireAuthorization();


        app.MapGet("/api/vatinvoices/{code}/cars", async (string code, AppDbContext db, ITenantContext t) =>
        {
            code = code.Trim().ToUpperInvariant();
            var v = await db.VatInvoices.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.HTCInvoiceCode == code);
            if (v is null) return Results.NotFound(new { error = $"KhĂ´ng tĂ¬m tháº¥y hoĂ¡ Ä‘Æ¡n {code}.", errorCode = "CommonAppData_VAT_HTCInvoiceNotFound", code });
            var cars = await db.VatInvoiceCars.Where(c => c.OrgId == t.OrgId && c.VatInvoiceId == v.Id)
                .Select(c => new { c.VIN, c.ModelCode, c.SpecCode, c.EngineNo, c.BrandName, c.CarType, c.InvoiceNoFactory, c.ProductionYear, c.HTCUnitPrice, c.CustomsClearanceDate,
                                   c.InvoiceNoFactoryDate, c.ProductionMonth, c.HTCVAT, c.ActualSpec,   // #Round124 Â§12
                                   c.HTCStatusDetail, c.ApprovedDate, c.ApprovedBy, c.LogLUDateTime, c.LogLUBy }).ToListAsync();   // #194 Â§12
            return Results.Ok(new { v.HTCInvoiceCode, v.HTCInvoiceNo, v.DealerCode, v.VatHTCStatus, v.SourceInvoiceCode, v.RefNo, v.CreatedDate, v.CreatedBy, count = cars.Count, cars });   // #195 Â§12 + #Round124 Â§12
        }).RequireAuthorization();


        app.MapGet("/api/vatinvoices/paymentmethods", () => Results.Ok(new
        {
            methods = paymentMethodNames.Select(kv => new { code = kv.Key, name = kv.Value }),
            note = "Nguá»“n máº·c Ä‘á»‹nh CK khi Ä‘áº©y hoĂ¡ Ä‘Æ¡n sang HDDT.",
        })).RequireAuthorization();


        // Danh sĂ¡ch hoĂ¡ Ä‘Æ¡n CHá»œ Äáº¨Y sang HDDT: Ä‘Ă£ duyá»‡t, Ä‘Ă£ cĂ³ sá»‘ hoĂ¡ Ä‘Æ¡n, nhÆ°ng chÆ°a cĂ³ mĂ£ tra cá»©u.
        app.MapGet("/api/vatinvoices/hddt-pending", async (AppDbContext db, ITenantContext t, string? dealer) =>
        {
            var qy = db.VatInvoices.Where(x => x.OrgId == t.OrgId
                && x.VatHTCStatus == "F" && x.HTCInvoiceNo != "" && x.OS_HDDT_InvoiceCode == "");
            if (!string.IsNullOrWhiteSpace(dealer)) qy = qy.Where(x => x.DealerCode == dealer);
            var items = await qy.OrderBy(x => x.Id).Select(x => new
            {
                x.HTCInvoiceCode, x.HTCInvoiceNo, x.InvoiceIDCode, x.HTCInvoiceDate, x.DealerCode,
                x.OS_HDDT_RefNo, x.PaymentMethodCode, x.TotalValInvoice, x.TotalValVAT, x.TotalValPmt,
                x.ValGoodsNotTaxable, x.ValGoodsNotChargeTax, x.ValGoodsVAT5, x.ValVAT5, x.ValGoodsVAT10, x.ValVAT10,
                x.CurrencyCode, x.CurrencyRate,
            }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        // Nháº­n MĂƒ TRA Cá»¨U do há»‡ HDDT cáº¥p vá».
        app.MapPost("/api/vatinvoices/{code}/hddt", async (
            string code, VatHddtDto dto, AppDbContext db, ITenantContext t) =>
        {
            code = code.Trim().ToUpperInvariant();
            var v = await db.VatInvoices.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.HTCInvoiceCode == code);
            if (v is null) return Results.NotFound(new { code });

            // Nguá»“n chá»‰ Ä‘áº©y hoĂ¡ Ä‘Æ¡n Ä‘Ă£ cĂ³ sá»‘; hoĂ¡ Ä‘Æ¡n chÆ°a duyá»‡t/Ä‘Ă£ huá»· thĂ¬ khĂ´ng Ä‘áº©y.
            if (v.VatHTCStatus != "F")
                return Results.BadRequest(new { error = $"Chá»‰ Ä‘áº©y HDDT cho hoĂ¡ Ä‘Æ¡n Ä‘Ă£ duyá»‡t (Ä‘ang: {v.VatHTCStatus})." });
            if (string.IsNullOrWhiteSpace(v.HTCInvoiceNo))
                return Results.BadRequest(new { error = "HoĂ¡ Ä‘Æ¡n chÆ°a Ä‘Æ°á»£c gĂ¡n sá»‘ â€” chÆ°a Ä‘áº©y HDDT Ä‘Æ°á»£c." });

            var invCode = (dto.OS_HDDT_InvoiceCode ?? "").Trim();
            if (invCode.Length == 0)
                return Results.BadRequest(new { error = "ChÆ°a cĂ³ mĂ£ tra cá»©u do há»‡ HDDT cáº¥p (khĂ´ng Ä‘Æ°á»£c tá»± sinh)." });
            // ÄĂ£ cĂ³ mĂ£ tra cá»©u thĂ¬ KHĂ”NG ghi Ä‘Ă¨ â€” trĂ¡nh máº¥t váº¿t hoĂ¡ Ä‘Æ¡n Ä‘Ă£ phĂ¡t hĂ nh trĂªn cá»•ng HDDT.
            if (!string.IsNullOrWhiteSpace(v.OS_HDDT_InvoiceCode))
                return Results.BadRequest(new { error = $"HoĂ¡ Ä‘Æ¡n Ä‘Ă£ cĂ³ mĂ£ tra cá»©u HDDT ({v.OS_HDDT_InvoiceCode})." });

            v.OS_HDDT_InvoiceCode = invCode;
            if (!string.IsNullOrWhiteSpace(dto.OS_HDDT_RefNo)) v.OS_HDDT_RefNo = dto.OS_HDDT_RefNo!.Trim();
            v.HddtSyncedAt = DateTime.Now;
            await db.SaveChangesAsync();
            return Results.Ok(new { v.HTCInvoiceCode, v.OS_HDDT_InvoiceCode, v.OS_HDDT_RefNo, v.HddtSyncedAt });
        }).RequireAuthorization();


        app.MapGet("/api/vatinvoices/statuses", () => Results.Ok(new
        {
            statuses = vatStatusNames.Select(kv => new { code = kv.Key, name = kv.Value }),
            note = "MĂ£ theo TConst.Stage cá»§a nguá»“n. Nguá»“n TĂCH 'duyá»‡t' vĂ  'gĂ¡n sá»‘ hoĂ¡ Ä‘Æ¡n' thĂ nh 2 bÆ°á»›c.",
        })).RequireAuthorization();


        // đŸ”´ GĂN Sá» HOĂ ÄÆ N â€” bÆ°á»›c RIĂNG cá»§a nguá»“n (Biz.HTC.WH.cs:123182), port cÅ© gá»™p vĂ o "issue".
        // Luáº­t quan trá»ng nháº¥t: **Sá» hoĂ¡ Ä‘Æ¡n pháº£i Äá»’NG BIáº¾N vá»›i NGĂ€Y hoĂ¡ Ä‘Æ¡n** trong cĂ¹ng kĂ½ hiá»‡u:
        //   - so vá»›i hoĂ¡ Ä‘Æ¡n cĂ³ sá»‘ LIá»€N DÆ¯á»I: ngĂ y má»›i KHĂ”NG Ä‘Æ°á»£c sá»›m hÆ¡n ngĂ y cá»§a nĂ³;
        //   - so vá»›i hoĂ¡ Ä‘Æ¡n cĂ³ sá»‘ LIá»€N TRĂN: ngĂ y má»›i KHĂ”NG Ä‘Æ°á»£c muá»™n hÆ¡n ngĂ y cá»§a nĂ³.
        // Port cÅ© khĂ´ng cĂ³ luáº­t nĂ y â‡’ phĂ¡t hĂ nh Ä‘Æ°á»£c hoĂ¡ Ä‘Æ¡n sá»‘ lá»›n mang ngĂ y lĂ¹i vá» trÆ°á»›c.
        app.MapPost("/api/vatinvoices/{code}/invoiceno", async (
            string code, VatInvoiceNoDto dto, AppDbContext db, ITenantContext t) =>
        {
            code = code.Trim().ToUpperInvariant();
            var v = await db.VatInvoices.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.HTCInvoiceCode == code);
            if (v is null) return Results.NotFound(new { error = $"KhĂ´ng tĂ¬m tháº¥y hoĂ¡ Ä‘Æ¡n {code}.", errorCode = "CommonAppData_VAT_HTCInvoiceNotFound", code });

            var noStr = (dto.HTCInvoiceNo ?? "").Trim();
            if (noStr.Length == 0) return Results.BadRequest(new { error = "ChÆ°a nháº­p sá»‘ hoĂ¡ Ä‘Æ¡n.", errorCode = "VAT_HTCInvoiceUpdate_HTCInvoiceNoInvalidLength" });
            if (!decimal.TryParse(noStr, out var noVal))
                return Results.BadRequest(new { error = "Sá»‘ hoĂ¡ Ä‘Æ¡n pháº£i lĂ  sá»‘ (nguá»“n so sĂ¡nh báº±ng giĂ¡ trá»‹ sá»‘).", errorCode = "VAT_HTCInvoiceUpdate_HTCInvoiceNoInvalidFormat1" });

            // đŸ”´ #274 Äá»˜ DĂ€I: nguá»“n `if (strHTCInvoiceNo.Length < 7) throw ..._HTCInvoiceNoInvalidLength`,
            //   kĂ¨m dĂ²ng cÅ© bá»‹ comment `//if (strHTCInvoiceNo.Length != 7)` vĂ  ghi chĂº *"20180308 ná»›i luáº­t check sá»‘
            //   hoĂ¡ Ä‘Æ¡n"* â‡’ luáº­t ÄANG CHáº Y lĂ  **tá»‘i thiá»ƒu 7**, KHĂ”NG pháº£i Ä‘Ăºng 7. Port theo dĂ²ng Ä‘ang cháº¡y.
            if (noStr.Length < 7)
                return Results.BadRequest(new { error = "Sá»‘ hoĂ¡ Ä‘Æ¡n pháº£i cĂ³ Ă­t nháº¥t 7 kĂ½ tá»±.", errorCode = "VAT_HTCInvoiceUpdate_HTCInvoiceNoInvalidLength", htcInvoiceNo = noStr });
            if (dto.HTCInvoiceDate is null) return Results.BadRequest(new { error = "ChÆ°a nháº­p ngĂ y hoĂ¡ Ä‘Æ¡n.", errorCode = "VAT_HTCInvoiceUpdate_HTCInvoiceDate" });
            var idCode = string.IsNullOrWhiteSpace(dto.InvoiceIDCode) ? v.InvoiceIDCode : dto.InvoiceIDCode!.Trim();
            if (string.IsNullOrWhiteSpace(idCode)) return Results.BadRequest(new { error = "ChÆ°a cĂ³ kĂ½ hiá»‡u hoĂ¡ Ä‘Æ¡n.", errorCode = "VAT_HTCInvoiceUpdate_HTCInvoiceNoInvalidFormat2" });
            var day = dto.HTCInvoiceDate.Value.Date;

            // đŸ”´ #274 TRĂ™NG Sá» HOĂ ÄÆ N â€” nguá»“n `..._HTCInvoiceNoExist` (:9190). Port cÅ© thiáº¿u háº³n.
            //   CĂ¹ng pháº¡m vi vá»›i phĂ©p tĂ¬m liá»n ká»: cĂ¹ng kĂ½ hiá»‡u + cĂ¹ng loáº¡i + chÆ°a bá»‹ huá»·/tá»« chá»‘i.
            var noExists = await db.VatInvoices.AnyAsync(x => x.OrgId == t.OrgId && x.InvoiceIDCode == idCode
                && x.InvoiceIDType == "HTC" && x.HTCInvoiceCode != code && x.HTCInvoiceNo == noStr
                && x.VatHTCStatus != "R" && x.VatHTCStatus != "C");
            if (noExists)
                return Results.BadRequest(new { error = "Sá»‘ hoĂ¡ Ä‘Æ¡n Ä‘Ă£ tá»“n táº¡i trong cĂ¹ng kĂ½ hiá»‡u.", errorCode = "VAT_HTCInvoiceUpdate_HTCInvoiceNoExist", htcInvoiceNo = noStr, invoiceIDCode = idCode });

            // CĂ¹ng kĂ½ hiá»‡u, khĂ¡c chĂ­nh nĂ³, Ä‘Ă£ cĂ³ sá»‘ + ngĂ y.
            var siblings = await db.VatInvoices
                .Where(x => x.OrgId == t.OrgId && x.InvoiceIDCode == idCode && x.HTCInvoiceCode != code
                            && x.InvoiceIDType == "HTC"
                            && x.VatHTCStatus != "R" && x.VatHTCStatus != "C"
                            && x.HTCInvoiceNo != "" && x.HTCInvoiceDate != null)
                .Select(x => new { x.HTCInvoiceNo, x.HTCInvoiceDate }).ToListAsync();

            var parsed = siblings
                .Select(x => new { ok = decimal.TryParse(x.HTCInvoiceNo, out var n), no = decimal.TryParse(x.HTCInvoiceNo, out var n2) ? n2 : 0m, date = x.HTCInvoiceDate!.Value.Date })
                .Where(x => x.ok).ToList();

            var canDuoi = parsed.Where(x => x.no < noVal).OrderByDescending(x => x.no).FirstOrDefault();
            if (canDuoi != null && day < canDuoi.date)
                return Results.BadRequest(new { error = $"NgĂ y hoĂ¡ Ä‘Æ¡n ({day:yyyy-MM-dd}) khĂ´ng Ä‘Æ°á»£c sá»›m hÆ¡n ngĂ y cá»§a hoĂ¡ Ä‘Æ¡n sá»‘ liá»n dÆ°á»›i ({canDuoi.no}, {canDuoi.date:yyyy-MM-dd}).", errorCode = "VAT_HTCInvoiceUpdate_HTCInvoiceDate_CanDuoi" });

            var canTren = parsed.Where(x => x.no > noVal).OrderBy(x => x.no).FirstOrDefault();
            if (canTren != null && day > canTren.date)
                return Results.BadRequest(new { error = $"NgĂ y hoĂ¡ Ä‘Æ¡n ({day:yyyy-MM-dd}) khĂ´ng Ä‘Æ°á»£c muá»™n hÆ¡n ngĂ y cá»§a hoĂ¡ Ä‘Æ¡n sá»‘ liá»n trĂªn ({canTren.no}, {canTren.date:yyyy-MM-dd}).", errorCode = "VAT_HTCInvoiceUpdate_HTCInvoiceDate_CanTren" });

            v.HTCInvoiceNo = noStr; v.InvoiceIDCode = idCode; v.HTCInvoiceDate = dto.HTCInvoiceDate;
            await db.SaveChangesAsync();
            return Results.Ok(new { v.HTCInvoiceCode, v.HTCInvoiceNo, v.InvoiceIDCode, v.HTCInvoiceDate, status = v.VatHTCStatus });
        }).RequireAuthorization();


        // đŸ”´ DUYá»†T hoĂ¡ Ä‘Æ¡n â€” CHá»ˆ tá»« "P" (nguá»“n: myCheck_VAT_HTCInvoice vá»›i strStatusListToCheck = Stage.Pending).
        app.MapPost("/api/vatinvoices/{code}/approve", async (
            string code, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            code = code.Trim().ToUpperInvariant();
            var v = await db.VatInvoices.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.HTCInvoiceCode == code);
            if (v is null) return Results.NotFound(new { error = $"KhĂ´ng tĂ¬m tháº¥y hoĂ¡ Ä‘Æ¡n {code}.", errorCode = "CommonAppData_VAT_HTCInvoiceNotFound", code });
            if (v.VatHTCStatus != "P") return Results.BadRequest(new { error = $"Chá»‰ duyá»‡t Ä‘Æ°á»£c hoĂ¡ Ä‘Æ¡n Ä‘ang chá» duyá»‡t (Ä‘ang: {v.VatHTCStatus}).", errorCode = "CommonAppData_VAT_HTCInvoiceStatusNotMatched" });
            // đŸ”´ #194 CASCADE DĂ’NG CHI TIáº¾T â€” nguá»“n `VAT_HTCInvoiceApproveX` (BizHTC.HDDTIntergration.cs:5562,
            //    **báº£n mĂ¡y 150**; md5 laptop `b61052b7` â‰  150 `2933a7fa`, báº£n 150 má»›i hÆ¡n 93 dĂ²ng â‡’ canonical).
            var whoAp = user.Identity?.Name ?? "system";
            var nowAp = DateTime.Now;
            v.VatHTCStatus = "F";
            v.ApprovedDate = nowAp; v.ApprovedBy = whoAp;
            var carsAp = await db.VatInvoiceCars.Where(c => c.OrgId == t.OrgId && c.VatInvoiceId == v.Id).ToListAsync();
            foreach (var c in carsAp)
            { c.HTCStatusDetail = "F"; c.ApprovedDate = nowAp; c.ApprovedBy = whoAp; c.LogLUDateTime = nowAp; c.LogLUBy = whoAp; }
            await db.SaveChangesAsync();
            return Results.Ok(new { v.HTCInvoiceCode, status = v.VatHTCStatus, v.ApprovedDate, v.ApprovedBy, detailRows = carsAp.Count });
        }).RequireAuthorization();


        // đŸ”´ HUá»¶ DUYá»†T â€” CHá»ˆ tá»« "F" (nguá»“n dĂ¹ng CHUNG hĂ m vá»›i cá» FlagUnapprove; huá»· Ä‘Æ°a vá» Stage.Cancel).
        app.MapPost("/api/vatinvoices/{code}/unapprove", async (
            string code, string? reason, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            code = code.Trim().ToUpperInvariant();
            var v = await db.VatInvoices.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.HTCInvoiceCode == code);
            if (v is null) return Results.NotFound(new { error = $"KhĂ´ng tĂ¬m tháº¥y hoĂ¡ Ä‘Æ¡n {code}.", errorCode = "CommonAppData_VAT_HTCInvoiceNotFound", code });
            if (v.VatHTCStatus != "F") return Results.BadRequest(new { error = $"Chá»‰ huá»· Ä‘Æ°á»£c hoĂ¡ Ä‘Æ¡n Ä‘Ă£ duyá»‡t (Ä‘ang: {v.VatHTCStatus}).", errorCode = "CommonAppData_VAT_HTCInvoiceStatusNotMatched" });
            var whoUn = user.Identity?.Name ?? "system";
            var nowUn = DateTime.Now;
            v.VatHTCStatus = "C";
            if (!string.IsNullOrWhiteSpace(reason)) v.DeleteReason = reason!.Trim();
            v.ApprovedDate = nowUn; v.ApprovedBy = whoUn;
            var carsUn = await db.VatInvoiceCars.Where(c => c.OrgId == t.OrgId && c.VatInvoiceId == v.Id).ToListAsync();
            foreach (var c in carsUn) { c.HTCStatusDetail = "C"; c.LogLUDateTime = nowUn; c.LogLUBy = whoUn; }
            await db.SaveChangesAsync();
            return Results.Ok(new { v.HTCInvoiceCode, status = v.VatHTCStatus, v.DeleteReason, detailRows = carsUn.Count });
        }).RequireAuthorization();


        // Tá»ª CHá»I hoĂ¡ Ä‘Æ¡n chá» duyá»‡t â€” nguá»“n cĂ³ mĂ£ "R" (SQL lá»c `not in ('R','C')`).
        app.MapPost("/api/vatinvoices/{code}/reject", async (
            string code, string? reason, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            code = code.Trim().ToUpperInvariant();
            var v = await db.VatInvoices.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.HTCInvoiceCode == code);
            if (v is null) return Results.NotFound(new { error = $"KhĂ´ng tĂ¬m tháº¥y hoĂ¡ Ä‘Æ¡n {code}.", errorCode = "CommonAppData_VAT_HTCInvoiceNotFound", code });
            if (v.VatHTCStatus != "P") return Results.BadRequest(new { error = $"Chá»‰ tá»« chá»‘i Ä‘Æ°á»£c hoĂ¡ Ä‘Æ¡n Ä‘ang chá» duyá»‡t (Ä‘ang: {v.VatHTCStatus}).", errorCode = "CommonAppData_VAT_HTCInvoiceStatusNotMatched" });
            if (string.IsNullOrWhiteSpace(reason)) return Results.BadRequest(new { error = "Tá»« chá»‘i pháº£i ghi lĂ½ do.", errorCode = "VAT_HTCInvoiceReject_ReasonBeBlank" });
            v.VatHTCStatus = "R"; v.DeleteReason = reason!.Trim();
            v.ApprovedDate = DateTime.Now; v.ApprovedBy = user.Identity?.Name ?? "system";
            await db.SaveChangesAsync();
            return Results.Ok(new { v.HTCInvoiceCode, status = v.VatHTCStatus, v.DeleteReason });
        }).RequireAuthorization();


        // XĂ³a/Ä‘iá»u chá»‰nh HÄ Ä‘Ă£ phĂ¡t hĂ nh: Issued -> Deleted (báº¯t buá»™c lĂ½ do).
        app.MapPost("/api/vatinvoices/{code}/delete", async (string code, string? reason, AppDbContext db, ITenantContext t) =>
        {
            code = code.Trim().ToUpperInvariant();
            var v = await db.VatInvoices.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.HTCInvoiceCode == code);
            if (v is null) return Results.NotFound(new { error = $"KhĂ´ng tĂ¬m tháº¥y hoĂ¡ Ä‘Æ¡n {code}.", errorCode = "CommonAppData_VAT_HTCInvoiceNotFound", code });
            if (v.VatHTCStatus != "F") return Results.BadRequest(new { error = "Chá»‰ xĂ³a Ä‘Æ°á»£c hĂ³a Ä‘Æ¡n Ä‘Ă£ duyá»‡t/phĂ¡t hĂ nh.", errorCode = "CommonAppData_VAT_HTCInvoiceStatusNotMatched" });
            if (v.SourceInvoiceCode == "INVOICEREPLACE") return Results.BadRequest(new { error = "KhĂ´ng thá»ƒ xĂ³a hĂ³a Ä‘Æ¡n thay tháº¿.", errorCode = "VAT_HTCInvoiceDelete_NotDelInvoiceReplace" });
            if (string.IsNullOrWhiteSpace(reason)) return Results.BadRequest(new { error = "ChÆ°a nháº­p lĂ½ do xĂ³a hĂ³a Ä‘Æ¡n.", errorCode = "VAT_HTCInvoiceDelete_ReasonBeBlank" });
            v.VatHTCStatus = "C"; v.DeleteReason = reason!.Trim();   // nguá»“n dĂ¹ng Stage.Cancel
            await db.SaveChangesAsync();
            return Results.Ok(new { v.HTCInvoiceCode, status = v.VatHTCStatus, v.DeleteReason });
        }).RequireAuthorization();


        // ===== CĂ´ng vÄƒn gia háº¡n báº£o lĂ£nh (GrtClaimExt â€” port 1:1 FrmMngGrtClaimPM, cá»¥m Bank) =====
        // ===== đŸ”´ #5866 `FrmQLCVanGiaHan_PhatHanhBL` dĂ¹ng CHUNG báº£ng nhÆ°ng Ä‘Ă²i 13 bá»™ lá»c â€” route cÅ© chá»‰ cĂ³ 3 =====
        // Nguá»“n `Pmt_GrtClaimExt_Get` (`SalesService.cs:20602`, dá»±ng WHERE Ä‘á»™ng qua `AddWhereClause`, LIKE trĂªn
        // háº§u háº¿t cá»™t) lá»c trĂªn 4 báº£ng: `Pmt_GrtClaimExt` (header), `Pmt_GrtClaimExtDtl` (chi tiáº¿t xe),
        // `Guarantee` (ngĂ¢n hĂ ng), `Car_Car` (sá»‘ HÄ Ä‘áº¡i lĂ½ qua VIN). Route GET cÅ© (port cho `FrmMngGrtClaimPM`)
        // chá»‰ cĂ³ dealer/no/sign â€” thĂªm Ä‘á»§ pháº§n cĂ²n láº¡i CHO MĂ€N NĂ€Y, giá»¯ nguyĂªn route cÅ© (bá»• sung, khĂ´ng phĂ¡ vá»¡).
        // â ï¸ `strPGCDCarId` (lá»c CarId trĂªn `Pmt_GrtClaimExtDtl`) nguá»“n LUĂ”N truyá»n "" á»Ÿ mĂ n nĂ y (`txtCarId` bá»‹
        // comment trong `btnSearch_Click`) â€” KHĂ”NG port tham sá»‘ Ä‘Ă³ riĂªng, dĂ¹ng chung `carId` vá»›i `strCarID`
        // (tham sá»‘ THáº¬T Sá»° Ä‘Æ°á»£c dĂ¹ng, buá»™c vĂ o `txtCarID`).
        app.MapGet("/api/grtclaimexts", async (AppDbContext db, ITenantContext t, string? dealer, string? no, string? sign,
            DateTime? createdFrom, DateTime? createdTo, DateTime? signDateFrom, DateTime? signDateTo, string? flagisHTC,
            string? carId, string? vin, string? guaranteeNo, string? bankCode, string? bankCodeMonitor,
            string? bankGuaranteeNo, string? dlrContractNo) =>
        {
            var q = db.GrtClaimExts.Where(g => g.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(dealer)) q = q.Where(g => g.DealerCode.Contains(dealer!));   // nguá»“n LIKE, khĂ´ng "="
            if (!string.IsNullOrWhiteSpace(no)) q = q.Where(g => g.GrtClaimExtNo.Contains(no!));
            if (!string.IsNullOrWhiteSpace(sign)) q = q.Where(g => g.SignStatus == sign);
            if (!string.IsNullOrWhiteSpace(flagisHTC)) q = q.Where(g => g.FlagisHTC == flagisHTC);
            if (createdFrom is not null) q = q.Where(g => g.CreatedAt >= createdFrom);
            if (createdTo is not null) q = q.Where(g => g.CreatedAt <= createdTo);
            if (signDateFrom is not null) q = q.Where(g => g.SignDateTime != null && g.SignDateTime >= signDateFrom);
            if (signDateTo is not null) q = q.Where(g => g.SignDateTime != null && g.SignDateTime <= signDateTo);

            // Bá»™ lá»c náº±m á»Ÿ báº£ng chi tiáº¿t (CarId/VIN/GuaranteeNo) hoáº·c pháº£i JOIN (Guarantee/Car_VIN) â€” lá»c theo
            // Táº¬P GrtClaimExtId khá»›p Ä‘iá»u kiá»‡n rá»“i má»›i AND vĂ o header, Ä‘Ăºng ngá»¯ nghÄ©a "cĂ³ Ă­t nháº¥t 1 dĂ²ng khá»›p".
            if (!string.IsNullOrWhiteSpace(carId) || !string.IsNullOrWhiteSpace(vin) || !string.IsNullOrWhiteSpace(guaranteeNo)
                || !string.IsNullOrWhiteSpace(bankCode) || !string.IsNullOrWhiteSpace(bankCodeMonitor)
                || !string.IsNullOrWhiteSpace(bankGuaranteeNo) || !string.IsNullOrWhiteSpace(dlrContractNo))
            {
                var dtlQ = db.GrtClaimExtCars.Where(c => c.OrgId == t.OrgId);
                if (!string.IsNullOrWhiteSpace(carId)) dtlQ = dtlQ.Where(c => c.CarId.Contains(carId!));
                if (!string.IsNullOrWhiteSpace(vin)) dtlQ = dtlQ.Where(c => c.VIN.Contains(vin!));
                if (!string.IsNullOrWhiteSpace(guaranteeNo)) dtlQ = dtlQ.Where(c => c.GuaranteeNo.Contains(guaranteeNo!));
                if (!string.IsNullOrWhiteSpace(bankCode) || !string.IsNullOrWhiteSpace(bankCodeMonitor) || !string.IsNullOrWhiteSpace(bankGuaranteeNo))
                {
                    var grtNos = db.Guarantees.Where(x => x.OrgId == t.OrgId
                        && (string.IsNullOrWhiteSpace(bankCode) || x.BankCode == bankCode)
                        && (string.IsNullOrWhiteSpace(bankCodeMonitor) || x.BankCodeMonitor == bankCodeMonitor)
                        && (string.IsNullOrWhiteSpace(bankGuaranteeNo) || (x.BankGrtNo != null && x.BankGrtNo.Contains(bankGuaranteeNo!))))
                        .Select(x => x.GrtNo);
                    dtlQ = dtlQ.Where(c => grtNos.Contains(c.GuaranteeNo));
                }
                if (!string.IsNullOrWhiteSpace(dlrContractNo))
                {
                    var vins = db.CarVinMasters.Where(x => x.OrgId == t.OrgId && x.DlrCtrNo != null && x.DlrCtrNo.Contains(dlrContractNo!)).Select(x => x.VIN);
                    dtlQ = dtlQ.Where(c => vins.Contains(c.VIN));
                }
                var matchedIds = dtlQ.Select(c => c.GrtClaimExtId).Distinct();
                q = q.Where(g => matchedIds.Contains(g.Id));
            }

            var items = await q.OrderByDescending(g => g.Id).Take(500).Select(g => new
            {
                g.GrtClaimExtNo, g.DealerCode, g.BankCode, g.NumberOfGuaranteeExt, g.TotalCarNoStart, g.SignStatus, g.FileName, g.SignDateTime, g.SignBy, g.CreatedAt, g.CreatedBy,
                g.Remark, g.CancelDateTime, g.CancelBy, g.LUDateTime, g.LUBy,   // #191 Â§12: cá»™t má»›i pháº£i chiáº¿u á»Ÿ Cáº¢ GET
                g.LogLUDateTime, g.LogLUBy,   // #1451 Â§12
                g.FlagisHTC,   // #5866 Â§12
                cars = db.GrtClaimExtCars.Count(c => c.OrgId == t.OrgId && c.GrtClaimExtId == g.Id)
            }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapPost("/api/grtclaimexts", async (GrtClaimExtDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            if (string.IsNullOrWhiteSpace(dto.DealerCode)) return Results.BadRequest(new { error = "ChÆ°a chá»n Ä‘áº¡i lĂ½." });
            var cars = (dto.Cars ?? new()).Where(c => !string.IsNullOrWhiteSpace(c.VIN)).ToList();
            if (cars.Count == 0) return Results.BadRequest(new { error = "ChÆ°a cĂ³ xe gia háº¡n báº£o lĂ£nh." });
            var dupe = cars.GroupBy(c => c.VIN.Trim().ToUpperInvariant()).FirstOrDefault(g => g.Count() > 1);
            if (dupe != null) return Results.BadRequest(new { error = $"VIN {dupe.Key} bá»‹ trĂ¹ng!" });
            var no = "CVGH" + DateTime.Now.ToString("yyMMddHHmmss");
            var g2 = new GrtClaimExt { OrgId = t.OrgId, GrtClaimExtNo = no, DealerCode = dto.DealerCode.Trim(), BankCode = dto.BankCode?.Trim(), NumberOfGuaranteeExt = dto.NumberOfGuaranteeExt <= 0 ? 1 : dto.NumberOfGuaranteeExt, TotalCarNoStart = cars.Count, SignStatus = "P" };
            // #191 parity: nguá»“n `_SaveX_New20200522` ghi kĂ¨m CreatedBy/Remark/LU*/LogLU* ngay khi táº¡o.
            var whoNew = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var nowNew = DateTime.Now;
            g2.CreatedBy = whoNew; g2.Remark = (dto.Remark ?? "").Trim();
            g2.LUDateTime = nowNew; g2.LUBy = whoNew; g2.LogLUDateTime = nowNew; g2.LogLUBy = whoNew;
            db.GrtClaimExts.Add(g2); await db.SaveChangesAsync();
            foreach (var c in cars)
                db.GrtClaimExtCars.Add(new GrtClaimExtCar { OrgId = t.OrgId, GrtClaimExtId = g2.Id, CarId = c.CarId ?? "", VIN = c.VIN.Trim().ToUpperInvariant(), GuaranteeNo = c.GuaranteeNo ?? "", SignStatusDtl = "P" });
            await db.SaveChangesAsync();
            return Results.Ok(new { g2.GrtClaimExtNo, g2.BankCode, cars = cars.Count });
        }).RequireAuthorization();


        app.MapGet("/api/grtclaimexts/{no}/cars", async (string no, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim().ToUpperInvariant();
            var g = await db.GrtClaimExts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.GrtClaimExtNo == no);
            if (g is null) return Results.NotFound(new { no });
            var cars = await db.GrtClaimExtCars.Where(c => c.OrgId == t.OrgId && c.GrtClaimExtId == g.Id)
                .Select(c => new { c.CarId, c.VIN, c.GuaranteeNo, c.SignStatusDtl, c.LogLUDateTime, c.LogLUBy }).ToListAsync();
            return Results.Ok(new { g.GrtClaimExtNo, g.DealerCode, g.BankCode, g.NumberOfGuaranteeExt, g.TotalCarNoStart, g.SignStatus, g.FileName, g.SignDateTime, g.SignBy, g.CreatedAt, g.CreatedBy,
                g.Remark, g.CancelDateTime, g.CancelBy, g.LUDateTime, g.LUBy,   // #1450 Â§12
                g.LogLUDateTime, g.LogLUBy,   // #1451 Â§12
                count = cars.Count, cars });
        }).RequireAuthorization();


        // KĂ½ cĂ´ng vÄƒn gia háº¡n (upload file Ä‘Ă£ kĂ½). Guard idempotent theo FileName (Ä‘Ă£ kĂ½ thĂ¬ khĂ´ng kĂ½ láº¡i).
        app.MapPost("/api/grtclaimexts/{no}/sign", async (string no, GrtClaimExtSignDto body, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            no = no.Trim().ToUpperInvariant();
            var g = await db.GrtClaimExts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.GrtClaimExtNo == no);
            if (g is null) return Results.NotFound(new { no });
            if (string.IsNullOrWhiteSpace(body.FileName)) return Results.BadRequest(new { error = "ChÆ°a cĂ³ file kĂ½." });
            if (!string.IsNullOrWhiteSpace(g.FileName)) return Results.BadRequest(new { error = "CĂ´ng vÄƒn Ä‘Ă£ Ä‘Æ°á»£c kĂ½ (Ä‘Ă£ cĂ³ file), khĂ´ng kĂ½ láº¡i." });
            // đŸ”´ #191: nguá»“n `_SignX`(3201) Ä‘áº·t `GrtClaimExtStatus = Approved ("A")` â€” KHĂ”NG pháº£i "S";
            //    ghi kĂ¨m `SignBy`, `Remark`, `LU*`, `LogLU*`, vĂ  `GrtClaimExtStatusDtl` cá»§a CHI TIáº¾T theo header.
            //    (Guard tráº¡ng thĂ¡i cá»§a nguá»“n á»Ÿ Ä‘Ă¢y cÅ©ng CHáº¾T CĂ‚M â€” xem ghi chĂº á»Ÿ `/cancel`; giá»¯ guard idempotent
            //     theo FileName mĂ  port cÅ© Ä‘Ă£ cĂ³, vĂ¬ nĂ³ cháº·n tháº­t.)
            var whoSign = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var nowSign = DateTime.Now;
            g.FileName = body.FileName.Trim(); g.SignDateTime = nowSign; g.SignBy = whoSign; g.SignStatus = "A";
            g.Remark = (body.Remark ?? g.Remark ?? "").Trim();
            g.LUDateTime = nowSign; g.LUBy = whoSign; g.LogLUDateTime = nowSign; g.LogLUBy = whoSign;
            var cars = await db.GrtClaimExtCars.Where(c => c.OrgId == t.OrgId && c.GrtClaimExtId == g.Id).ToListAsync();
            foreach (var c in cars) { c.SignStatusDtl = "A"; c.LogLUDateTime = nowSign; c.LogLUBy = whoSign; }
            await db.SaveChangesAsync();
            return Results.Ok(new { g.GrtClaimExtNo, signStatus = g.SignStatus, g.FileName, signedCars = cars.Count });
        }).RequireAuthorization();


        // ===== #191 Huá»· cĂ´ng vÄƒn gia háº¡n báº£o lĂ£nh â€” `Pmt_GrtClaimExt_Cancel` (Lá»†NH CĂ’N THIáº¾U Háº²N) =====
        // Nguá»“n: `TERP.BizHTC/Biz.HTC.PaymentGrtExt.cs` â€” `_CancelX`(4159) / `_Cancel`(4379);
        //   há» hĂ ng: `_SaveX_New20200522`(1297) Â· `_SaveX_New20201210`(2007) Â· `_SignX`(3201) Â· `_CheckDB`(25).
        // BÆ¯á»C 3B: md5 Cáº¢ FILE `fc962972` KHá»P 2 mĂ¡y â€” dĂ¹ TĂN THÆ¯ Má»¤C KHĂC NHAU
        //   (laptop: `ERP.V15.DataWH.Release.20220125` Â· mĂ¡y 150: `ERP.V15.DataWH.Release.2025`).
        //
        // đŸ”´ TWIN (loáº¡i má»›i): HAI Ä‘Æ°á»ng ghi cĂ¹ng báº£ng dĂ¹ng HAI phiĂªn báº£n `SaveX` KHĂC NHAU, **cáº£ hai Ä‘á»u LIVE**:
        //   Â· nháº­p tay  : WS64 `Pmt_GrtClaimExt_Save_New20200522` â†’ `_SaveX_New20200522`;
        //   Â· tá»± sinh   : WS64 `Pmt_GrtClaimExt_GenAuto_New20201210` â†’ `_GenAutoX_New20201210` â†’ `_SaveX_New20201210`.
        //   â‡’ "hĂ m version cao hÆ¡n = hĂ m sá»‘ng" lĂ  SAI á»Ÿ Ä‘Ă¢y; pháº£i trace THEO Tá»ªNG ÄÆ¯á»œNG.
        //   Cáº£ cá»¥m `Pmt_GrtClaimExt_*` CHá»ˆ cĂ³ á»Ÿ WS 64-bit; WS 32-bit khĂ´ng cĂ³ lá»‡nh nĂ o.
        //
        // đŸ”´ GUARD CHáº¾T CĂ‚M Cá»¦A NGUá»’N (giá»¯ nguyĂªn hĂ nh vi, chá»‰ ghi rĂµ â€” cĂ¹ng cĂ¡ch xá»­ lĂ½ á»Ÿ #189):
        //   `_CheckDB(..., strFlagExistToCheck, strStatusListToCheck, ...)`: tham sá»‘ 1 CHá»ˆ so vá»›i `Flag.Active`("1")
        //   / `Flag.Inactive`("0"); tham sá»‘ 2 má»›i lĂ  danh sĂ¡ch tráº¡ng thĂ¡i. `_CancelX`(4211) truyá»n
        //   `GrtClaimExtStatus.Approved`("A") vĂ o **tham sá»‘ 1** vĂ  Ä‘á»ƒ tham sá»‘ 2 Rá»–NG â‡’ khĂ´ng nhĂ¡nh nĂ o khá»›p
        //   â‡’ **khĂ´ng kiá»ƒm gĂ¬ cáº£**: huá»· Ä‘Æ°á»£c á»Ÿ Má»ŒI tráº¡ng thĂ¡i, vĂ  cÅ©ng KHĂ”NG kiá»ƒm báº£n ghi cĂ³ tá»“n táº¡i.
        //   `_SignX`(3259) máº¯c y há»‡t vá»›i `Pending`("P"). CĂ¡ch dĂ¹ng ÄĂNG (`Flag.Yes`) náº±m á»Ÿ 3532 vĂ  3922.
        //   â‡’ Port giá»¯ Ä‘Ăºng hĂ nh vi nguá»“n: KHĂ”NG cháº·n theo tráº¡ng thĂ¡i. (NotFound á»Ÿ Ä‘Ă¢y lĂ  do tra cá»©u báº£n ghi,
        //     khĂ´ng pháº£i guard cá»§a nguá»“n.)
        //
        // đŸ”´ TAXONOMY (`TConst.GrtClaimExtStatus`, Const.Main.DMS40.cs:81): `P` Pending â†’ `A` Approved â†’ `C` Cancel.
        //   Port cÅ© dĂ¹ng `"S"` cho ÄĂƒ KĂ â€” SAI Tá»ª Vá»°NG (khĂ´ng cĂ³ "S" trong nguá»“n); Ä‘Ă£ Ä‘á»•i + migration `S â†’ A`.
        // Nguá»“n ghi khi huá»·: `GrtClaimExtStatus="C"`, `Remark`, `CancelDateTime`, `CancelBy`, `LUDateTime/LUBy`,
        //   `LogLUDateTime/LogLUBy`; vĂ  **cáº­p nháº­t CHI TIáº¾T** `Pmt_GrtClaimExtDtl.GrtClaimExtStatusDtl = "C"`
        //   + `LogLUDateTime/LogLUBy` (join qua `GrtClaimExtNo`). Ghi song song `_dbMain` vĂ  `_dbWH` (ná»£ dual-write).
        app.MapPost("/api/grtclaimexts/{no}/cancel", async (string no, GrtClaimExtCancelDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            no = no.Trim().ToUpperInvariant();
            var g = await db.GrtClaimExts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.GrtClaimExtNo == no);
            if (g is null) return Results.NotFound(new { no });

            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var now = DateTime.Now;

            g.SignStatus = "C";                       // cá»™t `GrtClaimExtStatus` cá»§a nguá»“n
            g.Remark = (dto.Remark ?? "").Trim();     // nguá»“n ghi ÄĂˆ Remark báº±ng chuá»—i truyá»n vĂ o (ká»ƒ cáº£ rá»—ng)
            g.CancelDateTime = now; g.CancelBy = who;
            g.LUDateTime = now; g.LUBy = who;
            g.LogLUDateTime = now; g.LogLUBy = who;

            var cars = await db.GrtClaimExtCars.Where(c => c.OrgId == t.OrgId && c.GrtClaimExtId == g.Id).ToListAsync();
            foreach (var c in cars) { c.SignStatusDtl = "C"; c.LogLUDateTime = now; c.LogLUBy = who; }

            await db.SaveChangesAsync();
            return Results.Ok(new { g.GrtClaimExtNo, status = g.SignStatus, g.Remark, g.CancelDateTime, g.CancelBy, cancelledCars = cars.Count });
        }).RequireAuthorization();


        // XĂ³a cĂ´ng vÄƒn gia háº¡n (port 1:1 FrmQLCVanGiaHan_PhatHanhBL btnDelete_Click) â€” chá»‰ khi SignStatus=P (chÆ°a kĂ½).
        app.MapDelete("/api/grtclaimexts/{no}", async (string no, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim().ToUpperInvariant();
            var g = await db.GrtClaimExts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.GrtClaimExtNo == no);
            if (g is null) return Results.NotFound(new { no });
            if (g.SignStatus != "P") return Results.BadRequest(new { error = "Tráº¡ng thĂ¡i cĂ´ng vÄƒn khĂ´ng há»£p lá»‡!" });
            db.GrtClaimExtCars.RemoveRange(db.GrtClaimExtCars.Where(c => c.OrgId == t.OrgId && c.GrtClaimExtId == g.Id));
            db.GrtClaimExts.Remove(g);
            await db.SaveChangesAsync();
            return Results.Ok(new { deleted = no });
        }).RequireAuthorization();


        // #5612 â€” ÄĂƒ XOĂ `SupportRecord`/`SupportPatchLog` (báº£ng tá»± táº¡o gá»™p giĂ¡/ngĂ y giao/mĂ£ NVBH/mĂ£ NH vĂ o
        // 1 record khoĂ¡ theo VIN). Cáº£ 4 trÆ°á»ng ÄĂƒ CĂ“ route riĂªng, Ä‘Ăºng khoĂ¡, Ä‘Ăºng guard, Ä‘Ăºng báº£ng lá»‹ch sá»­
        // Tá»ª TRÆ¯á»C (grep xĂ¡c nháº­n code váº«n cĂ²n, khĂ´ng pháº£i xoĂ¡ nháº§m):
        //   - Price        â†’ `POST /api/dealdetail/update-price` (DealerDealDetail.Price, khoĂ¡ DealNo+CarId,
        //                     guard VIN tá»“n táº¡i, log `DlsDealDetailHisUpdPrice`).
        //   - DeliveryDate â†’ `POST /api/cardeliverydate/update` (DealerDealDetail.DeliveryDate).
        //   - BankCode     â†’ `POST /api/deals/update-bankcode` (DealerDeal.BankCode, guard DealerCodeBuyer rá»—ng,
        //                     log `DealUpdBankCodeHis`) â€” KHĂC Háº²N `Dlr_Contract.BankCode` (xem dÆ°á»›i).
        //   - SalesManCode â†’ `POST /api/dlrcontracts/{no}/patch` field=bankCode|salesType|salesManCode
        //                     (Dlr_Contract, log `DlrContractUpd{BankCode,SalesType,SMCode}His` riĂªng tá»«ng trÆ°á»ng).
        // SupportRecord GHĂ‰P NHáº¦M 2 THá»°C THá»‚ KHĂC NHAU lĂ m má»™t (BankCode cá»§a `DealerDeal` != BankCode cá»§a
        // `DlrContract`), khoĂ¡ sai (VIN thay vĂ¬ DealNo/DlrContractNo+CarId), KHĂ”NG guard gĂ¬ â€” máº«u "2 nguá»“n sá»±
        // tháº­t" láº§n thá»© 7 (sau #4301/#4901/#4988/#5119/#5187/#5420). `wwwroot/support.html` lĂ  UI DUY NHáº¤T gá»i
        // route cÅ© â€” Ä‘Ă£ viáº¿t láº¡i thĂ nh trang ghi chĂº trá» sang 4 route tháº­t (chÆ°a cĂ³ UI riĂªng cho cĂ¡c route Ä‘Ă³).

        // ===== Äá» nghá»‹ tháº¿ cháº¥p xe (ReqMortgage â€” port 1:1 FrmNewRM_ReqMortgage + FrmMngRM_ReqMortgage, Sales/Payment) =====
        app.MapGet("/api/reqmortgages", async (AppDbContext db, ITenantContext t, string? bank, string? no, string? status) =>
        {
            var q = db.ReqMortgages.Where(r => r.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(bank)) q = q.Where(r => r.MortageBankCode == bank);
            if (!string.IsNullOrWhiteSpace(no)) q = q.Where(r => r.ReqRMNo.Contains(no!));
            if (!string.IsNullOrWhiteSpace(status)) q = q.Where(r => r.Status == status);
            var items = await q.OrderByDescending(r => r.Id).Take(500).Select(r => new
            {
                r.ReqRMNo, r.MortageBankCode, r.DealerCode, r.Status, r.MortageDate, r.CreatedAt, r.ApprovedAt,
                // #140 parity RM_ReqMortgage.
                r.CreatedBy, r.LUDateTime, r.LUBy, r.ApprovedBy, r.FinishedAt, r.FinishBy, r.Remark, r.LogLUDateTime, r.LogLUBy,
                cars = db.ReqMortgageCars.Count(c => c.OrgId == t.OrgId && c.ReqMortgageId == r.Id)
            }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapPost("/api/reqmortgages", async (ReqMortgageDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            if (string.IsNullOrWhiteSpace(dto.MortageBankCode)) return Results.BadRequest(new { error = "RM_ReqMortgage_Create_InvalidReqRMNo" });
            var cars = (dto.Cars ?? new()).Where(c => !string.IsNullOrWhiteSpace(c.VIN)).ToList();
            if (cars.Count == 0) return Results.BadRequest(new { error = "RM_ReqMortgage_Create_TableDetailBeBlank" });
            var dupe = cars.GroupBy(c => c.VIN.Trim().ToUpperInvariant()).FirstOrDefault(g => g.Count() > 1);
            if (dupe != null) return Results.BadRequest(new { error = "RM_ReqMortgage_Create_DuplicateKeyDetail", key = dupe.Key });
            var no = "RM" + DateTime.Now.ToString("yyMMddHHmmss");
            var whoRM = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system"; var nowRM = DateTime.Now;
            var r2 = new ReqMortgage { OrgId = t.OrgId, ReqRMNo = no, MortageBankCode = dto.MortageBankCode.Trim(), DealerCode = dto.DealerCode ?? "", MortageDate = dto.MortageDate, Status = "P",
                // #140 parity RM_ReqMortgage.
                CreatedBy = whoRM, LUDateTime = nowRM, LUBy = whoRM, Remark = dto.Remark, LogLUDateTime = nowRM, LogLUBy = whoRM };
            db.ReqMortgages.Add(r2); await db.SaveChangesAsync();
            foreach (var c in cars)
                db.ReqMortgageCars.Add(new ReqMortgageCar { OrgId = t.OrgId, ReqMortgageId = r2.Id, VIN = c.VIN.Trim().ToUpperInvariant(), ModelCode = c.ModelCode ?? "", EngineNo = c.EngineNo ?? "", CQNo = c.CQNo ?? "", CONo = c.CONo ?? "", DeclarationNo = c.DeclarationNo ?? "", CODate = c.CODate,
                    RMDtlStatus = "P",
                    // #140 parity RM_ReqMortgageDtl. ReqDMNo cá»‘ Ă½ Äá»‚ TRá»NG: nguá»“n gĂ¡n DBNull khi táº¡o,
                    // chá»‰ Ä‘iá»n khi cĂ³ Ä‘á» nghá»‹ giáº£i cháº¥p duyá»‡t lĂªn xe nĂ y (GiaiChap.cs:988).
                    CarId = c.CarId, DealerCode = c.DealerCode ?? dto.DealerCode, Remark = c.Remark,
                    MMSDocReqIdx = c.MMSDocReqIdx, OrderNoMnfPlMMS = c.OrderNoMnfPlMMS,
                    LogLUDateTime = nowRM, LogLUBy = whoRM });
            await db.SaveChangesAsync();
            return Results.Ok(new { r2.ReqRMNo, cars = cars.Count });
        }).RequireAuthorization();


        app.MapGet("/api/reqmortgages/{no}/cars", async (string no, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim().ToUpperInvariant();
            var r = await db.ReqMortgages.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.ReqRMNo == no);
            if (r is null) return Results.NotFound(new { error = "RM_ReqMortgage_CheckDB_ReqMortgageNotFound", no });
            var cars = await db.ReqMortgageCars.Where(c => c.OrgId == t.OrgId && c.ReqMortgageId == r.Id)
                .Select(c => new { c.VIN, c.ModelCode, c.EngineNo, c.CQNo, c.CONo, c.DeclarationNo, c.CODate,
                    c.RMDtlStatus, c.MortageBankCode, c.MortageStartDate, c.RedeemDate, c.ApprovedDate, c.ApprovedBy,
                    // #140 parity RM_ReqMortgageDtl.
                    c.CarId, c.DealerCode, c.FinishDate, c.FinishBy, c.ReqDMNo, c.Remark, c.MMSDocReqIdx, c.OrderNoMnfPlMMS, c.LogLUDateTime, c.LogLUBy }).ToListAsync();
            return Results.Ok(new { r.ReqRMNo, r.MortageBankCode, r.DealerCode, r.Status, r.MortageDate, r.CreatedAt, r.ApprovedAt,
                r.CreatedBy, r.LUDateTime, r.LUBy, r.ApprovedBy, r.FinishedAt, r.FinishBy, r.Remark, r.LogLUDateTime, r.LogLUBy,   // #1361 Â§12
                count = cars.Count, cars });
        }).RequireAuthorization();


        app.MapPost("/api/reqmortgages/{no}/{action}", async (string no, string action, AppDbContext db, ITenantContext t) =>
        {
            if (action is not ("approve" or "cancel")) return Results.BadRequest(new { error = "action = approve|cancel" });
            no = no.Trim().ToUpperInvariant();
            var r = await db.ReqMortgages.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.ReqRMNo == no);
            if (r is null) return Results.NotFound(new { error = "RM_ReqMortgage_CheckDB_ReqMortgageNotFound", no });
            if (r.Status != "P") return Results.BadRequest(new { error = "RM_ReqMortgage_CheckDB_RMStatusNotMatched" });
            if (action == "approve")
            {
                r.Status = "A"; r.ApprovedAt = DateTime.Now;
                // â ï¸ Lá»‘i táº¯t: nguá»“n duyá»‡t Tá»ªNG VIN (xem /approve-vin). á» Ä‘Ă¢y Ä‘á»“ng bá»™ má»i dĂ²ng cho nháº¥t quĂ¡n.
                foreach (var c in await db.ReqMortgageCars.Where(c => c.OrgId == t.OrgId && c.ReqMortgageId == r.Id).ToListAsync())
                {
                    if (c.RMDtlStatus != "P") continue;
                    c.RMDtlStatus = "A"; c.ApprovedDate = DateTime.Now;
                    c.MortageStartDate = DateTime.Now.Date;          // nguá»“n: MortageStartDate = ngĂ y duyá»‡t
                    c.MortageBankCode = r.MortageBankCode;
                }
            }
            else r.Status = "C";
            await db.SaveChangesAsync();
            return Results.Ok(new { r.ReqRMNo, r.Status });
        }).RequireAuthorization();


        // đŸ”´ DUYá»†T THáº¾ CHáº¤P THEO Tá»ªNG VIN â€” Ä‘Ăºng chiá»u nguá»“n (BizHTC.GiaiChap.cs:1370-1388).
        // Nguá»“n ghi cho DĂ’NG: RMDtlStatus="A" + ApprovedDate/By + **MortageStartDate = ngĂ y duyá»‡t** + MortageBankCode.
        app.MapPost("/api/reqmortgages/{no}/approve-vin", async (
            string no, string vin, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            no = no.Trim().ToUpperInvariant();
            var v = (vin ?? "").Trim().ToUpperInvariant();
            if (v.Length == 0) return Results.BadRequest(new { error = "ChÆ°a chá»n VIN cáº§n duyá»‡t." });
            var r = await db.ReqMortgages.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.ReqRMNo.ToUpper() == no);
            if (r is null) return Results.NotFound(new { error = "RM_ReqMortgage_CheckDB_ReqMortgageNotFound", no });
            var line = await db.ReqMortgageCars
                .FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.ReqMortgageId == r.Id && x.VIN.ToUpper() == v);
            if (line is null) return Results.NotFound(new { error = "RM_ReqMortgageDtl_CheckDB_ReqMortgageDtlNotFound", no, vin = v });
            // Guard nguá»“n (RM_ReqMortgageDtl_CheckDB vá»›i RMDtlStatusListToCheck = Pending).
            if (line.RMDtlStatus != "P")
                return Results.BadRequest(new { error = "RM_ReqMortgageDtl_CheckDB_RMDtlStatusNotMatched" });

            var now = DateTime.Now;
            line.RMDtlStatus = "A";
            line.ApprovedDate = now; line.ApprovedBy = user.Identity?.Name ?? "system";
            line.MortageStartDate = now.Date;
            line.MortageBankCode = r.MortageBankCode;

            var stillPending = await db.ReqMortgageCars
                .CountAsync(x => x.OrgId == t.OrgId && x.ReqMortgageId == r.Id && x.RMDtlStatus == "P" && x.Id != line.Id);
            if (stillPending == 0 && r.Status == "P") { r.Status = "A"; r.ApprovedAt = now; }

            await db.SaveChangesAsync();
            return Results.Ok(new { r.ReqRMNo, vin = v, lineStatus = line.RMDtlStatus, headerStatus = r.Status,
                line.MortageStartDate, remainingPending = stillPending });
        }).RequireAuthorization();


        // đŸ”´ XOĂ DĂ’NG VIN CHá»œ DUYá»†T â€” port 1:1 `RM_ReqMortgageDtl_Delete` â†’ `_DeleteX`
        // (BizHTC.GiaiChap.cs:1587/1703, caller FrmMngRM_ReqMortgage.cs:628). Nguá»“n: header pháº£i "P"
        // (RM_ReqMortgage_CheckDB Pending) + má»—i dĂ²ng VIN pháº£i "P" (RM_ReqMortgageDtl_CheckDB Pending)
        // rá»“i xoĂ¡ háº³n dĂ²ng Ä‘Ă³; náº¿u sau khi xoĂ¡ KHĂ”NG cĂ²n dĂ²ng nĂ o cho header, xoĂ¡ luĂ´n header.
        app.MapPost("/api/reqmortgages/{no}/delete-cars", async (
            string no, ReqMortgageDeleteCarsDto dto, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim().ToUpperInvariant();
            var vins = (dto.Vins ?? new()).Where(v => !string.IsNullOrWhiteSpace(v)).Select(v => v.Trim().ToUpperInvariant()).Distinct().ToList();
            if (vins.Count == 0) return Results.BadRequest(new { error = "RM_ReqMortgageDtl_Delete_TableDetailBeBlank" });
            var r = await db.ReqMortgages.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.ReqRMNo.ToUpper() == no);
            if (r is null) return Results.NotFound(new { error = "RM_ReqMortgage_CheckDB_ReqMortgageNotFound", no });
            if (r.Status != "P") return Results.BadRequest(new { error = "RM_ReqMortgage_CheckDB_RMStatusNotMatched" });

            var lines = await db.ReqMortgageCars.Where(x => x.OrgId == t.OrgId && x.ReqMortgageId == r.Id && vins.Contains(x.VIN.ToUpper())).ToListAsync();
            var missing = vins.Except(lines.Select(l => l.VIN.ToUpper())).ToList();
            if (missing.Count > 0) return Results.NotFound(new { error = "RM_ReqMortgageDtl_CheckDB_ReqMortgageDtlNotFound", missing });
            var bad = lines.FirstOrDefault(l => l.RMDtlStatus != "P");
            if (bad is not null) return Results.BadRequest(new { error = "RM_ReqMortgageDtl_CheckDB_RMDtlStatusNotMatched", vin = bad.VIN });

            db.ReqMortgageCars.RemoveRange(lines);
            await db.SaveChangesAsync();

            var remaining = await db.ReqMortgageCars.CountAsync(x => x.OrgId == t.OrgId && x.ReqMortgageId == r.Id);
            var headerDeleted = false;
            if (remaining == 0) { db.ReqMortgages.Remove(r); await db.SaveChangesAsync(); headerDeleted = true; }

            return Results.Ok(new { no, deleted = lines.Count, remaining, headerDeleted });
        }).RequireAuthorization();


        app.MapGet("/api/reqmortgages/statuses", () => Results.Ok(new
        {
            statuses = new[] {
                new { code = "P", name = "Chá» duyá»‡t" },
                new { code = "A", name = "Äang tháº¿ cháº¥p" },
                new { code = "F", name = "ÄĂ£ giáº£i cháº¥p" },
                new { code = "C", name = "ÄĂ£ huá»·" } },
            note = "Giáº£i cháº¥p KHĂ”NG lĂ m á»Ÿ Ä‘Ă¢y â€” duyá»‡t Ä‘á» nghá»‹ giáº£i cháº¥p (/api/reqredeems/{no}/approve-vin) sáº½ Ä‘Ă³ng dĂ²ng tháº¿ cháº¥p vá» 'F' vĂ  ghi RedeemDate.",
        })).RequireAuthorization();


        // ===== YĂªu cáº§u chá»©ng tá»« QC/xuáº¥t xÆ°á»Ÿng (QcDocReq â€” port 1:1 FrmMngQCDocReq, Sales/HTMV) =====
        app.MapGet("/api/qcdocreqs", async (AppDbContext db, ITenantContext t, string? no, string? status) =>
        {
            var q = db.QcDocReqs.Where(r => r.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(no)) q = q.Where(r => r.DocReqNo.Contains(no!));
            if (!string.IsNullOrWhiteSpace(status)) q = q.Where(r => r.DocReqStatus == status);
            var items = await q.OrderByDescending(r => r.Id).Take(500).Select(r => new
            {
                r.DocReqNo, r.CreateBy, r.DocReqStatus, r.CreateDTime, r.ApprDTime, r.ApprBy, r.Remark, r.LogLUDTime, r.LogLUBy,   // #372
                cars = db.QcDocReqCars.Count(c => c.OrgId == t.OrgId && c.QcDocReqId == r.Id)
            }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapPost("/api/qcdocreqs", async (QcDocReqDto dto, AppDbContext db, ITenantContext t) =>
        {
            var cars = (dto.Cars ?? new()).Where(c => !string.IsNullOrWhiteSpace(c.VIN)).ToList();
            if (cars.Count == 0) return Results.BadRequest(new { error = "ChÆ°a cĂ³ xe yĂªu cáº§u chá»©ng tá»«." });
            var dupe = cars.GroupBy(c => c.VIN.Trim().ToUpperInvariant()).FirstOrDefault(g => g.Count() > 1);
            if (dupe != null) return Results.BadRequest(new { error = $"VIN {dupe.Key} bá»‹ trĂ¹ng!" });
            var no = "QCDR" + DateTime.Now.ToString("yyMMddHHmmss");
            var r2 = new QcDocReq { OrgId = t.OrgId, DocReqNo = no, CreateBy = dto.CreateBy ?? "system", DocReqStatus = "PENDING",
                Remark = string.IsNullOrWhiteSpace(dto.Remark) ? null : dto.Remark.Trim(), LogLUDTime = DateTime.Now, LogLUBy = dto.CreateBy ?? "system" };   // #372
            db.QcDocReqs.Add(r2); await db.SaveChangesAsync();
            foreach (var c in cars)
                db.QcDocReqCars.Add(new QcDocReqCar { OrgId = t.OrgId, QcDocReqId = r2.Id, OrderNo = c.OrderNo ?? "", ModelCode = c.ModelCode ?? "", SpecCode = c.SpecCode ?? "", ColorCode = c.ColorCode ?? "", VIN = c.VIN.Trim().ToUpperInvariant(), EngineNo = c.EngineNo ?? "", OriginNo = c.OriginNo ?? "", FGFormNo = c.FGFormNo ?? "", QCNo = c.QCNo ?? "", ClearanceFormNo = c.ClearanceFormNo ?? "", DocDeliverTypeCode = c.DocDeliverTypeCode ?? "", DocReqDtlStatus = "PENDING", FlagChangedFGFormNo = c.FlagChangedFGFormNo,
                    OrdMonth = c.OrdMonth ?? "", SpecDescription = c.SpecDescription ?? "", ColorNameVN = c.ColorNameVN ?? "", FGFormDate = c.FGFormDate, IssueDate = c.IssueDate, ClearanceFormDate = c.ClearanceFormDate, PDIDate = c.PDIDate });   // #5900
            await db.SaveChangesAsync();
            return Results.Ok(new { r2.DocReqNo, cars = cars.Count });
        }).RequireAuthorization();


        app.MapGet("/api/qcdocreqs/{no}/cars", async (string no, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim().ToUpperInvariant();
            var r = await db.QcDocReqs.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DocReqNo == no);
            if (r is null) return Results.NotFound(new { no });
            var cars = await db.QcDocReqCars.Where(c => c.OrgId == t.OrgId && c.QcDocReqId == r.Id)
                .Select(c => new { c.OrderNo, c.ModelCode, c.SpecCode, c.ColorCode, c.VIN, c.EngineNo, c.OriginNo, c.FGFormNo, c.QCNo, c.ClearanceFormNo, c.DocReqDtlStatus, c.DocDeliverTypeCode, c.FlagChangedFGFormNo, /*merge session-a*/
                    c.OrdMonth, c.SpecDescription, c.ColorNameVN, c.FGFormDate, c.IssueDate, c.ClearanceFormDate, c.PDIDate }).ToListAsync();   // #5900
            return Results.Ok(new { r.DocReqNo, r.DocReqStatus, count = cars.Count, cars, r.CreateBy, r.CreateDTime, r.ApprDTime /*merge session-a*/  });
        }).RequireAuthorization();


        app.MapPost("/api/qcdocreqs/{no}/{action}", async (string no, string action, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            if (action is not ("approve" or "cancel")) return Results.BadRequest(new { error = "action = approve|cancel" });
            no = no.Trim().ToUpperInvariant();
            var r = await db.QcDocReqs.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DocReqNo == no);
            if (r is null) return Results.NotFound(new { no });
            if (r.DocReqStatus != "PENDING") return Results.BadRequest(new { error = action == "approve" ? "YĂªu cáº§u khĂ´ng á»Ÿ tráº¡ng thĂ¡i chá» duyá»‡t." : "KhĂ´ng thá»ƒ há»§y yĂªu cáº§u nĂ y." });
            r.DocReqStatus = action == "approve" ? "APPROVE" : "CANCEL";
            var whoQc = user.Identity?.Name ?? "system";
            if (action == "approve") { r.ApprDTime = DateTime.Now; r.ApprBy = whoQc; }   // #372 TblQC_DocReq.ApprDTime/ApprBy
            r.LogLUDTime = DateTime.Now; r.LogLUBy = whoQc;
            var cars = await db.QcDocReqCars.Where(c => c.OrgId == t.OrgId && c.QcDocReqId == r.Id).ToListAsync();
            foreach (var c in cars) c.DocReqDtlStatus = r.DocReqStatus;
            await db.SaveChangesAsync();
            return Results.Ok(new { r.DocReqNo, status = r.DocReqStatus, cars = cars.Count });
        }).RequireAuthorization();


        // ===== ÄÆ¡n hĂ ng nĂ¢ng cáº¥p (UpgradeOrder â€” port 1:1 FrmUpgradeOrder + FrmUpgradeMngOrderHtc, Sales/Upgrade) =====
        app.MapGet("/api/upgradeorders", async (AppDbContext db, ITenantContext t, string? dealer, string? month, string? type, string? status) =>
        {
            var q = db.UpgradeOrders.Where(o => o.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(dealer)) q = q.Where(o => o.DealerCode == dealer);
            if (!string.IsNullOrWhiteSpace(month)) q = q.Where(o => o.OrderMonth == month);
            if (!string.IsNullOrWhiteSpace(type)) q = q.Where(o => o.OrderType == type);
            if (!string.IsNullOrWhiteSpace(status)) q = q.Where(o => o.Status == status);
            var items = await q.OrderByDescending(o => o.Id).Take(500).Select(o => new
            {
                o.OrderNo, o.DealerCode, o.OrderMonth, o.OrderType, o.OrderPolicy, o.TotalQty, o.Status, o.CreatedAt, o.ApprovedAt,
                lines = db.UpgradeOrderLines.Count(l => l.OrgId == t.OrgId && l.UpgradeOrderId == o.Id)
            }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapPost("/api/upgradeorders", async (UpgradeOrderDto dto, AppDbContext db, ITenantContext t) =>
        {
            if (string.IsNullOrWhiteSpace(dto.OrderType)) return Results.BadRequest(new { error = "ChÆ°a chá»n loáº¡i Ä‘Æ¡n hĂ ng!" });
            if (string.IsNullOrWhiteSpace(dto.OrderPolicy)) return Results.BadRequest(new { error = "ChÆ°a chá»n chĂ­nh sĂ¡ch Ä‘Æ¡n hĂ ng!" });
            if (string.IsNullOrWhiteSpace(dto.OrderMonth)) return Results.BadRequest(new { error = "ChÆ°a nháº­p thĂ¡ng Ä‘Æ¡n hĂ ng!" });
            var lines = (dto.Lines ?? new()).Where(l => !string.IsNullOrWhiteSpace(l.ModelCode) && l.Quantity > 0).ToList();
            if (lines.Count == 0) return Results.BadRequest(new { error = "LÆ°á»›i Ä‘Æ¡n hĂ ng trá»‘ng!" });
            var no = "UPO" + DateTime.Now.ToString("yyMMddHHmmss");
            var o2 = new UpgradeOrder { OrgId = t.OrgId, OrderNo = no, DealerCode = dto.DealerCode ?? "", OrderMonth = dto.OrderMonth.Trim(), OrderType = dto.OrderType.Trim(), OrderPolicy = dto.OrderPolicy.Trim(), Status = "Draft", TotalQty = lines.Sum(l => l.Quantity) };
            db.UpgradeOrders.Add(o2); await db.SaveChangesAsync();
            foreach (var l in lines)
                db.UpgradeOrderLines.Add(new UpgradeOrderLine { OrgId = t.OrgId, UpgradeOrderId = o2.Id, ModelCode = l.ModelCode.Trim(), SpecCode = l.SpecCode ?? "", ColorCode = l.ColorCode ?? "", Quantity = l.Quantity, PromotionModel = l.PromotionModel ?? "", DiscountAmount = l.DiscountAmount });
            await db.SaveChangesAsync();
            return Results.Ok(new { o2.OrderNo, lines = lines.Count, totalQty = o2.TotalQty });
        }).RequireAuthorization();


        app.MapGet("/api/upgradeorders/{no}/lines", async (string no, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim().ToUpperInvariant();
            var o = await db.UpgradeOrders.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.OrderNo == no);
            if (o is null) return Results.NotFound(new { no });
            var lines = await db.UpgradeOrderLines.Where(l => l.OrgId == t.OrgId && l.UpgradeOrderId == o.Id)
                .Select(l => new { l.ModelCode, l.SpecCode, l.ColorCode, l.Quantity, l.PromotionModel, l.DiscountAmount }).ToListAsync();
            return Results.Ok(new { o.OrderNo, o.DealerCode, o.OrderMonth, o.OrderType, o.OrderPolicy, o.TotalQty, o.Status, o.CreatedAt, o.ApprovedAt, count = lines.Count, lines });   // #1398 Â§12
        }).RequireAuthorization();


        app.MapPost("/api/upgradeorders/{no}/{action}", async (string no, string action, AppDbContext db, ITenantContext t) =>
        {
            if (action is not ("approve" or "reject")) return Results.BadRequest(new { error = "action = approve|reject" });
            no = no.Trim().ToUpperInvariant();
            var o = await db.UpgradeOrders.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.OrderNo == no);
            if (o is null) return Results.NotFound(new { no });
            if (o.Status != "Draft") return Results.BadRequest(new { error = "ÄÆ¡n hĂ ng khĂ´ng á»Ÿ tráº¡ng thĂ¡i chá» duyá»‡t." });
            o.Status = action == "approve" ? "Approved" : "Rejected";
            if (action == "approve") o.ApprovedAt = DateTime.Now;
            await db.SaveChangesAsync();
            return Results.Ok(new { o.OrderNo, o.Status });
        }).RequireAuthorization();


        // ===== TĂ­nh chi phĂ­ tĂ i chĂ­nh / chiáº¿t kháº¥u TT (FnExpCalc â€” port 1:1 FrmDMS40_2019_FnExp_Calc, Sales/Upgrade2019) =====
        app.MapGet("/api/fnexpcalcs", async (AppDbContext db, ITenantContext t, string? dealer, string? caNo, string? status) =>
        {
            var q = db.FnExpCalcs.Where(c => c.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(dealer)) q = q.Where(c => c.DealerCode == dealer);
            if (!string.IsNullOrWhiteSpace(caNo)) q = q.Where(c => c.CaNo.Contains(caNo!));
            if (!string.IsNullOrWhiteSpace(status)) q = q.Where(c => c.Status == status);
            var items = await q.OrderByDescending(c => c.Id).Take(500).Select(c => new
            {
                c.CaNo, c.DealerCode, c.FnExpPercent, c.TotalFnExp, c.Status, c.DlrSignStatus, c.HTCSignStatus, c.FnExpStatus, c.CreatedAt, c.ApprovedAt,
                lines = db.FnExpCalcLines.Count(l => l.OrgId == t.OrgId && l.FnExpCalcId == c.Id)
            }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapPost("/api/fnexpcalcs", async (FnExpCalcDto dto, AppDbContext db, ITenantContext t) =>
        {
            if (string.IsNullOrWhiteSpace(dto.DealerCode)) return Results.BadRequest(new { error = "ChÆ°a chá»n Ä‘áº¡i lĂ½." });
            if (dto.FnExpPercent <= 0) return Results.BadRequest(new { error = "LĂ£i suáº¥t CPTC pháº£i > 0." });
            var lines = (dto.Lines ?? new()).Where(l => !string.IsNullOrWhiteSpace(l.CarId)).ToList();
            if (lines.Count == 0) return Results.BadRequest(new { error = "ChÆ°a cĂ³ xe Ä‘á»ƒ tĂ­nh chi phĂ­ tĂ i chĂ­nh." });
            var rate = dto.FnExpPercent;
            // Chi phi TC 1 dong = (coc*ngayCoc + BL*ngayBL) * laiSuat%/nam / 365, lam tron dong.
            decimal CalcLine(FnExpCalcLineDto l) => Math.Round((l.FnDepositAmount * l.FnDepositCountDate + l.FnGrtAmount * l.FnGrtCountDate) * (rate / 100m) / 365m, 0);
            var ca = "CA" + DateTime.Now.ToString("yyMMddHHmmss");
            var c2 = new FnExpCalc { OrgId = t.OrgId, CaNo = ca, DealerCode = dto.DealerCode.Trim(), FnExpPercent = rate, Status = "Draft", DlrSignStatus = dto.DlrSignStatus ?? "NS", HTCSignStatus = dto.HTCSignStatus ?? "NS", FnExpStatus = dto.FnExpStatus ?? "NS" };
            db.FnExpCalcs.Add(c2); await db.SaveChangesAsync();
            decimal total = 0;
            foreach (var l in lines)
            {
                var fn = CalcLine(l); total += fn;
                db.FnExpCalcLines.Add(new FnExpCalcLine { OrgId = t.OrgId, FnExpCalcId = c2.Id, CarId = l.CarId.Trim(), SOCode = l.SOCode ?? "", FnDepositAmount = l.FnDepositAmount, FnDepositCountDate = l.FnDepositCountDate, FnGrtAmount = l.FnGrtAmount, FnGrtCountDate = l.FnGrtCountDate, FnTotalAmount = fn, PDAmount = l.PDAmount, TermActual = l.TermActual });
            }
            c2.TotalFnExp = total; await db.SaveChangesAsync();
            return Results.Ok(new { c2.CaNo, lines = lines.Count, totalFnExp = total, c2.DlrSignStatus, c2.HTCSignStatus, c2.FnExpStatus });
        }).RequireAuthorization();


        app.MapGet("/api/fnexpcalcs/{no}/lines", async (string no, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim().ToUpperInvariant();
            var c = await db.FnExpCalcs.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.CaNo == no);
            if (c is null) return Results.NotFound(new { no });
            var lines = await db.FnExpCalcLines.Where(l => l.OrgId == t.OrgId && l.FnExpCalcId == c.Id)
                .Select(l => new { l.CarId, l.SOCode, l.FnDepositAmount, l.FnDepositCountDate, l.FnGrtAmount, l.FnGrtCountDate, l.FnTotalAmount, l.PDAmount, l.TermActual }).ToListAsync();
            return Results.Ok(new { c.CaNo, c.DealerCode, c.FnExpPercent, c.TotalFnExp, c.Status, c.DlrSignStatus, c.HTCSignStatus, c.FnExpStatus, c.CreatedAt, c.ApprovedAt, count = lines.Count, lines });   // #1403 Â§12
        }).RequireAuthorization();


        app.MapPost("/api/fnexpcalcs/{no}/{action}", async (string no, string action, AppDbContext db, ITenantContext t) =>
        {
            if (action is not ("approve" or "reject")) return Results.BadRequest(new { error = "action = approve|reject" });
            no = no.Trim().ToUpperInvariant();
            var c = await db.FnExpCalcs.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.CaNo == no);
            if (c is null) return Results.NotFound(new { no });
            if (c.Status != "Draft") return Results.BadRequest(new { error = "Báº£ng tĂ­nh khĂ´ng á»Ÿ tráº¡ng thĂ¡i chá» duyá»‡t." });
            c.Status = action == "approve" ? "Approved" : "Rejected";
            if (action == "approve")
            {
                c.ApprovedAt = DateTime.Now;
                c.DlrSignStatus = "A";
                c.HTCSignStatus = "A";
                c.FnExpStatus = "S";
            }
            else
            {
                c.DlrSignStatus = "C";
                c.HTCSignStatus = "C";
                c.FnExpStatus = "C";
            }
            await db.SaveChangesAsync();
            return Results.Ok(new { c.CaNo, c.Status, c.DlrSignStatus, c.HTCSignStatus, c.FnExpStatus });
        }).RequireAuthorization();


        // ===== #5816 TĂŒM KIáº¾M Báº¢NG TĂNH CPTC (QUáº¢N LĂ) â€” `FrmDMS40_2019_MngDMS40_FnExp_Calc_FnExp_PmDc` =====
        // Trace: menu sá»‘ng FrmMain.cs:2763/2766 â†’ `DMS40_FnExp_Calc_FnExp_PmDcService.DMS40_FnExp_Calc_FnExp_PmDc_Get`
        //   â†’ WS â†’ biz `DMS40_FnExp_Calc_FnExp_PmDc_Get` (2010.HTC `DMS40/0.41.CalcFnExp.cs:2754`) â†’ `â€¦GetX_
        //   New20190418` (:1475). TrÆ°á»›c #5816 Mini chá»‰ cĂ³ `/api/fnexpcalcs` (mĂ n Táº O/duyá»‡t, 3 bá»™ lá»c: dealer/caNo/
        //   status) â€” mĂ n NĂ€Y lĂ  mĂ n TĂŒM KIáº¾M riĂªng, rá»™ng hÆ¡n (11 tham sá»‘ + cá» Main/WH), khĂ´ng dĂ¹ng láº¡i Ä‘Æ°á»£c.
        // đŸ”´ BUG THáº¬T â€” `flagisHTC` NÆ¯á»NG THáº²NG VĂ€O LITERAL (khĂ´ng tham sá»‘ hoĂ¡), khĂ¡c Má»ŒI bá»™ lá»c cĂ²n láº¡i cá»§a CHĂNH
        //   hĂ m nĂ y (Ä‘á»u qua `BuildWhere`/allow-list an toĂ n): `and ('@strFlagisHTC' = '' or cc.FlagisHTC =
        //   '@strFlagisHTC')` â€” `StringUtils.Replace` thay trá»±c tiáº¿p vĂ o chuá»—i SQL. Bá» máº·t injection cĂ²n Ä‘Ă³ dĂ¹
        //   client Ä‘Ă£ COMMENT bá»™ lá»c `FlagisHTC` kiá»ƒu `AddWhereClause` thĂ´ng thÆ°á»ng (client váº«n gá»­i `flagisHTC`
        //   qua Má»˜T tham sá»‘ RIĂNG, khĂ´ng qua `strWhereClause`) â€” khĂ´ng port theo kiá»ƒu nÆ°á»›ng, nhÆ°ng GHI Láº I Ä‘Ăºng
        //   hiá»‡n tráº¡ng nguá»“n, khĂ´ng tá»± vĂ¡ giĂ¹m nguá»“n.
        // ÄĂƒ TRáº¢ Ná»¢: Mini `FnExpCalc` Ä‘Ă£ cĂ³ Ä‘áº§y Ä‘á»§ ba trá»¥c riĂªng: `DlrSignStatus`/`HTCSignStatus`/`FnExpStatus`
        //   ("NS"=chÆ°a kĂ½/"A","S"=Ä‘Ă£ kĂ½/"C"=tá»« chá»‘i). BUPattern (`@strBUPatternOfUser`) chÆ°a cĂ³ claim BUPattern Ä‘á»ƒ enforce (khuĂ´n #B46/#B47).
        app.MapGet("/api/fnexpcalcs/search", async (AppDbContext db, ITenantContext t,
            string? caNo, string? dealerCode, DateTime? createdFrom, DateTime? createdTo,
            string? dlrSignStatus, string? htcSignStatus, string? fnExpStatus,
            string? carId, string? vin, string? flagEarlyCancel, string? flagisHTC) =>
        {
            var q = db.FnExpCalcs.Where(c => c.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(caNo)) q = q.Where(c => c.CaNo.Contains(caNo!.Trim()));
            if (!string.IsNullOrWhiteSpace(dealerCode)) q = q.Where(c => c.DealerCode == dealerCode!.Trim());
            if (createdFrom.HasValue) q = q.Where(c => c.CreatedAt >= createdFrom.Value);
            if (createdTo.HasValue) q = q.Where(c => c.CreatedAt <= createdTo.Value);
            if (!string.IsNullOrWhiteSpace(dlrSignStatus)) q = q.Where(c => c.DlrSignStatus == dlrSignStatus!.Trim());
            if (!string.IsNullOrWhiteSpace(htcSignStatus)) q = q.Where(c => c.HTCSignStatus == htcSignStatus!.Trim());
            if (!string.IsNullOrWhiteSpace(fnExpStatus)) q = q.Where(c => c.Status == fnExpStatus!.Trim() || c.FnExpStatus == fnExpStatus!.Trim());

            var cas = await q.AsNoTracking().ToListAsync();
            if (!string.IsNullOrWhiteSpace(carId) || !string.IsNullOrWhiteSpace(vin)
                || !string.IsNullOrWhiteSpace(flagEarlyCancel) || !string.IsNullOrWhiteSpace(flagisHTC))
            {
                var caIds = cas.Select(c => c.Id).ToList();
                var lines = await db.FnExpCalcLines.Where(l => l.OrgId == t.OrgId && caIds.Contains(l.FnExpCalcId)).AsNoTracking().ToListAsync();
                var carIds = lines.Select(l => l.CarId).Distinct().ToList();
                var carsByCarId = (await db.CarVinMasters.Where(c => c.OrgId == t.OrgId && c.CarId != null && carIds.Contains(c.CarId!))
                    .AsNoTracking().ToListAsync()).Where(c => c.CarId != null).GroupBy(c => c.CarId!).ToDictionary(g => g.Key, g => g.First());
                bool LineMatches(FnExpCalcLine l)
                {
                    if (!string.IsNullOrWhiteSpace(carId) && !l.CarId.Contains(carId!.Trim(), StringComparison.OrdinalIgnoreCase)) return false;
                    carsByCarId.TryGetValue(l.CarId, out var cv);
                    if (!string.IsNullOrWhiteSpace(vin) && !(cv != null && cv.VIN.Contains(vin!.Trim(), StringComparison.OrdinalIgnoreCase))) return false;
                    if (!string.IsNullOrWhiteSpace(flagEarlyCancel) && cv?.FlagEarlyCancel != flagEarlyCancel!.Trim()) return false;
                    if (!string.IsNullOrWhiteSpace(flagisHTC) && cv?.FlagisHTC != flagisHTC!.Trim()) return false;
                    return true;
                }
                var okCaIds = lines.Where(LineMatches).Select(l => l.FnExpCalcId).ToHashSet();
                cas = cas.Where(c => okCaIds.Contains(c.Id)).ToList();
            }

            var dealers = (await db.Dealers.Where(d => d.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(d => d.DealerCode).ToDictionary(g => g.Key, g => g.First());
            var items = cas.OrderBy(c => c.CaNo).Select(c =>
            {
                dealers.TryGetValue(c.DealerCode ?? "", out var dl);
                var caLines = db.FnExpCalcLines.Where(l => l.OrgId == t.OrgId && l.FnExpCalcId == c.Id).ToList();
                return new
                {
                    c.CaNo, c.DealerCode, DealerName = dl?.DealerName, c.CreatedAt, c.Status,
                    c.DlrSignStatus, c.HTCSignStatus, c.FnExpStatus,
                    fnExpStatusName = c.FnExpStatus == "S" || c.Status == "Approved" ? "ÄĂ£ duyá»‡t" : c.FnExpStatus == "C" || c.Status == "Rejected" ? "Tá»« chá»‘i" : "ChÆ°a kĂ½",
                    fnTotalAmountTotal = caLines.Sum(l => l.FnTotalAmount), pdAmountTotal = caLines.Sum(l => l.PDAmount),
                    lines = caLines.Count
                };
            }).ToList();

            return Results.Ok(new
            {
                count = items.Count, items,
                signStatusAxesNote = "Ba trá»¥c riĂªng DlrSignStatus/HTCSignStatus/FnExpStatus cá»§a nguá»“n Ä‘Ă£ Ä‘Æ°á»£c port Ä‘áº§y Ä‘á»§ 1:1 sang FnExpCalc (#5816 tráº£ ná»£).",
                bakeParamMixNote = "Nguon nuong flagisHTC THANG vao literal SQL (khong tham so hoa), khac moi bo loc " +
                    "con lai cua chinh ham nay (qua BuildWhere an toan) - ghi lai hien trang, khong tu va giup nguon (#5816).",
                buPatternNotEnforcedNote = "md.BUCode like @strBUPatternOfUser dang SONG o nguon (inner join, khong " +
                    "comment) - Mini chua co claim BUPattern de enforce giong het, khong tu bit (#5816)."
            });
        }).RequireAuthorization();


        // ===== Lá»‹ch sáº£n xuáº¥t / ETA xe nháº­p (WoSchedule â€” port 1:1 FrmImportETAMng, Sales/WorkOrder) =====
        app.MapGet("/api/woschedules", async (AppDbContext db, ITenantContext t, string? no, string? createdBy, string? status) =>
        {
            var q = db.WoSchedules.Where(s => s.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(no)) q = q.Where(s => s.ScheduleNo.Contains(no!));
            if (!string.IsNullOrWhiteSpace(createdBy)) q = q.Where(s => s.CreatedBy == createdBy);
            if (!string.IsNullOrWhiteSpace(status)) q = q.Where(s => s.Status == status);
            var items = await q.OrderByDescending(s => s.Id).Take(500).Select(s => new
            {
                s.ScheduleNo, s.CreatedBy, s.Status, s.CreatedAt,
                lines = db.WoScheduleLines.Count(l => l.OrgId == t.OrgId && l.WoScheduleId == s.Id),
                totalOrder = db.WoScheduleLines.Where(l => l.OrgId == t.OrgId && l.WoScheduleId == s.Id).Sum(l => (int?)l.QtyOrder) ?? 0,
                totalProduct = db.WoScheduleLines.Where(l => l.OrgId == t.OrgId && l.WoScheduleId == s.Id).Sum(l => (int?)l.QtyProduct) ?? 0
            }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapPost("/api/woschedules", async (WoScheduleDto dto, AppDbContext db, ITenantContext t) =>
        {
            // #404 WO_Schedule_Add_New20181115 (BizHTC.WorkOrder.cs:360-440): QtyOrder < 0 â‡’ _InvalidQtyOrder; bá»‘n cá»™t
            //   QtyProduct / QtyCurrProduct / QtyCurrEstimate / QtyCFOrder pháº£i 0 â‰¤ x â‰¤ QtyOrder â‡’ 400 (port cÅ© Káº¸P QtyProduct â€” sai nguá»“n).
            //   QtyOrder = 0 há»£p lá»‡ á»Ÿ nguá»“n â‡’ khĂ´ng cĂ²n lá»c bá» dĂ²ng SL 0.
            var lines = (dto.Lines ?? new()).Where(l => !string.IsNullOrWhiteSpace(l.WorkOrderNo)).ToList();
            if (lines.Count == 0) return Results.BadRequest(new { error = "Lá»‹ch sáº£n xuáº¥t trá»‘ng." });
            foreach (var l in lines)
            {
                if (l.QtyOrder < 0) return Results.BadRequest(new { error = $"{l.WorkOrderNo}: SL Ä‘áº·t hĂ ng Ă¢m.", code = "WO_Schedule_Add_InvalidQtyOrder", l.QtyOrder });
                foreach (var (name, v) in new[] { ("QtyProduct", l.QtyProduct), ("QtyCurrProduct", l.QtyCurrProduct), ("QtyCurrEstimate", l.QtyCurrEstimate), ("QtyCFOrder", l.QtyCFOrder) })
                    if (v < 0 || v > l.QtyOrder)
                        return Results.BadRequest(new { error = $"{l.WorkOrderNo}: {name} = {v} pháº£i náº±m trong [0, {l.QtyOrder}].", code = "WO_Schedule_Add_Invalid" + name, l.QtyOrder });
            }
            var dupe = lines.GroupBy(l => l.WorkOrderNo.Trim().ToUpperInvariant()).FirstOrDefault(g => g.Count() > 1);
            if (dupe != null) return Results.BadRequest(new { error = $"Sá»‘ lá»‡nh SX {dupe.Key} bá»‹ trĂ¹ng!" });
            var no = "WOS" + DateTime.Now.ToString("yyMMddHHmmss");
            // #404 nguá»“n khoĂ¡ WO_Schedule theo CreatedDate (tá»›i giĂ¢y) â‡’ hai láº§n táº¡o cĂ¹ng giĂ¢y vá»¡ PK â‡’ bĂ¡o lá»—i; port cÅ© táº¡o TRĂ™NG sá»‘ lá»‹ch.
            if (await db.WoSchedules.AnyAsync(x => x.OrgId == t.OrgId && x.ScheduleNo == no))
                return Results.BadRequest(new { error = $"Lá»‹ch {no} Ä‘Ă£ tá»“n táº¡i, thá»­ láº¡i sau 1 giĂ¢y.", code = "WO_Schedule_Add_ExistCreatedDate" });
            var s2 = new WoSchedule { OrgId = t.OrgId, ScheduleNo = no, CreatedBy = dto.CreatedBy ?? "system", Status = "Open" };
            db.WoSchedules.Add(s2); await db.SaveChangesAsync();
            foreach (var l in lines)
            {
                var prod = l.QtyProduct;
                db.WoScheduleLines.Add(new WoScheduleLine { OrgId = t.OrgId, WoScheduleId = s2.Id, WorkOrderNo = l.WorkOrderNo.Trim(), ModelCode = l.ModelCode ?? "", SpecCode = l.SpecCode ?? "", ColorCode = l.ColorCode ?? "", QtyOrder = l.QtyOrder, QtyProduct = prod, QtyRemain = l.QtyOrder - prod, CreatedDate = DateTime.Now, QtyRemainOrder = l.QtyRemainOrder ?? 0m,
                    QtyCurrProduct = l.QtyCurrProduct, QtyCurrEstimate = l.QtyCurrEstimate, QtyCFOrder = l.QtyCFOrder });   // #404
            }
            await db.SaveChangesAsync();
            // Neu tat ca dong da du SL -> Closed
            if (!await db.WoScheduleLines.AnyAsync(l => l.OrgId == t.OrgId && l.WoScheduleId == s2.Id && l.QtyRemain > 0)) { s2.Status = "Closed"; await db.SaveChangesAsync(); }
            return Results.Ok(new { s2.ScheduleNo, lines = lines.Count, status = s2.Status });
        }).RequireAuthorization();
    }
}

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
    internal static void MapLegacyPart20(this WebApplication app)
    {

        app.MapGet("/api/salesmanofmonth/{dealer}/{month}/staff", async (string dealer, DateTime month, AppDbContext db, ITenantContext t) =>
        {
            dealer = dealer.Trim().ToUpperInvariant();
            var h = await db.HrSalesManOfMonths.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DealerCode == dealer && x.HRMonth == month);
            if (h is null) return Results.NotFound(new { dealer, month });
            var staff = await db.HrSalesManOfMonthDtls.Where(x => x.OrgId == t.OrgId && x.DealerCode == dealer && x.HRMonth == month)
                .OrderBy(x => x.SMCode).Select(x => new {
                    x.SMCode, x.SMName, x.SMGender, x.SMDateOfBirth, x.SMPhoneNo, x.SMEmail, x.SMAddress, x.ProvinceCode,
                    x.QualificationCode, x.SMSpecialized, x.SMYearExperence, x.SMStartDate, x.SMEndDate, x.DepartmentCode,
                    x.SMPosition, x.SMType, x.CertificateCode, x.SMFlagActive, x.WebsiteLink, x.FacebookLink, x.FanpageLink,
                    x.GroupLink, x.ZaloLink, x.SMStatus, x.DaysOfService, x.ListDealerHyundai, x.EffEndCertificate,
                    x.AccountHTA, x.BDHStatus, x.ChallengeStartDate, x.ChallengeEndDate, x.QualityRank, x.SMHyundaiCode,
                    x.IdentityCardNo, x.UpdateStatusBy, x.UpdateStatusDtime, x.ViolateNumber, x.ViolateTypeId,
                    x.ViolateTypeName, x.ViolateDateStart, x.ViolateDateEnd, x.Remark, x.LogLUDateTime, x.LogLUBy }).ToListAsync();
            return Results.Ok(new { header = new { h.DealerCode, h.HRMonth, h.QtySMWorking, h.QtySMNoWorking,
                h.CreatedDateTime, h.CreatedBy, h.LogLUDateTime, h.LogLUBy }, count = staff.Count, staff });
        }).RequireAuthorization();


        // Chá»‘t 1 Ä‘áº¡i lĂ½ cho 1 thĂ¡ng.
        // â ï¸ Lá»†CH NGUá»’N CĂ“ CHá»¦ Ă: SQL nguá»“n chá»‰ `insertâ€¦select`, KHĂ”NG xoĂ¡ dá»¯ liá»‡u thĂ¡ng cÅ© vĂ  KHĂ”NG kiá»ƒm
        //    trĂ¹ng â‡’ cháº¡y job hai láº§n cĂ¹ng thĂ¡ng lĂ  **nhĂ¢n Ä‘Ă´i** cáº£ báº£ng Ä‘áº§u láº«n báº£ng chi tiáº¿t. á» Ä‘Ă¢y cháº·n
        //    báº±ng 409 thay vĂ¬ Ă¢m tháº§m nhĂ¢n báº£n; muá»‘n chá»‘t láº¡i thĂ¬ DELETE trÆ°á»›c (endpoint bĂªn dÆ°á»›i).
        // Hai con sá»‘ Ä‘áº¿m nguá»“n Tá»° TĂNH (Ä‘áº¿m nhĂ¢n viĂªn Ä‘ang lĂ m / nghá»‰ trong thĂ¡ng) â€” á»Ÿ Ä‘Ă¢y suy tá»« chĂ­nh
        //    danh sĂ¡ch gá»­i lĂªn theo Ä‘Ăºng Ä‘á»‹nh nghÄ©a 20221026: Ä‘ang lĂ m = SMStatus âˆˆ {1,2,3}, nghá»‰ = "0".
        app.MapPost("/api/salesmanofmonth", async (SmOfMonthDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var dealer = (dto.DealerCode ?? "").Trim().ToUpperInvariant();
            if (dealer.Length == 0) return Results.BadRequest(new { error = "ChÆ°a cĂ³ mĂ£ Ä‘áº¡i lĂ½." });
            var rows = (dto.Details ?? new()).Where(x => !string.IsNullOrWhiteSpace(x.SMCode)).ToList();
            var dupe = rows.GroupBy(x => x.SMCode.Trim().ToUpperInvariant()).FirstOrDefault(g => g.Count() > 1);
            if (dupe is not null) return Results.BadRequest(new { error = $"NhĂ¢n viĂªn {dupe.Key} bá»‹ trĂ¹ng trong danh sĂ¡ch." });
            if (await db.HrSalesManOfMonths.AnyAsync(x => x.OrgId == t.OrgId && x.DealerCode == dealer && x.HRMonth == dto.HRMonth))
                return Results.Conflict(new { error = $"Äáº¡i lĂ½ {dealer} Ä‘Ă£ chá»‘t thĂ¡ng nĂ y rá»“i â€” xoĂ¡ báº£n chá»‘t cÅ© trÆ°á»›c khi chá»‘t láº¡i." });

            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system"; var now = DateTime.Now;
            db.HrSalesManOfMonths.Add(new HrSalesManOfMonth {
                OrgId = t.OrgId, DealerCode = dealer, HRMonth = dto.HRMonth,
                QtySMWorking = rows.Count(x => x.SMStatus is "1" or "2" or "3"),
                QtySMNoWorking = rows.Count(x => x.SMStatus == "0"),
                CreatedDateTime = now, CreatedBy = who, LogLUDateTime = now, LogLUBy = who });
            foreach (var r in rows)
                db.HrSalesManOfMonthDtls.Add(new HrSalesManOfMonthDtl {
                    OrgId = t.OrgId, HRMonth = dto.HRMonth, DealerCode = dealer, SMCode = r.SMCode.Trim().ToUpperInvariant(),
                    SMName = r.SMName, SMGender = r.SMGender, SMDateOfBirth = r.SMDateOfBirth, SMPhoneNo = r.SMPhoneNo,
                    SMEmail = r.SMEmail, SMAddress = r.SMAddress, ProvinceCode = r.ProvinceCode,
                    QualificationCode = r.QualificationCode, SMSpecialized = r.SMSpecialized, SMYearExperence = r.SMYearExperence,
                    SMStartDate = r.SMStartDate, SMEndDate = r.SMEndDate, DepartmentCode = r.DepartmentCode,
                    SMPosition = r.SMPosition, SMType = r.SMType, CertificateCode = r.CertificateCode,
                    SMFlagActive = r.SMFlagActive, WebsiteLink = r.WebsiteLink, FacebookLink = r.FacebookLink,
                    FanpageLink = r.FanpageLink, GroupLink = r.GroupLink, ZaloLink = r.ZaloLink, SMStatus = r.SMStatus,
                    DaysOfService = r.DaysOfService, ListDealerHyundai = r.ListDealerHyundai,
                    EffEndCertificate = r.EffEndCertificate, AccountHTA = r.AccountHTA, BDHStatus = r.BDHStatus,
                    ChallengeStartDate = r.ChallengeStartDate, ChallengeEndDate = r.ChallengeEndDate,
                    QualityRank = r.QualityRank, SMHyundaiCode = r.SMHyundaiCode, IdentityCardNo = r.IdentityCardNo,
                    UpdateStatusBy = r.UpdateStatusBy, UpdateStatusDtime = r.UpdateStatusDtime,
                    ViolateNumber = r.ViolateNumber, ViolateTypeId = r.ViolateTypeId, ViolateTypeName = r.ViolateTypeName,
                    ViolateDateStart = r.ViolateDateStart, ViolateDateEnd = r.ViolateDateEnd, Remark = r.Remark,
                    LogLUDateTime = now, LogLUBy = who });
            await db.SaveChangesAsync();
            return Results.Ok(new { dealer, month = dto.HRMonth, staff = rows.Count,
                working = rows.Count(x => x.SMStatus is "1" or "2" or "3"), noWorking = rows.Count(x => x.SMStatus == "0") });
        }).RequireAuthorization();


        app.MapDelete("/api/salesmanofmonth/{dealer}/{month}", async (string dealer, DateTime month, AppDbContext db, ITenantContext t) =>
        {
            dealer = dealer.Trim().ToUpperInvariant();
            var h = await db.HrSalesManOfMonths.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DealerCode == dealer && x.HRMonth == month);
            if (h is null) return Results.NotFound(new { dealer, month });
            db.HrSalesManOfMonthDtls.RemoveRange(await db.HrSalesManOfMonthDtls.Where(x => x.OrgId == t.OrgId && x.DealerCode == dealer && x.HRMonth == month).ToListAsync());
            db.HrSalesManOfMonths.Remove(h);
            await db.SaveChangesAsync();
            return Results.Ok(new { dealer, month, deleted = true });
        }).RequireAuthorization();


        // ---- Há» GPS: phĂ­ thuĂª thiáº¿t bá»‹ Ä‘á»‹nh vá»‹ ----
        app.MapGet("/api/paymentgps", async (AppDbContext db, ITenantContext t, string? status, string? month) =>
        {
            var q = db.PmtPaymentGpses.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(status)) q = q.Where(x => x.PaymentGPSStatus == status);
            if (!string.IsNullOrWhiteSpace(month)) q = q.Where(x => x.PmtMonth == month);
            var items = await q.OrderByDescending(x => x.Id).Take(500).Select(x => new {
                x.PaymentGPSNo, x.PmtMonth, x.CreateDateTime, x.CreateBy, x.AmountTotal, x.VAT, x.PaymentGPSStatus,
                x.App1DTime, x.App1By, x.App2DTime, x.App2By, x.CancelDTime, x.CancelBy,
                x.HTVSignStatus, x.HTVSignDTime, x.TCMSSignStatus, x.TCMSSignDTime, x.FilePath, x.LogLUDateTime, x.LogLUBy,
                cars = db.PmtPaymentGpsDetails.Count(d => d.OrgId == t.OrgId && d.PaymentGPSNo == x.PaymentGPSNo) }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapGet("/api/paymentgps/{no}", async (string no, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim().ToUpperInvariant();
            var h = await db.PmtPaymentGpses.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.PaymentGPSNo == no);
            if (h is null) return Results.NotFound(new { no });
            var d = await db.PmtPaymentGpsDetails.Where(x => x.OrgId == t.OrgId && x.PaymentGPSNo == no).Select(x => new {
                x.VIN, x.CarId, x.GPSID, x.GPSStartDate, x.CostGPSStartDate, x.RetailDate, x.CostGPSEndDate,
                x.PlanCostGPSDate, x.DeductDate, x.ActualCostGPSDate, x.PriceGPS, x.AmountGPS, x.ContractGPS,
                x.PaymentGPSDtlStatus, x.LogLUDateTime, x.LogLUBy }).ToListAsync();
            return Results.Ok(new { header = new { h.PaymentGPSNo, h.PmtMonth, h.CreateDateTime, h.CreateBy, h.AmountTotal, h.VAT,
                h.PaymentGPSStatus, h.App1DTime, h.App1By, h.App2DTime, h.App2By, h.CancelDTime, h.CancelBy,
                h.HTVSignStatus, h.HTVSignDTime, h.TCMSSignStatus, h.TCMSSignDTime, h.FilePath, h.LogLUDateTime, h.LogLUBy },
                count = d.Count, details = d });
        }).RequireAuthorization();


        app.MapPost("/api/paymentgps", async (PmtGpsDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
            await PmtGpsCreate(db, t.OrgId, user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system", dto.PmtMonth, dto.VAT,
                (dto.Details ?? new()).Where(x => !string.IsNullOrWhiteSpace(x.VIN)).ToList())).RequireAuthorization();


        app.MapPost("/api/paymentgps/{no}/{action}", async (string no, string action, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user, string? filePath) =>
        {
            no = no.Trim().ToUpperInvariant();
            var h = await db.PmtPaymentGpses.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.PaymentGPSNo == no);
            if (h is null) return Results.NotFound(new { no });
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system"; var now = DateTime.Now;
            var dtls = await db.PmtPaymentGpsDetails.Where(x => x.OrgId == t.OrgId && x.PaymentGPSNo == no).ToListAsync();
            string? err;
            switch (action)
            {
                case "approve1":
                    err = PmtGuard(h.PaymentGPSStatus, h.HTVSignStatus, h.TCMSSignStatus, "P", "P", "P");
                    if (err is not null) return Results.BadRequest(new { error = err });
                    h.PaymentGPSStatus = "A1"; h.App1DTime = now; h.App1By = who;
                    foreach (var d in dtls) { d.PaymentGPSDtlStatus = "A1"; d.LogLUDateTime = now; d.LogLUBy = who; }
                    break;
                case "approve2":
                    err = PmtGuard(h.PaymentGPSStatus, h.HTVSignStatus, h.TCMSSignStatus, "A1", "P", "P");
                    if (err is not null) return Results.BadRequest(new { error = err });
                    h.PaymentGPSStatus = "A2"; h.App2DTime = now; h.App2By = who;
                    foreach (var d in dtls) { d.PaymentGPSDtlStatus = "A2"; d.LogLUDateTime = now; d.LogLUBy = who; }
                    break;
                case "cancel":
                    err = PmtGuard(h.PaymentGPSStatus, h.HTVSignStatus, h.TCMSSignStatus, "P", "P", "P");
                    if (err is not null) return Results.BadRequest(new { error = err });
                    h.PaymentGPSStatus = "C"; h.CancelDTime = now; h.CancelBy = who;
                    foreach (var d in dtls) { d.PaymentGPSDtlStatus = "C"; d.LogLUDateTime = now; d.LogLUBy = who; }
                    break;
                case "sign-tcms":
                    err = PmtGuard(h.PaymentGPSStatus, h.HTVSignStatus, h.TCMSSignStatus, "A2", "P", "P");
                    if (err is not null) return Results.BadRequest(new { error = err });
                    h.TCMSSignStatus = "A"; h.TCMSSignDTime = now; h.FilePath = filePath ?? h.FilePath;
                    break;
                case "sign-htv":
                    // guard nguá»“n Ä‘Ă²i TCMS Ä‘Ă£ "A" â‡’ KHĂ”NG kĂ½ HTV trÆ°á»›c Ä‘Æ°á»£c.
                    err = PmtGuard(h.PaymentGPSStatus, h.HTVSignStatus, h.TCMSSignStatus, "A2", "P", "A");
                    if (err is not null) return Results.BadRequest(new { error = err });
                    h.HTVSignStatus = "A"; h.HTVSignDTime = now; h.FilePath = filePath ?? h.FilePath;
                    h.PaymentGPSStatus = "F";       // chá»‰ chá»¯ kĂ½ HTV má»›i Ä‘Ă³ng phiáº¿u
                    foreach (var d in dtls) { d.PaymentGPSDtlStatus = "F"; d.LogLUDateTime = now; d.LogLUBy = who; }
                    break;
                default: return Results.BadRequest(new { error = "action = approve1|approve2|cancel|sign-tcms|sign-htv" });
            }
            h.LogLUDateTime = now; h.LogLUBy = who;
            await db.SaveChangesAsync();
            return Results.Ok(new { h.PaymentGPSNo, status = h.PaymentGPSStatus, h.HTVSignStatus, h.TCMSSignStatus });
        }).RequireAuthorization();


        // ---- Há» AVN: thiáº¿t bá»‹ mĂ n hĂ¬nh giáº£i trĂ­ ----
        // ===== đŸ”´ #5874 `FrmQuanLyThanhToanAVN` gá»i `Pmt_PaymentAVN_Get` (`SalesService.cs:35301`) vá»›i 8 tham
        //    sá»‘ â€” route cÅ© chá»‰ cĂ³ `status`/`month` (2/8). Nguá»“n khá»›p CHĂNH XĂC trĂªn Má»ŒI cá»™t (ká»ƒ cáº£ PaymentAVNNo
        //    VĂ€ VIN â€” khĂ´ng LIKE), `CreateDateTime` lĂ  khoáº£ng (Ä‘á»‡m 00:00:00/23:59:59), `PmtMonth` so CHĂNH XĂC
        //    vá»›i "yyyy-MM-01" (client gá»­i "yyyy-MM"). ThĂªm Ä‘á»§ 6 tham sá»‘ cĂ²n thiáº¿u, giá»¯ Ä‘Ăºng ngá»¯ nghÄ©a "=".
        app.MapGet("/api/paymentavn", async (AppDbContext db, ITenantContext t, string? status, string? month,
            string? no, string? vin, DateTime? createdFrom, DateTime? createdTo, string? htvSignStatus, string? tcmsSignStatus) =>
        {
            var q = db.PmtPaymentAvns.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(status)) q = q.Where(x => x.PaymentAVNStatus == status);
            if (!string.IsNullOrWhiteSpace(month)) q = q.Where(x => x.PmtMonth == month);
            if (!string.IsNullOrWhiteSpace(no)) q = q.Where(x => x.PaymentAVNNo == no);   // #5874: nguá»“n khá»›p CHĂNH XĂC
            if (!string.IsNullOrWhiteSpace(htvSignStatus)) q = q.Where(x => x.HTVSignStatus == htvSignStatus);
            if (!string.IsNullOrWhiteSpace(tcmsSignStatus)) q = q.Where(x => x.TCMSSignStatus == tcmsSignStatus);
            if (createdFrom is not null) q = q.Where(x => x.CreateDateTime >= createdFrom);
            if (createdTo is not null) q = q.Where(x => x.CreateDateTime <= createdTo);
            if (!string.IsNullOrWhiteSpace(vin))   // nguá»“n khá»›p CHĂNH XĂC trĂªn Pmt_PaymentAVNDetail.VIN
            {
                var nos = db.PmtPaymentAvnDetails.Where(d => d.OrgId == t.OrgId && d.VIN == vin).Select(d => d.PaymentAVNNo).Distinct();
                q = q.Where(x => nos.Contains(x.PaymentAVNNo));
            }
            var items = await q.OrderByDescending(x => x.Id).Take(500).Select(x => new {
                x.PaymentAVNNo, x.PmtMonth, x.CreateDateTime, x.CreateBy, x.AmountTotal, x.PaymentAVNStatus,
                x.App1DTime, x.App1By, x.App2DTime, x.App2By, x.CancelDTime, x.CancelBy,
                x.HTVSignStatus, x.HTVSignDTime, x.TCMSSignStatus, x.TCMSSignDTime, x.FilePath, x.LogLUDateTime, x.LogLUBy,
                cars = db.PmtPaymentAvnDetails.Count(d => d.OrgId == t.OrgId && d.PaymentAVNNo == x.PaymentAVNNo) }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapGet("/api/paymentavn/{no}", async (string no, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim().ToUpperInvariant();
            var h = await db.PmtPaymentAvns.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.PaymentAVNNo == no);
            if (h is null) return Results.NotFound(new { no });
            var d = await db.PmtPaymentAvnDetails.Where(x => x.OrgId == t.OrgId && x.PaymentAVNNo == no).Select(x => new {
                x.VIN, x.EngineNo, x.InStorageDate, x.AVNDate, x.SerialNo, x.AVNCode, x.UnitPriceAVN, x.FlagPmtAVN,
                x.PaymentAVNDtlStatus, x.LogLUDateTime, x.LogLUBy }).ToListAsync();
            return Results.Ok(new { header = new { h.PaymentAVNNo, h.PmtMonth, h.CreateDateTime, h.CreateBy, h.AmountTotal,
                h.PaymentAVNStatus, h.App1DTime, h.App1By, h.App2DTime, h.App2By, h.CancelDTime, h.CancelBy,
                h.HTVSignStatus, h.HTVSignDTime, h.TCMSSignStatus, h.TCMSSignDTime, h.FilePath, h.LogLUDateTime, h.LogLUBy },
                count = d.Count, details = d });
        }).RequireAuthorization();


        app.MapPost("/api/paymentavn", async (PmtAvnDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
            await PmtAvnCreate(db, t.OrgId, user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system", dto.PmtMonth,
                (dto.Details ?? new()).Where(x => !string.IsNullOrWhiteSpace(x.VIN)).ToList())).RequireAuthorization();


        app.MapPost("/api/paymentavn/{no}/{action}", async (string no, string action, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user, string? filePath) =>
        {
            no = no.Trim().ToUpperInvariant();
            var h = await db.PmtPaymentAvns.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.PaymentAVNNo == no);
            if (h is null) return Results.NotFound(new { no });
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system"; var now = DateTime.Now;
            var dtls = await db.PmtPaymentAvnDetails.Where(x => x.OrgId == t.OrgId && x.PaymentAVNNo == no).ToListAsync();
            string? err;
            switch (action)
            {
                case "approve1":
                    err = PmtGuard(h.PaymentAVNStatus, h.HTVSignStatus, h.TCMSSignStatus, "P", "P", "P");
                    if (err is not null) return Results.BadRequest(new { error = err });
                    h.PaymentAVNStatus = "A1"; h.App1DTime = now; h.App1By = who;
                    foreach (var d in dtls) { d.PaymentAVNDtlStatus = "A1"; d.LogLUDateTime = now; d.LogLUBy = who; }
                    break;
                case "approve2":
                    err = PmtGuard(h.PaymentAVNStatus, h.HTVSignStatus, h.TCMSSignStatus, "A1", "P", "P");
                    if (err is not null) return Results.BadRequest(new { error = err });
                    h.PaymentAVNStatus = "A2"; h.App2DTime = now; h.App2By = who;
                    foreach (var d in dtls) { d.PaymentAVNDtlStatus = "A2"; d.LogLUDateTime = now; d.LogLUBy = who; }
                    break;
                case "cancel":
                    err = PmtGuard(h.PaymentAVNStatus, h.HTVSignStatus, h.TCMSSignStatus, "P", "P", "P");
                    if (err is not null) return Results.BadRequest(new { error = err });
                    h.PaymentAVNStatus = "C"; h.CancelDTime = now; h.CancelBy = who;
                    foreach (var d in dtls) { d.PaymentAVNDtlStatus = "C"; d.LogLUDateTime = now; d.LogLUBy = who; }
                    break;
                case "sign-tcms":
                    err = PmtGuard(h.PaymentAVNStatus, h.HTVSignStatus, h.TCMSSignStatus, "A2", "P", "P");
                    if (err is not null) return Results.BadRequest(new { error = err });
                    h.TCMSSignStatus = "A"; h.TCMSSignDTime = now; h.FilePath = filePath ?? h.FilePath;
                    break;
                case "sign-htv":
                    err = PmtGuard(h.PaymentAVNStatus, h.HTVSignStatus, h.TCMSSignStatus, "A2", "P", "A");
                    if (err is not null) return Results.BadRequest(new { error = err });
                    h.HTVSignStatus = "A"; h.HTVSignDTime = now; h.FilePath = filePath ?? h.FilePath;
                    h.PaymentAVNStatus = "F";
                    foreach (var d in dtls) { d.PaymentAVNDtlStatus = "F"; d.LogLUDateTime = now; d.LogLUBy = who; }
                    break;
                default: return Results.BadRequest(new { error = "action = approve1|approve2|cancel|sign-tcms|sign-htv" });
            }
            h.LogLUDateTime = now; h.LogLUBy = who;
            await db.SaveChangesAsync();
            return Results.Ok(new { h.PaymentAVNNo, status = h.PaymentAVNStatus, h.HTVSignStatus, h.TCMSSignStatus });
        }).RequireAuthorization();


        // ---- Há» Storage: phĂ­ lÆ°u kho + phá»§ sÆ¡n ----
        // â›” Ná»¢: phiáº¿u nĂ y nguá»“n do JOB sinh (`Job_Pmt_PaymentStorage_Create`, 0.34.Contract.cs:26138) báº±ng má»™t
        //    truy váº¥n tá»•ng há»£p lá»›n (báº­c lÆ°u kho Ă— Ä‘Æ¡n giĂ¡ Ă— sá»‘ ngĂ y). á» Ä‘Ă¢y CHá»ˆ port vĂ²ng Ä‘á»i phiáº¿u
        //    (nháº­p/sá»­a/duyá»‡t/kĂ½/xoĂ¡); THUáº¬T TOĂN sinh phiáº¿u Ä‘á»ƒ má»™t vĂ²ng riĂªng â€” khĂ´ng bá»‹a cĂ´ng thá»©c.
        app.MapGet("/api/paymentstorage", async (AppDbContext db, ITenantContext t, string? status, string? month) =>
        {
            var q = db.PmtPaymentStorages.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(status)) q = q.Where(x => x.PaymentStorageStatus == status);
            if (!string.IsNullOrWhiteSpace(month)) q = q.Where(x => x.PmtMonth == month);
            var items = await q.OrderByDescending(x => x.Id).Take(500).Select(x => new {
                x.PaymentStorageNo, x.PmtMonth, x.CreateDateTime, x.CreateBy, x.AmountTotal, x.VAT, x.PaymentStorageStatus,
                x.App1DTime, x.App1By, x.App2DTime, x.App2By, x.CancelDTime, x.CancelBy,
                x.HTVSignStatus, x.HTVSignDTime, x.TCMSSignStatus, x.TCMSSignDTime, x.FilePath, x.LogLUDateTime, x.LogLUBy,
                cars = db.PmtPaymentStorageDetails.Count(d => d.OrgId == t.OrgId && d.PaymentStorageNo == x.PaymentStorageNo) }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapGet("/api/paymentstorage/{no}", async (string no, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim().ToUpperInvariant();
            var h = await db.PmtPaymentStorages.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.PaymentStorageNo == no);
            if (h is null) return Results.NotFound(new { no });
            var d = await db.PmtPaymentStorageDetails.Where(x => x.OrgId == t.OrgId && x.PaymentStorageNo == no).Select(x => new {
                x.VIN, x.CarId, x.StorageCodeInit, x.StorageDate, x.ApprovedDate2, x.DeliveryOutDate, x.DealerCode,
                x.InCostStorageDate, x.LevelStorage, x.OutCostStorageDate, x.CostStorageMonth, x.PriceCoat, x.PriceStorage,
                x.CostCoat, x.CostStorage, x.TotalAmount, x.PaymentStorageDtlStatus, x.Remark, x.LogLUDateTime, x.LogLUBy }).ToListAsync();
            return Results.Ok(new { header = new { h.PaymentStorageNo, h.PmtMonth, h.CreateDateTime, h.CreateBy, h.AmountTotal, h.VAT,
                h.PaymentStorageStatus, h.App1DTime, h.App1By, h.App2DTime, h.App2By, h.CancelDTime, h.CancelBy,
                h.HTVSignStatus, h.HTVSignDTime, h.TCMSSignStatus, h.TCMSSignDTime, h.FilePath, h.LogLUDateTime, h.LogLUBy },
                count = d.Count, details = d });
        }).RequireAuthorization();


        app.MapPost("/api/paymentstorage", async (PmtStorageDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
            await PmtStorageCreate(db, t.OrgId, user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system", dto.PmtMonth, dto.VAT,
                (dto.Details ?? new()).Where(x => !string.IsNullOrWhiteSpace(x.VIN)).ToList())).RequireAuthorization();


        // #386 Sá»­a phĂ­ che phá»§/lÆ°u kho tá»«ng VIN â€” port `Pmt_PaymentStorage_UpdateMulti` (TERP.BizHTC/DMS40/0.34.Contract.cs:26588; mĂ n FrmSuaThanhToanLuuKho).
        app.MapPost("/api/paymentstorage/{no}/update", async (string no, StoragePaymentEditDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
            await PmtStorageUpdate(db, t.OrgId, user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system", no, dto.Lines ?? new())).RequireAuthorization();


        // XoĂ¡ phiáº¿u (`Pmt_PaymentStorage_Delete`, 27612).
        // đŸ”´ Äá»c guard theo CHá»® KĂ hĂ m, KHĂ”NG theo comment táº¡i chá»— gá»i: chá»¯ kĂ½ lĂ 
        //    (â€¦, strHTVSignStatusListToCheck, strTCMSSignStatusListToCheck, strPaymentStorageStatusListToCheck)
        //    nĂªn bá»™ ("P","P","P,C") nghÄ©a lĂ  HTV="P", TCMS="P", **Doc âˆˆ {P,C}** â€” comment á»Ÿ chá»— gá»i láº¡i
        //    dĂ¡n nhĂ£n "P,C" cho TCMS, tá»©c GHI SAI. CĂ¹ng bá»™ vá»›i Pmt_PaymentPDI_Delete.
        app.MapDelete("/api/paymentstorage/{no}", async (string no, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim().ToUpperInvariant();
            var h = await db.PmtPaymentStorages.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.PaymentStorageNo == no);
            if (h is null) return Results.NotFound(new { no });
            var err = PmtGuard(h.PaymentStorageStatus, h.HTVSignStatus, h.TCMSSignStatus, "P,C", "P", "P");
            if (err is not null) return Results.BadRequest(new { error = err });
            db.PmtPaymentStorageDetails.RemoveRange(await db.PmtPaymentStorageDetails.Where(x => x.OrgId == t.OrgId && x.PaymentStorageNo == no).ToListAsync());
            db.PmtPaymentStorages.Remove(h);
            await db.SaveChangesAsync();
            return Results.Ok(new { no, deleted = true });
        }).RequireAuthorization();


        app.MapPost("/api/paymentstorage/{no}/{action}", async (string no, string action, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user, string? filePath) =>
        {
            no = no.Trim().ToUpperInvariant();
            var h = await db.PmtPaymentStorages.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.PaymentStorageNo == no);
            if (h is null) return Results.NotFound(new { no });
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system"; var now = DateTime.Now;
            var dtls = await db.PmtPaymentStorageDetails.Where(x => x.OrgId == t.OrgId && x.PaymentStorageNo == no).ToListAsync();
            string? err;
            switch (action)
            {
                case "approve1":
                    err = PmtGuard(h.PaymentStorageStatus, h.HTVSignStatus, h.TCMSSignStatus, "P", "P", "P");
                    if (err is not null) return Results.BadRequest(new { error = err });
                    h.PaymentStorageStatus = "A1"; h.App1DTime = now; h.App1By = who;
                    foreach (var d in dtls) { d.PaymentStorageDtlStatus = "A1"; d.LogLUDateTime = now; d.LogLUBy = who; }
                    break;
                case "approve2":
                    err = PmtGuard(h.PaymentStorageStatus, h.HTVSignStatus, h.TCMSSignStatus, "A1", "P", "P");
                    if (err is not null) return Results.BadRequest(new { error = err });
                    h.PaymentStorageStatus = "A2"; h.App2DTime = now; h.App2By = who;
                    foreach (var d in dtls) { d.PaymentStorageDtlStatus = "A2"; d.LogLUDateTime = now; d.LogLUBy = who; }
                    break;
                case "cancel":
                    err = PmtGuard(h.PaymentStorageStatus, h.HTVSignStatus, h.TCMSSignStatus, "P", "P", "P");
                    if (err is not null) return Results.BadRequest(new { error = err });
                    h.PaymentStorageStatus = "C"; h.CancelDTime = now; h.CancelBy = who;
                    foreach (var d in dtls) { d.PaymentStorageDtlStatus = "C"; d.LogLUDateTime = now; d.LogLUBy = who; }
                    break;
                case "sign-tcms":
                    err = PmtGuard(h.PaymentStorageStatus, h.HTVSignStatus, h.TCMSSignStatus, "A2", "P", "P");
                    if (err is not null) return Results.BadRequest(new { error = err });
                    h.TCMSSignStatus = "A"; h.TCMSSignDTime = now; h.FilePath = filePath ?? h.FilePath;
                    break;
                case "sign-htv":
                    err = PmtGuard(h.PaymentStorageStatus, h.HTVSignStatus, h.TCMSSignStatus, "A2", "P", "A");
                    if (err is not null) return Results.BadRequest(new { error = err });
                    h.HTVSignStatus = "A"; h.HTVSignDTime = now; h.FilePath = filePath ?? h.FilePath;
                    h.PaymentStorageStatus = "F";
                    foreach (var d in dtls) { d.PaymentStorageDtlStatus = "F"; d.LogLUDateTime = now; d.LogLUBy = who; }
                    break;
                default: return Results.BadRequest(new { error = "action = approve1|approve2|cancel|sign-tcms|sign-htv" });
            }
            h.LogLUDateTime = now; h.LogLUBy = who;
            await db.SaveChangesAsync();
            return Results.Ok(new { h.PaymentStorageNo, status = h.PaymentStorageStatus, h.HTVSignStatus, h.TCMSSignStatus });
        }).RequireAuthorization();


        // ---- Há» PDI: phĂ­ kiá»ƒm tra trÆ°á»›c giao xe ----
        // â›” Ná»¢: cÅ©ng do JOB sinh (`Job_Pmt_PaymentPDI_Create`, 29578) â€” chá»‰ port vĂ²ng Ä‘á»i phiáº¿u.
        app.MapGet("/api/paymentpdi", async (AppDbContext db, ITenantContext t, string? status, string? month) =>
        {
            var q = db.PmtPaymentPdis.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(status)) q = q.Where(x => x.PmtPDIStatus == status);
            if (!string.IsNullOrWhiteSpace(month)) q = q.Where(x => x.PmtMonth == month);
            var items = await q.OrderByDescending(x => x.Id).Take(500).Select(x => new {
                x.PmtPDINo, x.PmtMonth, x.CreateDTime, x.CreateBy, x.TotalAmount, x.AmountVAT, x.TotalAmountAfterVAT,
                x.LUDateTime, x.LUBy, x.PmtPDIStatus, x.Appr1DTime, x.Appr1By, x.Appr2DTime, x.Appr2By, x.CancelDTime, x.CancelBy,
                x.HTVSignStatus, x.HTVSignDTime, x.HTVSignBy, x.TCMSSignStatus, x.TCMSSignDTime, x.TCMSSignBy,
                x.FilePath, x.LogLUDateTime, x.LogLUBy,
                cars = db.PmtPaymentPdiDetails.Count(d => d.OrgId == t.OrgId && d.PmtPDINo == x.PmtPDINo) }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapGet("/api/paymentpdi/{no}", async (string no, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim().ToUpperInvariant();
            var h = await db.PmtPaymentPdis.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.PmtPDINo == no);
            if (h is null) return Results.NotFound(new { no });
            var d = await db.PmtPaymentPdiDetails.Where(x => x.OrgId == t.OrgId && x.PmtPDINo == no).Select(x => new {
                x.VIN, x.CarId, x.StoreDate, x.StorageCodeInit, x.DlvStartDate, x.DeliveryOutDate, x.ModelCode, x.SpecCode,
                x.TotalPrice, x.EngineNo, x.DlvMnNo, x.DealerCode,
                x.CostInCheck, x.CostOutCheck, x.PmtPDIStatusDtl, x.LogLUDateTime, x.LogLUBy }).ToListAsync();
            return Results.Ok(new { header = new { h.PmtPDINo, h.PmtMonth, h.CreateDTime, h.CreateBy, h.TotalAmount, h.AmountVAT,
                h.TotalAmountAfterVAT, h.LUDateTime, h.LUBy, h.PmtPDIStatus, h.Appr1DTime, h.Appr1By, h.Appr2DTime, h.Appr2By,
                h.CancelDTime, h.CancelBy, h.HTVSignStatus, h.HTVSignDTime, h.HTVSignBy, h.TCMSSignStatus, h.TCMSSignDTime,
                h.TCMSSignBy, h.FilePath, h.LogLUDateTime, h.LogLUBy }, count = d.Count, details = d });
        }).RequireAuthorization();


        app.MapPost("/api/paymentpdi", async (PmtPdiDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
            await PmtPdiCreate(db, t.OrgId, user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system", dto.PmtMonth,
                (dto.Details ?? new()).Where(x => !string.IsNullOrWhiteSpace(x.VIN)).ToList())).RequireAuthorization();


        // #385 Sá»­a phĂ­ kiá»ƒm tra tá»«ng VIN â€” port `Pmt_PaymentPDI_UpdateMulti` (TERP.BizHTC/DMS40/0.34.Contract.cs:30484; mĂ n FrmSuaThanhToanPDI).
        app.MapPost("/api/paymentpdi/{no}/update", async (string no, PdiFeePaymentEditDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
            await PmtPdiUpdate(db, t.OrgId, user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system", no, dto.Lines ?? new())).RequireAuthorization();


        app.MapDelete("/api/paymentpdi/{no}", async (string no, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim().ToUpperInvariant();
            var h = await db.PmtPaymentPdis.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.PmtPDINo == no);
            if (h is null) return Results.NotFound(new { no });
            // Pmt_PaymentPDI_Delete (30961): chá»¯ kĂ½ PDI Ä‘áº£o thá»© tá»± â€” (â€¦, PmtPDIStatus, HTVSign, TCMSSign) â€”
            // nĂªn bá»™ ("P,C","P","P") váº«n ra CĂ™NG luáº­t vá»›i há» Storage: Doc âˆˆ {P,C}, hai chá»¯ kĂ½ cĂ²n "P".
            var err = PmtGuard(h.PmtPDIStatus, h.HTVSignStatus, h.TCMSSignStatus, "P,C", "P", "P");
            if (err is not null) return Results.BadRequest(new { error = err });
            db.PmtPaymentPdiDetails.RemoveRange(await db.PmtPaymentPdiDetails.Where(x => x.OrgId == t.OrgId && x.PmtPDINo == no).ToListAsync());
            db.PmtPaymentPdis.Remove(h);
            await db.SaveChangesAsync();
            return Results.Ok(new { no, deleted = true });
        }).RequireAuthorization();


        app.MapPost("/api/paymentpdi/{no}/{action}", async (string no, string action, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user, string? filePath) =>
        {
            no = no.Trim().ToUpperInvariant();
            var h = await db.PmtPaymentPdis.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.PmtPDINo == no);
            if (h is null) return Results.NotFound(new { no });
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system"; var now = DateTime.Now;
            var dtls = await db.PmtPaymentPdiDetails.Where(x => x.OrgId == t.OrgId && x.PmtPDINo == no).ToListAsync();
            string? err;
            switch (action)
            {
                case "approve1":
                    err = PmtGuard(h.PmtPDIStatus, h.HTVSignStatus, h.TCMSSignStatus, "P", "P", "P");
                    if (err is not null) return Results.BadRequest(new { error = err });
                    h.PmtPDIStatus = "A1"; h.Appr1DTime = now; h.Appr1By = who;
                    foreach (var d in dtls) { d.PmtPDIStatusDtl = "A1"; d.LogLUDateTime = now; d.LogLUBy = who; }
                    break;
                case "approve2":
                    err = PmtGuard(h.PmtPDIStatus, h.HTVSignStatus, h.TCMSSignStatus, "A1", "P", "P");
                    if (err is not null) return Results.BadRequest(new { error = err });
                    h.PmtPDIStatus = "A2"; h.Appr2DTime = now; h.Appr2By = who;
                    foreach (var d in dtls) { d.PmtPDIStatusDtl = "A2"; d.LogLUDateTime = now; d.LogLUBy = who; }
                    break;
                case "cancel":
                    err = PmtGuard(h.PmtPDIStatus, h.HTVSignStatus, h.TCMSSignStatus, "P", "P", "P");
                    if (err is not null) return Results.BadRequest(new { error = err });
                    h.PmtPDIStatus = "C"; h.CancelDTime = now; h.CancelBy = who;
                    foreach (var d in dtls) { d.PmtPDIStatusDtl = "C"; d.LogLUDateTime = now; d.LogLUBy = who; }
                    break;
                case "sign-tcms":
                    err = PmtGuard(h.PmtPDIStatus, h.HTVSignStatus, h.TCMSSignStatus, "A2", "P", "P");
                    if (err is not null) return Results.BadRequest(new { error = err });
                    h.TCMSSignStatus = "A"; h.TCMSSignDTime = now; h.TCMSSignBy = who; h.FilePath = filePath ?? h.FilePath;
                    break;
                case "sign-htv":
                    err = PmtGuard(h.PmtPDIStatus, h.HTVSignStatus, h.TCMSSignStatus, "A2", "P", "A");
                    if (err is not null) return Results.BadRequest(new { error = err });
                    h.HTVSignStatus = "A"; h.HTVSignDTime = now; h.HTVSignBy = who; h.FilePath = filePath ?? h.FilePath;
                    h.PmtPDIStatus = "F";
                    foreach (var d in dtls) { d.PmtPDIStatusDtl = "F"; d.LogLUDateTime = now; d.LogLUBy = who; }
                    break;
                default: return Results.BadRequest(new { error = "action = approve1|approve2|cancel|sign-tcms|sign-htv" });
            }
            h.LUDateTime = now; h.LUBy = who;      // chá»‰ há» PDI cĂ³ cáº·p sá»­a gáº§n nháº¥t
            h.LogLUDateTime = now; h.LogLUBy = who;
            await db.SaveChangesAsync();
            return Results.Ok(new { h.PmtPDINo, status = h.PmtPDIStatus, h.HTVSignStatus, h.TCMSSignStatus });
        }).RequireAuthorization();


        // ---- #137: 12 nhĂ¡nh chi tiáº¿t cá»§a Ä‘á» nghá»‹ GD ngĂ¢n hĂ ng ----
        // Nguá»“n ghi Cáº¢ 14 báº£ng trong Má»˜T lá»‡nh (`RQ_BankingTransactions_SaveX_20220817`), theo kiá»ƒu náº¡p báº£ng táº¡m
        // `#input_*` rá»“i `insertâ€¦select` â€” nĂªn á»Ÿ Ä‘Ă¢y cÅ©ng lÆ°u TRá»ŒN GĂ“I: xoĂ¡ sáº¡ch 12 nhĂ¡nh cÅ© rá»“i ghi láº¡i.
        // â ï¸ Ghi nháº­n lá»—i NGUá»’N (khĂ´ng port): khá»‘i "Clear for debug" quĂªn `Drop table #input_RQ_BankingTransGrtLC`
        //    vĂ  `â€¦GrtLCDtl` â‡’ hai báº£ng táº¡m nĂ y rĂ² láº¡i trong phiĂªn; MiniHTC khĂ´ng cĂ³ báº£ng táº¡m nĂªn khĂ´ng tĂ¡i hiá»‡n.
        app.MapPost("/api/bankingtrans/{no}/detail", async (string no, RqBtDetailDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            no = no.Trim().ToUpperInvariant();
            var b = await db.BankingTranses.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.RQ_BankingTransNo == no);
            if (b is null) return Results.NotFound(new { no });
            if (b.BkTransStatus is not ("Draft" or "Rejected")) return Results.BadRequest(new { error = "Chá»‰ sá»­a chi tiáº¿t khi Ä‘á» nghá»‹ cĂ²n á»Ÿ tráº¡ng thĂ¡i nhĂ¡p/bá»‹ tá»« chá»‘i." });
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var now = DateTime.Now;

            db.RqBankingTransPmts.RemoveRange(await db.RqBankingTransPmts.Where(x => x.OrgId == t.OrgId && x.RQ_BankingTransNo == no).ToListAsync());
            db.RqBankingTransPmtDtls.RemoveRange(await db.RqBankingTransPmtDtls.Where(x => x.OrgId == t.OrgId && x.RQ_BankingTransNo == no).ToListAsync());
            db.RqBankingTransPmtLCs.RemoveRange(await db.RqBankingTransPmtLCs.Where(x => x.OrgId == t.OrgId && x.RQ_BankingTransNo == no).ToListAsync());
            db.RqBankingTransPmtLCDtls.RemoveRange(await db.RqBankingTransPmtLCDtls.Where(x => x.OrgId == t.OrgId && x.RQ_BankingTransNo == no).ToListAsync());
            db.RqBankingTransGrts.RemoveRange(await db.RqBankingTransGrts.Where(x => x.OrgId == t.OrgId && x.RQ_BankingTransNo == no).ToListAsync());
            db.RqBankingTransGrtDtls.RemoveRange(await db.RqBankingTransGrtDtls.Where(x => x.OrgId == t.OrgId && x.RQ_BankingTransNo == no).ToListAsync());
            db.RqBankingTransGrtLCs.RemoveRange(await db.RqBankingTransGrtLCs.Where(x => x.OrgId == t.OrgId && x.RQ_BankingTransNo == no).ToListAsync());
            db.RqBankingTransGrtLCDtls.RemoveRange(await db.RqBankingTransGrtLCDtls.Where(x => x.OrgId == t.OrgId && x.RQ_BankingTransNo == no).ToListAsync());
            db.RqBankingTransWrts.RemoveRange(await db.RqBankingTransWrts.Where(x => x.OrgId == t.OrgId && x.RQ_BankingTransNo == no).ToListAsync());
            db.RqBankingTransWrtDtls.RemoveRange(await db.RqBankingTransWrtDtls.Where(x => x.OrgId == t.OrgId && x.RQ_BankingTransNo == no).ToListAsync());
            db.RqBankingTransCtrs.RemoveRange(await db.RqBankingTransCtrs.Where(x => x.OrgId == t.OrgId && x.RQ_BankingTransNo == no).ToListAsync());
            db.RqBankingTransWrtCtrs.RemoveRange(await db.RqBankingTransWrtCtrs.Where(x => x.OrgId == t.OrgId && x.RQ_BankingTransNo == no).ToListAsync());

            if (dto.Pmt is { } p)
                db.RqBankingTransPmts.Add(new RqBankingTransPmt { OrgId = t.OrgId, RQ_BankingTransNo = no, BkTransType = p.BkTransType, PaymentNo = p.PaymentNo, PaymentType = p.PaymentType, DisbursementType = p.DisbursementType, TransferAmount = p.TransferAmount, LoanPeriod = p.LoanPeriod, LoanPeriodDate = p.LoanPeriodDate, TransferRemark = p.TransferRemark, InterestRate = p.InterestRate, ReceivingUnit = p.ReceivingUnit, BankAccountReceive = p.BankAccountReceive, BankNameReceive = p.BankNameReceive, ProvinceName = p.ProvinceName, Remark = p.Remark, DisbursementRequestDate = p.DisbursementRequestDate, FirstInterestPmtDate = p.FirstInterestPmtDate, CreditContractNo = p.CreditContractNo, CreditContractDate = p.CreditContractDate, Purpose = p.Purpose, InvoiceNo = p.InvoiceNo, Representative = p.Representative, FlagAuthority = p.FlagAuthority, AuthorityInfo = p.AuthorityInfo, PaymentAccount = p.PaymentAccount, PaymentBankCode = p.PaymentBankCode, LoanLimit = p.LoanLimit, AmountDisbursed = p.AmountDisbursed, LogLUDateTime = now, LogLUBy = who });
            foreach (var d in dto.PmtDtls ?? new())
                db.RqBankingTransPmtDtls.Add(new RqBankingTransPmtDtl { OrgId = t.OrgId, RQ_BankingTransNo = no, BkTransType = d.BkTransType, CarId = d.CarId, DlrCtrNo = d.DlrCtrNo, PmtPercent = d.PmtPercent, PmtAmount = d.PmtAmount, AmountActual = d.AmountActual, HTCInvoiceNo = d.HTCInvoiceNo, LogLUDateTime = now, LogLUBy = who });
            if (dto.PmtLC is { } pl)
                db.RqBankingTransPmtLCs.Add(new RqBankingTransPmtLC { OrgId = t.OrgId, RQ_BankingTransNo = no, BkTransType = pl.BkTransType, PaymentType = pl.PaymentType, DisbursementType = pl.DisbursementType, LoanPeriod = pl.LoanPeriod, LoanPeriodDate = pl.LoanPeriodDate, InterestRate = pl.InterestRate, Remark = pl.Remark, LDNo = pl.LDNo, DisbursermentDate = pl.DisbursermentDate, DisbursementAmount = pl.DisbursementAmount, LogLUDateTime = now, LogLUBy = who });
            foreach (var d in dto.PmtLCDtls ?? new())
                db.RqBankingTransPmtLCDtls.Add(new RqBankingTransPmtLCDtl { OrgId = t.OrgId, RQ_BankingTransNo = no, BkTransType = d.BkTransType, BankGuaranteeNo = d.BankGuaranteeNo, DealerCode = d.DealerCode, BankCode = d.BankCode, DateOpen = d.DateOpen, DateExpired = d.DateExpired, Amount = d.Amount, AmountPmt = d.AmountPmt, AmountDisbursement = d.AmountDisbursement, LogLUDateTime = now, LogLUBy = who });
            if (dto.Grt is { } g)
                db.RqBankingTransGrts.Add(new RqBankingTransGrt { OrgId = t.OrgId, RQ_BankingTransNo = no, BkTransType = g.BkTransType, GuaranteeType = g.GuaranteeType, TotalAmount = g.TotalAmount, DateExpiredValue = g.DateExpiredValue, GrtForm = g.GrtForm, GrtReceive = g.GrtReceive, GrtReceiveAddress = g.GrtReceiveAddress, BizResNumber = g.BizResNumber, GrtRecPerson = g.GrtRecPerson, GrtRecPosition = g.GrtRecPosition, GrtRecDepartment = g.GrtRecDepartment, GrtRecPersonAddress = g.GrtRecPersonAddress, DisbursementRequestDate = g.DisbursementRequestDate, LogLUDateTime = now, LogLUBy = who });
            foreach (var d in dto.GrtDtls ?? new())
                db.RqBankingTransGrtDtls.Add(new RqBankingTransGrtDtl { OrgId = t.OrgId, RQ_BankingTransNo = no, BkTransType = d.BkTransType, CarId = d.CarId, DlrCtrNo = d.DlrCtrNo, GrtPercent = d.GrtPercent, GrtAmount = d.GrtAmount, AmountActual = d.AmountActual, LogLUDateTime = now, LogLUBy = who });
            if (dto.GrtLC is { } gl)
                db.RqBankingTransGrtLCs.Add(new RqBankingTransGrtLC { OrgId = t.OrgId, RQ_BankingTransNo = no, BkTransType = gl.BkTransType, GrtLCType = gl.GrtLCType, TotalAmount = gl.TotalAmount, PaymentNo = gl.PaymentNo, AmountLCUT = gl.AmountLCUT, ProportionLCUT = gl.ProportionLCUT, DateTTCLCUTValue = gl.DateTTCLCUTValue, DateLCUTValue = gl.DateLCUTValue, BankCodeLCUT = gl.BankCodeLCUT, BankAccountLCUT = gl.BankAccountLCUT, AmountLCUP = gl.AmountLCUP, ProportionLCUP = gl.ProportionLCUP, DateTTCLCUPValue = gl.DateTTCLCUPValue, DateLCUPValue = gl.DateLCUPValue, DateStart = gl.DateStart, DateEnd = gl.DateEnd, ValidBank = gl.ValidBank, GrtLCReceive = gl.GrtLCReceive, GrtLCReceiveAddress = gl.GrtLCReceiveAddress, BizResNumber = gl.BizResNumber, GrtLCRecPersonAddress = gl.GrtLCRecPersonAddress, BankLCNo = gl.BankLCNo, BankTotalAmount = gl.BankTotalAmount, BankDateStart = gl.BankDateStart, BankDateEnd = gl.BankDateEnd, LogLUDateTime = now, LogLUBy = who });
            foreach (var d in dto.GrtLCDtls ?? new())
                db.RqBankingTransGrtLCDtls.Add(new RqBankingTransGrtLCDtl { OrgId = t.OrgId, RQ_BankingTransNo = no, BkTransType = d.BkTransType, CarId = d.CarId, DlrCtrNo = d.DlrCtrNo, GrtPercent = d.GrtPercent, GrtAmount = d.GrtAmount, AmountActual = d.AmountActual, LogLUDateTime = now, LogLUBy = who });
            if (dto.Wrt is { } w)
                db.RqBankingTransWrts.Add(new RqBankingTransWrt { OrgId = t.OrgId, RQ_BankingTransNo = no, BkTransType = w.BkTransType, AdditionalMarginFlag = w.AdditionalMarginFlag, AdditionalMarginAmout = w.AdditionalMarginAmout, AdditionalMarginRemark = w.AdditionalMarginRemark, CreditAmountFlag = w.CreditAmountFlag, CreditAmount = w.CreditAmount, CreditAmountRemark = w.CreditAmountRemark, OtherFlag = w.OtherFlag, OtherAmount = w.OtherAmount, OtherRemark = w.OtherRemark, AssetGrtFlag = w.AssetGrtFlag, TotalAssetAmount = w.TotalAssetAmount, TotalAssetGrtAmount = w.TotalAssetGrtAmount, LogLUDateTime = now, LogLUBy = who });
            foreach (var d in dto.WrtDtls ?? new())
                db.RqBankingTransWrtDtls.Add(new RqBankingTransWrtDtl { OrgId = t.OrgId, RQ_BankingTransNo = no, BkTransType = d.BkTransType, CarId = d.CarId, DlrCtrNo = d.DlrCtrNo, AmountActual = d.AmountActual, LogLUDateTime = now, LogLUBy = who });
            foreach (var c in dto.Ctrs ?? new())
                db.RqBankingTransCtrs.Add(new RqBankingTransCtr { OrgId = t.OrgId, RQ_BankingTransNo = no, DlrCtrNo = c.DlrCtrNo, SpecCode = c.SpecCode, ContractDate = c.ContractDate, BkTransCtrPcpNo = c.BkTransCtrPcpNo, BkTransCtrPcpDate = c.BkTransCtrPcpDate, AssemblyStatus = c.AssemblyStatus, Qty = c.Qty, UnitPrice = c.UnitPrice, Amount = c.Amount, LogLUDateTime = now, LogLUBy = who });
            foreach (var c in dto.WrtCtrs ?? new())
                db.RqBankingTransWrtCtrs.Add(new RqBankingTransWrtCtr { OrgId = t.OrgId, RQ_BankingTransNo = no, DlrCtrNo = c.DlrCtrNo, SpecCode = c.SpecCode, ContractDate = c.ContractDate, BkTransCtrPcpNo = c.BkTransCtrPcpNo, BkTransCtrPcpDate = c.BkTransCtrPcpDate, AssemblyStatus = c.AssemblyStatus, Qty = c.Qty, UnitPrice = c.UnitPrice, Amount = c.Amount, LTV = c.LTV, GrtValue = c.GrtValue, BkTransCtrDate = c.BkTransCtrDate, LogLUDateTime = now, LogLUBy = who });

            b.LogLUDateTime = now; b.LogLUBy = who;
            await db.SaveChangesAsync();
            return Results.Ok(new { no, pmtDtls = (dto.PmtDtls ?? new()).Count, grtDtls = (dto.GrtDtls ?? new()).Count, grtLCDtls = (dto.GrtLCDtls ?? new()).Count, pmtLCDtls = (dto.PmtLCDtls ?? new()).Count, wrtDtls = (dto.WrtDtls ?? new()).Count, ctrs = (dto.Ctrs ?? new()).Count, wrtCtrs = (dto.WrtCtrs ?? new()).Count });
        }).RequireAuthorization();


        app.MapGet("/api/bankingtrans/{no}/detail", async (string no, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim().ToUpperInvariant();
            var b = await db.BankingTranses.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.RQ_BankingTransNo == no);
            if (b is null) return Results.NotFound(new { no });
            return Results.Ok(new
            {
                header = new { b.RQ_BankingTransNo, b.BankCode, b.BkTransType, b.BkTransStatus, b.DealerCode, b.BizResNumber, b.CreatedBy, b.ApprovedBy, b.FinishDate, b.FinishBy, b.CancelDate, b.CancelBy, b.LogLUDateTime, b.LogLUBy },
                pmt = await db.RqBankingTransPmts.Where(x => x.OrgId == t.OrgId && x.RQ_BankingTransNo == no).Select(x => new { x.BkTransType, x.PaymentNo, x.PaymentType, x.DisbursementType, x.TransferAmount, x.LoanPeriod, x.LoanPeriodDate, x.TransferRemark, x.InterestRate, x.ReceivingUnit, x.BankAccountReceive, x.BankNameReceive, x.ProvinceName, x.Remark, x.DisbursementRequestDate, x.FirstInterestPmtDate, x.CreditContractNo, x.CreditContractDate, x.Purpose, x.InvoiceNo, x.Representative, x.FlagAuthority, x.AuthorityInfo, x.PaymentAccount, x.PaymentBankCode, x.LoanLimit, x.AmountDisbursed, x.BkTransPmtStatus }).FirstOrDefaultAsync(),
                pmtDtls = await db.RqBankingTransPmtDtls.Where(x => x.OrgId == t.OrgId && x.RQ_BankingTransNo == no).Select(x => new { x.BkTransType, x.CarId, x.DlrCtrNo, x.PmtPercent, x.PmtAmount, x.AmountActual, x.HTCInvoiceNo, x.BkTransPmtDtlStatus }).ToListAsync(),
                pmtLC = await db.RqBankingTransPmtLCs.Where(x => x.OrgId == t.OrgId && x.RQ_BankingTransNo == no).Select(x => new { x.BkTransType, x.PaymentType, x.DisbursementType, x.LoanPeriod, x.LoanPeriodDate, x.InterestRate, x.Remark, x.LDNo, x.DisbursermentDate, x.DisbursementAmount, x.BkTransPmtLCStatus }).FirstOrDefaultAsync(),
                pmtLCDtls = await db.RqBankingTransPmtLCDtls.Where(x => x.OrgId == t.OrgId && x.RQ_BankingTransNo == no).Select(x => new { x.BkTransType, x.BankGuaranteeNo, x.DealerCode, x.BankCode, x.DateOpen, x.DateExpired, x.Amount, x.AmountPmt, x.AmountDisbursement, x.BkTransPmtLCDtlStatus }).ToListAsync(),
                grt = await db.RqBankingTransGrts.Where(x => x.OrgId == t.OrgId && x.RQ_BankingTransNo == no).Select(x => new { x.BkTransType, x.GuaranteeType, x.TotalAmount, x.DateExpiredValue, x.GrtForm, x.GrtReceive, x.GrtReceiveAddress, x.BizResNumber, x.GrtRecPerson, x.GrtRecPosition, x.GrtRecDepartment, x.GrtRecPersonAddress, x.DisbursementRequestDate, x.BkTransGrtStatus }).FirstOrDefaultAsync(),
                grtDtls = await db.RqBankingTransGrtDtls.Where(x => x.OrgId == t.OrgId && x.RQ_BankingTransNo == no).Select(x => new { x.BkTransType, x.CarId, x.DlrCtrNo, x.GrtPercent, x.GrtAmount, x.AmountActual, x.BkTransGrtDtlStatus }).ToListAsync(),
                grtLC = await db.RqBankingTransGrtLCs.Where(x => x.OrgId == t.OrgId && x.RQ_BankingTransNo == no).Select(x => new { x.BkTransType, x.GrtLCType, x.TotalAmount, x.PaymentNo, x.AmountLCUT, x.ProportionLCUT, x.DateTTCLCUTValue, x.DateLCUTValue, x.BankCodeLCUT, x.BankAccountLCUT, x.AmountLCUP, x.ProportionLCUP, x.DateTTCLCUPValue, x.DateLCUPValue, x.DateStart, x.DateEnd, x.ValidBank, x.GrtLCReceive, x.GrtLCReceiveAddress, x.BizResNumber, x.GrtLCRecPersonAddress, x.BankLCNo, x.BankTotalAmount, x.BankDateStart, x.BankDateEnd, x.BkTransGrtLCStatus }).FirstOrDefaultAsync(),
                grtLCDtls = await db.RqBankingTransGrtLCDtls.Where(x => x.OrgId == t.OrgId && x.RQ_BankingTransNo == no).Select(x => new { x.BkTransType, x.CarId, x.DlrCtrNo, x.GrtPercent, x.GrtAmount, x.AmountActual, x.BkTransGrtLCDtlStatus }).ToListAsync(),
                wrt = await db.RqBankingTransWrts.Where(x => x.OrgId == t.OrgId && x.RQ_BankingTransNo == no).Select(x => new { x.BkTransType, x.AdditionalMarginFlag, x.AdditionalMarginAmout, x.AdditionalMarginRemark, x.CreditAmountFlag, x.CreditAmount, x.CreditAmountRemark, x.OtherFlag, x.OtherAmount, x.OtherRemark, x.AssetGrtFlag, x.TotalAssetAmount, x.TotalAssetGrtAmount, x.BkTransWrtStatus }).FirstOrDefaultAsync(),
                wrtDtls = await db.RqBankingTransWrtDtls.Where(x => x.OrgId == t.OrgId && x.RQ_BankingTransNo == no).Select(x => new { x.BkTransType, x.CarId, x.DlrCtrNo, x.AmountActual, x.BkTransWrtDtlStatus }).ToListAsync(),
                ctrs = await db.RqBankingTransCtrs.Where(x => x.OrgId == t.OrgId && x.RQ_BankingTransNo == no).Select(x => new { x.DlrCtrNo, x.SpecCode, x.ContractDate, x.BkTransCtrPcpNo, x.BkTransCtrPcpDate, x.AssemblyStatus, x.Qty, x.UnitPrice, x.Amount, x.BkTransCtrStatus }).ToListAsync(),
                wrtCtrs = await db.RqBankingTransWrtCtrs.Where(x => x.OrgId == t.OrgId && x.RQ_BankingTransNo == no).Select(x => new { x.DlrCtrNo, x.SpecCode, x.ContractDate, x.BkTransCtrPcpNo, x.BkTransCtrPcpDate, x.AssemblyStatus, x.Qty, x.UnitPrice, x.Amount, x.LTV, x.GrtValue, x.BkTransCtrDate, x.BkTransWrtCtrStatus }).ToListAsync()
            });
        }).RequireAuthorization();


        app.MapPost("/api/bankingtrans/{no}/send", async (string no, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim().ToUpperInvariant();
            var b = await db.BankingTranses.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.RQ_BankingTransNo == no);
            if (b is null) return Results.NotFound(new { no });
            if (b.BkTransStatus != "Draft") return Results.BadRequest(new { error = "Äá» nghá»‹ Ä‘Ă£ gá»­i." });
            b.BkTransStatus = "Sent"; b.SentAt = DateTime.Now;
            await db.SaveChangesAsync();
            return Results.Ok(new { b.RQ_BankingTransNo, status = b.BkTransStatus });
        }).RequireAuthorization();


        app.MapPost("/api/bankingtrans/{no}/{action}", async (string no, string action, AppDbContext db, ITenantContext t) =>
        {
            if (action is not ("approve" or "reject")) return Results.BadRequest(new { error = "action = approve|reject" });
            no = no.Trim().ToUpperInvariant();
            var b = await db.BankingTranses.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.RQ_BankingTransNo == no);
            if (b is null) return Results.NotFound(new { no });
            if (b.BkTransStatus != "Sent") return Results.BadRequest(new { error = "Chá»‰ duyá»‡t/tá»« chá»‘i Ä‘á» nghá»‹ Ä‘Ă£ gá»­i." });
            if (action == "approve") { b.BkTransStatus = "Approved"; b.ApprovedDate = DateTime.Now; }
            else b.BkTransStatus = "Rejected";
            await db.SaveChangesAsync();
            return Results.Ok(new { b.RQ_BankingTransNo, status = b.BkTransStatus });
        }).RequireAuthorization();


        // ===== BiĂªn báº£n giao xe (DlvMinutes â€” port 1:1 FrmDealerNewDlvMinutes/FrmHTCNewDlvMinutes, 2010.HTC/Sales/DlvMinutes) =====
        // â›” Há»¢P NHáº¤T Ná»¢ ### C0 (treo tá»« #14, xá»­ lĂ½ #60): cá»¥m `/api/dlvminutes` trÆ°á»›c Ä‘Ă¢y ghi vĂ o bá»™
        // `DlvMinutes` (báº£ng "DlvMinutesSet") RIĂNG, trong khi `/api/transpdlv` ghi vĂ o
        // `TranspDlvConfirm` + `TranspDlvConfirmCar` + `DlvMinutesCheckItem` â€” **cĂ¹ng báº£ng nguá»“n `Sto_DlvMinutes`**.
        // Há»£p nháº¥t theo kiá»ƒu Bá»” KHUYáº¾T: giá»¯ bá»™ cĂ³ 2 phĂ­a duyá»‡t F/T + checklist dáº¡ng Báº¢NG,
        // vĂ  mang TUYáº¾N váº­n chuyá»ƒn tá»« bá»™ cÅ© sang â€” nhÆ°ng Ä‘áº·t á»Ÿ **DĂ’NG XE**, Ä‘Ăºng mĂ´ hĂ¬nh nguá»“n.
        // ===== #159: DUYá»†T BIĂN Báº¢N GIAO XE â€” ghi ngÆ°á»£c NGĂ€Y XUáº¤T KHO lĂªn chá»©ng tá»« nguá»“n =====
        // Nguá»“n: `Sto_DlvMinutes_Approve_New20190416` (DataWH/Biz.HTC.WH.cs:138340, csproj 272).
        // BÆ¯á»C 3B: vĂ¹ng hĂ m md5 78160161 khá»›p 2 mĂ¡y (laptop 138340 / mĂ¡y 150 138345 â€” cÄƒn theo Má»C HĂ€M).
        // TWIN: Cáº¢ HAI WS Ä‘á»u gá»i `_New20190416` â‡’ khĂ´ng lá»‡ch.
        //
        // đŸ”´ ÄĂ¢y lĂ  side-effect mĂ  port cÅ© bá» sĂ³t TRá»ŒN Váº¸N: duyá»‡t biĂªn báº£n khĂ´ng chá»‰ Ä‘á»•i tráº¡ng thĂ¡i biĂªn báº£n,
        //    mĂ  cĂ²n ghi "ngĂ y xuáº¥t kho" NGÆ¯á»¢C lĂªn **chá»©ng tá»« nguá»“n** cá»§a tá»«ng xe. Bá»‘n nhĂ¡nh theo loáº¡i chá»©ng tá»«,
        //    má»—i nhĂ¡nh má»™t Cá»˜T KHĂC TĂN â€” chĂ­nh vĂ¬ khĂ¡c tĂªn nĂªn khi port tá»«ng mĂ n riĂªng láº» thĂ¬ khĂ´ng ai tháº¥y:
        //      Car_DeliveryOrderDetail   â†’ DeliveryOutDate    (lá»‡nh giao xe)
        //      Sto_StorageRearrangeDetailâ†’ RearrangeOutDate   (Ä‘iá»u chuyá»ƒn kho)   â€” guard: dĂ²ng Ä‘ang "A2" hoáº·c "F"
        //      Sto_CarRetrieveDetail     â†’ RetrieveOutDate    (thu há»“i xe)
        //      Sto_RearrangeCBDetail     â†’ RearCBOutDate      (Ä‘iá»u chuyá»ƒn Ä‘Ă³ng thĂ¹ng)
        //                                   â€” chá»‰ khi TypeCB â‰  ChuaDongThung; guard: dĂ²ng Ä‘ang "A" hoáº·c "F"
        // đŸ”´ Tráº¡ng thĂ¡i biĂªn báº£n: nguá»“n Ä‘áº·t `Approved` khi duyá»‡t, `Rejected` khi bá» duyá»‡t
        //    (`bFromApprove = FlagUnapprove == "0"`).
        app.MapPost("/api/dlvminutes/{no}/approve", async (string no, DlvMinutesApproveDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            no = no.Trim().ToUpperInvariant();
            var m = await db.TranspDlvConfirms.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DlvMinutesNo == no);
            if (m is null) return Results.NotFound(new { error = "ErrHTC.CommonAppData_Sto_DlvMinutesNotFound", no });
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system"; var now = DateTime.Now;
            var outDate = dto.DeliveryOutDate ?? now;
            var unapprove = (dto.FlagUnapprove ?? "0").Trim() == "1";

            // đŸ”´ #200 GUARD CĂ’N THIáº¾U â€” `// Check DlvMnNo:` (DataWH/Biz.HTC.WH.cs:138651-138675).
            //    Nguá»“n kiá»ƒm trĂªn báº£ng táº¡m: `SDMDlvMnNo is null OR SMDFDlvMnStatus not in ('P')` â‡’ nĂ©m
            //    `Sto_DlvMinutes_Approve_InvalidTransportReqStatus`. Tá»©c biĂªn báº£n pháº£i tá»“n táº¡i VĂ€ Ä‘ang á»Ÿ "P".
            //    đŸ”´ Guard nĂ y Ă¡p cho **Cáº¢ HAI** nhĂ¡nh: `strFromFlagUnapprove` chá»‰ quyáº¿t Ä‘á»‹nh ghi "A" hay "R",
            //    KHĂ”NG ná»›i guard. NghÄ©a lĂ  nhĂ¡nh false lĂ  **Tá»ª CHá»I** (P â†’ R), khĂ´ng pháº£i "bá» duyá»‡t" (A â†’ P).
            if (m.FDlvMnStatus != "P")
                return Results.BadRequest(new { error = "ErrHTC.Sto_DlvMinutes_Approve_InvalidTransportReqStatus", message = "BiĂªn báº£n bĂ n giao khĂ´ng á»Ÿ tráº¡ng thĂ¡i chá» duyá»‡t (P)", current = m.FDlvMnStatus });

            // nguá»“n: bFromApprove = (FlagUnapprove == Flag.Inactive) â‡’ Approved, ngÆ°á»£c láº¡i Rejected (Tá»ª CHá»I).
            m.FDlvMnStatus = unapprove ? "R" : "A";
            if (!unapprove) { m.FApprovedDate = now; m.FApprovedBy = who; }

            var vins = (dto.Vins ?? new()).Select(v => (v ?? "").Trim().ToUpperInvariant()).Where(v => v.Length > 0).ToList();
            if (vins.Count == 0)
                vins = await db.TranspDlvConfirmCars.Where(c => c.OrgId == t.OrgId && c.TranspDlvConfirmId == m.Id)
                    .Select(c => c.VIN).ToListAsync();   // khoĂ¡ ná»‘i lĂ  Id, khĂ´ng pháº£i sá»‘ biĂªn báº£n

            int doHit = 0, rearrHit = 0, retrHit = 0, cbHit = 0; var skipped = new List<string>();
            foreach (var vin in vins)
            {
                // (1) lá»‡nh giao xe
                foreach (var x in await db.DeliveryOrderCars.Where(x => x.OrgId == t.OrgId && x.Vin == vin).ToListAsync())
                { x.DeliveryOutDate = outDate; doHit++; }

                // (2) Ä‘iá»u chuyá»ƒn kho â€” guard tráº¡ng thĂ¡i dĂ²ng "A2"/"F" Ä‘Ăºng nhÆ° nguá»“n
                foreach (var x in await db.StorageRearrangeDetails.Where(x => x.OrgId == t.OrgId && x.VIN == vin).ToListAsync())
                {
                    if (x.RearrangeDtlStatus is not ("A2" or "F")) { skipped.Add($"{vin}: Ä‘iá»u chuyá»ƒn kho Ä‘ang \"{x.RearrangeDtlStatus}\""); continue; }
                    x.RearrangeOutDate = outDate; rearrHit++;
                }

                // (3) thu há»“i xe
                foreach (var x in await db.CarRetrieves.Where(x => x.OrgId == t.OrgId && x.Vin == vin).ToListAsync())
                { x.RetrieveOutDate = outDate; retrHit++; }

                // (4) Ä‘iá»u chuyá»ƒn Ä‘Ă³ng thĂ¹ng â€” guard tráº¡ng thĂ¡i dĂ²ng "A"/"F"
                foreach (var x in await db.StoRearCBDtls.Where(x => x.OrgId == t.OrgId && x.VIN == vin).ToListAsync())
                {
                    if (x.RearCBDtlStatus is not ("A" or "F")) { skipped.Add($"{vin}: Ä‘Ă³ng thĂ¹ng Ä‘ang \"{x.RearCBDtlStatus}\""); continue; }
                    x.RearCBOutDate = outDate; cbHit++;
                }
            }
            await db.SaveChangesAsync();
            return Results.Ok(new { dlvMinutesNo = no, status = m.FDlvMnStatus, deliveryOutDate = outDate, cars = vins.Count,
                updated = new { deliveryOrder = doHit, storageRearrange = rearrHit, carRetrieve = retrHit, rearrangeCB = cbHit },
                skipped });
        }).RequireAuthorization();


        app.MapGet("/api/dlvminutes", async (AppDbContext db, ITenantContext t, string? status, string? vin) =>
        {
            var qy = db.TranspDlvConfirms.Where(m => m.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(status)) qy = qy.Where(m => m.FDlvMnStatus == status);
            if (!string.IsNullOrWhiteSpace(vin))
            {
                var v = vin.Trim().ToUpperInvariant();
                qy = qy.Where(m => db.TranspDlvConfirmCars.Any(c => c.OrgId == t.OrgId && c.TranspDlvConfirmId == m.Id && c.VIN.Contains(v)));
            }
            var items = await qy.OrderByDescending(m => m.Id).Take(500).Select(m => new
            {
                m.DlvMinutesNo, m.TransporterCode, m.DealerCode, m.FDlvMnStatus, m.TDlvMnStatus,
                m.FApprovedDate, m.FApprovedBy, m.TApprovedDate, m.TApprovedBy, m.CreatedAt,
                m.TPlateNo, m.TDriverId, m.TDriverName, m.TGPSDvStatus, m.TRemark, m.TStatusIaKm, m.TStatusIaRemark,   // #1424 Â§12
                m.CorrectDate, m.CorrectBy, m.TFValReal, m.TPValReal, m.TFRemark, m.TFInputDate, m.TFInputBy,
                m.TFVCode, m.TFValSys, m.TPValSys, m.TPVCode, m.GPSDvNo, m.DlvEndGPSDateTime, m.DlvEndGPSBy, m.GPSDvAddress, m.GPSDvResponse, m.DlvEndDateTime, m.DlvEndBy,
                m.FGPSDvStatus, m.ExpectedDlvEndDate, m.MTFHExpectedDlvEndDate, // #Round113 Â§12
                m.DeliveryOrderNo, m.CreatedBy, // #Round122 Â§12
                m.DlvStartDate, m.DlvEndDate, m.FProvinceCode, m.TProvinceCode, m.FDistrictCode, m.TDistrictCode, // Wave 3 Â§12: Ä‘á»“ng bá»™ header cho /confirm
                cars = db.TranspDlvConfirmCars.Count(c => c.OrgId == t.OrgId && c.TranspDlvConfirmId == m.Id),
            }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapPost("/api/dlvminutes", async (DlvMinutesDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            if (string.IsNullOrWhiteSpace(dto.VIN)) return Results.BadRequest(new { error = "ErrHTC.Sto_DlvMinutesCreate_VINIsEmpty", message = "Cáº§n VIN." });
            if (string.IsNullOrWhiteSpace(dto.TransporterCode)) return Results.BadRequest(new { error = "ErrHTC.Sto_DlvMinutesCreate_TransporterCodeIsEmpty", message = "Cáº§n Ä‘Æ¡n vá»‹ váº­n táº£i." });
            var no = "DLV" + DateTime.Now.ToString("yyMMddHHmmss");
            // #327 "Get TFVCode,TFValSys" â€” Sto_DlvMinutes_Create_New20190416 (Biz.HTC.WH.cs:88380-88432): tra Mst_TranspFee
            // â‹ˆ Mst_TranspFeeVer(FlagActive='1') theo model cá»§a VIN (Car_VIN) + tá»‰nh/huyá»‡n Ä‘i-Ä‘áº¿n + nhĂ  váº­n táº£i; CHá»ˆ khi ra
            // ÄĂNG 1 dĂ²ng má»›i gĂ¡n TFVCode/TFValSys/TFValReal (= ValFee), ngÆ°á»£c láº¡i Ä‘á»ƒ NULL. Nguá»“n KHĂ”NG nháº­n TFVCode tá»« client
            // â‡’ dto.TFVCode (port cÅ© #169) bá»‹ bá» qua.
            var dlvVin = dto.VIN.Trim().ToUpperInvariant(); var trCode = dto.TransporterCode.Trim();
            var vinModel = await db.CarVinMasters.Where(v => v.OrgId == t.OrgId && v.VIN == dlvVin).Select(v => v.ModelCode).FirstOrDefaultAsync();
            var activeVers = db.TranspFeeVers.Where(v => v.OrgId == t.OrgId && v.FlagActive == "1").Select(v => v.TFVCode);
            var fees = vinModel is null ? new List<TranspFee>() : await db.TranspFees.Where(f => f.OrgId == t.OrgId
                    && f.TFVCode != null && activeVers.Contains(f.TFVCode) && f.ModelCode == vinModel
                    && f.ProvinceCodeFrom == dto.FProvinceCode && f.DistrictCodeFrom == dto.FDistrictCode
                    && f.ProvinceCodeTo == dto.TProvinceCode && f.DistrictCodeTo == dto.TDistrictCode
                    && f.TransporterCode == trCode).ToListAsync();
            var fee = fees.Count == 1 ? fees[0] : null;
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var m = new TranspDlvConfirm
            {
                OrgId = t.OrgId, DlvMinutesNo = no, TransporterCode = trCode,
                FDlvMnStatus = "P", TDlvMnStatus = "P",     // hai phĂ­a duyá»‡t Äá»˜C Láº¬P (TConst.Stage)
                // Wave 3 fix: ghi Ä‘á»“ng thá»i DlvStartDate/DlvEndDate & tá»‰nh/huyá»‡n Ä‘i-Ä‘áº¿n lĂªn HEADER Ä‘á»ƒ /confirm kiá»ƒm ngĂ y xuáº¥t kho vĂ  tĂ­nh pháº¡t
                DlvStartDate = dto.DlvStartDate, DlvEndDate = dto.DlvEndDate,
                FProvinceCode = dto.FProvinceCode, TProvinceCode = dto.TProvinceCode,
                FDistrictCode = dto.FDistrictCode, TDistrictCode = dto.TDistrictCode,
                // #169: báº£n biá»ƒu phĂ­ Ă¡p cho biĂªn báº£n â€” bÆ°á»›c xĂ¡c nháº­n Ä‘á»c láº¡i cá»™t nĂ y Ä‘á»ƒ tra ExpectedDays.
                TFVCode = fee?.TFVCode, TFValSys = fee?.ValFee, TFValReal = fee?.ValFee ?? 0m,
                FGPSDvStatus = dto.FGPSDvStatus, ExpectedDlvEndDate = dto.ExpectedDlvEndDate, MTFHExpectedDlvEndDate = dto.MTFHExpectedDlvEndDate, // #Round113 Â§12
                DeliveryOrderNo = dto.DeliveryOrderNo, CreatedBy = dto.CreatedBy ?? who // #Round122 Â§12
            };
            db.TranspDlvConfirms.Add(m); await db.SaveChangesAsync();

            // Tuyáº¿n Ä‘i theo XE (Ä‘Ăºng mĂ´ hĂ¬nh nguá»“n) vĂ  Ä‘á»“ng bá»™ cĂ¹ng header.
            db.TranspDlvConfirmCars.Add(new TranspDlvConfirmCar
            {
                OrgId = t.OrgId, TranspDlvConfirmId = m.Id, VIN = dto.VIN.Trim().ToUpperInvariant(),
                FProvinceCode = dto.FProvinceCode, TProvinceCode = dto.TProvinceCode,
                FDistrictCode = dto.FDistrictCode, TDistrictCode = dto.TDistrictCode,
                DriverCode = dto.DriverCode, DlvStartDate = dto.DlvStartDate, DlvEndDate = dto.DlvEndDate,
            });

            // Checklist: bá»™ cÅ© lÆ°u JSON, bá»™ giá»¯ lÆ°u thĂ nh Báº¢NG (DlvMinutesCheckItem) â€” ghi theo báº£ng.
            foreach (var kv in dto.Checklist ?? new Dictionary<string, bool>())
            {
                var parts = kv.Key.Split('.', 2);
                db.DlvMinutesCheckItems.Add(new DlvMinutesCheckItem
                {
                    OrgId = t.OrgId, TranspDlvConfirmId = m.Id,
                    ItemGroup = parts.Length == 2 ? parts[0] : "OS",
                    ItemCode = parts.Length == 2 ? parts[1] : kv.Key,
                    FStatus = kv.Value ? "1" : "0",
                });
            }
            await db.SaveChangesAsync();
            return Results.Ok(new { m.DlvMinutesNo, vin = dto.VIN.Trim().ToUpperInvariant(), m.DlvStartDate, m.DlvEndDate, m.FProvinceCode, m.TProvinceCode, m.FDistrictCode, m.TDistrictCode, m.TFVCode, m.TFValSys, m.TFValReal, m.FGPSDvStatus, m.ExpectedDlvEndDate, m.MTFHExpectedDlvEndDate, m.DeliveryOrderNo, m.CreatedBy });
        }).RequireAuthorization();


        app.MapGet("/api/dlvminutes/{no}", async (string no, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim().ToUpperInvariant();
            var m = await db.TranspDlvConfirms.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DlvMinutesNo.ToUpper() == no);
            if (m is null) return Results.NotFound(new { error = "ErrHTC.CommonAppData_Sto_DlvMinutesNotFound", no });
            var cars = await db.TranspDlvConfirmCars.Where(c => c.OrgId == t.OrgId && c.TranspDlvConfirmId == m.Id)
                .Select(c => new { c.VIN, c.ModelCode, c.FProvinceCode, c.TProvinceCode, c.FDistrictCode, c.TDistrictCode,
                    c.DriverCode, c.DlvStartDate, c.DlvEndDate }).ToListAsync();
            var checklist = await db.DlvMinutesCheckItems.Where(x => x.OrgId == t.OrgId && x.TranspDlvConfirmId == m.Id)
                .Select(x => new { x.ItemGroup, x.ItemCode, x.FStatus, x.TStatus }).ToListAsync();
            return Results.Ok(new { m.DlvMinutesNo, m.TransporterCode, m.DealerCode, m.CreatedAt,   // #1424 Â§12
                m.FDlvMnStatus, m.TDlvMnStatus, m.FApprovedDate, m.FApprovedBy, m.TApprovedDate, m.TApprovedBy,
                m.DlvStartDate, m.DlvEndDate, m.FProvinceCode, m.TProvinceCode, m.FDistrictCode, m.TDistrictCode,
                m.TPlateNo, m.TDriverId, m.TDriverName, m.TGPSDvStatus, m.TRemark, m.TStatusIaKm, m.TStatusIaRemark,
                m.CorrectDate, m.CorrectBy, m.TFValReal, m.TPValReal, m.TFRemark, m.TFInputDate, m.TFInputBy,
                m.TFVCode, m.TPValSys, m.TPVCode, m.GPSDvNo, m.DlvEndGPSDateTime, m.DlvEndGPSBy,
                m.GPSDvAddress, m.GPSDvResponse, m.DlvEndDateTime, m.DlvEndBy,
                m.FGPSDvStatus, m.ExpectedDlvEndDate, m.MTFHExpectedDlvEndDate, // #Round113 Â§12
                m.DeliveryOrderNo, m.CreatedBy, // #Round122 Â§12
                cars, checklist });
        }).RequireAuthorization();


        // Há»— trá»£ sá»­a biĂªn báº£n theo lĂ´ â€” khoĂ¡ lĂ  Cáº¶P (sá»‘ biĂªn báº£n, VIN): má»™t biĂªn báº£n chá»Ÿ nhiá»u xe, má»—i xe má»™t tuyáº¿n.
        // ===== #168 nháº­p phĂ­ váº­n chuyá»ƒn thá»±c táº¿ â€” `Sto_DlvMinutes_InputFee_New20190416` =====
        // Nguá»“n: `TERP.BizHTC/BizHTC.Storage.DlvMinutes.cs:8811` (csproj 120). BÆ¯á»C 3B: md5 cáº£ file `0b3b957d` KHá»P 2 mĂ¡y.
        // TWIN: WS 32-bit vĂ  64-bit gá»i **cĂ¹ng** báº£n `_New20190416` cho cáº£ cá»¥m (chá»‰ `_DeleteSupport` lĂ  64-bit-only).
        // đŸ”´ Cá» `strFlagFeeOrPer` chá»‰ nháº­n **"FEE"** hoáº·c **"PER"**, **má»—i láº§n chá»‰ nháº­p Má»˜T trong hai**:
        //    "FEE" â‡’ `TFValReal` (phĂ­ váº­n chuyá»ƒn), "PER" â‡’ `TPValReal` (pháº¡t trá»… háº¡n). Cá» khĂ¡c â‡’ `InputFee_InvalidFeeOrPer`.
        // ===== #169 Äáº I LĂ XĂC NHáº¬N nháº­n xe â€” `Sto_DlvMinutes_Confirm_New20190416` =====
        // Nguá»“n: `TERP.BizHTC/BizHTC.Storage.DlvMinutes.cs:2822` (csproj 120). BÆ¯á»C 3B: md5 cáº£ file `0b3b957d` KHá»P 2 mĂ¡y.
        // TWIN: WS 32-bit vĂ  64-bit gá»i CĂ™NG báº£n `_New20190416`.
        // ÄĂ¢y lĂ  Ä‘áº§u NHáº¬N, Ä‘á»‘i xá»©ng vá»›i `/approve` (Ä‘áº§u Gá»¬I) Ä‘Ă£ port: nĂ³ Ä‘Ă³ng trá»¥c `TDlvMnStatus`.
        //
        // đŸ”´ NÄ‚M guard, vĂ  má»™t CĂ”NG THá»¨C PHáº T â€” port cÅ© khĂ´ng cĂ³ gĂ¬:
        //   1. Váº­n táº£i táº¡i nÆ¡i nháº­n Ä‘á»§ Cáº¢ BA (`Confirm_InvalidTTVanTai`).
        //   2. `FDlvMnStatus = "A"` **vĂ ** `TDlvMnStatus = "P"` (`Confirm_InvalidStatus`) â€” Ä‘áº§u gá»­i duyá»‡t xong Ä‘áº§u nháº­n má»›i kĂ½.
        //   3. `DlvStartDate <= DlvEndDate` (`Confirm_InvalidDateEnd`).
        //   4. đŸ”´ **LUáº¬T 12 GIá»œ TRÆ¯A**:
        //        Â· báº¥m **trÆ°á»›c 12h** â‡’ Ä‘Æ°á»£c nháº­p ngĂ y nháº­n LĂ™I, nhÆ°ng náº¿u giá»¯a ngĂ y nháº­n vĂ  hĂ´m nay cĂ²n
        //          **ngĂ y LĂ€M VIá»†C** nĂ o trong `Mst_Calendar` (`CalendarType='WorkingDay'`, `StatusValue=0`)
        //          thĂ¬ cháº·n (`Confirm_HolidayNotBeSet`) â€” tá»©c chá»‰ Ä‘Æ°á»£c lĂ¹i qua chuá»—i ngĂ y NGHá»ˆ;
        //        Â· báº¥m **sau 12h** â‡’ ngĂ y nháº­n **báº¯t buá»™c = hĂ´m nay** (`Create_InvalidDlvEndDate`).
        //   5. Pháº£i cĂ³ báº£n biá»ƒu pháº¡t Ä‘ang hiá»‡u lá»±c (`Confirm_InvalidPenaltyVer`).
        // ===== #170 Sá»¬A NGĂ€Y NHáº¬N XE sau khi biĂªn báº£n Ä‘Ă£ chá»‘t â€” `Sto_DlvMinutes_UpdateDlvEndDate_New20181115` =====
        // Nguá»“n: `TERP.BizHTC/BizHTC.Storage.DlvMinutes.cs:9329` (csproj 120). BÆ¯á»C 3B: md5 cáº£ file `0b3b957d` KHá»P 2 mĂ¡y.
        // TWIN: WS 32-bit vĂ  64-bit gá»i CĂ™NG báº£n `_New20181115`.
        //
        // â ï¸ KHĂC Háº²N `/api/dlvminutes/update-dates` Ä‘Ă£ cĂ³: cĂ¡i Ä‘Ă³ sá»­a **ngĂ y XUáº¤T kho** (`DlvStartDate`) hĂ ng loáº¡t
        //    vĂ  ghi lá»‹ch sá»­; cĂ¡i nĂ y sá»­a **ngĂ y NHáº¬N xe** (`DlvEndDate`) cá»§a Má»˜T biĂªn báº£n Ä‘Ă£ chá»‘t hai Ä‘áº§u,
        //    rá»“i **lan ngÆ°á»£c** ngĂ y Ä‘Ă³ sang chá»©ng tá»« gá»‘c.
        //
        // đŸ”´ BA guard:
        //   1. `FDlvMnStatus = "A"` **vĂ ** `TDlvMnStatus = "A"` (`UpdateDlvEndDate_InvalidStatus`) â€” cáº£ hai Ä‘áº§u Ä‘Ă£ chá»‘t.
        //   2. `DlvStartDate <= DlvEndDate` (`UpdateDlvEndDate_InvalidDateEnd`).
        //   3. NgĂ y nháº­n **khĂ´ng Ä‘Æ°á»£c rá»—ng** (`UpdateDlvEndDate_DateEndIsNotNull`).
        //   4. Pháº£i join Ä‘Æ°á»£c dĂ²ng YCVT `Sto_TranspReqDtl` vá»›i `TranspReqDtlStatus âˆˆ {"A","F"}` (`Approve_JoinTransReq`).
        //
        // đŸ”´ LAN NGÆ¯á»¢C theo `TranspReqType` cá»§a DĂ’NG YCVT (`TConst.Sto_TranspReqType`) â€” bá»‘n nhĂ¡nh LOáº I TRá»ª nhau:
        //   Â· "CARTRANSPORT"     â†’ `Car_DeliveryOrderDetail`: `DeliveryEndDate`, `ConfirmStatus = "F"`, `ConfirmDate`/`ConfirmBy`
        //                          **vĂ ** `DLS_DealDetail`: `DeliveryDate`, `DeliveryStatus = "A"`, `ConfirmDate`/`ConfirmBy`
        //   Â· "STORAGEREARRANGE" â†’ `Sto_StorageRearrangeDetail`: `RearrangeEndDate`, `ConfirmDate`/`ConfirmBy`
        //   Â· "CARRETRIEVE"      â†’ `Sto_CarRetrieveDetail`: `RetrieveEndDate`
        //   Â· "STORAGEREARRCB"   â†’ `Sto_RearrangeCBDetail`: `RearCBEndDate`, `ConfirmDate`/`ConfirmBy`
        app.MapPost("/api/dlvminutes/{no}/update-enddate", async (string no, DlvUpdEndDateDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            no = no.Trim().ToUpperInvariant();
            var m = await db.TranspDlvConfirms.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DlvMinutesNo.ToUpper() == no);
            if (m is null) return Results.NotFound(new { error = "ErrHTC.CommonAppData_Sto_DlvMinutesNotFound", no });
            if (m.FDlvMnStatus != "A" || m.TDlvMnStatus != "A")
                return Results.BadRequest(new { error = "ErrHTC.Sto_DlvMinutes_UpdateEndDate_InvalidStatus", message = $"Chá»‰ sá»­a ngĂ y nháº­n khi Cáº¢ HAI Ä‘áº§u Ä‘Ă£ duyá»‡t (Ä‘ang lĂ  F='{m.FDlvMnStatus}', T='{m.TDlvMnStatus}')." });
            if (dto.DlvEndDate is null) return Results.BadRequest(new { error = "ErrHTC.Sto_DlvMinutes_UpdateEndDate_EndDateIsEmpty", message = "NgĂ y nháº­n xe khĂ´ng Ä‘Æ°á»£c Ä‘á»ƒ trá»‘ng." });
            var endDate = dto.DlvEndDate.Value;
            if (m.DlvStartDate is not null && m.DlvStartDate.Value > endDate)
                return Results.BadRequest(new { error = "ErrHTC.Sto_DlvMinutes_UpdateEndDate_InvalidDate_LessThanStartDate", message = $"NgĂ y nháº­n xe ({endDate:yyyy-MM-dd}) khĂ´ng Ä‘Æ°á»£c trÆ°á»›c ngĂ y xuáº¥t kho ({m.DlvStartDate:yyyy-MM-dd})." });

            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var now = DateTime.Now;

            var vins = await db.TranspDlvConfirmCars.Where(c => c.OrgId == t.OrgId && c.TranspDlvConfirmId == m.Id)
                .Select(c => c.VIN).ToListAsync();
            if (vins.Count == 0) return Results.BadRequest(new { error = "ErrHTC.Sto_DlvMinutes_UpdateEndDate_CarListIsEmpty", message = "BiĂªn báº£n khĂ´ng cĂ³ xe nĂ o." });

            m.DlvEndDate = endDate;
            int doHit = 0, rearrHit = 0, retrHit = 0, cbHit = 0;
            var skipped = new List<string>();

            foreach (var vin in vins)
            {
                // DĂ²ng YCVT quyáº¿t Ä‘á»‹nh lan sang chá»©ng tá»« NĂ€O â€” guard `TranspReqDtlStatus âˆˆ {"A","F"}`.
                var dtl = await db.RetrieveReqCars.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Vin == vin
                    && (x.TranspReqDtlStatus == "A" || x.TranspReqDtlStatus == "F"));
                if (dtl is null) { skipped.Add($"{vin}: khĂ´ng cĂ³ dĂ²ng yĂªu cáº§u váº­n chuyá»ƒn á»Ÿ tráº¡ng thĂ¡i A/F"); continue; }
                var reqType = (dtl.TranspReqType ?? "").Trim().ToUpperInvariant();

                if (reqType == "CARTRANSPORT")
                {
                    foreach (var x in await db.DeliveryOrderCars.Where(x => x.OrgId == t.OrgId && x.Vin == vin).ToListAsync())
                    {
                        x.DeliveryEndDate = endDate;
                        x.ConfirmStatus = "F";                       // nguá»“n: TConst.Stage.Finished
                        x.ConfirmDate = now; x.ConfirmBy = who;
                        x.LogLUDateTime = now; x.LogLUBy = who;
                        doHit++;
                    }
                    // ÄĂƒ TRáº¢ Ná»¢ 1:1 theo BizHTC.Storage.DlvMinutes.cs:9562-9645 (Sto_DlvMinutes_UpdateDlvEndDate_New20181115):
                    // NhĂ¡nh CARTRANSPORT cáº­p nháº­t DLS_DealDetail (DealerDealDetail) cho xe tÆ°Æ¡ng á»©ng.
                    foreach (var dealDtl in await db.DealerDealDetails.Where(x => x.OrgId == t.OrgId && (x.CarId == vin || x.VIN == vin)).ToListAsync())
                    {
                        dealDtl.DeliveryDate = endDate;
                        dealDtl.DeliveryStatus = "A";                    // nguá»“n: TConst.Stage.Approved
                        dealDtl.ConfirmDate = now;
                        dealDtl.ConfirmBy = who;
                        dealDtl.LogLUDateTime = now;
                        dealDtl.LogLUBy = who;
                    }
                }
                else if (reqType == "STORAGEREARRANGE")
                {
                    foreach (var x in await db.StorageRearrangeDetails.Where(x => x.OrgId == t.OrgId && x.VIN == vin).ToListAsync())
                    {
                        x.RearrangeEndDate = endDate; x.ConfirmDate = now; x.ConfirmBy = who; rearrHit++;
                    }
                }
                else if (reqType == "CARRETRIEVE")
                {
                    foreach (var x in await db.CarRetrieves.Where(x => x.OrgId == t.OrgId && x.Vin == vin).ToListAsync())
                    {
                        x.RetrieveEndDate = endDate;
                        // đŸ”´ Lá»†CH CĂ“ CHá»¦ ÄĂCH: nguá»“n gĂ¡n `LogLUDateTime = LogLUBy = objDlvEndDate` cho nhĂ¡nh nĂ y â€”
                        //    tá»©c nhĂ©t NGĂ€Y vĂ o cá»™t NGÆ¯á»œI. ÄĂ¢y lĂ  lá»—i copy-paste hiá»ƒn nhiĂªn cá»§a nguá»“n (ba nhĂ¡nh kia
                        //    Ä‘á»u gĂ¡n Ä‘Ăºng `DateTime.Now` / `strPartnerUserCode`), khĂ´ng pháº£i luáº­t nghiá»‡p vá»¥ â‡’ ghi Ä‘Ăºng.
                        x.LogLUDateTime = now; x.LogLUBy = who;
                        retrHit++;
                    }
                }
                else if (reqType == "STORAGEREARRCB")
                {
                    foreach (var x in await db.StoRearCBDtls.Where(x => x.OrgId == t.OrgId && x.VIN == vin).ToListAsync())
                    {
                        x.RearCBEndDate = endDate; x.ConfirmDate = now; x.ConfirmBy = who; cbHit++;
                    }
                }
                else skipped.Add($"{vin}: loáº¡i yĂªu cáº§u váº­n chuyá»ƒn \"{reqType}\" khĂ´ng thuá»™c bá»‘n loáº¡i nguá»“n xá»­ lĂ½");
            }

            m.LogLUDateTime = now; m.LogLUBy = who;
            await db.SaveChangesAsync();
            return Results.Ok(new { m.DlvMinutesNo, m.DlvEndDate, cars = vins.Count,
                updated = new { deliveryOrder = doHit, storageRearrange = rearrHit, carRetrieve = retrHit, rearrangeCB = cbHit },
                skipped });
        }).RequireAuthorization();


        app.MapPost("/api/dlvminutes/{no}/confirm", async (string no, DlvConfirmDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            no = no.Trim().ToUpperInvariant();
            var m = await db.TranspDlvConfirms.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DlvMinutesNo.ToUpper() == no);
            if (m is null) return Results.NotFound(new { no });

            var plate = (dto.TPlateNo ?? "").Trim(); var drvId = (dto.TDriverId ?? "").Trim(); var drvNm = (dto.TDriverName ?? "").Trim();
            if (plate.Length == 0 || drvId.Length == 0 || drvNm.Length == 0)
                return Results.BadRequest(new { error = "Thiáº¿u thĂ´ng tin váº­n táº£i táº¡i nÆ¡i nháº­n (biá»ƒn sá»‘ / CMND lĂ¡i xe / tĂªn lĂ¡i xe)." });
            if (m.FDlvMnStatus != "A" || m.TDlvMnStatus != "P")
                return Results.BadRequest(new { error = $"Tráº¡ng thĂ¡i khĂ´ng cho xĂ¡c nháº­n (Ä‘áº§u gá»­i='{m.FDlvMnStatus}', Ä‘áº§u nháº­n='{m.TDlvMnStatus}'): Ä‘áº§u gá»­i pháº£i Ä‘Ă£ duyá»‡t (A) vĂ  Ä‘áº§u nháº­n cĂ²n chá» (P)." });
            if (dto.DlvEndDate is null) return Results.BadRequest(new { error = "ChÆ°a nháº­p ngĂ y nháº­n xe." });
            var endDate = dto.DlvEndDate.Value;
            if (m.DlvStartDate is not null && m.DlvStartDate.Value > endDate)
                return Results.BadRequest(new { error = $"NgĂ y nháº­n xe ({endDate:yyyy-MM-dd}) khĂ´ng Ä‘Æ°á»£c trÆ°á»›c ngĂ y xuáº¥t kho ({m.DlvStartDate:yyyy-MM-dd})." });

            var now = DateTime.Now;
            var noon = now.Date.AddHours(12);
            if (now <= noon)
            {
                // TrÆ°á»›c 12h: chá»‰ Ä‘Æ°á»£c lĂ¹i ngĂ y nháº­n qua chuá»—i ngĂ y NGHá»ˆ â€” cĂ²n ngĂ y lĂ m viá»‡c xen giá»¯a lĂ  cháº·n.
                var hasWorkingDay = await db.MstCalendars.AnyAsync(c => c.OrgId == t.OrgId
                    && c.CalendarType == "WorkingDay" && c.StatusValue == "0"
                    && c.Date > endDate.Date && c.Date < now.Date);
                if (hasWorkingDay)
                    return Results.BadRequest(new { error = $"Giá»¯a ngĂ y nháº­n ({endDate:yyyy-MM-dd}) vĂ  hĂ´m nay cĂ²n ngĂ y lĂ m viá»‡c â€” khĂ´ng lĂ¹i ngĂ y nháº­n Ä‘Æ°á»£c." });
            }
            else if (endDate.Date != now.Date)
                return Results.BadRequest(new { error = $"Sau 12h trÆ°a chá»‰ Ä‘Æ°á»£c nháº­p ngĂ y nháº­n lĂ  hĂ´m nay ({now:yyyy-MM-dd})." });

            // Báº£n biá»ƒu PHáº T Ä‘ang hiá»‡u lá»±c (nguá»“n: `Mst_TranspPenaltyVer` top 1 theo `FlagActive='1'`).
            var pen = await db.TranspFees.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.FlagPenaltyVer == "1");
            if (pen is null) return Results.BadRequest(new { error = "ChÆ°a thiáº¿t láº­p báº£n biá»ƒu pháº¡t trá»… háº¡n Ä‘ang hiá»‡u lá»±c." });

            // Biá»ƒu phĂ­ cá»§a ÄĂNG tuyáº¿n (tá»‰nh/huyá»‡n Ä‘iâ€“Ä‘áº¿n + nhĂ  váº­n chuyá»ƒn + model xe suy tá»« VIN) â‡’ sá»‘ ngĂ y Äá»NH Má»¨C.
            var firstVin = await db.TranspDlvConfirmCars.Where(c => c.OrgId == t.OrgId && c.TranspDlvConfirmId == m.Id)
                .Select(c => c.VIN).FirstOrDefaultAsync();
            string? modelCode = firstVin is null ? null
                : await db.CarVinMasters.Where(v => v.OrgId == t.OrgId && v.VIN == firstVin).Select(v => v.ModelCode).FirstOrDefaultAsync();
            var fee = modelCode is null ? null : await db.TranspFees.FirstOrDefaultAsync(f => f.OrgId == t.OrgId
                && f.TFVCode == m.TFVCode && f.ProvinceCodeFrom == m.FProvinceCode && f.ProvinceCodeTo == m.TProvinceCode
                && f.DistrictCodeFrom == m.FDistrictCode && f.DistrictCodeTo == m.TDistrictCode
                && f.TransporterCode == m.TransporterCode && f.ModelCode == modelCode);

            // đŸ”´ KhĂ´ng cĂ³ biá»ƒu phĂ­ khá»›p â‡’ nguá»“n KHĂ”NG nĂ©m lá»—i (throw bá»‹ comment) vĂ  nhĂ¡nh tĂ­nh pháº¡t náº±m trong `else`
            //    â‡’ káº¿t quáº£ lĂ  KHĂ”NG PHáº T. Giá»¯ Ä‘Ăºng, khĂ´ng "tiá»‡n tay" pháº¡t tá»« ngĂ y 0.
            decimal penalty = 0m;
            int lateDays = 0;
            if (fee is not null && m.DlvStartDate is not null)
            {
                var span = (endDate.Date - m.DlvStartDate.Value.Date).Days;
                lateDays = span - fee.ExpectedDays;
                // Báº­c thang GIáº¢M Dáº¦N: ngĂ y trá»… Ä‘áº§u chá»‹u ValBased + (nâˆ’1)Â·ValEx, ngĂ y trá»… cuá»‘i chá»‰ ValBased.
                for (int i = lateDays; i > 0; i--) penalty += pen.ValBased + (i - 1) * pen.ValEx;
                if (lateDays < 0) lateDays = 0;
            }

            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            m.TDlvMnStatus = "A";
            // â ï¸ Nguá»“n ghi `TApprovedDate` báº±ng **"yyyy-MM-dd"** (chá»‰ NGĂ€Y, comment 20140106) â€” khĂ´ng pháº£i cáº£ giá».
            m.TApprovedDate = now.Date; m.TApprovedBy = who;
            m.DlvEndDate = endDate;
            m.DlvEndDateTime = now; m.DlvEndBy = who;     // má»‘c báº¥m "LÆ°u", khĂ¡c ngĂ y nháº­n xe
            m.TPValSys = penalty; m.TPValReal = penalty;  // nguá»“n gĂ¡n TPValReal = TPValSys ngay táº¡i Ä‘Ă¢y
            m.TPVCode = pen.TPVCode;
            m.TPlateNo = plate; m.TDriverId = drvId; m.TDriverName = drvNm;
            m.TGPSDvStatus = dto.TGPSDvStatus; m.TRemark = dto.TRemark; m.TStatusIaRemark = dto.TStatusIaRemark;
            if (dto.TStatusIaKm is not null) m.TStatusIaKm = dto.TStatusIaKm;
            // GPS: nguá»“n tra `Sto_StoBalanceGPS` theo VIN rá»“i gá»i Veloca (3 láº§n, nuá»‘t má»i lá»—i) Ä‘á»ƒ láº¥y Ä‘á»‹a chá»‰.
            // â ï¸ Ná»¢: MiniHTC chÆ°a cĂ³ `Sto_StoBalanceGPS` láº«n táº§ng gá»i Veloca â‡’ nháº­n sáºµn tá»« client, KHĂ”NG bá»‹a.
            m.GPSDvNo = dto.GPSDvNo; m.GPSDvAddress = dto.GPSDvAddress; m.GPSDvResponse = dto.GPSDvResponse;
            if (!string.IsNullOrWhiteSpace(dto.GPSDvNo)) { m.DlvEndGPSDateTime = now; m.DlvEndGPSBy = who; }

            int items = 0;
            foreach (var it in dto.Items ?? new())
            {
                var row = await db.DlvMinutesCheckItems.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.TranspDlvConfirmId == m.Id && x.ItemCode == it.ItemCode);
                if (row is null) return Results.BadRequest(new { error = $"Danh má»¥c '{it.ItemCode}' khĂ´ng thuá»™c biĂªn báº£n {no}." });
                row.TStatus = it.TStatus; items++;
            }

            // đŸ”´ Lá»CH Sá»¬ LÆ¯U KHO (`Sto_StorageTransaction`, RefType=BBGN) â€” khá»‘i do báº£n `.Release.2025` thĂªm vĂ o
            // Cáº¢ HAI hĂ m Confirm (thÆ°á»ng + sysadmin, round <37 chÆ°a port). Nguá»“n:
            // `BizHTC.Storage.DlvMinutes.cs:4658-4713` â€” ghi 1 dĂ²ng/VIN: StorageCode=TStorageCode (kho Ä‘áº¿n cá»§a
            // biĂªn báº£n), DTimeFrom=DlvEndDate. Guard trĂ¹ng (VIN,RefNo) cá»§a nguá»“n (`Sto_StorageTransaction_Check`
            // Inactive) THROW, nhÆ°ng Ä‘Ă¢y lĂ  lá»‡nh tá»± Ä‘á»™ng 1-láº§n/biĂªn báº£n (khĂ´ng thá»ƒ xáº£y ra á»Ÿ luá»“ng bĂ¬nh thÆ°á»ng do
            // trá»¥c tráº¡ng thĂ¡i Pâ†’A chá»‰ cho xĂ¡c nháº­n má»™t láº§n) â‡’ bá» qua an toĂ n thay vĂ¬ cháº·n nghiá»‡p vá»¥ chĂ­nh.
            var storageCodeHis = (m.TStorageCode ?? "").Trim();
            int storageHisAdded = 0;
            if (storageCodeHis.Length > 0)
            {
                var vinsForHis = await db.TranspDlvConfirmCars.Where(c => c.OrgId == t.OrgId && c.TranspDlvConfirmId == m.Id)
                    .Select(c => c.VIN).ToListAsync();
                var day = endDate.Date;
                foreach (var vinHis in vinsForHis)
                {
                    var dupHis = await db.StorageTransactions.AnyAsync(x => x.OrgId == t.OrgId && x.Vin == vinHis && x.RefNo == m.DlvMinutesNo);
                    if (dupHis) continue;
                    var inDayHis = await db.StorageTransactions.AnyAsync(x => x.OrgId == t.OrgId && x.Vin == vinHis
                        && x.StorageCodeTo == storageCodeHis && x.DTimeTo != null && x.DTimeTo.Value.Date == day);
                    db.StorageTransactions.Add(new StorageTransaction
                    {
                        OrgId = t.OrgId, Vin = vinHis, RefNo = m.DlvMinutesNo, RefType = "BBGN",
                        StorageCode = storageCodeHis, StorageCodeTo = null, DTimeFrom = endDate, DTimeTo = null,
                        FlagInDay = inDayHis ? "1" : "0", Remark = null, CreatedBy = who,
                    });
                    storageHisAdded++;
                }
            }

            await db.SaveChangesAsync();
            return Results.Ok(new { m.DlvMinutesNo, m.TDlvMnStatus, m.TApprovedDate, m.TApprovedBy, m.DlvEndDate,
                m.DlvEndDateTime, m.DlvEndBy, m.TPValSys, m.TPValReal, m.TPVCode, expectedDays = fee?.ExpectedDays,
                lateDays, m.GPSDvNo, m.GPSDvAddress, itemsUpdated = items, storageHisAdded });
        }).RequireAuthorization();


        app.MapPost("/api/dlvminutes/{no}/inputfee", async (string no, DlvInputFeeDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            no = no.Trim().ToUpperInvariant();
            var m = await db.TranspDlvConfirms.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DlvMinutesNo.ToUpper() == no);
            if (m is null) return Results.NotFound(new { no });
            var flag = (dto.FlagFeeOrPer ?? "").Trim().ToUpperInvariant();
            if (flag is not ("FEE" or "PER")) return Results.BadRequest(new { error = "Cá» nháº­p phĂ­ chá»‰ nháº­n FEE hoáº·c PER." });
            if (dto.Value is null || dto.Value < 0)
                return Results.BadRequest(new { error = flag == "FEE" ? "PhĂ­ váº­n chuyá»ƒn thá»±c táº¿ khĂ´ng há»£p lá»‡." : "Tiá»n pháº¡t trá»… háº¡n khĂ´ng há»£p lá»‡." });
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            if (flag == "FEE") m.TFValReal = dto.Value.Value; else m.TPValReal = dto.Value.Value;
            m.TFRemark = dto.TFRemark; m.TFInputDate = DateTime.Now; m.TFInputBy = who;
            await db.SaveChangesAsync();
            return Results.Ok(new { m.DlvMinutesNo, flag, m.TFValReal, m.TPValReal, m.TFRemark, m.TFInputDate, m.TFInputBy });
        }).RequireAuthorization();


        // ===== #168 ÄĂNH CHĂNH biĂªn báº£n giao xe â€” `Sto_DlvMinutes_Correct_New20190416` (4915) =====
        // đŸ”´ Bá»N guard, port cÅ© khĂ´ng cĂ³ cĂ¡i nĂ o:
        //   1. `TApprovedDate` pháº£i CĂ“ (`Correct_TApprovedDateNotFound`) â€” chÆ°a Ä‘Æ°á»£c Ä‘áº¡i lĂ½ xĂ¡c nháº­n thĂ¬ khĂ´ng Ä‘Ă­nh chĂ­nh.
        //   2. Váº­n táº£i **táº¡i nÆ¡i nháº­n** Ä‘á»§ Cáº¢ BA: biá»ƒn sá»‘ Â· CMND lĂ¡i xe Â· tĂªn lĂ¡i xe (`Correct_InvalidTTVanTai`).
        //   3. **Cáº¢ HAI** trá»¥c `FDlvMnStatus` **vĂ ** `TDlvMnStatus` pháº£i `TConst.Stage.Approved` (`Correct_InvalidStatus`).
        //   4. đŸ”´ **Háº¡n 2 NGĂ€Y** ká»ƒ tá»« `TApprovedDate` (`new TimeSpan(2,0,0,0)`; vÆ°á»£t â‡’ `Correct_OverTime`).
        // Ghi `CorrectDate`/`CorrectBy` + Ä‘Ă¨ láº¡i danh má»¥c tĂ¬nh tráº¡ng xe (báº£ng con `DlvMinutesCheckItems`, cá»™t `TStatus`)
        // vĂ  thĂ´ng tin váº­n táº£i nÆ¡i nháº­n. Nguá»“n lÆ°u danh má»¥c thĂ nh 36 cá»™t pháº³ng `TStatus_OS_*`/`_IS_*`/`_SP_*`/`_DA_*`;
        // MiniHTC Ä‘Ă£ TĂCH thĂ nh báº£ng con â€” Ă¡nh xáº¡ 1:1 theo `ItemCode`.
        // ===== #171 XĂC NHáº¬N QUYá»€N QUáº¢N TRá» â€” `Sto_DlvMinutes_Confirm_sysadmin_New20190416` =====
        // Nguá»“n: `TERP.BizHTC/BizHTC.Storage.DlvMinutes.cs:6701` (csproj 120). BÆ¯á»C 3B: md5 cáº£ file `0b3b957d` KHá»P 2 mĂ¡y.
        // đŸ”´ ÄĂ¢y lĂ  báº£n SONG SONG cá»§a `_Confirm` (#169), khĂ¡c ÄĂNG Má»˜T Ä‘iá»ƒm: **toĂ n bá»™ khá»‘i LUáº¬T 12 GIá»œ TRÆ¯A
        //    bá»‹ comment** (nguá»“n 6957-6990) â‡’ quáº£n trá»‹ viĂªn nháº­p Ä‘Æ°á»£c ngĂ y nháº­n Báº¤T Ká»² trong quĂ¡ khá»©,
        //    khĂ´ng bá»‹ cháº·n bá»Ÿi "chá»‰ lĂ¹i qua ngĂ y nghá»‰" hay "sau 12h pháº£i lĂ  hĂ´m nay".
        //    Ba guard cĂ²n láº¡i vĂ  CĂ”NG THá»¨C PHáº T thĂ¬ **giá»¯ nguyĂªn** â€” bá»™ mĂ£ lá»—i cÅ©ng Ä‘á»•i thĂ nh `*_sysadmin`.
        // â ï¸ VĂ¬ bá» chá»‘t thá»i gian nĂªn Ä‘Ă¢y lĂ  endpoint Ä‘áº·c quyá»n: Ä‘áº·t route riĂªng Ä‘á»ƒ khĂ´ng láº«n vá»›i `/confirm`.
        app.MapPost("/api/dlvminutes/{no}/confirm-sysadmin", async (string no, DlvConfirmDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            no = no.Trim().ToUpperInvariant();
            var m = await db.TranspDlvConfirms.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DlvMinutesNo.ToUpper() == no);
            if (m is null) return Results.NotFound(new { no });

            var plate = (dto.TPlateNo ?? "").Trim(); var drvId = (dto.TDriverId ?? "").Trim(); var drvNm = (dto.TDriverName ?? "").Trim();
            if (plate.Length == 0 || drvId.Length == 0 || drvNm.Length == 0)
                return Results.BadRequest(new { error = "Thiáº¿u thĂ´ng tin váº­n táº£i táº¡i nÆ¡i nháº­n (biá»ƒn sá»‘ / CMND lĂ¡i xe / tĂªn lĂ¡i xe)." });
            if (m.FDlvMnStatus != "A" || m.TDlvMnStatus != "P")
                return Results.BadRequest(new { error = $"Tráº¡ng thĂ¡i khĂ´ng cho xĂ¡c nháº­n (Ä‘áº§u gá»­i='{m.FDlvMnStatus}', Ä‘áº§u nháº­n='{m.TDlvMnStatus}')." });
            if (dto.DlvEndDate is null) return Results.BadRequest(new { error = "ChÆ°a nháº­p ngĂ y nháº­n xe." });
            var endDate = dto.DlvEndDate.Value;
            if (m.DlvStartDate is not null && m.DlvStartDate.Value > endDate)
                return Results.BadRequest(new { error = $"NgĂ y nháº­n xe ({endDate:yyyy-MM-dd}) khĂ´ng Ä‘Æ°á»£c trÆ°á»›c ngĂ y xuáº¥t kho ({m.DlvStartDate:yyyy-MM-dd})." });

            // đŸ”´ KHĂ”NG cĂ³ luáº­t 12h á»Ÿ Ä‘Ă¢y â€” Ä‘Ăºng nguá»“n. ÄĂ¢y lĂ  Ä‘iá»ƒm KHĂC DUY NHáº¤T so vá»›i `/confirm`.

            var pen = await db.TranspFees.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.FlagPenaltyVer == "1");
            if (pen is null) return Results.BadRequest(new { error = "ChÆ°a thiáº¿t láº­p báº£n biá»ƒu pháº¡t trá»… háº¡n Ä‘ang hiá»‡u lá»±c." });

            var firstVin = await db.TranspDlvConfirmCars.Where(c => c.OrgId == t.OrgId && c.TranspDlvConfirmId == m.Id)
                .Select(c => c.VIN).FirstOrDefaultAsync();
            string? modelCode = firstVin is null ? null
                : await db.CarVinMasters.Where(v => v.OrgId == t.OrgId && v.VIN == firstVin).Select(v => v.ModelCode).FirstOrDefaultAsync();
            var fee = modelCode is null ? null : await db.TranspFees.FirstOrDefaultAsync(f => f.OrgId == t.OrgId
                && f.TFVCode == m.TFVCode && f.ProvinceCodeFrom == m.FProvinceCode && f.ProvinceCodeTo == m.TProvinceCode
                && f.DistrictCodeFrom == m.FDistrictCode && f.DistrictCodeTo == m.TDistrictCode
                && f.TransporterCode == m.TransporterCode && f.ModelCode == modelCode);

            decimal penalty = 0m;
            int lateDays = 0;
            if (fee is not null && m.DlvStartDate is not null)
            {
                var span = (endDate.Date - m.DlvStartDate.Value.Date).Days;
                lateDays = span - fee.ExpectedDays;
                for (int i = lateDays; i > 0; i--) penalty += pen.ValBased + (i - 1) * pen.ValEx;
                if (lateDays < 0) lateDays = 0;
            }

            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var now = DateTime.Now;
            m.TDlvMnStatus = "A";
            m.TApprovedDate = now.Date; m.TApprovedBy = who;
            m.DlvEndDate = endDate;
            m.DlvEndDateTime = now; m.DlvEndBy = who;
            m.TPValSys = penalty; m.TPValReal = penalty;
            m.TPVCode = pen.TPVCode;
            m.TPlateNo = plate; m.TDriverId = drvId; m.TDriverName = drvNm;
            m.TGPSDvStatus = dto.TGPSDvStatus; m.TRemark = dto.TRemark; m.TStatusIaRemark = dto.TStatusIaRemark;
            if (dto.TStatusIaKm is not null) m.TStatusIaKm = dto.TStatusIaKm;
            m.GPSDvNo = dto.GPSDvNo; m.GPSDvAddress = dto.GPSDvAddress; m.GPSDvResponse = dto.GPSDvResponse;
            if (!string.IsNullOrWhiteSpace(dto.GPSDvNo)) { m.DlvEndGPSDateTime = now; m.DlvEndGPSBy = who; }
            m.LogLUDateTime = now; m.LogLUBy = who;

            int items = 0;
            foreach (var it in dto.Items ?? new())
            {
                var row = await db.DlvMinutesCheckItems.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.TranspDlvConfirmId == m.Id && x.ItemCode == it.ItemCode);
                if (row is null) return Results.BadRequest(new { error = $"Danh má»¥c '{it.ItemCode}' khĂ´ng thuá»™c biĂªn báº£n {no}." });
                row.TStatus = it.TStatus; items++;
            }

            // đŸ”´ Lá»CH Sá»¬ LÆ¯U KHO (`Sto_StorageTransaction`, RefType=BBGN) â€” xem chĂº thĂ­ch Ä‘áº§y Ä‘á»§ á»Ÿ `/confirm` (#169);
            // báº£n `.Release.2025` chĂ¨n khá»‘i NĂ€Y giá»‘ng nhau vĂ o cáº£ hai hĂ m Confirm.
            var storageCodeHis = (m.TStorageCode ?? "").Trim();
            int storageHisAdded = 0;
            if (storageCodeHis.Length > 0)
            {
                var vinsForHis = await db.TranspDlvConfirmCars.Where(c => c.OrgId == t.OrgId && c.TranspDlvConfirmId == m.Id)
                    .Select(c => c.VIN).ToListAsync();
                var day = endDate.Date;
                foreach (var vinHis in vinsForHis)
                {
                    var dupHis = await db.StorageTransactions.AnyAsync(x => x.OrgId == t.OrgId && x.Vin == vinHis && x.RefNo == m.DlvMinutesNo);
                    if (dupHis) continue;
                    var inDayHis = await db.StorageTransactions.AnyAsync(x => x.OrgId == t.OrgId && x.Vin == vinHis
                        && x.StorageCodeTo == storageCodeHis && x.DTimeTo != null && x.DTimeTo.Value.Date == day);
                    db.StorageTransactions.Add(new StorageTransaction
                    {
                        OrgId = t.OrgId, Vin = vinHis, RefNo = m.DlvMinutesNo, RefType = "BBGN",
                        StorageCode = storageCodeHis, StorageCodeTo = null, DTimeFrom = endDate, DTimeTo = null,
                        FlagInDay = inDayHis ? "1" : "0", Remark = null, CreatedBy = who,
                    });
                    storageHisAdded++;
                }
            }

            await db.SaveChangesAsync();
            return Results.Ok(new { m.DlvMinutesNo, m.TDlvMnStatus, m.TApprovedDate, m.TApprovedBy, m.DlvEndDate,
                m.DlvEndDateTime, m.DlvEndBy, m.TPValSys, m.TPValReal, m.TPVCode, expectedDays = fee?.ExpectedDays,
                lateDays, m.GPSDvNo, m.GPSDvAddress, itemsUpdated = items, sysadmin = true, storageHisAdded });
        }).RequireAuthorization();


        app.MapPost("/api/dlvminutes/{no}/correct", async (string no, DlvCorrectDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            no = no.Trim().ToUpperInvariant();
            var m = await db.TranspDlvConfirms.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DlvMinutesNo.ToUpper() == no);
            if (m is null) return Results.NotFound(new { no });
            if (m.TApprovedDate is null)
                return Results.BadRequest(new { error = "BiĂªn báº£n chÆ°a Ä‘Æ°á»£c Ä‘áº¡i lĂ½ xĂ¡c nháº­n â€” khĂ´ng Ä‘Ă­nh chĂ­nh Ä‘Æ°á»£c." });
            var plate = (dto.TPlateNo ?? "").Trim(); var drvId = (dto.TDriverId ?? "").Trim(); var drvNm = (dto.TDriverName ?? "").Trim();
            if (plate.Length == 0 || drvId.Length == 0 || drvNm.Length == 0)
                return Results.BadRequest(new { error = "Thiáº¿u thĂ´ng tin váº­n táº£i táº¡i nÆ¡i nháº­n (biá»ƒn sá»‘ / CMND lĂ¡i xe / tĂªn lĂ¡i xe)." });
            if (m.FDlvMnStatus != "A" || m.TDlvMnStatus != "A")
                return Results.BadRequest(new { error = $"Tráº¡ng thĂ¡i hai Ä‘áº§u pháº£i Ä‘á»u Ä‘Ă£ duyá»‡t (Ä‘ang lĂ  F='{m.FDlvMnStatus}', T='{m.TDlvMnStatus}')." });
            var now = DateTime.Now;
            if (now - m.TApprovedDate.Value > TimeSpan.FromDays(2))
                return Results.BadRequest(new { error = $"QuĂ¡ háº¡n Ä‘Ă­nh chĂ­nh: chá»‰ Ä‘Æ°á»£c sá»­a trong 2 ngĂ y ká»ƒ tá»« {m.TApprovedDate:yyyy-MM-dd HH:mm}." });

            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            m.CorrectDate = now; m.CorrectBy = who;
            m.TPlateNo = plate; m.TDriverId = drvId; m.TDriverName = drvNm;
            m.TGPSDvStatus = dto.TGPSDvStatus; m.TRemark = dto.TRemark; m.TStatusIaRemark = dto.TStatusIaRemark;
            if (dto.TStatusIaKm is not null) m.TStatusIaKm = dto.TStatusIaKm;
            int items = 0;
            foreach (var it in dto.Items ?? new())
            {
                var row = await db.DlvMinutesCheckItems.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.TranspDlvConfirmId == m.Id && x.ItemCode == it.ItemCode);
                if (row is null) return Results.BadRequest(new { error = $"Danh má»¥c '{it.ItemCode}' khĂ´ng thuá»™c biĂªn báº£n {no}." });
                row.TStatus = it.TStatus; items++;
            }
            await db.SaveChangesAsync();
            return Results.Ok(new { m.DlvMinutesNo, m.CorrectDate, m.CorrectBy, m.TPlateNo, m.TDriverId, m.TDriverName,
                m.TGPSDvStatus, m.TRemark, m.TStatusIaKm, m.TStatusIaRemark, itemsUpdated = items });
        }).RequireAuthorization();


        app.MapPost("/api/dlvminutes/patch-batch", async (
            DlvMinutesBatchPatchDto dto, AppDbContext db, ITenantContext t) =>
        {
            var lines = (dto.Rows ?? new()).ToList();
            if (lines.Count == 0) return Results.BadRequest(new { error = "KhĂ´ng cĂ³ dá»¯ liá»‡u Ä‘Æ°á»£c thay Ä‘á»•i" });

            // Nguá»“n kiá»ƒm Tá»ªNG DĂ’NG: rá»—ng Cáº¢ Bá»N cá»™t má»›i má»›i bĂ¡o lá»—i.
            foreach (var line in lines)
            {
                if (string.IsNullOrWhiteSpace(line.FProvinceCodeNew)
                    && string.IsNullOrWhiteSpace(line.FDistrictCodeNew)
                    && string.IsNullOrWhiteSpace(line.TProvinceCodeNew)
                    && string.IsNullOrWhiteSpace(line.TDistrictCodeNew))
                    return Results.BadRequest(new { error = "CĂ¡c cá»™t dá»¯ liá»‡u má»›i khĂ´ng Ä‘Æ°á»£c Ä‘á»ƒ trá»‘ng toĂ n bá»™!" });
            }

            int updated = 0;
            var notFound = new List<string>();
            foreach (var line in lines)
            {
                var minutesNo = (line.DlvMinutesNo ?? "").Trim().ToUpperInvariant();
                var vin = (line.VIN ?? "").Trim().ToUpperInvariant();
                var row = await db.TranspDlvConfirmCars
                    .Where(c => c.OrgId == t.OrgId && c.VIN.ToUpper() == vin)
                    .Join(db.TranspDlvConfirms.Where(h => h.OrgId == t.OrgId && h.DlvMinutesNo.ToUpper() == minutesNo),
                          c => c.TranspDlvConfirmId, h => h.Id, (c, h) => c)
                    .FirstOrDefaultAsync();
                if (row is null) { notFound.Add($"{minutesNo}/{vin}"); continue; }

                // Cá»™t má»›i bá» trá»‘ng = GIá»® NGUYĂN giĂ¡ trá»‹ cÅ©, khĂ´ng xoĂ¡.
                if (!string.IsNullOrWhiteSpace(line.FProvinceCodeNew)) row.FProvinceCode = line.FProvinceCodeNew.Trim().ToUpperInvariant();
                if (!string.IsNullOrWhiteSpace(line.FDistrictCodeNew)) row.FDistrictCode = line.FDistrictCodeNew.Trim().ToUpperInvariant();
                if (!string.IsNullOrWhiteSpace(line.TProvinceCodeNew)) row.TProvinceCode = line.TProvinceCodeNew.Trim().ToUpperInvariant();
                if (!string.IsNullOrWhiteSpace(line.TDistrictCodeNew)) row.TDistrictCode = line.TDistrictCodeNew.Trim().ToUpperInvariant();
                updated++;
            }

            if (updated == 0) return Results.BadRequest(new { error = "KhĂ´ng cĂ³ dá»¯ liá»‡u Ä‘Æ°á»£c thay Ä‘á»•i", notFound });
            await db.SaveChangesAsync();
            return Results.Ok(new { updated, notFound, message = "LÆ°u ThĂ nh cĂ´ng!" });
        }).RequireAuthorization();


        // Há»— trá»£ xĂ³a biĂªn báº£n (port 1:1 FrmSupportSto_DlvMinutes_Delete).
        // TWIN: WS gá»i biz `Sto_DlvMinutes_Del_New20181115` (KHĂ”NG pháº£i báº£n tráº§n).
        // đŸ”´ Luáº­t nguá»“n dĂ¹ng ÄĂNG cá»™t `FDlvMnStatus`: SQL cháº·n `FDlvMnStatus not in ('P')`
        // â‡’ chá»‰ xoĂ¡ khi phĂ­a GIAO cĂ²n chá» duyá»‡t. TrÆ°á»›c há»£p nháº¥t, port cÅ© kiá»ƒm cá»™t `Status` tá»± Ä‘áº·t ("Draft").
        app.MapDelete("/api/dlvminutes/{no}", async (string no, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            no = no.Trim().ToUpperInvariant();
            var m = await db.TranspDlvConfirms.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DlvMinutesNo.ToUpper() == no);
            if (m is null) return Results.NotFound(new { no });
            // ===== #171 đŸ”´ VĂ Láº I GUARD â€” sá»­a má»™t Káº¾T LUáº¬N SAI cá»§a lÆ°á»£t trÆ°á»›c =====
            // LÆ°á»£t trÆ°á»›c Ä‘á»c trong SQL cá»§a `Sto_DlvMinutes_DeleteSupport` (Biz.HTC.WH.cs:139330-139338) hai dĂ²ng
            //   `--and t.FDlvMnStatus in ('P', 'A')` vĂ  `--and t.FDlvMnStatus = 'P'` **bá»‹ comment**,
            // rá»“i káº¿t luáº­n "nguá»“n khĂ´ng guard tráº¡ng thĂ¡i" vĂ  Gá»  guard Ä‘i. SAI: guard khĂ´ng biáº¿n máº¥t, nĂ³ Ä‘Æ°á»£c
            // **VIáº¾T Láº I Báº°NG C# ngay bĂªn dÆ°á»›i** (139358-139385) vĂ  **throw tháº­t**:
            //   Â· `FDlvMnStatus` pháº£i lĂ  "P" hoáº·c "A"  â‡’ `DeleteSupport_FDlvMnStatusInvalid`
            //   Â· `TDlvMnStatus` pháº£i lĂ  "P"           â‡’ `DeleteSupport_TDlvMnStatusInvalid`
            // â‡’ chá»‰ xoĂ¡ Ä‘Æ°á»£c biĂªn báº£n mĂ  **Ä‘áº§u nháº­n chÆ°a xĂ¡c nháº­n**. ÄĂ£ khĂ´i phá»¥c Ä‘Ăºng nguá»“n.
            // đŸ”´ TWIN: `_DeleteSupport` CHá»ˆ cĂ³ á»Ÿ WS 64-bit (`WSHTC.asmx.cs:36313`), WS 32-bit khĂ´ng cĂ³ lá»‡nh nĂ y.
            if (m.FDlvMnStatus is not ("P" or "A"))
                return Results.BadRequest(new { error = $"Äáº§u gá»­i Ä‘ang á»Ÿ '{m.FDlvMnStatus}' â€” chá»‰ xoĂ¡ Ä‘Æ°á»£c khi P hoáº·c A." });
            if (m.TDlvMnStatus != "P")
                return Results.BadRequest(new { error = $"Äáº§u nháº­n Ä‘ang á»Ÿ '{m.TDlvMnStatus}' â€” chá»‰ xoĂ¡ Ä‘Æ°á»£c khi Ä‘áº§u nháº­n CHÆ¯A xĂ¡c nháº­n (P)." });
            var carCount = await db.TranspDlvConfirmCars.CountAsync(x => x.OrgId == t.OrgId && x.TranspDlvConfirmId == m.Id);
            // đŸ”´ Nguá»“n CHĂ‰P TOĂ€N Bá»˜ dĂ²ng (69 cá»™t) sang `Sto_DlvMinutes_HisDel` TRÆ¯á»C khi xoĂ¡ â€” port cÅ© xoĂ¡ tráº¯ng.
            db.DlvMinutesHisDels.Add(new DlvMinutesHisDel
            {
                OrgId = t.OrgId, DlvMinutesNo = m.DlvMinutesNo, DealerCode = m.DealerCode,
                TransporterCode = m.TransporterCode, FDlvMnStatus = m.FDlvMnStatus, TDlvMnStatus = m.TDlvMnStatus,
                ConfirmStatus = m.ConfirmStatus, DlvStartDate = m.DlvStartDate, DlvEndDate = m.DlvEndDate,
                FProvinceCode = m.FProvinceCode, FDistrictCode = m.FDistrictCode,
                TProvinceCode = m.TProvinceCode, TDistrictCode = m.TDistrictCode,
                Remark = m.Remark, CarCount = carCount,
                DelDTime = DateTime.Now, DelBy = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system",
            });
            db.DlvMinutesCheckItems.RemoveRange(db.DlvMinutesCheckItems.Where(x => x.OrgId == t.OrgId && x.TranspDlvConfirmId == m.Id));
            db.TranspDlvConfirmCars.RemoveRange(db.TranspDlvConfirmCars.Where(x => x.OrgId == t.OrgId && x.TranspDlvConfirmId == m.Id));
            db.TranspDlvConfirms.Remove(m);
            await db.SaveChangesAsync();
            return Results.Ok(new { deleted = no, snapshotSaved = true, carCount });
        }).RequireAuthorization();


        // ===== Äá» nghá»‹ nháº­n xe/PDI (HtmvPdi â€” port 1:1 FrmNewPDI, 2010.HTC/Sales/HTMV) =====
        app.MapGet("/api/htmvpdis", async (AppDbContext db, ITenantContext t, string? status) =>
        {
            var q = db.HtmvPdis.Where(r => r.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(status)) q = q.Where(r => r.Status == status);
            var items = await q.OrderByDescending(r => r.Id).Take(500).Select(r => new
            {
                r.PDINo, r.Status, r.CreatedAt, r.DoneAt,
                r.ApprovedDate, r.ApprovedBy,   // #1235 Â§12
                r.Remark, r.CreatedBy,   // #1265 Â§12
                cars = db.HtmvPdiDtls.Count(c => c.OrgId == t.OrgId && c.HtmvPdiId == r.Id)
            }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapPost("/api/htmvpdis", async (HtmvPdiDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var cars = (dto.Cars ?? new()).Where(c => !string.IsNullOrWhiteSpace(c.VIN)).ToList();
            if (cars.Count == 0) return Results.BadRequest(new { error = "VIN khĂ´ng Ä‘á»ƒ trá»‘ng." });
            var dupe = cars.GroupBy(c => c.VIN.Trim().ToUpperInvariant()).FirstOrDefault(g => g.Count() > 1);
            if (dupe != null) return Results.BadRequest(new { error = $"VIN {dupe.Key} bá»‹ trĂ¹ng!" });
            var no = "PDI" + DateTime.Now.ToString("yyMMddHHmmss");
            var r = new HtmvPdi { OrgId = t.OrgId, PDINo = no, Status = "P", Remark = dto.Remark, CreatedBy = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system" };
            db.HtmvPdis.Add(r); await db.SaveChangesAsync();
            foreach (var c in cars)
                db.HtmvPdiDtls.Add(new HtmvPdiDtl { OrgId = t.OrgId, HtmvPdiId = r.Id, VIN = c.VIN.Trim().ToUpperInvariant(), ColorCode = c.ColorCode, SpecCode = c.SpecCode, LCTemp = c.LCTemp, RefNo = c.RefNo, ProductionMonth = c.ProductionMonth, EngineNo = c.EngineNo });
            await db.SaveChangesAsync();
            return Results.Ok(new { r.PDINo, cars = cars.Count, message = "Táº¡o Ä‘á» nghá»‹ nháº­n xe thĂ nh cĂ´ng" });
        }).RequireAuthorization();


        app.MapGet("/api/htmvpdis/{no}/cars", async (string no, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim().ToUpperInvariant();
            var r = await db.HtmvPdis.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.PDINo == no);
            if (r is null) return Results.NotFound(new { no });
            var cars = await db.HtmvPdiDtls.Where(c => c.OrgId == t.OrgId && c.HtmvPdiId == r.Id)
                .Select(c => new { c.VIN, c.ColorCode, c.SpecCode, c.ModelCode, c.LCTemp, c.RefNo, c.ProductionMonth, c.EngineNo, c.PdiResult, c.PDIDtlStatus, c.PDIStorageStatus }).ToListAsync();
            return Results.Ok(new { r.PDINo, r.Status, r.CreatedAt, r.DoneAt, r.ApprovedDate, r.ApprovedBy, r.Remark, r.CreatedBy, count = cars.Count, cars });   // #1374 Â§12
        }).RequireAuthorization();


        // đŸ”´ DUYá»†T â€” `HTMV_PDIApprove_New20181115`. â ï¸ Báº£n LIVE náº±m á»Ÿ **file KHĂC**:
        // `MMSIntergration/BizHTC.MMSIntergration.cs:2213` (Create/Cancel á»Ÿ `BizHTC.HTMV.cs`);
        // hĂ m `HTMV_PDIApprove` khĂ´ng háº­u tá»‘ á»Ÿ `BizHTC.HTMV.cs:1988` **khĂ´ng Ä‘Æ°á»£c WS gá»i** â€” báº£n cháº¿t.
        // Guard `PDIStorageStatus = "P"` rá»“i gĂ¡n **"F" (Finished)** â€” KHĂ”NG pháº£i "A".
        app.MapPost("/api/htmvpdis/{no}/approve", async (string no, HtmvPdiCarsActionDto? dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            no = no.Trim().ToUpperInvariant();
            var r = await db.HtmvPdis.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.PDINo == no);
            if (r is null) return Results.NotFound(new { no });
            var qy = db.HtmvPdiDtls.Where(c => c.OrgId == t.OrgId && c.HtmvPdiId == r.Id);
            var vins = (dto?.Vins ?? new()).Where(v => !string.IsNullOrWhiteSpace(v)).Select(v => v.Trim().ToUpperInvariant()).ToList();
            if (vins.Count > 0) qy = qy.Where(c => vins.Contains(c.VIN));
            var cars = await qy.ToListAsync();
            var bad = cars.FirstOrDefault(c => c.PDIStorageStatus != "P");
            if (bad is not null) return Results.BadRequest(new { error = $"VIN {bad.VIN} cĂ³ tráº¡ng thĂ¡i kho PDI '{bad.PDIStorageStatus}' â€” chá»‰ duyá»‡t khi Ä‘ang chá» (P)." });
            foreach (var c in cars) c.PDIStorageStatus = "F";
            r.ApprovedDate = DateTime.Now;
            r.ApprovedBy = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            await db.SaveChangesAsync();
            return Results.Ok(new { r.PDINo, approved = cars.Count, storageStatus = "F" });
        }).RequireAuthorization();


        // XĂ¡c nháº­n tá»«ng xe Ä‘áº¡t/khĂ´ng Ä‘áº¡t PDI (port 1:1 FrmMngPDI btnApproved_Click/btnCancel_Click â€” salesSv.PDIApproved/PDICancel, 2010.HTC/Sales/HTMV) â€” theo checkbox chá»n VIN.
        app.MapPost("/api/htmvpdis/{no}/{action}-cars", async (string no, string action, HtmvPdiCarsActionDto dto, AppDbContext db, ITenantContext t) =>
        {
            if (action is not ("approve" or "cancel")) return Results.NotFound();
            no = no.Trim().ToUpperInvariant();
            var r = await db.HtmvPdis.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.PDINo == no);
            if (r is null) return Results.NotFound(new { no });
            var vins = (dto.Vins ?? new()).Where(v => !string.IsNullOrWhiteSpace(v)).Select(v => v.Trim().ToUpperInvariant()).ToList();
            if (vins.Count == 0) return Results.BadRequest(new { error = "ChÆ°a chá»n dá»¯ liá»‡u" });
            var cars = await db.HtmvPdiDtls.Where(c => c.OrgId == t.OrgId && c.HtmvPdiId == r.Id && vins.Contains(c.VIN)).ToListAsync();
            // đŸ”´ Hai hĂ nh Ä‘á»™ng cháº¡m HAI TRá»¤C KHĂC NHAU trĂªn cĂ¹ng má»™t dĂ²ng (khĂ´ng pháº£i má»™t cá»™t "káº¿t quáº£"):
            //  Â· duyá»‡t  â‡’ `PDIStorageStatus` "P" â†’ **"F"** (`HTMV_PDIApprove_New20181115`);
            //  Â· huá»·    â‡’ `PDIDtlStatus` "P" â†’ **"C"**, guard thĂªm `PDIStorageStatus in ("P","C")`
            //             (`HTMV_PDICancel_New20181115`, BizHTC.HTMV.cs:2558+).
            if (action == "approve")
            {
                var bad = cars.FirstOrDefault(c => c.PDIStorageStatus != "P");
                if (bad is not null) return Results.BadRequest(new { error = $"VIN {bad.VIN} cĂ³ tráº¡ng thĂ¡i kho PDI '{bad.PDIStorageStatus}' â€” chá»‰ duyá»‡t khi Ä‘ang chá» (P)." });
                foreach (var c in cars) { c.PDIStorageStatus = "F"; c.PdiResult = "Passed"; }
            }
            else
            {
                var bad = cars.FirstOrDefault(c => c.PDIDtlStatus != "P" || (c.PDIStorageStatus != "P" && c.PDIStorageStatus != "C"));
                if (bad is not null) return Results.BadRequest(new { error = $"VIN {bad.VIN}: dĂ²ng '{bad.PDIDtlStatus}' / kho PDI '{bad.PDIStorageStatus}' â€” khĂ´ng huá»· Ä‘Æ°á»£c." });
                foreach (var c in cars) { c.PDIDtlStatus = "C"; c.PdiResult = "Failed"; }
            }
            await db.SaveChangesAsync();
            return Results.Ok(new { updated = cars.Count, action });
        }).RequireAuthorization();


        // ===== Xe nháº­p kho PDI (StoragePdiVin â€” port 1:1 FrmStoragePDI, 2010.HTC/Sales/HTMV) =====

        // ===== #B251/#B252/#B253 THá»NG KĂ ÄÆ N HĂ€NG Káº¾ HOáº CH Sáº¢N XUáº¤T (Ä‘á»‘i chiáº¿u NHĂ€ MĂY â†” PDI) â€”
        //       `Rpt_Statistic_MnfPlOrder_WH_New20181119` â†’ `â€¦X_New20181119` (`DataWH/Biz.HTC.WH.cs`) =====
        // **3B khá»›p cáº£ 2 mĂ¡y â€” Ä‘á»‹nh vá»‹ theo TĂN, offset lá»‡ch 5 dĂ²ng**:
        //   cá»­a `171884,172031` â‰¡ 150 `171889,172036` â‡’ `7a8952ecfab8d4cdfdf213afca81cb0f`
        //   thĂ¢n `172179,172438` â‰¡ 150 `172184,172443` â‡’ `c16c5d0b870788a2402af9aabe33798c`
        // đŸ”´đŸ”´ **HAI Cá»¬A Sá»NG, HAI THĂ‚N KHĂC NHAU** â€” **ngÆ°á»£c vá»›i #B248** (hai cá»­a há»™i tá»¥ má»™t thĂ¢n):
        //   Â· WS64 `Rpt_Statistic_MnfPlOrder`    â†’ `_New20181115` (zTemp.Report.cs:7040) â†’ **`â€¦X`** (6785, `_dbMain`)
        //   Â· WS64 `Rpt_Statistic_MnfPlOrder_WH` â†’ `_WH_New20181119` (171884)          â†’ **`â€¦X_New20181119`** (172179, `_dbWH`)
        //   Â· `_New20181119` (172032) â€” **khĂ´ng cá»­a WS nĂ o gá»i â‡’ CHáº¾T**.
        //   â‡’ CĂ¹ng má»™t há» bĂ¡o cĂ¡o mĂ  **kiáº¿n trĂºc twin khĂ¡c nhau giá»¯a hai mĂ n**; khĂ´ng suy tá»« ca trÆ°á»›c.
        // âœ… **Pháº£n vĂ­ dá»¥ LĂ€NH Máº NH cho luáº­t `C0-â€¦octogesimusquartus`**: á»Ÿ Ä‘Ă¢y `_dbAction` **ÄÆ¯á»¢C DĂ™NG THáº¬T**
        //   (`MyBuildDBDT_Common(_dbAction, â€¦)` vĂ  `_dbAction.ExecQuery(â€¦)`) â‡’ cá»­a `_WH` **thá»±c sá»± cháº¡y DB
        //   Warehouse**. KhĂ¡c háº³n #B245 nÆ¡i `_dbAction` bá»‹ bá» qua. **Pháº£i kiá»ƒm tá»«ng hĂ m, khĂ´ng suy chung.**
        // đŸ”´đŸ”´đŸ”´ **BĂO CĂO NĂ€Y Gá»ŒI WEB SERVICE NGOĂ€I (há»‡ NHĂ€ MĂY / MMS)** â€” khĂ´ng pháº£i bĂ¡o cĂ¡o thuáº§n SQL:
        //     `WSNM.MMS_Rpt_Statistic_MnfPlOrder(â€¦)` â†’ `Array2DataSet` â†’ **náº¡p vĂ o báº£ng táº¡m**
        //     `#input_Rpt_MMS_Rpt_Statistic_MnfPlOrder` báº±ng `MyBuildDBDT_Common` (14 cá»™t) â†’ rá»“i má»›i join DB HTC.
        //   â‡’ **Sá»‘ liá»‡u káº¿ hoáº¡ch KHĂ”NG náº±m trong DB HTC**; MiniHTC khĂ´ng cĂ³ nguá»“n nĂ y â‡’ endpoint **nháº­n
        //     chĂ­nh báº£ng Ä‘Ă³ lĂ m Äáº¦U VĂ€O** (Ä‘Ăºng khuĂ´n nguá»“n), **khĂ´ng bá»‹a dá»¯ liá»‡u nhĂ  mĂ¡y**.
        //   đŸ”´ `QtyOrdMonthN0` / `QtyApprMonthN0` khai kiá»ƒu **`"float"`**, 12 cá»™t cĂ²n láº¡i `Default_DBColType`.
        // đŸ”´đŸ”´đŸ”´ **BUG THáº¬T â€” GUARD KIá»‚M NHáº¦M DATASET, Lá»–I WS NGOĂ€I Bá» NUá»T CĂ‚M**:
        //     `DataSet **mdsNM** = â€¦Array2DataSet(WSNM.MMS_Rpt_Statistic_MnfPlOrder(â€¦));`
        //     `if (CmUtils.CMyDataSet.HasError(**mdsFinal**)) { â€¦ throw CmSys_WebServicesOutSide; }`
        //   â‡’ Kiá»ƒm `mdsFinal` (DataSet Káº¾T QUáº¢ cá»§a chĂ­nh biz, vá»«a táº¡o rá»—ng) thay vĂ¬ `mdsNM` (káº¿t quáº£ WS)
        //     â‡’ **lá»—i do nhĂ  mĂ¡y tráº£ vá» KHĂ”NG BAO GIá»œ Ä‘Æ°á»£c phĂ¡t hiá»‡n**; ngay dĂ²ng sau
        //     `mdsNM.Tables["MMS_Rpt_Statistic_MnfPlOrder"]` sáº½ **null** vĂ  ná»• `NullReferenceException`
        //     á»Ÿ chá»— **khĂ´ng liĂªn quan** â‡’ mĂ£ lá»—i `CmSys_WebServicesOutSide` **khĂ´ng bao giá» xuáº¥t hiá»‡n trong log**.
        //   â ï¸ CĂ¹ng há» vá»›i #B227 (`dblTransportCost` thay cho `dblDelayPenaty`). đŸ“Œ **KHĂ”NG tá»± vĂ¡**;
        //     port kiá»ƒm **Ä‘Ăºng báº£ng Ä‘áº§u vĂ o** vĂ  tráº£ cá» `sourceChecksWrongDataset`.
        // đŸ”´ **`substring(pv.FinishDTime, 0, 5) ProductYear` â€” start = 0**: T-SQL cho phĂ©p, nhÆ°ng kĂ½ tá»± á»Ÿ vá»‹ trĂ­
        //   0 khĂ´ng tá»“n táº¡i nĂªn **thá»±c nháº­n 4 kĂ½ tá»±** (`1..4`) = **Ä‘Ăºng 4 sá»‘ nÄƒm**. Sá»­a thĂ nh `substring(â€¦,1,5)`
        //   cho "gá»n" sáº½ ra **5 kĂ½ tá»± â‡’ SAI**. Port láº¥y `4` kĂ½ tá»± Ä‘áº§u, ghi rĂµ lĂ½ do.
        // đŸ”´ **Cá» `strOrderStatusQtyReturn` Ă¡nh xáº¡ NGÆ¯á»¢C trá»±c giĂ¡c**: `Yes` â‡’ **`QtyRemain = 0`** (Ä‘Ă£ giao Ä‘á»§);
        //   `No` â‡’ **`QtyRemain > 0`** (cĂ²n thiáº¿u). Rá»—ng/null â‡’ **khĂ´ng lá»c** (`"---- Nothing"`).
        // đŸ”´ `QtyRemain = QtyApprMonthN0 âˆ’ IsNull(QtyVINPL, 0.0)` â€” **káº¿ hoáº¡ch ÄĂƒ DUYá»†T trá»« sá»‘ VIN thá»±c Ä‘Ă£ PDI**
        //   (khĂ´ng pháº£i trá»« `QtyOrdMonthN0` lĂ  sá»‘ Äáº¶T).
        // đŸ”´ `QtyVINPL` Ä‘áº¿m VIN tá»« `PDI_VIN` vá»›i **hai Ä‘iá»u kiá»‡n cá»©ng**: `OrdCategoryTypeMMSDelivery in ('MTO')`
        //   vĂ  **`PDIStorageStatus in ('F')`**; khoĂ¡ ná»‘i lĂ  **Bá»˜ Bá»N** `OrderNoMMSDelivery + ModelCode + SpecCode
        //   + ColorCode` (ná»‘i thiáº¿u má»™t cá»™t lĂ  sai sá»‘ lÆ°á»£ng).
        // đŸ”´ **Tráº£ vá» HAI Báº¢NG** (client khai `DataTable[]`): (1) tá»•ng há»£p theo Ä‘Æ¡n hĂ ng; (2) **danh sĂ¡ch VIN**
        //   kĂ¨m `EngineNo` Â· `ProductYear` Â· `StorageCodeCurrent` (tá»« `Car_VIN`) Â· `FinishDTime`.
        // đŸ”´ Cá»­a `_WH` káº¿t thĂºc báº±ng **`CommitSafety`** (cáº£ `_dbMain` láº«n `_dbWH`), **khĂ´ng** `RollbackSafety`
        //   nhÆ° Ä‘a sá»‘ `_Get` â€” vĂ¬ thĂ¢n cĂ³ **ghi báº£ng táº¡m** qua `MyBuildDBDT_Common`.
        app.MapPost("/api/reports/mnfpl-order-statistic", async (
            MnfPlOrderStatisticDto dto, AppDbContext db, ITenantContext t) =>
        {
            // đŸ”´ Nguá»“n láº¥y báº£ng nĂ y tá»« WS nhĂ  mĂ¡y; MiniHTC nháº­n trá»±c tiáº¿p lĂ m Ä‘áº§u vĂ o â€” KHĂ”NG bá»‹a sá»‘.
            var mms = dto.MmsRows ?? new();
            if (mms.Count == 0)
                return Results.BadRequest(new
                {
                    error = "Rpt_Statistic_MnfPlOrder_MmsInputBlank",
                    hint = "Nguon lay bang nay tu WS nha may (WSNM.MMS_Rpt_Statistic_MnfPlOrder) roi nap vao #input_Rpt_MMS_Rpt_Statistic_MnfPlOrder. MiniHTC chua noi WS nha may nen phai truyen vao."
                });

            // đŸ”´ QtyVINPL: PDI_VIN lá»c OrdCategoryTypeMMSDelivery='MTO' vĂ  PDIStorageStatus='F'.
            var pdi = await db.StoragePdiVins
                .Where(p => p.OrgId == t.OrgId
                            && p.OrdCategoryTypeMMSDelivery == "MTO"
                            && p.PDIStorageStatus == "F")
                .AsNoTracking().ToListAsync();

            // đŸ”´ KhoĂ¡ ná»‘i lĂ  Bá»˜ Bá»N â€” thiáº¿u má»™t cá»™t lĂ  sai sá»‘ lÆ°á»£ng.
            static string K(string? o, string? m, string? s, string? c)
                => $"{(o ?? "").Trim()}|#|{(m ?? "").Trim()}|#|{(s ?? "").Trim()}|#|{(c ?? "").Trim()}";

            var mmsKeys = mms.Select(r => K(r.OrderNo, r.ModelCode, r.SpecCode, r.ColorCode)).ToHashSet();
            var pdiFiltered = pdi
                .Where(p => mmsKeys.Contains(K(p.OrderNoMMSDelivery, p.ModelCode, p.SpecCode, p.ColorCode)))
                .ToList();
            var qtyByKey = pdiFiltered
                .GroupBy(p => K(p.OrderNoMMSDelivery, p.ModelCode, p.SpecCode, p.ColorCode))
                .ToDictionary(g => g.Key, g => (decimal)g.Count());

            // Return 1 â€” tá»•ng há»£p theo Ä‘Æ¡n hĂ ng.
            var table1 = new List<object>();
            foreach (var r in mms)
            {
                var key = K(r.OrderNo, r.ModelCode, r.SpecCode, r.ColorCode);
                var qtyVinPl = qtyByKey.TryGetValue(key, out var q) ? q : 0m;
                // đŸ”´ Trá»« QtyApprMonthN0 (ÄĂƒ DUYá»†T), khĂ´ng pháº£i QtyOrdMonthN0 (Äáº¶T).
                var qtyRemain = (r.QtyApprMonthN0 ?? 0m) - qtyVinPl;

                // đŸ”´ Cá» Ă¡nh xáº¡ NGÆ¯á»¢C trá»±c giĂ¡c: Yes â‡’ QtyRemain = 0; No â‡’ QtyRemain > 0; rá»—ng â‡’ khĂ´ng lá»c.
                if (!string.IsNullOrWhiteSpace(dto.OrderStatusQtyReturn))
                {
                    var yes = string.Equals(dto.OrderStatusQtyReturn!.Trim(), "Y", StringComparison.OrdinalIgnoreCase);
                    if (yes && qtyRemain != 0m) continue;
                    if (!yes && qtyRemain <= 0m) continue;
                }

                table1.Add(new
                {
                    r.OrderNo, r.ModelCode, r.ColorCode, r.SpecCode,
                    r.QtyOrdMonthN0, r.QtyApprMonthN0,
                    r.CreateDTime, r.ApprDTime, r.OrdMonth, r.ApprMonth,
                    r.ModelName, r.SpecDescription, r.ColorName, r.OCNCode,
                    QtyVINPL = qtyVinPl, QtyRemain = qtyRemain
                });
            }

            // Return 2 â€” danh sĂ¡ch VIN (nguá»“n ná»‘i thĂªm `Car_VIN` láº¥y `StorageCodeCurrent`).
            var vins = pdiFiltered.Select(p => p.VIN).ToList();
            var cvs = (await db.CarVinMasters.Where(v => v.OrgId == t.OrgId && vins.Contains(v.VIN)).AsNoTracking().ToListAsync())
                .GroupBy(v => v.VIN).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

            var table2 = pdiFiltered.Select(p => new
            {
                p.VIN, p.EngineNo,
                // đŸ”´ substring(FinishDTime, 0, 5) â‡’ THá»°C NHáº¬N 4 kĂ½ tá»± = 4 sá»‘ nÄƒm. KhĂ´ng Ä‘á»•i thĂ nh 5.
                ProductYear = p.FinishDTime?.ToString("yyyy"),
                StorageCodeCurrent = cvs.TryGetValue(p.VIN, out var cv) ? cv.StorageCodeCurrent : null,
                p.FinishDTime
            }).ToList();

            return Results.Ok(new
            {
                Rpt_Statistic_MnfPlOrder = table1,
                PDI_VIN = table2,
                mmsRowCount = mms.Count,
                sourceChecksWrongDataset = true,
                twoDoorsTwoBodiesNote = "HAI CUA SONG, HAI THAN KHAC NHAU - NGUOC VOI #B248 (hai cua hoi tu mot than): WS64 Rpt_Statistic_MnfPlOrder -> _New20181115 (zTemp.Report.cs:7040) -> ...X (6785, _dbMain); WS64 ..._WH -> _WH_New20181119 (171884) -> ...X_New20181119 (172179, _dbWH). Ban _New20181119 (172032) khong cua WS nao goi => CHET. Cung mot ho bao cao ma KIEN TRUC TWIN KHAC NHAU giua hai man; khong suy tu ca truoc.",
                dbActionUsedNote = "PHAN VI DU LANH MANH cho luat C0-...octogesimusquartus: o day _dbAction DUOC DUNG THAT (MyBuildDBDT_Common(_dbAction, ...) va _dbAction.ExecQuery(...)) => cua _WH THUC SU chay DB Warehouse. Khac han #B245 noi _dbAction bi bo qua. PHAI KIEM TUNG HAM, khong suy chung.",
                externalWsNote = "BAO CAO NAY GOI WEB SERVICE NGOAI (he NHA MAY / MMS) - khong phai bao cao thuan SQL: WSNM.MMS_Rpt_Statistic_MnfPlOrder(...) -> Array2DataSet -> nap vao bang tam #input_Rpt_MMS_Rpt_Statistic_MnfPlOrder bang MyBuildDBDT_Common (14 cot) -> roi moi join DB HTC. So lieu ke hoach KHONG nam trong DB HTC; MiniHTC nhan chinh bang do lam DAU VAO, KHONG BIA du lieu nha may. QtyOrdMonthN0/QtyApprMonthN0 khai kieu 'float', 12 cot con lai Default_DBColType.",
                wrongDatasetGuardNote = "BUG THAT - GUARD KIEM NHAM DATASET, LOI WS NGOAI BI NUOT CAM: 'DataSet mdsNM = ...Array2DataSet(WSNM.MMS_...);' roi 'if (CmUtils.CMyDataSet.HasError(mdsFinal)) { ... throw CmSys_WebServicesOutSide; }' - kiem mdsFinal (DataSet KET QUA cua chinh biz, vua tao rong) thay vi mdsNM (ket qua WS) => LOI DO NHA MAY TRA VE KHONG BAO GIO DUOC PHAT HIEN; ngay dong sau mdsNM.Tables[...] se NULL va no NullReferenceException o cho KHONG LIEN QUAN => ma loi CmSys_WebServicesOutSide KHONG BAO GIO xuat hien trong log. Cung ho voi #B227. KHONG TU VA.",
                substringZeroNote = "'substring(pv.FinishDTime, 0, 5) ProductYear' - start = 0: T-SQL cho phep, nhung ky tu o vi tri 0 khong ton tai nen THUC NHAN 4 KY TU (1..4) = dung 4 so nam. Sua thanh substring(...,1,5) cho 'gon' se ra 5 KY TU => SAI. Port lay 4 ky tu dau.",
                flagMappingNote = "Co strOrderStatusQtyReturn anh xa NGUOC truc giac: Yes => QtyRemain = 0 (da giao du); No => QtyRemain > 0 (con thieu). Rong/null => KHONG LOC ('---- Nothing').",
                qtyRemainNote = "QtyRemain = QtyApprMonthN0 - IsNull(QtyVINPL, 0.0) - ke hoach DA DUYET tru so VIN thuc da PDI (khong phai tru QtyOrdMonthN0 la so DAT).",
                qtyVinPlNote = "QtyVINPL dem VIN tu PDI_VIN voi HAI dieu kien cung: OrdCategoryTypeMMSDelivery in ('MTO') va PDIStorageStatus in ('F'); khoa noi la BO BON OrderNoMMSDelivery + ModelCode + SpecCode + ColorCode (noi thieu mot cot la sai so luong).",
                twoTablesNote = "Tra ve HAI BANG (client khai DataTable[]): (1) tong hop theo don hang; (2) danh sach VIN kem EngineNo, ProductYear, StorageCodeCurrent (tu Car_VIN), FinishDTime.",
                commitNote = "Cua _WH ket thuc bang CommitSafety (ca _dbMain lan _dbWH), KHONG RollbackSafety nhu da so _Get - vi than co GHI BANG TAM qua MyBuildDBDT_Common.",
                newColumnNote = "Â§12 cot moi PDI_VIN.PDIStorageStatus tren StoragePdiVin du 4 cho: entity + Seeder ALTER ... IF NOT EXISTS + DTO StoragePdiVinDto + POST /api/storagepdivins va GET /api/storagepdivins."
            });
        }).RequireAuthorization();

        app.MapGet("/api/storagepdivins", async (AppDbContext db, ITenantContext t, string? vin, string? model, string? active) =>
        {
            var q = db.StoragePdiVins.Where(c => c.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(vin)) q = q.Where(c => c.VIN.Contains(vin.Trim().ToUpperInvariant()));
            if (!string.IsNullOrWhiteSpace(model)) q = q.Where(c => c.ModelCode == model);
            if (!string.IsNullOrWhiteSpace(active)) q = q.Where(c => c.FlagActive == active);
            var items = await q.OrderByDescending(c => c.Id).Take(500)
                .Select(c => new { c.VIN, c.ModelCode, c.SpecCode, c.ColorCode, c.OrderNoMMS, c.EngineNo, c.KeyNo, c.AVNSerialNo, c.BatteryNo, c.FlagActive, c.Remark, c.FinishDTime, c.PDIStorageStatus, c.OrderNoMMSDelivery, c.OrdCategoryTypeMMSDelivery, c.UpdatedAt, c.OrdMonthMMS, c.OrderMonthActual, c.VINYear }).ToListAsync();   // #361
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapPost("/api/storagepdivins", async (List<StoragePdiVinDto> dto, AppDbContext db, ITenantContext t) =>
        {
            var rows = (dto ?? new()).Where(c => !string.IsNullOrWhiteSpace(c.VIN)).ToList();
            if (rows.Count == 0) return Results.BadRequest(new { error = "VIN khĂ´ng Ä‘á»ƒ trá»‘ng." });
            var dupe = rows.GroupBy(c => c.VIN.Trim().ToUpperInvariant()).FirstOrDefault(g => g.Count() > 1);
            if (dupe != null) return Results.BadRequest(new { error = $"VIN {dupe.Key} bá»‹ trĂ¹ng!" });
            // #361 TUtils.CUtils.StandardizeMonth: rá»—ng â‡’ null; khĂ´ng pháº£i ngĂ y â‡’ lá»—i (Convert.ToDateTime nĂ©m); ngoĂ i 1900..2100 â‡’ lá»—i; cĂ²n láº¡i "yyyy-MM-01".
            static (string? v, bool ok) StdMonth(string? x)
            {
                if (string.IsNullOrWhiteSpace(x)) return (null, true);
                if (!DateTime.TryParse(x.Trim(), System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var d)) return (null, false);
                if (d < new DateTime(1900, 1, 1) || d > new DateTime(2100, 1, 1)) return (null, false);
                return (d.ToString("yyyy-MM") + "-01", true);
            }
            foreach (var c in rows)
            {
                foreach (var (name, val) in new[] { ("OrdMonthMMS", c.OrdMonthMMS), ("OrderMonthActual", c.OrderMonthActual) })
                    if (!StdMonth(val).ok) return Results.BadRequest(new { error = $"VIN {c.VIN}: {name} khĂ´ng pháº£i thĂ¡ng há»£p lá»‡.", code = "StdMonth_Invalid", field = name, value = val });
            }
            int inserted = 0, updated = 0;
            foreach (var c in rows)
            {
                var vin = c.VIN.Trim().ToUpperInvariant();
                var ordMonthMMS = StdMonth(c.OrdMonthMMS).v; var orderMonthActual = StdMonth(c.OrderMonthActual).v;
                var vinYear = string.IsNullOrWhiteSpace(c.VINYear) ? null : c.VINYear.Trim().ToUpperInvariant();   // StdParam
                var ex = await db.StoragePdiVins.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.VIN == vin);
                if (ex is null) { db.StoragePdiVins.Add(new StoragePdiVin { OrgId = t.OrgId, VIN = vin, ModelCode = c.ModelCode, SpecCode = c.SpecCode, ColorCode = c.ColorCode, OrderNoMMS = c.OrderNoMMS, EngineNo = c.EngineNo, KeyNo = c.KeyNo, AVNSerialNo = c.AVNSerialNo, BatteryNo = c.BatteryNo, FlagActive = c.FlagActive == "0" ? "0" : "1", Remark = c.Remark, FinishDTime = c.FinishDTime, PDIStorageStatus = c.PDIStorageStatus, OrdMonthMMS = ordMonthMMS, OrderMonthActual = orderMonthActual, VINYear = vinYear }); inserted++; }
                else { ex.ModelCode = c.ModelCode; ex.SpecCode = c.SpecCode; ex.ColorCode = c.ColorCode; ex.OrderNoMMS = c.OrderNoMMS; ex.EngineNo = c.EngineNo; ex.KeyNo = c.KeyNo; ex.AVNSerialNo = c.AVNSerialNo; ex.BatteryNo = c.BatteryNo; ex.Remark = c.Remark; ex.FinishDTime = c.FinishDTime ?? ex.FinishDTime; ex.PDIStorageStatus = c.PDIStorageStatus ?? ex.PDIStorageStatus; ex.OrdMonthMMS = ordMonthMMS; ex.OrderMonthActual = orderMonthActual; ex.VINYear = vinYear; ex.UpdatedAt = DateTime.Now; updated++; }
            }
            await db.SaveChangesAsync();
            return Results.Ok(new { total = rows.Count, inserted, updated, message = "LÆ°u thĂ nh cĂ´ng!" });
        }).RequireAuthorization();


        // BÆ°á»›c 1 â€” dá»±ng `#tbl_PDI_VIN_Filter_Draft` â†’ `#tbl_Return` (BizHTC.ZTempGPS.cs SQL khá»‘i 1).
        app.MapGet("/api/reports/car-insto-and-mapgps/mms-payload", async (
            AppDbContext db, ITenantContext t,
            DateTime? finishFrom, DateTime? finishTo, DateTime? mapFrom, DateTime? mapTo, string? vin, string? gpsDvNo) =>
        {
            var (ff, ft, err) = RptCarInStoRange(finishFrom, finishTo);
            if (err is not null) return Results.BadRequest(new { error = err });

            var vinKey = string.IsNullOrWhiteSpace(vin) ? null : vin.Trim().ToUpperInvariant();
            var gpsKey = string.IsNullOrWhiteSpace(gpsDvNo) ? null : gpsDvNo.Trim().ToUpperInvariant();

            // `from PDI_VIN pdiv left join Sto_StoTransactionGPS sstgps on pdiv.VIN = sstgps.VIN
            //  left join Sto_StoBalanceGPS ssbgps on sstgps.StorageCode = ssbgps.StorageCode and GPSDvNo = GPSDvNo`
            // â ï¸ nguá»“n so `=` TUYá»†T Äá»I cho VIN vĂ  GPSDvNo (KHĂ”NG pháº£i LIKE) â€” khĂ¡c mĂ n #B02.
            var draft = await (
                from p in db.StoragePdiVins.Where(x => x.OrgId == t.OrgId && x.FinishDTime >= ff && x.FinishDTime <= ft)
                from s in db.GpsTransactions.Where(s => s.OrgId == t.OrgId && s.Vin == p.VIN).DefaultIfEmpty()
                from b in db.GpsInstalls.Where(b => b.OrgId == t.OrgId && s != null
                                                    && b.StorageCode == s.StorageCode && b.GpsNo == s.GpsDvNo).DefaultIfEmpty()
                select new { VINReal = p.VIN, GPSNo = b == null ? null : b.GpsNo, p.FinishDTime, MapDateTime = (DateTime?)(s == null ? null : s.MapDateTime) }
            ).AsNoTracking().ToListAsync();

            if (mapFrom is not null) draft = draft.Where(d => d.MapDateTime >= mapFrom).ToList();
            if (mapTo is not null) draft = draft.Where(d => d.MapDateTime <= mapTo).ToList();
            if (vinKey is not null) draft = draft.Where(d => d.VINReal == vinKey).ToList();
            if (gpsKey is not null) draft = draft.Where(d => d.GPSNo == gpsKey).ToList();

            // đŸ”´ DĂ’NG Má»’I cá»§a nguá»“n (`insert into #tbl_PDI_VIN_Filter_Draft(...) values('zzzzzVINReal', N'strGPSDvNo',
            //    '2100-01-01 00:00:00','2100-01-01 00:00:00')`) â€” luĂ´n thĂªm 1 dĂ²ng giáº£ mang **chĂ­nh mĂ£ GPS Ä‘ang tĂ¬m**
            //    Ä‘á»ƒ báº£ng gá»­i sang MMS khĂ´ng bao giá» rá»—ng vĂ  MMS váº«n tra Ä‘Æ°á»£c theo GPS. Port nguyĂªn, khĂ´ng bá».
            var sentinel = new { VINReal = "zzzzzVINReal", GPSNo = gpsKey, FinishDTime = (DateTime?)new DateTime(2100, 1, 1), MapDateTime = (DateTime?)new DateTime(2100, 1, 1) };
            var tblReturn = draft.Append(sentinel)
                .GroupBy(d => new { d.VINReal, d.GPSNo, d.FinishDTime, d.MapDateTime }).Select(g => g.Key).ToList();   // `select distinct`

            return Results.Ok(new
            {
                count = tblReturn.Count, tblReturn,
                note = "Gá»­i báº£ng nĂ y sang WS nhĂ  mĂ¡y MMS_Rpt_CarInStoAndMapGPS, rá»“i POST káº¿t quáº£ (VIN, VINReal, GPSNo) sang /api/reports/car-insto-and-mapgps."
            });
        }).RequireAuthorization();


        // BÆ°á»›c 2 â€” ghĂ©p `#tbl_Return` Ă— `#tbl_Mnf_VIN` (káº¿t quáº£ MMS) â†’ bĂ¡o cĂ¡o (khá»‘i SQL 2 cá»§a nguá»“n).
        app.MapPost("/api/reports/car-insto-and-mapgps", async (
            List<MnfVinGpsDto> mnfVins, AppDbContext db, ITenantContext t,
            DateTime? finishFrom, DateTime? finishTo, DateTime? mapFrom, DateTime? mapTo, string? vin, string? gpsDvNo) =>
        {
            var (ff, ft, err) = RptCarInStoRange(finishFrom, finishTo);
            if (err is not null) return Results.BadRequest(new { error = err });
            if (mnfVins is null) return Results.BadRequest(new { error = "Thiáº¿u báº£ng káº¿t quáº£ nhĂ  mĂ¡y (VIN, VINReal, GPSNo)." });

            var vinKey = string.IsNullOrWhiteSpace(vin) ? null : vin.Trim().ToUpperInvariant();
            var gpsKey = string.IsNullOrWhiteSpace(gpsDvNo) ? null : gpsDvNo.Trim().ToUpperInvariant();

            var draft = await (
                from p in db.StoragePdiVins.Where(x => x.OrgId == t.OrgId && x.FinishDTime >= ff && x.FinishDTime <= ft)
                from s in db.GpsTransactions.Where(s => s.OrgId == t.OrgId && s.Vin == p.VIN).DefaultIfEmpty()
                from b in db.GpsInstalls.Where(b => b.OrgId == t.OrgId && s != null
                                                    && b.StorageCode == s.StorageCode && b.GpsNo == s.GpsDvNo).DefaultIfEmpty()
                select new { VINReal = p.VIN, GPSNo = b == null ? null : b.GpsNo, p.FinishDTime, MapDateTime = (DateTime?)(s == null ? null : s.MapDateTime) }
            ).ToListAsync();
            if (mapFrom is not null) draft = draft.Where(d => d.MapDateTime >= mapFrom).ToList();
            if (mapTo is not null) draft = draft.Where(d => d.MapDateTime <= mapTo).ToList();
            if (vinKey is not null) draft = draft.Where(d => d.VINReal == vinKey).ToList();
            if (gpsKey is not null) draft = draft.Where(d => d.GPSNo == gpsKey).ToList();
            var sentinel = new { VINReal = "zzzzzVINReal", GPSNo = gpsKey, FinishDTime = (DateTime?)new DateTime(2100, 1, 1), MapDateTime = (DateTime?)new DateTime(2100, 1, 1) };
            var tblReturn = draft.Append(sentinel)
                .GroupBy(d => new { d.VINReal, d.GPSNo, d.FinishDTime, d.MapDateTime }).Select(g => g.Key).ToList();

            var mnf = mnfVins.Select(m => new { VIN = m.VIN?.Trim().ToUpperInvariant(), VINReal = m.VINReal?.Trim().ToUpperInvariant(), GPSNo = m.GPSNo?.Trim().ToUpperInvariant() }).ToList();

            // `#tbl_GPS_Map_VIN` = (Return â‹ˆ Mnf trĂªn VINReal) **UNION** (Return â‹ˆ Mnf trĂªn GPSNo) â€” union = distinct.
            var byVin = tblReturn.Join(mnf, r => r.VINReal, f => f.VINReal, (r, f) => new { f.GPSNo, f.VINReal });
            var byGps = tblReturn.Join(mnf, r => r.GPSNo, f => f.GPSNo, (r, f) => new { f.GPSNo, f.VINReal });
            var gpsMapVin = byVin.Concat(byGps).GroupBy(x => new { x.GPSNo, x.VINReal }).Select(g => g.Key).ToList();

            var vinList = gpsMapVin.Where(x => x.VINReal != null).Select(x => x.VINReal!).Distinct().ToList();
            var pdis = await db.StoragePdiVins.Where(p => p.OrgId == t.OrgId && vinList.Contains(p.VIN))
                .Select(p => new { p.VIN, p.FinishDTime, p.ModelCode, p.ColorCode, p.SpecCode }).ToListAsync();
            var models = await db.CarModelStds.Where(m => m.OrgId == t.OrgId).Select(m => new { m.ModelCode, m.ModelName }).ToListAsync();
            var colors = await db.MstCarColors.Where(c => c.OrgId == t.OrgId).Select(c => new { c.ModelCode, c.ColorCode, c.ColorExtName, c.ColorExtNameVN }).ToListAsync();
            var specs = await db.CarSpecs.Where(s => s.OrgId == t.OrgId).Select(s => new { s.SpecCode, s.SpecDesc }).ToListAsync();

            var items = gpsMapVin.Select(g =>
            {
                var r = tblReturn.FirstOrDefault(x => x.VINReal == g.VINReal);         // `left join #tbl_Return`
                var p = pdis.FirstOrDefault(x => x.VIN == g.VINReal);                  // `left join PDI_VIN`
                var m = p is null ? null : models.FirstOrDefault(x => x.ModelCode == p.ModelCode);
                var c = p is null ? null : colors.FirstOrDefault(x => x.ModelCode == p.ModelCode && x.ColorCode == p.ColorCode);
                var s = p is null ? null : specs.FirstOrDefault(x => x.SpecCode == p.SpecCode);
                return new
                {
                    gpsDvNo = g.GPSNo,
                    vin = g.VINReal,
                    finishDTime = p?.FinishDTime,
                    // `case when f.GPSNo is null then '' else t.MapDateTime end` â€” khĂ´ng cĂ³ GPS â‡’ Ä‘á»ƒ TRá»NG.
                    mapDateTime = g.GPSNo is null ? null : r?.MapDateTime,
                    modelCode = p?.ModelCode, modelName = m?.ModelName,
                    colorCode = p?.ColorCode, colorExtName = c?.ColorExtName, colorExtNameVN = c?.ColorExtNameVN,
                    specCode = p?.SpecCode,
                    specDescription = s?.SpecDesc     // nguá»“n `Mst_CarSpec.SpecDescription` â†” MiniHTC `CarSpec.SpecDesc`
                };
            }).ToList();

            return Results.Ok(new
            {
                count = items.Count, items,
                mmsRows = mnf.Count,
                note = items.Count == 0 ? "KhĂ´ng cĂ³ káº¿t quáº£ nĂ o phĂ¹ há»£p Ä‘iá»u kiá»‡n tĂ¬m kiáº¿m" : null   // Nonsense.MESS_NOTFOUND_RESULT
            });
        }).RequireAuthorization();


        // ===== Äá» nghá»‹ giao há»“ sÆ¡ (ReqInvoice â€” port 1:1 FrmNewRDInvoice, 2010.HTC/Sales/Redeem) =====
        // â›” Há»¢P NHáº¤T THá»°C THá»‚ SONG TRĂ™NG (ca thá»© 3, #56): `/api/reqinvoices` trÆ°á»›c Ä‘Ă¢y ghi vĂ o bá»™
        // `ReqInvoice`/`ReqInvoiceDtl` RIĂNG, trong khi `/api/redeeminvoicerequests` ghi vĂ o
        // `RedeemInvoiceRequest`/`RedeemInvoiceRequestLine` â€” **cĂ¹ng báº£ng nguá»“n `RD_ReqInvoice`**.
        app.MapGet("/api/reqinvoices", async (AppDbContext db, ITenantContext t, string? status) =>
        {
            var qy = db.RedeemInvoiceRequests.Where(r => r.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(status)) qy = qy.Where(r => r.Status == status);
            var items = await qy.OrderByDescending(r => r.Id).Take(500).Select(r => new
            {
                reqIVNo = r.ReqRDInvoiceNo, r.Status, r.CreatedAt, r.ApprovedDate, r.ApprovedBy, r.Note, r.DealerCode,   // #1269 Â§12
                r.CreatedDate, r.VinCount, r.CreatedBy, r.LogLUDateTime, r.LogLUBy,   // #1336 Â§12
                cars = db.RedeemInvoiceRequestLines.Count(c => c.OrgId == t.OrgId && c.RequestId == r.Id),
                carsPending = db.RedeemInvoiceRequestLines.Count(c => c.OrgId == t.OrgId && c.RequestId == r.Id && c.RDReqIvDtlStatus == "P"),
            }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapPost("/api/reqinvoices", async (
            ReqInvoiceDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var cars = (dto.Cars ?? new()).Where(c => !string.IsNullOrWhiteSpace(c.VIN)).ToList();
            if (cars.Count == 0) return Results.BadRequest(new { error = "VIN khĂ´ng Ä‘á»ƒ trá»‘ng." });
            var dupe = cars.GroupBy(c => c.VIN.Trim().ToUpperInvariant()).FirstOrDefault(g => g.Count() > 1);
            if (dupe != null) return Results.BadRequest(new { error = $"VIN {dupe.Key} bá»‹ trĂ¹ng!" });

            var no = "RIV" + DateTime.Now.ToString("yyMMddHHmmss");
            var h = new RedeemInvoiceRequest
            {
                OrgId = t.OrgId, ReqRDInvoiceNo = no, CreatedDate = DateTime.Now, CreatedAt = DateTime.Now,
                VinCount = cars.Count, Status = "P",     // TConst.Stage.Pending (Biz.HTC.WH.cs:127385)
                CreatedBy = user.Identity?.Name ?? "system", Note = dto.Note, DealerCode = dto.DealerCode,   // #1269 SUA BUG THAT: cum song sinh /api/redeeminvoicerequests da co Note/DealerCode, cum nay (dung chung bang, #56) chua tung noi day
            };
            db.RedeemInvoiceRequests.Add(h); await db.SaveChangesAsync();
            foreach (var c in cars)
                db.RedeemInvoiceRequestLines.Add(new RedeemInvoiceRequestLine
                {
                    OrgId = t.OrgId, RequestId = h.Id, VIN = c.VIN.Trim().ToUpperInvariant(),
                    ReqType = string.IsNullOrWhiteSpace(c.TypeRDReqIv) ? "DEALER" : c.TypeRDReqIv.Trim().ToUpperInvariant(),
                    RDReqIvDtlStatus = "P",              // nguá»“n táº¡o dĂ²ng á»Ÿ Pending (Biz.HTC.WH.cs:127423)
                    HTCInvoiceNo = c.HTCInvoiceNo, InvoiceNoFactory = c.InvoiceNoFactory, TCGInvoiceNo = c.TCGInvoiceNo,
                });
            await db.SaveChangesAsync();
            return Results.Ok(new { reqIVNo = h.ReqRDInvoiceNo, cars = cars.Count, status = h.Status, message = "Táº¡o Ä‘á» nghá»‹ giao há»“ sÆ¡ thĂ nh cĂ´ng" });
        }).RequireAuthorization();


        app.MapGet("/api/reqinvoices/{no}/cars", async (string no, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim().ToUpperInvariant();
            var h = await db.RedeemInvoiceRequests.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.ReqRDInvoiceNo.ToUpper() == no);
            if (h is null) return Results.NotFound(new { no });
            var cars = await db.RedeemInvoiceRequestLines.Where(c => c.OrgId == t.OrgId && c.RequestId == h.Id)
                .Select(c => new { c.VIN, c.CarId, typeRDReqIv = c.ReqType, typeRDReqIvView = c.ReqType == "BANKBL" ? "NgĂ¢n hĂ ng BL" : c.ReqType == "BANKLC" ? "NgĂ¢n hĂ ng LC" : "Äáº¡i lĂ½", c.RDReqIvDtlStatus, c.DealerCode,
                    c.MortageBankCode, c.ApprovedDate, c.ApprovedBy, c.Remark,
                    c.HTCInvoiceNo, c.InvoiceNoFactory, c.TCGInvoiceNo }).ToListAsync();
            return Results.Ok(new { reqIVNo = h.ReqRDInvoiceNo, h.CreatedDate, h.DealerCode, h.Note, h.VinCount, h.Status, h.CreatedBy, h.CreatedAt,
                h.ApprovedDate, h.ApprovedBy, h.LogLUDateTime, h.LogLUBy, count = cars.Count, cars });   // #1419 Â§12
        }).RequireAuthorization();


        // đŸ”´ DUYá»†T GIAO Há»’ SÆ  THEO Tá»ªNG VIN â€” Ä‘Ăºng chiá»u nguá»“n (Biz.HTC.WH.cs:128108-128142).
        // Comment nguyĂªn vÄƒn cá»§a nguá»“n: "Náº¿u Dtl Ä‘Ă£ Ä‘Æ°á»£c duyá»‡t háº¿t thĂ¬ chuyá»ƒn tráº¡ng thĂ¡i Mng".
        // â ï¸ KHĂC Ä‘á» nghá»‹ giáº£i cháº¥p (#55): á»Ÿ Ä‘Ă¢y nguá»“n KHĂ”NG ghi Ä‘Ă¨ MortageBankCode = "HTC.HO".
        app.MapPost("/api/reqinvoices/{no}/approve-vin", async (
            string no, string vin, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            no = no.Trim().ToUpperInvariant();
            var v = (vin ?? "").Trim().ToUpperInvariant();
            if (v.Length == 0) return Results.BadRequest(new { error = "ChÆ°a chá»n VIN cáº§n duyá»‡t." });
            var h = await db.RedeemInvoiceRequests.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.ReqRDInvoiceNo.ToUpper() == no);
            if (h is null) return Results.NotFound(new { no });
            var line = await db.RedeemInvoiceRequestLines
                .FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.RequestId == h.Id && x.VIN != null && x.VIN.ToUpper() == v);
            if (line is null) return Results.NotFound(new { no, vin = v });
            if (line.RDReqIvDtlStatus != "P")
                return Results.BadRequest(new { error = $"DĂ²ng VIN {v} Ä‘ang '{line.RDReqIvDtlStatus}', chá»‰ duyá»‡t khi 'P'." });

            var actor = user.Identity?.Name ?? "system";
            var now = DateTime.Now;
            line.RDReqIvDtlStatus = "A"; line.ApprovedDate = now; line.ApprovedBy = actor;

            var stillPending = await db.RedeemInvoiceRequestLines
                .CountAsync(x => x.OrgId == t.OrgId && x.RequestId == h.Id && x.RDReqIvDtlStatus == "P" && x.Id != line.Id);
            if (stillPending == 0) { h.Status = "A"; h.ApprovedDate = now; h.ApprovedBy = actor; }

            await db.SaveChangesAsync();
            return Results.Ok(new { reqIVNo = h.ReqRDInvoiceNo, vin = v, lineStatus = line.RDReqIvDtlStatus,
                headerStatus = h.Status, remainingPending = stillPending });
        }).RequireAuthorization();


        app.MapGet("/api/reqinvoices/statuses", () => Results.Ok(new
        {
            statuses = new[] {
                new { code = "P", name = "Chá» duyá»‡t" },
                new { code = "A", name = "ÄĂ£ duyá»‡t" },
                new { code = "R", name = "Tá»« chá»‘i" } },
            reqTypes = new[] {
                new { code = "DEALER", name = "Äáº¡i lĂ½" },
                new { code = "BANKBL", name = "NgĂ¢n hĂ ng báº£o lĂ£nh" },
                new { code = "BANKLC", name = "NgĂ¢n hĂ ng LC" } },
            note = "Header lĂ  giĂ¡ trá»‹ DáºªN XUáº¤T: chá»‰ 'A' khi má»i dĂ²ng VIN Ä‘Ă£ duyá»‡t.",
        })).RequireAuthorization();


        // ===== Há»£p Ä‘á»“ng Ä‘áº¡i lĂ½ (DealerContract/DC â€” port 1:1 FrmNewDC/FrmMngDC, 2010.HTC/Sales/Contract) =====
        app.MapGet("/api/dealercontracts", async (AppDbContext db, ITenantContext t, string? status, string? dealer) =>
        {
            var q = db.DealerContracts.Where(c => c.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(status)) q = q.Where(c => c.Status == status);
            if (!string.IsNullOrWhiteSpace(dealer)) q = q.Where(c => c.DealerCode == dealer);
            var items = await q.OrderByDescending(c => c.Id).Take(500).Select(c => new
            {
                c.DealerContractNo, c.DealerContractNoUser, c.DealerCode, c.ContractDate, c.TotalAmount, c.Status, c.CreatedAt, c.ApprovedAt,
                c.ApprovedBy, c.Remark, c.ReceiptContractDate, c.DealerContractRoot,   // #1724 Â§12
                cars = db.DealerContractDetails.Count(l => l.OrgId == t.OrgId && l.DealerContractId == c.Id)
            }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapPost("/api/dealercontracts", async (DealerContractDto dto, AppDbContext db, ITenantContext t) =>
        {
            if (string.IsNullOrWhiteSpace(dto.DealerCode)) return Results.BadRequest(new { error = "Cáº§n mĂ£ Ä‘áº¡i lĂ½." });
            var cars = (dto.Cars ?? new()).Where(c => !string.IsNullOrWhiteSpace(c.CarId)).ToList();
            if (cars.Count == 0) return Results.BadRequest(new { error = "Cáº§n Ă­t nháº¥t 1 xe." });
            var dupe = cars.GroupBy(c => c.CarId.Trim().ToUpperInvariant()).FirstOrDefault(g => g.Count() > 1);
            if (dupe != null) return Results.BadRequest(new { error = $"Xe {dupe.Key} bá»‹ trĂ¹ng!" });
            var no = string.IsNullOrWhiteSpace(dto.DealerContractNo) ? "DC" + DateTime.Now.ToString("yyMMddHHmmss") : dto.DealerContractNo.Trim();
            if (await db.DealerContracts.AnyAsync(c => c.OrgId == t.OrgId && c.DealerContractNo == no))
                return Results.BadRequest(new { error = $"Sá»‘ HÄ {no} Ä‘Ă£ tá»“n táº¡i!" });
            var total = cars.Sum(c => c.UnitPrice);
            var c2 = new DealerContract { OrgId = t.OrgId, DealerContractNo = no, DealerContractNoUser = dto.DealerContractNoUser, DealerCode = dto.DealerCode.Trim().ToUpperInvariant(), ContractDate = dto.ContractDate, TotalAmount = total, Status = "P" };
            db.DealerContracts.Add(c2); await db.SaveChangesAsync();
            foreach (var c in cars)
                db.DealerContractDetails.Add(new DealerContractDetail { OrgId = t.OrgId, DealerContractId = c2.Id,
                    // đŸ”´ #123 parity: nguá»“n khoĂ¡ dĂ²ng báº±ng Sá» há»£p Ä‘á»“ng (CT_DealerContractDetail.DealerContractNo)
                    //    vĂ  cĂ³ tráº¡ng thĂ¡i DĂ’NG riĂªng, Ä‘áº·t "P" khi táº¡o (Biz.HTC.WH.cs:30965-30968).
                    DealerContractNo = c2.DealerContractNo, ContractDetailStatus = "P", CarId = c.CarId.Trim().ToUpperInvariant(), UnitPrice = c.UnitPrice });
            await db.SaveChangesAsync();
            return Results.Ok(new { c2.DealerContractNo, cars = cars.Count, total });
        }).RequireAuthorization();


        app.MapGet("/api/dealercontracts/{no}/cars", async (string no, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim();
            var c = await db.DealerContracts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DealerContractNo == no);
            if (c is null) return Results.NotFound(new { no });
            var cars = await db.DealerContractDetails.Where(l => l.OrgId == t.OrgId && l.DealerContractId == c.Id)
                .Select(l => new { l.DealerContractNo, l.CarId, l.UnitPrice, l.ContractDetailStatus }).ToListAsync();
            return Results.Ok(new { c.DealerContractNo, c.DealerContractNoUser, c.DealerCode, c.ContractDate, c.TotalAmount, c.Status, c.CreatedAt, c.ApprovedAt,
                c.ApprovedBy, c.Remark, c.ReceiptContractDate,   // #1379 Â§12
                c.DealerContractRoot,   // #1724 Â§12
                count = cars.Count, cars });
        }).RequireAuthorization();


        // đŸ”´ DUYá»†T / Tá»ª CHá»I / HUá»¶ â€” `ContractDealerContractApprove_New201811119` (Biz.HTC.WH.cs:31068) vĂ 
        // `ContractDealerContractCancel_New20181119` (31350).
        // â ï¸ **Guard KHĂC NHAU giá»¯a hai hĂ nh Ä‘á»™ng** (Ä‘Ăºng nguá»“n, khĂ´ng sáº¯p láº¡i cho "há»£p lĂ½"):
        //    Â· duyá»‡t/tá»« chá»‘i vĂ o tá»« **"P"** â†’ "A" / "R";
        //    Â· **HUá»¶ vĂ o tá»« "A"** â†’ "C" â€” tá»©c chá»‰ huá»· Ä‘Æ°á»£c há»£p Ä‘á»“ng **ÄĂƒ DUYá»†T**, khĂ´ng huá»· há»£p Ä‘á»“ng Ä‘ang chá».
        // â ï¸ Cáº£ hai Ä‘á»u ghi `Remark` vĂ  **dĂ¹ng CHUNG cáº·p cá»™t** `ApprovedDate`/`ApprovedBy` (ká»ƒ cáº£ khi huá»·).
        // â ï¸ Nguá»“n cĂ²n cho **sá»­a `DealerContractNoUser` vĂ  `ContractDate` ngay trong bÆ°á»›c duyá»‡t**.
        app.MapPost("/api/dealercontracts/{no}/{action}", async (string no, string action, DealerContractActionDto? dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            if (action is not ("approve" or "reject" or "cancel")) return Results.BadRequest(new { error = "action = approve|reject|cancel" });
            no = no.Trim();
            var c = await db.DealerContracts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DealerContractNo == no);
            if (c is null) return Results.NotFound(new { no });
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var now = DateTime.Now;
            if (action == "cancel")
            {
                if (c.Status != "A") return Results.BadRequest(new { error = "Chá»‰ huá»· Ä‘Æ°á»£c há»£p Ä‘á»“ng Ä‘Ă£ duyá»‡t (A)." });
                c.Status = "C";
            }
            else
            {
                if (c.Status != "P") return Results.BadRequest(new { error = "Chá»‰ duyá»‡t/tá»« chá»‘i há»£p Ä‘á»“ng Ä‘ang chá» duyá»‡t (P)." });
                c.Status = action == "approve" ? "A" : "R";
                // Nguá»“n cho sá»­a hai trÆ°á»ng nĂ y ngay lĂºc duyá»‡t.
                if (!string.IsNullOrWhiteSpace(dto?.DealerContractNoUser)) c.DealerContractNoUser = dto!.DealerContractNoUser!.Trim();
                if (dto?.ContractDate is not null) c.ContractDate = dto.ContractDate;
            }
            c.Remark = dto?.Remark; c.ApprovedAt = now; c.ApprovedBy = who;
            await db.SaveChangesAsync();
            return Results.Ok(new { c.DealerContractNo, status = c.Status });
        }).RequireAuthorization();


        // đŸ”´ Cáº¬P NHáº¬T NGĂ€Y NHáº¬N Há»¢P Äá»’NG â€” `ContractDealerContractUpdate_New20181119` (31556).
        // Guard tráº¡ng thĂ¡i **"A,P,F"** â€” cháº¥p nháº­n cáº£ **"F"**, tráº¡ng thĂ¡i mĂ  port cÅ© khĂ´ng há» cĂ³;
        // vĂ  **KHĂ”NG** cho sá»­a khi há»£p Ä‘á»“ng Ä‘Ă£ huá»· ("C").
        app.MapPost("/api/dealercontracts/{no}/receipt", async (string no, DealerContractReceiptDto dto, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim();
            var c = await db.DealerContracts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DealerContractNo == no);
            if (c is null) return Results.NotFound(new { no });
            if (c.Status is not ("A" or "P" or "F"))
                return Results.BadRequest(new { error = $"Há»£p Ä‘á»“ng á»Ÿ tráº¡ng thĂ¡i '{c.Status}' â€” chá»‰ cáº­p nháº­t Ä‘Æ°á»£c khi P, A hoáº·c F." });
            c.ReceiptContractDate = dto.ReceiptContractDate;
            await db.SaveChangesAsync();
            return Results.Ok(new { c.DealerContractNo, c.ReceiptContractDate, status = c.Status });
        }).RequireAuthorization();


        // đŸ”´ #1724 Cáº¬P NHáº¬T Sá» HÄ Gá»C â€” `ContractDealerContractUpdate_DealerContractRoot` (Biz.HTC.Contract.cs:
        // 1498-1579), hiá»ƒn thá»‹ `FrmContractReportForDealer.cs:82` (`txtContractNoOld`). Nguá»“n khĂ´ng giá»›i háº¡n
        // tráº¡ng thĂ¡i khi sá»­a cá»™t nĂ y â€” cho sá»­a Ä‘á»™c láº­p vá»›i luá»“ng duyá»‡t/huá»·.
        app.MapPost("/api/dealercontracts/{no}/root", async (string no, DealerContractRootDto dto, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim();
            var c = await db.DealerContracts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DealerContractNo == no);
            if (c is null) return Results.NotFound(new { no });
            c.DealerContractRoot = dto.DealerContractRoot;
            await db.SaveChangesAsync();
            return Results.Ok(new { c.DealerContractNo, c.DealerContractRoot });
        }).RequireAuthorization();


        // ===== Há»£p Ä‘á»“ng Ä‘áº¡i lĂ½ DMS40 kĂ½ 2 bĂªn (DmsDealerContract â€” port 1:1 FrmDMS40_CT_DealerContractHTC_New, 2010.HTC/Sales/DMS40) =====
        // ===== #5824 TĂŒM Há»¢P Äá»’NG Äáº I LĂ DMS40 â€” PHĂA NGĂ‚N HĂ€NG â€” `FrmMngBankDMS40_CT_DealerContract` =====
        // Trace: menu sá»‘ng `FrmBankMain.cs:334` â†’ `btnSearch_Click` gá»i `strWhereClause(...)` dá»±ng WHERE RAW rá»“i
        //   `dms40_CT_DealerContractService.DMS40_CT_DealerContractMaster_Get(strWhere, CheckWH)` â†’ WS
        //   `DMS40_CT_DealerContract_Get`/`_Get_WH` (TERP.WSHTC.64/WSHTC.asmx.cs:66859, báº£n LIVE, khĂ´ng pháº£i
        //   `.Rel.`/`- Copy.cs`) â†’ biz `DMS40_CT_DealerContract_Get_New20181119` (Biz.HTC.WH.cs:79586) â†’
        //   `DMS40_CT_DealerContract_GetX` (:79848) â€” SQL raw `select ... from DMS40_CT_DealerContract ctdc
        //   inner join Mst_Dealer md on ... (BUPattern) left join DMS40_CT_DealerContractDetail ctdcdt on
        //   ctdc.DlrCtrNo = ctdcdt.DlrCtrNo` rá»“i ná»‘i `zzzzClauseWhere_strFilterWhereClause` â€” WHERE lĂ  CHUá»–I THĂ” do
        //   WinForm tá»± dá»±ng (khĂ´ng qua BuildWhere allow-list), nĂªn cĂ¡c cá»™t filter dÆ°á»›i Ä‘Ă¢y láº¥y ÄĂNG theo
        //   `strWhereClause`/`strWhereClauseDetail` (dĂ²ng 503-666 file WinForm), khĂ´ng suy Ä‘oĂ¡n.
        // Route CÅ¨ (`status`/`dealer`) Ä‘Ă£ cĂ³ trÆ°á»›c #5824 nhÆ°ng CHÆ¯A Ä‘á»§ bá»™ lá»c mĂ n ngĂ¢n hĂ ng â€” bá»• sung filter,
        // KHĂ”NG Ä‘á»•i ngá»¯ nghÄ©a 2 tham sá»‘ cÅ© (Ä‘á»•i tĂªn sáº½ phĂ¡ caller khĂ¡c Ä‘ang dĂ¹ng `status`/`dealer` exact-match).
        // đŸ”´ PHĂT HIá»†N â€” Máº¶C Äá»NH TRáº NG THĂI khi `dlrctrstatus` bá» trá»‘ng: nguá»“n KHĂ”NG tráº£ háº¿t, mĂ  tá»± thĂªm
        //   `(DlrCtrStatus = 'S' or DlrCtrStatus = 'AJ')` (dĂ²ng 569-582) â€” chá»‰ há»£p Ä‘á»“ng ÄĂ£ kĂ½/ÄĂ£ Ä‘iá»u chá»‰nh.
        //   Máº·c Ä‘á»‹nh nĂ y CHá»ˆ thuá»™c mĂ n ngĂ¢n hĂ ng (xĂ¢y á»Ÿ WinForm, khĂ´ng náº±m trong biz dĂ¹ng chung), cĂ¡c mĂ n khĂ¡c
        //   gá»i cĂ¹ng biz tá»± dá»±ng WHERE riĂªng khĂ´ng cĂ³ máº·c Ä‘á»‹nh nĂ y â€” nĂªn KHĂ”NG Ä‘á»•i default cá»§a route cÅ©, mĂ 
        //   `status` nay nháº­n CSV (vd. "S,AJ"); FE mĂ n ngĂ¢n hĂ ng PHáº¢I tá»± truyá»n "S,AJ" khi dropdown rá»—ng Ä‘á»ƒ khá»›p 1:1.
        // đŸ“Œ Ná»¢: scope `Mst_Dealer.BUCode like @strBUPatternOfUser` (ability-of-user theo BU) trong nguá»“n â€”
        //   Mini chá»‰ cĂ³ tenant OrgId, khĂ´ng cĂ³ khĂ¡i niá»‡m BUPattern/ability-of-user per-user á»Ÿ route nĂ y; ghi ná»£,
        //   khĂ´ng bá»‹a logic BU giáº£.
        // âª `contractdatefrom/to` KHĂ”NG Ä‘Æ°á»£c cá»™ng giá» (so sĂ¡nh tháº³ng chuá»—i ngĂ y), trong khi `createdfrom/to`
        //   CĂ“ cá»™ng " 00:00:00"/" 23:59:59" â€” lá»‡ch quy Æ°á»›c tháº­t cá»§a nguá»“n, giá»¯ nguyĂªn (khĂ´ng pháº£i lá»—i port).
        app.MapGet("/api/dmsdealercontracts", async (AppDbContext db, ITenantContext t, string? status, string? dealer,
            string? dlrctrno, string? carid, string? dlrsignstatus, string? htcsignstatus, string? bankcodemd,
            string? flagdlrctradjust, DateTime? contractdatefrom, DateTime? contractdateto,
            DateTime? createdfrom, DateTime? createdto) =>
        {
            var q = db.DmsDealerContracts.Where(c => c.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(status))
            {
                var statusList = status.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                q = q.Where(c => statusList.Contains(c.DlrCtrStatus));
            }
            if (!string.IsNullOrWhiteSpace(dealer)) q = q.Where(c => c.DealerCode == dealer);
            if (!string.IsNullOrWhiteSpace(dlrctrno)) q = q.Where(c => c.DlrCtrNo.StartsWith(dlrctrno.Trim()));
            if (!string.IsNullOrWhiteSpace(dlrsignstatus)) q = q.Where(c => c.DlrSignStatus == dlrsignstatus);
            if (!string.IsNullOrWhiteSpace(htcsignstatus)) q = q.Where(c => c.HTCSignStatus == htcsignstatus);
            if (!string.IsNullOrWhiteSpace(bankcodemd)) q = q.Where(c => c.BankCodeMD == bankcodemd);
            if (!string.IsNullOrWhiteSpace(flagdlrctradjust)) q = q.Where(c => c.FlagDlrCtrAdjust == flagdlrctradjust);
            if (contractdatefrom.HasValue) q = q.Where(c => c.ContractDate >= contractdatefrom.Value);
            if (contractdateto.HasValue) q = q.Where(c => c.ContractDate <= contractdateto.Value);
            if (createdfrom.HasValue) q = q.Where(c => c.CreateDTime >= createdfrom.Value.Date);
            if (createdto.HasValue) q = q.Where(c => c.CreateDTime <= createdto.Value.Date.AddDays(1).AddSeconds(-1));
            if (!string.IsNullOrWhiteSpace(carid))
            {
                var idPrefix = carid.Trim();
                var dlrCtrNosWithCar = db.DmsDealerContractDtls.Where(l => l.OrgId == t.OrgId && l.CarId.StartsWith(idPrefix)).Select(l => l.DlrCtrNo);
                q = q.Where(c => dlrCtrNosWithCar.Contains(c.DlrCtrNo));
            }
            var items = await q.OrderByDescending(c => c.Id).Take(500)
                .Select(c => new { c.DlrCtrNo, c.DealerCode, c.ContractDate, c.DlrSignStatus, c.HTCSignStatus, c.DlrCtrStatus, c.CreatedAt, c.DlrApprDTime, c.HTCAppr2DTime, c.BankCodeMD, c.FlagDlrCtrAdjust, c.DlrCtrNoParent,
                    c.HTCAppr1DTime, c.HTCAppr1By, c.HTCAppr2By, c.DlrApprBy, c.RejectDTime, c.RejectBy, c.FilePath, c.Remark, c.LogLUDateTime, c.LogLUBy,
                    c.DCPType, c.TotalAmount, c.CreateDTime, c.CreateBy, c.LUDTime, c.LUBy,
                    c.PMTermNo, c.DepositPercent, c.GuaranteePercent, c.GuaranteeDays, c.DepositDutyEndDays, c.GuaranteeEndDays,
                    c.CancelDTime, c.CancelBy,   // #1240 Â§12
                    lines = db.DmsDealerContractDtls.Count(l => l.OrgId == t.OrgId && l.DlrCtrNo == c.DlrCtrNo) }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        // Chá»n ngĂ¢n hĂ ng phĂ¡t hĂ nh báº£o lĂ£nh MD (port 1:1 FrmDMS40_SelectedBankMD btnApply_Click) â€” chá»‰ khi chÆ°a chá»n NH (BankCodeMD rá»—ng).
        app.MapGet("/api/dmsdealercontracts/{no}", async (string no, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim();
            var c = await db.DmsDealerContracts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DlrCtrNo == no);
            if (c is null) return Results.NotFound(new { no });
            return Results.Ok(new {
                c.DlrCtrNo, c.DealerCode, c.ContractDate, c.DlrSignStatus, c.HTCSignStatus, c.DlrCtrStatus, c.CreatedAt,
                c.DlrApprDTime, c.DlrApprBy, c.HTCAppr1DTime, c.HTCAppr1By, c.HTCAppr2DTime, c.HTCAppr2By,
                c.BankCodeMD, c.FlagDlrCtrAdjust, c.DlrCtrNoParent, c.RejectDTime, c.RejectBy, c.FilePath, c.Remark,
                c.LogLUDateTime, c.LogLUBy, c.DCPType, c.TotalAmount, c.CreateDTime, c.CreateBy, c.LUDTime, c.LUBy,
                c.PMTermNo, c.DepositPercent, c.GuaranteePercent, c.GuaranteeDays, c.DepositDutyEndDays, c.GuaranteeEndDays,
                c.CancelDTime, c.CancelBy
            });
        }).RequireAuthorization();


        // #164: Ä‘á»c dĂ²ng há»£p Ä‘á»“ng Ä‘áº¡i lĂ½ DMS40 (`DMS40_CT_DealerContractDetail`).
        app.MapGet("/api/dmsdealercontracts/{no}/lines", async (string no, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim();
            var c = await db.DmsDealerContracts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DlrCtrNo == no);
            if (c is null) return Results.NotFound(new { no });
            var lines = await db.DmsDealerContractDtls.Where(l => l.OrgId == t.OrgId && l.DlrCtrNo == no)
                .Select(l => new { l.CarId, l.OriginNo, l.ProductionYear, l.UnitPrice, l.ApprovedDate,
                    l.DlrCtrStatusDtl, l.FlagDepositPmt, l.Remark, l.LogLUDateTime, l.LogLUBy }).ToListAsync();
            // Hiá»‡n luĂ´n dáº¥u váº¿t mĂ  bÆ°á»›c duyá»‡t cáº¥p 2 Ä‘á»ƒ láº¡i TRĂN XE (`Car_Car.FlagDealerContractDMS40`/`DlrCtrNo`).
            var carIds = lines.Select(l => l.CarId).ToList();
            var cars = await db.CarVinMasters.Where(v => v.OrgId == t.OrgId && carIds.Contains(v.VIN))
                .Select(v => new { v.VIN, v.DlrCtrNo, v.FlagDealerContractDMS40, v.LogLUDateTime, v.LogLUBy }).ToListAsync();
            return Results.Ok(new { c.DlrCtrNo, c.DealerCode, c.ContractDate, c.DlrCtrStatus, c.HTCSignStatus, c.DlrSignStatus, c.DlrApprDTime, c.DlrApprBy, c.FilePath, c.Remark, c.CreatedAt,   // #1429 Â§12
                c.HTCAppr1DTime, c.HTCAppr1By, c.HTCAppr2DTime, c.HTCAppr2By, c.BankCodeMD, c.FlagDlrCtrAdjust, c.DlrCtrNoParent, c.RejectDTime, c.RejectBy,
                c.DCPType, c.TotalAmount, c.CreateDTime, c.CreateBy, c.LUDTime, c.LUBy,
                c.PMTermNo, c.DepositPercent, c.GuaranteePercent, c.GuaranteeDays, c.DepositDutyEndDays, c.GuaranteeEndDays,
                c.CancelDTime, c.CancelBy, c.LogLUDateTime, c.LogLUBy,
                count = lines.Count, lines, cars });
        }).RequireAuthorization();


        // ===== #184 Sá»¬A há»£p Ä‘á»“ng Ä‘áº¡i lĂ½ DMS40 â€” `DMS40_CT_DealerContract_Update_New20200130` =====
        // Nguá»“n: `TERP.BizHTC/DMS40/0.34.Contract.cs:3486` (csproj 125).
        // BÆ¯á»C 3B: md5 Cáº¢ FILE `e2f3680f` KHá»P 2 mĂ¡y. TWIN: cĂ³ á»Ÿ Cáº¢ HAI bit, cĂ¹ng báº£n `_New20200130`.
        // ÄĂ£ liá»‡t kĂª ranh giá»›i hĂ m trÆ°á»›c khi Ä‘á»c: 3486 â†’ 3783 (hĂ m káº¿ tiáº¿p `_UpdateBankCodeMDAndSendMail` á»Ÿ 3784).
        //
        // đŸ”´ CĂ¡ch tĂ¬m ra: biáº¿n mĂ´-tip field-mask (#183) thĂ nh phĂ©p quĂ©t â€” `grep -rl "Ft_Cols_Upd"` toĂ n biz ra
        //    **36 hĂ m** dĂ¹ng cÆ¡ cháº¿ nĂ y. ÄĂ¢y lĂ  hĂ m thá»© hai Ä‘Æ°á»£c port, vĂ  lĂ  lá»‡nh cĂ²n thiáº¿u cá»§a cá»¥m
        //    `DMS40_CT_DealerContract` (bá» máº·t WS 16 lá»‡nh, #164â€“#166 Ä‘Ă£ Ä‘Ă³ng 6 cáº·p `_X`/`_XAdjust`).
        //
        // đŸ”´ FIELD-MASK vá»›i **HAI** cá»™t (khĂ¡c #183 chá»‰ má»™t):
        //    `bUpd_BankCodeMD = mask.Contains("DMS40_CT_DealerContract.BankCodeMD".ToUpper())`
        //    `bUpd_FilePath   = mask.Contains("DMS40_CT_DealerContract.FilePath".ToUpper())`
        //    Chá»‰ cá»™t cĂ³ trong mask má»›i vĂ o `alColumnEffective`; `LogLUDateTime`/`LogLUBy` **luĂ´n** Ä‘Æ°á»£c ghi.
        //
        // đŸ”´ GUARD THEO Cá»˜T â€” chá»‰ cháº¡y khi `bUpd_BankCodeMD`, gá»“m Bá»N lá»›p:
        //    1. `CheckDB(..., DlrSignStatus=Approved, HTCSignStatus=Approved2, DlrCtrStatus=Signed)`
        //       â‡’ chá»‰ gĂ¡n ngĂ¢n hĂ ng báº£o lĂ£nh MD cho há»£p Ä‘á»“ng **Ä‘Ă£ kĂ½ Ä‘á»§ hai bĂªn vĂ  Ä‘Ă£ á»Ÿ tráº¡ng thĂ¡i ÄĂ£ kĂ½**;
        //    2. `Update_InvalidExistBankCodeMD` â€” há»£p Ä‘á»“ng **Ä‘Ă£ cĂ³** `BankCodeMD` thĂ¬ CHáº¶N
        //       (muá»‘n Ä‘á»•i pháº£i qua biĂªn báº£n huá»· NH báº£o lĂ£nh, xem #182);
        //    3. `Mst_BankDealer_CheckDB(..., FlagActive, FlagBankGrt)` â€” ngĂ¢n hĂ ng pháº£i tá»“n táº¡i, cĂ²n hoáº¡t Ä‘á»™ng
        //       vĂ  **Ä‘Æ°á»£c phĂ©p báº£o lĂ£nh**;
        //    4. `Update_ExistCancelMinutesNoNotCancel` â€” náº¿u há»£p Ä‘á»“ng cĂ²n **biĂªn báº£n huá»· chÆ°a á»Ÿ tráº¡ng thĂ¡i huá»·**
        //       thĂ¬ CHáº¶N (khĂ´ng gĂ¡n NH má»›i khi tiáº¿n trĂ¬nh huá»· Ä‘ang dá»Ÿ).
        //    â‡’ NhĂ¡nh `bUpd_FilePath` KHĂ”NG cĂ³ guard nĂ o â€” sá»­a file lĂºc nĂ o cÅ©ng Ä‘Æ°á»£c.
        app.MapPost("/api/dmsdealercontracts/{no}/update", async (string no, DealerContractUpdateDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            no = no.Trim();
            var c = await db.DmsDealerContracts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DlrCtrNo == no);
            if (c is null) return Results.NotFound(new { no });

            var mask = (dto.FtColsUpd ?? "").ToUpperInvariant();
            var updBank = mask.Contains("DMS40_CT_DEALERCONTRACT.BANKCODEMD");
            var updFile = mask.Contains("DMS40_CT_DEALERCONTRACT.FILEPATH");

            if (updBank)
            {
                // (1) ba trá»¥c pháº£i Ä‘á»§
                if (c.DlrSignStatus != "A" || c.HTCSignStatus != "A2" || c.DlrCtrStatus != "S")
                    return Results.BadRequest(new { error = $"Chá»‰ gĂ¡n ngĂ¢n hĂ ng báº£o lĂ£nh MD cho há»£p Ä‘á»“ng Ä‘Ă£ kĂ½ Ä‘á»§ (Ä‘ang: Ä‘áº¡i lĂ½ '{c.DlrSignStatus}', bĂªn A '{c.HTCSignStatus}', há»£p Ä‘á»“ng '{c.DlrCtrStatus}')." });
                // (2) Ä‘Ă£ cĂ³ NH thĂ¬ cháº·n â€” muá»‘n Ä‘á»•i pháº£i qua biĂªn báº£n huá»· NH báº£o lĂ£nh
                if (!string.IsNullOrWhiteSpace(c.BankCodeMD))
                    return Results.BadRequest(new { error = $"Há»£p Ä‘á»“ng Ä‘Ă£ cĂ³ ngĂ¢n hĂ ng báº£o lĂ£nh '{c.BankCodeMD}' â€” muá»‘n Ä‘á»•i pháº£i láº­p biĂªn báº£n huá»· NH báº£o lĂ£nh trÆ°á»›c.", bankCodeMD = c.BankCodeMD });
                // (3) ngĂ¢n hĂ ng pháº£i tá»“n táº¡i, cĂ²n hoáº¡t Ä‘á»™ng vĂ  ÄÆ¯á»¢C PHĂ‰P Báº¢O LĂƒNH
                var bank = (dto.BankCodeMD ?? "").Trim().ToUpperInvariant();
                if (bank.Length == 0) return Results.BadRequest(new { error = "ChÆ°a chá»n ngĂ¢n hĂ ng báº£o lĂ£nh MD." });
                var bd = await db.DealerBanks.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.BankCode == bank && x.DealerCode == c.DealerCode);
                if (bd is null) return Results.BadRequest(new { error = $"NgĂ¢n hĂ ng {bank} khĂ´ng thuá»™c danh sĂ¡ch cá»§a Ä‘áº¡i lĂ½ {c.DealerCode}.", bankCode = bank });
                if (bd.FlagActive != "1") return Results.BadRequest(new { error = $"NgĂ¢n hĂ ng {bank} Ä‘Ă£ ngá»«ng hoáº¡t Ä‘á»™ng.", bankCode = bank });
                if (bd.FlagBankGrt != "1") return Results.BadRequest(new { error = $"NgĂ¢n hĂ ng {bank} khĂ´ng Ä‘Æ°á»£c phĂ©p báº£o lĂ£nh.", bankCode = bank });
                // (4) cĂ²n biĂªn báº£n huá»· NH chÆ°a á»Ÿ tráº¡ng thĂ¡i huá»· â‡’ cháº·n
                var pending = await db.DmsCancelMinutesSet
                    .Where(x => x.OrgId == t.OrgId && x.DlrCtrNo == no && x.CancelMinutesStatus != "C")
                    .Select(x => new { x.CancelMinutesNo, x.CancelMinutesStatus }).FirstOrDefaultAsync();
                if (pending is not null)
                    return Results.BadRequest(new { error = $"CĂ²n biĂªn báº£n huá»· {pending.CancelMinutesNo} á»Ÿ tráº¡ng thĂ¡i '{pending.CancelMinutesStatus}' â€” chÆ°a gĂ¡n ngĂ¢n hĂ ng má»›i Ä‘Æ°á»£c.", cancelMinutesNo = pending.CancelMinutesNo });
                // (5) cĂ²n báº£n há»£p Ä‘á»“ng Ä‘iá»u chá»‰nh chÆ°a á»Ÿ tráº¡ng thĂ¡i huá»· â‡’ cháº·n (0.34.Contract.cs:3933-3968)
                var pendingAdjust = await db.DmsDealerContracts
                    .Where(x => x.OrgId == t.OrgId && x.DlrCtrNoParent == no && x.DlrCtrStatus != "C")
                    .Select(x => new { x.DlrCtrNo, x.DlrCtrStatus }).FirstOrDefaultAsync();
                if (pendingAdjust is not null)
                    return Results.BadRequest(new { error = $"CĂ²n báº£n há»£p Ä‘á»“ng Ä‘iá»u chá»‰nh {pendingAdjust.DlrCtrNo} á»Ÿ tráº¡ng thĂ¡i '{pendingAdjust.DlrCtrStatus}' â€” chÆ°a gĂ¡n ngĂ¢n hĂ ng má»›i Ä‘Æ°á»£c.", dlrCtrNoParent = pendingAdjust.DlrCtrNo });
            }

            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var now = DateTime.Now;
            if (updFile) c.FilePath = (dto.FilePath ?? "").Trim();      // nhĂ¡nh nĂ y KHĂ”NG cĂ³ guard, Ä‘Ăºng nguá»“n
            if (updBank) c.BankCodeMD = (dto.BankCodeMD ?? "").Trim().ToUpperInvariant();
            c.LogLUDateTime = now; c.LogLUBy = who;                     // luĂ´n ghi, ká»ƒ cáº£ mask rá»—ng
            await db.SaveChangesAsync();
            return Results.Ok(new { c.DlrCtrNo, updatedBankCodeMD = updBank, updatedFilePath = updFile,
                c.BankCodeMD, c.FilePath, c.LogLUDateTime, c.LogLUBy });
        }).RequireAuthorization();


        app.MapPost("/api/dmsdealercontracts/{no}/selectbankmd", async (string no, DmsSelectBankMDDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            no = no.Trim();
            var c = await db.DmsDealerContracts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DlrCtrNo == no);
            if (c is null) return Results.NotFound(new { no });

            // Port 1:1 DMS40_CT_DealerContract_UpdateBankCodeMDAndSendMail_New20181115 (0.34.Contract.cs:3784-4013)
            if (c.DlrSignStatus != "A" || c.HTCSignStatus != "A2" || c.DlrCtrStatus != "S")
                return Results.BadRequest(new { error = $"Chá»‰ gĂ¡n ngĂ¢n hĂ ng báº£o lĂ£nh MD cho há»£p Ä‘á»“ng Ä‘Ă£ kĂ½ Ä‘á»§ (Ä‘ang: Ä‘áº¡i lĂ½ '{c.DlrSignStatus}', bĂªn A '{c.HTCSignStatus}', há»£p Ä‘á»“ng '{c.DlrCtrStatus}')." });

            if (!string.IsNullOrWhiteSpace(c.BankCodeMD))
                return Results.BadRequest(new { error = $"Há»£p Ä‘á»“ng Ä‘Ă£ cĂ³ ngĂ¢n hĂ ng báº£o lĂ£nh '{c.BankCodeMD}' â€” muá»‘n Ä‘á»•i pháº£i láº­p biĂªn báº£n huá»· NH báº£o lĂ£nh trÆ°á»›c.", bankCodeMD = c.BankCodeMD });

            var bank = (dto.BankCodeMD ?? "").Trim().ToUpperInvariant();
            if (string.IsNullOrWhiteSpace(bank)) return Results.BadRequest(new { error = "ChÆ°a chá»n ngĂ¢n hĂ ng báº£o lĂ£nh MD." });
            
            var bd = await db.DealerBanks.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.BankCode == bank && x.DealerCode == c.DealerCode);
            if (bd is null) return Results.BadRequest(new { error = $"NgĂ¢n hĂ ng {bank} khĂ´ng thuá»™c danh sĂ¡ch cá»§a Ä‘áº¡i lĂ½ {c.DealerCode}.", bankCode = bank });
            if (bd.FlagActive != "1") return Results.BadRequest(new { error = $"NgĂ¢n hĂ ng {bank} Ä‘Ă£ ngá»«ng hoáº¡t Ä‘á»™ng.", bankCode = bank });
            if (bd.FlagBankGrt != "1") return Results.BadRequest(new { error = $"NgĂ¢n hĂ ng {bank} khĂ´ng Ä‘Æ°á»£c phĂ©p báº£o lĂ£nh.", bankCode = bank });

            var pendingCancel = await db.DmsCancelMinutesSet
                .Where(x => x.OrgId == t.OrgId && x.DlrCtrNo == no && x.CancelMinutesStatus != "C")
                .Select(x => new { x.CancelMinutesNo, x.CancelMinutesStatus }).FirstOrDefaultAsync();
            if (pendingCancel is not null)
                return Results.BadRequest(new { error = $"CĂ²n biĂªn báº£n huá»· {pendingCancel.CancelMinutesNo} á»Ÿ tráº¡ng thĂ¡i '{pendingCancel.CancelMinutesStatus}' â€” chÆ°a gĂ¡n ngĂ¢n hĂ ng má»›i Ä‘Æ°á»£c.", cancelMinutesNo = pendingCancel.CancelMinutesNo });

            var pendingAdjust = await db.DmsDealerContracts
                .Where(x => x.OrgId == t.OrgId && x.DlrCtrNoParent == no && x.DlrCtrStatus != "C")
                .Select(x => new { x.DlrCtrNo, x.DlrCtrStatus }).FirstOrDefaultAsync();
            if (pendingAdjust is not null)
                return Results.BadRequest(new { error = $"CĂ²n báº£n há»£p Ä‘á»“ng Ä‘iá»u chá»‰nh {pendingAdjust.DlrCtrNo} á»Ÿ tráº¡ng thĂ¡i '{pendingAdjust.DlrCtrStatus}' â€” chÆ°a gĂ¡n ngĂ¢n hĂ ng má»›i Ä‘Æ°á»£c.", dlrCtrNoParent = pendingAdjust.DlrCtrNo });

            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            c.BankCodeMD = bank;
            c.FlagDlrCtrAdjust = dto.FlagDlrCtrAdjust == "1" ? "1" : "0";
            c.LogLUDateTime = DateTime.Now;
            c.LogLUBy = who;

            await db.SaveChangesAsync();
            return Results.Ok(new { c.DlrCtrNo, c.BankCodeMD, c.FlagDlrCtrAdjust, c.LogLUDateTime, c.LogLUBy });
        }).RequireAuthorization();


        // ===== #166 lÆ°u há»£p Ä‘á»“ng Ä‘áº¡i lĂ½ DMS40 â€” `DMS40_CT_DealerContract_SaveX_New20190404` =====
        // Nguá»“n: `TERP.BizHTC/DMS40/0.34.Contract.cs:1442` (csproj 125) â€” BÆ¯á»C 3B: md5 Cáº¢ FILE `e2f3680f` KHá»P 2 mĂ¡y.
        // ÄĂ¢y lĂ  hĂ m **UPSERT + XOĂ trong má»™t** (`objFlagIsDelete`), hoĂ n táº¥t ná»‘t cáº·p `_Save`/`_SaveAdjust`
        // â€” cáº·p thá»© 6 vĂ  cuá»‘i cĂ¹ng cá»§a cá»¥m `DMS40_CT_DealerContract` (xem #164/#165).
        app.MapPost("/api/dmsdealercontracts", async (DmsDealerContractDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var now = DateTime.Now;
            var no = string.IsNullOrWhiteSpace(dto.DlrCtrNo) ? "DLC40" + now.ToString("yyMMddHHmmss") : dto.DlrCtrNo!.Trim();
            var existing = await db.DmsDealerContracts.FirstOrDefaultAsync(c => c.OrgId == t.OrgId && c.DlrCtrNo == no);

            // ---- nhĂ¡nh XOĂ: nguá»“n `if (rows < 1 && bIsDelete) goto Done` â‡’ xoĂ¡ cĂ¡i khĂ´ng cĂ³ lĂ  THĂ€NH CĂ”NG (idempotent).
            if (dto.FlagIsDelete)
            {
                if (existing is null) return Results.Ok(new { DlrCtrNo = no, deleted = 0, note = "KhĂ´ng tá»“n táº¡i â€” nguá»“n coi lĂ  thĂ nh cĂ´ng." });
                var dead = await db.DmsDealerContractDtls.Where(l => l.OrgId == t.OrgId && l.DlrCtrNo == no).ToListAsync();
                db.DmsDealerContractDtls.RemoveRange(dead);
                db.DmsDealerContracts.Remove(existing);
                await db.SaveChangesAsync();
                return Results.Ok(new { DlrCtrNo = no, deleted = 1, lines = dead.Count });
            }

            if (string.IsNullOrWhiteSpace(dto.DealerCode)) return Results.BadRequest(new { error = "Cáº§n mĂ£ Ä‘áº¡i lĂ½." });
            var dealerCode = dto.DealerCode.Trim().ToUpperInvariant();

            // đŸ”´ Guard "chá»‰ sá»­a Ä‘Æ°á»£c khi CHÆ¯A ai kĂ½" â€” nguá»“n viáº¿t `!(DlrSignStatus == P) && !(DlrCtrStatus == NS)`.
            // â ï¸ ÄĂ¢y lĂ  **VĂ€**, khĂ´ng pháº£i HOáº¶C: nguá»“n chá»‰ cháº·n khi Cáº¢ HAI Ä‘á»u lá»‡ch. Giá»¯ nguyĂªn Ä‘Ăºng nguá»“n
            //    (cĂ¹ng tinh tháº§n `CKTT` á»Ÿ #163: khĂ´ng "sá»­a cho há»£p lĂ½" má»™t luáº­t cá»§a nghiá»‡p vá»¥), cĂ³ ghi chĂº.
            if (existing is not null && existing.DlrSignStatus != "P" && existing.DlrCtrStatus != "NS")
                return Results.BadRequest(new { error = $"Há»£p Ä‘á»“ng Ä‘ang á»Ÿ DlrSignStatus='{existing.DlrSignStatus}', DlrCtrStatus='{existing.DlrCtrStatus}' â€” khĂ´ng sá»­a Ä‘Æ°á»£c." });

            // `myCommon_CheckDealer(..., Active, Active)`
            var dlr = await db.Dealers.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DealerCode == dealerCode);
            if (dlr is null) return Results.BadRequest(new { error = $"Äáº¡i lĂ½ {dealerCode} khĂ´ng tá»“n táº¡i." });
            if (dlr.FlagActive != "1") return Results.BadRequest(new { error = $"Äáº¡i lĂ½ {dealerCode} Ä‘ang ngá»«ng hoáº¡t Ä‘á»™ng." });

            // `DlrCtr_PaymentType_CheckDB(strDCPType, Active, Active)` â€” loáº¡i Ä‘iá»u khoáº£n thanh toĂ¡n PHáº¢I cĂ³ vĂ  cĂ²n hiá»‡u lá»±c.
            var dcp = (dto.DCPType ?? "").Trim().ToUpperInvariant();
            if (dcp.Length == 0) return Results.BadRequest(new { error = "ChÆ°a chá»n loáº¡i Ä‘iá»u khoáº£n thanh toĂ¡n (DCPType)." });
            var dcpRow = await db.PaymentTermMsts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DCPType == dcp);
            if (dcpRow is null) return Results.BadRequest(new { error = $"Loáº¡i Ä‘iá»u khoáº£n thanh toĂ¡n '{dcp}' khĂ´ng tá»“n táº¡i." });
            if (dcpRow.FlagActive != "1") return Results.BadRequest(new { error = $"Loáº¡i Ä‘iá»u khoáº£n thanh toĂ¡n '{dcp}' Ä‘Ă£ ngá»«ng hiá»‡u lá»±c." });

            var dtlIn = (dto.Lines ?? new()).Where(l => !string.IsNullOrWhiteSpace(l.CarId)).ToList();
            // Nguá»“n nĂ©m `..._Input_DMS40_CT_DealerContractDetailTblNotFound` khi thiáº¿u báº£ng dĂ²ng.
            if (dtlIn.Count == 0) return Results.BadRequest(new { error = "Cáº§n Ă­t nháº¥t 1 xe trong há»£p Ä‘á»“ng." });

            // ---- Kiá»ƒm Tá»ªNG XE + rĂºt bá»™ Ä‘iá»u khoáº£n thanh toĂ¡n ----
            string? pmTermNo = null; PaymentTerm? pmTerm = null;
            var built = new List<DmsDealerContractDtl>();
            foreach (var l in dtlIn)
            {
                var carId = l.CarId!.Trim().ToUpperInvariant();
                // `myCar_CheckCar(..., strDealerCodeToCheck: DealerCode cá»§a user)` â€” xe pháº£i Tá»’N Táº I vĂ  thuá»™c ÄĂNG Ä‘áº¡i lĂ½ Ä‘Ă³.
                // â ï¸ Hai váº¿ cĂ²n láº¡i cá»§a guard nguá»“n (`FlagActive` vĂ  `PaymentStatus âˆˆ {P,A,F}`) chÆ°a cĂ³ cá»™t trong
                //    `CarVinMaster` â‡’ **ÄĂƒ GHI Ná»¢**, khĂ´ng bá»‹a.
                var car = await db.CarVinMasters.FirstOrDefaultAsync(v => v.OrgId == t.OrgId && v.VIN == carId);
                if (car is null) return Results.BadRequest(new { error = $"Xe {carId} khĂ´ng tá»“n táº¡i.", carId });
                if (!string.IsNullOrWhiteSpace(car.DealerCode) && car.DealerCode != dealerCode)
                    return Results.BadRequest(new { error = $"Xe {carId} thuá»™c Ä‘áº¡i lĂ½ {car.DealerCode}, khĂ´ng pháº£i {dealerCode}.", carId });

                // đŸ”´ Xe ÄĂƒ náº±m trong má»™t há»£p Ä‘á»“ng Ä‘áº¡i lĂ½ khĂ¡c:
                //    Â· `FlagDealerContractDMS40 = "0"` â‡’ Lá»–I `ExistDlrCtrNo` (há»£p Ä‘á»“ng cÅ© chÆ°a DMS40-hoĂ¡, cháº·n tháº³ng);
                //    Â· `= "1"` â‡’ chá»‰ cho dĂ¹ng láº¡i khi há»£p Ä‘á»“ng cÅ© **Ä‘Ă£ HUá»¶** (`DlrCtrStatus = "C"`).
                if (!string.IsNullOrWhiteSpace(car.DlrCtrNo) && car.DlrCtrNo != no)
                {
                    if (car.FlagDealerContractDMS40 != "1")
                        return Results.BadRequest(new { error = $"Xe {carId} Ä‘Ă£ thuá»™c há»£p Ä‘á»“ng {car.DlrCtrNo}.", carId });
                    var old = await db.DmsDealerContracts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DlrCtrNo == car.DlrCtrNo);
                    if (old is not null && old.DlrCtrStatus != "C")
                        return Results.BadRequest(new { error = $"Xe {carId} Ä‘ang thuá»™c há»£p Ä‘á»“ng {car.DlrCtrNo} (tráº¡ng thĂ¡i '{old.DlrCtrStatus}') â€” chá»‰ dĂ¹ng láº¡i Ä‘Æ°á»£c khi há»£p Ä‘á»“ng Ä‘Ă³ Ä‘Ă£ huá»· (C).", carId });
                }

                // `Ord_SalesOrderDetail_CheckDB(CarId, exist)` â€” xe pháº£i Ä‘Ă£ map vĂ o má»™t dĂ²ng Ä‘Æ¡n bĂ¡n.
                var soLine = await db.SalesOrderLines.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.CarId == carId);
                if (soLine is null) return Results.BadRequest(new { error = $"Xe {carId} chÆ°a cĂ³ dĂ²ng Ä‘Æ¡n bĂ¡n (Ord_SalesOrderDetail).", carId });

                // `Mst_PaymentTerm_CheckSpecCode(SpecCode, EffectiveDate = ApprovedDate cá»§a DĂ’NG SO)` â€” pháº£i ra ÄĂNG Má»˜T dĂ²ng.
                var eff = soLine.ApprovedDate ?? now;
                var terms = await db.PaymentTerms.Where(x => x.OrgId == t.OrgId && x.SpecCode == car.SpecCode && x.FlagActive == "1"
                        && x.EffectiveDateFrom <= eff && (x.EffectiveDateTo == null || x.EffectiveDateTo >= eff)).AsNoTracking().ToListAsync();
                if (terms.Count != 1)
                    return Results.BadRequest(new { error = $"Xe {carId} (spec {car.SpecCode}): tĂ¬m tháº¥y {terms.Count} Ä‘iá»u khoáº£n thanh toĂ¡n hiá»‡u lá»±c ngĂ y {eff:yyyy-MM-dd} â€” nguá»“n Ä‘Ă²i Ä‘Ăºng 1.", carId });
                var term = terms[0];

                // đŸ”´ Má»ŒI XE trong há»£p Ä‘á»“ng pháº£i CĂ™NG má»™t `PMTermNo` (lá»—i `PaymentTermNotMatch`):
                //    xe Ä‘áº§u tiĂªn áº¥n Ä‘á»‹nh bá»™ Ä‘iá»u khoáº£n, xe sau lá»‡ch lĂ  cháº·n.
                if (pmTermNo is null) { pmTermNo = term.PMTermNo; pmTerm = term; }
                else if (pmTermNo != term.PMTermNo)
                    return Results.BadRequest(new { error = $"Xe {carId} cĂ³ Ä‘iá»u khoáº£n '{term.PMTermNo}', khĂ¡c Ä‘iá»u khoáº£n '{pmTermNo}' cá»§a cĂ¡c xe trÆ°á»›c â€” há»£p Ä‘á»“ng pháº£i thuáº§n nháº¥t.", carId });

                built.Add(new DmsDealerContractDtl { OrgId = t.OrgId, DlrCtrNo = no, CarId = carId,
                    OriginNo = l.OriginNo, ProductionYear = l.ProductionYear, UnitPrice = l.UnitPrice,
                    // `drScan["ApprovedDate"]` láº¥y tá»« **dĂ²ng SO**, KHĂ”NG pháº£i ngĂ y há»‡ thá»‘ng (nguá»“n cĂ³ comment Ä‘Ă£ Ä‘á»•i).
                    ApprovedDate = soLine.ApprovedDate,
                    DlrCtrStatusDtl = "NS",
                    FlagDepositPmt = term.FlagDepositPmt,   // chĂ©p tá»« Ä‘iá»u khoáº£n, khĂ´ng láº¥y input
                    Remark = (l.Remark ?? "").Trim(),
                    LogLUDateTime = now, LogLUBy = who });
            }

            var c = existing ?? new DmsDealerContract { OrgId = t.OrgId, DlrCtrNo = no };
            c.DealerCode = dealerCode;
            c.DCPType = dcp;
            // Nguá»“n KHĂ”NG láº¥y ngĂ y há»£p Ä‘á»“ng tá»« input: `ContractDate = dtimeSys`, `TotalAmount = 0.0`.
            c.ContractDate = now.Date;
            c.TotalAmount = 0m;
            c.BankCodeMD = null; c.FilePath = null;
            c.DlrApprDTime = null; c.DlrApprBy = null;
            c.HTCAppr1DTime = null; c.HTCAppr1By = null;
            c.HTCAppr2DTime = null; c.HTCAppr2By = null;
            c.RejectDTime = null; c.RejectBy = null;
            c.FlagDlrCtrAdjust = "0"; c.DlrSignStatus = "P"; c.HTCSignStatus = "P"; c.DlrCtrStatus = "NS";
            c.Remark = (dto.Remark ?? "").Trim();
            // đŸ”´ CreateDTime/CreateBy: GIá»® NGUYĂN cá»§a báº£n ghi cÅ© khi lÆ°u Ä‘Ă¨, chá»‰ Ä‘iá»n má»›i khi chÆ°a cĂ³.
            c.CreateDTime ??= now; c.CreateBy ??= who;
            c.LUDTime = now; c.LUBy = who;
            // Bá»™ SĂU cá»™t Ä‘iá»u khoáº£n chĂ©p tá»« Ä‘iá»u khoáº£n cá»§a xe Ä‘áº§u tiĂªn (sau khi Ä‘Ă£ báº¯t má»i xe thuáº§n nháº¥t).
            c.PMTermNo = pmTermNo;
            c.DepositPercent = pmTerm?.DepositPercent; c.GuaranteePercent = pmTerm?.GuaranteePercent;
            c.GuaranteeDays = pmTerm?.GuaranteeDays; c.DepositDutyEndDays = pmTerm?.DepositDutyEndDays;
            c.GuaranteeEndDays = pmTerm?.GuaranteeEndDays;
            c.LogLUDateTime = now; c.LogLUBy = who;
            if (existing is null) db.DmsDealerContracts.Add(c);

            // LÆ°u Ä‘Ă¨ â‡’ thay trá»n bá»™ dĂ²ng (nguá»“n dá»±ng láº¡i `#input` rá»“i merge theo DlrCtrNo).
            var oldDtls = await db.DmsDealerContractDtls.Where(l => l.OrgId == t.OrgId && l.DlrCtrNo == no).ToListAsync();
            if (oldDtls.Count > 0) db.DmsDealerContractDtls.RemoveRange(oldDtls);
            db.DmsDealerContractDtls.AddRange(built);
            await db.SaveChangesAsync();
            return Results.Ok(new { c.DlrCtrNo, c.DealerCode, c.DCPType, c.ContractDate, c.TotalAmount,
                c.PMTermNo, c.DepositPercent, c.GuaranteePercent, c.GuaranteeDays, c.DepositDutyEndDays, c.GuaranteeEndDays,
                c.CreateDTime, c.CreateBy, c.LUDTime, c.LUBy, lines = built.Count });
        }).RequireAuthorization();


        // đŸ”´ Táº O Há»¢P Äá»’NG ÄIá»€U CHá»ˆNH â€” `DMS40_CT_DealerContract_SaveAdjust_New20181115` (0.34.Contract.cs:2410).
        // Sinh má»™t há»£p Ä‘á»“ng Má»I trá» vá» há»£p Ä‘á»“ng gá»‘c qua `DlrCtrNoParent`, cá» `FlagDlrCtrAdjust = "1"`,
        // hai trá»¥c kĂ½ quay láº¡i "P" vĂ  tráº¡ng thĂ¡i "NS". Há»£p Ä‘á»“ng gá»‘c **chÆ°a** Ä‘á»•i á»Ÿ bÆ°á»›c nĂ y â€”
        // nĂ³ chá»‰ thĂ nh **"AJ"** khi Ä‘áº¡i lĂ½ duyá»‡t báº£n Ä‘iá»u chá»‰nh.
        // â ï¸ Nguá»“n sinh sá»‘ báº±ng `SequenceGetForDlrCtrNoAdjust_New20190523` (tĂ¡ch sá»‘ gá»‘c theo "/" rá»“i láº¥y
        //    sequence tá»« DB). MiniHTC chÆ°a cĂ³ báº£ng sequence â‡’ dĂ¹ng quy Æ°á»›c `<sá»‘ gá»‘c>/ÄC<n>` â€” **Ä‘Ă£ ghi ná»£**.
        app.MapPost("/api/dmsdealercontracts/{no}/adjust", async (string no, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim();
            var parent = await db.DmsDealerContracts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DlrCtrNo == no);
            if (parent is null) return Results.NotFound(new { no });
            if (parent.DlrCtrStatus == "C") return Results.BadRequest(new { error = "Há»£p Ä‘á»“ng Ä‘Ă£ huá»· â€” khĂ´ng Ä‘iá»u chá»‰nh Ä‘Æ°á»£c." });
            if (parent.DlrCtrStatus == "AJ") return Results.BadRequest(new { error = "Há»£p Ä‘á»“ng Ä‘Ă£ cĂ³ báº£n Ä‘iá»u chá»‰nh." });
            var seq = await db.DmsDealerContracts.CountAsync(x => x.OrgId == t.OrgId && x.DlrCtrNoParent == no) + 1;
            var newNo = no + "/ÄC" + seq;
            if (await db.DmsDealerContracts.AnyAsync(x => x.OrgId == t.OrgId && x.DlrCtrNo == newNo))
                return Results.BadRequest(new { error = $"Sá»‘ há»£p Ä‘á»“ng Ä‘iá»u chá»‰nh {newNo} Ä‘Ă£ tá»“n táº¡i!" });
            var adj = new DmsDealerContract
            {
                OrgId = t.OrgId, DlrCtrNo = newNo, DlrCtrNoParent = parent.DlrCtrNo,
                DealerCode = parent.DealerCode, ContractDate = DateTime.Now,
                DlrSignStatus = "P", HTCSignStatus = "P", DlrCtrStatus = "NS",
                FlagDlrCtrAdjust = "1", BankCodeMD = parent.BankCodeMD,
            };
            db.DmsDealerContracts.Add(adj);
            await db.SaveChangesAsync();
            return Results.Ok(new { adj.DlrCtrNo, adj.DlrCtrNoParent, status = adj.DlrCtrStatus, adj.FlagDlrCtrAdjust });
        }).RequireAuthorization();


        // đŸ”´ Äáº I LĂ (bĂªn B) DUYá»†T â€” `DMS40_CT_DealerContract_DlrApprove_New20190531` (0.34.Contract.cs:4069):
        // gĂ¡n `DlrSignStatus = TConst.DlrSignStatus.**Approved** ("A")` â€” KHĂ”NG pháº£i "S" nhÆ° port cÅ©.
        // ===== #165 bĂªn B (Ä‘áº¡i lĂ½) duyá»‡t há»£p Ä‘á»“ng â€” BA lá»‡nh WS, KHĂ”NG pháº£i má»™t =====
        // Nguá»“n: `TERP.BizHTC/DMS40/0.34.Contract.cs` (csproj 125), md5 cáº£ file `e2f3680f` **KHá»P 2 mĂ¡y**:
        //   Â· `_DlrApprove_New20190531`                  (4069) â€” há»£p Ä‘á»“ng THÆ¯á»œNG
        //   Â· `_DlrApproveAdjust_New20181115`            (4410) â€” há»£p Ä‘á»“ng ÄIá»€U CHá»ˆNH
        //   Â· `_DlrApproveAdjustAndSendMail_New20190529` (4743) â€” Ä‘iá»u chá»‰nh + gá»­i mail
        //
        // đŸ”´ Port cÅ© phĂ¢n biá»‡t hai luá»“ng báº±ng "cĂ³ `DlrCtrNoParent` hay khĂ´ng" â€” **SAI TRá»¤C**. Nguá»“n phĂ¢n biá»‡t
        //    báº±ng cá» `FlagDlrCtrAdjust` (`strFlagDlrCtrAdjustListToCheck`: Inactive vs Active), vĂ  hai báº£n cĂ²n
        //    **khĂ¡c nhau á»Ÿ guard `HTCSignStatus`** â€” trá»¥c mĂ  port cÅ© **khĂ´ng kiá»ƒm gĂ¬ cáº£**:
        //      Â· THÆ¯á»œNG      â†’ `HTCSignStatus = "P"`  (bĂªn B kĂ½ TRÆ¯á»C, bĂªn A duyá»‡t SAU)
        //      Â· ÄIá»€U CHá»ˆNH  â†’ `HTCSignStatus = "A2"` (bĂªn A Ä‘Ă£ duyá»‡t cáº¥p 2 rá»“i bĂªn B má»›i kĂ½)
        //    â‡’ khá»›p Ä‘Ăºng cáº·p Ä‘á»‘i láº­p Ä‘Ă£ phĂ¡t hiá»‡n á»Ÿ #164, nhĂ¬n tá»« phĂ­a bĂªn B.
        // â ï¸ Cáº£ ba Ä‘á»u KHĂ”NG gá»i `myCommon_CheckHTCDirect` (dĂ²ng Ä‘Ă³ bá»‹ comment trong nguá»“n) â€” há»£p lĂ½ vĂ¬
        //    Ä‘Ă¢y lĂ  thao tĂ¡c cá»§a Äáº I LĂ, khĂ´ng pháº£i cá»§a HTC. Giá»¯ nguyĂªn, khĂ´ng tá»± thĂªm RBAC.
        app.MapPost("/api/dmsdealercontracts/{no}/dlr-approve", async (string no, DmsDlrApproveDto? dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            no = no.Trim();
            var c = await db.DmsDealerContracts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DlrCtrNo == no);
            if (c is null) return Results.NotFound(new { no });
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var now = DateTime.Now;

            // Ba guard chung cá»§a cáº£ ba báº£n: Ä‘áº¡i lĂ½ cĂ²n chá», há»£p Ä‘á»“ng chÆ°a kĂ½.
            if (c.DlrSignStatus != "P") return Results.BadRequest(new { error = $"BĂªn B Ä‘ang á»Ÿ tráº¡ng thĂ¡i '{c.DlrSignStatus}' â€” chá»‰ duyá»‡t khi Ä‘ang chá» (P)." });
            if (c.DlrCtrStatus != "NS") return Results.BadRequest(new { error = $"Há»£p Ä‘á»“ng Ä‘ang á»Ÿ '{c.DlrCtrStatus}' â€” bĂªn B chá»‰ kĂ½ khi chÆ°a kĂ½ (NS)." });

            var isAdjust = c.FlagDlrCtrAdjust == "1";
            if (!isAdjust && c.HTCSignStatus != "P")
                return Results.BadRequest(new { error = $"BĂªn A Ä‘ang á»Ÿ '{c.HTCSignStatus}' â€” há»£p Ä‘á»“ng thÆ°á»ng thĂ¬ bĂªn B kĂ½ khi bĂªn A cĂ²n chá» (P)." });
            if (isAdjust && c.HTCSignStatus != "A2")
                return Results.BadRequest(new { error = $"BĂªn A Ä‘ang á»Ÿ '{c.HTCSignStatus}' â€” há»£p Ä‘á»“ng Ä‘iá»u chá»‰nh thĂ¬ bĂªn B chá»‰ kĂ½ SAU khi bĂªn A duyá»‡t cáº¥p 2 (A2)." });

            c.DlrSignStatus = "A"; c.DlrApprDTime = now; c.DlrApprBy = who;
            // Nguá»“n upload file há»£p Ä‘á»“ng vĂ o `Contracts_Temp` rá»“i MOVE sang `Contracts` vĂ  ghi láº¡i Ä‘Æ°á»ng dáº«n ÄĂCH.
            // MiniHTC chÆ°a cĂ³ táº§ng lÆ°u file â‡’ nháº­n sáºµn Ä‘Æ°á»ng dáº«n â€” **Ä‘Ă£ ghi ná»£** (cĂ¹ng mĂ³n ná»£ #164).
            if (!string.IsNullOrWhiteSpace(dto?.FilePath)) c.FilePath = dto!.FilePath!.Trim();

            var dtls = await db.DmsDealerContractDtls.Where(l => l.OrgId == t.OrgId && l.DlrCtrNo == c.DlrCtrNo).ToListAsync();
            string? parentMarked = null;

            if (!isAdjust)
            {
                // Báº£n THÆ¯á»œNG: **KHĂ”NG Ä‘á»•i `DlrCtrStatus`** (há»£p Ä‘á»“ng váº«n "NS" chá» bĂªn A duyá»‡t).
                //   DĂ²ng nháº­n `DlrCtrStatusDtl = f.DlrSignStatus` â‡’ "A", LogLU láº¥y tá»« `DlrAppr*`.
                foreach (var l in dtls) { l.DlrCtrStatusDtl = c.DlrSignStatus; l.LogLUDateTime = now; l.LogLUBy = who; }
            }
            else
            {
                // Báº£n ÄIá»€U CHá»ˆNH: bĂªn B kĂ½ lĂ  bÆ°á»›c CUá»I â‡’ há»£p Ä‘á»“ng con chuyá»ƒn tháº³ng sang **"S" (Ä‘Ă£ kĂ½)**,
                //   vĂ  nguá»“n cháº¡y **Bá»N** cĂ¢u update: header con Â· header Gá»C Â· dĂ²ng con Â· dĂ²ng Gá»C.
                c.DlrCtrStatus = "S";
                c.Remark = dto?.Remark;
                foreach (var l in dtls) { l.DlrCtrStatusDtl = c.DlrCtrStatus; l.LogLUDateTime = now; l.LogLUBy = who; }

                if (!string.IsNullOrWhiteSpace(c.DlrCtrNoParent))
                {
                    var parent = await db.DmsDealerContracts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DlrCtrNo == c.DlrCtrNoParent);
                    if (parent is null)
                        return Results.BadRequest(new { error = $"KhĂ´ng tĂ¬m tháº¥y há»£p Ä‘á»“ng gá»‘c {c.DlrCtrNoParent}." });
                    // `on t.DlrCtrNo = f.DlrCtrNoParent` â‡’ há»£p Ä‘á»“ng Gá»C bá»‹ Ä‘Ă¡nh **"AJ" (Ä‘Ă£ Ä‘iá»u chá»‰nh)**.
                    parent.DlrCtrStatus = "AJ"; parent.LogLUDateTime = now; parent.LogLUBy = who;
                    parentMarked = parent.DlrCtrNo;
                    // CĂ¢u update thá»© TÆ¯: dĂ²ng cá»§a há»£p Ä‘á»“ng Gá»C cÅ©ng nháº­n "AJ" â€” port cÅ© bá» háº³n.
                    var pDtls = await db.DmsDealerContractDtls.Where(l => l.OrgId == t.OrgId && l.DlrCtrNo == parent.DlrCtrNo).ToListAsync();
                    foreach (var l in pDtls) { l.DlrCtrStatusDtl = "AJ"; l.LogLUDateTime = now; l.LogLUBy = who; }

                    // Báº£n `AndSendMail` chá»‰ khĂ¡c báº£n `Adjust` á»Ÿ HAI Ä‘iá»ƒm: (1) CheckDB **láº§n hai** trĂªn há»£p Ä‘á»“ng
                    // Gá»C Ä‘á»ƒ láº¥y `BankCodeMD` cá»§a báº£n gá»‘c; (2) gá»i `DMS40_Email_BatchSendEmail_SendForDealerContractDlrApproveAdjustX`.
                    // â‡’ á»Ÿ Ä‘Ă¢y chá»‰ port Ä‘iá»ƒm (1); viá»‡c gá»­i mail tháº­t **ghi ná»£**.
                    if (dto?.SendMail == true && string.IsNullOrWhiteSpace(parent.BankCodeMD))
                        return Results.BadRequest(new { error = $"Há»£p Ä‘á»“ng gá»‘c {parent.DlrCtrNo} chÆ°a cĂ³ ngĂ¢n hĂ ng báº£o lĂ£nh MD â€” khĂ´ng gá»­i thĂ´ng bĂ¡o Ä‘Æ°á»£c." });
                }
            }

            c.LogLUDateTime = now; c.LogLUBy = who;
            await db.SaveChangesAsync();
            return Results.Ok(new { c.DlrCtrNo, c.DlrSignStatus, c.DlrCtrStatus, c.DlrApprDTime, c.DlrApprBy,
                adjust = isAdjust, parentAdjusted = parentMarked, lines = dtls.Count,
                mailQueued = dto?.SendMail == true ? "Ná»¢: chÆ°a ná»‘i táº§ng gá»­i mail tháº­t" : null });
        }).RequireAuthorization();


        // đŸ”´ HTC (bĂªn A) duyá»‡t **HAI Cáº¤P** â€” `_HTCApprove1Adjust` (5748) rá»“i `_HTCApprove2Adjust` (5870),
        // vĂ  `_HTCRejectAdjust` (6548). Cáº¥p 2 guard `HTCSignStatus = "A1"` **VĂ€** `DlrCtrStatus = "NS"`,
        // sau khi duyá»‡t váº«n **giá»¯ `DlrCtrStatus = "NS"`** â€” port cÅ© tá»± suy "hai bĂªn kĂ½ â‡’ Signed" lĂ  SAI.
        app.MapPost("/api/dmsdealercontracts/{no}/htc-approve", async (string no, DmsHtcApproveDto? dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            no = no.Trim();
            var c = await db.DmsDealerContracts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DlrCtrNo == no);
            if (c is null) return Results.NotFound(new { no });
            if (c.DlrCtrStatus == "C") return Results.BadRequest(new { error = "Há»£p Ä‘á»“ng Ä‘Ă£ huá»·." });
            var level = dto?.Level ?? 1;
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var now = DateTime.Now;

            // ===== #164 há» hĂ m KHĂ”NG-Ä‘iá»u-chá»‰nh =====
            // đŸ”´ Sá»¬A Káº¾T LUáº¬N SAI cá»§a lÆ°á»£t trÆ°á»›c ("Nguá»“n KHĂ”NG cĂ³ báº£n khĂ´ng-Adjust"). Bá» máº·t WS 64-bit
            //    (`WSHTC.asmx.cs`) liá»‡t kĂª **HAI Há»Œ SONG SONG**, má»—i thao tĂ¡c cĂ³ Ä‘Ăºng hai báº£n:
            //      `_HTCApprove1_New20181115`   Â·  `_HTCApprove1Adjust_New20181115`
            //      `_HTCApprove2_New20190531`   Â·  `_HTCApprove2Adjust_New20190531`
            //      `_HTCReject_New20181115`     Â·  `_HTCRejectAdjust_New20181115`
            //    ThĂ¢n báº£n thÆ°á»ng á»Ÿ `DMS40/zTemp.0.34.Contract.cs` (318 Â· 769 Â· 1115), csproj 129.
            //    BÆ¯á»C 3B: `_HTCApprove2X_New20190531` báº¯t Ä‘áº§u **cĂ¹ng dĂ²ng 769 á»Ÿ Cáº¢ HAI mĂ¡y**, md5 `4ffbda55` KHá»P.
            //
            // đŸ”´ HAI Há»Œ Äá»I Láº¬P NHAU á» TRá»¤C "Äáº I LĂ ÄĂƒ KĂ CHÆ¯A":
            //    Â· há»£p Ä‘á»“ng THÆ¯á»œNG (`FlagDlrCtrAdjust = "0"`) â†’ guard `DlrSignStatus = **"A"**` (Ä‘áº¡i lĂ½ kĂ½ TRÆ¯á»C, bĂªn A duyá»‡t SAU);
            //    Â· há»£p Ä‘á»“ng ÄIá»€U CHá»ˆNH (`= "1"`)              â†’ guard `DlrSignStatus = **"P"**` (bĂªn A duyá»‡t TRÆ¯á»C).
            //    Port cÅ© Ă¡p guard cá»§a há» ÄIá»€U CHá»ˆNH cho Má»ŒI há»£p Ä‘á»“ng â‡’ há»£p Ä‘á»“ng thÆ°á»ng **khĂ´ng bao giá» duyá»‡t Ä‘Æ°á»£c**,
            //    vĂ  tráº¡ng thĂ¡i `DlrCtrStatus = "S"` (Ä‘Ă£ kĂ½) **khĂ´ng cĂ³ Ä‘Æ°á»ng vĂ o** â€” Ä‘Ăºng motif "AJ" á»Ÿ `DlrCtrNoParent`.
            if (c.FlagDlrCtrAdjust != "1")
            {
                // Cáº£ ba hĂ m thÆ°á»ng Ä‘á»u guard `FlagDlrCtrAdjust = Inactive` + `DlrSignStatus = Approved`.
                if (c.DlrSignStatus != "A")
                    return Results.BadRequest(new { error = $"Äáº¡i lĂ½ Ä‘ang á»Ÿ '{c.DlrSignStatus}' â€” há»£p Ä‘á»“ng thÆ°á»ng thĂ¬ bĂªn A chá»‰ thao tĂ¡c SAU khi Ä‘áº¡i lĂ½ Ä‘Ă£ kĂ½ (A)." });
                if (c.DlrCtrStatus != "NS")
                    return Results.BadRequest(new { error = $"Há»£p Ä‘á»“ng Ä‘ang á»Ÿ '{c.DlrCtrStatus}' â€” bĂªn A chá»‰ thao tĂ¡c khi chÆ°a kĂ½ (NS)." });

                if (dto?.Reject == true)
                {
                    // `_HTCRejectX`: guard HTC âˆˆ **{"P","A1"}** (má»™t danh sĂ¡ch "P, A1"), rá»“i "R" + huá»· há»£p Ä‘á»“ng "C".
                    // â ï¸ KhĂ¡c háº³n báº£n Ä‘iá»u chá»‰nh: báº£n thÆ°á»ng KHĂ”NG cĂ³ nhĂ¡nh "bá» duyá»‡t vá» P".
                    if (c.HTCSignStatus is not ("P" or "A1"))
                        return Results.BadRequest(new { error = $"BĂªn A Ä‘ang á»Ÿ '{c.HTCSignStatus}' â€” chá»‰ tá»« chá»‘i khi cĂ²n chá» (P) hoáº·c má»›i duyá»‡t cáº¥p 1 (A1)." });
                    c.HTCSignStatus = "R"; c.DlrCtrStatus = "C";
                    c.RejectDTime = now; c.RejectBy = who;      // nguá»“n dĂ¹ng Cáº¶P Cá»˜T RIĂNG cho tá»« chá»‘i
                }
                else if (level == 1)
                {
                    // `_HTCApprove1X`: "P" â†’ "A1", **giá»¯ nguyĂªn** DlrCtrStatus = "NS".
                    if (c.HTCSignStatus != "P")
                        return Results.BadRequest(new { error = $"BĂªn A Ä‘ang á»Ÿ '{c.HTCSignStatus}' â€” duyá»‡t cáº¥p 1 chá»‰ tá»« chá» (P)." });
                    c.HTCSignStatus = "A1"; c.DlrCtrStatus = "NS";
                    c.HTCAppr1DTime = now; c.HTCAppr1By = who;
                }
                else
                {
                    // `_HTCApprove2X_New20190531`: "A1" â†’ "A2" **VĂ€ há»£p Ä‘á»“ng chuyá»ƒn sang "S" (Ä‘Ă£ kĂ½)**.
                    if (c.HTCSignStatus != "A1")
                        return Results.BadRequest(new { error = "Pháº£i duyá»‡t cáº¥p 1 (A1) trÆ°á»›c." });
                    c.HTCSignStatus = "A2"; c.DlrCtrStatus = "S";
                    c.HTCAppr2DTime = now; c.HTCAppr2By = who;
                    // Nguá»“n upload file há»£p Ä‘á»“ng Ä‘Ă£ kĂ½ rá»“i MOVE sang thÆ° má»¥c Ä‘Ă­ch vĂ  ghi láº¡i Ä‘Æ°á»ng dáº«n ÄĂCH.
                    // â ï¸ MiniHTC chÆ°a cĂ³ táº§ng lÆ°u file â‡’ nháº­n sáºµn Ä‘Æ°á»ng dáº«n tá»« client, **Ä‘Ă£ ghi ná»£**.
                    if (!string.IsNullOrWhiteSpace(dto?.FilePath)) c.FilePath = dto!.FilePath!.Trim();
                    c.Remark = dto?.Remark;

                    var dtls = await db.DmsDealerContractDtls.Where(l => l.OrgId == t.OrgId && l.DlrCtrNo == c.DlrCtrNo).ToListAsync();
                    foreach (var l in dtls)
                    {
                        // `t.DlrCtrStatusDtl = f.DlrCtrStatus` vĂ  LogLU cá»§a dĂ²ng láº¥y tá»« **HTCAppr2***.
                        l.DlrCtrStatusDtl = c.DlrCtrStatus;
                        l.LogLUDateTime = now; l.LogLUBy = who;
                    }

                    // đŸ”´ Khá»‘i `// Update Car_Car:` â€” duyá»‡t Tá»ªNG DĂ’NG há»£p Ä‘á»“ng Ä‘á»ƒ Gáº®N há»£p Ä‘á»“ng vĂ o xe:
                    //    `FlagDealerContractDMS40 = '1'` (gĂ¡n Cá»¨NG) + `DealerContractNo`/`DlrCtrNo` = sá»‘ há»£p Ä‘á»“ng.
                    //    Sau Ä‘Ă³ nguá»“n cĂ²n gá»i `Car_Car_UpdEndDays` Ä‘á»ƒ tĂ­nh láº¡i cĂ¡c má»‘c háº¿t háº¡n theo há»£p Ä‘á»“ng â€” **ÄĂƒ GHI Ná»¢**.
                    var carIds = dtls.Select(l => l.CarId).Where(x => x.Length > 0).Distinct().ToList();
                    if (carIds.Count > 0)
                    {
                        var cars = await db.CarVinMasters.Where(v => v.OrgId == t.OrgId && carIds.Contains(v.VIN)).ToListAsync();
                        foreach (var v in cars)
                        {
                            v.DlrCtrNo = c.DlrCtrNo;
                            v.FlagDealerContractDMS40 = "1";
                            v.LogLUDateTime = now; v.LogLUBy = who;
                        }
                    }
                }
                c.LogLUDateTime = now; c.LogLUBy = who;
                await db.SaveChangesAsync();
                return Results.Ok(new { c.DlrCtrNo, c.HTCSignStatus, c.DlrCtrStatus, adjust = false });
            }

            // ===== há» hĂ m ÄIá»€U CHá»ˆNH (`_HTCApprove1AdjustX` 5539 Â· `_HTCApprove2AdjustX` 5919 Â· `_HTCRejectAdjustX` 6320) =====
            // â ï¸ Luáº­t pháº£n trá»±c giĂ¡c: cáº£ ba Ä‘á»u yĂªu cáº§u `DlrSignStatus = "P"` â€” bĂªn A duyá»‡t **TRÆ¯á»C** khi Ä‘áº¡i lĂ½ kĂ½.
            if (dto?.Reject == true)
            {
                // `_HTCRejectAdjustX`: guard Dlr="P", HTC âˆˆ {"A1","A2"}, HÄ âˆˆ {"NS","S"} â€”
                // **khĂ´ng tá»« chá»‘i Ä‘Æ°á»£c khi HTC chÆ°a duyá»‡t gĂ¬**.
                if (c.DlrSignStatus != "P") return Results.BadRequest(new { error = $"Äáº¡i lĂ½ Ä‘ang á»Ÿ '{c.DlrSignStatus}' â€” bĂªn A chá»‰ thao tĂ¡c khi Ä‘áº¡i lĂ½ cĂ²n chá» (P)." });
                if (c.HTCSignStatus is not ("A1" or "A2")) return Results.BadRequest(new { error = "Chá»‰ tá»« chá»‘i sau khi bĂªn A Ä‘Ă£ duyá»‡t cáº¥p 1 (A1) hoáº·c cáº¥p 2 (A2)." });
                if (c.DlrCtrStatus is not ("NS" or "S")) return Results.BadRequest(new { error = $"Há»£p Ä‘á»“ng Ä‘ang á»Ÿ '{c.DlrCtrStatus}' â€” khĂ´ng tá»« chá»‘i Ä‘Æ°á»£c." });
                // đŸ”´ HAI NHĂNH KHĂC Háº²N NHAU tuá»³ tráº¡ng thĂ¡i hiá»‡n táº¡i (nguá»“n 6389-6399):
                if (c.HTCSignStatus == "A1")
                {
                    // Äang cáº¥p 1 â‡’ **Bá» DUYá»†T**: quay vá» "P", há»£p Ä‘á»“ng trá»Ÿ láº¡i "NS". KHĂ”NG pháº£i tá»« chá»‘i.
                    c.HTCSignStatus = "P"; c.DlrCtrStatus = "NS";
                }
                else
                {
                    // Äang cáº¥p 2 â‡’ tá»« chá»‘i tháº­t: "R" **vĂ  HUá»¶ luĂ´n há»£p Ä‘á»“ng** ("C").
                    c.HTCSignStatus = "R"; c.DlrCtrStatus = "C";
                }
            }
            else if (level == 1)
            {
                // `_HTCApprove1AdjustX`: guard Dlr="P", HTC="P", HÄ="NS".
                if (c.DlrSignStatus != "P") return Results.BadRequest(new { error = $"Äáº¡i lĂ½ Ä‘ang á»Ÿ '{c.DlrSignStatus}' â€” bĂªn A chá»‰ duyá»‡t khi Ä‘áº¡i lĂ½ cĂ²n chá» (P)." });
                if (c.HTCSignStatus != "P") return Results.BadRequest(new { error = $"BĂªn A Ä‘ang á»Ÿ '{c.HTCSignStatus}' â€” duyá»‡t cáº¥p 1 chá»‰ tá»« chá» (P)." });
                if (c.DlrCtrStatus != "NS") return Results.BadRequest(new { error = $"Há»£p Ä‘á»“ng Ä‘ang á»Ÿ '{c.DlrCtrStatus}' â€” duyá»‡t cáº¥p 1 chá»‰ khi chÆ°a kĂ½ (NS)." });
                c.HTCSignStatus = "A1";
            }
            else
            {
                // `_HTCApprove2AdjustX`: guard Dlr="P", HTC="A1", HÄ="NS".
                if (c.DlrSignStatus != "P") return Results.BadRequest(new { error = $"Äáº¡i lĂ½ Ä‘ang á»Ÿ '{c.DlrSignStatus}' â€” bĂªn A chá»‰ duyá»‡t khi Ä‘áº¡i lĂ½ cĂ²n chá» (P)." });
                if (c.HTCSignStatus != "A1") return Results.BadRequest(new { error = "Pháº£i duyá»‡t cáº¥p 1 (A1) trÆ°á»›c." });
                if (c.DlrCtrStatus != "NS") return Results.BadRequest(new { error = $"Há»£p Ä‘á»“ng Ä‘ang á»Ÿ '{c.DlrCtrStatus}' â€” duyá»‡t cáº¥p 2 chá»‰ khi chÆ°a kĂ½ (NS)." });
                c.HTCSignStatus = "A2"; c.HTCAppr2DTime = DateTime.Now;
                // â ï¸ Nguá»“n giá»¯ nguyĂªn DlrCtrStatus = "NS" sau cáº¥p 2 â€” KHĂ”NG tá»± chuyá»ƒn sang "S".
            }
            await db.SaveChangesAsync();
            return Results.Ok(new { c.DlrCtrNo, c.HTCSignStatus, c.DlrCtrStatus });
        }).RequireAuthorization();


        // ===== đŸ”´ #207 HUá»¶ HÄ Äáº I LĂ â€” `DMS40_CT_DealerContract_DlrCancel_New20190404` (DMS40/0.34.Contract.cs:5246) =====
        // BÆ¯á»C 3B: md5 Cáº¢ FILE `e2f3680f` KHá»P 2 mĂ¡y.
        //
        // đŸ”´ GUARD BA TRá»¤C cá»§a nguá»“n â€” port cÅ© chá»‰ cháº·n hai giĂ¡ trá»‹ cá»§a Má»˜T trá»¥c nĂªn Lá»NG hÆ¡n háº³n:
        //     `DlrSignStatus`  pháº£i = `DlrSignStatus.Approved` ("A")   â€” Ä‘áº¡i lĂ½ Ä‘Ă£ kĂ½ duyá»‡t
        //     `HTCSignStatus`  pháº£i = `HTCSignStatus.Pending` ("P")    â€” HTC CHÆ¯A kĂ½
        //     `DlrCtrStatus`   pháº£i = `DlrCtrStatus.NotSign` ("NS")    â€” há»£p Ä‘á»“ng chÆ°a kĂ½
        //   (`TConst.DlrCtrStatus`: NS chÆ°a kĂ½ Â· S Ä‘Ă£ kĂ½ Â· AJ Ä‘iá»u chá»‰nh Â· C huá»· â€” Const.Main.DMS40.cs:147.)
        //   â‡’ Chá»‰ huá»· Ä‘Æ°á»£c Ä‘Ăºng Má»˜T tráº¡ng thĂ¡i: Ä‘áº¡i lĂ½ Ä‘Ă£ kĂ½ nhÆ°ng HTC chÆ°a kĂ½.
        //
        // Nguá»“n ghi trĂªn HEADER: `CancelDTime`/`CancelBy`, **vĂ  cĂ¹ng giĂ¡ trá»‹ Ä‘Ă³** vĂ o `LogLUDateTime`/`LogLUBy`
        //   láº«n `LUDTime`/`LUBy` (ba cáº·p má»™t giĂ¡ trá»‹), kĂ¨m `DlrSignStatus`, `DlrCtrStatus`, `Remark`.
        // đŸ”´ CASCADE: báº£ng `DMS40_CT_DealerContractDetail` â€” `DlrCtrStatusDtl = f.DlrSignStatus` + `LogLU*`.
        //   Port cÅ© chá»‰ Ä‘á»•i header â‡’ dĂ²ng chi tiáº¿t Ä‘á»©ng nguyĂªn (cĂ¹ng lá»›p lá»—i #193/#194).
        app.MapPost("/api/dmsdealercontracts/{no}/cancel", async (string no, DmsCtrCancelDto? dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            no = no.Trim();
            var c = await db.DmsDealerContracts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DlrCtrNo == no);
            if (c is null) return Results.NotFound(new { no });

            if ((c.DlrSignStatus ?? "") != "A")
                return Results.BadRequest(new { error = $"Äáº¡i lĂ½ chÆ°a kĂ½ duyá»‡t (DlrSignStatus = '{c.DlrSignStatus}') â€” khĂ´ng huá»· Ä‘Æ°á»£c." });
            if ((c.HTCSignStatus ?? "") != "P")
                return Results.BadRequest(new { error = $"HTC Ä‘Ă£ xá»­ lĂ½ chá»¯ kĂ½ (HTCSignStatus = '{c.HTCSignStatus}') â€” khĂ´ng huá»· Ä‘Æ°á»£c." });
            if ((c.DlrCtrStatus ?? "") != "NS")
                return Results.BadRequest(new { error = $"Há»£p Ä‘á»“ng Ä‘ang '{c.DlrCtrStatus}' â€” chá»‰ huá»· khi chÆ°a kĂ½ (NS)." });

            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var now = DateTime.Now;
            c.DlrSignStatus = "C"; c.DlrCtrStatus = "C";
            c.CancelDTime = now; c.CancelBy = who;
            c.LogLUDateTime = now; c.LogLUBy = who;      // nguá»“n: LogLU* nháº­n Ä‘Ăºng CancelDTime/CancelBy
            c.LUDTime = now; c.LUBy = who;               // nguá»“n: LUDTime/LUBy cÅ©ng nháº­n CĂ™NG giĂ¡ trá»‹
            if (!string.IsNullOrWhiteSpace(dto?.Remark)) c.Remark = dto!.Remark!.Trim();

            var dtls = await db.DmsDealerContractDtls.Where(x => x.OrgId == t.OrgId && x.DlrCtrNo == no).ToListAsync();
            foreach (var d in dtls) { d.DlrCtrStatusDtl = "C"; d.LogLUDateTime = now; d.LogLUBy = who; }

            await db.SaveChangesAsync();
            return Results.Ok(new { c.DlrCtrNo, c.DlrSignStatus, status = c.DlrCtrStatus, c.CancelDTime, c.CancelBy,
                                    cancelledDetailRows = dtls.Count });
        }).RequireAuthorization();


        // BiĂªn báº£n há»§y há»£p Ä‘á»“ng Ä‘áº¡i lĂ½ (FrmDMS40_DlrCtr_CancelMinutes) â€” táº¡o BB há»§y + set HÄ Cancelled
        app.MapGet("/api/dmscancelminutes", async (AppDbContext db, ITenantContext t, string? dlrCtrNo) =>
        {
            var q = db.DmsCancelMinutesSet.Where(m => m.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(dlrCtrNo)) q = q.Where(m => m.DlrCtrNo == dlrCtrNo);
            var items = await q.OrderByDescending(m => m.Id).Take(500).Select(m => new {
                m.CancelMinutesNo, m.DlrCtrNo, m.DealerCode, m.FileName, m.Remark, m.FlagIsDelete, m.CancelMinutesStatus,
                m.DlrSignCcMnStatus, m.HTCSignCcMnStatus, m.CreatedAt, m.FilePath,
                m.CreateDTime, m.CreateBy, m.LUDTime, m.LUBy,
                m.DlrApprDTime, m.DlrApprBy, m.HTCAppr1DTime, m.HTCAppr1By, m.HTCAppr2DTime, m.HTCAppr2By,
                m.RejectDTime, m.RejectBy, m.CancelDTime, m.CancelBy,
                m.LogLUDateTime, m.LogLUBy   // #Round126 Â§12
            }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapPost("/api/dmscancelminutes", async (DmsCancelMinutesDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            if (string.IsNullOrWhiteSpace(dto.DlrCtrNo)) return Results.BadRequest(new { error = "DMS40_DlrCtr_CancelMinutes_CreateDL_Input_DlrCtrNoIsEmpty" });
            var dlr = dto.DlrCtrNo.Trim();
            var c = await db.DmsDealerContracts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DlrCtrNo == dlr);
            if (c is null) return Results.NotFound(new { error = "CommonAppData_ContractDealerContractNotFound", dlrCtrNo = dlr });
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var now = DateTime.Now;
            var seq = await db.DmsCancelMinutesSet.CountAsync(m => m.OrgId == t.OrgId && m.DlrCtrNo == dlr) + 1;
            var no = dlr + "." + seq;
            var m = new DmsCancelMinutes
            {
                OrgId = t.OrgId,
                CancelMinutesNo = no,
                DlrCtrNo = dlr,
                DealerCode = dto.DealerCode ?? c.DealerCode,
                FileName = dto.FileName,
                FilePath = dto.FilePath,
                Remark = dto.Remark,
                FlagIsDelete = dto.FlagIsDelete == "1" ? "1" : "0",
                CreateDTime = now,
                CreateBy = who,
                LUDTime = now,
                LUBy = who,
                LogLUDateTime = now,
                LogLUBy = who
            };
            db.DmsCancelMinutesSet.Add(m);
            // đŸ”´ Port cÅ© huá»· há»£p Ä‘á»“ng NGAY khi táº¡o biĂªn báº£n â€” SAI. Nguá»“n (`_Save_New20181115`) chá»‰ táº¡o biĂªn báº£n
            //    á»Ÿ tráº¡ng thĂ¡i "NS" vá»›i hai trá»¥c kĂ½ Ä‘ang chá» ("P"); há»£p Ä‘á»“ng chá»‰ bá»‹ huá»· khi **HTC duyá»‡t cáº¥p 2**.
            await db.SaveChangesAsync();
            return Results.Ok(new { m.CancelMinutesNo, m.DlrCtrNo, m.DealerCode, m.FileName, m.FilePath, status = m.CancelMinutesStatus, m.DlrSignCcMnStatus, m.HTCSignCcMnStatus, m.CreateDTime, m.CreateBy, m.LogLUDateTime, m.LogLUBy, message = "Táº¡o biĂªn báº£n há»§y há»£p Ä‘á»“ng thĂ nh cĂ´ng!" });
        }).RequireAuthorization();


        // đŸ”´ QUY TRĂŒNH KĂ BIĂN Báº¢N HUá»¶ HÄ â€” `DMS40_DlrCtr_CancelMinutes_*` (0.34.Contract.cs:6767-9000).
        // Bá»‘n hĂ nh Ä‘á»™ng, má»—i hĂ nh Ä‘á»™ng guard **Ä‘á»“ng thá»i hai trá»¥c kĂ½**:
        //   Â· `_DlrApprove` (7556): Dlr="P" â‡’ Dlr="A"
        //   Â· `_DlrCancel`  (7872): Dlr="A", HTC="P" â‡’ Dlr="C" **vĂ ** biĂªn báº£n "C"
        //   Â· `_HTCAppr1`   (8098): Dlr="A", HTC="P" â‡’ HTC="A1"
        //   Â· `_HTCAppr2`   (8328): Dlr="A", HTC="A1" â‡’ HTC="A", biĂªn báº£n **"S"**,
        //        **vĂ  huá»· luĂ´n Há»¢P Äá»’NG** (`DMS40_CT_DealerContract.DlrCtrStatus = "C"`) â€” hiá»‡u á»©ng LAN SANG Báº¢NG KHĂC
        //   Â· `_Reject`     (8779): Dlr="A" â‡’ HTC="R" **vĂ ** biĂªn báº£n "C"
        // ===== #183 Sá»¬A biĂªn báº£n huá»· HÄ Ä‘áº¡i lĂ½ â€” `DMS40_DlrCtr_CancelMinutes_Update_New20181115` =====
        // Nguá»“n: `TERP.BizHTC/DMS40/0.34.Contract.cs:7378` (csproj 125).
        // BÆ¯á»C 3B: md5 Cáº¢ FILE `e2f3680f` KHá»P 2 mĂ¡y. TWIN: lá»‡nh cĂ³ á»Ÿ Cáº¢ HAI bit, cĂ¹ng báº£n `_New20181115`.
        // ÄĂ£ liá»‡t kĂª ranh giá»›i hĂ m trÆ°á»›c khi Ä‘á»c: vĂ¹ng 7378â€“8700 chá»©a Ä‘Ăºng 5 hĂ m cá»§a cá»¥m.
        //
        // đŸ”´ Lá»‡nh cuá»‘i cĂ²n thiáº¿u cá»§a cá»¥m `DMS40_DlrCtr_CancelMinutes` (nguá»“n 7 lá»‡nh; MiniHTC Ä‘Ă£ cĂ³
        //    dlr-approve / dlr-cancel / htc-appr1 / htc-appr2 / reject + POST táº¡o).
        //
        // đŸ”´ MĂ”-TIP "Cáº¬P NHáº¬T CĂ“ CHá»ŒN Cá»˜T" (field-mask) â€” láº§n Ä‘áº§u gáº·p trong há»‡:
        //    nguá»“n nháº­n tham sá»‘ `objFt_Cols_Upd` lĂ  **chuá»—i liá»‡t kĂª cá»™t Ä‘Æ°á»£c phĂ©p sá»­a**, rá»“i
        //    `bUpd_FilePath = strFt_Cols_Upd.Contains("DMS40_DlrCtr_CancelMinutes.FilePath".ToUpper())`.
        //    Chá»‰ cá»™t nĂ o **Ä‘Æ°á»£c liá»‡t kĂª** má»›i vĂ o `alColumnEffective` vĂ  má»›i Ä‘Æ°á»£c ghi.
        //    â‡’ KhĂ´ng pháº£i "sá»­a háº¿t nhá»¯ng gĂ¬ client gá»­i": client pháº£i **khai bĂ¡o trÆ°á»›c** cá»™t Ä‘á»‹nh sá»­a.
        //    Hiá»‡n nguá»“n chá»‰ há»— trá»£ Ä‘Ăºng Má»˜T cá»™t: `FilePath`.
        //
        // đŸ”´ GUARD PHá»¤ THEO Cá»˜T: `DlrSignCcMnStatus = Approved` **chá»‰ kiá»ƒm KHI cĂ³ sá»­a `FilePath`**
        //    (náº±m trong `if (bUpd_FilePath)`), khĂ´ng pháº£i guard chung cá»§a lá»‡nh. Náº¿u mask rá»—ng thĂ¬ lá»‡nh
        //    chá»‰ Ä‘á»¥ng `LogLUDateTime`/`LogLUBy` vĂ  khĂ´ng cáº§n Ä‘áº¡i lĂ½ Ä‘Ă£ kĂ½.
        app.MapPost("/api/dmscancelminutes/{no}/update", async (string no, CancelMinutesUpdateDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            no = no.Trim();
            var m = await db.DmsCancelMinutesSet.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.CancelMinutesNo == no);
            if (m is null) return Results.NotFound(new { error = "CommonAppData_DlrCtrCancelMinutesNotFound", no });

            // `strFt_Cols_Upd` â€” mask cá»™t, so khá»›p KHĂ”NG phĂ¢n biá»‡t hoa thÆ°á»ng Ä‘Ăºng nhÆ° nguá»“n (`.ToUpper()`).
            var mask = (dto.FtColsUpd ?? "").ToUpperInvariant();
            var updFilePath = mask.Contains("DMS40_DLRCTR_CANCELMINUTES.FILEPATH");

            if (updFilePath && m.DlrSignCcMnStatus != "A")
                return Results.BadRequest(new { error = "DMS40_DlrCtr_CancelMinutes_ApproveDL_InvalidStatus", status = m.DlrSignCcMnStatus });

            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var now = DateTime.Now;
            if (updFilePath) m.FilePath = (dto.FilePath ?? "").Trim();
            // Hai cá»™t nháº­t kĂ½ LUĂ”N Ä‘Æ°á»£c ghi, ká»ƒ cáº£ khi mask rá»—ng.
            m.LUDTime = now; m.LUBy = who;
            m.LogLUDateTime = now; m.LogLUBy = who;
            await db.SaveChangesAsync();
            return Results.Ok(new { m.CancelMinutesNo, updatedFilePath = updFilePath, m.FilePath, m.LUDTime, m.LUBy, m.LogLUDateTime, m.LogLUBy });
        }).RequireAuthorization();


        app.MapPost("/api/dmscancelminutes/{no}/{action}", async (string no, string action, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            if (action is not ("dlr-approve" or "dlr-cancel" or "htc-appr1" or "htc-appr2" or "reject"))
                return Results.BadRequest(new { error = "action = dlr-approve|dlr-cancel|htc-appr1|htc-appr2|reject" });
            no = no.Trim();
            var m = await db.DmsCancelMinutesSet.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.CancelMinutesNo == no);
            if (m is null) return Results.NotFound(new { error = "CommonAppData_DlrCtrCancelMinutesNotFound", no });

            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var now = DateTime.Now;

            if (action == "dlr-approve")
            {
                if (m.DlrSignCcMnStatus != "P") return Results.BadRequest(new { error = "DMS40_DlrCtr_CancelMinutes_ApproveDL_InvalidStatus", status = m.DlrSignCcMnStatus });
                m.DlrSignCcMnStatus = "A";
                m.DlrApprDTime = now; m.DlrApprBy = who;
                m.LUDTime = now; m.LUBy = who;
                m.LogLUDateTime = now; m.LogLUBy = who;
                await db.SaveChangesAsync();
                return Results.Ok(new { m.CancelMinutesNo, m.DlrSignCcMnStatus, m.CancelMinutesStatus, m.DlrApprDTime, m.DlrApprBy });
            }

            // Bá»‘n hĂ nh Ä‘á»™ng cĂ²n láº¡i Ä‘á»u yĂªu cáº§u Ä‘áº¡i lĂ½ Ä‘Ă£ duyá»‡t ("A").
            if (m.DlrSignCcMnStatus != "A") return Results.BadRequest(new { error = "DMS40_DlrCtr_CancelMinutes_ApproveDL_InvalidStatus", dlrStatus = m.DlrSignCcMnStatus });

            if (action == "dlr-cancel")
            {
                if (m.HTCSignCcMnStatus != "P") return Results.BadRequest(new { error = "DMS40_DlrCtr_CancelMinutes_CancelDL_InvalidStatus", htcStatus = m.HTCSignCcMnStatus });
                m.DlrSignCcMnStatus = "C"; m.CancelMinutesStatus = "C";
                m.CancelDTime = now; m.CancelBy = who;
                m.LUDTime = now; m.LUBy = who;
                m.LogLUDateTime = now; m.LogLUBy = who;
            }
            else if (action == "htc-appr1")
            {
                if (m.HTCSignCcMnStatus != "P") return Results.BadRequest(new { error = "DMS40_DlrCtr_CancelMinutes_HTCAppr1_InvalidStatus", htcStatus = m.HTCSignCcMnStatus });
                m.HTCSignCcMnStatus = "A1";
                m.HTCAppr1DTime = now; m.HTCAppr1By = who;
                m.LUDTime = now; m.LUBy = who;
                m.LogLUDateTime = now; m.LogLUBy = who;
            }
            else if (action == "htc-appr2")
            {
                if (m.HTCSignCcMnStatus != "A1") return Results.BadRequest(new { error = "DMS40_DlrCtr_CancelMinutes_HTCAppr2_InvalidStatus", htcStatus = m.HTCSignCcMnStatus });
                m.HTCSignCcMnStatus = "A"; m.CancelMinutesStatus = "S";
                m.HTCAppr2DTime = now; m.HTCAppr2By = who;
                m.LUDTime = now; m.LUBy = who;
                m.LogLUDateTime = now; m.LogLUBy = who;
                // đŸ”´ Chá»‰ á»Ÿ BÆ¯á»C NĂ€Y há»£p Ä‘á»“ng má»›i thá»±c sá»± bá»‹ huá»·.
                var c = await db.DmsDealerContracts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DlrCtrNo == m.DlrCtrNo);
                if (c is not null) { c.DlrCtrStatus = "C"; }
            }
            else // reject
            {
                if (m.HTCSignCcMnStatus is not ("P" or "A1")) return Results.BadRequest(new { error = "DMS40_DlrCtr_CancelMinutes_Reject_InvalidStatus", htcStatus = m.HTCSignCcMnStatus });
                m.HTCSignCcMnStatus = "R"; m.CancelMinutesStatus = "C";
                m.RejectDTime = now; m.RejectBy = who;
                m.LUDTime = now; m.LUBy = who;
                m.LogLUDateTime = now; m.LogLUBy = who;
            }
            await db.SaveChangesAsync();
            return Results.Ok(new { m.CancelMinutesNo, m.DlrSignCcMnStatus, m.HTCSignCcMnStatus, m.CancelMinutesStatus, m.LUDTime, m.LUBy });
        }).RequireAuthorization();


        // Há»§y NH phĂ¡t hĂ nh báº£o lĂ£nh MD (FrmDMS40_DlrCtr_CancelBankMD)
        // ===== #182 HOĂ€N Táº¤T / Tá»ª CHá»I biĂªn báº£n huá»· ngĂ¢n hĂ ng báº£o lĂ£nh MD â€” cá»¥m `DMS40_DlrCtr_CancelBankMD_*` =====
        // Nguá»“n: `TERP.BizHTC/DMS40/0.34.Contract.cs` (csproj 125) â€” `_Reject_New20181115` (10152),
        //   `_Finish_New20181115` (10372), `_FinishAndSendMail_New20181115` (10627).
        // BÆ¯á»C 3B: md5 Cáº¢ FILE `e2f3680f` KHá»P 2 mĂ¡y (Ä‘Ă£ Ä‘o á»Ÿ #165, Ä‘o láº¡i váº«n khá»›p).
        // TWIN: cáº£ ba lá»‡nh cĂ³ á»Ÿ **Cáº¢ HAI** bit, cĂ¹ng báº£n `_New20181115`.
        //
        // đŸ”´ CĂ¡ch tĂ¬m ra: láº­p **Báº¢NG ACTION THáº¬T** (luáº­t `C0-ducentesimusquinquagesimusquintus` rĂºt ra sau sá»± cá»‘
        //    port trĂ¹ng #180/#181) â€” quĂ©t 55 endpoint gĂ³i nhiá»u lá»‡nh trong Má»˜T route. Äá»‘i chiáº¿u bá» máº·t WS thĂ¬ cá»¥m
        //    `DMS40_DlrCtr_CancelBankMD` cĂ³ **4 lá»‡nh ghi** mĂ  MiniHTC má»›i cĂ³ GET + POST(táº¡o) â‡’ thiáº¿u cáº£ 3 lá»‡nh dÆ°á»›i.
        //
        // Tráº¡ng thĂ¡i theo `TConst.CancelBankMDStatus` ("N"/"P"/"C"/"A"/"A1"/"A2"/"F"):
        //   Â· `_Reject` : guard **"A"** â†’ **"R"**, ghi `RejectDTime`/`RejectBy`/`RemarkDlr`
        //   Â· `_Finish` : guard **"A"** â†’ **"F"**, ghi `FinishDTime`/`FinishBy`/`RemarkDlr`
        //                 **VĂ€ side-effect lĂªn `DMS40_CT_DealerContract`**: `BankCodeMD = f.BankCodeMD_Upd`
        //                 vá»›i `BankCodeMD_Upd = DBNull.Value` â‡’ **XOĂ ngĂ¢n hĂ ng báº£o lĂ£nh MD khá»i há»£p Ä‘á»“ng**.
        //                 ÄĂ¢y má»›i lĂ  má»¥c Ä‘Ă­ch tháº­t cá»§a "hoĂ n táº¥t biĂªn báº£n huá»· NH báº£o lĂ£nh".
        //   Â· `_FinishAndSendMail` = `_Finish` + xáº¿p lĂ´ gá»­i mail â‡’ port báº±ng cá» `sendMail` (mail **ghi ná»£**).
        //
        // ===== #5826 DUYá»†T/HUá»¶ biĂªn báº£n huá»· NH báº£o lĂ£nh MD â€” PHĂA NGĂ‚N HĂ€NG (`FrmMngBankDMS40_DlrCtr_CancelBankMD`) =====
        // Trace: menu sá»‘ng `FrmBankMain.cs:337` â†’ `btnApprove_Click`/`btnCancel_Click` â†’
        //   `dms40_DlrCtr_CancelBankMDService.DMS40_DlrCtr_CancelBankMD_Approve`/`_Cancel` â†’ WS
        //   `TERP.WSBank/App_Code/WSBank.cs:1510`/`:1570` (CHá»ˆ má»™t báº£n, khĂ´ng cĂ³ overload `_NewYYYYMMDD`) â†’ biz
        //   `0.34.Contract.cs:9718`/`:9935` â€” Cáº¢ HAI cĂ¹ng guard `CancelBankMDStatus.Pending` ("P") rá»“i ráº½ nhĂ¡nh
        //   LOáº I TRá»ª: `_Approve` â†’ "A" (ghi `ApproveDateTime`/`ApproveBy`), `_Cancel` â†’ "C" (ghi `CancelDTime`/
        //   `CancelBy`) â€” Cáº¢ HAI Ä‘á»u ghi thĂªm `RemarkBank` (Cá»˜T RIĂNG, khĂ¡c `Remark` lĂºc táº¡o vĂ  `RemarkDlr` cá»§a
        //   `_Finish`/`_Reject` â€” BA cá»™t ghi chĂº Ä‘á»™c láº­p cá»§a BA vai: Ä‘áº¡i lĂ½ táº¡o / ngĂ¢n hĂ ng duyá»‡t-huá»· / Ä‘áº¡i lĂ½
        //   xĂ¡c nháº­n hoĂ n táº¥t-tá»« chá»‘i).
        // đŸ”´ PHĂT HIá»†N QUAN TRá»ŒNG: thiáº¿u Ä‘Ăºng bÆ°á»›c NĂ€Y (Pâ†’A) khiáº¿n route `_Finish`/`_Reject` (#182, Ä‘Ă£ port trÆ°á»›c
        //   Ä‘Ă³, guard Ä‘Ă²i status="A") KHĂ”NG BAO GIá»œ CHáº Y ÄÆ¯á»¢C qua API â€” vĂ¬ khĂ´ng cĂ³ Ä‘Æ°á»ng nĂ o Ä‘Æ°a biĂªn báº£n tá»« "P"
        //   lĂªn "A". #182 tá»± ghi "thiáº¿u cáº£ 3 lá»‡nh" nhÆ°ng thá»±c ra CHá»ˆ Ä‘Ă³ng 2/3 (Reject+Finish gá»™p 1 route) â€” lá»‡nh
        //   thá»© 3 cĂ²n thiáº¿u (Approve/Cancel, 2 action cĂ¹ng 1 táº§ng Pâ†’{A|C}) chĂ­nh lĂ  cáº·p nĂ y.
        app.MapPost("/api/dmscancelbankmd/{no}/{action}", async (string no, string action, CancelBankMDActionDto? dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            if (action is not ("finish" or "reject" or "approve" or "cancel")) return Results.BadRequest(new { error = "action = finish|reject|approve|cancel" });
            no = no.Trim().ToUpperInvariant();
            var m = await db.DmsCancelBankMDs.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.CancelBankMDNo == no);
            if (m is null) return Results.NotFound(new { no });

            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var now = DateTime.Now;

            if (action is "approve" or "cancel")
            {
                // `_Approve`/`_Cancel` cĂ¹ng guard: `DMS40_DlrCtr_CancelBankMD_CheckDB(..., CancelBankMDStatus.Pending)`.
                if (m.CancelBankMDStatus != "P")
                    return Results.BadRequest(new { error = $"BiĂªn báº£n Ä‘ang á»Ÿ '{m.CancelBankMDStatus}' â€” chá»‰ duyá»‡t/huá»· khi Ä‘ang chá» (P)." });
                m.RemarkBank = dto?.RemarkBank;
                m.LogLUDateTime = now; m.LogLUBy = who;
                m.LUDTime = now; m.LUBy = who;
                if (action == "approve")
                {
                    m.CancelBankMDStatus = "A";
                    m.ApproveDateTime = now; m.ApproveBy = who;
                }
                else
                {
                    m.CancelBankMDStatus = "C";
                    m.CancelDTime = now; m.CancelBy = who;
                }
                await db.SaveChangesAsync();
                return Results.Ok(new { m.CancelBankMDNo, status = m.CancelBankMDStatus, m.DlrCtrNo, m.RemarkBank,
                    m.ApproveDateTime, m.ApproveBy, m.CancelDTime, m.CancelBy });
            }

            // Cáº£ hai lá»‡nh cĂ¹ng guard: `DMS40_DlrCtr_CancelBankMD_CheckDB(..., CancelBankMDStatus.Approved)`.
            if (m.CancelBankMDStatus != "A")
                return Results.BadRequest(new { error = $"BiĂªn báº£n Ä‘ang á»Ÿ '{m.CancelBankMDStatus}' â€” chá»‰ hoĂ n táº¥t/tá»« chá»‘i khi Ä‘Ă£ duyá»‡t (A)." });

            m.RemarkDlr = dto?.RemarkDlr;
            m.LogLUDateTime = now; m.LogLUBy = who;
            m.LUDTime = now; m.LUBy = who;      // nguá»“n ghi Cáº¢ hai cáº·p: LogLU* (nháº­t kĂ½) vĂ  LU* (sá»­a láº§n cuá»‘i)

            string? clearedOn = null;
            if (action == "reject")
            {
                m.CancelBankMDStatus = "R";
                m.RejectDTime = now; m.RejectBy = who;
            }
            else
            {
                m.CancelBankMDStatus = "F";
                m.FinishDTime = now; m.FinishBy = who;
                // đŸ”´ SIDE-EFFECT: hoĂ n táº¥t biĂªn báº£n huá»· â‡’ **gá»¡ ngĂ¢n hĂ ng báº£o lĂ£nh MD khá»i há»£p Ä‘á»“ng Ä‘áº¡i lĂ½**
                //    (`t.BankCodeMD = f.BankCodeMD_Upd`, mĂ  `BankCodeMD_Upd = DBNull.Value`).
                if (!string.IsNullOrWhiteSpace(m.DlrCtrNo))
                {
                    var ctr = await db.DmsDealerContracts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DlrCtrNo == m.DlrCtrNo);
                    if (ctr is null) return Results.BadRequest(new { error = $"KhĂ´ng tĂ¬m tháº¥y há»£p Ä‘á»“ng Ä‘áº¡i lĂ½ {m.DlrCtrNo}.", dlrCtrNo = m.DlrCtrNo });
                    ctr.BankCodeMD = null;
                    ctr.LogLUDateTime = now; ctr.LogLUBy = who;
                    ctr.LUDTime = now; ctr.LUBy = who;
                    clearedOn = ctr.DlrCtrNo;
                }
            }
            await db.SaveChangesAsync();
            return Results.Ok(new { m.CancelBankMDNo, status = m.CancelBankMDStatus, m.DlrCtrNo, m.RemarkDlr,
                m.FinishDTime, m.FinishBy, m.RejectDTime, m.RejectBy,
                bankCodeMDClearedOn = clearedOn,
                mailQueued = (action == "finish" && dto?.SendMail == true) ? "Ná»¢: chÆ°a ná»‘i táº§ng gá»­i mail tháº­t (_FinishAndSendMail)" : null });
        }).RequireAuthorization();


        app.MapGet("/api/dmscancelbankmd", async (AppDbContext db, ITenantContext t, string? dlrCtrNo) =>
        {
            var q = db.DmsCancelBankMDs.Where(m => m.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(dlrCtrNo)) q = q.Where(m => m.DlrCtrNo == dlrCtrNo);
            var items = await q.OrderByDescending(m => m.Id).Take(500).Select(m => new { m.CancelBankMDNo, m.DlrCtrNo, m.BankCodeMD, m.Remark, m.FlagIsDelete, m.CreatedAt,
                m.CancelBankMDStatus, m.FinishDTime, m.FinishBy, m.RejectDTime, m.RejectBy, m.RemarkDlr,
                m.LUDTime, m.LUBy, m.LogLUDateTime, m.LogLUBy }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapPost("/api/dmscancelbankmd", async (DmsCancelBankMDDto dto, AppDbContext db, ITenantContext t) =>
        {
            if (string.IsNullOrWhiteSpace(dto.DlrCtrNo)) return Results.BadRequest(new { error = "Cáº§n sá»‘ há»£p Ä‘á»“ng." });
            var dlr = dto.DlrCtrNo.Trim();
            var c = await db.DmsDealerContracts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DlrCtrNo == dlr);
            if (c is null) return Results.BadRequest(new { error = $"KhĂ´ng tĂ¬m tháº¥y HÄ {dlr}." });
            var seq = await db.DmsCancelBankMDs.CountAsync(m => m.OrgId == t.OrgId && m.DlrCtrNo == dlr) + 1;
            var no = dlr + "." + seq;
            var m = new DmsCancelBankMD { OrgId = t.OrgId, CancelBankMDNo = no, DlrCtrNo = dlr, BankCodeMD = dto.BankCodeMD, Remark = dto.Remark, FlagIsDelete = dto.FlagIsDelete == "1" ? "1" : "0" };
            db.DmsCancelBankMDs.Add(m);
            c.BankCodeMD = null;   // cho phĂ©p chá»n láº¡i NH khĂ¡c (khá»›p btnCancelBankMD gá»‘c)
            await db.SaveChangesAsync();
            return Results.Ok(new { m.CancelBankMDNo, m.DlrCtrNo, message = "Táº¡o há»§y ngĂ¢n hĂ ng phĂ¡t hĂ nh báº£o lĂ£nh thĂ nh cĂ´ng!" });
        }).RequireAuthorization();


        // ===== CĂ´ng vÄƒn báº£o lĂ£nh/claim (GrtClaim â€” port 1:1 FrmNewGrtClaim/FrmMngGrtClaim, 2010.HTC/Sales/GrtClaim) =====
        app.MapGet("/api/grtclaims", async (AppDbContext db, ITenantContext t, string? status, string? dealer) =>
        {
            var q = db.GrtClaims.Where(r => r.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(status)) q = q.Where(r => r.Status == status);
            if (!string.IsNullOrWhiteSpace(dealer)) q = q.Where(r => r.DealerCode == dealer);
            var items = await q.OrderByDescending(r => r.Id).Take(500).Select(r => new
            {
                r.GrtClaimNo, r.DealerCode, r.ContractDate, r.FlagisHTC, r.Status, r.CreatedAt, r.IssuedAt,
                r.SignStatus, r.SignDate, r.SignBy, r.FileSigned, r.CancelDate, r.CancelBy,
                r.RejectDate, r.RejectBy, r.RejectRemark, r.LogLUDateTime, r.LogLUBy,
                r.Remark, r.BankAccountNo, r.NumberOfGuaranteeExt,   // #Round 110 Â§12
                cars = db.GrtClaimDetails.Count(c => c.OrgId == t.OrgId && c.GrtClaimId == r.Id),
                total = db.GrtClaimDetails.Where(c => c.OrgId == t.OrgId && c.GrtClaimId == r.Id).Sum(c => (decimal?)c.UnitPrice) ?? 0
            }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapPost("/api/grtclaims", async (GrtClaimDto dto, AppDbContext db, ITenantContext t) =>
        {
            if (string.IsNullOrWhiteSpace(dto.DealerCode)) return Results.BadRequest(new { error = "Cáº§n mĂ£ Ä‘áº¡i lĂ½." });
            if (string.IsNullOrWhiteSpace(dto.FlagisHTC)) return Results.BadRequest(new { error = "ChÆ°a chá»n phĂ©p nháº­n!" });
            var cars = (dto.Cars ?? new()).Where(c => !string.IsNullOrWhiteSpace(c.VIN)).ToList();
            if (cars.Count == 0) return Results.BadRequest(new { error = "ChÆ°a cĂ³ chi tiáº¿t xe Ä‘á»ƒ táº¡o cĂ´ng vÄƒn." });
            var dupe = cars.GroupBy(c => c.VIN.Trim().ToUpperInvariant()).FirstOrDefault(g => g.Count() > 1);
            if (dupe != null) return Results.BadRequest(new { error = $"VIN {dupe.Key} bá»‹ trĂ¹ng!" });
            var no = "GRT" + DateTime.Now.ToString("yyMMddHHmmss");
            // đŸ”´ Guard nguá»“n (`Pmt_GrtClaimCreate_Multi_New20190312`, Biz.HTC.WH.My.cs:5415-5420):
            //    VIN Ä‘Ă£ náº±m trong má»™t cĂ´ng vÄƒn khĂ¡c vá»›i `VinSignStatus not in ('C')` thĂ¬ **KHĂ”NG thĂªm Ä‘Æ°á»£c**.
            foreach (var vinChk in cars.Select(x => x.VIN.Trim().ToUpperInvariant()).Distinct())
            {
                var dup = await db.GrtClaimDetails.Where(x => x.OrgId == t.OrgId && x.VIN == vinChk && x.VinSignStatus != "C")
                    .Join(db.GrtClaims.Where(h => h.OrgId == t.OrgId), dt => dt.GrtClaimId, h => h.Id, (dt, h) => h.GrtClaimNo)
                    .FirstOrDefaultAsync();
                if (dup != null) return Results.BadRequest(new { error = $"VIN {vinChk} Ä‘Ă£ náº±m trong cĂ´ng vÄƒn {dup} (chÆ°a huá»·)." });
            }
            var r = new GrtClaim
            {
                OrgId = t.OrgId,
                GrtClaimNo = no,
                DealerCode = dto.DealerCode.Trim().ToUpperInvariant(),
                ContractDate = dto.ContractDate,
                FlagisHTC = dto.FlagisHTC.Trim(),
                Status = "Draft",
                Remark = dto.Remark,
                BankAccountNo = dto.BankAccountNo,
                NumberOfGuaranteeExt = dto.NumberOfGuaranteeExt
            };
            db.GrtClaims.Add(r); await db.SaveChangesAsync();
            foreach (var c in cars)
                db.GrtClaimDetails.Add(new GrtClaimDetail { OrgId = t.OrgId, GrtClaimId = r.Id, VIN = c.VIN.Trim().ToUpperInvariant(), UnitPrice = c.UnitPrice, BankCode = c.BankCode });
            await db.SaveChangesAsync();
            return Results.Ok(new { r.GrtClaimNo, cars = cars.Count });
        }).RequireAuthorization();


        app.MapGet("/api/grtclaims/{no}/cars", async (string no, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim().ToUpperInvariant();
            var r = await db.GrtClaims.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.GrtClaimNo == no);
            if (r is null) return Results.NotFound(new { no });
            var cars = await db.GrtClaimDetails.Where(c => c.OrgId == t.OrgId && c.GrtClaimId == r.Id)
                .Select(c => new { c.VIN, c.UnitPrice, c.BankCode, c.VinSignStatus, c.LogLUDateTime, c.LogLUBy }).ToListAsync();
            return Results.Ok(new { r.GrtClaimNo, r.DealerCode, r.ContractDate, r.FlagisHTC, r.Status, r.CreatedAt, r.IssuedAt,
                r.SignStatus, r.SignDate, r.SignBy, r.FileSigned, r.CancelDate, r.CancelBy,
                r.RejectDate, r.RejectBy, r.RejectRemark, r.LogLUDateTime, r.LogLUBy,   // #1367 Â§12
                r.Remark, r.BankAccountNo, r.NumberOfGuaranteeExt,   // #Round 110 Â§12
                count = cars.Count, cars, total = cars.Sum(x => x.UnitPrice),
                signed = cars.Count(x => x.VinSignStatus == "A"), cancelled = cars.Count(x => x.VinSignStatus == "C") });
        }).RequireAuthorization();


        // đŸ”´ KĂ / HUá»¶ theo Tá»ªNG VIN â€” trá»¥c tháº­t cá»§a cá»¥m lĂ  `Pmt_GrtClaimDetail.VinSignStatus`
        // ("P" chÆ°a kĂ½ â†’ "A" Ä‘Ă£ kĂ½, hoáº·c "C" huá»·). Header `Pmt_GrtClaim` KHĂ”NG cĂ³ cá»™t tráº¡ng thĂ¡i,
        // nĂªn endpoint `issue`/`cancel` á»Ÿ cáº¥p cĂ´ng vÄƒn cá»§a port cÅ© lĂ  **bá»‹a** â€” Ä‘Ă£ thay báº±ng thao tĂ¡c theo dĂ²ng.
        app.MapPost("/api/grtclaims/{no}/cars/{vin}/{action}", async (string no, string vin, string action, AppDbContext db, ITenantContext t) =>
        {
            if (action is not ("sign" or "cancel")) return Results.BadRequest(new { error = "action = sign|cancel" });
            no = no.Trim().ToUpperInvariant(); vin = vin.Trim().ToUpperInvariant();
            var r = await db.GrtClaims.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.GrtClaimNo == no);
            if (r is null) return Results.NotFound(new { no });
            var d = await db.GrtClaimDetails.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.GrtClaimId == r.Id && x.VIN == vin);
            if (d is null) return Results.NotFound(new { no, vin });
            if (action == "sign")
            {
                if (d.VinSignStatus != "P") return Results.BadRequest(new { error = $"VIN {vin} Ä‘ang á»Ÿ '{d.VinSignStatus}' â€” chá»‰ kĂ½ khi chÆ°a kĂ½ (P)." });
                d.VinSignStatus = "A";
            }
            else
            {
                if (d.VinSignStatus == "C") return Results.BadRequest(new { error = $"VIN {vin} Ä‘Ă£ huá»·." });
                d.VinSignStatus = "C";
            }
            await db.SaveChangesAsync();
            return Results.Ok(new { r.GrtClaimNo, d.VIN, d.VinSignStatus });
        }).RequireAuthorization();


        // đŸ”´ XOĂ cáº£ cĂ´ng vÄƒn â€” `GrtClaimDelete_New20181115` (BizHTC.Payment.cs:3180): nguá»“n xoĂ¡ tháº³ng
        // `Pmt_GrtClaimDetail` rá»“i `Pmt_GrtClaim`, RBAC `myCommon_CheckHTCDirect`; **khĂ´ng cĂ³ tráº¡ng thĂ¡i huá»· á»Ÿ header**.
        // ===== #172 KĂ / HUá»¶ / XOĂ / Tá»ª CHá»I cĂ´ng vÄƒn báº£o lĂ£nh â€” cá»¥m `Pmt_GrtClaim_*` =====
        // Nguá»“n: `TERP.BizHTC/DataWH/Biz.HTC.WH.My.cs` (csproj 273). BÆ¯á»C 3B: md5 cáº£ file `7ef389d0` KHá»P 2 mĂ¡y.
        //   `_Approve` (5981) Â· `_DelMulti` (6322) Â· `_CancelMulti` (6549) Â· `_RejectGrtClaim` (7745).
        // TWIN: bá»‘n lá»‡nh nĂ y cĂ³ á»Ÿ Cáº¢ hai bit; riĂªng `_ApproveAndSignAndSendMail_New20190531` vĂ  toĂ n bá»™ cá»¥m
        //   `Pmt_GrtClaimExt_*` (5 lá»‡nh) **CHá»ˆ cĂ³ á»Ÿ WS 64-bit** â€” ghi ná»£.
        //
        // đŸ”´ Sá»¬A Má»˜T Káº¾T LUáº¬N SAI cá»§a lÆ°á»£t trÆ°á»›c. Port cÅ© ghi trong `GrtClaim.Status`:
        //    *"Nguá»“n KHĂ”NG cĂ³ cá»™t tráº¡ng thĂ¡i cho HEADER â€¦ `grep GrtClaimStatus` = 0 hit â‡’ Draft/Issued/Cancelled
        //    lĂ  tráº¡ng thĂ¡i Bá»A â€¦ Trá»¥c tráº¡ng thĂ¡i THáº¬T náº±m á»Ÿ DĂ’NG (`VinSignStatus`)."*
        //    Ná»­a sau Ä‘Ăºng, **ná»­a Ä‘áº§u sai**: cá»™t tráº¡ng thĂ¡i header cĂ³ tháº­t, chá»‰ **khĂ´ng tĂªn `GrtClaimStatus`** mĂ  lĂ 
        //    **`SignStatus`** (`TConst.SignStatus`: **"P" chÆ°a kĂ½ Â· "A" Ä‘Ă£ kĂ½ Â· "C" huá»·**). Bá»‘n hĂ m dÆ°á»›i Ä‘Ă¢y Ä‘á»u
        //    guard/ghi chĂ­nh cá»™t Ä‘Ă³ â€” grep sai TĂN nĂªn káº¿t luáº­n sai Sá»° Tá»’N Táº I.
        //
        // Báº£ng tráº¡ng thĂ¡i header tháº­t:
        //   `_Approve`     : guard "P" â†’ "A"  (+ `SignDate`, `FileSigned`; vĂ  kĂ½ Táº¤T Cáº¢ dĂ²ng `VinSignStatus = "A"`)
        //   `_DelMulti`    : guard "P" â†’ xoĂ¡  (chá»‰ xoĂ¡ Ä‘Æ°á»£c cĂ´ng vÄƒn CHÆ¯A kĂ½)
        //   `_CancelMulti` : guard "A" â†’ "C"  (+ `CancelDate`/`CancelBy`) â€” chá»‰ huá»· Ä‘Æ°á»£c cĂ´ng vÄƒn ÄĂƒ kĂ½
        //   `_RejectGrtClaim`: guard "C"      â€” chá»‰ Gá»¬I MAIL tá»« chá»‘i cho cĂ´ng vÄƒn ÄĂƒ HUá»¶; khĂ´ng Ä‘á»•i tráº¡ng thĂ¡i
        // â‡’ luá»“ng tháº­t: kĂ½ (Pâ†’A) â†’ huá»· (Aâ†’C) â†’ gá»­i mail tá»« chá»‘i (C). Cáº£ bá»‘n Ä‘á»u `myCommon_CheckHTCDirect` (ná»£ RBAC fleet).
        app.MapPost("/api/grtclaims/{no}/approve", async (string no, GrtClaimApproveDto? dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            no = no.Trim().ToUpperInvariant();
            var r = await db.GrtClaims.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.GrtClaimNo == no);
            if (r is null) return Results.NotFound(new { no });
            if (r.SignStatus != "P")
                return Results.BadRequest(new { error = $"CĂ´ng vÄƒn Ä‘ang á»Ÿ '{r.SignStatus}' â€” chá»‰ kĂ½ khi chÆ°a kĂ½ (P)." });
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var now = DateTime.Now;

            var lines = await db.GrtClaimDetails.Where(x => x.OrgId == t.OrgId && x.GrtClaimId == r.Id).ToListAsync();
            if (lines.Count == 0) return Results.BadRequest(new { error = "CĂ´ng vÄƒn khĂ´ng cĂ³ dĂ²ng VIN nĂ o." });
            // Nguá»“n kĂ½ TOĂ€N Bá»˜ dĂ²ng trong má»™t lÆ°á»£t: `drScan["VinSignStatus"] = TConst.SignStatus.Signed`.
            foreach (var l in lines) { l.VinSignStatus = "A"; l.LogLUDateTime = now; l.LogLUBy = who; }

            r.SignStatus = "A"; r.SignDate = now; r.SignBy = who;
            r.FileSigned = dto?.FileSigned;     // nguá»“n ghi Ä‘Æ°á»ng dáº«n file Ä‘Ă£ kĂ½ cĂ¹ng lÆ°á»£t
            r.LogLUDateTime = now; r.LogLUBy = who;
            await db.SaveChangesAsync();
            return Results.Ok(new { r.GrtClaimNo, r.SignStatus, r.SignDate, r.SignBy, r.FileSigned, signedLines = lines.Count });
        }).RequireAuthorization();


        // đŸ”´ `_CancelMulti` (6549) vĂ  `_DelMulti` (6322) Ä‘á»u nháº­n NHIá»€U cĂ´ng vÄƒn má»™t lÆ°á»£t (báº£ng Ä‘áº§u vĂ o),
        //    vĂ  **guard tráº¡ng thĂ¡i NGÆ¯á»¢C NHAU**: huá»· Ä‘Ă²i "A" (Ä‘Ă£ kĂ½), xoĂ¡ Ä‘Ă²i "P" (chÆ°a kĂ½).
        app.MapPost("/api/grtclaims/{action}-multi", async (string action, GrtClaimMultiDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            if (action is not ("cancel" or "del")) return Results.NotFound();
            var nos = (dto.GrtClaimNos ?? new()).Select(x => (x ?? "").Trim().ToUpperInvariant()).Where(x => x.Length > 0).Distinct().ToList();
            if (nos.Count == 0) return Results.BadRequest(new { error = "ChÆ°a chá»n cĂ´ng vÄƒn nĂ o." });
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var now = DateTime.Now;
            var wanted = action == "cancel" ? "A" : "P";
            int done = 0, delLines = 0;
            foreach (var n in nos)
            {
                var r = await db.GrtClaims.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.GrtClaimNo == n);
                if (r is null) return Results.BadRequest(new { error = $"CĂ´ng vÄƒn {n} khĂ´ng tá»“n táº¡i.", grtClaimNo = n });
                if (r.SignStatus != wanted)
                    return Results.BadRequest(new { error = $"CĂ´ng vÄƒn {n} Ä‘ang á»Ÿ '{r.SignStatus}' â€” {(action == "cancel" ? "chá»‰ huá»· Ä‘Æ°á»£c cĂ´ng vÄƒn ÄĂƒ kĂ½ (A)" : "chá»‰ xoĂ¡ Ä‘Æ°á»£c cĂ´ng vÄƒn CHÆ¯A kĂ½ (P)")}.", grtClaimNo = n });
                var lines = await db.GrtClaimDetails.Where(x => x.OrgId == t.OrgId && x.GrtClaimId == r.Id).ToListAsync();
                if (action == "cancel")
                {
                    r.SignStatus = "C"; r.CancelDate = now; r.CancelBy = who;
                    r.LogLUDateTime = now; r.LogLUBy = who;
                    // Nguá»“n dá»±ng luĂ´n báº£ng dĂ²ng Ä‘á»ƒ Ä‘á»“ng bá»™ `VinSignStatus` theo header.
                    foreach (var l in lines) { l.VinSignStatus = "C"; l.LogLUDateTime = now; l.LogLUBy = who; }
                }
                else
                {
                    db.GrtClaimDetails.RemoveRange(lines); delLines += lines.Count;
                    db.GrtClaims.Remove(r);
                }
                done++;
            }
            await db.SaveChangesAsync();
            return Results.Ok(new { action, count = done, linesDeleted = delLines });
        }).RequireAuthorization();


        // đŸ”´ `_RejectGrtClaim` (7745): guard header **`SignStatus = "C"` á»Ÿ Cáº¢ HAI láº§n `Pmt_GrtClaim_CheckDB`**
        //    â‡’ Ä‘Ă¢y KHĂ”NG pháº£i bÆ°á»›c Ä‘á»•i tráº¡ng thĂ¡i, mĂ  lĂ  bÆ°á»›c **gá»­i mail tá»« chá»‘i cho cĂ´ng vÄƒn ÄĂƒ HUá»¶**
        //    (`DMS40_Email_BatchSendEmail_Build_SendRejectX` â†’ `_SaveX` â†’ xáº¿p lĂ´ gá»­i).
        // â ï¸ Ná»¢: MiniHTC chÆ°a ná»‘i táº§ng gá»­i mail tháº­t â‡’ chá»‰ ghi má»‘c tá»« chá»‘i vĂ  tráº£ vá» cáº£nh bĂ¡o, KHĂ”NG bá»‹a lĂ´ mail.
        app.MapPost("/api/grtclaims/{no}/reject", async (string no, GrtClaimRejectDto? dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            no = no.Trim().ToUpperInvariant();
            var r = await db.GrtClaims.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.GrtClaimNo == no);
            if (r is null) return Results.NotFound(new { no });
            if (r.SignStatus != "C")
                return Results.BadRequest(new { error = $"CĂ´ng vÄƒn Ä‘ang á»Ÿ '{r.SignStatus}' â€” chá»‰ gá»­i thĂ´ng bĂ¡o tá»« chá»‘i cho cĂ´ng vÄƒn ÄĂƒ HUá»¶ (C)." });
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            r.RejectDate = DateTime.Now; r.RejectBy = who; r.RejectRemark = dto?.Remark;
            r.LogLUDateTime = DateTime.Now; r.LogLUBy = who;
            await db.SaveChangesAsync();
            return Results.Ok(new { r.GrtClaimNo, r.SignStatus, r.RejectDate, r.RejectBy, r.RejectRemark,
                mailQueued = "Ná»¢: chÆ°a ná»‘i táº§ng gá»­i mail tháº­t (DMS40_Email_BatchSendEmail)" });
        }).RequireAuthorization();


        app.MapDelete("/api/grtclaims/{no}", async (string no, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim().ToUpperInvariant();
            var r = await db.GrtClaims.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.GrtClaimNo == no);
            if (r is null) return Results.NotFound(new { no });
            // #172: nguon `_DelMulti` guard `SignStatus = "P"` â€” chi xoa duoc cong van CHUA ky.
            if (r.SignStatus != "P")
                return Results.BadRequest(new { error = $"Cong van dang o '{r.SignStatus}' â€” chi xoa duoc khi chua ky (P)." });
            var lines = await db.GrtClaimDetails.Where(x => x.OrgId == t.OrgId && x.GrtClaimId == r.Id).ToListAsync();
            db.GrtClaimDetails.RemoveRange(lines);
            db.GrtClaims.Remove(r);
            await db.SaveChangesAsync();
            return Results.Ok(new { no, linesDeleted = lines.Count });
        }).RequireAuthorization();


        // ===== YĂªu cáº§u Ä‘Ă³ng thĂ¹ng (CBReq â€” port 1:1 FrmNewCBReq, 2010.HTC/Sales/Purchase) =====
        // ===== #B63 HOP NHAT SONG TRUNG `CBReq`/`StoCBReq` (ca thu 7) =====
        // `CBReq`+`CBReqDetail` va `StoCBReq`+`StoCBReqDtl` cung anh xa `Sto_CBReq`/`Sto_CBReqDetail`,
        // cung khoa nghiep vu `CBReqNo`. Truoc luot nay: luong TAO dung `/api/stocbreqs` ghi vao
        // `StoCBReq*`, con luong DUYET `/api/cbreqs/{no}/{action}` (#179) doc `CBReq*`
        // => YEU CAU TAO RA KHONG DUYET DUOC, va nguoc lai. Bao cao/tim kiem (#B53) cung chia hai nua.
        // Nay MOI SITE tro chung ve `StoCBReq*` (chon vi ten khop bang nguon `Sto_CBReq` va co du cot
        // `CreatedDate`/`CBReqStatus`/`ApprovedBy`/`CreatedBy`). Da chuyen 4 cot cua `CBReqDetail` sang
        // `StoCBReqDtl`: StorageCodeFrom / StorageCodeTo / TypeCB / Remark (du 4 noi Â§12).
        // `CBReq`/`CBReqDetail` giu lai nhung KHONG con duoc ghi (tien le WholesaleDeal #B09, CtmVisit #B62).
        app.MapGet("/api/cbreqs", async (AppDbContext db, ITenantContext t, string? status,
            DateTime? createdDateFrom, DateTime? createdDateTo, string? cbReqNo, string? storageCodeTo, string? vin) =>
        {
            var q = db.StoCBReqs.Where(r => r.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(status)) q = q.Where(r => r.CBReqStatus == status.Trim().ToUpperInvariant());
            if (!string.IsNullOrWhiteSpace(cbReqNo)) { var no = cbReqNo.Trim().ToUpperInvariant(); q = q.Where(r => r.CBReqNo.Contains(no)); }
            if (createdDateFrom.HasValue) q = q.Where(r => r.CreatedDate >= createdDateFrom.Value.Date);
            if (createdDateTo.HasValue)
            {
                var toEnd = createdDateTo.Value.TimeOfDay == TimeSpan.Zero ? createdDateTo.Value.Date.AddDays(1).AddTicks(-1) : createdDateTo.Value;
                q = q.Where(r => r.CreatedDate <= toEnd);
            }
            if (!string.IsNullOrWhiteSpace(storageCodeTo))
            {
                var st = storageCodeTo.Trim().ToUpperInvariant();
                q = q.Where(r => db.StoCBReqDtls.Any(c => c.OrgId == t.OrgId && c.StoCBReqId == r.Id && c.StorageCodeTo != null && c.StorageCodeTo.ToUpper() == st));
            }
            if (!string.IsNullOrWhiteSpace(vin))
            {
                var v = vin.Trim().ToUpperInvariant();
                q = q.Where(r => db.StoCBReqDtls.Any(c => c.OrgId == t.OrgId && c.StoCBReqId == r.Id && c.VIN.Contains(v)));
            }
            var items = await q.OrderByDescending(r => r.Id).Take(500).Select(r => new
            {
                r.CBReqNo, r.CBReqStatus, r.CreatedDate, r.ApprovedAt, r.ApprovedDate, r.ApprovedBy, r.Remark, r.CreatedBy, r.LogLUDateTime, r.LogLUBy,   // #Round126 Â§12
                cars = db.StoCBReqDtls.Count(c => c.OrgId == t.OrgId && c.StoCBReqId == r.Id)
            }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapPost("/api/cbreqs", async (CBReqDto dto, AppDbContext db, ITenantContext t) =>
        {
            var cars = (dto.Cars ?? new()).Where(c => !string.IsNullOrWhiteSpace(c.VIN)).ToList();
            if (cars.Count == 0) return Results.BadRequest(new { error = "Sto_CBReqCreate_TableDetailBeBlank" });
            if (cars.Any(c => string.IsNullOrWhiteSpace(c.StorageCodeTo))) return Results.BadRequest(new { error = "Sto_CBReqCreate_InvalidDetailStorageCodeTo" });
            if (cars.Any(c => !string.IsNullOrWhiteSpace(c.StorageCodeFrom) && c.StorageCodeFrom.Trim().Equals(c.StorageCodeTo.Trim(), StringComparison.OrdinalIgnoreCase)))
                return Results.BadRequest(new { error = "Sto_CBReqCreate_InvalidStorageCodeTo" });
            var dupe = cars.GroupBy(c => c.VIN.Trim().ToUpperInvariant()).FirstOrDefault(g => g.Count() > 1);
            if (dupe != null) return Results.BadRequest(new { error = "Sto_CBReqCreate_DuplicateKeyDetail", vin = dupe.Key });
            var no = "CB" + DateTime.Now.ToString("yyMMddHHmmss");
            var now = DateTime.Now;
            var r = new StoCBReq { OrgId = t.OrgId, CBReqNo = no, CBReqStatus = "P", CreatedDate = now, CreatedBy = "system", LogLUDateTime = now, LogLUBy = "system", Remark = dto.Remark };  // #179: TConst.Stage, khong phai "Draft"
            db.StoCBReqs.Add(r); await db.SaveChangesAsync();
            foreach (var c in cars)
                db.StoCBReqDtls.Add(new StoCBReqDtl { OrgId = t.OrgId, StoCBReqId = r.Id, VIN = c.VIN.Trim().ToUpperInvariant(), StorageCodeFrom = c.StorageCodeFrom, StorageCodeTo = c.StorageCodeTo.Trim().ToUpperInvariant(), TypeCB = c.TypeCB ?? c.LoaiThung, LoaiThung = c.LoaiThung ?? c.TypeCB, Remark = c.Remark, LogLUDateTime = now, LogLUBy = "system" });
            await db.SaveChangesAsync();
            return Results.Ok(new { r.CBReqNo, r.CBReqStatus, r.CreatedDate, r.CreatedBy, r.LogLUDateTime, r.LogLUBy, r.Remark, cars = cars.Count });
        }).RequireAuthorization();


        app.MapGet("/api/cbreqs/{no}/cars", async (string no, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim().ToUpperInvariant();
            var r = await db.StoCBReqs.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.CBReqNo == no);
            if (r is null) return Results.NotFound(new { error = "CommonAppData_CBReqNoNotFound", no });
            var cars = await db.StoCBReqDtls.Where(c => c.OrgId == t.OrgId && c.StoCBReqId == r.Id)
                .Select(c => new { c.VIN, c.StorageCodeFrom, c.StorageCodeTo, c.TypeCB, c.LoaiThung, c.Remark, c.CBReqDtlStatus, c.LogLUDateTime, c.LogLUBy }).ToListAsync();
            return Results.Ok(new { r.CBReqNo, r.CBReqStatus, r.CreatedDate, r.ApprovedAt, r.ApprovedDate, r.ApprovedBy, r.Remark, r.CreatedBy, r.LogLUDateTime, r.LogLUBy, count = cars.Count, cars });   // #Round126 Â§12
        }).RequireAuthorization();


        app.MapPost("/api/cbreqs/{no}/{action}", async (string no, string action, CbReqActionDto? dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            // ===== #179 DUYá»†T / Bá» DUYá»†T yĂªu cáº§u Ä‘Ă³ng thĂ¹ng â€” `Sto_CBReqApprove_New20181119` =====
            // Nguá»“n: `TERP.BizHTC/DataWH/Biz.HTC.WH.cs:115992` (csproj 272).
            // BÆ¯á»C 3B: hĂ m báº¯t Ä‘áº§u **KHĂC DĂ’NG** (laptop 115992 / mĂ¡y 150 115997) â€” cÄƒn theo Má»C HĂ€M (luáº­t #156),
            //   vĂ¹ng 269 dĂ²ng md5 `d14ee3b4` KHá»P. TWIN: WS 32-bit vĂ  64-bit gá»i CĂ™NG báº£n.
            //
            // đŸ”´ Ba sai cá»§a port cÅ©:
            //   1. **Tá»« vá»±ng tráº¡ng thĂ¡i Tá»° Äáº¶T**: port cÅ© dĂ¹ng `"Confirmed"`/`"Cancelled"`. Nguá»“n dĂ¹ng
            //      `TConst.Stage`: `objCBReqStatusNew = bApprove ? Stage.Approved **"A"** : Stage.Rejected **"R"**`,
            //      vĂ  dĂ²ng chi tiáº¿t nháº­n `'A'` / `'R'` (`CBReqDtlStatus`). KhĂ´ng cĂ³ mĂ£ "Confirmed"/"Cancelled" nĂ o.
            //   2. Thiáº¿u háº³n `Remark` â€” nguá»“n nháº­n `strRemark` vĂ  **ghi vĂ o header á»Ÿ Cáº¢ HAI ngáº£**.
            //   3. đŸ”´ Thiáº¿u guard riĂªng cá»§a ngáº£ bá» duyá»‡t (`Sto_CBReqApprove_ExistSto_RearrangeCB`),
            //      nguá»“n ghi rĂµ trong comment: *"Chá»‰ Há»§y YCÄT A khi chÆ°a cĂ³ lá»‡nh ÄT A"* â€”
            //      náº¿u Ä‘Ă£ tá»“n táº¡i **lá»‡nh Ä‘iá»u chuyá»ƒn Ä‘Ă³ng thĂ¹ng** (`Sto_RearrangeCBDetail`) cĂ²n sá»‘ng
            //      (`RearCBDtlStatus not in ('R','C')`) cho cĂ¹ng VIN thĂ¬ **KHĂ”NG Ä‘Æ°á»£c bá» duyá»‡t**.
            // Guard vĂ o: nguá»“n `CheckDB(..., TConst.Stage.Pending)` â€” cáº£ hai ngáº£ Ä‘á»u vĂ o tá»« "P".
            if (action is not ("approve" or "unapprove")) return Results.BadRequest(new { error = "action = approve|unapprove" });
            no = no.Trim().ToUpperInvariant();
            var r = await db.StoCBReqs.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.CBReqNo == no);
            if (r is null) return Results.NotFound(new { error = "CommonAppData_CBReqNoNotFound", no });
            var bApprove = action == "approve";
            // Nguá»“n Biz.HTC.WH.cs:112918-112936 & FrmNewCBReq.cs:560: duyá»‡t vĂ o tá»« "P", há»§y/tá»« chá»‘i cho phĂ©p cáº£ "P" vĂ  "A" (náº¿u chÆ°a cĂ³ lá»‡nh ÄT cĂ²n sá»‘ng)
            if (bApprove ? r.CBReqStatus != "P" : (r.CBReqStatus != "P" && r.CBReqStatus != "A"))
                return Results.BadRequest(new { error = "CommonAppData_CBReqStatusNotMatched", status = r.CBReqStatus });

            var lines = await db.StoCBReqDtls.Where(x => x.OrgId == t.OrgId && x.StoCBReqId == r.Id).ToListAsync();

            if (!bApprove)
            {
                // `Sto_CBReqApprove_ExistSto_RearrangeCB`: Ä‘Ă£ cĂ³ lá»‡nh Ä‘Ă³ng thĂ¹ng cĂ²n sá»‘ng thĂ¬ khĂ´ng huá»· Ä‘Æ°á»£c.
                var vins = lines.Where(l => l.CBReqDtlStatus != "R" && l.CBReqDtlStatus != "C").Select(l => l.VIN).ToList();
                var blocker = await db.StoRearCBDtls.Where(x => x.OrgId == t.OrgId && x.CBReqNo == no
                        && vins.Contains(x.VIN) && x.RearCBDtlStatus != "R" && x.RearCBDtlStatus != "C")
                    .Select(x => new { x.VIN, x.RearCBDtlStatus }).FirstOrDefaultAsync();
                if (blocker is not null)
                    return Results.BadRequest(new { error = "Sto_CBReqApprove_ExistSto_RearrangeCB", vin = blocker.VIN });
            }

            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var now = DateTime.Now;
            // `bApprove ? Stage.Approved : Stage.Rejected`
            r.CBReqStatus = bApprove ? "A" : "R";
            r.Remark = dto?.Remark;                 // nguá»“n ghi Remark á»Ÿ Cáº¢ HAI ngáº£
            r.ApprovedDate = bApprove ? now : null;
            r.ApprovedAt = r.ApprovedDate;
            r.ApprovedBy = who;
            r.LogLUDateTime = now;
            r.LogLUBy = who;
            foreach (var l in lines)
            {
                l.CBReqDtlStatus = r.CBReqStatus;
                l.LogLUDateTime = now;
                l.LogLUBy = who;
            }
            await db.SaveChangesAsync();
            return Results.Ok(new { r.CBReqNo, status = r.CBReqStatus, r.Remark, unapprove = !bApprove, linesUpdated = lines.Count });
        }).RequireAuthorization();


        // ===== Sáº¯p xáº¿p/chuyá»ƒn kho (StorageRearrange/SC â€” port 1:1 FrmNewSC, 2010.HTC/Sales/Purchase) =====
        app.MapGet("/api/storagerearranges", async (AppDbContext db, ITenantContext t, string? status) =>
        {
            var q = db.StorageRearranges.Where(r => r.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(status)) q = q.Where(r => r.Status == status);
            var items = await q.OrderByDescending(r => r.Id).Take(500).Select(r => new
            {
                r.SCNo, r.Status, r.CreatedAt, r.Approved1At, r.ConfirmedAt,
                r.ApprovedBy1, r.Approved2At, r.ApprovedBy2, r.Remark,   // #1232 Â§12
                r.CreatedBy, r.CreatedDate, r.LogLUDateTime, r.LogLUBy,   // #Round121 & #Round128 Â§12
                cars = db.StorageRearrangeDetails.Count(c => c.OrgId == t.OrgId && c.StorageRearrangeId == r.Id)
            }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapPost("/api/storagerearranges", async (StorageRearrangeDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var cars = (dto.Cars ?? new()).Where(c => !string.IsNullOrWhiteSpace(c.VIN)).ToList();
            if (cars.Count == 0) return Results.BadRequest(new { error = "Cáº§n Ă­t nháº¥t 1 VIN.", code = "StorageStorageRearrangeCreate_TableDetailBeBlank" });
            if (cars.Any(c => string.IsNullOrWhiteSpace(c.StorageCodeTo))) return Results.BadRequest(new { error = "MĂ£ kho Ä‘áº¿n khĂ´ng Ä‘Æ°á»£c Ä‘á»ƒ trá»‘ng.", code = "StorageStorageRearrangeCreate_InvalidStorageCodeTo" });
            var dupe = cars.GroupBy(c => c.VIN.Trim().ToUpperInvariant()).FirstOrDefault(g => g.Count() > 1);
            if (dupe != null) return Results.BadRequest(new { error = $"VIN {dupe.Key} bá»‹ trĂ¹ng!", code = "StorageStorageRearrangeCreate_DuplicateKeyDetail" });
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var now = DateTime.Now;
            var no = "SC" + now.ToString("yyMMddHHmmss");
            var r = new StorageRearrange { OrgId = t.OrgId, SCNo = no, Status = "P", Remark = dto.Remark, CreatedBy = who, CreatedDate = dto.CreatedDate ?? now, LogLUDateTime = now, LogLUBy = who };
            db.StorageRearranges.Add(r); await db.SaveChangesAsync();
            foreach (var c in cars)
                db.StorageRearrangeDetails.Add(new StorageRearrangeDetail
                {
                    OrgId = t.OrgId, StorageRearrangeId = r.Id,
                    VIN = c.VIN.Trim().ToUpperInvariant(), StorageCodeFrom = c.StorageCodeFrom, StorageCodeTo = c.StorageCodeTo.Trim().ToUpperInvariant(),
                    Remark = c.Remark, ExpectedStartDate = c.ExpectedStartDate, ExpectedEndDate = c.ExpectedEndDate,
                    CreatedDate = c.CreatedDate ?? now, CreatedBy = c.CreatedBy ?? who,
                    LogLUDateTime = now, LogLUBy = who
                });
            await db.SaveChangesAsync();
            return Results.Ok(new { r.SCNo, cars = cars.Count, r.CreatedBy, r.CreatedDate, r.LogLUDateTime, r.LogLUBy });
        }).RequireAuthorization();


        app.MapGet("/api/storagerearranges/{no}/cars", async (string no, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim().ToUpperInvariant();
            var r = await db.StorageRearranges.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.SCNo == no);
            if (r is null) return Results.NotFound(new { no, error = "KhĂ´ng tĂ¬m tháº¥y phiáº¿u chuyá»ƒn kho.", code = "CommonAppData_StorageStorageRearrangeNotFound" });
            var cars = await db.StorageRearrangeDetails.Where(c => c.OrgId == t.OrgId && c.StorageRearrangeId == r.Id)
                .Select(c => new { c.VIN, c.StorageCodeFrom, c.StorageCodeTo, c.Remark, c.RearrangeDtlStatus, c.ExpectedStartDate, c.ExpectedEndDate,
                    c.RearrangeOutDate, c.RearrangeEndDate, c.ConfirmDate, c.ConfirmBy,
                    c.CreatedDate, c.CreatedBy,   // #Round128 Â§12
                    c.LogLUDateTime, c.LogLUBy }).ToListAsync();   // #Round121 Â§12
            return Results.Ok(new { r.SCNo, r.Status, r.CreatedAt, r.Approved1At, r.ConfirmedAt, r.ApprovedBy1, r.Approved2At, r.ApprovedBy2, r.Remark,
                r.CreatedBy, r.CreatedDate, r.LogLUDateTime, r.LogLUBy,   // #Round121 & #Round128 Â§12
                count = cars.Count, cars });   // #1384 Â§12
        }).RequireAuthorization();


        // action: confirm|cancel (1 bÆ°á»›c, giá»¯ nguyĂªn) hoáº·c approve1|approve2 (2 cáº¥p, khá»›p FrmMngSC: Draftâ†’Approved1â†’Confirmed).
        // đŸ”´ DUYá»†T 2 Cáº¤P â€” `StorageStorageRearrangeApprove1/Approve2_New20181119` (Biz.HTC.WH.cs:68013 / 68245).
        // â ï¸ Nguá»“n KHĂ”NG cĂ³ "xĂ¡c nháº­n"/"huá»·" phiáº¿u chuyá»ƒn kho: port cÅ© tá»± thĂªm `confirm`/`cancel` â€” Ä‘Ă£ bá».
        // â ï¸ Cá» NGHá»CH Äáº¢O nhÆ° cá»¥m báº£o hiá»ƒm: `strFlagUnapprove == Flag.Inactive("0")` má»›i lĂ  **DUYá»†T**.
        // Báº¥t Ä‘á»‘i xá»©ng giá»¯a hai cáº¥p (Ä‘Ăºng nguá»“n, khĂ´ng sáº¯p láº¡i):
        //   Â· cáº¥p 1 khĂ´ng duyá»‡t â‡’ **"R" (tá»« chá»‘i)** Â· cáº¥p 2 khĂ´ng duyá»‡t â‡’ **vá» "P" (bá» duyá»‡t)**.
        // Má»—i cáº¥p lan tráº¡ng thĂ¡i xuá»‘ng Má»ŒI dĂ²ng: 'A1'/'R' á»Ÿ cáº¥p 1, 'A2'/'P' á»Ÿ cáº¥p 2.
        app.MapPost("/api/storagerearranges/{no}/{action}", async (string no, string action, ScApproveDto? dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            if (action is not ("approve1" or "approve2")) return Results.BadRequest(new { error = "action = approve1|approve2" });
            no = no.Trim().ToUpperInvariant();
            var r = await db.StorageRearranges.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.SCNo == no);
            if (r is null) return Results.NotFound(new { no, error = "KhĂ´ng tĂ¬m tháº¥y phiáº¿u chuyá»ƒn kho.", code = "CommonAppData_StorageStorageRearrangeNotFound" });
            var ok = dto?.Approve ?? true;
            var now = DateTime.Now;
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var lines = await db.StorageRearrangeDetails.Where(x => x.OrgId == t.OrgId && x.StorageRearrangeId == r.Id).ToListAsync();
            string dtl;
            if (action == "approve1")
            {
                if (r.Status != "P") return Results.BadRequest(new { error = "Chá»‰ duyá»‡t cáº¥p 1 phiáº¿u Ä‘ang chá» duyá»‡t (P).", code = "CommonAppData_StorageStorageRearrangeStatusNotMatched" });
                r.Status = ok ? "A1" : "R"; dtl = ok ? "A1" : "R";
                r.Approved1At = now; r.ApprovedBy1 = who;
            }
            else
            {
                if (r.Status != "A1") return Results.BadRequest(new { error = "Pháº£i duyá»‡t cáº¥p 1 (A1) trÆ°á»›c khi duyá»‡t cáº¥p 2.", code = "CommonAppData_StorageStorageRearrangeStatusNotMatched" });
                r.Status = ok ? "A2" : "P"; dtl = ok ? "A2" : "P";
                r.Approved2At = now; r.ApprovedBy2 = who;
                if (ok) r.ConfirmedAt = now;
            }
            r.Remark = dto?.Remark;
            r.LogLUDateTime = now; r.LogLUBy = who;
            foreach (var l in lines) { l.RearrangeDtlStatus = dtl; l.LogLUDateTime = now; l.LogLUBy = who; }
            await db.SaveChangesAsync();
            return Results.Ok(new { r.SCNo, status = r.Status, linesUpdated = lines.Count });
        }).RequireAuthorization();


        // đŸ”´ Sá»¬A DĂ’NG â€” `StorageStorageRearrangeDetailUpdate_New20181119` (68475): sá»­a `ExpectedEndDate` +
        // `Remark` cá»§a Má»˜T xe, guard **ngĂ y káº¿t thĂºc dá»± kiáº¿n khĂ´ng Ä‘Æ°á»£c sá»›m hÆ¡n ngĂ y báº¯t Ä‘áº§u dá»± kiáº¿n**.
        app.MapPost("/api/storagerearranges/{no}/cars/{vin}", async (string no, string vin, ScCarUpdateDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            no = no.Trim().ToUpperInvariant(); vin = vin.Trim().ToUpperInvariant();
            var r = await db.StorageRearranges.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.SCNo == no);
            if (r is null) return Results.NotFound(new { no, error = "KhĂ´ng tĂ¬m tháº¥y phiáº¿u chuyá»ƒn kho.", code = "CommonAppData_StorageStorageRearrangeNotFound" });
            var c = await db.StorageRearrangeDetails.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.StorageRearrangeId == r.Id && x.VIN == vin);
            if (c is null) return Results.NotFound(new { no, vin, error = "KhĂ´ng tĂ¬m tháº¥y dĂ²ng chuyá»ƒn kho chi tiáº¿t.", code = "StorageStorageRearrangeDetailUpdate_StorageRearrangeDetailNotFound" });
            if (c.ExpectedStartDate is not null && dto.ExpectedEndDate is not null && c.ExpectedStartDate > dto.ExpectedEndDate)
                return Results.BadRequest(new { error = "NgĂ y káº¿t thĂºc dá»± kiáº¿n khĂ´ng Ä‘Æ°á»£c sá»›m hÆ¡n ngĂ y báº¯t Ä‘áº§u dá»± kiáº¿n.", code = "StorageStorageRearrangeDetailUpdate_InvalidExpectedEndDate" });
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            c.ExpectedEndDate = dto.ExpectedEndDate; c.Remark = dto.Remark;
            c.LogLUDateTime = DateTime.Now; c.LogLUBy = who;
            await db.SaveChangesAsync();
            return Results.Ok(new { no, c.VIN, c.ExpectedStartDate, c.ExpectedEndDate, c.Remark, c.LogLUDateTime, c.LogLUBy });
        }).RequireAuthorization();


        // ===== Äá» nghá»‹ báº£o hiá»ƒm (InsuranceReq â€” port 1:1 FrmNewInsuranceReq, 2010.HTC/Sales/Purchase) =====
        // ===== đŸ”´ #569 Â§12 Bá»N Cá»˜T Há»’ SÆ  HĂƒNG Báº¢O HIá»‚M â€” tá»« `SerInsuranceDebitSearch` (`Debit.cs:1992`) =====
        // DIFF vá»›i `SerCusDebitSearch` (luáº­t #414): hai hĂ m dĂ¹ng **chung khung ba nhĂ¡nh**; khĂ¡c biá»‡t tháº­t náº±m á»Ÿ
        //   **DANH SĂCH Cá»˜T**, Ä‘Ăºng nhÆ° luáº­t dá»± Ä‘oĂ¡n â€” báº£n báº£o hiá»ƒm chá»n thĂªm `si.Address`, `si.Fax`, `si.Website`
        //   (hai cá»™t sau kĂ¨m chĂº thĂ­ch nguyĂªn vÄƒn *"huongkt add (menu danh sach hang bao hiem no)"*), vĂ  **bá»**
        //   `INNER JOIN Ser_Customer` cĂ¹ng cá»™t `d.CusID` khá»i `GROUP BY` (gom theo `d.InsNo`).
        // â ï¸ **HAI Báº¢NG NGUá»’N, Má»˜T KHĂI NIá»†M**: `Ser_Insurance` (há»‡ CarSv, tĂªn á»Ÿ cá»™t `InsVieName`) vĂ 
        //   `Mst_InsuranceCompany` (há»‡ DMSSales, tĂªn á»Ÿ cá»™t `InsCompanyName`) cĂ¹ng Ă¡nh xáº¡ vĂ o báº£ng nĂ y cá»§a MiniHTC.
        //   Bá»‘n cá»™t thĂªm láº¥y theo **há»‡ CarSv**; Ä‘á»«ng nháº§m lĂ  cá»™t cá»§a master DMSSales.
        //
        // ===== đŸ”´ Master Báº¢O HIá»‚M (Mst_InsuranceCompany / Mst_InsuranceType) â€” há»‡ `ERP.V15.DMSSales.Real` =====
        // Há»‡ nĂ y **CHá»ˆ cĂ³ trĂªn mĂ¡y 150**. Cá»•ng `TERP.WSINS` cho cĂ´ng ty báº£o hiá»ƒm Ä‘Äƒng nháº­p tra dá»¯ liá»‡u.
        // đŸ”´ RBAC cá»§a nguá»“n: `and (mit.InsCompanyCode like @strAbilityOfUser)` (`TERP.BizInsurance/InsReq.cs:184`)
        //    â‡’ ngÆ°á»i dĂ¹ng cá»§a cĂ´ng ty báº£o hiá»ƒm **chá»‰ tháº¥y dá»¯ liá»‡u cĂ´ng ty mĂ¬nh**, lá»c báº±ng PATTERN (`like`).
        app.MapGet("/api/insurancecompanies", async (AppDbContext db, ITenantContext t, string? active) =>
        {
            var qy = db.MstInsuranceCompanies.Where(x => x.OrgId == t.OrgId);
            if (active != "all") qy = qy.Where(x => x.FlagActive == "1");
            var items = await qy.OrderBy(x => x.InsCompanyCode).Take(500)
                .Select(x => new { x.Id, x.InsCompanyCode, x.InsCompanyName, x.FlagActive, x.UpdatedAt,
                    x.Address, x.Tel, x.Fax, x.Website })   // #569 Â§12: co o CA GET lan POST
                .ToListAsync();
            return Results.Ok(new
            {
                count = items.Count, items,
                // ===== #569 =====
                columnsFromInsuranceDebitScreen = "Address/Fax/Website â€” nguon SerInsuranceDebitSearch chon them cho MENU DANH SACH HANG BAO HIEM NO",
                twoSourceTablesForOneConcept = "Ser_Insurance (he CarSv) va Mst_InsuranceCompany (he DMSSales) cung anh xa vao bang nay",
                nameColumnDiffersBySystem = "Ser_Insurance.InsVieName vs Mst_InsuranceCompany.InsCompanyName",
            });
        }).RequireAuthorization();


        app.MapPost("/api/insurancecompanies", async (MstInsCompanyDto dto, AppDbContext db, ITenantContext t) =>
        {
            var code = (dto.InsCompanyCode ?? "").Trim().ToUpperInvariant();
            if (code.Length == 0) return Results.BadRequest(new { error = "ChÆ°a nháº­p mĂ£ cĂ´ng ty báº£o hiá»ƒm." });
            var row = await db.MstInsuranceCompanies.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.InsCompanyCode == code);
            if (row is null) { row = new MstInsuranceCompany { OrgId = t.OrgId, InsCompanyCode = code }; db.MstInsuranceCompanies.Add(row); }
            row.InsCompanyName = dto.InsCompanyName;
            if (!string.IsNullOrWhiteSpace(dto.FlagActive)) row.FlagActive = dto.FlagActive!;
            // #569 Â§12 â€” rá»—ng nghÄ©a lĂ  XOĂ TRáº®NG (cĂ¹ng quy Æ°á»›c vá»›i cĂ¡c master khĂ¡c cá»§a MiniHTC).
            row.Address = dto.Address; row.Tel = dto.Tel; row.Fax = dto.Fax; row.Website = dto.Website;
            row.UpdatedAt = DateTime.Now;
            await db.SaveChangesAsync();
            return Results.Ok(new { row.Id, row.InsCompanyCode, row.InsCompanyName, row.FlagActive,
                row.Address, row.Tel, row.Fax, row.Website });
        }).RequireAuthorization();
    }
}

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


        // Chốt 1 đại lý cho 1 tháng.
        // ⚠️ LỆCH NGUỒN CÓ CHỦ Ý: SQL nguồn chỉ `insert…select`, KHÔNG xoá dữ liệu tháng cũ và KHÔNG kiểm
        //    trùng ⇒ chạy job hai lần cùng tháng là **nhân đôi** cả bảng đầu lẫn bảng chi tiết. Ở đây chặn
        //    bằng 409 thay vì âm thầm nhân bản; muốn chốt lại thì DELETE trước (endpoint bên dưới).
        // Hai con số đếm nguồn TỰ TÍNH (đếm nhân viên đang làm / nghỉ trong tháng) — ở đây suy từ chính
        //    danh sách gửi lên theo đúng định nghĩa 20221026: đang làm = SMStatus ∈ {1,2,3}, nghỉ = "0".
        app.MapPost("/api/salesmanofmonth", async (SmOfMonthDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var dealer = (dto.DealerCode ?? "").Trim().ToUpperInvariant();
            if (dealer.Length == 0) return Results.BadRequest(new { error = "Chưa có mã đại lý." });
            var rows = (dto.Details ?? new()).Where(x => !string.IsNullOrWhiteSpace(x.SMCode)).ToList();
            var dupe = rows.GroupBy(x => x.SMCode.Trim().ToUpperInvariant()).FirstOrDefault(g => g.Count() > 1);
            if (dupe is not null) return Results.BadRequest(new { error = $"Nhân viên {dupe.Key} bị trùng trong danh sách." });
            if (await db.HrSalesManOfMonths.AnyAsync(x => x.OrgId == t.OrgId && x.DealerCode == dealer && x.HRMonth == dto.HRMonth))
                return Results.Conflict(new { error = $"Đại lý {dealer} đã chốt tháng này rồi — xoá bản chốt cũ trước khi chốt lại." });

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


        // ---- Họ GPS: phí thuê thiết bị định vị ----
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
                    // guard nguồn đòi TCMS đã "A" ⇒ KHÔNG ký HTV trước được.
                    err = PmtGuard(h.PaymentGPSStatus, h.HTVSignStatus, h.TCMSSignStatus, "A2", "P", "A");
                    if (err is not null) return Results.BadRequest(new { error = err });
                    h.HTVSignStatus = "A"; h.HTVSignDTime = now; h.FilePath = filePath ?? h.FilePath;
                    h.PaymentGPSStatus = "F";       // chỉ chữ ký HTV mới đóng phiếu
                    foreach (var d in dtls) { d.PaymentGPSDtlStatus = "F"; d.LogLUDateTime = now; d.LogLUBy = who; }
                    break;
                default: return Results.BadRequest(new { error = "action = approve1|approve2|cancel|sign-tcms|sign-htv" });
            }
            h.LogLUDateTime = now; h.LogLUBy = who;
            await db.SaveChangesAsync();
            return Results.Ok(new { h.PaymentGPSNo, status = h.PaymentGPSStatus, h.HTVSignStatus, h.TCMSSignStatus });
        }).RequireAuthorization();


        // ---- Họ AVN: thiết bị màn hình giải trí ----
        // ===== 🔴 #5874 `FrmQuanLyThanhToanAVN` gọi `Pmt_PaymentAVN_Get` (`SalesService.cs:35301`) với 8 tham
        //    số — route cũ chỉ có `status`/`month` (2/8). Nguồn khớp CHÍNH XÁC trên MỌI cột (kể cả PaymentAVNNo
        //    VÀ VIN — không LIKE), `CreateDateTime` là khoảng (đệm 00:00:00/23:59:59), `PmtMonth` so CHÍNH XÁC
        //    với "yyyy-MM-01" (client gửi "yyyy-MM"). Thêm đủ 6 tham số còn thiếu, giữ đúng ngữ nghĩa "=".
        app.MapGet("/api/paymentavn", async (AppDbContext db, ITenantContext t, string? status, string? month,
            string? no, string? vin, DateTime? createdFrom, DateTime? createdTo, string? htvSignStatus, string? tcmsSignStatus) =>
        {
            var q = db.PmtPaymentAvns.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(status)) q = q.Where(x => x.PaymentAVNStatus == status);
            if (!string.IsNullOrWhiteSpace(month)) q = q.Where(x => x.PmtMonth == month);
            if (!string.IsNullOrWhiteSpace(no)) q = q.Where(x => x.PaymentAVNNo == no);   // #5874: nguồn khớp CHÍNH XÁC
            if (!string.IsNullOrWhiteSpace(htvSignStatus)) q = q.Where(x => x.HTVSignStatus == htvSignStatus);
            if (!string.IsNullOrWhiteSpace(tcmsSignStatus)) q = q.Where(x => x.TCMSSignStatus == tcmsSignStatus);
            if (createdFrom is not null) q = q.Where(x => x.CreateDateTime >= createdFrom);
            if (createdTo is not null) q = q.Where(x => x.CreateDateTime <= createdTo);
            if (!string.IsNullOrWhiteSpace(vin))   // nguồn khớp CHÍNH XÁC trên Pmt_PaymentAVNDetail.VIN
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


        // ---- Họ Storage: phí lưu kho + phủ sơn ----
        // ⛔ NỢ: phiếu này nguồn do JOB sinh (`Job_Pmt_PaymentStorage_Create`, 0.34.Contract.cs:26138) bằng một
        //    truy vấn tổng hợp lớn (bậc lưu kho × đơn giá × số ngày). Ở đây CHỈ port vòng đời phiếu
        //    (nhập/sửa/duyệt/ký/xoá); THUẬT TOÁN sinh phiếu để một vòng riêng — không bịa công thức.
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


        // #386 Sửa phí che phủ/lưu kho từng VIN — port `Pmt_PaymentStorage_UpdateMulti` (TERP.BizHTC/DMS40/0.34.Contract.cs:26588; màn FrmSuaThanhToanLuuKho).
        app.MapPost("/api/paymentstorage/{no}/update", async (string no, StoragePaymentEditDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
            await PmtStorageUpdate(db, t.OrgId, user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system", no, dto.Lines ?? new())).RequireAuthorization();


        // Xoá phiếu (`Pmt_PaymentStorage_Delete`, 27612).
        // 🔴 Đọc guard theo CHỮ KÝ hàm, KHÔNG theo comment tại chỗ gọi: chữ ký là
        //    (…, strHTVSignStatusListToCheck, strTCMSSignStatusListToCheck, strPaymentStorageStatusListToCheck)
        //    nên bộ ("P","P","P,C") nghĩa là HTV="P", TCMS="P", **Doc ∈ {P,C}** — comment ở chỗ gọi lại
        //    dán nhãn "P,C" cho TCMS, tức GHI SAI. Cùng bộ với Pmt_PaymentPDI_Delete.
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


        // ---- Họ PDI: phí kiểm tra trước giao xe ----
        // ⛔ NỢ: cũng do JOB sinh (`Job_Pmt_PaymentPDI_Create`, 29578) — chỉ port vòng đời phiếu.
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


        // #385 Sửa phí kiểm tra từng VIN — port `Pmt_PaymentPDI_UpdateMulti` (TERP.BizHTC/DMS40/0.34.Contract.cs:30484; màn FrmSuaThanhToanPDI).
        app.MapPost("/api/paymentpdi/{no}/update", async (string no, PdiFeePaymentEditDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
            await PmtPdiUpdate(db, t.OrgId, user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system", no, dto.Lines ?? new())).RequireAuthorization();


        app.MapDelete("/api/paymentpdi/{no}", async (string no, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim().ToUpperInvariant();
            var h = await db.PmtPaymentPdis.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.PmtPDINo == no);
            if (h is null) return Results.NotFound(new { no });
            // Pmt_PaymentPDI_Delete (30961): chữ ký PDI đảo thứ tự — (…, PmtPDIStatus, HTVSign, TCMSSign) —
            // nên bộ ("P,C","P","P") vẫn ra CÙNG luật với họ Storage: Doc ∈ {P,C}, hai chữ ký còn "P".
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
            h.LUDateTime = now; h.LUBy = who;      // chỉ họ PDI có cặp sửa gần nhất
            h.LogLUDateTime = now; h.LogLUBy = who;
            await db.SaveChangesAsync();
            return Results.Ok(new { h.PmtPDINo, status = h.PmtPDIStatus, h.HTVSignStatus, h.TCMSSignStatus });
        }).RequireAuthorization();


        // ---- #137: 12 nhánh chi tiết của đề nghị GD ngân hàng ----
        // Nguồn ghi CẢ 14 bảng trong MỘT lệnh (`RQ_BankingTransactions_SaveX_20220817`), theo kiểu nạp bảng tạm
        // `#input_*` rồi `insert…select` — nên ở đây cũng lưu TRỌN GÓI: xoá sạch 12 nhánh cũ rồi ghi lại.
        // ⚠️ Ghi nhận lỗi NGUỒN (không port): khối "Clear for debug" quên `Drop table #input_RQ_BankingTransGrtLC`
        //    và `…GrtLCDtl` ⇒ hai bảng tạm này rò lại trong phiên; MiniHTC không có bảng tạm nên không tái hiện.
        app.MapPost("/api/bankingtrans/{no}/detail", async (string no, RqBtDetailDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            no = no.Trim().ToUpperInvariant();
            var b = await db.BankingTranses.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.RQ_BankingTransNo == no);
            if (b is null) return Results.NotFound(new { no });
            if (b.BkTransStatus is not ("Draft" or "Rejected")) return Results.BadRequest(new { error = "Chỉ sửa chi tiết khi đề nghị còn ở trạng thái nháp/bị từ chối." });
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
            if (b.BkTransStatus != "Draft") return Results.BadRequest(new { error = "Đề nghị đã gửi." });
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
            if (b.BkTransStatus != "Sent") return Results.BadRequest(new { error = "Chỉ duyệt/từ chối đề nghị đã gửi." });
            if (action == "approve") { b.BkTransStatus = "Approved"; b.ApprovedDate = DateTime.Now; }
            else b.BkTransStatus = "Rejected";
            await db.SaveChangesAsync();
            return Results.Ok(new { b.RQ_BankingTransNo, status = b.BkTransStatus });
        }).RequireAuthorization();


        // ===== Biên bản giao xe (DlvMinutes — port 1:1 FrmDealerNewDlvMinutes/FrmHTCNewDlvMinutes, 2010.HTC/Sales/DlvMinutes) =====
        // ⛔ HỢP NHẤT NỢ ### C0 (treo từ #14, xử lý #60): cụm `/api/dlvminutes` trước đây ghi vào bộ
        // `DlvMinutes` (bảng "DlvMinutesSet") RIÊNG, trong khi `/api/transpdlv` ghi vào
        // `TranspDlvConfirm` + `TranspDlvConfirmCar` + `DlvMinutesCheckItem` — **cùng bảng nguồn `Sto_DlvMinutes`**.
        // Hợp nhất theo kiểu BỔ KHUYẾT: giữ bộ có 2 phía duyệt F/T + checklist dạng BẢNG,
        // và mang TUYẾN vận chuyển từ bộ cũ sang — nhưng đặt ở **DÒNG XE**, đúng mô hình nguồn.
        // ===== #159: DUYỆT BIÊN BẢN GIAO XE — ghi ngược NGÀY XUẤT KHO lên chứng từ nguồn =====
        // Nguồn: `Sto_DlvMinutes_Approve_New20190416` (DataWH/Biz.HTC.WH.cs:138340, csproj 272).
        // BƯỚC 3B: vùng hàm md5 78160161 khớp 2 máy (laptop 138340 / máy 150 138345 — căn theo MỐC HÀM).
        // TWIN: CẢ HAI WS đều gọi `_New20190416` ⇒ không lệch.
        //
        // 🔴 Đây là side-effect mà port cũ bỏ sót TRỌN VẸN: duyệt biên bản không chỉ đổi trạng thái biên bản,
        //    mà còn ghi "ngày xuất kho" NGƯỢC lên **chứng từ nguồn** của từng xe. Bốn nhánh theo loại chứng từ,
        //    mỗi nhánh một CỘT KHÁC TÊN — chính vì khác tên nên khi port từng màn riêng lẻ thì không ai thấy:
        //      Car_DeliveryOrderDetail   → DeliveryOutDate    (lệnh giao xe)
        //      Sto_StorageRearrangeDetail→ RearrangeOutDate   (điều chuyển kho)   — guard: dòng đang "A2" hoặc "F"
        //      Sto_CarRetrieveDetail     → RetrieveOutDate    (thu hồi xe)
        //      Sto_RearrangeCBDetail     → RearCBOutDate      (điều chuyển đóng thùng)
        //                                   — chỉ khi TypeCB ≠ ChuaDongThung; guard: dòng đang "A" hoặc "F"
        // 🔴 Trạng thái biên bản: nguồn đặt `Approved` khi duyệt, `Rejected` khi bỏ duyệt
        //    (`bFromApprove = FlagUnapprove == "0"`).
        app.MapPost("/api/dlvminutes/{no}/approve", async (string no, DlvMinutesApproveDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            no = no.Trim().ToUpperInvariant();
            var m = await db.TranspDlvConfirms.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DlvMinutesNo == no);
            if (m is null) return Results.NotFound(new { error = "ErrHTC.CommonAppData_Sto_DlvMinutesNotFound", no });
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system"; var now = DateTime.Now;
            var outDate = dto.DeliveryOutDate ?? now;
            var unapprove = (dto.FlagUnapprove ?? "0").Trim() == "1";

            // 🔴 #200 GUARD CÒN THIẾU — `// Check DlvMnNo:` (DataWH/Biz.HTC.WH.cs:138651-138675).
            //    Nguồn kiểm trên bảng tạm: `SDMDlvMnNo is null OR SMDFDlvMnStatus not in ('P')` ⇒ ném
            //    `Sto_DlvMinutes_Approve_InvalidTransportReqStatus`. Tức biên bản phải tồn tại VÀ đang ở "P".
            //    🔴 Guard này áp cho **CẢ HAI** nhánh: `strFromFlagUnapprove` chỉ quyết định ghi "A" hay "R",
            //    KHÔNG nới guard. Nghĩa là nhánh false là **TỪ CHỐI** (P → R), không phải "bỏ duyệt" (A → P).
            if (m.FDlvMnStatus != "P")
                return Results.BadRequest(new { error = "ErrHTC.Sto_DlvMinutes_Approve_InvalidTransportReqStatus", message = "Biên bản bàn giao không ở trạng thái chờ duyệt (P)", current = m.FDlvMnStatus });

            // nguồn: bFromApprove = (FlagUnapprove == Flag.Inactive) ⇒ Approved, ngược lại Rejected (TỪ CHỐI).
            m.FDlvMnStatus = unapprove ? "R" : "A";
            if (!unapprove) { m.FApprovedDate = now; m.FApprovedBy = who; }

            var vins = (dto.Vins ?? new()).Select(v => (v ?? "").Trim().ToUpperInvariant()).Where(v => v.Length > 0).ToList();
            if (vins.Count == 0)
                vins = await db.TranspDlvConfirmCars.Where(c => c.OrgId == t.OrgId && c.TranspDlvConfirmId == m.Id)
                    .Select(c => c.VIN).ToListAsync();   // khoá nối là Id, không phải số biên bản

            int doHit = 0, rearrHit = 0, retrHit = 0, cbHit = 0; var skipped = new List<string>();
            foreach (var vin in vins)
            {
                // (1) lệnh giao xe
                foreach (var x in await db.DeliveryOrderCars.Where(x => x.OrgId == t.OrgId && x.Vin == vin).ToListAsync())
                { x.DeliveryOutDate = outDate; doHit++; }

                // (2) điều chuyển kho — guard trạng thái dòng "A2"/"F" đúng như nguồn
                foreach (var x in await db.StorageRearrangeDetails.Where(x => x.OrgId == t.OrgId && x.VIN == vin).ToListAsync())
                {
                    if (x.RearrangeDtlStatus is not ("A2" or "F")) { skipped.Add($"{vin}: điều chuyển kho đang \"{x.RearrangeDtlStatus}\""); continue; }
                    x.RearrangeOutDate = outDate; rearrHit++;
                }

                // (3) thu hồi xe
                foreach (var x in await db.CarRetrieves.Where(x => x.OrgId == t.OrgId && x.Vin == vin).ToListAsync())
                { x.RetrieveOutDate = outDate; retrHit++; }

                // (4) điều chuyển đóng thùng — guard trạng thái dòng "A"/"F"
                foreach (var x in await db.StoRearCBDtls.Where(x => x.OrgId == t.OrgId && x.VIN == vin).ToListAsync())
                {
                    if (x.RearCBDtlStatus is not ("A" or "F")) { skipped.Add($"{vin}: đóng thùng đang \"{x.RearCBDtlStatus}\""); continue; }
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
                m.TPlateNo, m.TDriverId, m.TDriverName, m.TGPSDvStatus, m.TRemark, m.TStatusIaKm, m.TStatusIaRemark,   // #1424 §12
                m.CorrectDate, m.CorrectBy, m.TFValReal, m.TPValReal, m.TFRemark, m.TFInputDate, m.TFInputBy,
                m.TFVCode, m.TFValSys, m.TPValSys, m.TPVCode, m.GPSDvNo, m.DlvEndGPSDateTime, m.DlvEndGPSBy, m.GPSDvAddress, m.GPSDvResponse, m.DlvEndDateTime, m.DlvEndBy,
                m.FGPSDvStatus, m.ExpectedDlvEndDate, m.MTFHExpectedDlvEndDate, // #Round113 §12
                m.DeliveryOrderNo, m.CreatedBy, // #Round122 §12
                m.DlvStartDate, m.DlvEndDate, m.FProvinceCode, m.TProvinceCode, m.FDistrictCode, m.TDistrictCode, // Wave 3 §12: đồng bộ header cho /confirm
                cars = db.TranspDlvConfirmCars.Count(c => c.OrgId == t.OrgId && c.TranspDlvConfirmId == m.Id),
            }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapPost("/api/dlvminutes", async (DlvMinutesDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            if (string.IsNullOrWhiteSpace(dto.VIN)) return Results.BadRequest(new { error = "ErrHTC.Sto_DlvMinutesCreate_VINIsEmpty", message = "Cần VIN." });
            if (string.IsNullOrWhiteSpace(dto.TransporterCode)) return Results.BadRequest(new { error = "ErrHTC.Sto_DlvMinutesCreate_TransporterCodeIsEmpty", message = "Cần đơn vị vận tải." });
            var no = "DLV" + DateTime.Now.ToString("yyMMddHHmmss");
            // #327 "Get TFVCode,TFValSys" — Sto_DlvMinutes_Create_New20190416 (Biz.HTC.WH.cs:88380-88432): tra Mst_TranspFee
            // ⋈ Mst_TranspFeeVer(FlagActive='1') theo model của VIN (Car_VIN) + tỉnh/huyện đi-đến + nhà vận tải; CHỈ khi ra
            // ĐÚNG 1 dòng mới gán TFVCode/TFValSys/TFValReal (= ValFee), ngược lại để NULL. Nguồn KHÔNG nhận TFVCode từ client
            // ⇒ dto.TFVCode (port cũ #169) bị bỏ qua.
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
                FDlvMnStatus = "P", TDlvMnStatus = "P",     // hai phía duyệt ĐỘC LẬP (TConst.Stage)
                // Wave 3 fix: ghi đồng thời DlvStartDate/DlvEndDate & tỉnh/huyện đi-đến lên HEADER để /confirm kiểm ngày xuất kho và tính phạt
                DlvStartDate = dto.DlvStartDate, DlvEndDate = dto.DlvEndDate,
                FProvinceCode = dto.FProvinceCode, TProvinceCode = dto.TProvinceCode,
                FDistrictCode = dto.FDistrictCode, TDistrictCode = dto.TDistrictCode,
                // #169: bản biểu phí áp cho biên bản — bước xác nhận đọc lại cột này để tra ExpectedDays.
                TFVCode = fee?.TFVCode, TFValSys = fee?.ValFee, TFValReal = fee?.ValFee ?? 0m,
                FGPSDvStatus = dto.FGPSDvStatus, ExpectedDlvEndDate = dto.ExpectedDlvEndDate, MTFHExpectedDlvEndDate = dto.MTFHExpectedDlvEndDate, // #Round113 §12
                DeliveryOrderNo = dto.DeliveryOrderNo, CreatedBy = dto.CreatedBy ?? who // #Round122 §12
            };
            db.TranspDlvConfirms.Add(m); await db.SaveChangesAsync();

            // Tuyến đi theo XE (đúng mô hình nguồn) và đồng bộ cùng header.
            db.TranspDlvConfirmCars.Add(new TranspDlvConfirmCar
            {
                OrgId = t.OrgId, TranspDlvConfirmId = m.Id, VIN = dto.VIN.Trim().ToUpperInvariant(),
                FProvinceCode = dto.FProvinceCode, TProvinceCode = dto.TProvinceCode,
                FDistrictCode = dto.FDistrictCode, TDistrictCode = dto.TDistrictCode,
                DriverCode = dto.DriverCode, DlvStartDate = dto.DlvStartDate, DlvEndDate = dto.DlvEndDate,
            });

            // Checklist: bộ cũ lưu JSON, bộ giữ lưu thành BẢNG (DlvMinutesCheckItem) — ghi theo bảng.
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
            return Results.Ok(new { m.DlvMinutesNo, m.TransporterCode, m.DealerCode, m.CreatedAt,   // #1424 §12
                m.FDlvMnStatus, m.TDlvMnStatus, m.FApprovedDate, m.FApprovedBy, m.TApprovedDate, m.TApprovedBy,
                m.DlvStartDate, m.DlvEndDate, m.FProvinceCode, m.TProvinceCode, m.FDistrictCode, m.TDistrictCode,
                m.TPlateNo, m.TDriverId, m.TDriverName, m.TGPSDvStatus, m.TRemark, m.TStatusIaKm, m.TStatusIaRemark,
                m.CorrectDate, m.CorrectBy, m.TFValReal, m.TPValReal, m.TFRemark, m.TFInputDate, m.TFInputBy,
                m.TFVCode, m.TPValSys, m.TPVCode, m.GPSDvNo, m.DlvEndGPSDateTime, m.DlvEndGPSBy,
                m.GPSDvAddress, m.GPSDvResponse, m.DlvEndDateTime, m.DlvEndBy,
                m.FGPSDvStatus, m.ExpectedDlvEndDate, m.MTFHExpectedDlvEndDate, // #Round113 §12
                m.DeliveryOrderNo, m.CreatedBy, // #Round122 §12
                cars, checklist });
        }).RequireAuthorization();


        // Hỗ trợ sửa biên bản theo lô — khoá là CẶP (số biên bản, VIN): một biên bản chở nhiều xe, mỗi xe một tuyến.
        // ===== #168 nhập phí vận chuyển thực tế — `Sto_DlvMinutes_InputFee_New20190416` =====
        // Nguồn: `TERP.BizHTC/BizHTC.Storage.DlvMinutes.cs:8811` (csproj 120). BƯỚC 3B: md5 cả file `0b3b957d` KHỚP 2 máy.
        // TWIN: WS 32-bit và 64-bit gọi **cùng** bản `_New20190416` cho cả cụm (chỉ `_DeleteSupport` là 64-bit-only).
        // 🔴 Cờ `strFlagFeeOrPer` chỉ nhận **"FEE"** hoặc **"PER"**, **mỗi lần chỉ nhập MỘT trong hai**:
        //    "FEE" ⇒ `TFValReal` (phí vận chuyển), "PER" ⇒ `TPValReal` (phạt trễ hạn). Cờ khác ⇒ `InputFee_InvalidFeeOrPer`.
        // ===== #169 ĐẠI LÝ XÁC NHẬN nhận xe — `Sto_DlvMinutes_Confirm_New20190416` =====
        // Nguồn: `TERP.BizHTC/BizHTC.Storage.DlvMinutes.cs:2822` (csproj 120). BƯỚC 3B: md5 cả file `0b3b957d` KHỚP 2 máy.
        // TWIN: WS 32-bit và 64-bit gọi CÙNG bản `_New20190416`.
        // Đây là đầu NHẬN, đối xứng với `/approve` (đầu GỬI) đã port: nó đóng trục `TDlvMnStatus`.
        //
        // 🔴 NĂM guard, và một CÔNG THỨC PHẠT — port cũ không có gì:
        //   1. Vận tải tại nơi nhận đủ CẢ BA (`Confirm_InvalidTTVanTai`).
        //   2. `FDlvMnStatus = "A"` **và** `TDlvMnStatus = "P"` (`Confirm_InvalidStatus`) — đầu gửi duyệt xong đầu nhận mới ký.
        //   3. `DlvStartDate <= DlvEndDate` (`Confirm_InvalidDateEnd`).
        //   4. 🔴 **LUẬT 12 GIỜ TRƯA**:
        //        · bấm **trước 12h** ⇒ được nhập ngày nhận LÙI, nhưng nếu giữa ngày nhận và hôm nay còn
        //          **ngày LÀM VIỆC** nào trong `Mst_Calendar` (`CalendarType='WorkingDay'`, `StatusValue=0`)
        //          thì chặn (`Confirm_HolidayNotBeSet`) — tức chỉ được lùi qua chuỗi ngày NGHỈ;
        //        · bấm **sau 12h** ⇒ ngày nhận **bắt buộc = hôm nay** (`Create_InvalidDlvEndDate`).
        //   5. Phải có bản biểu phạt đang hiệu lực (`Confirm_InvalidPenaltyVer`).
        // ===== #170 SỬA NGÀY NHẬN XE sau khi biên bản đã chốt — `Sto_DlvMinutes_UpdateDlvEndDate_New20181115` =====
        // Nguồn: `TERP.BizHTC/BizHTC.Storage.DlvMinutes.cs:9329` (csproj 120). BƯỚC 3B: md5 cả file `0b3b957d` KHỚP 2 máy.
        // TWIN: WS 32-bit và 64-bit gọi CÙNG bản `_New20181115`.
        //
        // ⚠️ KHÁC HẲN `/api/dlvminutes/update-dates` đã có: cái đó sửa **ngày XUẤT kho** (`DlvStartDate`) hàng loạt
        //    và ghi lịch sử; cái này sửa **ngày NHẬN xe** (`DlvEndDate`) của MỘT biên bản đã chốt hai đầu,
        //    rồi **lan ngược** ngày đó sang chứng từ gốc.
        //
        // 🔴 BA guard:
        //   1. `FDlvMnStatus = "A"` **và** `TDlvMnStatus = "A"` (`UpdateDlvEndDate_InvalidStatus`) — cả hai đầu đã chốt.
        //   2. `DlvStartDate <= DlvEndDate` (`UpdateDlvEndDate_InvalidDateEnd`).
        //   3. Ngày nhận **không được rỗng** (`UpdateDlvEndDate_DateEndIsNotNull`).
        //   4. Phải join được dòng YCVT `Sto_TranspReqDtl` với `TranspReqDtlStatus ∈ {"A","F"}` (`Approve_JoinTransReq`).
        //
        // 🔴 LAN NGƯỢC theo `TranspReqType` của DÒNG YCVT (`TConst.Sto_TranspReqType`) — bốn nhánh LOẠI TRỪ nhau:
        //   · "CARTRANSPORT"     → `Car_DeliveryOrderDetail`: `DeliveryEndDate`, `ConfirmStatus = "F"`, `ConfirmDate`/`ConfirmBy`
        //                          **và** `DLS_DealDetail`: `DeliveryDate`, `DeliveryStatus = "A"`, `ConfirmDate`/`ConfirmBy`
        //   · "STORAGEREARRANGE" → `Sto_StorageRearrangeDetail`: `RearrangeEndDate`, `ConfirmDate`/`ConfirmBy`
        //   · "CARRETRIEVE"      → `Sto_CarRetrieveDetail`: `RetrieveEndDate`
        //   · "STORAGEREARRCB"   → `Sto_RearrangeCBDetail`: `RearCBEndDate`, `ConfirmDate`/`ConfirmBy`
        app.MapPost("/api/dlvminutes/{no}/update-enddate", async (string no, DlvUpdEndDateDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            no = no.Trim().ToUpperInvariant();
            var m = await db.TranspDlvConfirms.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DlvMinutesNo.ToUpper() == no);
            if (m is null) return Results.NotFound(new { error = "ErrHTC.CommonAppData_Sto_DlvMinutesNotFound", no });
            if (m.FDlvMnStatus != "A" || m.TDlvMnStatus != "A")
                return Results.BadRequest(new { error = "ErrHTC.Sto_DlvMinutes_UpdateEndDate_InvalidStatus", message = $"Chỉ sửa ngày nhận khi CẢ HAI đầu đã duyệt (đang là F='{m.FDlvMnStatus}', T='{m.TDlvMnStatus}')." });
            if (dto.DlvEndDate is null) return Results.BadRequest(new { error = "ErrHTC.Sto_DlvMinutes_UpdateEndDate_EndDateIsEmpty", message = "Ngày nhận xe không được để trống." });
            var endDate = dto.DlvEndDate.Value;
            if (m.DlvStartDate is not null && m.DlvStartDate.Value > endDate)
                return Results.BadRequest(new { error = "ErrHTC.Sto_DlvMinutes_UpdateEndDate_InvalidDate_LessThanStartDate", message = $"Ngày nhận xe ({endDate:yyyy-MM-dd}) không được trước ngày xuất kho ({m.DlvStartDate:yyyy-MM-dd})." });

            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var now = DateTime.Now;

            var vins = await db.TranspDlvConfirmCars.Where(c => c.OrgId == t.OrgId && c.TranspDlvConfirmId == m.Id)
                .Select(c => c.VIN).ToListAsync();
            if (vins.Count == 0) return Results.BadRequest(new { error = "ErrHTC.Sto_DlvMinutes_UpdateEndDate_CarListIsEmpty", message = "Biên bản không có xe nào." });

            m.DlvEndDate = endDate;
            int doHit = 0, rearrHit = 0, retrHit = 0, cbHit = 0;
            var skipped = new List<string>();

            foreach (var vin in vins)
            {
                // Dòng YCVT quyết định lan sang chứng từ NÀO — guard `TranspReqDtlStatus ∈ {"A","F"}`.
                var dtl = await db.RetrieveReqCars.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Vin == vin
                    && (x.TranspReqDtlStatus == "A" || x.TranspReqDtlStatus == "F"));
                if (dtl is null) { skipped.Add($"{vin}: không có dòng yêu cầu vận chuyển ở trạng thái A/F"); continue; }
                var reqType = (dtl.TranspReqType ?? "").Trim().ToUpperInvariant();

                if (reqType == "CARTRANSPORT")
                {
                    foreach (var x in await db.DeliveryOrderCars.Where(x => x.OrgId == t.OrgId && x.Vin == vin).ToListAsync())
                    {
                        x.DeliveryEndDate = endDate;
                        x.ConfirmStatus = "F";                       // nguồn: TConst.Stage.Finished
                        x.ConfirmDate = now; x.ConfirmBy = who;
                        x.LogLUDateTime = now; x.LogLUBy = who;
                        doHit++;
                    }
                    // ĐÃ TRẢ NỢ 1:1 theo BizHTC.Storage.DlvMinutes.cs:9562-9645 (Sto_DlvMinutes_UpdateDlvEndDate_New20181115):
                    // Nhánh CARTRANSPORT cập nhật DLS_DealDetail (DealerDealDetail) cho xe tương ứng.
                    foreach (var dealDtl in await db.DealerDealDetails.Where(x => x.OrgId == t.OrgId && (x.CarId == vin || x.VIN == vin)).ToListAsync())
                    {
                        dealDtl.DeliveryDate = endDate;
                        dealDtl.DeliveryStatus = "A";                    // nguồn: TConst.Stage.Approved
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
                        // 🔴 LỆCH CÓ CHỦ ĐÍCH: nguồn gán `LogLUDateTime = LogLUBy = objDlvEndDate` cho nhánh này —
                        //    tức nhét NGÀY vào cột NGƯỜI. Đây là lỗi copy-paste hiển nhiên của nguồn (ba nhánh kia
                        //    đều gán đúng `DateTime.Now` / `strPartnerUserCode`), không phải luật nghiệp vụ ⇒ ghi đúng.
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
                else skipped.Add($"{vin}: loại yêu cầu vận chuyển \"{reqType}\" không thuộc bốn loại nguồn xử lý");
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
                return Results.BadRequest(new { error = "Thiếu thông tin vận tải tại nơi nhận (biển số / CMND lái xe / tên lái xe)." });
            if (m.FDlvMnStatus != "A" || m.TDlvMnStatus != "P")
                return Results.BadRequest(new { error = $"Trạng thái không cho xác nhận (đầu gửi='{m.FDlvMnStatus}', đầu nhận='{m.TDlvMnStatus}'): đầu gửi phải đã duyệt (A) và đầu nhận còn chờ (P)." });
            if (dto.DlvEndDate is null) return Results.BadRequest(new { error = "Chưa nhập ngày nhận xe." });
            var endDate = dto.DlvEndDate.Value;
            if (m.DlvStartDate is not null && m.DlvStartDate.Value > endDate)
                return Results.BadRequest(new { error = $"Ngày nhận xe ({endDate:yyyy-MM-dd}) không được trước ngày xuất kho ({m.DlvStartDate:yyyy-MM-dd})." });

            var now = DateTime.Now;
            var noon = now.Date.AddHours(12);
            if (now <= noon)
            {
                // Trước 12h: chỉ được lùi ngày nhận qua chuỗi ngày NGHỈ — còn ngày làm việc xen giữa là chặn.
                var hasWorkingDay = await db.MstCalendars.AnyAsync(c => c.OrgId == t.OrgId
                    && c.CalendarType == "WorkingDay" && c.StatusValue == "0"
                    && c.Date > endDate.Date && c.Date < now.Date);
                if (hasWorkingDay)
                    return Results.BadRequest(new { error = $"Giữa ngày nhận ({endDate:yyyy-MM-dd}) và hôm nay còn ngày làm việc — không lùi ngày nhận được." });
            }
            else if (endDate.Date != now.Date)
                return Results.BadRequest(new { error = $"Sau 12h trưa chỉ được nhập ngày nhận là hôm nay ({now:yyyy-MM-dd})." });

            // Bản biểu PHẠT đang hiệu lực (nguồn: `Mst_TranspPenaltyVer` top 1 theo `FlagActive='1'`).
            var pen = await db.TranspFees.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.FlagPenaltyVer == "1");
            if (pen is null) return Results.BadRequest(new { error = "Chưa thiết lập bản biểu phạt trễ hạn đang hiệu lực." });

            // Biểu phí của ĐÚNG tuyến (tỉnh/huyện đi–đến + nhà vận chuyển + model xe suy từ VIN) ⇒ số ngày ĐỊNH MỨC.
            var firstVin = await db.TranspDlvConfirmCars.Where(c => c.OrgId == t.OrgId && c.TranspDlvConfirmId == m.Id)
                .Select(c => c.VIN).FirstOrDefaultAsync();
            string? modelCode = firstVin is null ? null
                : await db.CarVinMasters.Where(v => v.OrgId == t.OrgId && v.VIN == firstVin).Select(v => v.ModelCode).FirstOrDefaultAsync();
            var fee = modelCode is null ? null : await db.TranspFees.FirstOrDefaultAsync(f => f.OrgId == t.OrgId
                && f.TFVCode == m.TFVCode && f.ProvinceCodeFrom == m.FProvinceCode && f.ProvinceCodeTo == m.TProvinceCode
                && f.DistrictCodeFrom == m.FDistrictCode && f.DistrictCodeTo == m.TDistrictCode
                && f.TransporterCode == m.TransporterCode && f.ModelCode == modelCode);

            // 🔴 Không có biểu phí khớp ⇒ nguồn KHÔNG ném lỗi (throw bị comment) và nhánh tính phạt nằm trong `else`
            //    ⇒ kết quả là KHÔNG PHẠT. Giữ đúng, không "tiện tay" phạt từ ngày 0.
            decimal penalty = 0m;
            int lateDays = 0;
            if (fee is not null && m.DlvStartDate is not null)
            {
                var span = (endDate.Date - m.DlvStartDate.Value.Date).Days;
                lateDays = span - fee.ExpectedDays;
                // Bậc thang GIẢM DẦN: ngày trễ đầu chịu ValBased + (n−1)·ValEx, ngày trễ cuối chỉ ValBased.
                for (int i = lateDays; i > 0; i--) penalty += pen.ValBased + (i - 1) * pen.ValEx;
                if (lateDays < 0) lateDays = 0;
            }

            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            m.TDlvMnStatus = "A";
            // ⚠️ Nguồn ghi `TApprovedDate` bằng **"yyyy-MM-dd"** (chỉ NGÀY, comment 20140106) — không phải cả giờ.
            m.TApprovedDate = now.Date; m.TApprovedBy = who;
            m.DlvEndDate = endDate;
            m.DlvEndDateTime = now; m.DlvEndBy = who;     // mốc bấm "Lưu", khác ngày nhận xe
            m.TPValSys = penalty; m.TPValReal = penalty;  // nguồn gán TPValReal = TPValSys ngay tại đây
            m.TPVCode = pen.TPVCode;
            m.TPlateNo = plate; m.TDriverId = drvId; m.TDriverName = drvNm;
            m.TGPSDvStatus = dto.TGPSDvStatus; m.TRemark = dto.TRemark; m.TStatusIaRemark = dto.TStatusIaRemark;
            if (dto.TStatusIaKm is not null) m.TStatusIaKm = dto.TStatusIaKm;
            // GPS: nguồn tra `Sto_StoBalanceGPS` theo VIN rồi gọi Veloca (3 lần, nuốt mọi lỗi) để lấy địa chỉ.
            // ⚠️ NỢ: MiniHTC chưa có `Sto_StoBalanceGPS` lẫn tầng gọi Veloca ⇒ nhận sẵn từ client, KHÔNG bịa.
            m.GPSDvNo = dto.GPSDvNo; m.GPSDvAddress = dto.GPSDvAddress; m.GPSDvResponse = dto.GPSDvResponse;
            if (!string.IsNullOrWhiteSpace(dto.GPSDvNo)) { m.DlvEndGPSDateTime = now; m.DlvEndGPSBy = who; }

            int items = 0;
            foreach (var it in dto.Items ?? new())
            {
                var row = await db.DlvMinutesCheckItems.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.TranspDlvConfirmId == m.Id && x.ItemCode == it.ItemCode);
                if (row is null) return Results.BadRequest(new { error = $"Danh mục '{it.ItemCode}' không thuộc biên bản {no}." });
                row.TStatus = it.TStatus; items++;
            }

            // 🔴 LỊCH SỬ LƯU KHO (`Sto_StorageTransaction`, RefType=BBGN) — khối do bản `.Release.2025` thêm vào
            // CẢ HAI hàm Confirm (thường + sysadmin, round <37 chưa port). Nguồn:
            // `BizHTC.Storage.DlvMinutes.cs:4658-4713` — ghi 1 dòng/VIN: StorageCode=TStorageCode (kho đến của
            // biên bản), DTimeFrom=DlvEndDate. Guard trùng (VIN,RefNo) của nguồn (`Sto_StorageTransaction_Check`
            // Inactive) THROW, nhưng đây là lệnh tự động 1-lần/biên bản (không thể xảy ra ở luồng bình thường do
            // trục trạng thái P→A chỉ cho xác nhận một lần) ⇒ bỏ qua an toàn thay vì chặn nghiệp vụ chính.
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
            if (flag is not ("FEE" or "PER")) return Results.BadRequest(new { error = "Cờ nhập phí chỉ nhận FEE hoặc PER." });
            if (dto.Value is null || dto.Value < 0)
                return Results.BadRequest(new { error = flag == "FEE" ? "Phí vận chuyển thực tế không hợp lệ." : "Tiền phạt trễ hạn không hợp lệ." });
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            if (flag == "FEE") m.TFValReal = dto.Value.Value; else m.TPValReal = dto.Value.Value;
            m.TFRemark = dto.TFRemark; m.TFInputDate = DateTime.Now; m.TFInputBy = who;
            await db.SaveChangesAsync();
            return Results.Ok(new { m.DlvMinutesNo, flag, m.TFValReal, m.TPValReal, m.TFRemark, m.TFInputDate, m.TFInputBy });
        }).RequireAuthorization();


        // ===== #168 ĐÍNH CHÍNH biên bản giao xe — `Sto_DlvMinutes_Correct_New20190416` (4915) =====
        // 🔴 BỐN guard, port cũ không có cái nào:
        //   1. `TApprovedDate` phải CÓ (`Correct_TApprovedDateNotFound`) — chưa được đại lý xác nhận thì không đính chính.
        //   2. Vận tải **tại nơi nhận** đủ CẢ BA: biển số · CMND lái xe · tên lái xe (`Correct_InvalidTTVanTai`).
        //   3. **CẢ HAI** trục `FDlvMnStatus` **và** `TDlvMnStatus` phải `TConst.Stage.Approved` (`Correct_InvalidStatus`).
        //   4. 🔴 **Hạn 2 NGÀY** kể từ `TApprovedDate` (`new TimeSpan(2,0,0,0)`; vượt ⇒ `Correct_OverTime`).
        // Ghi `CorrectDate`/`CorrectBy` + đè lại danh mục tình trạng xe (bảng con `DlvMinutesCheckItems`, cột `TStatus`)
        // và thông tin vận tải nơi nhận. Nguồn lưu danh mục thành 36 cột phẳng `TStatus_OS_*`/`_IS_*`/`_SP_*`/`_DA_*`;
        // MiniHTC đã TÁCH thành bảng con — ánh xạ 1:1 theo `ItemCode`.
        // ===== #171 XÁC NHẬN QUYỀN QUẢN TRỊ — `Sto_DlvMinutes_Confirm_sysadmin_New20190416` =====
        // Nguồn: `TERP.BizHTC/BizHTC.Storage.DlvMinutes.cs:6701` (csproj 120). BƯỚC 3B: md5 cả file `0b3b957d` KHỚP 2 máy.
        // 🔴 Đây là bản SONG SONG của `_Confirm` (#169), khác ĐÚNG MỘT điểm: **toàn bộ khối LUẬT 12 GIỜ TRƯA
        //    bị comment** (nguồn 6957-6990) ⇒ quản trị viên nhập được ngày nhận BẤT KỲ trong quá khứ,
        //    không bị chặn bởi "chỉ lùi qua ngày nghỉ" hay "sau 12h phải là hôm nay".
        //    Ba guard còn lại và CÔNG THỨC PHẠT thì **giữ nguyên** — bộ mã lỗi cũng đổi thành `*_sysadmin`.
        // ⚠️ Vì bỏ chốt thời gian nên đây là endpoint đặc quyền: đặt route riêng để không lẫn với `/confirm`.
        app.MapPost("/api/dlvminutes/{no}/confirm-sysadmin", async (string no, DlvConfirmDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            no = no.Trim().ToUpperInvariant();
            var m = await db.TranspDlvConfirms.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DlvMinutesNo.ToUpper() == no);
            if (m is null) return Results.NotFound(new { no });

            var plate = (dto.TPlateNo ?? "").Trim(); var drvId = (dto.TDriverId ?? "").Trim(); var drvNm = (dto.TDriverName ?? "").Trim();
            if (plate.Length == 0 || drvId.Length == 0 || drvNm.Length == 0)
                return Results.BadRequest(new { error = "Thiếu thông tin vận tải tại nơi nhận (biển số / CMND lái xe / tên lái xe)." });
            if (m.FDlvMnStatus != "A" || m.TDlvMnStatus != "P")
                return Results.BadRequest(new { error = $"Trạng thái không cho xác nhận (đầu gửi='{m.FDlvMnStatus}', đầu nhận='{m.TDlvMnStatus}')." });
            if (dto.DlvEndDate is null) return Results.BadRequest(new { error = "Chưa nhập ngày nhận xe." });
            var endDate = dto.DlvEndDate.Value;
            if (m.DlvStartDate is not null && m.DlvStartDate.Value > endDate)
                return Results.BadRequest(new { error = $"Ngày nhận xe ({endDate:yyyy-MM-dd}) không được trước ngày xuất kho ({m.DlvStartDate:yyyy-MM-dd})." });

            // 🔴 KHÔNG có luật 12h ở đây — đúng nguồn. Đây là điểm KHÁC DUY NHẤT so với `/confirm`.

            var pen = await db.TranspFees.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.FlagPenaltyVer == "1");
            if (pen is null) return Results.BadRequest(new { error = "Chưa thiết lập bản biểu phạt trễ hạn đang hiệu lực." });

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
                if (row is null) return Results.BadRequest(new { error = $"Danh mục '{it.ItemCode}' không thuộc biên bản {no}." });
                row.TStatus = it.TStatus; items++;
            }

            // 🔴 LỊCH SỬ LƯU KHO (`Sto_StorageTransaction`, RefType=BBGN) — xem chú thích đầy đủ ở `/confirm` (#169);
            // bản `.Release.2025` chèn khối NÀY giống nhau vào cả hai hàm Confirm.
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
                return Results.BadRequest(new { error = "Biên bản chưa được đại lý xác nhận — không đính chính được." });
            var plate = (dto.TPlateNo ?? "").Trim(); var drvId = (dto.TDriverId ?? "").Trim(); var drvNm = (dto.TDriverName ?? "").Trim();
            if (plate.Length == 0 || drvId.Length == 0 || drvNm.Length == 0)
                return Results.BadRequest(new { error = "Thiếu thông tin vận tải tại nơi nhận (biển số / CMND lái xe / tên lái xe)." });
            if (m.FDlvMnStatus != "A" || m.TDlvMnStatus != "A")
                return Results.BadRequest(new { error = $"Trạng thái hai đầu phải đều đã duyệt (đang là F='{m.FDlvMnStatus}', T='{m.TDlvMnStatus}')." });
            var now = DateTime.Now;
            if (now - m.TApprovedDate.Value > TimeSpan.FromDays(2))
                return Results.BadRequest(new { error = $"Quá hạn đính chính: chỉ được sửa trong 2 ngày kể từ {m.TApprovedDate:yyyy-MM-dd HH:mm}." });

            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            m.CorrectDate = now; m.CorrectBy = who;
            m.TPlateNo = plate; m.TDriverId = drvId; m.TDriverName = drvNm;
            m.TGPSDvStatus = dto.TGPSDvStatus; m.TRemark = dto.TRemark; m.TStatusIaRemark = dto.TStatusIaRemark;
            if (dto.TStatusIaKm is not null) m.TStatusIaKm = dto.TStatusIaKm;
            int items = 0;
            foreach (var it in dto.Items ?? new())
            {
                var row = await db.DlvMinutesCheckItems.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.TranspDlvConfirmId == m.Id && x.ItemCode == it.ItemCode);
                if (row is null) return Results.BadRequest(new { error = $"Danh mục '{it.ItemCode}' không thuộc biên bản {no}." });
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
            if (lines.Count == 0) return Results.BadRequest(new { error = "Không có dữ liệu được thay đổi" });

            // Nguồn kiểm TỪNG DÒNG: rỗng CẢ BỐN cột mới mới báo lỗi.
            foreach (var line in lines)
            {
                if (string.IsNullOrWhiteSpace(line.FProvinceCodeNew)
                    && string.IsNullOrWhiteSpace(line.FDistrictCodeNew)
                    && string.IsNullOrWhiteSpace(line.TProvinceCodeNew)
                    && string.IsNullOrWhiteSpace(line.TDistrictCodeNew))
                    return Results.BadRequest(new { error = "Các cột dữ liệu mới không được để trống toàn bộ!" });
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

                // Cột mới bỏ trống = GIỮ NGUYÊN giá trị cũ, không xoá.
                if (!string.IsNullOrWhiteSpace(line.FProvinceCodeNew)) row.FProvinceCode = line.FProvinceCodeNew.Trim().ToUpperInvariant();
                if (!string.IsNullOrWhiteSpace(line.FDistrictCodeNew)) row.FDistrictCode = line.FDistrictCodeNew.Trim().ToUpperInvariant();
                if (!string.IsNullOrWhiteSpace(line.TProvinceCodeNew)) row.TProvinceCode = line.TProvinceCodeNew.Trim().ToUpperInvariant();
                if (!string.IsNullOrWhiteSpace(line.TDistrictCodeNew)) row.TDistrictCode = line.TDistrictCodeNew.Trim().ToUpperInvariant();
                updated++;
            }

            if (updated == 0) return Results.BadRequest(new { error = "Không có dữ liệu được thay đổi", notFound });
            await db.SaveChangesAsync();
            return Results.Ok(new { updated, notFound, message = "Lưu Thành công!" });
        }).RequireAuthorization();


        // Hỗ trợ xóa biên bản (port 1:1 FrmSupportSto_DlvMinutes_Delete).
        // TWIN: WS gọi biz `Sto_DlvMinutes_Del_New20181115` (KHÔNG phải bản trần).
        // 🔴 Luật nguồn dùng ĐÚNG cột `FDlvMnStatus`: SQL chặn `FDlvMnStatus not in ('P')`
        // ⇒ chỉ xoá khi phía GIAO còn chờ duyệt. Trước hợp nhất, port cũ kiểm cột `Status` tự đặt ("Draft").
        app.MapDelete("/api/dlvminutes/{no}", async (string no, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            no = no.Trim().ToUpperInvariant();
            var m = await db.TranspDlvConfirms.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DlvMinutesNo.ToUpper() == no);
            if (m is null) return Results.NotFound(new { no });
            // ===== #171 🔴 VÁ LẠI GUARD — sửa một KẾT LUẬN SAI của lượt trước =====
            // Lượt trước đọc trong SQL của `Sto_DlvMinutes_DeleteSupport` (Biz.HTC.WH.cs:139330-139338) hai dòng
            //   `--and t.FDlvMnStatus in ('P', 'A')` và `--and t.FDlvMnStatus = 'P'` **bị comment**,
            // rồi kết luận "nguồn không guard trạng thái" và GỠ guard đi. SAI: guard không biến mất, nó được
            // **VIẾT LẠI BẰNG C# ngay bên dưới** (139358-139385) và **throw thật**:
            //   · `FDlvMnStatus` phải là "P" hoặc "A"  ⇒ `DeleteSupport_FDlvMnStatusInvalid`
            //   · `TDlvMnStatus` phải là "P"           ⇒ `DeleteSupport_TDlvMnStatusInvalid`
            // ⇒ chỉ xoá được biên bản mà **đầu nhận chưa xác nhận**. Đã khôi phục đúng nguồn.
            // 🔴 TWIN: `_DeleteSupport` CHỈ có ở WS 64-bit (`WSHTC.asmx.cs:36313`), WS 32-bit không có lệnh này.
            if (m.FDlvMnStatus is not ("P" or "A"))
                return Results.BadRequest(new { error = $"Đầu gửi đang ở '{m.FDlvMnStatus}' — chỉ xoá được khi P hoặc A." });
            if (m.TDlvMnStatus != "P")
                return Results.BadRequest(new { error = $"Đầu nhận đang ở '{m.TDlvMnStatus}' — chỉ xoá được khi đầu nhận CHƯA xác nhận (P)." });
            var carCount = await db.TranspDlvConfirmCars.CountAsync(x => x.OrgId == t.OrgId && x.TranspDlvConfirmId == m.Id);
            // 🔴 Nguồn CHÉP TOÀN BỘ dòng (69 cột) sang `Sto_DlvMinutes_HisDel` TRƯỚC khi xoá — port cũ xoá trắng.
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


        // ===== Đề nghị nhận xe/PDI (HtmvPdi — port 1:1 FrmNewPDI, 2010.HTC/Sales/HTMV) =====
        app.MapGet("/api/htmvpdis", async (AppDbContext db, ITenantContext t, string? status) =>
        {
            var q = db.HtmvPdis.Where(r => r.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(status)) q = q.Where(r => r.Status == status);
            var items = await q.OrderByDescending(r => r.Id).Take(500).Select(r => new
            {
                r.PDINo, r.Status, r.CreatedAt, r.DoneAt,
                r.ApprovedDate, r.ApprovedBy,   // #1235 §12
                r.Remark, r.CreatedBy,   // #1265 §12
                cars = db.HtmvPdiDtls.Count(c => c.OrgId == t.OrgId && c.HtmvPdiId == r.Id)
            }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapPost("/api/htmvpdis", async (HtmvPdiDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var cars = (dto.Cars ?? new()).Where(c => !string.IsNullOrWhiteSpace(c.VIN)).ToList();
            if (cars.Count == 0) return Results.BadRequest(new { error = "VIN không để trống." });
            var dupe = cars.GroupBy(c => c.VIN.Trim().ToUpperInvariant()).FirstOrDefault(g => g.Count() > 1);
            if (dupe != null) return Results.BadRequest(new { error = $"VIN {dupe.Key} bị trùng!" });
            var no = "PDI" + DateTime.Now.ToString("yyMMddHHmmss");
            var r = new HtmvPdi { OrgId = t.OrgId, PDINo = no, Status = "P", Remark = dto.Remark, CreatedBy = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system" };
            db.HtmvPdis.Add(r); await db.SaveChangesAsync();
            foreach (var c in cars)
                db.HtmvPdiDtls.Add(new HtmvPdiDtl { OrgId = t.OrgId, HtmvPdiId = r.Id, VIN = c.VIN.Trim().ToUpperInvariant(), ColorCode = c.ColorCode, SpecCode = c.SpecCode, LCTemp = c.LCTemp, RefNo = c.RefNo, ProductionMonth = c.ProductionMonth, EngineNo = c.EngineNo });
            await db.SaveChangesAsync();
            return Results.Ok(new { r.PDINo, cars = cars.Count, message = "Tạo đề nghị nhận xe thành công" });
        }).RequireAuthorization();


        app.MapGet("/api/htmvpdis/{no}/cars", async (string no, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim().ToUpperInvariant();
            var r = await db.HtmvPdis.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.PDINo == no);
            if (r is null) return Results.NotFound(new { no });
            var cars = await db.HtmvPdiDtls.Where(c => c.OrgId == t.OrgId && c.HtmvPdiId == r.Id)
                .Select(c => new { c.VIN, c.ColorCode, c.SpecCode, c.ModelCode, c.LCTemp, c.RefNo, c.ProductionMonth, c.EngineNo, c.PdiResult, c.PDIDtlStatus, c.PDIStorageStatus }).ToListAsync();
            return Results.Ok(new { r.PDINo, r.Status, r.CreatedAt, r.DoneAt, r.ApprovedDate, r.ApprovedBy, r.Remark, r.CreatedBy, count = cars.Count, cars });   // #1374 §12
        }).RequireAuthorization();


        // 🔴 DUYỆT — `HTMV_PDIApprove_New20181115`. ⚠️ Bản LIVE nằm ở **file KHÁC**:
        // `MMSIntergration/BizHTC.MMSIntergration.cs:2213` (Create/Cancel ở `BizHTC.HTMV.cs`);
        // hàm `HTMV_PDIApprove` không hậu tố ở `BizHTC.HTMV.cs:1988` **không được WS gọi** — bản chết.
        // Guard `PDIStorageStatus = "P"` rồi gán **"F" (Finished)** — KHÔNG phải "A".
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
            if (bad is not null) return Results.BadRequest(new { error = $"VIN {bad.VIN} có trạng thái kho PDI '{bad.PDIStorageStatus}' — chỉ duyệt khi đang chờ (P)." });
            foreach (var c in cars) c.PDIStorageStatus = "F";
            r.ApprovedDate = DateTime.Now;
            r.ApprovedBy = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            await db.SaveChangesAsync();
            return Results.Ok(new { r.PDINo, approved = cars.Count, storageStatus = "F" });
        }).RequireAuthorization();


        // Xác nhận từng xe đạt/không đạt PDI (port 1:1 FrmMngPDI btnApproved_Click/btnCancel_Click — salesSv.PDIApproved/PDICancel, 2010.HTC/Sales/HTMV) — theo checkbox chọn VIN.
        app.MapPost("/api/htmvpdis/{no}/{action}-cars", async (string no, string action, HtmvPdiCarsActionDto dto, AppDbContext db, ITenantContext t) =>
        {
            if (action is not ("approve" or "cancel")) return Results.NotFound();
            no = no.Trim().ToUpperInvariant();
            var r = await db.HtmvPdis.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.PDINo == no);
            if (r is null) return Results.NotFound(new { no });
            var vins = (dto.Vins ?? new()).Where(v => !string.IsNullOrWhiteSpace(v)).Select(v => v.Trim().ToUpperInvariant()).ToList();
            if (vins.Count == 0) return Results.BadRequest(new { error = "Chưa chọn dữ liệu" });
            var cars = await db.HtmvPdiDtls.Where(c => c.OrgId == t.OrgId && c.HtmvPdiId == r.Id && vins.Contains(c.VIN)).ToListAsync();
            // 🔴 Hai hành động chạm HAI TRỤC KHÁC NHAU trên cùng một dòng (không phải một cột "kết quả"):
            //  · duyệt  ⇒ `PDIStorageStatus` "P" → **"F"** (`HTMV_PDIApprove_New20181115`);
            //  · huỷ    ⇒ `PDIDtlStatus` "P" → **"C"**, guard thêm `PDIStorageStatus in ("P","C")`
            //             (`HTMV_PDICancel_New20181115`, BizHTC.HTMV.cs:2558+).
            if (action == "approve")
            {
                var bad = cars.FirstOrDefault(c => c.PDIStorageStatus != "P");
                if (bad is not null) return Results.BadRequest(new { error = $"VIN {bad.VIN} có trạng thái kho PDI '{bad.PDIStorageStatus}' — chỉ duyệt khi đang chờ (P)." });
                foreach (var c in cars) { c.PDIStorageStatus = "F"; c.PdiResult = "Passed"; }
            }
            else
            {
                var bad = cars.FirstOrDefault(c => c.PDIDtlStatus != "P" || (c.PDIStorageStatus != "P" && c.PDIStorageStatus != "C"));
                if (bad is not null) return Results.BadRequest(new { error = $"VIN {bad.VIN}: dòng '{bad.PDIDtlStatus}' / kho PDI '{bad.PDIStorageStatus}' — không huỷ được." });
                foreach (var c in cars) { c.PDIDtlStatus = "C"; c.PdiResult = "Failed"; }
            }
            await db.SaveChangesAsync();
            return Results.Ok(new { updated = cars.Count, action });
        }).RequireAuthorization();


        // ===== Xe nhập kho PDI (StoragePdiVin — port 1:1 FrmStoragePDI, 2010.HTC/Sales/HTMV) =====

        // ===== #B251/#B252/#B253 THỐNG KÊ ĐƠN HÀNG KẾ HOẠCH SẢN XUẤT (đối chiếu NHÀ MÁY ↔ PDI) —
        //       `Rpt_Statistic_MnfPlOrder_WH_New20181119` → `…X_New20181119` (`DataWH/Biz.HTC.WH.cs`) =====
        // **3B khớp cả 2 máy — định vị theo TÊN, offset lệch 5 dòng**:
        //   cửa `171884,172031` ≡ 150 `171889,172036` ⇒ `7a8952ecfab8d4cdfdf213afca81cb0f`
        //   thân `172179,172438` ≡ 150 `172184,172443` ⇒ `c16c5d0b870788a2402af9aabe33798c`
        // 🔴🔴 **HAI CỬA SỐNG, HAI THÂN KHÁC NHAU** — **ngược với #B248** (hai cửa hội tụ một thân):
        //   · WS64 `Rpt_Statistic_MnfPlOrder`    → `_New20181115` (zTemp.Report.cs:7040) → **`…X`** (6785, `_dbMain`)
        //   · WS64 `Rpt_Statistic_MnfPlOrder_WH` → `_WH_New20181119` (171884)          → **`…X_New20181119`** (172179, `_dbWH`)
        //   · `_New20181119` (172032) — **không cửa WS nào gọi ⇒ CHẾT**.
        //   ⇒ Cùng một họ báo cáo mà **kiến trúc twin khác nhau giữa hai màn**; không suy từ ca trước.
        // ✅ **Phản ví dụ LÀNH MẠNH cho luật `C0-…octogesimusquartus`**: ở đây `_dbAction` **ĐƯỢC DÙNG THẬT**
        //   (`MyBuildDBDT_Common(_dbAction, …)` và `_dbAction.ExecQuery(…)`) ⇒ cửa `_WH` **thực sự chạy DB
        //   Warehouse**. Khác hẳn #B245 nơi `_dbAction` bị bỏ qua. **Phải kiểm từng hàm, không suy chung.**
        // 🔴🔴🔴 **BÁO CÁO NÀY GỌI WEB SERVICE NGOÀI (hệ NHÀ MÁY / MMS)** — không phải báo cáo thuần SQL:
        //     `WSNM.MMS_Rpt_Statistic_MnfPlOrder(…)` → `Array2DataSet` → **nạp vào bảng tạm**
        //     `#input_Rpt_MMS_Rpt_Statistic_MnfPlOrder` bằng `MyBuildDBDT_Common` (14 cột) → rồi mới join DB HTC.
        //   ⇒ **Số liệu kế hoạch KHÔNG nằm trong DB HTC**; MiniHTC không có nguồn này ⇒ endpoint **nhận
        //     chính bảng đó làm ĐẦU VÀO** (đúng khuôn nguồn), **không bịa dữ liệu nhà máy**.
        //   🔴 `QtyOrdMonthN0` / `QtyApprMonthN0` khai kiểu **`"float"`**, 12 cột còn lại `Default_DBColType`.
        // 🔴🔴🔴 **BUG THẬT — GUARD KIỂM NHẦM DATASET, LỖI WS NGOÀI BỊ NUỐT CÂM**:
        //     `DataSet **mdsNM** = …Array2DataSet(WSNM.MMS_Rpt_Statistic_MnfPlOrder(…));`
        //     `if (CmUtils.CMyDataSet.HasError(**mdsFinal**)) { … throw CmSys_WebServicesOutSide; }`
        //   ⇒ Kiểm `mdsFinal` (DataSet KẾT QUẢ của chính biz, vừa tạo rỗng) thay vì `mdsNM` (kết quả WS)
        //     ⇒ **lỗi do nhà máy trả về KHÔNG BAO GIỜ được phát hiện**; ngay dòng sau
        //     `mdsNM.Tables["MMS_Rpt_Statistic_MnfPlOrder"]` sẽ **null** và nổ `NullReferenceException`
        //     ở chỗ **không liên quan** ⇒ mã lỗi `CmSys_WebServicesOutSide` **không bao giờ xuất hiện trong log**.
        //   ⚠️ Cùng họ với #B227 (`dblTransportCost` thay cho `dblDelayPenaty`). 📌 **KHÔNG tự vá**;
        //     port kiểm **đúng bảng đầu vào** và trả cờ `sourceChecksWrongDataset`.
        // 🔴 **`substring(pv.FinishDTime, 0, 5) ProductYear` — start = 0**: T-SQL cho phép, nhưng ký tự ở vị trí
        //   0 không tồn tại nên **thực nhận 4 ký tự** (`1..4`) = **đúng 4 số năm**. Sửa thành `substring(…,1,5)`
        //   cho "gọn" sẽ ra **5 ký tự ⇒ SAI**. Port lấy `4` ký tự đầu, ghi rõ lý do.
        // 🔴 **Cờ `strOrderStatusQtyReturn` ánh xạ NGƯỢC trực giác**: `Yes` ⇒ **`QtyRemain = 0`** (đã giao đủ);
        //   `No` ⇒ **`QtyRemain > 0`** (còn thiếu). Rỗng/null ⇒ **không lọc** (`"---- Nothing"`).
        // 🔴 `QtyRemain = QtyApprMonthN0 − IsNull(QtyVINPL, 0.0)` — **kế hoạch ĐÃ DUYỆT trừ số VIN thực đã PDI**
        //   (không phải trừ `QtyOrdMonthN0` là số ĐẶT).
        // 🔴 `QtyVINPL` đếm VIN từ `PDI_VIN` với **hai điều kiện cứng**: `OrdCategoryTypeMMSDelivery in ('MTO')`
        //   và **`PDIStorageStatus in ('F')`**; khoá nối là **BỘ BỐN** `OrderNoMMSDelivery + ModelCode + SpecCode
        //   + ColorCode` (nối thiếu một cột là sai số lượng).
        // 🔴 **Trả về HAI BẢNG** (client khai `DataTable[]`): (1) tổng hợp theo đơn hàng; (2) **danh sách VIN**
        //   kèm `EngineNo` · `ProductYear` · `StorageCodeCurrent` (từ `Car_VIN`) · `FinishDTime`.
        // 🔴 Cửa `_WH` kết thúc bằng **`CommitSafety`** (cả `_dbMain` lẫn `_dbWH`), **không** `RollbackSafety`
        //   như đa số `_Get` — vì thân có **ghi bảng tạm** qua `MyBuildDBDT_Common`.
        app.MapPost("/api/reports/mnfpl-order-statistic", async (
            MnfPlOrderStatisticDto dto, AppDbContext db, ITenantContext t) =>
        {
            // 🔴 Nguồn lấy bảng này từ WS nhà máy; MiniHTC nhận trực tiếp làm đầu vào — KHÔNG bịa số.
            var mms = dto.MmsRows ?? new();
            if (mms.Count == 0)
                return Results.BadRequest(new
                {
                    error = "Rpt_Statistic_MnfPlOrder_MmsInputBlank",
                    hint = "Nguon lay bang nay tu WS nha may (WSNM.MMS_Rpt_Statistic_MnfPlOrder) roi nap vao #input_Rpt_MMS_Rpt_Statistic_MnfPlOrder. MiniHTC chua noi WS nha may nen phai truyen vao."
                });

            // 🔴 QtyVINPL: PDI_VIN lọc OrdCategoryTypeMMSDelivery='MTO' và PDIStorageStatus='F'.
            var pdi = await db.StoragePdiVins
                .Where(p => p.OrgId == t.OrgId
                            && p.OrdCategoryTypeMMSDelivery == "MTO"
                            && p.PDIStorageStatus == "F")
                .AsNoTracking().ToListAsync();

            // 🔴 Khoá nối là BỘ BỐN — thiếu một cột là sai số lượng.
            static string K(string? o, string? m, string? s, string? c)
                => $"{(o ?? "").Trim()}|#|{(m ?? "").Trim()}|#|{(s ?? "").Trim()}|#|{(c ?? "").Trim()}";

            var mmsKeys = mms.Select(r => K(r.OrderNo, r.ModelCode, r.SpecCode, r.ColorCode)).ToHashSet();
            var pdiFiltered = pdi
                .Where(p => mmsKeys.Contains(K(p.OrderNoMMSDelivery, p.ModelCode, p.SpecCode, p.ColorCode)))
                .ToList();
            var qtyByKey = pdiFiltered
                .GroupBy(p => K(p.OrderNoMMSDelivery, p.ModelCode, p.SpecCode, p.ColorCode))
                .ToDictionary(g => g.Key, g => (decimal)g.Count());

            // Return 1 — tổng hợp theo đơn hàng.
            var table1 = new List<object>();
            foreach (var r in mms)
            {
                var key = K(r.OrderNo, r.ModelCode, r.SpecCode, r.ColorCode);
                var qtyVinPl = qtyByKey.TryGetValue(key, out var q) ? q : 0m;
                // 🔴 Trừ QtyApprMonthN0 (ĐÃ DUYỆT), không phải QtyOrdMonthN0 (ĐẶT).
                var qtyRemain = (r.QtyApprMonthN0 ?? 0m) - qtyVinPl;

                // 🔴 Cờ ánh xạ NGƯỢC trực giác: Yes ⇒ QtyRemain = 0; No ⇒ QtyRemain > 0; rỗng ⇒ không lọc.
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

            // Return 2 — danh sách VIN (nguồn nối thêm `Car_VIN` lấy `StorageCodeCurrent`).
            var vins = pdiFiltered.Select(p => p.VIN).ToList();
            var cvs = (await db.CarVinMasters.Where(v => v.OrgId == t.OrgId && vins.Contains(v.VIN)).AsNoTracking().ToListAsync())
                .GroupBy(v => v.VIN).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

            var table2 = pdiFiltered.Select(p => new
            {
                p.VIN, p.EngineNo,
                // 🔴 substring(FinishDTime, 0, 5) ⇒ THỰC NHẬN 4 ký tự = 4 số năm. Không đổi thành 5.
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
                newColumnNote = "§12 cot moi PDI_VIN.PDIStorageStatus tren StoragePdiVin du 4 cho: entity + Seeder ALTER ... IF NOT EXISTS + DTO StoragePdiVinDto + POST /api/storagepdivins va GET /api/storagepdivins."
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
            if (rows.Count == 0) return Results.BadRequest(new { error = "VIN không để trống." });
            var dupe = rows.GroupBy(c => c.VIN.Trim().ToUpperInvariant()).FirstOrDefault(g => g.Count() > 1);
            if (dupe != null) return Results.BadRequest(new { error = $"VIN {dupe.Key} bị trùng!" });
            // #361 TUtils.CUtils.StandardizeMonth: rỗng ⇒ null; không phải ngày ⇒ lỗi (Convert.ToDateTime ném); ngoài 1900..2100 ⇒ lỗi; còn lại "yyyy-MM-01".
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
                    if (!StdMonth(val).ok) return Results.BadRequest(new { error = $"VIN {c.VIN}: {name} không phải tháng hợp lệ.", code = "StdMonth_Invalid", field = name, value = val });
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
            return Results.Ok(new { total = rows.Count, inserted, updated, message = "Lưu thành công!" });
        }).RequireAuthorization();


        // Bước 1 — dựng `#tbl_PDI_VIN_Filter_Draft` → `#tbl_Return` (BizHTC.ZTempGPS.cs SQL khối 1).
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
            // ⚠️ nguồn so `=` TUYỆT ĐỐI cho VIN và GPSDvNo (KHÔNG phải LIKE) — khác màn #B02.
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

            // 🔴 DÒNG MỒI của nguồn (`insert into #tbl_PDI_VIN_Filter_Draft(...) values('zzzzzVINReal', N'strGPSDvNo',
            //    '2100-01-01 00:00:00','2100-01-01 00:00:00')`) — luôn thêm 1 dòng giả mang **chính mã GPS đang tìm**
            //    để bảng gửi sang MMS không bao giờ rỗng và MMS vẫn tra được theo GPS. Port nguyên, không bỏ.
            var sentinel = new { VINReal = "zzzzzVINReal", GPSNo = gpsKey, FinishDTime = (DateTime?)new DateTime(2100, 1, 1), MapDateTime = (DateTime?)new DateTime(2100, 1, 1) };
            var tblReturn = draft.Append(sentinel)
                .GroupBy(d => new { d.VINReal, d.GPSNo, d.FinishDTime, d.MapDateTime }).Select(g => g.Key).ToList();   // `select distinct`

            return Results.Ok(new
            {
                count = tblReturn.Count, tblReturn,
                note = "Gửi bảng này sang WS nhà máy MMS_Rpt_CarInStoAndMapGPS, rồi POST kết quả (VIN, VINReal, GPSNo) sang /api/reports/car-insto-and-mapgps."
            });
        }).RequireAuthorization();


        // Bước 2 — ghép `#tbl_Return` × `#tbl_Mnf_VIN` (kết quả MMS) → báo cáo (khối SQL 2 của nguồn).
        app.MapPost("/api/reports/car-insto-and-mapgps", async (
            List<MnfVinGpsDto> mnfVins, AppDbContext db, ITenantContext t,
            DateTime? finishFrom, DateTime? finishTo, DateTime? mapFrom, DateTime? mapTo, string? vin, string? gpsDvNo) =>
        {
            var (ff, ft, err) = RptCarInStoRange(finishFrom, finishTo);
            if (err is not null) return Results.BadRequest(new { error = err });
            if (mnfVins is null) return Results.BadRequest(new { error = "Thiếu bảng kết quả nhà máy (VIN, VINReal, GPSNo)." });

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

            // `#tbl_GPS_Map_VIN` = (Return ⋈ Mnf trên VINReal) **UNION** (Return ⋈ Mnf trên GPSNo) — union = distinct.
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
                    // `case when f.GPSNo is null then '' else t.MapDateTime end` — không có GPS ⇒ để TRỐNG.
                    mapDateTime = g.GPSNo is null ? null : r?.MapDateTime,
                    modelCode = p?.ModelCode, modelName = m?.ModelName,
                    colorCode = p?.ColorCode, colorExtName = c?.ColorExtName, colorExtNameVN = c?.ColorExtNameVN,
                    specCode = p?.SpecCode,
                    specDescription = s?.SpecDesc     // nguồn `Mst_CarSpec.SpecDescription` ↔ MiniHTC `CarSpec.SpecDesc`
                };
            }).ToList();

            return Results.Ok(new
            {
                count = items.Count, items,
                mmsRows = mnf.Count,
                note = items.Count == 0 ? "Không có kết quả nào phù hợp điều kiện tìm kiếm" : null   // Nonsense.MESS_NOTFOUND_RESULT
            });
        }).RequireAuthorization();


        // ===== Đề nghị giao hồ sơ (ReqInvoice — port 1:1 FrmNewRDInvoice, 2010.HTC/Sales/Redeem) =====
        // ⛔ HỢP NHẤT THỰC THỂ SONG TRÙNG (ca thứ 3, #56): `/api/reqinvoices` trước đây ghi vào bộ
        // `ReqInvoice`/`ReqInvoiceDtl` RIÊNG, trong khi `/api/redeeminvoicerequests` ghi vào
        // `RedeemInvoiceRequest`/`RedeemInvoiceRequestLine` — **cùng bảng nguồn `RD_ReqInvoice`**.
        app.MapGet("/api/reqinvoices", async (AppDbContext db, ITenantContext t, string? status) =>
        {
            var qy = db.RedeemInvoiceRequests.Where(r => r.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(status)) qy = qy.Where(r => r.Status == status);
            var items = await qy.OrderByDescending(r => r.Id).Take(500).Select(r => new
            {
                reqIVNo = r.ReqRDInvoiceNo, r.Status, r.CreatedAt, r.ApprovedDate, r.ApprovedBy, r.Note, r.DealerCode,   // #1269 §12
                r.CreatedDate, r.VinCount, r.CreatedBy, r.LogLUDateTime, r.LogLUBy,   // #1336 §12
                cars = db.RedeemInvoiceRequestLines.Count(c => c.OrgId == t.OrgId && c.RequestId == r.Id),
                carsPending = db.RedeemInvoiceRequestLines.Count(c => c.OrgId == t.OrgId && c.RequestId == r.Id && c.RDReqIvDtlStatus == "P"),
            }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapPost("/api/reqinvoices", async (
            ReqInvoiceDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var cars = (dto.Cars ?? new()).Where(c => !string.IsNullOrWhiteSpace(c.VIN)).ToList();
            if (cars.Count == 0) return Results.BadRequest(new { error = "VIN không để trống." });
            var dupe = cars.GroupBy(c => c.VIN.Trim().ToUpperInvariant()).FirstOrDefault(g => g.Count() > 1);
            if (dupe != null) return Results.BadRequest(new { error = $"VIN {dupe.Key} bị trùng!" });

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
                    RDReqIvDtlStatus = "P",              // nguồn tạo dòng ở Pending (Biz.HTC.WH.cs:127423)
                    HTCInvoiceNo = c.HTCInvoiceNo, InvoiceNoFactory = c.InvoiceNoFactory, TCGInvoiceNo = c.TCGInvoiceNo,
                });
            await db.SaveChangesAsync();
            return Results.Ok(new { reqIVNo = h.ReqRDInvoiceNo, cars = cars.Count, status = h.Status, message = "Tạo đề nghị giao hồ sơ thành công" });
        }).RequireAuthorization();


        app.MapGet("/api/reqinvoices/{no}/cars", async (string no, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim().ToUpperInvariant();
            var h = await db.RedeemInvoiceRequests.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.ReqRDInvoiceNo.ToUpper() == no);
            if (h is null) return Results.NotFound(new { no });
            var cars = await db.RedeemInvoiceRequestLines.Where(c => c.OrgId == t.OrgId && c.RequestId == h.Id)
                .Select(c => new { c.VIN, c.CarId, typeRDReqIv = c.ReqType, typeRDReqIvView = c.ReqType == "BANKBL" ? "Ngân hàng BL" : c.ReqType == "BANKLC" ? "Ngân hàng LC" : "Đại lý", c.RDReqIvDtlStatus, c.DealerCode,
                    c.MortageBankCode, c.ApprovedDate, c.ApprovedBy, c.Remark,
                    c.HTCInvoiceNo, c.InvoiceNoFactory, c.TCGInvoiceNo }).ToListAsync();
            return Results.Ok(new { reqIVNo = h.ReqRDInvoiceNo, h.CreatedDate, h.DealerCode, h.Note, h.VinCount, h.Status, h.CreatedBy, h.CreatedAt,
                h.ApprovedDate, h.ApprovedBy, h.LogLUDateTime, h.LogLUBy, count = cars.Count, cars });   // #1419 §12
        }).RequireAuthorization();


        // 🔴 DUYỆT GIAO HỒ SƠ THEO TỪNG VIN — đúng chiều nguồn (Biz.HTC.WH.cs:128108-128142).
        // Comment nguyên văn của nguồn: "Nếu Dtl đã được duyệt hết thì chuyển trạng thái Mng".
        // ⚠️ KHÁC đề nghị giải chấp (#55): ở đây nguồn KHÔNG ghi đè MortageBankCode = "HTC.HO".
        app.MapPost("/api/reqinvoices/{no}/approve-vin", async (
            string no, string vin, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            no = no.Trim().ToUpperInvariant();
            var v = (vin ?? "").Trim().ToUpperInvariant();
            if (v.Length == 0) return Results.BadRequest(new { error = "Chưa chọn VIN cần duyệt." });
            var h = await db.RedeemInvoiceRequests.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.ReqRDInvoiceNo.ToUpper() == no);
            if (h is null) return Results.NotFound(new { no });
            var line = await db.RedeemInvoiceRequestLines
                .FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.RequestId == h.Id && x.VIN != null && x.VIN.ToUpper() == v);
            if (line is null) return Results.NotFound(new { no, vin = v });
            if (line.RDReqIvDtlStatus != "P")
                return Results.BadRequest(new { error = $"Dòng VIN {v} đang '{line.RDReqIvDtlStatus}', chỉ duyệt khi 'P'." });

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
                new { code = "P", name = "Chờ duyệt" },
                new { code = "A", name = "Đã duyệt" },
                new { code = "R", name = "Từ chối" } },
            reqTypes = new[] {
                new { code = "DEALER", name = "Đại lý" },
                new { code = "BANKBL", name = "Ngân hàng bảo lãnh" },
                new { code = "BANKLC", name = "Ngân hàng LC" } },
            note = "Header là giá trị DẪN XUẤT: chỉ 'A' khi mọi dòng VIN đã duyệt.",
        })).RequireAuthorization();


        // ===== Hợp đồng đại lý (DealerContract/DC — port 1:1 FrmNewDC/FrmMngDC, 2010.HTC/Sales/Contract) =====
        app.MapGet("/api/dealercontracts", async (AppDbContext db, ITenantContext t, string? status, string? dealer) =>
        {
            var q = db.DealerContracts.Where(c => c.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(status)) q = q.Where(c => c.Status == status);
            if (!string.IsNullOrWhiteSpace(dealer)) q = q.Where(c => c.DealerCode == dealer);
            var items = await q.OrderByDescending(c => c.Id).Take(500).Select(c => new
            {
                c.DealerContractNo, c.DealerContractNoUser, c.DealerCode, c.ContractDate, c.TotalAmount, c.Status, c.CreatedAt, c.ApprovedAt,
                c.ApprovedBy, c.Remark, c.ReceiptContractDate, c.DealerContractRoot,   // #1724 §12
                cars = db.DealerContractDetails.Count(l => l.OrgId == t.OrgId && l.DealerContractId == c.Id)
            }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapPost("/api/dealercontracts", async (DealerContractDto dto, AppDbContext db, ITenantContext t) =>
        {
            if (string.IsNullOrWhiteSpace(dto.DealerCode)) return Results.BadRequest(new { error = "Cần mã đại lý." });
            var cars = (dto.Cars ?? new()).Where(c => !string.IsNullOrWhiteSpace(c.CarId)).ToList();
            if (cars.Count == 0) return Results.BadRequest(new { error = "Cần ít nhất 1 xe." });
            var dupe = cars.GroupBy(c => c.CarId.Trim().ToUpperInvariant()).FirstOrDefault(g => g.Count() > 1);
            if (dupe != null) return Results.BadRequest(new { error = $"Xe {dupe.Key} bị trùng!" });
            var no = string.IsNullOrWhiteSpace(dto.DealerContractNo) ? "DC" + DateTime.Now.ToString("yyMMddHHmmss") : dto.DealerContractNo.Trim();
            if (await db.DealerContracts.AnyAsync(c => c.OrgId == t.OrgId && c.DealerContractNo == no))
                return Results.BadRequest(new { error = $"Số HĐ {no} đã tồn tại!" });
            var total = cars.Sum(c => c.UnitPrice);
            var c2 = new DealerContract { OrgId = t.OrgId, DealerContractNo = no, DealerContractNoUser = dto.DealerContractNoUser, DealerCode = dto.DealerCode.Trim().ToUpperInvariant(), ContractDate = dto.ContractDate, TotalAmount = total, Status = "P" };
            db.DealerContracts.Add(c2); await db.SaveChangesAsync();
            foreach (var c in cars)
                db.DealerContractDetails.Add(new DealerContractDetail { OrgId = t.OrgId, DealerContractId = c2.Id,
                    // 🔴 #123 parity: nguồn khoá dòng bằng SỐ hợp đồng (CT_DealerContractDetail.DealerContractNo)
                    //    và có trạng thái DÒNG riêng, đặt "P" khi tạo (Biz.HTC.WH.cs:30965-30968).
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
                c.ApprovedBy, c.Remark, c.ReceiptContractDate,   // #1379 §12
                c.DealerContractRoot,   // #1724 §12
                count = cars.Count, cars });
        }).RequireAuthorization();


        // 🔴 DUYỆT / TỪ CHỐI / HUỶ — `ContractDealerContractApprove_New201811119` (Biz.HTC.WH.cs:31068) và
        // `ContractDealerContractCancel_New20181119` (31350).
        // ⚠️ **Guard KHÁC NHAU giữa hai hành động** (đúng nguồn, không sắp lại cho "hợp lý"):
        //    · duyệt/từ chối vào từ **"P"** → "A" / "R";
        //    · **HUỶ vào từ "A"** → "C" — tức chỉ huỷ được hợp đồng **ĐÃ DUYỆT**, không huỷ hợp đồng đang chờ.
        // ⚠️ Cả hai đều ghi `Remark` và **dùng CHUNG cặp cột** `ApprovedDate`/`ApprovedBy` (kể cả khi huỷ).
        // ⚠️ Nguồn còn cho **sửa `DealerContractNoUser` và `ContractDate` ngay trong bước duyệt**.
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
                if (c.Status != "A") return Results.BadRequest(new { error = "Chỉ huỷ được hợp đồng đã duyệt (A)." });
                c.Status = "C";
            }
            else
            {
                if (c.Status != "P") return Results.BadRequest(new { error = "Chỉ duyệt/từ chối hợp đồng đang chờ duyệt (P)." });
                c.Status = action == "approve" ? "A" : "R";
                // Nguồn cho sửa hai trường này ngay lúc duyệt.
                if (!string.IsNullOrWhiteSpace(dto?.DealerContractNoUser)) c.DealerContractNoUser = dto!.DealerContractNoUser!.Trim();
                if (dto?.ContractDate is not null) c.ContractDate = dto.ContractDate;
            }
            c.Remark = dto?.Remark; c.ApprovedAt = now; c.ApprovedBy = who;
            await db.SaveChangesAsync();
            return Results.Ok(new { c.DealerContractNo, status = c.Status });
        }).RequireAuthorization();


        // 🔴 CẬP NHẬT NGÀY NHẬN HỢP ĐỒNG — `ContractDealerContractUpdate_New20181119` (31556).
        // Guard trạng thái **"A,P,F"** — chấp nhận cả **"F"**, trạng thái mà port cũ không hề có;
        // và **KHÔNG** cho sửa khi hợp đồng đã huỷ ("C").
        app.MapPost("/api/dealercontracts/{no}/receipt", async (string no, DealerContractReceiptDto dto, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim();
            var c = await db.DealerContracts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DealerContractNo == no);
            if (c is null) return Results.NotFound(new { no });
            if (c.Status is not ("A" or "P" or "F"))
                return Results.BadRequest(new { error = $"Hợp đồng ở trạng thái '{c.Status}' — chỉ cập nhật được khi P, A hoặc F." });
            c.ReceiptContractDate = dto.ReceiptContractDate;
            await db.SaveChangesAsync();
            return Results.Ok(new { c.DealerContractNo, c.ReceiptContractDate, status = c.Status });
        }).RequireAuthorization();


        // 🔴 #1724 CẬP NHẬT SỐ HĐ GỐC — `ContractDealerContractUpdate_DealerContractRoot` (Biz.HTC.Contract.cs:
        // 1498-1579), hiển thị `FrmContractReportForDealer.cs:82` (`txtContractNoOld`). Nguồn không giới hạn
        // trạng thái khi sửa cột này — cho sửa độc lập với luồng duyệt/huỷ.
        app.MapPost("/api/dealercontracts/{no}/root", async (string no, DealerContractRootDto dto, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim();
            var c = await db.DealerContracts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DealerContractNo == no);
            if (c is null) return Results.NotFound(new { no });
            c.DealerContractRoot = dto.DealerContractRoot;
            await db.SaveChangesAsync();
            return Results.Ok(new { c.DealerContractNo, c.DealerContractRoot });
        }).RequireAuthorization();


        // ===== Hợp đồng đại lý DMS40 ký 2 bên (DmsDealerContract — port 1:1 FrmDMS40_CT_DealerContractHTC_New, 2010.HTC/Sales/DMS40) =====
        // ===== #5824 TÌM HỢP ĐỒNG ĐẠI LÝ DMS40 — PHÍA NGÂN HÀNG — `FrmMngBankDMS40_CT_DealerContract` =====
        // Trace: menu sống `FrmBankMain.cs:334` → `btnSearch_Click` gọi `strWhereClause(...)` dựng WHERE RAW rồi
        //   `dms40_CT_DealerContractService.DMS40_CT_DealerContractMaster_Get(strWhere, CheckWH)` → WS
        //   `DMS40_CT_DealerContract_Get`/`_Get_WH` (TERP.WSHTC.64/WSHTC.asmx.cs:66859, bản LIVE, không phải
        //   `.Rel.`/`- Copy.cs`) → biz `DMS40_CT_DealerContract_Get_New20181119` (Biz.HTC.WH.cs:79586) →
        //   `DMS40_CT_DealerContract_GetX` (:79848) — SQL raw `select ... from DMS40_CT_DealerContract ctdc
        //   inner join Mst_Dealer md on ... (BUPattern) left join DMS40_CT_DealerContractDetail ctdcdt on
        //   ctdc.DlrCtrNo = ctdcdt.DlrCtrNo` rồi nối `zzzzClauseWhere_strFilterWhereClause` — WHERE là CHUỖI THÔ do
        //   WinForm tự dựng (không qua BuildWhere allow-list), nên các cột filter dưới đây lấy ĐÚNG theo
        //   `strWhereClause`/`strWhereClauseDetail` (dòng 503-666 file WinForm), không suy đoán.
        // Route CŨ (`status`/`dealer`) đã có trước #5824 nhưng CHƯA đủ bộ lọc màn ngân hàng — bổ sung filter,
        // KHÔNG đổi ngữ nghĩa 2 tham số cũ (đổi tên sẽ phá caller khác đang dùng `status`/`dealer` exact-match).
        // 🔴 PHÁT HIỆN — MẶC ĐỊNH TRẠNG THÁI khi `dlrctrstatus` bỏ trống: nguồn KHÔNG trả hết, mà tự thêm
        //   `(DlrCtrStatus = 'S' or DlrCtrStatus = 'AJ')` (dòng 569-582) — chỉ hợp đồng Đã ký/Đã điều chỉnh.
        //   Mặc định này CHỈ thuộc màn ngân hàng (xây ở WinForm, không nằm trong biz dùng chung), các màn khác
        //   gọi cùng biz tự dựng WHERE riêng không có mặc định này — nên KHÔNG đổi default của route cũ, mà
        //   `status` nay nhận CSV (vd. "S,AJ"); FE màn ngân hàng PHẢI tự truyền "S,AJ" khi dropdown rỗng để khớp 1:1.
        // 📌 NỢ: scope `Mst_Dealer.BUCode like @strBUPatternOfUser` (ability-of-user theo BU) trong nguồn —
        //   Mini chỉ có tenant OrgId, không có khái niệm BUPattern/ability-of-user per-user ở route này; ghi nợ,
        //   không bịa logic BU giả.
        // ⚪ `contractdatefrom/to` KHÔNG được cộng giờ (so sánh thẳng chuỗi ngày), trong khi `createdfrom/to`
        //   CÓ cộng " 00:00:00"/" 23:59:59" — lệch quy ước thật của nguồn, giữ nguyên (không phải lỗi port).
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
                    c.CancelDTime, c.CancelBy,   // #1240 §12
                    lines = db.DmsDealerContractDtls.Count(l => l.OrgId == t.OrgId && l.DlrCtrNo == c.DlrCtrNo) }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        // Chọn ngân hàng phát hành bảo lãnh MD (port 1:1 FrmDMS40_SelectedBankMD btnApply_Click) — chỉ khi chưa chọn NH (BankCodeMD rỗng).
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


        // #164: đọc dòng hợp đồng đại lý DMS40 (`DMS40_CT_DealerContractDetail`).
        app.MapGet("/api/dmsdealercontracts/{no}/lines", async (string no, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim();
            var c = await db.DmsDealerContracts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DlrCtrNo == no);
            if (c is null) return Results.NotFound(new { no });
            var lines = await db.DmsDealerContractDtls.Where(l => l.OrgId == t.OrgId && l.DlrCtrNo == no)
                .Select(l => new { l.CarId, l.OriginNo, l.ProductionYear, l.UnitPrice, l.ApprovedDate,
                    l.DlrCtrStatusDtl, l.FlagDepositPmt, l.Remark, l.LogLUDateTime, l.LogLUBy }).ToListAsync();
            // Hiện luôn dấu vết mà bước duyệt cấp 2 để lại TRÊN XE (`Car_Car.FlagDealerContractDMS40`/`DlrCtrNo`).
            var carIds = lines.Select(l => l.CarId).ToList();
            var cars = await db.CarVinMasters.Where(v => v.OrgId == t.OrgId && carIds.Contains(v.VIN))
                .Select(v => new { v.VIN, v.DlrCtrNo, v.FlagDealerContractDMS40, v.LogLUDateTime, v.LogLUBy }).ToListAsync();
            return Results.Ok(new { c.DlrCtrNo, c.DealerCode, c.ContractDate, c.DlrCtrStatus, c.HTCSignStatus, c.DlrSignStatus, c.DlrApprDTime, c.DlrApprBy, c.FilePath, c.Remark, c.CreatedAt,   // #1429 §12
                c.HTCAppr1DTime, c.HTCAppr1By, c.HTCAppr2DTime, c.HTCAppr2By, c.BankCodeMD, c.FlagDlrCtrAdjust, c.DlrCtrNoParent, c.RejectDTime, c.RejectBy,
                c.DCPType, c.TotalAmount, c.CreateDTime, c.CreateBy, c.LUDTime, c.LUBy,
                c.PMTermNo, c.DepositPercent, c.GuaranteePercent, c.GuaranteeDays, c.DepositDutyEndDays, c.GuaranteeEndDays,
                c.CancelDTime, c.CancelBy, c.LogLUDateTime, c.LogLUBy,
                count = lines.Count, lines, cars });
        }).RequireAuthorization();


        // ===== #184 SỬA hợp đồng đại lý DMS40 — `DMS40_CT_DealerContract_Update_New20200130` =====
        // Nguồn: `TERP.BizHTC/DMS40/0.34.Contract.cs:3486` (csproj 125).
        // BƯỚC 3B: md5 CẢ FILE `e2f3680f` KHỚP 2 máy. TWIN: có ở CẢ HAI bit, cùng bản `_New20200130`.
        // Đã liệt kê ranh giới hàm trước khi đọc: 3486 → 3783 (hàm kế tiếp `_UpdateBankCodeMDAndSendMail` ở 3784).
        //
        // 🔴 Cách tìm ra: biến mô-tip field-mask (#183) thành phép quét — `grep -rl "Ft_Cols_Upd"` toàn biz ra
        //    **36 hàm** dùng cơ chế này. Đây là hàm thứ hai được port, và là lệnh còn thiếu của cụm
        //    `DMS40_CT_DealerContract` (bề mặt WS 16 lệnh, #164–#166 đã đóng 6 cặp `_X`/`_XAdjust`).
        //
        // 🔴 FIELD-MASK với **HAI** cột (khác #183 chỉ một):
        //    `bUpd_BankCodeMD = mask.Contains("DMS40_CT_DealerContract.BankCodeMD".ToUpper())`
        //    `bUpd_FilePath   = mask.Contains("DMS40_CT_DealerContract.FilePath".ToUpper())`
        //    Chỉ cột có trong mask mới vào `alColumnEffective`; `LogLUDateTime`/`LogLUBy` **luôn** được ghi.
        //
        // 🔴 GUARD THEO CỘT — chỉ chạy khi `bUpd_BankCodeMD`, gồm BỐN lớp:
        //    1. `CheckDB(..., DlrSignStatus=Approved, HTCSignStatus=Approved2, DlrCtrStatus=Signed)`
        //       ⇒ chỉ gán ngân hàng bảo lãnh MD cho hợp đồng **đã ký đủ hai bên và đã ở trạng thái Đã ký**;
        //    2. `Update_InvalidExistBankCodeMD` — hợp đồng **đã có** `BankCodeMD` thì CHẶN
        //       (muốn đổi phải qua biên bản huỷ NH bảo lãnh, xem #182);
        //    3. `Mst_BankDealer_CheckDB(..., FlagActive, FlagBankGrt)` — ngân hàng phải tồn tại, còn hoạt động
        //       và **được phép bảo lãnh**;
        //    4. `Update_ExistCancelMinutesNoNotCancel` — nếu hợp đồng còn **biên bản huỷ chưa ở trạng thái huỷ**
        //       thì CHẶN (không gán NH mới khi tiến trình huỷ đang dở).
        //    ⇒ Nhánh `bUpd_FilePath` KHÔNG có guard nào — sửa file lúc nào cũng được.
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
                // (1) ba trục phải đủ
                if (c.DlrSignStatus != "A" || c.HTCSignStatus != "A2" || c.DlrCtrStatus != "S")
                    return Results.BadRequest(new { error = $"Chỉ gán ngân hàng bảo lãnh MD cho hợp đồng đã ký đủ (đang: đại lý '{c.DlrSignStatus}', bên A '{c.HTCSignStatus}', hợp đồng '{c.DlrCtrStatus}')." });
                // (2) đã có NH thì chặn — muốn đổi phải qua biên bản huỷ NH bảo lãnh
                if (!string.IsNullOrWhiteSpace(c.BankCodeMD))
                    return Results.BadRequest(new { error = $"Hợp đồng đã có ngân hàng bảo lãnh '{c.BankCodeMD}' — muốn đổi phải lập biên bản huỷ NH bảo lãnh trước.", bankCodeMD = c.BankCodeMD });
                // (3) ngân hàng phải tồn tại, còn hoạt động và ĐƯỢC PHÉP BẢO LÃNH
                var bank = (dto.BankCodeMD ?? "").Trim().ToUpperInvariant();
                if (bank.Length == 0) return Results.BadRequest(new { error = "Chưa chọn ngân hàng bảo lãnh MD." });
                var bd = await db.DealerBanks.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.BankCode == bank && x.DealerCode == c.DealerCode);
                if (bd is null) return Results.BadRequest(new { error = $"Ngân hàng {bank} không thuộc danh sách của đại lý {c.DealerCode}.", bankCode = bank });
                if (bd.FlagActive != "1") return Results.BadRequest(new { error = $"Ngân hàng {bank} đã ngừng hoạt động.", bankCode = bank });
                if (bd.FlagBankGrt != "1") return Results.BadRequest(new { error = $"Ngân hàng {bank} không được phép bảo lãnh.", bankCode = bank });
                // (4) còn biên bản huỷ NH chưa ở trạng thái huỷ ⇒ chặn
                var pending = await db.DmsCancelMinutesSet
                    .Where(x => x.OrgId == t.OrgId && x.DlrCtrNo == no && x.CancelMinutesStatus != "C")
                    .Select(x => new { x.CancelMinutesNo, x.CancelMinutesStatus }).FirstOrDefaultAsync();
                if (pending is not null)
                    return Results.BadRequest(new { error = $"Còn biên bản huỷ {pending.CancelMinutesNo} ở trạng thái '{pending.CancelMinutesStatus}' — chưa gán ngân hàng mới được.", cancelMinutesNo = pending.CancelMinutesNo });
                // (5) còn bản hợp đồng điều chỉnh chưa ở trạng thái huỷ ⇒ chặn (0.34.Contract.cs:3933-3968)
                var pendingAdjust = await db.DmsDealerContracts
                    .Where(x => x.OrgId == t.OrgId && x.DlrCtrNoParent == no && x.DlrCtrStatus != "C")
                    .Select(x => new { x.DlrCtrNo, x.DlrCtrStatus }).FirstOrDefaultAsync();
                if (pendingAdjust is not null)
                    return Results.BadRequest(new { error = $"Còn bản hợp đồng điều chỉnh {pendingAdjust.DlrCtrNo} ở trạng thái '{pendingAdjust.DlrCtrStatus}' — chưa gán ngân hàng mới được.", dlrCtrNoParent = pendingAdjust.DlrCtrNo });
            }

            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var now = DateTime.Now;
            if (updFile) c.FilePath = (dto.FilePath ?? "").Trim();      // nhánh này KHÔNG có guard, đúng nguồn
            if (updBank) c.BankCodeMD = (dto.BankCodeMD ?? "").Trim().ToUpperInvariant();
            c.LogLUDateTime = now; c.LogLUBy = who;                     // luôn ghi, kể cả mask rỗng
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
                return Results.BadRequest(new { error = $"Chỉ gán ngân hàng bảo lãnh MD cho hợp đồng đã ký đủ (đang: đại lý '{c.DlrSignStatus}', bên A '{c.HTCSignStatus}', hợp đồng '{c.DlrCtrStatus}')." });

            if (!string.IsNullOrWhiteSpace(c.BankCodeMD))
                return Results.BadRequest(new { error = $"Hợp đồng đã có ngân hàng bảo lãnh '{c.BankCodeMD}' — muốn đổi phải lập biên bản huỷ NH bảo lãnh trước.", bankCodeMD = c.BankCodeMD });

            var bank = (dto.BankCodeMD ?? "").Trim().ToUpperInvariant();
            if (string.IsNullOrWhiteSpace(bank)) return Results.BadRequest(new { error = "Chưa chọn ngân hàng bảo lãnh MD." });
            
            var bd = await db.DealerBanks.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.BankCode == bank && x.DealerCode == c.DealerCode);
            if (bd is null) return Results.BadRequest(new { error = $"Ngân hàng {bank} không thuộc danh sách của đại lý {c.DealerCode}.", bankCode = bank });
            if (bd.FlagActive != "1") return Results.BadRequest(new { error = $"Ngân hàng {bank} đã ngừng hoạt động.", bankCode = bank });
            if (bd.FlagBankGrt != "1") return Results.BadRequest(new { error = $"Ngân hàng {bank} không được phép bảo lãnh.", bankCode = bank });

            var pendingCancel = await db.DmsCancelMinutesSet
                .Where(x => x.OrgId == t.OrgId && x.DlrCtrNo == no && x.CancelMinutesStatus != "C")
                .Select(x => new { x.CancelMinutesNo, x.CancelMinutesStatus }).FirstOrDefaultAsync();
            if (pendingCancel is not null)
                return Results.BadRequest(new { error = $"Còn biên bản huỷ {pendingCancel.CancelMinutesNo} ở trạng thái '{pendingCancel.CancelMinutesStatus}' — chưa gán ngân hàng mới được.", cancelMinutesNo = pendingCancel.CancelMinutesNo });

            var pendingAdjust = await db.DmsDealerContracts
                .Where(x => x.OrgId == t.OrgId && x.DlrCtrNoParent == no && x.DlrCtrStatus != "C")
                .Select(x => new { x.DlrCtrNo, x.DlrCtrStatus }).FirstOrDefaultAsync();
            if (pendingAdjust is not null)
                return Results.BadRequest(new { error = $"Còn bản hợp đồng điều chỉnh {pendingAdjust.DlrCtrNo} ở trạng thái '{pendingAdjust.DlrCtrStatus}' — chưa gán ngân hàng mới được.", dlrCtrNoParent = pendingAdjust.DlrCtrNo });

            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            c.BankCodeMD = bank;
            c.FlagDlrCtrAdjust = dto.FlagDlrCtrAdjust == "1" ? "1" : "0";
            c.LogLUDateTime = DateTime.Now;
            c.LogLUBy = who;

            await db.SaveChangesAsync();
            return Results.Ok(new { c.DlrCtrNo, c.BankCodeMD, c.FlagDlrCtrAdjust, c.LogLUDateTime, c.LogLUBy });
        }).RequireAuthorization();


        // ===== #166 lưu hợp đồng đại lý DMS40 — `DMS40_CT_DealerContract_SaveX_New20190404` =====
        // Nguồn: `TERP.BizHTC/DMS40/0.34.Contract.cs:1442` (csproj 125) — BƯỚC 3B: md5 CẢ FILE `e2f3680f` KHỚP 2 máy.
        // Đây là hàm **UPSERT + XOÁ trong một** (`objFlagIsDelete`), hoàn tất nốt cặp `_Save`/`_SaveAdjust`
        // — cặp thứ 6 và cuối cùng của cụm `DMS40_CT_DealerContract` (xem #164/#165).
        app.MapPost("/api/dmsdealercontracts", async (DmsDealerContractDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var now = DateTime.Now;
            var no = string.IsNullOrWhiteSpace(dto.DlrCtrNo) ? "DLC40" + now.ToString("yyMMddHHmmss") : dto.DlrCtrNo!.Trim();
            var existing = await db.DmsDealerContracts.FirstOrDefaultAsync(c => c.OrgId == t.OrgId && c.DlrCtrNo == no);

            // ---- nhánh XOÁ: nguồn `if (rows < 1 && bIsDelete) goto Done` ⇒ xoá cái không có là THÀNH CÔNG (idempotent).
            if (dto.FlagIsDelete)
            {
                if (existing is null) return Results.Ok(new { DlrCtrNo = no, deleted = 0, note = "Không tồn tại — nguồn coi là thành công." });
                var dead = await db.DmsDealerContractDtls.Where(l => l.OrgId == t.OrgId && l.DlrCtrNo == no).ToListAsync();
                db.DmsDealerContractDtls.RemoveRange(dead);
                db.DmsDealerContracts.Remove(existing);
                await db.SaveChangesAsync();
                return Results.Ok(new { DlrCtrNo = no, deleted = 1, lines = dead.Count });
            }

            if (string.IsNullOrWhiteSpace(dto.DealerCode)) return Results.BadRequest(new { error = "Cần mã đại lý." });
            var dealerCode = dto.DealerCode.Trim().ToUpperInvariant();

            // 🔴 Guard "chỉ sửa được khi CHƯA ai ký" — nguồn viết `!(DlrSignStatus == P) && !(DlrCtrStatus == NS)`.
            // ⚠️ Đây là **VÀ**, không phải HOẶC: nguồn chỉ chặn khi CẢ HAI đều lệch. Giữ nguyên đúng nguồn
            //    (cùng tinh thần `CKTT` ở #163: không "sửa cho hợp lý" một luật của nghiệp vụ), có ghi chú.
            if (existing is not null && existing.DlrSignStatus != "P" && existing.DlrCtrStatus != "NS")
                return Results.BadRequest(new { error = $"Hợp đồng đang ở DlrSignStatus='{existing.DlrSignStatus}', DlrCtrStatus='{existing.DlrCtrStatus}' — không sửa được." });

            // `myCommon_CheckDealer(..., Active, Active)`
            var dlr = await db.Dealers.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DealerCode == dealerCode);
            if (dlr is null) return Results.BadRequest(new { error = $"Đại lý {dealerCode} không tồn tại." });
            if (dlr.FlagActive != "1") return Results.BadRequest(new { error = $"Đại lý {dealerCode} đang ngừng hoạt động." });

            // `DlrCtr_PaymentType_CheckDB(strDCPType, Active, Active)` — loại điều khoản thanh toán PHẢI có và còn hiệu lực.
            var dcp = (dto.DCPType ?? "").Trim().ToUpperInvariant();
            if (dcp.Length == 0) return Results.BadRequest(new { error = "Chưa chọn loại điều khoản thanh toán (DCPType)." });
            var dcpRow = await db.PaymentTermMsts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DCPType == dcp);
            if (dcpRow is null) return Results.BadRequest(new { error = $"Loại điều khoản thanh toán '{dcp}' không tồn tại." });
            if (dcpRow.FlagActive != "1") return Results.BadRequest(new { error = $"Loại điều khoản thanh toán '{dcp}' đã ngừng hiệu lực." });

            var dtlIn = (dto.Lines ?? new()).Where(l => !string.IsNullOrWhiteSpace(l.CarId)).ToList();
            // Nguồn ném `..._Input_DMS40_CT_DealerContractDetailTblNotFound` khi thiếu bảng dòng.
            if (dtlIn.Count == 0) return Results.BadRequest(new { error = "Cần ít nhất 1 xe trong hợp đồng." });

            // ---- Kiểm TỪNG XE + rút bộ điều khoản thanh toán ----
            string? pmTermNo = null; PaymentTerm? pmTerm = null;
            var built = new List<DmsDealerContractDtl>();
            foreach (var l in dtlIn)
            {
                var carId = l.CarId!.Trim().ToUpperInvariant();
                // `myCar_CheckCar(..., strDealerCodeToCheck: DealerCode của user)` — xe phải TỒN TẠI và thuộc ĐÚNG đại lý đó.
                // ⚠️ Hai vế còn lại của guard nguồn (`FlagActive` và `PaymentStatus ∈ {P,A,F}`) chưa có cột trong
                //    `CarVinMaster` ⇒ **ĐÃ GHI NỢ**, không bịa.
                var car = await db.CarVinMasters.FirstOrDefaultAsync(v => v.OrgId == t.OrgId && v.VIN == carId);
                if (car is null) return Results.BadRequest(new { error = $"Xe {carId} không tồn tại.", carId });
                if (!string.IsNullOrWhiteSpace(car.DealerCode) && car.DealerCode != dealerCode)
                    return Results.BadRequest(new { error = $"Xe {carId} thuộc đại lý {car.DealerCode}, không phải {dealerCode}.", carId });

                // 🔴 Xe ĐÃ nằm trong một hợp đồng đại lý khác:
                //    · `FlagDealerContractDMS40 = "0"` ⇒ LỖI `ExistDlrCtrNo` (hợp đồng cũ chưa DMS40-hoá, chặn thẳng);
                //    · `= "1"` ⇒ chỉ cho dùng lại khi hợp đồng cũ **đã HUỶ** (`DlrCtrStatus = "C"`).
                if (!string.IsNullOrWhiteSpace(car.DlrCtrNo) && car.DlrCtrNo != no)
                {
                    if (car.FlagDealerContractDMS40 != "1")
                        return Results.BadRequest(new { error = $"Xe {carId} đã thuộc hợp đồng {car.DlrCtrNo}.", carId });
                    var old = await db.DmsDealerContracts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DlrCtrNo == car.DlrCtrNo);
                    if (old is not null && old.DlrCtrStatus != "C")
                        return Results.BadRequest(new { error = $"Xe {carId} đang thuộc hợp đồng {car.DlrCtrNo} (trạng thái '{old.DlrCtrStatus}') — chỉ dùng lại được khi hợp đồng đó đã huỷ (C).", carId });
                }

                // `Ord_SalesOrderDetail_CheckDB(CarId, exist)` — xe phải đã map vào một dòng đơn bán.
                var soLine = await db.SalesOrderLines.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.CarId == carId);
                if (soLine is null) return Results.BadRequest(new { error = $"Xe {carId} chưa có dòng đơn bán (Ord_SalesOrderDetail).", carId });

                // `Mst_PaymentTerm_CheckSpecCode(SpecCode, EffectiveDate = ApprovedDate của DÒNG SO)` — phải ra ĐÚNG MỘT dòng.
                var eff = soLine.ApprovedDate ?? now;
                var terms = await db.PaymentTerms.Where(x => x.OrgId == t.OrgId && x.SpecCode == car.SpecCode && x.FlagActive == "1"
                        && x.EffectiveDateFrom <= eff && (x.EffectiveDateTo == null || x.EffectiveDateTo >= eff)).AsNoTracking().ToListAsync();
                if (terms.Count != 1)
                    return Results.BadRequest(new { error = $"Xe {carId} (spec {car.SpecCode}): tìm thấy {terms.Count} điều khoản thanh toán hiệu lực ngày {eff:yyyy-MM-dd} — nguồn đòi đúng 1.", carId });
                var term = terms[0];

                // 🔴 MỌI XE trong hợp đồng phải CÙNG một `PMTermNo` (lỗi `PaymentTermNotMatch`):
                //    xe đầu tiên ấn định bộ điều khoản, xe sau lệch là chặn.
                if (pmTermNo is null) { pmTermNo = term.PMTermNo; pmTerm = term; }
                else if (pmTermNo != term.PMTermNo)
                    return Results.BadRequest(new { error = $"Xe {carId} có điều khoản '{term.PMTermNo}', khác điều khoản '{pmTermNo}' của các xe trước — hợp đồng phải thuần nhất.", carId });

                built.Add(new DmsDealerContractDtl { OrgId = t.OrgId, DlrCtrNo = no, CarId = carId,
                    OriginNo = l.OriginNo, ProductionYear = l.ProductionYear, UnitPrice = l.UnitPrice,
                    // `drScan["ApprovedDate"]` lấy từ **dòng SO**, KHÔNG phải ngày hệ thống (nguồn có comment đã đổi).
                    ApprovedDate = soLine.ApprovedDate,
                    DlrCtrStatusDtl = "NS",
                    FlagDepositPmt = term.FlagDepositPmt,   // chép từ điều khoản, không lấy input
                    Remark = (l.Remark ?? "").Trim(),
                    LogLUDateTime = now, LogLUBy = who });
            }

            var c = existing ?? new DmsDealerContract { OrgId = t.OrgId, DlrCtrNo = no };
            c.DealerCode = dealerCode;
            c.DCPType = dcp;
            // Nguồn KHÔNG lấy ngày hợp đồng từ input: `ContractDate = dtimeSys`, `TotalAmount = 0.0`.
            c.ContractDate = now.Date;
            c.TotalAmount = 0m;
            c.BankCodeMD = null; c.FilePath = null;
            c.DlrApprDTime = null; c.DlrApprBy = null;
            c.HTCAppr1DTime = null; c.HTCAppr1By = null;
            c.HTCAppr2DTime = null; c.HTCAppr2By = null;
            c.RejectDTime = null; c.RejectBy = null;
            c.FlagDlrCtrAdjust = "0"; c.DlrSignStatus = "P"; c.HTCSignStatus = "P"; c.DlrCtrStatus = "NS";
            c.Remark = (dto.Remark ?? "").Trim();
            // 🔴 CreateDTime/CreateBy: GIỮ NGUYÊN của bản ghi cũ khi lưu đè, chỉ điền mới khi chưa có.
            c.CreateDTime ??= now; c.CreateBy ??= who;
            c.LUDTime = now; c.LUBy = who;
            // Bộ SÁU cột điều khoản chép từ điều khoản của xe đầu tiên (sau khi đã bắt mọi xe thuần nhất).
            c.PMTermNo = pmTermNo;
            c.DepositPercent = pmTerm?.DepositPercent; c.GuaranteePercent = pmTerm?.GuaranteePercent;
            c.GuaranteeDays = pmTerm?.GuaranteeDays; c.DepositDutyEndDays = pmTerm?.DepositDutyEndDays;
            c.GuaranteeEndDays = pmTerm?.GuaranteeEndDays;
            c.LogLUDateTime = now; c.LogLUBy = who;
            if (existing is null) db.DmsDealerContracts.Add(c);

            // Lưu đè ⇒ thay trọn bộ dòng (nguồn dựng lại `#input` rồi merge theo DlrCtrNo).
            var oldDtls = await db.DmsDealerContractDtls.Where(l => l.OrgId == t.OrgId && l.DlrCtrNo == no).ToListAsync();
            if (oldDtls.Count > 0) db.DmsDealerContractDtls.RemoveRange(oldDtls);
            db.DmsDealerContractDtls.AddRange(built);
            await db.SaveChangesAsync();
            return Results.Ok(new { c.DlrCtrNo, c.DealerCode, c.DCPType, c.ContractDate, c.TotalAmount,
                c.PMTermNo, c.DepositPercent, c.GuaranteePercent, c.GuaranteeDays, c.DepositDutyEndDays, c.GuaranteeEndDays,
                c.CreateDTime, c.CreateBy, c.LUDTime, c.LUBy, lines = built.Count });
        }).RequireAuthorization();


        // 🔴 TẠO HỢP ĐỒNG ĐIỀU CHỈNH — `DMS40_CT_DealerContract_SaveAdjust_New20181115` (0.34.Contract.cs:2410).
        // Sinh một hợp đồng MỚI trỏ về hợp đồng gốc qua `DlrCtrNoParent`, cờ `FlagDlrCtrAdjust = "1"`,
        // hai trục ký quay lại "P" và trạng thái "NS". Hợp đồng gốc **chưa** đổi ở bước này —
        // nó chỉ thành **"AJ"** khi đại lý duyệt bản điều chỉnh.
        // ⚠️ Nguồn sinh số bằng `SequenceGetForDlrCtrNoAdjust_New20190523` (tách số gốc theo "/" rồi lấy
        //    sequence từ DB). MiniHTC chưa có bảng sequence ⇒ dùng quy ước `<số gốc>/ĐC<n>` — **đã ghi nợ**.
        app.MapPost("/api/dmsdealercontracts/{no}/adjust", async (string no, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim();
            var parent = await db.DmsDealerContracts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DlrCtrNo == no);
            if (parent is null) return Results.NotFound(new { no });
            if (parent.DlrCtrStatus == "C") return Results.BadRequest(new { error = "Hợp đồng đã huỷ — không điều chỉnh được." });
            if (parent.DlrCtrStatus == "AJ") return Results.BadRequest(new { error = "Hợp đồng đã có bản điều chỉnh." });
            var seq = await db.DmsDealerContracts.CountAsync(x => x.OrgId == t.OrgId && x.DlrCtrNoParent == no) + 1;
            var newNo = no + "/ĐC" + seq;
            if (await db.DmsDealerContracts.AnyAsync(x => x.OrgId == t.OrgId && x.DlrCtrNo == newNo))
                return Results.BadRequest(new { error = $"Số hợp đồng điều chỉnh {newNo} đã tồn tại!" });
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


        // 🔴 ĐẠI LÝ (bên B) DUYỆT — `DMS40_CT_DealerContract_DlrApprove_New20190531` (0.34.Contract.cs:4069):
        // gán `DlrSignStatus = TConst.DlrSignStatus.**Approved** ("A")` — KHÔNG phải "S" như port cũ.
        // ===== #165 bên B (đại lý) duyệt hợp đồng — BA lệnh WS, KHÔNG phải một =====
        // Nguồn: `TERP.BizHTC/DMS40/0.34.Contract.cs` (csproj 125), md5 cả file `e2f3680f` **KHỚP 2 máy**:
        //   · `_DlrApprove_New20190531`                  (4069) — hợp đồng THƯỜNG
        //   · `_DlrApproveAdjust_New20181115`            (4410) — hợp đồng ĐIỀU CHỈNH
        //   · `_DlrApproveAdjustAndSendMail_New20190529` (4743) — điều chỉnh + gửi mail
        //
        // 🔴 Port cũ phân biệt hai luồng bằng "có `DlrCtrNoParent` hay không" — **SAI TRỤC**. Nguồn phân biệt
        //    bằng cờ `FlagDlrCtrAdjust` (`strFlagDlrCtrAdjustListToCheck`: Inactive vs Active), và hai bản còn
        //    **khác nhau ở guard `HTCSignStatus`** — trục mà port cũ **không kiểm gì cả**:
        //      · THƯỜNG      → `HTCSignStatus = "P"`  (bên B ký TRƯỚC, bên A duyệt SAU)
        //      · ĐIỀU CHỈNH  → `HTCSignStatus = "A2"` (bên A đã duyệt cấp 2 rồi bên B mới ký)
        //    ⇒ khớp đúng cặp đối lập đã phát hiện ở #164, nhìn từ phía bên B.
        // ⚠️ Cả ba đều KHÔNG gọi `myCommon_CheckHTCDirect` (dòng đó bị comment trong nguồn) — hợp lý vì
        //    đây là thao tác của ĐẠI LÝ, không phải của HTC. Giữ nguyên, không tự thêm RBAC.
        app.MapPost("/api/dmsdealercontracts/{no}/dlr-approve", async (string no, DmsDlrApproveDto? dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            no = no.Trim();
            var c = await db.DmsDealerContracts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DlrCtrNo == no);
            if (c is null) return Results.NotFound(new { no });
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var now = DateTime.Now;

            // Ba guard chung của cả ba bản: đại lý còn chờ, hợp đồng chưa ký.
            if (c.DlrSignStatus != "P") return Results.BadRequest(new { error = $"Bên B đang ở trạng thái '{c.DlrSignStatus}' — chỉ duyệt khi đang chờ (P)." });
            if (c.DlrCtrStatus != "NS") return Results.BadRequest(new { error = $"Hợp đồng đang ở '{c.DlrCtrStatus}' — bên B chỉ ký khi chưa ký (NS)." });

            var isAdjust = c.FlagDlrCtrAdjust == "1";
            if (!isAdjust && c.HTCSignStatus != "P")
                return Results.BadRequest(new { error = $"Bên A đang ở '{c.HTCSignStatus}' — hợp đồng thường thì bên B ký khi bên A còn chờ (P)." });
            if (isAdjust && c.HTCSignStatus != "A2")
                return Results.BadRequest(new { error = $"Bên A đang ở '{c.HTCSignStatus}' — hợp đồng điều chỉnh thì bên B chỉ ký SAU khi bên A duyệt cấp 2 (A2)." });

            c.DlrSignStatus = "A"; c.DlrApprDTime = now; c.DlrApprBy = who;
            // Nguồn upload file hợp đồng vào `Contracts_Temp` rồi MOVE sang `Contracts` và ghi lại đường dẫn ĐÍCH.
            // MiniHTC chưa có tầng lưu file ⇒ nhận sẵn đường dẫn — **đã ghi nợ** (cùng món nợ #164).
            if (!string.IsNullOrWhiteSpace(dto?.FilePath)) c.FilePath = dto!.FilePath!.Trim();

            var dtls = await db.DmsDealerContractDtls.Where(l => l.OrgId == t.OrgId && l.DlrCtrNo == c.DlrCtrNo).ToListAsync();
            string? parentMarked = null;

            if (!isAdjust)
            {
                // Bản THƯỜNG: **KHÔNG đổi `DlrCtrStatus`** (hợp đồng vẫn "NS" chờ bên A duyệt).
                //   Dòng nhận `DlrCtrStatusDtl = f.DlrSignStatus` ⇒ "A", LogLU lấy từ `DlrAppr*`.
                foreach (var l in dtls) { l.DlrCtrStatusDtl = c.DlrSignStatus; l.LogLUDateTime = now; l.LogLUBy = who; }
            }
            else
            {
                // Bản ĐIỀU CHỈNH: bên B ký là bước CUỐI ⇒ hợp đồng con chuyển thẳng sang **"S" (đã ký)**,
                //   và nguồn chạy **BỐN** câu update: header con · header GỐC · dòng con · dòng GỐC.
                c.DlrCtrStatus = "S";
                c.Remark = dto?.Remark;
                foreach (var l in dtls) { l.DlrCtrStatusDtl = c.DlrCtrStatus; l.LogLUDateTime = now; l.LogLUBy = who; }

                if (!string.IsNullOrWhiteSpace(c.DlrCtrNoParent))
                {
                    var parent = await db.DmsDealerContracts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DlrCtrNo == c.DlrCtrNoParent);
                    if (parent is null)
                        return Results.BadRequest(new { error = $"Không tìm thấy hợp đồng gốc {c.DlrCtrNoParent}." });
                    // `on t.DlrCtrNo = f.DlrCtrNoParent` ⇒ hợp đồng GỐC bị đánh **"AJ" (đã điều chỉnh)**.
                    parent.DlrCtrStatus = "AJ"; parent.LogLUDateTime = now; parent.LogLUBy = who;
                    parentMarked = parent.DlrCtrNo;
                    // Câu update thứ TƯ: dòng của hợp đồng GỐC cũng nhận "AJ" — port cũ bỏ hẳn.
                    var pDtls = await db.DmsDealerContractDtls.Where(l => l.OrgId == t.OrgId && l.DlrCtrNo == parent.DlrCtrNo).ToListAsync();
                    foreach (var l in pDtls) { l.DlrCtrStatusDtl = "AJ"; l.LogLUDateTime = now; l.LogLUBy = who; }

                    // Bản `AndSendMail` chỉ khác bản `Adjust` ở HAI điểm: (1) CheckDB **lần hai** trên hợp đồng
                    // GỐC để lấy `BankCodeMD` của bản gốc; (2) gọi `DMS40_Email_BatchSendEmail_SendForDealerContractDlrApproveAdjustX`.
                    // ⇒ ở đây chỉ port điểm (1); việc gửi mail thật **ghi nợ**.
                    if (dto?.SendMail == true && string.IsNullOrWhiteSpace(parent.BankCodeMD))
                        return Results.BadRequest(new { error = $"Hợp đồng gốc {parent.DlrCtrNo} chưa có ngân hàng bảo lãnh MD — không gửi thông báo được." });
                }
            }

            c.LogLUDateTime = now; c.LogLUBy = who;
            await db.SaveChangesAsync();
            return Results.Ok(new { c.DlrCtrNo, c.DlrSignStatus, c.DlrCtrStatus, c.DlrApprDTime, c.DlrApprBy,
                adjust = isAdjust, parentAdjusted = parentMarked, lines = dtls.Count,
                mailQueued = dto?.SendMail == true ? "NỢ: chưa nối tầng gửi mail thật" : null });
        }).RequireAuthorization();


        // 🔴 HTC (bên A) duyệt **HAI CẤP** — `_HTCApprove1Adjust` (5748) rồi `_HTCApprove2Adjust` (5870),
        // và `_HTCRejectAdjust` (6548). Cấp 2 guard `HTCSignStatus = "A1"` **VÀ** `DlrCtrStatus = "NS"`,
        // sau khi duyệt vẫn **giữ `DlrCtrStatus = "NS"`** — port cũ tự suy "hai bên ký ⇒ Signed" là SAI.
        app.MapPost("/api/dmsdealercontracts/{no}/htc-approve", async (string no, DmsHtcApproveDto? dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            no = no.Trim();
            var c = await db.DmsDealerContracts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DlrCtrNo == no);
            if (c is null) return Results.NotFound(new { no });
            if (c.DlrCtrStatus == "C") return Results.BadRequest(new { error = "Hợp đồng đã huỷ." });
            var level = dto?.Level ?? 1;
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var now = DateTime.Now;

            // ===== #164 họ hàm KHÔNG-điều-chỉnh =====
            // 🔴 SỬA KẾT LUẬN SAI của lượt trước ("Nguồn KHÔNG có bản không-Adjust"). Bề mặt WS 64-bit
            //    (`WSHTC.asmx.cs`) liệt kê **HAI HỌ SONG SONG**, mỗi thao tác có đúng hai bản:
            //      `_HTCApprove1_New20181115`   ·  `_HTCApprove1Adjust_New20181115`
            //      `_HTCApprove2_New20190531`   ·  `_HTCApprove2Adjust_New20190531`
            //      `_HTCReject_New20181115`     ·  `_HTCRejectAdjust_New20181115`
            //    Thân bản thường ở `DMS40/zTemp.0.34.Contract.cs` (318 · 769 · 1115), csproj 129.
            //    BƯỚC 3B: `_HTCApprove2X_New20190531` bắt đầu **cùng dòng 769 ở CẢ HAI máy**, md5 `4ffbda55` KHỚP.
            //
            // 🔴 HAI HỌ ĐỐI LẬP NHAU Ở TRỤC "ĐẠI LÝ ĐÃ KÝ CHƯA":
            //    · hợp đồng THƯỜNG (`FlagDlrCtrAdjust = "0"`) → guard `DlrSignStatus = **"A"**` (đại lý ký TRƯỚC, bên A duyệt SAU);
            //    · hợp đồng ĐIỀU CHỈNH (`= "1"`)              → guard `DlrSignStatus = **"P"**` (bên A duyệt TRƯỚC).
            //    Port cũ áp guard của họ ĐIỀU CHỈNH cho MỌI hợp đồng ⇒ hợp đồng thường **không bao giờ duyệt được**,
            //    và trạng thái `DlrCtrStatus = "S"` (đã ký) **không có đường vào** — đúng motif "AJ" ở `DlrCtrNoParent`.
            if (c.FlagDlrCtrAdjust != "1")
            {
                // Cả ba hàm thường đều guard `FlagDlrCtrAdjust = Inactive` + `DlrSignStatus = Approved`.
                if (c.DlrSignStatus != "A")
                    return Results.BadRequest(new { error = $"Đại lý đang ở '{c.DlrSignStatus}' — hợp đồng thường thì bên A chỉ thao tác SAU khi đại lý đã ký (A)." });
                if (c.DlrCtrStatus != "NS")
                    return Results.BadRequest(new { error = $"Hợp đồng đang ở '{c.DlrCtrStatus}' — bên A chỉ thao tác khi chưa ký (NS)." });

                if (dto?.Reject == true)
                {
                    // `_HTCRejectX`: guard HTC ∈ **{"P","A1"}** (một danh sách "P, A1"), rồi "R" + huỷ hợp đồng "C".
                    // ⚠️ Khác hẳn bản điều chỉnh: bản thường KHÔNG có nhánh "bỏ duyệt về P".
                    if (c.HTCSignStatus is not ("P" or "A1"))
                        return Results.BadRequest(new { error = $"Bên A đang ở '{c.HTCSignStatus}' — chỉ từ chối khi còn chờ (P) hoặc mới duyệt cấp 1 (A1)." });
                    c.HTCSignStatus = "R"; c.DlrCtrStatus = "C";
                    c.RejectDTime = now; c.RejectBy = who;      // nguồn dùng CẶP CỘT RIÊNG cho từ chối
                }
                else if (level == 1)
                {
                    // `_HTCApprove1X`: "P" → "A1", **giữ nguyên** DlrCtrStatus = "NS".
                    if (c.HTCSignStatus != "P")
                        return Results.BadRequest(new { error = $"Bên A đang ở '{c.HTCSignStatus}' — duyệt cấp 1 chỉ từ chờ (P)." });
                    c.HTCSignStatus = "A1"; c.DlrCtrStatus = "NS";
                    c.HTCAppr1DTime = now; c.HTCAppr1By = who;
                }
                else
                {
                    // `_HTCApprove2X_New20190531`: "A1" → "A2" **VÀ hợp đồng chuyển sang "S" (đã ký)**.
                    if (c.HTCSignStatus != "A1")
                        return Results.BadRequest(new { error = "Phải duyệt cấp 1 (A1) trước." });
                    c.HTCSignStatus = "A2"; c.DlrCtrStatus = "S";
                    c.HTCAppr2DTime = now; c.HTCAppr2By = who;
                    // Nguồn upload file hợp đồng đã ký rồi MOVE sang thư mục đích và ghi lại đường dẫn ĐÍCH.
                    // ⚠️ MiniHTC chưa có tầng lưu file ⇒ nhận sẵn đường dẫn từ client, **đã ghi nợ**.
                    if (!string.IsNullOrWhiteSpace(dto?.FilePath)) c.FilePath = dto!.FilePath!.Trim();
                    c.Remark = dto?.Remark;

                    var dtls = await db.DmsDealerContractDtls.Where(l => l.OrgId == t.OrgId && l.DlrCtrNo == c.DlrCtrNo).ToListAsync();
                    foreach (var l in dtls)
                    {
                        // `t.DlrCtrStatusDtl = f.DlrCtrStatus` và LogLU của dòng lấy từ **HTCAppr2***.
                        l.DlrCtrStatusDtl = c.DlrCtrStatus;
                        l.LogLUDateTime = now; l.LogLUBy = who;
                    }

                    // 🔴 Khối `// Update Car_Car:` — duyệt TỪNG DÒNG hợp đồng để GẮN hợp đồng vào xe:
                    //    `FlagDealerContractDMS40 = '1'` (gán CỨNG) + `DealerContractNo`/`DlrCtrNo` = số hợp đồng.
                    //    Sau đó nguồn còn gọi `Car_Car_UpdEndDays` để tính lại các mốc hết hạn theo hợp đồng — **ĐÃ GHI NỢ**.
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

            // ===== họ hàm ĐIỀU CHỈNH (`_HTCApprove1AdjustX` 5539 · `_HTCApprove2AdjustX` 5919 · `_HTCRejectAdjustX` 6320) =====
            // ⚠️ Luật phản trực giác: cả ba đều yêu cầu `DlrSignStatus = "P"` — bên A duyệt **TRƯỚC** khi đại lý ký.
            if (dto?.Reject == true)
            {
                // `_HTCRejectAdjustX`: guard Dlr="P", HTC ∈ {"A1","A2"}, HĐ ∈ {"NS","S"} —
                // **không từ chối được khi HTC chưa duyệt gì**.
                if (c.DlrSignStatus != "P") return Results.BadRequest(new { error = $"Đại lý đang ở '{c.DlrSignStatus}' — bên A chỉ thao tác khi đại lý còn chờ (P)." });
                if (c.HTCSignStatus is not ("A1" or "A2")) return Results.BadRequest(new { error = "Chỉ từ chối sau khi bên A đã duyệt cấp 1 (A1) hoặc cấp 2 (A2)." });
                if (c.DlrCtrStatus is not ("NS" or "S")) return Results.BadRequest(new { error = $"Hợp đồng đang ở '{c.DlrCtrStatus}' — không từ chối được." });
                // 🔴 HAI NHÁNH KHÁC HẲN NHAU tuỳ trạng thái hiện tại (nguồn 6389-6399):
                if (c.HTCSignStatus == "A1")
                {
                    // Đang cấp 1 ⇒ **BỎ DUYỆT**: quay về "P", hợp đồng trở lại "NS". KHÔNG phải từ chối.
                    c.HTCSignStatus = "P"; c.DlrCtrStatus = "NS";
                }
                else
                {
                    // Đang cấp 2 ⇒ từ chối thật: "R" **và HUỶ luôn hợp đồng** ("C").
                    c.HTCSignStatus = "R"; c.DlrCtrStatus = "C";
                }
            }
            else if (level == 1)
            {
                // `_HTCApprove1AdjustX`: guard Dlr="P", HTC="P", HĐ="NS".
                if (c.DlrSignStatus != "P") return Results.BadRequest(new { error = $"Đại lý đang ở '{c.DlrSignStatus}' — bên A chỉ duyệt khi đại lý còn chờ (P)." });
                if (c.HTCSignStatus != "P") return Results.BadRequest(new { error = $"Bên A đang ở '{c.HTCSignStatus}' — duyệt cấp 1 chỉ từ chờ (P)." });
                if (c.DlrCtrStatus != "NS") return Results.BadRequest(new { error = $"Hợp đồng đang ở '{c.DlrCtrStatus}' — duyệt cấp 1 chỉ khi chưa ký (NS)." });
                c.HTCSignStatus = "A1";
            }
            else
            {
                // `_HTCApprove2AdjustX`: guard Dlr="P", HTC="A1", HĐ="NS".
                if (c.DlrSignStatus != "P") return Results.BadRequest(new { error = $"Đại lý đang ở '{c.DlrSignStatus}' — bên A chỉ duyệt khi đại lý còn chờ (P)." });
                if (c.HTCSignStatus != "A1") return Results.BadRequest(new { error = "Phải duyệt cấp 1 (A1) trước." });
                if (c.DlrCtrStatus != "NS") return Results.BadRequest(new { error = $"Hợp đồng đang ở '{c.DlrCtrStatus}' — duyệt cấp 2 chỉ khi chưa ký (NS)." });
                c.HTCSignStatus = "A2"; c.HTCAppr2DTime = DateTime.Now;
                // ⚠️ Nguồn giữ nguyên DlrCtrStatus = "NS" sau cấp 2 — KHÔNG tự chuyển sang "S".
            }
            await db.SaveChangesAsync();
            return Results.Ok(new { c.DlrCtrNo, c.HTCSignStatus, c.DlrCtrStatus });
        }).RequireAuthorization();


        // ===== 🔴 #207 HUỶ HĐ ĐẠI LÝ — `DMS40_CT_DealerContract_DlrCancel_New20190404` (DMS40/0.34.Contract.cs:5246) =====
        // BƯỚC 3B: md5 CẢ FILE `e2f3680f` KHỚP 2 máy.
        //
        // 🔴 GUARD BA TRỤC của nguồn — port cũ chỉ chặn hai giá trị của MỘT trục nên LỎNG hơn hẳn:
        //     `DlrSignStatus`  phải = `DlrSignStatus.Approved` ("A")   — đại lý đã ký duyệt
        //     `HTCSignStatus`  phải = `HTCSignStatus.Pending` ("P")    — HTC CHƯA ký
        //     `DlrCtrStatus`   phải = `DlrCtrStatus.NotSign` ("NS")    — hợp đồng chưa ký
        //   (`TConst.DlrCtrStatus`: NS chưa ký · S đã ký · AJ điều chỉnh · C huỷ — Const.Main.DMS40.cs:147.)
        //   ⇒ Chỉ huỷ được đúng MỘT trạng thái: đại lý đã ký nhưng HTC chưa ký.
        //
        // Nguồn ghi trên HEADER: `CancelDTime`/`CancelBy`, **và cùng giá trị đó** vào `LogLUDateTime`/`LogLUBy`
        //   lẫn `LUDTime`/`LUBy` (ba cặp một giá trị), kèm `DlrSignStatus`, `DlrCtrStatus`, `Remark`.
        // 🔴 CASCADE: bảng `DMS40_CT_DealerContractDetail` — `DlrCtrStatusDtl = f.DlrSignStatus` + `LogLU*`.
        //   Port cũ chỉ đổi header ⇒ dòng chi tiết đứng nguyên (cùng lớp lỗi #193/#194).
        app.MapPost("/api/dmsdealercontracts/{no}/cancel", async (string no, DmsCtrCancelDto? dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            no = no.Trim();
            var c = await db.DmsDealerContracts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DlrCtrNo == no);
            if (c is null) return Results.NotFound(new { no });

            if ((c.DlrSignStatus ?? "") != "A")
                return Results.BadRequest(new { error = $"Đại lý chưa ký duyệt (DlrSignStatus = '{c.DlrSignStatus}') — không huỷ được." });
            if ((c.HTCSignStatus ?? "") != "P")
                return Results.BadRequest(new { error = $"HTC đã xử lý chữ ký (HTCSignStatus = '{c.HTCSignStatus}') — không huỷ được." });
            if ((c.DlrCtrStatus ?? "") != "NS")
                return Results.BadRequest(new { error = $"Hợp đồng đang '{c.DlrCtrStatus}' — chỉ huỷ khi chưa ký (NS)." });

            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var now = DateTime.Now;
            c.DlrSignStatus = "C"; c.DlrCtrStatus = "C";
            c.CancelDTime = now; c.CancelBy = who;
            c.LogLUDateTime = now; c.LogLUBy = who;      // nguồn: LogLU* nhận đúng CancelDTime/CancelBy
            c.LUDTime = now; c.LUBy = who;               // nguồn: LUDTime/LUBy cũng nhận CÙNG giá trị
            if (!string.IsNullOrWhiteSpace(dto?.Remark)) c.Remark = dto!.Remark!.Trim();

            var dtls = await db.DmsDealerContractDtls.Where(x => x.OrgId == t.OrgId && x.DlrCtrNo == no).ToListAsync();
            foreach (var d in dtls) { d.DlrCtrStatusDtl = "C"; d.LogLUDateTime = now; d.LogLUBy = who; }

            await db.SaveChangesAsync();
            return Results.Ok(new { c.DlrCtrNo, c.DlrSignStatus, status = c.DlrCtrStatus, c.CancelDTime, c.CancelBy,
                                    cancelledDetailRows = dtls.Count });
        }).RequireAuthorization();


        // Biên bản hủy hợp đồng đại lý (FrmDMS40_DlrCtr_CancelMinutes) — tạo BB hủy + set HĐ Cancelled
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
                m.LogLUDateTime, m.LogLUBy   // #Round126 §12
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
            // 🔴 Port cũ huỷ hợp đồng NGAY khi tạo biên bản — SAI. Nguồn (`_Save_New20181115`) chỉ tạo biên bản
            //    ở trạng thái "NS" với hai trục ký đang chờ ("P"); hợp đồng chỉ bị huỷ khi **HTC duyệt cấp 2**.
            await db.SaveChangesAsync();
            return Results.Ok(new { m.CancelMinutesNo, m.DlrCtrNo, m.DealerCode, m.FileName, m.FilePath, status = m.CancelMinutesStatus, m.DlrSignCcMnStatus, m.HTCSignCcMnStatus, m.CreateDTime, m.CreateBy, m.LogLUDateTime, m.LogLUBy, message = "Tạo biên bản hủy hợp đồng thành công!" });
        }).RequireAuthorization();


        // 🔴 QUY TRÌNH KÝ BIÊN BẢN HUỶ HĐ — `DMS40_DlrCtr_CancelMinutes_*` (0.34.Contract.cs:6767-9000).
        // Bốn hành động, mỗi hành động guard **đồng thời hai trục ký**:
        //   · `_DlrApprove` (7556): Dlr="P" ⇒ Dlr="A"
        //   · `_DlrCancel`  (7872): Dlr="A", HTC="P" ⇒ Dlr="C" **và** biên bản "C"
        //   · `_HTCAppr1`   (8098): Dlr="A", HTC="P" ⇒ HTC="A1"
        //   · `_HTCAppr2`   (8328): Dlr="A", HTC="A1" ⇒ HTC="A", biên bản **"S"**,
        //        **và huỷ luôn HỢP ĐỒNG** (`DMS40_CT_DealerContract.DlrCtrStatus = "C"`) — hiệu ứng LAN SANG BẢNG KHÁC
        //   · `_Reject`     (8779): Dlr="A" ⇒ HTC="R" **và** biên bản "C"
        // ===== #183 SỬA biên bản huỷ HĐ đại lý — `DMS40_DlrCtr_CancelMinutes_Update_New20181115` =====
        // Nguồn: `TERP.BizHTC/DMS40/0.34.Contract.cs:7378` (csproj 125).
        // BƯỚC 3B: md5 CẢ FILE `e2f3680f` KHỚP 2 máy. TWIN: lệnh có ở CẢ HAI bit, cùng bản `_New20181115`.
        // Đã liệt kê ranh giới hàm trước khi đọc: vùng 7378–8700 chứa đúng 5 hàm của cụm.
        //
        // 🔴 Lệnh cuối còn thiếu của cụm `DMS40_DlrCtr_CancelMinutes` (nguồn 7 lệnh; MiniHTC đã có
        //    dlr-approve / dlr-cancel / htc-appr1 / htc-appr2 / reject + POST tạo).
        //
        // 🔴 MÔ-TIP "CẬP NHẬT CÓ CHỌN CỘT" (field-mask) — lần đầu gặp trong hệ:
        //    nguồn nhận tham số `objFt_Cols_Upd` là **chuỗi liệt kê cột được phép sửa**, rồi
        //    `bUpd_FilePath = strFt_Cols_Upd.Contains("DMS40_DlrCtr_CancelMinutes.FilePath".ToUpper())`.
        //    Chỉ cột nào **được liệt kê** mới vào `alColumnEffective` và mới được ghi.
        //    ⇒ Không phải "sửa hết những gì client gửi": client phải **khai báo trước** cột định sửa.
        //    Hiện nguồn chỉ hỗ trợ đúng MỘT cột: `FilePath`.
        //
        // 🔴 GUARD PHỤ THEO CỘT: `DlrSignCcMnStatus = Approved` **chỉ kiểm KHI có sửa `FilePath`**
        //    (nằm trong `if (bUpd_FilePath)`), không phải guard chung của lệnh. Nếu mask rỗng thì lệnh
        //    chỉ đụng `LogLUDateTime`/`LogLUBy` và không cần đại lý đã ký.
        app.MapPost("/api/dmscancelminutes/{no}/update", async (string no, CancelMinutesUpdateDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            no = no.Trim();
            var m = await db.DmsCancelMinutesSet.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.CancelMinutesNo == no);
            if (m is null) return Results.NotFound(new { error = "CommonAppData_DlrCtrCancelMinutesNotFound", no });

            // `strFt_Cols_Upd` — mask cột, so khớp KHÔNG phân biệt hoa thường đúng như nguồn (`.ToUpper()`).
            var mask = (dto.FtColsUpd ?? "").ToUpperInvariant();
            var updFilePath = mask.Contains("DMS40_DLRCTR_CANCELMINUTES.FILEPATH");

            if (updFilePath && m.DlrSignCcMnStatus != "A")
                return Results.BadRequest(new { error = "DMS40_DlrCtr_CancelMinutes_ApproveDL_InvalidStatus", status = m.DlrSignCcMnStatus });

            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var now = DateTime.Now;
            if (updFilePath) m.FilePath = (dto.FilePath ?? "").Trim();
            // Hai cột nhật ký LUÔN được ghi, kể cả khi mask rỗng.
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

            // Bốn hành động còn lại đều yêu cầu đại lý đã duyệt ("A").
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
                // 🔴 Chỉ ở BƯỚC NÀY hợp đồng mới thực sự bị huỷ.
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


        // Hủy NH phát hành bảo lãnh MD (FrmDMS40_DlrCtr_CancelBankMD)
        // ===== #182 HOÀN TẤT / TỪ CHỐI biên bản huỷ ngân hàng bảo lãnh MD — cụm `DMS40_DlrCtr_CancelBankMD_*` =====
        // Nguồn: `TERP.BizHTC/DMS40/0.34.Contract.cs` (csproj 125) — `_Reject_New20181115` (10152),
        //   `_Finish_New20181115` (10372), `_FinishAndSendMail_New20181115` (10627).
        // BƯỚC 3B: md5 CẢ FILE `e2f3680f` KHỚP 2 máy (đã đo ở #165, đo lại vẫn khớp).
        // TWIN: cả ba lệnh có ở **CẢ HAI** bit, cùng bản `_New20181115`.
        //
        // 🔴 Cách tìm ra: lập **BẢNG ACTION THẬT** (luật `C0-ducentesimusquinquagesimusquintus` rút ra sau sự cố
        //    port trùng #180/#181) — quét 55 endpoint gói nhiều lệnh trong MỘT route. Đối chiếu bề mặt WS thì cụm
        //    `DMS40_DlrCtr_CancelBankMD` có **4 lệnh ghi** mà MiniHTC mới có GET + POST(tạo) ⇒ thiếu cả 3 lệnh dưới.
        //
        // Trạng thái theo `TConst.CancelBankMDStatus` ("N"/"P"/"C"/"A"/"A1"/"A2"/"F"):
        //   · `_Reject` : guard **"A"** → **"R"**, ghi `RejectDTime`/`RejectBy`/`RemarkDlr`
        //   · `_Finish` : guard **"A"** → **"F"**, ghi `FinishDTime`/`FinishBy`/`RemarkDlr`
        //                 **VÀ side-effect lên `DMS40_CT_DealerContract`**: `BankCodeMD = f.BankCodeMD_Upd`
        //                 với `BankCodeMD_Upd = DBNull.Value` ⇒ **XOÁ ngân hàng bảo lãnh MD khỏi hợp đồng**.
        //                 Đây mới là mục đích thật của "hoàn tất biên bản huỷ NH bảo lãnh".
        //   · `_FinishAndSendMail` = `_Finish` + xếp lô gửi mail ⇒ port bằng cờ `sendMail` (mail **ghi nợ**).
        //
        // ===== #5826 DUYỆT/HUỶ biên bản huỷ NH bảo lãnh MD — PHÍA NGÂN HÀNG (`FrmMngBankDMS40_DlrCtr_CancelBankMD`) =====
        // Trace: menu sống `FrmBankMain.cs:337` → `btnApprove_Click`/`btnCancel_Click` →
        //   `dms40_DlrCtr_CancelBankMDService.DMS40_DlrCtr_CancelBankMD_Approve`/`_Cancel` → WS
        //   `TERP.WSBank/App_Code/WSBank.cs:1510`/`:1570` (CHỈ một bản, không có overload `_NewYYYYMMDD`) → biz
        //   `0.34.Contract.cs:9718`/`:9935` — CẢ HAI cùng guard `CancelBankMDStatus.Pending` ("P") rồi rẽ nhánh
        //   LOẠI TRỪ: `_Approve` → "A" (ghi `ApproveDateTime`/`ApproveBy`), `_Cancel` → "C" (ghi `CancelDTime`/
        //   `CancelBy`) — CẢ HAI đều ghi thêm `RemarkBank` (CỘT RIÊNG, khác `Remark` lúc tạo và `RemarkDlr` của
        //   `_Finish`/`_Reject` — BA cột ghi chú độc lập của BA vai: đại lý tạo / ngân hàng duyệt-huỷ / đại lý
        //   xác nhận hoàn tất-từ chối).
        // 🔴 PHÁT HIỆN QUAN TRỌNG: thiếu đúng bước NÀY (P→A) khiến route `_Finish`/`_Reject` (#182, đã port trước
        //   đó, guard đòi status="A") KHÔNG BAO GIỜ CHẠY ĐƯỢC qua API — vì không có đường nào đưa biên bản từ "P"
        //   lên "A". #182 tự ghi "thiếu cả 3 lệnh" nhưng thực ra CHỈ đóng 2/3 (Reject+Finish gộp 1 route) — lệnh
        //   thứ 3 còn thiếu (Approve/Cancel, 2 action cùng 1 tầng P→{A|C}) chính là cặp này.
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
                // `_Approve`/`_Cancel` cùng guard: `DMS40_DlrCtr_CancelBankMD_CheckDB(..., CancelBankMDStatus.Pending)`.
                if (m.CancelBankMDStatus != "P")
                    return Results.BadRequest(new { error = $"Biên bản đang ở '{m.CancelBankMDStatus}' — chỉ duyệt/huỷ khi đang chờ (P)." });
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

            // Cả hai lệnh cùng guard: `DMS40_DlrCtr_CancelBankMD_CheckDB(..., CancelBankMDStatus.Approved)`.
            if (m.CancelBankMDStatus != "A")
                return Results.BadRequest(new { error = $"Biên bản đang ở '{m.CancelBankMDStatus}' — chỉ hoàn tất/từ chối khi đã duyệt (A)." });

            m.RemarkDlr = dto?.RemarkDlr;
            m.LogLUDateTime = now; m.LogLUBy = who;
            m.LUDTime = now; m.LUBy = who;      // nguồn ghi CẢ hai cặp: LogLU* (nhật ký) và LU* (sửa lần cuối)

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
                // 🔴 SIDE-EFFECT: hoàn tất biên bản huỷ ⇒ **gỡ ngân hàng bảo lãnh MD khỏi hợp đồng đại lý**
                //    (`t.BankCodeMD = f.BankCodeMD_Upd`, mà `BankCodeMD_Upd = DBNull.Value`).
                if (!string.IsNullOrWhiteSpace(m.DlrCtrNo))
                {
                    var ctr = await db.DmsDealerContracts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DlrCtrNo == m.DlrCtrNo);
                    if (ctr is null) return Results.BadRequest(new { error = $"Không tìm thấy hợp đồng đại lý {m.DlrCtrNo}.", dlrCtrNo = m.DlrCtrNo });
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
                mailQueued = (action == "finish" && dto?.SendMail == true) ? "NỢ: chưa nối tầng gửi mail thật (_FinishAndSendMail)" : null });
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
            if (string.IsNullOrWhiteSpace(dto.DlrCtrNo)) return Results.BadRequest(new { error = "Cần số hợp đồng." });
            var dlr = dto.DlrCtrNo.Trim();
            var c = await db.DmsDealerContracts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DlrCtrNo == dlr);
            if (c is null) return Results.BadRequest(new { error = $"Không tìm thấy HĐ {dlr}." });
            var seq = await db.DmsCancelBankMDs.CountAsync(m => m.OrgId == t.OrgId && m.DlrCtrNo == dlr) + 1;
            var no = dlr + "." + seq;
            var m = new DmsCancelBankMD { OrgId = t.OrgId, CancelBankMDNo = no, DlrCtrNo = dlr, BankCodeMD = dto.BankCodeMD, Remark = dto.Remark, FlagIsDelete = dto.FlagIsDelete == "1" ? "1" : "0" };
            db.DmsCancelBankMDs.Add(m);
            c.BankCodeMD = null;   // cho phép chọn lại NH khác (khớp btnCancelBankMD gốc)
            await db.SaveChangesAsync();
            return Results.Ok(new { m.CancelBankMDNo, m.DlrCtrNo, message = "Tạo hủy ngân hàng phát hành bảo lãnh thành công!" });
        }).RequireAuthorization();


        // ===== Công văn bảo lãnh/claim (GrtClaim — port 1:1 FrmNewGrtClaim/FrmMngGrtClaim, 2010.HTC/Sales/GrtClaim) =====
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
                r.Remark, r.BankAccountNo, r.NumberOfGuaranteeExt,   // #Round 110 §12
                cars = db.GrtClaimDetails.Count(c => c.OrgId == t.OrgId && c.GrtClaimId == r.Id),
                total = db.GrtClaimDetails.Where(c => c.OrgId == t.OrgId && c.GrtClaimId == r.Id).Sum(c => (decimal?)c.UnitPrice) ?? 0
            }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapPost("/api/grtclaims", async (GrtClaimDto dto, AppDbContext db, ITenantContext t) =>
        {
            if (string.IsNullOrWhiteSpace(dto.DealerCode)) return Results.BadRequest(new { error = "Cần mã đại lý." });
            if (string.IsNullOrWhiteSpace(dto.FlagisHTC)) return Results.BadRequest(new { error = "Chưa chọn phép nhận!" });
            var cars = (dto.Cars ?? new()).Where(c => !string.IsNullOrWhiteSpace(c.VIN)).ToList();
            if (cars.Count == 0) return Results.BadRequest(new { error = "Chưa có chi tiết xe để tạo công văn." });
            var dupe = cars.GroupBy(c => c.VIN.Trim().ToUpperInvariant()).FirstOrDefault(g => g.Count() > 1);
            if (dupe != null) return Results.BadRequest(new { error = $"VIN {dupe.Key} bị trùng!" });
            var no = "GRT" + DateTime.Now.ToString("yyMMddHHmmss");
            // 🔴 Guard nguồn (`Pmt_GrtClaimCreate_Multi_New20190312`, Biz.HTC.WH.My.cs:5415-5420):
            //    VIN đã nằm trong một công văn khác với `VinSignStatus not in ('C')` thì **KHÔNG thêm được**.
            foreach (var vinChk in cars.Select(x => x.VIN.Trim().ToUpperInvariant()).Distinct())
            {
                var dup = await db.GrtClaimDetails.Where(x => x.OrgId == t.OrgId && x.VIN == vinChk && x.VinSignStatus != "C")
                    .Join(db.GrtClaims.Where(h => h.OrgId == t.OrgId), dt => dt.GrtClaimId, h => h.Id, (dt, h) => h.GrtClaimNo)
                    .FirstOrDefaultAsync();
                if (dup != null) return Results.BadRequest(new { error = $"VIN {vinChk} đã nằm trong công văn {dup} (chưa huỷ)." });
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
                r.RejectDate, r.RejectBy, r.RejectRemark, r.LogLUDateTime, r.LogLUBy,   // #1367 §12
                r.Remark, r.BankAccountNo, r.NumberOfGuaranteeExt,   // #Round 110 §12
                count = cars.Count, cars, total = cars.Sum(x => x.UnitPrice),
                signed = cars.Count(x => x.VinSignStatus == "A"), cancelled = cars.Count(x => x.VinSignStatus == "C") });
        }).RequireAuthorization();


        // 🔴 KÝ / HUỶ theo TỪNG VIN — trục thật của cụm là `Pmt_GrtClaimDetail.VinSignStatus`
        // ("P" chưa ký → "A" đã ký, hoặc "C" huỷ). Header `Pmt_GrtClaim` KHÔNG có cột trạng thái,
        // nên endpoint `issue`/`cancel` ở cấp công văn của port cũ là **bịa** — đã thay bằng thao tác theo dòng.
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
                if (d.VinSignStatus != "P") return Results.BadRequest(new { error = $"VIN {vin} đang ở '{d.VinSignStatus}' — chỉ ký khi chưa ký (P)." });
                d.VinSignStatus = "A";
            }
            else
            {
                if (d.VinSignStatus == "C") return Results.BadRequest(new { error = $"VIN {vin} đã huỷ." });
                d.VinSignStatus = "C";
            }
            await db.SaveChangesAsync();
            return Results.Ok(new { r.GrtClaimNo, d.VIN, d.VinSignStatus });
        }).RequireAuthorization();


        // 🔴 XOÁ cả công văn — `GrtClaimDelete_New20181115` (BizHTC.Payment.cs:3180): nguồn xoá thẳng
        // `Pmt_GrtClaimDetail` rồi `Pmt_GrtClaim`, RBAC `myCommon_CheckHTCDirect`; **không có trạng thái huỷ ở header**.
        // ===== #172 KÝ / HUỶ / XOÁ / TỪ CHỐI công văn bảo lãnh — cụm `Pmt_GrtClaim_*` =====
        // Nguồn: `TERP.BizHTC/DataWH/Biz.HTC.WH.My.cs` (csproj 273). BƯỚC 3B: md5 cả file `7ef389d0` KHỚP 2 máy.
        //   `_Approve` (5981) · `_DelMulti` (6322) · `_CancelMulti` (6549) · `_RejectGrtClaim` (7745).
        // TWIN: bốn lệnh này có ở CẢ hai bit; riêng `_ApproveAndSignAndSendMail_New20190531` và toàn bộ cụm
        //   `Pmt_GrtClaimExt_*` (5 lệnh) **CHỈ có ở WS 64-bit** — ghi nợ.
        //
        // 🔴 SỬA MỘT KẾT LUẬN SAI của lượt trước. Port cũ ghi trong `GrtClaim.Status`:
        //    *"Nguồn KHÔNG có cột trạng thái cho HEADER … `grep GrtClaimStatus` = 0 hit ⇒ Draft/Issued/Cancelled
        //    là trạng thái BỊA … Trục trạng thái THẬT nằm ở DÒNG (`VinSignStatus`)."*
        //    Nửa sau đúng, **nửa đầu sai**: cột trạng thái header có thật, chỉ **không tên `GrtClaimStatus`** mà là
        //    **`SignStatus`** (`TConst.SignStatus`: **"P" chưa ký · "A" đã ký · "C" huỷ**). Bốn hàm dưới đây đều
        //    guard/ghi chính cột đó — grep sai TÊN nên kết luận sai SỰ TỒN TẠI.
        //
        // Bảng trạng thái header thật:
        //   `_Approve`     : guard "P" → "A"  (+ `SignDate`, `FileSigned`; và ký TẤT CẢ dòng `VinSignStatus = "A"`)
        //   `_DelMulti`    : guard "P" → xoá  (chỉ xoá được công văn CHƯA ký)
        //   `_CancelMulti` : guard "A" → "C"  (+ `CancelDate`/`CancelBy`) — chỉ huỷ được công văn ĐÃ ký
        //   `_RejectGrtClaim`: guard "C"      — chỉ GỬI MAIL từ chối cho công văn ĐÃ HUỶ; không đổi trạng thái
        // ⇒ luồng thật: ký (P→A) → huỷ (A→C) → gửi mail từ chối (C). Cả bốn đều `myCommon_CheckHTCDirect` (nợ RBAC fleet).
        app.MapPost("/api/grtclaims/{no}/approve", async (string no, GrtClaimApproveDto? dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            no = no.Trim().ToUpperInvariant();
            var r = await db.GrtClaims.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.GrtClaimNo == no);
            if (r is null) return Results.NotFound(new { no });
            if (r.SignStatus != "P")
                return Results.BadRequest(new { error = $"Công văn đang ở '{r.SignStatus}' — chỉ ký khi chưa ký (P)." });
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var now = DateTime.Now;

            var lines = await db.GrtClaimDetails.Where(x => x.OrgId == t.OrgId && x.GrtClaimId == r.Id).ToListAsync();
            if (lines.Count == 0) return Results.BadRequest(new { error = "Công văn không có dòng VIN nào." });
            // Nguồn ký TOÀN BỘ dòng trong một lượt: `drScan["VinSignStatus"] = TConst.SignStatus.Signed`.
            foreach (var l in lines) { l.VinSignStatus = "A"; l.LogLUDateTime = now; l.LogLUBy = who; }

            r.SignStatus = "A"; r.SignDate = now; r.SignBy = who;
            r.FileSigned = dto?.FileSigned;     // nguồn ghi đường dẫn file đã ký cùng lượt
            r.LogLUDateTime = now; r.LogLUBy = who;
            await db.SaveChangesAsync();
            return Results.Ok(new { r.GrtClaimNo, r.SignStatus, r.SignDate, r.SignBy, r.FileSigned, signedLines = lines.Count });
        }).RequireAuthorization();


        // 🔴 `_CancelMulti` (6549) và `_DelMulti` (6322) đều nhận NHIỀU công văn một lượt (bảng đầu vào),
        //    và **guard trạng thái NGƯỢC NHAU**: huỷ đòi "A" (đã ký), xoá đòi "P" (chưa ký).
        app.MapPost("/api/grtclaims/{action}-multi", async (string action, GrtClaimMultiDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            if (action is not ("cancel" or "del")) return Results.NotFound();
            var nos = (dto.GrtClaimNos ?? new()).Select(x => (x ?? "").Trim().ToUpperInvariant()).Where(x => x.Length > 0).Distinct().ToList();
            if (nos.Count == 0) return Results.BadRequest(new { error = "Chưa chọn công văn nào." });
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var now = DateTime.Now;
            var wanted = action == "cancel" ? "A" : "P";
            int done = 0, delLines = 0;
            foreach (var n in nos)
            {
                var r = await db.GrtClaims.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.GrtClaimNo == n);
                if (r is null) return Results.BadRequest(new { error = $"Công văn {n} không tồn tại.", grtClaimNo = n });
                if (r.SignStatus != wanted)
                    return Results.BadRequest(new { error = $"Công văn {n} đang ở '{r.SignStatus}' — {(action == "cancel" ? "chỉ huỷ được công văn ĐÃ ký (A)" : "chỉ xoá được công văn CHƯA ký (P)")}.", grtClaimNo = n });
                var lines = await db.GrtClaimDetails.Where(x => x.OrgId == t.OrgId && x.GrtClaimId == r.Id).ToListAsync();
                if (action == "cancel")
                {
                    r.SignStatus = "C"; r.CancelDate = now; r.CancelBy = who;
                    r.LogLUDateTime = now; r.LogLUBy = who;
                    // Nguồn dựng luôn bảng dòng để đồng bộ `VinSignStatus` theo header.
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


        // 🔴 `_RejectGrtClaim` (7745): guard header **`SignStatus = "C"` ở CẢ HAI lần `Pmt_GrtClaim_CheckDB`**
        //    ⇒ đây KHÔNG phải bước đổi trạng thái, mà là bước **gửi mail từ chối cho công văn ĐÃ HUỶ**
        //    (`DMS40_Email_BatchSendEmail_Build_SendRejectX` → `_SaveX` → xếp lô gửi).
        // ⚠️ NỢ: MiniHTC chưa nối tầng gửi mail thật ⇒ chỉ ghi mốc từ chối và trả về cảnh báo, KHÔNG bịa lô mail.
        app.MapPost("/api/grtclaims/{no}/reject", async (string no, GrtClaimRejectDto? dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            no = no.Trim().ToUpperInvariant();
            var r = await db.GrtClaims.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.GrtClaimNo == no);
            if (r is null) return Results.NotFound(new { no });
            if (r.SignStatus != "C")
                return Results.BadRequest(new { error = $"Công văn đang ở '{r.SignStatus}' — chỉ gửi thông báo từ chối cho công văn ĐÃ HUỶ (C)." });
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            r.RejectDate = DateTime.Now; r.RejectBy = who; r.RejectRemark = dto?.Remark;
            r.LogLUDateTime = DateTime.Now; r.LogLUBy = who;
            await db.SaveChangesAsync();
            return Results.Ok(new { r.GrtClaimNo, r.SignStatus, r.RejectDate, r.RejectBy, r.RejectRemark,
                mailQueued = "NỢ: chưa nối tầng gửi mail thật (DMS40_Email_BatchSendEmail)" });
        }).RequireAuthorization();


        app.MapDelete("/api/grtclaims/{no}", async (string no, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim().ToUpperInvariant();
            var r = await db.GrtClaims.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.GrtClaimNo == no);
            if (r is null) return Results.NotFound(new { no });
            // #172: nguon `_DelMulti` guard `SignStatus = "P"` — chi xoa duoc cong van CHUA ky.
            if (r.SignStatus != "P")
                return Results.BadRequest(new { error = $"Cong van dang o '{r.SignStatus}' — chi xoa duoc khi chua ky (P)." });
            var lines = await db.GrtClaimDetails.Where(x => x.OrgId == t.OrgId && x.GrtClaimId == r.Id).ToListAsync();
            db.GrtClaimDetails.RemoveRange(lines);
            db.GrtClaims.Remove(r);
            await db.SaveChangesAsync();
            return Results.Ok(new { no, linesDeleted = lines.Count });
        }).RequireAuthorization();


        // ===== Yêu cầu đóng thùng (CBReq — port 1:1 FrmNewCBReq, 2010.HTC/Sales/Purchase) =====
        // ===== #B63 HOP NHAT SONG TRUNG `CBReq`/`StoCBReq` (ca thu 7) =====
        // `CBReq`+`CBReqDetail` va `StoCBReq`+`StoCBReqDtl` cung anh xa `Sto_CBReq`/`Sto_CBReqDetail`,
        // cung khoa nghiep vu `CBReqNo`. Truoc luot nay: luong TAO dung `/api/stocbreqs` ghi vao
        // `StoCBReq*`, con luong DUYET `/api/cbreqs/{no}/{action}` (#179) doc `CBReq*`
        // => YEU CAU TAO RA KHONG DUYET DUOC, va nguoc lai. Bao cao/tim kiem (#B53) cung chia hai nua.
        // Nay MOI SITE tro chung ve `StoCBReq*` (chon vi ten khop bang nguon `Sto_CBReq` va co du cot
        // `CreatedDate`/`CBReqStatus`/`ApprovedBy`/`CreatedBy`). Da chuyen 4 cot cua `CBReqDetail` sang
        // `StoCBReqDtl`: StorageCodeFrom / StorageCodeTo / TypeCB / Remark (du 4 noi §12).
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
                r.CBReqNo, r.CBReqStatus, r.CreatedDate, r.ApprovedAt, r.ApprovedDate, r.ApprovedBy, r.Remark, r.CreatedBy, r.LogLUDateTime, r.LogLUBy,   // #Round126 §12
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
            return Results.Ok(new { r.CBReqNo, r.CBReqStatus, r.CreatedDate, r.ApprovedAt, r.ApprovedDate, r.ApprovedBy, r.Remark, r.CreatedBy, r.LogLUDateTime, r.LogLUBy, count = cars.Count, cars });   // #Round126 §12
        }).RequireAuthorization();


        app.MapPost("/api/cbreqs/{no}/{action}", async (string no, string action, CbReqActionDto? dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            // ===== #179 DUYỆT / BỎ DUYỆT yêu cầu đóng thùng — `Sto_CBReqApprove_New20181119` =====
            // Nguồn: `TERP.BizHTC/DataWH/Biz.HTC.WH.cs:115992` (csproj 272).
            // BƯỚC 3B: hàm bắt đầu **KHÁC DÒNG** (laptop 115992 / máy 150 115997) — căn theo MỐC HÀM (luật #156),
            //   vùng 269 dòng md5 `d14ee3b4` KHỚP. TWIN: WS 32-bit và 64-bit gọi CÙNG bản.
            //
            // 🔴 Ba sai của port cũ:
            //   1. **Từ vựng trạng thái TỰ ĐẶT**: port cũ dùng `"Confirmed"`/`"Cancelled"`. Nguồn dùng
            //      `TConst.Stage`: `objCBReqStatusNew = bApprove ? Stage.Approved **"A"** : Stage.Rejected **"R"**`,
            //      và dòng chi tiết nhận `'A'` / `'R'` (`CBReqDtlStatus`). Không có mã "Confirmed"/"Cancelled" nào.
            //   2. Thiếu hẳn `Remark` — nguồn nhận `strRemark` và **ghi vào header ở CẢ HAI ngả**.
            //   3. 🔴 Thiếu guard riêng của ngả bỏ duyệt (`Sto_CBReqApprove_ExistSto_RearrangeCB`),
            //      nguồn ghi rõ trong comment: *"Chỉ Hủy YCĐT A khi chưa có lệnh ĐT A"* —
            //      nếu đã tồn tại **lệnh điều chuyển đóng thùng** (`Sto_RearrangeCBDetail`) còn sống
            //      (`RearCBDtlStatus not in ('R','C')`) cho cùng VIN thì **KHÔNG được bỏ duyệt**.
            // Guard vào: nguồn `CheckDB(..., TConst.Stage.Pending)` — cả hai ngả đều vào từ "P".
            if (action is not ("approve" or "unapprove")) return Results.BadRequest(new { error = "action = approve|unapprove" });
            no = no.Trim().ToUpperInvariant();
            var r = await db.StoCBReqs.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.CBReqNo == no);
            if (r is null) return Results.NotFound(new { error = "CommonAppData_CBReqNoNotFound", no });
            var bApprove = action == "approve";
            // Nguồn Biz.HTC.WH.cs:112918-112936 & FrmNewCBReq.cs:560: duyệt vào từ "P", hủy/từ chối cho phép cả "P" và "A" (nếu chưa có lệnh ĐT còn sống)
            if (bApprove ? r.CBReqStatus != "P" : (r.CBReqStatus != "P" && r.CBReqStatus != "A"))
                return Results.BadRequest(new { error = "CommonAppData_CBReqStatusNotMatched", status = r.CBReqStatus });

            var lines = await db.StoCBReqDtls.Where(x => x.OrgId == t.OrgId && x.StoCBReqId == r.Id).ToListAsync();

            if (!bApprove)
            {
                // `Sto_CBReqApprove_ExistSto_RearrangeCB`: đã có lệnh đóng thùng còn sống thì không huỷ được.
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
            r.Remark = dto?.Remark;                 // nguồn ghi Remark ở CẢ HAI ngả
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


        // ===== Sắp xếp/chuyển kho (StorageRearrange/SC — port 1:1 FrmNewSC, 2010.HTC/Sales/Purchase) =====
        app.MapGet("/api/storagerearranges", async (AppDbContext db, ITenantContext t, string? status) =>
        {
            var q = db.StorageRearranges.Where(r => r.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(status)) q = q.Where(r => r.Status == status);
            var items = await q.OrderByDescending(r => r.Id).Take(500).Select(r => new
            {
                r.SCNo, r.Status, r.CreatedAt, r.Approved1At, r.ConfirmedAt,
                r.ApprovedBy1, r.Approved2At, r.ApprovedBy2, r.Remark,   // #1232 §12
                r.CreatedBy, r.CreatedDate, r.LogLUDateTime, r.LogLUBy,   // #Round121 & #Round128 §12
                cars = db.StorageRearrangeDetails.Count(c => c.OrgId == t.OrgId && c.StorageRearrangeId == r.Id)
            }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapPost("/api/storagerearranges", async (StorageRearrangeDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var cars = (dto.Cars ?? new()).Where(c => !string.IsNullOrWhiteSpace(c.VIN)).ToList();
            if (cars.Count == 0) return Results.BadRequest(new { error = "Cần ít nhất 1 VIN.", code = "StorageStorageRearrangeCreate_TableDetailBeBlank" });
            if (cars.Any(c => string.IsNullOrWhiteSpace(c.StorageCodeTo))) return Results.BadRequest(new { error = "Mã kho đến không được để trống.", code = "StorageStorageRearrangeCreate_InvalidStorageCodeTo" });
            var dupe = cars.GroupBy(c => c.VIN.Trim().ToUpperInvariant()).FirstOrDefault(g => g.Count() > 1);
            if (dupe != null) return Results.BadRequest(new { error = $"VIN {dupe.Key} bị trùng!", code = "StorageStorageRearrangeCreate_DuplicateKeyDetail" });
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
            if (r is null) return Results.NotFound(new { no, error = "Không tìm thấy phiếu chuyển kho.", code = "CommonAppData_StorageStorageRearrangeNotFound" });
            var cars = await db.StorageRearrangeDetails.Where(c => c.OrgId == t.OrgId && c.StorageRearrangeId == r.Id)
                .Select(c => new { c.VIN, c.StorageCodeFrom, c.StorageCodeTo, c.Remark, c.RearrangeDtlStatus, c.ExpectedStartDate, c.ExpectedEndDate,
                    c.RearrangeOutDate, c.RearrangeEndDate, c.ConfirmDate, c.ConfirmBy,
                    c.CreatedDate, c.CreatedBy,   // #Round128 §12
                    c.LogLUDateTime, c.LogLUBy }).ToListAsync();   // #Round121 §12
            return Results.Ok(new { r.SCNo, r.Status, r.CreatedAt, r.Approved1At, r.ConfirmedAt, r.ApprovedBy1, r.Approved2At, r.ApprovedBy2, r.Remark,
                r.CreatedBy, r.CreatedDate, r.LogLUDateTime, r.LogLUBy,   // #Round121 & #Round128 §12
                count = cars.Count, cars });   // #1384 §12
        }).RequireAuthorization();


        // action: confirm|cancel (1 bước, giữ nguyên) hoặc approve1|approve2 (2 cấp, khớp FrmMngSC: Draft→Approved1→Confirmed).
        // 🔴 DUYỆT 2 CẤP — `StorageStorageRearrangeApprove1/Approve2_New20181119` (Biz.HTC.WH.cs:68013 / 68245).
        // ⚠️ Nguồn KHÔNG có "xác nhận"/"huỷ" phiếu chuyển kho: port cũ tự thêm `confirm`/`cancel` — đã bỏ.
        // ⚠️ Cờ NGHỊCH ĐẢO như cụm bảo hiểm: `strFlagUnapprove == Flag.Inactive("0")` mới là **DUYỆT**.
        // Bất đối xứng giữa hai cấp (đúng nguồn, không sắp lại):
        //   · cấp 1 không duyệt ⇒ **"R" (từ chối)** · cấp 2 không duyệt ⇒ **về "P" (bỏ duyệt)**.
        // Mỗi cấp lan trạng thái xuống MỌI dòng: 'A1'/'R' ở cấp 1, 'A2'/'P' ở cấp 2.
        app.MapPost("/api/storagerearranges/{no}/{action}", async (string no, string action, ScApproveDto? dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            if (action is not ("approve1" or "approve2")) return Results.BadRequest(new { error = "action = approve1|approve2" });
            no = no.Trim().ToUpperInvariant();
            var r = await db.StorageRearranges.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.SCNo == no);
            if (r is null) return Results.NotFound(new { no, error = "Không tìm thấy phiếu chuyển kho.", code = "CommonAppData_StorageStorageRearrangeNotFound" });
            var ok = dto?.Approve ?? true;
            var now = DateTime.Now;
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var lines = await db.StorageRearrangeDetails.Where(x => x.OrgId == t.OrgId && x.StorageRearrangeId == r.Id).ToListAsync();
            string dtl;
            if (action == "approve1")
            {
                if (r.Status != "P") return Results.BadRequest(new { error = "Chỉ duyệt cấp 1 phiếu đang chờ duyệt (P).", code = "CommonAppData_StorageStorageRearrangeStatusNotMatched" });
                r.Status = ok ? "A1" : "R"; dtl = ok ? "A1" : "R";
                r.Approved1At = now; r.ApprovedBy1 = who;
            }
            else
            {
                if (r.Status != "A1") return Results.BadRequest(new { error = "Phải duyệt cấp 1 (A1) trước khi duyệt cấp 2.", code = "CommonAppData_StorageStorageRearrangeStatusNotMatched" });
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


        // 🔴 SỬA DÒNG — `StorageStorageRearrangeDetailUpdate_New20181119` (68475): sửa `ExpectedEndDate` +
        // `Remark` của MỘT xe, guard **ngày kết thúc dự kiến không được sớm hơn ngày bắt đầu dự kiến**.
        app.MapPost("/api/storagerearranges/{no}/cars/{vin}", async (string no, string vin, ScCarUpdateDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            no = no.Trim().ToUpperInvariant(); vin = vin.Trim().ToUpperInvariant();
            var r = await db.StorageRearranges.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.SCNo == no);
            if (r is null) return Results.NotFound(new { no, error = "Không tìm thấy phiếu chuyển kho.", code = "CommonAppData_StorageStorageRearrangeNotFound" });
            var c = await db.StorageRearrangeDetails.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.StorageRearrangeId == r.Id && x.VIN == vin);
            if (c is null) return Results.NotFound(new { no, vin, error = "Không tìm thấy dòng chuyển kho chi tiết.", code = "StorageStorageRearrangeDetailUpdate_StorageRearrangeDetailNotFound" });
            if (c.ExpectedStartDate is not null && dto.ExpectedEndDate is not null && c.ExpectedStartDate > dto.ExpectedEndDate)
                return Results.BadRequest(new { error = "Ngày kết thúc dự kiến không được sớm hơn ngày bắt đầu dự kiến.", code = "StorageStorageRearrangeDetailUpdate_InvalidExpectedEndDate" });
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            c.ExpectedEndDate = dto.ExpectedEndDate; c.Remark = dto.Remark;
            c.LogLUDateTime = DateTime.Now; c.LogLUBy = who;
            await db.SaveChangesAsync();
            return Results.Ok(new { no, c.VIN, c.ExpectedStartDate, c.ExpectedEndDate, c.Remark, c.LogLUDateTime, c.LogLUBy });
        }).RequireAuthorization();


        // ===== Đề nghị bảo hiểm (InsuranceReq — port 1:1 FrmNewInsuranceReq, 2010.HTC/Sales/Purchase) =====
        // ===== 🔴 #569 §12 BỐN CỘT HỒ SƠ HÃNG BẢO HIỂM — từ `SerInsuranceDebitSearch` (`Debit.cs:1992`) =====
        // DIFF với `SerCusDebitSearch` (luật #414): hai hàm dùng **chung khung ba nhánh**; khác biệt thật nằm ở
        //   **DANH SÁCH CỘT**, đúng như luật dự đoán — bản bảo hiểm chọn thêm `si.Address`, `si.Fax`, `si.Website`
        //   (hai cột sau kèm chú thích nguyên văn *"huongkt add (menu danh sach hang bao hiem no)"*), và **bỏ**
        //   `INNER JOIN Ser_Customer` cùng cột `d.CusID` khỏi `GROUP BY` (gom theo `d.InsNo`).
        // ⚠️ **HAI BẢNG NGUỒN, MỘT KHÁI NIỆM**: `Ser_Insurance` (hệ CarSv, tên ở cột `InsVieName`) và
        //   `Mst_InsuranceCompany` (hệ DMSSales, tên ở cột `InsCompanyName`) cùng ánh xạ vào bảng này của MiniHTC.
        //   Bốn cột thêm lấy theo **hệ CarSv**; đừng nhầm là cột của master DMSSales.
        //
        // ===== 🔴 Master BẢO HIỂM (Mst_InsuranceCompany / Mst_InsuranceType) — hệ `ERP.V15.DMSSales.Real` =====
        // Hệ này **CHỈ có trên máy 150**. Cổng `TERP.WSINS` cho công ty bảo hiểm đăng nhập tra dữ liệu.
        // 🔴 RBAC của nguồn: `and (mit.InsCompanyCode like @strAbilityOfUser)` (`TERP.BizInsurance/InsReq.cs:184`)
        //    ⇒ người dùng của công ty bảo hiểm **chỉ thấy dữ liệu công ty mình**, lọc bằng PATTERN (`like`).
        app.MapGet("/api/insurancecompanies", async (AppDbContext db, ITenantContext t, string? active) =>
        {
            var qy = db.MstInsuranceCompanies.Where(x => x.OrgId == t.OrgId);
            if (active != "all") qy = qy.Where(x => x.FlagActive == "1");
            var items = await qy.OrderBy(x => x.InsCompanyCode).Take(500)
                .Select(x => new { x.Id, x.InsCompanyCode, x.InsCompanyName, x.FlagActive, x.UpdatedAt,
                    x.Address, x.Tel, x.Fax, x.Website })   // #569 §12: co o CA GET lan POST
                .ToListAsync();
            return Results.Ok(new
            {
                count = items.Count, items,
                // ===== #569 =====
                columnsFromInsuranceDebitScreen = "Address/Fax/Website — nguon SerInsuranceDebitSearch chon them cho MENU DANH SACH HANG BAO HIEM NO",
                twoSourceTablesForOneConcept = "Ser_Insurance (he CarSv) va Mst_InsuranceCompany (he DMSSales) cung anh xa vao bang nay",
                nameColumnDiffersBySystem = "Ser_Insurance.InsVieName vs Mst_InsuranceCompany.InsCompanyName",
            });
        }).RequireAuthorization();


        app.MapPost("/api/insurancecompanies", async (MstInsCompanyDto dto, AppDbContext db, ITenantContext t) =>
        {
            var code = (dto.InsCompanyCode ?? "").Trim().ToUpperInvariant();
            if (code.Length == 0) return Results.BadRequest(new { error = "Chưa nhập mã công ty bảo hiểm." });
            var row = await db.MstInsuranceCompanies.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.InsCompanyCode == code);
            if (row is null) { row = new MstInsuranceCompany { OrgId = t.OrgId, InsCompanyCode = code }; db.MstInsuranceCompanies.Add(row); }
            row.InsCompanyName = dto.InsCompanyName;
            if (!string.IsNullOrWhiteSpace(dto.FlagActive)) row.FlagActive = dto.FlagActive!;
            // #569 §12 — rỗng nghĩa là XOÁ TRẮNG (cùng quy ước với các master khác của MiniHTC).
            row.Address = dto.Address; row.Tel = dto.Tel; row.Fax = dto.Fax; row.Website = dto.Website;
            row.UpdatedAt = DateTime.Now;
            await db.SaveChangesAsync();
            return Results.Ok(new { row.Id, row.InsCompanyCode, row.InsCompanyName, row.FlagActive,
                row.Address, row.Tel, row.Fax, row.Website });
        }).RequireAuthorization();
    }
}

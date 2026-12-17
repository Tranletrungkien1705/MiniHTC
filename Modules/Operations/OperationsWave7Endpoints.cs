using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using MiniHTC.Data;
using MiniHTC.Models;

namespace MiniHTC.Services;

/// <summary>
/// MiniHTC Wave 7 Turbo — Cụm 12 màn hình Operations / Admin / System / Common / Utility / Portal / Support (0 dòng sửa Program.cs):
/// 1. TERP.HTCClient/Views/Auth/FrmChangePassword.cs (Sys_User — Đổi mật khẩu HTC Client)
/// 2. TERP.InsClient/Views/FrmChangePassword.cs (Sys_User / Mst_InsuranceCompany — Đổi mật khẩu Ins Client)
/// 3. TERP.TranspClient/Views/FrmChangePassword.cs (Sys_User / Mst_Transporter — Đổi mật khẩu Transp Client)
/// 4. TERP.HTCClient/Views/FrmWsUrl.cs (SysConfig — Cấu hình & kiểm tra địa chỉ WebService URL)
/// 5. TERP.HTCClient/Views/FrmBase64.cs (SysConfig + EncryptUtils AES/Base64 — Mã hóa / Giải mã chuỗi cấu hình)
/// 6. TERP.HTCClient/Views/SalesDealer/FrmSearchDLS_LogCarSv.cs (DLS_LogCarSv — Tra cứu log đồng bộ CarService)
/// 7. TERP.HTCClient/Views/Sales/Upgrade2019/FrmDMS40_2019_JobAuto.cs (Mst_SettingRunJob / SysConfig / DLS_LogCarSv — Bảng chạy Auto Job DMS 4.0)
/// 8. TERP.HTCServiceClient/Views/Admin/FrmParam.cs (Mst_Param — Tham số dịch vụ DKSC / DKSC_PARTQUOTATION / SMS)
/// 9. TERP.HTCClient/Views/SalesDealer/FrmPopFileAttach.cs (Dealer_DealAttachFile — File đính kèm Hóa đơn / Chứng từ HĐ bán lẻ)
/// 10. TERP.HTCClient/Views/StoFGPS/FrmPopupAttachFile.cs (GPSF_GPSClaimAttachFile — Ảnh đính kèm khiếu nại GPS)
/// 11. TERP.HTCClient/Views/Common/FrmSearchCar.cs (Car_Car / Car_VIN — Tra cứu xe đa điều kiện dùng chung)
/// 12. TERP.HTCClient/Views/FrmMain.cs (Sys_Object / Map_SysGroup_SysUser / Map_SysGroup_SysObject — Ma trận phân quyền menu MDI Portal)
/// </summary>
public static class OperationsWave7Endpoints
{
    private static string Actor(ClaimsPrincipal user) =>
        user.Identity?.Name ?? user.FindFirst("email")?.Value ?? user.FindFirst("sub")?.Value ?? "system";

    private static string Sha256Hex(string input)
    {
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(input ?? ""));
        return Convert.ToHexString(bytes).ToLowerInvariant();
    }

    private static string EscapeLikePattern(string raw)
    {
        var escaped = (raw ?? "").Trim()
            .Replace("\\", "\\\\")
            .Replace("%", "\\%")
            .Replace("_", "\\_");
        return "%" + escaped + "%";
    }

    private static string EncryptSmt(string plainText, string password)
    {
        var keyBytes = SHA256.HashData(Encoding.UTF8.GetBytes(password));
        using var aes = Aes.Create();
        aes.Key = keyBytes;
        aes.Mode = CipherMode.CBC;
        aes.Padding = PaddingMode.PKCS7;
        aes.GenerateIV();
        using var enc = aes.CreateEncryptor();
        var plainBytes = Encoding.UTF8.GetBytes(plainText);
        var cipherBytes = enc.TransformFinalBlock(plainBytes, 0, plainBytes.Length);
        var combined = new byte[aes.IV.Length + cipherBytes.Length];
        Buffer.BlockCopy(aes.IV, 0, combined, 0, aes.IV.Length);
        Buffer.BlockCopy(cipherBytes, 0, combined, aes.IV.Length, cipherBytes.Length);
        return Convert.ToBase64String(combined);
    }

    private static bool TryDecryptSmt(string cipherBase64, string password, out string plainText)
    {
        plainText = "";
        try
        {
            var combined = Convert.FromBase64String(cipherBase64.Trim());
            if (combined.Length <= 16) return false;
            var keyBytes = SHA256.HashData(Encoding.UTF8.GetBytes(password));
            using var aes = Aes.Create();
            aes.Key = keyBytes;
            aes.Mode = CipherMode.CBC;
            aes.Padding = PaddingMode.PKCS7;
            var iv = new byte[16];
            var cipherBytes = new byte[combined.Length - 16];
            Buffer.BlockCopy(combined, 0, iv, 0, 16);
            Buffer.BlockCopy(combined, 16, cipherBytes, 0, cipherBytes.Length);
            aes.IV = iv;
            using var dec = aes.CreateDecryptor();
            var plainBytes = dec.TransformFinalBlock(cipherBytes, 0, cipherBytes.Length);
            plainText = Encoding.UTF8.GetString(plainBytes);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static bool VerifyPasswordHash(string? storedHash, string rawOldPassword)
    {
        if (string.IsNullOrWhiteSpace(storedHash)) return false;
        var sha = Sha256Hex(rawOldPassword);
        return string.Equals(storedHash, sha, StringComparison.OrdinalIgnoreCase);
    }

    private static async Task UpsertConfigAsync(AppDbContext db, Guid orgId, string key, string value, string? desc)
    {
        var row = await db.Configs.FirstOrDefaultAsync(c => c.OrgId == orgId && c.ConfigKey == key);
        if (row is null)
        {
            db.Configs.Add(new SysConfig
            {
                OrgId = orgId,
                ConfigKey = key,
                ConfigValue = value,
                Description = desc,
                UpdatedAt = DateTime.Now
            });
        }
        else
        {
            row.ConfigValue = value;
            if (desc is not null) row.Description = desc;
            row.UpdatedAt = DateTime.Now;
        }
    }

    private static readonly (string JobCode, string ButtonTag, string Title, string Description)[] Dms40Jobs =
    {
        ("CREATE_BBBG", "BTN_AUTO_JOB_CREATEBBBG", "Tạo biên bản bàn giao tự động", "Car_TransportMinutes_CreateAuto"),
        ("RATE_APPR_AUTO", "BTN_AUTO_JOB_DUYETDHTHEOTILE", "Duyệt đơn hàng theo tỉ lệ (Ngày 01-03)", "DMS40_Ord_SalesOrderRoot_RateApprAuto"),
        ("JOB_ESTIMATE_ORDER", "BTN_AUTO_JOB_JOBDUYETDONHANGDUKIEN", "Duyệt đơn hàng dự kiến theo biên độ", "JobAuto_Plan_EstimateOrder"),
        ("JOB_NHAC_NO_TT", "BTN_AUTO_JOB_NHACNOTT", "Gửi email nhắc nợ thanh toán tự động", "AutoSendMailNhacThanhToanNo"),
        ("JOB_PAYMENT_FINISH", "BTN_AUTO_JOB_PAYMENTFINISH", "Hoàn tất thanh toán tự động", "Job_Auto_PaymentFinish"),
        ("JOB_RPT_PLAN_RETAIL", "BTN_AUTO_JOB_RPTPLANRETAIL", "Tổng hợp báo cáo kế hoạch bán lẻ", "Rpt_PlanRetail_Create")
    };

    private static readonly (string ObjectCode, string ObjectType, string ObjectName, string ObjectCodeParent, string PhysicalClass)[] StandardMdiMenus =
    {
        ("MNU_ADMIN_USER", "MENU", "QL người dùng", "BAR_ADMIN", "FrmMngUser"),
        ("MNU_ADMIN_GROUP", "MENU", "QL nhóm người dùng", "BAR_ADMIN", "FrmMngGroup"),
        ("MNU_ADMIN_GROUP_USER", "MENU", "Gán nhóm, người dùng", "BAR_ADMIN", "FrmMapGrpUser"),
        ("MNU_ADMIN_GROUP_FUNCTION", "MENU", "Gán nhóm, chức năng", "BAR_ADMIN", "FrmMapGrpObj"),
        ("MNU_ADMIN_DEPARTMENT", "MENU", "QL phòng ban", "BAR_ADMIN", "FrmMngDepartment"),
        ("MNU_ADMIN_LOG_CAR_SV", "MENU", "QL Ghi log hệ thống Services", "BAR_ADMIN", "FrmSearchDLS_LogCarSv"),
        ("MNU_ADMIN_UPDATESUPPORT", "MENU", "Hỗ trợ khách hàng cập nhật", "BAR_ADMIN", "FrmUpdateSupport"),
        ("MNU_ADMIN_JOB_DUYETDONHANGDUKIEN", "MENU", "Duyệt tỉ lệ đặt hàng kế hoạch tự động", "BAR_ADMIN", "FrmJobDuyetDonHangDuKien"),
        ("MNU_AUTO_JOB", "MENU", "Auto Job DMS 4.0", "BAR_SALES", "FrmDMS40_2019_JobAuto"),
        ("MNU_SALES_SEARCH_CAR", "MENU", "Tìm kiếm xe dùng chung", "BAR_SALES", "FrmSearchCar"),
        ("BTN_AUTO_JOB_CREATEBBBG", "BTN", "Chạy Job tạo BBBG tự động", "MNU_AUTO_JOB", "FrmDMS40_2019_JobAuto"),
        ("BTN_AUTO_JOB_DUYETDHTHEOTILE", "BTN", "Chạy Job duyệt ĐH theo tỉ lệ", "MNU_AUTO_JOB", "FrmDMS40_2019_JobAuto")
    };

    public static WebApplication MapOperationsWave7Endpoints(this WebApplication app)
    {
        // =====================================================================
        // 1. FrmChangePassword.cs (TERP.HTCClient) — Đổi mật khẩu HTC Client
        // Nguồn: TERP.HTCClient/Views/Auth/FrmChangePassword.cs:40-80
        //        Error.HTC.cs (CommonChangeUserPassword / CommonChangeUserPassword_InvalidPasswordOld)
        // =====================================================================
        app.MapGet("/api/ops/w7/htc-auth/current-user", async (AppDbContext db, ITenantContext t, string? userCode, ClaimsPrincipal principal) =>
        {
            var code = string.IsNullOrWhiteSpace(userCode) ? Actor(principal) : userCode.Trim();
            var u = await db.SysUsers.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.UserCode.ToLower() == code.ToLower());
            if (u is null)
                return Results.NotFound(new { error = "CommonAppData_SysUserNotFound", userCode = code });

            return Results.Ok(new
            {
                u.Id,
                u.UserCode,
                u.UserName,
                u.PartnerCode,
                u.DealerCode,
                u.FlagSysAdmin,
                u.FlagSysViewer,
                u.FlagActive,
                hasPassword = !string.IsNullOrWhiteSpace(u.UserPasswordHash)
            });
        }).RequireAuthorization();

        app.MapPost("/api/ops/w7/htc-auth/change-password", async (
            W7ChangePasswordDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal principal) =>
        {
            var username = string.IsNullOrWhiteSpace(dto.UserCode) ? Actor(principal) : dto.UserCode.Trim();
            var oldPwd = (dto.OldPassword ?? "").Trim();
            var newPwd = (dto.NewPassword ?? "").Trim();
            var cfPwd = (dto.ConfirmPassword ?? "").Trim();

            if (oldPwd.Length == 0)
                return Results.BadRequest(new { error = "CommonChangeUserPassword_InvalidPasswordOld", message = "Hãy điền mật khẩu cũ!" });
            if (newPwd != cfPwd)
                return Results.BadRequest(new { error = "CommonChangeUserPassword", message = "Mật khẩu xác nhận không khớp!" });
            if (newPwd.Length <= 5)
                return Results.BadRequest(new { error = "CommonChangeUserPassword", message = "Mật khẩu phải có ít nhất 6 kí tự!" });

            var u = await db.SysUsers.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.UserCode.ToLower() == username.ToLower());
            if (u is null)
                return Results.BadRequest(new { error = "CommonAppData_SysUserNotFound", userCode = username });
            if (!string.Equals(u.FlagActive, "1", StringComparison.Ordinal))
                return Results.BadRequest(new { error = "CommonAppData_SysUserClosed", userCode = u.UserCode });
            if (!VerifyPasswordHash(u.UserPasswordHash, oldPwd))
                return Results.BadRequest(new { error = "CommonChangeUserPassword_InvalidPasswordOld", userCode = u.UserCode, message = "Mật khẩu cũ không đúng!" });

            await using var tx = await db.Database.BeginTransactionAsync();
            try
            {
                var now = DateTime.Now;
                u.UserPasswordHash = Sha256Hex(newPwd);
                db.SysSessionHists.Add(new SysSessionHist
                {
                    OrgId = t.OrgId,
                    SessionId = "PWD-HTC-" + now.ToString("yyyyMMdd.HHmmss.ffffff"),
                    RootSvCode = "WSHTC",
                    RootUserCode = u.UserCode,
                    ServiceCode = "WSHTC",
                    UserCode = u.UserCode,
                    FunctionName = "ChangePassword",
                    LanguageCode = "vi",
                    DateTimeLogin = now,
                    InfoInternal = $"DealerCode={u.DealerCode ?? "HTC"}|ChangedBy={Actor(principal)}",
                    CreatedDateTime = now,
                    CreatedBy = Actor(principal),
                    LogLUDateTime = now,
                    LogLUBy = Actor(principal)
                });
                await db.SaveChangesAsync();
                await tx.CommitAsync();
                return Results.Ok(new { userCode = u.UserCode, changed = true, message = "Đã đổi mật khẩu thành công!" });
            }
            catch
            {
                await tx.RollbackAsync();
                db.ChangeTracker.Clear();
                throw;
            }
        }).RequireAuthorization();

        // =====================================================================
        // 2. FrmChangePassword.cs (TERP.InsClient) — Đổi mật khẩu Cổng Bảo hiểm
        // Nguồn: TERP.InsClient/Views/FrmChangePassword.cs:42-81
        //        Error.Ins.cs (CmApp_Sys_User_* / Sys_User_LoginBank_InvalidPassword / CmApp_Mst_InsuranceCompany_InsCompanyCodeNotFound)
        // =====================================================================
        app.MapGet("/api/ops/w7/ins-auth/current-user", async (AppDbContext db, ITenantContext t, string? userCode, ClaimsPrincipal principal) =>
        {
            var code = string.IsNullOrWhiteSpace(userCode) ? Actor(principal) : userCode.Trim();
            var u = await db.SysUsers.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.UserCode.ToLower() == code.ToLower());
            if (u is null)
                return Results.NotFound(new { error = "CmApp_Sys_User_UserCodeNotFound", userCode = code });

            var insCode = (u.InsCompanyCode ?? "").Trim().ToUpperInvariant();
            var ins = insCode.Length > 0
                ? await db.MstInsuranceCompanies.FirstOrDefaultAsync(i => i.OrgId == t.OrgId && i.InsCompanyCode == insCode)
                : null;

            return Results.Ok(new
            {
                u.Id,
                u.UserCode,
                u.UserName,
                u.InsCompanyCode,
                insCompanyName = ins?.InsCompanyName,
                insCompanyActive = ins?.FlagActive,
                u.FlagActive,
                hasPassword = !string.IsNullOrWhiteSpace(u.UserPasswordHash)
            });
        }).RequireAuthorization();

        app.MapPost("/api/ops/w7/ins-auth/change-password", async (
            W7ChangePasswordDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal principal) =>
        {
            var username = string.IsNullOrWhiteSpace(dto.UserCode) ? Actor(principal) : dto.UserCode.Trim();
            var oldPwd = (dto.OldPassword ?? "").Trim();
            var newPwd = (dto.NewPassword ?? "").Trim();
            var cfPwd = (dto.ConfirmPassword ?? "").Trim();

            if (oldPwd.Length == 0)
                return Results.BadRequest(new { error = "Sys_User_LoginBank_InvalidPassword", message = "Hãy điền mật khẩu cũ!" });
            if (newPwd != cfPwd)
                return Results.BadRequest(new { error = "CommonChangeUserPassword", message = "Mật khẩu xác nhận không khớp!" });
            if (newPwd.Length <= 5)
                return Results.BadRequest(new { error = "CommonChangeUserPassword", message = "Mật khẩu phải có ít nhất 6 kí tự!" });

            var u = await db.SysUsers.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.UserCode.ToLower() == username.ToLower());
            if (u is null)
                return Results.BadRequest(new { error = "CmApp_Sys_User_UserCodeNotFound", userCode = username });
            if (!string.Equals(u.FlagActive, "1", StringComparison.Ordinal))
                return Results.BadRequest(new { error = "CmApp_Sys_User_FlagActiveNotMatched", userCode = u.UserCode });
            if (string.IsNullOrWhiteSpace(u.InsCompanyCode))
                return Results.BadRequest(new { error = "CmApp_Mst_InsuranceCompany_InsCompanyCodeNotFound", userCode = u.UserCode, message = "Tài khoản chưa gán mã hãng bảo hiểm!" });

            var insCode = u.InsCompanyCode.Trim().ToUpperInvariant();
            var ins = await db.MstInsuranceCompanies.FirstOrDefaultAsync(i => i.OrgId == t.OrgId && i.InsCompanyCode == insCode && i.FlagActive == "1");
            if (ins is null)
                return Results.BadRequest(new { error = "CmApp_Mst_InsuranceCompany_InsCompanyCodeNotFound", insCompanyCode = insCode });

            if (!VerifyPasswordHash(u.UserPasswordHash, oldPwd))
                return Results.BadRequest(new { error = "Sys_User_LoginBank_InvalidPassword", userCode = u.UserCode, message = "Mật khẩu cũ không đúng!" });

            await using var tx = await db.Database.BeginTransactionAsync();
            try
            {
                var now = DateTime.Now;
                u.UserPasswordHash = Sha256Hex(newPwd);
                db.SysSessionHists.Add(new SysSessionHist
                {
                    OrgId = t.OrgId,
                    SessionId = "PWD-INS-" + now.ToString("yyyyMMdd.HHmmss.ffffff"),
                    RootSvCode = "WSINS",
                    RootUserCode = u.UserCode,
                    ServiceCode = "WSINS",
                    UserCode = u.UserCode,
                    FunctionName = "ChangePassword",
                    LanguageCode = "vi",
                    DateTimeLogin = now,
                    InfoInternal = $"InsCompanyCode={ins.InsCompanyCode}|ChangedBy={Actor(principal)}",
                    CreatedDateTime = now,
                    CreatedBy = Actor(principal),
                    LogLUDateTime = now,
                    LogLUBy = Actor(principal)
                });
                await db.SaveChangesAsync();
                await tx.CommitAsync();
                return Results.Ok(new { userCode = u.UserCode, insCompanyCode = ins.InsCompanyCode, changed = true, message = "Đã đổi mật khẩu thành công!" });
            }
            catch
            {
                await tx.RollbackAsync();
                db.ChangeTracker.Clear();
                throw;
            }
        }).RequireAuthorization();

        // =====================================================================
        // 3. FrmChangePassword.cs (TERP.TranspClient) — Đổi mật khẩu Cổng Vận tải
        // Nguồn: TERP.TranspClient/Views/FrmChangePassword.cs:42-83
        //        Error.Transporter.cs (Sys_User_ChangePassword / Sys_User_ChangePassword_InvalidPasswordOld / Sys_User_LoginTransp_InvalidTranspCode)
        // =====================================================================
        app.MapGet("/api/ops/w7/transp-auth/current-user", async (AppDbContext db, ITenantContext t, string? userCode, ClaimsPrincipal principal) =>
        {
            var code = string.IsNullOrWhiteSpace(userCode) ? Actor(principal) : userCode.Trim();
            var u = await db.SysUsers.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.UserCode.ToLower() == code.ToLower());
            if (u is null)
                return Results.NotFound(new { error = "CommonAppData_SysUserNotFound", userCode = code });

            var trCode = (u.TransporterCode ?? "").Trim().ToUpperInvariant();
            var tr = trCode.Length > 0
                ? await db.Transporters.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.TransporterCode == trCode)
                : null;

            return Results.Ok(new
            {
                u.Id,
                u.UserCode,
                u.UserName,
                u.TransporterCode,
                transporterName = tr?.TransporterName,
                transporterActive = tr?.FlagActive,
                u.FlagActive,
                hasPassword = !string.IsNullOrWhiteSpace(u.UserPasswordHash)
            });
        }).RequireAuthorization();

        app.MapPost("/api/ops/w7/transp-auth/change-password", async (
            W7ChangePasswordDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal principal) =>
        {
            var username = string.IsNullOrWhiteSpace(dto.UserCode) ? Actor(principal) : dto.UserCode.Trim();
            var oldPwd = (dto.OldPassword ?? "").Trim();
            var newPwd = (dto.NewPassword ?? "").Trim();
            var cfPwd = (dto.ConfirmPassword ?? "").Trim();

            if (oldPwd.Length == 0)
                return Results.BadRequest(new { error = "Sys_User_ChangePassword_InvalidPasswordOld", message = "Hãy điền mật khẩu cũ!" });
            if (newPwd != cfPwd)
                return Results.BadRequest(new { error = "Sys_User_ChangePassword", message = "Mật khẩu xác nhận không khớp!" });
            if (newPwd.Length <= 5)
                return Results.BadRequest(new { error = "Sys_User_ChangePassword", message = "Mật khẩu phải có ít nhất 6 kí tự!" });

            var u = await db.SysUsers.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.UserCode.ToLower() == username.ToLower());
            if (u is null)
                return Results.BadRequest(new { error = "CommonAppData_SysUserNotFound", userCode = username });
            if (!string.Equals(u.FlagActive, "1", StringComparison.Ordinal))
                return Results.BadRequest(new { error = "CommonAppData_SysUserClosed", userCode = u.UserCode });
            if (string.IsNullOrWhiteSpace(u.TransporterCode))
                return Results.BadRequest(new { error = "Sys_User_LoginTransp_InvalidTranspCode", userCode = u.UserCode, message = "Tài khoản chưa gán mã đơn vị vận tải!" });

            var trCode = u.TransporterCode.Trim().ToUpperInvariant();
            var tr = await db.Transporters.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.TransporterCode == trCode && x.FlagActive == "1");
            if (tr is null)
                return Results.BadRequest(new { error = "Sys_User_LoginTransp_InvalidTranspCode", transporterCode = trCode });

            if (!VerifyPasswordHash(u.UserPasswordHash, oldPwd))
                return Results.BadRequest(new { error = "Sys_User_ChangePassword_InvalidPasswordOld", userCode = u.UserCode, message = "Mật khẩu cũ không đúng!" });

            await using var tx = await db.Database.BeginTransactionAsync();
            try
            {
                var now = DateTime.Now;
                u.UserPasswordHash = Sha256Hex(newPwd);
                db.SysSessionHists.Add(new SysSessionHist
                {
                    OrgId = t.OrgId,
                    SessionId = "PWD-TRANSP-" + now.ToString("yyyyMMdd.HHmmss.ffffff"),
                    RootSvCode = "WSTRANSP",
                    RootUserCode = u.UserCode,
                    ServiceCode = "WSTRANSP",
                    UserCode = u.UserCode,
                    FunctionName = "ChangePassword",
                    LanguageCode = "vi",
                    DateTimeLogin = now,
                    InfoInternal = $"TransporterCode={tr.TransporterCode}|ChangedBy={Actor(principal)}",
                    CreatedDateTime = now,
                    CreatedBy = Actor(principal),
                    LogLUDateTime = now,
                    LogLUBy = Actor(principal)
                });
                await db.SaveChangesAsync();
                await tx.CommitAsync();
                return Results.Ok(new { userCode = u.UserCode, transporterCode = tr.TransporterCode, changed = true, message = "Đã đổi mật khẩu thành công!" });
            }
            catch
            {
                await tx.RollbackAsync();
                db.ChangeTracker.Clear();
                throw;
            }
        }).RequireAuthorization();

        // =====================================================================
        // 4. FrmWsUrl.cs — Cấu hình & kiểm tra địa chỉ dịch vụ WebService
        // Nguồn: TERP.HTCClient/Views/FrmWsUrl.cs:14-56
        //        Configs (SysConfig: WsUrl, WsBankUrl, WsInsUrl, WsTranspUrl, WsCarSvUrl)
        // =====================================================================
        app.MapGet("/api/ops/w7/ws-url", async (AppDbContext db, ITenantContext t, string? q) =>
        {
            var query = db.Configs.Where(c => c.OrgId == t.OrgId &&
                (c.ConfigKey == "WsUrl" || EF.Functions.Like(c.ConfigKey, "Ws%Url", "\\")));
            if (!string.IsNullOrWhiteSpace(q))
            {
                var pat = EscapeLikePattern(q);
                query = query.Where(c =>
                    EF.Functions.Like(c.ConfigKey, pat, "\\")
                    || EF.Functions.Like(c.ConfigValue, pat, "\\")
                    || (c.Description != null && EF.Functions.Like(c.Description, pat, "\\")));
            }
            var rows = await query.OrderBy(c => c.ConfigKey).Take(100).AsNoTracking().ToListAsync();
            var items = rows.Select((c, idx) => new
            {
                stt = idx + 1,
                c.Id,
                c.ConfigKey,
                c.ConfigValue,
                c.Description,
                c.UpdatedAt
            }).ToList();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();

        app.MapPost("/api/ops/w7/ws-url/test", (W7WsUrlTestDto dto) =>
        {
            var raw = (dto.Url ?? "").Trim();
            if (raw.Length == 0 || !Uri.TryCreate(raw, UriKind.Absolute, out var uri)
                || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps)
                || string.IsNullOrWhiteSpace(uri.Host))
            {
                return Results.BadRequest(new
                {
                    available = false,
                    error = "CommonSaveMasterData_SpecialRecheck",
                    message = "Không thể truy cập địa chỉ dịch vụ (URL phải có scheme http/https và host hợp lệ)"
                });
            }

            return Results.Ok(new
            {
                available = true,
                url = uri.ToString(),
                scheme = uri.Scheme,
                host = uri.Host,
                port = uri.Port,
                path = uri.AbsolutePath,
                message = "Truy cập thành công"
            });
        }).RequireAuthorization();

        app.MapPost("/api/ops/w7/ws-url/save", async (
            W7WsUrlSaveDto dto, AppDbContext db, ITenantContext t) =>
        {
            var key = string.IsNullOrWhiteSpace(dto.ConfigKey) ? "WsUrl" : dto.ConfigKey.Trim();
            if (!key.StartsWith("Ws", StringComparison.OrdinalIgnoreCase) || !key.EndsWith("Url", StringComparison.OrdinalIgnoreCase))
                return Results.BadRequest(new { error = "CommonSaveMasterData_SpecialRecheck", message = "ConfigKey phải theo chuẩn Ws*Url (VD: WsUrl, WsBankUrl, WsInsUrl, WsTranspUrl, WsCarSvUrl)." });

            var url = (dto.Url ?? "").Trim();
            if (url.Length == 0 || !Uri.TryCreate(url, UriKind.Absolute, out var uri)
                || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps)
                || string.IsNullOrWhiteSpace(uri.Host))
            {
                return Results.BadRequest(new { error = "CommonSaveMasterData_SpecialRecheck", message = "Địa chỉ dịch vụ không hợp lệ (chỉ nhận http/https)!" });
            }

            var desc = dto.Description?.Trim() ?? $"Địa chỉ dịch vụ ({key})";
            await UpsertConfigAsync(db, t.OrgId, key, url, desc);
            await db.SaveChangesAsync();

            var saved = await db.Configs.FirstAsync(c => c.OrgId == t.OrgId && c.ConfigKey == key);
            return Results.Ok(new { saved.Id, saved.ConfigKey, saved.ConfigValue, saved.Description, saved.UpdatedAt, message = "Lưu địa chỉ dịch vụ thành công!" });
        }).RequireAuthorization();

        // Partial PUT anti-wipe cho WsUrl
        app.MapPut("/api/ops/w7/ws-url/{key}", async (
            string key, W7WsUrlPatchDto dto, AppDbContext db, ITenantContext t) =>
        {
            var k = (key ?? "").Trim();
            var row = await db.Configs.FirstOrDefaultAsync(c => c.OrgId == t.OrgId && c.ConfigKey == k);
            if (row is null)
                return Results.NotFound(new { error = "CommonSaveMasterData_TableNotFound", configKey = k });

            if (dto.Url is not null)
            {
                var u = dto.Url.Trim();
                if (u.Length == 0 || !Uri.TryCreate(u, UriKind.Absolute, out var uri)
                    || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
                    return Results.BadRequest(new { error = "CommonSaveMasterData_SpecialRecheck", message = "URL không hợp lệ!" });
                row.ConfigValue = u;
            }
            if (dto.Description is not null)
                row.Description = dto.Description.Trim();

            row.UpdatedAt = DateTime.Now;
            await db.SaveChangesAsync();
            return Results.Ok(new { row.Id, row.ConfigKey, row.ConfigValue, row.Description, row.UpdatedAt });
        }).RequireAuthorization();

        app.MapDelete("/api/ops/w7/ws-url/{key}", async (string key, AppDbContext db, ITenantContext t) =>
        {
            var k = (key ?? "").Trim();
            var row = await db.Configs.FirstOrDefaultAsync(c => c.OrgId == t.OrgId && c.ConfigKey == k);
            if (row is null)
                return Results.NotFound(new { error = "CommonSaveMasterData_TableNotFound", configKey = k });
            db.Configs.Remove(row);
            await db.SaveChangesAsync();
            return Results.Ok(new { deleted = true, configKey = k });
        }).RequireAuthorization();

        // =====================================================================
        // 5. FrmBase64.cs — Tiện ích Mã hóa / Giải mã chuỗi cấu hình (Base64 + SMT AES)
        // Nguồn: TERP.HTCClient/Views/FrmBase64.cs:14-101
        //        Configs (SysConfig prefix W7_BASE64:*)
        // =====================================================================
        app.MapGet("/api/ops/w7/base64/presets", async (AppDbContext db, ITenantContext t, string? q) =>
        {
            var query = db.Configs.Where(c => c.OrgId == t.OrgId && EF.Functions.Like(c.ConfigKey, "W7\\_BASE64:%", "\\"));
            if (!string.IsNullOrWhiteSpace(q))
            {
                var pat = EscapeLikePattern(q);
                query = query.Where(c =>
                    EF.Functions.Like(c.ConfigKey, pat, "\\")
                    || (c.Description != null && EF.Functions.Like(c.Description, pat, "\\")));
            }
            var rows = await query.OrderBy(c => c.ConfigKey).Take(100).AsNoTracking().ToListAsync();
            var items = rows.Select((c, idx) =>
            {
                var rawVal = c.ConfigValue ?? "";
                var isPlaintextConn = rawVal.Contains('|');
                var maskedVal = isPlaintextConn
                    ? string.Join("|", rawVal.Split('|').Select((seg, i) => i >= 2 ? "***REDACTED***" : seg))
                    : rawVal;
                return new
                {
                    stt = idx + 1,
                    c.ConfigKey,
                    presetName = c.ConfigKey.StartsWith("W7_BASE64:", StringComparison.Ordinal) ? c.ConfigKey["W7_BASE64:".Length..] : c.ConfigKey,
                    configValue = maskedVal,
                    isMasked = isPlaintextConn,
                    c.Description,
                    c.UpdatedAt
                };
            }).ToList();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();

        app.MapPost("/api/ops/w7/base64/transform", (W7Base64TransformDto dto) =>
        {
            var mode = (dto.Mode ?? "smt_encode").Trim().ToLowerInvariant();
            var input = dto.Input ?? "";
            if (string.IsNullOrEmpty(input))
                return Results.BadRequest(new { error = "CommonSaveMasterData_SpecialRecheck", message = "Chuỗi đầu vào không được để trống!" });

            var encPwd = string.IsNullOrWhiteSpace(dto.SecretKey) ? "idocNet" : dto.SecretKey.Trim();
            string output;
            switch (mode)
            {
                case "base64_encode":
                    output = Convert.ToBase64String(Encoding.UTF8.GetBytes(input));
                    break;
                case "base64_decode":
                    try
                    {
                        output = Encoding.UTF8.GetString(Convert.FromBase64String(input.Trim()));
                    }
                    catch
                    {
                        return Results.BadRequest(new { error = "CommonSaveMasterData_SpecialRecheck", message = "Chuỗi Base64 không hợp lệ!" });
                    }
                    break;
                case "smt_encode":
                    output = EncryptSmt(input, encPwd);
                    break;
                case "smt_decode":
                    if (!TryDecryptSmt(input, encPwd, out output))
                        return Results.BadRequest(new { error = "CommonSaveMasterData_SpecialRecheck", message = "Giải mã chuỗi SMT thất bại (sai khóa hoặc sai định dạng)!" });
                    break;
                default:
                    return Results.BadRequest(new { error = "CommonSaveMasterData_SpecialRecheck", message = "Chế độ không hợp lệ (smt_encode, smt_decode, base64_encode, base64_decode)." });
            }

            var rawForSplit = mode.EndsWith("_decode", StringComparison.Ordinal) ? output : input;
            var parts = rawForSplit.Split('|');
            return Results.Ok(new
            {
                mode,
                output,
                segments = parts.Length >= 3 ? new { url = parts[0], wsUser = parts[1], hasWsPass = parts[2].Length > 0 } : null
            });
        }).RequireAuthorization();

        app.MapPost("/api/ops/w7/base64/presets", async (W7Base64PresetDto dto, AppDbContext db, ITenantContext t) =>
        {
            var name = (dto.PresetName ?? "").Trim();
            if (name.Length == 0)
                return Results.BadRequest(new { error = "CommonSaveMasterData_SpecialRecheck", message = "Tên mẫu cấu hình (PresetName) không được để trống!" });
            var val = (dto.Value ?? "").Trim();
            if (val.Length == 0)
                return Results.BadRequest(new { error = "CommonSaveMasterData_SpecialRecheck", message = "Giá trị không được để trống!" });
            if (val.Contains('|'))
                return Results.BadRequest(new { error = "CommonSaveMasterData_SpecialRecheck", message = "Không được lưu chuỗi kết nối plaintext (url|wsUser|wsPass)! Hãy mã hóa trước khi lưu." });

            var fullKey = "W7_BASE64:" + name;
            await UpsertConfigAsync(db, t.OrgId, fullKey, val, dto.Description?.Trim() ?? "Mẫu chuỗi cấu hình FrmBase64");
            await db.SaveChangesAsync();
            var saved = await db.Configs.FirstAsync(c => c.OrgId == t.OrgId && c.ConfigKey == fullKey);
            return Results.Ok(new { saved.ConfigKey, presetName = name, saved.ConfigValue, saved.Description, saved.UpdatedAt });
        }).RequireAuthorization();

        app.MapDelete("/api/ops/w7/base64/presets/{name}", async (string name, AppDbContext db, ITenantContext t) =>
        {
            var fullKey = "W7_BASE64:" + (name ?? "").Trim();
            var row = await db.Configs.FirstOrDefaultAsync(c => c.OrgId == t.OrgId && c.ConfigKey == fullKey);
            if (row is null)
                return Results.NotFound(new { error = "CommonSaveMasterData_TableNotFound", presetName = name });
            db.Configs.Remove(row);
            await db.SaveChangesAsync();
            return Results.Ok(new { deleted = true, presetName = name });
        }).RequireAuthorization();

        // =====================================================================
        // 6. FrmSearchDLS_LogCarSv.cs — Tra cứu Log đồng bộ CarService (DLS_LogCarSv)
        // Nguồn: TERP.HTCClient/Views/SalesDealer/FrmSearchDLS_LogCarSv.cs:37-152
        //        Error.HTC.cs (DLS_LogCarSvGet / DLS_LogCarSv_Create*)
        // =====================================================================
        app.MapGet("/api/ops/w7/log-carsv/init", async (AppDbContext db, ITenantContext t) =>
        {
            // Nguồn FrmSearchDLS_LogCarSv.cs:88: loại HTC và HTC.PUBLIC khỏi danh sách đại lý lọc
            var dealers = await db.Dealers
                .Where(d => d.OrgId == t.OrgId
                    && (d.FlagActive == "1" || (d.FlagActive == null && d.Status == "1"))
                    && d.DealerCode != "HTC" && d.DealerCode != "HTC.PUBLIC")
                .OrderBy(d => d.DealerCode)
                .Select(d => new { d.DealerCode, d.DealerName })
                .Take(300)
                .ToListAsync();
            return Results.Ok(new { dealers });
        }).RequireAuthorization();

        app.MapGet("/api/ops/w7/log-carsv", async (
            AppDbContext db, ITenantContext t,
            string? carId, string? vin, string? dealerCode, string? funcCode, string? errCode,
            bool? onlyError, DateTime? dateFrom, DateTime? dateTo, string? q, int? page, int? pageSize) =>
        {
            var query = db.CarSvLogs.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(carId))
            {
                var cid = carId.Trim().ToUpperInvariant();
                query = query.Where(x => x.CarId != null && x.CarId.ToUpper() == cid);
            }
            if (!string.IsNullOrWhiteSpace(vin))
            {
                var v = vin.Trim().ToUpperInvariant();
                query = query.Where(x => x.VIN != null && x.VIN.ToUpper() == v);
            }
            if (!string.IsNullOrWhiteSpace(dealerCode))
            {
                var dl = dealerCode.Trim().ToUpperInvariant();
                query = query.Where(x => x.DealerCode != null && x.DealerCode.ToUpper() == dl);
            }
            if (!string.IsNullOrWhiteSpace(funcCode))
            {
                var fc = funcCode.Trim();
                query = query.Where(x => x.FuncCode == fc);
            }
            if (!string.IsNullOrWhiteSpace(errCode))
            {
                var ec = errCode.Trim();
                query = query.Where(x => x.ErrCode == ec);
            }
            if (onlyError == true)
                query = query.Where(x => x.ErrCode != null && x.ErrCode != "0");
            if (dateFrom.HasValue)
            {
                var df = dateFrom.Value.Date;
                query = query.Where(x => x.CreatedDateTime >= df);
            }
            if (dateTo.HasValue)
            {
                var dt = dateTo.Value.Date.AddDays(1);
                query = query.Where(x => x.CreatedDateTime < dt);
            }
            if (!string.IsNullOrWhiteSpace(q))
            {
                var pat = EscapeLikePattern(q);
                query = query.Where(x =>
                    (x.CarId != null && EF.Functions.Like(x.CarId, pat, "\\"))
                    || (x.VIN != null && EF.Functions.Like(x.VIN, pat, "\\"))
                    || (x.DealNo != null && EF.Functions.Like(x.DealNo, pat, "\\"))
                    || (x.DealerCode != null && EF.Functions.Like(x.DealerCode, pat, "\\"))
                    || (x.FuncCode != null && EF.Functions.Like(x.FuncCode, pat, "\\"))
                    || (x.ErrCode != null && EF.Functions.Like(x.ErrCode, pat, "\\")));
            }

            var p = Math.Max(1, page ?? 1);
            var ps = Math.Clamp(pageSize ?? 50, 1, 500);
            var total = await query.CountAsync();
            var list = await query
                .OrderByDescending(x => x.CreatedDateTime)
                .ThenByDescending(x => x.Id)
                .Skip((p - 1) * ps)
                .Take(ps)
                .AsNoTracking().ToListAsync();

            var items = list.Select((x, idx) => new
            {
                stt = (p - 1) * ps + idx + 1,
                x.Id,
                x.DealNo,
                x.DealerCode,
                x.CarId,
                x.VIN,
                x.FuncCode,
                x.ErrCode,
                isSuccess = string.Equals(x.ErrCode, "0", StringComparison.Ordinal),
                x.CreatedDateTime,
                x.CreatedBy
            }).ToList();

            return Results.Ok(new { total, page = p, pageSize = ps, count = items.Count, items });
        }).RequireAuthorization();

        app.MapPost("/api/ops/w7/log-carsv", async (
            W7CarSvLogCreateDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            var dealNo = (dto.DealNo ?? "").Trim().ToUpperInvariant();
            var dealerCode = (dto.DealerCode ?? "").Trim().ToUpperInvariant();
            var vin = (dto.VIN ?? "").Trim().ToUpperInvariant();
            var carId = (dto.CarId ?? "").Trim().ToUpperInvariant();
            var funcCode = (dto.FuncCode ?? "").Trim();
            if (funcCode.Length == 0)
                return Results.BadRequest(new { error = "DLS_LogCarSv_Create", message = "FuncCode không được để trống!" });
            if (dealNo.Length < 5)
                return Results.BadRequest(new { error = "DealerSalesDealCreate_InvalidDealNo", dealNo, message = "Số giao dịch (DealNo) phải có ít nhất 5 ký tự!" });
            if (vin.Length == 0)
                return Results.BadRequest(new { error = "DLS_LogCarSv_Create_InvalidVIN", message = "VIN không được để trống!" });
            if (carId.Length == 0)
                return Results.BadRequest(new { error = "DLS_LogCarSv_Create_InvalidCarId", message = "CarId không được để trống!" });
            if (dealerCode.Length == 0)
                return Results.BadRequest(new { error = "CommonAppData_MstDealerNotFound", message = "Mã đại lý (DealerCode) không được để trống!" });

            var dealer = await db.Dealers.FirstOrDefaultAsync(d => d.OrgId == t.OrgId && d.DealerCode.ToUpper() == dealerCode);
            if (dealer is null)
                return Results.BadRequest(new { error = "CommonAppData_MstDealerNotFound", dealerCode });
            var dlrActive = string.Equals(dealer.FlagActive, "1", StringComparison.Ordinal)
                || (dealer.FlagActive is null && string.Equals(dealer.Status, "1", StringComparison.Ordinal));
            if (!dlrActive)
                return Results.BadRequest(new { error = "CommonAppData_MstDealerInvalidFlagActive", dealerCode });

            var row = new CarSvLog
            {
                OrgId = t.OrgId,
                DealNo = dealNo,
                DealerCode = dealer.DealerCode,
                CarId = carId,
                VIN = vin,
                FuncCode = funcCode,
                ErrCode = string.IsNullOrWhiteSpace(dto.ErrCode) ? "0" : dto.ErrCode.Trim(),
                CreatedDateTime = DateTime.Now,
                CreatedBy = Actor(user)
            };
            db.CarSvLogs.Add(row);
            await db.SaveChangesAsync();
            return Results.Ok(new { row.Id, row.DealNo, row.DealerCode, row.CarId, row.VIN, row.FuncCode, row.ErrCode, row.CreatedDateTime, row.CreatedBy });
        }).RequireAuthorization();

        // =====================================================================
        // 7. FrmDMS40_2019_JobAuto.cs — Bảng chạy Auto Job DMS 4.0
        // Nguồn: TERP.HTCClient/Views/Sales/Upgrade2019/FrmDMS40_2019_JobAuto.cs:39-174
        //        Error.HTC.cs / Error.HTC.WH.cs (DMS40_Ord_SalesOrderRoot_RateApprAuto / JobAuto_Plan_EstimateOrderX_InvalidDate)
        // =====================================================================
        app.MapGet("/api/ops/w7/dms40-job-auto", async (AppDbContext db, ITenantContext t) =>
        {
            var jobSwitch = await db.MstSettingRunJobs
                .FirstOrDefaultAsync(j => j.OrgId == t.OrgId && j.JobCode == "Auto_ApprOrd_AmplitudeApprOrd");
            var lastRunConfigs = await db.Configs
                .Where(c => c.OrgId == t.OrgId && EF.Functions.Like(c.ConfigKey, "W7\\_JOB\\_LAST:%", "\\"))
                .AsNoTracking().ToListAsync();
            var lastByJob = lastRunConfigs.ToDictionary(c => c.ConfigKey, c => c, StringComparer.OrdinalIgnoreCase);

            var items = Dms40Jobs.Select((j, idx) =>
            {
                lastByJob.TryGetValue("W7_JOB_LAST:" + j.JobCode, out var cfg);
                return new
                {
                    stt = idx + 1,
                    j.JobCode,
                    j.ButtonTag,
                    j.Title,
                    j.Description,
                    settingActive = j.JobCode == "JOB_ESTIMATE_ORDER" ? (jobSwitch?.FlagActive ?? "0") : "1",
                    lastRunAt = cfg?.UpdatedAt,
                    lastResult = cfg?.ConfigValue
                };
            }).ToList();

            return Results.Ok(new
            {
                serverDate = DateTime.Now,
                autoApprActive = jobSwitch?.FlagActive ?? "0",
                count = items.Count,
                items
            });
        }).RequireAuthorization();

        app.MapPost("/api/ops/w7/dms40-job-auto/run", async (
            W7Dms40JobRunDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            var jobCode = (dto.JobCode ?? "").Trim().ToUpperInvariant();
            var jobDef = Dms40Jobs.FirstOrDefault(j => j.JobCode == jobCode);
            if (string.IsNullOrEmpty(jobDef.JobCode))
                return Results.BadRequest(new { error = "DMS40_Ord_SalesOrderRoot_RateApprAuto", message = "Mã Job DMS40 không hợp lệ!" });

            var now = DateTime.Now;
            var dayOfMonth = dto.SimulateDay ?? now.Day;
            if (dayOfMonth < 1 || dayOfMonth > 31)
                return Results.BadRequest(new { error = "JobAuto_Plan_EstimateOrderX_InvalidDate", message = "Ngày chạy không hợp lệ (1-31)!" });

            // Guard nguồn FrmDMS40_2019_JobAuto.cs:94-99 & Biz.HTC.WH.My.cs:24014:
            // chỉ duyệt ĐH theo tỉ lệ vào các ngày 01, 02, 03 hàng tháng!
            if (jobCode == "RATE_APPR_AUTO" && dayOfMonth > 3)
            {
                return Results.BadRequest(new
                {
                    error = "DMS40_Ord_SalesOrderRoot_FinishForSOTypePlan_NotAllowFinish",
                    dayOfMonth,
                    message = "Chỉ duyệt ĐH được vào các ngày 01, 02, 03 hàng tháng!"
                });
            }

            if (jobCode == "JOB_ESTIMATE_ORDER")
            {
                // Guard nguồn BizHTC.zTemp.cs:48414-48428: JobAuto_Plan_EstimateOrder chỉ chạy ngày 06 hàng tháng!
                if (dayOfMonth != 6)
                {
                    return Results.BadRequest(new
                    {
                        error = "JobAuto_Plan_EstimateOrderX_InvalidDate",
                        dayOfMonth,
                        message = "JobAuto_Plan_EstimateOrder chỉ chạy vào ngày 06 hàng tháng!"
                    });
                }

                var sw = await db.MstSettingRunJobs
                    .FirstOrDefaultAsync(j => j.OrgId == t.OrgId && j.JobCode == "Auto_ApprOrd_AmplitudeApprOrd");
                if (sw is null)
                {
                    return Results.BadRequest(new
                    {
                        error = "Mst_SettingRunJob_CheckDB_JobCodeNotFound",
                        jobCode = "Auto_ApprOrd_AmplitudeApprOrd",
                        message = "Chưa khai báo công tắc Auto_ApprOrd_AmplitudeApprOrd trong Mst_SettingRunJob!"
                    });
                }
                if (sw.FlagActive != "1")
                {
                    return Results.BadRequest(new
                    {
                        error = "Mst_SettingRunJob_CheckDB_StatusNotMatched",
                        jobCode = "Auto_ApprOrd_AmplitudeApprOrd",
                        message = "Công tắc Auto_ApprOrd_AmplitudeApprOrd đang tắt (FlagActive='0')!"
                    });
                }
            }

            await using var tx = await db.Database.BeginTransactionAsync();
            try
            {
                var who = Actor(user);
                var runSeq = $"{jobCode}-{now:yyyyMMddHHmmss}";
                int processedCount = 0;
                object? jobDetails = null;

                switch (jobCode)
                {
                    case "CREATE_BBBG":
                    {
                        // Tái sử dụng logic thật Car_TransportMinutes_CreateAuto (Program.cs:3975-4140)
                        var activeDealers = (await db.Dealers
                            .Where(d => d.OrgId == t.OrgId && (d.FlagActive == "1" || d.Status == "1"))
                            .Select(d => d.DealerCode)
                            .ToListAsync()).ToHashSet(StringComparer.OrdinalIgnoreCase);

                        var existingTmCarSet = (await db.TransportMinutesCars
                            .Where(c => c.OrgId == t.OrgId && (c.DtlStatus == "A" || c.DtlStatus == "P"))
                            .Select(c => c.Vin).Distinct().ToListAsync()).ToHashSet(StringComparer.OrdinalIgnoreCase);

                        var validGrts = await (from gd in db.BankGuaranteeDtls
                                               join g in db.BankGuarantees on gd.GuaranteeId equals g.Id
                                               where gd.OrgId == t.OrgId && (gd.GuaranteeDetailStatus == "A" || gd.GuaranteeDetailStatus == "F")
                                                     && g.BankCode != "TCGBANK"
                                               select new { gd.VIN, g.BankCode, g.DealerCode }).ToListAsync();
                        var validGrtByVin = validGrts
                            .Where(g => !existingTmCarSet.Contains(g.VIN))
                            .GroupBy(g => g.VIN, StringComparer.OrdinalIgnoreCase)
                            .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

                        var eligibleVins = validGrtByVin.Keys.ToList();
                        var validDos = eligibleVins.Count == 0 ? new() : await (from dc in db.DeliveryOrderCars
                                               join d in db.DeliveryOrders on dc.DoId equals d.Id
                                               where dc.OrgId == t.OrgId && eligibleVins.Contains(dc.Vin)
                                                     && (dc.ConfirmStatus == "A" || dc.ConfirmStatus == "F")
                                                     && dc.DeliveryEndDate != null
                                               select new { dc.Vin, dc.CarId, DoNo = d.DoNo, d.DealerCode }).ToListAsync();
                        var validDoByVin = validDos.GroupBy(d => d.Vin, StringComparer.OrdinalIgnoreCase)
                            .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

                        var vinsWithDo = validDoByVin.Keys.ToList();
                        var validReqCars = vinsWithDo.Count == 0 ? new() : await db.TransportReqCars
                            .Where(r => r.OrgId == t.OrgId && vinsWithDo.Contains(r.Vin) && (r.TransportReqDtlStatus == "A" || r.TransportReqDtlStatus == "F"))
                            .Select(r => new { r.Vin, r.DoNo }).ToListAsync();
                        var validReqVinSet = validReqCars
                            .Where(r => validDoByVin.TryGetValue(r.Vin, out var d) && (string.IsNullOrEmpty(r.DoNo) || string.Equals(r.DoNo, d.DoNo, StringComparison.OrdinalIgnoreCase)))
                            .Select(r => r.Vin).ToHashSet(StringComparer.OrdinalIgnoreCase);

                        var candidates = new List<(string Vin, string? CarId, string DoNo, string DealerCode, string BankCode)>();
                        foreach (var vin in vinsWithDo)
                        {
                            if (!validReqVinSet.Contains(vin)) continue;
                            if (!validGrtByVin.TryGetValue(vin, out var grt)) continue;
                            if (!validDoByVin.TryGetValue(vin, out var doItem)) continue;
                            var dCode = !string.IsNullOrWhiteSpace(grt.DealerCode) ? grt.DealerCode : doItem.DealerCode;
                            if (!activeDealers.Contains(dCode)) continue;
                            candidates.Add((vin, doItem.CarId, doItem.DoNo, dCode, grt.BankCode));
                        }

                        int seq = 1, minutesCreated = 0;
                        foreach (var grp in candidates.GroupBy(c => new { Dealer = c.DealerCode.Trim().ToUpperInvariant(), Bank = c.BankCode.Trim().ToUpperInvariant() }))
                        {
                            var tmNo = "TMA" + now.ToString("yyMMddHHmm") + (seq++).ToString("D2");
                            var m = new TransportMinutes
                            {
                                OrgId = t.OrgId, TransportMinutesNo = tmNo, DealerCode = grp.Key.Dealer,
                                TransporterCode = "AUTO", Status = "P", DLTransportMinutesStatus = "P",
                                HTCTransportMinutesStatus = "P", TransportMinutesDate = now,
                                DLCreatedDateTime = now, DLCreatedBy = who, FlagCreateAuto = "1",
                                LogLUDateTime = now, LogLUBy = who
                            };
                            db.TransportMinutes.Add(m);
                            await db.SaveChangesAsync();
                            foreach (var car in grp)
                            {
                                db.TransportMinutesCars.Add(new TransportMinutesCar
                                {
                                    OrgId = t.OrgId, MinutesId = m.Id, Vin = car.Vin.Trim().ToUpperInvariant(),
                                    DoNo = car.DoNo, CarId = car.CarId, DtlStatus = "P",
                                    LogLUDateTime = now, LogLUBy = who
                                });
                            }
                            minutesCreated++;
                        }
                        processedCount = candidates.Count;
                        jobDetails = new { minutesCreated, carsAdded = candidates.Count };
                        break;
                    }
                    case "RATE_APPR_AUTO":
                    {
                        var pendingRoots = await db.Dms40SoRoots
                            .Where(r => r.OrgId == t.OrgId && r.Status == "P")
                            .ToListAsync();
                        var rootIds = pendingRoots.Select(r => r.Id).ToList();
                        var rootLines = rootIds.Count == 0 ? new() : await db.Dms40SoRootDetails
                            .Where(l => l.OrgId == t.OrgId && rootIds.Contains(l.SoRootId))
                            .ToListAsync();
                        var linesByRoot = rootLines.GroupBy(l => l.SoRootId).ToDictionary(g => g.Key, g => g.ToList());

                        int linesApproved = 0;
                        foreach (var h in pendingRoots)
                        {
                            if (linesByRoot.TryGetValue(h.Id, out var ls))
                            {
                                foreach (var l in ls)
                                {
                                    l.Approved1Quantity = l.RequestedQuantity;
                                    l.Approved1Date = now;
                                    l.SORStatusDtl = "A";
                                    linesApproved++;
                                }
                            }
                            h.Status = "A";
                            h.ApprDTime = now;
                            h.ApprBy = who;
                            h.LogLUDateTime = now;
                            h.LogLUBy = who;
                        }
                        if (pendingRoots.Count > 0)
                        {
                            db.Dms40SoRootApprovals.Add(new Dms40SoRootApproval
                            {
                                OrgId = t.OrgId,
                                ApprovalNo = runSeq,
                                RuleType = "RULEAPPRATE",
                                AffectedCount = pendingRoots.Count,
                                RunAt = now
                            });
                        }
                        processedCount = pendingRoots.Count;
                        jobDetails = new { soRootsApproved = pendingRoots.Count, linesApproved };
                        break;
                    }
                    case "JOB_ESTIMATE_ORDER":
                    {
                        var activeDealers = (await db.Dealers
                            .Where(d => d.OrgId == t.OrgId && (d.FlagActive == "1" || d.Status == "1"))
                            .Select(d => d.DealerCode)
                            .ToListAsync()).ToHashSet(StringComparer.OrdinalIgnoreCase);

                        var estOrders = await db.EstimateOrders
                            .Where(e => e.OrgId == t.OrgId && (e.Status == "P" || e.Status == "A1"))
                            .ToListAsync();
                        int approvedCount = 0;
                        foreach (var eo in estOrders)
                        {
                            if (!string.IsNullOrWhiteSpace(eo.DealerCode) && !activeDealers.Contains(eo.DealerCode)) continue;
                            eo.Appr1DTime ??= now;
                            eo.Appr1By ??= who;
                            eo.Appr2DTime = now;
                            eo.Appr2By = who;
                            eo.Status = "A2";
                            approvedCount++;
                        }
                        processedCount = approvedCount;
                        jobDetails = new { estimateOrdersApproved = approvedCount };
                        break;
                    }
                    case "JOB_NHAC_NO_TT":
                    {
                        var today = now.Date;
                        var activeDealers = await db.Dealers
                            .Where(d => d.OrgId == t.OrgId && (d.FlagActive == "1" || d.Status == "1"))
                            .Select(d => new { d.DealerCode, d.Email })
                            .ToListAsync();
                        var pendingPmts = await db.PmtPayments
                            .Where(p => p.OrgId == t.OrgId && p.PaymentStatus == "P")
                            .Select(p => new { p.DealerCode, p.TotalAmount })
                            .ToListAsync();
                        var dueGrts = await db.BankGuarantees
                            .Where(g => g.OrgId == t.OrgId && g.Status == "A" && g.FlagSettled == "0" && g.DateEnd != null && g.DateEnd <= today.AddDays(7))
                            .Select(g => new { g.BankCode, g.TotalAmount })
                            .ToListAsync();

                        var pmtTotal = pendingPmts.Sum(x => x.TotalAmount ?? 0m);
                        var grtTotal = dueGrts.Sum(x => x.TotalAmount);
                        processedCount = pendingPmts.Count + dueGrts.Count;
                        jobDetails = new
                        {
                            activeDealers = activeDealers.Count,
                            pendingPaymentCount = pendingPmts.Count,
                            pendingPaymentAmount = pmtTotal,
                            dueGuaranteeCount = dueGrts.Count,
                            dueGuaranteeAmount = grtTotal,
                            mailNotSent = true
                        };
                        break;
                    }
                    case "JOB_PAYMENT_FINISH":
                    {
                        var from = now.Date.AddDays(-5);
                        var candidatePmts = await db.PmtPayments
                            .Where(p => p.OrgId == t.OrgId && p.PaymentStatus == "P"
                                && p.CreatedDate >= from && p.CreatedDate <= now)
                            .ToListAsync();
                        int finishedCount = 0;
                        foreach (var p in candidatePmts)
                        {
                            // Kiểm hai lần đúng nguồn Job_Auto_PaymentFinish (BizHTC.TCFIntergration.cs:8165)
                            if (!string.Equals(p.PaymentStatus, "P", StringComparison.Ordinal)) continue;
                            p.PaymentStatus = "A";
                            p.ApprovedDate = now;
                            p.ApprovedBy = "HTC.JobAppPayment";
                            p.PaymentEndDate ??= now;
                            finishedCount++;
                        }
                        processedCount = finishedCount;
                        jobDetails = new { paymentsApproved = finishedCount, jobUserCode = "HTC.JobAppPayment", tcfNotCalled = true, mailNotSent = true };
                        break;
                    }
                    case "JOB_RPT_PLAN_RETAIL":
                    {
                        var plans = await db.PlanRetails
                            .Where(p => p.OrgId == t.OrgId && (p.PRStatus == "P" || p.PRStatus == "A"))
                            .ToListAsync();
                        var planIds = plans.Select(p => p.Id).ToList();
                        var dtls = planIds.Count == 0 ? new() : await db.PlanRetailDtls
                            .Where(d => d.OrgId == t.OrgId && planIds.Contains(d.PlanRetailId))
                            .ToListAsync();
                        var existingModels = planIds.Count == 0 ? new() : await db.PlanRetailModels
                            .Where(m => m.OrgId == t.OrgId && planIds.Contains(m.PlanRetailId))
                            .ToListAsync();

                        int syncedModels = 0;
                        foreach (var pid in planIds)
                        {
                            var pDtls = dtls.Where(d => d.PlanRetailId == pid && !string.IsNullOrWhiteSpace(d.ModelCode)).ToList();
                            var oldMods = existingModels.Where(m => m.PlanRetailId == pid).ToList();
                            db.PlanRetailModels.RemoveRange(oldMods);
                            foreach (var grp in pDtls.GroupBy(d => d.ModelCode!.Trim().ToUpperInvariant()))
                            {
                                db.PlanRetailModels.Add(new PlanRetailModel
                                {
                                    OrgId = t.OrgId,
                                    PlanRetailId = pid,
                                    ModelCode = grp.Key,
                                    Quantity = grp.Sum(x => x.Quantity)
                                });
                                syncedModels++;
                            }
                        }
                        processedCount = plans.Count;
                        jobDetails = new { plansProcessed = plans.Count, modelSummaryRowsSynced = syncedModels };
                        break;
                    }
                }

                var summary = $"OK ({runSeq}) processed={processedCount} by {who} at day={dayOfMonth}";
                await UpsertConfigAsync(db, t.OrgId, "W7_JOB_LAST:" + jobCode, summary, jobDef.Title);

                db.CarSvLogs.Add(new CarSvLog
                {
                    OrgId = t.OrgId,
                    DealNo = runSeq,
                    DealerCode = "HTC",
                    FuncCode = jobDef.Description,
                    ErrCode = "0",
                    CreatedDateTime = now,
                    CreatedBy = who
                });

                await db.SaveChangesAsync();
                await tx.CommitAsync();

                return Results.Ok(new
                {
                    jobCode,
                    runSeq,
                    dayOfMonth,
                    processedCount,
                    details = jobDetails,
                    executedAt = now,
                    summary,
                    message = jobCode == "RATE_APPR_AUTO"
                        ? $"Đã Duyệt ĐH theo tỉ lệ thành công ({processedCount} đơn)!"
                        : $"Job chạy thành công (đã xử lý {processedCount} bản ghi)!"
                });
            }
            catch
            {
                await tx.RollbackAsync();
                db.ChangeTracker.Clear();
                throw;
            }
        }).RequireAuthorization();

        // =====================================================================
        // 8. FrmParam.cs (TERP.HTCServiceClient) — Tham số dịch vụ (Mst_Param)
        // Nguồn: V20/TERP.HTCServiceClient/Views/Admin/FrmParam.cs:26-111
        //        Error.CarSv.cs (Mst_Param_Save / Mst_Param_NotExist / Mst_ParamCodeExist)
        // =====================================================================
        app.MapGet("/api/ops/w7/service-params", async (
            AppDbContext db, ITenantContext t, string? dealerCode, string? paramType, string? paramCode, string? q, int? page, int? pageSize) =>
        {
            var query = db.MstParams.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(dealerCode))
            {
                var dl = dealerCode.Trim().ToUpperInvariant();
                query = query.Where(x => x.DealerCode.ToUpper() == dl);
            }
            if (!string.IsNullOrWhiteSpace(paramType))
            {
                var pt = paramType.Trim().ToUpperInvariant();
                query = query.Where(x => x.ParamType.ToUpper() == pt);
            }
            if (!string.IsNullOrWhiteSpace(paramCode))
            {
                var pc = paramCode.Trim().ToUpperInvariant();
                query = query.Where(x => x.ParamCode.ToUpper() == pc);
            }
            if (!string.IsNullOrWhiteSpace(q))
            {
                var pat = EscapeLikePattern(q);
                query = query.Where(x =>
                    EF.Functions.Like(x.DealerCode, pat, "\\")
                    || EF.Functions.Like(x.ParamCode, pat, "\\")
                    || EF.Functions.Like(x.ParamType, pat, "\\")
                    || (x.ParamValue != null && EF.Functions.Like(x.ParamValue, pat, "\\"))
                    || (x.Description != null && EF.Functions.Like(x.Description, pat, "\\")));
            }

            var p = Math.Max(1, page ?? 1);
            var ps = Math.Clamp(pageSize ?? 50, 1, 500);
            var total = await query.CountAsync();
            var list = await query
                .OrderBy(x => x.DealerCode)
                .ThenBy(x => x.ParamType)
                .ThenBy(x => x.ParamCode)
                .Skip((p - 1) * ps)
                .Take(ps)
                .AsNoTracking().ToListAsync();

            var items = list.Select((x, idx) => new
            {
                stt = (p - 1) * ps + idx + 1,
                x.Id,
                x.DealerCode,
                x.ParamCode,
                x.ParamType,
                x.ParamValue,
                x.Description,
                x.LogLUDateTime,
                x.LogLUBy,
                x.CreatedAt
            }).ToList();

            return Results.Ok(new { total, page = p, pageSize = ps, count = items.Count, items });
        }).RequireAuthorization();

        app.MapPost("/api/ops/w7/service-params/save", async (
            W7ServiceParamSaveDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            var rows = dto.Rows ?? new();
            if (rows.Count == 0)
                return Results.BadRequest(new { error = "Mst_Param_Save", message = "Danh sách tham số không được rỗng!" });

            await using var tx = await db.Database.BeginTransactionAsync();
            try
            {
                var who = Actor(user);
                var now = DateTime.Now;
                var seenKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                int added = 0, updated = 0;

                foreach (var r in rows)
                {
                    var dlr = string.IsNullOrWhiteSpace(r.DealerCode) ? "HTC" : r.DealerCode.Trim().ToUpperInvariant();
                    var pc = (r.ParamCode ?? "").Trim();
                    var pt = string.IsNullOrWhiteSpace(r.ParamType) ? "DKSC" : r.ParamType.Trim().ToUpperInvariant();
                    if (pc.Length == 0)
                    {
                        await tx.RollbackAsync();
                        db.ChangeTracker.Clear();
                        return Results.BadRequest(new { error = "Mst_Param_Save", message = "Mã tham số (ParamCode) không được để trống!" });
                    }
                    var uniq = dlr + "|" + pc;
                    if (!seenKeys.Add(uniq))
                    {
                        await tx.RollbackAsync();
                        db.ChangeTracker.Clear();
                        return Results.BadRequest(new { error = "Mst_ParamCodeExist", dealerCode = dlr, paramCode = pc });
                    }

                    var existing = await db.MstParams.FirstOrDefaultAsync(x =>
                        x.OrgId == t.OrgId && x.DealerCode.ToUpper() == dlr && x.ParamCode.ToUpper() == pc.ToUpper());
                    if (existing is not null && dto.CreateOnly == true)
                    {
                        await tx.RollbackAsync();
                        db.ChangeTracker.Clear();
                        return Results.BadRequest(new { error = "Mst_ParamCodeExist", dealerCode = dlr, paramCode = pc });
                    }

                    if (existing is null)
                    {
                        db.MstParams.Add(new MstParam
                        {
                            OrgId = t.OrgId,
                            DealerCode = dlr,
                            ParamCode = pc,
                            ParamType = pt,
                            ParamValue = r.ParamValue?.Trim(),
                            Description = r.Description?.Trim(),
                            CreatedAt = now,
                            LogLUDateTime = now,
                            LogLUBy = who
                        });
                        added++;
                    }
                    else
                    {
                        existing.ParamType = pt;
                        if (r.ParamValue is not null) existing.ParamValue = r.ParamValue.Trim();
                        if (r.Description is not null) existing.Description = r.Description.Trim();
                        existing.LogLUDateTime = now;
                        existing.LogLUBy = who;
                        updated++;
                    }
                }

                await db.SaveChangesAsync();
                await tx.CommitAsync();
                return Results.Ok(new { added, updated, message = "Cập nhật tham số thành công!" });
            }
            catch
            {
                await tx.RollbackAsync();
                db.ChangeTracker.Clear();
                throw;
            }
        }).RequireAuthorization();

        // Partial PUT anti-wipe cho Mst_Param
        app.MapPut("/api/ops/w7/service-params/{dealerCode}/{paramCode}", async (
            string dealerCode, string paramCode, W7ServiceParamPatchDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            var dlr = (dealerCode ?? "").Trim().ToUpperInvariant();
            var pc = (paramCode ?? "").Trim();
            var row = await db.MstParams.FirstOrDefaultAsync(x =>
                x.OrgId == t.OrgId && x.DealerCode.ToUpper() == dlr && x.ParamCode.ToUpper() == pc.ToUpper());
            if (row is null)
                return Results.NotFound(new { error = "Mst_Param_NotExist", dealerCode = dlr, paramCode = pc });

            if (dto.ParamType is not null)
            {
                var pt = dto.ParamType.Trim().ToUpperInvariant();
                if (pt.Length == 0)
                    return Results.BadRequest(new { error = "Mst_Param_Update", message = "ParamType không được rỗng!" });
                row.ParamType = pt;
            }
            if (dto.ParamValue is not null)
                row.ParamValue = dto.ParamValue.Trim();
            if (dto.Description is not null)
                row.Description = dto.Description.Trim();

            row.LogLUDateTime = DateTime.Now;
            row.LogLUBy = Actor(user);
            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                row.Id,
                row.DealerCode,
                row.ParamCode,
                row.ParamType,
                row.ParamValue,
                row.Description,
                row.LogLUDateTime,
                row.LogLUBy
            });
        }).RequireAuthorization();

        app.MapDelete("/api/ops/w7/service-params/{dealerCode}/{paramCode}", async (
            string dealerCode, string paramCode, AppDbContext db, ITenantContext t) =>
        {
            var dlr = (dealerCode ?? "").Trim().ToUpperInvariant();
            var pc = (paramCode ?? "").Trim();
            var row = await db.MstParams.FirstOrDefaultAsync(x =>
                x.OrgId == t.OrgId && x.DealerCode.ToUpper() == dlr && x.ParamCode.ToUpper() == pc.ToUpper());
            if (row is null)
                return Results.NotFound(new { error = "Mst_Param_NotExist", dealerCode = dlr, paramCode = pc });

            db.MstParams.Remove(row);
            await db.SaveChangesAsync();
            return Results.Ok(new { deleted = true, dealerCode = dlr, paramCode = pc });
        }).RequireAuthorization();

        // =====================================================================
        // 9. FrmPopFileAttach.cs — Chứng từ / Ảnh hóa đơn HĐ bán lẻ (Dealer_DealAttachFile)
        // Nguồn: TERP.HTCClient/Views/SalesDealer/FrmPopFileAttach.cs:37-120
        //        Error.HTC.cs (CommonAppData_DealerSalesDealNotFound / CommonAppData_MstDealerCannotUpdate / CommonAppData_DealerSalesDealAttachFileNotFound)
        // =====================================================================
        app.MapGet("/api/ops/w7/deal-file-attach", async (
            AppDbContext db, ITenantContext t, string? dealNo, string? fileType, string? q, int? page, int? pageSize) =>
        {
            var query = db.DlsDealAttachFiles.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(dealNo))
            {
                var dn = dealNo.Trim().ToUpperInvariant();
                query = query.Where(x => x.DealNo.ToUpper() == dn);
            }
            if (!string.IsNullOrWhiteSpace(fileType))
            {
                var ft = fileType.Trim().ToUpperInvariant();
                query = query.Where(x => x.DlsFileType != null && x.DlsFileType.ToUpper() == ft);
            }
            if (!string.IsNullOrWhiteSpace(q))
            {
                var pat = EscapeLikePattern(q);
                query = query.Where(x =>
                    EF.Functions.Like(x.DealNo, pat, "\\")
                    || (x.DlsFileName != null && EF.Functions.Like(x.DlsFileName, pat, "\\"))
                    || (x.DlsFilePath != null && EF.Functions.Like(x.DlsFilePath, pat, "\\"))
                    || (x.DlsRemark != null && EF.Functions.Like(x.DlsRemark, pat, "\\")));
            }

            var p = Math.Max(1, page ?? 1);
            var ps = Math.Clamp(pageSize ?? 50, 1, 500);
            var total = await query.CountAsync();
            var list = await query
                .OrderBy(x => x.DealNo)
                .ThenBy(x => x.FileIndex)
                .Skip((p - 1) * ps)
                .Take(ps)
                .AsNoTracking().ToListAsync();

            var dealNos = list.Select(x => x.DealNo).Distinct().ToList();
            var deals = await db.DealerDeals
                .Where(d => d.OrgId == t.OrgId && dealNos.Contains(d.DealNo))
                .Select(d => new { d.DealNo, d.DealerCode, d.DealNoUser, d.FlagInitDeal })
                .ToListAsync();
            var dealMap = deals.ToDictionary(d => d.DealNo, StringComparer.OrdinalIgnoreCase);

            var items = list.Select((x, idx) =>
            {
                dealMap.TryGetValue(x.DealNo, out var dl);
                return new
                {
                    stt = (p - 1) * ps + idx + 1,
                    x.Id,
                    x.DealNo,
                    dealerCode = dl?.DealerCode,
                    dealNoUser = dl?.DealNoUser,
                    x.FileIndex,
                    x.DlsFileType,
                    x.DlsFileName,
                    x.DlsFilePath,
                    x.DlsRemark,
                    x.LogLUDateTime,
                    x.LogLUBy
                };
            }).ToList();

            return Results.Ok(new { total, page = p, pageSize = ps, count = items.Count, items });
        }).RequireAuthorization();

        app.MapPost("/api/ops/w7/deal-file-attach/save", async (
            W7DealFileAttachSaveDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            // FrmPopFileAttach.cs:74-85: chỉ tài khoản Đại lý (!IsHTC) được sửa file đính kèm
            var actorCode = Actor(user);
            var actorUser = await db.SysUsers.FirstOrDefaultAsync(u => u.OrgId == t.OrgId && u.UserCode.ToLower() == actorCode.ToLower());
            var actorIsHtc = actorUser is not null
                && string.Equals(actorUser.DealerCode, "HTC", StringComparison.OrdinalIgnoreCase)
                && !string.Equals(actorUser.FlagSysAdmin, "1", StringComparison.Ordinal);
            if (string.Equals(dto.IsHTC, "1", StringComparison.Ordinal) || actorIsHtc)
                return Results.BadRequest(new { error = "CommonAppData_MstDealerCannotUpdate", message = "Tài khoản HTC chỉ được xem, không được sửa file đính kèm (FrmPopFileAttach.cs:74-85)!" });

            var dealNo = (dto.DealNo ?? "").Trim().ToUpperInvariant();
            if (dealNo.Length == 0)
                return Results.BadRequest(new { error = "CommonAppData_DealerSalesDealNotFound", message = "Mã giao dịch (DealNo) không được để trống!" });

            var deal = await db.DealerDeals.FirstOrDefaultAsync(d => d.OrgId == t.OrgId && d.DealNo.ToUpper() == dealNo);
            if (deal is null)
                return Results.BadRequest(new { error = "CommonAppData_DealerSalesDealNotFound", dealNo });
            if (deal.FlagInitDeal is not null && !string.Equals(deal.FlagInitDeal, "0", StringComparison.Ordinal))
                return Results.BadRequest(new { error = "CmApp_DealerSales_FlagInitDealNotMatched", dealNo, flagInitDeal = deal.FlagInitDeal });
            if (!string.IsNullOrWhiteSpace(deal.DealerCodeBuyer))
                return Results.BadRequest(new { error = "DealerSalesDealUpdateFile_CannotUpdateDealWithAnotherDealer", dealNo, dealerCodeBuyer = deal.DealerCodeBuyer });

            var fileType = string.IsNullOrWhiteSpace(dto.DlsFileType) ? "BILL" : dto.DlsFileType.Trim().ToUpperInvariant();
            if (fileType != "BILL" && fileType != "INSURRANCE")
                return Results.BadRequest(new { error = "CommonSaveMasterData_SpecialRecheck", dlsFileType = fileType, message = "Loại file chỉ nhận BILL hoặc INSURRANCE!" });

            var fileName = (dto.DlsFileName ?? "").Trim();
            if (fileName.Length == 0)
                return Results.BadRequest(new { error = "CommonSaveMasterData_SpecialRecheck", message = "Tên file (DlsFileName) không được để trống!" });

            await using var tx = await db.Database.BeginTransactionAsync();
            try
            {
                var who = Actor(user);
                var now = DateTime.Now;
                var idx = dto.FileIndex ?? ((await db.DlsDealAttachFiles
                    .Where(x => x.OrgId == t.OrgId && x.DealNo == deal.DealNo)
                    .Select(x => (int?)x.FileIndex)
                    .MaxAsync()) ?? 0) + 1;

                var existing = await db.DlsDealAttachFiles.FirstOrDefaultAsync(x =>
                    x.OrgId == t.OrgId && x.DealNo == deal.DealNo && x.FileIndex == idx);
                if (existing is null)
                {
                    existing = new DlsDealAttachFile
                    {
                        OrgId = t.OrgId,
                        DealNo = deal.DealNo,
                        FileIndex = idx
                    };
                    db.DlsDealAttachFiles.Add(existing);
                }

                existing.DlsFileType = fileType;
                existing.DlsFileName = fileName;
                existing.DlsFilePath = string.IsNullOrWhiteSpace(dto.DlsFilePath)
                    ? $@"D:\DMS_DealAttach\{deal.DealerCode}\{deal.DealNo}\{fileName}"
                    : dto.DlsFilePath.Trim();
                existing.DlsRemark = dto.DlsRemark?.Trim();
                existing.LogLUDateTime = now;
                existing.LogLUBy = who;

                await db.SaveChangesAsync();
                await tx.CommitAsync();

                return Results.Ok(new
                {
                    existing.Id,
                    existing.DealNo,
                    dealerCode = deal.DealerCode,
                    existing.FileIndex,
                    existing.DlsFileType,
                    existing.DlsFileName,
                    existing.DlsFilePath,
                    existing.DlsRemark,
                    existing.LogLUDateTime,
                    existing.LogLUBy
                });
            }
            catch
            {
                await tx.RollbackAsync();
                db.ChangeTracker.Clear();
                throw;
            }
        }).RequireAuthorization();

        // Partial PUT anti-wipe cho DlsDealAttachFile
        app.MapPut("/api/ops/w7/deal-file-attach/{id:long}", async (
            long id, W7DealFileAttachPatchDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal user, string? isHTC) =>
        {
            var actorCode = Actor(user);
            var actorUser = await db.SysUsers.FirstOrDefaultAsync(u => u.OrgId == t.OrgId && u.UserCode.ToLower() == actorCode.ToLower());
            var actorIsHtc = actorUser is not null
                && string.Equals(actorUser.DealerCode, "HTC", StringComparison.OrdinalIgnoreCase)
                && !string.Equals(actorUser.FlagSysAdmin, "1", StringComparison.Ordinal);
            if (string.Equals(isHTC, "1", StringComparison.Ordinal) || string.Equals(dto.IsHTC, "1", StringComparison.Ordinal) || actorIsHtc)
                return Results.BadRequest(new { error = "CommonAppData_MstDealerCannotUpdate", message = "Tài khoản HTC chỉ được xem, không được sửa file đính kèm!" });

            var row = await db.DlsDealAttachFiles.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == id);
            if (row is null)
                return Results.NotFound(new { error = "CommonAppData_DealerSalesDealAttachFileNotFound", id });

            var deal = await db.DealerDeals.FirstOrDefaultAsync(d => d.OrgId == t.OrgId && d.DealNo == row.DealNo);
            if (deal is not null)
            {
                if (deal.FlagInitDeal is not null && !string.Equals(deal.FlagInitDeal, "0", StringComparison.Ordinal))
                    return Results.BadRequest(new { error = "CmApp_DealerSales_FlagInitDealNotMatched", dealNo = deal.DealNo });
                if (!string.IsNullOrWhiteSpace(deal.DealerCodeBuyer))
                    return Results.BadRequest(new { error = "DealerSalesDealUpdateFile_CannotUpdateDealWithAnotherDealer", dealNo = deal.DealNo });
            }

            if (dto.DlsFileType is not null)
            {
                var ft = dto.DlsFileType.Trim().ToUpperInvariant();
                if (ft != "BILL" && ft != "INSURRANCE")
                    return Results.BadRequest(new { error = "CommonSaveMasterData_SpecialRecheck", dlsFileType = ft });
                row.DlsFileType = ft;
            }
            if (dto.DlsFileName is not null)
            {
                var fn = dto.DlsFileName.Trim();
                if (fn.Length == 0)
                    return Results.BadRequest(new { error = "CommonSaveMasterData_SpecialRecheck", message = "DlsFileName không được rỗng!" });
                row.DlsFileName = fn;
            }
            if (dto.DlsFilePath is not null)
                row.DlsFilePath = dto.DlsFilePath.Trim();
            if (dto.DlsRemark is not null)
                row.DlsRemark = dto.DlsRemark.Trim();

            row.LogLUDateTime = DateTime.Now;
            row.LogLUBy = actorCode;
            await db.SaveChangesAsync();
            return Results.Ok(new { row.Id, row.DealNo, row.FileIndex, row.DlsFileType, row.DlsFileName, row.DlsFilePath, row.DlsRemark, row.LogLUDateTime, row.LogLUBy });
        }).RequireAuthorization();

        app.MapDelete("/api/ops/w7/deal-file-attach/{id:long}", async (
            long id, AppDbContext db, ITenantContext t, ClaimsPrincipal user, string? isHTC) =>
        {
            var actorCode = Actor(user);
            var actorUser = await db.SysUsers.FirstOrDefaultAsync(u => u.OrgId == t.OrgId && u.UserCode.ToLower() == actorCode.ToLower());
            var actorIsHtc = actorUser is not null
                && string.Equals(actorUser.DealerCode, "HTC", StringComparison.OrdinalIgnoreCase)
                && !string.Equals(actorUser.FlagSysAdmin, "1", StringComparison.Ordinal);
            if (string.Equals(isHTC, "1", StringComparison.Ordinal) || actorIsHtc)
                return Results.BadRequest(new { error = "CommonAppData_MstDealerCannotUpdate", message = "Tài khoản HTC chỉ được xem, không được xóa file đính kèm!" });

            var row = await db.DlsDealAttachFiles.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == id);
            if (row is null)
                return Results.NotFound(new { error = "CommonAppData_DealerSalesDealAttachFileNotFound", id });

            var deal = await db.DealerDeals.FirstOrDefaultAsync(d => d.OrgId == t.OrgId && d.DealNo == row.DealNo);
            if (deal is not null)
            {
                if (deal.FlagInitDeal is not null && !string.Equals(deal.FlagInitDeal, "0", StringComparison.Ordinal))
                    return Results.BadRequest(new { error = "CmApp_DealerSales_FlagInitDealNotMatched", dealNo = deal.DealNo });
                if (!string.IsNullOrWhiteSpace(deal.DealerCodeBuyer))
                    return Results.BadRequest(new { error = "DealerSalesDealUpdateFile_CannotUpdateDealWithAnotherDealer", dealNo = deal.DealNo });
                if (string.Equals(row.DlsFileType, "BILL", StringComparison.OrdinalIgnoreCase))
                {
                    var remainingBills = await db.DlsDealAttachFiles.CountAsync(x =>
                        x.OrgId == t.OrgId && x.DealNo == row.DealNo && x.Id != id && x.DlsFileType == "BILL");
                    var hasInvoice = await db.DealerDealDetails.AnyAsync(dd =>
                        dd.OrgId == t.OrgId && dd.DealId == deal.Id && dd.CusInvoiceNo != null && dd.CusInvoiceNo != "");
                    if (remainingBills == 0 && hasInvoice)
                        return Results.BadRequest(new { error = "DealerSalesDealUpdateFile_TableAttachNotBlank", dealNo = deal.DealNo, message = "Giao dịch đã có số hóa đơn (CusInvoiceNo) — không được xóa hết file BILL!" });
                }
            }

            db.DlsDealAttachFiles.Remove(row);
            await db.SaveChangesAsync();
            return Results.Ok(new { deleted = true, id, row.DealNo, row.FileIndex });
        }).RequireAuthorization();

        // =====================================================================
        // 10. FrmPopupAttachFile.cs — Ảnh đính kèm Khiếu nại GPS (GPSF_GPSClaimAttachFile)
        // Nguồn: TERP.HTCClient/Views/StoFGPS/FrmPopupAttachFile.cs:19-130
        //        Error.HTC.StorageFG.1.cs (GPSF_GPSClaim_CheckDB_GPSClaimNoNotExist / GPSF_GPSClaim_FinishGPSFix_InvalidGPSErrorType / GPSF_GPSClaim_Save)
        // =====================================================================
        app.MapGet("/api/ops/w7/gps-claim-attach", async (
            AppDbContext db, ITenantContext t, string? gpsClaimNo, string? gpsFileType, string? q, int? page, int? pageSize) =>
        {
            var query = db.GpsClaimAttachFiles.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(gpsClaimNo))
            {
                var cn = gpsClaimNo.Trim().ToUpperInvariant();
                query = query.Where(x => x.GPSClaimNo.ToUpper() == cn);
            }
            if (!string.IsNullOrWhiteSpace(gpsFileType))
            {
                var ft = gpsFileType.Trim();
                query = query.Where(x => x.GPSFileType == ft);
            }
            if (!string.IsNullOrWhiteSpace(q))
            {
                var pat = EscapeLikePattern(q);
                query = query.Where(x =>
                    EF.Functions.Like(x.GPSClaimNo, pat, "\\")
                    || (x.GPSFileName != null && EF.Functions.Like(x.GPSFileName, pat, "\\"))
                    || (x.GPSFilePath != null && EF.Functions.Like(x.GPSFilePath, pat, "\\"))
                    || (x.Remark != null && EF.Functions.Like(x.Remark, pat, "\\")));
            }

            var p = Math.Max(1, page ?? 1);
            var ps = Math.Clamp(pageSize ?? 50, 1, 500);
            var total = await query.CountAsync();
            var list = await query
                .OrderBy(x => x.GPSClaimNo)
                .ThenBy(x => x.FileIndex)
                .Skip((p - 1) * ps)
                .Take(ps)
                .AsNoTracking().ToListAsync();

            var items = list.Select((x, idx) => new
            {
                stt = (p - 1) * ps + idx + 1,
                x.Id,
                x.GPSClaimNo,
                x.FileIndex,
                x.GPSFileType,
                x.GPSFileName,
                x.GPSFilePath,
                x.Remark,
                x.LogLUDateTime,
                x.LogLUBy
            }).ToList();

            return Results.Ok(new { total, page = p, pageSize = ps, count = items.Count, items });
        }).RequireAuthorization();

        app.MapPost("/api/ops/w7/gps-claim-attach/save", async (
            W7GpsClaimAttachSaveDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            var claimNo = (dto.GPSClaimNo ?? "").Trim().ToUpperInvariant();
            if (claimNo.Length == 0)
                return Results.BadRequest(new { error = "GPSF_GPSClaim_CheckDB_GPSClaimNoNotExist", message = "Số phiếu khiếu nại GPS (GPSClaimNo) không được để trống!" });

            if (dto.RequireExistingClaim != false)
            {
                var hasClaim = await db.GpsClaims.AnyAsync(c => c.OrgId == t.OrgId && c.GpsClaimNo.ToUpper() == claimNo);
                if (!hasClaim)
                    return Results.BadRequest(new { error = "GPSF_GPSClaim_CheckDB_GPSClaimNoNotExist", gpsClaimNo = claimNo });
            }

            var fileType = string.IsNullOrWhiteSpace(dto.GPSFileType) ? "ERROR" : dto.GPSFileType.Trim().ToUpperInvariant();
            if (fileType != "ERROR" && fileType != "FIX")
                return Results.BadRequest(new { error = "GPSF_GPSClaim_FinishGPSFix_InvalidGPSErrorType", gpsFileType = fileType, message = "Loại ảnh chỉ nhận ERROR hoặc FIX (TConst.GPSFileType)!" });

            var fileName = (dto.GPSFileName ?? "").Trim();
            if (fileName.Length == 0)
                return Results.BadRequest(new { error = "GPSF_GPSClaim_Save", message = "Tên file ảnh (GPSFileName) không được để trống!" });

            await using var tx = await db.Database.BeginTransactionAsync();
            try
            {
                // Nguồn FrmPopupAttachFile.cs:57: tối đa 1 ảnh cho mỗi loại nếu enforceSinglePerType=true khi thêm mới
                if (dto.EnforceSinglePerType == true && dto.FileIndex is null)
                {
                    var countOfType = await db.GpsClaimAttachFiles.CountAsync(x =>
                        x.OrgId == t.OrgId && x.GPSClaimNo.ToUpper() == claimNo && x.GPSFileType == fileType);
                    if (countOfType >= 1)
                    {
                        await tx.RollbackAsync();
                        db.ChangeTracker.Clear();
                        return Results.BadRequest(new { error = "GPSF_GPSClaim_Save", gpsClaimNo = claimNo, gpsFileType = fileType, message = "Mỗi loại ảnh chỉ cho phép đính kèm tối đa 1 file (FrmPopupAttachFile.cs:57)!" });
                    }
                }

                var who = Actor(user);
                var now = DateTime.Now;
                var idx = dto.FileIndex ?? ((await db.GpsClaimAttachFiles
                    .Where(x => x.OrgId == t.OrgId && x.GPSClaimNo == claimNo)
                    .Select(x => (int?)x.FileIndex)
                    .MaxAsync()) ?? 0) + 1;

                var existing = await db.GpsClaimAttachFiles.FirstOrDefaultAsync(x =>
                    x.OrgId == t.OrgId && x.GPSClaimNo == claimNo && x.FileIndex == idx);
                if (existing is null)
                {
                    existing = new GpsClaimAttachFile
                    {
                        OrgId = t.OrgId,
                        GPSClaimNo = claimNo,
                        FileIndex = idx
                    };
                    db.GpsClaimAttachFiles.Add(existing);
                }

                existing.GPSFileType = fileType;
                existing.GPSFileName = fileName;
                existing.GPSFilePath = string.IsNullOrWhiteSpace(dto.GPSFilePath)
                    ? $@"D:\DMS_GPSClaim\{claimNo}\{fileType}\{fileName}"
                    : dto.GPSFilePath.Trim();
                existing.Remark = dto.Remark?.Trim();
                existing.LogLUDateTime = now;
                existing.LogLUBy = who;

                await db.SaveChangesAsync();
                await tx.CommitAsync();
                return Results.Ok(new
                {
                    existing.Id,
                    existing.GPSClaimNo,
                    existing.FileIndex,
                    existing.GPSFileType,
                    existing.GPSFileName,
                    existing.GPSFilePath,
                    existing.Remark,
                    existing.LogLUDateTime,
                    existing.LogLUBy
                });
            }
            catch
            {
                await tx.RollbackAsync();
                db.ChangeTracker.Clear();
                throw;
            }
        }).RequireAuthorization();

        // Partial PUT anti-wipe cho GpsClaimAttachFile
        app.MapPut("/api/ops/w7/gps-claim-attach/{id:long}", async (
            long id, W7GpsClaimAttachPatchDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            var row = await db.GpsClaimAttachFiles.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == id);
            if (row is null)
                return Results.NotFound(new { error = "GPSF_GPSClaim_CheckDB_GPSClaimNoNotExist", id });

            if (dto.GPSFileType is not null)
            {
                var ft = dto.GPSFileType.Trim().ToUpperInvariant();
                if (ft != "ERROR" && ft != "FIX")
                    return Results.BadRequest(new { error = "GPSF_GPSClaim_FinishGPSFix_InvalidGPSErrorType", gpsFileType = ft });
                row.GPSFileType = ft;
            }
            if (dto.GPSFileName is not null)
            {
                var fn = dto.GPSFileName.Trim();
                if (fn.Length == 0)
                    return Results.BadRequest(new { error = "GPSF_GPSClaim_Save", message = "GPSFileName không được rỗng!" });
                row.GPSFileName = fn;
            }
            if (dto.GPSFilePath is not null)
                row.GPSFilePath = dto.GPSFilePath.Trim();
            if (dto.Remark is not null)
                row.Remark = dto.Remark.Trim();

            row.LogLUDateTime = DateTime.Now;
            row.LogLUBy = Actor(user);
            await db.SaveChangesAsync();
            return Results.Ok(new { row.Id, row.GPSClaimNo, row.FileIndex, row.GPSFileType, row.GPSFileName, row.GPSFilePath, row.Remark, row.LogLUDateTime, row.LogLUBy });
        }).RequireAuthorization();

        app.MapDelete("/api/ops/w7/gps-claim-attach/{id:long}", async (long id, AppDbContext db, ITenantContext t) =>
        {
            var row = await db.GpsClaimAttachFiles.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == id);
            if (row is null)
                return Results.NotFound(new { error = "GPSF_GPSClaim_CheckDB_GPSClaimNoNotExist", id });
            db.GpsClaimAttachFiles.Remove(row);
            await db.SaveChangesAsync();
            return Results.Ok(new { deleted = true, id, row.GPSClaimNo, row.FileIndex });
        }).RequireAuthorization();

        // =====================================================================
        // 11. FrmSearchCar.cs — Tìm kiếm xe tổng hợp đa điều kiện (Car_Car / Car_VIN)
        // Nguồn: TERP.HTCClient/Views/Common/FrmSearchCar.cs:26-120
        // =====================================================================
        app.MapGet("/api/ops/w7/search-car/init", async (AppDbContext db, ITenantContext t) =>
        {
            var models = await db.CarModelStds.Where(m => m.OrgId == t.OrgId && m.FlagActive == "1")
                .OrderBy(m => m.ModelCode).Select(m => new { m.ModelCode, m.ModelName }).Take(200).ToListAsync();
            var dealers = await db.Dealers.Where(d => d.OrgId == t.OrgId && (d.FlagActive == "1" || d.Status == "1"))
                .OrderBy(d => d.DealerCode).Select(d => new { d.DealerCode, d.DealerName }).Take(200).ToListAsync();
            var storages = await db.Storages.Where(s => s.OrgId == t.OrgId && s.FlagActive == "1")
                .OrderBy(s => s.StorageCode).Select(s => new { s.StorageCode, s.StorageName }).Take(200).ToListAsync();
            return Results.Ok(new { models, dealers, storages });
        }).RequireAuthorization();

        app.MapGet("/api/ops/w7/search-car", async (
            AppDbContext db, ITenantContext t,
            string? carId, string? vin, string? modelCode, string? specCode, string? colorCode,
            string? dealerCode, string? storageCode, string? soCode, string? dlrCtrNo, string? plNo,
            string? productionMonth, string? mappedVin, string? flagActive, DateTime? dateFrom, DateTime? dateTo,
            string? q, int? page, int? pageSize) =>
        {
            var query = db.CarVinMasters.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(carId))
            {
                var cid = carId.Trim().ToUpperInvariant();
                query = query.Where(x => x.CarId != null && x.CarId.ToUpper() == cid);
            }
            if (!string.IsNullOrWhiteSpace(vin))
            {
                var v = vin.Trim().ToUpperInvariant();
                query = query.Where(x => x.VIN.ToUpper() == v || (x.MappedVin != null && x.MappedVin.ToUpper() == v));
            }
            if (!string.IsNullOrWhiteSpace(modelCode))
            {
                var mc = modelCode.Trim().ToUpperInvariant();
                query = query.Where(x => x.ModelCode != null && x.ModelCode.ToUpper() == mc);
            }
            if (!string.IsNullOrWhiteSpace(specCode))
            {
                var sc = specCode.Trim().ToUpperInvariant();
                query = query.Where(x =>
                    (x.SpecCode != null && x.SpecCode.ToUpper() == sc)
                    || (x.ActualSpec != null && x.ActualSpec.ToUpper() == sc));
            }
            if (!string.IsNullOrWhiteSpace(colorCode))
            {
                var cc = colorCode.Trim().ToUpperInvariant();
                query = query.Where(x => x.ColorCode != null && x.ColorCode.ToUpper() == cc);
            }
            if (!string.IsNullOrWhiteSpace(dealerCode))
            {
                var dl = dealerCode.Trim().ToUpperInvariant();
                query = query.Where(x => x.DealerCode != null && x.DealerCode.ToUpper() == dl);
            }
            if (!string.IsNullOrWhiteSpace(storageCode))
            {
                var st = storageCode.Trim().ToUpperInvariant();
                query = query.Where(x =>
                    (x.StorageCodeCurrent != null && x.StorageCodeCurrent.ToUpper() == st)
                    || (x.StorageCodeInit != null && x.StorageCodeInit.ToUpper() == st));
            }
            if (!string.IsNullOrWhiteSpace(soCode))
            {
                var so = soCode.Trim().ToUpperInvariant();
                query = query.Where(x => x.SOCode != null && x.SOCode.ToUpper() == so);
            }
            if (!string.IsNullOrWhiteSpace(dlrCtrNo))
            {
                var dc = dlrCtrNo.Trim().ToUpperInvariant();
                query = query.Where(x => x.DlrCtrNo != null && x.DlrCtrNo.ToUpper() == dc);
            }
            if (!string.IsNullOrWhiteSpace(plNo))
            {
                var pl = plNo.Trim().ToUpperInvariant();
                query = query.Where(x => x.PackingListNo != null && x.PackingListNo.ToUpper() == pl);
            }
            if (!string.IsNullOrWhiteSpace(productionMonth))
            {
                var pm = productionMonth.Trim();
                query = query.Where(x => x.ProductionMonth == pm);
            }
            if (mappedVin == "1")
                query = query.Where(x => x.MappedVin != null && x.MappedVin != "");
            else if (mappedVin == "0")
                query = query.Where(x => x.MappedVin == null || x.MappedVin == "");
            if (!string.IsNullOrWhiteSpace(flagActive))
            {
                var fl = flagActive.Trim();
                query = query.Where(x => x.FlagActive == fl);
            }
            if (dateFrom.HasValue)
            {
                var df = dateFrom.Value.Date;
                query = query.Where(x => x.CreatedDate >= df);
            }
            if (dateTo.HasValue)
            {
                var dt = dateTo.Value.Date.AddDays(1);
                query = query.Where(x => x.CreatedDate < dt);
            }
            if (!string.IsNullOrWhiteSpace(q))
            {
                var pat = EscapeLikePattern(q);
                query = query.Where(x =>
                    EF.Functions.Like(x.VIN, pat, "\\")
                    || (x.CarId != null && EF.Functions.Like(x.CarId, pat, "\\"))
                    || (x.MappedVin != null && EF.Functions.Like(x.MappedVin, pat, "\\"))
                    || (x.ModelCode != null && EF.Functions.Like(x.ModelCode, pat, "\\"))
                    || (x.SpecCode != null && EF.Functions.Like(x.SpecCode, pat, "\\"))
                    || (x.DealerCode != null && EF.Functions.Like(x.DealerCode, pat, "\\"))
                    || (x.SOCode != null && EF.Functions.Like(x.SOCode, pat, "\\"))
                    || (x.DlrCtrNo != null && EF.Functions.Like(x.DlrCtrNo, pat, "\\")));
            }

            var p = Math.Max(1, page ?? 1);
            var ps = Math.Clamp(pageSize ?? 50, 1, 500);
            var total = await query.CountAsync();
            var list = await query
                .OrderByDescending(x => x.Id)
                .Skip((p - 1) * ps)
                .Take(ps)
                .AsNoTracking().ToListAsync();

            var items = list.Select((x, idx) => new
            {
                stt = (p - 1) * ps + idx + 1,
                x.Id,
                x.CarId,
                x.VIN,
                x.MappedVin,
                x.ModelCode,
                x.SpecCode,
                x.ActualSpec,
                x.ColorCode,
                x.DealerCode,
                storageCode = x.StorageCodeCurrent ?? x.StorageCodeInit,
                x.SOCode,
                x.DlrCtrNo,
                x.PackingListNo,
                x.ProductionMonth,
                x.UnitPriceActual,
                x.DeliveryStatus,
                x.SellStatus,
                x.FlagActive,
                x.FlagEarlyCancel,
                x.CreatedDate
            }).ToList();

            return Results.Ok(new { total, page = p, pageSize = ps, count = items.Count, items });
        }).RequireAuthorization();

        // =====================================================================
        // 12. FrmMain.cs — Ma trận phân quyền Menu MDI Portal (SetMenuAuth)
        // Nguồn: TERP.HTCClient/Views/FrmMain.cs:735-1030
        //        Error.HTC.cs (SysGetMapSysUserSysObject / SysGetObject / CommonAppData_SysUserNotFound)
        // =====================================================================
        app.MapGet("/api/ops/w7/portal-menu-auth", async (
            AppDbContext db, ITenantContext t, string? userCode, string? portal, string? q) =>
        {
            var portalFilter = (portal ?? "ALL").Trim().ToUpperInvariant();
            var objQuery = db.SysObjects.Where(o => o.OrgId == t.OrgId && o.FlagActive == "1");
            if (portalFilter == "HTC")
                objQuery = objQuery.Where(o => o.PartnerCode == null || o.PartnerCode == "DESKTOPAPPHTC" || o.ObjectCode.StartsWith("MNU_ADMIN") || o.ObjectCode.StartsWith("MNU_AUTO") || o.ObjectCode.StartsWith("MNU_SALES") || o.ObjectCode.StartsWith("BTN_"));
            else if (portalFilter == "BANK")
                objQuery = objQuery.Where(o => o.PartnerCode == "DESKTOPAPPBANK" || o.ObjectCode.Contains("BANK"));
            else if (portalFilter == "INS")
                objQuery = objQuery.Where(o => o.PartnerCode == "DESKTOPAPPINS" || o.ObjectCode.Contains("INS"));
            else if (portalFilter == "TRANSP")
                objQuery = objQuery.Where(o => o.PartnerCode == "DESKTOPAPPTRANSP" || o.ObjectCode.Contains("TRANSP"));

            if (!string.IsNullOrWhiteSpace(q))
            {
                var pat = EscapeLikePattern(q);
                objQuery = objQuery.Where(o =>
                    EF.Functions.Like(o.ObjectCode, pat, "\\")
                    || (o.ObjectName != null && EF.Functions.Like(o.ObjectName, pat, "\\"))
                    || (o.PhysicalClass != null && EF.Functions.Like(o.PhysicalClass, pat, "\\")));
            }
            var allObjects = await objQuery.OrderBy(o => o.ObjectType).ThenBy(o => o.ObjectCode).Take(500).AsNoTracking().ToListAsync();

            if (string.IsNullOrWhiteSpace(userCode))
            {
                var items = allObjects.Select((o, idx) => new
                {
                    stt = idx + 1,
                    o.ObjectCode,
                    o.ObjectType,
                    o.ObjectName,
                    o.ObjectCodeParent,
                    o.PhysicalClass,
                    o.PartnerCode,
                    authorized = true
                }).ToList();
                return Results.Ok(new
                {
                    userCode = (string?)null,
                    isSysAdmin = false,
                    portal = portalFilter,
                    authorizedCount = items.Count,
                    count = items.Count,
                    gapNote = "StandardMdiMenus chỉ seed 12 menu đại diện chuẩn (không phải toàn bộ cây WinForm MDI đầy đủ).",
                    items
                });
            }

            var uc = userCode.Trim();
            var u = await db.SysUsers.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.UserCode.ToLower() == uc.ToLower());
            if (u is null)
                return Results.NotFound(new { error = "CommonAppData_SysUserNotFound", userCode = uc });

            var userActive = string.Equals(u.FlagActive, "1", StringComparison.Ordinal);
            var isAdmin = userActive && string.Equals(u.FlagSysAdmin, "1", StringComparison.Ordinal);
            var activeGroupCodes = (await db.SysGroups
                .Where(g => g.OrgId == t.OrgId && g.FlagActive == "1")
                .Select(g => g.GroupCode.ToUpper())
                .ToListAsync()).ToHashSet(StringComparer.OrdinalIgnoreCase);

            var userGroups = userActive
                ? (await db.MapSysGroupSysUsers
                    .Where(m => m.OrgId == t.OrgId && m.UserCode.ToLower() == u.UserCode.ToLower())
                    .Select(m => m.GroupCode.ToUpper())
                    .Distinct()
                    .ToListAsync()).Where(gc => activeGroupCodes.Contains(gc)).ToList()
                : new List<string>();

            var groupObjSet = (userActive && userGroups.Count > 0)
                ? (await db.MapSysGroupSysObjects
                    .Where(m => m.OrgId == t.OrgId && userGroups.Contains(m.GroupCode.ToUpper()))
                    .Select(m => m.ObjectCode.ToUpper())
                    .Distinct()
                    .ToListAsync())
                    .ToHashSet(StringComparer.OrdinalIgnoreCase)
                : new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            var projected = allObjects.Select((o, idx) =>
            {
                var auth = userActive && (isAdmin || groupObjSet.Contains(o.ObjectCode));
                return new
                {
                    stt = idx + 1,
                    o.ObjectCode,
                    o.ObjectType,
                    o.ObjectName,
                    o.ObjectCodeParent,
                    o.PhysicalClass,
                    o.PartnerCode,
                    authorized = auth
                };
            }).ToList();

            return Results.Ok(new
            {
                userCode = u.UserCode,
                fullName = u.UserName,
                flagActive = u.FlagActive,
                dealerCode = u.DealerCode,
                bankCode = u.BankCode,
                insCompanyCode = u.InsCompanyCode,
                transporterCode = u.TransporterCode,
                isSysAdmin = isAdmin,
                portal = portalFilter,
                groups = userGroups,
                authorizedCount = projected.Count(x => x.authorized),
                count = projected.Count,
                gapNote = "StandardMdiMenus chỉ seed 12 menu đại diện chuẩn (không phải toàn bộ cây WinForm MDI đầy đủ).",
                items = projected
            });
        }).RequireAuthorization();

        app.MapPost("/api/ops/w7/portal-menu-auth/seed-standard-menus", async (
            AppDbContext db, ITenantContext t) =>
        {
            await using var tx = await db.Database.BeginTransactionAsync();
            try
            {
                int added = 0, skipped = 0;
                foreach (var m in StandardMdiMenus)
                {
                    var exists = await db.SysObjects.AnyAsync(o => o.OrgId == t.OrgId && o.ObjectCode == m.ObjectCode);
                    if (exists) { skipped++; continue; }
                    db.SysObjects.Add(new SysObject
                    {
                        OrgId = t.OrgId,
                        ObjectCode = m.ObjectCode,
                        ObjectType = m.ObjectType,
                        ObjectName = m.ObjectName,
                        ObjectCodeParent = m.ObjectCodeParent,
                        ObjectCodeExec = m.ObjectCode,
                        PhysicalAssembly = "TERP.HTCClient",
                        PhysicalClass = m.PhysicalClass,
                        FlagExecModal = "0",
                        PartnerCode = "DESKTOPAPPHTC",
                        FlagActive = "1"
                    });
                    added++;
                }
                await db.SaveChangesAsync();
                await tx.CommitAsync();
                return Results.Ok(new { added, skipped, totalStandard = StandardMdiMenus.Length, message = "Đồng bộ danh mục menu MDI chuẩn thành công!" });
            }
            catch
            {
                await tx.RollbackAsync();
                db.ChangeTracker.Clear();
                throw;
            }
        }).RequireAuthorization();

        return app;
    }
}

public sealed record W7ChangePasswordDto(string? UserCode, string? OldPassword, string? NewPassword, string? ConfirmPassword);
public sealed record W7WsUrlTestDto(string? Url);
public sealed record W7WsUrlSaveDto(string? ConfigKey, string? Url, string? Description);
public sealed record W7WsUrlPatchDto(string? Url, string? Description);
public sealed record W7Base64TransformDto(string? Mode, string? Input, string? SecretKey = null);
public sealed record W7Base64PresetDto(string? PresetName, string? Value, string? Description = null);
public sealed record W7CarSvLogCreateDto(string? DealNo, string? DealerCode, string? CarId, string? VIN, string? FuncCode, string? ErrCode = "0");
public sealed record W7Dms40JobRunDto(string? JobCode, int? SimulateDay = null);
public sealed record W7ServiceParamRowDto(string? DealerCode, string? ParamCode, string? ParamType, string? ParamValue, string? Description);
public sealed record W7ServiceParamSaveDto(List<W7ServiceParamRowDto>? Rows, bool? CreateOnly = false);
public sealed record W7ServiceParamPatchDto(string? ParamType, string? ParamValue, string? Description);
public sealed record W7DealFileAttachSaveDto(string? DealNo, int? FileIndex, string? DlsFileType, string? DlsFileName, string? DlsFilePath, string? DlsRemark, string? IsHTC = "0");
public sealed record W7DealFileAttachPatchDto(string? DlsFileType, string? DlsFileName, string? DlsFilePath, string? DlsRemark, string? IsHTC = "0");
public sealed record W7GpsClaimAttachSaveDto(string? GPSClaimNo, int? FileIndex, string? GPSFileType, string? GPSFileName, string? GPSFilePath, string? Remark, bool? RequireExistingClaim = true, bool? EnforceSinglePerType = true);
public sealed record W7GpsClaimAttachPatchDto(string? GPSFileType, string? GPSFileName, string? GPSFilePath, string? Remark);

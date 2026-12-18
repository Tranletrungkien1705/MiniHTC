using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using MiniHTC.Data;
using MiniHTC.Models;

namespace MiniHTC.Services;

/// <summary>
/// MiniHTC Wave 5 — Cụm 8 màn hình 2010.HTC (tách riêng, gọi từ MapOperationsEndpoints — 0 dòng sửa Program.cs):
/// 1. FrmCertificate.cs (Mst_SalesManTypeCertificate)
/// 2. FrmChangePassword.cs (TERP.BankClient — Sys_User)
/// 3. FrmColor.cs (Mst_CarColor / Mst_CarColorSpec)
/// 4. FrmConfig_MapVINCarCarInput.cs (Config_MapVINCarCarInput / Config_MapVINCarCarInputDtl)
/// 5. FrmDistrict.cs (Mst_District)
/// 6. FrmGoogleMaps.cs (StoFGPS — GPS_DlvMinutesAddress / GpsCallLog / Mst_Storage)
/// 7. FrmGoogleMapsWebBrowser.cs (StoFGPS — Veloca GPS Portal / Sto_StoBalanceGPS / Configs)
/// 8. FrmBankLogin.cs (TERP.BankClient — Sys_User / Mst_Bank / Sys_SessionHist)
/// </summary>
public static class OperationsWave5Endpoints
{
    private static string Actor(ClaimsPrincipal user) =>
        user.Identity?.Name ?? user.FindFirst("email")?.Value ?? user.FindFirst("sub")?.Value ?? "system";

    private static string Sha256Hex(string input)
    {
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(input ?? ""));
        return Convert.ToHexString(bytes).ToLowerInvariant();
    }

    private static async Task RebuildCarCarInputEffChainAsync(AppDbContext db, Guid orgId, string modelCode, DateTime sysDate)
    {
        var activeRows = await db.ConfigMapVinCarCarInputs
            .AsTracking() // vinacore:tracked-write
            .Where(c => c.OrgId == orgId && c.ModelCode == modelCode && c.FlagActive == "1" && c.EffDateStart != null)
            .OrderBy(c => c.EffDateStart)
            .ThenBy(c => c.Id)
            .ToListAsync();

        var dateMax = new DateTime(9999, 12, 31);
        for (int i = 0; i < activeRows.Count; i++)
        {
            activeRows[i].EffDateEnd = (i + 1 < activeRows.Count)
                ? activeRows[i + 1].EffDateStart!.Value.Date.AddDays(-1)
                : dateMax;
            if (activeRows[i].EffDateEnd < sysDate)
                activeRows[i].FlagActive = "0";
        }
    }

    public static WebApplication MapOperationsWave5Endpoints(this WebApplication app)
    {
        // =====================================================================
        // 1. FrmCertificate.cs — Danh mục chứng chỉ loại nhân viên bán hàng
        // Nguồn: TERP.HTCClient/Views/Admin/Dealer/FrmCertificate.cs
        //        DealerService.GetCertificate -> Mst_SalesManTypeCertificate_Get (Biz.HTC.WH.cs:15206-15614)
        // =====================================================================
        app.MapGet("/api/ops/w5/certificates", async (
            AppDbContext db, ITenantContext t, string? departmentCode, string? smType, string? certificateCode, string? flagActive, bool? includeInactive) =>
        {
            var q = db.SalesManTypeCertificates.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(departmentCode))
            {
                var d = departmentCode.Trim().ToUpperInvariant();
                q = q.Where(x => x.DepartmentCode == d);
            }
            if (!string.IsNullOrWhiteSpace(smType))
            {
                var s = smType.Trim().ToUpperInvariant();
                q = q.Where(x => x.SMType == s);
            }
            if (!string.IsNullOrWhiteSpace(certificateCode))
            {
                var c = certificateCode.Trim().ToUpperInvariant();
                q = q.Where(x => x.CertificateCode == c);
            }
            if (includeInactive != true)
            {
                var fl = string.IsNullOrWhiteSpace(flagActive) ? "1" : flagActive.Trim();
                q = q.Where(x => x.FlagActive == fl);
            }
            else if (!string.IsNullOrWhiteSpace(flagActive))
            {
                var fl = flagActive.Trim();
                q = q.Where(x => x.FlagActive == fl);
            }

            var list = await q
                .OrderBy(x => x.DepartmentCode)
                .ThenBy(x => x.SMType)
                .ThenBy(x => x.CertificateCode)
                .AsNoTracking().ToListAsync();

            var items = list.Select((x, idx) => new
            {
                stt = idx + 1,
                x.Id,
                x.DepartmentCode,
                x.SMType,
                x.CertificateCode,
                x.CertificateName,
                x.FlagActive,
                x.LogLUDateTime,
                x.LogLUBy,
                x.UpdatedAt
            }).ToList();

            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();

        app.MapPost("/api/ops/w5/certificates", async (
            W5CertificateUpsertDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            var dept = (dto.DepartmentCode ?? "").Trim().ToUpperInvariant();
            var smType = (dto.SMType ?? "").Trim().ToUpperInvariant();
            var certCode = (dto.CertificateCode ?? "").Trim().ToUpperInvariant();
            if (dept.Length == 0 || smType.Length == 0 || certCode.Length == 0)
                return Results.BadRequest(new { error = "Mst_SalesManTypeCertificate_Create", message = "DepartmentCode, SMType và CertificateCode không được để trống!" });

            var flag = string.IsNullOrWhiteSpace(dto.FlagActive) ? "1" : dto.FlagActive.Trim();
            if (flag != "1" && flag != "0")
                return Results.BadRequest(new { error = "Mst_SalesManTypeCertificate_Create", message = "FlagActive chỉ nhận '1' hoặc '0'!" });

            var who = Actor(user);
            var now = DateTime.Now;
            var existing = await db.SalesManTypeCertificates.FirstOrDefaultAsync(x =>
                x.OrgId == t.OrgId && x.DepartmentCode == dept && x.SMType == smType && x.CertificateCode == certCode);

            if (existing is null)
            {
                existing = new SalesManTypeCertificate
                {
                    OrgId = t.OrgId,
                    DepartmentCode = dept,
                    SMType = smType,
                    CertificateCode = certCode,
                    CertificateName = dto.CertificateName?.Trim(),
                    FlagActive = flag,
                    LogLUDateTime = now,
                    LogLUBy = who,
                    UpdatedAt = now
                };
                db.SalesManTypeCertificates.Add(existing);
            }
            else
            {
                if (dto.CertificateName is not null) existing.CertificateName = dto.CertificateName.Trim();
                existing.FlagActive = flag;
                existing.LogLUDateTime = now;
                existing.LogLUBy = who;
                existing.UpdatedAt = now;
            }

            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                existing.Id,
                existing.DepartmentCode,
                existing.SMType,
                existing.CertificateCode,
                existing.CertificateName,
                existing.FlagActive,
                existing.LogLUDateTime,
                existing.LogLUBy
            });
        }).RequireAuthorization();

        // Partial PUT anti-wipe: trường null giữ nguyên giá trị cũ
        app.MapPut("/api/ops/w5/certificates/{id:long}", async (
            long id, W5CertificatePatchDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            var row = await db.SalesManTypeCertificates.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == id);
            if (row is null)
                return Results.NotFound(new { error = "Mst_SalesManTypeCertificate_Create", id });

            if (dto.FlagActive is not null)
            {
                var fl = dto.FlagActive.Trim();
                if (fl != "1" && fl != "0")
                    return Results.BadRequest(new { error = "Mst_SalesManTypeCertificate_Create", message = "FlagActive chỉ nhận '1' hoặc '0'!" });
                row.FlagActive = fl;
            }
            if (dto.CertificateName is not null) row.CertificateName = dto.CertificateName.Trim();
            if (dto.DepartmentCode is not null && dto.DepartmentCode.Trim().Length > 0) row.DepartmentCode = dto.DepartmentCode.Trim().ToUpperInvariant();
            if (dto.SMType is not null && dto.SMType.Trim().Length > 0) row.SMType = dto.SMType.Trim().ToUpperInvariant();

            var now = DateTime.Now;
            row.LogLUDateTime = now;
            row.LogLUBy = Actor(user);
            row.UpdatedAt = now;
            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                row.Id,
                row.DepartmentCode,
                row.SMType,
                row.CertificateCode,
                row.CertificateName,
                row.FlagActive,
                row.LogLUDateTime,
                row.LogLUBy
            });
        }).RequireAuthorization();

        app.MapDelete("/api/ops/w5/certificates/{id:long}", async (
            long id, AppDbContext db, ITenantContext t) =>
        {
            var row = await db.SalesManTypeCertificates.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == id);
            if (row is null)
                return Results.NotFound(new { error = "Mst_SalesManTypeCertificate_Delete", id });

            db.SalesManTypeCertificates.Remove(row);
            await db.SaveChangesAsync();
            return Results.Ok(new { deleted = true, id });
        }).RequireAuthorization();

        // =====================================================================
        // 2 & 8. FrmBankLogin.cs & FrmChangePassword.cs (TERP.BankClient)
        // Nguồn: TERP.BankClient/Views/FrmBankLogin.cs + FrmChangePassword.cs
        //        TERP.BizBank/System.cs (Sys_User_LoginBank, Sys_User_GetForCurrentUser, Sys_User_ChangePassword)
        // =====================================================================
        app.MapGet("/api/ops/w5/bank-auth/users", async (
            AppDbContext db, ITenantContext t, string? q, string? bankCode) =>
        {
            var query = db.SysUsers.Where(u => u.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(q))
            {
                var k = q.Trim().ToUpperInvariant();
                query = query.Where(u => u.UserCode.ToUpper().Contains(k) || (u.UserName != null && u.UserName.ToUpper().Contains(k)));
            }
            if (!string.IsNullOrWhiteSpace(bankCode))
            {
                var b = bankCode.Trim().ToUpperInvariant();
                query = query.Where(u => u.BankCode != null && u.BankCode.ToUpper() == b);
            }

            var users = await query.OrderBy(u => u.UserCode).Take(300).AsNoTracking().ToListAsync();
            var bankCodes = users.Select(u => u.BankCode).Where(b => !string.IsNullOrWhiteSpace(b)).Distinct().ToList();
            var banks = (await db.MstBanks.Where(b => b.OrgId == t.OrgId && bankCodes.Contains(b.BankCode)).AsNoTracking().ToListAsync())
                .GroupBy(b => b.BankCode, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

            var items = users.Select(u =>
            {
                MstBank? mb = null;
                if (!string.IsNullOrWhiteSpace(u.BankCode)) banks.TryGetValue(u.BankCode, out mb);
                return new
                {
                    u.Id,
                    u.UserCode,
                    u.UserName,
                    u.DealerCode,
                    u.BankCode,
                    bankName = mb?.BankName,
                    bankBUPattern = mb?.BankBUPattern,
                    u.FlagSysAdmin,
                    u.FlagSysViewer,
                    u.FlagActive,
                    hasPassword = !string.IsNullOrWhiteSpace(u.UserPasswordHash)
                };
            }).ToList();

            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();

        app.MapPost("/api/ops/w5/bank-auth/users", async (
            W5BankUserCreateDto dto, AppDbContext db, ITenantContext t) =>
        {
            var userCode = (dto.UserCode ?? "").Trim();
            if (userCode.Length == 0)
                return Results.BadRequest(new { error = "CommonAppData_SysUserNotFound", message = "UserCode không được để trống!" });

            var flag = string.IsNullOrWhiteSpace(dto.FlagActive) ? "1" : dto.FlagActive.Trim();
            if (flag != "1" && flag != "0")
                return Results.BadRequest(new { error = "CommonAppData_SysUserInvalidFlagActive", message = "FlagActive chỉ nhận '1' hoặc '0'!" });

            if (!string.IsNullOrWhiteSpace(dto.BankCode))
            {
                var bc = dto.BankCode.Trim().ToUpperInvariant();
                var bank = await db.MstBanks.FirstOrDefaultAsync(b => b.OrgId == t.OrgId && b.BankCode.ToUpper() == bc && b.FlagActive == "1");
                if (bank is null)
                    return Results.BadRequest(new { error = "CommonAppData_BankCodeNotFound", bankCode = bc });
            }

            var existing = await db.SysUsers.FirstOrDefaultAsync(u => u.OrgId == t.OrgId && u.UserCode.ToLower() == userCode.ToLower());
            if (existing is not null)
                return Results.BadRequest(new { error = "CommonAppData_SysUserFound", userCode });

            var u = new SysUser
            {
                OrgId = t.OrgId,
                UserCode = userCode,
                UserName = dto.UserName?.Trim() ?? userCode,
                UserPasswordHash = string.IsNullOrEmpty(dto.Password) ? null : Sha256Hex(dto.Password),
                DealerCode = dto.DealerCode?.Trim().ToUpperInvariant(),
                BankCode = dto.BankCode?.Trim().ToUpperInvariant(),
                FlagSysAdmin = dto.FlagSysAdmin?.Trim() ?? "0",
                FlagSysViewer = dto.FlagSysViewer?.Trim() ?? "0",
                FlagActive = flag
            };
            db.SysUsers.Add(u);
            await db.SaveChangesAsync();

            return Results.Ok(new
            {
                u.Id,
                u.UserCode,
                u.UserName,
                u.DealerCode,
                u.BankCode,
                u.FlagSysAdmin,
                u.FlagSysViewer,
                u.FlagActive
            });
        }).RequireAuthorization();

        // Partial PUT anti-wipe cho SysUser (không xóa mật khẩu / trường khác khi truyền null)
        app.MapPut("/api/ops/w5/bank-auth/users/{userCode}", async (
            string userCode, W5BankUserPatchDto dto, AppDbContext db, ITenantContext t) =>
        {
            var code = (userCode ?? "").Trim();
            var u = await db.SysUsers.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.UserCode.ToLower() == code.ToLower());
            if (u is null)
                return Results.NotFound(new { error = "CommonAppData_SysUserNotFound", userCode = code });

            if (dto.FlagActive is not null)
            {
                var fl = dto.FlagActive.Trim();
                if (fl != "1" && fl != "0")
                    return Results.BadRequest(new { error = "CommonAppData_SysUserInvalidFlagActive" });
                u.FlagActive = fl;
            }
            if (dto.BankCode is not null)
            {
                var bc = dto.BankCode.Trim().ToUpperInvariant();
                if (bc.Length > 0)
                {
                    var bank = await db.MstBanks.FirstOrDefaultAsync(b => b.OrgId == t.OrgId && b.BankCode.ToUpper() == bc && b.FlagActive == "1");
                    if (bank is null)
                        return Results.BadRequest(new { error = "CommonAppData_BankCodeNotFound", bankCode = bc });
                }
                u.BankCode = bc.Length == 0 ? null : bc;
            }
            if (dto.UserName is not null) u.UserName = dto.UserName.Trim();
            if (dto.DealerCode is not null) u.DealerCode = dto.DealerCode.Trim().ToUpperInvariant();
            if (dto.FlagSysAdmin is not null) u.FlagSysAdmin = dto.FlagSysAdmin.Trim();
            if (dto.FlagSysViewer is not null) u.FlagSysViewer = dto.FlagSysViewer.Trim();

            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                u.Id,
                u.UserCode,
                u.UserName,
                u.DealerCode,
                u.BankCode,
                u.FlagSysAdmin,
                u.FlagSysViewer,
                u.FlagActive
            });
        }).RequireAuthorization();

        // FrmBankLogin.cs:79-118 — Đăng nhập BankClient (Sys_User_LoginBank + GetTIdOrg)
        app.MapPost("/api/ops/w5/bank-auth/login", async (
            W5BankLoginDto dto, AppDbContext db, ITenantContext t) =>
        {
            var username = (dto.UserCode ?? "").Trim();
            var password = dto.Password ?? "";

            // Diagnostic shortcut nguyên văn FrmBankLogin.cs:94-98
            if (string.Equals(username, "aa", StringComparison.Ordinal) && string.Equals(password, "dd", StringComparison.Ordinal))
            {
                return Results.Ok(new
                {
                    diagnostic = true,
                    wsUrl = "/api/ops/w5/bank-auth",
                    message = "Chế độ kiểm tra cấu hình WebService (FrmBankLogin.cs:94-98)"
                });
            }

            if (username.Length == 0)
                return Results.BadRequest(new { error = "CommonAppData_SysUserNotFound", message = "Tên đăng nhập không được để trống!" });

            var u = await db.SysUsers.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.UserCode.ToLower() == username.ToLower());
            if (u is null)
                return Results.BadRequest(new { error = "CommonAppData_SysUserNotFound", userCode = username, message = "Tên đăng nhập không hợp lệ!" });

            if (!string.Equals(u.FlagActive, "1", StringComparison.Ordinal))
                return Results.BadRequest(new { error = "CommonAppData_SysUserClosed", userCode = u.UserCode, message = "Người dùng đã bị khóa / ngưng kích hoạt!" });

            var pwdHash = Sha256Hex(password);
            if (string.IsNullOrWhiteSpace(u.UserPasswordHash) || !string.Equals(u.UserPasswordHash, pwdHash, StringComparison.OrdinalIgnoreCase))
                return Results.BadRequest(new { error = "CommonSignIn_InvalidPassword", userCode = u.UserCode, message = "Mật khẩu đăng nhập không chính xác!" });

            // Kiểm ngân hàng hợp lệ & active theo TERP.BizBank/System.cs:205-212
            if (string.IsNullOrWhiteSpace(u.BankCode))
                return Results.BadRequest(new { error = "CommonAppData_BankCodeNotFound", userCode = u.UserCode, message = "Tài khoản chưa gán mã ngân hàng!" });

            var bank = await db.MstBanks.FirstOrDefaultAsync(b =>
                b.OrgId == t.OrgId && b.BankCode.ToUpper() == u.BankCode.ToUpper() && b.FlagActive == "1");
            if (bank is null)
                return Results.BadRequest(new { error = "CommonAppData_BankCodeNotFound", bankCode = u.BankCode, message = "Ngân hàng không tồn tại hoặc đã ngưng hoạt động!" });

            var now = DateTime.Now;
            var tIdOrg = now.ToString("yyyyMMdd.HHmmss.ffffff");
            var sessionId = "BANK-" + tIdOrg;

            db.SysSessionHists.Add(new SysSessionHist
            {
                OrgId = t.OrgId,
                SessionId = sessionId,
                RootSvCode = "DESKTOPAPP",
                RootUserCode = u.UserCode,
                ServiceCode = "DESKTOPAPP",
                UserCode = u.UserCode,
                FunctionName = "Sys_User_LoginBank",
                LanguageCode = string.IsNullOrWhiteSpace(dto.LanguageCode) ? "vi" : dto.LanguageCode.Trim(),
                DateTimeLogin = now,
                InfoInternal = $"BankCode={bank.BankCode}|BankBUPattern={bank.BankBUPattern}",
                InfoExternal = dto.OtherInfo?.Trim(),
                CreatedDateTime = now,
                CreatedBy = u.UserCode,
                LogLUDateTime = now,
                LogLUBy = u.UserCode
            });
            await db.SaveChangesAsync();

            return Results.Ok(new
            {
                sessionId,
                serverInfo = "MiniHTC.BankClient",
                username = u.UserCode,
                fullName = u.UserName,
                urlHtcSales = "/bankgrt.html",
                tIdOrg,
                bankCode = bank.BankCode,
                bankName = bank.BankName,
                bankCodeParent = bank.BankCodeParent,
                bankBUCode = bank.BankBUCode,
                bankBUPattern = bank.BankBUPattern,
                flagPaymentBank = bank.FlagPaymentBank,
                flagMonitorBank = bank.FlagMonitorBank,
                flagMortageBank = bank.FlagMortageBank,
                flagSysAdmin = u.FlagSysAdmin,
                flagSysViewer = u.FlagSysViewer,
                loginTime = now
            });
        }).RequireAuthorization();

        app.MapGet("/api/ops/w5/bank-auth/sessions", async (
            AppDbContext db, ITenantContext t, string? userCode) =>
        {
            var q = db.SysSessionHists.Where(s => s.OrgId == t.OrgId && s.FunctionName == "Sys_User_LoginBank");
            if (!string.IsNullOrWhiteSpace(userCode))
            {
                var u = userCode.Trim().ToLowerInvariant();
                q = q.Where(s => s.UserCode != null && s.UserCode.ToLower() == u);
            }
            var items = await q.OrderByDescending(s => s.Id).Take(50).Select(s => new
            {
                s.Id,
                s.SessionId,
                s.UserCode,
                s.ServiceCode,
                s.LanguageCode,
                s.DateTimeLogin,
                s.InfoInternal,
                s.InfoExternal
            }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();

        // Sys_User_GetForCurrentUser (TERP.BizBank/System.cs:254-334)
        app.MapGet("/api/ops/w5/bank-auth/current-user", async (
            AppDbContext db, ITenantContext t, ClaimsPrincipal user, string? userCode) =>
        {
            var target = string.IsNullOrWhiteSpace(userCode) ? Actor(user) : userCode.Trim();
            var u = await db.SysUsers.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.UserCode.ToLower() == target.ToLower());
            if (u is null)
                return Results.NotFound(new { error = "CommonAppData_SysUserNotFound", userCode = target });

            MstBank? mb = null;
            if (!string.IsNullOrWhiteSpace(u.BankCode))
                mb = await db.MstBanks.FirstOrDefaultAsync(b => b.OrgId == t.OrgId && b.BankCode.ToUpper() == u.BankCode.ToUpper());

            return Results.Ok(new
            {
                u.UserCode,
                u.UserName,
                u.DealerCode,
                u.BankCode,
                mbBankCode = mb?.BankCode,
                mbBankName = mb?.BankName,
                mbBankCodeParent = mb?.BankCodeParent,
                mbBankBUCode = mb?.BankBUCode,
                mbBankBUPattern = mb?.BankBUPattern,
                mbFlagActive = mb?.FlagActive,
                u.FlagSysAdmin,
                u.FlagSysViewer,
                u.FlagActive
            });
        }).RequireAuthorization();

        // FrmChangePassword.cs:42-82 + TERP.BizBank/System.cs:366-432 (Sys_User_ChangePassword)
        app.MapPost("/api/ops/w5/bank-auth/change-password", async (
            W5ChangePasswordDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            var userCode = string.IsNullOrWhiteSpace(dto.UserCode) ? Actor(user) : dto.UserCode.Trim();
            var oldPwd = (dto.OldPassword ?? "").Trim();
            var newPwd = (dto.NewPassword ?? "").Trim();
            var cfNewPwd = (dto.ConfirmNewPassword ?? "").Trim();

            if (oldPwd.Length == 0)
                return Results.BadRequest(new { error = "CommonChangeUserPassword_InvalidPasswordOld", message = "Hãy điền mật khẩu cũ" });
            if (!string.Equals(newPwd, cfNewPwd, StringComparison.Ordinal))
                return Results.BadRequest(new { error = "CommonChangeUserPassword", message = "Mật khẩu xác nhận không khớp" });
            if (newPwd.Length <= 5)
                return Results.BadRequest(new { error = "CommonChangeUserPassword", message = "Mật khẩu phải có ít nhất 6 kí tự" });

            var u = await db.SysUsers.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.UserCode.ToLower() == userCode.ToLower());
            if (u is null)
                return Results.BadRequest(new { error = "CommonAppData_SysUserNotFound", userCode, message = "Không tìm thấy người dùng!" });
            if (!string.Equals(u.FlagActive, "1", StringComparison.Ordinal))
                return Results.BadRequest(new { error = "CommonAppData_SysUserInvalidFlagActive", userCode = u.UserCode, message = "Người dùng không còn hoạt động!" });

            var oldHash = Sha256Hex(oldPwd);
            if (string.IsNullOrWhiteSpace(u.UserPasswordHash) || !string.Equals(u.UserPasswordHash, oldHash, StringComparison.OrdinalIgnoreCase))
                return Results.BadRequest(new { error = "CommonChangeUserPassword_InvalidPasswordOld", userCode = u.UserCode, message = "Mật khẩu cũ không đúng!" });

            u.UserPasswordHash = Sha256Hex(newPwd);
            await db.SaveChangesAsync();

            return Results.Ok(new
            {
                userCode = u.UserCode,
                changed = true,
                message = "Đã đổi mật khẩu thành công"
            });
        }).RequireAuthorization();

        // =====================================================================
        // 3. FrmColor.cs — Danh mục màu xe & Spec áp dụng
        // Nguồn: TERP.HTCClient/Views/Admin/Product/FrmColor.cs
        //        BizHTC.MasterData.cs:3064-3950 (Mst_CarColorSpec_Get, Mst_CarColor_Save)
        // =====================================================================
        app.MapGet("/api/ops/w5/carcolors", async (
            AppDbContext db, ITenantContext t, string? modelCode, string? colorCode, string? flagActive) =>
        {
            var q = db.MstCarColors.Where(c => c.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(modelCode))
            {
                var m = modelCode.Trim().ToUpperInvariant();
                q = q.Where(c => c.ModelCode.ToUpper() == m);
            }
            if (!string.IsNullOrWhiteSpace(colorCode))
            {
                var c = colorCode.Trim().ToUpperInvariant();
                q = q.Where(x => x.ColorCode.ToUpper().Contains(c));
            }
            if (!string.IsNullOrWhiteSpace(flagActive))
            {
                var fl = flagActive.Trim();
                q = q.Where(x => x.FlagActive == fl);
            }

            var colors = await q.OrderBy(c => c.ModelCode).ThenBy(c => c.ColorCode).AsNoTracking().ToListAsync();
            var colorSpecs = await db.MstCarColorSpecs
                .Where(s => s.OrgId == t.OrgId)
                .OrderBy(s => s.SpecCode)
                .AsNoTracking().ToListAsync();

            var specMap = colorSpecs
                .GroupBy(s => s.ModelCode.ToUpperInvariant() + "|#|" + s.ColorCode.ToUpperInvariant())
                .ToDictionary(g => g.Key, g => g.Select(x => x.SpecCode).Distinct().ToList());

            var models = await db.CarModelStds.Where(m => m.OrgId == t.OrgId)
                .OrderBy(m => m.ModelCode)
                .Select(m => new { m.ModelCode, m.ModelName, m.FlagActive })
                .ToListAsync();
            var activeSpecs = await db.CarSpecs.Where(s => s.OrgId == t.OrgId && (s.FlagActive == null || s.FlagActive == "1"))
                .OrderBy(s => s.ModelCode).ThenBy(s => s.SpecCode)
                .Select(s => new { s.ModelCode, s.SpecCode, s.SpecDesc })
                .ToListAsync();

            var items = colors.Select((c, idx) =>
            {
                var key = c.ModelCode.ToUpperInvariant() + "|#|" + c.ColorCode.ToUpperInvariant();
                var specs = specMap.TryGetValue(key, out var sp) ? sp : new List<string>();
                return new
                {
                    stt = idx + 1,
                    c.Id,
                    c.ModelCode,
                    c.ColorCode,
                    c.ColorExtType,
                    c.ColorExtCode,
                    c.ColorExtName,
                    c.ColorExtNameVN,
                    c.ColorIntCode,
                    c.ColorIntName,
                    c.ColorIntNameVN,
                    c.ColorFee,
                    c.FlagActive,
                    c.Remark,
                    specCode = string.Join(",", specs),
                    specCodes = specs,
                    c.CreatedDate,
                    c.CreatedBy,
                    c.LogLUDateTime,
                    c.LogLUBy
                };
            }).ToList();

            return Results.Ok(new { count = items.Count, items, models, specs = activeSpecs });
        }).RequireAuthorization();

        // Batch Save khớp 1:1 FrmColor.btnApply_Click + Mst_CarColor_SaveX
        app.MapPost("/api/ops/w5/carcolors/save", async (
            W5CarColorBatchSaveDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            var rows = dto.Rows ?? new();
            if (rows.Count == 0)
                return Results.BadRequest(new { error = "Mst_CarColor_Save", message = "Không có dòng màu xe cần lưu!" });

            var allSpecs = await db.CarSpecs
                .Where(s => s.OrgId == t.OrgId && (s.FlagActive == null || s.FlagActive == "1"))
                .Select(s => new { ModelCode = (s.ModelCode ?? "").Trim().ToUpperInvariant(), SpecCode = s.SpecCode.Trim().ToUpperInvariant() })
                .ToListAsync();
            var specSetByModel = allSpecs
                .Select(s => s.ModelCode + "|#|" + s.SpecCode)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            var anySpecSet = allSpecs.Select(s => s.SpecCode).ToHashSet(StringComparer.OrdinalIgnoreCase);

            var who = Actor(user);
            var now = DateTime.Now;
            int saved = 0, deleted = 0;

            // Chặn trùng khóa (ModelCode, ColorCode) trong cùng batch trước khi ghi DB
            var batchKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var r in rows)
            {
                var bMc = (r.ModelCode ?? "").Trim().ToUpperInvariant();
                var bCc = (r.ColorCode ?? "").Trim().ToUpperInvariant();
                if (bMc.Length == 0 || bCc.Length == 0)
                    return Results.BadRequest(new { error = "Mst_CarColor_Save", message = "ModelCode và ColorCode bắt buộc!" });
                if (!batchKeys.Add(bMc + "|#|" + bCc))
                    return Results.BadRequest(new { error = "Mst_CarColor_Save", modelCode = bMc, colorCode = bCc, message = $"Trùng cặp ({bMc}, {bCc}) trong cùng lô!" });
            }

            foreach (var r in rows)
            {
                var isDel = string.Equals((r.FlagIsDelete ?? "0").Trim(), "1", StringComparison.Ordinal);
                var mc = (r.ModelCode ?? "").Trim().ToUpperInvariant();
                var cc = (r.ColorCode ?? "").Trim().ToUpperInvariant();
                if (mc.Length == 0 || cc.Length == 0)
                    return Results.BadRequest(new { error = "Mst_CarColor_Save", message = "ModelCode và ColorCode bắt buộc!" });

                var existing = await db.MstCarColors.FirstOrDefaultAsync(x =>
                    x.OrgId == t.OrgId && x.ModelCode.ToUpper() == mc && x.ColorCode.ToUpper() == cc);

                if (isDel)
                {
                    if (existing is not null)
                    {
                        var oldSpecs = await db.MstCarColorSpecs
                            .Where(s => s.OrgId == t.OrgId && s.ModelCode.ToUpper() == mc && s.ColorCode.ToUpper() == cc)
                            .ToListAsync();
                        db.MstCarColorSpecs.RemoveRange(oldSpecs);
                        db.MstCarColors.Remove(existing);
                        deleted++;
                    }
                    continue;
                }

                var flag = string.IsNullOrWhiteSpace(r.FlagActive) ? "1" : r.FlagActive.Trim();
                if (flag != "1" && flag != "0")
                    return Results.BadRequest(new { error = "CommonAppData_CarColorInvalidFlagActive", modelCode = mc, colorCode = cc, flagActive = r.FlagActive });

                if ((r.ColorFee ?? 0m) < 0m)
                    return Results.BadRequest(new { error = "Mst_CarColor_Save", message = "Phụ phí màu (ColorFee) phải >= 0!" });

                // Tách danh sách SpecCode phân cách bởi dấu phẩy (khớp FrmColor.cs:364-396)
                var parsedSpecs = new List<string>();
                if (!string.IsNullOrWhiteSpace(r.SpecCode))
                {
                    foreach (var part in r.SpecCode.Split(',', StringSplitOptions.RemoveEmptyEntries))
                    {
                        var sp = part.Trim().ToUpperInvariant();
                        if (sp.Length == 0) continue;
                        if (allSpecs.Count > 0)
                        {
                            if (!anySpecSet.Contains(sp))
                                return Results.BadRequest(new { error = "CommonAppData_MstCarSpecNotFound", modelCode = mc, specCode = sp, message = $"Mã spec '{sp}' không tồn tại!" });
                            if (!specSetByModel.Contains(mc + "|#|" + sp))
                                return Results.BadRequest(new { error = "CommonAppData_MstModelNotMatchWithSpecCode", modelCode = mc, specCode = sp, message = $"Mã spec '{sp}' của Mã model '{mc}' không hợp lệ!" });
                        }
                        if (!parsedSpecs.Contains(sp)) parsedSpecs.Add(sp);
                    }
                }

                if (existing is null)
                {
                    db.MstCarColors.Add(new MstCarColor
                    {
                        OrgId = t.OrgId,
                        ModelCode = mc,
                        ColorCode = cc,
                        ColorExtType = r.ColorExtType?.Trim().ToUpperInvariant(),
                        ColorExtCode = r.ColorExtCode?.Trim().ToUpperInvariant(),
                        ColorExtName = r.ColorExtName?.Trim(),
                        ColorExtNameVN = r.ColorExtNameVN?.Trim(),
                        ColorIntCode = r.ColorIntCode?.Trim().ToUpperInvariant(),
                        ColorIntName = r.ColorIntName?.Trim(),
                        ColorIntNameVN = r.ColorIntNameVN?.Trim(),
                        ColorFee = r.ColorFee ?? 0m,
                        FlagActive = flag,
                        Remark = r.Remark?.Trim(),
                        CreatedDate = now,
                        CreatedBy = who,
                        LogLUDateTime = now,
                        LogLUBy = who
                    });
                }
                else
                {
                    existing.ColorExtType = r.ColorExtType?.Trim().ToUpperInvariant() ?? existing.ColorExtType;
                    existing.ColorExtCode = r.ColorExtCode?.Trim().ToUpperInvariant() ?? existing.ColorExtCode;
                    existing.ColorExtName = r.ColorExtName?.Trim() ?? existing.ColorExtName;
                    existing.ColorExtNameVN = r.ColorExtNameVN?.Trim() ?? existing.ColorExtNameVN;
                    existing.ColorIntCode = r.ColorIntCode?.Trim().ToUpperInvariant() ?? existing.ColorIntCode;
                    existing.ColorIntName = r.ColorIntName?.Trim() ?? existing.ColorIntName;
                    existing.ColorIntNameVN = r.ColorIntNameVN?.Trim() ?? existing.ColorIntNameVN;
                    if (r.ColorFee.HasValue) existing.ColorFee = r.ColorFee.Value;
                    existing.FlagActive = flag;
                    if (r.Remark is not null) existing.Remark = r.Remark.Trim();
                    existing.LogLUDateTime = now;
                    existing.LogLUBy = who;
                }

                // Nguồn Mst_CarColor_SaveX: xóa sạch spec cũ của cặp (ModelCode, ColorCode) rồi ghi lại danh sách mới
                var curSpecs = await db.MstCarColorSpecs
                    .Where(s => s.OrgId == t.OrgId && s.ModelCode.ToUpper() == mc && s.ColorCode.ToUpper() == cc)
                    .ToListAsync();
                db.MstCarColorSpecs.RemoveRange(curSpecs);
                foreach (var sp in parsedSpecs)
                {
                    db.MstCarColorSpecs.Add(new MstCarColorSpec
                    {
                        OrgId = t.OrgId,
                        ModelCode = mc,
                        ColorCode = cc,
                        SpecCode = sp,
                        CreatedDate = now,
                        CreatedBy = who,
                        LogLUDateTime = now,
                        LogLUBy = who
                    });
                }
                saved++;
            }

            await db.SaveChangesAsync();
            return Results.Ok(new { saved, deleted, message = "Lưu danh mục màu xe thành công!" });
        }).RequireAuthorization();

        // Partial PUT anti-wipe cho 1 màu xe (trường null giữ nguyên giá trị cũ)
        app.MapPut("/api/ops/w5/carcolors/{modelCode}/{colorCode}", async (
            string modelCode, string colorCode, W5CarColorPatchDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            var mc = (modelCode ?? "").Trim().ToUpperInvariant();
            var cc = (colorCode ?? "").Trim().ToUpperInvariant();
            var row = await db.MstCarColors.FirstOrDefaultAsync(x =>
                x.OrgId == t.OrgId && x.ModelCode.ToUpper() == mc && x.ColorCode.ToUpper() == cc);
            if (row is null)
                return Results.NotFound(new { error = "Mst_CarColor_CheckDB_CarColorNotFound", modelCode = mc, colorCode = cc });

            if (dto.FlagActive is not null)
            {
                var fl = dto.FlagActive.Trim();
                if (fl != "1" && fl != "0")
                    return Results.BadRequest(new { error = "CommonAppData_CarColorInvalidFlagActive", flagActive = fl });
                row.FlagActive = fl;
            }
            if (dto.ColorFee.HasValue)
            {
                if (dto.ColorFee.Value < 0m)
                    return Results.BadRequest(new { error = "Mst_CarColor_Save", message = "Phụ phí màu phải >= 0!" });
                row.ColorFee = dto.ColorFee.Value;
            }
            if (dto.ColorExtType is not null) row.ColorExtType = dto.ColorExtType.Trim().ToUpperInvariant();
            if (dto.ColorExtCode is not null) row.ColorExtCode = dto.ColorExtCode.Trim().ToUpperInvariant();
            if (dto.ColorExtName is not null) row.ColorExtName = dto.ColorExtName.Trim();
            if (dto.ColorExtNameVN is not null) row.ColorExtNameVN = dto.ColorExtNameVN.Trim();
            if (dto.ColorIntCode is not null) row.ColorIntCode = dto.ColorIntCode.Trim().ToUpperInvariant();
            if (dto.ColorIntName is not null) row.ColorIntName = dto.ColorIntName.Trim();
            if (dto.ColorIntNameVN is not null) row.ColorIntNameVN = dto.ColorIntNameVN.Trim();
            if (dto.Remark is not null) row.Remark = dto.Remark.Trim();

            var who = Actor(user);
            var now = DateTime.Now;
            row.LogLUDateTime = now;
            row.LogLUBy = who;

            if (dto.SpecCode is not null)
            {
                var allSpecs = await db.CarSpecs
                    .Where(s => s.OrgId == t.OrgId && (s.FlagActive == null || s.FlagActive == "1"))
                    .Select(s => new { ModelCode = (s.ModelCode ?? "").Trim().ToUpperInvariant(), SpecCode = s.SpecCode.Trim().ToUpperInvariant() })
                    .ToListAsync();
                var specSetByModel = allSpecs.Select(s => s.ModelCode + "|#|" + s.SpecCode).ToHashSet(StringComparer.OrdinalIgnoreCase);

                var newSpecs = dto.SpecCode.Split(',', StringSplitOptions.RemoveEmptyEntries)
                    .Select(s => s.Trim().ToUpperInvariant()).Where(s => s.Length > 0).Distinct().ToList();
                foreach (var sp in newSpecs)
                {
                    if (allSpecs.Count > 0 && !specSetByModel.Contains(mc + "|#|" + sp))
                        return Results.BadRequest(new { error = "CommonAppData_MstModelNotMatchWithSpecCode", modelCode = mc, specCode = sp });
                }

                var oldSpecs = await db.MstCarColorSpecs
                    .Where(s => s.OrgId == t.OrgId && s.ModelCode.ToUpper() == mc && s.ColorCode.ToUpper() == cc)
                    .ToListAsync();
                db.MstCarColorSpecs.RemoveRange(oldSpecs);
                foreach (var sp in newSpecs)
                {
                    db.MstCarColorSpecs.Add(new MstCarColorSpec
                    {
                        OrgId = t.OrgId,
                        ModelCode = mc,
                        ColorCode = cc,
                        SpecCode = sp,
                        CreatedDate = now,
                        CreatedBy = who,
                        LogLUDateTime = now,
                        LogLUBy = who
                    });
                }
            }

            await db.SaveChangesAsync();
            var specsOut = await db.MstCarColorSpecs
                .Where(s => s.OrgId == t.OrgId && s.ModelCode.ToUpper() == mc && s.ColorCode.ToUpper() == cc)
                .Select(s => s.SpecCode)
                .ToListAsync();

            return Results.Ok(new
            {
                row.ModelCode,
                row.ColorCode,
                row.ColorExtType,
                row.ColorExtCode,
                row.ColorExtName,
                row.ColorExtNameVN,
                row.ColorIntCode,
                row.ColorIntName,
                row.ColorIntNameVN,
                row.ColorFee,
                row.FlagActive,
                row.Remark,
                specCode = string.Join(",", specsOut),
                row.LogLUDateTime,
                row.LogLUBy
            });
        }).RequireAuthorization();

        // =====================================================================
        // 4. FrmConfig_MapVINCarCarInput.cs — Thiết lập điều kiện đầu vào Map VIN
        // Nguồn: TERP.HTCClient/Views/Admin/Product/FrmConfig_MapVINCarCarInput.cs
        //        DMS40/zTemp.0.20.MapVIN.cs:74253-75200 (Config_MapVINCarCarInput_Get / Add / Update)
        // =====================================================================
        app.MapGet("/api/ops/w5/mapvin-carcarinput/init", async (AppDbContext db, ITenantContext t) =>
        {
            var now = DateTime.Now;
            var cfgCode = "CFGATMVIP" + now.ToString("yyMMddHHmmssfff");
            var paymentTypes = await db.PaymentTermMsts
                .Where(p => p.OrgId == t.OrgId && p.FlagActive == "1")
                .OrderBy(p => p.DCPType)
                .Select(p => new { p.DCPType, p.DCPTypeName })
                .ToListAsync();
            var models = await db.CarModelStds
                .Where(m => m.OrgId == t.OrgId && (m.FlagActive == null || m.FlagActive == "1"))
                .OrderBy(m => m.ModelCode)
                .Select(m => new { m.ModelCode, m.ModelName })
                .ToListAsync();

            return Results.Ok(new
            {
                cfgATMVIpCode = cfgCode,
                createDTime = now,
                defaultEffDateStart = now.Date.AddDays(1).ToString("yyyy-MM-dd"),
                paymentTypes,
                models
            });
        }).RequireAuthorization();

        app.MapGet("/api/ops/w5/mapvin-carcarinput", async (
            AppDbContext db, ITenantContext t, string? cfgATMVIpCode, string? modelCode, string? flagActive) =>
        {
            var q = db.ConfigMapVinCarCarInputs.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(cfgATMVIpCode))
            {
                var c = cfgATMVIpCode.Trim().ToUpperInvariant();
                q = q.Where(x => x.CfgATMVIpCode.ToUpper().Contains(c));
            }
            if (!string.IsNullOrWhiteSpace(modelCode))
            {
                var m = modelCode.Trim().ToUpperInvariant();
                q = q.Where(x => x.ModelCode.ToUpper() == m);
            }
            if (!string.IsNullOrWhiteSpace(flagActive))
            {
                var f = flagActive.Trim();
                q = q.Where(x => x.FlagActive == f);
            }

            var heads = await q.OrderByDescending(x => x.CreateDTime).ThenBy(x => x.ModelCode).AsNoTracking().ToListAsync();
            var codes = heads.Select(h => h.CfgATMVIpCode).Distinct().ToList();
            var dtls = await db.ConfigMapVinCarCarInputDtls
                .Where(d => d.OrgId == t.OrgId && codes.Contains(d.CfgATMVIpCode))
                .OrderBy(d => d.DCPType)
                .AsNoTracking().ToListAsync();

            var ptMap = (await db.PaymentTermMsts.Where(p => p.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(p => p.DCPType, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First().DCPTypeName, StringComparer.OrdinalIgnoreCase);

            var grouped = heads.GroupBy(h => h.CfgATMVIpCode).Select(g =>
            {
                var first = g.First();
                var dList = dtls
                    .Where(d => d.CfgATMVIpCode == g.Key && d.ModelCode == first.ModelCode)
                    .Select(d => new
                    {
                        d.DCPType,
                        dcpTypeName = (d.DCPType != null && ptMap.TryGetValue(d.DCPType, out var n)) ? n : d.DCPType,
                        d.ValPmtDepositPercentFrom,
                        d.ValPmtDepositPercentTo,
                        d.FlagIsExistGuarantee,
                        d.FlagActive
                    }).ToList();
                return new
                {
                    cfgATMVIpCode = g.Key,
                    models = g.Select(x => new { x.Id, x.ModelCode, x.EffDateStart, x.EffDateEnd, x.FlagActive }).ToList(),
                    modelCodes = string.Join(", ", g.Select(x => x.ModelCode).Distinct()),
                    first.EffDateStart,
                    first.EffDateEnd,
                    first.CreateDTime,
                    first.CreateBy,
                    first.FlagActive,
                    first.LogLUDateTime,
                    first.LogLUBy,
                    details = dList
                };
            }).ToList();

            return Results.Ok(new
            {
                count = grouped.Count,
                items = grouped,
                Config_MapVINCarCarInput = heads,
                Config_MapVINCarCarInputDtl = dtls
            });
        }).RequireAuthorization();

        app.MapGet("/api/ops/w5/mapvin-carcarinput/{cfgCode}", async (
            string cfgCode, AppDbContext db, ITenantContext t) =>
        {
            var code = (cfgCode ?? "").Trim().ToUpperInvariant();
            var heads = await db.ConfigMapVinCarCarInputs
                .Where(x => x.OrgId == t.OrgId && x.CfgATMVIpCode.ToUpper() == code)
                .OrderBy(x => x.ModelCode)
                .AsNoTracking().ToListAsync();
            if (heads.Count == 0)
                return Results.NotFound(new { error = "Config_MapVINCarCarInput_CheckDB_CfgATMVIpCodeNotFound", cfgATMVIpCode = code });

            var dtls = await db.ConfigMapVinCarCarInputDtls
                .Where(d => d.OrgId == t.OrgId && d.CfgATMVIpCode.ToUpper() == code)
                .OrderBy(d => d.ModelCode).ThenBy(d => d.DCPType)
                .AsNoTracking().ToListAsync();
            var ptMap = (await db.PaymentTermMsts.Where(p => p.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(p => p.DCPType, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First().DCPTypeName, StringComparer.OrdinalIgnoreCase);

            var first = heads[0];
            var detailRows = dtls.Where(d => d.ModelCode == first.ModelCode).Select(d => new
            {
                d.DCPType,
                dcpTypeName = (d.DCPType != null && ptMap.TryGetValue(d.DCPType, out var n)) ? n : d.DCPType,
                d.ValPmtDepositPercentFrom,
                d.ValPmtDepositPercentTo,
                d.FlagIsExistGuarantee,
                d.FlagActive
            }).ToList();

            return Results.Ok(new
            {
                cfgATMVIpCode = first.CfgATMVIpCode,
                modelCodes = string.Join(", ", heads.Select(h => h.ModelCode)),
                models = heads.Select(h => new { h.Id, h.ModelCode, h.EffDateStart, h.EffDateEnd, h.FlagActive }).ToList(),
                first.EffDateStart,
                first.EffDateEnd,
                first.CreateDTime,
                first.CreateBy,
                first.FlagActive,
                details = detailRows
            });
        }).RequireAuthorization();

        // Thêm thiết lập mới (khớp 1:1 FrmConfig_MapVINCarCarInput.btnApply_Click + Config_MapVINCarCarInput_AddX)
        app.MapPost("/api/ops/w5/mapvin-carcarinput", async (
            W5ConfigMapVinCarCarInputAddDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            if (dto.EffDateStart is null)
                return Results.BadRequest(new { error = "Config_MapVINCarCarInput_Add_InvalidEffDateStart", message = "Ngày hiệu lực không được để trống!" });

            var sys = DateTime.Now;
            var effStart = dto.EffDateStart.Value.Date;
            // Guard nguồn zTemp.0.20.MapVIN.cs:74794: phải >= sysDate + 1 ngày
            if (effStart < sys.Date.AddDays(1))
                return Results.BadRequest(new
                {
                    error = "Config_MapVINCarCarInput_Add_InvalidEffDateStartAfterSysDate",
                    effDateStart = effStart.ToString("yyyy-MM-dd"),
                    minAllowed = sys.Date.AddDays(1).ToString("yyyy-MM-dd"),
                    message = "Ngày hiệu lực phải từ ngày mai trở đi!"
                });

            var rawModels = new List<string>();
            if (dto.ModelCodes is not null) rawModels.AddRange(dto.ModelCodes);
            if (!string.IsNullOrWhiteSpace(dto.ModelCode))
                rawModels.AddRange(dto.ModelCode.Split(',', StringSplitOptions.RemoveEmptyEntries));
            var modelList = rawModels
                .Select(m => (m ?? "").Trim().ToUpperInvariant())
                .Where(m => m.Length > 0).Distinct().ToList();
            if (modelList.Count == 0)
                return Results.BadRequest(new { error = "CommonAppData_MstCarModelNotFound", message = "Model áp dụng không được để trống!" });

            if (dto.Details is null)
                return Results.BadRequest(new { error = "Config_MapVINCarCarInput_Add_Input_MapVINCarCarInputDtlNotFound", message = "Thiếu danh sách chi tiết loại hình thanh toán!" });

            var activeDetails = dto.Details.Where(d => string.Equals((d.FlagActive ?? "1").Trim(), "1", StringComparison.Ordinal)).ToList();
            if (activeDetails.Count == 0)
                return Results.BadRequest(new { error = "Config_MapVINCarCarInput_Add_Input_MapVINCarCarInputDtlInvalid", message = "Không có áp dụng được chọn!" });

            // Kiểm model tồn tại & active
            var dbModels = await db.CarModelStds
                .Where(m => m.OrgId == t.OrgId && (m.FlagActive == null || m.FlagActive == "1"))
                .Select(m => m.ModelCode.Trim().ToUpperInvariant())
                .ToListAsync();
            var dbModelSet = dbModels.ToHashSet(StringComparer.OrdinalIgnoreCase);

            foreach (var mc in modelList)
            {
                if (dbModelSet.Count > 0 && !dbModelSet.Contains(mc))
                    return Results.BadRequest(new { error = "CommonAppData_MstCarModelNotFound", modelCode = mc });

                // Chống trùng (ModelCode, EffDateStart, FlagActive='1') — zTemp.0.20.MapVIN.cs:74820-74852
                var dup = await db.ConfigMapVinCarCarInputs.AnyAsync(c =>
                    c.OrgId == t.OrgId && c.ModelCode.ToUpper() == mc && c.EffDateStart == effStart && c.FlagActive == "1");
                if (dup)
                    return Results.BadRequest(new
                    {
                        error = "Config_MapVINCarCarInput_Add_MoreThanOneCfgATMVIpCodeActive",
                        modelCode = mc,
                        effDateStart = effStart.ToString("yyyy-MM-dd"),
                        message = $"Model {mc} đã có cấu hình đang hiệu lực tại ngày {effStart:yyyy-MM-dd}!"
                    });
            }

            // Kiểm DCPType & giá trị % cọc [0, 100] & FlagIsExistGuarantee ∈ {0, 1}
            var dbPaymentTypes = await db.PaymentTermMsts
                .Where(p => p.OrgId == t.OrgId && p.FlagActive == "1")
                .Select(p => p.DCPType.Trim().ToUpperInvariant())
                .ToListAsync();
            var dbPtSet = dbPaymentTypes.ToHashSet(StringComparer.OrdinalIgnoreCase);

            foreach (var d in activeDetails)
            {
                var dcp = (d.DCPType ?? "").Trim().ToUpperInvariant();
                if (dcp.Length == 0 || (dbPtSet.Count > 0 && !dbPtSet.Contains(dcp)))
                    return Results.BadRequest(new { error = "DlrCtr_PaymentType_CheckDB_PaymentTypeNotFound", dcpType = dcp });

                var from = d.ValPmtDepositPercentFrom ?? 0m;
                var to = d.ValPmtDepositPercentTo ?? 0m;
                if (from < 0m || from > 100m || to < 0m || to > 100m)
                    return Results.BadRequest(new { error = "Config_MapVINCarCarInput_Add_InvalidValue", check = new { dcp, from, to }, message = "0 <= % cọc từ/đến <= 100!" });

                var g = (d.FlagIsExistGuarantee ?? "0").Trim();
                if (g != "0" && g != "1")
                    return Results.BadRequest(new { error = "Config_MapVINCarCarInput_Add_InvalidValue", check = new { dcp, flagIsExistGuarantee = g } });
            }

            var who = Actor(user);
            var cfgCode = string.IsNullOrWhiteSpace(dto.CfgATMVIpCode)
                ? "CFGATMVIP" + sys.ToString("yyMMddHHmmssfff")
                : dto.CfgATMVIpCode.Trim().ToUpperInvariant();

            var dateMax = new DateTime(9999, 12, 31);
            await using var tx = await db.Database.BeginTransactionAsync();
            try
            {
                foreach (var mc in modelList)
                {
                    db.ConfigMapVinCarCarInputs.Add(new ConfigMapVinCarCarInput
                    {
                        OrgId = t.OrgId,
                        CfgATMVIpCode = cfgCode,
                        ModelCode = mc,
                        EffDateStart = effStart,
                        EffDateEnd = dateMax,
                        CreateDTime = sys,
                        CreateBy = who,
                        FlagActive = "1",
                        LogLUDateTime = sys,
                        LogLUBy = who
                    });

                    foreach (var d in activeDetails)
                    {
                        db.ConfigMapVinCarCarInputDtls.Add(new ConfigMapVinCarCarInputDtl
                        {
                            OrgId = t.OrgId,
                            CfgATMVIpCode = cfgCode,
                            ModelCode = mc,
                            DCPType = (d.DCPType ?? "").Trim().ToUpperInvariant(),
                            ValPmtDepositPercentFrom = d.ValPmtDepositPercentFrom ?? 0m,
                            ValPmtDepositPercentTo = d.ValPmtDepositPercentTo ?? 0m,
                            FlagIsExistGuarantee = (d.FlagIsExistGuarantee ?? "0").Trim(),
                            FlagActive = "1",
                            LogLUDateTime = sys,
                            LogLUBy = who
                        });
                    }
                }

                await db.SaveChangesAsync();

                foreach (var mc in modelList)
                    await RebuildCarCarInputEffChainAsync(db, t.OrgId, mc, sys.Date);
                await db.SaveChangesAsync();
                await tx.CommitAsync();
            }
            catch
            {
                await tx.RollbackAsync();
                db.ChangeTracker.Clear();
                throw;
            }

            return Results.Ok(new
            {
                cfgATMVIpCode = cfgCode,
                modelCodes = modelList,
                effDateStart = effStart.ToString("yyyy-MM-dd"),
                detailsCount = activeDetails.Count,
                message = "Thiết lập dữ liệu thành công"
            });
        }).RequireAuthorization();

        // Partial PUT anti-wipe cho Config_MapVINCarCarInput (chỉ cho phép ngưng hiệu lực từ '1' -> '0', cấm bật lại hoặc sửa dòng đã tắt)
        app.MapPut("/api/ops/w5/mapvin-carcarinput/{cfgCode}", async (
            string cfgCode, W5ConfigMapVinCarCarInputPatchDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            var code = (cfgCode ?? "").Trim().ToUpperInvariant();
            var q = db.ConfigMapVinCarCarInputs.Where(x => x.OrgId == t.OrgId && x.CfgATMVIpCode.ToUpper() == code);
            if (!string.IsNullOrWhiteSpace(dto.ModelCode))
            {
                var mc = dto.ModelCode.Trim().ToUpperInvariant();
                q = q.Where(x => x.ModelCode.ToUpper() == mc);
            }
            var rows = await q.ToListAsync();
            if (rows.Count == 0)
                return Results.NotFound(new { error = "Config_MapVINCarCarInput_CheckDB_CfgATMVIpCodeNotFound", cfgATMVIpCode = code });

            // Guard nguồn DMS40/zTemp.0.20.MapVIN.cs:75505-75516 & FrmMngConfig_MapVINCarCarInput.cs:207-215:
            // cấm sửa dòng đã tắt (FlagActive='0') và cấm bật lại FlagActive='1'.
            if (rows.Any(r => !string.Equals((r.FlagActive ?? "").Trim(), "1", StringComparison.Ordinal)))
                return Results.BadRequest(new { error = "Config_MapVINCarCarInput_Update_InvalidValue", cfgATMVIpCode = code, message = "Không được phép sửa cấu hình đã ngưng kích hoạt (FlagActive='0')!" });

            if (dto.FlagActive is not null)
            {
                var fl = dto.FlagActive.Trim();
                if (fl != "0")
                    return Results.BadRequest(new { error = "Config_MapVINCarCarInput_Update_InvalidValue", flagActive = fl, message = "Chỉ cho phép ngưng kích hoạt (FlagActive='0'), không cho phép bật lại!" });
            }

            var who = Actor(user);
            var now = DateTime.Now;
            await using var tx = await db.Database.BeginTransactionAsync();
            try
            {
                foreach (var h in rows)
                {
                    if (dto.FlagActive is not null) h.FlagActive = dto.FlagActive.Trim();
                    if (dto.EffDateEnd.HasValue) h.EffDateEnd = dto.EffDateEnd.Value.Date;
                    h.LogLUDateTime = now;
                    h.LogLUBy = who;
                }
                await db.SaveChangesAsync();

                if (dto.FlagActive is not null)
                {
                    foreach (var mc in rows.Select(r => r.ModelCode).Distinct())
                        await RebuildCarCarInputEffChainAsync(db, t.OrgId, mc, now.Date);
                    await db.SaveChangesAsync();
                }
                await tx.CommitAsync();
            }
            catch
            {
                await tx.RollbackAsync();
                db.ChangeTracker.Clear();
                throw;
            }

            return Results.Ok(new
            {
                cfgATMVIpCode = code,
                updated = rows.Count,
                rows = rows.Select(r => new { r.ModelCode, r.EffDateStart, r.EffDateEnd, r.FlagActive, r.LogLUDateTime, r.LogLUBy })
            });
        }).RequireAuthorization();

        // =====================================================================
        // 5. FrmDistrict.cs — Danh mục Quận / Huyện (Mst_District)
        // Nguồn: TERP.HTCClient/Views/Admin/Dealer/FrmDistrict.cs
        //        CommonSaveMasterData (BizHTC.Common.cs:784, 842, 3297-3450)
        // =====================================================================
        app.MapGet("/api/ops/w5/districts", async (
            AppDbContext db, ITenantContext t, string? provinceCode, string? districtCode, string? flagActive, string? q) =>
        {
            var query = db.MstDistricts.Where(d => d.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(provinceCode))
            {
                var p = provinceCode.Trim().ToUpperInvariant();
                query = query.Where(d => d.ProvinceCode.ToUpper() == p);
            }
            if (!string.IsNullOrWhiteSpace(districtCode))
            {
                var c = districtCode.Trim().ToUpperInvariant();
                query = query.Where(d => d.DistrictCode.ToUpper().Contains(c));
            }
            if (!string.IsNullOrWhiteSpace(flagActive))
            {
                var fl = flagActive.Trim();
                query = query.Where(d => d.FlagActive == fl);
            }
            if (!string.IsNullOrWhiteSpace(q))
            {
                var k = q.Trim().ToUpperInvariant();
                query = query.Where(d => d.DistrictCode.ToUpper().Contains(k) || (d.DistrictName != null && d.DistrictName.ToUpper().Contains(k)));
            }

            var list = await query.OrderBy(d => d.ProvinceCode).ThenBy(d => d.DistrictCode).AsNoTracking().ToListAsync();
            var provinces = await db.MstProvinces
                .Where(p => p.OrgId == t.OrgId)
                .OrderBy(p => p.ProvinceCode)
                .Select(p => new { p.ProvinceCode, p.ProvinceName, p.AreaCode, p.FlagActive })
                .ToListAsync();
            var provMap = provinces.GroupBy(p => p.ProvinceCode, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First().ProvinceName, StringComparer.OrdinalIgnoreCase);

            var items = list.Select((d, idx) => new
            {
                stt = idx + 1,
                d.Id,
                d.ProvinceCode,
                provinceName = provMap.TryGetValue(d.ProvinceCode, out var pn) ? pn : null,
                d.DistrictCode,
                d.DistrictName,
                d.FlagActive,
                d.CreatedDate,
                d.CreatedBy,
                d.LogLUDateTime,
                d.LogLUBy
            }).ToList();

            return Results.Ok(new { count = items.Count, items, provinces });
        }).RequireAuthorization();

        // Batch Save khớp 1:1 FrmDistrict.btnApply_Click: Pha 1 Add/Update, Pha 2 Delete
        app.MapPost("/api/ops/w5/districts/save", async (
            W5DistrictBatchSaveDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            var upsertRows = dto.UpsertRows ?? new();
            var deleteRows = dto.DeleteRows ?? new();
            if (upsertRows.Count == 0 && deleteRows.Count == 0)
                return Results.BadRequest(new { error = "CommonSaveMasterData", message = "Không có dòng dữ liệu Quận/Huyện thay đổi!" });

            var provinces = (await db.MstProvinces.Where(p => p.OrgId == t.OrgId).Select(p => p.ProvinceCode.ToUpper()).ToListAsync())
                .ToHashSet(StringComparer.OrdinalIgnoreCase);

            foreach (var r in upsertRows)
            {
                var pc = (r.ProvinceCode ?? "").Trim().ToUpperInvariant();
                var dc = (r.DistrictCode ?? "").Trim().ToUpperInvariant();
                var dn = (r.DistrictName ?? "").Trim();
                var fl = string.IsNullOrWhiteSpace(r.FlagActive) ? "1" : r.FlagActive.Trim();
                if (pc.Length == 0 || dc.Length == 0 || dn.Length == 0)
                    return Results.BadRequest(new { error = "CommonSaveMasterData", message = "ProvinceCode, DistrictCode và DistrictName không được để trống!" });
                if (fl != "0" && fl != "1")
                    return Results.BadRequest(new { error = "CommonSaveMasterData_SpecialRecheck", message = "FlagActive chỉ nhập '0' hoặc '1'!" });
                if (provinces.Count > 0 && !provinces.Contains(pc))
                    return Results.BadRequest(new { error = "CommonAppData_MstProvinceNotFound", provinceCode = pc });
            }

            var who = Actor(user);
            var now = DateTime.Now;
            int upserted = 0, deleted = 0;

            // Pha 1: Add / Update (khóa cặp ProvinceCode + DistrictCode)
            foreach (var r in upsertRows)
            {
                var pc = r.ProvinceCode!.Trim().ToUpperInvariant();
                var dc = r.DistrictCode!.Trim().ToUpperInvariant();
                var dn = r.DistrictName!.Trim();
                var fl = string.IsNullOrWhiteSpace(r.FlagActive) ? "1" : r.FlagActive.Trim();

                var existing = await db.MstDistricts.FirstOrDefaultAsync(x =>
                    x.OrgId == t.OrgId && x.ProvinceCode.ToUpper() == pc && x.DistrictCode.ToUpper() == dc);
                if (existing is null)
                {
                    db.MstDistricts.Add(new MstDistrict
                    {
                        OrgId = t.OrgId,
                        ProvinceCode = pc,
                        DistrictCode = dc,
                        DistrictName = dn,
                        FlagActive = fl,
                        CreatedDate = now,
                        CreatedBy = who,
                        LogLUDateTime = now,
                        LogLUBy = who
                    });
                }
                else
                {
                    existing.DistrictName = dn;
                    existing.FlagActive = fl;
                    existing.LogLUDateTime = now;
                    existing.LogLUBy = who;
                }
                upserted++;
            }

            // Pha 2: Delete (bắt buộc khóa kép ProvinceCode + DistrictCode)
            foreach (var r in deleteRows)
            {
                var pc = (r.ProvinceCode ?? "").Trim().ToUpperInvariant();
                var dc = (r.DistrictCode ?? "").Trim().ToUpperInvariant();
                if (pc.Length == 0 || dc.Length == 0)
                    return Results.BadRequest(new { error = "CommonSaveMasterData_SpecialRecheck", message = "ProvinceCode và DistrictCode bắt buộc khi xóa!" });

                var existing = await db.MstDistricts.FirstOrDefaultAsync(x =>
                    x.OrgId == t.OrgId && x.ProvinceCode.ToUpper() == pc && x.DistrictCode.ToUpper() == dc);
                if (existing is not null)
                {
                    db.MstDistricts.Remove(existing);
                    deleted++;
                }
            }

            await db.SaveChangesAsync();
            return Results.Ok(new { upserted, deleted, message = "Lưu danh mục Quận/Huyện thành công!" });
        }).RequireAuthorization();

        // Partial PUT anti-wipe cho Mst_District
        app.MapPut("/api/ops/w5/districts/{provinceCode}/{districtCode}", async (
            string provinceCode, string districtCode, W5DistrictPatchDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            var pc = (provinceCode ?? "").Trim().ToUpperInvariant();
            var dc = (districtCode ?? "").Trim().ToUpperInvariant();
            var row = await db.MstDistricts.FirstOrDefaultAsync(x =>
                x.OrgId == t.OrgId && x.ProvinceCode.ToUpper() == pc && x.DistrictCode.ToUpper() == dc);
            if (row is null)
                return Results.NotFound(new { error = "CommonSaveMasterData", provinceCode = pc, districtCode = dc });

            if (dto.FlagActive is not null)
            {
                var fl = dto.FlagActive.Trim();
                if (fl != "0" && fl != "1")
                    return Results.BadRequest(new { error = "CommonSaveMasterData_SpecialRecheck", flagActive = fl });
                row.FlagActive = fl;
            }
            if (dto.DistrictName is not null) row.DistrictName = dto.DistrictName.Trim();

            row.LogLUDateTime = DateTime.Now;
            row.LogLUBy = Actor(user);
            await db.SaveChangesAsync();

            return Results.Ok(new
            {
                row.ProvinceCode,
                row.DistrictCode,
                row.DistrictName,
                row.FlagActive,
                row.CreatedDate,
                row.CreatedBy,
                row.LogLUDateTime,
                row.LogLUBy
            });
        }).RequireAuthorization();

        // =====================================================================
        // 6. FrmGoogleMaps.cs — Quản lý vị trí kho & tra cứu marker xe GPS theo IMEI
        // Nguồn: TERP.HTCClient/Views/StoFGPS/FrmGoogleMaps.cs
        //        GPSService.GetVehicleOnlineByListIMEI -> GPS_DlvMinutesAddress / GpsCallLog
        // =====================================================================
        app.MapGet("/api/ops/w5/googlemaps/vehicles", async (
            AppDbContext db, ITenantContext t, string? imeiList, string? storageCode, double? longitude, double? latitude, int? zoom) =>
        {
            var centerLng = longitude ?? 105.8341598;
            var centerLat = latitude ?? 21.0277644;
            var zoomLevel = zoom ?? 15;

            if (centerLng < -180 || centerLng > 180 || centerLat < -90 || centerLat > 90 || zoomLevel < 1 || zoomLevel > 22)
                return Results.BadRequest(new { error = "GPS_DlvMinutesAddress_UpdateAuto", message = "Tọa độ Kinh độ [-180..180], Vĩ độ [-90..90] hoặc Zoom [1..22] không hợp lệ!" });

            var imeis = (imeiList ?? "")
                .Split(',', StringSplitOptions.RemoveEmptyEntries)
                .Select(x => x.Trim().ToUpperInvariant())
                .Where(x => x.Length > 0)
                .Distinct()
                .ToList();

            var q = db.GpsDlvMinutesAddresses.Where(x => x.OrgId == t.OrgId);
            if (imeis.Count > 0)
                q = q.Where(x => x.GPSDvNo != null && imeis.Contains(x.GPSDvNo.ToUpper()));
            if (!string.IsNullOrWhiteSpace(storageCode))
            {
                var sc = storageCode.Trim().ToUpperInvariant();
                q = q.Where(x => x.StorageCode != null && x.StorageCode.ToUpper() == sc);
            }

            var markers = await q.OrderByDescending(x => x.Id).Take(200).AsNoTracking().ToListAsync();
            var storages = await db.Storages
                .Where(s => s.OrgId == t.OrgId && s.FlagActive == "1")
                .OrderBy(s => s.StorageCode)
                .Select(s => new { s.StorageCode, s.StorageName, s.StorageAddress, s.ProvinceCode })
                .ToListAsync();

            // Ghi nhật ký truy vấn GPS giống luồng GetVehicleOnlineByListIMEI
            if (imeis.Count > 0)
            {
                var logId = "GMAP-" + DateTime.Now.ToString("yyyyMMddHHmmssfff");
                db.GpsCallLogs.Add(new GpsCallLog
                {
                    OrgId = t.OrgId,
                    LogId = logId,
                    LogType = "RS",
                    Status = "OK",
                    DataSend = $"iListIMEI={string.Join(",", imeis)}|Lng={centerLng}|Lat={centerLat}|Zoom={zoomLevel}",
                    DataResponse = $"matched={markers.Count}",
                    FunctionName = "GetVehicleOnlineByListIMEI",
                    FunctionType = "GETVEHICLEONLINE",
                    Trycount = "1",
                    Url = "/api/ops/w5/googlemaps/vehicles",
                    CreatedAt = DateTime.Now
                });
                await db.SaveChangesAsync();
            }

            return Results.Ok(new
            {
                mapType = "MapTypeRoadmap",
                longitude = centerLng,
                latitude = centerLat,
                zoom = zoomLevel,
                count = markers.Count,
                items = markers.Select((m, idx) => new
                {
                    stt = idx + 1,
                    m.Id,
                    m.DlvMnNo,
                    m.StorageCode,
                    imei = m.GPSDvNo,
                    m.VIN,
                    m.PointRegisCode,
                    m.DealerCode,
                    longitude = m.MapLongitude,
                    latitude = m.MapLatitude,
                    address = m.GPSAddress,
                    gpsStatus = m.GPSStatus,
                    callGpsStatus = m.CallGPSStatus,
                    dateUpdate = m.DlvEndGPSDateTime ?? m.LogLUDateTime,
                    m.Remark,
                    m.LogLUDateTime,
                    m.LogLUBy
                }),
                storages
            });
        }).RequireAuthorization();

        app.MapPost("/api/ops/w5/googlemaps/markers", async (
            W5GpsMarkerUpsertDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            var imei = (dto.GPSDvNo ?? "").Trim().ToUpperInvariant();
            var vin = (dto.VIN ?? "").Trim().ToUpperInvariant();
            if (imei.Length == 0 || vin.Length == 0)
                return Results.BadRequest(new { error = "GPS_DlvMinutesAddress_UpdateAuto", message = "IMEI (GPSDvNo) và VIN không được để trống!" });

            if (!dto.MapLongitude.HasValue || dto.MapLongitude < -180m || dto.MapLongitude > 180m
                || !dto.MapLatitude.HasValue || dto.MapLatitude < -90m || dto.MapLatitude > 90m)
                return Results.BadRequest(new { error = "GPS_DlvMinutesAddress_UpdateAuto_FromVeloca", message = "Tọa độ Kinh độ [-180..180] và Vĩ độ [-90..90] không hợp lệ!" });

            var who = Actor(user);
            var now = DateTime.Now;
            var dlvMnNo = string.IsNullOrWhiteSpace(dto.DlvMnNo) ? "GPS-" + now.ToString("yyMMddHHmmss") : dto.DlvMnNo.Trim().ToUpperInvariant();

            var row = await db.GpsDlvMinutesAddresses.FirstOrDefaultAsync(x =>
                x.OrgId == t.OrgId && x.GPSDvNo != null && x.GPSDvNo.ToUpper() == imei && x.VIN.ToUpper() == vin);

            if (row is null)
            {
                row = new GpsDlvMinutesAddress
                {
                    OrgId = t.OrgId,
                    DlvMnNo = dlvMnNo,
                    StorageCode = dto.StorageCode?.Trim().ToUpperInvariant(),
                    GPSDvNo = imei,
                    VIN = vin,
                    PointRegisCode = dto.PointRegisCode?.Trim().ToUpperInvariant(),
                    DealerCode = dto.DealerCode?.Trim().ToUpperInvariant(),
                    DlvEndGPSDateTime = now,
                    MapLongitude = dto.MapLongitude,
                    MapLatitude = dto.MapLatitude,
                    GPSAddress = dto.GPSAddress?.Trim(),
                    GPSStatus = string.IsNullOrWhiteSpace(dto.GPSStatus) ? "1" : dto.GPSStatus.Trim(),
                    CallGPSStatus = "OK",
                    Remark = dto.Remark?.Trim(),
                    LogLUDateTime = now,
                    LogLUBy = who
                };
                db.GpsDlvMinutesAddresses.Add(row);
            }
            else
            {
                if (dto.StorageCode is not null) row.StorageCode = dto.StorageCode.Trim().ToUpperInvariant();
                if (dto.PointRegisCode is not null) row.PointRegisCode = dto.PointRegisCode.Trim().ToUpperInvariant();
                if (dto.DealerCode is not null) row.DealerCode = dto.DealerCode.Trim().ToUpperInvariant();
                row.MapLongitude = dto.MapLongitude;
                row.MapLatitude = dto.MapLatitude;
                if (dto.GPSAddress is not null) row.GPSAddress = dto.GPSAddress.Trim();
                if (dto.GPSStatus is not null) row.GPSStatus = dto.GPSStatus.Trim();
                if (dto.Remark is not null) row.Remark = dto.Remark.Trim();
                row.DlvEndGPSDateTime = now;
                row.LogLUDateTime = now;
                row.LogLUBy = who;
            }

            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                row.Id,
                row.DlvMnNo,
                row.StorageCode,
                imei = row.GPSDvNo,
                row.VIN,
                longitude = row.MapLongitude,
                latitude = row.MapLatitude,
                address = row.GPSAddress,
                gpsStatus = row.GPSStatus,
                row.DealerCode,
                row.Remark,
                row.LogLUDateTime,
                row.LogLUBy
            });
        }).RequireAuthorization();

        // Partial PUT anti-wipe cho marker GPS
        app.MapPut("/api/ops/w5/googlemaps/markers/{id:long}", async (
            long id, W5GpsMarkerPatchDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            var row = await db.GpsDlvMinutesAddresses.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == id);
            if (row is null)
                return Results.NotFound(new { error = "GPS_DlvMinutesAddress_UpdateAuto", id });

            if (dto.MapLongitude.HasValue && (dto.MapLongitude < -180m || dto.MapLongitude > 180m))
                return Results.BadRequest(new { error = "GPS_DlvMinutesAddress_UpdateAuto_FromVeloca", message = "Kinh độ ngoài [-180..180]!" });
            if (dto.MapLatitude.HasValue && (dto.MapLatitude < -90m || dto.MapLatitude > 90m))
                return Results.BadRequest(new { error = "GPS_DlvMinutesAddress_UpdateAuto_FromVeloca", message = "Vĩ độ ngoài [-90..90]!" });

            if (dto.StorageCode is not null) row.StorageCode = dto.StorageCode.Trim().ToUpperInvariant();
            if (dto.DealerCode is not null) row.DealerCode = dto.DealerCode.Trim().ToUpperInvariant();
            if (dto.MapLongitude.HasValue) row.MapLongitude = dto.MapLongitude.Value;
            if (dto.MapLatitude.HasValue) row.MapLatitude = dto.MapLatitude.Value;
            if (dto.GPSAddress is not null) row.GPSAddress = dto.GPSAddress.Trim();
            if (dto.GPSStatus is not null) row.GPSStatus = dto.GPSStatus.Trim();
            if (dto.Remark is not null) row.Remark = dto.Remark.Trim();

            var now = DateTime.Now;
            row.DlvEndGPSDateTime = now;
            row.LogLUDateTime = now;
            row.LogLUBy = Actor(user);
            await db.SaveChangesAsync();

            return Results.Ok(new
            {
                row.Id,
                row.DlvMnNo,
                row.StorageCode,
                imei = row.GPSDvNo,
                row.VIN,
                longitude = row.MapLongitude,
                latitude = row.MapLatitude,
                address = row.GPSAddress,
                gpsStatus = row.GPSStatus,
                row.DealerCode,
                row.Remark,
                row.LogLUDateTime,
                row.LogLUBy
            });
        }).RequireAuthorization();

        app.MapGet("/api/ops/w5/googlemaps/logs", async (AppDbContext db, ITenantContext t) =>
        {
            var items = await db.GpsCallLogs
                .Where(l => l.OrgId == t.OrgId && l.FunctionName == "GetVehicleOnlineByListIMEI")
                .OrderByDescending(l => l.Id)
                .Take(30)
                .AsNoTracking().ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();

        // =====================================================================
        // 7. FrmGoogleMapsWebBrowser.cs — Cổng bản đồ Veloca theo Đại lý & User
        // Nguồn: TERP.HTCClient/Views/StoFGPS/FrmGoogleMapsWebBrowser.cs
        //        LoadUrl(): ?dealercode={DealerCode}&usercode={UserCode} (Test vs Prod Veloca URL)
        // =====================================================================
        app.MapGet("/api/ops/w5/googlemaps-web/portal", async (
            AppDbContext db, ITenantContext t, ClaimsPrincipal user, string? dealerCode, string? userCode, string? env) =>
        {
            var resolvedUserCode = string.IsNullOrWhiteSpace(userCode) ? Actor(user) : userCode.Trim();
            var resolvedDealer = (dealerCode ?? "").Trim().ToUpperInvariant();

            if (resolvedDealer.Length == 0)
            {
                var su = await db.SysUsers.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.UserCode.ToLower() == resolvedUserCode.ToLower());
                if (su?.DealerCode is not null) resolvedDealer = su.DealerCode.Trim().ToUpperInvariant();
            }

            var cfgEnv = await db.Configs.FirstOrDefaultAsync(c => c.OrgId == t.OrgId && c.ConfigKey == "VelocaPortalEnv");
            var cfgTestUrl = await db.Configs.FirstOrDefaultAsync(c => c.OrgId == t.OrgId && c.ConfigKey == "VelocaPortalTestUrl");
            var cfgProdUrl = await db.Configs.FirstOrDefaultAsync(c => c.OrgId == t.OrgId && c.ConfigKey == "VelocaPortalProdUrl");

            var activeEnv = !string.IsNullOrWhiteSpace(env)
                ? env.Trim().ToLowerInvariant()
                : (cfgEnv?.ConfigValue?.Trim().ToLowerInvariant() ?? "test");
            if (activeEnv != "test" && activeEnv != "prod")
                return Results.BadRequest(new { error = "GPS_DlvMinutesAddress_UpdateAuto_FromVeloca", message = "Môi trường Veloca chỉ nhận 'test' hoặc 'prod'!" });

            var baseUrl = activeEnv == "prod"
                ? (cfgProdUrl?.ConfigValue ?? "https://hyundai.veloca.vn:8789/")
                : (cfgTestUrl?.ConfigValue ?? "http://testhyundai.veloca.vn:8787");

            var param = $"?dealercode={Uri.EscapeDataString(resolvedDealer)}&usercode={Uri.EscapeDataString(resolvedUserCode)}";
            var portalUrl = baseUrl.TrimEnd('?') + param;

            var balQ = db.GpsBalances.Where(b => b.OrgId == t.OrgId);
            var markerQ = db.GpsDlvMinutesAddresses.Where(m => m.OrgId == t.OrgId);
            if (resolvedDealer.Length > 0)
            {
                balQ = balQ.Where(b => b.DealerCode != null && b.DealerCode.ToUpper() == resolvedDealer);
                markerQ = markerQ.Where(m => m.DealerCode != null && m.DealerCode.ToUpper() == resolvedDealer);
            }

            var balances = await balQ.OrderByDescending(b => b.Id).Take(100).AsNoTracking().ToListAsync();
            var markers = await markerQ.OrderByDescending(m => m.Id).Take(100).AsNoTracking().ToListAsync();
            var dealers = await db.Dealers
                .Where(d => d.OrgId == t.OrgId && (d.FlagActive == "1" || (d.FlagActive == null && d.Status == "1")))
                .OrderBy(d => d.DealerCode)
                .Select(d => new { d.DealerCode, d.DealerName })
                .ToListAsync();

            return Results.Ok(new
            {
                env = activeEnv,
                dealerCode = resolvedDealer,
                userCode = resolvedUserCode,
                baseUrl,
                portalUrl,
                testUrl = cfgTestUrl?.ConfigValue ?? "http://testhyundai.veloca.vn:8787",
                prodUrl = cfgProdUrl?.ConfigValue ?? "https://hyundai.veloca.vn:8789/",
                gpsVehiclesCount = markers.Count,
                gpsVehicles = markers.Select((m, idx) => new
                {
                    stt = idx + 1,
                    m.Id,
                    m.VIN,
                    imei = m.GPSDvNo,
                    m.DealerCode,
                    m.StorageCode,
                    longitude = m.MapLongitude,
                    latitude = m.MapLatitude,
                    address = m.GPSAddress,
                    gpsStatus = m.GPSStatus,
                    dateUpdate = m.DlvEndGPSDateTime ?? m.LogLUDateTime
                }),
                gpsBalancesCount = balances.Count,
                gpsBalances = balances.Select(b => new
                {
                    b.GpsDvNo,
                    b.Vin,
                    b.DealerCode,
                    b.StorageCode,
                    b.Address,
                    b.MapStatus,
                    b.InStatus,
                    b.BlockStatus
                }),
                dealers
            });
        }).RequireAuthorization();

        // Partial PUT anti-wipe cho cấu hình cổng Veloca (Configs)
        app.MapPut("/api/ops/w5/googlemaps-web/config", async (
            W5VelocaPortalConfigDto dto, AppDbContext db, ITenantContext t) =>
        {
            if (dto.Env is not null)
            {
                var e = dto.Env.Trim().ToLowerInvariant();
                if (e != "test" && e != "prod")
                    return Results.BadRequest(new { error = "GPS_DlvMinutesAddress_UpdateAuto_FromVeloca", message = "Môi trường chỉ nhận 'test' hoặc 'prod'!" });
                await UpsertSysConfigAsync(db, t.OrgId, "VelocaPortalEnv", e, "Môi trường cổng bản đồ Veloca (FrmGoogleMapsWebBrowser)");
            }
            if (dto.TestUrl is not null)
            {
                var u = dto.TestUrl.Trim();
                if (!Uri.TryCreate(u, UriKind.Absolute, out var testUri) || (testUri.Scheme != Uri.UriSchemeHttp && testUri.Scheme != Uri.UriSchemeHttps))
                    return Results.BadRequest(new { error = "GPS_DlvMinutesAddress_UpdateAuto_FromVeloca", message = "TestUrl không hợp lệ (chỉ nhận http/https)!" });
                await UpsertSysConfigAsync(db, t.OrgId, "VelocaPortalTestUrl", u, "URL Veloca môi trường Test");
            }
            if (dto.ProdUrl is not null)
            {
                var u = dto.ProdUrl.Trim();
                if (!Uri.TryCreate(u, UriKind.Absolute, out var prodUri) || (prodUri.Scheme != Uri.UriSchemeHttp && prodUri.Scheme != Uri.UriSchemeHttps))
                    return Results.BadRequest(new { error = "GPS_DlvMinutesAddress_UpdateAuto_FromVeloca", message = "ProdUrl không hợp lệ (chỉ nhận http/https)!" });
                await UpsertSysConfigAsync(db, t.OrgId, "VelocaPortalProdUrl", u, "URL Veloca môi trường Production");
            }

            await db.SaveChangesAsync();
            var envVal = (await db.Configs.FirstOrDefaultAsync(c => c.OrgId == t.OrgId && c.ConfigKey == "VelocaPortalEnv"))?.ConfigValue ?? "test";
            var testVal = (await db.Configs.FirstOrDefaultAsync(c => c.OrgId == t.OrgId && c.ConfigKey == "VelocaPortalTestUrl"))?.ConfigValue ?? "http://testhyundai.veloca.vn:8787";
            var prodVal = (await db.Configs.FirstOrDefaultAsync(c => c.OrgId == t.OrgId && c.ConfigKey == "VelocaPortalProdUrl"))?.ConfigValue ?? "https://hyundai.veloca.vn:8789/";

            return Results.Ok(new { env = envVal, testUrl = testVal, prodUrl = prodVal, message = "Đã lưu cấu hình Veloca GPS!" });
        }).RequireAuthorization();

        return app;
    }

    private static async Task UpsertSysConfigAsync(AppDbContext db, Guid orgId, string key, string val, string desc)
    {
        var row = await db.Configs.FirstOrDefaultAsync(c => c.OrgId == orgId && c.ConfigKey == key);
        if (row is null)
        {
            db.Configs.Add(new SysConfig
            {
                OrgId = orgId,
                ConfigKey = key,
                ConfigValue = val,
                Description = desc,
                UpdatedAt = DateTime.Now
            });
        }
        else
        {
            row.ConfigValue = val;
            row.Description = desc;
            row.UpdatedAt = DateTime.Now;
        }
    }
}

public sealed record W5CertificateUpsertDto(string? DepartmentCode, string? SMType, string? CertificateCode, string? CertificateName, string? FlagActive = "1");
public sealed record W5CertificatePatchDto(string? DepartmentCode, string? SMType, string? CertificateName, string? FlagActive);

public sealed record W5BankUserCreateDto(string? UserCode, string? UserName, string? Password, string? DealerCode, string? BankCode, string? FlagSysAdmin = "0", string? FlagSysViewer = "0", string? FlagActive = "1");
public sealed record W5BankUserPatchDto(string? UserName, string? DealerCode, string? BankCode, string? FlagSysAdmin, string? FlagSysViewer, string? FlagActive);
public sealed record W5BankLoginDto(string? UserCode, string? Password, string? LanguageCode = "vi", string? OtherInfo = null);
public sealed record W5ChangePasswordDto(string? UserCode, string? OldPassword, string? NewPassword, string? ConfirmNewPassword);

public sealed record W5CarColorRowDto(
    string? FlagIsDelete, string? ModelCode, string? ColorCode, string? ColorExtType, string? ColorExtCode,
    string? ColorExtName, string? ColorExtNameVN, string? ColorIntCode, string? ColorIntName, string? ColorIntNameVN,
    decimal? ColorFee, string? FlagActive, string? Remark, string? SpecCode);
public sealed record W5CarColorBatchSaveDto(List<W5CarColorRowDto>? Rows);
public sealed record W5CarColorPatchDto(
    string? ColorExtType, string? ColorExtCode, string? ColorExtName, string? ColorExtNameVN,
    string? ColorIntCode, string? ColorIntName, string? ColorIntNameVN,
    decimal? ColorFee, string? FlagActive, string? Remark, string? SpecCode);

public sealed record W5ConfigMapVinDtlRowDto(string? DCPType, decimal? ValPmtDepositPercentFrom, decimal? ValPmtDepositPercentTo, string? FlagIsExistGuarantee, string? FlagActive = "1");
public sealed record W5ConfigMapVinCarCarInputAddDto(string? CfgATMVIpCode, string? ModelCode, List<string>? ModelCodes, DateTime? EffDateStart, List<W5ConfigMapVinDtlRowDto>? Details);
public sealed record W5ConfigMapVinCarCarInputPatchDto(string? ModelCode, string? FlagActive, DateTime? EffDateEnd);

public sealed record W5DistrictRowDto(string? ProvinceCode, string? DistrictCode, string? DistrictName, string? FlagActive = "1");
public sealed record W5DistrictBatchSaveDto(List<W5DistrictRowDto>? UpsertRows, List<W5DistrictRowDto>? DeleteRows);
public sealed record W5DistrictPatchDto(string? DistrictName, string? FlagActive);

public sealed record W5GpsMarkerUpsertDto(string? DlvMnNo, string? StorageCode, string? GPSDvNo, string? VIN, string? PointRegisCode, string? DealerCode, decimal? MapLongitude, decimal? MapLatitude, string? GPSAddress, string? GPSStatus = "1", string? Remark = null);
public sealed record W5GpsMarkerPatchDto(string? StorageCode, string? DealerCode, decimal? MapLongitude, decimal? MapLatitude, string? GPSAddress, string? GPSStatus, string? Remark);

public sealed record W5VelocaPortalConfigDto(string? Env, string? TestUrl, string? ProdUrl);

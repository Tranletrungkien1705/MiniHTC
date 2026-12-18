using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using MiniHTC.Data;
using MiniHTC.Models;

namespace MiniHTC.Services;

/// <summary>
/// MiniHTC Wave 6 — Cụm 12 màn hình Operations / Admin / System / Common / Utility (tách riêng, gọi từ MapOperationsEndpoints — 0 dòng sửa Program.cs):
/// 1. FrmMngDepartment.cs (Mst_Department)
/// 2. FrmMngGroup.cs (Sys_Group)
/// 3. FrmMngUser.cs (Sys_User)
/// 4. FrmMapGrpUser.cs (Map_SysGroup_SysUser)
/// 5. FrmMapGrpObj.cs (Map_SysGroup_SysObject / Sys_Object)
/// 6. FrmLogin.cs (TERP.HTCClient — Sys_User / Mst_Dealer / Sys_SessionHist)
/// 7. FrmInsLogin.cs (TERP.InsClient — Sys_User / Mst_InsuranceCompany / Sys_SessionHist)
/// 8. FrmTranspLogin.cs (TERP.TranspClient — Sys_User / Mst_Transporter / Sys_SessionHist)
/// 9. FrmJobDuyetDonHangDuKien.cs (Mst_SettingRunJob)
/// 10. FrmUpdateSupport.cs (Dealer_Deal / Dealer_Deal_Detail)
/// 11. FrmMngConfig_MapVINCarCarInput.cs (Config_MapVINCarCarInput)
/// 12. FrmRegTool.cs (TERP.RegTool — SysConfig + AES/Base64 HTCConfig + .reg generator)
/// </summary>
public static class OperationsWave6Endpoints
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

    private static string EncryptHtcConfig(string plainText, string password)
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

    private static async Task RebuildW6CarCarInputEffChainAsync(AppDbContext db, Guid orgId, string modelCode, DateTime sysDate)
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

    private static async Task UpsertConfigAsync(AppDbContext db, Guid orgId, string key, string value, string desc)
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
            row.Description = desc;
            row.UpdatedAt = DateTime.Now;
        }
    }

    public static WebApplication MapOperationsWave6Endpoints(this WebApplication app)
    {
        // =====================================================================
        // 1. FrmMngDepartment.cs — Quản lý Phòng ban (Mst_Department)
        // Nguồn: TERP.HTCClient/Views/Admin/Dealer/FrmMngDepartment.cs
        //        DealerService.GetDepartment -> Mst_Department_Get_New20181115
        // =====================================================================
        app.MapGet("/api/ops/w6/departments", async (
            AppDbContext db, ITenantContext t, string? departmentCode, string? q, string? flagActive, bool? includeInactive, int? page, int? pageSize) =>
        {
            var query = db.Departments.Where(d => d.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(departmentCode))
            {
                var dc = departmentCode.Trim().ToUpperInvariant();
                query = query.Where(d => d.DepartmentCode == dc);
            }
            if (!string.IsNullOrWhiteSpace(q))
            {
                var pat = EscapeLikePattern(q);
                query = query.Where(d =>
                    EF.Functions.Like(d.DepartmentCode, pat, "\\")
                    || (d.DepartmentName != null && EF.Functions.Like(d.DepartmentName, pat, "\\"))
                    || (d.DepartmentDesc != null && EF.Functions.Like(d.DepartmentDesc, pat, "\\"))
                    || (d.Remark != null && EF.Functions.Like(d.Remark, pat, "\\")));
            }
            if (includeInactive != true)
            {
                var fl = string.IsNullOrWhiteSpace(flagActive) ? "1" : flagActive.Trim();
                query = query.Where(d => d.FlagActive == fl);
            }
            else if (!string.IsNullOrWhiteSpace(flagActive))
            {
                var fl = flagActive.Trim();
                query = query.Where(d => d.FlagActive == fl);
            }

            var p = Math.Max(1, page ?? 1);
            var ps = Math.Clamp(pageSize ?? 50, 1, 500);
            var total = await query.CountAsync();
            var list = await query
                .OrderBy(d => d.DepartmentCode)
                .Skip((p - 1) * ps)
                .Take(ps)
                .AsNoTracking().ToListAsync();

            var items = list.Select((d, idx) => new
            {
                stt = (p - 1) * ps + idx + 1,
                d.Id,
                d.DepartmentCode,
                d.DepartmentName,
                departmentDesc = d.DepartmentDesc ?? d.Remark,
                d.Remark,
                d.FlagActive,
                d.LogLUDateTime,
                d.LogLUBy,
                d.UpdatedAt
            }).ToList();

            return Results.Ok(new { total, page = p, pageSize = ps, count = items.Count, items });
        }).RequireAuthorization();

        app.MapPost("/api/ops/w6/departments", async (
            W6DepartmentUpsertDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            var code = (dto.DepartmentCode ?? "").Trim().ToUpperInvariant();
            if (code.Length == 0)
                return Results.BadRequest(new { error = "CommonAppData_MstDepartmentNotFound", message = "Mã phòng ban (DepartmentCode) không được để trống!" });

            var name = (dto.DepartmentName ?? "").Trim();
            if (name.Length == 0)
                return Results.BadRequest(new { error = "Mst_Department_Get", message = "Tên phòng ban (DepartmentName) không được để trống!" });

            var flag = string.IsNullOrWhiteSpace(dto.FlagActive) ? "1" : dto.FlagActive.Trim();
            if (flag != "1" && flag != "0")
                return Results.BadRequest(new { error = "CommonAppData_InvalidFlagActiveMstDepartmentNotMatch", flagActive = flag });

            var existing = await db.Departments.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DepartmentCode == code);
            if (existing is not null && dto.CreateOnly == true)
                return Results.BadRequest(new { error = "CommonAppData_MstDepartmentExist", departmentCode = code });

            var who = Actor(user);
            var now = DateTime.Now;
            var desc = dto.DepartmentDesc?.Trim() ?? dto.Remark?.Trim();

            if (existing is null)
            {
                existing = new Department
                {
                    OrgId = t.OrgId,
                    DepartmentCode = code,
                    DepartmentName = name,
                    DepartmentDesc = desc,
                    Remark = dto.Remark?.Trim() ?? desc,
                    FlagActive = flag,
                    LogLUDateTime = now,
                    LogLUBy = who,
                    UpdatedAt = now
                };
                db.Departments.Add(existing);
            }
            else
            {
                existing.DepartmentName = name;
                if (desc is not null) existing.DepartmentDesc = desc;
                if (dto.Remark is not null) existing.Remark = dto.Remark.Trim();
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
                existing.DepartmentName,
                departmentDesc = existing.DepartmentDesc ?? existing.Remark,
                existing.Remark,
                existing.FlagActive,
                existing.LogLUDateTime,
                existing.LogLUBy
            });
        }).RequireAuthorization();

        // Partial PUT anti-wipe cho Mst_Department
        app.MapPut("/api/ops/w6/departments/{code}", async (
            string code, W6DepartmentPatchDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            var dc = (code ?? "").Trim().ToUpperInvariant();
            var row = await db.Departments.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DepartmentCode == dc);
            if (row is null)
                return Results.NotFound(new { error = "CommonAppData_MstDepartmentNotFound", departmentCode = dc });

            if (dto.FlagActive is not null)
            {
                var fl = dto.FlagActive.Trim();
                if (fl != "1" && fl != "0")
                    return Results.BadRequest(new { error = "CommonAppData_InvalidFlagActiveMstDepartmentNotMatch", flagActive = fl });
                row.FlagActive = fl;
            }
            if (dto.DepartmentName is not null)
            {
                var nm = dto.DepartmentName.Trim();
                if (nm.Length == 0)
                    return Results.BadRequest(new { error = "Mst_Department_Get", message = "DepartmentName không được rỗng!" });
                row.DepartmentName = nm;
            }
            if (dto.DepartmentDesc is not null) row.DepartmentDesc = dto.DepartmentDesc.Trim();
            if (dto.Remark is not null) row.Remark = dto.Remark.Trim();

            row.LogLUDateTime = DateTime.Now;
            row.LogLUBy = Actor(user);
            row.UpdatedAt = DateTime.Now;
            await db.SaveChangesAsync();

            return Results.Ok(new
            {
                row.Id,
                row.DepartmentCode,
                row.DepartmentName,
                departmentDesc = row.DepartmentDesc ?? row.Remark,
                row.Remark,
                row.FlagActive,
                row.LogLUDateTime,
                row.LogLUBy
            });
        }).RequireAuthorization();

        app.MapDelete("/api/ops/w6/departments/{code}", async (
            string code, AppDbContext db, ITenantContext t) =>
        {
            var dc = (code ?? "").Trim().ToUpperInvariant();
            var row = await db.Departments.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DepartmentCode == dc);
            if (row is null)
                return Results.NotFound(new { error = "CommonAppData_MstDepartmentNotFound", departmentCode = dc });

            var hasCert = await db.SalesManTypeCertificates.AnyAsync(c => c.OrgId == t.OrgId && c.DepartmentCode == dc);
            if (hasCert)
                return Results.BadRequest(new { error = "CommonAppData_MstDepartmentExist", departmentCode = dc, message = "Phòng ban đang được tham chiếu bởi chứng chỉ loại nhân viên!" });

            db.Departments.Remove(row);
            await db.SaveChangesAsync();
            return Results.Ok(new { deleted = true, departmentCode = dc });
        }).RequireAuthorization();

        // =====================================================================
        // 2. FrmMngGroup.cs — Quản lý Nhóm người dùng (Sys_Group)
        // Nguồn: TERP.HTCClient/Views/Auth/FrmMngGroup.cs
        //        Biz.HTC.WH.cs:16285 (SysSaveGroup_New20181119)
        // =====================================================================
        app.MapGet("/api/ops/w6/auth/groups", async (
            AppDbContext db, ITenantContext t, string? q, string? flagActive, string? dealerCode, int? page, int? pageSize) =>
        {
            var query = db.SysGroups.Where(g => g.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(flagActive))
            {
                var fl = flagActive.Trim();
                query = query.Where(g => g.FlagActive == fl);
            }
            if (!string.IsNullOrWhiteSpace(dealerCode))
            {
                var dl = dealerCode.Trim().ToUpperInvariant();
                query = query.Where(g => g.DealerCode == dl);
            }
            if (!string.IsNullOrWhiteSpace(q))
            {
                var pat = EscapeLikePattern(q);
                query = query.Where(g =>
                    EF.Functions.Like(g.GroupCode, pat, "\\")
                    || (g.GroupName != null && EF.Functions.Like(g.GroupName, pat, "\\")));
            }

            var p = Math.Max(1, page ?? 1);
            var ps = Math.Clamp(pageSize ?? 50, 1, 500);
            var total = await query.CountAsync();
            var list = await query
                .OrderBy(g => g.GroupCode)
                .Skip((p - 1) * ps)
                .Take(ps)
                .AsNoTracking().ToListAsync();

            var gCodes = list.Select(g => g.GroupCode).ToList();
            var userCounts = (await db.MapSysGroupSysUsers
                .Where(m => m.OrgId == t.OrgId && gCodes.Contains(m.GroupCode))
                .Select(m => m.GroupCode)
                .ToListAsync())
                .GroupBy(c => c, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.Count(), StringComparer.OrdinalIgnoreCase);

            var objCounts = (await db.MapSysGroupSysObjects
                .Where(m => m.OrgId == t.OrgId && gCodes.Contains(m.GroupCode))
                .Select(m => m.GroupCode)
                .ToListAsync())
                .GroupBy(c => c, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.Count(), StringComparer.OrdinalIgnoreCase);

            var items = list.Select((g, idx) => new
            {
                stt = (p - 1) * ps + idx + 1,
                g.Id,
                g.GroupCode,
                g.GroupName,
                g.PartnerCode,
                g.DealerCode,
                g.IsReadOnly,
                g.FlagActive,
                userCount = userCounts.TryGetValue(g.GroupCode, out var uc) ? uc : 0,
                objectCount = objCounts.TryGetValue(g.GroupCode, out var oc) ? oc : 0,
                g.LogLUDateTime,
                g.LogLUBy
            }).ToList();

            return Results.Ok(new { total, page = p, pageSize = ps, count = items.Count, items });
        }).RequireAuthorization();

        app.MapGet("/api/ops/w6/auth/groups/{groupCode}", async (
            string groupCode, AppDbContext db, ITenantContext t) =>
        {
            var gc = (groupCode ?? "").Trim().ToUpperInvariant();
            var grp = await db.SysGroups.FirstOrDefaultAsync(g => g.OrgId == t.OrgId && g.GroupCode == gc);
            if (grp is null)
                return Results.NotFound(new { error = "SysSaveGroup", groupCode = gc });

            var mappedUserCodes = (await db.MapSysGroupSysUsers
                .Where(m => m.OrgId == t.OrgId && m.GroupCode == gc)
                .Select(m => m.UserCode)
                .ToListAsync())
                .Select(x => x.ToLowerInvariant())
                .Distinct()
                .ToList();
            var users = await db.SysUsers
                .Where(u => u.OrgId == t.OrgId && mappedUserCodes.Contains(u.UserCode.ToLower()))
                .OrderBy(u => u.UserCode)
                .Select(u => new
                {
                    u.UserCode,
                    u.UserName,
                    u.DealerCode,
                    u.FlagActive,
                    u.FlagSysAdmin,
                    u.FlagSysViewer
                })
                .ToListAsync();

            var mappedObjCodes = await db.MapSysGroupSysObjects
                .Where(m => m.OrgId == t.OrgId && m.GroupCode == gc)
                .Select(m => m.ObjectCode)
                .ToListAsync();
            var objects = await db.SysObjects
                .Where(o => o.OrgId == t.OrgId && mappedObjCodes.Contains(o.ObjectCode))
                .OrderBy(o => o.ObjectCode)
                .Select(o => new
                {
                    o.ObjectCode,
                    o.ObjectType,
                    o.ObjectName,
                    o.PartnerCode,
                    o.FlagActive
                })
                .ToListAsync();

            return Results.Ok(new
            {
                grp.Id,
                grp.GroupCode,
                grp.GroupName,
                grp.PartnerCode,
                grp.DealerCode,
                grp.IsReadOnly,
                grp.FlagActive,
                grp.LogLUDateTime,
                grp.LogLUBy,
                users = users.Select((u, i) => new { stt = i + 1, u.UserCode, u.UserName, u.DealerCode, u.FlagActive, u.FlagSysAdmin, u.FlagSysViewer }),
                objects = objects.Select((o, i) => new { stt = i + 1, o.ObjectCode, o.ObjectType, o.ObjectName, o.PartnerCode, o.FlagActive })
            });
        }).RequireAuthorization();

        app.MapPost("/api/ops/w6/auth/groups", async (
            W6SysGroupUpsertDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            var code = (dto.GroupCode ?? "").Trim().ToUpperInvariant();
            if (code.Length == 0)
                return Results.BadRequest(new { error = "SysSaveGroup_TableNotFound", message = "Mã nhóm (GroupCode) không được trống!" });

            var name = (dto.GroupName ?? "").Trim();
            if (name.Length == 0)
                return Results.BadRequest(new { error = "SysSaveGroup", message = "Tên nhóm (GroupName) không được trống!" });

            var flag = string.IsNullOrWhiteSpace(dto.FlagActive) ? "1" : dto.FlagActive.Trim();
            if (flag != "1" && flag != "0")
                return Results.BadRequest(new { error = "SysSaveGroup", flagActive = flag, message = "FlagActive chỉ nhận '1' hoặc '0'!" });

            var existing = await db.SysGroups.FirstOrDefaultAsync(g => g.OrgId == t.OrgId && g.GroupCode == code);
            if (existing is not null && dto.CreateOnly == true)
                return Results.BadRequest(new { error = "SysSaveGroup", groupCode = code, message = "Mã nhóm đã tồn tại!" });

            var who = Actor(user);
            var now = DateTime.Now;
            if (existing is null)
            {
                existing = new SysGroup
                {
                    OrgId = t.OrgId,
                    GroupCode = code,
                    GroupName = name,
                    PartnerCode = string.IsNullOrWhiteSpace(dto.PartnerCode) ? "DESKTOPAPPHTC" : dto.PartnerCode.Trim().ToUpperInvariant(),
                    DealerCode = dto.DealerCode?.Trim().ToUpperInvariant(),
                    IsReadOnly = dto.IsReadOnly,
                    FlagActive = flag,
                    LogLUDateTime = now,
                    LogLUBy = who
                };
                db.SysGroups.Add(existing);
            }
            else
            {
                existing.GroupName = name;
                if (dto.PartnerCode is not null) existing.PartnerCode = dto.PartnerCode.Trim().ToUpperInvariant();
                if (dto.DealerCode is not null) existing.DealerCode = dto.DealerCode.Trim().ToUpperInvariant();
                if (dto.IsReadOnly is not null) existing.IsReadOnly = dto.IsReadOnly;
                existing.FlagActive = flag;
                existing.LogLUDateTime = now;
                existing.LogLUBy = who;
            }

            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                existing.Id,
                existing.GroupCode,
                existing.GroupName,
                existing.PartnerCode,
                existing.DealerCode,
                existing.IsReadOnly,
                existing.FlagActive,
                existing.LogLUDateTime,
                existing.LogLUBy
            });
        }).RequireAuthorization();

        // Partial PUT anti-wipe cho Sys_Group
        app.MapPut("/api/ops/w6/auth/groups/{groupCode}", async (
            string groupCode, W6SysGroupPatchDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            var gc = (groupCode ?? "").Trim().ToUpperInvariant();
            var row = await db.SysGroups.FirstOrDefaultAsync(g => g.OrgId == t.OrgId && g.GroupCode == gc);
            if (row is null)
                return Results.NotFound(new { error = "SysSaveGroup", groupCode = gc });

            if (dto.FlagActive is not null)
            {
                var fl = dto.FlagActive.Trim();
                if (fl != "1" && fl != "0")
                    return Results.BadRequest(new { error = "SysSaveGroup", flagActive = fl });
                row.FlagActive = fl;
            }
            if (dto.GroupName is not null)
            {
                var gn = dto.GroupName.Trim();
                if (gn.Length == 0)
                    return Results.BadRequest(new { error = "SysSaveGroup", message = "GroupName không được rỗng!" });
                row.GroupName = gn;
            }
            if (dto.PartnerCode is not null) row.PartnerCode = dto.PartnerCode.Trim().ToUpperInvariant();
            if (dto.DealerCode is not null) row.DealerCode = dto.DealerCode.Trim().ToUpperInvariant();
            if (dto.IsReadOnly is not null) row.IsReadOnly = dto.IsReadOnly;

            row.LogLUDateTime = DateTime.Now;
            row.LogLUBy = Actor(user);
            await db.SaveChangesAsync();

            return Results.Ok(new
            {
                row.Id,
                row.GroupCode,
                row.GroupName,
                row.PartnerCode,
                row.DealerCode,
                row.IsReadOnly,
                row.FlagActive,
                row.LogLUDateTime,
                row.LogLUBy
            });
        }).RequireAuthorization();

        app.MapDelete("/api/ops/w6/auth/groups/{groupCode}", async (
            string groupCode, AppDbContext db, ITenantContext t) =>
        {
            var gc = (groupCode ?? "").Trim().ToUpperInvariant();
            var grp = await db.SysGroups.FirstOrDefaultAsync(g => g.OrgId == t.OrgId && g.GroupCode == gc);
            if (grp is null)
                return Results.NotFound(new { error = "SysSaveGroup", groupCode = gc });

            await using var tx = await db.Database.BeginTransactionAsync();
            try
            {
                var mapUsers = await db.MapSysGroupSysUsers.Where(m => m.OrgId == t.OrgId && m.GroupCode == gc).ToListAsync();
                var mapObjs = await db.MapSysGroupSysObjects.Where(m => m.OrgId == t.OrgId && m.GroupCode == gc).ToListAsync();
                db.MapSysGroupSysUsers.RemoveRange(mapUsers);
                db.MapSysGroupSysObjects.RemoveRange(mapObjs);
                db.SysGroups.Remove(grp);
                await db.SaveChangesAsync();
                await tx.CommitAsync();
                return Results.Ok(new { deleted = true, groupCode = gc, removedUserMaps = mapUsers.Count, removedObjectMaps = mapObjs.Count });
            }
            catch
            {
                await tx.RollbackAsync();
                db.ChangeTracker.Clear();
                throw;
            }
        }).RequireAuthorization();

        // =====================================================================
        // 3. FrmMngUser.cs — Quản lý Người dùng hệ thống (Sys_User)
        // Nguồn: TERP.HTCClient/Views/Auth/FrmMngUser.cs
        //        Biz.HTC.WH.cs:16095 (SysSaveUser_New20181119 / SysResetUserPassword_New20181119)
        // =====================================================================
        app.MapGet("/api/ops/w6/auth/users/init", async (AppDbContext db, ITenantContext t) =>
        {
            var dealers = await db.Dealers.Where(d => d.OrgId == t.OrgId && (d.FlagActive == "1" || d.Status == "1"))
                .OrderBy(d => d.DealerCode).Select(d => new { d.DealerCode, d.DealerName }).Take(200).ToListAsync();
            var banks = await db.MstBanks.Where(b => b.OrgId == t.OrgId && b.FlagActive == "1")
                .OrderBy(b => b.BankCode).Select(b => new { b.BankCode, b.BankName }).Take(200).ToListAsync();
            var transporters = await db.Transporters.Where(x => x.OrgId == t.OrgId && x.FlagActive == "1")
                .OrderBy(x => x.TransporterCode).Select(x => new { x.TransporterCode, x.TransporterName }).Take(200).ToListAsync();
            var insCompanies = await db.MstInsuranceCompanies.Where(x => x.OrgId == t.OrgId && x.FlagActive == "1")
                .OrderBy(x => x.InsCompanyCode).Select(x => new { x.InsCompanyCode, x.InsCompanyName }).Take(200).ToListAsync();

            return Results.Ok(new { dealers, banks, transporters, insCompanies });
        }).RequireAuthorization();

        app.MapGet("/api/ops/w6/auth/users", async (
            AppDbContext db, ITenantContext t, string? q, string? dealerCode, string? bankCode, string? flagActive, int? page, int? pageSize) =>
        {
            var query = db.SysUsers.Where(u => u.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(dealerCode))
            {
                var dl = dealerCode.Trim().ToUpperInvariant();
                query = query.Where(u => u.DealerCode == dl);
            }
            if (!string.IsNullOrWhiteSpace(bankCode))
            {
                var bc = bankCode.Trim().ToUpperInvariant();
                query = query.Where(u => u.BankCode == bc);
            }
            if (!string.IsNullOrWhiteSpace(flagActive))
            {
                var fl = flagActive.Trim();
                query = query.Where(u => u.FlagActive == fl);
            }
            if (!string.IsNullOrWhiteSpace(q))
            {
                var pat = EscapeLikePattern(q);
                query = query.Where(u =>
                    EF.Functions.Like(u.UserCode, pat, "\\")
                    || (u.UserName != null && EF.Functions.Like(u.UserName, pat, "\\")));
            }

            var p = Math.Max(1, page ?? 1);
            var ps = Math.Clamp(pageSize ?? 50, 1, 500);
            var total = await query.CountAsync();
            var users = await query
                .OrderBy(u => u.UserCode)
                .Skip((p - 1) * ps)
                .Take(ps)
                .AsNoTracking().ToListAsync();

            var items = users.Select((u, idx) => new
            {
                stt = (p - 1) * ps + idx + 1,
                u.Id,
                u.UserCode,
                u.UserName,
                u.PartnerCode,
                u.DealerCode,
                u.BankCode,
                u.TransporterCode,
                u.InsCompanyCode,
                u.FlagSysAdmin,
                u.FlagSysViewer,
                u.FlagActive,
                hasPassword = !string.IsNullOrWhiteSpace(u.UserPasswordHash)
            }).ToList();

            return Results.Ok(new { total, page = p, pageSize = ps, count = items.Count, items });
        }).RequireAuthorization();

        app.MapGet("/api/ops/w6/auth/users/{userCode}", async (
            string userCode, AppDbContext db, ITenantContext t) =>
        {
            var uc = (userCode ?? "").Trim();
            var u = await db.SysUsers.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.UserCode.ToLower() == uc.ToLower());
            if (u is null)
                return Results.NotFound(new { error = "CommonAppData_SysUserNotFound", userCode = uc });

            var groupCodes = (await db.MapSysGroupSysUsers
                .Where(m => m.OrgId == t.OrgId && m.UserCode.ToLower() == u.UserCode.ToLower())
                .Select(m => m.GroupCode)
                .ToListAsync())
                .Select(c => c.ToLowerInvariant())
                .Distinct()
                .ToList();
            var groups = await db.SysGroups
                .Where(g => g.OrgId == t.OrgId && groupCodes.Contains(g.GroupCode.ToLower()))
                .OrderBy(g => g.GroupCode)
                .Select(g => new { g.GroupCode, g.GroupName, g.FlagActive })
                .ToListAsync();

            var objCodes = (await db.MapSysGroupSysObjects
                .Where(m => m.OrgId == t.OrgId && groupCodes.Contains(m.GroupCode.ToLower()))
                .Select(m => m.ObjectCode)
                .ToListAsync())
                .Select(c => c.ToLowerInvariant())
                .Distinct()
                .ToList();
            var objects = await db.SysObjects
                .Where(o => o.OrgId == t.OrgId && objCodes.Contains(o.ObjectCode.ToLower()))
                .OrderBy(o => o.ObjectCode)
                .Select(o => new { o.ObjectCode, o.ObjectType, o.ObjectName, o.PartnerCode, o.FlagActive })
                .ToListAsync();

            return Results.Ok(new
            {
                u.Id,
                u.UserCode,
                u.UserName,
                u.PartnerCode,
                u.DealerCode,
                u.BankCode,
                u.TransporterCode,
                u.InsCompanyCode,
                u.FlagSysAdmin,
                u.FlagSysViewer,
                u.FlagActive,
                hasPassword = !string.IsNullOrWhiteSpace(u.UserPasswordHash),
                groups = groups.Select((g, i) => new { stt = i + 1, g.GroupCode, g.GroupName, g.FlagActive }),
                objects = objects.Select((o, i) => new { stt = i + 1, o.ObjectCode, o.ObjectType, o.ObjectName, o.PartnerCode, o.FlagActive })
            });
        }).RequireAuthorization();

        app.MapPost("/api/ops/w6/auth/users", async (
            W6SysUserUpsertDto dto, AppDbContext db, ITenantContext t) =>
        {
            var code = (dto.UserCode ?? "").Trim();
            var name = (dto.UserName ?? "").Trim();
            if (code.Length == 0 || name.Length == 0)
                return Results.BadRequest(new { error = "SysSaveUser", message = "UserCode và UserName không được để trống!" });

            var flag = string.IsNullOrWhiteSpace(dto.FlagActive) ? "1" : dto.FlagActive.Trim();
            if (flag != "1" && flag != "0")
                return Results.BadRequest(new { error = "CommonAppData_SysUserInvalidFlagActive", flagActive = flag });

            if (!string.IsNullOrWhiteSpace(dto.BankCode))
            {
                var bc = dto.BankCode.Trim().ToUpperInvariant();
                var ok = await db.MstBanks.AnyAsync(b => b.OrgId == t.OrgId && b.BankCode == bc && b.FlagActive == "1");
                if (!ok) return Results.BadRequest(new { error = "CommonAppData_BankCodeNotFound", bankCode = bc });
            }
            if (!string.IsNullOrWhiteSpace(dto.TransporterCode))
            {
                var tc = dto.TransporterCode.Trim().ToUpperInvariant();
                var ok = await db.Transporters.AnyAsync(x => x.OrgId == t.OrgId && x.TransporterCode == tc && x.FlagActive == "1");
                if (!ok) return Results.BadRequest(new { error = "Sys_User_LoginTransp_InvalidTranspCode", transporterCode = tc });
            }
            if (!string.IsNullOrWhiteSpace(dto.InsCompanyCode))
            {
                var ic = dto.InsCompanyCode.Trim().ToUpperInvariant();
                var ok = await db.MstInsuranceCompanies.AnyAsync(x => x.OrgId == t.OrgId && x.InsCompanyCode == ic && x.FlagActive == "1");
                if (!ok) return Results.BadRequest(new { error = "CmApp_Mst_InsuranceCompany_InsCompanyCodeNotFound", insCompanyCode = ic });
            }

            var existing = await db.SysUsers.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.UserCode.ToLower() == code.ToLower());
            if (existing is null)
            {
                var pwd = dto.Password ?? "";
                if (pwd.Length < 6 || pwd == "********")
                    return Results.BadRequest(new { error = "SysSaveUser", message = "Mật khẩu tạo mới phải dài ít nhất 6 ký tự!" });

                existing = new SysUser
                {
                    OrgId = t.OrgId,
                    UserCode = code,
                    UserName = name,
                    UserPasswordHash = Sha256Hex(pwd),
                    PartnerCode = string.IsNullOrWhiteSpace(dto.PartnerCode) ? "DESKTOPAPPHTC" : dto.PartnerCode.Trim().ToUpperInvariant(),
                    DealerCode = string.IsNullOrWhiteSpace(dto.DealerCode) ? null : dto.DealerCode.Trim().ToUpperInvariant(),
                    BankCode = string.IsNullOrWhiteSpace(dto.BankCode) ? null : dto.BankCode.Trim().ToUpperInvariant(),
                    TransporterCode = string.IsNullOrWhiteSpace(dto.TransporterCode) ? null : dto.TransporterCode.Trim().ToUpperInvariant(),
                    InsCompanyCode = string.IsNullOrWhiteSpace(dto.InsCompanyCode) ? null : dto.InsCompanyCode.Trim().ToUpperInvariant(),
                    FlagSysAdmin = string.IsNullOrWhiteSpace(dto.FlagSysAdmin) ? "0" : dto.FlagSysAdmin.Trim(),
                    FlagSysViewer = string.IsNullOrWhiteSpace(dto.FlagSysViewer) ? "0" : dto.FlagSysViewer.Trim(),
                    FlagActive = flag
                };
                db.SysUsers.Add(existing);
            }
            else
            {
                if (dto.CreateOnly == true)
                    return Results.BadRequest(new { error = "CommonAppData_SysUserFound", userCode = code });

                // Luật PasswordTemplate "********" (FrmMngUser.cs:524): bỏ qua đổi mật khẩu nếu giữ nguyên template
                if (!string.IsNullOrWhiteSpace(dto.Password) && dto.Password != "********")
                {
                    if (dto.Password.Length < 6)
                        return Results.BadRequest(new { error = "SysSaveUser", message = "Mật khẩu phải dài ít nhất 6 ký tự!" });
                    existing.UserPasswordHash = Sha256Hex(dto.Password);
                }
                existing.UserName = name;
                if (dto.PartnerCode is not null) existing.PartnerCode = dto.PartnerCode.Trim().ToUpperInvariant();
                if (dto.DealerCode is not null) existing.DealerCode = string.IsNullOrWhiteSpace(dto.DealerCode) ? null : dto.DealerCode.Trim().ToUpperInvariant();
                if (dto.BankCode is not null) existing.BankCode = string.IsNullOrWhiteSpace(dto.BankCode) ? null : dto.BankCode.Trim().ToUpperInvariant();
                if (dto.TransporterCode is not null) existing.TransporterCode = string.IsNullOrWhiteSpace(dto.TransporterCode) ? null : dto.TransporterCode.Trim().ToUpperInvariant();
                if (dto.InsCompanyCode is not null) existing.InsCompanyCode = string.IsNullOrWhiteSpace(dto.InsCompanyCode) ? null : dto.InsCompanyCode.Trim().ToUpperInvariant();
                if (dto.FlagSysAdmin is not null) existing.FlagSysAdmin = dto.FlagSysAdmin.Trim();
                if (dto.FlagSysViewer is not null) existing.FlagSysViewer = dto.FlagSysViewer.Trim();
                existing.FlagActive = flag;
            }

            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                existing.Id,
                existing.UserCode,
                existing.UserName,
                existing.PartnerCode,
                existing.DealerCode,
                existing.BankCode,
                existing.TransporterCode,
                existing.InsCompanyCode,
                existing.FlagSysAdmin,
                existing.FlagSysViewer,
                existing.FlagActive,
                hasPassword = !string.IsNullOrWhiteSpace(existing.UserPasswordHash)
            });
        }).RequireAuthorization();

        // Partial PUT anti-wipe cho Sys_User (tuyệt đối không xóa hash hoặc trường null)
        app.MapPut("/api/ops/w6/auth/users/{userCode}", async (
            string userCode, W6SysUserPatchDto dto, AppDbContext db, ITenantContext t) =>
        {
            var uc = (userCode ?? "").Trim();
            var u = await db.SysUsers.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.UserCode.ToLower() == uc.ToLower());
            if (u is null)
                return Results.NotFound(new { error = "CommonAppData_SysUserNotFound", userCode = uc });

            if (dto.FlagActive is not null)
            {
                var fl = dto.FlagActive.Trim();
                if (fl != "1" && fl != "0")
                    return Results.BadRequest(new { error = "CommonAppData_SysUserInvalidFlagActive", flagActive = fl });
                u.FlagActive = fl;
            }
            if (dto.UserName is not null) u.UserName = dto.UserName.Trim();
            if (dto.PartnerCode is not null) u.PartnerCode = dto.PartnerCode.Trim().ToUpperInvariant();
            if (dto.DealerCode is not null) u.DealerCode = string.IsNullOrWhiteSpace(dto.DealerCode) ? null : dto.DealerCode.Trim().ToUpperInvariant();
            if (dto.BankCode is not null) u.BankCode = string.IsNullOrWhiteSpace(dto.BankCode) ? null : dto.BankCode.Trim().ToUpperInvariant();
            if (dto.TransporterCode is not null) u.TransporterCode = string.IsNullOrWhiteSpace(dto.TransporterCode) ? null : dto.TransporterCode.Trim().ToUpperInvariant();
            if (dto.InsCompanyCode is not null) u.InsCompanyCode = string.IsNullOrWhiteSpace(dto.InsCompanyCode) ? null : dto.InsCompanyCode.Trim().ToUpperInvariant();
            if (dto.FlagSysAdmin is not null) u.FlagSysAdmin = dto.FlagSysAdmin.Trim();
            if (dto.FlagSysViewer is not null) u.FlagSysViewer = dto.FlagSysViewer.Trim();

            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                u.Id,
                u.UserCode,
                u.UserName,
                u.PartnerCode,
                u.DealerCode,
                u.BankCode,
                u.TransporterCode,
                u.InsCompanyCode,
                u.FlagSysAdmin,
                u.FlagSysViewer,
                u.FlagActive,
                hasPassword = !string.IsNullOrWhiteSpace(u.UserPasswordHash)
            });
        }).RequireAuthorization();

        app.MapPost("/api/ops/w6/auth/users/{userCode}/reset-password", async (
            string userCode, W6SysUserResetPwdDto dto, AppDbContext db, ITenantContext t) =>
        {
            var uc = (userCode ?? "").Trim();
            var newPwd = (dto.NewPassword ?? "").Trim();
            if (newPwd.Length < 6)
                return Results.BadRequest(new { error = "SysResetUserPassword", message = "Mật khẩu mới phải dài ít nhất 6 ký tự!" });

            var u = await db.SysUsers.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.UserCode.ToLower() == uc.ToLower());
            if (u is null)
                return Results.NotFound(new { error = "CommonAppData_SysUserNotFound", userCode = uc });

            u.UserPasswordHash = Sha256Hex(newPwd);
            await db.SaveChangesAsync();
            return Results.Ok(new { reset = true, u.UserCode, message = "Đã đặt lại mật khẩu thành công!" });
        }).RequireAuthorization();

        app.MapDelete("/api/ops/w6/auth/users/{userCode}", async (
            string userCode, AppDbContext db, ITenantContext t) =>
        {
            var uc = (userCode ?? "").Trim();
            var u = await db.SysUsers.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.UserCode.ToLower() == uc.ToLower());
            if (u is null)
                return Results.NotFound(new { error = "CommonAppData_SysUserNotFound", userCode = uc });

            await using var tx = await db.Database.BeginTransactionAsync();
            try
            {
                var maps = await db.MapSysGroupSysUsers
                    .Where(m => m.OrgId == t.OrgId && m.UserCode.ToLower() == u.UserCode.ToLower())
                    .ToListAsync();
                db.MapSysGroupSysUsers.RemoveRange(maps);
                db.SysUsers.Remove(u);
                await db.SaveChangesAsync();
                await tx.CommitAsync();
                return Results.Ok(new { deleted = true, userCode = u.UserCode, removedGroupMaps = maps.Count });
            }
            catch
            {
                await tx.RollbackAsync();
                db.ChangeTracker.Clear();
                throw;
            }
        }).RequireAuthorization();

        // =====================================================================
        // 4. FrmMapGrpUser.cs — Phân nhóm người dùng (Map_SysGroup_SysUser)
        // Nguồn: TERP.HTCClient/Views/Auth/FrmMapGrpUser.cs
        //        Biz.HTC.WH.cs:16421 (SysSaveMapSysGroupSysUser_New20181119)
        // =====================================================================
        app.MapGet("/api/ops/w6/auth/map-group-user", async (
            AppDbContext db, ITenantContext t, string? groupCode) =>
        {
            var groups = await db.SysGroups
                .Where(g => g.OrgId == t.OrgId)
                .OrderBy(g => g.GroupCode)
                .Select(g => new { g.GroupCode, g.GroupName, g.DealerCode, g.FlagActive })
                .ToListAsync();

            var allUsers = await db.SysUsers
                .Where(u => u.OrgId == t.OrgId)
                .OrderBy(u => u.UserCode)
                .Select(u => new { u.UserCode, u.UserName, u.DealerCode, u.FlagActive })
                .ToListAsync();

            var selectedGroup = string.IsNullOrWhiteSpace(groupCode)
                ? groups.FirstOrDefault()?.GroupCode ?? ""
                : groupCode.Trim().ToUpperInvariant();

            var belongCodes = selectedGroup.Length == 0
                ? new HashSet<string>(StringComparer.OrdinalIgnoreCase)
                : (await db.MapSysGroupSysUsers
                    .Where(m => m.OrgId == t.OrgId && m.GroupCode == selectedGroup)
                    .Select(m => m.UserCode)
                    .ToListAsync()).ToHashSet(StringComparer.OrdinalIgnoreCase);

            var belong = allUsers.Where(u => belongCodes.Contains(u.UserCode)).ToList();
            var notBelong = allUsers.Where(u => !belongCodes.Contains(u.UserCode)).ToList();

            return Results.Ok(new
            {
                selectedGroup,
                groups,
                belongCount = belong.Count,
                notBelongCount = notBelong.Count,
                belong,
                notBelong
            });
        }).RequireAuthorization();

        app.MapPost("/api/ops/w6/auth/map-group-user/save", async (
            W6MapGroupUserSaveDto dto, AppDbContext db, ITenantContext t) =>
        {
            var gc = (dto.GroupCode ?? "").Trim().ToUpperInvariant();
            if (gc.Length == 0)
                return Results.BadRequest(new { error = "SysSaveMapSysGroupSysUser_InvalidGroupCodeList", message = "GroupCode không được trống!" });

            var grpExists = await db.SysGroups.AnyAsync(g => g.OrgId == t.OrgId && g.GroupCode == gc);
            if (!grpExists)
                return Results.BadRequest(new { error = "SysSaveMapSysGroupSysUser", groupCode = gc, message = "Nhóm không tồn tại!" });

            var userCodes = (dto.UserCodes ?? new())
                .Select(u => (u ?? "").Trim())
                .Where(u => u.Length > 0)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            var canonicalUserCodes = new List<string>();
            if (userCodes.Count > 0)
            {
                var allUserMap = (await db.SysUsers.Where(u => u.OrgId == t.OrgId).Select(u => u.UserCode).ToListAsync())
                    .ToDictionary(u => u, u => u, StringComparer.OrdinalIgnoreCase);
                foreach (var uc in userCodes)
                {
                    if (!allUserMap.TryGetValue(uc, out var canonical))
                        return Results.BadRequest(new { error = "CommonAppData_SysUserNotFound", userCode = uc });
                    canonicalUserCodes.Add(canonical);
                }
            }

            var dealer = string.IsNullOrWhiteSpace(dto.DealerCode) ? null : dto.DealerCode.Trim().ToUpperInvariant();

            await using var tx = await db.Database.BeginTransactionAsync();
            try
            {
                var old = await db.MapSysGroupSysUsers
                    .Where(m => m.OrgId == t.OrgId && m.GroupCode == gc)
                    .ToListAsync();
                db.MapSysGroupSysUsers.RemoveRange(old);

                foreach (var uc in canonicalUserCodes)
                {
                    db.MapSysGroupSysUsers.Add(new MapSysGroupSysUser
                    {
                        OrgId = t.OrgId,
                        GroupCode = gc,
                        UserCode = uc,
                        DealerCode = dealer,
                        PartnerCode = "DESKTOPAPPHTC"
                    });
                }

                await db.SaveChangesAsync();
                await tx.CommitAsync();
                return Results.Ok(new { groupCode = gc, removed = old.Count, added = userCodes.Count, message = "Lưu phân nhóm người dùng thành công!" });
            }
            catch
            {
                await tx.RollbackAsync();
                db.ChangeTracker.Clear();
                throw;
            }
        }).RequireAuthorization();

        // =====================================================================
        // 5. FrmMapGrpObj.cs — Phân quyền chức năng cho nhóm (Map_SysGroup_SysObject)
        // Nguồn: TERP.HTCClient/Views/Auth/FrmMapGrpObj.cs
        //        Biz.HTC.WH.cs:16587 (SysSaveMapSysGroupSysObject_New20181119)
        // =====================================================================
        app.MapGet("/api/ops/w6/auth/map-group-object", async (
            AppDbContext db, ITenantContext t, string? groupCode, string? objectType) =>
        {
            var groups = await db.SysGroups
                .Where(g => g.OrgId == t.OrgId)
                .OrderBy(g => g.GroupCode)
                .Select(g => new { g.GroupCode, g.GroupName, g.FlagActive })
                .ToListAsync();

            var objQuery = db.SysObjects.Where(o => o.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(objectType))
            {
                var ot = objectType.Trim().ToUpperInvariant();
                objQuery = objQuery.Where(o => o.ObjectType == ot);
            }
            var allObjects = await objQuery
                .OrderBy(o => o.ObjectCode)
                .Select(o => new { o.ObjectCode, o.ObjectType, o.ObjectName, o.PartnerCode, o.FlagActive })
                .ToListAsync();

            var selectedGroup = string.IsNullOrWhiteSpace(groupCode)
                ? groups.FirstOrDefault()?.GroupCode ?? ""
                : groupCode.Trim().ToUpperInvariant();

            var belongCodes = selectedGroup.Length == 0
                ? new HashSet<string>(StringComparer.OrdinalIgnoreCase)
                : (await db.MapSysGroupSysObjects
                    .Where(m => m.OrgId == t.OrgId && m.GroupCode == selectedGroup)
                    .Select(m => m.ObjectCode)
                    .ToListAsync()).ToHashSet(StringComparer.OrdinalIgnoreCase);

            var belong = allObjects.Where(o => belongCodes.Contains(o.ObjectCode)).ToList();
            var notBelong = allObjects.Where(o => !belongCodes.Contains(o.ObjectCode)).ToList();

            return Results.Ok(new
            {
                selectedGroup,
                groups,
                belongCount = belong.Count,
                notBelongCount = notBelong.Count,
                belong,
                notBelong
            });
        }).RequireAuthorization();

        app.MapPost("/api/ops/w6/auth/objects", async (
            W6SysObjectUpsertDto dto, AppDbContext db, ITenantContext t) =>
        {
            var code = (dto.ObjectCode ?? "").Trim().ToUpperInvariant();
            if (code.Length == 0)
                return Results.BadRequest(new { error = "SysSaveMapSysGroupSysObject_TableNotFound", message = "ObjectCode không được để trống!" });

            var existing = await db.SysObjects.FirstOrDefaultAsync(o => o.OrgId == t.OrgId && o.ObjectCode == code);
            if (existing is null)
            {
                existing = new SysObject
                {
                    OrgId = t.OrgId,
                    ObjectCode = code,
                    ObjectType = string.IsNullOrWhiteSpace(dto.ObjectType) ? "SCR" : dto.ObjectType.Trim().ToUpperInvariant(),
                    ObjectName = dto.ObjectName?.Trim() ?? code,
                    ObjectCodeParent = dto.ObjectCodeParent?.Trim().ToUpperInvariant(),
                    PartnerCode = string.IsNullOrWhiteSpace(dto.PartnerCode) ? "DESKTOPAPPHTC" : dto.PartnerCode.Trim().ToUpperInvariant(),
                    FlagActive = string.IsNullOrWhiteSpace(dto.FlagActive) ? "1" : dto.FlagActive.Trim()
                };
                db.SysObjects.Add(existing);
            }
            else
            {
                if (dto.ObjectType is not null) existing.ObjectType = dto.ObjectType.Trim().ToUpperInvariant();
                if (dto.ObjectName is not null) existing.ObjectName = dto.ObjectName.Trim();
                if (dto.ObjectCodeParent is not null) existing.ObjectCodeParent = dto.ObjectCodeParent.Trim().ToUpperInvariant();
                if (dto.PartnerCode is not null) existing.PartnerCode = dto.PartnerCode.Trim().ToUpperInvariant();
                if (dto.FlagActive is not null) existing.FlagActive = dto.FlagActive.Trim();
            }
            await db.SaveChangesAsync();
            return Results.Ok(new { existing.ObjectCode, existing.ObjectType, existing.ObjectName, existing.PartnerCode, existing.FlagActive });
        }).RequireAuthorization();

        app.MapPost("/api/ops/w6/auth/map-group-object/save", async (
            W6MapGroupObjectSaveDto dto, AppDbContext db, ITenantContext t) =>
        {
            var gc = (dto.GroupCode ?? "").Trim().ToUpperInvariant();
            if (gc.Length == 0)
                return Results.BadRequest(new { error = "SysSaveMapSysGroupSysObject_TableNotFound", message = "GroupCode không được trống!" });

            var grpExists = await db.SysGroups.AnyAsync(g => g.OrgId == t.OrgId && g.GroupCode == gc);
            if (!grpExists)
                return Results.BadRequest(new { error = "SysSaveMapSysGroupSysObject", groupCode = gc, message = "Nhóm không tồn tại!" });

            var rawCodes = (dto.ObjectCodes ?? new())
                .Select(o => (o ?? "").Trim())
                .Where(o => o.Length > 0)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            var allSysObjs = await db.SysObjects
                .Where(o => o.OrgId == t.OrgId)
                .Select(o => new { o.ObjectCode, o.ObjectType })
                .ToListAsync();
            var canonByCode = allSysObjs
                .GroupBy(o => o.ObjectCode, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

            var canonicalCodes = new List<string>();
            foreach (var rc in rawCodes)
            {
                if (!canonByCode.TryGetValue(rc, out var sysObj))
                    return Results.BadRequest(new { error = "SysSaveMapSysGroupSysObject", objectCode = rc, message = $"Chức năng {rc} chưa khai báo trong Sys_Object!" });
                canonicalCodes.Add(sysObj.ObjectCode);
            }

            var filterOt = string.IsNullOrWhiteSpace(dto.ObjectType) ? null : dto.ObjectType.Trim().ToUpperInvariant();
            if (filterOt is not null)
            {
                canonicalCodes = canonicalCodes
                    .Where(c => canonByCode.TryGetValue(c, out var so) && string.Equals((so.ObjectType ?? "").Trim(), filterOt, StringComparison.OrdinalIgnoreCase))
                    .ToList();
            }

            await using var tx = await db.Database.BeginTransactionAsync();
            try
            {
                var existingMaps = await db.MapSysGroupSysObjects
                    .Where(m => m.OrgId == t.OrgId && m.GroupCode == gc)
                    .ToListAsync();

                var toRemove = filterOt is null
                    ? existingMaps
                    : existingMaps.Where(m =>
                        canonByCode.TryGetValue(m.ObjectCode, out var so)
                        && string.Equals((so.ObjectType ?? "").Trim(), filterOt, StringComparison.OrdinalIgnoreCase)).ToList();
                db.MapSysGroupSysObjects.RemoveRange(toRemove);

                foreach (var oc in canonicalCodes)
                {
                    db.MapSysGroupSysObjects.Add(new MapSysGroupSysObject
                    {
                        OrgId = t.OrgId,
                        GroupCode = gc,
                        ObjectCode = oc,
                        PartnerCode = "DESKTOPAPPHTC"
                    });
                }

                await db.SaveChangesAsync();
                await tx.CommitAsync();
                return Results.Ok(new { groupCode = gc, objectType = filterOt, removed = toRemove.Count, added = canonicalCodes.Count, message = "Lưu phân quyền chức năng thành công!" });
            }
            catch
            {
                await tx.RollbackAsync();
                db.ChangeTracker.Clear();
                throw;
            }
        }).RequireAuthorization();

        // =====================================================================
        // 6. FrmLogin.cs (TERP.HTCClient) — Đăng nhập HTC Client chính
        // Nguồn: TERP.HTCClient/Views/FrmLogin.cs:93-133
        //        CommonSignIn / Sys_SessionHist
        // =====================================================================
        app.MapGet("/api/ops/w6/htc-auth/sessions", async (AppDbContext db, ITenantContext t, string? userCode) =>
        {
            var q = db.SysSessionHists.Where(s => s.OrgId == t.OrgId && s.FunctionName == "CommonSignIn");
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
                s.InfoInternal
            }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();

        app.MapPost("/api/ops/w6/htc-auth/login", async (
            W6PortalLoginDto dto, AppDbContext db, ITenantContext t) =>
        {
            var username = (dto.UserCode ?? "").Trim();
            var password = dto.Password ?? "";
            if (string.Equals(username, "aa", StringComparison.Ordinal) && string.Equals(password, "dd", StringComparison.Ordinal))
                return Results.Ok(new { diagnostic = true, wsUrl = "/api/ops/w6/htc-auth", message = "Chế độ kiểm tra cấu hình WSHTC (FrmLogin.cs:110-114)" });

            if (username.Length == 0)
                return Results.BadRequest(new { error = "CommonAppData_SysUserNotFound", message = "Tên đăng nhập không được để trống!" });

            var u = await db.SysUsers.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.UserCode.ToLower() == username.ToLower());
            if (u is null)
                return Results.BadRequest(new { error = "CommonAppData_SysUserNotFound", userCode = username });
            if (!string.Equals(u.FlagActive, "1", StringComparison.Ordinal))
                return Results.BadRequest(new { error = "CommonAppData_SysUserClosed", userCode = u.UserCode });

            var hash = Sha256Hex(password);
            if (string.IsNullOrWhiteSpace(u.UserPasswordHash) || !string.Equals(u.UserPasswordHash, hash, StringComparison.OrdinalIgnoreCase))
                return Results.BadRequest(new { error = "CommonSignIn_InvalidPassword", userCode = u.UserCode });

            // Guard myCommon_CheckDealer (BizHTC.Common.cs:3757-3767): nếu không phải SysAdmin, kiểm tra đại lý tồn tại & FlagActive='1'
            if (!string.Equals(u.FlagSysAdmin, "1", StringComparison.Ordinal))
            {
                var dlrCode = (u.DealerCode ?? "").Trim().ToUpperInvariant();
                if (dlrCode.Length == 0)
                    return Results.BadRequest(new { error = "CommonAppData_MstDealerNotFound", userCode = u.UserCode, message = "Tài khoản chưa gán mã đại lý!" });

                var dealer = await db.Dealers.FirstOrDefaultAsync(d => d.OrgId == t.OrgId && d.DealerCode.ToUpper() == dlrCode);
                if (dealer is null)
                    return Results.BadRequest(new { error = "CommonAppData_MstDealerNotFound", dealerCode = dlrCode });
                var dealerActive = string.Equals(dealer.FlagActive, "1", StringComparison.Ordinal)
                    || (dealer.FlagActive is null && string.Equals(dealer.Status, "1", StringComparison.Ordinal));
                if (!dealerActive)
                    return Results.BadRequest(new { error = "CommonAppData_MstDealerInvalidFlagActive", dealerCode = dlrCode });
            }

            var lang = string.Equals(dto.LanguageCode, "en", StringComparison.OrdinalIgnoreCase) ? "en" : "vi";
            var now = DateTime.Now;
            var tIdOrg = now.ToString("yyyyMMdd.HHmmss.ffffff");
            var sessionId = "HTC-" + tIdOrg;

            db.SysSessionHists.Add(new SysSessionHist
            {
                OrgId = t.OrgId,
                SessionId = sessionId,
                RootSvCode = "WSHTC",
                RootUserCode = u.UserCode,
                ServiceCode = "WSHTC",
                UserCode = u.UserCode,
                FunctionName = "CommonSignIn",
                LanguageCode = lang,
                DateTimeLogin = now,
                InfoInternal = $"DealerCode={u.DealerCode ?? "HTC"}|SysAdmin={u.FlagSysAdmin ?? "0"}",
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
                serverInfo = "MiniHTC.HTCClient",
                username = u.UserCode,
                fullName = u.UserName,
                dealerCode = u.DealerCode,
                languageCode = lang,
                tIdOrg,
                flagSysAdmin = u.FlagSysAdmin,
                flagSysViewer = u.FlagSysViewer,
                loginTime = now
            });
        }).RequireAuthorization();

        // =====================================================================
        // 7. FrmInsLogin.cs (TERP.InsClient) — Đăng nhập cổng Bảo hiểm
        // Nguồn: TERP.InsClient/Views/FrmInsLogin.cs:79-115
        //        Error.Ins.cs (Sys_User_LoginInsurance / CmApp_Mst_InsuranceCompany_InsCompanyCodeNotFound)
        // =====================================================================
        app.MapGet("/api/ops/w6/ins-auth/sessions", async (AppDbContext db, ITenantContext t, string? userCode) =>
        {
            var q = db.SysSessionHists.Where(s => s.OrgId == t.OrgId && s.FunctionName == "Sys_User_LoginInsurance");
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
                s.DateTimeLogin,
                s.InfoInternal
            }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();

        app.MapPost("/api/ops/w6/ins-auth/login", async (
            W6PortalLoginDto dto, AppDbContext db, ITenantContext t) =>
        {
            var username = (dto.UserCode ?? "").Trim();
            var password = dto.Password ?? "";
            if (string.Equals(username, "aa", StringComparison.Ordinal) && string.Equals(password, "dd", StringComparison.Ordinal))
                return Results.Ok(new { diagnostic = true, wsUrl = "/api/ops/w6/ins-auth", message = "Chế độ kiểm tra cấu hình idocNet.WSIns (FrmInsLogin.cs:94-98)" });

            if (username.Length == 0)
                return Results.BadRequest(new { error = "CmApp_Sys_User_UserCodeNotFound", message = "Tên đăng nhập không được để trống!" });

            var u = await db.SysUsers.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.UserCode.ToLower() == username.ToLower());
            if (u is null)
                return Results.BadRequest(new { error = "CmApp_Sys_User_UserCodeNotFound", userCode = username });
            if (!string.Equals(u.FlagActive, "1", StringComparison.Ordinal))
                return Results.BadRequest(new { error = "CmApp_Sys_User_FlagActiveNotMatched", userCode = u.UserCode });

            var hash = Sha256Hex(password);
            if (string.IsNullOrWhiteSpace(u.UserPasswordHash) || !string.Equals(u.UserPasswordHash, hash, StringComparison.OrdinalIgnoreCase))
                return Results.BadRequest(new { error = "Sys_User_LoginBank_InvalidPassword", userCode = u.UserCode });

            if (string.IsNullOrWhiteSpace(u.InsCompanyCode))
                return Results.BadRequest(new { error = "CmApp_Mst_InsuranceCompany_InsCompanyCodeNotFound", userCode = u.UserCode, message = "Tài khoản chưa gán mã hãng bảo hiểm!" });

            var icCode = u.InsCompanyCode.Trim().ToUpperInvariant();
            var ins = await db.MstInsuranceCompanies.FirstOrDefaultAsync(i => i.OrgId == t.OrgId && i.InsCompanyCode == icCode && i.FlagActive == "1");
            if (ins is null)
                return Results.BadRequest(new { error = "CmApp_Mst_InsuranceCompany_InsCompanyCodeNotFound", insCompanyCode = icCode });

            var now = DateTime.Now;
            var tIdOrg = now.ToString("yyyyMMdd.HHmmss.ffffff");
            var sessionId = "INS-" + tIdOrg;
            db.SysSessionHists.Add(new SysSessionHist
            {
                OrgId = t.OrgId,
                SessionId = sessionId,
                RootSvCode = "WSINS",
                RootUserCode = u.UserCode,
                ServiceCode = "WSINS",
                UserCode = u.UserCode,
                FunctionName = "Sys_User_LoginInsurance",
                LanguageCode = "vi",
                DateTimeLogin = now,
                InfoInternal = $"InsCompanyCode={ins.InsCompanyCode}|InsCompanyName={ins.InsCompanyName}",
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
                serverInfo = "MiniHTC.InsClient",
                username = u.UserCode,
                fullName = u.UserName,
                insCompanyCode = ins.InsCompanyCode,
                insCompanyName = ins.InsCompanyName,
                tIdOrg,
                loginTime = now
            });
        }).RequireAuthorization();

        // =====================================================================
        // 8. FrmTranspLogin.cs (TERP.TranspClient) — Đăng nhập cổng Vận tải
        // Nguồn: TERP.TranspClient/Views/FrmTranspLogin.cs:79-116
        //        Error.Transporter.cs (Sys_User_LoginTransp / Sys_User_LoginTransp_InvalidTranspCode)
        // =====================================================================
        app.MapGet("/api/ops/w6/transp-auth/sessions", async (AppDbContext db, ITenantContext t, string? userCode) =>
        {
            var q = db.SysSessionHists.Where(s => s.OrgId == t.OrgId && s.FunctionName == "Sys_User_LoginTransp");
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
                s.DateTimeLogin,
                s.InfoInternal
            }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();

        app.MapPost("/api/ops/w6/transp-auth/login", async (
            W6PortalLoginDto dto, AppDbContext db, ITenantContext t) =>
        {
            var username = (dto.UserCode ?? "").Trim();
            var password = dto.Password ?? "";
            if (string.Equals(username, "aa", StringComparison.Ordinal) && string.Equals(password, "dd", StringComparison.Ordinal))
                return Results.Ok(new { diagnostic = true, wsUrl = "/api/ops/w6/transp-auth", message = "Chế độ kiểm tra cấu hình idocNet.WSTransp (FrmTranspLogin.cs:94-98)" });

            if (username.Length == 0)
                return Results.BadRequest(new { error = "CmApp_Sys_User_UserCodeNotFound", message = "Tên đăng nhập không được để trống!" });

            var u = await db.SysUsers.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.UserCode.ToLower() == username.ToLower());
            if (u is null)
                return Results.BadRequest(new { error = "CmApp_Sys_User_UserCodeNotFound", userCode = username });
            if (!string.Equals(u.FlagActive, "1", StringComparison.Ordinal))
                return Results.BadRequest(new { error = "CmApp_Sys_User_FlagActiveNotMatched", userCode = u.UserCode });

            var hash = Sha256Hex(password);
            if (string.IsNullOrWhiteSpace(u.UserPasswordHash) || !string.Equals(u.UserPasswordHash, hash, StringComparison.OrdinalIgnoreCase))
                return Results.BadRequest(new { error = "Sys_User_LoginTransp_InvalidPassword", userCode = u.UserCode });

            if (string.IsNullOrWhiteSpace(u.TransporterCode))
                return Results.BadRequest(new { error = "Sys_User_LoginTransp_InvalidTranspCode", userCode = u.UserCode, message = "Tài khoản chưa gán mã đơn vị vận tải!" });

            var trCode = u.TransporterCode.Trim().ToUpperInvariant();
            var tr = await db.Transporters.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.TransporterCode == trCode && x.FlagActive == "1");
            if (tr is null)
                return Results.BadRequest(new { error = "Sys_User_LoginTransp_InvalidTranspCode", transporterCode = trCode });

            var now = DateTime.Now;
            var tIdOrg = now.ToString("yyyyMMdd.HHmmss.ffffff");
            var sessionId = "TRANSP-" + tIdOrg;
            db.SysSessionHists.Add(new SysSessionHist
            {
                OrgId = t.OrgId,
                SessionId = sessionId,
                RootSvCode = "WSTRANSP",
                RootUserCode = u.UserCode,
                ServiceCode = "WSTRANSP",
                UserCode = u.UserCode,
                FunctionName = "Sys_User_LoginTransp",
                LanguageCode = "vi",
                DateTimeLogin = now,
                InfoInternal = $"TransporterCode={tr.TransporterCode}|TransporterName={tr.TransporterName}",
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
                serverInfo = "MiniHTC.TranspClient",
                username = u.UserCode,
                fullName = u.UserName,
                transporterCode = tr.TransporterCode,
                transporterName = tr.TransporterName,
                tIdOrg,
                loginTime = now
            });
        }).RequireAuthorization();

        // =====================================================================
        // 9. FrmJobDuyetDonHangDuKien.cs — Thiết lập Job tự động (Mst_SettingRunJob)
        // Nguồn: TERP.HTCClient/Views/Admin/Product/FrmJobDuyetDonHangDuKien.cs:25-96
        // =====================================================================
        app.MapGet("/api/ops/w6/jobs", async (AppDbContext db, ITenantContext t, string? jobCode) =>
        {
            var q = db.MstSettingRunJobs.Where(j => j.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(jobCode))
            {
                var jc = jobCode.Trim();
                q = q.Where(j => j.JobCode == jc);
            }
            var list = await q.OrderBy(j => j.JobCode).Take(200).AsNoTracking().ToListAsync();
            var items = list.Select((j, idx) => new
            {
                stt = idx + 1,
                j.Id,
                j.JobCode,
                j.JobName,
                j.FlagActive,
                j.CreatedDate,
                j.CreatedBy,
                j.LogLUDateTime,
                j.LogLUBy,
                j.UpdatedAt
            }).ToList();

            var autoAppr = items.FirstOrDefault(x => string.Equals(x.JobCode, "Auto_ApprOrd_AmplitudeApprOrd", StringComparison.OrdinalIgnoreCase));
            return Results.Ok(new
            {
                defaultJobCode = "Auto_ApprOrd_AmplitudeApprOrd",
                autoApprActive = autoAppr?.FlagActive ?? "0",
                count = items.Count,
                items
            });
        }).RequireAuthorization();

        app.MapPost("/api/ops/w6/jobs/save", async (
            W6SettingRunJobSaveDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            var code = string.IsNullOrWhiteSpace(dto.JobCode) ? "Auto_ApprOrd_AmplitudeApprOrd" : dto.JobCode.Trim();
            var name = string.IsNullOrWhiteSpace(dto.JobName) && code == "Auto_ApprOrd_AmplitudeApprOrd"
                ? "Duyệt đơn hàng dự kiến"
                : (dto.JobName ?? "").Trim();

            var flag = (dto.FlagActive ?? "").Trim();
            if (flag != "1" && flag != "0")
                return Results.BadRequest(new { error = "Mst_SettingRunJob_CheckDB_StatusNotMatched", flagActive = dto.FlagActive, message = "FlagActive chỉ nhận '1' hoặc '0'!" });

            var who = Actor(user);
            var now = DateTime.Now;
            var row = await db.MstSettingRunJobs.FirstOrDefaultAsync(j => j.OrgId == t.OrgId && j.JobCode == code);
            if (row is null)
            {
                row = new MstSettingRunJob
                {
                    OrgId = t.OrgId,
                    JobCode = code,
                    JobName = name.Length > 0 ? name : code,
                    FlagActive = flag,
                    CreatedDate = now,
                    CreatedBy = who,
                    LogLUDateTime = now,
                    LogLUBy = who,
                    UpdatedAt = now
                };
                db.MstSettingRunJobs.Add(row);
            }
            else
            {
                if (name.Length > 0) row.JobName = name;
                row.FlagActive = flag;
                row.LogLUDateTime = now;
                row.LogLUBy = who;
                row.UpdatedAt = now;
            }

            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                row.Id,
                row.JobCode,
                row.JobName,
                row.FlagActive,
                row.LogLUDateTime,
                row.LogLUBy,
                message = "Thiết lập thành công!"
            });
        }).RequireAuthorization();

        // Partial PUT anti-wipe cho Mst_SettingRunJob
        app.MapPut("/api/ops/w6/jobs/{jobCode}", async (
            string jobCode, W6SettingRunJobPatchDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            var jc = (jobCode ?? "").Trim();
            var row = await db.MstSettingRunJobs.FirstOrDefaultAsync(j => j.OrgId == t.OrgId && j.JobCode == jc);
            if (row is null)
                return Results.NotFound(new { error = "Mst_SettingRunJob_CheckDB_JobCodeNotFound", jobCode = jc });

            if (dto.FlagActive is not null)
            {
                var fl = dto.FlagActive.Trim();
                if (fl != "1" && fl != "0")
                    return Results.BadRequest(new { error = "Mst_SettingRunJob_CheckDB_StatusNotMatched", flagActive = fl });
                row.FlagActive = fl;
            }
            if (dto.JobName is not null)
            {
                var nm = dto.JobName.Trim();
                if (nm.Length == 0)
                    return Results.BadRequest(new { error = "Mst_SettingRunJob_Save", message = "JobName không được rỗng!" });
                row.JobName = nm;
            }

            row.LogLUDateTime = DateTime.Now;
            row.LogLUBy = Actor(user);
            row.UpdatedAt = DateTime.Now;
            await db.SaveChangesAsync();
            return Results.Ok(new { row.Id, row.JobCode, row.JobName, row.FlagActive, row.LogLUDateTime, row.LogLUBy });
        }).RequireAuthorization();

        // =====================================================================
        // 10. FrmUpdateSupport.cs — Cập nhật hàng loạt Deal khách hàng & Biển số
        // Nguồn: TERP.HTCClient/Views/Admin/Support/FrmUpdateSupport.cs:128-189
        //        DealerSalesDealUpdateMulti / DealerSalesDealUpdatePlateNoMulti
        // =====================================================================
        app.MapGet("/api/ops/w6/update-support/deals", async (
            AppDbContext db, ITenantContext t, string? dealNo, string? carId, string? dealerCode, int? page, int? pageSize) =>
        {
            var q = db.DealerDeals.Where(d => d.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(dealNo))
            {
                var dn = dealNo.Trim().ToUpperInvariant();
                q = q.Where(d => d.DealNo == dn);
            }
            if (!string.IsNullOrWhiteSpace(dealerCode))
            {
                var dl = dealerCode.Trim().ToUpperInvariant();
                q = q.Where(d => d.DealerCode == dl);
            }

            if (!string.IsNullOrWhiteSpace(carId))
            {
                var cid = carId.Trim().ToUpperInvariant();
                var matchingDealIds = await db.DealerDealDetails
                    .Where(dt => dt.OrgId == t.OrgId && dt.CarId == cid)
                    .Select(dt => dt.DealId)
                    .Distinct()
                    .ToListAsync();
                q = q.Where(d => matchingDealIds.Contains(d.Id));
            }

            var p = Math.Max(1, page ?? 1);
            var ps = Math.Clamp(pageSize ?? 50, 1, 500);
            var total = await q.CountAsync();
            var deals = await q.OrderByDescending(d => d.Id).Skip((p - 1) * ps).Take(ps).AsNoTracking().ToListAsync();

            var dealIds = deals.Select(d => d.Id).ToList();
            var details = await db.DealerDealDetails
                .Where(dt => dt.OrgId == t.OrgId && dealIds.Contains(dt.DealId))
                .AsNoTracking().ToListAsync();
            var detailByDeal = details.GroupBy(dt => dt.DealId).ToDictionary(g => g.Key, g => g.ToList());

            var items = new List<object>();
            int stt = (p - 1) * ps;
            foreach (var d in deals)
            {
                if (detailByDeal.TryGetValue(d.Id, out var dtList) && dtList.Count > 0)
                {
                    foreach (var dt in dtList)
                    {
                        if (!string.IsNullOrWhiteSpace(carId) && !string.Equals(dt.CarId, carId.Trim(), StringComparison.OrdinalIgnoreCase))
                            continue;
                        stt++;
                        items.Add(new
                        {
                            stt,
                            d.DealNo,
                            d.DealerCode,
                            d.CustomerCodeBuyer,
                            d.CustomerCodeHolder,
                            d.CustomerCodeDriver,
                            dt.CarId,
                            dt.PlateNo,
                            dt.FlagCurrent,
                            d.LogLUDateTime,
                            d.LogLUBy
                        });
                    }
                }
                else
                {
                    stt++;
                    items.Add(new
                    {
                        stt,
                        d.DealNo,
                        d.DealerCode,
                        d.CustomerCodeBuyer,
                        d.CustomerCodeHolder,
                        d.CustomerCodeDriver,
                        carId = (string?)null,
                        plateNo = (string?)null,
                        flagCurrent = (string?)null,
                        d.LogLUDateTime,
                        d.LogLUBy
                    });
                }
            }

            return Results.Ok(new { total, page = p, pageSize = ps, count = items.Count, items });
        }).RequireAuthorization();

        app.MapPost("/api/ops/w6/update-support/apply", async (
            W6UpdateSupportApplyDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            var action = (dto.Action ?? "").Trim();
            if (action != "DealUpdate" && action != "DealUpdatePlateNo")
                return Results.BadRequest(new { error = "DealerSalesDealUpdateMulti", message = "Action chỉ nhận 'DealUpdate' hoặc 'DealUpdatePlateNo'!" });

            var rows = dto.Rows ?? new();
            if (rows.Count == 0)
                return Results.BadRequest(new
                {
                    error = action == "DealUpdate"
                        ? "DealerSalesDealUpdateMulti_DLSDealInputTblNotFound"
                        : "DealerSalesDealUpdatePlateNoMulti_DLSDealDetailInputTblNotFound",
                    message = "Chưa có dữ liệu cập nhật!"
                });

            var who = Actor(user);
            var now = DateTime.Now;
            var updatedCount = 0;

            await using var tx = await db.Database.BeginTransactionAsync();
            try
            {
                if (action == "DealUpdate")
                {
                    foreach (var r in rows)
                    {
                        var dealNo = (r.DealNo ?? "").Trim().ToUpperInvariant();
                        if (dealNo.Length == 0)
                        {
                            await tx.RollbackAsync();
                            db.ChangeTracker.Clear();
                            return Results.BadRequest(new { error = "DealerSalesDealUpdate_InvalidDealNo", message = "DealNo không được để trống!" });
                        }

                        var deal = await db.DealerDeals.FirstOrDefaultAsync(d => d.OrgId == t.OrgId && d.DealNo == dealNo);
                        if (deal is null)
                        {
                            await tx.RollbackAsync();
                            db.ChangeTracker.Clear();
                            return Results.BadRequest(new { error = "DealerSalesDealUpdate_InvalidDealNo", dealNo });
                        }
                        if (!string.Equals(deal.FlagInitDeal ?? "0", "0", StringComparison.Ordinal))
                        {
                            await tx.RollbackAsync();
                            db.ChangeTracker.Clear();
                            return Results.BadRequest(new { error = "CmApp_DealerSales_FlagInitDealNotMatched", dealNo, flagInitDeal = deal.FlagInitDeal });
                        }

                        foreach (var custRaw in new[] { r.CustomerCodeBuyer, r.CustomerCodeHolder, r.CustomerCodeDriver })
                        {
                            if (string.IsNullOrWhiteSpace(custRaw)) continue;
                            var cc = custRaw.Trim().ToUpperInvariant();
                            var custExists = await db.DealerCustomers.AnyAsync(c => c.OrgId == t.OrgId && c.CustomerCode.ToUpper() == cc);
                            if (!custExists)
                            {
                                await tx.RollbackAsync();
                                db.ChangeTracker.Clear();
                                return Results.BadRequest(new { error = "DealerSalesDealUpdate_CustomerNotFound", dealNo, customerCode = cc });
                            }
                        }

                        if (r.CustomerCodeBuyer is not null) deal.CustomerCodeBuyer = r.CustomerCodeBuyer.Trim().ToUpperInvariant();
                        if (r.CustomerCodeHolder is not null) deal.CustomerCodeHolder = r.CustomerCodeHolder.Trim().ToUpperInvariant();
                        if (r.CustomerCodeDriver is not null) deal.CustomerCodeDriver = r.CustomerCodeDriver.Trim().ToUpperInvariant();
                        deal.LogLUDateTime = now;
                        deal.LogLUBy = who;

                        db.CarSvLogs.Add(new CarSvLog
                        {
                            OrgId = t.OrgId,
                            DealNo = deal.DealNo,
                            DealerCode = deal.DealerCode,
                            FuncCode = "DealerSalesDealUpdateMulti",
                            ErrCode = "0",
                            CreatedDateTime = now,
                            CreatedBy = who
                        });
                        updatedCount++;
                    }
                }
                else
                {
                    foreach (var r in rows)
                    {
                        var dealNo = (r.DealNo ?? "").Trim().ToUpperInvariant();
                        var carId = (r.CarId ?? "").Trim().ToUpperInvariant();
                        if (dealNo.Length == 0 || carId.Length == 0)
                        {
                            await tx.RollbackAsync();
                            db.ChangeTracker.Clear();
                            return Results.BadRequest(new { error = "DealerSalesDealUpdatePlateNoMulti_DLSDealDetailInputTblNotFound", message = "DealNo và CarId bắt buộc khi cập nhật biển số!" });
                        }

                        var deal = await db.DealerDeals.FirstOrDefaultAsync(d => d.OrgId == t.OrgId && d.DealNo == dealNo);
                        if (deal is null)
                        {
                            await tx.RollbackAsync();
                            db.ChangeTracker.Clear();
                            return Results.BadRequest(new { error = "DealerSalesDealUpdate_InvalidDealNo", dealNo });
                        }
                        if (!string.Equals(deal.FlagInitDeal ?? "0", "0", StringComparison.Ordinal))
                        {
                            await tx.RollbackAsync();
                            db.ChangeTracker.Clear();
                            return Results.BadRequest(new { error = "CmApp_DealerSales_FlagInitDealNotMatched", dealNo, flagInitDeal = deal.FlagInitDeal });
                        }

                        var car = await db.CarVinMasters.FirstOrDefaultAsync(c =>
                            c.OrgId == t.OrgId && ((c.CarId != null && c.CarId.ToUpper() == carId) || c.VIN.ToUpper() == carId));
                        if (car is null)
                        {
                            await tx.RollbackAsync();
                            db.ChangeTracker.Clear();
                            return Results.BadRequest(new { error = "CommonAppData_CarCarIdNotFound", dealNo, carId });
                        }
                        if (!string.Equals(car.FlagActive, "1", StringComparison.Ordinal))
                        {
                            await tx.RollbackAsync();
                            db.ChangeTracker.Clear();
                            return Results.BadRequest(new { error = "CommonAppData_CarInvalidFlagActive", dealNo, carId, flagActive = car.FlagActive });
                        }

                        var dtl = await db.DealerDealDetails.FirstOrDefaultAsync(dt =>
                            dt.OrgId == t.OrgId && dt.DealId == deal.Id && dt.CarId == carId);
                        if (dtl is null)
                        {
                            await tx.RollbackAsync();
                            db.ChangeTracker.Clear();
                            return Results.BadRequest(new { error = "DealerSalesDealUpdatePlateNoMulti", dealNo, carId, message = $"Không tìm thấy CarId '{carId}' trong giao dịch '{dealNo}'!" });
                        }

                        dtl.PlateNo = r.PlateNo?.Trim().ToUpperInvariant();
                        dtl.LogLUDateTime = now;
                        dtl.LogLUBy = who;
                        deal.LogLUDateTime = now;
                        deal.LogLUBy = who;

                        db.CarSvLogs.Add(new CarSvLog
                        {
                            OrgId = t.OrgId,
                            DealNo = deal.DealNo,
                            DealerCode = deal.DealerCode,
                            CarId = dtl.CarId,
                            FuncCode = "DealerSalesDealUpdatePlateNoMulti",
                            ErrCode = "0",
                            CreatedDateTime = now,
                            CreatedBy = who
                        });
                        updatedCount++;
                    }
                }

                await db.SaveChangesAsync();
                await tx.CommitAsync();
                return Results.Ok(new { action, updatedCount, message = "Cập nhật thành công!" });
            }
            catch
            {
                await tx.RollbackAsync();
                db.ChangeTracker.Clear();
                throw;
            }
        }).RequireAuthorization();

        // =====================================================================
        // 11. FrmMngConfig_MapVINCarCarInput.cs — Quản lý & batch update cấu hình đầu vào MapVIN
        // Nguồn: TERP.HTCClient/Views/Admin/Product/FrmMngConfig_MapVINCarCarInput.cs
        //        Config_MapVINCarCarInput_Update
        // =====================================================================
        app.MapGet("/api/ops/w6/mng-config-mapvin", async (
            AppDbContext db, ITenantContext t, string? modelCode, string? flagActive, int? page, int? pageSize) =>
        {
            var q = db.ConfigMapVinCarCarInputs.Where(c => c.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(modelCode))
            {
                var mc = modelCode.Trim().ToUpperInvariant();
                q = q.Where(c => c.ModelCode == mc);
            }
            if (!string.IsNullOrWhiteSpace(flagActive))
            {
                var fl = flagActive.Trim();
                q = q.Where(c => c.FlagActive == fl);
            }

            var p = Math.Max(1, page ?? 1);
            var ps = Math.Clamp(pageSize ?? 50, 1, 500);
            var total = await q.CountAsync();
            var list = await q
                .OrderByDescending(c => c.Id)
                .Skip((p - 1) * ps)
                .Take(ps)
                .AsNoTracking().ToListAsync();

            var models = await db.CarModelStds
                .Where(m => m.OrgId == t.OrgId && (m.FlagActive == null || m.FlagActive == "1"))
                .OrderBy(m => m.ModelCode)
                .Select(m => new { m.ModelCode, m.ModelName })
                .ToListAsync();

            var items = list.Select((c, idx) => new
            {
                stt = (p - 1) * ps + idx + 1,
                c.Id,
                c.CfgATMVIpCode,
                c.ModelCode,
                c.CreateDTime,
                c.CreateBy,
                c.EffDateStart,
                c.EffDateEnd,
                c.FlagActive,
                editable = string.Equals(c.FlagActive, "1", StringComparison.Ordinal),
                c.LogLUDateTime,
                c.LogLUBy
            }).ToList();

            return Results.Ok(new { total, page = p, pageSize = ps, count = items.Count, items, models });
        }).RequireAuthorization();

        app.MapPost("/api/ops/w6/mng-config-mapvin/batch-update", async (
            W6MngConfigMapVinBatchDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            var rows = dto.Rows ?? new();
            if (rows.Count == 0)
                return Results.BadRequest(new { error = "Config_MapVINCarCarInput_Update_Input_MapVINCarCarInputNotFound", message = "Không có dữ liệu cần cập nhật!" });

            var who = Actor(user);
            var now = DateTime.Now;
            var touchedModels = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            await using var tx = await db.Database.BeginTransactionAsync();
            try
            {
                int updated = 0;
                foreach (var r in rows)
                {
                    var cfg = (r.CfgATMVIpCode ?? "").Trim().ToUpperInvariant();
                    var mc = (r.ModelCode ?? "").Trim().ToUpperInvariant();
                    var fl = (r.FlagActive ?? "").Trim();
                    if (cfg.Length == 0 || mc.Length == 0)
                        return Results.BadRequest(new { error = "Config_MapVINCarCarInput_Update_Input_MapVINCarCarInputInvalid" });

                    if (fl != "0" && fl != "1")
                        return Results.BadRequest(new { error = "Config_MapVINCarCarInput_Update_InvalidValue", flagActive = fl });

                    var row = await db.ConfigMapVinCarCarInputs.FirstOrDefaultAsync(x =>
                        x.OrgId == t.OrgId && x.CfgATMVIpCode == cfg && x.ModelCode == mc);
                    if (row is null)
                        return Results.BadRequest(new { error = "Config_MapVINCarCarInput_Update_Input_MapVINCarCarInputNotFound", cfgATMVIpCode = cfg, modelCode = mc });

                    // Luật nguồn FrmMngConfig_MapVINCarCarInput.cs:207-215: chỉ cho phép sửa dòng đang Active (1 -> 0), cấm bật lại dòng đã ngưng
                    if (!string.Equals(row.FlagActive, "1", StringComparison.Ordinal))
                        return Results.BadRequest(new { error = "Config_MapVINCarCarInput_Update_InvalidValue", cfgATMVIpCode = cfg, modelCode = mc, message = "Không được phép sửa dòng đã ngưng kích hoạt (FlagActive='0')!" });
                    if (fl != "0")
                        return Results.BadRequest(new { error = "Config_MapVINCarCarInput_Update_InvalidValue", cfgATMVIpCode = cfg, modelCode = mc, message = "Chỉ cho phép ngưng kích hoạt (FlagActive='0')!" });

                    row.FlagActive = "0";
                    row.LogLUDateTime = now;
                    row.LogLUBy = who;
                    touchedModels.Add(mc);
                    updated++;
                }

                await db.SaveChangesAsync();
                foreach (var mc in touchedModels)
                    await RebuildW6CarCarInputEffChainAsync(db, t.OrgId, mc, now.Date);
                await db.SaveChangesAsync();

                await tx.CommitAsync();
                return Results.Ok(new { updated, models = touchedModels.OrderBy(x => x).ToList(), message = "Cập nhật dữ liệu thành công" });
            }
            catch
            {
                await tx.RollbackAsync();
                db.ChangeTracker.Clear();
                throw;
            }
        }).RequireAuthorization();

        // =====================================================================
        // 12. FrmRegTool.cs — Công cụ mã hóa & đăng ký cấu hình Client (.reg)
        // Nguồn: TERP.RegTool/FrmRegTool.cs:15-149
        //        Configs (SysConfig)
        // =====================================================================
        app.MapGet("/api/ops/w6/reg-tool/configs", async (AppDbContext db, ITenantContext t) =>
        {
            var keys = new[] { "RegTool_SalesMng", "RegTool_Bank", "RegTool_Ins", "RegTool_Transp" };
            var rows = await db.Configs
                .Where(c => c.OrgId == t.OrgId && keys.Contains(c.ConfigKey))
                .OrderBy(c => c.ConfigKey)
                .Select(c => new
                {
                    c.ConfigKey,
                    c.ConfigValue,
                    c.Description,
                    c.UpdatedAt
                })
                .ToListAsync();

            return Results.Ok(new { count = rows.Count, items = rows });
        }).RequireAuthorization();

        app.MapPost("/api/ops/w6/reg-tool/generate", async (
            W6RegToolGenerateDto dto, AppDbContext db, ITenantContext t) =>
        {
            var clientType = (dto.ClientType ?? "").Trim().ToUpperInvariant();
            var wsUrl = (dto.WsUrl ?? "").Trim();
            if (wsUrl.Length == 0 || !Uri.TryCreate(wsUrl, UriKind.Absolute, out var uri)
                || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
                return Results.BadRequest(new { error = "CommonSaveMasterData_SpecialRecheck", message = "Địa chỉ WebService URL không hợp lệ (chỉ nhận http/https)!" });

            string suffix, regPath, cfgKey;
            switch (clientType)
            {
                case "SALESMNG":
                case "HTCSALES":
                    suffix = "|WSHTC|WSHTC";
                    regPath = @"HKEY_CURRENT_USER\Software\idocNet\ERP.SalesMng";
                    cfgKey = "RegTool_SalesMng";
                    break;
                case "BANK":
                case "HTCBANK":
                    suffix = "|idocNet.WSBank|idocNet.WSBank";
                    regPath = @"HKEY_CURRENT_USER\Software\idocNet\ERP.Bank";
                    cfgKey = "RegTool_Bank";
                    break;
                case "INS":
                case "HTCINS":
                    suffix = "|idocNet.WSIns|idocNet.WSIns";
                    regPath = @"HKEY_CURRENT_USER\Software\idocNet\ERP.Ins";
                    cfgKey = "RegTool_Ins";
                    break;
                case "TRANSP":
                case "HTCTRANSP":
                    suffix = "|idocNet.WSTransp|idocNet.WSTransp";
                    regPath = @"HKEY_CURRENT_USER\Software\idocNet\ERP.Transp";
                    cfgKey = "RegTool_Transp";
                    break;
                default:
                    return Results.BadRequest(new { error = "CommonSaveMasterData", message = "Hãy chọn loại client hợp lệ (SalesMng, Bank, Ins, Transp)!" });
            }

            var contentToEncrypt = wsUrl + suffix;
            var encrypted = EncryptHtcConfig(contentToEncrypt, "idocNet");
            var regContent = $"Windows Registry Editor Version 5.00\n\n[{regPath}]\n\"HTCConfig\"=\"{encrypted}\"";

            if (dto.SaveToConfig == true)
            {
                await UpsertConfigAsync(db, t.OrgId, cfgKey, wsUrl, $"URL dịch vụ RegTool ({clientType})");
                await db.SaveChangesAsync();
            }

            return Results.Ok(new
            {
                clientType,
                wsUrl,
                contentToEncrypt,
                encrypted,
                regPath,
                regContent,
                savedKey = dto.SaveToConfig == true ? cfgKey : null
            });
        }).RequireAuthorization();

        return app;
    }
}

public sealed record W6DepartmentUpsertDto(string? DepartmentCode, string? DepartmentName, string? DepartmentDesc, string? Remark, string? FlagActive = "1", bool? CreateOnly = false);
public sealed record W6DepartmentPatchDto(string? DepartmentName, string? DepartmentDesc, string? Remark, string? FlagActive);

public sealed record W6SysGroupUpsertDto(string? GroupCode, string? GroupName, string? PartnerCode = "DESKTOPAPPHTC", string? DealerCode = null, string? IsReadOnly = null, string? FlagActive = "1", bool? CreateOnly = false);
public sealed record W6SysGroupPatchDto(string? GroupName, string? PartnerCode, string? DealerCode, string? IsReadOnly, string? FlagActive);

public sealed record W6SysUserUpsertDto(
    string? UserCode, string? UserName, string? Password, string? PartnerCode = "DESKTOPAPPHTC",
    string? DealerCode = null, string? BankCode = null, string? TransporterCode = null, string? InsCompanyCode = null,
    string? FlagSysAdmin = "0", string? FlagSysViewer = "0", string? FlagActive = "1", bool? CreateOnly = false);
public sealed record W6SysUserPatchDto(
    string? UserName, string? PartnerCode, string? DealerCode, string? BankCode, string? TransporterCode,
    string? InsCompanyCode, string? FlagSysAdmin, string? FlagSysViewer, string? FlagActive);
public sealed record W6SysUserResetPwdDto(string? NewPassword);

public sealed record W6MapGroupUserSaveDto(string? GroupCode, List<string>? UserCodes, string? DealerCode = null);
public sealed record W6SysObjectUpsertDto(string? ObjectCode, string? ObjectType = "SCR", string? ObjectName = null, string? ObjectCodeParent = null, string? PartnerCode = "DESKTOPAPPHTC", string? FlagActive = "1");
public sealed record W6MapGroupObjectSaveDto(string? GroupCode, List<string>? ObjectCodes, string? ObjectType = null);

public sealed record W6PortalLoginDto(string? UserCode, string? Password, string? LanguageCode = "vi", string? OtherInfo = null);

public sealed record W6SettingRunJobSaveDto(string? JobCode, string? JobName, string? FlagActive);
public sealed record W6SettingRunJobPatchDto(string? JobName, string? FlagActive);

public sealed record W6UpdateSupportRowDto(string? DealNo, string? CarId, string? CustomerCodeBuyer, string? CustomerCodeHolder, string? CustomerCodeDriver, string? PlateNo);
public sealed record W6UpdateSupportApplyDto(string? Action, List<W6UpdateSupportRowDto>? Rows);

public sealed record W6MngConfigMapVinRowDto(string? CfgATMVIpCode, string? ModelCode, string? FlagActive);
public sealed record W6MngConfigMapVinBatchDto(List<W6MngConfigMapVinRowDto>? Rows);

public sealed record W6RegToolGenerateDto(string? ClientType, string? WsUrl, bool? SaveToConfig = true);

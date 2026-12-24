using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using MiniHTC.Data;
using MiniHTC.Models;

namespace MiniHTC.Services;

/// <summary>
/// MiniHTC Wave 8 Turbo — Cụm 12 màn hình Operations / Admin / System / Common / Utility / BankClient / InsClient / TranspClient / Portal (0 dòng sửa Program.cs):
/// 1. TERP.BankClient/Views/FrmBankMain.cs (Sys_Object / Mst_Bank / Pmt_Guarantee / Car_DeliveryOrder / Pmt_Payment — Portal MDI Ngân hàng)
/// 2. TERP.InsClient/Views/FrmInsMain.cs (Sys_Object / Mst_InsuranceCompany / Ins_InsuranceReq — Portal MDI Bảo hiểm)
/// 3. TERP.TranspClient/Views/FrmTranspMain.cs (Sys_Object / Mst_Transporter / Car_TransportReq / Sto_DlvMinutes / Sto_TranspPlan — Portal MDI Vận tải)
/// 4. TERP.HTCServiceClient/Views/FrmLogin.cs (2021.1.TCMotor — Sys_User / Mst_Dealer / Sys_SessionHist / SysConfig — Đăng nhập HTCServiceClient)
/// 5. TERP.HTCServiceClient/Views/Admin/FrmChangePassword.cs (2021.1.TCMotor — Ser_SysResetUserPassword: Sys_User + liên hệ SĐT/Email + Sys_SessionHist)
/// 6. TERP.HTCServiceClient/Views/FrmWsUrl.cs (2021.1.TCMotor — SysConfig — Cấu hình & kiểm tra địa chỉ WebService Dịch vụ)
/// 7. TERP.HTCServiceClient/Views/FrmMain.cs (2021.1.TCMotor — Sys_Object / Map_SysGroup_SysUser / Map_SysGroup_SysObject / Ser_RO — Portal MDI Dịch vụ)
/// 8. TERP.HTCClient/Views/Admin/Product/FrmSearchModel.cs (Mst_CarModelStd / SysConfig — Chọn nhiều Model xe hoạt động & bộ chọn nhanh)
/// 9. TERP.HTCClient/Views/Common/FrmAutoFill.cs (SysConfig / Sys_SessionHist — Tiện ích điền giá trị Text/Ngày tháng hàng loạt)
/// 10. TERP.HTCGPS.Website/Controllers/AccountController.cs (Sys_User / Sys_SessionHist — Cổng tài khoản HTCGPS Website: LogOn/Register/ChangePassword)
/// 11. TERP.HTCClient/Views/Common/FrmSearchVin.cs (Car_VIN_Get — CarVinMaster / Mst_CarModel / Mst_CarSpec / Mst_CarColor — Tìm VIN tổng quát)
/// 12. TERP.HTCClient/Views/Common/FrmSearchVinForInsuranceReq.cs (Car_VIN_Get_ForInsranceReq — CarVinMaster + 4 loại lệnh vận chuyển/điều chuyển/đóng thùng/thu hồi)
/// </summary>
public static class OperationsWave8Endpoints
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

    private static bool VerifyPasswordHash(string? storedHash, string rawPassword)
    {
        if (string.IsNullOrWhiteSpace(storedHash)) return false;
        return string.Equals(storedHash, Sha256Hex(rawPassword), StringComparison.OrdinalIgnoreCase);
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

    private static async Task<(bool IsAdmin, List<string> Groups, HashSet<string> ObjectCodes)> ResolveUserAuthAsync(
        AppDbContext db, Guid orgId, SysUser u)
    {
        if (!string.Equals(u.FlagActive, "1", StringComparison.Ordinal))
            return (false, new List<string>(), new HashSet<string>(StringComparer.OrdinalIgnoreCase));

        var isAdmin = string.Equals(u.FlagSysAdmin, "1", StringComparison.Ordinal);
        var activeGroupCodes = (await db.SysGroups
            .Where(g => g.OrgId == orgId && g.FlagActive == "1")
            .Select(g => g.GroupCode.ToUpper())
            .ToListAsync()).ToHashSet(StringComparer.OrdinalIgnoreCase);

        var groups = (await db.MapSysGroupSysUsers
            .Where(m => m.OrgId == orgId && m.UserCode.ToLower() == u.UserCode.ToLower())
            .Select(m => m.GroupCode.ToUpper())
            .Distinct()
            .ToListAsync()).Where(gc => activeGroupCodes.Contains(gc)).ToList();

        var objs = groups.Count > 0
            ? (await db.MapSysGroupSysObjects
                .Where(m => m.OrgId == orgId && groups.Contains(m.GroupCode.ToUpper()))
                .Select(m => m.ObjectCode.ToUpper())
                .Distinct()
                .ToListAsync()).ToHashSet(StringComparer.OrdinalIgnoreCase)
            : new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        return (isAdmin, groups, objs);
    }

    private static readonly (string ObjectCode, string GroupName, string Title, string TargetHtml)[] BankPortalMenus =
    {
        ("MNU_BANKS_GRT", "Ngân hàng", "Bảo lãnh", "/bankgrt.html"),
        ("MNU_BANKS_TRANSPORT_MINUTES", "Ngân hàng", "Biên bản bàn giao", "/banktm.html"),
        ("MNU_BANKS_DO", "Ngân hàng", "Lệnh xuất xe", "/bankdo.html"),
        ("MNU_BANKS_MNG_GRT_CLAIM_BANK", "Ngân hàng", "Quản lý công văn", "/grtclaim.html"),
        ("MNU_BANKS_MNG_GRT_CLAIM_BANK_EXT", "Ngân hàng", "Quản lý công văn gia hạn/phát hành bảo lãnh", "/grtclaimext.html"),
        ("MNU_BANKS_MNG_PM", "Ngân hàng", "Ngân hàng theo dõi thanh toán", "/bankpm.html"),
        ("MNU_BANKS_MNG_INVOICE", "Ngân hàng", "Quản lý hóa đơn đại lý HTC", "/invoicelist.html"),
        ("MNU_RPT_BANKGUARANTEE", "Báo cáo", "Báo cáo xe bảo lãnh ngân hàng", "/rpt_guaranteebank.html"),
        ("MNU_RPT_BANK_BC_TINH_TRANG_HS_HIEU_LUC_BAO_LANH", "Báo cáo", "Báo cáo tình trạng hồ sơ hiệu lực bảo lãnh", "/grtvalidity.html"),
        ("MNU_GPS_BANK_QUAN_LY_DINH_VI_XE_TD", "GPS", "Quản lý lịch trình xe", "/gpsbalance.html"),
        ("MNU_GPS_BANK_QUAN_LY_DINH_VI_XE_DL", "GPS", "Quản lý định vị xe tại đại lý", "/googlemaps.html"),
        ("MNU_CONTRACTS_MNG_BANK_DMS40_CT_DEALERCONTRACT", "Hợp đồng", "Ngân hàng quản lý hợp đồng", "/dmsdealercontract.html"),
        ("MNU_CONTRACTS_MNG_BANK_DMS40_DLRCTR_CANCELBANKMD", "Hợp đồng", "Ngân hàng quản lý hủy phát hành bảo lãnh", "/dmscancel.html")
    };

    private static readonly (string ObjectCode, string Category, string Title, string PhysicalClass, string TargetHtml)[] ServicePortalMenus =
    {
        ("MDI_ID_SERVICES_SER_CUSTOMER", "Services", "Quản lý khách hàng dịch vụ", "FrmCustomerSearch", "/servicecustomer.html"),
        ("MDI_ID_SERVICES_MST_SERVICES", "Services", "Danh mục công việc dịch vụ", "FrmServiceSearch", "/serviceitem.html"),
        ("MDI_ID_SERVICES_MST_PART", "Services", "Danh mục phụ tùng dịch vụ", "FrmPartSearch", "/servicepart.html"),
        ("MDI_ID_SERVICES_REPRAIRORDER", "Services", "Lệnh sửa chữa (RO)", "FrmRepairOrder", "/repairorder.html"),
        ("MDI_ID_SERVICES_QUOTATION", "Services", "Báo giá sửa chữa", "FrmQuotation", "/servicequotation.html"),
        ("MDI_ID_STATUS_SERVICES", "Services", "Bảng trạng thái xưởng", "FrmStatusService", "/rostatusboard.html"),
        ("MDI_ID_INV_STOCK_IN_SEARCH", "Inventory", "Quản lý phiếu nhập kho", "FrmStockInSearch", "/stockin.html"),
        ("MDI_ID_INV_STOCK_OUT_SEARCH", "Inventory", "Quản lý phiếu xuất kho", "FrmStockOutSearch", "/stockout.html"),
        ("MDI_ID_WARRANTYREPORT_LIST_HTC", "Warranty", "Báo cáo bảo hành HTC", "FrmWarrantyReportSearch", "/warrantyclaim.html"),
        ("MDI_ID_ADM_PARAM_SETTING", "Admin", "Tham số dịch vụ", "FrmParam", "/ops_service_param.html"),
        ("MDI_ID_ADM_CHANGEPASSWORD", "Admin", "Đổi mật khẩu Dịch vụ", "frmChangePassword", "/ops_service_changepassword.html"),
        ("MDI_ID_AUTH_MNG_USER", "Auth", "Quản lý người dùng", "FrmMngUser", "/ops_auth_user.html"),
        ("MDI_ID_REPORT_KPI", "Report", "Báo cáo KPI Dịch vụ", "FrmReportKPI", "/rpt_display_kpi.html"),
        ("MDI_ID_SMS_SEND_MNG", "SMS", "Quản lý gửi SMS", "FrmSmsMng", "/sendsms.html"),
        ("MDI_ID_SEND_EMAIL_TEMPEMAIL", "Email", "Mẫu email CSKH", "FrmEmailTemp", "/emailtemplate.html")
    };

    private static readonly string[] ServiceTemplateFiles =
    {
        "Tmp.Quotation.xml",
        "Tmp.Invoice.xml",
        "Tmp.KPI.xml",
        "Tmp.Cam.xml",
        "Tmp.OrderPart.xml",
        "Tmp.Report_KPI.xml"
    };

    public static WebApplication MapOperationsWave8Endpoints(this WebApplication app)
    {
        // =====================================================================
        // 1. FrmBankMain.cs (TERP.BankClient) — Portal MDI Ngân hàng
        // Nguồn: TERP.BankClient/Views/FrmBankMain.cs:53-169
        //        Error.Bank.cs (CmApp_Sys_User_UserCodeNotFound / CmApp_Mst_Bank_BankCodeNotFound / SysGetMapSysUserSysObjectForCurrentUser)
        // =====================================================================
        app.MapGet("/api/ops/w8/bank-portal/overview", async (
            AppDbContext db, ITenantContext t, string? userCode, string? bankCode, string? q) =>
        {
            SysUser? user = null;
            bool isSysAdmin = true;
            var groups = new List<string>();
            var objSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            if (!string.IsNullOrWhiteSpace(userCode))
            {
                var uc = userCode.Trim();
                user = await db.SysUsers.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.UserCode.ToLower() == uc.ToLower());
                if (user is null)
                    return Results.NotFound(new { error = "CmApp_Sys_User_UserCodeNotFound", userCode = uc });

                (isSysAdmin, groups, objSet) = await ResolveUserAuthAsync(db, t.OrgId, user);
            }

            var resolvedBankCode = !string.IsNullOrWhiteSpace(bankCode)
                ? bankCode.Trim().ToUpperInvariant()
                : (user?.BankCode ?? "").Trim().ToUpperInvariant();

            MstBank? bank = null;
            if (resolvedBankCode.Length > 0)
            {
                bank = await db.MstBanks.FirstOrDefaultAsync(b => b.OrgId == t.OrgId && b.BankCode == resolvedBankCode);
                if (bank is null && !string.IsNullOrWhiteSpace(bankCode))
                    return Results.NotFound(new { error = "CmApp_Mst_Bank_BankCodeNotFound", bankCode = resolvedBankCode });
            }

            var banks = await db.MstBanks
                .Where(b => b.OrgId == t.OrgId && b.FlagActive == "1")
                .OrderBy(b => b.BankCode)
                .Select(b => new { b.BankCode, b.BankName, b.FlagPaymentBank, b.FlagMortageBank, b.FlagMonitorBank })
                .ToListAsync();

            var grtQuery = db.BankGuarantees.Where(g => g.OrgId == t.OrgId);
            var doQuery = db.BankDeliveryOrders.Where(d => d.OrgId == t.OrgId);
            var pmQuery = db.BankPayments.Where(p => p.OrgId == t.OrgId);
            if (resolvedBankCode.Length > 0)
            {
                grtQuery = grtQuery.Where(g => g.BankCode == resolvedBankCode || g.BankCodeMonitor == resolvedBankCode);
                doQuery = doQuery.Where(d => d.BankCode == resolvedBankCode || d.BankCodeMonitor == resolvedBankCode);
                pmQuery = pmQuery.Where(p => p.BankCodeSend == resolvedBankCode || p.BankCodeReceive == resolvedBankCode || p.BankLending == resolvedBankCode);
            }

            var grtTotals = await grtQuery.Select(g => new { g.Status, g.TotalAmount }).ToListAsync();
            var doCount = await doQuery.CountAsync();
            var doOpenCount = await doQuery.Where(d => d.Status == "Open").CountAsync();
            var pmAmounts = await pmQuery.Select(p => new { p.PaymentStatus, p.TotalAmount }).ToListAsync();

            var kw = (q ?? "").Trim();
            var menus = BankPortalMenus
                .Where(m => kw.Length == 0
                    || m.ObjectCode.Contains(kw, StringComparison.OrdinalIgnoreCase)
                    || m.Title.Contains(kw, StringComparison.OrdinalIgnoreCase)
                    || m.GroupName.Contains(kw, StringComparison.OrdinalIgnoreCase))
                .Select((m, idx) => new
                {
                    stt = idx + 1,
                    objectCode = m.ObjectCode,
                    groupName = m.GroupName,
                    title = m.Title,
                    targetHtml = m.TargetHtml,
                    authorized = isSysAdmin || objSet.Contains(m.ObjectCode)
                })
                .ToList();

            var prefKey = "BANK_PORTAL_PREF_" + (user?.UserCode ?? "DEFAULT").ToUpperInvariant();
            var prefRow = await db.Configs.FirstOrDefaultAsync(c => c.OrgId == t.OrgId && c.ConfigKey == prefKey);

            return Results.Ok(new
            {
                userCode = user?.UserCode,
                fullName = user?.UserName,
                isSysAdmin,
                groups,
                bankCode = resolvedBankCode,
                bankName = bank?.BankName,
                banks,
                kpis = new
                {
                    guaranteeCount = grtTotals.Count,
                    guaranteePendingCount = grtTotals.Count(x => x.Status == "P"),
                    guaranteeTotalAmount = grtTotals.Sum(x => x.TotalAmount),
                    doCount,
                    doOpenCount,
                    paymentCount = pmAmounts.Count,
                    paymentTotalAmount = pmAmounts.Sum(x => x.TotalAmount)
                },
                preferences = prefRow?.ConfigValue,
                authorizedCount = menus.Count(x => x.authorized),
                count = menus.Count,
                items = menus
            });
        }).RequireAuthorization();

        app.MapPost("/api/ops/w8/bank-portal/seed-menus", async (AppDbContext db, ITenantContext t) =>
        {
            await using var tx = await db.Database.BeginTransactionAsync();
            try
            {
                int added = 0, skipped = 0;
                foreach (var m in BankPortalMenus)
                {
                    var exists = await db.SysObjects.AnyAsync(o => o.OrgId == t.OrgId && o.ObjectCode == m.ObjectCode);
                    if (exists) { skipped++; continue; }
                    db.SysObjects.Add(new SysObject
                    {
                        OrgId = t.OrgId,
                        ObjectCode = m.ObjectCode,
                        ObjectType = "MENU",
                        ObjectName = m.Title,
                        ObjectCodeParent = "BAR_" + m.GroupName.ToUpperInvariant(),
                        ObjectCodeExec = m.ObjectCode,
                        PhysicalAssembly = "TERP.BankClient",
                        PhysicalClass = "FrmBankMain",
                        FlagExecModal = "0",
                        PartnerCode = "DESKTOPAPPBANK",
                        FlagActive = "1"
                    });
                    added++;
                }
                await db.SaveChangesAsync();
                await tx.CommitAsync();
                return Results.Ok(new { added, skipped, totalStandard = BankPortalMenus.Length, message = "Đồng bộ menu BankClient thành công!" });
            }
            catch
            {
                await tx.RollbackAsync();
                db.ChangeTracker.Clear();
                throw;
            }
        }).RequireAuthorization();

        app.MapPut("/api/ops/w8/bank-portal/preferences", async (
            W8PortalPrefDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal principal) =>
        {
            var uc = (string.IsNullOrWhiteSpace(dto.UserCode) ? Actor(principal) : dto.UserCode).Trim().ToUpperInvariant();
            var prefKey = "BANK_PORTAL_PREF_" + uc;
            var existing = await db.Configs.FirstOrDefaultAsync(c => c.OrgId == t.OrgId && c.ConfigKey == prefKey);
            var current = ParseJsonDict(existing?.ConfigValue);
            if (dto.LayoutStyle is not null) current["layoutStyle"] = dto.LayoutStyle.Trim();
            if (dto.UseTabMdi.HasValue) current["useTabMdi"] = dto.UseTabMdi.Value ? "1" : "0";
            if (dto.DefaultScopeCode is not null) current["defaultBankCode"] = dto.DefaultScopeCode.Trim().ToUpperInvariant();
            var serialized = JsonSerializer.Serialize(current);
            await UpsertConfigAsync(db, t.OrgId, prefKey, serialized, "Cấu hình giao diện MDI BankClient");
            await db.SaveChangesAsync();
            return Results.Ok(new { configKey = prefKey, preferences = current, message = "Đã lưu tùy chọn Bank Portal!" });
        }).RequireAuthorization();

        // =====================================================================
        // 2. FrmInsMain.cs (TERP.InsClient) — Portal MDI Bảo hiểm
        // Nguồn: TERP.InsClient/Views/FrmInsMain.cs:35-213
        //        Error.Ins.cs (CmApp_Sys_User_UserCodeNotFound / CmApp_Mst_InsuranceCompany_InsCompanyCodeNotFound)
        // =====================================================================
        app.MapGet("/api/ops/w8/ins-portal/overview", async (
            AppDbContext db, ITenantContext t, string? userCode, string? insCompanyCode) =>
        {
            SysUser? user = null;
            bool isSysAdmin = true;
            var groups = new List<string>();
            var objSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            if (!string.IsNullOrWhiteSpace(userCode))
            {
                var uc = userCode.Trim();
                user = await db.SysUsers.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.UserCode.ToLower() == uc.ToLower());
                if (user is null)
                    return Results.NotFound(new { error = "CmApp_Sys_User_UserCodeNotFound", userCode = uc });

                (isSysAdmin, groups, objSet) = await ResolveUserAuthAsync(db, t.OrgId, user);
            }

            var resolvedInsCode = !string.IsNullOrWhiteSpace(insCompanyCode)
                ? insCompanyCode.Trim().ToUpperInvariant()
                : (user?.InsCompanyCode ?? "").Trim().ToUpperInvariant();

            MstInsuranceCompany? company = null;
            if (resolvedInsCode.Length > 0)
            {
                company = await db.MstInsuranceCompanies.FirstOrDefaultAsync(c => c.OrgId == t.OrgId && c.InsCompanyCode == resolvedInsCode);
                if (company is null && !string.IsNullOrWhiteSpace(insCompanyCode))
                    return Results.NotFound(new { error = "CmApp_Mst_InsuranceCompany_InsCompanyCodeNotFound", insCompanyCode = resolvedInsCode });
            }

            var companies = await db.MstInsuranceCompanies
                .Where(c => c.OrgId == t.OrgId && c.FlagActive == "1")
                .OrderBy(c => c.InsCompanyCode)
                .Select(c => new { c.InsCompanyCode, c.InsCompanyName, c.Tel, c.Address, c.Website })
                .ToListAsync();

            var reqQuery = db.InsuranceReqs.Where(r => r.OrgId == t.OrgId);
            if (resolvedInsCode.Length > 0)
                reqQuery = reqQuery.Where(r => r.InsCompanyCode == resolvedInsCode);

            var reqStatuses = await reqQuery.Select(r => r.Status).ToListAsync();
            var recentReqs = await reqQuery
                .OrderByDescending(r => r.Id)
                .Take(20)
                .Select(r => new { r.Id, r.InsReqNo, r.InsCompanyCode, r.InsTypeCode, r.EffectiveDate, r.Status, r.CreatedAt })
                .ToListAsync();

            var prefKey = "INS_PORTAL_PREF_" + (user?.UserCode ?? "DEFAULT").ToUpperInvariant();
            var prefRow = await db.Configs.FirstOrDefaultAsync(c => c.OrgId == t.OrgId && c.ConfigKey == prefKey);

            var menus = new[]
            {
                new { stt = 1, mdiId = 103, objectCode = "MNU_INS_REQ", groupName = "Bảo hiểm", title = "Danh sách Yêu cầu bảo hiểm", physicalClass = "FrmInsReq", targetHtml = "/insurancereq.html", authorized = true },
                new { stt = 2, mdiId = 104, objectCode = "MNU_INS_CHANGEPWD", groupName = "Hệ thống", title = "Đổi mật khẩu Cổng Bảo hiểm", physicalClass = "FrmChangePassword", targetHtml = "/ops_ins_changepassword.html", authorized = true }
            };

            return Results.Ok(new
            {
                userCode = user?.UserCode,
                fullName = user?.UserName,
                isSysAdmin,
                groups,
                insCompanyCode = resolvedInsCode,
                insCompanyName = company?.InsCompanyName,
                companies,
                kpis = new
                {
                    totalReq = reqStatuses.Count,
                    pendingReq = reqStatuses.Count(s => s == "P"),
                    approvedReq = reqStatuses.Count(s => s == "A"),
                    rejectedReq = reqStatuses.Count(s => s == "R")
                },
                recentReqs,
                preferences = prefRow?.ConfigValue,
                items = menus
            });
        }).RequireAuthorization();

        app.MapPut("/api/ops/w8/ins-portal/preferences", async (
            W8PortalPrefDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal principal) =>
        {
            var uc = (string.IsNullOrWhiteSpace(dto.UserCode) ? Actor(principal) : dto.UserCode).Trim().ToUpperInvariant();
            var prefKey = "INS_PORTAL_PREF_" + uc;
            var existing = await db.Configs.FirstOrDefaultAsync(c => c.OrgId == t.OrgId && c.ConfigKey == prefKey);
            var current = ParseJsonDict(existing?.ConfigValue);
            if (dto.LayoutStyle is not null) current["layoutStyle"] = dto.LayoutStyle.Trim();
            if (dto.UseTabMdi.HasValue) current["useTabMdi"] = dto.UseTabMdi.Value ? "1" : "0";
            if (dto.DefaultScopeCode is not null) current["defaultInsCompanyCode"] = dto.DefaultScopeCode.Trim().ToUpperInvariant();
            await UpsertConfigAsync(db, t.OrgId, prefKey, JsonSerializer.Serialize(current), "Cấu hình giao diện MDI InsClient");
            await db.SaveChangesAsync();
            return Results.Ok(new { configKey = prefKey, preferences = current, message = "Đã lưu tùy chọn Ins Portal!" });
        }).RequireAuthorization();

        // =====================================================================
        // 3. FrmTranspMain.cs (TERP.TranspClient) — Portal MDI Đơn vị Vận tải
        // Nguồn: TERP.TranspClient/Views/FrmTranspMain.cs:50-290
        //        Error.Transporter.cs (CmApp_Sys_User_UserCodeNotFound / CmApp_Mst_Transp_TranspCodeCodeNotFound)
        // =====================================================================
        app.MapGet("/api/ops/w8/transp-portal/overview", async (
            AppDbContext db, ITenantContext t, string? userCode, string? transporterCode) =>
        {
            SysUser? user = null;
            bool isSysAdmin = true;
            var groups = new List<string>();
            var objSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            if (!string.IsNullOrWhiteSpace(userCode))
            {
                var uc = userCode.Trim();
                user = await db.SysUsers.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.UserCode.ToLower() == uc.ToLower());
                if (user is null)
                    return Results.NotFound(new { error = "CmApp_Sys_User_UserCodeNotFound", userCode = uc });

                (isSysAdmin, groups, objSet) = await ResolveUserAuthAsync(db, t.OrgId, user);
            }

            var resolvedTrCode = !string.IsNullOrWhiteSpace(transporterCode)
                ? transporterCode.Trim().ToUpperInvariant()
                : (user?.TransporterCode ?? "").Trim().ToUpperInvariant();

            Transporter? transporter = null;
            if (resolvedTrCode.Length > 0)
            {
                transporter = await db.Transporters.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.TransporterCode == resolvedTrCode);
                if (transporter is null && !string.IsNullOrWhiteSpace(transporterCode))
                    return Results.NotFound(new { error = "CmApp_Mst_Transp_TranspCodeCodeNotFound", transporterCode = resolvedTrCode });
            }

            var transporters = await db.Transporters
                .Where(x => x.OrgId == t.OrgId && x.FlagActive == "1")
                .OrderBy(x => x.TransporterCode)
                .Select(x => new { x.TransporterCode, x.TransporterName, x.PhoneNo, x.TransportContractNo })
                .ToListAsync();

            var reqQ = db.TransportRequests.Where(x => x.OrgId == t.OrgId);
            var dlvQ = db.TranspDlvConfirms.Where(x => x.OrgId == t.OrgId);
            var planQ = db.TransportPlans.Where(x => x.OrgId == t.OrgId);
            if (resolvedTrCode.Length > 0)
            {
                reqQ = reqQ.Where(x => x.TransporterCode == resolvedTrCode);
                dlvQ = dlvQ.Where(x => x.TransporterCode == resolvedTrCode);
                planQ = planQ.Where(x => x.TransporterCode == resolvedTrCode);
            }

            var reqTotal = await reqQ.CountAsync();
            var reqPending = await reqQ.Where(x => x.Status == "P").CountAsync();
            var dlvTotal = await dlvQ.CountAsync();
            var dlvPending = await dlvQ.Where(x => x.FDlvMnStatus == "P" || x.TDlvMnStatus == "P").CountAsync();
            var planTotal = await planQ.CountAsync();
            var planFinished = await planQ.Where(x => x.TPStatus == "F").CountAsync();

            var prefKey = "TRANSP_PORTAL_PREF_" + (user?.UserCode ?? "DEFAULT").ToUpperInvariant();
            var prefRow = await db.Configs.FirstOrDefaultAsync(c => c.OrgId == t.OrgId && c.ConfigKey == prefKey);

            var menus = new[]
            {
                new { stt = 1, mdiId = 200, objectCode = "MDI_ID_LOGISTIC_MNG_TRANS_REQ", title = "Quản lý Yêu cầu vận tải", physicalClass = "FrmMngTransportRequest", targetHtml = "/transreq.html", authorized = true },
                new { stt = 2, mdiId = 201, objectCode = "MDI_ID_LOGISTIC_MNG_DLV_MINUTES", title = "Quản lý BBGN", physicalClass = "FrmMngDlvMinutes", targetHtml = "/transpdlv.html", authorized = true },
                new { stt = 3, mdiId = 202, objectCode = "MDI_ID_LOGISTIC_MNG_PLAN_TRANS", title = "Quản lý Kế hoạch vận tải", physicalClass = "FrmMngPlanTransport", targetHtml = "/transplan.html", authorized = true },
                new { stt = 4, mdiId = 203, objectCode = "MDI_ID_REPORT_PIVOT_TRANS_PLAN", title = "Báo cáo pivot kế hoạch vận tải", physicalClass = "FrmPivotTranspPlan", targetHtml = "/transportreport.html", authorized = true },
                new { stt = 5, mdiId = 204, objectCode = "MDI_ID_REPORT_PIVOT_TRANS_PLAN_F", title = "Báo cáo pivot kế hoạch vận tải (trạng thái F)", physicalClass = "FrmPivotTranspPlanF", targetHtml = "/transpdlvreport.html", authorized = true }
            };

            return Results.Ok(new
            {
                userCode = user?.UserCode,
                fullName = user?.UserName,
                isSysAdmin,
                groups,
                transporterCode = resolvedTrCode,
                transporterName = transporter?.TransporterName,
                transporters,
                kpis = new { reqTotal, reqPending, dlvTotal, dlvPending, planTotal, planFinished },
                preferences = prefRow?.ConfigValue,
                items = menus
            });
        }).RequireAuthorization();

        app.MapPut("/api/ops/w8/transp-portal/preferences", async (
            W8PortalPrefDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal principal) =>
        {
            var uc = (string.IsNullOrWhiteSpace(dto.UserCode) ? Actor(principal) : dto.UserCode).Trim().ToUpperInvariant();
            var prefKey = "TRANSP_PORTAL_PREF_" + uc;
            var existing = await db.Configs.FirstOrDefaultAsync(c => c.OrgId == t.OrgId && c.ConfigKey == prefKey);
            var current = ParseJsonDict(existing?.ConfigValue);
            if (dto.LayoutStyle is not null) current["layoutStyle"] = dto.LayoutStyle.Trim();
            if (dto.UseTabMdi.HasValue) current["useTabMdi"] = dto.UseTabMdi.Value ? "1" : "0";
            if (dto.DefaultScopeCode is not null) current["defaultTransporterCode"] = dto.DefaultScopeCode.Trim().ToUpperInvariant();
            await UpsertConfigAsync(db, t.OrgId, prefKey, JsonSerializer.Serialize(current), "Cấu hình giao diện MDI TranspClient");
            await db.SaveChangesAsync();
            return Results.Ok(new { configKey = prefKey, preferences = current, message = "Đã lưu tùy chọn Transp Portal!" });
        }).RequireAuthorization();

        // =====================================================================
        // 4. TERP.HTCServiceClient/Views/FrmLogin.cs (2021.1.TCMotor) — Đăng nhập Dịch vụ
        // Nguồn: 2021.1.TCMotor/Dev/DMSCarSv/V20/TERP.HTCServiceClient/Views/FrmLogin.cs:91-250
        //        TERP.Constants/Error.CarSv.cs (CommonAppData_SysUser* / CommonSignIn_InvalidPassword / CommonAppData_MstDealer*)
        // =====================================================================
        app.MapGet("/api/ops/w8/service-auth/dealers", async (AppDbContext db, ITenantContext t) =>
        {
            var dealers = await db.Dealers
                .Where(d => d.OrgId == t.OrgId && (d.FlagActive == "1" || (d.FlagActive == null && d.Status == "1")))
                .OrderBy(d => d.DealerCode)
                .Select(d => new { d.DealerCode, d.DealerName, d.WsUrlAddr })
                .Take(300)
                .ToListAsync();

            var tplCfg = await db.Configs.FirstOrDefaultAsync(c => c.OrgId == t.OrgId && c.ConfigKey == "SERVICE_TEMPLATES_URI");
            return Results.Ok(new
            {
                defaultDealers = new[] { "HTC", "VN099" },
                dealers,
                templatesUri = tplCfg?.ConfigValue ?? "https://templates.htc.local/dms",
                templates = ServiceTemplateFiles
            });
        }).RequireAuthorization();

        app.MapGet("/api/ops/w8/service-auth/sessions", async (AppDbContext db, ITenantContext t, string? userCode) =>
        {
            var q = db.SysSessionHists.Where(s => s.OrgId == t.OrgId && s.ServiceCode == "WSSV");
            if (!string.IsNullOrWhiteSpace(userCode))
            {
                var uc = userCode.Trim().ToLowerInvariant();
                q = q.Where(s => s.UserCode != null && s.UserCode.ToLower() == uc);
            }
            var items = await q.OrderByDescending(s => s.Id).Take(50).Select(s => new
            {
                s.Id,
                s.SessionId,
                s.UserCode,
                s.ServiceCode,
                s.FunctionName,
                s.DateTimeLogin,
                s.InfoInternal
            }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();

        app.MapPost("/api/ops/w8/service-auth/login", async (
            W8ServiceLoginDto dto, AppDbContext db, ITenantContext t) =>
        {
            var username = (dto.UserCode ?? "").Trim();
            var password = dto.Password ?? "";
            if (username.Length == 0)
                return Results.BadRequest(new { error = "CommonAppData_SysUserNotFound", message = "Tên đăng nhập không được trống!" });

            var u = await db.SysUsers.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.UserCode.ToLower() == username.ToLower());
            if (u is null)
                return Results.BadRequest(new { error = "CommonAppData_SysUserNotFound", userCode = username });
            if (!string.Equals(u.FlagActive, "1", StringComparison.Ordinal))
                return Results.BadRequest(new { error = "CommonAppData_SysUserClosed", userCode = u.UserCode });
            if (!VerifyPasswordHash(u.UserPasswordHash, password))
                return Results.BadRequest(new { error = "CommonSignIn_InvalidPassword", userCode = u.UserCode });

            var selectedDealer = !string.IsNullOrWhiteSpace(dto.DealerCode)
                ? dto.DealerCode.Trim().ToUpperInvariant()
                : (u.DealerCode ?? "HTC").Trim().ToUpperInvariant();

            if (!string.Equals(selectedDealer, "HTC", StringComparison.OrdinalIgnoreCase))
            {
                var dealer = await db.Dealers.FirstOrDefaultAsync(d => d.OrgId == t.OrgId && d.DealerCode.ToUpper() == selectedDealer);
                if (dealer is null)
                    return Results.BadRequest(new { error = "CommonAppData_MstDealerNotFound", dealerCode = selectedDealer });
                var dActive = string.Equals(dealer.FlagActive, "1", StringComparison.Ordinal)
                    || (dealer.FlagActive is null && string.Equals(dealer.Status, "1", StringComparison.Ordinal));
                if (!dActive)
                    return Results.BadRequest(new { error = "CommonAppData_MstDealerClosed", dealerCode = selectedDealer });
            }

            var tplCfg = await db.Configs.FirstOrDefaultAsync(c => c.OrgId == t.OrgId && c.ConfigKey == "SERVICE_TEMPLATES_URI");
            var loyaltyCfg = await db.Configs.FirstOrDefaultAsync(c => c.OrgId == t.OrgId && c.ConfigKey == "SERVICE_LOYALTY_URL");

            await using var tx = await db.Database.BeginTransactionAsync();
            try
            {
                var now = DateTime.Now;
                var tIdOrg = now.ToString("yyyyMMdd.HHmmss.ffffff");
                var sessionId = "SV-" + tIdOrg;
                db.SysSessionHists.Add(new SysSessionHist
                {
                    OrgId = t.OrgId,
                    SessionId = sessionId,
                    RootSvCode = "WSSV",
                    RootUserCode = u.UserCode,
                    ServiceCode = "WSSV",
                    UserCode = u.UserCode,
                    FunctionName = "Signin",
                    LanguageCode = "vi",
                    DateTimeLogin = now,
                    InfoInternal = $"DealerCode={selectedDealer}|SysAdmin={u.FlagSysAdmin ?? "0"}",
                    CreatedDateTime = now,
                    CreatedBy = u.UserCode,
                    LogLUDateTime = now,
                    LogLUBy = u.UserCode
                });
                await db.SaveChangesAsync();
                await tx.CommitAsync();

                return Results.Ok(new
                {
                    sessionId,
                    tIdOrg,
                    username = u.UserCode,
                    fullName = u.UserName,
                    dealerCode = selectedDealer,
                    flagSysAdmin = u.FlagSysAdmin,
                    loyaltyUrl = loyaltyCfg?.ConfigValue ?? "https://loyalty.hyundai.local",
                    templatesUri = tplCfg?.ConfigValue ?? "https://templates.htc.local/dms",
                    templates = ServiceTemplateFiles,
                    loginTime = now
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
        // 5. TERP.HTCServiceClient/Views/Admin/FrmChangePassword.cs (2021.1.TCMotor)
        // Nguồn: 2021.1.TCMotor/Dev/DMSCarSv/V20/TERP.HTCServiceClient/Views/Admin/FrmChangePassword.cs:26-119
        //        Error.CarSv.cs (Ser_SysResetUserPassword / Ser_SysGetCurentUser / CommonSignIn_InvalidPassword)
        // =====================================================================
        app.MapGet("/api/ops/w8/service-auth/current-user", async (
            AppDbContext db, ITenantContext t, string? userCode, ClaimsPrincipal principal) =>
        {
            var code = string.IsNullOrWhiteSpace(userCode) ? Actor(principal) : userCode.Trim();
            var u = await db.SysUsers.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.UserCode.ToLower() == code.ToLower());
            if (u is null)
                return Results.NotFound(new { error = "Ser_SysGetCurentUser", userCode = code });

            var contactKey = "SERVICE_USER_CONTACT_" + u.UserCode.ToUpperInvariant();
            var contactRow = await db.Configs.FirstOrDefaultAsync(c => c.OrgId == t.OrgId && c.ConfigKey == contactKey);
            var contact = ParseJsonDict(contactRow?.ConfigValue);

            return Results.Ok(new
            {
                u.Id,
                u.UserCode,
                u.UserName,
                u.DealerCode,
                u.FlagSysAdmin,
                u.FlagActive,
                hasPassword = !string.IsNullOrWhiteSpace(u.UserPasswordHash),
                phone = contact.TryGetValue("phone", out var ph) ? ph : "",
                email = contact.TryGetValue("email", out var em) ? em : ""
            });
        }).RequireAuthorization();

        app.MapPost("/api/ops/w8/service-auth/change-password", async (
            W8ServiceChangePasswordDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal principal) =>
        {
            var code = string.IsNullOrWhiteSpace(dto.UserCode) ? Actor(principal) : dto.UserCode.Trim();
            var oldPwd = (dto.OldPassword ?? "").Trim();
            var newPwd = (dto.NewPassword ?? "").Trim();
            var cfPwd = (dto.ConfirmPassword ?? "").Trim();

            if (oldPwd.Length == 0)
                return Results.BadRequest(new { error = "CommonSignIn_InvalidPassword", message = "Mật khẩu hiện tại không được để trống!" });
            if (newPwd.Length < 6 || newPwd.Length > 30)
                return Results.BadRequest(new { error = "Ser_SysResetUserPassword", message = "Mật khẩu phải từ 6 đến 30 ký tự!" });
            if (newPwd != cfPwd)
                return Results.BadRequest(new { error = "Ser_SysResetUserPassword", message = "Xác nhận mật khẩu chưa đúng!" });

            var u = await db.SysUsers.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.UserCode.ToLower() == code.ToLower());
            if (u is null)
                return Results.BadRequest(new { error = "CommonAppData_SysUserNotFound", userCode = code });
            if (!string.Equals(u.FlagActive, "1", StringComparison.Ordinal))
                return Results.BadRequest(new { error = "CommonAppData_SysUserClosed", userCode = u.UserCode });
            if (!VerifyPasswordHash(u.UserPasswordHash, oldPwd))
                return Results.BadRequest(new { error = "CommonSignIn_InvalidPassword", userCode = u.UserCode, message = "Mật khẩu hiện tại không đúng!" });

            var contactKey = "SERVICE_USER_CONTACT_" + u.UserCode.ToUpperInvariant();
            var existingCfg = await db.Configs.FirstOrDefaultAsync(c => c.OrgId == t.OrgId && c.ConfigKey == contactKey);
            var contact = ParseJsonDict(existingCfg?.ConfigValue);
            if (dto.Phone is not null) contact["phone"] = dto.Phone.Trim();
            if (dto.Email is not null) contact["email"] = dto.Email.Trim();

            await using var tx = await db.Database.BeginTransactionAsync();
            try
            {
                var now = DateTime.Now;
                u.UserPasswordHash = Sha256Hex(newPwd);
                await UpsertConfigAsync(db, t.OrgId, contactKey, JsonSerializer.Serialize(contact), "Liên hệ người dùng HTCServiceClient");
                db.SysSessionHists.Add(new SysSessionHist
                {
                    OrgId = t.OrgId,
                    SessionId = "PWD-SV-" + now.ToString("yyyyMMdd.HHmmss.ffffff"),
                    RootSvCode = "WSSV",
                    RootUserCode = u.UserCode,
                    ServiceCode = "WSSV",
                    UserCode = u.UserCode,
                    FunctionName = "Ser_SysResetUserPassword",
                    LanguageCode = "vi",
                    DateTimeLogin = now,
                    InfoInternal = $"ChangedBy={Actor(principal)}",
                    CreatedDateTime = now,
                    CreatedBy = Actor(principal),
                    LogLUDateTime = now,
                    LogLUBy = Actor(principal)
                });
                await db.SaveChangesAsync();
                await tx.CommitAsync();
                return Results.Ok(new
                {
                    userCode = u.UserCode,
                    phone = contact.TryGetValue("phone", out var ph) ? ph : "",
                    email = contact.TryGetValue("email", out var em) ? em : "",
                    changed = true,
                    message = "Đổi mật khẩu & cập nhật liên hệ thành công!"
                });
            }
            catch
            {
                await tx.RollbackAsync();
                db.ChangeTracker.Clear();
                throw;
            }
        }).RequireAuthorization();

        app.MapPut("/api/ops/w8/service-auth/contact", async (
            W8ServiceContactPatchDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal principal) =>
        {
            var code = string.IsNullOrWhiteSpace(dto.UserCode) ? Actor(principal) : dto.UserCode.Trim();
            if (!string.Equals(code, Actor(principal), StringComparison.OrdinalIgnoreCase) && !VinaCore.Core.Security.VinaScreenRbacEndpoints.IsAdminPrincipal(principal))
                return Results.Json(new { error = "Chỉ quản trị viên được sửa liên hệ của người khác." }, statusCode: 403);
            var u = await db.SysUsers.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.UserCode.ToLower() == code.ToLower());
            if (u is null)
                return Results.NotFound(new { error = "CommonAppData_SysUserNotFound", userCode = code });

            var contactKey = "SERVICE_USER_CONTACT_" + u.UserCode.ToUpperInvariant();
            var existingCfg = await db.Configs.FirstOrDefaultAsync(c => c.OrgId == t.OrgId && c.ConfigKey == contactKey);
            var contact = ParseJsonDict(existingCfg?.ConfigValue);
            if (dto.Phone is not null) contact["phone"] = dto.Phone.Trim();
            if (dto.Email is not null) contact["email"] = dto.Email.Trim();

            await UpsertConfigAsync(db, t.OrgId, contactKey, JsonSerializer.Serialize(contact), "Liên hệ người dùng HTCServiceClient");
            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                userCode = u.UserCode,
                phone = contact.TryGetValue("phone", out var ph) ? ph : "",
                email = contact.TryGetValue("email", out var em) ? em : "",
                message = "Đã cập nhật liên hệ!"
            });
        }).RequireAuthorization();

        // =====================================================================
        // 6. TERP.HTCServiceClient/Views/FrmWsUrl.cs (2021.1.TCMotor)
        // Nguồn: 2021.1.TCMotor/Dev/DMSCarSv/V20/TERP.HTCServiceClient/Views/FrmWsUrl.cs:15-57
        // =====================================================================
        app.MapGet("/api/ops/w8/service-ws-url", async (AppDbContext db, ITenantContext t, string? q) =>
        {
            var query = db.Configs.Where(c => c.OrgId == t.OrgId &&
                (c.ConfigKey == "SERVICE_WS_URL"
                || c.ConfigKey == "SERVICE_TEMPLATES_URI"
                || c.ConfigKey == "SERVICE_LOYALTY_URL"
                || c.ConfigKey.StartsWith("SERVICE_WS_URL_")));

            if (!string.IsNullOrWhiteSpace(q))
            {
                var pat = EscapeLikePattern(q);
                query = query.Where(c =>
                    EF.Functions.Like(c.ConfigKey, pat, "\\")
                    || (c.ConfigValue != null && EF.Functions.Like(c.ConfigValue, pat, "\\")));
            }

            var list = await query.OrderBy(c => c.ConfigKey).Take(200).AsNoTracking().ToListAsync();
            var items = list.Select((c, idx) => new
            {
                stt = idx + 1,
                c.ConfigKey,
                c.ConfigValue,
                c.Description,
                c.UpdatedAt
            }).ToList();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();

        app.MapPost("/api/ops/w8/service-ws-url/test", (W8WsUrlTestDto dto) =>
        {
            var raw = (dto.Url ?? "").Trim();
            if (!Uri.TryCreate(raw, UriKind.Absolute, out var uri)
                || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps)
                || string.IsNullOrWhiteSpace(uri.Host))
            {
                return Results.BadRequest(new { error = "CommonServiceInit", ok = false, message = "Không thể truy cập địa chỉ dịch vụ" });
            }
            return Results.Ok(new
            {
                ok = true,
                url = uri.ToString(),
                scheme = uri.Scheme,
                host = uri.Host,
                port = uri.Port,
                message = "Truy cập thành công"
            });
        }).RequireAuthorization();

        app.MapPost("/api/ops/w8/service-ws-url/save", async (
            W8WsUrlSaveDto dto, AppDbContext db, ITenantContext t) =>
        {
            var key = string.IsNullOrWhiteSpace(dto.ConfigKey) ? "SERVICE_WS_URL" : dto.ConfigKey.Trim().ToUpperInvariant();
            if (key != "SERVICE_WS_URL" && key != "SERVICE_TEMPLATES_URI" && key != "SERVICE_LOYALTY_URL" && !key.StartsWith("SERVICE_WS_URL_", StringComparison.Ordinal))
                return Results.BadRequest(new { error = "CommonServiceInit", message = "ConfigKey phải thuộc nhóm SERVICE_WS_URL* / SERVICE_TEMPLATES_URI / SERVICE_LOYALTY_URL" });

            var raw = (dto.Url ?? "").Trim();
            if (!Uri.TryCreate(raw, UriKind.Absolute, out var uri) || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
                return Results.BadRequest(new { error = "CommonServiceInit", message = "Không thể truy cập địa chỉ dịch vụ" });

            await UpsertConfigAsync(db, t.OrgId, key, uri.ToString(), dto.Description?.Trim() ?? "Địa chỉ dịch vụ HTCServiceClient");
            await db.SaveChangesAsync();
            return Results.Ok(new { configKey = key, url = uri.ToString(), message = "Đã lưu địa chỉ dịch vụ!" });
        }).RequireAuthorization();

        app.MapPut("/api/ops/w8/service-ws-url/{key}", async (
            string key, W8WsUrlPatchDto dto, AppDbContext db, ITenantContext t) =>
        {
            var k = key.Trim().ToUpperInvariant();
            var row = await db.Configs.FirstOrDefaultAsync(c => c.OrgId == t.OrgId && c.ConfigKey == k);
            if (row is null)
                return Results.NotFound(new { error = "CommonServiceInit", configKey = k });

            if (dto.Url is not null)
            {
                var raw = dto.Url.Trim();
                if (!Uri.TryCreate(raw, UriKind.Absolute, out var uri) || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
                    return Results.BadRequest(new { error = "CommonServiceInit", message = "Không thể truy cập địa chỉ dịch vụ" });
                row.ConfigValue = uri.ToString();
            }
            if (dto.Description is not null)
                row.Description = dto.Description.Trim();
            row.UpdatedAt = DateTime.Now;
            await db.SaveChangesAsync();
            return Results.Ok(new { row.ConfigKey, row.ConfigValue, row.Description, row.UpdatedAt });
        }).RequireAuthorization();

        app.MapDelete("/api/ops/w8/service-ws-url/{key}", async (string key, AppDbContext db, ITenantContext t) =>
        {
            var k = key.Trim().ToUpperInvariant();
            var row = await db.Configs.FirstOrDefaultAsync(c => c.OrgId == t.OrgId && c.ConfigKey == k);
            if (row is null)
                return Results.NotFound(new { error = "CommonServiceInit", configKey = k });
            db.Configs.Remove(row);
            await db.SaveChangesAsync();
            return Results.Ok(new { deleted = k });
        }).RequireAuthorization();

        // =====================================================================
        // 7. TERP.HTCServiceClient/Views/FrmMain.cs (2021.1.TCMotor) — Portal MDI Dịch vụ
        // Nguồn: 2021.1.TCMotor/Dev/DMSCarSv/V20/TERP.HTCServiceClient/Views/FrmMain.cs:34-260
        //        Error.CarSv.cs (CommonAppData_SysUserNotFound / Ser_SysGetMapSysUserSysObjectForCurrentUser)
        // =====================================================================
        app.MapGet("/api/ops/w8/service-portal/overview", async (
            AppDbContext db, ITenantContext t, string? userCode, string? category, string? q) =>
        {
            SysUser? user = null;
            bool isSysAdmin = true;
            var groups = new List<string>();
            var objSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            if (!string.IsNullOrWhiteSpace(userCode))
            {
                var uc = userCode.Trim();
                user = await db.SysUsers.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.UserCode.ToLower() == uc.ToLower());
                if (user is null)
                    return Results.NotFound(new { error = "CommonAppData_SysUserNotFound", userCode = uc });

                (isSysAdmin, groups, objSet) = await ResolveUserAuthAsync(db, t.OrgId, user);
            }

            var roStatuses = await db.RepairOrders.Where(r => r.OrgId == t.OrgId).Select(r => r.Status).ToListAsync();
            var cat = (category ?? "").Trim();
            var kw = (q ?? "").Trim();

            var menus = ServicePortalMenus
                .Where(m => cat.Length == 0 || string.Equals(m.Category, cat, StringComparison.OrdinalIgnoreCase))
                .Where(m => kw.Length == 0
                    || m.ObjectCode.Contains(kw, StringComparison.OrdinalIgnoreCase)
                    || m.Title.Contains(kw, StringComparison.OrdinalIgnoreCase)
                    || m.PhysicalClass.Contains(kw, StringComparison.OrdinalIgnoreCase))
                .Select((m, idx) => new
                {
                    stt = idx + 1,
                    objectCode = m.ObjectCode,
                    category = m.Category,
                    title = m.Title,
                    physicalClass = m.PhysicalClass,
                    targetHtml = m.TargetHtml,
                    authorized = isSysAdmin || objSet.Contains(m.ObjectCode)
                })
                .ToList();

            var prefKey = "SERVICE_PORTAL_PREF_" + (user?.UserCode ?? "DEFAULT").ToUpperInvariant();
            var prefRow = await db.Configs.FirstOrDefaultAsync(c => c.OrgId == t.OrgId && c.ConfigKey == prefKey);

            return Results.Ok(new
            {
                userCode = user?.UserCode,
                fullName = user?.UserName,
                dealerCode = user?.DealerCode,
                isSysAdmin,
                groups,
                kpis = new
                {
                    totalRO = roStatuses.Count,
                    inGarageCount = roStatuses.Count(s => s == "INGA" || s == "HRO"),
                    finishedCount = roStatuses.Count(s => s == "FNS" || s == "PAID")
                },
                preferences = prefRow?.ConfigValue,
                authorizedCount = menus.Count(x => x.authorized),
                count = menus.Count,
                items = menus
            });
        }).RequireAuthorization();

        app.MapPost("/api/ops/w8/service-portal/seed-menus", async (AppDbContext db, ITenantContext t) =>
        {
            await using var tx = await db.Database.BeginTransactionAsync();
            try
            {
                int added = 0, skipped = 0;
                foreach (var m in ServicePortalMenus)
                {
                    var exists = await db.SysObjects.AnyAsync(o => o.OrgId == t.OrgId && o.ObjectCode == m.ObjectCode);
                    if (exists) { skipped++; continue; }
                    db.SysObjects.Add(new SysObject
                    {
                        OrgId = t.OrgId,
                        ObjectCode = m.ObjectCode,
                        ObjectType = "MENU",
                        ObjectName = m.Title,
                        ObjectCodeParent = "BAR_SV_" + m.Category.ToUpperInvariant(),
                        ObjectCodeExec = m.ObjectCode,
                        PhysicalAssembly = "TERP.HTCServiceClient",
                        PhysicalClass = m.PhysicalClass,
                        FlagExecModal = "0",
                        PartnerCode = "DESKTOPAPPSV",
                        FlagActive = "1"
                    });
                    added++;
                }
                await db.SaveChangesAsync();
                await tx.CommitAsync();
                return Results.Ok(new { added, skipped, totalStandard = ServicePortalMenus.Length, message = "Đồng bộ menu HTCServiceClient thành công!" });
            }
            catch
            {
                await tx.RollbackAsync();
                db.ChangeTracker.Clear();
                throw;
            }
        }).RequireAuthorization();

        app.MapPut("/api/ops/w8/service-portal/preferences", async (
            W8PortalPrefDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal principal) =>
        {
            var uc = (string.IsNullOrWhiteSpace(dto.UserCode) ? Actor(principal) : dto.UserCode).Trim().ToUpperInvariant();
            var prefKey = "SERVICE_PORTAL_PREF_" + uc;
            var existing = await db.Configs.FirstOrDefaultAsync(c => c.OrgId == t.OrgId && c.ConfigKey == prefKey);
            var current = ParseJsonDict(existing?.ConfigValue);
            if (dto.LayoutStyle is not null) current["layoutStyle"] = dto.LayoutStyle.Trim();
            if (dto.UseTabMdi.HasValue) current["useTabMdi"] = dto.UseTabMdi.Value ? "1" : "0";
            if (dto.DefaultScopeCode is not null) current["defaultDealerCode"] = dto.DefaultScopeCode.Trim().ToUpperInvariant();
            await UpsertConfigAsync(db, t.OrgId, prefKey, JsonSerializer.Serialize(current), "Cấu hình giao diện MDI HTCServiceClient");
            await db.SaveChangesAsync();
            return Results.Ok(new { configKey = prefKey, preferences = current, message = "Đã lưu tùy chọn Service Portal!" });
        }).RequireAuthorization();

        // =====================================================================
        // 8. FrmSearchModel.cs — Chọn nhiều Model xe hoạt động (Mst_CarModelStd)
        // Nguồn: TERP.HTCClient/Views/Admin/Product/FrmSearchModel.cs:30-210
        //        Error.HTC.WH.cs (Mst_CarModel_Get)
        // =====================================================================
        app.MapGet("/api/ops/w8/search-model", async (
            AppDbContext db, ITenantContext t, string? q, string? segmentType, string? flagBusinessPlan, bool? includeInactive) =>
        {
            var query = db.CarModelStds.Where(m => m.OrgId == t.OrgId);
            if (includeInactive != true)
                query = query.Where(m => m.FlagActive == "1");
            if (!string.IsNullOrWhiteSpace(segmentType))
            {
                var st = segmentType.Trim().ToUpperInvariant();
                query = query.Where(m => m.SegmentType != null && m.SegmentType.ToUpper() == st);
            }
            if (!string.IsNullOrWhiteSpace(flagBusinessPlan))
            {
                var fb = flagBusinessPlan.Trim();
                query = query.Where(m => m.FlagBusinessPlan == fb);
            }
            if (!string.IsNullOrWhiteSpace(q))
            {
                var pat = EscapeLikePattern(q);
                query = query.Where(m =>
                    EF.Functions.Like(m.ModelCode, pat, "\\")
                    || (m.ModelName != null && EF.Functions.Like(m.ModelName, pat, "\\")));
            }

            var list = await query.OrderBy(m => m.ModelCode).Take(300).AsNoTracking().ToListAsync();
            var items = list.Select((m, idx) => new
            {
                stt = idx + 1,
                m.ModelCode,
                m.ModelName,
                m.SegmentType,
                m.FlagBusinessPlan,
                m.FlagActive,
                m.Remark
            }).ToList();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();

        app.MapGet("/api/ops/w8/search-model/presets", async (AppDbContext db, ITenantContext t) =>
        {
            var rows = await db.Configs
                .Where(c => c.OrgId == t.OrgId && c.ConfigKey.StartsWith("SEARCH_MODEL_PRESET_"))
                .OrderBy(c => c.ConfigKey)
                .Take(100)
                .AsNoTracking().ToListAsync();
            var items = rows.Select((r, idx) => new
            {
                stt = idx + 1,
                presetName = r.ConfigKey["SEARCH_MODEL_PRESET_".Length..],
                modelCodes = (r.ConfigValue ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries),
                r.Description,
                r.UpdatedAt
            }).ToList();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();

        app.MapPost("/api/ops/w8/search-model/presets", async (
            W8SearchModelPresetDto dto, AppDbContext db, ITenantContext t) =>
        {
            var name = (dto.PresetName ?? "").Trim().ToUpperInvariant();
            if (name.Length == 0)
                return Results.BadRequest(new { error = "Mst_CarModel_Get", message = "Tên bộ chọn Model không được trống!" });

            var codes = (dto.ModelCodes ?? new())
                .Select(c => (c ?? "").Trim().ToUpperInvariant())
                .Where(c => c.Length > 0)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
            if (codes.Count == 0)
                return Results.BadRequest(new { error = "Mst_CarModel_Get", message = "Chưa chọn model!" });

            var activeModels = (await db.CarModelStds
                .Where(m => m.OrgId == t.OrgId && m.FlagActive == "1")
                .Select(m => m.ModelCode)
                .ToListAsync()).ToHashSet(StringComparer.OrdinalIgnoreCase);

            foreach (var c in codes)
            {
                if (!activeModels.Contains(c))
                    return Results.BadRequest(new { error = "Mst_CarModel_Get", modelCode = c, message = $"Model {c} không tồn tại hoặc đã ngưng hoạt động!" });
            }

            var key = "SEARCH_MODEL_PRESET_" + name;
            await UpsertConfigAsync(db, t.OrgId, key, string.Join(",", codes), dto.Description?.Trim() ?? "Bộ chọn Model FrmSearchModel");
            await db.SaveChangesAsync();
            return Results.Ok(new { presetName = name, modelCodes = codes, message = "Đã lưu bộ chọn Model!" });
        }).RequireAuthorization();

        app.MapPut("/api/ops/w8/search-model/presets/{name}", async (
            string name, W8SearchModelPresetPatchDto dto, AppDbContext db, ITenantContext t) =>
        {
            var pName = name.Trim().ToUpperInvariant();
            var key = "SEARCH_MODEL_PRESET_" + pName;
            var row = await db.Configs.FirstOrDefaultAsync(c => c.OrgId == t.OrgId && c.ConfigKey == key);
            if (row is null)
                return Results.NotFound(new { error = "Mst_CarModel_Get", presetName = pName });

            if (dto.ModelCodes is not null)
            {
                var codes = dto.ModelCodes.Select(c => (c ?? "").Trim().ToUpperInvariant()).Where(c => c.Length > 0).Distinct().ToList();
                if (codes.Count == 0)
                    return Results.BadRequest(new { error = "Mst_CarModel_Get", message = "Chưa chọn model!" });
                var activeModels = (await db.CarModelStds.Where(m => m.OrgId == t.OrgId && m.FlagActive == "1").Select(m => m.ModelCode).ToListAsync())
                    .ToHashSet(StringComparer.OrdinalIgnoreCase);
                foreach (var c in codes)
                {
                    if (!activeModels.Contains(c))
                        return Results.BadRequest(new { error = "Mst_CarModel_Get", modelCode = c });
                }
                row.ConfigValue = string.Join(",", codes);
            }
            if (dto.Description is not null) row.Description = dto.Description.Trim();
            row.UpdatedAt = DateTime.Now;
            await db.SaveChangesAsync();
            return Results.Ok(new { presetName = pName, modelCodes = (row.ConfigValue ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries), row.Description });
        }).RequireAuthorization();

        app.MapDelete("/api/ops/w8/search-model/presets/{name}", async (string name, AppDbContext db, ITenantContext t) =>
        {
            var pName = name.Trim().ToUpperInvariant();
            var key = "SEARCH_MODEL_PRESET_" + pName;
            var row = await db.Configs.FirstOrDefaultAsync(c => c.OrgId == t.OrgId && c.ConfigKey == key);
            if (row is null)
                return Results.NotFound(new { error = "Mst_CarModel_Get", presetName = pName });
            db.Configs.Remove(row);
            await db.SaveChangesAsync();
            return Results.Ok(new { deleted = pName });
        }).RequireAuthorization();

        // =====================================================================
        // 9. FrmAutoFill.cs / FrmAutoFillNew.cs — Tiện ích điền giá trị hàng loạt
        // Nguồn: TERP.HTCClient/Views/Common/FrmAutoFill.cs:15-120
        // =====================================================================
        app.MapGet("/api/ops/w8/common-autofill/presets", async (AppDbContext db, ITenantContext t, int? dataMode, string? q) =>
        {
            var query = db.Configs.Where(c => c.OrgId == t.OrgId && c.ConfigKey.StartsWith("AUTOFILL_PRESET_"));
            if (!string.IsNullOrWhiteSpace(q))
            {
                var pat = EscapeLikePattern(q);
                query = query.Where(c => EF.Functions.Like(c.ConfigKey, pat, "\\") || (c.ConfigValue != null && EF.Functions.Like(c.ConfigValue, pat, "\\")));
            }
            var rows = await query.OrderBy(c => c.ConfigKey).Take(200).AsNoTracking().ToListAsync();
            var parsed = rows.Select(r =>
            {
                var dict = ParseJsonDict(r.ConfigValue);
                var dm = dict.TryGetValue("dataMode", out var dms) && int.TryParse(dms, out var dmv) ? dmv : 0;
                return new
                {
                    code = r.ConfigKey["AUTOFILL_PRESET_".Length..],
                    dataMode = dm,
                    dataModeLabel = dm == 1 ? "Ngày tháng" : "Text",
                    value = dict.TryGetValue("value", out var v) ? v : "",
                    targetField = dict.TryGetValue("targetField", out var tf) ? tf : "",
                    r.Description,
                    r.UpdatedAt
                };
            })
            .Where(x => !dataMode.HasValue || x.dataMode == dataMode.Value)
            .Select((x, idx) => new { stt = idx + 1, x.code, x.dataMode, x.dataModeLabel, x.value, x.targetField, x.Description, x.UpdatedAt })
            .ToList();
            return Results.Ok(new { count = parsed.Count, items = parsed });
        }).RequireAuthorization();

        app.MapPost("/api/ops/w8/common-autofill/presets", async (
            W8AutoFillPresetDto dto, AppDbContext db, ITenantContext t) =>
        {
            var code = (dto.Code ?? "").Trim().ToUpperInvariant();
            if (code.Length == 0)
                return Results.BadRequest(new { error = "CommonServiceInit", message = "Mã mẫu AutoFill không được trống!" });
            var dm = dto.DataMode ?? 0;
            if (dm != 0 && dm != 1)
                return Results.BadRequest(new { error = "CommonServiceInit", message = "DataMode chỉ nhận 0 (Text) hoặc 1 (Ngày tháng)!" });

            var val = (dto.Value ?? "").Trim();
            if (dm == 1 && val.Length > 0 && !DateTime.TryParse(val, out _))
                return Results.BadRequest(new { error = "CommonServiceInit", message = "Giá trị ngày tháng không hợp lệ!" });

            var payload = JsonSerializer.Serialize(new Dictionary<string, string>
            {
                ["dataMode"] = dm.ToString(),
                ["value"] = val,
                ["targetField"] = (dto.TargetField ?? "").Trim()
            });
            var key = "AUTOFILL_PRESET_" + code;
            await UpsertConfigAsync(db, t.OrgId, key, payload, dto.Description?.Trim() ?? "Mẫu điền nhanh FrmAutoFill");
            await db.SaveChangesAsync();
            return Results.Ok(new { code, dataMode = dm, value = val, targetField = (dto.TargetField ?? "").Trim(), message = "Đã lưu mẫu AutoFill!" });
        }).RequireAuthorization();

        app.MapPut("/api/ops/w8/common-autofill/presets/{code}", async (
            string code, W8AutoFillPresetPatchDto dto, AppDbContext db, ITenantContext t) =>
        {
            var c = code.Trim().ToUpperInvariant();
            var key = "AUTOFILL_PRESET_" + c;
            var row = await db.Configs.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.ConfigKey == key);
            if (row is null)
                return Results.NotFound(new { error = "CommonServiceInit", code = c });

            var dict = ParseJsonDict(row.ConfigValue);
            var dm = dto.DataMode ?? (dict.TryGetValue("dataMode", out var dms) && int.TryParse(dms, out var dmv) ? dmv : 0);
            if (dm != 0 && dm != 1)
                return Results.BadRequest(new { error = "CommonServiceInit", message = "DataMode chỉ nhận 0 hoặc 1!" });

            var val = dto.Value is not null ? dto.Value.Trim() : (dict.TryGetValue("value", out var oldV) ? oldV : "");
            if (dm == 1 && val.Length > 0 && !DateTime.TryParse(val, out _))
                return Results.BadRequest(new { error = "CommonServiceInit", message = "Giá trị ngày tháng không hợp lệ!" });

            dict["dataMode"] = dm.ToString();
            dict["value"] = val;
            if (dto.TargetField is not null) dict["targetField"] = dto.TargetField.Trim();
            row.ConfigValue = JsonSerializer.Serialize(dict);
            if (dto.Description is not null) row.Description = dto.Description.Trim();
            row.UpdatedAt = DateTime.Now;
            await db.SaveChangesAsync();
            return Results.Ok(new { code = c, dataMode = dm, value = val, targetField = dict.GetValueOrDefault("targetField", ""), row.Description });
        }).RequireAuthorization();

        app.MapDelete("/api/ops/w8/common-autofill/presets/{code}", async (string code, AppDbContext db, ITenantContext t) =>
        {
            var c = code.Trim().ToUpperInvariant();
            var key = "AUTOFILL_PRESET_" + c;
            var row = await db.Configs.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.ConfigKey == key);
            if (row is null)
                return Results.NotFound(new { error = "CommonServiceInit", code = c });
            db.Configs.Remove(row);
            await db.SaveChangesAsync();
            return Results.Ok(new { deleted = c });
        }).RequireAuthorization();

        app.MapPost("/api/ops/w8/common-autofill/apply", async (
            W8AutoFillApplyDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal principal) =>
        {
            var dm = dto.DataMode ?? 0;
            if (dm != 0 && dm != 1)
                return Results.BadRequest(new { error = "CommonServiceInit", message = "DataMode chỉ nhận 0 hoặc 1!" });
            var rawVal = (dto.Value ?? "").Trim();
            string? normalizedVal = rawVal.Length == 0 ? null : rawVal;
            if (dm == 1 && normalizedVal is not null)
            {
                if (!DateTime.TryParse(normalizedVal, out var dt))
                    return Results.BadRequest(new { error = "CommonServiceInit", message = "Giá trị ngày tháng không hợp lệ!" });
                normalizedVal = dt.Date.ToString("yyyy-MM-dd");
            }
            var field = string.IsNullOrWhiteSpace(dto.TargetField) ? "EditValue" : dto.TargetField.Trim();
            var rowKeys = (dto.RowKeys ?? new()).Select(k => (k ?? "").Trim()).Where(k => k.Length > 0).Distinct().ToList();
            if (rowKeys.Count == 0)
                return Results.BadRequest(new { error = "CommonServiceInit", message = "Danh sách dòng áp dụng không được trống!" });

            var now = DateTime.Now;
            db.SysSessionHists.Add(new SysSessionHist
            {
                OrgId = t.OrgId,
                SessionId = "AF-" + now.ToString("yyyyMMdd.HHmmss.ffffff"),
                RootSvCode = "WSHTC",
                RootUserCode = Actor(principal),
                ServiceCode = "WSHTC",
                UserCode = Actor(principal),
                FunctionName = "FrmAutoFill",
                LanguageCode = "vi",
                DateTimeLogin = now,
                InfoInternal = $"Mode={dm}|Field={field}|Rows={rowKeys.Count}",
                CreatedDateTime = now,
                CreatedBy = Actor(principal),
                LogLUDateTime = now,
                LogLUBy = Actor(principal)
            });
            await db.SaveChangesAsync();

            var applied = rowKeys.Select((rk, idx) => new { stt = idx + 1, rowKey = rk, targetField = field, appliedValue = normalizedVal }).ToList();
            return Results.Ok(new { dataMode = dm, targetField = field, appliedValue = normalizedVal, count = applied.Count, items = applied });
        }).RequireAuthorization();

        // =====================================================================
        // 10. TERP.HTCGPS.Website/Controllers/AccountController.cs — Cổng tài khoản HTCGPS Website
        // Nguồn: TERP.HTCGPS.Website/Controllers/AccountController.cs:34-150
        //        Error.HTC.cs (CommonAppData_SysUser* / CommonSignIn_InvalidPassword / CommonChangeUserPassword*)
        // =====================================================================
        app.MapGet("/api/ops/w8/gps-account/me", async (
            AppDbContext db, ITenantContext t, string? userCode, ClaimsPrincipal principal) =>
        {
            var uc = string.IsNullOrWhiteSpace(userCode) ? Actor(principal) : userCode.Trim();
            var u = await db.SysUsers.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.UserCode.ToLower() == uc.ToLower());
            if (u is null)
                return Results.NotFound(new { error = "CommonAppData_SysUserNotFound", userCode = uc });

            var sessions = await db.SysSessionHists
                .Where(s => s.OrgId == t.OrgId && s.ServiceCode == "HTCGPS" && s.UserCode != null && s.UserCode.ToLower() == u.UserCode.ToLower())
                .OrderByDescending(s => s.Id)
                .Take(20)
                .Select(s => new { s.SessionId, s.FunctionName, s.DateTimeLogin, s.InfoInternal })
                .ToListAsync();

            return Results.Ok(new
            {
                u.Id,
                u.UserCode,
                u.UserName,
                u.PartnerCode,
                u.DealerCode,
                u.FlagActive,
                hasPassword = !string.IsNullOrWhiteSpace(u.UserPasswordHash),
                sessions
            });
        }).RequireAuthorization();

        app.MapPost("/api/ops/w8/gps-account/register", async (
            W8GpsRegisterDto dto, AppDbContext db, ITenantContext t) =>
        {
            var uc = (dto.UserName ?? "").Trim();
            var pwd = (dto.Password ?? "").Trim();
            var cf = (dto.ConfirmPassword ?? "").Trim();
            if (uc.Length == 0)
                return Results.BadRequest(new { error = "CommonAppData_SysUserNotFound", message = "Tên tài khoản không được trống!" });
            if (pwd.Length < 6)
                return Results.BadRequest(new { error = "CommonChangeUserPassword", message = "Mật khẩu phải có ít nhất 6 ký tự!" });
            if (pwd != cf)
                return Results.BadRequest(new { error = "CommonChangeUserPassword", message = "Xác nhận mật khẩu không khớp!" });

            var exists = await db.SysUsers.AnyAsync(x => x.OrgId == t.OrgId && x.UserCode.ToLower() == uc.ToLower());
            if (exists)
                return Results.BadRequest(new { error = "CommonAppData_SysUserFound", userCode = uc, message = "Tài khoản đã tồn tại!" });

            await using var tx = await db.Database.BeginTransactionAsync();
            try
            {
                var now = DateTime.Now;
                var user = new SysUser
                {
                    OrgId = t.OrgId,
                    UserCode = uc,
                    UserName = string.IsNullOrWhiteSpace(dto.FullName) ? uc : dto.FullName.Trim(),
                    UserPasswordHash = Sha256Hex(pwd),
                    PartnerCode = "HTCGPS",
                    DealerCode = string.IsNullOrWhiteSpace(dto.DealerCode) ? "HTC" : dto.DealerCode.Trim().ToUpperInvariant(),
                    FlagSysAdmin = "0",
                    FlagSysViewer = "0",
                    FlagActive = "1"
                };
                db.SysUsers.Add(user);

                var sessionId = "GPS-REG-" + now.ToString("yyyyMMdd.HHmmss.ffffff");
                db.SysSessionHists.Add(new SysSessionHist
                {
                    OrgId = t.OrgId,
                    SessionId = sessionId,
                    RootSvCode = "HTCGPS",
                    RootUserCode = user.UserCode,
                    ServiceCode = "HTCGPS",
                    UserCode = user.UserCode,
                    FunctionName = "Register",
                    LanguageCode = "vi",
                    DateTimeLogin = now,
                    InfoInternal = $"Email={dto.Email?.Trim() ?? ""}",
                    CreatedDateTime = now,
                    CreatedBy = user.UserCode,
                    LogLUDateTime = now,
                    LogLUBy = user.UserCode
                });
                await db.SaveChangesAsync();
                await tx.CommitAsync();
                return Results.Ok(new { userCode = user.UserCode, userName = user.UserName, partnerCode = user.PartnerCode, sessionId, message = "Đăng ký tài khoản HTCGPS thành công!" });
            }
            catch
            {
                await tx.RollbackAsync();
                db.ChangeTracker.Clear();
                throw;
            }
        }).RequireAuthorization();

        app.MapPost("/api/ops/w8/gps-account/login", async (
            W8GpsLoginDto dto, AppDbContext db, ITenantContext t) =>
        {
            var uc = (dto.UserName ?? "").Trim();
            var pwd = dto.Password ?? "";
            if (uc.Length == 0)
                return Results.BadRequest(new { error = "CommonAppData_SysUserNotFound", message = "Tên đăng nhập không được trống!" });

            var u = await db.SysUsers.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.UserCode.ToLower() == uc.ToLower());
            if (u is null)
                return Results.BadRequest(new { error = "CommonAppData_SysUserNotFound", userCode = uc });
            if (!string.Equals(u.FlagActive, "1", StringComparison.Ordinal))
                return Results.BadRequest(new { error = "CommonAppData_SysUserClosed", userCode = u.UserCode });
            if (!VerifyPasswordHash(u.UserPasswordHash, pwd))
                return Results.BadRequest(new { error = "CommonSignIn_InvalidPassword", userCode = u.UserCode });

            var now = DateTime.Now;
            var sessionId = "GPS-LOGON-" + now.ToString("yyyyMMdd.HHmmss.ffffff");
            db.SysSessionHists.Add(new SysSessionHist
            {
                OrgId = t.OrgId,
                SessionId = sessionId,
                RootSvCode = "HTCGPS",
                RootUserCode = u.UserCode,
                ServiceCode = "HTCGPS",
                UserCode = u.UserCode,
                FunctionName = "LogOn",
                LanguageCode = "vi",
                DateTimeLogin = now,
                InfoInternal = $"RememberMe={(dto.RememberMe == true ? "1" : "0")}",
                CreatedDateTime = now,
                CreatedBy = u.UserCode,
                LogLUDateTime = now,
                LogLUBy = u.UserCode
            });
            await db.SaveChangesAsync();
            return Results.Ok(new { sessionId, userCode = u.UserCode, userName = u.UserName, partnerCode = u.PartnerCode, rememberMe = dto.RememberMe == true, loginTime = now });
        }).RequireAuthorization();

        app.MapPost("/api/ops/w8/gps-account/change-password", async (
            W8GpsChangePasswordDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal principal) =>
        {
            var uc = string.IsNullOrWhiteSpace(dto.UserName) ? Actor(principal) : dto.UserName.Trim();
            var oldPwd = (dto.OldPassword ?? "").Trim();
            var newPwd = (dto.NewPassword ?? "").Trim();
            var cf = (dto.ConfirmPassword ?? "").Trim();

            if (oldPwd.Length == 0)
                return Results.BadRequest(new { error = "CommonChangeUserPassword_InvalidPasswordOld", message = "Mật khẩu cũ không được trống!" });
            if (newPwd.Length < 6)
                return Results.BadRequest(new { error = "CommonChangeUserPassword", message = "Mật khẩu mới tối thiểu 6 ký tự!" });
            if (newPwd != cf)
                return Results.BadRequest(new { error = "CommonChangeUserPassword", message = "Mật khẩu xác nhận không khớp!" });

            var u = await db.SysUsers.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.UserCode.ToLower() == uc.ToLower());
            if (u is null)
                return Results.BadRequest(new { error = "CommonAppData_SysUserNotFound", userCode = uc });
            if (!VerifyPasswordHash(u.UserPasswordHash, oldPwd))
                return Results.BadRequest(new { error = "CommonChangeUserPassword_InvalidPasswordOld", userCode = u.UserCode });

            await using var tx = await db.Database.BeginTransactionAsync();
            try
            {
                var now = DateTime.Now;
                u.UserPasswordHash = Sha256Hex(newPwd);
                db.SysSessionHists.Add(new SysSessionHist
                {
                    OrgId = t.OrgId,
                    SessionId = "GPS-PWD-" + now.ToString("yyyyMMdd.HHmmss.ffffff"),
                    RootSvCode = "HTCGPS",
                    RootUserCode = u.UserCode,
                    ServiceCode = "HTCGPS",
                    UserCode = u.UserCode,
                    FunctionName = "ChangePassword",
                    LanguageCode = "vi",
                    DateTimeLogin = now,
                    InfoInternal = $"ChangedBy={Actor(principal)}",
                    CreatedDateTime = now,
                    CreatedBy = Actor(principal),
                    LogLUDateTime = now,
                    LogLUBy = Actor(principal)
                });
                await db.SaveChangesAsync();
                await tx.CommitAsync();
                return Results.Ok(new { userCode = u.UserCode, changed = true, message = "Đổi mật khẩu HTCGPS thành công!" });
            }
            catch
            {
                await tx.RollbackAsync();
                db.ChangeTracker.Clear();
                throw;
            }
        }).RequireAuthorization();

        // =====================================================================
        // 11. FrmSearchVin.cs — Tìm VIN tổng quát dùng chung (Car_VIN_Get)
        // Nguồn: TERP.HTCClient/Views/Common/FrmSearchVin.cs:86-225
        // =====================================================================
        app.MapGet("/api/ops/w8/search-vin", async (
            AppDbContext db, ITenantContext t,
            string? vin, string? modelCode, string? specCode, string? colorCode,
            string? plNo, string? storageCode, string? flagActive, string? q,
            int? page, int? pageSize) =>
        {
            var query = db.CarVinMasters.Where(c => c.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(vin))
            {
                var pat = EscapeLikePattern(vin);
                query = query.Where(c => EF.Functions.Like(c.VIN, pat, "\\"));
            }
            if (!string.IsNullOrWhiteSpace(modelCode))
            {
                var mc = modelCode.Trim().ToUpperInvariant();
                query = query.Where(c => c.ModelCode != null && c.ModelCode.ToUpper() == mc);
            }
            if (!string.IsNullOrWhiteSpace(specCode))
            {
                var sp = specCode.Trim().ToUpperInvariant();
                query = query.Where(c => (c.SpecCode != null && c.SpecCode.ToUpper() == sp) || (c.ActualSpec != null && c.ActualSpec.ToUpper() == sp));
            }
            if (!string.IsNullOrWhiteSpace(colorCode))
            {
                var cc = colorCode.Trim().ToUpperInvariant();
                query = query.Where(c => c.ColorCode != null && c.ColorCode.ToUpper() == cc);
            }
            if (!string.IsNullOrWhiteSpace(plNo))
            {
                var pat = EscapeLikePattern(plNo);
                query = query.Where(c => c.PackingListNo != null && EF.Functions.Like(c.PackingListNo, pat, "\\"));
            }
            if (!string.IsNullOrWhiteSpace(storageCode))
            {
                var st = storageCode.Trim().ToUpperInvariant();
                query = query.Where(c => c.StorageCodeCurrent != null && c.StorageCodeCurrent.ToUpper() == st);
            }
            if (!string.IsNullOrWhiteSpace(flagActive))
            {
                var fl = flagActive.Trim();
                query = query.Where(c => c.FlagActive == fl);
            }
            if (!string.IsNullOrWhiteSpace(q))
            {
                var pat = EscapeLikePattern(q);
                query = query.Where(c =>
                    EF.Functions.Like(c.VIN, pat, "\\")
                    || (c.EngineNo != null && EF.Functions.Like(c.EngineNo, pat, "\\"))
                    || (c.SerialNo != null && EF.Functions.Like(c.SerialNo, pat, "\\"))
                    || (c.PackingListNo != null && EF.Functions.Like(c.PackingListNo, pat, "\\")));
            }

            var p = Math.Max(1, page ?? 1);
            var ps = Math.Clamp(pageSize ?? 50, 1, 500);
            var total = await query.CountAsync();
            var rows = await query.OrderBy(c => c.VIN).Skip((p - 1) * ps).Take(ps).AsNoTracking().ToListAsync();

            var models = (await db.CarModelStds.Where(m => m.OrgId == t.OrgId).Select(m => new { m.ModelCode, m.ModelName }).ToListAsync())
                .GroupBy(m => m.ModelCode, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First().ModelName, StringComparer.OrdinalIgnoreCase);
            var specs = (await db.CarSpecs.Where(s => s.OrgId == t.OrgId).Select(s => new { s.SpecCode, s.SpecDesc }).ToListAsync())
                .GroupBy(s => s.SpecCode, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First().SpecDesc, StringComparer.OrdinalIgnoreCase);
            var colors = (await db.MstCarColors.Where(c => c.OrgId == t.OrgId).Select(c => new { c.ModelCode, c.ColorCode, c.ColorExtNameVN, c.ColorIntNameVN }).ToListAsync())
                .GroupBy(c => $"{c.ModelCode}|{c.ColorCode}", StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

            var items = rows.Select((c, idx) =>
            {
                models.TryGetValue(c.ModelCode ?? "", out var modelName);
                specs.TryGetValue(c.SpecCode ?? "", out var specDesc);
                specs.TryGetValue(c.ActualSpec ?? "", out var actualSpecDesc);
                colors.TryGetValue($"{c.ModelCode}|{c.ColorCode}", out var co);
                var colorNameVn = co is null ? null : $"{co.ColorExtNameVN ?? co.ColorCode}/{co.ColorIntNameVN ?? ""}".TrimEnd('/');
                return new
                {
                    stt = (p - 1) * ps + idx + 1,
                    c.VIN,
                    c.ModelCode,
                    modelName,
                    c.SpecCode,
                    specDesc,
                    c.ActualSpec,
                    actualSpecDesc,
                    c.EngineNo,
                    c.SerialNo,
                    c.ColorCode,
                    colorNameVn,
                    storageCodeCurrent = c.StorageCodeCurrent ?? c.StorageCodeInit,
                    c.PackingListNo,
                    c.DealerCode,
                    c.FlagActive
                };
            }).ToList();

            return Results.Ok(new { total, page = p, pageSize = ps, count = items.Count, items });
        }).RequireAuthorization();

        app.MapPost("/api/ops/w8/search-vin/export-selection", async (
            W8SearchVinSelectionDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal principal) =>
        {
            var vins = (dto.Vins ?? new()).Select(v => (v ?? "").Trim().ToUpperInvariant()).Where(v => v.Length > 0).Distinct().ToList();
            if (vins.Count == 0)
                return Results.BadRequest(new { error = "Car_VIN_Get", message = "Chưa chọn VIN nào!" });

            var found = await db.CarVinMasters
                .Where(c => c.OrgId == t.OrgId && vins.Contains(c.VIN.ToUpper()))
                .Select(c => new { c.VIN, c.ModelCode, c.SpecCode, c.ActualSpec, c.ColorCode, c.EngineNo, c.StorageCodeCurrent })
                .ToListAsync();
            if (found.Count == 0)
                return Results.BadRequest(new { error = "Car_VIN_Get", message = "Không tìm thấy VIN hợp lệ trong hệ thống!" });

            var now = DateTime.Now;
            db.SysSessionHists.Add(new SysSessionHist
            {
                OrgId = t.OrgId,
                SessionId = "VIN-" + now.ToString("yyyyMMdd.HHmmss.ffffff"),
                RootSvCode = "WSHTC",
                RootUserCode = Actor(principal),
                ServiceCode = "WSHTC",
                UserCode = Actor(principal),
                FunctionName = "FrmSearchVin",
                LanguageCode = "vi",
                DateTimeLogin = now,
                InfoInternal = $"SelectedVins={found.Count}",
                CreatedDateTime = now,
                CreatedBy = Actor(principal),
                LogLUDateTime = now,
                LogLUBy = Actor(principal)
            });
            await db.SaveChangesAsync();
            return Results.Ok(new { count = found.Count, items = found });
        }).RequireAuthorization();

        // =====================================================================
        // 12. FrmSearchVinForInsuranceReq.cs — Tìm VIN cho Đề nghị Bảo hiểm
        // Nguồn: TERP.HTCClient/Views/Common/FrmSearchVinForInsuranceReq.cs:48-210
        //        Error.HTC.WH.cs (Car_VIN_Get_ForInsranceReq)
        // =====================================================================
        app.MapGet("/api/ops/w8/search-vin-insreq", async (
            AppDbContext db, ITenantContext t,
            string? vin, string? modelCode, string? specCode, string? refOrdType, string? refOrdNo,
            int? page, int? pageSize) =>
        {
            var carsQ = db.CarVinMasters.Where(c => c.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(vin))
            {
                var pat = EscapeLikePattern(vin);
                carsQ = carsQ.Where(c => EF.Functions.Like(c.VIN, pat, "\\"));
            }
            if (!string.IsNullOrWhiteSpace(modelCode))
            {
                var mc = modelCode.Trim().ToUpperInvariant();
                carsQ = carsQ.Where(c => c.ModelCode != null && c.ModelCode.ToUpper() == mc);
            }
            if (!string.IsNullOrWhiteSpace(specCode))
            {
                var sp = specCode.Trim().ToUpperInvariant();
                carsQ = carsQ.Where(c => (c.SpecCode != null && c.SpecCode.ToUpper() == sp) || (c.ActualSpec != null && c.ActualSpec.ToUpper() == sp));
            }

            var cars = await carsQ.AsNoTracking().ToListAsync();
            var carByVin = cars.GroupBy(c => c.VIN, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
            var vinSet = carByVin.Keys.ToHashSet(StringComparer.OrdinalIgnoreCase);

            var wantType = (refOrdType ?? "").Trim().ToUpperInvariant();
            if (wantType.Length > 0 && wantType != "CARTRANSPORT" && wantType != "CARRETRIEVE" && wantType != "STORAGEREARRANGE" && wantType != "STORAGEREARRCB")
                return Results.BadRequest(new { error = "Car_VIN_Get_ForInsranceReq", refOrdType = wantType, message = "Loại lệnh chỉ nhận CARTRANSPORT / CARRETRIEVE / STORAGEREARRANGE / STORAGEREARRCB!" });

            var ordNoFilter = (refOrdNo ?? "").Trim().ToUpperInvariant();
            bool MatchNo(string? no) => ordNoFilter.Length == 0 || (no ?? "").Contains(ordNoFilter, StringComparison.OrdinalIgnoreCase);

            var rows = new List<(string Vin, string RefOrdType, string RefOrdNo, string DtlStatus, DateTime? ExpectedStartDate)>();
            if (wantType.Length == 0 || wantType == "CARTRANSPORT")
            {
                var q1 = await (from d in db.DeliveryOrderCars.Where(x => x.OrgId == t.OrgId && x.ConfirmStatus != "R" && x.ConfirmStatus != "C")
                                join h in db.DeliveryOrders.Where(x => x.OrgId == t.OrgId && x.Status != "R" && x.Status != "C") on d.DoId equals h.Id
                                select new { d.Vin, h.DoNo, d.ConfirmStatus, d.DeliveryExpectDate }).ToListAsync();
                rows.AddRange(q1.Where(x => vinSet.Contains(x.Vin) && MatchNo(x.DoNo))
                    .Select(x => (x.Vin, "CARTRANSPORT", x.DoNo, x.ConfirmStatus, x.DeliveryExpectDate)));
            }
            if (wantType.Length == 0 || wantType == "CARRETRIEVE")
            {
                var q2 = await db.CarRetrieves.Where(x => x.OrgId == t.OrgId && x.RetrieveDtlStatus != "R" && x.RetrieveDtlStatus != "C" && x.RetrieveStatus != "R" && x.RetrieveStatus != "C")
                    .Select(x => new { x.Vin, x.RetrieveOrderNo, x.RetrieveDtlStatus, x.ExpectedStartDate }).ToListAsync();
                rows.AddRange(q2.Where(x => vinSet.Contains(x.Vin) && !string.IsNullOrWhiteSpace(x.RetrieveOrderNo) && MatchNo(x.RetrieveOrderNo))
                    .Select(x => (x.Vin, "CARRETRIEVE", x.RetrieveOrderNo!, x.RetrieveDtlStatus, x.ExpectedStartDate)));
            }
            if (wantType.Length == 0 || wantType == "STORAGEREARRANGE")
            {
                var q3 = await (from d in db.StorageRearrangeDetails.Where(x => x.OrgId == t.OrgId && x.RearrangeDtlStatus != "R" && x.RearrangeDtlStatus != "C")
                                join h in db.StorageRearranges.Where(x => x.OrgId == t.OrgId && x.Status != "R" && x.Status != "C") on d.StorageRearrangeId equals h.Id
                                select new { d.VIN, h.SCNo, d.RearrangeDtlStatus, d.ExpectedStartDate }).ToListAsync();
                rows.AddRange(q3.Where(x => vinSet.Contains(x.VIN) && MatchNo(x.SCNo))
                    .Select(x => (x.VIN, "STORAGEREARRANGE", x.SCNo, x.RearrangeDtlStatus, x.ExpectedStartDate)));
            }
            if (wantType.Length == 0 || wantType == "STORAGEREARRCB")
            {
                var q4 = await (from d in db.StoRearCBDtls.Where(x => x.OrgId == t.OrgId && x.RearCBDtlStatus != "R" && x.RearCBDtlStatus != "C")
                                join h in db.StoRearCBs.Where(x => x.OrgId == t.OrgId && x.RearCBStatus != "R" && x.RearCBStatus != "C") on d.StoRearCBId equals h.Id
                                select new { d.VIN, h.StoRearCBNo, d.RearCBDtlStatus, d.ExpectedStartDate }).ToListAsync();
                rows.AddRange(q4.Where(x => vinSet.Contains(x.VIN) && MatchNo(x.StoRearCBNo))
                    .Select(x => (x.VIN, "STORAGEREARRCB", x.StoRearCBNo, x.RearCBDtlStatus, x.ExpectedStartDate)));
            }

            var specs = (await db.CarSpecs.Where(s => s.OrgId == t.OrgId).Select(s => new { s.SpecCode, s.SpecDesc }).ToListAsync())
                .GroupBy(s => s.SpecCode, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First().SpecDesc, StringComparer.OrdinalIgnoreCase);

            var p = Math.Max(1, page ?? 1);
            var ps = Math.Clamp(pageSize ?? 50, 1, 500);
            var ordered = rows.OrderBy(r => r.Vin, StringComparer.Ordinal).ThenBy(r => r.RefOrdNo, StringComparer.Ordinal).ToList();
            var total = ordered.Count;
            var items = ordered.Skip((p - 1) * ps).Take(ps).Select((r, idx) =>
            {
                carByVin.TryGetValue(r.Vin, out var c);
                specs.TryGetValue(c?.ActualSpec ?? c?.SpecCode ?? "", out var specDesc);
                return new
                {
                    stt = (p - 1) * ps + idx + 1,
                    vin = r.Vin,
                    modelCode = c?.ModelCode,
                    actualSpec = c?.ActualSpec ?? c?.SpecCode,
                    actualSpecDesc = specDesc,
                    colorCode = c?.ColorCode,
                    refOrdType = r.RefOrdType,
                    refOrdNo = r.RefOrdNo,
                    dtlStatus = r.DtlStatus,
                    expectedStartDate = r.ExpectedStartDate
                };
            }).ToList();

            return Results.Ok(new
            {
                total,
                page = p,
                pageSize = ps,
                count = items.Count,
                refOrdTypes = new[] { "CARTRANSPORT", "CARRETRIEVE", "STORAGEREARRANGE", "STORAGEREARRCB" },
                items
            });
        }).RequireAuthorization();

        return app;
    }

    private static Dictionary<string, string> ParseJsonDict(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return new(StringComparer.OrdinalIgnoreCase);
        try
        {
            return JsonSerializer.Deserialize<Dictionary<string, string>>(json) ?? new(StringComparer.OrdinalIgnoreCase);
        }
        catch
        {
            return new(StringComparer.OrdinalIgnoreCase);
        }
    }
}

public sealed record W8PortalPrefDto(string? UserCode, string? LayoutStyle, bool? UseTabMdi, string? DefaultScopeCode);
public sealed record W8ServiceLoginDto(string? UserCode, string? Password, string? DealerCode);
public sealed record W8ServiceChangePasswordDto(string? UserCode, string? OldPassword, string? NewPassword, string? ConfirmPassword, string? Phone = null, string? Email = null);
public sealed record W8ServiceContactPatchDto(string? UserCode, string? Phone, string? Email);
public sealed record W8WsUrlTestDto(string? Url);
public sealed record W8WsUrlSaveDto(string? ConfigKey, string? Url, string? Description);
public sealed record W8WsUrlPatchDto(string? Url, string? Description);
public sealed record W8SearchModelPresetDto(string? PresetName, List<string>? ModelCodes, string? Description = null);
public sealed record W8SearchModelPresetPatchDto(List<string>? ModelCodes, string? Description);
public sealed record W8AutoFillPresetDto(string? Code, int? DataMode, string? Value, string? TargetField, string? Description = null);
public sealed record W8AutoFillPresetPatchDto(int? DataMode, string? Value, string? TargetField, string? Description);
public sealed record W8AutoFillApplyDto(int? DataMode, string? Value, string? TargetField, List<string>? RowKeys);
public sealed record W8GpsRegisterDto(string? UserName, string? Password, string? ConfirmPassword, string? Email = null, string? FullName = null, string? DealerCode = null);
public sealed record W8GpsLoginDto(string? UserName, string? Password, bool? RememberMe = false);
public sealed record W8GpsChangePasswordDto(string? UserName, string? OldPassword, string? NewPassword, string? ConfirmPassword);
public sealed record W8SearchVinSelectionDto(List<string>? Vins);

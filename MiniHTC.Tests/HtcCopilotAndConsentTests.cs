using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Encodings.Web;
using System.Text.Json;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using MiniHTC.Data;
using MiniHTC.Endpoints;
using MiniHTC.Models;
using MiniHTC.Services;
using VinaCore.Core.Consent;
using VinaCore.Core.Copilot;
using Xunit;

namespace MiniHTC.Tests;

public sealed class HtcCopilotAndConsentTests
{
    static HtcCopilotAndConsentTests()
    {
        HtcLowMemPdfWriter.EnsureFontResolver();
    }

    private sealed class RoleHeaderAuthHandler(
        IOptionsMonitor<AuthenticationSchemeOptions> options,
        ILoggerFactory logger,
        UrlEncoder encoder)
        : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        public const string SchemeName = "HtcRoleTest";
        public const string RolesHeader = "X-Test-Roles";
        public const string UserIdHeader = "X-Test-UserId";

        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            if (!Request.Headers.TryGetValue(RolesHeader, out var rawRoles) || string.IsNullOrWhiteSpace(rawRoles))
                return Task.FromResult(AuthenticateResult.NoResult());

            var roles = rawRoles.ToString().Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            var uid = Request.Headers.TryGetValue(UserIdHeader, out var rawUid) && !string.IsNullOrWhiteSpace(rawUid)
                ? rawUid.ToString().Trim()
                : $"user-{string.Join("-", roles).ToLowerInvariant()}";

            var claims = new List<Claim>
            {
                new("sub", uid),
                new("name", $"HTC {string.Join("/", roles)}"),
                new("email", $"{uid}@minihtc.local")
            };
            foreach (var r in roles)
                claims.Add(new Claim("role", r));

            var identity = new ClaimsIdentity(claims, SchemeName, "name", "role");
            return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), SchemeName)));
        }
    }

    private sealed class HtcCopilotTestHost : IAsyncDisposable
    {
        private readonly string _dbPath;
        public WebApplication App { get; }
        public HttpClient BaseClient { get; }

        private HtcCopilotTestHost(string dbPath, WebApplication app, HttpClient baseClient)
        {
            _dbPath = dbPath;
            App = app;
            BaseClient = baseClient;
        }

        public HttpClient CreateRoleClient(string roles, string? userId = null)
        {
            var client = new HttpClient { BaseAddress = BaseClient.BaseAddress };
            client.DefaultRequestHeaders.Add(RoleHeaderAuthHandler.RolesHeader, roles);
            if (!string.IsNullOrWhiteSpace(userId))
                client.DefaultRequestHeaders.Add(RoleHeaderAuthHandler.UserIdHeader, userId);
            return client;
        }

        public static async Task<HtcCopilotTestHost> CreateAsync()
        {
            var dbPath = Path.Combine(Path.GetTempPath(), $"minihtc_plat_{Guid.NewGuid():N}.db");
            var connStr = $"Data Source={dbPath}";

            var builder = WebApplication.CreateBuilder(["--environment=Testing"]);
            builder.WebHost.UseUrls("http://127.0.0.1:0");
            builder.Services.AddDbContext<AppDbContext>(o => o.UseSqlite(connStr));
            builder.Services.AddScoped<ITenantContext, TenantContext>();
            builder.Services.AddAuthentication(RoleHeaderAuthHandler.SchemeName)
                .AddScheme<AuthenticationSchemeOptions, RoleHeaderAuthHandler>(RoleHeaderAuthHandler.SchemeName, _ => { });
            builder.Services.AddAuthorization();
            builder.Services.AddHtcErpPlatform(connStr);

            var app = builder.Build();
            app.UseAuthentication();
            app.UseAuthorization();

            using (var scope = app.Services.CreateScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
                await db.Database.EnsureCreatedAsync();
                SeedTestErpData(db);
            }

            app.MapVinaConsentEndpoints();
            app.MapVinaCopilotEndpoints("/api/v1/copilot", HtcCopilotActorResolver.Resolve);
            app.MapExportEndpoints();

            await app.StartAsync();
            var baseUri = new Uri(app.Urls.First());
            return new HtcCopilotTestHost(dbPath, app, new HttpClient { BaseAddress = baseUri });
        }

        private static void SeedTestErpData(AppDbContext db)
        {
            var orgId = TenantContext.DefaultOrgId;
            var now = DateTime.Now;

            db.Orgs.Add(new Org { Id = orgId, Name = "HTC Test Org", ApiKey = "demo-htc" });
            db.Dealers.Add(new Dealer { OrgId = orgId, DealerCode = "DL-HN01", DealerName = "Hyundai Đông Đô", Status = "1" });

            var soPending = new SalesOrder
            {
                OrgId = orgId,
                SoCode = "SO-TEST-P",
                DealerCode = "DL-HN01",
                OrderType = "Plan",
                PayType = "BAOLANH",
                Status = "P",
                CreatedAt = now.AddDays(-2)
            };
            var soA1 = new SalesOrder
            {
                OrgId = orgId,
                SoCode = "SO-TEST-A1",
                DealerCode = "DL-HN01",
                OrderType = "Plan",
                PayType = "VONDAILY",
                Status = "A1",
                Approved1At = now.AddDays(-1),
                ApprovedBy1 = "exec-1",
                CreatedAt = now.AddDays(-3)
            };
            db.SalesOrders.AddRange(soPending, soA1);
            db.SaveChanges();

            db.SalesOrderLines.AddRange(
                new SalesOrderLine
                {
                    OrgId = orgId,
                    SalesOrderId = soPending.Id,
                    ModelCode = "TUCSON",
                    SpecCode = "TUCSON-2.0-DB",
                    ColorCode = "PW6",
                    YearProduction = "2026",
                    RequestedQuantity = 3,
                    UnitPrice = 850_000_000m,
                    UnitPriceInit = 850_000_000m
                },
                new SalesOrderLine
                {
                    OrgId = orgId,
                    SalesOrderId = soA1.Id,
                    ModelCode = "ACCENT",
                    SpecCode = "ACC-AT",
                    ColorCode = "NKA",
                    YearProduction = "2026",
                    RequestedQuantity = 2,
                    ApprovedQuantity = 2,
                    UnitPrice = 520_000_000m,
                    UnitPriceInit = 520_000_000m
                });

            db.DealerContracts.Add(new DealerContract
            {
                OrgId = orgId,
                DealerContractNo = "DC-TEST-001",
                DealerCode = "DL-HN01",
                TotalAmount = 850_000_000m,
                Status = "A",
                ContractDate = now.AddDays(-2)
            });

            db.CarVinMasters.AddRange(
                new CarVinMaster { OrgId = orgId, VIN = "RLHHTCTEST000001", CarId = "CAR-T-1", ModelCode = "TUCSON", FlagActive = "1", VINFreeStatus = "1" },
                new CarVinMaster { OrgId = orgId, VIN = "RLHHTCTEST000002", CarId = "CAR-T-2", ModelCode = "ACCENT", FlagActive = "1", VINFreeStatus = "0", MappedVin = "SO-TEST-A1" });

            var grtP = new BankGuarantee
            {
                OrgId = orgId,
                GuaranteeNo = "BL-TEST-P",
                BankGuaranteeNo = "MBB/BL-TEST-P",
                DealerCode = "DL-HN01",
                BankCode = "MBB",
                BankCodeMonitor = "MBB",
                Term = 45,
                TermActual = 0,
                TotalAmount = 1_500_000_000m,
                Status = "P",
                FlagSettled = "0",
                DateOpen = now.AddDays(-5),
                DateExpired = now.AddDays(40)
            };
            var grtA = new BankGuarantee
            {
                OrgId = orgId,
                GuaranteeNo = "BL-TEST-A",
                BankGuaranteeNo = "VCB/BL-TEST-A",
                DealerCode = "DL-HN01",
                BankCode = "VCB",
                BankCodeMonitor = "VCB",
                Term = 60,
                TermActual = 60,
                TermWarning = 57,
                TotalAmount = 2_000_000_000m,
                Status = "A",
                FlagSettled = "0",
                DateOpen = now.AddDays(-10),
                DateExpired = now.AddDays(20)
            };
            db.BankGuarantees.AddRange(grtP, grtA);
            db.SaveChanges();

            db.BankGuaranteeDtls.Add(new BankGuaranteeDtl
            {
                OrgId = orgId,
                GuaranteeId = grtP.Id,
                VIN = "RLHHTCTEST000001",
                GrtValue = 1_500_000_000m,
                GrtValueOrg = 1_500_000_000m,
                GuaranteeDetailStatus = "P"
            });

            var ro = new RepairOrder
            {
                OrgId = orgId,
                RONo = "RO-TEST-100",
                DealerCode = "DL-HN01",
                LicensePlate = "30K-999.88",
                CusName = "Trần Văn Bình",
                Status = "INGA"
            };
            db.RepairOrders.Add(ro);
            db.SaveChanges();

            db.RoServiceItems.Add(new RoServiceItem { OrgId = orgId, RoId = ro.Id, SerCode = "BD10K", SerName = "Bảo dưỡng", Amount = 1_100_000m, Price = 1_100_000m });
            db.RoPartItems.Add(new RoPartItem { OrgId = orgId, RoId = ro.Id, PartCode = "OIL-01", PartName = "Dầu máy", NeedQty = 4m, UnitPrice = 200_000m, Amount = 800_000m });

            db.WarrantyClaims.Add(new WarrantyClaimTC
            {
                OrgId = orgId,
                ClaimNo = "WC-TEST-001",
                Vin = "RLHHTCTEST000001",
                DealerCode = "DL-HN01",
                PartsCost = 500_000m,
                LaborCost = 300_000m,
                Status = "Submitted"
            });

            db.SaveChanges();
        }

        public async ValueTask DisposeAsync()
        {
            BaseClient.Dispose();
            await App.DisposeAsync();
            SqliteConnection.ClearAllPools();
            if (File.Exists(_dbPath))
            {
                try { File.Delete(_dbPath); } catch { }
            }
        }
    }

    [Fact]
    public async Task ConsentEndpoints_ShouldEnforceTier1_PersistExportAndRevokeTier2()
    {
        await using var host = await HtcCopilotTestHost.CreateAsync();

        var policyRes = await host.BaseClient.GetAsync("/api/v1/consent/policy");
        Assert.Equal(HttpStatusCode.OK, policyRes.StatusCode);
        var policyText = await policyRes.Content.ReadAsStringAsync();
        Assert.Contains("2026.1", policyText);

        var badRes = await host.BaseClient.PostAsJsonAsync("/api/v1/consent/accept", new
        {
            userId = "htc-u1",
            email = "sales@vinacore.vn",
            fullName = "Nguyễn Văn Sales",
            role = "Sales",
            systemCode = "MiniHTC",
            consentProfileAndLogin = false,
            consentPreferencesAndAiHistory = true
        });
        Assert.Equal(HttpStatusCode.BadRequest, badRes.StatusCode);
        var badJson = await badRes.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("CONSENT_TIER1_REQUIRED", badJson.GetProperty("error").GetString());

        var okRes = await host.BaseClient.PostAsJsonAsync("/api/v1/consent/accept", new
        {
            userId = "htc-u1",
            email = "sales@vinacore.vn",
            fullName = "Nguyễn Văn Sales",
            phone = "0903123456",
            role = "Sales",
            systemCode = "MiniHTC",
            consentProfileAndLogin = true,
            consentPreferencesAndAiHistory = true
        });
        Assert.Equal(HttpStatusCode.OK, okRes.StatusCode);

        var meRes = await host.BaseClient.GetAsync("/api/v1/consent/me?userId=htc-u1");
        Assert.Equal(HttpStatusCode.OK, meRes.StatusCode);
        var meJson = await meRes.Content.ReadFromJsonAsync<JsonElement>();
        Assert.True(meJson.GetProperty("hasAcceptedTier1").GetBoolean());
        Assert.True(meJson.GetProperty("hasAcceptedTier2").GetBoolean());

        var exportRes = await host.BaseClient.GetAsync("/api/v1/consent/export?userId=htc-u1");
        Assert.Equal(HttpStatusCode.OK, exportRes.StatusCode);
        Assert.Contains("sales@vinacore.vn", await exportRes.Content.ReadAsStringAsync());

        var revokeRes = await host.BaseClient.PostAsJsonAsync("/api/v1/consent/revoke", new
        {
            userId = "htc-u1",
            revokeTier2Only = true
        });
        Assert.Equal(HttpStatusCode.OK, revokeRes.StatusCode);

        var afterRevoke = await host.BaseClient.GetFromJsonAsync<JsonElement>("/api/v1/consent/me?userId=htc-u1");
        Assert.True(afterRevoke.GetProperty("hasAcceptedTier1").GetBoolean());
        Assert.False(afterRevoke.GetProperty("hasAcceptedTier2").GetBoolean());
    }

    [Fact]
    public async Task HtcErpCopilot_MetaAndRbac_ShouldGateToolsAcross7RolesAndGuest()
    {
        await using var host = await HtcCopilotTestHost.CreateAsync();

        // Guest: only safe catalog lookup tools
        var guestMeta = await host.BaseClient.GetFromJsonAsync<JsonElement>("/api/v1/copilot/meta");
        Assert.Equal("HtcErpCopilot", guestMeta.GetProperty("persona").GetProperty("botName").GetString());
        var guestTools = guestMeta.GetProperty("allowedTools").EnumerateArray().Select(x => x.GetProperty("name").GetString()).ToList();
        Assert.Equal(2, guestTools.Count);
        Assert.Contains("lookup_error_code_493", guestTools);
        Assert.Contains("search_legacy_screens_and_xls_315", guestTools);

        var guestApprove = await host.BaseClient.PostAsJsonAsync("/api/v1/copilot/chat", new { message = "Duyệt đơn SO-TEST-P" });
        Assert.Equal(HttpStatusCode.Forbidden, guestApprove.StatusCode);
        var guestApproveJson = await guestApprove.Content.ReadFromJsonAsync<JsonElement>();
        Assert.True(guestApproveJson.GetProperty("blockedByRbac").GetBoolean());

        // Sales: allowed list_pending_approvals_so_guarantee + catalogs, blocked on approve & executive KPI
        using var salesClient = host.CreateRoleClient("Sales");
        var salesMeta = await salesClient.GetFromJsonAsync<JsonElement>("/api/v1/copilot/meta");
        var salesTools = salesMeta.GetProperty("allowedTools").EnumerateArray().Select(x => x.GetProperty("name").GetString()).ToList();
        Assert.Contains("list_pending_approvals_so_guarantee", salesTools);
        Assert.DoesNotContain("approve_so_or_guarantee_draft", salesTools);
        Assert.DoesNotContain("get_executive_kpi_summary", salesTools);

        var salesApprove = await salesClient.PostAsJsonAsync("/api/v1/copilot/chat", new { message = "Phê duyệt đơn SO-TEST-P" });
        Assert.Equal(HttpStatusCode.Forbidden, salesApprove.StatusCode);
        var salesKpi = await salesClient.PostAsJsonAsync("/api/v1/copilot/chat", new { message = "Tổng hợp chỉ số KPI điều hành" });
        Assert.Equal(HttpStatusCode.Forbidden, salesKpi.StatusCode);

        // Warehouse / ServiceAdvisor / Warranty: blocked on pending list, approve, KPI
        foreach (var role in new[] { "Warehouse", "ServiceAdvisor", "Warranty" })
        {
            using var rc = host.CreateRoleClient(role);
            var listAttempt = await rc.PostAsJsonAsync("/api/v1/copilot/chat", new { message = "Danh sách đơn SO và bảo lãnh đang chờ duyệt" });
            Assert.Equal(HttpStatusCode.Forbidden, listAttempt.StatusCode);
        }

        // Executive / Finance / Admin: all 5 tools allowed
        foreach (var role in new[] { "Executive", "Finance", "Admin" })
        {
            using var rc = host.CreateRoleClient(role);
            var meta = await rc.GetFromJsonAsync<JsonElement>("/api/v1/copilot/meta");
            var tools = meta.GetProperty("allowedTools").EnumerateArray().Select(x => x.GetProperty("name").GetString()).ToList();
            Assert.Equal(5, tools.Count);
        }
    }

    [Fact]
    public async Task HtcErpCopilot_ReadOnlyTools_ShouldQueryRealDbAndCatalogs()
    {
        await using var host = await HtcCopilotTestHost.CreateAsync();

        // 1. Executive KPI Summary
        using var execClient = host.CreateRoleClient("Executive");
        var kpiRes = await execClient.PostAsJsonAsync("/api/v1/copilot/chat", new { message = "Tổng hợp chỉ số KPI điều hành SO tồn kho VIN bảo lãnh RO" });
        Assert.Equal(HttpStatusCode.OK, kpiRes.StatusCode);
        var kpiJson = await kpiRes.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("get_executive_kpi_summary", kpiJson.GetProperty("toolExecuted").GetString());
        Assert.Equal(6, kpiJson.GetProperty("table").GetProperty("rows").GetArrayLength());
        Assert.Contains("/api/export/overview.xlsx", kpiJson.GetProperty("exportLinks").EnumerateArray().Select(l => l.GetProperty("url").GetString()));
        Assert.Contains("/api/export/overview.pdf", kpiJson.GetProperty("exportLinks").EnumerateArray().Select(l => l.GetProperty("url").GetString()));

        // 2. Lookup 493 error code
        using var advisorClient = host.CreateRoleClient("ServiceAdvisor");
        var errRes = await advisorClient.PostAsJsonAsync("/api/v1/copilot/chat", new { message = "Tra mã lỗi DMSSer_ROWarrantyReport_Approve_Check_InvalidPartPrice" });
        Assert.Equal(HttpStatusCode.OK, errRes.StatusCode);
        var errJson = await errRes.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("lookup_error_code_493", errJson.GetProperty("toolExecuted").GetString());
        Assert.Equal("DMSSer_ROWarrantyReport_Approve_Check_InvalidPartPrice", errJson.GetProperty("entityCode").GetString());

        // 3. Search 1,726 screens + 315 XLS/PDF reports
        using var whClient = host.CreateRoleClient("Warehouse");
        var catalog = host.App.Services.GetRequiredService<HtcScreenCatalogService>();
        Assert.True(catalog.All.Count >= 1724, $"Expected >= 1724 screens, got {catalog.All.Count}");

        var searchRes = await whClient.PostAsJsonAsync("/api/v1/copilot/chat", new { message = "Tìm màn hình hoặc mẫu Excel bảo lãnh" });
        Assert.Equal(HttpStatusCode.OK, searchRes.StatusCode);
        var searchJson = await searchRes.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("search_legacy_screens_and_xls_315", searchJson.GetProperty("toolExecuted").GetString());
        Assert.True(searchJson.GetProperty("table").GetProperty("rows").GetArrayLength() >= 2);
        var linkUrls = searchJson.GetProperty("exportLinks").EnumerateArray().Select(l => l.GetProperty("url").GetString() ?? "").ToList();
        Assert.Contains(linkUrls, u => u.StartsWith("/#/screen/"));
        Assert.Contains(linkUrls, u => u.StartsWith("/api/v1/legacy-xls/") && u.EndsWith(".xlsx"));
        Assert.Contains(linkUrls, u => u.StartsWith("/api/v1/legacy-xls/") && u.EndsWith(".pdf"));

        // 4. List pending approvals (SO & Guarantee)
        using var salesClient = host.CreateRoleClient("Sales");
        var pendingRes = await salesClient.PostAsJsonAsync("/api/v1/copilot/chat", new { message = "Danh sách đơn SO và bảo lãnh đang chờ duyệt" });
        Assert.Equal(HttpStatusCode.OK, pendingRes.StatusCode);
        var pendingJson = await pendingRes.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("list_pending_approvals_so_guarantee", pendingJson.GetProperty("toolExecuted").GetString());
        var rowsText = pendingJson.GetProperty("table").ToString();
        Assert.Contains("SO-TEST-P", rowsText);
        Assert.Contains("BL-TEST-P", rowsText);
    }

    [Fact]
    public async Task HtcErpCopilot_ApproveDraft_ShouldRequireConfirmCard_MutateDbAndWriteAudit()
    {
        await using var host = await HtcCopilotTestHost.CreateAsync();
        using var execClient = host.CreateRoleClient("Executive", "exec-01");
        using var salesClient = host.CreateRoleClient("Sales", "sales-01");
        using var adminClient = host.CreateRoleClient("Admin", "admin-01");

        // 1. Mutating request returns PendingAction without touching DB
        var draftRes = await execClient.PostAsJsonAsync("/api/v1/copilot/chat", new { message = "Duyệt đơn SO-TEST-P" });
        Assert.Equal(HttpStatusCode.OK, draftRes.StatusCode);
        var draftJson = await draftRes.Content.ReadFromJsonAsync<JsonElement>();
        var actionId = draftJson.GetProperty("pendingAction").GetProperty("actionId").GetString();
        Assert.False(string.IsNullOrWhiteSpace(actionId));
        Assert.Equal("Pending", draftJson.GetProperty("pendingAction").GetProperty("status").GetString());

        using (var scope = host.App.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var soBefore = await db.SalesOrders.AsNoTracking().SingleAsync(x => x.SoCode == "SO-TEST-P");
            Assert.Equal("P", soBefore.Status);
        }

        // 2. Owner mismatch cannot confirm someone else's action
        var wrongConfirm = await salesClient.PostAsync($"/api/v1/copilot/confirm/{actionId}", null);
        Assert.Equal(HttpStatusCode.Forbidden, wrongConfirm.StatusCode);

        // 3. Executive confirms -> DB updates SO-TEST-P from P -> A1
        var confirmRes = await execClient.PostAsync($"/api/v1/copilot/confirm/{actionId}", null);
        Assert.Equal(HttpStatusCode.OK, confirmRes.StatusCode);
        var confirmJson = await confirmRes.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("SO-TEST-P", confirmJson.GetProperty("entityCode").GetString());

        using (var scope = host.App.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var soAfter = await db.SalesOrders.AsNoTracking().SingleAsync(x => x.SoCode == "SO-TEST-P");
            Assert.Equal("A1", soAfter.Status);
        }

        // 4. Approve BankGuarantee BL-TEST-P -> Confirm -> P -> A (+ details A)
        var grtDraft = await execClient.PostAsJsonAsync("/api/v1/copilot/chat", new { message = "Phê duyệt bảo lãnh BL-TEST-P" });
        Assert.Equal(HttpStatusCode.OK, grtDraft.StatusCode);
        var grtActionId = (await grtDraft.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("pendingAction").GetProperty("actionId").GetString();
        var grtConfirm = await execClient.PostAsync($"/api/v1/copilot/confirm/{grtActionId}", null);
        Assert.Equal(HttpStatusCode.OK, grtConfirm.StatusCode);

        using (var scope = host.App.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var grtAfter = await db.BankGuarantees.AsNoTracking().SingleAsync(x => x.GuaranteeNo == "BL-TEST-P");
            Assert.Equal("A", grtAfter.Status);
            Assert.Equal(42, grtAfter.TermWarning);
            var dtl = await db.BankGuaranteeDtls.AsNoTracking().SingleAsync(d => d.GuaranteeId == grtAfter.Id);
            Assert.Equal("A", dtl.GuaranteeDetailStatus);
        }

        // 5. Cancel action leaves DB untouched
        var cancelDraft = await execClient.PostAsJsonAsync("/api/v1/copilot/chat", new { message = "Duyệt đơn SO-TEST-A1" });
        var cancelActionId = (await cancelDraft.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("pendingAction").GetProperty("actionId").GetString();
        var cancelRes = await execClient.PostAsync($"/api/v1/copilot/cancel/{cancelActionId}", null);
        Assert.Equal(HttpStatusCode.OK, cancelRes.StatusCode);

        using (var scope = host.App.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var soUnchanged = await db.SalesOrders.AsNoTracking().SingleAsync(x => x.SoCode == "SO-TEST-A1");
            Assert.Equal("A1", soUnchanged.Status);
        }

        // 6. Audit log records outcomes cleanly
        var auditLogs = await adminClient.GetFromJsonAsync<JsonElement>("/api/v1/copilot/audit?limit=20");
        var outcomes = auditLogs.EnumerateArray().Select(e => e.GetProperty("outcome").GetString()).ToList();
        Assert.Contains("PendingConfirmation", outcomes);
        Assert.Contains("ConfirmedAndExecuted", outcomes);
        Assert.Contains("CancelledByUser", outcomes);
        Assert.Contains("BLOCKED_SECURITY_GUARD", outcomes);
        Assert.Contains(auditLogs.EnumerateArray(), e =>
            e.GetProperty("outcome").GetString() == "BLOCKED_SECURITY_GUARD" &&
            (e.GetProperty("payloadJson").GetString()?.Contains("CONFIRM_OWNER_MISMATCH") ?? false));
    }
}

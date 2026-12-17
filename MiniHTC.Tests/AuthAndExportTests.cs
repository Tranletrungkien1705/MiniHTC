using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using ClosedXML.Excel;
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
using MiniHTC.Services;
using VinaCore.Core.Auth;
using VinaCore.Core.Pdf;
using Xunit;

namespace MiniHTC.Tests;

public sealed class AuthAndExportTests
{
    private sealed class TestAuthHandler(
        IOptionsMonitor<AuthenticationSchemeOptions> options,
        ILoggerFactory logger,
        UrlEncoder encoder)
        : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            if (Request.Headers.TryGetValue("X-Test-User", out var u) && !string.IsNullOrWhiteSpace(u))
            {
                var displayName = u.ToString() == "ops-vi" ? "Nguyễn Thị A" : u.ToString();
                var claims = new[]
                {
                    new Claim("sub", "u-1"),
                    new Claim("name", displayName),
                    new Claim("email", "ops@vinacore.vn"),
                    new Claim("tenant", "HTC-Main"),
                    new Claim("role", "Admin"),
                };
                var identity = new ClaimsIdentity(claims, "TestScheme", "name", "role");
                return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), "TestScheme")));
            }
            return Task.FromResult(AuthenticateResult.NoResult());
        }
    }

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "MiniHTC.csproj")))
                return dir.FullName;
            dir = dir.Parent;
        }
        throw new DirectoryNotFoundException("Không tìm thấy thư mục gốc MiniHTC.");
    }

    [Fact]
    public async Task AuthAndSsoEndpoints_ShouldMapCleanlyWithoutCollisions_AndServeSsoSessionLogout()
    {
        await using var cn = new SqliteConnection("DataSource=:memory:");
        await cn.OpenAsync();

        var builder = WebApplication.CreateBuilder(["--environment=Testing"]);
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Services.AddDbContext<AppDbContext>(o => o.UseSqlite(cn));
        builder.Services.AddScoped<ITenantContext, TenantContext>();
        builder.Services.AddScoped<HtcParityStoreService>();
        builder.Services.AddHttpClient();
        builder.Services.AddControllers(o => o.Filters.Add(new Microsoft.AspNetCore.Mvc.Authorization.AuthorizeFilter()))
            .AddApplicationPart(typeof(MiniHTC.Controllers.LegacyWsParityController).Assembly);
        builder.Services.AddAuthentication("TestScheme")
            .AddScheme<AuthenticationSchemeOptions, TestAuthHandler>("TestScheme", _ => { });
        builder.Services.AddAuthorization(o =>
        {
            o.FallbackPolicy = new Microsoft.AspNetCore.Authorization.AuthorizationPolicyBuilder()
                .RequireAuthenticatedUser()
                .Build();
        });

        await using var app = builder.Build();
        app.UseAuthentication();
        app.UseAuthorization();

        const string authority = "https://minisso-pw2f.onrender.com";
        app.MapGet("/healthz", () => "ok").AllowAnonymous();
        app.MapAuthEndpoints(authority);
        app.MapVinaSsoAuthEndpoints(o =>
        {
            o.Authority = authority;
            o.LegacyPasswordClientSecret = "test-secret";
            o.EnableLegacyPasswordLoginApi = false;
        });
        app.MapExportEndpoints();
        app.MapFullParityEndpoints();
        app.MapControllers();

        await app.StartAsync();
        var baseUri = new Uri(app.Urls.First());

        using var noRedirectClient = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false })
        {
            BaseAddress = baseUri
        };

        // 1. Edge SSO Broker silent check redirect + same-origin /sso-signin fallback
        var ssoLoginRes = await noRedirectClient.GetAsync("/api/auth/sso/login?returnTo=%2F%23%2Fmod%2Fsales");
        Assert.Equal(HttpStatusCode.Redirect, ssoLoginRes.StatusCode);
        var loc = ssoLoginRes.Headers.Location?.ToString() ?? "";
        Assert.Contains("/edge/sso/check", loc);
        Assert.Contains("returnTo=%2F%23%2Fmod%2Fsales", loc);

        var signInRes = await noRedirectClient.GetAsync("/sso-signin?checked=1&returnTo=%2F%23%2Fmod%2Fsales");
        Assert.Equal(HttpStatusCode.OK, signInRes.StatusCode);
        Assert.Equal("text/html", signInRes.Content.Headers.ContentType?.MediaType);
        var signInHtml = await signInRes.Content.ReadAsStringAsync();
        Assert.Contains("VinaCore Cloud SSO", signInHtml);
        Assert.Contains("/api/auth/sso/direct-login", signInHtml);

        // 2. Anonymous /api/auth/session
        var anonSessRes = await noRedirectClient.GetAsync("/api/auth/session");
        Assert.Equal(HttpStatusCode.OK, anonSessRes.StatusCode);
        var anonSess = await anonSessRes.Content.ReadFromJsonAsync<JsonElement>();
        Assert.False(anonSess.GetProperty("authenticated").GetBoolean());
        Assert.Equal("/sso-signin", anonSess.GetProperty("ssoLoginUrl").GetString());
        Assert.Equal($"{authority}/register", anonSess.GetProperty("ssoRegisterUrl").GetString());
        Assert.Equal($"{authority}/portal", anonSess.GetProperty("ssoPortalUrl").GetString());

        // 3. Authenticated /api/auth/session includes tenant
        using var authedReq = new HttpRequestMessage(HttpMethod.Get, "/api/auth/session");
        authedReq.Headers.Add("X-Test-User", "ops-vi");
        var authedSessRes = await noRedirectClient.SendAsync(authedReq);
        Assert.Equal(HttpStatusCode.OK, authedSessRes.StatusCode);
        var authedSess = await authedSessRes.Content.ReadFromJsonAsync<JsonElement>();
        Assert.True(authedSess.GetProperty("authenticated").GetBoolean());
        Assert.Equal("HTC-Main", authedSess.GetProperty("tenant").GetString());
        Assert.Equal("Nguyễn Thị A", authedSess.GetProperty("name").GetString());

        // 4. Logout returns central MiniSSO Edge SLO URL
        var logoutRes = await noRedirectClient.PostAsync("/api/auth/logout", null);
        Assert.Equal(HttpStatusCode.OK, logoutRes.StatusCode);
        var logoutJson = await logoutRes.Content.ReadFromJsonAsync<JsonElement>();
        Assert.True(logoutJson.GetProperty("ok").GetBoolean());
        Assert.Contains("/edge/sso/logout", logoutJson.GetProperty("ssoLogoutUrl").GetString());

        // 5. Legacy /api/auth/login remains reachable without collision (empty body -> 400)
        var emptyLoginRes = await noRedirectClient.PostAsJsonAsync("/api/auth/login", new { email = "", password = "" });
        Assert.Equal(HttpStatusCode.BadRequest, emptyLoginRes.StatusCode);

        // 6. Anonymous requests to export, parity, and legacy WS controller MUST be rejected with 401
        Assert.Equal(HttpStatusCode.OK, (await noRedirectClient.GetAsync("/healthz")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await noRedirectClient.PostAsJsonAsync("/api/v1/export/table.xlsx", new { title = "test" })).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await noRedirectClient.GetAsync("/api/parity/FrmDealer")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await noRedirectClient.GetAsync("/api/testcarregisters")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await noRedirectClient.GetAsync("/api/v1/ws/catalog")).StatusCode);

        // 7. Authenticated export endpoints under /api/v1/export/table.xlsx & table.pdf handle mixed JSON types + Vietnamese diacritics
        using var authedClient = new HttpClient { BaseAddress = baseUri };
        authedClient.DefaultRequestHeaders.Add("X-Test-User", "ops-vi");

        var exportPayload = new
        {
            title = "Báo cáo Đại lý Hyundai Thành Công — Đã duyệt",
            subtitle = "Kiểm tra tiếng Việt UTF-8",
            sheetName = "DaiLy",
            columns = new[] { "STT", "Mã ĐL", "Tên Đại lý", "Số lượng", "Đạt chuẩn" },
            rows = new object?[]
            {
                new object?[] { 1, "DL-HN01", "Hyundai Hà Nội — Giải Phóng", 125, true },
                new object?[] { 2, "DL-SG02", "Hyundai TP.HCM — Trường Chinh", 98.5, null },
            },
            landscape = false
        };

        var xlsxRes = await authedClient.PostAsJsonAsync("/api/v1/export/table.xlsx", exportPayload);
        Assert.Equal(HttpStatusCode.OK, xlsxRes.StatusCode);
        var xlsxBytes = await xlsxRes.Content.ReadAsByteArrayAsync();
        Assert.True(xlsxBytes.Length > 100);
        Assert.Equal((byte)'P', xlsxBytes[0]);
        Assert.Equal((byte)'K', xlsxBytes[1]);
        using (var wb = new XLWorkbook(new MemoryStream(xlsxBytes)))
        {
            var ws = wb.Worksheets.First();
            Assert.Contains("DL-HN01", ws.RowsUsed().SelectMany(r => r.CellsUsed()).Select(c => c.GetString()));
        }

        var pdfRes = await authedClient.PostAsJsonAsync("/api/v1/export/table.pdf", exportPayload);
        Assert.Equal(HttpStatusCode.OK, pdfRes.StatusCode);
        var pdfBytes = await pdfRes.Content.ReadAsByteArrayAsync();
        Assert.True(pdfBytes.Length > 200);
        Assert.StartsWith("%PDF-", Encoding.ASCII.GetString(pdfBytes, 0, 5));
    }

    [Fact]
    public void FontResolvers_ShouldBeSafeToInitializeTogetherWithoutInvalidOperationException()
    {
        VinaUnicodeFontResolver.EnsureRegistered();
        HtcLowMemPdfWriter.EnsureFontResolver();
        VinaUnicodeFontResolver.EnsureRegistered();
        HtcLowMemPdfWriter.EnsureFontResolver();

        var root = FindRepoRoot();
        foreach (var cs in Directory.GetFiles(root, "*.cs", SearchOption.AllDirectories)
                     .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}")
                              && !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}")
                              && !f.Contains($"{Path.DirectorySeparatorChar}MiniHTC.Tests{Path.DirectorySeparatorChar}")))
        {
            var content = File.ReadAllText(cs);
            Assert.DoesNotContain("GlobalFontSettings.FontResolver is null", content, StringComparison.Ordinal);
            Assert.DoesNotContain("GlobalFontSettings.FontResolver == null", content, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void FrontendSpaRules_ShouldHaveSingleMenu_ZeroConsentOnLogin_SsoPrimary_AndBackdropGuards()
    {
        var root = FindRepoRoot();
        var clientSrc = Path.Combine(root, "clientapp", "src");

        var viteConfig = File.ReadAllText(Path.Combine(root, "clientapp", "vite.config.js"));
        Assert.Contains("sourcemap: false", viteConfig);

        var appJsx = File.ReadAllText(Path.Combine(clientSrc, "App.jsx"));
        Assert.DoesNotContain("htc-top-tabs", appJsx);
        Assert.DoesNotContain("vc-top-tabs", appJsx);
        Assert.Contains("VinaPageExportProvider", appJsx);
        Assert.Contains("ssoLoginUrl", appJsx);
        Assert.Contains("MiniSSO", appJsx);

        var styles = File.ReadAllText(Path.Combine(clientSrc, "styles.css"));
        Assert.DoesNotContain(".htc-top-tabs", styles);

        var uiKit = File.ReadAllText(Path.Combine(clientSrc, "components", "UiKit.jsx"));
        var loginTabStart = uiKit.IndexOf("authTab === 'login' ?", StringComparison.Ordinal);
        var registerTabStart = uiKit.IndexOf("<form onSubmit={handleSavePrivacyConsent}>", StringComparison.Ordinal);
        Assert.True(loginTabStart > 0 && registerTabStart > loginTabStart);
        var loginTabSlice = uiKit[loginTabStart..registerTabStart];
        Assert.DoesNotContain("VinaConsentCheckbox", loginTabSlice);
        Assert.Contains("https://minisso-pw2f.onrender.com/register", uiKit);

        var registerSlice = uiKit[registerTabStart..];
        Assert.Contains("VinaConsentCheckbox", registerSlice);

        Assert.Contains("downOnBackdrop", uiKit);
        Assert.Contains("downOnBackdrop", File.ReadAllText(Path.Combine(clientSrc, "components", "EnterprisePrimitives.jsx")));
        Assert.Contains("downOnBackdrop", File.ReadAllText(Path.Combine(clientSrc, "vinacore-ui", "components", "VinaConsentCheckbox.jsx")));

        // Verify per-screen export hook wired across all workspace modules & screen renderers
        var requiredHookFiles = new[]
        {
            Path.Combine(clientSrc, "pages", "DashboardPage.jsx"),
            Path.Combine(clientSrc, "pages", "SalesModulePage.jsx"),
            Path.Combine(clientSrc, "pages", "WarehouseModulePage.jsx"),
            Path.Combine(clientSrc, "pages", "FinanceModulePage.jsx"),
            Path.Combine(clientSrc, "pages", "ServiceModulePage.jsx"),
            Path.Combine(clientSrc, "pages", "WarrantyModulePage.jsx"),
            Path.Combine(clientSrc, "pages", "MasterModulePage.jsx"),
            Path.Combine(clientSrc, "pages", "OperationsPage.jsx"),
            Path.Combine(clientSrc, "pages", "ReportsHubPage.jsx"),
            Path.Combine(clientSrc, "pages", "ParityClosurePage.jsx"),
            Path.Combine(clientSrc, "components", "ParityScreenRenderer.jsx"),
            Path.Combine(clientSrc, "components", "LegacyScreenRenderer.jsx"),
        };
        foreach (var path in requiredHookFiles)
        {
            var code = File.ReadAllText(path);
            Assert.True(
                code.Contains("useVinaPageExport", StringComparison.Ordinal),
                $"Expected per-screen export hook in {Path.GetFileName(path)}");
        }
    }
}

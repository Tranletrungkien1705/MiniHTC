using MiniHTC.Modules.Legacy;
using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.Mvc.Authorization;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.Tokens;
using MiniHTC.Data;
using MiniHTC.Models;
using MiniHTC.Modules.Closure;
using MiniHTC.Services;
using Serilog;
using VinaCore.Core.Auth;
using VinaCore.Core.Consent;
using VinaCore.Core.Copilot;
using VinaCore.Core.Data;

JwtSecurityTokenHandler.DefaultMapInboundClaims = false;
HtcLowMemPdfWriter.EnsureFontResolver();
AppContext.SetSwitch("Npgsql.EnableLegacyTimestampBehavior", true);
FleetObs.ConfigureLogger("minihtc");

var builder = WebApplication.CreateBuilder(args);
builder.Host.UseSerilog();
builder.WebHost.UseUrls($"http://0.0.0.0:{Environment.GetEnvironmentVariable("PORT") ?? "8080"}");

var conn = DbUtil.ResolveConnection(builder.Configuration);
var usePostgres = DbUtil.IsPostgres(conn);
var platformConn = usePostgres ? VinaDbUtil.ToNpgsql(conn) : conn;
builder.Services.AddDbContext<AppDbContext>(o =>
{
    if (usePostgres) o.UseNpgsql(DbUtil.ToNpgsql(conn));
    else o.UseSqlite(conn);
});
builder.Services.AddScoped<ITenantContext, TenantContext>();
builder.Services.AddScoped<IClosureParityService, ClosureParityService>();
builder.Services.AddScoped<HtcParityStoreService>();
builder.Services.AddHtcErpPlatform(platformConn, builder.Configuration);
builder.Services.AddControllers(options =>
{
    options.Filters.Add(new AuthorizeFilter());
});

var ssoAuthority = Environment.GetEnvironmentVariable("SSO_AUTHORITY") ?? "https://minisso-pw2f.onrender.com";
builder.Services.AddHttpClient();
builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme).AddJwtBearer(o =>
{
    o.Authority = ssoAuthority;
    o.RequireHttpsMetadata = ssoAuthority.StartsWith("https");
    o.TokenValidationParameters = new TokenValidationParameters
    {
        ValidateIssuer = true, ValidIssuer = ssoAuthority,
        ValidateAudience = false, ValidateLifetime = true, NameClaimType = "name", RoleClaimType = "role"
    };
    o.Events = new JwtBearerEvents
    {
        OnMessageReceived = ctx =>
        {
            var auth = ctx.Request.Headers.Authorization.ToString();
            if (string.IsNullOrWhiteSpace(auth) && string.IsNullOrEmpty(ctx.Token)
                && ctx.Request.Cookies.TryGetValue("vc_access_token", out var cookieToken)
                && !string.IsNullOrWhiteSpace(cookieToken))
            {
                ctx.Token = cookieToken;
            }
            return Task.CompletedTask;
        }
    };
});
builder.Services.AddAuthorization(options =>
{
    options.FallbackPolicy = new AuthorizationPolicyBuilder()
        .RequireAuthenticatedUser()
        .Build();
});
builder.Services.AddCors(options =>
{
    options.AddPolicy("VinaCoreCors", policy =>
    {
        policy.SetIsOriginAllowed(origin =>
        {
            if (!Uri.TryCreate(origin, UriKind.Absolute, out var uri)) return false;
            var host = uri.Host;
            return host.Equals("localhost", StringComparison.OrdinalIgnoreCase)
                || host.Equals("127.0.0.1", StringComparison.OrdinalIgnoreCase)
                || (uri.Scheme == Uri.UriSchemeHttps && host.EndsWith(".onrender.com", StringComparison.OrdinalIgnoreCase));
        })
        .AllowAnyHeader()
        .AllowAnyMethod()
        .AllowCredentials();
    });
});
builder.Services.AddFleetObs();
// Tin X-Forwarded-Proto/Host tá»« reverse proxy (Render terminate TLS) Ä‘á»ƒ ctx.Request.IsHttps Ä‘Ăºng khi gáº¯n cá» Secure cho cookie vc_access_token.
builder.Services.Configure<ForwardedHeadersOptions>(o =>
{
    o.ForwardedHeaders = ForwardedHeaders.XForwardedProto | ForwardedHeaders.XForwardedHost;
    o.KnownNetworks.Clear();
    o.KnownProxies.Clear();
});

var app = builder.Build();
app.UseForwardedHeaders();

static async Task InitializeDatabaseAsync(WebApplication app)
{
    using (var scope = app.Services.CreateScope())
        await Seeder.SeedAsync(scope.ServiceProvider.GetRequiredService<AppDbContext>());
    await MasterModuleEndpoints.EnsureMasterSchemaAndSeedAsync(app);
    await MasterModuleWave2Endpoints.EnsureMasterWave2SchemaAndSeedAsync(app);
    await MasterModuleWave3Endpoints.EnsureMasterWave3SchemaAndSeedAsync(app);
    await MasterModuleWave4Endpoints.EnsureMasterWave4SchemaAndSeedAsync(app);
    await MasterModuleWave5Endpoints.EnsureMasterWave5SchemaAndSeedAsync(app);
    using (var scope = app.Services.CreateScope())
        await ServiceModuleSeeder.EnsureSchemaAsync(scope.ServiceProvider.GetRequiredService<AppDbContext>());
    WarrantyModuleEndpoints.EnsureWarrantyIndexes(app);
    WarrantyWave2Endpoints.EnsureWave2SchemaAndSeed(app);
    WarrantyWave3Endpoints.EnsureWave3SchemaAndSeed(app);
    WarrantyWave4Endpoints.EnsureWave4SchemaAndSeed(app);
    WarrantyWave5Endpoints.EnsureWave5SchemaAndSeed(app);
    app.Logger.LogInformation("Khá»Ÿi táº¡o cÆ¡ sá»Ÿ dá»¯ liá»‡u MiniHTC vĂ  cĂ¡c module hoĂ n táº¥t.");
}

if (usePostgres && !app.Environment.IsEnvironment("Testing"))
{
    app.Lifetime.ApplicationStarted.Register(() =>
    {
        _ = Task.Run(async () =>
        {
            for (var attempt = 1; attempt <= 2; attempt++)
            {
                try
                {
                    await InitializeDatabaseAsync(app);
                    System.Runtime.GCSettings.LargeObjectHeapCompactionMode = System.Runtime.GCLargeObjectHeapCompactionMode.CompactOnce;
                    GC.Collect(2, GCCollectionMode.Aggressive, true, true);
                    return;
                }
                catch (Exception ex)
                {
                    app.Logger.LogError(ex, "Lá»—i khi seed dá»¯ liá»‡u PostgreSQL trĂªn ná»n (láº§n {Attempt}/2).", attempt);
                    if (attempt < 2)
                    {
                        await Task.Delay(TimeSpan.FromSeconds(3));
                    }
                }
            }
        });
    });
}
else
{
    using (var scope = app.Services.CreateScope())
        await Seeder.SeedAsync(scope.ServiceProvider.GetRequiredService<AppDbContext>());
}

app.UseFleetObs();
FleetObs.ReportLicense(ssoAuthority, "minihtc");
app.UseCors("VinaCoreCors");
app.UseDefaultFiles();
app.UseStaticFiles();
app.UseVinaSsoSilentRefresh();
app.UseAuthentication();
app.UseAuthorization();

app.MapGet("/api/whoami", (ClaimsPrincipal u) => Results.Ok(new
{
    app = "minihtc",
    sub = u.FindFirst("sub")?.Value, name = u.Identity?.Name ?? u.FindFirst("name")?.Value,
    email = u.FindFirst("email")?.Value, tenant = u.FindFirst("tenant")?.Value,
    roles = u.FindAll("role").Select(c => c.Value)
})).RequireAuthorization();

// Same-origin helper cho React SPA láº¥y JWT tá»« local SSO stub (trĂ¡nh lá»—i CORS 127.0.0.1:8199 -> 8140)
app.MapGet("/api/auth/sso-token", async (string? sub, string? name, string? role) =>
{
    if (!ssoAuthority.StartsWith("http://127.0.0.1", StringComparison.OrdinalIgnoreCase)
        && !ssoAuthority.StartsWith("http://localhost", StringComparison.OrdinalIgnoreCase))
    {
        return Results.NotFound(new { error = "Chá»‰ há»— trá»£ SSO stub cá»¥c bá»™ (http://127.0.0.1 / localhost)." });
    }
    try
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(3) };
        var uSub = Uri.EscapeDataString(string.IsNullOrWhiteSpace(sub) ? "kien" : sub.Trim());
        var uName = Uri.EscapeDataString(string.IsNullOrWhiteSpace(name) ? "Kien" : name.Trim());
        var uRole = Uri.EscapeDataString(string.IsNullOrWhiteSpace(role) ? "admin" : role.Trim());
        var tok = (await http.GetStringAsync($"{ssoAuthority.TrimEnd('/')}/token?sub={uSub}&name={uName}&role={uRole}&raw=1")).Trim();
        if (string.IsNullOrWhiteSpace(tok)) return Results.Problem("SSO stub tráº£ vá» token rá»—ng.");
        return Results.Ok(new { access_token = tok, token_type = "Bearer", authority = ssoAuthority });
    }
    catch (Exception ex)
    {
        return Results.Json(new { error = $"KhĂ´ng káº¿t ná»‘i Ä‘Æ°á»£c SSO stub ({ssoAuthority}): {ex.Message}" }, statusCode: 502);
    }
}).AllowAnonymous();

app.Use(async (ctx, next) =>
{
    if (!ctx.Request.Path.StartsWithSegments("/healthz"))
    {
        var key = ctx.Request.Headers["X-Api-Key"].FirstOrDefault();
        if (string.IsNullOrWhiteSpace(key)) ctx.Request.Cookies.TryGetValue(TenantContext.CookieName, out key);
        if (!string.IsNullOrWhiteSpace(key))
        {
            using var lookup = app.Services.CreateScope();
            var ldb = lookup.ServiceProvider.GetRequiredService<AppDbContext>();
            var org = await ldb.Orgs.FirstOrDefaultAsync(o => o.ApiKey == key);
            if (org != null) ctx.RequestServices.GetRequiredService<ITenantContext>().OrgId = org.Id;
        }
    }
    await next();
});

app.MapGet("/healthz", () => "ok").AllowAnonymous();
app.MapGet("/health", () => Results.Ok(new { status = "ok", app = "minihtc" })).AllowAnonymous();


// Modularized 2,700+ legacy endpoints into Modules/Legacy/LegacyRoutesPart01..NN.cs to keep Main tiny & low-RAM on Render
app.MapLegacyPart01();
app.MapLegacyPart02();
app.MapLegacyPart03();
app.MapLegacyPart04();
app.MapLegacyPart05();
app.MapLegacyPart06();
app.MapLegacyPart07();
app.MapLegacyPart08();
app.MapLegacyPart09();
app.MapLegacyPart10();
app.MapLegacyPart11();
app.MapLegacyPart12();
app.MapLegacyPart13();
app.MapLegacyPart14();
app.MapLegacyPart15();
app.MapLegacyPart16();
app.MapLegacyPart17();
app.MapLegacyPart18();
app.MapLegacyPart19();
app.MapLegacyPart20();
app.MapLegacyPart21();
app.MapLegacyPart22();
app.MapLegacyPart23();
app.MapLegacyPart24();
app.MapLegacyPart25();
app.MapLegacyPart26();
app.MapLegacyPart27();
app.MapLegacyPart28();
app.MapLegacyPart29();

app.MapAuthEndpoints(ssoAuthority);
app.MapVinaSsoAuthEndpoints(o =>
{
    o.Authority = ssoAuthority;
    o.LegacyPasswordClientSecret = Environment.GetEnvironmentVariable("SSO_CLIENT_SECRET") ?? string.Empty;
    o.EnableLegacyPasswordLoginApi = false;
});
app.MapVinaConsentEndpoints();
app.MapVinaCopilotEndpoints("/api/v1/copilot", HtcCopilotActorResolver.Resolve);
app.MapOperationsEndpoints();
app.MapModuleReports();
app.MapWarrantyModuleEndpoints();
app.MapWarehouseModuleEndpoints();
app.MapMasterModuleEndpoints();
app.MapModuleService();
app.MapFinanceModuleEndpoints();
app.MapSalesModuleEndpoints();
app.MapExportEndpoints();
app.MapFullParityEndpoints();
app.MapDashboardSummaryEndpoints();
app.MapControllers();
app.MapFallbackToFile("/screen/{**slug}", "index.html").AllowAnonymous();
app.MapFallbackToFile("/parity/{slug}.html", "index.html").AllowAnonymous();
app.MapFallbackToFile("/{slug}.html", "index.html").AllowAnonymous();
app.MapFallbackToFile("index.html").AllowAnonymous();
app.Run();


public partial class Program;

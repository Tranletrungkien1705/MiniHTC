using System.Net;
using System.Net.Http.Json;
using System.Reflection;
using System.Security.Claims;
using System.Text;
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
using MiniHTC.Modules.Legacy;
using MiniHTC.Services;
using Xunit;

namespace MiniHTC.Tests;

public sealed class DomainWorkflowE2ETests
{
    static DomainWorkflowE2ETests()
    {
        HtcLowMemPdfWriter.EnsureFontResolver();
    }

    private sealed class TestAuthHandler(
        IOptionsMonitor<AuthenticationSchemeOptions> options,
        ILoggerFactory logger,
        UrlEncoder encoder)
        : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            if (Request.Headers.ContainsKey("X-Guest-Test"))
                return Task.FromResult(AuthenticateResult.NoResult());

            var identity = new ClaimsIdentity(
                new[]
                {
                    new Claim(ClaimTypes.Name, "htc-e2e-admin"),
                    new Claim("name", "HTC E2E Admin"),
                    new Claim(ClaimTypes.Role, "admin"),
                    new Claim("role", "htc")
                },
                "TestScheme",
                "name",
                "role");
            var ticket = new AuthenticationTicket(new ClaimsPrincipal(identity), "TestScheme");
            return Task.FromResult(AuthenticateResult.Success(ticket));
        }
    }

    private sealed class MiniHtcE2EHost : IAsyncDisposable
    {
        public SqliteConnection Connection { get; }
        public WebApplication App { get; }
        public HttpClient Client { get; }

        private MiniHtcE2EHost(SqliteConnection connection, WebApplication app, HttpClient client)
        {
            Connection = connection;
            App = app;
            Client = client;
        }

        public static async Task<MiniHtcE2EHost> CreateAsync()
        {
            var cn = new SqliteConnection("DataSource=:memory:");
            await cn.OpenAsync();

            var builder = WebApplication.CreateBuilder(["--environment=Testing"]);
            builder.WebHost.UseUrls("http://127.0.0.1:0");
            builder.Services.AddDbContext<AppDbContext>(o => o.UseSqlite(cn));
            builder.Services.AddScoped<ITenantContext, TenantContext>();
            builder.Services.AddAuthentication("TestScheme")
                .AddScheme<AuthenticationSchemeOptions, TestAuthHandler>("TestScheme", _ => { });
            builder.Services.AddAuthorization(o =>
            {
                o.FallbackPolicy = new Microsoft.AspNetCore.Authorization.AuthorizationPolicyBuilder()
                    .RequireAuthenticatedUser()
                    .Build();
            });

            var app = builder.Build();
            app.UseAuthentication();
            app.UseAuthorization();

            using (var scope = app.Services.CreateScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
                await db.Database.EnsureCreatedAsync();

                var orgId = TenantContext.DefaultOrgId;
                if (!db.Orgs.Any(o => o.Id == orgId))
                    db.Orgs.Add(new Org { Id = orgId, Name = "HTC E2E Org", ApiKey = "e2e-htc" });

                if (!db.Dealers.Any(d => d.OrgId == orgId && d.DealerCode == "DL-HN01"))
                    db.Dealers.Add(new Dealer { OrgId = orgId, DealerCode = "DL-HN01", DealerName = "Hyundai Hà Nội 01", Status = "1" });

                if (!db.ServiceCars.Any(c => c.OrgId == orgId && c.FrameNo == "RLUE2EVIN00000001"))
                    db.ServiceCars.Add(new ServiceCar
                    {
                        OrgId = orgId,
                        FrameNo = "RLUE2EVIN00000001",
                        PlateNo = "30K-999.01",
                        EngineNo = "G4FL999001",
                        ModelCode = "TUCSON",
                        ColorCode = "W8A",
                        TradeMark = "Hyundai",
                        ProductYear = 2026,
                        DealerCode = "DL-HN01",
                        FlagActive = "1"
                    });

                if (!db.ROWarrantyTypes.Any(w => w.OrgId == orgId && w.ROWTID == "WT-E2E-01"))
                    db.ROWarrantyTypes.Add(new ROWarrantyType
                    {
                        OrgId = orgId,
                        ROWTID = "WT-E2E-01",
                        ROWTypeCode = "BH",
                        ROWTypeName = "Bảo hành tiêu chuẩn",
                        ROWTypeDtlCode = "A",
                        ROWTypeDtlName = "Bảo hành phụ tùng chính"
                    });

                await db.SaveChangesAsync();
            }

            var legacyRegistry = typeof(FinanceModuleEndpoints).Assembly
                .GetType("MiniHTC.Modules.Legacy.LegacyRoutesRegistry", throwOnError: true)!;
            foreach (var partMethod in new[] { "MapLegacyPart09", "MapLegacyPart20", "MapLegacyPart26", "MapLegacyPart28" })
            {
                legacyRegistry.GetMethod(partMethod, BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public)!
                    .Invoke(null, [app]);
            }
            app.MapFinanceModuleEndpoints();
            app.MapExportEndpoints();

            await app.StartAsync();
            return new MiniHtcE2EHost(cn, app, new HttpClient { BaseAddress = new Uri(app.Urls.First()) });
        }

        public async ValueTask DisposeAsync()
        {
            Client.Dispose();
            await App.DisposeAsync();
            await Connection.DisposeAsync();
        }
    }

    [Fact]
    public async Task DealerClaim_ServiceRO_Warranty_VehicleTransfer_And_Exports_E2E()
    {
        await using var host = await MiniHtcE2EHost.CreateAsync();
        var client = host.Client;

        // 0. Guest 401 verification on protected Finance & Export routes
        using (var guestReq = new HttpRequestMessage(HttpMethod.Post, "/api/fin/grt-end-date/batch-update"))
        {
            guestReq.Headers.Add("X-Guest-Test", "1");
            guestReq.Content = JsonContent.Create(new { });
            var guestRes = await client.SendAsync(guestReq);
            Assert.Equal(HttpStatusCode.Unauthorized, guestRes.StatusCode);
        }

        // 1. Dealer Claim (Finance Guarantee Claim: create -> approve -> sign-send)
        var claimNo = $"GCE2E{Random.Shared.Next(1000, 9999)}";
        var createClaimRes = await client.PostAsJsonAsync("/api/fin/grt-claims", new
        {
            grtClaimNo = claimNo,
            dealerCode = "DL-HN01",
            flagisHTC = "1",
            grtClaimTypeCode = "DN",
            bankCode = "BIDV",
            bankCodeMonitor = "BIDV",
            remark = "Công văn đòi nợ bảo lãnh E2E",
            details = new[]
            {
                new
                {
                    carId = "CAR-E2E-01",
                    vin = "RLUE2EVIN00000001",
                    guaranteeNo = "BL-E2E-001",
                    bankGuaranteeNo = "BBL-E2E-001",
                    dlrCtrNo = "CTR-E2E-001",
                    guaranteeValue = 650_000_000m,
                    dateOpen = "2026-01-10",
                    dateStart = "2026-01-10",
                    dateExpired = "2026-04-10"
                }
            }
        });
        createClaimRes.EnsureSuccessStatusCode();

        var approveClaimRes = await client.PostAsJsonAsync($"/api/fin/grt-claims/{claimNo}/approve", new
        {
            fileSigned = $"{claimNo}_signed.pdf"
        });
        approveClaimRes.EnsureSuccessStatusCode();
        using var apprDoc = JsonDocument.Parse(await approveClaimRes.Content.ReadAsStringAsync());
        Assert.Equal("A", apprDoc.RootElement.GetProperty("header").GetProperty("SignStatus").GetString());

        var sendClaimRes = await client.PostAsJsonAsync($"/api/fin/grt-claims/{claimNo}/sign-send", new { });
        sendClaimRes.EnsureSuccessStatusCode();
        using var sendDoc = JsonDocument.Parse(await sendClaimRes.Content.ReadAsStringAsync());
        Assert.Equal("SENT", sendDoc.RootElement.GetProperty("EmailSendStatus").GetString());

        // 2. Service RO lifecycle (CRE -> create-ro HRO -> INGA -> RPRD -> CEND -> PAID -> FNS)
        var createRoRes = await client.PostAsJsonAsync("/api/repairorders", new
        {
            dealerCode = "DL-HN01",
            licensePlate = "30K-999.01",
            vin = "RLUE2EVIN00000001",
            cusName = "Trần Văn Dịch Vụ",
            assistant = "CVDV-E2E",
            levelOfInspection = "1",
            roType = "SC",
            services = new[]
            {
                new
                {
                    serCode = "SC-E2E-01",
                    serName = "Kiểm tra & thay má phanh trước",
                    expenseType = "ROREPAIR",
                    rOType = "SC",
                    factor = 1m,
                    price = 1_500_000m,
                    vat = 10m
                }
            },
            parts = new[]
            {
                new
                {
                    partCode = "PT-PAD-01",
                    partName = "Má phanh trước Tucson",
                    unit = "Bộ",
                    needQty = 1m,
                    unitPrice = 2_200_000m,
                    factor = 1m,
                    vat = 10m,
                    expenseType = "ROREPAIR"
                }
            }
        });
        createRoRes.EnsureSuccessStatusCode();
        using var roCreateDoc = JsonDocument.Parse(await createRoRes.Content.ReadAsStringAsync());
        var roNo = roCreateDoc.RootElement.GetProperty("roNo").GetString()!;
        Assert.Equal("CRE", roCreateDoc.RootElement.GetProperty("status").GetString());

        var toHroRes = await client.PostAsync($"/api/repairorders/{roNo}/create-ro", null);
        toHroRes.EnsureSuccessStatusCode();
        using var hroDoc = JsonDocument.Parse(await toHroRes.Content.ReadAsStringAsync());
        Assert.Equal("HRO", hroDoc.RootElement.GetProperty("status").GetString());

        var baseTime = DateTime.Now.AddHours(-3);
        var steps = new[]
        {
            ("INGA", baseTime),
            ("RPRD", baseTime.AddMinutes(30)),
            ("CEND", baseTime.AddMinutes(45)),
            ("PAID", baseTime.AddMinutes(60)),
            ("FNS",  baseTime.AddMinutes(75))
        };
        foreach (var (target, dt) in steps)
        {
            var advRes = await client.PostAsJsonAsync($"/api/repairorders/{roNo}/advance", new
            {
                toStatus = target,
                statusDate = dt,
                isCusPaymentAll = "1"
            });
            advRes.EnsureSuccessStatusCode();
        }

        var roDetailRes = await client.GetAsync($"/api/repairorders/{roNo}");
        roDetailRes.EnsureSuccessStatusCode();
        using var roDetailDoc = JsonDocument.Parse(await roDetailRes.Content.ReadAsStringAsync());
        Assert.Equal("FNS", roDetailDoc.RootElement.GetProperty("status").GetString());

        // 3. Warranty Claim lifecycle (PEND -> SENT -> Confirmed -> ACCE)
        var warRes = await client.PostAsJsonAsync("/api/warrantyclaims", new
        {
            dealerCode = "DL-HN01",
            roNo,
            vin = "RLUE2EVIN00000001",
            plateNo = "30K-999.01",
            rowtid = "WT-E2E-01",
            rowTypeCode = "BH",
            rowTypeDtlCode = "A",
            errorCodePN = "PN-01",
            errorCodeCD = "CD-01",
            amount = 2_420_000m,
            description = "Bảo hành cảm biến ABS"
        });
        warRes.EnsureSuccessStatusCode();
        using var warDoc = JsonDocument.Parse(await warRes.Content.ReadAsStringAsync());
        var warId = warDoc.RootElement.GetProperty("id").GetInt64();
        Assert.Equal("PEND", warDoc.RootElement.GetProperty("warrantyStatus").GetString());

        var submitWar = await client.PostAsJsonAsync($"/api/warrantyclaims/{warId}/action", new { action = "submit", note = "Gửi HTC thẩm định" });
        submitWar.EnsureSuccessStatusCode();

        var confirmWar = await client.PostAsync($"/api/warrantyclaims/{warId}/htc-confirm", null);
        confirmWar.EnsureSuccessStatusCode();

        var approveWar = await client.PostAsJsonAsync($"/api/warrantyclaims/{warId}/action", new
        {
            action = "approve",
            warrantyStatus = "ACCE",
            approvedDate = DateTime.Today.AddDays(1),
            note = "HTC chấp thuận bảo hành"
        });
        approveWar.EnsureSuccessStatusCode();
        using var approveWarDoc = JsonDocument.Parse(await approveWar.Content.ReadAsStringAsync());
        Assert.Equal("ACCE", approveWarDoc.RootElement.GetProperty("warrantyStatus").GetString());

        // 4. Vehicle Transfer (StorageRearrange: P -> approve1 A1 -> approve2 A2)
        var trRes = await client.PostAsJsonAsync("/api/storagerearranges", new
        {
            remark = "Điều chuyển xe giữa kho E2E",
            cars = new[]
            {
                new
                {
                    vin = "RLUE2EVIN00000001",
                    storageCodeFrom = "KHO-NB",
                    storageCodeTo = "KHO-HN01",
                    remark = "Chuyển giao đại lý"
                }
            }
        });
        trRes.EnsureSuccessStatusCode();
        using var trDoc = JsonDocument.Parse(await trRes.Content.ReadAsStringAsync());
        var scNo = trDoc.RootElement.GetProperty("scNo").GetString()!;

        var app1Res = await client.PostAsJsonAsync($"/api/storagerearranges/{scNo}/approve1", new { approve = true, remark = "Duyệt cấp 1" });
        app1Res.EnsureSuccessStatusCode();

        var app2Res = await client.PostAsJsonAsync($"/api/storagerearranges/{scNo}/approve2", new { approve = true, remark = "Duyệt cấp 2" });
        app2Res.EnsureSuccessStatusCode();

        var trCarsRes = await client.GetAsync($"/api/storagerearranges/{scNo}/cars");
        trCarsRes.EnsureSuccessStatusCode();
        using var trCarsDoc = JsonDocument.Parse(await trCarsRes.Content.ReadAsStringAsync());
        Assert.Equal("A2", trCarsDoc.RootElement.GetProperty("status").GetString());

        // 5. Exports (Overview XLSX/PDF + Table XLSX/PDF)
        var ovXlsx = await client.GetAsync("/api/export/overview.xlsx");
        Assert.Equal(HttpStatusCode.OK, ovXlsx.StatusCode);
        var ovXBytes = await ovXlsx.Content.ReadAsByteArrayAsync();
        Assert.Equal((byte)'P', ovXBytes[0]);
        Assert.Equal((byte)'K', ovXBytes[1]);

        var ovPdf = await client.GetAsync("/api/export/overview.pdf");
        Assert.Equal(HttpStatusCode.OK, ovPdf.StatusCode);
        Assert.Equal("%PDF-", Encoding.ASCII.GetString(await ovPdf.Content.ReadAsByteArrayAsync(), 0, 5));

        var tblReq = new
        {
            title = "Báo cáo Kiểm thử E2E MiniHTC",
            columns = new[] { "Mã chứng từ", "Loại nghiệp vụ", "Trạng thái" },
            rows = new[]
            {
                new[] { claimNo, "Dealer Claim", "SENT" },
                new[] { roNo, "Service RO", "FNS" },
                new[] { scNo, "Vehicle Transfer", "A2" }
            }
        };
        var tblXlsx = await client.PostAsJsonAsync("/api/export/table.xlsx", tblReq);
        Assert.Equal(HttpStatusCode.OK, tblXlsx.StatusCode);
        var tblXBytes = await tblXlsx.Content.ReadAsByteArrayAsync();
        Assert.Equal((byte)'P', tblXBytes[0]);
        Assert.Equal((byte)'K', tblXBytes[1]);

        var tblPdf = await client.PostAsJsonAsync("/api/export/table.pdf", tblReq);
        Assert.Equal(HttpStatusCode.OK, tblPdf.StatusCode);
        Assert.Equal("%PDF-", Encoding.ASCII.GetString(await tblPdf.Content.ReadAsByteArrayAsync(), 0, 5));
    }
}

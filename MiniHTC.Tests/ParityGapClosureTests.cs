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
using MiniHTC.Controllers;
using MiniHTC.Data;
using MiniHTC.Endpoints;
using MiniHTC.Models;
using MiniHTC.Services;
using Xunit;

namespace MiniHTC.Tests;

public sealed class ParityGapClosureTests
{
    static ParityGapClosureTests()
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
            var identity = new ClaimsIdentity(
                new[] { new Claim(ClaimTypes.Name, "test-audit"), new Claim(ClaimTypes.Role, "admin") },
                "TestScheme");
            var ticket = new AuthenticationTicket(new ClaimsPrincipal(identity), "TestScheme");
            return Task.FromResult(AuthenticateResult.Success(ticket));
        }
    }

    private sealed class MiniHtcTestHost : IAsyncDisposable
    {
        public SqliteConnection Connection { get; }
        public WebApplication App { get; }
        public HttpClient Client { get; }

        private MiniHtcTestHost(SqliteConnection connection, WebApplication app, HttpClient client)
        {
            Connection = connection;
            App = app;
            Client = client;
        }

        public static async Task<MiniHtcTestHost> CreateAsync(bool mapWarrantyWave5 = false)
        {
            var cn = new SqliteConnection("DataSource=:memory:");
            await cn.OpenAsync();

            var builder = WebApplication.CreateBuilder(["--environment=Testing"]);
            builder.WebHost.UseUrls("http://127.0.0.1:0");
            builder.Services.AddDbContext<AppDbContext>(o => o.UseSqlite(cn));
            builder.Services.AddScoped<ITenantContext, TenantContext>();
            builder.Services.AddAuthentication("TestScheme")
                .AddScheme<AuthenticationSchemeOptions, TestAuthHandler>("TestScheme", _ => { });
            builder.Services.AddAuthorization();
            builder.Services.AddControllers()
                .AddApplicationPart(typeof(LegacyWsParityController).Assembly);

            var app = builder.Build();
            app.UseAuthentication();
            app.UseAuthorization();

            using (var scope = app.Services.CreateScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
                await db.Database.EnsureCreatedAsync();
                SeedMinimalTestData(db);
            }

            app.MapExportEndpoints();
            app.MapControllers();
            if (mapWarrantyWave5)
                app.MapWarrantyWave5Endpoints();

            await app.StartAsync();
            var baseUri = new Uri(app.Urls.First());
            return new MiniHtcTestHost(cn, app, new HttpClient { BaseAddress = baseUri });
        }

        private static void SeedMinimalTestData(AppDbContext db)
        {
            var orgId = TenantContext.DefaultOrgId;
            if (!db.Orgs.Any(o => o.Id == orgId))
            {
                db.Orgs.Add(new Org { Id = orgId, Name = "HTC Test Org", ApiKey = "demo-htc" });
            }

            if (!db.Dealers.Any(d => d.OrgId == orgId && d.DealerCode == "DL-HN01"))
            {
                db.Dealers.Add(new Dealer
                {
                    OrgId = orgId,
                    DealerCode = "DL-HN01",
                    DealerName = "Hyundai Hà Nội 01",
                    Status = "1"
                });
            }

            if (!db.ServiceCars.Any(c => c.OrgId == orgId && c.FrameNo == "RLUTESTVIN0000001"))
            {
                db.ServiceCars.Add(new ServiceCar
                {
                    OrgId = orgId,
                    FrameNo = "RLUTESTVIN0000001",
                    PlateNo = "30K-512.10",
                    EngineNo = "G4FL123456",
                    ModelCode = "ACCENT",
                    ColorCode = "W8A",
                    TradeMark = "Hyundai",
                    ProductYear = 2025,
                    DealerCode = "DL-HN01",
                    WarrantyRegistrationDate = new DateTime(2025, 3, 15),
                    DateBuyCar = "2025-03-14",
                    FlagActive = "1"
                });
            }

            if (!db.RepairOrders.Any(r => r.OrgId == orgId && r.RONo == "RO-TEST-001"))
            {
                var ro1 = new RepairOrder
                {
                    OrgId = orgId,
                    RONo = "RO-TEST-001",
                    DealerCode = "DL-HN01",
                    LicensePlate = "30K-512.10",
                    Vin = "RLUTESTVIN0000001",
                    CusName = "Nguyễn Văn An",
                    Assistant = "CVDV-01",
                    ROType = "BD",
                    Status = "PAID",
                    CheckInDate = DateTime.UtcNow.AddDays(-5)
                };
                var ro2 = new RepairOrder
                {
                    OrgId = orgId,
                    RONo = "RO-TEST-002",
                    DealerCode = "DL-HN01",
                    LicensePlate = "30K-512.10",
                    Vin = "RLUTESTVIN0000001",
                    CusName = "Nguyễn Văn An",
                    Assistant = "CVDV-01",
                    ROType = "SC",
                    IsReRepair = "0",
                    Status = "INGA",
                    CheckInDate = DateTime.UtcNow.AddDays(-1)
                };
                db.RepairOrders.AddRange(ro1, ro2);
                db.SaveChanges();

                db.RoServiceItems.Add(new RoServiceItem
                {
                    OrgId = orgId,
                    RoId = ro1.Id,
                    SerCode = "BD10000",
                    SerName = "Bảo dưỡng định kỳ 10.000km",
                    Amount = 1200000m,
                    Price = 1200000m,
                    ExpenseType = "KHTT"
                });
                db.RoPartItems.Add(new RoPartItem
                {
                    OrgId = orgId,
                    RoId = ro1.Id,
                    PartCode = "SH-OIL-01",
                    PartName = "Dầu động cơ Shell Helix 5W30",
                    NeedQty = 4m,
                    UnitPrice = 250000m,
                    Amount = 1000000m
                });
            }

            if (!db.ServiceWarrantyClaims.Any(w => w.OrgId == orgId && w.ROWNo == "ROW-TEST-001"))
            {
                db.ServiceWarrantyClaims.Add(new ServiceWarrantyClaim
                {
                    OrgId = orgId,
                    ROWNo = "ROW-TEST-001",
                    RONo = "RO-TEST-001",
                    DealerCode = "DL-HN01",
                    Vin = "RLUTESTVIN0000001",
                    PlateNo = "30K-512.10",
                    WarrantyStatus = "Pending",
                    HMCApiStatus = "New",
                    Amount = 1500000m
                });
            }

            if (!db.SysSessionHists.Any(s => s.OrgId == orgId))
            {
                db.SysSessionHists.AddRange(
                    new SysSessionHist
                    {
                        OrgId = orgId,
                        SessionId = "SESS-EXPIRED-01",
                        UserCode = "olduser",
                        CreatedDateTime = DateTime.UtcNow.AddHours(-72),
                        LogLUDateTime = DateTime.UtcNow.AddHours(-72)
                    },
                    new SysSessionHist
                    {
                        OrgId = orgId,
                        SessionId = "SESS-ACTIVE-01",
                        UserCode = "activeuser",
                        CreatedDateTime = DateTime.UtcNow,
                        LogLUDateTime = DateTime.UtcNow
                    });
            }

            db.SaveChanges();
        }

        public async ValueTask DisposeAsync()
        {
            Client.Dispose();
            await App.DisposeAsync();
            await Connection.DisposeAsync();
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
    public void LegacyXlsTemplateCatalog_ShouldHave315UniqueEntriesWithoutBrandStrings()
    {
        Assert.Equal(315, LegacyXlsTemplateCatalog.All.Count);
        Assert.Equal(315, LegacyXlsTemplateCatalog.All.Select(x => x.Code).Distinct(StringComparer.OrdinalIgnoreCase).Count());
        Assert.NotNull(LegacyXlsTemplateCatalog.Find(LegacyXlsTemplateCatalog.All[0].Code));
        Assert.NotNull(LegacyXlsTemplateCatalog.Find(LegacyXlsTemplateCatalog.All[^1].Code));

        foreach (var item in LegacyXlsTemplateCatalog.All)
        {
            Assert.False(string.IsNullOrWhiteSpace(item.Title));
            Assert.DoesNotContain("idocnet", item.Title, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("ecore", item.Title, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("idocnet", item.FileName, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("ecore", item.FileName, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact]
    public void LegacyErrorCodeRegistry_ShouldHaveAll493CodesWithoutBrandStrings()
    {
        Assert.Equal(493, LegacyErrorCodeRegistry.All.Count);
        Assert.Equal(493, LegacyErrorCodeRegistry.All.Select(x => x.Code).Distinct(StringComparer.OrdinalIgnoreCase).Count());

        foreach (var item in LegacyErrorCodeRegistry.All)
        {
            Assert.False(string.IsNullOrWhiteSpace(item.MessageVi));
            Assert.False(string.IsNullOrWhiteSpace(item.Module));
            Assert.InRange(item.SuggestedHttpStatus, 400, 499);
            Assert.DoesNotContain("idocnet", item.Code, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("ecore", item.Code, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("idocnet", item.MessageVi, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("ecore", item.MessageVi, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact]
    public void LegacyWsCatalog_ShouldCoverAll49UniqueMethodsAnd52TsvRows()
    {
        var all = LegacyWsParityController.CatalogAll;
        Assert.Equal(49, all.Count);
        Assert.Equal(3, all.Count(x => x.GapGroup == "THAT_SU_THIEU"));
        Assert.Equal(38, all.Count(x => x.GapGroup is "THAT_SU_THIEU" or "KHONG_DAUVET"));
        Assert.Equal(11, all.Count(x => x.GapGroup == "TABLET"));

        foreach (var item in all)
        {
            Assert.DoesNotContain("idocnet", item.MethodName, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("ecore", item.MethodName, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("idocnet", item.DescriptionVi, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("ecore", item.DescriptionVi, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact]
    public async Task LegacyXlsEndpoints_ShouldReturnCatalogAndRealXlsxAndPdfBinaries()
    {
        await using var host = await MiniHtcTestHost.CreateAsync();

        var catRes = await host.Client.GetAsync("/api/v1/legacy-xls/catalog?page=1&pageSize=20");
        Assert.Equal(HttpStatusCode.OK, catRes.StatusCode);
        using var catDoc = JsonDocument.Parse(await catRes.Content.ReadAsStringAsync());
        Assert.Equal(315, catDoc.RootElement.GetProperty("total").GetInt32());
        Assert.Equal(20, catDoc.RootElement.GetProperty("items").GetArrayLength());

        var firstCode = LegacyXlsTemplateCatalog.All[0].Code;

        var xlsxRes = await host.Client.GetAsync($"/api/v1/legacy-xls/{Uri.EscapeDataString(firstCode)}.xlsx");
        Assert.Equal(HttpStatusCode.OK, xlsxRes.StatusCode);
        var xlsxBytes = await xlsxRes.Content.ReadAsByteArrayAsync();
        Assert.True(xlsxBytes.Length > 100);
        Assert.Equal((byte)'P', xlsxBytes[0]);
        Assert.Equal((byte)'K', xlsxBytes[1]);
        using (var wb = new XLWorkbook(new MemoryStream(xlsxBytes)))
        {
            Assert.True(wb.Worksheets.Count >= 1);
        }

        var pdfRes = await host.Client.GetAsync($"/api/v1/legacy-xls/{Uri.EscapeDataString(firstCode)}.pdf");
        Assert.Equal(HttpStatusCode.OK, pdfRes.StatusCode);
        var pdfBytes = await pdfRes.Content.ReadAsByteArrayAsync();
        Assert.True(pdfBytes.Length > 200);
        Assert.StartsWith("%PDF-", Encoding.ASCII.GetString(pdfBytes, 0, 5));
    }

    [Fact]
    public async Task LegacyWsAndErrorCodeEndpoints_ShouldExecuteRealDbQueriesAndUpdates()
    {
        await using var host = await MiniHtcTestHost.CreateAsync();

        // 493 Error codes
        var errRes = await host.Client.GetAsync("/api/v1/error-codes?page=1&pageSize=25");
        Assert.Equal(HttpStatusCode.OK, errRes.StatusCode);
        using var errDoc = JsonDocument.Parse(await errRes.Content.ReadAsStringAsync());
        Assert.Equal(493, errDoc.RootElement.GetProperty("total").GetInt32());
        Assert.Equal(25, errDoc.RootElement.GetProperty("items").GetArrayLength());

        // WS Catalog
        var wsCatRes = await host.Client.GetAsync("/api/v1/ws/catalog");
        Assert.Equal(HttpStatusCode.OK, wsCatRes.StatusCode);
        using var wsCatDoc = JsonDocument.Parse(await wsCatRes.Content.ReadAsStringAsync());
        Assert.Equal(52, wsCatDoc.RootElement.GetProperty("totalTsvRows").GetInt32());
        Assert.Equal(49, wsCatDoc.RootElement.GetProperty("uniqueCount").GetInt32());

        // #1 Rpt_Vehicle_Service_Frequency_WH
        var freqRes = await host.Client.GetAsync("/api/v1/ws/rpt-vehicle-service-frequency-wh?dealerCode=DL-HN01");
        Assert.Equal(HttpStatusCode.OK, freqRes.StatusCode);
        using var freqDoc = JsonDocument.Parse(await freqRes.Content.ReadAsStringAsync());
        Assert.Equal(1, freqDoc.RootElement.GetProperty("count").GetInt32());
        Assert.Equal(2, freqDoc.RootElement.GetProperty("items")[0].GetProperty("serviceFrequency").GetInt32());

        // #2 Ser_ROWarrantyReport_HTCApproved_ForDealerAuto
        var apprRes = await host.Client.PostAsJsonAsync("/api/v1/ws/rowarrantyreport-htc-approved-auto", new
        {
            approvedBy = "HTC_AUDIT",
            items = new[] { new { rowNo = "ROW-TEST-001", note = "Auto approved in test" } }
        });
        Assert.Equal(HttpStatusCode.OK, apprRes.StatusCode);

        // #3 SysSessionCleanSessionExpired
        var cleanRes = await host.Client.PostAsJsonAsync("/api/v1/ws/sys-session-clean-expired", new { expireHours = 24 });
        Assert.Equal(HttpStatusCode.OK, cleanRes.StatusCode);
        using var cleanDoc = JsonDocument.Parse(await cleanRes.Content.ReadAsStringAsync());
        Assert.Equal(1, cleanDoc.RootElement.GetProperty("cleaned").GetInt32());
        Assert.Equal(1, cleanDoc.RootElement.GetProperty("remaining").GetInt32());

        // Mst_CarModelStd_Add
        var addModelRes = await host.Client.PostAsJsonAsync("/api/v1/ws/mst-car-model-std-add", new
        {
            modelCode = "IONIQ5",
            modelName = "Hyundai Ioniq 5",
            segmentType = "EV"
        });
        Assert.Equal(HttpStatusCode.OK, addModelRes.StatusCode);

        // Tablet revenue & Shell
        var tabRevRes = await host.Client.GetAsync("/api/v1/ws/tab/rpt-ro-revenue-by-dealer?dealerCode=DL-HN01");
        Assert.Equal(HttpStatusCode.OK, tabRevRes.StatusCode);
        using var tabRevDoc = JsonDocument.Parse(await tabRevRes.Content.ReadAsStringAsync());
        Assert.Equal(2200000m, tabRevDoc.RootElement.GetProperty("items")[0].GetProperty("totalRevenue").GetDecimal());

        // Additional WS parity smoke endpoints
        Assert.Equal(HttpStatusCode.OK, (await host.Client.GetAsync("/api/v1/ws/rpt-correct-repair-rate-wh?dealerCode=DL-HN01")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await host.Client.GetAsync("/api/v1/ws/ser-ro-warranty-report-htc-rluu-get-wh?dealerCode=DL-HN01")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await host.Client.GetAsync("/api/v1/ws/dlr-pdi-request-get-wh")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await host.Client.GetAsync("/api/v1/ws/support-ser-app-get-wh")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await host.Client.GetAsync("/api/v1/ws/tab/rpt-ro-revenue-part-shell?dealerCode=DL-HN01")).StatusCode);
    }

    [Fact]
    public async Task WarrantyWave5_FrmHTCSearchWarrantyRegistrationDate_ShouldQueryServiceCars()
    {
        await using var host = await MiniHtcTestHost.CreateAsync(mapWarrantyWave5: true);
        var res = await host.Client.GetAsync("/api/warranty/search-warranty-registration-date?dealerCode=DL-HN01&fullHistory=0");
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);

        using var doc = JsonDocument.Parse(await res.Content.ReadAsStringAsync());
        Assert.True(doc.RootElement.GetProperty("total").GetInt32() >= 1);
        var first = doc.RootElement.GetProperty("items")[0];
        Assert.Equal("DL-HN01", first.GetProperty("dealerCode").GetString());
        Assert.Equal("RLUTESTVIN0000001", first.GetProperty("frameNo").GetString());
        Assert.Equal("2025-03-15", first.GetProperty("warrantyRegistrationDate").GetString());
    }

    [Fact]
    public async Task WarrantyV1_RegistrationDate_Search_Update_And_ExportXlsx_ShouldWorkEndToEnd()
    {
        await using var host = await MiniHtcTestHost.CreateAsync(mapWarrantyWave5: true);

        // 1. GET /api/v1/warranty/registration-date-search with date range & VIN filter
        var searchRes = await host.Client.GetAsync(
            "/api/v1/warranty/registration-date-search?vin=RLUTESTVIN0000001&plateNo=30K-512.10&dealerCode=DL-HN01&fromDate=2025-01-01&toDate=2025-12-31");
        Assert.Equal(HttpStatusCode.OK, searchRes.StatusCode);
        using var searchDoc = JsonDocument.Parse(await searchRes.Content.ReadAsStringAsync());
        Assert.Equal(1, searchDoc.RootElement.GetProperty("total").GetInt32());
        Assert.Equal("2025-03-15", searchDoc.RootElement.GetProperty("items")[0].GetProperty("warrantyRegistrationDate").GetString());

        // 2. POST /api/v1/warranty/registration-date-update (FrmUpdateGrtDate)
        var updRes = await host.Client.PostAsJsonAsync("/api/v1/warranty/registration-date-update", new
        {
            vin = "RLUTESTVIN0000001",
            warrantyRegistrationDate = "2025-06-20",
            dateBuyCar = "2025-06-18",
            reason = "Cập nhật theo biên bản giao xe"
        });
        Assert.Equal(HttpStatusCode.OK, updRes.StatusCode);
        using var updDoc = JsonDocument.Parse(await updRes.Content.ReadAsStringAsync());
        Assert.True(updDoc.RootElement.GetProperty("ok").GetBoolean());
        Assert.Equal("2025-03-15", updDoc.RootElement.GetProperty("previousWarrantyRegistrationDate").GetString());
        Assert.Equal("2025-06-20", updDoc.RootElement.GetProperty("warrantyRegistrationDate").GetString());

        // Verify persisted in DB via search
        var verifyRes = await host.Client.GetAsync(
            "/api/v1/warranty/registration-date-search?vin=RLUTESTVIN0000001&fromDate=2025-06-01&toDate=2025-06-30");
        Assert.Equal(HttpStatusCode.OK, verifyRes.StatusCode);
        using var verifyDoc = JsonDocument.Parse(await verifyRes.Content.ReadAsStringAsync());
        Assert.Equal(1, verifyDoc.RootElement.GetProperty("total").GetInt32());
        Assert.Equal("2025-06-20", verifyDoc.RootElement.GetProperty("items")[0].GetProperty("warrantyRegistrationDate").GetString());

        // 3. GET /api/v1/warranty/registration-date-export.xlsx
        var xlsxRes = await host.Client.GetAsync("/api/v1/warranty/registration-date-export.xlsx?dealerCode=DL-HN01");
        Assert.Equal(HttpStatusCode.OK, xlsxRes.StatusCode);
        var xlsxBytes = await xlsxRes.Content.ReadAsByteArrayAsync();
        Assert.True(xlsxBytes.Length > 100);
        Assert.Equal((byte)'P', xlsxBytes[0]);
        Assert.Equal((byte)'K', xlsxBytes[1]);
        using var wb = new XLWorkbook(new MemoryStream(xlsxBytes));
        Assert.Equal("NgayDKBaoHanh", wb.Worksheet(1).Name);
    }

    [Fact]
    public async Task ReportsLegacyXls_Catalog_ExportXlsx_And_PreviewPdf_ShouldCoverAll255PlusReports()
    {
        Assert.True(LegacyXlsReportCatalog.All.Count >= 255);
        foreach (var mustCode in new[] { "BBGN_NoiGiao", "BaoCaoBLDenHanThanhToan", "Bao_cao_Pivot_back_order", "BOM_vat_tu_toi_thieu", "Bank_BankStatement" })
        {
            var spec = LegacyXlsReportCatalog.Find(mustCode);
            Assert.NotNull(spec);
            Assert.True(spec!.Columns.Count >= 7);
        }

        await using var host = await MiniHtcTestHost.CreateAsync();

        var catRes = await host.Client.GetAsync("/api/v1/reports/legacy-xls?page=1&pageSize=20");
        Assert.Equal(HttpStatusCode.OK, catRes.StatusCode);
        using var catDoc = JsonDocument.Parse(await catRes.Content.ReadAsStringAsync());
        Assert.True(catDoc.RootElement.GetProperty("total").GetInt32() >= 255);
        Assert.True(catDoc.RootElement.GetProperty("items")[0].GetProperty("columns").GetArrayLength() >= 7);

        var xlsxRes = await host.Client.GetAsync("/api/v1/reports/legacy-xls/BBGN_NoiGiao/export.xlsx");
        Assert.Equal(HttpStatusCode.OK, xlsxRes.StatusCode);
        var xlsxBytes = await xlsxRes.Content.ReadAsByteArrayAsync();
        Assert.Equal((byte)'P', xlsxBytes[0]);
        Assert.Equal((byte)'K', xlsxBytes[1]);

        var pdfRes = await host.Client.GetAsync("/api/v1/reports/legacy-xls/Bank_BankStatement/preview-pdf");
        Assert.Equal(HttpStatusCode.OK, pdfRes.StatusCode);
        var pdfBytes = await pdfRes.Content.ReadAsByteArrayAsync();
        Assert.StartsWith("%PDF-", Encoding.ASCII.GetString(pdfBytes, 0, 5));
    }

    [Fact]
    public void SpaAndSchemas_ShouldBePureReactWithZeroStubsAndZeroBrandLeaks()
    {
        var root = FindRepoRoot();

        // 1. Only wwwroot/index.html allowed; zero .cshtml; zero <iframe> in clientapp/src
        var cshtmlFiles = Directory.GetFiles(root, "*.cshtml", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}")
                     && !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}"))
            .ToList();
        Assert.Empty(cshtmlFiles);

        var wwwroot = Path.Combine(root, "wwwroot");
        var htmlFiles = Directory.GetFiles(wwwroot, "*.html", SearchOption.AllDirectories)
            .Select(p => Path.GetRelativePath(wwwroot, p).Replace('\\', '/'))
            .ToList();
        Assert.Equal(new[] { "index.html" }, htmlFiles);

        var srcDir = Path.Combine(root, "clientapp", "src");
        foreach (var file in Directory.GetFiles(srcDir, "*.*", SearchOption.AllDirectories))
        {
            var content = File.ReadAllText(file);
            Assert.DoesNotContain("<iframe", content, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("idocnet", content, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("ecore", content, StringComparison.OrdinalIgnoreCase);
        }

        // 2. parity-meta.json: FrmHTCSearchWarrantyRegistrationDate present & zero <=4-col screens
        var parityMetaPath = Path.Combine(wwwroot, "parity", "parity-meta.json");
        using var parityDoc = JsonDocument.Parse(File.ReadAllText(parityMetaPath));
        var screens = parityDoc.RootElement.EnumerateArray().ToList();
        Assert.Contains(screens, s =>
            s.GetProperty("screenCode").GetString() == "frmhtcsearchwarrantyregistrationdate"
            && s.GetProperty("columns").GetArrayLength() >= 12);

        foreach (var s in screens)
        {
            Assert.True(s.GetProperty("columns").GetArrayLength() >= 5,
                $"Screen {s.GetProperty("screenCode").GetString()} has <=4 columns");
            Assert.True(s.GetProperty("gridColumns").GetArrayLength() >= 5,
                $"Screen {s.GetProperty("screenCode").GetString()} has <=4 gridColumns");
        }

        // 3. legacy-schemas.json: war_htc_search_reg_date.html, DlvMinutes (53+ cols), BGHS (14+ cols) & zero 0-col screens
        var schemasPath = Path.Combine(wwwroot, "legacy-schemas.json");
        using var schemasDoc = JsonDocument.Parse(File.ReadAllText(schemasPath));
        Assert.True(schemasDoc.RootElement.TryGetProperty("war_htc_search_reg_date.html", out var warNode));
        Assert.True(warNode.GetProperty("tables")[0].GetProperty("columns").GetArrayLength() >= 12);
        Assert.True(schemasDoc.RootElement.TryGetProperty("sales_dealer_mng_dlv_minutes.html", out var dlvNode));
        Assert.True(dlvNode.GetProperty("tables")[0].GetProperty("columns").GetArrayLength() >= 53);
        Assert.True(schemasDoc.RootElement.TryGetProperty("dochandover.html", out var bghsNode));
        Assert.True(bghsNode.GetProperty("tables")[0].GetProperty("columns").GetArrayLength() >= 60);

        Assert.Contains(screens, s =>
            s.GetProperty("screenCode").GetString() == "frmdealermngdlvminutes"
            && s.GetProperty("columns").GetArrayLength() >= 53);
        Assert.Contains(screens, s =>
            s.GetProperty("screenCode").GetString() == "frmquanlybienbanbghs"
            && s.GetProperty("columns").GetArrayLength() >= 14);

        foreach (var prop in schemasDoc.RootElement.EnumerateObject())
        {
            var colCount = prop.Value.GetProperty("tables")[0].GetProperty("columns").GetArrayLength();
            Assert.True(colCount > 0, $"Legacy schema {prop.Name} still has 0 columns");
        }

        // 4. MiniHTC.csproj must keep PdfSharpCore 1.3.65 and NEVER QuestPDF + mobile CSS standard
        var csproj = File.ReadAllText(Path.Combine(root, "MiniHTC.csproj"));
        Assert.Contains("PdfSharpCore", csproj);
        Assert.DoesNotContain("QuestPDF", csproj, StringComparison.OrdinalIgnoreCase);

        var styles = File.ReadAllText(Path.Combine(srcDir, "styles.css"));
        Assert.Contains(".htc-hamburger", styles);
        Assert.Contains("max-width: 1024px", styles);
        Assert.Contains("max-width: 768px", styles);
    }
}

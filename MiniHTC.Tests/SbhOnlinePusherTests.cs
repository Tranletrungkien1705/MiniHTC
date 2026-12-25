using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using MiniHTC.Data;
using MiniHTC.Models;
using MiniHTC.Modules.Legacy;
using Xunit;

namespace MiniHTC.Tests;

/// <summary>Đẩy sổ bảo hành online theo `RePush_SBHOnline` (2010.HTC Biz.HTC.WH.hkt.cs:5860).</summary>
public sealed class SbhOnlinePusherTests : IAsyncLifetime
{
    private static readonly Guid Org = TenantContext.DefaultOrgId;
    private readonly SqliteConnection _cn = new("DataSource=:memory:");
    private AppDbContext _db = null!;

    private sealed class FakeSbh(params string[] replies) : HttpMessageHandler
    {
        public List<(string Path, string? Token, JsonElement Body)> Calls { get; } = [];
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage req, CancellationToken ct)
        {
            var body = JsonDocument.Parse(await req.Content!.ReadAsStringAsync(ct)).RootElement;
            Calls.Add((req.RequestUri!.AbsolutePath, req.Headers.GetValues("token-code").Single(), body));
            return new(HttpStatusCode.OK) { Content = new StringContent(replies[Calls.Count - 1], Encoding.UTF8, "application/json") };
        }
    }

    public async Task InitializeAsync()
    {
        await _cn.OpenAsync();
        _db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(_cn).Options);
        await _db.Database.EnsureCreatedAsync();
        var deal = new DealerDeal { OrgId = Org, DealNo = "DL0001", DealerCode = "D01", CustomerCodeBuyer = "KH01" };
        _db.DealerDeals.Add(deal);
        await _db.SaveChangesAsync();
        _db.AddRange(
            new DealerDealDetail { OrgId = Org, DealId = deal.Id, CarId = "CAR1", PlateNo = "30A-1", DeliveryDate = new(2026, 1, 2), WarrantyExpiresDate = new(2031, 1, 2) },
            new Dealer { OrgId = Org, DealerCode = "D01", DealerName = "Đại lý Một" },
            new DealerCustomer { OrgId = Org, CustomerCode = "KH01", FullName = "Khách Thử", Address = "Số 1", PhoneNo = "0900", ProvinceCode = "HN", DistrictCode = "CG" },
            new MstProvince { OrgId = Org, ProvinceCode = "HN", ProvinceName = "Hà Nội" },
            new MstDistrict { OrgId = Org, ProvinceCode = "HN", DistrictCode = "CG", DistrictName = "Cầu Giấy" },
            new CarModelStd { OrgId = Org, ModelCode = "M1", ModelName = "Accent" },
            new CarVinMaster { OrgId = Org, VIN = "VIN1", ModelCode = "M1", EngineNo = "ENG1" },
            new SbhOnline { OrgId = Org, VIN = "VIN1", CarId = "CAR1", DealNo = "DL0001", WarrantyExpiresDate = new(2031, 1, 2) });
        await _db.SaveChangesAsync();
    }

    public async Task DisposeAsync() { await _db.DisposeAsync(); await _cn.DisposeAsync(); }

    private async Task<SbhPushResult> PushAsync(HttpMessageHandler sbh, bool configured = true)
    {
        var cfg = new ConfigurationBuilder().AddInMemoryCollection(configured
            ? new Dictionary<string, string?> { ["SBHONLINE_API_URL"] = "https://sbh.example.invalid/", ["SBHONLINE_TOKEN"] = "khoa-thu" }
            : new Dictionary<string, string?>()).Build();
        using var http = new HttpClient(sbh);
        return await SbhOnlinePusher.PushAsync(_db, Org, "test", await _db.SbhOnlines.ToListAsync(), http, cfg);
    }

    [Fact]
    public async Task FirstPush_CreatesPartnerThenCar_AndRepushUpdatesBoth()
    {
        var first = new FakeSbh("""{"result":{"code":0,"data":{"fleet_owner_id":71}}}""", """{"result":{"code":0,"data":{"fleet_vehicle_id":"82"}}}""");
        Assert.Null((await PushAsync(first)).Error);
        Assert.Equal(new[] { "/api/v1/fleet-owner/create", "/api/v1/fleet-vehicle/create" }, first.Calls.Select(c => c.Path));
        Assert.All(first.Calls, c => Assert.Equal("khoa-thu", c.Token));
        var partner = first.Calls[0].Body;
        Assert.Equal("Khách Thử", partner.GetProperty("partner_name").GetString());
        Assert.Equal("Cầu Giấy", partner.GetProperty("partner_street2").GetString());
        Assert.Equal("Hà Nội", partner.GetProperty("partner_city").GetString());
        var fleet = first.Calls[1].Body;
        Assert.Equal("71", fleet.GetProperty("partner_id").GetString());
        Assert.Equal("VIN1", fleet.GetProperty("fleet_chassis_number").GetString());
        Assert.Equal("Accent", fleet.GetProperty("fleet_model").GetString());
        Assert.Equal("2031-01-02 00:00:00", fleet.GetProperty("fleet_warranty_expiration_date").GetString());
        Assert.Equal("71", (await _db.DealerDeals.SingleAsync()).SBHOnlinePartnerId);
        Assert.Equal("82", (await _db.DealerDealDetails.SingleAsync()).SBHOnlineCarId);
        Assert.Equal("Posted", (await _db.SbhOnlines.SingleAsync()).PostStatus);

        var again = new FakeSbh("""{"result":{"code":0}}""", """{"result":{"code":0}}""");
        Assert.Null((await PushAsync(again)).Error);
        Assert.Equal(new[] { "/api/v1/fleet-owner/update", "/api/v1/fleet-vehicle/update" }, again.Calls.Select(c => c.Path));
        Assert.Equal(71, again.Calls[0].Body.GetProperty("partner_id").GetInt32());
        Assert.Equal(82, again.Calls[1].Body.GetProperty("fleet_id").GetInt32());
        Assert.Equal(2, (await _db.SbhOnlines.SingleAsync()).PushCount);
    }

    [Fact]
    public async Task CodeMinusOne_StopsWithoutPosting_ButKeepsPartnerIdAndLog()
    {
        var sbh = new FakeSbh("""{"result":{"code":0,"data":{"fleet_owner_id":71}}}""", """{"result":{"code":-1,"error":"Trùng số khung"}}""");
        var result = await PushAsync(sbh);
        Assert.Equal(502, result.Status);
        Assert.Contains("Trùng số khung", result.Error);
        await AssertNotPosted();
        Assert.Equal("71", (await _db.DealerDeals.AsNoTracking().SingleAsync()).SBHOnlinePartnerId);
        Assert.Equal(new[] { "0", "Trùng số khung" }, await _db.SbhOnlineApiLogs.OrderBy(x => x.Id).Select(x => x.ErrCode).ToListAsync());
    }

    [Fact]
    public async Task MissingConfigOrWarrantyDate_BlocksBeforeAnyCall()
    {
        var sbh = new FakeSbh();
        Assert.Equal(503, (await PushAsync(sbh, configured: false)).Status);

        (await _db.DealerDealDetails.SingleAsync()).WarrantyExpiresDate = null;
        (await _db.SbhOnlines.SingleAsync()).WarrantyExpiresDate = null;
        await _db.SaveChangesAsync();
        Assert.Equal(400, (await PushAsync(sbh)).Status);

        Assert.Empty(sbh.Calls);
        await AssertNotPosted();
    }

    private async Task AssertNotPosted()
    {
        var row = await _db.SbhOnlines.AsNoTracking().SingleAsync();
        Assert.Equal(("Pending", 0), (row.PostStatus, row.PushCount));
        Assert.Empty(await _db.SbhOnlinePushHistories.ToListAsync());
    }
}

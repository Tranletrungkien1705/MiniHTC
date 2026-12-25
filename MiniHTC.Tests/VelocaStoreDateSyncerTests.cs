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

/// <summary>Đồng bộ ngày xuất kho sang Veloca theo `FrmDongBoNgayXuatKho.cs:230-340` (2010.HTC).</summary>
public sealed class VelocaStoreDateSyncerTests : IAsyncLifetime
{
    private static readonly Guid Org = TenantContext.DefaultOrgId;
    private static readonly Guid OtherOrg = Guid.Parse("00000000-0000-0000-0000-0000000000ff");
    private readonly SqliteConnection _cn = new("DataSource=:memory:");
    private AppDbContext _db = null!;

    /// <summary>Mỗi phần tử là nội dung trả về của một lượt gọi; null là rớt kết nối.</summary>
    private sealed class FakeVeloca(params string?[] replies) : HttpMessageHandler
    {
        public List<Uri> Calls { get; } = [];
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage req, CancellationToken ct)
        {
            Assert.Equal(HttpMethod.Get, req.Method);
            Calls.Add(req.RequestUri!);
            var reply = replies[Calls.Count - 1] ?? throw new HttpRequestException("rớt kết nối");
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(reply, Encoding.UTF8, "application/json") });
        }
    }

    public async Task InitializeAsync()
    {
        await _cn.OpenAsync();
        _db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(_cn).Options);
        await _db.Database.EnsureCreatedAsync();
    }

    public async Task DisposeAsync() { await _db.DisposeAsync(); await _cn.DisposeAsync(); }

    private async Task SeedAsync(int count, Guid org)
    {
        // Độ dài VIN 17 và GPS ID 15 như dữ liệu thật để kiểm luôn giới hạn độ dài URL của lô 500 dòng.
        for (var i = 1; i <= count; i++)
            _db.GpsInstalls.Add(new GpsInstall { OrgId = org, Vin = $"VIN{i:D14}", GpsNo = $"{i:D15}", DateActive = new(2026, 9, 1, 8, 30, 0) });
        await _db.SaveChangesAsync();
    }

    private async Task<VelocaStoreDateResult> RunAsync(HttpMessageHandler veloca, string? url = "https://veloca.example.invalid/api/")
    {
        var cfg = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["VELOCA_API_URL"] = url }).Build();
        using var http = new HttpClient(veloca);
        return await VelocaStoreDateSyncer.RunAsync(_db, Org, http, cfg);
    }

    private static JsonElement InfoOf(Uri uri)
    {
        var info = uri.Query.TrimStart('?').Split('&').Single(p => p.StartsWith("iInfo="))["iInfo=".Length..];
        return JsonDocument.Parse(Uri.UnescapeDataString(info)).RootElement;
    }

    private Task<int> SyncedInDbAsync(Guid org) => _db.GpsInstalls.AsNoTracking().CountAsync(x => x.OrgId == org && x.SyncStatus == "Synced" && x.SyncedAt != null);

    [Fact]
    public async Task Sends500PerBatch_AndMarksOnlyOwnOrg()
    {
        await SeedAsync(501, Org);
        await SeedAsync(1, OtherOrg);
        var veloca = new FakeVeloca("""{"Status":200,"Exception":null,"Data":null}""", """{"Status":"OK"}""");

        var result = await RunAsync(veloca);

        Assert.Null(result.Error);
        Assert.Equal((200, 501), (result.Status, result.Synced));
        Assert.Empty(result.Failed);
        Assert.Equal(new[] { 500, 1 }, veloca.Calls.Select(c => InfoOf(c).GetArrayLength()));
        Assert.All(veloca.Calls, c => Assert.Equal("/api/DMSUpdateDateStore", c.AbsolutePath));
        Assert.EndsWith("&iDMSKey=", veloca.Calls[0].Query);
        Assert.Equal("""{"GPSNo":"000000000000501","VIN":"VIN00000000000501","DateActive":"2026-09-01"}""", InfoOf(veloca.Calls[1])[0].GetRawText());
        Assert.Equal(501, await SyncedInDbAsync(Org));
        Assert.Equal(0, await SyncedInDbAsync(OtherOrg));
    }

    [Fact]
    public async Task RejectedBatch_IsReturnedAndStaysPending_NextBatchStillSent()
    {
        await SeedAsync(502, Org);
        var result = await RunAsync(new FakeVeloca("""{"Status":500,"Exception":"loi"}""", """{"Status":200}"""));

        Assert.Equal((502, 2, 500), (result.Status, result.Synced, result.Failed.Count));
        Assert.Contains("không đồng bộ thành công", result.Error);
        Assert.Equal(2, await SyncedInDbAsync(Org));
        Assert.Equal("VIN00000000000001", result.Failed[0].Vin);
    }

    [Fact]
    public async Task LostConnection_StopsRun_KeepsBatchesAlreadyAccepted()
    {
        await SeedAsync(1001, Org);
        var veloca = new FakeVeloca("""{"Status":200}""", null);

        var result = await RunAsync(veloca);

        Assert.Equal((502, 500, 501), (result.Status, result.Synced, result.Failed.Count));
        Assert.Equal(2, veloca.Calls.Count);
        Assert.Equal(500, await SyncedInDbAsync(Org));
    }

    [Fact]
    public async Task NothingPendingOrMissingConfig_BlocksBeforeAnyCall()
    {
        var veloca = new FakeVeloca();
        Assert.Equal(400, (await RunAsync(veloca)).Status);

        await SeedAsync(1, Org);
        Assert.Equal(503, (await RunAsync(veloca, url: null)).Status);
        Assert.Empty(veloca.Calls);
        Assert.Equal(0, await SyncedInDbAsync(Org));
    }
}

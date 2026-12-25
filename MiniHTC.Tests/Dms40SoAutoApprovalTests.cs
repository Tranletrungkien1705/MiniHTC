using System.Net;
using System.Text;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using MiniHTC.Data;
using MiniHTC.Models;
using MiniHTC.Modules.Legacy;
using Xunit;

namespace MiniHTC.Tests;

/// <summary>Duyệt tự động đơn gốc theo `DMS40_Ord_SalesOrderRoot_ApprAuto_New20210522` (2010.HTC BizHTC.Order.cs:28).</summary>
public sealed class Dms40SoAutoApprovalTests : IAsyncLifetime
{
    private static readonly Guid Org = TenantContext.DefaultOrgId;
    private static readonly DateTime Now = new(2026, 6, 7, 9, 0, 0);
    private readonly SqliteConnection _cn = new("DataSource=:memory:");
    private AppDbContext _db = null!;

    public async Task InitializeAsync()
    {
        await _cn.OpenAsync();
        _db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(_cn).Options);
        await _db.Database.EnsureCreatedAsync();
        _db.AddRange(
            new Dealer { OrgId = Org, DealerCode = "D01", FlagActive = "1", FlagDirect = "0", FlagAutoSOAppr = "1", BUCode = "HTC.D01" },
            new Dealer { OrgId = Org, DealerCode = "D02", FlagActive = "1", FlagDirect = "0", FlagAutoSOAppr = "0", BUCode = "HTC.D02" },
            new CarSpec { OrgId = Org, SpecCode = "S1", ModelCode = "M1" },
            new MstCarColor { OrgId = Org, ModelCode = "M1", ColorCode = "RED" });
        await _db.SaveChangesAsync();
    }

    public async Task DisposeAsync() { await _db.DisposeAsync(); await _cn.DisposeAsync(); }

    private async Task AddRootAsync(string code, string dealer, string status, DateTime saved, int qty)
    {
        var root = new Dms40SoRoot { OrgId = Org, SORCode = code, SOType = "P", DealerCode = dealer, Status = status, CreatedAt = saved };
        _db.Dms40SoRoots.Add(root);
        await _db.SaveChangesAsync();
        _db.Dms40SoRootDetails.Add(new Dms40SoRootDetail { OrgId = Org, SoRootId = root.Id, ModelCode = "M1", SpecCode = "S1", ColorCode = "RED", RequestedQuantity = qty, UnitPriceInit = 500m });
        await _db.SaveChangesAsync();
    }

    /// <summary>Trả lời theo định dạng `ConvertUtils.DataSet2Array` bọc trong ArrayOfAnyType.</summary>
    private sealed class FakeSoap(int factoryQty, int kitQty) : HttpMessageHandler
    {
        public List<string> Bodies { get; } = [];
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage req, CancellationToken ct)
        {
            var body = await req.Content!.ReadAsStringAsync(ct);
            Bodies.Add(body);
            var factory = body.Contains("Rpt_Mnf_VIN_OnlineForDMS");
            var op = factory ? "Rpt_Mnf_VIN_OnlineForDMS" : "Rpt_CKDKitStockInformation_ForDMS_OS";
            static string Arr(params string[] xs) => string.Concat(xs.Select(x => $"<anyType>{x}</anyType>"));
            var (table, cols, row) = factory
                ? ("Rpt_Mnf_VIN_OnlineForDMS", Arr("SpecCode", "ModelCode", "ColorCode", "QtyMnf"), Arr("S1", "M1", "RED", factoryQty.ToString()))
                : ("Rpt_CKDKitStockInformation", Arr("ModelCode", "SpecCode", "QtyRoot"), Arr("M1", "S1", kitQty.ToString()));
            var result = Arr("c_K_DS", Arr("c_K_DT_SysInfo", table), Arr("Tid", "ErrorCode"), Arr(Arr("t", "0")), cols, Arr(row));
            return new(HttpStatusCode.OK)
            {
                Content = new StringContent("<soap:Envelope xmlns:soap=\"http://schemas.xmlsoap.org/soap/envelope/\"><soap:Body>"
                    + $"<{op}Response xmlns=\"http://tempuri.org/\"><{op}Result>{result}</{op}Result></{op}Response></soap:Body></soap:Envelope>", Encoding.UTF8, "text/xml"),
            };
        }
    }

    private async Task<SoAutoResult> RunAsync(string rule, HttpMessageHandler soap, bool configured = true)
    {
        string[] keys = ["NM_WS_URL", "NM_WS_USER", "NM_WS_PASSWORD", "WMS_WS_URL", "WMS_WS_USER", "WMS_WS_PASSWORD"];
        var cfg = new ConfigurationBuilder().AddInMemoryCollection(configured
            ? keys.ToDictionary(k => k, k => (string?)(k.EndsWith("URL") ? "https://ws.example.invalid/a.asmx" : "thu"))
            : new Dictionary<string, string?>()).Build();
        using var http = new HttpClient(soap);
        return await Dms40SoAutoApproval.RunAsync(_db, Org, "test", rule, http, cfg, Now);
    }

    private static SoDemandLine Need(string dealer, int qty, int day, string color = "RED") => new()
        { SorCode = $"SOR-{dealer}-{day}", DealerCode = dealer, ModelCode = "M1", SpecCode = "S1", ColorCode = color, LudTime = new(2026, 5, day), QtyInit = qty };

    [Fact]
    public void Shortage_FloorThenProportionThenRoundRobin()
    {
        // Cầu 6 + 3 + 1 = 10, cung 7. Suất tối thiểu: mỗi đại lý 1, còn cung 4, cầu 5 + 2 + 0.
        // Tỉ lệ 4/7: floor(2,857) = 2 và floor(1,143) = 1, còn cung 1, cầu 3 + 1.
        // Tính lại 1/4: floor(0,75) = 0, floor(0,25) = 0 nên không chia tiếp; dư 1 như nguồn.
        SoDemandLine[] d = [Need("A", 6, 10), Need("B", 3, 11), Need("C", 1, 12)];
        var alloc = new Dms40SoAutoAllocator(d, new(), []);
        alloc.AllocateSupply1([new("M1", "S1", "RED", 7)]);
        Assert.Equal(new[] { 3, 2, 1 }, d.Select(x => x.QtyProcess1));
        Assert.Equal(3, alloc.NewFloors.Count);
    }

    [Fact]
    public void Shortage_RespectsCapAndFloorAlreadyGivenThisMonth()
    {
        // A đã có suất tối thiểu trong tháng, chỉ còn được duyệt 2. Cung 6, cầu 8 + 4.
        // Suất tối thiểu: B 1 (cung 5, cầu 8 + 3). Tỉ lệ 5/11: A floor(3,636) = 3 bị chặn còn 2; B floor(1,364) = 1.
        // Còn cung 2, cầu 6 + 2; tỉ lệ 2/8: A đã chạm mức, B floor(0,5) = 0.
        SoDemandLine[] d = [Need("A", 8, 10), Need("B", 4, 11)];
        var alloc = new Dms40SoAutoAllocator(d, new() { [("A", "M1")] = 2 }, [("A", "S1")]);
        alloc.AllocateSupply1([new("M1", "S1", "RED", 6)]);
        Assert.Equal(new[] { 2, 2 }, d.Select(x => x.QtyProcess1));
        Assert.Equal(("B", "S1"), Assert.Single(alloc.NewFloors));
    }

    [Fact]
    public void Round2_IgnoresColor_AndEnoughSupplyFillsAll()
    {
        SoDemandLine[] d = [Need("A", 2, 10, "RED"), Need("A", 1, 11, "BLUE")];
        new Dms40SoAutoAllocator(d, new(), []).AllocateSupply2([new("M1", "S1", null, 5)]);
        Assert.Equal(new[] { 2, 1 }, d.Select(x => x.QtyProcess2));
        Assert.Equal(3, Dms40SoAutoAllocator.Supply2Qty(-2, 5));
        Assert.Equal(0, Dms40SoAutoAllocator.Supply2Qty(-6, 5));
        Assert.Equal(5, Dms40SoAutoAllocator.Supply2Qty(4, 5));
    }

    [Fact]
    public void Rule3_FillsUpToCap_LargestColorFirst()
    {
        SoDemandLine[] d = [Need("A", 2, 10, "BLUE"), Need("A", 5, 11, "RED"), Need("B", 4, 12)];
        new Dms40SoAutoAllocator(d, new() { [("A", "M1")] = 6 }, []).AllocateByCap();
        Assert.Equal(new[] { 1, 5, 0 }, d.Select(x => x.QtyProcess3));
    }

    [Fact]
    public void QtyCanAppr_UsesMonthsSinceFirstDeal()
    {
        // Bán lẻ đầu tiên 10/02 nên tính 3 tháng 03, 04, 05: 12 xe, bình quân 4. Tồn 6 = 1,5 tháng. (2 − 1,5) × 4 = 2.
        var sales = Enumerable.Repeat(new DateTime(2026, 3, 1), 5).Concat(Enumerable.Repeat(new DateTime(2026, 5, 31), 7))
            .Append(new(2026, 2, 28)).Append(new(2026, 6, 1));
        Assert.Equal(2, Dms40SoAutoAllocator.QtyCanAppr(Now, new(2026, 2, 10), 6, 2, sales));
        Assert.Equal(0, Dms40SoAutoAllocator.QtyCanAppr(Now, new(2026, 5, 10), 0, 2, []));
    }

    [Fact]
    public void WindowAndApprovedDate_FollowRule()
    {
        Assert.Equal((new DateTime(2026, 5, 6), new DateTime(2026, 6, 6)), Dms40SoAutoAllocator.Window("Rule1", Now));
        Assert.Equal((new DateTime(2026, 4, 6), new DateTime(2026, 5, 6)), Dms40SoAutoAllocator.Window("Rule3", Now));
        Assert.Equal(new[] { 8, 18, 5, 5 }, new[] { "Rule1", "Rule2", "Rule2A", "Rule3" }.Select(r => Dms40SoAutoAllocator.ApprovedDate(r, Now).Day));
        Assert.Equal("SOR1.02", Dms40SoAutoApproval.NextSoCode("SOR1", ["SOR1.01"]));
        Assert.Equal("SOR1.01.TCG", Dms40SoAutoApproval.NextSoCode("SOR1.TCG", []));
    }

    [Fact]
    public async Task Rule1_CreatesOrderCarsAndDeal_KeepsRootOpenUntilFull()
    {
        await AddRootAsync("SOR1", "D01", "P", new(2026, 5, 20), 5);
        await AddRootAsync("SOR2", "D02", "P", new(2026, 5, 21), 2);   // đại lý không bật duyệt tự động
        var soap = new FakeSoap(factoryQty: 2, kitQty: 1);

        var run = await RunAsync("Rule1", soap);

        Assert.Null(run.Error);
        Assert.Equal(new[] { "SOR1.01" }, run.Codes);
        Assert.Equal(2, soap.Bodies.Count);
        var so = await _db.SalesOrders.AsNoTracking().SingleAsync();
        Assert.Equal("A2", so.Status);
        Assert.Equal("SOR1", so.SORCode);
        Assert.Equal(new DateTime(2026, 6, 8), so.ApprovedDate);
        // Vòng 1 được 2 xe nhà máy; vòng 2: 1 bộ linh kiện cho 3 xe còn thiếu, đại lý đã có suất tối thiểu, tỉ lệ 1/3 × 3 = 1.
        Assert.Equal(3, (await _db.SalesOrderLines.AsNoTracking().SingleAsync()).ApprovedQuantity);
        Assert.Equal(3, await _db.CarVinMasters.CountAsync(c => c.SOCode == "SOR1.01" && c.DealerCode == "D01"));
        Assert.Equal(3, await _db.DealerDealDetails.CountAsync());
        Assert.Equal(new[] { "A", "A" }, await _db.Dms40SoRoots.AsNoTracking().OrderBy(r => r.SORCode).Select(r => r.Status).ToListAsync());

        // Lượt sau: 3 xe đã đặt chưa có VIN trừ vào cung (5 − 3 = 2) vừa đủ 2 xe còn thiếu nên đóng đơn gốc.
        _db.ChangeTracker.Clear();
        var again = await RunAsync("Rule2", new FakeSoap(factoryQty: 5, kitQty: 0));
        Assert.Equal(new[] { "SOR1.02" }, again.Codes);
        Assert.Equal("F", (await _db.Dms40SoRoots.AsNoTracking().SingleAsync(r => r.SORCode == "SOR1")).Status);
    }

    [Fact]
    public async Task Blocked_WhenNotConfigured_OrRootNotApproved_ChangesNothing()
    {
        await AddRootAsync("SOR1", "D01", "P", new(2026, 5, 20), 5);
        var soap = new FakeSoap(5, 0);
        Assert.Equal(503, (await RunAsync("Rule1", soap, configured: false)).Status);
        Assert.Empty(soap.Bodies);

        var run = await RunAsync("Rule2", soap);   // Rule2 không tự duyệt đơn gốc
        Assert.Equal(400, run.Status);
        Assert.Contains("SOR1", run.Error);
        Assert.Equal(0, await _db.SalesOrders.CountAsync());
        Assert.Equal(0, await _db.Dms40SoRootApprovals.CountAsync());
        Assert.Equal("P", (await _db.Dms40SoRoots.AsNoTracking().SingleAsync()).Status);
    }

    [Fact]
    public async Task RuleCancel_FinishesOldApprovedRootsOnly()
    {
        await AddRootAsync("OLD", "D01", "A", new(2026, 4, 20), 1);
        await AddRootAsync("NEW", "D01", "A", new(2026, 5, 20), 1);
        var run = await RunAsync("RuleCancel", new FakeSoap(0, 0), configured: false);
        Assert.Equal(new[] { "OLD" }, run.Codes);
        Assert.Equal(new[] { "A", "F" }, await _db.Dms40SoRoots.AsNoTracking().OrderBy(r => r.SORCode).Select(r => r.Status).ToListAsync());

        await AddRootAsync("OLD2", "D01", "P", new(2026, 4, 21), 1);
        Assert.Equal(400, (await RunAsync("RuleCancel", new FakeSoap(0, 0))).Status);
    }
}

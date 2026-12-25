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

/// <summary>Dòng chi tiết kế hoạch HTMV: xe trên đường, mua ngang, bán lẻ và xe CBU, tính tay theo `Ord_OrderPlan_HTMV_Create` (2010.HTC zTemp.0.30.Order.cs:9460).</summary>
public sealed class OrderPlanHtmvDealerStockTests : IAsyncLifetime
{
    private static readonly Guid Org = TenantContext.DefaultOrgId;
    private static readonly DateTime Now = new(2026, 6, 10, 9, 0, 0);
    private static readonly DateTime Yesterday = new(2026, 6, 9);
    private readonly SqliteConnection _cn = new("DataSource=:memory:");
    private AppDbContext _db = null!;

    public async Task InitializeAsync()
    {
        await _cn.OpenAsync();
        _db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(_cn).Options);
        await _db.Database.EnsureCreatedAsync();
        _db.AddRange(
            new Dealer { OrgId = Org, DealerCode = "D01", DealerName = "Một", FlagActive = "1", FlagDirect = "0" },
            new Dealer { OrgId = Org, DealerCode = "D02", DealerName = "Hai", FlagActive = "1", FlagDirect = "0" },
            new CarSpec { OrgId = Org, ModelCode = "M1", SpecCode = "S1", AssemblyStatus = "CKD" },
            new CarSpec { OrgId = Org, ModelCode = "M2", SpecCode = "S2", AssemblyStatus = "CBU" });
        var so = new SalesOrder { OrgId = Org, SoCode = "SO1", DealerCode = "D01" };
        _db.SalesOrders.Add(so);
        await _db.SaveChangesAsync();
        _db.AddRange(
            new SalesOrderLine { OrgId = Org, SalesOrderId = so.Id, ModelCode = "M1", SpecCode = "S1", ColorCode = "RED", ApprovedDate = Yesterday },
            new SalesOrderLine { OrgId = Org, SalesOrderId = so.Id, ModelCode = "M2", SpecCode = "S2", ColorCode = "RED", ApprovedDate = Yesterday });
        await _db.SaveChangesAsync();
    }

    public async Task DisposeAsync() { await _db.DisposeAsync(); await _cn.DisposeAsync(); }

    private static CarVinMaster Order(string carId, string vin = "", string model = "M1", string spec = "S1") => new()
    {
        OrgId = Org, CarId = carId, VIN = vin, SOCode = "SO1", DealerCode = "D01", ModelCode = model, SpecCode = spec, RootSpec = spec, ActualSpec = spec,
        ColorCode = "RED", DeliveryStatus = "P", FlagActive = "1", FlagEarlyCancel = "0", MapVINDate = vin == "" ? null : Yesterday
    };

    private static CarVinMaster Stock(string vin, DateTime? checkedAt) =>
        new() { OrgId = Org, VIN = vin, ModelCode = "M1", SpecCode = "S1", ActualSpec = "S1", ColorCode = "RED", CQStartDate = checkedAt };

    private async Task AddDealAsync(string carId, string seller, string? buyer, string init, DateTime? delivered)
    {
        var deal = new DealerDeal { OrgId = Org, DealNo = $"{carId}.{seller}.{buyer}", DealerCode = seller, DealerCodeBuyer = buyer, FlagInitDeal = init };
        _db.DealerDeals.Add(deal);
        await _db.SaveChangesAsync();
        _db.DealerDealDetails.Add(new DealerDealDetail { OrgId = Org, DealId = deal.Id, CarId = carId, DeliveryDate = delivered });
        await _db.SaveChangesAsync();
    }

    /// <summary>Hệ thống nhà máy giả: mỗi dòng là (số đơn, số đã duyệt) của M1/S1/RED.</summary>
    private sealed class FakeFactory(params (string No, string Qty)[] rows) : HttpMessageHandler
    {
        public List<string> Bodies { get; } = [];
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage req, CancellationToken ct)
        {
            Bodies.Add(await req.Content!.ReadAsStringAsync(ct));
            static string Arr(params string[] xs) => string.Concat(xs.Select(x => $"<anyType>{x}</anyType>"));
            const string op = "MMS_Rpt_Statistic_MnfPlOrder";
            var result = Arr("c_K_DS", Arr("c_K_DT_SysInfo", op), Arr("Tid", "ErrorCode"), Arr(Arr("t", "0")),
                Arr("OrderNo", "ModelCode", "ColorCode", "SpecCode", "QtyApprMonthN0"), Arr(rows.Select(r => Arr(r.No, "M1", "RED", "S1", r.Qty)).ToArray()));
            return new(HttpStatusCode.OK)
            {
                Content = new StringContent("<soap:Envelope xmlns:soap=\"http://schemas.xmlsoap.org/soap/envelope/\"><soap:Body>"
                    + $"<{op}Response xmlns=\"http://tempuri.org/\"><{op}Result>{result}</{op}Result></{op}Response></soap:Body></soap:Envelope>", Encoding.UTF8, "text/xml"),
            };
        }
    }

    private async Task<OrderPlanHtmvResult> CreateAsync(HttpMessageHandler factory)
    {
        var cfg = new ConfigurationBuilder().AddInMemoryCollection(
            new Dictionary<string, string?> { ["NM_WS_URL"] = "https://ws.example.invalid/a.asmx", ["NM_WS_USER"] = "thu", ["NM_WS_PASSWORD"] = "thu" }).Build();
        using var http = new HttpClient(factory);
        return await OrderPlanHtmvGenerator.RunAsync(_db, Org, "test", "1", http, cfg, Now);
    }

    [Fact]
    public async Task Create_ComputesEveryQuantityUpToYesterday()
    {
        _db.CarVinMasters.AddRange(
            Order("C1"), Order("C2"),                       // chờ VIN, CKD: B/O đã xác nhận = 2
            Order("C3", model: "M2", spec: "S2"),           // chờ VIN nhưng CBU: không tính
            Order("C4", "V4"),                              // đã map VIN, chưa xuất: tồn đại lý 1
            Order("C5", "V5"), Order("C6", "V6"), Order("C7", "V7"),
            Stock("V8", Yesterday), Stock("V9", Yesterday), // tồn kho HTC = 2
            Stock("V10", Now.Date),                         // đăng ký kiểm tra hôm nay: chưa tính
            Stock("V11", null));
        var delivery = new DeliveryOrder { OrgId = Org, DoNo = "DO1", DealerCode = "D01" };
        _db.DeliveryOrders.Add(delivery);
        await _db.SaveChangesAsync();
        foreach (var n in new[] { "5", "6", "7" })
            _db.DeliveryOrderCars.Add(new DeliveryOrderCar { OrgId = Org, DoId = delivery.Id, CarId = "C" + n, Vin = "V" + n, ConfirmStatus = "A", DeliveryOutDate = Yesterday });
        await AddDealAsync("C5", "HTC", "D01", "1", null);              // đang trên đường: +1
        await AddDealAsync("C6", "HTC", "D01", "1", Yesterday);
        await AddDealAsync("C6", "D01", "D02", "0", Yesterday);         // đại lý hai mua ngang còn giữ: +1
        await AddDealAsync("C7", "HTC", "D01", "1", Yesterday);
        await AddDealAsync("C7", "D01", null, "0", Yesterday);          // đã bán lẻ: +0

        var root = new Dms40SoRoot { OrgId = Org, SORCode = "SOR1", DealerCode = "D01", Status = "P", CreatedAt = Yesterday.AddHours(23) };
        var late = new Dms40SoRoot { OrgId = Org, SORCode = "SOR2", DealerCode = "D01", Status = "P", CreatedAt = Now.Date.AddHours(1) };
        _db.Dms40SoRoots.AddRange(root, late);
        await _db.SaveChangesAsync();
        foreach (var r in new[] { root, late })                          // nguồn đếm dòng, không cộng số lượng 5
            _db.Dms40SoRootDetails.Add(new Dms40SoRootDetail { OrgId = Org, SoRootId = r.Id, ModelCode = "M1", SpecCode = "S1", ColorCode = "RED", RequestedQuantity = 5, SORStatusDtl = "P" });
        _db.StoragePdiVins.AddRange(Enumerable.Range(1, 3).Select(i => new StoragePdiVin
            { OrgId = Org, VIN = "P" + i, OrderNoMMSDelivery = "N1", ModelCode = "M1", SpecCode = "S1", ColorCode = "RED", OrdCategoryTypeMMSDelivery = "MTO", PDIStorageStatus = i == 3 ? "P" : "F" }));
        _db.CarVinMasters.Add(new CarVinMaster { OrgId = Guid.NewGuid(), VIN = "VX", ModelCode = "M1", SpecCode = "S1", CQStartDate = Yesterday });   // tổ chức khác
        await _db.SaveChangesAsync();

        var factory = new FakeFactory(("N1", "10"), ("N2", "0"));
        var r1 = await CreateAsync(factory);

        Assert.Null(r1.Error);
        var line = Assert.Single(await _db.OrdOrderPlanHtmvDetails.AsNoTracking().Where(x => x.OrderPlanNo == r1.OrderPlanNo).ToListAsync());
        Assert.Equal(("M1", "S1"), (line.ModelCode, line.SpecCode));
        Assert.Equal(2m, line.QtyBOApp);
        Assert.Equal(1m, line.QtySalesOrderP);
        Assert.Equal(2m, line.QtyStock);
        Assert.Equal(3m, line.QtyStockDealer);                          // C4 + C5 + C6
        Assert.Equal(8m, line.QtyBOHTMV);                               // duyệt 10 − 2 VIN đã nhập PDI
        Assert.Equal((0m, 0m, 0m), (line.QtySalesOrderPlan, line.QtySalesOrder, line.QtyHTMVApp));
        var header = await _db.OrdOrderPlanHtmvs.AsNoTracking().SingleAsync();
        Assert.Equal((Yesterday, "1"), (header.PeriodDate!.Value, header.FlagIsMonth));
        Assert.Contains("2024-06-10 00:00:00", factory.Bodies[0]);
        Assert.Contains("2026-06-09 23:59:59", factory.Bodies[0]);
    }

    [Fact]
    public async Task Create_WhenFactoryQuantityIsBroken_WritesNothing()
    {
        var r = await CreateAsync(new FakeFactory(("N1", "abc")));
        Assert.Equal(502, r.Status);
        Assert.NotNull(r.Error);
        Assert.Empty(await _db.OrdOrderPlanHtmvs.ToListAsync());
        Assert.Empty(await _db.OrdOrderPlanHtmvDetails.ToListAsync());
    }
}

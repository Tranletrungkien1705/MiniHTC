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

/// <summary>Tự sinh kế hoạch đặt hàng HTMV theo `Ord_OrderPlan_HTMV_Create` (2010.HTC DMS40/zTemp.0.30.Order.cs:9460).</summary>
public sealed class OrderPlanHtmvGeneratorTests : IAsyncLifetime
{
    private static readonly Guid Org = TenantContext.DefaultOrgId;
    private static readonly DateTime Now = new(2026, 6, 10, 9, 0, 0);
    private static readonly DateTime Before = new(2026, 6, 5);
    private readonly SqliteConnection _cn = new("DataSource=:memory:");
    private AppDbContext _db = null!;

    public async Task InitializeAsync()
    {
        await _cn.OpenAsync();
        _db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(_cn).Options);
        await _db.Database.EnsureCreatedAsync();
    }

    public async Task DisposeAsync() { await _db.DisposeAsync(); await _cn.DisposeAsync(); }

    /// <summary>Trả lời theo định dạng `ConvertUtils.DataSet2Array` bọc trong ArrayOfAnyType.</summary>
    private sealed class FakeFactory(string errorCode = "0") : HttpMessageHandler
    {
        public List<string> Bodies { get; } = [];
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage req, CancellationToken ct)
        {
            Bodies.Add(await req.Content!.ReadAsStringAsync(ct));
            const string op = "MMS_Rpt_Statistic_MnfPlOrder";
            static string Arr(params string[] xs) => string.Concat(xs.Select(x => $"<anyType>{x}</anyType>"));
            var result = Arr("c_K_DS", Arr("c_K_DT_SysInfo", op), Arr("Tid", "ErrorCode"), Arr(Arr("t", errorCode)),
                Arr("OrderNo", "ModelCode", "SpecCode", "ColorCode", "QtyApprMonthN0"),
                Arr(Arr("MO1", "M1", "S1", "RED", "10"), Arr("MO2", "M1", "S1", "RED", "1"), Arr("MO3", "M1", "S1", "RED", "4")));
            return new(HttpStatusCode.OK)
            {
                Content = new StringContent("<soap:Envelope xmlns:soap=\"http://schemas.xmlsoap.org/soap/envelope/\"><soap:Body>"
                    + $"<{op}Response xmlns=\"http://tempuri.org/\"><{op}Result>{result}</{op}Result></{op}Response></soap:Body></soap:Envelope>", Encoding.UTF8, "text/xml"),
            };
        }
    }

    private async Task<OrderPlanHtmvResult> RunAsync(HttpMessageHandler soap, bool configured = true)
    {
        var cfg = new ConfigurationBuilder().AddInMemoryCollection(configured
            ? new Dictionary<string, string?> { ["NM_WS_URL"] = "https://ws.example.invalid/a.asmx", ["NM_WS_USER"] = "thu", ["NM_WS_PASSWORD"] = "thu" }
            : new Dictionary<string, string?>()).Build();
        using var http = new HttpClient(soap);
        return await OrderPlanHtmvGenerator.RunAsync(_db, Org, "test", "1", http, cfg, Now);
    }

    private static CarVinMaster Order(string carId, string status = "P", string? vin = null, DateTime? mapped = null) => new()
    {
        OrgId = Org, CarId = carId, VIN = "", MappedVin = vin, MapVINDate = mapped, SOCode = "SO1", DealerCode = "D01", DeliveryStatus = status,
        ModelCode = "M1", SpecCode = "S1", ColorCode = "RED", FlagActive = "1"
    };

    private static CarVinMaster Vin(string vin, DateTime? cq) => new()
        { OrgId = Org, VIN = vin, ModelCode = "M1", SpecCode = "S1", ActualSpec = "S1", ColorCode = "RED", CQStartDate = cq };

    private static StoragePdiVin Pdi(string order, string vin, string status = "F", string type = "MTO") => new()
    {
        OrgId = Org, VIN = vin, ModelCode = "M1", SpecCode = "S1", ColorCode = "RED",
        OrderNoMMSDelivery = order, OrdCategoryTypeMMSDelivery = type, PDIStorageStatus = status
    };

    private async Task SeedAsync()
    {
        var so = new SalesOrder { OrgId = Org, SoCode = "SO1", DealerCode = "D01" };
        var root = new Dms40SoRoot { OrgId = Org, SORCode = "R1", DealerCode = "D01", Status = "P", CreatedAt = new(2026, 6, 9, 23, 0, 0) };
        var rootToday = new Dms40SoRoot { OrgId = Org, SORCode = "R2", DealerCode = "D01", Status = "P", CreatedAt = Now };
        var delivery = new DeliveryOrder { OrgId = Org, DoNo = "DO1", DealerCode = "D01" };
        var init = new DealerDeal { OrgId = Org, DealNo = "INIT", DealerCode = "HTC", DealerCodeBuyer = "D01", FlagInitDeal = "1" };
        var retail = new DealerDeal { OrgId = Org, DealNo = "RETAIL", DealerCode = "D01", FlagInitDeal = "0" };
        _db.AddRange(so, root, rootToday, delivery, init, retail,
            new Dealer { OrgId = Org, DealerCode = "D01", FlagActive = "1", FlagDirect = "0" },
            new CarSpec { OrgId = Org, SpecCode = "S1", ModelCode = "M1", AssemblyStatus = "CKD" },
            new CarSpec { OrgId = Org, SpecCode = "S2", ModelCode = "M1", AssemblyStatus = "CBU" },
            // Hai xe chờ VIN; một xe hủy sớm không tính.
            Order("C1"), Order("C2"),
            new CarVinMaster { OrgId = Org, CarId = "C3", SOCode = "SO1", DealerCode = "D01", DeliveryStatus = "P", ModelCode = "M1", SpecCode = "S1", ColorCode = "RED", FlagEarlyCancel = "1" },
            // Đã ghép VIN chưa xuất; đã xuất và nhập kho đại lý; đã xuất và bán lẻ xong.
            Order("C4", vin: "V4", mapped: Before), Order("C5", "F", "V5", Before), Order("C6", "F", "V6", Before),
            Vin("V4", Before), Vin("V5", Before), Vin("V6", Before),
            // Tồn HTC: V7 đủ điều kiện, V8 mới đăng ký kiểm tra hôm nay, V9 của tổ chức khác.
            Vin("V7", Before), Vin("V8", Now.Date),
            new CarVinMaster { OrgId = Guid.NewGuid(), VIN = "V9", ModelCode = "M1", SpecCode = "S1", CQStartDate = Before },
            // Đơn MO1: 3 VIN đã nhập kho; VIN chờ hoặc không phải MTO không trừ. MO2 nhận vượt số duyệt.
            Pdi("MO1", "P1"), Pdi("MO1", "P2"), Pdi("MO1", "P3"), Pdi("MO1", "P4", status: "P"), Pdi("MO1", "P5", type: "MTS"),
            Pdi("MO2", "P6"), Pdi("MO2", "P7"));
        await _db.SaveChangesAsync();
        _db.AddRange(
            new SalesOrderLine { OrgId = Org, SalesOrderId = so.Id, ModelCode = "M1", SpecCode = "S1", ColorCode = "RED", ApprovedDate = Before },
            new Dms40SoRootDetail { OrgId = Org, SoRootId = root.Id, ModelCode = "M1", SpecCode = "S2", RequestedQuantity = 5, SORStatusDtl = "P" },
            new Dms40SoRootDetail { OrgId = Org, SoRootId = root.Id, ModelCode = "M1", SpecCode = "S2", RequestedQuantity = 7, SORStatusDtl = "A" },
            new Dms40SoRootDetail { OrgId = Org, SoRootId = rootToday.Id, ModelCode = "M1", SpecCode = "S2", RequestedQuantity = 9, SORStatusDtl = "P" },
            new DeliveryOrderCar { OrgId = Org, DoId = delivery.Id, CarId = "C5", Vin = "V5", ConfirmStatus = "F", DeliveryOutDate = Before },
            new DeliveryOrderCar { OrgId = Org, DoId = delivery.Id, CarId = "C6", Vin = "V6", ConfirmStatus = "F", DeliveryOutDate = Before },
            new DealerDealDetail { OrgId = Org, DealId = init.Id, CarId = "C5", DeliveryDate = Before },
            new DealerDealDetail { OrgId = Org, DealId = init.Id, CarId = "C6", DeliveryDate = Before },
            new DealerDealDetail { OrgId = Org, DealId = retail.Id, CarId = "C6", DeliveryDate = new(2026, 6, 8) });
        await _db.SaveChangesAsync();
    }

    [Fact]
    public async Task Tinh_du_nam_so_luong_theo_nguon()
    {
        await SeedAsync();
        var factory = new FakeFactory();
        var run = await RunAsync(factory);

        Assert.Null(run.Error);
        Assert.Equal(new DateTime(2026, 6, 9), run.PeriodDate);
        var body = Assert.Single(factory.Bodies);
        Assert.Contains("<strApprDTimeFrom>2024-06-10 00:00:00</strApprDTimeFrom>", body);
        Assert.Contains("<strApprDTimeTo>2026-06-09 23:59:59</strApprDTimeTo>", body);

        var head = await _db.OrdOrderPlanHtmvs.SingleAsync();
        Assert.Equal((Org, run.OrderPlanNo, "1"), (head.OrgId, head.OrderPlanNo, head.FlagIsMonth));
        var lines = await _db.OrdOrderPlanHtmvDetails.OrderBy(x => x.SpecCode).ToListAsync();
        Assert.Equal(new[] { "S1", "S2" }, lines.Select(x => x.SpecCode));
        var s1 = lines[0];
        Assert.Equal(2m, s1.QtyBOApp);          // C1, C2
        Assert.Equal(2m, s1.QtyStockDealer);    // C4 (đang ghép VIN) + C5 (tại kho đại lý); C6 đã bán lẻ
        Assert.Equal(1m, s1.QtyStock);          // V7
        Assert.Equal(11m, s1.QtyBOHTMV);        // (10 − 3) + 4; MO2 = 1 − 2 < 0 bị bỏ
        Assert.Equal(0m, s1.QtySalesOrderP);
        Assert.Equal((0m, 0m, 0m), (s1.QtySalesOrderPlan, s1.QtySalesOrder, s1.QtyHTMVApp));
        Assert.Equal(1m, lines[1].QtySalesOrderP);   // đếm dòng, không cộng số lượng 5
    }

    [Theory]
    [InlineData(false, "0", 503)]
    [InlineData(true, "1", 502)]
    public async Task Thieu_cau_hinh_hoac_nha_may_bao_loi_thi_khong_ghi(bool configured, string errorCode, int status)
    {
        await SeedAsync();
        var run = await RunAsync(new FakeFactory(errorCode), configured);

        Assert.Equal(status, run.Status);
        Assert.EndsWith("chưa tạo kế hoạch.", run.Error);
        Assert.Equal(0, await _db.OrdOrderPlanHtmvs.CountAsync());
        Assert.Equal(0, await _db.OrdOrderPlanHtmvDetails.CountAsync());
    }
}

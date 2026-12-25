using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using MiniHTC.Data;
using MiniHTC.Models;
using MiniHTC.Modules.Legacy;
using MiniHTC.Services;
using Xunit;

namespace MiniHTC.Tests;

/// <summary>Bộ sinh báo cáo BH-ĐH-SX-TK theo `SalesBalanceOrder_SaveX` (2010.HTC DMS40/zTemp.Report.cs:11178).</summary>
public sealed class SalesBalanceOrderGeneratorTests : IAsyncLifetime
{
    private static readonly Guid Org = Guid.NewGuid();
    private static readonly DateTime Now = new(2026, 6, 7, 9, 0, 0);
    private readonly SqliteConnection _cn = new("DataSource=:memory:");
    private AppDbContext _db = null!;

    public async Task InitializeAsync()
    {
        await _cn.OpenAsync();
        _db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(_cn).Options);
        await _db.Database.EnsureCreatedAsync();
        await WarehouseWave6Endpoints.EnsureSalesBalanceOrderSchemaAsync(_db);
    }

    public async Task DisposeAsync() { await _db.DisposeAsync(); await _cn.DisposeAsync(); }

    private static DateTime Day(int y, int m, int d) => new(y, m, d);

    private void AddCar(string carId, string? vin, string status, DateTime? mapDate = null)
    {
        _db.CarVinMasters.Add(new CarVinMaster
        {
            OrgId = Org, CarId = carId, VIN = "", MappedVin = vin, SOCode = "SO1", DealerCode = "D01", ModelCode = "M1", SpecCode = "S1", RootSpec = "S1",
            ColorCode = "RED", DeliveryStatus = status, FlagActive = "1", FlagEarlyCancel = "0", MapVINDate = mapDate,
        });
        if (vin is not null) AddVin(vin, Day(2026, 1, 1));
    }

    private void AddVin(string vin, DateTime? cqStart) => _db.CarVinMasters.Add(new CarVinMaster
        { OrgId = Org, VIN = vin, ModelCode = "M1", SpecCode = "S1", ActualSpec = "S1", ColorCode = "RED", CQStartDate = cqStart });

    private async Task AddDealAsync(string no, string seller, string? buyer, string carId, DateTime delivered, string? contract = null)
    {
        var deal = new DealerDeal { OrgId = Org, DealNo = no, DealerCode = seller, DealerCodeBuyer = buyer, FlagInitDeal = buyer is null ? "0" : "1", DlrContractNo = contract, CreatedDate = delivered };
        _db.DealerDeals.Add(deal);
        await _db.SaveChangesAsync();
        _db.DealerDealDetails.Add(new DealerDealDetail { OrgId = Org, DealId = deal.Id, CarId = carId, DeliveryDate = delivered, DeliveryStatus = "A" });
    }

    private async Task SeedAsync()
    {
        _db.AddRange(
            new Dealer { OrgId = Org, DealerCode = "D01", FlagActive = "1", FlagDirect = "0", BUCode = "HTC.D01" },
            new CarSpec { OrgId = Org, SpecCode = "S1", ModelCode = "M1" },
            new CarSpec { OrgId = Org, SpecCode = "S0", ModelCode = "M1", FlagActive = "0" },
            new CarSpec { OrgId = Guid.NewGuid(), SpecCode = "SX", ModelCode = "MX" },
            new StoragePdiVin { OrgId = Org, VIN = "P1", ModelCode = "M1", SpecCode = "S1", PDIStorageStatus = "P" });
        var so = new SalesOrder { OrgId = Org, SoCode = "SO1", SORCode = "R1", DealerCode = "D01", Status = "A2" };
        var root = new Dms40SoRoot { OrgId = Org, SORCode = "R1", DealerCode = "D01", Status = "A", CreatedAt = Day(2026, 5, 1) };
        var do1 = new DeliveryOrder { OrgId = Org, DoNo = "DO1", DealerCode = "D01", Approved2At = Day(2026, 5, 2) };
        var do2 = new DeliveryOrder { OrgId = Org, DoNo = "DO2", DealerCode = "D01", Approved2At = Day(2026, 6, 1) };
        var k1 = new DlrContract { OrgId = Org, DlrContractNo = "K1", DealerCode = "D01", CreatedDate = Day(2026, 5, 3) };
        var k2 = new DlrContract { OrgId = Org, DlrContractNo = "K2", DealerCode = "D01", CreatedDate = Day(2026, 6, 7) };
        _db.AddRange(so, root, do1, do2, k1, k2);
        await _db.SaveChangesAsync();
        _db.AddRange(
            new SalesOrderLine { OrgId = Org, SalesOrderId = so.Id, ModelCode = "M1", SpecCode = "S1", ColorCode = "RED", ApprovedDate = Day(2026, 5, 10), ApprovedQuantity = 5 },
            new Dms40SoRootDetail { OrgId = Org, SoRootId = root.Id, ModelCode = "M1", SpecCode = "S1", ColorCode = "RED", RequestedQuantity = 8 },
            new DlrContractDetail { OrgId = Org, ContractId = k1.Id, DlrContractNo = "K1", ModelCode = "M1", SpecCode = "S1", ColorCode = "RED", Qty = 4 },
            new DlrContractDetail { OrgId = Org, ContractId = k2.Id, DlrContractNo = "K2", ModelCode = "M1", SpecCode = "S1", ColorCode = "RED", Qty = 2 },
            new DlrContractCancel { OrgId = Org, ContractCNo = "KC1", DealerCode = "D01", ContractCancelStatus = "A", CreatedDate = Day(2026, 5, 20) },
            new DlrContractCancelDtl { OrgId = Org, ContractCNo = "KC1", DlrContractNo = "K1", ModelCode = "M1", SpecCode = "S1", ColorCode = "RED", Qty = 1 });

        // C1..C4 đã bán lẻ: 03/06/2026, 05/05/2026, 10/12/2025, 20/12/2025. C5 đang nằm ở đại lý.
        (string Car, DateTime Out, DateTime? Sold)[] shipped =
        [
            ("C1", Day(2026, 5, 2), Day(2026, 6, 3)), ("C2", Day(2026, 5, 2), Day(2026, 5, 5)),
            ("C3", Day(2025, 12, 1), Day(2025, 12, 10)), ("C4", Day(2025, 12, 1), Day(2025, 12, 20)), ("C5", Day(2026, 6, 2), null),
        ];
        foreach (var (car, outDate, sold) in shipped)
        {
            AddCar(car, "V" + car, "F");
            _db.DeliveryOrderCars.Add(new DeliveryOrderCar { OrgId = Org, DoId = car == "C5" ? do2.Id : do1.Id, CarId = car, Vin = "V" + car, ConfirmStatus = "A", DeliveryOutDate = outDate });
            await AddDealAsync("INIT." + car, "HTC", "D01", car, outDate.AddDays(1));
            if (sold is { } day) await AddDealAsync("RETAIL." + car, "D01", null, car, day, car == "C1" ? "K1" : null);
        }
        AddCar("C6", "VC6", "P", Day(2026, 6, 1));   // đã ghép VIN, chưa xuất
        AddCar("C7", null, "P");                     // chưa có VIN
        AddVin("V8", Day(2026, 6, 1));               // VIN tự do trong kho
        AddVin("V9", null);                          // chưa đăng ký kiểm tra chất lượng
        await _db.SaveChangesAsync();
        _db.ChangeTracker.Clear();
    }

    private async Task<Dictionary<string, object>> SingleRowAsync(string table)
    {
        await using var cmd = _cn.CreateCommand();
        cmd.CommandText = $"SELECT * FROM \"{table}\"";
        await using var r = await cmd.ExecuteReaderAsync();
        Assert.True(await r.ReadAsync());
        var row = Enumerable.Range(0, r.FieldCount).ToDictionary(r.GetName, r.GetValue);
        Assert.False(await r.ReadAsync());
        return row;
    }

    private async Task<long> CountHeadersAsync()
    {
        await using var cmd = _cn.CreateCommand();
        cmd.CommandText = "SELECT COUNT(*) FROM \"Rpt_SalesBalanceOrder\"";
        return (long)(await cmd.ExecuteScalarAsync())!;
    }

    [Fact]
    public async Task Bao_cao_tuan_tinh_dung_so_lieu_tinh_tay()
    {
        await SeedAsync();

        var (sboNo, rows) = await SalesBalanceOrderGenerator.GenerateAsync(_db, Org, "tester", "0",
            new Dictionary<string, double> { ["S1"] = 5 }, new Dictionary<string, double> { ["S1"] = 4 }, Now);

        Assert.Equal("2606SBO001", sboNo);
        Assert.Equal(1, rows);
        var h = await SingleRowAsync("Rpt_SalesBalanceOrder");
        Assert.Equal(("0", "2026-06-07", "tester"), ((string)h["FlagIsMonth"], (string)h["PeriodDate"], (string)h["CreatedBy"]));
        var d = await SingleRowAsync("Rpt_SalesBalanceOrderDtl");
        Assert.Equal("S1", d["SpecCode"]);
        var expected = new Dictionary<string, double>
        {
            ["YAG_T12"] = 2, ["YN_T05"] = 1, ["YN_T06"] = 1, ["YN_T04"] = 0, ["Total_VinForYearNow"] = 2, ["Total_VinForYearAgo"] = 2,
            ["Total_QtyMN"] = 1, ["Total_QtyMAG"] = 1, ["QtySold"] = 1,
            ["Sum_Sales12M"] = 3, ["Avg_Sales12M"] = 0.25, ["Max_Sales12M"] = 2, ["Min_Sales12M"] = 1,   // 12/2025: 2 xe, 05/2026: 1 xe
            ["QtyBlance_HTC"] = 2, ["QtyBlance_HTMV"] = 1, ["QtyBalance_DL"] = 1, ["Qty_BOBalance"] = 2,  // HTC: V8 + C6; BO: C6 + C7
            ["Total_SpecOrder"] = 3, ["QtyLXX_HTC"] = 1, ["Total_LXXActual"] = 1,
            ["TonCuoiChuaGiao"] = 2, ["PHATSINHTRONGKY"] = 2, ["PHATSINHCUNGKY"] = 4,                     // 4 ký - 1 hủy - 1 giao
            ["QTYPLAN_Now"] = 5, ["QTYPLAN_Next"] = 4, ["QtyFGInvFOut"] = 8, ["QtyOrderDelivered"] = 2, ["QtyExceptedWholeSales"] = 2, ["QtyTargetWholesale"] = 2,
        };
        foreach (var (column, value) in expected)
            Assert.True(value == Convert.ToDouble(d[column]), $"{column}: cần {value}, được {d[column]}");

        var second = await SalesBalanceOrderGenerator.GenerateAsync(_db, Org, "tester", "1", new Dictionary<string, double>(), new Dictionary<string, double>(), Now);
        Assert.Equal("2606SBO002", second.SboNo);
    }

    [Fact]
    public async Task Thieu_cau_hinh_nha_may_hoac_sai_loai_bao_cao_thi_khong_luu_gi()
    {
        await SeedAsync();
        var cfg = new ConfigurationBuilder().Build();
        using var http = new HttpClient();

        var noConfig = await Assert.ThrowsAsync<Dms40SoAutoStop>(() => SalesBalanceOrderGenerator.RunAsync(_db, Org, "tester", "1", http, cfg, Now));
        var badFlag = await Assert.ThrowsAsync<Dms40SoAutoStop>(() => SalesBalanceOrderGenerator.RunAsync(_db, Org, "tester", "2", http, cfg, Now));

        Assert.Equal(503, noConfig.Status);
        Assert.Equal(400, badFlag.Status);
        Assert.Equal(0, await CountHeadersAsync());
    }

    [Fact]
    public void Ky_thang_va_ke_hoach_nha_may()
    {
        var p = SalesBalanceOrderPeriods.For(true, Day(2026, 6, 1));
        Assert.Equal((Day(2025, 1, 1), Day(2026, 5, 31)), (p.From, p.To));
        Assert.Equal((Day(2026, 5, 1), Day(2026, 5, 31)), (p.SalesNowFrom, p.SalesNowTo));
        Assert.Equal((Day(2026, 4, 1), Day(2026, 4, 30)), (p.SalesAgoFrom, p.SalesAgoTo));
        Assert.Equal((Day(2025, 6, 1), Day(2026, 5, 1)), (p.Sales12From, p.Sales12To));
        Assert.Equal((Day(2025, 1, 1), Day(2026, 6, 1)), (p.ContractBegin, p.ContractNow));

        static Dictionary<string, string> Row(string shop, string qty) => new() { ["SpecCode"] = "s1", ["SHOPCCCODE"] = shop, ["QtyPlan"] = qty };
        var plan = SalesBalanceOrderGenerator.SumPlan([Row("XKTCL", "2"), Row("XKTCL", "3"), Row("KHAC", "9")]);
        Assert.Equal(5, Assert.Single(plan).Value);
    }
}

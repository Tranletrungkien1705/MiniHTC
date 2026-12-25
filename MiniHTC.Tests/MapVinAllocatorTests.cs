using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using MiniHTC.Data;
using MiniHTC.Models;
using MiniHTC.Services;
using Xunit;

namespace MiniHTC.Tests;

public sealed class MapVinAllocatorTests
{
    private static readonly DateTime Today = new(2026, 12, 25);
    private static readonly DateTime Old = new(2026, 12, 1);
    private static readonly DateTime Recent = new(2026, 12, 22);

    private static MapVinCar Car(long id, string dealer, string area = "MB", DateTime? approved = null) => new()
    {
        Id = id, CarId = $"C{id:000}", Dealer = dealer, Model = "M", Spec = "S", Color = "W", Area = area, CreatedDate = Old.AddMinutes(id),
        OrderDate = approved ?? Old, ApprovedDate = approved ?? Old, Demand = approved == Recent ? 2 : 1
    };

    private static List<MapVinStock> Stock(int count) =>
        Enumerable.Range(1, count).Select(i => new MapVinStock(1000 + i, $"VIN{i}", "K1", "M", "S", "W", "2026-11", Old)).ToList();

    private static MapVinAllocator Allocator(List<MapVinCar> cars, int vins, MapVinKind kind = MapVinKind.Normal, decimal[]? supply = null,
        Dictionary<(string Dealer, string Model), decimal>? bo = null, Dictionary<(string Dealer, string Spec), decimal>? quota = null,
        HashSet<MapVinRoundKey>? rounds = null, List<MapVinCar>? plan = null) => new()
    {
        Kind = kind, Today = Today, Cars = cars, Vins = Stock(vins), Storages = ["K1"], IsLocal = (_, _, _) => false,
        LocalSums = supply is null ? null : [],
        GlobalSums = supply is null ? null : [new MapVinRegionSum { Model = "M", Spec = "S", Color = "W", Supply = supply }],
        BoRemain = bo ?? new(), Quota = quota ?? new(), QuotaDates = quota is null ? new() : new() { ["S"] = Today },
        Rounds = rounds ?? [], PlanCars = plan ?? [], OrderCars = cars
    };

    private static string Order(IEnumerable<MapVinCar> mapped) => string.Join(",", mapped.Select(c => $"{c.Dealer}{c.Id}={c.Vin!.Vin}"));

    [Fact]
    public void Chia_vong_moi_dai_ly_mot_xe_va_dai_ly_nhieu_cau_di_truoc()
    {
        // A cầu 1, B cầu 3, cung 3: vòng 1 B rồi A, vòng 2 chỉ còn B.
        var run = Allocator([Car(1, "A"), Car(2, "B"), Car(3, "B"), Car(4, "B")], 3);
        Assert.Equal("B2=VIN1,A1=VIN2,B3=VIN3", Order(run.Run()));
        Assert.Empty(run.Vins);
    }

    [Fact]
    public void Het_nguon_cung_mien_hoac_het_BO_thi_khong_duoc_map()
    {
        // MB còn 1, MN hết; đại lý B bị BO = 0 nên suất MB về A.
        var supply = new decimal[] { 1, 0, 0 };
        var run = Allocator([Car(1, "A"), Car(2, "A"), Car(3, "B"), Car(4, "C", "MN")], 4, supply: supply,
            bo: new() { [("B", "M")] = 0, [("A", "M")] = 5 });
        Assert.Equal("A1=VIN1", Order(run.Run()));
        Assert.Equal(0, supply[0]);
        Assert.Equal(4, run.BoRemain[("A", "M")]);
    }

    [Fact]
    public void Den_ngay_han_muc_thi_chan_theo_han_muc()
    {
        var run = Allocator([Car(1, "A"), Car(2, "A"), Car(3, "A")], 3, quota: new() { [("A", "S")] = 2 });
        Assert.Equal(2, run.Run().Count);
        Assert.Equal(0, run.Quota[("A", "S")]);
    }

    [Fact]
    public void Vong_da_chay_o_luot_truoc_thi_nhuong_dai_ly_khac()
    {
        var run = Allocator([Car(1, "A"), Car(2, "B")], 1, rounds: [new MapVinRoundKey(Old, "A", "S", "M", "W", 1)]);
        Assert.Equal("B2=VIN1", Order(run.Run()));
    }

    [Fact]
    public void Don_moi_bi_chan_theo_ket_qua_chay_thu()
    {
        // Xe B chưa đủ cọc vẫn có mặt ở lần chạy thử, nên hai suất chia A 1, B 1 và A chỉ được một xe.
        var plan = new List<MapVinCar> { Car(1, "A", approved: Recent), Car(2, "A", approved: Recent), Car(3, "B", approved: Recent) };
        var run = Allocator([Car(1, "A", approved: Recent), Car(2, "A", approved: Recent)], 2, plan: plan);
        Assert.Equal("A1=VIN1", Order(run.Run()));
    }

    [Fact]
    public void Chia_nguon_cung_theo_ty_le_mien()
    {
        Assert.Equal(new[] { 5m, 2m, 3m }, MapVinRegion.CalcByRate(10, 45.1m, 20, 34.9m));
        Assert.Equal(new[] { 0m, 3m, 7m }, MapVinRegion.CalcByRate(10, 0, 30, 70));
        Assert.Equal(new[] { 0m, 0m, 0m }, MapVinRegion.CalcByRate(10, 0, 0, 0));
        // MB riêng 6 > 5: MB = 6, còn 4 chia MT:MN = 20:30 => 1.6 làm tròn 2 và 2.
        Assert.Equal(new[] { 6m, 2m, 2m }, MapVinRegion.AdjustToLocal(10, [5, 2, 3], [6, 0, 0], [50, 20, 30]));
    }

    [Fact]
    public void Job_vet_don_phan_du_sang_mien_con_cau()
    {
        var local = new List<MapVinRegionSum> { new() { Storage = "K1", Model = "M", Spec = "S", Color = "W", Supply = [1, 0, 0] } };
        var global = new List<MapVinRegionSum> { new() { Model = "M", Spec = "S", Color = "W", Supply = [4, 0, 0], Demand = [1, 2, 5] } };
        MapVinRegion.MoveRemain(local, global);
        Assert.Equal(new[] { 0m, 3m, 0m }, global[0].Supply);
        Assert.Equal(new[] { 0m, 2m, 5m }, global[0].Demand);
        Assert.Equal(new[] { 0m, 0m, 0m }, local[0].Supply);
    }

    [Fact]
    public void Nguong_BO()
    {
        Assert.Equal(0, MapVinBoRow.Remain(6, 5));
        Assert.Equal(3, MapVinBoRow.Remain(2, 5));
    }

    [Fact]
    public async Task Chay_tu_du_lieu_can_du_buoc_truoc_va_giu_tach_to_chuc()
    {
        await using var cn = new SqliteConnection("DataSource=:memory:");
        await cn.OpenAsync();
        await using var db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(cn).Options);
        await db.Database.EnsureCreatedAsync();
        var org = Guid.NewGuid();
        var so = new SalesOrder { OrgId = org, SoCode = "SO1", DealerCode = "A" };
        db.AddRange(so,
            new Area { OrgId = org, AreaCode = "HN", AreaRootCode = "MB" },
            new MstProvince { OrgId = org, ProvinceCode = "01", AreaCode = "HN" },
            new Dealer { OrgId = org, DealerCode = "A", ProvinceCode = "01", FlagAutoMapVIN = "1", FlagActive = "1" },
            new MstCarColor { OrgId = org, ModelCode = "M", ColorCode = "W1", ColorExtCode = "W" },
            new StorageGlobalMap { OrgId = org, StorageCode = "K1", ModelCode = "M" },
            new AutoMapVinDistSumRate { OrgId = org, ModelCode = "M", SpecCode = "S", ColorExtCode = "W", MBVal = 100 },
            new MapVinSupplyDistSum { OrgId = org, SPDBSCode = "SUPPLYDISTRIBUTIONSUM", FlagActive = "1" },
            new CarVinMaster { OrgId = org, CarId = "C1", VIN = "", SOCode = "SO1", ModelCode = "M", SpecCode = "S", ColorCode = "W1", UnitPriceActual = 100 },
            new CarVinMaster { OrgId = org, CarId = "C2", VIN = "", SOCode = "SO1", ModelCode = "M", SpecCode = "S", ColorCode = "W1", UnitPriceActual = 100 },
            new CarVinMaster { OrgId = org, VIN = "VIN1", ModelCode = "M", SpecCode = "S", ColorCode = "W1", StorageCodeCurrent = "K1" },
            new CarVinMaster { OrgId = Guid.NewGuid(), VIN = "VIN0", ModelCode = "M", SpecCode = "S", ColorCode = "W1", StorageCodeCurrent = "K1" },
            new PmtPayment { OrgId = org, PaymentNo = "P1", PaymentStatus = "F", PaymentEndDate = Old },
            new PmtPaymentDetail { OrgId = org, PaymentNo = "P1", CarId = "C2", Amount = 100 });
        await db.SaveChangesAsync();
        db.Add(new SalesOrderLine { OrgId = org, SalesOrderId = so.Id, ModelCode = "M", SpecCode = "S", ColorCode = "W1", ApprovedDate = Old });
        await db.SaveChangesAsync();

        async Task<MapVinRunResult> Step(string step, int minute)
        {
            var run = new AutoMapVin { OrgId = org, ATMVNo = $"AT{minute}", ATMVType = step, ProcessDTime = Today, CreatedAt = Today.AddMinutes(minute) };
            var result = await MapVinAutoRunner.RunAsync(db, org, step, run, "tester");
            db.Add(run);
            await db.SaveChangesAsync();
            return result;
        }

        var blocked = await Assert.ThrowsAsync<MapVinRuleException>(() => Step("Main", 1));
        Assert.EndsWith("InvalidSupplyDistributionSumNotFound", blocked.Code);
        Assert.Equal(1, (await Step("QuotaMain", 2)).QuotaProcessed);
        blocked = await Assert.ThrowsAsync<MapVinRuleException>(() => Step("Main", 3));
        Assert.EndsWith("InvalidBONotFound", blocked.Code);
        await Step("BOSave", 4);

        // C1 chưa cọc nên chỉ C2 (đủ 100%) được map; VIN của tổ chức khác không được dùng.
        var pair = Assert.Single((await Step("Main", 5)).Mapped);
        Assert.Equal("C2", pair.Car.CarId);
        Assert.Equal("VIN1", pair.Car.MappedVin);
        Assert.Equal("0", pair.Vin.VINFreeStatus);
        Assert.Equal(1, await db.AutoMapVinRounds.CountAsync(x => x.OrgId == org));
        Assert.Empty((await Step("Main", 6)).Mapped);
    }

    [Fact]
    public void Dieu_kien_coc()
    {
        var rule = new ConfigMapVinCarCarInputDtl { ValPmtDepositPercentFrom = 10, ValPmtDepositPercentTo = 50, FlagIsExistGuarantee = "1" };
        Assert.True(MapVinAutoRunner.DepositPasses(10, true, rule));
        Assert.False(MapVinAutoRunner.DepositPasses(10, false, rule));
        Assert.False(MapVinAutoRunner.DepositPasses(9, true, rule));
        Assert.False(MapVinAutoRunner.DepositPasses(51, true, rule));
    }
}

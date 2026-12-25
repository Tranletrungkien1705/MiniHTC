using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using MiniHTC.Data;
using MiniHTC.Models;
using MiniHTC.Modules.Legacy;
using Xunit;

namespace MiniHTC.Tests;

/// <summary>Số liệu tính tay theo `RptPayment_01_New20210601_Mst` (2010.HTC BizHTC.zTemp.cs:24433): tiền * số ngày * % / 36000.</summary>
public sealed class PaymentDelayDiscountReportTests : IAsyncLifetime
{
    private static readonly Guid Org = TenantContext.DefaultOrgId;
    private readonly SqliteConnection _cn = new("DataSource=:memory:");
    private AppDbContext _db = null!;

    public async Task InitializeAsync()
    {
        await _cn.OpenAsync();
        _db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(_cn).Options);
        await _db.Database.EnsureCreatedAsync();
        var grt = new BankGuarantee { OrgId = Org, GuaranteeNo = "BL-1", DealerCode = "D01", Status = "A", Term = 30, DateOpen = new(2026, 1, 5) };
        var order = new SalesOrder { OrgId = Org, SoCode = "SO-1", OrderType = "P", SPCode = "CSC", FlagPmtDelayDone = "0" };
        _db.AddRange(grt, order);
        await _db.SaveChangesAsync();
        _db.AddRange(
            new CarVinMaster { OrgId = Org, VIN = "VIN1", CarId = "CAR1", DealerCode = "D01", SOCode = "SO-1", SpecCode = "S1", UnitPriceActual = 200_000_000m },
            new CarVinMaster { OrgId = Org, VIN = "VIN2", CarId = "CAR2", DealerCode = "D01", SpecCode = "S1", UnitPriceActual = 200_000_000m },
            new CarSpec { OrgId = Org, SpecCode = "S1", AssemblyStatus = "CKD" },
            new SalesPolicyDebtRatio { OrgId = Org, SPCode = "CSC", SOP_P12 = 50m },
            new Discount { OrgId = Org, EffectiveDate = new(2026, 1, 1), DiscountPercent = 9m, PenaltyPercent = 18m, PenaltyPercentTCKT = 36m },
            new BankGuaranteeDtl { OrgId = Org, GuaranteeId = grt.Id, CarId = "CAR1", VIN = "VIN1", GrtValue = 150_000_000m, DateEnd = new(2026, 3, 20), GuaranteeDetailStatus = "A" });
        AddPayment("TT-1", new(2026, 1, 20), 100_000_000m, "F");   // sớm 59 ngày, chặn ở 30: +750.000
        AddPayment("TT-2", new(2026, 3, 25), 50_000_000m, "F");    // trễ 5 ngày: -125.000
        AddPayment("TT-3", new(2026, 3, 1), 50_000_000m, "A");     // chưa nổi tiền: không tính
        await _db.SaveChangesAsync();
    }

    public async Task DisposeAsync() { await _db.DisposeAsync(); await _cn.DisposeAsync(); }

    private void AddPayment(string no, DateTime paid, decimal amount, string status) => _db.AddRange(
        new PmtPayment { OrgId = Org, PaymentNo = no, DealerCode = "D01", PaymentStatus = status, PaymentEndDate = paid, CreatedDate = paid },
        new PmtPaymentDetail { OrgId = Org, PaymentNo = no, CarId = "CAR1", GuaranteeNo = "BL-1", Amount = amount });

    private async Task<PaymentDelayInfo> InfoAsync(bool isTckt = false)
    {
        var car = await _db.CarVinMasters.AsNoTracking().SingleAsync(c => c.VIN == "VIN1");
        return (await PaymentDelayDiscountReport.BuildAsync(_db, Org, [car], isMst: true, isTckt))[car.Id];
    }

    [Fact]
    public async Task Mst_ComputesLinesTotalsAndDebtPolicy()
    {
        var info = await InfoAsync();

        Assert.Equal(new decimal?[] { 750_000m, -125_000m }, info.Lines.Select(l => l.DiscountValue));
        Assert.Equal(new int?[] { 59, -5 }, info.Lines.Select(l => l.DiscountDays));
        Assert.Equal((625_000m, 625_000m), (info.DiscountValue, info.GuaranteeDiscount));
        Assert.Equal(0.5m, info.DebtPolicyRatio);                                       // đơn kế hoạch, CKD, chưa giao
        Assert.Equal(100_000_000m, info.DebtPolicyValue);
        Assert.Equal(new DateTime(2026, 1, 20), info.DebtPolicyPaymentEndDate);

        Assert.Equal(500_000m, (await InfoAsync(isTckt: true)).DiscountValue);          // phạt TCKT 36%: 750.000 - 250.000
    }

    [Fact]
    public async Task Mst_KckOrder_HasNoDiscountOrPenalty()
    {
        await _db.SalesOrders.ExecuteUpdateAsync(s => s.SetProperty(o => o.SPCode, "KCK"));
        var info = await InfoAsync();
        Assert.Equal(2, info.Lines.Count);
        Assert.Equal(0m, info.DiscountValue);
    }

    [Theory]
    [InlineData("2026-03-10", "2026-03-10", "1", 250_000)]    // nhập kịp thời
    [InlineData("2026-03-10", "2026-03-11", "1", 0)]          // nhập trễ quá 2 ngày làm việc
    [InlineData("2026-03-25", "2026-03-25", "1", -250_000)]   // quá hạn 5 ngày
    [InlineData("2026-03-10", "2026-03-10", "0", 0)]          // dòng bảo lãnh không được chiết khấu
    public void Detail_FollowsDiscountRateFunction(string paid, string dayT, string flag, int expected) =>
        Assert.Equal((decimal?)expected, PaymentDelayDiscountReport.DetailDiscountValue(
            100_000_000m, flag, DateTime.Parse(paid), new DateTime(2026, 3, 20), DateTime.Parse(dayT), 9m, 18m));

    [Fact]
    public async Task Filters_KeepOnlyMatchingCars_AndStayInOrg()
    {
        var cars = await _db.CarVinMasters.AsNoTracking().ToListAsync();
        async Task<string[]> Vins(PaymentDelayFilter f, Guid? org = null) =>
            (await PaymentDelayDiscountReport.FilterCarsAsync(_db, org ?? Org, cars, f)).Select(c => c.VIN).ToArray();

        Assert.Equal(2, (await Vins(new())).Length);
        Assert.Equal(new[] { "VIN1" }, await Vins(new(GrtNo: "bl-1", DateOpenTo: new(2026, 1, 5))));
        Assert.Empty(await Vins(new(DateOpenFrom: new(2026, 1, 6))));
        Assert.Equal(new[] { "VIN1" }, await Vins(new(FlagPmtDelayDone: "0")));
        Assert.Empty(await Vins(new(GrtNo: "BL-1"), Guid.NewGuid()));
    }
}

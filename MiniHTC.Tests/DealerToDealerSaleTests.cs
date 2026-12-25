using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using MiniHTC.Data;
using MiniHTC.Models;
using MiniHTC.Modules.Legacy;
using Xunit;

namespace MiniHTC.Tests;

/// <summary>Đại lý bán xe cho đại lý theo `DealerSalesDealCreate_SellToDealer_New20230306` (2010.HTC Biz.HTC.WH.cs:90614).</summary>
public sealed class DealerToDealerSaleTests : IAsyncLifetime
{
    private static readonly Guid Org = TenantContext.DefaultOrgId;
    private static readonly DateTime Now = new(2026, 6, 1, 8, 0, 0);
    private readonly SqliteConnection _cn = new("DataSource=:memory:");
    private AppDbContext _db = null!;

    public async Task InitializeAsync()
    {
        await _cn.OpenAsync();
        _db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(_cn).Options);
        await _db.Database.EnsureCreatedAsync();
        var init = new DealerDeal { OrgId = Org, DealNo = "0DEAL.SO1", DealerCode = "HTC", DealerCodeBuyer = "D01", FlagInitDeal = "1" };
        _db.Add(init);
        foreach (var code in new[] { "D01", "D02", "D03" })
            _db.AddRange(
                new Dealer { OrgId = Org, DealerCode = code, FlagActive = "1" },
                new DealerCustomer { OrgId = Org, CustomerCode = code, DealerCode = "HTC.PUBLIC" });
        _db.AddRange(
            new Dealer { OrgId = Org, DealerCode = "D04", FlagActive = "1" },
            new DealerCustomer { OrgId = Org, CustomerCode = "D04", DealerCode = "D01" },   // khách của đại lý khác, không phải HTC.PUBLIC
            new CarVinMaster { OrgId = Org, VIN = "VIN1", CarId = "CAR1", DealerCode = "D01", FlagActive = "1", SellStatus = "P" },
            new CarVinMaster { OrgId = Org, VIN = "VIN2", DealerCode = "D02", SellStatus = "P" });   // xe chưa có giao dịch khởi tạo
        await _db.SaveChangesAsync();
        _db.Add(new DealerDealDetail { OrgId = Org, DealId = init.Id, CarId = "CAR1", FlagCurrent = "1" });
        await _db.SaveChangesAsync();
    }

    public async Task DisposeAsync() { await _db.DisposeAsync(); await _cn.DisposeAsync(); }

    private async Task<string?> CheckAsync(string seller, string buyer, string vin = "VIN1", DateTime? date = null) =>
        (await DealerToDealerSale.CheckAsync(_db, Org, seller, buyer, date ?? Now, [vin], Now)).Error?.Code;

    private async Task<(DealerDeal Deal, DealerDealDetail Detail)> SellAsync(string dealNo, string seller, string buyer, string vin = "VIN1")
    {
        var (error, cars) = await DealerToDealerSale.CheckAsync(_db, Org, seller, buyer, Now, [vin], Now);
        Assert.Null(error);
        var deal = new DealerDeal { OrgId = Org, DealNo = dealNo, DealerCode = seller, DealerCodeBuyer = buyer, FlagInitDeal = "0" };
        _db.Add(deal);
        await _db.SaveChangesAsync();
        var detail = new DealerDealDetail { OrgId = Org, DealId = deal.Id, CarId = cars[vin].CarId, VIN = vin, DealNoPrevious = DealerToDealerSale.HandOver(cars[vin]) };
        _db.Add(detail);
        await _db.SaveChangesAsync();
        return (deal, detail);
    }

    private async Task<string> InitFlagAsync() =>
        (await _db.DealerDealDetails.AsNoTracking().SingleAsync(x => x.CarId == "CAR1" && x.VIN == null)).FlagCurrent;

    [Fact]
    public async Task Sell_MovesCurrentFlagAndLinksPreviousDeal()
    {
        var (_, detail) = await SellAsync("DTD1", "D01", "D02");

        Assert.Equal(("CAR1", "0DEAL.SO1", "1"), (detail.CarId, detail.DealNoPrevious, detail.FlagCurrent));
        Assert.Equal("0", await InitFlagAsync());
        Assert.Equal("A", (await _db.CarVinMasters.AsNoTracking().SingleAsync(c => c.VIN == "VIN1")).SellStatus);

        // D01 đã bán xe đi nên không bán được lần nữa; D02 bán tiếp cho D03 được, bán ngược về D01 thì không.
        Assert.Equal("ErrHTC.CmApp_DealerSales_CarInvalidFlagCurrent", await CheckAsync("D01", "D03"));
        Assert.Equal("ErrHTC.DealerSalesDealCreate_SellToDealer_SellCycle", await CheckAsync("D02", "D01"));
        Assert.Null(await CheckAsync("D02", "D03"));
    }

    [Fact]
    public async Task InvalidDateSellerCustomerOrOwner_IsBlocked()
    {
        Assert.Null(await CheckAsync("D01", "D02", date: Now.Date.AddHours(23)));   // cùng ngày, giờ sau vẫn hợp lệ
        Assert.Equal("ErrHTC.DealerSalesDealCreate_SellToDealer_InvalidDealDate", await CheckAsync("D01", "D02", date: Now.Date.AddDays(1)));
        Assert.Equal("ErrHTC.CommonAppData_MstDealerNotFound", await CheckAsync("", "D02"));
        Assert.Equal("ErrHTC.DealerSalesDealCreate_SellToDealer_CustomerNotFound", await CheckAsync("D01", "D04"));
        Assert.Equal("ErrHTC.CmApp_DealerSales_CarIdNotFound", await CheckAsync("D03", "D02"));
    }

    [Fact]
    public async Task CarWithoutInitDeal_UsesOrderingDealerAsFirstBuyer()
    {
        Assert.Equal("ErrHTC.CmApp_DealerSales_CarIdNotFound", await CheckAsync("D01", "D03", "VIN2"));

        var (_, detail) = await SellAsync("DTD1", "D02", "D03", "VIN2");
        Assert.Equal("VIN2", detail.CarId);
        Assert.Null(detail.DealNoPrevious);

        Assert.Equal("ErrHTC.CmApp_DealerSales_CarInvalidFlagCurrent", await CheckAsync("D02", "D01", "VIN2"));
        Assert.Equal("ErrHTC.DealerSalesDealCreate_SellToDealer_SellCycle", await CheckAsync("D03", "D02", "VIN2"));
    }

    [Fact]
    public async Task Revert_GivesCarBackToSeller()
    {
        var (deal, detail) = await SellAsync("DTD1", "D01", "D02");

        await DealerToDealerSale.RevertAsync(_db, Org, deal, [detail]);
        _db.Remove(detail);
        _db.Remove(deal);
        await _db.SaveChangesAsync();

        Assert.Equal("1", await InitFlagAsync());
        Assert.Equal("P", (await _db.CarVinMasters.AsNoTracking().SingleAsync(c => c.VIN == "VIN1")).SellStatus);
        Assert.Null(await CheckAsync("D01", "D02"));
    }
}

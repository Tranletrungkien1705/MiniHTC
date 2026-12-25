using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using MiniHTC.Data;
using MiniHTC.Models;
using MiniHTC.Modules.Legacy;
using Xunit;

namespace MiniHTC.Tests;

/// <summary>Sửa ngày giao dịch theo `DealerSalesDealUpdateDealDateMulti_New20230306` (2010.HTC Biz.HTC.WH.My.cs:18412).</summary>
public sealed class DealDateUpdaterTests : IAsyncLifetime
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
        var deal = new DealerDeal { OrgId = Org, DealNo = "DL1", DealerCode = "D01", SalesType = "F1", DlrContractNo = "HD1", FlagInitDeal = "0", DealDate = new(2026, 3, 20) };
        var minutes = new TranspDlvConfirm { OrgId = Org, DlvMinutesNo = "BB1", DealerCode = "D01" };
        _db.AddRange(deal, minutes);
        await _db.SaveChangesAsync();
        _db.AddRange(
            new DealerDealDetail { OrgId = Org, DealId = deal.Id, CarId = "CAR1", VIN = "VIN1", SBHOnlineCarId = "82" },
            new TranspDlvConfirmCar { OrgId = Org, TranspDlvConfirmId = minutes.Id, VIN = "VIN1", DlvStartDate = new(2026, 1, 31) },
            new DlrContract { OrgId = Org, DlrContractNo = "HD1", ApproveDTime = new(2026, 1, 15, 14, 30, 0) },
            new CarVinMaster { OrgId = Org, VIN = "VIN1", ModelCode = "M1" },
            new WarrantyExpires { OrgId = Org, ModelCode = "M1", WarrantyMonths = 37 },
            new HmcReport { OrgId = Org, DealNo = "DL1", VIN = "VIN1", PerformDate = new(2026, 3, 20) },
            new SbhOnline { OrgId = Org, DealNo = "DL1", VIN = "VIN1", CarId = "CAR1", PostStatus = "Posted" });
        await _db.SaveChangesAsync();
    }

    public async Task DisposeAsync() { await _db.DisposeAsync(); await _cn.DisposeAsync(); }

    private async Task<string?> ApplyAsync(DateTime date, string? vin = "vin1")
    {
        var error = await DealDateUpdater.ApplyAsync(_db, Org, await _db.DealerDeals.SingleAsync(d => d.DealNo == "DL1"), vin, date, Now, "htc");
        if (error is not null) Assert.False(_db.ChangeTracker.HasChanges());
        await _db.SaveChangesAsync();
        return error?.Code;
    }

    [Fact]
    public async Task SameDayAsDlvStart_UpdatesDealWarrantyReportAndHistory()
    {
        Assert.Null(await ApplyAsync(new(2026, 1, 31)));

        var deal = await _db.DealerDeals.AsNoTracking().SingleAsync();
        Assert.Equal((new DateTime(2026, 1, 31), new DateTime(2026, 1, 31)), (deal.DealDate, deal.CreatedDate));
        var detail = await _db.DealerDealDetails.AsNoTracking().SingleAsync();
        Assert.Equal(new DateTime(2026, 1, 31), detail.DeliveryDate);
        Assert.Equal(new DateTime(2029, 2, 28), detail.WarrantyExpiresDate);   // 31/01/2026 + 37 tháng, tháng 2 chỉ có 28 ngày
        Assert.Equal(new DateTime(2026, 1, 31), (await _db.HmcReports.AsNoTracking().SingleAsync()).PerformDate);
        Assert.Equal("Pending", (await _db.SbhOnlines.AsNoTracking().SingleAsync()).PostStatus);
        var his = await _db.DealDetailDealDateHisUpds.AsNoTracking().SingleAsync();
        Assert.Equal((new DateTime(2026, 3, 20), new DateTime(2026, 1, 31), "htc"), (his.DealDateOld!.Value, his.DealDateNew!.Value, his.UpdBy));
    }

    [Fact]
    public async Task DateBeforeContractApprovalOrDlvStart_IsBlocked()
    {
        Assert.Equal("ErrHTC.DealerSalesDealUpdateDealDateMulti_DealDateInvalid", await ApplyAsync(new(2026, 1, 14)));
        Assert.Equal("ErrHTC.DealerSalesDealUpdateDealDateMultiNotAllowSmallerDlvStartDate", await ApplyAsync(new(2026, 1, 30)));
        Assert.Equal(new DateTime(2026, 3, 20), (await _db.DealerDeals.AsNoTracking().SingleAsync()).DealDate);
    }

    [Fact]
    public async Task InitDealUnknownVinOrMissingWarranty_IsBlocked()
    {
        Assert.Equal("ErrHTC.CommonAppData_DealerSalesDealDetailNotFound", await ApplyAsync(new(2026, 2, 1), "VIN9"));

        (await _db.WarrantyExpiresList.SingleAsync()).FlagActive = "0";
        await _db.SaveChangesAsync();
        Assert.Equal("ErrHTC.DealerSalesDealUpdatePlateNoMulti_WarrantyExpiresNotFound", await ApplyAsync(new(2026, 2, 1)));

        (await _db.DealerDeals.SingleAsync()).FlagInitDeal = "1";
        await _db.SaveChangesAsync();
        Assert.Equal("ErrHTC.CmApp_DealerSales_FlagInitDealNotMatched", await ApplyAsync(new(2026, 2, 1)));
    }

    [Fact]
    public async Task NoMinutesForDealer_FallsBackToF7Seller_OtherwiseBlocked()
    {
        (await _db.TranspDlvConfirms.SingleAsync()).DealerCode = "D02";
        await _db.SaveChangesAsync();
        Assert.Equal("ErrHTC.DealerSalesDealUpdateDealDateMulti_DlvMinutesNotFound", await ApplyAsync(new(2026, 2, 1)));

        var f7 = new DealerDeal { OrgId = Org, DealNo = "DL0", DealerCode = "D02", SalesType = "F7" };
        _db.Add(f7);
        await _db.SaveChangesAsync();
        _db.Add(new DealerDealDetail { OrgId = Org, DealId = f7.Id, CarId = "CAR1", VIN = "VIN1" });
        await _db.SaveChangesAsync();
        Assert.Equal("ErrHTC.DealerSalesDealUpdateDealDateMultiNotAllowSmallerDlvStartDate", await ApplyAsync(new(2026, 1, 30)));
        Assert.Null(await ApplyAsync(new(2026, 2, 1)));
    }
}

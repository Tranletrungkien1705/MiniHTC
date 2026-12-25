using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using MiniHTC.Data;
using MiniHTC.Models;
using MiniHTC.Services;
using Xunit;

namespace MiniHTC.Tests;

public sealed class VinMaintainPeriodCalcTests
{
    private static readonly DateTime Store = new(2026, 1, 1);

    private static readonly List<MstMaintainType> Types =
    [
        new() { MtnTp = "PERMANENT", ModelCode = "TUCSON", MtnTimes = 0 },
        new() { MtnTp = "MTN30", ModelCode = "TUCSON", MtnTimes = 2 },
        new() { MtnTp = "MTN30", ModelCode = "ACCENT", MtnTimes = 2 }
    ];

    private static CarMaintenance Hist(long id, string type, int times, DateTime date) =>
        new() { Id = id, Vin = "V", MtnType = type, MtnTimes = times, MtnDate = date, MtnNextDate = date.AddDays(15) };

    private static VinMaintainPeriodRow Period(string vin, string? storage, params CarMaintenance[] hist) =>
        VinMaintainPeriodCalc.BuildPeriod(vin, "TUCSON", null, storage, Store, hist)!;

    [Fact]
    public void NewStockVin_IsDueFifteenDaysAfterStoreDate_AndPickedTwoDaysEarly()
    {
        var p = Period("V1", null);

        Assert.Equal(1, p.MtnTimesNext);
        Assert.Equal(new DateTime(2026, 1, 16), p.MtnNextDate);
        Assert.Empty(VinMaintainPeriodCalc.SelectDue([p], Types, "PERMANENT", 10, new DateTime(2026, 1, 13)));
        Assert.Single(VinMaintainPeriodCalc.SelectDue([p], Types, "PERMANENT", 10, new DateTime(2026, 1, 14)));
        Assert.Equal("PERMANENT", VinMaintainPeriodCalc.ResolveMtnTp(Types, "TUCSON", 1));
    }

    [Fact]
    public void SecondTime_GoesToStockSlip_NotPermanent()
    {
        var p = Period("V1", null, Hist(1, "MAINTAINANCE", 1, new DateTime(2026, 1, 16)));
        var today = new DateTime(2026, 2, 5);

        Assert.Equal(new DateTime(2026, 1, 31), p.MtnNextDate);
        Assert.Equal(5, p.OverDate(today));
        Assert.Empty(VinMaintainPeriodCalc.SelectDue([p], Types, "PERMANENT", 10, today));
        Assert.Single(VinMaintainPeriodCalc.SelectDue([p], Types, "STOCK", 10, today));
        Assert.Equal("MTN30", VinMaintainPeriodCalc.ResolveMtnTp(Types, "TUCSON", p.MtnTimesNext));
    }

    [Fact]
    public void Permanent_OnlyTakesEmptyStorageOrKnb_MostOverdueFirst()
    {
        var ext = Period("V-EXT", "KNB", Hist(1, "MANTAINNACEEXT", 1, new DateTime(2026, 1, 10)));
        var due = VinMaintainPeriodCalc.SelectDue(
            [ext, Period("V-KNB", "KNB"), Period("V-OTHER", "K01"), Period("V-NULL", "")],
            Types, "PERMANENT", 10, new DateTime(2026, 2, 1));

        Assert.Equal(0, ext.MtnTimes);
        Assert.Equal(new[] { "V-KNB", "V-NULL", "V-EXT" }, due.Select(x => x.Vin));
    }

    [Fact]
    public void DeliveredVin_LeavesPeriod_AndRestartsAtZeroWhenRetrieved()
    {
        var mtn = Hist(1, "MAINTAINANCE", 1, new DateTime(2026, 1, 16));
        var dlv = Hist(2, "DELIVERYORDER", 1, new DateTime(2026, 1, 20));
        var ret = Hist(3, "RETRIEVE", 1, new DateTime(2026, 1, 25));

        Assert.Null(VinMaintainPeriodCalc.BuildPeriod("V1", "TUCSON", null, null, Store, [mtn, dlv]));
        Assert.Equal(0, Period("V1", null, mtn, dlv, ret).MtnTimes);
    }

    [Theory]
    [InlineData("PERMANENT", "PERMANENT", true)]
    [InlineData("PERMANENT", "MTN30", false)]
    [InlineData("PERMANENT", null, false)]
    [InlineData("STOCK", "MTN30", true)]
    [InlineData("STOCK", null, true)]
    [InlineData("STOCK", "PERMANENT", false)]
    public void Import_ChecksMaintainType(string input, string? mtnTp, bool valid) =>
        Assert.Equal(valid, VinMaintainPeriodCalc.IsImportTypeValid(input, mtnTp));

    [Fact]
    public async Task LoadPeriods_KeepsOrgIsolation_AndSkipsDeliveredCars()
    {
        await using var cn = new SqliteConnection("DataSource=:memory:");
        await cn.OpenAsync();
        await using var db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(cn).Options);
        await db.Database.EnsureCreatedAsync();
        Guid org = Guid.NewGuid(), other = Guid.NewGuid();
        db.CarVinMasters.AddRange(
            new CarVinMaster { OrgId = org, VIN = "A1", ModelCode = "TUCSON", StoreDate = Store },
            new CarVinMaster { OrgId = org, VIN = "A2", ModelCode = "TUCSON", StoreDate = Store, DeliveryStatus = "F" },
            new CarVinMaster { OrgId = org, VIN = "A3", ModelCode = "TUCSON" },
            new CarVinMaster { OrgId = other, VIN = "B1", ModelCode = "TUCSON", StoreDate = Store });
        db.CarMaintenances.Add(new CarMaintenance { OrgId = other, Vin = "A1", MtnTimes = 7, MtnDate = Store });
        await db.SaveChangesAsync();

        var row = Assert.Single(await VinMaintainPeriodCalc.LoadPeriodsAsync(db, org));
        Assert.Equal("A1", row.Vin);
        Assert.Equal(0, row.MtnTimes);
        Assert.Empty(await VinMaintainPeriodCalc.LoadPeriodsAsync(db, org, ["B1"]));
    }
}

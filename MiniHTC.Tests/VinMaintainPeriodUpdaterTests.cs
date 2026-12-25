using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using MiniHTC.Data;
using MiniHTC.Models;
using MiniHTC.Modules.Legacy;
using Xunit;

namespace MiniHTC.Tests;

public sealed class VinMaintainPeriodUpdaterTests
{
    private static readonly Guid Org = Guid.NewGuid();
    private static readonly DateTime Now = new(2026, 12, 20, 14, 30, 0);

    private static async Task<(SqliteConnection Cn, AppDbContext Db)> OpenAsync()
    {
        var cn = new SqliteConnection("DataSource=:memory:");
        await cn.OpenAsync();
        var db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(cn).Options);
        await db.Database.EnsureCreatedAsync();
        return (cn, db);
    }

    private static StoFMaintainMain Line(string vin) => new()
    {
        OrgId = Org, SfMtnNo = "SFM01", VIN = vin, ModelCode = "TUCSON", StorageCodeCurrent = "K1", MtnStatusMain = "A",
        MtnExtStatusMain = "OUT", MtnExtStartDTime = new DateTime(2026, 12, 10, 9, 0, 0), MtnExtEndDTime = Now.Date, UserCodeMtnExt = "KTV01"
    };

    [Fact]
    public async Task Out_giu_so_lan_va_doi_ky_ke_tiep_them_15_ngay()
    {
        var (cn, db) = await OpenAsync();
        await using var _ = cn; await using var __ = db;
        db.CarVinMasters.Add(new CarVinMaster { OrgId = Org, VIN = "VIN1", ModelCode = "TUCSON", StorageCodeCurrent = "K2", StoreDate = new DateTime(2026, 11, 1) });
        db.CarMaintenances.Add(new CarMaintenance { OrgId = Org, Vin = "VIN1", MtnType = "MAINTAINANCE", MtnTimes = 2, MtnDate = new DateTime(2026, 12, 1) });
        db.CarMaintenances.Add(new CarMaintenance { OrgId = Guid.NewGuid(), Vin = "VIN1", MtnType = "MAINTAINANCE", MtnTimes = 9 });
        db.MstMaintainTypes.Add(new MstMaintainType { OrgId = Org, ModelCode = "TUCSON", MtnTimes = 2, MtnTp = "GOI2" });
        db.MstMaintainTypes.Add(new MstMaintainType { OrgId = Org, ModelCode = "TUCSON", MtnTimes = 3, MtnTp = "GOI3" });
        await db.SaveChangesAsync();

        Assert.NotNull(await VinMaintainPeriodUpdater.AddMtnExtOutAsync(db, Org, Line("VIN1"), Now, "tester"));
        await db.SaveChangesAsync();

        var h = await db.CarMaintenances.AsNoTracking().SingleAsync(x => x.OrgId == Org && x.MtnType == "MANTAINNACEEXT");
        Assert.Equal(2, h.MtnTimes);
        Assert.Equal("GOI2", h.MtnTp);
        Assert.Equal("SFM01", h.RefNo);
        Assert.Equal("K2", h.StorageCode);
        Assert.Equal(new DateTime(2026, 11, 1), h.StoreDate);
        Assert.Equal(new DateTime(2026, 12, 20), h.MtnDate);
        Assert.Equal(new DateTime(2027, 1, 4), h.MtnNextDate);
        Assert.Equal(new DateTime(2026, 12, 10), h.MtnExtStartDTime);
        Assert.Equal(new DateTime(2026, 12, 20), h.MtnExtEndDTime);
        Assert.Equal("tester", h.CreatedBy);
    }

    [Fact]
    public async Task Xe_moi_nhap_kho_co_ky_0_va_goi_PERMANENT()
    {
        var (cn, db) = await OpenAsync();
        await using var _ = cn; await using var __ = db;
        db.CarVinMasters.Add(new CarVinMaster { OrgId = Org, VIN = "VIN2", ModelCode = "ACCENT", StoreDate = new DateTime(2026, 12, 1) });
        await db.SaveChangesAsync();

        var h = await VinMaintainPeriodUpdater.AddMtnExtOutAsync(db, Org, Line("VIN2"), Now, "tester");

        Assert.NotNull(h);
        Assert.Equal(0, h!.MtnTimes);
        Assert.Equal("PERMANENT", h.MtnTp);
    }

    [Fact]
    public async Task Vin_chua_co_ky_bao_duong_bi_chan()
    {
        var (cn, db) = await OpenAsync();
        await using var _ = cn; await using var __ = db;
        // Kỳ của tổ chức khác không được tính.
        db.CarMaintenances.Add(new CarMaintenance { OrgId = Guid.NewGuid(), Vin = "VIN3", MtnTimes = 1 });
        await db.SaveChangesAsync();

        Assert.Null(await VinMaintainPeriodUpdater.AddMtnExtOutAsync(db, Org, Line("VIN3"), Now, "tester"));
        Assert.Empty(db.ChangeTracker.Entries<CarMaintenance>().Where(e => e.State == EntityState.Added));
    }
}

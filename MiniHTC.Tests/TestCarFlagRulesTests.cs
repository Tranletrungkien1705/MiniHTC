using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using MiniHTC.Data;
using MiniHTC.Models;
using MiniHTC.Modules.Legacy;
using Xunit;

namespace MiniHTC.Tests;

public sealed class TestCarFlagRulesTests
{
    private static readonly Guid Org = Guid.NewGuid();
    private static readonly DateTime Now = new(2026, 12, 25, 9, 0, 0);

    private static async Task<(SqliteConnection Cn, AppDbContext Db)> OpenAsync()
    {
        var cn = new SqliteConnection("DataSource=:memory:");
        await cn.OpenAsync();
        var db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(cn).Options);
        await db.Database.EnsureCreatedAsync();
        return (cn, db);
    }

    private static CarVinMaster Car(string? flag, Guid? org = null) =>
        new() { OrgId = org ?? Org, CarId = "CAR1", VIN = "VIN1", FlagActive = "1", FlagTestCar = flag };

    private static CarTestCarDtl Line(string status, long testCarId = 1) =>
        new() { OrgId = Org, TestCarId = testCarId, CarId = "CAR1", VIN = "VIN1", TestCarStatusDtl = status };

    [Fact]
    public async Task Bat_co_khi_ket_thuc_roi_huy_dong_thi_tat_co()
    {
        var (cn, db) = await OpenAsync();
        await using var _ = cn; await using var __ = db;
        var other = Guid.NewGuid();
        var line = Line("F");
        db.AddRange(Car("0"), Car("0", other), line);
        await db.SaveChangesAsync();

        await TestCarFlagRules.SetFlagAsync(db, Org, [line], TestCarFlagRules.Active, Now, "tester");
        await db.SaveChangesAsync();

        var car = await db.CarVinMasters.AsNoTracking().SingleAsync(c => c.OrgId == Org);
        Assert.Equal("1", car.FlagTestCar);
        Assert.Equal(Now, car.LogLUDateTime);
        Assert.Equal("tester", car.LogLUBy);
        Assert.Equal("0", (await db.CarVinMasters.AsNoTracking().SingleAsync(c => c.OrgId == other)).FlagTestCar);
        Assert.NotNull(await TestCarFlagRules.CheckCarsFreeAsync(db, Org, ["car1"]));

        Assert.Null(await TestCarFlagRules.ApplyLineActionAsync(db, Org, line, cancel: true, Now, "tester"));

        Assert.Equal("C", (await db.CarTestCarDtls.AsNoTracking().SingleAsync()).TestCarStatusDtl);
        Assert.Equal("0", (await db.CarVinMasters.AsNoTracking().SingleAsync(c => c.OrgId == Org)).FlagTestCar);
        Assert.Null(await TestCarFlagRules.CheckCarsFreeAsync(db, Org, ["CAR1"]));
    }

    [Theory]
    [InlineData(true, "F", "0")]   // huỷ: cờ đang tắt
    [InlineData(true, "A", "1")]   // huỷ: dòng chưa kết thúc
    [InlineData(false, "A", "1")]  // từ chối: cờ đang bật
    [InlineData(false, "F", "0")]  // từ chối: dòng không ở A
    public async Task Sai_co_hoac_sai_trang_thai_dong_thi_chan(bool cancel, string status, string flag)
    {
        var (cn, db) = await OpenAsync();
        await using var _ = cn; await using var __ = db;
        var line = Line(status);
        db.AddRange(Car(flag), line);
        await db.SaveChangesAsync();

        Assert.NotNull(await TestCarFlagRules.ApplyLineActionAsync(db, Org, line, cancel, Now, "tester"));
        Assert.Equal(status, line.TestCarStatusDtl);
    }

    [Fact]
    public async Task Tu_choi_dong_dua_ve_P_va_chan_khi_xe_con_o_de_nghi_F_khac()
    {
        var (cn, db) = await OpenAsync();
        await using var _ = cn; await using var __ = db;
        var line = Line("A");
        db.AddRange(Car("0"), line);
        await db.SaveChangesAsync();

        Assert.Null(await TestCarFlagRules.ApplyLineActionAsync(db, Org, line, cancel: false, Now, "tester"));
        Assert.Equal("P", line.TestCarStatusDtl);

        line.TestCarStatusDtl = "A";
        db.Add(Line("F", 2));
        await db.SaveChangesAsync();
        Assert.NotNull(await TestCarFlagRules.ApplyLineActionAsync(db, Org, line, cancel: false, Now, "tester"));
    }

    [Theory]
    [InlineData("P", true)]
    [InlineData("A", false)]
    [InlineData("F", false)]
    [InlineData("R", false)]
    public void Chi_sua_xoa_khi_cho_duyet(string status, bool ok) =>
        Assert.Equal(ok, TestCarFlagRules.CheckEditable(new CarTestCar { TestCarStatus = status }) is null);
}

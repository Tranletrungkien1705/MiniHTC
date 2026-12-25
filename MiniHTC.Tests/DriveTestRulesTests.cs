using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using MiniHTC.Data;
using MiniHTC.Models;
using MiniHTC.Modules.Legacy;
using Xunit;

namespace MiniHTC.Tests;

/// <summary>Quản lý khách lái thử theo `FrmMngTestDriver` (2010.HTC).</summary>
public sealed class DriveTestRulesTests
{
    private static readonly DateTime D9 = new(2026, 5, 9);
    private static readonly DateTime D10 = new(2026, 5, 10);
    private static readonly DateTime D11 = new(2026, 5, 11);

    [Theory]
    [InlineData("SHOWROOM", "SHOWROOM")]
    [InlineData(" event ", "EVENT")]
    [InlineData("KHAC", null)]
    [InlineData("", null)]
    [InlineData(null, null)]
    public void Nhom_lai_thu_chi_nhan_showroom_hoac_su_kien(string? input, string? expected) =>
        Assert.Equal(expected, DriveTestRules.ParseGroup(input));

    [Theory]
    [InlineData("P", true)]
    [InlineData("A", false)]
    [InlineData("R", false)]
    public void Chi_sua_duoc_luot_o_trang_thai_P(string status, bool ok) =>
        Assert.Equal(ok, DriveTestRules.EditError(new DriveTest { DriverTestStatus = status }) is null);

    [Fact]
    public async Task Loc_theo_nhom_ngay_tao_va_ngay_lai_thu()
    {
        await using var cn = new SqliteConnection("DataSource=:memory:");
        await cn.OpenAsync();
        await using var db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(cn).Options);
        await db.Database.EnsureCreatedAsync();
        db.DriveTests.AddRange(
            new DriveTest { DriveTestCode = "S9", DriverTestGroup = "SHOWROOM", CreatedAt = D9.AddHours(8), DriveDate = D9 },
            new DriveTest { DriveTestCode = "E10", DriverTestGroup = "EVENT", CreatedAt = D10.AddHours(8), DriveDate = D10 },
            new DriveTest { DriveTestCode = "CU", CreatedAt = D11.AddHours(8), DriveDate = D9 });
        await db.SaveChangesAsync();

        Task<List<string>> Find(string? group = null, DateTime? cf = null, DateTime? ct = null, DateTime? df = null, DateTime? dt = null) =>
            DriveTestRules.Filter(db.DriveTests, group, cf, ct, df, dt).OrderBy(d => d.Id).Select(d => d.DriveTestCode).ToListAsync();

        Assert.Equal(new[] { "S9", "E10", "CU" }, await Find());
        Assert.Equal(new[] { "E10" }, await Find(group: "event"));
        Assert.Empty(await Find(group: "KHAC"));
        Assert.Equal(new[] { "E10", "CU" }, await Find(cf: D10));
        // Nguồn so với 0 giờ của "Đến ngày": lượt tạo 08:00 ngày 10 chỉ có khi chọn đến ngày 11.
        Assert.Equal(new[] { "S9" }, await Find(ct: D10));
        Assert.Equal(new[] { "S9", "E10" }, await Find(ct: D11));
        Assert.Equal(new[] { "E10" }, await Find(df: D10));
        Assert.Equal(new[] { "S9", "E10", "CU" }, await Find(dt: D10));
        Assert.Equal(new[] { "S9", "CU" }, await Find(dt: D9));
    }
}

using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using MiniHTC.Data;
using MiniHTC.Models;
using MiniHTC.Modules.Legacy;
using Xunit;

namespace MiniHTC.Tests;

public sealed class GpsInSlipEditorTests
{
    private static readonly Guid Org = Guid.NewGuid();
    private static readonly Guid OtherOrg = Guid.NewGuid();
    private static readonly DateTime Created = new(2026, 12, 10, 23, 30, 0);
    private static readonly DateTime Now = new(2026, 12, 20, 14, 30, 0);

    private static async Task<(SqliteConnection Cn, AppDbContext Db)> OpenAsync(string status = "P", string type = "FIRST_IN")
    {
        var cn = new SqliteConnection("DataSource=:memory:");
        await cn.OpenAsync();
        var db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(cn).Options);
        await db.Database.EnsureCreatedAsync();
        foreach (var org in new[] { Org, OtherOrg })
        {
            var slip = new GpsIn { OrgId = org, SFGPSInNo = "GPSIN01", GpsInType = type, StorageCode = "STOGPS", Remark = "cũ", GPSInStatus = status, CreatedAt = Created, CreateBy = "lap" };
            db.GpsIns.Add(slip);
            await db.SaveChangesAsync();
            db.GpsInDetails.Add(new GpsInDetail { OrgId = org, InId = slip.Id, GpsDvNo = "DV1", GpsBoxNo = "BOX1", MapStatus = "1" });
            db.GpsInDetails.Add(new GpsInDetail { OrgId = org, InId = slip.Id, GpsDvNo = "DV2", GpsBoxNo = "BOX1" });
        }
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        return (cn, db);
    }

    private static Task<(GpsIn? Slip, string? Error)> EditAsync(AppDbContext db, string? remark, params GpsInDeviceLine[] lines) =>
        GpsInSlipEditor.UpdateAsync(db, Org, "gpsin01", new GpsInUpdateDto(remark, lines.ToList()), Now, "sua");

    [Fact]
    public async Task Sua_phieu_cho_duyet_thay_dong_thiet_bi_va_giu_nguoi_lap()
    {
        var (cn, db) = await OpenAsync();
        await using var _ = cn; await using var __ = db;

        var (_, error) = await EditAsync(db, " mới ", new GpsInDeviceLine("dv1", "BOX1", "trầy"), new GpsInDeviceLine("DV3", "BOX2", null));

        Assert.Null(error);
        db.ChangeTracker.Clear();
        var slip = await db.GpsIns.SingleAsync(x => x.OrgId == Org);
        Assert.Equal("mới", slip.Remark);
        Assert.Equal("P", slip.GPSInStatus);
        Assert.Equal(Created, slip.CreatedAt);
        Assert.Equal("lap", slip.CreateBy);
        Assert.Equal(Now, slip.LUDateTime);
        Assert.Equal("sua", slip.LUBy);
        var rows = await db.GpsInDetails.Where(x => x.OrgId == Org).OrderBy(x => x.GpsDvNo).ToListAsync();
        Assert.Equal(new[] { "DV1", "DV3" }, rows.Select(x => x.GpsDvNo));
        Assert.Equal(new[] { "1", "0" }, rows.Select(x => x.MapStatus));
        Assert.Equal("trầy", rows[0].Remark);
        Assert.All(rows, x => Assert.Equal("P", x.GPSInStatusDtl));
        // Phiếu trùng số của tổ chức khác không đổi.
        Assert.Equal("cũ", (await db.GpsIns.SingleAsync(x => x.OrgId == OtherOrg)).Remark);
        Assert.Equal(2, await db.GpsInDetails.CountAsync(x => x.OrgId == OtherOrg));
    }

    [Fact]
    public async Task Phieu_da_duyet_khong_sua_duoc()
    {
        var (cn, db) = await OpenAsync("A");
        await using var _ = cn; await using var __ = db;

        Assert.NotNull((await EditAsync(db, "mới", new GpsInDeviceLine("DV1", null, null))).Error);
        Assert.False(db.ChangeTracker.HasChanges());
    }

    [Fact]
    public async Task Danh_sach_trong_trung_hoac_ghi_chu_qua_dai_bi_chan()
    {
        var (cn, db) = await OpenAsync();
        await using var _ = cn; await using var __ = db;

        Assert.NotNull((await EditAsync(db, "mới")).Error);
        Assert.NotNull((await EditAsync(db, "mới", new GpsInDeviceLine("DV1", null, null), new GpsInDeviceLine("dv1 ", null, null))).Error);
        Assert.NotNull((await EditAsync(db, new string('x', 401), new GpsInDeviceLine("DV1", null, null))).Error);
        Assert.False(db.ChangeTracker.HasChanges());
        var (missing, missingError) = await GpsInSlipEditor.UpdateAsync(db, Org, "KHONGCO", new GpsInUpdateDto(null, null), Now, "sua");
        Assert.Null(missing);
        Assert.Null(missingError);
    }

    [Theory]
    [InlineData("FIRST_IN", null, true)]
    [InlineData("FIRST_IN", "000", false)]
    [InlineData("RE_IN", null, false)]
    [InlineData("RE_IN", "000", true)]
    [InlineData("RE_IN", "100", false)]
    [InlineData("RE_IN", "010", false)]
    [InlineData("RE_IN", "001", false)]
    [InlineData("KHAC", null, false)]
    public async Task Kiem_ton_theo_loai_nhap(string type, string? axes, bool ok)
    {
        var (cn, db) = await OpenAsync(type: type);
        await using var _ = cn; await using var __ = db;
        if (axes is not null)
        {
            db.GpsBalances.Add(new GpsBalance { OrgId = Org, GpsDvNo = "DV1", StorageCode = "STOGPS", BlockStatus = axes[..1], InStatus = axes[1..2], MapStatus = axes[2..] });
            await db.SaveChangesAsync();
        }

        Assert.Equal(ok, (await EditAsync(db, null, new GpsInDeviceLine("DV1", null, null))).Error is null);
    }

    [Theory]
    [InlineData("in01", null, null, null, null, 1)]
    [InlineData("02", null, null, null, null, 0)]
    [InlineData(null, "FIRST_IN", "v2", "2026-12-10", "2026-12-10", 1)]
    [InlineData(null, "RE_IN", null, null, null, 0)]
    [InlineData(null, null, "DV9", null, null, 0)]
    [InlineData(null, null, null, "2026-12-11", null, 0)]
    [InlineData(null, null, null, null, "2026-12-09", 0)]
    public async Task Loc_phieu(string? no, string? type, string? device, string? from, string? to, int expected)
    {
        var (cn, db) = await OpenAsync();
        await using var _ = cn; await using var __ = db;
        static DateTime? Day(string? s) => s is null ? null : DateTime.Parse(s, System.Globalization.CultureInfo.InvariantCulture);

        Assert.Equal(expected, await GpsInSlipEditor.Filter(db, db.GpsIns.Where(x => x.OrgId == Org), no, type, device, Day(from), Day(to)).CountAsync());
    }
}

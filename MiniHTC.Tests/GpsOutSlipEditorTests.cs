using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using MiniHTC.Data;
using MiniHTC.Models;
using MiniHTC.Modules.Legacy;
using Xunit;

namespace MiniHTC.Tests;

public sealed class GpsOutSlipEditorTests
{
    private static readonly Guid Org = Guid.NewGuid();
    private static readonly Guid OtherOrg = Guid.NewGuid();
    private static readonly DateTime Created = new(2026, 12, 10, 23, 30, 0);
    private static readonly DateTime Now = new(2026, 12, 20, 14, 30, 0);

    /// <summary>Phiếu GPSOUT01 có thiết bị 101 và 102; 103 còn rảnh; 104 nằm trong phiếu chờ duyệt GPSOUT02.</summary>
    private static async Task<(SqliteConnection Cn, AppDbContext Db)> OpenAsync(string status = "P")
    {
        var cn = new SqliteConnection("DataSource=:memory:");
        await cn.OpenAsync();
        var db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(cn).Options);
        await db.Database.EnsureCreatedAsync();
        foreach (var org in new[] { Org, OtherOrg })
        {
            var slip = new GpsOut { OrgId = org, SFGPSOutNo = "GPSOUT01", StorageCode = "STOGPS", UserCodeReceived = "nhan", Remark = "cũ", GPSOutStatus = status, CreatedAt = Created, CreateBy = "lap" };
            var other = new GpsOut { OrgId = org, SFGPSOutNo = "GPSOUT02", StorageCode = "STOGPS", CreatedAt = Now };
            db.GpsOuts.AddRange(slip, other);
            await db.SaveChangesAsync();
            db.GpsOutDetails.AddRange(
                new GpsOutDetail { OrgId = org, OutId = slip.Id, GpsDvNo = "101", GpsBoxNo = "BOX1", MapStatus = "1" },
                new GpsOutDetail { OrgId = org, OutId = slip.Id, GpsDvNo = "102", GpsBoxNo = "BOX1", MapStatus = "1" },
                new GpsOutDetail { OrgId = org, OutId = other.Id, GpsDvNo = "104", GpsBoxNo = "BOX2", MapStatus = "1" });
            foreach (var (dv, box) in new[] { ("101", "BOX1"), ("102", "BOX1"), ("103", "BOX2"), ("104", "BOX2") })
            {
                db.GpsBalances.Add(new GpsBalance { OrgId = org, GpsDvNo = dv, StorageCode = "STOGPS", InStatus = "1" });
                db.GpsInDetails.Add(new GpsInDetail { OrgId = org, InId = 1, GpsDvNo = dv, GpsBoxNo = box, MapStatus = dv == "103" ? "0" : "1" });
            }
        }
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        return (cn, db);
    }

    private static GpsOutDeviceLine Line(string no, string? remark = null) => new(no, "BOX", remark);

    private static Task<(GpsOut? Slip, string? Error)> EditAsync(AppDbContext db, string? remark, params GpsOutDeviceLine[] lines) =>
        GpsOutSlipEditor.UpdateAsync(db, Org, "gpsout01", new GpsOutUpdateDto(" moi ", remark, lines.ToList()), Now, "sua");

    [Fact]
    public async Task Sua_phieu_cho_duyet_them_xoa_thiet_bi_va_giu_nguoi_lap()
    {
        var (cn, db) = await OpenAsync();
        await using var _ = cn; await using var __ = db;

        var (_, error) = await EditAsync(db, " mới ", Line("101", "trầy"), Line("103"));

        Assert.Null(error);
        db.ChangeTracker.Clear();
        var slip = await db.GpsOuts.SingleAsync(x => x.OrgId == Org && x.SFGPSOutNo == "GPSOUT01");
        Assert.Equal(("P", "mới", "moi", "STOGPS"), (slip.GPSOutStatus, slip.Remark, slip.UserCodeReceived, slip.StorageCode));
        Assert.Equal((Created, "lap"), (slip.CreatedAt, slip.CreateBy));
        Assert.Equal((Now, "sua"), (slip.LUDateTime!.Value, slip.LUBy));
        var rows = await db.GpsOutDetails.Where(x => x.OutId == slip.Id).OrderBy(x => x.GpsDvNo).ToListAsync();
        Assert.Equal(new[] { "101", "103" }, rows.Select(x => x.GpsDvNo));
        Assert.Equal("trầy", rows[0].Remark);
        Assert.All(rows, x => Assert.Equal("P", x.GPSOutStatusDtl));
        // 102 bị gỡ khỏi phiếu nên được nhả, 103 vừa thêm nên bị giữ.
        var marks = await db.GpsInDetails.Where(x => x.OrgId == Org).OrderBy(x => x.GpsDvNo).Select(x => x.MapStatus).ToListAsync();
        Assert.Equal(new[] { "1", "0", "1", "1" }, marks);
        // Phiếu trùng số của tổ chức khác không đổi.
        Assert.Equal("cũ", (await db.GpsOuts.SingleAsync(x => x.OrgId == OtherOrg && x.SFGPSOutNo == "GPSOUT01")).Remark);
        Assert.Equal(3, await db.GpsOutDetails.CountAsync(x => x.OrgId == OtherOrg));
    }

    [Fact]
    public async Task Phieu_da_duyet_khong_sua_va_khong_nap_tep_duoc()
    {
        var (cn, db) = await OpenAsync("A");
        await using var _ = cn; await using var __ = db;

        Assert.NotNull((await EditAsync(db, "mới", Line("101"))).Error);
        Assert.NotNull((await GpsOutSlipEditor.ScanAsync(db, Org, "GPSOUT01", new GpsOutScanDto("103", null))).Error);
        Assert.False(db.ChangeTracker.HasChanges());
    }

    [Fact]
    public async Task Danh_sach_khong_hop_le_bi_chan()
    {
        var (cn, db) = await OpenAsync();
        await using var _ = cn; await using var __ = db;

        Assert.NotNull((await EditAsync(db, null)).Error);
        Assert.NotNull((await EditAsync(db, null, Line("101"), Line("101 "))).Error);
        Assert.NotNull((await EditAsync(db, new string('x', 401), Line("101"))).Error);
        Assert.NotNull((await EditAsync(db, null, Line("999"))).Error);
        Assert.Contains("GPSOUT02", (await EditAsync(db, null, Line("104"))).Error);
        Assert.False(db.ChangeTracker.HasChanges());
        var (missing, missingError) = await GpsOutSlipEditor.UpdateAsync(db, Org, "KHONGCO", new GpsOutUpdateDto(null, null, null), Now, "sua");
        Assert.Null(missing);
        Assert.Null(missingError);
    }

    [Theory]
    [InlineData("0", "1", "0", true)]
    [InlineData("1", "1", "0", false)]
    [InlineData("0", "0", "0", false)]
    [InlineData("0", "1", "1", false)]
    public async Task Kiem_ba_truc_ton_kho(string block, string inStock, string map, bool ok)
    {
        var (cn, db) = await OpenAsync();
        await using var _ = cn; await using var __ = db;
        var bal = await db.GpsBalances.SingleAsync(x => x.OrgId == Org && x.GpsDvNo == "103");
        (bal.BlockStatus, bal.InStatus, bal.MapStatus) = (block, inStock, map);
        await db.SaveChangesAsync();

        Assert.Equal(ok, (await EditAsync(db, null, Line("103"))).Error is null);
    }

    [Fact]
    public async Task Nap_tep_quet_bo_dong_khong_phai_so_va_lay_lan_quet_cuoi()
    {
        var (cn, db) = await OpenAsync();
        await using var _ = cn; await using var __ = db;

        // Quét 103, 101, 103: mã 103 lấy lần cuối nên đứng sau 101; 101 đã có trên lưới bị chuyển xuống cuối, mất ghi chú.
        var (devices, error) = await GpsOutSlipEditor.ScanAsync(db, Org, "gpsout01",
            new GpsOutScanDto("BOX2\r\n103\r\n\r\n 101 \r\n103\r\n", [Line("101", "trầy"), Line("102", "giữ")]));

        Assert.Null(error);
        Assert.Equal(new[] { Line("102", "giữ"), new GpsOutDeviceLine("101", "BOX1", ""), new GpsOutDeviceLine("103", "BOX2", "") }, devices);
        Assert.Equal(2, await db.GpsOutDetails.CountAsync(x => x.OrgId == Org && (x.GpsDvNo == "101" || x.GpsDvNo == "102")));
    }

    [Fact]
    public async Task Tep_quet_trong_hoac_co_ma_la_bi_tu_choi_ca_tep()
    {
        var (cn, db) = await OpenAsync();
        await using var _ = cn; await using var __ = db;

        Assert.Equal("Dữ liệu máy quét trống!", (await GpsOutSlipEditor.ScanAsync(db, Org, "GPSOUT01", new GpsOutScanDto("", null))).Error);
        var (devices, error) = await GpsOutSlipEditor.ScanAsync(db, Org, "GPSOUT01", new GpsOutScanDto("103\n999", null));
        Assert.Null(devices);
        Assert.Equal("Mã ID GPS '999' không có trong hệ thống!", error);
    }

    [Theory]
    [InlineData("out01", null, null, null, 1)]
    [InlineData("99", null, null, null, 0)]
    [InlineData(null, "02", "2026-12-10", "2026-12-10", 1)]
    [InlineData(null, "999", null, null, 0)]
    [InlineData("out01", null, "2026-12-11", null, 0)]
    [InlineData(null, null, null, "2026-12-09", 0)]
    [InlineData(null, null, null, null, 2)]
    public async Task Loc_phieu(string? no, string? device, string? from, string? to, int expected)
    {
        var (cn, db) = await OpenAsync();
        await using var _ = cn; await using var __ = db;
        static DateTime? Day(string? s) => s is null ? null : DateTime.Parse(s, System.Globalization.CultureInfo.InvariantCulture);

        Assert.Equal(expected, await GpsOutSlipEditor.Filter(db, db.GpsOuts.Where(x => x.OrgId == Org), no, device, Day(from), Day(to)).CountAsync());
    }
}

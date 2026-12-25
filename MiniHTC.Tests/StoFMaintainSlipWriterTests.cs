using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using MiniHTC.Data;
using MiniHTC.Models;
using MiniHTC.Modules.Legacy;
using Xunit;

namespace MiniHTC.Tests;

public sealed class StoFMaintainSlipWriterTests
{
    private static readonly Guid Org = Guid.NewGuid();
    private static readonly Guid OtherOrg = Guid.NewGuid();
    private static readonly DateTime Now = new(2026, 12, 20, 14, 30, 0);

    private static async Task<(SqliteConnection Cn, AppDbContext Db)> OpenAsync(string mtnStatus)
    {
        var cn = new SqliteConnection("DataSource=:memory:");
        await cn.OpenAsync();
        var db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(cn).Options);
        await db.Database.EnsureCreatedAsync();
        foreach (var org in new[] { Org, OtherOrg })
        {
            var slip = new StoFMaintain { OrgId = org, SfMtnNo = "SFM01", MtnType = "STOCK", MtnStatus = mtnStatus, QtyVIN = 2 };
            db.StoFMaintains.Add(slip);
            await db.SaveChangesAsync();
            foreach (var vin in new[] { "VIN1", "VIN2" })
            {
                db.StoFMaintainMains.Add(new StoFMaintainMain { OrgId = org, StoFMaintainId = slip.Id, SfMtnNo = "SFM01", VIN = vin, MtnTp = "GOI1", ModelCode = "TUCSON" });
                db.StoFMaintainMixes.Add(new StoFMaintainMix { OrgId = org, SF_MtnNo = "SFM01", VIN = vin, MtnTkCode = "T1", MtnTkItemCode = "I1", MtnVal = "", MtnStatusMix = mtnStatus });
            }
        }
        db.MstMaintainTaskItems.Add(new MstMaintainTaskItem { OrgId = Org, MtnTkCode = "T1", MtnTkItemCode = "I1" });
        db.MstMaintainTaskItems.Add(new MstMaintainTaskItem { OrgId = Org, MtnTkCode = "T1", MtnTkItemCode = "I2" });
        db.MstMaintainTaskItems.Add(new MstMaintainTaskItem { OrgId = Org, MtnTkCode = "T1", MtnTkItemCode = "OFF", FlagActive = "0" });
        db.MstMaintainTaskItems.Add(new MstMaintainTaskItem { OrgId = OtherOrg, MtnTkCode = "T1", MtnTkItemCode = "KHAC" });
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        return (cn, db);
    }

    private static async Task<string?> EvalAsync(AppDbContext db, params StoFMaintainEvalMix[] mixes)
    {
        var mains = await db.StoFMaintainMains.Where(x => x.OrgId == Org).ToListAsync();
        return await StoFMaintainSlipWriter.ReplaceEvalMixesAsync(db, Org, "SFM01", mains, new[] { "VIN1" }, mixes, Now, "tester");
    }

    [Fact]
    public async Task Xoa_phieu_cho_duyet_xoa_ca_hai_bang_con_dung_to_chuc()
    {
        var (cn, db) = await OpenAsync("P");
        await using var _ = cn; await using var __ = db;

        Assert.Equal((true, (string?)null), await StoFMaintainSlipWriter.DeleteAsync(db, Org, "SFM01"));
        await db.SaveChangesAsync();

        Assert.Equal(OtherOrg, (await db.StoFMaintains.AsNoTracking().SingleAsync()).OrgId);
        Assert.All(await db.StoFMaintainMains.AsNoTracking().ToListAsync(), x => Assert.Equal(OtherOrg, x.OrgId));
        Assert.Equal(2, await db.StoFMaintainMains.CountAsync());
        Assert.All(await db.StoFMaintainMixes.AsNoTracking().ToListAsync(), x => Assert.Equal(OtherOrg, x.OrgId));
        Assert.Equal(2, await db.StoFMaintainMixes.CountAsync());
        // Xóa lại phiếu không còn: nguồn trả thành công.
        Assert.Equal((false, (string?)null), await StoFMaintainSlipWriter.DeleteAsync(db, Org, "SFM01"));
    }

    [Fact]
    public async Task Phieu_da_duyet_khong_xoa_duoc()
    {
        var (cn, db) = await OpenAsync("A");
        await using var _ = cn; await using var __ = db;

        var (deleted, error) = await StoFMaintainSlipWriter.DeleteAsync(db, Org, "SFM01");

        Assert.False(deleted);
        Assert.NotNull(error);
        Assert.False(db.ChangeTracker.HasChanges());
    }

    [Fact]
    public async Task Luu_danh_gia_doi_OK_NG_va_thay_dong_cu_cua_xe()
    {
        var (cn, db) = await OpenAsync("A");
        await using var _ = cn; await using var __ = db;

        Assert.Null(await EvalAsync(db,
            new StoFMaintainEvalMix("vin1", null, null, "T1", "I1", "ok", null),
            new StoFMaintainEvalMix("VIN1", null, null, "T1", "I2", "NG", "Lốp non")));
        await db.SaveChangesAsync();

        var rows = await db.StoFMaintainMixes.AsNoTracking().Where(x => x.OrgId == Org && x.VIN == "VIN1").OrderBy(x => x.MtnTkItemCode).ToListAsync();
        Assert.Equal(new[] { "1", "0" }, rows.Select(x => x.MtnVal));
        Assert.All(rows, x => { Assert.Equal("A", x.MtnStatusMix); Assert.Equal("GOI1", x.MtnTp); Assert.Equal("TUCSON", x.ModelCode); Assert.Equal("tester", x.LogLUBy); });
        Assert.Equal("Lốp non", rows[1].Remark);
        // Xe không nằm trong lượt lưu và tổ chức khác giữ nguyên.
        Assert.Equal(1, await db.StoFMaintainMixes.CountAsync(x => x.OrgId == Org && x.VIN == "VIN2"));
        Assert.Equal(2, await db.StoFMaintainMixes.CountAsync(x => x.OrgId == OtherOrg));
    }

    [Theory]
    [InlineData("VIN1", "OFF")]
    [InlineData("VIN1", "KHAC")]
    [InlineData("VIN9", "I1")]
    public async Task Hang_muc_hoac_xe_khong_hop_le_bi_chan(string vin, string item)
    {
        var (cn, db) = await OpenAsync("A");
        await using var _ = cn; await using var __ = db;

        Assert.NotNull(await EvalAsync(db, new StoFMaintainEvalMix(vin, null, null, "T1", item, "OK", null)));
        Assert.False(db.ChangeTracker.HasChanges());
    }

    [Fact]
    public async Task Thieu_hang_muc_bi_chan()
    {
        var (cn, db) = await OpenAsync("A");
        await using var _ = cn; await using var __ = db;

        Assert.NotNull(await EvalAsync(db));
        Assert.False(db.ChangeTracker.HasChanges());
    }
}

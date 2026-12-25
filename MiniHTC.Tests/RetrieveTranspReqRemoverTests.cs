using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using MiniHTC.Data;
using MiniHTC.Models;
using MiniHTC.Modules.Legacy;
using Xunit;

namespace MiniHTC.Tests;

/// <summary>Sto_TranspReq_Del_New20181119 nhánh CARRETRIEVE (Biz.HTC.WH.cs:108634).</summary>
public sealed class RetrieveTranspReqRemoverTests
{
    private static readonly Guid Org = Guid.NewGuid();
    private static readonly DateTime Created = new(2026, 12, 20, 15, 0, 0);

    private static async Task<(SqliteConnection Cn, AppDbContext Db)> OpenAsync(string? refOrdNo = "TH01", string type = "Retrieve")
    {
        var cn = new SqliteConnection("DataSource=:memory:");
        await cn.OpenAsync();
        var db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(cn).Options);
        await db.Database.EnsureCreatedAsync();

        var req = new RetrieveRequest { OrgId = Org, TranspReqNo = "RTR001", TranspReqType = type, TransporterCode = "VT1", TranspReqStatus = "A", CreatedDate = Created };
        db.RetrieveRequests.Add(req);
        await db.SaveChangesAsync();
        foreach (var vin in new[] { "VIN1", "VIN2" })
            db.RetrieveReqCars.Add(new RetrieveReqCar { OrgId = Org, ReqId = req.Id, Vin = vin, CarId = "C-" + vin, RefOrdNo = refOrdNo, TranspReqDtlStatus = "A" });
        await db.SaveChangesAsync();
        return (cn, db);
    }

    private static async Task AddRetrieveAsync(AppDbContext db, string orderNo, DateTime? outDate, DateTime? endDate)
    {
        db.CarRetrieves.Add(new CarRetrieve { OrgId = Org, Code = orderNo, RetrieveOrderNo = orderNo, Vin = "VIN1", CarId = "C-VIN1", RetrieveOutDate = outDate, RetrieveEndDate = endDate });
        await db.SaveChangesAsync();
    }

    [Fact]
    public async Task Xoa_tung_xe_va_xoa_phieu_khi_het_xe()
    {
        var (cn, db) = await OpenAsync();
        await using var _ = cn; await using var __ = db;
        await AddRetrieveAsync(db, "TH01", null, null);

        var first = await RetrieveTranspReqRemover.RemoveCarsAsync(db, Org, " rtr001 ", new[] { "vin1" });
        Assert.Equal((1, false, (string?)null), (first.DeletedCars, first.RequestDeleted, first.Error));
        Assert.Equal("VIN2", (await db.RetrieveReqCars.SingleAsync()).Vin);

        Assert.True((await RetrieveTranspReqRemover.RemoveCarsAsync(db, Org, "RTR001", new[] { "VIN2" })).RequestDeleted);
        Assert.False(await db.RetrieveRequests.AnyAsync());
    }

    [Theory]
    [InlineData("A", "P", true)]
    [InlineData("R", "P", false)]
    [InlineData("A", "C", false)]
    public async Task Chi_bien_ban_con_hieu_luc_hai_phia_moi_chan(string from, string to, bool blocked)
    {
        var (cn, db) = await OpenAsync();
        await using var _ = cn; await using var __ = db;
        var m = new TranspDlvConfirm { OrgId = Org, DlvMinutesNo = "BB1", TranspReqNo = "RTR001", FDlvMnStatus = from, TDlvMnStatus = to };
        db.TranspDlvConfirms.Add(m);
        await db.SaveChangesAsync();
        db.TranspDlvConfirmCars.Add(new TranspDlvConfirmCar { OrgId = Org, TranspDlvConfirmId = m.Id, VIN = "VIN1" });
        await db.SaveChangesAsync();

        var r = await RetrieveTranspReqRemover.RemoveCarsAsync(db, Org, "RTR001", new[] { "VIN1", "VIN2" });

        Assert.Equal(blocked ? "ErrHTC.Car_TransportReqDetail_Del_TransportMinutesExist" : null, r.Code);
        Assert.Equal(blocked ? 2 : 0, await db.RetrieveReqCars.CountAsync());
    }

    [Theory]
    [InlineData("TH01", "TH01", true)]
    [InlineData("TH01", "TH00", false)]
    [InlineData(null, "TH01", true)]
    public async Task Lenh_thu_hoi_da_giao_hoac_da_nhan_xe_thi_chan(string? refOrdNo, string finishedOrder, bool blocked)
    {
        foreach (var isOut in new[] { true, false })
        {
            var (cn, db) = await OpenAsync(refOrdNo);
            await using var _ = cn; await using var __ = db;
            var day = Created.Date.AddDays(1);
            await AddRetrieveAsync(db, finishedOrder, isOut ? day : null, isOut ? null : day);

            var r = await RetrieveTranspReqRemover.RemoveCarsAsync(db, Org, "RTR001", new[] { "VIN1" });

            Assert.Equal(blocked ? "ErrHTC.Sto_TranspReqDtl_RetrieveFinished" : null, r.Code);
            Assert.Equal(blocked ? 2 : 1, await db.RetrieveReqCars.CountAsync());
        }
    }

    [Fact]
    public async Task Thieu_so_lenh_thi_lan_thu_hoi_truoc_ngay_lap_phieu_khong_chan()
    {
        var (cn, db) = await OpenAsync(refOrdNo: null);
        await using var _ = cn; await using var __ = db;
        await AddRetrieveAsync(db, "TH00", Created.AddMonths(-3), Created.AddMonths(-3));

        Assert.Null((await RetrieveTranspReqRemover.RemoveCarsAsync(db, Org, "RTR001", new[] { "VIN1" })).Error);
    }

    [Fact]
    public async Task Chua_chon_xe_sai_vin_khac_to_chuc_hoac_khac_loai_thi_khong_xoa()
    {
        var (cn, db) = await OpenAsync();
        await using var _ = cn; await using var __ = db;
        Assert.Equal(400, (await RetrieveTranspReqRemover.RemoveCarsAsync(db, Org, "RTR001", new[] { " " })).StatusCode);
        Assert.Equal(404, (await RetrieveTranspReqRemover.RemoveCarsAsync(db, Org, "RTR001", new[] { "VIN1", "VIN9" })).StatusCode);
        Assert.Equal(404, (await RetrieveTranspReqRemover.RemoveCarsAsync(db, Guid.NewGuid(), "RTR001", new[] { "VIN1" })).StatusCode);
        Assert.Equal(2, await db.RetrieveReqCars.CountAsync());

        var (cn2, db2) = await OpenAsync(type: "StorageRearrange");
        await using var ___ = cn2; await using var ____ = db2;
        Assert.Equal(404, (await RetrieveTranspReqRemover.RemoveCarsAsync(db2, Org, "RTR001", new[] { "VIN1" })).StatusCode);
    }
}

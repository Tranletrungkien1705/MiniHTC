using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using MiniHTC.Data;
using MiniHTC.Models;
using MiniHTC.Modules.Legacy;
using Xunit;

namespace MiniHTC.Tests;

/// <summary>Sto_TranspReq_Del_New20181119 nhánh CARTRANSPORT (Biz.HTC.WH.cs:108634).</summary>
public sealed class TransportRequestCarRemoverTests
{
    private const string MinutesExist = "ErrHTC.Car_TransportReqDetail_Del_TransportMinutesExist";
    private const string DeliveryFinished = "ErrHTC.Car_TransportReqDetail_Del_DeliveryFinished";
    private static readonly Guid Org = Guid.NewGuid();
    private static readonly DateTime Created = new(2026, 12, 20, 15, 0, 0);

    /// <summary>YCVT TR001 đã duyệt, gồm VIN1 (C1) và VIN2 (C2) theo lệnh xuất xe DO01.</summary>
    private static async Task<(SqliteConnection Cn, AppDbContext Db)> OpenAsync(string? doNo = "DO01")
    {
        var cn = new SqliteConnection("DataSource=:memory:");
        await cn.OpenAsync();
        var db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(cn).Options);
        await db.Database.EnsureCreatedAsync();

        var req = new TransportRequest { OrgId = Org, TranspReqNo = "TR001", DealerCode = "DL1", TransporterCode = "VT1", Status = "A", CreatedDate = Created };
        db.TransportRequests.Add(req);
        await db.SaveChangesAsync();
        foreach (var n in new[] { "1", "2" })
            db.TransportReqCars.Add(new TransportReqCar { OrgId = Org, ReqId = req.Id, Vin = "VIN" + n, CarId = "C" + n, DoNo = doNo, TransportReqDtlStatus = "A" });
        await db.SaveChangesAsync();
        return (cn, db);
    }

    private static async Task AddDeliveryAsync(AppDbContext db, string doNo, string? carId, DateTime? endDate)
    {
        var order = new DeliveryOrder { OrgId = Org, DoNo = doNo, DealerCode = "DL1", Status = "A2" };
        db.DeliveryOrders.Add(order);
        await db.SaveChangesAsync();
        db.DeliveryOrderCars.Add(new DeliveryOrderCar { OrgId = Org, DoId = order.Id, Vin = "VIN1", CarId = carId, DeliveryEndDate = endDate });
        await db.SaveChangesAsync();
    }

    [Fact]
    public async Task Xoa_tung_xe_cua_phieu_da_duyet_va_xoa_phieu_khi_het_xe()
    {
        var (cn, db) = await OpenAsync();
        await using var _ = cn; await using var __ = db;
        await AddDeliveryAsync(db, "DO01", "C1", null);

        var first = await TransportRequestCarRemover.RemoveCarsAsync(db, Org, " tr001 ", new[] { "vin1" });
        Assert.Equal((1, false, (string?)null), (first.DeletedCars, first.RequestDeleted, first.Error));
        Assert.Equal("VIN2", (await db.TransportReqCars.SingleAsync()).Vin);

        Assert.True((await TransportRequestCarRemover.RemoveCarsAsync(db, Org, "TR001", new[] { "VIN2" })).RequestDeleted);
        Assert.False(await db.TransportRequests.AnyAsync());
    }

    [Theory]
    [InlineData("A", "P", true)]
    [InlineData("R", "P", false)]
    [InlineData("A", "C", false)]
    public async Task Bien_ban_giao_nhan_con_hieu_luc_hai_phia_thi_chan(string from, string to, bool blocked)
    {
        var (cn, db) = await OpenAsync();
        await using var _ = cn; await using var __ = db;
        var m = new TranspDlvConfirm { OrgId = Org, DlvMinutesNo = "BB1", TranspReqNo = "TR001", FDlvMnStatus = from, TDlvMnStatus = to };
        db.TranspDlvConfirms.Add(m);
        await db.SaveChangesAsync();
        db.TranspDlvConfirmCars.Add(new TranspDlvConfirmCar { OrgId = Org, TranspDlvConfirmId = m.Id, VIN = "VIN1" });
        await db.SaveChangesAsync();

        var r = await TransportRequestCarRemover.RemoveCarsAsync(db, Org, "TR001", new[] { "VIN1", "VIN2" });

        Assert.Equal(blocked ? MinutesExist : null, r.Code);
        Assert.Equal(blocked ? 2 : 0, await db.TransportReqCars.CountAsync());
    }

    [Theory]
    [InlineData("P", "C1", true)]
    [InlineData("A", null, true)]
    [InlineData("R", "C1", false)]
    [InlineData("C", "C1", false)]
    [InlineData("A", "C9", false)]
    public async Task Bien_ban_van_chuyen_cua_xe_con_hieu_luc_thi_chan(string status, string? carId, bool blocked)
    {
        var (cn, db) = await OpenAsync();
        await using var _ = cn; await using var __ = db;
        var m = new TransportMinutes { OrgId = Org, TransportMinutesNo = "TM1", DealerCode = "DL1" };
        db.TransportMinutes.Add(m);
        await db.SaveChangesAsync();
        db.TransportMinutesCars.Add(new TransportMinutesCar { OrgId = Org, MinutesId = m.Id, Vin = "VIN1", CarId = carId, DtlStatus = status });
        await db.SaveChangesAsync();

        Assert.Equal(blocked ? MinutesExist : null, (await TransportRequestCarRemover.RemoveCarsAsync(db, Org, "TR001", new[] { "VIN1" })).Code);
    }

    [Theory]
    [InlineData("DO01", "DO01", 1, true)]
    [InlineData("DO01", "DO00", 1, false)]
    [InlineData(null, "DO00", 1, true)]
    [InlineData(null, "DO00", -90, false)]
    public async Task Xe_da_giao_toi_dai_ly_theo_dung_lenh_thi_chan(string? lineDo, string deliveredDo, int dayOffset, bool blocked)
    {
        var (cn, db) = await OpenAsync(lineDo);
        await using var _ = cn; await using var __ = db;
        await AddDeliveryAsync(db, deliveredDo, "C1", Created.Date.AddDays(dayOffset));

        Assert.Equal(blocked ? DeliveryFinished : null, (await TransportRequestCarRemover.RemoveCarsAsync(db, Org, "TR001", new[] { "VIN1" })).Code);
        Assert.Equal(blocked ? 2 : 1, await db.TransportReqCars.CountAsync());
    }

    [Fact]
    public async Task Chua_chon_xe_sai_vin_khac_to_chuc_hoac_YCVT_dieu_chuyen_thi_khong_xoa()
    {
        var (cn, db) = await OpenAsync();
        await using var _ = cn; await using var __ = db;
        Assert.Equal(400, (await TransportRequestCarRemover.RemoveCarsAsync(db, Org, "TR001", new[] { " " })).StatusCode);
        Assert.Equal(404, (await TransportRequestCarRemover.RemoveCarsAsync(db, Org, "TR001", new[] { "VIN1", "VIN9" })).StatusCode);
        Assert.Equal(404, (await TransportRequestCarRemover.RemoveCarsAsync(db, Guid.NewGuid(), "TR001", new[] { "VIN1" })).StatusCode);

        db.StorageRearranges.Add(new StorageRearrange { OrgId = Org, SCNo = "DO01", Status = "A2" });
        await db.SaveChangesAsync();
        Assert.Equal(400, (await TransportRequestCarRemover.RemoveCarsAsync(db, Org, "TR001", new[] { "VIN1" })).StatusCode);
        Assert.Equal(2, await db.TransportReqCars.CountAsync());
    }

    [Fact]
    public async Task Loc_theo_so_phieu_vin_lenh_xe_va_ngay_tao()
    {
        var (cn, db) = await OpenAsync();
        await using var _ = cn; await using var __ = db;
        Task<int> Count(string? no = null, string? vin = null, string? doNo = null, string? carId = null, DateTime? from = null, DateTime? to = null) =>
            TransportRequestCarRemover.ApplySearch(db.TransportRequests, db, no, vin, doNo, carId, from, to).CountAsync();

        Assert.Equal(1, await Count(no: "r00", vin: "in2", doNo: "do01", carId: "c1", from: Created.Date, to: Created.Date));
        Assert.Equal(0, await Count(doNo: "DO0"));
        Assert.Equal(0, await Count(carId: "C"));
        Assert.Equal(0, await Count(from: Created.Date.AddDays(1)));
        Assert.Equal(0, await Count(to: Created.Date.AddDays(-1)));
    }
}

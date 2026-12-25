using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using MiniHTC.Data;
using MiniHTC.Models;
using MiniHTC.Services;
using Xunit;

namespace MiniHTC.Tests;

/// <summary>Sto_TranspReq_Del_New20181119 (Biz.HTC.WH.cs:108634) và lưới/bản in của FrmMngRearCBTranspReq.</summary>
public sealed class RearCbTranspReqManagerTests
{
    private static readonly Guid Org = Guid.NewGuid();

    private static async Task<(SqliteConnection Cn, AppDbContext Db)> OpenAsync(string status = "P")
    {
        var cn = new SqliteConnection("DataSource=:memory:");
        await cn.OpenAsync();
        var db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(cn).Options);
        await db.Database.EnsureCreatedAsync();

        var req = new RetrieveRequest
        {
            OrgId = Org, TranspReqNo = "RCB001", TranspReqType = "StorageRearrCB", TransporterCode = "VT1", TranspReqStatus = status,
            CreatedDate = new DateTime(2026, 12, 20, 15, 0, 0)
        };
        var rear = new StoRearCB { OrgId = Org, StoRearCBNo = "DT01", RearCBStatus = "A" };
        var crate = new StoCBReq { OrgId = Org, CBReqNo = "CB01" };
        db.AddRange(req, rear, crate);
        await db.SaveChangesAsync();
        foreach (var vin in new[] { "VIN1", "VIN2" })
        {
            db.RetrieveReqCars.Add(new RetrieveReqCar { OrgId = Org, ReqId = req.Id, Vin = vin, RefOrdNo = "DT01", TranspReqType = "STORAGEREARRCB", TranspReqDtlStatus = status });
            db.StoRearCBDtls.Add(new StoRearCBDtl
            {
                OrgId = Org, StoRearCBId = rear.Id, VIN = vin, StorageCodeFrom = "K1", StorageCodeTo = "K2", CBReqNo = "CB01",
                ExpectedStartDate = new DateTime(2026, 12, 21), ExpectedEndDate = new DateTime(2026, 12, 23)
            });
        }
        db.StoCBReqDtls.Add(new StoCBReqDtl { OrgId = Org, StoCBReqId = crate.Id, VIN = "VIN1", LoaiThung = "CU", CBReqDtlStatus = "R" });
        db.StoCBReqDtls.Add(new StoCBReqDtl { OrgId = Org, StoCBReqId = crate.Id, VIN = "VIN1", LoaiThung = "KIN", CBReqDtlStatus = "A" });
        db.CarVinMasters.Add(new CarVinMaster { OrgId = Org, VIN = "VIN1", ModelCode = "PORTER", SpecCode = "S1", ActualSpec = "S2", ColorCode = "TRANG", EngineNo = "MAY1", TypeCB = "NONE" });
        db.CarSpecs.AddRange(new CarSpec { OrgId = Org, SpecCode = "S1", SpecDesc = "Sát xi" }, new CarSpec { OrgId = Org, SpecCode = "S2", SpecDesc = "Thùng kín" });
        db.Storages.AddRange(new Storage { OrgId = Org, StorageCode = "K1", StorageName = "Kho đi" }, new Storage { OrgId = Org, StorageCode = "K2", StorageName = "Kho nhận" });
        db.Transporters.Add(new Transporter { OrgId = Org, TransporterCode = "VT1", TransporterName = "Vận tải 1", TransportContractNo = "HD1" });
        await db.SaveChangesAsync();
        return (cn, db);
    }

    private static async Task AddMinutesAsync(AppDbContext db, string vin, string from, string to)
    {
        var m = new TranspDlvConfirm { OrgId = Org, DlvMinutesNo = "BB-" + vin, TranspReqNo = "RCB001", FDlvMnStatus = from, TDlvMnStatus = to };
        db.TranspDlvConfirms.Add(m);
        await db.SaveChangesAsync();
        db.TranspDlvConfirmCars.Add(new TranspDlvConfirmCar { OrgId = Org, TranspDlvConfirmId = m.Id, VIN = vin });
        await db.SaveChangesAsync();
    }

    [Theory]
    [InlineData("P")]
    [InlineData("A")]
    [InlineData("R")]
    public async Task Xoa_tung_xe_va_xoa_yeu_cau_khi_het_xe(string status)
    {
        var (cn, db) = await OpenAsync(status);
        await using var _ = cn; await using var __ = db;

        var first = await RearCbTranspReqManager.DeleteCarsAsync(db, Org, "rcb001", new[] { "vin1" });
        Assert.Equal((1, false, (string?)null), (first.DeletedCars, first.RequestDeleted, first.Error));
        Assert.Equal("VIN2", (await db.RetrieveReqCars.SingleAsync()).Vin);

        var last = await RearCbTranspReqManager.DeleteCarsAsync(db, Org, "RCB001", new[] { "VIN2" });
        Assert.True(last.RequestDeleted);
        Assert.False(await db.RetrieveRequests.AnyAsync());
    }

    [Fact]
    public async Task Xe_da_co_bien_ban_con_hieu_luc_thi_chan_ca_lan_xoa()
    {
        var (cn, db) = await OpenAsync("A");
        await using var _ = cn; await using var __ = db;
        await AddMinutesAsync(db, "VIN1", "A", "P");

        var r = await RearCbTranspReqManager.DeleteCarsAsync(db, Org, "RCB001", new[] { "VIN1", "VIN2" });

        Assert.Equal("ErrHTC.Car_TransportReqDetail_Del_TransportMinutesExist", r.Code);
        Assert.Equal(2, await db.RetrieveReqCars.CountAsync());
        Assert.Null((await RearCbTranspReqManager.DeleteCarsAsync(db, Org, "RCB001", new[] { "VIN2" })).Error);
    }

    [Theory]
    [InlineData("R", "P")]
    [InlineData("A", "C")]
    public async Task Bien_ban_mot_phia_da_tu_choi_hoac_huy_thi_khong_chan(string from, string to)
    {
        var (cn, db) = await OpenAsync("A");
        await using var _ = cn; await using var __ = db;
        await AddMinutesAsync(db, "VIN1", from, to);

        Assert.Null((await RearCbTranspReqManager.DeleteCarsAsync(db, Org, "RCB001", new[] { "VIN1" })).Error);
    }

    [Fact]
    public async Task Chua_chon_xe_sai_vin_hoac_khac_to_chuc_thi_khong_xoa()
    {
        var (cn, db) = await OpenAsync();
        await using var _ = cn; await using var __ = db;

        Assert.Equal(400, (await RearCbTranspReqManager.DeleteCarsAsync(db, Org, "RCB001", new[] { " " })).StatusCode);
        Assert.Equal(404, (await RearCbTranspReqManager.DeleteCarsAsync(db, Org, "RCB001", new[] { "VIN1", "VIN9" })).StatusCode);
        Assert.Equal(404, (await RearCbTranspReqManager.DeleteCarsAsync(db, Guid.NewGuid(), "RCB001", new[] { "VIN1" })).StatusCode);
        Assert.Equal(2, await db.RetrieveReqCars.CountAsync());
    }

    [Fact]
    public async Task Loc_theo_so_vin_so_lenh_va_ngay()
    {
        var (cn, db) = await OpenAsync();
        await using var _ = cn; await using var __ = db;
        var day = new DateTime(2026, 12, 20);
        Task<int> Count(string? no = null, string? vin = null, string? rear = null, DateTime? from = null, DateTime? to = null) =>
            RearCbTranspReqManager.ApplySearch(db.RetrieveRequests.Where(r => r.OrgId == Org), db, no, vin, rear, from, to).CountAsync();

        Assert.Equal(1, await Count(no: "cb00", vin: "IN2", rear: "dt01", from: day, to: day));
        Assert.Equal(0, await Count(no: "XYZ"));
        Assert.Equal(0, await Count(vin: "VIN9"));
        Assert.Equal(0, await Count(rear: "DT0"));
        Assert.Equal(0, await Count(from: day.AddDays(1)));
        Assert.Equal(0, await Count(to: day.AddDays(-1)));
    }

    [Fact]
    public async Task Chi_tiet_va_ban_in_lay_kho_di_ngay_du_kien_so_may()
    {
        var (cn, db) = await OpenAsync();
        await using var _ = cn; await using var __ = db;

        var car = (await RearCbTranspReqManager.LoadCarsAsync(db, Org, (await db.RetrieveRequests.SingleAsync()).Id))[0];
        Assert.Equal(("K1", "K2", "MAY1", "Sát xi", "Thùng kín", "KIN"), (car.StorageCodeFrom, car.StorageCodeTo, car.EngineNo, car.SpecDesc, car.ActualSpecDesc, car.LoaiThung));
        Assert.Equal((new DateTime(2026, 12, 21), new DateTime(2026, 12, 23)), (car.ExpectedStartDate!.Value, car.ExpectedEndDate!.Value));
        Assert.Null(car.TypeCB);

        var print = await RearCbTranspReqManager.ComposePrintAsync(db, Org, "RCB001");
        Assert.Contains(print!, b => b.Lead == "Kho xuất: " && b.Text == "Kho đi");
        Assert.Contains(print!, b => b.Lead == "Số hợp đồng: " && b.Text == "HD1");
        var table = print!.Single(b => b.Rows != null).Rows!;
        Assert.Equal(3, table.Count);
        Assert.Equal(new[] { "1", "PORTER\nSát xi\nThùng kín", "", "VIN1\nMAY1", "KIN", "DT01", "21/12/2026\n23/12/2026" }, table[1]);
        Assert.Null(await RearCbTranspReqManager.ComposePrintAsync(db, Guid.NewGuid(), "RCB001"));
    }
}

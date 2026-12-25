using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using MiniHTC.Data;
using MiniHTC.Models;
using MiniHTC.Modules.Sales;
using Xunit;

namespace MiniHTC.Tests;

public sealed class RearrangeTranspReqMaintenanceTests
{
    private static readonly Guid Org = Guid.NewGuid();

    private static async Task<(SqliteConnection Cn, AppDbContext Db)> OpenAsync()
    {
        var cn = new SqliteConnection("DataSource=:memory:");
        await cn.OpenAsync();
        var db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(cn).Options);
        await db.Database.EnsureCreatedAsync();
        return (cn, db);
    }

    /// <summary>YCVT TRR01 gồm VIN1, VIN2 theo lệnh điều chuyển SC01 (kho K1 sang K2).</summary>
    private static async Task SeedAsync(AppDbContext db, Guid org, string status = "P", DateTime? vin1Out = null)
    {
        var sc = new StorageRearrange { OrgId = org, SCNo = "SC01", Status = "A2" };
        var req = new TransportRequest { OrgId = org, TranspReqNo = "TRR01", DealerCode = "HTC", TransporterCode = "VT1", Status = status };
        db.AddRange(sc, req,
            new Storage { OrgId = org, StorageCode = "K1", StorageName = "Kho Ninh Bình", StorageAddress = "Gián Khẩu" },
            new Storage { OrgId = org, StorageCode = "K2", StorageName = "Kho Hà Nội", StorageAddress = "Long Biên" },
            new Transporter { OrgId = org, TransporterCode = "VT1", TransporterName = "Vận tải Một", TransportContractNo = "HD-VT-01" },
            new CarVinMaster { OrgId = org, VIN = "VIN1", ModelCode = "ACCENT", SpecCode = "S1", ColorCode = "W", EngineNo = "M1" },
            new CarSpec { OrgId = org, SpecCode = "S1", SpecDesc = "1.5 AT" },
            new MstCarColor { OrgId = org, ModelCode = "ACCENT", ColorCode = "W", ColorExtNameVN = "Trắng" });
        await db.SaveChangesAsync();
        foreach (var vin in new[] { "VIN1", "VIN2" })
            db.AddRange(
                new StorageRearrangeDetail
                {
                    OrgId = org, StorageRearrangeId = sc.Id, VIN = vin, RearrangeDtlStatus = "A2", StorageCodeFrom = "K1", StorageCodeTo = "K2",
                    ExpectedStartDate = new DateTime(2026, 12, 20), ExpectedEndDate = new DateTime(2026, 12, 22),
                    RearrangeOutDate = vin == "VIN1" ? vin1Out : null,
                },
                new TransportReqCar { OrgId = org, ReqId = req.Id, Vin = vin, DoNo = "SC01", TransportReqDtlStatus = status });
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
    }

    private static async Task AddMinutesAsync(AppDbContext db, string fStatus, string tStatus)
    {
        var m = new TranspDlvConfirm { OrgId = Org, DlvMinutesNo = "BB01", TranspReqNo = "TRR01", FDlvMnStatus = fStatus, TDlvMnStatus = tStatus };
        db.Add(m);
        await db.SaveChangesAsync();
        db.Add(new TranspDlvConfirmCar { OrgId = Org, TranspDlvConfirmId = m.Id, VIN = "VIN1" });
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
    }

    [Fact]
    public async Task Xoa_tung_xe_ke_ca_phieu_da_duyet_va_xoa_phieu_khi_het_xe()
    {
        var (cn, db) = await OpenAsync();
        await using var _ = cn; await using var __ = db;
        var otherOrg = Guid.NewGuid();
        await SeedAsync(db, Org, status: "A");
        await SeedAsync(db, otherOrg);

        Assert.Equal(((string?)null, (string?)null, false), await RearrangeTranspReqMaintenance.DeleteCarAsync(db, Org, "trr01", "vin1"));
        Assert.Equal("VIN2", (await db.TransportReqCars.AsNoTracking().SingleAsync(c => c.OrgId == Org)).Vin);
        Assert.Equal(((string?)null, (string?)null, true), await RearrangeTranspReqMaintenance.DeleteCarAsync(db, Org, "TRR01", "VIN2"));

        Assert.Equal(otherOrg, (await db.TransportRequests.AsNoTracking().SingleAsync()).OrgId);
        Assert.Equal(2, await db.TransportReqCars.CountAsync(c => c.OrgId == otherOrg));
    }

    [Theory]
    [InlineData("P", "P", true)]
    [InlineData("A", "P", true)]
    [InlineData("R", "P", false)]
    [InlineData("A", "C", false)]
    public async Task Chi_BBGN_con_hieu_luc_ca_hai_phia_moi_chan_xoa(string fStatus, string tStatus, bool blocked)
    {
        var (cn, db) = await OpenAsync();
        await using var _ = cn; await using var __ = db;
        await SeedAsync(db, Org);
        await AddMinutesAsync(db, fStatus, tStatus);

        var result = await RearrangeTranspReqMaintenance.DeleteCarAsync(db, Org, "TRR01", "VIN1");

        Assert.Equal(blocked ? "ErrHTC.Car_TransportReqDetail_Del_TransportMinutesExist" : null, result.ErrCode);
        Assert.Equal(blocked ? 2 : 1, await db.TransportReqCars.CountAsync());
    }

    [Fact]
    public async Task Chan_xoa_xe_da_xuat_kho_theo_lenh_dieu_chuyen()
    {
        var (cn, db) = await OpenAsync();
        await using var _ = cn; await using var __ = db;
        await SeedAsync(db, Org, vin1Out: new DateTime(2026, 12, 20));

        var result = await RearrangeTranspReqMaintenance.DeleteCarAsync(db, Org, "TRR01", "VIN1");

        Assert.Equal("ErrHTC.Sto_RearrangeTranspReqDtl_Del_RearFinished", result.ErrCode);
        Assert.Equal(2, await db.TransportReqCars.CountAsync());
        Assert.Null((await RearrangeTranspReqMaintenance.DeleteCarAsync(db, Org, "TRR01", "VIN2")).ErrCode);
    }

    [Fact]
    public async Task Khong_dung_den_YCVT_cua_lenh_xuat_xe_va_xoa_duoc_phieu_ben_RetrieveRequests()
    {
        var (cn, db) = await OpenAsync();
        await using var _ = cn; await using var __ = db;
        var sale = new TransportRequest { OrgId = Org, TranspReqNo = "YC01", DealerCode = "HTC", TransporterCode = "VT1" };
        var move = new RetrieveRequest { OrgId = Org, TranspReqNo = "RRG01", TransporterCode = "VT1", TranspReqType = "StorageRearrange" };
        db.AddRange(sale, move);
        await db.SaveChangesAsync();
        db.AddRange(new TransportReqCar { OrgId = Org, ReqId = sale.Id, Vin = "VIN9", DoNo = "DO01" },
            new RetrieveReqCar { OrgId = Org, ReqId = move.Id, Vin = "VIN8" });
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();

        Assert.Equal("ErrHTC.Sto_TranspReqDtl_Del", (await RearrangeTranspReqMaintenance.DeleteCarAsync(db, Org, "YC01", "VIN9")).ErrCode);
        Assert.Equal(((string?)null, (string?)null, true), await RearrangeTranspReqMaintenance.DeleteCarAsync(db, Org, "RRG01", "VIN8"));
        Assert.Equal(1, await db.TransportRequests.CountAsync());
        Assert.Equal(0, await db.RetrieveRequests.CountAsync());
    }

    [Fact]
    public async Task Phieu_in_co_kho_di_kho_den_nha_van_tai_va_tung_xe()
    {
        var (cn, db) = await OpenAsync();
        await using var _ = cn; await using var __ = db;
        await SeedAsync(db, Org);

        var blocks = await RearrangeTranspReqMaintenance.ComposePrintAsync(db, Org, "TRR01");

        var text = string.Join("\n", blocks!.Select(b => b.Lead + b.Text));
        foreach (var expected in new[] { "Số: TRR01", "Vận tải Một", "HD-VT-01", "Kho đi: Kho Ninh Bình", "Gián Khẩu", "Kho đến: Kho Hà Nội", "Long Biên" })
            Assert.Contains(expected, text);
        var rows = blocks!.Single(b => b.Rows != null).Rows!;
        Assert.Equal(3, rows.Count);
        Assert.Equal(new[] { "1", "ACCENT 1.5 AT", "VIN1", "M1", "Trắng", "SC01", "20/12/2026", "22/12/2026" }, rows[1]);
        Assert.Null(await RearrangeTranspReqMaintenance.ComposePrintAsync(db, Guid.NewGuid(), "TRR01"));
    }
}

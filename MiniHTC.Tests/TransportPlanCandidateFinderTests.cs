using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using MiniHTC.Data;
using MiniHTC.Models;
using MiniHTC.Modules.Legacy;
using Xunit;

namespace MiniHTC.Tests;

public sealed class TransportPlanCandidateFinderTests
{
    private static readonly Guid Org = Guid.NewGuid();
    private static readonly DateTime Now = new(2026, 12, 20, 14, 30, 0);
    private static DateTime Day(int d) => new(2026, 11, d);

    private static async Task<(SqliteConnection Cn, AppDbContext Db)> OpenAsync(params string[] vins)
    {
        var cn = new SqliteConnection("DataSource=:memory:");
        await cn.OpenAsync();
        var db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(cn).Options);
        await db.Database.EnsureCreatedAsync();
        db.PackingLists.Add(new PackingList { OrgId = Org, PLNo = "PL1", LcNo = "LC1", ShippingDateStart = Day(1), ShippingDateEndExpected = Day(5) });
        foreach (var v in vins)
            db.CarVinMasters.Add(new CarVinMaster
            {
                OrgId = Org, VIN = v, CarId = "C-" + v, PackingListNo = "PL1", ModelCode = "TUCSON", SpecCode = "S1", ColorCode = "RED",
                DealerCode = "DL1", StorageCodeCurrent = "K1", WorkOrderNo = "WO1"
            });
        await db.SaveChangesAsync();
        return (cn, db);
    }

    private static async Task AddDeliveryAsync(AppDbContext db, string no, string vin, string status, DateTime? end = null)
    {
        var h = new DeliveryOrder { OrgId = Org, DoNo = no, DealerCode = "DL1" };
        db.DeliveryOrders.Add(h);
        await db.SaveChangesAsync();
        db.DeliveryOrderCars.Add(new DeliveryOrderCar { OrgId = Org, DoId = h.Id, Vin = vin, CarId = "C-" + vin, ConfirmStatus = status, DeliveryOutDate = end, DeliveryEndDate = end });
        await db.SaveChangesAsync();
    }

    private static async Task AddRearrangeAsync(AppDbContext db, string no, string vin, string status, DateTime? end = null)
    {
        var h = new StorageRearrange { OrgId = Org, SCNo = no };
        db.StorageRearranges.Add(h);
        await db.SaveChangesAsync();
        db.StorageRearrangeDetails.Add(new StorageRearrangeDetail { OrgId = Org, StorageRearrangeId = h.Id, VIN = vin, RearrangeDtlStatus = status, RearrangeOutDate = end, RearrangeEndDate = end });
        await db.SaveChangesAsync();
    }

    private static CarRetrieve Retrieve(string no, string vin, string status, string? doNo = null, DateTime? end = null) => new()
    { OrgId = Org, Code = no, RetrieveOrderNo = no, Vin = vin, CarId = "C-" + vin, RetrieveDtlStatus = status, DeliveryOrderNo = doNo, RetrieveOutDate = end, RetrieveEndDate = end };

    [Fact]
    public async Task Chon_VIN_theo_lenh_thu_hoi_xuat_xe_dieu_chuyen()
    {
        var (cn, db) = await OpenAsync("MOI", "THUHOI", "THUHOI_YCVT", "XUAT", "XUAT_YCVT", "DC", "DC_YCVT", "DC_XONG", "DC_TRUOC_XUAT", "TH_XONG", "DA_GIAO");
        await using var _ = cn; await using var __ = db;

        db.CarRetrieves.Add(Retrieve("TH1", "THUHOI", "A"));
        db.CarRetrieves.Add(Retrieve("TH2", "THUHOI_YCVT", "A"));
        db.RetrieveReqCars.Add(new RetrieveReqCar { OrgId = Org, Vin = "THUHOI_YCVT", CarId = "C-THUHOI_YCVT", RefOrdNo = "TH2", TranspReqDtlStatus = "A" });
        db.RetrieveReqCars.Add(new RetrieveReqCar { OrgId = Org, Vin = "THUHOI", CarId = "C-THUHOI", RefOrdNo = "TH1", TranspReqDtlStatus = "R" });
        await AddDeliveryAsync(db, "DO1", "XUAT", "P");
        await AddDeliveryAsync(db, "DO2", "XUAT_YCVT", "A");
        db.TransportReqCars.Add(new TransportReqCar { OrgId = Org, Vin = "XUAT_YCVT", CarId = "C-XUAT_YCVT", DoNo = "DO2", TransportReqDtlStatus = "A" });
        await AddRearrangeAsync(db, "SC1", "DC", "A2");
        await AddRearrangeAsync(db, "SC2", "DC_YCVT", "A2");
        db.TransportReqCars.Add(new TransportReqCar { OrgId = Org, Vin = "DC_YCVT", DoNo = "SC2", TransportReqDtlStatus = "F" });
        // Điều chuyển xong ngày 12, sau lần giao xe ngày 10 ⇒ đi tiếp được; xong ngày 8 thì không.
        await AddDeliveryAsync(db, "DO3", "DC_XONG", "F", Day(10));
        await AddRearrangeAsync(db, "SC3", "DC_XONG", "F", Day(12));
        await AddDeliveryAsync(db, "DO4", "DC_TRUOC_XUAT", "F", Day(10));
        await AddRearrangeAsync(db, "SC4", "DC_TRUOC_XUAT", "F", Day(8));
        await AddDeliveryAsync(db, "DO5", "TH_XONG", "C", Day(10));
        db.CarRetrieves.Add(Retrieve("TH5", "TH_XONG", "F", "DO5", Day(15)));
        await AddDeliveryAsync(db, "DO6", "DA_GIAO", "F", Day(10));

        var rows = await TransportPlanCandidateFinder.FindAsync(db, Org, isNotUse: false);

        Assert.Equal(new[] { "DC:0", "DC_XONG:0", "MOI:0", "THUHOI:1", "TH_XONG:0", "XUAT:0" }.OrderBy(x => x, StringComparer.Ordinal),
            rows.Select(r => $"{r.Vin}:{r.FlagRetrieve}").OrderBy(x => x, StringComparer.Ordinal));
        Assert.Equal("HTC", rows.Single(r => r.Vin == "THUHOI").DealerCode);
        Assert.Equal("DL1", rows.Single(r => r.Vin == "MOI").DealerCode);
        Assert.Empty(await TransportPlanCandidateFinder.FindAsync(db, Guid.NewGuid(), isNotUse: false));
    }

    [Fact]
    public async Task Bo_KH_pending_va_xe_len_tau_truoc_ngay_release()
    {
        var (cn, db) = await OpenAsync("V1", "V2", "V3");
        await using var _ = cn; await using var __ = db;
        db.TransportPlans.Add(new TransportPlan { OrgId = Org, VINPlan = "F1", Vin = "V1", TPStatus = "P" });
        db.TransportPlans.Add(new TransportPlan { OrgId = Org, VINPlan = "F2", Vin = "V2", TPStatus = "P" });
        db.TransportPlans.Add(new TransportPlan { OrgId = Org, VINPlan = "F3", Vin = "V2", TPStatus = "F" });
        db.PackingLists.Add(new PackingList { OrgId = Org, PLNo = "PL0", ShippingDateStart = new DateTime(2013, 12, 27), ShippingDateEndExpected = Day(5) });
        db.CarVinMasters.Add(new CarVinMaster { OrgId = Org, VIN = "CU", PackingListNo = "PL0" });
        await db.SaveChangesAsync();

        Assert.Equal(new[] { "V1", "V2", "V3" }, (await TransportPlanCandidateFinder.FindAsync(db, Org, false)).Select(r => r.Vin));
        Assert.Equal(new[] { "V2", "V3" }, (await TransportPlanCandidateFinder.FindAsync(db, Org, true)).Select(r => r.Vin));
    }

    [Fact]
    public async Task Sinh_ma_FVIN_theo_bo_dem_Seq_Car_va_dong_PI()
    {
        var (cn, db) = await OpenAsync("V1", "V2");
        await using var _ = cn; await using var __ = db;
        db.SeqCounters.Add(new SeqCounter { OrgId = Org, SeqTableName = "Seq_Car", LastValue = 99998 });
        db.CtContractOverseas.Add(new CtContractOversea { OrgId = Org, ContractNo = "HD001" });
        db.CtLcs.Add(new CtLc { OrgId = Org, LCNo = "LC1", ContractNo = "HD001" });
        db.OrdPerformanceInvoiceDetails.Add(new OrdPerformanceInvoiceDetail
        { OrgId = Org, RefNo = "PI01", LCTemp = "LCT9", WorkOrderNo = "WO1", SpecCode = "S1", ModelCode = "TUCSON", ColorCode = "RED", ContractNo = "HD001" });
        await db.SaveChangesAsync();

        var (error, rows) = await TransportPlanCandidateFinder.PrepareAsync(db, Org, new[] { "v1", "V2" }, false, Now);

        Assert.Null(error);
        // Số 99999 rồi 100000 % 100000 = 00000.
        Assert.Equal(new[] { "2612FVIN99999_LCT9_TUCSON_RED", "2612FVIN00000_LCT9_TUCSON_RED" }, rows.Select(r => r.VINPlan));
        Assert.All(rows, r => { Assert.Equal("1", r.FlagRealVin); Assert.Equal("PI01", r.RefNo); Assert.Equal("K1", r.StorageCode); });
        Assert.Equal(100000, (await db.SeqCounters.AsNoTracking().SingleAsync()).LastValue);
        Assert.Empty(await db.TransportPlans.ToListAsync());
    }

    [Fact]
    public async Task VIN_khong_kha_chuyen_bi_chan_va_khong_ton_so()
    {
        var (cn, db) = await OpenAsync("V1", "V2");
        await using var _ = cn; await using var __ = db;
        await AddDeliveryAsync(db, "DO1", "V2", "F", Day(10));

        var (error, rows) = await TransportPlanCandidateFinder.PrepareAsync(db, Org, new[] { "V1", "V2" }, false, Now);

        Assert.Contains("V2", error);
        Assert.Empty(rows);
        Assert.Empty(await db.SeqCounters.ToListAsync());
        Assert.Equal("Hãy chọn xe.", (await TransportPlanCandidateFinder.PrepareAsync(db, Org, null, false, Now)).Error);
    }
}

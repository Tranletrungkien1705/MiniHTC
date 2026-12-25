using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using MiniHTC.Data;
using MiniHTC.Models;
using MiniHTC.Modules.Legacy;
using Xunit;

namespace MiniHTC.Tests;

public sealed class InsuranceReqCreateRulesTests
{
    private static readonly Guid Org = Guid.NewGuid();
    // Hạn tính tay: tháng trước của 10/01/2027 là 12/2026 nên lệnh phải lập từ 15/12/2026.
    private static readonly DateTime Now = new(2027, 1, 10, 8, 0, 0);
    private static readonly DateTime Limit = new(2026, 12, 15);

    private static async Task<(SqliteConnection Cn, AppDbContext Db)> OpenAsync()
    {
        var cn = new SqliteConnection("DataSource=:memory:");
        await cn.OpenAsync();
        var db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(cn).Options);
        await db.Database.EnsureCreatedAsync();
        db.CarVinMasters.Add(new CarVinMaster { OrgId = Org, VIN = "V1" });
        db.CarVinMasters.Add(new CarVinMaster { OrgId = Guid.NewGuid(), VIN = "V2" });
        db.Transporters.Add(new Transporter { OrgId = Org, TransporterCode = "VT1" });
        await db.SaveChangesAsync();
        return (cn, db);
    }

    /// <summary>Lập đủ 4 loại lệnh cho V1, số lệnh = tiền tố + hậu tố.</summary>
    private static async Task AddOrdersAsync(AppDbContext db, string suffix, DateTime created, string lineStatus = "P")
    {
        var delivery = new DeliveryOrder { OrgId = Org, DoNo = "DO" + suffix, CreatedAt = created };
        var move = new StorageRearrange { OrgId = Org, SCNo = "DC" + suffix, CreatedDate = created };
        var box = new StoRearCB { OrgId = Org, StoRearCBNo = "CB" + suffix, CreatedDate = created };
        db.AddRange(delivery, move, box);
        await db.SaveChangesAsync();
        db.DeliveryOrderCars.Add(new DeliveryOrderCar { OrgId = Org, DoId = delivery.Id, Vin = "V1", ConfirmStatus = lineStatus });
        db.StorageRearrangeDetails.Add(new StorageRearrangeDetail { OrgId = Org, StorageRearrangeId = move.Id, VIN = "V1", RearrangeDtlStatus = lineStatus });
        db.StoRearCBDtls.Add(new StoRearCBDtl { OrgId = Org, StoRearCBId = box.Id, VIN = "V1", RearCBDtlStatus = lineStatus });
        db.CarRetrieves.Add(new CarRetrieve { OrgId = Org, Code = "TH" + suffix, RetrieveOrderNo = "TH" + suffix, Vin = "V1", CreatedDate = created, RetrieveDtlStatus = lineStatus });
        await db.SaveChangesAsync();
    }

    private static async Task<string?> Check(AppDbContext db, params InsuranceReqLine[] lines) =>
        (await InsuranceReqCreateRules.CheckAsync(db, Org, lines, Now))?.Code;

    [Theory]
    [InlineData("CarTransport", "DO", "NotExistCDOD", "CDODNotValid")]
    [InlineData("STORAGEREARRANGE", "DC", "NotExistStorageRearr", "StorageRearrDtlNotValid")]
    [InlineData("CARRETRIEVE", "TH", "NotExistCarRetrieve", "CarReieveDtlNotValid")]
    [InlineData("STORAGEREARRCB", "CB", "NotExistStorageRearrCB", "StoRearrCBNotValid")]
    public async Task Lenh_phai_chua_xe_va_lap_tu_ngay_15_thang_truoc(string type, string prefix, string notFound, string tooOld)
    {
        var (cn, db) = await OpenAsync();
        await using var _ = cn; await using var __ = db;
        await AddOrdersAsync(db, "OK", Limit);
        await AddOrdersAsync(db, "CU", Limit.AddSeconds(-1));
        await AddOrdersAsync(db, "HUY", Now, "R");

        // Số ngày bảo hiểm 0 vẫn được tạo như nguồn.
        Assert.Null(await Check(db, new InsuranceReqLine("v1", "vt1", 0, type, prefix + "ok")));
        Assert.Equal("Ins_InsuranceReqCreate_" + tooOld, await Check(db, new InsuranceReqLine("V1", null, 1, type, prefix + "CU")));
        Assert.Equal("Ins_InsuranceReqCreate_" + notFound, await Check(db, new InsuranceReqLine("V1", null, 1, type, prefix + "HUY")));
        Assert.Equal("Ins_InsuranceReqCreate_" + notFound, await Check(db, new InsuranceReqLine("V1", null, 1, type, null)));
    }

    [Fact]
    public async Task Chan_dong_xe_sai_va_yeu_cau_trung()
    {
        var (cn, db) = await OpenAsync();
        await using var _ = cn; await using var __ = db;
        await AddOrdersAsync(db, "OK", Now);
        var good = new InsuranceReqLine("V1", "VT1", 5, "CARTRANSPORT", "DOOK");

        Assert.Equal("Ins_InsuranceReqCreate_InvalidDetailTransporterCodeNotExits", await Check(db, good with { TransporterCode = "LA", InsuranceDay = -1 }));
        Assert.Equal("Ins_InsuranceReqCreate_InvalidDetailInsuranceDay", await Check(db, good with { InsuranceDay = -1 }));
        // V2 chỉ có ở tổ chức khác.
        Assert.Equal("CommonAppData_CarVINNotFound", await Check(db, good with { Vin = "V2" }));
        Assert.Equal("Ins_InsuranceReqCreate_InvalidDetailRefOrdType", await Check(db, good with { RefOrdType = "KHAC" }));
        Assert.Equal("Ins_InsuranceReqCreate_DuplicateKeyDetail", await Check(db, good, good with { Vin = " v1 " }));

        var req = new InsuranceReq { OrgId = Org, InsReqNo = "INS1", Status = "P" };
        db.InsuranceReqs.Add(req);
        await db.SaveChangesAsync();
        db.InsuranceReqDtls.Add(new InsuranceReqDtl { OrgId = Org, InsuranceReqId = req.Id, VIN = "V1", RefOrdNo = "DOOK" });
        await db.SaveChangesAsync();
        Assert.Equal("Ins_InsuranceReqCreate_ExistInsReqDtl_Other", await Check(db, good));

        req.Status = "R";
        await db.SaveChangesAsync();
        Assert.Null(await Check(db, good));
    }
}

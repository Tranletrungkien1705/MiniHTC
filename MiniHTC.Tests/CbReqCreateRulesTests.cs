using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using MiniHTC.Data;
using MiniHTC.Models;
using MiniHTC.Modules.Legacy;
using Xunit;

namespace MiniHTC.Tests;

public sealed class CbReqCreateRulesTests : IAsyncLifetime
{
    private static readonly Guid Org = Guid.NewGuid();
    private static readonly DateTime Done = new(2026, 12, 20);
    private readonly SqliteConnection _cn = new("DataSource=:memory:");
    private AppDbContext _db = null!;

    public async Task InitializeAsync()
    {
        await _cn.OpenAsync();
        _db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(_cn).Options);
        await _db.Database.EnsureCreatedAsync();
        _db.Storages.AddRange(
            new Storage { OrgId = Org, StorageCode = "KBT", StorageType = "BT" },
            new Storage { OrgId = Org, StorageCode = "KDT", StorageType = "DT" },
            new Storage { OrgId = Org, StorageCode = "KDT2", StorageType = "DT" },
            new Storage { OrgId = Guid.NewGuid(), StorageCode = "KNGOAI", StorageType = "DT" });
        _db.LoaiThungMsts.Add(new LoaiThungMst { OrgId = Org, LoaiThung = "TKI" });
        _db.CarVinMasters.AddRange(Car("V1"), Car("V2"), Car("DADONG", "Y"), Car("THUONG", "NONE"), Car("KHONGKHO", storage: null));
        await _db.SaveChangesAsync();
    }

    public async Task DisposeAsync()
    {
        await _db.DisposeAsync();
        await _cn.DisposeAsync();
    }

    private static CarVinMaster Car(string vin, string typeCb = "N", string? storage = "KBT") =>
        new() { OrgId = Org, VIN = vin, TypeCB = typeCb, StorageCodeCurrent = storage };

    private async Task<string?> Check(params CbReqLine[] lines) => (await CbReqCreateRules.CheckAsync(_db, Org, lines))?.Code;

    private async Task AddRequest(string vin, string status, string from = "KBT")
    {
        var h = new StoCBReq { OrgId = Org, CBReqNo = "CB-" + vin, CBReqStatus = status, CreatedDate = Done };
        _db.StoCBReqs.Add(h);
        await _db.SaveChangesAsync();
        _db.StoCBReqDtls.Add(new StoCBReqDtl { OrgId = Org, StoCBReqId = h.Id, VIN = vin, StorageCodeFrom = from, StorageCodeTo = "KDT", CBReqDtlStatus = status });
        await _db.SaveChangesAsync();
    }

    [Fact]
    public async Task Xe_chua_dong_thung_sang_kho_DT_thi_tao_duoc()
    {
        await AddRequest("V1", "R");
        Assert.Null(await Check(new CbReqLine(" v1 ", "kbt", "kdt", "tki"), new CbReqLine("V2", "KBT", "KDT", "TKI")));
    }

    [Theory]
    [InlineData("V1", null, "KDT", "TKI", "Sto_CBReqCreate_InvalidDetailStorageCodeFrom")]
    [InlineData("V1", "KX", "KDT", "TKI", "Sto_CBReqCreate_InvalidDetailStorageCodeFromNotExits")]
    [InlineData("V1", "KBT", " ", "TKI", "Sto_CBReqCreate_InvalidDetailStorageCodeTo")]
    [InlineData("V1", "KBT", "KNGOAI", "TKI", "Sto_CBReqCreate_InvalidDetailStorageCodeToNotExits")]
    [InlineData("V1", "KDT", "KBT", "TKI", "Sto_CBReqCreate_InvalidStorageType")]
    [InlineData("VX", "KBT", "KDT", "TKI", "CommonAppData_CarVINNotFound")]
    [InlineData("DADONG", "KBT", "KDT", "TKI", "Sto_CBReqCreate_DetailInvalidTypeCB")]
    [InlineData("THUONG", "KBT", "KDT", "TKI", "Sto_CBReqCreate_DetailInvalidTypeCB")]
    [InlineData("KHONGKHO", "KBT", "KDT", "TKI", "Sto_CBReqCreate_DetailStorageCodeCurrentBeBlank")]
    [InlineData("V1", "KDT", "KDT", "TKI", "Sto_CBReqCreate_InvalidStorageCodeTo")]
    [InlineData("V1", "KBT", "KDT", "XXX", "CommonAppData_LoaiThungNotFound")]
    [InlineData("V1", "KBT", "KDT", null, "CommonAppData_LoaiThungNotFound")]
    public async Task Dong_sai_bi_chan_dung_ma_loi(string vin, string? from, string? to, string? loaiThung, string expected) =>
        Assert.Equal(expected, await Check(new CbReqLine(vin, from, to, loaiThung)));

    [Fact]
    public async Task VIN_trung_trong_yeu_cau_bi_chan() =>
        Assert.Equal("Sto_CBReqCreate_DuplicateKeyDetail", await Check(new CbReqLine("V1", "KBT", "KDT", "TKI"), new CbReqLine("v1", "KBT", "KDT", "TKI")));

    [Fact]
    public async Task VIN_dang_o_yeu_cau_khac_bi_chan()
    {
        await AddRequest("V1", "A");
        Assert.Equal("Sto_CBReqCreate_ExistCBReqNoForVIN", await Check(new CbReqLine("V1", "KBT", "KDT", "TKI")));
        // Khác kho đi: qua kiểm dòng nhưng yêu cầu cũ chưa có lệnh đóng thùng nên kiểm sau vẫn chặn.
        Assert.Equal("Sto_CBReqCreate_VINBelongToAnother", await Check(new CbReqLine("V1", "KDT2", "KDT", "TKI")));

        var order = new StoRearCBDtl { OrgId = Org, VIN = "V1", RearCBDtlStatus = "F", RearCBEndDate = Done };
        _db.StoRearCBDtls.Add(order);
        await _db.SaveChangesAsync();
        Assert.Null(await Check(new CbReqLine("V1", "KDT2", "KDT", "TKI")));

        order.RearCBEndDate = null;
        await _db.SaveChangesAsync();
        Assert.Equal("Sto_CBReqCreate_VINBelongToAnother", await Check(new CbReqLine("V1", "KDT2", "KDT", "TKI")));
    }

    [Fact]
    public async Task Lenh_xuat_xe_dieu_chuyen_thu_hoi_chua_ket_thuc_thi_chan()
    {
        var line = new CbReqLine("V1", "KBT", "KDT", "TKI");
        const string busy = "Sto_CBReqCreate_VINBelongToAnother";

        var retrieve = new CarRetrieve { OrgId = Org, Vin = "V1", RetrieveDtlStatus = "A" };
        _db.CarRetrieves.Add(retrieve);
        await _db.SaveChangesAsync();
        Assert.Null(await Check(line));   // chưa có lệnh xuất xe thì nguồn không nối tới lệnh thu hồi

        var delivery = new DeliveryOrderCar { OrgId = Org, Vin = "V1", DeliveryVIN = "V1", ConfirmStatus = "A", DeliveryEndDate = Done };
        _db.DeliveryOrderCars.Add(delivery);
        await _db.SaveChangesAsync();
        Assert.Equal(busy, await Check(line));

        retrieve.RetrieveEndDate = Done;
        await _db.SaveChangesAsync();
        Assert.Null(await Check(line));

        delivery.DeliveryEndDate = null;
        await _db.SaveChangesAsync();
        Assert.Equal(busy, await Check(line));

        delivery.ConfirmStatus = "R";
        _db.StorageRearrangeDetails.Add(new StorageRearrangeDetail { OrgId = Org, VIN = "V1", StorageCodeTo = "KBT", RearrangeDtlStatus = "A2" });
        await _db.SaveChangesAsync();
        Assert.Equal(busy, await Check(line));
    }
}

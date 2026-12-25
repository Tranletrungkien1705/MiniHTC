using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using MiniHTC.Data;
using MiniHTC.Models;
using MiniHTC.Modules.Legacy;
using Xunit;

namespace MiniHTC.Tests;

/// <summary>Kiểm xe khi tạo lệnh xuất xe theo `CarDeliveryOrderCreate_New20181119` (2010.HTC).</summary>
public sealed class DeliveryOrderCreatorTests : IAsyncLifetime
{
    private static readonly Guid Org = Guid.NewGuid();
    private static readonly DateTime Now = new(2026, 12, 25, 10, 0, 0);
    private readonly SqliteConnection _cn = new("DataSource=:memory:");
    private AppDbContext _db = null!;

    public async Task InitializeAsync()
    {
        await _cn.OpenAsync();
        _db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(_cn).Options);
        await _db.Database.EnsureCreatedAsync();
        _db.AddRange(
            new Dealer { OrgId = Org, DealerCode = "D01", FlagActive = "1" },
            new Dealer { OrgId = Org, DealerCode = "D02", FlagActive = "0" },
            new CarSpec { OrgId = Org, SpecCode = "SCBU", AssemblyStatus = "CBU" },
            new CarSpec { OrgId = Org, SpecCode = "SCKD", AssemblyStatus = "CKD" },
            Car("CAR1", "VIN1"),
            // Xe đặt hàng ghép VIN nằm ở dòng khác.
            new CarVinMaster { OrgId = Org, CarId = "CAR2", VIN = "", MappedVin = "VIN2", DealerCode = "D01", VINFreeStatus = "0", DeliveryStatus = "P", FlagAllowChangeVIN = "1", FlagActive = "1", ModelCode = "M2" },
            new CarVinMaster { OrgId = Org, VIN = "VIN2", StorageCodeCurrent = "K2", CQStartDate = Now.Date, VINFreeStatus = "0" },
            Car("OFF", "V-OFF", c => c.FlagActive = "0"),
            Car("DLV", "V-DLV", c => c.DeliveryStatus = "A"),
            Car("LOCK", "V-LOCK", c => c.FlagAllowChangeVIN = "0"),
            Car("FREE", "V-FREE", c => c.VINFreeStatus = "1"),
            Car("D09", "V-D09", c => c.DealerCode = "D09"),
            Car("NOSTO", "V-NOSTO", c => c.StorageCodeCurrent = null),
            Car("NOCQ", "V-NOCQ", c => c.CQStartDate = null),
            Car("CQMAI", "V-CQMAI", c => c.CQStartDate = Now.Date.AddDays(1)),
            Car("CBU", "V-CBU", c => { c.ActualSpec = "SCBU"; c.DeclarationNo = "TK001"; c.CustomsClearanceDate = Now.Date; }),
            Car("ORG", "V-ORG", c => c.OrgId = Guid.NewGuid()));
        await _db.SaveChangesAsync();
    }

    public async Task DisposeAsync() { await _db.DisposeAsync(); await _cn.DisposeAsync(); }

    private static CarVinMaster Car(string carId, string vin, Action<CarVinMaster>? change = null)
    {
        var car = new CarVinMaster
        {
            OrgId = Org, CarId = carId, VIN = vin, DealerCode = "D01", FlagActive = "1", DeliveryStatus = "P", FlagAllowChangeVIN = "1",
            VINFreeStatus = "0", StorageCodeCurrent = "K1", CQStartDate = Now.Date, ActualSpec = "SCKD", ModelCode = "M1",
        };
        change?.Invoke(car);
        return car;
    }

    private async Task<string?> Create(string dealer, params string[] cars)
    {
        var order = new DeliveryOrder
        {
            OrgId = Org, DoNo = "DO-NEW", DealerCode = dealer, CreatedBy = "lan",
            DeliveryAddress = "1 Láng Hạ", TransportCompanyName = "Vận tải A", TransportCompanyPhoneNo = "024", TransportCompanyFaxNo = "025",
        };
        var lines = cars.Select(c => new DeliveryOrderCar { OrgId = Org, Vin = c, StorageCode = "KHAI" }).ToList();
        return (await DeliveryOrderCreator.CreateAsync(_db, order, lines, Now))?.Code;
    }

    private async Task AddOrder(string carId, string vin, string status, string confirmStatus, DateTime? endDate)
    {
        var order = new DeliveryOrder { OrgId = Org, DoNo = "DO-OLD", DealerCode = "D01", Status = status };
        _db.Add(order);
        await _db.SaveChangesAsync();
        _db.Add(new DeliveryOrderCar { OrgId = Org, DoId = order.Id, CarId = carId, Vin = vin, ConfirmStatus = confirmStatus, DeliveryEndDate = endDate });
        await _db.SaveChangesAsync();
    }

    [Fact]
    public async Task Xe_du_dieu_kien_thi_tao_lenh_lay_kho_hien_tai_va_khoa_doi_VIN()
    {
        await AddOrder("CAR1", "VIN1", "R", "R", null);   // lệnh bị từ chối không giữ xe

        Assert.Null(await Create("D01", " vin1 ", "car2"));

        var order = await _db.DeliveryOrders.AsNoTracking().SingleAsync(o => o.DoNo == "DO-NEW");
        Assert.Equal(("P", "1 Láng Hạ", "Vận tải A", "024", "025"),
            (order.Status, order.DeliveryAddress, order.TransportCompanyName, order.TransportCompanyPhoneNo, order.TransportCompanyFaxNo));
        var lines = await _db.DeliveryOrderCars.AsNoTracking().Where(l => l.DoId == order.Id).OrderBy(l => l.CarId).ToListAsync();
        Assert.Equal(new[] { ("CAR1", "VIN1", "VIN1", "K1", "M1", "P"), ("CAR2", "VIN2", "VIN2", "K2", "M2", "P") },
            lines.Select(l => (l.CarId!, l.Vin, l.DeliveryVIN!, l.StorageCode!, l.ModelCode!, l.ConfirmStatus)).ToArray());
        Assert.All(await _db.CarVinMasters.AsNoTracking().Where(c => c.CarId == "CAR1" || c.CarId == "CAR2").ToListAsync(),
            c => Assert.Equal(("0", "lan"), (c.FlagAllowChangeVIN, c.LogLUBy)));

        // Xe đã khóa thì lập lệnh lần nữa bị chặn.
        Assert.Equal("CommonAppData_CarInvalidFlagAllowChangeVIN", await Create("D01", "CAR1"));
    }

    [Theory]
    [InlineData("D99", "CAR1", "CommonAppData_MstDealerNotFound")]
    [InlineData("D02", "CAR1", "CommonAppData_MstDealerInvalidFlagActive")]
    [InlineData("D01", "KHONGCO", "CommonAppData_CarCarIdNotFound")]
    [InlineData("D01", "ORG", "CommonAppData_CarCarIdNotFound")]
    [InlineData("D01", "OFF", "CommonAppData_CarInvalidFlagActive")]
    [InlineData("D01", "DLV", "CommonAppData_CarInvalidDeliveryStatus")]
    [InlineData("D01", "LOCK", "CommonAppData_CarInvalidFlagAllowChangeVIN")]
    [InlineData("D01", "FREE", "CommonAppData_CarVINFree")]
    [InlineData("D01", "D09", "CommonAppData_CarDealerAccessDeny")]
    [InlineData("D01", "NOSTO", "CarDeliveryOrderCreate_DetailStorageCodeCurrentBeBlank")]
    [InlineData("D01", "NOCQ", "CarDeliveryOrderCreate_InvalidDetailCQStartDate")]
    [InlineData("D01", "CQMAI", "CarDeliveryOrderCreate_InvalidDetailCQStartDate")]
    public async Task Xe_sai_dieu_kien_thi_chan_va_khong_ghi_gi(string dealer, string car, string code)
    {
        Assert.Equal(code, await Create(dealer, car));
        Assert.Empty(await _db.DeliveryOrders.AsNoTracking().ToListAsync());
    }

    [Fact]
    public async Task Cung_xe_nhap_theo_ma_xe_va_VIN_la_trung() =>
        Assert.Equal("CarDeliveryOrderCreate_DuplicateKeyDetail", await Create("D01", "CAR1", "VIN1"));

    [Fact]
    public async Task Lenh_cu_chua_ket_thuc_hoac_da_giao_deu_giu_xe()
    {
        await AddOrder("CAR1", "VIN1", "A2", "A", null);
        Assert.Equal("CarDeliveryOrder_Create_ExistOther_NotFinshised", await Create("D01", "CAR1"));

        var line = await _db.DeliveryOrderCars.SingleAsync(l => l.CarId == "CAR1");
        (line.ConfirmStatus, line.DeliveryEndDate) = ("F", Now);
        await _db.SaveChangesAsync();
        Assert.Equal("CarDeliveryOrderCreate_CarIdBelongToAnotherDeliveryOrder", await Create("D01", "CAR1"));
    }

    [Fact]
    public async Task Dieu_chuyen_thu_hoi_dong_thung_chua_ket_thuc_thi_chan()
    {
        const string busy = "CarDeliveryOrder_Create_ExistOther_NotFinshised";

        var move = new StorageRearrangeDetail { OrgId = Org, VIN = "VIN1", StorageCodeTo = "K2", RearrangeDtlStatus = "A2" };
        _db.Add(move);
        await _db.SaveChangesAsync();
        Assert.Equal(busy, await Create("D01", "CAR1"));

        move.RearrangeEndDate = Now;
        var retrieve = new CarRetrieve { OrgId = Org, Vin = "VIN1", CarId = "CAR1", RetrieveDtlStatus = "A" };
        _db.Add(retrieve);
        await _db.SaveChangesAsync();
        Assert.Equal(busy, await Create("D01", "CAR1"));

        // Yêu cầu đóng thùng chưa có lệnh đóng thùng thì chặn; lệnh đóng thùng kết thúc rồi thì qua.
        retrieve.RetrieveEndDate = Now;
        _db.Add(new StoCBReqDtl { OrgId = Org, VIN = "VIN1", CBReqDtlStatus = "A" });
        await _db.SaveChangesAsync();
        Assert.Equal(busy, await Create("D01", "CAR1"));

        var box = new StoRearCBDtl { OrgId = Org, VIN = "VIN1", RearCBDtlStatus = "A" };
        _db.Add(box);
        await _db.SaveChangesAsync();
        Assert.Equal(busy, await Create("D01", "CAR1"));

        box.RearCBEndDate = Now;
        await _db.SaveChangesAsync();
        Assert.Null(await Create("D01", "CAR1"));
    }

    [Fact]
    public async Task Xe_CBU_phai_co_ngay_nop_thue_va_ngay_thong_quan()
    {
        const string code = "CarDeliveryOrderCreate_TblCarVIN_InvalidTaxPaymentDateorCQEndDateOrCustomsClearanceDate";
        var declaration = new CtTkhq { OrgId = Org, DeclarationNo = "TK001", OpenDate = Now.Date };
        _db.Add(declaration);
        await _db.SaveChangesAsync();
        Assert.Equal(code, await Create("D01", "CBU"));

        declaration.TaxPaymentDate = Now.Date;
        var car = await _db.CarVinMasters.SingleAsync(c => c.CarId == "CBU");
        car.CustomsClearanceDate = null;
        await _db.SaveChangesAsync();
        Assert.Equal(code, await Create("D01", "CBU"));

        car.CustomsClearanceDate = Now.Date;
        await _db.SaveChangesAsync();
        Assert.Null(await Create("D01", "CBU"));
    }
}

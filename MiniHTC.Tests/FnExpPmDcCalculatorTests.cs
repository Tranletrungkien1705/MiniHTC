using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using MiniHTC.Data;
using MiniHTC.Models;
using MiniHTC.Services;
using Xunit;

namespace MiniHTC.Tests;

/// <summary>Số liệu tính tay theo `zzz_..._Calc_CntDate_Pmt_New20220331` (2010.HTC DMS40/0.41.CalcFnExp.cs:795): kỳ 01-31/12/2026, kỳ trước hết 30/11, giá xe 720 triệu, CPTC 10%, CKTT 5%.</summary>
public sealed class FnExpPmDcCalculatorTests : IAsyncLifetime
{
    private static readonly Guid Org = Guid.NewGuid();
    private readonly SqliteConnection _cn = new("DataSource=:memory:");
    private AppDbContext _db = null!;

    public async Task InitializeAsync()
    {
        await _cn.OpenAsync();
        _db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(_cn).Options);
        await _db.Database.EnsureCreatedAsync();
    }

    public async Task DisposeAsync() { await _db.DisposeAsync(); await _cn.DisposeAsync(); }

    private static FnExpPmDcAmount Calc(FnExpPmDcCar car) =>
        FnExpPmDcCalculator.Calc(car, new(2026, 12, 1), new(2026, 12, 31), new(2026, 11, 30), 10m, 5m);

    private static FnExpPmDcCar Car(string assembly = "CKD", string soType = "P", string? spCode = null,
        DateTime? done = null, DateTime? duty = null, DateTime? dateEnd = null, DateTime? cancel = null) =>
        new("CAR1", "VIN1", "S1", "SO-1", 720_000_000m, assembly, soType, spCode, done, cancel, null, duty, null, dateEnd, null);

    [Theory]
    [InlineData("CKD")]
    [InlineData("CBU")]
    public void Tra_du_trong_ky_tach_coc_15_va_bao_lanh_85(string assembly)
    {
        var a = Calc(Car(assembly, done: new(2026, 12, 21), duty: new(2026, 11, 10), dateEnd: new(2026, 12, 11)));

        Assert.Equal((21, 630_000m), (a.FnDepositCountDate, a.FnDepositAmount));   // 30/11 -> 21/12
        Assert.Equal((10, 1_700_000m), (a.FnGrtCountDate, a.FnGrtAmount));         // 11/12 -> 21/12
        Assert.Equal(2_330_000m, a.FnTotalAmount);
        Assert.Equal((0, 0m), (a.PDCountDate, a.PDAmount));                        // trả sau hạn: không chiết khấu
    }

    [Fact]
    public void Chua_tra_du_thi_tinh_toi_het_ky()
    {
        var a = Calc(Car(duty: new(2026, 10, 1), dateEnd: new(2027, 1, 5)));

        Assert.Equal((31, 930_000m), (a.FnDepositCountDate, a.FnDepositAmount));
        Assert.Equal((0, 0), (a.FnGrtCountDate, a.PDCountDate));
        Assert.Equal(a, Calc(Car(done: new(2027, 1, 2), duty: new(2026, 10, 1), dateEnd: new(2027, 1, 5))));
        Assert.Equal(0m, Calc(Car(done: new(2026, 11, 20), duty: new(2026, 10, 1))).FnTotalAmount);
    }

    [Theory]
    [InlineData("P", null, 15)]
    [InlineData("U", "CCK", 15)]
    [InlineData("U", "CSC", 0)]
    public void Chiet_khau_tran_15_ngay_va_theo_loai_don(string soType, string? spCode, int days)
    {
        var a = Calc(Car("CBU", soType, spCode, done: new(2026, 12, 21), dateEnd: new(2027, 1, 30)));

        Assert.Equal((days, days == 0 ? 0m : 1_275_000m), (a.PDCountDate, a.PDAmount));
    }

    [Fact]
    public void Chiet_khau_khi_chua_co_ngay_het_han_va_khi_xe_huy()
    {
        Assert.Equal(15, Calc(Car(done: new(2026, 12, 21))).PDCountDate);
        Assert.Equal(0, Calc(Car(done: new(2026, 12, 21), cancel: new(2026, 12, 21))).PDCountDate);
        Assert.Equal(4, Calc(Car(done: new(2026, 12, 21), dateEnd: new(2026, 12, 25))).PDCountDate);
    }

    [Fact]
    public async Task Doc_xe_lay_ngay_tra_du_tu_phieu_F_va_chan_xe_sai()
    {
        var order = new SalesOrder { OrgId = Org, SoCode = "SO-1", OrderType = "Plan", Status = "A2", DealerCode = "D01", DepositDutyEndDate = new(2026, 11, 10) };
        var grt = new BankGuarantee { OrgId = Org, GuaranteeNo = "BL-1", DealerCode = "D01", Status = "A", DateEnd = new(2026, 12, 11), TermActual = 30 };
        _db.AddRange(order, grt);
        await _db.SaveChangesAsync();
        _db.AddRange(
            new CarVinMaster { OrgId = Org, VIN = "VIN1", CarId = "CAR1", DealerCode = "D01", SOCode = "SO-1", ModelCode = "M1", SpecCode = "S1", ColorCode = "W", UnitPriceActual = 720_000_000m, PaymentStatus = "P" },
            new CarVinMaster { OrgId = Org, VIN = "VIN2", CarId = "CAR2", DealerCode = "D01", SOCode = "SO-HUY", UnitPriceActual = 1m },
            new CarVinMaster { OrgId = Guid.NewGuid(), VIN = "VIN9", CarId = "CAR9", DealerCode = "D01", SOCode = "SO-1", UnitPriceActual = 1m },
            new CarSpec { OrgId = Org, SpecCode = "S1", AssemblyStatus = "CKD" },
            new BankGuaranteeDtl { OrgId = Org, GuaranteeId = grt.Id, VIN = "VIN1", CarId = "CAR1", GuaranteeDetailStatus = "A" });
        AddPayment("TT-1", new(2026, 12, 5), 420_000_000m, "F");
        AddPayment("TT-2", new(2026, 12, 21), 300_000_000m, "F");
        AddPayment("TT-3", new(2026, 12, 29), 5_000_000m, "A");
        await _db.SaveChangesAsync();

        var (cars, _, error) = await LoadAsync("D01", ("CAR1", ""));
        Assert.Null(error);
        var car = Assert.Single(cars);
        Assert.Equal(new DateTime(2026, 12, 21), car.TotalCompletedDate);
        Assert.Equal(2_330_000m, Calc(car).FnTotalAmount);

        Assert.Equal("ErrHTC.CommonAppData_CarDealerAccessDeny", (await LoadAsync("D02", ("CAR1", "VIN1"))).ErrorCode);
        Assert.Equal("ErrHTC.CommonAppData_CarCarIdNotFound", (await LoadAsync("D01", ("CAR9", "VIN9"))).ErrorCode);   // xe của tổ chức khác
        Assert.Equal("ErrHTC.DMS40_FnExp_Calc_FnExp_PmDc_Save", (await LoadAsync("D01", ("CAR2", "VIN2"))).ErrorCode);   // không có đơn hiệu lực
        Assert.NotNull((await LoadAsync("D01", ("CAR1", "VIN1"), ("", "VIN1"))).Error);                                // trùng xe
    }

    private Task<(List<FnExpPmDcCar> Cars, string? ErrorCode, string? Error)> LoadAsync(string dealer, params (string, string)[] keys) =>
        FnExpPmDcCalculator.LoadCarsAsync(_db, Org, dealer, keys);

    private void AddPayment(string no, DateTime paid, decimal amount, string status) => _db.AddRange(
        new PmtPayment { OrgId = Org, PaymentNo = no, DealerCode = "D01", PaymentStatus = status, PaymentEndDate = paid },
        new PmtPaymentDetail { OrgId = Org, PaymentNo = no, CarId = "CAR1", Amount = amount });
}

using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using MiniHTC.Data;
using MiniHTC.Models;
using MiniHTC.Modules.Sales;
using Xunit;

namespace MiniHTC.Tests;

/// <summary>Sửa hợp đồng bán lẻ theo từng xe (2010.HTC BizHTC.Contract.cs:9407) và cột khách hàng trên lưới (:7168).</summary>
public sealed class RetailContractCarSaverTests : IAsyncLifetime
{
    private static readonly Guid Org = TenantContext.DefaultOrgId;
    private static readonly DateTime Signed = new(2026, 1, 10), Delivery = new(2026, 2, 1), Now = new(2026, 1, 15, 9, 0, 0);
    private readonly SqliteConnection _cn = new("DataSource=:memory:");
    private AppDbContext _db = null!;

    public async Task InitializeAsync()
    {
        await _cn.OpenAsync();
        _db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(_cn).Options);
        await _db.Database.EnsureCreatedAsync();
        _db.AddRange(
            new DlrContract { OrgId = Org, DlrContractNo = "HD1", DealerCode = "D01", Status = "A", ContractDate = Signed, VersionCount = 1, CustomerCode = "KH1", TransactorCode = "KH2" },
            Car("HD1.01", "RED"), Car("HD1.02", "RED"), Car("HD1.03", "WHITE"),
            Line("RED", 2, 220m), Line("WHITE", 1, 110m),
            new CarSpec { OrgId = Org, ModelCode = "M1", SpecCode = "S1" }, new CarSpec { OrgId = Org, ModelCode = "M1", SpecCode = "S2" },
            new CarSpec { OrgId = Org, ModelCode = "M2", SpecCode = "S9" }, new CarSpec { OrgId = Guid.NewGuid(), ModelCode = "M1", SpecCode = "S8" },
            new MstCarColor { OrgId = Org, ModelCode = "M1", ColorCode = "RED" }, new MstCarColor { OrgId = Org, ModelCode = "M1", ColorCode = "WHITE" },
            new MstCarColor { OrgId = Org, ModelCode = "M2", ColorCode = "BLUE" });
        await _db.SaveChangesAsync();
    }

    public async Task DisposeAsync() { await _db.DisposeAsync(); await _cn.DisposeAsync(); }

    private static DlrContractCar Car(string id, string color) =>
        new() { OrgId = Org, DlrContractNo = "HD1", CtrCarId = id, ModelCode = "M1", SpecCode = "S1", ColorCode = color, DlvExpectedDate = Delivery, UnitPrice = 100m };
    private static DlrContractDetail Line(string color, int qty, decimal total) =>
        new() { OrgId = Org, DlrContractNo = "HD1", ModelCode = "M1", SpecCode = "S1", ColorCode = color, Qty = qty, DlvExpectedDate = Delivery, Price = 100m, UnitPrice = 100m, VAT = 10m, AmountVAT = 10m * qty, TotalAmountAfterVAT = total, TotalMoney = total, OriginCar = "VN" };

    private Task<RetailContractCarSaveResult> SaveAsync(params RetailContractCarEdit[] cars) =>
        RetailContractCarSaver.SaveAsync(_db, Org, "hd1", cars, null, null, "tester", Now);
    private Task<RetailContractCarSaveResult> SaveLinesAsync(params W7ContractDetailLineDto[] lines) =>
        RetailContractCarSaver.SaveAsync(_db, Org, "HD1", null, lines, null, "tester", Now);
    private async Task<string[]> CarsAsync() =>
        (await _db.DlrContractCars.AsNoTracking().OrderBy(c => c.CtrCarId).ToListAsync()).Select(c => $"{c.Id}:{c.CtrCarId}:{c.SpecCode}:{c.ColorCode}").ToArray();

    [Fact]
    public async Task ChangingOneCar_KeepsEveryCarId_AndRecountsLines()
    {
        var before = await CarsAsync();
        var r = await SaveAsync(new RetailContractCarEdit("hd1.02", "s1", "white", Delivery));
        Assert.Null(r.Code);

        var after = await CarsAsync();
        Assert.Equal(new[] { before[0], before[1].Replace("RED", "WHITE"), before[2] }, after);

        // Đếm tay: đỏ 2 -> 1 (220 -> 110), trắng 1 -> 2 (110 -> 220); giá và xuất xứ của dòng giữ nguyên.
        var lines = await _db.DlrContractDetails.AsNoTracking().ToDictionaryAsync(d => d.ColorCode!);
        Assert.Equal((1, 110m, "VN"), (lines["RED"].Qty, lines["RED"].TotalAmountAfterVAT, lines["RED"].OriginCar));
        Assert.Equal((2, 220m, "VN"), (lines["WHITE"].Qty, lines["WHITE"].TotalAmountAfterVAT, lines["WHITE"].OriginCar));
        Assert.Equal(new[] { 1, 2 }, (await _db.DlrContractDtlHiss.Where(h => h.VersionDTimeCurr == Now).ToListAsync()).Select(h => h.Qty).OrderBy(q => q));
        Assert.Equal((2, "tester"), (r.Contract!.VersionCount, r.Contract.VersionUpdateBy));
    }

    [Fact]
    public async Task ChangingSpecOfLastCar_RemovesEmptyLine_AndAddsLineWithoutPrice()
    {
        Assert.Null((await SaveAsync(new RetailContractCarEdit("HD1.03", "S2", "WHITE", Delivery))).Code);
        var lines = await _db.DlrContractDetails.AsNoTracking().OrderBy(d => d.SpecCode).ToListAsync();
        Assert.Equal(new[] { ("S1", "RED", 2), ("S2", "WHITE", 1) }, lines.Select(d => (d.SpecCode!, d.ColorCode!, d.Qty)));
        Assert.Null(lines[1].UnitPrice);
    }

    [Theory]
    [InlineData("HD1.09", "S1", "RED", 1, "ErrHTC.Dlr_ContractCar_CheckDB_ContractCarNotFound")]
    [InlineData("HD1.01", "S9", "RED", 1, "ErrHTC.CommonAppData_MstModelNotMatchWithSpecCode")]
    [InlineData("HD1.01", "S8", "RED", 1, "ErrHTC.CommonAppData_MstModelNotMatchWithSpecCode")]
    [InlineData("HD1.01", "S1", "BLUE", 1, "ErrHTC.CommonAppData_MstModelNotMatchWithColor")]
    [InlineData("HD1.01", "S1", "WHITE", -30, "ErrHTC.Dlr_ContractDetail_Save_InvalidDetailDlvExpectedDate_ContractDate")]
    [InlineData("HD1.01", "S1", "RED", 0, "ErrHTC.Dlr_ContractDetail_Save")]
    public async Task InvalidCar_IsBlocked(string id, string spec, string color, int days, string code)
    {
        Assert.Equal(code, (await SaveAsync(new RetailContractCarEdit(id, spec, color, Delivery.AddDays(days)))).Code);
        _db.ChangeTracker.Clear();
        Assert.Equal(1, (await _db.DlrContracts.SingleAsync()).VersionCount);
        Assert.Empty(await _db.DlrContractDtlHiss.ToListAsync());
    }

    [Fact]
    public async Task DeliveredCar_BlocksWholeContract()
    {
        (await _db.DlrContractCars.SingleAsync(c => c.CtrCarId == "HD1.03")).FlagDelivery = "1";
        await _db.SaveChangesAsync();
        Assert.Equal("ErrHTC.Dlr_ContractDetail_Save_CtrCarIdisCancelorDelivery", (await SaveAsync(new RetailContractCarEdit("HD1.01", "S1", "WHITE", Delivery))).Code);
    }

    [Fact]
    public async Task QuantityLines_ReuseExistingCars_AndCannotAddCars()
    {
        var before = await CarsAsync();
        Assert.Equal("ErrHTC.Dlr_ContractDetailUpdate_InvalidQtyUpdate",
            (await SaveLinesAsync(new("M1", "S1", "RED", 3, Delivery, 100m), new("M1", "S1", "WHITE", 1, Delivery, 100m))).Code);
        _db.ChangeTracker.Clear();

        Assert.Null((await SaveLinesAsync(new("M1", "S1", "WHITE", 2, Delivery, 120m), new("M1", "S1", "RED", 1, Delivery, 100m))).Code);
        Assert.Equal(new[] { before[0], before[1].Replace("RED", "WHITE"), before[2] }, await CarsAsync());
        // 120 x 2 xe + 10% thuế = 264.
        Assert.Equal(264m, (await _db.DlrContractDetails.AsNoTracking().SingleAsync(d => d.ColorCode == "WHITE")).TotalAmountAfterVAT);
    }

    [Fact]
    public async Task ListInfo_FillsOwnerTransactorAndStaff()
    {
        _db.AddRange(
            new DealerCustomer { OrgId = Org, CustomerCode = "KH1", FullName = "Chủ xe", Address = "Số 1", PhoneNo = "0900000001", IDCardNo = "001", IDCardType = "CMND", DateOfBirth = new DateTime(1990, 5, 6), ProvinceCode = "P1", DistrictCode = "Q1" },
            new DealerCustomer { OrgId = Org, CustomerCode = "KH2", FullName = "Người mua hộ", ProvinceCode = "P2", DistrictCode = "Q1" },
            new MstProvince { OrgId = Org, ProvinceCode = "P1", ProvinceName = "Tỉnh 1" }, new MstProvince { OrgId = Org, ProvinceCode = "P2", ProvinceName = "Tỉnh 2", FlagActive = "0" },
            new MstDistrict { OrgId = Org, ProvinceCode = "P1", DistrictCode = "Q1", DistrictName = "Huyện 1" }, new MstDistrict { OrgId = Org, ProvinceCode = "P2", DistrictCode = "Q1", DistrictName = "Huyện 2" },
            new Dealer { OrgId = Org, DealerCode = "D01", DealerName = "Đại lý 1", HTCStaffInCharge = "NV01" });
        await _db.SaveChangesAsync();

        var row = new RetailContractListInfo();
        await RetailContractListInfo.FillAsync(_db, Org, await _db.DlrContracts.ToListAsync(), new[] { row });
        Assert.Equal(new RetailContractListInfo
        {
            IDCardNo = "001", IDCardType = "CMND", DateOfBirth = new DateTime(1990, 5, 6), Address = "Số 1", PhoneNo = "0900000001",
            ProvinceName = "Tỉnh 1", DistrictName = "Huyện 1", TransactorName = "Người mua hộ", TransactorAddress = "", TransactorPhoneNo = "",
            TransactorProvinceName = null, TransactorDistrictName = "Huyện 2", HTCStaffInCharge = "NV01"
        }, row);
    }
}

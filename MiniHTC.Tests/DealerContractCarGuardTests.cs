using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using MiniHTC.Data;
using MiniHTC.Models;
using MiniHTC.Modules.Legacy;
using Xunit;

namespace MiniHTC.Tests;

/// <summary>Kiểm xe khi tạo hợp đồng đại lý theo `ContractDealerContractCreate_New20181119` (2010.HTC).</summary>
public sealed class DealerContractCarGuardTests : IAsyncLifetime
{
    private static readonly Guid Org = TenantContext.DefaultOrgId;
    private static readonly Guid OtherOrg = Guid.NewGuid();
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
            Car(Org, "CAR1", "VIN1", "D01", "1", 500m),
            Car(Org, "CAR2", "VIN2", "D01", "1", 700m),
            Car(Org, "CAROFF", "VIN3", "D01", "0", 500m),
            Car(Org, "CARD09", "VIN4", "D09", "1", 500m),
            Car(Org, "CARNOPRICE", "VIN5", "D01", "1", null),
            Car(Org, "CARD02", "VIN6", "D02", "1", 500m),
            Car(OtherOrg, "CARORG", "VIN7", "D01", "1", 500m));
        await _db.SaveChangesAsync();
    }

    public async Task DisposeAsync() { await _db.DisposeAsync(); await _cn.DisposeAsync(); }

    private static CarVinMaster Car(Guid org, string carId, string vin, string dealer, string flag, decimal? price) =>
        new() { OrgId = org, CarId = carId, VIN = vin, DealerCode = dealer, FlagActive = flag, UnitPriceActual = price };

    private Task<(DealerContract? Row, string? Code, string? Error)> Create(string no, string dealer, params (string, decimal)[] cars) =>
        DealerContractCarGuard.CreateAsync(_db, Org, no, null, dealer, null, cars);

    private async Task AddContract(Guid org, string status, string carId)
    {
        var c = new DealerContract { OrgId = org, DealerContractNo = "OLD01", DealerCode = "D01", Status = status };
        _db.Add(c);
        await _db.SaveChangesAsync();
        _db.Add(new DealerContractDetail { OrgId = org, DealerContractId = c.Id, DealerContractNo = "OLD01", CarId = carId });
        await _db.SaveChangesAsync();
    }

    [Fact]
    public async Task Xe_hop_le_thi_tao_va_lay_don_gia_thuc_te_cua_xe()
    {
        // Tổng khai báo 600 + 600 = 1200 khớp đơn giá thực tế 500 + 700; từng dòng lưu theo xe, không theo khai báo.
        var (row, _, error) = await Create("DC001", " d01 ", (" car1 ", 600m), ("VIN2", 600m));

        Assert.Null(error);
        Assert.Equal(("DC001", "D01", 1200m, "P"), (row!.DealerContractNo, row.DealerCode, row.TotalAmount, row.Status));
        var lines = await _db.DealerContractDetails.AsNoTracking().OrderBy(x => x.CarId).ToListAsync();
        Assert.Equal(new[] { ("CAR1", 500m, "P", "DC001"), ("CAR2", 700m, "P", "DC001") },
            lines.Select(l => (l.CarId, l.UnitPrice, l.ContractDetailStatus, l.DealerContractNo!)).ToArray());
    }

    [Theory]
    [InlineData("D01", "KHONGCO", 500, "ErrHTC.CommonAppData_CarCarIdNotFound")]
    [InlineData("D01", "CARORG", 500, "ErrHTC.CommonAppData_CarCarIdNotFound")]
    [InlineData("D01", "CAROFF", 500, "ErrHTC.CommonAppData_CarInvalidFlagActive")]
    [InlineData("D01", "CARD09", 500, "ErrHTC.CommonAppData_CarDealerAccessDeny")]
    [InlineData("D01", "CARNOPRICE", 500, "ErrHTC.ContractDealerContractCreate")]
    [InlineData("D01", "CAR1", 499, "ErrHTC.ContractDealerContractCreate_CheckSumAmountFailed")]
    [InlineData("D01", "CAR1", 0, "ErrHTC.ContractDealerContractCreate_InvalidTotalAmount")]
    [InlineData("D02", "CARD02", 500, "ErrHTC.CommonAppData_MstDealerInvalidFlagActive")]
    [InlineData("D99", "CAR1", 500, "ErrHTC.CommonAppData_MstDealerNotFound")]
    public async Task Sai_xe_dai_ly_hoac_tong_tien_thi_chan(string dealer, string carId, int price, string code)
    {
        var result = await Create("DC001", dealer, (carId, price));

        Assert.Null(result.Row);
        Assert.Equal(code, result.Code);
        Assert.False(await _db.DealerContracts.AnyAsync());
    }

    [Fact]
    public async Task Mot_xe_nhap_bang_ma_xe_va_vin_la_trung()
    {
        Assert.Equal("ErrHTC.ContractDealerContractCreate_DuplicateKeyDetail",
            (await Create("DC001", "D01", ("CAR1", 500m), ("VIN1", 500m))).Code);
    }

    [Theory]
    [InlineData("P", true)]
    [InlineData("A", true)]
    [InlineData("A1", true)]
    [InlineData("A2", true)]
    [InlineData("F", true)]
    [InlineData("R", false)]
    [InlineData("C", false)]
    public async Task Xe_thuoc_hop_dong_khac_thi_chan_theo_trang_thai(string status, bool blocked)
    {
        await AddContract(Org, status, "CAR1");

        var result = await Create("DC001", "D01", ("CAR1", 500m));

        Assert.Equal(blocked ? "ErrHTC.ContractDealerContractCreate_CarIdBelongToAnotherDealerContract" : null, result.Code);
        Assert.Equal(blocked ? 1 : 2, await _db.DealerContracts.CountAsync());
    }

    [Fact]
    public async Task Hop_dong_cua_to_chuc_khac_khong_chan()
    {
        await AddContract(OtherOrg, "A", "CAR1");

        Assert.Null((await Create("DC001", "D01", ("CAR1", 500m))).Error);
    }
}

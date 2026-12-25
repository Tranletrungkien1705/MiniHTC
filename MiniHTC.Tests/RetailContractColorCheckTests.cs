using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using MiniHTC.Data;
using MiniHTC.Models;
using MiniHTC.Modules.Legacy;
using Xunit;

namespace MiniHTC.Tests;

/// <summary>Kiểm màu và trạng thái hợp đồng khi lập giao dịch từ hợp đồng bán lẻ (2010.HTC FrmNewDealFromRetail.cs:440).</summary>
public sealed class RetailContractColorCheckTests : IAsyncLifetime
{
    private static readonly Guid Org = TenantContext.DefaultOrgId;
    private readonly SqliteConnection _cn = new("DataSource=:memory:");
    private AppDbContext _db = null!;

    public async Task InitializeAsync()
    {
        await _cn.OpenAsync();
        _db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(_cn).Options);
        await _db.Database.EnsureCreatedAsync();
        _db.AddRange(
            new DlrContract { OrgId = Org, DlrContractNo = "HD1", DealerCode = "D01", Status = "A" },
            ContractCar("HD1.01", "RED"), ContractCar("HD1.02", "WHITE", delivered: "1"), ContractCar("HD1.03", "WHITE"),
            Car("VINRED", "red"), Car("VINWHITE", "WHITE"), Car("VINBLUE", "BLUE"));
        await _db.SaveChangesAsync();
    }

    public async Task DisposeAsync() { await _db.DisposeAsync(); await _cn.DisposeAsync(); }

    private static DlrContractCar ContractCar(string id, string color, string delivered = "0") =>
        new() { OrgId = Org, DlrContractNo = "HD1", CtrCarId = id, ModelCode = "M1", SpecCode = "S1", ColorCode = color, FlagDelivery = delivered };
    private static CarVinMaster Car(string vin, string color) =>
        new() { OrgId = Org, VIN = vin, ModelCode = "M1", SpecCode = "S1", ColorCode = color };

    private Task<RetailContractColorResult> CheckAsync(bool confirmed, params (string, string?)[] cars) =>
        RetailContractColorCheck.CheckAsync(_db, Org, "hd1", cars, confirmed);

    [Fact]
    public async Task SameColor_PassesAndKeepsContractCar()
    {
        var r = await CheckAsync(false, ("VINRED", "HD1.01"));
        Assert.Null(r.Code);
        Assert.Equal(new[] { "HD1.01" }, r.CtrCarIds);
    }

    [Fact]
    public async Task DifferentColor_WarnsWithEveryCar_UntilConfirmed()
    {
        var warned = await CheckAsync(false, ("VINWHITE", "HD1.01"), ("VINBLUE", "HD1.03"));
        Assert.Equal("ErrHTC.DealerSalesDealWarning_InputDetailNotColorDlrContract", warned.Code);
        Assert.Equal(new RetailContractColorMismatch[] { new("VINWHITE", "WHITE", "RED"), new("VINBLUE", "BLUE", "WHITE") }, warned.Mismatches!);

        // HD1.02 đúng màu trắng nhưng đã giao, nên xe trắng phải nhận HD1.03.
        var confirmed = await CheckAsync(true, ("VINWHITE", "HD1.01"));
        Assert.Null(confirmed.Code);
        Assert.Equal(new[] { "HD1.03" }, confirmed.CtrCarIds);
    }

    [Fact]
    public async Task ConfirmedColorNotInContract_KeepsChoiceForCreatorToBlock()
    {
        Assert.Equal(new[] { "HD1.01" }, (await CheckAsync(true, ("VINBLUE", "HD1.01"))).CtrCarIds);
    }

    [Theory]
    [InlineData("P")]
    [InlineData("F")]
    public async Task ContractNotApproved_IsBlocked(string status)
    {
        (await _db.DlrContracts.SingleAsync()).Status = status;
        await _db.SaveChangesAsync();
        var r = await CheckAsync(true, ("VINRED", "HD1.01"));
        Assert.Equal("ErrHTC.CommonAppData_ContractDealerContractStatusNotMatched", r.Code);
        Assert.Null(r.Mismatches);
    }
}

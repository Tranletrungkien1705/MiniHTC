using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using MiniHTC.Data;
using MiniHTC.Models;
using MiniHTC.Services;
using Xunit;

namespace MiniHTC.Tests;

/// <summary>Duyệt thế chấp theo `RM_ReqMortgageDtl_ApproveX` (BizHTC.GiaiChap.cs:1277-1585).</summary>
public sealed class ReqMortgageApproverTests : IAsyncLifetime
{
    private static readonly Guid Org = TenantContext.DefaultOrgId;
    private static readonly Guid OtherOrg = Guid.NewGuid();
    private static readonly DateTime Now = new(2026, 12, 25, 9, 30, 0);
    private static readonly DateTime OldRedeem = new(2026, 11, 1);
    private readonly SqliteConnection _cn = new("DataSource=:memory:");
    private AppDbContext _db = null!;

    public async Task InitializeAsync()
    {
        await _cn.OpenAsync();
        _db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(_cn).Options);
        await _db.Database.EnsureCreatedAsync();
        var header = new ReqMortgage { OrgId = Org, ReqRMNo = "RM001", MortageBankCode = "BIDV", Status = "P" };
        _db.AddRange(header, new MstBank { OrgId = Org, BankCode = "BIDV", FlagActive = "1" },
            Car(Org, "VIN1"), Car(Org, "VIN2"), Car(OtherOrg, "VIN1"));
        await _db.SaveChangesAsync();
        _db.AddRange(
            new ReqMortgageCar { OrgId = Org, ReqMortgageId = header.Id, VIN = "VIN1" },
            new ReqMortgageCar { OrgId = Org, ReqMortgageId = header.Id, VIN = "VIN2" });
        await _db.SaveChangesAsync();
    }

    public async Task DisposeAsync() { await _db.DisposeAsync(); await _cn.DisposeAsync(); }

    private static CarVinMaster Car(Guid org, string vin) => new()
    { OrgId = org, VIN = vin, MortageBankCode = "HTC.HO", RedeemDate = OldRedeem };

    private Task<ReqMortgageApproveResult> Approve(params string[]? vins) =>
        ReqMortgageApprover.ApproveAsync(_db, Org, "rm001", vins, "u1", Now);

    private Task<CarVinMaster> ReadCar(string vin, Guid? org = null) =>
        _db.CarVinMasters.AsNoTracking().SingleAsync(x => x.OrgId == (org ?? Org) && x.VIN == vin);

    private async Task AssertCar(string vin, string bank, DateTime? start, DateTime? redeem)
    {
        var car = await ReadCar(vin);
        Assert.Equal(bank, car.MortageBankCode);
        Assert.Equal(start, car.MortageStartDate);
        Assert.Equal(redeem, car.RedeemDate);
    }

    private async Task AssertNothingWritten()
    {
        Assert.False(_db.ChangeTracker.HasChanges());
        await AssertCar("VIN1", "HTC.HO", null, OldRedeem);
        await AssertCar("VIN2", "HTC.HO", null, OldRedeem);
    }

    [Fact]
    public async Task Duyet_tung_xe_cap_nhat_ho_so_xe_va_chi_dong_phieu_khi_het_dong_cho()
    {
        var first = await Approve("vin1");

        Assert.Null(first.Code);
        Assert.Equal(1, first.RemainingPending);
        Assert.Equal(1, first.CarsUpdated);
        await AssertCar("VIN1", "BIDV", Now.Date, null);
        Assert.Equal("u1", (await ReadCar("VIN1")).LogLUBy);
        Assert.Equal("HTC.HO", (await ReadCar("VIN2")).MortageBankCode);
        Assert.Equal("HTC.HO", (await ReadCar("VIN1", OtherOrg)).MortageBankCode);
        Assert.Equal("P", (await _db.ReqMortgages.AsNoTracking().SingleAsync()).Status);

        Assert.Null((await Approve(null)).Code);

        Assert.Equal("BIDV", (await ReadCar("VIN2")).MortageBankCode);
        var header = await _db.ReqMortgages.AsNoTracking().SingleAsync();
        Assert.Equal("A", header.Status);
        Assert.Equal("u1", header.ApprovedBy);
        Assert.Equal(Now, header.ApprovedAt);
    }

    [Theory]
    [InlineData("1", "C", "VIN1", "RM_ReqMortgage_CheckDB_RMStatusNotMatched")]
    [InlineData("0", "P", "VIN1", "Mst_Bank_CheckDB_StatusNotMatched")]
    [InlineData("1", "P", "VIN9", "RM_ReqMortgageDtl_CheckDB_ReqMortgageDtlNotFound")]
    public async Task Sai_dieu_kien_thi_chan_va_khong_ghi_gi(string bankActive, string status, string secondVin, string code)
    {
        (await _db.MstBanks.SingleAsync()).FlagActive = bankActive;
        (await _db.ReqMortgages.SingleAsync()).Status = status;
        await _db.SaveChangesAsync();

        Assert.Equal(code, (await Approve("VIN2", secondVin)).Code);
        await AssertNothingWritten();
    }

    [Fact]
    public async Task Dong_da_duyet_thi_khong_duyet_lai()
    {
        await Approve("VIN1");
        Assert.Equal("RM_ReqMortgageDtl_CheckDB_RMDtlStatusNotMatched", (await Approve("VIN2", "VIN1")).Code);
        Assert.Equal("HTC.HO", (await ReadCar("VIN2")).MortageBankCode);
    }

    [Fact]
    public async Task Giai_chap_tra_ho_so_xe_ve_HTC()
    {
        await Approve("VIN1");
        Assert.Equal(1, await ReqMortgageApprover.MarkCarsRedeemedAsync(_db, Org, new[] { "vin1" }, "u2", Now));
        await _db.SaveChangesAsync();
        await AssertCar("VIN1", "HTC.HO", null, Now.Date);
    }
}

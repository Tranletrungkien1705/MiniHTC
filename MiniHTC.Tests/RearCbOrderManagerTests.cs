using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using MiniHTC.Data;
using MiniHTC.Models;
using MiniHTC.Services;
using Xunit;

namespace MiniHTC.Tests;

/// <summary>Lệnh đóng thùng theo FrmMngRearCBSC và StorageRearCBDetailUpdate_New20181119 (Biz.HTC.WH.cs:115408, 2010.HTC).</summary>
public sealed class RearCbOrderManagerTests : IAsyncLifetime
{
    private static readonly Guid Org = TenantContext.DefaultOrgId;
    private static readonly Guid OtherOrg = Guid.Parse("00000000-0000-0000-0000-0000000000ff");
    private static readonly DateTime Start = new(2026, 9, 5);
    private readonly SqliteConnection _cn = new("DataSource=:memory:");
    private AppDbContext _db = null!;
    private long _orderId;

    public async Task InitializeAsync()
    {
        await _cn.OpenAsync();
        _db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(_cn).Options);
        await _db.Database.EnsureCreatedAsync();

        var order = new StoRearCB { OrgId = Org, StoRearCBNo = "RCB1", RearCBStatus = "A", CreatedDate = Start };
        var rejected = new StoCBReq { OrgId = Org, CBReqNo = "CB0", CreatedDate = Start, CBReqStatus = "R" };
        var request = new StoCBReq { OrgId = Org, CBReqNo = "CB1", CreatedDate = Start, CBReqStatus = "A" };
        _db.AddRange(order, rejected, request);
        await _db.SaveChangesAsync();
        _orderId = order.Id;

        _db.AddRange(
            new StoRearCBDtl
            {
                OrgId = Org, StoRearCBId = order.Id, VIN = "VIN1", SpecCode = "SP1", ColorCode = "W", EngineNo = "ENG1", CBReqNo = "CB1",
                StorageCodeFrom = "KHOA", StorageCodeTo = "KHOB", ExpectedStartDate = Start, ExpectedEndDate = Start.AddDays(1), RearCBDtlStatus = "A",
            },
            new StoRearCBDtl { OrgId = Org, StoRearCBId = order.Id, VIN = "VIN2", CBReqNo = "CB0", StorageCodeFrom = "KHOA", StorageCodeTo = "KHOB" },
            new StoCBReqDtl { OrgId = Org, StoCBReqId = request.Id, VIN = "VIN1", StorageCodeFrom = "KHOA", CBReqDtlStatus = "A", LoaiThung = "Thùng kín" },
            new StoCBReqDtl { OrgId = Org, StoCBReqId = rejected.Id, VIN = "VIN2", StorageCodeFrom = "KHOA", CBReqDtlStatus = "R", LoaiThung = "Thùng lửng" },
            new CarVinMaster
            {
                OrgId = Org, VIN = "VIN1", ModelCode = "PORTER", SpecCode = "SP1", ColorCode = "W",
                ActualSpec = "SP2", SerialNo = "SER1", TypeCB = "Y", InspectionDate = new(2026, 9, 20),
            },
            new CarVinMaster { OrgId = OtherOrg, VIN = "VIN2", ModelCode = "PORTER", SerialNo = "KHAC-TO-CHUC", TypeCB = "N" },
            new CarSpec { OrgId = Org, SpecCode = "SP1", SpecDesc = "Sát xi" },
            new CarSpec { OrgId = Org, SpecCode = "SP2", SpecDesc = "Thùng kín 1T5" },
            new MstCarColor { OrgId = Org, ModelCode = "PORTER", ColorCode = "W", ColorExtNameVN = "Trắng", ColorIntNameVN = "Đen" },
            new Storage { OrgId = Org, StorageCode = "KHOB", StorageName = "Xưởng B", StorageAddress = "Số 1 đường B" });
        await _db.SaveChangesAsync();
        _db.ChangeTracker.Clear();
    }

    public async Task DisposeAsync() { await _db.DisposeAsync(); await _cn.DisposeAsync(); }

    private Task<StoRearCBDtl> DtlAsync(string vin) => _db.StoRearCBDtls.AsNoTracking().SingleAsync(d => d.VIN == vin);

    [Fact]
    public async Task Update_WritesExpectedEndDateRemarkAndConfirm_OnlyThatCar()
    {
        // Bằng ngày vận tải vẫn hợp lệ: nguồn chỉ chặn khi ExpectedStartDate > ExpectedEndDate.
        var r = await RearCbOrderManager.UpdateCarAsync(_db, Org, " rcb1 ", "vin1", Start.AddHours(9), "giao sớm", "tester");

        Assert.Null(r.Error);
        var d = await DtlAsync("VIN1");
        Assert.Equal((Start, "giao sớm", "tester"), (d.ExpectedEndDate!.Value, d.Remark, d.ConfirmBy));
        Assert.NotNull(d.ConfirmDate);
        Assert.Equal(TimeSpan.Zero, d.ConfirmDate!.Value.TimeOfDay);
        Assert.Null(d.RearCBEndDate);
        Assert.Equal("A", d.RearCBDtlStatus);
        Assert.Null((await DtlAsync("VIN2")).ConfirmBy);
    }

    [Fact]
    public async Task Update_Blocked_WhenDateInvalidOrCarNotInOrder()
    {
        const string badDate = "ErrHTC.StorageStorageRearrangeDetailUpdate_InvalidExpectedEndDate";
        Assert.Equal(badDate, (await RearCbOrderManager.UpdateCarAsync(_db, Org, "RCB1", "VIN1", Start.AddDays(-1), "x", "t")).Code);
        Assert.Equal(badDate, (await RearCbOrderManager.UpdateCarAsync(_db, Org, "RCB1", "VIN1", null, "x", "t")).Code);
        Assert.Equal(badDate, (await RearCbOrderManager.UpdateCarAsync(_db, Org, "RCB1", "VIN2", Start, "x", "t")).Code);
        Assert.Equal(404, (await RearCbOrderManager.UpdateCarAsync(_db, Org, "RCB1", "VIN9", Start, "x", "t")).StatusCode);
        Assert.Equal(404, (await RearCbOrderManager.UpdateCarAsync(_db, OtherOrg, "RCB1", "VIN1", Start, "x", "t")).StatusCode);

        var d = await DtlAsync("VIN1");
        Assert.Equal(Start.AddDays(1), d.ExpectedEndDate);
        Assert.Null(d.Remark);
        Assert.Null(d.ConfirmBy);
    }

    [Fact]
    public async Task LoadCars_JoinsVinMasterAndActiveRequest_WithinOrg()
    {
        var cars = await RearCbOrderManager.LoadCarsAsync(_db, Org, _orderId);

        Assert.Equal(new[] { "VIN1", "VIN2" }, cars.Select(c => c.VIN));
        var first = cars[0];
        Assert.Equal(("Y", "SP2", "SER1", new DateTime(2026, 9, 20)), (first.TypeCB, first.ActualSpec, first.SerialNo, first.InspectionDate!.Value));
        Assert.Equal(("Sát xi", "Thùng kín 1T5", "Trắng", "Thùng kín"), (first.SpecDesc, first.ActualSpecDesc, first.ColorExtNameVN, first.LoaiThung));
        Assert.Null(cars[1].SerialNo);
        Assert.Null(cars[1].LoaiThung);
    }

    [Fact]
    public async Task Print_UsesFirstCarStorage_AndIsEmptyForUnknownOrder()
    {
        var blocks = await RearCbOrderManager.ComposePrintAsync(_db, Org, "RCB1");

        Assert.NotNull(blocks);
        Assert.Contains(blocks!, b => b.Text == "KHOB - Xưởng B");
        Assert.Contains(blocks!, b => b.Text == "Số 1 đường B");
        var rows = blocks![^1].Rows!;
        Assert.Equal(3, rows.Count);
        Assert.Equal(new[] { "1", "PORTER\nSát xi\nThùng kín 1T5", "Trắng", "VIN1\nENG1", "Thùng kín", "KHOA", "05/09/2026", "" }, rows[1]);
        Assert.Null(await RearCbOrderManager.ComposePrintAsync(_db, OtherOrg, "RCB1"));
    }
}

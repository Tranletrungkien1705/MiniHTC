using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using MiniHTC.Data;
using MiniHTC.Models;
using MiniHTC.Services;
using Xunit;

namespace MiniHTC.Tests;

/// <summary>Điều kiện lập hóa đơn đặc biệt, theo `VAT_HTCInvoiceCreate_Special` (2010.HTC Biz.HTC.WH.cs:117634-117851).</summary>
public sealed class HtcSpecialInvoiceGuardTests : IAsyncLifetime
{
    private static readonly Guid Org = Guid.NewGuid();
    private readonly SqliteConnection _cn = new("DataSource=:memory:");
    private AppDbContext _db = null!;

    public async Task InitializeAsync()
    {
        await _cn.OpenAsync();
        _db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(_cn).Options);
        await _db.Database.EnsureCreatedAsync();
        await _db.Database.ExecuteSqlRawAsync(@"
            CREATE TABLE Fin_VAT_HTCInvoiceDetail (HTCInvoiceCode TEXT, VIN TEXT, HTCStatusDetail TEXT, IsDeviceRow INT NOT NULL DEFAULT 0);
            CREATE TABLE Fin_VAT_TCGInvoiceDetail (TCGInvoiceCode TEXT, VIN TEXT, TCGStatusDetail TEXT);
            INSERT INTO Fin_VAT_TCGInvoiceDetail VALUES ('TCG1', 'VIN1', 'F');");
        var doc = new DocReq { OrgId = Org, DocReqNo = "DN1", DealerCode = "DL01", Status = "A1" };
        _db.AddRange(
            new Dealer { OrgId = Org, DealerCode = "DL01", FlagActive = "1" },
            new Dealer { OrgId = Org, DealerCode = "DL02", FlagActive = "0" },
            // VIN1: xe thường đủ điều kiện. VIN2: xe HR-CKD, không cần hóa đơn TCG nhưng cần số hóa đơn nhà máy.
            new CarVinMaster { OrgId = Org, VIN = "VIN1", CarId = "CAR1", DealerCode = "DL01", ModelCode = "ACCENT", UnitPriceActual = 550_000_000m },
            new CarVinMaster { OrgId = Org, VIN = "VIN2", CarId = "CAR2", DealerCode = "DL01", ModelCode = "HR-CKD", InvoiceNoFactory = "NM01", UnitPriceActual = 400_000_000m },
            new CarVinMaster { OrgId = Org, VIN = "FREE", CarId = "CAR3", VINFreeStatus = "1", DealerCode = "DL01" },
            new CarVinMaster { OrgId = Guid.NewGuid(), VIN = "KHAC", CarId = "CAR4", DealerCode = "DL01" },
            doc);
        await _db.SaveChangesAsync();
        _db.AddRange(
            new DocReqCar { OrgId = Org, DocReqId = doc.Id, Vin = "VIN1", DRDtlStatus = "A1" },
            new DocReqCar { OrgId = Org, DocReqId = doc.Id, Vin = "VIN2", DRDtlStatus = "A2" });
        await _db.SaveChangesAsync();
    }

    public async Task DisposeAsync() { await _db.DisposeAsync(); await _cn.DisposeAsync(); }

    private async Task<(string? Code, Dictionary<string, decimal?> Prices)> CheckAsync(string dealer, params string[] vins)
    {
        await using var tx = await _db.Database.BeginTransactionAsync();
        var (error, prices) = await HtcSpecialInvoiceGuard.CheckAsync(_db, _cn, tx.GetDbTransaction(), Org, dealer, vins);
        return (error?.Code, prices);
    }

    [Fact]
    public async Task Du_dieu_kien_thi_tra_gia_thuc_te_cua_xe()
    {
        var (code, prices) = await CheckAsync("dl01", "vin1", "VIN2");

        Assert.Null(code);
        Assert.Equal(550_000_000m, prices["VIN1"]);
        Assert.Equal(400_000_000m, prices["VIN2"]);
    }

    [Theory]
    [InlineData("DL99", "VIN1", "ErrHTC.CommonAppData_MstDealerNotFound")]
    [InlineData("DL02", "VIN1", "ErrHTC.CommonAppData_MstDealerInvalidFlagActive")]
    [InlineData("DL01", "KHAC", "ErrHTC.CommonAppData_CarVINNotFound")]   // xe của tổ chức khác coi như không có
    [InlineData("DL01", "FREE", "ErrHTC.VAT_HTCInvoiceCreate_Special_VINUnMap")]
    public async Task Chan_dai_ly_va_VIN_sai(string dealer, string vin, string expected)
        => Assert.Equal(expected, (await CheckAsync(dealer, vin)).Code);

    [Theory]
    [InlineData("UPDATE CarVinMasters SET DealerCode = 'DL03' WHERE VIN = 'VIN1'", "VIN1", "ErrHTC.VAT_HTCInvoiceCreate_Special_InvalidDealerCode")]
    [InlineData("INSERT INTO Fin_VAT_HTCInvoiceDetail VALUES ('HD1', 'VIN1', 'P', 0)", "VIN1", "ErrHTC.VAT_HTCInvoiceCreate_Special_ExistHTCInvoice")]
    [InlineData("INSERT INTO Fin_VAT_HTCInvoiceDetail VALUES ('HD1', 'VIN1', 'C', 0)", "VIN1", null)]
    [InlineData("UPDATE Fin_VAT_TCGInvoiceDetail SET TCGStatusDetail = 'P'", "VIN1", "ErrHTC.VAT_HTCInvoiceCreate_Special_TCGInvoiceNotExist")]
    [InlineData("UPDATE CarVinMasters SET InvoiceNoFactory = NULL WHERE VIN = 'VIN2'", "VIN2", "ErrHTC.VAT_HTCnvoiceCreate_Special_InvalidDetail_SpecCKD_InvoiceNoFactoryNotNull")]
    [InlineData("UPDATE DocReqCars SET DRDtlStatus = 'P'", "VIN1", "ErrHTC.VAT_HTCInvoiceCreate_Special_CarDocReqNotExist")]
    public async Task Tung_dieu_kien_cua_xe(string change, string vin, string? expected)
    {
        await _db.Database.ExecuteSqlRawAsync(change);

        Assert.Equal(expected, (await CheckAsync("DL01", vin)).Code);
    }

    [Fact]
    public async Task Nhan_bo_bang_thu_hai_cua_app()
    {
        await _db.Database.ExecuteSqlRawAsync("DELETE FROM Fin_VAT_TCGInvoiceDetail; DELETE FROM DocReqCars;");
        var req = new CarDocRequest { OrgId = Org, RequestNo = "DN2", DealerCode = "DL01", Status = "A2" };
        _db.AddRange(req, new VatTcgInvoiceDetail { OrgId = Org, TCGInvoiceCode = "TCG2", VIN = "VIN1", TCGStatusDetail = "F" });
        await _db.SaveChangesAsync();
        _db.Add(new CarDocRequestCar { OrgId = Org, RequestId = req.Id, CarId = "CAR1", DRDtlStatus = "A2" });
        await _db.SaveChangesAsync();

        Assert.Null((await CheckAsync("DL01", "VIN1")).Code);
    }
}

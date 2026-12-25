using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using MiniHTC.Data;
using MiniHTC.Models;
using MiniHTC.Services;
using Xunit;

namespace MiniHTC.Tests;

/// <summary>Kiểm khi tạo bảo lãnh, theo `PaymentGuaranteeCreate_New20230306` (2010.HTC BizHTC.TCFIntergration.cs:97-1230).</summary>
public sealed class PaymentGuaranteeCreateGuardTests : IAsyncLifetime
{
    private static readonly Guid Org = Guid.NewGuid();
    private readonly SqliteConnection _cn = new("DataSource=:memory:");
    private AppDbContext _db = null!;

    public async Task InitializeAsync()
    {
        await _cn.OpenAsync();
        _db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(_cn).Options);
        await _db.Database.EnsureCreatedAsync();
        // Bộ bảng Fin_* dựng theo tiến trình (một lần) nên ở đây chỉ tạo các cột mà lớp kiểm đọc.
        await SqlAsync("""
            CREATE TABLE Fin_Mst_BankDealer (DealerCode TEXT, BankCode TEXT, FlagActive TEXT, FlagBankGrt TEXT);
            CREATE TABLE Fin_Pmt_GuaranteeDetail (GuaranteeNo TEXT, CarID TEXT, VIN TEXT, GrtDetailStatus TEXT);
            CREATE TABLE Fin_Pmt_Payment (PaymentNo TEXT, PaymentStatus TEXT);
            CREATE TABLE Fin_Pmt_PaymentDetail (PaymentNo TEXT, CarId TEXT, VIN TEXT, Amount REAL);
            CREATE TABLE Fin_DMS40_CT_DealerContract (DlrCtrNo TEXT, DlrCtrStatus TEXT, BankCodeMD TEXT, DCPType TEXT);
            CREATE TABLE Fin_DMS40_CT_DealerContractDetail (DlrCtrNo TEXT, CarID TEXT, DlrCtrStatusDtl TEXT);
            CREATE TABLE Fin_DMS40_DlrCtr_CancelBankMD (CancelBankMDNo TEXT, DlrCtrNo TEXT, CancelBankMDStatus TEXT);
            INSERT INTO Fin_Mst_BankDealer VALUES ('D01', 'TCB', '1', '1'), ('D01', 'VCB', '1', '1'), ('D01', 'MBB', '1', '0');
            INSERT INTO Fin_Pmt_Payment VALUES ('PM1', 'A'), ('PM2', 'C');
            INSERT INTO Fin_Pmt_PaymentDetail VALUES ('PM1', 'C1', 'VIN1', 100000000), ('PM2', 'C1', 'VIN1', 300000000);
            INSERT INTO Fin_DMS40_CT_DealerContract VALUES ('HD1', 'S', 'TCB', 'BL');
            INSERT INTO Fin_DMS40_CT_DealerContractDetail VALUES ('HD1', 'C1', 'S'), ('HD1', 'C2', 'S');
            """);

        var so = new SalesOrder { OrgId = Org, SoCode = "SO1", DealerCode = "D01" };
        _db.Add(so);
        await _db.SaveChangesAsync();
        _db.AddRange(
            Car("C1", "VIN1", 600_000_000m), Car("C2", "VIN2", 700_000_000m), Car("C3", "VIN3", 500_000_000m),
            new CarVinMaster { OrgId = Guid.NewGuid(), CarId = "C9", VIN = "VIN9", DealerCode = "D01", UnitPriceActual = 600_000_000m },
            new SalesOrderLine { OrgId = Org, SalesOrderId = so.Id, ModelCode = "ACCENT", CarId = "C1", ApprovedDate = new(2026, 3, 1) },
            new SalesOrderLine { OrgId = Org, SalesOrderId = so.Id, ModelCode = "ACCENT", CarId = "C2", ApprovedDate = new(2026, 4, 1) },
            Term("T1", new(2026, 1, 1), new(2026, 6, 30)), Term("T2", new(2026, 7, 1), new(2026, 12, 31)),
            // Xe C3 thuộc hợp đồng thường đã duyệt.
            new DealerContract { OrgId = Org, DealerContractNo = "HT3", DealerCode = "D01", Status = "A" },
            new DealerContractDetail { OrgId = Org, DealerContractNo = "HT3", CarId = "C3" });
        await _db.SaveChangesAsync();
    }

    public async Task DisposeAsync() { await _db.DisposeAsync(); await _cn.DisposeAsync(); }

    private static CarVinMaster Car(string id, string vin, decimal price) => new()
    {
        OrgId = Org, CarId = id, VIN = vin, DealerCode = "D01", ModelCode = "ACCENT", UnitPriceActual = price, PaymentStatus = "P", FlagActive = "1"
    };

    private static PaymentTerm Term(string no, DateTime from, DateTime to) =>
        new() { OrgId = Org, PMTermNo = no, ModelCode = "ACCENT", EffectiveDateFrom = from, EffectiveDateTo = to };

    private async Task SqlAsync(string sql)
    {
        await using var cmd = _cn.CreateCommand();
        cmd.CommandText = sql;
        await cmd.ExecuteNonQueryAsync();
    }

    private async Task<string?> CheckAsync(string type, string bank, params GuaranteeCreateCar[] cars)
        => (await PaymentGuaranteeCreateGuard.CheckAsync(_db, _cn, Org, "D01", bank, type, cars)).Error?.Code.Replace("ErrHTC.", "");

    private static GuaranteeCreateCar Line(string id, decimal value, int? days = 0) => new(id, value, days);

    [Fact]
    public async Task Du_dieu_kien_thi_qua_va_lay_gia_xe_tu_danh_muc()
    {
        // C1: đã trả 100tr (PM2 đã hủy không tính) + bảo lãnh 500tr = đúng giá 600tr.
        var (error, prices) = await PaymentGuaranteeCreateGuard.CheckAsync(_db, _cn, Org, "D01", "TCB", "BL",
            [Line("C1", 500_000_000m), Line("VIN2", 700_000_000m, null)]);

        Assert.Null(error);
        Assert.Equal((600_000_000m, 700_000_000m), (prices["C1"], prices["VIN2"]));
        Assert.Null(await CheckAsync("BL", "TCB", Line("C3", 1m)));   // hợp đồng thường đã duyệt
    }

    [Fact]
    public async Task Thanh_toan_cong_bao_lanh_vuot_gia_thi_chan()
    {
        Assert.Equal("PaymentGuaranteeCreate_OverDuty", await CheckAsync("BL", "TCB", Line("C1", 500_000_001m)));
        Assert.Equal("PaymentGuaranteeCreate_OverUnitPriceActual", await CheckAsync("BL", "TCB", Line("C1", 600_000_001m)));
        await SqlAsync("INSERT INTO Fin_Pmt_GuaranteeDetail VALUES ('G0', 'C1', 'VIN1', 'F')");
        Assert.Equal("PaymentGuaranteeCreate_CarIdBelongToAnotherGuarantee", await CheckAsync("BL", "TCB", Line("C1", 1m)));
    }

    [Fact]
    public async Task Xe_ngan_hang_dai_ly_va_ngay_tra_cham()
    {
        Assert.Equal("CommonAppData_CarCarIdNotFound", await CheckAsync("BL", "TCB", Line("C9", 1m)));   // xe của tổ chức khác
        Assert.Equal("Mst_BankDealer_CheckDB_BankDealerNotFound", await CheckAsync("BL", "BIDV", Line("C1", 1m)));
        Assert.Equal("Mst_BankDealer_CheckDB_FlagBankGrtNotMatch", await CheckAsync("BL", "MBB", Line("C1", 1m)));
        Assert.Equal("PaymentGuaranteeCreate_InvalidNumberOfDaysDeferredPayment", await CheckAsync("LCUP", "TCB", Line("C1", 1m, null)));
        Assert.Equal("PaymentGuaranteeCreate_InvalidNumberOfDaysDeferredPayment", await CheckAsync("LCUP", "TCB", Line("C1", 1m, -1)));
    }

    [Fact]
    public async Task Da_co_de_nghi_giay_to_thi_chan_va_da_huy_thi_qua()
    {
        var head = new DocReq { OrgId = Org, DocReqNo = "DR1", DealerCode = "D01", Status = "A2" };
        _db.Add(head);
        await _db.SaveChangesAsync();
        var line = new DocReqCar { OrgId = Org, DocReqId = head.Id, Vin = "VIN1", DRDtlStatus = "A2" };
        _db.Add(line);
        await _db.SaveChangesAsync();
        Assert.Equal("PaymentGuaranteeCreate_ExistCarDocReqFromDealer", await CheckAsync("BL", "TCB", Line("C1", 1m)));

        line.DRDtlStatus = "C";
        await _db.SaveChangesAsync();
        Assert.Null(await CheckAsync("BL", "TCB", Line("C1", 1m)));
    }

    [Fact]
    public async Task Xe_khac_dieu_khoan_thanh_toan_thi_chan()
    {
        (await _db.SalesOrderLines.SingleAsync(l => l.CarId == "C2")).ApprovedDate = new DateTime(2026, 8, 1);   // sang T2
        await _db.SaveChangesAsync();

        Assert.Equal("PaymentGuaranteeCreate_GuaranteeDetailDuplicatePMTerm", await CheckAsync("BL", "TCB", Line("C1", 1m), Line("C2", 1m)));
        Assert.Null(await CheckAsync("BL", "TCB", Line("C1", 1m)));
    }

    [Theory]
    [InlineData("UPDATE Fin_DMS40_CT_DealerContract SET DlrCtrStatus = 'NS'", "BL", "TCB", "DlrCtrStatusInvalid")]
    [InlineData("DELETE FROM Fin_DMS40_CT_DealerContractDetail", "BL", "TCB", "DlrCtrNoInvalid")]
    [InlineData("UPDATE Fin_DMS40_CT_DealerContract SET BankCodeMD = ''", "BL", "TCB", "DlrCtrNoOrBankCodeMDInvalid")]
    [InlineData("INSERT INTO Fin_DMS40_DlrCtr_CancelBankMD VALUES ('BB1', 'HD1', 'F'), ('BB2', 'HD1', 'P')", "BL", "TCB", "CancelBankMDStatusInvalid")]
    [InlineData("INSERT INTO Fin_DMS40_DlrCtr_CancelBankMD VALUES ('BB1', 'HD1', 'P'), ('BB2', 'HD1', 'F')", "BL", "TCB", null)]
    [InlineData("SELECT 1", "BL", "VCB", "BankCodeInvalid")]
    [InlineData("SELECT 1", "LCUP", "TCB", "GuaranteeTypeNotMatchDCPType")]
    public async Task Hop_dong_dai_ly(string change, string type, string bank, string? expected)
    {
        await SqlAsync(change);
        Assert.Equal(expected is null ? null : "PaymentGuaranteeCreate_" + expected, await CheckAsync(type, bank, Line("C1", 1m)));
    }

    [Fact]
    public async Task Hop_dong_thuong_phai_dung_loai_BL()
        => Assert.Equal("PaymentGuaranteeCreate_GuaranteeTypeInvalid", await CheckAsync("LCUP", "TCB", Line("C3", 1m)));

    [Theory]
    [InlineData("LCUP", "TTLC", true)]    // trùng hai ký tự đầu
    [InlineData("LCUP", "LCUP", true)]    // trùng hai ký tự cuối
    [InlineData("LCTC", "LCUP", false)]
    [InlineData("BL", "", true)]
    public void Loai_bao_lanh_khop_phuong_thuc_thanh_toan(string type, string dcp, bool expected)
        => Assert.Equal(expected, PaymentGuaranteeCreateGuard.MatchesDcpType(type, dcp));
}

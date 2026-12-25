using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using MiniHTC.Data;
using MiniHTC.Models;
using MiniHTC.Services;
using Xunit;

namespace MiniHTC.Tests;

/// <summary>Quy tắc lưu đề nghị GD ngân hàng (2010.HTC FrmDeNghiGDNganHang.cs:2716-3566).</summary>
public sealed class BankingTransSaveGuardTests : IAsyncLifetime
{
    private const string Vietin = "VIETINBANK.HN";
    private static readonly Guid Org = Guid.NewGuid();
    private readonly SqliteConnection _cn = new("DataSource=:memory:");
    private AppDbContext _db = null!;

    public async Task InitializeAsync()
    {
        await _cn.OpenAsync();
        _db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(_cn).Options);
        await _db.Database.EnsureCreatedAsync();
        _db.AddRange(
            new PmtPayment { OrgId = Org, PaymentNo = "PM1", DealerCode = "D01", BankLending = Vietin },
            new PmtPayment { OrgId = Org, PaymentNo = "PM2", DealerCode = "D01", BankLending = "VPBANK.HN" },
            new BankAccount { OrgId = Org, AccountNo = "1001", BankCode = "VIETINBANK.CN1", DealerCode = "D01" },
            new BankAccount { OrgId = Guid.NewGuid(), AccountNo = "2002", BankCode = "VIETINBANK.CN2", DealerCode = "D01" },
            new CarSpec { OrgId = Org, SpecCode = "S-CKD", AssemblyStatus = "CKD" },
            new CarSpec { OrgId = Org, SpecCode = "S-CBU", AssemblyStatus = "CBU" },
            new CarVinMaster { OrgId = Org, VIN = "VIN1", CarId = "C1", SpecCode = "S-CKD", FlagActive = "1" },
            new CarVinMaster { OrgId = Org, VIN = "VIN2", CarId = "C2", SpecCode = "S-CKD", FlagActive = "1" },
            new CarVinMaster { OrgId = Org, VIN = "VIN3", CarId = "C3", SpecCode = "S-CBU", FlagActive = "1" });
        await _db.SaveChangesAsync();
    }

    public async Task DisposeAsync()
    {
        await _db.DisposeAsync();
        await _cn.DisposeAsync();
    }

    private async Task<(string? Error, RqBtDetailDto Dto)> PrepareAsync(string json, string bank = Vietin)
    {
        var dto = JsonSerializer.Deserialize<RqBtDetailDto>(json, new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
        var (error, result) = await BankingTransSaveGuard.PrepareDetailAsync(_db, Org, bank, "D01", dto);
        return (error?.Message, result);
    }

    private static string Pmt(string paymentNo = "PM1", string account = "1001") =>
        $$"""
        {"pmt":{"paymentNo":"{{paymentNo}}","disbursementRequestDate":"2026-12-01","firstInterestPmtDate":"2026-12-25","creditContractNo":"HD1",
          "creditContractDate":"2026-01-05","purpose":"Mua xe","representative":"Nguoi A","flagAuthority":"0","paymentAccount":"{{account}}",
          "loanLimit":1000000000,"amountDisbursed":0},"pmtDtls":[{"carId":"C1"},{"carId":"C3"}]}
        """;

    [Fact]
    public async Task Vietinbank_du_truong_thi_qua_va_lay_ngan_hang_cua_tai_khoan()
    {
        var (error, dto) = await PrepareAsync(Pmt());   // hai xe CKD + CBU vẫn qua: nguồn đã bỏ kiểm lắp ráp ở nhánh giải ngân

        Assert.Null(error);
        Assert.Equal(("GNTT", "1001", "VIETINBANK.CN1", "0", 1000000000m),
            (dto.Pmt!.BkTransType, dto.Pmt.PaymentAccount, dto.Pmt.PaymentBankCode, dto.Pmt.FlagAuthority, dto.Pmt.LoanLimit!.Value));
    }

    [Fact]
    public async Task Giai_ngan_bi_chan_theo_dung_dieu_kien_nguon()
    {
        Assert.Contains("không phải ngân hàng của đề nghị", (await PrepareAsync(Pmt("PM2"))).Error);
        Assert.Contains("tài khoản thanh toán không hợp lệ", (await PrepareAsync(Pmt(account: "2002"))).Error);   // tài khoản của tổ chức khác
        Assert.Contains("Thông tin ủy quyền", (await PrepareAsync(Pmt().Replace("\"flagAuthority\":\"0\"", "\"flagAuthority\":\"1\""))).Error);
        Assert.Contains("Mục đích sử dụng", (await PrepareAsync(Pmt().Replace("Mua xe", " "))).Error);
        Assert.Contains("Số tiền cam kết cho vay", (await PrepareAsync(Pmt().Replace("\"loanLimit\":1000000000,", ""))).Error);
        Assert.Contains("Ngày đề nghị giải ngân", (await PrepareAsync("""{"pmt":{"paymentNo":"PM1"}}""")).Error);
    }

    [Fact]
    public async Task Ngan_hang_khac_Vietinbank_chi_can_ngay_de_nghi()
    {
        var (error, dto) = await PrepareAsync("""{"pmt":{"paymentNo":"PM2","disbursementRequestDate":"2026-12-01","purpose":"Mua xe","loanLimit":5}}""", "VPBANK.HN");

        Assert.Null(error);
        Assert.Null(dto.Pmt!.LoanLimit);
        Assert.Equal("Mua xe", dto.Pmt.Purpose);
    }

    [Fact]
    public async Task Khong_chon_dong_thoi_hai_nhanh_loai_tru()
    {
        Assert.Equal("Chỉ được chọn Giải ngân thanh toán hoặc Giải ngân trả nợ LC!", (await PrepareAsync("""{"pmt":{},"pmtLC":{}}""")).Error);
        Assert.Equal("Chỉ được chọn Phát hành BL hoặc Phát hành LC!", (await PrepareAsync("""{"grt":{},"grtLC":{}}""")).Error);
        Assert.Equal("Không có dữ liệu!", (await PrepareAsync("{}")).Error);
    }

    [Fact]
    public async Task Bao_lanh_doi_xe_cung_trang_thai_lap_rap()
    {
        const string head = "\"grt\":{\"disbursementRequestDate\":\"2026-12-01\"}";
        Assert.Null((await PrepareAsync($$"""{{{head}},"grtDtls":[{"carId":"C1"},{"carId":"C2"}]}""")).Error);
        Assert.Contains("không cùng loại xe", (await PrepareAsync($$"""{{{head}},"grtDtls":[{"carId":"C1"},{"carId":"C3"}]}""")).Error);
        Assert.Contains("Xe 'C9' không tồn tại", (await PrepareAsync($$"""{{{head}},"grtDtls":[{"carId":"C9"}]}""")).Error);
        Assert.Equal("Chưa chọn xe BL/LC!", (await PrepareAsync($$"""{{{head}}}""")).Error);
        Assert.Contains("Các xe trong đề nghị", (await PrepareAsync(
            $$"""{{{head}},"grtDtls":[{"carId":"C1"}],"ctrs":[{"assemblyStatus":"CKD"},{"assemblyStatus":"CBU"}]}""")).Error);
    }

    [Theory]
    [InlineData("UPLCBGUT", "PM1", 300)]
    [InlineData("UPLC", null, 0)]
    public async Task LC_chi_giu_ve_ung_truoc_khi_la_UPLCBGUT(string type, string? paymentNo, int amountLcut)
    {
        var (error, dto) = await PrepareAsync(
            $$"""{"grtLC":{"grtLCType":"{{type}}","totalAmount":1000,"paymentNo":"PM1","amountLCUT":300,"amountLCUP":700},"grtLCDtls":[{"carId":"C1"}]}""");

        Assert.Null(error);
        Assert.Equal((paymentNo, (decimal)amountLcut, 700m, "2700919392"),
            (dto.GrtLC!.PaymentNo, dto.GrtLC.AmountLCUT, dto.GrtLC.AmountLCUP, dto.GrtLC.BizResNumber));
    }

    [Fact]
    public async Task Hinh_thuc_dam_bao_bat_co_thi_phai_co_tien_tat_co_thi_ve_0()
    {
        Assert.Equal("Số tiền ký quỹ bổ sung HTĐB không được để trống!", (await PrepareAsync("""{"wrt":{"additionalMarginFlag":"1"}}""")).Error);
        Assert.Equal("Chưa chọn xe HTĐB!", (await PrepareAsync("""{"wrt":{"assetGrtFlag":"1"}}""")).Error);

        var (error, dto) = await PrepareAsync("""{"wrt":{"creditAmountFlag":"1","creditAmount":50,"otherFlag":"0","otherAmount":99},"wrtDtls":[{"carId":"C1"}]}""");
        Assert.Null(error);
        Assert.Equal((50m, 0m), (dto.Wrt!.CreditAmount!.Value, dto.Wrt.OtherAmount!.Value));
        Assert.Null(dto.WrtDtls);
    }

    [Fact]
    public async Task Tra_no_LC_bat_buoc_so_LC_ky_han_va_lai_suat()
    {
        const string rows = "\"pmtLCDtls\":[{\"bankGuaranteeNo\":\"LC1\",\"amountDisbursement\":500}]";
        Assert.Equal("Số LC trống!", (await PrepareAsync("""{"pmtLC":{"loanPeriod":6}}""")).Error);
        Assert.Equal("Kỳ hạn vay (tháng) trống!", (await PrepareAsync($$"""{"pmtLC":{},{{rows}}}""")).Error);
        Assert.Equal("Lãi suất (%/năm) trống!", (await PrepareAsync($$"""{"pmtLC":{"loanPeriod":6,"loanPeriodDate":"2027-06-01"},{{rows}}}""")).Error);
        Assert.Null((await PrepareAsync($$"""{"pmtLC":{"loanPeriod":6,"loanPeriodDate":"2027-06-01","interestRate":7.5},{{rows}}}""")).Error);
    }
}

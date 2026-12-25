using System.Security.Cryptography;
using System.Security.Cryptography.Pkcs;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using MiniHTC.Data;
using MiniHTC.Models;
using MiniHTC.Modules.Sales;
using Xunit;

namespace MiniHTC.Tests;

/// <summary>HTC in PLHĐ và ký số hợp đồng đại lý (2010.HTC FrmMngDMS40_CT_DealerContractHtc.cs:1094, 2048, 4730).</summary>
public sealed class DealerContractSignerTests : IAsyncLifetime
{
    private const string Subject = "HTC KY THU";
    private static readonly Guid Org = TenantContext.DefaultOrgId;
    private static readonly DateTime Now = DateTime.Now;
    private readonly SqliteConnection _cn = new("DataSource=:memory:");
    private AppDbContext _db = null!;

    public async Task InitializeAsync()
    {
        await _cn.OpenAsync();
        _db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(_cn).Options);
        await _db.Database.EnsureCreatedAsync();
    }

    public async Task DisposeAsync() { await _db.DisposeAsync(); await _cn.DisposeAsync(); }

    private static DmsDealerContract Contract(string adjust, string? filePath = null) => new()
    {
        OrgId = Org, DlrCtrNo = "D01/PLHD/01", DealerCode = "D01", FlagDlrCtrAdjust = adjust, DCPType = "CKD.BL", DepositPercent = 20, GuaranteeDays = 45,
        ContractDate = new DateTime(2026, 3, 9), HTCSignStatus = "A1", DlrSignStatus = adjust == "1" ? "P" : "A", FilePath = filePath, LogLUDateTime = Now.AddHours(-1),
    };

    private async Task SeedAppendixDataAsync()
    {
        _db.AddRange(
            new PrincipleContract { OrgId = Org, DealerCode = "D01", PrincipleContractNo = "HDNT-01", PrincipleContractDate = new DateTime(2026, 1, 10), BankInfo = "111 tại NH A\n- 222 tại NH B" },
            new CarSpec { OrgId = Org, SpecCode = "S1", SpecDesc = "Accent", NumberOfSeats = 5 },
            new CarVinMaster { OrgId = Org, VIN = "V1", CarId = "C1", SpecCode = "S1", SOCode = "SO1" },
            new DmsDealerContractDtl { OrgId = Org, DlrCtrNo = "D01/PLHD/01", CarId = "C1", OriginNo = "Việt Nam", ProductionYear = 2026, UnitPrice = 500_000_000 });
        await _db.SaveChangesAsync();
    }

    private async Task RegisterCaAsync(Guid org, string flagActive = "1")
    {
        _db.DealerCAs.Add(new DealerCA { OrgId = org, DealerCode = "HTC", CaSubject = Subject, CaIssuer = Subject, FlagActive = flagActive });
        await _db.SaveChangesAsync();
    }

    /// <summary>Ký nối thêm vào cuối tệp như phần mềm ký PDF.</summary>
    private static string Sign(byte[] original, int validToDays = 30)
    {
        using var rsa = RSA.Create(2048);
        using var cert = new CertificateRequest("CN=" + Subject, rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1)
            .CreateSelfSigned(Now.AddDays(-60), Now.AddDays(validToDays));
        const int hexLen = 8000;
        const string tail = ">>endobj\n%%EOF\n";
        string Head(int b, int c) => $"\n9 0 obj<</Type/Sig/ByteRange[0 {b:D9} {c:D9} {tail.Length:D9}]/Contents";
        var gap = original.Length + Head(0, 0).Length;
        byte[] head = [.. original, .. Encoding.Latin1.GetBytes(Head(gap, gap + hexLen + 2))];
        var end = Encoding.Latin1.GetBytes(tail);
        var cms = new SignedCms(new ContentInfo([.. head, .. end]), detached: true);
        cms.ComputeSignature(new CmsSigner(cert) { IncludeOption = X509IncludeOption.EndCertOnly });
        var hex = Encoding.Latin1.GetBytes("<" + Convert.ToHexString(cms.Encode()).PadRight(hexLen, '0') + ">");
        return Convert.ToBase64String(head.Concat(hex).Concat(end).ToArray());
    }

    [Fact]
    public void Phu_luc_gop_xe_va_tinh_tong_tien_nhu_nguon()
    {
        var approved = new DateTime(2026, 3, 1);
        var cars = new[]
        {
            new Dms40CtrCar("S1", "Accent", 5, "Việt Nam", 2026, "SO1", approved, 500_000_000),
            new Dms40CtrCar("S1", "Accent", 5, "Việt Nam", 2026, "SO2", approved, 500_000_000),
            new Dms40CtrCar("S2", "Santa Fe", 7, "Việt Nam", 2026, "SO1", approved, 1_250_000_000),
        };

        var blocks = DealerContractAppendixPdf.Compose(Contract("0"), cars, new PrincipleContract { PrincipleContractNo = "HDNT-01" }, null, null);

        // 2 x 500.000.000 + 1 x 1.250.000.000 = 2.250.000.000
        var rows = blocks.Single(b => b.Rows?[0].Length == 5).Rows!;
        Assert.Equal(4, rows.Count);
        Assert.Contains("xác nhận số: SO1; SO2", rows[1][1]);
        Assert.Equal(new[] { "2", "500,000,000", "1,000,000,000" }, rows[1][2..]);
        Assert.Equal(new[] { "", "Tổng cộng: Hai tỷ, hai trăm năm mươi triệu đồng", "3", "", "2,250,000,000" }, rows[3]);
        Assert.Equal(3, blocks.Single(b => b.Rows?[0].Length == 3).Rows!.Count); // tiêu đề + SO1 + SO2
    }

    [Theory]
    [InlineData("CBU.BL", "tối thiểu 30%", "Bảo lãnh thanh toán của Ngân hàng")]
    [InlineData("TCG.BL", "tối thiểu 15%", "Tập đoàn Thành Công")]
    [InlineData("CBU.LC", "tối thiểu 30%", "phát hành LC nội địa")]
    [InlineData("CKD.BL", "tối thiểu 20%", "Thời hạn thanh toán của LC trả chậm")]
    [InlineData("CKD.LC", "tối thiểu 20%", "Thời hạn thanh toán của LC nội bộ trả chậm")]
    [InlineData("100", "tối thiểu 20%", "trong vòng 45 ngày")]
    public void Dieu_khoan_thanh_toan_theo_sau_loai_DCPType(string dcpType, string deposit, string distinctive)
    {
        var text = string.Join("\n", DealerContractAppendix.PaymentTerms(dcpType, "20", "45").Select(x => x.Bold + x.Text));

        Assert.Contains(deposit, text);
        Assert.Contains(distinctive, text);
    }

    [Fact]
    public async Task Hop_dong_dieu_chinh_sinh_tep_roi_nhan_tep_HTC_da_ky()
    {
        await SeedAppendixDataAsync();
        await RegisterCaAsync(Org);
        var c = Contract("1");

        var (file, error) = await DealerContractSigner.PrepareAsync(_db, Org, c, "htc01");
        Assert.Null(error);
        await _db.SaveChangesAsync();
        Assert.Equal("%PDF-", Encoding.ASCII.GetString(file!.Content!, 0, 5));

        var (signed, signError) = await DealerContractSigner.AcceptAsync(_db, Org, c, Sign(file.Content!), Now, "htc01");
        Assert.Null(signError);
        Assert.Equal("/UploadedFiles/Contracts/HTC/D01_PLHD_01.pdf", signed!.FilePath);

        c.LogLUDateTime = DateTime.Now.AddMinutes(1); // hợp đồng bị sửa sau khi sinh tệp
        Assert.Contains("sinh lại tệp", (await DealerContractSigner.AcceptAsync(_db, Org, c, Sign(file.Content!), Now, "htc01")).Error);
    }

    [Fact]
    public async Task Hop_dong_thuong_chi_nhan_chu_ky_noi_tren_tep_dai_ly_da_ky()
    {
        await RegisterCaAsync(Org);
        var dealerFile = Encoding.ASCII.GetBytes("%PDF-1.4\nđại lý đã ký\n");
        _db.UploadedFiles.Add(new UploadedFile { OrgId = Org, FileName = "a.pdf", FilePath = "/UploadedFiles/Contracts/D01/a.pdf", Content = dealerFile });
        await _db.SaveChangesAsync();
        var c = Contract("0", "/UploadedFiles/Contracts/D01/a.pdf");

        Assert.Null((await DealerContractSigner.AcceptAsync(_db, Org, c, Sign(dealerFile), Now, "htc01")).Error);
        Assert.Contains("không khớp", (await DealerContractSigner.AcceptAsync(_db, Org, c, Sign("%PDF-1.4\ntệp khác hoàn toàn\n"u8.ToArray()), Now, "htc01")).Error);
        Assert.NotNull((await DealerContractSigner.AcceptAsync(_db, Org, c, Convert.ToBase64String(dealerFile.Concat(dealerFile).ToArray()), Now, "htc01")).Error);
        Assert.NotNull((await DealerContractSigner.AcceptAsync(_db, Org, c, null, Now, "htc01")).Error);
        Assert.Equal("Đại lý chưa ký hợp đồng!", (await DealerContractSigner.PrepareAsync(_db, Org, Contract("0"), "htc01")).Error);
    }

    [Theory]
    [InlineData(null, 30, "Đại lý HTC chưa có danh sách chữ ký điện tử!")]
    [InlineData("0", 30, "Chữ ký chưa được đăng ký. Vui lòng kiểm tra lại!")]
    [InlineData("1", -2, "Chữ ký đã hết hạn!")]
    public async Task Chung_thu_khong_hop_le_thi_chan(string? flagActive, int validToDays, string expected)
    {
        if (flagActive is null) await RegisterCaAsync(Guid.NewGuid()); // chỉ tổ chức khác đăng ký
        else await RegisterCaAsync(Org, flagActive);
        var dealerFile = "%PDF-1.4\n"u8.ToArray();
        _db.UploadedFiles.Add(new UploadedFile { OrgId = Org, FileName = "a.pdf", FilePath = "/a.pdf", Content = dealerFile });
        await _db.SaveChangesAsync();

        var (file, error) = await DealerContractSigner.AcceptAsync(_db, Org, Contract("0", "/a.pdf"), Sign(dealerFile, validToDays), Now, "htc01");

        Assert.Null(file);
        Assert.Equal(expected, error);
    }
}

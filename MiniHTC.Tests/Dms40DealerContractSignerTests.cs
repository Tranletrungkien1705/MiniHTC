using System.Net.Mail;
using System.Security.Cryptography;
using System.Security.Cryptography.Pkcs;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using MiniHTC.Data;
using MiniHTC.Models;
using MiniHTC.Modules.Sales;
using Xunit;

namespace MiniHTC.Tests;

/// <summary>Đại lý ký số hợp đồng DMS40, gửi thư khi ký HĐ điều chỉnh và nội dung PLHĐ (2010.HTC FrmMngDMS40_CT_DealerContractDealer.cs).</summary>
public sealed class Dms40DealerContractSignerTests : IAsyncLifetime
{
    private const string Subject = "DAI LY THU";
    private const string HtcPath = "/UploadedFiles/Contracts/HTC/D01_PLHD_01.1.pdf";
    private static readonly Guid Org = TenantContext.DefaultOrgId;
    private static readonly DateTime Now = DateTime.Now;
    private static readonly byte[] Original = "%PDF-1.4\nban goc\n%%EOF\n"u8.ToArray();
    private readonly SqliteConnection _cn = new("DataSource=:memory:");
    private AppDbContext _db = null!;

    public async Task InitializeAsync()
    {
        await _cn.OpenAsync();
        _db = NewDb();
        await _db.Database.EnsureCreatedAsync();
    }

    public async Task DisposeAsync() { await _db.DisposeAsync(); await _cn.DisposeAsync(); }

    private AppDbContext NewDb() => new(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(_cn).Options);

    private static IConfiguration Config(params (string Key, string Value)[] values) =>
        new ConfigurationBuilder().AddInMemoryCollection(values.ToDictionary(v => v.Key, v => (string?)v.Value)).Build();

    private static readonly IConfiguration MailConfig = Config(("MAIL_FROM", "gui@example.test"), ("MAIL_CC_TAICHINH", "tc@example.test"));

    /// <summary>Ký nối thêm vào cuối tệp như phần mềm ký PDF.</summary>
    private static string Sign(byte[] original)
    {
        using var rsa = RSA.Create(2048);
        using var cert = new CertificateRequest("CN=" + Subject, rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1)
            .CreateSelfSigned(Now.AddDays(-60), Now.AddDays(30));
        const int hexLen = 8000;
        const string tail = ">>endobj\n%%EOF\n";
        string Head(int b, int c) => $"\n9 0 obj<</Type/Sig/ByteRange[0 {b:D9} {c:D9} {tail.Length:D9}]/Contents";
        var gap = original.Length + Head(0, 0).Length;
        var head = original.Concat(Encoding.Latin1.GetBytes(Head(gap, gap + hexLen + 2))).ToArray();
        var end = Encoding.Latin1.GetBytes(tail);
        var cms = new SignedCms(new ContentInfo(head.Concat(end).ToArray()), detached: true);
        cms.ComputeSignature(new CmsSigner(cert) { IncludeOption = X509IncludeOption.EndCertOnly });
        var hex = Encoding.Latin1.GetBytes("<" + Convert.ToHexString(cms.Encode()).PadRight(hexLen, '0') + ">");
        return Convert.ToBase64String(head.Concat(hex).Concat(end).ToArray());
    }

    private async Task<DmsDealerContract> SeedAsync(bool adjust, string? parentBank = null)
    {
        var no = adjust ? "D01/PLHD/01.1" : "D01/PLHD/01";
        var c = new DmsDealerContract
        {
            OrgId = Org, DlrCtrNo = no, DealerCode = "D01", FlagDlrCtrAdjust = adjust ? "1" : "0", HTCSignStatus = adjust ? "A2" : "P",
            DlrCtrNoParent = adjust ? "D01/PLHD/01" : null, BankCodeMD = adjust ? "BIDV.HN" : null, FilePath = adjust ? HtcPath : null,
            ContractDate = new DateTime(2026, 3, 9), LogLUDateTime = Now.AddHours(-2),
        };
        _db.AddRange(c,
            new DmsDealerContractDtl { OrgId = Org, DlrCtrNo = no, CarId = "C1" },
            new DealerCA { OrgId = Org, DealerCode = "D01", CaSubject = Subject, CaIssuer = Subject },
            new CarVinMaster { OrgId = Org, VIN = "V1", CarId = "C1", DlrCtrNo = "D01/PLHD/01" },
            new Dealer { OrgId = Org, DealerCode = "D01", DealerName = "Đại lý Thử", CompanyName = "Công ty Thử", SalesManagerEmail = "kd@example.test" },
            new MstBank { OrgId = Org, BankCode = "BIDV", BankName = "BIDV", PICEmail = "hoiso@example.test" },
            new MstBank { OrgId = Org, BankCode = "BIDV.HN", BankName = "BIDV Hà Nội", BankCodeParent = "BIDV", PICEmail = "a@example.test, b@example.test" },
            new UploadedFile
            {
                OrgId = Org, FileName = "x.pdf", Content = Original, CreatedAt = Now.AddHours(-1),
                FilePath = adjust ? HtcPath : "/UploadedFiles/Contracts_Temp/D01/D01_PLHD_01.pdf",
            });
        if (adjust)
            _db.AddRange(
                new DmsDealerContract { OrgId = Org, DlrCtrNo = "D01/PLHD/01", DealerCode = "D01", DlrSignStatus = "A", HTCSignStatus = "A2", DlrCtrStatus = "S", BankCodeMD = parentBank, ContractDate = new DateTime(2026, 2, 1) },
                new DmsDealerContractDtl { OrgId = Org, DlrCtrNo = "D01/PLHD/01", CarId = "C1", DlrCtrStatusDtl = "S" });
        await _db.SaveChangesAsync();
        return c;
    }

    private Task AddTemplateAsync()
    {
        _db.EmailTemplates.Add(new EmailTemplate
        {
            OrgId = Org, TempIDEmail = Dms40DealerContractSigner.MailCode, TempSubject = "@strBankName - @strDlrCtrNo",
            TempBody = "@strDlrCtrNoParent (@strDlrCtrNoParent_ContractDate) -> @strDlrCtrNo (@strContractDate) @strDealerName",
        });
        return _db.SaveChangesAsync();
    }

    private async Task AssertStillPendingAsync(string no)
    {
        await using var db = NewDb();
        var c = await db.DmsDealerContracts.SingleAsync(x => x.DlrCtrNo == no);
        Assert.Equal(("P", "NS"), (c.DlrSignStatus, c.DlrCtrStatus));
        Assert.Empty(await db.EmailBatches.ToListAsync());
        Assert.Equal(Original, (await db.UploadedFiles.SingleAsync()).Content);
    }

    [Fact]
    public async Task Hop_dong_thuong_ky_dung_thi_luu_tep_va_cho_HTC_duyet()
    {
        var c = await SeedAsync(adjust: false);
        var signed = Sign(Original);

        var r = await Dms40DealerContractSigner.SignAsync(_db, Org, "dl01", c, signed, " ok ", Config(), Now);

        Assert.Null(r.Error);
        await using var db = NewDb();
        var saved = await db.DmsDealerContracts.SingleAsync();
        Assert.Equal(("A", "P", "NS", "ok", "dl01"), (saved.DlrSignStatus, saved.HTCSignStatus, saved.DlrCtrStatus, saved.Remark, saved.DlrApprBy));
        Assert.Equal($"/UploadedFiles/Contracts/D01/{Now:yyyy-MM-dd}/D01_PLHD_01.pdf", saved.FilePath);
        Assert.Equal(Convert.FromBase64String(signed), (await db.UploadedFiles.SingleAsync(f => f.FilePath == saved.FilePath)).Content);
        Assert.Equal("A", (await db.DmsDealerContractDtls.SingleAsync()).DlrCtrStatusDtl);
    }

    [Fact]
    public async Task Hop_dong_dieu_chinh_dong_ban_goc_chuyen_xe_va_gui_thu_ngan_hang()
    {
        var c = await SeedAsync(adjust: true, parentBank: "BIDV.HN");
        await AddTemplateAsync();
        (string Subject, string Body, string To, string Cc, int Files)? sent = null;

        var r = await Dms40DealerContractSigner.SignAsync(_db, Org, "dl01", c, Sign(Original), null, MailConfig, Now, (m, _) =>
        {
            sent = (m.Subject, m.Body, string.Join(",", m.To.Select(a => a.Address)), string.Join(",", m.CC.Select(a => a.Address)), m.Attachments.Count);
            return Task.CompletedTask;
        });

        Assert.Null(r.Error);
        Assert.True(r.MailSent);
        Assert.Equal(("BIDV Hà Nội - D01/PLHD/01.1", "D01/PLHD/01 (2026-02-01) -> D01/PLHD/01.1 (2026-03-09) Đại lý Thử",
            "a@example.test,b@example.test,hoiso@example.test", "kd@example.test,tc@example.test", 1), sent.GetValueOrDefault());
        await using var db = NewDb();
        var child = await db.DmsDealerContracts.SingleAsync(x => x.DlrCtrNo == "D01/PLHD/01.1");
        Assert.Equal(("A", "S", HtcPath), (child.DlrSignStatus, child.DlrCtrStatus, child.FilePath));
        Assert.Equal("AJ", (await db.DmsDealerContracts.SingleAsync(x => x.DlrCtrNo == "D01/PLHD/01")).DlrCtrStatus);
        Assert.Equal("A", (await db.DmsDealerContractDtls.SingleAsync(x => x.DlrCtrNo == "D01/PLHD/01.1")).DlrCtrStatusDtl);
        Assert.Equal("AJ", (await db.DmsDealerContractDtls.SingleAsync(x => x.DlrCtrNo == "D01/PLHD/01")).DlrCtrStatusDtl);
        Assert.Equal("D01/PLHD/01.1", (await db.CarVinMasters.SingleAsync()).DlrCtrNo);
        Assert.Equal("A", (await db.EmailBatches.SingleAsync()).BatchStatus);
        Assert.Equal(3, await db.EmailSends.CountAsync());
        Assert.True((await db.UploadedFiles.SingleAsync()).SizeBytes > Original.Length); // ghi đè tệp HTC đã ký
    }

    [Fact]
    public async Task Hop_dong_goc_chua_chon_ngan_hang_thi_ky_khong_gui_thu()
    {
        var c = await SeedAsync(adjust: true);
        var r = await Dms40DealerContractSigner.SignAsync(_db, Org, "dl01", c, Sign(Original), null, Config(), Now);
        Assert.Null(r.Error);
        Assert.False(r.MailSent);
        Assert.Empty(await _db.EmailBatches.ToListAsync());
    }

    [Fact]
    public async Task Thieu_cau_hinh_thu_hoac_gui_hong_thi_hop_dong_van_cho_ky()
    {
        var c = await SeedAsync(adjust: true, parentBank: "BIDV.HN");
        await AddTemplateAsync();

        var noConfig = await Dms40DealerContractSigner.SignAsync(_db, Org, "dl01", c, Sign(Original), null, Config(), Now);
        Assert.Equal(503, noConfig.Status);
        await AssertStillPendingAsync(c.DlrCtrNo);

        var failed = await Dms40DealerContractSigner.SignAsync(_db, Org, "dl01", c, Sign(Original), null, MailConfig, Now,
            (_, _) => throw new SmtpException("hỏng"));
        Assert.Equal(502, failed.Status);
        await AssertStillPendingAsync(c.DlrCtrNo);
    }

    [Fact]
    public async Task Tep_hoac_chung_thu_khong_dat_thi_chan()
    {
        var c = await SeedAsync(adjust: false);
        async Task<string?> Try(string? file) => (await Dms40DealerContractSigner.SignAsync(_db, Org, "dl01", c, file, null, Config(), Now)).Error;

        Assert.StartsWith("Chưa có tệp hợp đồng đã ký số", await Try(null));
        Assert.Contains("không khớp", await Try(Sign("%PDF-1.4\nmot tep khac han ban goc\n"u8.ToArray())));
        Assert.Equal("Tệp PDF chưa được ký số.", await Try(Convert.ToBase64String(Original.Concat(Original).ToArray())));

        var ca = await _db.DealerCAs.SingleAsync();
        ca.FlagActive = "0";
        await _db.SaveChangesAsync();
        Assert.Equal("Chữ ký chưa được đăng ký. Vui lòng kiểm tra lại!", await Try(Sign(Original)));
        ca.DealerCode = "D02";
        await _db.SaveChangesAsync();
        Assert.Equal("Đại lý D01 chưa có danh sách chữ ký điện tử!", await Try(Sign(Original)));

        c.HTCSignStatus = "A1";
        Assert.StartsWith("HĐ thường: bên B ký khi", await Try(Sign(Original)));
        await AssertStillPendingAsync(c.DlrCtrNo);
    }

    [Fact]
    public void Phu_luc_gom_xe_cong_tien_va_chan_phuong_thuc_la()
    {
        var approved = new DateTime(2026, 3, 1);
        var cars = new[]
        {
            new Dms40CtrCar("S1", "Accent", 5, "Việt Nam", 2026, "SO1", approved, 500_000_000),
            new Dms40CtrCar("S2", "Santa Fe", 7, "Việt Nam", 2026, "SO1", approved, 1_250_000_000),
            new Dms40CtrCar("S1", "Accent", 5, "Việt Nam", 2026, "SO2", approved, 500_000_000),
        };
        var principle = new PrincipleContract { PrincipleContractNo = "HDNT-01", PrincipleContractDate = new DateTime(2026, 1, 10) };
        var c = new DmsDealerContract { DlrCtrNo = "D01/PLHD/01", DCPType = "CKD.BL", DepositPercent = 20, GuaranteeDays = 45 };

        var (blocks, error) = Dms40DealerContractPdf.Compose(c, cars, principle, null, null);

        Assert.Null(error);
        // 2 x 500.000.000 + 1 x 1.250.000.000 = 2.250.000.000
        var rows = blocks!.Single(b => b.Rows?[0].Length == 5).Rows!;
        Assert.Equal(new[] { "2", "500,000,000", "1,000,000,000" }, rows[1][2..]);
        Assert.Contains("xác nhận số: SO1; SO2", rows[1][1]);
        Assert.Equal(new[] { "", "Tổng cộng: Hai tỷ, hai trăm năm mươi triệu đồng", "3", "", "2,250,000,000" }, rows[^1]);
        Assert.Contains(blocks!, b => b.Text.Contains("tối thiểu 20%"));

        c.DCPType = "XYZ";
        var invalid = Dms40DealerContractPdf.Compose(c, cars, principle, null, null);
        Assert.Null(invalid.Blocks);
        Assert.Equal("Phương thức thanh toán XYZ không hợp lệ!", invalid.Error);
    }

    [Theory]
    [InlineData(0, "Không đồng")]
    [InlineData(1_500_000_000, "Một tỷ, năm trăm triệu đồng")]
    [InlineData(21_105_015, "Hai mươi mốt triệu, một trăm lẻ năm ngàn, mười lăm đồng")]
    public void Doc_so_tien_bang_chu(long amount, string expected) => Assert.Equal(expected, Dms40DealerContractPdf.SpeakMoney(amount, "đồng"));
}

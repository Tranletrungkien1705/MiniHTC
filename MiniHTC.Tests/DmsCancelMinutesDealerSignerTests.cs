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

/// <summary>Đại lý ký số biên bản hủy HĐ (FrmMngDMS40_DlrCtr_CancelMinutesDealer.cs:354-617).</summary>
public sealed class DmsCancelMinutesDealerSignerTests : IAsyncLifetime
{
    private const string Subject = "DAI LY THU";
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

    /// <summary>PDF tối thiểu có chữ ký; <paramref name="detached"/> = false là đúng khuôn adbe.pkcs7.sha1 của nguồn.</summary>
    private static byte[] SignedPdf(bool detached)
    {
        using var rsa = RSA.Create(2048);
        using var cert = new CertificateRequest("CN=" + Subject, rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1)
            .CreateSelfSigned(Now.AddDays(-2), Now.AddDays(30));
        const int hexLen = 8000;
        const string tail = ">>endobj\n%%EOF\n";
        string Head(int b, int c) => $"%PDF-1.4\n1 0 obj<</Type/Sig/ByteRange[0 {b:D10} {c:D10} {tail.Length:D10}]/Contents";
        var gap = Head(0, 0).Length;
        var head = Head(gap, gap + hexLen + 2);
        var signed = Encoding.Latin1.GetBytes(head + tail);
        var cms = new SignedCms(new ContentInfo(detached ? signed : SHA1.HashData(signed)), detached);
        cms.ComputeSignature(new CmsSigner(cert) { IncludeOption = X509IncludeOption.EndCertOnly });
        return Encoding.Latin1.GetBytes(head + "<" + Convert.ToHexString(cms.Encode()).PadRight(hexLen, '0') + ">" + tail);
    }

    private static DmsCancelMinutes Minutes() => new() { OrgId = Org, CancelMinutesNo = "D01/HD/01.1", DlrCtrNo = "D01/HD/01", DealerCode = "D01", Remark = "Cũ" };

    private async Task RegisterCaAsync(Guid org, string flagActive = "1")
    {
        _db.DealerCAs.Add(new DealerCA { OrgId = org, DealerCode = "D01", CaSubject = Subject, CaIssuer = Subject, FlagActive = flagActive });
        await _db.SaveChangesAsync();
    }

    private Task<string?> SignAsync(DmsCancelMinutes m, byte[] pdf) =>
        DmsCancelMinutesDealerSigner.SignAsync(_db, Org, m, new(Convert.ToBase64String(pdf)), "dl01", Now);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SignedByRegisteredCa_StoresFileAndApproves(bool detached)
    {
        await RegisterCaAsync(Org);
        var m = Minutes();
        _db.DmsCancelMinutesSet.Add(m);
        var pdf = SignedPdf(detached);

        Assert.Null(await SignAsync(m, pdf));
        await _db.SaveChangesAsync();

        Assert.Equal(("A", "P", "NS", "Cũ"), (m.DlrSignCcMnStatus, m.HTCSignCcMnStatus, m.CancelMinutesStatus, m.Remark));
        Assert.Equal($"/UploadedFiles/CancelContracts/D01/{Now:yyyy-MM-dd}/D01_HD_01.1.pdf", m.FilePath);
        var file = await _db.UploadedFiles.SingleAsync();
        Assert.Equal((Org, m.FilePath), (file.OrgId, file.FilePath));
        Assert.Equal(pdf, file.Content);
    }

    [Fact]
    public async Task Blocked_KeepsMinutesPending()
    {
        var m = Minutes();
        var pdf = SignedPdf(false);

        await RegisterCaAsync(Guid.NewGuid());   // chữ ký của tổ chức khác không được tính
        Assert.Equal("Đại lý D01 chưa có danh sách chữ ký điện tử!", await SignAsync(m, pdf));
        await RegisterCaAsync(Org, flagActive: "0");
        Assert.Equal("Chữ ký chưa được đăng ký. Vui lòng kiểm tra lại!", await SignAsync(m, pdf));

        var edited = (byte[])pdf.Clone();
        edited[^3] ^= 1;
        Assert.Equal("Nội dung tệp PDF không khớp chữ ký số.", await SignAsync(m, edited));
        Assert.Equal("Chữ ký số không phủ toàn bộ tệp PDF (tệp đã bị sửa sau khi ký).", await SignAsync(m, [.. pdf, 10]));
        Assert.Equal("Tệp PDF chưa được ký số.", await SignAsync(m, "%PDF-1.4\n%%EOF"u8.ToArray()));
        Assert.NotNull(await DmsCancelMinutesDealerSigner.SignAsync(_db, Org, m, null, "dl01", Now));

        Assert.Equal("P", m.DlrSignCcMnStatus);
        Assert.Null(m.FilePath);
        Assert.Empty(_db.ChangeTracker.Entries<UploadedFile>());
    }

    [Theory]
    [InlineData("2026-01-10 00:00:00", null)]
    [InlineData("2026-01-20 23:59:59", null)]
    [InlineData("2026-01-09 23:59:59", "Chữ ký đã hết hạn!")]
    [InlineData("2026-01-21 00:00:00", "Chữ ký đã hết hạn!")]
    public void CheckCa_UsesWholeDaysOfCertificate(string now, string? expected)
    {
        DealerCA[] registered = [new() { CaSubject = "DAI LY A", CaIssuer = "CA THU" }];
        Assert.Equal(expected, DmsCancelMinutesDealerSigner.CheckCa(registered, "D01", "OID.0.9.2342=MST:1, CN=DAI LY A, C=VN", "CN=CA THU, O=CA, C=VN",
            new(2026, 1, 10, 9, 30, 0), new(2026, 1, 20, 8, 0, 0), DateTime.Parse(now, System.Globalization.CultureInfo.InvariantCulture)));
    }
}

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

/// <summary>HTC ký chồng biên bản hủy HĐ (FrmMngDMS40_DlrCtr_CancelMinutesHtc.cs:366-647).</summary>
public sealed class DmsCancelMinutesHtcSignerTests : IAsyncLifetime
{
    private const string Path = "/UploadedFiles/CancelContracts/D01/2026-12-20/D01_HD_01.1.pdf";
    private static readonly Guid Org = Guid.NewGuid();
    private static readonly DateTime Now = DateTime.Now;
    private static readonly byte[] DealerPdf = AppendSignature("%PDF-1.4\n"u8.ToArray(), "DAI LY THU");
    private readonly SqliteConnection _cn = new("DataSource=:memory:");
    private AppDbContext _db = null!;

    public async Task InitializeAsync()
    {
        await _cn.OpenAsync();
        _db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(_cn).Options);
        await _db.Database.EnsureCreatedAsync();
        _db.UploadedFiles.Add(new UploadedFile { OrgId = Org, FileName = "D01_HD_01.1.pdf", FilePath = Path, Content = DealerPdf, SizeBytes = DealerPdf.Length });
        await _db.SaveChangesAsync();
    }

    public async Task DisposeAsync() { await _db.DisposeAsync(); await _cn.DisposeAsync(); }

    /// <summary>Nối một chữ ký khuôn adbe.pkcs7.sha1 của nguồn vào sau tệp, giữ nguyên phần đầu.</summary>
    private static byte[] AppendSignature(byte[] pdf, string subject)
    {
        using var rsa = RSA.Create(2048);
        using var cert = new CertificateRequest("CN=" + subject, rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1)
            .CreateSelfSigned(Now.AddDays(-2), Now.AddDays(30));
        const int hexLen = 8000;
        const string tail = ">>endobj\n%%EOF\n";
        string Head(int b, int c) => $"1 0 obj<</Type/Sig/ByteRange[0 {b:D10} {c:D10} {tail.Length:D10}]/Contents";
        var gap = pdf.Length + Head(0, 0).Length;
        byte[] head = [.. pdf, .. Encoding.Latin1.GetBytes(Head(gap, gap + hexLen + 2))];
        byte[] end = Encoding.Latin1.GetBytes(tail);
        byte[] signed = [.. head, .. end];
        var cms = new SignedCms(new ContentInfo(SHA1.HashData(signed)), detached: false);
        cms.ComputeSignature(new CmsSigner(cert) { IncludeOption = X509IncludeOption.EndCertOnly });
        return [.. head, .. Encoding.Latin1.GetBytes("<" + Convert.ToHexString(cms.Encode()).PadRight(hexLen, '0') + ">"), .. end];
    }

    private static DmsCancelMinutes Minutes() => new()
    {
        OrgId = Org, CancelMinutesNo = "D01/HD/01.1", DlrCtrNo = "D01/HD/01", DealerCode = "D01", FilePath = Path,
        DlrSignCcMnStatus = "A", HTCSignCcMnStatus = "A1", CancelMinutesStatus = "NS"
    };

    private async Task RegisterCaAsync(Guid org, string dealerCode, string subject)
    {
        _db.DealerCAs.Add(new DealerCA { OrgId = org, DealerCode = dealerCode, CaSubject = subject, CaIssuer = subject });
        await _db.SaveChangesAsync();
    }

    private Task<string?> SignAsync(DmsCancelMinutes m, byte[] pdf) =>
        DmsCancelMinutesHtcSigner.SignAsync(_db, Org, m, Convert.ToBase64String(pdf), null, "htc01", Now);

    [Fact]
    public async Task SignedOverDealerFile_ReplacesFileAndSigns()
    {
        await RegisterCaAsync(Org, "HTC", "HTC THU");
        var m = Minutes();
        _db.DmsCancelMinutesSet.Add(m);
        var pdf = AppendSignature(DealerPdf, "HTC THU");

        Assert.Null(await SignAsync(m, pdf));
        await _db.SaveChangesAsync();

        Assert.Equal(("A", "A2", "S"), (m.DlrSignCcMnStatus, m.HTCSignCcMnStatus, m.CancelMinutesStatus));
        Assert.Equal((Path, "htc01", (DateTime?)Now), (m.FilePath, m.HTCAppr2By, m.HTCAppr2DTime));
        var file = await _db.UploadedFiles.AsNoTracking().SingleAsync();
        Assert.Equal(pdf, file.Content);
        Assert.Equal(pdf.LongLength, file.SizeBytes);
    }

    [Fact]
    public async Task Blocked_KeepsMinutesAtA1()
    {
        var m = Minutes();
        var stacked = AppendSignature(DealerPdf, "HTC THU");

        await RegisterCaAsync(Guid.NewGuid(), "HTC", "HTC THU");   // chữ ký của tổ chức khác không được tính
        await RegisterCaAsync(Org, "D01", "HTC THU");              // chữ ký của đại lý cũng không
        Assert.Equal("Đại lý HTC chưa có danh sách chữ ký điện tử!", await SignAsync(m, stacked));
        await RegisterCaAsync(Org, "HTC", "HTC KHAC");
        Assert.Equal("Chữ ký chưa được đăng ký. Vui lòng kiểm tra lại!", await SignAsync(m, stacked));
        await RegisterCaAsync(Org, "HTC", "HTC THU");

        const string notStacked = "Tệp HTC ký không phải ký chồng lên tệp đại lý đã ký của biên bản 'D01/HD/01.1'.";
        Assert.Equal(notStacked, await SignAsync(m, DealerPdf));
        Assert.Equal(notStacked, await SignAsync(m, AppendSignature("%PDF-1.4\n"u8.ToArray(), "HTC THU")));
        Assert.Equal("Chữ ký số không phủ toàn bộ tệp PDF (tệp đã bị sửa sau khi ký).", await SignAsync(m, [.. DealerPdf, 10]));
        Assert.NotNull(await DmsCancelMinutesHtcSigner.SignAsync(_db, Org, m, null, null, "htc01", Now));

        m.FilePath = null;
        Assert.Equal("Biên bản 'D01/HD/01.1' chưa có tệp đại lý đã ký.", await SignAsync(m, stacked));

        Assert.Equal(("A1", "NS"), (m.HTCSignCcMnStatus, m.CancelMinutesStatus));
        Assert.Equal(DealerPdf, (await _db.UploadedFiles.SingleAsync()).Content);
    }
}

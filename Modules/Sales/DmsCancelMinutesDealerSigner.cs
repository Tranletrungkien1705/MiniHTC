using System.Security.Cryptography;
using System.Security.Cryptography.Pkcs;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using MiniHTC.Data;
using MiniHTC.Models;

namespace MiniHTC.Modules.Sales;

/// <summary>Tệp biên bản hủy đại lý ĐÃ KÝ SỐ, cùng tên tham số với nguồn `DMS40_DlrCtr_CancelMinutes_DlrApprove_New20190531`.</summary>
public record CancelMinutesDealerSignDto(string? UploadFileAsBase64String, string? Remark = null);

/// <summary>Đọc và xác thực chữ ký số nhúng trong PDF (định dạng `DocumentSigner.cs:393-463` của nguồn ghi ra).</summary>
public static class SignedPdfReader
{
    private static readonly Regex ByteRange = new(@"/ByteRange\s*\[\s*(\d{1,10})\s+(\d{1,10})\s+(\d{1,10})\s+(\d{1,10})\s*\]", RegexOptions.Compiled);

    /// <summary>Trả chứng thư của người ký, chỉ khi chữ ký đúng và phủ toàn tệp (`AdobePdfSigner.Verify`, :300).</summary>
    public static (X509Certificate2? Signer, string? Error) ReadSigner(byte[] pdf)
    {
        // Latin1 giữ nguyên 1 byte = 1 ký tự nên vị trí trong chuỗi chính là vị trí trong tệp.
        var text = Encoding.Latin1.GetString(pdf);
        if (!text.StartsWith("%PDF-", StringComparison.Ordinal)) return (null, "Tệp tải lên không phải PDF.");

        var ranges = ByteRange.Matches(text)
            .Select(m => Enumerable.Range(1, 4).Select(i => long.Parse(m.Groups[i].Value)).ToArray()).ToList();
        if (ranges.Count == 0) return (null, "Tệp PDF chưa được ký số.");
        var r = ranges.FirstOrDefault(x => x[0] == 0 && x[1] > 0 && x[2] > x[1] + 2 && x[2] + x[3] == pdf.LongLength);
        if (r is null) return (null, "Chữ ký số không phủ toàn bộ tệp PDF (tệp đã bị sửa sau khi ký).");

        int start = (int)r[1], end = (int)r[2];
        if (text[start] != '<' || text[end - 1] != '>') return (null, "Chữ ký số trên tệp PDF không hợp lệ.");
        byte[] signed = [.. pdf.AsSpan(0, start), .. pdf.AsSpan(end)];
        try
        {
            var raw = Convert.FromHexString(text.AsSpan(start + 1, end - start - 2));
            var cms = new SignedCms();
            cms.Decode(raw);
            if (cms.ContentInfo.Content.Length == 0)   // adbe.pkcs7.detached: phần mềm ký hiện nay
            {
                cms = new SignedCms(new ContentInfo(signed), detached: true);
                cms.Decode(raw);
            }
            else if (!cms.ContentInfo.Content.AsSpan().SequenceEqual(SHA1.HashData(signed)))   // adbe.pkcs7.sha1: phần mềm ký của nguồn
                return (null, "Nội dung tệp PDF không khớp chữ ký số.");

            cms.CheckSignature(verifySignatureOnly: true);
            var signer = cms.SignerInfos.Count == 1 ? cms.SignerInfos[0].Certificate : null;
            return signer is null ? (null, "Không đọc được chứng thư của người ký.") : (signer, null);
        }
        catch (Exception ex) when (ex is FormatException or CryptographicException)
        {
            return (null, "Chữ ký số trên tệp PDF không hợp lệ.");
        }
    }
}

/// <summary>Đại lý ký biên bản hủy HĐ: `btnKyBBHuy_Click` (FrmMngDMS40_DlrCtr_CancelMinutesDealer.cs:354) + biz `_DlrApprove_New20190531`.</summary>
public static class DmsCancelMinutesDealerSigner
{
    /// <summary>Khối "Check CA" (:426-503). Trả null khi chứng thư đã đăng ký cho đại lý, đang hoạt động và còn hạn.</summary>
    public static string? CheckCa(IReadOnlyCollection<DealerCA> registered, string dealerCode,
        string subject, string issuer, DateTime notBefore, DateTime notAfter, DateTime now)
    {
        if (registered.Count == 0) return $"Đại lý {dealerCode} chưa có danh sách chữ ký điện tử!";

        // Nguồn cắt theo dấu phẩy: nhà cấp = phần đầu của Issuer bỏ 3 ký tự; chủ thể = phần "CN=" cuối cùng.
        var issuerHead = issuer.Split(',')[0].Trim();
        var issuerName = issuerHead.Length > 3 ? issuerHead[3..] : "";
        var signName = subject.Split(',').Select(x => x.Trim()).LastOrDefault(x => x.StartsWith("CN=", StringComparison.Ordinal))?[3..] ?? "";

        // Nguồn dừng ở dòng khớp ĐẦU TIÊN, kể cả khi dòng đó đã ngừng hoạt động.
        var ca = registered.FirstOrDefault(x => x.CaSubject == signName && x.CaIssuer == issuerName);
        if (ca is null || ca.FlagActive != "1") return "Chữ ký chưa được đăng ký. Vui lòng kiểm tra lại!";
        return now >= notBefore.Date && now <= notAfter.Date.AddDays(1).AddSeconds(-1) ? null : "Chữ ký đã hết hạn!";
    }

    /// <summary>Kiểm tệp ký + CA rồi ghi tệp và chuyển Dlr "P" thành "A". Nơi gọi đã kiểm P / P / NS và tự SaveChanges. Có lỗi thì không đổi gì.</summary>
    public static async Task<string?> SignAsync(AppDbContext db, Guid orgId, DmsCancelMinutes m, CancelMinutesDealerSignDto? dto, string who, DateTime now)
    {
        if (string.IsNullOrWhiteSpace(dto?.UploadFileAsBase64String)) return "Cần tệp PDF biên bản hủy đã ký số (uploadFileAsBase64String).";
        byte[] pdf;
        try { pdf = Convert.FromBase64String(dto.UploadFileAsBase64String); }
        catch (FormatException) { return "uploadFileAsBase64String không hợp lệ."; }

        var (cert, error) = SignedPdfReader.ReadSigner(pdf);
        if (cert is null) return error;

        var dealer = (m.DealerCode ?? "").Trim();
        using (cert)
        {
            var registered = await db.DealerCAs.AsNoTracking().Where(x => x.OrgId == orgId && x.DealerCode == dealer).OrderBy(x => x.Id).ToListAsync();
            error = CheckCa(registered, dealer, cert.SubjectName.Name, cert.Issuer, cert.NotBefore, cert.NotAfter, now);
            if (error is not null) return error;
        }

        // Khuôn đường dẫn của `UploadFileNewX` sau khi chuyển khỏi CancelContracts_Temp; nội dung nằm trong DB như /api/uploads/tab.
        var fileName = m.CancelMinutesNo.Replace("/", "_") + ".pdf";
        m.FilePath = $"/UploadedFiles/CancelContracts/{dealer}/{now:yyyy-MM-dd}/{fileName}";
        db.UploadedFiles.Add(new UploadedFile
        {
            OrgId = orgId, FileName = fileName, FilePath = m.FilePath, FileTypeCode = ".PDF",
            Content = pdf, SizeBytes = pdf.LongLength, CreatedAt = now, CreatedBy = who
        });
        if (dto.Remark is not null) m.Remark = dto.Remark.Trim();
        m.DlrSignCcMnStatus = "A";
        m.DlrApprDTime = now; m.DlrApprBy = who;
        m.LUDTime = now; m.LUBy = who;
        m.LogLUDateTime = now; m.LogLUBy = who;
        return null;
    }
}

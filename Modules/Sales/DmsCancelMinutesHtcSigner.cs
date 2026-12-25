using Microsoft.EntityFrameworkCore;
using MiniHTC.Data;
using MiniHTC.Models;

namespace MiniHTC.Modules.Sales;

/// <summary>Tệp HTC đã ký chồng của một biên bản trong lô ký A2.</summary>
public record SalesCancelMinutesSignedFileDto(string? CancelMinutesNo, string? UploadFileAsBase64String);

/// <summary>
/// HTC ký biên bản hủy HĐ: `btnKyBBHuy_Click` (FrmMngDMS40_DlrCtr_CancelMinutesHtc.cs:366-647) + biz `_HTCAppr2_New20190531`.
/// Khóa nằm ở USB token của người ký: HTC tải tệp đại lý đã ký, ký nối thêm bằng phần mềm ký rồi gửi lên để máy chủ kiểm.
/// </summary>
public static class DmsCancelMinutesHtcSigner
{
    /// <summary>Kiểm tệp ký chồng + CA của HTC, ghi tệp rồi chuyển HTC "A1" thành "A2". Nơi gọi đã kiểm A / A1 / NS và tự SaveChanges. Có lỗi thì không đổi gì.</summary>
    public static async Task<string?> SignAsync(AppDbContext db, Guid orgId, DmsCancelMinutes m, string? uploadFileAsBase64String, string? remark, string who, DateTime now)
    {
        if (string.IsNullOrWhiteSpace(uploadFileAsBase64String)) return $"Biên bản '{m.CancelMinutesNo}' cần tệp PDF HTC đã ký số (uploadFileAsBase64String).";
        byte[] pdf;
        try { pdf = Convert.FromBase64String(uploadFileAsBase64String); }
        catch (FormatException) { return "uploadFileAsBase64String không hợp lệ."; }

        var file = string.IsNullOrWhiteSpace(m.FilePath) ? null : await db.UploadedFiles
            .Where(x => x.OrgId == orgId && x.FilePath == m.FilePath).OrderByDescending(x => x.Id).FirstOrDefaultAsync();
        if (file?.Content is not { } dealerPdf) return $"Biên bản '{m.CancelMinutesNo}' chưa có tệp đại lý đã ký.";
        var (dealerCert, dealerError) = SignedPdfReader.ReadSigner(dealerPdf);
        if (dealerCert is null) return $"Tệp của đại lý trên biên bản '{m.CancelMinutesNo}': {dealerError}";
        dealerCert.Dispose();

        // Nguồn ký kiểu nối thêm (`PdfStamper.CreateSignature(..., append: true)`) nên phần đầu phải y nguyên tệp đại lý đã ký.
        if (pdf.Length <= dealerPdf.Length || !pdf.AsSpan(0, dealerPdf.Length).SequenceEqual(dealerPdf))
            return $"Tệp HTC ký không phải ký chồng lên tệp đại lý đã ký của biên bản '{m.CancelMinutesNo}'.";

        var (cert, error) = SignedPdfReader.ReadSigner(pdf);
        if (cert is null) return error;
        using (cert)
        {
            var registered = await db.DealerCAs.AsNoTracking()
                .Where(x => x.OrgId == orgId && x.DealerCode == DealerContractSigner.HtcDealerCode).OrderBy(x => x.Id).ToListAsync();
            error = DmsCancelMinutesDealerSigner.CheckCa(registered, DealerContractSigner.HtcDealerCode,
                cert.SubjectName.Name, cert.Issuer, cert.NotBefore, cert.NotAfter, now);
            if (error is not null) return error;
        }

        // `MoveFileNewX` ghi đè lên đúng đường dẫn cũ, FilePath của biên bản không đổi.
        file.Content = pdf;
        file.SizeBytes = pdf.LongLength;
        if (remark is not null) m.Remark = remark.Trim();
        m.HTCSignCcMnStatus = "A2";
        m.CancelMinutesStatus = "S";
        m.HTCAppr2DTime = now; m.HTCAppr2By = who;
        m.LUDTime = now; m.LUBy = who;
        m.LogLUDateTime = now; m.LogLUBy = who;
        return null;
    }
}

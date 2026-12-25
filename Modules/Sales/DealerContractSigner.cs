using Microsoft.EntityFrameworkCore;
using MiniHTC.Data;
using MiniHTC.Models;

namespace MiniHTC.Modules.Sales;

/// <summary>
/// HTC ký số hợp đồng đại lý — port `btnKyHopDong_Click` (2010.HTC FrmMngDMS40_CT_DealerContractHtc.cs:1094-1620).
/// Khóa bí mật nằm ở máy/USB token của người ký nên máy chủ web không ký thay: máy chủ giao tệp cần ký (<see cref="PrepareAsync"/>),
/// người ký dùng phần mềm ký PDF, rồi máy chủ kiểm chữ ký, kiểm chứng thư và lưu tệp (<see cref="AcceptAsync"/>).
/// Hợp đồng điều chỉnh: HTC ký trước trên tệp vừa sinh; hợp đồng thường: HTC ký nối lên tệp đại lý đã ký.
/// </summary>
public static class DealerContractSigner
{
    public const string HtcDealerCode = "HTC";

    // `CreatePDF` :4735 đổi "/" thành "_"; nguồn đẩy vào Contracts_Temp rồi chuyển sang Contracts.
    private static string PathOf(DmsDealerContract c, string folder) =>
        $"/UploadedFiles/{folder}/{HtcDealerCode}/{Dms40DealerContractPdf.FileName(c.DlrCtrNo)}";

    /// <summary>Tệp HTC cần ký. Chỉ thêm/sửa trong ChangeTracker, bên gọi SaveChanges.</summary>
    public static async Task<(UploadedFile? File, string? Error)> PrepareAsync(AppDbContext db, Guid orgId, DmsDealerContract c, string who)
    {
        if (c.FlagDlrCtrAdjust != "1") return await LoadDealerSignedAsync(db, orgId, c);

        var (pdf, error) = await DealerContractAppendix.CreateAsync(db, orgId, c);
        return pdf is null ? (null, error) : (await StoreAsync(db, orgId, PathOf(c, "Contracts_Temp"), pdf, who), null);
    }

    /// <summary>Nhận tệp HTC đã ký: đúng tệp cần ký, chữ ký số nguyên vẹn, chứng thư đã đăng ký và còn hạn. Bên gọi SaveChanges.</summary>
    public static async Task<(UploadedFile? File, string? Error)> AcceptAsync(
        AppDbContext db, Guid orgId, DmsDealerContract c, string? signedFileBase64, DateTime now, string who)
    {
        if (string.IsNullOrWhiteSpace(signedFileBase64)) return (null, "Chưa có tệp hợp đồng đã ký số (signedFileBase64).");
        byte[] signed;
        try { signed = Convert.FromBase64String(signedFileBase64); }
        catch (FormatException) { return (null, "signedFileBase64 không hợp lệ."); }

        UploadedFile? original;
        if (c.FlagDlrCtrAdjust == "1")
        {
            var path = PathOf(c, "Contracts_Temp");
            original = await db.UploadedFiles.AsNoTracking().FirstOrDefaultAsync(x => x.OrgId == orgId && x.FilePath == path);
            if (original?.Content is null) return (null, "Chưa sinh tệp hợp đồng để ký.");
            if (original.CreatedAt < c.LogLUDateTime) return (null, "Hợp đồng đã thay đổi sau khi sinh tệp. Hãy sinh lại tệp để ký.");
        }
        else
        {
            (original, var fileError) = await LoadDealerSignedAsync(db, orgId, c);
            if (original?.Content is null) return (null, fileError);
        }
        // Nguồn ký kiểu nối thêm (DocumentSigner.cs:235, append = true) nên phần đầu tệp phải y nguyên bản cần ký.
        if (signed.Length <= original.Content.Length || !signed.AsSpan(0, original.Content.Length).SequenceEqual(original.Content))
            return (null, "Tệp đã ký không khớp tệp hợp đồng cần ký. Phần mềm ký phải ký nối thêm trên đúng tệp đã tải về.");

        var (cert, signError) = SignedPdfReader.ReadSigner(signed);
        if (cert is null) return (null, signError);
        using (cert)
        {
            // Khối "Check CA" (:1192-1262), cùng luật với form ký biên bản hủy.
            var registered = await db.DealerCAs.AsNoTracking()
                .Where(x => x.OrgId == orgId && x.DealerCode == HtcDealerCode).OrderBy(x => x.Id).ToListAsync();
            var caError = DmsCancelMinutesDealerSigner.CheckCa(registered, HtcDealerCode,
                cert.SubjectName.Name, cert.Issuer, cert.NotBefore, cert.NotAfter, now);
            if (caError is not null) return (null, caError);
        }
        return (await StoreAsync(db, orgId, PathOf(c, "Contracts"), signed, who), null);
    }

    private static async Task<(UploadedFile? File, string? Error)> LoadDealerSignedAsync(AppDbContext db, Guid orgId, DmsDealerContract c)
    {
        if (string.IsNullOrWhiteSpace(c.FilePath)) return (null, "Đại lý chưa ký hợp đồng!");
        var file = await db.UploadedFiles.AsNoTracking().Where(x => x.OrgId == orgId && x.FilePath == c.FilePath)
            .OrderByDescending(x => x.Id).FirstOrDefaultAsync();
        return file?.Content is null ? (null, $"Không tìm thấy tệp hợp đồng '{c.FilePath}' trong kho tệp.") : (file, null);
    }

    private static async Task<UploadedFile> StoreAsync(AppDbContext db, Guid orgId, string path, byte[] content, string who)
    {
        var file = await db.UploadedFiles.FirstOrDefaultAsync(x => x.OrgId == orgId && x.FilePath == path);
        if (file is null) db.UploadedFiles.Add(file = new UploadedFile { OrgId = orgId, FilePath = path });
        file.FileName = Path.GetFileName(path);
        file.FileTypeCode = ".PDF";
        file.Content = content;
        file.SizeBytes = content.LongLength;
        file.CreatedAt = DateTime.Now;
        file.CreatedBy = who;
        return file;
    }
}

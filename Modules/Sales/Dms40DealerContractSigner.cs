using System.Globalization;
using System.Net;
using System.Net.Mail;
using System.Net.Mime;
using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using MiniHTC.Data;
using MiniHTC.Models;

namespace MiniHTC.Modules.Sales;

/// <summary><see cref="Error"/> null là đã ký xong.</summary>
public sealed record Dms40DealerSignResult(int Status, string? ErrorCode, string? Error, string? ParentNo = null, int Lines = 0, bool MailSent = false);

/// <summary>
/// Đại lý (bên B) ký hợp đồng DMS40: `btnKyHopDong_Click` (FrmMngDMS40_CT_DealerContractDealer.cs:1017-1540),
/// `DMS40_CT_DealerContract_DlrApprove_New20190531` và `..._DlrApproveAdjustAndSendMail_New20190529` (0.34.Contract.cs:3990, 4664).
/// Khóa riêng nằm trên máy đại lý: máy chủ giao tệp cần ký (<see cref="PrepareAsync"/>), đại lý ký bằng phần mềm ký PDF,
/// rồi máy chủ kiểm chữ ký và chứng thư (<see cref="SignAsync"/>). Thư gửi ngân hàng dùng chung cấu hình MAIL_* với DebtReminderMailJob.
/// </summary>
public static class Dms40DealerContractSigner
{
    public const string MailCode = "DEALERCONTRACTDLRAPPROVEADJUST";
    private const string Fn = "ErrHTC.DMS40_CT_DealerContract_";

    private sealed class SignStop(string code, string message, int status = 400) : Exception(message)
    {
        public string Code => code;
        public int Status => status;
    }

    private static string PathOf(DmsDealerContract c, string folder) =>
        $"/UploadedFiles/{folder}/{c.DealerCode}/{Dms40DealerContractPdf.FileName(c.DlrCtrNo)}";

    /// <summary>Trạng thái được ký và lỗi tương ứng của ba bản duyệt trong nguồn; null là ký được.</summary>
    private static SignStop? CheckState(DmsDealerContract c)
    {
        if (c.DlrSignStatus != "P")
            return new(Fn + "CheckDB_DlrSignStatusNotMatched", $"DlrSignStatus='{c.DlrSignStatus}', chỉ ký khi 'P'.");
        if (c.DlrCtrStatus != "NS")
            return new(Fn + "CheckDB_StatusNotMatched", $"DlrCtrStatus='{c.DlrCtrStatus}', chỉ ký khi 'NS'.");
        if (c.FlagDlrCtrAdjust != "1")
            return c.HTCSignStatus == "P" ? null : new(Fn + "DlrApprove_InvalidValue", "HĐ thường: bên B ký khi bên A còn chờ (P).");
        if (c.HTCSignStatus != "A2")
            return new(Fn + "DlrApproveAdjust_InvalidValue", "HĐ điều chỉnh: bên B chỉ ký sau khi bên A duyệt cấp 2 (A2).");
        return string.IsNullOrWhiteSpace(c.FilePath) ? new(Fn + "DlrApproveAdjust_InvalidValue", $"HTC chưa ký hợp đồng '{c.DlrCtrNo}'!") : null;
    }

    /// <summary>Tệp đại lý cần ký: HĐ thường sinh mới, HĐ điều chỉnh là tệp HTC đã ký.</summary>
    public static async Task<(UploadedFile? File, string? ErrorCode, string? Error)> PrepareAsync(
        AppDbContext db, Guid orgId, DmsDealerContract c, string who, DateTime now)
    {
        if (CheckState(c) is { } stop) return (null, stop.Code, stop.Message);
        if (c.FlagDlrCtrAdjust == "1")
        {
            var signedByHtc = await FindFileAsync(db, orgId, c.FilePath!.Trim());
            return signedByHtc?.Content is null
                ? (null, Fn + "DlrApproveAdjust_InvalidValue", $"Không tìm thấy tệp HTC đã ký của hợp đồng '{c.DlrCtrNo}'.")
                : (signedByHtc, null, null);
        }
        var (pdf, error) = await Dms40DealerContractPdf.CreateAsync(db, orgId, c);
        if (pdf is null) return (null, "ErrHTC.ContractDealerContractGetReport", error);
        var file = await StoreAsync(db, orgId, PathOf(c, "Contracts_Temp"), pdf, who, now);
        await db.SaveChangesAsync();
        return (file, null, null);
    }

    private static Task<UploadedFile?> FindFileAsync(AppDbContext db, Guid orgId, string path) =>
        db.UploadedFiles.Where(f => f.OrgId == orgId && f.FilePath == path).OrderByDescending(f => f.Id).FirstOrDefaultAsync();

    private static async Task<UploadedFile> StoreAsync(AppDbContext db, Guid orgId, string path, byte[] content, string who, DateTime now)
    {
        var file = await FindFileAsync(db, orgId, path);
        if (file is null) db.UploadedFiles.Add(file = new UploadedFile { OrgId = orgId, FilePath = path });
        file.FileName = Path.GetFileName(path);
        file.FileTypeCode = ".PDF";
        file.Content = content;
        file.SizeBytes = content.LongLength;
        file.CreatedAt = now;
        file.CreatedBy = who;
        return file;
    }

    public static async Task<Dms40DealerSignResult> SignAsync(
        AppDbContext db, Guid orgId, string who, DmsDealerContract c, string? signedFileBase64, string? remark,
        IConfiguration cfg, DateTime now, Func<MailMessage, CancellationToken, Task>? send = null)
    {
        try { return await SignCoreAsync(db, orgId, who, c, signedFileBase64, remark, cfg, now, send); }
        catch (SignStop ex) { return new(ex.Status, ex.Code, ex.Message); }
    }

    private static async Task<Dms40DealerSignResult> SignCoreAsync(
        AppDbContext db, Guid orgId, string who, DmsDealerContract c, string? signedFileBase64, string? remark,
        IConfiguration cfg, DateTime now, Func<MailMessage, CancellationToken, Task>? send)
    {
        if (CheckState(c) is { } stop) throw stop;
        var adjust = c.FlagDlrCtrAdjust == "1";
        var fn = Fn + (adjust ? "DlrApproveAdjust_InvalidValue" : "DlrApprove_InvalidValue");

        if (string.IsNullOrWhiteSpace(signedFileBase64))
            throw new SignStop(fn, "Chưa có tệp hợp đồng đã ký số của đại lý (signedFileBase64).");
        byte[] pdf;
        try { pdf = Convert.FromBase64String(signedFileBase64.Trim()); }
        catch (FormatException) { throw new SignStop(fn, "Tệp hợp đồng đã ký (signedFileBase64) không đúng định dạng base64."); }

        var original = await FindFileAsync(db, orgId, adjust ? c.FilePath!.Trim() : PathOf(c, "Contracts_Temp"));
        if (original?.Content is null)
            throw new SignStop(fn, adjust ? $"Không tìm thấy tệp HTC đã ký của hợp đồng '{c.DlrCtrNo}'." : "Chưa sinh tệp hợp đồng để ký.");
        if (!adjust && original.CreatedAt < c.LogLUDateTime)
            throw new SignStop(fn, "Hợp đồng đã thay đổi sau khi sinh tệp. Hãy sinh lại tệp để ký.");
        // Nguồn ký kiểu nối thêm nên phần đầu tệp phải y nguyên bản cần ký.
        if (pdf.Length <= original.Content.Length || !pdf.AsSpan(0, original.Content.Length).SequenceEqual(original.Content))
            throw new SignStop(fn, "Tệp đã ký không khớp tệp hợp đồng cần ký. Phần mềm ký phải ký nối thêm trên đúng tệp đã tải về.");

        var (signer, signError) = SignedPdfReader.ReadSigner(pdf);
        if (signer is null) throw new SignStop(fn, signError!);
        using (signer)
        {
            var registered = await db.DealerCAs.AsNoTracking()
                .Where(x => x.OrgId == orgId && x.DealerCode == c.DealerCode).OrderBy(x => x.Id).ToListAsync();
            if (DmsCancelMinutesDealerSigner.CheckCa(registered, c.DealerCode, signer.SubjectName.Name, signer.Issuer, signer.NotBefore, signer.NotAfter, now) is { } caError)
                throw new SignStop("ErrHTC.Dlr_CA_Get", caError);
        }

        var fileName = Dms40DealerContractPdf.FileName(c.DlrCtrNo);
        // HĐ điều chỉnh ghi đè lên đúng tệp HTC đã ký; HĐ thường vào thư mục Contracts của đại lý, chia theo ngày.
        var filePath = adjust ? c.FilePath!.Trim() : $"/UploadedFiles/Contracts/{c.DealerCode}/{now:yyyy-MM-dd}/{fileName}";
        var newRemark = remark?.Trim() ?? c.Remark;

        DmsDealerContract? parent = null;
        MailMessage? mail = null;
        if (adjust)
        {
            var parentNo = (c.DlrCtrNoParent ?? "").Trim();
            parent = await db.DmsDealerContracts.FirstOrDefaultAsync(x => x.OrgId == orgId && x.DlrCtrNo == parentNo)
                ?? throw new SignStop(Fn + "CheckDB_CT_DealerContractNotFound", $"Không tìm thấy hợp đồng gốc '{parentNo}'.");
            // Nguồn chỉ gửi thư khi hợp đồng GỐC đã chọn ngân hàng bảo lãnh MD.
            if (!string.IsNullOrWhiteSpace(parent.BankCodeMD))
                mail = await BuildMailAsync(db, orgId, c, parent, cfg, now, needServer: send == null);
        }

        using (mail)
        {
            await using var tx = await db.Database.BeginTransactionAsync();
            try
            {
                // Giành quyền ký ở cơ sở dữ liệu để hai yêu cầu đồng thời không cùng ký và gửi thư hai lần.
                var claimed = await db.DmsDealerContracts
                    .Where(x => x.OrgId == orgId && x.Id == c.Id && x.DlrSignStatus == "P" && x.DlrCtrStatus == "NS" && x.HTCSignStatus == c.HTCSignStatus)
                    .ExecuteUpdateAsync(s => s.SetProperty(x => x.DlrSignStatus, "A"));
                if (claimed == 0)
                    throw new SignStop(Fn + "CheckDB_DlrSignStatusNotMatched", "Hợp đồng vừa được người khác xử lý, hãy tải lại.", 409);

                c.DlrSignStatus = "A";
                c.DlrApprDTime = now; c.DlrApprBy = who;
                c.FilePath = filePath;
                c.Remark = newRemark;
                Stamp(c, who, now);
                // Cả hai bản của nguồn đều ghi trạng thái dòng = DlrSignStatus (0.34.Contract.cs:4191, 4931).
                var dtls = await StampLinesAsync(db, orgId, c.DlrCtrNo, "A", who, now);

                if (parent != null)
                {
                    c.DlrCtrStatus = "S";
                    parent.DlrCtrStatus = "AJ";
                    parent.Remark = newRemark;
                    Stamp(parent, who, now);
                    await StampLinesAsync(db, orgId, parent.DlrCtrNo, "AJ", who, now);

                    // Car_Car_UpdDlrCtrNo: xe chuyển sang hợp đồng điều chỉnh.
                    var carIds = dtls.Select(l => l.CarId).Distinct().ToList();
                    var cars = await db.CarVinMasters
                        .Where(v => v.OrgId == orgId && (carIds.Contains(v.VIN) || (v.CarId != null && carIds.Contains(v.CarId)))).ToListAsync();
                    foreach (var car in cars)
                    {
                        car.DlrCtrNo = c.DlrCtrNo; car.FlagDealerContractDMS40 = "1";
                        car.LogLUDateTime = now; car.LogLUBy = who;
                    }
                }

                await StoreAsync(db, orgId, filePath, pdf, who, now);

                if (mail != null) LogMail(db, orgId, c, mail, who, now);
                await db.SaveChangesAsync();

                if (mail != null)
                {
                    mail.Attachments.Add(new Attachment(new MemoryStream(pdf), fileName, MediaTypeNames.Application.Pdf));
                    // Như nguồn: thư gửi trong giao dịch, gửi hỏng thì cả lần ký bị hủy.
                    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
                    try { await (send ?? ((m, ct) => SendSmtpAsync(cfg, m, ct)))(mail, timeout.Token); }
                    catch (Exception ex)
                    {
                        Console.Error.WriteLine($"[MiniHTC] Gửi thư ký HĐ điều chỉnh {c.DlrCtrNo} lỗi: {ex.GetType().Name}");
                        throw new SignStop(Fn + "DlrApproveAdjustAndSendMail", "Gửi thư cho ngân hàng không thành công, hợp đồng chưa được ký.", 502);
                    }
                }
                await tx.CommitAsync();
                return new(200, null, null, parent?.DlrCtrNo, dtls.Count, mail != null);
            }
            catch
            {
                await tx.RollbackAsync();
                db.ChangeTracker.Clear();
                throw;
            }
        }
    }

    private static void Stamp(DmsDealerContract x, string who, DateTime now)
    {
        x.LUDTime = now; x.LUBy = who;
        x.LogLUDateTime = now; x.LogLUBy = who;
    }

    private static async Task<List<DmsDealerContractDtl>> StampLinesAsync(AppDbContext db, Guid orgId, string no, string status, string who, DateTime now)
    {
        var dtls = await db.DmsDealerContractDtls.Where(l => l.OrgId == orgId && l.DlrCtrNo == no).ToListAsync();
        foreach (var l in dtls) { l.DlrCtrStatusDtl = status; l.LogLUDateTime = now; l.LogLUBy = who; }
        return dtls;
    }

    /// <summary>`DMS40_Email_BatchSendEmail_Build_DealerContractDlrApproveAdjustX` (0.34.Contract.cs:11978).</summary>
    private static async Task<MailMessage> BuildMailAsync(
        AppDbContext db, Guid orgId, DmsDealerContract c, DmsDealerContract parent, IConfiguration cfg, DateTime now, bool needServer)
    {
        const string code = Fn + "DlrApproveAdjustAndSendMail";
        string[] keys = needServer
            ? ["MAIL_FROM", "MAIL_CC_TAICHINH", "MAIL_SMTP_HOST", "MAIL_SMTP_PORT", "MAIL_SMTP_USER", "MAIL_SMTP_PASSWORD"]
            : ["MAIL_FROM", "MAIL_CC_TAICHINH"];
        var missing = keys.Where(k => string.IsNullOrWhiteSpace(cfg[k])).ToList();
        if (missing.Count > 0 || (needServer && !int.TryParse(cfg["MAIL_SMTP_PORT"], out _)))
            throw new SignStop(code, $"Cấu hình gửi thư thiếu hoặc sai ({string.Join(", ", missing.DefaultIfEmpty("MAIL_SMTP_PORT"))}) nên chưa ký được hợp đồng điều chỉnh có ngân hàng bảo lãnh.", 503);

        var template = await db.EmailTemplates.AsNoTracking()
            .Where(x => x.OrgId == orgId && x.TempIDEmail == MailCode && x.IsActive == "1").OrderByDescending(x => x.Id).FirstOrDefaultAsync()
            ?? throw new SignStop(code, $"Chưa có mẫu thư '{MailCode}' nên chưa ký được hợp đồng điều chỉnh có ngân hàng bảo lãnh.");

        var dealer = await db.Dealers.AsNoTracking().FirstOrDefaultAsync(d => d.OrgId == orgId && d.DealerCode == c.DealerCode);
        var bank = await FindBankAsync(db, orgId, c.BankCodeMD);
        var bankParent = await FindBankAsync(db, orgId, bank?.BankCodeParent);

        var subject = (template.TempSubject ?? "").Trim()
            .Replace("@strDealerName", dealer?.DealerName).Replace("@strBankName", bank?.BankName).Replace("@strDlrCtrNo", c.DlrCtrNo);
        // Thứ tự thay thế quan trọng: @strDlrCtrNo là phần đầu của hai mã dài hơn.
        var body = template.TempBody.Trim()
            .Replace("@strBankName", bank?.BankName).Replace("@strCompanyName", dealer?.CompanyName).Replace("@strDealerName", dealer?.DealerName)
            .Replace("@strDlrCtrNoParent_ContractDate", Date(parent.ContractDate)).Replace("@strDlrCtrNoParent", parent.DlrCtrNo)
            .Replace("@strDlrCtrNo", c.DlrCtrNo).Replace("@strContractDate", Date(c.ContractDate)).Replace("@strLUDate", Date(now));

        var mail = new MailMessage { IsBodyHtml = true, Body = body };
        try
        {
            mail.Subject = subject;
            mail.From = new MailAddress(cfg["MAIL_FROM"]!.Trim());
            foreach (var a in Emails(bank?.PICEmail).Concat(Emails(bankParent?.PICEmail))) mail.To.Add(new MailAddress(a));
            foreach (var a in Emails(dealer?.SalesManagerEmail).Concat(Emails(cfg["MAIL_CC_TAICHINH"]))) mail.CC.Add(new MailAddress(a));
        }
        catch (Exception ex) when (ex is FormatException or ArgumentException)
        {
            mail.Dispose();
            throw new SignStop(code, "Địa chỉ thư của ngân hàng, đại lý hoặc tiêu đề mẫu thư không hợp lệ.");
        }
        if (mail.To.Count + mail.CC.Count > 0) return mail;
        mail.Dispose();
        throw new SignStop(code, $"Ngân hàng bảo lãnh của hợp đồng '{c.DlrCtrNo}' chưa có email người phụ trách.");
    }

    private static async Task<MstBank?> FindBankAsync(AppDbContext db, Guid orgId, string? code)
    {
        code = (code ?? "").Trim();
        return code.Length == 0 ? null : await db.MstBanks.AsNoTracking().FirstOrDefaultAsync(b => b.OrgId == orgId && b.BankCode == code);
    }

    private static string Date(DateTime? d) => d?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? "";

    private static string[] Emails(string? list) =>
        (list ?? "").Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);

    // Các dòng này chỉ tồn tại khi giao dịch được chốt, tức là khi thư đã gửi xong.
    private static void LogMail(AppDbContext db, Guid orgId, DmsDealerContract c, MailMessage mail, string who, DateTime now)
    {
        var no = $"DCADJ{now:yyMMddHHmmssfff}{c.Id}";
        db.EmailBatches.Add(new EmailBatch
        {
            OrgId = orgId, BatchNo = no, ConfigCode = MailCode, TEmailCode = MailCode, DealerCode = c.DealerCode,
            EffectDate = now.Date, SendBy = who, BatchStatus = "A", CreatedAt = now, LogLUDateTime = now, LogLUBy = who,
        });
        db.EmailSends.AddRange(mail.To.Select(a => new EmailSend
        {
            OrgId = orgId, BatchNo = no, Email = a.Address, EmailType = MailCode, Subject = mail.Subject, Body = mail.Body, Status = "1",
            FromAddress = mail.From!.Address, IsAuto = "1", DealerCode = c.DealerCode, UserName = who, FileAttachment = c.FilePath, SendDate = now,
        }));
        db.EmailBatchCcs.AddRange(mail.CC.Select(a => new EmailBatchCc
            { OrgId = orgId, BatchNo = no, EmailCode = a.Address, BatchStatusCC = "A", LogLUDateTime = now, LogLUBy = who }));
        db.EmailBatchFileAttaches.Add(new EmailBatchFileAttach
            { OrgId = orgId, BatchNo = no, FilePath = c.FilePath!, BatchStatusFA = "A", LogLUDateTime = now, LogLUBy = who });
    }

    private static async Task SendSmtpAsync(IConfiguration cfg, MailMessage mail, CancellationToken ct)
    {
        using var smtp = new SmtpClient(cfg["MAIL_SMTP_HOST"], int.Parse(cfg["MAIL_SMTP_PORT"]!, CultureInfo.InvariantCulture))
        {
            EnableSsl = true,
            Credentials = new NetworkCredential(cfg["MAIL_SMTP_USER"], cfg["MAIL_SMTP_PASSWORD"]),
        };
        await smtp.SendMailAsync(mail, ct);
    }

    /// <summary>`btnPrint_Click` (:2414) và tệp đại lý phải ký trước khi gọi dlr-approve.</summary>
    public static void MapDms40DealerContractFileEndpoints(this WebApplication app)
    {
        app.MapGet("/api/sales/dms40-dealer-contracts/{no}/print", async (string no, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            var (c, denied) = await FindAsync(db, t.OrgId, user, no);
            if (c == null) return denied!;
            var (pdf, error) = await Dms40DealerContractPdf.CreateAsync(db, t.OrgId, c);
            return pdf == null
                ? Results.BadRequest(new { error = "ErrHTC.ContractDealerContractGetReport", message = error })
                : Results.File(pdf, MediaTypeNames.Application.Pdf, Dms40DealerContractPdf.FileName(c.DlrCtrNo));
        }).RequireAuthorization();

        app.MapPost("/api/sales/dms40-dealer-contracts/{no}/dlr-sign-file", async (string no, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            var (c, denied) = await FindAsync(db, t.OrgId, user, no);
            if (c == null) return denied!;
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var (file, code, error) = await PrepareAsync(db, t.OrgId, c, who, DateTime.Now);
            return file == null
                ? Results.BadRequest(new { error = code, message = error })
                : Results.File(file.Content!, MediaTypeNames.Application.Pdf, file.FileName);
        }).RequireAuthorization();
    }

    private static async Task<(DmsDealerContract? Contract, IResult? Denied)> FindAsync(AppDbContext db, Guid orgId, ClaimsPrincipal user, string no)
    {
        var key = no.Trim().ToUpperInvariant();
        var c = await db.DmsDealerContracts.AsNoTracking().FirstOrDefaultAsync(x => x.OrgId == orgId && x.DlrCtrNo.ToUpper() == key);
        if (c == null) return (null, Results.NotFound(new { error = Fn + "CheckDB_CT_DealerContractNotFound", dlrCtrNo = key }));
        var denied = await SalesScopeHelper.CheckDealerAccessAsync(user, db, orgId, c.DealerCode);
        return denied == null ? (c, null) : (null, denied);
    }
}

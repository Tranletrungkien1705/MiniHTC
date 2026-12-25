using System.Globalization;
using System.Net;
using System.Net.Mail;
using ClosedXML.Excel;
using Microsoft.EntityFrameworkCore;
using MiniHTC.Data;
using MiniHTC.Models;
using MiniHTC.Modules.Legacy;

namespace MiniHTC.Services;

/// <summary>Xe còn thiếu tiền cọc theo phụ lục hợp đồng.</summary>
public sealed record DebtDepositRow(string? BankCodeMD, string DealerCode, string? DealerName, string? DlrCtrNo, string SOCode, DateTime? ApprovedDate,
    string CarId, string? VIN, string? ModelCode, string? SpecDescription, decimal? UnitPriceInit, decimal UnitPriceActual, decimal TotalTTCoc,
    decimal AmountTotal, decimal DutyCompletedPercent, decimal TTCocThieu, DateTime? DepositDutyEndDate, DateTime? GrtEndDate);

/// <summary>Xe còn tiền bảo lãnh chưa thanh toán.</summary>
public sealed record DebtGuaranteeRow(string BankCodeMD, string DealerCode, string? DealerName, string? DlrCtrNo, string SOCode, DateTime? ApprovedDate,
    string CarId, string? VIN, string? ModelCode, string? SpecDescription, decimal? UnitPriceInit, decimal? UnitPriceActual, string GuaranteeNo,
    string BankCode, string BankGuaranteeNo, string GuaranteeType, DateTime? MortageEndDate, DateTime? DateStart, decimal GuaranteeValue,
    decimal PaidForGuarantee, decimal Remain, DateTime? DateEnd);

public sealed record DebtReminderResult(int Status, string? Error, int MailsSent, int DepositRows, int GuaranteeRows);

/// <summary>
/// Job nhắc nợ thanh toán — `AutoSendMailNhacThanhToanNo` (2010.HTC `zTemp.Report.cs:2074-3740`, truy vấn
/// `CommonSQLQuery.mySql_AutoSendMailNhacThanhToanNo_20251104`): mỗi đại lý còn nợ một thư, mỗi cặp (đại lý, ngân hàng bảo lãnh) một thư,
/// kèm Excel hai trang cọc và bảo lãnh. Cấu hình: MAIL_SMTP_HOST, MAIL_SMTP_PORT, MAIL_SMTP_USER, MAIL_SMTP_PASSWORD, MAIL_FROM,
/// MAIL_CC_TAICHINH, MAIL_CC_KETOANCONGNO; mẫu thư mã JOBNHACNOTHANHTOAN ở màn mẫu email.
/// </summary>
public static class DebtReminderMailJob
{
    public const string TemplateCode = "JOBNHACNOTHANHTOAN";
    private static readonly string[] ExcludedDealers = ["HTC", "HTCV", "VU005", "VU008", "HTC.PUBLIC", "HTV"];

    private sealed record Mail(string DealerCode, List<string> To, string SubjectName, string BodyNameHtml, string FileName, List<DebtDepositRow> Deposits, List<DebtGuaranteeRow> Guarantees);

    /// <param name="send">Cách gửi một thư; để trống thì gửi SMTP theo cấu hình.</param>
    public static async Task<DebtReminderResult> RunAsync(AppDbContext db, Guid orgId, string who, IConfiguration cfg, DateTime? at = null, Func<MailMessage, Task>? send = null)
    {
        var now = at ?? DateTime.Now;
        var (deposits, guarantees) = await LoadAsync(db, orgId, now.Date);
        var sent = 0;
        DebtReminderResult Done(int status, string? error) => new(status, error, sent, deposits.Count, guarantees.Count);
        if (deposits.Count == 0 && guarantees.Count == 0) return Done(200, null);

        string[] keys = ["MAIL_SMTP_HOST", "MAIL_SMTP_PORT", "MAIL_SMTP_USER", "MAIL_SMTP_PASSWORD", "MAIL_FROM", "MAIL_CC_TAICHINH", "MAIL_CC_KETOANCONGNO"];
        var missing = keys.Where(k => string.IsNullOrWhiteSpace(cfg[k])).ToList();
        if (missing.Count > 0) return Done(503, $"Chưa cấu hình gửi mail ({string.Join(", ", missing)}) — chưa gửi thư nhắc nợ nào.");
        if (!int.TryParse(cfg["MAIL_SMTP_PORT"], out var port)) return Done(503, "MAIL_SMTP_PORT phải là số — chưa gửi thư nhắc nợ nào.");
        var template = await db.EmailTemplates.AsNoTracking().FirstOrDefaultAsync(t => t.OrgId == orgId && t.TempIDEmail == TemplateCode && t.IsActive == "1");
        if (template is null) return Done(400, $"Chưa khai báo mẫu email {TemplateCode} — chưa gửi thư nhắc nợ nào.");

        List<Mail> mails;
        List<string> cc = [cfg["MAIL_CC_TAICHINH"]!.Trim(), cfg["MAIL_CC_KETOANCONGNO"]!.Trim()];
        try
        {
            mails = await BuildMailsAsync(db, orgId, now, deposits, guarantees);
            // Kiểm hết địa chỉ trước khi gửi thư đầu tiên, để không gửi dở dang vì dữ liệu sai.
            var bad = mails.SelectMany(m => m.To).Concat(cc).Append(cfg["MAIL_FROM"]!).FirstOrDefault(a => !MailAddress.TryCreate(a, out _));
            if (bad is not null) return Done(400, $"Địa chỉ email '{bad}' không hợp lệ — chưa gửi thư nhắc nợ nào.");
        }
        catch (Dms40SoAutoStop ex) { return Done(ex.Status, ex.Message); }

        SmtpClient? smtp = null;
        if (send is null)
        {
            smtp = new SmtpClient(cfg["MAIL_SMTP_HOST"]!.Trim(), port) { EnableSsl = true, Credentials = new NetworkCredential(cfg["MAIL_SMTP_USER"], cfg["MAIL_SMTP_PASSWORD"]) };
            send = smtp.SendMailAsync;
        }
        using (smtp)
        {
            for (var i = 0; i < mails.Count; i++)
            {
                var m = mails[i];
                var (subject, body) = Fill(template.TempSubject ?? "", template.TempBody, m, now);
                var excel = BuildExcel(m.Deposits, m.Guarantees);
                try
                {
                    using var msg = new MailMessage { From = new MailAddress(cfg["MAIL_FROM"]!.Trim()), Subject = subject, Body = body, IsBodyHtml = true };
                    m.To.ForEach(a => msg.To.Add(new MailAddress(a)));
                    cc.ForEach(a => msg.CC.Add(new MailAddress(a)));
                    msg.Attachments.Add(new Attachment(new MemoryStream(excel), m.FileName, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet"));
                    await send(msg);
                }
                catch (Exception ex) when (ex is SmtpException or InvalidOperationException or ArgumentException or FormatException)
                {
                    return Done(502, $"Gửi thư nhắc nợ cho đại lý {m.DealerCode} không thành công — đã gửi {sent}/{mails.Count} thư.");
                }
                // Ghi ngay sau từng thư: thư đã đi thì phải còn dấu vết dù thư sau lỗi.
                Record(db, orgId, who, now, $"NHACNO{now:yyMMddHHmmss}{i + 1:000}", m, cc, subject, body, excel, cfg["MAIL_FROM"]!.Trim());
                await db.SaveChangesAsync();
                sent++;
            }
        }
        return Done(200, null);
    }

    /// <summary>Danh sách xe thiếu cọc và xe còn nợ bảo lãnh, tính tới hạn còn 3 ngày trở xuống hoặc đã quá hạn.</summary>
    public static async Task<(List<DebtDepositRow> Deposits, List<DebtGuaranteeRow> Guarantees)> LoadAsync(AppDbContext db, Guid orgId, DateTime today)
    {
        var yearAgo = today.AddYears(-1);
        var dealers = (await db.Dealers.AsNoTracking().Where(d => d.OrgId == orgId).ToListAsync()).GroupBy(d => Up(d.DealerCode)).ToDictionary(g => g.Key, g => g.First());
        var orderLines = (await (from l in db.SalesOrderLines
                                 join o in db.SalesOrders on l.SalesOrderId equals o.Id
                                 where l.OrgId == orgId && o.OrgId == orgId && l.ApprovedDate >= yearAgo && o.Status != "C" && o.Status != "R"
                                 select new { o.SoCode, o.DealerCode, l.ModelCode, l.SpecCode, l.ColorCode, l.ApprovedDate, l.DepositDutyEndDate, l.GrtEndDate }).ToListAsync())
            .Where(x => !ExcludedDealers.Contains(Up(x.DealerCode)) && dealers.GetValueOrDefault(Up(x.DealerCode))?.SalesManagerEmail is not null)
            .GroupBy(x => (Up(x.SoCode), Up(x.ModelCode), Up(x.SpecCode), Up(x.ColorCode))).ToDictionary(g => g.Key, g => g.First());

        // Thiếu RootSpec (xe tạo từ trước) thì so theo SpecCode.
        var cars = (await db.CarVinMasters.AsNoTracking().Where(c => c.OrgId == orgId && c.FlagActive == "1" && c.CarId != null && c.SOCode != null).ToListAsync())
            .Select(c => (Car: c, Line: orderLines.GetValueOrDefault((Up(c.SOCode), Up(c.ModelCode), Up(string.IsNullOrWhiteSpace(c.RootSpec) ? c.SpecCode : c.RootSpec), Up(c.ColorCode)))))
            .Where(x => x.Line is not null && dealers.GetValueOrDefault(Up(x.Car.DealerCode))?.FlagTCG == "0").DistinctBy(x => x.Car.CarId).ToList();
        if (cars.Count == 0) return ([], []);
        var carIds = cars.Select(x => x.Car.CarId!).ToList();

        var contracts = (await db.DmsDealerContracts.AsNoTracking().Where(c => c.OrgId == orgId && c.DlrCtrStatus == "S").ToListAsync())
            .GroupBy(c => Up(c.DlrCtrNo)).ToDictionary(g => g.Key, g => g.First());
        var banks = (await db.MstBanks.AsNoTracking().Where(b => b.OrgId == orgId && b.PICEmail != null).Select(b => b.BankCode).ToListAsync()).Select(Up).ToHashSet();
        var specs = (await db.CarSpecs.AsNoTracking().Where(s => s.OrgId == orgId).Select(s => new { s.SpecCode, s.SpecDesc }).ToListAsync())
            .GroupBy(s => Up(s.SpecCode)).ToDictionary(g => g.Key, g => g.First().SpecDesc);
        var paid = (await (from d in db.PmtPaymentDetails
                           join p in db.PmtPayments on d.PaymentNo equals p.PaymentNo
                           where d.OrgId == orgId && p.OrgId == orgId && d.CarId != null && carIds.Contains(d.CarId) && (p.PaymentStatus == "A" || p.PaymentStatus == "F")
                           select new { d.CarId, d.GuaranteeNo, d.Amount, p.PaymentStatus }).ToListAsync()).ToLookup(x => x.CarId!);

        var deposits = new List<DebtDepositRow>();
        foreach (var (car, line) in cars)
        {
            var contract = contracts.GetValueOrDefault(Up(car.DlrCtrNo));
            var percent = contract?.DepositPercent ?? 0m;
            var amount = paid[car.CarId!].Sum(x => x.Amount ?? 0m);
            // Giá cuối cùng trống hoặc 0 thì nguồn không tính được % nên không vào danh sách.
            if (car.UnitPriceActual is not decimal price || price == 0m || line!.DepositDutyEndDate is not DateTime due) continue;
            var done = amount / price * 100m;
            if ((today - due.Date).Days < -3 || done >= percent) continue;
            var duty = price / 100m * percent;
            deposits.Add(new(contract?.BankCodeMD, car.DealerCode!, dealers.GetValueOrDefault(Up(car.DealerCode))?.DealerName, car.DlrCtrNo, car.SOCode!, line.ApprovedDate,
                car.CarId!, car.VIN, car.ModelCode, specs.GetValueOrDefault(Up(line.SpecCode)), car.UnitPriceInit, price, duty, amount, done, duty - amount, due, line.GrtEndDate));
        }

        var carByVin = cars.Where(x => !string.IsNullOrWhiteSpace(x.Car.VIN)).GroupBy(x => x.Car.VIN).ToDictionary(g => g.Key, g => g.First().Car.CarId!);
        var lineByCar = cars.ToDictionary(x => x.Car.CarId!);
        var guarantees = new List<DebtGuaranteeRow>();
        foreach (var x in await (from d in db.BankGuaranteeDtls
                                 join g in db.BankGuarantees on d.GuaranteeId equals g.Id
                                 where d.OrgId == orgId && g.OrgId == orgId && d.DateStart != null && d.DateEnd != null
                                       && (d.GuaranteeDetailStatus == "A" || d.GuaranteeDetailStatus == "F") && (g.Status == "A" || g.Status == "F")
                                 select new { d.CarId, d.VIN, d.DateStart, d.DateEnd, d.GrtValue, g.GuaranteeNo, g.BankCode, g.BankGuaranteeNo, g.GuaranteeType }).ToListAsync())
        {
            // Dòng bảo lãnh của Mini có thể chỉ ghi VIN.
            var carId = string.IsNullOrWhiteSpace(x.CarId) ? carByVin.GetValueOrDefault(x.VIN) : x.CarId;
            if (carId is null || !lineByCar.TryGetValue(carId, out var found)) continue;
            var (car, line) = found;
            var contract = contracts.GetValueOrDefault(Up(car.DlrCtrNo));
            if (string.IsNullOrWhiteSpace(contract?.BankCodeMD) || !banks.Contains(Up(contract.BankCodeMD))) continue;
            var amount = paid[carId].Where(p => p.PaymentStatus == "F" && !string.IsNullOrWhiteSpace(p.GuaranteeNo)).Sum(p => p.Amount ?? 0m);
            if ((today - x.DateEnd!.Value.Date).Days < -3 || x.GrtValue - amount <= 0m) continue;
            guarantees.Add(new(contract.BankCodeMD, car.DealerCode!, dealers.GetValueOrDefault(Up(car.DealerCode))?.DealerName, car.DlrCtrNo, car.SOCode!, line!.ApprovedDate,
                carId, car.VIN, car.ModelCode, specs.GetValueOrDefault(Up(car.SpecCode)), car.UnitPriceInit, car.UnitPriceActual, x.GuaranteeNo, x.BankCode, x.BankGuaranteeNo,
                x.GuaranteeType, car.MortageEndDate, x.DateStart, x.GrtValue, amount, x.GrtValue - amount, x.DateEnd));
        }
        return (deposits, guarantees);
    }

    private static async Task<List<Mail>> BuildMailsAsync(AppDbContext db, Guid orgId, DateTime now, List<DebtDepositRow> deposits, List<DebtGuaranteeRow> guarantees)
    {
        var dealers = await db.Dealers.AsNoTracking().Where(d => d.OrgId == orgId && d.FlagActive == "1").OrderBy(d => d.DealerCode).ToListAsync();
        var banks = (await db.MstBanks.AsNoTracking().Where(b => b.OrgId == orgId).ToListAsync()).GroupBy(b => Up(b.BankCode)).ToDictionary(g => g.Key, g => g.First());
        var stamp = now.ToString("_yyyyMMddHHmmss", CultureInfo.InvariantCulture);
        List<Mail> toDealers = [], toBanks = [];
        foreach (var d in dealers)
        {
            var dep = deposits.Where(x => Up(x.DealerCode) == Up(d.DealerCode)).ToList();
            var grt = guarantees.Where(x => Up(x.DealerCode) == Up(d.DealerCode)).ToList();
            if (dep.Count + grt.Count == 0) continue;
            var to = Split(d.SalesManagerEmail);
            if (to.Count == 0) throw new Dms40SoAutoStop(400, $"Đại lý {d.DealerCode} chưa có email trưởng phòng bán hàng — chưa gửi thư nhắc nợ nào.");
            var company = WebUtility.HtmlEncode(d.CompanyName ?? "");
            toDealers.Add(new(d.DealerCode, to, d.DealerName, company, d.DealerCode + stamp + ".xlsx", dep, grt));

            // Thư ngân hàng: chỉ xe có nợ bảo lãnh; trang cọc lấy đúng các xe đó.
            foreach (var g in grt.GroupBy(x => Up(x.BankCodeMD)))
            {
                var bank = banks[g.Key];
                var pic = Split(bank.PICEmail);
                if (pic.Count == 0) throw new Dms40SoAutoStop(400, $"Ngân hàng {bank.BankCode} chưa có email người phụ trách — chưa gửi thư nhắc nợ nào.");
                var ids = g.Select(x => x.CarId).ToHashSet();
                toBanks.Add(new(d.DealerCode, [.. to, .. pic], $"{bank.BankName} - {d.DealerName}", $"{company}<br />- {WebUtility.HtmlEncode(bank.BankName ?? "")}",
                    $"{d.DealerCode}_{bank.BankCode}{stamp}.xlsx", dep.Where(x => ids.Contains(x.CarId)).ToList(), g.ToList()));
            }
        }
        return [.. toDealers, .. toBanks];
    }

    private static (string Subject, string Body) Fill(string subject, string body, Mail m, DateTime now)
    {
        static string N(decimal v) => v.ToString("N0", CultureInfo.InvariantCulture);
        static string Codes(IEnumerable<string> xs) => WebUtility.HtmlEncode(string.Join(", ", xs.Where(x => x != "").Distinct()));
        decimal Dep(Func<int, bool> when) => m.Deposits.Where(x => x.DepositDutyEndDate is DateTime d && when(d.Date.CompareTo(now.Date))).Sum(x => x.TTCocThieu);
        decimal Grt(Func<int, bool> when) => m.Guarantees.Where(x => x.DateEnd is DateTime d && when(d.Date.CompareTo(now.Date))).Sum(x => x.Remain);
        // Khóa dài thay trước để @strDate không ăn vào phần đầu khóa khác.
        var values = new Dictionary<string, string>
        {
            ["@strBodyName"] = m.BodyNameHtml, ["@strDate"] = now.ToString("dd"), ["@strMonth"] = now.ToString("MM"), ["@strYear"] = now.ToString("yyyy"),
            ["@strSOCodeList"] = Codes(m.Deposits.Select(x => x.SOCode)), ["@strTongTTCocThieu"] = N(m.Deposits.Sum(x => x.TTCocThieu)),
            ["@strTongQuaHanTT"] = N(Dep(c => c < 0)), ["@strTongDenHanTT"] = N(Dep(c => c == 0)), ["@strTongSapDenHanTT"] = N(Dep(c => c > 0)),
            ["@strGuaranteeNoList"] = Codes(m.Guarantees.Select(x => x.BankGuaranteeNo)), ["@strTongBLPhaiTT"] = N(m.Guarantees.Sum(x => x.Remain)),
            ["@strTongQuaHanBL"] = N(Grt(c => c < 0)), ["@strTongDenHanBL"] = N(Grt(c => c == 0)), ["@strTongSapDenHanBL"] = N(Grt(c => c > 0)),
        };
        foreach (var (key, value) in values.OrderByDescending(v => v.Key.Length)) body = body.Replace(key, value);
        return (subject.Replace("@strSubjectName", m.SubjectName).Replace("@strdatetime", now.ToString("yyyy-MM-dd")), body);
    }

    private static byte[] BuildExcel(List<DebtDepositRow> deposits, List<DebtGuaranteeRow> guarantees)
    {
        string[] common = ["Ngân hàng bảo lãnh (theo PLHĐ)", "Mã Đại lý", "Tên Đại lý", "Số PLHĐ", "Số đơn hàng", "Ngày xác nhận đơn hàng", "Mã xe", "VIN", "Mã model", "Mô tả xe", "Giá xe", "Giá cuối cùng"];
        using var wb = new XLWorkbook();
        Sheet("ThanhToanCoc", [.. common, "Tiền cọc phải thanh toán", "Tiền cọc đã TT", "% TT cọc đã TT", "Tiền cọc còn phải thanh toán", "Ngày hết hạn thanh toán cọc", "Ngày hết hạn phát hành bảo lãnh"],
            deposits.Select(x => new object?[] { x.BankCodeMD, x.DealerCode, x.DealerName, x.DlrCtrNo, x.SOCode, x.ApprovedDate, x.CarId, x.VIN, x.ModelCode, x.SpecDescription, x.UnitPriceInit, x.UnitPriceActual,
                x.TotalTTCoc, x.AmountTotal, x.DutyCompletedPercent, x.TTCocThieu, x.DepositDutyEndDate, x.GrtEndDate }));
        Sheet("ThanhToanBaoLanh", [.. common, "Số bảo lãnh", "Ngân hàng", "Loại BL", "Ngày giao giấy tờ", "Ngày hiệu lực", "Giá trị bảo lãnh", "Tổng tiền đã TT (lq tới BL)", "ST BL chưa TT", "Ngày kết thúc"],
            guarantees.Select(x => new object?[] { x.BankCodeMD, x.DealerCode, x.DealerName, x.DlrCtrNo, x.SOCode, x.ApprovedDate, x.CarId, x.VIN, x.ModelCode, x.SpecDescription, x.UnitPriceInit, x.UnitPriceActual,
                x.GuaranteeNo, x.BankCode, x.GuaranteeType, x.MortageEndDate, x.DateStart, x.GuaranteeValue, x.PaidForGuarantee, x.Remain, x.DateEnd }));
        using var ms = new MemoryStream();
        wb.SaveAs(ms);
        return ms.ToArray();

        void Sheet(string name, string[] captions, IEnumerable<object?[]> rows)
        {
            var ws = wb.Worksheets.Add(name);
            for (var c = 0; c < captions.Length; c++) ws.Cell(1, c + 1).Value = captions[c];
            ws.Row(1).Style.Font.Bold = true;
            var r = 2;
            foreach (var row in rows)
            {
                for (var c = 0; c < row.Length; c++)
                {
                    var cell = ws.Cell(r, c + 1);
                    if (row[c] is decimal n) cell.Value = (double)n;
                    else if (row[c] is DateTime d) cell.Value = d.ToString("yyyy-MM-dd");
                    else if (row[c] is string text) cell.Value = text;
                }
                r++;
            }
        }
    }

    private static void Record(AppDbContext db, Guid orgId, string who, DateTime now, string batchNo, Mail m, List<string> cc, string subject, string body, byte[] excel, string from)
    {
        db.EmailBatches.Add(new EmailBatch
        {
            OrgId = orgId, BatchNo = batchNo, DealerCode = m.DealerCode, ConfigCode = TemplateCode, TEmailCode = TemplateCode, EffectDate = now.Date, SendBy = who,
            AttachmentName = m.FileName, Attachment = excel, BatchStatus = "A", CreatedAt = now, LogLUDateTime = now, LogLUBy = who,
        });
        db.EmailBatchCcs.AddRange(cc.Distinct().Select(a => new EmailBatchCc { OrgId = orgId, BatchNo = batchNo, EmailCode = a, BatchStatusCC = "A", LogLUDateTime = now, LogLUBy = who }));
        db.EmailSends.AddRange(m.To.Distinct().Select(a => new EmailSend
        {
            OrgId = orgId, BatchNo = batchNo, Email = a, Subject = subject, Body = body, Status = "1", FromAddress = from, IsAuto = "1",
            DealerCode = m.DealerCode, FileAttachment = m.FileName, UserName = who, AutoTempId = TemplateCode, SendDate = now,
        }));
    }

    private static List<string> Split(string? emails) => (emails ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();

    private static string Up(string? s) => (s ?? "").Trim().ToUpperInvariant();
}

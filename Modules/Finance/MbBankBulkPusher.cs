using System.Collections.Concurrent;
using System.Data;
using System.Data.Common;
using System.Globalization;
using System.Security;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using System.Xml.Serialization;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using MiniHTC.Data;
using MiniHTC.Models;

namespace MiniHTC.Services;

/// <summary>Kết quả đẩy lô: <see cref="Error"/> null là MB Bank đã nhận lô <see cref="BulkInfo"/>.</summary>
public sealed record MbBankPushResult(int Status, string? ErrorCode, string? Error, string? BulkInfo);

/// <summary>
/// Đẩy lô thanh toán sang MB Bank theo `MBBank_MakeBulkPayment_v2_1` (BizHTC.MBBank.cs:3981-4640) và các chặn của
/// màn gọi nó (FrmMngPM.cs:1650-1770). Số tiền, tài khoản, nội dung luôn lấy từ phiếu đã lưu, không lấy từ yêu cầu.
/// Địa chỉ và tài khoản cổng đọc từ cấu hình `MBBANK_WS_URL`, `MBBANK_WS_GW_USER`, `MBBANK_WS_GW_PASSWORD`.
/// </summary>
public static class MbBankBulkPusher
{
    private const string Fn = "ErrHTC.MBBank_MakeBulkPayment_v2_1";
    private const string LogFunction = "MakeBulkPayment_v2_1";
    private const string Method = "MBBank_MakeBulkPayment_v2_1_ForDMS";
    private const string SoapNs = "http://schemas.xmlsoap.org/soap/envelope/";
    private const string XsiNs = "http://www.w3.org/2001/XMLSchema-instance";
    private const string XsdNs = "http://www.w3.org/2001/XMLSchema";
    private const string WsNs = "http://tempuri.org/";

    // shortcut: chỉ chặn bấm đôi trong một tiến trình, chạy nhiều bản app thì chuyển sang khóa ở cơ sở dữ liệu.
    private static readonly ConcurrentDictionary<string, byte> InFlight = new(StringComparer.OrdinalIgnoreCase);

    private sealed class PushStop(int status, string code, string message) : Exception(message)
    {
        public int Status => status;
        public string Code => code;
    }

    private sealed record Line(
        string Id, string PaymentNo, string TransferType, string CreditAccount, string DealerCode, string CustomerName,
        decimal Amount, string BenBankCode, string Description, string BankCodeReceive);

    public static async Task EnsureColumnsAsync(DbConnection conn, bool isPg)
    {
        await FinanceModuleEndpoints.EnsureColumnAsync(conn, isPg, "Fin_Pmt_Payment", "PmtBakingStatus", "TEXT NOT NULL DEFAULT '0'");
        await FinanceModuleEndpoints.EnsureColumnAsync(conn, isPg, "Fin_Pmt_Payment", "BulkInfo", "TEXT NULL");
        await FinanceModuleEndpoints.EnsureColumnAsync(conn, isPg, "Fin_Pmt_Payment", "BulkDetailId", "TEXT NULL");
        await FinanceModuleEndpoints.EnsureColumnAsync(conn, isPg, "Fin_Pmt_Payment", "TransferType", "TEXT NULL");
        await FinanceModuleEndpoints.EnsureColumnAsync(conn, isPg, "Fin_EBank_MBBankBulkItem", "TransferType", "TEXT NULL");
    }

    /// <param name="ownDealer">Đại lý của người đang đăng nhập; null là không xác định được, luôn bị chặn.</param>
    public static async Task<MbBankPushResult> PushAsync(
        AppDbContext db, Guid orgId, string actor, string? ownDealer, FinMbBankBulkPaymentDto dto, HttpClient http, IConfiguration cfg)
    {
        var held = new List<string>();
        try
        {
            if (new[] { dto.CorpIdEbanking, dto.UserNameEbanking, dto.PasswordEbanking, dto.SessionId }.Any(string.IsNullOrWhiteSpace))
                throw new PushStop(400, Fn, "Đẩy lệnh bị hủy do chưa đăng nhập tài khoản Ngân hàng (thiếu CorpId/UserName/Password/SessionId)!");

            foreach (var no in PaymentNos(dto))
            {
                if (!InFlight.TryAdd(no, 0))
                    throw new PushStop(409, Fn, $"Thanh toán '{no}' đang được đẩy lệnh hoặc bị lặp trong danh sách.");
                held.Add(no);
            }
            return await PushCoreAsync(db, orgId, actor, ownDealer, dto, held, http, cfg);
        }
        catch (PushStop ex) { return new(ex.Status, ex.Code, ex.Message, null); }
        finally { foreach (var no in held) InFlight.TryRemove(no, out _); }
    }

    private static List<string> PaymentNos(FinMbBankBulkPaymentDto dto)
    {
        IEnumerable<string?> raw = dto.Payments is { Count: > 0 }
            ? dto.Payments.Select(p => p.PaymentNo)
            : (dto.Lines ?? "").Split(new[] { ',', ';', ' ', '\t', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
        var nos = raw.Select(x => (x ?? "").Trim()).ToList();
        if (nos.Count == 0)
            throw new PushStop(400, Fn + "_Input_PaymentTblInvalid", "Chưa có thanh toán nào được chọn!");
        if (nos.Contains(""))
            throw new PushStop(400, Fn + "_Input_PaymentTbl_PaymentNoInvalid", "Số phiếu thanh toán (PaymentNo) không được để trống.");
        return nos;
    }

    private static async Task<MbBankPushResult> PushCoreAsync(
        AppDbContext db, Guid orgId, string actor, string? ownDealer, FinMbBankBulkPaymentDto dto, List<string> nos, HttpClient http, IConfiguration cfg)
    {
        var conn = await FinanceModuleEndpoints.OpenConnAsync(db);
        var rows = await LoadAndCheckAsync(conn, nos, ownDealer, dto.ConfirmRepush?.Trim() == "1");

        var (gwUser, gwPassword) = (cfg["MBBANK_WS_GW_USER"], cfg["MBBANK_WS_GW_PASSWORD"]);
        if (!Uri.TryCreate(cfg["MBBANK_WS_URL"]?.Trim(), UriKind.Absolute, out var url) || (url.Scheme != "https" && url.Scheme != "http")
            || string.IsNullOrWhiteSpace(gwUser) || string.IsNullOrWhiteSpace(gwPassword))
            throw new PushStop(503, "ErrHTC.CmSys_WebServicesOutSide",
                "Chưa cấu hình kết nối MB Bank (MBBANK_WS_URL, MBBANK_WS_GW_USER, MBBANK_WS_GW_PASSWORD) — chưa đẩy lệnh nào.");

        // Ghi nhật ký trước khi gọi: Id của nó là số thứ tự lô, và còn dấu vết nếu mất kết nối giữa chừng.
        var now = DateTime.Now;
        var log = new OsMBankLog
        {
            OrgId = orgId, Functionname = LogFunction, RQ = "PaymentNo: " + string.Join(", ", nos),
            RS = "Chưa có phản hồi", LogLUDateTime = now, LogLUBy = actor,
        };
        db.OsMBankLogs.Add(log);
        await db.SaveChangesAsync();
        var bulkInfo = $"{now:yyMM}{log.Id % 100000:00000}"; // Seq_Common_MyGet(BULKINFO): yyMM + 5 số, quay vòng 100000
        log.BulkInfo = bulkInfo;
        await db.SaveChangesAsync();

        var lines = rows.Select((r, i) => ToLine(r, $"{bulkInfo}{i}")).ToList();
        var debitAccount = FinanceModuleEndpoints.S(rows[0], "BankAccountSend").Trim();

        var body = BuildEnvelope(gwUser.Trim(), gwPassword.Trim(), actor, now, bulkInfo, debitAccount, dto, lines);
        var reply = "";
        Dictionary<string, List<Dictionary<string, string>>>? tables = null;
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Post, url) { Content = new StringContent(body, Encoding.UTF8, "text/xml") };
            req.Headers.Add("SOAPAction", $"\"{WsNs}{Method}\"");
            using var res = await http.SendAsync(req);
            reply = await res.Content.ReadAsStringAsync();
            tables = ParseReply(reply);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException or XmlException or InvalidOperationException) { }

        string Redact(string s) => new[] { dto.PasswordEbanking!, dto.SessionId!, gwPassword! }.Select(x => x.Trim())
            .Aggregate(s, (acc, x) => acc.Replace(x, "***").Replace(SecurityElement.Escape(x)!, "***"));

        var errorCode = First(tables, "c_K_DT_SysInfo")?.GetValueOrDefault("ErrorCode");
        if (errorCode != "0")
        {
            log.RS = reply == "" ? "Không nhận được phản hồi" : Redact(reply);
            await db.SaveChangesAsync();
            if (string.IsNullOrEmpty(errorCode))
                throw new PushStop(502, "ErrHTC.CmSys_WebServicesOutSide",
                    $"Chưa nhận được xác nhận của MB Bank cho lô {bulkInfo}. Kiểm tra lô này trên MB E-Banking trước khi đẩy lại.");
            var desc = tables!.GetValueOrDefault("c_K_DT_SysError")?
                .FirstOrDefault(r => r.GetValueOrDefault("PCode") == "Check.OutSite.MBBank.ErrorDesc")?.GetValueOrDefault("PVal");
            throw new PushStop(502, "ErrHTC.CmSys_WebServicesOutSide",
                Redact($"MB Bank báo lỗi khi nhận lô {bulkInfo}: {errorCode}{(string.IsNullOrWhiteSpace(desc) ? "" : " - " + desc)}"));
        }

        if (First(tables, "dt_Output") is { } output)
            (log.RQ, log.RS) = (Redact(output.GetValueOrDefault("RQ") ?? ""), Redact(output.GetValueOrDefault("RS") ?? ""));
        else
            log.RS = Redact(reply);

        try { await SavePushedAsync(db, dto, rows, lines, bulkInfo, debitAccount, actor, now); }
        catch (Exception ex) when (ex is DbException or DbUpdateException)
        {
            throw new PushStop(500, Fn, $"MB Bank ĐÃ NHẬN lô {bulkInfo} nhưng chưa lưu được trạng thái. Không đẩy lại, báo quản trị viên đối soát.");
        }
        return new(200, null, null, bulkInfo);
    }

    private static async Task<List<Dictionary<string, object?>>> LoadAndCheckAsync(DbConnection conn, List<string> nos, string? ownDealer, bool confirmRepush)
    {
        var rows = new List<Dictionary<string, object?>>();
        foreach (var no in nos)
        {
            rows.Add(await FinanceModuleEndpoints.QuerySingleAsync(conn, @"
                SELECT p.PaymentNo, p.DealerCode, p.PaymentStatus, p.BankCodeSend, p.BankAccountSend, p.BankCodeReceive,
                       p.BankAccountReceive, p.TotalAmount, p.Remark, p.TransferType, p.PmtBakingStatus,
                       bs.BankCodeParent AS SendParent, bs.BankBUPattern AS SendPattern,
                       br.BankBUPattern AS ReceivePattern, br.BenBankCode AS BenBankCode,
                       a.AccountName AS CustomerName, a.DealerCode AS ReceiveDealer
                FROM Fin_Pmt_Payment p
                LEFT JOIN Fin_Mst_Bank bs ON bs.BankCode = p.BankCodeSend
                LEFT JOIN Fin_Mst_Bank br ON br.BankCode = p.BankCodeReceive
                LEFT JOIN Fin_Mst_BankAccount a ON a.AccountNo = p.BankAccountReceive AND a.BankCode = p.BankCodeReceive
                WHERE p.PaymentNo = @p", ("@p", no))
                ?? throw new PushStop(404, "ErrHTC.CommonAppData_PaymentPaymentNotFound", $"Không tìm thấy phiếu thanh toán '{no}'."));
        }

        string S(Dictionary<string, object?> r, string key) => FinanceModuleEndpoints.S(r, key).Trim();

        // Kiểm đại lý trước để không lộ thông tin phiếu của đại lý khác qua thông báo lỗi.
        if (string.IsNullOrWhiteSpace(ownDealer) || rows.Any(r => !string.Equals(S(r, "DealerCode"), ownDealer.Trim(), StringComparison.OrdinalIgnoreCase)))
            throw new PushStop(403, Fn, "Không thể đẩy lệnh thanh toán của đại lý khác!");

        foreach (var r in rows)
        {
            if (S(r, "SendParent") != "MB.HO" || !IsMb(S(r, "SendPattern")))
                throw new PushStop(400, Fn + "_InvalidBankCodeSend",
                    $"Thanh toán {S(r, "PaymentNo")} có ngân hàng gửi '{S(r, "BankCodeSend")}' chưa hỗ trợ đẩy lệnh sang MB E-Banking (danh mục ngân hàng phải có BankCodeParent 'MB.HO' và BankBUPattern bắt đầu bằng 'ALL.MB.HO').");
            if (S(r, "PaymentStatus") != "P")
                throw new PushStop(400, Fn, $"'Trạng thái TT' của thanh toán '{S(r, "PaymentNo")}' không hợp lệ (yêu cầu 'P', hiện tại '{S(r, "PaymentStatus")}').");
        }
        if (rows.Select(r => S(r, "BankCodeSend")).Distinct().Count() > 1)
            throw new PushStop(400, Fn + "_InvalidBankCodeSend", "Các thanh toán không cùng 'NH gửi' (BankCodeSend)!");
        if (rows.Select(r => S(r, "BankAccountSend")).Distinct().Count() > 1)
            throw new PushStop(400, Fn + "_InvalidBankCodeSend", "Các thanh toán không cùng 'Số TK gửi' (BankAccountSend)!");

        if (!confirmRepush && rows.FirstOrDefault(r => S(r, "PmtBakingStatus") == "1") is { } pushed)
            throw new PushStop(409, Fn, $"Thanh toán '{S(pushed, "PaymentNo")}' đã được đẩy lệnh! Muốn đẩy lại thì xác nhận (ConfirmRepush = '1').");
        return rows;
    }

    private static bool IsMb(string pattern) => pattern.StartsWith("ALL.MB.HO", StringComparison.OrdinalIgnoreCase);

    // #tbl_Request (BizHTC.MBBank.cs:4376-4435)
    private static Line ToLine(Dictionary<string, object?> r, string id)
    {
        string S(string key) => FinanceModuleEndpoints.S(r, key).Trim();
        var transferType = S("TransferType");
        if (transferType == "") transferType = IsMb(S("ReceivePattern")) ? "INHOUSE" : "IPBS";
        return new(id, S("PaymentNo"), transferType, S("BankAccountReceive"), S("ReceiveDealer"), S("CustomerName"),
            FinanceModuleEndpoints.D(r, "TotalAmount"), S("BenBankCode"), S("Remark"), S("BankCodeReceive"));
    }

    private static string BuildEnvelope(
        string gwUser, string gwPassword, string actor, DateTime now, string bulkInfo, string debitAccount, FinMbBankBulkPaymentDto dto, List<Line> lines)
    {
        using var ds = new DataSet();
        var dt = ds.Tables.Add("TransactionDetail");
        foreach (var col in new[] { "Id", "PaymentNo", "TransferType", "CreditAccount", "DealerCode", "CustomerName", "AccountType", "Amount", "BenBankCode", "Description", "IsRetry" })
            dt.Columns.Add(col, typeof(string));
        foreach (var l in lines)
            dt.Rows.Add(l.Id, l.PaymentNo, l.TransferType, l.CreditAccount, l.DealerCode, l.CustomerName, "ACCOUNT",
                l.Amount.ToString("0.##", CultureInfo.InvariantCulture), l.BenBankCode, l.Description, "YES");
        ds.AcceptChanges();

        var sb = new StringBuilder();
        using (var w = XmlWriter.Create(sb, new XmlWriterSettings { OmitXmlDeclaration = true }))
        {
            w.WriteStartElement("soap", "Envelope", SoapNs);
            w.WriteAttributeString("xmlns", "xsi", null, XsiNs);
            w.WriteAttributeString("xmlns", "xsd", null, XsdNs);
            w.WriteStartElement("Body", SoapNs);
            w.WriteStartElement(Method, WsNs);

            void Str(string name, string value) => w.WriteElementString(name, WsNs, value);
            // Tham số kiểu object phải ghi rõ xsi:type, thiếu thì dịch vụ ASMX nhận về mảng nút XML thay vì chuỗi.
            void Obj(string name, string value)
            {
                w.WriteStartElement(name, WsNs);
                w.WriteAttributeString("type", XsiNs, "xsd:string");
                w.WriteString(value);
                w.WriteEndElement();
            }

            Str("strGwUserCode", gwUser);
            Str("strGwPassword", gwPassword);
            Str("strTid", now.ToString("yyyyMMdd.HHmmss.ffffff", CultureInfo.InvariantCulture));
            Str("strUserCode", actor);
            Str("strUserPassword", actor); // nguồn truyền mã người dùng ở cả hai ô (:4469-4470)
            Obj("objClientMessageId", Guid.NewGuid().ToString());
            Obj("objSourceAppID", "HTC");
            Obj("objBulkInfo", bulkInfo);
            Obj("objPartnerId", "HTC");
            Obj("objTransactionType", "BulkTransfer");
            Obj("objDebitAccount", debitAccount);
            Obj("objTransactionNumber", lines.Count.ToString(CultureInfo.InvariantCulture));
            Obj("objTransferAccountType", "TKN");
            Obj("objCorpIdEbanking", dto.CorpIdEbanking!.Trim());
            Obj("objUserNameEbanking", dto.UserNameEbanking!.Trim());
            Obj("objPasswordEbanking", dto.PasswordEbanking!.Trim());
            Obj("objSessionId", dto.SessionId!.Trim());
            Obj("objNeedReview", "YES");
            w.WriteStartElement("ds_TransactionDetail", WsNs);
            ((IXmlSerializable)ds).WriteXml(w); // schema + diffgram, đúng dạng ASMX đọc DataSet
            w.WriteEndElement();

            w.WriteEndElement();
            w.WriteEndElement();
            w.WriteEndElement();
        }
        return sb.ToString();
    }

    /// <summary>Đọc kết quả theo `ConvertUtils.Array2DataSet`: [tên, [bảng...], cột bảng 1, dòng bảng 1, cột bảng 2, ...].</summary>
    private static Dictionary<string, List<Dictionary<string, string>>>? ParseReply(string reply)
    {
        XNamespace xsi = XsiNs, ws = WsNs;
        object? Node(XElement e) =>
            (string?)e.Attribute(xsi + "nil") == "true" ? null
            : ((string?)e.Attribute(xsi + "type") ?? "").EndsWith("ArrayOfAnyType", StringComparison.Ordinal) ? e.Elements().Select(Node).ToArray()
            : e.Value;

        var root = XDocument.Parse(reply).Descendants(ws + (Method + "Result")).FirstOrDefault()?.Elements().Select(Node).ToArray();
        if (root is not { Length: > 1 } || root[1] is not object[] names) return null;

        var tables = new Dictionary<string, List<Dictionary<string, string>>>();
        for (var i = 0; i < names.Length && 3 + 2 * i < root.Length; i++)
        {
            if (root[2 + 2 * i] is not object[] cols || root[3 + 2 * i] is not object[] rows) continue;
            var list = new List<Dictionary<string, string>>();
            foreach (var item in rows)
            {
                if (item is not object[] cells) continue;
                var row = new Dictionary<string, string>();
                for (var c = 0; c < cols.Length && c < cells.Length; c++) row[$"{cols[c]}"] = $"{cells[c]}";
                list.Add(row);
            }
            tables[$"{names[i]}"] = list;
        }
        return tables;
    }

    private static Dictionary<string, string>? First(Dictionary<string, List<Dictionary<string, string>>>? tables, string name)
        => tables?.GetValueOrDefault(name)?.FirstOrDefault();

    // OS_MBankLog + Pmt_Payment_BulkDetailIHist + Pmt_Payment (:4531-4608), chỉ chạy sau khi ngân hàng đã nhận lô.
    private static async Task SavePushedAsync(
        AppDbContext db, FinMbBankBulkPaymentDto dto, List<Dictionary<string, object?>> rows, List<Line> lines,
        string bulkInfo, string debitAccount, string actor, DateTime pushedAt)
    {
        var conn = await FinanceModuleEndpoints.OpenConnAsync(db);
        var now = pushedAt.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
        var dealer = FinanceModuleEndpoints.S(rows[0], "DealerCode").Trim();
        var bankSend = FinanceModuleEndpoints.S(rows[0], "BankCodeSend").Trim();

        await using var efTx = await db.Database.BeginTransactionAsync();
        var tx = efTx.GetDbTransaction();
        await db.SaveChangesAsync();

        // Không lưu SessionId và mật khẩu e-banking: nguồn cũng chỉ giữ chúng trong lúc gọi.
        await FinanceModuleEndpoints.ExecTxAsync(conn, tx, @"
            INSERT INTO Fin_EBank_MBBankBulk
            (BulkInfo, CorpIdEbanking, UserNameEbanking, SessionId, TransferType,
             DealerCode, BankCodeSend, BankAccountSend, PaymentCount, TotalAmount,
             PmtBankingStatus, EBankUrl, CreatedDate, CreatedBy, LogLUDateTime, LogLUBy)
            VALUES (@BulkInfo, @CorpId, @User, '', @TransferType,
                    @DealerCode, @BankCodeSend, @BankAccountSend, @Count, @TotalAmount,
                    '1', @EBankUrl, @Now, @Actor, @Now, @Actor)",
            ("@BulkInfo", bulkInfo), ("@CorpId", dto.CorpIdEbanking!.Trim()), ("@User", dto.UserNameEbanking!.Trim()),
            ("@TransferType", string.Join(",", lines.Select(l => l.TransferType).Distinct())),
            ("@DealerCode", dealer), ("@BankCodeSend", bankSend), ("@BankAccountSend", debitAccount),
            ("@Count", lines.Count), ("@TotalAmount", lines.Sum(l => l.Amount)),
            ("@EBankUrl", dto.EBankUrl?.Trim() ?? ""), ("@Now", now), ("@Actor", actor));

        foreach (var l in lines)
        {
            await FinanceModuleEndpoints.ExecTxAsync(conn, tx, @"
                INSERT INTO Fin_EBank_MBBankBulkItem
                (BulkInfo, LineId, PaymentNo, DealerCode, BankCodeSend, BankCodeSendParent, BankAccountSend,
                 BankCodeReceive, BankAccountReceive, TotalAmount, PaymentStatus, PmtBakingStatus, TransferType)
                VALUES (@BulkInfo, @LineId, @PaymentNo, @DealerCode, @BankCodeSend, 'MB.HO', @BankAccountSend,
                        @BankCodeReceive, @BankAccountReceive, @TotalAmount, 'P', '1', @TransferType)",
                ("@BulkInfo", bulkInfo), ("@LineId", l.Id), ("@PaymentNo", l.PaymentNo), ("@DealerCode", dealer),
                ("@BankCodeSend", bankSend), ("@BankAccountSend", debitAccount), ("@BankCodeReceive", l.BankCodeReceive),
                ("@BankAccountReceive", l.CreditAccount), ("@TotalAmount", l.Amount), ("@TransferType", l.TransferType));

            await FinanceModuleEndpoints.ExecTxAsync(conn, tx, @"
                UPDATE Fin_Pmt_Payment
                SET PmtBakingStatus = '1', BulkDetailId = @LineId, TransferType = @TransferType, BulkInfo = @BulkInfo,
                    LogLUDateTime = @Now, LogLUBy = @Actor
                WHERE PaymentNo = @PaymentNo",
                ("@LineId", l.Id), ("@TransferType", l.TransferType), ("@BulkInfo", bulkInfo),
                ("@Now", now), ("@Actor", actor), ("@PaymentNo", l.PaymentNo));
        }
        await efTx.CommitAsync();
    }
}

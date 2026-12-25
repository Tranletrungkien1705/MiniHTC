using System.Net;
using System.Text;
using System.Xml.Linq;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using MiniHTC.Data;
using MiniHTC.Services;
using Xunit;

namespace MiniHTC.Tests;

/// <summary>Đẩy lô thanh toán MB Bank theo `MBBank_MakeBulkPayment_v2_1` (2010.HTC BizHTC.MBBank.cs:3981).</summary>
public sealed class MbBankBulkPusherTests : IAsyncLifetime
{
    private static readonly XNamespace Ws = "http://tempuri.org/";
    private readonly SqliteConnection _cn = new("DataSource=:memory:");
    private AppDbContext _db = null!;

    private sealed class FakeBank(string reply) : HttpMessageHandler
    {
        public List<XDocument> Calls { get; } = [];
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage req, CancellationToken ct)
        {
            Assert.Equal("\"http://tempuri.org/MBBank_MakeBulkPayment_v2_1_ForDMS\"", req.Headers.GetValues("SOAPAction").Single());
            Calls.Add(XDocument.Parse(await req.Content!.ReadAsStringAsync(ct)));
            return new(HttpStatusCode.OK) { Content = new StringContent(reply, Encoding.UTF8, "text/xml") };
        }
    }

    // Dạng ConvertUtils.DataSet2Array của cổng: [tên, [bảng...], cột, dòng, cột, dòng...]
    private static string Arr(params string[] items) => $"<anyType xsi:type=\"ArrayOfAnyType\">{string.Concat(items)}</anyType>";
    private static string Str(string s) => $"<anyType xsi:type=\"xsd:string\">{s}</anyType>";
    private static string Reply(string errorCode) =>
        "<soap:Envelope xmlns:soap=\"http://schemas.xmlsoap.org/soap/envelope/\" xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\" xmlns:xsd=\"http://www.w3.org/2001/XMLSchema\"><soap:Body>"
        + "<MBBank_MakeBulkPayment_v2_1_ForDMSResponse xmlns=\"http://tempuri.org/\"><MBBank_MakeBulkPayment_v2_1_ForDMSResult>"
        + Str("c_K_DS") + Arr(Str("c_K_DT_SysInfo"), Str("c_K_DT_SysError"), Str("dt_Output"))
        + Arr(Str("Tid"), Str("ErrorCode")) + Arr(Arr("<anyType xsi:nil=\"true\" />", Str(errorCode)))
        + Arr(Str("PCode"), Str("PVal")) + Arr(Arr(Str("Check.OutSite.MBBank.ErrorDesc"), Str("Sai phien phien-thu")))
        + Arr(Str("BulkInfo"), Str("RQ"), Str("RS")) + Arr(Arr(Str("x"), Str("yeu cau phien-thu"), Str("ket qua")))
        + "</MBBank_MakeBulkPayment_v2_1_ForDMSResult></MBBank_MakeBulkPayment_v2_1_ForDMSResponse></soap:Body></soap:Envelope>";

    public async Task InitializeAsync()
    {
        await _cn.OpenAsync();
        _db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(_cn).Options);
        await _db.Database.EnsureCreatedAsync();
        await ExecAsync("""
            CREATE TABLE Fin_Pmt_Payment (PaymentNo TEXT PRIMARY KEY, DealerCode TEXT, PaymentStatus TEXT, BankCodeSend TEXT, BankAccountSend TEXT,
                BankCodeReceive TEXT, BankAccountReceive TEXT, TotalAmount REAL, Remark TEXT, LogLUDateTime TEXT, LogLUBy TEXT);
            CREATE TABLE Fin_Mst_Bank (BankCode TEXT PRIMARY KEY, BankCodeParent TEXT, BankBUPattern TEXT, BenBankCode TEXT);
            CREATE TABLE Fin_Mst_BankAccount (AccountNo TEXT, AccountName TEXT, BankCode TEXT, DealerCode TEXT);
            CREATE TABLE Fin_EBank_MBBankBulk (BulkInfo TEXT PRIMARY KEY, CorpIdEbanking TEXT, UserNameEbanking TEXT, SessionId TEXT, TransferType TEXT,
                DealerCode TEXT, BankCodeSend TEXT, BankAccountSend TEXT, PaymentCount INT, TotalAmount REAL, PmtBankingStatus TEXT, EBankUrl TEXT,
                CreatedDate TEXT, CreatedBy TEXT, LogLUDateTime TEXT, LogLUBy TEXT);
            CREATE TABLE Fin_EBank_MBBankBulkItem (Id INTEGER PRIMARY KEY AUTOINCREMENT, BulkInfo TEXT, LineId TEXT, PaymentNo TEXT, DealerCode TEXT,
                BankCodeSend TEXT, BankCodeSendParent TEXT, BankAccountSend TEXT, BankCodeReceive TEXT, BankAccountReceive TEXT, TotalAmount REAL,
                PaymentStatus TEXT, PmtBakingStatus TEXT);
            INSERT INTO Fin_Mst_Bank VALUES ('MB.HN','MB.HO','ALL.MB.HO.HN%','0131'), ('MB.CN2','MB.HO','ALL.MB.HO.CN2%','0132'), ('VTB','ALL','ALL.VTB%','0120');
            INSERT INTO Fin_Mst_BankAccount VALUES ('9001','HTC tại MB','MB.CN2','HTC'), ('9002','HTC tại VTB','VTB','HTC');
            INSERT INTO Fin_Pmt_Payment VALUES
                ('PM001','D01','P','MB.HN','0110','MB.CN2','9001',550000000,'TT xe & phụ kiện','',''),
                ('PM002','D01','P','MB.HN','0110','VTB','9002',620000000,'TT xe 2','',''),
                ('PM003','D01','A','MB.HN','0110','VTB','9002',1,'','',''),
                ('PM004','D01','P','VTB','0110','VTB','9002',1,'','',''),
                ('PM005','D01','P','MB.HN','0999','VTB','9002',1,'','','');
            """);
        await MbBankBulkPusher.EnsureColumnsAsync(_cn, false);
    }

    public async Task DisposeAsync() { await _db.DisposeAsync(); await _cn.DisposeAsync(); }

    private async Task ExecAsync(string sql) { await using var c = _cn.CreateCommand(); c.CommandText = sql; await c.ExecuteNonQueryAsync(); }

    private async Task<string> ScalarAsync(string sql)
    {
        await using var c = _cn.CreateCommand(); c.CommandText = sql;
        return Convert.ToString(await c.ExecuteScalarAsync(), System.Globalization.CultureInfo.InvariantCulture) ?? "";
    }

    private async Task<MbBankPushResult> PushAsync(HttpMessageHandler bank, string nos, string? dealer = "D01", string? confirm = null, string? password = "mk-thu", bool configured = true)
    {
        var cfg = new ConfigurationBuilder().AddInMemoryCollection(configured
            ? new Dictionary<string, string?> { ["MBBANK_WS_URL"] = "https://mb.example.invalid/WS.asmx", ["MBBANK_WS_GW_USER"] = "cong", ["MBBANK_WS_GW_PASSWORD"] = "khoa-cong" }
            : new Dictionary<string, string?>()).Build();
        using var http = new HttpClient(bank);
        var dto = new FinMbBankBulkPaymentDto("CORP1", "user1", password, "phien-thu", null, null, null, nos, confirm);
        return await MbBankBulkPusher.PushAsync(_db, TenantContext.DefaultOrgId, "test", dealer, dto, http, cfg);
    }

    [Fact]
    public async Task Push_SendsStoredPayments_ThenMarksPushed_AndAsksBeforeRepush()
    {
        var bank = new FakeBank(Reply("0"));
        var result = await PushAsync(bank, "PM001, PM002");
        Assert.Null(result.Error);
        var bulk = result.BulkInfo!;
        Assert.Matches("^[0-9]{9}$", bulk);

        var call = bank.Calls.Single().Descendants(Ws + "MBBank_MakeBulkPayment_v2_1_ForDMS").Single();
        string Arg(string name) => call.Element(Ws + name)!.Value;
        Assert.Equal(("cong", "khoa-cong", "test"), (Arg("strGwUserCode"), Arg("strGwPassword"), Arg("strUserCode")));
        Assert.Equal((bulk, "0110", "2", "BulkTransfer", "TKN", "YES"),
            (Arg("objBulkInfo"), Arg("objDebitAccount"), Arg("objTransactionNumber"), Arg("objTransactionType"), Arg("objTransferAccountType"), Arg("objNeedReview")));
        Assert.Equal(("mk-thu", "phien-thu"), (Arg("objPasswordEbanking"), Arg("objSessionId")));

        var rows = call.Descendants().Where(e => e.Name.LocalName == "TransactionDetail" && e.HasElements).ToList();
        string Cell(int i, string name) => rows[i].Elements().Single(e => e.Name.LocalName == name).Value;
        Assert.Equal(2, rows.Count);
        // PM001 nhận tại MB là INHOUSE, PM002 nhận tại VTB là IPBS; Id = BulkInfo + thứ tự từ 0.
        Assert.Equal((bulk + "0", "PM001", "INHOUSE", "9001", "HTC tại MB", "550000000", "0132", "TT xe & phụ kiện"),
            (Cell(0, "Id"), Cell(0, "PaymentNo"), Cell(0, "TransferType"), Cell(0, "CreditAccount"), Cell(0, "CustomerName"), Cell(0, "Amount"), Cell(0, "BenBankCode"), Cell(0, "Description")));
        Assert.Equal((bulk + "1", "IPBS", "620000000", "0120"), (Cell(1, "Id"), Cell(1, "TransferType"), Cell(1, "Amount"), Cell(1, "BenBankCode")));

        Assert.Equal($"1|{bulk}|{bulk}1|IPBS", await ScalarAsync("SELECT PmtBakingStatus||'|'||BulkInfo||'|'||BulkDetailId||'|'||TransferType FROM Fin_Pmt_Payment WHERE PaymentNo='PM002'"));
        Assert.Equal("1170000000", await ScalarAsync("SELECT CAST(TotalAmount AS INTEGER) FROM Fin_EBank_MBBankBulk"));
        Assert.Equal("2", await ScalarAsync("SELECT COUNT(*) FROM Fin_EBank_MBBankBulkItem"));
        var log = await _db.OsMBankLogs.AsNoTracking().SingleAsync();
        Assert.Equal((bulk, "yeu cau ***", "ket qua"), (log.BulkInfo, log.RQ, log.RS));

        Assert.Equal(409, (await PushAsync(bank, "PM001")).Status);
        Assert.Single(bank.Calls);
        Assert.Null((await PushAsync(bank, "PM001", confirm: "1")).Error);
        Assert.Equal(2, bank.Calls.Count);
    }

    [Theory]
    [InlineData("PM003", 400)]          // không ở trạng thái P
    [InlineData("PM004", 400)]          // ngân hàng gửi không phải MB
    [InlineData("PM001,PM005", 400)]    // khác số TK gửi
    [InlineData("PM001,PM001", 409)]    // lặp phiếu
    [InlineData("KHONGCO", 404)]
    [InlineData("", 400)]
    public async Task InvalidList_BlocksBeforeCall(string nos, int status)
    {
        var bank = new FakeBank(Reply("0"));
        Assert.Equal(status, (await PushAsync(bank, nos)).Status);
        await AssertNotPushed(bank, 0);
    }

    [Fact]
    public async Task OtherDealer_MissingPassword_OrMissingConfig_BlocksBeforeCall()
    {
        var bank = new FakeBank(Reply("0"));
        Assert.Equal(403, (await PushAsync(bank, "PM001", dealer: "D02")).Status);
        Assert.Equal(403, (await PushAsync(bank, "PM001", dealer: null)).Status);
        Assert.Equal(400, (await PushAsync(bank, "PM001", password: "")).Status);
        Assert.Equal(503, (await PushAsync(bank, "PM001", configured: false)).Status);
        await AssertNotPushed(bank, 0);
    }

    [Fact]
    public async Task BankError_OrUnreadableReply_KeepsStatusAndHidesSession()
    {
        var rejected = new FakeBank(Reply("ErrBank.X"));
        var result = await PushAsync(rejected, "PM001");
        Assert.Equal(502, result.Status);
        Assert.Contains("ErrBank.X - Sai phien ***", result.Error);
        await AssertNotPushed(rejected, 1);

        var broken = new FakeBank("<html>loi");
        Assert.Contains("Chưa nhận được xác nhận", (await PushAsync(broken, "PM001")).Error);
        await AssertNotPushed(broken, 1);
        Assert.DoesNotContain(await _db.OsMBankLogs.AsNoTracking().ToListAsync(), x => (x.RQ + x.RS).Contains("phien-thu"));
    }

    private async Task AssertNotPushed(FakeBank bank, int calls)
    {
        Assert.Equal(calls, bank.Calls.Count);
        Assert.Equal("0", await ScalarAsync("SELECT COUNT(*) FROM Fin_Pmt_Payment WHERE PmtBakingStatus <> '0'"));
        Assert.Equal("0", await ScalarAsync("SELECT COUNT(*) FROM Fin_EBank_MBBankBulk"));
    }
}

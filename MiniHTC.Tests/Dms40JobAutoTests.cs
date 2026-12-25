using System.Net;
using System.Net.Mail;
using System.Text;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using MiniHTC.Data;
using MiniHTC.Models;
using MiniHTC.Modules.Legacy;
using MiniHTC.Services;
using Xunit;

namespace MiniHTC.Tests;

/// <summary>Các job của FrmDMS40_2019_JobAuto: duyệt theo tỉ lệ, đối chiếu dự kiến, nhắc nợ, hoàn tất thanh toán qua TCF.</summary>
public sealed class Dms40JobAutoTests : IAsyncLifetime
{
    private static readonly Guid Org = TenantContext.DefaultOrgId;
    private static readonly DateTime Now = new(2026, 6, 6, 9, 0, 0);
    private readonly SqliteConnection _cn = new("DataSource=:memory:");
    private AppDbContext _db = null!;

    public async Task InitializeAsync()
    {
        await _cn.OpenAsync();
        _db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(_cn).Options);
        await _db.Database.EnsureCreatedAsync();
        _db.AddRange(
            new Dealer { OrgId = Org, DealerCode = "D01", DealerName = "Đại lý 1", CompanyName = "Công ty 1", FlagActive = "1", FlagDirect = "0", FlagAutoSOAppr = "1", FlagTCG = "0", SalesManagerEmail = "a@example.invalid, b@example.invalid" },
            new Dealer { OrgId = Org, DealerCode = "D02", DealerName = "Đại lý 2", FlagActive = "1", FlagDirect = "0", FlagAutoSOAppr = "1", FlagTCG = "0" },
            new CarSpec { OrgId = Org, SpecCode = "S1", ModelCode = "M1", SpecDesc = "Xe S1" },
            new MstCarColor { OrgId = Org, ModelCode = "M1", ColorCode = "RED" });
        await _db.SaveChangesAsync();
    }

    public async Task DisposeAsync() { await _db.DisposeAsync(); await _cn.DisposeAsync(); }

    private static IConfiguration Config(params string[] keys) =>
        new ConfigurationBuilder().AddInMemoryCollection(keys.ToDictionary(k => k, k => (string?)(k.EndsWith("URL") ? "https://tcf.example.invalid/" : k.EndsWith("PORT") ? "587" : "thu@example.invalid"))).Build();

    private async Task<Dms40SoRoot> AddRootAsync(string code, string dealer, string status, DateTime saved, int qty)
    {
        var root = new Dms40SoRoot { OrgId = Org, SORCode = code, SOType = "P", DealerCode = dealer, Status = status, CreatedAt = saved };
        _db.Dms40SoRoots.Add(root);
        await _db.SaveChangesAsync();
        _db.Dms40SoRootDetails.Add(new Dms40SoRootDetail { OrgId = Org, SoRootId = root.Id, ModelCode = "M1", SpecCode = "S1", ColorCode = "RED", RequestedQuantity = qty, UnitPriceInit = 500m });
        await _db.SaveChangesAsync();
        return root;
    }

    // ── Duyệt theo tỉ lệ ──

    [Theory]
    [InlineData(10, 2, 50, 3)]    // đã duyệt 20%, còn thiếu 30% của 10
    [InlineData(5, 0, 50, 3)]     // 2,5 làm tròn thành 3
    [InlineData(10, 5, 50, 0)]    // đã đạt mức
    [InlineData(10, 8, 50, 0)]    // đã vượt mức
    public void QtyToApprove_IsMissingRateOfRequested(int requested, int approved, int max, int expected) =>
        Assert.Equal(expected, Dms40SoRateAllocator.QtyToApprove(requested, approved, max));

    private static SoDemandLine Need(string color, int qty, int day) => new()
        { SorCode = $"SOR{day}", DealerCode = "D01", ModelCode = "M1", SpecCode = "S1", ColorCode = color, LudTime = new(2026, 4, day), QtyInit = qty };

    [Fact]
    public void Allocate_SplitsByColorThenOldestOrder_KeepsSourceCarryOver()
    {
        // Yêu cầu 16, mức 50% nên duyệt 8. Đỏ còn 12/16 được 6, xanh 4/16 được 2.
        // Đỏ: đơn ngày 10 cần 4 lấy đủ 4, còn 2; đơn ngày 11 lấy 2; số chia không giảm nên đơn ngày 12 lại lấy 2 (đúng nguồn).
        SoDemandLine[] d = [Need("RED", 5, 12), Need("RED", 4, 10), Need("RED", 3, 11), Need("BLUE", 4, 10)];
        Dms40SoRateAllocator.Allocate(d, new Dictionary<(string, string, string), (decimal, decimal)> { [("D01", "M1", "S1")] = (16, 0) },
            new Dictionary<(string, string), decimal> { [("D01", "M1")] = 50 });
        Assert.Equal(new[] { 2, 4, 2, 2 }, d.Select(x => x.QtyProcess1));
    }

    [Fact]
    public async Task RateRun_ApprovesOnlyMissingRate_ThenStopsAtMax()
    {
        await AddRootAsync("SOR01", "D01", "A", new(2026, 4, 20), 10);
        _db.RateApprOrderModelMaxes.Add(new RateApprOrderModelMax { OrgId = Org, DealerCode = "D01", ModelCode = "M1", RateApprMax = 30 });
        await _db.SaveChangesAsync();
        using var http = new HttpClient();

        // 30% của 10 = 3 xe. Luật này không gọi hệ thống ngoài nên chạy được khi chưa cấu hình.
        var r = await Dms40SoAutoApproval.RunAsync(_db, Org, "test", Dms40SoRateAllocator.Rule, http, Config(), Now);
        Assert.Null(r.Error);
        var line = Assert.Single(await _db.SalesOrderLines.ToListAsync());
        Assert.Equal(3, line.ApprovedQuantity);
        Assert.Equal(new DateTime(2026, 6, 5), line.ApprovedDate);
        Assert.Equal("A", (await _db.Dms40SoRoots.SingleAsync()).Status);

        // Chạy lại: đã đạt 30% nên không duyệt thêm.
        r = await Dms40SoAutoApproval.RunAsync(_db, Org, "test", Dms40SoRateAllocator.Rule, http, Config(), Now.AddMinutes(1));
        Assert.Equal(0, r.Affected);
        Assert.Equal(1, await _db.SalesOrders.CountAsync());
    }

    [Fact]
    public async Task RateRun_NoRateConfigured_ApprovesNothing()
    {
        await AddRootAsync("SOR01", "D01", "A", new(2026, 4, 20), 10);
        using var http = new HttpClient();
        var r = await Dms40SoAutoApproval.RunAsync(_db, Org, "test", Dms40SoRateAllocator.Rule, http, Config(), Now);
        Assert.Null(r.Error);
        Assert.Equal(0, await _db.SalesOrders.CountAsync());
    }

    // ── Đối chiếu dự kiến ──

    [Theory]
    [InlineData(10, 8, 20, false)]   // lệch 20% bằng biên độ
    [InlineData(10, 7, 20, true)]    // lệch 30%
    [InlineData(10, 13, 20, true)]   // đặt vượt 30%
    [InlineData(0, 1, 20, true)]     // không dự kiến mà có đặt
    [InlineData(0, 0, 20, false)]
    public void Amplitude_ComparesAbsoluteDifference(int est, int req, int max, bool cancelled) =>
        Assert.Equal(cancelled, EstimateOrderAmplitudeJob.IsCancelled(max, est, req));

    [Fact]
    public async Task EstimateJob_CancelsAllRootsOfDealerOverAmplitude_KeepsOthers()
    {
        await AddRootAsync("SOR01", "D01", "P", new(2026, 5, 6), 4);
        await AddRootAsync("SOR02", "D01", "P", new(2026, 6, 5, 23, 0, 0), 3);
        await AddRootAsync("SOR03", "D01", "P", new(2026, 6, 6), 9);   // ngoài khung
        await AddRootAsync("SOR04", "D02", "P", new(2026, 5, 20), 9);
        foreach (var dealer in new[] { "D01", "D02" })
        {
            var est = new EstimateOrder { OrgId = Org, EstOrderNo = "E" + dealer, DealerCode = dealer, MonthEstimate = "2026-05", Status = "A2" };
            _db.EstimateOrders.Add(est);
            await _db.SaveChangesAsync();
            _db.EstimateOrderLines.Add(new EstimateOrderLine { OrgId = Org, EstimateOrderId = est.Id, ModelCode = "M1", SpecCode = "S1", QtyEOrdN1 = 10 });
            _db.AmplitudeApprOrds.Add(new AmplitudeApprOrd { OrgId = Org, DealerCode = dealer, ModelCode = "M1", AmplitudeOrdMax = 20 });
        }
        await _db.SaveChangesAsync();

        // D01 đặt 7/10 lệch 30% nên hủy hai đơn trong khung; D02 đặt 9/10 lệch 10% nên giữ.
        var r = await EstimateOrderAmplitudeJob.RunAsync(_db, Org, "test", Now);
        await _db.SaveChangesAsync();
        Assert.Equal(new[] { "SOR01", "SOR02" }, r.CancelledRoots);
        Assert.Equal(new[] { "C", "C", "P", "P" }, (await _db.Dms40SoRoots.OrderBy(x => x.SORCode).ToListAsync()).Select(x => x.Status));
        Assert.Equal(2, await _db.Dms40SoRootDetails.CountAsync(x => x.SORStatusDtl == "C"));
    }

    // ── Hoàn tất thanh toán qua TCF ──

    private static readonly string[] TcfKeys = ["TCF_API_URL", "TCF_GW_USER", "TCF_GW_PASSWORD", "TCF_WA_USER", "TCF_WA_PASSWORD"];

    private sealed class FakeTcf(string reply) : HttpMessageHandler
    {
        public string Url = "", Body = "";
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage req, CancellationToken ct)
        {
            (Url, Body) = (req.RequestUri!.ToString(), await req.Content!.ReadAsStringAsync(ct));
            return new(HttpStatusCode.OK) { Content = new StringContent(reply, Encoding.UTF8, "application/json") };
        }
    }

    private static string Statement(string loaiGd, string amount = "200") =>
        "{\"Success\":true,\"Data\":{\"Lst_Bank_BankStatementDtl\":[{\"AutoId\":\"77\",\"BSInputNo\":\"BS1\",\"ThoiDiemHachToanDTime\":\"2026-06-05 10:00:00\",\"ValGhiCo\":" + amount
        + ",\"RemarkNDCT\":\"PM01 TTC D01 chuyen tien\",\"AccountNoBankNhan\":\"001\",\"SoChungTuKT\":\"CT9\",\"FlagLoaiGD\":\"" + loaiGd + "\"}]}}";

    private async Task AddPaymentAsync(decimal carPrice = 1000m)
    {
        _db.AddRange(
            new PmtPayment { OrgId = Org, PaymentNo = "PM01", DealerCode = "D01", BankAccountReceive = "001", TotalAmount = 200, PaymentStatus = "P", CreatedDate = new(2026, 6, 4) },
            new PmtPaymentDetail { OrgId = Org, PaymentNo = "PM01", CarId = "C1", Amount = 200 },
            new CarVinMaster { OrgId = Org, CarId = "C1", VIN = "VIN1", DealerCode = "D01", FlagActive = "1", UnitPriceActual = carPrice });
        await _db.SaveChangesAsync();
    }

    private async Task<TcfFinishResult> FinishAsync(FakeTcf tcf)
    {
        using var http = new HttpClient(tcf);
        var lines = await TcfPaymentFinishJob.FetchAsync(_db, Org, http, Config(TcfKeys), Now);
        var r = await TcfPaymentFinishJob.ApproveAsync(_db, Org, Now, lines!);
        await _db.SaveChangesAsync();
        return r;
    }

    [Fact]
    public async Task Tcf_MatchedCredit_ApprovesWithStatementData()
    {
        await AddPaymentAsync();
        var tcf = new FakeTcf(Statement("1"));
        Assert.Equal(new[] { "PM01" }, (await FinishAsync(tcf)).Approved);
        Assert.EndsWith("/api/BankBankStatement/WA_Bank_BankStatementDtl_Get", tcf.Url);
        Assert.Contains("GwUserCode", tcf.Body);
        var p = await _db.PmtPayments.SingleAsync();
        Assert.Equal(("A", "CT9", "77", "WSHTC", new DateTime(2026, 6, 5)), (p.PaymentStatus, p.AccountingRecordNo, p.TCF_AutoId, p.ApprovedBy, p.PaymentEndDate!.Value));
    }

    [Theory]
    [InlineData("0", "200")]   // dòng ghi Nợ
    [InlineData("1", "199")]   // sai số tiền
    public async Task Tcf_NotMatched_KeepsPending(string loaiGd, string amount)
    {
        await AddPaymentAsync();
        Assert.Empty((await FinishAsync(new FakeTcf(Statement(loaiGd, amount)))).Approved);
        Assert.Equal("P", (await _db.PmtPayments.SingleAsync()).PaymentStatus);
    }

    [Fact]
    public async Task Tcf_DepositOverCarPrice_IsSkipped()
    {
        await AddPaymentAsync(carPrice: 150m);
        var r = await FinishAsync(new FakeTcf(Statement("1")));
        Assert.Empty(r.Approved);
        Assert.Contains("PM01", Assert.Single(r.Skipped));
        Assert.Equal("P", (await _db.PmtPayments.SingleAsync()).PaymentStatus);
    }

    [Fact]
    public async Task Tcf_MissingConfigOrFailedReply_StopsBeforeApproving()
    {
        await AddPaymentAsync();
        using var http = new HttpClient(new FakeTcf("{\"Success\":false}"));
        Assert.Equal(503, (await Assert.ThrowsAsync<Dms40SoAutoStop>(() => TcfPaymentFinishJob.FetchAsync(_db, Org, http, Config(), Now))).Status);
        Assert.Equal(502, (await Assert.ThrowsAsync<Dms40SoAutoStop>(() => TcfPaymentFinishJob.FetchAsync(_db, Org, http, Config(TcfKeys), Now))).Status);
    }

    // ── Nhắc nợ ──

    private static readonly string[] MailKeys = ["MAIL_SMTP_HOST", "MAIL_SMTP_PORT", "MAIL_SMTP_USER", "MAIL_SMTP_PASSWORD", "MAIL_FROM", "MAIL_CC_TAICHINH", "MAIL_CC_KETOANCONGNO"];

    private async Task AddDebtAsync()
    {
        var so = new SalesOrder { OrgId = Org, SoCode = "SO1", DealerCode = "D01", Status = "A2" };
        var grt = new BankGuarantee { OrgId = Org, GuaranteeNo = "G1", BankGuaranteeNo = "BG1", DealerCode = "D01", BankCode = "B1", GuaranteeType = "BL", Status = "A" };
        _db.AddRange(so, grt);
        await _db.SaveChangesAsync();
        _db.AddRange(
            new SalesOrderLine { OrgId = Org, SalesOrderId = so.Id, ModelCode = "M1", SpecCode = "S1", ColorCode = "RED", ApprovedQuantity = 1, ApprovedDate = new(2026, 5, 1), DepositDutyEndDate = new(2026, 6, 1) },
            new DmsDealerContract { OrgId = Org, DlrCtrNo = "CT1", DealerCode = "D01", DlrCtrStatus = "S", BankCodeMD = "B1", DepositPercent = 20 },
            new MstBank { OrgId = Org, BankCode = "B1", BankName = "Ngân hàng 1", PICEmail = "bank@example.invalid" },
            new CarVinMaster { OrgId = Org, CarId = "C1", VIN = "VIN1", SOCode = "SO1", DlrCtrNo = "CT1", DealerCode = "D01", ModelCode = "M1", SpecCode = "S1", RootSpec = "S1", ColorCode = "RED", FlagActive = "1", UnitPriceActual = 1000 },
            new BankGuaranteeDtl { OrgId = Org, GuaranteeId = grt.Id, CarId = "C1", VIN = "VIN1", GrtValue = 800, DateStart = new(2026, 5, 2), DateEnd = new(2026, 6, 6), GuaranteeDetailStatus = "A" },
            new PmtPayment { OrgId = Org, PaymentNo = "PM1", DealerCode = "D01", PaymentStatus = "F", TotalAmount = 50 },
            new PmtPaymentDetail { OrgId = Org, PaymentNo = "PM1", CarId = "C1", Amount = 50 },
            new EmailTemplate { OrgId = Org, TempIDEmail = DebtReminderMailJob.TemplateCode, TempSubject = "Nhắc nợ @strSubjectName @strdatetime",
                TempBody = "@strBodyName|@strSOCodeList|@strTongTTCocThieu|@strTongQuaHanTT|@strGuaranteeNoList|@strTongBLPhaiTT|@strTongDenHanBL" });
        await _db.SaveChangesAsync();
    }

    [Fact]
    public async Task DebtMail_SendsDealerAndBankMail_WithAmounts()
    {
        await AddDebtAsync();
        var sent = new List<(string To, string Subject, string Body, int Files)>();
        Task Send(MailMessage m) { sent.Add((m.To.ToString(), m.Subject, m.Body, m.Attachments.Count)); return Task.CompletedTask; }

        // Cọc phải nộp 1000 × 20% = 200, đã nộp 50, thiếu 150 và quá hạn 01/06. Bảo lãnh còn 800, tới hạn đúng hôm nay.
        var r = await DebtReminderMailJob.RunAsync(_db, Org, "test", Config(MailKeys), Now, Send);
        Assert.Equal((200, 2, 1, 1), (r.Status, r.MailsSent, r.DepositRows, r.GuaranteeRows));
        Assert.Equal("Nhắc nợ Đại lý 1 2026-06-06", sent[0].Subject);
        Assert.EndsWith("|SO1|150|150|BG1|800|800", sent[0].Body);
        Assert.Equal("Nhắc nợ Ngân hàng 1 - Đại lý 1 2026-06-06", sent[1].Subject);
        Assert.Contains("bank@example.invalid", sent[1].To);
        Assert.All(sent, x => Assert.Equal(1, x.Files));
        Assert.Equal(2, await _db.EmailBatches.CountAsync(b => b.BatchStatus == "A"));
        Assert.Equal(5, await _db.EmailSends.CountAsync(e => e.Status == "1"));   // 2 địa chỉ đại lý + 3 địa chỉ thư ngân hàng
    }

    [Fact]
    public async Task DebtMail_MissingConfigOrSmtpError_RecordsNothing()
    {
        await AddDebtAsync();
        Assert.Equal(503, (await DebtReminderMailJob.RunAsync(_db, Org, "test", Config(), Now)).Status);
        var r = await DebtReminderMailJob.RunAsync(_db, Org, "test", Config(MailKeys), Now, _ => throw new SmtpException("lỗi thử"));
        Assert.Equal((502, 0), (r.Status, r.MailsSent));
        Assert.Equal(0, await _db.EmailBatches.CountAsync());
        Assert.Equal(0, await _db.EmailSends.CountAsync());
    }
}

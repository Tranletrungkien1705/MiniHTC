using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using MiniHTC.Data;
using MiniHTC.Models;
using MiniHTC.Services;
using Xunit;

namespace MiniHTC.Tests;

/// <summary>Số liệu tính tay theo `VAT_TCGInvoice_Build_CalcForHDDTMultiX` (BizHTC.InvoiceHTC_TCG.cs:470).</summary>
public sealed class TcgHddtPublisherTests : IAsyncLifetime
{
    private static readonly Guid Org = Guid.NewGuid();
    private readonly SqliteConnection _cn = new("DataSource=:memory:");
    private AppDbContext _db = null!;

    /// <summary>Hệ thống HĐĐT giả: Calc trả lại đúng các bảng đã gửi; <paramref name="failAt"/> là bước báo lỗi.</summary>
    private sealed class FakeHddt(string? failAt = null) : HttpMessageHandler
    {
        public List<(string Function, JsonObject Body)> Calls { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage req, CancellationToken ct)
        {
            var function = req.RequestUri!.Segments[^1];
            var body = JsonNode.Parse(await req.Content!.ReadAsStringAsync(ct))!.AsObject();
            Calls.Add((function, body));
            var info = new JsonObject
            {
                ["ErrorCode"] = function == failAt ? "ErrHDDT.Thu" : "0",
                ["Remark"] = function == "WA_Seq_InvoiceCode_Get" ? "STC001" : "https://mang.example.invalid/wa/",
            };
            var data = new JsonObject { ["c_K_DT_Sys"] = new JsonObject { ["Lst_c_K_DT_SysInfo"] = new JsonArray(info) } };
            if (function == "WA_OSDMS_Invoice_Invoice_Calc")
                foreach (var name in new[] { "Lst_Invoice_Invoice", "Lst_Invoice_InvoiceDtl" })
                    data[name] = body[name]!.DeepClone();
            var reply = new JsonObject { ["Success"] = function != failAt, ["Data"] = data };
            return new(HttpStatusCode.OK) { Content = new StringContent(reply.ToJsonString(), Encoding.UTF8, "application/json") };
        }
    }

    public async Task InitializeAsync()
    {
        await _cn.OpenAsync();
        _db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(_cn).Options);
        await _db.Database.EnsureCreatedAsync();
        await SqlAsync(@"
            CREATE TABLE Fin_VAT_TCGInvoice (TCGInvoiceCode TEXT PRIMARY KEY, VatTCGStatus TEXT, TCGInvoiceDate TEXT, FlagisHTC TEXT,
                SourceInvoiceCode TEXT, InvoiceAdjType TEXT, RefNo TEXT NOT NULL DEFAULT '', OS_HDDT_InvoiceCode TEXT, Adj_DeleteReason TEXT);
            CREATE TABLE Fin_VAT_TCGInvoiceDetail (TCGInvoiceCode TEXT, VIN TEXT, TCGUnitPrice REAL, TCGVAT REAL, BrandName TEXT, TCGStatusDetail TEXT);
            INSERT INTO Fin_VAT_TCGInvoice VALUES ('TCG01','P','2026-12-20','1','INVOICEROOT','NORMAL','','','');
            INSERT INTO Fin_VAT_TCGInvoiceDetail VALUES ('TCG01','VIN1',500000000,10,'Xe con','P'), ('TCG01','VIN2',324000000,8,'Xe tải','P');");
        _db.AddRange(
            new CarVinMaster { OrgId = Org, VIN = "VIN1", ActualSpec = "ACC", EngineNo = "ENG1", InvoiceSpecName = "ACCENT CKD", TCGUnitPrice = 500_000_000m },
            new CarVinMaster { OrgId = Org, VIN = "VIN2", ActualSpec = "TRK", EngineNo = "ENG2", TCGUnitPrice = 324_000_000m },
            new CarSpec { OrgId = Org, SpecCode = "ACC", AssemblyStatus = "CKD" },
            new CarSpec { OrgId = Org, SpecCode = "TRK", AssemblyStatus = "CBU" },
            new CarInvoiceSpec { OrgId = Org, SpecCode = "ACC", CarType = "ACCENT", VAT = 10m },
            new CarInvoiceSpec { OrgId = Org, SpecCode = "TRK", CarType = "PORTER", VAT = 8m });
        await _db.SaveChangesAsync();
    }

    public async Task DisposeAsync() { await _db.DisposeAsync(); await _cn.DisposeAsync(); }

    private async Task<object?> SqlAsync(string sql)
    {
        await using var cmd = _cn.CreateCommand();
        cmd.CommandText = sql;
        return await cmd.ExecuteScalarAsync();
    }

    private static IConfiguration Config(bool full = true)
    {
        var values = new Dictionary<string, string?>
        {
            ["HDDT_API_URL"] = "https://hddt.example.invalid/", ["HDDT_TOKEN_ID"] = "token-thu", ["HDDT_GW_USER"] = "gw", ["HDDT_GW_PASSWORD"] = "gw-mk",
            ["HDDT_WA_USER"] = "wa", ["HDDT_WA_PASSWORD"] = "wa-mk", ["HDDT_MASTER_NETWORK_ID"] = "MASTER", ["HDDT_MST_HTC"] = "MST-HTC",
            ["HDDT_MST_TCG"] = "MST-TCG", ["HDDT_USER"] = "htc", ["HDDT_PASSWORD"] = "htc-mk", ["HDDT_NETWORK_HTC"] = "NET-HTC",
            ["HDDT_NETWORK_TCG"] = "NET-TCG", ["HDDT_TEMPLATE_TCG"] = "MAU-TCG", ["QINVOICE_LINK"] = "https://qinvoice.example.invalid/dms-invoice?",
        };
        if (!full) values.Remove("HDDT_GW_PASSWORD");
        return new ConfigurationBuilder().AddInMemoryCollection(values).Build();
    }

    private async Task<TcgHddtResult> SendAsync(HttpMessageHandler hddt, bool configured = true)
    {
        using var http = new HttpClient(hddt);
        return await TcgHddtPublisher.SendAsync(_db, Org, _cn, "TCG01", null, "tester", http, Config(configured));
    }

    [Fact]
    public async Task Gui_hoa_don_tinh_dung_tien_va_giu_trang_thai_P()
    {
        var hddt = new FakeHddt();
        var result = await SendAsync(hddt);

        Assert.Null(result.Error);
        Assert.Equal(
            new[]
            {
                "WA_MstSv_Mst_Network_GetByMST", "WA_Seq_InvoiceCode_Get",
                "WA_MstSv_Mst_Network_GetByMST", "WA_OSDMS_Invoice_Invoice_Calc",
                "WA_MstSv_Mst_Network_GetByMST", "WA_OS_Invoice_InvoiceTemp_Save",
            },
            hddt.Calls.Select(c => c.Function));

        var temp = hddt.Calls[^1].Body;
        var h = temp["Lst_OS_Invoice_InvoiceTemp"]![0]!;
        // 500.000.000/1,1 = 454.545.454,5 -> 454.545.455, thuế 45.454.545; 324.000.000/1,08 = 300.000.000, thuế 24.000.000.
        Assert.Equal(754_545_455m, h["TotalValInvoice"]!.GetValue<decimal>());
        Assert.Equal(69_454_545m, h["TotalValVAT"]!.GetValue<decimal>());
        Assert.Equal(824_000_000m, h["TotalValPmt"]!.GetValue<decimal>());
        Assert.Equal(454_545_455m, h["ValGoodsVAT10"]!.GetValue<decimal>());
        Assert.Equal(45_454_545m, h["ValVAT10"]!.GetValue<decimal>());
        Assert.Equal(300_000_000m, h["ValGoodsVAT8"]!.GetValue<decimal>());
        Assert.Equal(24_000_000m, h["ValVAT8"]!.GetValue<decimal>());
        Assert.Equal(0m, h["ValGoodsVAT5"]!.GetValue<decimal>());
        Assert.Equal("STC001", h["InvoiceCode"]!.GetValue<string>());
        Assert.Equal("TCG01", h["OS_DMS_RefNo"]!.GetValue<string>());
        Assert.Equal("HTC", h["CustomerNNTCode"]!.GetValue<string>());
        Assert.Equal("NET-TCG", h["NetworkID"]!.GetValue<string>());
        Assert.Equal("2", h["InvoiceCF9"]!.GetValue<string>());
        Assert.Equal(result.RefId, h["OS_DMS_RefID"]!.GetValue<string>());

        var d = temp["Lst_OS_Invoice_InvoiceTempDtl"]!.AsArray();
        Assert.Equal(new[] { "ACCENT CKD, mới 100%", "PORTER, mới 100%" }, d.Select(x => x!["SpecName"]!.GetValue<string>()));
        Assert.Equal(new[] { "VAT10", "VAT8" }, d.Select(x => x!["VATRateCode"]!.GetValue<string>()));
        Assert.Equal(new[] { 0, 1 }, d.Select(x => x!["Idx"]!.GetValue<int>()));

        Assert.Contains("xosdmsrefidx=" + result.RefId, result.LaunchUrl);
        Assert.DoesNotContain("htc-mk", result.LaunchUrl);
        Assert.Equal("P", await SqlAsync("SELECT VatTCGStatus FROM Fin_VAT_TCGInvoice WHERE TCGInvoiceCode = 'TCG01'"));
    }

    [Fact]
    public async Task Thieu_cau_hinh_thi_bao_loi_va_khong_goi_ra_ngoai()
    {
        var hddt = new FakeHddt();
        var result = await SendAsync(hddt, configured: false);
        Assert.Equal(503, result.Status);
        Assert.Contains("HDDT_GW_PASSWORD", result.Error);
        Assert.Empty(hddt.Calls);
    }

    [Theory]
    [InlineData("UPDATE Fin_VAT_TCGInvoice SET VatTCGStatus = 'F'", "không hợp lệ")]
    [InlineData("UPDATE Fin_VAT_TCGInvoice SET TCGInvoiceDate = ''", "chưa có ngày hóa đơn")]
    [InlineData("UPDATE Fin_VAT_TCGInvoice SET FlagisHTC = '0'", "pháp nhân")]
    [InlineData("UPDATE CarVinMasters SET InvoiceSpecName = NULL WHERE VIN = 'VIN1'", "Loại xe xuất hóa đơn")]
    [InlineData("UPDATE CarVinMasters SET VIN = 'KHAC' WHERE VIN = 'VIN2'", "VIN2")]
    [InlineData("INSERT INTO Fin_VAT_TCGInvoice VALUES ('TCG00','F','2026-12-01','1','INVOICEROOT','NORMAL','','',''); INSERT INTO Fin_VAT_TCGInvoiceDetail VALUES ('TCG00','VIN1',1,10,'','F')", "vượt giá TCG")]
    public async Task Du_lieu_sai_thi_chan_truoc_khi_goi_ra_ngoai(string sql, string message)
    {
        await SqlAsync(sql);
        var hddt = new FakeHddt();
        var result = await SendAsync(hddt);
        Assert.Equal(400, result.Status);
        Assert.Contains(message, result.Error);
        Assert.Empty(hddt.Calls);
    }

    [Fact]
    public async Task He_thong_ngoai_bao_loi_thi_khong_gui_hoa_don_tam()
    {
        var hddt = new FakeHddt("WA_OSDMS_Invoice_Invoice_Calc");
        var result = await SendAsync(hddt);
        Assert.Equal(502, result.Status);
        Assert.Contains("ErrHDDT.Thu", result.Error);
        Assert.DoesNotContain(hddt.Calls, c => c.Function == "WA_OS_Invoice_InvoiceTemp_Save");
    }

    [Fact]
    public async Task Tinh_truoc_khi_duyet_doc_bang_EF_theo_to_chuc_va_lay_so_tra_cuu_hoa_don_goc()
    {
        _db.AddRange(
            new VatTcgInvoice { OrgId = Org, TCGInvoiceCode = "GOC", VatTCGStatus = "F", OS_HDDT_InvoiceCode = "STC-GOC" },
            new VatTcgInvoice
            {
                OrgId = Org, TCGInvoiceCode = "DC1", VatTCGStatus = "P", FlagisHTC = "2", TCGInvoiceDate = new(2026, 12, 21),
                SourceInvoiceCode = "INVOICEADJ", InvoiceAdjType = "ADJINCREASE", RefNo = "GOC",
            },
            new VatTcgInvoiceDetail { OrgId = Org, TCGInvoiceCode = "DC1", VIN = "VIN2", TCGUnitPrice = 1_080_000m, TCGVAT = 8m, TCGStatusDetail = "P" },
            new VatTcgInvoiceDetail { OrgId = Guid.NewGuid(), TCGInvoiceCode = "DC1", VIN = "VIN1", TCGUnitPrice = 9m, TCGVAT = 8m, TCGStatusDetail = "P" });
        await _db.SaveChangesAsync();

        var hddt = new FakeHddt();
        using var http = new HttpClient(hddt);
        var result = await TcgHddtPublisher.CalcLegacyAsync(_db, Org, ["DC1"], http, Config());

        Assert.Null(result.Error);
        var h = Assert.Single(result.Invoices!)!;
        Assert.Equal("STC-GOC", h["RefNo"]!.GetValue<string>());
        Assert.Equal("HTV", h["CustomerNNTCode"]!.GetValue<string>());
        Assert.Equal("2026-12-21", h["InvoiceDateUTC"]!.GetValue<string>());
        Assert.Equal(1_000_000m, h["TotalValInvoice"]!.GetValue<decimal>());
        Assert.Equal("VIN2", Assert.Single(result.Details!)!["ProductID"]!.GetValue<string>());
        Assert.DoesNotContain(hddt.Calls, c => c.Function == "WA_OS_Invoice_InvoiceTemp_Save");
    }
}

using System.Net;
using System.Text;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using MiniHTC.Data;
using MiniHTC.Models;
using MiniHTC.Modules.Legacy;
using Xunit;

namespace MiniHTC.Tests;

/// <summary>Tạo giao dịch bán lẻ theo `DealerSalesDealCreateX_New20230306` (2010.HTC Biz.HTC.WH.hkt.cs:4077).</summary>
public sealed class RetailDealCreatorTests : IAsyncLifetime
{
    private const string Vin = "KMHAB12CDEF123456";
    private const string File1 = "UploadedFiles\\hd.pdf";
    private static readonly Guid Org = TenantContext.DefaultOrgId;
    private static readonly DateTime Now = new(2026, 6, 1, 8, 0, 0);
    private readonly SqliteConnection _cn = new("DataSource=:memory:");
    private AppDbContext _db = null!;

    private sealed class FakeHtcv(string errorCode) : HttpMessageHandler
    {
        public string? Body { get; private set; }
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage req, CancellationToken ct)
        {
            Body = await req.Content!.ReadAsStringAsync(ct);
            return new(HttpStatusCode.OK)
            {
                Content = new StringContent($"<r><c_K_DT_SysInfo><ErrorCode>{errorCode}</ErrorCode><FlagCompress>0</FlagCompress></c_K_DT_SysInfo></r>", Encoding.UTF8, "text/xml"),
            };
        }
    }

    public async Task InitializeAsync()
    {
        await _cn.OpenAsync();
        _db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(_cn).Options);
        await _db.Database.EnsureCreatedAsync();
        var init = new DealerDeal { OrgId = Org, DealNo = "DL0", DealerCode = "HTC", DealerCodeBuyer = "D01", FlagInitDeal = "1" };
        var pdi = new DlrPdiRequest { OrgId = Org, DlrPdiReqNo = "PDI1", DealerCode = "D01", Status = "A", ApprovedDate = new(2026, 5, 29) };
        var contract = new DlrContract { OrgId = Org, DlrContractNo = "HD1", DlrContractNoUser = "HDU1", DealerCode = "D01", Status = "A" };
        _db.AddRange(init, pdi, contract);
        await _db.SaveChangesAsync();
        _db.AddRange(
            new Dealer { OrgId = Org, DealerCode = "D01", DealerName = "Đại lý 1" },
            new DealerCustomer { OrgId = Org, CustomerCode = "KH1", DealerCode = "D01" },
            new DealerDealDetail { OrgId = Org, DealId = init.Id, CarId = "CAR1", VIN = Vin, FlagCurrent = "1" },
            new CarVinMaster { OrgId = Org, VIN = Vin, CarId = "CAR1", ModelCode = "M1", SpecCode = "S1", ColorCode = "C1", PackingListNo = "PL1" },
            new DeliveryOrderCar { OrgId = Org, Vin = Vin, CarId = "CAR1", ConfirmStatus = "F" },
            new WarrantyExpires { OrgId = Org, ModelCode = "M1", WarrantyMonths = 36, WarrantyKM = 100000 },
            new DlrContractDetail { OrgId = Org, ContractId = contract.Id, DlrContractNo = "HD1", ModelCode = "M1", SpecCode = "S1", ColorCode = "C1", Qty = 1 },
            new DlrContractCar { OrgId = Org, DlrContractNo = "HD1", CtrCarId = "CC1", ModelCode = "M1", SpecCode = "S1", ColorCode = "C1" },
            new DlrPdiRequestDetail { OrgId = Org, DlrPdiReqId = pdi.Id, VIN = Vin, CtrCarId = "CC1", RONo = "RO1", ROStatus = "FNS", ROFinishedDate = Now.AddHours(-48) },
            new ParamPdi { OrgId = Org, ParamCode = "DEAL.PDIHOUR", ParamValue = "48" },
            new InvoiceLine { OrgId = Org, CarId = "CAR1", Vin = Vin, InvoiceDate = new(2026, 5, 20) },
            new UploadedFile { OrgId = Org, FileName = "hd.pdf", FilePath = File1 });
        await _db.SaveChangesAsync();
    }

    public async Task DisposeAsync() { await _db.DisposeAsync(); await _cn.DisposeAsync(); }

    private static DealerDealCarDto Car() => new("car1", null, null, 700_000_000m, CtrCarId: "cc1");
    private static DealerDealCarDto InvoicedCar(DateTime date) => Car() with { CusInvoiceNo = "HD01", CusInvoiceDate = date, OS_HDDT_InvoiceCode = "MA", OS_HDDT_InvoiceLink = "https://hd.example.invalid" };
    private static DealerDealDto Deal(DealerDealCarDto? car = null) => new("d01", "GD01", "kh1", null, null, "hd1", "F1", "1", null, [car ?? Car()]);
    private static DealerDealDto DealWithFile(DealerDealCarDto car) => Deal(car) with { AttachFiles = [new(File1, "hd.pdf")] };

    private async Task<RetailDealResult> CreateAsync(DealerDealDto dto, HttpMessageHandler? htcv = null)
    {
        var cfg = new ConfigurationBuilder().AddInMemoryCollection(htcv is null ? new Dictionary<string, string?>() : new Dictionary<string, string?>
        {
            ["HTCV_WS_URL"] = "https://htcv.example.invalid/ws", ["HTCV_WS_USER"] = "u", ["HTCV_WS_PASSWORD"] = "p",
            ["HTCV_WS_PARTNER_CODE"] = "pc", ["HTCV_WS_PARTNER_USER_CODE"] = "pu", ["HTCV_WS_LANGUAGE_CODE"] = "vi",
        }).Build();
        using var http = new HttpClient(htcv ?? new FakeHtcv("0"));
        return await RetailDealCreator.CreateAsync(_db, Org, "nv1", dto, http, cfg, Now);
    }

    private async Task AssertBlockedAsync(string code, DealerDealDto dto)
    {
        Assert.Equal(code, (await CreateAsync(dto)).Code);
        await AssertNothingSavedAsync();
    }

    private async Task AssertNothingSavedAsync()
    {
        Assert.Equal("DL0", (await _db.DealerDeals.AsNoTracking().SingleAsync()).DealNo);
        Assert.Equal("1", (await _db.DealerDealDetails.AsNoTracking().SingleAsync()).FlagCurrent);
        Assert.Equal("0", (await _db.DlrContractCars.AsNoTracking().SingleAsync()).FlagDelivery);
        Assert.Empty(await _db.HmcReports.AsNoTracking().ToListAsync());
    }

    private async Task MakeCarHtcvAsync()
    {
        _db.AddRange(
            new PackingList { OrgId = Org, PLNo = "PL1", LcNo = "LC1" },
            new CtLc { OrgId = Org, LCNo = "LC1", ContractNo = "CT1" },
            new OrdPerformanceInvoiceDetail { OrgId = Org, ContractNo = "CT1", ModelCode = "M1", SpecCode = "S1", ColorCode = "C1", PlantCode = "HTCV" });
        await _db.SaveChangesAsync();
    }

    [Fact]
    public async Task ValidDeal_WritesDetailReportFilesAndFinishesContract()
    {
        // RO xong đúng 48 giờ trước (bằng DEAL.PDIHOUR), hóa đơn khách cùng ngày hóa đơn HTC: cả hai mốc biên đều được phép.
        var made = await CreateAsync(DealWithFile(InvoicedCar(new(2026, 5, 20))));

        Assert.Null(made.Message);
        Assert.Equal(1, made.Cars);
        var no = made.Deal!.DealNo;
        Assert.Equal("DL260601080000", no);
        var details = await _db.DealerDealDetails.AsNoTracking().OrderBy(x => x.Id).ToListAsync();
        Assert.Equal("0,1", string.Join(",", details.Select(x => x.FlagCurrent)));
        var d = details[1];
        Assert.Equal(("CAR1", Vin, "CC1", "DL0", "A"), (d.CarId, d.VIN, d.CtrCarId, d.DealNoPrevious, d.DeliveryStatus));
        Assert.Equal((new DateTime(2029, 6, 1), 100000m), (d.WarrantyExpiresDate!.Value, d.WarrantyKM!.Value));   // 01/06/2026 + 36 tháng
        Assert.Equal(700_000_000m, d.Price);
        Assert.Equal("A", (await _db.CarVinMasters.AsNoTracking().SingleAsync()).SellStatus);
        var file = await _db.DlsDealAttachFiles.AsNoTracking().SingleAsync();
        Assert.Equal((no, 1, File1), (file.DealNo, file.FileIndex, file.DlsFilePath));
        Assert.Equal("A26ADD01       20260601" + Vin + "001AF120260601", (await _db.HmcReports.AsNoTracking().SingleAsync()).PerformContents);
        Assert.Equal("1", (await _db.DlrContractCars.AsNoTracking().SingleAsync()).FlagDelivery);
        var contract = await _db.DlrContracts.AsNoTracking().SingleAsync();
        Assert.Equal(("1", "F"), (contract.FlagDealFinish, contract.Status));

        // Xóa giao dịch thì xe về lại đại lý và hợp đồng mở lại.
        var own = await _db.DealerDealDetails.Where(x => x.DealId == made.Deal.Id).ToListAsync();
        await RetailDealCreator.RevertAsync(_db, Org, made.Deal, own, "nv1", Now);
        _db.RemoveRange(own);
        _db.Remove(made.Deal);
        await _db.SaveChangesAsync();
        contract = await _db.DlrContracts.AsNoTracking().SingleAsync();
        Assert.Equal(("0", "A"), (contract.FlagDealFinish, contract.Status));
        Assert.Equal("1", (await _db.DealerDealDetails.AsNoTracking().SingleAsync()).FlagCurrent);
        Assert.Equal("0", (await _db.DlrContractCars.AsNoTracking().SingleAsync()).FlagDelivery);
    }

    [Fact]
    public async Task BadInput_IsBlocked()
    {
        const string pre = "ErrHTC.DealerSalesDealCreate_";
        await AssertBlockedAsync(pre + "InvalidDealNoUser", Deal() with { DealNoUser = null });
        await AssertBlockedAsync(pre + "InvalidDealDate", Deal() with { DealDate = Now.AddDays(1) });
        await AssertBlockedAsync(pre + "InvalidDlrContractNo", Deal() with { DlrContractNo = null });
        await AssertBlockedAsync(pre + "InvalidReasonNotPDI", Deal() with { FlagPDI = "0" });
        await AssertBlockedAsync(pre + "InvalidPrice", Deal(Car() with { PriceAFVAT = 0 }));
        await AssertBlockedAsync(pre + "InvalidCtrCarId", Deal(Car() with { CtrCarId = null }));
        await AssertBlockedAsync("ErrHTC.Dlr_ContractCar_CheckDB_ContractCarNotFound", Deal(Car() with { CtrCarId = "CC9" }));
        await AssertBlockedAsync("ErrHTC.CommonAppData_DealerSalesInvalidHMCTransactionLength", Deal() with { SalesType = "RETAIL" });
        await AssertBlockedAsync("ErrHTC.Dls_DealAttachFileX_CheckFileExistServer", Deal() with { AttachFiles = [new("khong-co.pdf", "a.pdf")] });
    }

    [Fact]
    public async Task CustomerInvoice_NeedsFileAllFourFieldsAndDateNotBeforeHtcInvoice()
    {
        const string pre = "ErrHTC.DealerSalesDealCreate_InputDetail";
        await AssertBlockedAsync(pre + "InvalidCusInvoiceNo", Deal(InvoicedCar(new(2026, 5, 20))));
        await AssertBlockedAsync(pre + "InvalidCusInvoiceNoOrDateOrLinkOrCodeSearch", DealWithFile(InvoicedCar(new(2026, 5, 20)) with { OS_HDDT_InvoiceLink = null }));
        await AssertBlockedAsync(pre + "InvalidCusInvoiceDate03", DealWithFile(InvoicedCar(new(2026, 5, 19))));
    }

    [Fact]
    public async Task CarOrPdiNotReady_IsBlocked()
    {
        const string pre = "ErrHTC.DealerSalesDealCreate_InputDetail_";
        await _db.ParamPdis.ExecuteUpdateAsync(s => s.SetProperty(x => x.ParamValue, "47"));
        await AssertBlockedAsync(pre + "InvalidROFinishedDate", Deal());
        await _db.DlrPdiRequestDetails.ExecuteUpdateAsync(s => s.SetProperty(x => x.ROStatus, "WIP"));
        await AssertBlockedAsync(pre + "InvalidROStatus", Deal());
        await _db.DlrPdiRequests.ExecuteUpdateAsync(s => s.SetProperty(x => x.Status, "P"));
        await AssertBlockedAsync(pre + "InvalidDlrPDIRequest", Deal());
        await _db.DeliveryOrderCars.ExecuteUpdateAsync(s => s.SetProperty(x => x.ConfirmStatus, "P"));
        await AssertBlockedAsync("ErrHTC.CmApp_DealerSales_CarInvalidCDODConfirmStatus", Deal());
        await _db.DealerDeals.ExecuteUpdateAsync(s => s.SetProperty(x => x.DealerCodeBuyer, "D02"));
        await AssertBlockedAsync("ErrHTC.CmApp_DealerSales_CarIdNotFound", Deal());
    }

    [Fact]
    public async Task CancelledContractQty_BlocksDelivery()
    {
        _db.AddRange(
            new DlrContractCancel { OrgId = Org, ContractCNo = "HUY1", ContractCancelStatus = "A" },
            new DlrContractCancelDtl { OrgId = Org, ContractCNo = "HUY1", DlrContractNo = "HD1", ModelCode = "M1", SpecCode = "S1", ColorCode = "C1", Qty = 1 });
        await _db.SaveChangesAsync();
        await AssertBlockedAsync("ErrHTC.Dlr_ContractDetail_Save_ExistDealNotAllowUpdate", Deal());   // đặt 1, hủy 1, giao 1 > 0
    }

    [Fact]
    public async Task HtcvCar_WithoutConfigOrRejected_RollsBackDeal()
    {
        await MakeCarHtcvAsync();
        Assert.Equal(503, (await CreateAsync(Deal())).Status);
        await AssertNothingSavedAsync();
        Assert.Equal(502, (await CreateAsync(Deal(), new FakeHtcv("ErrDMS.X"))).Status);
        await AssertNothingSavedAsync();
    }

    [Fact]
    public async Task HtcvCar_IsSentThenSaved()
    {
        await MakeCarHtcvAsync();
        var htcv = new FakeHtcv("0");
        var made = await CreateAsync(Deal(), htcv);
        Assert.Equal(200, made.Status);
        Assert.Contains("<strDlrContractNo>HD1/20260601.080000</strDlrContractNo>", htcv.Body);
        Assert.Contains($"<VIN>{Vin}</VIN>", htcv.Body);
        Assert.Equal(2, await _db.DealerDeals.CountAsync());
    }
}

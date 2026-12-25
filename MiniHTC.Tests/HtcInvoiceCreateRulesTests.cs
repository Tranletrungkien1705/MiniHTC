using MiniHTC.Models;
using MiniHTC.Services;
using Xunit;

namespace MiniHTC.Tests;

/// <summary>Lập hóa đơn HTC theo `VAT_HTCInvoiceCreateX_20201210` và `FrmNewHTCInvoice`; số liệu mong đợi tính tay từ công thức nguồn.</summary>
public sealed class HtcInvoiceCreateRulesTests
{
    private const string Root = HtcInvoiceImportRules.Root;

    private static HtcInvoiceCarFacts Facts()
    {
        var car = new CarVinMaster { VIN = "V1", CarId = "C1", DealerCode = "DL01", ModelCode = "ACCENT", InvoiceNoFactory = "NM1" };
        return new HtcInvoiceCarFacts("V1", car, car, HasSetup: true, FlagHtmv: true, FlagTcg: true, ActiveInvoice: "", PendingInvoice: "",
            HasTcgInvoice: true, HasDocReq: true, HasConfirmedDelivery: true, HasApprovedDelivery: true);
    }

    private static string? Check(HtcInvoiceCarFacts f, string dealer = "dl01", string source = Root, bool special = false)
        => (Record.Exception(() => HtcInvoiceCreateRules.CheckCar(f, dealer, "1", source, special)) as HtcInvoiceImportException)?.Code;

    private static HtcInvoiceCreateLine Line(string vin, string dealer = "DL01", decimal vat = 10m, string bank = "DEALER", string type = "",
        decimal price = 100m, bool test = false, HtcInvoiceCreateContract? contract = null)
    {
        var car = new CarVinMaster { VIN = vin, DealerCode = dealer, FlagTestCar = test ? "1" : "0" };
        return new HtcInvoiceCreateLine(vin, car, car, vat, bank, type, price, "", "", contract);
    }

    private static string[] Split(string source, bool special, params HtcInvoiceCreateLine[] lines)
        => HtcInvoiceCreateRules.Split(lines, source, special).Select(g => string.Join(",", g.Select(x => x.VIN))).ToArray();

    [Fact]
    public void Xe_du_dieu_kien_thi_qua_ke_ca_khi_khong_chon_dai_ly()
    {
        Assert.Null(Check(Facts()));
        Assert.Null(Check(Facts(), dealer: ""));
    }

    [Fact]
    public void Chan_tung_dieu_kien_cua_xe()
    {
        var f = Facts();
        Assert.Equal("ErrHTC.CommonAppData_CarVINNotFound", Check(f with { VinRow = null }));
        Assert.Equal("ErrHTC.CommonAppData_Mst_InvoiceSetupNotFound", Check(f with { HasSetup = false }));
        Assert.Equal("ErrHTC.VAT_HTCInvoiceCreate_VINUnMap", Check(f with { CarRow = null }));
        Assert.Equal("ErrHTC.VAT_HTCInvoiceCreate_InvalidDealerCode", Check(f, dealer: "DL02"));
        Assert.Equal("ErrHTC.VAT_HTCInvoiceCreate_ExistHTCInvoice", Check(f with { ActiveInvoice = "HD1" }));
        Assert.Equal("ErrHTC.myCheck_Mst_InvoiceSetup_FlagInvoiceHTMV_InvoiceNoFactoryNotNull",
            Check(f with { VinRow = new CarVinMaster { VIN = "V1", ModelCode = "ACCENT" } }));
        Assert.Equal("ErrHTC.myCheck_Mst_InvoiceSetup_FlagInvoiceTCG_TCGInvoiceNotExist", Check(f with { HasTcgInvoice = false }));
        Assert.Equal("ErrHTC.VAT_HTCInvoiceCreate_CarDocReqNotExist", Check(f with { HasDocReq = false }));
        Assert.Equal("ErrHTC.CarDocReqCreateDealer_NotFoundCDODA2", Check(f with { HasApprovedDelivery = false }));
    }

    [Fact]
    public void Hoa_don_dac_biet_doi_lenh_xuat_xe_thay_cho_de_nghi_giay_to()
    {
        Assert.Null(Check(Facts() with { HasDocReq = false }, special: true));
        Assert.Equal("ErrHTC.VAT_HTCInvoiceCreate_Car_DeliveryOrderNotExist", Check(Facts() with { HasConfirmedDelivery = false }, special: true));
    }

    [Theory]
    [InlineData("CO1", "HDT1", null)]
    [InlineData(null, "HDT1", "ErrHTC.VAT_HTCInvoiceCreate")]
    [InlineData("CO1", " ", "ErrHTC.VAT_HTCInvoiceCreate")]
    public void Xe_dong_thung_phai_co_nguon_goc_va_hoa_don_thung(string? cabinCo, string? cabinInvoice, string? expected)
    {
        var f = Facts();
        f.VinRow!.TypeCB = "Y";
        f.VinRow.CabinCONo = cabinCo;
        f.VinRow.CabinInvoiceNo = cabinInvoice;

        Assert.Equal(expected, Check(f));
    }

    [Fact]
    public void Hoa_don_dieu_chinh_chi_bi_chan_khi_con_hoa_don_cho_duyet()
    {
        var f = Facts() with { ActiveInvoice = "HD1" };
        Assert.Null(Check(f, source: HtcInvoiceImportRules.Adj));
        Assert.Equal("ErrHTC.VAT_HTCInvoice_VINExistInvoicePending", Check(f with { PendingInvoice = "HD1" }, source: HtcInvoiceImportRules.Adj));
    }

    [Fact]
    public void Gia_xe_tru_thiet_bi_roi_moi_tach_thue()
    {
        // 1.100.000.000 đã gồm VAT 10%
        Assert.Equal((1_100_000_000m, 1_000_000_000m, 100_000_000m), HtcInvoiceCreateRules.Amounts(1_100_000_000m, 10m, 0m));
        // trừ thiết bị 11.000.000: 1.089.000.000 / 1,1 = 990.000.000
        Assert.Equal((1_100_000_000m, 990_000_000m, 99_000_000m), HtcInvoiceCreateRules.Amounts(1_100_000_000m, 10m, 11_000_000m));
        // điều chỉnh giảm ghi số dương
        Assert.Equal((22_000_000m, 20_000_000m, 2_000_000m), HtcInvoiceCreateRules.Amounts(-22_000_000m, 10m, 0m));
    }

    [Fact]
    public void Tach_theo_thue_dai_ly_ngan_hang_loai_bao_lanh_va_xe_lai_thu()
        => Assert.Equal(new[] { "V1,V2", "V3", "V4", "V5", "V6", "V7", "V8" }, Split(Root, false,
            Line("V1"), Line("V2"), Line("V3", dealer: "DL02"), Line("V4", vat: 8m), Line("V5", bank: "VCB", type: "BL"),
            Line("V6", bank: "VCB", type: "LC"), Line("V7", test: true), Line("V8", test: true)));

    [Fact]
    public void Hoa_don_dac_biet_tach_tiep_theo_phu_luc_hop_dong()
    {
        static HtcInvoiceCreateContract Ctr(string no, string status, string bank, string type) => new(no, status, bank, type);

        Assert.Equal(new[] { "V1,V2", "V3,V4", "V5", "V6,V7", "V8,V9", "V10", "V11", "V12" }, Split(Root, true,
            Line("V1", contract: Ctr("H1", "S", "VCB", "CBU.BL")), Line("V2", contract: Ctr("H2", "S", "VCB", "CKD.BL")),
            Line("V3", contract: Ctr("H3", "S", "VCB", "CBU.LC")), Line("V4", contract: Ctr("H4", "S", "VCB", "CKD.LC")),
            Line("V5", contract: Ctr("H5", "S", "VCB", "100")),
            Line("V6", contract: Ctr("H6", "S", "VCB", "TCG.BL")), Line("V7", contract: Ctr("H7", "S", "BIDV", "TCG.BL")),
            Line("V8", contract: Ctr("H8", "NS", "VCB", "CBU.BL")), Line("V9", contract: Ctr("H8", "NS", "VCB", "CBU.BL")),
            Line("V10", contract: Ctr("H9", "NS", "VCB", "CBU.BL")), Line("V11"), Line("V12")));
        Assert.Throws<HtcInvoiceImportException>(() => Split(Root, true, Line("V1", contract: Ctr("H1", "S", "VCB", ""))));
    }

    [Fact]
    public void Dieu_chinh_tach_tang_giam_con_thay_the_giu_mot_hoa_don()
    {
        Assert.Equal(new[] { "V1,V3", "V2" }, Split(HtcInvoiceImportRules.Adj, false, Line("V1", price: 5m), Line("V2", price: -5m), Line("V3", price: 1m)));
        Assert.Equal(new[] { "V1,V2" }, Split(HtcInvoiceImportRules.Replace, false, Line("V1"), Line("V2", bank: "VCB")));
    }

    [Fact]
    public void Chan_thiet_bi_ngoai_hoa_don_va_trung_loai()
    {
        static FinHtcInvoiceDeviceDto Dev(string vin, string type) => new(vin, null, null, null, null, type, null, 10m, 1m);
        string? Code(params FinHtcInvoiceDeviceDto[] devices)
            => (Record.Exception(() => HtcInvoiceCreateRules.CheckDevices(new[] { "V1" }, Array.Empty<string>(), devices)) as HtcInvoiceImportException)?.Code;

        Assert.Null(Code(Dev("v1", "CAM"), Dev("V1", "GPS")));
        Assert.Equal("ErrHTC.VAT_HTCInvoiceCreate", Code(Dev("V2", "CAM")));
        Assert.Equal("ErrHTC.VAT_HTCInvoiceCreate_DuplicateKeyDeviceDetail", Code(Dev("V1", "CAM"), Dev("V1", "cam")));
    }
}

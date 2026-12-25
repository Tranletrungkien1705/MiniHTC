using MiniHTC.Models;
using MiniHTC.Modules.Legacy;
using Xunit;

namespace MiniHTC.Tests;

/// <summary>Quy tắc ghép Excel của FrmCapNhatThongTinHoaDon.cs:184-230.</summary>
public sealed class CarVinInvoiceImportMergerTests
{
    private static readonly DateTime Start = new(2026, 8, 5);
    private static readonly DateTime End = new(2027, 8, 5);

    private static CarVinInvoiceInfo Saved() => new()
    {
        VIN = "V1", InvoiceNoFactory = "HD1", InvoiceFactoryDate = new DateTime(2026, 8, 1), BillNo = "BILL1", CQNo = "CQ1", CONo = "CO1",
        MortageBankCode = "VCB", MortageStartDate = Start, MortageEndDate = End, RedeemDate = new DateTime(2026, 12, 1),
        InvoiceFactorySearch = "S1", InvoiceSpecName = "SPEC1", InvoiceNoTransferred = "CG1", InvoiceTransferredSearch = "CS1",
        InvoiceTransferredDate = new DateTime(2026, 9, 1)
    };

    private static (string Code, string Vin, string Message)? Check(CarVinInvoiceInfo excel, CarVinInvoiceInfo? saved, CarVinMaster? car)
        => CarVinInvoiceImportMerger.Check(new[] { excel },
            saved is null ? new Dictionary<string, CarVinInvoiceInfo>() : new Dictionary<string, CarVinInvoiceInfo> { [saved.VIN] = saved },
            car is null ? new Dictionary<string, CarVinMaster>() : new Dictionary<string, CarVinMaster> { [car.VIN] = car });

    [Fact]
    public void O_trong_giu_gia_tri_cu_o_co_gia_tri_thi_ghi_de()
    {
        var row = Saved();
        CarVinInvoiceImportMerger.Apply(row, new CarVinInvoiceInfo { VIN = "V1", BillNo = "BILL2", CQNo = "", CONo = "  " });

        var expected = Saved();
        expected.BillNo = "BILL2";
        Assert.Equivalent(expected, row, strict: true);
    }

    [Fact]
    public void Gia_tri_hieu_luc_lay_excel_roi_ban_da_nhap_roi_ho_so_xe()
    {
        Assert.Equal("A", CarVinInvoiceImportMerger.Pick("A", "B", "C"));
        Assert.Equal("B", CarVinInvoiceImportMerger.Pick(" ", "B", "C"));
        Assert.Equal("C", CarVinInvoiceImportMerger.Pick(null, "", "C"));
    }

    [Fact]
    public void Vin_khong_ton_tai_thi_chan()
    {
        var bad = Check(new CarVinInvoiceInfo { VIN = "V9", BillNo = "B" }, null, new CarVinMaster { VIN = "V1" });
        Assert.Equal("CommonAppData_CarVINNotFound", bad?.Code);
        Assert.Equal("V9", bad?.Vin);
    }

    [Fact]
    public void Ngay_het_the_chap_so_voi_ngay_bat_dau_dang_luu()
    {
        var car = new CarVinMaster { VIN = "V1", MortageStartDate = Start };
        var early = new CarVinInvoiceInfo { VIN = "V1", MortageEndDate = Start.AddDays(-1) };

        Assert.Equal("InvalidMortageEndDate", Check(early, Saved(), car)?.Code);
        Assert.Equal("InvalidMortageEndDate", Check(early, null, car)?.Code);
        Assert.Null(Check(new CarVinInvoiceInfo { VIN = "V1", MortageEndDate = Start }, Saved(), car));
        Assert.Null(Check(new CarVinInvoiceInfo { VIN = "V1", BillNo = "B" }, null, car));
    }
}

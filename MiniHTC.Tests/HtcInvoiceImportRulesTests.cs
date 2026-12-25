using MiniHTC.Models;
using MiniHTC.Services;
using Xunit;

namespace MiniHTC.Tests;

/// <summary>Quy tắc VAT_HTCInvoice_ImportX_20201210; số liệu mong đợi tính tay từ công thức nguồn.</summary>
public sealed class HtcInvoiceImportRulesTests
{
    private static readonly HtcInvoiceImportSpec Vat10 = new("Ô tô con", 5, "Tucson 2.0", 10m);

    // DonGia = 1, VAT = 99 trong payload: phải bị bỏ qua.
    private static FinImportHtcRowDto Row(string vin, string source = "INVOICEROOT", string? refNo = null)
        => new(vin, "dl01", "0000123", "2026-12-20", null, null, source, "K26TAA", refNo, 1m, 99m);

    private static CarVinMaster Car(string vin, decimal? price, decimal? invoiced = null)
        => new() { VIN = vin, DealerCode = "DL01", ActualSpec = "SPEC1", UnitPriceActual = price, TInvoicePrice = invoiced };

    [Fact]
    public void Gia_va_vat_lay_tu_he_thong_va_gom_theo_vat_va_ngan_hang()
    {
        var groups = HtcInvoiceImportRules.Group(new[]
        {
            HtcInvoiceImportRules.BuildLine(Row("V1"), Car("V1", 850_000_000m, 500m), Vat10, null),
            HtcInvoiceImportRules.BuildLine(Row("V2"), Car("V2", 700_000_000m), Vat10, "DEALER"),
            HtcInvoiceImportRules.BuildLine(Row("V3"), Car("V3", 700_000_000m), Vat10, "vcb"),
            HtcInvoiceImportRules.BuildLine(Row("V4"), Car("V4", 700_000_000m), Vat10 with { VAT = 8m, NumberOfSeats = 0 }, null)
        });

        Assert.Equal(new[] { ("DEALER", 10m, 1_550_000_000m), ("VCB", 10m, 700_000_000m), ("DEALER", 8m, 700_000_000m) },
            groups.Select(g => (g.Key.BankCode, g.Key.Vat, g.Sum(x => x.UnitPrice))));
        Assert.All(groups, g => Assert.Equal("NORMAL", g.Key.AdjType));
        Assert.Equal("Ô tô con 5 chỗ ngồi hiệu HYUNDAI mới 100%", groups[0].First().BrandName);
        Assert.Equal("Ô tô con hiệu HYUNDAI mới 100%", groups[2].First().BrandName);
    }

    [Theory]
    [InlineData(820, 850, -30, "ADJDESCREASE")]
    [InlineData(900, 850, 50, "ADJINCREASE")]
    public void Dieu_chinh_lay_chenh_lech_voi_gia_da_xuat(int actual, int invoiced, int diff, string adjType)
    {
        var line = HtcInvoiceImportRules.BuildLine(Row("V1", "INVOICEADJ", "HD1"), Car("V1", actual, invoiced), Vat10, null);

        Assert.Equal((decimal)diff, line.UnitPrice);
        Assert.Equal(adjType, line.Key.AdjType);
    }

    [Fact]
    public void Gia_bang_0_thi_chan_ca_lo()
    {
        var ok = HtcInvoiceImportRules.BuildLine(Row("V1"), Car("V1", 850m), Vat10, null);
        var blocked = new[]
        {
            HtcInvoiceImportRules.BuildLine(Row("V2"), Car("V2", null), Vat10, null),
            HtcInvoiceImportRules.BuildLine(Row("V3"), null, null, null),
            HtcInvoiceImportRules.BuildLine(Row("V4", "INVOICEADJ", "HD1"), Car("V4", 850m, 850m), Vat10, null)
        };

        foreach (var line in blocked)
        {
            var ex = Assert.Throws<HtcInvoiceImportException>(() => HtcInvoiceImportRules.Group(new[] { ok, line }));
            Assert.Equal("ErrHTC.VAT_HTCInvoice_ImportX_Car_Car_InvalidValues", ex.Code);
            Assert.Contains(line.VIN, ex.Message);
        }
    }

    [Fact]
    public void Thiet_bi_lay_gia_hieu_luc_moi_nhat_va_chan_trung_ngay()
    {
        var today = new DateTime(2026, 12, 20);
        var types = new Dictionary<string, string> { ["CAM"] = "Camera hành trình" };
        var devices = new[] { new DeviceCar { VIN = "V1", DeviceTypeCode = "CAM", SpecCode = "SPEC1" } };
        DevicePrice Price(string code, DateTime date, decimal price, string status = "1")
            => new() { SpecCode = "SPEC1", DeviceTypeCode = "CAM", DeviceCode = code, EffectiveDate = date, Price = price, Status = status };
        var prices = new List<DevicePrice>
        {
            Price("C1", new DateTime(2026, 1, 1), 1_000_000m),
            Price("C2", new DateTime(2026, 6, 1), 1_200_000m),
            Price("C3", new DateTime(2027, 1, 1), 9_000_000m),
            Price("C4", new DateTime(2026, 7, 1), 9_000_000m, "0")
        };
        var cars = new[] { Car("V1", 850m) };

        var picked = Assert.Single(HtcInvoiceImportRules.PickDevices(cars, devices, prices, types, today));
        Assert.Equal("C2", picked.Price.DeviceCode);

        prices.Add(Price("C5", new DateTime(2026, 6, 1), 1_300_000m));
        var ex = Assert.Throws<HtcInvoiceImportException>(() => HtcInvoiceImportRules.PickDevices(cars, devices, prices, types, today));
        Assert.Equal("ErrHTC.VAT_HTCInvoiceCreate_DuplicateKeyDeviceDetail", ex.Code);
    }

    [Fact]
    public void Tong_gia_da_xuat_tru_dieu_chinh_giam_va_bo_hoa_don_huy()
    {
        var lines = new[] { (850m, "F", "NORMAL"), (30m, "F", "ADJDESCREASE"), (50m, "P", "ADJINCREASE"), (850m, "C", "") };

        Assert.Equal(820m, HtcInvoiceImportRules.SumInvoiced(lines, finishedOnly: true));
        Assert.Equal(870m, HtcInvoiceImportRules.SumInvoiced(lines, finishedOnly: false));
    }

    [Theory]
    [InlineData("INVOICEADJ", "INVOICEROOT", true)]
    [InlineData("INVOICEADJ", "INVOICEREPLACE", true)]
    [InlineData("INVOICEADJ", "INVOICEADJ", false)]
    [InlineData("INVOICEREPLACE", "INVOICEROOT", true)]
    [InlineData("INVOICEREPLACE", "INVOICEREPLACE", false)]
    [InlineData("INVOICEREPLACE", "INVOICEADJ", false)]
    public void Loai_hoa_don_tham_chieu(string source, string refSource, bool allowed)
        => Assert.Equal(allowed, HtcInvoiceImportRules.IsRefAllowed(source, refSource));
}

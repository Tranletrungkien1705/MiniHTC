using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using MiniHTC.Data;
using MiniHTC.Models;
using MiniHTC.Services;
using Xunit;

namespace MiniHTC.Tests;

/// <summary>Số liệu tính tay theo `VAT_TCGInvoice_ImportX_New20201210` (BizHTC.HDDTIntergration.cs:16389).</summary>
public sealed class TcgInvoiceImportPricingTests
{
    private static readonly Guid Org = Guid.NewGuid();

    private static async Task<(SqliteConnection Cn, AppDbContext Db)> OpenAsync()
    {
        var cn = new SqliteConnection("DataSource=:memory:");
        await cn.OpenAsync();
        var db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(cn).Options);
        await db.Database.EnsureCreatedAsync();
        await ExecAsync(cn, @"
            CREATE TABLE Fin_VAT_TCGInvoice (TCGInvoiceCode TEXT PRIMARY KEY, SourceInvoiceCode TEXT, InvoiceAdjType TEXT, RefNo TEXT NOT NULL DEFAULT '',
                VatTCGStatus TEXT, LogLUDateTime TEXT, LogLUBy TEXT);
            CREATE TABLE Fin_VAT_TCGInvoiceDetail (TCGInvoiceCode TEXT, VIN TEXT, TCGUnitPrice REAL, TCGStatusDetail TEXT, LogLUDateTime TEXT, LogLUBy TEXT);");
        return (cn, db);
    }

    private static async Task<object?> ExecAsync(SqliteConnection cn, string sql)
    {
        await using var cmd = cn.CreateCommand();
        cmd.CommandText = sql;
        return await cmd.ExecuteScalarAsync();
    }

    private static Task InvoiceAsync(SqliteConnection cn, string code, string source, string adjType, string refNo, string vin, int price, string status = "F")
        => ExecAsync(cn, $@"
            INSERT INTO Fin_VAT_TCGInvoice (TCGInvoiceCode, SourceInvoiceCode, InvoiceAdjType, RefNo, VatTCGStatus) VALUES ('{code}','{source}','{adjType}','{refNo}','{status}');
            INSERT INTO Fin_VAT_TCGInvoiceDetail (TCGInvoiceCode, VIN, TCGUnitPrice, TCGStatusDetail) VALUES ('{code}','{vin}',{price},'{status}');");

    private static CarVinMaster Car(string vin, decimal? price, string spec = "ACC-AT", Guid? org = null)
        => new() { OrgId = org ?? Org, VIN = vin, SpecCode = spec, ActualSpec = spec, TCGUnitPrice = price };

    // Giá và VAT gõ tay trong payload (1 đồng, 99%) phải bị bỏ qua.
    private static FinImportTcgRowDto Row(string vin, string source = "INVOICEROOT", string? refNo = null)
        => new(vin, "DL01", "0000001", "2026-12-20", null, null, source, "TG/26E", refNo, 1m, 99m);

    [Fact]
    public async Task Hoa_don_goc_lay_gia_xe_va_VAT_danh_muc_roi_tach_nhom_theo_VAT()
    {
        var (cn, db) = await OpenAsync();
        await using var _ = cn; await using var __ = db;
        db.CarVinMasters.AddRange(Car("VIN1", 500_000_000m), Car("VIN2", 520_000_000m), Car("VIN3", 700_000_000m, "TRUCK"), Car("VIN1", 9m, org: Guid.NewGuid()));
        db.CarInvoiceSpecs.AddRange(
            new CarInvoiceSpec { OrgId = Org, SpecCode = "ACC-AT", VehiclesType = "Ô tô con", NumberOfSeats = 5, CarType = "ACCENT", VAT = 10m },
            new CarInvoiceSpec { OrgId = Org, SpecCode = "TRUCK", VehiclesType = "Ô tô tải", NumberOfSeats = 0, CarType = "PORTER", VAT = 8m });
        await db.SaveChangesAsync();

        var (lines, error) = await TcgInvoiceImportPricing.BuildLinesAsync(db, Org, cn, [Row("vin1"), Row("VIN2"), Row("VIN3")]);

        Assert.Null(error);
        var groups = lines.GroupBy(x => x.GroupKey).ToList();
        Assert.Equal(2, groups.Count);
        Assert.Equal(1_020_000_000m, groups[0].Sum(x => x.Amount));
        Assert.Equal(10m, groups[0].First().Vat);
        Assert.Equal(8m, groups[1].Single().Vat);
        Assert.All(lines, x => Assert.Equal("NORMAL", x.InvoiceAdjType));
        Assert.Equal("Ô tô con 5 chỗ ngồi hiệu HYUNDAI mới 100%", lines[0].BrandName);
        Assert.Equal("Ô tô tải hiệu HYUNDAI mới 100%", lines[2].BrandName);
    }

    [Fact]
    public async Task Hoa_don_dieu_chinh_lay_phan_chenh_va_tach_tang_giam()
    {
        var (cn, db) = await OpenAsync();
        await using var _ = cn; await using var __ = db;
        db.CarVinMasters.AddRange(Car("VIN1", 530_000_000m), Car("VIN2", 480_000_000m));
        await db.SaveChangesAsync();
        // VIN1 đã xuất 500tr - 10tr (điều chỉnh giảm) = 490tr; hóa đơn đã hủy không tính.
        await InvoiceAsync(cn, "HD1", "INVOICEROOT", "NORMAL", "", "VIN1", 500_000_000);
        await InvoiceAsync(cn, "HD1A", "INVOICEADJ", "ADJDESCREASE", "HD1", "VIN1", 10_000_000);
        await InvoiceAsync(cn, "HD0", "INVOICEROOT", "NORMAL", "", "VIN1", 111, "C");
        await InvoiceAsync(cn, "HD2", "INVOICEROOT", "NORMAL", "", "VIN2", 500_000_000);

        var (lines, error) = await TcgInvoiceImportPricing.BuildLinesAsync(db, Org, cn, [Row("VIN1", "INVOICEADJ", "HD1"), Row("VIN2", "INVOICEADJ", "HD2")]);

        Assert.Null(error);
        Assert.Equal((40_000_000m, "ADJINCREASE"), (lines[0].Amount, lines[0].InvoiceAdjType));
        Assert.Equal((20_000_000m, "ADJDESCREASE"), (lines[1].Amount, lines[1].InvoiceAdjType));
        Assert.NotEqual(lines[0].GroupKey, lines[1].GroupKey);
    }

    [Fact]
    public async Task Gia_bang_0_bi_chan()
    {
        var (cn, db) = await OpenAsync();
        await using var _ = cn; await using var __ = db;
        db.CarVinMasters.AddRange(Car("VIN1", null), Car("VIN2", 500_000_000m), Car("VIN9", 500_000_000m, org: Guid.NewGuid()));
        await db.SaveChangesAsync();
        await InvoiceAsync(cn, "HD2", "INVOICEROOT", "", "", "VIN2", 500_000_000);

        Assert.Contains("chưa có đơn giá TCG", (await TcgInvoiceImportPricing.BuildLinesAsync(db, Org, cn, [Row("VIN1")])).Error);
        Assert.Contains("không có chênh lệch", (await TcgInvoiceImportPricing.BuildLinesAsync(db, Org, cn, [Row("VIN2", "INVOICEADJ", "HD2")])).Error);
        // Xe của tổ chức khác coi như không có.
        Assert.Contains("VIN9", (await TcgInvoiceImportPricing.BuildLinesAsync(db, Org, cn, [Row("VIN9")])).Error);
    }

    [Fact]
    public async Task Thay_the_huy_hoa_don_goc_va_chan_tham_chieu_sai()
    {
        var (cn, db) = await OpenAsync();
        await using var _ = cn; await using var __ = db;
        await InvoiceAsync(cn, "HD1", "INVOICEROOT", "NORMAL", "", "VIN1", 500);
        await InvoiceAsync(cn, "HD2", "INVOICEROOT", "NORMAL", "", "VIN2", 500);
        await InvoiceAsync(cn, "HD2A", "INVOICEADJ", "ADJINCREASE", "HD2", "VIN2", 20);

        await using var tx = await cn.BeginTransactionAsync();
        async Task<string?> Apply(string source, string refNo, string vin)
            => (await TcgInvoiceImportPricing.ApplyReferenceAsync(cn, tx, source, refNo, [vin], "2026-12-20 10:00:00", "tester"))?.Code;

        Assert.Equal("ErrHTC.VAT_TCGInvoiceCreate_InvalidRefNo", await Apply("INVOICEADJ", "KHONGCO", "VIN1"));
        Assert.Equal("ErrHTC.VAT_TCGInvoice_CheckExistVINInInvoiceReplaceAndAdj", await Apply("INVOICEADJ", "HD1", "VIN2"));
        Assert.Equal("ErrHTC.VAT_TCGInvoice_CheckAllSourceInvoiceCode_InvalidCheckAllSourceInvoiceCode", await Apply("INVOICEADJ", "HD2A", "VIN2"));
        Assert.Equal("ErrHTC.VAT_TCGInvoice_CheckExistInvoiceReplaceOrAdj", await Apply("INVOICEREPLACE", "HD2", "VIN2"));

        Assert.Null(await Apply("INVOICEREPLACE", "HD1", "VIN1"));
        // Hóa đơn gốc đã hủy nên lần thay thế thứ hai bị chặn.
        Assert.Equal("ErrHTC.VAT_TCGInvoiceCreate_InvalidRefNo", await Apply("INVOICEREPLACE", "HD1", "VIN1"));
        await tx.CommitAsync();
        Assert.Equal("C", await ExecAsync(cn, "SELECT VatTCGStatus FROM Fin_VAT_TCGInvoice WHERE TCGInvoiceCode = 'HD1'"));
        Assert.Equal("C", await ExecAsync(cn, "SELECT TCGStatusDetail FROM Fin_VAT_TCGInvoiceDetail WHERE TCGInvoiceCode = 'HD1'"));
        Assert.Equal(0m, await TcgInvoiceImportPricing.InvoicedPriceAsync(cn, "VIN1"));
    }

    [Fact]
    public async Task Cap_nhat_hoa_don_nha_may_chi_dien_gia_cho_xe_chua_co()
    {
        var (cn, db) = await OpenAsync();
        await using var _ = cn; await using var __ = db;
        db.TcgSalePrices.Add(new TcgSalePrice { OrgId = Org, SpecCode = "ACC-AT", UnitPrice = 450_000_000m });
        await db.SaveChangesAsync();
        CarVinMaster chuaCo = Car("VIN1", null), daCo = Car("VIN2", 1m), khongCoBangGia = Car("VIN3", null, "KHAC");

        await TcgInvoiceImportPricing.FillUnitPriceAsync(db, Org, [chuaCo, daCo, khongCoBangGia]);

        Assert.Equal(450_000_000m, chuaCo.TCGUnitPrice);
        Assert.Equal(1m, daCo.TCGUnitPrice);
        Assert.Null(khongCoBangGia.TCGUnitPrice);
    }
}

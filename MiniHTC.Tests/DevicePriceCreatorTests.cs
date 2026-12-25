using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using MiniHTC.Data;
using MiniHTC.Models;
using MiniHTC.Modules.Legacy;
using Xunit;

namespace MiniHTC.Tests;

public sealed class DevicePriceCreatorTests
{
    private static readonly Guid Org = Guid.NewGuid();
    private static readonly Guid OtherOrg = Guid.NewGuid();
    private static readonly DateTime Now = new(2026, 12, 20, 14, 30, 0);
    private static readonly DevicePriceDto Valid = new(" sp1 ", "mô tả gửi lên", "cam", "dv1", " Camera lùi ", 1_500_000m, 8m, new DateTime(2026, 12, 1, 9, 0, 0), null);

    private static async Task<(SqliteConnection Cn, AppDbContext Db)> OpenAsync()
    {
        var cn = new SqliteConnection("DataSource=:memory:");
        await cn.OpenAsync();
        var db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(cn).Options);
        await db.Database.EnsureCreatedAsync();
        db.CarSpecs.Add(new CarSpec { OrgId = Org, SpecCode = "SP1", SpecDesc = "Tucson 2.0" });
        db.CarSpecs.Add(new CarSpec { OrgId = Org, SpecCode = "SP2" });
        db.CarSpecs.Add(new CarSpec { OrgId = OtherOrg, SpecCode = "SP3" });
        // Cặp loại thiết bị và spec đã ngừng hoạt động vẫn được nhận như nguồn.
        db.DeviceTypeSpecs.Add(new DeviceTypeSpec { OrgId = Org, DeviceTypeCode = "Cam", SpecCode = "SP1", FlagActive = "0" });
        db.DeviceTypeSpecs.Add(new DeviceTypeSpec { OrgId = Org, DeviceTypeCode = "GPS", SpecCode = "SP1" });
        db.DeviceTypeSpecs.Add(new DeviceTypeSpec { OrgId = OtherOrg, DeviceTypeCode = "CAM", SpecCode = "SP2" });
        await db.SaveChangesAsync();
        return (cn, db);
    }

    [Fact]
    public async Task Them_gia_hop_le_tinh_gia_gom_vat()
    {
        var (cn, db) = await OpenAsync();
        await using var _ = cn; await using var __ = db;

        Assert.Null((await DevicePriceCreator.CreateAsync(db, Org, Valid, Now)).Code);
        db.ChangeTracker.Clear();
        var row = await db.DevicePrices.SingleAsync();
        Assert.Equal((Org, "SP1", "CAM", "DV1", "Camera lùi"), (row.OrgId, row.SpecCode, row.DeviceTypeCode, row.DeviceCode, row.DeviceName));
        Assert.Equal("Tucson 2.0", row.SpecDescription);
        Assert.Equal(1_620_000m, row.PriceVAT);   // 1.500.000 * (1 + 8 * 0,01)
        Assert.Equal(new DateTime(2026, 12, 1), row.EffectiveDate);
        Assert.Equal("1", row.Status);
    }

    [Fact]
    public async Task Trung_khoa_thi_bao_loi_va_giu_gia_cu()
    {
        var (cn, db) = await OpenAsync();
        await using var _ = cn; await using var __ = db;
        // Dòng của tổ chức khác không tính là trùng.
        db.DevicePrices.Add(new DevicePrice { OrgId = OtherOrg, SpecCode = "SP1", DeviceTypeCode = "CAM", DeviceCode = "DV1", EffectiveDate = new DateTime(2026, 12, 1) });
        await db.SaveChangesAsync();
        Assert.Null((await DevicePriceCreator.CreateAsync(db, Org, Valid, Now)).Code);

        var dup = await DevicePriceCreator.CreateAsync(db, Org, Valid with { Price = 9m }, Now);

        Assert.Equal("ErrHTC.CommonAppData_Mst_DevicePrice_SpecExist", dup.Code);
        Assert.Null(dup.Row);
        db.ChangeTracker.Clear();
        Assert.Equal(1_500_000m, (await db.DevicePrices.SingleAsync(x => x.OrgId == Org)).Price);

        // Khóa gồm cả loại thiết bị và ngày hiệu lực: khác một trong hai là giá mới.
        Assert.Null((await DevicePriceCreator.CreateAsync(db, Org, Valid with { DeviceTypeCode = "GPS" }, Now)).Code);
        Assert.Null((await DevicePriceCreator.CreateAsync(db, Org, Valid with { EffectiveDate = new DateTime(2026, 12, 2) }, Now)).Code);
        Assert.Equal(3, await db.DevicePrices.CountAsync(x => x.OrgId == Org));
    }

    public static TheoryData<DevicePriceDto, string> Blocked => new()
    {
        { Valid with { SpecCode = " " }, "Mã Spec không được trống!" },
        { Valid with { DeviceTypeCode = null }, "Mã loại thiết bị không được trống!" },
        { Valid with { DeviceCode = "" }, "Mã thiết bị không được trống!" },
        { Valid with { DeviceName = " " }, "Tên thiết bị xuất hóa đơn không được trống!" },
        { Valid with { Price = null }, "Giá thiết bị không được trống!" },
        { Valid with { Price = 10.5m }, "Giá thiết bị phải là số nguyên!" },
        { Valid with { Price = -1m }, "Giá thiết bị phải >= 0!" },
        { Valid with { VAT = null }, "VAT(%) không được trống!" },
        { Valid with { VAT = -0.1m }, "VAT(%) phải >= 0 và <= 100!" },
        { Valid with { VAT = 100.1m }, "VAT(%) phải >= 0 và <= 100!" },
        { Valid with { EffectiveDate = null }, "Ngày hiệu lực không được trống!" },
        { Valid with { EffectiveDate = new DateTime(1899, 12, 31) }, "Ngày hiệu lực phải từ 1900-01-01 đến 2100-01-01!" },
        { Valid with { SpecCode = "SP3" }, "Mã Spec 'SP3' không tồn tại trong hệ thống!" },
        { Valid with { SpecCode = "SP2" }, "Mã loại thiết bị 'CAM' và Mã Spec 'SP2' không tồn tại trong hệ thống!" },
    };

    [Theory]
    [MemberData(nameof(Blocked))]
    public async Task Du_lieu_sai_bi_chan_va_khong_ghi(DevicePriceDto dto, string message)
    {
        var (cn, db) = await OpenAsync();
        await using var _ = cn; await using var __ = db;

        var result = await DevicePriceCreator.CreateAsync(db, Org, dto, Now);

        Assert.Equal(message, result.Message);
        Assert.Null(result.Row);
        Assert.Equal(0, await db.DevicePrices.CountAsync());
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(0, 100)]
    public async Task Gia_0_va_vat_hai_dau_khoang_duoc_nhan(int price, int vat)
    {
        var (cn, db) = await OpenAsync();
        await using var _ = cn; await using var __ = db;

        Assert.Null((await DevicePriceCreator.CreateAsync(db, Org, Valid with { Price = price, VAT = vat }, Now)).Code);
    }
}

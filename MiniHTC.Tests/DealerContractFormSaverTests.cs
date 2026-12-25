using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using MiniHTC.Data;
using MiniHTC.Models;
using MiniHTC.Modules.Legacy;
using Xunit;

namespace MiniHTC.Tests;

/// <summary>Lưu mẫu in hợp đồng đại lý theo `Dlr_Mst_DealerContractForm_SaveX_New20181119` (2010.HTC).</summary>
public sealed class DealerContractFormSaverTests : IAsyncLifetime
{
    private static readonly Guid Org = TenantContext.DefaultOrgId;
    private static readonly DateTime Now = new(2026, 6, 1, 8, 0, 0);
    private readonly SqliteConnection _cn = new("DataSource=:memory:");
    private AppDbContext _db = null!;

    public async Task InitializeAsync()
    {
        await _cn.OpenAsync();
        _db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(_cn).Options);
        await _db.Database.EnsureCreatedAsync();
        _db.AddRange(
            new Dealer { OrgId = Org, DealerCode = "D01", FlagActive = "1" },
            new Dealer { OrgId = Org, DealerCode = "D02", FlagActive = "0" },
            new Dealer { OrgId = Guid.NewGuid(), DealerCode = "D03", FlagActive = "1" });
        await _db.SaveChangesAsync();
    }

    public async Task DisposeAsync() { await _db.DisposeAsync(); await _cn.DisposeAsync(); }

    private static DealerContractFormDto Dto(string dealer, string fno) => new(dealer, fno, "Mẫu", null);

    [Fact]
    public async Task Luu_moi_du_dieu_khoan_va_dien_bao_hanh_mac_dinh()
    {
        var (row, _, error) = await DealerContractFormSaver.SaveAsync(_db, Org, Dto(" d01 ", "mau1") with
        {
            Note = " n ", Promotion = "km", TimePayment = "tt", MethodPayment = "ck", TimeAndAddressDelivery = "gx",
            TimeOwnerTransfer = "st", RightAndResponsibilityPartySeller = "ban", RightAndResponsibilityPartyBuyer = "mua", OtherTerms = "khac",
        }, Now, "u1");

        Assert.Null(error);
        Assert.Equal(("D01", "MAU1", "1"), (row!.DealerCode, row.ContractFNo, row.FlagActive));
        Assert.Equal(new[] { "n", "km", "tt", "ck", "gx", "st", "ban", "mua", "khac" }, new[]
        {
            row.Note, row.Promotion, row.TimePayment, row.MethodPayment, row.TimeAndAddressDelivery,
            row.TimeOwnerTransfer, row.RightAndResponsibilityPartySeller, row.RightAndResponsibilityPartyBuyer, row.OtherTerms,
        });
        Assert.StartsWith("a. Bên A có nghĩa vụ cung cấp cho bên B 01 sổ bảo hành", row.Warrantly);
        Assert.Contains("100.000 (Một trăm nghìn) Km hoặc 36 tháng", row.Warrantly);
    }

    [Fact]
    public async Task Hai_mau_cua_mot_dai_ly_tach_dong_va_luu_lai_giu_nguoi_tao()
    {
        await DealerContractFormSaver.SaveAsync(_db, Org, Dto("D01", "MAU1") with { Promotion = "cũ", Note = "giữ", Warrantly = "bh riêng" }, Now, "u1");
        await DealerContractFormSaver.SaveAsync(_db, Org, Dto("D01", "MAU2") with { Promotion = "mẫu 2" }, Now, "u1");
        await DealerContractFormSaver.SaveAsync(_db, Org, Dto("D01", "MAU1") with { Promotion = "" }, Now.AddDays(1), "u2");

        var rows = await _db.DealerContractForms.AsNoTracking().OrderBy(x => x.ContractFNo).ToListAsync();
        Assert.Equal(2, rows.Count);
        Assert.Equal(("", "giữ", "bh riêng"), (rows[0].Promotion, rows[0].Note, rows[0].Warrantly));
        Assert.Equal((Now, "u1", "u2"), (rows[0].CreatedDate!.Value, rows[0].CreatedBy, rows[0].LogLUBy));
        Assert.Equal("mẫu 2", rows[1].Promotion);
    }

    [Theory]
    [InlineData("D02", "MAU1")]   // đại lý ngừng hoạt động
    [InlineData("D03", "MAU1")]   // đại lý của tổ chức khác
    [InlineData("", "MAU1")]
    [InlineData("D01", " ")]
    public async Task Sai_dai_ly_hoac_thieu_ma_thi_chan(string dealer, string fno)
    {
        var (row, _, error) = await DealerContractFormSaver.SaveAsync(_db, Org, Dto(dealer, fno), Now, "u1");

        Assert.Null(row);
        Assert.NotNull(error);
        Assert.False(await _db.DealerContractForms.AnyAsync());
    }

    [Fact]
    public async Task Dieu_khoan_qua_4000_ky_tu_thi_chan()
    {
        Assert.Null((await DealerContractFormSaver.SaveAsync(_db, Org, Dto("D01", "M") with { Note = new string('x', 4000) }, Now, "u1")).Error);
        Assert.NotNull((await DealerContractFormSaver.SaveAsync(_db, Org, Dto("D01", "M") with { Note = new string('x', 4001) }, Now, "u1")).Error);
    }
}

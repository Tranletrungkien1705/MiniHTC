using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using MiniHTC.Data;
using MiniHTC.Models;
using MiniHTC.Modules.Legacy;
using Xunit;

namespace MiniHTC.Tests;

public sealed class TranspFeeVersionWriterTests : IAsyncLifetime
{
    private static readonly Guid Org = Guid.NewGuid();
    private static readonly Guid OtherOrg = Guid.NewGuid();
    private static readonly DateTime Now = new(2026, 12, 25, 9, 0, 0);
    private readonly SqliteConnection _cn = new("DataSource=:memory:");
    private AppDbContext _db = null!;

    public async Task InitializeAsync()
    {
        await _cn.OpenAsync();
        _db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(_cn).Options);
        await _db.Database.EnsureCreatedAsync();
        _db.MstDistricts.AddRange(
            new MstDistrict { OrgId = Org, ProvinceCode = "HN", DistrictCode = "CG" },
            new MstDistrict { OrgId = Org, ProvinceCode = "HP", DistrictCode = "LC" });
        _db.Transporters.AddRange(new Transporter { OrgId = Org, TransporterCode = "T1" }, new Transporter { OrgId = Org, TransporterCode = "T2" });
        _db.CarModelStds.AddRange(new CarModelStd { OrgId = Org, ModelCode = "M1" }, new CarModelStd { OrgId = Org, ModelCode = "M2" });
        _db.TranspFees.AddRange(
            new TranspFee { OrgId = Org, FlagPenaltyVer = "1", ValBased = 300000m },
            new TranspFee { OrgId = Org, TFVCode = "TFVCU", ProvinceCodeFrom = "HN", ProvinceCodeTo = "HP", TransporterCode = "T1", ModelCode = "M1", ValFee = 7m },
            new TranspFee { OrgId = OtherOrg, TFVCode = "TFVKHAC", ValFee = 9m });
        _db.TranspFeeVers.Add(new TranspFeeVer { OrgId = OtherOrg, TFVCode = "TFVKHAC" });
        await _db.SaveChangesAsync();
    }

    public async Task DisposeAsync()
    {
        await _db.DisposeAsync();
        await _cn.DisposeAsync();
    }

    private static TranspFeeLine Line(string pFrom = "HN", string dFrom = "CG", string pTo = "HP", string dTo = "LC",
        string transporter = "T1", string model = "M1", decimal fee = 100m) => new(pFrom, dFrom, pTo, dTo, transporter, model, fee, 2);

    private Task<TranspFeeVersionResult> Create(string code, params TranspFeeLine[] lines) =>
        TranspFeeVersionWriter.CreateAsync(_db, Org, code, lines, "admin", Now);

    [Fact]
    public async Task Tach_danh_sach_sinh_chieu_nguoc_va_thay_phien_ban_cu()
    {
        // 2 model x 2 nhà vận tải x 2 chiều = 8 dòng phí; ảnh chụp giữ 1 dòng nhập.
        var first = await Create("TFV01", Line("hn", " cg ", transporter: "T1, t2", model: "M1,M2"));
        Assert.Null(first.Error);
        Assert.Equal((8, 1), (first.FeeRows, first.HistRows));
        Assert.Equal(4, await _db.TranspFees.CountAsync(f => f.TFVCode == "TFV01" && f.ProvinceCodeFrom == "HP" && f.DistrictCodeTo == "CG" && f.ValFee == 100m));
        Assert.Equal("T1, T2", (await _db.TranspFeeHists.SingleAsync(h => h.TFVCode == "TFV01")).TransporterCode);

        Assert.Null((await Create("TFV02", Line(fee: 200m), Line("HP", "LC", "HN", "CG", fee: 200m))).Error);

        var fees = await _db.TranspFees.AsNoTracking().Where(f => f.OrgId == Org && f.FlagPenaltyVer == null).ToListAsync();
        Assert.Equal(2, fees.Count); // hai chiều nhập trùng với chiều tự sinh nên DISTINCT còn 2
        Assert.All(fees, f => Assert.Equal("TFV02", f.TFVCode));
        Assert.Equal("TFV02", (await _db.TranspFeeVers.SingleAsync(v => v.OrgId == Org && v.FlagActive == "1")).TFVCode);
        Assert.Equal(1, await _db.TranspFees.CountAsync(f => f.OrgId == Org && f.FlagPenaltyVer == "1"));
        Assert.Equal(7m, (await _db.TranspFeeHists.SingleAsync(h => h.TFVCode == "TFVCU")).ValFee);
        Assert.Equal("1", (await _db.TranspFeeVers.SingleAsync(v => v.OrgId == OtherOrg)).FlagActive);
        Assert.Equal(1, await _db.TranspFees.CountAsync(f => f.OrgId == OtherOrg));

        var list = await TranspFeeVersionWriter.ListAsync(_db, Org);
        Assert.Equal(new[] { "TFV01", "TFV02", "TFVCU" }, list.Select(v => v.TfvCode).Order(StringComparer.Ordinal));
        Assert.Equal(2, list.Single(v => v.TfvCode == "TFV02").Rows);
    }

    [Fact]
    public async Task Du_lieu_sai_thi_chan_va_khong_ghi_gi()
    {
        async Task Blocked(string code, params TranspFeeLine[] lines)
        {
            Assert.Equal(code, (await Create("TFV01", lines)).Code);
            Assert.False(_db.ChangeTracker.HasChanges());
        }

        await Blocked("ErrHTC.Mst_TranspFeeVerCreate_TableDetailBeBlank");
        await Blocked("ErrHTC.Mst_TranspFeeVerCreate_DuplicateKeyDetail", Line(), Line("hn", transporter: "T2,T1", fee: 5m));
        await Blocked("ErrHTC.Mst_TranspFeeVerCreate_InvalidDistrict", Line(pTo: "HN", dTo: "cg"));
        await Blocked("ErrHTC.Mst_TranspFeeVerCreate_DuplicateKeyDetail", Line(), Line("HP", "LC", "HN", "CG", fee: 101m));
        await Blocked("ErrHTC.Mst_TranspFeeVerCreate", Line(model: "LA"));
        Assert.True(await _db.TranspFees.AnyAsync(f => f.TFVCode == "TFVCU"));
        Assert.False(await _db.TranspFeeVers.AnyAsync(v => v.OrgId == Org));
    }
}

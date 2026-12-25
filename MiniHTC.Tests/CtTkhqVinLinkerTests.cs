using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using MiniHTC.Data;
using MiniHTC.Models;
using MiniHTC.Modules.Legacy;
using Xunit;

namespace MiniHTC.Tests;

/// <summary>Gắn VIN vào tờ khai hải quan (2010.HTC Biz.HTC.WH.cs:35936-36330).</summary>
public sealed class CtTkhqVinLinkerTests : IAsyncLifetime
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
        var legacy = new CtTkhq { OrgId = Org, DeclarationNo = "TK-CU", OpenDate = Now };
        _db.AddRange(
            new CarSpec { OrgId = Org, SpecCode = "S-CKD", AssemblyStatus = "CKD" },
            new CarSpec { OrgId = Org, SpecCode = "S-CBU", AssemblyStatus = "CBU" },
            new CarVinMaster { OrgId = Org, VIN = "CBU1", ActualSpec = "S-CBU" },
            new CarVinMaster { OrgId = Org, VIN = "CBU2", ActualSpec = "S-CBU", DeclarationNo = "TK001" },
            new CarVinMaster { OrgId = Org, VIN = "NOSPEC" },
            new CarVinMaster { OrgId = Org, VIN = "CKD1", SpecCode = "S-CBU", ActualSpec = "S-CKD" },
            new CarVinMaster { OrgId = Org, VIN = "BUSY", ActualSpec = "S-CBU", DeclarationNo = "TK999" },
            new CarVinMaster { OrgId = Org, VIN = "OLDLINK", ActualSpec = "S-CBU" },
            new CarVinMaster { OrgId = OtherOrg, VIN = "OTHER", ActualSpec = "S-CBU", DeclarationNo = "TK001", TaxPaymentDate = Now },
            legacy);
        await _db.SaveChangesAsync();
        _db.Add(new CtTkhqVin { OrgId = Org, CtTkhqId = legacy.Id, Vin = "OLDLINK" });
        await _db.SaveChangesAsync();
    }

    public async Task DisposeAsync()
    {
        await _db.DisposeAsync();
        await _cn.DisposeAsync();
    }

    [Fact]
    public async Task Xe_hop_le_duoc_ghi_so_to_khai_va_xoa_thi_go_ra()
    {
        Assert.Null(await CtTkhqVinLinker.LinkAsync(_db, Org, "TK001", ["CBU1", "CBU2", "NOSPEC"], Now, "tester"));
        await _db.SaveChangesAsync();

        var linked = await _db.CarVinMasters.Where(c => c.OrgId == Org && c.DeclarationNo == "TK001").OrderBy(c => c.VIN).ToListAsync();
        Assert.Equal(new[] { "CBU1", "CBU2", "NOSPEC" }, linked.Select(c => c.VIN).ToArray());
        Assert.All(linked, c => Assert.Equal("tester", c.LogLUBy));

        linked[0].TaxPaymentDate = Now;
        await _db.SaveChangesAsync();
        await CtTkhqVinLinker.UnlinkAsync(_db, Org, "TK001", Now, "tester");
        await _db.SaveChangesAsync();

        Assert.False(await _db.CarVinMasters.AnyAsync(c => c.OrgId == Org && (c.DeclarationNo == "TK001" || c.TaxPaymentDate != null)));
        var other = await _db.CarVinMasters.AsNoTracking().SingleAsync(c => c.OrgId == OtherOrg);
        Assert.Equal("TK001", other.DeclarationNo);
        Assert.Equal(Now, other.TaxPaymentDate);
    }

    [Theory]
    [InlineData("KHONGCO", "CommonAppData_CarVINNotFound")]
    [InlineData("OTHER", "CommonAppData_CarVINNotFound")]
    [InlineData("BUSY", "ContractTKHQCreate_CarVINExistTKHQOther")]
    [InlineData("OLDLINK", "ContractTKHQCreate_CarVINExistTKHQOther")]
    [InlineData("CKD1", "ContractTKHQCreate_CarVINTbl_InvalidAssemblyStatus")]
    [InlineData("CBU1", "ContractTKHQCreate_DuplicateKeyDetail")]
    public async Task Vin_sai_bi_chan_va_khong_xe_nao_bi_doi(string vin, string code)
    {
        var error = await CtTkhqVinLinker.LinkAsync(_db, Org, "TK002", ["CBU1", vin], Now, "tester");

        Assert.Equal(code, error?.Code);
        Assert.Equal(vin, error?.Vin);
        Assert.False(_db.ChangeTracker.HasChanges());
    }
}

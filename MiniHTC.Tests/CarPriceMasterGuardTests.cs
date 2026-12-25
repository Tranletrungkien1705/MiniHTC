using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using MiniHTC.Data;
using MiniHTC.Models;
using MiniHTC.Modules.Legacy;
using Xunit;

namespace MiniHTC.Tests;

public sealed class CarPriceMasterGuardTests
{
    private const string SpecError = "ErrHTC.CommonAppData_MstModelNotMatchWithSpecCode";
    private const string ColorError = "ErrHTC.CommonAppData_MstModelNotMatchWithColor";

    [Theory]
    [InlineData("TUCSON", "SP1", "PW6", null)]
    [InlineData("TUCSON", "", "PW6", SpecError)]      // để trống spec
    [InlineData("TUCSON", "SP0", "PW6", SpecError)]   // spec ngừng hiệu lực
    [InlineData("ACCENT", "SP1", "PW6", SpecError)]   // spec của model khác
    [InlineData("TUCSON", "", "", SpecError)]         // sai cả hai: báo spec trước
    [InlineData("TUCSON", "SP1", "", ColorError)]     // để trống màu
    [InlineData("TUCSON", "SP1", "R2T", ColorError)]  // màu ngừng hiệu lực
    [InlineData("TUCSON", "SP1", "NKA", ColorError)]  // màu của model khác
    [InlineData("TUCSON", "SP1", "T2G", ColorError)]  // màu của tổ chức khác
    public async Task Spec_va_mau_phai_hieu_luc_va_thuoc_model(string model, string spec, string color, string? expected)
    {
        var org = Guid.NewGuid();
        await using var cn = new SqliteConnection("DataSource=:memory:");
        await cn.OpenAsync();
        await using var db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(cn).Options);
        await db.Database.EnsureCreatedAsync();
        db.CarSpecs.Add(new CarSpec { OrgId = org, ModelCode = "TUCSON", SpecCode = "SP1" });
        db.CarSpecs.Add(new CarSpec { OrgId = org, ModelCode = "TUCSON", SpecCode = "SP0", FlagActive = "0" });
        db.MstCarColors.Add(new MstCarColor { OrgId = org, ModelCode = "TUCSON", ColorCode = "PW6" });
        db.MstCarColors.Add(new MstCarColor { OrgId = org, ModelCode = "TUCSON", ColorCode = "R2T", FlagActive = "0" });
        db.MstCarColors.Add(new MstCarColor { OrgId = org, ModelCode = "ACCENT", ColorCode = "NKA" });
        db.MstCarColors.Add(new MstCarColor { OrgId = Guid.NewGuid(), ModelCode = "TUCSON", ColorCode = "T2G" });
        await db.SaveChangesAsync();

        var bad = await CarPriceMasterGuard.CheckAsync(db, org, model, spec, color);

        Assert.Equal(expected, bad?.Error);
        if (expected == ColorError) Assert.Equal($"Mã màu '{color}' của Mã model 'TUCSON' không hợp lệ!", bad?.Message);
    }
}

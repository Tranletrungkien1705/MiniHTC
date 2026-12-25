using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using MiniHTC.Data;
using MiniHTC.Models;
using MiniHTC.Modules.Legacy;
using Xunit;

namespace MiniHTC.Tests;

/// <summary>Kiểm VIN, PI, L/C khi tạo đề nghị nhận xe theo `HTMV_PDICreate_New20181115` (2010.HTC).</summary>
public sealed class HtmvPdiCreatorTests : IAsyncLifetime
{
    private static readonly Guid Org = Guid.NewGuid();
    private readonly SqliteConnection _cn = new("DataSource=:memory:");
    private AppDbContext _db = null!;

    public async Task InitializeAsync()
    {
        await _cn.OpenAsync();
        _db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(_cn).Options);
        await _db.Database.EnsureCreatedAsync();
        var old = new HtmvPdi { OrgId = Org, PDINo = "PDI-OLD" };
        _db.AddRange(
            old,
            new CarSpec { OrgId = Org, SpecCode = "S1", ModelCode = "M1" },
            new CarVinMaster { OrgId = Org, VIN = "V-CO" },
            new CarVinMaster { OrgId = Guid.NewGuid(), VIN = "V-ORG" },
            new CtLc { OrgId = Org, LCNo = "LC1", ContractNo = "HD1" },
            Pi("PI1", "2026-11"), Line("PI1", "LT1", "WO1", 2, "HD1"),
            // Cùng số lượng 2 ở hai LC tạm: nguồn distinct rồi mới cộng nên chỉ được 2; thêm dòng 1 thành 3.
            Pi("PI2", "2026-10"), Line("PI2", "LT2", "WO2", 2, "HD1"), Line("PI2", "LT3", "WO2", 2, "HD1"), Line("PI2", "LT4", "WO2", 1, "HD1"),
            Pi("PI-RONG", "2026-09"),
            Pi("PI-WO1", "2026-08"), Line("PI-WO1", "LT5", "WO9", 5, "HD1"),
            Pi("PI-WO2", "2026-07"), Line("PI-WO2", "LT6", "WO9", 5, "HD1"),
            Pi("PI-LC1", "2026-06"), Line("PI-LC1", "LT7", "WO7", 5, "HD1"),
            Pi("PI-LC2", "2026-06"), Line("PI-LC2", "LT7", "WO8", 5, "HD1"),
            Pi("PI-NOLC", "2026-05"), Line("PI-NOLC", "LT8", "WO10", 5, "HD-CHUA-MO"));
        await _db.SaveChangesAsync();
        _db.AddRange(
            new HtmvPdiDtl { OrgId = Org, HtmvPdiId = old.Id, VIN = "V-CHO", PDIDtlStatus = "P" },
            new HtmvPdiDtl { OrgId = Org, HtmvPdiId = old.Id, VIN = "V-HUY", PDIDtlStatus = "C" });
        await _db.SaveChangesAsync();
    }

    public async Task DisposeAsync() { await _db.DisposeAsync(); await _cn.DisposeAsync(); }

    private static OrdPerformanceInvoice Pi(string refNo, string month) => new() { OrgId = Org, RefNo = refNo, ProductionMonth = month };

    private static OrdPerformanceInvoiceDetail Line(string refNo, string lcTemp, string wo, decimal qty, string contractNo) => new()
    {
        OrgId = Org, RefNo = refNo, LCTemp = lcTemp, WorkOrderNo = wo, Quantity = qty, ContractNo = contractNo,
        ModelCode = "M1", SpecCode = "S1", ColorCode = "DO",
    };

    private static HtmvPdiDtl Car(string vin, string refNo = "PI1", string lcTemp = "LT1", string spec = "S1", string? month = "2026-12-15", string? engine = "e01") =>
        new() { VIN = vin, RefNo = refNo, LCTemp = lcTemp, SpecCode = spec, ColorCode = "do", ProductionMonth = month, EngineNo = engine };

    private async Task<string?> Create(params HtmvPdiDtl[] cars) =>
        (await HtmvPdiCreator.CreateAsync(_db, new HtmvPdi { OrgId = Org, PDINo = "PDI-NEW", CreatedBy = "lan" }, cars))?.Code;

    [Fact]
    public async Task Du_dieu_kien_thi_luu_va_lay_model_theo_quy_cach()
    {
        // VIN ở đề nghị đã hủy hoặc của tổ chức khác thì vẫn được nhận; PI1 đặt 2 xe, nhận đúng 2.
        Assert.Null(await Create(Car(" v-huy "), Car("V-ORG")));

        var pdi = await _db.HtmvPdis.AsNoTracking().SingleAsync(h => h.PDINo == "PDI-NEW");
        var lines = await _db.HtmvPdiDtls.AsNoTracking().Where(d => d.HtmvPdiId == pdi.Id).OrderBy(d => d.VIN).ToListAsync();
        Assert.Equal(new[] { "V-HUY", "V-ORG" }, lines.Select(l => l.VIN).ToArray());
        Assert.All(lines, l => Assert.Equal((Org, "M1", "S1", "DO", "2026-12-01", "E01", "P", "P"),
            (l.OrgId, l.ModelCode, l.SpecCode, l.ColorCode, l.ProductionMonth, l.EngineNo, l.PDIDtlStatus, l.PDIStorageStatus)));
    }

    public static TheoryData<string, string, string, string, string?, string?, string> BadCars => new()
    {
        { "V-CO", "PI1", "LT1", "S1", "2026-12", "E", "CommonAppData_CarVINFound" },
        { "V-CHO", "PI1", "LT1", "S1", "2026-12", "E", "HTMV_PDICreate_ExistPDIOther" },
        { "V1", "PI-RONG", "LT1", "S1", "2026-12", "E", "OrderPICheck_PIDetailBlank" },
        { "V1", "PI-WO1", "LT5", "S1", "2026-12", "E", "OrderPICheck_OtherPIButSameWorkOrderNo" },
        { "V1", "PI-LC1", "LT7", "S1", "2026-12", "E", "OrderPICheck_OtherPIButSameSetPMAndLC" },
        { "V1", "PI1", "LT1", "S1", " ", "E", "HTMV_PDICreate_InvalidProductionMonth" },
        { "V1", "PI1", "LT1", "S1", "thang 12", "E", "HTMV_PDICreate_InvalidProductionMonth" },
        { "V1", "PI1", "LT1", "S1", "2026-12", null, "HTMV_PDICreate_InvalidEngineNo" },
        { "V1", "PI1", "LT1", "S9", "2026-12", "E", "HTMV_PDICreate" },
        { "V1", "KHONG-CO", "LT1", "S1", "2026-12", "E", "OrderPDICheck_QtyPDIOverPI" },
        { "V1", "PI1", "LT-KHAC", "S1", "2026-12", "E", "HTMV_PDICreate_NotExistLC" },
        { "V1", "PI-NOLC", "LT8", "S1", "2026-12", "E", "HTMV_PDICreate_NotExistLC" },
    };

    [Theory]
    [MemberData(nameof(BadCars))]
    public async Task Sai_dieu_kien_thi_chan_va_khong_ghi_gi(string vin, string refNo, string lcTemp, string spec, string? month, string? engine, string code)
    {
        Assert.Equal(code, await Create(Car(vin, refNo, lcTemp, spec, month, engine)));
        Assert.False(await _db.HtmvPdis.AsNoTracking().AnyAsync(h => h.PDINo == "PDI-NEW"));
    }

    [Fact]
    public async Task So_xe_vuot_so_luong_PI_thi_chan()
    {
        Assert.Equal("OrderPDICheck_QtyPDIOverPI", await Create(Car("V1"), Car("V2"), Car("V3")));

        var four = new[] { "V1", "V2", "V3", "V4" }.Select(v => Car(v, "PI2", "LT2")).ToArray();
        Assert.Equal("OrderPDICheck_QtyPDIOverPI", await Create(four));
        Assert.Null(await Create(four[..3]));
    }
}

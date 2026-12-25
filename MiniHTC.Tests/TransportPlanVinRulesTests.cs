using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using MiniHTC.Data;
using MiniHTC.Models;
using MiniHTC.Modules.Legacy;
using Xunit;

namespace MiniHTC.Tests;

public sealed class TransportPlanVinRulesTests
{
    private static readonly Guid Org = Guid.NewGuid();
    private static readonly DateTime Now = new(2026, 12, 20, 8, 0, 0);
    private static readonly DateTime Ship = new(2026, 12, 25);

    private static async Task<(SqliteConnection Cn, AppDbContext Db)> OpenAsync()
    {
        var cn = new SqliteConnection("DataSource=:memory:");
        await cn.OpenAsync();
        var db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(cn).Options);
        await db.Database.EnsureCreatedAsync();
        return (cn, db);
    }

    private static CarVinMaster Car(string vin, string color = "RED", string? carId = null, string? mappedVin = null, string? packingList = "PL1") => new()
    {
        OrgId = Org, VIN = vin, CarId = carId, MappedVin = mappedVin, ModelCode = "TUCSON", SpecCode = "S1", ColorCode = color,
        WorkOrderNo = "WO1", PackingListNo = packingList, FlagActive = "1"
    };

    private static TransportPlan Plan(string vinPlan, string? vin = null, string status = "P", string? carId = null) => new()
    {
        OrgId = Org, VINPlan = vinPlan, Vin = vin, TPStatus = status, CarId = carId, RefNo = "PI01", LCTemp = "LCT1",
        ModelCode = "TUCSON", SpecCode = "S1", ColorCode = "RED", DealerCode = "DL1", StorageCode = "K1", ExpectedDate = Ship
    };

    private static void AddPi(AppDbContext db, string refNo, string color)
    {
        db.OrdPerformanceInvoices.Add(new OrdPerformanceInvoice { OrgId = Org, RefNo = refNo });
        db.OrdPerformanceInvoiceDetails.Add(new OrdPerformanceInvoiceDetail
        { OrgId = Org, RefNo = refNo, LCTemp = "LCT1", WorkOrderNo = "WO1", ContractNo = "HD1", ModelCode = "TUCSON", SpecCode = "S1", ColorCode = color, Quantity = 5 });
    }

    private static void AddShipment(AppDbContext db)
    {
        db.CtContractOverseas.Add(new CtContractOversea { OrgId = Org, ContractNo = "HD1" });
        db.CtLcs.Add(new CtLc { OrgId = Org, LCNo = "LC1", ContractNo = "HD1" });
        db.PackingLists.Add(new PackingList { OrgId = Org, PLNo = "PL1", LcNo = "LC1", ShippingDateStart = Ship, ShippingDateEndExpected = Ship });
    }

    [Fact]
    public async Task Gan_VIN_dung_PI_va_chan_khi_so_da_map_vuot_so_da_ve()
    {
        var (cn, db) = await OpenAsync();
        await using var _ = cn; await using var __ = db;
        AddShipment(db);
        AddPi(db, "PI01", "RED");
        AddPi(db, "PI02", "BLUE");
        // Đã về của PI01/RED = 1 (V1); V9 chưa có packing list nên không tính.
        db.CarVinMasters.AddRange(Car("V1"), Car("XANH", "BLUE"), Car("V9", packingList: null));
        db.TransportPlans.AddRange(Plan("F1"), Plan("F2"), Plan("F3"), Plan("CHOT", status: "F"));
        await db.SaveChangesAsync();

        async Task<string?> Map(string f, string r) => (await TransportPlanVinRules.MapRealVinAsync(db, Org, f, r, false, "tester", Now)).Error?.Code;

        Assert.Equal("ErrHTC.CommonAppData_CarVINNotFound", await Map("F1", "KHONGCO"));
        Assert.Equal("ErrHTC.Sto_TranspPlanMapVinReal_VinNotFound", await Map("F0", "V1"));
        Assert.Equal("ErrHTC.Sto_TranspPlanMapVinReal_InvalidTPStatus", await Map("CHOT", "V1"));
        Assert.Equal("ErrHTC.Sto_TranspPlanMapVinReal_VINNew_Invalid_PIdetail", await Map("F1", "XANH"));

        Assert.Null(await Map("f1", "v1"));
        Assert.Equal("V1", (await db.TransportPlans.AsNoTracking().SingleAsync(p => p.VINPlan == "F1")).Vin);
        Assert.Equal("ErrHTC.Sto_TranspPlanMapVinReal_VINExist", await Map("F1", "V9"));
        Assert.Equal("ErrHTC.Sto_TranspPlanMapVinReal_InvalidKey", await Map("F2", "V1"));

        // Đã map 1, đã về 1 ⇒ 1 > 1 sai nên nguồn vẫn cho map; sau đó đã map 2 > 1 thì chặn.
        Assert.Null(await Map("F2", "V9"));
        db.CarVinMasters.Add(Car("V10", packingList: null));
        await db.SaveChangesAsync();
        Assert.Equal("ErrHTC.Sto_TranspPlanMapVinReal_SLVinDaMap_SoLuongPIDaVe", await Map("F3", "V10"));
        Assert.Null((await db.TransportPlans.AsNoTracking().SingleAsync(p => p.VINPlan == "F3")).Vin);
    }

    [Fact]
    public async Task Gan_VIN_khac_VIN_cua_ma_xe_phai_xac_nhan()
    {
        var (cn, db) = await OpenAsync();
        await using var _ = cn; await using var __ = db;
        db.CarVinMasters.AddRange(Car("V1", packingList: null), Car("V2", packingList: null), Car("C2", carId: "C2", mappedVin: "V2", packingList: null));
        var plan = Plan("F1", carId: "C2");
        plan.RefNo = null;
        db.TransportPlans.Add(plan);
        await db.SaveChangesAsync();

        var first = await TransportPlanVinRules.MapRealVinAsync(db, Org, "F1", "V1", false, "tester", Now);
        Assert.Null(first.Error);
        Assert.Equal("ErrHTC.Sto_TranspPlanMapVinReal_w_VIN_Not_mapCarId", first.Warning?.Code);
        Assert.Null((await db.TransportPlans.AsNoTracking().SingleAsync()).Vin);

        var second = await TransportPlanVinRules.MapRealVinAsync(db, Org, "F1", "V1", true, "tester", Now);
        Assert.Null(second.Error);
        Assert.Null(second.Warning);
        Assert.Equal("V1", (await db.TransportPlans.AsNoTracking().SingleAsync()).Vin);
    }

    [Fact]
    public async Task Canh_bao_xung_dot_khi_sua_ke_hoach()
    {
        var (cn, db) = await OpenAsync();
        await using var _ = cn; await using var __ = db;
        db.CarVinMasters.AddRange(Car("V1"), Car("V2"), Car("XANH", "BLUE"),
            Car("C1", carId: "C1", mappedVin: "V1"), Car("C2", carId: "C2", mappedVin: "V2"), Car("CX", "BLUE", carId: "CX"));
        db.TransportPlans.AddRange(Plan("CO_VIN", "V1"), Plan("GIA"), Plan("GIA_XE", carId: "C2"), Plan("CHOT", status: "F"));
        await db.SaveChangesAsync();

        async Task<string?> Warn(string plan, string? vin, string? car)
        {
            var (error, warning) = await TransportPlanVinRules.CheckUpdateAsync(db, Org, plan, vin, car);
            Assert.Null(error);
            return warning?.Code.Replace("ErrHTC.Sto_TranspPlanUpdate_w_", "");
        }

        Assert.Equal("VINExist", await Warn("CO_VIN", "V2", "C1"));
        Assert.Equal("Conflick_spec_model_color_vin", await Warn("GIA", "XANH", null));
        Assert.Equal("Conflick_CaridOld_VINnew", await Warn("GIA_XE", "V1", null));
        Assert.Equal("Conflick_CaridNew_VINnew", await Warn("GIA_XE", "V1", "C2"));
        Assert.Equal("Conflick_spec_model_color_car", await Warn("GIA", null, "CX"));
        Assert.Equal("Conflick_VINOld_VINOfCarIdnew", await Warn("CO_VIN", "V1", "C2"));
        Assert.Null(await Warn("CO_VIN", "V1", "C1"));
        Assert.Null(await Warn("GIA_XE", "V1", "C1"));
        Assert.Equal("ErrHTC.Sto_TranspPlanUpdate_w_InvalidTPStatus", (await TransportPlanVinRules.CheckUpdateAsync(db, Org, "CHOT", "V1", null)).Error?.Code);
    }

    [Fact]
    public async Task Goi_y_tinh_huyen_va_xoa_chi_khi_P()
    {
        var (cn, db) = await OpenAsync();
        await using var _ = cn; await using var __ = db;
        db.Storages.Add(new Storage { OrgId = Org, StorageCode = "K1", ProvinceCode = "HN" });
        db.Dealers.AddRange(new Dealer { OrgId = Org, DealerCode = "DL1", BUCode = "HTC.MN", ProvinceCode = "SG" },
            new Dealer { OrgId = Org, DealerCode = "NGOAI", BUCode = "KHAC", ProvinceCode = "SG" });
        db.MstProvinces.Add(new MstProvince { OrgId = Org, ProvinceCode = "SG" });
        db.MstDistricts.AddRange(new MstDistrict { OrgId = Org, ProvinceCode = "HN", DistrictCode = "HN01" },
            new MstDistrict { OrgId = Org, ProvinceCode = "SG", DistrictCode = "SG02" }, new MstDistrict { OrgId = Org, ProvinceCode = "SG", DistrictCode = "SG01" });
        db.TransportPlans.AddRange(Plan("F1"), Plan("CHOT", status: "F"));
        await db.SaveChangesAsync();

        var (error, routes) = await TransportPlanVinRules.SuggestRoutesAsync(db, Org, new TransportPlanRouteRowDto[] { new("F1"), new("F1", "NGOAI") });
        Assert.Null(error);
        Assert.Equal(new TransportPlanRoute("F1", "HN", "HN01", "SG", "SG01"), routes[0]);
        Assert.Equal(new TransportPlanRoute("F1", "HN", "HN01", null, null), routes[1]);

        Assert.Equal("ErrHTC.Sto_TranspPlan_Del_InvalidStatus", (await TransportPlanVinRules.DeleteAsync(db, Org, "CHOT", null)).Error?.Code);
        Assert.NotNull((await TransportPlanVinRules.DeleteAsync(db, Guid.NewGuid(), "F1", null)).Error);
        Assert.NotNull((await TransportPlanVinRules.DeleteAsync(db, Org, "F1", Ship.AddDays(1))).Error);
        Assert.Equal(1, (await TransportPlanVinRules.DeleteAsync(db, Org, "F1", Ship)).Deleted);
        Assert.Equal("CHOT", (await db.TransportPlans.AsNoTracking().SingleAsync()).VINPlan);
    }
}

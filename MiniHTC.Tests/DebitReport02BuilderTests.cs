using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using MiniHTC.Data;
using MiniHTC.Models;
using MiniHTC.Modules.Legacy;
using Xunit;

namespace MiniHTC.Tests;

/// <summary>Báo cáo công nợ 02 (FrmCongno) — số liệu tính tay theo `RptDebitReport02_New20210521`.</summary>
public sealed class DebitReport02BuilderTests
{
    private static readonly Guid Org = Guid.NewGuid();
    private static DateTime Day(int d, int hour = 0) => new(2026, 11, d, hour, 0, 0);

    private static readonly DebitReport02Filter Period = new(
        InvoiceDateFrom: Day(10), InvoiceDateTo: Day(20), ApprovedDate2From: Day(10), ApprovedDate2To: Day(20),
        CreatedDateFrom: Day(1), CreatedDateTo: Day(20), CarCancelDateTo: Day(20),
        PaymentEndDateFrom: Day(10), PaymentEndDateTo: Day(20));

    private static CarVinMaster Car(string id, string so = "SO-P", string spec = "S-CBU") => new()
    {
        OrgId = Org, VIN = "V-" + id, CarId = id, DealerCode = "DL1", SOCode = so, SpecCode = spec, UnitPriceActual = 1_000m,
        FlagActive = "1", FlagisHTC = "1", CreatedDate = Day(5)
    };

    private static async Task<(SqliteConnection Cn, AppDbContext Db)> OpenAsync(params CarVinMaster[] cars)
    {
        var cn = new SqliteConnection("DataSource=:memory:");
        await cn.OpenAsync();
        var db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(cn).Options);
        await db.Database.EnsureCreatedAsync();
        db.Dealers.AddRange(
            new Dealer { OrgId = Org, DealerCode = "DL1", DealerName = "Đại lý 1", FlagDirect = "0", FlagTCG = "1" },
            new Dealer { OrgId = Org, DealerCode = "DL2", DealerName = "Đại lý 2", FlagDirect = "0", FlagTCG = "0" });
        db.CarSpecs.AddRange(
            new CarSpec { OrgId = Org, SpecCode = "S-CBU", AssemblyStatus = "CBU" },
            new CarSpec { OrgId = Org, SpecCode = "S-CKD", AssemblyStatus = "CKD" });
        db.SalesOrders.AddRange(
            new SalesOrder { OrgId = Org, SoCode = "SO-P", OrderType = "Plan", SPCode = "CSC", DealerCode = "DL1" },
            new SalesOrder { OrgId = Org, SoCode = "SO-U", OrderType = "U", SPCode = "CSC", DealerCode = "DL1" },
            new SalesOrder { OrgId = Org, SoCode = "SO-LA", OrderType = "P", SPCode = "CHUAKHAI", DealerCode = "DL1" });
        db.SalesPolicyDebtRatios.AddRange(
            new SalesPolicyDebtRatio { OrgId = Org, SPCode = "CSC", SOU_P01 = 60m, SOP_P01 = 40m, SOP_P02 = 25m, SOP_P11 = 20m, SOP_P12 = 10m },
            // Tổ chức khác trùng mã chính sách: không được lẫn sang.
            new SalesPolicyDebtRatio { OrgId = Guid.NewGuid(), SPCode = "CHUAKHAI", SOP_P01 = 99m, SOP_P11 = 99m });
        db.CarVinMasters.AddRange(cars);
        await db.SaveChangesAsync();
        return (cn, db);
    }

    private static async Task DeliverAsync(AppDbContext db, string carId, DateTime? approved2)
    {
        var h = new DeliveryOrder { OrgId = Org, DoNo = "DO-" + carId, DealerCode = "DL1", Approved2At = approved2 };
        db.DeliveryOrders.Add(h);
        await db.SaveChangesAsync();
        db.DeliveryOrderCars.Add(new DeliveryOrderCar { OrgId = Org, DoId = h.Id, Vin = "V-" + carId, CarId = carId, ConfirmStatus = "A" });
        await db.SaveChangesAsync();
    }

    private static void Pay(AppDbContext db, string no, string carId, decimal amount, DateTime end, string status = "F", string? guaranteeNo = null)
    {
        db.PmtPayments.Add(new PmtPayment { OrgId = Org, PaymentNo = no, DealerCode = "DL1", PaymentStatus = status, PaymentEndDate = end });
        db.PmtPaymentDetails.Add(new PmtPaymentDetail { OrgId = Org, PaymentNo = no, CarId = carId, Amount = amount, GuaranteeNo = guaranteeNo });
    }

    [Theory]
    [InlineData("U", "CBU", true, 60)]
    [InlineData("UnPlan", "CKD", false, 60)]
    [InlineData("P", "CBU", true, 40)]
    [InlineData("P", "CKD", true, 25)]
    [InlineData("Plan", "CBU", false, 20)]
    [InlineData("P", "CKD", false, 10)]
    [InlineData("P", null, true, 100)]
    [InlineData(null, "CBU", false, 100)]
    public void Ti_le_theo_loai_don_lap_rap_va_co_da_giao(string? soType, string? assembly, bool delivered, int percent)
    {
        var policy = new SalesPolicyDebtRatio { SOU_P01 = 60m, SOP_P01 = 40m, SOP_P02 = 25m, SOP_P11 = 20m, SOP_P12 = 10m };
        Assert.Equal((decimal?)(percent / 100m), DebitReport02Builder.Ratio(soType, assembly, delivered, policy));
    }

    [Fact]
    public async Task Xe_da_giao_va_moi_dat_ap_hai_ti_le_va_loc_tien_theo_ngay()
    {
        var (cn, db) = await OpenAsync(Car("GIAO"), Car("DAT"), Car("LA", "SO-LA"));
        await using var _ = cn; await using var __ = db;
        await DeliverAsync(db, "GIAO", Day(20, 15));                  // duyệt chiều ngày cuối kỳ vẫn tính
        Pay(db, "T1", "GIAO", 100m, Day(12));
        Pay(db, "T2", "GIAO", 50m, Day(20), guaranteeNo: "BL1");      // tiền gắn bảo lãnh vẫn là đã thu
        Pay(db, "T3", "GIAO", 70m, Day(9));                           // trước kỳ thanh toán
        Pay(db, "T4", "GIAO", 90m, Day(12), status: "A");             // chưa nổi tiền
        Pay(db, "T5", "DAT", 300m, Day(12));                          // thu vượt mức chính sách
        await db.SaveChangesAsync();

        var r = await DebitReport02Builder.BuildAsync(db, Org, Period);

        var dlv = Assert.Single(r.Deliveries);
        Assert.Equal((400m, 150m, 250m), (dlv.DealerDebt_Policy, dlv.TotalReceived, dlv.DealerDebt_Policy_Remain));   // 1000 × 40% − 150
        var dat = r.Orders.Single(x => x.CarId == "DAT");
        Assert.Equal((200m, 0m), (dat.DealerDebt_Policy, dat.DealerDebt_Policy_Remain));                              // 1000 × 20%, không âm
        var la = r.Orders.Single(x => x.CarId == "LA");
        Assert.Null(la.PolicyRatio);
        Assert.Equal(0m, la.DealerDebt_Policy);
        Assert.Equal(new[] { "CHUAKHAI" }, r.MissingPolicyCodes);
    }

    [Fact]
    public async Task Loai_xe_da_co_hoa_don_hoac_lenh_xuat_truoc_ky_va_xe_da_huy()
    {
        var huy = Car("HUY"); huy.CarCancelDate = Day(15);
        var (cn, db) = await OpenAsync(Car("HD_CU"), Car("HD"), Car("GIAO_CU"), huy);
        await using var _ = cn; await using var __ = db;
        db.InvoiceLines.AddRange(
            new InvoiceLine { OrgId = Org, CarId = "HD_CU", Vin = "V-HD_CU", InvoiceNo = "1", InvoiceDealerCode = "DL1", InvoiceDate = Day(2) },
            new InvoiceLine { OrgId = Org, CarId = "HD", Vin = "V-HD", InvoiceNo = "2", InvoiceDealerCode = "DL1", InvoiceDate = Day(12) });
        await DeliverAsync(db, "HD_CU", Day(12));
        await DeliverAsync(db, "GIAO_CU", Day(3));

        var r = await DebitReport02Builder.BuildAsync(db, Org, Period);

        Assert.Equal("HD", Assert.Single(r.Invoices).CarId);
        Assert.Empty(r.Deliveries);
        Assert.Empty(r.Orders);
    }

    [Fact]
    public async Task Loc_theo_co_TCG_cua_dai_ly_va_phap_nhan_cua_xe()
    {
        var dl2 = Car("X2"); dl2.DealerCode = "DL2"; dl2.FlagisHTC = "2";
        var (cn, db) = await OpenAsync(Car("X1"), dl2);
        await using var _ = cn; await using var __ = db;

        var tcg = await DebitReport02Builder.BuildAsync(db, Org, Period with { FlagTCG = "1" });
        Assert.Equal("X1", Assert.Single(tcg.Orders).CarId);
        Assert.Equal("DL1", Assert.Single(tcg.Dealers).DealerCode);

        var phapNhan2 = await DebitReport02Builder.BuildAsync(db, Org, Period with { FlagIsHTC = "2" });
        Assert.Equal("X2", Assert.Single(phapNhan2.Orders).CarId);

        Assert.Empty((await DebitReport02Builder.BuildAsync(db, Org, Period with { FlagTCG = "1", FlagIsHTC = "2" })).Orders);
        Assert.Empty((await DebitReport02Builder.BuildAsync(db, Guid.NewGuid(), Period)).Orders);
    }
}

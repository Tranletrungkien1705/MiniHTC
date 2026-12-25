using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using MiniHTC.Data;
using MiniHTC.Modules.Legacy;
using MiniHTC.Services;
using Xunit;

namespace MiniHTC.Tests;

/// <summary>Các cột tính theo spec ở màn chi tiết BH-ĐH-SX-TK (`SalesBalanceOrder_GetX`, 2010.HTC DMS40/zTemp.Report.cs:13201-13416).</summary>
public sealed class SalesBalanceOrderDetailRowsTests
{
    private static WhSboHeaderRow Week(DateTime period) => new("SBO1", "0", period, period, null, null, null);

    private static WhSboRawDtlRow Raw(string spec) => new("SBO1", "M1", spec, new double[12], new double[12],
        0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0);

    private static double[] Months(int month, double qty)
    {
        var a = new double[12];
        a[month - 1] = qty;
        return a;
    }

    [Fact]
    public void Bao_cao_tuan_tinh_dung_so_lieu_tinh_tay()
    {
        var s1 = Raw("S1") with
        {
            YN = Months(5, 2), Sum_Sales12M = 1, Avg_Sales12M = 0.5, QtyBlance_HTC = 3, QtyBlance_HTMV = 1, QtyBalance_DL = 2, QTYPLAN_Now = 4, QTYPLAN_Next = 1,
            Qty_BOBalance = 2, Total_SpecOrder = 3, TonCuoiChuaGiao = 5, PHATSINHTRONGKY = 3, PHATSINHCUNGKY = 2, Total_QtyMN = 3, Total_QtyMAG = 2,
            Total_LXXActual = 1, QtySold = 3, QtyTargetWholesale = 2, QtySalesTarget = 4,
        };
        var s2 = Raw("S2") with { YN = Months(5, 5), Sum_Sales12M = 2, QtyBlance_HTC = 2 };

        var r = WarehouseWave6Endpoints.BuildSboSpecRows(Week(new(2026, 6, 7)), [s1, s2], new())[0];

        Assert.Equal((6d, 12d, 10d, 20d), (r.QtyBalanceHTC_HTMV_DL, r.TotalBalance_Avg_Sales12M, r.TotalPG, r.TotalPG_Avg_Sales12M));
        Assert.Equal((0.5, 0.5), (r.Contract_Growth, r.Sales_Growth));
        Assert.Equal((15d, 15d, 8d), (r.ProGress_Contract, r.ProGress_Sales, r.Sold_BalanceContract));   // 3 / (7 - 1) * 30 ngày
        Assert.Equal((2d, 7d, 9d, 18d), (r.Total_BalanceDL, r.Total_BalanceHTC, r.Total_BalanceALL, r.BalanceALL_AvgSales));
        Assert.Equal((6d, 3d, 4d), (r.BalanceAfterExceptedOrder, r.BalanceExcepted, r.BalanceHTCNext));
        Assert.Equal((0.75, 0.8333), (r.BalanceRate, r.PlanRate));
        // 1/3 * 0,4 + 2/7 * 0,6 = 0,30476; cộng hai tỉ lệ đã làm tròn sẽ ra 0,3047.
        Assert.Equal((0.3333, 0.2857, 0.3048), (r.SalesRate_11M, r.SalesRate_1M, r.SalesRate));
        Assert.Equal(1615.44, r.DistributionTarget, 2);
    }

    [Fact]
    public void Ngay_dau_nam_tien_do_bang_0_va_thang_truoc_lay_nam_cu()
    {
        var row = Raw("S1") with { YAG = Months(12, 7), PHATSINHTRONGKY = 3, Total_QtyMN = 2 };
        var r = Assert.Single(WarehouseWave6Endpoints.BuildSboSpecRows(Week(new(2027, 1, 1)), [row], new()));
        Assert.Equal((0d, 0d, 7d), (r.ProGress_Contract, r.ProGress_Sales, r.SalesMonthAgo));
        Assert.Equal((0d, 0d, 0d, 0d), (r.Contract_Growth, r.Sales_Growth, r.SalesRate, r.DistributionTarget));   // mẫu số bằng 0
    }

    [Fact]
    public async Task Khong_co_spec_hieu_luc_thi_khong_lap_va_khong_ton_so()
    {
        await using var cn = new SqliteConnection("DataSource=:memory:");
        await cn.OpenAsync();
        await using var db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(cn).Options);
        await db.Database.EnsureCreatedAsync();
        await WarehouseWave6Endpoints.EnsureSalesBalanceOrderSchemaAsync(db);
        var none = new Dictionary<string, double>();

        var ex = await Assert.ThrowsAsync<Dms40SoAutoStop>(() =>
            SalesBalanceOrderGenerator.GenerateAsync(db, Guid.NewGuid(), "tester", "1", none, none, new(2026, 6, 7)));

        Assert.Equal(400, ex.Status);
        Assert.Empty(await db.SeqCounters.AsNoTracking().ToListAsync());
    }
}

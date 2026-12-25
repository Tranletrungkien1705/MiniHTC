using MiniHTC.Models;
using MiniHTC.Services;
using Xunit;
using Dtl = MiniHTC.Services.ReportModuleWave11Endpoints.ExpectedTargetDtlRow;
using Spec = MiniHTC.Services.ReportModuleWave11Endpoints.ExpectedTargetSpecRow;

namespace MiniHTC.Tests;

/// <summary>Chỉ tiêu kinh doanh kỳ vọng — số liệu tính tay theo `mySql_Rpt_SalesExpectedTarget_Calc`.</summary>
public sealed class SalesExpectedTargetFormulaTests
{
    private static List<Spec> Calc()
    {
        var rows = new List<Spec>
        {
            new()
            {
                DealerCode = "A", AreaRootCode = "MB",
                TongSLXeDLBanRa_YM3 = 50, TongSLXeDLBanRa_YM2 = 60, TongSLXeDLBanRa_YM1 = 80,
                TongSLKHMuaXeTaiTinh_YM3 = 100, TongSLKHMuaXeTaiTinh_YM2 = 100, TongSLKHMuaXeTaiTinh_YM1 = 100,
                TongDungLuongThiTruong_YM3 = 300, TongDungLuongThiTruong_YM2 = 300, TongDungLuongThiTruong_YM1 = 300,
                ThiPhan_YM2 = 20, ThiPhan_YM1 = 30
            },
            new()
            {
                DealerCode = "B", AreaRootCode = "MN",
                TongSLXeDLBanRa_YM3 = 100, TongSLXeDLBanRa_YM2 = 100, TongSLXeDLBanRa_YM1 = 100,
                TongSLKHMuaXeTaiTinh_YM3 = 100, TongSLKHMuaXeTaiTinh_YM2 = 100, TongSLKHMuaXeTaiTinh_YM1 = 100,
                TongDungLuongThiTruong_YM3 = 700, TongDungLuongThiTruong_YM2 = 700, TongDungLuongThiTruong_YM1 = 700,
                ThiPhan_YM2 = 20, ThiPhan_YM1 = 30
            }
        };
        SalesExpectedTargetFormula.ApplyDealers(rows, 1000m, x => x.DealerCode == "A" ? 40m : 0m);
        return rows;
    }

    [Fact]
    public void Dealer_figures_follow_source_formula()
    {
        var rows = Calc();
        var a = rows[0];
        Assert.Equal(633m, a.DungLuongTTTheoMucTieu);   // Round(1000 * 63,33 / 100)
        Assert.Equal(70m, a.TLKhaiThacSanLuongActual);  // (60 + 80) / 2
        Assert.Equal(443.1m, a.CTKVDLTheoDMS);          // 633 * 70 / 100
        Assert.Equal(1200m, a.DungLuongThiTruong_YN);   // 40 * 30
        Assert.Equal(300m, a.SanLuongXeTaiTinh_YN);     // 1200 * 25 / 100
        Assert.Equal(210m, a.CTKVTinhToan);             // 300 * 70 / 100
        Assert.Equal(200m, a.BinhQuanPA);               // (210 + 443,1) / 3 = 217,7
        Assert.Equal(200m, a.DeXuatCTKV);

        // Tỉnh chưa nhập dữ liệu năm báo cáo: dung lượng 0, không tự suy ra từ các năm trước.
        Assert.Equal(0m, rows[1].DungLuongThiTruong_YN);
        Assert.Equal(300m, rows[1].BinhQuanPA);         // (0 + 1000) / 3 = 333,3
    }

    [Theory]
    [InlineData(500, 250, 300)]   // 250 làm tròn nửa ra xa số 0 như SQL Server
    [InlineData(100, 40, 0)]      // 46,7
    [InlineData(100, 50, 100)]    // 50
    public void Average_plan_divides_by_three_and_rounds_to_hundreds(int plan2, int plan1, int expected) =>
        Assert.Equal((decimal)expected, SalesExpectedTargetFormula.AveragePlans(plan2, plan1));

    [Fact]
    public void Region_capacity_uses_average_amount_and_country_is_sum_of_regions()
    {
        var averages = SalesExpectedTargetFormula.AverageTotalAmountByRegion(
            new[]
            {
                new RegistrationInfo { RegistYear = "2026", ProvinceCode = "P1", TotalAmount = 40 },
                new RegistrationInfo { RegistYear = "2026", ProvinceCode = "P2", TotalAmount = 60 },
                new RegistrationInfo { RegistYear = "2026", ProvinceCode = "P3", TotalAmount = 999 },
                new RegistrationInfo { RegistYear = "2025", ProvinceCode = "P1", TotalAmount = 999 }
            },
            new[]
            {
                new MstProvince { ProvinceCode = "P1", AreaCode = "HN" },
                new MstProvince { ProvinceCode = "P2", AreaCode = "MB" },
                new MstProvince { ProvinceCode = "P3", AreaCode = "KHAC" }
            },
            new[]
            {
                new Area { AreaCode = "HN", AreaRootCode = "MB" },
                new Area { AreaCode = "MB" },
                new Area { AreaCode = "KHAC" }
            },
            2026);
        Assert.Equal(50m, Assert.Single(averages).Value);

        var regions = SalesExpectedTargetFormula.BuildRegions(Calc(), 1000m, averages, saving: false);
        Dtl Of(string code) => regions.Single(x => x.AreaRootCode == code);

        Assert.Equal(1500m, Of("MB").DungLuongThiTruong_YN);     // 50 * 30
        Assert.Equal(37500m, Of("MB").SanLuongXeTaiTinh_YN);     // 1500 * 25, nguồn không chia 100 ở cấp miền
        Assert.Equal(0m, Of("MN").DungLuongThiTruong_YN);
        Assert.Equal(1500m, Of("ALL").DungLuongThiTruong_YN);
        Assert.Equal(75000m, Of("ALL").SanLuongXeTaiTinh_YN);    // 1500 * (25 + 25)
        Assert.Equal(500m, Of("ALL").BinhQuanPA);
    }

    [Fact]
    public void Adjusted_row_is_recalculated_and_proposal_is_not_below_dealer_registration()
    {
        var a = Calc()[0];
        a.TLKhaiThacSanLuongActual = 50m;
        a.CTDLDangKy_YN = 900m;
        SalesExpectedTargetFormula.ApplyAdjustments(a);

        Assert.Equal(316.5m, a.CTKVDLTheoDMS);
        Assert.Equal(150m, a.CTKVTinhToan);
        Assert.Equal(200m, a.BinhQuanPA);   // 466,5 / 3 = 155,5
        Assert.Equal(900m, a.DeXuatCTKV);
    }

    [Fact]
    public void Negative_adjustment_is_rejected()
    {
        var rows = Calc();
        Assert.Null(SalesExpectedTargetFormula.FindInvalidAdjustment(rows, 2026));

        rows[1].TLKhaiThacSanLuongActual = -1m;
        Assert.Contains("Tỷ lệ khai thác năm 2026", SalesExpectedTargetFormula.FindInvalidAdjustment(rows, 2026));
    }
}

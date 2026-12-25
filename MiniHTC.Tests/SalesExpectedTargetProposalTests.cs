using MiniHTC.Services;
using Xunit;
using Spec = MiniHTC.Services.ReportModuleWave11Endpoints.ExpectedTargetSpecRow;

namespace MiniHTC.Tests;

/// <summary>Lưu màn chi tiết chỉ tiêu kỳ vọng: cột đề xuất theo `FrmBCChiTieuKinhDoanhKyVongDetail`.</summary>
public sealed class SalesExpectedTargetProposalTests
{
    // PA1 = 633 * 50% = 316,5; sản lượng = 1200 * 25% = 300; CTKV tính toán = 300 * 50% = 150; (150 + 316,5) / 3 = 155,5 -> 200.
    private static Spec Row(decimal binhQuan, decimal deXuat) => new()
    {
        DealerCode = "A", DungLuongTTTheoMucTieu = 633m, TLKhaiThacSanLuongActual = 50m,
        DungLuongThiTruong_YN = 1200m, MucTieuThiPhanActual_YN = 25m,
        CTDLDangKy_YN = 900m, BinhQuanPA = binhQuan, DeXuatCTKV = deXuat
    };

    [Fact]
    public void Untouched_proposal_follows_average_and_ignores_dealer_registration()
    {
        var x = Row(binhQuan: 300m, deXuat: 300m);
        SalesExpectedTargetProposal.RecalculateForSave(x);

        Assert.Equal(316.5m, x.CTKVDLTheoDMS);
        Assert.Equal(150m, x.CTKVTinhToan);
        Assert.Equal(200m, x.BinhQuanPA);
        Assert.Equal(200m, x.DeXuatCTKV);
    }

    [Fact]
    public void Proposal_edited_by_hand_is_kept()
    {
        var x = Row(binhQuan: 300m, deXuat: 450m);
        SalesExpectedTargetProposal.RecalculateForSave(x);

        Assert.Equal(200m, x.BinhQuanPA);
        Assert.Equal(450m, x.DeXuatCTKV);
    }

    [Fact]
    public void Negative_proposal_is_rejected()
    {
        Assert.Null(SalesExpectedTargetProposal.FindInvalid(new[] { Row(300m, 0m) }));
        Assert.Contains("Đề xuất CTKV", SalesExpectedTargetProposal.FindInvalid(new[] { Row(300m, 300m), Row(300m, -1m) }));
    }
}

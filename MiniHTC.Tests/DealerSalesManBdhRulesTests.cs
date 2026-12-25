using MiniHTC.Models;
using MiniHTC.Modules.Legacy;
using Xunit;

namespace MiniHTC.Tests;

public sealed class DealerSalesManBdhRulesTests
{
    private static readonly DateTime Start = new(2026, 1, 1);
    private static readonly DateTime End = new(2026, 3, 31);

    private static DlSalesMan Row(string smStatus) => new()
    {
        SMCode = "NV01", SMStatus = smStatus, BDHStatus = "CHALLENGE",
        ChallengeStartDate = new DateTime(2025, 1, 1), ChallengeEndDate = new DateTime(2025, 2, 1), QualityRank = "LV1"
    };

    [Theory]
    [InlineData("GD", "THUVIEC", "CHALLENGE", true)]
    [InlineData("TPBH", "CHINGTHUC", "CHALLENGE", true)]
    [InlineData("TPDV", "CHINGTHUC", "APPOINT", true)]
    [InlineData("gd", "1", "APPOINT", true)]
    [InlineData("GD", "2", "CHALLENGE", true)]
    [InlineData("GD", "CHINHTHUC", "APPOINT", true)]
    [InlineData("GD", "THUVIEC", "APPOINT", false)]
    [InlineData("GD", "CTVIEN", "CHALLENGE", false)]
    [InlineData("GD", "NGHIVIEC", "APPOINT", false)]
    [InlineData("GD", "0", "CHALLENGE", false)]
    [InlineData("TVBH", "CHINGTHUC", "APPOINT", false)]
    [InlineData(null, "CHINGTHUC", "APPOINT", false)]
    public void Trang_thai_BDH_theo_loai_va_trang_thai_nhan_vien(string? smType, string smStatus, string bdh, bool ok) =>
        Assert.Equal(ok, DealerSalesManBdhRules.Apply(Row(smStatus), smType, bdh, null, null, null) is null);

    [Fact]
    public void Giam_doc_duoc_ghi_ngay_thu_thach_va_giu_xep_loai_cu()
    {
        var s = Row("CHINGTHUC");
        Assert.Null(DealerSalesManBdhRules.Apply(s, "GD", "APPOINT", Start, End, ""));
        Assert.Equal(("APPOINT", (DateTime?)Start, (DateTime?)End, "LV1"), (s.BDHStatus, s.ChallengeStartDate, s.ChallengeEndDate, s.QualityRank));
    }

    [Fact]
    public void O_trong_giu_nguyen_gia_tri_dang_luu_voi_moi_loai()
    {
        var s = Row("NGHIVIEC");
        Assert.Null(DealerSalesManBdhRules.Apply(s, null, " ", null, null, null));
        Assert.Equal("CHALLENGE", s.BDHStatus);
        Assert.Equal(new DateTime(2025, 1, 1), s.ChallengeStartDate);
        Assert.Equal(new DateTime(2025, 2, 1), s.ChallengeEndDate);
        Assert.Equal("LV1", s.QualityRank);
    }

    [Fact]
    public void Ngay_thu_thach_bi_chan_voi_TVBH_va_khi_ket_thuc_truoc_bat_dau()
    {
        var s = Row("CHINGTHUC");
        Assert.NotNull(DealerSalesManBdhRules.Apply(s, "TVBH", null, Start, null, null));
        Assert.NotNull(DealerSalesManBdhRules.Apply(s, "TVBH", null, null, End, null));
        Assert.NotNull(DealerSalesManBdhRules.Apply(s, "GD", null, End, Start, null));
        Assert.Null(DealerSalesManBdhRules.Apply(s, "GD", null, Start, Start, null));
    }

    [Fact]
    public void Xep_loai_chat_luong_chi_cho_TVBH()
    {
        var s = Row("CHINGTHUC");
        Assert.NotNull(DealerSalesManBdhRules.Apply(s, "GD", null, null, null, "LV2"));
        Assert.Equal("LV1", s.QualityRank);
        Assert.Null(DealerSalesManBdhRules.Apply(s, "TVBH", null, null, null, "LV2"));
        Assert.Equal("LV2", s.QualityRank);
    }
}

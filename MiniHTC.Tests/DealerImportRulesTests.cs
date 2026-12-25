using System.Text.Json;
using MiniHTC.Models;
using MiniHTC.Modules.Legacy;
using Xunit;

namespace MiniHTC.Tests;

public sealed class DealerImportRulesTests
{
    private static ImportDealerRowDto Row(string json) =>
        JsonSerializer.Deserialize<ImportDealerRowDto>(json, new JsonSerializerOptions(JsonSerializerDefaults.Web))!;

    [Theory]
    [InlineData("1", "1", false)]
    [InlineData("1", "0", false)]
    [InlineData("0", "0", false)]
    [InlineData(null, null, false)]
    [InlineData("0", "1", true)]
    [InlineData("", "1", true)]
    [InlineData(null, "1", true)]
    public void Co_tao_don_TCG_chi_cho_dai_ly_TCG(string? flagTcg, string? flagOrdTcg, bool blocked) =>
        Assert.Equal(blocked, DealerImportRules.ViolatesOrdTcg(flagTcg, flagOrdTcg));

    [Fact]
    public void Import_chep_du_24_cot_con_thieu()
    {
        string[] cols =
        {
            "GarageAddress", "GaragePhoneNo", "GarageFaxNo", "SalesManagerName", "SalesManagerPhoneNo", "SalesManagerEmail",
            "GarageManagerName", "GarageManagerPhoneNo", "GarageManagerEmail", "Signer", "SignerPosition", "CtrNoSigner", "CtrNoSignerPosition",
            "DealerAddress01", "DealerAddress02", "DealerAddress03", "DealerAddress04", "DealerAddress05",
            "FlagTCG", "FlagOrdTCG", "HTCStaffInCharge", "FlagAutoLXX", "FlagAutoMapVIN", "FlagAutoSOAppr",
        };
        var d = new Dealer();

        DealerImportRules.ApplyExtraColumns(d, Row(JsonSerializer.Serialize(cols.ToDictionary(c => c, c => "v-" + c))));

        foreach (var c in cols) Assert.Equal("v-" + c, typeof(Dealer).GetProperty(c)!.GetValue(d));
    }

    [Fact]
    public void Cot_khong_gui_giu_gia_tri_cu_va_van_bi_kiem_co()
    {
        var d = new Dealer { FlagTCG = "1", FlagOrdTCG = "1", Signer = "Người ký", GarageAddress = "Xưởng cũ" };

        // Chỉ tắt FlagTCG, cờ tạo đơn cũ vẫn bật nên phải chặn.
        DealerImportRules.ApplyExtraColumns(d, Row("""{"dealerCode":"DL1","flagTCG":"0","garageAddress":""}"""));

        Assert.Equal("Người ký", d.Signer);
        Assert.Equal("", d.GarageAddress);
        Assert.True(DealerImportRules.ViolatesOrdTcg(d.FlagTCG, d.FlagOrdTCG));
    }
}

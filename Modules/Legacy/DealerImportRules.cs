using MiniHTC.Models;

namespace MiniHTC.Modules.Legacy;

/// <summary>
/// Quy tắc lưu đại lý — port `FrmDealer.btnApply_Click` (`FrmDealer.cs:484-697`), dùng cho cả lưới lẫn import.
/// </summary>
public static class DealerImportRules
{
    public const string OrdTcgErrorCode = "Mst_Dealer_FlagOrdTCGRequiresFlagTCG";
    public const string OrdTcgError = "Flag tạo đơn hàng TCG chỉ áp dụng cho đại lý Flag TCG!";

    /// <summary>`FrmDealer.cs:604` (lưới) và `:672` (import): FlagOrdTCG = 1 mà FlagTCG khác 1 thì chặn.</summary>
    public static bool ViolatesOrdTcg(string? flagTcg, string? flagOrdTcg) => flagTcg != "1" && flagOrdTcg == "1";

    /// <summary>
    /// Chép 24 cột nguồn có mà route import trước đây bỏ qua. Trường không gửi (null) thì giữ giá trị cũ,
    /// để tệp import kiểu cũ không xoá mất dữ liệu; muốn xoá thì gửi chuỗi rỗng.
    /// </summary>
    public static void ApplyExtraColumns(Dealer d, ImportDealerRowDto r)
    {
        d.GarageAddress = r.GarageAddress ?? d.GarageAddress;
        d.GaragePhoneNo = r.GaragePhoneNo ?? d.GaragePhoneNo;
        d.GarageFaxNo = r.GarageFaxNo ?? d.GarageFaxNo;
        d.SalesManagerName = r.SalesManagerName ?? d.SalesManagerName;
        d.SalesManagerPhoneNo = r.SalesManagerPhoneNo ?? d.SalesManagerPhoneNo;
        d.SalesManagerEmail = r.SalesManagerEmail ?? d.SalesManagerEmail;
        d.GarageManagerName = r.GarageManagerName ?? d.GarageManagerName;
        d.GarageManagerPhoneNo = r.GarageManagerPhoneNo ?? d.GarageManagerPhoneNo;
        d.GarageManagerEmail = r.GarageManagerEmail ?? d.GarageManagerEmail;
        d.Signer = r.Signer ?? d.Signer;
        d.SignerPosition = r.SignerPosition ?? d.SignerPosition;
        d.CtrNoSigner = r.CtrNoSigner ?? d.CtrNoSigner;
        d.CtrNoSignerPosition = r.CtrNoSignerPosition ?? d.CtrNoSignerPosition;
        d.DealerAddress01 = r.DealerAddress01 ?? d.DealerAddress01;
        d.DealerAddress02 = r.DealerAddress02 ?? d.DealerAddress02;
        d.DealerAddress03 = r.DealerAddress03 ?? d.DealerAddress03;
        d.DealerAddress04 = r.DealerAddress04 ?? d.DealerAddress04;
        d.DealerAddress05 = r.DealerAddress05 ?? d.DealerAddress05;
        d.FlagTCG = r.FlagTCG ?? d.FlagTCG;
        d.FlagOrdTCG = r.FlagOrdTCG ?? d.FlagOrdTCG;
        d.HTCStaffInCharge = r.HTCStaffInCharge ?? d.HTCStaffInCharge;
        d.FlagAutoLXX = r.FlagAutoLXX ?? d.FlagAutoLXX;
        d.FlagAutoMapVIN = r.FlagAutoMapVIN ?? d.FlagAutoMapVIN;
        d.FlagAutoSOAppr = r.FlagAutoSOAppr ?? d.FlagAutoSOAppr;
    }
}

using MiniHTC.Models;

namespace MiniHTC.Modules.Legacy;

/// <summary>
/// Luật sửa trạng thái BĐH, ngày thử thách và xếp loại chất lượng của NVBH — port
/// `Mst_SalesMan_UpdateMultiByHTV_New20230306` (`Biz.HTC.WH.cs:21961`, vòng kiểm :22052-22253).
/// </summary>
public static class DealerSalesManBdhRules
{
    /// <summary>
    /// Kiểm rồi gán vào <paramref name="s"/>; trả chuỗi lỗi, null là hợp lệ. Ô để trống giữ giá trị đang lưu như nguồn.
    /// Có lỗi thì nơi gọi không được lưu. <paramref name="smType"/> lấy từ `SalesMan.SalesType`.
    /// </summary>
    public static string? Apply(DlSalesMan s, string? smType, string? bdhStatus, DateTime? challengeStart, DateTime? challengeEnd, string? qualityRank)
    {
        var type = Std(smType);
        var bdh = Std(bdhStatus);
        var rank = Std(qualityRank);
        var isManager = type is "GD" or "TPBH" or "TPDV";
        var typeText = type == "" ? "chưa khai báo" : type;

        if (bdh != "")
        {
            if (!isManager) return ManagerOnly(s, typeText, "Trạng thái BĐH");
            var official = IsOfficial(s.SMStatus);
            if (!(bdh == "CHALLENGE" && (official || IsProbation(s.SMStatus))) && !(bdh == "APPOINT" && official))
                return $"Trạng thái BĐH của nhân viên {s.SMCode} không hợp lệ: Đang thử thách chỉ dành cho nhân viên Thử việc hoặc Chính thức, Đã bổ nhiệm chỉ dành cho nhân viên Chính thức!";
        }
        if (challengeStart is not null && !isManager) return ManagerOnly(s, typeText, "Ngày bắt đầu thử thách");
        if (challengeEnd is not null && !isManager) return ManagerOnly(s, typeText, "Ngày kết thúc thử thách");
        if (challengeEnd?.Date < challengeStart?.Date) return "Ngày kết thúc thử thách trước ngày bắt đầu thử thách!";
        if (rank != "" && type != "TVBH")
            return $"Xếp loại chất lượng chỉ sửa được với nhân viên loại TVBH (nhân viên {s.SMCode}: loại {typeText})!";

        if (bdh != "") s.BDHStatus = bdh;
        if (challengeStart is not null) s.ChallengeStartDate = challengeStart.Value.Date;
        if (challengeEnd is not null) s.ChallengeEndDate = challengeEnd.Value.Date;
        if (rank != "") s.QualityRank = rank;
        return null;
    }

    private static string ManagerOnly(DlSalesMan s, string typeText, string field) =>
        $"{field} chỉ sửa được với nhân viên loại GD, TPBH hoặc TPDV (nhân viên {s.SMCode}: loại {typeText})!";

    // DlSalesMen lưu lẫn mã số của nguồn (`TConst.SMStatus`), mã chữ của app và biến thể CHINHTHUC từ dữ liệu mẫu.
    private static bool IsOfficial(string? status) => Std(status) is "1" or "CHINGTHUC" or "CHINHTHUC";
    private static bool IsProbation(string? status) => Std(status) is "2" or "THUVIEC";

    private static string Std(string? v) => (v ?? "").Trim().ToUpperInvariant();
}

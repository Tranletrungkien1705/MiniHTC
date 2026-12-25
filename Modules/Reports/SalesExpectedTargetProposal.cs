using static MiniHTC.Services.ReportModuleWave11Endpoints;

namespace MiniHTC.Services;

/// <summary>
/// Cột "Đề xuất CTKV (Đ/c chủ động)" khi lưu màn chi tiết — port `FrmBCChiTieuKinhDoanhKyVongDetail.cs:1129`:
/// mặc định bằng `BinhQuanPA` (`RptSQLQuery.cs:3950`), người dùng được sửa tay, không bị nâng lên theo chỉ tiêu đại lý đăng ký.
/// </summary>
public static class SalesExpectedTargetProposal
{
    /// <summary>Tính lại dòng đại lý trước khi lưu nhưng giữ số đề xuất mà người dùng đã sửa tay.</summary>
    public static void RecalculateForSave(ExpectedTargetSpecRow x)
    {
        var submitted = x.DeXuatCTKV;
        var editedByHand = submitted != x.BinhQuanPA;
        SalesExpectedTargetFormula.ApplyAdjustments(x);
        x.DeXuatCTKV = editedByHand ? submitted : x.BinhQuanPA;
    }

    /// <summary>Thông báo lỗi khi có đề xuất âm; null là hợp lệ.</summary>
    public static string? FindInvalid(IEnumerable<ExpectedTargetSpecRow> rows)
    {
        var bad = rows.FirstOrDefault(x => x.DeXuatCTKV < 0);
        return bad == null ? null : $"Đại lý {bad.DealerCode}: Đề xuất CTKV phải >= 0.";
    }
}

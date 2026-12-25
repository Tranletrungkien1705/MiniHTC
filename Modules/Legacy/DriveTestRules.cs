using MiniHTC.Models;

namespace MiniHTC.Modules.Legacy;

/// <summary>
/// Quy tắc quản lý khách lái thử của `FrmMngTestDriver` (2010.HTC): nhóm lái thử, điều kiện tìm và điều kiện sửa.
/// </summary>
public static class DriveTestRules
{
    // `TConst.DlrDriverTest_Group` (Const.Main.cs:861).
    public const string Showroom = "SHOWROOM";
    public const string Event = "EVENT";

    /// <summary>Chỉ nhận EVENT hoặc SHOWROOM, không phân biệt hoa thường (`DLR_DriveTestCreate`, Biz.HTC.WH.cs:103849). Trả null khi không hợp lệ.</summary>
    public static string? ParseGroup(string? group) => (group ?? "").Trim().ToUpperInvariant() switch
    {
        Showroom => Showroom,
        Event => Event,
        _ => null,
    };

    /// <summary>Tên nhóm hiện trên lưới (`DescShowroom`/`DescEvent`).</summary>
    public static string? GroupName(string? group) => ParseGroup(group) switch
    {
        Showroom => "Showroom",
        Event => "Sự kiện",
        _ => group,
    };

    /// <summary>Điều kiện tìm của `DealerService.DLR_DriveTestGet` (DealerService.cs:2700-2762). Ô trống thì không lọc.</summary>
    public static IQueryable<DriveTest> Filter(IQueryable<DriveTest> q, string? group,
        DateTime? createdFrom, DateTime? createdTo, DateTime? driveFrom, DateTime? driveTo)
    {
        var g = (group ?? "").Trim().ToUpperInvariant();
        if (g != "") q = q.Where(d => d.DriverTestGroup == g);
        if (createdFrom is { } cf) { var from = cf.Date; q = q.Where(d => d.CreatedAt >= from); }
        // Nguồn so `CreatedDate <= 'yyyy-MM-dd'` (0 giờ), nên lượt tạo trong ngày của "Đến ngày" không nằm trong kết quả.
        if (createdTo is { } ct) { var to = ct.Date; q = q.Where(d => d.CreatedAt <= to); }
        if (driveFrom is { } df) { var from = df.Date; q = q.Where(d => d.DriveDate >= from); }
        if (driveTo is { } dt) { var to = dt.Date; q = q.Where(d => d.DriveDate <= to); }
        return q;
    }

    /// <summary>Lượt đã xác nhận (A) hoặc đã hủy (R) không được sửa (`btnApply_Click`, FrmMngTestDriver.cs:554). Trả null khi được sửa.</summary>
    public static string? EditError(DriveTest d) =>
        d.DriverTestStatus == "P" ? null : "Chỉ được sửa Khách hàng ở trạng thái P";
}

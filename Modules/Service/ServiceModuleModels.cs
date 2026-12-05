namespace MiniHTC.Services;

/// <summary>
/// Hằng số nghiệp vụ, bảng mã trạng thái và danh mục kiểm tra 1:1 cho Module Service:
/// - FrmSer_Order_Part_Detail.cs (Ser_Order_Part / Ser_Order_PartDtl)
/// - FrmSer_Order_PartMng.cs (Ser_Order_Part / Ser_Order_PartDtl)
/// - FrmSerReceptionFMngHTC.cs (Ser_ReceptionF / Ser_ReceptionFDtl / Ser_ReceptionFAttachFile)
/// </summary>
public static class ServiceModuleConst
{
    /// <summary>TConst.OrderPartStatus (Const.Main.cs:536) — trạng thái đơn hàng phía DMS.</summary>
    public static readonly IReadOnlyDictionary<string, string> OrderPartStatusNames = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        ["P"] = "Mới tạo",
        ["A"] = "Đã gửi NCC",
        ["F"] = "Hoàn thành",
        ["R"] = "Từ chối",
    };

    /// <summary>TConst.SupplierStatus (Const.Main.cs:544) — mã số nhảy 1/2/4/7 (không có 3/5/6).</summary>
    public static readonly IReadOnlyDictionary<string, string> SupplierStatusNames = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        ["1"] = "Chờ duyệt",
        ["2"] = "Đã duyệt, chờ hoàn thiện",
        ["4"] = "Đã hoàn thiện",
        ["7"] = "Đơn lỗi, chờ kinh doanh điều chỉnh",
    };

    /// <summary>TConst.ReceptionFStatus (Const.Main.cs:212) — trạng thái phiếu tiếp nhận/giao xe.</summary>
    public static readonly IReadOnlyDictionary<string, string> ReceptionFStatusNames = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        ["P"] = "Tiếp nhận",
        ["A"] = "Giao xe",
    };

    public static string GetOrderPartStatusName(string? code)
        => string.IsNullOrWhiteSpace(code) ? "" : (OrderPartStatusNames.TryGetValue(code.Trim(), out var v) ? v : code.Trim());

    public static string GetSupplierStatusName(string? code)
        => string.IsNullOrWhiteSpace(code) ? "" : (SupplierStatusNames.TryGetValue(code.Trim(), out var v) ? v : code.Trim());

    public static string GetReceptionFStatusName(string? code)
        => string.IsNullOrWhiteSpace(code) ? "" : (ReceptionFStatusNames.TryGetValue(code.Trim(), out var v) ? v : code.Trim());

    /// <summary>Chuẩn hoá cờ 0/1 theo TUtils.StandardizeFlag ("" / "0" ⇒ "0", khác ⇒ "1").</summary>
    public static string StandardizeFlag(string? value)
    {
        var s = (value ?? "").Trim();
        return s.Length == 0 || s == "0" ? "0" : "1";
    }

    /// <summary>Chuẩn hoá chuỗi theo Util.StandardizedString (trim + gom khoảng trắng thừa).</summary>
    public static string? StandardizeString(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        return string.Join(' ', value.Trim().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
    }

    /// <summary>
    /// Quy tắc ghép số điện thoại khách hàng 1:1 của FrmSerReceptionFMngHTC.btnDetail_Click (dòng 276-287):
    /// Có cả Tel và Mobile ⇒ "Tel/Mobile"; chỉ có một ⇒ lấy số đó.
    /// </summary>
    public static string CombineCusPhone(string? tel, string? mobile, string? fallback = null)
    {
        var t = (tel ?? "").Trim();
        var m = (mobile ?? "").Trim();
        if (t.Length > 0 && m.Length > 0) return $"{t}/{m}";
        if (t.Length > 0) return t;
        if (m.Length > 0) return m;
        return (fallback ?? "").Trim();
    }

    public sealed record ReceptionAuditItemSpec(string SectionCode, string SectionName, string AudCode, string AudType, string DefaultName);

    /// <summary>
    /// Đúng 24 hạng mục kiểm tra xe cố định trong FrmSerReceptionFMngHTC.btnDetail_Click (dòng 311-390),
    /// chia 5 nhóm A..E để xuất mẫu in REPORT_RECEPTIONF.
    /// </summary>
    public static readonly IReadOnlyList<ReceptionAuditItemSpec> ReceptionAuditChecklist = new List<ReceptionAuditItemSpec>
    {
        // A. Khoang lái (7)
        new("A", "A. Khoang lái", "KHOANGLAI.DTL", "KHOANGLAI", "Đèn táp lô / đồng hồ"),
        new("A", "A. Khoang lái", "KHOANGLAI.COI", "KHOANGLAI", "Còi xe"),
        new("A", "A. Khoang lái", "KHOANGLAI.GMBP", "KHOANGLAI", "Gạt mưa / bơm phun nước rửa kính"),
        new("A", "A. Khoang lái", "KHOANGLAI.HTAT", "KHOANGLAI", "Hệ thống âm thanh / màn hình"),
        new("A", "A. Khoang lái", "KHOANGLAI.HTDH", "KHOANGLAI", "Hệ thống điều hòa"),
        new("A", "A. Khoang lái", "KHOANGLAI.CCGD", "KHOANGLAI", "Chức năng công tắc ghế điện / gương / kính"),
        new("A", "A. Khoang lái", "KHOANGLAI.GLD", "KHOANGLAI", "Giấy tờ / lịch bảo dưỡng"),
        // B. Phía trước và sau xe (2)
        new("B", "B. Phía trước và sau xe", "TRUOCVASAUXE.DT", "TRUOCVASAUXE", "Đèn trước"),
        new("B", "B. Phía trước và sau xe", "TRUOCVASAUXE.DS", "TRUOCVASAUXE", "Đèn sau"),
        // C. Khoang động cơ (9)
        new("C", "C. Khoang động cơ", "KHOANGDONGCO.DDC", "KHOANGDONGCO", "Dầu động cơ"),
        new("C", "C. Khoang động cơ", "KHOANGDONGCO.DP", "KHOANGDONGCO", "Dầu phanh"),
        new("C", "C. Khoang động cơ", "KHOANGDONGCO.DTLL", "KHOANGDONGCO", "Dầu trợ lực lái"),
        new("C", "C. Khoang động cơ", "KHOANGDONGCO.NLM", "KHOANGDONGCO", "Nước làm mát"),
        new("C", "C. Khoang động cơ", "KHOANGDONGCO.NRK", "KHOANGDONGCO", "Nước rửa kính"),
        new("C", "C. Khoang động cơ", "KHOANGDONGCO.DTD", "KHOANGDONGCO", "Dây đai truyền động"),
        new("C", "C. Khoang động cơ", "KHOANGDONGCO.LG", "KHOANGDONGCO", "Lọc gió"),
        new("C", "C. Khoang động cơ", "KHOANGDONGCO.RRCL", "KHOANGDONGCO", "Rò rỉ chất lỏng"),
        new("C", "C. Khoang động cơ", "KHOANGDONGCO.RRG", "KHOANGDONGCO", "Rò rỉ ga / dầu"),
        // D. Lốp xe (4)
        new("D", "D. Lốp xe", "LOPXE.BXTT", "LOPXE", "Bánh xe trước trái"),
        new("D", "D. Lốp xe", "LOPXE.BXTP", "LOPXE", "Bánh xe trước phải"),
        new("D", "D. Lốp xe", "LOPXE.BXSP", "LOPXE", "Bánh xe sau phải"),
        new("D", "D. Lốp xe", "LOPXE.BXST", "LOPXE", "Bánh xe sau trái"),
        // E. Cốp sau (2)
        new("E", "E. Cốp sau", "COPSAU.BDC", "COPSAU", "Bộ dụng cụ theo xe"),
        new("E", "E. Cốp sau", "COPSAU.LDP", "COPSAU", "Lốp dự phòng"),
    };

    /// <summary>5 khe ảnh trên biểu mẫu in FrmSerReceptionFMngHTC.btnDetail_Click (dòng 394-429).</summary>
    public static readonly string[] ReceptionImageSlots = { "BODYPAINT", "R_SIGNCUS", "R_SIGNCVDV", "D_SIGNCUS", "D_SIGNCVDV" };

    // =========================================================================
    // WAVE 2: FrmSer_OrderComplain_Detail + FrmWarrantyReportHTCSearch
    //         + FrmWarrantyReportHTCView_CKD + FrmWarrantyReportHTCView_HTMV
    // =========================================================================

    /// <summary>TConst.DMSOrderComplainStatus (FrmSer_OrderComplain_Detail.cs:93-94) — trạng thái khiếu nại phía DMS.</summary>
    public static readonly IReadOnlyDictionary<string, string> DMSOrderComplainStatusNames = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        ["P"] = "Mới tạo",
        ["A"] = "Đã gửi",
    };

    /// <summary>
    /// TConst.TSTOrderComplainStatus (FrmSer_OrderComplain_Detail.cs:110-113) — mã số nhảy 1 / 15 / 21 / 31:
    /// 1 = Chờ duyệt (Processing), 15 = Đang xử lý (Pending), 21 = Không chấp thuận khiếu nại (Rejected), 31 = Chấp thuận khiếu nại (Approved).
    /// </summary>
    public static readonly IReadOnlyDictionary<string, string> TSTOrderComplainStatusNames = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        ["1"] = "Chờ duyệt",
        ["15"] = "Đang xử lý",
        ["21"] = "Không chấp thuận khiếu nại",
        ["31"] = "Chấp thuận khiếu nại",
        ["Processing"] = "Chờ duyệt",
        ["Pending"] = "Đang xử lý",
        ["Rejected"] = "Không chấp thuận khiếu nại",
        ["Approved"] = "Chấp thuận khiếu nại",
    };

    /// <summary>
    /// TConst.Ser_WarrantyReport_Status (BizCarSv.WarrantyReport.cs:12912-12919 & FrmWarrantyReportHTCSearch.cs:56-61):
    /// PEND / SENT / CONF / ACCE / REVERT / REJ.
    /// </summary>
    public static readonly IReadOnlyDictionary<string, string> WarrantyStatusNames = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        ["PEND"] = "Chưa gửi",
        ["SENT"] = "Chờ xem xét",
        ["CONF"] = "Chờ duyệt",
        ["ACCE"] = "Chấp thuận B.H",
        ["REVERT"] = "HTC Hoàn trả",
        ["REJ"] = "Không duyệt",
    };

    public static string GetDMSOrderComplainStatusName(string? code)
        => string.IsNullOrWhiteSpace(code) ? "" : (DMSOrderComplainStatusNames.TryGetValue(code.Trim(), out var v) ? v : code.Trim());

    public static string GetTSTOrderComplainStatusName(string? code)
        => string.IsNullOrWhiteSpace(code) ? "" : (TSTOrderComplainStatusNames.TryGetValue(code.Trim(), out var v) ? v : code.Trim());

    public static string GetWarrantyStatusText(string? code)
        => string.IsNullOrWhiteSpace(code) ? "" : (WarrantyStatusNames.TryGetValue(code.Trim(), out var v) ? v : code.Trim());

    /// <summary>
    /// Luật lọc VIN CKD 1:1 nguồn Ser_ROWarrantyReportHTC_RLU_Get (BizCarSv.WarrantyReport.cs:13761):
    /// car.FrameNo LIKE 'RLU%'.
    /// </summary>
    public static bool IsCkdVin(string? vin)
        => !string.IsNullOrWhiteSpace(vin) && vin.Trim().StartsWith("RLU", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Luật lọc VIN HTMV 1:1 nguồn Ser_ROWarrantyReportHTMV_Get_New20191108 (BizCarSv.WarrantyReport.cs:16070-16071):
    /// car.FrameNo LIKE 'RLU%' AND car.FrameNo NOT LIKE 'RLUU%'.
    /// </summary>
    public static bool IsHtmvVin(string? vin)
    {
        if (string.IsNullOrWhiteSpace(vin)) return false;
        var s = vin.Trim();
        return s.StartsWith("RLU", StringComparison.OrdinalIgnoreCase)
            && !s.StartsWith("RLUU", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Công thức tiền công 1:1 nguồn Ser_ROWarrantyReportHTC_Get / RLU_Get / HTMV_Get
    /// (BizCarSv.WarrantyReport.cs:13004-13009, 13878-13883, 15982-15987):
    /// AMOUNTBEFOREVAT = Factor * Price (fallback ActManHour/StdManHour nếu Factor trống),
    /// AMOUNT = VAT == 0 ? AMOUNTBEFOREVAT : AMOUNTBEFOREVAT * (1 + VAT / 100).
    /// </summary>
    public static (decimal AmountBeforeVat, decimal AmountAfterVat) CalcWarrantyServiceAmount(
        decimal? factor, decimal? price, decimal? vat, decimal? actManHour = null, decimal? stdManHour = null)
    {
        var effFactor = factor ?? actManHour ?? stdManHour ?? 0m;
        var p = price ?? 0m;
        var v = vat ?? 0m;
        var before = Math.Round(effFactor * p, 2, MidpointRounding.AwayFromZero);
        var after = v == 0m ? before : Math.Round(before * (1m + v / 100m), 2, MidpointRounding.AwayFromZero);
        return (before, after);
    }

    /// <summary>
    /// Công thức tiền phụ tùng 1:1 nguồn Ser_ROWarrantyReportHTC_Get / RLU_Get / HTMV_Get
    /// (BizCarSv.WarrantyReport.cs:13032-13036, 13919-13923):
    /// AMOUNTBEFOREVAT = Factor * Price * Quantity,
    /// AMOUNT = VAT == 0 ? AMOUNTBEFOREVAT : AMOUNTBEFOREVAT * (1 + VAT / 100).
    /// </summary>
    public static (decimal AmountBeforeVat, decimal AmountAfterVat) CalcWarrantyPartAmount(
        decimal factor, decimal price, decimal quantity, decimal vat)
    {
        var before = Math.Round(factor * price * quantity, 2, MidpointRounding.AwayFromZero);
        var after = vat == 0m ? before : Math.Round(before * (1m + vat / 100m), 2, MidpointRounding.AwayFromZero);
        return (before, after);
    }

    // =========================================================================
    // WAVE 5: Trạng thái lịch hẹn (Ser_App.AppStatus) & Lệnh sửa chữa (Ser_RO.Status)
    // =========================================================================

    /// <summary>Mã trạng thái lịch hẹn Ser_App.AppStatus (BizCarSv.ZTemp.cs:27270-27275 & FrmSupport_Ser_App.cs:54-60).</summary>
    public static readonly IReadOnlyDictionary<string, string> AppStatusNames = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        ["1"] = "Mới tạo",
        ["2"] = "Xác nhận",
        ["3"] = "Tiếp nhận",
        ["4"] = "Hủy",
        ["5"] = "Đã liên hệ và chưa xác nhận",
    };

    public static string GetAppStatusName(string? code)
        => string.IsNullOrWhiteSpace(code) ? "" : (AppStatusNames.TryGetValue(code.Trim(), out var v) ? v : code.Trim());

    /// <summary>Mã trạng thái lệnh sửa chữa TConst.Ser_RO_Stage (BizCarSv.Service01.cs:1368-1376).</summary>
    public static readonly IReadOnlyDictionary<string, string> RoStageNames = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        ["CRE"] = "Chờ sửa",
        ["PRT"] = "Chờ sửa",
        ["HRO"] = "Chờ sửa",
        ["INGA"] = "Đang sửa",
        ["RPRD"] = "Sửa xong",
        ["CEND"] = "Kiểm tra cuối cùng",
        ["PAID"] = "Thanh toán xong",
        ["FNS"] = "Đã giao xe",
        ["REJ"] = "Lệnh hủy",
        ["W4P"] = "Hủy, Hẹn lại",
        ["HPA"] = "Hủy, Hẹn lại",
        ["NORE"] = "Hủy, Hẹn lại",
    };

    public static string GetRoStageName(string? code)
        => string.IsNullOrWhiteSpace(code) ? "" : (RoStageNames.TryGetValue(code.Trim(), out var v) ? v : "Không xác định");
}

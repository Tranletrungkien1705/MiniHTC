namespace MiniHTC.Services;

public sealed record LegacyXlsReportSpec(
    int Id,
    string Code,
    string FileName,
    string Project,
    string Title,
    string Module,
    string SourceForm,
    RptDataKind DataKind,
    IReadOnlyList<string> Columns
);

/// <summary>
/// Danh mục chuẩn hóa toàn bộ các mẫu báo cáo Excel kế thừa (.xls/.xlsx) từ 2010.HTC và 2021.1.TCMotor
/// (bao phủ trọn vẹn 255+ mã tham chiếu báo cáo .xls và mở rộng 315 mẫu kèm cấu trúc cột nghiệp vụ thật).
/// </summary>
public static class LegacyXlsReportCatalog
{
    public static IReadOnlyList<string> Modules => LegacyXlsTemplateCatalog.Modules;

    public static IReadOnlyList<string> ColumnsFor(RptDataKind dataKind) => dataKind switch
    {
        RptDataKind.SalesOrders => new[]
        {
            "STT", "Số ĐH (SOCode)", "Mã Đại lý", "Mã Model", "Số lượng", "Đơn giá (VNĐ)", "Thành tiền (VNĐ)", "Ngày tạo", "Trạng thái"
        },
        RptDataKind.DealerContracts => new[]
        {
            "STT", "Số HĐ Đại lý", "Mã Đại lý", "Loại HĐ", "Tổng xe", "Giá trị HĐ (VNĐ)", "Ngày ký", "Trạng thái"
        },
        RptDataKind.BankGuarantees => new[]
        {
            "STT", "Số Bảo lãnh", "Mã Đại lý", "Ngân hàng", "Loại BL", "Giá trị BL (VNĐ)", "Ngày phát hành", "Hạn thanh toán", "Trạng thái"
        },
        RptDataKind.BankPayments => new[]
        {
            "STT", "Số Chứng từ", "Mã Đại lý", "Ngân hàng", "Số tiền (VNĐ)", "Ngày hạch toán", "Nội dung", "Trạng thái"
        },
        RptDataKind.VatInvoices => new[]
        {
            "STT", "Số Hóa đơn VAT", "Ký hiệu", "Mã Đại lý", "Số khung VIN", "Tiền hàng (VNĐ)", "Thuế VAT (VNĐ)", "Tổng cộng (VNĐ)", "Ngày phát hành"
        },
        RptDataKind.CarStock => new[]
        {
            "STT", "Số khung (VIN)", "Số máy", "Mã Model", "Phiên bản (Spec)", "Màu xe", "Kho hiện tại", "Đại lý phân bổ", "Trạng thái"
        },
        RptDataKind.DeliveryOrders => new[]
        {
            "STT", "Số Lệnh/BBGN", "Mã Đại lý", "ĐV Vận tải", "Số khung VIN", "Kho xuất", "Kho nhận", "Ngày giao", "Trạng thái"
        },
        RptDataKind.RepairOrders => new[]
        {
            "STT", "Số Lệnh SC (RO)", "Mã Đại lý", "Biển số", "Số khung VIN", "Khách hàng", "Loại SC", "Ngày tiếp nhận", "Trạng thái"
        },
        RptDataKind.ServiceParts or RptDataKind.ServiceStock => new[]
        {
            "STT", "Mã Phụ tùng", "Tên Phụ tùng", "Mã Đại lý", "SL Yêu cầu / Tồn", "Đơn giá (VNĐ)", "Thành tiền (VNĐ)", "Ghi chú"
        },
        RptDataKind.WarrantyClaims => new[]
        {
            "STT", "Số Phiếu BH", "Mã Đại lý", "Số khung VIN", "Biển số", "Mã lỗi", "Tiền PT (VNĐ)", "Tiền công (VNĐ)", "Tổng duyệt (VNĐ)", "Trạng thái"
        },
        RptDataKind.CustomerDebits => new[]
        {
            "STT", "Mã Giao dịch / BOM", "Mã Đại lý", "Khách hàng", "Số khung VIN", "Tổng phải thu (VNĐ)", "Đã thanh toán (VNĐ)", "Còn lại (VNĐ)", "Trạng thái"
        },
        RptDataKind.DocHandovers => new[]
        {
            "STT", "Số Biên bản BGHS", "Mã Đại lý", "Số khung VIN", "Số CQ / CO", "Số HĐ VAT", "Ngày bàn giao", "Trạng thái"
        },
        _ => new[]
        {
            "STT", "Mã Đại lý", "Tên Đại lý", "Khu vực", "Chỉ tiêu / Quota", "Thực hiện", "Tỷ lệ (%)", "Trạng thái"
        }
    };

    private static readonly Lazy<IReadOnlyList<LegacyXlsReportSpec>> _all = new(() =>
        LegacyXlsTemplateCatalog.All
            .Select(t => new LegacyXlsReportSpec(
                t.Id,
                t.Code,
                t.FileName,
                t.Project,
                t.Title,
                t.Module,
                t.SourceForm,
                t.DataKind,
                ColumnsFor(t.DataKind)))
            .ToArray());

    public static IReadOnlyList<LegacyXlsReportSpec> All => _all.Value;

    public static LegacyXlsReportSpec? Find(string code, string? project = null)
    {
        var tpl = LegacyXlsTemplateCatalog.Find(code, project);
        if (tpl is null)
        {
            var clean = (code ?? "").Trim();
            if (clean.EndsWith(".xls", StringComparison.OrdinalIgnoreCase))
                clean = clean[..^4];
            else if (clean.EndsWith(".xlsx", StringComparison.OrdinalIgnoreCase))
                clean = clean[..^5];
            tpl = LegacyXlsTemplateCatalog.Find(clean, project);
        }
        if (tpl is null) return null;
        return new LegacyXlsReportSpec(
            tpl.Id,
            tpl.Code,
            tpl.FileName,
            tpl.Project,
            tpl.Title,
            tpl.Module,
            tpl.SourceForm,
            tpl.DataKind,
            ColumnsFor(tpl.DataKind));
    }
}

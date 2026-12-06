using System.Security.Claims;

namespace MiniHTC.Modules.Closure;

/// <summary>
/// Giao diện dịch vụ SOLID hợp nhất 100% nghiệp vụ đối chiếu còn thiếu giữa MiniHTC và 2021.1.TCMotor / 2010.HTC.
/// Tuân thủ Dependency Inversion &amp; Interface Segregation: controller mỏng ủy quyền toàn bộ truy vấn và giao dịch tại đây.
/// </summary>
public interface IClosureParityService
{
    /// <summary>Tìm kiếm danh sách bản ghi Sổ phụ duyệt A (FrmBank_StatementPaymentA).</summary>
    Task<object> SearchStatementPaymentAAsync(string? dealerCode, string? bankCode, string? status, CancellationToken ct = default);

    /// <summary>Tạo mới hoặc cập nhật chi tiết chuyển tiền Sổ phụ duyệt A.</summary>
    Task<(bool Ok, string? Error, object Data)> SaveStatementPaymentAAsync(StatementPaymentASaveDto dto, ClaimsPrincipal user, CancellationToken ct = default);

    /// <summary>Xóa hàng loạt bản ghi Sổ phụ duyệt A theo danh sách Id.</summary>
    Task<object> DeleteStatementPaymentAAsync(StatementPaymentADeleteDto dto, CancellationToken ct = default);

    /// <summary>Lấy danh sách hóa đơn VAT đang ở trạng thái chờ phát hành (Frm_PHHDCho).</summary>
    Task<object> GetPendingVatInvoicesAsync(string? dealerCode, CancellationToken ct = default);

    /// <summary>Xác nhận phát hành hàng loạt hóa đơn VAT chờ.</summary>
    Task<(bool Ok, string? Error, object Data)> ReleasePendingVatInvoicesAsync(PendingVatReleaseDto dto, ClaimsPrincipal user, CancellationToken ct = default);

    /// <summary>Tìm kiếm đề nghị giải chấp xe thế chấp (FrmTaoDeNghiGiaiChap / FrmDuyetDNGC).</summary>
    Task<object> SearchMortgageReleaseProposalsAsync(string? dealerCode, string? bankCode, string? status, CancellationToken ct = default);

    /// <summary>Tạo mới đề nghị giải chấp kèm danh sách VIN.</summary>
    Task<(bool Ok, string? Error, object Data)> CreateMortgageReleaseProposalAsync(MortgageReleaseCreateDto dto, ClaimsPrincipal user, CancellationToken ct = default);

    /// <summary>Duyệt hoặc từ chối đề nghị giải chấp (FrmDuyetDNGC).</summary>
    Task<(bool Ok, string? Error, object Data)> DecideMortgageReleaseProposalAsync(string proposalNo, MortgageReleaseApproveDto dto, ClaimsPrincipal user, CancellationToken ct = default);

    /// <summary>Tìm xe đầu kéo đủ điều kiện cập nhật chính sách đặt hàng (FrmSearchCarUpdateOrderPolicy).</summary>
    Task<object> SearchCarsForOrderPolicyAsync(string? dealerCode, string? vin, string? modelCode, CancellationToken ct = default);

    /// <summary>Cập nhật lịch sử chính sách đặt hàng cho xe (FrmUpdateHisOrderPolicy).</summary>
    Task<(bool Ok, string? Error, object Data)> UpdateCarOrderPolicyAsync(OrderPolicyUpdateDto dto, ClaimsPrincipal user, CancellationToken ct = default);

    /// <summary>Tra cứu Hợp đồng nguyên tắc phía Đại lý (FrmMngPrincipleContractDealer).</summary>
    Task<object> GetDealerPrincipleContractsAsync(string? dealerCode, string? status, CancellationToken ct = default);

    /// <summary>Đại lý ký xác nhận Hợp đồng nguyên tắc.</summary>
    Task<(bool Ok, string? Error, object Data)> SignDealerPrincipleContractAsync(string contractNo, DealerPrincipleSignDto dto, ClaimsPrincipal user, CancellationToken ct = default);

    /// <summary>Tìm kiếm báo cáo dự kiến đặt hàng 12 tháng (FrmTaoBaoCaoDuKienDatHang).</summary>
    Task<object> SearchForecastOrdersAsync(string? dealerCode, string? modelCode, int? year, CancellationToken ct = default);

    /// <summary>Tạo mới hoặc cập nhật kế hoạch dự kiến đặt hàng 12 tháng (M1..M12).</summary>
    Task<(bool Ok, string? Error, object Data)> SaveForecastOrderAsync(ForecastOrderSaveDto dto, ClaimsPrincipal user, CancellationToken ct = default);

    /// <summary>Thêm xe vào chứng từ thanh toán AVN / GPS / Vận tải &amp; Bảo hiểm.</summary>
    Task<(bool Ok, string? Error, object Data)> AddCarToSpecialPaymentAsync(string category, PaymentTypeAddCarDto dto, ClaimsPrincipal user, CancellationToken ct = default);

    /// <summary>Lấy danh sách mẫu Email thông báo tự động (FrmEmail_TempEmailList_menu).</summary>
    Task<object> ListEmailTemplatesAsync(string? q, CancellationToken ct = default);

    /// <summary>Lưu mới hoặc cập nhật mẫu Email thông báo.</summary>
    Task<(bool Ok, string? Error, object Data)> SaveEmailTemplateAsync(EmailTemplateSaveDto dto, ClaimsPrincipal user, CancellationToken ct = default);

    /// <summary>Lấy danh sách người đại diện ký kết hợp đồng DMS40 theo đại lý (FrmChonDaiDien).</summary>
    Task<object> ListRepresentativesAsync(string? dealerCode, CancellationToken ct = default);

    /// <summary>Báo cáo dữ liệu thanh toán chậm chiết khấu &amp; TCKT (FrmDataTTCCK / FrmDataTTCCK_TCKT).</summary>
    Task<object> GetReportDataTtcckAsync(string? dealerCode, string? mode, CancellationToken ct = default);

    /// <summary>Báo cáo Pivot lịch sử tồn kho Nhà phân phối (FrmPivotTonkhoNPP).</summary>
    Task<object> GetReportPivotTonKhoNppAsync(string? modelCode, CancellationToken ct = default);

    /// <summary>Báo cáo thanh toán theo Đại lý hoặc theo Model (FrmPMReportByDealer / FrmPMReportByModel).</summary>
    Task<object> GetReportPmSummaryAsync(string groupBy, string? dealerCode, CancellationToken ct = default);

    /// <summary>Báo cáo chia sẻ thông tin kế hoạch giao xe (FrmShareInfoDeliveryPlan).</summary>
    Task<object> GetReportShareInfoDeliveryPlanAsync(string? dealerCode, CancellationToken ct = default);

    /// <summary>Báo cáo xuất hồ sơ xe theo Đại lý / Ngân hàng (FrmXuatHoSo).</summary>
    Task<object> GetReportXuatHoSoAsync(string? dealerCode, string? vin, CancellationToken ct = default);

    /// <summary>Tổng hợp dữ liệu mẫu in &amp; chứng từ dịch vụ/phụ tùng (FrmDebitShow, FrmInvoiceShow, FrmQuyettoanByOrder, ...).</summary>
    Task<object> GetServicePrintDocumentAsync(string reportKind, string? refNo, CancellationToken ct = default);
}

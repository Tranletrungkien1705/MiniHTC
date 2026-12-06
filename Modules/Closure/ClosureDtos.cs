namespace MiniHTC.Modules.Closure;

/// <summary>
/// DTO tạo mới hoặc cập nhật bản ghi Sổ phụ duyệt A (FrmBank_StatementPaymentA).
/// </summary>
public sealed record StatementPaymentASaveDto(
    string? StatementNo,
    string? DealerCode,
    string? BankCode,
    string? AccountNo,
    decimal? Amount,
    DateTime? TransactionDate,
    string? RemittanceDetail,
    string? Status);

/// <summary>
/// DTO xóa hàng loạt bản ghi Sổ phụ duyệt A.
/// </summary>
public sealed record StatementPaymentADeleteDto(List<long>? Ids);

/// <summary>
/// DTO phát hành hóa đơn VAT chờ (Frm_PHHDCho).
/// </summary>
public sealed record PendingVatReleaseDto(List<string>? HtcInvoiceCodes, DateTime? ReleaseDate);

/// <summary>
/// DTO tạo mới đề nghị giải chấp xe thế chấp (FrmTaoDeNghiGiaiChap).
/// </summary>
public sealed record MortgageReleaseCreateDto(
    string? DealerCode,
    string? BankCode,
    List<string>? Vins,
    string? Remark);

/// <summary>
/// DTO duyệt hoặc từ chối đề nghị giải chấp (FrmDuyetDNGC).
/// </summary>
public sealed record MortgageReleaseApproveDto(bool Approve = true, string? Remark = null);

/// <summary>
/// DTO cập nhật lịch sử chính sách đặt hàng cho xe đầu kéo (FrmUpdateHisOrderPolicy).
/// </summary>
public sealed record OrderPolicyUpdateDto(
    List<string>? Vins,
    string? PolicyCode,
    string? PolicyName,
    DateTime? EffectiveDate,
    string? Remark);

/// <summary>
/// DTO ký / duyệt Hợp đồng nguyên tắc phía Đại lý (FrmMngPrincipleContractDealer).
/// </summary>
public sealed record DealerPrincipleSignDto(string? PartnerUserCode, string? Remark);

/// <summary>
/// DTO tạo hoặc sửa dòng dự kiến đặt hàng 12 tháng (FrmTaoBaoCaoDuKienDatHang).
/// </summary>
public sealed record ForecastOrderSaveDto(
    string? ForecastNo,
    string? DealerCode,
    string? ModelCode,
    string? SpecCode,
    string? ColorCode,
    int? Year,
    decimal[]? MonthlyQuantities,
    string? Remark);

/// <summary>
/// DTO thêm xe vào phiếu thanh toán AVN / GPS / Vận tải &amp; Bảo hiểm.
/// </summary>
public sealed record PaymentTypeAddCarDto(
    string? PaymentNo,
    string? DealerCode,
    string? Vin,
    string? ModelCode,
    decimal? Amount,
    string? Remark);

/// <summary>
/// DTO lưu mẫu Email thông báo tự động (FrmEmail_TempEmailList_menu).
/// </summary>
public sealed record EmailTemplateSaveDto(
    string? TemplateCode,
    string? TemplateName,
    string? Subject,
    string? Body,
    string? EmailType,
    string? FlagActive);

using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace MiniHTC.Modules.Closure;

/// <summary>
/// Controller mỏng (SOLID — Thin Controller) điều phối các API đóng 100% đối chiếu màn hình từ
/// 2021.1.TCMotor và 2010.HTC thông qua <see cref="IClosureParityService"/>.
/// </summary>
[ApiController]
[Authorize]
[Route("api/closure")]
public sealed class ClosureParityController : ControllerBase
{
    private readonly IClosureParityService _service;

    /// <summary>Khởi tạo controller với dịch vụ nghiệp vụ được tiêm qua DI.</summary>
    public ClosureParityController(IClosureParityService service)
    {
        _service = service;
    }

    /// <summary>Tra cứu Sổ phụ duyệt A (FrmBank_StatementPaymentA).</summary>
    [HttpGet("statement-payment-a")]
    public async Task<IActionResult> GetStatementPaymentA([FromQuery] string? dealerCode, [FromQuery] string? bankCode, [FromQuery] string? status, CancellationToken ct)
        => Ok(await _service.SearchStatementPaymentAAsync(dealerCode, bankCode, status, ct));

    /// <summary>Lưu mới/cập nhật Sổ phụ duyệt A (FrmBank_StatementPaymentA).</summary>
    [HttpPost("statement-payment-a")]
    public async Task<IActionResult> SaveStatementPaymentA([FromBody] StatementPaymentASaveDto dto, CancellationToken ct)
    {
        var (ok, err, data) = await _service.SaveStatementPaymentAAsync(dto, User, ct);
        return ok ? Ok(data) : BadRequest(new { error = err });
    }

    /// <summary>Xóa hàng loạt bản ghi Sổ phụ duyệt A.</summary>
    [HttpPost("statement-payment-a/delete")]
    public async Task<IActionResult> DeleteStatementPaymentA([FromBody] StatementPaymentADeleteDto dto, CancellationToken ct)
        => Ok(await _service.DeleteStatementPaymentAAsync(dto, ct));

    /// <summary>Danh sách hóa đơn VAT chờ phát hành (Frm_PHHDCho).</summary>
    [HttpGet("pending-vat")]
    public async Task<IActionResult> GetPendingVat([FromQuery] string? dealerCode, CancellationToken ct)
        => Ok(await _service.GetPendingVatInvoicesAsync(dealerCode, ct));

    /// <summary>Phát hành hàng loạt hóa đơn VAT chờ (Frm_PHHDCho).</summary>
    [HttpPost("pending-vat/release")]
    public async Task<IActionResult> ReleasePendingVat([FromBody] PendingVatReleaseDto dto, CancellationToken ct)
    {
        var (ok, err, data) = await _service.ReleasePendingVatInvoicesAsync(dto, User, ct);
        return ok ? Ok(data) : BadRequest(new { error = err });
    }

    /// <summary>Tìm kiếm đề nghị giải chấp (FrmTaoDeNghiGiaiChap / FrmDuyetDNGC).</summary>
    [HttpGet("mortgage-releases")]
    public async Task<IActionResult> GetMortgageReleases([FromQuery] string? dealerCode, [FromQuery] string? bankCode, [FromQuery] string? status, CancellationToken ct)
        => Ok(await _service.SearchMortgageReleaseProposalsAsync(dealerCode, bankCode, status, ct));

    /// <summary>Tạo mới đề nghị giải chấp (FrmTaoDeNghiGiaiChap).</summary>
    [HttpPost("mortgage-releases")]
    public async Task<IActionResult> CreateMortgageRelease([FromBody] MortgageReleaseCreateDto dto, CancellationToken ct)
    {
        var (ok, err, data) = await _service.CreateMortgageReleaseProposalAsync(dto, User, ct);
        return ok ? Ok(data) : BadRequest(new { error = err });
    }

    /// <summary>Duyệt hoặc từ chối đề nghị giải chấp (FrmDuyetDNGC).</summary>
    [HttpPost("mortgage-releases/{proposalNo}/decide")]
    public async Task<IActionResult> DecideMortgageRelease(string proposalNo, [FromBody] MortgageReleaseApproveDto dto, CancellationToken ct)
    {
        var (ok, err, data) = await _service.DecideMortgageReleaseProposalAsync(proposalNo, dto, User, ct);
        return ok ? Ok(data) : BadRequest(new { error = err });
    }

    /// <summary>Tìm kiếm xe &amp; lịch sử cập nhật chính sách đặt hàng đầu kéo (FrmSearchCarUpdateOrderPolicy).</summary>
    [HttpGet("order-policy/cars")]
    public async Task<IActionResult> GetOrderPolicyCars([FromQuery] string? dealerCode, [FromQuery] string? vin, [FromQuery] string? modelCode, CancellationToken ct)
        => Ok(await _service.SearchCarsForOrderPolicyAsync(dealerCode, vin, modelCode, ct));

    /// <summary>Cập nhật chính sách đặt hàng cho xe đầu kéo (FrmUpdateHisOrderPolicy).</summary>
    [HttpPost("order-policy/update")]
    public async Task<IActionResult> UpdateOrderPolicy([FromBody] OrderPolicyUpdateDto dto, CancellationToken ct)
    {
        var (ok, err, data) = await _service.UpdateCarOrderPolicyAsync(dto, User, ct);
        return ok ? Ok(data) : BadRequest(new { error = err });
    }

    /// <summary>Tra cứu Hợp đồng nguyên tắc phía Đại lý (FrmMngPrincipleContractDealer).</summary>
    [HttpGet("principle-contracts-dealer")]
    public async Task<IActionResult> GetDealerPrincipleContracts([FromQuery] string? dealerCode, [FromQuery] string? status, CancellationToken ct)
        => Ok(await _service.GetDealerPrincipleContractsAsync(dealerCode, status, ct));

    /// <summary>Ký xác nhận Hợp đồng nguyên tắc phía Đại lý.</summary>
    [HttpPost("principle-contracts-dealer/{contractNo}/sign")]
    public async Task<IActionResult> SignDealerPrincipleContract(string contractNo, [FromBody] DealerPrincipleSignDto dto, CancellationToken ct)
    {
        var (ok, err, data) = await _service.SignDealerPrincipleContractAsync(contractNo, dto, User, ct);
        return ok ? Ok(data) : BadRequest(new { error = err });
    }

    /// <summary>Tra cứu dự kiến đặt hàng 12 tháng (FrmTaoBaoCaoDuKienDatHang).</summary>
    [HttpGet("forecast-orders")]
    public async Task<IActionResult> GetForecastOrders([FromQuery] string? dealerCode, [FromQuery] string? modelCode, [FromQuery] int? year, CancellationToken ct)
        => Ok(await _service.SearchForecastOrdersAsync(dealerCode, modelCode, year, ct));

    /// <summary>Lưu mới/cập nhật dự kiến đặt hàng 12 tháng (FrmTaoBaoCaoDuKienDatHang).</summary>
    [HttpPost("forecast-orders")]
    public async Task<IActionResult> SaveForecastOrder([FromBody] ForecastOrderSaveDto dto, CancellationToken ct)
    {
        var (ok, err, data) = await _service.SaveForecastOrderAsync(dto, User, ct);
        return ok ? Ok(data) : BadRequest(new { error = err });
    }

    /// <summary>Thêm xe vào chứng từ thanh toán AVN / GPS / Vận tải Bảo hiểm.</summary>
    [HttpPost("payment-add-car/{category}")]
    public async Task<IActionResult> AddCarToPayment(string category, [FromBody] PaymentTypeAddCarDto dto, CancellationToken ct)
    {
        var (ok, err, data) = await _service.AddCarToSpecialPaymentAsync(category, dto, User, ct);
        return ok ? Ok(data) : BadRequest(new { error = err });
    }

    /// <summary>Danh sách mẫu Email thông báo tự động (FrmEmail_TempEmailList_menu).</summary>
    [HttpGet("email-templates")]
    public async Task<IActionResult> GetEmailTemplates([FromQuery] string? q, CancellationToken ct)
        => Ok(await _service.ListEmailTemplatesAsync(q, ct));

    /// <summary>Lưu mẫu Email thông báo (FrmEmail_TempEmailList_menu).</summary>
    [HttpPost("email-templates")]
    public async Task<IActionResult> SaveEmailTemplate([FromBody] EmailTemplateSaveDto dto, CancellationToken ct)
    {
        var (ok, err, data) = await _service.SaveEmailTemplateAsync(dto, User, ct);
        return ok ? Ok(data) : BadRequest(new { error = err });
    }

    /// <summary>Danh sách người đại diện ký kết DMS40 (FrmChonDaiDien).</summary>
    [HttpGet("representatives")]
    public async Task<IActionResult> GetRepresentatives([FromQuery] string? dealerCode, CancellationToken ct)
        => Ok(await _service.ListRepresentativesAsync(dealerCode, ct));

    /// <summary>Báo cáo thanh toán chậm chiết khấu &amp; TCKT (FrmDataTTCCK / FrmDataTTCCK_TCKT).</summary>
    [HttpGet("reports/data-ttcck")]
    public async Task<IActionResult> GetReportDataTtcck([FromQuery] string? dealerCode, [FromQuery] string? mode, CancellationToken ct)
        => Ok(await _service.GetReportDataTtcckAsync(dealerCode, mode, ct));

    /// <summary>Báo cáo Pivot lịch sử tồn kho NPP (FrmPivotTonkhoNPP).</summary>
    [HttpGet("reports/pivot-tonkho-npp")]
    public async Task<IActionResult> GetReportPivotTonKhoNpp([FromQuery] string? modelCode, CancellationToken ct)
        => Ok(await _service.GetReportPivotTonKhoNppAsync(modelCode, ct));

    /// <summary>Báo cáo thanh toán theo Đại lý hoặc Model (FrmPMReportByDealer / FrmPMReportByModel).</summary>
    [HttpGet("reports/pm-summary")]
    public async Task<IActionResult> GetReportPmSummary([FromQuery] string groupBy = "dealer", [FromQuery] string? dealerCode = null, CancellationToken ct = default)
        => Ok(await _service.GetReportPmSummaryAsync(groupBy, dealerCode, ct));

    /// <summary>Báo cáo chia sẻ thông tin kế hoạch giao xe (FrmShareInfoDeliveryPlan).</summary>
    [HttpGet("reports/share-info-delivery-plan")]
    public async Task<IActionResult> GetReportShareInfoDeliveryPlan([FromQuery] string? dealerCode, CancellationToken ct)
        => Ok(await _service.GetReportShareInfoDeliveryPlanAsync(dealerCode, ct));

    /// <summary>Báo cáo xuất hồ sơ xe (FrmXuatHoSo).</summary>
    [HttpGet("reports/xuat-ho-so")]
    public async Task<IActionResult> GetReportXuatHoSo([FromQuery] string? dealerCode, [FromQuery] string? vin, CancellationToken ct)
        => Ok(await _service.GetReportXuatHoSoAsync(dealerCode, vin, ct));

    /// <summary>Dữ liệu mẫu in chứng từ dịch vụ &amp; kho phụ tùng (FrmDebitShow, FrmInvoiceShow, ...).</summary>
    [HttpGet("reports/service-print")]
    public async Task<IActionResult> GetServicePrintDocument([FromQuery] string kind = "RO_INVOICE", [FromQuery] string? refNo = null, CancellationToken ct = default)
        => Ok(await _service.GetServicePrintDocumentAsync(kind, refNo, ct));
}

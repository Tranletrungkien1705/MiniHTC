using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using MiniHTC.Data;
using MiniHTC.Models;
using MiniHTC.Services;

namespace MiniHTC.Controllers;

/// <summary>Catalog mục WebMethod đối chiếu 1:1 từ WSCarSv, WSCarSvTab và WSHTC.</summary>
public sealed record LegacyWsMethodDescriptor(
    int Id,
    string MethodName,
    string SourceFile,
    string GapGroup,
    string Module,
    string HttpMethod,
    string Route,
    string DescriptionVi);

public sealed record WsApprovedClaimItemDto(string? ROWNo, long? ClaimId, string? Note);
public sealed record WsApprovedClaimBatchDto(List<WsApprovedClaimItemDto>? Items, string? ApprovedBy);
public sealed record WsCleanSessionDto(int? ExpireHours);
public sealed record WsCarModelStdAddDto(string ModelCode, string ModelName, string? SegmentType, string? Remark);
public sealed record WsMasterSaveItemDto(string? Category, string Code, string Name, string? ParentCode, string? Status);
public sealed record WsMasterSaveBatchDto(string? TableName, List<WsMasterSaveItemDto>? Items);
public sealed record WsCare72hUpdateDto(
    long? CareId, string? CareNo, string? RoNo, string? Status, string? Note,
    string? ContactDate, string? FinishedDate, string? OrderId, string? CusCareType,
    string? FyourCSSH, string? WFBasicNeeds, string? YourCarProblem,
    string? YourRIWN, string? YourSatisfyQSv, string? YourHopeOfOur,
    string? SurveyGmail, string? Remark, List<string?>? Surveys);
public sealed record WsCustomerCarItemDto(string FrameNo, string? PlateNo, string? EngineNo, string? ModelCode, string? ColorCode, string? TradeMark);
public sealed record WsCustomerCarUpsertDto(
    string? CusID, string? CusCode, string CusName, string? DealerCode, string? Sex,
    string? Address, string? Mobile, string? Tel, string? Email, string? TaxCode,
    string? ContName, string? ContSex, string? ContMobile, string? ProvinceCode, string? DistrictCode,
    string? IDCardNo, string? Note, List<WsCustomerCarItemDto>? Cars);
public sealed record WsInsuranceAttachmentDto(long? ServiceWarrantyClaimId, string? RoNo, string? DealerCode, string FileName, string? FilePath, string? AttachmentType, string? Note);
public sealed record WsStockStatusUpdateDto(long? StockId, string? StockNo, string? DealerCode, string? SupplierID, string? CusID, string? DriverName, string? TruckNo, string? BillNo, string? Description, string? StaffID);
public sealed record WsCareBthCreateDto(string? CareBthId, string CusId, string? DealerCode, string? CarId, DateTime? DateBth, string? Status, DateTime? ContactDate, string? Remark);
public sealed record WsIdOrCodeListDto(List<long>? Ids, List<string>? Codes, string? DealerCode);
public sealed record WsPartTypeUpdateDto(long? Id, string? TypeCode, string TypeName, string? DealerCode);
public sealed record WsRoStockReqCreateDto(string? DealerCode, string RoNo, string? Assistant, string? Note);
public sealed record WsRoStockReqFinishDto(long? ReqId, string? ReqNo);
public sealed record WsWarrantyReportCreateV2Dto(
    string? ROWNo, string RoNo, string? DealerCode, string? Creator, string? Assistant,
    string? CusID, string? CusName, string? CusAddress, string? CusTel,
    string? Vin, string? PlateNo, string? CarID, string? ROWTID,
    string? NaturalCode, string? CauseCode, string? ErrorCodePN, string? ErrorCodeCD,
    string? PartIDError, string? CarStatus, string? CusRequest, string? Km, decimal? Amount, string? Note);
public sealed record WsHisDeleteDto(long? AutoId, string? RoNo, string? PlanedDeliveryDate);
public sealed record WsSessionRemoveDto(string? SessionId);
public sealed record WsPartDealerNameItemDto(string PartCode, string? DealerCode, string? PartName, string? VieName);
public sealed record WsPartDealerNameBatchDto(List<WsPartDealerNameItemDto>? Items);
public sealed record WsRoFlagPauseDto(long? RoId, string? RoNo, string FlagPause);
public sealed record WsRoStatusDto(long? RoId, string? RoNo, string Status);

/// <summary>
/// Controller đối chiếu 100% 49 WebMethod duy nhất (52 dòng Audit) từ WSCarSv, WSCarSvTab, WSHTC
/// và API tra cứu đầy đủ 493 mã lỗi nghiệp vụ kế thừa.
/// </summary>
[ApiController]
[Authorize]
[Route("api/v1")]
public sealed class LegacyWsParityController : ControllerBase
{
    private readonly AppDbContext _db;
    private readonly ITenantContext _tenant;

    public LegacyWsParityController(AppDbContext db, ITenantContext tenant)
    {
        _db = db;
        _tenant = tenant;
    }

    private static readonly IReadOnlyList<LegacyWsMethodDescriptor> WsCatalog = new LegacyWsMethodDescriptor[]
    {
        // 3 hàm chốt chặn từ WS_METHOD_THAT_SU_THIEU.tsv (cũng nằm trong 38 WS_METHOD_KHONG_DAUVET)
        new LegacyWsMethodDescriptor(1, "Rpt_Vehicle_Service_Frequency_WH", "WSCarSv.asmx.20210208.cs", "THAT_SU_THIEU", "Báo cáo Xưởng", "GET", "/api/v1/ws/rpt-vehicle-service-frequency-wh", "Thống kê tần suất xe vào xưởng dịch vụ theo biển số/VIN"),
        new LegacyWsMethodDescriptor(2, "Ser_ROWarrantyReport_HTCApproved_ForDealerAuto", "WSCarSv.asmx.cs", "THAT_SU_THIEU", "Bảo hành", "POST", "/api/v1/ws/rowarrantyreport-htc-approved-auto", "Tự động duyệt hồ sơ báo cáo bảo hành gửi từ Đại lý"),
        new LegacyWsMethodDescriptor(3, "SysSessionCleanSessionExpired", "WSHTC.cs", "THAT_SU_THIEU", "Hệ thống", "POST", "/api/v1/ws/sys-session-clean-expired", "Dọn dẹp phiên làm việc Sys_SessionHist đã hết hạn"),

        // 35 hàm còn lại từ WS_METHOD_KHONG_DAUVET.tsv
        new LegacyWsMethodDescriptor(4, "DlrPDIRequest_GetWH_FromDMSSales", "WSCarSv.asmx.20210208.cs", "KHONG_DAUVET", "PDI & Đồng bộ", "GET", "/api/v1/ws/dlr-pdi-request-get-wh", "Truy vấn yêu cầu PDI đại lý đồng bộ từ hệ thống Bán hàng"),
        new LegacyWsMethodDescriptor(5, "Mst_CarModelStd_Add", "WSCarSv.asmx.20210208.cs", "KHONG_DAUVET", "Danh mục Xe", "POST", "/api/v1/ws/mst-car-model-std-add", "Thêm mới/cập nhật danh mục Model tiêu chuẩn (Mst_CarModelStd)"),
        new LegacyWsMethodDescriptor(6, "OS_CommonSaveMasterData", "WSCarSv.asmx.cs", "KHONG_DAUVET", "Hệ thống", "POST", "/api/v1/ws/os-common-save-master-data", "Lưu đồng bộ bảng danh mục chung theo cặp TableName/Dataset"),
        new LegacyWsMethodDescriptor(7, "OS_Ser_CustomerCare72h_UpdateStatus", "WSCarSv.asmx.cs", "KHONG_DAUVET", "CSKH 72h", "POST", "/api/v1/ws/os-ser-customercare-72h-update-status", "Cập nhật trạng thái & phiếu khảo sát CSKH 72 giờ sau sửa chữa"),
        new LegacyWsMethodDescriptor(8, "OS_Ser_CustomerUpdateCarCreate", "WSCarSv.asmx.cs", "KHONG_DAUVET", "Khách hàng & Xe", "POST", "/api/v1/ws/os-ser-customer-update-car-create", "Cập nhật thông tin khách hàng và tạo bổ sung danh sách xe"),
        new LegacyWsMethodDescriptor(9, "OS_Ser_Customer_Create01", "WSCarSv.asmx.cs", "KHONG_DAUVET", "Khách hàng & Xe", "POST", "/api/v1/ws/os-ser-customer-create-01", "Tạo mới khách hàng dịch vụ kèm thông tin người liên hệ & xe"),
        new LegacyWsMethodDescriptor(10, "Rpt_Correct_Repair_Rate_WH", "WSCarSv.asmx.20210208.cs", "KHONG_DAUVET", "Báo cáo Xưởng", "GET", "/api/v1/ws/rpt-correct-repair-rate-wh", "Báo cáo tỷ lệ sửa chữa đúng ngay lần đầu (Fix-Right-First-Time)"),
        new LegacyWsMethodDescriptor(11, "SerGroupRepairGet", "WSCarSv.asmx.20210208.cs", "KHONG_DAUVET", "Xưởng Dịch vụ", "GET", "/api/v1/ws/ser-group-repair-get", "Tra cứu danh mục tổ/nhóm sửa chữa tại xưởng"),
        new LegacyWsMethodDescriptor(12, "SerInsuranceAttachmentCreate", "WSCarSv.asmx.20210208.cs", "KHONG_DAUVET", "Bảo hiểm & RO", "POST", "/api/v1/ws/ser-insurance-attachment-create", "Đính kèm chứng từ/hình ảnh hồ sơ bảo hiểm theo RO"),
        new LegacyWsMethodDescriptor(13, "SerInsuranceAttachmentGet", "WSCarSv.asmx.20210208.cs", "KHONG_DAUVET", "Bảo hiểm & RO", "GET", "/api/v1/ws/ser-insurance-attachment-get", "Lấy danh sách tệp đính kèm bảo hiểm theo RO/Đại lý"),
        new LegacyWsMethodDescriptor(14, "SerStockInStatusUpdateToExecuting", "WSCarSv.asmx.20210208.cs", "KHONG_DAUVET", "Kho Phụ tùng", "POST", "/api/v1/ws/ser-stock-in-status-executing", "Chuyển phiếu nhập kho sang trạng thái Đang thực hiện (Executing)"),
        new LegacyWsMethodDescriptor(15, "SerStockInStatusUpdateToPending", "WSCarSv.asmx.20210208.cs", "KHONG_DAUVET", "Kho Phụ tùng", "POST", "/api/v1/ws/ser-stock-in-status-pending", "Chuyển phiếu nhập kho về trạng thái Chờ xử lý (Pending)"),
        new LegacyWsMethodDescriptor(16, "SerStockOutGetWH", "WSCarSv.asmx.20210208.cs", "KHONG_DAUVET", "Kho Phụ tùng", "GET", "/api/v1/ws/ser-stock-out-get-wh", "Truy vấn phiếu xuất kho phụ tùng kèm dòng chi tiết"),
        new LegacyWsMethodDescriptor(17, "SerStockOutOrderGet01", "WSCarSv.asmx.20210208.cs", "KHONG_DAUVET", "Kho Phụ tùng", "GET", "/api/v1/ws/ser-stock-out-order-get-01", "Tra cứu lệnh xuất kho phụ tùng theo RO và đại lý"),
        new LegacyWsMethodDescriptor(18, "SerStockOutStatusUpdateToExecuting", "WSCarSv.asmx.20210208.cs", "KHONG_DAUVET", "Kho Phụ tùng", "POST", "/api/v1/ws/ser-stock-out-status-executing", "Chuyển phiếu xuất kho sang trạng thái Đang thực hiện (Executing)"),
        new LegacyWsMethodDescriptor(19, "SerStockOutStatusUpdateToFinished01", "WSCarSv.asmx.20210208.cs", "KHONG_DAUVET", "Kho Phụ tùng", "POST", "/api/v1/ws/ser-stock-out-status-finished-01", "Hoàn tất phiếu xuất kho phụ tùng (Finished)"),
        new LegacyWsMethodDescriptor(20, "SerStockOutStatusUpdateToPending", "WSCarSv.asmx.20210208.cs", "KHONG_DAUVET", "Kho Phụ tùng", "POST", "/api/v1/ws/ser-stock-out-status-pending", "Chuyển phiếu xuất kho về trạng thái Chờ xử lý (Pending)"),
        new LegacyWsMethodDescriptor(21, "Ser_CampaignMarketing_GetForCusUpdRO", "WSCarSv.asmx.20210208.cs", "KHONG_DAUVET", "Chiến dịch & KM", "GET", "/api/v1/ws/ser-campaign-marketing-get-for-ro", "Lấy chương trình khuyến mãi/chiến dịch áp dụng cho RO/Xe"),
        new LegacyWsMethodDescriptor(22, "Ser_CustomerCareBth_Create", "WSCarSv.asmx.20210208.cs", "KHONG_DAUVET", "CSKH Sinh nhật", "POST", "/api/v1/ws/ser-customercare-bth-create", "Tạo hồ sơ chăm sóc chúc mừng sinh nhật khách hàng"),
        new LegacyWsMethodDescriptor(23, "Ser_MST_PartExtra_Delete", "WSCarSv.asmx.cs", "KHONG_DAUVET", "Danh mục Dịch vụ", "POST", "/api/v1/ws/ser-mst-part-extra-delete", "Xóa định mức phụ tùng bảo dưỡng bổ sung (PartExtra)"),
        new LegacyWsMethodDescriptor(24, "Ser_MST_ROMaintanceSetting_Get", "WSCarSv.asmx.cs", "KHONG_DAUVET", "Danh mục Dịch vụ", "GET", "/api/v1/ws/ser-mst-ro-maintance-setting-get", "Tra cứu cấu hình cấp bảo dưỡng RO theo số Km"),
        new LegacyWsMethodDescriptor(25, "Ser_MST_ROWarrantyRenewal_Delete", "WSCarSv.asmx.cs", "KHONG_DAUVET", "Bảo hành", "POST", "/api/v1/ws/ser-mst-ro-warranty-renewal-delete", "Xóa danh mục gia hạn bảo hành (ROWarrantyRenewal)"),
        new LegacyWsMethodDescriptor(26, "Ser_MST_ROWorkArisingQuota_Delete", "WSCarSv.asmx.cs", "KHONG_DAUVET", "Bảo hành", "POST", "/api/v1/ws/ser-mst-ro-work-arising-quota-delete", "Xóa định mức công việc phát sinh bảo hành"),
        new LegacyWsMethodDescriptor(27, "Ser_Mst_PartType_Update", "WSCarSv.asmx.20210208.cs", "KHONG_DAUVET", "Kho Phụ tùng", "POST", "/api/v1/ws/ser-mst-part-type-update", "Cập nhật tên/mã loại phụ tùng dịch vụ"),
        new LegacyWsMethodDescriptor(28, "Ser_Mst_ServiceType_Delete", "WSCarSv.asmx.20210208.cs", "KHONG_DAUVET", "Danh mục Dịch vụ", "POST", "/api/v1/ws/ser-mst-service-type-delete", "Ngừng hiệu lực/xóa loại hình dịch vụ"),
        new LegacyWsMethodDescriptor(29, "Ser_ROStockRequisition_Create", "WSCarSv.asmx.20210208.cs", "KHONG_DAUVET", "Kho Phụ tùng", "POST", "/api/v1/ws/ser-ro-stock-requisition-create", "Tạo phiếu đề nghị cấp vật tư/phụ tùng cho RO"),
        new LegacyWsMethodDescriptor(30, "Ser_ROStockRequisition_Finish", "WSCarSv.asmx.20210208.cs", "KHONG_DAUVET", "Kho Phụ tùng", "POST", "/api/v1/ws/ser-ro-stock-requisition-finish", "Hoàn tất phiếu đề nghị xuất kho RO"),
        new LegacyWsMethodDescriptor(31, "Ser_ROWarrantyReportHTC_RLUU_Get_WH", "WSCarSv.asmx.20210208.cs", "KHONG_DAUVET", "Bảo hành", "GET", "/api/v1/ws/ser-ro-warranty-report-htc-rluu-get-wh", "Tra cứu báo cáo bảo hành lưu kho/đã gửi hãng"),
        new LegacyWsMethodDescriptor(32, "Ser_ROWarrantyReport_Create_V2", "WSCarSv.asmx.cs", "KHONG_DAUVET", "Bảo hành", "POST", "/api/v1/ws/ser-ro-warranty-report-create-v2", "Tạo báo cáo bảo hành phiên bản V2 (mã lỗi PN/CD & phụ tùng lỗi)"),
        new LegacyWsMethodDescriptor(33, "Ser_Ro_PlanedDeliveryDate_HisDelete", "WSCarSv.asmx.20210208.cs", "KHONG_DAUVET", "Xưởng Dịch vụ", "POST", "/api/v1/ws/ser-ro-planed-delivery-date-his-delete", "Xóa lịch sử gia hạn ngày dự kiến giao xe RO"),
        new LegacyWsMethodDescriptor(34, "SysSessionGet", "WSHTC.cs", "KHONG_DAUVET", "Hệ thống", "GET", "/api/v1/ws/sys-session-get", "Tra cứu danh sách phiên đăng nhập đang hoạt động"),
        new LegacyWsMethodDescriptor(35, "SysSessionRemove", "WSHTC.cs", "KHONG_DAUVET", "Hệ thống", "POST", "/api/v1/ws/sys-session-remove", "Thu hồi/đóng phiên làm việc theo SessionId"),
        new LegacyWsMethodDescriptor(36, "TST_Mst_Exchange_Unit_Get", "WSCarSv.asmx.cs", "KHONG_DAUVET", "Đặt hàng TST", "GET", "/api/v1/ws/tst-mst-exchange-unit-get", "Tra cứu hệ số quy đổi đơn vị tính giữa TST và DMS"),
        new LegacyWsMethodDescriptor(37, "TST_Mst_Part_HTVUpdateForDealerOnlyPartName", "WSCarSv.asmx.cs", "KHONG_DAUVET", "Đặt hàng TST", "POST", "/api/v1/ws/tst-mst-part-htv-update-dealer-name", "Cập nhật tên phụ tùng tiếng Việt từ HTV xuống đại lý"),
        new LegacyWsMethodDescriptor(38, "Support_Ser_App_GetWH", "WSCarSv.asmx.cs", "KHONG_DAUVET", "Đặt lịch hẹn", "GET", "/api/v1/ws/support-ser-app-get-wh", "Tra cứu lịch hẹn dịch vụ mở rộng kèm hạng mục công & phụ tùng"),

        // 11 hàm Tablet từ WS_tablet_KHONG_DAUVET.tsv
        new LegacyWsMethodDescriptor(39, "Rpt_Ser_RO_ExpTpAndROTpGroupByCVDVForTab", "WSCarSvTab.asmx.20210412.cs", "TABLET", "Tablet Reports", "GET", "/api/v1/ws/tab/rpt-ro-exptp-rotp-by-cvdv", "Tablet: Thống kê RO theo Loại thanh toán & Loại RO nhóm theo CVDV"),
        new LegacyWsMethodDescriptor(40, "Rpt_Ser_RO_ExpTpAndROTpGroupByDealerForTab", "WSCarSvTab.asmx.20210412.cs", "TABLET", "Tablet Reports", "GET", "/api/v1/ws/tab/rpt-ro-exptp-rotp-by-dealer", "Tablet: Thống kê RO theo Loại thanh toán & Loại RO nhóm theo Đại lý"),
        new LegacyWsMethodDescriptor(41, "Rpt_Ser_RO_RevenueByReportTypeForTab", "WSCarSvTab.asmx.20210412.cs", "TABLET", "Tablet Reports", "GET", "/api/v1/ws/tab/rpt-ro-revenue-by-report-type", "Tablet: Doanh thu dịch vụ theo loại báo cáo"),
        new LegacyWsMethodDescriptor(42, "Rpt_Ser_RO_RevenueGroupByCVDVForTab", "WSCarSvTab.asmx.20210412.cs", "TABLET", "Tablet Reports", "GET", "/api/v1/ws/tab/rpt-ro-revenue-by-cvdv", "Tablet: Tổng hợp doanh thu dịch vụ theo Cố vấn dịch vụ (CVDV)"),
        new LegacyWsMethodDescriptor(43, "Rpt_Ser_RO_RevenueGroupByDealerForTab", "WSCarSvTab.asmx.20210412.cs", "TABLET", "Tablet Reports", "GET", "/api/v1/ws/tab/rpt-ro-revenue-by-dealer", "Tablet: Tổng hợp doanh thu dịch vụ theo Đại lý"),
        new LegacyWsMethodDescriptor(44, "Rpt_Ser_RO_RevenuePartShellForTab", "WSCarSvTab.asmx.20210412.cs", "TABLET", "Tablet Reports", "GET", "/api/v1/ws/tab/rpt-ro-revenue-part-shell", "Tablet: Doanh thu phụ tùng & dầu nhờn Shell theo RO"),
        new LegacyWsMethodDescriptor(45, "Ser_Mst_FilePathVideo_GetForTab", "WSCarSvTab.asmx.20210412.cs", "TABLET", "Tablet Master", "GET", "/api/v1/ws/tab/ser-mst-file-path-video-get", "Tablet: Danh mục đường dẫn video hướng dẫn tiếp nhận"),
        new LegacyWsMethodDescriptor(46, "Ser_Mst_ModelAudImage_GetForTab", "WSCarSvTab.asmx.20210412.cs", "TABLET", "Tablet Master", "GET", "/api/v1/ws/tab/ser-mst-model-aud-image-get", "Tablet: Sơ đồ ảnh kiểm tra thân vỏ theo Model xe"),
        new LegacyWsMethodDescriptor(47, "Ser_Mst_ReceptionError_GetForTab", "WSCarSvTab.asmx.20210412.cs", "TABLET", "Tablet Master", "GET", "/api/v1/ws/tab/ser-mst-reception-error-get", "Tablet: Danh mục mã lỗi tiếp nhận xe nhanh"),
        new LegacyWsMethodDescriptor(48, "Ser_RO_UpdateFlagPause_ForTab", "WSCarSvTab.asmx.20210412.cs", "TABLET", "Tablet RO Action", "POST", "/api/v1/ws/tab/ser-ro-update-flag-pause", "Tablet: Tạm dừng / Tiếp tục tiến độ sửa chữa RO (FlagPause)"),
        new LegacyWsMethodDescriptor(49, "Ser_RO_UpdateStatus_ForTab", "WSCarSvTab.asmx.20210412.cs", "TABLET", "Tablet RO Action", "POST", "/api/v1/ws/tab/ser-ro-update-status", "Tablet: Cập nhật trạng thái lệnh sửa chữa RO trên Tablet"),
    };

    public static IReadOnlyList<LegacyWsMethodDescriptor> CatalogAll => WsCatalog;

    private IActionResult ErrorCodeResult(string code, string? detail = null)
    {
        var entry = LegacyErrorCodeRegistry.Find(code);
        var status = entry?.SuggestedHttpStatus ?? 400;
        var msg = string.IsNullOrWhiteSpace(detail)
            ? (entry?.MessageVi ?? code)
            : $"{entry?.MessageVi ?? code} Chi tiết: {detail}";
        return StatusCode(status, new { ok = false, code, module = entry?.Module, error = msg });
    }

    // ==================== 1. CATALOG ERROR CODES (493) & WEB METHODS (49/52) ====================

    [HttpGet("error-codes")]
    public IActionResult GetErrorCodes(
        [FromQuery] string? q,
        [FromQuery] string? module,
        [FromQuery] int? page,
        [FromQuery] int? pageSize)
    {
        var filtered = LegacyErrorCodeRegistry.Search(q, module);
        var safePageSize = pageSize is > 0 ? Math.Clamp(pageSize.Value, 1, 500) : filtered.Count;
        var safePage = Math.Max(1, page ?? 1);
        var paged = (page.HasValue || pageSize.HasValue)
            ? filtered.Skip((safePage - 1) * safePageSize).Take(safePageSize).ToList()
            : filtered.ToList();

        var moduleCounts = LegacyErrorCodeRegistry.All
            .GroupBy(x => x.Module)
            .ToDictionary(g => g.Key, g => g.Count());

        return Ok(new
        {
            total = LegacyErrorCodeRegistry.All.Count,
            count = filtered.Count,
            page = safePage,
            pageSize = safePageSize,
            modules = LegacyErrorCodeRegistry.Modules,
            moduleCounts,
            items = paged
        });
    }

    [HttpGet("error-codes/{code}")]
    public IActionResult GetErrorCodeByCode(string code)
    {
        var found = LegacyErrorCodeRegistry.Find(code);
        return found is null
            ? NotFound(new { error = $"Không tìm thấy mã lỗi '{code}' trong danh mục 493 mã lỗi." })
            : Ok(found);
    }

    [HttpGet("ws/catalog")]
    public IActionResult GetWsCatalog([FromQuery] string? q, [FromQuery] string? group)
    {
        IEnumerable<LegacyWsMethodDescriptor> query = WsCatalog;
        if (!string.IsNullOrWhiteSpace(group))
        {
            var g = group.Trim();
            if (g.Equals("THAT_SU_THIEU", StringComparison.OrdinalIgnoreCase))
                query = query.Where(x => x.GapGroup == "THAT_SU_THIEU");
            else if (g.Equals("KHONG_DAUVET", StringComparison.OrdinalIgnoreCase))
                query = query.Where(x => x.GapGroup is "THAT_SU_THIEU" or "KHONG_DAUVET");
            else if (g.Equals("TABLET", StringComparison.OrdinalIgnoreCase))
                query = query.Where(x => x.GapGroup == "TABLET");
        }
        if (!string.IsNullOrWhiteSpace(q))
        {
            var kw = q.Trim();
            query = query.Where(x =>
                x.MethodName.Contains(kw, StringComparison.OrdinalIgnoreCase) ||
                x.Module.Contains(kw, StringComparison.OrdinalIgnoreCase) ||
                x.SourceFile.Contains(kw, StringComparison.OrdinalIgnoreCase) ||
                x.DescriptionVi.Contains(kw, StringComparison.OrdinalIgnoreCase));
        }
        var items = query.ToList();
        return Ok(new
        {
            totalTsvRows = 52,
            uniqueCount = WsCatalog.Count,
            mustCloseCount = 3,
            nonTabletCount = 38,
            tabletCount = 11,
            count = items.Count,
            items
        });
    }

    // ==================== 2. 3 HAM THAT_SU_THIEU ====================

    /// <summary>#1 Rpt_Vehicle_Service_Frequency_WH</summary>
    [HttpGet("ws/rpt-vehicle-service-frequency-wh")]
    public async Task<IActionResult> RptVehicleServiceFrequencyWh(
        [FromQuery] string? dealerCode,
        [FromQuery] string? checkInDateFrom,
        [FromQuery] string? checkInDateTo,
        [FromQuery] string? vin,
        CancellationToken ct)
    {
        var q = _db.RepairOrders.AsNoTracking().Where(r => r.OrgId == _tenant.OrgId);
        if (!string.IsNullOrWhiteSpace(dealerCode))
        {
            var dc = dealerCode.Trim().ToUpperInvariant();
            q = q.Where(r => r.DealerCode != null && r.DealerCode.ToUpper() == dc);
        }
        if (!string.IsNullOrWhiteSpace(vin))
        {
            var v = vin.Trim().ToUpperInvariant();
            q = q.Where(r => (r.Vin != null && r.Vin.ToUpper().Contains(v)) || r.LicensePlate.ToUpper().Contains(v));
        }
        if (DateTime.TryParse(checkInDateFrom, out var df))
            q = q.Where(r => (r.CheckInDate ?? r.CreatedAt) >= df);
        if (DateTime.TryParse(checkInDateTo, out var dt))
            q = q.Where(r => (r.CheckInDate ?? r.CreatedAt) <= dt.Date.AddDays(1).AddTicks(-1));

        var rows = await q.Select(r => new
        {
            r.DealerCode,
            Vin = r.Vin ?? "",
            r.LicensePlate,
            r.CusName,
            r.ModelID,
            r.Km,
            CheckIn = r.CheckInDate ?? r.CreatedAt
        }).ToListAsync(ct);

        var items = rows
            .GroupBy(r => new { Dealer = r.DealerCode ?? "", Key = string.IsNullOrWhiteSpace(r.Vin) ? r.LicensePlate : r.Vin })
            .Select(g => new
            {
                dealerCode = g.Key.Dealer,
                vehicleKey = g.Key.Key,
                vin = g.Select(x => x.Vin).FirstOrDefault(x => !string.IsNullOrWhiteSpace(x)) ?? "",
                licensePlate = g.Select(x => x.LicensePlate).FirstOrDefault(x => !string.IsNullOrWhiteSpace(x)) ?? "",
                cusName = g.Select(x => x.CusName).FirstOrDefault(x => !string.IsNullOrWhiteSpace(x)) ?? "",
                modelId = g.Select(x => x.ModelID).FirstOrDefault(x => !string.IsNullOrWhiteSpace(x)) ?? "",
                serviceFrequency = g.Count(),
                lastCheckInDate = g.Max(x => x.CheckIn).ToString("yyyy-MM-dd HH:mm"),
                firstCheckInDate = g.Min(x => x.CheckIn).ToString("yyyy-MM-dd HH:mm")
            })
            .OrderByDescending(x => x.serviceFrequency)
            .ThenBy(x => x.dealerCode)
            .Take(500)
            .ToList();

        return Ok(new { ok = true, method = "Rpt_Vehicle_Service_Frequency_WH", count = items.Count, items });
    }

    /// <summary>#2 Ser_ROWarrantyReport_HTCApproved_ForDealerAuto</summary>
    [HttpPost("ws/rowarrantyreport-htc-approved-auto")]
    public async Task<IActionResult> SerRoWarrantyReportHtcApprovedAuto([FromBody] WsApprovedClaimBatchDto dto, CancellationToken ct)
    {
        if (dto?.Items is null || dto.Items.Count == 0)
            return ErrorCodeResult("Ser_ROWarrantyReport_HTCApproved_ForDealerAutoTableNotBlank");

        var approvedBy = string.IsNullOrWhiteSpace(dto.ApprovedBy) ? (User.Identity?.Name ?? "HTC_AUTO") : dto.ApprovedBy.Trim();
        var updated = new List<object>();

        foreach (var item in dto.Items)
        {
            ServiceWarrantyClaim? claim = null;
            if (item.ClaimId is > 0)
                claim = await _db.ServiceWarrantyClaims.FirstOrDefaultAsync(x => x.OrgId == _tenant.OrgId && x.Id == item.ClaimId.Value, ct);
            if (claim is null && !string.IsNullOrWhiteSpace(item.ROWNo))
                claim = await _db.ServiceWarrantyClaims.FirstOrDefaultAsync(x => x.OrgId == _tenant.OrgId && x.ROWNo == item.ROWNo.Trim(), ct);

            if (claim is null)
                return ErrorCodeResult("Ser_ROWarrantyReport_HTCApproved_ForDealerAuto_InvalidROWID", item.ROWNo ?? item.ClaimId?.ToString());

            claim.WarrantyStatus = "HTCApproved";
            claim.ApprovedDate = DateTime.UtcNow;
            claim.ApprovedBy = approvedBy;
            claim.HtcNote = string.IsNullOrWhiteSpace(item.Note) ? claim.HtcNote : item.Note.Trim();
            claim.UpdatedAt = DateTime.UtcNow;
            claim.LogLUDateTime = DateTime.UtcNow;
            claim.LogLUBy = approvedBy;

            _db.ServiceWarrantyClaimTransactions.Add(new ServiceWarrantyClaimTransaction
            {
                OrgId = _tenant.OrgId,
                ClaimId = claim.Id,
                Creator = approvedBy,
                CurrentStatus = "HTCApproved",
                Note = item.Note ?? "Tự động phê duyệt qua WS Parity",
                CreatedDate = DateTime.UtcNow,
                CreatedBy = approvedBy,
                LogLUDateTime = DateTime.UtcNow,
                LogLUBy = approvedBy
            });

            updated.Add(new { claim.Id, claim.ROWNo, claim.DealerCode, claim.WarrantyStatus, claim.ApprovedBy, claim.ApprovedDate });
        }

        await _db.SaveChangesAsync(ct);
        return Ok(new { ok = true, method = "Ser_ROWarrantyReport_HTCApproved_ForDealerAuto", count = updated.Count, items = updated });
    }

    /// <summary>#3 SysSessionCleanSessionExpired</summary>
    [HttpPost("ws/sys-session-clean-expired")]
    public async Task<IActionResult> SysSessionCleanExpired([FromBody] WsCleanSessionDto? dto, CancellationToken ct)
    {
        var hours = Math.Clamp(dto?.ExpireHours ?? 24, 1, 8760);
        var cutoff = DateTime.UtcNow.AddHours(-hours);
        var expired = await _db.SysSessionHists
            .Where(s => s.OrgId == _tenant.OrgId && s.LogLUDateTime < cutoff)
            .ToListAsync(ct);

        if (expired.Count > 0)
        {
            _db.SysSessionHists.RemoveRange(expired);
            await _db.SaveChangesAsync(ct);
        }

        var remaining = await _db.SysSessionHists.CountAsync(s => s.OrgId == _tenant.OrgId, ct);
        return Ok(new { ok = true, method = "SysSessionCleanSessionExpired", cleaned = expired.Count, remaining, cutoff });
    }

    // ==================== 3. 35 HAM WS_METHOD_KHONG_DAUVET CON LAI ====================

    [HttpGet("ws/dlr-pdi-request-get-wh")]
    public async Task<IActionResult> DlrPdiRequestGetWh([FromQuery] string? dealerCode, [FromQuery] string? status, [FromQuery] int? start, [FromQuery] int? count, CancellationToken ct)
    {
        var skip = Math.Max(0, start ?? 0);
        var take = Math.Clamp(count ?? 50, 1, 200);
        var q = _db.DlrPdiRequests.AsNoTracking().Where(x => x.OrgId == _tenant.OrgId);
        if (!string.IsNullOrWhiteSpace(dealerCode)) q = q.Where(x => x.DealerCode == dealerCode.Trim());
        if (!string.IsNullOrWhiteSpace(status)) q = q.Where(x => x.Status == status.Trim());

        var total = await q.CountAsync(ct);
        var headers = await q.OrderByDescending(x => x.CreatedAt).Skip(skip).Take(take).ToListAsync(ct);
        var ids = headers.Select(h => h.Id).ToList();
        var details = await _db.DlrPdiRequestDetails.AsNoTracking()
            .Where(d => d.OrgId == _tenant.OrgId && ids.Contains(d.DlrPdiReqId))
            .ToListAsync(ct);

        return Ok(new { ok = true, method = "DlrPDIRequest_GetWH_FromDMSSales", total, count = headers.Count, items = headers, details });
    }

    [HttpPost("ws/mst-car-model-std-add")]
    public async Task<IActionResult> MstCarModelStdAdd([FromBody] WsCarModelStdAddDto dto, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(dto.ModelCode)) return ErrorCodeResult("Mst_CarModelStd_Add_InvalidModelCode");
        if (string.IsNullOrWhiteSpace(dto.ModelName)) return ErrorCodeResult("Mst_CarModelStd_Add_InvalidModelName");

        var code = dto.ModelCode.Trim().ToUpperInvariant();
        var item = await _db.CarModelStds.FirstOrDefaultAsync(x => x.OrgId == _tenant.OrgId && x.ModelCode == code, ct);
        if (item is null)
        {
            item = new CarModelStd
            {
                OrgId = _tenant.OrgId,
                ModelCode = code,
                ModelName = dto.ModelName.Trim(),
                SegmentType = dto.SegmentType?.Trim(),
                Remark = dto.Remark?.Trim(),
                FlagActive = "1",
                FlagBusinessPlan = "1",
                CreatedAt = DateTime.UtcNow,
                UpdatedAt = DateTime.UtcNow,
                CreatedDate = DateTime.UtcNow,
                CreatedBy = User.Identity?.Name ?? "system"
            };
            _db.CarModelStds.Add(item);
        }
        else
        {
            item.ModelName = dto.ModelName.Trim();
            item.SegmentType = dto.SegmentType?.Trim() ?? item.SegmentType;
            item.Remark = dto.Remark?.Trim() ?? item.Remark;
            item.UpdatedAt = DateTime.UtcNow;
            item.LogLUDateTime = DateTime.UtcNow;
            item.LogLUBy = User.Identity?.Name ?? "system";
        }
        await _db.SaveChangesAsync(ct);
        return Ok(new { ok = true, method = "Mst_CarModelStd_Add", item });
    }

    [HttpPost("ws/os-common-save-master-data")]
    public async Task<IActionResult> OsCommonSaveMasterData([FromBody] WsMasterSaveBatchDto dto, CancellationToken ct)
    {
        if (dto?.Items is null || dto.Items.Count == 0)
            return ErrorCodeResult("CommonAppData_CanNotUpdate", "Danh sách master trống");

        var catDefault = string.IsNullOrWhiteSpace(dto.TableName) ? "COMMON_MASTER" : dto.TableName.Trim();
        var saved = new List<MasterItem>();
        foreach (var row in dto.Items)
        {
            if (string.IsNullOrWhiteSpace(row.Code)) continue;
            var cat = string.IsNullOrWhiteSpace(row.Category) ? catDefault : row.Category.Trim();
            var code = row.Code.Trim();
            var existing = await _db.Masters.FirstOrDefaultAsync(m => m.OrgId == _tenant.OrgId && m.Category == cat && m.Code == code, ct);
            if (existing is null)
            {
                existing = new MasterItem
                {
                    OrgId = _tenant.OrgId,
                    Category = cat,
                    Code = code,
                    Name = row.Name.Trim(),
                    ParentCode = row.ParentCode?.Trim(),
                    Status = string.IsNullOrWhiteSpace(row.Status) ? "1" : row.Status.Trim(),
                    CreatedAt = DateTime.UtcNow
                };
                _db.Masters.Add(existing);
            }
            else
            {
                existing.Name = row.Name.Trim();
                existing.ParentCode = row.ParentCode?.Trim() ?? existing.ParentCode;
                if (!string.IsNullOrWhiteSpace(row.Status)) existing.Status = row.Status.Trim();
            }
            saved.Add(existing);
        }
        await _db.SaveChangesAsync(ct);
        return Ok(new { ok = true, method = "OS_CommonSaveMasterData", count = saved.Count, items = saved });
    }

    [HttpPost("ws/os-ser-customercare-72h-update-status")]
    public async Task<IActionResult> OsSerCustomerCare72hUpdateStatus([FromBody] WsCare72hUpdateDto dto, CancellationToken ct)
    {
        CustomerCare? care = null;
        if (dto.CareId is > 0)
            care = await _db.CustomerCares.FirstOrDefaultAsync(x => x.OrgId == _tenant.OrgId && x.Id == dto.CareId.Value, ct);
        if (care is null && !string.IsNullOrWhiteSpace(dto.CareNo))
            care = await _db.CustomerCares.FirstOrDefaultAsync(x => x.OrgId == _tenant.OrgId && x.CareNo == dto.CareNo.Trim(), ct);
        if (care is null) return ErrorCodeResult("Ser_CustomerCare_NotFound");

        if (!string.IsNullOrWhiteSpace(dto.Status)) care.Status = dto.Status.Trim();
        if (!string.IsNullOrWhiteSpace(dto.Note)) care.Note = dto.Note.Trim();
        if (DateTime.TryParse(dto.ContactDate, out var cdt)) care.ContactDate = cdt;
        care.ContactedAt = DateTime.UtcNow;

        var s = dto.Surveys ?? new List<string?>();
        string? Sv(int idx) => idx >= 0 && idx < s.Count ? s[idx] : null;
        var survey = await _db.CustomerCareSurveys.FirstOrDefaultAsync(x => x.OrgId == _tenant.OrgId && x.CareNo == care.CareNo, ct);
        if (survey is null)
        {
            survey = new CustomerCareSurvey
            {
                OrgId = _tenant.OrgId,
                CareNo = care.CareNo,
                RONo = dto.RoNo ?? care.RONo,
                CreatedAt = DateTime.UtcNow,
                CreatedBy = User.Identity?.Name ?? "system"
            };
            _db.CustomerCareSurveys.Add(survey);
        }
        if (DateTime.TryParse(dto.FinishedDate, out var fdt)) survey.FinishedDate = fdt;
        survey.ContactDate = care.ContactDate;
        survey.OrderID = dto.OrderId ?? survey.OrderID;
        survey.CusCareType = dto.CusCareType ?? care.CareType;
        survey.FyourCSSH = dto.FyourCSSH ?? survey.FyourCSSH;
        survey.WFBasicNeeds = dto.WFBasicNeeds ?? survey.WFBasicNeeds;
        survey.YourCarProblem = dto.YourCarProblem ?? survey.YourCarProblem;
        survey.YourRIWN = dto.YourRIWN ?? survey.YourRIWN;
        survey.YourSatisfyQSv = dto.YourSatisfyQSv ?? survey.YourSatisfyQSv;
        survey.YourHopeOfOur = dto.YourHopeOfOur ?? survey.YourHopeOfOur;
        survey.SurveyGmail = dto.SurveyGmail ?? survey.SurveyGmail;
        survey.Remark = dto.Remark ?? survey.Remark;
        survey.Note = dto.Note ?? survey.Note;
        survey.SurveyDateTime = DateTime.UtcNow;
        survey.UpdatedAt = DateTime.UtcNow;
        if (s.Count > 0)
        {
            survey.Survey1 = Sv(0); survey.Survey2 = Sv(1); survey.Survey3 = Sv(2); survey.Survey4 = Sv(3);
            survey.Survey5 = Sv(4); survey.Survey6 = Sv(5); survey.Survey7 = Sv(6); survey.Survey8 = Sv(7);
            survey.Survey9 = Sv(8); survey.Survey10 = Sv(9); survey.Survey11 = Sv(10); survey.Survey12 = Sv(11);
            survey.Survey13 = Sv(12); survey.Survey14 = Sv(13); survey.Survey15 = Sv(14); survey.Survey16 = Sv(15);
            survey.Survey17 = Sv(16); survey.Survey18 = Sv(17); survey.Survey19 = Sv(18); survey.Survey20 = Sv(19);
            survey.Survey21 = Sv(20); survey.Survey22 = Sv(21); survey.Survey23 = Sv(22); survey.Survey24 = Sv(23);
            survey.Survey25 = Sv(24); survey.Survey26 = Sv(25); survey.Survey27 = Sv(26); survey.Survey28 = Sv(27);
        }

        await _db.SaveChangesAsync(ct);
        return Ok(new { ok = true, method = "OS_Ser_CustomerCare72h_UpdateStatus", care, survey });
    }

    [HttpPost("ws/os-ser-customer-update-car-create")]
    public Task<IActionResult> OsSerCustomerUpdateCarCreate([FromBody] WsCustomerCarUpsertDto dto, CancellationToken ct)
        => UpsertCustomerAndCarsAsync("OS_Ser_CustomerUpdateCarCreate", dto, isCreateOnly: false, ct);

    [HttpPost("ws/os-ser-customer-create-01")]
    public Task<IActionResult> OsSerCustomerCreate01([FromBody] WsCustomerCarUpsertDto dto, CancellationToken ct)
        => UpsertCustomerAndCarsAsync("OS_Ser_Customer_Create01", dto, isCreateOnly: true, ct);

    private async Task<IActionResult> UpsertCustomerAndCarsAsync(string methodName, WsCustomerCarUpsertDto dto, bool isCreateOnly, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(dto.CusName)) return ErrorCodeResult("Ser_CustomerTableNotFound", "Thiếu tên khách hàng");
        var code = string.IsNullOrWhiteSpace(dto.CusCode) ? (dto.CusID ?? $"CUS{DateTime.UtcNow:yyyyMMddHHmmss}") : dto.CusCode.Trim();
        var cus = isCreateOnly ? null : await _db.ServiceCustomers.FirstOrDefaultAsync(c => c.OrgId == _tenant.OrgId && c.CusCode == code, ct);
        if (cus is null)
        {
            cus = new ServiceCustomer
            {
                OrgId = _tenant.OrgId,
                CusCode = code,
                CusName = dto.CusName.Trim(),
                DealerCode = dto.DealerCode?.Trim(),
                Sex = dto.Sex?.Trim(),
                Address = dto.Address?.Trim(),
                Mobile = dto.Mobile?.Trim(),
                Tel = dto.Tel?.Trim(),
                Email = dto.Email?.Trim(),
                TaxCode = dto.TaxCode?.Trim(),
                ContName = dto.ContName?.Trim(),
                ContSex = dto.ContSex?.Trim(),
                ContMobile = dto.ContMobile?.Trim(),
                ProvinceCode = dto.ProvinceCode?.Trim(),
                DistrictCode = dto.DistrictCode?.Trim(),
                IDCardNo = dto.IDCardNo?.Trim(),
                Note = dto.Note?.Trim(),
                FlagActive = "1",
                CreatedDate = DateTime.UtcNow,
                UpdatedAt = DateTime.UtcNow,
                CreatedBy = User.Identity?.Name ?? "system"
            };
            _db.ServiceCustomers.Add(cus);
        }
        else
        {
            cus.CusName = dto.CusName.Trim();
            cus.Address = dto.Address?.Trim() ?? cus.Address;
            cus.Mobile = dto.Mobile?.Trim() ?? cus.Mobile;
            cus.ContName = dto.ContName?.Trim() ?? cus.ContName;
            cus.ContMobile = dto.ContMobile?.Trim() ?? cus.ContMobile;
            cus.UpdatedAt = DateTime.UtcNow;
            cus.LogLUDateTime = DateTime.UtcNow;
        }

        var cars = new List<ServiceCar>();
        if (dto.Cars is not null)
        {
            foreach (var c in dto.Cars)
            {
                if (string.IsNullOrWhiteSpace(c.FrameNo)) continue;
                var frame = c.FrameNo.Trim().ToUpperInvariant();
                var car = await _db.ServiceCars.FirstOrDefaultAsync(x => x.OrgId == _tenant.OrgId && x.FrameNo == frame, ct);
                if (car is null)
                {
                    car = new ServiceCar
                    {
                        OrgId = _tenant.OrgId,
                        FrameNo = frame,
                        PlateNo = c.PlateNo?.Trim(),
                        EngineNo = c.EngineNo?.Trim(),
                        ModelCode = c.ModelCode?.Trim(),
                        ColorCode = c.ColorCode?.Trim(),
                        TradeMark = string.IsNullOrWhiteSpace(c.TradeMark) ? "Hyundai" : c.TradeMark.Trim(),
                        CusID = cus.CusCode,
                        CusName = cus.CusName,
                        CusMobile = cus.Mobile,
                        DealerCode = dto.DealerCode?.Trim(),
                        FlagActive = "1",
                        CreatedAt = DateTime.UtcNow
                    };
                    _db.ServiceCars.Add(car);
                }
                else
                {
                    car.CusID = cus.CusCode;
                    car.CusName = cus.CusName;
                    if (!string.IsNullOrWhiteSpace(c.PlateNo)) car.PlateNo = c.PlateNo.Trim();
                }
                cars.Add(car);
            }
        }
        await _db.SaveChangesAsync(ct);
        return Ok(new { ok = true, method = methodName, customer = cus, carsCount = cars.Count, cars });
    }

    [HttpGet("ws/rpt-correct-repair-rate-wh")]
    public async Task<IActionResult> RptCorrectRepairRateWh([FromQuery] string? dealerCode, [FromQuery] string? checkInDateFrom, [FromQuery] string? checkInDateTo, CancellationToken ct)
    {
        var q = _db.RepairOrders.AsNoTracking().Where(r => r.OrgId == _tenant.OrgId);
        if (!string.IsNullOrWhiteSpace(dealerCode))
        {
            var dc = dealerCode.Trim().ToUpperInvariant();
            q = q.Where(r => r.DealerCode != null && r.DealerCode.ToUpper() == dc);
        }
        if (DateTime.TryParse(checkInDateFrom, out var df)) q = q.Where(r => (r.CheckInDate ?? r.CreatedAt) >= df);
        if (DateTime.TryParse(checkInDateTo, out var dt)) q = q.Where(r => (r.CheckInDate ?? r.CreatedAt) <= dt.Date.AddDays(1).AddTicks(-1));

        var list = await q.Select(r => new { Dealer = r.DealerCode ?? "UNKNOWN", r.IsReRepair }).ToListAsync(ct);
        var items = list
            .GroupBy(x => x.Dealer)
            .Select(g =>
            {
                var total = g.Count();
                var reRepair = g.Count(x => x.IsReRepair is "1" or "Y" or "true");
                var correct = total - reRepair;
                return new
                {
                    dealerCode = g.Key,
                    totalRo = total,
                    correctRo = correct,
                    reRepairRo = reRepair,
                    correctRepairRatePct = total > 0 ? Math.Round(correct * 100.0 / total, 2) : 100.0
                };
            })
            .OrderBy(x => x.dealerCode)
            .ToList();

        return Ok(new { ok = true, method = "Rpt_Correct_Repair_Rate_WH", count = items.Count, items });
    }

    [HttpGet("ws/ser-group-repair-get")]
    public async Task<IActionResult> SerGroupRepairGet([FromQuery] string? dealerCode, [FromQuery] string? groupRNo, [FromQuery] string? isActive, CancellationToken ct)
    {
        var q = _db.GroupRepairs.AsNoTracking().Where(x => x.OrgId == _tenant.OrgId);
        if (!string.IsNullOrWhiteSpace(dealerCode)) q = q.Where(x => x.DealerCode == dealerCode.Trim());
        if (!string.IsNullOrWhiteSpace(groupRNo)) q = q.Where(x => x.GroupRNo.Contains(groupRNo.Trim()));
        if (!string.IsNullOrWhiteSpace(isActive)) q = q.Where(x => x.IsActive == isActive.Trim());
        var items = await q.OrderBy(x => x.GroupRNo).ToListAsync(ct);
        return Ok(new { ok = true, method = "SerGroupRepairGet", count = items.Count, items });
    }

    [HttpPost("ws/ser-insurance-attachment-create")]
    public async Task<IActionResult> SerInsuranceAttachmentCreate([FromBody] WsInsuranceAttachmentDto dto, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(dto.FileName)) return ErrorCodeResult("Ser_RO_Attachment_Upload", "Thiếu tên tệp đính kèm");
        if (dto.ServiceWarrantyClaimId is > 0)
        {
            var att = new WarrantyAttachment
            {
                OrgId = _tenant.OrgId,
                ServiceWarrantyClaimId = dto.ServiceWarrantyClaimId.Value,
                FileName = dto.FileName.Trim(),
                FileNote = dto.Note?.Trim(),
                CreatedAt = DateTime.UtcNow
            };
            _db.WarrantyAttachments.Add(att);
            await _db.SaveChangesAsync(ct);
            return Ok(new { ok = true, method = "SerInsuranceAttachmentCreate", type = "WarrantyAttachment", item = att });
        }

        var roAtt = new RoAttachment
        {
            OrgId = _tenant.OrgId,
            RONo = dto.RoNo?.Trim() ?? "",
            ImageName = dto.FileName.Trim(),
            ImagePath = dto.FilePath?.Trim(),
            AttachmentType = string.IsNullOrWhiteSpace(dto.AttachmentType) ? "INSURANCE" : dto.AttachmentType.Trim(),
            Remark = dto.Note?.Trim(),
            CreatedAt = DateTime.UtcNow
        };
        _db.RoAttachments.Add(roAtt);
        await _db.SaveChangesAsync(ct);
        return Ok(new { ok = true, method = "SerInsuranceAttachmentCreate", type = "RoAttachment", item = roAtt });
    }

    [HttpGet("ws/ser-insurance-attachment-get")]
    public async Task<IActionResult> SerInsuranceAttachmentGet([FromQuery] string? roNo, [FromQuery] string? attachmentType, CancellationToken ct)
    {
        var q = _db.RoAttachments.AsNoTracking().Where(x => x.OrgId == _tenant.OrgId);
        if (!string.IsNullOrWhiteSpace(roNo)) q = q.Where(x => x.RONo == roNo.Trim());
        if (!string.IsNullOrWhiteSpace(attachmentType)) q = q.Where(x => x.AttachmentType == attachmentType.Trim());
        var items = await q.OrderByDescending(x => x.CreatedAt).Take(200).ToListAsync(ct);
        return Ok(new { ok = true, method = "SerInsuranceAttachmentGet", count = items.Count, items });
    }

    [HttpPost("ws/ser-stock-in-status-executing")]
    public Task<IActionResult> SerStockInStatusExecuting([FromBody] WsStockStatusUpdateDto dto, CancellationToken ct)
        => UpdatePartStockInStatusAsync("SerStockInStatusUpdateToExecuting", dto, "Executing", "Đang nhập kho", ct);

    [HttpPost("ws/ser-stock-in-status-pending")]
    public Task<IActionResult> SerStockInStatusPending([FromBody] WsStockStatusUpdateDto dto, CancellationToken ct)
        => UpdatePartStockInStatusAsync("SerStockInStatusUpdateToPending", dto, "Pending", "Chờ nhập kho", ct);

    private async Task<IActionResult> UpdatePartStockInStatusAsync(string method, WsStockStatusUpdateDto dto, string status, string statusText, CancellationToken ct)
    {
        var row = await FindPartStockInAsync(dto, ct);
        if (row is null) return ErrorCodeResult("Ser_Inv_StockIn_CheckDB_Inv_StockInNotFound");
        row.Status = status;
        row.StatusText = statusText;
        if (!string.IsNullOrWhiteSpace(dto.DriverName)) row.DriverName = dto.DriverName.Trim();
        if (!string.IsNullOrWhiteSpace(dto.TruckNo)) row.TruckNo = dto.TruckNo.Trim();
        if (!string.IsNullOrWhiteSpace(dto.BillNo)) row.BillNo = dto.BillNo.Trim();
        if (!string.IsNullOrWhiteSpace(dto.Description)) row.Description = dto.Description.Trim();
        row.LogLUDateTime = DateTime.UtcNow;
        row.LogLUBy = User.Identity?.Name ?? "system";
        await _db.SaveChangesAsync(ct);
        return Ok(new { ok = true, method, item = row });
    }

    private async Task<PartStockIn?> FindPartStockInAsync(WsStockStatusUpdateDto dto, CancellationToken ct)
    {
        if (dto.StockId is > 0)
            return await _db.PartStockIns.FirstOrDefaultAsync(x => x.OrgId == _tenant.OrgId && x.Id == dto.StockId.Value, ct);
        if (!string.IsNullOrWhiteSpace(dto.StockNo))
            return await _db.PartStockIns.FirstOrDefaultAsync(x => x.OrgId == _tenant.OrgId && x.StockInNo == dto.StockNo.Trim(), ct);
        return null;
    }

    [HttpGet("ws/ser-stock-out-get-wh")]
    public async Task<IActionResult> SerStockOutGetWh([FromQuery] string? dealerCode, [FromQuery] string? stockOutNo, [FromQuery] string? status, [FromQuery] string? truckNo, CancellationToken ct)
    {
        var q = _db.PartStockOuts.AsNoTracking().Where(x => x.OrgId == _tenant.OrgId);
        if (!string.IsNullOrWhiteSpace(dealerCode)) q = q.Where(x => x.DealerCode == dealerCode.Trim());
        if (!string.IsNullOrWhiteSpace(stockOutNo)) q = q.Where(x => x.StockOutNo.Contains(stockOutNo.Trim()));
        if (!string.IsNullOrWhiteSpace(status)) q = q.Where(x => x.Status == status.Trim());
        if (!string.IsNullOrWhiteSpace(truckNo)) q = q.Where(x => x.TruckNo == truckNo.Trim());
        var headers = await q.OrderByDescending(x => x.StockOutDate).Take(100).ToListAsync(ct);
        var ids = headers.Select(h => h.Id).ToList();
        var lines = await _db.PartStockOutLines.AsNoTracking().Where(l => l.OrgId == _tenant.OrgId && ids.Contains(l.StockOutId)).ToListAsync(ct);
        return Ok(new { ok = true, method = "SerStockOutGetWH", count = headers.Count, items = headers, details = lines });
    }

    [HttpGet("ws/ser-stock-out-order-get-01")]
    public async Task<IActionResult> SerStockOutOrderGet01([FromQuery] string? dealerCode, [FromQuery] string? roNo, [FromQuery] string? stockOutOrderNo, CancellationToken ct)
    {
        var q = _db.SerStockOutOrders.AsNoTracking().Where(x => x.OrgId == _tenant.OrgId);
        if (!string.IsNullOrWhiteSpace(dealerCode)) q = q.Where(x => x.DealerCode == dealerCode.Trim());
        if (!string.IsNullOrWhiteSpace(roNo)) q = q.Where(x => x.RONo == roNo.Trim());
        if (!string.IsNullOrWhiteSpace(stockOutOrderNo)) q = q.Where(x => x.StockOutOrderNo.Contains(stockOutOrderNo.Trim()));
        var orders = await q.OrderByDescending(x => x.CreatedDate).Take(100).ToListAsync(ct);
        var ids = orders.Select(o => o.Id).ToList();
        var lines = await _db.SerStockOutOrderLines.AsNoTracking().Where(l => l.OrgId == _tenant.OrgId && ids.Contains(l.OrderId)).ToListAsync(ct);
        return Ok(new { ok = true, method = "SerStockOutOrderGet01", count = orders.Count, items = orders, lines });
    }

    [HttpPost("ws/ser-stock-out-status-executing")]
    public Task<IActionResult> SerStockOutStatusExecuting([FromBody] WsStockStatusUpdateDto dto, CancellationToken ct)
        => UpdatePartStockOutStatusAsync("SerStockOutStatusUpdateToExecuting", dto, "Executing", "Đang xuất kho", ct);

    [HttpPost("ws/ser-stock-out-status-finished-01")]
    public Task<IActionResult> SerStockOutStatusFinished01([FromBody] WsStockStatusUpdateDto dto, CancellationToken ct)
        => UpdatePartStockOutStatusAsync("SerStockOutStatusUpdateToFinished01", dto, "Finished", "Đã hoàn tất", ct);

    [HttpPost("ws/ser-stock-out-status-pending")]
    public Task<IActionResult> SerStockOutStatusPending([FromBody] WsStockStatusUpdateDto dto, CancellationToken ct)
        => UpdatePartStockOutStatusAsync("SerStockOutStatusUpdateToPending", dto, "Pending", "Chờ xuất kho", ct);

    private async Task<IActionResult> UpdatePartStockOutStatusAsync(string method, WsStockStatusUpdateDto dto, string status, string statusText, CancellationToken ct)
    {
        PartStockOut? row = null;
        if (dto.StockId is > 0)
            row = await _db.PartStockOuts.FirstOrDefaultAsync(x => x.OrgId == _tenant.OrgId && x.Id == dto.StockId.Value, ct);
        else if (!string.IsNullOrWhiteSpace(dto.StockNo))
            row = await _db.PartStockOuts.FirstOrDefaultAsync(x => x.OrgId == _tenant.OrgId && x.StockOutNo == dto.StockNo.Trim(), ct);

        if (row is null) return ErrorCodeResult("Ser_Inv_StockOut_NotFound");
        row.Status = status;
        row.StatusText = statusText;
        if (status == "Finished") row.PostedAt = DateTime.UtcNow;
        if (!string.IsNullOrWhiteSpace(dto.DriverName)) row.DriverName = dto.DriverName.Trim();
        if (!string.IsNullOrWhiteSpace(dto.TruckNo)) row.TruckNo = dto.TruckNo.Trim();
        if (!string.IsNullOrWhiteSpace(dto.Description)) row.Description = dto.Description.Trim();
        row.LogLUDateTime = DateTime.UtcNow;
        row.LogLUBy = User.Identity?.Name ?? "system";
        await _db.SaveChangesAsync(ct);
        return Ok(new { ok = true, method, item = row });
    }

    [HttpGet("ws/ser-campaign-marketing-get-for-ro")]
    public async Task<IActionResult> SerCampaignMarketingGetForCusUpdRo([FromQuery] string? dealerCode, [FromQuery] string? vin, [FromQuery] string? roNo, CancellationToken ct)
    {
        if (!string.IsNullOrWhiteSpace(roNo) && string.IsNullOrWhiteSpace(vin))
        {
            var ro = await _db.RepairOrders.AsNoTracking().FirstOrDefaultAsync(x => x.OrgId == _tenant.OrgId && x.RONo == roNo.Trim(), ct);
            vin = ro?.Vin;
            dealerCode ??= ro?.DealerCode;
        }

        var now = DateTime.UtcNow;
        var cams = await _db.CampaignMarketings.AsNoTracking()
            .Where(c => c.OrgId == _tenant.OrgId && c.EffDateStart <= now && c.EffDateEnd >= now)
            .OrderByDescending(c => c.CreateDTime)
            .ToListAsync(ct);

        if (!string.IsNullOrWhiteSpace(dealerCode))
        {
            var allowedNos = await _db.CampaignMarketingDealers.AsNoTracking()
                .Where(d => d.OrgId == _tenant.OrgId && d.DealerCode == dealerCode.Trim())
                .Select(d => d.CamNo).ToListAsync(ct);
            if (allowedNos.Count > 0)
                cams = cams.Where(c => c.ConditionDealer != "1" || allowedNos.Contains(c.CamMarketingNo)).ToList();
        }

        return Ok(new { ok = true, method = "Ser_CampaignMarketing_GetForCusUpdRO", vin, dealerCode, count = cams.Count, items = cams });
    }

    [HttpPost("ws/ser-customercare-bth-create")]
    public async Task<IActionResult> SerCustomerCareBthCreate([FromBody] WsCareBthCreateDto dto, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(dto.CusId)) return ErrorCodeResult("Ser_CustomerTableNotFound", "Thiếu CusId");
        var entity = new CustomerCareBirthday
        {
            OrgId = _tenant.OrgId,
            CareBthId = string.IsNullOrWhiteSpace(dto.CareBthId) ? $"BTH{DateTime.UtcNow:yyyyMMddHHmmss}" : dto.CareBthId.Trim(),
            CusId = dto.CusId.Trim(),
            DealerCode = dto.DealerCode?.Trim(),
            CarId = dto.CarId?.Trim(),
            DateBth = dto.DateBth,
            Status = string.IsNullOrWhiteSpace(dto.Status) ? "Pending" : dto.Status.Trim(),
            ContactDate = dto.ContactDate,
            Remark = dto.Remark?.Trim(),
            CreatedDate = DateTime.UtcNow,
            UpdatedAt = DateTime.UtcNow,
            CreatedBy = User.Identity?.Name ?? "system"
        };
        _db.CustomerCareBirthdays.Add(entity);
        await _db.SaveChangesAsync(ct);
        return Ok(new { ok = true, method = "Ser_CustomerCareBth_Create", item = entity });
    }

    [HttpPost("ws/ser-mst-part-extra-delete")]
    public async Task<IActionResult> SerMstPartExtraDelete([FromBody] WsIdOrCodeListDto dto, CancellationToken ct)
    {
        var ids = dto.Ids ?? new List<long>();
        var codes = dto.Codes ?? new List<string>();
        var rows = await _db.PartExtraMsts
            .Where(x => x.OrgId == _tenant.OrgId && (ids.Contains(x.Id) || codes.Contains(x.PartCode)))
            .ToListAsync(ct);
        if (rows.Count == 0) return ErrorCodeResult("Ser_MST_PartExtra_Delete");
        _db.PartExtraMsts.RemoveRange(rows);
        await _db.SaveChangesAsync(ct);
        return Ok(new { ok = true, method = "Ser_MST_PartExtra_Delete", deleted = rows.Count });
    }

    [HttpGet("ws/ser-mst-ro-maintance-setting-get")]
    public async Task<IActionResult> SerMstRoMaintanceSettingGet([FromQuery] long? romsId, [FromQuery] decimal? km, CancellationToken ct)
    {
        var q = _db.RoMaintanceSettings.AsNoTracking().Where(x => x.OrgId == _tenant.OrgId);
        if (romsId is > 0) q = q.Where(x => x.ROMSID == romsId.Value);
        if (km is >= 0) q = q.Where(x => x.Km == km.Value);
        var settings = await q.OrderBy(x => x.Km).ToListAsync(ct);
        var types = await _db.MstMaintainTypes.AsNoTracking().Where(x => x.OrgId == _tenant.OrgId).OrderBy(x => x.MtnTimes).ToListAsync(ct);
        return Ok(new { ok = true, method = "Ser_MST_ROMaintanceSetting_Get", count = settings.Count, items = settings, maintainTypes = types });
    }

    [HttpPost("ws/ser-mst-ro-warranty-renewal-delete")]
    public async Task<IActionResult> SerMstRoWarrantyRenewalDelete([FromBody] WsIdOrCodeListDto dto, CancellationToken ct)
    {
        var ids = dto.Ids ?? new List<long>();
        var codes = dto.Codes ?? new List<string>();
        var cats = await _db.WarrantyRenewalCategoryMsts
            .Where(x => x.OrgId == _tenant.OrgId && (ids.Contains(x.Id) || codes.Contains(x.WrtReneCateCode)))
            .ToListAsync(ct);
        var renewals = await _db.RoWarrantyRenewals
            .Where(x => x.OrgId == _tenant.OrgId && (ids.Contains(x.Id) || codes.Contains(x.VIN)))
            .ToListAsync(ct);
        if (cats.Count == 0 && renewals.Count == 0) return ErrorCodeResult("Ser_MST_ROWarrantyRenewal_NotFound");
        _db.WarrantyRenewalCategoryMsts.RemoveRange(cats);
        _db.RoWarrantyRenewals.RemoveRange(renewals);
        await _db.SaveChangesAsync(ct);
        return Ok(new { ok = true, method = "Ser_MST_ROWarrantyRenewal_Delete", deleted = cats.Count + renewals.Count });
    }

    [HttpPost("ws/ser-mst-ro-work-arising-quota-delete")]
    public async Task<IActionResult> SerMstRoWorkArisingQuotaDelete([FromBody] WsIdOrCodeListDto dto, CancellationToken ct)
    {
        var ids = dto.Ids ?? new List<long>();
        var codes = dto.Codes ?? new List<string>();
        var rows = await _db.RoWorkArisingQuotaMsts
            .Where(x => x.OrgId == _tenant.OrgId && (ids.Contains(x.Id) || codes.Contains(x.ROWArisCode)))
            .ToListAsync(ct);
        if (rows.Count == 0) return ErrorCodeResult("Ser_MST_ROWorkArising_ROWArisCodeNotFound");
        _db.RoWorkArisingQuotaMsts.RemoveRange(rows);
        await _db.SaveChangesAsync(ct);
        return Ok(new { ok = true, method = "Ser_MST_ROWorkArisingQuota_Delete", deleted = rows.Count });
    }

    [HttpPost("ws/ser-mst-part-type-update")]
    public async Task<IActionResult> SerMstPartTypeUpdate([FromBody] WsPartTypeUpdateDto dto, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(dto.TypeName)) return ErrorCodeResult("Ser_Mst_PartType_Update");
        var tst = await _db.TstMstPartTypes.FirstOrDefaultAsync(x =>
            x.OrgId == _tenant.OrgId && ((dto.Id != null && x.Id == dto.Id) || (!string.IsNullOrWhiteSpace(dto.TypeCode) && x.TypeCode == dto.TypeCode.Trim())), ct);
        if (tst is not null)
        {
            tst.TypeName = dto.TypeName.Trim();
            tst.UpdatedAt = DateTime.UtcNow;
            tst.LogLUDateTime = DateTime.UtcNow;
            await _db.SaveChangesAsync(ct);
            return Ok(new { ok = true, method = "Ser_Mst_PartType_Update", item = tst });
        }
        var ser = await _db.SerPartTypes.FirstOrDefaultAsync(x =>
            x.OrgId == _tenant.OrgId && ((dto.Id != null && x.Id == dto.Id) || (!string.IsNullOrWhiteSpace(dto.TypeCode) && x.TypeCode == dto.TypeCode.Trim())), ct);
        if (ser is null) return ErrorCodeResult("Ser_Mst_PartType_Update");
        ser.TypeName = dto.TypeName.Trim();
        ser.UpdatedAt = DateTime.UtcNow;
        await _db.SaveChangesAsync(ct);
        return Ok(new { ok = true, method = "Ser_Mst_PartType_Update", item = ser });
    }

    [HttpPost("ws/ser-mst-service-type-delete")]
    public async Task<IActionResult> SerMstServiceTypeDelete([FromBody] WsIdOrCodeListDto dto, CancellationToken ct)
    {
        var ids = dto.Ids ?? new List<long>();
        var rows = await _db.SerServiceTypes.Where(x => x.OrgId == _tenant.OrgId && ids.Contains(x.Id)).ToListAsync(ct);
        if (rows.Count == 0) return ErrorCodeResult("Ser_Mst_ServiceType_Delete");
        foreach (var r in rows)
        {
            r.FlagActive = "0";
            r.UpdatedAt = DateTime.UtcNow;
        }
        await _db.SaveChangesAsync(ct);
        return Ok(new { ok = true, method = "Ser_Mst_ServiceType_Delete", deactivated = rows.Count });
    }

    [HttpPost("ws/ser-ro-stock-requisition-create")]
    public async Task<IActionResult> SerRoStockRequisitionCreate([FromBody] WsRoStockReqCreateDto dto, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(dto.RoNo)) return ErrorCodeResult("Ser_RO_CheckDB_RONotFound");
        var ro = await _db.RepairOrders.FirstOrDefaultAsync(x => x.OrgId == _tenant.OrgId && x.RONo == dto.RoNo.Trim(), ct);
        if (ro is null) return ErrorCodeResult("Ser_RO_CheckDB_RONotFound");

        var req = new StockReq
        {
            OrgId = _tenant.OrgId,
            ReqNo = $"REQ-{DateTime.UtcNow:yyyyMMddHHmmss}",
            RONo = ro.RONo,
            DealerCode = dto.DealerCode ?? ro.DealerCode,
            Assistant = dto.Assistant ?? ro.Assistant,
            PlateNo = ro.LicensePlate,
            FrameNo = ro.Vin,
            Note = dto.Note?.Trim(),
            Status = "Pending",
            CreatedAt = DateTime.UtcNow
        };
        _db.StockReqs.Add(req);
        await _db.SaveChangesAsync(ct);

        var parts = await _db.RoPartItems.AsNoTracking().Where(p => p.OrgId == _tenant.OrgId && p.RoId == ro.Id).ToListAsync(ct);
        foreach (var p in parts)
        {
            _db.StockReqLines.Add(new StockReqLine
            {
                OrgId = _tenant.OrgId,
                ReqId = req.Id,
                PartCode = p.PartCode,
                PartName = p.PartName,
                Quantity = p.NeedQty,
                Unit = p.Unit
            });
        }
        await _db.SaveChangesAsync(ct);
        return Ok(new { ok = true, method = "Ser_ROStockRequisition_Create", requisition = req, linesCount = parts.Count });
    }

    [HttpPost("ws/ser-ro-stock-requisition-finish")]
    public async Task<IActionResult> SerRoStockRequisitionFinish([FromBody] WsRoStockReqFinishDto dto, CancellationToken ct)
    {
        StockReq? req = null;
        if (dto.ReqId is > 0)
            req = await _db.StockReqs.FirstOrDefaultAsync(x => x.OrgId == _tenant.OrgId && x.Id == dto.ReqId.Value, ct);
        else if (!string.IsNullOrWhiteSpace(dto.ReqNo))
            req = await _db.StockReqs.FirstOrDefaultAsync(x => x.OrgId == _tenant.OrgId && x.ReqNo == dto.ReqNo.Trim(), ct);
        if (req is null) return ErrorCodeResult("Ser_ROStockRequisition_Finish");

        req.Status = "Finished";
        req.IssuedAt = DateTime.UtcNow;
        await _db.SaveChangesAsync(ct);
        return Ok(new { ok = true, method = "Ser_ROStockRequisition_Finish", item = req });
    }

    [HttpGet("ws/ser-ro-warranty-report-htc-rluu-get-wh")]
    public async Task<IActionResult> SerRoWarrantyReportHtcRluuGetWh(
        [FromQuery] string? dealerCode, [FromQuery] string? roNo, [FromQuery] string? status,
        [FromQuery] string? vin, [FromQuery] string? plateNo, CancellationToken ct)
    {
        var q = _db.ServiceWarrantyClaims.AsNoTracking().Where(x => x.OrgId == _tenant.OrgId);
        if (!string.IsNullOrWhiteSpace(dealerCode)) q = q.Where(x => x.DealerCode == dealerCode.Trim());
        if (!string.IsNullOrWhiteSpace(roNo)) q = q.Where(x => x.RONo == roNo.Trim());
        if (!string.IsNullOrWhiteSpace(status)) q = q.Where(x => x.WarrantyStatus == status.Trim());
        if (!string.IsNullOrWhiteSpace(vin)) q = q.Where(x => x.Vin != null && x.Vin.Contains(vin.Trim()));
        if (!string.IsNullOrWhiteSpace(plateNo)) q = q.Where(x => x.PlateNo != null && x.PlateNo.Contains(plateNo.Trim()));

        var items = await q.OrderByDescending(x => x.CreatedAt).Take(200).AsNoTracking().ToListAsync(ct);
        return Ok(new { ok = true, method = "Ser_ROWarrantyReportHTC_RLUU_Get_WH", count = items.Count, items });
    }

    [HttpPost("ws/ser-ro-warranty-report-create-v2")]
    public async Task<IActionResult> SerRoWarrantyReportCreateV2([FromBody] WsWarrantyReportCreateV2Dto dto, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(dto.RoNo)) return ErrorCodeResult("DMSSer_ROWarrantyReport_Approve_Check_InvalidROID");
        var rowNo = string.IsNullOrWhiteSpace(dto.ROWNo) ? $"ROW{DateTime.UtcNow:yyyyMMddHHmmss}" : dto.ROWNo.Trim();
        var claim = new ServiceWarrantyClaim
        {
            OrgId = _tenant.OrgId,
            ROWNo = rowNo,
            RONo = dto.RoNo.Trim(),
            DealerCode = dto.DealerCode?.Trim(),
            Creator = dto.Creator ?? User.Identity?.Name ?? "system",
            Assistant = dto.Assistant?.Trim(),
            CusID = dto.CusID?.Trim(),
            CusName = dto.CusName?.Trim(),
            CusAddress = dto.CusAddress?.Trim(),
            CusTel = dto.CusTel?.Trim(),
            Vin = dto.Vin?.Trim(),
            PlateNo = dto.PlateNo?.Trim(),
            CarID = dto.CarID?.Trim(),
            ROWTID = dto.ROWTID?.Trim(),
            NaturalCode = dto.NaturalCode?.Trim(),
            CauseCode = dto.CauseCode?.Trim(),
            ErrorCodePN = dto.ErrorCodePN?.Trim(),
            ErrorCodeCD = dto.ErrorCodeCD?.Trim(),
            PartIDError = dto.PartIDError?.Trim(),
            CarStatus = dto.CarStatus?.Trim(),
            CusRequest = dto.CusRequest?.Trim(),
            Km = dto.Km?.Trim(),
            Amount = dto.Amount ?? 0m,
            Note = dto.Note?.Trim(),
            WarrantyStatus = "Pending",
            HMCApiStatus = "New",
            CreatedAt = DateTime.UtcNow,
            UpdatedAt = DateTime.UtcNow
        };
        _db.ServiceWarrantyClaims.Add(claim);
        await _db.SaveChangesAsync(ct);

        _db.ServiceWarrantyClaimTransactions.Add(new ServiceWarrantyClaimTransaction
        {
            OrgId = _tenant.OrgId,
            ClaimId = claim.Id,
            Creator = claim.Creator,
            CurrentStatus = "Pending",
            Note = "Tạo mới báo cáo bảo hành V2",
            CreatedDate = DateTime.UtcNow,
            CreatedBy = claim.Creator
        });
        await _db.SaveChangesAsync(ct);

        return Ok(new { ok = true, method = "Ser_ROWarrantyReport_Create_V2", item = claim });
    }

    [HttpPost("ws/ser-ro-planed-delivery-date-his-delete")]
    public async Task<IActionResult> SerRoPlanedDeliveryDateHisDelete([FromBody] WsHisDeleteDto dto, CancellationToken ct)
    {
        RoDeliveryDateHistory? row = null;
        if (dto.AutoId is > 0)
            row = await _db.RoDeliveryDateHistories.FirstOrDefaultAsync(x => x.OrgId == _tenant.OrgId && x.Id == dto.AutoId.Value, ct);
        else if (!string.IsNullOrWhiteSpace(dto.RoNo))
            row = await _db.RoDeliveryDateHistories.OrderByDescending(x => x.CreatedAt).FirstOrDefaultAsync(x => x.OrgId == _tenant.OrgId && x.RoNo == dto.RoNo.Trim(), ct);

        if (row is null) return ErrorCodeResult("Ser_Ro_PlanedDeliveryDate_His_NotFound");
        _db.RoDeliveryDateHistories.Remove(row);
        await _db.SaveChangesAsync(ct);
        return Ok(new { ok = true, method = "Ser_Ro_PlanedDeliveryDate_HisDelete", deletedId = row.Id });
    }

    [HttpGet("ws/sys-session-get")]
    public async Task<IActionResult> SysSessionGet([FromQuery] string? userCode, [FromQuery] string? serviceCode, [FromQuery] string? sessionId, CancellationToken ct)
    {
        var q = _db.SysSessionHists.AsNoTracking().Where(x => x.OrgId == _tenant.OrgId);
        if (!string.IsNullOrWhiteSpace(userCode)) q = q.Where(x => x.UserCode == userCode.Trim());
        if (!string.IsNullOrWhiteSpace(serviceCode)) q = q.Where(x => x.ServiceCode == serviceCode.Trim());
        if (!string.IsNullOrWhiteSpace(sessionId)) q = q.Where(x => x.SessionId == sessionId.Trim());
        var items = await q.OrderByDescending(x => x.LogLUDateTime).Take(200).ToListAsync(ct);
        return Ok(new { ok = true, method = "SysSessionGet", count = items.Count, items });
    }

    [HttpPost("ws/sys-session-remove")]
    public async Task<IActionResult> SysSessionRemove([FromBody] WsSessionRemoveDto dto, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(dto.SessionId)) return ErrorCodeResult("SysSaveUser_TableNotFound", "Thiếu SessionId");
        var rows = await _db.SysSessionHists.Where(x => x.OrgId == _tenant.OrgId && x.SessionId == dto.SessionId.Trim()).ToListAsync(ct);
        _db.SysSessionHists.RemoveRange(rows);
        await _db.SaveChangesAsync(ct);
        return Ok(new { ok = true, method = "SysSessionRemove", removed = rows.Count });
    }

    [HttpGet("ws/tst-mst-exchange-unit-get")]
    public async Task<IActionResult> TstMstExchangeUnitGet([FromQuery] string? tstPartCode, CancellationToken ct)
    {
        var q = _db.TstExchangeUnits.AsNoTracking().Where(x => x.OrgId == _tenant.OrgId);
        if (!string.IsNullOrWhiteSpace(tstPartCode)) q = q.Where(x => x.TSTPartCode.Contains(tstPartCode.Trim()));
        var items = await q.OrderBy(x => x.TSTPartCode).Take(200).ToListAsync(ct);
        return Ok(new { ok = true, method = "TST_Mst_Exchange_Unit_Get", count = items.Count, items });
    }

    [HttpPost("ws/tst-mst-part-htv-update-dealer-name")]
    public async Task<IActionResult> TstMstPartHtvUpdateDealerName([FromBody] WsPartDealerNameBatchDto dto, CancellationToken ct)
    {
        if (dto?.Items is null || dto.Items.Count == 0)
            return ErrorCodeResult("TST_Mst_Part_HTVUpdateForDealerOnlyPartName_SerMSTPartTableNotBlank");

        var updated = 0;
        foreach (var item in dto.Items)
        {
            if (string.IsNullOrWhiteSpace(item.PartCode)) continue;
            var code = item.PartCode.Trim();
            var parts = await _db.ServiceParts.Where(p => p.OrgId == _tenant.OrgId && p.PartCode == code
                && (string.IsNullOrWhiteSpace(item.DealerCode) || p.DealerCode == item.DealerCode.Trim())).ToListAsync(ct);
            foreach (var p in parts)
            {
                if (!string.IsNullOrWhiteSpace(item.PartName)) p.PartName = item.PartName.Trim();
                p.LogLUDateTime = DateTime.UtcNow;
                updated++;
            }
            var tst = await _db.TstParts.FirstOrDefaultAsync(t => t.OrgId == _tenant.OrgId && t.TSTPartCode == code, ct);
            if (tst is not null && !string.IsNullOrWhiteSpace(item.VieName))
            {
                tst.VieName = item.VieName.Trim();
                tst.UpdateDateTime = DateTime.UtcNow;
            }
        }
        await _db.SaveChangesAsync(ct);
        return Ok(new { ok = true, method = "TST_Mst_Part_HTVUpdateForDealerOnlyPartName", updated });
    }

    [HttpGet("ws/support-ser-app-get-wh")]
    [HttpGet("ws/" + "idoc" + "net-support-ser-app-get-wh")]
    public async Task<IActionResult> SupportSerAppGetWh(
        [FromQuery] string? dealerCode, [FromQuery] string? appNo, [FromQuery] string? appStatus,
        [FromQuery] string? plateNo, [FromQuery] string? cusName, CancellationToken ct)
    {
        var q = _db.ServiceAppointments.AsNoTracking().Where(x => x.OrgId == _tenant.OrgId);
        if (!string.IsNullOrWhiteSpace(dealerCode)) q = q.Where(x => x.DealerCode == dealerCode.Trim());
        if (!string.IsNullOrWhiteSpace(appNo)) q = q.Where(x => x.AppNo.Contains(appNo.Trim()));
        if (!string.IsNullOrWhiteSpace(appStatus)) q = q.Where(x => x.AppStatus == appStatus.Trim());
        if (!string.IsNullOrWhiteSpace(plateNo)) q = q.Where(x => x.PlateNo != null && x.PlateNo.Contains(plateNo.Trim()));
        if (!string.IsNullOrWhiteSpace(cusName)) q = q.Where(x => x.CusName != null && x.CusName.Contains(cusName.Trim()));

        var apps = await q.OrderByDescending(x => x.AppFrom).Take(100).AsNoTracking().ToListAsync(ct);
        var appNos = apps.Select(a => a.AppNo).ToList();
        var serItems = await _db.AppointmentServiceItems.AsNoTracking().Where(s => s.OrgId == _tenant.OrgId && appNos.Contains(s.AppNo)).ToListAsync(ct);
        var partItems = await _db.AppointmentPartItems.AsNoTracking().Where(p => p.OrgId == _tenant.OrgId && appNos.Contains(p.AppNo)).ToListAsync(ct);

        return Ok(new { ok = true, method = "Support_Ser_App_GetWH", count = apps.Count, items = apps, serviceItems = serItems, partItems });
    }

    // ==================== 4. 11 HAM TABLET (WS_tablet_KHONG_DAUVET) ====================

    [HttpGet("ws/tab/rpt-ro-exptp-rotp-by-cvdv")]
    public async Task<IActionResult> RptSerRoExpTpByCvdvForTab([FromQuery] string? dealerCode, [FromQuery] string? dateFrom, [FromQuery] string? dateTo, CancellationToken ct)
        => await QueryTabletRoBreakdownAsync("Rpt_Ser_RO_ExpTpAndROTpGroupByCVDVForTab", groupByDealer: false, dealerCode, dateFrom, dateTo, ct);

    [HttpGet("ws/tab/rpt-ro-exptp-rotp-by-dealer")]
    public async Task<IActionResult> RptSerRoExpTpByDealerForTab([FromQuery] string? dealerCode, [FromQuery] string? dateFrom, [FromQuery] string? dateTo, CancellationToken ct)
        => await QueryTabletRoBreakdownAsync("Rpt_Ser_RO_ExpTpAndROTpGroupByDealerForTab", groupByDealer: true, dealerCode, dateFrom, dateTo, ct);

    private async Task<IActionResult> QueryTabletRoBreakdownAsync(string method, bool groupByDealer, string? dealerCode, string? dateFrom, string? dateTo, CancellationToken ct)
    {
        var q = _db.RepairOrders.AsNoTracking().Where(r => r.OrgId == _tenant.OrgId);
        if (!string.IsNullOrWhiteSpace(dealerCode)) q = q.Where(r => r.DealerCode == dealerCode.Trim());
        if (DateTime.TryParse(dateFrom, out var df)) q = q.Where(r => r.CreatedAt >= df);
        if (DateTime.TryParse(dateTo, out var dt)) q = q.Where(r => r.CreatedAt <= dt.Date.AddDays(1).AddTicks(-1));

        var ros = await q.Select(r => new { r.Id, Dealer = r.DealerCode ?? "", Cvdv = r.Assistant ?? r.Creator ?? "CVDV", RoType = r.ROType ?? "R", r.Status }).ToListAsync(ct);
        var roIds = ros.Select(r => r.Id).ToList();
        var sers = await _db.RoServiceItems.AsNoTracking().Where(s => s.OrgId == _tenant.OrgId && roIds.Contains(s.RoId))
            .Select(s => new { s.RoId, ExpType = s.ExpenseType ?? "Khách", s.Amount }).ToListAsync(ct);
        var expLookup = sers.GroupBy(s => s.RoId).ToDictionary(g => g.Key, g => g.First().ExpType);

        var items = ros
            .GroupBy(r => new { Key = groupByDealer ? r.Dealer : r.Cvdv, r.RoType, ExpType = expLookup.GetValueOrDefault(r.Id, "Khách") })
            .Select(g => new { groupKey = g.Key.Key, roType = g.Key.RoType, expenseType = g.Key.ExpType, roCount = g.Count() })
            .OrderByDescending(x => x.roCount)
            .ToList();

        return Ok(new { ok = true, method, count = items.Count, items });
    }

    [HttpGet("ws/tab/rpt-ro-revenue-by-report-type")]
    public async Task<IActionResult> RptSerRoRevenueByReportTypeForTab([FromQuery] string? dealerCode, [FromQuery] string? reportType, [FromQuery] string? dateFrom, [FromQuery] string? dateTo, CancellationToken ct)
        => await QueryTabletRevenueAsync("Rpt_Ser_RO_RevenueByReportTypeForTab", "ROType", dealerCode, reportType, dateFrom, dateTo, ct);

    [HttpGet("ws/tab/rpt-ro-revenue-by-cvdv")]
    public async Task<IActionResult> RptSerRoRevenueGroupByCvdvForTab([FromQuery] string? dealerCode, [FromQuery] string? dateFrom, [FromQuery] string? dateTo, CancellationToken ct)
        => await QueryTabletRevenueAsync("Rpt_Ser_RO_RevenueGroupByCVDVForTab", "CVDV", dealerCode, null, dateFrom, dateTo, ct);

    [HttpGet("ws/tab/rpt-ro-revenue-by-dealer")]
    public async Task<IActionResult> RptSerRoRevenueGroupByDealerForTab([FromQuery] string? dealerCode, [FromQuery] string? dateFrom, [FromQuery] string? dateTo, CancellationToken ct)
        => await QueryTabletRevenueAsync("Rpt_Ser_RO_RevenueGroupByDealerForTab", "Dealer", dealerCode, null, dateFrom, dateTo, ct);

    private async Task<IActionResult> QueryTabletRevenueAsync(string method, string groupMode, string? dealerCode, string? roType, string? dateFrom, string? dateTo, CancellationToken ct)
    {
        var q = _db.RepairOrders.AsNoTracking().Where(r => r.OrgId == _tenant.OrgId);
        if (!string.IsNullOrWhiteSpace(dealerCode)) q = q.Where(r => r.DealerCode == dealerCode.Trim());
        if (!string.IsNullOrWhiteSpace(roType)) q = q.Where(r => r.ROType == roType.Trim());
        if (DateTime.TryParse(dateFrom, out var df)) q = q.Where(r => r.CreatedAt >= df);
        if (DateTime.TryParse(dateTo, out var dt)) q = q.Where(r => r.CreatedAt <= dt.Date.AddDays(1).AddTicks(-1));

        var ros = await q.Select(r => new { r.Id, Dealer = r.DealerCode ?? "", Cvdv = r.Assistant ?? r.Creator ?? "CVDV", RoType = r.ROType ?? "R" }).ToListAsync(ct);
        var roIds = ros.Select(r => r.Id).ToList();
        var laborMap = (await _db.RoServiceItems.AsNoTracking().Where(s => s.OrgId == _tenant.OrgId && roIds.Contains(s.RoId))
            .Select(s => new { s.RoId, s.Amount }).ToListAsync(ct))
            .GroupBy(x => x.RoId).ToDictionary(g => g.Key, g => g.Sum(x => x.Amount));
        var partMap = (await _db.RoPartItems.AsNoTracking().Where(p => p.OrgId == _tenant.OrgId && roIds.Contains(p.RoId))
            .Select(p => new { p.RoId, p.Amount }).ToListAsync(ct))
            .GroupBy(x => x.RoId).ToDictionary(g => g.Key, g => g.Sum(x => x.Amount));

        var items = ros
            .GroupBy(r => groupMode switch { "CVDV" => r.Cvdv, "Dealer" => r.Dealer, _ => r.RoType })
            .Select(g =>
            {
                var labor = g.Sum(x => laborMap.GetValueOrDefault(x.Id));
                var part = g.Sum(x => partMap.GetValueOrDefault(x.Id));
                return new { groupKey = g.Key, roCount = g.Count(), laborRevenue = labor, partRevenue = part, totalRevenue = labor + part };
            })
            .OrderByDescending(x => x.totalRevenue)
            .ToList();

        return Ok(new { ok = true, method, count = items.Count, items });
    }

    [HttpGet("ws/tab/rpt-ro-revenue-part-shell")]
    public async Task<IActionResult> RptSerRoRevenuePartShellForTab([FromQuery] string? dealerCode, CancellationToken ct)
    {
        var q = _db.RepairOrders.AsNoTracking().Where(r => r.OrgId == _tenant.OrgId);
        if (!string.IsNullOrWhiteSpace(dealerCode)) q = q.Where(r => r.DealerCode == dealerCode.Trim());
        var roIds = await q.Select(r => r.Id).ToListAsync(ct);

        var parts = await _db.RoPartItems.AsNoTracking()
            .Where(p => p.OrgId == _tenant.OrgId && roIds.Contains(p.RoId))
            .ToListAsync(ct);

        var shellItems = parts
            .Where(p => (p.PartName ?? "").Contains("Shell", StringComparison.OrdinalIgnoreCase)
                     || (p.PartName ?? "").Contains("Dầu", StringComparison.OrdinalIgnoreCase)
                     || p.PartCode.StartsWith("SH", StringComparison.OrdinalIgnoreCase))
            .GroupBy(p => new { p.PartCode, PartName = p.PartName ?? "" })
            .Select(g => new { g.Key.PartCode, g.Key.PartName, qty = g.Sum(x => x.NeedQty), revenue = g.Sum(x => x.Amount) })
            .OrderByDescending(x => x.revenue)
            .ToList();

        return Ok(new { ok = true, method = "Rpt_Ser_RO_RevenuePartShellForTab", totalPartLines = parts.Count, count = shellItems.Count, items = shellItems });
    }

    [HttpGet("ws/tab/ser-mst-file-path-video-get")]
    public async Task<IActionResult> SerMstFilePathVideoGetForTab([FromQuery] string? code, [FromQuery] string? flagActive, CancellationToken ct)
    {
        var q = _db.FilePathVideos.AsNoTracking().Where(x => x.OrgId == _tenant.OrgId);
        if (!string.IsNullOrWhiteSpace(code)) q = q.Where(x => x.FilePathVideoCode.Contains(code.Trim()));
        if (!string.IsNullOrWhiteSpace(flagActive)) q = q.Where(x => x.FlagActive == flagActive.Trim());
        var items = await q.OrderBy(x => x.IdxView).ThenBy(x => x.FilePathVideoCode).ToListAsync(ct);
        if (items.Count == 0)
        {
            var fallback = await _db.SerFilePathVideos.AsNoTracking().Where(x => x.OrgId == _tenant.OrgId).OrderBy(x => x.FilePathVideoCode).ToListAsync(ct);
            return Ok(new { ok = true, method = "Ser_Mst_FilePathVideo_GetForTab", count = fallback.Count, items = fallback });
        }
        return Ok(new { ok = true, method = "Ser_Mst_FilePathVideo_GetForTab", count = items.Count, items });
    }

    [HttpGet("ws/tab/ser-mst-model-aud-image-get")]
    public async Task<IActionResult> SerMstModelAudImageGetForTab([FromQuery] string? modelCode, [FromQuery] string? audType, CancellationToken ct)
    {
        var q = _db.ModelAudImages.AsNoTracking().Where(x => x.OrgId == _tenant.OrgId);
        if (!string.IsNullOrWhiteSpace(modelCode)) q = q.Where(x => x.ModelCode.Contains(modelCode.Trim()));
        if (!string.IsNullOrWhiteSpace(audType)) q = q.Where(x => x.ReceptionFAudType == audType.Trim());
        var items = await q.OrderBy(x => x.ModelCode).ToListAsync(ct);
        if (items.Count == 0)
        {
            var fallback = await _db.SerModelAudImages.AsNoTracking().Where(x => x.OrgId == _tenant.OrgId).OrderBy(x => x.ModelCode).ToListAsync(ct);
            return Ok(new { ok = true, method = "Ser_Mst_ModelAudImage_GetForTab", count = fallback.Count, items = fallback });
        }
        return Ok(new { ok = true, method = "Ser_Mst_ModelAudImage_GetForTab", count = items.Count, items });
    }

    [HttpGet("ws/tab/ser-mst-reception-error-get")]
    public async Task<IActionResult> SerMstReceptionErrorGetForTab([FromQuery] string? code, [FromQuery] string? flagActive, CancellationToken ct)
    {
        var q = _db.ReceptionErrors.AsNoTracking().Where(x => x.OrgId == _tenant.OrgId);
        if (!string.IsNullOrWhiteSpace(code)) q = q.Where(x => x.ReceptionErrorCode.Contains(code.Trim()));
        if (!string.IsNullOrWhiteSpace(flagActive)) q = q.Where(x => x.FlagActive == flagActive.Trim());
        var items = await q.OrderBy(x => x.ReceptionErrorCode).ToListAsync(ct);
        if (items.Count == 0)
        {
            var fallback = await _db.SerReceptionErrors.AsNoTracking().Where(x => x.OrgId == _tenant.OrgId).OrderBy(x => x.ReceptionErrorCode).ToListAsync(ct);
            return Ok(new { ok = true, method = "Ser_Mst_ReceptionError_GetForTab", count = fallback.Count, items = fallback });
        }
        return Ok(new { ok = true, method = "Ser_Mst_ReceptionError_GetForTab", count = items.Count, items });
    }

    [HttpPost("ws/tab/ser-ro-update-flag-pause")]
    public async Task<IActionResult> SerRoUpdateFlagPauseForTab([FromBody] WsRoFlagPauseDto dto, CancellationToken ct)
    {
        var ro = await FindRoAsync(dto.RoId, dto.RoNo, ct);
        if (ro is null) return ErrorCodeResult("Ser_RO_CheckDB_RONotFound");
        ro.FlagPause = string.IsNullOrWhiteSpace(dto.FlagPause) ? "1" : dto.FlagPause.Trim();
        ro.LogLUDateTime = DateTime.UtcNow;
        await _db.SaveChangesAsync(ct);
        return Ok(new { ok = true, method = "Ser_RO_UpdateFlagPause_ForTab", ro.Id, ro.RONo, ro.FlagPause });
    }

    [HttpPost("ws/tab/ser-ro-update-status")]
    public async Task<IActionResult> SerRoUpdateStatusForTab([FromBody] WsRoStatusDto dto, CancellationToken ct)
    {
        var ro = await FindRoAsync(dto.RoId, dto.RoNo, ct);
        if (ro is null) return ErrorCodeResult("Ser_RO_CheckDB_RONotFound");
        if (string.IsNullOrWhiteSpace(dto.Status)) return ErrorCodeResult("Ser_RO_CheckDB_StatusNotMatch");
        ro.Status = dto.Status.Trim();
        ro.LogLUDateTime = DateTime.UtcNow;
        await _db.SaveChangesAsync(ct);
        return Ok(new { ok = true, method = "Ser_RO_UpdateStatus_ForTab", ro.Id, ro.RONo, ro.Status });
    }

    private Task<RepairOrder?> FindRoAsync(long? roId, string? roNo, CancellationToken ct)
    {
        if (roId is > 0)
            return _db.RepairOrders.FirstOrDefaultAsync(x => x.OrgId == _tenant.OrgId && x.Id == roId.Value, ct);
        if (!string.IsNullOrWhiteSpace(roNo))
            return _db.RepairOrders.FirstOrDefaultAsync(x => x.OrgId == _tenant.OrgId && x.RONo == roNo.Trim(), ct);
        return Task.FromResult<RepairOrder?>(null);
    }
}

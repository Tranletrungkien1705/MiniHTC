namespace MiniHTC.Services;

/// <summary>DTO lưu/sửa/xoá đơn đặt hàng NCC (Ser_Order_Part_Save / Ser_Order_Part_SaveTST).</summary>
public sealed record ModOrderPartSaveDto(
    string? OrderPartNo,
    string? DealerCode,
    string? SupplierID,
    string? SupplierCode,
    string? PartGroupID,
    string? DeliveryFormCode,
    string? DeliveryLocationCode,
    DateTime? EstimatedDeliverDate,
    string? VIN,
    string? Remark,
    string? OrderPartType,
    string? WarehouseCode,
    string? FlagIsDelete,
    List<ModOrderPartLineSaveDto>? Lines
);

public sealed record ModOrderPartLineSaveDto(
    string? PartID,
    string PartCode,
    string? PartName,
    string? Unit,
    decimal? MinQuantity,
    decimal QtyOrd,
    decimal? QtyAppr,
    decimal? Price,
    decimal? UPBeforeDc,
    decimal? DiscountRate,
    decimal? VAT,
    string? Remark
);

/// <summary>
/// DTO duyệt đơn đặt hàng NCC (FrmSer_Order_Part_Detail.btnApprove_Click → Ser_Order_Part_Appr).
/// Nguồn gửi 5 trường header + toàn bộ bảng Ser_Order_PartDtl.
/// </summary>
public sealed record ModOrderPartApproveDto(
    string? DealerCode,
    DateTime? EstimatedDeliverDate,
    DateTime? RequestSuppierDate,
    DateTime? ResponseSuppierDate,
    string? OrderSuppierNo,
    string? Remark,
    string? SyncStatus,
    string? SyncDescription,
    List<ModOrderPartApproveLineDto>? Lines
);

public sealed record ModOrderPartApproveLineDto(
    string? PartID,
    string? PartCode,
    decimal? QtyOrd,
    decimal? QtyAppr,
    decimal? Price,
    decimal? UPBeforeDc,
    decimal? DiscountRate,
    decimal? VAT,
    string? Remark
);

// =========================================================================
// WAVE 3 DTOs: 10 màn FrmSer* nghiệp vụ dịch vụ & TST
// =========================================================================

/// <summary>DTO lưu danh sách KTV phân công theo RO & loại công việc (FrmSer_AssignmentWorkEngineerList).</summary>
public sealed record ModAssignEngineerSaveDto(
    long? RoId,
    string? RONo,
    string? WorkType,
    List<string>? EngineerNos
);

/// <summary>DTO cập nhật trạng thái lệnh sửa chữa từ màn Theo dõi trạng thái (FrmServiceStatus).</summary>
public sealed record ModServiceStatusUpdateDto(
    string Status,
    string? Reason,
    decimal? TotalActHours,
    string? IsCusPaymentAll
);

/// <summary>DTO lưu/cập nhật công việc dịch vụ & hệ số khách hàng (FrmServices + FrmServiceSearch).</summary>
public sealed record ModServiceItemSaveDto(
    long? Id,
    string? DealerCode,
    string? SerCode,
    string? SerName,
    string? SerTypeID,
    decimal? StdManHour,
    decimal? Cost,
    decimal? Price,
    decimal? VAT,
    string? Model,
    string? Note,
    string? IsActive,
    List<ModServiceFactorItemDto>? Factors
);

public sealed record ModServiceFactorItemDto(
    string CusTypeID,
    decimal Factor
);

/// <summary>DTO tạo/sửa loại hình dịch vụ (FrmServiceTypeSearch + FrmServiceTypeModify).</summary>
public sealed record ModServiceTypeSaveDto(
    string? DealerCode,
    string? TypeName,
    string? FlagActive
);

/// <summary>DTO lưu/cập nhật/xoá phiếu thanh toán NCC (FrmSer_SupplierPaymentMng).</summary>
public sealed record ModSupplierPaymentSaveDto(
    string? SupplierPaymentNo,
    string? DealerCode,
    string? SupplierID,
    string? SupplierCode,
    string? OrderPartNo,
    string? TSTRequestNo,
    string? PaymentType,
    string? Address,
    string? Description,
    DateTime? PaymentDate,
    string? FlagIsDelete,
    List<ModSupplierPaymentLineSaveDto>? Lines
);

public sealed record ModSupplierPaymentLineSaveDto(
    string? PartID,
    string PartCode,
    string? PartName,
    string? Unit,
    string? StockInID,
    string? StockInNo,
    decimal? QtyInventory,
    decimal? InStockQuantity,
    string? LocationID,
    string? LocationCode,
    string? LocationName,
    decimal QtyPay,
    decimal Price,
    decimal Vat
);

/// <summary>DTO chọn phụ tùng từ phiếu nhập kho để đưa vào thanh toán NCC (Ser_Mst_Part_GetForSupplierPaymentSave).</summary>
public sealed record ModSupplierPaymentPartSearchForSaveDto(
    string? DealerCode,
    List<ModSupplierPaymentPartKeyDto>? Items
);

public sealed record ModSupplierPaymentPartKeyDto(
    string StockInNo,
    string PartCode
);

/// <summary>
/// DTO tạo phiếu nhập kho từ các dòng đã tick trên màn Chi tiết đơn đặt hàng NCC
/// (FrmSer_Order_Part_Detail.btnTaoPNKho_Click → FrmStockInCreate với loaiNhapKho = "4").
/// </summary>
public sealed record ModOrderPartCreateStockInDto(
    string? WarehouseCode,
    string? Description,
    List<ModOrderPartStockInLineDto>? Lines
);

public sealed record ModOrderPartStockInLineDto(
    string? PartID,
    string PartCode,
    decimal? Quantity,
    string? Remark
);

/// <summary>DTO tạo phiếu tiếp nhận xe HTC (Ser_ReceptionF_ReceptionX_New20210727).</summary>
public sealed record ModReceptionCreateDto(
    string? ReceptionFNo,
    string? DealerCode,
    string? CusID,
    string? CarID,
    string? PlateNo,
    string? ModelName,
    string? CusName,
    string? CusAddress,
    string? CusPhoneNo,
    string? Km,
    string? FuelLevel,
    string? LevelOfInspection,
    string? AppStatus,
    string? BackRepairStatus,
    string? WarrantlyStatus,
    string? InsuaranceStatus,
    string? CusRequest,
    string? BodyPaintFilePath,
    string? Remark,
    string? RemarkErrOrther,
    string? AppNo,
    string? CardNo,
    string? MemberNo,
    string? CardType,
    List<ModReceptionAuditLineDto>? Ser_ReceptionFDtl,
    List<ModReceptionAttachDto>? Ser_ReceptionFAttachFile
);

public sealed record ModReceptionDeliverDto(
    string? BodyPaintFilePath,
    string? Remark,
    List<ModReceptionAuditLineDto>? Ser_ReceptionFDtl,
    List<ModReceptionAttachDto>? Ser_ReceptionFAttachFile
);

public sealed record ModReceptionAuditLineDto(
    string? ReceptionFAudCode,
    string? ReceptionFAudType,
    string? ReceptionAudStatus,
    string? DeliveryAudStatus,
    string? Remark
);

public sealed record ModReceptionAttachDto(
    string? FileIndex,
    string? ReceptionFileType,
    string? ReceptionFilePath,
    string? ReceptionFileName,
    string? Remark
);

// =========================================================================
// WAVE 2 DTOs: FrmSer_OrderComplain_Detail + FrmWarrantyReportHTCSearch
//              + FrmWarrantyReportHTCView_CKD + FrmWarrantyReportHTCView_HTMV
// =========================================================================

/// <summary>
/// DTO lưu/cập nhật/xóa khiếu nại đơn hàng NCC (FrmSer_OrderComplain_Detail.cs → Ser_OrderComplain_SaveX).
/// Giữ đủ 17 trường header nguồn + danh sách ảnh đính kèm Ser_OrderComplainAttachFile + FlagIsDelete.
/// </summary>
public sealed record ModOrderComplainSaveDto(
    string? OrderComplainNo,
    string? DealerCode,
    string? OrderComplainType,
    string? PartCode,
    string? VieName,
    decimal? Quantity,
    string? VINCode,
    string? Description,
    string? RequestOrderNo,
    string? OrderNo,
    DateTime? DeliveryDateTime,
    string? DeliveryBy,
    string? TransportUnit,
    string? DeliveryLocation,
    string? ReceiveBy,
    DateTime? AssembleDateTime,
    string? AssembleBy,
    DateTime? CreateDTime,
    string? FlagIsDelete,
    List<ModOrderComplainAttachDto>? Attachments
);

public sealed record ModOrderComplainAttachDto(
    string? OrderComplainImageType,
    string? ImageName,
    string? ImagePath,
    string? FileNote
);

/// <summary>
/// DTO duyệt tự động hàng loạt báo cáo bảo hành HTC
/// (FrmWarrantyReportHTCSearch.btnApprovedAuto_Click → Ser_ROWarrantyReport_HTCApproved_ForAuto).
/// </summary>
public sealed record ModWarrantyApproveAutoDto(
    List<long>? RowIds,
    string? Note
);

/// <summary>
/// DTO chuyển trạng thái duyệt / xác nhận / từ chối / hoàn trả báo cáo bảo hành HTC.
/// Action hợp lệ: CONF (Chờ duyệt), ACCE (Chấp thuận), REJ (Không chấp thuận), REVERT (HTC Hoàn trả).
/// </summary>
public sealed record ModWarrantyDecisionDto(
    string Action,
    string? Note,
    List<long>? ApprovedServiceItemIds,
    List<long>? ApprovedPartItemIds
);

/// <summary>DTO tạo nhanh báo cáo bảo hành dịch vụ kèm dòng công & dòng phụ tùng.</summary>
public sealed record ModWarrantyCreateDto(
    string? ROWNo,
    string? DealerCode,
    string? RONo,
    string? Vin,
    string? PlateNo,
    string? CusName,
    string? CusAddress,
    string? CusTel,
    string? Km,
    string? ROWTypeCode,
    string? ROWTypeDtlCode,
    string? ROWTID,
    string? CusRequest,
    string? CarStatus,
    string? NaturalCode,
    string? CauseCode,
    string? WarrantyStatus,
    DateTime? StartDate,
    DateTime? FinishedDate,
    DateTime? WarrantyRegistrationDate,
    string? Note,
    List<ModWarrantyServiceItemDto>? ServiceItems,
    List<ModWarrantyPartItemDto>? PartItems
);

public sealed record ModWarrantyServiceItemDto(
    string? SerID,
    string? SerCode,
    string? SerName,
    decimal? StdManHour,
    decimal? ActManHour,
    decimal? Factor,
    decimal? Price,
    decimal? VAT,
    string? ROWSerType,
    long? BulletinID,
    string? Note,
    string? WarrantyStatus
);

public sealed record ModWarrantyPartItemDto(
    string? PartID,
    string PartCode,
    string? PartName,
    string? RowPartType,
    string? PartOrderType,
    string? PartOrderNo,
    decimal? Quantity,
    decimal? Factor,
    decimal? Price,
    decimal? Vat,
    string? FlagMainPart,
    string? Note,
    string? WarrantyStatus
);

// =========================================================================
// WAVE 4 DTOs: 10 màn FrmSer* (OrderComplainMng, CampaignMarketing*4,
//              InventoryAccStockIn/Out01, FilePathVideoSearch, ModelAudImageSearch,
//              ServiceReportListReport)
// =========================================================================

/// <summary>DTO cập nhật kết quả xử lý NCC cho khiếu nại đơn hàng (Ser_OrderComplain_UpdTST).</summary>
public sealed record ModOrderComplainUpdTstDto(
    string? TSTOrderComplainNo,
    string? TSTOrderComplainStatus,
    string? TSTEmployeeCode,
    string? Resolution
);

/// <summary>DTO lưu/cập nhật chiến dịch marketing dịch vụ (Ser_CampaignMarketing_Create / _Update).</summary>
public sealed record ModCampaignMarketingSaveDto(
    string CamMarketingNo,
    string? CamMarketingName,
    string? CamMarketingDesc,
    DateTime? EffDateStart,
    DateTime? EffDateEnd,
    DateTime? WarrantyDateStart,
    DateTime? WarrantyDateEnd,
    string? ConditionVIN,
    string? ConditionPlateNo,
    string? ConditionDealer,
    string? ConditionFullVIN,
    string? Remark,
    List<string>? FullVins,
    List<ModCampaignMarketingPartItemDto>? Parts,
    bool? IsUpdate = null
);

public sealed record ModCampaignMarketingPartItemDto(
    string PartCode,
    decimal PercentDiscount
);

public sealed record ModCampaignMarketingApproveDto(
    string? Remark,
    string? ApprBy
);

/// <summary>DTO tạo/cập nhật video tư vấn dịch vụ (Ser_Mst_FilePathVideo_Add / _Update).</summary>
public sealed record ModFilePathVideoSaveDto(
    string? FilePathVideoCode,
    string? FilePathVideoName,
    string? FilePathVideo,
    string? FilePathAvatar,
    int? IdxView,
    string? Remark,
    string? FlagActive
);

/// <summary>DTO tạo/cập nhật ảnh mẫu trên phiếu tiếp nhận - giao xe (Ser_Mst_ModelAudImage_Add / _Update).</summary>
public sealed record ModModelAudImageSaveDto(
    string? ModelCode,
    string? ReceptionFAudType,
    string? FilePath,
    string? Remark,
    string? FlagActive
);

// =========================================================================
// WAVE 5 DTOs: 10 màn Service (Technical_LibraryDetail, StatusService,
//              StatusServiceAdmin, ROSearchInfo, StockOutOrder_SerROSearch,
//              Support_Ser_App, PartSearchInfo_HTC, Rpt_InventoryMin,
//              Report_KPI, Report_KPI_RealHTC)
// =========================================================================

/// <summary>DTO lưu cấu hình tham số màn hình trạng thái dịch vụ Admin (FrmStatusServiceAdmin → Mst_Param).</summary>
public sealed record ModStatusServiceParamsDto(
    string? DealerCode,
    string? FlagDangSua,
    string? FlagChoGiaoXe,
    string? FlagTamDung,
    string? RefreshIntervalSec,
    string? AdsBannerUrl
);

/// <summary>DTO cập nhật trạng thái hàng loạt lịch hẹn từ màn hỗ trợ lịch hẹn (FrmSupport_Ser_App).</summary>
public sealed record ModSupportAppBulkStatusDto(
    List<long>? AppIds,
    string AppStatus,
    string? Note
);

/// <summary>DTO lưu/cập nhật báo cáo KPI dịch vụ theo tháng (FrmReport_KPI & FrmReport_KPI_RealHTC → Rpt_KPI).</summary>
public sealed record ModRptKpiSaveDto(
    long? Id,
    string? AutoID,
    string? DealerCode,
    string? RptYear,
    string? RptMonth,
    string? RptBy,
    string? Status,
    DateTime? CreatedDate,
    decimal? AdvisoryNumber,
    decimal? EnginerNumber,
    decimal? EnginerBP,
    decimal? StaffOrther,
    decimal? CavityRONumber,
    decimal? CavityBPNumber,
    decimal? CavityParkingNumber,
    decimal? CountPaymentGJ,
    decimal? CountWarrantyGJ,
    decimal? CountLocalGJ,
    decimal? CountRepairedGJ,
    decimal? CountOtherGJ,
    decimal? CountPaymentBP,
    decimal? CountWarrantyBP,
    decimal? CountLocalBP,
    decimal? CountRepairedBP,
    decimal? CountOrtherBP,
    decimal? CountInsurancePaymentBP,
    decimal? AmountGJPayment,
    decimal? AmountGJWarranty,
    decimal? AmountGJLocal,
    decimal? AmountBPPayment,
    decimal? AmountBPWarranty,
    decimal? AmountBPLocal,
    decimal? AmountBPPaymentInsurance,
    decimal? AmountPartRO,
    decimal? AmountPartSO,
    decimal? AmountOill,
    decimal? AmountServiceGJ,
    decimal? AmountServiceBP,
    decimal? HourGJ,
    decimal? HourBP
);

// =========================================================================
// WAVE 6 DTOs: 12 màn Service (ParamInventory, GroupRepairSearch,
//              ListDealerUpdate + 9 màn tra cứu/báo cáo/biểu đồ)
// =========================================================================

/// <summary>DTO lưu tham số phương pháp tính giá vốn kho phụ tùng (FrmParamInventory → Mst_Param).</summary>
public sealed record ModParamInventorySaveDto(
    string? DealerCode,
    string MethodCostCapital,
    string? DateMCC
);

/// <summary>DTO tạo/cập nhật tổ kỹ thuật (FrmGroupRepairSearch / FrmGroupRepairCreate → Ser_GroupRepair).</summary>
public sealed record ModGroupRepairSaveDto(
    long? Id,
    string? GroupRNo,
    string? GroupRName,
    string? DealerCode,
    string? Note,
    string? IsActive
);

/// <summary>DTO cập nhật danh sách đại lý áp dụng chiến dịch Marketing (FrmListDealerUpdate → Ser_CampaignMarketingDealer).</summary>
public sealed record ModCampaignListDealerUpdateDto(
    string? CamMarketingNo,
    List<string>? DealerCodes
);

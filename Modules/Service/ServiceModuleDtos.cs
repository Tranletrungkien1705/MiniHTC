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

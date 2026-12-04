namespace MiniHTC.Services;

/// <summary>
/// DTO cho Module Reports — port 1:1 3 màn hình lõi:
/// 1) FrmRptDMS40_GuaranteeBank.cs (2010.HTC — Pmt_Guarantee / Rpt_CarGuarantee_GPS_New20190326)
/// 2) FrmWarrantyReport.cs (2021.1.TCMotor — Ser_ROWarrantyReport / Create_V2, Update_V2, ItemStatus_Update_V2, Approve_Check, Delete)
/// 3) FrmWarrantyReportHTCApproved.cs (2021.1.TCMotor — Ser_ROWarrantyReport / HTCConfirm, HTCApproved_New20230112, HTCReject, UpdateStatus)
/// </summary>
public sealed record WarrantyReportServiceLineDto(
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
    string? ExpenseType,
    string? WarrantyStatus,
    string? FlagAdd,
    string? Note
);

public sealed record WarrantyReportPartLineDto(
    string? PartID,
    string? PartCode,
    string? VieName,
    string? Unit,
    decimal? Need,
    decimal? Quantity,
    decimal? Factor,
    decimal? Price,
    decimal? VAT,
    string? ROWPartType,
    string? PartOrderType,
    string? PartOrderNo,
    string? FlagMainPart,
    string? FlagInTST,
    string? FlagAdd,
    string? ExpenseType,
    string? WarrantyStatus,
    string? Note
);

public sealed record WarrantyReportSaveDto(
    long? ROWID,
    string? ROWNo,
    string? ROID,
    string? RONo,
    string? DealerCode,
    string? CusID,
    string? CusName,
    string? CusAddress,
    string? CusTel,
    string? CusMobile,
    string? CarID,
    string? FrameNo,
    string? PlateNo,
    string? ModelID,
    string? BatteryNo,
    string? SerialNo,
    DateTime? WarrantyRegistrationDate,
    DateTime? WarrantyExpiresDate,
    DateTime? CusConfirmedWarrantyDate,
    decimal? WarrantyKM,
    DateTime? CheckInDate,
    DateTime? StartDate,
    DateTime? FinishedDate,
    string? Km,
    string? CusRequest,
    string? CarStatus,
    string? NaturalCode,
    string? CauseCode,
    string? ROWTID,
    string? ROWTypeCode,
    string? ROWTypeDtlCode,
    string? ErrorCodePN,
    string? ErrorCodeCD,
    string? PartIDError,
    string? PartCodeError,
    string? FlagReadySend,
    string? Assistant,
    string? Note,
    string? UserPhone,
    List<WarrantyReportServiceLineDto>? ServiceItems,
    List<WarrantyReportPartLineDto>? PartItems
);

public sealed record WarrantyReportSendDto(
    string? DealerCode,
    string? UserPhone,
    string? ROWTypeCode,
    string? ROWTypeDtlCode,
    DateTime? WarrantyRegistrationDate,
    DateTime? StartDate,
    DateTime? FinishedDate,
    string? CusRequest,
    string? CarStatus,
    string? ErrorCodePN,
    string? ErrorCodeCD,
    string? PartIDError,
    string? PartCodeError,
    string? Note,
    bool IsNewCar = false
);

public sealed record WarrantyHtcDecisionDto(
    DateTime? ApprovedDate,
    string? Note,
    string? DealerCode
);

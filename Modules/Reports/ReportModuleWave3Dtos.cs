namespace MiniHTC.Services;

/// <summary>
/// DTO cho Module Reports Wave 3 — port 1:1 4 màn hình báo cáo lõi CHUA_CO:
/// 1) FrmRpt_Correct_Repair_Rate.cs (2021.1.TCMotor — BizCarSv.Service.Report.cs:6212, 6415)
/// 2) FrmReportDisplay_KPI.cs (2021.1.TCMotor — BizCarSv.Service.Report.cs:3533, 3870, 4165, 4532)
/// 3) FrmRptEstimateDeliveryPlan.cs (2010.HTC — zTemp.0.21.PlanDelivery.cs:26, 302; 0.21.PlanDelivery.cs:24)
/// 4) FrmRptBaoCaoCanhBaoXeBanLe.cs (2010.HTC — BizHTC.ZTempGPS.cs:6840; Biz.HTC.WH.cs:151901)
/// </summary>
public sealed record DisplayKpiSaveDto(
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
    decimal? CountInsurancePaymentBP,
    decimal? CountLocalBP,
    decimal? CountRepairedBP,
    decimal? CountOrtherBP,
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

public sealed record EstimateDeliveryPlanItemDto(
    string? DealerCode,
    string? ModelCode,
    string? SpecCode,
    string? ColorExtCode,
    DateTime? Date,
    DateTime? ApprovedDate,
    string? SOCode,
    decimal? QtyCanMapVIN,
    decimal? Qty
);

public sealed record EstimateDeliveryPlanCalcDto(
    List<EstimateDeliveryPlanItemDto>? Items
);

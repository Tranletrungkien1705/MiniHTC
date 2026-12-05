namespace MiniHTC.Services;

/// <summary>
/// DTO cho Module Reports Wave 2 — port 1:1 4 màn hình báo cáo lõi CHUA_CO:
/// 1) FrmRptDatHangHTMV5ThangTiepTheoDetail.cs (2010.HTC — Rpt_DuBaoDatHang5THTMV / Detail / DetailForModel)
/// 2) FrmRpt_PlanRetail.cs (2010.HTC — Rpt_PlanRetail / Rpt_PlanRetailDtl / Rpt_PlanRetailModel)
/// 3) FrmRpt_Pivot_PlanRetail.cs (2010.HTC — PivotGrid trên Rpt_PlanRetail + Mst_Area + Mst_Dealer)
/// 4) FrmReportCollectiveDisplay_KPI.cs (2021.1.TCMotor — Rpt_KPI / FormattedRptKPIGet)
/// </summary>
public sealed record Forecast5MDetailLineDto(
    string? ModelCode,
    string? SpecCode,
    decimal? QtySellCusMonth12,
    decimal? QtySellCusMonth6,
    decimal? QtySellCusMonth3,
    decimal? QtySellCusMonth1,
    decimal? QtyChoose,
    decimal? QtyStorageDealer,
    decimal? QtyBODealer,
    decimal? QtyStorageHTV,
    decimal? QtyBOHTMV,
    decimal? TotalStorage,
    decimal? QtyPlanMonthN,
    decimal? QtyPlanMonthN1,
    decimal? QtyPlanMonthN2,
    decimal? QtyPlanMonthN3,
    decimal? QtyPlanMonthN4
);

public sealed record Forecast5MCreateDto(
    string? RptDBDH5TCode,
    string? FlagIsMonth,
    DateTime? CreatedDate,
    List<Forecast5MDetailLineDto>? Items
);

public sealed record Forecast5MUpdateLineDto(
    string? ModelCode,
    string? SpecCode,
    decimal? QtyChoose,
    decimal? QtyPlanMonthN,
    decimal? QtyPlanMonthN1,
    decimal? QtyPlanMonthN2,
    decimal? QtyPlanMonthN3,
    decimal? QtyPlanMonthN4
);

public sealed record Forecast5MUpdateMultiDto(
    string? RptDBDH5TCode,
    List<Forecast5MUpdateLineDto>? Items
);

public sealed record PlanRetailWave2LineDto(
    string? ModelCode,
    string? SpecCode,
    string? ColorCode,
    int? Quantity,
    int? QtyAvailDealer,
    int? QtyCtrSignTarget,
    int? QtyPlan1st,
    int? QtyPlan2nd,
    int? QtyPlan3rd,
    int? QtyPlan4th,
    int? QtyPlan5th,
    int? QtyPlan6th,
    int? QtyNewSignInMonth,
    int? QtyRetailed,
    int? QtyRetailAndCtr
);

public sealed record PlanRetailWave2SaveDto(
    long? Id,
    string? DealerCode,
    string? PlanMonth,
    string? PlanTimes,
    string? PlanTimesPrev,
    string? Remark,
    List<PlanRetailWave2LineDto>? Lines
);

public sealed record PlanRetailWave2ActionDto(
    string? Remark
);

public sealed record CollectiveKpiSaveDto(
    string? DealerCode,
    string? RptYear,
    string? RptMonth,
    string? RptBy,
    string? Status,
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

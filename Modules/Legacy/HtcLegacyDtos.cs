using Microsoft.EntityFrameworkCore;
using MiniHTC.Data;
using MiniHTC.Models;
using MiniHTC.Services;

record AreaDto(string AreaCode, string AreaName, string? AreaRootCode, string? Status, string? AreaBUPattern = null, DateTime? CreatedDate = null, string? CreatedBy = null);
// #232: `FlagActive` CHá»ˆ cĂ³ tĂ¡c dá»¥ng khi Sá»¬A â€” `Mst_DeliveryLocation_Add` Ä‘áº·t cá»©ng Active.
record DeliveryLocationDto(string? DeliveryLocationCode, string? DealerCode, string? DeliveryLocationName, string? FlagActive = null, DateTime? CreatedDate = null, string? CreatedBy = null, DateTime? CreatedAt = null, DateTime? UpdatedAt = null, DateTime? LogLUDateTime = null, string? LogLUBy = null);
record MasterDto(string Code, string Name, string? ParentCode, string? Status);
record ImportDealerRowDto(string? DealerCode, string? DealerName, string? DealerType, string? BUCode, string? BuPattern, string? ProvinceCode,
    string? DealerPhoneNo, string? DealerFaxNo, string? CompanyName, string? CompanyAddress, string? ShowroomAddress, string? TaxCode,
    string? DirectorName, string? DirectorPhoneNo, string? DirectorEmail, string? ContactName, string? FlagDirect, string? FlagActive, string? DealerScale, string? Remark);
record DealerDto(string DealerCode, string DealerName, string? FlagDealerHTC,
    // #349: hai ma dinh danh HCC â€” du lieu MASTER; o nguon chi duoc DOC de dung payload HCC.
    string? OrgHCCID, string? NetworkHCCID,
    string? DealerType, string? BUCode, string? BuPattern, string? ProvinceCode, string? Address, string? Phone, string? Fax, string? Email, string? TaxCode,
    string? FlagDirect, string? FlagActive, string? DealerScale, string? DealerPhoneNo, string? DealerFaxNo, string? CompanyName, string? CompanyAddress, string? ShowroomAddress,
    string? GarageAddress, string? GarageManagerPhoneNo, string? GaragePhoneNo, string? GarageFaxNo, string? DirectorName, string? DirectorPhoneNo, string? DirectorEmail,
    string? SalesManagerName, string? SalesManagerPhoneNo, string? SalesManagerEmail, string? GarageManagerName, string? GarageManagerEmail,
    string? ContactName, string? Signer, string? SignerPosition, string? CtrNoSigner, string? CtrNoSignerPosition, string? Remark, string? HTCStaffInCharge,
    string? DealerAddress01, string? DealerAddress02, string? DealerAddress03, string? DealerAddress04, string? DealerAddress05,
    string? FlagTCG, string? FlagOrdTCG, string? FlagAutoLXX, string? FlagAutoMapVIN, string? FlagAutoSOAppr, string? Status,
    string? FlagDoiTac = null, string? TCKTEmail = null,   // #362
    string? WarrantyStaffInCharge = null,   // #977
    // #1223 Â§12: WsUrlAddr la du lieu MASTER cua dai ly (dia chi web service, dung o
    // /api/warrantyclaims/{id}/action) - truoc day KHONG co duong ghi/doc nao qua API, moi dai ly
    // vinh vien NULL => duyet bao hanh LUON THAT BAI voi loi Ser_ROWarrantyReport_WSUrlAddr_NotFound.
    string? WsUrlAddr = null,
    DateTime? CreatedDate = null, string? CreatedBy = null, DateTime? LogLUDateTime = null, string? LogLUBy = null);   // #Round131 Â§12
record CarPriceDto(string ModelCode, string? SpecCode, string? ColorCode, DateTime? EffectiveDate, string? SoType, decimal Price, decimal? Vat, string? Status, DateTime? CreatedDate = null, string? CreatedBy = null, DateTime? LogLUDateTime = null, string? LogLUBy = null);
record SalesManDto(string? SalesManCode, string SalesManName, string? DealerCode, string? DepartmentCode, string? SalesType, string? Phone, string? Email, string? Status,
    string? Gender, DateTime? DateOfBirth, string? Address, string? ProvinceCode, string? QualificationCode, string? Specialized, string? YearExperience,
    DateTime? StartDate, DateTime? EndDate, string? Position, string? PositionCode, string? CertificateCode, string? SMHyundaiCode, string? IdentityCardNo,
    string? WebsiteLink, string? FacebookLink, string? FanpageLink, string? GroupLink, string? ZaloLink, string? AccountHTA);
// Sá»­a phĂ²ng ban / loáº¡i NVBH theo LĂ” (nguá»“n nháº­n báº£ng `dtInput_SaleMan` nhiá»u dĂ²ng).
record SalesManUpdDeptDto(List<SalesManUpdDeptRowDto>? Rows);
record SalesManUpdDeptRowDto(string? SMCode, string? DepartmentCodeNew, string? SMTypeNew);
record PdiDto(string Vin, string? DealerCode, string? DlrContractNo = null);
record PdiResultDto(string? Inspector, string? Result);
record RetrieveDto(string? RetrieveOrderNo, string Vin, string? DealerCode, string StorageCode, DateTime? ExpectedStartDate, DateTime? ExpectedEndDate, string? FlagEarlyCancel, string? RetrieveRemark, string? CarId = null, DateTime? RetrieveStartDate = null, string? Remark = null);
// #117: sá»­a dĂ²ng thu há»“i (nguá»“n StorageCarRetrieveDetailUpdate).
record RetrieveDetailDto(string? StorageCode, DateTime? ExpectedStartDate, DateTime? ExpectedEndDate, string? DeliveryOrderNo, string? RetrieveRemark);
record CancelReactiveDto(string? CarCancelRemark);
record CancelDto(string Vin, string? CancelTypeCode, string? CarCancelRemark, string? FlagEarlyCancel, string? FlagMapVIN, string? CreatedBy = null, DateTime? LogLUDateTime = null, string? LogLUBy = null);
record ConfigDto(string ConfigKey, string? ConfigValue, string? Description);
record PlanDto(string DealerCode, string ModelCode, string Month, int TargetQty, int? ActualQty);
record BusinessPlanDtlDto(string? ModelCode, decimal Rtl_TotalQtyDeal = 0, decimal BO_TotalQtyBO = 0, decimal Rtl_QtyM = 0, decimal Ord_QtyM = 0, decimal BO_QtyM = 0, decimal Rtl_QtyM1 = 0, decimal Rtl_QtyM2 = 0, decimal Rtl_QtyM3 = 0, decimal Rtl_QtyM4 = 0, decimal Rtl_QtyM5 = 0, decimal Rtl_QtyM6 = 0, decimal Rtl_QtyM7 = 0, decimal Rtl_QtyM8 = 0, decimal Rtl_QtyM9 = 0, decimal Rtl_QtyM10 = 0, decimal Rtl_QtyM11 = 0, decimal Rtl_QtyM12 = 0, decimal Ord_QtyM1 = 0, decimal Ord_QtyM2 = 0, decimal Ord_QtyM3 = 0, decimal Ord_QtyM4 = 0, decimal Ord_QtyM5 = 0, decimal Ord_QtyM6 = 0, decimal Ord_QtyM7 = 0, decimal Ord_QtyM8 = 0, decimal Ord_QtyM9 = 0, decimal Ord_QtyM10 = 0, decimal Ord_QtyM11 = 0, decimal Ord_QtyM12 = 0, decimal BO_QtyM1 = 0, decimal BO_QtyM2 = 0, decimal BO_QtyM3 = 0, decimal BO_QtyM4 = 0, decimal BO_QtyM5 = 0, decimal BO_QtyM6 = 0, decimal BO_QtyM7 = 0, decimal BO_QtyM8 = 0, decimal BO_QtyM9 = 0, decimal BO_QtyM10 = 0, decimal BO_QtyM11 = 0, decimal BO_QtyM12 = 0);
record PlanHeaderDto(string DealerCode, int YearPlan, string? Version, string? HTCStaffInCharge, DateTime? CreatedDate = null, string? CreatedBy = null, string? AreaCodeDealer = null, string? AreaNameDealer = null, string? PlanType = null, string? FlagActive = null, string? MonthPlan = null);
record ImportSalesManDto(string? SMCode, string? SMHyundaiCode, string? IdentityCardNo, string? DealerCode, string? DepartmentCode, string? SMType,
    string? SMName, string? SMGender, string? SMDateOfBirth, string? SMPhoneNo, string? SMEmail, string? SMAddress, string? ProvinceCode,
    string? SMSpecialized, string? QualificationCode, string? SMPostionCode, string? SMStartDate, string? SMStatus,
    string? WebsiteLink, string? FacebookLink, string? FanpageLink, string? GroupLink, string? ZaloLink, string? AccountHTA);
record TestDriveDto(string CustomerName, string? Phone, string ModelCode, string? DealerCode, DateTime ScheduledAt, string? Note = null);
record WClaimDto(string Vin, string? DealerCode, string? ErrorCode, decimal PartsCost, decimal LaborCost);
record PODto(string SupplierCode, string? Note, decimal Total);
// ÄÆ¡n mua xe tá»« hĂ£ng (Ord_PurchaseOrder) â€” nguá»“n khĂ´ng cĂ³ tráº¡ng thĂ¡i, chá»‰ cá» FlagActive.
record PurchaseOrderDto(string? POCode, List<PurchaseOrderLineDto>? Lines, string? OrderMonth = null, string? ProductionMonth = null, string? ExpectedMonth = null, DateTime? CreatedDate = null, DateTime? LogLUDateTime = null, string? LogLUBy = null);
record PurchaseOrderLineDto(string SpecCode, string? ModelCode, string? ColorCode, int Quantity, string? POCode = null, string? ColorName = null, string? ColorNameVN = null, DateTime? LogLUDateTime = null, string? LogLUBy = null);
// #394 Mst_BOM_Add: Ä‘áº§u + dĂ²ng; ModelCode/MaintLevel riĂªng MiniHTC (tuá»³ chá»n).
record BomDto(string? BomCode, string? BOMDesc, string? Remark, List<BomLineDto>? Lines, string? ModelCode = null, string? MaintLevel = null);
record BomUpdateDto(string? BOMDesc, string? Remark, string? FlagActive, List<BomLineDto>? Lines);   // #394 Mst_BOM_Update
record BomLineDto(string? PartCode, string? PartName, string? Unit, decimal QtyMin);   // #394 cá»™t Mst_BOMDtl
record ComplaintDto(string PlateNo, string ClaimNo, DateTime? CreatDate, DateTime? ReceiveDate, string? DealerCode, string? CusRequest, string? ProcessDetail);


/// <summary>
/// YĂªu cáº§u truy váº¥n / liĂªn káº¿t há»™i viĂªn Hyundai theo Ä‘áº¡i lĂ½ (FrmQuery_LoyaltyMember).
/// <paramref name="PhoneNo"/> pháº£i lĂ  chuá»—i CHá»ˆ CHá»¨A CHá»® Sá» â€” form gá»‘c cháº·n táº¡i txtPhone_KeyPress.
/// </summary>
record QueryLoyaltyMemberDto(
    string DealerCode,   // Ä‘áº¡i lĂ½ thá»±c hiá»‡n truy váº¥n
    string MemberNo,     // mĂ£ há»™i viĂªn (báº¯t buá»™c)
    string PhoneNo,      // sá»‘ Ä‘iá»‡n thoáº¡i (báº¯t buá»™c, chá»‰ chá»¯ sá»‘)
    string? CardNo       // sá»‘ tháº» tráº£ vá» tá»« Loyalty (cc_CardNo), náº¿u client Ä‘Ă£ tra Ä‘Æ°á»£c
);

// ----- HĂ£ng báº£o hiá»ƒm (FrmInsuranceCreate/Modify) -----
/// <summary>1 khĂ¡ch hĂ ng thuá»™c hĂ£ng báº£o hiá»ƒm; CusId báº¯t buá»™c vĂ  duy nháº¥t trong hĂ£ng.</summary>
record InsuranceCustomerDto(string CusId, string? CusName, string? Address, string? Mobile, string? Description);

/// <summary>
/// Khai bĂ¡o hĂ£ng báº£o hiá»ƒm. Ba trÆ°á»ng báº¯t buá»™c theo ValidateInput() cá»§a form gá»‘c:
/// <paramref name="InsNo"/>, <paramref name="InsVieName"/>, <paramref name="Address"/>.
/// </summary>
record ServiceInsuranceDto(
    string InsNo,          // mĂ£ hĂ£ng BH (báº¯t buá»™c, khĂ´ng trĂ¹ng TRONG CĂ™NG Ä‘áº¡i lĂ½ â€” #1008)
    string InsVieName,     // tĂªn tiáº¿ng Viá»‡t (báº¯t buá»™c)
    string Address,        // Ä‘á»‹a chá»‰ (báº¯t buá»™c)
    string? InsEngName, string? Email, string? Telephone, string? Fax,
    string? Website, string? Taxcode, string? Description,
    List<InsuranceCustomerDto>? Customers,
    string? DealerCode = null   // #381 TblInsurance.DealerCode
);

// ----- Nháº­p phá»¥ tĂ¹ng ná»£ tá»« Excel (FrmImportSerPartOO) -----
/// <summary>
/// 1 dĂ²ng Excel nháº­p phá»¥ tĂ¹ng ná»£. Äá»ƒ kiá»ƒu string Ä‘Ăºng nhÆ° dá»¯ liá»‡u thĂ´ Ä‘á»c tá»« Excel,
/// vĂ¬ nguá»“n validate chĂ­nh cĂ¡c chuá»—i nĂ y (rá»—ng / parse sá»‘ / parse ngĂ y) rá»“i má»›i Ä‘á»•i kiá»ƒu.
/// â ï¸ Excel gá»‘c cĂ³ HEADER á» DĂ’NG 2 (ExcelImport.Query(file,"A2")) â€” client parse pháº£i theo Ä‘Ăºng váº­y.
/// </summary>
record ImportPartOORowDto(
    string OOPlateNo,      // Biá»ƒn sá»‘ xe (báº¯t buá»™c)
    string PartCode,       // MĂ£ phá»¥ tĂ¹ng (báº¯t buá»™c, pháº£i tá»“n táº¡i trong há»‡ thá»‘ng)
    string SoLuongNo,      // SL ná»£ khĂ¡ch (báº¯t buá»™c, pháº£i lĂ  sá»‘)
    string? SoLuongTra,    // SL Ä‘Ă£ tráº£ (tuá»³ chá»n, náº¿u cĂ³ pháº£i lĂ  sá»‘)
    string? LoaiXe,        // Loáº¡i xe
    string? CVDV,          // Cá»‘ váº¥n dá»‹ch vá»¥
    string? GhiChu,        // Ghi chĂº
    string? NgayDatHang,   // NgĂ y Ä‘áº·t hĂ ng (tuá»³ chá»n, náº¿u cĂ³ pháº£i lĂ  ngĂ y)
    string? NgayVeDuKien,  // NgĂ y vá» dá»± kiáº¿n (tuá»³ chá»n)
    string? NgayHenTra     // NgĂ y háº¹n tráº£ khĂ¡ch (tuá»³ chá»n)
);

/// <summary>YĂªu cáº§u nháº­p hĂ ng loáº¡t phá»¥ tĂ¹ng ná»£; all-or-nothing â€” 1 dĂ²ng sai lĂ  huá»· cáº£ lĂ´.</summary>
record ImportPartOORequest(List<ImportPartOORowDto>? Rows, string? DealerCode);

/// <summary>
/// Ghi nháº­n 1 láº§n Ä‘á»•i thá»i gian GXDK (dá»± kiáº¿n giao xe) cá»§a lá»‡nh sá»­a chá»¯a â€” FrmHistoryGXDK.
/// PlateNo/CusName Ä‘á»ƒ trá»‘ng thĂ¬ láº¥y theo lá»‡nh sá»­a chá»¯a tÆ°Æ¡ng á»©ng.
/// </summary>
record DeliveryDateHistoryDto(
    string RoNo,
    DateTime PlanedDeliveryDate,   // thá»i gian GXDK má»›i
    string? PlateNo,
    string? CusName,
    string? Remark                 // ghi chĂº lĂ½ do Ä‘á»•i (cá»™t REMARK cá»§a lÆ°á»›i gá»‘c)
);

// ----- Voucher Ä‘iá»ƒm há»™i viĂªn (FrmMember_Voucher) -----
/// <summary>1 voucher cá»§a há»™i viĂªn (khá»›p lÆ°á»›i Crd_MemberVoucher cá»§a form gá»‘c).</summary>
record LoyaltyCardDto(string? CardNo, string? MemberNo, string? NetworkID, string? RankPolicyCode,
    string? CardTypeUse, string? CardTypeInit, string? CardTypeUsePrev, string? CardNoPrev,
    string? CardStatus, DateTime? EffDateStart, DateTime? EffDateEnd, DateTime? CardActiveDate,
    decimal PointTotal, decimal PointBlock, decimal PointAvail,
    decimal AmountTotal, decimal AmountBlock, decimal AmountAvail,
    decimal QtyVisitTotal, decimal QtyVisitBlock, decimal QtyVisitAvail,
    decimal PointBonus, decimal PointCardRank, decimal TotalAmountPeriod,
    string? FlagExceptionally, string? DLCodeExceptionally, string? Remark);   // #463 Â§12
record MemberVoucherDto(
    string MemberNo,
    string VoucherNo,
    decimal PointVCTotal,      // tá»•ng Ä‘iá»ƒm voucher
    decimal PointVCRemain,     // giĂ¡ trá»‹ cĂ²n láº¡i
    decimal PointVCLimit,      // Ä‘iá»ƒm sá»­ dá»¥ng tá»‘i Ä‘a má»—i láº§n
    DateTime? PointExpireDate  // ngĂ y háº¿t háº¡n
);

/// <summary>1 dĂ²ng ngÆ°á»i dĂ¹ng nháº­p trĂªn lÆ°á»›i: dĂ¹ng bao nhiĂªu Ä‘iá»ƒm cá»§a voucher nĂ o.</summary>
record ApplyVoucherLineDto(string VoucherNo, decimal PointVCUse);

/// <summary>
/// YĂªu cáº§u Ă¡p voucher vĂ o 1 lá»‡nh sá»­a chá»¯a.
/// <paramref name="AmountFinal"/> = sá»‘ tiá»n khĂ¡ch pháº£i thanh toĂ¡n (biáº¿n `_dAmountFinal` cá»§a form gá»‘c),
/// dĂ¹ng cho luáº­t "tá»•ng Ä‘iá»ƒm voucher khĂ´ng vÆ°á»£t quĂ¡ sá»‘ tiá»n thanh toĂ¡n".
/// </summary>
record ApplyVoucherDto(string MemberNo, decimal AmountFinal, List<ApplyVoucherLineDto>? Lines);

/// <summary>Cáº·p (voucher, sá»‘ Ä‘iá»ƒm dĂ¹ng) Ä‘Ă£ qua toĂ n bá»™ guard, chá» ghi xuá»‘ng DB.</summary>
record VoucherUsage(MemberVoucher Voucher, decimal PointUsed);
record WExtDto(string Vin, string? ItemCode, int ExtraMonths, decimal Fee);
record InsFeeDto(string Code, string? InsCompanyCode, string? InsTypeCode, string? ContractNo, decimal Fee, decimal Percent, DateTime? EffStartDate, string? Status);
record QuotaDto(string DealerCode, string ModelCode, string Period, int Qty, int? UsedQty);
record MortgageDto(string BankCode, List<string>? Vins, string? DealerCode = null, DateTime? MortageDate = null, string? Remark = null);
record PmLineDto(string RefNo, decimal AmountAccum, decimal AmountCurrent);
record PmDto(string DealerCode, string? BankAccountSend, string? BankAccountReceive, List<PmLineDto>? Lines);
record GrtDto(string DealerCode, string BankCode, string? BankGrtNo, string? GrtType, decimal GrtValue, DateTime? GrtDate, DateTime? DateExpired);
// #350: ngan hang giam sat cua bao lanh. Rong = GIU NGUYEN (xem bay alColumnEffective).
record GrtBankMonitorDto(string? BankCodeMonitor, string? LogLUBy = null);

record GrtExpiryDto(DateTime? DateExpired);
record GrtExpiryEditDto(List<GrtExpiryRowDto>? Lines);
record GrtExpiryRowDto(string? VIN, DateTime? DateExpired, DateTime? DateEnd);
record InvoiceLineDto(string? CarId, string? DealerCode, string InvoiceNo, string Vin, DateTime? InvoiceDate);
record InvoiceListDto(List<InvoiceLineDto>? Lines);
record BankBillCarDto(string Vin, string? EngineNo, string? LCNo, string? GuaranteeBankCode, decimal ClaimAmount);
record BankBillDto(string BankCode, DateTime? BankBillDate, List<BankBillCarDto>? Cars);
record BankBillReceiveDto(DateTime? BankBillReciveDate);
record TransReqCarDto(string Vin, string? DoNo, string? ColorCode, string? StorageCode, string? CarId = null, string? SpecDesc = null, DateTime? DeliveryStartDate = null, string? DealerCode = null, string? EngineNo = null, string? ModelCode = null, DateTime? CreatedDate = null, string? CreatedBy = null);
record TransReqDto(string DealerCode, string TransporterCode, string? TransContractNo, List<TransReqCarDto>? Cars, DateTime? CreatedDate = null, DateTime? ApprovedDate = null);
record TranspFeeDto(string ProvinceCodeFrom, string ProvinceCodeTo, string? DistrictCodeFrom, string? DistrictCodeTo, string TransporterCode, string ModelCode, decimal ValFee, int ExpectedDays);
// #347: phien ban MUC PHAT cuoc (nguon Mst_TranspPenaltyVer, MiniHTC gop vao TranspFee).
record TranspPenaltyVerDto(decimal ValBased, decimal ValEx);

record TranspFeeVersionDto(List<TranspFeeDto>? Rows);
record TranspFeeVerDeleteDto(List<string>? TFVCodes);
record MngQuotaDelMultiRowDto(string? DealerCode, string? SpecCodePromotion);   // #B193
record MngQuotaDelMultiDto(List<MngQuotaDelMultiRowDto>? Rows);   // #B193
record DlrContractFormUpdDtlDto(string? SpecCode, string? ModelCode, string? ColorCode, string? ProductionYear, decimal? UnitPrice, string? OriginCar);
record DlrContractFormUpdDto(string? ContractFNo, string? Note, string? Promotion, string? TimePayment, string? MethodPayment, string? TimeAndAddressDelivery, string? TimeOwnerTransfer, string? RightAndResponsibilityPartySeller, string? RightAndResponsibilityPartyBuyer, string? Warrantly, string? OtherTerms, DateTime? LastestFormDateTime, string? Remark = null, string? DlrDirectorName = null, string? DlrPosition = null, string? DlrNote = null, string? CusAccountBank = null, List<DlrContractFormUpdDtlDto>? Details = null);   // #B198
record DlrContractDtlUpdLineDto(string? SpecCode, string? ModelCode, string? ColorCode, int? HisQty, int? QtyUpdate, string? ContractUpdateType, decimal? UnitPrice = null);   // #B200
record DlrContractDtlUpdDto(List<DlrContractDtlUpdLineDto>? Lines);   // #B200
record DriveTestHtcCreateDto(string? DriveTestCode, string? DriverTestType, string? DriverTestGroup, string? DrvTestPlateNo, string? CustomerCode, string? RangeAgeCode, string? DriverLisence, DateTime? DriveDTime);   // #B202
record CtmVisitHtcCreateDto(string? CtmVisitCode, string? DealerCode, string? Gender, string? RangeAgeCode, string? ModelCode);   // #B203
record TransportInsUpdateMultiLineDto(string? VIN, string? TProvinceName, DateTime? ExpectedDlvEndDate, DateTime? InvEndDate, decimal? TransportCost, decimal? DelayPenaty, decimal? TotalAmount);   // #B227
record TransportInsUpdateMultiDto(List<TransportInsUpdateMultiLineDto>? Lines);   // #B227
record PmtUpdateFinancialRowDto(string? PaymentNo, string? AccountingRecordNo);   // #B232
record PmtUpdateFinancialDto(List<PmtUpdateFinancialRowDto>? Rows);   // #B232
record PmtUpdateInterestRowDto(string? PaymentNo, decimal? InterestRate, decimal? LoanPeriod);   // #B235
record PmtUpdateInterestDto(List<PmtUpdateInterestRowDto>? Rows);   // #B235
// #B236-B238 â€” lÆ°u bá»™ ba Rpt_SalesExpectedTarget / â€¦Dtl / â€¦Spec (SaveX xoĂ¡ 3 báº£ng rá»“i chĂ¨n láº¡i 3 báº£ng).
record SalesExpTargetSaveDto(string? RptSaleExpTgNo, int? YearRpt, decimal? TotalSaleAmount,
    List<SalesExpTargetDtlDto>? Dtl, List<SalesExpTargetSpecDto>? Spec);
record SalesExpTargetDtlDto(string? AreaRootCode, decimal? TrungBinhTyTrongSoCaNuoc,
    decimal? DungLuongTTTheoMucTieu, decimal? MaxTLSLXeTongXeTaiTinh, decimal? TBTLSLXeTongXeTaiTinh,
    decimal? TLKhaiThacSanLuongInit, decimal? TLKhaiThacSanLuongActual, string? CTKVDLTheoDMS);
record SalesExpTargetSpecDto(string? DealerCode, string? ProvinceCode, string? AreaRootCode,
    DateTime? FirstDeal, decimal? TrungBinhTyTrongSoCaNuoc, decimal? DungLuongTTTheoMucTieu,
    decimal? MaxTLSLXeTongXeTaiTinh, decimal? TBTLSLXeTongXeTaiTinh, decimal? TLKhaiThacSanLuongInit);
record DlrContractHtcLineDto(string? SpecCode, string? ModelCode, string? ColorCode, int? Qty, DateTime? DlvExpectedDate, string? ContractUpdateType, decimal? UnitPrice = null);   // #B206
record DlrContractHtcCreateDto(string? DlrContractNo, string? DlrContractNoUser, DateTime? ContractDate, string? DealerCode, string? CustomerCode, List<DlrContractHtcLineDto>? Lines, string? SMCode = null, string? DlrNote = null);   // #B206
record TransMinCarDto(string Vin, string? DoNo, string? ColorCode, string? EngineNo, string? CarId = null, string? TransportReqNo = null, DateTime? CreatedDate = null, string? CreatedBy = null);
record TransMinDto(string DealerCode, string TransporterCode, List<TransMinCarDto>? Cars, DateTime? TransportMinutesDate = null, DateTime? ApprovedDate = null, DateTime? TransportMinutesExpectedDate = null, DateTime? CreatedDate = null, string? CreatedBy = null);
record TmActionDto(string? FilePath = null);
record HolidayDto(DateTime? Date, bool IsHoliday, string? Description);
record HolidayResetDto(int? Year, List<int>? WeekendDays);
record TransPlanDto(string VINPlan, string? Vin, string ModelCode, string DealerCode, string? StorageCode, string? FProvinceCode, string? TProvinceCode, string? TransporterCode, DateTime? ExpectedDate, string? FDistrictCode = null, string? TDistrictCode = null, string? FlagRealVin = null, string? CarId = null, DateTime? CQStartDate = null, string? TPType = null, string? RefNo = null, string? SpecCode = null, string? ColorCode = null, string? CreatedBy = null);
record TranspPlanUpdateByKeHoachDto(DateTime? ExpectedDate, string? StorageCode);
record TranspPlanUpdateByLogisticDto(string? TransporterCode, string? FProvinceCode, string? FDistrictCode, string? TProvinceCode, string? TDistrictCode, string? TransporterStatus);
record TranspPlanUpdateByBanHangDto(string TPStatus, string? CarId, DateTime? CQStartDate, string DealerCode);
record RetrieveReqCarDto(string Vin, string? StorageCode, string? TranspReqType = null, string? RefOrdNo = null, string? CarId = null);
record RetrieveReqDto(string DealerCode, string TransporterCode, string? Reason, List<RetrieveReqCarDto>? Cars, string? TranspReqType, string? TransportContractNo = null);
record VinPairDto(string FVIN, string RVIN);
record MapVinDto(List<VinPairDto>? Pairs);
record VinPackingRowDto(string Vin, string? LoaiThung, string? ActualSpec, string? SerialNo, DateTime? InspectionDate);
record VinPackingDto(List<VinPackingRowDto>? Items);
record VinActualSpecRowDto(string Vin, string? ActualSpec, string? SerialNo, string? AVNCode, DateTime? AVNDate, string? AVNScreenSerialNo);
record VinActualSpecDto(List<VinActualSpecRowDto>? Rows);
record GpsClaimDto(string? GpsDvNo, string? GPSBeforeFixRemark, string? Remark, string? GpsClaimNo = null, string? FlagIsDelete = null, List<GpsClaimFileDto>? Files = null);
record GpsClaimActionDto(string? Remark, string? GPSErrorType, string? GPSFinishFixExpectedDate, string? FtColsUpd, string? GPSAfterFixRemark, List<GpsClaimFileDto>? Files);
record GpsInDevDto(string GpsDvNo, string? GpsBoxNo, string? Remark);
record GpsInDto(string? GpsInType, string StorageCode, string? Remark, List<GpsInDevDto>? Devices);
record GpsOutDto(string StorageCode, string? UserCodeReceived, string? Remark, List<GpsInDevDto>? Devices);
record PointRegisDto(string PointRegisCode, string DealerCode, string? PointRegisName, double MapLatitude, double MapLongitude, double Radius);
record PointRegisToggleDto(string? PointRegisCode, string? FlagActive);
record GpsMapDto(string GpsDvNo, string Vin, string? DealerCode, string? DealerName, string? Address, string? StorageCode);
record SmViolateDto(string SalesManCode, string? SalesManName, string? DealerCode, string ViolateTypeId, DateTime? ViolateDateStart, DateTime? ViolateDateEnd, string? IdentityCardNo, string? PhoneNo, string? SMType, string? SmDateOfBirth, string? Remark);
record DlSalesManDto(string SMCode, string SMName, string? DealerCode, string? SMStatus, string? Sex, DateTime? DateOfBirth, string? PhoneNo, string? IdentityCardNo,
    string? BDHStatus, DateTime? ChallengeStartDate, DateTime? ChallengeEndDate, string? QualityRank, string? AccountHTA);
record DlWorkHistoryRowDto(string? SMCode, string? SMReason, string? SMDesc);
record DlWorkHistoryDto(List<DlWorkHistoryRowDto>? Rows);
record DlGrantDto(string SMHyundaiCode);
record DlStatusDto(string SMStatus);
record CarMtnDto(string Vin, string? StorageCode, string? ModelCode, string? MtnType, DateTime? MtnDate, int? CycleDays, string? UserCode, string? Remark, string? RefNo = null);
record MaintExtDto(string Vin, string? ModelCode, string? StorageCode, string? MtnExtRemark, string? UserCodeMtnExt, string? SfMtnNo = null);
record MaintExtActionDto(string? UserCodeMtnExt, string? SfMtnNo = null, DateTime? MtnExtStartDTime = null, DateTime? MtnExtEndDTime = null, string? MtnExtRemark = null);
record DiscountDto(DateTime? EffectiveDate, decimal DiscountPercent, decimal PenaltyPercent, decimal PenaltyPercentTCKT, decimal FnExpPercent, decimal PmtDsTCGPercent, string? Status, DateTime? EffectiveDateEnd = null, DateTime? CreatedDate = null, string? CreatedBy = null, DateTime? LogLUDateTime = null, string? LogLUBy = null);
record DevicePriceDto(string SpecCode, string? SpecDescription, string? DeviceTypeCode, string DeviceCode, string? DeviceName, decimal Price, decimal VAT, DateTime? EffectiveDate, string? Status);
record TcgPriceDto(string SpecCode, decimal UnitPrice, string? Status);
record QuotaAdjustDto(string DealerCode, string ModelCode, string Period, int DeltaQty);
// merge master+session-a: há»£p tham sá»‘ record (chĂº thĂ­ch nguá»“n xem lá»‹ch sá»­ git hai nhĂ¡nh)
record RoServiceDto(string SerCode,
    string? SerName,
    string? Cause,
    string? Engineer,
    decimal Amount,
    string? ROType = null,
    decimal Factor = 0,
    decimal Price = 0,
    decimal Vat = 0,
    decimal? ActManHour = null,
    string? ExpenseType = null,
    string? CamMarketingNo = null,
    string? FlagAccrual = null,
    string? Remark = null,
    decimal? InsurancePrice = null,
    string? CamID = null,
    string? Note = null,
    string? Status = null);
record RoLinesDto(List<RoServiceDto>? Services, List<RoPartDto>? Parts);   // merge: gĂ³i chung 2 body-list cho /api/repairorders/{no}/lines (session-a)
record RoPartDto(string PartCode,
    string? PartName,
    string? Unit,
    decimal NeedQty,
    decimal UnitPrice,
    string? Note,
    decimal Factor = 0,
    decimal Vat = 0,
    string? ExpenseType = null,
    string? CamMarketingNo = null,
    string? FlagAccrual = null,
    decimal? InsurancePrice = null,
    string? FlagAccessory = "0",
    string? CamID = null,
    string? Remark = null);
record RoHeaderUpdateDto(string? LevelOfInspection,
    string? Assistant,
    string? Engineer,
    string? QA,
    string? Operator,
    string? QuanDoc,
    string? CusID,
    string? CusName,
    string? CusAddress,
    string? CusTel,
    DateTime? ScheduleDate,
    DateTime? CheckInDate,
    DateTime? StartDate,
    DateTime? FinishedDate,
    string? PlanedDuration,
    string? CusRequest,
    string? CarStatus,
    bool CusWaiting,
    string? CarWashRequested,
    string? UseSHPart,
    string? PayByCard,
    string? Km,
    DateTime? ReminderMaintanceDate,
    string? ReminderMaintanceKm,
    string? WorkDoneSoon,
    string? ROType,
    string? TermsOfRepair,
    string? CarID,
    string? InsNo,
    string? InvoiceBy,
    string? AdvisoryCode,
    string? AdvisoryPhone,
    DateTime? ModifyDate,
    string? ModifyBy,
    string? CardNo,
    string? IsReRepair,
    string? FlagOnlyPoint,
    string? FlagBackLSC,
    string? InsuranceDeductible,
    List<RoServiceDto>? Services = null,
    List<RoPartDto>? Parts = null);
record RepairOrderDto(string LicensePlate,
    string? Vin,
    string? CusName,
    string? Km,
    DateTime? CheckInDate,
    DateTime? PlanedDeliveryDate,
    string? CusRequest,
    string? CarStatus,
    bool CusWaiting,
    List<RoServiceDto>? Services,
    List<RoPartDto>? Parts,
    string? DealerCode = null,
    string? TrademarkNameModel = null,
    string? ColorCode = null,
    string? Assistant = null,
    string? Creator = null,
    string? CusID = null,
    string? CusAddress = null,
    string? CusTel = null,
    string? PlanedDuration = null,
    string? CarWashRequested = null,
    string? UseSHPart = null,
    string? PayByCard = null,
    string? ReceptionFNo = null,
    DateTime? ReminderMaintanceDate = null,
    string? ReminderMaintanceKm = null,
    string? WorkDoneSoon = null,
    string? TermsOfRepair = null,
    string? CarID = null,
    string? InsNo = null,
    string? InvoiceBy = null,
    string? AdvisoryCode = null,
    string? AdvisoryPhone = null,
    string? IsReRepair = null,
    DateTime? ModifyDate = null,
    string? ModifyBy = null,
    string? CardNo = null,
    string? FlagOnlyPoint = null,
    string? ROType = null,
    string? DlrPDIReqNo = null,
    string? LevelOfInspection = null,
    string? InsuranceDeductible = null,
    long? AppId = null,
    string? MemberNo = null,
    string? FlagCardExist = null,
    string? CusTypeID = null,
    string? EngineerID = null,
    string? FlagPause = null,
    string? IDCardNo = null,
    string? ServiceStatus = null,
    string? CreatedBy = null,
    string? LogLUBy = null,
    DateTime? LogLUDateTime = null,
    string? CusTaxCode = null,
    string? ModelID = null);
record RoAppIdDto(long? AppId);
record RoPauseDto(string? FlagPause,
    string? WorkTypePause = null);
record RoAdvanceDto(string ToStatus,
    DateTime? StatusDate = null,
    string? IsCusPaymentAll = null,
    decimal? TotalActHours = null,
    decimal? AmountFromMC = null,
    decimal? PointTotal = null,
    decimal? AmountDiscountOther = null,
    string? MemberNo = null,
    string? CardNoInv = null,
    string? CardTypeInv = null,
    string? CardTypeExpectInv = null,
    decimal? PointEndInv = null,
    decimal? PointRankTotalInv = null,
    decimal? PointConsumptionPrm = null,
    string? LogLUBy = null,
    string? CrdDealSerROJson = null,
    string? CrdDealSerRODtlJson = null);
record RepairOrderUpdateDto(DateTime? ScheduleDate,
    DateTime? CheckInDate,
    string? Assistant = null,
    string? Engineer = null,
    string? QA = null,
    string? Operator = null,
    string? QuanDoc = null,
    DateTime? StartDate = null,
    DateTime? FinishedDate = null,
    decimal? PlanedDuration = null,
    string? CusRequest = null,
    string? CarStatus = null,
    string? ModifyBy = null,
    decimal? TotalActHours = null,
    string? LevelOfInspection = null,
    string? CusID = null,
    string? CusName = null,
    string? CusAddress = null,
    string? CusTel = null,
    bool? CusWaiting = null,
    string? CarWashRequested = null,
    string? UseSHPart = null,
    string? PayByCard = null,
    string? Km = null,
    DateTime? ReminderMaintanceDate = null,
    decimal? ReminderMaintanceKm = null,
    string? WorkDoneSoon = null,
    string? ROType = null,
    string? TermsOfRepair = null,
    string? CarID = null,
    string? InsNo = null,
    string? InvoiceBy = null,
    string? AdvisoryCode = null,
    string? AdvisoryPhone = null,
    string? CardNo = null,
    string? IsReRepair = null,
    string? FlagOnlyPoint = null,
    decimal? InsuranceDeductible = null,
    string? FlagBackLSC = null);   // merge session-a
record RoStatusRawDto(string? Status,
    string? LogLUBy = null);   // merge session-a
record OsAppointmentForHccDto(string? AppNo,
    string? DealerCode = null,
    string? Creator = null,
    DateTime? CreatedDate = null,
    string? CusID = null,
    string? CusRequest = null,
    string? CarID = null,
    string? InsNo = null,
    string? AppStatus = null,
    string? AppDateTime = null,
    string? Note = null,
    string? CVDVCode = null,
    string? AppTime = null,
    string? AppDateTimeFrom = null,
    string? AppTimeFrom = null,
    string? CavityID = null,
    string? AppTypeCode = null,
    string? Source = null,
    DateTime? AppFrom = null,
    DateTime? AppTo = null);   // merge session-a
record OsAppointmentUpdateDto(string? DealerCode = null,
    string? CusID = null,
    string? CusRequest = null,
    string? Creator = null,
    string? InsNo = null,
    string? CarID = null,
    string? Note = null,
    string? CVDVCode = null,
    string? CavityID = null,
    string? AppTypeCode = null,
    string? AppDateTime = null,
    string? AppTime = null,
    string? AppDateTimeFrom = null,
    string? AppTimeFrom = null,
    DateTime? FirstContactDateTime = null,
    DateTime? LastContactDateTime = null);   // merge session-a
record RoDispatchDto(string? DPRemark,
    string? EngineerID,
    string? CavityID);   // merge session-a
record RoAttachFileDto(string? ROFileType,
    string? ROFilePath,
    string? ROFileName,
    string? FlagIsDelete,
    string? LogLUBy,
    string? Remark = null);   // merge session-a
record RoServiceItemStatusDto(long ItemID,
    string? Status);   // merge session-a
record RoServiceItemEngineerDto(long ItemID,
    string? EngineerNo);   // merge session-a
record RoMaintenanceReminderDto(DateTime? ReminderMaintanceDate,
    decimal? ReminderMaintanceKm,
    string? WorkDoneSoon,
    string? MemberNo);   // merge session-a
record RoRejectDto(string? Note);
record RoEngineersDto(List<string>? EngineerNos);
record StockReqLineDto(string PartCode, string? PartName, string? Location, decimal Quantity, string? Unit);
record StockReqDto(string RONo, bool FromRO, List<StockReqLineDto>? Lines, string? DealerCode = null, string? Assistant = null, string? PlateNo = null, string? FrameNo = null, string? Note = null);
// merge master+session-a: há»£p tham sá»‘ record (chĂº thĂ­ch nguá»“n xem lá»‹ch sá»­ git hai nhĂ¡nh)
record ReceptionDto(string? PlateNo,
    string? ModelName,
    string? CusName,
    string? CusAddress,
    string? CusPhoneNo,
    string? CusRequest,
    string? ReceptionFNo = null,
    string? DealerCode = null,
    string? CusID = null,
    string? CarID = null,
    string? Km = null,
    string? FuelLevel = null,
    string? LevelOfInspection = null,
    string? AppStatus = null,
    string? BackRepairStatus = null,
    string? WarrantlyStatus = null,
    string? InsuaranceStatus = null,
    string? BodyPaintFilePath = null,
    string? Remark = null,
    List<ReceptionFDtlDto>? Ser_ReceptionFDtl = null,
    List<ReceptionFAttachFileDto>? Ser_ReceptionFAttachFile = null,
    string? RemarkErrOrther = null,
    string? AppNo = null,
    string? CardNo = null,
    string? MemberNo = null,
    string? CardType = null);
record ReceptionFDtlDto(string? ReceptionFAudCode,
    string? ReceptionFAudType,
    string? ReceptionAudStatus = null,
    string? DeliveryAudStatus = null,
    string? Remark = null);
record ReceptionFAttachFileDto(string? FileIndex,
    string? ReceptionFilePath,
    string? ReceptionFileName,
    string? ReceptionFileType,
    string? Remark = null);
record ReceptionDeliveryDto(string? BodyPaintFilePath,
    string? Remark,
    List<ReceptionFDtlDto>? Ser_ReceptionFDtl = null,
    List<ReceptionFAttachFileDto>? Ser_ReceptionFAttachFile = null);
record WarrantyRenewalCategoryDto(string? WrtReneCateCode,
    string? WrtReneCateName,
    string? FlagActive,
    DateTime? CreatedDate = null,
    string? CreatedBy = null,
    DateTime? LogLUDateTime = null,
    string? LogLUBy = null);   // merge session-a
record RoWorkArisingQuotaDto(string? ROWArisCode,
    string? ROWArisName,
    string? ROWTypeDtlCode,
    string? FlagActive);   // merge session-a
record PartExtraMstDto(string? PartCode,
    string? ROMSID,
    string? VieName,
    string? Unit,
    decimal? Price,
    decimal? TotalLimit,
    string? FlagActive,
    string? EngName);   // merge session-a
record WarrantyWorkDeleteDto(List<string>? ROWWorkCodes,
    string? Mode);   // merge session-a
record WarrantyWorkPushDto(List<string>? ROWWorkCodes);   // merge session-a
record AssignmentActualDto(string? WorkType = null,
    DateTime? SCCActualStartDTime = null,
    DateTime? SCCActualFinishDTime = null,
    DateTime? SCDActualStartDTime = null,
    DateTime? SCDActualFinishDTime = null,
    DateTime? SCNActualStartDTime = null,
    DateTime? SCNActualFinishDTime = null,
    DateTime? SCSActualStartDTime = null,
    DateTime? SCSActualFinishDTime = null,
    DateTime? SCDBActualStartDTime = null,
    DateTime? SCDBActualFinishDTime = null,
    DateTime? SCLRActualStartDTime = null,
    DateTime? SCLRActualFinishDTime = null,
    DateTime? SCKSCActualStartDTime = null,
    DateTime? SCKSCActualFinishDTime = null,
    string? Note = null);   // merge session-a
record RoWorkTimeDto(string? RONo,
    string? ROID,
    string? ROWTNo,
    DateTime? PointDateTime,
    string? FlagPlay,
    string? FlagBegin,
    string? FlagEnd);   // merge session-a
record AssignmentAriseDto(string? FlagArise,
    string? WorkTypeArise);   // merge session-a
record AssignmentPauseDto(string? FlagPause,
    string? WorkTypePause);   // merge session-a
record SerAssignmentWorkDto(string? RONo = null,
    string? ROID = null,
    DateTime? SCCPlanStartDTime = null,
    DateTime? SCCPlanFinishDTime = null,
    string? SCCCavityID = null,
    DateTime? SCDPlanStartDTime = null,
    DateTime? SCDPlanFinishDTime = null,
    string? SCDCavityID = null,
    DateTime? SCNPlanStartDTime = null,
    DateTime? SCNPlanFinishDTime = null,
    string? SCNCavityID = null,
    DateTime? SCSPlanStartDTime = null,
    DateTime? SCSPlanFinishDTime = null,
    string? SCSCavityID = null,
    DateTime? SCDBPlanStartDTime = null,
    DateTime? SCDBPlanFinishDTime = null,
    string? SCDBCavityID = null,
    DateTime? SCLRPlanStartDTime = null,
    DateTime? SCLRPlanFinishDTime = null,
    string? SCLRCavityID = null,
    DateTime? SCKSCPlanStartDTime = null,
    DateTime? SCKSCPlanFinishDTime = null,
    string? SCKSCCavityID = null,
    string? WorkTypeStart = null,
    string? WorkTypeFinish = null);   // merge session-a
record ReceptionDeliverDetailDto(string? ReceptionFAudCode,
    string? ReceptionFAudType,
    string? DeliveryAudStatus,
    string? Remark);   // merge session-a
record ReceptionDeliverDto(List<ReceptionDeliverDetailDto>? Details,
    string? BodyPaintFilePath,
    string? Remark);   // merge session-a
record ReceptionAttachFileDto(string? FileIndex,
    string? ReceptionFilePath,
    string? ReceptionFileName,
    string? ReceptionFileType,
    string? Remark);   // merge session-a
record ReceptionDetailDto(string? ReceptionFAudCode,
    string? ReceptionFAudType,
    string? ReceptionAudStatus,
    string? Remark);   // merge session-a
record UploadFileDto(string FileName,
    string UploadFileAsBase64String);   // merge session-a
record ReceptionLinkDto(string RONO);
// merge master+session-a: há»£p tham sá»‘ record (chĂº thĂ­ch nguá»“n xem lá»‹ch sá»­ git hai nhĂ¡nh)
record StockInLineDto(string PartCode,
    string? PartName,
    string? Location,
    decimal Quantity,
    decimal Price,
    decimal VAT,
    string? PartID = null,
    string? Description = null,
    string? PlanLocationID = null,
    string? ActualLocationID = null);
record StockInDto(DateTime? StockInDate,
    string? StockInType,
    string WarehouseCode,
    string? Staff,
    List<StockInLineDto>? Lines,
    string? DealerCode = null,
    string? SupplierID = null,
    string? Description = null,
    long? OrderPartId = null,
    string? UserCode = null,
    string? DriverName = null,
    string? DrivingLicense = null,
    string? DriverID = null,
    string? TruckNo = null,
    string? StockOutNo = null,
    string? OrderPartNo = null,
    string? FlagOrderNCC = null,
    string? TSTRequestNo = null,
    string? BillNo = null);
record StockOutLineDto(string PartCode,
    string? PartName,
    string? Location,
    decimal Quantity,
    decimal Price = 0,
    decimal VAT = 0,
    string? UnitCode = null,
    decimal? RoFactor = null,
    decimal? RoPrice = null,
    // #428: tham sá»‘ `SerStockOutDetailCreate` (StockOut.cs:5375) â€” rá»—ng â‡’ KHĂ”NG ghi (giá»¯ NULL), Ä‘Ăºng nguá»“n.
    string? PlanLocationID = null,
    string? ActualLocationID = null,
    string? PartPriceId = null);
record StockOutDto(DateTime? StockOutDate,
    string? StockOutType,
    string WarehouseCode,
    string? Reason,
    List<StockOutLineDto>? Lines,
    string? DealerCode = null,
    string? CusID = null,
    string? Description = null,
    string? UserCode = null,
    string? TruckNo = null,
    string? DriverName = null,
    string? DriverID = null,
    string? DrivingLicense = null,
    string? StockOutOrderNo = null);
record StockInUpdateDto(string? StockInNo,
    string? SupplierID,
    string? WarehouseCode,
    string? StockInType,
    DateTime? StockInDate = null,
    string? Description = null,
    string? StaffID = null,
    string? DriverName = null,
    string? DrivingLicense = null,
    string? DriverID = null,
    string? TruckNo = null,
    string? BillNo = null,
    string? AdjustmentBy = null,
    DateTime? AdjustmentDate = null,
    string? AdjustmentNote = null,
    string? OldStockInID = null);   // merge session-a
record StockOutUpdateDto(string? StockOutNo,
    string? WarehouseCode,
    string? StockOutType,
    DateTime? StockOutDate = null,
    string? Status = null,
    string? Description = null,
    string? StaffID = null,
    string? DriverName = null,
    string? DrivingLicense = null,
    string? DriverID = null,
    string? TruckNo = null,
    string? CusID = null,
    string? AdjustmentBy = null,
    DateTime? AdjustmentDate = null,
    string? AdjustmentNote = null,
    string? OldStockOutID = null,
    string? DealerCode = null);   // merge session-a
record StockOutAdjustDto(string? AdjustmentBy,
    DateTime? AdjustmentDate,
    string? AdjustmentNote,
    DateTime? StockOutDate,
    string? Reason,
    string? Description,
    string? DriverName,
    string? DriverID,
    string? DrivingLicense,
    string? TruckNo,
    List<StockOutLineDto>? Lines);   // merge session-a
record StockOutFinishTransferDto(string? DestWarehouseCode);   // merge session-a
record StockRejectDto(string? Reason);
record PartPriceDto(string PartCode, string? PartName, decimal Price, decimal VAT, DateTime? EffectiveDate, string? Status,
    string? Remark = null, string? IsActive = null);   // #295
record PartPriceImportRowDto(string? PartCode, string? PartName, decimal? Price, DateTime? EffectiveDate, string? Remark);   // #935
record PartPriceUpdateByIdDto(decimal Price, DateTime EffectiveDate, string? Remark, string? IsActive);   // #30084 Ser_Mst_PartPrice_Update
// `Dlr_PDIRequestDtl` (DMS.Sales) â€” cĂ¡c cá»™t `SerCustomerCarSync_FromPDI` Ä‘á»c; MiniHTC nháº­n trong body vĂ¬ khĂ´ng gá»i Ä‘Æ°á»£c DMS.Sales.
record PdiRequestDtlDto(string? DealerCode, string? CustomerCode, string? FullName, string? Address, string? PhoneNo, string? TaxCode,
    string? ProvinceCode, string? DistrictCode, string? Gender, string? IDCardNo, string? DateOfBirth,
    string? EngineNo, string? ColorExtNameVN, string? ModelCode, string? DealDate, string? CarID, string? SerialNo, string? BatteryNo);
record CustomerCarSyncFromPdiDto(string? DlrPDIReqNo, string? VIN, PdiRequestDtlDto? Pdi);
record CustomerCarDto(string? Vin, string? PlateNo, string? FrameNo, string? EngineNo, string? ModelCode, string? ColorCode, string? PlateColorCode, string? CusCode, string? CusName, string? CusPhone, DateTime? SaleDate, string? TradeMarkCode = null, int? ProductYear = null);
record CustomerCareDto(string? CareType, string? RONo, string? PlateNo, string? CusName, string? CusPhone, DateTime? ContactDate,
    string? CusID, string? CarID);   // #457 Â§12: hai khoĂ¡ ná»‘i cá»§a nguá»“n
record CareContactDto(string? Result);
/// <summary>Kháº£o sĂ¡t CSKH sau dá»‹ch vá»¥ â€” 6 cĂ¢u tráº£ lá»i + tráº¡ng thĂ¡i chá»‘t (CINFB/CIFB/REJ).</summary>
record PartCostCalculateDto(DateTime? FromDate, DateTime? ToDate, string? DealerCode);   // #992
record CustomerCareBirthdayDto(string? CusId, string? DealerCode, DateTime? DateBth, string? Status, DateTime? ContactDate, string? Remark, string? CareBthId = null, string? CarId = null);
record CareSurveyDto(
    string? Status, string? RONo, DateTime? FinishedDate, DateTime? ContactDate,
    string? YourCarProblem, string? YourSatisfyQSv, string? FyourCSSH,
    string? YourRIWN, string? WFBasicNeeds, string? Note,
    // #211: há»“ sÆ¡ kháº£o sĂ¡t + bá»™ tráº¯c nghiá»‡m Survey1..28 cá»§a `Ser_CustomerCare72h`.
    string? CusCareType = null, string? Remark = null, string? SurveyGmail = null,
    string? Survey1 = null, string? Survey2 = null, string? Survey3 = null, string? Survey4 = null, string? Survey5 = null, string? Survey6 = null, string? Survey7 = null, string? Survey8 = null, string? Survey9 = null, string? Survey10 = null, string? Survey11 = null, string? Survey12 = null, string? Survey13 = null, string? Survey14 = null, string? Survey15 = null, string? Survey16 = null, string? Survey17 = null, string? Survey18 = null, string? Survey19 = null, string? Survey20 = null, string? Survey21 = null, string? Survey22 = null, string? Survey23 = null, string? Survey24 = null, string? Survey25 = null, string? Survey26 = null, string? Survey27 = null, string? Survey28 = null);
record CareMaintanceDto(string? Status, string? DateAppointment = null, DateTime? ContactDate = null, string? Note = null);
record CustomerCareMaceDto(string? MaceType, string? RONo, string? Vin, string? CusName, DateTime? MaceRecomentDate);
record CareMaceContactDto(string? Status, DateTime? ContactDate, DateTime? ApointDate, string? Remark);
record InsuranceAttachmentTypeDto(string? Code, string? Name, string? Note, string? Status = null, DateTime? CreatedDate = null, string? CreatedBy = null, DateTime? LogLUDateTime = null, string? LogLUBy = null);
record InsuranceAttachmentSaveDto(List<string>? Codes, Dictionary<string, string?>? Notes = null);   // #998: Notes theo Code
record CampaignMarketingPartDto(string? PartCode, decimal PercentDiscount);
// #392: dau vao duyet chien dich marketing. Remark = null khi rong (dung nguon).
record CampaignApproveDto(string? ApprBy, string? Remark);
record CampaignFullVinDto(List<string>? VinNos, string? Status);   // #482 Â§12
record CampaignScopeDto(List<string>? Vins, List<string>? StartPlateNos, List<string>? DealerCodes,
    string? Status);   // #483 Â§12
record CampaignMarketingDto(string? CamMarketingName, string? CamMarketingDesc, DateTime? EffDateStart, DateTime? EffDateEnd, DateTime? WarrantyDateStart, DateTime? WarrantyDateEnd, string? ConditionVIN, string? ConditionPlateNo, string? ConditionDealer, string? ConditionFullVIN, string? CamMarketingStatus, string? Remark, List<CampaignMarketingPartDto>? Parts);
// #383 trÆ°á»ng = tĂªn cá»™t nguá»“n TblSer_Part_OO (PartCode â‰ˆ PartID).
record PartBackorderDto(string? OOPlateNo, string? PartCode, string? PartName, string? LoaiXe, string? CVDV, decimal SoLuongNo, decimal SoLuongTra, DateTime? NgayHenTra, DateTime? NgayDatHang, DateTime? NgayVeDuKien, string? GhiChu, string? DealerCode = null);
record AvnPaymentLineDto(string? Vin, string? AvnCode, DateTime? AvnDate, DateTime? InStorageDate, string? EngineNo, string? SerialNo, string? ModelCode, string? ModelName, string? SpecCode, string? SpecDescription, decimal UnitPriceAVN);
record AvnPaymentDto(DateTime? PmtMonth, List<AvnPaymentLineDto>? Lines);
record GpsPaymentLineDto(string? Vin, string? SpecCode, string? ModelCode, string? ModelName, string? SpecDescription, string? GpsId, DateTime CostGPSStartDate, DateTime CostGPSEndDate, int DeductDate, decimal PriceGPS, string? ContractGPS);
record GpsPaymentDto(DateTime? PmtMonth, List<GpsPaymentLineDto>? Lines);
record GpsInstallDto(string Vin, string GpsNo, DateTime? DateActive, string? StorageCode = null, string? GpsBoxNo = null, string? VinReal = null, string? RefNoType = null, string? RefNoPk = null, string? InStatus = null, string? BlockStatus = null, string? Remark = null);
record GpsOnlineResultDto(string? Imei, string? Address);
/// <summary>#B05: má»™t dĂ²ng báº£ng `DMS_CHANGE_CITY` do há»‡ GPS/Veloca tráº£ vá»
/// (`Rpt_CarChangeProvince_Save_New20181119`, Biz.HTC.WH.cs:135318-135330).</summary>
record CarChangeProvinceDto(long AutoID, string? GPSDvNo, string? VIN, string? GPSProvinceCode, DateTime? ChangeDateTime, decimal? MapLongitude, decimal? MapLatitude, string? Address);
record GpsMstProvinceDto(string? GPSProvinceCode, string? GPSProvinceName);
record MapProvinceGpsDmsDto(string? GPSProvinceCode, string? ProvinceCode);
record GpsProvinceImportDto(List<GpsMstProvinceDto>? Provinces, List<MapProvinceGpsDmsDto>? Maps);
/// <summary>#B03: má»™t dĂ²ng báº£ng `Rpt_CarInStoAndMapGPS` do WS NHĂ€ MĂY tráº£ vá»
/// (`WSNM.WS.MMS_Rpt_CarInStoAndMapGPS` â€” `#tbl_Mnf_VIN`: VIN / VINReal / GPSNo).</summary>
record MnfVinGpsDto(string? VIN, string? VINReal, string? GPSNo);
record GpsInstallMapDto(string Vin, string GpsNo);
record StoragePaymentLineDto(string? Vin, string? ModelCode, string? ModelName, string? SpecCode, string? SpecDescription, string? ColorExtNameVN, string? DealerCode, DateTime? StorageDate, DateTime? DeliveryOutDate, decimal CostCoat, decimal CostStorage, string? Remark);
record StoragePaymentDto(DateTime? PmtMonth, List<StoragePaymentLineDto>? Lines);
record StoragePaymentEditLineDto(string? Vin, decimal CostCoat, decimal CostStorage, string? Remark = null);   // #386 UpdateMulti ghi cáº£ Remark
record StoragePaymentEditDto(List<StoragePaymentEditLineDto>? Lines);
record PdiFeePaymentLineDto(string? Vin, string? ModelCode, string? ModelName, string? SpecCode, string? SpecDescription, string? ColorExtName, string? DealerCode, DateTime? StoreDate, DateTime? DeliveryOutDate, decimal CostInCheck, decimal CostOutCheck);
record PdiFeePaymentDto(DateTime? PmtMonth, List<PdiFeePaymentLineDto>? Lines);
record ReqPaymentDiscountLineDto(string? Vin, string? CarId,
    DateTime? PaymentEndDatePhase1, decimal AmountPhase1, int DiscountDateNumberPhase1, decimal DiscountPercentPhase1,
    DateTime? PaymentEndDatePhase2, decimal AmountPhase2, int DiscountDateNumberPhase2, decimal DiscountPercentPhase2,
    DateTime? PaymentEndDatePhase3, decimal AmountPhase3, int DiscountDateNumberPhase3, decimal DiscountPercentPhase3,
    string? GuaranteeNo = null, decimal? UnitPrice = null, string? FlagGuaranteeCarCancel = null);   // #402
record ReqPaymentDiscountDto(string? DealerCode, DateTime? PGDateEndFrom, DateTime? PGDateEndTo, List<ReqPaymentDiscountLineDto>? Lines,
    string? PaymentDiscountNo = null, string? FlagIsDelete = null);
record PdiFeePaymentEditLineDto(string? Vin, decimal CostInCheck, decimal CostOutCheck, DateTime? DeliveryOutDate = null);
record PdiFeePaymentEditDto(List<PdiFeePaymentEditLineDto>? Lines);
// #344: nam truong nguon nhan tu nguoi dung o duong TAO. Sau truong con lai
//   (FProvinceName / InvStartDate / DelayDate / InsurancePercent / TranspReqType /
//   InsuranceContractNo) nguon DONG CUNG null/0 nen KHONG dua vao DTO.
record TransportInsPaymentLineDto(string? Vin, string? CarId, string? DlvMnNo, string? TProvinceName, DateTime? ExpectedDlvEndDate, DateTime? DlvEndDate, decimal TFValReal, decimal TPValReal, decimal PriceCar, decimal InsuranceCost, string? Remark,
    string? FProvinceRemark = null, string? StandardRemark = null, DateTime? InvEndDate = null,
    decimal TransportCost = 0, decimal DelayPenaty = 0);
record DlvInputFeeDto(string? FlagFeeOrPer, decimal? Value, string? TFRemark = null);
record DlvUpdEndDateDto(DateTime? DlvEndDate);
record DlvConfirmDto(DateTime? DlvEndDate, string? TPlateNo, string? TDriverId, string? TDriverName, string? TGPSDvStatus = null, string? TRemark = null, string? TStatusIaKm = null, string? TStatusIaRemark = null, string? GPSDvNo = null, string? GPSDvAddress = null, string? GPSDvResponse = null, List<DlvCorrectItemDto>? Items = null);
record DlvCorrectItemDto(string ItemCode, string? TStatus);
record DlvCorrectDto(string? TPlateNo, string? TDriverId, string? TDriverName, string? TGPSDvStatus = null, string? TRemark = null, string? TStatusIaKm = null, string? TStatusIaRemark = null, List<DlvCorrectItemDto>? Items = null);
record TransportInsPaymentDto(DateTime? PmtMonth, List<TransportInsPaymentLineDto>? Lines);
record TransportInsPaymentEditLineDto(string? Vin, decimal TFValReal, decimal TPValReal, decimal InsuranceCost);
record TransportInsPaymentEditDto(List<TransportInsPaymentEditLineDto>? Lines);
// #362: SalesCusID â€” ma KH ben he Sales, dung de hop nhat ma KH khi dong bo Veloca.
// #375 Â§12: tieu de bao cao. Showroom1/2/3 THUC CHAT la Tel/Fax/Mobile (ten cot noi doi).
record ReportHeaderDto(string DealerCode, string? DealerName, string? CompanyName, string? CompanyAddress,
    string? Website, string? Showroom1, string? Showroom2, string? Showroom3,
    DateTime? CreatedDate = null, string? CreatedBy = null, DateTime? LogLUDateTime = null, string? LogLUBy = null);
// #5836 Â§12: loai vi pham che tai NVBH
record MstViolateTypeDto(string ViolateTypeId, string ViolateTypeName, string? Remark = null, string? FlagActive = "1",
    DateTime? CreatedDate = null, string? CreatedBy = null, DateTime? LogLUDateTime = null, string? LogLUBy = null);   // #Round142
// #5842 Â§12: loai chi phi
record MstCostTypeDto(string CostTypeCode, string? CostTypeName, string? FlagActive = "1",
    DateTime? CreatedDate = null, string? CreatedBy = null, DateTime? LogLUDateTime = null, string? LogLUBy = null);   // #Round142
// #399: DTO sua thong tin xe (nguon SerCarUpdate, 20 cot cua alColumnEffective).
//   KHONG co truong hoi vien Loyalty: nguon co nhan nhung khoi dung no da bi comment.
//   LUU Y kieu: ProductYear = int?, CurrentKm = decimal (khong nullable tren entity),
//   con DateBuyCar / InsStartDate / InsFinishedDate nguon LUU DANG CHUOI.
// #400: cap nhat so luong BO tu man Ton kho toi uu. CusDebt = SO LUONG BO (ten cot noi doi).
// #402: mot dong doc tu file Excel cua man tao don dat phu tung (HEADER O DONG 2).
record OrderPartImportRowDto(string? PartCode, decimal? Quantity, decimal? BeforeTax,
    decimal? AfterTax, string? Description);
record OrderPartImportDto(List<OrderPartImportRowDto>? Rows);
record PartUpdateBoItemDto(string? PartCode, decimal? CusDebt);
record PartUpdateBoDto(List<PartUpdateBoItemDto>? Items);
// #424 Má»™t dĂ²ng cá»§a tá»‡p nháº­p ngĂ y Ä‘Äƒng kĂ½ báº£o hĂ nh (HEADER á» DĂ’NG 2 cá»§a Excel nguá»“n).
record WarrantyRegDateRowDto(string? FrameNo, DateTime? WarrantyRegistrationDate);
record WarrantyRegDateImportDto(List<WarrantyRegDateRowDto>? Rows);
record ServiceCarUpdateDto(string? DealerCode, string? CusID, string? ModelID, string? PlateNo,
    string? FrameNo, string? EngineNo, int? ProductYear, string? ColorCode,
    DateTime? WarrantyRegistrationDate, string? DateBuyCar, decimal? CurrentKm,
    string? TradeMarkCode, string? SalesCarID, string? InsStartDate, string? InsNo,
    string? InsFinishedDate, string? InsContractNo, string? IsActive, string? Note);
record ServiceCustomerDto(string? SalesCusID,string? CusCode, string CusName, string? CusTypeID, string? Address, string? Mobile, string? Tel, string? Email, string? TaxCode, string? Sex, DateTime? DOB, string? ContName, string? ContMobile, string? ContTel, string? ContEmail,
    // #221 parity: 15 trÆ°á»ng cá»§a CustomerCreate/CustomerUpdate
    string? DealerCode = null, string? ProvinceCode = null, string? DistrictCode = null, string? Fax = null, string? Website = null, string? IDCardNo = null, string? Bank = null, string? BankAccountNo = null, string? OrgTypeID = null, string? IsNormal = null, string? IsContact = null, string? ContAddress = null, string? ContFax = null, string? ContSex = null, string? Note = null,
    // #1040: `Ser_Customer_Update` (Customer.cs:5378, LIVE web) co tham so nay â€” nhan CHUOI "True"/"False"
    // (bool.TrueString, KHAC hoi quy uoc "1"/"0" cua toan bo phan con lai cua nguon) â€” dich o bien API.
    bool? IsActive = null);
record Customer01CarDto(string? ModelID, string? PlateNo, string? FrameNo, string? TradeMarkCode, string? Note);   // #961
record Customer01Dto(string? DealerCode, string? CusName, string? Sex, string? Address, string? Tel, string? Mobile,
    string? Fax, string? Email, string? Website, string? Bank, string? BankAccountNo, string? TaxCode,
    string? IsContact, string? Note, string? ContName, string? ContSex, string? ContAddress, string? ContTel,
    string? ContMobile, string? ContFax, string? ContEmail, string? CusTypeID, string? OrgTypeID,
    DateTime? DOB, string? IDCardNo, string? ProvinceCode, string? DistrictCode, Customer01CarDto? Car);   // #961

// #1036: xe Äáº¦Y Äá»¦ Cá»˜T cá»§a `ProcessSaveCar20220926` (Customer.cs:4807) â€” khĂ¡c háº³n `Customer01CarDto` háº¹p
//   (chá»‰ 5 cá»™t, dĂ¹ng cho `ProcessSaveCar_ForHCC` cá»§a #961). Nguá»“n Ser_Customer_CreateForDMS20220926 dĂ¹ng báº£n nĂ y.
record CustomerForDmsCarDto(string? ModelID, string? PlateNo, string? FrameNo, string? EngineNo, int? ProductYear,
    string? ColorCode, DateTime? WarrantyRegistrationDate, DateTime? DateBuyCar, decimal? CurrentKm,
    string? TradeMarkCode, string? SalesCarID, DateTime? InsStartDate, string? InsNo, DateTime? InsFinishedDate,
    string? InsContractNo, string? SerialNo, string? BatteryNo, string? Note, DateTime? WarrantyExpiresDate,
    DateTime? CusConfirmedWarrantyDate, decimal? WarrantyKM, string? PlateColorCode);
record CustomerForDmsDto(string? DealerCode, string? CusName, string? Sex, string? Address, string? Tel, string? Mobile,
    string? Fax, string? Email, string? Website, string? Bank, string? BankAccountNo, string? TaxCode,
    string? IsContact, string? Note, string? ContName, string? ContSex, string? ContAddress, string? ContTel,
    string? ContMobile, string? ContFax, string? ContEmail, string? CusTypeID, string? OrgTypeID,
    DateTime? DOB, string? IDCardNo, string? ProvinceCode, string? DistrictCode, CustomerForDmsCarDto? Car);
// #235: khá»‘i giĂ¡ + ngá»¯ cáº£nh phá»¥ tĂ¹ng, thĂªm á»Ÿ CUá»I â‡’ khĂ´ng vá»¡ lá»i gá»i cÅ©.
//  KHĂ”NG nháº­n 5 cá»™t dáº«n xuáº¥t (TPBeforeDc/UPAfterDc/TPAfterDc/ValVAT/TPAfterVAT): server tĂ­nh,
//  Ä‘Ăºng nhÆ° lÆ°á»›i nguá»“n KHOĂ 5 Ă´ Ä‘Ă³ (`_lstColNotAllowEdit`).
record OrderPartLineDto(string PartCode, string? PartName, decimal OrderQty, decimal Price,
    string? PartID = null, string? Unit = null, decimal? MinQuantity = null, string? Remark = null,
    decimal? QtyAppr = null, decimal? UPBeforeDc = null, decimal? DiscountRate = null, decimal? VAT = null,
    // #307 Â§12: don vi NHAP KHO tach khoi don vi DAT + ty le quy doi (TST) + hai cot SL da nhap.
    string? UnitStockIn = null, decimal? ExchangeRate = null,
    decimal? TotalQuantityIn = null, decimal? TotalQuantityInExchangeRate = null);
record OrderPartLineStatusDto(string? ToStatus);
// #234: 8 trÆ°á»ng mĂ  `Ser_Order_Part_Save` gá»­i lĂªn, thĂªm á»Ÿ CUá»I â‡’ khĂ´ng vá»¡ lá»i gá»i cÅ©.
// #240: `OrderPartNo` (trá»‘ng = táº¡o má»›i) + `FlagIsDelete` ("Y" = xoĂ¡) â€” nguá»“n dĂ¹ng CHUNG má»™t hĂ m
//   `Ser_Order_Part_Save` cho cáº£ táº¡o/sá»­a/xoĂ¡.
// #389 Â§12: DTO man SUA don dat phu tung. LUU Y ngu nghia RONG khac nhau tung cot (xem endpoint).
record OrderPartUpdTstSupplierDto(string? OrderSuppierNo, string? SupplierStatus, DateTime? SupplierLUDTime, List<OrderPartLineDto>? Lines = null);
record OrderPartUpdateTstDto(string? SupplierStatus, string? DeliveryFormCode, DateTime? SupplierLUDTime, List<OrderPartLineDto>? Lines = null);
record OrderPartUpdateDto(string? SupplierID, string? OrderNoUser, string? Status,
    DateTime? ReceivePartDate, DateTime? ApprovedDate, DateTime? SendDate,
    string? UserCreate, string? UserApproved, string? TypeOrder,
    string? HTCConfirm, string? PartialShipment, string? TypeTransport,
    string? VIN, string? ConfirmNo, string? CusCharges, string? LogLUBy);
record OrderPartDto(string SupplierCode, string? WarehouseCode, List<OrderPartLineDto>? Lines,
    string? OrderPartNo = null, string? FlagIsDelete = null,
    string? DealerCode = null, string? SupplierID = null, string? PartGroupID = null,
    string? DeliveryFormCode = null, string? DeliveryLocationCode = null,
    DateTime? EstimatedDeliverDate = null, string? VIN = null, string? Remark = null,
    string? OrderPartType = null, DateTime? LUDTime = null, string? LUBy = null);
// #1483 Â§12: DTO mĂ n Táº O Ä‘Æ¡n Ä‘áº·t phá»¥ tĂ¹ng TST (`Ser_Order_Part_CreateTST`, LIVE, chá»‰ cĂ³ trĂªn cĂ¢y V20).
//   Chá»¯ kĂ½ nguá»“n: strOrderPartNo Â· strDealerCode Â· strSupplierID Â· strDeliveryFormCode Â·
//   strDeliveryLocationCode Â· strEstimatedDeliverDate + DataSet dĂ²ng chi tiáº¿t. KHĂ”NG cĂ³ FlagIsDelete/PartGroupID/VIN.
record OrderPartTstCreateDto(string? OrderPartNo, string? DealerCode, string? SupplierID,
    string? DeliveryFormCode, string? DeliveryLocationCode, DateTime? EstimatedDeliverDate,
    List<OrderPartLineDto>? Lines = null);

// #234: 5 trÆ°á»ng mĂ  `Ser_Order_Part_Appr` gá»­i lĂªn â€” CHá»ˆ dĂ¹ng cho action "approve".
// #246: káº¿t quáº£ Ä‘á»“ng bá»™ Bravo khi DUYá»†T â€” nguá»“n chá»‰ ghi khi `Status == "OK"`.
record OrderPartActionDto(DateTime? EstimatedDeliverDate = null, DateTime? RequestSuppierDate = null,
    DateTime? ResponseSuppierDate = null, string? OrderSuppierNo = null, string? Remark = null,
    string? SyncStatus = null, string? SyncDescription = null,
    // #235: `_Appr` gá»­i kĂ¨m cáº£ bá»™ dĂ²ng â‡’ duyá»‡t cáº­p nháº­t Ä‘Æ°á»£c SL duyá»‡t vĂ  khá»‘i giĂ¡.
    List<OrderPartLineDto>? Lines = null);
// #233: bá»• sung 13 trÆ°á»ng mĂ  `Ser_OrderComplain_Save` gá»­i lĂªn (thĂªm á»Ÿ CUá»I â‡’ khĂ´ng vá»¡ lá»i gá»i cÅ©).
//  KHĂ”NG cĂ³ TSTOrderComplainNo/TSTEmployeeCode/TSTSolution/2 tráº¡ng thĂ¡i: nguá»“n khĂ´ng cho client gá»­i.
// #242: `ComplainNo` (trá»‘ng = táº¡o má»›i) + `FlagIsDelete` â€” nguá»“n dĂ¹ng CHUNG `Ser_OrderComplain_Save`
//   cho cáº£ táº¡o/sá»­a/xoĂ¡.
record OrderComplainDto(string OrderPartNo, string? ComplainType, string? Content,
    string? ComplainNo = null, string? FlagIsDelete = null,
    string? DealerCode = null, string? PartCode = null, string? VieName = null, decimal? Quantity = null,
    string? VINCode = null, string? RequestOrderNo = null,
    DateTime? DeliveryDateTime = null, string? DeliveryBy = null, string? TransportUnit = null,
    string? DeliveryLocation = null, string? ReceiveBy = null,
    DateTime? AssembleDateTime = null, string? AssembleBy = null);
// #239: thĂªm 2 trÆ°á»ng Ä‘á»“ng bá»™ Bravo á»Ÿ CUá»I (tuá»³ chá»n) â€” xem `SentTstDto`.
record OrderComplainUpdTstDto(string? TSTOrderComplainNo, string? TSTEmployeeCode, string? TSTSolution, string? TSTOrderComplainStatus);
record OrderComplainActDto(string? Resolution, string? SyncStatus = null, string? SyncDescription = null);
// #237: 6 cá»™t bá»• sung mĂ  form gá»­i lĂªn. KHĂ”NG nháº­n `PriceAfterVAT` (server tĂ­nh) vĂ 
//   `SupplierPaymentDtlStatus`/váº¿t ghi (server Ä‘áº·t).
record SupplierPaymentLineDto(string? PartCode, string? PartName, decimal QtyPay, decimal Price, decimal Vat,
    string? PartID = null, string? Unit = null, string? StockInID = null, string? StockInNo = null,
    decimal? QtyInventory = null, string? LocationID = null,
    // #260: `InStockQuantity` = tá»“n theo Vá» TRĂ, lĂ  má»‘c so cá»§a guard "sá»‘ lÆ°á»£ng tráº£".
    decimal? InStockQuantity = null, string? LocationCode = null, string? LocationName = null);
// #237: 5 trÆ°á»ng cá»§a `Ser_SupplierPayment_Save`. â ï¸ `PaymentDate` giá»¯ trong chá»¯ kĂ½ cho tÆ°Æ¡ng thĂ­ch nhÆ°ng
//   **KHĂ”NG cĂ²n Ä‘Æ°á»£c dĂ¹ng** â€” nguá»“n comment dĂ²ng truyá»n `PaymentDTime`, server tá»± Ä‘áº·t.
// #243: `SupplierPaymentNo` (trá»‘ng = táº¡o má»›i) + `FlagIsDelete`.
//  â ï¸ `PaymentDate` giá»¯ trong chá»¯ kĂ½ cho tÆ°Æ¡ng thĂ­ch nhÆ°ng **KHĂ”NG Ä‘Æ°á»£c dĂ¹ng**: nguá»“n ghi NULL lĂºc lÆ°u
//    vĂ  bÆ°á»›c duyá»‡t cÅ©ng khĂ´ng Ä‘áº·t (xem chĂº thĂ­ch á»Ÿ endpoint).
record SupplierPaymentDto(string SupplierCode, string? OrderPartNo, decimal Amount, DateTime? PaymentDate, List<SupplierPaymentLineDto>? Lines = null, string? DealerCode = null,
    string? SupplierPaymentNo = null, string? FlagIsDelete = null,
    string? SupplierID = null, string? Address = null, string? TSTRequestNo = null,
    string? PaymentType = null, string? Description = null);
// #238: 3 cá»™t bá»• sung mĂ  Ä‘áº¡i lĂ½ nháº­p. KHĂ”NG nháº­n `TSTPartCode`/`DateEffect`/`TSTPrice` â€” phĂ­a TST Ä‘iá»n.
// #239: káº¿t quáº£ Ä‘á»“ng bá»™ Bravo do táº§ng gá»i bĂ¡o vá». Nguá»“n CHá»ˆ ghi khi Status == "OK"
//   (`Req_PartPrice_SentTST` / `Ser_OrderComplain_SentTST`, BizCarSv.SuggestPrice.cs).
//   Bá» trá»‘ng = coi nhÆ° OK, Ä‘á»ƒ Ä‘Æ°á»ng gá»i cÅ© khĂ´ng vá»¡.
record SentTstDto(string? SyncStatus = null, string? SyncDescription = null);
record ReqPartPriceLineDto(string PartCode, string? PartName, decimal ReqQty,
    string? DeliveryFormCode = null, string? VINCode = null, string? Remark = null);
// #238: `Req_PartPrice_Save` gá»­i DealerCode + Description.
// #241: `ReqPartPriceNo` (trá»‘ng = táº¡o má»›i) + hai cá» cá»§a `Req_PartPrice_Save`.
//  â ï¸ `FlagIsCheck` báº­t kiá»ƒm "mĂ£ Ä‘Ă£ cĂ³ giĂ¡" khi giĂ¡ trá»‹ = **"N"** â€” tĂªn ngÆ°á»£c nghÄ©a, Ä‘Ăºng nguá»“n (:605).
record ReqPartPriceDto(List<ReqPartPriceLineDto>? Lines, string? DealerCode = null, string? Description = null,
    string? ReqPartPriceNo = null, string? FlagIsDelete = null, string? FlagIsCheck = null);
record ReqQuoteItemDto(string? PartCode, decimal QuotedPrice);
record ReqQuoteDto(List<ReqQuoteItemDto>? Quotes);
record CareMaceOsUpdateDto(string? Status = null, DateTime? ApointDate = null, DateTime? ContactDate = null,
    string? Remark = null, DateTime? MaceRecomentDate = null, string? CarID = null, string? CusID = null,
    string? MaceType = null, string? ROID = null);
record TstSendPartRowDto(string? PartID = null, string? VieName = null, decimal? VAT = null, string? Unit = null,
    string? PartTypeID = null, string? FlagInTST = null, decimal? MinQuantity = null);
record UploadNameCheckDto(string? FileName = null);
record WarrantyClaimCreateDto(string? ROID = null, string? RONo = null, string? DealerCode = null,
    string? ROWTypeCode = null, string? ROWTypeDtlCode = null, string? ROWTID = null,
    string? ErrorCodePN = null, string? ErrorCodeCD = null, string? PartIDError = null, string? Description = null);
record WarrantyItemStatusDto(string? WarrantyStatus = null, string? Note = null,
    string? ErrorCodePN = null, string? ErrorCodeCD = null);
record WarrantyClaimPutDto(string? CusName = null, string? CusAddress = null, string? CusTel = null,
    string? Description = null, string? HtcNote = null, string? PlateNo = null, string? Vin = null,
    string? ModelID = null, string? BatteryNo = null, string? SerialNo = null,
    DateTime? WarrantyRegistrationDate = null, DateTime? WarrantyExpiresDate = null, decimal? WarrantyKM = null);
record SmsResetPwdDto(string? PasswordNew = null);
record RoWarrantyRenewalDto(string? VIN = null, string? WrtReneCateCode = null, string? Remark = null, DateTime? WrtReneDate = null, string? FlagActive = null);
record WarrantyWorkSyncRowDto(string? ROWWorkCode = null, string? ROWWorkName = null, decimal? RatePrice = null,
    decimal? Price = null, decimal? VAT = null, string? Remark = null, string? FlagActive = null);
record ComplaintDiagErrorDto(string? ErrorCode = null, string? ErrorName = null, string? ErrorTypeCode = null, string? FlagActive = null, string? ErrorDesc = null, string? Remark = null);
record GroupRepairDto(string? GroupRNo, string? GroupRName, string? Note, string? IsActive, string? DealerCode = null, long? GroupRID = null, DateTime? CreatedDate = null, string? CreatedBy = null, DateTime? LogLUDateTime = null, string? LogLUBy = null);   // #356 rename khá»›p nguá»“n
record EngineerDto(string EngineerNo, string EngineerName, string? GroupRCode, string? Note, string? IsActive, string? IsEngineer, DateTime? StartWorkDate, DateTime? FinishWorkDate, string? DealerCode = null, long? GroupRID = null);   // #396 tĂªn trÆ°á»ng = Ser_Engineer   // #421 GroupRID
/// <summary>
/// 1 khĂ¡ch hĂ ng Ä‘Æ°á»£c chá»n vĂ o chiáº¿n dá»‹ch (lÆ°á»›i FrmCamp_CustomerList).
/// Nguá»“n Ä‘áº·t Status="2" (ChÆ°a liĂªn há»‡) cho má»i dĂ²ng má»›i thĂªm.
/// </summary>
record CampaignContactDto(string? PlateNo, string? CusName, string? Address,
    string? CusID = null, string? CarID = null, DateTime? DOB = null,
    string? TradeMarkCode = null, string? ModelName = null,
    string? Mobile = null, string? Email = null,
    // NgÆ°á»i liĂªn há»‡ thay máº·t khĂ¡ch
    string? ContName = null, string? ContTel = null, string? ContMobile = null, string? ContEmail = null,
    string? Remark = null);
record CampaignDto(string CamNo, string CamName, DateTime? StartDate, DateTime? FinishDate, string? Content, List<CampaignContactDto>? Contacts, string? DealerCode = null);   // #913 DealerCode
/// <summary>
/// Láº­p hoĂ¡ Ä‘Æ¡n dá»‹ch vá»¥ cho 1 lá»‡nh sá»­a chá»¯a (FrmInvoice).
/// Nguá»“n tĂ¡ch RIĂNG 2 loáº¡i chiáº¿t kháº¥u: <paramref name="AmountFromMC"/> (tá»« hĂ£ng) vĂ 
/// <paramref name="AmountDiscountOther"/> (khĂ¡c) â€” cĂ¡i sau báº¯t buá»™c lĂ  Sá» NGUYĂN >= 0.
/// </summary>
record ServiceInvoiceDto(string RONo, decimal VatPercent, decimal DiscountAmount, string? PaymentType,
    decimal AmountFromMC = 0,          // txtAmountDiscount â€” chiáº¿t kháº¥u tá»« hĂ£ng
    decimal AmountDiscountOther = 0,   // txtAmountDiscountOther â€” chiáº¿t kháº¥u khĂ¡c (sá»‘ nguyĂªn >= 0)
    decimal PointTotal = 0,            // txtPointTotal â€” tá»•ng Ä‘iá»ƒm tĂ­ch
    string? CardTypeExpect = null);    // txtCardTypeExpect â€” háº¡ng tháº» dá»± kiáº¿n sau tĂ­ch
record POCommandLineDto(string SpecCode, string? SpecDesc, string? ColorCode, string? PortCode, string? PlantCode, int Quantity, string? ModelCode = null, string? LCTemp = null, DateTime? LogLUDateTime = null, string? LogLUBy = null);
record POCommandDto(string? PoCmdCode, List<POCommandLineDto>? Lines, string? OrderMonth = null, string? ProductionMonth = null, string? ExpectedMonth = null, DateTime? CreatedDate = null, DateTime? LogLUDateTime = null, string? LogLUBy = null);
record PiLineDto(string SpecCode, string? ModelCode, string? ColorCode, string? PortCode, string? PlantCode, string? WorkOrderNo, int Quantity, decimal UnitPrice, string? LCTemp, string? FlagDelete, string? FlagAutoPL);
record UncContentDto(string? DealerCode, string? PaymentType, string? PaymentNo, string? GuaranteeType, List<string>? CarIds);   // #B79 - dau vao la BANG Input_CarId cua nguon
record CarUpdateFlagsDto(string? CarCancelRemark, string? FlagMapVIN, string? FlagEarlyCancel, string? FlagCarDeliveryOrder, string? FlagTestCar);   // #B80
record DlrContractHeaderSaveDto(string? FlagIsDelete, DateTime? ContractDate, string? CustomerCode, string? TransactorCode, string? DealerCode, string? DealerCodeBuyer, string? DlrContractNoUser, string? SalesType, string? SMCode, string? BankCode);   // #B83
record GrtClaimExtGenAutoCarDto(string? CarId, string? VIN, string? DealerCode, string? BankCode, string? GuaranteeNo);   // #B86
record GrtClaimExtGenAutoDto(int NumberOfGuaranteeExt, string? Remark, string? FlagisHTC, List<GrtClaimExtGenAutoCarDto>? Cars);   // #B86
record CarSpecUpdateCheckDto(string? SpecCode, string? FlagInvoiceFactory);   // #B87 - chi kiem, khong ghi
record MstZoneToggleDto(string? FlagActive);   // #B89 - Mst_Zone_Update chi doi duoc FlagActive
record PdiDtlRepairDto(string? PDINo, string? VIN, string? FlagRepair, string? RepairRemark);   // #B95
// #B99 â€” KHĂ”NG cĂ³ `FlagActive`: biz Tá»° SUY tá»« `SMStatus` (xem khá»‘i chĂº thĂ­ch cá»§a endpoint).
record TcgInvoiceHddtDeleteDto(string? DeleteReason, string? AttachedDelFileBase64, string? AttachedDelFileName, string? Email, DateTime? DeleteDTime);   // #B117
record HtcInvoiceHddtDeleteDto(string? FlagisHTC, string? DeleteReason, string? AttachedDelFileBase64, string? AttachedDelFileName, string? Email, DateTime? DeleteDTime);   // #B118
record AutoMapVinStorageRateRowDto(string? StorageCode, string? ModelCode, string? SpecCode, string? ColorExtCode, decimal? MBVal, decimal? MTVal, decimal? MNVal);   // #B138
record AutoMapVinStorageRateSaveDto(string? FlagIsDelete, List<AutoMapVinStorageRateRowDto>? Rows);   // #B138
record AutoMapVinDistSumRateRowDto(string? ModelCode, string? SpecCode, string? ColorExtCode, decimal? MBVal, decimal? MTVal, decimal? MNVal);   // #B141
record AutoMapVinDistSumRateSaveDto(string? FlagIsDelete, List<AutoMapVinDistSumRateRowDto>? Rows);   // #B141
record ConfigMapVinInputRowDto(string? DCPType, decimal? ValPmtDepositPercentFrom, decimal? ValPmtDepositPercentTo, string? FlagIsExistGuarantee);   // #B142-B144
record ConfigMapVinInputAddDto(string? CfgATMVIpCode, string? ModelCode, DateTime? EffDateStart, List<ConfigMapVinInputRowDto>? Rows);   // #B143
record ConfigMapVinInputUpdateDto(List<ConfigMapVinInputRowDto>? Rows);   // #B144
record AutoMapVinBoSaveDto(string? ATMVNo, string? ATMVType);   // #B145
record DealerInvThresholdUpdDto(int? Qty, string? FlagActive);   // #B149
record MngRateTonKhoBanHangRowDto(string? DealerCode, string? ModelCode, decimal? NguongBH, string? Remark, DateTime? CreatedDate = null, string? CreatedBy = null);   // #B152 & #Round129 Â§12
record MngRateTonKhoBanHangSaveDto(string? FlagIsDelete, List<MngRateTonKhoBanHangRowDto>? Rows);   // #B152
record AmplitudeApprOrdRowDto(string? DealerCode, string? ModelCode, decimal? AmplitudeOrdMax, decimal? AmplitudePlanMax);   // #B154
record AmplitudeApprOrdSaveDto(string? FlagIsDelete, List<AmplitudeApprOrdRowDto>? Rows);   // #B154
record MapVinSupplyDistSumUpdDto(string? SPDBSName, string? FlagActive);   // #B157
record BankDealerCreateDto(string? DealerCode, string? BankCode, string? FlagBankGrt, string? FlagBankPmt, string? FlagActive, string? Remark,
    string? BankBranchCode = null, string? BankBranchName = null, string? CreditContractNo = null, DateTime? CreditContractDate = null, decimal? CreditAmount = null,
    DateTime? CreatedDate = null, string? CreatedBy = null, DateTime? LogLUDateTime = null, string? LogLUBy = null);   // #B162 + #388 _Create_20230922 + #Round142 Â§12
record BankDealerUpdDto(string? FlagBankGrt, string? FlagBankPmt, string? FlagActive, string? Remark,
    string? BankBranchCode = null, string? BankBranchName = null, string? CreditContractNo = null, DateTime? CreditContractDate = null, decimal? CreditAmount = null,
    DateTime? CreatedDate = null, string? CreatedBy = null, DateTime? LogLUDateTime = null, string? LogLUBy = null);   // #B163 + #388 _Update_20230922 + #Round142 Â§12
record CommonSaveTableDto(string? DbTableName, string? DsTableName);   // #B165
record CommonSaveMasterDto(List<CommonSaveTableDto>? Tables);   // #B165
record CarAllocationValidateDto(decimal? MBPercent, decimal? MTPercent, decimal? MNPercent);   // #B166
record GpsErrorTypeDto(string? GPSErrorType, string? GPSErrorTypeName, string? FlagActive, DateTime? CreatedDate = null, string? CreatedBy = null, DateTime? LogLUDateTime = null, string? LogLUBy = null);   // #Round141
record PortTypeRowDto(string? PortType, string? PortTypeName, string? Status);   // #B167
record PortTypeDto(string? PortType, string? PortTypeName, string? Status, DateTime? CreatedDate = null, string? CreatedBy = null, DateTime? LogLUDateTime = null, string? LogLUBy = null);   // #Round141
record PortTypeSaveDto(List<PortTypeRowDto>? Rows);   // #B167
record SalesOrderTypeRowDto(string? SOType, string? SOTypeName, string? Status);   // #B168
record SalesOrderTypeDto(string? SOType, string? SOTypeName, string? Status, DateTime? CreatedDate = null, string? CreatedBy = null, DateTime? LogLUDateTime = null, string? LogLUBy = null);   // #Round141
record SalesOrderTypeSaveDto(List<SalesOrderTypeRowDto>? Rows);   // #B168
record InsuranceFeeRowDto(string? InsuranceContractNo, decimal? InsurancePercent, DateTime? EffStartDate, string? FlagActive);   // #B171
record InsuranceFeeSaveDto(string? FlagIsDelete, List<InsuranceFeeRowDto>? Rows);   // #B171
record InsCompanyHtcRowDto(string? InsCompanyCode, string? InsCompanyName, string? FlagActive, string? Remark);   // #B172-B174
record InsCompanyHtcSaveDto(List<InsCompanyHtcRowDto>? Rows);   // #B172-B174
record InsTypeHtcRowDto(string? InsCompanyCode, string? InsTypeCode, DateTime? EffectiveDate, string? InsTypeName, decimal? Rate, string? FlagActive, string? Remark);   // #B175-B177
record InsTypeHtcSaveDto(List<InsTypeHtcRowDto>? Rows);   // #B175-B177
record CarDrvTestHtcDto(string? DrvTestPlateNo, string? DrvTestVIN, string? DealerCode, string? ModelCode, string? SpecCode, string? ColorCode, string? DrvTestEngineNo, string? FlagActive, string? Remark, string? ClaimNoSupport, string? CarDrvTestGPS, string? Price, string? AmountSupport1, string? AmountSupport2, DateTime? DateSupport1, DateTime? DateSupport2);   // #B178-B180
record TcfBankStatementQueryDto(List<string>? PaymentNos, string? TypeApprAuto, string? DateTimeFrom, string? DateTimeTo);   // #B123
record VinCloseBoxDto(string? LoaiThung, string? ActualSpec, string? SerialNo, DateTime? InspectionDate);   // #B112
record VinProfileUpdDto(string? VIN, DateTime? MortageStartDate, DateTime? MortageEndDate, string? StatusMortageEnd, DateTime? DRFullDocDate, string? CQNo, string? CONo, string? MortageBankCode, DateTime? RedeemDate);   // #B110
record VinInvoiceTransferredDto(string? VIN, string? InvoiceNoTransferred, DateTime? InvoiceTransferredDate);   // #B109
record VatModelInvoiceDto(string? ModelCode, string? FlagTCGInvoice);
record OsDealDetailConfirmWarrantyDto(string? DealNo, string? CarId, DateTime? CusConfirmedWarrantyDate);   // #B104
record SalesManUpdateStatusDto(string? SMHyundaiCode, string? SMStatus, DateTime? SMStartDate, DateTime? SMEndDate, string? SMReason, string? SMDesc);   // #B100 - KHONG co FlagActive: biz suy tu SMStatus
record SalesManViolateUpdateDto(DateTime? ViolateDateStart, DateTime? ViolateDateEnd, string? Remark);   // #5836
record SalesManCreateMultiDto(string? SMCode, string? DealerCode, string? SMName, string? SMGender,
    DateTime? SMDateOfBirth, string? SMPhoneNo, string? SMEmail, string? SMAddress, string? ProvinceCode,
    string? QualificationCode, string? SMSpecialized, string? SMYearExperence, DateTime? SMStartDate,
    DateTime? SMEndDate, string? DepartmentCode, string? SMPosition, string? SMType, string? CertificateCode,
    string? WebsiteLink, string? FacebookLink, string? FanpageLink, string? GroupLink, string? ZaloLink,
    string? SMHyundaiCode, string? IdentityCardNo, string? SMPostionCode, string? SMStatus);
record PiDto(string? RefNo, DateTime? ProductionMonth, DateTime? OrderMonth, DateTime? ExpectedMonth, List<PiLineDto>? Lines);
record LcDto(string LCNo, string ContractNo, string BankName, decimal Amount, DateTime? OpenDate, DateTime? ExpiryDate);
record TkhqPLDto(string PackingListNo, DateTime? ShippingDateEnd);
record TkhqDto(string DeclarationNo, string ContractNo, string? PortCode, DateTime? OpenDate, string? Remark, List<TkhqPLDto>? PLs);
record DeliveryOrderCarDto(string Vin, string? ModelCode, string? ColorCode, string? StorageCode, DateTime? DeliveryExpectDate, string? DeliveryVIN = null, DateTime? TransportMinutesExpectedDate = null, string? ConfirmRemark = null, string? DlrCtrNo = null, string? DealerCode = null, string? DealerName = null, decimal? PaymentPercent = null, decimal? GrtPercent = null, string? BankGrtNo = null, decimal? UnitPriceActual = null);
record DeliveryOrderDto(string DealerCode, List<DeliveryOrderCarDto>? Cars, string? DealerName = null, DateTime? ApprovedDate = null, string? ApprovedBy = null, DateTime? LogLUDateTime = null, string? LogLUBy = null);
record DoCreateAutoDto(string? D4CDONo, string? D4CDOType, string? TransportCompanyName = null, string? TransportCompanyPhoneNo = null, string? TransportCompanyFaxNo = null);
record DoEditDatesDto(List<DoEditDateRowDto>? Lines);
// Duyá»‡t lá»‡nh giao: nguá»“n dĂ¹ng Má»˜T hĂ m cho cáº£ duyá»‡t vĂ  khĂ´ng-duyá»‡t (cá» `bApprove`).
record DoApproveDto(bool Approve = true, string? Reason = null);
record DoCarUpdateDto(DateTime? DeliveryOutDate, string? DeliveryRemark);
record DoEditDateRowDto(string? Vin, DateTime? DeliveryStartDate, DateTime? DeliveryEndDate, DateTime? DeliveryOutDate);
record DocReqCarDto(string Vin, string? ModelCode, string? ColorCode, string? EngineNo, decimal AmountTotal, string? DealerCode = null, DateTime? LogLUDateTime = null, string? LogLUBy = null, string? DealerCodeInvoice = null, string? DRListCode = null, DateTime? ReceivedDateInvoice = null, string? CarId = null, DateTime? DeliveryStartDate = null, DateTime? DeliveryEndDate = null, string? ConfirmStatus = null, DateTime? DODeliveryEndDate = null, decimal? AmountNeg = null, string? DRTCGDtlStatus = null, string? DRTCGListCode = null, string? DealerCodeRecieve = null, string? DealerNameRecieve = null, string? ReqIVNo = null, string? TCGInvoiceNo = null, string? HTCInvoiceCode = null, string? TCGInvoiceCode = null, string? BankCode = null, string? InvoiceNoFactory = null, DateTime? HTCInvoiceDate = null, string? FlagMortageEndDate = null, string? BankApprStatus = null, DateTime? BankApprDTime = null, string? BankApprBy = null, string? DeclarationNo = null, DateTime? CODate = null, DateTime? DRFullDocDate = null, string? DocumentsStatus = null, DateTime? CustomsClearanceDate = null, string? HTCInvoiceNo = null, string? TransportMinutesNo = null, DateTime? CDODDeliveryEndDate = null, string? Description = null, decimal? UnitPriceActual = null, string? SoCode = null, string? ColorNameVN = null, string? ModelName = null, string? RequestNo = null);
record DocReqDto(string DealerCode, List<DocReqCarDto>? Cars, string? TypeCRR = null, string? Remark = null, string? DRTCGListCode = null, string? DRTCGListStatus = null, DateTime? TCGInvoiceDate = null, DateTime? LoanSupportDateEnd = null, string? LetterRepresentationNo = null, DateTime? LetterRepresentationDate = null, int? LoanSupportDay = null);
record DocReqCarActionDto(string? Remark);
record DocReqSupportRowDto(string? Vin, DateTime? LetterRepresentationDate, string? LetterRepresentationNo, int? LoanSupportDay);
record DocReqSupportDto(List<DocReqSupportRowDto>? Rows);
record CarDocRequestCarDto(string CarId, string? Remark, DateTime? DeliveryStartDate, string? CarDocReqTypeCRR = null, string? DealerCodeInvoice = null, string? DRListCode = null, DateTime? ReceivedDateInvoice = null);
record CarDocRequestDto(string? DealerCode, string ReceivedPerson, string ReceivedAddress, List<CarDocRequestCarDto>? Cars, string? TypeCRR);
// #B39 â€” DTO 1:1 voi CancelCDRDetail(strDRListCode, List<string> lstVin) + Remark cua alColumnEffective
record CdrCancelDto(List<string>? Vins, string? Remark);
record PackingListVinDto(string Vin, string? CrateType, DateTime? CreatedDate = null, string? CreatedBy = null, DateTime? LogLUDateTime = null, string? LogLUBy = null);
record StorageTransactionDto(string? Vin, string? RefNo, string? RefType, string? StorageCode, string? StorageCodeTo, DateTime? DTimeFrom, DateTime? DTimeTo, string? Remark);
record PackingListStorageDto(string? Vin, DateTime? StoreDate, string? StorageCodeCurrent);
record PackingListDto(string LcNo, string? PortCode, string? PLType, DateTime? ShippingDateStart, DateTime? ShippingDateEndExpected, List<PackingListVinDto>? Vins, string? DeclarationNo = null, DateTime? CreatedDate = null, string? CreatedBy = null, DateTime? LogLUDateTime = null, string? LogLUBy = null);
record CtTkhqDto(string DeclarationNo, DateTime? OpenDate, string? PortCode, string? Remark, List<string>? Vins, DateTime? CreatedDate = null, string? CreatedBy = null, DateTime? LogLUDateTime = null, string? LogLUBy = null, DateTime? TaxPaymentDate = null);
record CtTkhqTaxRowDto(string? DeclarationNo, DateTime? TaxPaymentDate);
record CtTkhqTaxDto(List<CtTkhqTaxRowDto>? Rows);
record CtTkhqDeleteDto(List<string>? DeclarationNos);
record SalesOrderLineDto(string ModelCode, string? SpecCode, string? ContractType, string? YearProduction, int RequestedQuantity, DateTime? RequestedDate, decimal UnitPrice, string? RemarkDL, string? ColorCode = null, string? CarId = null, DateTime? CreatedDate = null, string? CreatedBy = null, DateTime? LogLUDateTime = null, string? LogLUBy = null);
record SoEditDatesDto(List<SoEditDateRowDto>? Lines);
record SoEditDateRowDto(string? SOCode, DateTime? ApprovedDate, DateTime? DepositDutyEndDate, DateTime? GrtEndDate, DateTime? CarDueDate, DateTime? ApprovedDate2 = null);   // #B365 Â§12
record SalesOrderDto(string DealerCode, string? OrderType, string? PayType, string? SORCode, List<SalesOrderLineDto>? Lines, DateTime? OrderMonth = null, DateTime? ApprovedDate2 = null, string? FlagPmtDelayDone = null, decimal? PenalizeActual = null, DateTime? ApprovedDateOld = null, DateTime? DepositDutyEndDateOld = null, DateTime? GrtEndDateOld = null, DateTime? CarDueDateOld = null, DateTime? UpdDTime = null, string? UpdBy = null, DateTime? CreatedDate = null, string? CreatedBy = null, DateTime? ApprovedDate1 = null, string? ApprovedBy2 = null);
record SoApprove1Dto(string? SalesPolicy, DateTime? ExpectedMonth, DateTime? ProductionMonth, DateTime? LatestDeliveryDate, string? SPCode = null, List<SoApprove1LineDto>? Lines = null);
// DĂ²ng duyá»‡t cáº¥p 1 do ngÆ°á»i duyá»‡t nháº­p â€” nguá»“n Ä‘á»‘i chiáº¿u theo khoĂ¡ SpecCode/ModelCode/ColorCode.
record SoApprove1LineDto(string? ModelCode, string? SpecCode, string? ColorCode, int ApprovedQuantity, DateTime? ApprovedDate, decimal UnitPriceInit, string? Remark);
record SoRejectDto(string? Reason);
// #B43 â€” DTO 1:1 voi So.FlagPmtDelayDone ma form gui (chi "0"/"1")
record SoFlagDoneDto(string? SOCode, string? FlagPmtDelayDone);
record InsReqVinRow(string Vin, string RefOrdType, string? RefOrdNo, string? DtlStatus, DateTime? CreatedAt, string? LocationFrom, string? LocationTo);
record Dms40ApproveDto(string? RuleType);
record SoRenameDto(string? NewSoCode);
record DealerDealCarDto(string CarId, string? CusInvoiceNo, DateTime? CusInvoiceDate, decimal PriceAFVAT, DateTime? LogLUDateTime = null, string? LogLUBy = null, string? OS_HDDT_InvoiceLink = null, string? OS_HDDT_InvoiceCode = null, DateTime? CreatedDate = null, string? CreatedBy = null);
record DealerDealDto(string DealerCode, string? DealNoUser, string CustomerCodeBuyer, string? CustomerCodeDriver, string? CustomerCodeHolder, string? DlrContractNo, string SalesType, string? FlagPDI, string? ReasonNotPDI, List<DealerDealCarDto>? Cars, string? BankCode = null, string? BankName = null, string? PmtType = null, DateTime? CreatedDate = null);
record DealToDealerDto(string DealerCode, string DealerCodeBuyer, string? DealNoUser, string? SalesManCode, List<DealerDealCarDto>? Cars);
record EditDealKhgdDto(List<EditDealKhgdRowDto>? Rows);
record EditDealSalesTypeRowDto(string? DealNo, string? SalesType);
record EditDealSalesTypeDto(List<EditDealSalesTypeRowDto>? Rows);
record EditDealPlateNoRowDto(string? DealNo, string? CarId, string? PlateNo);
record EditDealPlateNoDto(List<EditDealPlateNoRowDto>? Rows);
record EditDealCtmCareRowDto(string? DealNo, string? CtmCareFlag);
record VerifyCtmCareDto(string? Remark = null);
record EditDealCtmCareDto(List<EditDealCtmCareRowDto>? Rows);
record EditDealKhgdRowDto(string? DealNo, string? CustomerCodeBuyer, string? CustomerCodeHolder, string? CustomerCodeDriver);
record DlrPdiItemDto(string RONo, DateTime? ROCreatedDate, string? ROStatus);
/// <summary>#B15: yĂªu cáº§u PDI cá»§a Ä‘áº¡i lĂ½ â€” dĂ²ng khoĂ¡ theo **VIN** (nguá»“n), kĂ¨m há»£p Ä‘á»“ng + xe há»£p Ä‘á»“ng.
/// `Items`(RONo) giá»¯ láº¡i cho tÆ°Æ¡ng thĂ­ch ngÆ°á»£c nhÆ°ng KHĂ”NG cĂ²n lĂ  khoĂ¡; nguá»“n Ä‘á»ƒ RONo NULL lĂºc táº¡o.</summary>
record DlrPdiRequestDto(string DealerCode, List<DlrPdiItemDto>? Items = null, List<DlrPdiCarDto>? Cars = null, List<DlrPdiCarDto>? Details = null, string? FlagAccessory = null, string? Remark = null, string? Remarks = null, DateTime? RequestDate = null, DateTime? CreatedDate = null, string? CreatedBy = null);
record DlrPdiCarDto(string? VIN, string? DlrContractNo = null, string? CtrCarId = null, string? RONo = null, DateTime? ROCreatedDate = null, DateTime? ROFinishedDate = null, string? DealNo = null, DateTime? DealDate = null, string? SalesType = null, string? DealerCode = null, string? FlagDealNo = null, string? FlagDlrContractNo = null, DateTime? CreatedDate = null, string? CreatedBy = null, string? ModelCode = null, string? SpecCode = null, string? ColorCode = null);
record DlrPdiApproveDto(string? Remark);
record DealerCustomerDto(string? CustomerCode, string? DealerCode, string CusTypeCode, string? CusBaseCode, string FullName, string? FullNameEN, string Address, string PhoneNo, string? Email, string? TaxCode, string? ProvinceCode, string? DistrictCode, string? IDCardNo, string? IDCardType, string? Gender, DateTime? DateOfBirth, string? RepresentName, string? Position, string? CusAccountBank, DateTime? CreatedDate = null, DateTime? LogLUDateTime = null, string? LogLUBy = null);
// #124: sá»­a KH Ä‘áº¡i lĂ½. IDCardType/IDCardNo chá»‰ ghi khi KHĂ”NG rá»—ng, Ä‘Ăºng nhÆ° nguá»“n.
record DealerCustomerUpdateDto(string? CustomerCode, string? FullName, string? FullNameEN, string? Gender, string? Address, string? PhoneNo, string? TaxCode, string? ProvinceCode, string? DistrictCode, string? CusBaseCode, DateTime? DateOfBirth, string? Email, string? RepresentName, string? Position, string? CusAccountBank, string? IDCardType, string? IDCardNo);
// Kháº£o sĂ¡t bĂ¡n láº»: 29 cĂ¢u cá»™t rá»i, Ä‘Ăºng schema nguá»“n. SurveyDateTime do server Ä‘áº·t, khĂ´ng nháº­n tá»« client.
record DlsDealSurveyDto(string? DealNo, string? Note, DateTime? ContactDate, string? Survey1, string? Survey2, string? Survey3, string? Survey4, string? Survey5, string? Survey6, string? Survey7, string? Survey8, string? Survey9, string? Survey10, string? Survey11, string? Survey12, string? Survey13, string? Survey14, string? Survey15, string? Survey16, string? Survey17, string? Survey18, string? Survey19, string? Survey20, string? Survey21, string? Survey22, string? Survey23, string? Survey24, string? Survey25, string? Survey26, string? Survey27, string? Survey28, string? Survey29);
record DlsVinSurveyDto(string? VIN, string? Note, DateTime? ContactDate, string? SurveyGmail, string? Survey1, string? Survey2, string? Survey3, string? Survey4, string? Survey5, string? Survey6, string? Survey7, string? Survey8, string? Survey9, string? Survey10, string? Survey11, string? Survey12, string? Survey13, string? Survey14, string? Survey15, string? Survey16, string? Survey17, string? Survey18, string? Survey19, string? Survey20, string? Survey21, string? Survey22, string? Survey23, string? Survey24, string? Survey25, string? Survey26, string? Survey27, string? Survey28, string? Survey29, string? SurveyPosition);
// Phiáº¿u thanh toĂ¡n Ä‘áº¡i lĂ½: dĂ²ng ná»‘i vá» Ä‘áº§u báº±ng Sá» phiáº¿u (PaymentNo), khĂ´ng pháº£i khoĂ¡ ná»™i bá»™.
record PmtPaymentRowDto(string? CarId, string? GuaranteeNo, string? DlrCtrNo, decimal? Amount, string? PMGBankCode = null);
record PmtPaymentCreateDto(string? PaymentNo, string? DealerCode, string? PaymentType, string? BankCodeSend, string? BankCodeReceive, string? BankPaymentNo, string? BankAccountSend, string? BankAccountReceive, decimal? TotalAmount, string? Funds, string? BankLending, List<PmtPaymentRowDto>? Details, string? Remark = null, string? TransferType = null, decimal? LoanPeriod = null, decimal? InterestRate = null, string? PaymentType_TTCORTTBL = null);
// Tá»“n kho tá»‘i thiá»ƒu: nguá»“n nháº­n Báº¢NG nhiá»u dĂ²ng á»Ÿ lá»‡nh táº¡o (CreateMulti).
record MinInventoryRowDto(string? SpecCode, string? ModelCode, decimal? QtyInv, string? FlagActive, DateTime? CreatedDate = null, string? CreatedBy = null, DateTime? LogLUDateTime = null, string? LogLUBy = null);
record MinInventoryCreateDto(List<MinInventoryRowDto>? Rows);
record MinInventoryKeyDto(string? SpecCode);
// Lá»‹ch lĂ m viá»‡c: ResetYear khai giĂ¡ trá»‹ cho Tá»ªNG THá»¨ rá»“i tráº£i ra cáº£ nÄƒm.
record CalendarResetYearDto(string? CalendarType, int? Year, string? Monday, string? Tuesday, string? Wednesday, string? Thursday, string? Friday, string? Saturday, string? Sunday);
record CalendarUpdateDto(string? CalendarType, DateTime? Date, string? StatusValue);
// Ba báº£ng file Ä‘Ă­nh kĂ¨m â€” khoĂ¡ dĂ²ng Ä‘á»u lĂ  cáº·p (Sá»‘Chá»©ngTá»«, FileIndex), nhÆ°ng TIá»€N Tá» Cá»˜T khĂ¡c nhau.
record DealAttachRowDto(int? FileIndex, string? FilePath, string? FileName, string? FileType, string? Remark);
record DealAttachSaveDto(string? DealNo, List<DealAttachRowDto>? Files);
record GuaranteeAttachRowDto(int? FileIndex, string? FilePath, string? FileName, long? FileSizeInBytes, string? Remark);
record GuaranteeAttachSaveDto(string? GuaranteeNo, List<GuaranteeAttachRowDto>? Files);
// FlagPush KHĂ”NG nháº­n tá»« client: nguá»“n Ă©p "1" cho má»i dĂ²ng.
record BankingTransAttachRowDto(int? FileIndex, string? FileType, string? FilePath, string? FileName, string? FlagDlrCtr);
record BankingTransAttachSaveDto(string? RQ_BankingTransNo, List<BankingTransAttachRowDto>? Files);
// Cho NVBH nghá»‰ viá»‡c: lĂ½ do/ngĂ y nghá»‰ lĂ  dá»¯ liá»‡u Má»I, pháº§n há»“ sÆ¡ do server chá»¥p láº¡i.
record SalesManInactivateDto(string? SMCode, string? IdentityCardNo, DateTime? SMStartDate, DateTime? SMEndDate, string? SMReason, string? SMDesc);
// Káº¿ hoáº¡ch SX theo ngĂ y: dĂ²ng cĂ³ QtyPlan = 0 sáº½ bá»‹ Bá» QUA, Ä‘Ăºng nhÆ° nguá»“n.
record WoScheduleDateRowDto(string? WorkOrderNo, string? SpecCode, string? ModelCode, string? ColorCode, DateTime? PlanDate, decimal? QtyPlan);
record WoScheduleDateAddDto(List<WoScheduleDateRowDto>? Rows);
// Thiáº¿t bá»‹ kĂ¨m hoĂ¡ Ä‘Æ¡n: SpecCode lÆ°u vĂ o DB láº¥y tá»« ActualSpec (spec THá»°C Táº¾ cá»§a xe).
record InvoiceDeviceRowDto(string? VIN, string? ActualSpec, string? DeviceTypeCode, string? DeviceCode, DateTime? EffectiveDate);
record InvoiceDeviceSaveDto(string? HTCInvoiceCode, List<InvoiceDeviceRowDto>? Rows);
// Háº¡ng má»¥c gĂ³i báº£o dÆ°á»¡ng â€” khoĂ¡ cáº·p (MtnTkCode, MtnTkItemCode).
record MaintainTaskItemDto(
    string? MtnTkCode,
    string? MtnTkItemCode,
    string? MtnTkItemName,
    int? ViewIdx = null,
    string? FlagActive = null,
    DateTime? CreatedDate = null,
    string? CreatedBy = null,
    DateTime? LogLUDateTime = null,
    string? LogLUBy = null);   // #Round161 Â§12
record MaintainTaskItemKeyDto(string? MtnTkCode, string? MtnTkItemCode);
// Ká»³ bĂ¡o cĂ¡o KH bĂ¡n láº»: PlanTimes do server tá»± tÄƒng, KHĂ”NG nháº­n tá»« client.
record SettingRptPlanRetailDto(string? PlanMonth, DateTime? ReportDate);
// Phiáº¿u huá»· HÄ bĂ¡n láº»: Dtl gá»™p nhĂ³m theo model, Cars huá»· á»Ÿ má»©c Tá»ªNG XE (CtrCarId cá»§a HÄ gá»‘c).
record DlrCancelDtlDto(string? DlrContractNo, string? SpecCode, string? ModelCode, string? ColorCode, string? ContractUpdateType, decimal? Qty, string? Remark);
record DlrCancelCarDto(string? DlrContractNo, string? SpecCode, string? ModelCode, string? ColorCode, string? CtrCarId, DateTime? DlvExpectedDate, string? CtrCType, string? CtrCTDNo, string? Remark);
record DlrContractCancelSaveDto(string? ContractCNo, string? DealerCode, string? Remark, List<DlrCancelDtlDto>? Details, List<DlrCancelCarDto>? Cars);
record DlrContractCancelMultiDto(List<string>? ContractCNos);
record DlrContractLineDto(string ModelCode, string? SpecCode, string? ColorCode, int Qty, DateTime? DlvExpectedDate, decimal Price, decimal VAT, decimal? UnitPrice = null, string? ProductionYear = null, string? OriginCar = null, decimal? TotalMoney = null, string? SeatNum = null, DateTime? CreatedDate = null, string? CreatedBy = null);
record DlrContractDto(string? DealerCode, string DlrContractNoUser, string SalesManCode, string SalesType, string? CustomerCode, string CustomerName, string IDCardNo, string IDCardType, DateTime? DateOfBirth, DateTime? SignDate, string? BankCode, List<DlrContractLineDto>? Lines,
    // #348: nguoi giao dich â€” KHAC SalesManCode (nhan vien ban).
    string? TransactorCode = null,
    // Round 101 Â§12: SMCode
    string? SMCode = null,
    // Round 102 Â§12: DlrNote
    string? DlrNote = null,
    // Round 110 Â§12: Remark, DlrDirectorName, DlrPosition, CusAccountBank
    string? Remark = null,
    string? DlrDirectorName = null,
    string? DlrPosition = null,
    string? CusAccountBank = null,
    DateTime? ApprovedDate = null,
    string? ApprovedBy = null,
    DateTime? CreatedDate = null,
    decimal? TotalAmount = null);
// #348: sua hop dong => tang phien ban. Truong rong = GIU NGUYEN.
record DlrContractAmendDto(string? BankCode = null, string? SalesType = null,
    string? SalesManCode = null, string? TransactorCode = null);
// Nguá»“n xĂ¡c nháº­n/huá»· HÄ bĂ¡n láº» THEO LĂ” (ApproveMulti/CancelMulti).
record DlrContractBatchDto(List<string>? ContractNos);
record DlrContractQtyRowDto(string? ModelCode, string? SpecCode, string? ColorCode, int UpdateQty);
record DlrContractQtyDto(List<DlrContractQtyRowDto>? Rows);
record CarDriverTestDto(string? DrvTestPlateNo = null, string? PlateNo = null, string? DealerCode = null, string? DrvTestVIN = null, string? Vin = null, string? DrvTestEngineNo = null, string? ModelCode = null, string? SpecCode = null, string? ColorCode = null, string? Remark = null, string? FlagActive = null, string? CarDrvTestGPS = null, decimal Price = 0, decimal AmountSupport1 = 0, DateTime? DateSupport1 = null, decimal AmountSupport2 = 0, DateTime? DateSupport2 = null, string? ClaimNoSupport = null, DateTime? CreatedDate = null, string? CreatedBy = null, DateTime? LogLUDateTime = null, string? LogLUBy = null);
record StoFMaintainCarDto(string VIN, string? MtnTp, string? ModelCode, string? UserCodeMtn, string? StorageCodeInit, string? StorageCodeCurrent, string? MtnStatusMain, string? Remark);
record StoFMaintainDto(string MtnType, List<StoFMaintainCarDto>? Cars);
/// <summary>#B07: tham sá»‘ chung cho cĂ¡c bÆ°á»›c duyá»‡t phiáº¿u báº£o trĂ¬ (nguá»“n cho sá»­a `Remark` á»Ÿ cáº£ 2 bÆ°á»›c duyá»‡t).</summary>
record StoFMaintainStepDto(string? Remark);
/// <summary>#B07: má»™t dĂ²ng káº¿t quáº£ Ä‘Ă¡nh giĂ¡ báº£o trĂ¬ (`StoF_Maintain_SaveEval_New20181115`).</summary>
record StoFMaintainEvalLineDto(string? VIN, string? BeforeMtnStatusMain, string? AfterMtnStatusMain, string? UserCodeMtn, decimal? MapLatitude, decimal? MapLongitude, string? Remark);
record StoFMaintainEvalDto(List<StoFMaintainEvalLineDto>? Lines);
record SalesPolicyLineDto(string? DealerCode, string? YearOfManufacture, decimal AmountSupport, string? Remark);
record SalesPolicyDto(string SPNo, string? SPSRType, string? SPSRRoot, string? FormBusinessSupportCode, DateTime? StartDate, DateTime? EndDate, string? FlagMstValid, string? Remark, string? FilePath, List<SalesPolicyLineDto>? Details);
record SalesPolicyCancelDto(List<string>? SPSRCodes);
record MstPolicyExpenseTypeDto(
    string PolicyExpenypeNo, string? DLCode, string Expenype, string? ExpenypeNameActual,
    string? FlagPoint, string? FlagPointRank, decimal AmountRate, decimal? MaxRankReviewPoint,
    decimal? MaxAccumulationPoint, string? Remark, string? FlagActive,
    DateTime? CreatedDate = null, string? CreatedBy = null, DateTime? LogLUDTime = null, string? LogLUBy = null);
record CarColorChangeDto(string CarId, string? DealerCode, string? ModelCode, string? SpecCode, string? ColorCodeOld, string ColorCodeNew, string? SOCode = null, string? ModelName = null, string? RootSpec = null, string? SpecDescription = null, string? ChangeBy = null);
record DeviceCarDto(string VIN, string? ModelCode, string? SpecCode, string? ColorCode, string DeviceTypeCode, string? InputInvoiceNo, DateTime? InputInvoiceDate);
record InvoiceSetupDto(string ModelCode, string? FlagInvoiceHTMV, string? FlagInvoiceTCG);
record InvoiceSetupItemDto(string? ModelCode, string? FlagInvoiceHTMV, string? FlagInvoiceTCG);
record InvoiceSetupMultiDto(List<InvoiceSetupItemDto>? Items);
record InvoiceSetupUpdateDto(string? FtColsUpd, string? FlagInvoiceHTMV = null, string? FlagInvoiceTCG = null);
record BankMortageDto(string VIN, string? CarId, string? SOCode, string? DealerCode, string? BankCode, string MortageBankCode, string? ModelCode, string? SpecCode, string? GuaranteeType, string? DeliveryRangeType, DateTime? MortageStartDate, DateTime? DlvStartDate, DateTime? DlvEndDate);
record BankGrtCarDto(string VIN, decimal GrtValue, decimal GrtPercent, decimal DiscountValue, decimal DiscountPercent, DateTime? DateStart, DateTime? DateWarning, DateTime? DateExpired, string? CarId = null, DateTime? TotalCompletedDate = null, int? DiscountDays = null, DateTime? DateRecieveGrtRoot = null, DateTime? OSODGrtEndDate = null, string? SOCode = null, string? DlrCtrNo = null, int? NumberOfDaysDeferredPayment = null, string? FlagDealerContractDMS40 = null, string? GrtClaimExtType = null, DateTime? GrtDateExpired = null, DateTime? GrtDateStart = null, DateTime? GrtDateEnd = null, DateTime? VHHTCInvoiceDate = null, DateTime? DateStartUpdateDTime = null, string? DCPType = null, string? DCPTypeName = null, DateTime? CreatedDate = null, string? CreatedBy = null);
record BankGrtDto(string DealerCode, string BankCode, string? BankGuaranteeNo, string? GuaranteeType, int? NumberOfDaysDeferredPayment, int Term, DateTime? DateOpen, DateTime? DateExpired, DateTime? DateEnd, string? Remark, List<BankGrtCarDto>? Cars, string? BankCodeMonitor = null, string? BankBUCode = null, string? TypeFee = null, int? NumberOfGuaranteeExt = null, DateTime? CreatedDate = null, string? CreatedBy = null);
record BankGrtCancelCarDto(string? Vin, string? CarId, string RemarkCancel);   // #30084 port PaymentGuaranteeDetailCancel_New20230306
record BankDoCarDto(string VIN, string? CarId, string? BankGrtNo, string? SpecCode, string? ColorCode, DateTime? DeliveryExpectedDate, DateTime? DeliveryOutDate, string? StorageCode = null, DateTime? DeliveryStartDate = null, DateTime? DeliveryEndDate = null, string? DeliveryRemark = null, string? ConfirmBy = null, string? DlrCtrNo = null);
record BankDoDto(string DealerCode, string? SOCode, List<BankDoCarDto>? Cars, string? BankCode = null, string? BankCodeMonitor = null, string? BankBUCode = null, string? GuaranteeType = null, string? DealerName = null, string? DeliveryAddress = null, DateTime? ApprovedDate = null, string? ApprovedBy = null, string? CreatedBy = null);
record BankDoConfirmDto(string? Remark);
record BankTmCarDto(string VIN, string? CarId, string? EngineNo, string? SOCode, string? GuaranteeNo, string? DlrCtrNo, string? ColorCode, string? DeliveryOrderNo = null, string? TransportReqNo = null, string? TransportMinutesDtlStatus = null);
record BankTmDto(string DealerCode, string? BankCode, string? BankCodeMonitor, List<BankTmCarDto>? Cars, string? DLApprBy = null, string? HTCAppr2By = null, DateTime? HTCCancelDateTime = null, string? HTCCancelBy = null, string? DLTransportMinutesStatus = null, string? HTCTransportMinutesStatus = null, string? FilePath = null);
record BankPmCarDto(string VIN, string? CarId, string? ModelCode, string? SpecCode, string? SOCode, string? ColorCode, decimal AmountAccum, decimal PercentAccum, decimal UnitPriceActual, decimal AmountCurrent, decimal PercentCurrent, string? GuaranteeNo, string? BankGuaranteeNo, string? DlrCtrNo, string? PMGBankCode = null, decimal? AmountTotal = null, decimal? PaymentTotalPercent = null);
record BankPmDto(string DealerCode, string BankCodeReceive, string? BankPaymentNo, string? BankCodeSend, string? BankAccountSend, string? BankAccountReceive, string? Funds, string? BankLending, string? Remark, List<BankPmCarDto>? Cars, string? TransferType = null, decimal? LoanPeriod = null, decimal? InterestRate = null, string? PaymentType_TTCORTTBL = null, string? BulkInfo = null, string? StatusMapTCF = null, string? NewAccountingRecordNo = null);
record VatInvoiceCarDto(string VIN, string? ModelCode, string? SpecCode, string? EngineNo, string? BrandName, string? CarType, string? InvoiceNoFactory, string? ProductionYear, decimal HTCUnitPrice, DateTime? CustomsClearanceDate, DateTime? InvoiceNoFactoryDate = null, string? ProductionMonth = null, decimal? HTCVAT = null, string? ActualSpec = null);
record VatInvoiceNoDto(string? HTCInvoiceNo, string? InvoiceIDCode, DateTime? HTCInvoiceDate);
record VatHddtDto(string? OS_HDDT_InvoiceCode, string? OS_HDDT_RefNo);
record VatInvoiceDto(string DealerCode, string InvoiceIDCode, decimal VAT, string? BankCode, string? SourceInvoiceName, string? SourceInvoiceCode, string? RefNo, string? InvoiceAdjType, string? RootHTCInvoiceNo, List<VatInvoiceCarDto>? Cars, string? OS_HDDT_RefNo = null, string? PaymentMethodCode = null, decimal ValGoodsNotTaxable = 0, decimal ValGoodsNotChargeTax = 0, decimal ValGoodsVAT5 = 0, decimal ValVAT5 = 0, decimal ValGoodsVAT10 = 0, decimal ValVAT10 = 0, decimal TotalValInvoice = 0, decimal TotalValVAT = 0, decimal TotalValPmt = 0, string? CurrencyCode = null, decimal CurrencyRate = 1, string? InvoiceIDType = null, string? FlagisHTC = null, DateTime? CreatedDate = null, string? CreatedBy = null);   // #348
record GrtClaimExtCarDto(string VIN, string? CarId, string? GuaranteeNo);
record GrtClaimExtDto(string DealerCode, int NumberOfGuaranteeExt, List<GrtClaimExtCarDto>? Cars, string? Remark = null, string? BankCode = null);
record GrtClaimExtSignDto(string FileName, string? Remark = null);
/// <summary>Huá»· cĂ´ng vÄƒn gia háº¡n â€” nguá»“n `Pmt_GrtClaimExt_Cancel` chá»‰ nháº­n `objGrtClaimExtNo` + `objRemark`.</summary>
record GrtClaimExtCancelDto(string? Remark = null);
record DlrContractPatchDto(string Field, string Value);
record DlvMinutesPatchDto(string Field, string Value);
/// <summary>Má»™t dĂ²ng lÆ°á»›i cá»§a FrmSupport_BBGN_UpdateProvinceAndDistrict: 1 VIN trong biĂªn báº£n + 4 cá»™t giĂ¡ trá»‹ má»›i.</summary>
record DlvMinutesBatchPatchLineDto(
    string? DlvMinutesNo, string? VIN,
    string? FProvinceCodeNew, string? FDistrictCodeNew,
    string? TProvinceCodeNew, string? TDistrictCodeNew);
record DlvMinutesBatchPatchDto(List<DlvMinutesBatchPatchLineDto>? Rows);
record ReqMortgageCarDto(string VIN, string? ModelCode, string? EngineNo, string? CQNo, string? CONo, string? DeclarationNo, DateTime? CODate, string? CarId = null, string? DealerCode = null, string? Remark = null, string? MMSDocReqIdx = null, string? OrderNoMnfPlMMS = null);
record ReqMortgageDto(string MortageBankCode, string? DealerCode, DateTime? MortageDate, List<ReqMortgageCarDto>? Cars, string? Remark = null);
record ReqMortgageDeleteCarsDto(List<string>? Vins);
record QcDocReqCarDto(string VIN, string? OrderNo, string? ModelCode, string? SpecCode, string? ColorCode, string? EngineNo, string? OriginNo, string? FGFormNo, string? QCNo, string? ClearanceFormNo, string? DocDeliverTypeCode,
    string? OrdMonth = null, string? SpecDescription = null, string? ColorNameVN = null, DateTime? FGFormDate = null, DateTime? IssueDate = null, DateTime? ClearanceFormDate = null, DateTime? PDIDate = null, string? FlagChangedFGFormNo = null);   // #5900
record QcDocReqDto(string? CreateBy, List<QcDocReqCarDto>? Cars, string? Remark = null);   // #372
record BankPmCtktDto(string NewAccountingRecordNo);
record BankPmInterestRowDto(string? PaymentNo, decimal? InterestRate, int? LoanPeriod);
record BankPmInterestDto(List<BankPmInterestRowDto>? Rows);
record PmConfirmEndDateDto(List<PmEndDateRowDto>? Lines);
record BankPmConfirmTcfRowDto(string? PaymentNo, string? AccountingRecordNo, DateTime? PaymentEndDate, string? TCF_RemarkTranfer,
    string? TCF_AutoId, string? TCF_BSInputNo, string? FlagDMS_TCF, string? TCF_MaGiaoDich);   // #332
record BankPmApproveTcfDto(string? AccountingRecordNo, DateTime? PaymentEndDate, string? TCF_RemarkTranfer,
    string? TCF_AutoId, string? TCF_BSInputNo, string? FlagDMS_TCF);   // #5832
/// <summary>đŸ”´ #342 Port 1:1 `myPmt_Guarantee_Upd_DateEnd_Discount_New20181119` (2010.HTC Biz.HTC.WH.cs:39804).
/// Vá»›i má»—i báº£o lĂ£nh liĂªn quan: tá»•ng thanh toĂ¡n tá»«ng xe = Î£ Pmt_PaymentDetail.Amount cá»§a phiáº¿u **PaymentStatus='F'**
/// (chá»‰ khi báº£o lĂ£nh A/F), ngĂ y = Max(PaymentEndDate); giĂ¡ trá»‹ cáº§n tráº£ cá»§a dĂ²ng = min(GuaranteeValue, Car_Car.UnitPriceActual)
/// (giĂ¡ xe NULL â‡’ láº¥y GuaranteeValue â€” Ä‘Ăºng nhĂ¡nh `else` cá»§a CASE nguá»“n). Báº£o lĂ£nh "táº¥t toĂ¡n" khi KHĂ”NG cĂ²n dĂ²ng
/// (A/F, FlagDtlDiscount='1') cĂ³ giĂ¡ trá»‹ cáº§n tráº£ > Ä‘Ă£ tráº£ â‡’ DateEnd_Discount = Max(ngĂ y) cá»§a cĂ¡c dĂ²ng Ä‘Ă³; ngÆ°á»£c láº¡i NULL.
/// MiniHTC: dĂ²ng BL khoĂ¡ theo VIN â‡’ ná»‘i sang CarId/UnitPriceActual qua `CarVinMasters`.</summary>
/// <summary>đŸ”´ #344 Port 1:1 PostCheck `myPmt_Payment_CheckTotalValue` (2010.HTC BizHTC.Payment.cs:2247) â€” gá»i SAU khi ghi á»Ÿ
/// PaymentPaymentCreate_New20191202 (MBBank.cs:521), Pmt_Payment_Save_* (MBBank.cs:1922/2764/3650) vĂ  PaymentPaymentConfirm_MultiX
/// (TCFIntergration.cs:6996). Vá»›i tá»«ng CarId cá»§a phiáº¿u: round(UnitPriceActual âˆ’ Î£ cá»c âˆ’ Î£ báº£o lĂ£nh, 2) **< 0** â‡’ lá»—i
/// `CmApp_Pmt_Payment_DtlPositive_AccumulateOverDeposit` (giao dá»‹ch nguá»“n rollback). Î£ cá»c = Amount cá»§a Pmt_PaymentDetail
/// **GuaranteeNo IS NULL** thuá»™c phiáº¿u PaymentStatus âˆˆ {P,A,F}; Î£ báº£o lĂ£nh = GuaranteeValue dĂ²ng BL GuaranteeDetailStatus âˆˆ {P,A,F}.
/// GiĂ¡ xe NULL â‡’ phĂ©p trá»« NULL â‡’ KHĂ”NG vi pháº¡m (Ä‘Ăºng SQL nguá»“n). MiniHTC: dĂ²ng BL khoĂ¡ VIN â‡’ quy vá» CarId qua CarVinMasters.</summary>
static class PmtCheck
{
    /// <summary>đŸ”´ #345 Port 1:1 `myPayment_UpdateCarPaymentStatus_New20181119` (Biz.HTC.WH.cs:46017; gá»i á»Ÿ PaymentPaymentConfirm_New20181119,
    /// PaymentPaymentUndoConfirm_New20181119, PaymentPaymentConfirm_MultiX). Vá»›i tá»«ng CarId cá»§a phiáº¿u:
    /// AmountTotal = Î£ Pmt_PaymentDetail.Amount (Má»ŒI dĂ²ng, ká»ƒ cáº£ dĂ²ng cĂ³ GuaranteeNo â€” `bGuaranteeNoBeNull=false`) cá»§a phiáº¿u
    /// PaymentStatus **'F'** (báº£n 'A','F' Ä‘Ă£ comment); `Car_Car.PaymentStatus = |UnitPriceActual âˆ’ AmountTotal| &lt; 0.001 ? "F" : "P"`
    /// (giĂ¡ xe NULL â‡’ Abs(NULL) â‡’ "P") + LogLU. Ghi Main + WH.</summary>
    public static async Task<int> UpdCarPaymentStatus(AppDbContext db, Guid org, string paymentNo, string who)
    {
        var carIds = await db.PmtPaymentDetails.Where(d => d.OrgId == org && d.PaymentNo == paymentNo && d.CarId != null)
            .Select(d => d.CarId!).Distinct().ToListAsync();
        if (carIds.Count == 0) return 0;
        var paid = (await (from d in db.PmtPaymentDetails
                           join p in db.PmtPayments on d.PaymentNo equals p.PaymentNo
                           where d.OrgId == org && p.OrgId == org && d.CarId != null && carIds.Contains(d.CarId) && p.PaymentStatus == "F"
                           select new { d.CarId, d.Amount }).ToListAsync())
            .GroupBy(x => x.CarId!).ToDictionary(g => g.Key, g => g.Sum(x => x.Amount ?? 0m));
        var cars = await db.CarVinMasters.Where(c => c.OrgId == org && c.CarId != null && carIds.Contains(c.CarId)).ToListAsync();
        var now = DateTime.Now;
        foreach (var c in cars)
        {
            var total = paid.TryGetValue(c.CarId!, out var v) ? v : 0m;
            c.PaymentStatus = c.UnitPriceActual is decimal up && Math.Abs(up - total) < 0.001m ? "F" : "P";
            c.LogLUDateTime = now; c.LogLUBy = who;
        }
        return cars.Count;
    }

    public static async Task<object?> OverDeposit(AppDbContext db, Guid org, string paymentNo)
    {
        var carIds = await db.PmtPaymentDetails.Where(d => d.OrgId == org && d.PaymentNo == paymentNo && d.CarId != null)
            .Select(d => d.CarId!).Distinct().ToListAsync();
        if (carIds.Count == 0) return null;
        var deposits = await (from d in db.PmtPaymentDetails
                              join p in db.PmtPayments on d.PaymentNo equals p.PaymentNo
                              where d.OrgId == org && p.OrgId == org && d.CarId != null && carIds.Contains(d.CarId) && d.GuaranteeNo == null
                                    && (p.PaymentStatus == "P" || p.PaymentStatus == "A" || p.PaymentStatus == "F")
                              select new { d.CarId, d.Amount }).ToListAsync();
        var cars = await db.CarVinMasters.Where(c => c.OrgId == org && c.CarId != null && carIds.Contains(c.CarId))
            .Select(c => new { c.CarId, c.VIN, c.UnitPriceActual }).ToListAsync();
        var vins = cars.Select(c => c.VIN).ToList();
        var grts = await db.BankGuaranteeDtls.Where(g => g.OrgId == org && vins.Contains(g.VIN)
                && (g.GuaranteeDetailStatus == "P" || g.GuaranteeDetailStatus == "A" || g.GuaranteeDetailStatus == "F"))
            .Select(g => new { g.VIN, g.GrtValue }).ToListAsync();
        foreach (var cid in carIds)
        {
            var car = cars.FirstOrDefault(c => c.CarId == cid);
            if (car?.UnitPriceActual is not decimal price) continue;   // NULL â‡’ khĂ´ng vi pháº¡m
            var dep = deposits.Where(x => x.CarId == cid).Sum(x => x.Amount ?? 0m);
            var grt = grts.Where(g => g.VIN == car.VIN).Sum(g => g.GrtValue);
            var over = Math.Round(price - dep - grt, 2);
            if (over < 0)
                return new { error = "CmApp_Pmt_Payment_DtlPositive_AccumulateOverDeposit",
                    message = "Tá»•ng tiá»n cá»c + giĂ¡ trá»‹ báº£o lĂ£nh vÆ°á»£t giĂ¡ trá»‹ xe.", PaymentNo = paymentNo, CarId = cid,
                    UnitPriceActual = price, TotalAmount = dep, TotalGuaranteeValue = grt, MyOverValue = over };
        }
        return null;
    }
}
static class GrtDiscount
{
    /// <summary>#343 Port 1:1 `myPmt_Guarantee_Upd_DateEnd_01_New20181119` (Biz.HTC.WH.cs:39559) â€” CĂ™NG thuáº­t toĂ¡n vá»›i
    /// DateEnd_Discount nhÆ°ng **KHĂ”NG lá»c FlagDtlDiscount** (nguá»“n comment `--and s.FlagDtlDiscount = '1' --20150109 --KhĂ´ng check
    /// xem cĂ³ Chiáº¿t kháº¥u hay khĂ´ng`) vĂ  ghi vĂ o **`Pmt_Guarantee.DateEnd`** (chÆ°a táº¥t toĂ¡n â‡’ NULL, update LEFT JOIN).</summary>
    public static Task<int> UpdDateEnd01(AppDbContext db, Guid org, IEnumerable<string> guaranteeNos, string who)
        => Recalc(db, org, guaranteeNos, who, discountOnly: false);

    public static Task<int> UpdDateEndDiscount(AppDbContext db, Guid org, IEnumerable<string> guaranteeNos, string who)
        => Recalc(db, org, guaranteeNos, who, discountOnly: true);

    static async Task<int> Recalc(AppDbContext db, Guid org, IEnumerable<string> guaranteeNos, string who, bool discountOnly)
    {
        var nos = guaranteeNos.Where(x => !string.IsNullOrWhiteSpace(x)).Distinct().ToList();
        if (nos.Count == 0) return 0;
        var grts = await db.BankGuarantees.AsTracking() // vinacore:tracked-write
            .Where(g => g.OrgId == org && nos.Contains(g.GuaranteeNo)).ToListAsync();
        var activeNos = grts.Where(g => g.Status == "A" || g.Status == "F").Select(g => g.GuaranteeNo).ToList();
        var pays = await (from d in db.PmtPaymentDetails
                          join p in db.PmtPayments on d.PaymentNo equals p.PaymentNo
                          where d.OrgId == org && p.OrgId == org && d.GuaranteeNo != null && activeNos.Contains(d.GuaranteeNo) && p.PaymentStatus == "F"
                          select new { d.GuaranteeNo, d.CarId, d.Amount, p.PaymentEndDate }).ToListAsync();
        var sums = pays.GroupBy(x => (x.GuaranteeNo, x.CarId))
            .ToDictionary(g => g.Key, g => (Amount: g.Sum(x => x.Amount ?? 0m), Date: g.Max(x => x.PaymentEndDate)));
        var ids = grts.Select(g => g.Id).ToList();
        var dtls = await db.BankGuaranteeDtls.AsNoTracking().Where(d => d.OrgId == org && ids.Contains(d.GuaranteeId)).ToListAsync();
        var vins = dtls.Select(d => d.VIN).Distinct().ToList();
        var cars = (await db.CarVinMasters.Where(c => c.OrgId == org && vins.Contains(c.VIN)).Select(c => new { c.VIN, c.CarId, c.UnitPriceActual }).ToListAsync())
            .GroupBy(c => c.VIN).ToDictionary(g => g.Key, g => g.First());
        var now = DateTime.Now;
        foreach (var g in grts)
        {
            DateTime? done = null;
            if (g.Status == "A" || g.Status == "F")
            {
                var lines = dtls.Where(d => d.GuaranteeId == g.Id && (d.GuaranteeDetailStatus == "A" || d.GuaranteeDetailStatus == "F") && (!discountOnly || d.FlagDtlDiscount == "1"))
                    .Select(d =>
                    {
                        cars.TryGetValue(d.VIN, out var c);
                        var paid = c?.CarId is string cid && sums.TryGetValue((g.GuaranteeNo, cid), out var s) ? s : (Amount: 0m, Date: (DateTime?)null);
                        var need = c?.UnitPriceActual is decimal up && d.GrtValue > up ? up : d.GrtValue;
                        return (need, paid.Amount, paid.Date);
                    }).ToList();
                if (lines.All(l => !(l.need > l.Amount))) done = lines.Select(l => l.Date).Max();
            }
            if (discountOnly) g.DateEnd_Discount = done; else g.DateEnd = done;
            g.LogLUDateTime = now; g.LogLUBy = who;
        }
        return grts.Count;
    }
}
record BankPmConfirmTcfDto(List<BankPmConfirmTcfRowDto>? Rows);   // #332
record BankPmConfirmDto(string? AccountingRecordNo, DateTime? PaymentEndDate);   // #346
record PmEndDateRowDto(string? PaymentNo, string? AccountingRecordNo, DateTime? PaymentEndDate);
record UpgradeOrderLineDto(string ModelCode, string? SpecCode, string? ColorCode, int Quantity, string? PromotionModel, decimal DiscountAmount);
record UpgradeOrderDto(string OrderType, string OrderPolicy, string OrderMonth, string? DealerCode, List<UpgradeOrderLineDto>? Lines);
record FnExpCalcLineDto(string CarId, string? SOCode, decimal FnDepositAmount, int FnDepositCountDate, decimal FnGrtAmount, int FnGrtCountDate, decimal PDAmount, int TermActual);
record FnExpCalcDto(string DealerCode, decimal FnExpPercent, List<FnExpCalcLineDto>? Lines, string? DlrSignStatus = null, string? HTCSignStatus = null, string? FnExpStatus = null);
record WoScheduleLineDto(string WorkOrderNo, string? ModelCode, string? SpecCode, string? ColorCode, int QtyOrder, int QtyProduct, decimal? QtyRemainOrder, int QtyCurrProduct = 0, int QtyCurrEstimate = 0, int QtyCFOrder = 0);   // #404
record WoScheduleDto(string? CreatedBy, List<WoScheduleLineDto>? Lines);
record WoProduceDto(int Qty);
record WholesaleDealCarDto(string VIN, string? ModelCode, decimal UnitPrice, string? CarId = null, string? DealNoPrevious = null, string? PlateNo = null, DateTime? DeliveryDate = null, string? DeliveryStatus = null, string? CtrCarId = null, DateTime? CreatedDate = null, string? CreatedBy = null);
record WholesaleDealDto(string DealNoUser, string BuyerDealerCode, string? SalesManCode, List<WholesaleDealCarDto>? Cars, string? DealerCode = null, string? SalesType = null, DateTime? DealDate = null, string? CustomerCodeHolder = null, string? CustomerCodeDriver = null, string? FlagInitDeal = null, string? DlrContractNo = null, DateTime? CreatedDate = null, string? CreatedBy = null);
record SbhOnlineDto(string VIN, string? CarId, string? DealNo, string? DealerCode, DateTime? DeliveryDate, DateTime? WarrantyExpiresDate = null);
record SbhBatchDto(List<string>? Vins);
// Káº¿ hoáº¡ch bĂ¡n láº»: khoĂ¡ nghiá»‡p vá»¥ PlanMonth + PlanTimes + DealerCode.
record PlanRetailDto(string PlanMonth, string PlanTimes, string DealerCode, List<PlanRetailLineDto>? Lines, string? PlanTimesPrev = null, string? Remark = null);
record PlanRetailUpdateLineDto(
    string? ModelCode,
    string? SpecCode,
    string? ColorCode = null,
    int? Quantity = null,
    int? QtyAvailDealer = null,
    int? QtyCtrSignTarget = null,
    int? QtyPlan1st = null,
    int? QtyPlan2nd = null,
    int? QtyPlan3rd = null,
    int? QtyPlan4th = null,
    int? QtyPlan5th = null,
    int? QtyPlan6th = null,
    int? QtyNewSignInMonth = null,
    int? QtyRetailed = null,
    int? QtyRetailAndCtr = null
);
record PlanRetailUpdateDto(string? Remark, List<PlanRetailUpdateLineDto>? Lines);
record PlanRetailBatchUpdateDto(string DealerCode, string PlanMonth, string PlanTimes, string? Remark, List<PlanRetailUpdateLineDto>? Lines);
// Nháº­t kĂ½ gá»i API GPS: má»™t dĂ²ng cho RQ, má»™t dĂ²ng cho RS, chung LogId.
record GpsCallLogDto(string? LogId, string? LogType, string? Status, string? Exception, string? DataSend, string? DataResponse, string? IDMSKey, string? FunctionName, string? FunctionType, string? Trycount, string? Url, string? Remark);
// Nháº­t kĂ½ Ä‘áº©y xe sang CarService: ErrCode "0" = thĂ nh cĂ´ng.
record CarSvLogDto(string? DealNo, string? DealerCode, string? CarId, string? VIN, string? FuncCode, string? ErrCode);
// Nháº­t kĂ½ gá»i API SBHOnline: FuncCall = hĂ m ERP, FuncCode = lá»‡nh API; ErrCode khĂ¡c "0" lĂ  thĂ´ng Ä‘iá»‡p lá»—i.
record SbhOnlineApiLogDto(string? FuncCall, string? FuncCode, string? RQ, string? RT, string? DealNo, string? CarId, string? ErrCode);
// Háº¡n má»©c/thanh toĂ¡n marketing theo nÄƒm; nguá»“n nháº­n cáº£ Báº¢NG nhiá»u dĂ²ng cho má»™t nÄƒm.
record RptMarketingRowDto(string? DealerCode, decimal? Limit1, decimal? Limit2, decimal? Limit3, decimal? Limit4, decimal? Payment1, decimal? Payment2, decimal? Payment3, decimal? Payment4, string? Remark);
record RptMarketingCreateDto(string? MKTYear, List<RptMarketingRowDto>? Rows);
record RptMarketingUpdateDto(string? MKTYear, string? DealerCode, decimal? Limit1, decimal? Limit2, decimal? Limit3, decimal? Limit4, decimal? Payment1, decimal? Payment2, decimal? Payment3, decimal? Payment4, string? Remark);
record RptMarketingApproveDto(string? MKTYear);
// Master marketing. `Cols` = danh sĂ¡ch cá»™t Ä‘Æ°á»£c phĂ©p sá»­a (nguá»“n: tham sá»‘ `Ft_Cols_Upd`).
record MktActivityTypeDto(string? MKTActivityTypeCode, string? MKTActivityTypeName, string? Remark);
record MktActivityTypeUpdateDto(string? MKTActivityTypeCode, string? MKTActivityTypeName, string? FlagActive, string? Remark, List<string>? Cols);
record MktActivityTypeKeyDto(string? MKTActivityTypeCode);
record MktActivityDto(string? MKTActivityCode, string? MKTActivityName, string? MKTActivityTypeCode, string? FlagDesignImage, string? FlagActualImage, string? FlagContract, string? Remark);
record MktActivityUpdateDto(string? MKTActivityCode, string? MKTActivityName, string? MKTActivityTypeCode, string? FlagActive, string? FlagDesignImage, string? FlagActualImage, string? FlagContract, string? Remark, List<string>? Cols);
record MktActivityKeyDto(string? MKTActivityCode);
// Phiáº¿u chi phĂ­ marketing: nguá»“n nháº­n pháº§n Ä‘áº§u + Báº¢NG chi tiáº¿t trong cĂ¹ng má»™t lá»‡nh táº¡o.
record MktFeeDetailRowDto(string? MKTActivityCode, int? Qty, decimal? Price, string? Remark);
record MktFeeCreateDto(string? MKTFeeCode, string? MKTFeeName, string? DealerCode, DateTime? DateStart, DateTime? DateEnd, string? Remark, List<MktFeeDetailRowDto>? Details);
record MktFeeUpdateDto(string? MKTFeeCode, string? MKTFeeName, DateTime? DateStart, DateTime? DateEnd, string? Remark);
record MktFeeApproveDto(string? MKTFeeCode, bool? Approve);
record MktFeeKeyDto(string? MKTFeeCode);
// DĂ²ng chi phĂ­ marketing: khoĂ¡ dĂ²ng = cáº·p (MKTFeeCode, MKTActivityCode).
record MktFeeDetailCreateDto(string? MKTFeeCode, string? MKTActivityCode, int? Qty, decimal? Price, string? Remark);
record MktFeeDetailUpdateDto(string? MKTFeeCode, string? MKTActivityCode, int? Qty, decimal? Price, string? Remark);
record MktFeeDetailLimitDto(string? MKTFeeCode, string? MKTActivityCode, decimal? TotalHTCSuport);
record MktFeeDetailKeyDto(string? MKTFeeCode, string? MKTActivityCode);
// Há»“ sÆ¡ Ä‘Ă­nh kĂ¨m: má»—i láº§n ná»™p lĂ  TRá»ŒN Bá»˜ file cá»§a Má»˜T loáº¡i (nguá»“n xoĂ¡ rá»“i chĂ¨n láº¡i theo loáº¡i).
record MktFeeAttachFileDto(int? Idx, string? FilePath, string? FileDesc, string? FileType);
record MktFeeAttachSaveDto(string? MKTFeeCode, string? MKTActivityCode, string? FileAttachType, string? RemarkDlr, List<MktFeeAttachFileDto>? Files);
record MktFeeAttachDecisionDto(string? MKTFeeCode, string? MKTActivityCode, string? FileAttachType, string? RemarkImage);
// Háº¡n má»©c ngĂ¢n sĂ¡ch marketing: 4 quĂ½ háº¡n má»©c + 6 Ä‘á»£t giáº£i ngĂ¢n (báº¥t Ä‘á»‘i xá»©ng theo nguá»“n).
record MrkScopeLimitRowDto(string? DealerCode, decimal? Amount1QuaterScopeLimit, decimal? Amount2QuaterScopeLimit, decimal? Amount3QuaterScopeLimit, decimal? Amount4QuaterScopeLimit, decimal? Amount1DisbursmentCash, decimal? Amount2DisbursmentCash, decimal? Amount3DisbursmentCash, decimal? Amount4DisbursmentCash, decimal? Amount5DisbursmentCash, decimal? Amount6DisbursmentCash, string? Remark);
record MrkScopeLimitSaveDto(string? FlagIsDelete, string? MRKScopeLimitNo, string? MRKScopeLimitYear, List<MrkScopeLimitRowDto>? Details);
record MrkScopeLimitKeyDto(string? MRKScopeLimitNo);
// KPI/giáº£i ngĂ¢n marketing: má»™t lá»‡nh Save kiĂªm cáº£ xoĂ¡ (FlagIsDelete = "1") láº«n upsert.
// #330: duyet bao cao KPI â€” khoa tra la CAP (DealerCode, DateReport), khong phai Id.
record ReportKpiApproveDto(string? DealerCode, DateTime? DateReport, string? ApprovedBy = null);
// #330: sinh bao cao KPI tu dong. DealerCode rong = che do TAT CA dai ly.
record ReportKpiAutoDto(DateTime? DateReport, string? DealerCode = null, string? CreatedBy = null);

// #329: bao cao KPI xuong dich vu â€” 98 truong cua Report_KPICreate_New20221101 (ban LIVE).
// #403 Â§12: ba cot ky bao cao (RptYear/RptMonth/RptBy) â€” guard trung ky dua tren chung.
record ReportKpiPeriodDto(string? RptYear, string? RptMonth, string? RptBy);
record ReportKpiDto(string? RptYear, string? RptMonth, string? RptBy,
    decimal? AccessoryAmountAfterVAT = null, decimal? AccessoryAmountOut = null, decimal? AdvisoryNumber = null, string? ApprovedBy = null,
    DateTime? ApprovedDate = null, decimal? CabinetPaintNumber = null, decimal? CarPerAdviserDay = null, decimal? CavityBPNumber = null,
    decimal? CavityCopperNumber = null, decimal? CavityMaintainNumber = null, decimal? CavityOtherNumber = null, decimal? CavityParkingNumber = null,
    decimal? CavityQtyPerEngineerBDNSCC = null, decimal? CavityRONumber = null, decimal? CountBDD = null, decimal? CountBDDLocal = null,
    // #30073: 14 cot *Local_SCL/*Local_Khac - nguon ep cung literal 0 (xem comment dau class ReportKpi), giu settable o Mini.
    decimal? CountBDDLocal_SCL = null, decimal? CountBDDLocal_Khac = null,
    decimal? CountBDDPerCavityMaintain = null, decimal? CountBDDRoRepair = null, decimal? CountCarService = null, decimal? CountSCC = null,
    decimal? CountSCCLocal = null, decimal? CountSCCPerCavityRO = null, decimal? CountSCCRoInsurance = null, decimal? CountSCCRoRepair = null,
    decimal? CountSCCRoWarranty = null, decimal? CountSCD = null, decimal? CountSCDLocal = null,
    decimal? CountSCDLocal_SCL = null, decimal? CountSCDLocal_Khac = null, decimal? CountSCDPerCavityCopper = null,
    decimal? CountSCDRoInsurance = null, decimal? CountSCDRoRepair = null, decimal? CountSCDRoWarranty = null, decimal? CountSCS = null,
    decimal? CountSCSLocal = null,
    decimal? CountSCSLocal_SCL = null, decimal? CountSCSLocal_Khac = null,
    decimal? CountSCSPerCabinetPaint = null, decimal? CountSCSPerCavityBP = null, decimal? CountSCSRoInsurance = null,
    decimal? CountSCSRoRepair = null, decimal? CountSCSRoWarranty = null, decimal? CountSPK = null, decimal? CountSPKLocal = null,
    decimal? CountPDI = null, decimal? CountPDIRoRepair = null, decimal? CountPDILocal = null,
    decimal? CountSPKRoRepair = null, DateTime? DateReport = null, string? DealerCode = null, decimal? EmploymentRate = null,
    decimal? EnginerBP = null, decimal? EnginerNumber = null, decimal? LaborProductivity = null, string? LogLUBy = null,
    DateTime? LogLUDateTime = null, decimal? PaintingTechnicianQty = null, decimal? PartAmountLocal = null, decimal? PartAmountOut = null,
    decimal? PartAmountRoInsurance = null, decimal? PartAmountRoRepair = null, decimal? PartAmountRoWarranty = null, decimal? PartAmountShell = null,
    decimal? PartProfitRate = null, decimal? RevenuePerAdviser = null, decimal? RevenuePerKTVBDN = null, decimal? RevenuePerKTVSCC = null,
    decimal? RevenuePerKTVSCD = null, decimal? RevenuePerKTVSCS = null, decimal? SerProfitRate = null, decimal? ServiceAmountBDDLocal = null,
    decimal? ServiceAmountBDDLocal_SCL = null, decimal? ServiceAmountBDDLocal_Khac = null,
    decimal? ServiceAmountBDDRoRepair = null, decimal? ServiceAmountSCCLocal = null,
    decimal? ServiceAmountSCCLocal_SCL = null, decimal? ServiceAmountSCCLocal_Khac = null,
    decimal? ServiceAmountSCCRoInsurance = null, decimal? ServiceAmountSCCRoRepair = null,
    decimal? ServiceAmountSCCRoWarranty = null, decimal? ServiceAmountSCDLocal = null,
    decimal? ServiceAmountSCDLocal_SCL = null, decimal? ServiceAmountSCDLocal_Khac = null,
    decimal? ServiceAmountSCDRoInsurance = null, decimal? ServiceAmountSCDRoRepair = null,
    decimal? ServiceAmountSCDRoWarranty = null, decimal? ServiceAmountSCSLocal = null,
    decimal? ServiceAmountSCSLocal_SCL = null, decimal? ServiceAmountSCSLocal_Khac = null,
    decimal? ServiceAmountSCSRoInsurance = null, decimal? ServiceAmountSCSRoRepair = null,
    decimal? ServiceAmountSCSRoWarranty = null, decimal? ServiceAmountSPKLocal = null,
    decimal? ServiceAmountPDIRoRepair = null, decimal? ServiceAmountPDILocal = null, decimal? ServiceAmountSPKRoRepair = null, decimal? ServiceProductivity = null,
    decimal? ServiceTechnicianQty = null, decimal? ShellAmountOut = null, decimal? SparePartsStaff = null, decimal? StaffOrther = null,
    string? Status = null, decimal? UnitPriceBDN = null, decimal? UnitPriceSCC = null, decimal? UnitPriceSCD = null,
    decimal? UnitPriceSCS = null, decimal? WorkDayQty = null, decimal? WorkHourActualQty = null, decimal? WorkHourBDNQty = null,
    decimal? WorkHourFeeQty = null, decimal? WorkHourPerCarRO = null, decimal? WorkHourQty = null, decimal? WorkHourSCCQty = null,
    decimal? WorkHourSCDQty = null, decimal? WorkHourSCSQty = null,
    string? CreatedBy = null);

record MrkKpiDisbursmentSaveDto(string? FlagIsDelete, string? KPIDisbursmentYear, string? QuaterCode, string? DealerCode, string? KPIDisbursmentType, string? FileNameActual, string? FilePath);
// Chiáº¿n dá»‹ch marketing: Save kiĂªm xoĂ¡ (FlagIsDelete = "1"), chi tiáº¿t lĂ  danh sĂ¡ch FILE kĂ¨m theo.
record MrkCampaignFileDto(string? FileType, string? FileNameActual, string? FilePath);
record MrkCampaignSaveDto(string? FlagIsDelete, string? MRKCampaignNo, string? MRKCampaignName, string? DealerCode, string? EvenType, DateTime? StartDate, DateTime? EndDate, string? Remark, List<MrkCampaignFileDto>? Details);
record MrkCampaignKeyDto(string? MRKCampaignNo);
// Chiáº¿n dá»‹ch Ä‘áº¡i lĂ½ theo quĂ½: Má»˜T lá»‡nh Save mang theo nÄƒm báº£ng con.
record MrkCampaignDLRegisterDto(string? MRKCamDLRegisterNo, string? MRKPICamDLRegisterName, string? RegisterFilePath, string? ReportFilePath, DateTime? EffDateStart, DateTime? EffDateEnd, DateTime? ReportDateEnd, string? Remark);
record MrkCampaignDLRegisterDtlDto(string? MRKCamDLRegisterNo, string? KPICode, string? KPIType, decimal? QtyRegister, decimal? ValQualityRegister);
record MrkCampaignDLActualDto(string? MRKCamDLActualNo, string? MRKPICamDLActualName, string? RegisterFilePath, string? ReportFilePath, DateTime? EffDateStart, DateTime? EffDateEnd, DateTime? ReportDateEnd, string? Remark);
record MrkCampaignDLActualDtlDto(string? MRKCamDLActualNo, string? KPICode, string? KPIType, decimal? QtyActual, decimal? ValQualityActual);
record MrkCampaignDLQuarterKPIDto(string? KPICode, string? KPIType, decimal? RegisterStandardPoint, decimal? TotalQtyRegister, decimal? TotalQtyActual, decimal? AvgValQualityActual, decimal? ActualPoint, string? Remark);
record MrkCampaignDLSaveDto(string? FlagIsDelete, string? DealerCode, string? MRKCamDLYear, string? MRKCamDLQuarter, decimal? BonusPoint, string? ObligationKPI, string? KPIRank, string? RegisterFilePath, string? ResultFilePath, string? Remark, List<MrkCampaignDLRegisterDto>? Registers, List<MrkCampaignDLRegisterDtlDto>? RegisterDtls, List<MrkCampaignDLActualDto>? Actuals, List<MrkCampaignDLActualDtlDto>? ActualDtls, List<MrkCampaignDLQuarterKPIDto>? QuarterKPIs);
// Update chá»‰ nháº­n cĂ¡c trÆ°á»ng sá»­a Ä‘Æ°á»£c â€” cá»™t Ä‘iá»ƒm do há»‡ thá»‘ng tĂ­nh, khĂ´ng nháº­n tá»« client.
record MrkCampaignDLUpdateDto(string? DealerCode, string? MRKCamDLYear, string? MRKCamDLQuarter, decimal? BonusPoint, string? ObligationKPI, string? KPIRank, string? Remark = null);
record MrkCampaignDLKeyDto(string? DealerCode, string? MRKCamDLYear, string? MRKCamDLQuarter);
// TĂ i liá»‡u marketing (Mst_Doc): chá»‰ cĂ³ Create vĂ  Delete, khĂ´ng cĂ³ Update.
record MstDocCreateDto(string? DocName, string? DocType, string? FileNameActual, string? FilePath, string? Remark,
    string? FlagActive = null, DateTime? CreatedDate = null, string? CreatedBy = null, DateTime? LogLUDateTime = null, string? LogLUBy = null);
record MstDocKeyDto(long Id);
// GĂ¡n vĂ¹ng thá»‹ trÆ°á»ng marketing cho Ä‘áº¡i lĂ½.
record DealerMrkamCodeDto(string? DealerCode, string? MRKAMCode);
// Sinh mĂ£ dĂ¹ng chung: SequenceType + tiá»n tá»‘/háº­u tá»‘ do ngÆ°á»i gá»i truyá»n.
record SeqCommonDto(string? SequenceType, string? ParamPrefix, string? ParamPostfix);
// Ba master cĂ²n ná»£. Mst_District khoĂ¡ lĂ  Cáº¶P (ProvinceCode, DistrictCode).
record MstBankDto(string? BankCode, string? BankName, string? BankCodeParent, string? FlagActive,
    string? BankBUCode = null, string? BankBUPattern = null, string? PhoneNo = null, string? FaxNo = null, string? Address = null,
    string? FlagPaymentBank = null, string? FlagMortageBank = null, string? FlagMonitorBank = null, string? PICEmail = null,
    string? BenBankCode = null, int? NumberOfGuaranteeExt = null, DateTime? CreatedDate = null, string? CreatedBy = null,
    DateTime? LogLUDateTime = null, string? LogLUBy = null);
record MstProvinceDto(string? ProvinceCode, string? ProvinceName = null, string? AreaCode = null, string? FlagActive = null,
    DateTime? CreatedDate = null, string? CreatedBy = null, DateTime? LogLUDateTime = null, string? LogLUBy = null);
record MstDistrictDto(string? ProvinceCode, string? DistrictCode, string? DistrictName = null, string? FlagActive = null, string? CreatedBy = null,
    DateTime? CreatedDate = null, DateTime? LogLUDateTime = null, string? LogLUBy = null);
record MstDealerSalesTypeDto(
    string? SalesType, string? SalesTypeNameVN, string? SalesGroupType, string? FlagActive,
    string? SalesTypeName = null, string? SalesTypeDes = null, string? SalesTypeDesVN = null,
    DateTime? CreatedDate = null, string? CreatedBy = null, DateTime? LogLUDateTime = null, string? LogLUBy = null);
// NgÆ°á»i dĂ¹ng/nhĂ³m há»‡ thá»‘ng. `UserPassword` gá»­i Ä‘Ăºng chuá»—i máº«u "********" nghÄ©a lĂ  GIá»® NGUYĂN máº­t kháº©u cÅ©.
record SysUserSaveDto(string? UserCode, string? UserName, string? UserPassword, string? PartnerCode, string? DealerCode, string? BankCode, string? TransporterCode, string? InsCompanyCode, string? FlagSysAdmin, string? FlagSysViewer, string? FlagActive);
record SysUserKeyDto(string? UserCode);
record SysUserResetPwdDto(string? UserCode, string? PasswordReset);
record SysUserChangePwdDto(string? UserCode, string? PasswordOld, string? PasswordNew);
record SysGroupSaveDto(string? GroupCode, string? GroupName, string? PartnerCode, string? FlagActive, string? DealerCode = null, string? IsReadOnly = null);
// Map phĂ¢n quyá»n â€” lÆ°u theo kiá»ƒu THAY THáº¾ TRá»ŒN Bá»˜ theo nhĂ³m, khĂ´ng pháº£i thĂªm dáº§n.
record MapSgSuRowDto(string? GroupCode, string? UserCode, string? DealerCode = null);
record MapSgSuSaveDto(List<string>? GroupCodes, List<MapSgSuRowDto>? Rows, string? DealerCode = null);
record MapSgSoSaveDto(string? GroupCode, List<string>? ObjectCodes);
// Danh má»¥c mĂ n hĂ¬nh/chá»©c nÄƒng. ObjectType: WS | WSFUNC | APP | MENU | SCR | BTN.
record SysObjectSaveDto(string? ObjectCode, string? ObjectType, string? ObjectName, string? ObjectCodeParent, string? ObjectCodeExec, string? PhysicalAssembly, string? PhysicalClass, string? FlagExecModal, string? PartnerCode, string? FlagActive);
// #1492 â€” Ä‘áº§u vĂ o job chá»¥p kháº£ nÄƒng cung á»©ng phá»¥ tĂ¹ng (tÆ°Æ¡ng á»©ng #input_Rpt_AbilitySupplyParts cá»§a nguá»“n).
record RptAbilitySupplySnapshotDto(string? DealerCode, string? MonthReport, List<RptAbilitySupplyRowDto>? Rows);
record RptAbilitySupplyRowDto(string? ROID, string? RONo, string? PlateNo, string? PartID, string? PartCode, string? VieName, string? Unit, decimal? RequestQuantity, decimal? ResponseQuantity, decimal? NotResponseQuantity, DateTime? StockOutTime, DateTime? CreateDTime, string? CreateBy);
// #1493 â€” Ä‘áº§u vĂ o upsert chÄƒm sĂ³c khĂ¡ch sinh nháº­t (Ser_CustomerCareDOB_Create).
record CustomerCareDobDto(string? CusCareID, DateTime? ContactDate, string? Note);
// Há»£p Ä‘á»“ng ngoáº¡i / L/C / Proforma Invoice. ContractNo cá»§a dĂ²ng PI do lá»‡nh kĂ½ há»£p Ä‘á»“ng gĂ¡n, khĂ´ng nháº­n tá»« client.
record CtContractOverseaCreateDto(string? ContractNo, List<string>? PiRefNos, DateTime? CreatedDate = null, DateTime? LogLUDateTime = null, string? LogLUBy = null);
record CtContractOverseaKeyDto(string? ContractNo);
record CtLcCreateDto(string? LCNo, string? ContractNo, string? BankName, DateTime? CreatedDate = null, DateTime? LogLUDateTime = null, string? LogLUBy = null);
record CtLcKeyDto(string? LCNo);
record OrdPiRowDto(string? LCTemp, string? SpecCode, string? ModelCode, string? ColorCode, string? WorkOrderNo, string? PortCode, string? PlantCode, decimal? Quantity, DateTime? LogLUDateTime = null, string? LogLUBy = null);
record OrdPiCreateDto(string? RefNo, string? ModelCode, string? OrderMonth, string? ProductionMonth, string? ExpectedMonth, string? FlagAutoPL, List<OrdPiRowDto>? Details, DateTime? CreatedDate = null, string? CreatedBy = null, DateTime? LogLUDateTime = null, string? LogLUBy = null);
// HoĂ¡ Ä‘Æ¡n TCG: khoĂ¡ dĂ²ng = cáº·p (TCGInvoiceCode, VIN). TInvoicePrice nguá»“n luĂ´n ghi 0 nĂªn khĂ´ng nháº­n tá»« client.
record TcgInvoiceRowDto(string? VIN, decimal? TCGUnitPrice, decimal? TCGVAT, string? BrandName, string? CarType, DateTime? CustomsClearanceDate, string? InvoiceNoFactory, string? InvoiceFactorySearch, string? ProductionMonth);
record TcgInvoiceCreateDto(string? TCGInvoiceCode, string? SourceInvoiceCode, string? InvoiceAdjType, string? InvoiceIDType, string? RefNo, string? VAT, string? FlagView, string? TInvoiceCode, string? FlagImport, List<TcgInvoiceRowDto>? Details);
record TcgInvoiceApproveDto(string? TCGInvoiceCode, bool? Approve, string? TCGInvoiceNo, DateTime? TCGInvoiceDate);
record TcgInvoiceUpdateNoDto(string? TCGInvoiceNo, DateTime? TCGInvoiceDate, string? InvoiceIDCode);
record TcgInvoiceKeyDto(string? TCGInvoiceCode);
record AdjDeleteReasonDto(string? Adj_DeleteReason, string? InvoicePrintNo, string? BeforeAdj_DeleteRemark, string? AfterAdj_DeleteRemark);   // #330
record TcgInvoiceDetailKeyDto(string? TCGInvoiceCode, string? VIN);
record PlanRetailLineDto(string? ModelCode, string? SpecCode, string? ColorCode, int Quantity,
    int? QtyAvailDealer = null, int? QtyCtrSignTarget = null,
    int? QtyPlan1st = null, int? QtyPlan2nd = null, int? QtyPlan3rd = null,
    int? QtyPlan4th = null, int? QtyPlan5th = null, int? QtyPlan6th = null,
    int? QtyNewSignInMonth = null, decimal? QtyNewSignPerTarget = null,
    int? QtyRetailed = null, decimal? QtyRetailedPerPlan = null,
    int? QtyRetailAndCtr = null, decimal? QtyRetailAndCtrPerPlan = null);
record GpsVinSyncRowDto(string VIN, string GpsId, string MapTime);
record GpsVinSyncDto(List<GpsVinSyncRowDto>? Rows);
record TranspDlvCarDto(string VIN, string? ModelCode);
record TranspDlvDto(
    string TransporterCode, string? DealerCode, List<TranspDlvCarDto>? Cars,
    string? TranspReqNo = null, string? TranspReqType = null,
    string? FStorageCode = null, string? TStorageCode = null,
    string? FAddress = null, string? TAddress = null,
    DateTime? DlvStartDate = null, string? PlateNo = null, string? DriverId = null, string? RefOrdNo = null);
record TranspConfirmDto(string? Remark);
/// <summary>Má»™t dĂ²ng cá»§a báº£ng kiá»ƒm tra tĂ¬nh tráº¡ng xe trĂªn biĂªn báº£n giao nháº­n.</summary>
record DlvCheckLineDto(string? ItemCode, string? Status);
/// <summary>Báº£ng kiá»ƒm tra + thĂ´ng tin tuyáº¿n do Má»˜T phĂ­a (F bĂªn giao / T bĂªn nháº­n) ghi nháº­n.</summary>
record DlvCheckSheetDto(
    string? Side, List<DlvCheckLineDto>? Items, string? StorageCode, string? Address,
    string? PlateNo, string? DriverId, string? Remark, string? StatusIaKm, string? StatusIaRemark, DateTime? DlvDate);
record DlvApproveDto(string? Side);
record DlvUpdateDealerDto(string? DealerCode, string? TAddress, DateTime? DlvEndDate, string? TRemark);
record HmcSalesDto(string VIN, string? DealerCode, string? ModelCode, DateTime? TransactionDate, string? DeliveryType, string? SalesType);
record BackOrderDto(string DealerCode, string? DealerName, string ModelCode, string? SpecDesc, int QtyOrder, int QtyDelivered);
record SalesInvThresholdDto(string DealerCode, string ModelCode, decimal NguongBH, string? Remark = null, DateTime? CreatedDate = null, string? CreatedBy = null);   // #389 NguongBH decimal nhÆ° báº£n chuáº©n
record BankAccountDto(string AccountNo, string? AccountName, string? BankCode, string? DealerCode, string? FlagAccGrtClaim, string? AccountNoHTC = null, string? FlagisHTC = null, string? FlagActive = null, DateTime? CreatedDate = null, string? CreatedBy = null, DateTime? LogLUDateTime = null, string? LogLUBy = null);
record GpsUnitPriceDto(string ContractNo, decimal UnitPrice, DateTime? EffStartDate);
record InventoryCostDto(string StorageCode, string? StorageName, string CostTypeCode, string? CostTypeName, decimal UnitPrice);
record DelayTransportDto(string DealerCode, string? DealerName, string StorageCode, string? StorageName, int DelayDays);
record WarningEmailDto(string WarningType, string? WarningName, string EmailList);
record ParamPdiDto(string ParamCode, string? ParamName, string? ParamValue);
record OrderAmplitudeDto(string DealerCode, string? DealerName, string ModelCode, string? ModelName, decimal AmplitudeOrdMax, decimal AmplitudePlanMax);
record VinProductionYearDto(string VinChar, string ProductionYear, string? AssemblyStatus, string? FlagActive = "1");
record StorageGlobalMapDto(string StorageCode, string ModelCode, string? FlagActive = "1");
record WarrantyPeriodDto(string ModelCode, string? ModelName, int DealerWarrantyPeriod, int HtcvWarrantyPeriod, int LimitedWarrantyKM, int StoragePeriod, string? FlagActive = "1");
record ServiceSupplierDto(string SupplierCode, string? SupplierName, string? Phone, string? Fax, string? ContactName, string? ContactPhone, string? Address, string? DealerCode, DateTime? CreatedAt = null, DateTime? UpdatedAt = null, string? FlagActive = null);
// #1506 Ser_Inv_Stock â€” SerStockCreate/SerStockUpdate (BizCarSv.Inventory.Master.cs:1779/:1620).
record ServiceStockDto(string StockNo, string? StockName, string? Contact, string? Address, string? Email, string? TelePhone, string? Fax, string? Mobi, string? Manager, string? Description, string? DealerCode, string? IsActive, DateTime? CreatedAt = null, DateTime? UpdatedAt = null);
record ExtraWorkDto(string ExtraWorkCode, string? ExtraWorkName, decimal MaxPrice, decimal Vat, string? Remark, string? FlagActive = null, DateTime? CreatedDate = null, string? CreatedBy = null, DateTime? LogLUDateTime = null, string? LogLUBy = null, DateTime? UpdatedAt = null);
record ExtraPartDto(string PartCode, string? PartName, string? Unit, decimal Price, int MaxQuantity, string? FlagActive = null, DateTime? CreatedDate = null, string? CreatedBy = null, DateTime? LogLUDateTime = null, string? LogLUBy = null, DateTime? UpdatedAt = null);
record MaintenanceLevelDto(int Km, int MaintenanceCount, string? Note, string? FlagActive = null, DateTime? CreatedDate = null, string? CreatedBy = null, DateTime? LogLUDateTime = null, string? LogLUBy = null, DateTime? UpdatedAt = null);
record CavityDto(string CavityNo,
    string? CavityName,
    string? CompartmentType,
    string? StartUseDate,
    string? FinishUseDate,
    string? Note,
    string? DealerCode = null,
    string? CavityType = null,
    string? Status = null,
    string? IsActive = null,
    DateTime? CreatedDate = null,
    string? CreatedBy = null,
    DateTime? LogLUDateTime = null,
    string? LogLUBy = null);
// #296: sá»­a khoang (`Ser_CavityUpdate`). `Note`/`IsActive`/`Status` rá»—ng â‡’ GIá»® NGUYĂN (Ä‘Ăºng nguá»“n).
record CavityUpdateDto(string? CavityName = null, string? CavityType = null, string? DealerCode = null,
    string? Note = null, string? IsActive = null, string? Status = null,
    string? StartUseDate = null, string? FinishUseDate = null, string? LogLUBy = null);
// #727: them Remark â€” nguon _Add/_Update deu ghi cot nay (va _Update VIET HOA no). Â§12 SegmentType.
record CarModelStdDto(string? ModelCode, string? ModelName, string? FlagActive, string? Remark = null, string? SegmentType = null,
    DateTime? CreatedDate = null, string? CreatedBy = null, DateTime? LogLUDateTime = null, string? LogLUBy = null);
record MstParamDto(string? DealerCode, string? ParamType, string? ParamCode, string? ParamValue, string? Description);
record MstVinModelOrginalDto(string? VINCode, string? ModelCode, string? OrginalCode, string? FlagActive, string? Remark);
record OsVelocaCustomerDto(string? SalesCusID, string? CusName, string? CusTypeID, string? Address, string? Mobile, string? Tel, string? Email, string? TaxCode, string? Sex);
record ReqPartPriceTstReplyLineDto(string? PartCode, string? TSTPartCode, decimal? TSTPrice);
record ReqPartPriceTstReplyDto(string? TSTReqPartPriceID, DateTime? TSTSentDate, string? TSTStatus, List<ReqPartPriceTstReplyLineDto>? Lines);
record SerFilePathVideoDto(string? FilePathVideoCode, string? FilePathVideoName, string? FilePathVideo, string? FilePathAvatar, int IdxView, string? FlagActive,
    string? Remark = null);   // #1055
record SerModelAudImageDto(string? ModelCode, string? ReceptionFAudType, string? FilePath, string? Remark = null);   // #1043
record CustomerTypeDto(string? CusTypeCode, string? CusTypeName, decimal CusFactor, string? CusPersonType, string? DealerCode = null, string? FlagActive = null, DateTime? CreatedDate = null, string? CreatedBy = null, DateTime? LogLUDateTime = null, string? LogLUBy = null);
record DealerServiceOptionDto(string ParamCode, string? ParamValue);
record InsContractDto(string? InContractNo, string? InContractCode, string InsNo, string? InsName, DateTime? StartDate, DateTime? FinishDate, decimal PaymentLimit, string? TypePayment);
record BulletinDtlDto(string? SerCode, string? SerName, string? PartCode, string? PartName);
record BulletinVinDto(string? VinNo, string? DealerCode, string? Status);
record BulletinVinStatusDto(string? Status);
// merge master+session-a: há»£p tham sá»‘ record
record BulletinDto(string? BulletinNo,
    string? Remark,
    string? PartCode,
    string? PartName,
    string? SerCode,
    string? SerName,
    DateTime? DateExpired,
    string? FileNameAttachment,
    string? BulletinNoHMC = null,
    DateTime? CreateDate = null,
    string? UserCreate = null,
    List<BulletinDtlDto>? Details = null,
    List<BulletinVinDto>? Vins = null,
    string? FileAttachment = null);
record SharePartDto(string DealerCode,
    string PartCode,
    string? PartName,
    string? Unit,
    decimal InStock,
    decimal QuantityShare,
    string? Remark,
    decimal MinQuantity = 0,
    string? Note = null,
    string? CreatedBy = null,
    List<SharePartLineDto>? Lines = null);
record SerPartOrderLineDto(string? PartID,
    decimal? Quantity,
    decimal? Factor = null,
    decimal? VAT = null,
    decimal? Cost = null,
    decimal? Discount = null,
    string? Note = null,
    string? Model = null,
    string? HTCConfirm = null,
    decimal? MIP = null,
    decimal? OO = null,
    decimal? BO = null,
    decimal? OH = null,
    decimal? SOQ = null,
    string? ICC = null);
record SerPartOrderDto(string? DealerCode,
    string? OrderNo = null,
    string? OrderNoUser = null,
    DateTime? CreateDate = null,
    string? Status = null,
    DateTime? ReceivePartDate = null,
    DateTime? SendDate = null,
    long? SupplierID = null,
    string? UserCreate = null,
    string? UserApproved = null,
    DateTime? ApprovedDate = null,
    string? TypeOrder = null,
    string? HTCConfirm = null,
    string? PartialShipment = null,
    string? TypeTransport = null,
    string? VIN = null,
    string? ConfirmNo = null,
    string? CusCharges = null,
    List<SerPartOrderLineDto>? Lines = null);
record PartGroupDto(string GroupCode,
    string? GroupName,
    string? ParentCode = null,
    int OrderId = 0,
    long? ParentID = null,
    string? DealerCode = null,
    string? FlagActive = null,
    DateTime? CreatedDate = null,
    string? CreatedBy = null,
    DateTime? LogLUDateTime = null,
    string? LogLUBy = null,
    DateTime? CreatedAt = null,
    DateTime? UpdatedAt = null);
record ServicePartDto(string PartCode,
    string? PartName,
    string? EngName,
    string? Unit,
    decimal Price,
    decimal Cost,
    string? Location,
    decimal Quantity,
    decimal MinQuantity,
    string? PartGroupCode,
    string? Model,
    string? Note,
    long? PartTypeID = null,
    decimal? VAT = null,
    string? FreqUsed = null,
    string? PartID = null,
    string? DealerCode = null,
    decimal? InventoryQuantity = null,
    decimal? TotalPrice = null,
    string? BalanceLocationId = null,
    DateTime? PriceEffect = null,
    decimal? TSTPrice = null,
    decimal? TSTPriceBefore = null,
    string? FlagInTST = null);
record ServiceCarDto(string FrameNo,
    string? PlateNo,
    string? EngineNo,
    string? ModelCode,
    string? ColorCode,
    string? TradeMark,
    int? ProductYear,
    decimal CurrentKm,
    DateTime? WarrantyDate,
    string? CusName,
    string? CusMobile,
    string? MemberCarID = null,
    string? DealerCode = null,
    string? CusID = null,
    string? CarID = null,
    string? SalesCarID = null,
    string? DateBuyCar = null,
    string? InsNo = null,
    string? InsContractNo = null,
    string? InsStartDate = null,
    string? InsFinishedDate = null,
    string? Note = null,
    string? PlateColorCode = null,
    string? SerialNo = null,
    string? BatteryNo = null,
    string? ProductionCode = null,
    DateTime? CusConfirmedWarrantyDate = null,
    DateTime? WarrantyExpiresDate = null,
    decimal? WarrantyKM = null,
    DateTime? WarrantyRegistrationDate = null);
record PartInstanceImportLineDto(string? PartCode,
    string? LocationCode,
    string? StockNo,
    decimal Quantity);   // merge session-a
record PartInstanceImportDto(string? DealerCode,
    List<PartInstanceImportLineDto>? Lines);   // merge session-a
record PodFileLineDto(string? PartCode,
    string? DealerCode,
    string? PartOrderNo,
    DateTime? ApprovedDate,
    decimal? PriceVAT,
    decimal? Quantity);   // merge session-a
record PodFileBuildDto(List<PodFileLineDto>? Items);   // merge session-a
record DnpFileLineDto(string? TSTPartCode,
    DateTime? UpdateDateTime,
    decimal? TSTPrice,
    string? EngName);   // merge session-a
record DnpFileBuildDto(List<DnpFileLineDto>? Items);   // merge session-a
record ServicePartSyncLineDto(string? PartID,
    string? VieName,
    decimal? VAT,
    string? Unit,
    string? FlagInTST,
    decimal? MinQuantity,
    string? PartTypeID,
    string? Note,
    string? PartGroupCode);   // merge session-a
record ServicePartSyncDto(List<ServicePartSyncLineDto>? Items);   // merge session-a
record RoAttachmentFlagHmcLineDto(long Id,
    string? FlagHMC);   // merge session-a
record RoAttachmentFlagHmcDto(List<RoAttachmentFlagHmcLineDto>? Items);   // merge session-a
record RoAppointmentDto(string? AppId,
    bool? AllowOverwrite);   // merge session-a
record RoWarrantyPhotoTypeDto(string? ROWPTCode,
    string? ROWPTName,
    string? FlagActive);   // merge session-a
record SerMstLocationDto(string? LocationID,
    string? LocationCode,
    string? LocationName,
    string? StockNo,
    string? DealerCode,
    string? IsActive,
    string? LocationHight = null,
    string? LocationSurface = null,
    string? LocationType = null,
    DateTime? CreatedDate = null,
    string? CreatedBy = null,
    DateTime? LogLUDateTime = null,
    string? LogLUBy = null);   // merge session-a
record SerMstLocationImportRowDto(string? LocationCode,
    string? LocationName,
    string? LocationHight,
    string? LocationSurface,
    string? LocationType,
    string? StockNo);   // merge session-a
record PartInstanceImportRowDto(string? DealerCode,
    string? PartCode,
    string? LocationCode,
    string? StockInNo,
    string? Status,
    decimal Quantity,
    DateTime? DateIn,
    decimal? SIPrice,
    decimal? SOPrice,
    decimal? SIVAT);   // merge session-a
record RoMaintanceSettingDto(long? ROMSID,
    decimal? Km,
    string? Maintances,
    string? FlagActive);   // merge session-a
record RoMaintanceSettingSaveDto(string? DealerCode,
    List<RoMaintanceSettingDto>? Items);   // merge session-a
record JDPowerTermDtlDto(string? VIN,
    string? PlateNo,
    string? CusCode);   // merge session-a
record MstParamSaveByTypeDto(string? ParamType,
    List<MstParamDto>? Items,
    bool? AllowWipe);   // merge session-a
record RoHistoryDto(string? ROHID,
    string? ROID,
    string? Status,
    string? Reason,
    string? LogLUBy);   // merge session-a
record RoHistoryCreateDto(string? ROID,
    string? Status,
    string? UserCode,
    string? HistoryDate,
    string? Note);   // merge session-a
record InsuranceEditDto(string? InsNo,
    string? InsVieName,
    string? InsEngName,
    string? Address,
    string? Email,
    string? Telephone,
    string? Taxcode,
    string? Status,
    string? Fax = null,
    string? Website = null,
    string? Description = null);   // merge session-a
record StockOutEditDto(string? Status,
    string? Description,
    string? TruckNo,
    string? DriverName);   // merge session-a
record StockInAdjustFinishDto(string? NewStockInNo,
    string? AdjustmentBy,
    DateTime? AdjustmentDate,
    string? AdjustmentNote,
    string? OldStockInNo);   // merge session-a
record StockInStatusDto(string? NewStatus,
    bool IsRevert);   // merge session-a
record StockOutStatusDto(string? NewStatus,
    bool IsRevert,
    bool RunSideEffects);   // merge session-a
record RoStatusChangeDto(string? NewStatus,
    bool AllowUnguardedNotResponding);   // merge session-a
record EmailTemplateUpdateDto(string? DealerCode,
    string? TempSubject,
    string? TempBody,
    string? TempTypeEmail,
    string? TempFileAttachment,
    string? TempName = null);   // merge session-a + Wave 3 TempName
record CarUpdateByKeyDto(string? KeyType,
    string? PlateNo,
    string? FrameNo,
    string? DealerCode,
    string? CusID,
    string? TradeMarkCode);   // merge session-a
record CavityConflictDto(string? CavityID,
    DateTime From,
    DateTime To,
    long? AppId);   // merge session-a
record RoStatusByIdsDto(string? RoIdList);   // merge session-a
record StockInAdjustLineDto(string? PartCode,
    decimal Quantity);   // merge session-a
record StockInAdjustPrecheckDto(long OldStockInId,
    List<StockInAdjustLineDto>? Lines);   // merge session-a
record SharePartLineDto(string PartCode,
    string? PartName,
    string? Unit,
    decimal InStock,
    decimal QuantityShare,
    decimal MinQuantity,
    string? Remark);   // merge session-a
record HccNoShowResultDto(string ToStatus,
    string? Note = null);   // merge session-a
record SupplierPartOrderDto(string? SupplierID,
    string? OrderNo = null,
    string? OrderNoUser = null,
    DateTime? CreateDate = null,
    string? DealerCode = null,
    string? Status = null,
    DateTime? ReceivePartDate = null,
    DateTime? SendDate = null,
    string? UserCreate = null,
    string? UserApproved = null,
    DateTime? ApprovedDate = null,
    string? TypeOrder = null,
    string? HTCConfirm = null,
    string? PartialShipment = null,
    string? TypeTransport = null,
    string? VIN = null,
    string? ConfirmNo = null,
    string? CusCharges = null,
    List<SupplierPartOrderLineDto>? Lines = null);   // merge session-a
record EmailServerConfigDto(string? DealerCode,
    string? MailServerAddress,
    string? MailServerUser,
    string? MailServerPassword,
    string? Port,
    string? TimeOut,
    bool? EnableSSL,
    string? IdConfig = null);   // merge session-a
record EmailConfigSendAutoDto(string? DealerCode = null,
    string? AutoTime = null,
    DateTime? StartDate = null,
    DateTime? EndDate = null,
    string? Description = null,
    string? SendMode = null,
    string? IsActive = null,
    string? TypeEmail = null,
    DateTime? ConfigDate = null,
    string? AutoDate = null,
    string? AutoDay = null);   // merge session-a
record SupplierPartOrderLineDto(string PartCode,
    string? PartName,
    decimal Quantity,
    decimal DeliveryQuantity,
    decimal Price,
    decimal Amount,
    string? Note,
    string? PartID = null,
    decimal? Factor = null,
    decimal? Cost = null,
    decimal? VAT = null,
    decimal? Discount = null,
    string? Model = null,
    string? HTCConfirm = null,
    DateTime? LastDateDelivery = null,
    decimal? MIP = null,
    decimal? OO = null,
    decimal? BO = null,
    decimal? OH = null,
    decimal? SOQ = null,
    decimal? ICC = null);   // merge session-a
record ServicePartImportRowDto(string? PartCode,
    string? EngName,
    string? VieName,
    string? Unit,
    decimal? VAT,
    string? Model,
    decimal? MinQuantity,
    decimal? Cost,
    decimal? Price,
    string? GroupName,
    string? TypeName);   // merge session-a
record ServiceCarMemberDto(string? DealerCode, string? CusID, string? MemberCarID);
record ServiceCarMemberAndCustomerDto(string? DealerCode, string? CusID, string? MemberCarID, string? CusName,
    string? IDCardNo, string? ProvinceCode, string? DistrictCode, string? Tel, string? Mobile, string? CusAddress,
    string? Gender, DateTime? DOB);   // #962
record ServicePartImportRow(string? PartCode, string? PartName, string? Unit, decimal Price, decimal MinQuantity);
// #1176 SUA SAI PHAN LOAI #938: FrmImportPart.cs (CA HAI ban WinForm) goi THANG _mstService.Ser_Mst_Part_Import
// â€” CUNG MOT ham nguon voi kenh WS "import-catalog", KHONG PHAI hai kenh doc lap nhu #938 tung ket luan.
// Luoi Excel WinForm CO cot GroupName/TypeName (FrmImportPart.cs:59-60, "Loai vat tu"/"Loai hang") nen dung
// lai ServicePartImportRowDto (da du truong) thay vi ServicePartImportRow (thieu EngName/VAT/Model/Cost/Group/Type).
record ServicePartImportDto(List<ServicePartImportRowDto>? Rows);
// #255: thĂªm 2 trÆ°á»ng ngÆ°á»i liĂªn há»‡ â€” nguá»“n `FrmImportCustomer` kiá»ƒm chĂºng nĂªn file nháº­p CĂ“ chá»©a chĂºng.
// #258: thĂªm `PlateNo` â€” file nháº­p cá»§a nguá»“n CĂ“ cá»™t biá»ƒn sá»‘ (`TblSerCar.PlateNo`) vĂ  kiá»ƒm 2 máº«u + trĂ¹ng.
record ServiceCustomerImportRow(string? CusCode, string? CusName, string? Mobile, string? Tel, string? Address, string? Email,
    string? PlateNo = null,
    string? ContName = null, string? ContAddress = null);
record ServiceCustomerImportWsRow(string? CusName, string? TrademarkCode, string? ModelName, string? PlateNo, string? FrameNo,
    string? CusTypeName, string? Sex, string? Address, string? Tel, string? Mobile, string? Fax, string? Email,
    string? EngineNo, string? ProductYear, string? ColorCode,   // #939
    string? Website = null, string? Bank = null, string? BankAccountNo = null, string? TaxCode = null, string? IsContact = null,
    string? ContName = null, string? ContSex = null, string? ContAddress = null, string? ContTel = null,
    string? ContMobile = null, string? ContFax = null, string? ContEmail = null);   // #976
// #332: tao khach KEM danh sach xe (kenh may tinh bang). Gender: rong | "1" | "0".
record CustomerWithCarsDto(string? CusName, string? DealerCode, string? Address = null,
    string? Mobile = null, string? ContName = null, string? ContAddress = null, string? ContPhone = null,
    string? ProvinceCode = null, string? DistrictCode = null, string? Gender = null,
    string? IDCardNo = null, List<CustomerWithCarsCarDto>? Cars = null);
// 6 truong xe ma nguon chuan hoa; moi truong khac helper nhan null.
record CustomerWithCarsCarDto(string? FrameNo, string? PlateNo = null, string? PlateColorCode = null,
    string? ModelID = null, string? ColorCode = null, string? TradeMarkCode = null);

record ServiceCustomerImportDto(List<ServiceCustomerImportRow>? Rows);
record ServicePartOODto(string PartCode, string? PartName, string PlateNo, decimal QtyNeeded, string? Note, string? LoaiXe = null, string? CVDV = null, string? DealerCode = null, DateTime? NgayDatHang = null, DateTime? NgayVeDuKien = null, DateTime? NgayHenTra = null);
// #1490 Â§12: bá»• sung 5 trÆ°á»ng nguá»“n `Ser_Inv_StockInDetail` (PartID/Description/PlanLocationID + StockInNo/DealerCode).
// `LogLUDateTime`/`LogLUBy` do endpoint chá»¥p/ghi, khĂ´ng nháº­n tá»« client.
record ServiceStockInLineDto(string PartCode, string? PartName, decimal Quantity, decimal Price, decimal Vat = 0, string? ActualLocationCode = null,
    string? PartID = null, string? Description = null, string? PlanLocationID = null, string? StockInNo = null, string? DealerCode = null);
record StockDocVoidDto(string? ToStatus);
record ServiceStockInDto(string? SupplierCode, DateTime? StockInDate, List<ServiceStockInLineDto>? Lines, string? DealerCode = null);
// #1489 Â§12: bá»• sung 6 trÆ°á»ng nguá»“n `Ser_Inv_StockOutDetail` (PartID/PlanLocationID/ActualLocationID/PartPriceId
// + StockOutOrderID/StockOutOrderNo). `PartPrice`/`PartVAT`/`LogLU*` do endpoint chá»¥p/ghi, khĂ´ng nháº­n tá»« client.
record ServiceStockOutLineDto(string PartCode, string? PartName, decimal Quantity, decimal Price = 0, decimal Vat = 0,
    string? PartID = null, string? PlanLocationID = null, string? ActualLocationID = null, string? PartPriceId = null,
    string? StockOutOrderID = null, string? StockOutOrderNo = null);
record ServiceStockOutDto(string? ReceiverCode, DateTime? StockOutDate, List<ServiceStockOutLineDto>? Lines, string? StockOutType = null, string? DealerCode = null,
    string? CusID = null, string? UserCode = null, string? TruckNo = null);   // #995/#996
record ServiceModelDto(string ModelCode, string? ModelName, string? TradeMarkCode, string? ProductionCode, string? DealerCode, string? ModelID, string? IsActive = null, string? FlagActive = null, DateTime? CreatedDate = null, string? CreatedBy = null, DateTime? LogLUDateTime = null, string? LogLUBy = null);   // merge: ModelID (master) + IsActive (session-a) + Â§12
record ServiceModelImportRow(string? ModelCode, string? ModelName, string? TradeMarkCode, string? ProductionCode, string? DealerCode);
record ServiceModelImportDto(List<ServiceModelImportRow>? Rows);
record ServiceItemDto(string SerCode, string? SerName, decimal Cost, decimal Price, string? Model, decimal Vat, string? Note,
    // #297: 5 truong that cua TblSerMSTService (SerName/Cost/Price... bi GHI DE neu ma trung cong bao hanh).
    string? DealerCode = null, string? SerTypeID = null, decimal? StdManHour = null,
    decimal? Factor = null, string? Status = null);
record WarrantyWorkDealerDto(string? DealerCode, List<string?>? ROWWorkCodes);   // #397
record ServiceItemImportRow(string? SerCode, string? SerName, decimal Cost, decimal Price, string? Model, decimal Vat, string? Note);
record ServiceItemImportDto(List<ServiceItemImportRow>? Rows);
// merge master+session-a: há»£p tham sá»‘ record (chĂº thĂ­ch nguá»“n xem lá»‹ch sá»­ git hai nhĂ¡nh)
record SmsTemplateDto(string SmsType,
    string? SmsName,
    string? SmsBody,
    string? DealerCode = null,
    string? IsActive = null);
record EmailTemplateDto(string TempTypeEmail,
    string? TempName,
    string? TempSubject,
    string? TempBody,
    string? TempFileAttachment,
    string TempType = null,
    string? FileAttachment = null,
    string? DealerCode = null,
    string? TempIDEmail = null);
record EmailTemplateSourceDto(string? DealerCode = null,
    string? TempIDEmail = null,
    string? TempName = null,
    string? TempSubject = null,
    string? TempBody = null,
    string? TempTypeEmail = null,
    string? FileAttachment = null,
    long? TempFileBytes = null);   // merge session-a
record ReportKpiUpdateDto(decimal? AdvisoryNumber = null,
    decimal? EnginerNumber = null,
    decimal? EnginerBP = null,
    decimal? StaffOrther = null,
    decimal? CavityRONumber = null,
    decimal? CavityBPNumber = null,
    decimal? CavityParkingNumber = null,
    decimal? WorkDayQty = null,
    decimal? WorkHourQty = null,
    string? PartnerUserCode = null);   // merge session-a
record CampaignMarketingCreateDto(string? CamMarketingNo = null,
    string? CamName = null,
    string? CamDesc = null,
    string? EffDateStart = null,
    string? EffDateEnd = null,
    string? WarrantyDateStart = null,
    string? WarrantyDateEnd = null,
    string? ConditionVin = null,
    string? ConditionPlateNo = null,
    string? ConditionDealer = null,
    string? CamMarketingStatus = null);   // merge session-a
record DeliveryLocationUpdDto(string? DeliveryLocationName = null,
    string? FlagActive = null,
    string? Ft_Cols_Upd = null,
    string? PartnerUserCode = null);   // merge session-a
record SerLocationDto(string? DealerCode = null,
    string? LocationID = null,
    string? LocationCode = null,
    string? LocationName = null,
    string? StockNo = null,
    string? IsActive = null);   // merge session-a
record CusServiceFactorRowDto(string? SerID = null,
    string? CusTypeID = null,
    string? DealerCode = null,
    decimal? Factor = null);   // merge session-a
record CusServiceFactorUpdateDto(string? SerID = null,
    string? DealerCode = null,
    List<CusServiceFactorRowDto>? Rows = null);   // merge session-a
record CusPartFactorRowDto(string? PartID = null,
    string? CusTypeID = null,
    string? DealerCode = null,
    decimal? Factor = null);   // merge session-a
record CusPartFactorUpdateDto(string? PartID = null,
    string? DealerCode = null,
    List<CusPartFactorRowDto>? Rows = null);   // merge session-a
record CamContactRowDto(string? CusID = null,
    string? CarID = null,
    string? Status = null,
    DateTime? ContactDate = null,
    string? Remark = null);   // merge session-a
record PartnerCarDto(string? DealerCode = null,
    string? PlateNo = null,
    string? CusID = null,
    string? FrameNo = null,
    string? EngineNo = null,
    string? ColorCode = null,
    string? ModelID = null,
    string? TradeMarkCode = null,
    string? ProductYear = null,
    string? CurrentKm = null,
    string? InsNo = null,
    string? InsContractNo = null,
    string? InsStartDate = null,
    string? InsFinishedDate = null,
    string? WarrantyRegistrationDate = null,
    string? DateBuyCar = null,
    string? SalesCarID = null,
    string? Note = null,
    string? PartnerUserCode = null);   // merge session-a
record PartnerCustomerDto(string? DealerCode = null,
    string? CusName = null,
    string? CusTypeID = null,
    string? IsNormal = null,
    string? Sex = null,
    string? Address = null,
    string? Tel = null,
    string? Mobile = null,
    string? Fax = null,
    string? Email = null,
    string? TaxCode = null,
    string? Bank = null,
    string? BankAccountNo = null,
    string? Website = null,
    string? Note = null,
    string? OrgTypeID = null,
    string? ContName = null,
    string? ContSex = null,
    string? ContTel = null,
    string? ContMobile = null,
    string? ContFax = null,
    string? ContEmail = null,
    string? ContAddress = null,
    string? IsContact = null,
    string? DOB = null,
    string? IsActive = null,
    string? PartnerUserCode = null);   // merge session-a
record CarSvSerCarUpdateDto(string? Key = null,
    string? FrameNo = null,
    string? PlateNo = null,
    string? TradeMarkCode = null,
    string? CusName = null,
    string? Sex = null);   // merge session-a
record EmailAutoTempDto(string? BatchId = null,
    string? DealerCode = null,
    string? CusID = null,
    string? AutoTempID = null,
    string? CusEmail = null,
    string? Subject = null,
    string? Body = null,
    string? CurrentDate = null,
    string? TypeEmail = null,
    string? ConfigAutoID = null,
    string? Status = null,
    string? SendType = null,
    string? Remark = null);   // merge session-a
record SmsBatchStatusDto(string? ToStatus);

// #231: `PerformBy` = ngÆ°á»i báº¥m huá»· (nguá»“n truyá»n `SystemGlobal.Instance.user.UserCode`);
//       `AccountCode` = tĂ i khoáº£n SMS Ä‘ang Ä‘Äƒng nháº­p, dĂ¹ng cho hĂ ng rĂ o quyá»n (bá» trá»‘ng = bá» qua kiá»ƒm).
record SmsBatchCancelDto(string? PerformBy = null, string? AccountCode = null);
static class SmsCost
{
    // TConst.SMSMix
    public const int AnsiMaxPartFull = 160;
    public const int AnsiMaxPartSplit = 153;
    public const int UnicodeMaxPartFull = 70;
    public const int UnicodeMaxPartSplit = 67;
    public const int MaxPart = 6;
    public const int AnsiMaxPartFullQCVN_VT = 122;
    public const int TryCountMax = 1;
    public static int AnsiMax => AnsiMaxPartSplit * MaxPart;        // 918
    public static int UnicodeMax => UnicodeMaxPartSplit * MaxPart;  // 402

    /// <summary>Suy tin khĂ´ng dáº¥u: má»i kĂ½ tá»± &lt;= 127. â ï¸ SUY LUáº¬N, nguá»“n Ä‘á»c cá» nĂ y tá»« DB.</summary>
    public static bool DetectAnsi(string contents) => contents.All(ch => ch <= 127);

    public static int MaxLength(bool isAnsi) => isAnsi ? AnsiMax : UnicodeMax;

    /// <summary>Chia ná»™i dung dĂ i thĂ nh NHIá»€U TIN (SmsSplitContents) â€” má»—i tin tá»‘i Ä‘a 6 pháº§n.</summary>
    public static List<string> Split(string contents, bool isAnsi)
    {
        var max = MaxLength(isAnsi);
        var result = new List<string>();
        if (string.IsNullOrEmpty(contents)) return result;
        var n = contents.Length / max;
        for (var i = 0; i < n; i++) result.Add(contents.Substring(i * max, max));
        if (n * max < contents.Length) result.Add(contents.Substring(n * max));
        return result;
    }

    /// <summary>CĂ´ng thá»©c CHUáº¨N (SmsGetMsgCost): sá»‘ pháº§n tin.</summary>
    public static int PartsNormal(int len, bool isAnsi)
    {
        if (len < 1) return 0;
        return isAnsi
            ? (len <= AnsiMaxPartFull ? 1 : (len - 1) / AnsiMaxPartSplit + 1)
            : (len <= UnicodeMaxPartFull ? 1 : (len - 1) / UnicodeMaxPartSplit + 1);
    }

    /// <summary>
    /// CĂ´ng thá»©c tin QUáº¢NG CĂO (SmsGetMsgCostQC â€” báº£n LIVE).
    /// â ï¸ TWIN: báº£n cháº¿t `SmsGetMsgCostQC_Old20171028` Ă¡p báº­c thang cho MobiFone/Viettel/Vinaphone;
    /// báº£n LIVE Ä‘Ă£ COMMENT 3 máº¡ng Ä‘Ă³, CHá»ˆ cĂ²n VietNamMobile. Port theo dĂ²ng ÄANG CHáº Y.
    /// </summary>
    public static int PartsQC(int len, bool isAnsi, string? telCo)
    {
        if (len < 1) return 0;
        if (!string.Equals(telCo, "VIETNAMOBILE", StringComparison.OrdinalIgnoreCase))
            return PartsNormal(len, isAnsi);
        if (len <= 122) return 1;
        if (len <= 268) return 2;
        if (len <= 421) return 3;
        if (len <= 574) return 4;
        return isAnsi
            ? (len <= AnsiMaxPartFullQCVN_VT ? 1 : (len - AnsiMaxPartSplit) / AnsiMaxPartSplit + 1 + 1)
            : (len <= UnicodeMaxPartFull ? 1 : (len - 1) / UnicodeMaxPartSplit + 1);
    }

    public static int Parts(int len, bool isAnsi, string? batchType, string? telCo) =>
        string.Equals(batchType, "QC", StringComparison.OrdinalIgnoreCase)
            ? PartsQC(len, isAnsi, telCo) : PartsNormal(len, isAnsi);
}

// #229: 6 trÆ°á»ng Ä‘áº§u lĂ´/ngÆ°á»i gá»­i thĂªm á»Ÿ CUá»I record (tham sá»‘ tuá»³ chá»n â‡’ khĂ´ng vá»¡ lá»i gá»i cÅ©).
//  SenderKind chá»‰ nháº­n Ä‘Ăºng 2 giĂ¡ trá»‹ háº±ng cá»§a nguá»“n: "BrandName" hoáº·c "Äáº§u sá»‘" (SmsSendKey, Constants.cs:441).
record SmsSendDto(string? SmsType, string? Content, List<string>? Mobiles, bool? ToAllCustomers, bool? FlagANSI = null, string? TelCo = null, string? BatchType = null, string? CostType = null, string? ProjectCode = null, decimal UnitPrice = 0,
    string? SenderKind = null, string? BrandName = null, string? SupplierPhoneNo = null, string? AccountCode = null, string? CreatedBy = null, DateTime? EffectDTime = null,
    // #299: chon mau SMS theo DAI LY gui (mau la cua tung dai ly), khong con lay mau toan cuc.
    string? DealerCode = null);

// #229: ngá»¯ cáº£nh ngÆ°á»i nháº­n dĂ¹ng Ä‘á»ƒ thay biáº¿n ná»™i dung + Ä‘á»• 7 cáº·p A10..A16 cá»§a nguá»“n.
record SmsCtx(string? CusCode, string? CusName, string? Address, string? CarId, string? PlateNo, string? TradeMark, string? ModelCode);
record SmsEstimateDto(string? Content, bool? FlagANSI, string? TelCo, string? BatchType, decimal UnitPrice, int? RecipientCount);
record ServiceQuotationDto(string? RONo, string? Vin, string? PlateNo, string? CusName, decimal Discount, string? Note, List<SqLaborDto>? Labors, List<SqPartDto>? Parts,
    /// Má»©c kháº¥u trá»« báº£o hiá»ƒm â€” CHá»ˆ há»£p lá»‡ khi bĂ¡o giĂ¡ cĂ³ dĂ²ng ExpenseType="ROInsurance" (luáº­t checkInsuranceDeductible).
    decimal InsuranceDeductible = 0);
record SqLaborDto(string SerCode, string? SerName, decimal StdManHour, decimal ActManHour, decimal Factor, decimal Price, decimal Vat,
    string? ExpenseType = null,      // "ROInsurance" = dĂ²ng do báº£o hiá»ƒm chi tráº£
    decimal InsurancePrice = 0);     // pháº§n báº£o hiá»ƒm chi tráº£ cho dĂ²ng nĂ y
record SqPartDto(string PartCode, string? PartName, decimal Quantity, decimal Price, decimal Vat,
    string? ExpenseType = null,      // "ROInsurance" = dĂ²ng do báº£o hiá»ƒm chi tráº£
    decimal InsurancePrice = 0);     // pháº§n báº£o hiá»ƒm chi tráº£ cho dĂ²ng nĂ y
record ServiceQuotationStatusDto(string Status);
record WarrantyRegRowDto(string? FrameNo, string? WarrantyRegDate);
record OsCarSalesUpdDto(string? FrameNo, string? DealerCode, DateTime? WarrantyRegistrationDate,
    DateTime? WarrantyExpiresDate, DateTime? CusConfirmedWarrantyDate, string? FlagDelete, string? LogLUBy);   // #950
record DealPriceFixDto(long Id, decimal NewPrice);
record ContractSmFixDto(long Id, string? NewSmCode);
record SalesmanDeptFixDto(long Id, string? DepartmentCode, string? SalesType);
record CusInvoiceFixDto(long Id, string? CusInvoiceNo, string? CusInvoiceDate);
record PlateNoFixDto(long Id, string? PlateNo);
record MaintSupplyDto(string Code, string? Name, string? StandardUnit, string? CommonUnit);
// merge master+session-a: há»£p tham sá»‘ record (chĂº thĂ­ch nguá»“n xem lá»‹ch sá»­ git hai nhĂ¡nh)
record ServicePackageDto(string? ServicePackageNo,
    string? ServicePackageName,
    List<SpSvcDto>? Services,
    List<SpPartDto>? Parts,
    long? ServicePackageID = null,
    string? DealerCode = null,
    int? TakingTime = null,
    string? Description = null,
    string? Creator = null,
    string? CreatedDate = null,
    string? IsPublicFlag = null,
    string? IsUserBasePrice = null,
    string PackageNo = null,
    string? PackageName = null);
record SpSvcDto(string SerCode,
    string? SerName,
    decimal Price,
    decimal Factor,
    decimal? ActManHour = null,
    decimal? VAT = null,
    string? Note = null,
    string? ExpenseType = null,
    string? ROType = null);
record SpPartDto(string PartCode,
    string? PartName,
    decimal Price,
    decimal Factor,
    decimal? Quantity = null,
    decimal? VAT = null,
    string? Note = null,
    string? ExpenseType = null);
record SerInsuranceDto(string? InsNo,
    string? InsVieName,
    string? InsEngName,
    string? Address,
    string? Email,
    string? Telephone,
    string? Fax,
    string? Taxcode,
    string? Description,
    string? FlagActive,
    string? Website = null,
    string? DealerCode = null,
    string? Phone = null);
record SerInsuranceContractDto(string? InContractCode,
    string? InContractNo,
    string? TypePayment,
    DateTime? StartDate,
    DateTime? FinishDate,
    string? InsNo,
    decimal PaymentLimit,
    string? FlagActive,
    string? DealerCode = null);
record ServicePackageUpdateDto(string? PackageNo,
    string? DealerCode,
    string? PackageName,
    string? TakingTime,
    string? Description,
    string? Creator,
    DateTime? CreatedDate,
    string? IsPublicFlag,
    string? IsUserBasePrice,
    List<SpSvcDto>? Services = null,
    List<SpPartDto>? Parts = null);   // merge session-a
record MstUnitPriceGpsDto(string? ContractNo, decimal UnitPrice, DateTime? EffStartDate, string? FlagActive);
record UnitPriceGpsUpdateDto(string? FtColsUpd, string? ContractNo = null, decimal UnitPrice = 0, DateTime? EffStartDate = null);
record StockOutOrderStatusDto(string? ToStatus);
record SerStockOutOrderDto(string? DealerCode, DateTime? StockOutOrderTime, string? CusName, string? Address, string? Phone, string? Mobile, string? Description, List<SerStockOutOrderLineDto>? Lines,
    DateTime? RequestDeliveryTime = null, string? Priority = null, string? BackOrderIndex = null, string? UserCode = null, string? CusID = null, string? QuoteID = null);   // #370
// #293: sua lenh xuat kho - 12 truong cua SerStockOutOrderUpdate.
record SerStockOutOrderUpdateDto(string? OrderNo, DateTime? OrderDate = null, DateTime? RequestDeliveryTime = null,
    string? Priority = null, string? Description = null, string? BackOrderIndex = null, string? Status = null,
    string? UserCode = null, string? CusID = null, string? DealerCode = null, string? RONo = null,
    string? StockOutType = null);
record SerStockOutOrderLineDto(string? PartCode, string? PartName, string? Unit, decimal OrderQuantity);
record SerStockOutOrderSvDto(string? DealerCode, DateTime? StockOutOrderTime, string? RONo, string? CusName, string? Description, List<SerStockOutOrderLineDto>? Lines,
    DateTime? RequestDeliveryTime = null, string? Priority = null, string? BackOrderIndex = null, string? UserCode = null, string? CusID = null, string? QuoteID = null);   // #370
record SalesManCertificateDto(string? SMHyundaiCode, string? CertificateCode, string? CertificateName, string? SMType, string? DepartmentCode, string? DealerCode, DateTime? EffStartDate, DateTime? EffEndDate, string? FlagActive, string? SMCerNo = null, string? Remark = null);
record SalesManCertificateCreateMultiRowDto(string? SMHyundaiCode, string? CertificateCode, string? CertificateName, string? SMType, string? DepartmentCode, string? DealerCode, DateTime? EffStartDate, DateTime? EffEndDate, string? Remark);   // #5844
record SalesManCertificateUpdateMultiRowDto(string? SMCerNo, DateTime? EffStartDate, DateTime? EffEndDate);   // #5846
record TrainingCourseDto(string? TrainingUserCode, string? TrainingName, string? Department, string? DealerCode, string? TrainerCode, string? TrainerName, string? Description, string? FlagActive);
record TrainingParticipantDto(string? SMHyundaiCode, DateTime? OrganizeDate, string? FormalityTraining, string? Place, string? ResultIn, string? ResultOut, string? TrainingDtlCode = null, string? SMName = null, string? FlagActive = null);
record TrainingParticipantCreateMultiRowDto(string? TrainingCode, string? SMHyundaiCode, DateTime? OrganizeDate, string? FormalityTraining, string? Place, string? ResultIn, string? ResultOut, string? FlagActive);   // #5848
record TrainingParticipantUpdateByCodeDto(string? TrainingDtlCode, string? TrainingCode, string? SMHyundaiCode, DateTime? OrganizeDate, string? FormalityTraining, string? Place, string? ResultIn, string? ResultOut);   // #5850
record RedeemRequestDto(string? ReqRedeemNo, DateTime? CreatedDate, string? DealerCode, string? Note, List<RedeemRequestLineDto>? Lines, string? Remark = null);
record RedeemRequestLineDto(string? VIN, string? CarId, string? RedeemType, DateTime? DMReqDate = null, string? DealerCode = null, string? DRListCode = null, string? MortageBankCode = null, string? ReqRMNo = null, string? Remark = null, DateTime? CDRLCreatedDate = null, string? MMSDocReqIdx = null);
record RedeemInvoiceRequestDto(string? ReqRDInvoiceNo, DateTime? CreatedDate, string? DealerCode, string? Note, List<RedeemInvoiceRequestLineDto>? Lines);
record RedeemInvoiceRequestLineDto(string? VIN, string? CarId, string? ReqType, string? CarDocReqTypeCRR = null);
record DealerSalesManDto(string? SMCode, string? SMHyundaiCode, string? SMName, string? DealerCode, string? SMEmail, string? SMPhoneNo, string? IdentityCardNo, string? SMGender, string? ProvinceCode, string? QualificationCode, DateTime? StartDate, DateTime? EndDate, string? SMStatus, DateTime? CreatedDate = null, string? CreatedBy = null, DateTime? LogLUDateTime = null, string? LogLUBy = null);
record CustomerVisitDto(string? CusVisitCode, string? DealerCode, string? Gender, string? RangeAgeCode, string? ModelCode, string? FlagActive = null, DateTime? VisitDTime = null);
record ServiceTradeMarkDto(string? TradeMarkCode, string? TradeMarkName, string? FlagActive, string? DealerCode = null, string? Logo = null, DateTime? CreatedDate = null, string? CreatedBy = null, DateTime? LogLUDateTime = null, string? LogLUBy = null, DateTime? CreatedAt = null, DateTime? UpdatedAt = null);   // #915 DealerCode, #1508 Logo
record TstExchangeUnitDto(string? TSTPartCode, string? VieName, string? TSTUnit, string? DMSUnit, decimal ExchangeRate, string? FlagActive);
record TstPartSyncDto(string? TSTPartCode, decimal TSTPrice);
// merge master+session-a: há»£p tham sá»‘ record (chĂº thĂ­ch nguá»“n xem lá»‹ch sá»­ git hai nhĂ¡nh)
record TstPartDto(string? TSTPartCode,
    string? VieNameHTC,
    string? VieName,
    string? EngName,
    string? Unit,
    decimal VAT,
    decimal TSTPrice,
    string? PartGroup,
    string? PartType,
    string? FlagActive,
    decimal? MinOrderQuantity = null,
    decimal? TSTPriceList = null,
    decimal? TSTPriceUrgent = null,
    decimal? TSTPriceWarranty = null,
    decimal? TaxRate = null,
    string? DongAnhStockStatus = null,
    string? CaiMepStockStatus = null,
    string? HoChiMinhStockStatus = null,
    string? TSTPartCodeNew = null,
    string? TSTPartCodeOld = null,
    string? Remark = null,
    string? ModelList = null,
    decimal? Length = null,
    decimal? Width = null,
    decimal? Height = null,
    decimal? TSTPriceBefore = null,
    decimal? TSTCost = null,
    DateTime? DateEffect = null,
    string? TSTUnit = null,
    string? GroupCode = null,
    string? GroupName = null,
    string? TypeCode = null,
    string? TypeName = null,
    decimal? TSTWarrantyPrice = null,
    decimal? TSTUrgentPrice = null,
    string? UpdateBy = null,
    DateTime? UpdateDateTime = null,
    string? LUBy = null);
record TechnicalLibraryDto(string? DealerCode,
    string? PlateNo,
    string? Model,
    string? Engine,
    string? Gear,
    string? ReRepairType,
    string? ReRepairRemark,
    string? ReRepairReason,
    string? ReRepairSolution,
    string? ExclusionTest,
    string? ReRepairFeedback = null,
    string? Version = null,
    string? Type = null);
record SerSupplierDto(string? SupplierCode,
    string? SupplierName,
    string? Address,
    string? Phone,
    string? Fax,
    string? FlagActive,
    string? ContactName = null,
    string? ContactPhone = null,
    string? DealerCode = null,
    DateTime? CreatedAt = null,
    DateTime? UpdatedAt = null,
    DateTime? CreatedDate = null,
    string? CreatedBy = null,
    DateTime? LogLUDateTime = null,
    string? LogLUBy = null);
record StockAdjDto(string? StockAdjNo,
    string? StorageCode,
    string? DealerCode,
    DateTime? StockAdjDate,
    string? Remark,
    List<StockAdjLineDto>? Lines,
    string? UserCreate = null,
    DateTime? StockOutDate = null);
record StockAdjLineDto(string? PartCode,
    string? PartName,
    string? Unit,
    decimal QtyBalance,
    decimal QtyAdjust,
    string? BalanceLocation = null,
    string? InStockLocation = null,
    string? PartID = null);
record SerServiceTypeDto(string? TypeName,
    string? FlagActive,
    string? DealerCode = null,
    DateTime? CreatedDate = null,
    string? CreatedBy = null,
    DateTime? LogLUDateTime = null,
    string? LogLUBy = null,
    DateTime? CreatedAt = null,
    DateTime? UpdatedAt = null);
record SerStockDto(string? StockNo,
    string? StockName,
    string? Contact,
    string? Address,
    string? Email,
    string? FlagActive,
    string? TelePhone = null,
    string? Fax = null,
    string? Mobi = null,
    string? Manager = null,
    string? Description = null,
    string? DealerCode = null,
    DateTime? CreatedAt = null,
    DateTime? UpdatedAt = null,
    DateTime? CreatedDate = null,
    string? CreatedBy = null,
    DateTime? LogLUDateTime = null,
    string? LogLUBy = null);
record SerPartTypeDto(string? TypeName,
    string? FlagActive,
    string? TypeCode = null,
    string? DealerCode = null,
    DateTime? CreatedDate = null,
    string? CreatedBy = null,
    DateTime? LogLUDateTime = null,
    string? LogLUBy = null);
record TstMstPartGroupDto(string? GroupCode,
    string? GroupName,
    string? FlagActive,
    DateTime? CreatedDate = null,
    string? CreatedBy = null,
    DateTime? LogLUDateTime = null,
    string? LogLUBy = null);   // merge session-a
record TstMstPartTypeDto(string? TypeCode,
    string? TypeName,
    string? FlagActive,
    DateTime? CreatedDate = null,
    string? CreatedBy = null,
    DateTime? LogLUDateTime = null,
    string? LogLUBy = null);   // merge session-a
record TstHtvNameDto(string? TSTPartCode,
    string? VieName);   // merge session-a
record RoAttachmentDto(string? RONo,
    string? ImageName,
    string? ImagePath = null);   // merge session-a
record RoAttachmentTypeDto(string? AttachmentType,
    string? ROWPTCode,
    string? Remark);   // merge session-a
record RoAttachmentImagePathDto(long Id,
    string? ImagePath);   // merge session-a
record TechnicalLibraryApproveDto(string? Remark);   // merge session-a
record EngineerUpdateDto(string? EngineerNo,
    string? EngineerName,
    string? DealerCode,
    string? FlagActive,
    string? GroupRCode = null);   // merge session-a
record MstDeliveryFormDto(string? DeliveryFormCode,
    string? DeliveryFormName,
    string? FlagActive,
    DateTime? CreatedDate = null,
    string? CreatedBy = null,
    DateTime? LogLUDateTime = null,
    string? LogLUBy = null);   // merge session-a
record MstOrderComplainTypeDto(string? OrderComplainType,
    string? OrderComplainTypeName,
    string? FlagActive,
    DateTime? CreatedDate = null,
    string? CreatedBy = null,
    DateTime? LogLUDateTime = null,
    string? LogLUBy = null);   // merge session-a
record SerReceptionErrorDto(string? ReceptionErrorCode,
    string? ReceptionErrorName,
    string? Remark,
    string? FlagActive,
    DateTime? CreatedDate = null,
    string? CreatedBy = null);   // merge session-a
record MstOrderComplainImageTypeDto(string? OrderComplainImageType,
    string? OrderComplainImageName,
    string? FlagActive,
    DateTime? CreatedDate = null,
    string? CreatedBy = null,
    DateTime? LogLUDateTime = null,
    string? LogLUBy = null);   // merge session-a
record ReceptionAttachFileMstDto(string? ReceptionAttachFileNo,
    string? FilePath,
    string? FileName);   // merge session-a
record ReceptionFAudTypeMstDto(string? ReceptionFAudType,
    string? ReceptionFAudTypeName,
    string? FlagActive,
    string? Remark,
    DateTime? CreatedDate = null,
    string? CreatedBy = null);   // merge session-a
record ReceptionFAuditMstDto(
    string? ReceptionFAudCode,
    string? ReceptionFAudType,
    string? ReceptionFAudName,
    string? FlagActive = null,
    int? Idx = null,
    string? Remark = null,
    DateTime? CreatedDate = null,
    string? CreatedBy = null);
record SerAppTypeMstDto(
    string? AppTypeCode,
    string? AppTypeName,
    string? FlagActive = null,
    DateTime? CreatedDate = null,
    string? CreatedBy = null,
    DateTime? LogLUDateTime = null,
    string? LogLUBy = null);   // #Round161 Â§12
record NetworkMstDto(
    string? NetworkID,
    string? NetworkName,
    string? GroupNetworkID = null,
    string? CoreAddr = null,
    string? PingAddr = null,
    string? XSysAddr = null,
    string? WSUrlAddr = null,
    string? DBUrlAddr = null,
    string? WAUrlAddr = null,
    string? FlagActive = null,
    DateTime? CreatedDate = null,
    string? CreatedBy = null,
    DateTime? LogLUDateTime = null,
    string? LogLUBy = null);   // #Round161 Â§12
record MstStaffDto(
    string? StaffCode,
    string? StaffName,
    string? FlagActive = null,
    DateTime? CreatedDate = null,
    string? CreatedBy = null,
    DateTime? LogLUDateTime = null,
    string? LogLUBy = null);   // merge session-a
record JDPowerTermDto(string? JDPTermCode, string? JDPTermName, DateTime? StartDate, DateTime? EndDate, string? FlagActive, List<string>? Vins = null);
record PdiPaymentImportDto(List<PdiPaymentRowDto>? Rows);
record PdiPaymentRowDto(string? VIN, string? ModelCode, string? SpecCode, string? ColorExtName, string? StorageCodeInit, string? DealerCode, DateTime? StoreDate, DateTime? DeliveryOutDate);
/// <summary>#B22: `strTypeStatus` cá»§a nguá»“n quyáº¿t Ä‘á»‹nh GHI Cá»˜T NĂ€O â€” TConst.CarCarTypeStatus: TTC | CPTC.</summary>
record CarStatusImportDto(List<CarStatusRowDto>? Rows, string? TypeStatus = null);
/// <summary>#B23: xĂ¡c nháº­n giao xe tá»›i Ä‘áº¡i lĂ½ â€” ngĂ y xuáº¥t kho (ghi cĂ³ Ä‘iá»u kiá»‡n) + ngĂ y káº¿t thĂºc giao.</summary>
record BigUpdateCdodDto(DateTime? DeliveryOutDate, DateTime? DeliveryEndDate);
record CarStatusRowDto(string? CarId, string? TTCStatus, string? CPTCStatus);
/// <summary>LĂ´ mĂ£ xe Ä‘á»ƒ huá»· / phá»¥c há»“i hĂ ng loáº¡t (tÆ°Æ¡ng á»©ng lÆ°á»›i cá»§a FrmCapNhatTTHuyXe).</summary>
record CarIdBatchDto(List<string>? CarIds);
record CarActiveRowDto(string? CarId, string? Vin, string? FlagActive);
record CarActiveImportDto(List<CarActiveRowDto>? Rows);
record CarSpecUpdImportDto(List<CarSpecUpdRowDto>? Rows);
record CarSpecUpdRowDto(string? CarId, string? SpecCode);
record SoEditPenaltyDto(List<SoEditPenaltyRowDto>? Lines);
record SoEditPenaltyRowDto(string? SOCode, decimal PenalizeActual);
record RegistrationInfoDto(string? RegistYear, string? ProvinceCode, string? ProvinceName, int Qty, decimal RegistPercent, decimal TotalAmount, string? FlagActive);
record CabinCertificateDto(string? CabinCertificateNo, string? CarType, string? FlagActive);
record DeviceTypeDto(string? DeviceTypeCode, string? DeviceTypeName, string? FlagActive);
record DeviceTypeSpecDto(string? DeviceTypeCode, string? DeviceTypeName, string? SpecCode, string? SpecDescription, string? FlagActive);
record DeviceTypeSpecUpdateDto(string? FtColsUpd, string? FlagActive = null);
record PRDiscountImportDto(List<PRDiscountRowDto>? Rows);
record PRDiscountRowDto(string? PRDiscountNo, string? VIN, decimal AmountHTCAppr);
record PaymentReqDiscountVinDto(string? Vin, string? CarId, string? SpecCode, string? SpecDescription, DateTime? DeliveryOutDate, DateTime? DeliveryEndDate, DateTime? DeliveryDate, string? DlrContractNo, string? SMName, DateTime? CusInvoiceDate, decimal UnitPriceActual, decimal AmountDealerRequest, string? CustomerName, DateTime? HTCApprDate);
record PaymentReqDiscountDto(string? PRDiscountNo, string? DealerCode, string? SPCode, string? Remark, List<PaymentReqDiscountVinDto>? Lines, string? AreaCode);
record PrdHtcAmountLineDto(string? Vin, decimal AmountHTCAppr, DateTime? HTCApprDate = null, string? CustomerName = null, decimal? AmountDealerRequest = null);
record PrdHtcAmountDto(List<PrdHtcAmountLineDto>? Lines);
record SPSupportRetailRowDto(string? Vin, string? SPSRCode, string? DealerCode, string? SpecCode, string? ModelCode, string? PRDiscountNo, decimal AmountSupport, DateTime? DateSupport, DateTime? DateFullStatus, string? HTCInvoiceNo, DateTime? HTCInvoiceDate, string? Remark, DateTime? HTCDatePayment = null, decimal? AmountHTCAppr = null, DateTime? LogLUDateTime = null, string? LogLUBy = null);
record CarVinMasterImportDto(string? Vin, string? ModelCode, string? SpecCode, string? DealerCode, string? ColorCode, string? CarId = null, DateTime? StoreDate = null, DateTime? TaxPaymentDate = null, DateTime? CQStartDate = null, string? ProductionMonth = null, string? RootSpec = null, DateTime? MapVINDate = null, string? CONo = null, DateTime? CODate = null, string? TypeCB = null, string? ProductionYearActual = null, string? Location = null, string? CabinCONo = null, string? InvoiceSpecName = null, string? InvoiceFactorySearch = null, DateTime? DateExpiredDlvCar = null, string? MapVINBy = null, string? VINListNo = null, string? HMCOrderNo = null, string? HMCUnitOrderNo = null, string? StorageCodeInit = null, DateTime? CustomsClearanceDate = null, string? WorkOrderNoTemp = null, string? CarCancelType = null, DateTime? CQEndDate = null, DateTime? DocDeliveryReqDate = null, string? MapVINStorage = null, string? MapVINType = null, string? SOCode = null, decimal? UnitPriceActual = null, string? VINYear = null, DateTime? DepositDutyEndDate = null, decimal? UnitPriceInit = null, string? CPTCStatus = null, string? TTCStatus = null, string? FlagActive = null, string? FlagEarlyCancel = null, DateTime? DateExpiredPmtGrt = null, DateTime? DateExpiredPmtCL = null, DateTime? DateExpiredInvoice = null, string? FlagPmtDelayDone = null, string? CabinCertificateNo = null, DateTime? CabinCertificateDate = null, string? CabinInvoiceNo = null, DateTime? CabinInvoiceDate = null);   // #B248, #B323, #B332, #B360, Â§12 ProductionYearActual, Location, CabinCONo, InvoiceSpecName, InvoiceFactorySearch, DateExpiredDlvCar, MapVINBy, VINListNo, HMCOrderNo, HMCUnitOrderNo, StorageCodeInit, CustomsClearanceDate, WorkOrderNoTemp, CarCancelType, CQEndDate, DocDeliveryReqDate, MapVINStorage, MapVINType, SOCode, UnitPriceActual, VINYear, DepositDutyEndDate, UnitPriceInit, CPTCStatus, TTCStatus, DateExpiredPmtGrt, DateExpiredPmtCL, DateExpiredInvoice, FlagPmtDelayDone, CabinCertificateNo, CabinCertificateDate, CabinInvoiceNo, CabinInvoiceDate
/// <summary>#B19: cáº­p nháº­t sá»‘ váº­n Ä‘Æ¡n + ngĂ y háº¿t tháº¿ cháº¥p + ngĂ¢n hĂ ng nháº­n há»“ sÆ¡ cá»§a má»™t VIN.</summary>
record CarVinBillNoDto(string? BillNo, DateTime? MortageEndDate, string? HandOverBankCode);
/// <summary>#B20: má»™t dĂ²ng cá»§a báº£ng `#input_Car_VIN` â€” cáº­p nháº­t ngĂ y Ä‘á» nghá»‹ giao há»“ sÆ¡.</summary>
record CarVinDocDlvReqDto(string? Vin, DateTime? DocDeliveryReqDate);
/// <summary>#B27: má»™t dĂ²ng báº£ng cáº­p nháº­t cá» FlagDocReq â€” chá»‰ nháº­n "0" hoáº·c "1".</summary>
record CarVinFlagDocReqDto(string? Vin, string? FlagDocReq);
/// <summary>ká»¹ thuáº­t-6: má»™t dĂ²ng báº£ng cáº­p nháº­t cá» cáº§n sá»­a chá»¯a cá»§a VIN (`CarVIN_UpdateFlagRepair`) â€” FlagRepair chá»‰ nháº­n "0" hoáº·c "1".</summary>
record CarVinFlagRepairDto(string? Vin, string? FlagRepair, string? RepairRemark);
/// <summary>#B30: ba nhĂ¡nh Ä‘á»™c láº­p cá»§a `CarCarUpdate01` â€” chá»‰ nhĂ¡nh cĂ³ tham sá»‘ khĂ¡c rá»—ng má»›i cháº¡y.</summary>
record CarUpdate01Dto(decimal? UnitPriceActualNew, string? MapVINRankingNew, string? FlagAllowChangeVINNew, string? IsUserFromSales);
/// <summary>#B21: má»™t dĂ²ng báº£ng cáº­p nháº­t tá» trĂ¬nh cá»§a Ä‘á» nghá»‹ giao há»“ sÆ¡ (khoĂ¡ `DRListCode`).</summary>
record DocReqLetterRepDto(string? DRListCode, string? LetterRepresentationNo, DateTime? LetterRepresentationDate, int? LoanSupportDay);
/// <summary>#B17: má»™t dĂ²ng cá»§a báº£ng `#input_Car_Car` â€” sá»­a hĂ ng loáº¡t quy cĂ¡ch theo CarId.</summary>
record CarSpecBatchDto(string? CarId, string? SpecCode);
/// <summary>#B11: sá»­a biá»ƒn sá»‘ dĂ²ng xe (`DealerSalesDealDetailUpdate_NormalInfo` â€” nguá»“n chá»‰ nháº­n PlateNo).</summary>
record DealDetailPlateNoDto(string? PlateNo, bool IsHTC = true, bool ConfirmDuplicatePlateNo = false);
/// <summary>#B11: xĂ¡c nháº­n/sá»­a ngĂ y giao xe (`â€¦_DeliveryDate`). KhĂ´ng gá»­i ngĂ y = khĂ´ng xĂ¡c nháº­n.</summary>
record DealDetailDeliveryDateDto(DateTime? DeliveryDate);
record SalesPolicyEligibilityImportDto(string? SPSRCode, string? ModelCode, string? SpecCode, string? DealerCode);
record SPSupportRetailImportDto(List<SPSupportRetailRowDto>? Rows);
// Ká»¹ thuáº­t-6 (WS-method-diff round 43): port 1:1 SPL_SPSupportRetail_Update_New20190507 (Status='E' per dĂ²ng), FrmPolicySales_Mng.
record SPSupportRetailEditDto(decimal AmountSupport, DateTime? DateSupport, string? PRDiscountNo, DateTime? HTCDatePayment, decimal? AmountHTCAppr, string? Remark, string? LogLUBy = null);
record DealerDealAttachRowDto(string? DealNo, string? FileNameNew, string? FilePathNew);
record DealerDealAttachBatchDto(List<DealerDealAttachRowDto>? Rows);
record DealerContractFormDto(string? DealerCode, string? ContractFNo, string? ContractFName, string? FlagActive);
record GrtDeferredEditDto(List<GrtDeferredRowDto>? Lines);
record GrtDeferredRowDto(string? VIN, int DeferredPaymentDays);
record GrtUpdateDto(string? BankGuaranteeNo, DateTime? DateExpired, DateTime? DiscountPmtDate, decimal? DiscountPmtValue, DateTime? DateRecieveGrtRoot, decimal? Fee);
record GrtDateRecieveRootDto(List<GrtDateRecieveRootRowDto>? Rows);
record GrtDateRecieveRootRowDto(string? BankGuaranteeNo, DateTime? DateRecieveGrtRoot);
record DealerStorageLocalDto(string? DealerCode, string? StorageCode, string? StorageName, string? DealerName, string? FlagActive);
record GrtValueEditDto(List<GrtValueRowDto>? Lines);
record GrtValueRowDto(string? VIN, decimal GrtValue);
record GrtStartEditDto(List<GrtStartRowDto>? Lines);
record GrtStartRowDto(string? VIN, DateTime? DateStart, DateTime? DateExpired, decimal? GrtValue, string? FlagDtlDiscount);
record CarTestCarLineDto(string? CarId, string? Vin, string? ModelCode, string? SpecCode, string? SpecDescription, string? SoDonHang, string? ColorCode, string? ColorName, DateTime? EffDateStart, DateTime? EffDateEnd, decimal UnitPriceActual);
record CarTestCarDto(string? TestCarCode, string? DealerCode, string? Remark, List<CarTestCarLineDto>? Lines);
record CarVinInvoiceImportDto(List<CarVinInvoiceRowDto>? Rows, string? Mode = null);   // #420 Mode: factory | transferred
record CarVinInvoiceRowDto(string? VIN, string? InvoiceNoFactory, DateTime? InvoiceFactoryDate, string? BillNo, string? CQNo, string? CONo, string? MortageBankCode, DateTime? MortageStartDate, DateTime? MortageEndDate, DateTime? RedeemDate,
    string? InvoiceFactorySearch = null, string? InvoiceSpecName = null, string? InvoiceNoTransferred = null, string? InvoiceTransferredSearch = null, DateTime? InvoiceTransferredDate = null);   // #400
record DealerSalesGroupTypeDto(string? SalesGroupType, string? SalesGroupTypeName, string? FlagActive = "1", string? FlagIsDelete = null, DateTime? CreatedDate = null, string? CreatedBy = null, DateTime? LogLUDateTime = null, string? LogLUBy = null);
record MstMarriageDto(string? MarriageCode, string? MarriageName, string? FlagActive = "1", DateTime? CreatedDate = null, string? CreatedBy = null, DateTime? LogLUDateTime = null, string? LogLUBy = null);
record DisbursementTypeDto(string? DisbursementType, string? DisbursementTypeName, string? FlagActive = "1", DateTime? CreatedDate = null, string? CreatedBy = null, DateTime? LogLUDateTime = null, string? LogLUBy = null);
record MstPortDto(string? PortCode, string? PortName, string? PortAddress, string? PortType, string? ProvinceCode, string? FlagIsDelete = null, string? FlagActive = null, DateTime? CreatedDate = null, string? CreatedBy = null, DateTime? LogLUDateTime = null, string? LogLUBy = null);
record MstQualificationDto(string? QualificationCode, string? QualificationName, string? Remark, string? FlagActive, DateTime? CreatedDate = null, string? CreatedBy = null, DateTime? LogLUDateTime = null, string? LogLUBy = null);
record MstPositionDto(string? PositionCode, string? PositionDesc, string? FlagActive, DateTime? CreatedDate = null, string? CreatedBy = null, DateTime? LogLUDateTime = null, string? LogLUBy = null);
record SalesManTypeDto(string? DepartmentCode, string? SMType, string? SMTypeName, string? FlagActive, string? FlagEmail = null, string? CertificateCode = null, DateTime? CreatedDate = null, string? CreatedBy = null, DateTime? LogLUDate = null, string? LogLUBy = null);
record CarVinCBImportDto(List<CarVinCBRowDto>? Rows);
record CarVinCBRowDto(string? VIN, string? CBNo, DateTime? CBDate, DateTime? DateDeliveryCBInvoice, string? InvoiceNoFactory = null, DateTime? InvoiceFactoryDate = null);
record InvoiceRecallImportDto(string? Reason, List<string?>? InvoiceNos);
record CarContractTypeImportDto(List<CarContractTypeRowDto>? Rows);
record CarContractTypeRowDto(string? CarId, string? ModelCode, string? SpecCode, string? ColorCode, string? SOCode, string? ContractType);
record CarReactivationDto(string? Reason, List<CarReactivationCarDto>? Cars);
record CarReactivationCarDto(string? VIN, string? ModelCode, string? ColorCode);
record CarInvoiceSpecDto(string? SpecCode, string? SpecCodeInvoice, string? VehiclesType, int NumberOfSeats, string? CarType, decimal VAT, string? FlagActive);
record CarInvoiceSpecImportDto(List<CarInvoiceSpecRowDto>? Rows);
record CarInvoiceSpecRowDto(string? SpecCode, string? SpecCodeInvoice, string? VehiclesType, int NumberOfSeats, string? CarType, decimal VAT);
record DocHandoverDto(string? DealerCode, string? DealerName, string? Remark, List<DocHandoverCarDto>? Cars);
record DocHandoverCarDto(string? VIN, string? ModelProductionCode, string? SpecDescription, string? EngineNo, string? CQNo, string? CONo, string? CBNo, string? DeclarationNo, string? BankGuaranteeNo, string? BankName, string? DlrCtrNo, string? HTCInvoiceNo, string? TransportMinutesNo, int QtyInvoiceOriginal, int QtyTransportMnOriginal, int QtyTransportMnCopy, string? BankNameHO = null);
record StoRearCBDto(string? Remark, List<StoRearCBCarDto>? Cars);
record StoRearCBCarDto(string? VIN, string? SpecCode, string? EngineNo, string? ColorCode, string? StorageCodeFrom, string? StorageCodeTo, DateTime? ExpectedStartDate, DateTime? ExpectedEndDate, string? CBReqNo, string? TenLoaiThung, string? Remark);
record AppSessionDto(string? UserCode, string? LanguageCode, string? PartnerCode, string? PartnerUserCode, string? OtherInfo);
record AppSessionUpdateDto(string? SessionIdUpdate, DateTime? DateTimeLastAccess);   // #1515 SysSessionUpdate
record SysSessionCleanDto(string? SysSessionPassword, int? ExpireMinutes = null);   // Wave 2 SysSessionCleanSessionExpired
record StoCBReqDto(string? Remark, List<StoCBReqCarDto>? Cars);
record StoCBReqCarDto(string? VIN, string? ModelCode, string? SpecCode, string? EngineNo, string? StorageCodeFrom = null, string? StorageCodeTo = null, string? LoaiThung = null, string? TypeCB = null, string? Remark = null);
record InvCarWarrantyDto(string? VIN, string? PlateNo, string? ModelCode, string? SpecCode, string? DealerCode, string? DealerCodeBuyer, DateTime? ReceiveDate, DateTime? StoreDateExpired, DateTime? DeliveryDate, DateTime? WarrantyDate, DateTime? HTCVDateExpired, DateTime? DealerDateExpired,
    // #359 cá»™t AddX
    string? WarrantyKm = null, string? ColorCode = null, string? EngineNo = null, string? WarrantyType = null, string? Remark = null,
    string? CustomerCode = null, string? CustomerName = null, string? CustomerPhoneNo = null,
    string? ZaloID = null);   // #NNN parity Inv_CarWarranty.ZaloID
record InvCarWarrantyUpdateRow(string? VIN, DateTime? WarrantyDate, DateTime? DealerDateExpired, string? Remark);   // #359
record InvCarWarrantyUpdateDto(List<InvCarWarrantyUpdateRow>? Inv_CarWarranty);
record InvCarWarrantyActiveDto(string? VIN, string? CustomerPhoneNo);
record LoaiThungDto(string? LoaiThung, string? TenLoaiThung, string? FlagActive, DateTime? CreatedDate = null, string? CreatedBy = null, DateTime? LogLUDateTime = null, string? LogLUBy = null);
record PlateColorMstDto(string? PlateColorCode, string? PlateColorName, string? ColorHexCode = null, int? IndexColor = null, string? FlagActive = null, DateTime? CreatedDate = null, string? CreatedBy = null, DateTime? LogLUDateTime = null, string? LogLUBy = null);
record MsgDlvCarDto(string DealerCode, string? MsType, List<MsgDlvCarLineDto>? Cars);
record MsgDlvCarLineDto(string? CarId, string? VIN, string? CarSpecCode, string? CarColorCode, DateTime? CQEndDate, DateTime? DateExpiredDlvCar = null);
record ContractTypeDto(string? ContractType, string? ContractTypeDesc, string? FlagActive = null, DateTime? CreatedDate = null, string? CreatedBy = null, DateTime? LogLUDateTime = null, string? LogLUBy = null);
record DOATSettingTimeDto(bool? FlagFirstRunTime, bool? FlagSecondRunTime);
record CarHisOrderPolicyDto(string? SOCode, string CarId, string? ModelCode, string? SpecCode, string? SpecDescription, string? CrtTypeCode, string? ColorCode, string? ColorName, string OrderPolicyCode, string? OrderPolicyName, DateTime? ApprovedDate);
record BankStatementImportDto(List<BankStatementRowDto>? Lines);
record BankStatementRowDto(string? TransactionDate, string? TransactionCode, decimal? DebitVal, decimal? CreditVal, decimal? BalanceVal, string? RemittanceDetail, string? BankSendCode, string? AccountSendName, string? AccountSendNo, string? BankReceiveCode, string? AccountReceiveName, string? AccountReceiveNo, string? ActVoucherCode, string? FlagTnxType, string? DealerSendCode, string? DealerReceiveCode, string? Remark);
record BankStatementMatchDto(string? PaymentCodeDMS);
record BankStatementVoucherLineDto(string? TransactionCode, string? ActVoucherCode);
record BankStatementVoucherUpdateDto(List<BankStatementVoucherLineDto>? Lines);
record BankStatementRemittanceLineDto(string? TransactionCode, string? RemittanceDetail);
record BankStatementRemittanceUpdateDto(List<BankStatementRemittanceLineDto>? Lines);
record CustPromotionDto(string CardNo, string ProgramCode, string? ProgramName, DateTime? EffDate, int QtyAllocated, string? Remark);
record CustPromotionUseDto(int Qty);
record DeliveryRequestDto(string? DealerCode, DateTime? RequestDate, List<DRCarDto>? Cars);
record DRCarDto(string CarId, string? ModelCode, DateTime? DeliveryStartDate, string? Remark, decimal? AmountNeg = null, DateTime? DODeliveryEndDate = null, string? SoCode = null);
record DRActionDto(string Action, string? Note);
record EstimateOrderDto(string? DealerCode, string MonthEstimate, string? HtcStaffInCharge, List<EstOrderLineDto>? Lines);
// Nguá»“n duyá»‡t THEO LĂ”: báº£ng Plan_EstimateOrder nhiá»u dĂ²ng, láº·p theo PLEOrdNo.
record EstOrderApproveDto(List<string>? OrderNos);
record EstOrderLineDto(string ModelCode, string? SpecCode, int Quantity, decimal QtySellCustomer = 0, decimal QtySellDealer = 0, decimal QtyInStock = 0, decimal QtyOnWay = 0, decimal QtyBuyDealer = 0, decimal QtyUnKnown = 0, decimal QtyBOChuaXuatKho = 0, decimal QtyBOKhongVINQuaKhu = 0, decimal QtyBOKhongVINHienTai = 0, decimal QtyBOKhongVINTuongLai = 0, decimal QtyOrdCarID = 0, decimal QtyOrdNotCarID = 0, decimal QtyEOrdN1 = 0, decimal QtyESellCusN0 = 0, decimal QtyESellCusN1 = 0, decimal QtyESellCusN2 = 0, decimal QtyESellCusN3 = 0);
record GpsClaimFileDto(string GPSClaimNo, int FileIndex, string? GPSFilePath, string? GPSFileName, string? GPSFileType, string? Remark);
record WOMappingDto(string CarId, string? ColorCode, string? ColorNameVN, string? ColorNameEL, string? Description, string? SoCode, string? WorkOrderNoTemp, string? SpecCode = null, string? DealerCode = null, string? DealerName = null);
record SalePlanDto(string DealerCode, string ModelCode, int YearPlan, int Q1, int Q2, int Q3, int Q4);
record CabinInfoDto(string Vin, string? SpecCode, string? CabinCertificateNo, DateTime? CabinCertificateDate, string? CabinCONo, string? CabinInvoiceNo, DateTime? CabinInvoiceDate);
record PaymentDiscountReqDto(string? DealerCode, string? GuaranteeNo, string? BankGuaranteeNo, string? BankCode, string? SpecDescription, decimal DiscountAmount);
record PaymentDiscountStatusDto(string Status, string? Note);
record OcAttachDto(string? ImageName,
    string? OrderComplainImageType,
    string? ImagePath,
    string? FileNote);   // #363 tĂªn cá»™t nguá»“n
record MinInvBalanceDto(string ModelList, string? SpecMix, string? DealerList, decimal TotalQty);
record WarrantyExpiresDto(string ModelCode, string? ModelName, int WarrantyMonths, int WarrantyKM);
record StorageDto(string StorageCode, string? StorageName = null, string? StorageAddress = null, string? ProvinceCode = null, string? StorageType = null, string? FlagActive = null, DateTime? CreatedDate = null, string? CreatedBy = null, DateTime? LogLUDateTime = null, string? LogLUBy = null);
record CarStdOptionDto(string ModelCode, string StdCode, string? StdDesc, string? GradeCode, string? GradeDesc);
record TransporterDto(string TransporterCode, string? TransporterName, string? Address, string? PhoneNo, string? FaxNo, string? DirectorFullName, string? DirectorPhoneNo, string? ContactorPhoneNo,
    string? ContactorFullName = null, string? TransportContractNo = null, string? Remark = null,
    DateTime? CreatedDate = null, string? CreatedBy = null, DateTime? LogLUDateTime = null, string? LogLUBy = null);   // #331
record TransporterCarDto(string PlateNo, DateTime? CreatedDate = null, string? CreatedBy = null, DateTime? LogLUDateTime = null, string? LogLUBy = null);
record TransporterDriverDto(string DriverId, string? DriverFullName, string? DriverLicenseNo, string? DriverPhoneNo,
    DateTime? CreatedDate = null, string? CreatedBy = null, DateTime? LogLUDateTime = null, string? LogLUBy = null);
record DealerCADto(string DealerCode, string? CaSubject, string? CaIssuer, string? Serial, DateTime? ValidFrom, DateTime? ValidTo);
record StorageRateDto(string StorageCode, string ModelCode, string? SpecCode, string? ColorExtCode, decimal MBVal, decimal MTVal, decimal MNVal);
record MaintPackageDto(string TypeCode, string? TypeName, int Times, string? ModelCode, List<MpWorkDto>? Works, List<MpSupplyDto>? Supplies);
record MpWorkDto(string? WorkItemCode, string WorkContentCode);
record MpSupplyDto(string SupplyCode, decimal Qty);
record MaintWorkItemDto(string? WorkItemCode, string? WorkItemName, string? FlagActive);
record RateApprOrderModelMaxDto(string? DealerCode, string? ModelCode, decimal RateApprMax, string? FlagActive);
record ContractTypeModelDto(string? SOType, string? PmtMethodNo, string? ModelCode, string? ContractType, string? FlagActive = null, DateTime? CreatedDate = null, string? CreatedBy = null, DateTime? LogLUDateTime = null, string? LogLUBy = null);
record CarStdOptDto(string? ModelCode, string? StdCode, string? StdDesc, string? GradeCode, string? GradeDesc, string? FlagActive);
record PaymentTermMstDto(string? DCPType, string? DCPTypeName, int PaymentDueDays, int GuaranteeDueDays, int PaymentCLDueDays, int PaymentNHSDueDays, string? FlagActive, DateTime? CreatedDate = null, string? CreatedBy = null, DateTime? LogLUDateTime = null, string? LogLUBy = null);
record ComplaintErrorCodeDto(string? ErrorCode, string? ErrorName, string? ErrorDesc, string? ErrorTypeCode, int WarrantyDate, int WarrantyKm, string? Remark, string? FlagActive);
record ROWarrantyTypePhotoDto(string? ROWPTCode, string? ROWPTName);
record ROWarrantyTypeDto(string? ROWTypeCode, string? ROWTypeName, string? ROWTypeDtlCode, string? ROWTypeDtlName, string? ROWPhotoType, string? FlagActive, List<ROWarrantyTypePhotoDto>? Photos = null, string? ROWTID = null);
record WarrantyWorkMstDto(string? ROWWorkCode, string? ROWWorkName, string? ModelCode, string? AppTypeCode, decimal RateHour, decimal RatePrice, decimal Price, decimal VAT, string? Remark, string? FlagActive, string? ROWWID = null);
record WarrantyWorkImportDto(List<WarrantyWorkMstDto>? Rows);
record CompartmentMstDto(string? CompartmentCode, string? CompartmentName, string? FlagActive, DateTime? CreatedDate = null, string? CreatedBy = null, DateTime? LogLUDateTime = null, string? LogLUBy = null);
record StaffMstDto(string? StaffCode, string? StaffName, string? FlagActive, DateTime? CreatedDate = null, string? CreatedBy = null, DateTime? LogLUDateTime = null, string? LogLUBy = null);
record VinModelOrginalMstDto(string? VINCode, string? ModelCode, string? OrginalCode, string? Remark = null, string? FlagActive = null, DateTime? CreatedDate = null, string? CreatedBy = null, DateTime? LogLUDateTime = null, string? LogLUBy = null);
record ExtraWorkLimitationMstDto(string? ExtraWorkCode, string? ExtraWorkName, string? WarrantyDtlCode, decimal MaxPrice, string? FlagActive, DateTime? CreatedDate = null, string? CreatedBy = null, DateTime? LogLUDateTime = null, string? LogLUBy = null);
record WarrantyExtensionDateLogDto(string? VIN, string? RONo, string? ExtCategoryCode, string? ExtCategoryName, DateTime? ExtensionDate, string? Remark, string? FlagActive, string? ROWRID = null);
record SerAssignmentWorkEngineerLineDto(string? EngineerNo, string? WorkType);
record SerAssignmentWorkEngineersDto(List<SerAssignmentWorkEngineerLineDto>? Engineers);
record SerAssignmentWorkStageDto(string? StageCode, string? CavityId, DateTime? PlanStart, DateTime? PlanFinish, DateTime? ActualStart, DateTime? ActualFinish);
record SerAssignmentWorkSaveDto(string? WorkTypeStart = null, string? WorkTypeFinish = null, string? SCCCavityID = null, DateTime? SCCPlanStartDTime = null, DateTime? SCCPlanFinishDTime = null, string? SCDCavityID = null, DateTime? SCDPlanStartDTime = null, DateTime? SCDPlanFinishDTime = null, string? SCNCavityID = null, DateTime? SCNPlanStartDTime = null, DateTime? SCNPlanFinishDTime = null, string? SCSCavityID = null, DateTime? SCSPlanStartDTime = null, DateTime? SCSPlanFinishDTime = null, string? SCDBCavityID = null, DateTime? SCDBPlanStartDTime = null, DateTime? SCDBPlanFinishDTime = null, string? SCLRCavityID = null, DateTime? SCLRPlanStartDTime = null, DateTime? SCLRPlanFinishDTime = null, string? SCKSCCavityID = null, DateTime? SCKSCPlanStartDTime = null, DateTime? SCKSCPlanFinishDTime = null);   // #405 tĂªn trÆ°á»ng = tham sá»‘ Ser_AssignmentWork_Create/Update
record MaintWorkContentDto(string ContentCode, string? ItemCode, string? Content, int DisplayOrder);
record DealInfoFixDto(long Id, string? DealDate, string? CtmCareFlag);
record SalesTypeFixDto(long Id, string? SalesType);
record DealBankFixDto(long Id, string? BankCode);
record DeliveryDateFixDto(long Id, string? DeliveredAt);
record CustomerRegionFixDto(long Id, string? ProvinceCode, string? DistrictCode);
record WarrantyClaimDto(string? DealerCode, string? RONo, string? Vin, string? PlateNo, string? WarrantyType, string? PartCode, string? Description, decimal Amount, string? WarrantySerCode = null,
    string? ROWNo = null, string? Creator = null, string? Assistant = null, string? CusID = null, string? CusName = null, string? CusAddress = null, string? CusTel = null,
    DateTime? CheckInDate = null, DateTime? StartDate = null, DateTime? FinishedDate = null, string? CusRequest = null, string? CarStatus = null, string? NaturalCode = null,
    string? CauseCode = null, string? Km = null, string? Note = null, string? CarID = null, string? ROWTID = null, string? ErrorCodePN = null, string? ErrorCodeCD = null,
    string? PartIDError = null,   // #412
    string? ROID = null, string? ROWTypeCode = null, string? ROWTypeDtlCode = null, string? FlagReadySend = null, string? CreatedBy = null, string? ModelID = null, string? BatteryNo = null, string? SerialNo = null, DateTime? WarrantyRegistrationDate = null, DateTime? WarrantyExpiresDate = null, decimal? WarrantyKM = null);   // merge session-a #302/#322/#369 tham sá»‘ Ser_ROWarrantyReport_Create_20220218
record WarrantyAttachmentDto(string FileName, string? FileNote);
// #303: má»™t dĂ²ng cá»§a bĂ¡o cĂ¡o cháº¥p thuáº­n báº£o hĂ nh (`SerWarrantyAcceptRpt_New20230417`).
// #407 Má»™t DĂ’NG cá»§a bĂ¡o cĂ¡o cháº¥p thuáº­n báº£o hĂ nh má»©c chi tiáº¿t (`SerWarrantyAcceptRpt_GetAll`).
//   `ItemType` lĂ  vÄƒn báº£n tiáº¿ng Viá»‡t do SQL sinh (N'CĂ´ng' / N'Phá»¥ tĂ¹ng'), khĂ´ng pháº£i mĂ£.
record WarrantyAcceptLineRow(string? RONo, string? FrameNo, string ItemType, decimal VAT,
    string? ItemCode, string? ItemName, decimal ServicePrice, decimal PartPrice, decimal TotalPrice,
    string ItemIndex, string RankType);

record WarrantyAcceptRptRow(long RowId, string? RowNo, string? RONo, string? FrameNo, string? DealerCode,
    DateTime? ApprovedDate, string? ItemCode, string? ItemName,
    string? PartCode, string? PartName, decimal? Quantity,
    string? SerCode, string? SerName, decimal? StdManHour,
    decimal ServicePrice, decimal PartPrice, decimal Total,
    string ItemIndex, int ServiceLineCount, int PartLineCount);

// #303: dĂ²ng CĂ”NG cá»§a Ä‘á» nghá»‹ báº£o hĂ nh â€” cá»™t theo `lstMapFN` cá»§a nguá»“n (`WarrantyReport.cs:206-217`).
record WarrantyClaimServiceItemDto(string? SerID = null,
    string? SerCode = null,
    string? SerName = null,
    string? ROWSerType = null,
    decimal Factor = 1,
    decimal Price = 0,
    decimal VAT = 0,
    decimal? StdManHour = null,
    string? WarrantyStatus = null,
    string? Note = null,
    string? BulletinID = null,
    string? CreatedBy = null,
    string? TypeID = null,
    decimal? ActManHour = null,
    string? ExpenseType = null,
    decimal? InsurancePrice = null);

record WarrantyClaimUpdateDto(string? ROWNo = null, string? DealerCode = null, string? RONo = null, string? Creator = null, DateTime? CreatedDate = null, string? Assistant = null,
    string? CusID = null, string? CusName = null, string? CusAddress = null, string? CusTel = null, DateTime? CheckInDate = null, DateTime? FinishedDate = null,
    string? CusRequest = null, string? CarStatus = null, string? NaturalCode = null, string? CauseCode = null, string? Km = null, string? CreatedBy = null, string? CarID = null,
    string? ROWTID = null, string? ErrorCodePN = null, string? ErrorCodeCD = null, string? PartIDError = null, string? FlagReadySend = null);   // #425 tham sá»‘ Update_V2
record WarrantyClaimItemStatusDto(string? DealerCode = null, string? Note = null, string? WarrantyStatus = null, string? CusRequest = null, string? CarStatus = null,
    string? ErrorCodePN = null, string? ErrorCodeCD = null, string? Creator = null, DateTime? StartDate = null, DateTime? FinishedDate = null);   // #425 ItemStatus_Update_V2
// merge: record WarrantyClaimServiceItemDto trĂ¹ng tĂªn Ä‘Ă£ há»£p vĂ o báº£n Ä‘áº§u   // #413 cá»™t Ser_ROWarrantyReportServiceItems
record WarrantyClaimPartItemDto(string? PartCode, string? PartName, string? RowPartType, string? PartOrderType, string? PartOrderNo, decimal Quantity, decimal Price, decimal Factor, decimal Vat, decimal InsurancePrice, string? ExpenseType, string? WarrantyStatus, string? FlagMainPart, string? Note,
    // #1485 Â§12: ba cot nguon `Ser_ROWarrantyReportPartItems` ma entity Mini thieu.
    string? PartID = null, string? PartTypeID = null, string? PartGroupID = null);
record WarrantyHmcSyncDto(string? ToStatus, string? ClmRcptNo, string? ClmNoSrl = null);
// #268: `Creator` = bĂªn táº¡o bÆ°á»›c chuyá»ƒn (nguá»“n truyá»n riĂªng, KHĂC tĂ i khoáº£n Ä‘Äƒng nháº­p `CreatedBy`).
// #397: dau vao duyet HANG LOAT (nguon: ..._HTCApproved_ForAuto, nhan MOT bang ho so).
record WarrantyAutoItemDto(long ClaimId);
record WarrantyClaimAutoDto(List<WarrantyAutoItemDto>? Claims, DateTime? ApprovedDate, string? Note);
record WarrantyDealerAutoItemDto(long RowId, string? RoId = null);   // Wave 2 Ser_ROWarrantyReport_HTCApproved_ForDealerAuto
record WarrantyDealerAutoDto(List<WarrantyDealerAutoItemDto>? Claims, string? PartnerUserCode = null);
// #396 Â§12: ApprovedDate/ApprovedBy â€” moc duyet lan xuong dong cong + dong phu tung.
record WarrantyClaimActionDto(string Action, string? Note, DateTime? ApprovedDate = null, string? WarrantyStatus = null, string? DealerCode = null,
    string? CusRequest = null, string? CarStatus = null, string? NaturalCode = null, string? CauseCode = null, string? Creator = null, string? ApprovedBy = null);   // #414 tham sá»‘ HTCApproved/UpdateStatus
record AppointmentServiceItemDto(string? SerCode, string? SerName, decimal? StdManHour, string? Note);
record AppointmentPartItemDto(string? PartCode, string? PartName, string? EngName, string? Unit, decimal Quantity, string? Note);
// merge master+session-a: há»£p tham sá»‘ record (chĂº thĂ­ch nguá»“n xem lá»‹ch sá»­ git hai nhĂ¡nh)
record AppointmentDto(string? CavityName,
    string? PlateNo,
    string? CusName,
    string? Mobile,
    string? ModelName,
    string? AppType,
    DateTime AppFrom,
    DateTime AppTo,
    string? Note,
    string? EngineerNo,
    string? QuoteNo,
    string? CusRequest = null,
    List<AppointmentServiceItemDto>? ServiceItems = null,
    List<AppointmentPartItemDto>? PartItems = null,
    string? DealerCode = null,
    string? CavityID = null,
    string? AppTypeCode = null,
    string? CVDVCode = null,
    DateTime? FirstContactDateTime = null,
    string? Channel = null,
    string? CusID = null,
    string? Vin = null,
    string? Creator = null,
    string? CusAddress = null,
    string? CusTel = null,
    string? InsNo = null,
    string? Source = null,
    string? CarID = null,
    string? AppStatus = null,
    string? AppDateTime = null,
    string? AppTime = null,
    string? AppDateTimeFrom = null,
    string? AppTimeFrom = null,
    DateTime? CreatedDate = null);
record TvoAppCreateDto(string? CustomerName,
    string? CustomerMobile,
    string? CustomerAddress,
    string? PlateNo,
    string? TradeMarkCode,
    string? AppDateTime,
    string? AppTime,
    string? CusRequest,
    string? DealerCode,
    string? CustomerIDCardNo = null,
    string? ModelCode = null,
    string? CVDVCode = null,
    string? PartnerUserCode = null);   // merge session-a
record AppointmentStatusDto(string Status);
// #270: `ToStatus` "A" thanh cong / "R" loi - cung bo ma voi truc HMC cua de nghi bao hanh.
record AppointmentHccPushDto(string ToStatus, string? Note = null);
record InsDebitDto(string? InsNo, string? InsName, string? RONo, decimal DebitAmount, DateTime? DebitDate, string? Note);
record InsDebitPaymentDto(decimal PaymentAmount, DateTime? PayDate, string? Note, string? DealerCode = null, string? PayPersonName = null, string? PayPersonIDCardNo = null);
record SupplierDebitDto(string? SupplierCode, string? StockInNo, decimal DebitAmount, DateTime? DebitDate, string? Note);
record SupplierDebitPaymentDto(decimal PaymentAmount, DateTime? PayDate, string? Note, string? DealerCode = null, string? PayPersonName = null, string? PayPersonIDCardNo = null);
record SmsAutoConfigDto(string SmsType, string AutoTime, DateTime? EffectDate, string? SendMode, string? Description);
record EmailSendDto(string? EmailType, string? Subject, string? Body, List<string>? Emails, bool? ToAllCustomers, string? FromAddress = null, string? DealerCode = null, string? SendBy = null, string? AttachmentName = null, DateTime? EffectDate = null, bool? IsAuto = null, string? ConfigCode = null, string? TEmailCode = null, string? WSPath = null, List<string>? Cc = null, List<string>? Bcc = null, List<string>? Files = null);
record EmailBatchStatusDto(string? Status, string? Note);
record EmailAutoConfigDto(string EmailType, string AutoTime, DateTime? StartDate, DateTime? EndDate, string? SendMode, string? Description, DateTime? AutoDate = null, string? AutoDay = null);   // #353
record ServiceCampaignDto(string CamNo, string? CamName, string? CamDesc, string? ConditionDealer, DateTime? StartDate, DateTime? EndDate, List<ServiceCampaignPartDto>? Parts);
record ServiceCampaignPartDto(string PartCode, string? PartName, decimal PercentDiscount);
record ServiceCampaignStatusDto(string Status);
// #230: 4 trÆ°á»ng cá»§a `Acc_Balance`/`Acc_Account` thĂªm á»Ÿ CUá»I (tuá»³ chá»n â‡’ khĂ´ng vá»¡ lá»i gá»i cÅ©).
record SmsAccountDto(string AccountName, decimal InitBalance,
    string? AccountCode = null, decimal OverdraftThreshold = 0, string? FlagActive = null, string? FlagSysAdmin = null);
record SmsAccountTxDto(string TRefType, decimal Value, string? Note);
record PartLocationDto(string LocationCode, string? LocationName, string? LocationType, decimal LocationSurface, decimal LocationHight, string? StockNo, string? DealerCode = null);   // #395
record PartLocationImportRow(string? LocationCode, string? LocationName, string? LocationType, decimal LocationSurface, decimal LocationHight, string? StockNo);
record PartLocationImportDto(List<PartLocationImportRow>? Rows);
record InventoryImportRow(string? PartCode, string? LocationCode, decimal Quantity);
record InventoryImportDto(List<InventoryImportRow>? Rows);
record ServicePartFulfillDto(decimal Qty);
record CusDebitDto(string? CusId, string? CusName, string? RONo, decimal DebitAmount, DateTime? DebitDate, string? Note,
    string? DealerCode = null, string? DebitType = null, string? InsNo = null,
    string? SupplierCode = null, string? StockInID = null);   // #556 Â§12
record SerPaymentAllocateDto(string? DealerCode, string? SubjectKey, decimal PaymentAmount, string? PayPersonName, string? PayPersonIDCardNo, DateTime? PayDate, string? Note);
record CusDebitPaymentDto(decimal PaymentAmount, DateTime? PayDate, string? Note, string? DealerCode = null, string? PayPersonName = null, string? PayPersonIDCardNo = null);
record PartQuoteLineDto(string PartCode, string? PartName, string? Unit, decimal Quantity, decimal UnitPrice, decimal Vat, decimal? Factor = null, string? PartPriceId = null, string? Note = null);
record PartQuoteDto(string? CusId, string? CusName, string? Mobile, string? ReceiveName, string? PaymentMethod, string? Remark, List<PartQuoteLineDto>? Lines,
    string? DealerCode = null, string? Creator = null);   // #338
record CustomerGroupDto(string? GroupNo,
    string? GroupName,
    string? Description,
    string? Address = null,
    string? Email = null,
    string? TelePhone = null,
    string? Fax = null,
    string? TaxCode = null,
    string? DealerCode = null);
// #1077: SerCustomerGroupCreate/Update (BizCarSv.Service.cs:8457/8289) nhan 9 tham so, DTO cu chi giu 3.
// merge: record CustomerGroupDto trĂ¹ng tĂªn Ä‘Ă£ há»£p vĂ o báº£n Ä‘áº§u
record CustomerGroupMemberDto(string CusId, string? CusName, string? Mobile, string? Address);
record InvoiceIDDto(string InvoiceIDCode, string InvoiceIDType, DateTime? EffectiveDate);
record CarAllocationDto(string ModelCode, string SpecCode, decimal MBPercent, decimal MTPercent, decimal MNPercent);
record CarOCNDto(string OCNCode, string ModelCode, string? OCNDesc);
record DealerBankDto(string BankCode, string DealerCode, string? BankBranchCode, string? BankBranchName, string? CreditContractNo, DateTime? CreditContractDate, decimal CreditAmount, string? FlagBankGrt, string? FlagBankPmt, string? Remark);
record DealerInvThresholdDto(string DealerCode, string ModelCode, int Qty);
record DealerZoneDto(string DealerCode, string ZoneCode, string? Remark = null, string? FlagActive = null, DateTime? CreatedDate = null, string? CreatedBy = null, DateTime? LogLUDateTime = null, string? LogLUBy = null);   // #B92 +Remark, Round 139 Â§12
record MstZoneDto(string ZoneCode, string? ZoneName = null, string? FlagActive = null, DateTime? CreatedDate = null, string? CreatedBy = null, DateTime? LogLUDTime = null, string? LogLUBy = null);
/// <summary>Má»™t dĂ²ng lÆ°á»›i model/quy cĂ¡ch cá»§a Ä‘iá»u khoáº£n thanh toĂ¡n.</summary>
record PaymentTermDetailDto(string? ModelCode, string? ModelName, string? SpecCode, string? SpecDescription, string? FlagDepositPmt,
    DateTime? CreatedDate = null, string? CreatedBy = null, DateTime? LogLUDateTime = null, string? LogLUBy = null);
/// <summary>
/// Äiá»u khoáº£n thanh toĂ¡n: header + LÆ¯á»I model/quy cĂ¡ch (nguá»“n lĂ  báº£ng chi tiáº¿t riĂªng Mst_PaymentTermDetail).
/// CĂ¡c trÆ°á»ng sá»‘ Ä‘á»ƒ nullable Ä‘á»ƒ phĂ¢n biá»‡t "chÆ°a nháº­p" (bĂ¡o lá»—i báº¯t buá»™c) vá»›i "nháº­p sá»‘ 0" (há»£p lá»‡).
/// </summary>
record PaymentTermDto(
    DateTime? EffectiveDateFrom, DateTime? EffectiveDateTo,
    decimal? DepositPercent, decimal? GuaranteePercent,
    int? GuaranteeDays, int? DepositDutyEndDays, int? GuaranteeEndDays, int? DepositDealDateDays,
    List<PaymentTermDetailDto>? Details,
    DateTime? CreatedDate = null, string? CreatedBy = null, DateTime? LogLUDateTime = null, string? LogLUBy = null);
record CarSpecDto(string SpecCode, string? ModelCode, string? StdOptCode, string? GradeCode, string? OCNCode, string? SpecDesc, string? RootSpec, int? NumberOfSeats, string? FlagAmbulance,
    string? AssemblyStatus, string? FlagInvoiceFactory, string? FlagDepositPmt, string? OriginNo, DateTime? QuotaDate,
    string? SpecGroupCode = null, string? SpecDescriptionSX = null, string? CrtProductName = null, string? CrtTypeCode = null, string? LoaiThung = null, string? Remark = null,
    DateTime? CreatedDate = null, string? CreatedBy = null, DateTime? LogLUDateTime = null, string? LogLUBy = null);   // #360
record AVNPriceDto(string AVNCode, decimal UnitPriceAVN, DateTime? EffDateTime);
record DOATConditionDtlDto(string? ModelCode, string? PmtMethodNo = null, decimal DutyCompletePercentFrom = 0, decimal DutyCompletePercentTo = 0);
record DOATConditionDto(string? DOATConditionCode, DateTime? EffDateStart, DateTime? EffDateEnd, string? FlagCQEndDate, string? FlagTaxPaymentDate, string? FlagPtmCoc, decimal PtmCocFrom, decimal PtmCocTo, string? FlagDutyComplete, decimal DutyCompleteFrom, decimal DutyCompleteTo, string? FlagModel, List<string>? Models,
    string? FlagLXX = null, string? FlagLDC = null, string? FlagYCDT = null, string? FlagMapVIN = null, string? FlagDealerActive = null, string? FlagQCEndDate = null, string? FlagDutyCompletePercent = null, List<DOATConditionDtlDto>? Details = null);
record DOATConditionUpdDto(DateTime? EffDateEnd, string? FlagActive,
    string? FlagLXX = null, string? FlagLDC = null, string? FlagYCDT = null, string? FlagMapVIN = null, string? FlagDealerActive = null, string? FlagQCEndDate = null, string? FlagDutyCompletePercent = null);   // #5840
/// <summary>KĂ½ sá»‘ má»™t file ngĂ¢n hĂ ng â€” nguá»“n `RQ_BankingTransactions_SignBankFile` nháº­n
/// `objRQ_BankingTransNo` + `objBFileIndex` + `objFileName` + base64 + `objSerialNumber`.</summary>
record BankFileSignDto(string SerialNumber, string? FileName = null, string? FilePath = null);
record BankingTransFileDto(string? FileName, string? FileType, string? FilePath, string? DocumentType, long FileSize, string? Remark, string? SignStatus);
// #275: ngan hang bao vi tri o chu ky. `PageIdx` nguon kiem IsInteger64; bon gia tri con lai IsNumeric
//   (cho thap phan) - bat doi xung CO Y cua nguon, giu nguyen.
record BankFileSignPlacementDto(long? PageIdx, decimal? ElementX, decimal? ElementY, decimal? ElementWidth, decimal? ElementHeight);
// #276: VIB day file cho ky. `ReSign` Y/N; `LoanType` DISBURSEMENT|GUARANTEE (DocumentType cua nguon).
record VibBankFileDto(string? RefBankCode, string? TransactionID, string? LoanType, string? ReSign, List<BankingTransFileDto>? Files = null);
record BankingTransUpdateDto(string? BkTransBankStatus, string? BankRemark, string? RefBankCode, string? LDNo, decimal? DisbursementAmount, DateTime? DisbursementDate, string? DisbursementTerm, decimal? DisbursementInterestRate, string? MDNo, decimal? GrtAmount, DateTime? GrtDateStart, DateTime? GrtDateEnd, string? GrtTerm, decimal? GrtFee, DateTime? GrtLatePmtDate, string? LCNo, decimal? LCAmount, DateTime? LCStartDate, DateTime? LCEndDate, List<BankingTransFileDto>? Files);
record BankingTransDto(string BankCode, string BkTransType, DateTime? DisbursementDate, decimal AmountDisbursed, decimal TotalAmount, string? Remark, string? DealerCode = null, string? BizResNumber = null);
// ---- #137: DTO 12 báº£ng vá»‡ tinh cá»§a Ä‘á» nghá»‹ GD ngĂ¢n hĂ ng (RQ_BankingTransactions_SaveX_20220817) ----
record RqBtPmtDto(string? BkTransType, string? PaymentNo, string? PaymentType, string? DisbursementType, decimal TransferAmount, int LoanPeriod, DateTime? LoanPeriodDate, string? TransferRemark, decimal InterestRate, string? ReceivingUnit, string? BankAccountReceive, string? BankNameReceive, string? ProvinceName, string? Remark, DateTime? DisbursementRequestDate, DateTime? FirstInterestPmtDate, string? CreditContractNo, DateTime? CreditContractDate, string? Purpose, string? InvoiceNo, string? Representative, string? FlagAuthority, string? AuthorityInfo, string? PaymentAccount, string? PaymentBankCode, decimal LoanLimit, decimal AmountDisbursed);
record RqBtPmtDtlDto(string? BkTransType, string? CarId, string? DlrCtrNo, decimal PmtPercent, decimal PmtAmount, decimal AmountActual, string? HTCInvoiceNo);
record RqBtPmtLCDto(string? BkTransType, string? PaymentType, string? DisbursementType, int LoanPeriod, DateTime? LoanPeriodDate, decimal InterestRate, string? Remark, string? LDNo, DateTime? DisbursermentDate, decimal DisbursementAmount);
record RqBtPmtLCDtlDto(string? BkTransType, string? BankGuaranteeNo, string? DealerCode, string? BankCode, DateTime? DateOpen, DateTime? DateExpired, decimal Amount, decimal AmountPmt, decimal AmountDisbursement);
record RqBtGrtDto(string? BkTransType, string? GuaranteeType, decimal TotalAmount, DateTime? DateExpiredValue, string? GrtForm, string? GrtReceive, string? GrtReceiveAddress, string? BizResNumber, string? GrtRecPerson, string? GrtRecPosition, string? GrtRecDepartment, string? GrtRecPersonAddress, DateTime? DisbursementRequestDate);
record RqBtGrtDtlDto(string? BkTransType, string? CarId, string? DlrCtrNo, decimal GrtPercent, decimal GrtAmount, decimal AmountActual);
record RqBtGrtLCDto(string? BkTransType, string? GrtLCType, decimal TotalAmount, string? PaymentNo, decimal AmountLCUT, decimal ProportionLCUT, DateTime? DateTTCLCUTValue, DateTime? DateLCUTValue, string? BankCodeLCUT, string? BankAccountLCUT, decimal AmountLCUP, decimal ProportionLCUP, DateTime? DateTTCLCUPValue, DateTime? DateLCUPValue, DateTime? DateStart, DateTime? DateEnd, string? ValidBank, string? GrtLCReceive, string? GrtLCReceiveAddress, string? BizResNumber, string? GrtLCRecPersonAddress, string? BankLCNo = null, decimal? BankTotalAmount = null, DateTime? BankDateStart = null, DateTime? BankDateEnd = null);
record RqBtGrtLCDtlDto(string? BkTransType, string? CarId, string? DlrCtrNo, decimal GrtPercent, decimal GrtAmount, decimal AmountActual);
record RqBtWrtDto(string? BkTransType, string? AdditionalMarginFlag, decimal AdditionalMarginAmout, string? AdditionalMarginRemark, string? CreditAmountFlag, decimal CreditAmount, string? CreditAmountRemark, string? OtherFlag, decimal OtherAmount, string? OtherRemark, string? AssetGrtFlag, decimal TotalAssetAmount, decimal TotalAssetGrtAmount);
record RqBtWrtDtlDto(string? BkTransType, string? CarId, string? DlrCtrNo, decimal AmountActual);
record RqBtCtrDto(string? DlrCtrNo, string? SpecCode, DateTime? ContractDate, string? BkTransCtrPcpNo, DateTime? BkTransCtrPcpDate, string? AssemblyStatus, decimal Qty, decimal UnitPrice, decimal Amount);
record RqBtWrtCtrDto(string? DlrCtrNo, string? SpecCode, DateTime? ContractDate, string? BkTransCtrPcpNo, DateTime? BkTransCtrPcpDate, string? AssemblyStatus, decimal Qty, decimal UnitPrice, decimal Amount, decimal LTV, decimal GrtValue, DateTime? BkTransCtrDate);
// ---- #160: DTO duyá»‡t DĂ’NG Ä‘á» nghá»‹ giao há»“ sÆ¡ xe ----
record ReqInvoiceDtlApproveDto(List<string>? Vins);

// ---- #159: DTO duyá»‡t biĂªn báº£n giao xe (ghi ngÆ°á»£c ngĂ y xuáº¥t kho) ----
record DlvMinutesApproveDto(List<string>? Vins, DateTime? DeliveryOutDate, string? FlagUnapprove);

// ---- #155: DTO lá»‹ch sá»­ lĂ´ chuyá»ƒn tiá»n ngĂ¢n hĂ ng ----
record PmtBulkHistDto(string PaymentNo, string? BulkInfo, string? BulkDetailId, string? TransferType, decimal TotalAmount);

// ---- #153: DTO Ä‘á»‹nh má»©c tá»“n tá»‘i thiá»ƒu (báº£ng Ä‘áº§u + 2 báº£ng con tháº­t) ----
record MinInvBalanceFullDto(decimal TotalQty, string? FlagAllDealer, string? Remark, List<string>? Specs, List<string>? Dealers);

// ---- #152: DTO ba báº£ng vá»‡ tinh (lá»‹ch sá»­ file báº£o lĂ£nh Â· vá»‹ trĂ­ GPS giao xe Â· cáº¥p sá»‘ in hoĂ¡ Ä‘Æ¡n) ----
record GrtAttachFileHisDto(string GuaranteeNo, int FileIndex, string? GrtFilePath, string? GrtFileName, long FileSizeInBytes, string? GrtFileRemark);
record GpsDlvAddressDto(string DlvMnNo, string VIN, string? StorageCode, string? GPSDvNo, string? PointRegisCode, string? DealerCode, DateTime? DlvEndGPSDateTime, decimal? MapLongitude, decimal? MapLatitude, string? GPSAddress, string? GPSStatus, string? CallGPSStatus, string? Remark);
record InvoicePrintNoDto(string InvoiceIDType, string SourceInvoiceCode, DateTime InvoiceDate, string? Remark);

// ---- #151: DTO gĂ³i báº£o trĂ¬ theo dĂ²ng xe + káº¿t quáº£ theo háº¡ng má»¥c ----
record MtnTypeTaskDto(string? MtnTkCode, string MtnTkItemCode);
record MtnTypePartDto(string PartCode, decimal Qty);
record MaintainTypeDto(string MtnTp, string ModelCode, string? MtnTpName, int MtnTimes, List<MtnTypeTaskDto>? Tasks, List<MtnTypePartDto>? Parts, string? FlagActive = null, DateTime? CreatedDate = null, string? CreatedBy = null, DateTime? LogLUDateTime = null, string? LogLUBy = null);
record MaintainMixLineDto(string VIN, string? MtnTp, string? ModelCode, string? MtnTkCode, string? MtnTkItemCode, string? MtnVal, string? MtnStatusMix, string? Remark);

// ---- #150: DTO cáº¥u hĂ¬nh Ä‘áº§u vĂ o thuáº­t toĂ¡n map VIN ----
record MapVinCfgLineDto(string? DCPType, decimal ValPmtDepositPercentFrom, decimal ValPmtDepositPercentTo, string? FlagIsExistGuarantee);
record MapVinCfgDto(string CfgATMVIpCode, string ModelCode, DateTime EffDateStart, List<MapVinCfgLineDto>? Lines);

// ---- #149: DTO háº¡ táº§ng phiĂªn / chá»‘ng trĂ¹ng / log ngĂ¢n hĂ ng ----
record SessionHistDto(string SessionId, string? RootSvCode, string? RootUserCode, string? ServiceCode, string? UserCode, string? FunctionName, string? LanguageCode, DateTime? DateTimeLogin, string? InfoInternal, string? InfoExternal);
record ValidateIdDto(string Id);
record MBankLogDto(string? BulkInfo, string? Functionname, string? RQ, string? RS);

// ---- #B33: DTO 1:1 voi #input_Ord_SalesOrder â€” dung HAI cot nghiep vu SOCode + ApprovedDate ----
record SoSupportUpdDto(string SOCode, DateTime? ApprovedDate);
record SettingRunJobDto(string JobCode, string? JobName, string? FlagActive,
    DateTime? CreatedDate = null, string? CreatedBy = null, DateTime? LogLUDateTime = null, string? LogLUBy = null);

// ---- #147: DTO tá»‰ lá»‡ duyá»‡t Ä‘Æ¡n tá»‘i Ä‘a ----
record SoRateMaxLineDto(string DealerCode, string ModelCode, decimal Rate);
record SoRateMaxAddDto(List<SoRateMaxLineDto>? Lines);

// ---- #146: DTO háº¡n má»©c phĂ¢n bá»• theo spec + chÆ°Æ¡ng trĂ¬nh Ä‘iá»u kiá»‡n/khuyáº¿n mĂ£i ----
record MngQuotaLineDto(string DealerCode, string SpecCode, decimal QtyQuota);
record MngQuotaUpdDto(List<MngQuotaLineDto>? Lines, bool UpdQtyQuota = true);
record MstQuotaDto(string DealerCode, string QuotaCode, string? QuotaName, string? ModelCondition, string? ModelPromotion, string? SpecCodeCondition, string? SpecCodePromotion, decimal QtyCondition, decimal QtyPromotion, DateTime? SOApprDateFrom, DateTime? SOApprDateTo, string? FlagActive);

// ---- #145: DTO danh má»¥c mĂ u xe ----
record CarColorSpecLineDto(string? SpecCode, DateTime? CreatedDate = null, string? CreatedBy = null, DateTime? LogLUDateTime = null, string? LogLUBy = null);
record CarColorDto(string ModelCode, string ColorCode, string? ColorExtType, string? ColorExtCode, string? ColorExtName, string? ColorExtNameVN, string? ColorIntCode, string? ColorIntName, string? ColorIntNameVN, decimal ColorFee, string? FlagActive, string? Remark, List<CarColorSpecLineDto>? Specs, DateTime? CreatedDate = null, string? CreatedBy = null, DateTime? LogLUDateTime = null, string? LogLUBy = null);

// ---- #144: DTO káº¿ hoáº¡ch Ä‘áº·t hĂ ng nhĂ  mĂ¡y + quy Ä‘á»•i spec ATMV ----
record OrderPlanHtmvLineDto(string SpecCode, string? ModelCode, decimal QtyBOApp, decimal QtySalesOrderP, decimal QtyStock, decimal QtyBOHTMV, decimal QtyStockDealer, decimal QtySalesOrderPlan, decimal QtySalesOrder, decimal QtyHTMVApp);
record OrderPlanHtmvDto(DateTime? PeriodDate, string? FlagIsMonth, List<OrderPlanHtmvLineDto>? Lines);
record OrderPlanHtmvUpdDto(List<OrderPlanHtmvLineDto>? Lines);
record AtmvNewSpecLineDto(string SpecCode, DateTime? EffDateStart, DateTime? EffDateEnd, decimal QtyMap);
record AtmvNewSpecDto(string ATMVNSCode, List<AtmvNewSpecLineDto>? Lines);
record AtmvNewSpecUpdateDto(string? FtColsUpd, string? FlagActive = null);

// ---- #141: DTO chá»‘t thĂ¡ng nhĂ¢n sá»± bĂ¡n hĂ ng ----
record SmOfMonthDtlDto(string SMCode, string? SMName, string? SMGender, DateTime? SMDateOfBirth, string? SMPhoneNo, string? SMEmail, string? SMAddress, string? ProvinceCode, string? QualificationCode, string? SMSpecialized, decimal SMYearExperence, DateTime? SMStartDate, DateTime? SMEndDate, string? DepartmentCode, string? SMPosition, string? SMType, string? CertificateCode, string? SMFlagActive, string? WebsiteLink, string? FacebookLink, string? FanpageLink, string? GroupLink, string? ZaloLink, string? SMStatus, decimal DaysOfService, string? ListDealerHyundai, DateTime? EffEndCertificate, string? AccountHTA, string? BDHStatus, DateTime? ChallengeStartDate, DateTime? ChallengeEndDate, string? QualityRank, string? SMHyundaiCode, string? IdentityCardNo, string? UpdateStatusBy, DateTime? UpdateStatusDtime, decimal ViolateNumber, string? ViolateTypeId, string? ViolateTypeName, DateTime? ViolateDateStart, DateTime? ViolateDateEnd, string? Remark);
record SmOfMonthDto(string DealerCode, DateTime HRMonth, List<SmOfMonthDtlDto>? Details);
record SalesManTypeCertificateDto(string? DepartmentCode, string? SMType, string? CertificateCode);   // #B245-B247

// ---- #139: DTO 4 há» phiáº¿u thanh toĂ¡n dá»‹ch vá»¥ theo xe ----
// #387 Plan/Actual = Sá» NGĂ€Y (server tĂ­nh, giĂ¡ trá»‹ client bá»‹ bá» qua), DeductDate = sá»‘ ngĂ y kháº¥u trá»« (float nguá»“n).
record PmtGpsDtlDto(string VIN, string? CarId, string? GPSID, DateTime? GPSStartDate, DateTime? CostGPSStartDate, DateTime? RetailDate, DateTime? CostGPSEndDate, int? PlanCostGPSDate, decimal? DeductDate, int? ActualCostGPSDate, decimal PriceGPS, decimal AmountGPS, string? ContractGPS);
record PmtGpsDto(string? PmtMonth, decimal VAT, List<PmtGpsDtlDto>? Details);
record PmtAvnDtlDto(string VIN, string? EngineNo, DateTime? InStorageDate, DateTime? AVNDate, string? SerialNo, string? AVNCode, decimal UnitPriceAVN, string? FlagPmtAVN);
record PmtAvnDto(string? PmtMonth, List<PmtAvnDtlDto>? Details);
record PmtStorageDtlDto(string VIN, string? CarId, string? StorageCodeInit, DateTime? StorageDate, DateTime? ApprovedDate2, DateTime? DeliveryOutDate, string? DealerCode, DateTime? InCostStorageDate, string? LevelStorage, DateTime? OutCostStorageDate, decimal CostStorageMonth, decimal PriceCoat, decimal PriceStorage, decimal CostCoat, decimal CostStorage, decimal TotalAmount, string? Remark);
record PmtStorageDto(string? PmtMonth, decimal VAT, List<PmtStorageDtlDto>? Details);
record PmtPdiDtlDto(string VIN, string? CarId, DateTime? StoreDate, string? StorageCodeInit, DateTime? DlvStartDate, string? DlvMnNo, string? DealerCode, decimal CostInCheck, decimal CostOutCheck, DateTime? DeliveryOutDate = null, string? ModelCode = null, string? SpecCode = null, decimal? TotalPrice = null, string? EngineNo = null);
record PmtPdiDto(string? PmtMonth, decimal AmountVAT, List<PmtPdiDtlDto>? Details);
record RqBtDetailDto(RqBtPmtDto? Pmt, List<RqBtPmtDtlDto>? PmtDtls, RqBtPmtLCDto? PmtLC, List<RqBtPmtLCDtlDto>? PmtLCDtls, RqBtGrtDto? Grt, List<RqBtGrtDtlDto>? GrtDtls, RqBtGrtLCDto? GrtLC, List<RqBtGrtLCDtlDto>? GrtLCDtls, RqBtWrtDto? Wrt, List<RqBtWrtDtlDto>? WrtDtls, List<RqBtCtrDto>? Ctrs, List<RqBtWrtCtrDto>? WrtCtrs);

record DlvMinutesDto(string VIN, string? FProvinceCode, string? TProvinceCode, string? FDistrictCode, string? TDistrictCode, string TransporterCode, string? DriverCode, DateTime? DlvStartDate, DateTime? DlvEndDate, Dictionary<string, bool>? Checklist, string? TFVCode = null, string? FGPSDvStatus = null, DateTime? ExpectedDlvEndDate = null, DateTime? MTFHExpectedDlvEndDate = null, string? DeliveryOrderNo = null, string? CreatedBy = null);
record HtmvPdiCarDto(string VIN, string? ColorCode, string? SpecCode, string? LCTemp, string? RefNo, string? ProductionMonth, string? EngineNo);
record HtmvPdiDto(List<HtmvPdiCarDto>? Cars, string? Remark = null);
record HtmvPdiCarsActionDto(List<string>? Vins);
record Dms40SoRootLineDto(string? ModelCode, string? SpecCode, string? ColorCode, decimal UnitPriceInit, decimal RequestedQuantity, string? Remark, DateTime? RequestedDate = null, decimal QtyMonthCalculationN1 = 0);   // #403
record Dms40SoRootDto(string? SORCode, string? SOType, string? DealerCode, string? SPCode, DateTime? OrderMonth, List<Dms40SoRootLineDto>? Lines);
record Dms40SoRootApproveLineDto(string? ModelCode, string? SpecCode, string? ColorCode, decimal Approved1Quantity, DateTime? Approved1Date = null);
record Dms40SoRootApproveDto(List<Dms40SoRootApproveLineDto>? Lines);
record Dms40SoRootFinishPlanLineDto(string? ModelCode, string? SpecCode, string? ColorCode, decimal Approved2Quantity, DateTime? Approved2Date = null, decimal UnitPriceInit = 0, string? Remark = null);
record Dms40SoRootFinishPlanDto(List<Dms40SoRootFinishPlanLineDto>? Lines, bool? BypassDateLimit = false);
record StoragePdiVinDto(string VIN, string? ModelCode, string? SpecCode, string? ColorCode, string? OrderNoMMS, string? EngineNo, string? KeyNo, string? AVNSerialNo, string? BatteryNo, string? FlagActive, string? Remark, DateTime? FinishDTime, string? PDIStorageStatus = null,   // #B251
    string? OrdMonthMMS = null, string? OrderMonthActual = null, string? VINYear = null);   // #361
record MnfPlOrderStatisticDto(List<MnfPlMmsRowDto>? MmsRows, string? OrderStatusQtyReturn);   // #B251-B253
record MasterPiDto(List<MasterPiCkdRowDto>? CkdRows);   // #B299-B301 - CKD lay tu WS nha may
record MasterSanXuatDto(List<string>? CacheKeys, List<MasterPiCkdRowDto>? CkdRows);   // #B302-B304
record MasterPiCkdRowDto(string? ModelCode, string? SpecCode, string? ColorCode, string? SpecDescription, string? ColumnMonth, decimal? Total);   // #B299-B301
record MnfPlMmsRowDto(string? OrderNo, string? ModelCode, string? ColorCode, string? SpecCode, decimal? QtyOrdMonthN0, decimal? QtyApprMonthN0, string? CreateDTime, string? ApprDTime, string? OrdMonth, string? ApprMonth, string? ModelName, string? SpecDescription, string? ColorName, string? OCNCode);   // #B251-B253 - 14 cot dung khuon MyBuildDBDT_Common
record ReqInvoiceCarDto(string VIN, string? HTCInvoiceNo, string? InvoiceNoFactory, string? TCGInvoiceNo, string? TypeRDReqIv = null);
record ReqInvoiceDto(List<ReqInvoiceCarDto>? Cars, string? Note = null, string? DealerCode = null);
record DealerContractCarDto(string CarId, decimal UnitPrice);
record DealerContractDto(string? DealerContractNo, string? DealerContractNoUser, string DealerCode, DateTime? ContractDate, List<DealerContractCarDto>? Cars);
// Duyá»‡t HÄ Ä‘áº¡i lĂ½: nguá»“n cho sá»­a sá»‘ HÄ ngÆ°á»i dĂ¹ng + ngĂ y HÄ ngay trong bÆ°á»›c duyá»‡t, vĂ  ghi Remark.
record DealerContractActionDto(string? Remark, string? DealerContractNoUser, DateTime? ContractDate);
record DealerContractReceiptDto(DateTime? ReceiptContractDate);
record DealerContractRootDto(string? DealerContractRoot);
record DmsDealerContractDto(string? DlrCtrNo, string DealerCode, DateTime? ContractDate, List<DmsDealerContractLineDto>? Lines = null, string? DCPType = null, string? Remark = null, bool FlagIsDelete = false);
record DmsDealerContractLineDto(string? CarId, string? OriginNo, double ProductionYear = 0, decimal UnitPrice = 0, DateTime? ApprovedDate = null, string? FlagDepositPmt = null, string? Remark = null);
record DealerContractUpdateDto(string? FtColsUpd, string? BankCodeMD = null, string? FilePath = null);
record DmsSelectBankMDDto(string? BankCodeMD, string? FlagDlrCtrAdjust);
// HTC duyá»‡t 2 cáº¥p (Level 1|2) hoáº·c tá»« chá»‘i â€” theo TConst.HTCSignStatus.
record DmsHtcApproveDto(int Level = 1, bool Reject = false, string? Remark = null, string? FilePath = null);
record DmsDlrApproveDto(string? Remark = null, string? FilePath = null, bool SendMail = false);
record DmsCtrCancelDto(string? Remark = null);
record DmsCancelMinutesDto(string DlrCtrNo, string? Remark, string? FlagIsDelete, string? DealerCode = null, string? FileName = null, string? FilePath = null);
record CancelMinutesUpdateDto(string? FtColsUpd, string? FilePath);
record DmsCancelBankMDDto(string DlrCtrNo, string? BankCodeMD, string? Remark, string? FlagIsDelete);
record CancelBankMDActionDto(string? RemarkDlr = null, bool SendMail = false, string? RemarkBank = null);
record GrtClaimCarDto(string VIN, decimal UnitPrice, string? BankCode);
record GrtClaimDto(string DealerCode, DateTime? ContractDate, string FlagisHTC, List<GrtClaimCarDto>? Cars, string? Remark = null, string? BankAccountNo = null, int? NumberOfGuaranteeExt = null);
record GrtClaimApproveDto(string? FileSigned = null);
record GrtClaimMultiDto(List<string>? GrtClaimNos);
record GrtClaimRejectDto(string? Remark = null);
record CBReqCarDto(string VIN, string? StorageCodeFrom, string StorageCodeTo, string? TypeCB, string? Remark, string? LoaiThung = null);
record CBReqDto(List<CBReqCarDto>? Cars, string? Remark = null);
record CbReqActionDto(string? Remark = null);
record StorageRearrangeCarDto(string VIN, string? StorageCodeFrom, string StorageCodeTo, string? Remark, DateTime? ExpectedStartDate = null, DateTime? ExpectedEndDate = null, DateTime? CreatedDate = null, string? CreatedBy = null);
record StorageRearrangeDto(List<StorageRearrangeCarDto>? Cars, string? Remark = null, DateTime? CreatedDate = null);
// Duyá»‡t chuyá»ƒn kho: nguá»“n dĂ¹ng Má»˜T hĂ m/cáº¥p vá»›i cá» `strFlagUnapprove` (nghá»‹ch Ä‘áº£o) â€” á»Ÿ Ä‘Ă¢y phÆ¡i ra `Approve`.
record ScApproveDto(bool Approve = true, string? Remark = null);
record ScCarUpdateDto(DateTime? ExpectedEndDate, string? Remark);
record InsuranceReqCarDto(string VIN, DateTime? ExpectedStartDate, decimal InsAmount, int InsuranceDay, string? LocationFrom, string? LocationTo, decimal Price, decimal Rate, string? TransporterCode, string? Remark, string? RefOrdType = null, string? RefOrdNo = null, string? ProvinceCodeFrom = null, string? ProvinceCodeTo = null, DateTime? DeliveryOutDate = null);
record EmailAutoTempLineDto(string? DealerCode, string? CusID, string? CusEmail,
    string? Subject, string? Body, string? TypeEmail, string? Status);   // #591
record MstInsCompanyDto(string? InsCompanyCode, string? InsCompanyName, string? FlagActive,
    string? Address, string? Tel, string? Fax, string? Website);   // #569 Â§12
record MstInsTypeDto(string? InsCompanyCode, string? InsTypeCode, DateTime? EffectiveDate, string? InsTypeName, string? FlagActive);
record InsuranceReqDto(string InsCompanyCode, string InsTypeCode, List<InsuranceReqCarDto>? Cars, DateTime? EffectiveDate = null, string? Remark = null);
record InsApproveDto(string? Remark);
record InsCarUpdateDto(int InsuranceDay, decimal InsAmount, string? Remark);
record CarLocationDto(string VIN, string? LocationOld, string Location);
record ReqRedeemCarDto(string VIN, string? CarId, string? DealerCode, string? TypeDMReq, string? BankCode, DateTime? CDRLCreatedDate = null, string? MMSDocReqIdx = null);
record ReqRedeemDto(List<ReqRedeemCarDto>? Cars, string? Note = null);
record MnfPlOrderLineDto(string ModelCode, string? SpecCode, string? SpecDescription, string? ColorCode, int Quantity, int MnfPlIdx, int QtyOrdMonthN0 = 0, int QtyMonthN1 = 0, int QtyMonthN2 = 0, int QtyMonthN3 = 0);
record MnfPlOrderDto(string OrdType, string? OrdMonth, string? Remark, List<MnfPlOrderLineDto>? Lines);
record TestCarRegisterCarDto(string VIN, string? ModelCode);
record TestCarRegisterDto(string DealerCode, List<TestCarRegisterCarDto>? Cars);
record PrincipleContractApproveDto(string PrincipleContractNo, string? PartnerUserCode = null, string? FilePath = null);
record PrincipleContractDto(string DealerCode, string PrincipleContractNo, string BankInfo, DateTime? PrincipleContractDate, DateTime? PrincipleContractExpectedDate, string Representative, string JobTitle, string? DealerSignStatus = null, DateTime? DealerSignDTime = null, string? DealerSignBy = null, string? NPPSignStatus = null, DateTime? NPPSignDTime = null, string? NPPSignBy = null, string? FlagActive = null, DateTime? CreateDTime = null, string? FilePath = null, DateTime? LogLUDateTime = null, string? LogLUBy = null);
record PrincipleContractEditDto(string? BankInfo, DateTime? PrincipleContractDate, DateTime? PrincipleContractExpectedDate, string? Representative, string? JobTitle);
record PrincipleContractBatchRowDto(string? PrincipleContractNo, string? BankInfo, DateTime? PrincipleContractDate,
    DateTime? PrincipleContractExpectedDate, string? Representative, string? JobTitle);   // #5834
record CtmVisitDto(string? DealerCode, string Gender, string RangeAge, string ModelCode);
record DriveTestDto(string? DealerCode, string DriverTestType, string? DrvTestPlateNo, string TestModelCode, DateTime? DriveDate, string? CustomerCode, string CustomerName, string PhoneNo, string Address, string DriverLicenseNo, string? RangeAge, string? Email, string? FlagActive = null);
record DriveTestUpdateDto(string? DrvTestPlateNo, string? TestModelCode, DateTime? DriveDate, string? CustomerName, string? PhoneNo, string? Address, string? Email,
    // #1012: nguá»“n (`DLR_DriveTestUpdate_New20181119`, Biz.HTC.WH.cs:106538) ghi BA cá»™t nĂ y VĂ” ÄIá»€U KIá»†N
    // (Báº®T BUá»˜C, nĂ©m lá»—i náº¿u rá»—ng) má»—i láº§n sá»­a â€” DTO táº¡o (`DriveTestDto`) Ä‘Ă£ cĂ³ sáºµn cáº£ ba nhÆ°ng DTO sá»­a
    // chÆ°a tá»«ng cĂ³, nĂªn PUT khĂ´ng thá»ƒ sá»­a Ä‘Æ°á»£c cĂ¡c trÆ°á»ng nĂ y dĂ¹ entity Ä‘Ă£ cĂ³ cá»™t.
    string? CustomerCode = null, string? DriverLicenseNo = null, string? RangeAge = null);
record RegisterOrgDto(string Name);

// Cáº­p nháº­t ngĂ y giao xe theo LĂ” dĂ²ng (nguá»“n nháº­n báº£ng `dtInput_CarDeliveryDate` nhiá»u dĂ²ng).
record CarDeliveryDateDto(List<CarDeliveryDateRowDto>? Rows);
// Sá»­a biĂªn báº£n giao xe theo LĂ” dĂ²ng (nguá»“n nháº­n báº£ng `dtInput_Sto_DlvMinutes`).
record DlvUpdDatesDto(List<DlvUpdDatesRowDto>? Rows);
// Sá»­a giĂ¡ dĂ²ng bĂ¡n láº» theo LĂ” (nguá»“n nháº­n báº£ng `dtInput_DealDetail` nhiá»u dĂ²ng).
record DealDetailPriceDto(List<DealDetailPriceRowDto>? Rows);
// Sá»­a sá»‘/ngĂ y hoĂ¡ Ä‘Æ¡n khĂ¡ch theo LĂ” (nguá»“n nháº­n báº£ng `dtInput_DealDetail` nhiá»u dĂ²ng).
record DealDetailCusInvoiceDto(List<DealDetailCusInvoiceRowDto>? Rows);
// Sá»­a ngĂ¢n hĂ ng tĂ i trá»£ theo LĂ” (nguá»“n nháº­n báº£ng `dtInput_DLS_Deal` nhiá»u dĂ²ng).
record DealUpdBankCodeDto(List<DealUpdBankCodeRowDto>? Rows);
record DealUpdBankCodeRowDto(string? DealNo, string? BankCodeNew);
record DealDetailCusInvoiceRowDto(string? DealNo, string? CarId, string? CusInvoiceNoNew, DateTime? CusInvoiceDateNew);
record DealDetailPriceRowDto(string? DealNo, string? VIN, decimal? PriceNew);
record DlvUpdDatesRowDto(string? VIN, string? DlvMnNo, string? DeliveryOrderNo, DateTime? DateNew);
record DlvUpdProvinceDto(List<DlvUpdProvinceRowDto>? Rows);
record DlvUpdProvinceRowDto(string? DlvMnNo, string? VIN, string? FProvinceCodeNew, string? FDistrictCodeNew, string? TProvinceCodeNew, string? TDistrictCodeNew);
record CarDeliveryDateRowDto(string? VIN, string? DlvMnNo, string? DeliveryOrderNo, string? CarId, string? DealNo, DateTime? CarDeliveryDate);

// #932
record RptKpiLegacyDto(
    string? DealerCode, string? RptYear, string? RptMonth, string? RptBy, string? Status,
    decimal? EnginerNumber, decimal? AdvisoryNumber, decimal? EnginerBP, decimal? StaffOrther,
    decimal? CavityRONumber, decimal? CavityBPNumber, decimal? CavityParkingNumber,
    decimal? CountPaymentGJ, decimal? CountWarrantyGJ, decimal? CountLocalGJ, decimal? CountRepairedGJ, decimal? CountOtherGJ,
    decimal? CountPaymentBP, decimal? CountWarrantyBP, decimal? CountLocalBP, decimal? CountRepairedBP,
    decimal? CountOrtherBP, decimal? CountInsurancePaymentBP,
    decimal? AmountGJWarranty, decimal? AmountGJLocal, decimal? AmountGJPayment,
    decimal? AmountBPPayment, decimal? AmountBPWarranty, decimal? AmountBPLocal, decimal? AmountBPPaymentInsurance,
    decimal? AmountPartRO, decimal? AmountPartSO, decimal? AmountOill,
    decimal? AmountServiceGJ, decimal? AmountServiceBP, decimal? HourGJ, decimal? HourBP);
// #1481: Ser_Suggest_Price_SaveTST â€” phiáº¿u Ä‘á» xuáº¥t giĂ¡ (header + dĂ²ng). Nguá»“n nháº­n `objFlagIsDelete` + header + DataSet dĂ²ng.
record SuggestPriceSaveDto(string? FlagIsDelete, string? SuggestPriceNo, string? DealerCode, string? Description, List<SuggestPriceLineDto>? Lines);
record SuggestPriceLineDto(string? DeliveryFormCode, string? VINCode, string? DMSPartCode, string? VieName, string? Remark);

// #1482: SerROStatusUpdatePaid_New20220926 â€” chuyá»ƒn RO sang Paid + ghi má»‘c thanh toĂ¡n. Nguá»“n nháº­n strStatusDate/strIsCusPaymentAll/strAmountFromMC/strPointTotal/objCrdDealSerRO/strAmountDiscountOther.
record RoPaidDto(DateTime? StatusDate, string? IsCusPaymentAll, string? AmountFromMC, string? PointTotal, string? AmountDiscountOther, string? CrdDealSerRO);

// #1486: Ser_MST_ROWarrantyWork_Save â€” danh má»¥c cĂ´ng báº£o hĂ nh hĂ£ng. Nguá»“n nháº­n ds_ListROWarrantyWork
// (má»—i dĂ²ng: ROWWorkCode/ROWWorkName/Model/RateHour/Price/RatePrice/VAT/Remark/AppTypeCode).
record ROWarrantyWorkDto(string? ROWWorkCode, string? ROWWorkName, string? Model, decimal? RateHour, decimal? Price, decimal? RatePrice, decimal? VAT, string? Remark, string? AppTypeCode, string? FlagActive = null);
record FilePathVideoDto(string? FilePathVideoCode, string? IdxView, string? FilePathVideoName, string? FilePathVideo, string? FilePathAvatar, string? Remark, string? FlagActive = null);   // #1494 Ser_Mst_FilePathVideo
record ModelAudImageDto(string? ModelCode, string? ReceptionFAudType, string? FilePath, string? Remark, string? FlagActive = null);   // #1496 Ser_Mst_ModelAudImage

// ===== merge: khai bĂ¡o bá»‹ rÆ¡i khi há»£p record (CmSeq cá»§a master; 2 record cá»§a session-a) =====
/// <summary>#337 Port 1:1 `myUtil_GetCmSeqCode` (TCMotor BizCarSv.Common.cs:814) â€” dĂ£y sá»‘ dĂ¹ng chung cá»§a
/// Ser_App.AppNo / Ser_RO.RONo / Ser_Inv_Quote.QuoteNo / Ser_Inv_StockAdj.StockAdjNo / Ser_InsuranceContract ("HDBH-"):
/// máº«u `{Prefix}{DealerCode}-{yyMMdd}-NNN`, reset Má»–I NGĂ€Y, NNN = 3 kĂ½ tá»± cuá»‘i cá»§a Max(mĂ£ khá»›p máº«u) + 1 (khĂ´ng cĂ³ â‡’ 001).</summary>
static class CmSeq
{
    public static string Pattern(string prefixForSearch, string dealerCode) => $"{prefixForSearch}{dealerCode}-{DateTime.Now:yyMMdd}-";
    public static string Next(IEnumerable<string> existing, string pattern)
    {
        var max = existing.OrderByDescending(x => x, StringComparer.Ordinal).FirstOrDefault();
        var seq = max is null ? 1 : (int.TryParse(max[^3..], out var last) ? last + 1 : 1);
        return pattern + seq.ToString("000");
    }
}
record ReqPaymentDiscountDecideDto(bool Approve);
record SoSupportLineDto(string? ModelCode, string? SpecCode, string? ColorCode, DateTime? ApprovedDate, DateTime? DepositDutyEndDate, DateTime? GrtEndDate, DateTime? CarDueDate);
record GoiYDatHangHtcDto(string DealerCode, string ModelCode, string? SpecCode, string RptMonth, decimal Qty);   // #5909
// #30076 â€” Rpt_DuBaoDatHang5THTMV: xem comment route /api/reports/dubaodathang-5t-htmv.
record RptDuBaoDatHang5THTMVDetailCreateDto(string? SpecCode, string? ModelCode,
    decimal? QtySellCusMonth12, decimal? QtySellCusMonth6, decimal? QtySellCusMonth3, decimal? QtySellCusMonth1,
    decimal? QtyStorageDealer, decimal? QtyBODealer, decimal? QtyStorageHTV, decimal? QtyBOHTMV, decimal? TotalStorage);
record RptDuBaoDatHang5THTMVCreateDto(string? RptDBDH5TCode, string? FlagIsMonth, List<RptDuBaoDatHang5THTMVDetailCreateDto> Details);
record RptDuBaoDatHang5THTMVPlanDto(string SpecCode, decimal QtyChoose, decimal QtyPlanMonthN, decimal QtyPlanMonthN1, decimal QtyPlanMonthN2, decimal QtyPlanMonthN3, decimal QtyPlanMonthN4);
record GoiYDatHangDealerDto(string DealerCode, string ModelCode, string? SpecCode, decimal Qty);   // #5909


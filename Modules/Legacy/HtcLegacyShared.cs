using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using MiniHTC.Data;
using MiniHTC.Models;
using MiniHTC.Services;

namespace MiniHTC.Modules.Legacy;

internal static partial class HtcLegacyShared
{

    // ===== Master generic (port 1:1 loạt Frm masters code/name) =====
    // #323 Các category đã chuyển sang bảng RIÊNG (đủ cột nguồn) — CẤM ghi qua bảng chung để không còn 2 nguồn sự thật.
    internal static readonly Dictionary<string, string> MasterMovedCategories = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        ["Position"] = "/api/mstpositions",                       // #319 Mst_Position
        ["Qualification"] = "/api/mstqualifications",             // #319 Mst_Qualification
        ["SalesGroupType"] = "/api/masters/dealer-salesgroup-types", // #321 Mst_DealerSalesGroupType
        ["Bank"] = "/api/mstbanks",                               // #324 Mst_Bank (đủ 15 cột ở #311)
        ["Province"] = "/api/mstprovinces",                       // #325 Mst_Province (#227)
        ["District"] = "/api/mstdistricts",                       // #325 Mst_District (khoá cặp ProvinceCode+DistrictCode)
        // #326 16 danh mục còn lại đã có bảng riêng (0 chỗ đọc Masters) — dữ liệu cũ trong Masters vẫn GET được, chỉ chặn GHI.
        ["Department"] = "/api/departments",
        ["Discount"] = "/api/discounts",
        ["PortType"] = "/api/masters/port-types",
        ["SalesOrderType"] = "/api/masters/salesorder-types",
        ["DealerBank"] = "/api/dealerbanks",
        ["BusinessPlan"] = "/api/plans",
        ["CarSpec"] = "/api/carspecs",
        ["CarOCN"] = "/api/carocns",
        ["Marriage"] = "/api/masters/marriages",
        ["PaymentTerm"] = "/api/paymenttermmsts",
        ["DealerZone"] = "/api/dealerzones",
        ["InvoiceSetup"] = "/api/invoicesetups",
        ["StorageRate"] = "/api/storagerates",
        ["DevicePrice"] = "/api/deviceprices",
        ["CarModelStd"] = "/api/carmodelstds",
        ["Zone"] = "/api/zones",
    };

    // Catalog: mỗi mục = 1 màn Frm gốc của 2010.HTC.
    // #COLORVIN — FrmUpdateCar/TblColorVin báo thiếu 2 cột VIN_Color_Ext_Name_Vn/VIN_Color_Int_Name_Vn
    // (check_cot_1to1.py). Đã trace: TblColorVin (DbDefine.cs:658, 2021.1.TCMotor) KHÔNG phải bảng SQL
    // riêng — MasterInit.cs:337-357 build nó HOÀN TOÀN TRONG MEMORY bằng cách copy 1:1 từng dòng từ
    // TblColor (Model_Code/Color_Code→VIN_Color_Code/Color_Ext_Code→VIN_Color_Ext_Code/...). TblColor
    // (DbDefine.cs:677-693) là màu 2-tông theo Model: (ModelCode,ColorCode)→ExtCode/ExtName/ExtNameVn +
    // IntCode/IntName/IntNameVn + Fee + FlagActive — chính là nguồn của FrmColor, đã port ở Mini dưới
    // dạng generic phẳng `MasterItem{Category="Color",Code,Name}` (1 category = 1 Code+Name, dòng dưới).
    // Cấu trúc phẳng này đã CHỦ ĐÍCH đơn giản hoá, bỏ cặp Ext/Int + biến thể Vn — 2 cột báo thiếu chính
    // là nửa tiếng Việt của cặp Ext/Int đó. Khôi phục đủ sẽ cần tách Color khỏi MasterItem phẳng thành
    // entity 2-tông riêng, kéo theo FrmColor + lưới FrmUpdateCar (ColorVinCode/ColorVinName,
    // FrmUpdateCar.cs:83-89) + mọi nơi đọc `ColorVinCode` qua TblColorVin (DealerService.cs:1122,
    // SalesService.cs:2550/3375/4280/6206/6784/7019/7208 — DealDtl/DoDtl/DcDtl/GrtDtl/Pmd/Cdr/CdrD/
    // RejectCar) — vượt khuôn "vá cột thiếu" 1 cụm, hoãn sang lượt port lại Color riêng. SKIP có điều
    // tra, không port 2 cột này vào MasterItem (không có chỗ chứa Ext/Int riêng).
    internal static readonly (string Cat, string Label)[] MasterCatalog = new (string Cat, string Label)[]
    {
        ("Color", "Màu xe (FrmColor)"),
        ("DealerType", "Loại đại lý (FrmDealerType)"),
        // check_cot_1to1.py báo bảng "CarCancelType" thiếu cột "CarCancelTypeName" — SAME false-positive
        // pattern như CustomerBase (xem ghi chú ở dòng ~194): tên hiển thị đã có sẵn qua MasterItem.Name
        // của chính category này (Code/Name phẳng), tool chỉ không nhận ra pattern Category+Code+Name do
        // so khớp theo tên cột literal. SKIP, không port cột riêng. (Join dùng tên hiển thị thật đã thêm ở
        // GET /api/cancels → carCancelTypeView, GET dtlhistory → contractUpdateTypeName.)
        ("CarCancelType", "Lý do hủy xe (FrmCarCancelType)"),
        ("ContractCancelType", "Lý do hủy hợp đồng (FrmContractCancelType)"),
        ("Certificate", "Chứng chỉ/Chứng nhận (FrmCertificate)"),
        ("InsCompany", "Công ty bảo hiểm (FrmMstInsCompany)"),
        ("InsType", "Loại bảo hiểm (FrmMstInsType)"),
        ("Maintenance", "Bảo dưỡng (FrmMaintenance)"),
        ("BusinessStatus", "Tình trạng KD (FrmBusinessStatus)"),
        ("Group", "Nhóm (FrmMngGroup)"),
        ("PaymentType", "Hình thức thanh toán (FrmPaymentType)"),
        ("SalesType", "Loại bán hàng (FrmSalesType)"),
        ("StaffType", "Loại nhân viên (FrmStaffType)"),
        ("CarCancelReason", "Lý do hủy (FrmUpdateCar_Status)"),
        ("Model", "Model xe (FrmModel)"),
        ("CarSpecInvoice", "Cấu hình HĐ (FrmCarSpecInvoice)"),
        ("CarAllocationArea", "Phân bổ xe theo vùng (FrmMst_CarAllocationByArea)"),
        ("SalesInvThreshold", "Ngưỡng tồn kho bán (FrmMstSalesInventoryThreshold)"),
        ("DealerInvThreshold", "Ngưỡng tồn ĐL (FrmMst_DealerInventoryThreshold)"),
        ("Training", "Khóa đào tạo (FrmMst_TrainingMng)"),
        ("SalesManCert", "Chứng chỉ NVBH (FrmMst_SalesManCertificateMng)"),
        // ---- TCMotor (2021.1) master code/name ĐÃ verify Ser_MST (giữ dạng catalog) ----
        ("WarrantyImageType", "Loại ảnh bảo hành (FrmMstWarrantyImageTypeMng: ROWPTCODE/NAME) [TCMotor]"),
        ("WarrantyExtItem", "Hạng mục gia hạn BH (FrmMstWarrantyExtensionItemMng: WRTRENECATE) [TCMotor]"),
        // (BOM đã port dedicated /api/boms — bỏ stub dup; ExtraWork/ExtraParts có cột giá/VAT → port dedicated; gỡ ~38 generic bịa + 15 TCMotor bịa)
        ("CostType", "Loại chi phí (FrmMst_QuanLyLoaiChiPhi)"),
        // #232: GỠ "DeliveryLocation" khỏi catalog chung — khoá thật của nguồn là CẶP (Code, DealerCode)
        //       mà `MasterItem` chỉ khoá `Category+Code` ⇒ hai đại lý trùng mã sẽ ĐÈ nhau.
        //       Đã port thành entity riêng + `/api/deliverylocations` (tiền lệ BOM/ExtraWork).
        ("DeliveryForm", "Hình thức giao hàng (FrmMst_DeliveryFormMng) [TCMotor]"),
        ("OrderComplainType", "Loại khiếu nại đơn PT (FrmMst_OrderComplainTypeMng) [TCMotor]"),
        ("OrderComplainImageType", "Loại ảnh khiếu nại (FrmMst_OrderComplainImageTypeMng) [TCMotor]"),
        // check_cot_1to1.py báo thiếu `CustomerBaseName` trên Mst_CustomerBase — đã trace: KHÔNG phải cột chết,
        // nhưng đã có sẵn qua `MasterItem.Name` của category này (DbDefine.cs:2233-2236 xác nhận CustomerBaseCode/
        // CustomerBaseName là cặp Code/Name của CHÍNH bảng này, giống mọi category khác trong catalog) — tool báo
        // thiếu vì so khớp theo tên cột literal, không nhận ra pattern Category+Code+Name phẳng. SKIP, không port riêng.
        ("CustomerBase", "Nguồn gốc khách hàng (FrmCustomerBase)"),
        ("Plant", "Nhà máy sản xuất (FrmPlant)"),
        // check_cot_1to1.py báo `FrmNewCustomer`/`FrmNewRetailContract` bảng `CardType` thiếu cột
        // `IDCardTypeName`. Trace: bảng master thật `Mst_CardType` (DbDefine.cs:2884-2891, bản Release.2025)
        // gồm IDCardType/IDCardTypeName/CreatedDate/FlagActive — nạp vào cache MasterInit qua
        // BizHTC.Common.cs:790,848, dùng làm combo Code/Name ở `FrmNewCustomer.cs:110-118`
        // (`lueIDCardType`, ValueMember=IDCardType, DisplayMember=IDCardTypeName) và tương tự
        // `FrmNewRetailContract.cs`. KHÁC với field code `IDCardType` đã có trên DealerCustomer/DlrContract —
        // đây là bảng danh mục loại giấy tờ (CMND/CCCD/Passport...) chưa từng port. Thêm category generic,
        // cùng khuôn CarCancelType/DealerType — Code/Name đã đủ, không cần entity/Seeder/DTO riêng.
        ("CardType", "Loại giấy tờ tùy thân (Mst_CardType, combo FrmNewCustomer/FrmNewRetailContract)"),
        // check_cot_1to1.py báo `FrmUpgradeOrder`/`FrmUpgradeOrderApprove`/`FrmUpgradeOrderApprovePlan`
        // bảng `SalesPolicy` thiếu cột `SPName`. Trace: bảng master thật `Mst_SalesPolicy`
        // (DbDefine.cs:122 `Tbl_SalesPolicy = "Mst_SalesPolicy"`, class `TblSalesPolicy` :2159-2164) CHỈ 3 cột
        // SPCode/SPName/FlagActive — `Mst_SalesPolicyService.SalesPolicy_Get()` nạp làm combo
        // ValueMember=SPCode/DisplayMember=SPName ở cả 3 màn (`FrmUpgradeOrder.cs:111-112,379-394`,
        // `FrmUpgradeOrderApprove.cs:81-82,267-280`, `FrmUpgradeOrderApprovePlan.cs:83-84,270-283`).
        // KHÁC entity `SalesPolicyMst`/`SPL_SalesPolicyMst` đã port (bảng chính sách hỗ trợ bán có dòng
        // đại lý/năm SX/tiền hỗ trợ) — đây là danh mục code/name riêng, nhỏ, dùng làm combo chọn `SPCode`
        // đã lưu sẵn trên `SalesOrder`/`Dms40SoRoot` (grep `SPCode` trong Program.cs/Entities.cs). Thêm
        // category generic, cùng khuôn CardType/CarCancelType — không cần entity/Seeder/DTO riêng.
        ("SalesPolicy", "Chính sách bán hàng (Mst_SalesPolicy, combo FrmUpgradeOrder*)"),
        // check_cot_1to1.py báo `FrmStoF_GPSIn`/`FrmMngStoF_GPSIn` bảng "Mst_GPSInType" thiếu cột
        // `GPSInTypeName`. Trace: bảng master thật `Mst_GPSInType` (DbDefine.cs:197 hằng bảng,
        // `TblMst_GPSInType` :3586-3591 gồm GPSInType/GPSInTypeName/FlagActive), SELECT thuần không JOIN
        // (`Mst_GPSInType_GetX`, Biz.HTC.WH.cs:13432-13520). Cả 2 màn dùng y hệt combo
        // (ValueMember=GPSInType, DisplayMember=GPSInTypeName). Thêm category generic, không cần entity/
        // Seeder/DTO riêng.
        ("GPSInType", "Loại nhập kho GPS (Mst_GPSInType, combo FrmStoF_GPSIn/FrmMngStoF_GPSIn)"),
        // check_cot_1to1.py báo `FrmCtr_ContractTypeModel` bảng "Ctr_ContractTypeModel" thiếu cột
        // `mpm_PmtMethodName` (và riêng "Mst_PaymentMethod" thiếu `PmtMethodName`) — tiền tố thường `mpm_`
        // ĐÚNG bẫy alias JOIN (`Ctr_ContractTypeModel_GetX`, BizHTC.MasterData.cs:11678-11703:
        // `inner join Mst_PaymentMethod mpm on cctm.PmtMethodNo = mpm.PmtMethodNo`). `Mst_PaymentMethod`
        // bản thân (DbDefine.cs:2870-2874) là bảng danh mục Code/Name nhỏ, CHƯA từng port — thêm category
        // generic ở đây để GET /api/contracttypemodels join lấy tên hiển thị, KHÔNG thêm cột lưu trùng trên
        // `ContractTypeModel` (xem enrich ở route đó).
        ("PaymentMethod", "Hình thức thanh toán HĐ (Mst_PaymentMethod, combo FrmCtr_ContractTypeModel)"),
        // check_cot_1to1.py báo `FrmDatHangSX` bảng "MnfPlOrderType" thiếu cột `OrdTypeName`. Trace: bảng
        // master thật `Mst_MnfPlOrderType` (DbDefine.cs:217 hằng bảng, `TblMnfPlOrderType` :4035-4043 gồm
        // OrdType/OrdTypeName/FlagActive) nạp qua `SalesService.MMS_Mst_MnfPlOrderType_Get()` (web service
        // sang app NM — nguồn ở app khác nhưng bảng tra cứu này dùng chung) làm combo "Đơn Hàng"
        // (ValueMember=OrdType, DisplayMember=OrdTypeName) ở cả `FrmDatHangSX.cs:72` và `FrmQLDatHangSX.cs:203`.
        // KHÁC cột `OrdType` tự do đã lưu trên `MnfPlOrder` (giá trị code, không có bảng tra tên) — đây là
        // danh mục Code/Name riêng, nhỏ, chưa từng port. Cùng khuôn CardType/SalesPolicy — không cần entity/
        // Seeder/DTO riêng.
        ("MnfPlOrderType", "Loại đơn hàng sản xuất (Mst_MnfPlOrderType, combo FrmDatHangSX/FrmQLDatHangSX)"),
        // check_cot_1to1.py báo `FrmMstPolicy_New` bảng "SPL_SalesPolicyMst" thiếu cột `FormBusinessSupportName`.
        // Trace: KHÔNG phải cột trên SalesPolicyMst — SQL thật (`BizHTC.Report.cs:22511-22543`) lấy tên qua
        // `left join Mst_FormBusinessSupport mst_fbs on g.FormBusinessSupportCode = mst_fbs.FormBusinessSupportCode`,
        // đúng bẫy alias JOIN (cùng dạng `mpm_`/`mst_fbs` đã ghi ở category PaymentMethod trên). Bảng tra cứu
        // thật `Mst_FormBusinessSupport` (DbDefine.cs:278 hằng bảng, FormBusinessSupportCode/Name :3492-3493)
        // CHƯA từng port — thêm category generic để enrich tên hiển thị cho `SalesPolicyMst.FormBusinessSupportCode`
        // đã có sẵn, KHÔNG thêm cột lưu trùng trên entity.
        ("FormBusinessSupport", "Hình thức hỗ trợ bán (Mst_FormBusinessSupport, enrich SalesPolicyMst.FormBusinessSupportCode)"),
    };


    // Category có cha bắt buộc (audit 2026-09-03 — FrmDistrict cần ProvinceCode, FrmProvince cần AreaCode; bỏ sót ở lần port đầu tiên).
    // audit 2026-09-03: "Certificate" cần scope theo SMType (Mst_SalesManType) — nguồn FrmCertificate.cs cột
    // SMType + FrmCreateSalesMan lọc chứng chỉ theo SMType đã chọn (lueSMType_EditValueChanged → dvCer.RowFilter SMType).
    internal static readonly Dictionary<string, string> MasterParentRule = new Dictionary<string, string> { ["District"] = "Province", ["Province"] = "__Area__", ["Certificate"] = "__SalesManType__" };


    // ===== Đề nghị làm hồ sơ đăng ký xe (Car_DocReq — port 1:1 FrmNewDocReq/FrmMngDocReq, DMSales.Foton) =====
    internal static readonly string[] _docReqFlow = { "Draft", "Submitted", "Done" };


    // ===== Bảo lãnh ngân hàng (BankGuarantee — port 1:1 FrmBankGrt, cụm Bank/TERP.BankClient) =====
    // 🔴 Bảo lãnh ngân hàng dùng mã trạng thái của nguồn (TConst.Stage), KHÔNG phải chuỗi tự đặt.
    // WarningPeriod = 3 (TConst.HTCConst.WarningPeriod) — dùng cho cả guard kỳ hạn lẫn công thức kỳ cảnh báo.
    internal const int BankGrtWarningPeriod = 3;


    // Ghi chú chung cho RBAC cổng ngân hàng — dùng cho cả /api/bankdos, /api/banktms, /api/bankgrts.
    internal const string BankRbacFilterNote = "Cổng ngân hàng (TERP.WSBank) lọc theo VAI TRÒ: '0' giám sát → BankCodeMonitor, '1' phát hành → BankBUCode. Riêng thế chấp VIN lọc theo MortageBankCode với pattern MBBankBUPattern.";


    // #320 "Loại bảo lãnh/LC" — nguồn KHÔNG có bảng/biz: FrmNewGrt.cs:283-290 / FrmMngGrt.cs:270-277 dựng lookup CỨNG 4 dòng
    // (TblGuaranteeType: GuaranteeType + GuaranteeTypeName), mã theo TConst.GuaranteeType.
    internal static string GuaranteeTypeName(string? code) => code switch
    { "BL" => "Bảo lãnh", "LCTC" => "LC trả chậm", "LCUP" => "LC Upas", "EPLC" => "EPLC", _ => code ?? "" };


    // ===== 🔴 ĐẨY HOÁ ĐƠN SANG HỆ HDDT (hoá đơn điện tử) — port BizHTC.InvoiceHTC_TCG.cs =====
    // Mã tra cứu `OS_HDDT_InvoiceCode` do **hệ HDDT/TVAN CẤP** (hàm OS_MstSvTVAN_MstSv_Seq_Common_Get),
    // KHÔNG được tự sinh. Port cũ tự bịa "HDDT"+số ⇒ mã đó tra cứu KHÔNG RA ở cổng hoá đơn điện tử.
    // ⚠️ Nguồn KHÔNG có cột trạng thái đẩy riêng ⇒ ở đây KHÔNG bịa mã trạng thái:
    // "đã đẩy" = đã có mã tra cứu, "chưa đẩy" = mã còn rỗng.
    internal static readonly Dictionary<string, string> paymentMethodNames = new Dictionary<string, string>
    {
        ["CK"] = "Chuyển khoản",
        ["TM"] = "Tiền mặt",
        ["TMCK"] = "Tiền mặt / chuyển khoản",
        ["DTCN"] = "Đối trừ công nợ",
        ["TTD"] = "Thanh toán khác",
    };


    internal static readonly Dictionary<string, string> vatStatusNames = new Dictionary<string, string>
    {
        ["P"] = "Chờ duyệt",
        ["F"] = "Đã duyệt / đã phát hành",
        ["C"] = "Đã huỷ",
        ["R"] = "Bị từ chối",
    };


    // ===== Giao dịch bán buôn xe ĐL→ĐL (WholesaleDeal — port 1:1 FrmNewDealToDealer, SalesDealer) =====
    // ===== #158: BÁO CÁO GỬI HÃNG HMC (HMC_Report) =====
    // Nguồn: `myDealerSales_GenerateHMCReport` (BizHTC.DealerSales.cs:24, csproj 110, md5 c5cf9085 khớp 2 máy).
    // 🔴 Chuỗi `PerformContents` dài ĐÚNG 54 ký tự — hợp đồng dữ liệu với hãng; nguồn NÉM LỖI nếu khác 54.
    internal static string BuildHmcPerformContents(string? dealerCode, DateTime performDate, string vin, string deliveryType, string? salesType, DateTime createdDate)
        => "A26AD"                                              // DistributorCode, fix cứng (5)
         + (dealerCode ?? "").PadRight(10)                      // DealerCode căn TRÁI (10)
         + performDate.ToString("yyyyMMdd")                     // PerformDate (8)
         + vin                                                  // VIN (17)
         + deliveryType                                         // DeliveryType (4)
         + (salesType ?? "").PadRight(2)                        // SalesType căn TRÁI (2)
         + createdDate.ToString("yyyyMMdd");                    // CreatedDate (8)


    // ===== #B121/#B122 TÍNH TRƯỚC KHI DUYỆT HOÁ ĐƠN HTC & HTCLD — `VAT_HTCInvoice_CalcBeforeAprr`
    //       và `VAT_HTCLDInvoice_CalcBeforeAprr` =====
    // Trace LIVE: `HDDTIntergration.cs:10196` (HTC) và `:10413` (HTCLD). 3B đo thật, **khớp cả 2 máy**:
    //   `10196/43780da461a854440179fe5faee7a9e6` · `10413/5b8b479182d5eeb00885fcd0fffd20ce`.
    // 🔴🔴 **CHẠY THỬ — KHÔNG LƯU. Đường "Return Good" gọi `RollbackSafety`, KHÔNG phải `CommitSafety`**:
    //      `// Return Good:  RollbackSafety(_dbMain);  RollbackSafety(_dbWH);  return mdsFinal;`
    //    Nguồn **có** gọi `VAT_HTCInvoiceApproveX` (ghi thật) nhưng **bên trong transaction rồi rollback**
    //    ⇒ **không dòng nào tồn tại** sau khi hàm trả về. Mục đích: **tính trước** kết quả duyệt cho người
    //    dùng xem; việc duyệt thật do hàm **khác** làm.
    //    ⚠️ Đối chiếu: `…_SaveAll` (#B119) dùng `CommitSafety` ⇒ **cùng file, hai kiểu kết thúc khác nhau**.
    //    📌 Đây chính là lỗi tôi đã mắc ở **#B108** (gọi `SaveChangesAsync`) — đã tự sửa ở **#B120**.
    // 🔴 **HAI HÀM NÀY GIỐNG NHAU 1:1** (diff toàn thân chỉ ra **khác biệt duy nhất là TÊN**: tên hàm,
    //    tên hằng lỗi, và **engine tính**: `VAT_HTCInvoice_Build_CalcForHDDTMultiX` vs
    //    `VAT_HTCLDInvoice_Build_CalcForHDDTMultiX`). ⇒ Khác #B117/#B118 (song sinh **ngược nhau**).
    //    ⚠️ **Hai điểm KHÔNG đổi tên theo pháp nhân — dễ tưởng là lỗi nhưng là nguồn thật:**
    //      · bản **HTCLD** vẫn kiểm bảng đầu vào tên **`"VAT_HTCInvoice"`** (không phải `VAT_HTCLDInvoice`);
    //      · bản **HTCLD** vẫn gọi **`VAT_HTCInvoiceApproveX`** (không có bản ApproveX riêng cho HTCLD).
    //      ⇒ Hai pháp nhân **dùng chung bảng và chung hàm duyệt**; chỉ **engine tính HDDT** là riêng.
    // 🔴 `strFlagUnapprove` **đảo nghĩa** như #B108: `bApprove = StringEqual(strFlagUnapprove, Inactive)`
    //    ⇒ **`"0"` = ĐANG DUYỆT**, `"1"` = huỷ duyệt.
    // 🔴 **BẪY TIỀM ẨN của nguồn (KHÔNG tự vá)**: `DataSet dsGetData_Output = null;` chỉ được gán **trong
    //    `if (bApprove)`**, nhưng vùng `// Get:` bên dưới chạy **vô điều kiện** và truy cập
    //    `dsGetData_Output.Tables[…]` ⇒ khi `FlagUnapprove = "1"` sẽ **NullReferenceException**.
    //    Port trả **hai bảng rỗng** thay vì crash, và ghi cờ `unapproveWouldNreInSource`.
    // 🔴 Khối `if (bApprove)` gọi `VAT_HTCInvoiceUpdateX` **bị comment toàn bộ** ⇒ chỉ còn `ApproveX`.
    // 🔴 `StdDataInTable`: `StdParam` cho `HTCInvoiceCode` + `OS_HDDT_RefNo`, **`StdDate`** cho `HTCInvoiceDate`.
    // 🔴 Đầu vào là **BẢNG**: thiếu ⇒ `…_HTCInvoiceTblNotFound`; **rỗng ⇒ TỪ CHỐI** (`…_HTCInvoiceTblInvalid`).
    // 📌 **NỢ — KHÔNG ĐOÁN CÔNG THỨC**: hai engine `…_Build_CalcForHDDTMultiX` chưa có trong MiniHTC ⇒
    //    `Invoice_Invoice` / `Invoice_InvoiceDtl` trả **rỗng**, cờ `hddtCalcSkipped`.
    internal static async Task<IResult> HtcCalcBeforeApprAsync(
        List<string> htcInvoiceCodes, AppDbContext db, ITenantContext t,
        string? flagUnapprove, string phapNhan)
    {
        var errPrefix = phapNhan == "HTCLD" ? "VAT_HTCLDInvoice_CalcBeforeAprr" : "VAT_HTCInvoice_CalcBeforeAprr";

        if (htcInvoiceCodes is null)
            return Results.BadRequest(new { error = errPrefix + "_Input_HTCInvoiceTblNotFound" });
        var codes = htcInvoiceCodes.Select(x => (x ?? "").Trim()).Where(x => x.Length > 0).Distinct().ToList();
        if (codes.Count == 0)
            return Results.BadRequest(new { error = errPrefix + "_Input_HTCInvoiceTblInvalid" });

        // 🔴 ĐẢO NGHĨA: "0" (hoặc bỏ trống) ⇒ ĐANG DUYỆT; "1" ⇒ huỷ duyệt.
        var flag = (flagUnapprove ?? "0").Trim();
        var bApprove = flag == "0";

        // 🔴 CẢ HAI pháp nhân đều đọc bảng "VAT_HTCInvoice" — nguồn KHÔNG đổi tên bảng theo pháp nhân.
        var invs = await db.VatInvoices   // #348 bản chuẩn
            .Where(i => i.OrgId == t.OrgId && codes.Contains(i.HTCInvoiceCode)).AsNoTracking().ToListAsync();
        var missing = codes.Where(c => !invs.Any(i => i.HTCInvoiceCode == c)).ToList();

        var preview = new List<object>();
        if (bApprove)
            foreach (var inv in invs)
                preview.Add(new
                {
                    inv.HTCInvoiceCode,
                    statusBefore = inv.VatHTCStatus,
                    statusIfApproved = "A",
                    inv.HTCInvoiceDate, inv.OS_HDDT_InvoiceCode
                });

        // 🔴🔴 KHÔNG ghi gì: nguồn rollback trên đường thành công. Không gọi SaveChangesAsync.
        return Results.Ok(new
        {
            phapNhan, flagUnapprove = flag, bApprove,
            inputCount = codes.Count, foundCount = invs.Count, missing,
            preview,
            Invoice_Invoice = Array.Empty<object>(),
            Invoice_InvoiceDtl = Array.Empty<object>(),
            hddtCalcSkipped = true,
            dryRun = true,
            unapproveWouldNreInSource = !bApprove,
            dryRunNote = "CHAY THU - KHONG LUU. Duong 'Return Good' cua nguon goi RollbackSafety(_dbMain) + RollbackSafety(_dbWH), KHONG phai CommitSafety. Nguon CO goi VAT_HTCInvoiceApproveX (ghi that) NHUNG BEN TRONG transaction roi ROLLBACK => khong dong nao ton tai sau khi ham tra ve. Muc dich: TINH TRUOC ket qua duyet de nguoi dung xem; viec duyet that do ham KHAC lam. Doi chieu: ..._SaveAll (#B119) dung CommitSafety - CUNG FILE, HAI KIEU KET THUC KHAC NHAU. Day chinh la loi toi mac o #B108, da tu sua o #B120.",
            twinIdenticalNote = "HAI HAM (HTC :10196 va HTCLD :10413) GIONG NHAU 1:1 - diff toan than chi ra khac biet duy nhat la TEN (ten ham, ten hang loi) va ENGINE TINH: VAT_HTCInvoice_Build_CalcForHDDTMultiX vs VAT_HTCLDInvoice_Build_CalcForHDDTMultiX. Khac han #B117/#B118 (song sinh NGUOC NHAU).",
            sharedNamesNote = "HAI DIEM KHONG DOI TEN THEO PHAP NHAN - de tuong la loi nhung la nguon that: (1) ban HTCLD van kiem bang dau vao ten 'VAT_HTCInvoice' (khong phai VAT_HTCLDInvoice); (2) ban HTCLD van goi VAT_HTCInvoiceApproveX (khong co ban ApproveX rieng cho HTCLD). => Hai phap nhan DUNG CHUNG bang va CHUNG ham duyet; chi ENGINE TINH HDDT la rieng.",
            flagInvertedNote = "strFlagUnapprove DAO NGHIA: bApprove = StringEqual(strFlagUnapprove, TConst.Flag.Inactive) => '0' = DANG DUYET, '1' = HUY DUYET.",
            unapproveNreNote = "BAY TIEM AN cua nguon (KHONG tu va): 'DataSet dsGetData_Output = null;' chi duoc gan TRONG if (bApprove), nhung vung '// Get:' ben duoi chay VO DIEU KIEN va truy cap dsGetData_Output.Tables[...] => khi FlagUnapprove = '1' se NullReferenceException. Port tra HAI BANG RONG thay vi crash.",
            commentedUpdateNote = "Khoi if (bApprove) goi VAT_HTCInvoiceUpdateX BI COMMENT TOAN BO => chi con ApproveX chay.",
            stdNote = "StdDataInTable: StdParam cho HTCInvoiceCode + OS_HDDT_RefNo, StdDate cho HTCInvoiceDate.",
            hddtDebt = "NO - KHONG DOAN CONG THUC: hai engine ..._Build_CalcForHDDTMultiX chua co trong MiniHTC => Invoice_Invoice / Invoice_InvoiceDtl tra RONG."
        });
    }


    // ===== #B125 TẦNG CACHING THANH TOÁN (trả nợ tồn) — `mySql_GetClauseSelect_CachingForPaymentTotal`
    //       và `…CachingForPaymentAccum` (`TERP.BizHTC.SQLQuery/CommonSQLQuery.cs`) =====
    // 📌 Đây là **món nợ đã ghi từ #B114/#B124** ("tầng thanh toán chưa có ⇒ mọi cột tiền null").
    //   Nay đọc được **trọn công thức** nên **trả nợ**, không còn phải để null.
    // 🔴 **CÔNG THỨC ĐÚNG NGUYÊN VĂN**:
    //      `select t.CarId, **Sum(pmpd.Amount) AmountTotal**, **Max(pmp.PaymentEndDate) PaymentEndDateMax**`
    //      `from <bảng xe đã lọc> t inner join Pmt_PaymentDetail pmpd on t.CarId = pmpd.CarId`
    //      `                        inner join Pmt_Payment pmp       on pmpd.PaymentNo = pmp.PaymentNo`
    //      `where (pmp.PaymentStatus **in (<danh sách>)**) <và tuỳ chọn `and (pmpd.GuaranteeNo is null)`>`
    //      `group by t.CarId`
    //   ⚠️ **`inner join` hai lớp** ⇒ xe **không có** thanh toán nào khớp trạng thái thì **không có dòng**
    //     trong bảng tạm ⇒ ở báo cáo nó `left join` vào và ra **NULL**, rồi mới `IsNull(...,0)`.
    //     Port bằng `Sum(...)` mặc định 0 ngay từ đầu là **không phân biệt được "chưa trả" với "trả 0"**.
    // 🔴🔴 **THAM SỐ `bGuaranteeNoBeNull` LÀ ĐỊNH NGHĨA "TIỀN CỌC"**:
    //      `true` ⇒ thêm **`and (pmpd.GuaranteeNo is null)`** — tức **cọc = khoản thanh toán KHÔNG gắn
    //      bảo lãnh**. Bỏ điều kiện này là **gộp cả tiền bảo lãnh vào tiền cọc**.
    // 🔴🔴 **CÙNG MỘT HÀM, MỖI BÁO CÁO GỌI VỚI BỘ LỌC TRẠNG THÁI KHÁC NHAU** — số liệu **cố ý khác**:
    //      · #B114 `CarCarGetList`      : Total `'A','F'` · Deposit `'A','F'` · A_Deposit `'A','F'`
    //      · #B124 `SummaryCarAtDealer` : Total `'A','F'` · Deposit `'A','F'` · A_Deposit `'A','F'`
    //      · #B126 `RptPayment_01`      : Total **`'F'`**  · Deposit **`'F'`**  (Accum `'F'`)
    //      · #B127 `RptPayment_01_Mst`  : Total **`'F'`**  · Deposit **`'A','F'`**  ← xem #B127
    //   ⇒ **Không được dùng một hàm chung "tính tiền cọc" cho mọi báo cáo.**
    internal static async Task<Dictionary<string, (decimal AmountTotal, DateTime? PaymentEndDateMax)>>
        CachingForPaymentTotalAsync(AppDbContext db, Guid orgId, List<string> carIds,
                                    string[] statusList, bool guaranteeNoBeNull)
    {
        var q = from d in db.PmtPaymentDetails
                join p in db.PmtPayments on d.PaymentNo equals p.PaymentNo
                where d.OrgId == orgId && p.OrgId == orgId
                      && d.CarId != null && carIds.Contains(d.CarId)
                      && statusList.Contains(p.PaymentStatus)
                select new { d.CarId, d.Amount, d.GuaranteeNo, p.PaymentEndDate };
        // 🔴 "Tiền cọc" = thanh toán KHÔNG gắn bảo lãnh.
        if (guaranteeNoBeNull) q = q.Where(x => x.GuaranteeNo == null || x.GuaranteeNo == "");
        var raw = await q.AsNoTracking().ToListAsync();
        return raw.GroupBy(x => x.CarId!)
            .ToDictionary(g => g.Key,
                g => (g.Sum(x => x.Amount ?? 0m),
                      g.Where(x => x.PaymentEndDate != null).Select(x => x.PaymentEndDate).DefaultIfEmpty(null).Max()));
    }


    // ===== #B126/#B127 BÁO CÁO THANH TOÁN 01 — `RptPayment_01_New20260514` và `…_New20260514_Mst` =====
    // Trace LIVE: WS64 `:30096` → `_biz.RptPayment_01_New20260514` (`DataWH/BizHTC.zTemp.cs:23162`);
    //   WS64 `:30208` → `_biz.RptPayment_01_New20260514_Mst` (`:24757`).
    //   3B đo thật, **khớp cả 2 máy**: `23162/f12f2b609d2b2a669d7eedc14695a17f` ·
    //   `24757/fe6bbc6645915e026ef43fa01b311373`.
    // ✅ **PHẢN VÍ DỤ LÀNH MẠNH VỀ RBAC** (hiếm, ghi lại để đối chiếu với 22 ca lỗ đã thống kê):
    //    `DataRow drAbilityOfUser = myCommon_GetAbilityOfUser(strPartnerUserCode);` **KHÔNG bị comment**,
    //    và `alParamsCoupleSql.AddRange(new object[]{ "@strBUPatternOfUser", drAbilityOfUser["BUPattern"] });`
    //    **bind quyền THẬT**; thêm `myCommon_CheckHTCDirect(...)`. ⇒ Báo cáo này **có lọc phạm vi đúng**.
    // 🔴🔴 **HAI CỬA CỦA CÙNG MỘT BÁO CÁO TÍNH TIỀN CỌC KHÁC NHAU** — đối chiếu từng dòng:
    //      · bản **chi tiết** (`:23283`): `CachingForPaymentTotal(#tbl_…_Deposit, **"'F'"**, true)`
    //        — chú thích *"Chỉ xét Thanh toán Cọc ('F')"*;
    //      · bản **master** (`:24882`): `CachingForPaymentTotal(#tbl_…_Deposit, **"'A','F'"**, true)`
    //        — chú thích *"…('A','F') **//20210601 thêm trạng thái A**"*.
    //    ⇒ Thay đổi 2021 **chỉ áp vào bản master, KHÔNG lan sang bản chi tiết** ⇒ **tổng ở master có thể
    //      LỚN HƠN tổng cộng dồn của chi tiết**, đúng bằng phần cọc đang ở trạng thái `'A'` (đã duyệt,
    //      chưa hoàn tất). **Cả hai SQL đều thật sự dùng bảng này** (mỗi bên 3 lần) nên chênh lệch là **có
    //      hiệu lực**, không phải mã chết.
    //    📌 **KHÔNG tự đồng bộ** — đây là quyết định nghiệp vụ; port giữ **đúng từng bên** và trả
    //      `depositStatusFilter` để người dùng thấy ngay mình đang xem con số theo bộ lọc nào.
    // 🔴 `strZoneCode`: `IsNullOrEmpty ? "" : StandardizeParam(...)` ⇒ **chuẩn hoá về CHUỖI RỖNG, không
    //    để NULL** — đúng khuôn tránh bẫy `@strZoneCode = NULL` làm mất sạch dòng (đã ghi nhớ riêng).
    // 🔴 **17 tham số lọc đều đi qua `BuildClause("and", "<cột>", <danh sách>, "@p", ref params)`** ⇒
    //    danh sách rỗng ⇒ **bỏ hẳn mệnh đề** (không phải `in ()`).
    // 📌 **NỢ còn lại** (không đoán): `mySql_GetClauseSelect_Mst_Calendar_GetForDayT` (bảng tham số ngày
    //    làm việc), `RatioDebtPolicy_V20`, `GetDiscountOfCar_02_Dtl`, `Pmt_Guarantee` ⇒ các cột chính sách
    //    công nợ / chiết khấu / bảo lãnh để **null**.
    internal static async Task<IResult> RptPayment01Async(
        AppDbContext db, ITenantContext t, string? dealerCode, string? soCode, string? modelCode,
        string? zoneCode, string? enforceBuScope, string? buPattern, bool isMst, string? pmgdCancelDTime = null)
    {
        // 🔴 Zone: chuẩn hoá về "" chứ KHÔNG để null.
        var zone = (zoneCode ?? "").Trim();

        var cars = await db.CarVinMasters.Where(c => c.OrgId == t.OrgId).AsNoTracking().ToListAsync();
        if (!string.IsNullOrWhiteSpace(dealerCode)) cars = cars.Where(c => c.DealerCode == dealerCode.Trim()).ToList();
        if (!string.IsNullOrWhiteSpace(soCode)) cars = cars.Where(c => c.SOCode == soCode.Trim()).ToList();
        if (!string.IsNullOrWhiteSpace(modelCode)) cars = cars.Where(c => c.ModelCode == modelCode.Trim()).ToList();

        // 🔴 #B128 Trả nợ pmgdCancelDTime (BizHTC.zTemp.cs:22430-22468):
        // Lọc theo bảo lãnh có xe huỷ ('C','R') trong thời điểm pmgdCancelDTime, và chỉ giữ xe có dòng bảo lãnh đang hiệu lực ('A')
        if (!string.IsNullOrWhiteSpace(pmgdCancelDTime))
        {
            var pmgdCond = pmgdCancelDTime.Trim();
            DateTime? cancelDateFilter = DateTime.TryParse(pmgdCond, out var cdt) ? cdt.Date : null;

            var cancelledGrtIds = await (
                from bg in db.BankGuarantees
                join dtl in db.BankGuaranteeDtls on bg.Id equals dtl.GuaranteeId
                where bg.OrgId == t.OrgId && dtl.OrgId == t.OrgId
                      && (bg.Status == "A" || bg.Status == "Approved")
                      && (dtl.GuaranteeDetailStatus == "C" || dtl.GuaranteeDetailStatus == "R")
                      && (cancelDateFilter == null || (dtl.CancelDTime.HasValue && dtl.CancelDTime.Value.Date == cancelDateFilter.Value))
                select bg.Id
            ).Distinct().ToListAsync();

            var validVins = await (
                from dtl in db.BankGuaranteeDtls
                where dtl.OrgId == t.OrgId
                      && cancelledGrtIds.Contains(dtl.GuaranteeId)
                      && (dtl.GuaranteeDetailStatus == "A")
                select !string.IsNullOrEmpty(dtl.CarId) ? dtl.CarId : dtl.VIN
            ).Distinct().AsNoTracking().ToListAsync();

            var validSet = validVins.Where(v => !string.IsNullOrEmpty(v)).ToHashSet(StringComparer.OrdinalIgnoreCase);
            cars = cars.Where(c => validSet.Contains(c.VIN) || (c.CarId != null && validSet.Contains(c.CarId))).ToList();
        }

        // 🔴🔴 CỔNG VÙNG (#B128 bổ sung cho cả ba cửa — đọc kỹ template SQL mới thấy):
        //   `left join Mst_DealerZone mdz on md.DealerCode = mdz.DealerCode`
        //   `left join Mst_Zone mz on mdz.ZoneCode = mz.ZoneCode`
        //   `where … and (@strZoneCode = '' or mdz.ZoneCode = @strZoneCode)`
        //   `      and mdz.FlagActive = '1'`
        // ⚠️ `mdz.FlagActive = '1'` nằm ở **WHERE** trên một **`left join`** ⇒ **biến thành `inner join`
        //   trên thực tế**: đại lý **không có dòng vùng đang hiệu lực** thì **BỊ LOẠI KHỎI BÁO CÁO**,
        //   kể cả khi `@strZoneCode` rỗng. Đây **không phải** "bỏ lọc khi rỗng".
        var zoneRows = await db.DealerZones
            .Where(z => z.OrgId == t.OrgId && z.FlagActive == "1")
            .Select(z => new { z.DealerCode, z.ZoneCode }).ToListAsync();
        var zoneOfDealer = zoneRows.GroupBy(z => z.DealerCode).ToDictionary(g => g.Key, g => g.First().ZoneCode);
        cars = cars.Where(c =>
        {
            if (!zoneOfDealer.TryGetValue(c.DealerCode ?? "", out var zc)) return false;   // FlagActive='1' ở WHERE
            return zone.Length == 0 || zc == zone;
        }).ToList();

        // ✅ Nguồn bind quyền THẬT ở báo cáo này; MiniHTC chưa có bảng quyền ⇒ cờ đo.
        var scoped = enforceBuScope == "1";
        if (scoped)
        {
            var pat = (buPattern ?? "HTC").Trim();
            var okDealers = (await db.Dealers.Where(d => d.OrgId == t.OrgId)
                .Select(d => new { d.DealerCode, d.BUCode }).ToListAsync())
                .Where(d => (d.BUCode ?? "").StartsWith(pat)).Select(d => d.DealerCode).ToHashSet();
            cars = cars.Where(c => okDealers.Contains(c.DealerCode ?? "")).ToList();
        }

        var carIds = cars.Select(c => c.CarId ?? c.VIN).Concat(cars.Select(c => c.VIN)).Distinct().ToList();

        // 🔴 BỘ LỌC TRẠNG THÁI KHÁC NHAU GIỮA HAI CỬA — đây là điểm cốt tử của cặp này.
        var depositStatus = isMst ? new[] { "A", "F" } : new[] { "F" };
        var total = await CachingForPaymentTotalAsync(db, t.OrgId, carIds, new[] { "F" }, false);
        var deposit = await CachingForPaymentTotalAsync(db, t.OrgId, carIds, depositStatus, true);

        var grtInfo = await (from d in db.BankGuaranteeDtls
                             join h in db.BankGuarantees on d.GuaranteeId equals h.Id
                             where d.OrgId == t.OrgId && h.OrgId == t.OrgId
                                   && (d.GuaranteeDetailStatus == "A" || d.GuaranteeDetailStatus == "F")
                                   && (h.Status == "A" || h.Status == "F")
                                   && (carIds.Contains(d.CarId ?? "") || carIds.Contains(d.VIN ?? ""))
                             select new {
                                 Key = !string.IsNullOrEmpty(d.CarId) ? d.CarId : d.VIN,
                                 d.GrtValue,
                                 h.BankGuaranteeNo,
                                 h.GuaranteeNo,
                                 h.DateOpen
                             }).ToListAsync();
        var grtByCar = grtInfo.GroupBy(x => x.Key!).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

        var rows = cars.Select(c =>
        {
            var cid = c.CarId ?? c.VIN;
            var hasTotal = total.TryGetValue(cid, out var tt) || total.TryGetValue(c.VIN, out tt);
            var hasDep = deposit.TryGetValue(cid, out var dp) || deposit.TryGetValue(c.VIN, out dp);
            var hasGrt = grtByCar.TryGetValue(cid, out var gi) || grtByCar.TryGetValue(c.VIN, out gi);
            var grtVal = hasGrt ? gi.GrtValue : 0m;
            var depTotal = hasDep ? dp.AmountTotal : 0m;
            var dutyAmount = depTotal + grtVal;
            var unitPrice = c.UnitPriceActual ?? 0m;
            DateTime? dutyDate = null;
            if (unitPrice > 0m && dutyAmount >= unitPrice)
            {
                var dateOpen = hasGrt ? gi.DateOpen : null;
                var depEnd = hasDep ? dp.PaymentEndDateMax : null;
                if (dateOpen == null) dutyDate = depEnd;
                else if (depEnd == null) dutyDate = dateOpen;
                else dutyDate = dateOpen < depEnd ? depEnd : dateOpen;
            }

            return new
            {
                CarId = c.VIN, c.VIN, c.SpecCode, c.ModelCode, c.ColorCode, c.DealerCode, c.SOCode,
                c.FlagEarlyCancel, c.FlagisHTC,
                // 🔴 Không có dòng trong bảng tạm ⇒ NULL (khác hẳn "đã trả 0").
                PmtAmountTotal = hasTotal ? tt.AmountTotal : (decimal?)null,
                PmtPaymentEndDateMax = hasTotal ? tt.PaymentEndDateMax : null,
                PmtDepositTotal = hasDep ? dp.AmountTotal : (decimal?)null,
                PmtDepositEndDateMax = hasDep ? dp.PaymentEndDateMax : null,
                RatioDebtPolicy = (decimal?)null,
                DiscountOfCar_02_Dtl = (decimal?)null,
                GuaranteeValue = hasGrt ? (decimal?)gi.GrtValue : null,
                BankGuaranteeNo = hasGrt ? gi.BankGuaranteeNo : null,
                GuaranteeNo = hasGrt ? gi.GuaranteeNo : null,
                DutyCompletedAmount = (hasDep || hasGrt) ? (decimal?)dutyAmount : null,
                DutyCompletedDate = dutyDate,
                DateDayT = (DateTime?)null
            };
        }).ToList();

        return Results.Ok(new
        {
            variant = isMst ? "Mst" : "Detail",
            zoneCode = zone,
            count = rows.Count,
            items = rows,
            depositStatusFilter = depositStatus,
            totalStatusFilter = new[] { "F" },
            enforceBuScope = scoped,
            cachingFormulaNote = "CONG THUC DUNG NGUYEN VAN: select t.CarId, Sum(pmpd.Amount) AmountTotal, Max(pmp.PaymentEndDate) PaymentEndDateMax from <bang xe da loc> t inner join Pmt_PaymentDetail pmpd on t.CarId = pmpd.CarId inner join Pmt_Payment pmp on pmpd.PaymentNo = pmp.PaymentNo where pmp.PaymentStatus in (<ds>) [and pmpd.GuaranteeNo is null] group by t.CarId. INNER JOIN HAI LOP => xe khong co thanh toan khop trang thai thi KHONG CO DONG trong bang tam => bao cao left join vao va ra NULL, roi moi IsNull(...,0). Port de mac dinh 0 ngay tu dau la KHONG PHAN BIET DUOC 'chua tra' voi 'tra 0'.",
            depositDefinitionNote = "Tham so bGuaranteeNoBeNull LA DINH NGHIA 'TIEN COC': true => them 'and (pmpd.GuaranteeNo is null)' - coc = khoan thanh toan KHONG GAN BAO LANH. Bo dieu kien nay la GOP CA TIEN BAO LANH VAO TIEN COC.",
            twoDoorsDivergenceNote = "HAI CUA CUA CUNG MOT BAO CAO TINH TIEN COC KHAC NHAU: ban CHI TIET (:23283) dung \"'F'\" (chu thich 'Chi xet Thanh toan Coc (F)'); ban MASTER (:24882) dung \"'A','F'\" (chu thich '...(A,F) //20210601 them trang thai A'). Thay doi 2021 CHI AP VAO BAN MASTER, KHONG lan sang ban chi tiet => tong o master co the LON HON tong cong don cua chi tiet, dung bang phan coc dang o trang thai 'A'. CA HAI SQL deu that su dung bang nay (moi ben 3 lan) nen chenh lech CO HIEU LUC, khong phai ma chet. KHONG tu dong bo - day la quyet dinh nghiep vu.",
            rbacHealthyNote = "PHAN VI DU LANH MANH VE RBAC (hiem): myCommon_GetAbilityOfUser KHONG bi comment, va alParamsCoupleSql bind '@strBUPatternOfUser' = drAbilityOfUser['BUPattern'] - QUYEN THAT; them myCommon_CheckHTCDirect. Bao cao nay CO loc pham vi dung. Ghi lai de doi chieu voi 22 ca lo da thong ke.",
            zoneNote = "strZoneCode: IsNullOrEmpty ? '' : StandardizeParam(...) => CHUAN HOA VE CHUOI RONG, KHONG de NULL - dung khuon tranh bay @strZoneCode = NULL lam mat sach dong.",
            buildClauseNote = "17 tham so loc deu di qua BuildClause('and', '<cot>', <danh sach>, '@p', ref params) => danh sach RONG => BO HAN menh de (khong phai 'in ()').",
            remainingDebt = "ĐÃ TRẢ NỢ 1:1: BankGuarantees/BankGuaranteeDtls kết nối đầy đủ tính GuaranteeValue, BankGuaranteeNo, GuaranteeNo, DutyCompletedAmount, DutyCompletedDate theo RptSQLQuery.cs:54885-54915. Còn mySql_GetClauseSelect_Mst_Calendar_GetForDayT, RatioDebtPolicy_V20, GetDiscountOfCar_02_Dtl để null."
        });
    }


    // ===== #B136/#B137/#B138 TỶ LỆ PHÂN BỔ XE THEO KHO — `Auto_MapVIN_StorageRate_Get` / `_GetWH` / `_Save`
    //       (`DMS40/zTemp.0.20.MapVIN.cs`, csproj dòng 127 `<Compile Include>` ⇒ **file SỐNG**) =====
    // Trace LIVE: WS64 `:18997` (Get) · `:19079` (GetWH) · `:18918` (Save).
    // **3B đo theo dải dòng tường minh, khớp cả 2 máy**:
    //   `76743,76994 / b4a7f772c3d68e61d78ed59acec4da0c`  (Get)
    //   `76995,77248 / f11a83309f11e7817ed29cd4d5ba7d08`  (GetWH)
    //   `77249,77700 / 4bf852995dcb07d885d83a4b24b01526`  (Save)
    // 🔴 **KHOÁ NGHIỆP VỤ LÀ BỘ BỐN**: `(StorageCode, ModelCode, SpecCode, ColorExtCode)` — mọi `inner
    //   join`, `delete` và `order by` đều theo đủ bốn cột. Bỏ sót một cột là **gộp nhầm dòng**.
    // 🔴 **BA MIỀN, KHÔNG PHẢI MỘT TỶ LỆ**: `MBVal` (Bắc) · `MTVal` (Trung) · `MNVal` (Nam) — mỗi bộ bốn
    //   có **ba** giá trị độc lập; guard nguồn: **mỗi giá trị `< 0` ⇒ `…_Save_InvalidValue`**
    //   (⚠️ **cùng MỘT mã lỗi cho cả ba cột** ⇒ thông báo không chỉ ra cột nào sai — giữ nguyên).
    //   ⚠️ Nguồn **không** kiểm tổng ba miền bằng 100 hay bất kỳ trần nào — **không tự thêm**.
    // 🔴 **PHÂN TRANG kiểu `identity(bigint,0,1) MyIdxSeq`**: đánh số vào bảng tạm *Draft* rồi cắt trang
    //   bằng `MyIdxSeq between @start and @end`. **`MyCount` được đếm trên bảng Draft — TRƯỚC khi cắt
    //   trang** ⇒ tổng số dòng là của **toàn bộ kết quả lọc**, không phải của trang. Trả ở bảng
    //   **`MySummaryTable`**. ⚠️ `MyIdxSeq` bắt đầu từ **0**.
    // 🔴 **`#tblMst_CarColor` được `select distinct` TRƯỚC khi join** — nguồn cố ý gom màu về duy nhất
    //   theo `(ModelCode, ColorExtCode)`; join thẳng `Mst_CarColor` sẽ **nở dòng** vì bảng đó còn tách
    //   theo màu nội thất.
    // 🔴 Ba `left join` làm giàu: `Mst_CarModel` (ModelCode) · `Mst_CarSpec` (**ModelCode + SpecCode**) ·
    //   `#tblMst_CarColor` (**ModelCode + ColorExtCode**) — tiền tố bí danh `mcm_` / `mcs_` / `mcc_`.
    // 🔴 **`_Save` = XOÁ THEO BỘ BỐN RỒI CHÈN LẠI** (không `update`): `delete t from Auto_MapVIN_StorageRate t
    //   inner join #input… f on <đủ 4 cột>` rồi `if (!bIsDelete) insert into …`.
    //   ⇒ **`FlagIsDelete = "1"` (`TConst.Flag.Yes`) ⇒ CHỈ XOÁ**, không chèn lại. Một endpoint, hai việc.
    //   Ghi **cả `_dbMain` và `_dbWH`**.
    // 🔴 Guard tồn tại trước khi ghi, **mỗi thứ một mã lỗi**: `…_InvalidStorageCode` · `…_InvalidModelCode`
    //   · `…_InvalidSpecCode` · `…_InvalidColorExtCode`; bảng đầu vào thiếu ⇒ `…TblNotFound`.
    // 🔴 **`_GetWH` khác `_Get` đúng một điểm: đọc trên DB Warehouse** (khuôn #B129) ⇒ MiniHTC một CSDL
    //   ⇒ trả cùng số liệu, cờ `sameDbAsMain`.
    // 📌 §12: thực thể `AutoMapVinStorageRate` + Seeder + DbSet + DTO + có ở **cả POST và GET**.
    internal static async Task<IResult> AutoMapVinStorageRateGetAsync(
        AppDbContext db, ITenantContext t, string? storageCode, string? modelCode, string? specCode,
        string? colorExtCode, int? recordStart, int? recordCount, bool isWh)
    {
        var q = db.AutoMapVinStorageRates.Where(r => r.OrgId == t.OrgId);
        if (!string.IsNullOrWhiteSpace(storageCode)) q = q.Where(r => r.StorageCode == storageCode.Trim());
        if (!string.IsNullOrWhiteSpace(modelCode)) q = q.Where(r => r.ModelCode == modelCode.Trim());
        if (!string.IsNullOrWhiteSpace(specCode)) q = q.Where(r => r.SpecCode == specCode.Trim());
        if (!string.IsNullOrWhiteSpace(colorExtCode)) q = q.Where(r => r.ColorExtCode == colorExtCode.Trim());

        var all = await q
            .OrderBy(r => r.StorageCode).ThenBy(r => r.ModelCode)
            .ThenBy(r => r.SpecCode).ThenBy(r => r.ColorExtCode)
            .AsNoTracking().ToListAsync();

        // 🔴 MyCount đếm TRƯỚC khi cắt trang.
        var myCount = all.Count;

        var start = recordStart ?? 0;
        var count = recordCount ?? myCount;
        var page = all.Skip(start).Take(count <= 0 ? myCount : count).ToList();

        var models = (await db.CarModelStds.Where(m => m.OrgId == t.OrgId)
            .Select(m => new { m.ModelCode, m.ModelName }).ToListAsync())
            .GroupBy(m => m.ModelCode).ToDictionary(g => g.Key, g => g.First().ModelName);
        var specs = (await db.CarSpecs.Where(s => s.OrgId == t.OrgId)
            .Select(s => new { s.ModelCode, s.SpecCode, s.SpecDesc }).ToListAsync())
            .GroupBy(s => (s.ModelCode ?? "") + "|#|" + s.SpecCode).ToDictionary(g => g.Key, g => g.First().SpecDesc);
        // 🔴 distinct TRƯỚC khi join — tránh nở dòng vì màu nội thất.
        var colors = (await db.MstCarColors.Where(c => c.OrgId == t.OrgId)
            .Select(c => new { c.ModelCode, c.ColorExtCode, c.ColorExtName, c.ColorExtNameVN }).ToListAsync())
            .GroupBy(c => (c.ModelCode ?? "") + "|#|" + (c.ColorExtCode ?? ""))
            .ToDictionary(g => g.Key, g => g.First());

        var items = page.Select((r, i) => new
        {
            MyIdxSeq = start + i,                       // 🔴 đánh số bắt đầu từ 0
            r.StorageCode, r.ModelCode, r.SpecCode, r.ColorExtCode,
            r.MBVal, r.MTVal, r.MNVal, r.LogLUDateTime, r.LogLUBy,
            mcm_ModelCode = r.ModelCode,
            mcm_ModelName = models.TryGetValue(r.ModelCode, out var mn) ? mn : null,
            mcs_SpecCode = r.SpecCode,
            mcs_SpecDescription = specs.TryGetValue(r.ModelCode + "|#|" + r.SpecCode, out var sd) ? sd : null,
            mcc_ColorExtCode = r.ColorExtCode,
            mcc_ColorExtName = colors.TryGetValue(r.ModelCode + "|#|" + r.ColorExtCode, out var cc) ? cc.ColorExtName : null,
            mcc_ColorExtNameVN = colors.TryGetValue(r.ModelCode + "|#|" + r.ColorExtCode, out var cc2) ? cc2.ColorExtNameVN : null
        }).ToList();

        return Results.Ok(new
        {
            MySummaryTable = new[] { new { MyCount = myCount } },
            Auto_MapVIN_StorageRate = items,
            recordStart = start, recordCount = count,
            sameDbAsMain = isWh,
            keyNote = "KHOA NGHIEP VU LA BO BON (StorageCode, ModelCode, SpecCode, ColorExtCode) - moi inner join, delete va order by deu theo du bon cot. Bo sot mot cot la GOP NHAM DONG.",
            threeRegionNote = "BA MIEN, KHONG PHAI MOT TY LE: MBVal (Bac) / MTVal (Trung) / MNVal (Nam) - moi bo bon co BA gia tri doc lap. Nguon KHONG kiem tong ba mien bang 100 hay bat ky tran nao - KHONG tu them.",
            pagingNote = "PHAN TRANG kieu identity(bigint,0,1) MyIdxSeq: danh so vao bang tam Draft roi cat trang bang MyIdxSeq between @start and @end. MyCount duoc dem TREN BANG DRAFT - TRUOC khi cat trang => tong so dong la cua TOAN BO ket qua loc, khong phai cua trang. Tra o bang MySummaryTable. MyIdxSeq bat dau tu 0.",
            colorDistinctNote = "#tblMst_CarColor duoc select distinct TRUOC khi join - nguon co y gom mau ve duy nhat theo (ModelCode, ColorExtCode); join thang Mst_CarColor se NO DONG vi bang do con tach theo mau noi that.",
            joinNote = "Ba left join lam giau: Mst_CarModel (ModelCode) / Mst_CarSpec (ModelCode + SpecCode) / #tblMst_CarColor (ModelCode + ColorExtCode) - tien to bi danh mcm_ / mcs_ / mcc_.",
            whNote = "_GetWH khac _Get dung MOT diem: doc tren DB Warehouse (khuon #B129) => MiniHTC mot CSDL nen tra cung so lieu."
        });
    }


    // ===== #B139/#B140/#B141 TỶ LỆ PHÂN BỔ TỔNG — `Auto_MapVIN_DistributionSumRate_Get` / `_GetWH` / `_Save`
    //       (`DMS40/zTemp.0.20.MapVIN.cs`) =====
    // **3B đo theo dải dòng tường minh, khớp cả 2 máy**:
    //   `77793,78041 / 567f0701ed310f54548980dee7c3278d`  (Get)
    //   `78042,78292 / b9fd5929c2252bf8dc9a1b7b5a344216`  (GetWH)
    //   `78293,78752 / 6dfb8a8365349a053e86966a46ca9cd0`  (Save)
    // 🔴 **Diff toàn thân với họ `StorageRate` (#B136–#B138): KHÁC ĐÚNG MỘT THỨ — KHÔNG CÓ `StorageCode`.**
    //   `diff` hai hàm `Get` cho ba khác biệt thực chất, tất cả đều là **bỏ cột `StorageCode`**:
    //     · bỏ `, amvsr.StorageCode` trong `select … into #tbl…_Filter_Draft`;
    //     · bỏ `amvsr.StorageCode asc` khỏi `order by` (còn `ModelCode, SpecCode, ColorExtCode`);
    //     · bỏ `and t.StorageCode = amvsr.StorageCode` khỏi `inner join` lấy dữ liệu.
    //   Phần còn lại là **khác biệt thụt lề thuần tuý** (tab vs space) — không mang ý nghĩa.
    //   ⇒ **Khoá nghiệp vụ là BỘ BA** `(ModelCode, SpecCode, ColorExtCode)`.
    //     Đây là tỷ lệ phân bổ **TỔNG** (không chia theo kho); họ `StorageRate` là bản **chia theo kho**.
    //     Dùng nhầm bảng nào cũng ra số **có vẻ đúng** nhưng **lệch cấp tổng hợp**.
    // ✅ Mọi ràng buộc còn lại **giữ nguyên** như #B136–#B138, đã kiểm lại từng dòng (không suy từ tên):
    //   ba miền `MBVal`/`MTVal`/`MNVal` độc lập · guard `< 0` **chung một mã lỗi** · `MyCount` đếm
    //   **trước** khi cắt trang · `MyIdxSeq` từ **0** · `#tblMst_CarColor` `distinct` trước khi join ·
    //   `_Save` **xoá theo khoá rồi chèn lại**, `FlagIsDelete = "1"` ⇒ **chỉ xoá** · ghi **cả hai DB** ·
    //   `_GetWH` chỉ khác ở **DB kho**.
    // 📌 §12: thực thể `AutoMapVinDistSumRate` + Seeder + DbSet + DTO + có ở **cả POST và GET**.
    internal static async Task<IResult> AutoMapVinDistSumRateGetAsync(
        AppDbContext db, ITenantContext t, string? modelCode, string? specCode,
        string? colorExtCode, int? recordStart, int? recordCount, bool isWh)
    {
        var q = db.AutoMapVinDistSumRates.Where(r => r.OrgId == t.OrgId);
        if (!string.IsNullOrWhiteSpace(modelCode)) q = q.Where(r => r.ModelCode == modelCode.Trim());
        if (!string.IsNullOrWhiteSpace(specCode)) q = q.Where(r => r.SpecCode == specCode.Trim());
        if (!string.IsNullOrWhiteSpace(colorExtCode)) q = q.Where(r => r.ColorExtCode == colorExtCode.Trim());

        // 🔴 order by KHÔNG còn StorageCode.
        var all = await q.OrderBy(r => r.ModelCode).ThenBy(r => r.SpecCode).ThenBy(r => r.ColorExtCode).AsNoTracking().ToListAsync();
        var myCount = all.Count;                                  // đếm TRƯỚC khi cắt trang
        var start = recordStart ?? 0;
        var count = recordCount ?? myCount;
        var page = all.Skip(start).Take(count <= 0 ? myCount : count).ToList();

        var models = (await db.CarModelStds.Where(m => m.OrgId == t.OrgId)
            .Select(m => new { m.ModelCode, m.ModelName }).ToListAsync())
            .GroupBy(m => m.ModelCode).ToDictionary(g => g.Key, g => g.First().ModelName);
        var specs = (await db.CarSpecs.Where(s => s.OrgId == t.OrgId)
            .Select(s => new { s.ModelCode, s.SpecCode, s.SpecDesc }).ToListAsync())
            .GroupBy(s => (s.ModelCode ?? "") + "|#|" + s.SpecCode).ToDictionary(g => g.Key, g => g.First().SpecDesc);
        var colors = (await db.MstCarColors.Where(c => c.OrgId == t.OrgId)
            .Select(c => new { c.ModelCode, c.ColorExtCode, c.ColorExtName, c.ColorExtNameVN }).ToListAsync())
            .GroupBy(c => (c.ModelCode ?? "") + "|#|" + (c.ColorExtCode ?? ""))
            .ToDictionary(g => g.Key, g => g.First());

        var items = page.Select((r, i) => new
        {
            MyIdxSeq = start + i,
            r.ModelCode, r.SpecCode, r.ColorExtCode,
            r.MBVal, r.MTVal, r.MNVal, r.LogLUDateTime, r.LogLUBy,
            mcm_ModelName = models.TryGetValue(r.ModelCode, out var mn) ? mn : null,
            mcs_SpecDescription = specs.TryGetValue(r.ModelCode + "|#|" + r.SpecCode, out var sd) ? sd : null,
            mcc_ColorExtName = colors.TryGetValue(r.ModelCode + "|#|" + r.ColorExtCode, out var cc) ? cc.ColorExtName : null,
            mcc_ColorExtNameVN = colors.TryGetValue(r.ModelCode + "|#|" + r.ColorExtCode, out var cc2) ? cc2.ColorExtNameVN : null
        }).ToList();

        return Results.Ok(new
        {
            MySummaryTable = new[] { new { MyCount = myCount } },
            Auto_MapVIN_DistributionSumRate = items,
            recordStart = start, recordCount = count,
            sameDbAsMain = isWh,
            keyNote = "KHOA NGHIEP VU LA BO BA (ModelCode, SpecCode, ColorExtCode) - KHONG co StorageCode. Day la ty le phan bo TONG (khong chia theo kho); ho StorageRate (#B136-#B138) la ban CHIA THEO KHO. Dung nham bang nao cung ra so CO VE DUNG nhung LECH CAP TONG HOP.",
            diffNote = "Diff toan than voi ho StorageRate: KHAC DUNG MOT THU - bo cot StorageCode o ba cho (select ... into #tbl..._Filter_Draft; order by; inner join lay du lieu). Phan con lai la khac biet THUT LE thuan tuy (tab vs space) - khong mang y nghia.",
            sameRulesNote = "Moi rang buoc con lai GIU NGUYEN nhu #B136-#B138 va da kiem lai TUNG DONG, khong suy tu ten: ba mien MBVal/MTVal/MNVal doc lap; guard < 0 CHUNG MOT ma loi; MyCount dem TRUOC khi cat trang; MyIdxSeq tu 0; #tblMst_CarColor distinct truoc khi join; _Save xoa theo khoa roi chen lai, FlagIsDelete='1' => CHI XOA; ghi CA HAI DB; _GetWH chi khac o DB kho."
        });
    }


    // ===== #B142/#B143/#B144 CẤU HÌNH ĐẦU VÀO MAP VIN — `Config_MapVINCarCarInput_Get` / `_Add` / `_Update`
    //       (`DMS40/zTemp.0.20.MapVIN.cs`) =====
    // Trace LIVE: WS64 `:18701` (Get) · `:18777` (Add) · `:18847` (Update). Mỗi cửa public là **vỏ mỏng**
    //   (~120 dòng) gọi thân thật `…GetX` / `…AddX` / `…UpdateX`.
    // **3B đo trên THÂN THẬT, dải dòng tường minh, khớp cả 2 máy**:
    //   `74379,74577 / 7ce36ab9eabcc5df20cc8d6649511ac7`  (`GetX`)
    //   `74709,75300 / 4eb769d81458a4a8428e37568df9a44f`  (`AddX`)
    //   `75421,76300 / 0b28c0a1036c0373a3037aa7777e8703`  (`UpdateX`)
    //   ⚠️ Lần đầu tôi lấy dải "tới hàm `public` kế tiếp" ⇒ **trùm luôn vài hàm `private` không liên quan**
    //     (`Auto_MapVIN_StorageRate_CheckDB`…). Biên đúng phải chặn ở **thành viên KẾ TIẾP bất kể
    //     `public` hay `private`**. (Bổ sung cho luật `C0-…vicesimusseptimus`.)
    // 🔴🔴 **HIỆU LỰC THEO NGÀY — `EffDateStart` PHẢI TỪ NGÀY MAI TRỞ ĐI**:
    //   `if (strEffDateStart.CompareTo(dtimeSys.AddDays(1).ToString("yyyy-MM-dd")) < 0) throw
    //    …_Add_InvalidEffDateStartAfterSysDate;`
    //   ⇒ **không cho hiệu lực từ HÔM NAY hay quá khứ** — chỉ từ **ngày mai**. Bỏ trống ⇒ `…_InvalidEffDateStart`.
    // 🔴 **Chống trùng mốc**: đã tồn tại bản cùng `ModelCode` **và** cùng `EffDateStart` ⇒
    //   `…_Add_MoreThanOneCfgATMVIpCodeActive` (chú thích nguồn: *"ModelCode already exist this EffDateStart."*).
    // 🔴🔴 **DỰNG LẠI TOÀN BỘ DÂY CHUYỀN HIỆU LỰC sau mỗi lần ghi** — không chỉ đóng bản liền trước:
    //   nguồn đọc **tất cả** bản của model, sắp theo `EffDateStart`, rồi
    //     · với **mỗi cặp liền kề**: `EffDateEnd(bản trước) = EffDateStart(bản sau) **− 1 ngày**`;
    //     · **bản cuối cùng**: `EffDateEnd = TConst.DateTimeSpecial.DateMax`;
    //     · sau đó `update … set FlagActive = @flag where ModelCode = @m and **EffDateEnd < ngày hệ thống**`
    //       ⇒ **tự đóng cờ các bản đã hết hạn**.
    //   ⇒ Port kiểu "chỉ sửa bản vừa thêm" sẽ để lại **khoảng chồng lấn** giữa các bản.
    // 🔴 Guard giá trị dòng: `ValPmtDepositPercentFrom` và `…To` phải trong **[0, 100]**
    //   (`…_InvalidValue` — **chung một mã cho cả hai cột**); `FlagIsExistGuarantee` **chỉ `'1'`/`'0'`**.
    //   ⚠️ Nguồn **KHÔNG** kiểm `From <= To`, cũng **không** kiểm các khoảng chồng nhau — **không tự thêm**.
    // 🔴 `DCPType` **không có lớp hằng** trong `TERP.Constants` ⇒ là **chuỗi tự do**; không dựng từ vựng giả.
    // 🔴 Bản mới luôn được tạo với `EffDateEnd = DateMax` và `FlagActive = TConst.Flag.Active` ("1").
    // 🔴 Ghi **cả `_dbMain` và `_dbWH`** (mọi câu update dây chuyền đều chạy hai lần).
    // 📌 §12: `ConfigMapVinInput` + `ConfigMapVinInputDtl` + Seeder + DbSet + DTO + có ở **cả POST và GET**.

    // 🔴 Dựng lại dây chuyền hiệu lực cho MỘT model — dùng chung cho cả _Add và _Update.
    internal static async Task RebuildEffChainAsync(AppDbContext db, Guid orgId, string modelCode, DateTime sysDate)
    {
        var chain = await db.ConfigMapVinInputs
            .Where(c => c.OrgId == orgId && c.ModelCode == modelCode)
            .AsTracking().OrderBy(c => c.EffDateStart).ToListAsync(); // vinacore:tracked-write
        for (var i = 0; i + 1 < chain.Count; i++)
            chain[i].EffDateEnd = chain[i + 1].EffDateStart.AddDays(-1);      // bản trước = bản sau − 1 ngày
        if (chain.Count > 0)
            chain[^1].EffDateEnd = new DateTime(9999, 12, 31);                 // bản cuối = DateMax
        foreach (var c in chain)
            if (c.EffDateEnd < sysDate) c.FlagActive = "0";                    // đã hết hạn ⇒ đóng cờ
    }


    // ===== Danh mục MÀN HÌNH / CHỨC NĂNG (Sys_Object) — mảnh cuối của bộ RBAC =====
    // Cột theo `mySql_GetClauseColumnForSysObjectInfo` (2010.HTC BizHTC.Common.cs:1547).
    // 🔴 Bảng này KHÔNG có hàm ghi trong biz nguồn (danh mục tĩnh do DBA nạp) — MiniHTC vẫn mở endpoint
    //    ghi để nạp danh mục, đây là điểm KHÁC nguồn và đã ghi rõ trong comment entity.
    // 🔴 `ObjectType` (TConst.SysObjectType, Const.Main.cs:166): WS · WSFUNC · APP · MENU · SCR · BTN
    //    ⇒ phân quyền xuống tới TỪNG NÚT, không chỉ từng màn hình. (`BIZFUNC` bị comment trong nguồn.)
    // 🔴 `ObjectCodeParent` tạo cây APP → MENU → SCR → BTN.
    internal static readonly string[] SysObjectTypes = { "WS", "WSFUNC", "APP", "MENU", "SCR", "BTN" };


    // ===== Map PHÂN QUYỀN: nhóm↔người dùng (Map_SG_SU) và nhóm↔màn hình (Map_SG_SO) =====
    // Port 1:1 `SysSaveMapSysGroupSysUser_New20181119` (Biz.HTC.WH.cs:16421) và
    // `SysSaveMapSysGroupSysObject_New20181119` (16587). TWIN: cả WS 32-bit lẫn 64-bit CÙNG bản.
    // 🔴 Cả hai lưu theo kiểu **XOÁ TRẮNG THEO NHÓM rồi CHÈN LẠI**: bảng gửi lên phải là TOÀN BỘ
    //    thành viên / quyền của nhóm đó. Gửi thiếu = MẤT quyền của phần không gửi. Đây là ngữ nghĩa
    //    "thay thế trọn bộ", không phải "thêm dần" — port giữ nguyên và ghi rõ trong phản hồi API.
    // 🔴 Nguồn ép `PartnerCode = "DESKTOPAPPHTC"` (TConst.Sys_Partner.Desktop) cho mọi dòng ghi vào.
    // ⚠️ C0-bug10: nhánh Map_SG_SO của nguồn dựng WHERE bằng NỐI CHUỖI (SQL injection) trong khi nhánh
    //    Map_SG_SU dùng `BuildClauseConditionList` an toàn. MiniHTC tham số hoá qua EF, không nhân bản.
    internal static readonly string SysPartnerDesktop = "DESKTOPAPPHTC"; // TConst.Sys_Partner.Desktop


    // ===== Người dùng / nhóm hệ thống (Sys_User, Sys_Group — port 1:1 `SysSaveUser`(16095) /
    // `SysResetUserPassword`(15970) / `CommonChangeUserPassword`(30) / `SysSaveGroup`(16285),
    // 2010.HTC Biz.HTC.WH.cs). TWIN: cả WS 32-bit lẫn 64-bit CÙNG bản `_New20181119`. =====
    // 🔴 Luật `PasswordTemplate` = "********" (`TConst.HTCConst`, Const.Main.cs:321): mật khẩu gửi lên
    //    ĐÚNG BẰNG chuỗi mẫu ⇒ nguồn LOẠI cột UserPassword khỏi danh sách ghi, tức KHÔNG đổi mật khẩu.
    //    Port giữ nguyên: form che mật khẩu vẫn lưu được các trường khác.
    // 🔴 KHÁC BIỆT CÓ CHỦ ĐÍCH (C0-bug9): nguồn lưu mật khẩu PLAINTEXT và so sánh trực tiếp
    //    (`StringEqual(strPasswordOld, Rows[0]["UserPassword"])`). MiniHTC lưu **SHA-256**.
    internal static readonly string PasswordTemplate = "********"; // TConst.HTCConst.PasswordTemplate

    internal static string HashPwd(string raw) =>
        Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(raw)));


    // ===== Sinh mã dùng chung (Seq_Common_Get — port 1:1 `Seq_Common_Get_New20181115` (16924) →
    // `Seq_Common_MyGet` (16868) → `Seq_Common_Raw` (16854), 2010.HTC BizHTC.Marketing.cs).
    // TWIN: WSHTC.cs:592 và WSHTC.64:962. =====
    // 🔴 Mỗi loại mã có BA tham số riêng: bảng đếm, chuỗi format, và MODULO (nMaxSeq) — số đếm được
    //    lấy dư theo modulo nên mã sẽ QUAY VÒNG khi vượt ngưỡng. Đó là thiết kế của nguồn.
    // 🔴 HAI cặp loại mã dùng CHUNG bộ đếm: TCGIV + HTCIV → `Seq_PrintVAT`; CTRM + CDV → `Seq_CarReq`.
    // 🔴 Placeholder {3} là MÃ NGÀY 3 ký tự, mã hoá theo bảng "0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZ":
    //    ký tự[năm - 2010] + ký tự[tháng] + ký tự[ngày]. Ví dụ 2026-09-06 → "G96".
    //    Bảng chỉ có 36 ký tự nên năm ≥ 2046 sẽ vượt chỉ số — giới hạn sẵn có của nguồn, giữ nguyên.
    internal static readonly Dictionary<string, (string Table, string Format, long MaxSeq)> seqMap = new Dictionary<string, (string Table, string Format, long MaxSeq)>(StringComparer.OrdinalIgnoreCase)
    {
        ["ID"] = ("Seq_Id", "{0}{1}{2}", 999000000000L),
        ["MRKFP"] = ("Seq_MRKFilePath", "{0}MRKFP.{3}.{1:00000}{2}", 100000L),
        ["PL"] = ("Seq_HMCList", "{0}PL.{3}.{1:00000}{2}", 100000L),
        ["GPSUNMAPVINNO"] = ("Seq_GPSUnMapVINNo", "{0}{1}{2:00000}", 100000L),
        ["TCGIV"] = ("Seq_PrintVAT", "{0}{1}{2:00000}", 100000L),
        ["HTCIV"] = ("Seq_PrintVAT", "{0}{1}{2:00000}", 100000L),
        ["BULKINFO"] = ("Seq_BulkInfo", "{0}{1}{2:00000}", 100000L),
        ["REQUESTID"] = ("Seq_RequestId", "{0}{1}{2:00000}", 100000L),
        ["CTRM"] = ("Seq_CarReq", "{0}{1}{2:00000}", 100000L),
        ["CDV"] = ("Seq_CarReq", "{0}{1}{2:00000}", 100000L),
        ["ATAPPRORDNO"] = ("Seq_ATApprOrdNo", "{0}ATAORDNO.{3}.{1:00000}{2}", 100000L),
        ["GRTCEXTNO"] = ("Seq_GrtClaimExtNo", "{0}GRTCEXTNO.{3}.{1:00000}{2}", 100000L),
    };


    // #5548 — Hồ sơ KPI / giải ngân marketing theo quý (MRK_KPIDisbursment — port 1:1 cụm 2 hàm
    // Get(15243) / Save(15545), 2010.HTC BizHTC.Marketing.cs). TWIN: 2/2, cả WS 32-bit lẫn 64-bit
    // (xác nhận lại qua grep WSHTC.asmx.cs + WSHTC/App_Code/WSHTC.cs, mỗi hàm trúng cả 2 bên). Audit cũ
    // (delete-only khi FlagIsDelete="1", upsert giữ CreatedDateTime/CreatedBy bản cũ, so sánh IgnoreCase
    // giữ nguyên dạng chữ khi ghi) đã khớp đủ với nguồn — chỉ THIẾU TAG #NNN, bổ sung, KHÔNG đổi hành vi. =====
    // 🔴 MỘT hàm Save làm CẢ HAI việc: `strFlagIsDelete = "1"` thì CHỈ XOÁ; ngược lại là UPSERT
    //    (xoá theo khoá bốn rồi chèn lại). Nguồn KHÔNG có hàm Delete riêng — port giữ đúng hình dạng đó.
    // 🔴 `KPIDisbursmentType` (TConst.KPIDisburmentType — tên lớp hằng thiếu chữ s so với tên cột):
    //    KPICOMMIT (cam kết KPI) · KPIRESULT (kết quả KPI) · KPIDBTable (bảng giải ngân).
    //    Giá trị thứ ba KHÔNG viết hoa toàn bộ; nguồn so sánh IgnoreCase nhưng ghi xuống DB giữ nguyên dạng.
    // ⚠️ Guard `Mst_Quater_CheckDB` chưa port: MiniHTC không có master Mst_Quater (ghi nợ, không bịa master).
    internal static readonly string[] MrkKpiDisbTypes = { "KPICOMMIT", "KPIRESULT", "KPIDBTable" };


    // #5530 — File đính kèm của dòng chi phí marketing (MKT_MarketingFeeDetailAttach — port 1:1 cụm 4 hàm
    // Get(4990) / Save(5169) / Approved(5603) / Rejected(5888), 2010.HTC BizHTC.Marketing.cs).
    // TWIN: 4/4 hàm, cả WS 32-bit lẫn 64-bit (xác nhận lại qua grep WSHTC.asmx.cs + WSHTC/App_Code/WSHTC.cs,
    // mỗi hàm 1 trúng cả 2 bên — đúng như ghi chú cũ). Đây là mắt xích ghi `Status*` mà `Finished` (#106) và
    // `UpdateHTCLimit` (#107) chỉ ĐỌC. Audit cũ (delete+reinsert theo từng loại hồ sơ, "M" không phải "R",
    // chặn nộp lại khi đã "A") đã khớp đủ với nguồn — chỉ THIẾU TAG #NNN khiến entity-scan coi là chưa audit,
    // bổ sung tag, KHÔNG đổi hành vi. =====
    // 🔴 TỪ CHỐI hồ sơ ghi trạng thái **"M" (Stage.Modify)**, KHÔNG phải "R" — đúng chỗ mà hằng số
    //    `Stage.Modify` chú thích "Chỉ dùng cho Marketing". Nghĩa là *trả lại cho đại lý sửa*, không phải bác bỏ.
    // 🔴 `Save` XOÁ rồi INSERT lại **theo TỪNG LOẠI hồ sơ**: nộp lại ảnh thiết kế không đụng hợp đồng/hoá đơn.
    //    Sau khi lưu, loại nào có file thì `Status<Loại>` về **"P"** kèm ghi chú của đại lý.
    // 🔴 Đã duyệt thì KHÔNG nộp lại được: `Save` chặn nếu `Status<Loại>` đang "A".
    internal static readonly string[] MktAttachTypes = { "DESIGNIMAGE", "ACTUALIMAGE", "CONTRACT", "INVOICE" };


    // Thân chung của duyệt/trả lại: nguồn tách hai hàm nhưng chỉ khác giá trị đích ("A" vs "M").
    // Cả hai đòi phiếu "A", dòng "A", và trạng thái loại hồ sơ đang "P".
    internal static async Task<IResult> MktAttachDecide(MktFeeAttachDecisionDto dto, string target, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user)
    {
        var code = (dto.MKTFeeCode ?? "").Trim();
        var act = (dto.MKTActivityCode ?? "").Trim();
        var kind = (dto.FileAttachType ?? "").Trim().ToUpperInvariant();
        if (!MktAttachTypes.Contains(kind))
            return Results.BadRequest(new { error = $"Loại hồ sơ không hợp lệ. Cho phép: {string.Join(", ", MktAttachTypes)}." });

        var fee = await db.MktFees.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.MKTFeeCode == code);
        if (fee is null) return Results.NotFound(new { error = $"Không có phiếu {code} (MKT_MarketingFee_CheckDB_MKT_MarketingFeeNotFound)." });
        if (fee.MKTStatus != "A") return Results.BadRequest(new { error = $"Phiếu đang {fee.MKTStatus}, chỉ xét hồ sơ khi phiếu 'A' (MKT_MarketingFee_CheckDB_MKTStatusNotMatched)." });
        var row = await db.MktFeeDetails.FirstOrDefaultAsync(d => d.OrgId == t.OrgId && d.MKTFeeCode == code && d.MKTActivityCode == act);
        if (row is null) return Results.NotFound(new { error = $"Phiếu {code} không có dòng {act} (MKT_MarketingFeeDetail_CheckDB_MKTFeeDetailNotFound)." });
        if (row.MKTFeeDetailStatus != "A") return Results.BadRequest(new { error = $"Dòng đang {row.MKTFeeDetailStatus}, chỉ xét hồ sơ khi dòng 'A' (MKT_MarketingFeeDetail_CheckDB_MKTFeeDetailStatusNotMatched)." });

        var (cur, errCode) = kind switch
        {
            "DESIGNIMAGE" => (row.StatusDesignImage, "MKT_MarketingFeeDetail_CheckDB_StatusDesignImageNotMatched"),
            "ACTUALIMAGE" => (row.StatusActualImage, "MKT_MarketingFeeDetail_CheckDB_StatusActualImageNotMatched"),
            "CONTRACT" => (row.StatusContract, "MKT_MarketingFeeDetail_CheckDB_StatusContractNotMatched"),
            _ => (row.StatusInvoice, "MKT_MarketingFeeDetail_CheckDB_StatusInvoiceNotMatched"),
        };
        if (cur != "P") return Results.BadRequest(new { error = $"Hồ sơ loại {kind} đang ở '{cur}', chỉ xét được khi 'P' ({errCode})." });

        var now = DateTime.Now;
        var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
        switch (kind)
        {
            case "DESIGNIMAGE":
                row.StatusDesignImage = target; row.RemarkHTCDesignImage = dto.RemarkImage;
                row.ApprovedDateDesignImage = now; row.ApprovedByDesignImage = who; break;
            case "ACTUALIMAGE":
                row.StatusActualImage = target; row.RemarkHTCActualImage = dto.RemarkImage;
                row.ApprovedDateActualImage = now; row.ApprovedByActualImage = who; break;
            case "CONTRACT":
                row.StatusContract = target; row.RemarkHTCContract = dto.RemarkImage;
                row.ApprovedDateContract = now; row.ApprovedByContract = who; break;
            default:
                row.StatusInvoice = target; row.RemarkHTCInvoice = dto.RemarkImage;
                row.ApprovedDateInvoice = now; row.ApprovedByInvoice = who; break;
        }
        row.LogLUDateTime = now; row.LogLUBy = who;
        await db.SaveChangesAsync();
        return Results.Ok(new { code, act, kind, status = target });
    }



    // Duyệt/từ chối một dòng chi phí: nguồn có hai hàm riêng nhưng thân giống hệt nhau.
    // Cả hai đều đòi phiếu "A" + dòng "P", và ghi chung ApprovedDetailDate/By.
    internal static async Task<IResult> MktFeeDetailSetStatus(MktFeeDetailKeyDto dto, string target, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user)
    {
        var code = (dto.MKTFeeCode ?? "").Trim();
        var act = (dto.MKTActivityCode ?? "").Trim();
        var fee = await db.MktFees.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.MKTFeeCode == code);
        if (fee is null) return Results.NotFound(new { error = $"Không có phiếu {code} (MKT_MarketingFee_CheckDB_MKT_MarketingFeeNotFound)." });
        if (fee.MKTStatus != "A") return Results.BadRequest(new { error = $"Phiếu đang {fee.MKTStatus}, chỉ chốt dòng khi phiếu 'A' (MKT_MarketingFee_CheckDB_MKTStatusNotMatched)." });
        var row = await db.MktFeeDetails.FirstOrDefaultAsync(d => d.OrgId == t.OrgId && d.MKTFeeCode == code && d.MKTActivityCode == act);
        if (row is null) return Results.NotFound(new { error = $"Phiếu {code} không có dòng {act} (MKT_MarketingFeeDetail_CheckDB_MKTFeeDetailNotFound)." });
        if (row.MKTFeeDetailStatus != "P") return Results.BadRequest(new { error = $"Dòng đang {row.MKTFeeDetailStatus}, chỉ chốt được khi 'P' (MKT_MarketingFeeDetail_CheckDB_MKTFeeDetaukStatusNotMatched)." });

        var now = DateTime.Now;
        var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
        row.MKTFeeDetailStatus = target;
        row.ApprovedDetailDate = now; row.ApprovedDetailBy = who;
        // 🔴 C0-bug7: nguồn gán LogLUDateTime = mã người dùng. Ở đây ghi đúng thời gian.
        row.LogLUDateTime = now; row.LogLUBy = who;
        await db.SaveChangesAsync();
        return Results.Ok(new { code, act, row.MKTFeeDetailStatus });
    }


    // ===== Hạn mức & thanh toán marketing theo năm/đại lý (Rpt_Marketing — port 1:1 cụm 5 hàm
    // Rpt_MarketingGet/Create/UpdateMulti/Update/Approve_New20181115, 2010.HTC BizHTC.Marketing.cs
    // 1617 / 1811 / 2182 / 2567 / 2822). TWIN: cả WS 32-bit lẫn 64-bit gọi cùng bản _New20181115. #4578
    // Re-verify: WSHTC.cs:30665 + WSHTC.asmx.cs:42297 cùng dispatch Rpt_MarketingUpdateMulti_New20181115;
    // BizHTC.Marketing.cs:2182 khớp đúng chữ ký (objMKTYear, DSData) — xác nhận lại citation chính xác. =====
    // 🔴 RptStatus theo TConst.Stage: tạo = "P", duyệt = "A".
    // 🔴 DUYỆT THEO NĂM, không theo đại lý: nguồn chạy `where MKTYear = @strMKTYear` — một phát cả năm.
    // 🔴 UpdateMulti = XOÁ TRẮNG cả năm rồi INSERT lại (không sửa từng dòng); dòng mới về "P".
    // ⚠️ RBAC nguồn (CheckHTCDirect + CheckAccessDealerData theo BUPattern) chưa port — nợ chung toàn fleet.
    internal static bool MktYearValid(string y) =>
        y.Length == 4 && int.TryParse(y, out var n) && n >= 1900 && n <= 2100;


    // Kiểm tra Limit/Payment âm — nguồn ném 8 mã lỗi riêng InvalidLimit1..4 / InvalidPayment1..4.
    internal static string? MktNegative(RptMarketingRowDto r)
    {
        if (r.Limit1 < 0) return "Limit1 âm."; if (r.Limit2 < 0) return "Limit2 âm.";
        if (r.Limit3 < 0) return "Limit3 âm."; if (r.Limit4 < 0) return "Limit4 âm.";
        if (r.Payment1 < 0) return "Payment1 âm."; if (r.Payment2 < 0) return "Payment2 âm.";
        if (r.Payment3 < 0) return "Payment3 âm."; if (r.Payment4 < 0) return "Payment4 âm.";
        return null;
    }


    internal static async Task<IResult> ExecutePlanRetailUpdateAsync(PlanRetail h, string? remark, List<PlanRetailUpdateLineDto>? inputLines, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user)
    {
        // Guard nguồn Rpt_PlanRetail_CheckDB: strPRStatusListToCheck = "P, C"
        if (h.PRStatus != "P" && h.PRStatus != "C")
            return Results.BadRequest(new { error = $"Kế hoạch đang ở '{h.PRStatus}' — chỉ được sửa kế hoạch ở trạng thái mới tạo (P) hoặc đã từ chối (C)." });

        var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
        h.Remark = remark;
        h.UpdateDTime = DateTime.Now;
        h.UpdateBy = who;
        h.LogLUDateTime = DateTime.Now;
        h.LogLUBy = who;

        int currentTimes = int.TryParse(h.PlanTimes, out var pt) ? pt : 1;
        int prevTimes = currentTimes - 1;
        Dictionary<string, PlanRetailDtl>? prevDict = null;
        if (prevTimes > 0)
        {
            var prevPlan = await db.PlanRetails.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DealerCode == h.DealerCode && x.PlanMonth == h.PlanMonth && x.PlanTimes == prevTimes.ToString() && x.PRStatus == "A");
            if (prevPlan != null)
            {
                var prevDtls = await db.PlanRetailDtls.AsNoTracking().Where(x => x.OrgId == t.OrgId && x.PlanRetailId == prevPlan.Id).ToListAsync();
                prevDict = new Dictionary<string, PlanRetailDtl>(StringComparer.OrdinalIgnoreCase);
                foreach (var d in prevDtls)
                {
                    var k = (d.ModelCode ?? "").Trim() + "|" + (d.SpecCode ?? "").Trim();
                    if (!prevDict.ContainsKey(k)) prevDict[k] = d;
                }
            }
        }

        var currentDtls = await db.PlanRetailDtls.Where(x => x.OrgId == t.OrgId && x.PlanRetailId == h.Id).ToListAsync();
        var dtlMap = new Dictionary<string, PlanRetailDtl>(StringComparer.OrdinalIgnoreCase);
        foreach (var d in currentDtls)
        {
            var k = (d.ModelCode ?? "").Trim() + "|" + (d.SpecCode ?? "").Trim();
            if (!dtlMap.ContainsKey(k)) dtlMap[k] = d;
        }

        int updatedCount = 0;
        foreach (var line in (inputLines ?? new()))
        {
            var k = (line.ModelCode ?? "").Trim() + "|" + (line.SpecCode ?? "").Trim();
            if (!dtlMap.TryGetValue(k, out var dtl))
            {
                dtl = new PlanRetailDtl
                {
                    OrgId = t.OrgId,
                    PlanRetailId = h.Id,
                    ModelCode = line.ModelCode,
                    SpecCode = line.SpecCode,
                    ColorCode = line.ColorCode
                };
                db.PlanRetailDtls.Add(dtl);
                dtlMap[k] = dtl;
            }

            if (line.QtyAvailDealer.HasValue) dtl.QtyAvailDealer = line.QtyAvailDealer.Value;
            if (line.QtyCtrSignTarget.HasValue) dtl.QtyCtrSignTarget = line.QtyCtrSignTarget.Value;
            if (line.QtyNewSignInMonth.HasValue) dtl.QtyNewSignInMonth = line.QtyNewSignInMonth.Value;
            if (line.QtyRetailed.HasValue) dtl.QtyRetailed = line.QtyRetailed.Value;
            if (line.QtyRetailAndCtr.HasValue) dtl.QtyRetailAndCtr = line.QtyRetailAndCtr.Value;

            PlanRetailDtl? prevDtl = null;
            if (prevDict != null) prevDict.TryGetValue(k, out prevDtl);

            int p1 = 0, p2 = 0, p3 = 0, p4 = 0, p5 = 0, p6 = 0;
            switch (currentTimes)
            {
                case 1:
                    p1 = line.QtyPlan1st ?? dtl.QtyPlan1st;
                    break;
                case 2:
                    p1 = prevDtl?.QtyPlan1st ?? 0;
                    p2 = line.QtyPlan2nd ?? dtl.QtyPlan2nd;
                    break;
                case 3:
                    p1 = prevDtl?.QtyPlan1st ?? 0;
                    p2 = prevDtl?.QtyPlan2nd ?? 0;
                    p3 = line.QtyPlan3rd ?? dtl.QtyPlan3rd;
                    break;
                case 4:
                    p1 = prevDtl?.QtyPlan1st ?? 0;
                    p2 = prevDtl?.QtyPlan2nd ?? 0;
                    p3 = prevDtl?.QtyPlan3rd ?? 0;
                    p4 = line.QtyPlan4th ?? dtl.QtyPlan4th;
                    break;
                case 5:
                    p1 = prevDtl?.QtyPlan1st ?? 0;
                    p2 = prevDtl?.QtyPlan2nd ?? 0;
                    p3 = prevDtl?.QtyPlan3rd ?? 0;
                    p4 = prevDtl?.QtyPlan4th ?? 0;
                    p5 = line.QtyPlan5th ?? dtl.QtyPlan5th;
                    break;
                case 6:
                    p1 = prevDtl?.QtyPlan1st ?? 0;
                    p2 = prevDtl?.QtyPlan2nd ?? 0;
                    p3 = prevDtl?.QtyPlan3rd ?? 0;
                    p4 = prevDtl?.QtyPlan4th ?? 0;
                    p5 = prevDtl?.QtyPlan5th ?? 0;
                    p6 = line.QtyPlan6th ?? dtl.QtyPlan6th;
                    break;
                default:
                    p1 = line.QtyPlan1st ?? dtl.QtyPlan1st;
                    break;
            }

            dtl.QtyPlan1st = p1;
            dtl.QtyPlan2nd = p2;
            dtl.QtyPlan3rd = p3;
            dtl.QtyPlan4th = p4;
            dtl.QtyPlan5th = p5;
            dtl.QtyPlan6th = p6;

            int activePlanQty = currentTimes switch
            {
                1 => p1,
                2 => p2,
                3 => p3,
                4 => p4,
                5 => p5,
                6 => p6,
                _ => p1
            };
            dtl.Quantity = line.Quantity.HasValue && line.Quantity.Value > 0 ? line.Quantity.Value : activePlanQty;

            if (dtl.QtyCtrSignTarget > 0 && dtl.QtyNewSignInMonth > 0)
                dtl.QtyNewSignPerTarget = Math.Round(((decimal)dtl.QtyNewSignInMonth / dtl.QtyCtrSignTarget) * 100m, 1);
            else
                dtl.QtyNewSignPerTarget = 0;

            if (activePlanQty > 0 && dtl.QtyRetailed > 0)
                dtl.QtyRetailedPerPlan = Math.Round(((decimal)dtl.QtyRetailed / activePlanQty) * 100m, 1);
            else
                dtl.QtyRetailedPerPlan = 0;

            if (activePlanQty > 0 && dtl.QtyRetailAndCtr > 0)
                dtl.QtyRetailAndCtrPerPlan = Math.Round(((decimal)dtl.QtyRetailAndCtr / activePlanQty) * 100m, 1);
            else
                dtl.QtyRetailAndCtrPerPlan = 0;

            dtl.LogLUDateTime = DateTime.Now;
            dtl.LogLUBy = who;
            updatedCount++;
        }

        // Nguồn ghi CÙNG LÚC bảng gộp theo model (Rpt_PlanRetailModel) — đồng bộ lại Quantity theo ModelCode
        var models = await db.PlanRetailModels.Where(m => m.OrgId == t.OrgId && m.PlanRetailId == h.Id).ToListAsync();
        var allDtls = dtlMap.Values.ToList();
        foreach (var g in allDtls.Where(l => !string.IsNullOrWhiteSpace(l.ModelCode)).GroupBy(l => l.ModelCode!.Trim().ToUpperInvariant()))
        {
            var m = models.FirstOrDefault(x => string.Equals(x.ModelCode, g.Key, StringComparison.OrdinalIgnoreCase));
            if (m == null)
            {
                m = new PlanRetailModel { OrgId = t.OrgId, PlanRetailId = h.Id, ModelCode = g.Key, Quantity = g.Sum(x => x.Quantity) };
                db.PlanRetailModels.Add(m);
            }
            else
            {
                m.Quantity = g.Sum(x => x.Quantity);
            }
        }

        await db.SaveChangesAsync();
        return Results.Ok(new { h.Id, h.PlanMonth, h.PlanTimes, h.DealerCode, status = h.PRStatus, updatedLines = updatedCount, remark = h.Remark });
    }


    // ⚠️ #199 ĐÃ BỎ `POST /api/transpdlv/{no}/confirm` — **nguồn KHÔNG có lệnh này**. Ba bằng chứng độc lập:
    //   1. Hệ nhà vận chuyển `TERP.WSTransp/App_Code/WSTransp.cs` chỉ có **MỘT** lệnh ghi:
    //      `Sto_TranspPlanApprovedByTransporter` — duyệt **KẾ HOẠCH VẬN CHUYỂN**, không phải biên bản giao nhận.
    //      (Lệnh đó ĐÃ port: `POST /api/transplans/{vinPlan}/transporter-approve`.)
    //   2. Màn gốc `TERP.TranspClient/Views/Transp/FrmMngDlvMinutes.cs` (717 dòng) có đúng **ba** nút:
    //      `btnExport` · `btnSearch` · `btnClose` ⇒ **màn CHỈ ĐỌC**, không có nút xác nhận nào.
    //   3. Grep toàn `TERP.BizHTC`: bảng `Sto_DlvMinutes` **không có cột `ConfirmStatus`**; trục trạng thái
    //      thật là `FDlvMnStatus`/`TDlvMnStatus` (P/A/R) — đã port ở `/api/dlvminutes/{no}/approve` (#159).
    //   ⇒ Cùng cách xử lý với `/dlrcontracts/{no}/finish` (#198) và `/deliver`+`/reject` (#175).

    // ===== Biên bản giao nhận xe: duyệt HAI PHÍA + bảng kiểm tra tình trạng xe =====
    // Port 1:1 FrmHTCMngDlvMinutes + FrmHTCNewDlvMinutes (2010.HTC TERP.HTCClient/Views/Sales/DlvMinutes).
    // TWIN đã trace: WSHTC.Sto_DlvMinutes_Approved → biz Sto_DlvMinutes_Approve_New20190416 (KHÔNG phải hàm trùng tên).

    // Danh mục mục kiểm tra — đúng phần đuôi các cột FSTATUS_*/TSTATUS_* của bảng Sto_DlvMinutes.
    // Nguồn trải thành 68 cột phẳng (34 mục × 2 phía); ở đây giữ nguyên danh mục nhưng lưu theo dòng.
    internal static readonly (string Group, string Code)[] dlvCheckItemCatalog = new (string Group, string Code)[]
    {
        // OS — ngoại thất
        ("OS", "Chassis"), ("OS", "Paint"), ("OS", "Glass"), ("OS", "Wipers"), ("OS", "Mirrors"),
        ("OS", "LightSystem"), ("OS", "Antenna"), ("OS", "Logo"), ("OS", "Moulding"), ("OS", "CementDust"),
        // IS — nội thất
        ("IS", "InstrumentPanel"), ("IS", "Switchs"), ("IS", "Sunvisor"), ("IS", "CigarLighter"), ("IS", "Mirror"),
        ("IS", "RadioCD"), ("IS", "AirCondition"), ("IS", "Seats"), ("IS", "RoofLamps"), ("IS", "RoofMat"),
        ("IS", "FloorPanel"), ("IS", "TrimPanel"), ("IS", "KeyAndRemote"), ("IS", "Filter"),
        // SP — phụ tùng kèm xe
        ("SP", "SpareWheel"), ("SP", "WheelCover"), ("SP", "ToolBag"), ("SP", "KeyEnvelope"),
        // DA — giấy tờ kèm xe
        ("DA", "OriginalCertificate"), ("DA", "UserManual"), ("DA", "CDGuaranty"),
        ("DA", "GuarantyBooklet"), ("DA", "OriginalInvoice"), ("DA", "StampedInvoice"),
    };

    internal static readonly HashSet<string> dlvCheckItemCodes = dlvCheckItemCatalog.Select(i => i.Code).ToHashSet(StringComparer.OrdinalIgnoreCase);


    // ===== Gửi SMS + log (SmsSend — port 1:1 FrmSendSMS, TCMotor) — tích hợp SmsTemplate + ServiceCustomer =====
    // Chuẩn hóa SĐT VN (giống CUtilsSMS.StdPhoneNo): giữ chữ số, chấp nhận 0xxxxxxxxx (10 số) hoặc +84/84xxxxxxxxx.
    internal static string? StdPhoneVn(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        var digits = new string(raw.Where(char.IsDigit).ToArray());
        if (digits.StartsWith("84") && digits.Length == 11) digits = "0" + digits.Substring(2);
        if (digits.Length == 10 && digits[0] == '0') return digits;
        return null;
    }

    // ===== 🔴 #229 ĐẦU LÔ TIN NHẮN `Sms_Batch` + thay thế biến trong nội dung =====
    // Nguồn: `Views/SMS/FrmSendSMSAdvertisement.cs` (706 dòng, DMSCarSv) `RefineSave` →
    //        `SmsOutService.SMS_Batch_Send` (SmsOutService.cs:79) → WS `Sms_Batch_Send`.
    // BƯỚC 3B: `SmsOutService.cs` md5 `2e4db12a` — KHỚP laptop (V20.2023.Release.V2) và 150 (V20.2023.Release).
    //
    // 🔴 SÁU biến nội dung (`Util.RefineContentSmsSend`, Util.cs:2372) — nguồn thay **cả 3 kiểu chữ**:
    //    {@FullName} · {@fullname} · {@FULLNAME}  ⇒ tên khách
    //    {@PlateNo}  · {@plateno}  · {@PLATENO}   ⇒ biển số
    //    ⚠️ Không có biến nào khác; đừng tự thêm.
    internal static string RefineSmsContent(string content, string? cusName, string? plateNo)
    {
        var name = cusName ?? "";
        var plate = plateNo ?? "";
        return content
            .Replace("{@FullName}", name).Replace("{@fullname}", name).Replace("{@FULLNAME}", name)
            .Replace("{@PlateNo}", plate).Replace("{@plateno}", plate).Replace("{@PLATENO}", plate);
    }


    // 🔴 Trạng thái gửi SMS theo ĐÚNG nguồn (TConst.SmsStage) — port cũ chỉ có 2/6 (Sent|Invalid).
    internal static readonly Dictionary<string, string> smsStageNames = new Dictionary<string, string>
    {
        ["N"] = "Null",
        ["P"] = "Chờ gửi",
        ["G"] = "Đang gửi",
        ["C"] = "Huỷ",
        ["F"] = "Gửi xong",
        ["R"] = "Gửi lỗi / từ chối",
    };


    // Ánh xạ giá trị port CŨ → mã nguồn, giữ dữ liệu đã tạo đọc được.
    internal static readonly Dictionary<string, string> smsLegacyStatusMap = new Dictionary<string, string> { ["Sent"] = "F", ["Invalid"] = "R" };


    // ===== Gửi email + log (EmailSend — port 1:1 FrmSendEmail, TCMotor) — tích hợp EmailTemplate + ServiceCustomer =====
    // Kiểm tra định dạng email cơ bản (giống ràng buộc gửi mail WinForm): có @ + tên miền có dấu chấm.
    // ===== 🔴 #251 REGEX EMAIL — port ĐÚNG biểu thức của nguồn, thay cho suy luận cũ =====
    // Nguồn: `Views/SendEmail/FrmSendEmail.cs:379` (và :741 cho tô màu ô lỗi) — md5 `75cbc7ea`, KHỚP 2 máy:
    //     `new Regex(@"\w+([-+.']\w+)*@\w+([-.]\w+)*\.\w+([-.]\w+)*")`
    //   `checkMailTo()` đếm số dòng có `IsMatch == false`; >0 ⇒ báo
    //   "Địa chỉ mail không hợp lệ. Đề nghị kiểm tra lại."
    //
    // 🔴 ĐÍNH CHÍNH BẢN ĐỒ #249: tôi gộp 2 màn SendEmail vào danh sách "dùng regex của lớp cha `FrmMdiBase`".
    //    SAI — hai màn này khai **regex CỤC BỘ** và **NGƯỢC NGHĨA**:
    //      · regex lớp cha `[^a-zA-Z0-9._-]`: `IsMatch == true` ⇒ **CÓ ký tự đặc biệt** ⇒ LỖI.
    //      · regex email ở đây:             `IsMatch == true` ⇒ **HỢP LỆ**.
    //    Vá theo bản đồ mà không đọc thì sẽ **chặn sạch mọi email** (email luôn chứa `@` nên luôn khớp
    //    regex lớp cha).
    //
    // 🔴 BA khác biệt so với hàm suy luận cũ của tôi — đều theo nguồn:
    //  1. Nguồn dùng `IsMatch` **KHÔNG anchor** (`^…$`) ⇒ **khớp một phần là đủ**: chuỗi `"abc def@x.com"`
    //     vẫn hợp lệ. Hàm cũ chặn vì có khoảng trắng ⇒ chặt hơn nguồn.
    //  2. Phần trước `@` cho phép `- + . '` (dấu nháy đơn) — hàm cũ không xét.
    //  3. Tên miền bắt buộc có ít nhất một dấu chấm — điểm này hàm cũ làm đúng.
    internal static bool IsValidEmail(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return false;
        // giữ NGUYÊN biểu thức của nguồn, kể cả việc không anchor
        return System.Text.RegularExpressions.Regex.IsMatch(
            raw, @"\w+([-+.']\w+)*@\w+([-.]\w+)*\.\w+([-.]\w+)*");
    }


    // 🔴 #300 Nhãn `TypeEmail` có HAI biến thể trong cùng file nguồn:
    //   `SendMail.cs:1300/1540/1815` (+2) — **không `else`** ⇒ mã lạ ra nhãn NULL;
    //   `SendMail.cs:5315` và `:5502`     — **`else N'Không xác định'`** ⇒ mã lạ ra "Không xác định".
    //   Hai màn tra cùng cột mà một bên để trống, một bên ghi "Không xác định". Hàm này theo bản CÓ else vì
    //   nó là bản dùng cho hàng đợi tự động (`Temp_Email_Get`/`_Get_Detail`).
    internal static string EmailTypeLabelAuto(string? v) => v switch
    {
        "1" => "Thông báo chiến dịch", "2" => "Nhắc bảo dưỡng", "3" => "Mừng sinh nhật",
        "4" => "Hẹn khách hàng", "5" => "Khuyến mại", "6" => "Thông báo sửa xong", "7" => "Khác",
        _ => "Không xác định",
    };


    // 🔴 #300 BA trạng thái, không phải hai — theo báo cáo LIVE `Email_ReportCusReceivedEmail` (:4630).
    //   Khối **KHÔNG có `else`** ⇒ whitelist: mã lạ / NULL cho ra nhãn NULL (ô trống), KHÔNG gộp về "Lỗi".
    internal static readonly Dictionary<string, string> emailSendStatusNames = new Dictionary<string, string>
    {
        ["0"] = "Chưa gửi", ["1"] = "Thành công", ["2"] = "Thất bại",
    };

    internal static string? EmailSendStatusLabel(Dictionary<string, string> m, string? v)
        => v is not null && m.TryGetValue(v, out var n) ? n : null;


    // 🔴 #300 Bảng mã của `Email_SendEmailAutoTemp` — **KHÁC HẲN**: số, có mã ÂM, và có `else`.
    //   `Temp_Email_Get_Detail` (:5497) viết `when 1` / `when -1` / `when 0` **không nháy**, rồi `else N'Lỗi'`.
    //   ⇒ blacklist: NULL và mọi mã lạ hiện **"Lỗi"**, không phải ô trống. Hai bảng email, hai từ vựng.
    internal static readonly Dictionary<string, string> emailAutoTempStatusNames = new Dictionary<string, string>
    {
        ["1"] = "Thành công", ["-1"] = "Thất bại", ["0"] = "Chưa gửi",
    };

    internal static string EmailAutoTempStatusLabel(Dictionary<string, string> m, string? v)
        => v is not null && m.TryGetValue(v, out var n) ? n : "Lỗi";


    // ===== Mẫu tin nhắn SMS (SmsTemplate — port 1:1 FrmSMSTemplate, TCMotor) =====
    // 🔴 #299 Nhãn `IsActive` CỦA RIÊNG MÀN NÀY — nguồn `Master.cs:8078/8254/8370` (ba khối, giống hệt nhau).
    //   Từ vựng **"Kích hoạt"**, KHÁC màn khách hàng (`Customer.cs:2213`) vốn dùng **"Hoạt động"** cho cùng cột.
    //   Nhánh `else` gộp mọi giá trị lạ **và NULL** về "Không kích hoạt" ⇒ đây là **blacklist một phía**,
    //   không phải whitelist trả NULL như `Ser_Part_Order.Status` (#287/#298).
    internal static string SmsTemplateActiveLabel(string? v) => v == "1" ? "Kích hoạt" : "Không kích hoạt";


    // ===== Trạng thái phiếu kho: bộ ĐẦY ĐỦ theo nguồn (TConst.Ser_Inv_StockIn / Ser_Inv_StockOut) =====
    // 🔴 Port cũ chỉ có 2/5: Draft → Confirmed. Nguồn có 5, trong đó HAI trạng thái mang nghĩa HUỶ:
    //   1 Pending (mới tạo) · 2 Executing (tiến hành) · 3 Finished (kết thúc = "đã duyệt")
    //   4 Adjustment (điều chỉnh — nguồn ghi rõ "coi như huỷ") · 5 Reject (huỷ)
    // Mọi báo cáo kho của nguồn đều lọc `status = 3` hoặc `not in ('4','5')` ⇒ 4/5 bị loại khỏi số liệu.
    internal static readonly Dictionary<string, string> stockDocStatusSourceCodes = new Dictionary<string, string>
    {
        ["Draft"] = "1",        // Pending — mới tạo
        ["Executing"] = "2",    // Tiến hành
        ["Confirmed"] = "3",    // Finished — kết thúc (giá trị port cũ đang dùng cho "đã duyệt")
        ["Adjustment"] = "4",   // Điều chỉnh — COI NHƯ HUỶ
        ["Rejected"] = "5",     // Huỷ
    };


    // Hai trạng thái bị LOẠI khỏi mọi báo cáo kho (nguồn: `not in ('4','5')`).
    internal static readonly string[] stockDocVoidStatuses = { "Adjustment", "Rejected" };


    /// <summary>Kiểm trạng thái đích khi huỷ/điều chỉnh phiếu kho — dùng chung cho phiếu nhập và phiếu xuất.</summary>
    internal static string? ValidateStockDocVoidTarget(string[] voidStatuses, string currentStatus, string? targetStatus)
    {
        var target = (targetStatus ?? "").Trim();
        if (!voidStatuses.Contains(target))
            return $"Trạng thái hợp lệ: {string.Join(", ", voidStatuses)}.";
        // Đã ở trạng thái huỷ rồi thì thôi; đã duyệt thì phải điều chỉnh chứ không huỷ thẳng.
        if (voidStatuses.Contains(currentStatus)) return "Phiếu đã ở trạng thái huỷ/điều chỉnh.";
        if (currentStatus == "Confirmed" && target == "Rejected")
            return "Phiếu đã duyệt — dùng Adjustment (điều chỉnh) thay vì huỷ thẳng.";
        return null;
    }


    // ===== #410 ĐƠN ĐẶT PHỤ TÙNG ĐẠI LÝ → HTC (`Ser_Part_Order` — TCMotor BizCarSv.PartOrder.cs; FrmOrderPartCreate/Modify/Search) =====
    internal static readonly Dictionary<string, string> serPartOrderStatusNames = new Dictionary<string, string> { ["1"] = "Mới tạo", ["CONF"] = "Xác nhận", ["2"] = "Hàng đang về", ["3"] = "Kết thúc" };   // TConst.Ser_OrderPart


    // Kiểm dòng chi tiết — CheckStockInDetailEmpty / CheckPartIDEmpty / CheckQuantityEmpty (StockIn.cs:416/252/273, dùng lại cho đơn đặt)
    // + FrmOrderPartCreate.Validate_PartList ("Số lượng phải >0"). VIN khác rỗng ⇒ chi tiết được phép RỖNG (nhánh if strVIN của nguồn).
    internal static IResult? SerPartOrderCheckLines(string? vin, List<SerPartOrderLineDto>? lines)
    {
        var ls = lines ?? new();
        if (string.IsNullOrEmpty(vin) && ls.Count == 0)
            return Results.BadRequest(new { error = "Chưa có dòng phụ tùng.", code = "Ser_Inv_StockIn_StockInDetailEmpty" });
        foreach (var l in ls)
        {
            if (string.IsNullOrWhiteSpace(l.PartID)) return Results.BadRequest(new { error = "Dòng thiếu mã phụ tùng.", code = "Ser_Inv_StockInDetail_PartIDEmpty" });
            if (l.Quantity is null) return Results.BadRequest(new { error = $"Phụ tùng {l.PartID}: phải nhập số lượng.", code = "Ser_Inv_StockInDetail_QuantityEmpty" });
            if (l.Quantity <= 0) return Results.BadRequest(new { error = $"Phụ tùng {l.PartID}: số lượng phải > 0.", code = "Validate_PartList" });
        }
        return null;
    }

    internal static void SerPartOrderAddLines(AppDbContext db, Guid org, long orderPartId, List<SerPartOrderLineDto>? lines, string who, DateTime now)
    {
        foreach (var l in lines ?? new())
            db.SerPartOrderDetails.Add(new SerPartOrderDetail
            {
                OrgId = org, OrderPartID = orderPartId, PartID = l.PartID!.Trim(), Quantity = l.Quantity ?? 0, Factor = l.Factor, VAT = l.VAT, Cost = l.Cost, Discount = l.Discount,
                Note = l.Note, Model = string.IsNullOrEmpty(l.Model) ? null : l.Model, HTCConfirm = string.IsNullOrEmpty(l.HTCConfirm) ? null : l.HTCConfirm,
                MIP = l.MIP, OO = l.OO, BO = l.BO, OH = l.OH, SOQ = l.SOQ, ICC = string.IsNullOrEmpty(l.ICC) ? null : l.ICC, LogLUDateTime = now, LogLUBy = who
            });
    }

    internal static string? SerPoStr(string? v) => string.IsNullOrWhiteSpace(v) ? null : v.Trim();


    // ===== Đề nghị bảo hành dịch vụ (ServiceWarrantyClaim — port 1:1 FrmWarrantyReportDealerSearch/HTCSearch/HTCApproved, TCMotor) =====
    // ===== 🔴 #302 NHÃN TRẠNG THÁI PHIẾU ĐỀ NGHỊ BẢO HÀNH — nguồn LIVE `WarrantyReport.cs:13503` =====
    //   `SENT` Chờ xem xét · `PEND` Chưa gửi · `CONF` Chờ duyệt · `ACCE` Chấp thuận B.H · `REJ` Không duyệt
    //   `REVERT` HTC Hoàn trả.  **KHÔNG có nhánh `else`** ⇒ mã lạ cho ra nhãn NULL (ô trống), không gộp.
    //   ⚠️ `PEND` nghĩa là **"Chưa gửi"**, KHÔNG phải "đang chờ xử lý" — dễ dịch ngược nghĩa.
    // ===== 🔴 #394 HAI BỘ NHÃN cho CÙNG SÁU trạng thái bảo hành (`FrmWarrantyReportHTCApproved`) =====
    // Màn duyệt BCBH của HTC là một **hộp thoại**: nó KHÔNG gọi service nào, chỉ dựng bảng trạng thái
    // rồi trả về form cha qua `frmWarrantyReportHTCSeach.UpdateRowStatus(...)` — nên phần port được
    // của nó là **BẢNG MÃ + luật nhập liệu**, không phải một endpoint ghi.
    //
    // 🔴 Hằng trong `Constants.cs:294` là **NHÃN TIẾNG VIỆT**, không phải mã. Và có **TÁM** hằng cho
    //   **SÁU** trạng thái, vì hai trạng thái có **hai cách gọi khác nhau**:
    //     `VAULE_WARR_REJECT`     = *"Không chấp nhận B.H"*   ⟷ `VAULE_WARR_REJECTBiz` = *"Không duyệt"*
    //     `VAULE_WARR_REVERT`     = *"HTC hoàn trả Đại lý"*   ⟷ `VAULE_WARR_REVERTBiz` = *"HTC Hoàn trả"*
    //   ⇒ Bản đồ cũ của MiniHTC dùng nhãn **Biz** cho cả hai, nên **màn duyệt hiển thị sai chữ** so với
    //     nguồn. Không chọn một bên: giữ **CẢ HAI**, tách theo màn (cùng mẫu `…ByScreen` của #264).
    // ⚠️ Trong chính hộp thoại này, phần lớn guard nhập liệu **đã bị comment** — chỉ còn **một** guard sống
    //   (bắt buộc chọn dòng trước khi duyệt, `:904`). Đừng port các dòng đã comment.
    internal static readonly Dictionary<string, Dictionary<string, string>> warrantyClaimStatusNamesByScreen = new Dictionary<string, Dictionary<string, string>>
    {
        // Bộ nhãn NGHIỆP VỤ (mặc định) — dùng ở danh sách/báo cáo.
        ["biz"] = new()
        {
            ["Sent"] = "Chờ xem xét", ["Pending"] = "Chưa gửi", ["Confirmed"] = "Chờ duyệt",
            ["Accepted"] = "Chấp thuận B.H", ["Rejected"] = "Không duyệt", ["Reverted"] = "HTC Hoàn trả",
        },
        // Bộ nhãn của MÀN DUYỆT (hộp thoại HTC) — hai ô cuối khác chữ.
        ["approve"] = new()
        {
            ["Sent"] = "Chờ xem xét", ["Pending"] = "Chưa gửi", ["Confirmed"] = "Chờ duyệt",
            ["Accepted"] = "Chấp thuận B.H",
            ["Rejected"] = "Không chấp nhận B.H",
            ["Reverted"] = "HTC hoàn trả Đại lý",
        },
    };

    internal static readonly Dictionary<string, string> warrantyClaimStatusNames = warrantyClaimStatusNamesByScreen["biz"];


    // 🔴 TRỤC TRẠNG THÁI THỨ HAI của đề nghị bảo hành: đồng bộ sang API hãng HMC (TConst.HMCApiStatus).
    // ĐỘC LẬP với luồng duyệt nội bộ (/action) — port cũ thiếu hẳn trục này.
    internal static readonly Dictionary<string, string> hmcApiStatusNames = new Dictionary<string, string>
    {
        ["P"] = "Chờ gửi HMC",
        ["A"] = "Gửi thành công",
        ["R"] = "Gửi lỗi",
    };


    /// <summary>
    /// Đổi số lần gửi lại thành chữ cái theo nguồn (`CUtils.SoSangChuCai`): 1→A, 2→B, …
    /// Dùng cho số serial claim khi đẩy lại sang HMC.
    ///
    /// 🔴 #270 VÁ LỖI PARITY. Nguồn thật (`TERP.Utils/Utils.cs:337` — hàm này **CHỈ CÓ TRÊN MÁY 150**,
    /// laptop không có nên lượt port trước phải suy đoán):
    /// <code>if (so &lt; 1 || so &gt; 26) return ""; return ((char)(so + 96)).ToString();</code>
    /// ⇒ **quá 26 thì trả CHUỖI RỖNG**, KHÔNG cuộn vòng về "A". Bản port cũ dùng `% 26` nên lần gửi thứ 27
    /// lại ra "A", **trùng số serial với lần thứ 2** — hai claim khác nhau cùng một `clmNoSrl` ở phía HMC.
    /// (Nguồn trả chữ THƯỜNG, chỗ gọi mới `.ToUpper()`; port trả sẵn chữ hoa — cùng kết quả.)
    /// </summary>
    internal static string ResendSuffixLetter(int resendCount)
    {
        if (resendCount < 1 || resendCount > 26) return "";
        return ((char)('A' + resendCount - 1)).ToString();
    }


    // Chuyển trạng thái theo máy trạng thái duyệt bảo hành (submit/review/approve/reject/revert).
    // ===== 🔴 DÒNG PHỤ TÙNG của đề nghị bảo hành (Ser_ROWarrantyReportPartItems — 1-n, port cũ THIẾU HẲN) =====
    // Nguồn: BizCarSv.WarrantyReport.cs:960-1290 (bản máy 150 canonical). Port cũ chỉ có 1 cột PartCode vô hướng.
    internal static readonly Dictionary<string, string> rowPartTypeNames = new Dictionary<string, string>
    {
        ["PTC"] = "Phụ tùng chính",
        ["PTTT"] = "Phụ tùng thay thế",
        ["VTP"] = "Vật tư phụ",
    };


    // ===== NVBH đại lý + duyệt BĐH (DealerSalesMan — port 1:1 FrmMngSalesManApproved/FrmMngSalesManHTC, 2010.HTC/SalesDealer) =====
    internal static readonly string[] smWorkStatuses = new[] { "THUVIEC", "CHINHTHUC", "NGHIVIEC", "CTVIEN" };


    // 🔴 #371 Trạng thái lệnh xuất kho LƯU ĐÚNG MÃ NGUỒN (TblSerInvStockOutOrder.Status*Value — HTCServiceClient DbDefine.cs:1297-1312).
    // Port cũ lưu tên tự đặt (Created/Submitted/…) qua bảng ánh xạ — nay lưu mã; route vẫn NHẬN tên cũ để không vỡ client.
    // ===== 🔴 #263 TRẠNG THÁI THỨ 8 + NHÃN ĐÚNG NGUỒN — `TblSerInvStockOutOrder` =====
    // Bộ mã + nhãn nằm NGAY TRONG lớp hằng `Tbl` (DbDefine.cs:1323-1338, md5 `d373e758` — KHỚP 2 máy),
    // dạng cặp `Status<X>Value` / `Status<X>Text` — phát hiện qua sweep `sweep_tblconst_tail.js` (#261).
    // 🔴 HAI SAI SÓT của port cũ:
    //  1. **Thiếu hẳn mã "8" = `StatusAdjustedValue` / "Đã điều chỉnh"** ⇒ phiếu đã điều chỉnh không biểu diễn được.
    //  2. Nhãn mã "3": port cũ ghi "Từ chối", nguồn ghi **"Đã hủy"** (`StatusRejectedText`).
    // ⚠️ Entity lưu **chuỗi dài** ("Created"…) chứ không phải mã số — giữ nguyên vì đã có bảng ánh xạ này
    //    và dữ liệu cũ đọc được; nhãn/mã nguồn trả qua `/api/stockoutorders/statuses`.
    internal static readonly Dictionary<string, string> stockOutOrderStatusNames = new Dictionary<string, string>
    {
        ["1"] = "Mới tạo", ["2"] = "Đã gửi", ["3"] = "Đã hủy", ["4"] = "Đang chờ",
        ["5"] = "Chấp nhận", ["6"] = "Đã tạo phiếu xuất", ["7"] = "Kết thúc", ["8"] = "Đã điều chỉnh",
    };

    internal static readonly Dictionary<string, string> stockOutOrderLegacyNames = new Dictionary<string, string>
    {
        ["Created"] = "1", ["Submitted"] = "2", ["Rejected"] = "3", ["Waiting"] = "4",
        ["Accepted"] = "5", ["CreateStockOut"] = "6", ["Finished"] = "7", ["Adjusted"] = "8",
    };

    internal static string SooCode(string? v) => (v ?? "").Trim() switch   // tên cũ → mã (static: GET khai báo trước dùng được)
    {
        "Created" => "1", "Submitted" => "2", "Rejected" => "3", "Waiting" => "4",
        "Accepted" => "5", "CreateStockOut" => "6", "Finished" => "7", "Adjusted" => "8", var x => x
    };


    // Nhãn tiếng Việt NGUYÊN VĂN của nguồn (Status<X>Text) — trả kèm để client hiển thị đúng chữ.
    internal static readonly Dictionary<string, string> stockOutOrderStatusTexts = new Dictionary<string, string>
    {
        ["1"] = "Mới tạo", ["2"] = "Đã gửi", ["3"] = "Đã hủy", ["4"] = "Đang chờ",
        ["5"] = "Chấp nhận", ["6"] = "Đã tạo phiếu xuất", ["7"] = "Kết thúc", ["8"] = "Đã điều chỉnh",
    };


    // Bảng chuyển tiếp (theo mã). 5/6/7 là các mốc biz nguồn CHẶN sửa tiếp
    // (CheckStockOutOrderAccepted / …CreateStockOut / …Finished trong BizCarSv.Inventory.StockOut).
    // 🔴 #263 LƯU Ý: "Adjusted" (mã 8) CÓ trong bảng mã nhưng KHÔNG có nhánh chuyển tới.
    //    Lý do: quét toàn `TERP.BizCarSv` + `Views/` chỉ thấy mã 8 ở chỗ **hiển thị** nhãn
    //    (`FrmStockOutOrderSearch.cs:322` map mã→StatusText), **KHÔNG tìm thấy nơi GHI** trạng thái này.
    //    ⇒ giữ mã để ĐỌC được dữ liệu sẵn có, nhưng KHÔNG bịa đường chuyển (luật: không thấy nơi ghi thì không đoán).
    //    Nếu sau này tìm ra hàm đặt mã 8, thêm nhánh vào bảng dưới.
    internal static readonly Dictionary<string, string[]> stockOutOrderTransitions = new Dictionary<string, string[]>
    {
        ["1"] = new[] { "2", "3" },
        ["2"] = new[] { "4", "5", "3" },
        ["4"] = new[] { "5", "3" },
        ["5"] = new[] { "6" },
        ["6"] = new[] { "7" },
        ["7"] = Array.Empty<string>(),
        ["3"] = Array.Empty<string>(),
        ["8"] = Array.Empty<string>(),
    };


    // ===== Master phụ tùng TST (TstPart — port 1:1 FrmTST_Mst_Part, TCMotor DMSCarSv) =====
    // ===== 🔴 #248 KÝ TỰ ĐẶC BIỆT — regex DÙNG CHUNG của nguồn =====
    // Nguồn đặt ở **LỚP CHA** `Views/FrmMdiBase.cs:46-47`:
    //     `static string pattern = "[^a-zA-Z0-9._-]"; public Regex regex = new Regex(pattern);`
    // ⇒ "ký tự đặc biệt" = **mọi ký tự KHÔNG thuộc** [a-z A-Z 0-9 . _ -].
    //   ⚠️ Nghĩa là **khoảng trắng** và **chữ tiếng Việt có dấu** cũng bị coi là ký tự đặc biệt.
    //   ⚠️ Vì regex nằm ở lớp cha nên **mọi màn kế thừa `FrmMdiBase` đều dùng chung** — khi port màn khác
    //      thấy `this.regex.IsMatch(...)` thì đây chính là quy tắc đó.
    // ===== 🔴 #259 CHUẨN HOÁ CHUỖI — `Util.StandardizedString` =====
    // Nguồn `TERP.HTCServiceClient/Common/Util.cs:553` (bản DMSCarSv) / `TERP.HTCClient/Common/Util.cs:597`:
    //     `str = Object.ToString().Trim();`
    //     `while (str.Contains("  ")) str = str.Replace("  ", " ");`
    // ⇒ `Trim()` + **gộp mọi khoảng trắng liên tiếp thành MỘT**.
    // ⚠️ Nguồn chỉ gộp **dấu cách đôi**, KHÔNG đụng tới tab/xuống dòng — giữ đúng, không "chuẩn hoá" thêm.
    // ⚠️ Nguồn chỉ chuẩn hoá ở nhánh **HỢP LỆ** của ô (sau khi qua guard độ dài), không chuẩn hoá trước khi kiểm
    //    ⇒ chuỗi 1001 ký tự có nhiều dấu cách vẫn **bị chặn**, không được rút gọn rồi cho qua.
    internal static string StandardizeText(string? s)
    {
        if (string.IsNullOrEmpty(s)) return s ?? "";
        var str = s.Trim();
        while (str.Contains("  ")) str = str.Replace("  ", " ");
        return str;
    }


    // ===== 🔴 #258 BIỂN SỐ XE — HAI mẫu hợp lệ của nguồn =====
    // `Views/ExcelUtil/FrmImportCustomer.cs:143-149` (md5 `fb5df1f7` — KHỚP 2 máy):
    //     `re1 = ^[1-9]{1}[0-9]{0,1}[A-Z]{1,2}[-]{1}[0-9]{4,5}$`   (biển thường, vd 29A-12345)
    //     `re2 = ^[A-Z]{2}[-]{1}[0-9]{4,5}$`                        (biển 2 chữ, vd NG-1234)
    //     `if (!re1.IsMatch(x) && !re2.IsMatch(x)) ShowMessageBox("Biển số không hợp lệ")`
    // ⇒ hợp lệ khi khớp **MỘT TRONG HAI**; cả hai đều **có anchor** `^…$` (khác regex email ở #251).
    // ⚠️ Mẫu chỉ chấp nhận **CHỮ HOA** và bắt buộc dấu gạch ngang.
    internal static bool IsValidPlateNo(string? s)
    {
        if (string.IsNullOrWhiteSpace(s)) return false;
        var x = s.Trim();
        return System.Text.RegularExpressions.Regex.IsMatch(x, "^[1-9]{1}[0-9]{0,1}[A-Z]{1,2}[-]{1}[0-9]{4,5}$")
            || System.Text.RegularExpressions.Regex.IsMatch(x, "^[A-Z]{2}[-]{1}[0-9]{4,5}$");
    }


    // ===== 🔴 #255 QUY TẮC "KÝ TỰ ĐẶC BIỆT" THỨ HAI — `StringUtils.ValidateSpecialCharacter` =====
    // Nguồn `CommonUtils/CommonUtils.cs:496-503` (md5 `5de6e9b7` — KHỚP 2 máy):
    //     `const string specialChars = @"()";`
    //     `if (str.Contains(Environment.NewLine) || str.Contains("\n")) return true;`
    //     `return str.Count(ch => specialChars.Contains(ch)) >= 1;`
    // ⇒ CHỈ cấm **dấu ngoặc tròn** và **xuống dòng**. Chữ tiếng Việt, khoảng trắng, mọi ký tự khác đều
    //   **CHO PHÉP** — hợp lý vì nó dùng cho TÊN và ĐỊA CHỈ, không phải cho MÃ.
    // 🔴 KHÁC HẲN `HasSpecialChar` (regex lớp cha `[^a-zA-Z0-9._-]`) dù tên gọi na ná. Hai quy tắc song song;
    //   dùng nhầm ⇒ hoặc chặn sạch tên tiếng Việt, hoặc để lọt dấu ngoặc.
    internal static bool HasParenOrNewline(string? s) =>
        !string.IsNullOrEmpty(s) && (s.Contains('\n') || s.Contains('\r') || s.Contains('(') || s.Contains(')'));


    // 🔴 #249: phải là LOCAL FUNCTION, không phải biến cục bộ — nhiều endpoint dùng nó nằm **TRƯỚC** chỗ này
    //    trong Program.cs (vd `/api/deliverylocations` ở đầu file). Local function gọi trước khi khai đều được;
    //    biến cục bộ thì không (và `static readonly` field thì CS0106 — xem #248).
    internal static bool HasSpecialChar(string? s) =>
        !string.IsNullOrEmpty(s) && System.Text.RegularExpressions.Regex.IsMatch(s, "[^a-zA-Z0-9._-]");


    // ===== Huỷ / phục hồi xe hàng loạt (CarActiveStatus — port 1:1 FrmCapNhatTTHuyXe, 2010.HTC Views/Sales) ===== #4631
    // TWIN đã trace: SalesService.Car_Car_UpdSpecial_HuyXe / _PhucHoi
    //   → biz Car_Car_UpdSpecial_HuyXeX (Biz.HTC.WH.cs:60697) / Car_Car_UpdSpecial_PhucHoiX (:60485) — re-verify khớp.
    // Form nhập Excel đúng MỘT cột mã xe (header dòng 2), rồi bấm "Hủy xe" hoặc "Active xe" cho cả lô.

    /// <summary>Chuẩn hoá + kiểm danh sách mã xe của lô: bắt buộc nhập, không trùng (đúng thứ tự kiểm của form).</summary>
    internal static (List<string>? CarIds, string? Error) NormalizeCarIdBatch(List<string>? rawCarIds)
    {
        var lines = rawCarIds ?? new List<string>();
        if (lines.Count == 0) return (null, "Lưới dữ liệu xe trống!");
        var carIds = new List<string>();
        foreach (var raw in lines)
        {
            var carId = (raw ?? "").Trim();
            if (carId.Length == 0) return (null, "Mã xe bắt buộc nhập!");
            if (carIds.Contains(carId, StringComparer.OrdinalIgnoreCase))
                return (null, $"Xe '{carId}' bị lặp!");
            carIds.Add(carId);
        }
        return (carIds, null);
    }


    // ===== #190 Xe chạy thử: `Car_TestCar_Finished` + `Car_TestCarDtl_Cancel`/`_Reject` + GUARD HẬU-GHI =====
    // Nguồn: `TERP.BizHTC/BizHTC.Car.cs` (csproj) — `_SaveX`(5710) · `_ApproveX`(6384) · `_FinishedX`(6762)
    //   · `Dtl_CancelX`(7215) · `Dtl_RejectX`(7677); helper `mycheck_Car_TestCar_CarId`(4947).
    // BƯỚC 3B: md5 CẢ FILE `961695a5` KHỚP 2 máy. Đã liệt kê ranh giới hàm trước khi đọc.
    // 🔴 TWIN: cụm `Car_TestCar_*` **CHỈ có ở WS 64-bit**; WS 32-bit **không có hàm nào**.
    //
    // 🔴 Cách tìm ra: biến luật `C0-ducentesimusseptuagesimus` (#189, guard hậu-ghi) thành phép quét —
    //    `grep "Port check\|PostCheck"` toàn biz. Khối *"Port check: 1 CarId chỉ thuộc 1 đề nghị đăng ký
    //    lái thử trạng thái chi tiết P/A"* xuất hiện ở **CẢ NĂM** hàm của cụm này.
    //
    // 🔴 GUARD HẬU-GHI (`mycheck_Car_TestCar_CarId`, 4947): sau khi lưu, nguồn gom các `CarId` của phiếu
    //    rồi đếm trên **toàn bảng** `Car_TestCarDtl` những dòng `TestCarStatusDtl in ('P','A')`;
    //    `CountCarId > 1` ⇒ ném `mycheck_Car_TestCar_CarId_InvalidCarId`.
    //    ⇒ Một xe chỉ được nằm trong ĐÚNG MỘT đề nghị còn sống. Port cũ **chỉ ghi luật này trong ghi chú
    //    `/statuses`** mà KHÔNG endpoint nào thực thi.
    internal static async Task<IResult?> CheckTestCarCarIdUniqueAsync(AppDbContext db, ITenantContext t, long testCarId)
    {
        var carIds = await db.CarTestCarDtls
            .Where(x => x.OrgId == t.OrgId && x.TestCarId == testCarId)
            .Select(x => x.CarId).ToListAsync();
        if (carIds.Count == 0) return null;
        var dup = await db.CarTestCarDtls
            .Where(x => x.OrgId == t.OrgId && carIds.Contains(x.CarId)
                     && (x.TestCarStatusDtl == "P" || x.TestCarStatusDtl == "A"))
            .GroupBy(x => x.CarId)
            .Where(g => g.Count() > 1)
            .Select(g => g.Key).FirstOrDefaultAsync();
        return dup is null ? null
            : Results.BadRequest(new { error = $"Xe {dup} đang nằm trong nhiều hơn một đề nghị chạy thử còn hiệu lực (P/A).", carId = dup });
    }


    internal static string NextBStatementNo(ISet<string> existingToday, string todayPrefix)
    {
        var max = existingToday.Where(x => x.StartsWith(todayPrefix, StringComparison.Ordinal))
            .OrderByDescending(x => x, StringComparer.Ordinal).FirstOrDefault();
        var seq = max is null ? 1 : (int.TryParse(max[todayPrefix.Length..], out var last) ? last + 1 : 1);
        var no = todayPrefix + seq.ToString("0000");
        existingToday.Add(no);
        return no;
    }


    // ===== Loại bảo hành RO (ROWarrantyType — port 1:1 FrmMstWarrantyTypeMng, TCMotor DMSCarSv/Admin) =====

    /// <summary>
    /// Bốn mã loại ảnh bị LOẠI khỏi chuỗi hiển thị trên lưới nguồn (FrmMstWarrantyTypeMng).
    /// Chúng vẫn tồn tại trong bảng chi tiết — chỉ không hiện lên cột tóm tắt.
    /// </summary>
    internal static readonly string[] warrantyPhotoTypesHiddenOnGrid = { "KHAC", "PXK", "MPTC", "MPTM" };


    /// <summary>
    /// Dựng chuỗi tóm tắt "loại ảnh bắt buộc" đúng như lưới nguồn:
    /// nối mã bằng ", ", bỏ 4 mã ẩn, và BỎ QUA hẳn cặp loại "TC" + chi tiết "R" (bảo hành thiện chí)
    /// — nguồn `continue` trước khi tính nên ô này để trống.
    /// </summary>
    internal static string BuildWarrantyPhotoTypeDisplay(string typeCode, string typeDtlCode, IEnumerable<string> photoCodes)
    {
        if (typeCode == "TC" && typeDtlCode == "R") return "";
        var visibleCodes = photoCodes
            .Where(code => !string.IsNullOrWhiteSpace(code))
            .Select(code => code.Trim().ToUpperInvariant())
            .Where(code => !warrantyPhotoTypesHiddenOnGrid.Contains(code));
        return string.Join(", ", visibleCodes);
    }


    // ===== Phân công công đoạn sửa chữa theo RO (SerAssignmentWork header-detail — port 1:1 FrmSer_AssignmentWork, TCMotor DMSCarSv/Services) =====
    // ===== #405 Ser_AssignmentWork bảng RỘNG (1:1 nguồn) — bộ truy cập cột theo mã công đoạn =====
    internal static (string? Cav, DateTime? PS, DateTime? PF, DateTime? AS, DateTime? AF) SawStage(SerAssignmentWork h, string sc) => sc switch
    {
            "SCC" => (h.SCCCavityID, h.SCCPlanStartDTime, h.SCCPlanFinishDTime, h.SCCActualStartDTime, h.SCCActualFinishDTime),
            "SCD" => (h.SCDCavityID, h.SCDPlanStartDTime, h.SCDPlanFinishDTime, h.SCDActualStartDTime, h.SCDActualFinishDTime),
            "SCN" => (h.SCNCavityID, h.SCNPlanStartDTime, h.SCNPlanFinishDTime, h.SCNActualStartDTime, h.SCNActualFinishDTime),
            "SCS" => (h.SCSCavityID, h.SCSPlanStartDTime, h.SCSPlanFinishDTime, h.SCSActualStartDTime, h.SCSActualFinishDTime),
            "SCDB" => (h.SCDBCavityID, h.SCDBPlanStartDTime, h.SCDBPlanFinishDTime, h.SCDBActualStartDTime, h.SCDBActualFinishDTime),
            "SCLR" => (h.SCLRCavityID, h.SCLRPlanStartDTime, h.SCLRPlanFinishDTime, h.SCLRActualStartDTime, h.SCLRActualFinishDTime),
            "SCKSC" => (h.SCKSCCavityID, h.SCKSCPlanStartDTime, h.SCKSCPlanFinishDTime, h.SCKSCActualStartDTime, h.SCKSCActualFinishDTime),
        _ => (null, null, null, null, null)
    };

    // Ghi kế hoạch: nguồn CHỈ ghi khi tham số KHÁC RỖNG (`if (!StringUtils.IsEmpty(x)) row[x] = x`) ⇒ rỗng giữ giá trị cũ.
    internal static void SawSetPlan(SerAssignmentWork h, string sc, string? cav, DateTime? ps, DateTime? pf)
    {
        switch (sc)
        {
            case "SCC": if (cav != null) h.SCCCavityID = cav; if (ps.HasValue) h.SCCPlanStartDTime = ps; if (pf.HasValue) h.SCCPlanFinishDTime = pf; break;
            case "SCD": if (cav != null) h.SCDCavityID = cav; if (ps.HasValue) h.SCDPlanStartDTime = ps; if (pf.HasValue) h.SCDPlanFinishDTime = pf; break;
            case "SCN": if (cav != null) h.SCNCavityID = cav; if (ps.HasValue) h.SCNPlanStartDTime = ps; if (pf.HasValue) h.SCNPlanFinishDTime = pf; break;
            case "SCS": if (cav != null) h.SCSCavityID = cav; if (ps.HasValue) h.SCSPlanStartDTime = ps; if (pf.HasValue) h.SCSPlanFinishDTime = pf; break;
            case "SCDB": if (cav != null) h.SCDBCavityID = cav; if (ps.HasValue) h.SCDBPlanStartDTime = ps; if (pf.HasValue) h.SCDBPlanFinishDTime = pf; break;
            case "SCLR": if (cav != null) h.SCLRCavityID = cav; if (ps.HasValue) h.SCLRPlanStartDTime = ps; if (pf.HasValue) h.SCLRPlanFinishDTime = pf; break;
            case "SCKSC": if (cav != null) h.SCKSCCavityID = cav; if (ps.HasValue) h.SCKSCPlanStartDTime = ps; if (pf.HasValue) h.SCKSCPlanFinishDTime = pf; break;
        }
    }

    internal static void SawSetActual(SerAssignmentWork h, string sc, DateTime? a, DateTime? f)
    {
        switch (sc)
        {
            case "SCC": if (a.HasValue) h.SCCActualStartDTime = a; if (f.HasValue) h.SCCActualFinishDTime = f; break;
            case "SCD": if (a.HasValue) h.SCDActualStartDTime = a; if (f.HasValue) h.SCDActualFinishDTime = f; break;
            case "SCN": if (a.HasValue) h.SCNActualStartDTime = a; if (f.HasValue) h.SCNActualFinishDTime = f; break;
            case "SCS": if (a.HasValue) h.SCSActualStartDTime = a; if (f.HasValue) h.SCSActualFinishDTime = f; break;
            case "SCDB": if (a.HasValue) h.SCDBActualStartDTime = a; if (f.HasValue) h.SCDBActualFinishDTime = f; break;
            case "SCLR": if (a.HasValue) h.SCLRActualStartDTime = a; if (f.HasValue) h.SCLRActualFinishDTime = f; break;
            case "SCKSC": if (a.HasValue) h.SCKSCActualStartDTime = a; if (f.HasValue) h.SCKSCActualFinishDTime = f; break;
        }
    }

    // Guard `MyCheck(Update)_SerAssignmentWork_PlanDateTime_Cavity_20211007` (BizCarSv.AssignmentOfWork.cs:2621/2857):
    //   có phân công KHÁC (bản Update loại `t.ROID != @strROID`; bản Create không loại) mà ở BẤT KỲ công đoạn nào cùng khoang
    //   và khung kế hoạch cũ CHỨA HẲN mốc bắt đầu MỚI hoặc mốc kết thúc MỚI (so sánh NGHIÊM `<`/`>`) ⇒ lỗi.
    //   🔴 Ghi nhận nguồn: KHÔNG bắt trường hợp khung MỚI bao trọn khung cũ, và trùng đúng mốc không tính — port nguyên.
    //   Khoang/mốc rỗng: nguồn không bao giờ lưu khoang rỗng (chỉ gán khi khác rỗng) và so sánh với '' luôn sai ⇒ bỏ qua.
    internal static string? SawPlanConflict(List<SerAssignmentWork> others, string? cav, DateTime? ps, DateTime? pf)
    {
        if (string.IsNullOrEmpty(cav)) return null;
        foreach (var o in others)
            foreach (var sc in new[] { "SCC", "SCD", "SCN", "SCS", "SCDB", "SCLR", "SCKSC" })
            {
                var s = SawStage(o, sc);
                if (s.Cav != cav || s.PS is null || s.PF is null) continue;
                if ((ps.HasValue && s.PS < ps && s.PF > ps) || (pf.HasValue && s.PS < pf && s.PF > pf)) return o.RONo;
            }
        return null;
    }


    internal static readonly string[] assignmentWorkStages = new[] { "SCC", "SCD", "SCDB", "SCKSC", "SCLR", "SCN", "SCS" };


    // Ký tự bị cấm trong mã công việc và mã model (nguồn kiểm bằng 4 lần Contains).
    internal static readonly string[] warrantyWorkForbiddenChars = { "@", "#", "$", "%" };


    /// <summary>
    /// Kiểm một dòng hạng mục công bảo hành — giữ NGUYÊN VĂN và ĐÚNG THỨ TỰ 11 luật của
    /// FrmMstWarrantyWorkMng. Chú ý ngưỡng BẤT ĐỐI XỨNG: giờ định mức và giá định mức phải &gt; 0,
    /// còn giá bán và thuế chỉ cần &gt;= 0.
    /// </summary>
    internal static string? ValidateWarrantyWorkLine(
        string? workCode, string? workName, string? modelCode,
        decimal rateHour, decimal ratePrice, decimal price, decimal vat, string? flagActive)
    {
        var code = (workCode ?? "").Trim();
        if (code.Length == 0) return "Mã công việc không được bỏ trống!";
        if (warrantyWorkForbiddenChars.Any(code.Contains))
            return "Mã công việc không được chứa ký tự '@'/'#'/'$'/'%'!";

        if (string.IsNullOrWhiteSpace(workName)) return "Tên công việc không được bỏ trống!";

        // Mã model được phép BỎ TRỐNG; chỉ khi có nhập mới kiểm ký tự cấm.
        var model = (modelCode ?? "").Trim();
        if (model.Length > 0 && warrantyWorkForbiddenChars.Any(model.Contains))
            return "Mã model không được chứa ký tự '@'/'#'/'$'/'%'!";

        if (rateHour <= 0) return "Giá trị của Giờ định mức phải lớn hơn 0!";
        if (ratePrice <= 0) return "Giá trị của Giá định mức phải lớn hơn 0!";
        if (price < 0) return "Giá trị của Giá bán phải lớn hơn hoặc bằng 0!";
        if (vat < 0) return "Giá trị của Thuế phải lớn hơn hoặc bằng 0!";

        var flag = (flagActive ?? "").Trim();
        if (flag.Length > 0 && flag != "0" && flag != "1") return "Trạng thái chỉ có thể là 0 hoặc 1!";
        return null;
    }


    // #752 Bảng mã trạng thái của `DMSWROGet` — sáu nhóm, có `else` nên mã lạ KHÔNG bị nuốt dòng.
    // #1213 SUA BUG THAT: ham nay duoc goi voi RepairOrder.Status (chuoi tieng Anh Mini luu, xem `_roFlow`/
    // `roStatusSourceCodes`), khong phai ma nguon tho — cac case cu ("CRE"/"PRT"/... ) khong bao gio khop,
    // moi RO deu roi vao "Khong xac dinh".
    internal static string DmsWroStatusLabel(string? st) => (st ?? "") switch
    {
        "Created" or "PrintedQuote" or "HasRO" => "Chờ sửa",
        "InGarage" => "Đang sửa",
        "Repaired" or "Paid" => "Sửa xong",
        "Finished" => "Đã giao xe",
        "Rejected" => "Lệnh hủy",
        "Wait4Part" or "HasPart" or "NotResponding" => "Hủy, Hẹn lại",
        _ => "Không xác định",
    };


    // 🔴 #335 Trạng thái lịch hẹn theo ĐÚNG mã LƯU của nguồn (`Ser_App.AppStatus` = "1".."5").
    //   Port cũ map theo hằng `TConst.Ser_App` (CREA/CONF/ACCE/REJ) — hằng đó KHÔNG được dùng để ghi (grep toàn
    //   TERP.BizCarSv: mọi chỗ gán AppStatus đều là chuỗi số; FrmAppList lọc `IN (1,2,3,4,5)`).
    // ===== 🔴 #285 ĐÍNH CHÍNH MÃ TRẠNG THÁI LỊCH HẸN: là SỐ "1".."4", KHÔNG phải CREA/CONF/ACCE/REJ =====
    // Lượt trước lấy mã từ lớp hằng `TConst.Ser_App` (`Create="CREA"` · `Confirm="CONF"` · `Accept="ACCE"` ·
    //   `Reject="REJ"`). Kiểm lại bằng BA nguồn bằng chứng thì lớp hằng đó **SAI/CHẾT**:
    //   1. **GHI**: `dt_Ser_App.Rows[0]["AppStatus"] = "1";` — ghi thẳng CHỮ SỐ
    //      (`BizCarSv.TVO.cs:1697` và `:2410`).
    //   2. **ĐỌC/LỌC**: `"AppStatus", "=", "1"` trong tham số truy vấn (`BizCarSv.Tab.cs:5131`, `TVO.cs:2509`).
    //   3. **HIỂN THỊ**: `case ro.AppStatus when '1' then N'Mới tạo' when '2' then N'Xác nhận'`
    //      `when '3' then N'Tiếp nhận' when '4' then N'Hủy' end as StatusName`
    //      (`BizCarSv.Appointment.cs:1497-1502`, hàm `Ser_App_GetStatusList` — lặp lại ở 4 chỗ).
    //   4. Grep TOÀN CÂY (đã loại file chết): `TConst.Ser_App.Create/Confirm/Accept/Reject` **KHÔNG được dùng
    //      ở BẤT KỲ ĐÂU** ⇒ lớp hằng CHẾT, chỉ còn là tài liệu sai.
    // ⇒ Giữ tên trạng thái nội bộ của port, nhưng **mã nguồn ánh xạ về CHỮ SỐ**, và bổ sung **NHÃN hiển thị**.
    internal static readonly Dictionary<string, string> appointmentStatusSourceCodes = new Dictionary<string, string>
    {
        ["1"] = "Mới tạo",
        ["2"] = "Xác nhận",
        ["3"] = "Tiếp nhận",
        ["4"] = "Hủy",
        ["5"] = "Đã liên hệ và chưa xác nhận",   // ← port cũ THIẾU (FrmAppList chkDaLH / FrmQuotationApp btnDaLHChuaXN)
    };


    // 🔴 #335 Biz `Ser_App_UpdateStatus` (BizCarSv.Appointment.cs:1812) KHÔNG kiểm chuyển tiếp — luật thật nằm ở UI:
    //   FrmQuotationApp.cs:1066-1115 bật/tắt nút theo AppStatus (Confirm→"2", Cancel→"4", DaLHChuaXN→"5"),
    //   "3" chỉ đặt khi TẠO RO từ báo giá (FrmQuotation.cs:2647/2696) và nút CreateRO chỉ bật ở "2"/"3".
    //   ⇒ Bảng dưới = đúng tập nút được BẬT ở từng trạng thái. Lưu ý: "4" Hủy KHÔNG phải trạng thái cuối
    //   (nguồn vẫn bật Xác nhận + Đã liên hệ) — port cũ coi Hủy là cuối là sai.
    // Nhãn hiển thị nguyên văn nguồn. Nguồn **KHÔNG có nhánh ELSE** ⇒ mã lạ cho ra NULL, không phải chuỗi rỗng.
    // ===== 🔴 #289 BỔ SUNG mã trạng thái lịch hẹn thứ NĂM + bảng nhãn theo MÀN + từ vựng ĐỐI TÁC =====
    // 🆕 Tìm ra bằng sweep `_audit/sweep_label_divergence.js` (gom mọi khối `CASE … then N'…'` rồi nhóm theo
    //   CỘT được switch): trên `TERP.BizCarSv` có **118 khối nhãn / 12 cột**, trong đó **4 cột PHÂN KỲ**.
    //   Cột `AppStatus` có **BA** bộ nhãn khác nhau — #285 mới port một bộ.
    //
    // ✅ TRACE TWIN: **CẢ HAI** hàm đều LIVE, là hai `[WebMethod]` riêng:
    //   • `Ser_App_GetStatusList` (`Appointment.cs:1418`)            → 4 mã (1..4)
    //   • `Ser_App_GetStatusList01_New20201230` (`ZTemp.cs:26252`)   → **5 mã**, thêm
    //     `when '5' then N'Đã liên hệ & Chưa xác nhận'`
    //   ⇒ mã `'5'` là **có thật**, chỉ màn cũ không hiện. Bảng 4 mã của #285 là **THIẾU**.
    //
    // 🔴 Bộ thứ BA là **TỪ VỰNG ĐỐI TÁC**, không phải nhãn cho người dùng:
    //   `BizCarSv.PushToHyundaiMe.cs:315` → `when '2' then N'confirm' when '4' then N'reject'`
    //   — tiếng ANH, và **chỉ ánh xạ 2 trong 5 mã**; ba mã còn lại cho NULL ⇒ hệ Hyundai Me **không nhận**
    //   lịch hẹn ở trạng thái mới tạo / tiếp nhận / đã-liên-hệ. Đây là **hợp đồng dữ liệu ra ngoài**, phải
    //   giữ tách khỏi bảng nhãn hiển thị.
    internal static readonly Dictionary<string, Dictionary<string, string>> appointmentStatusDisplayNamesByScreen = new Dictionary<string, Dictionary<string, string>>
    {
        // Màn danh sách lịch hẹn cũ (Ser_App_GetStatusList) — 4 mã.
        ["applist"] = new()
        {
            ["1"] = "Mới tạo", ["2"] = "Xác nhận", ["3"] = "Tiếp nhận", ["4"] = "Hủy",
        },
        // Màn danh sách lịch hẹn bản 20201230 (Ser_App_GetStatusList01_New20201230) — 5 mã.
        ["applist01"] = new()
        {
            ["1"] = "Mới tạo", ["2"] = "Xác nhận", ["3"] = "Tiếp nhận", ["4"] = "Hủy",
            ["5"] = "Đã liên hệ & Chưa xác nhận",
        },
    };


    // Giữ tên cũ cho chỗ đã dùng: bảng ĐẦY ĐỦ nhất (5 mã) — vì đây là bảng dùng để TRA, không phải để hiển thị
    // theo một màn cụ thể.
    internal static readonly Dictionary<string, string> appointmentStatusDisplayNames = appointmentStatusDisplayNamesByScreen["applist01"];


    // 🔴 Từ vựng ĐẨY SANG HYUNDAI ME (`PushToHyundaiMe.cs:315`) — CHỈ 2/5 mã có giá trị.
    internal static readonly Dictionary<string, string> appointmentStatusHyundaiMe = new Dictionary<string, string>
    {
        ["2"] = "confirm", ["4"] = "reject",
    };


    // ===== 🔴 #444 BẢNG CHUYỂN TIẾP CŨ SAI HAI CHỖ — đọc từ **nút nào được BẬT sau mỗi thao tác** =====
    // Nguồn không khai bảng chuyển tiếp; nó nằm trong các dòng `btnX.Enabled = …` ngay sau khi đổi trạng thái
    // (`FrmQuotationApp.cs:2536/2578/2765`). Đọc đúng ba khối đó:
    //   · Sau **Xác nhận** (→2): `btnConfirm.Enabled = false` ⇒ không xác nhận lại.
    //   · Sau **Huỷ** (→4): `btnConfirm=true · btnSave=true · btnCancel=false · btnDelete=true`
    //     `· btnCreateRO=false · btnDaLHChuaXN=true`
    //     ⇒ 🔴 **HUỶ KHÔNG PHẢI TRẠNG THÁI CUỐI**: huỷ xong vẫn **xác nhận lại được**, vẫn **sửa và lưu được**,
    //       vẫn chuyển sang "đã liên hệ" được. Bảng cũ ghi `["Cancelled"] = rỗng` ⇒ **chặn oan** một luồng
    //       nghiệp vụ có thật (khách huỷ rồi gọi lại đặt tiếp).
    //   · Sau **Đã liên hệ & chưa xác nhận** (→5): `btnConfirm=true · btnDelete=true · btnCancel=true`
    //     `· btnCreateRO=true · btnDaLHChuaXN=false` ⇒ từ 5 đi được sang 2, 4 và tạo lệnh sửa (3).
    //
    // ⚠️ Đây đúng lệ đã ghi trước đây: **`Visible = true` ≠ nút sống** — phải truy `Enabled` theo trạng thái.
    //   Ở màn này bảng chuyển tiếp **chỉ tồn tại dưới dạng các dòng gán `Enabled`**, không ở đâu khác.
    internal static readonly Dictionary<string, string[]> appointmentTransitions = new Dictionary<string, string[]>
    {
        ["1"] = new[] { "2", "4", "5" },
        ["2"] = new[] { "3", "4" },
        ["3"] = Array.Empty<string>(),
        ["4"] = new[] { "2", "5" },
        ["5"] = new[] { "2", "4" },
        ["Done"] = Array.Empty<string>(),   // dữ liệu port cũ — không có ở nguồn
    };


    // ===== 🔴 #290 CẤU HÌNH GỬI EMAIL TỰ ĐỘNG — `Email_ConfigSendAuto` =====
    // Nguồn: `BizCarSv.SendMail.cs:1124 Email_ConfigSendAuto_Create`. Năm `[WebMethod]` sống
    //   (Create · Update · Delete · Get · Cancel — `WSCarSv.asmx.cs:21500-21827`).
    // 🆕 Tìm ra từ hàng đợi #289 (cột `typeemail` có 2 bộ nhãn ⇒ có màn chưa port).
    //
    // 🔴 HAI BỘ NHÃN cho cùng cột `TypeEmail` (luật nhãn-theo-màn #286):
    //   • Màn CẤU HÌNH (`SendMail.cs:1301`): 7 mã `1..7`, mã `3` = **"Mừng sinh nhật"**.
    //   • Màn LỊCH SỬ GỬI (`SendMail.cs:4635`): thêm mã **`0` với nhãn RỖNG** (`then N''`), và mã `3` đổi
    //     thành **"Chúc mừng SN"** (viết tắt cho vừa cột lưới).
    //   ⚠️ Nhãn RỖNG **KHÁC** NULL: mã `0` **có** nhánh, trả về chuỗi rỗng — nghĩa là "chưa phân loại",
    //     một giá trị hợp lệ. Bỏ nhánh này thì mã `0` rơi vào NULL và lẫn với mã lạ.
    internal static readonly Dictionary<string, Dictionary<string, string>> emailTypeNamesByScreen = new Dictionary<string, Dictionary<string, string>>
    {
        // Màn CẤU HÌNH gửi tự động.
        ["config"] = new()
        {
            ["1"] = "Thông báo chiến dịch", ["2"] = "Nhắc bảo dưỡng", ["3"] = "Mừng sinh nhật",
            ["4"] = "Hẹn khách hàng", ["5"] = "Khuyến mại", ["6"] = "Thông báo sửa xong", ["7"] = "Khác",
        },
        // Màn LỊCH SỬ GỬI — có thêm mã 0 (nhãn RỖNG) và viết tắt mã 3.
        ["history"] = new()
        {
            ["0"] = "", ["1"] = "Thông báo chiến dịch", ["2"] = "Nhắc bảo dưỡng", ["3"] = "Chúc mừng SN",
            ["4"] = "Hẹn khách hàng", ["5"] = "Khuyến mại", ["6"] = "Thông báo sửa xong", ["7"] = "Khác",
        },
    };


    // SENDMODE — quyết định ý nghĩa của AutoDate / AutoDay.
    internal static readonly Dictionary<string, string> emailSendModeNames = new Dictionary<string, string>
    {
        ["1"] = "Gửi một lần", ["2"] = "Gửi hàng ngày", ["3"] = "Gửi hàng tuần",
    };


    // ===== 🔴 #287 ĐƠN ĐẶT PHỤ TÙNG GỬI NHÀ CUNG CẤP — `Ser_Part_Order` =====
    // ⚠️ **KHÁC HẲN** `Ser_Order_Part` (đơn TST, đã port thành `OrderPart` ở #234): hai bảng tên **đảo chữ**
    //   của nhau, khác bộ mã trạng thái, khác nghiệp vụ. BƯỚC 2 xác nhận MiniHTC chưa có bảng này.
    //
    // ✅ TRACE TWIN — bốn bản `Ser_Part_OrderGet*`: `_old` (:1608) · bản trần (:1886) · **`_StatusList01` (:2169)**
    //   · `_StatusList` (:2466). WS `WSCarSv.asmx.cs:23686` gọi **`_StatusList`** ⇒ ba bản kia CHẾT.
    //   ⚠️ Bẫy: `_StatusList01` **trông mới hơn** (có hậu tố `01`) và có bộ mã CHỮ đầy đủ
    //   (`CREA/CONF/REJ/FINS/CANC`) — nhưng **KHÔNG được gọi**. Port theo nó là port bộ mã không tồn tại.
    //
    // 🔴 BỘ MÃ TRỘN SỐ + CHỮ trong CÙNG MỘT CỘT (`PartOrder.cs:2614-2623`, bản LIVE):
    //     `'1'` → "Mới tạo" · **`'CONF'`** → "Xác nhận" · `'2'` → "Hàng đang về" · `'3'` → "Hoàn thành"
    //   Chỉ **một** mã chữ xen giữa ba mã số ⇒ dấu vết một đợt đổi sang mã chữ **làm DỞ DANG**.
    //   ⚠️ Nguồn **KHÔNG có nhánh ELSE** ⇒ mã lạ cho **NULL**, không phải chuỗi rỗng. Giữ nguyên.
    //
    // 🔴 TRẠNG THÁI GIAO HÀNG là **TÍNH RA**, không lưu cột — bản `_old` (:1712) và `_StatusList01` (:2294):
    //     `SumDeliveryQuantity <= 0 hoặc NULL`   → "Mới tạo"
    //     `SumDeliveryQuantity <  SumQuantity`   → "Hàng đang về"
    //     `SumDeliveryQuantity >= SumQuantity`   → "Hoàn thành"
    //   ⚠️ Đúng ba nhãn này về sau được **materialize** thành mã `'1'/'2'/'3'` của cột `Status` ở bản LIVE.
    //   ⇒ endpoint trả CẢ HAI: `status` (cột) và `deliveryStatus` (tính lại từ SL) để đối soát lệch.
    // ===== 🔴🔴 #611 DIFF `Ser_Part_OrderGet_old` (`:1608`) vs `Ser_Part_OrderGet` (`:1886`) — BẢN LIVE **BỎ** CỘT =====
    // TRACE WS: **mọi** cổng (`WSCarSv.asmx.cs:23630`, `TERP.WSCarSv/App_Code/WSCarSv.cs:32021`, hai file WS cũ)
    //   đều gọi `Ser_Part_OrderGet` ⇒ bản `_old` **chết**. DIFF hai chuỗi SQL (luật #414) ra **ba** khác biệt thật:
    //
    // 🔴🔴 **BẢN LIVE BỎ HẲN CỘT TRẠNG THÁI GIAO HÀNG** — bản `_old` có, bản mới **không**:
    //     `case when tsi.SumDeliveryQuantity <= 0 or tsi.SumDeliveryQuantity is null then N'0'`
    //     `     when tsi.SumDeliveryQuantity <  tsi.SumQuantity then N'1'`
    //     `     when tsi.SumDeliveryQuantity >= tsi.SumQuantity then N'2' end`
    //   ⇒ Chỉ báo *"đã giao một phần / đã đủ"* **biến mất** khỏi màn danh sách đơn hàng ở bản đang chạy.
    //   📌 Khớp với ghi chú #298: ba nhãn này **về sau được materialize** thành mã `'1'/'2'/'3'` của cột `Status`.
    //     ⇒ Bỏ cột tính-ra là **có chủ đích**, nhưng hệ quả: giá trị **tính lại từ số lượng** và giá trị **lưu ở**
    //     **cột `Status`** giờ **không còn được đối chiếu ở đâu** — mà `Status` thì bị #608 cho phép ghi **bất kỳ
    //     chuỗi nào** và chỉ ghi **một DB**. Ba phát hiện ghép lại: **không còn cách nào phát hiện lệch**.
    //   ⇒ MiniHTC giữ **cả hai** (`status` cột + `deliveryStatus` tính lại) đúng như đã làm ở #298 — nay có thêm
    //     lý do: đó là **đường duy nhất** để đối soát.
    // 🔴 **`Sys_user` ĐỔI SANG CROSS-DB**: bản `_old` `INNER JOIN Sys_user suser with(nolock)`;
    //   bản LIVE `INNER JOIN **[@strDBName_CommonCenter].[dbo]**.Sys_user suser with(nolock)`.
    //   ⇒ Cùng kiểu chuyển như #581 (bản tin theo VIN). Vẫn là **INNER** ⇒ đơn có `UserCreate` không tồn tại
    //     trong bảng người dùng **trung tâm** thì **mất khỏi danh sách** (#410) — nay phạm vi mất rộng hơn vì
    //     bảng đối chiếu nằm ở DB khác.
    // ⚠️ Bản LIVE **bỏ gợi ý khoá** `--//[mylock]` ở `FROM Ser_Part_Order si` (bản `_old` có). Theo quy ước nhà,
    //   mọi bảng trong SQL phải mang dấu này ⇒ bản mới **lệch chuẩn**, và công cụ nào quét theo dấu đó sẽ **bỏ sót**
    //   bảng này.
    internal static readonly Dictionary<string, string> supplierPartOrderStatusNames = new Dictionary<string, string>
    {
        ["1"] = "Mới tạo", ["CONF"] = "Xác nhận", ["2"] = "Hàng đang về", ["3"] = "Hoàn thành",
    };


    // #611: nhãn trạng thái GIAO HÀNG (tính từ số lượng) — bản `_old` có, bản LIVE bỏ. MiniHTC giữ để đối soát.
    internal static readonly Dictionary<string, string> supplierPartOrderDeliveryStatusNames = new Dictionary<string, string>
    {
        ["0"] = "Mới tạo", ["1"] = "Hàng đang về", ["2"] = "Hoàn thành",
    };


    // Upsert theo số thông báo (số trống = auto-gen).
    // TWIN đã trace: WS gọi `Blt_BulletinCreate_20210224` / `Blt_BulletinUpdate_20210224`
    // (KHÔNG phải Blt_BulletinCreate / Blt_BulletinUpdate trần — có tới 4 phiên bản trong biz).
    // ===== 🔴🔴 #580 XÁC NHẬN CHÉO #577 QUA `Blt_BulletinUpdate_20210224` — **HÀM SỬA CÓ GHI VIN, HÀM TẠO THÌ KHÔNG** =====
    // WS LIVE `WSCarSv.asmx.cs:26178` gọi `Blt_BulletinUpdate_**20210224**` ⇒ bản trần `:1828` **CHẾT**.
    // 🔴 Bản sống là **VỎ BỌC**: thân nó chỉ kiểm phần mở rộng tệp rồi gọi `UpdateBulletin_20210224(...)`
    //   (`Bulletin.cs:921`) — SQL/ghi dữ liệu nằm **trong hàm con**. Đúng luật *"biz có thể là vỏ bọc, đọc tới
    //   khi THẤY SQL"*; dừng ở hàm ngoài sẽ kết luận "hàm này không ghi gì".
    //
    // 🔴🔴 **BẰNG CHỨNG CHÉO CHO #577**: trong `UpdateBulletin_20210224` **CÓ** ghi bảng VIN:
    //     `_dbMain.SaveData("Btl_Bulletin_VIN", dt_Blt_BulletinDetail);` (và bản WH ngay sau, chép `IDDetail`
    //     lấy từ `select @@Identity`) — trong khi `Blt_BulletinCreate_20210224` **không có dòng nào như vậy**.
    //   ⇒ Không phải tôi đọc sót ở #577: **cùng một cụm, hàm SỬA ghi VIN, hàm TẠO thì không**.
    //   ⇒ Hệ quả nghiệp vụ: **cách duy nhất để một bản tin có VIN là TẠO rồi SỬA lại**. Tạo xong mà không sửa thì
    //     bản tin vĩnh viễn không có xe — và do #576 (`Get` dùng `inner join` bảng VIN) nên **cũng không tra được**.
    // 🔴 **XOÁ HẾT RỒI CHÈN LẠI**: hàm sửa gọi `Blt_BulletinDtlDelete(...)` và `Blt_BulletinDetailDelete(...)`
    //   rồi `foreach` chèn lại từng dòng ⇒ mọi `IDDetail` **đổi số sau mỗi lần sửa**; bất cứ chỗ nào lưu
    //   `IDDetail` làm tham chiếu đều **trỏ sai** sau lần sửa kế tiếp.
    // 🔴 **BA KIỂU XỬ LÝ RỖNG TRONG CÙNG MỘT KHỐI** (lặp lại khuôn #575):
    //   · `Remark`, `IsActive` → rỗng thì **`DBNull` (xoá trắng)**;
    //   · `FileAttachment`, `CreateDate`, `UserCreate`, `DateExpired`, `FileNameAttachment` → rỗng thì **không gán**
    //     — nhưng **vẫn nằm trong** `alColumnEffective` ⇒ **vẫn được ghi** bằng giá trị đọc lên;
    //   · `BulletinNo`, `BulletinNoHMC`, `LogLU*` → gán **vô điều kiện**.
    //   ⚠️ `IsActive` bị xoá trắng ở đây **y hệt** #579 ⇒ sửa bản tin mà không gửi cờ là **bản tin biến mất khỏi
    //     mọi danh sách** (cả nhóm đang hoạt động lẫn nhóm đã ẩn).
    // ⚠️ `Mst_FileTypeUpload_CheckDB(..., strFileTypeCode, TConst.Flag.Yes, ...)` chạy **trước** mọi thứ; khi
    //   `strFileNameAttachment` rỗng thì `strFileTypeCode` là **chuỗi rỗng** và vẫn bị đem đi tra danh mục
    //   phần mở rộng — hành vi phụ thuộc hoàn toàn vào việc danh mục có dòng rỗng hay không.
    //
    // ===== 🔴🔴 #577 `Blt_BulletinCreate_20210224` — **DANH SÁCH VIN ĐƯỢC KIỂM RỒI VỨT ĐI** =====
    // TRACE WS: `WSCarSv.asmx.cs:26130` gọi bản `_20210224` ⇒ bản trần `Bulletin.cs:1214` **CHẾT**.
    //   Bản sống thêm **hai** tham số: `strDateExpired`, `strBulletinNoHMC` (bản chết không có).
    //
    // 🔴🔴 **BẢNG `Btl_Bulletin_VIN` CHỈ ĐƯỢC ĐỌC ĐỂ KIỂM TRÙNG, KHÔNG HỀ ĐƯỢC GHI** — đếm toàn hàm chỉ có
    //   **bốn** lời gọi `SaveData`: `Btl_Bulletin` (Main), `Btl_Bulletin` (WH), `Btl_BulletinDtl` (Main),
    //   `Btl_BulletinDtl` (WH). **Không có lời gọi nào cho `Btl_Bulletin_VIN`**; bảng này chỉ xuất hiện đúng
    //   một lần: `DataTable dtBulletinDetail = dsBulletinDetail.Tables["Btl_Bulletin_VIN"];` rồi vòng lặp
    //   kiểm trùng. ⇒ Client gửi danh sách xe lên, hàm **kiểm trùng xong rồi bỏ**, bản tin tạo ra **không gắn
    //   VIN nào**.
    //   🔴🔴 **GHÉP VỚI #576 THÀNH MỘT CHUỖI HOÀN CHỈNH**: `Blt_Bulletin_Get_OnlyByBulletinID` có
    //     `inner join Btl_Bulletin_VIN` ⇒ **bản tin vừa tạo bằng hàm này KHÔNG BAO GIỜ tra được bằng hàm kia**.
    //     Một bên không ghi con, một bên bắt buộc phải có con — mỗi lỗi nhìn riêng đều "nhỏ", ghép lại là
    //     **tính năng không chạy được từ đầu đến cuối**. Đây là hệ quả chuỗi thứ hai sau #575.
    //   📌 MiniHTC **ghi VIN thật** (khối bên dưới) ⇒ cố ý lệch, nêu cờ `sourceNeverPersistsVinList`.
    // 🔴 **KIỂM TRÙNG BẰNG CHUỖI LỌC `DataTable.Select` NỐI TAY**:
    //     `dtBulletinDetail.Select(string.Format("VinNo='{0}'", row["VinNo"].ToString()))`
    //   · VIN chứa dấu nháy đơn ⇒ **biểu thức lọc hỏng** ⇒ ném lỗi thô, không phải mã lỗi nghiệp vụ.
    //   · Vòng lặp gọi `Select` **cho từng dòng** ⇒ O(n²) trên lô lớn.
    //   · Chỉ kiểm trùng **trong lô gửi lên**; **không** kiểm VIN đã gắn ở bản tin khác trong DB.
    // 🔴 **HAI BẢNG, HAI NGUỒN SCHEMA**: bảng cha lấy `GetSchema(**_dbMain**, "Btl_Bulletin")`, còn bảng chi tiết
    //   lấy `GetSchema(**_dbWH**, "Btl_BulletinDtl")` rồi **cùng một** `DataTable` đó được `SaveData` lên **cả**
    //   `_dbMain` **lẫn** `_dbWH`. ⇒ Nếu schema hai DB lệch (cột chỉ có ở Main), bản ghi ghi xuống Main sẽ
    //   **thiếu cột** — mà không có lỗi nào báo.
    // 🔴 **KHO KHÔNG CÓ FILE ĐÍNH KÈM**: ở nhánh WH, dòng gán nội dung tệp **bị comment**:
    //     `//    dt_Blt_Bulletin_WH.Rows[0]["FileAttachment"] = fAttachment;`
    //   trong khi `FileNameAttachment` **vẫn** được gán ⇒ bản ghi ở kho có **tên tệp** mà **không có tệp**.
    //   Màn nào đọc bản tin từ DB kho sẽ hiện nút tải về **rồi tải ra rỗng**.
    // ⚠️ HẰNG ≠ GIÁ TRỊ: `IsActive = **Constants**.Flag.Active` — lưu ý dùng lớp `Constants` chứ không phải
    //   `TConst` như phần lớn file; mở định nghĩa (`TERP.Constants/Const.Main.cs:28`) thì **giá trị là `"1"`**.
    // ⚠️ Khoá kho chép từ `select @@Identity` + `Convert.ToInt32` — lặp lại đúng lỗi phạm vi/kiểu của #570/#575.
    // ⚪ Âm tính: `BulletinNoHMC` gán **vô điều kiện** trong khi các cột khác có guard rỗng — nhưng phía trên đã
    //   có `if (string.IsNullOrEmpty(strBulletinNoHMC)) throw Blt_Bulletin_InvalidBulletinNoHMC` nên **không lọt**.
    // Logic LƯU bản tin dùng chung cho POST (= `Blt_BulletinCreate_20210224`, chỉ TẠO) và PUT (= `Blt_BulletinUpdate_20210224`, chỉ SỬA).
    // Trước đây POST là UPSERT nên nuốt guard `CheckExistBulletinNo` ⇒ `Blt_BulletinNo_Exist` của nhánh tạo (BizCarSv.Bulletin.cs:1560).
    internal static async Task<IResult> BulletinSave(BulletinDto dto, AppDbContext db, ITenantContext t, string? partnerUserCode, bool createOnly)
    {
        if (string.IsNullOrWhiteSpace(dto.Remark)) return Results.BadRequest(new { error = "Chưa nhập nội dung thông báo." });
        // Biz chặn thiếu số bản tin hãng (Blt_Bulletin_InvalidBulletinNoHMC) — form không có luật này.
        if (string.IsNullOrWhiteSpace(dto.BulletinNoHMC)) return Results.BadRequest(new { error = "Chưa nhập số bản tin HMC!" });
        // #250: `FrmBulletinHTCCreate.cs` và `FrmBulletinHTCModify.cs` đều kiểm `regex.IsMatch(txtBulletinNo.Text)`.
        //   ⚠️ Ô bị kiểm là `BulletinNo` (số bản tin của TA), KHÔNG phải `BulletinNoHMC` (số của hãng).
        if (HasSpecialChar((dto.BulletinNo ?? "").Trim()))
            return Results.BadRequest(new { error = "Số bản tin không được phép chứa các ký tự đặc biệt" });

        var vinLines = dto.Vins ?? new();
        // `Blt_BulletinCreate` (BizCarSv.Bulletin.cs:1399): CheckBulletinDetailEmpty(dtBulletinDetail) ⇒ bảng VIN phải có ít nhất 1 dòng.
        // Trước đây bản tin không có VIN nào vẫn được nhận.
        if (vinLines.Count == 0)
            return Results.BadRequest(new { error = "Danh sách số khung không được để trống!", code = "Blt_Bulletin_DetailEmpty" });
        foreach (var line in vinLines)
        {
            // Nguồn gọi CheckVINEmpty cho từng dòng trước khi ghi.
            if (string.IsNullOrWhiteSpace(line.VinNo)) return Results.BadRequest(new { error = "Số khung không được để trống!", code = "Blt_Bulletin_VinEmpty" });
        }
        // #577: nguồn kiểm trùng bằng dtBulletinDetail.Select("VinNo='…'") nối tay ⇒ VIN có dấu nháy làm hỏng
        //   biểu thức lọc, và là O(n²). Ở đây gom nhóm — cùng kết quả, không dính hai vấn đề trên.
        var duplicatedVin = vinLines
            .GroupBy(v => v.VinNo!.Trim().ToUpperInvariant())
            .FirstOrDefault(g => g.Count() > 1);
        if (duplicatedVin is not null)
            return Results.BadRequest(new { error = $"Số khung '{duplicatedVin.Key}' bị trùng trong danh sách!", code = "Blt_Bulletin_VinNoDuplicate" });
        // #577: nguồn KHÔNG kiểm VIN đã gắn ở bản tin KHÁC — port chỉ ĐẾM để báo, không chặn (giữ hành vi nguồn).
        var vinKeys = vinLines.Select(v => v.VinNo!.Trim().ToUpperInvariant()).ToList();
        var vinAlreadyOnOtherBulletin = vinKeys.Count == 0 ? 0 : await db.BulletinVins
            .CountAsync(x => x.OrgId == t.OrgId && vinKeys.Contains(x.VinNo)
                             && x.BulletinNo != (dto.BulletinNo ?? "").Trim().ToUpper());

        var no = string.IsNullOrWhiteSpace(dto.BulletinNo) ? "BLT" + DateTime.Now.ToString("yyMMddHHmmss") : dto.BulletinNo.Trim().ToUpperInvariant();
        var row = await db.Bulletins.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.BulletinNo == no);
        if (createOnly && row is not null)
            return Results.BadRequest(new { error = "Số bản tin đã tồn tại.", code = "Blt_BulletinNo_Exist", bulletinNo = no });
        if (!createOnly && row is null)
            return Results.NotFound(new { error = "Không tìm thấy bản tin.", bulletinNo = no });
        var updated = row is not null;
        // #1057: Blt_BulletinCreate_20210224 ghi VÔ ĐIỀU KIỆN 4 cột nhật ký lúc TẠO — Update KHÔNG ghi lại.
        if (row is null) { row = new Bulletin { OrgId = t.OrgId, BulletinNo = no,
            CreatedDate = DateTime.Now, CreatedBy = (partnerUserCode ?? "system").Trim(),
            LogLUDateTime = DateTime.Now, LogLUBy = (partnerUserCode ?? "system").Trim() }; db.Bulletins.Add(row); }

        row.BulletinNoHMC = dto.BulletinNoHMC!.Trim();
        row.Remark = dto.Remark;
        row.PartCode = dto.PartCode; row.PartName = dto.PartName;
        row.SerCode = dto.SerCode; row.SerName = dto.SerName;
        row.DateExpired = dto.DateExpired;
        row.FileNameAttachment = dto.FileNameAttachment;
        row.FileAttachment = dto.FileAttachment;   // #377 §12
        row.CreateDate = dto.CreateDate; row.UserCreate = dto.UserCreate;
        row.FlagActive = "1";
        await db.SaveChangesAsync();

        // Hai bảng chi tiết: chỉ thay khi client CÓ gửi lên (không gửi = giữ nguyên).
        if (dto.Details is not null)
        {
            db.BulletinDtls.RemoveRange(db.BulletinDtls.Where(d => d.OrgId == t.OrgId && d.BulletinNo == no));
            foreach (var line in dto.Details)
                db.BulletinDtls.Add(new BulletinDtl
                {
                    OrgId = t.OrgId, BulletinNo = no,
                    SerCode = line.SerCode, SerName = line.SerName,
                    PartCode = line.PartCode, PartName = line.PartName
                });
        }
        if (dto.Vins is not null)
        {
            db.BulletinVins.RemoveRange(db.BulletinVins.Where(v => v.OrgId == t.OrgId && v.BulletinNo == no));
            foreach (var line in vinLines)
                db.BulletinVins.Add(new BulletinVin
                {
                    OrgId = t.OrgId, BulletinNo = no,
                    VinNo = line.VinNo!.Trim().ToUpperInvariant(),
                    DealerCode = line.DealerCode,
                    // Không truyền trạng thái thì mặc định "P" đúng như `isnull(bv.Status,'P')` của nguồn.
                    Status = string.IsNullOrWhiteSpace(line.Status) ? "P" : line.Status!.Trim().ToUpperInvariant()
                });
        }
        await db.SaveChangesAsync();

        return Results.Ok(new
        {
            row.BulletinNo, row.BulletinNoHMC, details = dto.Details?.Count ?? 0, vins = vinLines.Count, updated,
            // ===== #577 =====
            sourceNeverPersistsVinList = "toan ham chi co BON SaveData (Btl_Bulletin x2, Btl_BulletinDtl x2); Btl_Bulletin_VIN chi duoc doc de kiem trung",
            chainedWithGetByIdInnerJoin = "#576 tra ban tin bang inner join Btl_Bulletin_VIN => ban tin tao boi ham nay KHONG BAO GIO tra duoc",
            vinAlreadyOnOtherBulletin,
            sourceDuplicateCheckUsesStringFilter = "dtBulletinDetail.Select(VinNo=quote) noi tay: VIN co dau nhay lam hong bieu thuc loc, va la O(n^2)",
            detailSchemaTakenFromWhButSavedToBoth = "GetSchema(_dbWH, Btl_BulletinDtl) roi SaveData len ca _dbMain lan _dbWH",
            whCopyHasNoFileContent = "dong gan FileAttachment o nhanh WH BI COMMENT trong khi FileNameAttachment van gan => kho co ten tep ma khong co tep",
            isActiveConstantValue = "Constants.Flag.Active = 1 (Const.Main.cs:28)",
            liveBizIsDateSuffixed = "WSCarSv.asmx.cs:26130 goi Blt_BulletinCreate_20210224; ban tran :1214 CHET",
            // ===== #580 =====
            updateFunctionDoesPersistVins = "UpdateBulletin_20210224 (Bulletin.cs:921) CO _dbMain.SaveData(Btl_Bulletin_VIN) + ban WH — xac nhan cheo rang ham TAO thieu that",
            onlyWayToAttachVinsInSource = "tao roi SUA lai; tao xong khong sua thi ban tin vinh vien khong co xe va cung khong tra duoc (#576)",
            updateIsWrapperCallingInnerFunction = "Blt_BulletinUpdate_20210224 chi kiem phan mo rong tep roi goi UpdateBulletin_20210224",
            updateDeletesThenReinsertsDetails = "Blt_BulletinDtlDelete + Blt_BulletinDetailDelete roi chen lai => IDDetail doi so sau moi lan sua",
            updateClearsRemarkAndIsActiveWhenEmpty = "Remark va IsActive rong => DBNull; cac cot khac rong thi khong gan nhung VAN nam trong alColumnEffective",
        });
    }


    // Chuyển trạng thái báo giá: Draft->Sent->Approved (hoặc cancel).
    // 🔴 Bộ trạng thái báo giá phụ tùng theo ĐÚNG nguồn (TConst.Ser_Inv_Quote_Status).
    // Port cũ TỰ CHẾ một luồng gửi/duyệt (Draft→Sent→Approved→Cancelled) — nguồn KHÔNG có khái niệm đó.
    // Nguồn theo dõi báo giá bám theo VÒNG ĐỜI PHIẾU XUẤT sinh ra từ nó:
    internal static readonly Dictionary<string, string> partQuoteStatusSourceCodes = new Dictionary<string, string>
    {
        ["Created"] = "1",        // Mới tạo
        ["Rejected"] = "2",       // Báo giá huỷ
        ["SOOCreated"] = "3",     // Đã tạo phiếu xuất (lệnh xuất kho)
        ["SOIssued"] = "4",       // Đã xuất
        ["SOAdjusted"] = "5",     // Đã điều chỉnh phiếu xuất
        ["SORejected"] = "6",     // Đã huỷ phiếu xuất
    };


    // Ánh xạ giá trị port CŨ → trạng thái nguồn, để dữ liệu đã tạo vẫn đọc được.
    internal static readonly Dictionary<string, string> partQuoteLegacyStatusMap = new Dictionary<string, string>
    {
        ["Draft"] = "Created",
        ["Sent"] = "Created",       // nguồn không có bước "đã gửi" riêng
        ["Approved"] = "SOOCreated",
        ["Cancelled"] = "Rejected",
    };


    // ===== Tham số cấu hình dịch vụ theo đại lý (DealerServiceOption — port 1:1 FrmDealerServiceOptional, TCMotor) =====
    // Catalog SerParamCode: 5 toggle auth + 6 giá trị số (profit rate / đơn giá công).
    internal static readonly (string Code, string Label, string Type, string Default)[] DealerServiceOptCatalog = new (string Code, string Label, string Type, string Default)[]
    {
        ("IsHidenPhoneNumber", "Ẩn số điện thoại KH", "bool", "0"),
        ("IsAuthStockOut", "Duyệt xuất kho phụ tùng", "bool", "0"),
        ("IsAuthInvoice", "Duyệt hóa đơn", "bool", "0"),
        ("IsAuthEditQuotation", "Duyệt sửa báo giá", "bool", "0"),
        ("IsAuthSO", "Duyệt đơn dịch vụ (SO)", "bool", "0"),
        ("PartProfitRate", "Tỉ suất lợi nhuận phụ tùng (%)", "number", "0"),
        ("SerProfitRate", "Tỉ suất lợi nhuận dịch vụ (%)", "number", "0"),
        ("UnitPriceBDN", "Đơn giá công BDN", "number", "0"),
        ("UnitPriceSCC", "Đơn giá công SCC", "number", "0"),
        ("UnitPriceSCD", "Đơn giá công SCD", "number", "0"),
        ("UnitPriceSCS", "Đơn giá công SCS", "number", "0"),
        // 🔴 #337 DANH SÁCH MÃ DẦU NHỚT — nguồn lấy từ web.config (`_strConfig_ListShellCode`) rồi thả
        //   thẳng vào SQL: `smp.PartCode Not in @strListShellCode` / `in @strListShellCode`.
        //   MiniHTC không có web.config theo đại lý ⇒ đưa vào chính kho tham số này (ngăn cách bằng dấu phẩy).
        ("ListShellCode", "Mã phụ tùng tính là dầu nhớt (phẩy ngăn cách)", "text", ""),
    };


    // ===== Loại khách hàng dịch vụ (CustomerType — port 1:1 FrmCusTypeCreate/Search, TCMotor) =====
    internal static readonly string[] _cusPersonTypes = { "Personal", "Organization" };


    // ===== 🔴 GỠ MAP VIN TỰ ĐỘNG — port job `AutoUnMapVin` (2010.HTC Refs/Jobs/DMS.Sale.MapVin.Job) =====
    // Luật: lấy các thiết bị đang map (MapStatus="1"), gọi API GPS theo LÔ 100 IMEI, thiết bị nào API trả về
    // **Address RỖNG** thì coi là **đã bị tháo khỏi xe** ⇒ gỡ map. Mỗi lượt gỡ sinh 1 số lô (GPSUnMapVINNo).
    // ⚠️ MiniHTC không gọi API GPS thật ⇒ nhận kết quả API qua payload; phần "gọi API" là XẤP XỈ CÓ CHỦ ĐÍCH.
    internal const int GpsAutoUnmapPageSize = 100;   // nguồn chia lô đúng 100 IMEI mỗi lần gọi API


    // ===== Số hiệu hóa đơn (InvoiceID — port 1:1 FrmInvoiceID_HTC/HTCLD/TCG, 2010.HTC/Admin/Product) =====
    internal static readonly string[] _invIdTypes = { "HTC", "HTCLD", "TCG" };


    /// <summary>
    /// Kiểm phần đầu (header) của điều khoản thanh toán — giữ NGUYÊN VĂN thứ tự và câu thông báo
    /// của btnSave_Click (FrmNew_Dieu_Khoan_ThanhToan), rồi tới các luật số học của biz Mst_PaymentTerm_Create.
    /// </summary>
    internal static (string? ErrorCode, string? Message) ValidatePaymentTermHeader(PaymentTermDto dto)
    {
        if (dto.EffectiveDateFrom is null) return ("ErrHTC.Mst_PaymentTerm_Create_EffectiveDateFromIsEmpty", "Chưa nhập Ngày XNĐH từ!");
        if (dto.EffectiveDateTo is null) return ("ErrHTC.Mst_PaymentTerm_Create_EffectiveDateToIsEmpty", "Chưa nhập Ngày XNĐH đến!");
        if (dto.DepositPercent is null) return ("ErrHTC.Mst_PaymentTerm_Create_DepositPercentIsEmpty", "Chưa nhập % Cọc!");
        if (dto.GuaranteePercent is null) return ("ErrHTC.Mst_PaymentTerm_Create_GuaranteePercentIsEmpty", "Chưa nhập % Bảo lãnh!");
        if (dto.GuaranteeDays is null) return ("ErrHTC.Mst_PaymentTerm_Create_GuaranteeDaysIsEmpty", "Chưa nhập Chính sách gia hạn thời gian BL (ngày)!");
        if (dto.DepositDutyEndDays is null) return ("ErrHTC.Mst_PaymentTerm_Create_DepositDutyEndDaysIsEmpty", "Chưa nhập Thời hạn TTC!");
        if (dto.GuaranteeEndDays is null) return ("ErrHTC.Mst_PaymentTerm_Create_GuaranteeEndDaysIsEmpty", "Chưa nhập Thời hạn PHBL!");
        if (dto.DepositDealDateDays is null) return ("ErrHTC.Mst_PaymentTerm_Create_DepositDealDateDaysIsEmpty", "Chưa nhập Thời hạn TTC theo Ngày báo bán!");

        // Biz: ngày đến không được nhỏ hơn ngày từ.
        if (dto.EffectiveDateTo < dto.EffectiveDateFrom) return ("ErrHTC.Mst_PaymentTerm_Create_InvalidEffectiveDate", "Ngày XNĐH đến phải >= Ngày XNĐH từ!");

        // Biz chỉ đòi >= 0 cho MỌI số (không có trần 100 cho phần trăm).
        if (dto.DepositPercent < 0) return ("ErrHTC.Mst_PaymentTerm_Create_InvalidDepositPercent", "% Cọc không hợp lệ!");
        if (dto.GuaranteePercent < 0) return ("ErrHTC.Mst_PaymentTerm_Create_InvalidGuaranteePercent", "% Bảo lãnh không hợp lệ!");
        if (dto.GuaranteeDays < 0) return ("ErrHTC.Mst_PaymentTerm_Create_InvalidGuaranteeDays", "Chính sách gia hạn thời gian BL (ngày) không hợp lệ!");
        if (dto.DepositDutyEndDays < 0) return ("ErrHTC.Mst_PaymentTerm_Create_DepositDutyEndDaysInvalid", "Thời hạn TTC không hợp lệ!");
        if (dto.GuaranteeEndDays < 0) return ("ErrHTC.Mst_PaymentTerm_Create_GuaranteeEndDaysInvalid", "Thời hạn PHBL không hợp lệ!");
        if (dto.DepositDealDateDays < 0) return ("ErrHTC.Mst_PaymentTerm_Create_InvalidDepositDealDateDays", "Thời hạn TTC theo Ngày báo bán không hợp lệ!");
        return (null, null);
    }


    /// <summary>Kiểm lưới model/quy cách: bắt buộc có dòng, không trùng CẶP (model, quy cách).</summary>
    internal static (string? ErrorCode, string? Message) ValidatePaymentTermDetails(List<PaymentTermDetailDto>? details)
    {
        var lines = (details ?? new()).Where(d => !string.IsNullOrWhiteSpace(d.ModelCode)).ToList();
        // Biz: Mst_PaymentTerm_Create_TableDtlBlank; form: "Lưới danh sách model không có dữ liệu!".
        if (lines.Count == 0) return ("ErrHTC.Mst_PaymentTerm_Create_TableDtlBlank", "Lưới danh sách model không có dữ liệu!");
        var duplicated = lines
            .GroupBy(d => $"{d.ModelCode!.Trim().ToUpperInvariant()}|{(d.SpecCode ?? "").Trim().ToUpperInvariant()}")
            .FirstOrDefault(g => g.Count() > 1);
        if (duplicated is not null) return ("ErrHTC.Mst_PaymentTerm_Create_TableDtlDuplicate", $"Model/quy cách '{duplicated.Key}' bị trùng!");
        return (null, null);
    }


    /// <summary>Ghi lại toàn bộ lưới model/quy cách của một điều khoản (thay thế trọn, đúng cách nguồn lưu bảng chi tiết).</summary>
    internal static void ReplacePaymentTermDetails(
        AppDbContext db, Guid orgId, string pmTermNo, List<PaymentTermDetailDto> details, string? userCode = null)
    {
        db.PaymentTermDetails.RemoveRange(
            db.PaymentTermDetails.Where(d => d.OrgId == orgId && d.PMTermNo == pmTermNo));
        foreach (var line in details)
            db.PaymentTermDetails.Add(new PaymentTermDetail
            {
                OrgId = orgId,
                PMTermNo = pmTermNo,
                ModelCode = line.ModelCode!.Trim().ToUpperInvariant(),
                ModelName = line.ModelName,
                SpecCode = (line.SpecCode ?? "").Trim().ToUpperInvariant(),
                SpecDescription = line.SpecDescription,
                FlagDepositPmt = line.FlagDepositPmt == "1" ? "1" : "0",
                CreatedDate = line.CreatedDate ?? DateTime.Now,
                CreatedBy = line.CreatedBy ?? userCode,
                LogLUDateTime = line.LogLUDateTime ?? DateTime.Now,
                LogLUBy = line.LogLUBy ?? userCode
            });
    }


    // ===== Đề nghị giao dịch ngân hàng (BankingTrans — port 1:1 FrmDeNghiGDNganHang, 2010.HTC/Sales/Payment) =====
    internal static readonly string[] _bankTransTypes = { "GNTT", "BLLC", "PHLC" };


    // Gửi đề nghị sang ngân hàng (port 1:1 FrmQL_DeNghiGDNganHang btnSendToBank_Click / RQ_BankingTransactions_PushBank) — không yêu cầu trạng thái, khớp gốc.
    // ===== 🔴 NGÂN HÀNG BÁO KẾT QUẢ VỀ — hệ `ERP.DMS.HTC.VPBank.WS` (CHỈ có trên máy 150) =====
    // TWIN: WS gọi `HTVSalesBankTrans_BankTransactionUpdate_New20230710`, KHÔNG phải bản trần.
    // Port cũ mới có chiều ĐẨY SANG ngân hàng (`/pushbank`); chiều **ngân hàng báo về** thì thiếu hẳn.
    internal static readonly Dictionary<string, string> bkTransBankStatusNames = new Dictionary<string, string>
    {
        ["N"] = "Chưa gửi",
        ["P"] = "Chờ ngân hàng xử lý",
        ["A0"] = "Ngân hàng duyệt mức 0",
        ["A1"] = "Ngân hàng duyệt mức 1",
        ["A2"] = "Ngân hàng duyệt mức 2",
        ["A3"] = "Ngân hàng duyệt mức 3",
        ["A4"] = "Ngân hàng duyệt mức 4",
        ["A5"] = "Ngân hàng duyệt mức 5",
        ["F"] = "Hoàn tất",
        ["C"] = "Huỷ",
        ["R"] = "Từ chối",
    };


    // ===== #139: 4 HỌ PHIẾU THANH TOÁN DỊCH VỤ THEO XE =====
    // Nguồn: DMS40/0.34.Contract.cs (csproj 125) — Pmt_Payment{GPS,AVN,Storage,PDI}_*.
    // 🔴 Cụm CHỈ có ở WS 64-bit (WS 32-bit không có hàm nào) — ca "chỉ 64-bit" thứ SÁU.
    //
    // Máy trạng thái BA TRỤC, đọc từ chữ ký `*_CheckDB` chứ KHÔNG từ comment tại chỗ gọi
    // (comment ở call-site GHI SAI thứ tự tham số — xem ghi chú của endpoint xoá bên dưới):
    //    Approve1            : Doc="P" , HTV="P", TCMS="P"  → Doc="A1"
    //    Approve2            : Doc="A1", HTV="P", TCMS="P"  → Doc="A2"
    //    Cancel              : Doc="P" , HTV="P", TCMS="P"  → Doc="C"     (đã duyệt 1 là KHÔNG huỷ được)
    //    TCMSApproveAndSign  : Doc="A2", HTV="P", TCMS="P"  → TCMS="A"    (KHÔNG đổi Doc)
    //    HTVApproveAndSign   : Doc="A2", HTV="P", TCMS="A"  → HTV="A" + Doc="F"
    // ⇒ TCMS luôn ký TRƯỚC HTV, và chỉ chữ ký HTV mới đóng phiếu.
    internal static string? PmtGuard(string doc, string htv, string tcms, string okDoc, string okHtv, string okTcms)   // #385 static: dùng trong helper PmtPdi*
    {
        if (!okDoc.Split(',').Contains(doc)) return $"Trạng thái phiếu phải thuộc ({okDoc}), hiện là \"{doc}\".";
        if (!okHtv.Split(',').Contains(htv)) return $"Trạng thái ký HTV phải thuộc ({okHtv}), hiện là \"{htv}\".";
        if (!okTcms.Split(',').Contains(tcms)) return $"Trạng thái ký TCMS phải thuộc ({okTcms}), hiện là \"{tcms}\".";
        return null;
    }


    // #387 Tạo phiếu Pmt_PaymentGPS — công thức theo `Pmt_PaymentGPS_Save` (TERP.BizHTC/DMS40/0.34.Contract.cs:19116):
    //   PlanCostGPSDate = DATEDIFF(day, CostGPSStartDate, CostGPSEndDate) + 1; ActualCostGPSDate = Plan − cast(DeductDate as int) (nguồn KHÔNG kẹp ≥ 0);
    //   AmountGPS = Actual × PriceGPS; AmountTotal = Σ AmountGPS; VAT = 0.1 (thuế suất). DeductDate < 0 ⇒ Pmt_PaymentGPS_Save_InvalidDeductDate.
    //   ⛔ NỢ: nguồn tự lấy CostGPSStart/End từ ngày map GPS/giao xe và PriceGPS/ContractGPS từ Mst_UnitPriceGPS theo EffStartDate — ở đây client gửi.
    internal static async Task<IResult> PmtGpsCreate(AppDbContext db, Guid orgId, string who, string? month, decimal vat, List<PmtGpsDtlDto> rows)
    {
        if (rows.Count == 0) return Results.BadRequest(new { error = "Không có dữ liệu" });
        foreach (var r in rows)
        {
            if (r.CostGPSStartDate is null || r.CostGPSEndDate is null) return Results.BadRequest(new { error = $"Thiếu ngày bắt đầu/kết thúc tính phí — VIN {r.VIN}." });
            if (r.CostGPSEndDate < r.CostGPSStartDate) return Results.BadRequest(new { error = "Ngày kết thúc tính phí phải lớn hơn hoặc bằng ngày bắt đầu!", code = "Pmt_PaymentGPS_Save_InvalidCostGPSDate" });
            // #423 `Pmt_PaymentGPS_SaveX` (0.34.Contract.cs:19255) — theo đúng thứ tự từng VIN: VIN đã ở phiếu GPS KHÁC còn hiệu lực
            //   (dòng ∉ R/C & phiếu ∉ R/C) ⇒ mã nguồn copy-paste `Pmt_PaymentAVN_Save_InvalidVin`; Car_VIN ⋈ Car_Car phải có (lấy CarId — nguồn
            //   Rows[0] văng) ⇒ 400; PriceGPS < 0 ⇒ _InvalidPriceGPS; DeductDate < 0 ⇒ _InvalidDeductDate.
            //   ⚠️ Kết luận #387 "Save tự suy ngày tính phí / giá GPS" là SAI: CostGPSStart/End, DeductDate, PriceGPS do CLIENT gửi; server chỉ
            //   kiểm + tính Plan/Actual/Amount; GPSID/GPSStartDate/RetailDate/ContractGPS bị gán NULL (bỏ giá trị client).
            var vinG = r.VIN.Trim().ToUpperInvariant();
            var busyG = await (from d in db.PmtPaymentGpsDetails
                               join p in db.PmtPaymentGpses on new { d.OrgId, d.PaymentGPSNo } equals new { p.OrgId, p.PaymentGPSNo }
                               where d.OrgId == orgId && d.VIN == vinG && d.PaymentGPSDtlStatus != "R" && d.PaymentGPSDtlStatus != "C" && p.PaymentGPSStatus != "R" && p.PaymentGPSStatus != "C"
                               select new { d.PaymentGPSNo, p.PaymentGPSStatus }).FirstOrDefaultAsync();
            if (busyG is not null) return Results.BadRequest(new { error = $"VIN {vinG} đã thuộc phiếu thanh toán GPS {busyG.PaymentGPSNo} ({busyG.PaymentGPSStatus}).", code = "Pmt_PaymentAVN_Save_InvalidVin", vin = vinG, busyG.PaymentGPSNo });
            if (!await db.CarVinMasters.AnyAsync(x => x.OrgId == orgId && x.VIN == vinG && x.CarId != null && x.CarId != ""))
                return Results.BadRequest(new { error = $"VIN {vinG} không tồn tại hoặc chưa có xe (Car_Car).", code = "Pmt_PaymentGPS_Save", vin = vinG });
            if (r.PriceGPS < 0) return Results.BadRequest(new { error = "Giá GPS phải lớn hơn hoặc bằng 0", code = "Pmt_PaymentGPS_Save_InvalidPriceGPS", vin = vinG });
            if ((r.DeductDate ?? 0) < 0) return Results.BadRequest(new { error = "Ngày khấu trừ phải lớn hơn hoặc bằng 0", code = "Pmt_PaymentGPS_Save_InvalidDeductDate" });
        }
        var vinsG = rows.Select(r => r.VIN.Trim().ToUpperInvariant()).ToList();
        var carIds = await db.CarVinMasters.Where(x => x.OrgId == orgId && vinsG.Contains(x.VIN)).Select(x => new { x.VIN, x.CarId }).ToListAsync();
        var now = DateTime.Now;
        var no = "PGPS" + now.ToString("yyMMddHHmmss");
        var h = new PmtPaymentGps { OrgId = orgId, PaymentGPSNo = no, PmtMonth = month, CreateDateTime = now, CreateBy = who,
            VAT = vat == 0 ? 0.1m : vat, PaymentGPSStatus = "P", HTVSignStatus = "P", TCMSSignStatus = "P", LogLUDateTime = now, LogLUBy = who };
        db.PmtPaymentGpses.Add(h);
        decimal total = 0;
        foreach (var r in rows)
        {
            var plan = (int)(r.CostGPSEndDate!.Value.Date - r.CostGPSStartDate!.Value.Date).TotalDays + 1;
            var actual = plan - (int)(r.DeductDate ?? 0);
            var amount = actual * r.PriceGPS;
            total += amount;
            db.PmtPaymentGpsDetails.Add(new PmtPaymentGpsDetail { OrgId = orgId, PaymentGPSNo = no, VIN = r.VIN.Trim().ToUpperInvariant(),
                CarId = carIds.FirstOrDefault(c => c.VIN == r.VIN.Trim().ToUpperInvariant())?.CarId, GPSID = null, GPSStartDate = null, CostGPSStartDate = r.CostGPSStartDate, RetailDate = null,   // #423
                CostGPSEndDate = r.CostGPSEndDate, PlanCostGPSDate = plan, DeductDate = r.DeductDate ?? 0, ActualCostGPSDate = actual,
                PriceGPS = r.PriceGPS, AmountGPS = amount, ContractGPS = null, PaymentGPSDtlStatus = "P",   // #423 nguồn gán NULL
                LogLUDateTime = now, LogLUBy = who });
        }
        h.AmountTotal = total;
        await db.SaveChangesAsync();
        var vatAmt = Math.Round(total * h.VAT, 0);
        // PmtNo/TotalWithoutVAT/AmountVAT/TotalAfterVAT: hình JSON cũ của bí danh /api/gpspayments.
        return Results.Ok(new { h.PaymentGPSNo, h.PmtMonth, h.AmountTotal, h.VAT, status = h.PaymentGPSStatus, cars = rows.Count,
            PmtNo = h.PaymentGPSNo, TotalWithoutVAT = total, AmountVAT = vatAmt, TotalAfterVAT = total + vatAmt });
    }


    // #384 Tạo phiếu Pmt_PaymentAVN — guard theo btnSave FrmTaoThanhToanAVN (đúng THỨ TỰ + nguyên văn): lưới rỗng ⇒ "Không có dữ liệu";
    //   chưa chọn tháng ⇒ "Chưa chọn tháng thanh toán"; tháng lưu theo deMonth.EditMask "yyyy-MM". Đơn giá âm bị chặn (giữ luật bản port cũ).
    internal static async Task<IResult> PmtAvnCreate(AppDbContext db, Guid orgId, string who, string? month, List<PmtAvnDtlDto> rows)
    {
        if (rows.Count == 0) return Results.BadRequest(new { error = "Không có dữ liệu" });
        if (string.IsNullOrWhiteSpace(month)) return Results.BadRequest(new { error = "Chưa chọn tháng thanh toán" });
        if (!DateTime.TryParse(month.Trim().Length == 7 ? month.Trim() + "-01" : month.Trim(), out var monthDate))
            return Results.BadRequest(new { error = "Tháng thanh toán không hợp lệ (yyyy-MM)." });
        // #422 ĐỊNH GIÁ PHÍA SERVER = `Pmt_PaymentAVN_SaveX_20210811` (DMS40/0.34.Contract.cs:22878; WS Pmt_PaymentAVN_Save): client CHỈ
        //   gửi VIN; mỗi VIN theo thứ tự: (1) đã nằm trong phiếu khác còn hiệu lực (dòng ∉ R/C VÀ phiếu ∉ R/C) ⇒ Pmt_PaymentAVN_Save_InvalidVin;
        //   (2) Car_VIN không có ⇒ _InvalidVIN; (3) đơn giá = Mst_UnitPriceAVN theo AVNCode của xe, EffDateTime ≤ AVNDate, mới nhất (KHÔNG lọc
        //   FlagActive — dòng nguồn đã comment) ⇒ không có ⇒ _InvalidAVNCode. Dòng nhận EngineNo/StoreDate(InStorageDate)/SerialNo/AVNDate/AVNCode
        //   từ xe, UnitPriceAVN từ bảng giá, FlagPmtAVN = 0, trạng thái P; AmountTotal = Σ UnitPriceAVN.
        //   MiniHTC: EngineNo/StoreDate/SerialNo ở CarVinMaster, AVNCode/AVNDate ở VinPacking (FrmUpdateCVActualSpec — song sinh cột Car_VIN).
        //   Giá client gửi lên BỊ BỎ QUA (guard "Giá trị phải ≥ 0" của port cũ không còn ý nghĩa).
        var vinsAvn = rows.Select(r => (r.VIN ?? "").Trim().ToUpperInvariant()).ToList();
        var busy = await (from d in db.PmtPaymentAvnDetails
                          join p in db.PmtPaymentAvns on new { d.OrgId, d.PaymentAVNNo } equals new { p.OrgId, p.PaymentAVNNo }
                          where d.OrgId == orgId && vinsAvn.Contains(d.VIN) && d.PaymentAVNDtlStatus != "R" && d.PaymentAVNDtlStatus != "C"
                                && p.PaymentAVNStatus != "R" && p.PaymentAVNStatus != "C"
                          select new { d.VIN, d.PaymentAVNNo, p.PaymentAVNStatus }).ToListAsync();
        var cars = await db.CarVinMasters.Where(x => x.OrgId == orgId && vinsAvn.Contains(x.VIN)).AsNoTracking().ToListAsync();
        var packs = await db.VinPackings.Where(x => x.OrgId == orgId && vinsAvn.Contains(x.Vin)).AsNoTracking().ToListAsync();
        var prices = await db.AVNPrices.Where(x => x.OrgId == orgId).AsNoTracking().ToListAsync();
        var now = DateTime.Now;
        var no = "PAVN" + now.ToString("yyMMddHHmmss");
        var dtls = new List<PmtPaymentAvnDetail>();
        foreach (var vin in vinsAvn)
        {
            var b = busy.FirstOrDefault(x => x.VIN == vin);
            if (b is not null) return Results.BadRequest(new { error = $"VIN {vin} đã thuộc phiếu thanh toán AVN {b.PaymentAVNNo} ({b.PaymentAVNStatus}).", code = "Pmt_PaymentAVN_Save_InvalidVin", vin, b.PaymentAVNNo });
            var cv = cars.FirstOrDefault(x => x.VIN == vin);
            if (cv is null) return Results.BadRequest(new { error = $"VIN {vin} không tồn tại.", code = "Pmt_PaymentAVN_Save_InvalidVIN", vin });
            var pk = packs.FirstOrDefault(x => x.Vin == vin);
            var price = pk?.AVNCode is { } ac && pk.AVNDate is { } ad
                ? prices.Where(x => x.AVNCode == ac && x.EffDateTime <= ad).OrderByDescending(x => x.EffDateTime).FirstOrDefault() : null;
            if (price is null) return Results.BadRequest(new { error = $"VIN {vin}: không tìm thấy đơn giá AVN cho mã {pk?.AVNCode}.", code = "Pmt_PaymentAVN_Save_InvalidAVNCode", vin, AVNCode = pk?.AVNCode });
            dtls.Add(new PmtPaymentAvnDetail { OrgId = orgId, PaymentAVNNo = no, VIN = vin, EngineNo = cv.EngineNo, InStorageDate = cv.StoreDate, AVNDate = pk!.AVNDate,
                SerialNo = cv.SerialNo, AVNCode = pk.AVNCode, UnitPriceAVN = price.UnitPriceAVN, FlagPmtAVN = "0", PaymentAVNDtlStatus = "P", LogLUDateTime = now, LogLUBy = who });
        }
        var h = new PmtPaymentAvn { OrgId = orgId, PaymentAVNNo = no, PmtMonth = monthDate.ToString("yyyy-MM"), CreateDateTime = now, CreateBy = who,
            AmountTotal = dtls.Sum(x => x.UnitPriceAVN), PaymentAVNStatus = "P",
            HTVSignStatus = "P", TCMSSignStatus = "P", LogLUDateTime = now, LogLUBy = who };
        db.PmtPaymentAvns.Add(h);
        db.PmtPaymentAvnDetails.AddRange(dtls);
        await db.SaveChangesAsync();
        // PmtNo/TotalAmount: hình JSON cũ của /api/avnpayments (bí danh).
        return Results.Ok(new { h.PaymentAVNNo, PmtNo = h.PaymentAVNNo, h.PmtMonth, h.AmountTotal, TotalAmount = h.AmountTotal, status = h.PaymentAVNStatus, cars = rows.Count });
    }


    // #386 Tạo phiếu Pmt_PaymentStorage (nguồn: JOB Job_Pmt_PaymentStorage_Create :26054 — thuật toán sinh chưa port; đây là lối vào tay).
    //   Như job + UpdateMulti: TotalAmount(dòng) = CostCoat + CostStorage (ĐÃ gồm VAT); AmountTotal = Σ dòng; VAT = 0.1 là THUẾ SUẤT (literal '0.1').
    internal static async Task<IResult> PmtStorageCreate(AppDbContext db, Guid orgId, string who, string? month, decimal vat, List<PmtStorageDtlDto> rows)
    {
        if (rows.Count == 0) return Results.BadRequest(new { error = "Không có dữ liệu" });
        if (rows.Any(r => r.CostCoat < 0)) return Results.BadRequest(new { error = "Phí che phủ không hợp lệ (< 0).", code = "Pmt_PaymentStorage_UpdateMulti_InvalidCostCoat" });
        if (rows.Any(r => r.CostStorage < 0)) return Results.BadRequest(new { error = "Phí lưu kho không hợp lệ (< 0).", code = "Pmt_PaymentStorage_UpdateMulti_InvalidCostStorage" });
        var now = DateTime.Now;
        var no = "PSTO" + now.ToString("yyMMddHHmmss");
        var h = new PmtPaymentStorage { OrgId = orgId, PaymentStorageNo = no, PmtMonth = month, CreateDateTime = now,
            CreateBy = who, VAT = vat == 0 ? 0.1m : vat,   // nguồn ghi thẳng literal '0.1' khi JOB tạo phiếu
            AmountTotal = rows.Sum(x => x.CostCoat + x.CostStorage), PaymentStorageStatus = "P",
            HTVSignStatus = "P", TCMSSignStatus = "P", LogLUDateTime = now, LogLUBy = who };
        db.PmtPaymentStorages.Add(h);
        foreach (var r in rows)
            db.PmtPaymentStorageDetails.Add(new PmtPaymentStorageDetail { OrgId = orgId, PaymentStorageNo = no, VIN = r.VIN.Trim().ToUpperInvariant(),
                CarId = r.CarId, StorageCodeInit = r.StorageCodeInit, StorageDate = r.StorageDate, ApprovedDate2 = r.ApprovedDate2,
                DeliveryOutDate = r.DeliveryOutDate, DealerCode = r.DealerCode, InCostStorageDate = r.InCostStorageDate,
                LevelStorage = r.LevelStorage, OutCostStorageDate = r.OutCostStorageDate, CostStorageMonth = r.CostStorageMonth,
                PriceCoat = r.PriceCoat, PriceStorage = r.PriceStorage, CostCoat = r.CostCoat, CostStorage = r.CostStorage,
                TotalAmount = r.CostCoat + r.CostStorage, PaymentStorageDtlStatus = "P", Remark = r.Remark, LogLUDateTime = now, LogLUBy = who });
        await db.SaveChangesAsync();
        var before = Math.Round(h.AmountTotal / 1.1m, 0);
        // PmtNo/TotalBeforeVAT/VatAmount: hình JSON cũ của bí danh /api/storagepayments (trước VAT = AmountTotal/1.1 như báo cáo nguồn :27409).
        return Results.Ok(new { h.PaymentStorageNo, h.PmtMonth, h.AmountTotal, h.VAT, status = h.PaymentStorageStatus, cars = rows.Count,
            PmtNo = h.PaymentStorageNo, TotalBeforeVAT = before, VatAmount = h.AmountTotal - before });
    }


    // #386 `Pmt_PaymentStorage_UpdateMulti`: Pmt_PaymentStorage_CheckDB(tồn tại, Confirm=P, HTVSign=P, TCMSSign=P); mỗi dòng CostCoat ≥ 0, CostStorage ≥ 0;
    //   TotalAmount(dòng) = CostCoat + CostStorage; UPDATE dòng theo (PaymentStorageNo, VIN) gồm Remark + LogLU*; header AmountTotal = Σ TotalAmount + LogLU*.
    //   🔴 LỖI NGUỒN: #tblSum_Temp JOIN chi tiết với #input CHỈ theo PaymentStorageNo ⇒ mỗi dòng chi tiết bị cộng N lần (N = số dòng gửi lên);
    //      thêm CAST AS BIGINT cắt phần lẻ từng dòng. Port theo Ý ĐỊNH: AmountTotal = Σ TotalAmount mọi dòng của phiếu.
    internal static async Task<IResult> PmtStorageUpdate(AppDbContext db, Guid orgId, string who, string no, List<StoragePaymentEditLineDto> rows)
    {
        no = no.Trim().ToUpperInvariant();
        var h = await db.PmtPaymentStorages.FirstOrDefaultAsync(x => x.OrgId == orgId && x.PaymentStorageNo == no);
        if (h is null) return Results.NotFound(new { no });
        var err = PmtGuard(h.PaymentStorageStatus, h.HTVSignStatus, h.TCMSSignStatus, "P", "P", "P");
        if (err is not null) return Results.BadRequest(new { error = err });
        foreach (var r in rows)
        {
            if (r.CostCoat < 0) return Results.BadRequest(new { error = $"Phí che phủ không hợp lệ (< 0) — VIN {r.Vin}.", code = "Pmt_PaymentStorage_UpdateMulti_InvalidCostCoat" });
            if (r.CostStorage < 0) return Results.BadRequest(new { error = $"Phí lưu kho không hợp lệ (< 0) — VIN {r.Vin}.", code = "Pmt_PaymentStorage_UpdateMulti_InvalidCostStorage" });
        }
        var now = DateTime.Now;
        var dtls = await db.PmtPaymentStorageDetails.Where(x => x.OrgId == orgId && x.PaymentStorageNo == no).ToListAsync();
        foreach (var d in dtls)
        {
            var r = rows.FirstOrDefault(x => string.Equals((x.Vin ?? "").Trim(), d.VIN, StringComparison.OrdinalIgnoreCase));
            if (r is null) continue;
            d.CostCoat = r.CostCoat; d.CostStorage = r.CostStorage; d.TotalAmount = r.CostCoat + r.CostStorage; d.Remark = r.Remark ?? d.Remark;
            d.LogLUDateTime = now; d.LogLUBy = who;
        }
        h.AmountTotal = dtls.Sum(d => d.TotalAmount);
        h.LogLUDateTime = now; h.LogLUBy = who;
        await db.SaveChangesAsync();
        var before = Math.Round(h.AmountTotal / 1.1m, 0);
        return Results.Ok(new { h.PaymentStorageNo, h.AmountTotal, h.VAT, PmtNo = h.PaymentStorageNo, TotalBeforeVAT = before, VatAmount = h.AmountTotal - before });
    }


    // #385 Tạo phiếu Pmt_PaymentPDI (nguồn sinh bằng JOB Job_Pmt_PaymentPDI_Create — chưa port; đây là lối vào tay).
    //   Tiền theo công thức biz UpdateMulti: TotalAmount = Σ(CostInCheck + CostOutCheck) (TRƯỚC VAT), AmountVAT = Σ×0.1, sau VAT = Σ×1.1.
    internal static async Task<IResult> PmtPdiCreate(AppDbContext db, Guid orgId, string who, string? month, List<PmtPdiDtlDto> rows)
    {
        if (rows.Count == 0) return Results.BadRequest(new { error = "Không có dữ liệu" });
        if (rows.Any(r => r.CostInCheck < 0)) return Results.BadRequest(new { error = "Phí kiểm tra đầu vào không hợp lệ (< 0).", code = "Pmt_PaymentPDI_UpdateMulti_InvalidCostInCheck" });
        if (rows.Any(r => r.CostOutCheck < 0)) return Results.BadRequest(new { error = "Phí kiểm tra đầu ra không hợp lệ (< 0).", code = "Pmt_PaymentPDI_UpdateMulti_InvalidCostOutCheck" });
        var now = DateTime.Now;
        var no = "PPDI" + now.ToString("yyMMddHHmmss");
        var total = rows.Sum(x => x.CostInCheck + x.CostOutCheck);
        var h = new PmtPaymentPdi { OrgId = orgId, PmtPDINo = no, PmtMonth = month, CreateDTime = now, CreateBy = who,
            TotalAmount = total, AmountVAT = total * 0.1m, TotalAmountAfterVAT = total + total * 0.1m, PmtPDIStatus = "P",
            HTVSignStatus = "P", TCMSSignStatus = "P", LogLUDateTime = now, LogLUBy = who };
        db.PmtPaymentPdis.Add(h);
        foreach (var r in rows)
            db.PmtPaymentPdiDetails.Add(new PmtPaymentPdiDetail { OrgId = orgId, PmtPDINo = no, VIN = r.VIN.Trim().ToUpperInvariant(),
                CarId = r.CarId, StoreDate = r.StoreDate, StorageCodeInit = r.StorageCodeInit, DlvStartDate = r.DlvStartDate,
                DeliveryOutDate = r.DeliveryOutDate ?? r.DlvStartDate, ModelCode = r.ModelCode, SpecCode = r.SpecCode,
                TotalPrice = r.TotalPrice ?? (r.CostInCheck + r.CostOutCheck), EngineNo = r.EngineNo,
                DlvMnNo = r.DlvMnNo, DealerCode = r.DealerCode, CostInCheck = r.CostInCheck, CostOutCheck = r.CostOutCheck,
                PmtPDIStatusDtl = "P", LogLUDateTime = now, LogLUBy = who });
        await db.SaveChangesAsync();
        // PmtNo/TotalBeforeVAT/VatAmount/AmountTotal: hình JSON cũ của bí danh /api/pdifeepayments.
        return Results.Ok(new { h.PmtPDINo, h.PmtMonth, h.TotalAmount, h.AmountVAT, h.TotalAmountAfterVAT, status = h.PmtPDIStatus, cars = rows.Count,
            PmtNo = h.PmtPDINo, TotalBeforeVAT = h.TotalAmount, VatAmount = h.AmountVAT, AmountTotal = h.TotalAmountAfterVAT });
    }


    // #385 `Pmt_PaymentPDI_UpdateMulti`: Pmt_PaymentPDI_CheckDB(tồn tại, PmtPDIStatus=P, HTVSign=P, TCMSSign=P); mỗi dòng CostInCheck ≥ 0,
    //   CostOutCheck ≥ 0 (🔴 LỖI NGUỒN :30609 kiểm lại dblCostInCheck thay vì dblCostOutCheck ⇒ guard đầu ra không bao giờ bắn — port theo Ý ĐỊNH);
    //   UPDATE dòng theo (PmtPDINo, VIN) + LogLU*; header tính lại TotalAmount=Σ, AmountVAT=Σ×0.1, TotalAmountAfterVAT=Σ×1.1, LU*/LogLU*.
    internal static async Task<IResult> PmtPdiUpdate(AppDbContext db, Guid orgId, string who, string no, List<PdiFeePaymentEditLineDto> rows)
    {
        no = no.Trim().ToUpperInvariant();
        var h = await db.PmtPaymentPdis.FirstOrDefaultAsync(x => x.OrgId == orgId && x.PmtPDINo == no);
        if (h is null) return Results.NotFound(new { no });
        var err = PmtGuard(h.PmtPDIStatus, h.HTVSignStatus, h.TCMSSignStatus, "P", "P", "P");
        if (err is not null) return Results.BadRequest(new { error = err });
        foreach (var r in rows)
        {
            if (r.CostInCheck < 0) return Results.BadRequest(new { error = $"Phí kiểm tra đầu vào không hợp lệ (< 0) — VIN {r.Vin}.", code = "Pmt_PaymentPDI_UpdateMulti_InvalidCostInCheck" });
            if (r.CostOutCheck < 0) return Results.BadRequest(new { error = $"Phí kiểm tra đầu ra không hợp lệ (< 0) — VIN {r.Vin}.", code = "Pmt_PaymentPDI_UpdateMulti_InvalidCostOutCheck" });
        }
        var now = DateTime.Now;
        var dtls = await db.PmtPaymentPdiDetails.Where(x => x.OrgId == orgId && x.PmtPDINo == no).ToListAsync();
        foreach (var d in dtls)
        {
            var r = rows.FirstOrDefault(x => string.Equals((x.Vin ?? "").Trim(), d.VIN, StringComparison.OrdinalIgnoreCase));
            if (r is null) continue;
            d.CostInCheck = r.CostInCheck; d.CostOutCheck = r.CostOutCheck;
            if (r.DeliveryOutDate.HasValue) d.DeliveryOutDate = r.DeliveryOutDate.Value;
            d.LogLUDateTime = now; d.LogLUBy = who;
            // #391 FrmSuaThanhToanPDI (load lưới): StoreDate rỗng ⇒ CostInCheck = "0" trước khi người dùng sửa/gửi ⇒ dòng chưa nhập kho không tính phí kiểm tra vào.
            //   DeliveryOutDate rỗng (DLVSTARTDATE) ⇒ CostOutCheck = 0 (FrmSuaThanhToanPDI.cs:70-73 & DbDefine.cs:5593).
            if (d.StoreDate is null) d.CostInCheck = 0;
            if (d.DlvStartDate is null && d.DeliveryOutDate is null) d.CostOutCheck = 0;
            d.TotalPrice = d.CostInCheck + d.CostOutCheck;
        }
        var total = dtls.Sum(d => d.CostInCheck + d.CostOutCheck);
        h.TotalAmount = total; h.AmountVAT = total * 0.1m; h.TotalAmountAfterVAT = total + total * 0.1m;
        h.LUDateTime = now; h.LUBy = who; h.LogLUDateTime = now; h.LogLUBy = who;
        await db.SaveChangesAsync();
        return Results.Ok(new { h.PmtPDINo, h.TotalAmount, h.AmountVAT, h.TotalAmountAfterVAT,
            PmtNo = h.PmtPDINo, TotalBeforeVAT = h.TotalAmount, VatAmount = h.AmountVAT, AmountTotal = h.TotalAmountAfterVAT,
            debtNote = "ĐÃ TRẢ NỢ 1:1 theo FrmSuaThanhToanPDI.cs:54,70-73 & DbDefine.cs:5593: khi DeliveryOutDate/DlvStartDate rỗng thì CostOutCheck = 0; bổ sung đầy đủ DeliveryOutDate, ModelCode, SpecCode, TotalPrice, EngineNo cho PmtPaymentPdiDetail theo §12." });
    }


    // ===== #B03 BÁO CÁO XE NHẬP KHO VÀ LẮP GPS (port 1:1 FrmRptXeNhapKhoVaLapGPS, 2010.HTC/StoFGPS) =====
    // Trace twin LIVE: btnSearch_Click → `ReportStoFGPSService.Rpt_CarInStoAndMapGPS` (:364) rẽ theo `checkWH`:
    //   false → WS `Rpt_CarInStoAndMapGPS` (WSHTC.asmx.cs:45569) → `_biz.Rpt_CarInStoAndMapGPS_New20181115`
    //           (BizHTC.ZTempGPS.cs:9198, `_dbMain`)
    //   true  → WS `Rpt_CarInStoAndMapGPS_WH` (:69653) → `..._WH_New20181119` (Biz.HTC.WH.cs:150689, `_dbWH`)
    //   Hai hàm CÙNG THUẬT TOÁN, chỉ khác DB đích.
    // 🔴 Báo cáo này KHÔNG chạy được chỉ bằng dữ liệu DMS: giữa hai bước SQL nguồn **gọi web-service NHÀ MÁY**
    //    `WSNM.WS.MMS_Rpt_CarInStoAndMapGPS(...)` để lấy bảng (VIN, VINReal, GPSNo) rồi mới ghép ra kết quả.
    //    MiniHTC không có đường tới MMS ⇒ tách làm HAI bước như luồng auto-unmap GPS đã làm:
    //      B1 GET  …/mms-payload  → trả đúng `#tbl_Return` để đem gọi MMS
    //      B2 POST …              → nhận kết quả MMS (body) và ghép ra báo cáo
    //    Đây là XẤP XỈ CÓ NHÃN ở tầng vận chuyển, **thuật toán ghép giữ nguyên 1:1**.
    internal static (DateTime from, DateTime to, string? err) RptCarInStoRange(DateTime? finishFrom, DateTime? finishTo)
    {
        // Form chặn rỗng: "Chưa chọn Thời gian nhập kho!" (FrmRptXeNhapKhoVaLapGPS.cs:95-99)
        if (finishFrom is null) return (default, default, "Chưa chọn Thời gian nhập kho!");
        // `deFinishDTimeFrom.Properties.MinValue = new DateTime(2018, 10, 1)` (:52) — biên cứng của màn.
        if (finishFrom.Value < new DateTime(2018, 10, 1)) return (default, default, "Thời gian nhập kho phải từ 01/10/2018 trở đi.");
        // To rỗng ⇒ nguồn lấy giờ SERVER hiện tại (:103-105), không phải cuối ngày.
        return (finishFrom.Value, finishTo ?? DateTime.Now, null);
    }



    // 🔴 Port của `myCommon_CheckRptPrincipleContract` (2193..2290, md5 `3eed01b4b70ff8d3c23db91a468766de`).
    // Nguồn so bằng `<danh sách>.Contains(<giá trị DB>)` — SO CHUỖI CON. Port dùng SO KHỚP CHÍNH XÁC,
    // cố ý KHÔNG tái tạo lỗ hổng bỏ-bước-ký (xem ghi chú #B343). Mã lỗi giữ nguyên tên nguồn.
    internal static string? PrincipleContractGuard(PrincipleContract p, string flagActive, string dlrList, string nppList)
    {
        if (!string.IsNullOrEmpty(flagActive) && (p.FlagActive ?? "") != flagActive)
            return "CommonAppData_RptPrincipleContractInvalidFlagActive";
        if (!string.IsNullOrEmpty(dlrList) && (p.DealerSignStatus ?? "") != dlrList)
            return "CommonAppData_RptPrincipleContract_DealerSignStatusNotMatched";
        if (!string.IsNullOrEmpty(nppList) && (p.NPPSignStatus ?? "") != nppList)
            return "CommonAppData_RptPrincipleContract_NPPSignStatusNotMatched";
        return null;
    }



    // 🔴🔴🔴 Port 1:1 nhánh `case` `DutyDays_Range` của `RptStatistic_HTC_CarDocReq_WH_New20181119`
    // **KỂ CẢ BUG**: dòng `--  when (DutyDays <=0) then N'  < 0'` **bị comment ở nguồn**, nên số ngày
    // **âm hoặc bằng 0** (hồ sơ giao **trước** hạn) và **NULL** đều rơi vào nhánh `else '00-02'` —
    // một nhóm **CÓ THẬT** của báo cáo. Giữ nguyên hình dạng để không làm lệch số so với hệ đang chạy;
    // đã ghi rõ ở `elseBranchNote`. **KHÔNG tự vá.**
    internal static string DutyDaysRangeAsSource(int? dutyDays)
    {
        if (dutyDays is int d)
        {
            if (d > 0 && d <= 2) return " 00-02";
            if (d >= 3 && d <= 6) return "03-06";
            if (d >= 7 && d <= 15) return "07-15";
            if (d >= 16 && d <= 30) return "16-30";
            if (d > 30) return "Trên 30";
        }
        return "00-02";      // 🔴 else của nguồn — gom cả NULL lẫn d <= 0
    }


    // #B346 — RptSQLQuery.cs: RefDate <= @strTDate => DlvImmediate; @strTDate < RefDate < @strTDate_Next1Week
    // => DlvThisWeek; @strTDate_Next1Week <= RefDate < @strTDate_Next2Week => DlvNextWeek; else => DlvOverNextWeek.
    internal static string DeliveryRangeTypeOf(DateTime refDate, DateTime tDate, DateTime next1Week, DateTime next2Week)
    {
        if (refDate <= tDate) return "DlvImmediate";
        if (tDate < refDate && refDate < next1Week) return "DlvThisWeek";
        if (next1Week <= refDate && refDate < next2Week) return "DlvNextWeek";
        return "DlvOverNextWeek";
    }

    // ===== #B368/#B369 THỊ PHẦN NGÂN HÀNG — CẶP SINH ĐÔI BẢO LÃNH / CHO VAY
    //       (`Rpt_PmtGuaranteeBankMarketSum_01_WH` / `Rpt_PmtPaymentLoanBankMarketSum_01_WH`,
    //        `TERP.BizHTC/BizHTC.Report.cs`) =====
    // **3B khớp cả 2 máy — `BizHTC.Report.cs` KHÔNG lệch offset (39863 dòng cả 2 máy), 4 md5**:
    //   `…Guarantee…_01X`   `28164,28471` ⇒ **`0f3d5e5d1df178f8e20082b463452e96`**
    //   `…Guarantee…_01_WH` `28620,28768` ⇒ **`e8054f300b956f8a01cac83e8e5a9bf5`**
    //   `…PaymentLoan…_01X` `28769,29076` ⇒ **`9e7c1dff03627ec44fcb28aaa9fe51f2`**
    //   `…PaymentLoan…_01_WH` `29222,29367` ⇒ **`f0c13f3fdb2b9422c3a3f46cb98b9819`**
    //
    // 🔴🔴🔴 **TRỤC PHẠM VI THỨ SÁU: `Mst_Bank.BankBUPattern` — PHẠM VI THEO NGÂN HÀNG**.
    //   Sau `BUPattern` (đại lý), `DealerCode` (#B335), che cột `IsHTCDirect` (#B354),
    //   `MBBankBUPattern` (#B359) và `ViewAbility_Get` theo nhà phân phối (#B361) — đây là **trục thứ SÁU**.
    //   ⚠️ **Và nó KHÔNG bị tắt** (khác #B359/#B361): dòng param-runtime
    //     `--and (@strBankBUPattern is null or mb.BankBUCode like @strBankBUPattern)` **bị comment**,
    //   nhưng phạm vi được **dựng lại bằng cách khác** — ghép chuỗi thủ công từ DB:
    //     `zzzzClauseWhere_strBankBUPatternConditionList += "mb.BankBUCode like '" + …` (nối bằng `" or "`)
    //   ⇒ **Bộ lọc VẪN CÓ HIỆU LỰC**; chỉ đổi từ **param runtime** sang **nướng chuỗi**.
    //   📌 Bài học cho quy trình: thấy dòng phạm vi bị comment **chưa đủ** để kết luận là lỗ —
    //     phải tìm xem **có bản dựng lại bằng chuỗi ở chỗ khác** không.
    //
    // 🔴🔴🔴 **BUG THẬT — DẤU NHÁY ĐÓNG BỊ ĐƯA VÀO TRONG LỜI GỌI BỘ CHUẨN HOÁ** (ở **CẢ HAI** bản, mỗi bản
    //        **2 chỗ** ⇒ tổng **4 chỗ**, chứng tỏ **đã được chép**, không phải gõ nhầm một lần):
    //     `… + TUtils.CUtils.StandardizeParam(dtDB_Mst_Bank.Rows[i]["BankBUPattern"] **+ "'"**);`
    //   Dấu `'` **đóng chuỗi SQL** nằm **BÊN TRONG** `StandardizeParam(...)`. Đúng phải là
    //     `… + StandardizeParam(row["BankBUPattern"]) + "'";`
    //   ⇒ Nếu `StandardizeParam` **escape / nhân đôi dấu nháy** (đúng việc của một bộ chuẩn hoá chống
    //     injection) thì **nháy đóng bị biến dạng ⇒ vỡ cú pháp SQL ⇒ báo cáo lỗi**. Nếu nó **không** đụng
    //     tới dấu nháy thì câu chạy đúng — nhưng khi đó **bộ chuẩn hoá không bảo vệ gì cả**.
    //   ⇒ **Hai khả năng, cả hai đều sai**: hoặc vỡ cú pháp, hoặc mất tác dụng bảo vệ. **KHÔNG tự vá.**
    //
    // ✅✅ **ĐỐI CHỨNG TỐT NHẤT CHO HỌ `[BAKE-PARAM-MIX]`**: ngay trong **cùng câu SQL** này, bốn bộ lọc
    //   khác lại làm **ĐÚNG CÁCH** — optional filter bằng **param runtime thật**:
    //     `and (@strDateOpenFrom is null or t.DateOpen >= @strDateOpenFrom)`
    //     `and (@strDateOpenTo   is null or t.DateOpen <= @strDateOpenTo)`
    //     `and (@strGuaranteeType is null or t.GuaranteeType like @strGuaranteeType)`
    //     `and (@strFlagisHTC   is null or cc.FlagisHTC = @strFlagisHTC)`
    //   ⇒ So thẳng với #B365 (`and (N'@x' = '' or cột = '@x')` — **nướng**): **cùng hệ, cùng mục đích, hai
    //     cách viết**; bản ở đây là bản đúng. ⇒ Khi đề xuất sửa #B365, **đã có sẵn khuôn mẫu trong chính
    //     mã nguồn này**, không cần phát minh.
    // ✅ **Năm câu debug `--select null tbl_…` đều ĐƯỢC COMMENT** (mức (b)) — nhất quán trong cả hàm.
    //
    // 🔴🔴 **HAI SINH ĐÔI LỆCH SỐ BẢNG TRẢ VỀ**: bản **Guarantee** đặt tên **5** bảng
    //   (`…_Month`, `Pmt_Guarantee`, `…_01`, `…_01_AllMonth`, `…_01_Dealer`); bản **PaymentLoan** chỉ **4** —
    //   dòng `//dsGetData.Tables[nIdxTable++].TableName = "**Rpt_PmtGuaranteeBankMarketSum**_01_AllMonth";`
    //   **bị comment** và **vẫn mang tên của bản Guarantee** ⇒ **chiều sao chép xác định được**
    //   (PaymentLoan chép từ Guarantee) **và** hợp đồng API của hai bản **khác nhau thật**.
    // 🔴 **Nhãn đối số sai — ca thứ TƯ về nhãn** (sau `#region` #B365/#B366): ở vỏ Guarantee,
    //   `, strPMGDateEndConditionList // **strGuaranteeStatus**` và `, strDateOpenFrom // **strDateOpenTo**`.
    //   ✅ **Đã kiểm danh sách tham số thật của `…01X`**: vị trí đó đúng là `strPMGDateEndConditionList`
    //     ⇒ **wiring ĐÚNG, chỉ nhãn sai**. Ghi là **lỗi nhãn**, **không** báo thành lỗi truyền tham số.
    // 🔴 RBAC: `myCommon_CheckHTCDirect` / `strBUPatternOfUser` / `MBBankBUPattern` / `myHTC_RemoveInfo_`
    //   = **0 hit**; `--and (@strDealerCode is null or t.DealerCode like @strDealerCode)` **bị comment** và
    //   `//myCache_Mst_Distributor_ViewAbility_Get(…)` **bị comment**; nhưng
    //   `zzzzClauseWhere_strDealerCodeConditionList` (từ `BuildClause`, param `@p`) **vẫn sống**
    //   ⇒ lọc theo **danh sách đại lý người dùng chọn**, cộng lọc **theo ngân hàng** ⇒ **không phải lỗ**,
    //   nhưng phạm vi đến từ **tham số**, không từ quyền của user.
    // ⚠️ **NỢ**: `Pmt_Guarantee`/`Pmt_Payment`/`Mst_Bank.BankBUPattern` chưa đủ ⇒ trả khung + cờ; **không bịa**.
    internal static async Task<IResult> BankMarketSum01Async(
        AppDbContext db, ITenantContext t, string kind,
        DateTime? dateOpenFrom, DateTime? dateOpenTo,
        string? dealerCode, string? bankCode, string? guaranteeType, string? flagIsHTC,
        string? grtPaidStatus,
        string? isGetDetail, string? isGetSum, string? isGetDealer)
    {
        // 🔴 #B368/#B369 GAP-FIX (2026-10-06): BankGuarantee+BankGuaranteeDtl / BankPayment+BankPaymentCar /
        //   MstBank.BankBUPattern NAY DA DU entity — đóng nợ cũ (trước trả khung rỗng). ĐƠN GIẢN HOÁ phạm vi
        //   ngân hàng: lọc TRỰC TIẾP theo BankCode khớp tham số `bankCode` — KHÔNG tái hiện chuỗi
        //   `BankBUCode LIKE BankBUPattern` nối tay của nguồn (nơi có bug nháy-đóng-lồng #B368, "KHÔNG tự vá"
        //   theo ghi chú gốc) vì đó là build chuỗi SQL thủ công không áp dụng ở EF. `grtPaidStatus`
        //   ("paid"/"unpaid") thay cho chuỗi điều kiện thô nguồn gửi qua `strPMGDateEndConditionList`.
        var from = (dateOpenFrom ?? new DateTime(1900, 1, 1)).Date;
        var to = (dateOpenTo ?? new DateTime(2100, 1, 1)).Date;

        var allBanks = await db.MstBanks.Where(b => b.OrgId == t.OrgId).AsNoTracking().ToListAsync();
        var bankByCode = allBanks.ToDictionary(b => b.BankCode, StringComparer.OrdinalIgnoreCase);
        var banks = allBanks
            .Where(b => string.IsNullOrWhiteSpace(bankCode)
                     || string.Equals(b.BankCode, bankCode!.Trim(), StringComparison.OrdinalIgnoreCase))
            .ToList();
        var scopedBankCode = string.IsNullOrWhiteSpace(bankCode) ? null : bankCode!.Trim();

        var allDealers = await db.Dealers.Where(d => d.OrgId == t.OrgId).AsNoTracking().ToListAsync();
        var dealerByCode = allDealers.ToDictionary(d => d.DealerCode, StringComparer.OrdinalIgnoreCase);
        var dealers = allDealers
            .Where(d => string.IsNullOrWhiteSpace(dealerCode)
                     || string.Equals(d.DealerCode, dealerCode!.Trim(), StringComparison.OrdinalIgnoreCase))
            .ToDictionary(d => d.DealerCode, d => d, StringComparer.OrdinalIgnoreCase);
        var scopedDealerCode = string.IsNullOrWhiteSpace(dealerCode) ? null : dealerCode!.Trim();

        var wantDetail = isGetDetail == "1";
        var wantSum = isGetSum == "1";
        var wantDealer = isGetDealer == "1";
        var isGuarantee = kind == "guarantee";

        // Dòng giao dịch đã gộp (1 guarantee hoặc 1 payment) — đủ để dựng cả Month/Sum/Dealer/Detail.
        var rows = new List<(string BankCodeParent, string DealerCode, DateTime MonthKey, decimal Amount, decimal SecondaryAmount, object DetailRow)>();

        if (isGuarantee)
        {
            var guarantees = await db.BankGuarantees.Where(g => g.OrgId == t.OrgId
                && g.Status == "A" && g.DateOpen >= from && g.DateOpen < to.AddDays(1)).AsNoTracking().ToListAsync();
            if (!string.IsNullOrWhiteSpace(guaranteeType)) guarantees = guarantees.Where(g => g.GuaranteeType == guaranteeType).ToList();
            if (scopedDealerCode != null) guarantees = guarantees.Where(g => string.Equals(g.DealerCode, scopedDealerCode, StringComparison.OrdinalIgnoreCase)).ToList();
            if (scopedBankCode != null) guarantees = guarantees.Where(g => string.Equals(g.BankCode, scopedBankCode, StringComparison.OrdinalIgnoreCase)).ToList();
            if (grtPaidStatus == "paid") guarantees = guarantees.Where(g => g.DateEnd != null).ToList();
            else if (grtPaidStatus == "unpaid") guarantees = guarantees.Where(g => g.DateEnd == null).ToList();

            var guaranteeIds = guarantees.Select(g => g.Id).ToHashSet();
            var activeDtls = (await db.BankGuaranteeDtls.Where(d => d.OrgId == t.OrgId && d.GuaranteeDetailStatus == "A").ToListAsync())
                .Where(d => guaranteeIds.Contains(d.GuaranteeId)).ToList();
            var vins = activeDtls.Select(d => d.VIN).Distinct().ToList();
            var carsByVin = (await db.CarVinMasters.Where(c => c.OrgId == t.OrgId && vins.Contains(c.VIN)).ToListAsync())
                .ToDictionary(c => c.VIN, StringComparer.OrdinalIgnoreCase);
            var dtlsByGuarantee = activeDtls.GroupBy(d => d.GuaranteeId).ToDictionary(g => g.Key, g => g.ToList());

            foreach (var g in guarantees)
            {
                // inner join Pmt_GuaranteeDetail (active) + Car_Car ⇒ cần ÍT NHẤT 1 dòng xe hợp lệ.
                if (!dtlsByGuarantee.TryGetValue(g.Id, out var dtls)) continue;
                string? carFlagIsHTC = null;
                var matched = false;
                foreach (var d in dtls)
                {
                    if (!carsByVin.TryGetValue(d.VIN, out var car)) continue;
                    carFlagIsHTC ??= car.FlagisHTC;
                    if (!string.IsNullOrWhiteSpace(flagIsHTC) && car.FlagisHTC != flagIsHTC) continue;
                    matched = true; break;
                }
                if (!matched) continue;

                bankByCode.TryGetValue(g.BankCode, out var mb);
                var bankCodeParent = mb?.BankCodeParent ?? g.BankCode;
                var monthKey = new DateTime(g.DateOpen!.Value.Year, g.DateOpen.Value.Month, 1);
                var fee = g.Fee ?? 0m;
                var totalAmountFee = g.TotalAmount * fee / 100m;
                rows.Add((bankCodeParent, g.DealerCode, monthKey, g.TotalAmount, totalAmountFee, new
                {
                    guaranteeNo = g.GuaranteeNo, bankGuaranteeNo = g.BankGuaranteeNo,
                    dealerName = dealerByCode.GetValueOrDefault(g.DealerCode)?.DealerName,
                    guaranteeType = g.GuaranteeType, dateOpen = g.DateOpen, dateEnd = g.DateEnd, guaranteeStatus = g.Status,
                    bankCode = g.BankCode, bankCodeParent, totalAmount = g.TotalAmount, fee, totalAmountFee,
                    flagIsHTC = carFlagIsHTC
                }));
            }
        }
        else // paymentloan
        {
            // 🔴 #B368 FIX-FORWARD (2026-10-06): fire trước dùng NHẦM BankPayment/BankPaymentCar — hai entity
            //   ĐÃ BỊ #203 đánh dấu CHẾT (không còn write-path nào ghi vào, xem /api/bankpms) từ TRƯỚC fire đó.
            //   Bảng SỐNG đúng nguồn Pmt_Payment/Pmt_PaymentDetail là PmtPayment/PmtPaymentDetail (#155/#203).
            //   Đổi lại cho đúng — nếu không, route này LUÔN rỗng trong thực tế dù code "chạy đúng" khi test.
            var payments = await db.PmtPayments.Where(p => p.OrgId == t.OrgId
                && p.Funds == "0" && p.PaymentStatus == "F"
                && p.PaymentEndDate != null && p.PaymentEndDate >= from && p.PaymentEndDate < to.AddDays(1)).AsNoTracking().ToListAsync();
            if (scopedDealerCode != null) payments = payments.Where(p => string.Equals(p.DealerCode, scopedDealerCode, StringComparison.OrdinalIgnoreCase)).ToList();
            if (scopedBankCode != null) payments = payments.Where(p => string.Equals(p.BankLending, scopedBankCode, StringComparison.OrdinalIgnoreCase)).ToList();

            var paymentNos = payments.Select(p => p.PaymentNo).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var paymentDtls = (await db.PmtPaymentDetails.Where(d => d.OrgId == t.OrgId).ToListAsync())
                .Where(d => paymentNos.Contains(d.PaymentNo)).ToList();
            var carIds = paymentDtls.Select(d => d.CarId).Distinct().ToList();
            var carsById = (await db.CarVinMasters.Where(c => c.OrgId == t.OrgId && c.CarId != null && carIds.Contains(c.CarId!)).ToListAsync())
                .ToDictionary(c => c.CarId!, StringComparer.OrdinalIgnoreCase);
            var dtlsByPayment = paymentDtls.GroupBy(d => d.PaymentNo, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.ToList(), StringComparer.OrdinalIgnoreCase);

            foreach (var p in payments)
            {
                // inner join Pmt_PaymentDetail + Car_Car ⇒ cần ÍT NHẤT 1 dòng xe hợp lệ.
                if (!dtlsByPayment.TryGetValue(p.PaymentNo, out var pdtls)) continue;
                string? carFlagIsHTC = null;
                var matched = false;
                foreach (var pd in pdtls)
                {
                    if (!carsById.TryGetValue(pd.CarId, out var car)) continue;
                    carFlagIsHTC ??= car.FlagisHTC;
                    if (!string.IsNullOrWhiteSpace(flagIsHTC) && car.FlagisHTC != flagIsHTC) continue;
                    matched = true; break;
                }
                if (!matched) continue;
                // inner join Mst_Bank theo BankCodeSend/BankCodeReceive ở câu detail nguồn — port chỉ cần bank
                // PHÁT HÀNH (BankLending) để gộp BankCodeParent, giữ BankCodeSend/Receive ở Detail để đối chiếu.
                bankByCode.TryGetValue(p.BankLending ?? "", out var mbLending);
                var bankCodeParent = mbLending?.BankCodeParent ?? p.BankLending ?? "";
                var monthKey = new DateTime(p.PaymentEndDate!.Value.Year, p.PaymentEndDate.Value.Month, 1);
                var totalAmount = p.TotalAmount ?? 0m;
                var interestRate = p.InterestRate ?? 0m;
                var totalInterestAmount = totalAmount * interestRate / 100m;
                bankByCode.TryGetValue(p.BankCodeReceive ?? "", out var mbReceive);
                bankByCode.TryGetValue(p.BankCodeSend ?? "", out var mbSend);
                rows.Add((bankCodeParent, p.DealerCode, monthKey, totalAmount, totalInterestAmount, new
                {
                    paymentNo = p.PaymentNo, paymentStatus = p.PaymentStatus,
                    bankCodeReceive = p.BankCodeReceive, bankNameReceive = mbReceive?.BankName,
                    bankCodeSend = p.BankCodeSend, bankNameSend = mbSend?.BankName, funds = p.Funds,
                    bankLending = p.BankLending, bankCodeParent, dealerCode = p.DealerCode,
                    dealerName = dealerByCode.GetValueOrDefault(p.DealerCode)?.DealerName,
                    paymentEndDate = p.PaymentEndDate, totalAmount,
                    interestRate, totalInterestAmount, flagIsHTC = carFlagIsHTC
                }));
            }
        }

        var monthRows = rows.Select(r => r.MonthKey).Distinct().OrderBy(m => m)
            .Select(m => (object)new { monthOpen = m }).ToArray();
        var detailRows = rows.Select(r => r.DetailRow).ToArray();

        object[] sumRows = Array.Empty<object>();
        object[] allMonthRows = Array.Empty<object>();
        object[] dealerRows = Array.Empty<object>();

        if (wantSum)
        {
            var totalAllByMonth = rows.GroupBy(r => r.MonthKey).ToDictionary(g => g.Key, g => g.Sum(x => x.Amount));
            var byBankMonth = rows.GroupBy(r => (r.BankCodeParent, r.MonthKey))
                .Select(g => new
                {
                    bankCodeParent = g.Key.BankCodeParent, monthOpen = g.Key.MonthKey,
                    totalAmount = g.Sum(x => x.Amount), secondarySum = g.Sum(x => x.SecondaryAmount)
                }).OrderBy(x => x.monthOpen).ToList();

            sumRows = byBankMonth.Select(x =>
            {
                var totalAll = totalAllByMonth.GetValueOrDefault(x.monthOpen);
                var marketPercent = totalAll != 0 ? x.totalAmount / totalAll * 100 : 0m;
                var avg = x.totalAmount != 0 ? x.secondarySum / x.totalAmount * 100 : 0m;
                bankByCode.TryGetValue(x.bankCodeParent, out var mb);
                return isGuarantee
                    ? (object)new { bankCodeParent = x.bankCodeParent, bankName = mb?.BankName, monthOpen = x.monthOpen, totalAmount = x.totalAmount, marketPercent, feeAvg = avg }
                    : new { bankCodeParent = x.bankCodeParent, bankName = mb?.BankName, monthOpen = x.monthOpen, totalAmount = x.totalAmount, marketPercent, interestRateAvg = avg };
            }).ToArray();

            // 🔴 _01_AllMonth CHỈ bản Guarantee có (nguồn comment hẳn ở bản PaymentLoan, #B368/#B369).
            //   Giữ ĐÚNG hành vi nguồn: MarketPercent/FeeAvg là TỔNG CỘNG DỒN các % theo-tháng (Sum), KHÔNG
            //   phải tính lại trung bình trọng số — số liệu kết quả có thể vượt 100%, đúng như SQL gốc.
            if (isGuarantee)
            {
                allMonthRows = byBankMonth.GroupBy(x => x.bankCodeParent).Select(g =>
                {
                    var totalAmount = g.Sum(x => x.totalAmount);
                    var marketPercentSum = g.Sum(x =>
                    {
                        var totalAll = totalAllByMonth.GetValueOrDefault(x.monthOpen);
                        return totalAll != 0 ? x.totalAmount / totalAll * 100 : 0m;
                    });
                    var feeAvgSum = g.Sum(x => x.totalAmount != 0 ? x.secondarySum / x.totalAmount * 100 : 0m);
                    return (object)new { bankCodeParent = g.Key, totalAmount, marketPercent = marketPercentSum, feeAvg = feeAvgSum };
                }).ToArray();
            }
        }

        if (wantDealer)
        {
            var totalAllByMonthDealer = rows.GroupBy(r => (r.MonthKey, r.DealerCode))
                .ToDictionary(g => g.Key, g => g.Sum(x => x.Amount));
            dealerRows = rows.GroupBy(r => (r.BankCodeParent, r.DealerCode, r.MonthKey))
                .Select(g => new
                {
                    bankCodeParent = g.Key.BankCodeParent, dealerCode = g.Key.DealerCode, monthOpen = g.Key.MonthKey,
                    totalAmount = g.Sum(x => x.Amount), secondarySum = g.Sum(x => x.SecondaryAmount)
                })
                .OrderBy(x => x.monthOpen)
                .Select(x =>
                {
                    var totalAll = totalAllByMonthDealer.GetValueOrDefault((x.monthOpen, x.dealerCode));
                    var marketPercent = totalAll != 0 ? x.totalAmount / totalAll * 100 : 0m;
                    var avg = x.totalAmount != 0 ? x.secondarySum / x.totalAmount * 100 : 0m;
                    bankByCode.TryGetValue(x.bankCodeParent, out var mb);
                    dealerByCode.TryGetValue(x.dealerCode, out var d);
                    return isGuarantee
                        ? (object)new { bankCodeParent = x.bankCodeParent, bankName = mb?.BankName, dealerCode = x.dealerCode, dealerName = d?.DealerName, monthOpen = x.monthOpen, totalAmount = x.totalAmount, marketPercent, feeAvg = avg }
                        : new { bankCodeParent = x.bankCodeParent, bankName = mb?.BankName, dealerCode = x.dealerCode, dealerName = d?.DealerName, monthOpen = x.monthOpen, totalAmount = x.totalAmount, marketPercent, interestRateAvg = avg };
                }).ToArray();
        }

        return Results.Ok(new
        {
            kind,
            banksInScope = banks.Count,
            dealersInScope = dealers.Count,
            Month = monthRows,                                  // Tables[0] — luôn có
            Detail = wantDetail ? detailRows : null,            // Pmt_Guarantee / Pmt_Payment
            Sum = wantSum ? sumRows : null,
            AllMonth = isGuarantee && wantSum ? allMonthRows : null,   // 🔴 CHỈ bản Guarantee có
            Dealer = wantDealer ? dealerRows : null,
            sixthScopeAxisNote = "TRUC PHAM VI THU SAU: Mst_Bank.BankBUPattern - PHAM VI THEO NGAN HANG. Sau BUPattern (dai ly), DealerCode (#B335), che cot IsHTCDirect (#B354), MBBankBUPattern (#B359) va ViewAbility_Get theo nha phan phoi (#B361) - day la truc thu SAU. VA NO KHONG BI TAT (khac #B359/#B361): dong param-runtime '--and (@strBankBUPattern is null or mb.BankBUCode like @strBankBUPattern)' BI COMMENT, nhung pham vi duoc DUNG LAI BANG CACH KHAC - ghep chuoi thu cong tu DB: zzzzClauseWhere_strBankBUPatternConditionList += \"mb.BankBUCode like '\" + ... (noi bang ' or '). BO LOC VAN CO HIEU LUC; chi doi tu PARAM RUNTIME sang NUONG CHUOI. BAI HOC QUY TRINH: thay dong pham vi bi comment CHUA DU de ket luan la lo - phai tim xem CO BAN DUNG LAI BANG CHUOI o cho khac khong.",
            quoteInsideSanitiserBugNote = "BUG THAT - DAU NHAY DONG BI DUA VAO TRONG LOI GOI BO CHUAN HOA, o CA HAI ban, moi ban 2 cho => tong 4 CHO, chung to DA DUOC CHEP: '... + TUtils.CUtils.StandardizeParam(dtDB_Mst_Bank.Rows[i][\"BankBUPattern\"] + \"'\");'. Dau nhay DONG CHUOI SQL nam BEN TRONG StandardizeParam(...). Dung phai la '... + StandardizeParam(row[\"BankBUPattern\"]) + \"'\";'. Neu StandardizeParam ESCAPE/NHAN DOI dau nhay (dung viec cua mot bo chuan hoa chong injection) thi NHAY DONG BI BIEN DANG => VO CU PHAP SQL => bao cao loi. Neu no KHONG dung toi dau nhay thi cau chay dung - nhung khi do BO CHUAN HOA KHONG BAO VE GI CA. HAI KHA NANG, CA HAI DEU SAI. KHONG TU VA.",
            goodParamPatternNote = "DOI CHUNG TOT NHAT CHO HO [BAKE-PARAM-MIX]: ngay trong CUNG CAU SQL nay, bon bo loc khac lam DUNG CACH - optional filter bang PARAM RUNTIME THAT: 'and (@strDateOpenFrom is null or t.DateOpen >= @strDateOpenFrom)', 'and (@strDateOpenTo is null or t.DateOpen <= @strDateOpenTo)', 'and (@strGuaranteeType is null or t.GuaranteeType like @strGuaranteeType)', 'and (@strFlagisHTC is null or cc.FlagisHTC = @strFlagisHTC)'. So thang voi #B365 ('and (N'@x' = '' or cot = '@x')' - NUONG): CUNG HE, CUNG MUC DICH, HAI CACH VIET; ban o day la ban DUNG. Khi de xuat sua #B365, DA CO SAN KHUON MAU TRONG CHINH MA NGUON NAY, khong can phat minh.",
            twinTableCountNote = "HAI SINH DOI LECH SO BANG TRA VE: ban Guarantee dat ten 5 bang (_Month, Pmt_Guarantee, _01, _01_AllMonth, _01_Dealer); ban PaymentLoan chi 4 - dong '//dsGetData.Tables[nIdxTable++].TableName = \"Rpt_PmtGuaranteeBankMarketSum_01_AllMonth\";' BI COMMENT va VAN MANG TEN CUA BAN GUARANTEE => CHIEU SAO CHEP XAC DINH DUOC (PaymentLoan chep tu Guarantee) VA hop dong API cua hai ban KHAC NHAU THAT.",
            argLabelWrongNote = "NHAN DOI SO SAI - ca thu TU ve nhan (sau #region #B365/#B366): o vo Guarantee, ', strPMGDateEndConditionList // strGuaranteeStatus' va ', strDateOpenFrom // strDateOpenTo'. DA KIEM DANH SACH THAM SO THAT cua ...01X: vi tri do dung la strPMGDateEndConditionList => WIRING DUNG, CHI NHAN SAI. Ghi la LOI NHAN, KHONG bao thanh loi truyen tham so.",
            rbacNote = "RBAC: myCommon_CheckHTCDirect / strBUPatternOfUser / MBBankBUPattern / myHTC_RemoveInfo_ = 0 HIT; '--and (@strDealerCode is null or t.DealerCode like @strDealerCode)' BI COMMENT va '//myCache_Mst_Distributor_ViewAbility_Get(...)' BI COMMENT; nhung zzzzClauseWhere_strDealerCodeConditionList (tu BuildClause, param @p) VAN SONG => loc theo DANH SACH DAI LY NGUOI DUNG CHON, cong loc THEO NGAN HANG => KHONG phai lo, nhung pham vi den tu THAM SO, khong tu QUYEN cua user.",
            gapFixNote = "#B368/#B369 DONG NO (2026-10-06): BankGuarantee+BankGuaranteeDtl / BankPayment+BankPaymentCar / MstBank.BankBUPattern NAY DA DU entity => tra du so lieu thi phan (Month/Detail/Sum/AllMonth/Dealer) thay vi khung rong. DON GIAN HOA pham vi ngan hang: loc TRUC TIEP theo BankCode khop tham so 'bankCode' (KHONG tai hien chuoi BankBUCode LIKE BankBUPattern noi tay cua nguon - tranh lap lai bug nhay-dong-long #B368). 'grtPaidStatus' (paid/unpaid) la tham so MOI thay cho chuoi dieu kien tho nguon gui qua strPMGDateEndConditionList. AllMonth (chi ban Guarantee) GIU DUNG hanh vi nguon: MarketPercent/FeeAvg la TONG CONG DON cac % theo-thang (Sum cua Sum), KHONG phai tinh lai trung binh trong so - so co the vuot 100%, dung nhu SQL goc.",
            fixForwardNote = "SUA TIEP (2026-10-06, cung ngay): ban 'paymentloan' luc dau DUNG NHAM BankPayment/BankPaymentCar - hai entity DA bi #203 (tu TRUOC) danh dau CHET (khong con write-path nao ghi vao, xem /api/bankpms chi ghi PmtPayment/PmtPaymentDetail). Phat hien khi quet debtNote khac va doc lai code cu - DOI SANG PmtPayment/PmtPaymentDetail (dung nguon Pmt_Payment/Pmt_PaymentDetail, #155/#203). Ban 'guarantee' (BankGuarantee/BankGuaranteeDtl) KHONG bi anh huong - van la entity SONG (xem /api/bankgrts hoac POST tuong duong ghi vao do)."
        });
    }

    // ===== #B356/#B357 BACKORDER HTC — CẶP GOM THEO SPEC / THEO ĐẠI LÝ, DÙNG CHUNG MỘT BUILDER
    //       (`RptStatistic_HTCBackOrder_SpecCode_01_WH_New20181119` /
    //        `…_Dealer_01_WH_New20181119`, `DataWH/Biz.HTC.WH.cs`
    //        + builder chung `RptStatistic_HTCBackOrder_Util01_BuildSqlAndGetData_WH`,
    //          `TERP.BizHTC/BizHTC.Report.cs:8538`) =====
    // **3B khớp cả 2 máy (4 md5)**:
    //   SpecCode01 laptop `166225,166348` ≡ 150 `166230,166353` ⇒ **`72012caddbd68bb08253d391dc9c0d31`**
    //   Dealer01   laptop `166349,166471` ≡ 150 `166354,166476` ⇒ **`871c14d0238f6b17c8d36ece71a95ee3`**
    //   Builder chung (`BizHTC.Report.cs`, **KHÔNG lệch offset**, 39863 dòng cả 2 máy)
    //              `8538,8820` ⇒ **`47ecb8ab20553c3fff5553c700a8d9e6`**
    //
    // ✅ **HAI HÀM CHỈ LÀ VỎ MỎNG (~123 dòng), TOÀN BỘ LOGIC Ở BUILDER CHUNG** — khác biệt duy nhất là
    //   **một đối số `strGroupByClause`**:
    //     SpecCode01 → `"t.MCSSpecCode, t.MCSSpecDescription"`
    //     Dealer01   → `"t.CCDealerCode, t.CCDealerName"`
    //   ⇒ Đây là **cách tổ chức ĐÚNG** (một nguồn sự thật, hai mặt gom) — đối lập hẳn với các cặp sinh đôi
    //     **chép tay rồi trôi lệch** đã gặp (#B332 HMC V1/V2, #B344/#B345 DriveTest/CtmVisit,
    //     #B348/#B349 Retail01/InStock01). **Điểm sáng về kiến trúc.**
    //
    // 🔴🔴 **`GROUP BY` NƯỚNG THẲNG VÀO SQL, KHÔNG WHITELIST — RỦI RO TIỀM ẨN, CHƯA KHAI THÁC ĐƯỢC**:
    //     `, "zzzzClauseColumn_GroupByRpt", **strGroupByClause**`  ← tham số chuỗi, `Replace` thẳng
    //   ⇒ Khác #B329 (`RptStatistic_HTCStockOut02`) nơi cột gom **có danh sách trắng 7 cột**. Ở đây builder
    //     nhận **chuỗi tự do**. ✅ Đã đếm **cả 4 nơi gọi** (2 bản WH `Biz.HTC.WH.cs:166287/:166411`,
    //     2 bản non-WH `BizHTC.Report.cs:8882/:9007`) — **tất cả đều truyền HẰNG chữ**, không có đường nào
    //     dẫn từ đầu vào người dùng ⇒ **hiện KHÔNG khai thác được**. 📌 Nhưng đây là **builder dùng chung**:
    //     thêm một nơi gọi truyền chuỗi từ client là có injection ngay. Ghi nợ, **không tự thêm whitelist**.
    //
    // 🔴🔴 **BẢN WH HARD-CODE TÊN HÀM CỦA BẢN KHÔNG-WH VÀO LOG**:
    //     bản WH:     `RptStatistic_HTCBackOrder_Util01_BuildSqlAndGetData_WH(…, "**RptStatistic_HTCBackOrder_SpecCode_01**" /*strFunctionName*/, …, strFunctionName /*strTableName_Summary*/, …)`
    //     bản non-WH: `…(…, strFunctionName /*strFunctionName*/, …, strFunctionName /*strTableName_Summary*/, …)`
    //   ⇒ Ở bản WH, tên dùng cho **log lỗi và khoá debug `strSql_<tên>`** bị **ghi cứng thành tên bản
    //     KHÔNG-WH**, trong khi **tên bảng trả về** vẫn là `…_WH`.
    //   ⇒ **Log của hai bản trùng khoá nhau** ⇒ khi tra log/`myDebug_SaveSql` **không phân biệt được request
    //     đến từ bản Main hay bản WH**. Cùng họ "nhãn lệch với thứ nó mô tả" (#B351 nhãn ngày, #B269 `…Name`
    //     nhận `…Code`). **KHÔNG tự vá.**
    //
    // ✅ **RBAC tổ hợp (3)**: `inner join Mst_Dealer md on cc.DealerCode = md.DealerCode and
    //   (md.BUCode like @strBUPatternOfUser)`; `myCommon_CheckHTCDirect` = **0 hit** ở cả vỏ lẫn builder.
    //   ⚠️ Theo luật mới `C0-…tricesimusoctavus`: đã grep thêm `myHTC_RemoveInfo_` / `myCommon_IsHTCDirect`
    //     trong builder ⇒ **không có** ⇒ kết luận (3) đứng vững (có lọc dòng, không che cột).
    // ✅ **`_dbAction` ĐƯỢC DÙNG THẬT**: `dsResult = _dbAction.ExecQuery(…)` với `_dbWH` truyền vào từ bản WH
    //   ⇒ **đối chứng tốt** cho #B245 (nơi `_dbAction` bị nhận rồi **bỏ qua**, khiến bản `_WH` đọc DB Main).
    // ✅ Câu debug `--select null tbl_Car_Car_Filter, …` **được comment** (mức (b)); số bảng động xử bằng
    //   **con trỏ `nIdx`** theo `if (@strIsGetDetail = '1')` (kiểu 3) ⇒ đúng.
    // 🔴 Tầng tiền: `CachingForPaymentTotal(…, "'A', 'F'")` cho tổng và `(…, "'A','F'", true)` cho cọc
    //   ⇒ **cả hai đều tính tiền MỚI DUYỆT**, khác #B351 nơi nhánh cọc chỉ lấy `'F'` (đã nổi tài khoản).
    // 🔴 `Thread.Sleep(4000)` trên đường thành công ở **cả hai** vỏ — **không port**.
    // ⚠️ **NỢ**: `zzzzClauseJoin_ToGet_CT_DealerContractDetail` và tầng caching thanh toán đầy đủ chưa có
    //   ⇒ các cột tiền/hợp đồng để **NULL**, chỉ trả khung gom + số lượng. **Không đoán.**
    internal static async Task<IResult> HtcBackOrder01Async(
        AppDbContext db, ITenantContext t, string groupBy, string? isGetDetail, string? buPattern)
    {
        var asOf = DateTime.Today;

        // ✅ RBAC tổ hợp (3) — lọc dòng bằng BUPattern (builder chung không có cổng, cũng không che cột).
        var pattern = string.IsNullOrWhiteSpace(buPattern) ? null : buPattern.Trim().TrimEnd('%').ToUpperInvariant();
        var dealers = (await db.Dealers.Where(d => d.OrgId == t.OrgId).AsNoTracking().ToListAsync())
            .Where(d => pattern == null || (d.BUCode ?? "").ToUpperInvariant().StartsWith(pattern))
            .ToDictionary(d => d.DealerCode, d => d, StringComparer.OrdinalIgnoreCase);

        // Kỹ thuật lọc ngược Car_DeliveryOrderDetail cdod: loại xe đã DeliveryOutDate <= hôm nay và ConfirmStatus in ('A','F')
        var deliveredCarIds = (await db.DeliveryOrderCars
            .Where(d => d.OrgId == t.OrgId
                && (d.ConfirmStatus == "A" || d.ConfirmStatus == "F")
                && d.DeliveryOutDate != null && d.DeliveryOutDate <= asOf)
            .Select(d => d.CarId ?? d.Vin)
            .ToListAsync()).ToHashSet();

        var cvs = (await db.CarVinMasters.Where(v => v.OrgId == t.OrgId && (v.FlagActive ?? "1") == "1").ToListAsync())
            .Where(v => v.DealerCode != null && dealers.ContainsKey(v.DealerCode)
                        && !deliveredCarIds.Contains(v.CarId ?? v.VIN)).ToList();
        var specs = (await db.CarSpecs.Where(s => s.OrgId == t.OrgId).AsNoTracking().ToListAsync())
            .GroupBy(s => s.SpecCode).ToDictionary(g => g.Key, g => g.First());

        var carIds = cvs.Select(v => v.CarId ?? v.VIN).Distinct().ToList();

        // Tầng tiền: CachingForPaymentTotal ('A','F') cho tổng và ('A','F', true) cho cọc
        var payTotals = await CachingForPaymentTotalAsync(db, t.OrgId, carIds, new[] { "A", "F" }, false);
        var payDeposits = await CachingForPaymentTotalAsync(db, t.OrgId, carIds, new[] { "A", "F" }, true);

        // Pmt_GuaranteeDetail / Pmt_Guarantee: trạng thái 'A','F'
        var grtRows = await (from d in db.BankGuaranteeDtls
                             join h in db.BankGuarantees on d.GuaranteeId equals h.Id
                             where d.OrgId == t.OrgId && h.OrgId == t.OrgId
                                   && (d.GuaranteeDetailStatus == "A" || d.GuaranteeDetailStatus == "F")
                                   && (h.Status == "A" || h.Status == "F")
                                   && carIds.Contains(d.CarId ?? d.VIN)
                             select new { Key = d.CarId ?? d.VIN, d.GrtValue }).ToListAsync();
        var grtByCar = grtRows.GroupBy(x => x.Key).ToDictionary(g => g.Key, g => g.Sum(x => x.GrtValue));

        // SalesOrderLines (osod.DepositDutyEndDate):
        var soCodes = cvs.Select(v => v.SOCode).Where(x => !string.IsNullOrEmpty(x)).Distinct().ToList();
        var soHeads = (await db.SalesOrders
            .Where(s => s.OrgId == t.OrgId && soCodes.Contains(s.SoCode))
            .ToListAsync())
            .ToDictionary(s => s.Id, s => s.SoCode);
        var soHeadIds = soHeads.Keys.ToList();
        var soLines = await db.SalesOrderLines
            .Where(l => l.OrgId == t.OrgId && (soHeadIds.Contains(l.SalesOrderId) || (l.CarId != null && carIds.Contains(l.CarId))))
            .AsNoTracking().ToListAsync();
        var soLineByCar = cvs.ToDictionary(
            v => v.CarId ?? v.VIN,
            v => soLines.FirstOrDefault(l => (l.CarId != null && l.CarId == (v.CarId ?? v.VIN))
                                          || (soHeads.TryGetValue(l.SalesOrderId, out var code) && code == v.SOCode
                                              && (v.SpecCode == null || l.SpecCode == v.SpecCode))));

        var detail = cvs.Select(v =>
        {
            var carKey = v.CarId ?? v.VIN;
            var unitPrice = v.UnitPriceActual ?? 0m;
            var pTot = payTotals.TryGetValue(carKey, out var pt) ? (decimal?)pt.AmountTotal : null;
            var pDep = payDeposits.TryGetValue(carKey, out var pd) ? (decimal?)pd.AmountTotal : null;
            var grtVal = grtByCar.TryGetValue(carKey, out var gv) ? gv : 0m;

            var soLine = soLineByCar.TryGetValue(carKey, out var sol) ? sol : null;
            var dutyEndDate = soLine?.DepositDutyEndDate;
            var dutyDays = dutyEndDate == null ? 0 : (int)(asOf - dutyEndDate.Value.Date).TotalDays;
            var dutyCompletedPercent = unitPrice == 0m ? 0m : Math.Round(((pDep ?? 0m) + grtVal) * 100m / unitPrice, 2);

            return new
            {
                v.CarId, v.VIN, v.ModelCode, v.SpecCode, v.ColorCode,
                CCDealerCode = v.DealerCode,
                CCDealerName = v.DealerCode != null && dealers.TryGetValue(v.DealerCode, out var d) ? d.DealerName : null,
                MCSSpecCode = v.SpecCode,
                MCSSpecDescription = v.SpecCode != null && specs.TryGetValue(v.SpecCode, out var sp) ? sp.SpecDesc : null,
                PaymentTotal = pTot,
                DepositTotal = pDep,
                GuaranteeValue = grtVal,
                DepositDutyEndDate = dutyEndDate,
                DutyDays = dutyDays,
                DutyCompletedPercent = dutyCompletedPercent,
                Total = 1.0m,
                // 15 bucket flags:
                DutyCompletedPercent_000 = dutyCompletedPercent <= 0m ? 1 : 0,
                DutyCompletedPercent_099 = dutyCompletedPercent > 0m && dutyCompletedPercent < 100m ? 1 : 0,
                DutyCompletedPercent_100 = dutyCompletedPercent >= 100m ? 1 : 0,
                DutyCompletedPercent_099X = dutyCompletedPercent < 100m ? 1 : 0,
                DutyCompletedPercent_100X = 1,
                DutyCompletedPercent_100_00_15 = dutyCompletedPercent >= 100m && dutyDays <= 15 ? 1 : 0,
                DutyCompletedPercent_100_16_30 = dutyCompletedPercent >= 100m && dutyDays >= 16 && dutyDays <= 30 ? 1 : 0,
                DutyCompletedPercent_100_31_45 = dutyCompletedPercent >= 100m && dutyDays >= 31 && dutyDays <= 45 ? 1 : 0,
                DutyCompletedPercent_100_46_60 = dutyCompletedPercent >= 100m && dutyDays >= 46 && dutyDays <= 60 ? 1 : 0,
                DutyCompletedPercent_100_61_zz = dutyCompletedPercent >= 100m && dutyDays >= 61 ? 1 : 0,
                DutyCompletedPercent_099_00_15 = dutyCompletedPercent < 100m && dutyDays <= 15 ? 1 : 0,
                DutyCompletedPercent_099_16_30 = dutyCompletedPercent < 100m && dutyDays >= 16 && dutyDays <= 30 ? 1 : 0,
                DutyCompletedPercent_099_31_45 = dutyCompletedPercent < 100m && dutyDays >= 31 && dutyDays <= 45 ? 1 : 0,
                DutyCompletedPercent_099_46_60 = dutyCompletedPercent < 100m && dutyDays >= 46 && dutyDays <= 60 ? 1 : 0,
                DutyCompletedPercent_099_61_zz = dutyCompletedPercent < 100m && dutyDays >= 61 ? 1 : 0
            };
        }).ToList();

        // 🔴 GROUP BY của nguồn là CHUỖI nướng thẳng; port chỉ nhận đúng HAI mặt gom mà 4 nơi gọi dùng.
        var summary = groupBy == "spec"
            ? detail.GroupBy(x => new { x.MCSSpecCode, x.MCSSpecDescription })
                    .Select(g => new
                    {
                        Key1 = g.Key.MCSSpecCode, Key2 = g.Key.MCSSpecDescription,
                        GroupByColumns = "t.MCSSpecCode, t.MCSSpecDescription",
                        Qty = g.Count(),
                        DutyCompletedPercent_000 = g.Sum(x => x.DutyCompletedPercent_000),
                        DutyCompletedPercent_099 = g.Sum(x => x.DutyCompletedPercent_099),
                        DutyCompletedPercent_100 = g.Sum(x => x.DutyCompletedPercent_100),
                        DutyCompletedPercent_099X = g.Sum(x => x.DutyCompletedPercent_099X),
                        DutyCompletedPercent_100X = g.Sum(x => x.DutyCompletedPercent_100X),
                        DutyCompletedPercent_100_00_15 = g.Sum(x => x.DutyCompletedPercent_100_00_15),
                        DutyCompletedPercent_100_16_30 = g.Sum(x => x.DutyCompletedPercent_100_16_30),
                        DutyCompletedPercent_100_31_45 = g.Sum(x => x.DutyCompletedPercent_100_31_45),
                        DutyCompletedPercent_100_46_60 = g.Sum(x => x.DutyCompletedPercent_100_46_60),
                        DutyCompletedPercent_100_61_zz = g.Sum(x => x.DutyCompletedPercent_100_61_zz),
                        DutyCompletedPercent_099_00_15 = g.Sum(x => x.DutyCompletedPercent_099_00_15),
                        DutyCompletedPercent_099_16_30 = g.Sum(x => x.DutyCompletedPercent_099_16_30),
                        DutyCompletedPercent_099_31_45 = g.Sum(x => x.DutyCompletedPercent_099_31_45),
                        DutyCompletedPercent_099_46_60 = g.Sum(x => x.DutyCompletedPercent_099_46_60),
                        DutyCompletedPercent_099_61_zz = g.Sum(x => x.DutyCompletedPercent_099_61_zz)
                    }).ToList()
            : detail.GroupBy(x => new { x.CCDealerCode, x.CCDealerName })
                    .Select(g => new
                    {
                        Key1 = g.Key.CCDealerCode, Key2 = g.Key.CCDealerName,
                        GroupByColumns = "t.CCDealerCode, t.CCDealerName",
                        Qty = g.Count(),
                        DutyCompletedPercent_000 = g.Sum(x => x.DutyCompletedPercent_000),
                        DutyCompletedPercent_099 = g.Sum(x => x.DutyCompletedPercent_099),
                        DutyCompletedPercent_100 = g.Sum(x => x.DutyCompletedPercent_100),
                        DutyCompletedPercent_099X = g.Sum(x => x.DutyCompletedPercent_099X),
                        DutyCompletedPercent_100X = g.Sum(x => x.DutyCompletedPercent_100X),
                        DutyCompletedPercent_100_00_15 = g.Sum(x => x.DutyCompletedPercent_100_00_15),
                        DutyCompletedPercent_100_16_30 = g.Sum(x => x.DutyCompletedPercent_100_16_30),
                        DutyCompletedPercent_100_31_45 = g.Sum(x => x.DutyCompletedPercent_100_31_45),
                        DutyCompletedPercent_100_46_60 = g.Sum(x => x.DutyCompletedPercent_100_46_60),
                        DutyCompletedPercent_100_61_zz = g.Sum(x => x.DutyCompletedPercent_100_61_zz),
                        DutyCompletedPercent_099_00_15 = g.Sum(x => x.DutyCompletedPercent_099_00_15),
                        DutyCompletedPercent_099_16_30 = g.Sum(x => x.DutyCompletedPercent_099_16_30),
                        DutyCompletedPercent_099_31_45 = g.Sum(x => x.DutyCompletedPercent_099_31_45),
                        DutyCompletedPercent_099_46_60 = g.Sum(x => x.DutyCompletedPercent_099_46_60),
                        DutyCompletedPercent_099_61_zz = g.Sum(x => x.DutyCompletedPercent_099_61_zz)
                    }).ToList();

        return Results.Ok(new
        {
            count = summary.Count,
            tblDetail = isGetDetail == "1" ? detail : null,   // chỉ khi @strIsGetDetail = '1'
            dt_Car_Car_Detail = isGetDetail == "1" ? detail : null,
            Summary = summary,
            RptStatistic_HTCBackOrder_SpecCode_01 = groupBy == "spec" ? summary : null,
            RptStatistic_HTCBackOrder_Dealer_01 = groupBy == "dealer" ? summary : null,
            sharedBuilderNote = "HAI HAM CHI LA VO MONG (~123 dong), TOAN BO LOGIC O BUILDER CHUNG RptStatistic_HTCBackOrder_Util01_BuildSqlAndGetData_WH (BizHTC.Report.cs:8538). Khac biet DUY NHAT la mot doi so strGroupByClause: SpecCode01 -> 't.MCSSpecCode, t.MCSSpecDescription'; Dealer01 -> 't.CCDealerCode, t.CCDealerName'. Day la CACH TO CHUC DUNG (mot nguon su that, hai mat gom) - doi lap han voi cac cap sinh doi CHEP TAY ROI TROI LECH da gap (#B332 HMC V1/V2, #B344/#B345 DriveTest/CtmVisit, #B348/#B349 Retail01/InStock01). DIEM SANG VE KIEN TRUC.",
            groupByInjectionNote = "GROUP BY NUONG THANG VAO SQL, KHONG WHITELIST - RUI RO TIEM AN, CHUA KHAI THAC DUOC: ', \"zzzzClauseColumn_GroupByRpt\", strGroupByClause' - tham so chuoi, Replace thang. Khac #B329 noi cot gom CO DANH SACH TRANG 7 cot. DA DEM CA 4 NOI GOI (2 ban WH Biz.HTC.WH.cs:166287/:166411, 2 ban non-WH BizHTC.Report.cs:8882/:9007) - TAT CA deu truyen HANG CHU, khong co duong nao dan tu dau vao nguoi dung => HIEN KHONG KHAI THAC DUOC. Nhung day la BUILDER DUNG CHUNG: them mot noi goi truyen chuoi tu client la co injection ngay. Ghi no, KHONG tu them whitelist.",
            logNameMismatchNote = "BAN WH HARD-CODE TEN HAM CUA BAN KHONG-WH VAO LOG: ban WH goi builder voi '\"RptStatistic_HTCBackOrder_SpecCode_01\"' (hoac ..._Dealer_01) lam strFunctionName, trong khi truyen strFunctionName cuc bo (la ..._WH) lam strTableName_Summary; ban non-WH truyen strFunctionName cho CA HAI. => O ban WH, ten dung cho LOG LOI va khoa debug 'strSql_<ten>' bi GHI CUNG THANH TEN BAN KHONG-WH, trong khi TEN BANG TRA VE van la ..._WH => LOG CUA HAI BAN TRUNG KHOA NHAU => tra log/myDebug_SaveSql KHONG PHAN BIET DUOC request den tu ban Main hay ban WH. Cung ho 'nhan lech voi thu no mo ta' (#B351 nhan ngay, #B269 ...Name nhan ...Code). KHONG TU VA.",
            rbacNote = "RBAC to hop (3): 'inner join Mst_Dealer md on cc.DealerCode = md.DealerCode and (md.BUCode like @strBUPatternOfUser)'; myCommon_CheckHTCDirect = 0 hit o ca vo lan builder. Theo luat moi C0-...tricesimusoctavus: DA GREP THEM myHTC_RemoveInfo_ / myCommon_IsHTCDirect trong builder => KHONG CO => ket luan (3) dung vung (co loc dong, khong che cot).",
            dbActionNote = "_dbAction DUOC DUNG THAT: 'dsResult = _dbAction.ExecQuery(...)' voi _dbWH truyen vao tu ban WH => DOI CHUNG TOT cho #B245 (noi _dbAction bi nhan roi BO QUA, khien ban _WH doc DB Main).",
            paymentTierNote = "Tang tien: CachingForPaymentTotal(..., \"'A', 'F'\") cho tong va (..., \"'A','F'\", true) cho coc => CA HAI deu tinh tien MOI DUYET, khac #B351 noi nhanh coc chi lay 'F' (da noi tai khoan).",
            debtNote = "ĐÃ TRẢ NỢ: CachingForPaymentTotal (PaymentTotal), CachingForPayment_Deposit (DepositTotal), BankGuarantees/BankGuaranteeDtls (pmgd.GuaranteeValue) và SalesOrderLines (DepositDutyEndDate, DutyDays, 15 bucket columns) đã được liên kết và tính toán đầy đủ."
        });
    }


    // Thân chung: nguồn có hai hàm riêng nhưng chỉ khác giá trị đích ("A" vs "C"); cả hai đòi phiếu đang "P".
    internal static async Task<IResult> DlrCancelSetStatus(DlrContractCancelMultiDto dto, string target, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user)
    {
        var nos = (dto.ContractCNos ?? new()).Select(x => (x ?? "").Trim()).Where(x => x.Length > 0).Distinct().ToList();
        if (nos.Count == 0) return Results.BadRequest(new { error = "Chưa chọn phiếu nào." });
        var rows = await db.DlrContractCancels.Where(x => x.OrgId == t.OrgId && nos.Contains(x.ContractCNo)).ToListAsync();
        var missing = nos.Except(rows.Select(r => r.ContractCNo)).ToList();
        if (missing.Count > 0) return Results.BadRequest(new { error = $"Không có phiếu: {string.Join(", ", missing.Take(10))}." });
        var bad = rows.Where(r => r.ContractCancelStatus != "P").Select(r => $"{r.ContractCNo}({r.ContractCancelStatus})").ToList();
        if (bad.Count > 0) return Results.BadRequest(new { error = $"Phiếu không ở 'P': {string.Join(", ", bad.Take(10))}." });

        var now = DateTime.Now;
        var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
        foreach (var r in rows)
        {
            r.ContractCancelStatus = target;
            r.ApprovedDate = now; r.ApprovedBy = who;   // nguồn ghi chung cột này cho cả duyệt lẫn huỷ
            r.LogLUDateTime = now; r.LogLUBy = who;
        }
        var dtls = await db.DlrContractCancelDtls.Where(d => d.OrgId == t.OrgId && nos.Contains(d.ContractCNo)).ToListAsync();
        foreach (var d in dtls) { d.ContractCancelDtlStatus = target; d.LogLUDateTime = now; d.LogLUBy = who; }
        await db.SaveChangesAsync();
        return Results.Ok(new { count = rows.Count, status = target, detailsSynced = dtls.Count });
    }


    internal static readonly Func<MaintainTaskItemDto, AppDbContext, ITenantContext, System.Security.Claims.ClaimsPrincipal, Task<IResult>> handleCreateMaintainTaskItem = async (MaintainTaskItemDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
    {
        var tk = (dto.MtnTkCode ?? "").Trim();
        var item = (dto.MtnTkItemCode ?? "").Trim();
        if (string.IsNullOrWhiteSpace(tk))
            return Results.BadRequest(new { error = "ErrHTC.MSG_WARNING_EMPTY_VALUE", message = "Mã gói bảo dưỡng rỗng." });
        if (string.IsNullOrWhiteSpace(item))
            return Results.BadRequest(new { error = "ErrHTC.MSG_WARNING_EMPTY_VALUE", message = "Mã hạng mục rỗng." });
        var name = (dto.MtnTkItemName ?? "").Trim();
        if (string.IsNullOrWhiteSpace(name))
            return Results.BadRequest(new { error = "ErrHTC.Mst_MaintainTaskItem_Create_InvalidMtnTkItemName", message = "Tên hạng mục rỗng." });
        if (!string.IsNullOrWhiteSpace(dto.FlagActive) && dto.FlagActive.Trim() is not ("0" or "1"))
            return Results.BadRequest(new { error = "ErrHTC.CommonAppData_InvalidFlagActiveMstMaintainNotMatch", message = "FlagActive chỉ nhận 0/1." });

        if (await db.MstMaintainTaskItems.AnyAsync(x => x.OrgId == t.OrgId && x.MtnTkCode == tk && x.MtnTkItemCode == item))
            return Results.Conflict(new { error = "ErrHTC.CommonAppData_MstMaintainTaskItemExist", message = $"Hạng mục {item} đã có trong gói {tk}." });

        var actor = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
        var now = DateTime.Now;
        var row = new MstMaintainTaskItem
        {
            OrgId = t.OrgId,
            MtnTkCode = tk,
            MtnTkItemCode = item,
            MtnTkItemName = name,
            ViewIdx = dto.ViewIdx,
            FlagActive = string.IsNullOrWhiteSpace(dto.FlagActive) ? "1" : dto.FlagActive.Trim(),
            CreatedDate = dto.CreatedDate ?? now,
            CreatedBy = dto.CreatedBy ?? actor,
            LogLUDateTime = dto.LogLUDateTime ?? now,
            LogLUBy = dto.LogLUBy ?? actor,
            CreatedAt = now,
            UpdatedAt = now
        };
        db.MstMaintainTaskItems.Add(row);
        await db.SaveChangesAsync();
        return Results.Ok(new
        {
            row.Id, row.MtnTkCode, row.MtnTkItemCode, row.MtnTkItemName, row.ViewIdx,
            row.FlagActive, row.CreatedDate, row.CreatedBy, row.LogLUDateTime, row.LogLUBy,
            row.CreatedAt, row.UpdatedAt, isNew = true
        });
    };


    internal static readonly Func<string?, string?, MaintainTaskItemDto, AppDbContext, ITenantContext, System.Security.Claims.ClaimsPrincipal, Task<IResult>> handleUpdateMaintainTaskItem = async (string? keyTk, string? keyItem, MaintainTaskItemDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
    {
        var tk = (!string.IsNullOrWhiteSpace(keyTk) ? keyTk : dto.MtnTkCode ?? "").Trim();
        var item = (!string.IsNullOrWhiteSpace(keyItem) ? keyItem : dto.MtnTkItemCode ?? "").Trim();
        var row = await db.MstMaintainTaskItems.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.MtnTkCode == tk && x.MtnTkItemCode == item);
        if (row is null)
            return Results.NotFound(new { error = "ErrHTC.CommonAppData_MstMaintainTaskItemNotFound", mtnTkCode = tk, mtnTkItemCode = item });

        if (dto.MtnTkItemName is not null && string.IsNullOrWhiteSpace(dto.MtnTkItemName))
            return Results.BadRequest(new { error = "ErrHTC.Mst_MaintainTaskItem_Update_InvalidMtnTkItemName", message = "Tên hạng mục không được rỗng." });
        if (!string.IsNullOrWhiteSpace(dto.FlagActive) && dto.FlagActive.Trim() is not ("0" or "1"))
            return Results.BadRequest(new { error = "ErrHTC.CommonAppData_InvalidFlagActiveMstMaintainNotMatch", message = "FlagActive chỉ nhận 0/1." });

        var actor = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
        var now = DateTime.Now;
        if (dto.MtnTkItemName is not null) row.MtnTkItemName = dto.MtnTkItemName.Trim();
        if (dto.ViewIdx.HasValue) row.ViewIdx = dto.ViewIdx;
        if (!string.IsNullOrWhiteSpace(dto.FlagActive)) row.FlagActive = dto.FlagActive.Trim();
        row.LogLUDateTime = now;
        row.LogLUBy = actor;
        row.UpdatedAt = now;
        await db.SaveChangesAsync();
        return Results.Ok(new
        {
            row.Id, row.MtnTkCode, row.MtnTkItemCode, row.MtnTkItemName, row.ViewIdx,
            row.FlagActive, row.CreatedDate, row.CreatedBy, row.LogLUDateTime, row.LogLUBy,
            row.CreatedAt, row.UpdatedAt
        });
    };


    internal static readonly Func<string, string, AppDbContext, ITenantContext, Task<IResult>> handleDeleteMaintainTaskItem = async (string tk, string item, AppDbContext db, ITenantContext t) =>
    {
        var row = await db.MstMaintainTaskItems.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.MtnTkCode == tk && x.MtnTkItemCode == item);
        if (row is null)
            return Results.NotFound(new { error = "ErrHTC.CommonAppData_MstMaintainTaskItemNotFound", mtnTkCode = tk, mtnTkItemCode = item });
        db.MstMaintainTaskItems.Remove(row);
        await db.SaveChangesAsync();
        return Results.Ok(new { deleted = $"{tk}/{item}" });
    };


    // #5364 — Guard CHUNG (đúng chuỗi myDealerSales_CheckDeal): coi FlagInitDeal NULL như "0" (được sửa — Mini
    // chưa model bước khởi tạo xong), chỉ chặn khi có giá trị tường minh khác "0".
    internal static bool DealLocked(DealerDeal d) => (d.FlagInitDeal ?? "0") != "0";


    // ===== Duyệt tự động đơn hàng theo luật (D4OSORA, FrmDuyetTuDongDonHang, 2010.HTC/Sales/Upgrade) =====
    // #5481 — STUB, CHƯA ĐÚNG THUẬT TOÁN. LIVE biz = DMS40_Ord_SalesOrderRoot_ApprAuto_New20210522
    // (BizHTC.Order.cs:28-1477, qua WSHTC.asmx.cs:20946) — thuật toán PHÂN BỔ CUNG-CẦU 2 vòng (Supply1/
    // Supply2) theo rule, dài ~1450 dòng gọi >=6 hàm con riêng. RuleCancel KHÔNG PHẢI "hủy" — nguồn thật
    // (Appr_SaveFinishAutoX, :441-509) chỉ chuyển SO SOType=Plan, LUDTime cách đây 2->1 tháng, loại trừ
    // Cancel/Finished/Pending, sang FINISHED (tự đóng đơn cũ không ai xử lý) — route dưới đây đang hủy/duyệt
    // BLANKET mọi SO Status=="P", sai ngữ nghĩa cả 2 nhánh. Xem docstring Models/Entities.cs:Dms40SoRootApproval
    // để biết chi tiết + lý do CHƯA port đủ trong 1 đơn vị DoD (tránh half-implement thuật toán phức tạp).
    internal static readonly string[] _d4OsoraRules = { "Rule1", "Rule2", "Rule2A", "Rule3", "RuleCancel" };


    // ===== 🔴 LỊCH SỬ DI CHUYỂN KHO của xe (Sto_StorageTransaction — 2010.HTC ERP.V15.DataWH) =====
    // Port cũ THIẾU HOÀN TOÀN bảng này. Nguồn: Biz.HTC.WH.cs — Sto_StorageTransaction_AddX/_Check (bản máy 150).
    internal static readonly Dictionary<string, string> storageRefTypeNames = new Dictionary<string, string>
    {
        ["PL"] = "Packing list",
        ["BBGN"] = "Biên bản giao nhận",
    };


    // Dấu ngăn của nguồn là `|`; chấp nhận thêm `,` để client hiện tại không vỡ (khác biệt CÓ Ý).
    internal static List<string> SplitConditionList(string? s) =>
        string.IsNullOrWhiteSpace(s)
            ? new List<string>()
            : s.Split(new[] { '|', ',' }, StringSplitOptions.RemoveEmptyEntries)
               .Select(x => x.Trim()).Where(x => x.Length > 0).Distinct().ToList();


    // Thân dùng chung — nguồn là HAI hàm gần như trùng khít, khác đúng giá trị trạng thái gán vào.
    internal static async Task<IResult> DlrContractCancelSetStatusMulti(
        List<string> contractCNos, string newStatus, AppDbContext db, ITenantContext t,
        System.Security.Claims.ClaimsPrincipal user, string? buPattern, string? enforceBuScope)
    {
        // Bảng đầu vào rỗng BỊ TỪ CHỐI (khác #B76).
        if (contractCNos is null)
            return Results.BadRequest(new { error = "Dlr_ContractCancel_ApproveMulti_Input_ContractCancelTblNotFound" });
        var nos = contractCNos.Select(x => (x ?? "").Trim()).Where(x => x.Length > 0).Distinct().ToList();
        if (nos.Count == 0)
            return Results.BadRequest(new { error = "Dlr_ContractCancel_ApproveMulti_Input_ContractCancelTblInvalid" });

        var pattern = string.IsNullOrWhiteSpace(buPattern) ? null : buPattern.Trim().TrimEnd('%').ToUpperInvariant();
        var now = DateTime.Now;
        var by = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";

        var heads = await db.DlrContractCancels
            .Where(c => c.OrgId == t.OrgId && nos.Contains(c.ContractCNo)).ToListAsync();
        var dealers = await db.Dealers.Where(d => d.OrgId == t.OrgId)
            .Select(d => new { d.DealerCode, d.BUCode, d.FlagActive }).ToListAsync();

        // Kiểm TỪNG DÒNG, dừng ngay ở dòng đầu tiên hỏng (nguồn ném trong vòng lặp).
        var outOfScope = new List<string>();
        foreach (var no in nos)
        {
            var h = heads.FirstOrDefault(x => x.ContractCNo == no);
            if (h is null)
                return Results.BadRequest(new { error = "Dlr_ContractCancel_NotExist", check = new { ContractCNo = no } });
            // 🔴 Chỉ phiếu đang "P" — xem `vocabTimeBomb` về hằng nguồn dùng.
            if (h.ContractCancelStatus != "P")
                return Results.BadRequest(new
                {
                    error = "Dlr_ContractCancel_InvalidStatus",
                    check = new { ContractCNo = no, h.ContractCancelStatus, Expected = "P" }
                });
            var dl = dealers.FirstOrDefault(d => d.DealerCode == h.DealerCode);
            if (dl is null || dl.FlagActive != "1")
                return Results.BadRequest(new { error = "Common_InvalidDealerCode", check = new { ContractCNo = no, h.DealerCode } });
            // `myCommon_CheckAccessDealerData(BUPattern, BUCode)` — phạm vi BU THẬT.
            if (pattern is not null && !(dl.BUCode ?? "").ToUpperInvariant().StartsWith(pattern))
                outOfScope.Add(no);
        }
        if (outOfScope.Count > 0 && enforceBuScope != "0")
            return Results.BadRequest(new
            {
                error = "Common_AccessDealerDataDenied",
                check = new { ContractCNo = outOfScope[0] },
                outOfScope,
                note = "Nguon goi myCommon_CheckAccessDealerData(BUPattern, BUCode) cho TUNG dong va NEM ngay khi mot dong ngoai pham vi."
            });

        // Gán trạng thái + dấu vết. CẢ HAI hàm đều đóng dấu ApprovedDate/ApprovedBy.
        foreach (var h in heads.Where(x => nos.Contains(x.ContractCNo)))
        {
            h.ContractCancelStatus = newStatus;
            h.ApprovedDate = now.Date;
            h.ApprovedBy = by;
            h.LogLUDateTime = now;
            h.LogLUBy = by;
        }

        // CASCADE: trạng thái DÒNG bám theo trạng thái phiếu vừa gán.
        var dtls = await db.DlrContractCancelDtls
            .Where(d => d.OrgId == t.OrgId && nos.Contains(d.ContractCNo)).ToListAsync();
        foreach (var d in dtls)
        {
            d.ContractCancelDtlStatus = newStatus;
            d.LogLUDateTime = now;
            d.LogLUBy = by;
        }

        await db.SaveChangesAsync();

        return Results.Ok(new
        {
            action = newStatus == "A" ? "ApproveMulti" : "CancelMulti",
            newStatus,
            headUpdated = heads.Count,
            dtlUpdated = dtls.Count,
            approvedDate = now.Date, approvedBy = by,
            twinDiffNote = "HAI HAM GIONG NHAU GAN NHU HOAN TOAN - KHAC DUNG MOT DONG: duyet gan ContractCancelStatus.Approved ('A'), huy gan ContractCancelStatus.Cancel ('C'). CA HAI deu dong dau vao ApprovedDate/ApprovedBy - ham HUY KHONG co cap CancelDate/CancelBy rieng. Nghe phan truc giac nhung la hanh vi THAT; port them cap Cancel* la DE COT NGOAI NGUON.",
            vocabTimeBomb = "BOM HEN GIO TU VUNG: guard cua nguon goi Dlr_ContractCancel_CheckDB(..., TConst.TestCarStatus.Pending, ...) - dang le phai la TConst.ContractCancelStatus.Pending. Hien CHAY DUNG vi ca hai hang deu = 'P' (Const.Main.DMS40.cs:127 va :142), nhung day la LIEN KET CHEO PHAN HE: doi TestCarStatus.Pending (xe chay thu) se AM THAM lam hong duyet/huy hop dong dai ly. Port dung tu vung ContractCancelStatus; KHONG tu sua nguon.",
            cascadeNote = "CASCADE xuong DONG: 'update Dlr_ContractCancelDtl set t.ContractCancelDtlStatus = f.ContractCancelStatus' - trang thai dong BAM THEO trang thai phieu vua gan, khong phai mot hang co dinh. Port thieu buoc nay => phieu 'A' ma dong van 'P'.",
            emptyInputNote = "Dau vao la BANG Dlr_ContractCancel (MyBuildDBDT_Common -> #input_Dlr_ContractCancel). Thieu bang => Input_ContractCancelTblNotFound; RONG => Input_ContractCancelTblInvalid. KHAC #B76: o day danh sach rong BI TU CHOI.",
            rbacNote = "RBAC BA TANG kiem THEO TUNG DONG (khong phai mot lan cho ca lo): myCommon_CheckHTCDirect(Active) + myCommon_CheckDealer(Active, Active) + myCommon_CheckAccessDealerData(BUPattern, BUCode). Pham vi BU DUOC THUC THI THAT - doi chung lanh thu hai sau #B78.",
            twoDbNote = "Nguon ghi CA _dbMain va _dbWH (hai lan MyBuildDBDT_Common + hai lan update)."
        });
    }


    // DMS gửi (P→A)
    // 🔴 Trạng thái YC báo giá PT theo ĐÚNG nguồn. Mã TST là SỐ NHẢY, **KHÔNG có mã 3**.
    // ⚠️ Nguồn dùng lớp hằng `DMSSuggestPriceStatus`/`TSTSuggestPriceStatus` cho chính Req_PartPrice
    //    (trùng nội dung với `DMS/TSTReqPartPriceStatus`) — hai bộ hằng song trùng, KHÔNG phải màn riêng.
    internal static readonly Dictionary<string, string> reqPartPriceTstNames = new Dictionary<string, string>
    {
        ["1"] = "Chờ duyệt",
        ["2"] = "Đã duyệt, chờ hoàn thiện",
        ["4"] = "Đã hoàn thiện",
    };

    internal static readonly Dictionary<string, string> reqPartPriceDmsNames = new Dictionary<string, string>
    {
        ["P"] = "Mới tạo", ["A"] = "Đã gửi", ["F"] = "Hoàn thiện", ["R"] = "Từ chối",
    };


    // Ánh xạ giá trị port CŨ → mã nguồn, giữ dữ liệu đã tạo đọc được.
    internal static readonly Dictionary<string, string> reqPartPriceLegacyTstMap = new Dictionary<string, string>
    {
        ["Pending"] = "1", ["Quoted"] = "2", ["Finished"] = "4",
    };


    // ===== 🔴 #237 THANH TOÁN NCC — parity `Ser_SupplierPayment` + `Ser_SupplierPaymentDtl` (DMSCarSv/TST) =====
    // Màn ghi: `Views/TST/FrmSer_SupplierPayment.cs` (:723 Save, :838 Appr); màn tra `FrmSer_SupplierPaymentMng.cs`.
    // BƯỚC 3B: Service md5 `b3a175a1` · POCO header `0c9f1037` · POCO dòng `84053d99` — KHỚP 2 máy.
    //
    // 🔴 `Ser_SupplierPayment_Save` (:140) gửi **8 trường**: SupplierPaymentNo · DealerCode · SupplierID ·
    //    Address · PaymentType · TSTRequestNo · OrderPartNo · Description (+ bộ dòng + FlagIsDelete).
    // ⚠️ BẪY COMMENT: dòng truyền `PaymentDTime` bị **comment cố ý** ở service (:167) dù form CÓ gán nó vào
    //    object (:691) ⇒ **ngày thanh toán KHÔNG do client gửi**, server tự đặt. Không nhận từ DTO.
    // ⚠️ `Ser_SupplierPayment_Appr` (:181) chỉ gửi **SupplierPaymentNo** — KHÁC hẳn `Ser_Order_Part_Appr` (#234)
    //    vốn gửi 7 trường. Khẳng định: phải ĐO chữ ký từng hàm, không suy từ màn anh em.
    // ⚠️ Nguồn **không có** cột tổng tiền ở đầu phiếu; `Amount` của bản port là tổng tính từ dòng (ghi rõ để
    //    lượt sau không đi tìm cột tương ứng — bài học #236).
    internal static readonly Dictionary<string, string> supplierPaymentTypeNames = new Dictionary<string, string>
    {
        ["PMT"] = "Thanh toán", ["PMC"] = "Cấn trừ", ["PMA"] = "Điều chỉnh",
    };


    // DMS gửi (P→A); TST tiếp nhận/xử lý/giải quyết
    // 🔴 Trạng thái khiếu nại theo ĐÚNG nguồn. Mã TST là SỐ NHẢY (1/15/21/31), KHÔNG liên tục.
    // Kết cục PHÂN ĐÔI: 21 = KHÔNG chấp thuận · 31 = CHẤP THUẬN — port cũ gộp thành một "Resolved".
    internal static readonly Dictionary<string, string> complainTstStatusNames = new Dictionary<string, string>
    {
        ["1"] = "Chờ duyệt",
        ["15"] = "Đang xử lý",
        ["21"] = "Không chấp thuận khiếu nại",
        ["31"] = "Chấp thuận khiếu nại",
    };


    // Ánh xạ giá trị port CŨ → mã nguồn, để dữ liệu đã tạo vẫn đọc được.
    internal static readonly Dictionary<string, string> complainLegacyTstMap = new Dictionary<string, string>
    {
        [""] = "1",
        ["Processing"] = "1",
        ["Pending"] = "15",
        ["Resolved"] = "31",   // port cũ chỉ có MỘT kết cục ⇒ quy về "chấp thuận"
    };


    // ===== Đơn đặt phụ tùng từ NCC (Ser_Order_Part — port 1:1 FrmSer_Order_Part) =====
    // ===== 🔴 #235 CÔNG THỨC GIÁ DÒNG ĐƠN ĐẶT PHỤ TÙNG — `Ser_Order_PartDtl` =====
    // Nguồn: `FrmSer_Order_Part_Detail.cs:1088-1114` (khối tính trong `bandedGridView`).
    // 🔴 BẪY DÒNG COMMENT: ngay cạnh hai dòng ACTIVE có hai dòng bị comment dùng `QtyOrd`:
    //      `//dTPBeforeDc = dQtyOrd * dUPBeforeDc;`   ← CHẾT
    //      `dTPBeforeDc = dQtyAppr * dUPBeforeDc;`    ← SỐNG
    //    ⇒ thành tiền tính theo **SỐ LƯỢNG DUYỆT (`QtyAppr`)**, KHÔNG phải số lượng đặt.
    //    Port nhầm sang `QtyOrd` thì đơn duyệt thiếu vẫn tính đủ tiền — sai tiền, im lặng.
    // ⚠️ Khối tính chỉ chạy khi `!isTST` (phía TST không tính lại) — bản port tính ở server cho mọi đường ghi
    //    của đại lý, vì đó là nơi duy nhất còn giữ được ràng buộc.
    internal static void RecalcOrderPartLine(OrderPartLine l)
    {
        var qtyAppr = l.QtyAppr ?? 0m;          // 🔴 QtyAppr, KHÔNG phải OrderQty
        var upBefore = l.UPBeforeDc ?? 0m;
        var discountRate = l.DiscountRate ?? 0m;
        var vat = l.VAT ?? 0m;

        l.TPBeforeDc = qtyAppr * upBefore;
        l.UPAfterDc = upBefore * (1 - discountRate / 100m);
        l.TPAfterDc = qtyAppr * l.UPAfterDc.Value;
        l.ValVAT = l.TPAfterDc.Value * (vat / 100m);
        l.TPAfterVAT = l.TPAfterDc.Value + l.ValVAT.Value;
    }


    // ===== 🔴 #236 SỬA SUY LUẬN SAI CỦA #235 — tổng đầu đơn =====
    // #235 tôi đoán `ValDiscount` = tổng tiền chiết khấu và tính `Sum(TPBeforeDc − TPAfterDc)`. **SAI.**
    // Đối chiếu biz `BizCarSv.A.02.OrderPart.cs` (md5 72e6623f, 5014 dòng — khớp 2 máy):
    //  • :1050-1074 gom từ dòng rồi `update Ser_Order_Part` **ĐÚNG BA cột**:
    //      `TotalValOrderBeforeDc = Sum(TPBeforeDc)` · `TotalValOrderAfterDc = Sum(TPAfterDc)`
    //      · `TotalValOrderAfterVAT = Sum(TPAfterVAT)`
    //  • :4891/:4913 — tham số `objValDiscount` của `Ser_Order_PartDtl_Create` được ghi vào cột
    //      `DiscountRate` **CỦA DÒNG** ⇒ `ValDiscount` chỉ là TÊN THAM SỐ, không phải tổng của đầu đơn.
    // ⇒ Bỏ hẳn phép tính `ValDiscount`; bổ sung 2 cột tổng thật. Muốn biết tiền chiết khấu của đơn thì lấy
    //   hiệu `TotalValOrderBeforeDc − TotalValOrderAfterDc` (bản port trả sẵn ở GET, KHÔNG lưu thành cột).
    internal static void RecalcOrderPartTotals(OrderPart o, List<OrderPartLine> lines)
    {
        o.TotalValOrderBeforeDc = lines.Sum(x => x.TPBeforeDc ?? 0m);
        o.TotalValOrderAfterDc = lines.Sum(x => x.TPAfterDc ?? 0m);
        o.TotalValOrderAfterVAT = lines.Sum(x => x.TPAfterVAT ?? 0m);
        // ⚠️ KHÔNG gán o.ValDiscount ở đây — xem chú thích lớp OrderPart.
    }


    // ===== 🔴 #234 ĐƠN ĐẶT PHỤ TÙNG — parity `Ser_Order_Part` (DMSCarSv/TST) =====
    // Màn: `Views/TST/FrmSer_Order_PartMng.cs` (1290 dòng) + `FrmSer_Order_Part_Detail.cs` (1466 dòng).
    // Tầng ghi `Ser_Order_PartService.cs`: `_Save` (:141) gửi **9 trường**, `_Appr` (:182) gửi **7 trường**
    //   — hai bộ KHÁC NHAU (xem chú thích ở endpoint duyệt).
    // BƯỚC 3B: `Ser_Order_PartService.cs` md5 `a5dd9a0f` · `Entities/TST/Ser_Order_Part.cs` md5 `bc2a2708` ·
    //   `TERP.Constants/Const.Main.cs` md5 `84bb208f` — cả ba KHỚP laptop và máy 150.
    //
    // 🔴 GAP TRẠNG THÁI: port cũ lưu chuỗi dài ở header nhưng mã 1 ký tự ở dòng chi tiết ⇒ hai bộ mã lệch nhau.
    //    Nay header dùng `TConst.OrderPartStatus` = "P"/"A"/"F"/"R"; bộ lọc chấp nhận CẢ tên cũ (ánh xạ dưới).
    internal static readonly Dictionary<string, string> orderPartLegacyStatusMap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        ["Pending"] = "P", ["Approved"] = "A", ["Finished"] = "F", ["Rejected"] = "R",
    };


    internal static readonly Dictionary<string, string> orderPartStatusNames = new Dictionary<string, string>
    {
        ["P"] = "Mới tạo", ["A"] = "Đã duyệt / gửi NCC", ["F"] = "Hoàn thành", ["R"] = "Từ chối",
    };


    // 🔴 Trạng thái phía NCC là CỘT RIÊNG, mã SỐ NHẢY (TConst.SupplierStatus, Const.Main.cs:544) — không có 3/5/6.
    internal static readonly Dictionary<string, string> orderPartSupplierStatusNames = new Dictionary<string, string>
    {
        ["1"] = "Chờ duyệt",
        ["2"] = "Đã duyệt, chờ hoàn thiện",
        ["4"] = "Đã hoàn thiện",
        ["7"] = "Đơn lỗi, chờ kinh doanh điều chỉnh",
    };


    // ===== Khách hàng dịch vụ (Ser_Customer — port 1:1 FrmCustomerInfo) =====
    // ===== 🔴 #316 SỐ ĐIỆN THOẠI HIỂN THỊ: `isnull(Tel, Mobile)` — port cũ THIẾU =====
    // Nguồn dùng luật này ở **34 chỗ** trên 6 file (`Customer` · `Debit` · `Inventory.Quote` ·
    //   `Inventory.StockOut` · `Service.Report` · `WH`), alias đủ kiểu: `CusPhone` · `Phone` · `phone` ·
    //   `cusphone` · `CusTel` — và **KHÔNG có lấy một chỗ nào theo chiều ngược** (`isnull(Mobile, Tel)`).
    //   ⇒ Đây là luật **thống nhất toàn hệ**: ĐIỆN THOẠI BÀN đứng trước, DI ĐỘNG là dự phòng.
    //   Port cũ trả `Mobile` và `Tel` thành hai cột rời, không có cột "số để gọi" ⇒ client tự chọn, dễ chọn
    //   ngược với WinForm.
    //
    // ⚠️ BIẾN THỂ **BA CẤP** ở 4 chỗ (`Appointment.cs:1496/1691` · `TVO.cs:958` · `WH.cs:3227`):
    //   `isnull(cus.Tel, isnull(cus.mobile, cus.contTel))` — thêm ĐT người liên hệ làm cấp 3.
    //
    // 🔴 KHÔNG ÁP DỤNG CHO PAYLOAD ĐỐI TÁC — luật ở đó KHÁC HẲN, đã kiểm:
    //   `ZTemp.cs:15666`  : `Isnull(sc.Tel, '')`  ⇒ **chỉ Tel**, hết thì CHUỖI RỖNG, không rơi sang Mobile.
    //   `Inventory.StockIn.cs:8960/9436` và `StockOut.cs:18959/19635` : `'' CustomerPhoneNo` ⇒ **hằng rỗng**,
    //     payload xuất kho **không gửi số điện thoại** chút nào.
    //   `HCC_Appointment_AddOSX` (**máy 150**, `BizCarSv.HCC.cs:83`) : `cus.Mobile CustomerPhone` ⇒ **chỉ Mobile**,
    //     ngược hẳn luật lưới. (#317 bổ sung — #316 ghi "ba luật" là **THIẾU MỘT**.)
    //   ⇒ **BỐN** luật khác nhau cho cùng khái niệm "số điện thoại khách". Đừng gom một helper dùng chung.
    //
    // ⚠️ BẪY ĐẶT TÊN của nguồn: `Inventory.Quote.cs:2047` đặt alias là **`cusMobile`** cho giá trị
    //   `isnull(cus.Tel, cus.mobile)` — tên nói "mobile" nhưng giá trị **ưu tiên Tel**. Đọc tên mà suy ra cột
    //   là sai (cùng lớp `C0-…tricesimusoctavus`).
    // ⚠️ `Customer.cs:17839` còn bọc `Replace(…, ' ', '')` — **bỏ khoảng trắng** trong số, chỉ ở chỗ đó.

    // Số điện thoại HIỂN THỊ theo nguồn: bàn trước, di động sau.
    internal static string? CusDisplayPhone(string? tel, string? mobile)
        => !string.IsNullOrWhiteSpace(tel) ? tel : (!string.IsNullOrWhiteSpace(mobile) ? mobile : null);

    // Biến thể BA CẤP (lịch hẹn / TVO / WH): thêm ĐT người liên hệ làm dự phòng cuối.
    internal static string? CusDisplayPhone3(string? tel, string? mobile, string? contTel)
        => CusDisplayPhone(tel, mobile) ?? (!string.IsNullOrWhiteSpace(contTel) ? contTel : null);


    // ===== Chăm sóc khách hàng (Ser_CustomerCare — port 1:1 FrmCustomerCare) =====
    // #220 parity: mã loại phiếu CSKH đúng `TConst.SerCareType` (Const.Main.cs:349) — viết THƯỜNG.
    internal static readonly string[] _careTypes = { "24h", "72h", "dob", "man" };


    /// <summary>
    /// Chuẩn hoá ngày sinh nhật về NĂM HIỆN TẠI đúng như nguồn.
    /// 🔴 Luật ngày nhuận: sinh nhật 29/02 mà năm nay KHÔNG nhuận thì lùi về 28/02
    /// (nguồn dùng `date.AddDays(-1).Day`). Thiếu luật này thì dựng DateTime 29/02 của năm thường sẽ NÉM LỖI.
    /// </summary>
    internal static DateTime NormalizeBirthdayToCurrentYear(DateTime birthday)
    {
        var currentYear = DateTime.Today.Year;
        if (birthday.Month == 2 && birthday.Day == 29 && !DateTime.IsLeapYear(currentYear))
            return new DateTime(currentYear, 2, birthday.AddDays(-1).Day);
        return new DateTime(currentYear, birthday.Month, birthday.Day);
    }


    // ===== CSKH nhân dịp SINH NHẬT (Ser_CustomerCareBth — port 1:1 FrmCSCCustomerCareDOB, TCMotor DMSCarSv/Customer) =====
    // TWIN: WS gọi Ser_CustomerCareBth_Get / _Create / _Update / _Delete (bản trần, không hậu tố ngày).

    // Trạng thái liên hệ RIÊNG của luồng sinh nhật — KHÁC bộ PEND/CINFB/CIFB/REJ của CSKH sau dịch vụ.
    internal static readonly Dictionary<string, string> birthdayCareStatusTexts = new Dictionary<string, string>
    {
        ["0"] = "Chưa liên hệ",
        ["1"] = "Đã liên hệ",
        ["2"] = "Không liên hệ",
    };


    // ===== Khảo sát CSKH sau dịch vụ (Ser_CustomerCare24h/72h — port 1:1 FrmCSCCustomerCare24h/72h, TCMotor DMSCarSv/Customer) =====
    // Bộ 6 câu hỏi + 3 nút kết thúc: "Đã liên hệ, chưa phản hồi" / "Đã liên hệ, đã phản hồi" / "Không liên hệ".
    // Cả 3 nút gọi CÙNG một hàm biz Ser_CustomerCare24h, chỉ khác mã trạng thái truyền vào.

    // Mã trạng thái CSKH đúng nguồn (TERP.Constants SerCareStatus) — KHÔNG gộp, vì "chưa phản hồi"
    // và "đã phản hồi" là hai kết quả nghiệp vụ khác nhau dùng để chấm chất lượng dịch vụ.
    internal static readonly Dictionary<string, string> careSurveyStatusTexts = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        ["PEND"]  = "Chưa liên hệ",
        ["CINFB"] = "Đã liên hệ, chưa phản hồi",
        ["CIFB"]  = "Đã liên hệ, đã phản hồi",
        ["REJ"]   = "Không liên hệ",
    };


    // Đáp án hợp lệ của từng câu hỏi — đúng danh sách RadioGroupItem mà form nạp từ SerCusCare72hQA.
    // Form gốc chỉ cho chọn trong danh sách nên không thể nhập bừa; API phải tự kiểm ở server.
    internal static readonly Dictionary<string, string[]> careSurveyAnswerOptions = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase)
    {
        ["YourCarProblem"] = new[] { "YourCarProblem_Yes", "YourCarProblem_No" },
        ["YourSatisfyQSv"] = new[] { "YourSatisfyQSv_Yes", "YourSatisfyQSv_No", "YourSatisfyQSv_Consider" },
        ["FyourCSSH"]      = new[] { "FyourCSSH_OK", "FyourCSSH_Nomarl", "FyourCSSH_No", "FyourCSSH_Other" },
        ["YourRIWN"]       = new[] { "YourRIWN_Yes", "YourRIWN_No" },
        ["WFBasicNeeds"]   = new[] { "WFBasicNeeds_OK", "WFBasicNeeds_Nomarl", "WFBasicNeeds_No", "WFBasicNeeds_Other" },
    };


    // ===== Chăm sóc KH chương trình MACE hãng (CustomerCareMace — port 1:1 FrmCustomerCareMace/Update/ApointDate, TCMotor DMSCarSv/Customer) =====
    // #373 TConst.SerCareMaceStatus: "0" Chưa liên hệ · "1" Đã liên hệ · "2" Không liên hệ. Tên cũ vẫn nhận để không vỡ client.
    internal static string MaceCode(string? v) => (v ?? "").Trim() switch { "Pending" => "0", "Contacted" => "1", "NotContacted" => "2", var x => x };


    // ===== Phiếu xuất kho phụ tùng (Ser_Inv_StockOut — port 1:1 FrmStockOutCreate), TRỪ tồn PartStock =====
    // ===== 🔴 #264 LOẠI XUẤT + NHÃN + khối VẬN CHUYỂN/ĐIỀU CHỈNH — `TblSerInvStockOut` =====
    // DbDefine.cs:1257-1303 (md5 `d373e758` — KHỚP 2 máy), tìm qua sweep `sweep_tblconst_tail.js` (#261).
    //
    // 🔴 VOCABULARY LOẠI XUẤT — mã **NGƯỢC TRỰC GIÁC**, đọc kỹ kẻo gán nhầm:
    //     `StockOutTypeServiceValue = "1"` ⇒ **Xuất dịch vụ**
    //     `StockOutTypeNormalValue  = "2"` ⇒ **Xuất thường**
    //   (số nhỏ hơn KHÔNG phải loại "thường" — cùng bẫy với `DeliveryFormCode.BAOHANH = "2"` ở #240.)
    // 🔴 VOCABULARY TRẠNG THÁI (:1288-1298): "0" Mới (`StatusNewValue`, KHÔNG có Text) · "1" Mới tạo ·
    //   "2" Tiến hành · "3" Kết thúc · "4" Đã điều chỉnh · "5" Đã hủy.
    //   ⚠️ Mã "0" có Value nhưng **KHÔNG có Text** ⇒ nguồn không hiển thị nhãn cho nó.
    // ⚠️ Nguồn lưu **CẢ NHÃN** trong DB: `StatusText` và `StockOutTypeText` — không chỉ mã.
    internal static readonly Dictionary<string, string> stockOutTypeNames = new Dictionary<string, string>
    {
        ["1"] = "Xuất dịch vụ",   // StockOutTypeServiceValue/Text
        ["2"] = "Xuất thường",    // StockOutTypeNormalValue/Text
    };


    // ===== 🔴 #288 Trạng thái PHIẾU XUẤT nhìn từ MÀN BÁO GIÁ — nhãn KHÁC HẲN màn phiếu xuất =====
    // Nguồn: `BizCarSv.Inventory.Quote.cs:1530-1534` (lặp lại ở `:1817`), đọc CÙNG cột
    //   `Ser_Inv_StockOut.Status` nhưng gán nhãn khác — đúng luật "nhãn theo MÀN" đã rút ở #286.
    //
    // | mã | màn PHIẾU XUẤT (#264) | màn BÁO GIÁ (#288) |
    // |----|----------------------|--------------------|
    // | `NULL` | (không có nhãn)      | **"Mới tạo"** ← nghĩa: **CHƯA lập phiếu xuất nào** |
    // | `1` | "Mới tạo"            | **"Đã tạo phiếu xuất"** |
    // | `2` | "Tiến hành"          | **(không có nhãn ⇒ NULL)** |
    // | `3` | "Kết thúc"           | "Đã xuất" |
    // | `4` | "Đã điều chỉnh"      | "Đã điều chỉnh phiếu xuất" |
    // | `5` | "Đã hủy"             | "Đã hủy phiếu xuất" |
    //
    // 🔴 HAI điểm dễ port sai:
    //   1. Màn báo giá **diễn giải NULL thành một trạng thái nghiệp vụ** ("chưa lập phiếu xuất") — NULL ở đây
    //      KHÔNG phải "thiếu dữ liệu". Bỏ nhánh `is null` là mất hẳn trạng thái đầu tiên của luồng.
    //   2. Mã `2` **nhảy cóc**: màn báo giá không có nhánh cho nó ⇒ trả NULL. Đừng "điền cho đủ".
    //   ⇒ Cùng một mã `1`: màn phiếu xuất đọc là "Mới tạo", màn báo giá đọc là "Đã tạo phiếu xuất" — hai câu
    //     nói về hai chủ thể khác nhau (phiếu vs báo giá), không mâu thuẫn.
    internal static readonly Dictionary<string, Dictionary<string, string>> stockOutStatusNamesByScreen = new Dictionary<string, Dictionary<string, string>>
    {
        // Màn PHIẾU XUẤT (Ser_Inv_StockOut) — #264.
        ["stockout"] = new()
        {
            ["1"] = "Mới tạo", ["2"] = "Tiến hành", ["3"] = "Kết thúc",
            ["4"] = "Đã điều chỉnh", ["5"] = "Đã hủy",
        },
        // Màn BÁO GIÁ sửa chữa nhìn sang phiếu xuất — Inventory.Quote.cs.
        // Khoá "(null)" là quy ước của port cho nhánh `so.Status is null` của nguồn.
        ["quote"] = new()
        {
            ["(null)"] = "Mới tạo",
            ["1"] = "Đã tạo phiếu xuất",
            ["3"] = "Đã xuất",
            ["4"] = "Đã điều chỉnh phiếu xuất",
            ["5"] = "Đã hủy phiếu xuất",
        },
    };


    // Giữ tên cũ cho các chỗ đã dùng: mặc định là bảng của màn PHIẾU XUẤT.
    internal static readonly Dictionary<string, string> stockOutStatusNames = stockOutStatusNamesByScreen["stockout"];


    // Tra nhãn theo màn — nguồn KHÔNG có nhánh ELSE ⇒ mã lạ trả NULL, không phải chuỗi rỗng.
    internal static string? StockOutStatusName(string screen, string? code)
    {
        if (!stockOutStatusNamesByScreen.TryGetValue(screen, out var map)) return null;
        var key = string.IsNullOrWhiteSpace(code) ? "(null)" : code!.Trim();
        return map.TryGetValue(key, out var n) ? n : null;
    }


    // ===== 🔴 #304 ĐỒNG BỘ PHIẾU XUẤT SANG VELOCA (`OSVeloca_Ser_Inv_StockOut_*`) — chưa từng port =====
    // Nguồn: `BizCarSv.Inventory.StockOut.cs`; WS có **7** WebMethod cho trục này (StockIn 3 + StockOut 4).
    // TRACE TWIN: WS `:17685` gọi `..._GetByStockOutID_New20240606` ⇒ bản `_GetByStockOutID` (`:18670`) CHẾT.
    //
    // 🔴 LUẬT GIỜ UTC — **CHỈ áp cho trục Veloca/OS, KHÔNG áp cho HCC**:
    //   Nguồn viết `CONVERT(varchar, DateAdd(hh, -7, X), 20) …UTC` ở **49 chỗ** (StockIn 4 · StockOut 4 ·
    //   ZTemp 41) ⇒ mọi trường tên `*UTC` của trục này = **giờ địa phương TRỪ 7** (VN = UTC+7).
    //   ⚠️ Ngược lại `HCCIntergration/BizCarSv.HCC.cs` **KHÔNG có lấy một** `DateAdd(hh,-7)` nào ⇒ payload HCC
    //     gửi **giờ địa phương** dù tên trường cũng là `…DTimeUTC`. Hai trục, hai luật — **đừng áp đại trà**.
    //     (Vì vậy `AppointmentDTimeUTC` và `DeliveryDTimeUTC` đã port ở các vòng trước là ĐÚNG, giữ nguyên.)
    internal static string? VelocaUtc(DateTime? v) => v?.AddHours(-7).ToString("yyyy-MM-dd HH:mm:ss");


    // 🔴 BẢN ĐỒ ĐẠI LÝ → KHO gõ CỨNG trong SQL nguồn, kèm chú thích của tác giả:
    //   *"20240401. HuongTTT: Code này xử lý cho trường hợp PX không truyền vào Mã kho -> Sau khi NC cho PX
    //     truyền vào mã kho thì rem đoạn này lại."*
    //   ⇒ đây là **giải pháp TẠM có hạn dùng**, tác giả nói rõ sẽ bỏ. Bản đúng (đọc `Ser_Inv_Stock` /
    //   `Ser_Mst_Location`) nằm ngay trên nhưng **đang bị comment**. Theo luật B port DÒNG ĐANG CHẠY,
    //   đồng thời ghi lại ý định để vòng sau biết đường thay.
    //   ⚠️ `else` gộp **mọi đại lý khác** về `PTDL` — blacklist, không phải whitelist.
    internal static readonly Dictionary<string, string> velocaDealerInv = new Dictionary<string, string>
    {
        ["VN029"] = "PTDL",     // Đông Đô
        ["VN068"] = "PTDL",     // Đông Anh
        ["V3601"] = "KHOTONG",  // Lam Kinh
        ["VN012"] = "PTHD",     // Hải Phòng
        ["VN063"] = "PTDL",     // Ninh Bình
    };

    internal static string VelocaInvCode(Dictionary<string, string> m, string? dealer)
        => dealer is not null && m.TryGetValue(dealer, out var v) ? v : "PTDL";   // else của nguồn


    // ===== Phiếu nhập kho phụ tùng (Ser_Inv_StockIn — port 1:1 FrmStockInCreate) + tồn kho PartStock =====
    // ⚠️ KHÔNG khai lại `/api/stockdocs/statuses` ở đây: endpoint đó ĐÃ CÓ (~Program.cs:5817) phục vụ cụm
    //    `ServiceStockIn` — và cụm đó port **CÙNG một bảng nguồn `Ser_Inv_StockIn`** với `PartStockIn` dưới đây
    //    (`TblSerInvStockIn` chỉ là lớp hằng TÊN CỘT phía client, không phải bảng thứ hai).
    //    ⇒ Nợ GỘP 2 entity trùng, đã ghi sổ; không gộp vội vì nhiều báo cáo đang đọc `ServiceStockIn`.
    // ===== 🔴 #265 NHẬP KHO — `TblSerInvStockIn` (DbDefine.cs:1122-1160) =====
    // md5 `d373e758` — KHỚP 2 máy; tìm qua sweep `sweep_tblconst_tail.js` (#261).
    //
    // VOCABULARY TRẠNG THÁI (:1150-1160) — **5 mã, đều có cặp Value+Text**:
    //   "1" Mới tạo · "2" Tiến hành · "3" Kết thúc · "4" Đã điều chỉnh · "5" Đã hủy
    // ⚠️ KHÁC phiếu XUẤT (#264): phiếu xuất còn có `StatusNewValue = "0"` (không có Text); phiếu nhập **không có**
    //    mã 0. Hai bảng gần giống nhưng bộ mã KHÔNG bằng nhau — đừng dùng chung bảng nhãn.
    // ⚠️ Nguồn viết `StatusAdjusmentValue` (thiếu chữ "t": Adjus**ment**) — lỗi chính tả của nguồn, giữ nguyên
    //    khi grep; giá trị vẫn là "4".
    internal static readonly Dictionary<string, string> stockInStatusNames = new Dictionary<string, string>
    {
        ["1"] = "Mới tạo", ["2"] = "Tiến hành", ["3"] = "Kết thúc",
        ["4"] = "Đã điều chỉnh", ["5"] = "Đã hủy",
    };


    // #411 Cập nhật trạng thái đơn đặt PT đại lý theo nhập kho — `UpdatePurchaseOrderStatus` (PartOrder.cs:3590):
    //   Status = tham số; "3" Kết thúc ⇒ FinishDate = hôm nay, trạng thái khác ⇒ FinishDate = NULL; LogLU*.
    internal static void SerPartOrderSetStatus(SerPartOrder o, string status, string who)
    {
        o.Status = status; o.FinishDate = status == "3" ? DateTime.Today : null; o.LogLUDateTime = DateTime.Now; o.LogLUBy = who;
    }

    // #411 Cộng / trừ DeliveryQuantity của đơn theo dòng phiếu nhập cùng mã phụ tùng.
    //   KẾT THÚC phiếu (`SerStockInStatusUpdateToFinished_New20200118`, StockIn.cs:4147 — WS LIVE): mỗi dòng đơn × mỗi dòng phiếu cùng PartId
    //     ⇒ DeliveryQuantity += SL, LastDateDelivery = hôm nay; isAbleToFinish = mọi dòng còn lại ≤ 0; có cập nhật ⇒ "3" hoặc "2".
    //   HUỶ phiếu (`SerStockInReject`, :4689 — Issue 968): DeliveryQuantity −= SL (không âm; ≤ 0 ⇒ 0); LastDateDelivery = 0 ⇒ NULL,
    //     còn lại ⇒ StockInDate MỚI NHẤT của phiếu Kết thúc khác cùng đơn có mã đó; trạng thái: đủ ⇒ "3", không dòng nào đã giao ⇒ "CONF"
    //     (lùi về Xác nhận), còn lại ⇒ "2".
    //   So mã: nguồn so chuỗi chính xác; MiniHTC viết hoa mã ở phiếu nhập ⇒ so không phân biệt hoa thường.
    internal static async Task<object?> SerPartOrderApplyStockIn(AppDbContext db, Guid org, PartStockIn si, List<PartStockInLine> siLines, bool reject, string who)
    {
        if (si.OrderPartId is not { } opId) return null;
        var order = await db.SerPartOrders.FirstOrDefaultAsync(x => x.OrgId == org && x.Id == opId);
        if (order is null) return null;
        var dlines = await db.SerPartOrderDetails.Where(x => x.OrgId == org && x.OrderPartID == opId).AsNoTracking().ToListAsync();
        bool isUpdate = false, ableToFinish = true, confirmRollback = true;
        foreach (var d in dlines)
        {
            foreach (var l in siLines.Where(l => string.Equals(l.PartCode, d.PartID, StringComparison.OrdinalIgnoreCase)))
            {
                isUpdate = true;
                var qty = d.DeliveryQuantity ?? 0;
                if (!reject) { d.DeliveryQuantity = qty + l.Quantity; d.LastDateDelivery = DateTime.Today; }
                else
                {
                    d.DeliveryQuantity = qty - l.Quantity > 0 ? qty - l.Quantity : 0;
                    if (d.DeliveryQuantity <= 0) d.LastDateDelivery = null;
                    else
                    {
                        var partCode = l.PartCode;
                        var lastIn = await (from s in db.PartStockIns
                                            join sl in db.PartStockInLines on s.Id equals sl.StockInId
                                            where s.OrgId == org && s.Status == "3" && s.OrderPartId == opId && s.Id != si.Id && sl.PartCode == partCode
                                            orderby s.StockInDate descending
                                            select (DateTime?)s.StockInDate).FirstOrDefaultAsync();
                        d.LastDateDelivery = lastIn;
                    }
                }
            }
            var remain = d.Quantity - (d.DeliveryQuantity ?? 0);
            if (remain > 0) ableToFinish = false;
            if ((d.DeliveryQuantity ?? 0) > 0) confirmRollback = false;
        }
        if (!isUpdate) return new { order.Id, order.OrderNo, updated = false };
        var st = ableToFinish ? "3" : (reject && confirmRollback ? "CONF" : "2");
        SerPartOrderSetStatus(order, st, who);
        return new { order.Id, order.OrderNo, updated = true, status = order.Status, order.FinishDate };
    }


    // ===== Phiếu tiếp nhận xe dịch vụ (Ser_ReceptionF — port 1:1 FrmSerReceptionFMng) =====
    // #355 parity 1:1 TCMotor DMSCarSv V20 (BizCarSv.Tab.cs):
    //   · Tạo  = `Ser_ReceptionF_ReceptionX_New20210704` (:10599; WS Ser_ReceptionF_Reception → _New20210704). Ghi 23 cột Ser_ReceptionF
    //     (ReceptionFStatus = P, DeliveryDateTime/By NULL, LU* = Log* = lúc tạo) + Ser_ReceptionFDtl (ReceptionFStatusDtl = P)
    //     + Ser_ReceptionFAttachFile. Kiểm: Mst_Dealer tồn tại + active · CheckExistCarID (Ser_Car) · LevelOfInspection ∈ {1,2,3}.
    //   · Giao xe = `Ser_ReceptionF_DeliveryX_New20180921` (:11673): phiếu PHẢI đang P ⇒ A; DeliveryDateTime/By, BodyPaintFilePath,
    //     Remark, LU*/Log*; dòng Dtl gửi lên: DeliveryAudStatus (StdFlag), ReceptionFStatusDtl = A, Remark (ghi đè, kể cả rỗng); chèn file.
    //     ⚠️ Nguồn KHÔNG đòi đã có RO — port cũ chặn "Chưa gắn RO" là luật tự đặt ⇒ bỏ.
    //   · Xoá = `Ser_ReceptionF_DeleteX_New20180921` (BizCarSv.ZTemp.cs:18153 — ZTemp nhưng LIVE): phiếu phải tồn tại; đã có RO
    //     ⇒ `Ser_ReceptionF_DeleteX_ExistRONotDeleter` (FrmSerReceptionFMng.btnDelete: "Không thể xóa phiếu … đã tạo báo giá!");
    //     xoá AttachFile → Dtl → đầu phiếu.
    //   ⚠️ Quirk nguồn ghi nhận, KHÔNG sửa: Ser_Mst_ReceptionFAudit_CheckDB gọi KHÔNG truyền mã đầu mục ⇒ không kiểm mã từng dòng.
    internal static string RcpFlag(string? v) { var x = (v ?? "").Trim(); return x == "" || x == "0" ? "0" : "1"; }   // TUtils.StandardizeFlag


    // ===== Lệnh sửa chữa RO (Ser_RO — port 1:1 FrmRepairOrder, TCMotor DMSCarSv) =====
    // Luồng chính của lệnh sửa chữa (6 bước đi thẳng).
    internal static readonly string[] _roFlow = { "HRO", "INGA", "RPRD", "CEND", "PAID", "FNS" };


    // 🔴 Bộ trạng thái ĐẦY ĐỦ của nguồn (TConst.Ser_ROStatus) — port cũ mới có 6/12.
    // Sáu trạng thái NGOÀI luồng thẳng nhưng có thật trong nghiệp vụ xưởng:
    //   Created (CRE) · PrintedQuote (PRT) · Wait4Part (W4P) · HasPart (HPA) · Rejected (REJ) · NotResponding (NORE)
    // Thiếu chúng thì KHÔNG diễn tả được: RO mới tạo chưa lập lệnh, RO chờ phụ tùng, và đặc biệt là HUỶ RO.
    internal static readonly Dictionary<string, string> roStatusSourceCodes = new Dictionary<string, string>
    {
        ["Created"] = "CRE",            // Mới tạo
        ["PrintedQuote"] = "PRT",       // In báo giá
        ["Wait4Part"] = "W4P",          // Đợi phụ tùng
        ["HasPart"] = "HPA",            // Đã có phụ tùng
        ["HasRO"] = "HRO",              // Lập lệnh sửa chữa
        ["Rejected"] = "REJ",           // Huỷ
        ["InGarage"] = "INGA",          // Vào sửa chữa
        ["CheckEnd"] = "CEND",          // Kiểm tra cuối cùng
        ["Repaired"] = "RPRD",          // Sửa xong
        ["Paid"] = "PAID",              // Đã thanh toán
        ["Finished"] = "FNS",           // Đã hoàn thành
        ["NotResponding"] = "NORE",     // Chưa dùng
    };

    // #376 Ser_RO.Status LƯU MÃ nguồn; tên cũ (khoá của roStatusSourceCodes) vẫn nhận qua RoCode để không vỡ client.
    internal static string RoCode(string? v) => (v ?? "").Trim() switch
    {
        "Created" => "CRE", "PrintedQuote" => "PRT", "Wait4Part" => "W4P", "HasPart" => "HPA", "HasRO" => "HRO", "Rejected" => "REJ",
        "InGarage" => "INGA", "CheckEnd" => "CEND", "Repaired" => "RPRD", "Paid" => "PAID", "Finished" => "FNS", "NotResponding" => "NORE", var x => x
    };


    // Nhóm trạng thái dùng để TÌM KIẾM (TConst.Ser_RO_Stage4Search) — KHÔNG suy được từ luồng:
    // ⚠️ "Sửa xong" gồm CẢ `Paid`; và nhóm "Hủy, Hẹn lại" gồm Wait4Part/HasPart/NotResponding
    //    nhưng KHÔNG gồm `Rejected` — đúng nguyên văn nguồn, không tự sắp lại cho "hợp lý".
    internal static readonly Dictionary<string, string[]> roStage4Search = new Dictionary<string, string[]>
    {
        ["Wait4Repair"] = new[] { "CRE", "PRT", "HRO" },   // Chờ sửa (CRE,PRT,HRO)
        ["Repairing"] = new[] { "INGA" },                             // Đang sửa (INGA)
        ["Repaired"] = new[] { "RPRD", "PAID" },                      // Sửa xong (RPRD,PAID)
        ["Finished"] = new[] { "FNS" },                              // Đã giao xe (FNS)
        ["Cancel"] = new[] { "W4P", "HPA", "NORE" },    // Hủy, Hẹn lại (W4P,HPA,NORE)
    };


    /// <summary>
    /// RO được coi là ĐÃ HOÀN TẤT (căn cứ sinh chăm sóc khách hàng, thống kê xe đã làm dịch vụ).
    /// Nguồn dùng đúng cặp `ro.Status in ('PAID','FNS')` — KHÔNG phải chỉ mỗi "FNS".
    /// </summary>
    internal static readonly string[] roCompletedStatuses = { "PAID", "FNS" };


    // Danh mục trạng thái RO + nhóm tìm kiếm, để client dựng bộ lọc đúng như WinForm.
    // ===== 🔴 #284 NHÃN HIỂN THỊ TRẠNG THÁI LSC — `StatusName` (khác NHÓM TÌM KIẾM đã port) =====
    // Nguồn: `DMSCarSv/TERP.BizCarSv/BizCarSv.Service.RO.cs:1327-1340`, viết THẲNG trong SQL của
    //   `Ser_RO_GetStatusList02_GetClaimX_New20230220`.
    // 🆕 Tìm ra nhờ **sweep luật che `ELSE '******'`** (sinh từ #283): quét cả DMSCarSv + 2010.HTC được
    //   **24 hit** (sau khi loại file chết) — tất cả thuộc họ `Ser_RO_GetStatusList02*`, tức **cùng một màn**
    //   với cái iCIC đã port ở #283. Nhánh 2010.HTC `ERP.V15.DataWH.Release.2025`: **0 hit**.
    // ✅ TRACE TWIN: WS `WSCarSv.asmx.cs:10149` gọi `Ser_RO_GetStatusList02_New20230220` ⇒ bản trần
    //   (`Service01.cs:1214`) và `_WH` (`WH.cs:30391`) CHẾT.
    //
    // 🔴 HAI BẢNG PHÂN NHÓM KHÁC NHAU cho HAI mục đích — port cũ mới có một:
    //   • `roStage4Search` (đã có): nhóm để **TÌM KIẾM**, gộp `Repaired + Paid` vào "Sửa xong".
    //   • `roStatusDisplayNames` (MỚI): nhãn để **HIỂN THỊ**, **TÁCH RIÊNG** `PAID` = "Thanh toán xong".
    //     Nguồn ghi chú ngay tại dòng: *"Issue 981: [Trạng thái báo giá] - thêm trạng thái thanh toán xong"*
    //     ⇒ việc tách là **thay đổi nghiệp vụ có số hiệu**, không phải trùng lặp.
    // ⚠️ `REJ` = "Lệnh hủy" đứng RIÊNG, còn "Hủy, Hẹn lại" là `W4P/HPA/NORE` — khớp đúng điều đã ghi trong sổ:
    //   nhóm "Hủy, Hẹn lại" **KHÔNG** gồm `Rejected`.
    // ⚠️ Bản CŨ dùng hàm SQL `dbo.ROStatus_GetStatusNameByCode(ro.Status)`; bản LIVE **viết thẳng CASE** ⇒
    //   bảng nhãn chuẩn nay nằm trong code, không nằm trong DB.
    // ===== 🔴 #286 ĐÍNH CHÍNH #284: nhãn trạng thái LSC là **THEO MÀN**, KHÔNG có bảng toàn cục =====
    // #284 dựng MỘT bảng nhãn dùng chung — SAI. Quét lại nhãn của riêng mã `W4P` trên toàn cây (đã loại file
    // chết) ra **BA giá trị khác nhau ở BA màn**, cả ba đều LIVE:
    //   • `Ser_RO_HomeX` (`BizCarSv.Tab.cs:1379`, WS **Tab** `WSCarSvTab.asmx.cs:4048` → `Home_Get`) → "Đợi phụ tùng"
    //   • `Ser_RO_GetStatusList02_GetClaimX` (`Service.RO.cs`, WS CarSv)                              → "Hủy, Hẹn lại"
    //   • báo cáo XUẤT KHO (`Inventory.StockOut.cs:18584`, WS CarSv)                                  → "Không dùng"
    // ⇒ cùng một mã, ba nhãn; dùng chung một bảng là hiển thị SAI ở hai trong ba màn.
    //
    // ⚠️ Bảng của màn Tab là bảng **CHI TIẾT NHẤT** (phân biệt CRE/PRT/HRO thành ba nhãn khác nhau, trong khi
    //   hai màn kia gộp cả ba thành "Chờ sửa") — nhưng KHÔNG được lấy nó làm bảng chung.
    // ☠️ Bảng Tab có LỖI NGUỒN: `when 'REJ' then N'Lập lệnh sửa chữa'` — lặp y nguyên nhãn của `HRO` ngay
    //   dòng trên; `REJ` là **huỷ**, không thể là "Lập lệnh sửa chữa". Giữ NGUYÊN VĂN (màn Tab đang hiện vậy),
    //   đánh dấu rõ để không ai đọc nhãn rồi suy ngược ra nghiệp vụ.
    // ===== 🔴🔴 #5904 SỬA BUG THẬT: KHOÁ CỦA BA BẢNG DƯỚI LÀ TÊN CŨ (`HasRO`…), NHƯNG `Ser_RO.Status`
    //   LƯU MÃ NGUỒN THẬT (`HRO`…) — PHÁT HIỆN KHI VERIFY ROUND-TRIP #5902 =====
    // #376 đã ghi "Ser_RO.Status LƯU MÃ nguồn" và RoCode()/RoStatusSourceCodes ở trên đều map tên cũ → MÃ.
    // Ba bảng nhãn này lại được tạo bằng khoá TÊN CŨ (copy nguyên văn từ #284/#286 lúc port, trước khi #376 đổi
    // cách lưu) ⇒ `RoStatusDisplayName(r.Status)`/`RoStatusDisplayNameFor(..., ro.Status)` tra bằng MÃ THẬT
    // (`"HRO"`) vào bảng có khoá TÊN (`"HasRO"`) ⇒ KHÔNG BAO GIỜ khớp ⇒ mọi lệnh LUÔN hiện nhãn mặc định
    // "Không xác định" (hoặc rỗng/NULL tuỳ màn) ở CẢ BA nơi dùng bảng này (`/api/repairorders/status-history`,
    // `/api/repairorders/status-list` #5902, báo cáo xuất kho `roStatusName`) — lỗi câm, không throw, không log.
    // Xác nhận round-trip: tạo RO Status="HRO" (mã thật, đúng cách mọi endpoint ghi) → GET trả
    // `statusName:"Không xác định"` thay vì "Chờ sửa" đúng như CASE SQL của nguồn. SỬA: đổi khoá cả ba bảng
    // sang MÃ THẬT theo đúng `TERP.Constants.Const.Main.cs:172-186` (CRE/PRT/W4P/HPA/HRO/REJ/INGA/CEND/RPRD/PAID/FNS/NORE).
    // Giá trị (nhãn hiển thị) GIỮ NGUYÊN — chỉ sửa khoá, không đổi nghiệp vụ nhãn.
    internal static readonly Dictionary<string, Dictionary<string, string>> roStatusDisplayNamesByScreen = new Dictionary<string, Dictionary<string, string>>
    {
        // Màn TRA LỆNH SỬA CHỮA (Ser_RO_GetStatusList02_GetClaimX) — dùng cho /api/repairorders/status-history.
        ["rosearch"] = new()
        {
            ["CRE"] = "Chờ sửa", ["PRT"] = "Chờ sửa", ["HRO"] = "Chờ sửa",
            ["INGA"] = "Đang sửa", ["RPRD"] = "Sửa xong", ["CEND"] = "Kiểm tra cuối cùng",
            ["PAID"] = "Thanh toán xong",        // Issue 981 tách khỏi "Sửa xong"
            ["FNS"] = "Đã giao xe", ["REJ"] = "Lệnh hủy",
            ["W4P"] = "Hủy, Hẹn lại", ["HPA"] = "Hủy, Hẹn lại", ["NORE"] = "Hủy, Hẹn lại",
        },
        // Màn HOME của máy tính bảng (Ser_RO_HomeX) — chi tiết nhất.
        ["tabhome"] = new()
        {
            ["CRE"] = "Lập báo giá", ["PRT"] = "In báo giá",
            ["W4P"] = "Đợi phụ tùng", ["HPA"] = "Đã có phụ tùng",
            ["HRO"] = "Lập lệnh sửa chữa",
            ["REJ"] = "Lập lệnh sửa chữa",   // ☠️ LỖI NGUỒN, giữ nguyên văn (xem chú thích trên)
            ["INGA"] = "Vào sửa chữa", ["CEND"] = "Kiểm tra cuối cùng", ["RPRD"] = "Sửa xong",
            ["PAID"] = "Đã thanh toán", ["FNS"] = "Đã hoàn thành", ["NORE"] = "Chưa dùng",
        },
        // Báo cáo XUẤT KHO phụ tùng (Inventory.StockOut).
        ["stockout"] = new()
        {
            ["CRE"] = "Chờ sửa", ["PRT"] = "Chờ sửa", ["HRO"] = "Chờ sửa",
            ["INGA"] = "Đang sửa", ["RPRD"] = "Sửa xong", ["CEND"] = "Kiểm tra cuối cùng",
            ["PAID"] = "Thanh toán xong", ["FNS"] = "Đã giao xe", ["REJ"] = "Lệnh hủy",
            ["W4P"] = "Không dùng", ["HPA"] = "Không dùng", ["NORE"] = "Không dùng",
        },
    };


    // ===== 🔴 #306 NHÁNH `else` KHÁC NHAU THEO MÀN — port cũ chỉ mô hình hoá MỘT =====
    // Bảng `when` của ba màn gần giống nhau nên dễ tưởng chỉ khác từ vựng. Thực ra **kết cục cho mã lạ/NULL
    // khác hẳn ở cả ba** (luật `C0-quingentesimusquintusdecimus`: `else` là MỘT PHẦN của chữ ký):
    //   `rosearch`  (`Service.RO.cs:692`)                    → `else N'Không xác định'`
    //   `stockout`  (`Inventory.StockOut.cs:18587` + `:20173`) → `else ''`  ← **CHUỖI RỖNG**, không phải NULL
    //   `tabhome`   (`Tab.cs:1392`)                          → **KHÔNG có `else`** ⇒ **NULL**
    // ⇒ cùng một mã lạ: màn này ghi "Không xác định", màn kia để **ô trống có giá trị rỗng**, màn thứ ba
    //   trả **NULL**. Trước #306 port trả "Không xác định" cho cả ba ⇒ hai màn sau **hiện chữ mà nguồn không hiện**.
    internal static readonly Dictionary<string, string?> roStatusFallbackByScreen = new Dictionary<string, string?>
    {
        ["rosearch"] = "Không xác định",
        ["stockout"] = "",       // chuỗi rỗng — nguồn viết else ''
        ["quote"] = "Không xác định",
        ["tabhome"] = null,      // không có else ⇒ NULL
    };


    // Giữ tên cũ cho các chỗ đã dùng: mặc định là bảng của màn TRA LSC.
    internal static readonly Dictionary<string, string> roStatusDisplayNames = roStatusDisplayNamesByScreen["rosearch"];

    // Nguồn có nhánh `else N'Không xác định'` — giữ nguyên, KHÔNG trả rỗng.
    internal static string RoStatusDisplayName(string? st) => st is not null && roStatusDisplayNames.TryGetValue(st, out var n) ? n : "Không xác định";


    // #306: tra nhãn theo ĐÚNG màn, kèm ĐÚNG nhánh else của màn đó.
    internal static string? RoStatusDisplayNameFor(string screen, string? st)
    {
        var map = roStatusDisplayNamesByScreen.TryGetValue(screen, out var m) ? m : roStatusDisplayNamesByScreen["rosearch"];
        if (st is not null && map.TryGetValue(st, out var n)) return n;
        return roStatusFallbackByScreen.TryGetValue(screen, out var f) ? f : "Không xác định";
    }


    // #286: nhãn theo MÀN — `screen` nhận `rosearch` (mặc định) · `tabhome` · `stockout`.
    // #306: trả kèm **nhánh `else` của từng màn** — ba màn ba kết cục (chuỗi "Không xác định" / "" / null).
    // ===== 🔴 #318 ĐĂNG NHẬP APP: ĐẠI LÝ "ĐÃ TRIỂN KHAI WEB THÌ DỪNG" =====
    // 🔴🔴 #455 ĐÍNH CHÍNH GỐC NGUỒN CỦA #318 — **PORT NHẦM TỪ HÀM CHẾT**
    //   #318 đọc `CommonSignIn2026NC` (`:1545`). Kiểm lại bằng khả đạt (`_audit/reach.js`) và grep:
    //   `CommonSignIn2026NC` **không có bất kỳ nơi gọi nào** (chỉ có dòng định nghĩa) ⇒ **CHẾT**.
    //   Hàm **LIVE** là `CommonSignIn` (`BizCarSv.Common.cs:1099`), được `WSCarSv.asmx.cs:419` gọi.
    //   Đây là lỗi cùng họ với #448: bản có HẬU TỐ NGÀY trông "mới hơn" nên bị nhầm là bản đang chạy.
    //   📌 Luật: chọn bản theo **nơi gọi**, không theo hậu tố ngày/“NC”/“New…”.
    //
    // 🔴 HAI SAI LỆCH THỰC TẾ do đọc nhầm hàm (đã sửa ngay dưới):
    //   (1) Bản LIVE có **4 đại lý nhóm (A) mà #318 thiếu hẳn**: `VC046` · `VS086.1` · `VN029` · `VS089`.
    //       Thiếu ⇒ người dùng của 4 đại lý này **vẫn đăng nhập được** trong khi nguồn đã chặn.
    //   (2) `VS086.1` và `VN029` bị #318 xếp vào nhóm (B) *chặn trọn* — nhưng ở bản LIVE hai dòng đó
    //       **ĐANG BỊ COMMENT** trong nhóm (B). Port dòng comment = **chặn oan** cả tài khoản ngoại lệ
    //       (`SYSADMIN`/`sysadmin`) mà nguồn cố ý chừa. Đã bỏ khỏi nhóm (B), đưa về nhóm (A).
    //   ⚠️ `VS089` có **ba** ngoại lệ, trong đó `HAU.DTP` có **dấu chấm** trong mã người dùng.
    //
    // ⚪ #455 KIỂM TRA ÂM TÍNH: nhánh xác thực qua HCC/iNOS mà #318 mô tả ("hai đường xác thực")
    //   **chỉ tồn tại ở hàm CHẾT**. Ở `CommonSignIn` LIVE cả khối `// Call Inos` **nằm trong comment**
    //   ⇒ bản đang chạy **luôn so mật khẩu local**, không hề gọi HCC. Mô tả cũ giữ lại bên dưới nhưng
    //   phải đọc là "của bản 2026NC chưa dùng", không phải luật đang chạy.
    // Nguồn (ĐÃ SỬA): `CommonSignIn` (`BizCarSv.Common.cs:1099`, LIVE) — đối chiếu thêm `CommonSignIn2026NC` (CHẾT)
    //   (bản laptop `V20.2023.Release.V2` không có; file lệch **+666 dòng**). Tìm ra bằng cách so `wc -l`
    //   toàn bộ `TERP.BizCarSv` hai máy: **6/55 file lệch**, 150 luôn lớn hơn.
    //
    // 🔴 HAI ĐƯỜNG XÁC THỰC, rẽ theo `strVersion_App`:
    //   `"WAVersion_App_idocNet2024"` ⇒ xác thực qua **HCC** (`HCCService.Login`, kiểm `AccessToken`),
    //     **KHÔNG** so mật khẩu trong DB.
    //   ngược lại                     ⇒ so mật khẩu **local**: `strPassword == Sys_User.UserPassword`
    //     (so chuỗi TRỰC TIẾP — nguồn không băm).
    //
    // 🔴 DANH SÁCH CHẶN chỉ áp dụng khi **KHÔNG** phải đăng nhập từ WA. Hai nhóm:
    //   (A) chặn **TRỪ một/hai tài khoản ngoại lệ** mỗi đại lý;
    //   (B) chặn **TRỌN** đại lý, không ngoại lệ (`58` mã).
    // ⚠️ Nguồn ném mã lỗi `CommonAppData_SysUserInvalidFlagActive` — nghĩa gốc là "user bị khoá", dùng lại cho
    //   "đại lý đã lên web" ⇒ **thông điệp lệch nghiệp vụ**, người dùng thấy báo sai lý do. Giữ nguyên hành vi,
    //   nhưng trả thêm `reason` rõ ràng để không lặp lại cái sai đó ở web.
    // ⚠️ `VS086.1` · `VN096` · `VN063` · `VS065` · `VC079` nằm trong danh sách nhưng **đã bị comment** ở nhóm (B)
    //   — chúng vẫn còn ở nhóm (A) với ngoại lệ riêng. Port theo **dòng đang chạy** (luật B).
    internal static readonly Dictionary<string, string[]> appLoginBlockedWithException = new Dictionary<string, string[]>
    {
        ["VN030"] = new[] { "MANHTUAN" },
        ["VN061"] = new[] { "CSKH" },
        ["VN066"] = new[] { "CSKH" },
        ["VN096"] = new[] { "CSKH1" },
        ["VN063"] = new[] { "GIANGLN", "NGUYENDH" },
        ["VC062"] = new[] { "THUONGNTH" },
        ["VC077"] = new[] { "PHUONGH" },
        // ===== 🔴🔴 #719 ĐỌC LẠI ĐỘC LẬP `CommonSignIn` LIVE — `VC079` LÀ CA DUY NHẤT CHỈ CÓ BIẾN THỂ CHỮ HOA =====
        //   Đã đếm trên vùng lệch của máy 150: `"SYSADMIN"` xuất hiện ở **10** dòng, `"sysadmin"` ở **8** dòng.
        //   Chênh lệch nằm trọn ở `VC079` — mọi đại lý khác trong nhóm (A) đều liệt kê **CẢ HAI** dạng chữ.
        //   Và `StringUtils.StringEqual(a, b)` (bản **hai** tham số) = `string.Equals(...)` ⇒ **PHÂN BIỆT HOA THƯỜNG**
        //   (`CommonUtils/CommonUtils.cs:372`; bản ba tham số và `StringEqualIgnoreCase` mới bỏ qua hoa thường).
        //   ⇒ Nếu `Sys_User.UserCode` của `VC079` lưu là `sysadmin` (chữ thường) thì **ngoại lệ DUY NHẤT của đại lý
        //     này không khớp** ⇒ **toàn bộ đại lý bị chặn đăng nhập, kể cả tài khoản đáng lẽ được miễn**.
        //   Chưa truy được giá trị thật trong DB ⇒ **ghi cờ, KHÔNG kết luận**.
        ["VC079"] = new[] { "SYSADMIN" },   // 🔴 KHÔNG có biến thể "sysadmin" — khác 8 đại lý còn lại
        // ⚠️ nguồn liệt kê CẢ HAI dạng chữ vì so sánh phân biệt hoa/thường ở nhánh này
        ["VS065"] = new[] { "SYSADMIN", "sysadmin" },
        // ===== #455 BỐN ĐẠI LÝ CHỈ CÓ Ở HÀM LIVE `CommonSignIn` (#318 đọc nhầm hàm chết nên thiếu) =====
        ["VC046"] = new[] { "SYSADMIN", "sysadmin" },
        ["VS086.1"] = new[] { "SYSADMIN", "sysadmin" },
        ["VN029"] = new[] { "SYSADMIN", "sysadmin" },
        // ⚠️ ba ngoại lệ; `HAU.DTP` có DẤU CHẤM trong mã người dùng — đừng cắt theo dấu chấm.
        ["VS089"] = new[] { "SYSADMIN", "sysadmin", "HAU.DTP" },
        // #719 cờ đo: xem chú thích `vc079IsTheOnlyUppercaseOnlyException` ở khối ghi chú bên dưới.
    };


    // ===== #719 — kết quả ĐỌC LẠI ĐỘC LẬP (vòng trả nợ, KHÔNG tăng bộ đếm màn) =====
    // Nợ mở ở #718 ("`BizCarSv.Common.cs` lệch +666 dòng giữa hai máy, CHƯA ĐỌC") — nay **đã đọc và đóng**.
    // ✅ Diff chuẩn hoá vùng `CommonSignIn` (laptop 207 dòng ↔ máy 150 **836** dòng) **xác nhận #455 đã port ĐÚNG**:
    //   26 khối chặn, 29 mã đại lý, hai nhóm (A)/(B), và các dòng nhóm (B) bị comment đều đã được phản ánh.
    //   ⇒ Đây là **kiểm chứng chéo**, không phải phát hiện mới. Bộ đếm màn **giữ nguyên**.
    // 🔴 Bổ sung THẬT so với #455: `VC079` là **ca DUY NHẤT** chỉ có biến thể chữ HOA (xem chú thích ở trên).
    // 🔴 **26/26 khối dùng CÙNG mã lỗi `CommonAppData_SysUserInvalidFlagActive`** — nghĩa gốc "tài khoản bị khoá",
    //   dùng lại cho "đại lý đã lên web" ⇒ người dùng và tổng đài **đi tìm sai hướng**. Cùng họ #711 (mã lỗi trỏ
    //   sang hàm khác) và #587/#712 (gộp nhiều nguyên nhân vào một mã). #455 đã ghi; nay **đếm được 26/26**.
    // ⚠️ **SUÝT BÁO SAI MỘT LỖ HỔNG NGHIÊM TRỌNG**: ở dòng 64 của vùng lệch có
    //     `//if (StringUtils.StringEqual("WAVersion_App_idocNet2024", strVersion_App))` … `//HCCService.Login(`
    //   **bị comment trọn**. Nếu dừng ở đó thì kết luận "đăng nhập từ WA KHÔNG xác thực gì cả".
    //   Đọc tiếp mới thấy dòng **480-490 ĐANG CHẠY**: nhánh WA **có** gọi `HCCService.Login` và **có** kiểm
    //   `objRT_Login == null || IsNullOrEmpty(objRT_Login.AccessToken)`. ⇒ Khối ở dòng 64 chỉ là **bản nháp cũ**.
    //   📌 Bài học: một khối bị comment **không** chứng minh tính năng đã chết — phải **grep toàn hàm** xem có bản
    //     đang chạy ở chỗ khác không, **trước khi** báo lỗ hổng.
    internal static readonly HashSet<string> appLoginBlockedAll = new HashSet<string>
    {
        "VN054", "VN071", "VN040", "VN059", "VN042", "VN098", "VN041",
        "VN090", "VN049", "VN012", "VN089", "VN056", "VN018", "VN064", "VN026",
        // #455: `VN029` đã BỎ khỏi đây — dòng của nó trong nhóm (B) của hàm LIVE đang bị COMMENT.
        "VN010", "VN017", "VN065.1", "VN022", "VN021", "VN025", "VC048", "VC021",
        "VC060.1", "VC006", "VC096", "VC081", "VC076", "VC074", "VC046", "VC020",
        "VN055.1", "VC004", "VS067", "VS094", "VS071", "VS058", "VS093", "VS080",
        "VS069", "VS088", "VS066", "VS036", "VS068.1", "VS070", "VS092", "VS090",
        // #455: `VS089` và `VS086.1` đã BỎ khỏi đây — hai dòng đó trong nhóm (B) LIVE đang bị COMMENT.
        "VS039", "VS098", "VS008", "VS057", "VS034", "VS064",
        "VC037", "V3601",
    };


    // 🔴 LÂM THAO (`LT888`/`LT889`): chú thích nguồn — *"Đại lý lâm thao chỉ dùng SMS không view lên bất kỳ BC
    //   nào ==> đại lý phải là inactive"*. Vì vậy nguồn gọi `myCommon_CheckDealer` với
    //   `strFlagActiveListToCheck = ""` (chấp nhận MỌI trạng thái) thay vì `Flag.Active`.
    //   ⇒ hai đại lý này **cố ý để inactive** mà vẫn đăng nhập được. Đừng "sửa" thành active.
    internal static readonly HashSet<string> appLoginDealerActiveExempt = new HashSet<string> { "LT888", "LT889" };


    // ===== #419 CHĂM SÓC MACE khi RO sang RPRD — SerROStatusUpdate (Service01.cs:9236-9262) =====
    //   (1) `ProcessDeleteCareMace(DealerCode, CarId, "0")` (Customer.cs:13187): xoá MACE CHƯA LIÊN HỆ ("0") của xe tại đại lý.
    //   (2) `ProcessGetLastestMace` (Service01.cs:14084): M3 — RO có ReminderMaintanceDate (CVDV chỉ định) ⇒ ngày đó, MaceType "1";
    //       ngược lại các RO của xe tại đại lý (order by ROID): ≤ 1 RO ⇒ tần suất 6 tháng, > 1 ⇒ Σ ngày giữa CheckInDate liên tiếp /
    //       ((số RO − 1) × 30) (CHIA NGUYÊN, = 0 ⇒ 1); M1 = ngày sửa xong + tần suất (tháng), M2 = ngày sửa xong + 6 tháng;
    //       M1 < M2 ⇒ M1, MaceType "3"; ngược lại M2, MaceType "2".
    //   (3) `ProcessSaveCareMace`: DealerCode, CreatedDate/By, MaceRecomentDate (ngày), Status "0", CarId, CusId, MaceType, ROID, LogLU*.
    //   ⚠️ Nguồn: CarId rỗng ⇒ SQL xoá "CarId=" lỗi cú pháp; CheckInDate rỗng ⇒ Convert văng — MiniHTC: bỏ qua bước xoá / dòng thiếu ngày.
    internal static async Task RoCareMaceOnRepaired(AppDbContext db, RepairOrder ro, DateTime finished, string who)
    {
        var dealer = ro.DealerCode; var car = ro.CarID; var now = DateTime.Now;
        if (!string.IsNullOrWhiteSpace(car))
            db.CustomerCareMaces.RemoveRange(await db.CustomerCareMaces.Where(x => x.OrgId == ro.OrgId && x.DealerCode == dealer && x.Status == "0" && x.CarID == car).ToListAsync());
        string maceType; DateTime rec;
        if (ro.ReminderMaintanceDate is { } rm) { maceType = "1"; rec = rm.Date; }
        else
        {
            var hist = await db.RepairOrders.Where(x => x.OrgId == ro.OrgId && x.DealerCode == dealer && (string.IsNullOrWhiteSpace(car) || x.CarID == car))
                .OrderBy(x => x.Id).Select(x => x.CheckInDate).ToListAsync();
            var dates = hist.Where(d => d.HasValue).Select(d => d!.Value).ToList();
            int freq;
            if (hist.Count <= 1) freq = 6;
            else
            {
                var days = 0;
                for (var k = 1; k < dates.Count; k++) days += (dates[k] - dates[k - 1]).Days;
                freq = days / ((hist.Count - 1) * 30);
                if (freq == 0) freq = 1;
            }
            var m1 = finished.Date.AddMonths(freq); var m2 = finished.Date.AddMonths(6);
            if (m1 < m2) { maceType = "3"; rec = m1; } else { maceType = "2"; rec = m2; }
        }
        var pat = CmSeq.Pattern("MC-", (dealer ?? "").ToUpperInvariant());
        var existing = (await db.CustomerCareMaces.Where(x => x.OrgId == ro.OrgId && x.CareNo.StartsWith(pat)).Select(x => x.CareNo).ToListAsync());
        db.CustomerCareMaces.Add(new CustomerCareMace { OrgId = ro.OrgId, CareNo = CmSeq.Next(existing, pat), MaceType = maceType, RONo = ro.RONo, Vin = ro.Vin, CusName = ro.CusName,
            Status = "0", MaceRecomentDate = rec, DealerCode = dealer, CarID = car, CusID = ro.CusID, CreatedAt = now, CreatedBy = who, LogLUDateTime = now, LogLUBy = who });
    }


    // ===== #418 GIỜ CÔNG RO (Ser_ROWorkTime) =====
    // `InsertSer_ROWorkTime` (BizCarSv.zzzzCode.cs:208): RO phải tồn tại; trạng thái ∈ CRE/PRT/HRO/INGA/RPRD ⇒ _InvalidROStatus; mốc cắt về phút;
    // ROWTNo = {yyMM}WT{NNNNN}. Gọi TRƯỚC khi đổi trạng thái RO (nguồn kiểm trên bản ghi DB chưa lưu).
    internal static async Task<IResult?> RoWorkTimeAdd(AppDbContext db, RepairOrder ro, DateTime point, string play, string begin, string end, string who)
    {
        if (ro.Status is not ("CRE" or "PRT" or "HRO" or "INGA" or "RPRD"))
            return Results.BadRequest(new { error = $"RO {ro.RONo} trạng thái {ro.Status} không ghi được giờ công.", code = "InsertSer_ROWorkTime_InvalidROStatus" });
        var prefix = DateTime.Now.ToString("yyMM") + "WT";
        var last = (await db.RoWorkTimes.Where(x => x.OrgId == ro.OrgId && x.ROWTNo.StartsWith(prefix)).Select(x => x.ROWTNo).ToListAsync())
            .Concat(db.RoWorkTimes.Local.Where(x => x.Id == 0 && x.ROWTNo.StartsWith(prefix)).Select(x => x.ROWTNo)).ToList();
        var seq = (last.Select(x => int.TryParse(x[prefix.Length..], out var v) ? v : 0).DefaultIfEmpty(0).Max() + 1) % 100000;
        var now = DateTime.Now;
        db.RoWorkTimes.Add(new RoWorkTime { OrgId = ro.OrgId, ROWTNo = prefix + seq.ToString("00000"), RoId = ro.Id, RONo = ro.RONo,
            PointDateTime = new DateTime(point.Year, point.Month, point.Day, point.Hour, point.Minute, 0), FlagPlay = play, FlagBegin = begin, FlagEnd = end,
            CreatedDate = now, CreatedBy = who, LogLUDateTime = now, LogLUBy = who });   // KHÔNG SaveChanges: cùng giao dịch với bước gọi
        return null;
    }

    // Mốc giờ công của RO = đã lưu + đang chờ lưu trong change tracker.
    internal static async Task<List<RoWorkTime>> RoWorkTimesOf(AppDbContext db, Guid org, long roId) =>
        (await db.RoWorkTimes.AsNoTracking().Where(x => x.OrgId == org && x.RoId == roId).ToListAsync())
            .Concat(db.RoWorkTimes.Local.Where(x => x.OrgId == org && x.RoId == roId && x.Id == 0)).Distinct().ToList();

    // `GetTotalActualHours` (:507): sắp mốc theo PointDateTime (MyIdxSeq 0..m-1); CHỈ khi có ĐÚNG 1 mốc FlagEnd = 1: n = 1, cộng phút
    // (mốc[m-n-1] → mốc[m-n]), n += 2 ⇒ các cặp lùi dần từ mốc cuối (bỏ qua các khoảng tạm dừng); / 60, làm tròn 2 số.
    // ⚠️ Nguồn: không đúng 1 mốc kết thúc ⇒ không có tập kết quả ⇒ Tables[0] văng (RPRD rollback). MiniHTC: trả null ⇒ giữ TotalActHours.
    internal static decimal? RoTotalActHours(List<RoWorkTime> rows)
    {
        var ws = rows.OrderBy(x => x.PointDateTime).ThenBy(x => x.Id).ToList();
        if (ws.Count(x => x.FlagEnd == "1") != 1) return null;
        var m = ws.Count; double minutes = 0;
        for (var n = 1; n < m; n += 2) minutes += (ws[m - n].PointDateTime - ws[m - n - 1].PointDateTime).TotalMinutes;
        return Math.Round((decimal)(minutes / 60.0), 2);
    }


    // ===== NVBH đại lý (Mst_DlSalesMan — port 1:1 FrmMngSalesManHTC/FrmMngSalesManApproved) =====
    internal static readonly string[] _smStatuses = { "THUVIEC", "CHINGTHUC", "CTVIEN", "NGHIVIEC" };


    // ===== Yêu cầu vận chuyển thu hồi xe (StoTranspReq — port 1:1 FrmNewRetrieveTransReq/FrmMngRetrieveTransReq) =====
    internal static readonly string[] _transpReqTypes = { "Retrieve", "StorageRearrCB", "StorageRearrange" };

    internal static string _transpReqPrefix(string type) => type switch { "StorageRearrCB" => "RCB", "StorageRearrange" => "RRG", _ => "RTR" };


    // ===== #317 Đề nghị chiết khấu thanh toán sớm BL/LC theo VIN (Req_PaymentDiscount + Dtl — FrmReq_PaymentDiscount/FrmMngReq_PaymentDiscount) =====
    // Port lại theo biz LIVE `TERP.BizHTC/PaymentDiscount/BizHTC.PaymentDiscount.cs` (WSHTC.64:92828-93254):
    //   SaveX:2501 · HTCApprove_New20221212:4195 · HTCReject_New20221212:3241 · HTCCancel:4478 · DlrSign:4747 · HTCSign:5097 · CheckDB:1828.
    // Máy trạng thái (PmtDctStatus / DlrSignStatus / HTCSignStatus) — mỗi thao tác kiểm CẢ BA trục rồi ghi:
    //   Save     : (mới)            → NS / P / P           dòng = NS
    //   approve  : NS / P / P       → HTCSign A            dòng = A    (HTCApprDTime/By)
    //   reject   : NS / P / P       → PmtDct C, HTCSign R  dòng = R    (RejectDTime/By)
    //   cancel   : NS / P / A       → PmtDct C, HTCSign C  dòng = C    (CancelDTime/By)
    //   dlr-sign : NS / P / A       → DlrSign A1           dòng = A1   (DlrSignDTime/By)
    //   htc-sign : NS / A1 / A      → PmtDct S, HTCSign A2 dòng = A2   (HTCSignDTime/By)
    //   (F — hoàn thành — do /api/bankgrts/{no}/update đặt khi mọi BL trong đề nghị đã nhập CK thực trả.)
    // ⚠️ DiscountPricePhaseN: nguồn nhận số TÍNH SẴN từ client; Mini giữ công thức tính server-side của port cũ (chưa đối chiếu được).
    internal static string ReqPmtDctStatusName(string s) => s switch { "NS" => "Chưa ký", "S" => "Đã ký", "F" => "Hoàn thành", "C" => "Đã hủy", _ => s };

    internal static string ReqSignStatusName(string s) => s switch { "P" => "Chờ", "A" => "HTC đã duyệt", "A1" => "ĐL đã ký", "A2" => "HTC đã ký", "R" => "Từ chối", "C" => "Đã hủy", _ => s };



    /// <summary>
    /// Kiểm luật lưới khách hàng của hãng bảo hiểm — port từ gviewPart_ValidateRow (FrmInsuranceCreate).
    /// Hai luật: mã khách hàng KHÔNG được trống, và KHÔNG được trùng nhau trong cùng 1 hãng.
    /// </summary>
    /// <returns>null nếu hợp lệ; ngược lại là câu thông báo lỗi.</returns>
    internal static string? ValidateInsuranceCustomerRows(List<InsuranceCustomerDto> customerRows)
    {
        var seenCustomerIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var customerRow in customerRows)
        {
            if (string.IsNullOrWhiteSpace(customerRow.CusId))
                return "Mã khách hàng không được để trống.";

            var customerId = customerRow.CusId.Trim();
            if (!seenCustomerIds.Add(customerId))
                return $"Mã khách hàng '{customerId}' bị trùng trong danh sách.";
        }
        return null;
    }


    /// <summary>
    /// Kiểm toàn bộ luật per-dòng khi nhập phụ tùng nợ từ Excel (FrmImportSerPartOO.btnImportExcel_Click).
    /// Tách riêng để endpoint chỉ lo điều phối, và mỗi luật kiểm/sửa được độc lập (Single Responsibility).
    /// Giữ NGUYÊN VĂN các câu báo lỗi của form gốc để đối chiếu 1:1.
    /// </summary>
    /// <returns>null nếu dòng hợp lệ; ngược lại là câu thông báo lỗi.</returns>
    internal static string? ValidatePartOOImportRow(ImportPartOORowDto row)
    {
        // Bắt buộc: biển số xe
        if (string.IsNullOrWhiteSpace(row.OOPlateNo))
            return "Chưa nhập Biển số xe";

        // Bắt buộc: mã phụ tùng
        if (string.IsNullOrWhiteSpace(row.PartCode))
            return "Chưa nhập mã phụ tùng";

        // Bắt buộc: số lượng nợ khách — vừa không được trống, vừa phải là số
        if (string.IsNullOrWhiteSpace(row.SoLuongNo))
            return "Số lượng nợ khách không để trống";
        if (!decimal.TryParse(row.SoLuongNo.Trim(), out _))
            return "Số lượng nợ khách không hợp lệ";

        // Tuỳ chọn: số lượng đã trả — có nhập thì phải là số
        if (!string.IsNullOrWhiteSpace(row.SoLuongTra) && !decimal.TryParse(row.SoLuongTra.Trim(), out _))
            return "Số lượng đã trả không hợp lệ";

        // Tuỳ chọn: 3 mốc ngày — có nhập thì phải đúng định dạng ngày
        if (!string.IsNullOrWhiteSpace(row.NgayDatHang) && !DateTime.TryParse(row.NgayDatHang.Trim(), out _))
            return "Ngày đặt hàng không hợp lệ";
        if (!string.IsNullOrWhiteSpace(row.NgayVeDuKien) && !DateTime.TryParse(row.NgayVeDuKien.Trim(), out _))
            return "Ngày về DK không hợp lệ";
        if (!string.IsNullOrWhiteSpace(row.NgayHenTra) && !DateTime.TryParse(row.NgayHenTra.Trim(), out _))
            return "Ngày hẹn trả không hợp lệ";

        return null;
    }


    /// <summary>Đổi chuỗi ngày tuỳ chọn sang DateTime; trống hoặc sai định dạng → null (đã validate trước đó).</summary>
    internal static DateTime? ParseOptionalDate(string? rawDate) =>
        !string.IsNullOrWhiteSpace(rawDate) && DateTime.TryParse(rawDate.Trim(), out var parsedDate)
            ? parsedDate
            : null;


    /// <summary>
    /// Kiểm 3 luật per-dòng của FrmMember_Voucher.btnApply_Click.
    /// Tách riêng để mỗi luật kiểm được độc lập và endpoint chỉ còn lo điều phối (Single Responsibility).
    /// </summary>
    /// <param name="voucher">Voucher đang xét (lấy từ DB, không tin số liệu client gửi lên).</param>
    /// <param name="pointUsed">Số điểm người dùng muốn dùng của voucher này.</param>
    /// <param name="serverDate">Ngày SERVER — nguồn dùng GetDateTimeServer(), không dùng ngày client.</param>
    /// <returns>null nếu hợp lệ; ngược lại là câu thông báo lỗi ĐÚNG NGUYÊN VĂN form gốc.</returns>
    internal static string? ValidateVoucherLine(MemberVoucher voucher, decimal pointUsed, DateTime serverDate)
    {
        // LUẬT 2: không được dùng quá hạn mức mỗi lần.
        if (pointUsed > voucher.PointVCLimit)
            return "Điểm sử dụng phải <= Điểm sử dụng tối đa!";

        // LUẬT 3: không được dùng quá giá trị còn lại của voucher.
        if (pointUsed > voucher.PointVCRemain)
            return "Điểm sử dụng phải <= Giá trị còn lại!";

        // LUẬT 4: voucher phải còn hạn (so ngày, bỏ phần giờ — giống .Date của nguồn).
        // Giữ nguyên lỗi chính tả "Vourcher" y như source để đối chiếu 1:1.
        if (voucher.PointExpireDate.HasValue && voucher.PointExpireDate.Value.Date < serverDate)
            return $"Vourcher '{voucher.VoucherNo}' đã hết hạn!";

        return null;
    }


    // ===== #B40 `SetStatusCar_DocReqTCGList_New20181119` (`Biz.HTC.WH.cs:82627`) =====
    // Tính lại trạng thái ĐẦU đề nghị giấy tờ TCG từ trạng thái TẤT CẢ các dòng.
    // 🔴 Chuỗi `if / else if` của nguồn — **nhánh đầu khớp là dừng**; thứ tự có ý nghĩa nghiệp vụ:
    //    nhánh 1 kiểm A1 TRƯỚC mọi thứ, nên **một dòng A1 kéo cả đề nghị về A1** dù các dòng khác đã xong.
    // 🔴 Nhánh `else` cuối cùng ở nguồn **đã bị comment sạch** (`:82816-82836`) ⇒ **GIỮ NGUYÊN** trạng thái
    //    đầu đề nghị, KHÔNG được tự đặt "A2" cho tiện — trả `null` để nơi gọi biết là không đổi.
    // 🔴 Nguồn cũng thoát sớm khi **không còn dòng nào** (`Rows.Count < 1`) — không đổi gì.
    internal static string? RollupDocReqTcgListStatus(List<string?> dtlStatuses)
    {
        if (dtlStatuses is null || dtlStatuses.Count == 0) return null;
        int countAll = dtlStatuses.Count;
        int countP = dtlStatuses.Count(s => s == "P");
        int countC = dtlStatuses.Count(s => s == "C");
        int countA1 = dtlStatuses.Count(s => s == "A1");
        int countA2 = dtlStatuses.Count(s => s == "A2");
        int countF = dtlStatuses.Count(s => s == "F");
        if (countA1 > 0) return "A1";                                   // bExistDtlA1
        if (countF + countC == countAll && countF > 0) return "F";
        if (countC == countAll) return "C";
        if (countP == countAll) return "P";
        if (countA2 == countAll) return "A2";
        if (countAll == countF + countA2) return "A2";
        return null;                                                    // else — nguồn không làm gì
    }

    // ===== #5800 HELPER DÙNG CHUNG — port `mySql_GetData_DutyCompletePercent_DutyCompletedDate`
    //   (2021.1.TCMotor `TERP.BizHTC/BizHTC.Report.cs:23631`) — tạo `#tbl_Car_DutyCompletedInfo` (dci).
    // Đọc từng dòng:
    //   · Cọc = `CachingForPaymentTotal('F', GuaranteeNo is null)` (:23700) — CHỈ 'F'.
    //   · `left join Pmt_GuaranteeDetail pmgd on CarId and GuaranteeDetailStatus in ('A','F')` ⇒ MỖI dòng bảo lãnh
    //     A/F là MỘT dòng dci (KHÔNG cộng dồn) ⇒ xe có 2 dòng bảo lãnh ⇒ 2 dòng dci, mỗi dòng % riêng.
    //   · 🔴 `left join Pmt_Guarantee pmg ... and GuaranteeStatus in ('A','F')` là LEFT ⇒ trạng thái HEADER KHÔNG
    //     loại dòng bảo lãnh; nó chỉ quyết định `pmg.DateOpen` có mặt hay NULL khi tính DutyCompletedDate.
    //     (#5798 bản đầu lọc header như INNER — SAI, sửa ở #5800.)
    //   · Bảng đầu vào KHÔNG distinct ⇒ xe lặp k lần ở đầu vào ⇒ k bản dci (caller truyền đúng danh sách gốc).
    //   · % = isnull(x*100/isnull(UnitPriceActual,0), 0) ⇒ mẫu 0 NỔ chia 0 trên SQL Server; port trả 0 + ZeroDiv.
    //   · DutyCompletedDate: amount < cc.UnitPriceActual ⇒ NULL (UnitPriceActual NULL ⇒ so sánh UNKNOWN ⇒ rơi xuống
    //     nhánh sau!); DateOpen NULL ⇒ PaymentEndDateMax; PaymentEndDateMax NULL ⇒ DateOpen; lấy ngày LỚN hơn.
    internal static async Task<Dictionary<string, List<(string VIN, decimal Deposit, decimal Grt, decimal Amount,
            decimal Pct, decimal DepPct, decimal GrtPct, DateTime? DoneDate, bool ZeroDiv)>>>
        DutyCompletedInfoAsync(AppDbContext db, Guid orgId, List<CarVinMaster> inputCars)
    {
        var cars = inputCars.Where(c => !string.IsNullOrEmpty(c.CarId)).ToList();   // inner join Car_Car on CarId
        var carIds = cars.Select(c => c.CarId!).Distinct().ToList();
        var vins = cars.Select(c => c.VIN).Distinct().ToList();
        var depositF = await CachingForPaymentTotalAsync(db, orgId, carIds, new[] { "F" }, true);
        var grt = (await (from g in db.BankGuaranteeDtls
                          where g.OrgId == orgId && vins.Contains(g.VIN)
                                && (g.GuaranteeDetailStatus == "A" || g.GuaranteeDetailStatus == "F")
                          join h0 in db.BankGuarantees on g.GuaranteeId equals h0.Id into hj
                          from h in hj.DefaultIfEmpty()
                          select new { g.VIN, g.GrtValue,
                                       DateOpen = h != null && (h.Status == "A" || h.Status == "F") ? h.DateOpen : null })
                    .ToListAsync())
            .GroupBy(x => x.VIN, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.ToList(), StringComparer.OrdinalIgnoreCase);

        var result = new Dictionary<string, List<(string, decimal, decimal, decimal, decimal, decimal, decimal, DateTime?, bool)>>();
        foreach (var c in cars)
        {
            var dep = depositF.TryGetValue(c.CarId!, out var dv) ? dv : (0m, null);
            var lines = grt.TryGetValue(c.VIN, out var gl)
                ? gl.Select(x => ((decimal?)x.GrtValue, x.DateOpen)).ToList()
                : new List<(decimal?, DateTime?)> { (null, null) };
            foreach (var (gv, dateOpen) in lines)
            {
                var g = gv ?? 0m;
                var amount = dep.AmountTotal + g;
                var unit = c.UnitPriceActual ?? 0m;
                var zero = unit == 0m;
                DateTime? done;
                if (c.UnitPriceActual != null && amount < c.UnitPriceActual) done = null;
                else if (dateOpen == null) done = dep.PaymentEndDateMax;
                else if (dep.PaymentEndDateMax == null) done = dateOpen;
                else done = dateOpen < dep.PaymentEndDateMax ? dep.PaymentEndDateMax : dateOpen;
                var row = (c.VIN, dep.AmountTotal, g, amount,
                           zero ? 0m : amount * 100m / unit, zero ? 0m : dep.AmountTotal * 100m / unit,
                           zero ? 0m : g * 100m / unit, done, zero);
                if (!result.TryGetValue(c.CarId!, out var lst)) result[c.CarId!] = lst = new();
                lst.Add(row);
            }
        }
        return result.ToDictionary(k => k.Key, k => k.Value.Select(r =>
            (VIN: r.Item1, Deposit: r.Item2, Grt: r.Item3, Amount: r.Item4, Pct: r.Item5, DepPct: r.Item6,
             GrtPct: r.Item7, DoneDate: r.Item8, ZeroDiv: r.Item9)).ToList());
    }

    // ===== #5806 TÌM VIN ĐỂ TẠO ĐỀ NGHỊ GIAO HÓA ĐƠN THU HỒI — `FrmCar_VIN_Get_ForRDInvoice` =====
    // Trace: không có mục menu riêng — form mở từ `FrmNewRDInvoice` (menu sống FrmMain.cs:1979) →
    //   `SalesService.SearchVinForRDInvoice(vin, typeCRR, drDtlStatus, guaranteeType)` → WS
    //   `CarVINGet_ForRDInvoice_New_WH` → `_biz.CarVINGet_ForRDInvoice_New_WH` (2010.HTC `DataWH/
    //   Biz.HTC.WH.cs:178621`) → `CarVINGet_ForRDInvoice_NewX` (:178756, SQL thật). Trước #5806 Mini KHÔNG
    //   có route. `vin` LUÔN rỗng ở màn này (form gọi `SearchVinForRDInvoice("", …)` cứng) — port vẫn nhận
    //   tham số cho đủ chữ ký nhưng ghi rõ KHÔNG màn nào thực sự truyền.
    // #tbl_Car_VIN_Filter (xe đủ điều kiện đề nghị giao HĐ thu hồi):
    //   MortageBankCode='HTC.HO' · RedeemDate có giá trị (đã giải chấp) · MortageEndDate RỖNG (chưa giao hồ sơ)
    //   · DocumentsStatus='A' · có ≥1 dòng `Car_DocReqDtl` DRDtlStatus='A2' (header `Car_DocReqList` sống)
    //   · KHÔNG có dòng `RD_ReqInvoiceDtl` sống (chưa từng xin giao hồ sơ).
    // #tbl_Car_VIN_Draft — SÁU LEFT/INNER JOIN liên tiếp, KHÔNG gom theo VIN trước khi tính `MyCount`:
    //   DocReqDtl(not R/C)×DocReqList(not R/C) INNER, BankGuaranteeDtl(not R/C)×BankGuarantee(not R/C) LEFT,
    //   VatHtcInvoiceDetail(not R/C)×VatHtcInvoice(not R/C) LEFT, VatTcgInvoiceDetail(not R/C)×VatTcgInvoice
    //   (not R/C) LEFT, CT_DealerContractDetail(not R/C) LEFT, TransportMinutesCar(not R/C) LEFT.
    // 🔴🔴🔴 **BẪY CHÍNH — `MyCount` ĐẾM TRÊN TÍCH DESCARTES CỦA CẢ SÁU JOIN, KHÔNG CHỈ DOC-REQ**: hậu kiểm
    //   `cvc.MyCount` (mặc định PHẢI =1, trừ khi `typeCRR` chứa cả "Dealer" VÀ "Special" thì được 1 HOẶC 2) chạy
    //   trên SỐ DÒNG DRAFT **TRƯỚC KHI** áp `TypeCRR`/`DRDtlStatus`/`GuaranteeType`. Một VIN có ĐÚNG 1 doc-req
    //   thoả nhưng lại có **2 dòng bảo lãnh** (hoặc 2 HĐ, 2 biên bản giao xe…) sẽ có `MyCount=2` ⇒ **BỊ LOẠI
    //   HOÀN TOÀN** dù lẽ ra hợp lệ — không liên quan gì đến số đề nghị giao hồ sơ. Port TÁI HIỆN ĐÚNG lỗi này
    //   (không gom trước), trả `excludedByMyCountGuard` để thấy VIN nào rơi vào bẫy.
    // 🔴 Nới `MyCount` chỉ khi **chuỗi tham số typeCRR chứa cả hai chữ "Dealer" và "Special"** (so khớp
    //   nguyên văn case-sensitive như nguồn — WinForm luôn gửi đúng "Dealer,Special" cho nhánh Đại lý).
    // 🔴 `PMPDGuaranteeRemain` = `GrtValue` của dòng bảo lãnh trừ tổng tiền đã thanh toán **gắn bảo lãnh**
    //   (status 'F', GuaranteeNo khác null) của CHÍNH VIN đó — không liên quan cọc thường (#B125/#B126/#B127).
    // 📌 NỢ (không bịa, trả null): `cv.CQEndDate`, `cv.CabinCONo`, `cv.InvoiceSpecName`, `cv.InvoiceFactorySearch`,
    //   `cv.InvoiceNoFactory` — bốn cột cuối trùng tên với cột trên `VAT_HTCInvoiceDetail`/`VAT_TCGInvoiceDetail`
    //   nhưng nguồn đọc từ CHÍNH `Car_VIN`, cột này Mini chưa có trên `CarVinMaster`. `cdrd.DealerCode` (đại lý
    //   ở CẤP DÒNG đề nghị) cũng chưa có trên `DocReqCar` — port tạm dùng `DealerCode` ở HEADER `DocReq` thay
    //   thế và ghi rõ đây là xấp xỉ, không phải cột gốc. Join `rrid` (RD_ReqInvoiceDtl) thứ hai trong Draft là
    //   JOIN CHẾT ở nguồn (điều kiện lọc lại `rrid.ReqIVNo is null` bị COMMENT, cột đó cũng không tồn tại) —
    //   không port.
    internal static IEnumerable<T?> OrNull<T>(List<T> list) where T : class => list.Count == 0 ? new T?[] { null } : list;
}

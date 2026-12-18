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

    // ===== Master generic (port 1:1 loáº¡t Frm masters code/name) =====
    // #323 CĂ¡c category Ä‘Ă£ chuyá»ƒn sang báº£ng RIĂNG (Ä‘á»§ cá»™t nguá»“n) â€” Cáº¤M ghi qua báº£ng chung Ä‘á»ƒ khĂ´ng cĂ²n 2 nguá»“n sá»± tháº­t.
    internal static readonly Dictionary<string, string> MasterMovedCategories = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        ["Position"] = "/api/mstpositions",                       // #319 Mst_Position
        ["Qualification"] = "/api/mstqualifications",             // #319 Mst_Qualification
        ["SalesGroupType"] = "/api/masters/dealer-salesgroup-types", // #321 Mst_DealerSalesGroupType
        ["Bank"] = "/api/mstbanks",                               // #324 Mst_Bank (Ä‘á»§ 15 cá»™t á»Ÿ #311)
        ["Province"] = "/api/mstprovinces",                       // #325 Mst_Province (#227)
        ["District"] = "/api/mstdistricts",                       // #325 Mst_District (khoĂ¡ cáº·p ProvinceCode+DistrictCode)
        // #326 16 danh má»¥c cĂ²n láº¡i Ä‘Ă£ cĂ³ báº£ng riĂªng (0 chá»— Ä‘á»c Masters) â€” dá»¯ liá»‡u cÅ© trong Masters váº«n GET Ä‘Æ°á»£c, chá»‰ cháº·n GHI.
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

    // Catalog: má»—i má»¥c = 1 mĂ n Frm gá»‘c cá»§a 2010.HTC.
    // #COLORVIN â€” FrmUpdateCar/TblColorVin bĂ¡o thiáº¿u 2 cá»™t VIN_Color_Ext_Name_Vn/VIN_Color_Int_Name_Vn
    // (check_cot_1to1.py). ÄĂ£ trace: TblColorVin (DbDefine.cs:658, 2021.1.TCMotor) KHĂ”NG pháº£i báº£ng SQL
    // riĂªng â€” MasterInit.cs:337-357 build nĂ³ HOĂ€N TOĂ€N TRONG MEMORY báº±ng cĂ¡ch copy 1:1 tá»«ng dĂ²ng tá»«
    // TblColor (Model_Code/Color_Codeâ†’VIN_Color_Code/Color_Ext_Codeâ†’VIN_Color_Ext_Code/...). TblColor
    // (DbDefine.cs:677-693) lĂ  mĂ u 2-tĂ´ng theo Model: (ModelCode,ColorCode)â†’ExtCode/ExtName/ExtNameVn +
    // IntCode/IntName/IntNameVn + Fee + FlagActive â€” chĂ­nh lĂ  nguá»“n cá»§a FrmColor, Ä‘Ă£ port á»Ÿ Mini dÆ°á»›i
    // dáº¡ng generic pháº³ng `MasterItem{Category="Color",Code,Name}` (1 category = 1 Code+Name, dĂ²ng dÆ°á»›i).
    // Cáº¥u trĂºc pháº³ng nĂ y Ä‘Ă£ CHá»¦ ÄĂCH Ä‘Æ¡n giáº£n hoĂ¡, bá» cáº·p Ext/Int + biáº¿n thá»ƒ Vn â€” 2 cá»™t bĂ¡o thiáº¿u chĂ­nh
    // lĂ  ná»­a tiáº¿ng Viá»‡t cá»§a cáº·p Ext/Int Ä‘Ă³. KhĂ´i phá»¥c Ä‘á»§ sáº½ cáº§n tĂ¡ch Color khá»i MasterItem pháº³ng thĂ nh
    // entity 2-tĂ´ng riĂªng, kĂ©o theo FrmColor + lÆ°á»›i FrmUpdateCar (ColorVinCode/ColorVinName,
    // FrmUpdateCar.cs:83-89) + má»i nÆ¡i Ä‘á»c `ColorVinCode` qua TblColorVin (DealerService.cs:1122,
    // SalesService.cs:2550/3375/4280/6206/6784/7019/7208 â€” DealDtl/DoDtl/DcDtl/GrtDtl/Pmd/Cdr/CdrD/
    // RejectCar) â€” vÆ°á»£t khuĂ´n "vĂ¡ cá»™t thiáº¿u" 1 cá»¥m, hoĂ£n sang lÆ°á»£t port láº¡i Color riĂªng. SKIP cĂ³ Ä‘iá»u
    // tra, khĂ´ng port 2 cá»™t nĂ y vĂ o MasterItem (khĂ´ng cĂ³ chá»— chá»©a Ext/Int riĂªng).
    internal static readonly (string Cat, string Label)[] MasterCatalog = new (string Cat, string Label)[]
    {
        ("Color", "MĂ u xe (FrmColor)"),
        ("DealerType", "Loáº¡i Ä‘áº¡i lĂ½ (FrmDealerType)"),
        // check_cot_1to1.py bĂ¡o báº£ng "CarCancelType" thiáº¿u cá»™t "CarCancelTypeName" â€” SAME false-positive
        // pattern nhÆ° CustomerBase (xem ghi chĂº á»Ÿ dĂ²ng ~194): tĂªn hiá»ƒn thá»‹ Ä‘Ă£ cĂ³ sáºµn qua MasterItem.Name
        // cá»§a chĂ­nh category nĂ y (Code/Name pháº³ng), tool chá»‰ khĂ´ng nháº­n ra pattern Category+Code+Name do
        // so khá»›p theo tĂªn cá»™t literal. SKIP, khĂ´ng port cá»™t riĂªng. (Join dĂ¹ng tĂªn hiá»ƒn thá»‹ tháº­t Ä‘Ă£ thĂªm á»Ÿ
        // GET /api/cancels â†’ carCancelTypeView, GET dtlhistory â†’ contractUpdateTypeName.)
        ("CarCancelType", "LĂ½ do há»§y xe (FrmCarCancelType)"),
        ("ContractCancelType", "LĂ½ do há»§y há»£p Ä‘á»“ng (FrmContractCancelType)"),
        ("Certificate", "Chá»©ng chá»‰/Chá»©ng nháº­n (FrmCertificate)"),
        ("InsCompany", "CĂ´ng ty báº£o hiá»ƒm (FrmMstInsCompany)"),
        ("InsType", "Loáº¡i báº£o hiá»ƒm (FrmMstInsType)"),
        ("Maintenance", "Báº£o dÆ°á»¡ng (FrmMaintenance)"),
        ("BusinessStatus", "TĂ¬nh tráº¡ng KD (FrmBusinessStatus)"),
        ("Group", "NhĂ³m (FrmMngGroup)"),
        ("PaymentType", "HĂ¬nh thá»©c thanh toĂ¡n (FrmPaymentType)"),
        ("SalesType", "Loáº¡i bĂ¡n hĂ ng (FrmSalesType)"),
        ("StaffType", "Loáº¡i nhĂ¢n viĂªn (FrmStaffType)"),
        ("CarCancelReason", "LĂ½ do há»§y (FrmUpdateCar_Status)"),
        ("Model", "Model xe (FrmModel)"),
        ("CarSpecInvoice", "Cáº¥u hĂ¬nh HÄ (FrmCarSpecInvoice)"),
        ("CarAllocationArea", "PhĂ¢n bá»• xe theo vĂ¹ng (FrmMst_CarAllocationByArea)"),
        ("SalesInvThreshold", "NgÆ°á»¡ng tá»“n kho bĂ¡n (FrmMstSalesInventoryThreshold)"),
        ("DealerInvThreshold", "NgÆ°á»¡ng tá»“n ÄL (FrmMst_DealerInventoryThreshold)"),
        ("Training", "KhĂ³a Ä‘Ă o táº¡o (FrmMst_TrainingMng)"),
        ("SalesManCert", "Chá»©ng chá»‰ NVBH (FrmMst_SalesManCertificateMng)"),
        // ---- TCMotor (2021.1) master code/name ÄĂƒ verify Ser_MST (giá»¯ dáº¡ng catalog) ----
        ("WarrantyImageType", "Loáº¡i áº£nh báº£o hĂ nh (FrmMstWarrantyImageTypeMng: ROWPTCODE/NAME) [TCMotor]"),
        ("WarrantyExtItem", "Háº¡ng má»¥c gia háº¡n BH (FrmMstWarrantyExtensionItemMng: WRTRENECATE) [TCMotor]"),
        // (BOM Ä‘Ă£ port dedicated /api/boms â€” bá» stub dup; ExtraWork/ExtraParts cĂ³ cá»™t giĂ¡/VAT â†’ port dedicated; gá»¡ ~38 generic bá»‹a + 15 TCMotor bá»‹a)
        ("CostType", "Loáº¡i chi phĂ­ (FrmMst_QuanLyLoaiChiPhi)"),
        // #232: Gá»  "DeliveryLocation" khá»i catalog chung â€” khoĂ¡ tháº­t cá»§a nguá»“n lĂ  Cáº¶P (Code, DealerCode)
        //       mĂ  `MasterItem` chá»‰ khoĂ¡ `Category+Code` â‡’ hai Ä‘áº¡i lĂ½ trĂ¹ng mĂ£ sáº½ ÄĂˆ nhau.
        //       ÄĂ£ port thĂ nh entity riĂªng + `/api/deliverylocations` (tiá»n lá»‡ BOM/ExtraWork).
        ("DeliveryForm", "HĂ¬nh thá»©c giao hĂ ng (FrmMst_DeliveryFormMng) [TCMotor]"),
        ("OrderComplainType", "Loáº¡i khiáº¿u náº¡i Ä‘Æ¡n PT (FrmMst_OrderComplainTypeMng) [TCMotor]"),
        ("OrderComplainImageType", "Loáº¡i áº£nh khiáº¿u náº¡i (FrmMst_OrderComplainImageTypeMng) [TCMotor]"),
        // check_cot_1to1.py bĂ¡o thiáº¿u `CustomerBaseName` trĂªn Mst_CustomerBase â€” Ä‘Ă£ trace: KHĂ”NG pháº£i cá»™t cháº¿t,
        // nhÆ°ng Ä‘Ă£ cĂ³ sáºµn qua `MasterItem.Name` cá»§a category nĂ y (DbDefine.cs:2233-2236 xĂ¡c nháº­n CustomerBaseCode/
        // CustomerBaseName lĂ  cáº·p Code/Name cá»§a CHĂNH báº£ng nĂ y, giá»‘ng má»i category khĂ¡c trong catalog) â€” tool bĂ¡o
        // thiáº¿u vĂ¬ so khá»›p theo tĂªn cá»™t literal, khĂ´ng nháº­n ra pattern Category+Code+Name pháº³ng. SKIP, khĂ´ng port riĂªng.
        ("CustomerBase", "Nguá»“n gá»‘c khĂ¡ch hĂ ng (FrmCustomerBase)"),
        ("Plant", "NhĂ  mĂ¡y sáº£n xuáº¥t (FrmPlant)"),
        // check_cot_1to1.py bĂ¡o `FrmNewCustomer`/`FrmNewRetailContract` báº£ng `CardType` thiáº¿u cá»™t
        // `IDCardTypeName`. Trace: báº£ng master tháº­t `Mst_CardType` (DbDefine.cs:2884-2891, báº£n Release.2025)
        // gá»“m IDCardType/IDCardTypeName/CreatedDate/FlagActive â€” náº¡p vĂ o cache MasterInit qua
        // BizHTC.Common.cs:790,848, dĂ¹ng lĂ m combo Code/Name á»Ÿ `FrmNewCustomer.cs:110-118`
        // (`lueIDCardType`, ValueMember=IDCardType, DisplayMember=IDCardTypeName) vĂ  tÆ°Æ¡ng tá»±
        // `FrmNewRetailContract.cs`. KHĂC vá»›i field code `IDCardType` Ä‘Ă£ cĂ³ trĂªn DealerCustomer/DlrContract â€”
        // Ä‘Ă¢y lĂ  báº£ng danh má»¥c loáº¡i giáº¥y tá» (CMND/CCCD/Passport...) chÆ°a tá»«ng port. ThĂªm category generic,
        // cĂ¹ng khuĂ´n CarCancelType/DealerType â€” Code/Name Ä‘Ă£ Ä‘á»§, khĂ´ng cáº§n entity/Seeder/DTO riĂªng.
        ("CardType", "Loáº¡i giáº¥y tá» tĂ¹y thĂ¢n (Mst_CardType, combo FrmNewCustomer/FrmNewRetailContract)"),
        // check_cot_1to1.py bĂ¡o `FrmUpgradeOrder`/`FrmUpgradeOrderApprove`/`FrmUpgradeOrderApprovePlan`
        // báº£ng `SalesPolicy` thiáº¿u cá»™t `SPName`. Trace: báº£ng master tháº­t `Mst_SalesPolicy`
        // (DbDefine.cs:122 `Tbl_SalesPolicy = "Mst_SalesPolicy"`, class `TblSalesPolicy` :2159-2164) CHá»ˆ 3 cá»™t
        // SPCode/SPName/FlagActive â€” `Mst_SalesPolicyService.SalesPolicy_Get()` náº¡p lĂ m combo
        // ValueMember=SPCode/DisplayMember=SPName á»Ÿ cáº£ 3 mĂ n (`FrmUpgradeOrder.cs:111-112,379-394`,
        // `FrmUpgradeOrderApprove.cs:81-82,267-280`, `FrmUpgradeOrderApprovePlan.cs:83-84,270-283`).
        // KHĂC entity `SalesPolicyMst`/`SPL_SalesPolicyMst` Ä‘Ă£ port (báº£ng chĂ­nh sĂ¡ch há»— trá»£ bĂ¡n cĂ³ dĂ²ng
        // Ä‘áº¡i lĂ½/nÄƒm SX/tiá»n há»— trá»£) â€” Ä‘Ă¢y lĂ  danh má»¥c code/name riĂªng, nhá», dĂ¹ng lĂ m combo chá»n `SPCode`
        // Ä‘Ă£ lÆ°u sáºµn trĂªn `SalesOrder`/`Dms40SoRoot` (grep `SPCode` trong Program.cs/Entities.cs). ThĂªm
        // category generic, cĂ¹ng khuĂ´n CardType/CarCancelType â€” khĂ´ng cáº§n entity/Seeder/DTO riĂªng.
        ("SalesPolicy", "ChĂ­nh sĂ¡ch bĂ¡n hĂ ng (Mst_SalesPolicy, combo FrmUpgradeOrder*)"),
        // check_cot_1to1.py bĂ¡o `FrmStoF_GPSIn`/`FrmMngStoF_GPSIn` báº£ng "Mst_GPSInType" thiáº¿u cá»™t
        // `GPSInTypeName`. Trace: báº£ng master tháº­t `Mst_GPSInType` (DbDefine.cs:197 háº±ng báº£ng,
        // `TblMst_GPSInType` :3586-3591 gá»“m GPSInType/GPSInTypeName/FlagActive), SELECT thuáº§n khĂ´ng JOIN
        // (`Mst_GPSInType_GetX`, Biz.HTC.WH.cs:13432-13520). Cáº£ 2 mĂ n dĂ¹ng y há»‡t combo
        // (ValueMember=GPSInType, DisplayMember=GPSInTypeName). ThĂªm category generic, khĂ´ng cáº§n entity/
        // Seeder/DTO riĂªng.
        ("GPSInType", "Loáº¡i nháº­p kho GPS (Mst_GPSInType, combo FrmStoF_GPSIn/FrmMngStoF_GPSIn)"),
        // check_cot_1to1.py bĂ¡o `FrmCtr_ContractTypeModel` báº£ng "Ctr_ContractTypeModel" thiáº¿u cá»™t
        // `mpm_PmtMethodName` (vĂ  riĂªng "Mst_PaymentMethod" thiáº¿u `PmtMethodName`) â€” tiá»n tá»‘ thÆ°á»ng `mpm_`
        // ÄĂNG báº«y alias JOIN (`Ctr_ContractTypeModel_GetX`, BizHTC.MasterData.cs:11678-11703:
        // `inner join Mst_PaymentMethod mpm on cctm.PmtMethodNo = mpm.PmtMethodNo`). `Mst_PaymentMethod`
        // báº£n thĂ¢n (DbDefine.cs:2870-2874) lĂ  báº£ng danh má»¥c Code/Name nhá», CHÆ¯A tá»«ng port â€” thĂªm category
        // generic á»Ÿ Ä‘Ă¢y Ä‘á»ƒ GET /api/contracttypemodels join láº¥y tĂªn hiá»ƒn thá»‹, KHĂ”NG thĂªm cá»™t lÆ°u trĂ¹ng trĂªn
        // `ContractTypeModel` (xem enrich á»Ÿ route Ä‘Ă³).
        ("PaymentMethod", "HĂ¬nh thá»©c thanh toĂ¡n HÄ (Mst_PaymentMethod, combo FrmCtr_ContractTypeModel)"),
        // check_cot_1to1.py bĂ¡o `FrmDatHangSX` báº£ng "MnfPlOrderType" thiáº¿u cá»™t `OrdTypeName`. Trace: báº£ng
        // master tháº­t `Mst_MnfPlOrderType` (DbDefine.cs:217 háº±ng báº£ng, `TblMnfPlOrderType` :4035-4043 gá»“m
        // OrdType/OrdTypeName/FlagActive) náº¡p qua `SalesService.MMS_Mst_MnfPlOrderType_Get()` (web service
        // sang app NM â€” nguá»“n á»Ÿ app khĂ¡c nhÆ°ng báº£ng tra cá»©u nĂ y dĂ¹ng chung) lĂ m combo "ÄÆ¡n HĂ ng"
        // (ValueMember=OrdType, DisplayMember=OrdTypeName) á»Ÿ cáº£ `FrmDatHangSX.cs:72` vĂ  `FrmQLDatHangSX.cs:203`.
        // KHĂC cá»™t `OrdType` tá»± do Ä‘Ă£ lÆ°u trĂªn `MnfPlOrder` (giĂ¡ trá»‹ code, khĂ´ng cĂ³ báº£ng tra tĂªn) â€” Ä‘Ă¢y lĂ 
        // danh má»¥c Code/Name riĂªng, nhá», chÆ°a tá»«ng port. CĂ¹ng khuĂ´n CardType/SalesPolicy â€” khĂ´ng cáº§n entity/
        // Seeder/DTO riĂªng.
        ("MnfPlOrderType", "Loáº¡i Ä‘Æ¡n hĂ ng sáº£n xuáº¥t (Mst_MnfPlOrderType, combo FrmDatHangSX/FrmQLDatHangSX)"),
        // check_cot_1to1.py bĂ¡o `FrmMstPolicy_New` báº£ng "SPL_SalesPolicyMst" thiáº¿u cá»™t `FormBusinessSupportName`.
        // Trace: KHĂ”NG pháº£i cá»™t trĂªn SalesPolicyMst â€” SQL tháº­t (`BizHTC.Report.cs:22511-22543`) láº¥y tĂªn qua
        // `left join Mst_FormBusinessSupport mst_fbs on g.FormBusinessSupportCode = mst_fbs.FormBusinessSupportCode`,
        // Ä‘Ăºng báº«y alias JOIN (cĂ¹ng dáº¡ng `mpm_`/`mst_fbs` Ä‘Ă£ ghi á»Ÿ category PaymentMethod trĂªn). Báº£ng tra cá»©u
        // tháº­t `Mst_FormBusinessSupport` (DbDefine.cs:278 háº±ng báº£ng, FormBusinessSupportCode/Name :3492-3493)
        // CHÆ¯A tá»«ng port â€” thĂªm category generic Ä‘á»ƒ enrich tĂªn hiá»ƒn thá»‹ cho `SalesPolicyMst.FormBusinessSupportCode`
        // Ä‘Ă£ cĂ³ sáºµn, KHĂ”NG thĂªm cá»™t lÆ°u trĂ¹ng trĂªn entity.
        ("FormBusinessSupport", "HĂ¬nh thá»©c há»— trá»£ bĂ¡n (Mst_FormBusinessSupport, enrich SalesPolicyMst.FormBusinessSupportCode)"),
    };


    // Category cĂ³ cha báº¯t buá»™c (audit 2026-09-03 â€” FrmDistrict cáº§n ProvinceCode, FrmProvince cáº§n AreaCode; bá» sĂ³t á»Ÿ láº§n port Ä‘áº§u tiĂªn).
    // audit 2026-09-03: "Certificate" cáº§n scope theo SMType (Mst_SalesManType) â€” nguá»“n FrmCertificate.cs cá»™t
    // SMType + FrmCreateSalesMan lá»c chá»©ng chá»‰ theo SMType Ä‘Ă£ chá»n (lueSMType_EditValueChanged â†’ dvCer.RowFilter SMType).
    internal static readonly Dictionary<string, string> MasterParentRule = new Dictionary<string, string> { ["District"] = "Province", ["Province"] = "__Area__", ["Certificate"] = "__SalesManType__" };


    // ===== Äá» nghá»‹ lĂ m há»“ sÆ¡ Ä‘Äƒng kĂ½ xe (Car_DocReq â€” port 1:1 FrmNewDocReq/FrmMngDocReq, DMSales.Foton) =====
    internal static readonly string[] _docReqFlow = { "Draft", "Submitted", "Done" };


    // ===== Báº£o lĂ£nh ngĂ¢n hĂ ng (BankGuarantee â€” port 1:1 FrmBankGrt, cá»¥m Bank/TERP.BankClient) =====
    // đŸ”´ Báº£o lĂ£nh ngĂ¢n hĂ ng dĂ¹ng mĂ£ tráº¡ng thĂ¡i cá»§a nguá»“n (TConst.Stage), KHĂ”NG pháº£i chuá»—i tá»± Ä‘áº·t.
    // WarningPeriod = 3 (TConst.HTCConst.WarningPeriod) â€” dĂ¹ng cho cáº£ guard ká»³ háº¡n láº«n cĂ´ng thá»©c ká»³ cáº£nh bĂ¡o.
    internal const int BankGrtWarningPeriod = 3;


    // Ghi chĂº chung cho RBAC cá»•ng ngĂ¢n hĂ ng â€” dĂ¹ng cho cáº£ /api/bankdos, /api/banktms, /api/bankgrts.
    internal const string BankRbacFilterNote = "Cá»•ng ngĂ¢n hĂ ng (TERP.WSBank) lá»c theo VAI TRĂ’: '0' giĂ¡m sĂ¡t â†’ BankCodeMonitor, '1' phĂ¡t hĂ nh â†’ BankBUCode. RiĂªng tháº¿ cháº¥p VIN lá»c theo MortageBankCode vá»›i pattern MBBankBUPattern.";


    // #320 "Loáº¡i báº£o lĂ£nh/LC" â€” nguá»“n KHĂ”NG cĂ³ báº£ng/biz: FrmNewGrt.cs:283-290 / FrmMngGrt.cs:270-277 dá»±ng lookup Cá»¨NG 4 dĂ²ng
    // (TblGuaranteeType: GuaranteeType + GuaranteeTypeName), mĂ£ theo TConst.GuaranteeType.
    internal static string GuaranteeTypeName(string? code) => code switch
    { "BL" => "Báº£o lĂ£nh", "LCTC" => "LC tráº£ cháº­m", "LCUP" => "LC Upas", "EPLC" => "EPLC", _ => code ?? "" };


    // ===== đŸ”´ Äáº¨Y HOĂ ÄÆ N SANG Há»† HDDT (hoĂ¡ Ä‘Æ¡n Ä‘iá»‡n tá»­) â€” port BizHTC.InvoiceHTC_TCG.cs =====
    // MĂ£ tra cá»©u `OS_HDDT_InvoiceCode` do **há»‡ HDDT/TVAN Cáº¤P** (hĂ m OS_MstSvTVAN_MstSv_Seq_Common_Get),
    // KHĂ”NG Ä‘Æ°á»£c tá»± sinh. Port cÅ© tá»± bá»‹a "HDDT"+sá»‘ â‡’ mĂ£ Ä‘Ă³ tra cá»©u KHĂ”NG RA á»Ÿ cá»•ng hoĂ¡ Ä‘Æ¡n Ä‘iá»‡n tá»­.
    // â ï¸ Nguá»“n KHĂ”NG cĂ³ cá»™t tráº¡ng thĂ¡i Ä‘áº©y riĂªng â‡’ á»Ÿ Ä‘Ă¢y KHĂ”NG bá»‹a mĂ£ tráº¡ng thĂ¡i:
    // "Ä‘Ă£ Ä‘áº©y" = Ä‘Ă£ cĂ³ mĂ£ tra cá»©u, "chÆ°a Ä‘áº©y" = mĂ£ cĂ²n rá»—ng.
    internal static readonly Dictionary<string, string> paymentMethodNames = new Dictionary<string, string>
    {
        ["CK"] = "Chuyá»ƒn khoáº£n",
        ["TM"] = "Tiá»n máº·t",
        ["TMCK"] = "Tiá»n máº·t / chuyá»ƒn khoáº£n",
        ["DTCN"] = "Äá»‘i trá»« cĂ´ng ná»£",
        ["TTD"] = "Thanh toĂ¡n khĂ¡c",
    };


    internal static readonly Dictionary<string, string> vatStatusNames = new Dictionary<string, string>
    {
        ["P"] = "Chá» duyá»‡t",
        ["F"] = "ÄĂ£ duyá»‡t / Ä‘Ă£ phĂ¡t hĂ nh",
        ["C"] = "ÄĂ£ huá»·",
        ["R"] = "Bá»‹ tá»« chá»‘i",
    };


    // ===== Giao dá»‹ch bĂ¡n buĂ´n xe ÄLâ†’ÄL (WholesaleDeal â€” port 1:1 FrmNewDealToDealer, SalesDealer) =====
    // ===== #158: BĂO CĂO Gá»¬I HĂƒNG HMC (HMC_Report) =====
    // Nguá»“n: `myDealerSales_GenerateHMCReport` (BizHTC.DealerSales.cs:24, csproj 110, md5 c5cf9085 khá»›p 2 mĂ¡y).
    // đŸ”´ Chuá»—i `PerformContents` dĂ i ÄĂNG 54 kĂ½ tá»± â€” há»£p Ä‘á»“ng dá»¯ liá»‡u vá»›i hĂ£ng; nguá»“n NĂ‰M Lá»–I náº¿u khĂ¡c 54.
    internal static string BuildHmcPerformContents(string? dealerCode, DateTime performDate, string vin, string deliveryType, string? salesType, DateTime createdDate)
        => "A26AD"                                              // DistributorCode, fix cá»©ng (5)
         + (dealerCode ?? "").PadRight(10)                      // DealerCode cÄƒn TRĂI (10)
         + performDate.ToString("yyyyMMdd")                     // PerformDate (8)
         + vin                                                  // VIN (17)
         + deliveryType                                         // DeliveryType (4)
         + (salesType ?? "").PadRight(2)                        // SalesType cÄƒn TRĂI (2)
         + createdDate.ToString("yyyyMMdd");                    // CreatedDate (8)


    // ===== #B121/#B122 TĂNH TRÆ¯á»C KHI DUYá»†T HOĂ ÄÆ N HTC & HTCLD â€” `VAT_HTCInvoice_CalcBeforeAprr`
    //       vĂ  `VAT_HTCLDInvoice_CalcBeforeAprr` =====
    // Trace LIVE: `HDDTIntergration.cs:10196` (HTC) vĂ  `:10413` (HTCLD). 3B Ä‘o tháº­t, **khá»›p cáº£ 2 mĂ¡y**:
    //   `10196/43780da461a854440179fe5faee7a9e6` Â· `10413/5b8b479182d5eeb00885fcd0fffd20ce`.
    // đŸ”´đŸ”´ **CHáº Y THá»¬ â€” KHĂ”NG LÆ¯U. ÄÆ°á»ng "Return Good" gá»i `RollbackSafety`, KHĂ”NG pháº£i `CommitSafety`**:
    //      `// Return Good:  RollbackSafety(_dbMain);  RollbackSafety(_dbWH);  return mdsFinal;`
    //    Nguá»“n **cĂ³** gá»i `VAT_HTCInvoiceApproveX` (ghi tháº­t) nhÆ°ng **bĂªn trong transaction rá»“i rollback**
    //    â‡’ **khĂ´ng dĂ²ng nĂ o tá»“n táº¡i** sau khi hĂ m tráº£ vá». Má»¥c Ä‘Ă­ch: **tĂ­nh trÆ°á»›c** káº¿t quáº£ duyá»‡t cho ngÆ°á»i
    //    dĂ¹ng xem; viá»‡c duyá»‡t tháº­t do hĂ m **khĂ¡c** lĂ m.
    //    â ï¸ Äá»‘i chiáº¿u: `â€¦_SaveAll` (#B119) dĂ¹ng `CommitSafety` â‡’ **cĂ¹ng file, hai kiá»ƒu káº¿t thĂºc khĂ¡c nhau**.
    //    đŸ“Œ ÄĂ¢y chĂ­nh lĂ  lá»—i tĂ´i Ä‘Ă£ máº¯c á»Ÿ **#B108** (gá»i `SaveChangesAsync`) â€” Ä‘Ă£ tá»± sá»­a á»Ÿ **#B120**.
    // đŸ”´ **HAI HĂ€M NĂ€Y GIá»NG NHAU 1:1** (diff toĂ n thĂ¢n chá»‰ ra **khĂ¡c biá»‡t duy nháº¥t lĂ  TĂN**: tĂªn hĂ m,
    //    tĂªn háº±ng lá»—i, vĂ  **engine tĂ­nh**: `VAT_HTCInvoice_Build_CalcForHDDTMultiX` vs
    //    `VAT_HTCLDInvoice_Build_CalcForHDDTMultiX`). â‡’ KhĂ¡c #B117/#B118 (song sinh **ngÆ°á»£c nhau**).
    //    â ï¸ **Hai Ä‘iá»ƒm KHĂ”NG Ä‘á»•i tĂªn theo phĂ¡p nhĂ¢n â€” dá»… tÆ°á»Ÿng lĂ  lá»—i nhÆ°ng lĂ  nguá»“n tháº­t:**
    //      Â· báº£n **HTCLD** váº«n kiá»ƒm báº£ng Ä‘áº§u vĂ o tĂªn **`"VAT_HTCInvoice"`** (khĂ´ng pháº£i `VAT_HTCLDInvoice`);
    //      Â· báº£n **HTCLD** váº«n gá»i **`VAT_HTCInvoiceApproveX`** (khĂ´ng cĂ³ báº£n ApproveX riĂªng cho HTCLD).
    //      â‡’ Hai phĂ¡p nhĂ¢n **dĂ¹ng chung báº£ng vĂ  chung hĂ m duyá»‡t**; chá»‰ **engine tĂ­nh HDDT** lĂ  riĂªng.
    // đŸ”´ `strFlagUnapprove` **Ä‘áº£o nghÄ©a** nhÆ° #B108: `bApprove = StringEqual(strFlagUnapprove, Inactive)`
    //    â‡’ **`"0"` = ÄANG DUYá»†T**, `"1"` = huá»· duyá»‡t.
    // đŸ”´ **BáºªY TIá»€M áº¨N cá»§a nguá»“n (KHĂ”NG tá»± vĂ¡)**: `DataSet dsGetData_Output = null;` chá»‰ Ä‘Æ°á»£c gĂ¡n **trong
    //    `if (bApprove)`**, nhÆ°ng vĂ¹ng `// Get:` bĂªn dÆ°á»›i cháº¡y **vĂ´ Ä‘iá»u kiá»‡n** vĂ  truy cáº­p
    //    `dsGetData_Output.Tables[â€¦]` â‡’ khi `FlagUnapprove = "1"` sáº½ **NullReferenceException**.
    //    Port tráº£ **hai báº£ng rá»—ng** thay vĂ¬ crash, vĂ  ghi cá» `unapproveWouldNreInSource`.
    // đŸ”´ Khá»‘i `if (bApprove)` gá»i `VAT_HTCInvoiceUpdateX` **bá»‹ comment toĂ n bá»™** â‡’ chá»‰ cĂ²n `ApproveX`.
    // đŸ”´ `StdDataInTable`: `StdParam` cho `HTCInvoiceCode` + `OS_HDDT_RefNo`, **`StdDate`** cho `HTCInvoiceDate`.
    // đŸ”´ Äáº§u vĂ o lĂ  **Báº¢NG**: thiáº¿u â‡’ `â€¦_HTCInvoiceTblNotFound`; **rá»—ng â‡’ Tá»ª CHá»I** (`â€¦_HTCInvoiceTblInvalid`).
    // đŸ“Œ **Ná»¢ â€” KHĂ”NG ÄOĂN CĂ”NG THá»¨C**: hai engine `â€¦_Build_CalcForHDDTMultiX` chÆ°a cĂ³ trong MiniHTC â‡’
    //    `Invoice_Invoice` / `Invoice_InvoiceDtl` tráº£ **rá»—ng**, cá» `hddtCalcSkipped`.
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

        // đŸ”´ Äáº¢O NGHÄ¨A: "0" (hoáº·c bá» trá»‘ng) â‡’ ÄANG DUYá»†T; "1" â‡’ huá»· duyá»‡t.
        var flag = (flagUnapprove ?? "0").Trim();
        var bApprove = flag == "0";

        // đŸ”´ Cáº¢ HAI phĂ¡p nhĂ¢n Ä‘á»u Ä‘á»c báº£ng "VAT_HTCInvoice" â€” nguá»“n KHĂ”NG Ä‘á»•i tĂªn báº£ng theo phĂ¡p nhĂ¢n.
        var invs = await db.VatInvoices   // #348 báº£n chuáº©n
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

        // đŸ”´đŸ”´ KHĂ”NG ghi gĂ¬: nguá»“n rollback trĂªn Ä‘Æ°á»ng thĂ nh cĂ´ng. KhĂ´ng gá»i SaveChangesAsync.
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


    // ===== #B125 Táº¦NG CACHING THANH TOĂN (tráº£ ná»£ tá»“n) â€” `mySql_GetClauseSelect_CachingForPaymentTotal`
    //       vĂ  `â€¦CachingForPaymentAccum` (`TERP.BizHTC.SQLQuery/CommonSQLQuery.cs`) =====
    // đŸ“Œ ÄĂ¢y lĂ  **mĂ³n ná»£ Ä‘Ă£ ghi tá»« #B114/#B124** ("táº§ng thanh toĂ¡n chÆ°a cĂ³ â‡’ má»i cá»™t tiá»n null").
    //   Nay Ä‘á»c Ä‘Æ°á»£c **trá»n cĂ´ng thá»©c** nĂªn **tráº£ ná»£**, khĂ´ng cĂ²n pháº£i Ä‘á»ƒ null.
    // đŸ”´ **CĂ”NG THá»¨C ÄĂNG NGUYĂN VÄ‚N**:
    //      `select t.CarId, **Sum(pmpd.Amount) AmountTotal**, **Max(pmp.PaymentEndDate) PaymentEndDateMax**`
    //      `from <báº£ng xe Ä‘Ă£ lá»c> t inner join Pmt_PaymentDetail pmpd on t.CarId = pmpd.CarId`
    //      `                        inner join Pmt_Payment pmp       on pmpd.PaymentNo = pmp.PaymentNo`
    //      `where (pmp.PaymentStatus **in (<danh sĂ¡ch>)**) <vĂ  tuá»³ chá»n `and (pmpd.GuaranteeNo is null)`>`
    //      `group by t.CarId`
    //   â ï¸ **`inner join` hai lá»›p** â‡’ xe **khĂ´ng cĂ³** thanh toĂ¡n nĂ o khá»›p tráº¡ng thĂ¡i thĂ¬ **khĂ´ng cĂ³ dĂ²ng**
    //     trong báº£ng táº¡m â‡’ á»Ÿ bĂ¡o cĂ¡o nĂ³ `left join` vĂ o vĂ  ra **NULL**, rá»“i má»›i `IsNull(...,0)`.
    //     Port báº±ng `Sum(...)` máº·c Ä‘á»‹nh 0 ngay tá»« Ä‘áº§u lĂ  **khĂ´ng phĂ¢n biá»‡t Ä‘Æ°á»£c "chÆ°a tráº£" vá»›i "tráº£ 0"**.
    // đŸ”´đŸ”´ **THAM Sá» `bGuaranteeNoBeNull` LĂ€ Äá»NH NGHÄ¨A "TIá»€N Cá»ŒC"**:
    //      `true` â‡’ thĂªm **`and (pmpd.GuaranteeNo is null)`** â€” tá»©c **cá»c = khoáº£n thanh toĂ¡n KHĂ”NG gáº¯n
    //      báº£o lĂ£nh**. Bá» Ä‘iá»u kiá»‡n nĂ y lĂ  **gá»™p cáº£ tiá»n báº£o lĂ£nh vĂ o tiá»n cá»c**.
    // đŸ”´đŸ”´ **CĂ™NG Má»˜T HĂ€M, Má»–I BĂO CĂO Gá»ŒI Vá»I Bá»˜ Lá»ŒC TRáº NG THĂI KHĂC NHAU** â€” sá»‘ liá»‡u **cá»‘ Ă½ khĂ¡c**:
    //      Â· #B114 `CarCarGetList`      : Total `'A','F'` Â· Deposit `'A','F'` Â· A_Deposit `'A','F'`
    //      Â· #B124 `SummaryCarAtDealer` : Total `'A','F'` Â· Deposit `'A','F'` Â· A_Deposit `'A','F'`
    //      Â· #B126 `RptPayment_01`      : Total **`'F'`**  Â· Deposit **`'F'`**  (Accum `'F'`)
    //      Â· #B127 `RptPayment_01_Mst`  : Total **`'F'`**  Â· Deposit **`'A','F'`**  â† xem #B127
    //   â‡’ **KhĂ´ng Ä‘Æ°á»£c dĂ¹ng má»™t hĂ m chung "tĂ­nh tiá»n cá»c" cho má»i bĂ¡o cĂ¡o.**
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
        // đŸ”´ "Tiá»n cá»c" = thanh toĂ¡n KHĂ”NG gáº¯n báº£o lĂ£nh.
        if (guaranteeNoBeNull) q = q.Where(x => x.GuaranteeNo == null || x.GuaranteeNo == "");
        var raw = await q.AsNoTracking().ToListAsync();
        return raw.GroupBy(x => x.CarId!)
            .ToDictionary(g => g.Key,
                g => (g.Sum(x => x.Amount ?? 0m),
                      g.Where(x => x.PaymentEndDate != null).Select(x => x.PaymentEndDate).DefaultIfEmpty(null).Max()));
    }


    // ===== #B126/#B127 BĂO CĂO THANH TOĂN 01 â€” `RptPayment_01_New20260514` vĂ  `â€¦_New20260514_Mst` =====
    // Trace LIVE: WS64 `:30096` â†’ `_biz.RptPayment_01_New20260514` (`DataWH/BizHTC.zTemp.cs:23162`);
    //   WS64 `:30208` â†’ `_biz.RptPayment_01_New20260514_Mst` (`:24757`).
    //   3B Ä‘o tháº­t, **khá»›p cáº£ 2 mĂ¡y**: `23162/f12f2b609d2b2a669d7eedc14695a17f` Â·
    //   `24757/fe6bbc6645915e026ef43fa01b311373`.
    // âœ… **PHáº¢N VĂ Dá»¤ LĂ€NH Máº NH Vá»€ RBAC** (hiáº¿m, ghi láº¡i Ä‘á»ƒ Ä‘á»‘i chiáº¿u vá»›i 22 ca lá»— Ä‘Ă£ thá»‘ng kĂª):
    //    `DataRow drAbilityOfUser = myCommon_GetAbilityOfUser(strPartnerUserCode);` **KHĂ”NG bá»‹ comment**,
    //    vĂ  `alParamsCoupleSql.AddRange(new object[]{ "@strBUPatternOfUser", drAbilityOfUser["BUPattern"] });`
    //    **bind quyá»n THáº¬T**; thĂªm `myCommon_CheckHTCDirect(...)`. â‡’ BĂ¡o cĂ¡o nĂ y **cĂ³ lá»c pháº¡m vi Ä‘Ăºng**.
    // đŸ”´đŸ”´ **HAI Cá»¬A Cá»¦A CĂ™NG Má»˜T BĂO CĂO TĂNH TIá»€N Cá»ŒC KHĂC NHAU** â€” Ä‘á»‘i chiáº¿u tá»«ng dĂ²ng:
    //      Â· báº£n **chi tiáº¿t** (`:23283`): `CachingForPaymentTotal(#tbl_â€¦_Deposit, **"'F'"**, true)`
    //        â€” chĂº thĂ­ch *"Chá»‰ xĂ©t Thanh toĂ¡n Cá»c ('F')"*;
    //      Â· báº£n **master** (`:24882`): `CachingForPaymentTotal(#tbl_â€¦_Deposit, **"'A','F'"**, true)`
    //        â€” chĂº thĂ­ch *"â€¦('A','F') **//20210601 thĂªm tráº¡ng thĂ¡i A**"*.
    //    â‡’ Thay Ä‘á»•i 2021 **chá»‰ Ă¡p vĂ o báº£n master, KHĂ”NG lan sang báº£n chi tiáº¿t** â‡’ **tá»•ng á»Ÿ master cĂ³ thá»ƒ
    //      Lá»N HÆ N tá»•ng cá»™ng dá»“n cá»§a chi tiáº¿t**, Ä‘Ăºng báº±ng pháº§n cá»c Ä‘ang á»Ÿ tráº¡ng thĂ¡i `'A'` (Ä‘Ă£ duyá»‡t,
    //      chÆ°a hoĂ n táº¥t). **Cáº£ hai SQL Ä‘á»u tháº­t sá»± dĂ¹ng báº£ng nĂ y** (má»—i bĂªn 3 láº§n) nĂªn chĂªnh lá»‡ch lĂ  **cĂ³
    //      hiá»‡u lá»±c**, khĂ´ng pháº£i mĂ£ cháº¿t.
    //    đŸ“Œ **KHĂ”NG tá»± Ä‘á»“ng bá»™** â€” Ä‘Ă¢y lĂ  quyáº¿t Ä‘á»‹nh nghiá»‡p vá»¥; port giá»¯ **Ä‘Ăºng tá»«ng bĂªn** vĂ  tráº£
    //      `depositStatusFilter` Ä‘á»ƒ ngÆ°á»i dĂ¹ng tháº¥y ngay mĂ¬nh Ä‘ang xem con sá»‘ theo bá»™ lá»c nĂ o.
    // đŸ”´ `strZoneCode`: `IsNullOrEmpty ? "" : StandardizeParam(...)` â‡’ **chuáº©n hoĂ¡ vá» CHUá»–I Rá»–NG, khĂ´ng
    //    Ä‘á»ƒ NULL** â€” Ä‘Ăºng khuĂ´n trĂ¡nh báº«y `@strZoneCode = NULL` lĂ m máº¥t sáº¡ch dĂ²ng (Ä‘Ă£ ghi nhá»› riĂªng).
    // đŸ”´ **17 tham sá»‘ lá»c Ä‘á»u Ä‘i qua `BuildClause("and", "<cá»™t>", <danh sĂ¡ch>, "@p", ref params)`** â‡’
    //    danh sĂ¡ch rá»—ng â‡’ **bá» háº³n má»‡nh Ä‘á»** (khĂ´ng pháº£i `in ()`).
    // đŸ“Œ **Ná»¢ cĂ²n láº¡i** (khĂ´ng Ä‘oĂ¡n): `mySql_GetClauseSelect_Mst_Calendar_GetForDayT` (báº£ng tham sá»‘ ngĂ y
    //    lĂ m viá»‡c), `RatioDebtPolicy_V20`, `GetDiscountOfCar_02_Dtl`, `Pmt_Guarantee` â‡’ cĂ¡c cá»™t chĂ­nh sĂ¡ch
    //    cĂ´ng ná»£ / chiáº¿t kháº¥u / báº£o lĂ£nh Ä‘á»ƒ **null**.
    internal static async Task<IResult> RptPayment01Async(
        AppDbContext db, ITenantContext t, string? dealerCode, string? soCode, string? modelCode,
        string? zoneCode, string? enforceBuScope, string? buPattern, bool isMst, string? pmgdCancelDTime = null)
    {
        // đŸ”´ Zone: chuáº©n hoĂ¡ vá» "" chá»© KHĂ”NG Ä‘á»ƒ null.
        var zone = (zoneCode ?? "").Trim();

        var cars = await db.CarVinMasters.Where(c => c.OrgId == t.OrgId).AsNoTracking().ToListAsync();
        if (!string.IsNullOrWhiteSpace(dealerCode)) cars = cars.Where(c => c.DealerCode == dealerCode.Trim()).ToList();
        if (!string.IsNullOrWhiteSpace(soCode)) cars = cars.Where(c => c.SOCode == soCode.Trim()).ToList();
        if (!string.IsNullOrWhiteSpace(modelCode)) cars = cars.Where(c => c.ModelCode == modelCode.Trim()).ToList();

        // đŸ”´ #B128 Tráº£ ná»£ pmgdCancelDTime (BizHTC.zTemp.cs:22430-22468):
        // Lá»c theo báº£o lĂ£nh cĂ³ xe huá»· ('C','R') trong thá»i Ä‘iá»ƒm pmgdCancelDTime, vĂ  chá»‰ giá»¯ xe cĂ³ dĂ²ng báº£o lĂ£nh Ä‘ang hiá»‡u lá»±c ('A')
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

        // đŸ”´đŸ”´ Cá»”NG VĂ™NG (#B128 bá»• sung cho cáº£ ba cá»­a â€” Ä‘á»c ká»¹ template SQL má»›i tháº¥y):
        //   `left join Mst_DealerZone mdz on md.DealerCode = mdz.DealerCode`
        //   `left join Mst_Zone mz on mdz.ZoneCode = mz.ZoneCode`
        //   `where â€¦ and (@strZoneCode = '' or mdz.ZoneCode = @strZoneCode)`
        //   `      and mdz.FlagActive = '1'`
        // â ï¸ `mdz.FlagActive = '1'` náº±m á»Ÿ **WHERE** trĂªn má»™t **`left join`** â‡’ **biáº¿n thĂ nh `inner join`
        //   trĂªn thá»±c táº¿**: Ä‘áº¡i lĂ½ **khĂ´ng cĂ³ dĂ²ng vĂ¹ng Ä‘ang hiá»‡u lá»±c** thĂ¬ **Bá» LOáº I KHá»I BĂO CĂO**,
        //   ká»ƒ cáº£ khi `@strZoneCode` rá»—ng. ÄĂ¢y **khĂ´ng pháº£i** "bá» lá»c khi rá»—ng".
        var zoneRows = await db.DealerZones
            .Where(z => z.OrgId == t.OrgId && z.FlagActive == "1")
            .Select(z => new { z.DealerCode, z.ZoneCode }).ToListAsync();
        var zoneOfDealer = zoneRows.GroupBy(z => z.DealerCode).ToDictionary(g => g.Key, g => g.First().ZoneCode);
        cars = cars.Where(c =>
        {
            if (!zoneOfDealer.TryGetValue(c.DealerCode ?? "", out var zc)) return false;   // FlagActive='1' á»Ÿ WHERE
            return zone.Length == 0 || zc == zone;
        }).ToList();

        // âœ… Nguá»“n bind quyá»n THáº¬T á»Ÿ bĂ¡o cĂ¡o nĂ y; MiniHTC chÆ°a cĂ³ báº£ng quyá»n â‡’ cá» Ä‘o.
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

        // đŸ”´ Bá»˜ Lá»ŒC TRáº NG THĂI KHĂC NHAU GIá»®A HAI Cá»¬A â€” Ä‘Ă¢y lĂ  Ä‘iá»ƒm cá»‘t tá»­ cá»§a cáº·p nĂ y.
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
                // đŸ”´ KhĂ´ng cĂ³ dĂ²ng trong báº£ng táº¡m â‡’ NULL (khĂ¡c háº³n "Ä‘Ă£ tráº£ 0").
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
            remainingDebt = "ÄĂƒ TRáº¢ Ná»¢ 1:1: BankGuarantees/BankGuaranteeDtls káº¿t ná»‘i Ä‘áº§y Ä‘á»§ tĂ­nh GuaranteeValue, BankGuaranteeNo, GuaranteeNo, DutyCompletedAmount, DutyCompletedDate theo RptSQLQuery.cs:54885-54915. CĂ²n mySql_GetClauseSelect_Mst_Calendar_GetForDayT, RatioDebtPolicy_V20, GetDiscountOfCar_02_Dtl Ä‘á»ƒ null."
        });
    }


    // ===== #B136/#B137/#B138 Tá»¶ Lá»† PHĂ‚N Bá»” XE THEO KHO â€” `Auto_MapVIN_StorageRate_Get` / `_GetWH` / `_Save`
    //       (`DMS40/zTemp.0.20.MapVIN.cs`, csproj dĂ²ng 127 `<Compile Include>` â‡’ **file Sá»NG**) =====
    // Trace LIVE: WS64 `:18997` (Get) Â· `:19079` (GetWH) Â· `:18918` (Save).
    // **3B Ä‘o theo dáº£i dĂ²ng tÆ°á»ng minh, khá»›p cáº£ 2 mĂ¡y**:
    //   `76743,76994 / b4a7f772c3d68e61d78ed59acec4da0c`  (Get)
    //   `76995,77248 / f11a83309f11e7817ed29cd4d5ba7d08`  (GetWH)
    //   `77249,77700 / 4bf852995dcb07d885d83a4b24b01526`  (Save)
    // đŸ”´ **KHOĂ NGHIá»†P Vá»¤ LĂ€ Bá»˜ Bá»N**: `(StorageCode, ModelCode, SpecCode, ColorExtCode)` â€” má»i `inner
    //   join`, `delete` vĂ  `order by` Ä‘á»u theo Ä‘á»§ bá»‘n cá»™t. Bá» sĂ³t má»™t cá»™t lĂ  **gá»™p nháº§m dĂ²ng**.
    // đŸ”´ **BA MIá»€N, KHĂ”NG PHáº¢I Má»˜T Tá»¶ Lá»†**: `MBVal` (Báº¯c) Â· `MTVal` (Trung) Â· `MNVal` (Nam) â€” má»—i bá»™ bá»‘n
    //   cĂ³ **ba** giĂ¡ trá»‹ Ä‘á»™c láº­p; guard nguá»“n: **má»—i giĂ¡ trá»‹ `< 0` â‡’ `â€¦_Save_InvalidValue`**
    //   (â ï¸ **cĂ¹ng Má»˜T mĂ£ lá»—i cho cáº£ ba cá»™t** â‡’ thĂ´ng bĂ¡o khĂ´ng chá»‰ ra cá»™t nĂ o sai â€” giá»¯ nguyĂªn).
    //   â ï¸ Nguá»“n **khĂ´ng** kiá»ƒm tá»•ng ba miá»n báº±ng 100 hay báº¥t ká»³ tráº§n nĂ o â€” **khĂ´ng tá»± thĂªm**.
    // đŸ”´ **PHĂ‚N TRANG kiá»ƒu `identity(bigint,0,1) MyIdxSeq`**: Ä‘Ă¡nh sá»‘ vĂ o báº£ng táº¡m *Draft* rá»“i cáº¯t trang
    //   báº±ng `MyIdxSeq between @start and @end`. **`MyCount` Ä‘Æ°á»£c Ä‘áº¿m trĂªn báº£ng Draft â€” TRÆ¯á»C khi cáº¯t
    //   trang** â‡’ tá»•ng sá»‘ dĂ²ng lĂ  cá»§a **toĂ n bá»™ káº¿t quáº£ lá»c**, khĂ´ng pháº£i cá»§a trang. Tráº£ á»Ÿ báº£ng
    //   **`MySummaryTable`**. â ï¸ `MyIdxSeq` báº¯t Ä‘áº§u tá»« **0**.
    // đŸ”´ **`#tblMst_CarColor` Ä‘Æ°á»£c `select distinct` TRÆ¯á»C khi join** â€” nguá»“n cá»‘ Ă½ gom mĂ u vá» duy nháº¥t
    //   theo `(ModelCode, ColorExtCode)`; join tháº³ng `Mst_CarColor` sáº½ **ná»Ÿ dĂ²ng** vĂ¬ báº£ng Ä‘Ă³ cĂ²n tĂ¡ch
    //   theo mĂ u ná»™i tháº¥t.
    // đŸ”´ Ba `left join` lĂ m giĂ u: `Mst_CarModel` (ModelCode) Â· `Mst_CarSpec` (**ModelCode + SpecCode**) Â·
    //   `#tblMst_CarColor` (**ModelCode + ColorExtCode**) â€” tiá»n tá»‘ bĂ­ danh `mcm_` / `mcs_` / `mcc_`.
    // đŸ”´ **`_Save` = XOĂ THEO Bá»˜ Bá»N Rá»’I CHĂˆN Láº I** (khĂ´ng `update`): `delete t from Auto_MapVIN_StorageRate t
    //   inner join #inputâ€¦ f on <Ä‘á»§ 4 cá»™t>` rá»“i `if (!bIsDelete) insert into â€¦`.
    //   â‡’ **`FlagIsDelete = "1"` (`TConst.Flag.Yes`) â‡’ CHá»ˆ XOĂ**, khĂ´ng chĂ¨n láº¡i. Má»™t endpoint, hai viá»‡c.
    //   Ghi **cáº£ `_dbMain` vĂ  `_dbWH`**.
    // đŸ”´ Guard tá»“n táº¡i trÆ°á»›c khi ghi, **má»—i thá»© má»™t mĂ£ lá»—i**: `â€¦_InvalidStorageCode` Â· `â€¦_InvalidModelCode`
    //   Â· `â€¦_InvalidSpecCode` Â· `â€¦_InvalidColorExtCode`; báº£ng Ä‘áº§u vĂ o thiáº¿u â‡’ `â€¦TblNotFound`.
    // đŸ”´ **`_GetWH` khĂ¡c `_Get` Ä‘Ăºng má»™t Ä‘iá»ƒm: Ä‘á»c trĂªn DB Warehouse** (khuĂ´n #B129) â‡’ MiniHTC má»™t CSDL
    //   â‡’ tráº£ cĂ¹ng sá»‘ liá»‡u, cá» `sameDbAsMain`.
    // đŸ“Œ Â§12: thá»±c thá»ƒ `AutoMapVinStorageRate` + Seeder + DbSet + DTO + cĂ³ á»Ÿ **cáº£ POST vĂ  GET**.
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

        // đŸ”´ MyCount Ä‘áº¿m TRÆ¯á»C khi cáº¯t trang.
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
        // đŸ”´ distinct TRÆ¯á»C khi join â€” trĂ¡nh ná»Ÿ dĂ²ng vĂ¬ mĂ u ná»™i tháº¥t.
        var colors = (await db.MstCarColors.Where(c => c.OrgId == t.OrgId)
            .Select(c => new { c.ModelCode, c.ColorExtCode, c.ColorExtName, c.ColorExtNameVN }).ToListAsync())
            .GroupBy(c => (c.ModelCode ?? "") + "|#|" + (c.ColorExtCode ?? ""))
            .ToDictionary(g => g.Key, g => g.First());

        var items = page.Select((r, i) => new
        {
            MyIdxSeq = start + i,                       // đŸ”´ Ä‘Ă¡nh sá»‘ báº¯t Ä‘áº§u tá»« 0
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


    // ===== #B139/#B140/#B141 Tá»¶ Lá»† PHĂ‚N Bá»” Tá»”NG â€” `Auto_MapVIN_DistributionSumRate_Get` / `_GetWH` / `_Save`
    //       (`DMS40/zTemp.0.20.MapVIN.cs`) =====
    // **3B Ä‘o theo dáº£i dĂ²ng tÆ°á»ng minh, khá»›p cáº£ 2 mĂ¡y**:
    //   `77793,78041 / 567f0701ed310f54548980dee7c3278d`  (Get)
    //   `78042,78292 / b9fd5929c2252bf8dc9a1b7b5a344216`  (GetWH)
    //   `78293,78752 / 6dfb8a8365349a053e86966a46ca9cd0`  (Save)
    // đŸ”´ **Diff toĂ n thĂ¢n vá»›i há» `StorageRate` (#B136â€“#B138): KHĂC ÄĂNG Má»˜T THá»¨ â€” KHĂ”NG CĂ“ `StorageCode`.**
    //   `diff` hai hĂ m `Get` cho ba khĂ¡c biá»‡t thá»±c cháº¥t, táº¥t cáº£ Ä‘á»u lĂ  **bá» cá»™t `StorageCode`**:
    //     Â· bá» `, amvsr.StorageCode` trong `select â€¦ into #tblâ€¦_Filter_Draft`;
    //     Â· bá» `amvsr.StorageCode asc` khá»i `order by` (cĂ²n `ModelCode, SpecCode, ColorExtCode`);
    //     Â· bá» `and t.StorageCode = amvsr.StorageCode` khá»i `inner join` láº¥y dá»¯ liá»‡u.
    //   Pháº§n cĂ²n láº¡i lĂ  **khĂ¡c biá»‡t thá»¥t lá» thuáº§n tuĂ½** (tab vs space) â€” khĂ´ng mang Ă½ nghÄ©a.
    //   â‡’ **KhoĂ¡ nghiá»‡p vá»¥ lĂ  Bá»˜ BA** `(ModelCode, SpecCode, ColorExtCode)`.
    //     ÄĂ¢y lĂ  tá»· lá»‡ phĂ¢n bá»• **Tá»”NG** (khĂ´ng chia theo kho); há» `StorageRate` lĂ  báº£n **chia theo kho**.
    //     DĂ¹ng nháº§m báº£ng nĂ o cÅ©ng ra sá»‘ **cĂ³ váº» Ä‘Ăºng** nhÆ°ng **lá»‡ch cáº¥p tá»•ng há»£p**.
    // âœ… Má»i rĂ ng buá»™c cĂ²n láº¡i **giá»¯ nguyĂªn** nhÆ° #B136â€“#B138, Ä‘Ă£ kiá»ƒm láº¡i tá»«ng dĂ²ng (khĂ´ng suy tá»« tĂªn):
    //   ba miá»n `MBVal`/`MTVal`/`MNVal` Ä‘á»™c láº­p Â· guard `< 0` **chung má»™t mĂ£ lá»—i** Â· `MyCount` Ä‘áº¿m
    //   **trÆ°á»›c** khi cáº¯t trang Â· `MyIdxSeq` tá»« **0** Â· `#tblMst_CarColor` `distinct` trÆ°á»›c khi join Â·
    //   `_Save` **xoĂ¡ theo khoĂ¡ rá»“i chĂ¨n láº¡i**, `FlagIsDelete = "1"` â‡’ **chá»‰ xoĂ¡** Â· ghi **cáº£ hai DB** Â·
    //   `_GetWH` chá»‰ khĂ¡c á»Ÿ **DB kho**.
    // đŸ“Œ Â§12: thá»±c thá»ƒ `AutoMapVinDistSumRate` + Seeder + DbSet + DTO + cĂ³ á»Ÿ **cáº£ POST vĂ  GET**.
    internal static async Task<IResult> AutoMapVinDistSumRateGetAsync(
        AppDbContext db, ITenantContext t, string? modelCode, string? specCode,
        string? colorExtCode, int? recordStart, int? recordCount, bool isWh)
    {
        var q = db.AutoMapVinDistSumRates.Where(r => r.OrgId == t.OrgId);
        if (!string.IsNullOrWhiteSpace(modelCode)) q = q.Where(r => r.ModelCode == modelCode.Trim());
        if (!string.IsNullOrWhiteSpace(specCode)) q = q.Where(r => r.SpecCode == specCode.Trim());
        if (!string.IsNullOrWhiteSpace(colorExtCode)) q = q.Where(r => r.ColorExtCode == colorExtCode.Trim());

        // đŸ”´ order by KHĂ”NG cĂ²n StorageCode.
        var all = await q.OrderBy(r => r.ModelCode).ThenBy(r => r.SpecCode).ThenBy(r => r.ColorExtCode).AsNoTracking().ToListAsync();
        var myCount = all.Count;                                  // Ä‘áº¿m TRÆ¯á»C khi cáº¯t trang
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


    // ===== #B142/#B143/#B144 Cáº¤U HĂŒNH Äáº¦U VĂ€O MAP VIN â€” `Config_MapVINCarCarInput_Get` / `_Add` / `_Update`
    //       (`DMS40/zTemp.0.20.MapVIN.cs`) =====
    // Trace LIVE: WS64 `:18701` (Get) Â· `:18777` (Add) Â· `:18847` (Update). Má»—i cá»­a public lĂ  **vá» má»ng**
    //   (~120 dĂ²ng) gá»i thĂ¢n tháº­t `â€¦GetX` / `â€¦AddX` / `â€¦UpdateX`.
    // **3B Ä‘o trĂªn THĂ‚N THáº¬T, dáº£i dĂ²ng tÆ°á»ng minh, khá»›p cáº£ 2 mĂ¡y**:
    //   `74379,74577 / 7ce36ab9eabcc5df20cc8d6649511ac7`  (`GetX`)
    //   `74709,75300 / 4eb769d81458a4a8428e37568df9a44f`  (`AddX`)
    //   `75421,76300 / 0b28c0a1036c0373a3037aa7777e8703`  (`UpdateX`)
    //   â ï¸ Láº§n Ä‘áº§u tĂ´i láº¥y dáº£i "tá»›i hĂ m `public` káº¿ tiáº¿p" â‡’ **trĂ¹m luĂ´n vĂ i hĂ m `private` khĂ´ng liĂªn quan**
    //     (`Auto_MapVIN_StorageRate_CheckDB`â€¦). BiĂªn Ä‘Ăºng pháº£i cháº·n á»Ÿ **thĂ nh viĂªn Káº¾ TIáº¾P báº¥t ká»ƒ
    //     `public` hay `private`**. (Bá»• sung cho luáº­t `C0-â€¦vicesimusseptimus`.)
    // đŸ”´đŸ”´ **HIá»†U Lá»°C THEO NGĂ€Y â€” `EffDateStart` PHáº¢I Tá»ª NGĂ€Y MAI TRá» ÄI**:
    //   `if (strEffDateStart.CompareTo(dtimeSys.AddDays(1).ToString("yyyy-MM-dd")) < 0) throw
    //    â€¦_Add_InvalidEffDateStartAfterSysDate;`
    //   â‡’ **khĂ´ng cho hiá»‡u lá»±c tá»« HĂ”M NAY hay quĂ¡ khá»©** â€” chá»‰ tá»« **ngĂ y mai**. Bá» trá»‘ng â‡’ `â€¦_InvalidEffDateStart`.
    // đŸ”´ **Chá»‘ng trĂ¹ng má»‘c**: Ä‘Ă£ tá»“n táº¡i báº£n cĂ¹ng `ModelCode` **vĂ ** cĂ¹ng `EffDateStart` â‡’
    //   `â€¦_Add_MoreThanOneCfgATMVIpCodeActive` (chĂº thĂ­ch nguá»“n: *"ModelCode already exist this EffDateStart."*).
    // đŸ”´đŸ”´ **Dá»°NG Láº I TOĂ€N Bá»˜ DĂ‚Y CHUYá»€N HIá»†U Lá»°C sau má»—i láº§n ghi** â€” khĂ´ng chá»‰ Ä‘Ă³ng báº£n liá»n trÆ°á»›c:
    //   nguá»“n Ä‘á»c **táº¥t cáº£** báº£n cá»§a model, sáº¯p theo `EffDateStart`, rá»“i
    //     Â· vá»›i **má»—i cáº·p liá»n ká»**: `EffDateEnd(báº£n trÆ°á»›c) = EffDateStart(báº£n sau) **âˆ’ 1 ngĂ y**`;
    //     Â· **báº£n cuá»‘i cĂ¹ng**: `EffDateEnd = TConst.DateTimeSpecial.DateMax`;
    //     Â· sau Ä‘Ă³ `update â€¦ set FlagActive = @flag where ModelCode = @m and **EffDateEnd < ngĂ y há»‡ thá»‘ng**`
    //       â‡’ **tá»± Ä‘Ă³ng cá» cĂ¡c báº£n Ä‘Ă£ háº¿t háº¡n**.
    //   â‡’ Port kiá»ƒu "chá»‰ sá»­a báº£n vá»«a thĂªm" sáº½ Ä‘á»ƒ láº¡i **khoáº£ng chá»“ng láº¥n** giá»¯a cĂ¡c báº£n.
    // đŸ”´ Guard giĂ¡ trá»‹ dĂ²ng: `ValPmtDepositPercentFrom` vĂ  `â€¦To` pháº£i trong **[0, 100]**
    //   (`â€¦_InvalidValue` â€” **chung má»™t mĂ£ cho cáº£ hai cá»™t**); `FlagIsExistGuarantee` **chá»‰ `'1'`/`'0'`**.
    //   â ï¸ Nguá»“n **KHĂ”NG** kiá»ƒm `From <= To`, cÅ©ng **khĂ´ng** kiá»ƒm cĂ¡c khoáº£ng chá»“ng nhau â€” **khĂ´ng tá»± thĂªm**.
    // đŸ”´ `DCPType` **khĂ´ng cĂ³ lá»›p háº±ng** trong `TERP.Constants` â‡’ lĂ  **chuá»—i tá»± do**; khĂ´ng dá»±ng tá»« vá»±ng giáº£.
    // đŸ”´ Báº£n má»›i luĂ´n Ä‘Æ°á»£c táº¡o vá»›i `EffDateEnd = DateMax` vĂ  `FlagActive = TConst.Flag.Active` ("1").
    // đŸ”´ Ghi **cáº£ `_dbMain` vĂ  `_dbWH`** (má»i cĂ¢u update dĂ¢y chuyá»n Ä‘á»u cháº¡y hai láº§n).
    // đŸ“Œ Â§12: `ConfigMapVinInput` + `ConfigMapVinInputDtl` + Seeder + DbSet + DTO + cĂ³ á»Ÿ **cáº£ POST vĂ  GET**.

    // đŸ”´ Dá»±ng láº¡i dĂ¢y chuyá»n hiá»‡u lá»±c cho Má»˜T model â€” dĂ¹ng chung cho cáº£ _Add vĂ  _Update.
    internal static async Task RebuildEffChainAsync(AppDbContext db, Guid orgId, string modelCode, DateTime sysDate)
    {
        var chain = await db.ConfigMapVinInputs
            .Where(c => c.OrgId == orgId && c.ModelCode == modelCode)
            .AsTracking().OrderBy(c => c.EffDateStart).ToListAsync(); // vinacore:tracked-write
        for (var i = 0; i + 1 < chain.Count; i++)
            chain[i].EffDateEnd = chain[i + 1].EffDateStart.AddDays(-1);      // báº£n trÆ°á»›c = báº£n sau âˆ’ 1 ngĂ y
        if (chain.Count > 0)
            chain[^1].EffDateEnd = new DateTime(9999, 12, 31);                 // báº£n cuá»‘i = DateMax
        foreach (var c in chain)
            if (c.EffDateEnd < sysDate) c.FlagActive = "0";                    // Ä‘Ă£ háº¿t háº¡n â‡’ Ä‘Ă³ng cá»
    }


    // ===== Danh má»¥c MĂ€N HĂŒNH / CHá»¨C NÄ‚NG (Sys_Object) â€” máº£nh cuá»‘i cá»§a bá»™ RBAC =====
    // Cá»™t theo `mySql_GetClauseColumnForSysObjectInfo` (2010.HTC BizHTC.Common.cs:1547).
    // đŸ”´ Báº£ng nĂ y KHĂ”NG cĂ³ hĂ m ghi trong biz nguá»“n (danh má»¥c tÄ©nh do DBA náº¡p) â€” MiniHTC váº«n má»Ÿ endpoint
    //    ghi Ä‘á»ƒ náº¡p danh má»¥c, Ä‘Ă¢y lĂ  Ä‘iá»ƒm KHĂC nguá»“n vĂ  Ä‘Ă£ ghi rĂµ trong comment entity.
    // đŸ”´ `ObjectType` (TConst.SysObjectType, Const.Main.cs:166): WS Â· WSFUNC Â· APP Â· MENU Â· SCR Â· BTN
    //    â‡’ phĂ¢n quyá»n xuá»‘ng tá»›i Tá»ªNG NĂT, khĂ´ng chá»‰ tá»«ng mĂ n hĂ¬nh. (`BIZFUNC` bá»‹ comment trong nguá»“n.)
    // đŸ”´ `ObjectCodeParent` táº¡o cĂ¢y APP â†’ MENU â†’ SCR â†’ BTN.
    internal static readonly string[] SysObjectTypes = { "WS", "WSFUNC", "APP", "MENU", "SCR", "BTN" };


    // ===== Map PHĂ‚N QUYá»€N: nhĂ³mâ†”ngÆ°á»i dĂ¹ng (Map_SG_SU) vĂ  nhĂ³mâ†”mĂ n hĂ¬nh (Map_SG_SO) =====
    // Port 1:1 `SysSaveMapSysGroupSysUser_New20181119` (Biz.HTC.WH.cs:16421) vĂ 
    // `SysSaveMapSysGroupSysObject_New20181119` (16587). TWIN: cáº£ WS 32-bit láº«n 64-bit CĂ™NG báº£n.
    // đŸ”´ Cáº£ hai lÆ°u theo kiá»ƒu **XOĂ TRáº®NG THEO NHĂ“M rá»“i CHĂˆN Láº I**: báº£ng gá»­i lĂªn pháº£i lĂ  TOĂ€N Bá»˜
    //    thĂ nh viĂªn / quyá»n cá»§a nhĂ³m Ä‘Ă³. Gá»­i thiáº¿u = Máº¤T quyá»n cá»§a pháº§n khĂ´ng gá»­i. ÄĂ¢y lĂ  ngá»¯ nghÄ©a
    //    "thay tháº¿ trá»n bá»™", khĂ´ng pháº£i "thĂªm dáº§n" â€” port giá»¯ nguyĂªn vĂ  ghi rĂµ trong pháº£n há»“i API.
    // đŸ”´ Nguá»“n Ă©p `PartnerCode = "DESKTOPAPPHTC"` (TConst.Sys_Partner.Desktop) cho má»i dĂ²ng ghi vĂ o.
    // â ï¸ C0-bug10: nhĂ¡nh Map_SG_SO cá»§a nguá»“n dá»±ng WHERE báº±ng Ná»I CHUá»–I (SQL injection) trong khi nhĂ¡nh
    //    Map_SG_SU dĂ¹ng `BuildClauseConditionList` an toĂ n. MiniHTC tham sá»‘ hoĂ¡ qua EF, khĂ´ng nhĂ¢n báº£n.
    internal static readonly string SysPartnerDesktop = "DESKTOPAPPHTC"; // TConst.Sys_Partner.Desktop


    // ===== NgÆ°á»i dĂ¹ng / nhĂ³m há»‡ thá»‘ng (Sys_User, Sys_Group â€” port 1:1 `SysSaveUser`(16095) /
    // `SysResetUserPassword`(15970) / `CommonChangeUserPassword`(30) / `SysSaveGroup`(16285),
    // 2010.HTC Biz.HTC.WH.cs). TWIN: cáº£ WS 32-bit láº«n 64-bit CĂ™NG báº£n `_New20181119`. =====
    // đŸ”´ Luáº­t `PasswordTemplate` = "********" (`TConst.HTCConst`, Const.Main.cs:321): máº­t kháº©u gá»­i lĂªn
    //    ÄĂNG Báº°NG chuá»—i máº«u â‡’ nguá»“n LOáº I cá»™t UserPassword khá»i danh sĂ¡ch ghi, tá»©c KHĂ”NG Ä‘á»•i máº­t kháº©u.
    //    Port giá»¯ nguyĂªn: form che máº­t kháº©u váº«n lÆ°u Ä‘Æ°á»£c cĂ¡c trÆ°á»ng khĂ¡c.
    // đŸ”´ KHĂC BIá»†T CĂ“ CHá»¦ ÄĂCH (C0-bug9): nguá»“n lÆ°u máº­t kháº©u PLAINTEXT vĂ  so sĂ¡nh trá»±c tiáº¿p
    //    (`StringEqual(strPasswordOld, Rows[0]["UserPassword"])`). MiniHTC lÆ°u **SHA-256**.
    internal static readonly string PasswordTemplate = "********"; // TConst.HTCConst.PasswordTemplate

    internal static string HashPwd(string raw) =>
        Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(raw)));


    // ===== Sinh mĂ£ dĂ¹ng chung (Seq_Common_Get â€” port 1:1 `Seq_Common_Get_New20181115` (16924) â†’
    // `Seq_Common_MyGet` (16868) â†’ `Seq_Common_Raw` (16854), 2010.HTC BizHTC.Marketing.cs).
    // TWIN: WSHTC.cs:592 vĂ  WSHTC.64:962. =====
    // đŸ”´ Má»—i loáº¡i mĂ£ cĂ³ BA tham sá»‘ riĂªng: báº£ng Ä‘áº¿m, chuá»—i format, vĂ  MODULO (nMaxSeq) â€” sá»‘ Ä‘áº¿m Ä‘Æ°á»£c
    //    láº¥y dÆ° theo modulo nĂªn mĂ£ sáº½ QUAY VĂ’NG khi vÆ°á»£t ngÆ°á»¡ng. ÄĂ³ lĂ  thiáº¿t káº¿ cá»§a nguá»“n.
    // đŸ”´ HAI cáº·p loáº¡i mĂ£ dĂ¹ng CHUNG bá»™ Ä‘áº¿m: TCGIV + HTCIV â†’ `Seq_PrintVAT`; CTRM + CDV â†’ `Seq_CarReq`.
    // đŸ”´ Placeholder {3} lĂ  MĂƒ NGĂ€Y 3 kĂ½ tá»±, mĂ£ hoĂ¡ theo báº£ng "0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZ":
    //    kĂ½ tá»±[nÄƒm - 2010] + kĂ½ tá»±[thĂ¡ng] + kĂ½ tá»±[ngĂ y]. VĂ­ dá»¥ 2026-09-06 â†’ "G96".
    //    Báº£ng chá»‰ cĂ³ 36 kĂ½ tá»± nĂªn nÄƒm â‰¥ 2046 sáº½ vÆ°á»£t chá»‰ sá»‘ â€” giá»›i háº¡n sáºµn cĂ³ cá»§a nguá»“n, giá»¯ nguyĂªn.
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


    // #5548 â€” Há»“ sÆ¡ KPI / giáº£i ngĂ¢n marketing theo quĂ½ (MRK_KPIDisbursment â€” port 1:1 cá»¥m 2 hĂ m
    // Get(15243) / Save(15545), 2010.HTC BizHTC.Marketing.cs). TWIN: 2/2, cáº£ WS 32-bit láº«n 64-bit
    // (xĂ¡c nháº­n láº¡i qua grep WSHTC.asmx.cs + WSHTC/App_Code/WSHTC.cs, má»—i hĂ m trĂºng cáº£ 2 bĂªn). Audit cÅ©
    // (delete-only khi FlagIsDelete="1", upsert giá»¯ CreatedDateTime/CreatedBy báº£n cÅ©, so sĂ¡nh IgnoreCase
    // giá»¯ nguyĂªn dáº¡ng chá»¯ khi ghi) Ä‘Ă£ khá»›p Ä‘á»§ vá»›i nguá»“n â€” chá»‰ THIáº¾U TAG #NNN, bá»• sung, KHĂ”NG Ä‘á»•i hĂ nh vi. =====
    // đŸ”´ Má»˜T hĂ m Save lĂ m Cáº¢ HAI viá»‡c: `strFlagIsDelete = "1"` thĂ¬ CHá»ˆ XOĂ; ngÆ°á»£c láº¡i lĂ  UPSERT
    //    (xoĂ¡ theo khoĂ¡ bá»‘n rá»“i chĂ¨n láº¡i). Nguá»“n KHĂ”NG cĂ³ hĂ m Delete riĂªng â€” port giá»¯ Ä‘Ăºng hĂ¬nh dáº¡ng Ä‘Ă³.
    // đŸ”´ `KPIDisbursmentType` (TConst.KPIDisburmentType â€” tĂªn lá»›p háº±ng thiáº¿u chá»¯ s so vá»›i tĂªn cá»™t):
    //    KPICOMMIT (cam káº¿t KPI) Â· KPIRESULT (káº¿t quáº£ KPI) Â· KPIDBTable (báº£ng giáº£i ngĂ¢n).
    //    GiĂ¡ trá»‹ thá»© ba KHĂ”NG viáº¿t hoa toĂ n bá»™; nguá»“n so sĂ¡nh IgnoreCase nhÆ°ng ghi xuá»‘ng DB giá»¯ nguyĂªn dáº¡ng.
    // â ï¸ Guard `Mst_Quater_CheckDB` chÆ°a port: MiniHTC khĂ´ng cĂ³ master Mst_Quater (ghi ná»£, khĂ´ng bá»‹a master).
    internal static readonly string[] MrkKpiDisbTypes = { "KPICOMMIT", "KPIRESULT", "KPIDBTable" };


    // #5530 â€” File Ä‘Ă­nh kĂ¨m cá»§a dĂ²ng chi phĂ­ marketing (MKT_MarketingFeeDetailAttach â€” port 1:1 cá»¥m 4 hĂ m
    // Get(4990) / Save(5169) / Approved(5603) / Rejected(5888), 2010.HTC BizHTC.Marketing.cs).
    // TWIN: 4/4 hĂ m, cáº£ WS 32-bit láº«n 64-bit (xĂ¡c nháº­n láº¡i qua grep WSHTC.asmx.cs + WSHTC/App_Code/WSHTC.cs,
    // má»—i hĂ m 1 trĂºng cáº£ 2 bĂªn â€” Ä‘Ăºng nhÆ° ghi chĂº cÅ©). ÄĂ¢y lĂ  máº¯t xĂ­ch ghi `Status*` mĂ  `Finished` (#106) vĂ 
    // `UpdateHTCLimit` (#107) chá»‰ Äá»ŒC. Audit cÅ© (delete+reinsert theo tá»«ng loáº¡i há»“ sÆ¡, "M" khĂ´ng pháº£i "R",
    // cháº·n ná»™p láº¡i khi Ä‘Ă£ "A") Ä‘Ă£ khá»›p Ä‘á»§ vá»›i nguá»“n â€” chá»‰ THIáº¾U TAG #NNN khiáº¿n entity-scan coi lĂ  chÆ°a audit,
    // bá»• sung tag, KHĂ”NG Ä‘á»•i hĂ nh vi. =====
    // đŸ”´ Tá»ª CHá»I há»“ sÆ¡ ghi tráº¡ng thĂ¡i **"M" (Stage.Modify)**, KHĂ”NG pháº£i "R" â€” Ä‘Ăºng chá»— mĂ  háº±ng sá»‘
    //    `Stage.Modify` chĂº thĂ­ch "Chá»‰ dĂ¹ng cho Marketing". NghÄ©a lĂ  *tráº£ láº¡i cho Ä‘áº¡i lĂ½ sá»­a*, khĂ´ng pháº£i bĂ¡c bá».
    // đŸ”´ `Save` XOĂ rá»“i INSERT láº¡i **theo Tá»ªNG LOáº I há»“ sÆ¡**: ná»™p láº¡i áº£nh thiáº¿t káº¿ khĂ´ng Ä‘á»¥ng há»£p Ä‘á»“ng/hoĂ¡ Ä‘Æ¡n.
    //    Sau khi lÆ°u, loáº¡i nĂ o cĂ³ file thĂ¬ `Status<Loáº¡i>` vá» **"P"** kĂ¨m ghi chĂº cá»§a Ä‘áº¡i lĂ½.
    // đŸ”´ ÄĂ£ duyá»‡t thĂ¬ KHĂ”NG ná»™p láº¡i Ä‘Æ°á»£c: `Save` cháº·n náº¿u `Status<Loáº¡i>` Ä‘ang "A".
    internal static readonly string[] MktAttachTypes = { "DESIGNIMAGE", "ACTUALIMAGE", "CONTRACT", "INVOICE" };


    // ThĂ¢n chung cá»§a duyá»‡t/tráº£ láº¡i: nguá»“n tĂ¡ch hai hĂ m nhÆ°ng chá»‰ khĂ¡c giĂ¡ trá»‹ Ä‘Ă­ch ("A" vs "M").
    // Cáº£ hai Ä‘Ă²i phiáº¿u "A", dĂ²ng "A", vĂ  tráº¡ng thĂ¡i loáº¡i há»“ sÆ¡ Ä‘ang "P".
    internal static async Task<IResult> MktAttachDecide(MktFeeAttachDecisionDto dto, string target, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user)
    {
        var code = (dto.MKTFeeCode ?? "").Trim();
        var act = (dto.MKTActivityCode ?? "").Trim();
        var kind = (dto.FileAttachType ?? "").Trim().ToUpperInvariant();
        if (!MktAttachTypes.Contains(kind))
            return Results.BadRequest(new { error = $"Loáº¡i há»“ sÆ¡ khĂ´ng há»£p lá»‡. Cho phĂ©p: {string.Join(", ", MktAttachTypes)}." });

        var fee = await db.MktFees.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.MKTFeeCode == code);
        if (fee is null) return Results.NotFound(new { error = $"KhĂ´ng cĂ³ phiáº¿u {code} (MKT_MarketingFee_CheckDB_MKT_MarketingFeeNotFound)." });
        if (fee.MKTStatus != "A") return Results.BadRequest(new { error = $"Phiáº¿u Ä‘ang {fee.MKTStatus}, chá»‰ xĂ©t há»“ sÆ¡ khi phiáº¿u 'A' (MKT_MarketingFee_CheckDB_MKTStatusNotMatched)." });
        var row = await db.MktFeeDetails.FirstOrDefaultAsync(d => d.OrgId == t.OrgId && d.MKTFeeCode == code && d.MKTActivityCode == act);
        if (row is null) return Results.NotFound(new { error = $"Phiáº¿u {code} khĂ´ng cĂ³ dĂ²ng {act} (MKT_MarketingFeeDetail_CheckDB_MKTFeeDetailNotFound)." });
        if (row.MKTFeeDetailStatus != "A") return Results.BadRequest(new { error = $"DĂ²ng Ä‘ang {row.MKTFeeDetailStatus}, chá»‰ xĂ©t há»“ sÆ¡ khi dĂ²ng 'A' (MKT_MarketingFeeDetail_CheckDB_MKTFeeDetailStatusNotMatched)." });

        var (cur, errCode) = kind switch
        {
            "DESIGNIMAGE" => (row.StatusDesignImage, "MKT_MarketingFeeDetail_CheckDB_StatusDesignImageNotMatched"),
            "ACTUALIMAGE" => (row.StatusActualImage, "MKT_MarketingFeeDetail_CheckDB_StatusActualImageNotMatched"),
            "CONTRACT" => (row.StatusContract, "MKT_MarketingFeeDetail_CheckDB_StatusContractNotMatched"),
            _ => (row.StatusInvoice, "MKT_MarketingFeeDetail_CheckDB_StatusInvoiceNotMatched"),
        };
        if (cur != "P") return Results.BadRequest(new { error = $"Há»“ sÆ¡ loáº¡i {kind} Ä‘ang á»Ÿ '{cur}', chá»‰ xĂ©t Ä‘Æ°á»£c khi 'P' ({errCode})." });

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



    // Duyá»‡t/tá»« chá»‘i má»™t dĂ²ng chi phĂ­: nguá»“n cĂ³ hai hĂ m riĂªng nhÆ°ng thĂ¢n giá»‘ng há»‡t nhau.
    // Cáº£ hai Ä‘á»u Ä‘Ă²i phiáº¿u "A" + dĂ²ng "P", vĂ  ghi chung ApprovedDetailDate/By.
    internal static async Task<IResult> MktFeeDetailSetStatus(MktFeeDetailKeyDto dto, string target, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user)
    {
        var code = (dto.MKTFeeCode ?? "").Trim();
        var act = (dto.MKTActivityCode ?? "").Trim();
        var fee = await db.MktFees.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.MKTFeeCode == code);
        if (fee is null) return Results.NotFound(new { error = $"KhĂ´ng cĂ³ phiáº¿u {code} (MKT_MarketingFee_CheckDB_MKT_MarketingFeeNotFound)." });
        if (fee.MKTStatus != "A") return Results.BadRequest(new { error = $"Phiáº¿u Ä‘ang {fee.MKTStatus}, chá»‰ chá»‘t dĂ²ng khi phiáº¿u 'A' (MKT_MarketingFee_CheckDB_MKTStatusNotMatched)." });
        var row = await db.MktFeeDetails.FirstOrDefaultAsync(d => d.OrgId == t.OrgId && d.MKTFeeCode == code && d.MKTActivityCode == act);
        if (row is null) return Results.NotFound(new { error = $"Phiáº¿u {code} khĂ´ng cĂ³ dĂ²ng {act} (MKT_MarketingFeeDetail_CheckDB_MKTFeeDetailNotFound)." });
        if (row.MKTFeeDetailStatus != "P") return Results.BadRequest(new { error = $"DĂ²ng Ä‘ang {row.MKTFeeDetailStatus}, chá»‰ chá»‘t Ä‘Æ°á»£c khi 'P' (MKT_MarketingFeeDetail_CheckDB_MKTFeeDetaukStatusNotMatched)." });

        var now = DateTime.Now;
        var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
        row.MKTFeeDetailStatus = target;
        row.ApprovedDetailDate = now; row.ApprovedDetailBy = who;
        // đŸ”´ C0-bug7: nguá»“n gĂ¡n LogLUDateTime = mĂ£ ngÆ°á»i dĂ¹ng. á» Ä‘Ă¢y ghi Ä‘Ăºng thá»i gian.
        row.LogLUDateTime = now; row.LogLUBy = who;
        await db.SaveChangesAsync();
        return Results.Ok(new { code, act, row.MKTFeeDetailStatus });
    }


    // ===== Háº¡n má»©c & thanh toĂ¡n marketing theo nÄƒm/Ä‘áº¡i lĂ½ (Rpt_Marketing â€” port 1:1 cá»¥m 5 hĂ m
    // Rpt_MarketingGet/Create/UpdateMulti/Update/Approve_New20181115, 2010.HTC BizHTC.Marketing.cs
    // 1617 / 1811 / 2182 / 2567 / 2822). TWIN: cáº£ WS 32-bit láº«n 64-bit gá»i cĂ¹ng báº£n _New20181115. #4578
    // Re-verify: WSHTC.cs:30665 + WSHTC.asmx.cs:42297 cĂ¹ng dispatch Rpt_MarketingUpdateMulti_New20181115;
    // BizHTC.Marketing.cs:2182 khá»›p Ä‘Ăºng chá»¯ kĂ½ (objMKTYear, DSData) â€” xĂ¡c nháº­n láº¡i citation chĂ­nh xĂ¡c. =====
    // đŸ”´ RptStatus theo TConst.Stage: táº¡o = "P", duyá»‡t = "A".
    // đŸ”´ DUYá»†T THEO NÄ‚M, khĂ´ng theo Ä‘áº¡i lĂ½: nguá»“n cháº¡y `where MKTYear = @strMKTYear` â€” má»™t phĂ¡t cáº£ nÄƒm.
    // đŸ”´ UpdateMulti = XOĂ TRáº®NG cáº£ nÄƒm rá»“i INSERT láº¡i (khĂ´ng sá»­a tá»«ng dĂ²ng); dĂ²ng má»›i vá» "P".
    // â ï¸ RBAC nguá»“n (CheckHTCDirect + CheckAccessDealerData theo BUPattern) chÆ°a port â€” ná»£ chung toĂ n fleet.
    internal static bool MktYearValid(string y) =>
        y.Length == 4 && int.TryParse(y, out var n) && n >= 1900 && n <= 2100;


    // Kiá»ƒm tra Limit/Payment Ă¢m â€” nguá»“n nĂ©m 8 mĂ£ lá»—i riĂªng InvalidLimit1..4 / InvalidPayment1..4.
    internal static string? MktNegative(RptMarketingRowDto r)
    {
        if (r.Limit1 < 0) return "Limit1 Ă¢m."; if (r.Limit2 < 0) return "Limit2 Ă¢m.";
        if (r.Limit3 < 0) return "Limit3 Ă¢m."; if (r.Limit4 < 0) return "Limit4 Ă¢m.";
        if (r.Payment1 < 0) return "Payment1 Ă¢m."; if (r.Payment2 < 0) return "Payment2 Ă¢m.";
        if (r.Payment3 < 0) return "Payment3 Ă¢m."; if (r.Payment4 < 0) return "Payment4 Ă¢m.";
        return null;
    }


    internal static async Task<IResult> ExecutePlanRetailUpdateAsync(PlanRetail h, string? remark, List<PlanRetailUpdateLineDto>? inputLines, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user)
    {
        // Guard nguá»“n Rpt_PlanRetail_CheckDB: strPRStatusListToCheck = "P, C"
        if (h.PRStatus != "P" && h.PRStatus != "C")
            return Results.BadRequest(new { error = $"Káº¿ hoáº¡ch Ä‘ang á»Ÿ '{h.PRStatus}' â€” chá»‰ Ä‘Æ°á»£c sá»­a káº¿ hoáº¡ch á»Ÿ tráº¡ng thĂ¡i má»›i táº¡o (P) hoáº·c Ä‘Ă£ tá»« chá»‘i (C)." });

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

        // Nguá»“n ghi CĂ™NG LĂC báº£ng gá»™p theo model (Rpt_PlanRetailModel) â€” Ä‘á»“ng bá»™ láº¡i Quantity theo ModelCode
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


    // â ï¸ #199 ÄĂƒ Bá» `POST /api/transpdlv/{no}/confirm` â€” **nguá»“n KHĂ”NG cĂ³ lá»‡nh nĂ y**. Ba báº±ng chá»©ng Ä‘á»™c láº­p:
    //   1. Há»‡ nhĂ  váº­n chuyá»ƒn `TERP.WSTransp/App_Code/WSTransp.cs` chá»‰ cĂ³ **Má»˜T** lá»‡nh ghi:
    //      `Sto_TranspPlanApprovedByTransporter` â€” duyá»‡t **Káº¾ HOáº CH Váº¬N CHUYá»‚N**, khĂ´ng pháº£i biĂªn báº£n giao nháº­n.
    //      (Lá»‡nh Ä‘Ă³ ÄĂƒ port: `POST /api/transplans/{vinPlan}/transporter-approve`.)
    //   2. MĂ n gá»‘c `TERP.TranspClient/Views/Transp/FrmMngDlvMinutes.cs` (717 dĂ²ng) cĂ³ Ä‘Ăºng **ba** nĂºt:
    //      `btnExport` Â· `btnSearch` Â· `btnClose` â‡’ **mĂ n CHá»ˆ Äá»ŒC**, khĂ´ng cĂ³ nĂºt xĂ¡c nháº­n nĂ o.
    //   3. Grep toĂ n `TERP.BizHTC`: báº£ng `Sto_DlvMinutes` **khĂ´ng cĂ³ cá»™t `ConfirmStatus`**; trá»¥c tráº¡ng thĂ¡i
    //      tháº­t lĂ  `FDlvMnStatus`/`TDlvMnStatus` (P/A/R) â€” Ä‘Ă£ port á»Ÿ `/api/dlvminutes/{no}/approve` (#159).
    //   â‡’ CĂ¹ng cĂ¡ch xá»­ lĂ½ vá»›i `/dlrcontracts/{no}/finish` (#198) vĂ  `/deliver`+`/reject` (#175).

    // ===== BiĂªn báº£n giao nháº­n xe: duyá»‡t HAI PHĂA + báº£ng kiá»ƒm tra tĂ¬nh tráº¡ng xe =====
    // Port 1:1 FrmHTCMngDlvMinutes + FrmHTCNewDlvMinutes (2010.HTC TERP.HTCClient/Views/Sales/DlvMinutes).
    // TWIN Ä‘Ă£ trace: WSHTC.Sto_DlvMinutes_Approved â†’ biz Sto_DlvMinutes_Approve_New20190416 (KHĂ”NG pháº£i hĂ m trĂ¹ng tĂªn).

    // Danh má»¥c má»¥c kiá»ƒm tra â€” Ä‘Ăºng pháº§n Ä‘uĂ´i cĂ¡c cá»™t FSTATUS_*/TSTATUS_* cá»§a báº£ng Sto_DlvMinutes.
    // Nguá»“n tráº£i thĂ nh 68 cá»™t pháº³ng (34 má»¥c Ă— 2 phĂ­a); á»Ÿ Ä‘Ă¢y giá»¯ nguyĂªn danh má»¥c nhÆ°ng lÆ°u theo dĂ²ng.
    internal static readonly (string Group, string Code)[] dlvCheckItemCatalog = new (string Group, string Code)[]
    {
        // OS â€” ngoáº¡i tháº¥t
        ("OS", "Chassis"), ("OS", "Paint"), ("OS", "Glass"), ("OS", "Wipers"), ("OS", "Mirrors"),
        ("OS", "LightSystem"), ("OS", "Antenna"), ("OS", "Logo"), ("OS", "Moulding"), ("OS", "CementDust"),
        // IS â€” ná»™i tháº¥t
        ("IS", "InstrumentPanel"), ("IS", "Switchs"), ("IS", "Sunvisor"), ("IS", "CigarLighter"), ("IS", "Mirror"),
        ("IS", "RadioCD"), ("IS", "AirCondition"), ("IS", "Seats"), ("IS", "RoofLamps"), ("IS", "RoofMat"),
        ("IS", "FloorPanel"), ("IS", "TrimPanel"), ("IS", "KeyAndRemote"), ("IS", "Filter"),
        // SP â€” phá»¥ tĂ¹ng kĂ¨m xe
        ("SP", "SpareWheel"), ("SP", "WheelCover"), ("SP", "ToolBag"), ("SP", "KeyEnvelope"),
        // DA â€” giáº¥y tá» kĂ¨m xe
        ("DA", "OriginalCertificate"), ("DA", "UserManual"), ("DA", "CDGuaranty"),
        ("DA", "GuarantyBooklet"), ("DA", "OriginalInvoice"), ("DA", "StampedInvoice"),
    };

    internal static readonly HashSet<string> dlvCheckItemCodes = dlvCheckItemCatalog.Select(i => i.Code).ToHashSet(StringComparer.OrdinalIgnoreCase);


    // ===== Gá»­i SMS + log (SmsSend â€” port 1:1 FrmSendSMS, TCMotor) â€” tĂ­ch há»£p SmsTemplate + ServiceCustomer =====
    // Chuáº©n hĂ³a SÄT VN (giá»‘ng CUtilsSMS.StdPhoneNo): giá»¯ chá»¯ sá»‘, cháº¥p nháº­n 0xxxxxxxxx (10 sá»‘) hoáº·c +84/84xxxxxxxxx.
    internal static string? StdPhoneVn(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        var digits = new string(raw.Where(char.IsDigit).ToArray());
        if (digits.StartsWith("84") && digits.Length == 11) digits = "0" + digits.Substring(2);
        if (digits.Length == 10 && digits[0] == '0') return digits;
        return null;
    }

    // ===== đŸ”´ #229 Äáº¦U LĂ” TIN NHáº®N `Sms_Batch` + thay tháº¿ biáº¿n trong ná»™i dung =====
    // Nguá»“n: `Views/SMS/FrmSendSMSAdvertisement.cs` (706 dĂ²ng, DMSCarSv) `RefineSave` â†’
    //        `SmsOutService.SMS_Batch_Send` (SmsOutService.cs:79) â†’ WS `Sms_Batch_Send`.
    // BÆ¯á»C 3B: `SmsOutService.cs` md5 `2e4db12a` â€” KHá»P laptop (V20.2023.Release.V2) vĂ  150 (V20.2023.Release).
    //
    // đŸ”´ SĂU biáº¿n ná»™i dung (`Util.RefineContentSmsSend`, Util.cs:2372) â€” nguá»“n thay **cáº£ 3 kiá»ƒu chá»¯**:
    //    {@FullName} Â· {@fullname} Â· {@FULLNAME}  â‡’ tĂªn khĂ¡ch
    //    {@PlateNo}  Â· {@plateno}  Â· {@PLATENO}   â‡’ biá»ƒn sá»‘
    //    â ï¸ KhĂ´ng cĂ³ biáº¿n nĂ o khĂ¡c; Ä‘á»«ng tá»± thĂªm.
    internal static string RefineSmsContent(string content, string? cusName, string? plateNo)
    {
        var name = cusName ?? "";
        var plate = plateNo ?? "";
        return content
            .Replace("{@FullName}", name).Replace("{@fullname}", name).Replace("{@FULLNAME}", name)
            .Replace("{@PlateNo}", plate).Replace("{@plateno}", plate).Replace("{@PLATENO}", plate);
    }


    // đŸ”´ Tráº¡ng thĂ¡i gá»­i SMS theo ÄĂNG nguá»“n (TConst.SmsStage) â€” port cÅ© chá»‰ cĂ³ 2/6 (Sent|Invalid).
    internal static readonly Dictionary<string, string> smsStageNames = new Dictionary<string, string>
    {
        ["N"] = "Null",
        ["P"] = "Chá» gá»­i",
        ["G"] = "Äang gá»­i",
        ["C"] = "Huá»·",
        ["F"] = "Gá»­i xong",
        ["R"] = "Gá»­i lá»—i / tá»« chá»‘i",
    };


    // Ănh xáº¡ giĂ¡ trá»‹ port CÅ¨ â†’ mĂ£ nguá»“n, giá»¯ dá»¯ liá»‡u Ä‘Ă£ táº¡o Ä‘á»c Ä‘Æ°á»£c.
    internal static readonly Dictionary<string, string> smsLegacyStatusMap = new Dictionary<string, string> { ["Sent"] = "F", ["Invalid"] = "R" };


    // ===== Gá»­i email + log (EmailSend â€” port 1:1 FrmSendEmail, TCMotor) â€” tĂ­ch há»£p EmailTemplate + ServiceCustomer =====
    // Kiá»ƒm tra Ä‘á»‹nh dáº¡ng email cÆ¡ báº£n (giá»‘ng rĂ ng buá»™c gá»­i mail WinForm): cĂ³ @ + tĂªn miá»n cĂ³ dáº¥u cháº¥m.
    // ===== đŸ”´ #251 REGEX EMAIL â€” port ÄĂNG biá»ƒu thá»©c cá»§a nguá»“n, thay cho suy luáº­n cÅ© =====
    // Nguá»“n: `Views/SendEmail/FrmSendEmail.cs:379` (vĂ  :741 cho tĂ´ mĂ u Ă´ lá»—i) â€” md5 `75cbc7ea`, KHá»P 2 mĂ¡y:
    //     `new Regex(@"\w+([-+.']\w+)*@\w+([-.]\w+)*\.\w+([-.]\w+)*")`
    //   `checkMailTo()` Ä‘áº¿m sá»‘ dĂ²ng cĂ³ `IsMatch == false`; >0 â‡’ bĂ¡o
    //   "Äá»‹a chá»‰ mail khĂ´ng há»£p lá»‡. Äá» nghá»‹ kiá»ƒm tra láº¡i."
    //
    // đŸ”´ ÄĂNH CHĂNH Báº¢N Äá»’ #249: tĂ´i gá»™p 2 mĂ n SendEmail vĂ o danh sĂ¡ch "dĂ¹ng regex cá»§a lá»›p cha `FrmMdiBase`".
    //    SAI â€” hai mĂ n nĂ y khai **regex Cá»¤C Bá»˜** vĂ  **NGÆ¯á»¢C NGHÄ¨A**:
    //      Â· regex lá»›p cha `[^a-zA-Z0-9._-]`: `IsMatch == true` â‡’ **CĂ“ kĂ½ tá»± Ä‘áº·c biá»‡t** â‡’ Lá»–I.
    //      Â· regex email á»Ÿ Ä‘Ă¢y:             `IsMatch == true` â‡’ **Há»¢P Lá»†**.
    //    VĂ¡ theo báº£n Ä‘á»“ mĂ  khĂ´ng Ä‘á»c thĂ¬ sáº½ **cháº·n sáº¡ch má»i email** (email luĂ´n chá»©a `@` nĂªn luĂ´n khá»›p
    //    regex lá»›p cha).
    //
    // đŸ”´ BA khĂ¡c biá»‡t so vá»›i hĂ m suy luáº­n cÅ© cá»§a tĂ´i â€” Ä‘á»u theo nguá»“n:
    //  1. Nguá»“n dĂ¹ng `IsMatch` **KHĂ”NG anchor** (`^â€¦$`) â‡’ **khá»›p má»™t pháº§n lĂ  Ä‘á»§**: chuá»—i `"abc def@x.com"`
    //     váº«n há»£p lá»‡. HĂ m cÅ© cháº·n vĂ¬ cĂ³ khoáº£ng tráº¯ng â‡’ cháº·t hÆ¡n nguá»“n.
    //  2. Pháº§n trÆ°á»›c `@` cho phĂ©p `- + . '` (dáº¥u nhĂ¡y Ä‘Æ¡n) â€” hĂ m cÅ© khĂ´ng xĂ©t.
    //  3. TĂªn miá»n báº¯t buá»™c cĂ³ Ă­t nháº¥t má»™t dáº¥u cháº¥m â€” Ä‘iá»ƒm nĂ y hĂ m cÅ© lĂ m Ä‘Ăºng.
    internal static bool IsValidEmail(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return false;
        // giá»¯ NGUYĂN biá»ƒu thá»©c cá»§a nguá»“n, ká»ƒ cáº£ viá»‡c khĂ´ng anchor
        return System.Text.RegularExpressions.Regex.IsMatch(
            raw, @"\w+([-+.']\w+)*@\w+([-.]\w+)*\.\w+([-.]\w+)*");
    }


    // đŸ”´ #300 NhĂ£n `TypeEmail` cĂ³ HAI biáº¿n thá»ƒ trong cĂ¹ng file nguá»“n:
    //   `SendMail.cs:1300/1540/1815` (+2) â€” **khĂ´ng `else`** â‡’ mĂ£ láº¡ ra nhĂ£n NULL;
    //   `SendMail.cs:5315` vĂ  `:5502`     â€” **`else N'KhĂ´ng xĂ¡c Ä‘á»‹nh'`** â‡’ mĂ£ láº¡ ra "KhĂ´ng xĂ¡c Ä‘á»‹nh".
    //   Hai mĂ n tra cĂ¹ng cá»™t mĂ  má»™t bĂªn Ä‘á»ƒ trá»‘ng, má»™t bĂªn ghi "KhĂ´ng xĂ¡c Ä‘á»‹nh". HĂ m nĂ y theo báº£n CĂ“ else vĂ¬
    //   nĂ³ lĂ  báº£n dĂ¹ng cho hĂ ng Ä‘á»£i tá»± Ä‘á»™ng (`Temp_Email_Get`/`_Get_Detail`).
    internal static string EmailTypeLabelAuto(string? v) => v switch
    {
        "1" => "ThĂ´ng bĂ¡o chiáº¿n dá»‹ch", "2" => "Nháº¯c báº£o dÆ°á»¡ng", "3" => "Má»«ng sinh nháº­t",
        "4" => "Háº¹n khĂ¡ch hĂ ng", "5" => "Khuyáº¿n máº¡i", "6" => "ThĂ´ng bĂ¡o sá»­a xong", "7" => "KhĂ¡c",
        _ => "KhĂ´ng xĂ¡c Ä‘á»‹nh",
    };


    // đŸ”´ #300 BA tráº¡ng thĂ¡i, khĂ´ng pháº£i hai â€” theo bĂ¡o cĂ¡o LIVE `Email_ReportCusReceivedEmail` (:4630).
    //   Khá»‘i **KHĂ”NG cĂ³ `else`** â‡’ whitelist: mĂ£ láº¡ / NULL cho ra nhĂ£n NULL (Ă´ trá»‘ng), KHĂ”NG gá»™p vá» "Lá»—i".
    internal static readonly Dictionary<string, string> emailSendStatusNames = new Dictionary<string, string>
    {
        ["0"] = "ChÆ°a gá»­i", ["1"] = "ThĂ nh cĂ´ng", ["2"] = "Tháº¥t báº¡i",
    };

    internal static string? EmailSendStatusLabel(Dictionary<string, string> m, string? v)
        => v is not null && m.TryGetValue(v, out var n) ? n : null;


    // đŸ”´ #300 Báº£ng mĂ£ cá»§a `Email_SendEmailAutoTemp` â€” **KHĂC Háº²N**: sá»‘, cĂ³ mĂ£ Ă‚M, vĂ  cĂ³ `else`.
    //   `Temp_Email_Get_Detail` (:5497) viáº¿t `when 1` / `when -1` / `when 0` **khĂ´ng nhĂ¡y**, rá»“i `else N'Lá»—i'`.
    //   â‡’ blacklist: NULL vĂ  má»i mĂ£ láº¡ hiá»‡n **"Lá»—i"**, khĂ´ng pháº£i Ă´ trá»‘ng. Hai báº£ng email, hai tá»« vá»±ng.
    internal static readonly Dictionary<string, string> emailAutoTempStatusNames = new Dictionary<string, string>
    {
        ["1"] = "ThĂ nh cĂ´ng", ["-1"] = "Tháº¥t báº¡i", ["0"] = "ChÆ°a gá»­i",
    };

    internal static string EmailAutoTempStatusLabel(Dictionary<string, string> m, string? v)
        => v is not null && m.TryGetValue(v, out var n) ? n : "Lá»—i";


    // ===== Máº«u tin nháº¯n SMS (SmsTemplate â€” port 1:1 FrmSMSTemplate, TCMotor) =====
    // đŸ”´ #299 NhĂ£n `IsActive` Cá»¦A RIĂNG MĂ€N NĂ€Y â€” nguá»“n `Master.cs:8078/8254/8370` (ba khá»‘i, giá»‘ng há»‡t nhau).
    //   Tá»« vá»±ng **"KĂ­ch hoáº¡t"**, KHĂC mĂ n khĂ¡ch hĂ ng (`Customer.cs:2213`) vá»‘n dĂ¹ng **"Hoáº¡t Ä‘á»™ng"** cho cĂ¹ng cá»™t.
    //   NhĂ¡nh `else` gá»™p má»i giĂ¡ trá»‹ láº¡ **vĂ  NULL** vá» "KhĂ´ng kĂ­ch hoáº¡t" â‡’ Ä‘Ă¢y lĂ  **blacklist má»™t phĂ­a**,
    //   khĂ´ng pháº£i whitelist tráº£ NULL nhÆ° `Ser_Part_Order.Status` (#287/#298).
    internal static string SmsTemplateActiveLabel(string? v) => v == "1" ? "KĂ­ch hoáº¡t" : "KhĂ´ng kĂ­ch hoáº¡t";


    // ===== Tráº¡ng thĂ¡i phiáº¿u kho: bá»™ Äáº¦Y Äá»¦ theo nguá»“n (TConst.Ser_Inv_StockIn / Ser_Inv_StockOut) =====
    // đŸ”´ Port cÅ© chá»‰ cĂ³ 2/5: Draft â†’ Confirmed. Nguá»“n cĂ³ 5, trong Ä‘Ă³ HAI tráº¡ng thĂ¡i mang nghÄ©a HUá»¶:
    //   1 Pending (má»›i táº¡o) Â· 2 Executing (tiáº¿n hĂ nh) Â· 3 Finished (káº¿t thĂºc = "Ä‘Ă£ duyá»‡t")
    //   4 Adjustment (Ä‘iá»u chá»‰nh â€” nguá»“n ghi rĂµ "coi nhÆ° huá»·") Â· 5 Reject (huá»·)
    // Má»i bĂ¡o cĂ¡o kho cá»§a nguá»“n Ä‘á»u lá»c `status = 3` hoáº·c `not in ('4','5')` â‡’ 4/5 bá»‹ loáº¡i khá»i sá»‘ liá»‡u.
    internal static readonly Dictionary<string, string> stockDocStatusSourceCodes = new Dictionary<string, string>
    {
        ["Draft"] = "1",        // Pending â€” má»›i táº¡o
        ["Executing"] = "2",    // Tiáº¿n hĂ nh
        ["Confirmed"] = "3",    // Finished â€” káº¿t thĂºc (giĂ¡ trá»‹ port cÅ© Ä‘ang dĂ¹ng cho "Ä‘Ă£ duyá»‡t")
        ["Adjustment"] = "4",   // Äiá»u chá»‰nh â€” COI NHÆ¯ HUá»¶
        ["Rejected"] = "5",     // Huá»·
    };


    // Hai tráº¡ng thĂ¡i bá»‹ LOáº I khá»i má»i bĂ¡o cĂ¡o kho (nguá»“n: `not in ('4','5')`).
    internal static readonly string[] stockDocVoidStatuses = { "Adjustment", "Rejected" };


    /// <summary>Kiá»ƒm tráº¡ng thĂ¡i Ä‘Ă­ch khi huá»·/Ä‘iá»u chá»‰nh phiáº¿u kho â€” dĂ¹ng chung cho phiáº¿u nháº­p vĂ  phiáº¿u xuáº¥t.</summary>
    internal static string? ValidateStockDocVoidTarget(string[] voidStatuses, string currentStatus, string? targetStatus)
    {
        var target = (targetStatus ?? "").Trim();
        if (!voidStatuses.Contains(target))
            return $"Tráº¡ng thĂ¡i há»£p lá»‡: {string.Join(", ", voidStatuses)}.";
        // ÄĂ£ á»Ÿ tráº¡ng thĂ¡i huá»· rá»“i thĂ¬ thĂ´i; Ä‘Ă£ duyá»‡t thĂ¬ pháº£i Ä‘iá»u chá»‰nh chá»© khĂ´ng huá»· tháº³ng.
        if (voidStatuses.Contains(currentStatus)) return "Phiáº¿u Ä‘Ă£ á»Ÿ tráº¡ng thĂ¡i huá»·/Ä‘iá»u chá»‰nh.";
        if (currentStatus == "Confirmed" && target == "Rejected")
            return "Phiáº¿u Ä‘Ă£ duyá»‡t â€” dĂ¹ng Adjustment (Ä‘iá»u chá»‰nh) thay vĂ¬ huá»· tháº³ng.";
        return null;
    }


    // ===== #410 ÄÆ N Äáº¶T PHá»¤ TĂ™NG Äáº I LĂ â†’ HTC (`Ser_Part_Order` â€” TCMotor BizCarSv.PartOrder.cs; FrmOrderPartCreate/Modify/Search) =====
    internal static readonly Dictionary<string, string> serPartOrderStatusNames = new Dictionary<string, string> { ["1"] = "Má»›i táº¡o", ["CONF"] = "XĂ¡c nháº­n", ["2"] = "HĂ ng Ä‘ang vá»", ["3"] = "Káº¿t thĂºc" };   // TConst.Ser_OrderPart


    // Kiá»ƒm dĂ²ng chi tiáº¿t â€” CheckStockInDetailEmpty / CheckPartIDEmpty / CheckQuantityEmpty (StockIn.cs:416/252/273, dĂ¹ng láº¡i cho Ä‘Æ¡n Ä‘áº·t)
    // + FrmOrderPartCreate.Validate_PartList ("Sá»‘ lÆ°á»£ng pháº£i >0"). VIN khĂ¡c rá»—ng â‡’ chi tiáº¿t Ä‘Æ°á»£c phĂ©p Rá»–NG (nhĂ¡nh if strVIN cá»§a nguá»“n).
    internal static IResult? SerPartOrderCheckLines(string? vin, List<SerPartOrderLineDto>? lines)
    {
        var ls = lines ?? new();
        if (string.IsNullOrEmpty(vin) && ls.Count == 0)
            return Results.BadRequest(new { error = "ChÆ°a cĂ³ dĂ²ng phá»¥ tĂ¹ng.", code = "Ser_Inv_StockIn_StockInDetailEmpty" });
        foreach (var l in ls)
        {
            if (string.IsNullOrWhiteSpace(l.PartID)) return Results.BadRequest(new { error = "DĂ²ng thiáº¿u mĂ£ phá»¥ tĂ¹ng.", code = "Ser_Inv_StockInDetail_PartIDEmpty" });
            if (l.Quantity is null) return Results.BadRequest(new { error = $"Phá»¥ tĂ¹ng {l.PartID}: pháº£i nháº­p sá»‘ lÆ°á»£ng.", code = "Ser_Inv_StockInDetail_QuantityEmpty" });
            if (l.Quantity <= 0) return Results.BadRequest(new { error = $"Phá»¥ tĂ¹ng {l.PartID}: sá»‘ lÆ°á»£ng pháº£i > 0.", code = "Validate_PartList" });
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


    // ===== Äá» nghá»‹ báº£o hĂ nh dá»‹ch vá»¥ (ServiceWarrantyClaim â€” port 1:1 FrmWarrantyReportDealerSearch/HTCSearch/HTCApproved, TCMotor) =====
    // ===== đŸ”´ #302 NHĂƒN TRáº NG THĂI PHIáº¾U Äá»€ NGHá» Báº¢O HĂ€NH â€” nguá»“n LIVE `WarrantyReport.cs:13503` =====
    //   `SENT` Chá» xem xĂ©t Â· `PEND` ChÆ°a gá»­i Â· `CONF` Chá» duyá»‡t Â· `ACCE` Cháº¥p thuáº­n B.H Â· `REJ` KhĂ´ng duyá»‡t
    //   `REVERT` HTC HoĂ n tráº£.  **KHĂ”NG cĂ³ nhĂ¡nh `else`** â‡’ mĂ£ láº¡ cho ra nhĂ£n NULL (Ă´ trá»‘ng), khĂ´ng gá»™p.
    //   â ï¸ `PEND` nghÄ©a lĂ  **"ChÆ°a gá»­i"**, KHĂ”NG pháº£i "Ä‘ang chá» xá»­ lĂ½" â€” dá»… dá»‹ch ngÆ°á»£c nghÄ©a.
    // ===== đŸ”´ #394 HAI Bá»˜ NHĂƒN cho CĂ™NG SĂU tráº¡ng thĂ¡i báº£o hĂ nh (`FrmWarrantyReportHTCApproved`) =====
    // MĂ n duyá»‡t BCBH cá»§a HTC lĂ  má»™t **há»™p thoáº¡i**: nĂ³ KHĂ”NG gá»i service nĂ o, chá»‰ dá»±ng báº£ng tráº¡ng thĂ¡i
    // rá»“i tráº£ vá» form cha qua `frmWarrantyReportHTCSeach.UpdateRowStatus(...)` â€” nĂªn pháº§n port Ä‘Æ°á»£c
    // cá»§a nĂ³ lĂ  **Báº¢NG MĂƒ + luáº­t nháº­p liá»‡u**, khĂ´ng pháº£i má»™t endpoint ghi.
    //
    // đŸ”´ Háº±ng trong `Constants.cs:294` lĂ  **NHĂƒN TIáº¾NG VIá»†T**, khĂ´ng pháº£i mĂ£. VĂ  cĂ³ **TĂM** háº±ng cho
    //   **SĂU** tráº¡ng thĂ¡i, vĂ¬ hai tráº¡ng thĂ¡i cĂ³ **hai cĂ¡ch gá»i khĂ¡c nhau**:
    //     `VAULE_WARR_REJECT`     = *"KhĂ´ng cháº¥p nháº­n B.H"*   âŸ· `VAULE_WARR_REJECTBiz` = *"KhĂ´ng duyá»‡t"*
    //     `VAULE_WARR_REVERT`     = *"HTC hoĂ n tráº£ Äáº¡i lĂ½"*   âŸ· `VAULE_WARR_REVERTBiz` = *"HTC HoĂ n tráº£"*
    //   â‡’ Báº£n Ä‘á»“ cÅ© cá»§a MiniHTC dĂ¹ng nhĂ£n **Biz** cho cáº£ hai, nĂªn **mĂ n duyá»‡t hiá»ƒn thá»‹ sai chá»¯** so vá»›i
    //     nguá»“n. KhĂ´ng chá»n má»™t bĂªn: giá»¯ **Cáº¢ HAI**, tĂ¡ch theo mĂ n (cĂ¹ng máº«u `â€¦ByScreen` cá»§a #264).
    // â ï¸ Trong chĂ­nh há»™p thoáº¡i nĂ y, pháº§n lá»›n guard nháº­p liá»‡u **Ä‘Ă£ bá»‹ comment** â€” chá»‰ cĂ²n **má»™t** guard sá»‘ng
    //   (báº¯t buá»™c chá»n dĂ²ng trÆ°á»›c khi duyá»‡t, `:904`). Äá»«ng port cĂ¡c dĂ²ng Ä‘Ă£ comment.
    internal static readonly Dictionary<string, Dictionary<string, string>> warrantyClaimStatusNamesByScreen = new Dictionary<string, Dictionary<string, string>>
    {
        // Bá»™ nhĂ£n NGHIá»†P Vá»¤ (máº·c Ä‘á»‹nh) â€” dĂ¹ng á»Ÿ danh sĂ¡ch/bĂ¡o cĂ¡o.
        ["biz"] = new()
        {
            ["Sent"] = "Chá» xem xĂ©t", ["Pending"] = "ChÆ°a gá»­i", ["Confirmed"] = "Chá» duyá»‡t",
            ["Accepted"] = "Cháº¥p thuáº­n B.H", ["Rejected"] = "KhĂ´ng duyá»‡t", ["Reverted"] = "HTC HoĂ n tráº£",
        },
        // Bá»™ nhĂ£n cá»§a MĂ€N DUYá»†T (há»™p thoáº¡i HTC) â€” hai Ă´ cuá»‘i khĂ¡c chá»¯.
        ["approve"] = new()
        {
            ["Sent"] = "Chá» xem xĂ©t", ["Pending"] = "ChÆ°a gá»­i", ["Confirmed"] = "Chá» duyá»‡t",
            ["Accepted"] = "Cháº¥p thuáº­n B.H",
            ["Rejected"] = "KhĂ´ng cháº¥p nháº­n B.H",
            ["Reverted"] = "HTC hoĂ n tráº£ Äáº¡i lĂ½",
        },
    };

    internal static readonly Dictionary<string, string> warrantyClaimStatusNames = warrantyClaimStatusNamesByScreen["biz"];


    // đŸ”´ TRá»¤C TRáº NG THĂI THá»¨ HAI cá»§a Ä‘á» nghá»‹ báº£o hĂ nh: Ä‘á»“ng bá»™ sang API hĂ£ng HMC (TConst.HMCApiStatus).
    // Äá»˜C Láº¬P vá»›i luá»“ng duyá»‡t ná»™i bá»™ (/action) â€” port cÅ© thiáº¿u háº³n trá»¥c nĂ y.
    internal static readonly Dictionary<string, string> hmcApiStatusNames = new Dictionary<string, string>
    {
        ["P"] = "Chá» gá»­i HMC",
        ["A"] = "Gá»­i thĂ nh cĂ´ng",
        ["R"] = "Gá»­i lá»—i",
    };


    /// <summary>
    /// Äá»•i sá»‘ láº§n gá»­i láº¡i thĂ nh chá»¯ cĂ¡i theo nguá»“n (`CUtils.SoSangChuCai`): 1â†’A, 2â†’B, â€¦
    /// DĂ¹ng cho sá»‘ serial claim khi Ä‘áº©y láº¡i sang HMC.
    ///
    /// đŸ”´ #270 VĂ Lá»–I PARITY. Nguá»“n tháº­t (`TERP.Utils/Utils.cs:337` â€” hĂ m nĂ y **CHá»ˆ CĂ“ TRĂN MĂY 150**,
    /// laptop khĂ´ng cĂ³ nĂªn lÆ°á»£t port trÆ°á»›c pháº£i suy Ä‘oĂ¡n):
    /// <code>if (so &lt; 1 || so &gt; 26) return ""; return ((char)(so + 96)).ToString();</code>
    /// â‡’ **quĂ¡ 26 thĂ¬ tráº£ CHUá»–I Rá»–NG**, KHĂ”NG cuá»™n vĂ²ng vá» "A". Báº£n port cÅ© dĂ¹ng `% 26` nĂªn láº§n gá»­i thá»© 27
    /// láº¡i ra "A", **trĂ¹ng sá»‘ serial vá»›i láº§n thá»© 2** â€” hai claim khĂ¡c nhau cĂ¹ng má»™t `clmNoSrl` á»Ÿ phĂ­a HMC.
    /// (Nguá»“n tráº£ chá»¯ THÆ¯á»œNG, chá»— gá»i má»›i `.ToUpper()`; port tráº£ sáºµn chá»¯ hoa â€” cĂ¹ng káº¿t quáº£.)
    /// </summary>
    internal static string ResendSuffixLetter(int resendCount)
    {
        if (resendCount < 1 || resendCount > 26) return "";
        return ((char)('A' + resendCount - 1)).ToString();
    }


    // Chuyá»ƒn tráº¡ng thĂ¡i theo mĂ¡y tráº¡ng thĂ¡i duyá»‡t báº£o hĂ nh (submit/review/approve/reject/revert).
    // ===== đŸ”´ DĂ’NG PHá»¤ TĂ™NG cá»§a Ä‘á» nghá»‹ báº£o hĂ nh (Ser_ROWarrantyReportPartItems â€” 1-n, port cÅ© THIáº¾U Háº²N) =====
    // Nguá»“n: BizCarSv.WarrantyReport.cs:960-1290 (báº£n mĂ¡y 150 canonical). Port cÅ© chá»‰ cĂ³ 1 cá»™t PartCode vĂ´ hÆ°á»›ng.
    internal static readonly Dictionary<string, string> rowPartTypeNames = new Dictionary<string, string>
    {
        ["PTC"] = "Phá»¥ tĂ¹ng chĂ­nh",
        ["PTTT"] = "Phá»¥ tĂ¹ng thay tháº¿",
        ["VTP"] = "Váº­t tÆ° phá»¥",
    };


    // ===== NVBH Ä‘áº¡i lĂ½ + duyá»‡t BÄH (DealerSalesMan â€” port 1:1 FrmMngSalesManApproved/FrmMngSalesManHTC, 2010.HTC/SalesDealer) =====
    internal static readonly string[] smWorkStatuses = new[] { "THUVIEC", "CHINHTHUC", "NGHIVIEC", "CTVIEN" };


    // đŸ”´ #371 Tráº¡ng thĂ¡i lá»‡nh xuáº¥t kho LÆ¯U ÄĂNG MĂƒ NGUá»’N (TblSerInvStockOutOrder.Status*Value â€” HTCServiceClient DbDefine.cs:1297-1312).
    // Port cÅ© lÆ°u tĂªn tá»± Ä‘áº·t (Created/Submitted/â€¦) qua báº£ng Ă¡nh xáº¡ â€” nay lÆ°u mĂ£; route váº«n NHáº¬N tĂªn cÅ© Ä‘á»ƒ khĂ´ng vá»¡ client.
    // ===== đŸ”´ #263 TRáº NG THĂI THá»¨ 8 + NHĂƒN ÄĂNG NGUá»’N â€” `TblSerInvStockOutOrder` =====
    // Bá»™ mĂ£ + nhĂ£n náº±m NGAY TRONG lá»›p háº±ng `Tbl` (DbDefine.cs:1323-1338, md5 `d373e758` â€” KHá»P 2 mĂ¡y),
    // dáº¡ng cáº·p `Status<X>Value` / `Status<X>Text` â€” phĂ¡t hiá»‡n qua sweep `sweep_tblconst_tail.js` (#261).
    // đŸ”´ HAI SAI SĂ“T cá»§a port cÅ©:
    //  1. **Thiáº¿u háº³n mĂ£ "8" = `StatusAdjustedValue` / "ÄĂ£ Ä‘iá»u chá»‰nh"** â‡’ phiáº¿u Ä‘Ă£ Ä‘iá»u chá»‰nh khĂ´ng biá»ƒu diá»…n Ä‘Æ°á»£c.
    //  2. NhĂ£n mĂ£ "3": port cÅ© ghi "Tá»« chá»‘i", nguá»“n ghi **"ÄĂ£ há»§y"** (`StatusRejectedText`).
    // â ï¸ Entity lÆ°u **chuá»—i dĂ i** ("Created"â€¦) chá»© khĂ´ng pháº£i mĂ£ sá»‘ â€” giá»¯ nguyĂªn vĂ¬ Ä‘Ă£ cĂ³ báº£ng Ă¡nh xáº¡ nĂ y
    //    vĂ  dá»¯ liá»‡u cÅ© Ä‘á»c Ä‘Æ°á»£c; nhĂ£n/mĂ£ nguá»“n tráº£ qua `/api/stockoutorders/statuses`.
    internal static readonly Dictionary<string, string> stockOutOrderStatusNames = new Dictionary<string, string>
    {
        ["1"] = "Má»›i táº¡o", ["2"] = "ÄĂ£ gá»­i", ["3"] = "ÄĂ£ há»§y", ["4"] = "Äang chá»",
        ["5"] = "Cháº¥p nháº­n", ["6"] = "ÄĂ£ táº¡o phiáº¿u xuáº¥t", ["7"] = "Káº¿t thĂºc", ["8"] = "ÄĂ£ Ä‘iá»u chá»‰nh",
    };

    internal static readonly Dictionary<string, string> stockOutOrderLegacyNames = new Dictionary<string, string>
    {
        ["Created"] = "1", ["Submitted"] = "2", ["Rejected"] = "3", ["Waiting"] = "4",
        ["Accepted"] = "5", ["CreateStockOut"] = "6", ["Finished"] = "7", ["Adjusted"] = "8",
    };

    internal static string SooCode(string? v) => (v ?? "").Trim() switch   // tĂªn cÅ© â†’ mĂ£ (static: GET khai bĂ¡o trÆ°á»›c dĂ¹ng Ä‘Æ°á»£c)
    {
        "Created" => "1", "Submitted" => "2", "Rejected" => "3", "Waiting" => "4",
        "Accepted" => "5", "CreateStockOut" => "6", "Finished" => "7", "Adjusted" => "8", var x => x
    };


    // NhĂ£n tiáº¿ng Viá»‡t NGUYĂN VÄ‚N cá»§a nguá»“n (Status<X>Text) â€” tráº£ kĂ¨m Ä‘á»ƒ client hiá»ƒn thá»‹ Ä‘Ăºng chá»¯.
    internal static readonly Dictionary<string, string> stockOutOrderStatusTexts = new Dictionary<string, string>
    {
        ["1"] = "Má»›i táº¡o", ["2"] = "ÄĂ£ gá»­i", ["3"] = "ÄĂ£ há»§y", ["4"] = "Äang chá»",
        ["5"] = "Cháº¥p nháº­n", ["6"] = "ÄĂ£ táº¡o phiáº¿u xuáº¥t", ["7"] = "Káº¿t thĂºc", ["8"] = "ÄĂ£ Ä‘iá»u chá»‰nh",
    };


    // Báº£ng chuyá»ƒn tiáº¿p (theo mĂ£). 5/6/7 lĂ  cĂ¡c má»‘c biz nguá»“n CHáº¶N sá»­a tiáº¿p
    // (CheckStockOutOrderAccepted / â€¦CreateStockOut / â€¦Finished trong BizCarSv.Inventory.StockOut).
    // đŸ”´ #263 LÆ¯U Ă: "Adjusted" (mĂ£ 8) CĂ“ trong báº£ng mĂ£ nhÆ°ng KHĂ”NG cĂ³ nhĂ¡nh chuyá»ƒn tá»›i.
    //    LĂ½ do: quĂ©t toĂ n `TERP.BizCarSv` + `Views/` chá»‰ tháº¥y mĂ£ 8 á»Ÿ chá»— **hiá»ƒn thá»‹** nhĂ£n
    //    (`FrmStockOutOrderSearch.cs:322` map mĂ£â†’StatusText), **KHĂ”NG tĂ¬m tháº¥y nÆ¡i GHI** tráº¡ng thĂ¡i nĂ y.
    //    â‡’ giá»¯ mĂ£ Ä‘á»ƒ Äá»ŒC Ä‘Æ°á»£c dá»¯ liá»‡u sáºµn cĂ³, nhÆ°ng KHĂ”NG bá»‹a Ä‘Æ°á»ng chuyá»ƒn (luáº­t: khĂ´ng tháº¥y nÆ¡i ghi thĂ¬ khĂ´ng Ä‘oĂ¡n).
    //    Náº¿u sau nĂ y tĂ¬m ra hĂ m Ä‘áº·t mĂ£ 8, thĂªm nhĂ¡nh vĂ o báº£ng dÆ°á»›i.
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


    // ===== Master phá»¥ tĂ¹ng TST (TstPart â€” port 1:1 FrmTST_Mst_Part, TCMotor DMSCarSv) =====
    // ===== đŸ”´ #248 KĂ Tá»° Äáº¶C BIá»†T â€” regex DĂ™NG CHUNG cá»§a nguá»“n =====
    // Nguá»“n Ä‘áº·t á»Ÿ **Lá»P CHA** `Views/FrmMdiBase.cs:46-47`:
    //     `static string pattern = "[^a-zA-Z0-9._-]"; public Regex regex = new Regex(pattern);`
    // â‡’ "kĂ½ tá»± Ä‘áº·c biá»‡t" = **má»i kĂ½ tá»± KHĂ”NG thuá»™c** [a-z A-Z 0-9 . _ -].
    //   â ï¸ NghÄ©a lĂ  **khoáº£ng tráº¯ng** vĂ  **chá»¯ tiáº¿ng Viá»‡t cĂ³ dáº¥u** cÅ©ng bá»‹ coi lĂ  kĂ½ tá»± Ä‘áº·c biá»‡t.
    //   â ï¸ VĂ¬ regex náº±m á»Ÿ lá»›p cha nĂªn **má»i mĂ n káº¿ thá»«a `FrmMdiBase` Ä‘á»u dĂ¹ng chung** â€” khi port mĂ n khĂ¡c
    //      tháº¥y `this.regex.IsMatch(...)` thĂ¬ Ä‘Ă¢y chĂ­nh lĂ  quy táº¯c Ä‘Ă³.
    // ===== đŸ”´ #259 CHUáº¨N HOĂ CHUá»–I â€” `Util.StandardizedString` =====
    // Nguá»“n `TERP.HTCServiceClient/Common/Util.cs:553` (báº£n DMSCarSv) / `TERP.HTCClient/Common/Util.cs:597`:
    //     `str = Object.ToString().Trim();`
    //     `while (str.Contains("  ")) str = str.Replace("  ", " ");`
    // â‡’ `Trim()` + **gá»™p má»i khoáº£ng tráº¯ng liĂªn tiáº¿p thĂ nh Má»˜T**.
    // â ï¸ Nguá»“n chá»‰ gá»™p **dáº¥u cĂ¡ch Ä‘Ă´i**, KHĂ”NG Ä‘á»¥ng tá»›i tab/xuá»‘ng dĂ²ng â€” giá»¯ Ä‘Ăºng, khĂ´ng "chuáº©n hoĂ¡" thĂªm.
    // â ï¸ Nguá»“n chá»‰ chuáº©n hoĂ¡ á»Ÿ nhĂ¡nh **Há»¢P Lá»†** cá»§a Ă´ (sau khi qua guard Ä‘á»™ dĂ i), khĂ´ng chuáº©n hoĂ¡ trÆ°á»›c khi kiá»ƒm
    //    â‡’ chuá»—i 1001 kĂ½ tá»± cĂ³ nhiá»u dáº¥u cĂ¡ch váº«n **bá»‹ cháº·n**, khĂ´ng Ä‘Æ°á»£c rĂºt gá»n rá»“i cho qua.
    internal static string StandardizeText(string? s)
    {
        if (string.IsNullOrEmpty(s)) return s ?? "";
        var str = s.Trim();
        while (str.Contains("  ")) str = str.Replace("  ", " ");
        return str;
    }


    // ===== đŸ”´ #258 BIá»‚N Sá» XE â€” HAI máº«u há»£p lá»‡ cá»§a nguá»“n =====
    // `Views/ExcelUtil/FrmImportCustomer.cs:143-149` (md5 `fb5df1f7` â€” KHá»P 2 mĂ¡y):
    //     `re1 = ^[1-9]{1}[0-9]{0,1}[A-Z]{1,2}[-]{1}[0-9]{4,5}$`   (biá»ƒn thÆ°á»ng, vd 29A-12345)
    //     `re2 = ^[A-Z]{2}[-]{1}[0-9]{4,5}$`                        (biá»ƒn 2 chá»¯, vd NG-1234)
    //     `if (!re1.IsMatch(x) && !re2.IsMatch(x)) ShowMessageBox("Biá»ƒn sá»‘ khĂ´ng há»£p lá»‡")`
    // â‡’ há»£p lá»‡ khi khá»›p **Má»˜T TRONG HAI**; cáº£ hai Ä‘á»u **cĂ³ anchor** `^â€¦$` (khĂ¡c regex email á»Ÿ #251).
    // â ï¸ Máº«u chá»‰ cháº¥p nháº­n **CHá»® HOA** vĂ  báº¯t buá»™c dáº¥u gáº¡ch ngang.
    internal static bool IsValidPlateNo(string? s)
    {
        if (string.IsNullOrWhiteSpace(s)) return false;
        var x = s.Trim();
        return System.Text.RegularExpressions.Regex.IsMatch(x, "^[1-9]{1}[0-9]{0,1}[A-Z]{1,2}[-]{1}[0-9]{4,5}$")
            || System.Text.RegularExpressions.Regex.IsMatch(x, "^[A-Z]{2}[-]{1}[0-9]{4,5}$");
    }


    // ===== đŸ”´ #255 QUY Táº®C "KĂ Tá»° Äáº¶C BIá»†T" THá»¨ HAI â€” `StringUtils.ValidateSpecialCharacter` =====
    // Nguá»“n `CommonUtils/CommonUtils.cs:496-503` (md5 `5de6e9b7` â€” KHá»P 2 mĂ¡y):
    //     `const string specialChars = @"()";`
    //     `if (str.Contains(Environment.NewLine) || str.Contains("\n")) return true;`
    //     `return str.Count(ch => specialChars.Contains(ch)) >= 1;`
    // â‡’ CHá»ˆ cáº¥m **dáº¥u ngoáº·c trĂ²n** vĂ  **xuá»‘ng dĂ²ng**. Chá»¯ tiáº¿ng Viá»‡t, khoáº£ng tráº¯ng, má»i kĂ½ tá»± khĂ¡c Ä‘á»u
    //   **CHO PHĂ‰P** â€” há»£p lĂ½ vĂ¬ nĂ³ dĂ¹ng cho TĂN vĂ  Äá»A CHá»ˆ, khĂ´ng pháº£i cho MĂƒ.
    // đŸ”´ KHĂC Háº²N `HasSpecialChar` (regex lá»›p cha `[^a-zA-Z0-9._-]`) dĂ¹ tĂªn gá»i na nĂ¡. Hai quy táº¯c song song;
    //   dĂ¹ng nháº§m â‡’ hoáº·c cháº·n sáº¡ch tĂªn tiáº¿ng Viá»‡t, hoáº·c Ä‘á»ƒ lá»t dáº¥u ngoáº·c.
    internal static bool HasParenOrNewline(string? s) =>
        !string.IsNullOrEmpty(s) && (s.Contains('\n') || s.Contains('\r') || s.Contains('(') || s.Contains(')'));


    // đŸ”´ #249: pháº£i lĂ  LOCAL FUNCTION, khĂ´ng pháº£i biáº¿n cá»¥c bá»™ â€” nhiá»u endpoint dĂ¹ng nĂ³ náº±m **TRÆ¯á»C** chá»— nĂ y
    //    trong Program.cs (vd `/api/deliverylocations` á»Ÿ Ä‘áº§u file). Local function gá»i trÆ°á»›c khi khai Ä‘á»u Ä‘Æ°á»£c;
    //    biáº¿n cá»¥c bá»™ thĂ¬ khĂ´ng (vĂ  `static readonly` field thĂ¬ CS0106 â€” xem #248).
    internal static bool HasSpecialChar(string? s) =>
        !string.IsNullOrEmpty(s) && System.Text.RegularExpressions.Regex.IsMatch(s, "[^a-zA-Z0-9._-]");


    // ===== Huá»· / phá»¥c há»“i xe hĂ ng loáº¡t (CarActiveStatus â€” port 1:1 FrmCapNhatTTHuyXe, 2010.HTC Views/Sales) ===== #4631
    // TWIN Ä‘Ă£ trace: SalesService.Car_Car_UpdSpecial_HuyXe / _PhucHoi
    //   â†’ biz Car_Car_UpdSpecial_HuyXeX (Biz.HTC.WH.cs:60697) / Car_Car_UpdSpecial_PhucHoiX (:60485) â€” re-verify khá»›p.
    // Form nháº­p Excel Ä‘Ăºng Má»˜T cá»™t mĂ£ xe (header dĂ²ng 2), rá»“i báº¥m "Há»§y xe" hoáº·c "Active xe" cho cáº£ lĂ´.

    /// <summary>Chuáº©n hoĂ¡ + kiá»ƒm danh sĂ¡ch mĂ£ xe cá»§a lĂ´: báº¯t buá»™c nháº­p, khĂ´ng trĂ¹ng (Ä‘Ăºng thá»© tá»± kiá»ƒm cá»§a form).</summary>
    internal static (List<string>? CarIds, string? Error) NormalizeCarIdBatch(List<string>? rawCarIds)
    {
        var lines = rawCarIds ?? new List<string>();
        if (lines.Count == 0) return (null, "LÆ°á»›i dá»¯ liá»‡u xe trá»‘ng!");
        var carIds = new List<string>();
        foreach (var raw in lines)
        {
            var carId = (raw ?? "").Trim();
            if (carId.Length == 0) return (null, "MĂ£ xe báº¯t buá»™c nháº­p!");
            if (carIds.Contains(carId, StringComparer.OrdinalIgnoreCase))
                return (null, $"Xe '{carId}' bá»‹ láº·p!");
            carIds.Add(carId);
        }
        return (carIds, null);
    }


    // ===== #190 Xe cháº¡y thá»­: `Car_TestCar_Finished` + `Car_TestCarDtl_Cancel`/`_Reject` + GUARD Háº¬U-GHI =====
    // Nguá»“n: `TERP.BizHTC/BizHTC.Car.cs` (csproj) â€” `_SaveX`(5710) Â· `_ApproveX`(6384) Â· `_FinishedX`(6762)
    //   Â· `Dtl_CancelX`(7215) Â· `Dtl_RejectX`(7677); helper `mycheck_Car_TestCar_CarId`(4947).
    // BÆ¯á»C 3B: md5 Cáº¢ FILE `961695a5` KHá»P 2 mĂ¡y. ÄĂ£ liá»‡t kĂª ranh giá»›i hĂ m trÆ°á»›c khi Ä‘á»c.
    // đŸ”´ TWIN: cá»¥m `Car_TestCar_*` **CHá»ˆ cĂ³ á»Ÿ WS 64-bit**; WS 32-bit **khĂ´ng cĂ³ hĂ m nĂ o**.
    //
    // đŸ”´ CĂ¡ch tĂ¬m ra: biáº¿n luáº­t `C0-ducentesimusseptuagesimus` (#189, guard háº­u-ghi) thĂ nh phĂ©p quĂ©t â€”
    //    `grep "Port check\|PostCheck"` toĂ n biz. Khá»‘i *"Port check: 1 CarId chá»‰ thuá»™c 1 Ä‘á» nghá»‹ Ä‘Äƒng kĂ½
    //    lĂ¡i thá»­ tráº¡ng thĂ¡i chi tiáº¿t P/A"* xuáº¥t hiá»‡n á»Ÿ **Cáº¢ NÄ‚M** hĂ m cá»§a cá»¥m nĂ y.
    //
    // đŸ”´ GUARD Háº¬U-GHI (`mycheck_Car_TestCar_CarId`, 4947): sau khi lÆ°u, nguá»“n gom cĂ¡c `CarId` cá»§a phiáº¿u
    //    rá»“i Ä‘áº¿m trĂªn **toĂ n báº£ng** `Car_TestCarDtl` nhá»¯ng dĂ²ng `TestCarStatusDtl in ('P','A')`;
    //    `CountCarId > 1` â‡’ nĂ©m `mycheck_Car_TestCar_CarId_InvalidCarId`.
    //    â‡’ Má»™t xe chá»‰ Ä‘Æ°á»£c náº±m trong ÄĂNG Má»˜T Ä‘á» nghá»‹ cĂ²n sá»‘ng. Port cÅ© **chá»‰ ghi luáº­t nĂ y trong ghi chĂº
    //    `/statuses`** mĂ  KHĂ”NG endpoint nĂ o thá»±c thi.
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
            : Results.BadRequest(new { error = $"Xe {dup} Ä‘ang náº±m trong nhiá»u hÆ¡n má»™t Ä‘á» nghá»‹ cháº¡y thá»­ cĂ²n hiá»‡u lá»±c (P/A).", carId = dup });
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


    // ===== Loáº¡i báº£o hĂ nh RO (ROWarrantyType â€” port 1:1 FrmMstWarrantyTypeMng, TCMotor DMSCarSv/Admin) =====

    /// <summary>
    /// Bá»‘n mĂ£ loáº¡i áº£nh bá»‹ LOáº I khá»i chuá»—i hiá»ƒn thá»‹ trĂªn lÆ°á»›i nguá»“n (FrmMstWarrantyTypeMng).
    /// ChĂºng váº«n tá»“n táº¡i trong báº£ng chi tiáº¿t â€” chá»‰ khĂ´ng hiá»‡n lĂªn cá»™t tĂ³m táº¯t.
    /// </summary>
    internal static readonly string[] warrantyPhotoTypesHiddenOnGrid = { "KHAC", "PXK", "MPTC", "MPTM" };


    /// <summary>
    /// Dá»±ng chuá»—i tĂ³m táº¯t "loáº¡i áº£nh báº¯t buá»™c" Ä‘Ăºng nhÆ° lÆ°á»›i nguá»“n:
    /// ná»‘i mĂ£ báº±ng ", ", bá» 4 mĂ£ áº©n, vĂ  Bá» QUA háº³n cáº·p loáº¡i "TC" + chi tiáº¿t "R" (báº£o hĂ nh thiá»‡n chĂ­)
    /// â€” nguá»“n `continue` trÆ°á»›c khi tĂ­nh nĂªn Ă´ nĂ y Ä‘á»ƒ trá»‘ng.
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


    // ===== PhĂ¢n cĂ´ng cĂ´ng Ä‘oáº¡n sá»­a chá»¯a theo RO (SerAssignmentWork header-detail â€” port 1:1 FrmSer_AssignmentWork, TCMotor DMSCarSv/Services) =====
    // ===== #405 Ser_AssignmentWork báº£ng Rá»˜NG (1:1 nguá»“n) â€” bá»™ truy cáº­p cá»™t theo mĂ£ cĂ´ng Ä‘oáº¡n =====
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

    // Ghi káº¿ hoáº¡ch: nguá»“n CHá»ˆ ghi khi tham sá»‘ KHĂC Rá»–NG (`if (!StringUtils.IsEmpty(x)) row[x] = x`) â‡’ rá»—ng giá»¯ giĂ¡ trá»‹ cÅ©.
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
    //   cĂ³ phĂ¢n cĂ´ng KHĂC (báº£n Update loáº¡i `t.ROID != @strROID`; báº£n Create khĂ´ng loáº¡i) mĂ  á»Ÿ Báº¤T Ká»² cĂ´ng Ä‘oáº¡n nĂ o cĂ¹ng khoang
    //   vĂ  khung káº¿ hoáº¡ch cÅ© CHá»¨A Háº²N má»‘c báº¯t Ä‘áº§u Má»I hoáº·c má»‘c káº¿t thĂºc Má»I (so sĂ¡nh NGHIĂM `<`/`>`) â‡’ lá»—i.
    //   đŸ”´ Ghi nháº­n nguá»“n: KHĂ”NG báº¯t trÆ°á»ng há»£p khung Má»I bao trá»n khung cÅ©, vĂ  trĂ¹ng Ä‘Ăºng má»‘c khĂ´ng tĂ­nh â€” port nguyĂªn.
    //   Khoang/má»‘c rá»—ng: nguá»“n khĂ´ng bao giá» lÆ°u khoang rá»—ng (chá»‰ gĂ¡n khi khĂ¡c rá»—ng) vĂ  so sĂ¡nh vá»›i '' luĂ´n sai â‡’ bá» qua.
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


    // KĂ½ tá»± bá»‹ cáº¥m trong mĂ£ cĂ´ng viá»‡c vĂ  mĂ£ model (nguá»“n kiá»ƒm báº±ng 4 láº§n Contains).
    internal static readonly string[] warrantyWorkForbiddenChars = { "@", "#", "$", "%" };


    /// <summary>
    /// Kiá»ƒm má»™t dĂ²ng háº¡ng má»¥c cĂ´ng báº£o hĂ nh â€” giá»¯ NGUYĂN VÄ‚N vĂ  ÄĂNG THá»¨ Tá»° 11 luáº­t cá»§a
    /// FrmMstWarrantyWorkMng. ChĂº Ă½ ngÆ°á»¡ng Báº¤T Äá»I Xá»¨NG: giá» Ä‘á»‹nh má»©c vĂ  giĂ¡ Ä‘á»‹nh má»©c pháº£i &gt; 0,
    /// cĂ²n giĂ¡ bĂ¡n vĂ  thuáº¿ chá»‰ cáº§n &gt;= 0.
    /// </summary>
    internal static string? ValidateWarrantyWorkLine(
        string? workCode, string? workName, string? modelCode,
        decimal rateHour, decimal ratePrice, decimal price, decimal vat, string? flagActive)
    {
        var code = (workCode ?? "").Trim();
        if (code.Length == 0) return "MĂ£ cĂ´ng viá»‡c khĂ´ng Ä‘Æ°á»£c bá» trá»‘ng!";
        if (warrantyWorkForbiddenChars.Any(code.Contains))
            return "MĂ£ cĂ´ng viá»‡c khĂ´ng Ä‘Æ°á»£c chá»©a kĂ½ tá»± '@'/'#'/'$'/'%'!";

        if (string.IsNullOrWhiteSpace(workName)) return "TĂªn cĂ´ng viá»‡c khĂ´ng Ä‘Æ°á»£c bá» trá»‘ng!";

        // MĂ£ model Ä‘Æ°á»£c phĂ©p Bá» TRá»NG; chá»‰ khi cĂ³ nháº­p má»›i kiá»ƒm kĂ½ tá»± cáº¥m.
        var model = (modelCode ?? "").Trim();
        if (model.Length > 0 && warrantyWorkForbiddenChars.Any(model.Contains))
            return "MĂ£ model khĂ´ng Ä‘Æ°á»£c chá»©a kĂ½ tá»± '@'/'#'/'$'/'%'!";

        if (rateHour <= 0) return "GiĂ¡ trá»‹ cá»§a Giá» Ä‘á»‹nh má»©c pháº£i lá»›n hÆ¡n 0!";
        if (ratePrice <= 0) return "GiĂ¡ trá»‹ cá»§a GiĂ¡ Ä‘á»‹nh má»©c pháº£i lá»›n hÆ¡n 0!";
        if (price < 0) return "GiĂ¡ trá»‹ cá»§a GiĂ¡ bĂ¡n pháº£i lá»›n hÆ¡n hoáº·c báº±ng 0!";
        if (vat < 0) return "GiĂ¡ trá»‹ cá»§a Thuáº¿ pháº£i lá»›n hÆ¡n hoáº·c báº±ng 0!";

        var flag = (flagActive ?? "").Trim();
        if (flag.Length > 0 && flag != "0" && flag != "1") return "Tráº¡ng thĂ¡i chá»‰ cĂ³ thá»ƒ lĂ  0 hoáº·c 1!";
        return null;
    }


    // #752 Báº£ng mĂ£ tráº¡ng thĂ¡i cá»§a `DMSWROGet` â€” sĂ¡u nhĂ³m, cĂ³ `else` nĂªn mĂ£ láº¡ KHĂ”NG bá»‹ nuá»‘t dĂ²ng.
    // #1213 SUA BUG THAT: ham nay duoc goi voi RepairOrder.Status (chuoi tieng Anh Mini luu, xem `_roFlow`/
    // `roStatusSourceCodes`), khong phai ma nguon tho â€” cac case cu ("CRE"/"PRT"/... ) khong bao gio khop,
    // moi RO deu roi vao "Khong xac dinh".
    internal static string DmsWroStatusLabel(string? st) => (st ?? "") switch
    {
        "Created" or "PrintedQuote" or "HasRO" => "Chá» sá»­a",
        "InGarage" => "Äang sá»­a",
        "Repaired" or "Paid" => "Sá»­a xong",
        "Finished" => "ÄĂ£ giao xe",
        "Rejected" => "Lá»‡nh há»§y",
        "Wait4Part" or "HasPart" or "NotResponding" => "Há»§y, Háº¹n láº¡i",
        _ => "KhĂ´ng xĂ¡c Ä‘á»‹nh",
    };


    // đŸ”´ #335 Tráº¡ng thĂ¡i lá»‹ch háº¹n theo ÄĂNG mĂ£ LÆ¯U cá»§a nguá»“n (`Ser_App.AppStatus` = "1".."5").
    //   Port cÅ© map theo háº±ng `TConst.Ser_App` (CREA/CONF/ACCE/REJ) â€” háº±ng Ä‘Ă³ KHĂ”NG Ä‘Æ°á»£c dĂ¹ng Ä‘á»ƒ ghi (grep toĂ n
    //   TERP.BizCarSv: má»i chá»— gĂ¡n AppStatus Ä‘á»u lĂ  chuá»—i sá»‘; FrmAppList lá»c `IN (1,2,3,4,5)`).
    // ===== đŸ”´ #285 ÄĂNH CHĂNH MĂƒ TRáº NG THĂI Lá»CH Háº¸N: lĂ  Sá» "1".."4", KHĂ”NG pháº£i CREA/CONF/ACCE/REJ =====
    // LÆ°á»£t trÆ°á»›c láº¥y mĂ£ tá»« lá»›p háº±ng `TConst.Ser_App` (`Create="CREA"` Â· `Confirm="CONF"` Â· `Accept="ACCE"` Â·
    //   `Reject="REJ"`). Kiá»ƒm láº¡i báº±ng BA nguá»“n báº±ng chá»©ng thĂ¬ lá»›p háº±ng Ä‘Ă³ **SAI/CHáº¾T**:
    //   1. **GHI**: `dt_Ser_App.Rows[0]["AppStatus"] = "1";` â€” ghi tháº³ng CHá»® Sá»
    //      (`BizCarSv.TVO.cs:1697` vĂ  `:2410`).
    //   2. **Äá»ŒC/Lá»ŒC**: `"AppStatus", "=", "1"` trong tham sá»‘ truy váº¥n (`BizCarSv.Tab.cs:5131`, `TVO.cs:2509`).
    //   3. **HIá»‚N THá»**: `case ro.AppStatus when '1' then N'Má»›i táº¡o' when '2' then N'XĂ¡c nháº­n'`
    //      `when '3' then N'Tiáº¿p nháº­n' when '4' then N'Há»§y' end as StatusName`
    //      (`BizCarSv.Appointment.cs:1497-1502`, hĂ m `Ser_App_GetStatusList` â€” láº·p láº¡i á»Ÿ 4 chá»—).
    //   4. Grep TOĂ€N CĂ‚Y (Ä‘Ă£ loáº¡i file cháº¿t): `TConst.Ser_App.Create/Confirm/Accept/Reject` **KHĂ”NG Ä‘Æ°á»£c dĂ¹ng
    //      á»Ÿ Báº¤T Ká»² ÄĂ‚U** â‡’ lá»›p háº±ng CHáº¾T, chá»‰ cĂ²n lĂ  tĂ i liá»‡u sai.
    // â‡’ Giá»¯ tĂªn tráº¡ng thĂ¡i ná»™i bá»™ cá»§a port, nhÆ°ng **mĂ£ nguá»“n Ă¡nh xáº¡ vá» CHá»® Sá»**, vĂ  bá»• sung **NHĂƒN hiá»ƒn thá»‹**.
    internal static readonly Dictionary<string, string> appointmentStatusSourceCodes = new Dictionary<string, string>
    {
        ["1"] = "Má»›i táº¡o",
        ["2"] = "XĂ¡c nháº­n",
        ["3"] = "Tiáº¿p nháº­n",
        ["4"] = "Há»§y",
        ["5"] = "ÄĂ£ liĂªn há»‡ vĂ  chÆ°a xĂ¡c nháº­n",   // â† port cÅ© THIáº¾U (FrmAppList chkDaLH / FrmQuotationApp btnDaLHChuaXN)
    };


    // đŸ”´ #335 Biz `Ser_App_UpdateStatus` (BizCarSv.Appointment.cs:1812) KHĂ”NG kiá»ƒm chuyá»ƒn tiáº¿p â€” luáº­t tháº­t náº±m á»Ÿ UI:
    //   FrmQuotationApp.cs:1066-1115 báº­t/táº¯t nĂºt theo AppStatus (Confirmâ†’"2", Cancelâ†’"4", DaLHChuaXNâ†’"5"),
    //   "3" chá»‰ Ä‘áº·t khi Táº O RO tá»« bĂ¡o giĂ¡ (FrmQuotation.cs:2647/2696) vĂ  nĂºt CreateRO chá»‰ báº­t á»Ÿ "2"/"3".
    //   â‡’ Báº£ng dÆ°á»›i = Ä‘Ăºng táº­p nĂºt Ä‘Æ°á»£c Báº¬T á»Ÿ tá»«ng tráº¡ng thĂ¡i. LÆ°u Ă½: "4" Há»§y KHĂ”NG pháº£i tráº¡ng thĂ¡i cuá»‘i
    //   (nguá»“n váº«n báº­t XĂ¡c nháº­n + ÄĂ£ liĂªn há»‡) â€” port cÅ© coi Há»§y lĂ  cuá»‘i lĂ  sai.
    // NhĂ£n hiá»ƒn thá»‹ nguyĂªn vÄƒn nguá»“n. Nguá»“n **KHĂ”NG cĂ³ nhĂ¡nh ELSE** â‡’ mĂ£ láº¡ cho ra NULL, khĂ´ng pháº£i chuá»—i rá»—ng.
    // ===== đŸ”´ #289 Bá»” SUNG mĂ£ tráº¡ng thĂ¡i lá»‹ch háº¹n thá»© NÄ‚M + báº£ng nhĂ£n theo MĂ€N + tá»« vá»±ng Äá»I TĂC =====
    // đŸ†• TĂ¬m ra báº±ng sweep `_audit/sweep_label_divergence.js` (gom má»i khá»‘i `CASE â€¦ then N'â€¦'` rá»“i nhĂ³m theo
    //   Cá»˜T Ä‘Æ°á»£c switch): trĂªn `TERP.BizCarSv` cĂ³ **118 khá»‘i nhĂ£n / 12 cá»™t**, trong Ä‘Ă³ **4 cá»™t PHĂ‚N Ká»²**.
    //   Cá»™t `AppStatus` cĂ³ **BA** bá»™ nhĂ£n khĂ¡c nhau â€” #285 má»›i port má»™t bá»™.
    //
    // âœ… TRACE TWIN: **Cáº¢ HAI** hĂ m Ä‘á»u LIVE, lĂ  hai `[WebMethod]` riĂªng:
    //   â€¢ `Ser_App_GetStatusList` (`Appointment.cs:1418`)            â†’ 4 mĂ£ (1..4)
    //   â€¢ `Ser_App_GetStatusList01_New20201230` (`ZTemp.cs:26252`)   â†’ **5 mĂ£**, thĂªm
    //     `when '5' then N'ÄĂ£ liĂªn há»‡ & ChÆ°a xĂ¡c nháº­n'`
    //   â‡’ mĂ£ `'5'` lĂ  **cĂ³ tháº­t**, chá»‰ mĂ n cÅ© khĂ´ng hiá»‡n. Báº£ng 4 mĂ£ cá»§a #285 lĂ  **THIáº¾U**.
    //
    // đŸ”´ Bá»™ thá»© BA lĂ  **Tá»ª Vá»°NG Äá»I TĂC**, khĂ´ng pháº£i nhĂ£n cho ngÆ°á»i dĂ¹ng:
    //   `BizCarSv.PushToHyundaiMe.cs:315` â†’ `when '2' then N'confirm' when '4' then N'reject'`
    //   â€” tiáº¿ng ANH, vĂ  **chá»‰ Ă¡nh xáº¡ 2 trong 5 mĂ£**; ba mĂ£ cĂ²n láº¡i cho NULL â‡’ há»‡ Hyundai Me **khĂ´ng nháº­n**
    //   lá»‹ch háº¹n á»Ÿ tráº¡ng thĂ¡i má»›i táº¡o / tiáº¿p nháº­n / Ä‘Ă£-liĂªn-há»‡. ÄĂ¢y lĂ  **há»£p Ä‘á»“ng dá»¯ liá»‡u ra ngoĂ i**, pháº£i
    //   giá»¯ tĂ¡ch khá»i báº£ng nhĂ£n hiá»ƒn thá»‹.
    internal static readonly Dictionary<string, Dictionary<string, string>> appointmentStatusDisplayNamesByScreen = new Dictionary<string, Dictionary<string, string>>
    {
        // MĂ n danh sĂ¡ch lá»‹ch háº¹n cÅ© (Ser_App_GetStatusList) â€” 4 mĂ£.
        ["applist"] = new()
        {
            ["1"] = "Má»›i táº¡o", ["2"] = "XĂ¡c nháº­n", ["3"] = "Tiáº¿p nháº­n", ["4"] = "Há»§y",
        },
        // MĂ n danh sĂ¡ch lá»‹ch háº¹n báº£n 20201230 (Ser_App_GetStatusList01_New20201230) â€” 5 mĂ£.
        ["applist01"] = new()
        {
            ["1"] = "Má»›i táº¡o", ["2"] = "XĂ¡c nháº­n", ["3"] = "Tiáº¿p nháº­n", ["4"] = "Há»§y",
            ["5"] = "ÄĂ£ liĂªn há»‡ & ChÆ°a xĂ¡c nháº­n",
        },
    };


    // Giá»¯ tĂªn cÅ© cho chá»— Ä‘Ă£ dĂ¹ng: báº£ng Äáº¦Y Äá»¦ nháº¥t (5 mĂ£) â€” vĂ¬ Ä‘Ă¢y lĂ  báº£ng dĂ¹ng Ä‘á»ƒ TRA, khĂ´ng pháº£i Ä‘á»ƒ hiá»ƒn thá»‹
    // theo má»™t mĂ n cá»¥ thá»ƒ.
    internal static readonly Dictionary<string, string> appointmentStatusDisplayNames = appointmentStatusDisplayNamesByScreen["applist01"];


    // đŸ”´ Tá»« vá»±ng Äáº¨Y SANG HYUNDAI ME (`PushToHyundaiMe.cs:315`) â€” CHá»ˆ 2/5 mĂ£ cĂ³ giĂ¡ trá»‹.
    internal static readonly Dictionary<string, string> appointmentStatusHyundaiMe = new Dictionary<string, string>
    {
        ["2"] = "confirm", ["4"] = "reject",
    };


    // ===== đŸ”´ #444 Báº¢NG CHUYá»‚N TIáº¾P CÅ¨ SAI HAI CHá»– â€” Ä‘á»c tá»« **nĂºt nĂ o Ä‘Æ°á»£c Báº¬T sau má»—i thao tĂ¡c** =====
    // Nguá»“n khĂ´ng khai báº£ng chuyá»ƒn tiáº¿p; nĂ³ náº±m trong cĂ¡c dĂ²ng `btnX.Enabled = â€¦` ngay sau khi Ä‘á»•i tráº¡ng thĂ¡i
    // (`FrmQuotationApp.cs:2536/2578/2765`). Äá»c Ä‘Ăºng ba khá»‘i Ä‘Ă³:
    //   Â· Sau **XĂ¡c nháº­n** (â†’2): `btnConfirm.Enabled = false` â‡’ khĂ´ng xĂ¡c nháº­n láº¡i.
    //   Â· Sau **Huá»·** (â†’4): `btnConfirm=true Â· btnSave=true Â· btnCancel=false Â· btnDelete=true`
    //     `Â· btnCreateRO=false Â· btnDaLHChuaXN=true`
    //     â‡’ đŸ”´ **HUá»¶ KHĂ”NG PHáº¢I TRáº NG THĂI CUá»I**: huá»· xong váº«n **xĂ¡c nháº­n láº¡i Ä‘Æ°á»£c**, váº«n **sá»­a vĂ  lÆ°u Ä‘Æ°á»£c**,
    //       váº«n chuyá»ƒn sang "Ä‘Ă£ liĂªn há»‡" Ä‘Æ°á»£c. Báº£ng cÅ© ghi `["Cancelled"] = rá»—ng` â‡’ **cháº·n oan** má»™t luá»“ng
    //       nghiá»‡p vá»¥ cĂ³ tháº­t (khĂ¡ch huá»· rá»“i gá»i láº¡i Ä‘áº·t tiáº¿p).
    //   Â· Sau **ÄĂ£ liĂªn há»‡ & chÆ°a xĂ¡c nháº­n** (â†’5): `btnConfirm=true Â· btnDelete=true Â· btnCancel=true`
    //     `Â· btnCreateRO=true Â· btnDaLHChuaXN=false` â‡’ tá»« 5 Ä‘i Ä‘Æ°á»£c sang 2, 4 vĂ  táº¡o lá»‡nh sá»­a (3).
    //
    // â ï¸ ÄĂ¢y Ä‘Ăºng lá»‡ Ä‘Ă£ ghi trÆ°á»›c Ä‘Ă¢y: **`Visible = true` â‰  nĂºt sá»‘ng** â€” pháº£i truy `Enabled` theo tráº¡ng thĂ¡i.
    //   á» mĂ n nĂ y báº£ng chuyá»ƒn tiáº¿p **chá»‰ tá»“n táº¡i dÆ°á»›i dáº¡ng cĂ¡c dĂ²ng gĂ¡n `Enabled`**, khĂ´ng á»Ÿ Ä‘Ă¢u khĂ¡c.
    internal static readonly Dictionary<string, string[]> appointmentTransitions = new Dictionary<string, string[]>
    {
        ["1"] = new[] { "2", "4", "5" },
        ["2"] = new[] { "3", "4" },
        ["3"] = Array.Empty<string>(),
        ["4"] = new[] { "2", "5" },
        ["5"] = new[] { "2", "4" },
        ["Done"] = Array.Empty<string>(),   // dá»¯ liá»‡u port cÅ© â€” khĂ´ng cĂ³ á»Ÿ nguá»“n
    };


    // ===== đŸ”´ #290 Cáº¤U HĂŒNH Gá»¬I EMAIL Tá»° Äá»˜NG â€” `Email_ConfigSendAuto` =====
    // Nguá»“n: `BizCarSv.SendMail.cs:1124 Email_ConfigSendAuto_Create`. NÄƒm `[WebMethod]` sá»‘ng
    //   (Create Â· Update Â· Delete Â· Get Â· Cancel â€” `WSCarSv.asmx.cs:21500-21827`).
    // đŸ†• TĂ¬m ra tá»« hĂ ng Ä‘á»£i #289 (cá»™t `typeemail` cĂ³ 2 bá»™ nhĂ£n â‡’ cĂ³ mĂ n chÆ°a port).
    //
    // đŸ”´ HAI Bá»˜ NHĂƒN cho cĂ¹ng cá»™t `TypeEmail` (luáº­t nhĂ£n-theo-mĂ n #286):
    //   â€¢ MĂ n Cáº¤U HĂŒNH (`SendMail.cs:1301`): 7 mĂ£ `1..7`, mĂ£ `3` = **"Má»«ng sinh nháº­t"**.
    //   â€¢ MĂ n Lá»CH Sá»¬ Gá»¬I (`SendMail.cs:4635`): thĂªm mĂ£ **`0` vá»›i nhĂ£n Rá»–NG** (`then N''`), vĂ  mĂ£ `3` Ä‘á»•i
    //     thĂ nh **"ChĂºc má»«ng SN"** (viáº¿t táº¯t cho vá»«a cá»™t lÆ°á»›i).
    //   â ï¸ NhĂ£n Rá»–NG **KHĂC** NULL: mĂ£ `0` **cĂ³** nhĂ¡nh, tráº£ vá» chuá»—i rá»—ng â€” nghÄ©a lĂ  "chÆ°a phĂ¢n loáº¡i",
    //     má»™t giĂ¡ trá»‹ há»£p lá»‡. Bá» nhĂ¡nh nĂ y thĂ¬ mĂ£ `0` rÆ¡i vĂ o NULL vĂ  láº«n vá»›i mĂ£ láº¡.
    internal static readonly Dictionary<string, Dictionary<string, string>> emailTypeNamesByScreen = new Dictionary<string, Dictionary<string, string>>
    {
        // MĂ n Cáº¤U HĂŒNH gá»­i tá»± Ä‘á»™ng.
        ["config"] = new()
        {
            ["1"] = "ThĂ´ng bĂ¡o chiáº¿n dá»‹ch", ["2"] = "Nháº¯c báº£o dÆ°á»¡ng", ["3"] = "Má»«ng sinh nháº­t",
            ["4"] = "Háº¹n khĂ¡ch hĂ ng", ["5"] = "Khuyáº¿n máº¡i", ["6"] = "ThĂ´ng bĂ¡o sá»­a xong", ["7"] = "KhĂ¡c",
        },
        // MĂ n Lá»CH Sá»¬ Gá»¬I â€” cĂ³ thĂªm mĂ£ 0 (nhĂ£n Rá»–NG) vĂ  viáº¿t táº¯t mĂ£ 3.
        ["history"] = new()
        {
            ["0"] = "", ["1"] = "ThĂ´ng bĂ¡o chiáº¿n dá»‹ch", ["2"] = "Nháº¯c báº£o dÆ°á»¡ng", ["3"] = "ChĂºc má»«ng SN",
            ["4"] = "Háº¹n khĂ¡ch hĂ ng", ["5"] = "Khuyáº¿n máº¡i", ["6"] = "ThĂ´ng bĂ¡o sá»­a xong", ["7"] = "KhĂ¡c",
        },
    };


    // SENDMODE â€” quyáº¿t Ä‘á»‹nh Ă½ nghÄ©a cá»§a AutoDate / AutoDay.
    internal static readonly Dictionary<string, string> emailSendModeNames = new Dictionary<string, string>
    {
        ["1"] = "Gá»­i má»™t láº§n", ["2"] = "Gá»­i hĂ ng ngĂ y", ["3"] = "Gá»­i hĂ ng tuáº§n",
    };


    // ===== đŸ”´ #287 ÄÆ N Äáº¶T PHá»¤ TĂ™NG Gá»¬I NHĂ€ CUNG Cáº¤P â€” `Ser_Part_Order` =====
    // â ï¸ **KHĂC Háº²N** `Ser_Order_Part` (Ä‘Æ¡n TST, Ä‘Ă£ port thĂ nh `OrderPart` á»Ÿ #234): hai báº£ng tĂªn **Ä‘áº£o chá»¯**
    //   cá»§a nhau, khĂ¡c bá»™ mĂ£ tráº¡ng thĂ¡i, khĂ¡c nghiá»‡p vá»¥. BÆ¯á»C 2 xĂ¡c nháº­n MiniHTC chÆ°a cĂ³ báº£ng nĂ y.
    //
    // âœ… TRACE TWIN â€” bá»‘n báº£n `Ser_Part_OrderGet*`: `_old` (:1608) Â· báº£n tráº§n (:1886) Â· **`_StatusList01` (:2169)**
    //   Â· `_StatusList` (:2466). WS `WSCarSv.asmx.cs:23686` gá»i **`_StatusList`** â‡’ ba báº£n kia CHáº¾T.
    //   â ï¸ Báº«y: `_StatusList01` **trĂ´ng má»›i hÆ¡n** (cĂ³ háº­u tá»‘ `01`) vĂ  cĂ³ bá»™ mĂ£ CHá»® Ä‘áº§y Ä‘á»§
    //   (`CREA/CONF/REJ/FINS/CANC`) â€” nhÆ°ng **KHĂ”NG Ä‘Æ°á»£c gá»i**. Port theo nĂ³ lĂ  port bá»™ mĂ£ khĂ´ng tá»“n táº¡i.
    //
    // đŸ”´ Bá»˜ MĂƒ TRá»˜N Sá» + CHá»® trong CĂ™NG Má»˜T Cá»˜T (`PartOrder.cs:2614-2623`, báº£n LIVE):
    //     `'1'` â†’ "Má»›i táº¡o" Â· **`'CONF'`** â†’ "XĂ¡c nháº­n" Â· `'2'` â†’ "HĂ ng Ä‘ang vá»" Â· `'3'` â†’ "HoĂ n thĂ nh"
    //   Chá»‰ **má»™t** mĂ£ chá»¯ xen giá»¯a ba mĂ£ sá»‘ â‡’ dáº¥u váº¿t má»™t Ä‘á»£t Ä‘á»•i sang mĂ£ chá»¯ **lĂ m Dá» DANG**.
    //   â ï¸ Nguá»“n **KHĂ”NG cĂ³ nhĂ¡nh ELSE** â‡’ mĂ£ láº¡ cho **NULL**, khĂ´ng pháº£i chuá»—i rá»—ng. Giá»¯ nguyĂªn.
    //
    // đŸ”´ TRáº NG THĂI GIAO HĂ€NG lĂ  **TĂNH RA**, khĂ´ng lÆ°u cá»™t â€” báº£n `_old` (:1712) vĂ  `_StatusList01` (:2294):
    //     `SumDeliveryQuantity <= 0 hoáº·c NULL`   â†’ "Má»›i táº¡o"
    //     `SumDeliveryQuantity <  SumQuantity`   â†’ "HĂ ng Ä‘ang vá»"
    //     `SumDeliveryQuantity >= SumQuantity`   â†’ "HoĂ n thĂ nh"
    //   â ï¸ ÄĂºng ba nhĂ£n nĂ y vá» sau Ä‘Æ°á»£c **materialize** thĂ nh mĂ£ `'1'/'2'/'3'` cá»§a cá»™t `Status` á»Ÿ báº£n LIVE.
    //   â‡’ endpoint tráº£ Cáº¢ HAI: `status` (cá»™t) vĂ  `deliveryStatus` (tĂ­nh láº¡i tá»« SL) Ä‘á»ƒ Ä‘á»‘i soĂ¡t lá»‡ch.
    // ===== đŸ”´đŸ”´ #611 DIFF `Ser_Part_OrderGet_old` (`:1608`) vs `Ser_Part_OrderGet` (`:1886`) â€” Báº¢N LIVE **Bá»** Cá»˜T =====
    // TRACE WS: **má»i** cá»•ng (`WSCarSv.asmx.cs:23630`, `TERP.WSCarSv/App_Code/WSCarSv.cs:32021`, hai file WS cÅ©)
    //   Ä‘á»u gá»i `Ser_Part_OrderGet` â‡’ báº£n `_old` **cháº¿t**. DIFF hai chuá»—i SQL (luáº­t #414) ra **ba** khĂ¡c biá»‡t tháº­t:
    //
    // đŸ”´đŸ”´ **Báº¢N LIVE Bá» Háº²N Cá»˜T TRáº NG THĂI GIAO HĂ€NG** â€” báº£n `_old` cĂ³, báº£n má»›i **khĂ´ng**:
    //     `case when tsi.SumDeliveryQuantity <= 0 or tsi.SumDeliveryQuantity is null then N'0'`
    //     `     when tsi.SumDeliveryQuantity <  tsi.SumQuantity then N'1'`
    //     `     when tsi.SumDeliveryQuantity >= tsi.SumQuantity then N'2' end`
    //   â‡’ Chá»‰ bĂ¡o *"Ä‘Ă£ giao má»™t pháº§n / Ä‘Ă£ Ä‘á»§"* **biáº¿n máº¥t** khá»i mĂ n danh sĂ¡ch Ä‘Æ¡n hĂ ng á»Ÿ báº£n Ä‘ang cháº¡y.
    //   đŸ“Œ Khá»›p vá»›i ghi chĂº #298: ba nhĂ£n nĂ y **vá» sau Ä‘Æ°á»£c materialize** thĂ nh mĂ£ `'1'/'2'/'3'` cá»§a cá»™t `Status`.
    //     â‡’ Bá» cá»™t tĂ­nh-ra lĂ  **cĂ³ chá»§ Ä‘Ă­ch**, nhÆ°ng há»‡ quáº£: giĂ¡ trá»‹ **tĂ­nh láº¡i tá»« sá»‘ lÆ°á»£ng** vĂ  giĂ¡ trá»‹ **lÆ°u á»Ÿ**
    //     **cá»™t `Status`** giá» **khĂ´ng cĂ²n Ä‘Æ°á»£c Ä‘á»‘i chiáº¿u á»Ÿ Ä‘Ă¢u** â€” mĂ  `Status` thĂ¬ bá»‹ #608 cho phĂ©p ghi **báº¥t ká»³
    //     chuá»—i nĂ o** vĂ  chá»‰ ghi **má»™t DB**. Ba phĂ¡t hiá»‡n ghĂ©p láº¡i: **khĂ´ng cĂ²n cĂ¡ch nĂ o phĂ¡t hiá»‡n lá»‡ch**.
    //   â‡’ MiniHTC giá»¯ **cáº£ hai** (`status` cá»™t + `deliveryStatus` tĂ­nh láº¡i) Ä‘Ăºng nhÆ° Ä‘Ă£ lĂ m á»Ÿ #298 â€” nay cĂ³ thĂªm
    //     lĂ½ do: Ä‘Ă³ lĂ  **Ä‘Æ°á»ng duy nháº¥t** Ä‘á»ƒ Ä‘á»‘i soĂ¡t.
    // đŸ”´ **`Sys_user` Äá»”I SANG CROSS-DB**: báº£n `_old` `INNER JOIN Sys_user suser with(nolock)`;
    //   báº£n LIVE `INNER JOIN **[@strDBName_CommonCenter].[dbo]**.Sys_user suser with(nolock)`.
    //   â‡’ CĂ¹ng kiá»ƒu chuyá»ƒn nhÆ° #581 (báº£n tin theo VIN). Váº«n lĂ  **INNER** â‡’ Ä‘Æ¡n cĂ³ `UserCreate` khĂ´ng tá»“n táº¡i
    //     trong báº£ng ngÆ°á»i dĂ¹ng **trung tĂ¢m** thĂ¬ **máº¥t khá»i danh sĂ¡ch** (#410) â€” nay pháº¡m vi máº¥t rá»™ng hÆ¡n vĂ¬
    //     báº£ng Ä‘á»‘i chiáº¿u náº±m á»Ÿ DB khĂ¡c.
    // â ï¸ Báº£n LIVE **bá» gá»£i Ă½ khoĂ¡** `--//[mylock]` á»Ÿ `FROM Ser_Part_Order si` (báº£n `_old` cĂ³). Theo quy Æ°á»›c nhĂ ,
    //   má»i báº£ng trong SQL pháº£i mang dáº¥u nĂ y â‡’ báº£n má»›i **lá»‡ch chuáº©n**, vĂ  cĂ´ng cá»¥ nĂ o quĂ©t theo dáº¥u Ä‘Ă³ sáº½ **bá» sĂ³t**
    //   báº£ng nĂ y.
    internal static readonly Dictionary<string, string> supplierPartOrderStatusNames = new Dictionary<string, string>
    {
        ["1"] = "Má»›i táº¡o", ["CONF"] = "XĂ¡c nháº­n", ["2"] = "HĂ ng Ä‘ang vá»", ["3"] = "HoĂ n thĂ nh",
    };


    // #611: nhĂ£n tráº¡ng thĂ¡i GIAO HĂ€NG (tĂ­nh tá»« sá»‘ lÆ°á»£ng) â€” báº£n `_old` cĂ³, báº£n LIVE bá». MiniHTC giá»¯ Ä‘á»ƒ Ä‘á»‘i soĂ¡t.
    internal static readonly Dictionary<string, string> supplierPartOrderDeliveryStatusNames = new Dictionary<string, string>
    {
        ["0"] = "Má»›i táº¡o", ["1"] = "HĂ ng Ä‘ang vá»", ["2"] = "HoĂ n thĂ nh",
    };


    // Upsert theo sá»‘ thĂ´ng bĂ¡o (sá»‘ trá»‘ng = auto-gen).
    // TWIN Ä‘Ă£ trace: WS gá»i `Blt_BulletinCreate_20210224` / `Blt_BulletinUpdate_20210224`
    // (KHĂ”NG pháº£i Blt_BulletinCreate / Blt_BulletinUpdate tráº§n â€” cĂ³ tá»›i 4 phiĂªn báº£n trong biz).
    // ===== đŸ”´đŸ”´ #580 XĂC NHáº¬N CHĂ‰O #577 QUA `Blt_BulletinUpdate_20210224` â€” **HĂ€M Sá»¬A CĂ“ GHI VIN, HĂ€M Táº O THĂŒ KHĂ”NG** =====
    // WS LIVE `WSCarSv.asmx.cs:26178` gá»i `Blt_BulletinUpdate_**20210224**` â‡’ báº£n tráº§n `:1828` **CHáº¾T**.
    // đŸ”´ Báº£n sá»‘ng lĂ  **Vá» Bá»ŒC**: thĂ¢n nĂ³ chá»‰ kiá»ƒm pháº§n má»Ÿ rá»™ng tá»‡p rá»“i gá»i `UpdateBulletin_20210224(...)`
    //   (`Bulletin.cs:921`) â€” SQL/ghi dá»¯ liá»‡u náº±m **trong hĂ m con**. ÄĂºng luáº­t *"biz cĂ³ thá»ƒ lĂ  vá» bá»c, Ä‘á»c tá»›i
    //   khi THáº¤Y SQL"*; dá»«ng á»Ÿ hĂ m ngoĂ i sáº½ káº¿t luáº­n "hĂ m nĂ y khĂ´ng ghi gĂ¬".
    //
    // đŸ”´đŸ”´ **Báº°NG CHá»¨NG CHĂ‰O CHO #577**: trong `UpdateBulletin_20210224` **CĂ“** ghi báº£ng VIN:
    //     `_dbMain.SaveData("Btl_Bulletin_VIN", dt_Blt_BulletinDetail);` (vĂ  báº£n WH ngay sau, chĂ©p `IDDetail`
    //     láº¥y tá»« `select @@Identity`) â€” trong khi `Blt_BulletinCreate_20210224` **khĂ´ng cĂ³ dĂ²ng nĂ o nhÆ° váº­y**.
    //   â‡’ KhĂ´ng pháº£i tĂ´i Ä‘á»c sĂ³t á»Ÿ #577: **cĂ¹ng má»™t cá»¥m, hĂ m Sá»¬A ghi VIN, hĂ m Táº O thĂ¬ khĂ´ng**.
    //   â‡’ Há»‡ quáº£ nghiá»‡p vá»¥: **cĂ¡ch duy nháº¥t Ä‘á»ƒ má»™t báº£n tin cĂ³ VIN lĂ  Táº O rá»“i Sá»¬A láº¡i**. Táº¡o xong mĂ  khĂ´ng sá»­a thĂ¬
    //     báº£n tin vÄ©nh viá»…n khĂ´ng cĂ³ xe â€” vĂ  do #576 (`Get` dĂ¹ng `inner join` báº£ng VIN) nĂªn **cÅ©ng khĂ´ng tra Ä‘Æ°á»£c**.
    // đŸ”´ **XOĂ Háº¾T Rá»’I CHĂˆN Láº I**: hĂ m sá»­a gá»i `Blt_BulletinDtlDelete(...)` vĂ  `Blt_BulletinDetailDelete(...)`
    //   rá»“i `foreach` chĂ¨n láº¡i tá»«ng dĂ²ng â‡’ má»i `IDDetail` **Ä‘á»•i sá»‘ sau má»—i láº§n sá»­a**; báº¥t cá»© chá»— nĂ o lÆ°u
    //   `IDDetail` lĂ m tham chiáº¿u Ä‘á»u **trá» sai** sau láº§n sá»­a káº¿ tiáº¿p.
    // đŸ”´ **BA KIá»‚U Xá»¬ LĂ Rá»–NG TRONG CĂ™NG Má»˜T KHá»I** (láº·p láº¡i khuĂ´n #575):
    //   Â· `Remark`, `IsActive` â†’ rá»—ng thĂ¬ **`DBNull` (xoĂ¡ tráº¯ng)**;
    //   Â· `FileAttachment`, `CreateDate`, `UserCreate`, `DateExpired`, `FileNameAttachment` â†’ rá»—ng thĂ¬ **khĂ´ng gĂ¡n**
    //     â€” nhÆ°ng **váº«n náº±m trong** `alColumnEffective` â‡’ **váº«n Ä‘Æ°á»£c ghi** báº±ng giĂ¡ trá»‹ Ä‘á»c lĂªn;
    //   Â· `BulletinNo`, `BulletinNoHMC`, `LogLU*` â†’ gĂ¡n **vĂ´ Ä‘iá»u kiá»‡n**.
    //   â ï¸ `IsActive` bá»‹ xoĂ¡ tráº¯ng á»Ÿ Ä‘Ă¢y **y há»‡t** #579 â‡’ sá»­a báº£n tin mĂ  khĂ´ng gá»­i cá» lĂ  **báº£n tin biáº¿n máº¥t khá»i
    //     má»i danh sĂ¡ch** (cáº£ nhĂ³m Ä‘ang hoáº¡t Ä‘á»™ng láº«n nhĂ³m Ä‘Ă£ áº©n).
    // â ï¸ `Mst_FileTypeUpload_CheckDB(..., strFileTypeCode, TConst.Flag.Yes, ...)` cháº¡y **trÆ°á»›c** má»i thá»©; khi
    //   `strFileNameAttachment` rá»—ng thĂ¬ `strFileTypeCode` lĂ  **chuá»—i rá»—ng** vĂ  váº«n bá»‹ Ä‘em Ä‘i tra danh má»¥c
    //   pháº§n má»Ÿ rá»™ng â€” hĂ nh vi phá»¥ thuá»™c hoĂ n toĂ n vĂ o viá»‡c danh má»¥c cĂ³ dĂ²ng rá»—ng hay khĂ´ng.
    //
    // ===== đŸ”´đŸ”´ #577 `Blt_BulletinCreate_20210224` â€” **DANH SĂCH VIN ÄÆ¯á»¢C KIá»‚M Rá»’I Vá»¨T ÄI** =====
    // TRACE WS: `WSCarSv.asmx.cs:26130` gá»i báº£n `_20210224` â‡’ báº£n tráº§n `Bulletin.cs:1214` **CHáº¾T**.
    //   Báº£n sá»‘ng thĂªm **hai** tham sá»‘: `strDateExpired`, `strBulletinNoHMC` (báº£n cháº¿t khĂ´ng cĂ³).
    //
    // đŸ”´đŸ”´ **Báº¢NG `Btl_Bulletin_VIN` CHá»ˆ ÄÆ¯á»¢C Äá»ŒC Äá»‚ KIá»‚M TRĂ™NG, KHĂ”NG Há»€ ÄÆ¯á»¢C GHI** â€” Ä‘áº¿m toĂ n hĂ m chá»‰ cĂ³
    //   **bá»‘n** lá»i gá»i `SaveData`: `Btl_Bulletin` (Main), `Btl_Bulletin` (WH), `Btl_BulletinDtl` (Main),
    //   `Btl_BulletinDtl` (WH). **KhĂ´ng cĂ³ lá»i gá»i nĂ o cho `Btl_Bulletin_VIN`**; báº£ng nĂ y chá»‰ xuáº¥t hiá»‡n Ä‘Ăºng
    //   má»™t láº§n: `DataTable dtBulletinDetail = dsBulletinDetail.Tables["Btl_Bulletin_VIN"];` rá»“i vĂ²ng láº·p
    //   kiá»ƒm trĂ¹ng. â‡’ Client gá»­i danh sĂ¡ch xe lĂªn, hĂ m **kiá»ƒm trĂ¹ng xong rá»“i bá»**, báº£n tin táº¡o ra **khĂ´ng gáº¯n
    //   VIN nĂ o**.
    //   đŸ”´đŸ”´ **GHĂ‰P Vá»I #576 THĂ€NH Má»˜T CHUá»–I HOĂ€N CHá»ˆNH**: `Blt_Bulletin_Get_OnlyByBulletinID` cĂ³
    //     `inner join Btl_Bulletin_VIN` â‡’ **báº£n tin vá»«a táº¡o báº±ng hĂ m nĂ y KHĂ”NG BAO GIá»œ tra Ä‘Æ°á»£c báº±ng hĂ m kia**.
    //     Má»™t bĂªn khĂ´ng ghi con, má»™t bĂªn báº¯t buá»™c pháº£i cĂ³ con â€” má»—i lá»—i nhĂ¬n riĂªng Ä‘á»u "nhá»", ghĂ©p láº¡i lĂ 
    //     **tĂ­nh nÄƒng khĂ´ng cháº¡y Ä‘Æ°á»£c tá»« Ä‘áº§u Ä‘áº¿n cuá»‘i**. ÄĂ¢y lĂ  há»‡ quáº£ chuá»—i thá»© hai sau #575.
    //   đŸ“Œ MiniHTC **ghi VIN tháº­t** (khá»‘i bĂªn dÆ°á»›i) â‡’ cá»‘ Ă½ lá»‡ch, nĂªu cá» `sourceNeverPersistsVinList`.
    // đŸ”´ **KIá»‚M TRĂ™NG Báº°NG CHUá»–I Lá»ŒC `DataTable.Select` Ná»I TAY**:
    //     `dtBulletinDetail.Select(string.Format("VinNo='{0}'", row["VinNo"].ToString()))`
    //   Â· VIN chá»©a dáº¥u nhĂ¡y Ä‘Æ¡n â‡’ **biá»ƒu thá»©c lá»c há»ng** â‡’ nĂ©m lá»—i thĂ´, khĂ´ng pháº£i mĂ£ lá»—i nghiá»‡p vá»¥.
    //   Â· VĂ²ng láº·p gá»i `Select` **cho tá»«ng dĂ²ng** â‡’ O(nÂ²) trĂªn lĂ´ lá»›n.
    //   Â· Chá»‰ kiá»ƒm trĂ¹ng **trong lĂ´ gá»­i lĂªn**; **khĂ´ng** kiá»ƒm VIN Ä‘Ă£ gáº¯n á»Ÿ báº£n tin khĂ¡c trong DB.
    // đŸ”´ **HAI Báº¢NG, HAI NGUá»’N SCHEMA**: báº£ng cha láº¥y `GetSchema(**_dbMain**, "Btl_Bulletin")`, cĂ²n báº£ng chi tiáº¿t
    //   láº¥y `GetSchema(**_dbWH**, "Btl_BulletinDtl")` rá»“i **cĂ¹ng má»™t** `DataTable` Ä‘Ă³ Ä‘Æ°á»£c `SaveData` lĂªn **cáº£**
    //   `_dbMain` **láº«n** `_dbWH`. â‡’ Náº¿u schema hai DB lá»‡ch (cá»™t chá»‰ cĂ³ á»Ÿ Main), báº£n ghi ghi xuá»‘ng Main sáº½
    //   **thiáº¿u cá»™t** â€” mĂ  khĂ´ng cĂ³ lá»—i nĂ o bĂ¡o.
    // đŸ”´ **KHO KHĂ”NG CĂ“ FILE ÄĂNH KĂˆM**: á»Ÿ nhĂ¡nh WH, dĂ²ng gĂ¡n ná»™i dung tá»‡p **bá»‹ comment**:
    //     `//    dt_Blt_Bulletin_WH.Rows[0]["FileAttachment"] = fAttachment;`
    //   trong khi `FileNameAttachment` **váº«n** Ä‘Æ°á»£c gĂ¡n â‡’ báº£n ghi á»Ÿ kho cĂ³ **tĂªn tá»‡p** mĂ  **khĂ´ng cĂ³ tá»‡p**.
    //   MĂ n nĂ o Ä‘á»c báº£n tin tá»« DB kho sáº½ hiá»‡n nĂºt táº£i vá» **rá»“i táº£i ra rá»—ng**.
    // â ï¸ Háº°NG â‰  GIĂ TRá»: `IsActive = **Constants**.Flag.Active` â€” lÆ°u Ă½ dĂ¹ng lá»›p `Constants` chá»© khĂ´ng pháº£i
    //   `TConst` nhÆ° pháº§n lá»›n file; má»Ÿ Ä‘á»‹nh nghÄ©a (`TERP.Constants/Const.Main.cs:28`) thĂ¬ **giĂ¡ trá»‹ lĂ  `"1"`**.
    // â ï¸ KhoĂ¡ kho chĂ©p tá»« `select @@Identity` + `Convert.ToInt32` â€” láº·p láº¡i Ä‘Ăºng lá»—i pháº¡m vi/kiá»ƒu cá»§a #570/#575.
    // âª Ă‚m tĂ­nh: `BulletinNoHMC` gĂ¡n **vĂ´ Ä‘iá»u kiá»‡n** trong khi cĂ¡c cá»™t khĂ¡c cĂ³ guard rá»—ng â€” nhÆ°ng phĂ­a trĂªn Ä‘Ă£
    //   cĂ³ `if (string.IsNullOrEmpty(strBulletinNoHMC)) throw Blt_Bulletin_InvalidBulletinNoHMC` nĂªn **khĂ´ng lá»t**.
    // Logic LÆ¯U báº£n tin dĂ¹ng chung cho POST (= `Blt_BulletinCreate_20210224`, chá»‰ Táº O) vĂ  PUT (= `Blt_BulletinUpdate_20210224`, chá»‰ Sá»¬A).
    // TrÆ°á»›c Ä‘Ă¢y POST lĂ  UPSERT nĂªn nuá»‘t guard `CheckExistBulletinNo` â‡’ `Blt_BulletinNo_Exist` cá»§a nhĂ¡nh táº¡o (BizCarSv.Bulletin.cs:1560).
    internal static async Task<IResult> BulletinSave(BulletinDto dto, AppDbContext db, ITenantContext t, string? partnerUserCode, bool createOnly)
    {
        if (string.IsNullOrWhiteSpace(dto.Remark)) return Results.BadRequest(new { error = "ChÆ°a nháº­p ná»™i dung thĂ´ng bĂ¡o." });
        // Biz cháº·n thiáº¿u sá»‘ báº£n tin hĂ£ng (Blt_Bulletin_InvalidBulletinNoHMC) â€” form khĂ´ng cĂ³ luáº­t nĂ y.
        if (string.IsNullOrWhiteSpace(dto.BulletinNoHMC)) return Results.BadRequest(new { error = "ChÆ°a nháº­p sá»‘ báº£n tin HMC!" });
        // #250: `FrmBulletinHTCCreate.cs` vĂ  `FrmBulletinHTCModify.cs` Ä‘á»u kiá»ƒm `regex.IsMatch(txtBulletinNo.Text)`.
        //   â ï¸ Ă” bá»‹ kiá»ƒm lĂ  `BulletinNo` (sá»‘ báº£n tin cá»§a TA), KHĂ”NG pháº£i `BulletinNoHMC` (sá»‘ cá»§a hĂ£ng).
        if (HasSpecialChar((dto.BulletinNo ?? "").Trim()))
            return Results.BadRequest(new { error = "Sá»‘ báº£n tin khĂ´ng Ä‘Æ°á»£c phĂ©p chá»©a cĂ¡c kĂ½ tá»± Ä‘áº·c biá»‡t" });

        var vinLines = dto.Vins ?? new();
        // `Blt_BulletinCreate` (BizCarSv.Bulletin.cs:1399): CheckBulletinDetailEmpty(dtBulletinDetail) â‡’ báº£ng VIN pháº£i cĂ³ Ă­t nháº¥t 1 dĂ²ng.
        // TrÆ°á»›c Ä‘Ă¢y báº£n tin khĂ´ng cĂ³ VIN nĂ o váº«n Ä‘Æ°á»£c nháº­n.
        if (vinLines.Count == 0)
            return Results.BadRequest(new { error = "Danh sĂ¡ch sá»‘ khung khĂ´ng Ä‘Æ°á»£c Ä‘á»ƒ trá»‘ng!", code = "Blt_Bulletin_DetailEmpty" });
        foreach (var line in vinLines)
        {
            // Nguá»“n gá»i CheckVINEmpty cho tá»«ng dĂ²ng trÆ°á»›c khi ghi.
            if (string.IsNullOrWhiteSpace(line.VinNo)) return Results.BadRequest(new { error = "Sá»‘ khung khĂ´ng Ä‘Æ°á»£c Ä‘á»ƒ trá»‘ng!", code = "Blt_Bulletin_VinEmpty" });
        }
        // #577: nguá»“n kiá»ƒm trĂ¹ng báº±ng dtBulletinDetail.Select("VinNo='â€¦'") ná»‘i tay â‡’ VIN cĂ³ dáº¥u nhĂ¡y lĂ m há»ng
        //   biá»ƒu thá»©c lá»c, vĂ  lĂ  O(nÂ²). á» Ä‘Ă¢y gom nhĂ³m â€” cĂ¹ng káº¿t quáº£, khĂ´ng dĂ­nh hai váº¥n Ä‘á» trĂªn.
        var duplicatedVin = vinLines
            .GroupBy(v => v.VinNo!.Trim().ToUpperInvariant())
            .FirstOrDefault(g => g.Count() > 1);
        if (duplicatedVin is not null)
            return Results.BadRequest(new { error = $"Sá»‘ khung '{duplicatedVin.Key}' bá»‹ trĂ¹ng trong danh sĂ¡ch!", code = "Blt_Bulletin_VinNoDuplicate" });
        // #577: nguá»“n KHĂ”NG kiá»ƒm VIN Ä‘Ă£ gáº¯n á»Ÿ báº£n tin KHĂC â€” port chá»‰ Äáº¾M Ä‘á»ƒ bĂ¡o, khĂ´ng cháº·n (giá»¯ hĂ nh vi nguá»“n).
        var vinKeys = vinLines.Select(v => v.VinNo!.Trim().ToUpperInvariant()).ToList();
        var vinAlreadyOnOtherBulletin = vinKeys.Count == 0 ? 0 : await db.BulletinVins
            .CountAsync(x => x.OrgId == t.OrgId && vinKeys.Contains(x.VinNo)
                             && x.BulletinNo != (dto.BulletinNo ?? "").Trim().ToUpper());

        var no = string.IsNullOrWhiteSpace(dto.BulletinNo) ? "BLT" + DateTime.Now.ToString("yyMMddHHmmss") : dto.BulletinNo.Trim().ToUpperInvariant();
        var row = await db.Bulletins.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.BulletinNo == no);
        if (createOnly && row is not null)
            return Results.BadRequest(new { error = "Sá»‘ báº£n tin Ä‘Ă£ tá»“n táº¡i.", code = "Blt_BulletinNo_Exist", bulletinNo = no });
        if (!createOnly && row is null)
            return Results.NotFound(new { error = "KhĂ´ng tĂ¬m tháº¥y báº£n tin.", bulletinNo = no });
        var updated = row is not null;
        // #1057: Blt_BulletinCreate_20210224 ghi VĂ” ÄIá»€U KIá»†N 4 cá»™t nháº­t kĂ½ lĂºc Táº O â€” Update KHĂ”NG ghi láº¡i.
        if (row is null) { row = new Bulletin { OrgId = t.OrgId, BulletinNo = no,
            CreatedDate = DateTime.Now, CreatedBy = (partnerUserCode ?? "system").Trim(),
            LogLUDateTime = DateTime.Now, LogLUBy = (partnerUserCode ?? "system").Trim() }; db.Bulletins.Add(row); }

        row.BulletinNoHMC = dto.BulletinNoHMC!.Trim();
        row.Remark = dto.Remark;
        row.PartCode = dto.PartCode; row.PartName = dto.PartName;
        row.SerCode = dto.SerCode; row.SerName = dto.SerName;
        row.DateExpired = dto.DateExpired;
        row.FileNameAttachment = dto.FileNameAttachment;
        row.FileAttachment = dto.FileAttachment;   // #377 Â§12
        row.CreateDate = dto.CreateDate; row.UserCreate = dto.UserCreate;
        row.FlagActive = "1";
        await db.SaveChangesAsync();

        // Hai báº£ng chi tiáº¿t: chá»‰ thay khi client CĂ“ gá»­i lĂªn (khĂ´ng gá»­i = giá»¯ nguyĂªn).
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
                    // KhĂ´ng truyá»n tráº¡ng thĂ¡i thĂ¬ máº·c Ä‘á»‹nh "P" Ä‘Ăºng nhÆ° `isnull(bv.Status,'P')` cá»§a nguá»“n.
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
            updateFunctionDoesPersistVins = "UpdateBulletin_20210224 (Bulletin.cs:921) CO _dbMain.SaveData(Btl_Bulletin_VIN) + ban WH â€” xac nhan cheo rang ham TAO thieu that",
            onlyWayToAttachVinsInSource = "tao roi SUA lai; tao xong khong sua thi ban tin vinh vien khong co xe va cung khong tra duoc (#576)",
            updateIsWrapperCallingInnerFunction = "Blt_BulletinUpdate_20210224 chi kiem phan mo rong tep roi goi UpdateBulletin_20210224",
            updateDeletesThenReinsertsDetails = "Blt_BulletinDtlDelete + Blt_BulletinDetailDelete roi chen lai => IDDetail doi so sau moi lan sua",
            updateClearsRemarkAndIsActiveWhenEmpty = "Remark va IsActive rong => DBNull; cac cot khac rong thi khong gan nhung VAN nam trong alColumnEffective",
        });
    }


    // Chuyá»ƒn tráº¡ng thĂ¡i bĂ¡o giĂ¡: Draft->Sent->Approved (hoáº·c cancel).
    // đŸ”´ Bá»™ tráº¡ng thĂ¡i bĂ¡o giĂ¡ phá»¥ tĂ¹ng theo ÄĂNG nguá»“n (TConst.Ser_Inv_Quote_Status).
    // Port cÅ© Tá»° CHáº¾ má»™t luá»“ng gá»­i/duyá»‡t (Draftâ†’Sentâ†’Approvedâ†’Cancelled) â€” nguá»“n KHĂ”NG cĂ³ khĂ¡i niá»‡m Ä‘Ă³.
    // Nguá»“n theo dĂµi bĂ¡o giĂ¡ bĂ¡m theo VĂ’NG Äá»œI PHIáº¾U XUáº¤T sinh ra tá»« nĂ³:
    internal static readonly Dictionary<string, string> partQuoteStatusSourceCodes = new Dictionary<string, string>
    {
        ["Created"] = "1",        // Má»›i táº¡o
        ["Rejected"] = "2",       // BĂ¡o giĂ¡ huá»·
        ["SOOCreated"] = "3",     // ÄĂ£ táº¡o phiáº¿u xuáº¥t (lá»‡nh xuáº¥t kho)
        ["SOIssued"] = "4",       // ÄĂ£ xuáº¥t
        ["SOAdjusted"] = "5",     // ÄĂ£ Ä‘iá»u chá»‰nh phiáº¿u xuáº¥t
        ["SORejected"] = "6",     // ÄĂ£ huá»· phiáº¿u xuáº¥t
    };


    // Ănh xáº¡ giĂ¡ trá»‹ port CÅ¨ â†’ tráº¡ng thĂ¡i nguá»“n, Ä‘á»ƒ dá»¯ liá»‡u Ä‘Ă£ táº¡o váº«n Ä‘á»c Ä‘Æ°á»£c.
    internal static readonly Dictionary<string, string> partQuoteLegacyStatusMap = new Dictionary<string, string>
    {
        ["Draft"] = "Created",
        ["Sent"] = "Created",       // nguá»“n khĂ´ng cĂ³ bÆ°á»›c "Ä‘Ă£ gá»­i" riĂªng
        ["Approved"] = "SOOCreated",
        ["Cancelled"] = "Rejected",
    };


    // ===== Tham sá»‘ cáº¥u hĂ¬nh dá»‹ch vá»¥ theo Ä‘áº¡i lĂ½ (DealerServiceOption â€” port 1:1 FrmDealerServiceOptional, TCMotor) =====
    // Catalog SerParamCode: 5 toggle auth + 6 giĂ¡ trá»‹ sá»‘ (profit rate / Ä‘Æ¡n giĂ¡ cĂ´ng).
    internal static readonly (string Code, string Label, string Type, string Default)[] DealerServiceOptCatalog = new (string Code, string Label, string Type, string Default)[]
    {
        ("IsHidenPhoneNumber", "áº¨n sá»‘ Ä‘iá»‡n thoáº¡i KH", "bool", "0"),
        ("IsAuthStockOut", "Duyá»‡t xuáº¥t kho phá»¥ tĂ¹ng", "bool", "0"),
        ("IsAuthInvoice", "Duyá»‡t hĂ³a Ä‘Æ¡n", "bool", "0"),
        ("IsAuthEditQuotation", "Duyá»‡t sá»­a bĂ¡o giĂ¡", "bool", "0"),
        ("IsAuthSO", "Duyá»‡t Ä‘Æ¡n dá»‹ch vá»¥ (SO)", "bool", "0"),
        ("PartProfitRate", "Tá»‰ suáº¥t lá»£i nhuáº­n phá»¥ tĂ¹ng (%)", "number", "0"),
        ("SerProfitRate", "Tá»‰ suáº¥t lá»£i nhuáº­n dá»‹ch vá»¥ (%)", "number", "0"),
        ("UnitPriceBDN", "ÄÆ¡n giĂ¡ cĂ´ng BDN", "number", "0"),
        ("UnitPriceSCC", "ÄÆ¡n giĂ¡ cĂ´ng SCC", "number", "0"),
        ("UnitPriceSCD", "ÄÆ¡n giĂ¡ cĂ´ng SCD", "number", "0"),
        ("UnitPriceSCS", "ÄÆ¡n giĂ¡ cĂ´ng SCS", "number", "0"),
        // đŸ”´ #337 DANH SĂCH MĂƒ Dáº¦U NHá»T â€” nguá»“n láº¥y tá»« web.config (`_strConfig_ListShellCode`) rá»“i tháº£
        //   tháº³ng vĂ o SQL: `smp.PartCode Not in @strListShellCode` / `in @strListShellCode`.
        //   MiniHTC khĂ´ng cĂ³ web.config theo Ä‘áº¡i lĂ½ â‡’ Ä‘Æ°a vĂ o chĂ­nh kho tham sá»‘ nĂ y (ngÄƒn cĂ¡ch báº±ng dáº¥u pháº©y).
        ("ListShellCode", "MĂ£ phá»¥ tĂ¹ng tĂ­nh lĂ  dáº§u nhá»›t (pháº©y ngÄƒn cĂ¡ch)", "text", ""),
    };


    // ===== Loáº¡i khĂ¡ch hĂ ng dá»‹ch vá»¥ (CustomerType â€” port 1:1 FrmCusTypeCreate/Search, TCMotor) =====
    internal static readonly string[] _cusPersonTypes = { "Personal", "Organization" };


    // ===== đŸ”´ Gá»  MAP VIN Tá»° Äá»˜NG â€” port job `AutoUnMapVin` (2010.HTC Refs/Jobs/DMS.Sale.MapVin.Job) =====
    // Luáº­t: láº¥y cĂ¡c thiáº¿t bá»‹ Ä‘ang map (MapStatus="1"), gá»i API GPS theo LĂ” 100 IMEI, thiáº¿t bá»‹ nĂ o API tráº£ vá»
    // **Address Rá»–NG** thĂ¬ coi lĂ  **Ä‘Ă£ bá»‹ thĂ¡o khá»i xe** â‡’ gá»¡ map. Má»—i lÆ°á»£t gá»¡ sinh 1 sá»‘ lĂ´ (GPSUnMapVINNo).
    // â ï¸ MiniHTC khĂ´ng gá»i API GPS tháº­t â‡’ nháº­n káº¿t quáº£ API qua payload; pháº§n "gá»i API" lĂ  Xáº¤P Xá»ˆ CĂ“ CHá»¦ ÄĂCH.
    internal const int GpsAutoUnmapPageSize = 100;   // nguá»“n chia lĂ´ Ä‘Ăºng 100 IMEI má»—i láº§n gá»i API


    // ===== Sá»‘ hiá»‡u hĂ³a Ä‘Æ¡n (InvoiceID â€” port 1:1 FrmInvoiceID_HTC/HTCLD/TCG, 2010.HTC/Admin/Product) =====
    internal static readonly string[] _invIdTypes = { "HTC", "HTCLD", "TCG" };


    /// <summary>
    /// Kiá»ƒm pháº§n Ä‘áº§u (header) cá»§a Ä‘iá»u khoáº£n thanh toĂ¡n â€” giá»¯ NGUYĂN VÄ‚N thá»© tá»± vĂ  cĂ¢u thĂ´ng bĂ¡o
    /// cá»§a btnSave_Click (FrmNew_Dieu_Khoan_ThanhToan), rá»“i tá»›i cĂ¡c luáº­t sá»‘ há»c cá»§a biz Mst_PaymentTerm_Create.
    /// </summary>
    internal static (string? ErrorCode, string? Message) ValidatePaymentTermHeader(PaymentTermDto dto)
    {
        if (dto.EffectiveDateFrom is null) return ("ErrHTC.Mst_PaymentTerm_Create_EffectiveDateFromIsEmpty", "ChÆ°a nháº­p NgĂ y XNÄH tá»«!");
        if (dto.EffectiveDateTo is null) return ("ErrHTC.Mst_PaymentTerm_Create_EffectiveDateToIsEmpty", "ChÆ°a nháº­p NgĂ y XNÄH Ä‘áº¿n!");
        if (dto.DepositPercent is null) return ("ErrHTC.Mst_PaymentTerm_Create_DepositPercentIsEmpty", "ChÆ°a nháº­p % Cá»c!");
        if (dto.GuaranteePercent is null) return ("ErrHTC.Mst_PaymentTerm_Create_GuaranteePercentIsEmpty", "ChÆ°a nháº­p % Báº£o lĂ£nh!");
        if (dto.GuaranteeDays is null) return ("ErrHTC.Mst_PaymentTerm_Create_GuaranteeDaysIsEmpty", "ChÆ°a nháº­p ChĂ­nh sĂ¡ch gia háº¡n thá»i gian BL (ngĂ y)!");
        if (dto.DepositDutyEndDays is null) return ("ErrHTC.Mst_PaymentTerm_Create_DepositDutyEndDaysIsEmpty", "ChÆ°a nháº­p Thá»i háº¡n TTC!");
        if (dto.GuaranteeEndDays is null) return ("ErrHTC.Mst_PaymentTerm_Create_GuaranteeEndDaysIsEmpty", "ChÆ°a nháº­p Thá»i háº¡n PHBL!");
        if (dto.DepositDealDateDays is null) return ("ErrHTC.Mst_PaymentTerm_Create_DepositDealDateDaysIsEmpty", "ChÆ°a nháº­p Thá»i háº¡n TTC theo NgĂ y bĂ¡o bĂ¡n!");

        // Biz: ngĂ y Ä‘áº¿n khĂ´ng Ä‘Æ°á»£c nhá» hÆ¡n ngĂ y tá»«.
        if (dto.EffectiveDateTo < dto.EffectiveDateFrom) return ("ErrHTC.Mst_PaymentTerm_Create_InvalidEffectiveDate", "NgĂ y XNÄH Ä‘áº¿n pháº£i >= NgĂ y XNÄH tá»«!");

        // Biz chá»‰ Ä‘Ă²i >= 0 cho Má»ŒI sá»‘ (khĂ´ng cĂ³ tráº§n 100 cho pháº§n trÄƒm).
        if (dto.DepositPercent < 0) return ("ErrHTC.Mst_PaymentTerm_Create_InvalidDepositPercent", "% Cá»c khĂ´ng há»£p lá»‡!");
        if (dto.GuaranteePercent < 0) return ("ErrHTC.Mst_PaymentTerm_Create_InvalidGuaranteePercent", "% Báº£o lĂ£nh khĂ´ng há»£p lá»‡!");
        if (dto.GuaranteeDays < 0) return ("ErrHTC.Mst_PaymentTerm_Create_InvalidGuaranteeDays", "ChĂ­nh sĂ¡ch gia háº¡n thá»i gian BL (ngĂ y) khĂ´ng há»£p lá»‡!");
        if (dto.DepositDutyEndDays < 0) return ("ErrHTC.Mst_PaymentTerm_Create_DepositDutyEndDaysInvalid", "Thá»i háº¡n TTC khĂ´ng há»£p lá»‡!");
        if (dto.GuaranteeEndDays < 0) return ("ErrHTC.Mst_PaymentTerm_Create_GuaranteeEndDaysInvalid", "Thá»i háº¡n PHBL khĂ´ng há»£p lá»‡!");
        if (dto.DepositDealDateDays < 0) return ("ErrHTC.Mst_PaymentTerm_Create_InvalidDepositDealDateDays", "Thá»i háº¡n TTC theo NgĂ y bĂ¡o bĂ¡n khĂ´ng há»£p lá»‡!");
        return (null, null);
    }


    /// <summary>Kiá»ƒm lÆ°á»›i model/quy cĂ¡ch: báº¯t buá»™c cĂ³ dĂ²ng, khĂ´ng trĂ¹ng Cáº¶P (model, quy cĂ¡ch).</summary>
    internal static (string? ErrorCode, string? Message) ValidatePaymentTermDetails(List<PaymentTermDetailDto>? details)
    {
        var lines = (details ?? new()).Where(d => !string.IsNullOrWhiteSpace(d.ModelCode)).ToList();
        // Biz: Mst_PaymentTerm_Create_TableDtlBlank; form: "LÆ°á»›i danh sĂ¡ch model khĂ´ng cĂ³ dá»¯ liá»‡u!".
        if (lines.Count == 0) return ("ErrHTC.Mst_PaymentTerm_Create_TableDtlBlank", "LÆ°á»›i danh sĂ¡ch model khĂ´ng cĂ³ dá»¯ liá»‡u!");
        var duplicated = lines
            .GroupBy(d => $"{d.ModelCode!.Trim().ToUpperInvariant()}|{(d.SpecCode ?? "").Trim().ToUpperInvariant()}")
            .FirstOrDefault(g => g.Count() > 1);
        if (duplicated is not null) return ("ErrHTC.Mst_PaymentTerm_Create_TableDtlDuplicate", $"Model/quy cĂ¡ch '{duplicated.Key}' bá»‹ trĂ¹ng!");
        return (null, null);
    }


    /// <summary>Ghi láº¡i toĂ n bá»™ lÆ°á»›i model/quy cĂ¡ch cá»§a má»™t Ä‘iá»u khoáº£n (thay tháº¿ trá»n, Ä‘Ăºng cĂ¡ch nguá»“n lÆ°u báº£ng chi tiáº¿t).</summary>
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


    // ===== Äá» nghá»‹ giao dá»‹ch ngĂ¢n hĂ ng (BankingTrans â€” port 1:1 FrmDeNghiGDNganHang, 2010.HTC/Sales/Payment) =====
    internal static readonly string[] _bankTransTypes = { "GNTT", "BLLC", "PHLC" };


    // Gá»­i Ä‘á» nghá»‹ sang ngĂ¢n hĂ ng (port 1:1 FrmQL_DeNghiGDNganHang btnSendToBank_Click / RQ_BankingTransactions_PushBank) â€” khĂ´ng yĂªu cáº§u tráº¡ng thĂ¡i, khá»›p gá»‘c.
    // ===== đŸ”´ NGĂ‚N HĂ€NG BĂO Káº¾T QUáº¢ Vá»€ â€” há»‡ `ERP.DMS.HTC.VPBank.WS` (CHá»ˆ cĂ³ trĂªn mĂ¡y 150) =====
    // TWIN: WS gá»i `HTVSalesBankTrans_BankTransactionUpdate_New20230710`, KHĂ”NG pháº£i báº£n tráº§n.
    // Port cÅ© má»›i cĂ³ chiá»u Äáº¨Y SANG ngĂ¢n hĂ ng (`/pushbank`); chiá»u **ngĂ¢n hĂ ng bĂ¡o vá»** thĂ¬ thiáº¿u háº³n.
    internal static readonly Dictionary<string, string> bkTransBankStatusNames = new Dictionary<string, string>
    {
        ["N"] = "ChÆ°a gá»­i",
        ["P"] = "Chá» ngĂ¢n hĂ ng xá»­ lĂ½",
        ["A0"] = "NgĂ¢n hĂ ng duyá»‡t má»©c 0",
        ["A1"] = "NgĂ¢n hĂ ng duyá»‡t má»©c 1",
        ["A2"] = "NgĂ¢n hĂ ng duyá»‡t má»©c 2",
        ["A3"] = "NgĂ¢n hĂ ng duyá»‡t má»©c 3",
        ["A4"] = "NgĂ¢n hĂ ng duyá»‡t má»©c 4",
        ["A5"] = "NgĂ¢n hĂ ng duyá»‡t má»©c 5",
        ["F"] = "HoĂ n táº¥t",
        ["C"] = "Huá»·",
        ["R"] = "Tá»« chá»‘i",
    };


    // ===== #139: 4 Há»Œ PHIáº¾U THANH TOĂN Dá»CH Vá»¤ THEO XE =====
    // Nguá»“n: DMS40/0.34.Contract.cs (csproj 125) â€” Pmt_Payment{GPS,AVN,Storage,PDI}_*.
    // đŸ”´ Cá»¥m CHá»ˆ cĂ³ á»Ÿ WS 64-bit (WS 32-bit khĂ´ng cĂ³ hĂ m nĂ o) â€” ca "chá»‰ 64-bit" thá»© SĂU.
    //
    // MĂ¡y tráº¡ng thĂ¡i BA TRá»¤C, Ä‘á»c tá»« chá»¯ kĂ½ `*_CheckDB` chá»© KHĂ”NG tá»« comment táº¡i chá»— gá»i
    // (comment á»Ÿ call-site GHI SAI thá»© tá»± tham sá»‘ â€” xem ghi chĂº cá»§a endpoint xoĂ¡ bĂªn dÆ°á»›i):
    //    Approve1            : Doc="P" , HTV="P", TCMS="P"  â†’ Doc="A1"
    //    Approve2            : Doc="A1", HTV="P", TCMS="P"  â†’ Doc="A2"
    //    Cancel              : Doc="P" , HTV="P", TCMS="P"  â†’ Doc="C"     (Ä‘Ă£ duyá»‡t 1 lĂ  KHĂ”NG huá»· Ä‘Æ°á»£c)
    //    TCMSApproveAndSign  : Doc="A2", HTV="P", TCMS="P"  â†’ TCMS="A"    (KHĂ”NG Ä‘á»•i Doc)
    //    HTVApproveAndSign   : Doc="A2", HTV="P", TCMS="A"  â†’ HTV="A" + Doc="F"
    // â‡’ TCMS luĂ´n kĂ½ TRÆ¯á»C HTV, vĂ  chá»‰ chá»¯ kĂ½ HTV má»›i Ä‘Ă³ng phiáº¿u.
    internal static string? PmtGuard(string doc, string htv, string tcms, string okDoc, string okHtv, string okTcms)   // #385 static: dĂ¹ng trong helper PmtPdi*
    {
        if (!okDoc.Split(',').Contains(doc)) return $"Tráº¡ng thĂ¡i phiáº¿u pháº£i thuá»™c ({okDoc}), hiá»‡n lĂ  \"{doc}\".";
        if (!okHtv.Split(',').Contains(htv)) return $"Tráº¡ng thĂ¡i kĂ½ HTV pháº£i thuá»™c ({okHtv}), hiá»‡n lĂ  \"{htv}\".";
        if (!okTcms.Split(',').Contains(tcms)) return $"Tráº¡ng thĂ¡i kĂ½ TCMS pháº£i thuá»™c ({okTcms}), hiá»‡n lĂ  \"{tcms}\".";
        return null;
    }


    // #387 Táº¡o phiáº¿u Pmt_PaymentGPS â€” cĂ´ng thá»©c theo `Pmt_PaymentGPS_Save` (TERP.BizHTC/DMS40/0.34.Contract.cs:19116):
    //   PlanCostGPSDate = DATEDIFF(day, CostGPSStartDate, CostGPSEndDate) + 1; ActualCostGPSDate = Plan âˆ’ cast(DeductDate as int) (nguá»“n KHĂ”NG káº¹p â‰¥ 0);
    //   AmountGPS = Actual Ă— PriceGPS; AmountTotal = Î£ AmountGPS; VAT = 0.1 (thuáº¿ suáº¥t). DeductDate < 0 â‡’ Pmt_PaymentGPS_Save_InvalidDeductDate.
    //   â›” Ná»¢: nguá»“n tá»± láº¥y CostGPSStart/End tá»« ngĂ y map GPS/giao xe vĂ  PriceGPS/ContractGPS tá»« Mst_UnitPriceGPS theo EffStartDate â€” á»Ÿ Ä‘Ă¢y client gá»­i.
    internal static async Task<IResult> PmtGpsCreate(AppDbContext db, Guid orgId, string who, string? month, decimal vat, List<PmtGpsDtlDto> rows)
    {
        if (rows.Count == 0) return Results.BadRequest(new { error = "KhĂ´ng cĂ³ dá»¯ liá»‡u" });
        foreach (var r in rows)
        {
            if (r.CostGPSStartDate is null || r.CostGPSEndDate is null) return Results.BadRequest(new { error = $"Thiáº¿u ngĂ y báº¯t Ä‘áº§u/káº¿t thĂºc tĂ­nh phĂ­ â€” VIN {r.VIN}." });
            if (r.CostGPSEndDate < r.CostGPSStartDate) return Results.BadRequest(new { error = "NgĂ y káº¿t thĂºc tĂ­nh phĂ­ pháº£i lá»›n hÆ¡n hoáº·c báº±ng ngĂ y báº¯t Ä‘áº§u!", code = "Pmt_PaymentGPS_Save_InvalidCostGPSDate" });
            // #423 `Pmt_PaymentGPS_SaveX` (0.34.Contract.cs:19255) â€” theo Ä‘Ăºng thá»© tá»± tá»«ng VIN: VIN Ä‘Ă£ á»Ÿ phiáº¿u GPS KHĂC cĂ²n hiá»‡u lá»±c
            //   (dĂ²ng âˆ‰ R/C & phiáº¿u âˆ‰ R/C) â‡’ mĂ£ nguá»“n copy-paste `Pmt_PaymentAVN_Save_InvalidVin`; Car_VIN â‹ˆ Car_Car pháº£i cĂ³ (láº¥y CarId â€” nguá»“n
            //   Rows[0] vÄƒng) â‡’ 400; PriceGPS < 0 â‡’ _InvalidPriceGPS; DeductDate < 0 â‡’ _InvalidDeductDate.
            //   â ï¸ Káº¿t luáº­n #387 "Save tá»± suy ngĂ y tĂ­nh phĂ­ / giĂ¡ GPS" lĂ  SAI: CostGPSStart/End, DeductDate, PriceGPS do CLIENT gá»­i; server chá»‰
            //   kiá»ƒm + tĂ­nh Plan/Actual/Amount; GPSID/GPSStartDate/RetailDate/ContractGPS bá»‹ gĂ¡n NULL (bá» giĂ¡ trá»‹ client).
            var vinG = r.VIN.Trim().ToUpperInvariant();
            var busyG = await (from d in db.PmtPaymentGpsDetails
                               join p in db.PmtPaymentGpses on new { d.OrgId, d.PaymentGPSNo } equals new { p.OrgId, p.PaymentGPSNo }
                               where d.OrgId == orgId && d.VIN == vinG && d.PaymentGPSDtlStatus != "R" && d.PaymentGPSDtlStatus != "C" && p.PaymentGPSStatus != "R" && p.PaymentGPSStatus != "C"
                               select new { d.PaymentGPSNo, p.PaymentGPSStatus }).FirstOrDefaultAsync();
            if (busyG is not null) return Results.BadRequest(new { error = $"VIN {vinG} Ä‘Ă£ thuá»™c phiáº¿u thanh toĂ¡n GPS {busyG.PaymentGPSNo} ({busyG.PaymentGPSStatus}).", code = "Pmt_PaymentAVN_Save_InvalidVin", vin = vinG, busyG.PaymentGPSNo });
            if (!await db.CarVinMasters.AnyAsync(x => x.OrgId == orgId && x.VIN == vinG && x.CarId != null && x.CarId != ""))
                return Results.BadRequest(new { error = $"VIN {vinG} khĂ´ng tá»“n táº¡i hoáº·c chÆ°a cĂ³ xe (Car_Car).", code = "Pmt_PaymentGPS_Save", vin = vinG });
            if (r.PriceGPS < 0) return Results.BadRequest(new { error = "GiĂ¡ GPS pháº£i lá»›n hÆ¡n hoáº·c báº±ng 0", code = "Pmt_PaymentGPS_Save_InvalidPriceGPS", vin = vinG });
            if ((r.DeductDate ?? 0) < 0) return Results.BadRequest(new { error = "NgĂ y kháº¥u trá»« pháº£i lá»›n hÆ¡n hoáº·c báº±ng 0", code = "Pmt_PaymentGPS_Save_InvalidDeductDate" });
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
                PriceGPS = r.PriceGPS, AmountGPS = amount, ContractGPS = null, PaymentGPSDtlStatus = "P",   // #423 nguá»“n gĂ¡n NULL
                LogLUDateTime = now, LogLUBy = who });
        }
        h.AmountTotal = total;
        await db.SaveChangesAsync();
        var vatAmt = Math.Round(total * h.VAT, 0);
        // PmtNo/TotalWithoutVAT/AmountVAT/TotalAfterVAT: hĂ¬nh JSON cÅ© cá»§a bĂ­ danh /api/gpspayments.
        return Results.Ok(new { h.PaymentGPSNo, h.PmtMonth, h.AmountTotal, h.VAT, status = h.PaymentGPSStatus, cars = rows.Count,
            PmtNo = h.PaymentGPSNo, TotalWithoutVAT = total, AmountVAT = vatAmt, TotalAfterVAT = total + vatAmt });
    }


    // #384 Táº¡o phiáº¿u Pmt_PaymentAVN â€” guard theo btnSave FrmTaoThanhToanAVN (Ä‘Ăºng THá»¨ Tá»° + nguyĂªn vÄƒn): lÆ°á»›i rá»—ng â‡’ "KhĂ´ng cĂ³ dá»¯ liá»‡u";
    //   chÆ°a chá»n thĂ¡ng â‡’ "ChÆ°a chá»n thĂ¡ng thanh toĂ¡n"; thĂ¡ng lÆ°u theo deMonth.EditMask "yyyy-MM". ÄÆ¡n giĂ¡ Ă¢m bá»‹ cháº·n (giá»¯ luáº­t báº£n port cÅ©).
    internal static async Task<IResult> PmtAvnCreate(AppDbContext db, Guid orgId, string who, string? month, List<PmtAvnDtlDto> rows)
    {
        if (rows.Count == 0) return Results.BadRequest(new { error = "KhĂ´ng cĂ³ dá»¯ liá»‡u" });
        if (string.IsNullOrWhiteSpace(month)) return Results.BadRequest(new { error = "ChÆ°a chá»n thĂ¡ng thanh toĂ¡n" });
        if (!DateTime.TryParse(month.Trim().Length == 7 ? month.Trim() + "-01" : month.Trim(), out var monthDate))
            return Results.BadRequest(new { error = "ThĂ¡ng thanh toĂ¡n khĂ´ng há»£p lá»‡ (yyyy-MM)." });
        // #422 Äá»NH GIĂ PHĂA SERVER = `Pmt_PaymentAVN_SaveX_20210811` (DMS40/0.34.Contract.cs:22878; WS Pmt_PaymentAVN_Save): client CHá»ˆ
        //   gá»­i VIN; má»—i VIN theo thá»© tá»±: (1) Ä‘Ă£ náº±m trong phiáº¿u khĂ¡c cĂ²n hiá»‡u lá»±c (dĂ²ng âˆ‰ R/C VĂ€ phiáº¿u âˆ‰ R/C) â‡’ Pmt_PaymentAVN_Save_InvalidVin;
        //   (2) Car_VIN khĂ´ng cĂ³ â‡’ _InvalidVIN; (3) Ä‘Æ¡n giĂ¡ = Mst_UnitPriceAVN theo AVNCode cá»§a xe, EffDateTime â‰¤ AVNDate, má»›i nháº¥t (KHĂ”NG lá»c
        //   FlagActive â€” dĂ²ng nguá»“n Ä‘Ă£ comment) â‡’ khĂ´ng cĂ³ â‡’ _InvalidAVNCode. DĂ²ng nháº­n EngineNo/StoreDate(InStorageDate)/SerialNo/AVNDate/AVNCode
        //   tá»« xe, UnitPriceAVN tá»« báº£ng giĂ¡, FlagPmtAVN = 0, tráº¡ng thĂ¡i P; AmountTotal = Î£ UnitPriceAVN.
        //   MiniHTC: EngineNo/StoreDate/SerialNo á»Ÿ CarVinMaster, AVNCode/AVNDate á»Ÿ VinPacking (FrmUpdateCVActualSpec â€” song sinh cá»™t Car_VIN).
        //   GiĂ¡ client gá»­i lĂªn Bá» Bá» QUA (guard "GiĂ¡ trá»‹ pháº£i â‰¥ 0" cá»§a port cÅ© khĂ´ng cĂ²n Ă½ nghÄ©a).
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
            if (b is not null) return Results.BadRequest(new { error = $"VIN {vin} Ä‘Ă£ thuá»™c phiáº¿u thanh toĂ¡n AVN {b.PaymentAVNNo} ({b.PaymentAVNStatus}).", code = "Pmt_PaymentAVN_Save_InvalidVin", vin, b.PaymentAVNNo });
            var cv = cars.FirstOrDefault(x => x.VIN == vin);
            if (cv is null) return Results.BadRequest(new { error = $"VIN {vin} khĂ´ng tá»“n táº¡i.", code = "Pmt_PaymentAVN_Save_InvalidVIN", vin });
            var pk = packs.FirstOrDefault(x => x.Vin == vin);
            var price = pk?.AVNCode is { } ac && pk.AVNDate is { } ad
                ? prices.Where(x => x.AVNCode == ac && x.EffDateTime <= ad).OrderByDescending(x => x.EffDateTime).FirstOrDefault() : null;
            if (price is null) return Results.BadRequest(new { error = $"VIN {vin}: khĂ´ng tĂ¬m tháº¥y Ä‘Æ¡n giĂ¡ AVN cho mĂ£ {pk?.AVNCode}.", code = "Pmt_PaymentAVN_Save_InvalidAVNCode", vin, AVNCode = pk?.AVNCode });
            dtls.Add(new PmtPaymentAvnDetail { OrgId = orgId, PaymentAVNNo = no, VIN = vin, EngineNo = cv.EngineNo, InStorageDate = cv.StoreDate, AVNDate = pk!.AVNDate,
                SerialNo = cv.SerialNo, AVNCode = pk.AVNCode, UnitPriceAVN = price.UnitPriceAVN, FlagPmtAVN = "0", PaymentAVNDtlStatus = "P", LogLUDateTime = now, LogLUBy = who });
        }
        var h = new PmtPaymentAvn { OrgId = orgId, PaymentAVNNo = no, PmtMonth = monthDate.ToString("yyyy-MM"), CreateDateTime = now, CreateBy = who,
            AmountTotal = dtls.Sum(x => x.UnitPriceAVN), PaymentAVNStatus = "P",
            HTVSignStatus = "P", TCMSSignStatus = "P", LogLUDateTime = now, LogLUBy = who };
        db.PmtPaymentAvns.Add(h);
        db.PmtPaymentAvnDetails.AddRange(dtls);
        await db.SaveChangesAsync();
        // PmtNo/TotalAmount: hĂ¬nh JSON cÅ© cá»§a /api/avnpayments (bĂ­ danh).
        return Results.Ok(new { h.PaymentAVNNo, PmtNo = h.PaymentAVNNo, h.PmtMonth, h.AmountTotal, TotalAmount = h.AmountTotal, status = h.PaymentAVNStatus, cars = rows.Count });
    }


    // #386 Táº¡o phiáº¿u Pmt_PaymentStorage (nguá»“n: JOB Job_Pmt_PaymentStorage_Create :26054 â€” thuáº­t toĂ¡n sinh chÆ°a port; Ä‘Ă¢y lĂ  lá»‘i vĂ o tay).
    //   NhÆ° job + UpdateMulti: TotalAmount(dĂ²ng) = CostCoat + CostStorage (ÄĂƒ gá»“m VAT); AmountTotal = Î£ dĂ²ng; VAT = 0.1 lĂ  THUáº¾ SUáº¤T (literal '0.1').
    internal static async Task<IResult> PmtStorageCreate(AppDbContext db, Guid orgId, string who, string? month, decimal vat, List<PmtStorageDtlDto> rows)
    {
        if (rows.Count == 0) return Results.BadRequest(new { error = "KhĂ´ng cĂ³ dá»¯ liá»‡u" });
        if (rows.Any(r => r.CostCoat < 0)) return Results.BadRequest(new { error = "PhĂ­ che phá»§ khĂ´ng há»£p lá»‡ (< 0).", code = "Pmt_PaymentStorage_UpdateMulti_InvalidCostCoat" });
        if (rows.Any(r => r.CostStorage < 0)) return Results.BadRequest(new { error = "PhĂ­ lÆ°u kho khĂ´ng há»£p lá»‡ (< 0).", code = "Pmt_PaymentStorage_UpdateMulti_InvalidCostStorage" });
        var now = DateTime.Now;
        var no = "PSTO" + now.ToString("yyMMddHHmmss");
        var h = new PmtPaymentStorage { OrgId = orgId, PaymentStorageNo = no, PmtMonth = month, CreateDateTime = now,
            CreateBy = who, VAT = vat == 0 ? 0.1m : vat,   // nguá»“n ghi tháº³ng literal '0.1' khi JOB táº¡o phiáº¿u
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
        // PmtNo/TotalBeforeVAT/VatAmount: hĂ¬nh JSON cÅ© cá»§a bĂ­ danh /api/storagepayments (trÆ°á»›c VAT = AmountTotal/1.1 nhÆ° bĂ¡o cĂ¡o nguá»“n :27409).
        return Results.Ok(new { h.PaymentStorageNo, h.PmtMonth, h.AmountTotal, h.VAT, status = h.PaymentStorageStatus, cars = rows.Count,
            PmtNo = h.PaymentStorageNo, TotalBeforeVAT = before, VatAmount = h.AmountTotal - before });
    }


    // #386 `Pmt_PaymentStorage_UpdateMulti`: Pmt_PaymentStorage_CheckDB(tá»“n táº¡i, Confirm=P, HTVSign=P, TCMSSign=P); má»—i dĂ²ng CostCoat â‰¥ 0, CostStorage â‰¥ 0;
    //   TotalAmount(dĂ²ng) = CostCoat + CostStorage; UPDATE dĂ²ng theo (PaymentStorageNo, VIN) gá»“m Remark + LogLU*; header AmountTotal = Î£ TotalAmount + LogLU*.
    //   đŸ”´ Lá»–I NGUá»’N: #tblSum_Temp JOIN chi tiáº¿t vá»›i #input CHá»ˆ theo PaymentStorageNo â‡’ má»—i dĂ²ng chi tiáº¿t bá»‹ cá»™ng N láº§n (N = sá»‘ dĂ²ng gá»­i lĂªn);
    //      thĂªm CAST AS BIGINT cáº¯t pháº§n láº» tá»«ng dĂ²ng. Port theo Ă Äá»NH: AmountTotal = Î£ TotalAmount má»i dĂ²ng cá»§a phiáº¿u.
    internal static async Task<IResult> PmtStorageUpdate(AppDbContext db, Guid orgId, string who, string no, List<StoragePaymentEditLineDto> rows)
    {
        no = no.Trim().ToUpperInvariant();
        var h = await db.PmtPaymentStorages.FirstOrDefaultAsync(x => x.OrgId == orgId && x.PaymentStorageNo == no);
        if (h is null) return Results.NotFound(new { no });
        var err = PmtGuard(h.PaymentStorageStatus, h.HTVSignStatus, h.TCMSSignStatus, "P", "P", "P");
        if (err is not null) return Results.BadRequest(new { error = err });
        foreach (var r in rows)
        {
            if (r.CostCoat < 0) return Results.BadRequest(new { error = $"PhĂ­ che phá»§ khĂ´ng há»£p lá»‡ (< 0) â€” VIN {r.Vin}.", code = "Pmt_PaymentStorage_UpdateMulti_InvalidCostCoat" });
            if (r.CostStorage < 0) return Results.BadRequest(new { error = $"PhĂ­ lÆ°u kho khĂ´ng há»£p lá»‡ (< 0) â€” VIN {r.Vin}.", code = "Pmt_PaymentStorage_UpdateMulti_InvalidCostStorage" });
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


    // #385 Táº¡o phiáº¿u Pmt_PaymentPDI (nguá»“n sinh báº±ng JOB Job_Pmt_PaymentPDI_Create â€” chÆ°a port; Ä‘Ă¢y lĂ  lá»‘i vĂ o tay).
    //   Tiá»n theo cĂ´ng thá»©c biz UpdateMulti: TotalAmount = Î£(CostInCheck + CostOutCheck) (TRÆ¯á»C VAT), AmountVAT = Î£Ă—0.1, sau VAT = Î£Ă—1.1.
    internal static async Task<IResult> PmtPdiCreate(AppDbContext db, Guid orgId, string who, string? month, List<PmtPdiDtlDto> rows)
    {
        if (rows.Count == 0) return Results.BadRequest(new { error = "KhĂ´ng cĂ³ dá»¯ liá»‡u" });
        if (rows.Any(r => r.CostInCheck < 0)) return Results.BadRequest(new { error = "PhĂ­ kiá»ƒm tra Ä‘áº§u vĂ o khĂ´ng há»£p lá»‡ (< 0).", code = "Pmt_PaymentPDI_UpdateMulti_InvalidCostInCheck" });
        if (rows.Any(r => r.CostOutCheck < 0)) return Results.BadRequest(new { error = "PhĂ­ kiá»ƒm tra Ä‘áº§u ra khĂ´ng há»£p lá»‡ (< 0).", code = "Pmt_PaymentPDI_UpdateMulti_InvalidCostOutCheck" });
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
        // PmtNo/TotalBeforeVAT/VatAmount/AmountTotal: hĂ¬nh JSON cÅ© cá»§a bĂ­ danh /api/pdifeepayments.
        return Results.Ok(new { h.PmtPDINo, h.PmtMonth, h.TotalAmount, h.AmountVAT, h.TotalAmountAfterVAT, status = h.PmtPDIStatus, cars = rows.Count,
            PmtNo = h.PmtPDINo, TotalBeforeVAT = h.TotalAmount, VatAmount = h.AmountVAT, AmountTotal = h.TotalAmountAfterVAT });
    }


    // #385 `Pmt_PaymentPDI_UpdateMulti`: Pmt_PaymentPDI_CheckDB(tá»“n táº¡i, PmtPDIStatus=P, HTVSign=P, TCMSSign=P); má»—i dĂ²ng CostInCheck â‰¥ 0,
    //   CostOutCheck â‰¥ 0 (đŸ”´ Lá»–I NGUá»’N :30609 kiá»ƒm láº¡i dblCostInCheck thay vĂ¬ dblCostOutCheck â‡’ guard Ä‘áº§u ra khĂ´ng bao giá» báº¯n â€” port theo Ă Äá»NH);
    //   UPDATE dĂ²ng theo (PmtPDINo, VIN) + LogLU*; header tĂ­nh láº¡i TotalAmount=Î£, AmountVAT=Î£Ă—0.1, TotalAmountAfterVAT=Î£Ă—1.1, LU*/LogLU*.
    internal static async Task<IResult> PmtPdiUpdate(AppDbContext db, Guid orgId, string who, string no, List<PdiFeePaymentEditLineDto> rows)
    {
        no = no.Trim().ToUpperInvariant();
        var h = await db.PmtPaymentPdis.FirstOrDefaultAsync(x => x.OrgId == orgId && x.PmtPDINo == no);
        if (h is null) return Results.NotFound(new { no });
        var err = PmtGuard(h.PmtPDIStatus, h.HTVSignStatus, h.TCMSSignStatus, "P", "P", "P");
        if (err is not null) return Results.BadRequest(new { error = err });
        foreach (var r in rows)
        {
            if (r.CostInCheck < 0) return Results.BadRequest(new { error = $"PhĂ­ kiá»ƒm tra Ä‘áº§u vĂ o khĂ´ng há»£p lá»‡ (< 0) â€” VIN {r.Vin}.", code = "Pmt_PaymentPDI_UpdateMulti_InvalidCostInCheck" });
            if (r.CostOutCheck < 0) return Results.BadRequest(new { error = $"PhĂ­ kiá»ƒm tra Ä‘áº§u ra khĂ´ng há»£p lá»‡ (< 0) â€” VIN {r.Vin}.", code = "Pmt_PaymentPDI_UpdateMulti_InvalidCostOutCheck" });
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
            // #391 FrmSuaThanhToanPDI (load lÆ°á»›i): StoreDate rá»—ng â‡’ CostInCheck = "0" trÆ°á»›c khi ngÆ°á»i dĂ¹ng sá»­a/gá»­i â‡’ dĂ²ng chÆ°a nháº­p kho khĂ´ng tĂ­nh phĂ­ kiá»ƒm tra vĂ o.
            //   DeliveryOutDate rá»—ng (DLVSTARTDATE) â‡’ CostOutCheck = 0 (FrmSuaThanhToanPDI.cs:70-73 & DbDefine.cs:5593).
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
            debtNote = "ÄĂƒ TRáº¢ Ná»¢ 1:1 theo FrmSuaThanhToanPDI.cs:54,70-73 & DbDefine.cs:5593: khi DeliveryOutDate/DlvStartDate rá»—ng thĂ¬ CostOutCheck = 0; bá»• sung Ä‘áº§y Ä‘á»§ DeliveryOutDate, ModelCode, SpecCode, TotalPrice, EngineNo cho PmtPaymentPdiDetail theo Â§12." });
    }


    // ===== #B03 BĂO CĂO XE NHáº¬P KHO VĂ€ Láº®P GPS (port 1:1 FrmRptXeNhapKhoVaLapGPS, 2010.HTC/StoFGPS) =====
    // Trace twin LIVE: btnSearch_Click â†’ `ReportStoFGPSService.Rpt_CarInStoAndMapGPS` (:364) ráº½ theo `checkWH`:
    //   false â†’ WS `Rpt_CarInStoAndMapGPS` (WSHTC.asmx.cs:45569) â†’ `_biz.Rpt_CarInStoAndMapGPS_New20181115`
    //           (BizHTC.ZTempGPS.cs:9198, `_dbMain`)
    //   true  â†’ WS `Rpt_CarInStoAndMapGPS_WH` (:69653) â†’ `..._WH_New20181119` (Biz.HTC.WH.cs:150689, `_dbWH`)
    //   Hai hĂ m CĂ™NG THUáº¬T TOĂN, chá»‰ khĂ¡c DB Ä‘Ă­ch.
    // đŸ”´ BĂ¡o cĂ¡o nĂ y KHĂ”NG cháº¡y Ä‘Æ°á»£c chá»‰ báº±ng dá»¯ liá»‡u DMS: giá»¯a hai bÆ°á»›c SQL nguá»“n **gá»i web-service NHĂ€ MĂY**
    //    `WSNM.WS.MMS_Rpt_CarInStoAndMapGPS(...)` Ä‘á»ƒ láº¥y báº£ng (VIN, VINReal, GPSNo) rá»“i má»›i ghĂ©p ra káº¿t quáº£.
    //    MiniHTC khĂ´ng cĂ³ Ä‘Æ°á»ng tá»›i MMS â‡’ tĂ¡ch lĂ m HAI bÆ°á»›c nhÆ° luá»“ng auto-unmap GPS Ä‘Ă£ lĂ m:
    //      B1 GET  â€¦/mms-payload  â†’ tráº£ Ä‘Ăºng `#tbl_Return` Ä‘á»ƒ Ä‘em gá»i MMS
    //      B2 POST â€¦              â†’ nháº­n káº¿t quáº£ MMS (body) vĂ  ghĂ©p ra bĂ¡o cĂ¡o
    //    ÄĂ¢y lĂ  Xáº¤P Xá»ˆ CĂ“ NHĂƒN á»Ÿ táº§ng váº­n chuyá»ƒn, **thuáº­t toĂ¡n ghĂ©p giá»¯ nguyĂªn 1:1**.
    internal static (DateTime from, DateTime to, string? err) RptCarInStoRange(DateTime? finishFrom, DateTime? finishTo)
    {
        // Form cháº·n rá»—ng: "ChÆ°a chá»n Thá»i gian nháº­p kho!" (FrmRptXeNhapKhoVaLapGPS.cs:95-99)
        if (finishFrom is null) return (default, default, "ChÆ°a chá»n Thá»i gian nháº­p kho!");
        // `deFinishDTimeFrom.Properties.MinValue = new DateTime(2018, 10, 1)` (:52) â€” biĂªn cá»©ng cá»§a mĂ n.
        if (finishFrom.Value < new DateTime(2018, 10, 1)) return (default, default, "Thá»i gian nháº­p kho pháº£i tá»« 01/10/2018 trá»Ÿ Ä‘i.");
        // To rá»—ng â‡’ nguá»“n láº¥y giá» SERVER hiá»‡n táº¡i (:103-105), khĂ´ng pháº£i cuá»‘i ngĂ y.
        return (finishFrom.Value, finishTo ?? DateTime.Now, null);
    }



    // đŸ”´ Port cá»§a `myCommon_CheckRptPrincipleContract` (2193..2290, md5 `3eed01b4b70ff8d3c23db91a468766de`).
    // Nguá»“n so báº±ng `<danh sĂ¡ch>.Contains(<giĂ¡ trá»‹ DB>)` â€” SO CHUá»–I CON. Port dĂ¹ng SO KHá»P CHĂNH XĂC,
    // cá»‘ Ă½ KHĂ”NG tĂ¡i táº¡o lá»— há»•ng bá»-bÆ°á»›c-kĂ½ (xem ghi chĂº #B343). MĂ£ lá»—i giá»¯ nguyĂªn tĂªn nguá»“n.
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



    // đŸ”´đŸ”´đŸ”´ Port 1:1 nhĂ¡nh `case` `DutyDays_Range` cá»§a `RptStatistic_HTC_CarDocReq_WH_New20181119`
    // **Ká»‚ Cáº¢ BUG**: dĂ²ng `--  when (DutyDays <=0) then N'  < 0'` **bá»‹ comment á»Ÿ nguá»“n**, nĂªn sá»‘ ngĂ y
    // **Ă¢m hoáº·c báº±ng 0** (há»“ sÆ¡ giao **trÆ°á»›c** háº¡n) vĂ  **NULL** Ä‘á»u rÆ¡i vĂ o nhĂ¡nh `else '00-02'` â€”
    // má»™t nhĂ³m **CĂ“ THáº¬T** cá»§a bĂ¡o cĂ¡o. Giá»¯ nguyĂªn hĂ¬nh dáº¡ng Ä‘á»ƒ khĂ´ng lĂ m lá»‡ch sá»‘ so vá»›i há»‡ Ä‘ang cháº¡y;
    // Ä‘Ă£ ghi rĂµ á»Ÿ `elseBranchNote`. **KHĂ”NG tá»± vĂ¡.**
    internal static string DutyDaysRangeAsSource(int? dutyDays)
    {
        if (dutyDays is int d)
        {
            if (d > 0 && d <= 2) return " 00-02";
            if (d >= 3 && d <= 6) return "03-06";
            if (d >= 7 && d <= 15) return "07-15";
            if (d >= 16 && d <= 30) return "16-30";
            if (d > 30) return "TrĂªn 30";
        }
        return "00-02";      // đŸ”´ else cá»§a nguá»“n â€” gom cáº£ NULL láº«n d <= 0
    }


    // #B346 â€” RptSQLQuery.cs: RefDate <= @strTDate => DlvImmediate; @strTDate < RefDate < @strTDate_Next1Week
    // => DlvThisWeek; @strTDate_Next1Week <= RefDate < @strTDate_Next2Week => DlvNextWeek; else => DlvOverNextWeek.
    internal static string DeliveryRangeTypeOf(DateTime refDate, DateTime tDate, DateTime next1Week, DateTime next2Week)
    {
        if (refDate <= tDate) return "DlvImmediate";
        if (tDate < refDate && refDate < next1Week) return "DlvThisWeek";
        if (next1Week <= refDate && refDate < next2Week) return "DlvNextWeek";
        return "DlvOverNextWeek";
    }

    // ===== #B368/#B369 THá» PHáº¦N NGĂ‚N HĂ€NG â€” Cáº¶P SINH ÄĂ”I Báº¢O LĂƒNH / CHO VAY
    //       (`Rpt_PmtGuaranteeBankMarketSum_01_WH` / `Rpt_PmtPaymentLoanBankMarketSum_01_WH`,
    //        `TERP.BizHTC/BizHTC.Report.cs`) =====
    // **3B khá»›p cáº£ 2 mĂ¡y â€” `BizHTC.Report.cs` KHĂ”NG lá»‡ch offset (39863 dĂ²ng cáº£ 2 mĂ¡y), 4 md5**:
    //   `â€¦Guaranteeâ€¦_01X`   `28164,28471` â‡’ **`0f3d5e5d1df178f8e20082b463452e96`**
    //   `â€¦Guaranteeâ€¦_01_WH` `28620,28768` â‡’ **`e8054f300b956f8a01cac83e8e5a9bf5`**
    //   `â€¦PaymentLoanâ€¦_01X` `28769,29076` â‡’ **`9e7c1dff03627ec44fcb28aaa9fe51f2`**
    //   `â€¦PaymentLoanâ€¦_01_WH` `29222,29367` â‡’ **`f0c13f3fdb2b9422c3a3f46cb98b9819`**
    //
    // đŸ”´đŸ”´đŸ”´ **TRá»¤C PHáº M VI THá»¨ SĂU: `Mst_Bank.BankBUPattern` â€” PHáº M VI THEO NGĂ‚N HĂ€NG**.
    //   Sau `BUPattern` (Ä‘áº¡i lĂ½), `DealerCode` (#B335), che cá»™t `IsHTCDirect` (#B354),
    //   `MBBankBUPattern` (#B359) vĂ  `ViewAbility_Get` theo nhĂ  phĂ¢n phá»‘i (#B361) â€” Ä‘Ă¢y lĂ  **trá»¥c thá»© SĂU**.
    //   â ï¸ **VĂ  nĂ³ KHĂ”NG bá»‹ táº¯t** (khĂ¡c #B359/#B361): dĂ²ng param-runtime
    //     `--and (@strBankBUPattern is null or mb.BankBUCode like @strBankBUPattern)` **bá»‹ comment**,
    //   nhÆ°ng pháº¡m vi Ä‘Æ°á»£c **dá»±ng láº¡i báº±ng cĂ¡ch khĂ¡c** â€” ghĂ©p chuá»—i thá»§ cĂ´ng tá»« DB:
    //     `zzzzClauseWhere_strBankBUPatternConditionList += "mb.BankBUCode like '" + â€¦` (ná»‘i báº±ng `" or "`)
    //   â‡’ **Bá»™ lá»c VáºªN CĂ“ HIá»†U Lá»°C**; chá»‰ Ä‘á»•i tá»« **param runtime** sang **nÆ°á»›ng chuá»—i**.
    //   đŸ“Œ BĂ i há»c cho quy trĂ¬nh: tháº¥y dĂ²ng pháº¡m vi bá»‹ comment **chÆ°a Ä‘á»§** Ä‘á»ƒ káº¿t luáº­n lĂ  lá»— â€”
    //     pháº£i tĂ¬m xem **cĂ³ báº£n dá»±ng láº¡i báº±ng chuá»—i á»Ÿ chá»— khĂ¡c** khĂ´ng.
    //
    // đŸ”´đŸ”´đŸ”´ **BUG THáº¬T â€” Dáº¤U NHĂY ÄĂ“NG Bá» ÄÆ¯A VĂ€O TRONG Lá»œI Gá»ŒI Bá»˜ CHUáº¨N HOĂ** (á»Ÿ **Cáº¢ HAI** báº£n, má»—i báº£n
    //        **2 chá»—** â‡’ tá»•ng **4 chá»—**, chá»©ng tá» **Ä‘Ă£ Ä‘Æ°á»£c chĂ©p**, khĂ´ng pháº£i gĂµ nháº§m má»™t láº§n):
    //     `â€¦ + TUtils.CUtils.StandardizeParam(dtDB_Mst_Bank.Rows[i]["BankBUPattern"] **+ "'"**);`
    //   Dáº¥u `'` **Ä‘Ă³ng chuá»—i SQL** náº±m **BĂN TRONG** `StandardizeParam(...)`. ÄĂºng pháº£i lĂ 
    //     `â€¦ + StandardizeParam(row["BankBUPattern"]) + "'";`
    //   â‡’ Náº¿u `StandardizeParam` **escape / nhĂ¢n Ä‘Ă´i dáº¥u nhĂ¡y** (Ä‘Ăºng viá»‡c cá»§a má»™t bá»™ chuáº©n hoĂ¡ chá»‘ng
    //     injection) thĂ¬ **nhĂ¡y Ä‘Ă³ng bá»‹ biáº¿n dáº¡ng â‡’ vá»¡ cĂº phĂ¡p SQL â‡’ bĂ¡o cĂ¡o lá»—i**. Náº¿u nĂ³ **khĂ´ng** Ä‘á»¥ng
    //     tá»›i dáº¥u nhĂ¡y thĂ¬ cĂ¢u cháº¡y Ä‘Ăºng â€” nhÆ°ng khi Ä‘Ă³ **bá»™ chuáº©n hoĂ¡ khĂ´ng báº£o vá»‡ gĂ¬ cáº£**.
    //   â‡’ **Hai kháº£ nÄƒng, cáº£ hai Ä‘á»u sai**: hoáº·c vá»¡ cĂº phĂ¡p, hoáº·c máº¥t tĂ¡c dá»¥ng báº£o vá»‡. **KHĂ”NG tá»± vĂ¡.**
    //
    // âœ…âœ… **Äá»I CHá»¨NG Tá»T NHáº¤T CHO Há»Œ `[BAKE-PARAM-MIX]`**: ngay trong **cĂ¹ng cĂ¢u SQL** nĂ y, bá»‘n bá»™ lá»c
    //   khĂ¡c láº¡i lĂ m **ÄĂNG CĂCH** â€” optional filter báº±ng **param runtime tháº­t**:
    //     `and (@strDateOpenFrom is null or t.DateOpen >= @strDateOpenFrom)`
    //     `and (@strDateOpenTo   is null or t.DateOpen <= @strDateOpenTo)`
    //     `and (@strGuaranteeType is null or t.GuaranteeType like @strGuaranteeType)`
    //     `and (@strFlagisHTC   is null or cc.FlagisHTC = @strFlagisHTC)`
    //   â‡’ So tháº³ng vá»›i #B365 (`and (N'@x' = '' or cá»™t = '@x')` â€” **nÆ°á»›ng**): **cĂ¹ng há»‡, cĂ¹ng má»¥c Ä‘Ă­ch, hai
    //     cĂ¡ch viáº¿t**; báº£n á»Ÿ Ä‘Ă¢y lĂ  báº£n Ä‘Ăºng. â‡’ Khi Ä‘á» xuáº¥t sá»­a #B365, **Ä‘Ă£ cĂ³ sáºµn khuĂ´n máº«u trong chĂ­nh
    //     mĂ£ nguá»“n nĂ y**, khĂ´ng cáº§n phĂ¡t minh.
    // âœ… **NÄƒm cĂ¢u debug `--select null tbl_â€¦` Ä‘á»u ÄÆ¯á»¢C COMMENT** (má»©c (b)) â€” nháº¥t quĂ¡n trong cáº£ hĂ m.
    //
    // đŸ”´đŸ”´ **HAI SINH ÄĂ”I Lá»†CH Sá» Báº¢NG TRáº¢ Vá»€**: báº£n **Guarantee** Ä‘áº·t tĂªn **5** báº£ng
    //   (`â€¦_Month`, `Pmt_Guarantee`, `â€¦_01`, `â€¦_01_AllMonth`, `â€¦_01_Dealer`); báº£n **PaymentLoan** chá»‰ **4** â€”
    //   dĂ²ng `//dsGetData.Tables[nIdxTable++].TableName = "**Rpt_PmtGuaranteeBankMarketSum**_01_AllMonth";`
    //   **bá»‹ comment** vĂ  **váº«n mang tĂªn cá»§a báº£n Guarantee** â‡’ **chiá»u sao chĂ©p xĂ¡c Ä‘á»‹nh Ä‘Æ°á»£c**
    //   (PaymentLoan chĂ©p tá»« Guarantee) **vĂ ** há»£p Ä‘á»“ng API cá»§a hai báº£n **khĂ¡c nhau tháº­t**.
    // đŸ”´ **NhĂ£n Ä‘á»‘i sá»‘ sai â€” ca thá»© TÆ¯ vá» nhĂ£n** (sau `#region` #B365/#B366): á»Ÿ vá» Guarantee,
    //   `, strPMGDateEndConditionList // **strGuaranteeStatus**` vĂ  `, strDateOpenFrom // **strDateOpenTo**`.
    //   âœ… **ÄĂ£ kiá»ƒm danh sĂ¡ch tham sá»‘ tháº­t cá»§a `â€¦01X`**: vá»‹ trĂ­ Ä‘Ă³ Ä‘Ăºng lĂ  `strPMGDateEndConditionList`
    //     â‡’ **wiring ÄĂNG, chá»‰ nhĂ£n sai**. Ghi lĂ  **lá»—i nhĂ£n**, **khĂ´ng** bĂ¡o thĂ nh lá»—i truyá»n tham sá»‘.
    // đŸ”´ RBAC: `myCommon_CheckHTCDirect` / `strBUPatternOfUser` / `MBBankBUPattern` / `myHTC_RemoveInfo_`
    //   = **0 hit**; `--and (@strDealerCode is null or t.DealerCode like @strDealerCode)` **bá»‹ comment** vĂ 
    //   `//myCache_Mst_Distributor_ViewAbility_Get(â€¦)` **bá»‹ comment**; nhÆ°ng
    //   `zzzzClauseWhere_strDealerCodeConditionList` (tá»« `BuildClause`, param `@p`) **váº«n sá»‘ng**
    //   â‡’ lá»c theo **danh sĂ¡ch Ä‘áº¡i lĂ½ ngÆ°á»i dĂ¹ng chá»n**, cá»™ng lá»c **theo ngĂ¢n hĂ ng** â‡’ **khĂ´ng pháº£i lá»—**,
    //   nhÆ°ng pháº¡m vi Ä‘áº¿n tá»« **tham sá»‘**, khĂ´ng tá»« quyá»n cá»§a user.
    // â ï¸ **Ná»¢**: `Pmt_Guarantee`/`Pmt_Payment`/`Mst_Bank.BankBUPattern` chÆ°a Ä‘á»§ â‡’ tráº£ khung + cá»; **khĂ´ng bá»‹a**.
    internal static async Task<IResult> BankMarketSum01Async(
        AppDbContext db, ITenantContext t, string kind,
        DateTime? dateOpenFrom, DateTime? dateOpenTo,
        string? dealerCode, string? bankCode, string? guaranteeType, string? flagIsHTC,
        string? grtPaidStatus,
        string? isGetDetail, string? isGetSum, string? isGetDealer)
    {
        // đŸ”´ #B368/#B369 GAP-FIX (2026-10-06): BankGuarantee+BankGuaranteeDtl / BankPayment+BankPaymentCar /
        //   MstBank.BankBUPattern NAY DA DU entity â€” Ä‘Ă³ng ná»£ cÅ© (trÆ°á»›c tráº£ khung rá»—ng). ÄÆ N GIáº¢N HOĂ pháº¡m vi
        //   ngĂ¢n hĂ ng: lá»c TRá»°C TIáº¾P theo BankCode khá»›p tham sá»‘ `bankCode` â€” KHĂ”NG tĂ¡i hiá»‡n chuá»—i
        //   `BankBUCode LIKE BankBUPattern` ná»‘i tay cá»§a nguá»“n (nÆ¡i cĂ³ bug nhĂ¡y-Ä‘Ă³ng-lá»“ng #B368, "KHĂ”NG tá»± vĂ¡"
        //   theo ghi chĂº gá»‘c) vĂ¬ Ä‘Ă³ lĂ  build chuá»—i SQL thá»§ cĂ´ng khĂ´ng Ă¡p dá»¥ng á»Ÿ EF. `grtPaidStatus`
        //   ("paid"/"unpaid") thay cho chuá»—i Ä‘iá»u kiá»‡n thĂ´ nguá»“n gá»­i qua `strPMGDateEndConditionList`.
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

        // DĂ²ng giao dá»‹ch Ä‘Ă£ gá»™p (1 guarantee hoáº·c 1 payment) â€” Ä‘á»§ Ä‘á»ƒ dá»±ng cáº£ Month/Sum/Dealer/Detail.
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
                // inner join Pmt_GuaranteeDetail (active) + Car_Car â‡’ cáº§n ĂT NHáº¤T 1 dĂ²ng xe há»£p lá»‡.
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
            // đŸ”´ #B368 FIX-FORWARD (2026-10-06): fire trÆ°á»›c dĂ¹ng NHáº¦M BankPayment/BankPaymentCar â€” hai entity
            //   ÄĂƒ Bá» #203 Ä‘Ă¡nh dáº¥u CHáº¾T (khĂ´ng cĂ²n write-path nĂ o ghi vĂ o, xem /api/bankpms) tá»« TRÆ¯á»C fire Ä‘Ă³.
            //   Báº£ng Sá»NG Ä‘Ăºng nguá»“n Pmt_Payment/Pmt_PaymentDetail lĂ  PmtPayment/PmtPaymentDetail (#155/#203).
            //   Äá»•i láº¡i cho Ä‘Ăºng â€” náº¿u khĂ´ng, route nĂ y LUĂ”N rá»—ng trong thá»±c táº¿ dĂ¹ code "cháº¡y Ä‘Ăºng" khi test.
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
                // inner join Pmt_PaymentDetail + Car_Car â‡’ cáº§n ĂT NHáº¤T 1 dĂ²ng xe há»£p lá»‡.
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
                // inner join Mst_Bank theo BankCodeSend/BankCodeReceive á»Ÿ cĂ¢u detail nguá»“n â€” port chá»‰ cáº§n bank
                // PHĂT HĂ€NH (BankLending) Ä‘á»ƒ gá»™p BankCodeParent, giá»¯ BankCodeSend/Receive á»Ÿ Detail Ä‘á»ƒ Ä‘á»‘i chiáº¿u.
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

            // đŸ”´ _01_AllMonth CHá»ˆ báº£n Guarantee cĂ³ (nguá»“n comment háº³n á»Ÿ báº£n PaymentLoan, #B368/#B369).
            //   Giá»¯ ÄĂNG hĂ nh vi nguá»“n: MarketPercent/FeeAvg lĂ  Tá»”NG Cá»˜NG Dá»’N cĂ¡c % theo-thĂ¡ng (Sum), KHĂ”NG
            //   pháº£i tĂ­nh láº¡i trung bĂ¬nh trá»ng sá»‘ â€” sá»‘ liá»‡u káº¿t quáº£ cĂ³ thá»ƒ vÆ°á»£t 100%, Ä‘Ăºng nhÆ° SQL gá»‘c.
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
            Month = monthRows,                                  // Tables[0] â€” luĂ´n cĂ³
            Detail = wantDetail ? detailRows : null,            // Pmt_Guarantee / Pmt_Payment
            Sum = wantSum ? sumRows : null,
            AllMonth = isGuarantee && wantSum ? allMonthRows : null,   // đŸ”´ CHá»ˆ báº£n Guarantee cĂ³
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

    // ===== #B356/#B357 BACKORDER HTC â€” Cáº¶P GOM THEO SPEC / THEO Äáº I LĂ, DĂ™NG CHUNG Má»˜T BUILDER
    //       (`RptStatistic_HTCBackOrder_SpecCode_01_WH_New20181119` /
    //        `â€¦_Dealer_01_WH_New20181119`, `DataWH/Biz.HTC.WH.cs`
    //        + builder chung `RptStatistic_HTCBackOrder_Util01_BuildSqlAndGetData_WH`,
    //          `TERP.BizHTC/BizHTC.Report.cs:8538`) =====
    // **3B khá»›p cáº£ 2 mĂ¡y (4 md5)**:
    //   SpecCode01 laptop `166225,166348` â‰¡ 150 `166230,166353` â‡’ **`72012caddbd68bb08253d391dc9c0d31`**
    //   Dealer01   laptop `166349,166471` â‰¡ 150 `166354,166476` â‡’ **`871c14d0238f6b17c8d36ece71a95ee3`**
    //   Builder chung (`BizHTC.Report.cs`, **KHĂ”NG lá»‡ch offset**, 39863 dĂ²ng cáº£ 2 mĂ¡y)
    //              `8538,8820` â‡’ **`47ecb8ab20553c3fff5553c700a8d9e6`**
    //
    // âœ… **HAI HĂ€M CHá»ˆ LĂ€ Vá» Má»NG (~123 dĂ²ng), TOĂ€N Bá»˜ LOGIC á» BUILDER CHUNG** â€” khĂ¡c biá»‡t duy nháº¥t lĂ 
    //   **má»™t Ä‘á»‘i sá»‘ `strGroupByClause`**:
    //     SpecCode01 â†’ `"t.MCSSpecCode, t.MCSSpecDescription"`
    //     Dealer01   â†’ `"t.CCDealerCode, t.CCDealerName"`
    //   â‡’ ÄĂ¢y lĂ  **cĂ¡ch tá»• chá»©c ÄĂNG** (má»™t nguá»“n sá»± tháº­t, hai máº·t gom) â€” Ä‘á»‘i láº­p háº³n vá»›i cĂ¡c cáº·p sinh Ä‘Ă´i
    //     **chĂ©p tay rá»“i trĂ´i lá»‡ch** Ä‘Ă£ gáº·p (#B332 HMC V1/V2, #B344/#B345 DriveTest/CtmVisit,
    //     #B348/#B349 Retail01/InStock01). **Äiá»ƒm sĂ¡ng vá» kiáº¿n trĂºc.**
    //
    // đŸ”´đŸ”´ **`GROUP BY` NÆ¯á»NG THáº²NG VĂ€O SQL, KHĂ”NG WHITELIST â€” Rá»¦I RO TIá»€M áº¨N, CHÆ¯A KHAI THĂC ÄÆ¯á»¢C**:
    //     `, "zzzzClauseColumn_GroupByRpt", **strGroupByClause**`  â† tham sá»‘ chuá»—i, `Replace` tháº³ng
    //   â‡’ KhĂ¡c #B329 (`RptStatistic_HTCStockOut02`) nÆ¡i cá»™t gom **cĂ³ danh sĂ¡ch tráº¯ng 7 cá»™t**. á» Ä‘Ă¢y builder
    //     nháº­n **chuá»—i tá»± do**. âœ… ÄĂ£ Ä‘áº¿m **cáº£ 4 nÆ¡i gá»i** (2 báº£n WH `Biz.HTC.WH.cs:166287/:166411`,
    //     2 báº£n non-WH `BizHTC.Report.cs:8882/:9007`) â€” **táº¥t cáº£ Ä‘á»u truyá»n Háº°NG chá»¯**, khĂ´ng cĂ³ Ä‘Æ°á»ng nĂ o
    //     dáº«n tá»« Ä‘áº§u vĂ o ngÆ°á»i dĂ¹ng â‡’ **hiá»‡n KHĂ”NG khai thĂ¡c Ä‘Æ°á»£c**. đŸ“Œ NhÆ°ng Ä‘Ă¢y lĂ  **builder dĂ¹ng chung**:
    //     thĂªm má»™t nÆ¡i gá»i truyá»n chuá»—i tá»« client lĂ  cĂ³ injection ngay. Ghi ná»£, **khĂ´ng tá»± thĂªm whitelist**.
    //
    // đŸ”´đŸ”´ **Báº¢N WH HARD-CODE TĂN HĂ€M Cá»¦A Báº¢N KHĂ”NG-WH VĂ€O LOG**:
    //     báº£n WH:     `RptStatistic_HTCBackOrder_Util01_BuildSqlAndGetData_WH(â€¦, "**RptStatistic_HTCBackOrder_SpecCode_01**" /*strFunctionName*/, â€¦, strFunctionName /*strTableName_Summary*/, â€¦)`
    //     báº£n non-WH: `â€¦(â€¦, strFunctionName /*strFunctionName*/, â€¦, strFunctionName /*strTableName_Summary*/, â€¦)`
    //   â‡’ á» báº£n WH, tĂªn dĂ¹ng cho **log lá»—i vĂ  khoĂ¡ debug `strSql_<tĂªn>`** bá»‹ **ghi cá»©ng thĂ nh tĂªn báº£n
    //     KHĂ”NG-WH**, trong khi **tĂªn báº£ng tráº£ vá»** váº«n lĂ  `â€¦_WH`.
    //   â‡’ **Log cá»§a hai báº£n trĂ¹ng khoĂ¡ nhau** â‡’ khi tra log/`myDebug_SaveSql` **khĂ´ng phĂ¢n biá»‡t Ä‘Æ°á»£c request
    //     Ä‘áº¿n tá»« báº£n Main hay báº£n WH**. CĂ¹ng há» "nhĂ£n lá»‡ch vá»›i thá»© nĂ³ mĂ´ táº£" (#B351 nhĂ£n ngĂ y, #B269 `â€¦Name`
    //     nháº­n `â€¦Code`). **KHĂ”NG tá»± vĂ¡.**
    //
    // âœ… **RBAC tá»• há»£p (3)**: `inner join Mst_Dealer md on cc.DealerCode = md.DealerCode and
    //   (md.BUCode like @strBUPatternOfUser)`; `myCommon_CheckHTCDirect` = **0 hit** á»Ÿ cáº£ vá» láº«n builder.
    //   â ï¸ Theo luáº­t má»›i `C0-â€¦tricesimusoctavus`: Ä‘Ă£ grep thĂªm `myHTC_RemoveInfo_` / `myCommon_IsHTCDirect`
    //     trong builder â‡’ **khĂ´ng cĂ³** â‡’ káº¿t luáº­n (3) Ä‘á»©ng vá»¯ng (cĂ³ lá»c dĂ²ng, khĂ´ng che cá»™t).
    // âœ… **`_dbAction` ÄÆ¯á»¢C DĂ™NG THáº¬T**: `dsResult = _dbAction.ExecQuery(â€¦)` vá»›i `_dbWH` truyá»n vĂ o tá»« báº£n WH
    //   â‡’ **Ä‘á»‘i chá»©ng tá»‘t** cho #B245 (nÆ¡i `_dbAction` bá»‹ nháº­n rá»“i **bá» qua**, khiáº¿n báº£n `_WH` Ä‘á»c DB Main).
    // âœ… CĂ¢u debug `--select null tbl_Car_Car_Filter, â€¦` **Ä‘Æ°á»£c comment** (má»©c (b)); sá»‘ báº£ng Ä‘á»™ng xá»­ báº±ng
    //   **con trá» `nIdx`** theo `if (@strIsGetDetail = '1')` (kiá»ƒu 3) â‡’ Ä‘Ăºng.
    // đŸ”´ Táº§ng tiá»n: `CachingForPaymentTotal(â€¦, "'A', 'F'")` cho tá»•ng vĂ  `(â€¦, "'A','F'", true)` cho cá»c
    //   â‡’ **cáº£ hai Ä‘á»u tĂ­nh tiá»n Má»I DUYá»†T**, khĂ¡c #B351 nÆ¡i nhĂ¡nh cá»c chá»‰ láº¥y `'F'` (Ä‘Ă£ ná»•i tĂ i khoáº£n).
    // đŸ”´ `Thread.Sleep(4000)` trĂªn Ä‘Æ°á»ng thĂ nh cĂ´ng á»Ÿ **cáº£ hai** vá» â€” **khĂ´ng port**.
    // â ï¸ **Ná»¢**: `zzzzClauseJoin_ToGet_CT_DealerContractDetail` vĂ  táº§ng caching thanh toĂ¡n Ä‘áº§y Ä‘á»§ chÆ°a cĂ³
    //   â‡’ cĂ¡c cá»™t tiá»n/há»£p Ä‘á»“ng Ä‘á»ƒ **NULL**, chá»‰ tráº£ khung gom + sá»‘ lÆ°á»£ng. **KhĂ´ng Ä‘oĂ¡n.**
    internal static async Task<IResult> HtcBackOrder01Async(
        AppDbContext db, ITenantContext t, string groupBy, string? isGetDetail, string? buPattern)
    {
        var asOf = DateTime.Today;

        // âœ… RBAC tá»• há»£p (3) â€” lá»c dĂ²ng báº±ng BUPattern (builder chung khĂ´ng cĂ³ cá»•ng, cÅ©ng khĂ´ng che cá»™t).
        var pattern = string.IsNullOrWhiteSpace(buPattern) ? null : buPattern.Trim().TrimEnd('%').ToUpperInvariant();
        var dealers = (await db.Dealers.Where(d => d.OrgId == t.OrgId).AsNoTracking().ToListAsync())
            .Where(d => pattern == null || (d.BUCode ?? "").ToUpperInvariant().StartsWith(pattern))
            .ToDictionary(d => d.DealerCode, d => d, StringComparer.OrdinalIgnoreCase);

        // Ká»¹ thuáº­t lá»c ngÆ°á»£c Car_DeliveryOrderDetail cdod: loáº¡i xe Ä‘Ă£ DeliveryOutDate <= hĂ´m nay vĂ  ConfirmStatus in ('A','F')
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

        // Táº§ng tiá»n: CachingForPaymentTotal ('A','F') cho tá»•ng vĂ  ('A','F', true) cho cá»c
        var payTotals = await CachingForPaymentTotalAsync(db, t.OrgId, carIds, new[] { "A", "F" }, false);
        var payDeposits = await CachingForPaymentTotalAsync(db, t.OrgId, carIds, new[] { "A", "F" }, true);

        // Pmt_GuaranteeDetail / Pmt_Guarantee: tráº¡ng thĂ¡i 'A','F'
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

        // đŸ”´ GROUP BY cá»§a nguá»“n lĂ  CHUá»–I nÆ°á»›ng tháº³ng; port chá»‰ nháº­n Ä‘Ăºng HAI máº·t gom mĂ  4 nÆ¡i gá»i dĂ¹ng.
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
            tblDetail = isGetDetail == "1" ? detail : null,   // chá»‰ khi @strIsGetDetail = '1'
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
            debtNote = "ÄĂƒ TRáº¢ Ná»¢: CachingForPaymentTotal (PaymentTotal), CachingForPayment_Deposit (DepositTotal), BankGuarantees/BankGuaranteeDtls (pmgd.GuaranteeValue) vĂ  SalesOrderLines (DepositDutyEndDate, DutyDays, 15 bucket columns) Ä‘Ă£ Ä‘Æ°á»£c liĂªn káº¿t vĂ  tĂ­nh toĂ¡n Ä‘áº§y Ä‘á»§."
        });
    }


    // ThĂ¢n chung: nguá»“n cĂ³ hai hĂ m riĂªng nhÆ°ng chá»‰ khĂ¡c giĂ¡ trá»‹ Ä‘Ă­ch ("A" vs "C"); cáº£ hai Ä‘Ă²i phiáº¿u Ä‘ang "P".
    internal static async Task<IResult> DlrCancelSetStatus(DlrContractCancelMultiDto dto, string target, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user)
    {
        var nos = (dto.ContractCNos ?? new()).Select(x => (x ?? "").Trim()).Where(x => x.Length > 0).Distinct().ToList();
        if (nos.Count == 0) return Results.BadRequest(new { error = "ChÆ°a chá»n phiáº¿u nĂ o." });
        var rows = await db.DlrContractCancels.Where(x => x.OrgId == t.OrgId && nos.Contains(x.ContractCNo)).ToListAsync();
        var missing = nos.Except(rows.Select(r => r.ContractCNo)).ToList();
        if (missing.Count > 0) return Results.BadRequest(new { error = $"KhĂ´ng cĂ³ phiáº¿u: {string.Join(", ", missing.Take(10))}." });
        var bad = rows.Where(r => r.ContractCancelStatus != "P").Select(r => $"{r.ContractCNo}({r.ContractCancelStatus})").ToList();
        if (bad.Count > 0) return Results.BadRequest(new { error = $"Phiáº¿u khĂ´ng á»Ÿ 'P': {string.Join(", ", bad.Take(10))}." });

        var now = DateTime.Now;
        var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
        foreach (var r in rows)
        {
            r.ContractCancelStatus = target;
            r.ApprovedDate = now; r.ApprovedBy = who;   // nguá»“n ghi chung cá»™t nĂ y cho cáº£ duyá»‡t láº«n huá»·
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
            return Results.BadRequest(new { error = "ErrHTC.MSG_WARNING_EMPTY_VALUE", message = "MĂ£ gĂ³i báº£o dÆ°á»¡ng rá»—ng." });
        if (string.IsNullOrWhiteSpace(item))
            return Results.BadRequest(new { error = "ErrHTC.MSG_WARNING_EMPTY_VALUE", message = "MĂ£ háº¡ng má»¥c rá»—ng." });
        var name = (dto.MtnTkItemName ?? "").Trim();
        if (string.IsNullOrWhiteSpace(name))
            return Results.BadRequest(new { error = "ErrHTC.Mst_MaintainTaskItem_Create_InvalidMtnTkItemName", message = "TĂªn háº¡ng má»¥c rá»—ng." });
        if (!string.IsNullOrWhiteSpace(dto.FlagActive) && dto.FlagActive.Trim() is not ("0" or "1"))
            return Results.BadRequest(new { error = "ErrHTC.CommonAppData_InvalidFlagActiveMstMaintainNotMatch", message = "FlagActive chá»‰ nháº­n 0/1." });

        if (await db.MstMaintainTaskItems.AnyAsync(x => x.OrgId == t.OrgId && x.MtnTkCode == tk && x.MtnTkItemCode == item))
            return Results.Conflict(new { error = "ErrHTC.CommonAppData_MstMaintainTaskItemExist", message = $"Háº¡ng má»¥c {item} Ä‘Ă£ cĂ³ trong gĂ³i {tk}." });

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
            return Results.BadRequest(new { error = "ErrHTC.Mst_MaintainTaskItem_Update_InvalidMtnTkItemName", message = "TĂªn háº¡ng má»¥c khĂ´ng Ä‘Æ°á»£c rá»—ng." });
        if (!string.IsNullOrWhiteSpace(dto.FlagActive) && dto.FlagActive.Trim() is not ("0" or "1"))
            return Results.BadRequest(new { error = "ErrHTC.CommonAppData_InvalidFlagActiveMstMaintainNotMatch", message = "FlagActive chá»‰ nháº­n 0/1." });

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


    // #5364 â€” Guard CHUNG (Ä‘Ăºng chuá»—i myDealerSales_CheckDeal): coi FlagInitDeal NULL nhÆ° "0" (Ä‘Æ°á»£c sá»­a â€” Mini
    // chÆ°a model bÆ°á»›c khá»Ÿi táº¡o xong), chá»‰ cháº·n khi cĂ³ giĂ¡ trá»‹ tÆ°á»ng minh khĂ¡c "0".
    internal static bool DealLocked(DealerDeal d) => (d.FlagInitDeal ?? "0") != "0";


    // ===== Duyá»‡t tá»± Ä‘á»™ng Ä‘Æ¡n hĂ ng theo luáº­t (D4OSORA, FrmDuyetTuDongDonHang, 2010.HTC/Sales/Upgrade) =====
    // #5481 â€” STUB, CHÆ¯A ÄĂNG THUáº¬T TOĂN. LIVE biz = DMS40_Ord_SalesOrderRoot_ApprAuto_New20210522
    // (BizHTC.Order.cs:28-1477, qua WSHTC.asmx.cs:20946) â€” thuáº­t toĂ¡n PHĂ‚N Bá»” CUNG-Cáº¦U 2 vĂ²ng (Supply1/
    // Supply2) theo rule, dĂ i ~1450 dĂ²ng gá»i >=6 hĂ m con riĂªng. RuleCancel KHĂ”NG PHáº¢I "há»§y" â€” nguá»“n tháº­t
    // (Appr_SaveFinishAutoX, :441-509) chá»‰ chuyá»ƒn SO SOType=Plan, LUDTime cĂ¡ch Ä‘Ă¢y 2->1 thĂ¡ng, loáº¡i trá»«
    // Cancel/Finished/Pending, sang FINISHED (tá»± Ä‘Ă³ng Ä‘Æ¡n cÅ© khĂ´ng ai xá»­ lĂ½) â€” route dÆ°á»›i Ä‘Ă¢y Ä‘ang há»§y/duyá»‡t
    // BLANKET má»i SO Status=="P", sai ngá»¯ nghÄ©a cáº£ 2 nhĂ¡nh. Xem docstring Models/Entities.cs:Dms40SoRootApproval
    // Ä‘á»ƒ biáº¿t chi tiáº¿t + lĂ½ do CHÆ¯A port Ä‘á»§ trong 1 Ä‘Æ¡n vá»‹ DoD (trĂ¡nh half-implement thuáº­t toĂ¡n phá»©c táº¡p).
    internal static readonly string[] _d4OsoraRules = { "Rule1", "Rule2", "Rule2A", "Rule3", "RuleCancel" };


    // ===== đŸ”´ Lá»CH Sá»¬ DI CHUYá»‚N KHO cá»§a xe (Sto_StorageTransaction â€” 2010.HTC ERP.V15.DataWH) =====
    // Port cÅ© THIáº¾U HOĂ€N TOĂ€N báº£ng nĂ y. Nguá»“n: Biz.HTC.WH.cs â€” Sto_StorageTransaction_AddX/_Check (báº£n mĂ¡y 150).
    internal static readonly Dictionary<string, string> storageRefTypeNames = new Dictionary<string, string>
    {
        ["PL"] = "Packing list",
        ["BBGN"] = "BiĂªn báº£n giao nháº­n",
    };


    // Dáº¥u ngÄƒn cá»§a nguá»“n lĂ  `|`; cháº¥p nháº­n thĂªm `,` Ä‘á»ƒ client hiá»‡n táº¡i khĂ´ng vá»¡ (khĂ¡c biá»‡t CĂ“ Ă).
    internal static List<string> SplitConditionList(string? s) =>
        string.IsNullOrWhiteSpace(s)
            ? new List<string>()
            : s.Split(new[] { '|', ',' }, StringSplitOptions.RemoveEmptyEntries)
               .Select(x => x.Trim()).Where(x => x.Length > 0).Distinct().ToList();


    // ThĂ¢n dĂ¹ng chung â€” nguá»“n lĂ  HAI hĂ m gáº§n nhÆ° trĂ¹ng khĂ­t, khĂ¡c Ä‘Ăºng giĂ¡ trá»‹ tráº¡ng thĂ¡i gĂ¡n vĂ o.
    internal static async Task<IResult> DlrContractCancelSetStatusMulti(
        List<string> contractCNos, string newStatus, AppDbContext db, ITenantContext t,
        System.Security.Claims.ClaimsPrincipal user, string? buPattern, string? enforceBuScope)
    {
        // Báº£ng Ä‘áº§u vĂ o rá»—ng Bá» Tá»ª CHá»I (khĂ¡c #B76).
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

        // Kiá»ƒm Tá»ªNG DĂ’NG, dá»«ng ngay á»Ÿ dĂ²ng Ä‘áº§u tiĂªn há»ng (nguá»“n nĂ©m trong vĂ²ng láº·p).
        var outOfScope = new List<string>();
        foreach (var no in nos)
        {
            var h = heads.FirstOrDefault(x => x.ContractCNo == no);
            if (h is null)
                return Results.BadRequest(new { error = "Dlr_ContractCancel_NotExist", check = new { ContractCNo = no } });
            // đŸ”´ Chá»‰ phiáº¿u Ä‘ang "P" â€” xem `vocabTimeBomb` vá» háº±ng nguá»“n dĂ¹ng.
            if (h.ContractCancelStatus != "P")
                return Results.BadRequest(new
                {
                    error = "Dlr_ContractCancel_InvalidStatus",
                    check = new { ContractCNo = no, h.ContractCancelStatus, Expected = "P" }
                });
            var dl = dealers.FirstOrDefault(d => d.DealerCode == h.DealerCode);
            if (dl is null || dl.FlagActive != "1")
                return Results.BadRequest(new { error = "Common_InvalidDealerCode", check = new { ContractCNo = no, h.DealerCode } });
            // `myCommon_CheckAccessDealerData(BUPattern, BUCode)` â€” pháº¡m vi BU THáº¬T.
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

        // GĂ¡n tráº¡ng thĂ¡i + dáº¥u váº¿t. Cáº¢ HAI hĂ m Ä‘á»u Ä‘Ă³ng dáº¥u ApprovedDate/ApprovedBy.
        foreach (var h in heads.Where(x => nos.Contains(x.ContractCNo)))
        {
            h.ContractCancelStatus = newStatus;
            h.ApprovedDate = now.Date;
            h.ApprovedBy = by;
            h.LogLUDateTime = now;
            h.LogLUBy = by;
        }

        // CASCADE: tráº¡ng thĂ¡i DĂ’NG bĂ¡m theo tráº¡ng thĂ¡i phiáº¿u vá»«a gĂ¡n.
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


    // DMS gá»­i (Pâ†’A)
    // đŸ”´ Tráº¡ng thĂ¡i YC bĂ¡o giĂ¡ PT theo ÄĂNG nguá»“n. MĂ£ TST lĂ  Sá» NHáº¢Y, **KHĂ”NG cĂ³ mĂ£ 3**.
    // â ï¸ Nguá»“n dĂ¹ng lá»›p háº±ng `DMSSuggestPriceStatus`/`TSTSuggestPriceStatus` cho chĂ­nh Req_PartPrice
    //    (trĂ¹ng ná»™i dung vá»›i `DMS/TSTReqPartPriceStatus`) â€” hai bá»™ háº±ng song trĂ¹ng, KHĂ”NG pháº£i mĂ n riĂªng.
    internal static readonly Dictionary<string, string> reqPartPriceTstNames = new Dictionary<string, string>
    {
        ["1"] = "Chá» duyá»‡t",
        ["2"] = "ÄĂ£ duyá»‡t, chá» hoĂ n thiá»‡n",
        ["4"] = "ÄĂ£ hoĂ n thiá»‡n",
    };

    internal static readonly Dictionary<string, string> reqPartPriceDmsNames = new Dictionary<string, string>
    {
        ["P"] = "Má»›i táº¡o", ["A"] = "ÄĂ£ gá»­i", ["F"] = "HoĂ n thiá»‡n", ["R"] = "Tá»« chá»‘i",
    };


    // Ănh xáº¡ giĂ¡ trá»‹ port CÅ¨ â†’ mĂ£ nguá»“n, giá»¯ dá»¯ liá»‡u Ä‘Ă£ táº¡o Ä‘á»c Ä‘Æ°á»£c.
    internal static readonly Dictionary<string, string> reqPartPriceLegacyTstMap = new Dictionary<string, string>
    {
        ["Pending"] = "1", ["Quoted"] = "2", ["Finished"] = "4",
    };


    // ===== đŸ”´ #237 THANH TOĂN NCC â€” parity `Ser_SupplierPayment` + `Ser_SupplierPaymentDtl` (DMSCarSv/TST) =====
    // MĂ n ghi: `Views/TST/FrmSer_SupplierPayment.cs` (:723 Save, :838 Appr); mĂ n tra `FrmSer_SupplierPaymentMng.cs`.
    // BÆ¯á»C 3B: Service md5 `b3a175a1` Â· POCO header `0c9f1037` Â· POCO dĂ²ng `84053d99` â€” KHá»P 2 mĂ¡y.
    //
    // đŸ”´ `Ser_SupplierPayment_Save` (:140) gá»­i **8 trÆ°á»ng**: SupplierPaymentNo Â· DealerCode Â· SupplierID Â·
    //    Address Â· PaymentType Â· TSTRequestNo Â· OrderPartNo Â· Description (+ bá»™ dĂ²ng + FlagIsDelete).
    // â ï¸ BáºªY COMMENT: dĂ²ng truyá»n `PaymentDTime` bá»‹ **comment cá»‘ Ă½** á»Ÿ service (:167) dĂ¹ form CĂ“ gĂ¡n nĂ³ vĂ o
    //    object (:691) â‡’ **ngĂ y thanh toĂ¡n KHĂ”NG do client gá»­i**, server tá»± Ä‘áº·t. KhĂ´ng nháº­n tá»« DTO.
    // â ï¸ `Ser_SupplierPayment_Appr` (:181) chá»‰ gá»­i **SupplierPaymentNo** â€” KHĂC háº³n `Ser_Order_Part_Appr` (#234)
    //    vá»‘n gá»­i 7 trÆ°á»ng. Kháº³ng Ä‘á»‹nh: pháº£i ÄO chá»¯ kĂ½ tá»«ng hĂ m, khĂ´ng suy tá»« mĂ n anh em.
    // â ï¸ Nguá»“n **khĂ´ng cĂ³** cá»™t tá»•ng tiá»n á»Ÿ Ä‘áº§u phiáº¿u; `Amount` cá»§a báº£n port lĂ  tá»•ng tĂ­nh tá»« dĂ²ng (ghi rĂµ Ä‘á»ƒ
    //    lÆ°á»£t sau khĂ´ng Ä‘i tĂ¬m cá»™t tÆ°Æ¡ng á»©ng â€” bĂ i há»c #236).
    internal static readonly Dictionary<string, string> supplierPaymentTypeNames = new Dictionary<string, string>
    {
        ["PMT"] = "Thanh toĂ¡n", ["PMC"] = "Cáº¥n trá»«", ["PMA"] = "Äiá»u chá»‰nh",
    };


    // DMS gá»­i (Pâ†’A); TST tiáº¿p nháº­n/xá»­ lĂ½/giáº£i quyáº¿t
    // đŸ”´ Tráº¡ng thĂ¡i khiáº¿u náº¡i theo ÄĂNG nguá»“n. MĂ£ TST lĂ  Sá» NHáº¢Y (1/15/21/31), KHĂ”NG liĂªn tá»¥c.
    // Káº¿t cá»¥c PHĂ‚N ÄĂ”I: 21 = KHĂ”NG cháº¥p thuáº­n Â· 31 = CHáº¤P THUáº¬N â€” port cÅ© gá»™p thĂ nh má»™t "Resolved".
    internal static readonly Dictionary<string, string> complainTstStatusNames = new Dictionary<string, string>
    {
        ["1"] = "Chá» duyá»‡t",
        ["15"] = "Äang xá»­ lĂ½",
        ["21"] = "KhĂ´ng cháº¥p thuáº­n khiáº¿u náº¡i",
        ["31"] = "Cháº¥p thuáº­n khiáº¿u náº¡i",
    };


    // Ănh xáº¡ giĂ¡ trá»‹ port CÅ¨ â†’ mĂ£ nguá»“n, Ä‘á»ƒ dá»¯ liá»‡u Ä‘Ă£ táº¡o váº«n Ä‘á»c Ä‘Æ°á»£c.
    internal static readonly Dictionary<string, string> complainLegacyTstMap = new Dictionary<string, string>
    {
        [""] = "1",
        ["Processing"] = "1",
        ["Pending"] = "15",
        ["Resolved"] = "31",   // port cÅ© chá»‰ cĂ³ Má»˜T káº¿t cá»¥c â‡’ quy vá» "cháº¥p thuáº­n"
    };


    // ===== ÄÆ¡n Ä‘áº·t phá»¥ tĂ¹ng tá»« NCC (Ser_Order_Part â€” port 1:1 FrmSer_Order_Part) =====
    // ===== đŸ”´ #235 CĂ”NG THá»¨C GIĂ DĂ’NG ÄÆ N Äáº¶T PHá»¤ TĂ™NG â€” `Ser_Order_PartDtl` =====
    // Nguá»“n: `FrmSer_Order_Part_Detail.cs:1088-1114` (khá»‘i tĂ­nh trong `bandedGridView`).
    // đŸ”´ BáºªY DĂ’NG COMMENT: ngay cáº¡nh hai dĂ²ng ACTIVE cĂ³ hai dĂ²ng bá»‹ comment dĂ¹ng `QtyOrd`:
    //      `//dTPBeforeDc = dQtyOrd * dUPBeforeDc;`   â† CHáº¾T
    //      `dTPBeforeDc = dQtyAppr * dUPBeforeDc;`    â† Sá»NG
    //    â‡’ thĂ nh tiá»n tĂ­nh theo **Sá» LÆ¯á»¢NG DUYá»†T (`QtyAppr`)**, KHĂ”NG pháº£i sá»‘ lÆ°á»£ng Ä‘áº·t.
    //    Port nháº§m sang `QtyOrd` thĂ¬ Ä‘Æ¡n duyá»‡t thiáº¿u váº«n tĂ­nh Ä‘á»§ tiá»n â€” sai tiá»n, im láº·ng.
    // â ï¸ Khá»‘i tĂ­nh chá»‰ cháº¡y khi `!isTST` (phĂ­a TST khĂ´ng tĂ­nh láº¡i) â€” báº£n port tĂ­nh á»Ÿ server cho má»i Ä‘Æ°á»ng ghi
    //    cá»§a Ä‘áº¡i lĂ½, vĂ¬ Ä‘Ă³ lĂ  nÆ¡i duy nháº¥t cĂ²n giá»¯ Ä‘Æ°á»£c rĂ ng buá»™c.
    internal static void RecalcOrderPartLine(OrderPartLine l)
    {
        var qtyAppr = l.QtyAppr ?? 0m;          // đŸ”´ QtyAppr, KHĂ”NG pháº£i OrderQty
        var upBefore = l.UPBeforeDc ?? 0m;
        var discountRate = l.DiscountRate ?? 0m;
        var vat = l.VAT ?? 0m;

        l.TPBeforeDc = qtyAppr * upBefore;
        l.UPAfterDc = upBefore * (1 - discountRate / 100m);
        l.TPAfterDc = qtyAppr * l.UPAfterDc.Value;
        l.ValVAT = l.TPAfterDc.Value * (vat / 100m);
        l.TPAfterVAT = l.TPAfterDc.Value + l.ValVAT.Value;
    }


    // ===== đŸ”´ #236 Sá»¬A SUY LUáº¬N SAI Cá»¦A #235 â€” tá»•ng Ä‘áº§u Ä‘Æ¡n =====
    // #235 tĂ´i Ä‘oĂ¡n `ValDiscount` = tá»•ng tiá»n chiáº¿t kháº¥u vĂ  tĂ­nh `Sum(TPBeforeDc âˆ’ TPAfterDc)`. **SAI.**
    // Äá»‘i chiáº¿u biz `BizCarSv.A.02.OrderPart.cs` (md5 72e6623f, 5014 dĂ²ng â€” khá»›p 2 mĂ¡y):
    //  â€¢ :1050-1074 gom tá»« dĂ²ng rá»“i `update Ser_Order_Part` **ÄĂNG BA cá»™t**:
    //      `TotalValOrderBeforeDc = Sum(TPBeforeDc)` Â· `TotalValOrderAfterDc = Sum(TPAfterDc)`
    //      Â· `TotalValOrderAfterVAT = Sum(TPAfterVAT)`
    //  â€¢ :4891/:4913 â€” tham sá»‘ `objValDiscount` cá»§a `Ser_Order_PartDtl_Create` Ä‘Æ°á»£c ghi vĂ o cá»™t
    //      `DiscountRate` **Cá»¦A DĂ’NG** â‡’ `ValDiscount` chá»‰ lĂ  TĂN THAM Sá», khĂ´ng pháº£i tá»•ng cá»§a Ä‘áº§u Ä‘Æ¡n.
    // â‡’ Bá» háº³n phĂ©p tĂ­nh `ValDiscount`; bá»• sung 2 cá»™t tá»•ng tháº­t. Muá»‘n biáº¿t tiá»n chiáº¿t kháº¥u cá»§a Ä‘Æ¡n thĂ¬ láº¥y
    //   hiá»‡u `TotalValOrderBeforeDc âˆ’ TotalValOrderAfterDc` (báº£n port tráº£ sáºµn á»Ÿ GET, KHĂ”NG lÆ°u thĂ nh cá»™t).
    internal static void RecalcOrderPartTotals(OrderPart o, List<OrderPartLine> lines)
    {
        o.TotalValOrderBeforeDc = lines.Sum(x => x.TPBeforeDc ?? 0m);
        o.TotalValOrderAfterDc = lines.Sum(x => x.TPAfterDc ?? 0m);
        o.TotalValOrderAfterVAT = lines.Sum(x => x.TPAfterVAT ?? 0m);
        // â ï¸ KHĂ”NG gĂ¡n o.ValDiscount á»Ÿ Ä‘Ă¢y â€” xem chĂº thĂ­ch lá»›p OrderPart.
    }


    // ===== đŸ”´ #234 ÄÆ N Äáº¶T PHá»¤ TĂ™NG â€” parity `Ser_Order_Part` (DMSCarSv/TST) =====
    // MĂ n: `Views/TST/FrmSer_Order_PartMng.cs` (1290 dĂ²ng) + `FrmSer_Order_Part_Detail.cs` (1466 dĂ²ng).
    // Táº§ng ghi `Ser_Order_PartService.cs`: `_Save` (:141) gá»­i **9 trÆ°á»ng**, `_Appr` (:182) gá»­i **7 trÆ°á»ng**
    //   â€” hai bá»™ KHĂC NHAU (xem chĂº thĂ­ch á»Ÿ endpoint duyá»‡t).
    // BÆ¯á»C 3B: `Ser_Order_PartService.cs` md5 `a5dd9a0f` Â· `Entities/TST/Ser_Order_Part.cs` md5 `bc2a2708` Â·
    //   `TERP.Constants/Const.Main.cs` md5 `84bb208f` â€” cáº£ ba KHá»P laptop vĂ  mĂ¡y 150.
    //
    // đŸ”´ GAP TRáº NG THĂI: port cÅ© lÆ°u chuá»—i dĂ i á»Ÿ header nhÆ°ng mĂ£ 1 kĂ½ tá»± á»Ÿ dĂ²ng chi tiáº¿t â‡’ hai bá»™ mĂ£ lá»‡ch nhau.
    //    Nay header dĂ¹ng `TConst.OrderPartStatus` = "P"/"A"/"F"/"R"; bá»™ lá»c cháº¥p nháº­n Cáº¢ tĂªn cÅ© (Ă¡nh xáº¡ dÆ°á»›i).
    internal static readonly Dictionary<string, string> orderPartLegacyStatusMap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        ["Pending"] = "P", ["Approved"] = "A", ["Finished"] = "F", ["Rejected"] = "R",
    };


    internal static readonly Dictionary<string, string> orderPartStatusNames = new Dictionary<string, string>
    {
        ["P"] = "Má»›i táº¡o", ["A"] = "ÄĂ£ duyá»‡t / gá»­i NCC", ["F"] = "HoĂ n thĂ nh", ["R"] = "Tá»« chá»‘i",
    };


    // đŸ”´ Tráº¡ng thĂ¡i phĂ­a NCC lĂ  Cá»˜T RIĂNG, mĂ£ Sá» NHáº¢Y (TConst.SupplierStatus, Const.Main.cs:544) â€” khĂ´ng cĂ³ 3/5/6.
    internal static readonly Dictionary<string, string> orderPartSupplierStatusNames = new Dictionary<string, string>
    {
        ["1"] = "Chá» duyá»‡t",
        ["2"] = "ÄĂ£ duyá»‡t, chá» hoĂ n thiá»‡n",
        ["4"] = "ÄĂ£ hoĂ n thiá»‡n",
        ["7"] = "ÄÆ¡n lá»—i, chá» kinh doanh Ä‘iá»u chá»‰nh",
    };


    // ===== KhĂ¡ch hĂ ng dá»‹ch vá»¥ (Ser_Customer â€” port 1:1 FrmCustomerInfo) =====
    // ===== đŸ”´ #316 Sá» ÄIá»†N THOáº I HIá»‚N THá»: `isnull(Tel, Mobile)` â€” port cÅ© THIáº¾U =====
    // Nguá»“n dĂ¹ng luáº­t nĂ y á»Ÿ **34 chá»—** trĂªn 6 file (`Customer` Â· `Debit` Â· `Inventory.Quote` Â·
    //   `Inventory.StockOut` Â· `Service.Report` Â· `WH`), alias Ä‘á»§ kiá»ƒu: `CusPhone` Â· `Phone` Â· `phone` Â·
    //   `cusphone` Â· `CusTel` â€” vĂ  **KHĂ”NG cĂ³ láº¥y má»™t chá»— nĂ o theo chiá»u ngÆ°á»£c** (`isnull(Mobile, Tel)`).
    //   â‡’ ÄĂ¢y lĂ  luáº­t **thá»‘ng nháº¥t toĂ n há»‡**: ÄIá»†N THOáº I BĂ€N Ä‘á»©ng trÆ°á»›c, DI Äá»˜NG lĂ  dá»± phĂ²ng.
    //   Port cÅ© tráº£ `Mobile` vĂ  `Tel` thĂ nh hai cá»™t rá»i, khĂ´ng cĂ³ cá»™t "sá»‘ Ä‘á»ƒ gá»i" â‡’ client tá»± chá»n, dá»… chá»n
    //   ngÆ°á»£c vá»›i WinForm.
    //
    // â ï¸ BIáº¾N THá»‚ **BA Cáº¤P** á»Ÿ 4 chá»— (`Appointment.cs:1496/1691` Â· `TVO.cs:958` Â· `WH.cs:3227`):
    //   `isnull(cus.Tel, isnull(cus.mobile, cus.contTel))` â€” thĂªm ÄT ngÆ°á»i liĂªn há»‡ lĂ m cáº¥p 3.
    //
    // đŸ”´ KHĂ”NG ĂP Dá»¤NG CHO PAYLOAD Äá»I TĂC â€” luáº­t á»Ÿ Ä‘Ă³ KHĂC Háº²N, Ä‘Ă£ kiá»ƒm:
    //   `ZTemp.cs:15666`  : `Isnull(sc.Tel, '')`  â‡’ **chá»‰ Tel**, háº¿t thĂ¬ CHUá»–I Rá»–NG, khĂ´ng rÆ¡i sang Mobile.
    //   `Inventory.StockIn.cs:8960/9436` vĂ  `StockOut.cs:18959/19635` : `'' CustomerPhoneNo` â‡’ **háº±ng rá»—ng**,
    //     payload xuáº¥t kho **khĂ´ng gá»­i sá»‘ Ä‘iá»‡n thoáº¡i** chĂºt nĂ o.
    //   `HCC_Appointment_AddOSX` (**mĂ¡y 150**, `BizCarSv.HCC.cs:83`) : `cus.Mobile CustomerPhone` â‡’ **chá»‰ Mobile**,
    //     ngÆ°á»£c háº³n luáº­t lÆ°á»›i. (#317 bá»• sung â€” #316 ghi "ba luáº­t" lĂ  **THIáº¾U Má»˜T**.)
    //   â‡’ **Bá»N** luáº­t khĂ¡c nhau cho cĂ¹ng khĂ¡i niá»‡m "sá»‘ Ä‘iá»‡n thoáº¡i khĂ¡ch". Äá»«ng gom má»™t helper dĂ¹ng chung.
    //
    // â ï¸ BáºªY Äáº¶T TĂN cá»§a nguá»“n: `Inventory.Quote.cs:2047` Ä‘áº·t alias lĂ  **`cusMobile`** cho giĂ¡ trá»‹
    //   `isnull(cus.Tel, cus.mobile)` â€” tĂªn nĂ³i "mobile" nhÆ°ng giĂ¡ trá»‹ **Æ°u tiĂªn Tel**. Äá»c tĂªn mĂ  suy ra cá»™t
    //   lĂ  sai (cĂ¹ng lá»›p `C0-â€¦tricesimusoctavus`).
    // â ï¸ `Customer.cs:17839` cĂ²n bá»c `Replace(â€¦, ' ', '')` â€” **bá» khoáº£ng tráº¯ng** trong sá»‘, chá»‰ á»Ÿ chá»— Ä‘Ă³.

    // Sá»‘ Ä‘iá»‡n thoáº¡i HIá»‚N THá» theo nguá»“n: bĂ n trÆ°á»›c, di Ä‘á»™ng sau.
    internal static string? CusDisplayPhone(string? tel, string? mobile)
        => !string.IsNullOrWhiteSpace(tel) ? tel : (!string.IsNullOrWhiteSpace(mobile) ? mobile : null);

    // Biáº¿n thá»ƒ BA Cáº¤P (lá»‹ch háº¹n / TVO / WH): thĂªm ÄT ngÆ°á»i liĂªn há»‡ lĂ m dá»± phĂ²ng cuá»‘i.
    internal static string? CusDisplayPhone3(string? tel, string? mobile, string? contTel)
        => CusDisplayPhone(tel, mobile) ?? (!string.IsNullOrWhiteSpace(contTel) ? contTel : null);


    // ===== ChÄƒm sĂ³c khĂ¡ch hĂ ng (Ser_CustomerCare â€” port 1:1 FrmCustomerCare) =====
    // #220 parity: mĂ£ loáº¡i phiáº¿u CSKH Ä‘Ăºng `TConst.SerCareType` (Const.Main.cs:349) â€” viáº¿t THÆ¯á»œNG.
    internal static readonly string[] _careTypes = { "24h", "72h", "dob", "man" };


    /// <summary>
    /// Chuáº©n hoĂ¡ ngĂ y sinh nháº­t vá» NÄ‚M HIá»†N Táº I Ä‘Ăºng nhÆ° nguá»“n.
    /// đŸ”´ Luáº­t ngĂ y nhuáº­n: sinh nháº­t 29/02 mĂ  nÄƒm nay KHĂ”NG nhuáº­n thĂ¬ lĂ¹i vá» 28/02
    /// (nguá»“n dĂ¹ng `date.AddDays(-1).Day`). Thiáº¿u luáº­t nĂ y thĂ¬ dá»±ng DateTime 29/02 cá»§a nÄƒm thÆ°á»ng sáº½ NĂ‰M Lá»–I.
    /// </summary>
    internal static DateTime NormalizeBirthdayToCurrentYear(DateTime birthday)
    {
        var currentYear = DateTime.Today.Year;
        if (birthday.Month == 2 && birthday.Day == 29 && !DateTime.IsLeapYear(currentYear))
            return new DateTime(currentYear, 2, birthday.AddDays(-1).Day);
        return new DateTime(currentYear, birthday.Month, birthday.Day);
    }


    // ===== CSKH nhĂ¢n dá»‹p SINH NHáº¬T (Ser_CustomerCareBth â€” port 1:1 FrmCSCCustomerCareDOB, TCMotor DMSCarSv/Customer) =====
    // TWIN: WS gá»i Ser_CustomerCareBth_Get / _Create / _Update / _Delete (báº£n tráº§n, khĂ´ng háº­u tá»‘ ngĂ y).

    // Tráº¡ng thĂ¡i liĂªn há»‡ RIĂNG cá»§a luá»“ng sinh nháº­t â€” KHĂC bá»™ PEND/CINFB/CIFB/REJ cá»§a CSKH sau dá»‹ch vá»¥.
    internal static readonly Dictionary<string, string> birthdayCareStatusTexts = new Dictionary<string, string>
    {
        ["0"] = "ChÆ°a liĂªn há»‡",
        ["1"] = "ÄĂ£ liĂªn há»‡",
        ["2"] = "KhĂ´ng liĂªn há»‡",
    };


    // ===== Kháº£o sĂ¡t CSKH sau dá»‹ch vá»¥ (Ser_CustomerCare24h/72h â€” port 1:1 FrmCSCCustomerCare24h/72h, TCMotor DMSCarSv/Customer) =====
    // Bá»™ 6 cĂ¢u há»i + 3 nĂºt káº¿t thĂºc: "ÄĂ£ liĂªn há»‡, chÆ°a pháº£n há»“i" / "ÄĂ£ liĂªn há»‡, Ä‘Ă£ pháº£n há»“i" / "KhĂ´ng liĂªn há»‡".
    // Cáº£ 3 nĂºt gá»i CĂ™NG má»™t hĂ m biz Ser_CustomerCare24h, chá»‰ khĂ¡c mĂ£ tráº¡ng thĂ¡i truyá»n vĂ o.

    // MĂ£ tráº¡ng thĂ¡i CSKH Ä‘Ăºng nguá»“n (TERP.Constants SerCareStatus) â€” KHĂ”NG gá»™p, vĂ¬ "chÆ°a pháº£n há»“i"
    // vĂ  "Ä‘Ă£ pháº£n há»“i" lĂ  hai káº¿t quáº£ nghiá»‡p vá»¥ khĂ¡c nhau dĂ¹ng Ä‘á»ƒ cháº¥m cháº¥t lÆ°á»£ng dá»‹ch vá»¥.
    internal static readonly Dictionary<string, string> careSurveyStatusTexts = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        ["PEND"]  = "ChÆ°a liĂªn há»‡",
        ["CINFB"] = "ÄĂ£ liĂªn há»‡, chÆ°a pháº£n há»“i",
        ["CIFB"]  = "ÄĂ£ liĂªn há»‡, Ä‘Ă£ pháº£n há»“i",
        ["REJ"]   = "KhĂ´ng liĂªn há»‡",
    };


    // ÄĂ¡p Ă¡n há»£p lá»‡ cá»§a tá»«ng cĂ¢u há»i â€” Ä‘Ăºng danh sĂ¡ch RadioGroupItem mĂ  form náº¡p tá»« SerCusCare72hQA.
    // Form gá»‘c chá»‰ cho chá»n trong danh sĂ¡ch nĂªn khĂ´ng thá»ƒ nháº­p bá»«a; API pháº£i tá»± kiá»ƒm á»Ÿ server.
    internal static readonly Dictionary<string, string[]> careSurveyAnswerOptions = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase)
    {
        ["YourCarProblem"] = new[] { "YourCarProblem_Yes", "YourCarProblem_No" },
        ["YourSatisfyQSv"] = new[] { "YourSatisfyQSv_Yes", "YourSatisfyQSv_No", "YourSatisfyQSv_Consider" },
        ["FyourCSSH"]      = new[] { "FyourCSSH_OK", "FyourCSSH_Nomarl", "FyourCSSH_No", "FyourCSSH_Other" },
        ["YourRIWN"]       = new[] { "YourRIWN_Yes", "YourRIWN_No" },
        ["WFBasicNeeds"]   = new[] { "WFBasicNeeds_OK", "WFBasicNeeds_Nomarl", "WFBasicNeeds_No", "WFBasicNeeds_Other" },
    };


    // ===== ChÄƒm sĂ³c KH chÆ°Æ¡ng trĂ¬nh MACE hĂ£ng (CustomerCareMace â€” port 1:1 FrmCustomerCareMace/Update/ApointDate, TCMotor DMSCarSv/Customer) =====
    // #373 TConst.SerCareMaceStatus: "0" ChÆ°a liĂªn há»‡ Â· "1" ÄĂ£ liĂªn há»‡ Â· "2" KhĂ´ng liĂªn há»‡. TĂªn cÅ© váº«n nháº­n Ä‘á»ƒ khĂ´ng vá»¡ client.
    internal static string MaceCode(string? v) => (v ?? "").Trim() switch { "Pending" => "0", "Contacted" => "1", "NotContacted" => "2", var x => x };


    // ===== Phiáº¿u xuáº¥t kho phá»¥ tĂ¹ng (Ser_Inv_StockOut â€” port 1:1 FrmStockOutCreate), TRá»ª tá»“n PartStock =====
    // ===== đŸ”´ #264 LOáº I XUáº¤T + NHĂƒN + khá»‘i Váº¬N CHUYá»‚N/ÄIá»€U CHá»ˆNH â€” `TblSerInvStockOut` =====
    // DbDefine.cs:1257-1303 (md5 `d373e758` â€” KHá»P 2 mĂ¡y), tĂ¬m qua sweep `sweep_tblconst_tail.js` (#261).
    //
    // đŸ”´ VOCABULARY LOáº I XUáº¤T â€” mĂ£ **NGÆ¯á»¢C TRá»°C GIĂC**, Ä‘á»c ká»¹ káº»o gĂ¡n nháº§m:
    //     `StockOutTypeServiceValue = "1"` â‡’ **Xuáº¥t dá»‹ch vá»¥**
    //     `StockOutTypeNormalValue  = "2"` â‡’ **Xuáº¥t thÆ°á»ng**
    //   (sá»‘ nhá» hÆ¡n KHĂ”NG pháº£i loáº¡i "thÆ°á»ng" â€” cĂ¹ng báº«y vá»›i `DeliveryFormCode.BAOHANH = "2"` á»Ÿ #240.)
    // đŸ”´ VOCABULARY TRáº NG THĂI (:1288-1298): "0" Má»›i (`StatusNewValue`, KHĂ”NG cĂ³ Text) Â· "1" Má»›i táº¡o Â·
    //   "2" Tiáº¿n hĂ nh Â· "3" Káº¿t thĂºc Â· "4" ÄĂ£ Ä‘iá»u chá»‰nh Â· "5" ÄĂ£ há»§y.
    //   â ï¸ MĂ£ "0" cĂ³ Value nhÆ°ng **KHĂ”NG cĂ³ Text** â‡’ nguá»“n khĂ´ng hiá»ƒn thá»‹ nhĂ£n cho nĂ³.
    // â ï¸ Nguá»“n lÆ°u **Cáº¢ NHĂƒN** trong DB: `StatusText` vĂ  `StockOutTypeText` â€” khĂ´ng chá»‰ mĂ£.
    internal static readonly Dictionary<string, string> stockOutTypeNames = new Dictionary<string, string>
    {
        ["1"] = "Xuáº¥t dá»‹ch vá»¥",   // StockOutTypeServiceValue/Text
        ["2"] = "Xuáº¥t thÆ°á»ng",    // StockOutTypeNormalValue/Text
    };


    // ===== đŸ”´ #288 Tráº¡ng thĂ¡i PHIáº¾U XUáº¤T nhĂ¬n tá»« MĂ€N BĂO GIĂ â€” nhĂ£n KHĂC Háº²N mĂ n phiáº¿u xuáº¥t =====
    // Nguá»“n: `BizCarSv.Inventory.Quote.cs:1530-1534` (láº·p láº¡i á»Ÿ `:1817`), Ä‘á»c CĂ™NG cá»™t
    //   `Ser_Inv_StockOut.Status` nhÆ°ng gĂ¡n nhĂ£n khĂ¡c â€” Ä‘Ăºng luáº­t "nhĂ£n theo MĂ€N" Ä‘Ă£ rĂºt á»Ÿ #286.
    //
    // | mĂ£ | mĂ n PHIáº¾U XUáº¤T (#264) | mĂ n BĂO GIĂ (#288) |
    // |----|----------------------|--------------------|
    // | `NULL` | (khĂ´ng cĂ³ nhĂ£n)      | **"Má»›i táº¡o"** â† nghÄ©a: **CHÆ¯A láº­p phiáº¿u xuáº¥t nĂ o** |
    // | `1` | "Má»›i táº¡o"            | **"ÄĂ£ táº¡o phiáº¿u xuáº¥t"** |
    // | `2` | "Tiáº¿n hĂ nh"          | **(khĂ´ng cĂ³ nhĂ£n â‡’ NULL)** |
    // | `3` | "Káº¿t thĂºc"           | "ÄĂ£ xuáº¥t" |
    // | `4` | "ÄĂ£ Ä‘iá»u chá»‰nh"      | "ÄĂ£ Ä‘iá»u chá»‰nh phiáº¿u xuáº¥t" |
    // | `5` | "ÄĂ£ há»§y"             | "ÄĂ£ há»§y phiáº¿u xuáº¥t" |
    //
    // đŸ”´ HAI Ä‘iá»ƒm dá»… port sai:
    //   1. MĂ n bĂ¡o giĂ¡ **diá»…n giáº£i NULL thĂ nh má»™t tráº¡ng thĂ¡i nghiá»‡p vá»¥** ("chÆ°a láº­p phiáº¿u xuáº¥t") â€” NULL á»Ÿ Ä‘Ă¢y
    //      KHĂ”NG pháº£i "thiáº¿u dá»¯ liá»‡u". Bá» nhĂ¡nh `is null` lĂ  máº¥t háº³n tráº¡ng thĂ¡i Ä‘áº§u tiĂªn cá»§a luá»“ng.
    //   2. MĂ£ `2` **nháº£y cĂ³c**: mĂ n bĂ¡o giĂ¡ khĂ´ng cĂ³ nhĂ¡nh cho nĂ³ â‡’ tráº£ NULL. Äá»«ng "Ä‘iá»n cho Ä‘á»§".
    //   â‡’ CĂ¹ng má»™t mĂ£ `1`: mĂ n phiáº¿u xuáº¥t Ä‘á»c lĂ  "Má»›i táº¡o", mĂ n bĂ¡o giĂ¡ Ä‘á»c lĂ  "ÄĂ£ táº¡o phiáº¿u xuáº¥t" â€” hai cĂ¢u
    //     nĂ³i vá» hai chá»§ thá»ƒ khĂ¡c nhau (phiáº¿u vs bĂ¡o giĂ¡), khĂ´ng mĂ¢u thuáº«n.
    internal static readonly Dictionary<string, Dictionary<string, string>> stockOutStatusNamesByScreen = new Dictionary<string, Dictionary<string, string>>
    {
        // MĂ n PHIáº¾U XUáº¤T (Ser_Inv_StockOut) â€” #264.
        ["stockout"] = new()
        {
            ["1"] = "Má»›i táº¡o", ["2"] = "Tiáº¿n hĂ nh", ["3"] = "Káº¿t thĂºc",
            ["4"] = "ÄĂ£ Ä‘iá»u chá»‰nh", ["5"] = "ÄĂ£ há»§y",
        },
        // MĂ n BĂO GIĂ sá»­a chá»¯a nhĂ¬n sang phiáº¿u xuáº¥t â€” Inventory.Quote.cs.
        // KhoĂ¡ "(null)" lĂ  quy Æ°á»›c cá»§a port cho nhĂ¡nh `so.Status is null` cá»§a nguá»“n.
        ["quote"] = new()
        {
            ["(null)"] = "Má»›i táº¡o",
            ["1"] = "ÄĂ£ táº¡o phiáº¿u xuáº¥t",
            ["3"] = "ÄĂ£ xuáº¥t",
            ["4"] = "ÄĂ£ Ä‘iá»u chá»‰nh phiáº¿u xuáº¥t",
            ["5"] = "ÄĂ£ há»§y phiáº¿u xuáº¥t",
        },
    };


    // Giá»¯ tĂªn cÅ© cho cĂ¡c chá»— Ä‘Ă£ dĂ¹ng: máº·c Ä‘á»‹nh lĂ  báº£ng cá»§a mĂ n PHIáº¾U XUáº¤T.
    internal static readonly Dictionary<string, string> stockOutStatusNames = stockOutStatusNamesByScreen["stockout"];


    // Tra nhĂ£n theo mĂ n â€” nguá»“n KHĂ”NG cĂ³ nhĂ¡nh ELSE â‡’ mĂ£ láº¡ tráº£ NULL, khĂ´ng pháº£i chuá»—i rá»—ng.
    internal static string? StockOutStatusName(string screen, string? code)
    {
        if (!stockOutStatusNamesByScreen.TryGetValue(screen, out var map)) return null;
        var key = string.IsNullOrWhiteSpace(code) ? "(null)" : code!.Trim();
        return map.TryGetValue(key, out var n) ? n : null;
    }


    // ===== đŸ”´ #304 Äá»’NG Bá»˜ PHIáº¾U XUáº¤T SANG VELOCA (`OSVeloca_Ser_Inv_StockOut_*`) â€” chÆ°a tá»«ng port =====
    // Nguá»“n: `BizCarSv.Inventory.StockOut.cs`; WS cĂ³ **7** WebMethod cho trá»¥c nĂ y (StockIn 3 + StockOut 4).
    // TRACE TWIN: WS `:17685` gá»i `..._GetByStockOutID_New20240606` â‡’ báº£n `_GetByStockOutID` (`:18670`) CHáº¾T.
    //
    // đŸ”´ LUáº¬T GIá»œ UTC â€” **CHá»ˆ Ă¡p cho trá»¥c Veloca/OS, KHĂ”NG Ă¡p cho HCC**:
    //   Nguá»“n viáº¿t `CONVERT(varchar, DateAdd(hh, -7, X), 20) â€¦UTC` á»Ÿ **49 chá»—** (StockIn 4 Â· StockOut 4 Â·
    //   ZTemp 41) â‡’ má»i trÆ°á»ng tĂªn `*UTC` cá»§a trá»¥c nĂ y = **giá» Ä‘á»‹a phÆ°Æ¡ng TRá»ª 7** (VN = UTC+7).
    //   â ï¸ NgÆ°á»£c láº¡i `HCCIntergration/BizCarSv.HCC.cs` **KHĂ”NG cĂ³ láº¥y má»™t** `DateAdd(hh,-7)` nĂ o â‡’ payload HCC
    //     gá»­i **giá» Ä‘á»‹a phÆ°Æ¡ng** dĂ¹ tĂªn trÆ°á»ng cÅ©ng lĂ  `â€¦DTimeUTC`. Hai trá»¥c, hai luáº­t â€” **Ä‘á»«ng Ă¡p Ä‘áº¡i trĂ **.
    //     (VĂ¬ váº­y `AppointmentDTimeUTC` vĂ  `DeliveryDTimeUTC` Ä‘Ă£ port á»Ÿ cĂ¡c vĂ²ng trÆ°á»›c lĂ  ÄĂNG, giá»¯ nguyĂªn.)
    internal static string? VelocaUtc(DateTime? v) => v?.AddHours(-7).ToString("yyyy-MM-dd HH:mm:ss");


    // đŸ”´ Báº¢N Äá»’ Äáº I LĂ â†’ KHO gĂµ Cá»¨NG trong SQL nguá»“n, kĂ¨m chĂº thĂ­ch cá»§a tĂ¡c giáº£:
    //   *"20240401. HuongTTT: Code nĂ y xá»­ lĂ½ cho trÆ°á»ng há»£p PX khĂ´ng truyá»n vĂ o MĂ£ kho -> Sau khi NC cho PX
    //     truyá»n vĂ o mĂ£ kho thĂ¬ rem Ä‘oáº¡n nĂ y láº¡i."*
    //   â‡’ Ä‘Ă¢y lĂ  **giáº£i phĂ¡p Táº M cĂ³ háº¡n dĂ¹ng**, tĂ¡c giáº£ nĂ³i rĂµ sáº½ bá». Báº£n Ä‘Ăºng (Ä‘á»c `Ser_Inv_Stock` /
    //   `Ser_Mst_Location`) náº±m ngay trĂªn nhÆ°ng **Ä‘ang bá»‹ comment**. Theo luáº­t B port DĂ’NG ÄANG CHáº Y,
    //   Ä‘á»“ng thá»i ghi láº¡i Ă½ Ä‘á»‹nh Ä‘á»ƒ vĂ²ng sau biáº¿t Ä‘Æ°á»ng thay.
    //   â ï¸ `else` gá»™p **má»i Ä‘áº¡i lĂ½ khĂ¡c** vá» `PTDL` â€” blacklist, khĂ´ng pháº£i whitelist.
    internal static readonly Dictionary<string, string> velocaDealerInv = new Dictionary<string, string>
    {
        ["VN029"] = "PTDL",     // ÄĂ´ng ÄĂ´
        ["VN068"] = "PTDL",     // ÄĂ´ng Anh
        ["V3601"] = "KHOTONG",  // Lam Kinh
        ["VN012"] = "PTHD",     // Háº£i PhĂ²ng
        ["VN063"] = "PTDL",     // Ninh BĂ¬nh
    };

    internal static string VelocaInvCode(Dictionary<string, string> m, string? dealer)
        => dealer is not null && m.TryGetValue(dealer, out var v) ? v : "PTDL";   // else cá»§a nguá»“n


    // ===== Phiáº¿u nháº­p kho phá»¥ tĂ¹ng (Ser_Inv_StockIn â€” port 1:1 FrmStockInCreate) + tá»“n kho PartStock =====
    // â ï¸ KHĂ”NG khai láº¡i `/api/stockdocs/statuses` á»Ÿ Ä‘Ă¢y: endpoint Ä‘Ă³ ÄĂƒ CĂ“ (~Program.cs:5817) phá»¥c vá»¥ cá»¥m
    //    `ServiceStockIn` â€” vĂ  cá»¥m Ä‘Ă³ port **CĂ™NG má»™t báº£ng nguá»“n `Ser_Inv_StockIn`** vá»›i `PartStockIn` dÆ°á»›i Ä‘Ă¢y
    //    (`TblSerInvStockIn` chá»‰ lĂ  lá»›p háº±ng TĂN Cá»˜T phĂ­a client, khĂ´ng pháº£i báº£ng thá»© hai).
    //    â‡’ Ná»£ Gá»˜P 2 entity trĂ¹ng, Ä‘Ă£ ghi sá»•; khĂ´ng gá»™p vá»™i vĂ¬ nhiá»u bĂ¡o cĂ¡o Ä‘ang Ä‘á»c `ServiceStockIn`.
    // ===== đŸ”´ #265 NHáº¬P KHO â€” `TblSerInvStockIn` (DbDefine.cs:1122-1160) =====
    // md5 `d373e758` â€” KHá»P 2 mĂ¡y; tĂ¬m qua sweep `sweep_tblconst_tail.js` (#261).
    //
    // VOCABULARY TRáº NG THĂI (:1150-1160) â€” **5 mĂ£, Ä‘á»u cĂ³ cáº·p Value+Text**:
    //   "1" Má»›i táº¡o Â· "2" Tiáº¿n hĂ nh Â· "3" Káº¿t thĂºc Â· "4" ÄĂ£ Ä‘iá»u chá»‰nh Â· "5" ÄĂ£ há»§y
    // â ï¸ KHĂC phiáº¿u XUáº¤T (#264): phiáº¿u xuáº¥t cĂ²n cĂ³ `StatusNewValue = "0"` (khĂ´ng cĂ³ Text); phiáº¿u nháº­p **khĂ´ng cĂ³**
    //    mĂ£ 0. Hai báº£ng gáº§n giá»‘ng nhÆ°ng bá»™ mĂ£ KHĂ”NG báº±ng nhau â€” Ä‘á»«ng dĂ¹ng chung báº£ng nhĂ£n.
    // â ï¸ Nguá»“n viáº¿t `StatusAdjusmentValue` (thiáº¿u chá»¯ "t": Adjus**ment**) â€” lá»—i chĂ­nh táº£ cá»§a nguá»“n, giá»¯ nguyĂªn
    //    khi grep; giĂ¡ trá»‹ váº«n lĂ  "4".
    internal static readonly Dictionary<string, string> stockInStatusNames = new Dictionary<string, string>
    {
        ["1"] = "Má»›i táº¡o", ["2"] = "Tiáº¿n hĂ nh", ["3"] = "Káº¿t thĂºc",
        ["4"] = "ÄĂ£ Ä‘iá»u chá»‰nh", ["5"] = "ÄĂ£ há»§y",
    };


    // #411 Cáº­p nháº­t tráº¡ng thĂ¡i Ä‘Æ¡n Ä‘áº·t PT Ä‘áº¡i lĂ½ theo nháº­p kho â€” `UpdatePurchaseOrderStatus` (PartOrder.cs:3590):
    //   Status = tham sá»‘; "3" Káº¿t thĂºc â‡’ FinishDate = hĂ´m nay, tráº¡ng thĂ¡i khĂ¡c â‡’ FinishDate = NULL; LogLU*.
    internal static void SerPartOrderSetStatus(SerPartOrder o, string status, string who)
    {
        o.Status = status; o.FinishDate = status == "3" ? DateTime.Today : null; o.LogLUDateTime = DateTime.Now; o.LogLUBy = who;
    }

    // #411 Cá»™ng / trá»« DeliveryQuantity cá»§a Ä‘Æ¡n theo dĂ²ng phiáº¿u nháº­p cĂ¹ng mĂ£ phá»¥ tĂ¹ng.
    //   Káº¾T THĂC phiáº¿u (`SerStockInStatusUpdateToFinished_New20200118`, StockIn.cs:4147 â€” WS LIVE): má»—i dĂ²ng Ä‘Æ¡n Ă— má»—i dĂ²ng phiáº¿u cĂ¹ng PartId
    //     â‡’ DeliveryQuantity += SL, LastDateDelivery = hĂ´m nay; isAbleToFinish = má»i dĂ²ng cĂ²n láº¡i â‰¤ 0; cĂ³ cáº­p nháº­t â‡’ "3" hoáº·c "2".
    //   HUá»¶ phiáº¿u (`SerStockInReject`, :4689 â€” Issue 968): DeliveryQuantity âˆ’= SL (khĂ´ng Ă¢m; â‰¤ 0 â‡’ 0); LastDateDelivery = 0 â‡’ NULL,
    //     cĂ²n láº¡i â‡’ StockInDate Má»I NHáº¤T cá»§a phiáº¿u Káº¿t thĂºc khĂ¡c cĂ¹ng Ä‘Æ¡n cĂ³ mĂ£ Ä‘Ă³; tráº¡ng thĂ¡i: Ä‘á»§ â‡’ "3", khĂ´ng dĂ²ng nĂ o Ä‘Ă£ giao â‡’ "CONF"
    //     (lĂ¹i vá» XĂ¡c nháº­n), cĂ²n láº¡i â‡’ "2".
    //   So mĂ£: nguá»“n so chuá»—i chĂ­nh xĂ¡c; MiniHTC viáº¿t hoa mĂ£ á»Ÿ phiáº¿u nháº­p â‡’ so khĂ´ng phĂ¢n biá»‡t hoa thÆ°á»ng.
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


    // ===== Phiáº¿u tiáº¿p nháº­n xe dá»‹ch vá»¥ (Ser_ReceptionF â€” port 1:1 FrmSerReceptionFMng) =====
    // #355 parity 1:1 TCMotor DMSCarSv V20 (BizCarSv.Tab.cs):
    //   Â· Táº¡o  = `Ser_ReceptionF_ReceptionX_New20210704` (:10599; WS Ser_ReceptionF_Reception â†’ _New20210704). Ghi 23 cá»™t Ser_ReceptionF
    //     (ReceptionFStatus = P, DeliveryDateTime/By NULL, LU* = Log* = lĂºc táº¡o) + Ser_ReceptionFDtl (ReceptionFStatusDtl = P)
    //     + Ser_ReceptionFAttachFile. Kiá»ƒm: Mst_Dealer tá»“n táº¡i + active Â· CheckExistCarID (Ser_Car) Â· LevelOfInspection âˆˆ {1,2,3}.
    //   Â· Giao xe = `Ser_ReceptionF_DeliveryX_New20180921` (:11673): phiáº¿u PHáº¢I Ä‘ang P â‡’ A; DeliveryDateTime/By, BodyPaintFilePath,
    //     Remark, LU*/Log*; dĂ²ng Dtl gá»­i lĂªn: DeliveryAudStatus (StdFlag), ReceptionFStatusDtl = A, Remark (ghi Ä‘Ă¨, ká»ƒ cáº£ rá»—ng); chĂ¨n file.
    //     â ï¸ Nguá»“n KHĂ”NG Ä‘Ă²i Ä‘Ă£ cĂ³ RO â€” port cÅ© cháº·n "ChÆ°a gáº¯n RO" lĂ  luáº­t tá»± Ä‘áº·t â‡’ bá».
    //   Â· XoĂ¡ = `Ser_ReceptionF_DeleteX_New20180921` (BizCarSv.ZTemp.cs:18153 â€” ZTemp nhÆ°ng LIVE): phiáº¿u pháº£i tá»“n táº¡i; Ä‘Ă£ cĂ³ RO
    //     â‡’ `Ser_ReceptionF_DeleteX_ExistRONotDeleter` (FrmSerReceptionFMng.btnDelete: "KhĂ´ng thá»ƒ xĂ³a phiáº¿u â€¦ Ä‘Ă£ táº¡o bĂ¡o giĂ¡!");
    //     xoĂ¡ AttachFile â†’ Dtl â†’ Ä‘áº§u phiáº¿u.
    //   â ï¸ Quirk nguá»“n ghi nháº­n, KHĂ”NG sá»­a: Ser_Mst_ReceptionFAudit_CheckDB gá»i KHĂ”NG truyá»n mĂ£ Ä‘áº§u má»¥c â‡’ khĂ´ng kiá»ƒm mĂ£ tá»«ng dĂ²ng.
    internal static string RcpFlag(string? v) { var x = (v ?? "").Trim(); return x == "" || x == "0" ? "0" : "1"; }   // TUtils.StandardizeFlag


    // ===== Lá»‡nh sá»­a chá»¯a RO (Ser_RO â€” port 1:1 FrmRepairOrder, TCMotor DMSCarSv) =====
    // Luá»“ng chĂ­nh cá»§a lá»‡nh sá»­a chá»¯a (6 bÆ°á»›c Ä‘i tháº³ng).
    internal static readonly string[] _roFlow = { "HRO", "INGA", "RPRD", "CEND", "PAID", "FNS" };


    // đŸ”´ Bá»™ tráº¡ng thĂ¡i Äáº¦Y Äá»¦ cá»§a nguá»“n (TConst.Ser_ROStatus) â€” port cÅ© má»›i cĂ³ 6/12.
    // SĂ¡u tráº¡ng thĂ¡i NGOĂ€I luá»“ng tháº³ng nhÆ°ng cĂ³ tháº­t trong nghiá»‡p vá»¥ xÆ°á»Ÿng:
    //   Created (CRE) Â· PrintedQuote (PRT) Â· Wait4Part (W4P) Â· HasPart (HPA) Â· Rejected (REJ) Â· NotResponding (NORE)
    // Thiáº¿u chĂºng thĂ¬ KHĂ”NG diá»…n táº£ Ä‘Æ°á»£c: RO má»›i táº¡o chÆ°a láº­p lá»‡nh, RO chá» phá»¥ tĂ¹ng, vĂ  Ä‘áº·c biá»‡t lĂ  HUá»¶ RO.
    internal static readonly Dictionary<string, string> roStatusSourceCodes = new Dictionary<string, string>
    {
        ["Created"] = "CRE",            // Má»›i táº¡o
        ["PrintedQuote"] = "PRT",       // In bĂ¡o giĂ¡
        ["Wait4Part"] = "W4P",          // Äá»£i phá»¥ tĂ¹ng
        ["HasPart"] = "HPA",            // ÄĂ£ cĂ³ phá»¥ tĂ¹ng
        ["HasRO"] = "HRO",              // Láº­p lá»‡nh sá»­a chá»¯a
        ["Rejected"] = "REJ",           // Huá»·
        ["InGarage"] = "INGA",          // VĂ o sá»­a chá»¯a
        ["CheckEnd"] = "CEND",          // Kiá»ƒm tra cuá»‘i cĂ¹ng
        ["Repaired"] = "RPRD",          // Sá»­a xong
        ["Paid"] = "PAID",              // ÄĂ£ thanh toĂ¡n
        ["Finished"] = "FNS",           // ÄĂ£ hoĂ n thĂ nh
        ["NotResponding"] = "NORE",     // ChÆ°a dĂ¹ng
    };

    // #376 Ser_RO.Status LÆ¯U MĂƒ nguá»“n; tĂªn cÅ© (khoĂ¡ cá»§a roStatusSourceCodes) váº«n nháº­n qua RoCode Ä‘á»ƒ khĂ´ng vá»¡ client.
    internal static string RoCode(string? v) => (v ?? "").Trim() switch
    {
        "Created" => "CRE", "PrintedQuote" => "PRT", "Wait4Part" => "W4P", "HasPart" => "HPA", "HasRO" => "HRO", "Rejected" => "REJ",
        "InGarage" => "INGA", "CheckEnd" => "CEND", "Repaired" => "RPRD", "Paid" => "PAID", "Finished" => "FNS", "NotResponding" => "NORE", var x => x
    };


    // NhĂ³m tráº¡ng thĂ¡i dĂ¹ng Ä‘á»ƒ TĂŒM KIáº¾M (TConst.Ser_RO_Stage4Search) â€” KHĂ”NG suy Ä‘Æ°á»£c tá»« luá»“ng:
    // â ï¸ "Sá»­a xong" gá»“m Cáº¢ `Paid`; vĂ  nhĂ³m "Há»§y, Háº¹n láº¡i" gá»“m Wait4Part/HasPart/NotResponding
    //    nhÆ°ng KHĂ”NG gá»“m `Rejected` â€” Ä‘Ăºng nguyĂªn vÄƒn nguá»“n, khĂ´ng tá»± sáº¯p láº¡i cho "há»£p lĂ½".
    internal static readonly Dictionary<string, string[]> roStage4Search = new Dictionary<string, string[]>
    {
        ["Wait4Repair"] = new[] { "CRE", "PRT", "HRO" },   // Chá» sá»­a (CRE,PRT,HRO)
        ["Repairing"] = new[] { "INGA" },                             // Äang sá»­a (INGA)
        ["Repaired"] = new[] { "RPRD", "PAID" },                      // Sá»­a xong (RPRD,PAID)
        ["Finished"] = new[] { "FNS" },                              // ÄĂ£ giao xe (FNS)
        ["Cancel"] = new[] { "W4P", "HPA", "NORE" },    // Há»§y, Háº¹n láº¡i (W4P,HPA,NORE)
    };


    /// <summary>
    /// RO Ä‘Æ°á»£c coi lĂ  ÄĂƒ HOĂ€N Táº¤T (cÄƒn cá»© sinh chÄƒm sĂ³c khĂ¡ch hĂ ng, thá»‘ng kĂª xe Ä‘Ă£ lĂ m dá»‹ch vá»¥).
    /// Nguá»“n dĂ¹ng Ä‘Ăºng cáº·p `ro.Status in ('PAID','FNS')` â€” KHĂ”NG pháº£i chá»‰ má»—i "FNS".
    /// </summary>
    internal static readonly string[] roCompletedStatuses = { "PAID", "FNS" };


    // Danh má»¥c tráº¡ng thĂ¡i RO + nhĂ³m tĂ¬m kiáº¿m, Ä‘á»ƒ client dá»±ng bá»™ lá»c Ä‘Ăºng nhÆ° WinForm.
    // ===== đŸ”´ #284 NHĂƒN HIá»‚N THá» TRáº NG THĂI LSC â€” `StatusName` (khĂ¡c NHĂ“M TĂŒM KIáº¾M Ä‘Ă£ port) =====
    // Nguá»“n: `DMSCarSv/TERP.BizCarSv/BizCarSv.Service.RO.cs:1327-1340`, viáº¿t THáº²NG trong SQL cá»§a
    //   `Ser_RO_GetStatusList02_GetClaimX_New20230220`.
    // đŸ†• TĂ¬m ra nhá» **sweep luáº­t che `ELSE '******'`** (sinh tá»« #283): quĂ©t cáº£ DMSCarSv + 2010.HTC Ä‘Æ°á»£c
    //   **24 hit** (sau khi loáº¡i file cháº¿t) â€” táº¥t cáº£ thuá»™c há» `Ser_RO_GetStatusList02*`, tá»©c **cĂ¹ng má»™t mĂ n**
    //   vá»›i cĂ¡i iCIC Ä‘Ă£ port á»Ÿ #283. NhĂ¡nh 2010.HTC `ERP.V15.DataWH.Release.2025`: **0 hit**.
    // âœ… TRACE TWIN: WS `WSCarSv.asmx.cs:10149` gá»i `Ser_RO_GetStatusList02_New20230220` â‡’ báº£n tráº§n
    //   (`Service01.cs:1214`) vĂ  `_WH` (`WH.cs:30391`) CHáº¾T.
    //
    // đŸ”´ HAI Báº¢NG PHĂ‚N NHĂ“M KHĂC NHAU cho HAI má»¥c Ä‘Ă­ch â€” port cÅ© má»›i cĂ³ má»™t:
    //   â€¢ `roStage4Search` (Ä‘Ă£ cĂ³): nhĂ³m Ä‘á»ƒ **TĂŒM KIáº¾M**, gá»™p `Repaired + Paid` vĂ o "Sá»­a xong".
    //   â€¢ `roStatusDisplayNames` (Má»I): nhĂ£n Ä‘á»ƒ **HIá»‚N THá»**, **TĂCH RIĂNG** `PAID` = "Thanh toĂ¡n xong".
    //     Nguá»“n ghi chĂº ngay táº¡i dĂ²ng: *"Issue 981: [Tráº¡ng thĂ¡i bĂ¡o giĂ¡] - thĂªm tráº¡ng thĂ¡i thanh toĂ¡n xong"*
    //     â‡’ viá»‡c tĂ¡ch lĂ  **thay Ä‘á»•i nghiá»‡p vá»¥ cĂ³ sá»‘ hiá»‡u**, khĂ´ng pháº£i trĂ¹ng láº·p.
    // â ï¸ `REJ` = "Lá»‡nh há»§y" Ä‘á»©ng RIĂNG, cĂ²n "Há»§y, Háº¹n láº¡i" lĂ  `W4P/HPA/NORE` â€” khá»›p Ä‘Ăºng Ä‘iá»u Ä‘Ă£ ghi trong sá»•:
    //   nhĂ³m "Há»§y, Háº¹n láº¡i" **KHĂ”NG** gá»“m `Rejected`.
    // â ï¸ Báº£n CÅ¨ dĂ¹ng hĂ m SQL `dbo.ROStatus_GetStatusNameByCode(ro.Status)`; báº£n LIVE **viáº¿t tháº³ng CASE** â‡’
    //   báº£ng nhĂ£n chuáº©n nay náº±m trong code, khĂ´ng náº±m trong DB.
    // ===== đŸ”´ #286 ÄĂNH CHĂNH #284: nhĂ£n tráº¡ng thĂ¡i LSC lĂ  **THEO MĂ€N**, KHĂ”NG cĂ³ báº£ng toĂ n cá»¥c =====
    // #284 dá»±ng Má»˜T báº£ng nhĂ£n dĂ¹ng chung â€” SAI. QuĂ©t láº¡i nhĂ£n cá»§a riĂªng mĂ£ `W4P` trĂªn toĂ n cĂ¢y (Ä‘Ă£ loáº¡i file
    // cháº¿t) ra **BA giĂ¡ trá»‹ khĂ¡c nhau á»Ÿ BA mĂ n**, cáº£ ba Ä‘á»u LIVE:
    //   â€¢ `Ser_RO_HomeX` (`BizCarSv.Tab.cs:1379`, WS **Tab** `WSCarSvTab.asmx.cs:4048` â†’ `Home_Get`) â†’ "Äá»£i phá»¥ tĂ¹ng"
    //   â€¢ `Ser_RO_GetStatusList02_GetClaimX` (`Service.RO.cs`, WS CarSv)                              â†’ "Há»§y, Háº¹n láº¡i"
    //   â€¢ bĂ¡o cĂ¡o XUáº¤T KHO (`Inventory.StockOut.cs:18584`, WS CarSv)                                  â†’ "KhĂ´ng dĂ¹ng"
    // â‡’ cĂ¹ng má»™t mĂ£, ba nhĂ£n; dĂ¹ng chung má»™t báº£ng lĂ  hiá»ƒn thá»‹ SAI á»Ÿ hai trong ba mĂ n.
    //
    // â ï¸ Báº£ng cá»§a mĂ n Tab lĂ  báº£ng **CHI TIáº¾T NHáº¤T** (phĂ¢n biá»‡t CRE/PRT/HRO thĂ nh ba nhĂ£n khĂ¡c nhau, trong khi
    //   hai mĂ n kia gá»™p cáº£ ba thĂ nh "Chá» sá»­a") â€” nhÆ°ng KHĂ”NG Ä‘Æ°á»£c láº¥y nĂ³ lĂ m báº£ng chung.
    // â˜ ï¸ Báº£ng Tab cĂ³ Lá»–I NGUá»’N: `when 'REJ' then N'Láº­p lá»‡nh sá»­a chá»¯a'` â€” láº·p y nguyĂªn nhĂ£n cá»§a `HRO` ngay
    //   dĂ²ng trĂªn; `REJ` lĂ  **huá»·**, khĂ´ng thá»ƒ lĂ  "Láº­p lá»‡nh sá»­a chá»¯a". Giá»¯ NGUYĂN VÄ‚N (mĂ n Tab Ä‘ang hiá»‡n váº­y),
    //   Ä‘Ă¡nh dáº¥u rĂµ Ä‘á»ƒ khĂ´ng ai Ä‘á»c nhĂ£n rá»“i suy ngÆ°á»£c ra nghiá»‡p vá»¥.
    // ===== đŸ”´đŸ”´ #5904 Sá»¬A BUG THáº¬T: KHOĂ Cá»¦A BA Báº¢NG DÆ¯á»I LĂ€ TĂN CÅ¨ (`HasRO`â€¦), NHÆ¯NG `Ser_RO.Status`
    //   LÆ¯U MĂƒ NGUá»’N THáº¬T (`HRO`â€¦) â€” PHĂT HIá»†N KHI VERIFY ROUND-TRIP #5902 =====
    // #376 Ä‘Ă£ ghi "Ser_RO.Status LÆ¯U MĂƒ nguá»“n" vĂ  RoCode()/RoStatusSourceCodes á»Ÿ trĂªn Ä‘á»u map tĂªn cÅ© â†’ MĂƒ.
    // Ba báº£ng nhĂ£n nĂ y láº¡i Ä‘Æ°á»£c táº¡o báº±ng khoĂ¡ TĂN CÅ¨ (copy nguyĂªn vÄƒn tá»« #284/#286 lĂºc port, trÆ°á»›c khi #376 Ä‘á»•i
    // cĂ¡ch lÆ°u) â‡’ `RoStatusDisplayName(r.Status)`/`RoStatusDisplayNameFor(..., ro.Status)` tra báº±ng MĂƒ THáº¬T
    // (`"HRO"`) vĂ o báº£ng cĂ³ khoĂ¡ TĂN (`"HasRO"`) â‡’ KHĂ”NG BAO GIá»œ khá»›p â‡’ má»i lá»‡nh LUĂ”N hiá»‡n nhĂ£n máº·c Ä‘á»‹nh
    // "KhĂ´ng xĂ¡c Ä‘á»‹nh" (hoáº·c rá»—ng/NULL tuá»³ mĂ n) á»Ÿ Cáº¢ BA nÆ¡i dĂ¹ng báº£ng nĂ y (`/api/repairorders/status-history`,
    // `/api/repairorders/status-list` #5902, bĂ¡o cĂ¡o xuáº¥t kho `roStatusName`) â€” lá»—i cĂ¢m, khĂ´ng throw, khĂ´ng log.
    // XĂ¡c nháº­n round-trip: táº¡o RO Status="HRO" (mĂ£ tháº­t, Ä‘Ăºng cĂ¡ch má»i endpoint ghi) â†’ GET tráº£
    // `statusName:"KhĂ´ng xĂ¡c Ä‘á»‹nh"` thay vĂ¬ "Chá» sá»­a" Ä‘Ăºng nhÆ° CASE SQL cá»§a nguá»“n. Sá»¬A: Ä‘á»•i khoĂ¡ cáº£ ba báº£ng
    // sang MĂƒ THáº¬T theo Ä‘Ăºng `TERP.Constants.Const.Main.cs:172-186` (CRE/PRT/W4P/HPA/HRO/REJ/INGA/CEND/RPRD/PAID/FNS/NORE).
    // GiĂ¡ trá»‹ (nhĂ£n hiá»ƒn thá»‹) GIá»® NGUYĂN â€” chá»‰ sá»­a khoĂ¡, khĂ´ng Ä‘á»•i nghiá»‡p vá»¥ nhĂ£n.
    internal static readonly Dictionary<string, Dictionary<string, string>> roStatusDisplayNamesByScreen = new Dictionary<string, Dictionary<string, string>>
    {
        // MĂ n TRA Lá»†NH Sá»¬A CHá»®A (Ser_RO_GetStatusList02_GetClaimX) â€” dĂ¹ng cho /api/repairorders/status-history.
        ["rosearch"] = new()
        {
            ["CRE"] = "Chá» sá»­a", ["PRT"] = "Chá» sá»­a", ["HRO"] = "Chá» sá»­a",
            ["INGA"] = "Äang sá»­a", ["RPRD"] = "Sá»­a xong", ["CEND"] = "Kiá»ƒm tra cuá»‘i cĂ¹ng",
            ["PAID"] = "Thanh toĂ¡n xong",        // Issue 981 tĂ¡ch khá»i "Sá»­a xong"
            ["FNS"] = "ÄĂ£ giao xe", ["REJ"] = "Lá»‡nh há»§y",
            ["W4P"] = "Há»§y, Háº¹n láº¡i", ["HPA"] = "Há»§y, Háº¹n láº¡i", ["NORE"] = "Há»§y, Háº¹n láº¡i",
        },
        // MĂ n HOME cá»§a mĂ¡y tĂ­nh báº£ng (Ser_RO_HomeX) â€” chi tiáº¿t nháº¥t.
        ["tabhome"] = new()
        {
            ["CRE"] = "Láº­p bĂ¡o giĂ¡", ["PRT"] = "In bĂ¡o giĂ¡",
            ["W4P"] = "Äá»£i phá»¥ tĂ¹ng", ["HPA"] = "ÄĂ£ cĂ³ phá»¥ tĂ¹ng",
            ["HRO"] = "Láº­p lá»‡nh sá»­a chá»¯a",
            ["REJ"] = "Láº­p lá»‡nh sá»­a chá»¯a",   // â˜ ï¸ Lá»–I NGUá»’N, giá»¯ nguyĂªn vÄƒn (xem chĂº thĂ­ch trĂªn)
            ["INGA"] = "VĂ o sá»­a chá»¯a", ["CEND"] = "Kiá»ƒm tra cuá»‘i cĂ¹ng", ["RPRD"] = "Sá»­a xong",
            ["PAID"] = "ÄĂ£ thanh toĂ¡n", ["FNS"] = "ÄĂ£ hoĂ n thĂ nh", ["NORE"] = "ChÆ°a dĂ¹ng",
        },
        // BĂ¡o cĂ¡o XUáº¤T KHO phá»¥ tĂ¹ng (Inventory.StockOut).
        ["stockout"] = new()
        {
            ["CRE"] = "Chá» sá»­a", ["PRT"] = "Chá» sá»­a", ["HRO"] = "Chá» sá»­a",
            ["INGA"] = "Äang sá»­a", ["RPRD"] = "Sá»­a xong", ["CEND"] = "Kiá»ƒm tra cuá»‘i cĂ¹ng",
            ["PAID"] = "Thanh toĂ¡n xong", ["FNS"] = "ÄĂ£ giao xe", ["REJ"] = "Lá»‡nh há»§y",
            ["W4P"] = "KhĂ´ng dĂ¹ng", ["HPA"] = "KhĂ´ng dĂ¹ng", ["NORE"] = "KhĂ´ng dĂ¹ng",
        },
    };


    // ===== đŸ”´ #306 NHĂNH `else` KHĂC NHAU THEO MĂ€N â€” port cÅ© chá»‰ mĂ´ hĂ¬nh hoĂ¡ Má»˜T =====
    // Báº£ng `when` cá»§a ba mĂ n gáº§n giá»‘ng nhau nĂªn dá»… tÆ°á»Ÿng chá»‰ khĂ¡c tá»« vá»±ng. Thá»±c ra **káº¿t cá»¥c cho mĂ£ láº¡/NULL
    // khĂ¡c háº³n á»Ÿ cáº£ ba** (luáº­t `C0-quingentesimusquintusdecimus`: `else` lĂ  Má»˜T PHáº¦N cá»§a chá»¯ kĂ½):
    //   `rosearch`  (`Service.RO.cs:692`)                    â†’ `else N'KhĂ´ng xĂ¡c Ä‘á»‹nh'`
    //   `stockout`  (`Inventory.StockOut.cs:18587` + `:20173`) â†’ `else ''`  â† **CHUá»–I Rá»–NG**, khĂ´ng pháº£i NULL
    //   `tabhome`   (`Tab.cs:1392`)                          â†’ **KHĂ”NG cĂ³ `else`** â‡’ **NULL**
    // â‡’ cĂ¹ng má»™t mĂ£ láº¡: mĂ n nĂ y ghi "KhĂ´ng xĂ¡c Ä‘á»‹nh", mĂ n kia Ä‘á»ƒ **Ă´ trá»‘ng cĂ³ giĂ¡ trá»‹ rá»—ng**, mĂ n thá»© ba
    //   tráº£ **NULL**. TrÆ°á»›c #306 port tráº£ "KhĂ´ng xĂ¡c Ä‘á»‹nh" cho cáº£ ba â‡’ hai mĂ n sau **hiá»‡n chá»¯ mĂ  nguá»“n khĂ´ng hiá»‡n**.
    internal static readonly Dictionary<string, string?> roStatusFallbackByScreen = new Dictionary<string, string?>
    {
        ["rosearch"] = "KhĂ´ng xĂ¡c Ä‘á»‹nh",
        ["stockout"] = "",       // chuá»—i rá»—ng â€” nguá»“n viáº¿t else ''
        ["quote"] = "KhĂ´ng xĂ¡c Ä‘á»‹nh",
        ["tabhome"] = null,      // khĂ´ng cĂ³ else â‡’ NULL
    };


    // Giá»¯ tĂªn cÅ© cho cĂ¡c chá»— Ä‘Ă£ dĂ¹ng: máº·c Ä‘á»‹nh lĂ  báº£ng cá»§a mĂ n TRA LSC.
    internal static readonly Dictionary<string, string> roStatusDisplayNames = roStatusDisplayNamesByScreen["rosearch"];

    // Nguá»“n cĂ³ nhĂ¡nh `else N'KhĂ´ng xĂ¡c Ä‘á»‹nh'` â€” giá»¯ nguyĂªn, KHĂ”NG tráº£ rá»—ng.
    internal static string RoStatusDisplayName(string? st) => st is not null && roStatusDisplayNames.TryGetValue(st, out var n) ? n : "KhĂ´ng xĂ¡c Ä‘á»‹nh";


    // #306: tra nhĂ£n theo ÄĂNG mĂ n, kĂ¨m ÄĂNG nhĂ¡nh else cá»§a mĂ n Ä‘Ă³.
    internal static string? RoStatusDisplayNameFor(string screen, string? st)
    {
        var map = roStatusDisplayNamesByScreen.TryGetValue(screen, out var m) ? m : roStatusDisplayNamesByScreen["rosearch"];
        if (st is not null && map.TryGetValue(st, out var n)) return n;
        return roStatusFallbackByScreen.TryGetValue(screen, out var f) ? f : "KhĂ´ng xĂ¡c Ä‘á»‹nh";
    }


    // #286: nhĂ£n theo MĂ€N â€” `screen` nháº­n `rosearch` (máº·c Ä‘á»‹nh) Â· `tabhome` Â· `stockout`.
    // #306: tráº£ kĂ¨m **nhĂ¡nh `else` cá»§a tá»«ng mĂ n** â€” ba mĂ n ba káº¿t cá»¥c (chuá»—i "KhĂ´ng xĂ¡c Ä‘á»‹nh" / "" / null).
    // ===== đŸ”´ #318 ÄÄ‚NG NHáº¬P APP: Äáº I LĂ "ÄĂƒ TRIá»‚N KHAI WEB THĂŒ Dá»ªNG" =====
    // đŸ”´đŸ”´ #455 ÄĂNH CHĂNH Gá»C NGUá»’N Cá»¦A #318 â€” **PORT NHáº¦M Tá»ª HĂ€M CHáº¾T**
    //   #318 Ä‘á»c `CommonSignIn2026NC` (`:1545`). Kiá»ƒm láº¡i báº±ng kháº£ Ä‘áº¡t (`_audit/reach.js`) vĂ  grep:
    //   `CommonSignIn2026NC` **khĂ´ng cĂ³ báº¥t ká»³ nÆ¡i gá»i nĂ o** (chá»‰ cĂ³ dĂ²ng Ä‘á»‹nh nghÄ©a) â‡’ **CHáº¾T**.
    //   HĂ m **LIVE** lĂ  `CommonSignIn` (`BizCarSv.Common.cs:1099`), Ä‘Æ°á»£c `WSCarSv.asmx.cs:419` gá»i.
    //   ÄĂ¢y lĂ  lá»—i cĂ¹ng há» vá»›i #448: báº£n cĂ³ Háº¬U Tá» NGĂ€Y trĂ´ng "má»›i hÆ¡n" nĂªn bá»‹ nháº§m lĂ  báº£n Ä‘ang cháº¡y.
    //   đŸ“Œ Luáº­t: chá»n báº£n theo **nÆ¡i gá»i**, khĂ´ng theo háº­u tá»‘ ngĂ y/â€œNCâ€/â€œNewâ€¦â€.
    //
    // đŸ”´ HAI SAI Lá»†CH THá»°C Táº¾ do Ä‘á»c nháº§m hĂ m (Ä‘Ă£ sá»­a ngay dÆ°á»›i):
    //   (1) Báº£n LIVE cĂ³ **4 Ä‘áº¡i lĂ½ nhĂ³m (A) mĂ  #318 thiáº¿u háº³n**: `VC046` Â· `VS086.1` Â· `VN029` Â· `VS089`.
    //       Thiáº¿u â‡’ ngÆ°á»i dĂ¹ng cá»§a 4 Ä‘áº¡i lĂ½ nĂ y **váº«n Ä‘Äƒng nháº­p Ä‘Æ°á»£c** trong khi nguá»“n Ä‘Ă£ cháº·n.
    //   (2) `VS086.1` vĂ  `VN029` bá»‹ #318 xáº¿p vĂ o nhĂ³m (B) *cháº·n trá»n* â€” nhÆ°ng á»Ÿ báº£n LIVE hai dĂ²ng Ä‘Ă³
    //       **ÄANG Bá» COMMENT** trong nhĂ³m (B). Port dĂ²ng comment = **cháº·n oan** cáº£ tĂ i khoáº£n ngoáº¡i lá»‡
    //       (`SYSADMIN`/`sysadmin`) mĂ  nguá»“n cá»‘ Ă½ chá»«a. ÄĂ£ bá» khá»i nhĂ³m (B), Ä‘Æ°a vá» nhĂ³m (A).
    //   â ï¸ `VS089` cĂ³ **ba** ngoáº¡i lá»‡, trong Ä‘Ă³ `HAU.DTP` cĂ³ **dáº¥u cháº¥m** trong mĂ£ ngÆ°á»i dĂ¹ng.
    //
    // âª #455 KIá»‚M TRA Ă‚M TĂNH: nhĂ¡nh xĂ¡c thá»±c qua HCC/iNOS mĂ  #318 mĂ´ táº£ ("hai Ä‘Æ°á»ng xĂ¡c thá»±c")
    //   **chá»‰ tá»“n táº¡i á»Ÿ hĂ m CHáº¾T**. á» `CommonSignIn` LIVE cáº£ khá»‘i `// Call Inos` **náº±m trong comment**
    //   â‡’ báº£n Ä‘ang cháº¡y **luĂ´n so máº­t kháº©u local**, khĂ´ng há» gá»i HCC. MĂ´ táº£ cÅ© giá»¯ láº¡i bĂªn dÆ°á»›i nhÆ°ng
    //   pháº£i Ä‘á»c lĂ  "cá»§a báº£n 2026NC chÆ°a dĂ¹ng", khĂ´ng pháº£i luáº­t Ä‘ang cháº¡y.
    // Nguá»“n (ÄĂƒ Sá»¬A): `CommonSignIn` (`BizCarSv.Common.cs:1099`, LIVE) â€” Ä‘á»‘i chiáº¿u thĂªm `CommonSignIn2026NC` (CHáº¾T)
    //   (báº£n laptop `V20.2023.Release.V2` khĂ´ng cĂ³; file lá»‡ch **+666 dĂ²ng**). TĂ¬m ra báº±ng cĂ¡ch so `wc -l`
    //   toĂ n bá»™ `TERP.BizCarSv` hai mĂ¡y: **6/55 file lá»‡ch**, 150 luĂ´n lá»›n hÆ¡n.
    //
    // đŸ”´ HAI ÄÆ¯á»œNG XĂC THá»°C, ráº½ theo `strVersion_App`:
    //   `"WAVersion_App_idocNet2024"` â‡’ xĂ¡c thá»±c qua **HCC** (`HCCService.Login`, kiá»ƒm `AccessToken`),
    //     **KHĂ”NG** so máº­t kháº©u trong DB.
    //   ngÆ°á»£c láº¡i                     â‡’ so máº­t kháº©u **local**: `strPassword == Sys_User.UserPassword`
    //     (so chuá»—i TRá»°C TIáº¾P â€” nguá»“n khĂ´ng bÄƒm).
    //
    // đŸ”´ DANH SĂCH CHáº¶N chá»‰ Ă¡p dá»¥ng khi **KHĂ”NG** pháº£i Ä‘Äƒng nháº­p tá»« WA. Hai nhĂ³m:
    //   (A) cháº·n **TRá»ª má»™t/hai tĂ i khoáº£n ngoáº¡i lá»‡** má»—i Ä‘áº¡i lĂ½;
    //   (B) cháº·n **TRá»ŒN** Ä‘áº¡i lĂ½, khĂ´ng ngoáº¡i lá»‡ (`58` mĂ£).
    // â ï¸ Nguá»“n nĂ©m mĂ£ lá»—i `CommonAppData_SysUserInvalidFlagActive` â€” nghÄ©a gá»‘c lĂ  "user bá»‹ khoĂ¡", dĂ¹ng láº¡i cho
    //   "Ä‘áº¡i lĂ½ Ä‘Ă£ lĂªn web" â‡’ **thĂ´ng Ä‘iá»‡p lá»‡ch nghiá»‡p vá»¥**, ngÆ°á»i dĂ¹ng tháº¥y bĂ¡o sai lĂ½ do. Giá»¯ nguyĂªn hĂ nh vi,
    //   nhÆ°ng tráº£ thĂªm `reason` rĂµ rĂ ng Ä‘á»ƒ khĂ´ng láº·p láº¡i cĂ¡i sai Ä‘Ă³ á»Ÿ web.
    // â ï¸ `VS086.1` Â· `VN096` Â· `VN063` Â· `VS065` Â· `VC079` náº±m trong danh sĂ¡ch nhÆ°ng **Ä‘Ă£ bá»‹ comment** á»Ÿ nhĂ³m (B)
    //   â€” chĂºng váº«n cĂ²n á»Ÿ nhĂ³m (A) vá»›i ngoáº¡i lá»‡ riĂªng. Port theo **dĂ²ng Ä‘ang cháº¡y** (luáº­t B).
    internal static readonly Dictionary<string, string[]> appLoginBlockedWithException = new Dictionary<string, string[]>
    {
        ["VN030"] = new[] { "MANHTUAN" },
        ["VN061"] = new[] { "CSKH" },
        ["VN066"] = new[] { "CSKH" },
        ["VN096"] = new[] { "CSKH1" },
        ["VN063"] = new[] { "GIANGLN", "NGUYENDH" },
        ["VC062"] = new[] { "THUONGNTH" },
        ["VC077"] = new[] { "PHUONGH" },
        // ===== đŸ”´đŸ”´ #719 Äá»ŒC Láº I Äá»˜C Láº¬P `CommonSignIn` LIVE â€” `VC079` LĂ€ CA DUY NHáº¤T CHá»ˆ CĂ“ BIáº¾N THá»‚ CHá»® HOA =====
        //   ÄĂ£ Ä‘áº¿m trĂªn vĂ¹ng lá»‡ch cá»§a mĂ¡y 150: `"SYSADMIN"` xuáº¥t hiá»‡n á»Ÿ **10** dĂ²ng, `"sysadmin"` á»Ÿ **8** dĂ²ng.
        //   ChĂªnh lá»‡ch náº±m trá»n á»Ÿ `VC079` â€” má»i Ä‘áº¡i lĂ½ khĂ¡c trong nhĂ³m (A) Ä‘á»u liá»‡t kĂª **Cáº¢ HAI** dáº¡ng chá»¯.
        //   VĂ  `StringUtils.StringEqual(a, b)` (báº£n **hai** tham sá»‘) = `string.Equals(...)` â‡’ **PHĂ‚N BIá»†T HOA THÆ¯á»œNG**
        //   (`CommonUtils/CommonUtils.cs:372`; báº£n ba tham sá»‘ vĂ  `StringEqualIgnoreCase` má»›i bá» qua hoa thÆ°á»ng).
        //   â‡’ Náº¿u `Sys_User.UserCode` cá»§a `VC079` lÆ°u lĂ  `sysadmin` (chá»¯ thÆ°á»ng) thĂ¬ **ngoáº¡i lá»‡ DUY NHáº¤T cá»§a Ä‘áº¡i lĂ½
        //     nĂ y khĂ´ng khá»›p** â‡’ **toĂ n bá»™ Ä‘áº¡i lĂ½ bá»‹ cháº·n Ä‘Äƒng nháº­p, ká»ƒ cáº£ tĂ i khoáº£n Ä‘Ă¡ng láº½ Ä‘Æ°á»£c miá»…n**.
        //   ChÆ°a truy Ä‘Æ°á»£c giĂ¡ trá»‹ tháº­t trong DB â‡’ **ghi cá», KHĂ”NG káº¿t luáº­n**.
        ["VC079"] = new[] { "SYSADMIN" },   // đŸ”´ KHĂ”NG cĂ³ biáº¿n thá»ƒ "sysadmin" â€” khĂ¡c 8 Ä‘áº¡i lĂ½ cĂ²n láº¡i
        // â ï¸ nguá»“n liá»‡t kĂª Cáº¢ HAI dáº¡ng chá»¯ vĂ¬ so sĂ¡nh phĂ¢n biá»‡t hoa/thÆ°á»ng á»Ÿ nhĂ¡nh nĂ y
        ["VS065"] = new[] { "SYSADMIN", "sysadmin" },
        // ===== #455 Bá»N Äáº I LĂ CHá»ˆ CĂ“ á» HĂ€M LIVE `CommonSignIn` (#318 Ä‘á»c nháº§m hĂ m cháº¿t nĂªn thiáº¿u) =====
        ["VC046"] = new[] { "SYSADMIN", "sysadmin" },
        ["VS086.1"] = new[] { "SYSADMIN", "sysadmin" },
        ["VN029"] = new[] { "SYSADMIN", "sysadmin" },
        // â ï¸ ba ngoáº¡i lá»‡; `HAU.DTP` cĂ³ Dáº¤U CHáº¤M trong mĂ£ ngÆ°á»i dĂ¹ng â€” Ä‘á»«ng cáº¯t theo dáº¥u cháº¥m.
        ["VS089"] = new[] { "SYSADMIN", "sysadmin", "HAU.DTP" },
        // #719 cá» Ä‘o: xem chĂº thĂ­ch `vc079IsTheOnlyUppercaseOnlyException` á»Ÿ khá»‘i ghi chĂº bĂªn dÆ°á»›i.
    };


    // ===== #719 â€” káº¿t quáº£ Äá»ŒC Láº I Äá»˜C Láº¬P (vĂ²ng tráº£ ná»£, KHĂ”NG tÄƒng bá»™ Ä‘áº¿m mĂ n) =====
    // Ná»£ má»Ÿ á»Ÿ #718 ("`BizCarSv.Common.cs` lá»‡ch +666 dĂ²ng giá»¯a hai mĂ¡y, CHÆ¯A Äá»ŒC") â€” nay **Ä‘Ă£ Ä‘á»c vĂ  Ä‘Ă³ng**.
    // âœ… Diff chuáº©n hoĂ¡ vĂ¹ng `CommonSignIn` (laptop 207 dĂ²ng â†” mĂ¡y 150 **836** dĂ²ng) **xĂ¡c nháº­n #455 Ä‘Ă£ port ÄĂNG**:
    //   26 khá»‘i cháº·n, 29 mĂ£ Ä‘áº¡i lĂ½, hai nhĂ³m (A)/(B), vĂ  cĂ¡c dĂ²ng nhĂ³m (B) bá»‹ comment Ä‘á»u Ä‘Ă£ Ä‘Æ°á»£c pháº£n Ă¡nh.
    //   â‡’ ÄĂ¢y lĂ  **kiá»ƒm chá»©ng chĂ©o**, khĂ´ng pháº£i phĂ¡t hiá»‡n má»›i. Bá»™ Ä‘áº¿m mĂ n **giá»¯ nguyĂªn**.
    // đŸ”´ Bá»• sung THáº¬T so vá»›i #455: `VC079` lĂ  **ca DUY NHáº¤T** chá»‰ cĂ³ biáº¿n thá»ƒ chá»¯ HOA (xem chĂº thĂ­ch á»Ÿ trĂªn).
    // đŸ”´ **26/26 khá»‘i dĂ¹ng CĂ™NG mĂ£ lá»—i `CommonAppData_SysUserInvalidFlagActive`** â€” nghÄ©a gá»‘c "tĂ i khoáº£n bá»‹ khoĂ¡",
    //   dĂ¹ng láº¡i cho "Ä‘áº¡i lĂ½ Ä‘Ă£ lĂªn web" â‡’ ngÆ°á»i dĂ¹ng vĂ  tá»•ng Ä‘Ă i **Ä‘i tĂ¬m sai hÆ°á»›ng**. CĂ¹ng há» #711 (mĂ£ lá»—i trá»
    //   sang hĂ m khĂ¡c) vĂ  #587/#712 (gá»™p nhiá»u nguyĂªn nhĂ¢n vĂ o má»™t mĂ£). #455 Ä‘Ă£ ghi; nay **Ä‘áº¿m Ä‘Æ°á»£c 26/26**.
    // â ï¸ **SUĂT BĂO SAI Má»˜T Lá»– Há»”NG NGHIĂM TRá»ŒNG**: á»Ÿ dĂ²ng 64 cá»§a vĂ¹ng lá»‡ch cĂ³
    //     `//if (StringUtils.StringEqual("WAVersion_App_idocNet2024", strVersion_App))` â€¦ `//HCCService.Login(`
    //   **bá»‹ comment trá»n**. Náº¿u dá»«ng á»Ÿ Ä‘Ă³ thĂ¬ káº¿t luáº­n "Ä‘Äƒng nháº­p tá»« WA KHĂ”NG xĂ¡c thá»±c gĂ¬ cáº£".
    //   Äá»c tiáº¿p má»›i tháº¥y dĂ²ng **480-490 ÄANG CHáº Y**: nhĂ¡nh WA **cĂ³** gá»i `HCCService.Login` vĂ  **cĂ³** kiá»ƒm
    //   `objRT_Login == null || IsNullOrEmpty(objRT_Login.AccessToken)`. â‡’ Khá»‘i á»Ÿ dĂ²ng 64 chá»‰ lĂ  **báº£n nhĂ¡p cÅ©**.
    //   đŸ“Œ BĂ i há»c: má»™t khá»‘i bá»‹ comment **khĂ´ng** chá»©ng minh tĂ­nh nÄƒng Ä‘Ă£ cháº¿t â€” pháº£i **grep toĂ n hĂ m** xem cĂ³ báº£n
    //     Ä‘ang cháº¡y á»Ÿ chá»— khĂ¡c khĂ´ng, **trÆ°á»›c khi** bĂ¡o lá»— há»•ng.
    internal static readonly HashSet<string> appLoginBlockedAll = new HashSet<string>
    {
        "VN054", "VN071", "VN040", "VN059", "VN042", "VN098", "VN041",
        "VN090", "VN049", "VN012", "VN089", "VN056", "VN018", "VN064", "VN026",
        // #455: `VN029` Ä‘Ă£ Bá» khá»i Ä‘Ă¢y â€” dĂ²ng cá»§a nĂ³ trong nhĂ³m (B) cá»§a hĂ m LIVE Ä‘ang bá»‹ COMMENT.
        "VN010", "VN017", "VN065.1", "VN022", "VN021", "VN025", "VC048", "VC021",
        "VC060.1", "VC006", "VC096", "VC081", "VC076", "VC074", "VC046", "VC020",
        "VN055.1", "VC004", "VS067", "VS094", "VS071", "VS058", "VS093", "VS080",
        "VS069", "VS088", "VS066", "VS036", "VS068.1", "VS070", "VS092", "VS090",
        // #455: `VS089` vĂ  `VS086.1` Ä‘Ă£ Bá» khá»i Ä‘Ă¢y â€” hai dĂ²ng Ä‘Ă³ trong nhĂ³m (B) LIVE Ä‘ang bá»‹ COMMENT.
        "VS039", "VS098", "VS008", "VS057", "VS034", "VS064",
        "VC037", "V3601",
    };


    // đŸ”´ LĂ‚M THAO (`LT888`/`LT889`): chĂº thĂ­ch nguá»“n â€” *"Äáº¡i lĂ½ lĂ¢m thao chá»‰ dĂ¹ng SMS khĂ´ng view lĂªn báº¥t ká»³ BC
    //   nĂ o ==> Ä‘áº¡i lĂ½ pháº£i lĂ  inactive"*. VĂ¬ váº­y nguá»“n gá»i `myCommon_CheckDealer` vá»›i
    //   `strFlagActiveListToCheck = ""` (cháº¥p nháº­n Má»ŒI tráº¡ng thĂ¡i) thay vĂ¬ `Flag.Active`.
    //   â‡’ hai Ä‘áº¡i lĂ½ nĂ y **cá»‘ Ă½ Ä‘á»ƒ inactive** mĂ  váº«n Ä‘Äƒng nháº­p Ä‘Æ°á»£c. Äá»«ng "sá»­a" thĂ nh active.
    internal static readonly HashSet<string> appLoginDealerActiveExempt = new HashSet<string> { "LT888", "LT889" };


    // ===== #419 CHÄ‚M SĂ“C MACE khi RO sang RPRD â€” SerROStatusUpdate (Service01.cs:9236-9262) =====
    //   (1) `ProcessDeleteCareMace(DealerCode, CarId, "0")` (Customer.cs:13187): xoĂ¡ MACE CHÆ¯A LIĂN Há»† ("0") cá»§a xe táº¡i Ä‘áº¡i lĂ½.
    //   (2) `ProcessGetLastestMace` (Service01.cs:14084): M3 â€” RO cĂ³ ReminderMaintanceDate (CVDV chá»‰ Ä‘á»‹nh) â‡’ ngĂ y Ä‘Ă³, MaceType "1";
    //       ngÆ°á»£c láº¡i cĂ¡c RO cá»§a xe táº¡i Ä‘áº¡i lĂ½ (order by ROID): â‰¤ 1 RO â‡’ táº§n suáº¥t 6 thĂ¡ng, > 1 â‡’ Î£ ngĂ y giá»¯a CheckInDate liĂªn tiáº¿p /
    //       ((sá»‘ RO âˆ’ 1) Ă— 30) (CHIA NGUYĂN, = 0 â‡’ 1); M1 = ngĂ y sá»­a xong + táº§n suáº¥t (thĂ¡ng), M2 = ngĂ y sá»­a xong + 6 thĂ¡ng;
    //       M1 < M2 â‡’ M1, MaceType "3"; ngÆ°á»£c láº¡i M2, MaceType "2".
    //   (3) `ProcessSaveCareMace`: DealerCode, CreatedDate/By, MaceRecomentDate (ngĂ y), Status "0", CarId, CusId, MaceType, ROID, LogLU*.
    //   â ï¸ Nguá»“n: CarId rá»—ng â‡’ SQL xoĂ¡ "CarId=" lá»—i cĂº phĂ¡p; CheckInDate rá»—ng â‡’ Convert vÄƒng â€” MiniHTC: bá» qua bÆ°á»›c xoĂ¡ / dĂ²ng thiáº¿u ngĂ y.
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


    // ===== #418 GIá»œ CĂ”NG RO (Ser_ROWorkTime) =====
    // `InsertSer_ROWorkTime` (BizCarSv.zzzzCode.cs:208): RO pháº£i tá»“n táº¡i; tráº¡ng thĂ¡i âˆˆ CRE/PRT/HRO/INGA/RPRD â‡’ _InvalidROStatus; má»‘c cáº¯t vá» phĂºt;
    // ROWTNo = {yyMM}WT{NNNNN}. Gá»i TRÆ¯á»C khi Ä‘á»•i tráº¡ng thĂ¡i RO (nguá»“n kiá»ƒm trĂªn báº£n ghi DB chÆ°a lÆ°u).
    internal static async Task<IResult?> RoWorkTimeAdd(AppDbContext db, RepairOrder ro, DateTime point, string play, string begin, string end, string who)
    {
        if (ro.Status is not ("CRE" or "PRT" or "HRO" or "INGA" or "RPRD"))
            return Results.BadRequest(new { error = $"RO {ro.RONo} tráº¡ng thĂ¡i {ro.Status} khĂ´ng ghi Ä‘Æ°á»£c giá» cĂ´ng.", code = "InsertSer_ROWorkTime_InvalidROStatus" });
        var prefix = DateTime.Now.ToString("yyMM") + "WT";
        var last = (await db.RoWorkTimes.Where(x => x.OrgId == ro.OrgId && x.ROWTNo.StartsWith(prefix)).Select(x => x.ROWTNo).ToListAsync())
            .Concat(db.RoWorkTimes.Local.Where(x => x.Id == 0 && x.ROWTNo.StartsWith(prefix)).Select(x => x.ROWTNo)).ToList();
        var seq = (last.Select(x => int.TryParse(x[prefix.Length..], out var v) ? v : 0).DefaultIfEmpty(0).Max() + 1) % 100000;
        var now = DateTime.Now;
        db.RoWorkTimes.Add(new RoWorkTime { OrgId = ro.OrgId, ROWTNo = prefix + seq.ToString("00000"), RoId = ro.Id, RONo = ro.RONo,
            PointDateTime = new DateTime(point.Year, point.Month, point.Day, point.Hour, point.Minute, 0), FlagPlay = play, FlagBegin = begin, FlagEnd = end,
            CreatedDate = now, CreatedBy = who, LogLUDateTime = now, LogLUBy = who });   // KHĂ”NG SaveChanges: cĂ¹ng giao dá»‹ch vá»›i bÆ°á»›c gá»i
        return null;
    }

    // Má»‘c giá» cĂ´ng cá»§a RO = Ä‘Ă£ lÆ°u + Ä‘ang chá» lÆ°u trong change tracker.
    internal static async Task<List<RoWorkTime>> RoWorkTimesOf(AppDbContext db, Guid org, long roId) =>
        (await db.RoWorkTimes.AsNoTracking().Where(x => x.OrgId == org && x.RoId == roId).ToListAsync())
            .Concat(db.RoWorkTimes.Local.Where(x => x.OrgId == org && x.RoId == roId && x.Id == 0)).Distinct().ToList();

    // `GetTotalActualHours` (:507): sáº¯p má»‘c theo PointDateTime (MyIdxSeq 0..m-1); CHá»ˆ khi cĂ³ ÄĂNG 1 má»‘c FlagEnd = 1: n = 1, cá»™ng phĂºt
    // (má»‘c[m-n-1] â†’ má»‘c[m-n]), n += 2 â‡’ cĂ¡c cáº·p lĂ¹i dáº§n tá»« má»‘c cuá»‘i (bá» qua cĂ¡c khoáº£ng táº¡m dá»«ng); / 60, lĂ m trĂ²n 2 sá»‘.
    // â ï¸ Nguá»“n: khĂ´ng Ä‘Ăºng 1 má»‘c káº¿t thĂºc â‡’ khĂ´ng cĂ³ táº­p káº¿t quáº£ â‡’ Tables[0] vÄƒng (RPRD rollback). MiniHTC: tráº£ null â‡’ giá»¯ TotalActHours.
    internal static decimal? RoTotalActHours(List<RoWorkTime> rows)
    {
        var ws = rows.OrderBy(x => x.PointDateTime).ThenBy(x => x.Id).ToList();
        if (ws.Count(x => x.FlagEnd == "1") != 1) return null;
        var m = ws.Count; double minutes = 0;
        for (var n = 1; n < m; n += 2) minutes += (ws[m - n].PointDateTime - ws[m - n - 1].PointDateTime).TotalMinutes;
        return Math.Round((decimal)(minutes / 60.0), 2);
    }


    // ===== NVBH Ä‘áº¡i lĂ½ (Mst_DlSalesMan â€” port 1:1 FrmMngSalesManHTC/FrmMngSalesManApproved) =====
    internal static readonly string[] _smStatuses = { "THUVIEC", "CHINGTHUC", "CTVIEN", "NGHIVIEC" };


    // ===== YĂªu cáº§u váº­n chuyá»ƒn thu há»“i xe (StoTranspReq â€” port 1:1 FrmNewRetrieveTransReq/FrmMngRetrieveTransReq) =====
    internal static readonly string[] _transpReqTypes = { "Retrieve", "StorageRearrCB", "StorageRearrange" };

    internal static string _transpReqPrefix(string type) => type switch { "StorageRearrCB" => "RCB", "StorageRearrange" => "RRG", _ => "RTR" };


    // ===== #317 Äá» nghá»‹ chiáº¿t kháº¥u thanh toĂ¡n sá»›m BL/LC theo VIN (Req_PaymentDiscount + Dtl â€” FrmReq_PaymentDiscount/FrmMngReq_PaymentDiscount) =====
    // Port láº¡i theo biz LIVE `TERP.BizHTC/PaymentDiscount/BizHTC.PaymentDiscount.cs` (WSHTC.64:92828-93254):
    //   SaveX:2501 Â· HTCApprove_New20221212:4195 Â· HTCReject_New20221212:3241 Â· HTCCancel:4478 Â· DlrSign:4747 Â· HTCSign:5097 Â· CheckDB:1828.
    // MĂ¡y tráº¡ng thĂ¡i (PmtDctStatus / DlrSignStatus / HTCSignStatus) â€” má»—i thao tĂ¡c kiá»ƒm Cáº¢ BA trá»¥c rá»“i ghi:
    //   Save     : (má»›i)            â†’ NS / P / P           dĂ²ng = NS
    //   approve  : NS / P / P       â†’ HTCSign A            dĂ²ng = A    (HTCApprDTime/By)
    //   reject   : NS / P / P       â†’ PmtDct C, HTCSign R  dĂ²ng = R    (RejectDTime/By)
    //   cancel   : NS / P / A       â†’ PmtDct C, HTCSign C  dĂ²ng = C    (CancelDTime/By)
    //   dlr-sign : NS / P / A       â†’ DlrSign A1           dĂ²ng = A1   (DlrSignDTime/By)
    //   htc-sign : NS / A1 / A      â†’ PmtDct S, HTCSign A2 dĂ²ng = A2   (HTCSignDTime/By)
    //   (F â€” hoĂ n thĂ nh â€” do /api/bankgrts/{no}/update Ä‘áº·t khi má»i BL trong Ä‘á» nghá»‹ Ä‘Ă£ nháº­p CK thá»±c tráº£.)
    // â ï¸ DiscountPricePhaseN: nguá»“n nháº­n sá»‘ TĂNH Sáº´N tá»« client; Mini giá»¯ cĂ´ng thá»©c tĂ­nh server-side cá»§a port cÅ© (chÆ°a Ä‘á»‘i chiáº¿u Ä‘Æ°á»£c).
    internal static string ReqPmtDctStatusName(string s) => s switch { "NS" => "ChÆ°a kĂ½", "S" => "ÄĂ£ kĂ½", "F" => "HoĂ n thĂ nh", "C" => "ÄĂ£ há»§y", _ => s };

    internal static string ReqSignStatusName(string s) => s switch { "P" => "Chá»", "A" => "HTC Ä‘Ă£ duyá»‡t", "A1" => "ÄL Ä‘Ă£ kĂ½", "A2" => "HTC Ä‘Ă£ kĂ½", "R" => "Tá»« chá»‘i", "C" => "ÄĂ£ há»§y", _ => s };



    /// <summary>
    /// Kiá»ƒm luáº­t lÆ°á»›i khĂ¡ch hĂ ng cá»§a hĂ£ng báº£o hiá»ƒm â€” port tá»« gviewPart_ValidateRow (FrmInsuranceCreate).
    /// Hai luáº­t: mĂ£ khĂ¡ch hĂ ng KHĂ”NG Ä‘Æ°á»£c trá»‘ng, vĂ  KHĂ”NG Ä‘Æ°á»£c trĂ¹ng nhau trong cĂ¹ng 1 hĂ£ng.
    /// </summary>
    /// <returns>null náº¿u há»£p lá»‡; ngÆ°á»£c láº¡i lĂ  cĂ¢u thĂ´ng bĂ¡o lá»—i.</returns>
    internal static string? ValidateInsuranceCustomerRows(List<InsuranceCustomerDto> customerRows)
    {
        var seenCustomerIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var customerRow in customerRows)
        {
            if (string.IsNullOrWhiteSpace(customerRow.CusId))
                return "MĂ£ khĂ¡ch hĂ ng khĂ´ng Ä‘Æ°á»£c Ä‘á»ƒ trá»‘ng.";

            var customerId = customerRow.CusId.Trim();
            if (!seenCustomerIds.Add(customerId))
                return $"MĂ£ khĂ¡ch hĂ ng '{customerId}' bá»‹ trĂ¹ng trong danh sĂ¡ch.";
        }
        return null;
    }


    /// <summary>
    /// Kiá»ƒm toĂ n bá»™ luáº­t per-dĂ²ng khi nháº­p phá»¥ tĂ¹ng ná»£ tá»« Excel (FrmImportSerPartOO.btnImportExcel_Click).
    /// TĂ¡ch riĂªng Ä‘á»ƒ endpoint chá»‰ lo Ä‘iá»u phá»‘i, vĂ  má»—i luáº­t kiá»ƒm/sá»­a Ä‘Æ°á»£c Ä‘á»™c láº­p (Single Responsibility).
    /// Giá»¯ NGUYĂN VÄ‚N cĂ¡c cĂ¢u bĂ¡o lá»—i cá»§a form gá»‘c Ä‘á»ƒ Ä‘á»‘i chiáº¿u 1:1.
    /// </summary>
    /// <returns>null náº¿u dĂ²ng há»£p lá»‡; ngÆ°á»£c láº¡i lĂ  cĂ¢u thĂ´ng bĂ¡o lá»—i.</returns>
    internal static string? ValidatePartOOImportRow(ImportPartOORowDto row)
    {
        // Báº¯t buá»™c: biá»ƒn sá»‘ xe
        if (string.IsNullOrWhiteSpace(row.OOPlateNo))
            return "ChÆ°a nháº­p Biá»ƒn sá»‘ xe";

        // Báº¯t buá»™c: mĂ£ phá»¥ tĂ¹ng
        if (string.IsNullOrWhiteSpace(row.PartCode))
            return "ChÆ°a nháº­p mĂ£ phá»¥ tĂ¹ng";

        // Báº¯t buá»™c: sá»‘ lÆ°á»£ng ná»£ khĂ¡ch â€” vá»«a khĂ´ng Ä‘Æ°á»£c trá»‘ng, vá»«a pháº£i lĂ  sá»‘
        if (string.IsNullOrWhiteSpace(row.SoLuongNo))
            return "Sá»‘ lÆ°á»£ng ná»£ khĂ¡ch khĂ´ng Ä‘á»ƒ trá»‘ng";
        if (!decimal.TryParse(row.SoLuongNo.Trim(), out _))
            return "Sá»‘ lÆ°á»£ng ná»£ khĂ¡ch khĂ´ng há»£p lá»‡";

        // Tuá»³ chá»n: sá»‘ lÆ°á»£ng Ä‘Ă£ tráº£ â€” cĂ³ nháº­p thĂ¬ pháº£i lĂ  sá»‘
        if (!string.IsNullOrWhiteSpace(row.SoLuongTra) && !decimal.TryParse(row.SoLuongTra.Trim(), out _))
            return "Sá»‘ lÆ°á»£ng Ä‘Ă£ tráº£ khĂ´ng há»£p lá»‡";

        // Tuá»³ chá»n: 3 má»‘c ngĂ y â€” cĂ³ nháº­p thĂ¬ pháº£i Ä‘Ăºng Ä‘á»‹nh dáº¡ng ngĂ y
        if (!string.IsNullOrWhiteSpace(row.NgayDatHang) && !DateTime.TryParse(row.NgayDatHang.Trim(), out _))
            return "NgĂ y Ä‘áº·t hĂ ng khĂ´ng há»£p lá»‡";
        if (!string.IsNullOrWhiteSpace(row.NgayVeDuKien) && !DateTime.TryParse(row.NgayVeDuKien.Trim(), out _))
            return "NgĂ y vá» DK khĂ´ng há»£p lá»‡";
        if (!string.IsNullOrWhiteSpace(row.NgayHenTra) && !DateTime.TryParse(row.NgayHenTra.Trim(), out _))
            return "NgĂ y háº¹n tráº£ khĂ´ng há»£p lá»‡";

        return null;
    }


    /// <summary>Äá»•i chuá»—i ngĂ y tuá»³ chá»n sang DateTime; trá»‘ng hoáº·c sai Ä‘á»‹nh dáº¡ng â†’ null (Ä‘Ă£ validate trÆ°á»›c Ä‘Ă³).</summary>
    internal static DateTime? ParseOptionalDate(string? rawDate) =>
        !string.IsNullOrWhiteSpace(rawDate) && DateTime.TryParse(rawDate.Trim(), out var parsedDate)
            ? parsedDate
            : null;


    /// <summary>
    /// Kiá»ƒm 3 luáº­t per-dĂ²ng cá»§a FrmMember_Voucher.btnApply_Click.
    /// TĂ¡ch riĂªng Ä‘á»ƒ má»—i luáº­t kiá»ƒm Ä‘Æ°á»£c Ä‘á»™c láº­p vĂ  endpoint chá»‰ cĂ²n lo Ä‘iá»u phá»‘i (Single Responsibility).
    /// </summary>
    /// <param name="voucher">Voucher Ä‘ang xĂ©t (láº¥y tá»« DB, khĂ´ng tin sá»‘ liá»‡u client gá»­i lĂªn).</param>
    /// <param name="pointUsed">Sá»‘ Ä‘iá»ƒm ngÆ°á»i dĂ¹ng muá»‘n dĂ¹ng cá»§a voucher nĂ y.</param>
    /// <param name="serverDate">NgĂ y SERVER â€” nguá»“n dĂ¹ng GetDateTimeServer(), khĂ´ng dĂ¹ng ngĂ y client.</param>
    /// <returns>null náº¿u há»£p lá»‡; ngÆ°á»£c láº¡i lĂ  cĂ¢u thĂ´ng bĂ¡o lá»—i ÄĂNG NGUYĂN VÄ‚N form gá»‘c.</returns>
    internal static string? ValidateVoucherLine(MemberVoucher voucher, decimal pointUsed, DateTime serverDate)
    {
        // LUáº¬T 2: khĂ´ng Ä‘Æ°á»£c dĂ¹ng quĂ¡ háº¡n má»©c má»—i láº§n.
        if (pointUsed > voucher.PointVCLimit)
            return "Äiá»ƒm sá»­ dá»¥ng pháº£i <= Äiá»ƒm sá»­ dá»¥ng tá»‘i Ä‘a!";

        // LUáº¬T 3: khĂ´ng Ä‘Æ°á»£c dĂ¹ng quĂ¡ giĂ¡ trá»‹ cĂ²n láº¡i cá»§a voucher.
        if (pointUsed > voucher.PointVCRemain)
            return "Äiá»ƒm sá»­ dá»¥ng pháº£i <= GiĂ¡ trá»‹ cĂ²n láº¡i!";

        // LUáº¬T 4: voucher pháº£i cĂ²n háº¡n (so ngĂ y, bá» pháº§n giá» â€” giá»‘ng .Date cá»§a nguá»“n).
        // Giá»¯ nguyĂªn lá»—i chĂ­nh táº£ "Vourcher" y nhÆ° source Ä‘á»ƒ Ä‘á»‘i chiáº¿u 1:1.
        if (voucher.PointExpireDate.HasValue && voucher.PointExpireDate.Value.Date < serverDate)
            return $"Vourcher '{voucher.VoucherNo}' Ä‘Ă£ háº¿t háº¡n!";

        return null;
    }


    // ===== #B40 `SetStatusCar_DocReqTCGList_New20181119` (`Biz.HTC.WH.cs:82627`) =====
    // TĂ­nh láº¡i tráº¡ng thĂ¡i Äáº¦U Ä‘á» nghá»‹ giáº¥y tá» TCG tá»« tráº¡ng thĂ¡i Táº¤T Cáº¢ cĂ¡c dĂ²ng.
    // đŸ”´ Chuá»—i `if / else if` cá»§a nguá»“n â€” **nhĂ¡nh Ä‘áº§u khá»›p lĂ  dá»«ng**; thá»© tá»± cĂ³ Ă½ nghÄ©a nghiá»‡p vá»¥:
    //    nhĂ¡nh 1 kiá»ƒm A1 TRÆ¯á»C má»i thá»©, nĂªn **má»™t dĂ²ng A1 kĂ©o cáº£ Ä‘á» nghá»‹ vá» A1** dĂ¹ cĂ¡c dĂ²ng khĂ¡c Ä‘Ă£ xong.
    // đŸ”´ NhĂ¡nh `else` cuá»‘i cĂ¹ng á»Ÿ nguá»“n **Ä‘Ă£ bá»‹ comment sáº¡ch** (`:82816-82836`) â‡’ **GIá»® NGUYĂN** tráº¡ng thĂ¡i
    //    Ä‘áº§u Ä‘á» nghá»‹, KHĂ”NG Ä‘Æ°á»£c tá»± Ä‘áº·t "A2" cho tiá»‡n â€” tráº£ `null` Ä‘á»ƒ nÆ¡i gá»i biáº¿t lĂ  khĂ´ng Ä‘á»•i.
    // đŸ”´ Nguá»“n cÅ©ng thoĂ¡t sá»›m khi **khĂ´ng cĂ²n dĂ²ng nĂ o** (`Rows.Count < 1`) â€” khĂ´ng Ä‘á»•i gĂ¬.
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
        return null;                                                    // else â€” nguá»“n khĂ´ng lĂ m gĂ¬
    }

    // ===== #5800 HELPER DĂ™NG CHUNG â€” port `mySql_GetData_DutyCompletePercent_DutyCompletedDate`
    //   (2021.1.TCMotor `TERP.BizHTC/BizHTC.Report.cs:23631`) â€” táº¡o `#tbl_Car_DutyCompletedInfo` (dci).
    // Äá»c tá»«ng dĂ²ng:
    //   Â· Cá»c = `CachingForPaymentTotal('F', GuaranteeNo is null)` (:23700) â€” CHá»ˆ 'F'.
    //   Â· `left join Pmt_GuaranteeDetail pmgd on CarId and GuaranteeDetailStatus in ('A','F')` â‡’ Má»–I dĂ²ng báº£o lĂ£nh
    //     A/F lĂ  Má»˜T dĂ²ng dci (KHĂ”NG cá»™ng dá»“n) â‡’ xe cĂ³ 2 dĂ²ng báº£o lĂ£nh â‡’ 2 dĂ²ng dci, má»—i dĂ²ng % riĂªng.
    //   Â· đŸ”´ `left join Pmt_Guarantee pmg ... and GuaranteeStatus in ('A','F')` lĂ  LEFT â‡’ tráº¡ng thĂ¡i HEADER KHĂ”NG
    //     loáº¡i dĂ²ng báº£o lĂ£nh; nĂ³ chá»‰ quyáº¿t Ä‘á»‹nh `pmg.DateOpen` cĂ³ máº·t hay NULL khi tĂ­nh DutyCompletedDate.
    //     (#5798 báº£n Ä‘áº§u lá»c header nhÆ° INNER â€” SAI, sá»­a á»Ÿ #5800.)
    //   Â· Báº£ng Ä‘áº§u vĂ o KHĂ”NG distinct â‡’ xe láº·p k láº§n á»Ÿ Ä‘áº§u vĂ o â‡’ k báº£n dci (caller truyá»n Ä‘Ăºng danh sĂ¡ch gá»‘c).
    //   Â· % = isnull(x*100/isnull(UnitPriceActual,0), 0) â‡’ máº«u 0 Ná»” chia 0 trĂªn SQL Server; port tráº£ 0 + ZeroDiv.
    //   Â· DutyCompletedDate: amount < cc.UnitPriceActual â‡’ NULL (UnitPriceActual NULL â‡’ so sĂ¡nh UNKNOWN â‡’ rÆ¡i xuá»‘ng
    //     nhĂ¡nh sau!); DateOpen NULL â‡’ PaymentEndDateMax; PaymentEndDateMax NULL â‡’ DateOpen; láº¥y ngĂ y Lá»N hÆ¡n.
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

    // ===== #5806 TĂŒM VIN Äá»‚ Táº O Äá»€ NGHá» GIAO HĂ“A ÄÆ N THU Há»’I â€” `FrmCar_VIN_Get_ForRDInvoice` =====
    // Trace: khĂ´ng cĂ³ má»¥c menu riĂªng â€” form má»Ÿ tá»« `FrmNewRDInvoice` (menu sá»‘ng FrmMain.cs:1979) â†’
    //   `SalesService.SearchVinForRDInvoice(vin, typeCRR, drDtlStatus, guaranteeType)` â†’ WS
    //   `CarVINGet_ForRDInvoice_New_WH` â†’ `_biz.CarVINGet_ForRDInvoice_New_WH` (2010.HTC `DataWH/
    //   Biz.HTC.WH.cs:178621`) â†’ `CarVINGet_ForRDInvoice_NewX` (:178756, SQL tháº­t). TrÆ°á»›c #5806 Mini KHĂ”NG
    //   cĂ³ route. `vin` LUĂ”N rá»—ng á»Ÿ mĂ n nĂ y (form gá»i `SearchVinForRDInvoice("", â€¦)` cá»©ng) â€” port váº«n nháº­n
    //   tham sá»‘ cho Ä‘á»§ chá»¯ kĂ½ nhÆ°ng ghi rĂµ KHĂ”NG mĂ n nĂ o thá»±c sá»± truyá»n.
    // #tbl_Car_VIN_Filter (xe Ä‘á»§ Ä‘iá»u kiá»‡n Ä‘á» nghá»‹ giao HÄ thu há»“i):
    //   MortageBankCode='HTC.HO' Â· RedeemDate cĂ³ giĂ¡ trá»‹ (Ä‘Ă£ giáº£i cháº¥p) Â· MortageEndDate Rá»–NG (chÆ°a giao há»“ sÆ¡)
    //   Â· DocumentsStatus='A' Â· cĂ³ â‰¥1 dĂ²ng `Car_DocReqDtl` DRDtlStatus='A2' (header `Car_DocReqList` sá»‘ng)
    //   Â· KHĂ”NG cĂ³ dĂ²ng `RD_ReqInvoiceDtl` sá»‘ng (chÆ°a tá»«ng xin giao há»“ sÆ¡).
    // #tbl_Car_VIN_Draft â€” SĂU LEFT/INNER JOIN liĂªn tiáº¿p, KHĂ”NG gom theo VIN trÆ°á»›c khi tĂ­nh `MyCount`:
    //   DocReqDtl(not R/C)Ă—DocReqList(not R/C) INNER, BankGuaranteeDtl(not R/C)Ă—BankGuarantee(not R/C) LEFT,
    //   VatHtcInvoiceDetail(not R/C)Ă—VatHtcInvoice(not R/C) LEFT, VatTcgInvoiceDetail(not R/C)Ă—VatTcgInvoice
    //   (not R/C) LEFT, CT_DealerContractDetail(not R/C) LEFT, TransportMinutesCar(not R/C) LEFT.
    // đŸ”´đŸ”´đŸ”´ **BáºªY CHĂNH â€” `MyCount` Äáº¾M TRĂN TĂCH DESCARTES Cá»¦A Cáº¢ SĂU JOIN, KHĂ”NG CHá»ˆ DOC-REQ**: háº­u kiá»ƒm
    //   `cvc.MyCount` (máº·c Ä‘á»‹nh PHáº¢I =1, trá»« khi `typeCRR` chá»©a cáº£ "Dealer" VĂ€ "Special" thĂ¬ Ä‘Æ°á»£c 1 HOáº¶C 2) cháº¡y
    //   trĂªn Sá» DĂ’NG DRAFT **TRÆ¯á»C KHI** Ă¡p `TypeCRR`/`DRDtlStatus`/`GuaranteeType`. Má»™t VIN cĂ³ ÄĂNG 1 doc-req
    //   thoáº£ nhÆ°ng láº¡i cĂ³ **2 dĂ²ng báº£o lĂ£nh** (hoáº·c 2 HÄ, 2 biĂªn báº£n giao xeâ€¦) sáº½ cĂ³ `MyCount=2` â‡’ **Bá» LOáº I
    //   HOĂ€N TOĂ€N** dĂ¹ láº½ ra há»£p lá»‡ â€” khĂ´ng liĂªn quan gĂ¬ Ä‘áº¿n sá»‘ Ä‘á» nghá»‹ giao há»“ sÆ¡. Port TĂI HIá»†N ÄĂNG lá»—i nĂ y
    //   (khĂ´ng gom trÆ°á»›c), tráº£ `excludedByMyCountGuard` Ä‘á»ƒ tháº¥y VIN nĂ o rÆ¡i vĂ o báº«y.
    // đŸ”´ Ná»›i `MyCount` chá»‰ khi **chuá»—i tham sá»‘ typeCRR chá»©a cáº£ hai chá»¯ "Dealer" vĂ  "Special"** (so khá»›p
    //   nguyĂªn vÄƒn case-sensitive nhÆ° nguá»“n â€” WinForm luĂ´n gá»­i Ä‘Ăºng "Dealer,Special" cho nhĂ¡nh Äáº¡i lĂ½).
    // đŸ”´ `PMPDGuaranteeRemain` = `GrtValue` cá»§a dĂ²ng báº£o lĂ£nh trá»« tá»•ng tiá»n Ä‘Ă£ thanh toĂ¡n **gáº¯n báº£o lĂ£nh**
    //   (status 'F', GuaranteeNo khĂ¡c null) cá»§a CHĂNH VIN Ä‘Ă³ â€” khĂ´ng liĂªn quan cá»c thÆ°á»ng (#B125/#B126/#B127).
    // đŸ“Œ Ná»¢ (khĂ´ng bá»‹a, tráº£ null): `cv.CQEndDate`, `cv.CabinCONo`, `cv.InvoiceSpecName`, `cv.InvoiceFactorySearch`,
    //   `cv.InvoiceNoFactory` â€” bá»‘n cá»™t cuá»‘i trĂ¹ng tĂªn vá»›i cá»™t trĂªn `VAT_HTCInvoiceDetail`/`VAT_TCGInvoiceDetail`
    //   nhÆ°ng nguá»“n Ä‘á»c tá»« CHĂNH `Car_VIN`, cá»™t nĂ y Mini chÆ°a cĂ³ trĂªn `CarVinMaster`. `cdrd.DealerCode` (Ä‘áº¡i lĂ½
    //   á»Ÿ Cáº¤P DĂ’NG Ä‘á» nghá»‹) cÅ©ng chÆ°a cĂ³ trĂªn `DocReqCar` â€” port táº¡m dĂ¹ng `DealerCode` á»Ÿ HEADER `DocReq` thay
    //   tháº¿ vĂ  ghi rĂµ Ä‘Ă¢y lĂ  xáº¥p xá»‰, khĂ´ng pháº£i cá»™t gá»‘c. Join `rrid` (RD_ReqInvoiceDtl) thá»© hai trong Draft lĂ 
    //   JOIN CHáº¾T á»Ÿ nguá»“n (Ä‘iá»u kiá»‡n lá»c láº¡i `rrid.ReqIVNo is null` bá»‹ COMMENT, cá»™t Ä‘Ă³ cÅ©ng khĂ´ng tá»“n táº¡i) â€”
    //   khĂ´ng port.
    internal static IEnumerable<T?> OrNull<T>(List<T> list) where T : class => list.Count == 0 ? new T?[] { null } : list;
}

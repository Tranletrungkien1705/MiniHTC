using System.Text.Json;
using VinaCore.Core.Copilot;

namespace MiniHTC.Services;

public sealed record HtcScreenEntry(string File, string Title, string Module, string Url);

/// <summary>
/// Danh mục đầy đủ 1.726 màn hình nghiệp vụ MiniHTC (650 parity-meta + 954 legacy-schemas + 123 closure).
/// Tự nạp từ wwwroot để hoạt động đồng nhất cả trên Docker publish lẫn môi trường Test.
/// </summary>
public sealed class HtcScreenCatalogService
{
    private readonly Lazy<IReadOnlyList<HtcScreenEntry>> _all;

    public HtcScreenCatalogService(IWebHostEnvironment env)
    {
        _all = new Lazy<IReadOnlyList<HtcScreenEntry>>(() => LoadAll(env));
    }

    public IReadOnlyList<HtcScreenEntry> All => _all.Value;

    public IReadOnlyList<HtcScreenEntry> Search(string? query, int limit = 10)
    {
        var items = All;
        if (string.IsNullOrWhiteSpace(query)) return items.Take(limit).ToList();
        var normQ = VinaVietnameseIntentRouter.Normalize(query);
        var tokens = normQ.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return items
            .Select(item =>
            {
                var hay = VinaVietnameseIntentRouter.Normalize($"{item.File} {item.Title} {item.Module}");
                var score = 0;
                if (hay.Contains(normQ, StringComparison.Ordinal)) score += 20;
                foreach (var tk in tokens)
                {
                    if (hay.Contains(tk, StringComparison.Ordinal)) score += 5;
                }
                return (item, score);
            })
            .Where(x => x.score > 0)
            .OrderByDescending(x => x.score)
            .ThenBy(x => x.item.Title, StringComparer.OrdinalIgnoreCase)
            .Take(limit)
            .Select(x => x.item)
            .ToList();
    }

    private static IReadOnlyList<HtcScreenEntry> LoadAll(IWebHostEnvironment env)
    {
        var map = new Dictionary<string, HtcScreenEntry>(StringComparer.OrdinalIgnoreCase);
        var wwwroot = ResolveWwwRoot(env);
        if (wwwroot is not null)
        {
            var parityPath = Path.Combine(wwwroot, "parity", "parity-meta.json");
            if (File.Exists(parityPath))
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(parityPath));
                foreach (var el in doc.RootElement.EnumerateArray())
                {
                    var code = el.TryGetProperty("screenCode", out var sc) ? sc.GetString() : null;
                    if (string.IsNullOrWhiteSpace(code)) continue;
                    var file = $"parity/{code}.html";
                    var title = el.TryGetProperty("title", out var tl) ? tl.GetString() : code;
                    var mod = el.TryGetProperty("module", out var md) ? md.GetString() : "parity";
                    map[file] = new HtcScreenEntry(file, title ?? code, mod ?? "parity", $"/#/screen/{Uri.EscapeDataString(file)}");
                }
            }

            var legacyPath = Path.Combine(wwwroot, "legacy-schemas.json");
            if (File.Exists(legacyPath))
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(legacyPath));
                foreach (var prop in doc.RootElement.EnumerateObject())
                {
                    var file = prop.Name;
                    var title = prop.Value.TryGetProperty("title", out var tl) ? tl.GetString() : file;
                    if (!map.ContainsKey(file))
                        map[file] = new HtcScreenEntry(file, title ?? file, "legacy", $"/#/screen/{Uri.EscapeDataString(file)}");
                }
            }
        }

        foreach (var entry in ClosureEntries)
        {
            map.TryAdd(entry.File, entry);
        }
        return map.Values.ToList();
    }

    private static string? ResolveWwwRoot(IWebHostEnvironment env)
    {
        if (!string.IsNullOrWhiteSpace(env.WebRootPath) && Directory.Exists(Path.Combine(env.WebRootPath, "parity")))
            return env.WebRootPath;
        foreach (var start in new[] { env.ContentRootPath, AppContext.BaseDirectory })
        {
            if (string.IsNullOrWhiteSpace(start)) continue;
            var probe = new DirectoryInfo(start);
            while (probe is not null)
            {
                var candidate = Path.Combine(probe.FullName, "wwwroot");
                if (Directory.Exists(Path.Combine(candidate, "parity"))) return candidate;
                probe = probe.Parent;
            }
        }
        return null;
    }

    private static readonly HtcScreenEntry[] ClosureEntries =
    [
        new("closure_frm2019_rptpivot_instock_byhtcvinvoice.html", "Frm2019_RptPivot_Instock_ByHTCVInvoice — Nghiệp vụ đối chiếu", "closure", "/#/screen/closure_frm2019_rptpivot_instock_byhtcvinvoice.html"),
        new("closure_frm2019_rptpivot_ordsalesdetail_byhtcvinvoice.html", "Frm2019_RptPivot_OrdSalesDetail_ByHTCVInvoice — Nghiệp vụ đối chiếu", "closure", "/#/screen/closure_frm2019_rptpivot_ordsalesdetail_byhtcvinvoice.html"),
        new("closure_frm2019_rptpivot_vathtcvinvoice_bymonth.html", "Frm2019_RptPivot_VATHTCVInvoice_ByMonth — Nghiệp vụ đối chiếu", "closure", "/#/screen/closure_frm2019_rptpivot_vathtcvinvoice_bymonth.html"),
        new("closure_frm_phhdcho.html", "Phát hành hóa đơn VAT chờ (Frm_PHHDCho)", "closure", "/#/screen/closure_frm_phhdcho.html"),
        new("closure_frm_rptpivottonhoso.html", "Frm_RptPivotTonHoSo — Nghiệp vụ đối chiếu", "closure", "/#/screen/closure_frm_rptpivottonhoso.html"),
        new("closure_frmautosendconfiglist_menu.html", "FrmAutoSendConfigList_menu — Nghiệp vụ đối chiếu", "closure", "/#/screen/closure_frmautosendconfiglist_menu.html"),
        new("closure_frmbank_statementpaymenta.html", "Quản lý sổ phụ duyệt A (FrmBank_StatementPaymentA)", "closure", "/#/screen/closure_frmbank_statementpaymenta.html"),
        new("closure_frmbaocaobanbuon.html", "FrmBaoCaoBanBuon — Nghiệp vụ đối chiếu", "closure", "/#/screen/closure_frmbaocaobanbuon.html"),
        new("closure_frmbaocaobanle.html", "FrmBaoCaoBanLe — Nghiệp vụ đối chiếu", "closure", "/#/screen/closure_frmbaocaobanle.html"),
        new("closure_frmbravo.html", "FrmBravo — Nghiệp vụ đối chiếu", "closure", "/#/screen/closure_frmbravo.html"),
        new("closure_frmbusinessstatusbymodel.html", "FrmBusinessStatusByModel — Nghiệp vụ đối chiếu", "closure", "/#/screen/closure_frmbusinessstatusbymodel.html"),
        new("closure_frmcampaignsearch.html", "FrmCampaignSearch — Nghiệp vụ đối chiếu", "closure", "/#/screen/closure_frmcampaignsearch.html"),
        new("closure_frmcavitysearch.html", "FrmCavitySearch — Nghiệp vụ đối chiếu", "closure", "/#/screen/closure_frmcavitysearch.html"),
        new("closure_frmchondaidien.html", "Chọn người đại diện ký DMS40 (FrmChonDaiDien)", "closure", "/#/screen/closure_frmchondaidien.html"),
        new("closure_frmcusdebitsearch.html", "FrmCusDebitSearch — Nghiệp vụ đối chiếu", "closure", "/#/screen/closure_frmcusdebitsearch.html"),
        new("closure_frmcustomercarsearch.html", "FrmCustomerCarSearch — Nghiệp vụ đối chiếu", "closure", "/#/screen/closure_frmcustomercarsearch.html"),
        new("closure_frmcustomergroupmodify.html", "FrmCustomerGroupModify — Nghiệp vụ đối chiếu", "closure", "/#/screen/closure_frmcustomergroupmodify.html"),
        new("closure_frmcustomergroupsearch.html", "FrmCustomerGroupSearch — Nghiệp vụ đối chiếu", "closure", "/#/screen/closure_frmcustomergroupsearch.html"),
        new("closure_frmcustypemodify.html", "FrmCusTypeModify — Nghiệp vụ đối chiếu", "closure", "/#/screen/closure_frmcustypemodify.html"),
        new("closure_frmdatattcck.html", "Báo cáo dữ liệu TT chậm chiết khấu (FrmDataTTCCK)", "closure", "/#/screen/closure_frmdatattcck.html"),
        new("closure_frmdebitshow.html", "In phiếu công nợ dịch vụ (FrmDebitShow)", "closure", "/#/screen/closure_frmdebitshow.html"),
        new("closure_frmduyetdngc.html", "Duyệt đề nghị giải chấp xe (FrmDuyetDNGC)", "closure", "/#/screen/closure_frmduyetdngc.html"),
        new("closure_frmemail_tempemaillist_menu.html", "Danh sách mẫu Email tự động (FrmEmail_TempEmailList_menu)", "closure", "/#/screen/closure_frmemail_tempemaillist_menu.html"),
        new("closure_frmemployeesearch.html", "FrmEmployeeSearch — Nghiệp vụ đối chiếu", "closure", "/#/screen/closure_frmemployeesearch.html"),
        new("closure_frmengineersearch.html", "FrmEngineerSearch — Nghiệp vụ đối chiếu", "closure", "/#/screen/closure_frmengineersearch.html"),
        new("closure_frmfivedealersalespivot.html", "FrmFiveDealerSalesPivot — Nghiệp vụ đối chiếu", "closure", "/#/screen/closure_frmfivedealersalespivot.html"),
        new("closure_frmfivedealerstatus.html", "FrmFiveDealerStatus — Nghiệp vụ đối chiếu", "closure", "/#/screen/closure_frmfivedealerstatus.html"),
        new("closure_frmhtcnewdlvminutes.html", "FrmHTCNewDlvMinutes — Nghiệp vụ đối chiếu", "closure", "/#/screen/closure_frmhtcnewdlvminutes.html"),
        new("closure_frmimportserpartoo.html", "FrmImportSerPartOO — Nghiệp vụ đối chiếu", "closure", "/#/screen/closure_frmimportserpartoo.html"),
        new("closure_frminsurancecontractsearch.html", "FrmInsuranceContractSearch — Nghiệp vụ đối chiếu", "closure", "/#/screen/closure_frminsurancecontractsearch.html"),
        new("closure_frminsurancemodify.html", "FrmInsuranceModify — Nghiệp vụ đối chiếu", "closure", "/#/screen/closure_frminsurancemodify.html"),
        new("closure_frminsurancereport.html", "FrmInsuranceReport — Nghiệp vụ đối chiếu", "closure", "/#/screen/closure_frminsurancereport.html"),
        new("closure_frminsurancesearch.html", "FrmInsuranceSearch — Nghiệp vụ đối chiếu", "closure", "/#/screen/closure_frminsurancesearch.html"),
        new("closure_frminvcode_location.html", "FrmInvCode_Location — Nghiệp vụ đối chiếu", "closure", "/#/screen/closure_frminvcode_location.html"),
        new("closure_frminvoiceshow.html", "In hóa đơn lệnh sửa chữa RO (FrmInvoiceShow)", "closure", "/#/screen/closure_frminvoiceshow.html"),
        new("closure_frminvreportshow.html", "In báo cáo xuất kho dịch vụ (FrmInvReportShow)", "closure", "/#/screen/closure_frminvreportshow.html"),
        new("closure_frmjdpowertermsearch.html", "FrmJDPowerTermSearch — Nghiệp vụ đối chiếu", "closure", "/#/screen/closure_frmjdpowertermsearch.html"),
        new("closure_frmlenkehoach_banhang.html", "FrmLenKeHoach_BanHang — Nghiệp vụ đối chiếu", "closure", "/#/screen/closure_frmlenkehoach_banhang.html"),
        new("closure_frmlocationcreate.html", "FrmLocationCreate — Nghiệp vụ đối chiếu", "closure", "/#/screen/closure_frmlocationcreate.html"),
        new("closure_frmlocationmodify.html", "FrmLocationModify — Nghiệp vụ đối chiếu", "closure", "/#/screen/closure_frmlocationmodify.html"),
        new("closure_frmlocationsearch.html", "FrmLocationSearch — Nghiệp vụ đối chiếu", "closure", "/#/screen/closure_frmlocationsearch.html"),
        new("closure_frmmngdr.html", "FrmMngDR — Nghiệp vụ đối chiếu", "closure", "/#/screen/closure_frmmngdr.html"),
        new("closure_frmmnggrtdetail.html", "FrmMngGrtDetail — Nghiệp vụ đối chiếu", "closure", "/#/screen/closure_frmmnggrtdetail.html"),
        new("closure_frmmngtkhq.html", "FrmMngTKHQ — Nghiệp vụ đối chiếu", "closure", "/#/screen/closure_frmmngtkhq.html"),
        new("closure_frmmodelcreate.html", "FrmModelCreate — Nghiệp vụ đối chiếu", "closure", "/#/screen/closure_frmmodelcreate.html"),
        new("closure_frmmodelmodify.html", "FrmModelModify — Nghiệp vụ đối chiếu", "closure", "/#/screen/closure_frmmodelmodify.html"),
        new("closure_frmmodelsearch.html", "FrmModelSearch — Nghiệp vụ đối chiếu", "closure", "/#/screen/closure_frmmodelsearch.html"),
        new("closure_frmmstbomcreate.html", "FrmMstBOMCreate — Nghiệp vụ đối chiếu", "closure", "/#/screen/closure_frmmstbomcreate.html"),
        new("closure_frmmstsuppliermodify.html", "FrmMstSupplierModify — Nghiệp vụ đối chiếu", "closure", "/#/screen/closure_frmmstsuppliermodify.html"),
        new("closure_frmmstsuppliersearch.html", "FrmMstSupplierSearch — Nghiệp vụ đối chiếu", "closure", "/#/screen/closure_frmmstsuppliersearch.html"),
        new("closure_frmnewdealfromretail.html", "FrmNewDealFromRetail — Nghiệp vụ đối chiếu", "closure", "/#/screen/closure_frmnewdealfromretail.html"),
        new("closure_frmnewmsgdeliverycar.html", "FrmNewMsgDeliveryCar — Nghiệp vụ đối chiếu", "closure", "/#/screen/closure_frmnewmsgdeliverycar.html"),
        new("closure_frmnewtkhq.html", "FrmNewTKHQ — Nghiệp vụ đối chiếu", "closure", "/#/screen/closure_frmnewtkhq.html"),
        new("closure_frmorderpartmodify.html", "FrmOrderPartModify — Nghiệp vụ đối chiếu", "closure", "/#/screen/closure_frmorderpartmodify.html"),
        new("closure_frmorderpartstocksearch.html", "FrmOrderPartStockSearch — Nghiệp vụ đối chiếu", "closure", "/#/screen/closure_frmorderpartstocksearch.html"),
        new("closure_frmordersomodify.html", "FrmOrderSOModify — Nghiệp vụ đối chiếu", "closure", "/#/screen/closure_frmordersomodify.html"),
        new("closure_frmpartpriceimport.html", "FrmPartPriceImport — Nghiệp vụ đối chiếu", "closure", "/#/screen/closure_frmpartpriceimport.html"),
        new("closure_frmpartpricesearch.html", "FrmPartPriceSearch — Nghiệp vụ đối chiếu", "closure", "/#/screen/closure_frmpartpricesearch.html"),
        new("closure_frmpartquotationsearch.html", "FrmPartQuotationSearch — Nghiệp vụ đối chiếu", "closure", "/#/screen/closure_frmpartquotationsearch.html"),
        new("closure_frmpartreplace.html", "FrmPartReplace — Nghiệp vụ đối chiếu", "closure", "/#/screen/closure_frmpartreplace.html"),
        new("closure_frmpartrosearch.html", "FrmPartROSearch — Nghiệp vụ đối chiếu", "closure", "/#/screen/closure_frmpartrosearch.html"),
        new("closure_frmpartshow.html", "In bảng kê phụ tùng (FrmPartShow)", "closure", "/#/screen/closure_frmpartshow.html"),
        new("closure_frmpartstocksearch.html", "FrmPartStockSearch — Nghiệp vụ đối chiếu", "closure", "/#/screen/closure_frmpartstocksearch.html"),
        new("closure_frmparttypemodify.html", "FrmPartTypeModify — Nghiệp vụ đối chiếu", "closure", "/#/screen/closure_frmparttypemodify.html"),
        new("closure_frmparttypesearch.html", "FrmPartTypeSearch — Nghiệp vụ đối chiếu", "closure", "/#/screen/closure_frmparttypesearch.html"),
        new("closure_frmpivottonkhonpp.html", "Báo cáo Pivot tồn kho NPP (FrmPivotTonkhoNPP)", "closure", "/#/screen/closure_frmpivottonkhonpp.html"),
        new("closure_frmpmreportbydealer.html", "Báo cáo thanh toán theo Đại lý (FrmPMReportByDealer)", "closure", "/#/screen/closure_frmpmreportbydealer.html"),
        new("closure_frmpmreportbymodel.html", "Báo cáo thanh toán theo Model (FrmPMReportByModel)", "closure", "/#/screen/closure_frmpmreportbymodel.html"),
        new("closure_frmquanlygiaichap.html", "FrmQuanLyGiaiChap — Nghiệp vụ đối chiếu", "closure", "/#/screen/closure_frmquanlygiaichap.html"),
        new("closure_frmquyettoanbyorder.html", "In quyết toán theo đơn hàng (FrmQuyettoanByOrder)", "closure", "/#/screen/closure_frmquyettoanbyorder.html"),
        new("closure_frmreq_partprice_detail.html", "FrmReq_PartPrice_Detail — Nghiệp vụ đối chiếu", "closure", "/#/screen/closure_frmreq_partprice_detail.html"),
        new("closure_frmreq_partpricemng.html", "FrmReq_PartPriceMng — Nghiệp vụ đối chiếu", "closure", "/#/screen/closure_frmreq_partpricemng.html"),
        new("closure_frmroservicepackagesearchcreate.html", "FrmROServicePackageSearchCreate — Nghiệp vụ đối chiếu", "closure", "/#/screen/closure_frmroservicepackagesearchcreate.html"),
        new("closure_frmrostockrequisitionlist.html", "FrmROStockRequisitionList — Nghiệp vụ đối chiếu", "closure", "/#/screen/closure_frmrostockrequisitionlist.html"),
        new("closure_frmrpt_hischangepricecar.html", "FrmRpt_HisChangePriceCar — Nghiệp vụ đối chiếu", "closure", "/#/screen/closure_frmrpt_hischangepricecar.html"),
        new("closure_frmsalesreportbydealer.html", "FrmSalesReportByDealer — Nghiệp vụ đối chiếu", "closure", "/#/screen/closure_frmsalesreportbydealer.html"),
        new("closure_frmsearchcarupdateorderpolicy.html", "Tìm xe cập nhật chính sách đầu kéo (FrmSearchCarUpdateOrderPolicy)", "closure", "/#/screen/closure_frmsearchcarupdateorderpolicy.html"),
        new("closure_frmsearchvinformsgdlvcar.html", "FrmSearchVinForMsgDlvCar — Nghiệp vụ đối chiếu", "closure", "/#/screen/closure_frmsearchvinformsgdlvcar.html"),
        new("closure_frmservicepackagesearch.html", "FrmServicePackageSearch — Nghiệp vụ đối chiếu", "closure", "/#/screen/closure_frmservicepackagesearch.html"),
        new("closure_frmservicereportshow.html", "In báo cáo tổng hợp dịch vụ (FrmServiceReportShow)", "closure", "/#/screen/closure_frmservicereportshow.html"),
        new("closure_frmshareinfodeliveryplan.html", "Chia sẻ thông tin kế hoạch giao xe (FrmShareInfoDeliveryPlan)", "closure", "/#/screen/closure_frmshareinfodeliveryplan.html"),
        new("closure_frmsharepartpublic.html", "FrmSharePartPublic — Nghiệp vụ đối chiếu", "closure", "/#/screen/closure_frmsharepartpublic.html"),
        new("closure_frmsireject.html", "FrmSIReject — Nghiệp vụ đối chiếu", "closure", "/#/screen/closure_frmsireject.html"),
        new("closure_frmsoreject.html", "FrmSOReject — Nghiệp vụ đối chiếu", "closure", "/#/screen/closure_frmsoreject.html"),
        new("closure_frmstockadjsearch.html", "FrmStockAdjSearch — Nghiệp vụ đối chiếu", "closure", "/#/screen/closure_frmstockadjsearch.html"),
        new("closure_frmstockbalancequantity.html", "FrmStockBalanceQuantity — Nghiệp vụ đối chiếu", "closure", "/#/screen/closure_frmstockbalancequantity.html"),
        new("closure_frmstockinpaperreportshow.html", "In phiếu nhập kho phụ tùng (FrmStockInPaperReportShow)", "closure", "/#/screen/closure_frmstockinpaperreportshow.html"),
        new("closure_frmstockinsearch.html", "FrmStockInSearch — Nghiệp vụ đối chiếu", "closure", "/#/screen/closure_frmstockinsearch.html"),
        new("closure_frmstockmodify.html", "FrmStockModify — Nghiệp vụ đối chiếu", "closure", "/#/screen/closure_frmstockmodify.html"),
        new("closure_frmstockoutcreatebyorder.html", "FrmStockOutCreateByOrder — Nghiệp vụ đối chiếu", "closure", "/#/screen/closure_frmstockoutcreatebyorder.html"),
        new("closure_frmstockoutcreatesvadj.html", "FrmStockOutCreateSvAdj — Nghiệp vụ đối chiếu", "closure", "/#/screen/closure_frmstockoutcreatesvadj.html"),
        new("closure_frmstockoutordersearch.html", "FrmStockOutOrderSearch — Nghiệp vụ đối chiếu", "closure", "/#/screen/closure_frmstockoutordersearch.html"),
        new("closure_frmstockoutpaperreportshow.html", "In phiếu xuất kho phụ tùng (FrmStockOutPaperReportShow)", "closure", "/#/screen/closure_frmstockoutpaperreportshow.html"),
        new("closure_frmstockoutsearch.html", "FrmStockOutSearch — Nghiệp vụ đối chiếu", "closure", "/#/screen/closure_frmstockoutsearch.html"),
        new("closure_frmstocksearch.html", "FrmStockSearch — Nghiệp vụ đối chiếu", "closure", "/#/screen/closure_frmstocksearch.html"),
        new("closure_frmtaodenghigiaichap.html", "Tạo đề nghị giải chấp xe (FrmTaoDeNghiGiaiChap)", "closure", "/#/screen/closure_frmtaodenghigiaichap.html"),
        new("closure_frmtotalstockrepairorder.html", "FrmTotalStockRepairOrder — Nghiệp vụ đối chiếu", "closure", "/#/screen/closure_frmtotalstockrepairorder.html"),
        new("closure_frmtrademarkmodify.html", "FrmTradeMarkModify — Nghiệp vụ đối chiếu", "closure", "/#/screen/closure_frmtrademarkmodify.html"),
        new("closure_frmtrademarksearch.html", "FrmTradeMarkSearch — Nghiệp vụ đối chiếu", "closure", "/#/screen/closure_frmtrademarksearch.html"),
        new("closure_frmtstpart_search.html", "FrmTSTPart_Search — Nghiệp vụ đối chiếu", "closure", "/#/screen/closure_frmtstpart_search.html"),
        new("closure_frmupdatehisorderpolicy.html", "Cập nhật lịch sử chính sách đầu kéo (FrmUpdateHisOrderPolicy)", "closure", "/#/screen/closure_frmupdatehisorderpolicy.html"),
        new("closure_frmdatattcck_tckt.html", "Báo cáo dữ liệu TT chậm CK - TCKT (FrmDataTTCCK_TCKT)", "closure", "/#/screen/closure_frmdatattcck_tckt.html"),
        new("closure_frmmng_device_car_upd.html", "FrmMng_Device_Car_Upd — Nghiệp vụ đối chiếu", "closure", "/#/screen/closure_frmmng_device_car_upd.html"),
        new("closure_frmmng_reportdata_month.html", "FrmMng_ReportData_Month — Nghiệp vụ đối chiếu", "closure", "/#/screen/closure_frmmng_reportdata_month.html"),
        new("closure_frmmngprinciplecontractdealer.html", "Quản lý HĐ nguyên tắc phía Đại lý (FrmMngPrincipleContractDealer)", "closure", "/#/screen/closure_frmmngprinciplecontractdealer.html"),
        new("closure_frmmngprinciplecontracthtc.html", "FrmMngPrincipleContractHtc — Nghiệp vụ đối chiếu", "closure", "/#/screen/closure_frmmngprinciplecontracthtc.html"),
        new("closure_frmmst_zone.html", "FrmMst_Zone — Nghiệp vụ đối chiếu", "closure", "/#/screen/closure_frmmst_zone.html"),
        new("closure_frmnew_dieu_khoan_thanhtoan.html", "FrmNew_Dieu_Khoan_ThanhToan — Nghiệp vụ đối chiếu", "closure", "/#/screen/closure_frmnew_dieu_khoan_thanhtoan.html"),
        new("closure_frmsearchforcardeliverydate_update.html", "FrmSearchForCarDeliveryDate_Update — Nghiệp vụ đối chiếu", "closure", "/#/screen/closure_frmsearchforcardeliverydate_update.html"),
        new("closure_frmsearchforcusinvoice_update.html", "FrmSearchForCusInvoice_Update — Nghiệp vụ đối chiếu", "closure", "/#/screen/closure_frmsearchforcusinvoice_update.html"),
        new("closure_frmsearchfordlr_contract_update.html", "FrmSearchForDlr_Contract_Update — Nghiệp vụ đối chiếu", "closure", "/#/screen/closure_frmsearchfordlr_contract_update.html"),
        new("closure_frmsearchfordlr_contract_updatesmcode.html", "FrmSearchForDlr_Contract_UpdateSMCode — Nghiệp vụ đối chiếu", "closure", "/#/screen/closure_frmsearchfordlr_contract_updatesmcode.html"),
        new("closure_frmsearchfordls_deal_updatebankcode.html", "FrmSearchForDLS_Deal_UpdateBankCode — Nghiệp vụ đối chiếu", "closure", "/#/screen/closure_frmsearchfordls_deal_updatebankcode.html"),
        new("closure_frmsearchforupdatedepartmentandsmtype.html", "FrmSearchForUpdateDepartmentAndSMType — Nghiệp vụ đối chiếu", "closure", "/#/screen/closure_frmsearchforupdatedepartmentandsmtype.html"),
        new("closure_frmsearchforupdateprovinceanddistrict.html", "FrmSearchForUpdateProvinceAndDistrict — Nghiệp vụ đối chiếu", "closure", "/#/screen/closure_frmsearchforupdateprovinceanddistrict.html"),
        new("closure_frmsupportsto_dlvminutes_delete.html", "FrmSupportSto_DlvMinutes_Delete — Nghiệp vụ đối chiếu", "closure", "/#/screen/closure_frmsupportsto_dlvminutes_delete.html"),
        new("closure_frmtaobaocaodukiendathang.html", "Tạo báo cáo dự kiến đặt hàng 12T (FrmTaoBaoCaoDuKienDatHang)", "closure", "/#/screen/closure_frmtaobaocaodukiendathang.html"),
        new("closure_frmtaothanhtoanavn_addcar.html", "Thêm xe vào thanh toán AVN (FrmTaoThanhToanAVN_AddCar)", "closure", "/#/screen/closure_frmtaothanhtoanavn_addcar.html"),
        new("closure_frmtaothanhtoangps_addcar.html", "Thêm xe vào thanh toán GPS (FrmTaoThanhToanGPS_AddCar)", "closure", "/#/screen/closure_frmtaothanhtoangps_addcar.html"),
        new("closure_frmtaothanhtoanvantaibaohiem_addcar.html", "Thêm xe vào TT Vận tải & BH (FrmTaoThanhToanVanTaiBaoHiem_AddCar)", "closure", "/#/screen/closure_frmtaothanhtoanvantaibaohiem_addcar.html"),
        new("closure_frmupdate_so_approved_date.html", "FrmUpdate_SO_Approved_Date — Nghiệp vụ đối chiếu", "closure", "/#/screen/closure_frmupdate_so_approved_date.html"),
        new("closure_frmxntquyendoino.html", "FrmXNTQuyenDoiNo — Nghiệp vụ đối chiếu", "closure", "/#/screen/closure_frmxntquyendoino.html"),
        new("closure_frmxuathoso.html", "Báo cáo xuất hồ sơ xe (FrmXuatHoSo)", "closure", "/#/screen/closure_frmxuathoso.html")
    ];
}

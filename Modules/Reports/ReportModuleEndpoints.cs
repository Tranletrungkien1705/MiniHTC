using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using MiniHTC.Data;
using MiniHTC.Models;

namespace MiniHTC.Services;

/// <summary>
/// Module Reports độc lập — port 1:1 3 màn hình báo cáo lõi CHUA_CO:
/// 1) FrmRptDMS40_GuaranteeBank.cs (2010.HTC — TERP.BizBank/Report.cs:6018 Rpt_CarGuarantee_GPS_New20190326 + :6601 Pmt_Guarantee_DealerCode_GetX)
/// 2) FrmWarrantyReport.cs (2021.1.TCMotor — TERP.BizCarSv/BizCarSv.WarrantyReport.cs: Create_V2, Update_V2, ItemStatus_Update_V2, Approve_Check, Delete, Get)
/// 3) FrmWarrantyReportHTCApproved.cs (2021.1.TCMotor — TERP.BizCarSv/BizCarSv.WarrantyReport.cs: HTCConfirm, HTCApproved_New20230112, HTCReject, UpdateStatus)
/// </summary>
public static class ReportModuleEndpoints
{
    // Danh sách đại lý bị ngắt bảo hành cố định trong FrmWarrantyReport.SetEnableButton (dòng 1851-1857)
    private static readonly HashSet<string> BlockedWarrantyDealers = new(StringComparer.OrdinalIgnoreCase)
    {
        "VC060", "VN101", "VN009", "VS056", "VN065", "VN043"
    };

    private const string CusRequestPlaceholder = "Triệu chứng lỗi là gì, xảy ra khi nào, tần suất,...";
    private const string CarStatusPlaceholder = "Kiểm tra như thế nào, lỗi như thế nào, phụ tùng nào lỗi,...";

    private static string? WarrantyStatusText(string? code) => (code ?? "").Trim().ToUpperInvariant() switch
    {
        "PEND" or "PENDING" => "Chưa gửi",
        "SENT" => "Chờ xem xét",
        "CONF" or "CONFIRMED" => "Chờ duyệt",
        "ACCE" or "ACCEPTED" => "Chấp thuận B.H",
        "REJ" or "REJECTED" => "Không duyệt",
        "REVERT" or "REVERTED" => "HTC Hoàn trả",
        _ => null
    };

    private static string NormalizeWarrantyStatus(string? code) => (code ?? "").Trim().ToUpperInvariant() switch
    {
        "PENDING" => "PEND",
        "CONFIRMED" => "CONF",
        "ACCEPTED" => "ACCE",
        "REJECTED" => "REJ",
        "REVERTED" => "REVERT",
        var s => s
    };

    private static string? Clean(string? v) => string.IsNullOrWhiteSpace(v) ? null : v.Trim();

    public static void MapModuleReports(this WebApplication app)
    {
        // =========================================================================
        // CỤM 1: BÁO CÁO XE BẢO LÃNH NGÂN HÀNG — FrmRptDMS40_GuaranteeBank.cs (66 cột)
        // Nguồn LIVE: TERP.WSBank/WSBank.cs:1965 -> TERP.BizBank/Report.cs:6018 Rpt_CarGuarantee_GPS_New20190326
        //             TERP.WSBank/WSBank.cs:1772 -> TERP.BizBank/Report.cs:6601 Pmt_Guarantee_DealerCode_GetX
        // =========================================================================

        app.MapGet("/api/mod/reports/guarantee-bank/dealers", async (
            AppDbContext db, ITenantContext t, string? bankBUPattern) =>
        {
            var pattern = Clean(bankBUPattern)?.TrimEnd('%').ToUpperInvariant();
            var banks = await db.MstBanks.Where(b => b.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var allowedBankCodes = pattern is null
                ? banks.Select(b => b.BankCode).ToHashSet(StringComparer.OrdinalIgnoreCase)
                : banks.Where(b => (b.BankBUCode ?? "").ToUpperInvariant().StartsWith(pattern))
                       .Select(b => b.BankCode).ToHashSet(StringComparer.OrdinalIgnoreCase);

            var grts = await db.BankGuarantees.Where(g => g.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            // Pmt_Guarantee_DealerCode_GetX: UNION đại lý qua BankCode (phát hành) và BankCodeMonitor (giám sát)
            var grtDealerCodes = grts
                .Where(g => allowedBankCodes.Contains(g.BankCode)
                         || (!string.IsNullOrWhiteSpace(g.BankCodeMonitor) && allowedBankCodes.Contains(g.BankCodeMonitor)))
                .Select(g => g.DealerCode)
                .Where(c => !string.IsNullOrWhiteSpace(c))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);

            var dealers = await db.Dealers.Where(d => d.OrgId == t.OrgId)
                .OrderBy(d => d.DealerCode)
                .Select(d => new { d.DealerCode, d.DealerName, inGuarantee = grtDealerCodes.Contains(d.DealerCode) })
                .ToListAsync();

            var filteredDealers = (pattern is not null || grtDealerCodes.Count > 0)
                ? dealers.Where(d => d.inGuarantee).ToList()
                : dealers;

            var activeBanks = banks
                .Where(b => b.FlagActive == "1")
                .OrderBy(b => b.BankCode)
                .Select(b => new { b.BankCode, b.BankName, b.FlagActive, b.BankBUCode, b.FlagMonitorBank })
                .ToList();

            return Results.Ok(new
            {
                dealers = filteredDealers,
                banks = activeBanks,
                sourceMethod = "Pmt_Guarantee_DealerCode_GetX (TERP.BizBank/Report.cs:6601)"
            });
        }).RequireAuthorization();

        app.MapGet("/api/mod/reports/guarantee-bank", async (
            AppDbContext db, ITenantContext t,
            string? dealerCode,
            string? bankCode,
            string? vin,
            DateTime? deliveryEndDateFrom,
            DateTime? deliveryEndDateTo,
            DateTime? dealDateFrom,
            DateTime? dealDateTo,
            DateTime? unMapDateTimeFrom,
            DateTime? unMapDateTimeTo,
            DateTime? mortageEndDateFrom,
            DateTime? mortageEndDateTo,
            DateTime? dateStartFrom,
            DateTime? dateStartTo,
            string? statusDetail,      // "" tất cả | "0" chưa bán | "1" đã bán
            string? mapStatus,         // "" tất cả | "0" đã tháo | "1" đang map
            string? flagBankCodeMonitor, // "1" ngân hàng giám sát | "0" ngân hàng phát hành
            string? bankBUPattern) =>
        {
            // Guard 1: CheckDate() bắt buộc nhập khoảng ngày nhận xe (FrmRptDMS40_GuaranteeBank.cs:537-553)
            if (deliveryEndDateFrom is null)
                return Results.BadRequest(new
                {
                    error = "Rpt_CarGuarantee_GPS_InvalidDeliveryEndDateFrom",
                    message = "Phải nhập ngày nhận xe (từ ngày)."
                });
            if (deliveryEndDateTo is null)
                return Results.BadRequest(new
                {
                    error = "Rpt_CarGuarantee_GPS_InvalidDeliveryEndDateTo",
                    message = "Phải nhập ngày nhận xe (đến ngày)."
                });
            if (deliveryEndDateFrom.Value.Date > deliveryEndDateTo.Value.Date)
                return Results.BadRequest(new
                {
                    error = "Rpt_CarGuarantee_GPS_InvalidDateRange",
                    message = "Ngày nhận xe từ ngày không được lớn hơn đến ngày."
                });

            var stDetail = (statusDetail ?? "").Trim();
            if (stDetail is not ("" or "0" or "1"))
                return Results.BadRequest(new
                {
                    error = "Rpt_CarGuarantee_GPS_InvalidStatusDetail",
                    message = "Trạng thái bán lẻ chỉ nhận '', '0' (Chưa bán) hoặc '1' (Đã bán)."
                });
            var stMap = (mapStatus ?? "").Trim();
            if (stMap is not ("" or "0" or "1"))
                return Results.BadRequest(new
                {
                    error = "Rpt_CarGuarantee_GPS_InvalidMapStatus",
                    message = "Trạng thái lắp GPS chỉ nhận '', '0' (Đã tháo) hoặc '1' (Đang map)."
                });

            // Chuẩn hoá cận ngày đúng StdDTimeBeginDay / StdDTimeEndDay (Report.cs:6091-6098)
            var dlvFrom = deliveryEndDateFrom.Value.Date;
            var dlvTo = deliveryEndDateTo.Value.Date.AddDays(1).AddTicks(-1);
            var unMapFrom = unMapDateTimeFrom?.Date;
            var unMapTo = unMapDateTimeTo?.Date.AddDays(1).AddTicks(-1);
            var dDealFrom = dealDateFrom?.Date;
            var dDealTo = dealDateTo?.Date.AddDays(1).AddTicks(-1);
            var dMortFrom = mortageEndDateFrom?.Date;
            var dMortTo = mortageEndDateTo?.Date.AddDays(1).AddTicks(-1);
            var dStartFrom = dateStartFrom?.Date;
            var dStartTo = dateStartTo?.Date.AddDays(1).AddTicks(-1);

            var fDealer = Clean(dealerCode);
            var fBank = Clean(bankCode);
            var fVin = Clean(vin);
            var fMonitor = (flagBankCodeMonitor ?? "").Trim();
            var fBuPat = Clean(bankBUPattern)?.TrimEnd('%').ToUpperInvariant();

            // Tải các bảng tham gia chuỗi JOIN của Rpt_CarGuarantee_GPS_New20190326 (Report.cs:6130-6374)
            var grts = await db.BankGuarantees.Where(x => x.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            // Pmt_GuaranteeDetail: CHỈ xét GuaranteeDetailStatus IN ('A','F') (dòng 6137)
            var grtDtls = await db.BankGuaranteeDtls
                .Where(x => x.OrgId == t.OrgId && (x.GuaranteeDetailStatus == "A" || x.GuaranteeDetailStatus == "F"))
                .AsNoTracking().ToListAsync();
            var banks = await db.MstBanks.Where(x => x.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var dealers = await db.Dealers.Where(x => x.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var cars = await db.CarVinMasters.Where(x => x.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var specs = await db.CarSpecs.Where(x => x.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var models = await db.CarModelStds.Where(x => x.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var colors = await db.MstCarColors.Where(x => x.OrgId == t.OrgId).AsNoTracking().ToListAsync();

            // Hỗ trợ đọc cả bảng BankTransportMinutes/BankDoCars lẫn TransportMinutes/DeliveryOrderCars
            var bankTms = await db.BankTransportMinutes.Where(x => x.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var bankTmCars = await db.BankTmCars.Where(x => x.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var stdTms = await db.TransportMinutes.Where(x => x.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var stdTmCars = await db.TransportMinutesCars.Where(x => x.OrgId == t.OrgId).AsNoTracking().ToListAsync();

            var bankDos = await db.BankDeliveryOrders.Where(x => x.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var bankDoCars = await db.BankDoCars.Where(x => x.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var stdDos = await db.DeliveryOrders.Where(x => x.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var stdDoCars = await db.DeliveryOrderCars.Where(x => x.OrgId == t.OrgId).AsNoTracking().ToListAsync();

            // Bán lẻ: Dls_DealDetail (FlagCurrent='1') + DLS_Deal (DealerCodeBuyer IS NULL AND FlagInitDeal='0')
            var dealDtls = await db.DealerDealDetails
                .Where(x => x.OrgId == t.OrgId && x.FlagCurrent == "1")
                .AsNoTracking().ToListAsync();
            var deals = await db.DealerDeals
                .Where(x => x.OrgId == t.OrgId && x.DealerCodeBuyer == null && (x.FlagInitDeal == "0" || x.FlagInitDeal == null))
                .AsNoTracking().ToListAsync();
            var dlrContracts = await db.DlrContracts.Where(x => x.OrgId == t.OrgId).AsNoTracking().ToListAsync();

            // Hợp đồng đại lý DMS40 + biên bản huỷ (phục vụ đủ 66 cột nguồn FrmRptDMS40_GuaranteeBank)
            var dmsContracts = await db.DmsDealerContracts.Where(x => x.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var dmsContractDtls = await db.DmsDealerContractDtls.Where(x => x.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var contractCancels = await db.DlrContractCancels.Where(x => x.OrgId == t.OrgId).AsNoTracking().ToListAsync();

            // Thanh toán: Pmt_Payment (PaymentStatus IN ('A','F')) + Pmt_PaymentDetail
            var paidPayments = await db.PmtPayments
                .Where(x => x.OrgId == t.OrgId && (x.PaymentStatus == "A" || x.PaymentStatus == "F"))
                .Select(x => x.PaymentNo)
                .ToListAsync();
            var paidPaymentSet = paidPayments.ToHashSet(StringComparer.OrdinalIgnoreCase);
            var paidDetails = await db.PmtPaymentDetails
                .Where(x => x.OrgId == t.OrgId && paidPaymentSet.Contains(x.PaymentNo))
                .AsNoTracking().ToListAsync();

            // GPS: Sto_StoTransactionGPS & Sto_StoBalanceGPS
            var gpsTx = await db.GpsTransactions.Where(x => x.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var gpsBalances = await db.GpsBalances.Where(x => x.OrgId == t.OrgId).AsNoTracking().ToListAsync();

            // Tra cứu nhanh
            var bankByCode = banks.GroupBy(b => b.BankCode, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
            var dealerByCode = dealers.GroupBy(d => d.DealerCode, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
            var grtById = grts.ToDictionary(g => g.Id);
            var carByVin = cars.GroupBy(c => c.VIN, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
            var specByCode = specs.GroupBy(s => s.SpecCode, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
            var modelByCode = models.GroupBy(m => m.ModelCode, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
            var dlrCtrByNo = dlrContracts.GroupBy(c => c.DlrContractNo, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
            var dmsCtrByNo = dmsContracts.GroupBy(c => c.DlrCtrNo, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
            var dealById = deals.ToDictionary(d => d.Id);
            var bankDoById = bankDos.ToDictionary(d => d.Id);
            var stdDoById = stdDos.ToDictionary(d => d.Id);
            var bankTmById = bankTms.ToDictionary(m => m.Id);
            var stdTmById = stdTms.ToDictionary(m => m.Id);

            // Tổng tiền thanh toán đã duyệt theo (CarId/VIN, GuaranteeNo) — #tbl_Car_Car_PmtGuarantee (dòng 6277-6295)
            var paidByCarAndGrt = paidDetails
                .GroupBy(p => $"{(p.CarId ?? "").Trim().ToUpperInvariant()}|{(p.GuaranteeNo ?? "").Trim().ToUpperInvariant()}")
                .ToDictionary(g => g.Key, g => g.Sum(x => x.Amount ?? 0m));

            var results = new List<object>();
            var idx = 0;

            foreach (var pmgd in grtDtls)
            {
                if (!grtById.TryGetValue(pmgd.GuaranteeId, out var pmg)) continue;
                // inner join Mst_Bank mb on pmg.BankCode = mb.BankCode (dòng 6131)
                if (!bankByCode.TryGetValue(pmg.BankCode, out var mb)) continue;
                MstBank? mbMonitor = null;
                if (!string.IsNullOrWhiteSpace(pmg.BankCodeMonitor))
                    bankByCode.TryGetValue(pmg.BankCodeMonitor, out mbMonitor);

                // RBAC tầm nhìn ngân hàng (dòng 6396-6403)
                if (fBuPat is not null)
                {
                    var matchIssuing = (mb.BankBUCode ?? "").ToUpperInvariant().StartsWith(fBuPat);
                    var matchMonitor = (mbMonitor?.BankBUCode ?? "").ToUpperInvariant().StartsWith(fBuPat);
                    if (fMonitor == "1") { if (!matchIssuing && !matchMonitor) continue; }
                    else { if (!matchIssuing) continue; }
                }

                var carKey = !string.IsNullOrWhiteSpace(pmgd.CarId) ? pmgd.CarId! : pmgd.VIN;
                if (!carByVin.TryGetValue(pmgd.VIN, out var cv))
                    carByVin.TryGetValue(carKey, out cv);
                // Return query: inner join Car_Car cc & Car_VIN cv & Mst_Dealer md (dòng 6335-6340)
                if (cv is null) continue;
                var effectiveDealerCode = !string.IsNullOrWhiteSpace(cv.DealerCode) ? cv.DealerCode! : pmg.DealerCode;
                if (!dealerByCode.TryGetValue(effectiveDealerCode, out var md)) continue;

                // Bộ lọc exact = (dòng 6164-6166)
                if (fDealer is not null && !string.Equals(effectiveDealerCode, fDealer, StringComparison.OrdinalIgnoreCase)) continue;
                if (fBank is not null && !string.Equals(pmg.BankCode, fBank, StringComparison.OrdinalIgnoreCase)) continue;
                if (fVin is not null && !string.Equals(cv.VIN, fVin, StringComparison.OrdinalIgnoreCase)) continue;

                // Biên bản bàn giao (chỉ xét TransportMinutesStatus IN ('A','C') — dòng 6142 & 6355)
                string? tmNo = null;
                string? tmStatus = null;
                string? tmDoNo = null;
                var bTmCar = bankTmCars.FirstOrDefault(x =>
                    string.Equals(x.CarId, carKey, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(x.VIN, cv.VIN, StringComparison.OrdinalIgnoreCase));
                if (bTmCar is not null && bankTmById.TryGetValue(bTmCar.TransportMinuteId, out var bTm))
                {
                    var stNorm = bTm.Status is "Approved" ? "A" : (bTm.Status is "Cancel" ? "C" : bTm.Status);
                    if (stNorm is "A" or "C")
                    {
                        tmNo = bTm.TransportMinutesNo;
                        tmStatus = stNorm;
                        tmDoNo = bTmCar.DeliveryOrderNo;
                    }
                }
                if (tmNo is null)
                {
                    var sTmCar = stdTmCars.FirstOrDefault(x =>
                        string.Equals(x.CarId, carKey, StringComparison.OrdinalIgnoreCase)
                        || string.Equals(x.Vin, cv.VIN, StringComparison.OrdinalIgnoreCase));
                    if (sTmCar is not null && stdTmById.TryGetValue(sTmCar.MinutesId, out var sTm))
                    {
                        var stNorm = sTm.Status is "Approved" ? "A" : (sTm.Status is "Cancel" ? "C" : sTm.Status);
                        if (stNorm is "A" or "C")
                        {
                            tmNo = sTm.TransportMinutesNo;
                            tmStatus = stNorm;
                            tmDoNo = sTmCar.DoNo;
                        }
                    }
                }

                // Lệnh xuất xe (Car_DeliveryOrderDetail — dòng 6143-6145)
                string? doNo = null;
                DateTime? deliveryOutDate = null;
                DateTime? deliveryEndDate = null;
                var bDoCar = bankDoCars.FirstOrDefault(x =>
                    (string.Equals(x.CarId, carKey, StringComparison.OrdinalIgnoreCase) || string.Equals(x.VIN, cv.VIN, StringComparison.OrdinalIgnoreCase))
                    && (tmDoNo is null || (bankDoById.TryGetValue(x.DeliveryOrderId, out var bdoCheck) && string.Equals(bdoCheck.DONo, tmDoNo, StringComparison.OrdinalIgnoreCase))));
                if (bDoCar is not null)
                {
                    doNo = bankDoById.TryGetValue(bDoCar.DeliveryOrderId, out var bdo) ? bdo.DONo : tmDoNo;
                    deliveryOutDate = bDoCar.DeliveryOutDate;
                    deliveryEndDate = bDoCar.DeliveryEndDate;
                }
                else
                {
                    var sDoCar = stdDoCars.FirstOrDefault(x =>
                        (string.Equals(x.CarId, carKey, StringComparison.OrdinalIgnoreCase) || string.Equals(x.Vin, cv.VIN, StringComparison.OrdinalIgnoreCase))
                        && (tmDoNo is null || (stdDoById.TryGetValue(x.DoId, out var sdoCheck) && string.Equals(sdoCheck.DoNo, tmDoNo, StringComparison.OrdinalIgnoreCase))));
                    if (sDoCar is not null)
                    {
                        doNo = stdDoById.TryGetValue(sDoCar.DoId, out var sdo) ? sdo.DoNo : tmDoNo;
                        deliveryOutDate = sDoCar.DeliveryOutDate;
                        deliveryEndDate = sDoCar.DeliveryEndDate;
                    }
                }

                // Lọc ngày nhận xe DeliveryEndDate (bắt buộc — dòng 6168-6169)
                if (deliveryEndDate is null || deliveryEndDate < dlvFrom || deliveryEndDate > dlvTo) continue;

                // Giao dịch bán lẻ (dòng 6152-6158)
                var ddd = dealDtls.FirstOrDefault(x =>
                    string.Equals(x.CarId, carKey, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(x.VIN, cv.VIN, StringComparison.OrdinalIgnoreCase));
                DealerDeal? dd = (ddd is not null && dealById.TryGetValue(ddd.DealId, out var dealFound)) ? dealFound : null;

                // Bộ lọc trạng thái bán lẻ statusDetail (dòng 6406-6413)
                if (stDetail == "1" && dd is null) continue;
                if (stDetail == "0" && dd is not null) continue;

                // Bộ lọc các khoảng ngày tùy chọn (dòng 6170-6175)
                if (dDealFrom is not null && (dd is null || dd.DealDate < dDealFrom)) continue;
                if (dDealTo is not null && (dd is null || dd.DealDate > dDealTo)) continue;
                if (dMortFrom is not null && (cv.MortageEndDate is null || cv.MortageEndDate < dMortFrom)) continue;
                if (dMortTo is not null && (cv.MortageEndDate is null || cv.MortageEndDate > dMortTo)) continue;
                if (dStartFrom is not null && (pmgd.DateStart is null || pmgd.DateStart < dStartFrom)) continue;
                if (dStartTo is not null && (pmgd.DateStart is null || pmgd.DateStart > dStartTo)) continue;

                // Chuỗi tính trạng thái GPS (Report.cs:6184-6274)
                var mapRow = gpsTx
                    .Where(g => (string.Equals(g.VinReal, cv.VIN, StringComparison.OrdinalIgnoreCase)
                                 || string.Equals(g.Vin, cv.VIN, StringComparison.OrdinalIgnoreCase))
                             && string.Equals(g.RefType, "GPSMAPVIN", StringComparison.OrdinalIgnoreCase))
                    .OrderByDescending(g => g.MapDateTime)
                    .FirstOrDefault();
                var unMapRow = mapRow is null ? null : gpsTx
                    .Where(g => (string.Equals(g.VINUnMap, cv.VIN, StringComparison.OrdinalIgnoreCase)
                                 || string.Equals(g.Vin, cv.VIN, StringComparison.OrdinalIgnoreCase))
                             && g.Id > mapRow.Id
                             && string.Equals(g.RefType, "GPSUNMAPVIN", StringComparison.OrdinalIgnoreCase))
                    .OrderByDescending(g => g.MapDateTime)
                    .FirstOrDefault();

                var unMapDTime = unMapRow?.UnMapDateTime;
                var computedMapStatus = unMapDTime is not null ? "0" : (mapRow is null ? "0" : "1");

                // Lọc mapStatus & UnMapDateTime (dòng 6271-6273)
                if (stMap != "" && computedMapStatus != stMap) continue;
                if (unMapFrom is not null && (unMapDTime is null || unMapDTime < unMapFrom)) continue;
                if (unMapTo is not null && (unMapDTime is null || unMapDTime > unMapTo)) continue;

                // Số thiết bị GPS & địa chỉ hiện tại (Sto_StoBalanceGPS + Veloca offline fallback)
                var balGps = gpsBalances.FirstOrDefault(b => string.Equals(b.Vin, cv.VIN, StringComparison.OrdinalIgnoreCase));
                var gpsDvNo = balGps?.GpsDvNo ?? unMapRow?.GpsDvNo ?? mapRow?.GpsDvNo;
                var addressOnline = balGps?.Address ?? unMapRow?.GPSAddress ?? mapRow?.VINAddress;

                // Công thức tài chính 1:1 (Report.cs:6320 & FrmRptDMS40_GuaranteeBank.cs:625-632)
                var payKey1 = $"{carKey.Trim().ToUpperInvariant()}|{pmg.GuaranteeNo.Trim().ToUpperInvariant()}";
                var payKey2 = $"{cv.VIN.Trim().ToUpperInvariant()}|{pmg.GuaranteeNo.Trim().ToUpperInvariant()}";
                var totalPaid = paidByCarAndGrt.TryGetValue(payKey1, out var p1) ? p1
                              : (paidByCarAndGrt.TryGetValue(payKey2, out var p2) ? p2 : 0m);
                var amountGuaranteeNoPmt = pmgd.GrtValue - totalPaid;
                var unitPriceActual = cv.UnitPriceActual ?? 0m;
                var grtPercent = unitPriceActual != 0m ? Math.Round(pmgd.GrtValue * 100m / unitPriceActual, 2) : 0m;

                // Ghép Spec / Model / Color / Contracts
                var specKey = !string.IsNullOrWhiteSpace(cv.ActualSpec) ? cv.ActualSpec! : (cv.SpecCode ?? "");
                specByCode.TryGetValue(specKey, out var mcp);
                if (mcp is null && !string.IsNullOrWhiteSpace(cv.SpecCode))
                    specByCode.TryGetValue(cv.SpecCode!, out mcp);
                CarModelStd? mcm = !string.IsNullOrWhiteSpace(cv.ModelCode) && modelByCode.TryGetValue(cv.ModelCode!, out var mFound) ? mFound : null;

                var mcc = colors.FirstOrDefault(c =>
                    string.Equals(c.ModelCode, cv.ModelCode, StringComparison.OrdinalIgnoreCase)
                    && string.Equals(c.ColorCode, cv.ColorCode, StringComparison.OrdinalIgnoreCase));
                var colorCodeCombine = mcc is not null ? $"{mcc.ColorExtCode}/{mcc.ColorIntCode}" : (cv.ColorCode ?? "");
                var colorNameCombine = mcc is not null ? $"{mcc.ColorExtNameVN}/{mcc.ColorIntNameVN}" : "";
                var colorIntExtEn = mcc is not null ? $"{mcc.ColorExtName}/{mcc.ColorIntName}" : "";

                DlrContract? dc = (dd?.DlrContractNo is not null && dlrCtrByNo.TryGetValue(dd.DlrContractNo, out var dcFound)) ? dcFound : null;
                var dlrCtrNoHtc = pmgd.DlrCtrNo;
                var dmsDtl = dmsContractDtls.FirstOrDefault(d =>
                    string.Equals(d.CarId, carKey, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(d.CarId, cv.VIN, StringComparison.OrdinalIgnoreCase)
                    || (!string.IsNullOrWhiteSpace(dlrCtrNoHtc) && string.Equals(d.DlrCtrNo, dlrCtrNoHtc, StringComparison.OrdinalIgnoreCase)));
                if (string.IsNullOrWhiteSpace(dlrCtrNoHtc)) dlrCtrNoHtc = dmsDtl?.DlrCtrNo;
                DmsDealerContract? dmsCtr = (!string.IsNullOrWhiteSpace(dlrCtrNoHtc) && dmsCtrByNo.TryGetValue(dlrCtrNoHtc!, out var dmsFound)) ? dmsFound : null;
                var cancelRec = contractCancels.FirstOrDefault(c => string.Equals(c.DealerCode, effectiveDealerCode, StringComparison.OrdinalIgnoreCase));

                idx++;
                results.Add(new
                {
                    check = false,
                    index = idx,
                    // --- 28 cột lưới chính Rpt_CarGuarantee_GPS ---
                    md_DealerCode = md.DealerCode,
                    md_DealerName = md.DealerName,
                    carId = carKey,
                    cv_VIN = cv.VIN,
                    cv_SpecCode = cv.SpecCode,
                    cv_ModelCode = cv.ModelCode,
                    model_Name = mcm?.ModelName,
                    mcp_SpecDescription = mcp?.SpecDesc,
                    assembly_Status = mcp?.AssemblyStatus,
                    numberOfSeats = mcp?.NumberOfSeats,
                    cv_EngineNo = cv.EngineNo,
                    color_Code = cv.ColorCode,
                    colorCodeCombine,
                    colorNameCombine,
                    color_Int_Ext_VN = colorNameCombine,
                    color_Int_Ext_EN = colorIntExtEn,
                    cdod_DeliveryOrderNo = doNo,
                    cdod_DeliveryOutDate = deliveryOutDate,
                    cdod_DeliveryEndDate = deliveryEndDate,
                    ctm_TransportMinutesNo = tmNo,
                    ctm_TransportMinutesStatus = tmStatus,
                    cc_DlrCtrNo = dlrCtrNoHtc,
                    guaranteeNo = pmg.GuaranteeNo,
                    bankGuaranteeNo = pmg.BankGuaranteeNo,
                    pmg_BankCode = pmg.BankCode,
                    bankName = mb.BankName,
                    bankCodeMonitor = pmg.BankCodeMonitor,
                    unitPriceActual,
                    pmgd_GrtValue = pmgd.GrtValue,
                    grt_Percent = grtPercent,
                    totalPaidAmount = totalPaid,
                    amountGuaranteeNoPmt,
                    dealDate = dd is not null && dd.DealerCodeBuyer is null ? (DateTime?)dd.DealDate : null,
                    dc_DlrContractNoUser = dc?.DlrContractNoUser,
                    dc_DlrContractNo = dc?.DlrContractNo,
                    gpsDvNo,
                    mapStatus = computedMapStatus,
                    unMapDateTime = unMapDTime,
                    addressOnline,
                    mortageEndDate = cv.MortageEndDate,
                    dateStart = pmgd.DateStart,
                    so_Code = pmgd.SOCode ?? cv.SOCode,
                    // --- Khối hợp đồng đại lý DMS40 (parity đủ 66 cột nguồn FrmRptDMS40_GuaranteeBank) ---
                    dlrCtrNo = dmsCtr?.DlrCtrNo ?? dlrCtrNoHtc,
                    dlrCtrNoParent = dmsCtr?.DlrCtrNoParent,
                    contractDate = dmsCtr?.ContractDate,
                    createDTime = dmsCtr?.CreateDTime,
                    createBy = dmsCtr?.CreateBy,
                    dlrApprDTime = dmsCtr?.DlrApprDTime,
                    dlrApprBy = dmsCtr?.DlrApprBy,
                    htcAppr1DTime = dmsCtr?.HTCAppr1DTime,
                    htcAppr1By = dmsCtr?.HTCAppr1By,
                    htcAppr2DTime = dmsCtr?.HTCAppr2DTime,
                    htcAppr2By = dmsCtr?.HTCAppr2By,
                    dlrSignStatus = dmsCtr?.DlrSignStatus,
                    htcSignStatus = dmsCtr?.HTCSignStatus,
                    dlrCtrStatus = dmsCtr?.DlrCtrStatus,
                    flagDlrCtrAdjust = dmsCtr?.FlagDlrCtrAdjust,
                    bankCodeMD = dmsCtr?.BankCodeMD,
                    dcpType = dmsCtr?.DCPType,
                    totalAmount = dmsCtr?.TotalAmount,
                    fileName = dmsCtr?.FilePath is not null ? Path.GetFileName(dmsCtr.FilePath) : null,
                    filePath = dmsCtr?.FilePath,
                    rejectDTime = dmsCtr?.RejectDTime,
                    rejectBy = dmsCtr?.RejectBy,
                    cancelDTime = dmsCtr?.CancelDTime,
                    cancelBy = dmsCtr?.CancelBy,
                    remark = dmsCtr?.Remark ?? dmsDtl?.Remark,
                    dlrCtrStatusDtl = dmsDtl?.DlrCtrStatusDtl,
                    originNo = dmsDtl?.OriginNo,
                    productionYear = dmsDtl?.ProductionYear,
                    unitPrice = dmsDtl?.UnitPrice,
                    cancelMinutesNo = cancelRec?.ContractCNo
                });
            }

            // Tính tổng footer
            var totalUnitPrice = results.Sum(r => (decimal)r.GetType().GetProperty("unitPriceActual")!.GetValue(r)!);
            var totalGrtValue = results.Sum(r => (decimal)r.GetType().GetProperty("pmgd_GrtValue")!.GetValue(r)!);
            var totalNoPmt = results.Sum(r => (decimal)r.GetType().GetProperty("amountGuaranteeNoPmt")!.GetValue(r)!);
            var soldCount = results.Count(r => r.GetType().GetProperty("dealDate")!.GetValue(r) is not null);
            var gpsMappedCount = results.Count(r => (string)r.GetType().GetProperty("mapStatus")!.GetValue(r)! == "1");

            return Results.Ok(new
            {
                deliveryEndDateFrom = dlvFrom,
                deliveryEndDateTo = deliveryEndDateTo.Value.Date,
                count = results.Count,
                summary = new
                {
                    rowCount = results.Count,
                    totalUnitPriceActual = totalUnitPrice,
                    totalGrtValue,
                    totalAmountGuaranteeNoPmt = totalNoPmt,
                    soldCount,
                    unsoldCount = results.Count - soldCount,
                    gpsMappedCount,
                    gpsUnmappedCount = results.Count - gpsMappedCount
                },
                items = results,
                sourceTrace = "FrmRptDMS40_GuaranteeBank.cs -> WSBank.Rpt_CarGuarantee_GPS -> TERP.BizBank/Report.cs:6018 Rpt_CarGuarantee_GPS_New20190326",
                velocaOfflineNote = "AddressOnline đọc từ Sto_StoBalanceGPS.Address / Sto_StoTransactionGPS.GPSAddress do môi trường offline không gọi API Veloca trực tiếp."
            });
        }).RequireAuthorization();

        // =========================================================================
        // CỤM 2: BÁO CÁO BẢO HÀNH ĐẠI LÝ — FrmWarrantyReport.cs (99 cột)
        // Nguồn LIVE: TERP.BizCarSv/BizCarSv.WarrantyReport.cs
        //   - Ser_ROWarrantyReport_Get / _Get_New20230417
        //   - Ser_ROWarrantyReport_Create_V2 (_Create_20220218)
        //   - Ser_ROWarrantyReport_Update_V2
        //   - Ser_ROWarrantyReport_ItemStatus_Update_V2
        //   - Ser_ROWarrantyReport_Approve_Check
        //   - Ser_ROWarrantyReport_Delete_New20191121
        // =========================================================================

        app.MapGet("/api/mod/reports/warranty/lookups", async (AppDbContext db, ITenantContext t, string? vin) =>
        {
            await ReportModuleSeeder.EnsureReadyAsync(db, t.OrgId);

            var rowTypes = await db.ROWarrantyTypes
                .Where(x => x.OrgId == t.OrgId && x.FlagActive == "1")
                .OrderBy(x => x.ROWTypeCode).ThenBy(x => x.ROWTypeDtlCode)
                .Select(x => new { x.ROWTID, x.ROWTypeCode, x.ROWTypeName, x.ROWTypeDtlCode, x.ROWTypeDtlName })
                .ToListAsync();

            var errors = await db.RoComplaintDiagnosticErrors
                .Where(x => x.OrgId == t.OrgId && x.FlagActive == "1")
                .OrderBy(x => x.ErrorCode)
                .Select(x => new { x.ErrorCode, x.ErrorName, x.ErrorTypeCode })
                .ToListAsync();

            var extraWorks = await db.ExtraWorkMsts
                .Where(x => x.OrgId == t.OrgId && x.FlagActive == "1")
                .OrderBy(x => x.ExtraWorkCode)
                .Select(x => new { x.ExtraWorkCode, x.ExtraWorkName, x.MaxPrice, x.Vat })
                .ToListAsync();

            var extraParts = await db.ExtraPartMsts
                .Where(x => x.OrgId == t.OrgId && x.FlagActive == "1")
                .OrderBy(x => x.PartCode)
                .Select(x => new
                {
                    x.PartCode,
                    vieName = x.PartName,
                    x.Unit,
                    x.Price,
                    x.MaxQuantity,
                    totalLimit = x.Price * x.MaxQuantity
                })
                .ToListAsync();

            var today = DateTime.Now.Date;
            var bulletinsQuery = db.Bulletins.Where(x => x.OrgId == t.OrgId && x.FlagActive == "1");
            var bulletinsRaw = await bulletinsQuery.OrderBy(x => x.BulletinNo).AsNoTracking().ToListAsync();
            if (!string.IsNullOrWhiteSpace(vin))
            {
                var vNorm = vin.Trim().ToUpperInvariant();
                var matchedNos = (await db.BulletinVins
                    .Where(bv => bv.OrgId == t.OrgId && bv.VinNo == vNorm)
                    .Select(bv => bv.BulletinNo).ToListAsync())
                    .ToHashSet(StringComparer.OrdinalIgnoreCase);
                bulletinsRaw = bulletinsRaw.Where(b => matchedNos.Contains(b.BulletinNo)).ToList();
            }

            var bulletins = bulletinsRaw.Select(b => new
            {
                bulletinID = b.Id,
                b.BulletinNo,
                b.DateExpired,
                expired = b.DateExpired.HasValue && b.DateExpired.Value.Date < today
            }).ToList();

            var services = await db.ServiceMstServices
                .Where(s => s.OrgId == t.OrgId && s.FlagActive == "1")
                .OrderBy(s => s.SerCode)
                .Select(s => new { s.SerID, s.SerCode, s.SerName, s.StdManHour, s.Price, vat = s.Vat })
                .ToListAsync();

            var parts = await db.ServiceParts
                .Where(p => p.OrgId == t.OrgId && p.FlagActive == "1")
                .OrderBy(p => p.PartCode)
                .Select(p => new
                {
                    partID = p.PartID ?? p.PartCode,
                    p.PartCode,
                    vieName = p.PartName,
                    p.Unit,
                    p.Price,
                    priceEffect = p.Price,
                    vat = p.VAT ?? 0m,
                    p.Quantity,
                    inventoryQuantity = p.InventoryQuantity ?? p.Quantity,
                    p.FlagInTST
                })
                .AsNoTracking().ToListAsync();

            return Results.Ok(new
            {
                warrantyTypes = rowTypes,
                errorCodesPN = errors.Where(e => string.Equals(e.ErrorTypeCode, "PN", StringComparison.OrdinalIgnoreCase)).ToList(),
                errorCodesCD = errors.Where(e => string.Equals(e.ErrorTypeCode, "CD", StringComparison.OrdinalIgnoreCase)).ToList(),
                extraWorks,
                extraParts,
                bulletins,
                services,
                parts,
                blockedDealers = BlockedWarrantyDealers.OrderBy(x => x).ToArray()
            });
        }).RequireAuthorization();

        // Tra cứu phụ tùng lỗi (port 1:1 txtPartCodeError_Leave -> Ser_Mst_Part_Get_ForROW, FrmWarrantyReport.cs:2780-2852)
        app.MapGet("/api/mod/reports/warranty/part-error-lookup", async (AppDbContext db, ITenantContext t, string? partCode) =>
        {
            var code = Clean(partCode);
            if (code is null)
                return Results.BadRequest(new { error = "PartCodeEmpty", message = "Phải nhập mã phụ tùng lỗi." });

            var part = await db.ServiceParts.FirstOrDefaultAsync(p =>
                p.OrgId == t.OrgId && p.FlagActive == "1" && p.PartCode == code);
            if (part is null)
                return Results.BadRequest(new { error = "PartNotFound", message = "Không tìm thấy phụ tùng!" });
            if (!string.Equals(part.FlagInTST, "1", StringComparison.OrdinalIgnoreCase))
                return Results.BadRequest(new { error = "PartNotInTST", message = "Phụ tùng không phải phụ tùng TST!" });

            return Results.Ok(new
            {
                partIDError = part.PartID ?? part.PartCode,
                partCodeError = part.PartCode,
                partNameError = part.PartName,
                part.Unit,
                part.Price,
                vat = part.VAT ?? 0m,
                part.FlagInTST
            });
        }).RequireAuthorization();

        // Tìm kiếm & đọc chi tiết BCBH (port 1:1 Ser_ROWarrantyReport_Get — BizCarSv.WarrantyReport.cs:10438)
        app.MapGet("/api/mod/reports/warranty", async (
            AppDbContext db, ITenantContext t,
            long? rowId,
            string? roId,
            string? dealerCode,
            string? status,
            string? frameNo,
            string? plateNo,
            string? rowTypeCode,
            string? rowtid,
            DateTime? createdDateFrom,
            DateTime? createdDateTo,
            bool isGetDetail = true) =>
        {
            await ReportModuleSeeder.EnsureReadyAsync(db, t.OrgId);

            var q = db.ServiceWarrantyClaims.Where(x => x.OrgId == t.OrgId);
            if (rowId is not null) q = q.Where(x => x.Id == rowId.Value);                       // exact =
            if (!string.IsNullOrWhiteSpace(roId)) q = q.Where(x => x.ROID == roId.Trim() || x.RONo == roId.Trim());
            if (!string.IsNullOrWhiteSpace(dealerCode)) q = q.Where(x => x.DealerCode == dealerCode.Trim()); // exact =
            if (!string.IsNullOrWhiteSpace(status))
            {
                var stNorm = NormalizeWarrantyStatus(status);
                q = q.Where(x => x.WarrantyStatus == stNorm || x.WarrantyStatus == status.Trim());
            }
            if (!string.IsNullOrWhiteSpace(rowTypeCode)) q = q.Where(x => x.ROWTypeCode == rowTypeCode.Trim());
            if (!string.IsNullOrWhiteSpace(rowtid)) q = q.Where(x => x.ROWTID == rowtid.Trim());
            if (createdDateFrom is not null) q = q.Where(x => x.CreatedAt >= createdDateFrom.Value.Date);
            if (createdDateTo is not null) q = q.Where(x => x.CreatedAt < createdDateTo.Value.Date.AddDays(1));

            var claims = await q.OrderByDescending(x => x.CreatedAt).Take(200).AsNoTracking().ToListAsync();
            var payload = await BuildWarrantyReportRowsAsync(db, t.OrgId, claims, frameNo, plateNo, isGetDetail);

            return Results.Ok(new
            {
                count = payload.Count,
                items = payload,
                sourceTrace = "FrmWarrantyReport.cs -> Ser_ROWarrantyReport_Get (BizCarSv.WarrantyReport.cs:10438)"
            });
        }).RequireAuthorization();

        // Tạo / Lưu BCBH (port 1:1 btnSaveWR_Click -> Ser_ROWarrantyReport_Create_V2 & Ser_ROWarrantyReport_Update_V2)
        app.MapPost("/api/mod/reports/warranty/save", async (
            WarrantyReportSaveDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            await ReportModuleSeeder.EnsureReadyAsync(db, t.OrgId);
            var who = user.Identity?.Name ?? "system";
            var now = DateTime.Now;

            var typeCode = Clean(dto.ROWTypeCode);
            var typeDtlCode = Clean(dto.ROWTypeDtlCode);
            var errPN = Clean(dto.ErrorCodePN);
            var errCD = Clean(dto.ErrorCodeCD);
            var partCodeErr = Clean(dto.PartCodeError);
            var partIdErr = Clean(dto.PartIDError);

            // Guard 1: Các trường bắt buộc theo FrmWarrantyReport.btnSaveWR_Click (dòng 1603-1695)
            if (typeCode is null)
                return Results.BadRequest(new { error = "Ser_WarrantyReport_InvalidROWTypeCode", message = "Bạn hãy chọn Loại báo cáo bảo hành." });
            if (typeDtlCode is null)
                return Results.BadRequest(new { error = "Ser_WarrantyReport_InvalidROWTypeDtlCode", message = "Chi tiết loại BH trống!" });
            if (errPN is null)
                return Results.BadRequest(new { error = "Ser_WarrantyReport_InvalidErrorCodePN", message = "Bạn hãy chọn mã phàn nàn bởi khách hàng." });
            if (errCD is null)
                return Results.BadRequest(new { error = "Ser_WarrantyReport_InvalidErrorCodeCD", message = "Bạn hãy chọn mã chẩn đoán." });

            // Tìm ROWTID trong Ser_MST_ROWarrantyType
            var wType = await db.ROWarrantyTypes.FirstOrDefaultAsync(x =>
                x.OrgId == t.OrgId && x.FlagActive == "1"
                && x.ROWTypeCode == typeCode && x.ROWTypeDtlCode == typeDtlCode);
            if (wType is null)
                return Results.BadRequest(new { error = "Ser_WarrantyReport_InvalidROWTID", message = "Không tìm thấy loại BCBH hoặc loại chi tiết BH!" });

            // Guard 2: Phụ tùng lỗi — chỉ loại chi tiết A/B/C mới được bỏ trống (dòng 1370-1379, 1786-1795)
            if (partIdErr is null && partCodeErr is null)
            {
                if (typeDtlCode is not ("A" or "B" or "C"))
                    return Results.BadRequest(new { error = "Ser_WarrantyReport_InvalidPartIDError", message = "Chưa có Phụ tùng lỗi!" });
            }
            else
            {
                var lookupCode = partCodeErr ?? partIdErr!;
                var spErr = await db.ServiceParts.FirstOrDefaultAsync(p =>
                    p.OrgId == t.OrgId && (p.PartCode == lookupCode || p.PartID == lookupCode));
                if (spErr is null)
                    return Results.BadRequest(new { error = "Ser_WarrantyReport_PartNotFound", message = "Không tìm thấy phụ tùng!" });
                if (!string.Equals(spErr.FlagInTST, "1", StringComparison.OrdinalIgnoreCase))
                    return Results.BadRequest(new { error = "Ser_WarrantyReport_PartNotInTST", message = "Phụ tùng không phải phụ tùng TST!" });
                partIdErr = spErr.PartID ?? spErr.PartCode;
                partCodeErr = spErr.PartCode;
            }

            // Guard 3: Công việc (dòng 1384-1406) — không được trống, phải có ĐÚNG 1 CV chính (CVC)
            var svcInput = dto.ServiceItems ?? new List<WarrantyReportServiceLineDto>();
            if (svcInput.Count == 0)
                return Results.BadRequest(new { error = "Ser_WarrantyReport_EmptyServiceItems", message = "Phần công lao động không được trống!" });
            var cvcCount = svcInput.Count(s => string.Equals(s.ROWSerType, "CVC", StringComparison.OrdinalIgnoreCase));
            if (cvcCount < 1)
                return Results.BadRequest(new { error = "Ser_WarrantyReport_Create_InvalidROWSerType", message = "Phải có 1 CV chính!" });
            if (cvcCount > 1)
                return Results.BadRequest(new { error = "Ser_WarrantyReport_Create_DuplicateCVC", message = "Chỉ có duy nhất 1 CV chính!" });

            // Guard 4: Kiểm tra hạn mức công việc phát sinh ngoài (dòng 2050-2056)
            var extraWorkMap = (await db.ExtraWorkMsts.Where(x => x.OrgId == t.OrgId && x.FlagActive == "1").AsNoTracking().ToListAsync())
                .GroupBy(x => x.ExtraWorkCode, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
            foreach (var s in svcInput)
            {
                if (string.Equals(s.FlagAdd, "1", StringComparison.OrdinalIgnoreCase)
                    && !string.IsNullOrWhiteSpace(s.SerCode)
                    && extraWorkMap.TryGetValue(s.SerCode.Trim(), out var ew))
                {
                    var dTT = (s.Price ?? 0m) * (1m + (s.VAT ?? 0m) / 100m);
                    var dTTMax = ew.MaxPrice * (1m + ew.Vat / 100m);
                    if (dTT > dTTMax)
                        return Results.BadRequest(new
                        {
                            error = "Ser_WarrantyReport_ExtraWorkExceedMaxPrice",
                            message = $"Thành tiền công việc phát sinh {s.SerCode} vượt quá đơn giá tối đa ({dTTMax:N0})!"
                        });
                }
            }

            // Guard 5: Phụ tùng (dòng 1419-1423) — tối đa 1 PT chính (PTC) & hạn mức VT phụ (dòng 2176-2182)
            var partInput = dto.PartItems ?? new List<WarrantyReportPartLineDto>();
            var ptcCount = partInput.Count(p => string.Equals(p.ROWPartType, "PTC", StringComparison.OrdinalIgnoreCase));
            if (ptcCount > 1)
                return Results.BadRequest(new { error = "Ser_WarrantyReport_Create_DuplicatePTC", message = "Chỉ có duy nhất 1 PT chính!" });

            var extraPartMap = (await db.ExtraPartMsts.Where(x => x.OrgId == t.OrgId && x.FlagActive == "1").AsNoTracking().ToListAsync())
                .GroupBy(x => x.PartCode, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
            foreach (var p in partInput)
            {
                var qty = p.Need ?? p.Quantity ?? 1m;
                if (string.Equals(p.FlagAdd, "1", StringComparison.OrdinalIgnoreCase)
                    && !string.IsNullOrWhiteSpace(p.PartCode)
                    && extraPartMap.TryGetValue(p.PartCode.Trim(), out var ep))
                {
                    var dTT = qty * (p.Price ?? 0m) * (1m + (p.VAT ?? 0m) / 100m);
                    var limit = ep.Price * ep.MaxQuantity;
                    if (limit > 0m && dTT > limit)
                        return Results.BadRequest(new
                        {
                            error = "Ser_WarrantyReport_ExtraPartExceedLimit",
                            message = $"Thành tiền phụ tùng {p.PartCode} vượt quá hạn mức tối đa ({limit:N0})!"
                        });
                }
            }

            // Tính tổng tiền công + phụ tùng sau thuế (công thức thống nhất có guard VAT=0)
            static decimal CalcServiceAmt(WarrantyReportServiceLineDto s)
            {
                var f = s.Factor ?? 1m;
                var pr = s.Price ?? 0m;
                var v = s.VAT ?? 0m;
                return v == 0m ? f * pr : f * pr * (1m + v / 100m);
            }
            static decimal CalcPartAmt(WarrantyReportPartLineDto p)
            {
                var f = p.Factor ?? 1m;
                var pr = p.Price ?? 0m;
                var q = p.Need ?? p.Quantity ?? 1m;
                var v = p.VAT ?? 0m;
                return v == 0m ? f * pr * q : f * pr * q * (1m + v / 100m);
            }

            var sumSvc = svcInput.Sum(CalcServiceAmt);
            var sumPart = partInput.Sum(CalcPartAmt);
            var totalAmt = sumSvc + sumPart;

            var cusReq = Clean(dto.CusRequest);
            if (cusReq == CusRequestPlaceholder) cusReq = null;
            var carSt = Clean(dto.CarStatus);
            if (carSt == CarStatusPlaceholder) carSt = null;

            ServiceWarrantyClaim claim;
            var isCreate = dto.ROWID is null || dto.ROWID <= 0;
            if (isCreate)
            {
                var roNo = Clean(dto.RONo) ?? $"RO{now:yyMMddHHmmss}";
                claim = new ServiceWarrantyClaim
                {
                    OrgId = t.OrgId,
                    ROWNo = Clean(dto.ROWNo) ?? roNo,
                    ROID = Clean(dto.ROID) ?? roNo,
                    RONo = roNo,
                    DealerCode = Clean(dto.DealerCode) ?? "DL001",
                    CusID = Clean(dto.CusID),
                    CusName = Clean(dto.CusName),
                    CusAddress = Clean(dto.CusAddress),
                    CusTel = Clean(dto.CusTel),
                    CarID = Clean(dto.CarID) ?? Clean(dto.FrameNo),
                    Vin = Clean(dto.FrameNo)?.ToUpperInvariant(),
                    PlateNo = Clean(dto.PlateNo)?.ToUpperInvariant(),
                    ModelID = Clean(dto.ModelID),
                    BatteryNo = Clean(dto.BatteryNo),
                    SerialNo = Clean(dto.SerialNo),
                    WarrantyRegistrationDate = dto.WarrantyRegistrationDate,
                    WarrantyExpiresDate = dto.WarrantyExpiresDate,
                    WarrantyKM = dto.WarrantyKM,
                    CheckInDate = dto.CheckInDate ?? now,
                    StartDate = dto.StartDate,
                    FinishedDate = dto.FinishedDate,
                    Km = Clean(dto.Km),
                    CusRequest = cusReq,
                    CarStatus = carSt,
                    NaturalCode = Clean(dto.NaturalCode) ?? errPN,
                    CauseCode = Clean(dto.CauseCode) ?? errCD,
                    ROWTID = wType.ROWTID ?? wType.Id.ToString(),
                    ROWTypeCode = typeCode,
                    ROWTypeDtlCode = typeDtlCode,
                    WarrantyType = $"{typeCode}-{typeDtlCode}",
                    ErrorCodePN = errPN,
                    ErrorCodeCD = errCD,
                    PartIDError = partIdErr,
                    PartCode = partCodeErr,
                    FlagReadySend = Clean(dto.FlagReadySend) ?? "0",
                    Assistant = Clean(dto.Assistant),
                    Note = Clean(dto.Note),
                    Amount = totalAmt,
                    WarrantyStatus = "PEND",
                    HMCApiStatus = "P",
                    Creator = who,
                    CreatedBy = who,
                    CreatedAt = now,
                    UpdatedAt = now,
                    LogLUDateTime = now,
                    LogLUBy = who
                };
                db.ServiceWarrantyClaims.Add(claim);
                await db.SaveChangesAsync();
            }
            else
            {
                var found = await db.ServiceWarrantyClaims.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == dto.ROWID!.Value);
                if (found is null)
                    return Results.NotFound(new { error = "Ser_WarrantyReport_NotFound", id = dto.ROWID });
                var stNorm = NormalizeWarrantyStatus(found.WarrantyStatus);
                if (stNorm is not ("PEND" or "REVERT"))
                    return Results.BadRequest(new
                    {
                        error = "Ser_WarrantyReport_Update_InvalidStatus",
                        message = "Chỉ được lưu sửa BCBH ở trạng thái Chưa gửi (PEND) hoặc Hoàn trả (REVERT).",
                        currentStatus = stNorm
                    });

                claim = found;
                if (Clean(dto.DealerCode) is { } dl) claim.DealerCode = dl;
                if (Clean(dto.RONo) is { } rn) claim.RONo = rn;
                if (Clean(dto.ROID) is { } rid) claim.ROID = rid;
                if (Clean(dto.CusName) is { } cn) claim.CusName = cn;
                if (Clean(dto.CusAddress) is { } ca) claim.CusAddress = ca;
                if (Clean(dto.CusTel) is { } ct) claim.CusTel = ct;
                if (Clean(dto.FrameNo) is { } fn) claim.Vin = fn.ToUpperInvariant();
                if (Clean(dto.PlateNo) is { } pn) claim.PlateNo = pn.ToUpperInvariant();
                if (Clean(dto.BatteryNo) is { } bn) claim.BatteryNo = bn;
                if (Clean(dto.SerialNo) is { } sn) claim.SerialNo = sn;
                if (dto.WarrantyRegistrationDate.HasValue) claim.WarrantyRegistrationDate = dto.WarrantyRegistrationDate;
                if (dto.WarrantyExpiresDate.HasValue) claim.WarrantyExpiresDate = dto.WarrantyExpiresDate;
                if (dto.StartDate.HasValue) claim.StartDate = dto.StartDate;
                if (dto.FinishedDate.HasValue) claim.FinishedDate = dto.FinishedDate;
                if (Clean(dto.Km) is { } km) claim.Km = km;
                claim.CusRequest = cusReq;
                claim.CarStatus = carSt;
                claim.NaturalCode = Clean(dto.NaturalCode) ?? errPN;
                claim.CauseCode = Clean(dto.CauseCode) ?? errCD;
                claim.ROWTID = wType.ROWTID ?? wType.Id.ToString();
                claim.ROWTypeCode = typeCode;
                claim.ROWTypeDtlCode = typeDtlCode;
                claim.WarrantyType = $"{typeCode}-{typeDtlCode}";
                claim.ErrorCodePN = errPN;
                claim.ErrorCodeCD = errCD;
                claim.PartIDError = partIdErr;
                claim.PartCode = partCodeErr;
                if (Clean(dto.FlagReadySend) is { } frs) claim.FlagReadySend = frs;
                if (Clean(dto.Note) is { } nt) claim.Note = nt;
                claim.Amount = totalAmt;
                claim.UpdatedAt = now;
                claim.LogLUDateTime = now;
                claim.LogLUBy = who;

                // Xóa dòng cũ và lưu lại danh sách dòng mới của BCBH
                var oldSvcs = await db.WarrantyClaimServiceItems.Where(x => x.OrgId == t.OrgId && x.ClaimId == claim.Id).ToListAsync();
                var oldParts = await db.WarrantyClaimPartItems.Where(x => x.OrgId == t.OrgId && x.ClaimId == claim.Id).ToListAsync();
                db.WarrantyClaimServiceItems.RemoveRange(oldSvcs);
                db.WarrantyClaimPartItems.RemoveRange(oldParts);
            }

            foreach (var s in svcInput)
            {
                db.WarrantyClaimServiceItems.Add(new WarrantyClaimServiceItem
                {
                    OrgId = t.OrgId,
                    ClaimId = claim.Id,
                    SerID = Clean(s.SerID) ?? Clean(s.SerCode) ?? "",
                    SerCode = Clean(s.SerCode),
                    SerName = Clean(s.SerName),
                    StdManHour = s.StdManHour,
                    ActManHour = s.ActManHour ?? 0m,
                    Factor = s.Factor ?? 1m,
                    Price = s.Price ?? 0m,
                    VAT = s.VAT ?? 0m,
                    ROWSerType = (Clean(s.ROWSerType) ?? "CVPSN").ToUpperInvariant(),
                    BulletinID = s.BulletinID is > 0 ? s.BulletinID : null,
                    ExpenseType = Clean(s.ExpenseType) ?? "ROWARRANTY",
                    WarrantyStatus = "PEND",
                    Note = Clean(s.Note),
                    CreatedDate = now,
                    CreatedBy = who,
                    LogLUDateTime = now,
                    LogLUBy = who
                });
            }

            foreach (var p in partInput)
            {
                var qty = p.Need ?? p.Quantity ?? 1m;
                db.WarrantyClaimPartItems.Add(new WarrantyClaimPartItem
                {
                    OrgId = t.OrgId,
                    ClaimId = claim.Id,
                    PartID = Clean(p.PartID) ?? Clean(p.PartCode),
                    PartCode = Clean(p.PartCode) ?? "",
                    PartName = Clean(p.VieName),
                    RowPartType = (Clean(p.ROWPartType) ?? "PTTT").ToUpperInvariant(),
                    PartOrderType = (Clean(p.PartOrderType) ?? "TST").ToUpperInvariant(),
                    PartOrderNo = Clean(p.PartOrderNo),
                    Quantity = qty,
                    Factor = p.Factor ?? 1m,
                    Price = p.Price ?? 0m,
                    Vat = p.VAT ?? 0m,
                    FlagMainPart = p.FlagMainPart == "1" || string.Equals(p.ROWPartType, "PTC", StringComparison.OrdinalIgnoreCase) ? "1" : "0",
                    ExpenseType = Clean(p.ExpenseType) ?? "ROWARRANTY",
                    WarrantyStatus = "PEND",
                    Note = Clean(p.Note),
                    CreatedDate = now,
                    CreatedBy = who,
                    LogLUDateTime = now,
                    LogLUBy = who
                });
            }

            db.WarrantyClaimTransactions.Add(new WarrantyClaimTransaction
            {
                OrgId = t.OrgId,
                ClaimId = claim.Id,
                Creator = who,
                CurrentStatus = claim.WarrantyStatus,
                Note = Clean(dto.Note) ?? (isCreate ? "Tạo mới báo cáo bảo hành" : "Cập nhật báo cáo bảo hành"),
                CreatedDate = now,
                CreatedBy = who,
                LogLUDateTime = now,
                LogLUBy = who
            });

            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                id = claim.Id,
                rowID = claim.Id,
                rowNo = claim.ROWNo,
                warrantyStatus = claim.WarrantyStatus,
                warrantyStatusText = WarrantyStatusText(claim.WarrantyStatus),
                amountAfterVATService = sumSvc,
                amountAfterVATPart = sumPart,
                totalAmountAfterVAT = totalAmt,
                message = isCreate ? "Tạo BCBH thành công!" : "Lưu BCBH thành công!"
            });
        }).RequireAuthorization();

        // Gửi BCBH lên HTC (port 1:1 btnSave_Click / btnSaveNewCar_Click -> Ser_ROWarrantyReport_ItemStatus_Update_V2)
        app.MapPost("/api/mod/reports/warranty/{id:long}/send", async (
            long id, WarrantyReportSendDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            var claim = await db.ServiceWarrantyClaims.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == id);
            if (claim is null)
                return Results.NotFound(new { error = "Ser_WarrantyReport_NotFound", id });

            var stNorm = NormalizeWarrantyStatus(claim.WarrantyStatus);
            if (stNorm is not ("PEND" or "REVERT"))
                return Results.BadRequest(new
                {
                    error = "Ser_ROWarrantyReport_Send_InvalidStatus",
                    message = "Chỉ được gửi BCBH khi trạng thái là Chưa gửi (PEND) hoặc HTC Hoàn trả (REVERT).",
                    currentStatus = stNorm
                });

            var effectiveDealer = Clean(dto.DealerCode) ?? claim.DealerCode ?? "";
            if (BlockedWarrantyDealers.Contains(effectiveDealer))
                return Results.BadRequest(new
                {
                    error = "Ser_ROWarrantyReport_DealerBlocked",
                    message = $"Đại lý {effectiveDealer} đang bị ngắt quyền gửi báo cáo bảo hành."
                });

            var typeCode = Clean(dto.ROWTypeCode) ?? claim.ROWTypeCode;
            var typeDtl = Clean(dto.ROWTypeDtlCode) ?? claim.ROWTypeDtlCode;
            var userPhone = Clean(dto.UserPhone);
            var startDate = dto.StartDate ?? claim.StartDate;
            var finishedDate = dto.FinishedDate ?? claim.FinishedDate;
            var regDate = dto.WarrantyRegistrationDate ?? claim.WarrantyRegistrationDate;
            var cusReq = Clean(dto.CusRequest) ?? claim.CusRequest;
            var carSt = Clean(dto.CarStatus) ?? claim.CarStatus;
            var errPN = Clean(dto.ErrorCodePN) ?? claim.ErrorCodePN;
            var errCD = Clean(dto.ErrorCodeCD) ?? claim.ErrorCodeCD;
            var partErr = Clean(dto.PartIDError) ?? Clean(dto.PartCodeError) ?? claim.PartIDError;

            // Đủ 9 guard bắt buộc từ FrmWarrantyReport.btnSave_Click (dòng 1233-1337)
            if (string.IsNullOrWhiteSpace(typeDtl))
                return Results.BadRequest(new { error = "Ser_ROWarrantyReport_MissingTypeDtl", message = "Chi tiết loại BH trống!" });
            if (string.IsNullOrWhiteSpace(userPhone))
                return Results.BadRequest(new { error = "Ser_ROWarrantyReport_MissingUserMobile", message = "Điện thoại người tạo BCBH là thông tin bắt buộc nhập." });
            if (!dto.IsNewCar && string.Equals(typeCode, "SB", StringComparison.OrdinalIgnoreCase) && regDate is null)
                return Results.BadRequest(new { error = "Ser_ROWarrantyReport_MissingWarrantyRegDate", message = "Ngày đăng ký bảo hành là thông tin bắt buộc nhập." });
            if (startDate is null)
                return Results.BadRequest(new { error = "Ser_ROWarrantyReport_MissingStartDate", message = "Ngày xảy ra là thông tin bắt buộc nhập." });
            if (finishedDate is null)
                return Results.BadRequest(new { error = "Ser_ROWarrantyReport_MissingFinishedDate", message = "Ngày sửa xong là thông tin bắt buộc nhập." });
            if (finishedDate.Value.Date < startDate.Value.Date)
                return Results.BadRequest(new { error = "Ser_ROWarrantyReport_InvalidFinishedDate", message = "Ngày sửa xong phải lớn hơn hoặc bằng ngày xảy ra." });
            if (string.IsNullOrWhiteSpace(cusReq) || cusReq == CusRequestPlaceholder)
                return Results.BadRequest(new { error = "Ser_ROWarrantyReport_MissingCusRequest", message = "Triệu chứng lỗi là thông tin bắt buộc nhập." });
            if (string.IsNullOrWhiteSpace(carSt) || carSt == CarStatusPlaceholder)
                return Results.BadRequest(new { error = "Ser_ROWarrantyReport_MissingCarStatus", message = "Kết quả chẩn đoán là thông tin bắt buộc nhập." });
            if (string.IsNullOrWhiteSpace(errPN))
                return Results.BadRequest(new { error = "Ser_ROWarrantyReport_ItemStatus_Update_V2_InvalidErrorCodePN", message = "Bạn hãy chọn mã phàn nàn bởi khách hàng." });
            if (string.IsNullOrWhiteSpace(errCD))
                return Results.BadRequest(new { error = "Ser_ROWarrantyReport_ItemStatus_Update_V2_InvalidErrorCodeCD", message = "Bạn hãy chọn mã chẩn đoán." });
            if (!dto.IsNewCar && string.IsNullOrWhiteSpace(partErr) && typeDtl is not ("A" or "B" or "C"))
                return Results.BadRequest(new { error = "Ser_ROWarrantyReport_MissingPartError", message = "Chưa có Phụ tùng lỗi!" });

            // Gán giá trị hiệu lực trước khi chạy Approve_Check (port 1:1 Ser_ROWarrantyReport_Approve_Check)
            claim.ROWTypeCode = typeCode;
            claim.ROWTypeDtlCode = typeDtl;
            claim.WarrantyRegistrationDate = regDate;
            claim.StartDate = startDate;
            claim.FinishedDate = finishedDate;
            claim.CusRequest = cusReq;
            claim.CarStatus = carSt;
            claim.ErrorCodePN = errPN;
            claim.ErrorCodeCD = errCD;
            if (!string.IsNullOrWhiteSpace(partErr)) claim.PartIDError = partErr;

            var checkViolations = await EvaluateWarrantyApproveCheckAsync(db, t.OrgId, claim);
            if (checkViolations.Count > 0)
                return Results.BadRequest(new
                {
                    error = "Ser_ROWarrantyReport_Approve_Check_Failed",
                    message = "BCBH chưa đạt kiểm tra điều kiện gửi HTC (Approve_Check).",
                    violations = checkViolations
                });

            var who = user.Identity?.Name ?? "system";
            var now = DateTime.Now;
            claim.WarrantyStatus = "SENT";
            claim.UpdatedAt = now;
            claim.LogLUDateTime = now;
            claim.LogLUBy = who;

            var svcs = await db.WarrantyClaimServiceItems.Where(x => x.OrgId == t.OrgId && x.ClaimId == id).ToListAsync();
            var parts = await db.WarrantyClaimPartItems.Where(x => x.OrgId == t.OrgId && x.ClaimId == id).ToListAsync();
            foreach (var sv in svcs) { sv.WarrantyStatus = "SENT"; sv.LogLUDateTime = now; sv.LogLUBy = who; }
            foreach (var pt in parts) { pt.WarrantyStatus = "SENT"; pt.LogLUDateTime = now; pt.LogLUBy = who; }

            db.WarrantyClaimTransactions.Add(new WarrantyClaimTransaction
            {
                OrgId = t.OrgId,
                ClaimId = claim.Id,
                Creator = who,
                CurrentStatus = "SENT",
                Note = Clean(dto.Note) ?? (dto.IsNewCar ? "Gửi BCBH xe mới cho HTC" : "Đã gửi thông tin bảo hành cho HTC"),
                CreatedDate = now,
                CreatedBy = who,
                LogLUDateTime = now,
                LogLUBy = who
            });

            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                id = claim.Id,
                rowNo = claim.ROWNo,
                warrantyStatus = claim.WarrantyStatus,
                warrantyStatusText = WarrantyStatusText(claim.WarrantyStatus),
                message = "Đã gửi thông tin bảo hành cho HTC"
            });
        }).RequireAuthorization();

        // Kiểm tra BCBH (port 1:1 btnCheckBCBH_Click -> Ser_ROWarrantyReport_Approve_Check)
        app.MapPost("/api/mod/reports/warranty/{id:long}/check", async (long id, AppDbContext db, ITenantContext t) =>
        {
            var c = await db.ServiceWarrantyClaims.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == id);
            if (c is null) return Results.NotFound(new { error = "Ser_WarrantyReport_NotFound", id });

            var violations = await EvaluateWarrantyApproveCheckAsync(db, t.OrgId, c);
            if (violations.Count > 0)
                return Results.BadRequest(new { valid = false, id, rowNo = c.ROWNo, violations });

            return Results.Ok(new { valid = true, id, rowNo = c.ROWNo, message = "Đã kiểm tra xong. BCBH hợp lệ!", violations });
        }).RequireAuthorization();

        // Xóa BCBH (port 1:1 btnDelete_Click -> Ser_ROWarrantyReport_Delete_New20191121)
        app.MapDelete("/api/mod/reports/warranty/{id:long}", async (long id, AppDbContext db, ITenantContext t) =>
        {
            var c = await db.ServiceWarrantyClaims.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == id);
            if (c is null) return Results.NotFound(new { error = "Ser_WarrantyReport_NotFound", id });

            var stNorm = NormalizeWarrantyStatus(c.WarrantyStatus);
            if (stNorm is "SENT" or "CONF")
                return Results.BadRequest(new
                {
                    error = "Ser_WarrantyReport_NotDelete_Sent",
                    message = $"Không được xóa BCBH đang ở trạng thái {WarrantyStatusText(stNorm)} ({stNorm}).",
                    currentStatus = stNorm
                });
            if (stNorm == "ACCE")
                return Results.BadRequest(new
                {
                    error = "Ser_WarrantyReport_NotDelete_Accept",
                    message = "Không được xóa BCBH đã chấp thuận bảo hành (ACCE).",
                    currentStatus = stNorm
                });
            if (stNorm == "REJ")
                return Results.BadRequest(new
                {
                    error = "Ser_ROWarrantyReport_Delete_InvalidStatus",
                    message = "Không được xóa BCBH đã bị từ chối (REJ).",
                    currentStatus = stNorm
                });

            var svcs = await db.WarrantyClaimServiceItems.Where(x => x.OrgId == t.OrgId && x.ClaimId == id).ToListAsync();
            var parts = await db.WarrantyClaimPartItems.Where(x => x.OrgId == t.OrgId && x.ClaimId == id).ToListAsync();
            var trs = await db.WarrantyClaimTransactions.Where(x => x.OrgId == t.OrgId && x.ClaimId == id).ToListAsync();
            db.WarrantyClaimServiceItems.RemoveRange(svcs);
            db.WarrantyClaimPartItems.RemoveRange(parts);
            db.WarrantyClaimTransactions.RemoveRange(trs);
            db.ServiceWarrantyClaims.Remove(c);
            await db.SaveChangesAsync();

            return Results.Ok(new { deleted = true, id, rowNo = c.ROWNo });
        }).RequireAuthorization();

        // =========================================================================
        // CỤM 3: HTC DUYỆT BÁO CÁO BẢO HÀNH — FrmWarrantyReportHTCApproved.cs (64 cột)
        // Nguồn LIVE: TERP.BizCarSv/BizCarSv.WarrantyReport.cs
        //   - Ser_ROWarrantyReport_HTCConfirm (:7230)
        //   - Ser_ROWarrantyReport_HTCApproved_New20230112 (:7458)
        //   - Ser_ROWarrantyReport_HTCReject (:9670)
        //   - Ser_ROWarrantyReportUpdateStatus (Rollback về SENT)
        // =========================================================================

        app.MapGet("/api/mod/reports/warranty-htc-approved", async (
            AppDbContext db, ITenantContext t,
            string? dealerCode,
            string? status,
            string? rowNo,
            string? roNo,
            string? frameNo,
            string? plateNo,
            string? rowTypeCode,
            DateTime? createdDateFrom,
            DateTime? createdDateTo) =>
        {
            await ReportModuleSeeder.EnsureReadyAsync(db, t.OrgId);

            var q = db.ServiceWarrantyClaims.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(dealerCode)) q = q.Where(x => x.DealerCode == dealerCode.Trim());
            if (!string.IsNullOrWhiteSpace(status))
            {
                var stNorm = NormalizeWarrantyStatus(status);
                q = q.Where(x => x.WarrantyStatus == stNorm || x.WarrantyStatus == status.Trim());
            }
            if (!string.IsNullOrWhiteSpace(rowNo)) q = q.Where(x => x.ROWNo.Contains(rowNo.Trim()));
            if (!string.IsNullOrWhiteSpace(roNo)) q = q.Where(x => x.RONo != null && x.RONo.Contains(roNo.Trim()));
            if (!string.IsNullOrWhiteSpace(rowTypeCode)) q = q.Where(x => x.ROWTypeCode == rowTypeCode.Trim());
            if (createdDateFrom is not null) q = q.Where(x => x.CreatedAt >= createdDateFrom.Value.Date);
            if (createdDateTo is not null) q = q.Where(x => x.CreatedAt < createdDateTo.Value.Date.AddDays(1));

            var claims = await q.OrderByDescending(x => x.CreatedAt).Take(200).AsNoTracking().ToListAsync();
            var rows = await BuildWarrantyReportRowsAsync(db, t.OrgId, claims, frameNo, plateNo, includeDetail: true);

            return Results.Ok(new
            {
                count = rows.Count,
                items = rows,
                sourceTrace = "FrmWarrantyReportHTCApproved.cs -> Ser_ROWarrantyReport_HTCConfirm/_HTCApproved_New20230112/_HTCReject/UpdateStatus"
            });
        }).RequireAuthorization();

        app.MapGet("/api/mod/reports/warranty-htc-approved/{id:long}", async (long id, AppDbContext db, ITenantContext t) =>
        {
            var claim = await db.ServiceWarrantyClaims.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == id);
            if (claim is null) return Results.NotFound(new { error = "Ser_WarrantyReport_NotFound", id });

            var rows = await BuildWarrantyReportRowsAsync(db, t.OrgId, new List<ServiceWarrantyClaim> { claim }, null, null, includeDetail: true);
            return Results.Ok(rows[0]);
        }).RequireAuthorization();

        // Chuyển sang Chờ duyệt (btConfirm_Click -> Ser_ROWarrantyReport_HTCConfirm, dòng 1129-1153)
        app.MapPost("/api/mod/reports/warranty-htc-approved/{id:long}/confirm", async (
            long id, WarrantyHtcDecisionDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            var c = await db.ServiceWarrantyClaims.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == id);
            if (c is null) return Results.NotFound(new { error = "Ser_WarrantyReport_NotFound", id });

            var stNorm = NormalizeWarrantyStatus(c.WarrantyStatus);
            if (stNorm != "SENT")
                return Results.BadRequest(new
                {
                    error = "Ser_ROWarrantyReport_HTCConfirm_InvalidWarrantyStatus",
                    message = "Chỉ được xác nhận chờ duyệt cho BCBH đang ở trạng thái Chờ xem xét (SENT).",
                    currentStatus = stNorm
                });

            var who = user.Identity?.Name ?? "system";
            var now = DateTime.Now;
            c.WarrantyStatus = "CONF";
            if (Clean(dto.Note) is { } nt) c.HtcNote = nt;
            c.UpdatedAt = now; c.LogLUDateTime = now; c.LogLUBy = who;

            // Lan trạng thái CONF xuống 2 bảng con công việc & phụ tùng (đồng bộ Ser_ROWarrantyReport_HTCConfirm)
            var svcs = await db.WarrantyClaimServiceItems.Where(x => x.OrgId == t.OrgId && x.ClaimId == id).ToListAsync();
            var parts = await db.WarrantyClaimPartItems.Where(x => x.OrgId == t.OrgId && x.ClaimId == id).ToListAsync();
            foreach (var sv in svcs) { sv.WarrantyStatus = "CONF"; sv.LogLUDateTime = now; sv.LogLUBy = who; }
            foreach (var pt in parts) { pt.WarrantyStatus = "CONF"; pt.LogLUDateTime = now; pt.LogLUBy = who; pt.UpdatedAt = now; }

            db.WarrantyClaimTransactions.Add(new WarrantyClaimTransaction
            {
                OrgId = t.OrgId, ClaimId = c.Id, Creator = who, CurrentStatus = "CONF",
                Note = Clean(dto.Note) ?? "BCBH đã chuyển sang chờ duyệt",
                CreatedDate = now, CreatedBy = who, LogLUDateTime = now, LogLUBy = who
            });
            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                id = c.Id, rowNo = c.ROWNo, warrantyStatus = c.WarrantyStatus,
                warrantyStatusText = WarrantyStatusText(c.WarrantyStatus),
                message = "BCBH đã chuyển sang chờ duyệt"
            });
        }).RequireAuthorization();

        // Chấp thuận bảo hành (btnApproved_Click -> Ser_ROWarrantyReport_HTCApproved_New20230112, dòng 886-1031)
        app.MapPost("/api/mod/reports/warranty-htc-approved/{id:long}/approve", async (
            long id, WarrantyHtcDecisionDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            var c = await db.ServiceWarrantyClaims.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == id);
            if (c is null) return Results.NotFound(new { error = "Ser_WarrantyReport_NotFound", id });

            var stNorm = NormalizeWarrantyStatus(c.WarrantyStatus);
            if (stNorm is not ("SENT" or "CONF"))
                return Results.BadRequest(new
                {
                    error = "Ser_ROWarrantyReport_HTCApproved_InvalidWarrantyStatus",
                    message = "Chỉ được chấp thuận BCBH ở trạng thái Chờ xem xét (SENT) hoặc Chờ duyệt (CONF).",
                    currentStatus = stNorm
                });

            if (dto.ApprovedDate is null)
                return Results.BadRequest(new
                {
                    error = "Ser_ROWarrantyReport_HTCApproved_MissingApprovedDate",
                    message = "Phải nhập ngày chấp thuận bảo hành"
                });

            if (dto.ApprovedDate.Value.Date < c.CreatedAt.Date)
                return Results.BadRequest(new
                {
                    error = "Ser_ROWarrantyReport_HTCApproved_InvalidApproved",
                    message = $"Ngày chấp thuận bảo hành phải lớn hơn hoặc bằng ngày tạo ({c.CreatedAt:yyyy-MM-dd})"
                });

            var who = user.Identity?.Name ?? "system";
            var now = DateTime.Now;
            var apprDate = dto.ApprovedDate.Value.Date;

            c.WarrantyStatus = "ACCE";
            c.ApprovedDate = apprDate;
            c.ApprovedBy = who;
            if (Clean(dto.Note) is { } nt) c.HtcNote = nt;
            c.UpdatedAt = now; c.LogLUDateTime = now; c.LogLUBy = who;

            // Lan trạng thái ACCE + ApprovedDate/ApprovedBy xuống toàn bộ dòng dịch vụ & phụ tùng (dòng 909, 923)
            var svcs = await db.WarrantyClaimServiceItems.Where(x => x.OrgId == t.OrgId && x.ClaimId == id).ToListAsync();
            var parts = await db.WarrantyClaimPartItems.Where(x => x.OrgId == t.OrgId && x.ClaimId == id).ToListAsync();
            foreach (var sv in svcs) { sv.WarrantyStatus = "ACCE"; sv.ApprovedDate = apprDate; sv.ApprovedBy = who; sv.LogLUDateTime = now; sv.LogLUBy = who; }
            foreach (var pt in parts) { pt.WarrantyStatus = "ACCE"; pt.ApprovedDate = apprDate; pt.ApprovedBy = who; pt.LogLUDateTime = now; pt.LogLUBy = who; pt.UpdatedAt = now; }

            // Đồng bộ BulletinVin.Status = "F" (hoàn tất chiến dịch kỹ thuật khi chấp thuận BCBH)
            await SyncBulletinVinStatusAsync(db, t.OrgId, c, svcs, "F", who, now);

            db.WarrantyClaimTransactions.Add(new WarrantyClaimTransaction
            {
                OrgId = t.OrgId, ClaimId = c.Id, Creator = who, CurrentStatus = "ACCE",
                Note = Clean(dto.Note) ?? "Đã chấp nhận bảo hành Đại lý",
                CreatedDate = now, CreatedBy = who, LogLUDateTime = now, LogLUBy = who
            });
            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                id = c.Id, rowNo = c.ROWNo, warrantyStatus = c.WarrantyStatus,
                warrantyStatusText = WarrantyStatusText(c.WarrantyStatus),
                approvedDate = c.ApprovedDate, approvedBy = c.ApprovedBy,
                message = "Đã chấp nhận bảo hành Đại lý"
            });
        }).RequireAuthorization();

        // Hoàn trả đại lý (btnRevert_Click -> Ser_ROWarrantyReport_HTCApproved(REVERT), dòng 774-884)
        app.MapPost("/api/mod/reports/warranty-htc-approved/{id:long}/revert", async (
            long id, WarrantyHtcDecisionDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            var c = await db.ServiceWarrantyClaims.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == id);
            if (c is null) return Results.NotFound(new { error = "Ser_WarrantyReport_NotFound", id });

            var stNorm = NormalizeWarrantyStatus(c.WarrantyStatus);
            if (stNorm is not ("SENT" or "CONF"))
                return Results.BadRequest(new
                {
                    error = "Ser_ROWarrantyReport_HTCRevert_InvalidWarrantyStatus",
                    message = "Chỉ được hoàn trả BCBH ở trạng thái Chờ xem xét (SENT) hoặc Chờ duyệt (CONF).",
                    currentStatus = stNorm
                });

            if (dto.ApprovedDate is null)
                return Results.BadRequest(new
                {
                    error = "Ser_ROWarrantyReport_HTCRevert_MissingApprovedDate",
                    message = "Phải nhập ngày chấp thuận bảo hành"
                });
            if (dto.ApprovedDate.Value.Date < c.CreatedAt.Date)
                return Results.BadRequest(new
                {
                    error = "Ser_ROWarrantyReport_HTCRevert_InvalidApprovedDate",
                    message = $"Ngày chấp thuận bảo hành phải lớn hơn hoặc bằng ngày tạo ({c.CreatedAt:yyyy-MM-dd})"
                });
            var note = Clean(dto.Note);
            if (note is null)
                return Results.BadRequest(new
                {
                    error = "Ser_ROWarrantyReport_HTCRevert_MissingNote",
                    message = "Nhập vào lý do không chấp thuận Bảo Hành"
                });

            var who = user.Identity?.Name ?? "system";
            var now = DateTime.Now;
            c.WarrantyStatus = "REVERT";
            c.HtcNote = note;
            c.UpdatedAt = now; c.LogLUDateTime = now; c.LogLUBy = who;

            // Đúng nguồn dòng 799 & 813: khi hoàn trả, trạng thái từng dòng CV/PT set thành REJ
            var svcs = await db.WarrantyClaimServiceItems.Where(x => x.OrgId == t.OrgId && x.ClaimId == id).ToListAsync();
            var parts = await db.WarrantyClaimPartItems.Where(x => x.OrgId == t.OrgId && x.ClaimId == id).ToListAsync();
            foreach (var sv in svcs) { sv.WarrantyStatus = "REJ"; sv.LogLUDateTime = now; sv.LogLUBy = who; }
            foreach (var pt in parts) { pt.WarrantyStatus = "REJ"; pt.LogLUDateTime = now; pt.LogLUBy = who; pt.UpdatedAt = now; }

            db.WarrantyClaimTransactions.Add(new WarrantyClaimTransaction
            {
                OrgId = t.OrgId, ClaimId = c.Id, Creator = who, CurrentStatus = "REVERT",
                Note = note, CreatedDate = now, CreatedBy = who, LogLUDateTime = now, LogLUBy = who
            });
            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                id = c.Id, rowNo = c.ROWNo, warrantyStatus = c.WarrantyStatus,
                warrantyStatusText = WarrantyStatusText(c.WarrantyStatus),
                message = "Đã hoàn trả thông tin bảo hành về Đại lý"
            });
        }).RequireAuthorization();

        // Không chấp thuận (btnReject_Click -> Ser_ROWarrantyReport_HTCReject, dòng 1033-1062)
        app.MapPost("/api/mod/reports/warranty-htc-approved/{id:long}/reject", async (
            long id, WarrantyHtcDecisionDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            var c = await db.ServiceWarrantyClaims.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == id);
            if (c is null) return Results.NotFound(new { error = "Ser_WarrantyReport_NotFound", id });

            var stNorm = NormalizeWarrantyStatus(c.WarrantyStatus);
            if (stNorm is not ("SENT" or "CONF"))
                return Results.BadRequest(new
                {
                    error = "Ser_ROWarrantyReport_HTCReject_InvalidWarrantyStatus",
                    message = "Chỉ được từ chối BCBH ở trạng thái Chờ xem xét (SENT) hoặc Chờ duyệt (CONF).",
                    currentStatus = stNorm
                });

            var note = Clean(dto.Note);
            if (note is null)
                return Results.BadRequest(new
                {
                    error = "Ser_ROWarrantyReport_HTCReject_MissingNote",
                    message = "Nhập lý do không chấp thuận B.H"
                });

            var who = user.Identity?.Name ?? "system";
            var now = DateTime.Now;
            c.WarrantyStatus = "REJ";
            c.HtcNote = note;
            c.UpdatedAt = now; c.LogLUDateTime = now; c.LogLUBy = who;

            // Lan trạng thái REJ xuống 2 bảng con công việc & phụ tùng (đồng bộ Ser_ROWarrantyReport_HTCReject)
            var svcs = await db.WarrantyClaimServiceItems.Where(x => x.OrgId == t.OrgId && x.ClaimId == id).ToListAsync();
            var parts = await db.WarrantyClaimPartItems.Where(x => x.OrgId == t.OrgId && x.ClaimId == id).ToListAsync();
            foreach (var sv in svcs) { sv.WarrantyStatus = "REJ"; sv.LogLUDateTime = now; sv.LogLUBy = who; }
            foreach (var pt in parts) { pt.WarrantyStatus = "REJ"; pt.LogLUDateTime = now; pt.LogLUBy = who; pt.UpdatedAt = now; }

            db.WarrantyClaimTransactions.Add(new WarrantyClaimTransaction
            {
                OrgId = t.OrgId, ClaimId = c.Id, Creator = who, CurrentStatus = "REJ",
                Note = note, CreatedDate = now, CreatedBy = who, LogLUDateTime = now, LogLUBy = who
            });
            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                id = c.Id, rowNo = c.ROWNo, warrantyStatus = c.WarrantyStatus,
                warrantyStatusText = WarrantyStatusText(c.WarrantyStatus),
                message = "Báo cáo bảo hành đã không chấp thuận"
            });
        }).RequireAuthorization();

        // Hoàn lại trạng thái Chờ xem xét (btnHTCReturnSent_Click -> Ser_ROWarrantyReportUpdateStatus, dòng 1105-1127)
        app.MapPost("/api/mod/reports/warranty-htc-approved/{id:long}/return-sent", async (
            long id, WarrantyHtcDecisionDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            var c = await db.ServiceWarrantyClaims.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == id);
            if (c is null) return Results.NotFound(new { error = "Ser_WarrantyReport_NotFound", id });

            var stNorm = NormalizeWarrantyStatus(c.WarrantyStatus);
            if (stNorm is "PEND" or "SENT")
                return Results.BadRequest(new
                {
                    error = "Ser_ROWarrantyReport_ReturnSent_InvalidStatus",
                    message = "BCBH đang ở Chưa gửi hoặc Chờ xem xét, không cần hoàn lại SENT.",
                    currentStatus = stNorm
                });

            var who = user.Identity?.Name ?? "system";
            var now = DateTime.Now;
            c.WarrantyStatus = "SENT";
            c.UpdatedAt = now; c.LogLUDateTime = now; c.LogLUBy = who;

            // Lan trạng thái SENT xuống 2 bảng con công việc & phụ tùng + mở lại BulletinVin.Status = "P"
            var svcs = await db.WarrantyClaimServiceItems.Where(x => x.OrgId == t.OrgId && x.ClaimId == id).ToListAsync();
            var parts = await db.WarrantyClaimPartItems.Where(x => x.OrgId == t.OrgId && x.ClaimId == id).ToListAsync();
            foreach (var sv in svcs) { sv.WarrantyStatus = "SENT"; sv.LogLUDateTime = now; sv.LogLUBy = who; }
            foreach (var pt in parts) { pt.WarrantyStatus = "SENT"; pt.LogLUDateTime = now; pt.LogLUBy = who; pt.UpdatedAt = now; }
            await SyncBulletinVinStatusAsync(db, t.OrgId, c, svcs, "P", who, now);

            db.WarrantyClaimTransactions.Add(new WarrantyClaimTransaction
            {
                OrgId = t.OrgId, ClaimId = c.Id, Creator = who, CurrentStatus = "SENT",
                Note = Clean(dto.Note) ?? "HTC - Rollback - Sent",
                CreatedDate = now, CreatedBy = who, LogLUDateTime = now, LogLUBy = who
            });
            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                id = c.Id, rowNo = c.ROWNo, warrantyStatus = c.WarrantyStatus,
                warrantyStatusText = WarrantyStatusText(c.WarrantyStatus),
                message = "Đã hoàn lại trạng thái Chờ xem xét (SENT)"
            });
        }).RequireAuthorization();

        // Đăng ký toàn bộ cụm Wave 2, Wave 3, Wave 4, Wave 5 & Wave 6 — không đụng Program.cs
        app.MapModuleReportsWave2();
        app.MapModuleReportsWave3();
        app.MapModuleReportsWave4();
        app.MapReportWave5Endpoints();
        app.MapReportWave6Endpoints();
        app.MapReportWave7Endpoints();
        app.MapReportWave8Endpoints();
        app.MapReportWave9Endpoints();
        app.MapReportWave10Endpoints();
        app.MapReportWave11Endpoints();
    }

    /// <summary>
    /// Helper dùng chung cho cả /check và /send — port 1:1 Ser_ROWarrantyReport_Approve_Check.
    /// </summary>
    private static async Task<List<object>> EvaluateWarrantyApproveCheckAsync(
        AppDbContext db, Guid orgId, ServiceWarrantyClaim c)
    {
        var violations = new List<object>();
        void Deny(string code, string message) => violations.Add(new { code, message });

        if (string.IsNullOrWhiteSpace(c.Km)) Deny("InvalidKM", "Số Km của BCBH trống!");
        if (string.IsNullOrWhiteSpace(c.Vin)) Deny("InvalidVIN", "VIN của BCBH trống!");

        var tc = (c.ROWTypeCode ?? "").Trim().ToUpperInvariant();
        var dc = (c.ROWTypeDtlCode ?? "").Trim().ToUpperInvariant();

        if (tc is "XM" or "SB" or "PT")
        {
            if (c.FinishedDate is null) Deny("InvalidFinishedDate", "Ngày sửa xong (FinishedDate) trống!");
        }
        if (c.StartDate is not null && c.FinishedDate is not null && c.FinishedDate.Value.Date < c.StartDate.Value.Date)
        {
            Deny("InvalidFinishedDate", "Ngày sửa xong phải lớn hơn hoặc bằng ngày xảy ra!");
        }
        if (tc is "XM" or "SB" or "PT" or "BT")
        {
            var cvcCnt = await db.WarrantyClaimServiceItems.CountAsync(x => x.OrgId == orgId && x.ClaimId == c.Id && x.ROWSerType == "CVC");
            if (cvcCnt != 1) Deny("InvalidCVC", "BCBH phải có đúng 1 công việc chính (CVC)!");
        }
        if (tc is "XM" or "SB")
        {
            if (dc == "A" && string.IsNullOrWhiteSpace(c.SerialNo))
                Deny("InvalidSerialNo", "BCBH AVN (A) bắt buộc có SerialNo!");
            if (dc == "B" && string.IsNullOrWhiteSpace(c.BatteryNo))
                Deny("InvalidBatteryNo", "BCBH Ắc quy (B) bắt buộc có BatteryNo!");
            if (string.IsNullOrWhiteSpace(c.ErrorCodePN) || string.IsNullOrWhiteSpace(c.ErrorCodeCD))
                Deny("InvalidComplaintDiagnosticError", "Thiếu mã lỗi phàn nàn (PN) hoặc chẩn đoán (CD)!");
        }
        if (tc == "SB" && c.WarrantyRegistrationDate is null)
            Deny("InvalidWarrantyRegistrationDate", "BCBH Sau bán (SB) bắt buộc có ngày đăng ký bảo hành!");
        if ((tc is "XM" or "SB" && dc is "P" or "W") || (tc == "PT" && dc == "S") || (tc == "TC" && dc == "R"))
        {
            if (string.IsNullOrWhiteSpace(c.PartIDError))
                Deny("InvalidPartIDError", "Thiếu phụ tùng lỗi (PartIDError)!");
        }
        if (tc == "BT" && dc == "C")
        {
            var hasBlt = await db.WarrantyClaimServiceItems.AnyAsync(x => x.OrgId == orgId && x.ClaimId == c.Id && x.BulletinID != null && x.BulletinID > 0);
            if (!hasBlt) Deny("InvalidBulletin", "BCBH Bản tin/Chiến dịch (BT-C) phải gắn mã bản tin kỹ thuật!");
        }
        return violations;
    }

    /// <summary>
    /// Đồng bộ trạng thái BulletinVin ("F" khi duyệt ACCE, "P" khi hoàn lại SENT) theo UpdateBulletinDetail.
    /// </summary>
    private static async Task SyncBulletinVinStatusAsync(
        AppDbContext db, Guid orgId, ServiceWarrantyClaim c,
        List<WarrantyClaimServiceItem> svcs, string targetStatus, string who, DateTime now)
    {
        if (string.IsNullOrWhiteSpace(c.Vin)) return;
        var bltIds = svcs.Where(s => s.BulletinID is > 0).Select(s => s.BulletinID!.Value).Distinct().ToList();
        if (bltIds.Count == 0) return;

        var bltNos = await db.Bulletins
            .Where(b => b.OrgId == orgId && bltIds.Contains(b.Id))
            .Select(b => b.BulletinNo)
            .ToListAsync();
        if (bltNos.Count == 0) return;

        var vinTrim = c.Vin.Trim();
        var bVins = await db.BulletinVins
            .Where(bv => bv.OrgId == orgId && bv.VinNo == vinTrim && bltNos.Contains(bv.BulletinNo))
            .ToListAsync();
        foreach (var bv in bVins)
        {
            bv.Status = targetStatus;
            bv.LogLUDateTime = now;
            bv.LogLUBy = who;
        }
    }

    /// <summary>
    /// Dựng payload chi tiết 1:1 cho cả FrmWarrantyReport (99 cột) và FrmWarrantyReportHTCApproved (64 cột)
    /// theo đúng câu SQL Ser_ROWarrantyReport_Get / _Get_New20230417 (BizCarSv.WarrantyReport.cs:10544-10698).
    /// </summary>
    private static async Task<List<object>> BuildWarrantyReportRowsAsync(
        AppDbContext db, Guid orgId, List<ServiceWarrantyClaim> claims,
        string? frameNoFilter, string? plateNoFilter, bool includeDetail)
    {
        if (claims.Count == 0) return new List<object>();

        var claimIds = claims.Select(x => x.Id).ToList();
        var roNos = claims.Where(x => !string.IsNullOrWhiteSpace(x.RONo)).Select(x => x.RONo!).Distinct().ToList();
        var ros = await db.RepairOrders.Where(r => r.OrgId == orgId && roNos.Contains(r.RONo)).ToListAsync();
        var cars = await db.ServiceCars.Where(v => v.OrgId == orgId).ToListAsync();
        var customers = await db.ServiceCustomers.Where(u => u.OrgId == orgId).ToListAsync();
        var dealers = await db.Dealers.Where(d => d.OrgId == orgId).ToListAsync();
        var users = await db.SysUsers.Where(u => u.OrgId == orgId).ToListAsync();
        var rowTypes = await db.ROWarrantyTypes.Where(w => w.OrgId == orgId).AsNoTracking().ToListAsync();
        var errCodes = await db.RoComplaintDiagnosticErrors.Where(e => e.OrgId == orgId).ToListAsync();
        var partsMst = await db.ServiceParts.Where(p => p.OrgId == orgId).ToListAsync();
        var svcsMst = await db.ServiceMstServices.Where(s => s.OrgId == orgId).ToListAsync();
        var bulletins = await db.Bulletins.Where(b => b.OrgId == orgId).ToListAsync();

        var svcItemsAll = includeDetail
            ? await db.WarrantyClaimServiceItems.Where(x => x.OrgId == orgId && claimIds.Contains(x.ClaimId)).AsNoTracking().ToListAsync()
            : new List<WarrantyClaimServiceItem>();
        var partItemsAll = includeDetail
            ? await db.WarrantyClaimPartItems.Where(x => x.OrgId == orgId && claimIds.Contains(x.ClaimId)).ToListAsync()
            : new List<WarrantyClaimPartItem>();
        var txAll = includeDetail
            ? await db.WarrantyClaimTransactions.Where(x => x.OrgId == orgId && claimIds.Contains(x.ClaimId)).OrderBy(x => x.Id).AsNoTracking().ToListAsync()
            : new List<WarrantyClaimTransaction>();

        var roIdsLong = ros.Select(r => r.Id).ToList();
        var roSvcItemsAll = includeDetail && roIdsLong.Count > 0
            ? await db.RoServiceItems.Where(x => x.OrgId == orgId && roIdsLong.Contains(x.RoId)).ToListAsync()
            : new List<RoServiceItem>();
        var roPartItemsAll = includeDetail && roIdsLong.Count > 0
            ? await db.RoPartItems.Where(x => x.OrgId == orgId && roIdsLong.Contains(x.RoId)).ToListAsync()
            : new List<RoPartItem>();

        var bltById = bulletins.ToDictionary(b => b.Id);
        var fFrame = Clean(frameNoFilter);
        var fPlate = Clean(plateNoFilter);

        var output = new List<object>();
        foreach (var c in claims)
        {
            var ro = ros.FirstOrDefault(r =>
                (!string.IsNullOrWhiteSpace(c.ROID) && r.Id.ToString() == c.ROID)
                || (!string.IsNullOrWhiteSpace(c.RONo) && string.Equals(r.RONo, c.RONo, StringComparison.OrdinalIgnoreCase)));
            var effFrame = ro?.Vin ?? c.Vin ?? "";
            var effPlate = ro?.LicensePlate ?? c.PlateNo ?? "";

            // Bộ lọc LIKE cho FrameNo và PlateNo (khớp Ser_ROWarrantyReport_Get)
            if (fFrame is not null && !effFrame.Contains(fFrame, StringComparison.OrdinalIgnoreCase)) continue;
            if (fPlate is not null && !effPlate.Contains(fPlate, StringComparison.OrdinalIgnoreCase)) continue;

            var car = cars.FirstOrDefault(v =>
                (!string.IsNullOrWhiteSpace(c.CarID) && (v.CarID == c.CarID || string.Equals(v.FrameNo, c.CarID, StringComparison.OrdinalIgnoreCase)))
                || (!string.IsNullOrWhiteSpace(effFrame) && string.Equals(v.FrameNo, effFrame, StringComparison.OrdinalIgnoreCase)));
            var cus = customers.FirstOrDefault(u =>
                (!string.IsNullOrWhiteSpace(c.CusID) && u.CusCode == c.CusID)
                || (!string.IsNullOrWhiteSpace(ro?.CusID) && u.CusCode == ro.CusID));
            var dealer = dealers.FirstOrDefault(d => string.Equals(d.DealerCode, c.DealerCode, StringComparison.OrdinalIgnoreCase));
            var usr = users.FirstOrDefault(u => string.Equals(u.UserCode, c.CreatedBy ?? c.Creator, StringComparison.OrdinalIgnoreCase));
            var wType = rowTypes.FirstOrDefault(w =>
                (!string.IsNullOrWhiteSpace(c.ROWTID) && (w.ROWTID == c.ROWTID || w.Id.ToString() == c.ROWTID))
                || (w.ROWTypeCode == c.ROWTypeCode && w.ROWTypeDtlCode == c.ROWTypeDtlCode));
            var errPN = errCodes.FirstOrDefault(e => string.Equals(e.ErrorCode, c.ErrorCodePN, StringComparison.OrdinalIgnoreCase));
            var errCD = errCodes.FirstOrDefault(e => string.Equals(e.ErrorCode, c.ErrorCodeCD, StringComparison.OrdinalIgnoreCase));
            var partErr = partsMst.FirstOrDefault(p =>
                (!string.IsNullOrWhiteSpace(c.PartIDError) && (p.PartID == c.PartIDError || string.Equals(p.PartCode, c.PartIDError, StringComparison.OrdinalIgnoreCase)))
                || (!string.IsNullOrWhiteSpace(c.PartCode) && string.Equals(p.PartCode, c.PartCode, StringComparison.OrdinalIgnoreCase)));

            // Định dạng SĐT DD/DT theo FrmWarrantyReport.cs:884-897
            var tel = ro?.CusTel ?? c.CusTel ?? cus?.Tel ?? "";
            var mobile = ro?.CusMobile ?? cus?.Mobile ?? "";
            var phoneCombined = (!string.IsNullOrWhiteSpace(tel) && !string.IsNullOrWhiteSpace(mobile))
                ? $"{tel}/{mobile}" : (!string.IsNullOrWhiteSpace(tel) ? tel : mobile);

            var cSvcs = svcItemsAll.Where(x => x.ClaimId == c.Id).ToList();
            var cParts = partItemsAll.Where(x => x.ClaimId == c.Id).ToList();
            var cTx = txAll.Where(x => x.ClaimId == c.Id).ToList();
            var roSerCodes = ro is null ? new HashSet<string>(StringComparer.OrdinalIgnoreCase)
                : roSvcItemsAll.Where(x => x.RoId == ro.Id).Select(x => x.SerCode).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var roPartCodes = ro is null ? new HashSet<string>(StringComparer.OrdinalIgnoreCase)
                : roPartItemsAll.Where(x => x.RoId == ro.Id).Select(x => x.PartCode).ToHashSet(StringComparer.OrdinalIgnoreCase);

            var svcProjected = cSvcs.Select(s =>
            {
                var mst = svcsMst.FirstOrDefault(m => m.SerID == s.SerID || string.Equals(m.SerCode, s.SerCode, StringComparison.OrdinalIgnoreCase));
                var factor = s.Factor ?? 1m;
                var price = s.Price ?? mst?.Price ?? 0m;
                var vat = s.VAT ?? mst?.Vat ?? 0m;
                var amountBeforeVat = factor * price;
                var amount = vat == 0m ? amountBeforeVat : amountBeforeVat * (1m + vat / 100m);
                var blt = s.BulletinID.HasValue && bltById.TryGetValue(s.BulletinID.Value, out var bFound) ? bFound : null;
                var stItem = NormalizeWarrantyStatus(s.WarrantyStatus ?? c.WarrantyStatus);
                return new
                {
                    id = s.Id,
                    check = stItem == "ACCE" ? "1" : "0",
                    serID = s.SerID,
                    serCode = s.SerCode ?? mst?.SerCode ?? s.SerID,
                    serName = s.SerName ?? mst?.SerName ?? "",
                    stdManHour = s.StdManHour ?? mst?.StdManHour ?? 0m,
                    actManHour = s.ActManHour ?? 0m,
                    factor,
                    price,
                    vat,
                    amountBeforeVAT = Math.Round(amountBeforeVat, 2),
                    amount = Math.Round(amount, 2),
                    warrantyStatus = stItem,
                    warrantyStatusText = WarrantyStatusText(stItem),
                    bulletinID = s.BulletinID ?? 0L,
                    bulletinNo = blt?.BulletinNo ?? "",
                    dateExpired = blt?.DateExpired,
                    expenseType = s.ExpenseType ?? "ROWARRANTY",
                    roType = "ROWARRANTY",
                    flagWarranty = "1",
                    flagAccrual = "0",
                    remark = s.Note ?? "",
                    note = s.Note ?? "",
                    rowNo = c.ROWNo,
                    rowSerType = s.ROWSerType,
                    flagAdd = ro is not null && !roSerCodes.Contains(s.SerCode ?? "") ? "1" : "0"
                };
            }).ToList();

            var partProjected = cParts.Select(p =>
            {
                var mst = partsMst.FirstOrDefault(m => m.PartID == p.PartID || string.Equals(m.PartCode, p.PartCode, StringComparison.OrdinalIgnoreCase));
                var factor = p.Factor;
                var price = p.Price;
                var qty = p.Quantity;
                var vat = p.Vat;
                var amountBeforeVat = factor * price * qty;
                var amount = vat == 0m ? amountBeforeVat : amountBeforeVat * (1m + vat / 100m);
                var stItem = NormalizeWarrantyStatus(p.WarrantyStatus ?? c.WarrantyStatus);
                return new
                {
                    id = p.Id,
                    check = stItem == "ACCE" ? "1" : "0",
                    partID = p.PartID ?? mst?.PartID ?? p.PartCode,
                    partCode = p.PartCode,
                    vieName = p.PartName ?? mst?.PartName ?? "",
                    unit = mst?.Unit ?? "Cái",
                    need = qty,
                    quantity = qty,
                    inventoryQuantity = mst?.InventoryQuantity ?? mst?.Quantity ?? 0m,
                    factor,
                    price,
                    priceEffect = mst?.Price ?? price,
                    vat,
                    amountBeforeVAT = Math.Round(amountBeforeVat, 2),
                    amount = Math.Round(amount, 2),
                    flagMainPart = p.FlagMainPart ?? (p.RowPartType == "PTC" ? "1" : "0"),
                    flagInTST = mst?.FlagInTST ?? "1",
                    flagAccrual = "0",
                    expenseType = p.ExpenseType ?? "ROWARRANTY",
                    warrantyStatus = stItem,
                    warrantyStatusText = WarrantyStatusText(stItem),
                    note = p.Note ?? "",
                    rowNo = c.ROWNo,
                    rowPartType = p.RowPartType,
                    partOrderType = p.PartOrderType,
                    partOrderNo = p.PartOrderNo,
                    flagAdd = ro is not null && !roPartCodes.Contains(p.PartCode) ? "1" : "0"
                };
            }).ToList();

            var txProjected = cTx.Select(x => new
            {
                rowrTransactionID = x.Id,
                rowNo = c.ROWNo,
                rowID = c.Id,
                creator = x.Creator ?? x.CreatedBy ?? "",
                createdDate = x.CreatedDate,
                currentStatus = NormalizeWarrantyStatus(x.CurrentStatus),
                currentStatusText = WarrantyStatusText(x.CurrentStatus),
                note = x.Note ?? ""
            }).ToList();

            var sumSvcBefore = svcProjected.Sum(x => x.amountBeforeVAT);
            var sumSvcAfter = svcProjected.Sum(x => x.amount);
            var sumPartBefore = partProjected.Sum(x => x.amountBeforeVAT);
            var sumPartAfter = partProjected.Sum(x => x.amount);
            var stNorm = NormalizeWarrantyStatus(c.WarrantyStatus);

            output.Add(new
            {
                rowID = c.Id,
                id = c.Id,
                rowNo = c.ROWNo,
                roID = c.ROID ?? ro?.Id.ToString() ?? "",
                roNo = c.RONo ?? ro?.RONo ?? "",
                roNoDisplay = $"LS-{c.RONo ?? ro?.RONo ?? ""}",
                dealerCode = c.DealerCode ?? "",
                dealerName = dealer?.DealerName ?? "",
                createdBy = c.CreatedBy ?? c.Creator ?? "",
                createdDate = c.CreatedAt,
                user_Code = usr?.UserCode ?? c.CreatedBy ?? c.Creator ?? "",
                user_Name = usr?.UserName ?? c.CreatedBy ?? c.Creator ?? "",
                userPhone = dealer?.DealerPhoneNo ?? dealer?.Phone ?? "",
                cusID = c.CusID ?? ro?.CusID ?? "",
                cusName = ro?.CusName ?? c.CusName ?? cus?.CusName ?? "",
                cusAddress = ro?.CusAddress ?? c.CusAddress ?? cus?.Address ?? "",
                cusTel = tel,
                cusMobile = mobile,
                phoneDisplay = phoneCombined,
                carID = c.CarID ?? ro?.CarID ?? car?.CarID ?? "",
                frameNo = effFrame,
                plateNo = effPlate,
                batteryNo = ro?.BatteryNo ?? c.BatteryNo ?? car?.BatteryNo ?? "",
                serialNo = ro?.SerialNo ?? c.SerialNo ?? car?.SerialNo ?? "",
                warrantyRegistrationDate = (ro?.WarrantyRegistrationDate ?? c.WarrantyRegistrationDate ?? car?.WarrantyRegistrationDate)?.ToString("yyyy-MM-dd"),
                warrantyExpiresDate = (ro?.WarrantyExpiresDate ?? c.WarrantyExpiresDate ?? car?.WarrantyExpiresDate)?.ToString("yyyy-MM-dd"),
                cusConfirmedWarrantyDate = car?.CusConfirmedWarrantyDate?.ToString("yyyy-MM-dd"),
                checkInDate = c.CheckInDate ?? ro?.CheckInDate,
                startDate = (c.StartDate ?? ro?.StartDate)?.ToString("yyyy-MM-dd"),
                finishedDate = (c.FinishedDate ?? ro?.FinishedDate)?.ToString("yyyy-MM-dd"),
                actualDeliveryDate = ro?.ActualDeliveryDate?.ToString("yyyy-MM-dd"),
                km = c.Km ?? ro?.Km ?? "",
                cusRequest = c.CusRequest ?? "",
                carStatus = c.CarStatus ?? "",
                naturalCode = c.NaturalCode ?? "",
                causeCode = c.CauseCode ?? "",
                rowtid = c.ROWTID ?? wType?.ROWTID ?? "",
                rowTypeCode = c.ROWTypeCode ?? wType?.ROWTypeCode ?? "",
                rowTypeName = wType?.ROWTypeName ?? "",
                rowTypeDtlCode = c.ROWTypeDtlCode ?? wType?.ROWTypeDtlCode ?? "",
                rowTypeDtlName = wType?.ROWTypeDtlName ?? "",
                errorCodePN = c.ErrorCodePN ?? "",
                errorNamePN = errPN?.ErrorName ?? "",
                errorCodeCD = c.ErrorCodeCD ?? "",
                errorNameCD = errCD?.ErrorName ?? "",
                partIDError = c.PartIDError ?? partErr?.PartID ?? "",
                partCodeError = partErr?.PartCode ?? c.PartCode ?? "",
                partNameError = partErr?.PartName ?? "",
                flagReadySend = c.FlagReadySend ?? "0",
                warrantyStatus = stNorm,
                warrantyStatusText = WarrantyStatusText(stNorm),
                approvedDate = c.ApprovedDate?.ToString("yyyy-MM-dd"),
                approvedBy = c.ApprovedBy ?? "",
                note = c.Note ?? "",
                htcNote = c.HtcNote ?? "",
                amountBeforeVATService = Math.Round(sumSvcBefore, 2),
                amountAfterVATService = Math.Round(sumSvcAfter, 2),
                amountBeforeVATPart = Math.Round(sumPartBefore, 2),
                amountAfterVATPart = Math.Round(sumPartAfter, 2),
                totalAmountBeforeVAT = Math.Round(sumSvcBefore + sumPartBefore, 2),
                totalAmountAfterVAT = Math.Round(sumSvcAfter + sumPartAfter, 2),
                // Trạng thái bật/tắt nút 1:1 theo SetBtnStatusEnable của cả 2 form
                dealerButtons = new
                {
                    canSave = stNorm is "PEND" or "REVERT",
                    canSend = (stNorm is "PEND" or "REVERT") && !BlockedWarrantyDealers.Contains(c.DealerCode ?? ""),
                    canCheck = stNorm is "PEND" or "REVERT",
                    canDelete = stNorm is "PEND" or "REVERT"
                },
                htcButtons = new
                {
                    canConfirm = stNorm == "SENT",
                    canApprove = stNorm is "SENT" or "CONF",
                    canRevert = stNorm is "SENT" or "CONF",
                    canReject = stNorm is "SENT" or "CONF",
                    canReturnSent = stNorm is "CONF" or "ACCE" or "REJ" or "REVERT"
                },
                serviceItems = includeDetail ? svcProjected : null,
                partItems = includeDetail ? partProjected : null,
                transactions = includeDetail ? txProjected : null
            });
        }

        return output;
    }
}

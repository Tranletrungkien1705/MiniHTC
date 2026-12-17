using System.Globalization;
using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using MiniHTC.Data;
using MiniHTC.Models;

namespace MiniHTC.Services;

/// <summary>
/// Module Reports Wave 4 — port 1:1 10 màn hình báo cáo lõi CHUA_CO hoàn toàn độc lập trong Modules/Reports (0 dòng chạm Program.cs):
/// 1) FrmRptBCKHTTDiaDiemDaiLyNhanXe.cs (2010.HTC) — BizHTC.ZTempGPS.cs:7399 (Rpt_AddressDeliveryActualAndPlan_ForGPS)
/// 2) FrmRptStockAndSalesDealer.cs (2010.HTC) — BizHTC.Report.cs:25659, 25900 & RptSQLQuery.cs:6583 (RptStockAndSalesDealer_Main)
/// 3) FrmReportRevenueRecord.cs (2021.1.TCMotor) — BizCarSv.Service.Report.cs:6035 (Ser_RO_ReportResult_Revenue_ByEngineer)
/// 4) FrmReportRORevenue.cs (2021.1.TCMotor) — BizCarSv.Service.Report.cs:1316 (Ser_RO_ReportResult_Revenue) & BizCarSv.WH.cs:10124 (_WH)
/// 5) FrmReportROStatistic_Part.cs (2021.1.TCMotor) — BizCarSv.Service.Report.cs:842 (Ser_RO_Statistic_Part)
/// 6) FrmReportCountCus_OnlyHTC.cs (2021.1.TCMotor) — BizCarSv.Customer.cs:16503 (Ser_Count_Customer_OnlyHTC) & BizCarSv.WH.cs:15694 (_WH)
/// 7) FrmReportCountCus_ToHTC.cs (2021.1.TCMotor) — BizCarSv.Customer.cs:15564 (Ser_Count_Customer_ToHTC) & BizCarSv.WH.cs:7690 (_WH)
/// 8) FrmReportInOutStockHTC.cs (2021.1.TCMotor) — BizCarSv.Inventory.Report.cs:713 (Ser_InventoryReport_InOutBalance_New20191112)
/// 9) FrmRpt_InventoryBalance_GroupByPartHTC.cs (2021.1.TCMotor) — BizCarSv.ZTemp.cs:1011 (Rpt_InventoryBalance_GroupByPart)
/// 10) FrmReportSerPaymentGet.cs (2021.1.TCMotor) — BizCarSv.Debit.cs:3628 (SerPaymentGet) & BizCarSv.WH.cs:8461 (_WH)
/// </summary>
public static class ReportModuleWave4Endpoints
{
    private static string? Clean(string? v) => string.IsNullOrWhiteSpace(v) ? null : v.Trim();

    private static (bool isHtc, string? userDealer) ResolveDealerScope(ClaimsPrincipal user, string? explicitUserDealer)
    {
        var claimDealer = Clean(explicitUserDealer)
            ?? Clean(user.FindFirst("dealer_code")?.Value)
            ?? Clean(user.FindFirst("dealerCode")?.Value)
            ?? Clean(user.FindFirst("DealerCode")?.Value);
        if (string.IsNullOrWhiteSpace(claimDealer) || string.Equals(claimDealer, "HTC", StringComparison.OrdinalIgnoreCase))
            return (true, "HTC");
        return (false, claimDealer.ToUpperInvariant());
    }

    private static IResult? GuardDealerScope(bool isHtc, string? effUserDealer, string? requestedDealer, string errNamespace)
    {
        if (!isHtc && effUserDealer is not null && !string.IsNullOrWhiteSpace(requestedDealer)
            && !string.Equals(requestedDealer.Trim(), effUserDealer, StringComparison.OrdinalIgnoreCase)
            && !string.Equals(requestedDealer.Trim(), "All", StringComparison.OrdinalIgnoreCase))
        {
            return Results.Json(new
            {
                error = $"{errNamespace}.CommonAppData_MstDealerCannotAccess",
                message = $"Tài khoản đại lý {effUserDealer} không được phép tra cứu dữ liệu của đại lý {requestedDealer}!"
            }, statusCode: 403);
        }
        return null;
    }

    private static (DateTime? start, DateTime? end) NormalizeDateRange(DateTime? from, DateTime? to, bool preserveTime = false)
    {
        var s = from.HasValue ? (preserveTime ? from.Value : from.Value.Date) : (DateTime?)null;
        var e = to.HasValue ? (preserveTime ? to.Value : to.Value.Date.AddDays(1).AddSeconds(-1)) : (DateTime?)null;
        return (s, e);
    }

    private static string StripSpaces(string? s) => string.IsNullOrWhiteSpace(s) ? "" : s.Replace(" ", "").Trim();

    private sealed record SerPaymentRow(
        string DealerCode,
        long PaymentId,
        string PaymentNo,
        string PayDate,
        decimal PaymentAmount,
        string PayPersonName,
        string PayPersonIdCar,
        string CusId,
        string CusName,
        string CusPhone,
        string InsNo,
        string InsVieName,
        string InsPhone,
        string SupplierId,
        string SupplierCode,
        string SupplierName,
        string SppPhone,
        string Note,
        string PaymentType,
        string PaymentTypeText);

    public static void MapModuleReportsWave4(this WebApplication app)
    {
        // =========================================================================
        // W4-1: BÁO CÁO KH - TT ĐỊA ĐIỂM ĐẠI LÝ NHẬN XE — FrmRptBCKHTTDiaDiemDaiLyNhanXe.cs
        // Nguồn LIVE: BizHTC.ZTempGPS.cs:7399 (Rpt_AddressDeliveryActualAndPlan_ForGPS) & Biz.HTC.WH.cs:151663
        // =========================================================================

        app.MapGet("/api/mod/reports/address-delivery-plan/dealers", async (
            AppDbContext db, ITenantContext t, ClaimsPrincipal user, string? userDealerCode) =>
        {
            var (isHtc, effUserDealer) = ResolveDealerScope(user, userDealerCode);
            var dealers = await db.Dealers
                .Where(d => d.OrgId == t.OrgId && (d.FlagActive == "1" || d.FlagActive == null))
                .OrderBy(d => d.DealerCode)
                .Select(d => new { d.DealerCode, d.DealerName })
                .ToListAsync();

            if (!isHtc && effUserDealer is not null)
                dealers = dealers.Where(d => string.Equals(d.DealerCode, effUserDealer, StringComparison.OrdinalIgnoreCase)).ToList();

            return Results.Ok(new
            {
                isHtc,
                lockedDealerCode = isHtc ? null : effUserDealer,
                defaultDateFrom = DateTime.Today.AddDays(-30).ToString("yyyy-MM-ddT00:00"),
                defaultDateTo = DateTime.Now.ToString("yyyy-MM-ddTHH:mm"),
                dealers
            });
        }).RequireAuthorization();

        app.MapGet("/api/mod/reports/address-delivery-plan", async (
            AppDbContext db, ITenantContext t, ClaimsPrincipal user,
            string? vin,
            string? dealerCode,
            DateTime? dlvEndDateFrom,
            DateTime? dlvEndDateTo,
            bool? checkWH,
            string? userDealerCode) =>
        {
            var isWh = checkWH == true;
            var errCode = isWh
                ? "ErrHTC.Rpt_AddressDeliveryActualAndPlan_ForGPS_WH"
                : "ErrHTC.Rpt_AddressDeliveryActualAndPlan_ForGPS";

            if (dlvEndDateFrom.HasValue && dlvEndDateTo.HasValue && dlvEndDateTo.Value < dlvEndDateFrom.Value)
                return Results.BadRequest(new
                {
                    error = errCode,
                    message = "Ngày nhận xe đến không được nhỏ hơn Ngày nhận xe từ!"
                });

            var (isHtc, effUserDealer) = ResolveDealerScope(user, userDealerCode);
            var reqDealer = Clean(dealerCode);
            if (string.Equals(reqDealer, "All", StringComparison.OrdinalIgnoreCase)) reqDealer = null;

            if (GuardDealerScope(isHtc, effUserDealer, reqDealer, "ErrHTC") is { } denied)
                return denied;

            var effectiveDealer = (!isHtc && effUserDealer is not null) ? effUserDealer : reqDealer;
            var vinFilter = Clean(vin);

            var confirms = await db.TranspDlvConfirms.Where(x => x.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var confirmCars = await db.TranspDlvConfirmCars.Where(x => x.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var legacyDlv = await db.DlvMinutesSet.Where(x => x.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var gpsAddrs = await db.GpsDlvMinutesAddresses.Where(x => x.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var cars = await db.CarVinMasters.Where(x => x.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var specs = await db.CarSpecs.Where(x => x.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var dealers = await db.Dealers.Where(x => x.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var provinces = await db.MstProvinces.Where(x => x.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var districts = await db.MstDistricts.Where(x => x.OrgId == t.OrgId).AsNoTracking().ToListAsync();

            var carByVin = cars.Where(c => !string.IsNullOrWhiteSpace(c.VIN))
                .GroupBy(c => c.VIN.Trim(), StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
            var specMap = specs.GroupBy(s => s.SpecCode, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First().SpecDesc ?? g.Key, StringComparer.OrdinalIgnoreCase);
            var dealerMap = dealers.GroupBy(d => d.DealerCode, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
            var provMap = provinces.GroupBy(p => p.ProvinceCode, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First().ProvinceName ?? g.Key, StringComparer.OrdinalIgnoreCase);
            var distMap = districts.GroupBy(d => $"{d.ProvinceCode}|{d.DistrictCode}", StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First().DistrictName ?? g.First().DistrictCode, StringComparer.OrdinalIgnoreCase);
            var gpsByDlvNo = gpsAddrs.Where(g => !string.IsNullOrWhiteSpace(g.DlvMnNo))
                .GroupBy(g => g.DlvMnNo.Trim(), StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.OrderByDescending(x => x.LogLUDateTime).First(), StringComparer.OrdinalIgnoreCase);
            var gpsByVin = gpsAddrs.Where(g => !string.IsNullOrWhiteSpace(g.VIN))
                .GroupBy(g => g.VIN.Trim(), StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.OrderByDescending(x => x.LogLUDateTime).First(), StringComparer.OrdinalIgnoreCase);
            var carsByConfirmId = confirmCars.GroupBy(c => c.TranspDlvConfirmId)
                .ToDictionary(g => g.Key, g => g.ToList());

            var rows = new List<(DateTime sortDt, string dlvMnNo, string transpReqNo, string gpsDvNo, string gpsDvAddress, string gpsDvResponse,
                string carId, string modelCode, string vin, string actualSpec, string specDescription, string colorCode,
                string tProvinceCode, string mpProvinceName, string tDistrictCode, string mdDistrictName,
                string mdDealerCode, string mdDealerName, DateTime? dlvEndDate, DateTime? dlvEndDateTime)>();

            // Nguồn chính: Sto_DlvMinutes (TranspDlvConfirm + TranspDlvConfirmCar), loại trừ STORAGEREARRANGE
            foreach (var h in confirms)
            {
                if (string.Equals(h.TranspReqType, "STORAGEREARRANGE", StringComparison.OrdinalIgnoreCase)) continue;
                if (!carsByConfirmId.TryGetValue(h.Id, out var cList) || cList.Count == 0) continue;

                foreach (var dc in cList)
                {
                    var vKey = Clean(dc.VIN);
                    if (vKey is null) continue;
                    if (vinFilter is not null && !vKey.Contains(vinFilter, StringComparison.OrdinalIgnoreCase)) continue;

                    var dlvEnd = dc.DlvEndDate ?? h.DlvEndDate;
                    if (dlvEndDateFrom.HasValue && (!dlvEnd.HasValue || dlvEnd.Value < dlvEndDateFrom.Value)) continue;
                    if (dlvEndDateTo.HasValue && (!dlvEnd.HasValue || dlvEnd.Value > dlvEndDateTo.Value)) continue;

                    carByVin.TryGetValue(vKey, out var car);
                    var dlCode = Clean(h.DealerCode) ?? Clean(car?.DealerCode) ?? "";
                    if (effectiveDealer is not null && !string.Equals(dlCode, effectiveDealer, StringComparison.OrdinalIgnoreCase)) continue;

                    gpsByDlvNo.TryGetValue(h.DlvMinutesNo, out var gps);
                    if (gps is null) gpsByVin.TryGetValue(vKey, out gps);

                    var tProv = Clean(dc.TProvinceCode) ?? Clean(h.TProvinceCode) ?? "";
                    var tDist = Clean(dc.TDistrictCode) ?? Clean(h.TDistrictCode) ?? "";
                    var actualSpec = Clean(car?.ActualSpec) ?? Clean(car?.SpecCode) ?? "";
                    var specDesc = actualSpec.Length > 0 && specMap.TryGetValue(actualSpec, out var sd) ? sd : "";
                    var dlName = dlCode.Length > 0 && dealerMap.TryGetValue(dlCode, out var dlObj) ? dlObj.DealerName : "";
                    var pName = tProv.Length > 0 && provMap.TryGetValue(tProv, out var pn) ? pn : "";
                    var dName = (tProv.Length > 0 && tDist.Length > 0 && distMap.TryGetValue($"{tProv}|{tDist}", out var dn)) ? dn : "";

                    var endTime = gps?.DlvEndGPSDateTime ?? h.TApprovedDate ?? h.ConfirmDate ?? dlvEnd;
                    rows.Add((dlvEnd ?? h.CreatedAt, h.DlvMinutesNo, h.TranspReqNo ?? "", gps?.GPSDvNo ?? "",
                        gps?.GPSAddress ?? h.TAddress ?? "", gps?.CallGPSStatus ?? gps?.GPSStatus ?? "",
                        car?.CarId ?? "", Clean(dc.ModelCode) ?? car?.ModelCode ?? "", vKey, actualSpec, specDesc,
                        car?.ColorCode ?? "", tProv, pName, tDist, dName, dlCode, dlName, dlvEnd, endTime));
                }
            }

            // Fallback bảng DlvMinutesSet cũ nếu chưa có trên TranspDlvConfirm
            var seenKeys = rows.Select(r => $"{r.dlvMnNo}|{r.vin}").ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var lm in legacyDlv)
            {
                var vKey = Clean(lm.VIN);
                if (vKey is null || seenKeys.Contains($"{lm.DlvMinutesNo}|{vKey}")) continue;
                if (vinFilter is not null && !vKey.Contains(vinFilter, StringComparison.OrdinalIgnoreCase)) continue;
                if (dlvEndDateFrom.HasValue && (!lm.DlvEndDate.HasValue || lm.DlvEndDate.Value < dlvEndDateFrom.Value)) continue;
                if (dlvEndDateTo.HasValue && (!lm.DlvEndDate.HasValue || lm.DlvEndDate.Value > dlvEndDateTo.Value)) continue;
                if (!carByVin.TryGetValue(vKey, out var car)) continue;

                var dlCode = Clean(car.DealerCode) ?? "";
                if (effectiveDealer is not null && !string.Equals(dlCode, effectiveDealer, StringComparison.OrdinalIgnoreCase)) continue;

                gpsByDlvNo.TryGetValue(lm.DlvMinutesNo, out var gps);
                if (gps is null) gpsByVin.TryGetValue(vKey, out gps);

                var tProv = Clean(lm.TProvinceCode) ?? "";
                var tDist = Clean(lm.TDistrictCode) ?? "";
                var actualSpec = Clean(car.ActualSpec) ?? Clean(car.SpecCode) ?? "";
                var specDesc = actualSpec.Length > 0 && specMap.TryGetValue(actualSpec, out var sd) ? sd : "";
                var dlName = dlCode.Length > 0 && dealerMap.TryGetValue(dlCode, out var dlObj) ? dlObj.DealerName : "";
                var pName = tProv.Length > 0 && provMap.TryGetValue(tProv, out var pn) ? pn : "";
                var dName = (tProv.Length > 0 && tDist.Length > 0 && distMap.TryGetValue($"{tProv}|{tDist}", out var dn)) ? dn : "";

                rows.Add((lm.DlvEndDate ?? lm.CreatedAt, lm.DlvMinutesNo, "", gps?.GPSDvNo ?? "",
                    gps?.GPSAddress ?? "", gps?.CallGPSStatus ?? gps?.GPSStatus ?? "",
                    car.CarId ?? "", car.ModelCode ?? "", vKey, actualSpec, specDesc, car.ColorCode ?? "",
                    tProv, pName, tDist, dName, dlCode, dlName, lm.DlvEndDate, gps?.DlvEndGPSDateTime ?? lm.ConfirmedAt ?? lm.DlvEndDate));
            }

            var items = rows
                .OrderByDescending(r => r.sortDt)
                .ThenBy(r => r.dlvMnNo)
                .Select((r, idx) => new
                {
                    index = idx + 1,
                    md_DealerCode = r.mdDealerCode,
                    md_DealerName = r.mdDealerName,
                    dlvMnNo = r.dlvMnNo,
                    transpReqNo = r.transpReqNo,
                    gpsDvNo = r.gpsDvNo,
                    gpsDvAddress = r.gpsDvAddress,
                    gpsDvResponse = r.gpsDvResponse,
                    carId = r.carId,
                    modelCode = r.modelCode,
                    vin = r.vin,
                    actualSpec = r.actualSpec,
                    specDescription = r.specDescription,
                    colorCode = r.colorCode,
                    tProvinceCode = r.tProvinceCode,
                    mp_ProvinceName = r.mpProvinceName,
                    tDistrictCode = r.tDistrictCode,
                    md_DistrictName = r.mdDistrictName,
                    dlvEndDate = r.dlvEndDate?.ToString("yyyy-MM-dd HH:mm:ss"),
                    dlvEndDateTime = r.dlvEndDateTime?.ToString("yyyy-MM-dd HH:mm:ss")
                }).ToList();

            return Results.Ok(new
            {
                sourceMethod = isWh
                    ? "Rpt_AddressDeliveryActualAndPlan_ForGPS_WH_New20181119 (Biz.HTC.WH.cs:151663)"
                    : "Rpt_AddressDeliveryActualAndPlan_ForGPS (BizHTC.ZTempGPS.cs:7399)",
                checkWH = isWh,
                count = items.Count,
                items
            });
        }).RequireAuthorization();

        // =========================================================================
        // W4-2: BÁO CÁO TỒN KHO VÀ BÁN HÀNG ĐẠI LÝ — FrmRptStockAndSalesDealer.cs
        // Nguồn LIVE: BizHTC.Report.cs:25659, 25900 & RptSQLQuery.cs:6583 (mySql_RptStockAndSalesDealerX_V2)
        // =========================================================================

        app.MapGet("/api/mod/reports/stock-and-sales-dealer", async (
            AppDbContext db, ITenantContext t, ClaimsPrincipal user,
            string? statuses,
            int? qtyMonth,
            bool? checkWH,
            string? userDealerCode) =>
        {
            var statusList = (statuses ?? "")
                .Split(new[] { ',', '|', ';' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            if (statusList.Count == 0)
                return Results.BadRequest(new
                {
                    error = "RptStockAndSalesDealer_Main",
                    message = "Tổng tình trạng xe trống!"
                });

            var months = qtyMonth ?? 12;
            if (months < 3 || months > 12)
                return Results.BadRequest(new
                {
                    error = "RptStockAndSalesDealer_Main",
                    message = "Số tháng bán hàng bình quân phải nằm trong khoảng 3..12!"
                });

            var (isHtc, effUserDealer) = ResolveDealerScope(user, userDealerCode);
            var statusSet = statusList.ToHashSet(StringComparer.OrdinalIgnoreCase);
            var isWh = checkWH == true;

            var dealers = await db.Dealers
                .Where(d => d.OrgId == t.OrgId && (d.FlagActive == "1" || d.FlagActive == null) && (d.FlagDirect == "0" || d.FlagDirect == null))
                .OrderBy(d => d.DealerCode)
                .AsNoTracking().ToListAsync();
            if (!isHtc && effUserDealer is not null)
                dealers = dealers.Where(d => string.Equals(d.DealerCode, effUserDealer, StringComparison.OrdinalIgnoreCase)).ToList();

            var activeModels = await db.CarModelStds
                .Where(m => m.OrgId == t.OrgId && (m.FlagActive == "1" || m.FlagActive == null))
                .OrderBy(m => m.ModelCode)
                .AsNoTracking().ToListAsync();

            var cars = await db.CarVinMasters.Where(c => c.OrgId == t.OrgId && (c.FlagActive == "1" || c.FlagActive == null)).AsNoTracking().ToListAsync();
            var doHeaders = await db.DeliveryOrders.Where(o => o.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var doCars = await db.DeliveryOrderCars.Where(c => c.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var deals = await db.DealerDeals.Where(d => d.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var dealDtls = await db.DealerDealDetails.Where(d => d.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var salesOrders = await db.SalesOrders.Where(s => s.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var soRoots = await db.Dms40SoRoots.Where(r => r.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var soRootDtls = await db.Dms40SoRootDetails.Where(d => d.OrgId == t.OrgId).AsNoTracking().ToListAsync();

            var doById = doHeaders.ToDictionary(x => x.Id);
            var dealById = deals.ToDictionary(x => x.Id);
            var soByCode = salesOrders.Where(s => !string.IsNullOrWhiteSpace(s.SoCode))
                .GroupBy(s => s.SoCode.Trim(), StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

            var today = DateTime.Today;
            var curMonthStart = new DateTime(today.Year, today.Month, 1);
            var saleFrom = curMonthStart.AddMonths(-months);
            var saleTo = curMonthStart.AddDays(-1); // đến cuối tháng T-1 (MonthOldT1)

            // Đếm tồn theo từng (DealerCode, ModelCode)
            var stockCounts = new Dictionary<(string dealer, string model), decimal>();
            void AddStock(string? dc, string? mc, string bucket, decimal qty = 1m)
            {
                if (string.IsNullOrWhiteSpace(dc) || string.IsNullOrWhiteSpace(mc) || !statusSet.Contains(bucket)) return;
                var key = (dc.Trim().ToUpperInvariant(), mc.Trim().ToUpperInvariant());
                stockCounts[key] = stockCounts.GetValueOrDefault(key) + qty;
            }

            // Phân loại từng Car_Car / CarVinMaster
            var dealDtlsByCarOrVin = new Dictionary<string, List<(DealerDealDetail dtl, DealerDeal deal)>>(StringComparer.OrdinalIgnoreCase);
            foreach (var dtl in dealDtls)
            {
                if (!dealById.TryGetValue(dtl.DealId, out var dl)) continue;
                var k1 = Clean(dtl.CarId);
                var k2 = Clean(dtl.VIN);
                if (k1 is not null)
                {
                    if (!dealDtlsByCarOrVin.TryGetValue(k1, out var l1)) dealDtlsByCarOrVin[k1] = l1 = new();
                    l1.Add((dtl, dl));
                }
                if (k2 is not null && !string.Equals(k1, k2, StringComparison.OrdinalIgnoreCase))
                {
                    if (!dealDtlsByCarOrVin.TryGetValue(k2, out var l2)) dealDtlsByCarOrVin[k2] = l2 = new();
                    l2.Add((dtl, dl));
                }
            }

            var activeDoByVin = new Dictionary<string, (DeliveryOrderCar doc, DeliveryOrder hdr)>(StringComparer.OrdinalIgnoreCase);
            foreach (var doc in doCars)
            {
                if (doc.ConfirmStatus is not ("A" or "F")) continue;
                if (!doById.TryGetValue(doc.DoId, out var hdr)) continue;
                var v = Clean(doc.Vin);
                if (v is not null && !activeDoByVin.ContainsKey(v)) activeDoByVin[v] = (doc, hdr);
            }

            foreach (var car in cars)
            {
                var mc = Clean(car.ModelCode);
                if (mc is null) continue;
                var vinKey = Clean(car.VIN);
                var carIdKey = Clean(car.CarId);

                List<(DealerDealDetail dtl, DealerDeal deal)>? relatedDeals = null;
                if (carIdKey is not null) dealDtlsByCarOrVin.TryGetValue(carIdKey, out relatedDeals);
                if (relatedDeals is null && vinKey is not null) dealDtlsByCarOrVin.TryGetValue(vinKey, out relatedDeals);

                var hasRetail = relatedDeals?.Any(x => x.deal.FlagInitDeal == "0" && string.IsNullOrWhiteSpace(x.deal.DealerCodeBuyer) && x.dtl.DeliveryDate != null) == true;
                if (hasRetail) continue; // Đã bán lẻ tới người tiêu dùng

                (DeliveryOrderCar doc, DeliveryOrder hdr)? activeDo = null;
                if (vinKey is not null && activeDoByVin.TryGetValue(vinKey, out var foundDo)) activeDo = foundDo;

                var curDeal = relatedDeals?.OrderByDescending(x => x.dtl.FlagCurrent == "1").ThenByDescending(x => x.deal.DealDate).FirstOrDefault();
                if (activeDo is not null && activeDo.Value.doc.DeliveryOutDate != null && activeDo.Value.doc.DeliveryOutDate <= today)
                {
                    // Đã xuất kho HTC xuống đại lý
                    var ownerDealer = Clean(curDeal?.deal.DealerCodeBuyer) ?? Clean(curDeal?.deal.DealerCode) ?? Clean(activeDo.Value.hdr.DealerCode) ?? Clean(car.DealerCode);
                    if (curDeal is not null && curDeal.Value.deal.FlagInitDeal == "0")
                    {
                        if (curDeal.Value.dtl.DeliveryDate != null) AddStock(ownerDealer, mc, "BUYDEALER");
                    }
                    else
                    {
                        var received = activeDo.Value.doc.DeliveryEndDate != null || curDeal?.dtl.DeliveryDate != null;
                        AddStock(ownerDealer, mc, received ? "INSTOCK" : "ONWAY");
                    }
                }
                else
                {
                    // BackOrder chưa xuất kho từ HTC
                    var dlCode = Clean(car.DealerCode);
                    var dlvStatus = Clean(car.DeliveryStatus) ?? (string.IsNullOrWhiteSpace(vinKey) ? "P" : "P");
                    if (dlvStatus == "A")
                    {
                        AddStock(dlCode, mc, "BOChuaXuatKho");
                    }
                    else if (!string.IsNullOrWhiteSpace(vinKey))
                    {
                        AddStock(dlCode, mc, "BODangMapVIN");
                    }
                    else
                    {
                        DateTime? apprDt = null;
                        if (!string.IsNullOrWhiteSpace(car.SOCode) && soByCode.TryGetValue(car.SOCode.Trim(), out var so))
                            apprDt = so.ApprovedDate ?? so.Approved1At ?? so.OrderMonth;
                        var refM = apprDt.HasValue ? new DateTime(apprDt.Value.Year, apprDt.Value.Month, 1) : curMonthStart;
                        if (refM < curMonthStart) AddStock(dlCode, mc, "BOKhongVINQuaKhu");
                        else if (refM == curMonthStart) AddStock(dlCode, mc, "BOKhongVINHienTai");
                        else AddStock(dlCode, mc, "BOKhongVINTuongLai");
                    }
                }
            }

            // OrderNotAppr từ DMS40_Ord_SalesOrderRoot
            var rootById = soRoots.ToDictionary(r => r.Id);
            foreach (var rdtl in soRootDtls)
            {
                if (!rootById.TryGetValue(rdtl.SoRootId, out var root)) continue;
                if (root.Status is "C" or "R" or "Cancel" or "Rejected") continue;
                var remain = rdtl.RequestedQuantity - rdtl.Approved2Quantity - rdtl.CancelQuantityTotal;
                if (remain > 0) AddStock(root.DealerCode, rdtl.ModelCode, "OrderNotAppr", remain);
            }

            // Tính tổng bán lẻ trong [saleFrom .. saleTo] theo (DealerCode, ModelCode)
            var saleCounts = new Dictionary<(string dealer, string model), decimal>();
            foreach (var dtl in dealDtls)
            {
                if (!dealById.TryGetValue(dtl.DealId, out var dl)) continue;
                if (dl.FlagInitDeal != "0" || !string.IsNullOrWhiteSpace(dl.DealerCodeBuyer)) continue;
                var dDate = dtl.DeliveryDate ?? dl.DealDate;
                if (dDate < saleFrom || dDate > saleTo) continue;

                var mc = cars.FirstOrDefault(c =>
                    (!string.IsNullOrWhiteSpace(dtl.CarId) && string.Equals(c.CarId, dtl.CarId, StringComparison.OrdinalIgnoreCase))
                    || (!string.IsNullOrWhiteSpace(dtl.VIN) && string.Equals(c.VIN, dtl.VIN, StringComparison.OrdinalIgnoreCase)))?.ModelCode;
                if (string.IsNullOrWhiteSpace(mc) || string.IsNullOrWhiteSpace(dl.DealerCode)) continue;

                var key = (dl.DealerCode.Trim().ToUpperInvariant(), mc.Trim().ToUpperInvariant());
                saleCounts[key] = saleCounts.GetValueOrDefault(key) + 1m;
            }

            // Kết xuất bảng phẳng & bảng pivot đại lý x model (giống FrmRptStockAndSalesDealer.cs:232-362)
            var flatRows = new List<object>();
            var pivotRows = new List<object>();
            foreach (var dl in dealers)
            {
                var dCode = dl.DealerCode.Trim().ToUpperInvariant();
                var modelCells = new Dictionary<string, object>();
                double tongTotal = 0;
                double tongAvg = 0;

                foreach (var md in activeModels)
                {
                    var mCode = md.ModelCode.Trim().ToUpperInvariant();
                    var key = (dCode, mCode);
                    var qtyTonKho = (double)stockCounts.GetValueOrDefault(key);
                    var qtySaleTotal = (double)saleCounts.GetValueOrDefault(key);
                    var qtySaleAvg = Math.Ceiling(Math.Round(qtySaleTotal / months, 0, MidpointRounding.AwayFromZero));
                    var tiLe = qtySaleAvg == 0 ? 0.0 : Math.Round(qtyTonKho / qtySaleAvg, 1, MidpointRounding.AwayFromZero);

                    tongTotal += qtyTonKho;
                    tongAvg += qtySaleAvg;

                    modelCells[md.ModelCode] = new
                    {
                        modelCode = md.ModelCode,
                        modelName = md.ModelName ?? md.ModelCode,
                        qtyTonKho,
                        qtySaleTotal,
                        qtySaleAvg,
                        tiLe
                    };

                    flatRows.Add(new
                    {
                        dealerCode = dl.DealerCode,
                        dealerName = dl.DealerName,
                        modelCode = md.ModelCode,
                        modelName = md.ModelName ?? md.ModelCode,
                        qtyTonKho,
                        qtySaleTotal,
                        qtySaleAvg,
                        tiLe
                    });
                }

                var tongAvgCeil = Math.Ceiling(tongAvg);
                var tongTiLe = tongAvgCeil == 0 ? 0.0 : Math.Round(tongTotal / tongAvgCeil, 1, MidpointRounding.AwayFromZero);
                pivotRows.Add(new
                {
                    dealerCode = dl.DealerCode,
                    dealerName = dl.DealerName,
                    models = modelCells,
                    tongTotal,
                    tongAvg = tongAvgCeil,
                    tongTiLe
                });
            }

            return Results.Ok(new
            {
                sourceMethod = isWh
                    ? "RptStockAndSalesDealer_WH (BizHTC.Report.cs:25780)"
                    : "RptStockAndSalesDealer_Main (BizHTC.Report.cs:25659 & RptSQLQuery.cs:6583)",
                checkWH = isWh,
                statuses = statusList,
                qtyMonth = months,
                saleRangeFrom = saleFrom.ToString("yyyy-MM-dd"),
                saleRangeTo = saleTo.ToString("yyyy-MM-dd"),
                models = activeModels.Select(m => new { m.ModelCode, modelName = m.ModelName ?? m.ModelCode }).ToList(),
                dealerCount = pivotRows.Count,
                pivotRows,
                flatRows
            });
        }).RequireAuthorization();

        // =========================================================================
        // W4-3: BÁO CÁO GHI NHẬN DOANH THU (THEO KTV) — FrmReportRevenueRecord.cs
        // Nguồn LIVE: BizCarSv.Service.Report.cs:6035 (Ser_RO_ReportResult_Revenue_ByEngineer)
        // =========================================================================

        app.MapGet("/api/mod/reports/revenue-by-engineer", async (
            AppDbContext db, ITenantContext t, ClaimsPrincipal user,
            DateTime? paidFrom,
            DateTime? paidTo,
            DateTime? checkInFrom,
            DateTime? checkInTo,
            string? dealerCode,
            string? userDealerCode) =>
        {
            if (paidFrom.HasValue && paidTo.HasValue && paidTo.Value.Date < paidFrom.Value.Date)
                return Results.BadRequest(new
                {
                    error = "ErrCarSv.Ser_RO_ReportResult_Revenue_ByEngineer",
                    message = "Ngày thanh toán đến không được nhỏ hơn ngày thanh toán từ!"
                });

            if (checkInFrom.HasValue && checkInTo.HasValue && checkInTo.Value.Date < checkInFrom.Value.Date)
                return Results.BadRequest(new
                {
                    error = "ErrCarSv.Ser_RO_ReportResult_Revenue_ByEngineer",
                    message = "Ngày vào xưởng đến không được nhỏ hơn ngày vào xưởng từ!"
                });

            var (isHtc, effUserDealer) = ResolveDealerScope(user, userDealerCode);
            var reqDealer = Clean(dealerCode);
            if (GuardDealerScope(isHtc, effUserDealer, reqDealer, "ErrCarSv") is { } denied)
                return denied;

            var effDealer = (!isHtc && effUserDealer is not null) ? effUserDealer : reqDealer;
            var (pStart, pEnd) = NormalizeDateRange(paidFrom, paidTo);
            var (cStart, cEnd) = NormalizeDateRange(checkInFrom, checkInTo);

            var ros = await db.RepairOrders
                .Where(ro => ro.OrgId == t.OrgId && (ro.Status == "FNS" || ro.Status == "PAID"))
                .AsNoTracking().ToListAsync();

            var filteredRos = ros.Where(ro =>
            {
                if (effDealer is not null && !string.Equals(Clean(ro.DealerCode), effDealer, StringComparison.OrdinalIgnoreCase))
                    return false;
                if (cStart.HasValue && (!ro.CheckInDate.HasValue || ro.CheckInDate.Value < cStart.Value))
                    return false;
                if (cEnd.HasValue && (!ro.CheckInDate.HasValue || ro.CheckInDate.Value > cEnd.Value))
                    return false;
                if (pStart.HasValue && (!ro.PaidCreatedDate.HasValue || ro.PaidCreatedDate.Value < pStart.Value))
                    return false;
                if (pEnd.HasValue && (!ro.PaidCreatedDate.HasValue || ro.PaidCreatedDate.Value > pEnd.Value))
                    return false;
                return true;
            }).ToList();

            var roIds = filteredRos.Select(r => r.Id).ToHashSet();
            var svcItems = await db.RoServiceItems.Where(s => s.OrgId == t.OrgId && roIds.Contains(s.RoId)).AsNoTracking().ToListAsync();
            var svcItemIds = svcItems.Select(s => s.Id).ToHashSet();
            var itemEngs = await db.RoServiceItemEngineers.Where(e => e.OrgId == t.OrgId && svcItemIds.Contains(e.RoServiceItemId)).AsNoTracking().ToListAsync();
            var engs = await db.ServiceEngineers.Where(e => e.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var svcMsts = await db.ServiceItemMsts.Where(m => m.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var customers = await db.ServiceCustomers.Where(c => c.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var cars = await db.ServiceCars.Where(c => c.OrgId == t.OrgId).AsNoTracking().ToListAsync();

            var engByNo = engs.Where(e => !string.IsNullOrWhiteSpace(e.EngineerNo))
                .GroupBy(e => e.EngineerNo.Trim(), StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First().EngineerName, StringComparer.OrdinalIgnoreCase);
            var svcNameByCode = svcMsts.GroupBy(m => m.SerCode, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First().SerName ?? g.Key, StringComparer.OrdinalIgnoreCase);
            var cusByCode = customers.GroupBy(c => c.CusCode, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
            var carByKey = cars.Where(c => !string.IsNullOrWhiteSpace(c.CarID))
                .GroupBy(c => c.CarID!.Trim(), StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
            var engByItemId = itemEngs.GroupBy(e => e.RoServiceItemId).ToDictionary(g => g.Key, g => g.ToList());
            var roById = filteredRos.ToDictionary(r => r.Id);

            var rows = new List<object>();
            int idx = 0;
            foreach (var sri in svcItems.OrderByDescending(x => x.RoId).ThenBy(x => x.Id))
            {
                if (!roById.TryGetValue(sri.RoId, out var ro)) continue;

                // Lấy danh sách KTV từ Ser_ROServiceItemsEngineer; fallback sang cột Engineer trên item nếu chưa tách bảng con
                var engNames = new List<string>();
                if (engByItemId.TryGetValue(sri.Id, out var links) && links.Count > 0)
                {
                    foreach (var lk in links)
                    {
                        var nm = engByNo.TryGetValue(lk.EngineerNo.Trim(), out var en) ? en : lk.EngineerNo;
                        if (!string.IsNullOrWhiteSpace(nm)) engNames.Add(nm.Trim());
                    }
                }
                else if (!string.IsNullOrWhiteSpace(sri.Engineer))
                {
                    engNames.Add(sri.Engineer.Trim());
                }

                // Form nguồn FrmReportRevenueRecord.cs:97-106 lọc bỏ các dòng không có KTV (ENGINEERNAME rỗng)
                if (engNames.Count == 0) continue;

                var cusName = ro.CusName ?? "";
                if (!string.IsNullOrWhiteSpace(ro.CusID) && cusByCode.TryGetValue(ro.CusID.Trim(), out var cus))
                    cusName = cus.CusName;
                var plateNo = ro.LicensePlate;
                if (!string.IsNullOrWhiteSpace(ro.CarID) && carByKey.TryGetValue(ro.CarID.Trim(), out var car) && !string.IsNullOrWhiteSpace(car.PlateNo))
                    plateNo = car.PlateNo;

                var serName = Clean(sri.SerName) ?? (svcNameByCode.TryGetValue(sri.SerCode, out var sn) ? sn : sri.SerCode);
                var priceAfterVat = Math.Round(sri.Price * sri.Factor * (1m + sri.Vat * 0.01m), 2, MidpointRounding.AwayFromZero);
                var roNoDisplay = ro.RONo.StartsWith("LS-", StringComparison.OrdinalIgnoreCase) ? ro.RONo : "LS-" + ro.RONo;

                foreach (var engName in engNames.Distinct(StringComparer.OrdinalIgnoreCase))
                {
                    idx++;
                    rows.Add(new
                    {
                        index = idx,
                        dealerCode = ro.DealerCode ?? "",
                        roNo = roNoDisplay,
                        plateNo,
                        cusName,
                        cusRequest = ro.CusRequest ?? "",
                        checkInDate = ro.CheckInDate?.ToString("yyyy-MM-dd HH:mm:ss"),
                        paidCreatedDate = ro.PaidCreatedDate?.ToString("yyyy-MM-dd HH:mm:ss"),
                        actualDeliveryDate = ro.ActualDeliveryDate?.ToString("yyyy-MM-dd HH:mm:ss"),
                        serCode = sri.SerCode,
                        serName,
                        price = sri.Price,
                        factor = sri.Factor,
                        vat = sri.Vat,
                        priceAfterVAT = priceAfterVat,
                        engineerName = engName
                    });
                }
            }

            return Results.Ok(new
            {
                sourceMethod = "Ser_RO_ReportResult_Revenue_ByEngineer (BizCarSv.Service.Report.cs:6035)",
                count = rows.Count,
                items = rows
            });
        }).RequireAuthorization();

        // =========================================================================
        // W4-4: BÁO CÁO DOANH THU LỆNH SỬA CHỮA — FrmReportRORevenue.cs
        // Nguồn LIVE: BizCarSv.Service.Report.cs:1316 (Ser_RO_ReportResult_Revenue) & BizCarSv.WH.cs:10124 (_WH)
        // =========================================================================

        app.MapGet("/api/mod/reports/ro-revenue", async (
            AppDbContext db, ITenantContext t, ClaimsPrincipal user,
            DateTime? paidFrom,
            DateTime? paidTo,
            DateTime? checkInFrom,
            DateTime? checkInTo,
            string? dealerCode,
            bool? checkWH,
            string? userDealerCode) =>
        {
            var isWh = checkWH == true;
            var errCode = isWh ? "ErrCarSv_WH.Ser_RO_ReportResult_Revenue_WH" : "ErrCarSv.Ser_RO_ReportResult_Revenue";

            if (paidFrom.HasValue && paidTo.HasValue && paidTo.Value.Date < paidFrom.Value.Date)
                return Results.BadRequest(new { error = errCode, message = "Ngày thanh toán đến không được nhỏ hơn từ ngày!" });
            if (checkInFrom.HasValue && checkInTo.HasValue && checkInTo.Value.Date < checkInFrom.Value.Date)
                return Results.BadRequest(new { error = errCode, message = "Ngày vào xưởng đến không được nhỏ hơn từ ngày!" });

            var (isHtc, effUserDealer) = ResolveDealerScope(user, userDealerCode);
            var reqDealer = Clean(dealerCode);
            if (GuardDealerScope(isHtc, effUserDealer, reqDealer, "ErrCarSv") is { } denied)
                return denied;

            var effDealer = (!isHtc && effUserDealer is not null) ? effUserDealer : reqDealer;
            var (pStart, pEnd) = NormalizeDateRange(paidFrom, paidTo);
            var (cStart, cEnd) = NormalizeDateRange(checkInFrom, checkInTo);

            var ros = await db.RepairOrders
                .Where(ro => ro.OrgId == t.OrgId && (ro.Status == "FNS" || ro.Status == "PAID"))
                .AsNoTracking().ToListAsync();
            var filteredRos = ros.Where(ro =>
            {
                if (effDealer is not null && !string.Equals(Clean(ro.DealerCode), effDealer, StringComparison.OrdinalIgnoreCase))
                    return false;
                if (cStart.HasValue && (!ro.CheckInDate.HasValue || ro.CheckInDate.Value < cStart.Value))
                    return false;
                if (cEnd.HasValue && (!ro.CheckInDate.HasValue || ro.CheckInDate.Value > cEnd.Value))
                    return false;
                if (pStart.HasValue && (!ro.PaidCreatedDate.HasValue || ro.PaidCreatedDate.Value < pStart.Value))
                    return false;
                if (pEnd.HasValue && (!ro.PaidCreatedDate.HasValue || ro.PaidCreatedDate.Value > pEnd.Value))
                    return false;
                return true;
            }).OrderByDescending(r => r.PaidCreatedDate ?? r.CheckInDate ?? r.CreatedAt).ToList();

            var roIds = filteredRos.Select(r => r.Id).ToHashSet();
            var svcItems = await db.RoServiceItems.Where(s => s.OrgId == t.OrgId && roIds.Contains(s.RoId)).AsNoTracking().ToListAsync();
            var roParts = await db.RoPartItems.Where(p => p.OrgId == t.OrgId && roIds.Contains(p.RoId)).AsNoTracking().ToListAsync();
            var stockOutOrders = await db.SerStockOutOrders.Where(o => o.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var stockOuts = await db.ServiceStockOuts.Where(o => o.OrgId == t.OrgId && o.Status == "3").AsNoTracking().ToListAsync();
            var stockOutLines = await db.ServiceStockOutLines.Where(l => l.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var stockInLines = await db.ServiceStockInLines.Where(l => l.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var partInstances = await db.PartInstances.Where(pi => pi.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var mccParams = await db.MstParams.Where(p => p.OrgId == t.OrgId && p.ParamCode == "MCC" && p.ParamType == "MCC").AsNoTracking().ToListAsync();
            var customers = await db.ServiceCustomers.Where(c => c.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var cars = await db.ServiceCars.Where(c => c.OrgId == t.OrgId).AsNoTracking().ToListAsync();

            var cusByCode = customers.GroupBy(c => c.CusCode, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
            var carById = cars.Where(c => !string.IsNullOrWhiteSpace(c.CarID)).GroupBy(c => c.CarID!.Trim(), StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
            var svcByRo = svcItems.GroupBy(s => s.RoId).ToDictionary(g => g.Key, g => g.ToList());
            var roPartByRo = roParts.GroupBy(p => p.RoId).ToDictionary(g => g.Key, g => g.ToList());
            var soOrderByRoNo = stockOutOrders.Where(o => !string.IsNullOrWhiteSpace(o.RONo))
                .GroupBy(o => o.RONo!.Trim(), StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.ToList(), StringComparer.OrdinalIgnoreCase);
            var soById = stockOuts.ToDictionary(o => o.Id);
            var mccByDealer = mccParams.GroupBy(p => p.DealerCode, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => (g.First().ParamValue ?? "").Trim().ToUpperInvariant(), StringComparer.OrdinalIgnoreCase);

            var rows = new List<object>();
            decimal totalSerPrice = 0, totalPartOut = 0, totalPartIn = 0, totalProfit = 0;

            for (int i = 0; i < filteredRos.Count; i++)
            {
                var ro = filteredRos[i];
                var dCode = Clean(ro.DealerCode) ?? "";
                var isFifo = !mccByDealer.TryGetValue(dCode, out var mccVal) || mccVal == "FIFO";

                var serPrice = svcByRo.TryGetValue(ro.Id, out var sList)
                    ? sList.Sum(s => s.Price * s.Factor * (1m + s.Vat * 0.01m))
                    : 0m;

                decimal partOut = 0m;
                decimal partIn = 0m;
                var roPartList = roPartByRo.TryGetValue(ro.Id, out var rpList) ? rpList : new List<RoPartItem>();

                if (soOrderByRoNo.TryGetValue(ro.RONo.Trim(), out var sooList) && sooList.Count > 0)
                {
                    var sooNos = sooList.Select(o => o.StockOutOrderNo).ToHashSet(StringComparer.OrdinalIgnoreCase);
                    var matchingLines = stockOutLines.Where(l =>
                        !string.IsNullOrWhiteSpace(l.StockOutOrderNo) && sooNos.Contains(l.StockOutOrderNo.Trim())
                        && soById.ContainsKey(l.ServiceStockOutId)).ToList();

                    if (matchingLines.Count > 0)
                    {
                        var usedInstIds = new HashSet<long>();
                        foreach (var ln in matchingLines)
                        {
                            var factor = roPartList.FirstOrDefault(p => string.Equals(p.PartCode, ln.PartCode, StringComparison.OrdinalIgnoreCase))?.Factor ?? 1m;
                            partOut += ln.Price * ln.Quantity * factor * (1m + ln.Vat * 0.01m);

                            if (isFifo)
                            {
                                var lnLoc = Clean(ln.ActualLocationID);
                                var matchingInsts = partInstances.Where(pi =>
                                    !usedInstIds.Contains(pi.Id)
                                    && pi.StockOutId == ln.ServiceStockOutId
                                    && string.Equals(pi.PartCode, ln.PartCode, StringComparison.OrdinalIgnoreCase)
                                    && (lnLoc is null || string.IsNullOrWhiteSpace(pi.LocationID) || string.Equals(pi.LocationID.Trim(), lnLoc, StringComparison.OrdinalIgnoreCase))).ToList();
                                if (matchingInsts.Count == 0 && lnLoc is not null)
                                {
                                    matchingInsts = partInstances.Where(pi =>
                                        !usedInstIds.Contains(pi.Id)
                                        && pi.StockOutId == ln.ServiceStockOutId
                                        && string.Equals(pi.PartCode, ln.PartCode, StringComparison.OrdinalIgnoreCase)).ToList();
                                }
                                foreach (var inst in matchingInsts)
                                {
                                    usedInstIds.Add(inst.Id);
                                    var inLn = inst.StockInId.HasValue
                                        ? stockInLines.FirstOrDefault(si => si.ServiceStockInId == inst.StockInId.Value
                                            && string.Equals(si.PartCode, ln.PartCode, StringComparison.OrdinalIgnoreCase))
                                        : null;
                                    var unitCost = inLn?.Price ?? inst.SIPrice ?? 0m;
                                    var inVat = inLn?.Vat ?? inst.SIVAT ?? 0m;
                                    partIn += unitCost * inst.Quantity * (1m + inVat * 0.01m);
                                }
                            }
                        }
                    }
                    else
                    {
                        partOut = roPartList.Sum(p => p.UnitPrice * p.NeedQty * p.Factor * (1m + p.Vat * 0.01m));
                    }
                }
                else
                {
                    // Fallback khi RO chốt/thu tiền dùng trực tiếp RoPartItems
                    partOut = roPartList.Sum(p => p.UnitPrice * p.NeedQty * p.Factor * (1m + p.Vat * 0.01m));
                }

                const decimal sumCost = 0m;
                serPrice = Math.Round(serPrice, 2, MidpointRounding.AwayFromZero);
                partOut = Math.Round(partOut, 2, MidpointRounding.AwayFromZero);
                partIn = Math.Round(partIn, 2, MidpointRounding.AwayFromZero);
                var profit = Math.Round(serPrice + partOut - partIn - sumCost, 2, MidpointRounding.AwayFromZero);

                totalSerPrice += serPrice;
                totalPartOut += partOut;
                totalPartIn += partIn;
                totalProfit += profit;

                ServiceCustomer? cus = null;
                if (!string.IsNullOrWhiteSpace(ro.CusID)) cusByCode.TryGetValue(ro.CusID.Trim(), out cus);
                ServiceCar? car = null;
                if (!string.IsNullOrWhiteSpace(ro.CarID)) carById.TryGetValue(ro.CarID.Trim(), out car);

                rows.Add(new
                {
                    index = i + 1,
                    dealerCode = dCode,
                    roNo = ro.RONo.StartsWith("LS-", StringComparison.OrdinalIgnoreCase) ? ro.RONo : "LS-" + ro.RONo,
                    plateNo = Clean(car?.PlateNo) ?? ro.LicensePlate,
                    tradeMarkCode = ro.TradeMarkCode ?? car?.TradeMark ?? "",
                    checkInDate = ro.CheckInDate?.ToString("yyyy-MM-dd HH:mm:ss"),
                    phoneNo = Clean(cus?.Tel) ?? Clean(cus?.Mobile) ?? ro.CusTel ?? ro.CusMobile ?? "",
                    cusName = cus?.CusName ?? ro.CusName ?? "",
                    actualDeliveryDate = ro.ActualDeliveryDate?.ToString("yyyy-MM-dd HH:mm:ss"),
                    paidCreatedDate = ro.PaidCreatedDate?.ToString("yyyy-MM-dd HH:mm:ss"),
                    serPrice,
                    partOut,
                    partIn,
                    sumCost,
                    profit
                });
            }

            return Results.Ok(new
            {
                sourceMethod = isWh
                    ? "Ser_RO_ReportResult_Revenue_WH (BizCarSv.WH.cs:10124)"
                    : "Ser_RO_ReportResult_Revenue (BizCarSv.Service.Report.cs:1316)",
                checkWH = isWh,
                count = rows.Count,
                summary = new { totalSerPrice, totalPartOut, totalPartIn, totalSumCost = 0m, totalProfit },
                items = rows
            });
        }).RequireAuthorization();

        // =========================================================================
        // W4-5: THỐNG KÊ PHỤ TÙNG THEO LỆNH SỬA CHỮA — FrmReportROStatistic_Part.cs
        // Nguồn LIVE: BizCarSv.Service.Report.cs:842 (Ser_RO_Statistic_Part)
        // =========================================================================

        app.MapGet("/api/mod/reports/ro-statistic-part", async (
            AppDbContext db, ITenantContext t, ClaimsPrincipal user,
            DateTime? fromDate,
            DateTime? toDate,
            string? dealerCode,
            string? userDealerCode) =>
        {
            if (fromDate.HasValue && toDate.HasValue && toDate.Value.Date < fromDate.Value.Date)
                return Results.BadRequest(new
                {
                    error = "ErrCarSv.Ser_RO_Statistic_Part",
                    message = "Ngày xem báo cáo không hợp lệ"
                });

            var (isHtc, effUserDealer) = ResolveDealerScope(user, userDealerCode);
            var reqDealer = Clean(dealerCode);
            if (GuardDealerScope(isHtc, effUserDealer, reqDealer, "ErrCarSv") is { } denied)
                return denied;

            var effDealer = (!isHtc && effUserDealer is not null) ? effUserDealer : reqDealer;
            var (dtStart, dtEnd) = NormalizeDateRange(fromDate, toDate);

            var ros = await db.RepairOrders.Where(r => r.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var filteredRos = ros.Where(ro =>
            {
                if (effDealer is not null && !string.Equals(Clean(ro.DealerCode), effDealer, StringComparison.OrdinalIgnoreCase))
                    return false;
                if (dtStart.HasValue && (!ro.CheckInDate.HasValue || ro.CheckInDate.Value < dtStart.Value))
                    return false;
                if (dtEnd.HasValue && (!ro.CheckInDate.HasValue || ro.CheckInDate.Value > dtEnd.Value))
                    return false;
                return true;
            }).OrderBy(r => r.RONo).ToList();

            var roById = filteredRos.ToDictionary(r => r.Id);
            var roIds = roById.Keys.ToHashSet();
            var roParts = await db.RoPartItems.Where(p => p.OrgId == t.OrgId && roIds.Contains(p.RoId)).AsNoTracking().ToListAsync();
            var parts = await db.ServiceParts.Where(p => p.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var customers = await db.ServiceCustomers.Where(c => c.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var cars = await db.ServiceCars.Where(c => c.OrgId == t.OrgId).AsNoTracking().ToListAsync();

            var partByCode = parts.GroupBy(p => p.PartCode, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
            var cusByCode = customers.GroupBy(c => c.CusCode, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
            var carById = cars.Where(c => !string.IsNullOrWhiteSpace(c.CarID))
                .GroupBy(c => c.CarID!.Trim(), StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

            var rows = new List<object>();
            decimal totalFactor = 0, totalVat = 0, totalAmount = 0;
            int idx = 0;

            foreach (var ro in filteredRos)
            {
                var items = roParts.Where(p => p.RoId == ro.Id).OrderBy(p => p.Id).ToList();
                if (items.Count == 0) continue;

                ServiceCustomer? cus = null;
                if (!string.IsNullOrWhiteSpace(ro.CusID)) cusByCode.TryGetValue(ro.CusID.Trim(), out cus);
                ServiceCar? car = null;
                if (!string.IsNullOrWhiteSpace(ro.CarID)) carById.TryGetValue(ro.CarID.Trim(), out car);

                foreach (var item in items)
                {
                    idx++;
                    partByCode.TryGetValue(item.PartCode, out var mst);
                    var amt = Math.Round(item.Factor * item.UnitPrice * item.NeedQty * (1m + item.Vat * 0.01m), 2, MidpointRounding.AwayFromZero);
                    totalFactor += item.Factor;
                    totalVat += item.Vat;
                    totalAmount += amt;

                    rows.Add(new
                    {
                        index = idx,
                        roId = ro.Id,
                        roNo = ro.RONo.StartsWith("LS-", StringComparison.OrdinalIgnoreCase) ? ro.RONo : "LS-" + ro.RONo,
                        checkInDate = ro.CheckInDate?.ToString("yyyy-MM-dd HH:mm:ss"),
                        partId = mst?.PartID ?? item.PartCode,
                        partCode = item.PartCode,
                        vieName = mst?.PartName ?? item.PartName ?? "",
                        factor = item.Factor,
                        quantity = item.NeedQty,
                        price = item.UnitPrice,
                        vat = item.Vat,
                        plateNo = Clean(car?.PlateNo) ?? ro.LicensePlate,
                        cusName = cus?.CusName ?? ro.CusName ?? "",
                        amount = amt
                    });
                }
            }

            return Results.Ok(new
            {
                sourceMethod = "Ser_RO_Statistic_Part (BizCarSv.Service.Report.cs:842)",
                count = rows.Count,
                summary = new { totalFactor, totalVat, totalAmount },
                items = rows
            });
        }).RequireAuthorization();

        // =========================================================================
        // W4-6: BÁO CÁO THỐNG KÊ KHÁCH ĐÃ SỬA CHỮA (ONLY HTC) — FrmReportCountCus_OnlyHTC.cs
        // Nguồn LIVE: BizCarSv.Customer.cs:16503 (Ser_Count_Customer_OnlyHTC) & BizCarSv.WH.cs:15694 (_WH)
        // =========================================================================

        app.MapGet("/api/mod/reports/count-cus-only-htc", async (
            AppDbContext db, ITenantContext t, ClaimsPrincipal user,
            string? dealerCode,
            DateTime? fromDate,
            DateTime? toDate,
            string? vin,
            string? plateNo,
            string? model,
            bool? checkWH,
            string? userDealerCode) =>
        {
            var isWh = checkWH == true;
            var errCode = isWh ? "ErrCarSv_WH.Ser_Count_Customer_OnlyHTC_WH" : "ErrCarSv.Ser_Count_Customer_OnlyHTC";

            var (isHtc, effUserDealer) = ResolveDealerScope(user, userDealerCode);
            var reqDealer = Clean(dealerCode);
            if (GuardDealerScope(isHtc, effUserDealer, reqDealer, "ErrCarSv") is { } denied)
                return denied;

            var effDealer = (!isHtc && effUserDealer is not null) ? effUserDealer : reqDealer;
            if (string.IsNullOrWhiteSpace(effDealer))
                return Results.BadRequest(new { error = errCode, message = "Phải chọn đại lý" });

            if (fromDate.HasValue && toDate.HasValue && toDate.Value.Date < fromDate.Value.Date)
                return Results.BadRequest(new { error = errCode, message = "Thời gian xem báo cáo không hợp lệ!" });

            var (dtStart, dtEnd) = NormalizeDateRange(fromDate, toDate);
            var vinFilter = Clean(vin);
            var plateFilter = Clean(plateNo);
            var modelFilter = Clean(model);

            var cars = await db.ServiceCars.Where(c => c.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var ros = await db.RepairOrders.Where(r => r.OrgId == t.OrgId && (r.Status == "PAID" || r.Status == "FNS")).AsNoTracking().ToListAsync();
            var customers = await db.ServiceCustomers.Where(c => c.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var models = await db.ServiceModels.Where(m => m.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var tradeMarks = await db.ServiceTradeMarks.Where(tm => tm.OrgId == t.OrgId).AsNoTracking().ToListAsync();

            var carById = cars.Where(c => !string.IsNullOrWhiteSpace(c.CarID))
                .GroupBy(c => $"{Clean(c.DealerCode)}|{c.CarID!.Trim()}", StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
            var carByVin = cars.Where(c => !string.IsNullOrWhiteSpace(c.FrameNo))
                .GroupBy(c => c.FrameNo.Trim(), StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
            var cusByCode = customers.GroupBy(c => c.CusCode, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
            var tmMap = tradeMarks.GroupBy(x => x.TradeMarkCode, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First().TradeMarkName ?? g.Key, StringComparer.OrdinalIgnoreCase);
            var mdlMap = models.GroupBy(x => x.ModelCode, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First().ModelName ?? g.Key, StringComparer.OrdinalIgnoreCase);

            var rows = new List<object>();
            int idx = 0;

            foreach (var ro in ros.OrderBy(r => r.CusName ?? ""))
            {
                if (!string.Equals(Clean(ro.DealerCode), effDealer, StringComparison.OrdinalIgnoreCase)) continue;
                if (dtStart.HasValue && (!ro.CheckInDate.HasValue || ro.CheckInDate.Value < dtStart.Value)) continue;
                if (dtEnd.HasValue && (!ro.CheckInDate.HasValue || ro.CheckInDate.Value > dtEnd.Value)) continue;

                ServiceCar? car = null;
                if (!string.IsNullOrWhiteSpace(ro.CarID)) carById.TryGetValue($"{effDealer}|{ro.CarID.Trim()}", out car);
                if (car is null && !string.IsNullOrWhiteSpace(ro.Vin)) carByVin.TryGetValue(ro.Vin.Trim(), out car);

                ServiceCustomer? cus = null;
                if (!string.IsNullOrWhiteSpace(ro.CusID)) cusByCode.TryGetValue(ro.CusID.Trim(), out cus);

                var frameNo = Clean(car?.FrameNo) ?? Clean(ro.Vin) ?? "";
                var plateClean = StripSpaces(Clean(car?.PlateNo) ?? ro.LicensePlate);
                var tmCode = Clean(car?.TradeMark) ?? Clean(ro.TradeMarkCode) ?? "";
                var tmName = tmCode.Length > 0 && tmMap.TryGetValue(tmCode, out var tmn) ? tmn : tmCode;
                var mdlCode = Clean(car?.ModelCode) ?? Clean(ro.ModelID) ?? "";
                var mdlName = mdlCode.Length > 0 && mdlMap.TryGetValue(mdlCode, out var mdn) ? mdn : mdlCode;
                var tmModel = !string.IsNullOrWhiteSpace(ro.TrademarkNameModel)
                    ? ro.TrademarkNameModel!
                    : (string.IsNullOrWhiteSpace(tmName) ? mdlName : $"{tmName} - {mdlName}".Trim(' ', '-'));

                if (vinFilter is not null && !frameNo.Contains(vinFilter, StringComparison.OrdinalIgnoreCase)) continue;
                if (plateFilter is not null && !plateClean.Contains(StripSpaces(plateFilter), StringComparison.OrdinalIgnoreCase)) continue;
                if (modelFilter is not null && !tmModel.Contains(modelFilter, StringComparison.OrdinalIgnoreCase)) continue;

                idx++;
                var phone = StripSpaces(Clean(cus?.Tel) ?? Clean(cus?.Mobile) ?? ro.CusTel ?? ro.CusMobile);
                rows.Add(new
                {
                    index = idx,
                    cusId = ro.CusID ?? cus?.CusCode ?? "",
                    cusName = cus?.CusName ?? ro.CusName ?? "",
                    address = Clean(ro.CusAddress) ?? Clean(cus?.Address) ?? "",
                    phone,
                    carId = car?.CarID ?? ro.CarID ?? "",
                    plateNo = plateClean,
                    frameNo,
                    tradeMarkName = tmName,
                    tradeMarkNameModel = tmModel,
                    roNo = ro.RONo.StartsWith("LS-", StringComparison.OrdinalIgnoreCase) ? ro.RONo : "LS-" + ro.RONo,
                    checkInDate = ro.CheckInDate?.ToString("yyyy-MM-dd HH:mm:ss"),
                    cusRequest = ro.CusRequest ?? "",
                    finishedDate = ro.FinishedDate?.ToString("yyyy-MM-dd HH:mm:ss"),
                    ghiChu = ro.CarStatus ?? ""
                });
            }

            return Results.Ok(new
            {
                sourceMethod = isWh
                    ? "Ser_Count_Customer_OnlyHTC_WH (BizCarSv.WH.cs:15694)"
                    : "Ser_Count_Customer_OnlyHTC (BizCarSv.Customer.cs:16503)",
                checkWH = isWh,
                dealerCode = effDealer,
                count = rows.Count,
                items = rows
            });
        }).RequireAuthorization();

        // =========================================================================
        // W4-7: DANH SÁCH KHÁCH HÀNG GỬI HTC — FrmReportCountCus_ToHTC.cs
        // Nguồn LIVE: BizCarSv.Customer.cs:15564 (Ser_Count_Customer_ToHTC) & BizCarSv.WH.cs:7690 (_WH)
        // =========================================================================

        app.MapGet("/api/mod/reports/count-cus-to-htc", async (
            AppDbContext db, ITenantContext t, ClaimsPrincipal user,
            DateTime? fromDate,
            DateTime? toDate,
            bool? isHyundai,
            string? dealerCode,
            bool? checkWH,
            string? userDealerCode) =>
        {
            var isWh = checkWH == true;
            var errCode = isWh ? "ErrCarSv_WH.Ser_Count_Customer_ToHTC_WH" : "ErrCarSv.Ser_Count_Customer_ToHTC";

            if (fromDate.HasValue && toDate.HasValue && toDate.Value.Date < fromDate.Value.Date)
                return Results.BadRequest(new { error = errCode, message = "Thời gian xem báo cáo không hợp lệ!" });

            var (isHtc, effUserDealer) = ResolveDealerScope(user, userDealerCode);
            var reqDealer = Clean(dealerCode);
            if (GuardDealerScope(isHtc, effUserDealer, reqDealer, "ErrCarSv") is { } denied)
                return denied;

            var effDealer = (!isHtc && effUserDealer is not null) ? effUserDealer : reqDealer;
            var (dtStart, dtEnd) = NormalizeDateRange(fromDate, toDate);
            var onlyHyundai = isHyundai == true;

            var cars = await db.ServiceCars.Where(c => c.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var ros = await db.RepairOrders.Where(r => r.OrgId == t.OrgId && (r.Status == "PAID" || r.Status == "FNS")).AsNoTracking().ToListAsync();
            var customers = await db.ServiceCustomers.Where(c => c.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var models = await db.ServiceModels.Where(m => m.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var tradeMarks = await db.ServiceTradeMarks.Where(tm => tm.OrgId == t.OrgId).AsNoTracking().ToListAsync();

            var carById = cars.Where(c => !string.IsNullOrWhiteSpace(c.CarID))
                .GroupBy(c => c.CarID!.Trim(), StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
            var carByVin = cars.Where(c => !string.IsNullOrWhiteSpace(c.FrameNo))
                .GroupBy(c => c.FrameNo.Trim(), StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
            var cusByCode = customers.GroupBy(c => c.CusCode, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
            var tmMap = tradeMarks.GroupBy(x => x.TradeMarkCode, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First().TradeMarkName ?? g.Key, StringComparer.OrdinalIgnoreCase);
            var mdlMap = models.GroupBy(x => x.ModelCode, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First().ModelName ?? g.Key, StringComparer.OrdinalIgnoreCase);

            var rows = new List<object>();
            int idx = 0;

            foreach (var ro in ros.OrderBy(r => r.CusName ?? ""))
            {
                if (effDealer is not null && !string.Equals(Clean(ro.DealerCode), effDealer, StringComparison.OrdinalIgnoreCase)) continue;
                if (dtStart.HasValue && (!ro.CheckInDate.HasValue || ro.CheckInDate.Value < dtStart.Value)) continue;
                if (dtEnd.HasValue && (!ro.CheckInDate.HasValue || ro.CheckInDate.Value > dtEnd.Value)) continue;

                ServiceCar? car = null;
                if (!string.IsNullOrWhiteSpace(ro.CarID)) carById.TryGetValue(ro.CarID.Trim(), out car);
                if (car is null && !string.IsNullOrWhiteSpace(ro.Vin)) carByVin.TryGetValue(ro.Vin.Trim(), out car);

                var tmCode = Clean(car?.TradeMark) ?? Clean(ro.TradeMarkCode) ?? "";
                if (onlyHyundai && !string.Equals(tmCode, "HYUNDAI", StringComparison.OrdinalIgnoreCase)) continue;

                ServiceCustomer? cus = null;
                if (!string.IsNullOrWhiteSpace(ro.CusID)) cusByCode.TryGetValue(ro.CusID.Trim(), out cus);

                var tmName = tmCode.Length > 0 && tmMap.TryGetValue(tmCode, out var tmn) ? tmn : tmCode;
                var mdlCode = Clean(car?.ModelCode) ?? Clean(ro.ModelID) ?? "";
                var mdlName = mdlCode.Length > 0 && mdlMap.TryGetValue(mdlCode, out var mdn) ? mdn : mdlCode;
                var tmModel = !string.IsNullOrWhiteSpace(ro.TrademarkNameModel)
                    ? ro.TrademarkNameModel!
                    : (string.IsNullOrWhiteSpace(tmName) ? mdlName : $"{tmName} - {mdlName}".Trim(' ', '-'));

                idx++;
                rows.Add(new
                {
                    index = idx,
                    dealerCode = ro.DealerCode ?? "",
                    cusId = ro.CusID ?? cus?.CusCode ?? "",
                    cusName = cus?.CusName ?? ro.CusName ?? "",
                    address = Clean(ro.CusAddress) ?? Clean(cus?.Address) ?? "",
                    phone = Clean(cus?.Tel) ?? Clean(cus?.Mobile) ?? ro.CusTel ?? ro.CusMobile ?? "",
                    carId = car?.CarID ?? ro.CarID ?? "",
                    plateNo = Clean(car?.PlateNo) ?? ro.LicensePlate,
                    frameNo = Clean(car?.FrameNo) ?? ro.Vin ?? "",
                    tradeMarkName = tmName,
                    tradeMarkNameModel = tmModel,
                    roNo = ro.RONo.StartsWith("LS-", StringComparison.OrdinalIgnoreCase) ? ro.RONo : "LS-" + ro.RONo,
                    checkInDate = ro.CheckInDate?.ToString("yyyy-MM-dd HH:mm:ss"),
                    cusRequest = ro.CusRequest ?? "",
                    ghiChu = ro.CarStatus ?? ""
                });
            }

            return Results.Ok(new
            {
                sourceMethod = isWh
                    ? "Ser_Count_Customer_ToHTC_WH (BizCarSv.WH.cs:7690)"
                    : "Ser_Count_Customer_ToHTC (BizCarSv.Customer.cs:15564)",
                checkWH = isWh,
                isHyundai = onlyHyundai,
                count = rows.Count,
                items = rows
            });
        }).RequireAuthorization();

        // =========================================================================
        // W4-8: BÁO CÁO NHẬP XUẤT TỒN KHO PHỤ TÙNG (HTC) — FrmReportInOutStockHTC.cs
        // Nguồn LIVE: BizCarSv.Inventory.Report.cs:713 (Ser_InventoryReport_InOutBalance_New20191112)
        // =========================================================================

        app.MapGet("/api/mod/reports/in-out-stock-htc", async (
            AppDbContext db, ITenantContext t, ClaimsPrincipal user,
            string? dealerCode,
            DateTime? fromDate,
            DateTime? toDate,
            string? userDealerCode) =>
        {
            var (isHtc, effUserDealer) = ResolveDealerScope(user, userDealerCode);
            var reqDealer = Clean(dealerCode);
            if (GuardDealerScope(isHtc, effUserDealer, reqDealer, "ErrCarSv") is { } denied)
                return denied;

            var effDealer = (!isHtc && effUserDealer is not null) ? effUserDealer : reqDealer;
            if (string.IsNullOrWhiteSpace(effDealer))
                return Results.BadRequest(new
                {
                    error = "ErrCarSv.Ser_InventoryReport_InOutBalance",
                    message = "Chưa chọn đại lý!"
                });

            var dtFrom = (fromDate ?? new DateTime(DateTime.Today.Year, DateTime.Today.Month, 1)).Date;
            var dtTo = (toDate ?? DateTime.Today).Date;
            if (dtTo < dtFrom)
                return Results.BadRequest(new
                {
                    error = "ErrCarSv.Ser_InventoryReport_InOutBalance",
                    message = "Ngày xem báo cáo không hợp lệ"
                });
            var dtToNext = dtTo.AddDays(1);

            var mccParam = await db.MstParams
                .Where(p => p.OrgId == t.OrgId && p.DealerCode == effDealer && p.ParamCode == "MCC" && p.ParamType == "MCC")
                .Select(p => p.ParamValue)
                .FirstOrDefaultAsync();
            var isFifo = string.IsNullOrWhiteSpace(mccParam) || string.Equals(mccParam.Trim(), "FIFO", StringComparison.OrdinalIgnoreCase);

            var parts = await db.ServiceParts.Where(p => p.OrgId == t.OrgId && p.FlagActive == "1").AsNoTracking().ToListAsync();
            var dealerParts = parts.Where(p => string.Equals(Clean(p.DealerCode), effDealer, StringComparison.OrdinalIgnoreCase)).ToList();
            if (dealerParts.Count == 0) dealerParts = parts;

            var locations = await db.SerMstLocations.Where(l => l.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var instances = await db.PartInstances.Where(pi => pi.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var stockInLines = await db.ServiceStockInLines.Where(l => l.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var stockOuts = await db.ServiceStockOuts.Where(o => o.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var stockOutLines = await db.ServiceStockOutLines.Where(l => l.OrgId == t.OrgId).AsNoTracking().ToListAsync();

            var partByCode = dealerParts.GroupBy(p => p.PartCode, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
            var partById = dealerParts.Where(p => !string.IsNullOrWhiteSpace(p.PartID))
                .GroupBy(p => p.PartID!.Trim(), StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
            var locById = locations.Where(l => !string.IsNullOrWhiteSpace(l.LocationID))
                .GroupBy(l => l.LocationID!.Trim(), StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First().LocationCode ?? g.Key, StringComparer.OrdinalIgnoreCase);
            var soById = stockOuts.ToDictionary(o => o.Id);

            var buckets = new Dictionary<(string partKey, string locKey), (decimal sld, decimal tgd, decimal sln, decimal tgn, decimal slx, decimal tgx, decimal tgson)>();

            void AddBucket(string pKey, string lKey, decimal dSld, decimal dTgd, decimal dSln, decimal dTgn, decimal dSlx, decimal dTgx, decimal dTgson)
            {
                var k = (pKey.ToUpperInvariant(), lKey.ToUpperInvariant());
                var cur = buckets.GetValueOrDefault(k);
                buckets[k] = (cur.sld + dSld, cur.tgd + dTgd, cur.sln + dSln, cur.tgn + dTgn, cur.slx + dSlx, cur.tgx + dTgx, cur.tgson + dTgson);
            }

            foreach (var pi in instances)
            {
                if (!string.Equals(Clean(pi.DealerCode), effDealer, StringComparison.OrdinalIgnoreCase)) continue;
                if (pi.Status is "4" or "5") continue;

                var p = (!string.IsNullOrWhiteSpace(pi.PartCode) && partByCode.TryGetValue(pi.PartCode.Trim(), out var p1))
                    ? p1
                    : (!string.IsNullOrWhiteSpace(pi.PartID) && partById.TryGetValue(pi.PartID.Trim(), out var p2) ? p2 : null);
                if (p is null) continue;

                var locKey = Clean(pi.LocationID) ?? "";
                var locCode = locKey.Length > 0 && locById.TryGetValue(locKey, out var lc) ? lc : locKey;
                var inLine = pi.StockInId.HasValue
                    ? stockInLines.FirstOrDefault(si => si.ServiceStockInId == pi.StockInId.Value
                        && (
                            (!string.IsNullOrWhiteSpace(si.PartID) && !string.IsNullOrWhiteSpace(p.PartID) && string.Equals(si.PartID.Trim(), p.PartID.Trim(), StringComparison.OrdinalIgnoreCase))
                            || (!string.IsNullOrWhiteSpace(si.PartID) && !string.IsNullOrWhiteSpace(pi.PartID) && string.Equals(si.PartID.Trim(), pi.PartID.Trim(), StringComparison.OrdinalIgnoreCase))
                            || (string.IsNullOrWhiteSpace(si.PartID) && string.Equals(si.PartCode, p.PartCode, StringComparison.OrdinalIgnoreCase))
                        )
                        && (
                            locKey.Length == 0
                            || string.Equals(Clean(si.ActualLocationCode), locKey, StringComparison.OrdinalIgnoreCase)
                            || string.Equals(Clean(si.ActualLocationCode), locCode, StringComparison.OrdinalIgnoreCase)
                        ))
                      ?? (locKey.Length > 0 ? stockInLines.FirstOrDefault(si => si.ServiceStockInId == pi.StockInId.Value
                        && string.IsNullOrWhiteSpace(si.ActualLocationCode)
                        && (
                            (!string.IsNullOrWhiteSpace(si.PartID) && !string.IsNullOrWhiteSpace(p.PartID) && string.Equals(si.PartID.Trim(), p.PartID.Trim(), StringComparison.OrdinalIgnoreCase))
                            || string.Equals(si.PartCode, p.PartCode, StringComparison.OrdinalIgnoreCase)
                        )) : null)
                    : null;
                var unitInCost = inLine?.Price ?? pi.SIPrice ?? 0m;
                // Khớp BizCarSv.Inventory.Report.cs:804,831,914: dùng pi.SIVAT trên PartInstance
                var inVat = pi.SIVAT ?? 0m;
                var inVal = isFifo ? pi.Quantity * unitInCost * (1m + inVat * 0.01m) : 0m;

                // Tồn đầu kỳ: DateIn < dtFrom và chưa xuất trước dtFrom
                if (pi.DateIn.HasValue && pi.DateIn.Value < dtFrom)
                {
                    var outBefore = pi.Status == "2" && pi.DateOut.HasValue && pi.DateOut.Value < dtFrom;
                    if (!outBefore)
                        AddBucket(p.PartCode, locKey, pi.Quantity, inVal, 0m, 0m, 0m, 0m, 0m);
                }

                // Nhập trong kỳ: DateIn >= dtFrom && DateIn < dtToNext
                if (pi.DateIn.HasValue && pi.DateIn.Value >= dtFrom && pi.DateIn.Value < dtToNext)
                    AddBucket(p.PartCode, locKey, 0m, 0m, pi.Quantity, inVal, 0m, 0m, 0m);

                // Xuất trong kỳ: Status == "2" && DateOut >= dtFrom && DateOut < dtToNext
                if (pi.Status == "2" && pi.DateOut.HasValue && pi.DateOut.Value >= dtFrom && pi.DateOut.Value < dtToNext)
                {
                    if (pi.StockOutId.HasValue && soById.TryGetValue(pi.StockOutId.Value, out var soHdr) && soHdr.Status is "4" or "5")
                        continue;

                    var outLine = pi.StockOutId.HasValue
                        ? stockOutLines.FirstOrDefault(sol => sol.ServiceStockOutId == pi.StockOutId.Value
                            && (
                                (!string.IsNullOrWhiteSpace(sol.PartID) && !string.IsNullOrWhiteSpace(p.PartID) && string.Equals(sol.PartID.Trim(), p.PartID.Trim(), StringComparison.OrdinalIgnoreCase))
                                || string.Equals(sol.PartCode, p.PartCode, StringComparison.OrdinalIgnoreCase)
                            )
                            && (
                                locKey.Length == 0
                                || string.Equals(Clean(sol.ActualLocationID), locKey, StringComparison.OrdinalIgnoreCase)
                                || string.Equals(Clean(sol.ActualLocationID), locCode, StringComparison.OrdinalIgnoreCase)
                            ))
                          ?? stockOutLines.FirstOrDefault(sol => sol.ServiceStockOutId == pi.StockOutId.Value
                              && string.Equals(sol.PartCode, p.PartCode, StringComparison.OrdinalIgnoreCase))
                        : null;
                    var outUnit = pi.SOPrice ?? outLine?.Price ?? 0m;
                    var outVat = outLine?.Vat ?? 0m;
                    var tgx = pi.Quantity * outUnit * (1m + outVat * 0.01m);
                    AddBucket(p.PartCode, locKey, 0m, 0m, 0m, 0m, pi.Quantity, tgx, inVal);
                }
            }

            var items = new List<object>();
            decimal totalTgd = 0, totalTgn = 0, totalTgx = 0, totalTgc = 0;
            int idx = 0;

            foreach (var kv in buckets.OrderBy(k => k.Key.partKey).ThenBy(k => k.Key.locKey))
            {
                var b = kv.Value;
                var slc = b.sld + b.sln - b.slx;
                var tgc = b.tgd + b.tgn - b.tgson;
                if (b.sld == 0m && b.sln == 0m && b.slx == 0m && slc == 0m) continue;

                partByCode.TryGetValue(kv.Key.partKey, out var p);
                var locCode = kv.Key.locKey.Length > 0 && locById.TryGetValue(kv.Key.locKey, out var lc) ? lc : kv.Key.locKey;

                var tgdR = Math.Round(b.tgd, 2, MidpointRounding.AwayFromZero);
                var tgnR = Math.Round(b.tgn, 2, MidpointRounding.AwayFromZero);
                var tgxR = Math.Round(b.tgx, 2, MidpointRounding.AwayFromZero);
                var tgcR = Math.Round(tgc, 2, MidpointRounding.AwayFromZero);

                totalTgd += tgdR;
                totalTgn += tgnR;
                totalTgx += tgxR;
                totalTgc += tgcR;
                idx++;

                items.Add(new
                {
                    index = idx,
                    partId = p?.PartID ?? kv.Key.partKey,
                    partCode = p?.PartCode ?? kv.Key.partKey,
                    vieName = p?.PartName ?? "",
                    unit = p?.Unit ?? "",
                    sld = b.sld,
                    tgd = tgdR,
                    sln = b.sln,
                    tgn = tgnR,
                    slx = b.slx,
                    tgx = tgxR,
                    slc,
                    tgc = tgcR,
                    locationId = kv.Key.locKey,
                    location = locCode
                });
            }

            return Results.Ok(new
            {
                sourceMethod = "Ser_InventoryReport_InOutBalance_New20191112 (BizCarSv.Inventory.Report.cs:713)",
                dealerCode = effDealer,
                fromDate = dtFrom.ToString("yyyy-MM-dd"),
                toDate = dtTo.ToString("yyyy-MM-dd"),
                count = items.Count,
                summary = new { totalTgd, totalTgn, totalTgx, totalTgc },
                items
            });
        }).RequireAuthorization();

        // =========================================================================
        // W4-9: BÁO CÁO TỒN KHO THEO MÃ PHỤ TÙNG (HTC) — FrmRpt_InventoryBalance_GroupByPartHTC.cs
        // Nguồn LIVE: BizCarSv.ZTemp.cs:1011 (Rpt_InventoryBalance_GroupByPart)
        // =========================================================================

        app.MapGet("/api/mod/reports/inv-balance-group-by-part", async (
            AppDbContext db, ITenantContext t, ClaimsPrincipal user,
            string? partCode,
            string? userDealerCode) =>
        {
            var reqPart = Clean(partCode);
            if (reqPart is null)
                return Results.BadRequest(new
                {
                    error = "ErrCarSv.Rpt_InventoryBalance_GroupByPart",
                    message = "Vui lòng nhập mã vật tư!"
                });

            var (isHtc, effUserDealer) = ResolveDealerScope(user, userDealerCode);

            var matchingParts = await db.ServiceParts
                .Where(p => p.OrgId == t.OrgId && p.PartCode != null)
                .AsNoTracking().ToListAsync();
            matchingParts = matchingParts
                .Where(p => string.Equals(p.PartCode.Trim(), reqPart, StringComparison.OrdinalIgnoreCase))
                .ToList();

            var balances = await db.SerInvStockBalances.Where(b => b.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var dealers = await db.Dealers.Where(d => d.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var dealerMap = dealers.GroupBy(d => d.DealerCode, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

            var qtyByDealer = new Dictionary<string, decimal>(StringComparer.OrdinalIgnoreCase);
            var centralPartKeys = matchingParts
                .Where(p => string.IsNullOrWhiteSpace(p.DealerCode) || string.Equals(p.DealerCode.Trim(), "HTC", StringComparison.OrdinalIgnoreCase))
                .SelectMany(p => new[] { Clean(p.PartID), Clean(p.PartCode) })
                .Where(k => k is not null)
                .Select(k => k!)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);

            var dealerPartKeys = matchingParts
                .Where(p => !string.IsNullOrWhiteSpace(p.DealerCode))
                .GroupBy(p => p.DealerCode!.Trim(), StringComparer.OrdinalIgnoreCase)
                .ToDictionary(
                    g => g.Key,
                    g => g.SelectMany(p => new[] { Clean(p.PartID), Clean(p.PartCode) })
                          .Where(k => k is not null)
                          .Select(k => k!)
                          .ToHashSet(StringComparer.OrdinalIgnoreCase),
                    StringComparer.OrdinalIgnoreCase);

            foreach (var b in balances)
            {
                var bDealer = Clean(b.DealerCode);
                var bPartId = Clean(b.PartID);
                if (bDealer is null || bPartId is null || b.InStockQuantity == 0m) continue;
                if (!isHtc && effUserDealer is not null && !string.Equals(bDealer, effUserDealer, StringComparison.OrdinalIgnoreCase))
                    continue;

                var matched = (dealerPartKeys.TryGetValue(bDealer, out var keys) && keys.Contains(bPartId))
                              || centralPartKeys.Contains(bPartId);
                if (!matched) continue;

                qtyByDealer[bDealer] = qtyByDealer.GetValueOrDefault(bDealer) + b.InStockQuantity;
            }

            var items = qtyByDealer
                .Where(kv => kv.Value != 0m)
                .OrderBy(kv => kv.Key, StringComparer.OrdinalIgnoreCase)
                .Select((kv, idx) =>
                {
                    dealerMap.TryGetValue(kv.Key, out var dl);
                    return new
                    {
                        index = idx + 1,
                        dealerCode = kv.Key,
                        partCode = reqPart.ToUpperInvariant(),
                        dealerName = dl?.DealerName ?? "",
                        companyName = dl?.CompanyName ?? "",
                        companyAddress = Clean(dl?.CompanyAddress) ?? dl?.Address ?? "",
                        phoneNo = Clean(dl?.DealerPhoneNo) ?? dl?.Phone ?? "",
                        totalInStockQuantity = kv.Value
                    };
                }).ToList();

            return Results.Ok(new
            {
                sourceMethod = "Rpt_InventoryBalance_GroupByPart (BizCarSv.ZTemp.cs:1011)",
                partCode = reqPart.ToUpperInvariant(),
                count = items.Count,
                totalQuantity = items.Sum(x => x.totalInStockQuantity),
                items
            });
        }).RequireAuthorization();

        // =========================================================================
        // W4-10: BẢNG KÊ PHIẾU THU DỊCH VỤ — FrmReportSerPaymentGet.cs
        // Nguồn LIVE: BizCarSv.Debit.cs:3628 (SerPaymentGet) & BizCarSv.WH.cs:8461 (_WH)
        // =========================================================================

        app.MapGet("/api/mod/reports/ser-payment-get", async (
            AppDbContext db, ITenantContext t, ClaimsPrincipal user,
            DateTime? fromDate,
            DateTime? toDate,
            string? paymentTypes,
            string? dealerCode,
            bool? checkWH,
            string? userDealerCode) =>
        {
            var isWh = checkWH == true;
            var errCode = isWh ? "ErrCarSv_WH.SerPaymentGet_WH" : "ErrCarSv.SerPaymentGet";

            if (fromDate.HasValue && toDate.HasValue && toDate.Value.Date < fromDate.Value.Date)
                return Results.BadRequest(new { error = errCode, message = "Ngày thu tiền đến không được nhỏ hơn từ ngày!" });

            var typeList = (paymentTypes ?? "")
                .Split(new[] { ',', '|', ';' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .ToList();
            if (typeList.Any(x => x is not ("1" or "2")))
                return Results.BadRequest(new { error = errCode, message = "Loại phiếu thu chỉ chấp nhận 1 (Khách hàng) hoặc 2 (Bảo hiểm)!" });

            var typeSet = typeList.Count == 0
                ? new HashSet<string> { "1", "2" }
                : typeList.ToHashSet(StringComparer.OrdinalIgnoreCase);

            var (isHtc, effUserDealer) = ResolveDealerScope(user, userDealerCode);
            var reqDealer = Clean(dealerCode);
            if (GuardDealerScope(isHtc, effUserDealer, reqDealer, "ErrCarSv") is { } denied)
                return denied;

            var effDealer = (!isHtc && effUserDealer is not null) ? effUserDealer : reqDealer;
            var (dtStart, dtEnd) = NormalizeDateRange(fromDate, toDate);

            var cusPayments = typeSet.Contains("1")
                ? await db.CusDebitPayments.Where(p => p.OrgId == t.OrgId).AsNoTracking().ToListAsync()
                : new List<CusDebitPayment>();
            var insPayments = typeSet.Contains("2")
                ? await db.InsDebitPayments.Where(p => p.OrgId == t.OrgId).AsNoTracking().ToListAsync()
                : new List<InsDebitPayment>();
            var cusDebits = await db.CusDebits.Where(d => d.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var insDebits = await db.InsDebits.Where(d => d.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var customers = await db.ServiceCustomers.Where(c => c.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var insurances = await db.SerInsurances.Where(i => i.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var suppliers = await db.ServiceSuppliers.Where(s => s.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var repairOrders = await db.RepairOrders.Where(r => r.OrgId == t.OrgId).AsNoTracking().ToListAsync();

            var cusDebById = cusDebits.ToDictionary(d => d.Id);
            var insDebById = insDebits.ToDictionary(d => d.Id);
            var cusByCode = customers.GroupBy(c => c.CusCode, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
            var insByNo = insurances.GroupBy(i => i.InsNo, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
            var sppByCode = suppliers.GroupBy(s => s.SupplierCode, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
            var roByNo = repairOrders.Where(r => !string.IsNullOrWhiteSpace(r.RONo))
                .GroupBy(r => r.RONo.Trim(), StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

            var rawRows = new List<(DateTime sortDt, SerPaymentRow row)>();

            foreach (var p in cusPayments)
            {
                cusDebById.TryGetValue(p.CusDebitId, out var deb);
                var pDealer = Clean(p.DealerCode) ?? Clean(deb?.DealerCode);
                if (effDealer is not null && !string.Equals(pDealer, effDealer, StringComparison.OrdinalIgnoreCase)) continue;
                var payDt = p.PayDate ?? p.CreatedAt;
                if (dtStart.HasValue && payDt < dtStart.Value) continue;
                if (dtEnd.HasValue && payDt > dtEnd.Value) continue;

                ServiceCustomer? cus = null;
                if (!string.IsNullOrWhiteSpace(deb?.CusId)) cusByCode.TryGetValue(deb.CusId.Trim(), out cus);
                ServiceSupplier? spp = null;
                if (!string.IsNullOrWhiteSpace(deb?.SupplierCode)) sppByCode.TryGetValue(deb.SupplierCode.Trim(), out spp);

                rawRows.Add((payDt, new SerPaymentRow(
                    pDealer ?? "",
                    p.Id,
                    p.PaymentNo ?? "",
                    payDt.ToString("yyyy-MM-dd HH:mm:ss"),
                    p.PaymentAmount,
                    p.PayPersonName ?? "",
                    p.PayPersonIDCardNo ?? "",
                    deb?.CusId ?? "",
                    cus?.CusName ?? deb?.CusName ?? "",
                    Clean(cus?.Tel) ?? Clean(cus?.Mobile) ?? "",
                    "",
                    "",
                    "",
                    spp?.Id.ToString() ?? "",
                    deb?.SupplierCode ?? "",
                    spp?.SupplierName ?? "",
                    spp?.Phone ?? "",
                    p.Note ?? "",
                    "1",
                    "Khách hàng")));
            }

            foreach (var p in insPayments)
            {
                insDebById.TryGetValue(p.InsDebitId, out var deb);
                SerInsurance? ins = null;
                if (!string.IsNullOrWhiteSpace(deb?.InsNo)) insByNo.TryGetValue(deb.InsNo.Trim(), out ins);
                var pDealer = Clean(p.DealerCode)
                    ?? (!string.IsNullOrWhiteSpace(deb?.RONo) && roByNo.TryGetValue(deb.RONo.Trim(), out var ro) ? Clean(ro.DealerCode) : null)
                    ?? Clean(ins?.DealerCode);
                if (effDealer is not null && !string.Equals(pDealer, effDealer, StringComparison.OrdinalIgnoreCase)) continue;
                var payDt = p.PayDate ?? p.CreatedAt;
                if (dtStart.HasValue && payDt < dtStart.Value) continue;
                if (dtEnd.HasValue && payDt > dtEnd.Value) continue;

                rawRows.Add((payDt, new SerPaymentRow(
                    pDealer ?? "",
                    p.Id,
                    p.PaymentNo ?? "",
                    payDt.ToString("yyyy-MM-dd HH:mm:ss"),
                    p.PaymentAmount,
                    p.PayPersonName ?? "",
                    p.PayPersonIDCardNo ?? "",
                    "",
                    "",
                    "",
                    deb?.InsNo ?? "",
                    ins?.InsVieName ?? deb?.InsName ?? "",
                    ins?.Telephone ?? "",
                    "",
                    "",
                    "",
                    "",
                    p.Note ?? "",
                    "2",
                    "Bảo hiểm")));
            }

            var ordered = rawRows.OrderByDescending(x => x.sortDt).ToList();
            var items = ordered.Select((x, idx) => new
            {
                index = idx + 1,
                dealerCode = x.row.DealerCode,
                paymentId = x.row.PaymentId,
                paymentNo = x.row.PaymentNo,
                payDate = x.row.PayDate,
                paymentAmount = x.row.PaymentAmount,
                payPersonName = x.row.PayPersonName,
                payPersonIdCar = x.row.PayPersonIdCar,
                cusId = x.row.CusId,
                cusName = x.row.CusName,
                cusPhone = x.row.CusPhone,
                insNo = x.row.InsNo,
                insVieName = x.row.InsVieName,
                insPhone = x.row.InsPhone,
                supplierId = x.row.SupplierId,
                supplierCode = x.row.SupplierCode,
                supplierName = x.row.SupplierName,
                sppPhone = x.row.SppPhone,
                note = x.row.Note,
                paymentType = x.row.PaymentType,
                paymentTypeText = x.row.PaymentTypeText
            }).ToList();

            return Results.Ok(new
            {
                sourceMethod = isWh
                    ? "SerPaymentGet_WH (BizCarSv.WH.cs:8461)"
                    : "SerPaymentGet (BizCarSv.Debit.cs:3628)",
                checkWH = isWh,
                paymentTypes = typeSet.OrderBy(x => x).ToList(),
                count = items.Count,
                totalPaymentAmount = ordered.Sum(x => x.row.PaymentAmount),
                items
            });
        }).RequireAuthorization();
    }
}

using System.Globalization;
using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using MiniHTC.Data;
using MiniHTC.Models;

namespace MiniHTC.Services;

/// <summary>
/// Module Reports Wave 6 — port 1:1 10 màn hình báo cáo lõi CHUA_CO hoàn toàn độc lập trong Modules/Reports (0 dòng chạm Program.cs):
/// 1) FrmRpt_MatchInvDealerAndContract.cs (2010.HTC) — BizHTC.Report.cs:31237 &amp; RptSQLQuery.cs:18101 (Rpt_MatchInvDealerAndContract)
/// 2) FrmRpt_CarAllocationByArea.cs (2010.HTC) — BizHTC.Report.cs:29549,30158 (Rpt_CarAllocationByArea_Get_Main/_RealTime_Main)
/// 3) FrmRptSMCertificate.cs (2010.HTC) — BizHTC.zzzzCode.cs:16621 (Rpt_SMCertificate)
/// 4) FrmReportHRSalesManOfMonth.cs (2010.HTC) — BizHTC.zzzzCode.cs:14509,15921 (Rpt_HRSalesMan_TypeDealer/_TypeArea)
/// 5) FrmBCTongHopKHKinhDoanhDL.cs (2010.HTC) — BizHTC.zTemp.cs:45692,45947 (Rpt_BusinessPlan_Summary)
/// 6) FrmReportStockBalance.cs (2021.1.TCMotor) — BizCarSv.Inventory.Report.cs:2668,3748 (Ser_InvReportBalanceRpt/_SumLocation)
/// 7) FrmReportStockBalanceHTC.cs (2021.1.TCMotor) — BizCarSv.Inventory.Report.cs:2668,3748 (Ser_InvReportBalanceRpt/_SumLocation — theo đại lý)
/// 8) FrmRpt_InventoryBalance_StationInvQtyMin.cs (2021.1.TCMotor) — BizCarSv.ZTemp.cs:1151 (Rpt_InventoryBalance_StationInvQtyMin)
/// 9) FrmRpt_DealerNetPrice.cs (2021.1.TCMotor V20.2023.Release.V2) — BizCarSv.Report.Special.Warranty.cs:4415,4597 (Rpt_DMSSer_DealerNetPrice_PartGet)
/// 10) FrmRpt_PartOrderDetail.cs (2021.1.TCMotor V20.2023.Release.V2) — BizCarSv.Report.Special.Warranty.cs:5316,5384 (Rpt_DMSSer_PartsOrderDetail_PartGet)
/// </summary>
public static class ReportModuleWave6Endpoints
{
    private static readonly HashSet<string> SmCertExcludedDealers = new(StringComparer.OrdinalIgnoreCase)
    {
        "VKL01", "VU005", "VU008"
    };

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

    private static bool TryParseMonth(string? raw, out DateTime firstDay)
    {
        firstDay = default;
        var s = Clean(raw);
        if (s is null) return false;
        if (DateTime.TryParseExact(s, new[] { "yyyy-MM", "yyyy-MM-dd", "yyyy/MM", "yyyy/MM/dd" },
            CultureInfo.InvariantCulture, DateTimeStyles.None, out var dt))
        {
            firstDay = new DateTime(dt.Year, dt.Month, 1);
            return true;
        }
        if (DateTime.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.None, out dt))
        {
            firstDay = new DateTime(dt.Year, dt.Month, 1);
            return true;
        }
        return false;
    }

    private static (DateTime? start, DateTime? end) NormalizeDateRange(DateTime? from, DateTime? to, bool preserveTime = false)
    {
        var s = from.HasValue ? (preserveTime ? from.Value : from.Value.Date) : (DateTime?)null;
        var e = to.HasValue ? (preserveTime ? to.Value : to.Value.Date.AddDays(1).AddSeconds(-1)) : (DateTime?)null;
        return (s, e);
    }

    public static void MapReportWave6Endpoints(this WebApplication app)
    {
        // =========================================================================
        // W6-1: KHỚP TỒN KHO ĐẠI LÝ VÀ TỒN HỢP ĐỒNG BÁN LẺ — FrmRpt_MatchInvDealerAndContract.cs
        // Nguồn LIVE: BizHTC.Report.cs:31237,31460 & RptSQLQuery.cs:18101
        // =========================================================================

        app.MapGet("/api/mod/reports/match-inv-dealer-contract/lookups", async (
            AppDbContext db, ITenantContext t, ClaimsPrincipal user, string? userDealerCode) =>
        {
            var (isHtc, effUserDealer) = ResolveDealerScope(user, userDealerCode);
            var dealers = await db.Dealers
                .Where(d => d.OrgId == t.OrgId && (d.FlagActive == "1" || d.FlagActive == null)
                    && d.DealerCode != "HTC" && d.DealerCode != "HTCV" && d.DealerCode != "HTCVN")
                .OrderBy(d => d.DealerCode)
                .AsNoTracking().ToListAsync();
            if (!isHtc && effUserDealer is not null)
                dealers = dealers.Where(d => string.Equals(d.DealerCode, effUserDealer, StringComparison.OrdinalIgnoreCase)).ToList();

            var areas = await db.Areas
                .Where(a => a.OrgId == t.OrgId && a.Level == 2 && a.Status == "1")
                .OrderBy(a => a.AreaCode)
                .Select(a => new { a.AreaCode, a.AreaName })
                .ToListAsync();

            var staffs = dealers
                .Select(d => Clean(d.HTCStaffInCharge))
                .Where(x => x is not null)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(x => x)
                .ToList();

            return Results.Ok(new
            {
                isHtc,
                lockedDealerCode = isHtc ? null : effUserDealer,
                dealers = dealers.Select(d => new { d.DealerCode, d.DealerName, d.HTCStaffInCharge }).ToList(),
                areas,
                staffs
            });
        }).RequireAuthorization();

        app.MapGet("/api/mod/reports/match-inv-dealer-contract", async (
            AppDbContext db, ITenantContext t, ClaimsPrincipal user,
            string? areaCode,
            string? dealerCode,
            string? htcStaffInCharge,
            string? statuses,
            bool? checkWH,
            string? userDealerCode) =>
        {
            var isWh = checkWH == true;
            var errCode = isWh ? "ErrHTC.Rpt_MatchInvDealerAndContract_WH" : "ErrHTC.Rpt_MatchInvDealerAndContract";
            var (isHtc, effUserDealer) = ResolveDealerScope(user, userDealerCode);
            var reqDealer = Clean(dealerCode);
            if (GuardDealerScope(isHtc, effUserDealer, reqDealer, "ErrHTC") is { } denied)
                return denied;

            var effDealer = (!isHtc && effUserDealer is not null) ? effUserDealer : reqDealer;
            var reqArea = Clean(areaCode);
            var reqStaff = Clean(htcStaffInCharge);
            if (string.Equals(reqStaff, "Tất cả", StringComparison.OrdinalIgnoreCase)) reqStaff = null;

            var statusList = (statuses ?? "")
                .Split(new[] { ',', '|', ';' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
            if (statusList.Count == 0)
            {
                return Results.BadRequest(new
                {
                    error = errCode,
                    message = "Chưa chọn trạng thái thống kê!"
                });
            }
            var statusSet = statusList.ToHashSet(StringComparer.OrdinalIgnoreCase);
            bool HasFlag(string f) => statusSet.Contains(f);

            var allAreas = await db.Areas.Where(a => a.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var provinces = await db.MstProvinces.Where(p => p.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var dealers = await db.Dealers
                .Where(d => d.OrgId == t.OrgId && (d.FlagActive == "1" || d.FlagActive == null)
                    && d.DealerCode != "HTC" && d.DealerCode != "HTCV" && d.DealerCode != "HTCVN")
                .AsNoTracking().ToListAsync();

            var areaByCode = allAreas.GroupBy(a => a.AreaCode, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
            var provByCode = provinces.GroupBy(p => p.ProvinceCode, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

            // Lọc cây vùng theo AreaBUPattern hoặc AreaRootCode
            HashSet<string>? allowedAreaCodes = null;
            if (reqArea is not null)
            {
                allowedAreaCodes = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { reqArea };
                foreach (var a in allAreas)
                {
                    if (string.Equals(Clean(a.AreaRootCode), reqArea, StringComparison.OrdinalIgnoreCase)
                        || string.Equals(Clean(a.AreaCode), reqArea, StringComparison.OrdinalIgnoreCase))
                        allowedAreaCodes.Add(a.AreaCode);
                }
            }

            var targetDealers = new Dictionary<string, (Dealer dealer, string areaRootCode, string areaRootName)>(StringComparer.OrdinalIgnoreCase);
            foreach (var dl in dealers)
            {
                if (effDealer is not null && !string.Equals(dl.DealerCode, effDealer, StringComparison.OrdinalIgnoreCase)) continue;
                if (reqStaff is not null && !string.Equals(Clean(dl.HTCStaffInCharge), reqStaff, StringComparison.OrdinalIgnoreCase)) continue;

                var provAreaCode = !string.IsNullOrWhiteSpace(dl.ProvinceCode) && provByCode.TryGetValue(dl.ProvinceCode.Trim(), out var pr)
                    ? Clean(pr.AreaCode) : null;
                if (allowedAreaCodes is not null && (provAreaCode is null || !allowedAreaCodes.Contains(provAreaCode)))
                    continue;

                var rootAreaCode = provAreaCode ?? "";
                if (provAreaCode is not null && areaByCode.TryGetValue(provAreaCode, out var areaObj))
                    rootAreaCode = Clean(areaObj.AreaRootCode) ?? areaObj.AreaCode;
                var rootAreaName = rootAreaCode.Length > 0 && areaByCode.TryGetValue(rootAreaCode, out var rObj) ? rObj.AreaName : rootAreaCode;
                targetDealers[dl.DealerCode.Trim()] = (dl, rootAreaCode, rootAreaName);
            }

            var models = await db.CarModelStds.Where(m => m.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var specs = await db.CarSpecs.Where(s => s.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var colors = await db.MstCarColors.Where(c => c.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var contracts = await db.DlrContracts.Where(c => c.OrgId == t.OrgId && c.Status == "A" && c.DealerCodeBuyer == null).AsNoTracking().ToListAsync();
            var contractDtls = await db.DlrContractDetails.Where(d => d.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var cancelHdrs = await db.DlrContractCancels.Where(c => c.OrgId == t.OrgId && c.ContractCancelStatus == "A").AsNoTracking().ToListAsync();
            var cancelDtls = await db.DlrContractCancelDtls.Where(d => d.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var deals = await db.DealerDeals.Where(d => d.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var dealDtls = await db.DealerDealDetails.Where(d => d.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var cars = await db.CarVinMasters.Where(c => c.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var doHdrs = await db.DeliveryOrders.Where(o => o.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var doCars = await db.DeliveryOrderCars.Where(c => c.OrgId == t.OrgId && (c.ConfirmStatus == "A" || c.ConfirmStatus == "F")).AsNoTracking().ToListAsync();
            var dlvConfirms = await db.TranspDlvConfirms.Where(m => m.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var dlvConfirmCars = await db.TranspDlvConfirmCars.Where(c => c.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var rearrangeDtls = await db.StorageRearrangeDetails.Where(d => d.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var estPlans = await db.RptEstimateDeliveryPlans.Where(p => p.OrgId == t.OrgId).AsNoTracking().ToListAsync();

            var modelMap = models.GroupBy(m => m.ModelCode, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First().ModelName ?? g.Key, StringComparer.OrdinalIgnoreCase);
            var specMap = specs.GroupBy(s => s.SpecCode, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First().SpecDesc ?? g.Key, StringComparer.OrdinalIgnoreCase);
            var colorMap = colors.GroupBy(c => $"{c.ModelCode}|{c.ColorCode}", StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

            var dealById = deals.ToDictionary(d => d.Id);
            var doById = doHdrs.ToDictionary(o => o.Id);
            var carByCarId = cars.Where(c => !string.IsNullOrWhiteSpace(c.CarId))
                .GroupBy(c => c.CarId!.Trim(), StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
            var carByVin = cars.Where(c => !string.IsNullOrWhiteSpace(c.VIN))
                .GroupBy(c => c.VIN.Trim(), StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

            var today = DateTime.Today;
            var monthEnd = new DateTime(today.Year, today.Month, 1).AddMonths(1).AddDays(-1);

            // 1) Tính tồn hợp đồng bán lẻ chưa khớp xe theo nhóm tuổi 0-14, 15-30, 31-60, 61-90, >90
            var ctrByNo = contracts.Where(c => !string.IsNullOrWhiteSpace(c.DlrContractNo))
                .GroupBy(c => c.DlrContractNo.Trim(), StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
            var ctrById = contracts.ToDictionary(c => c.Id);
            var activeCancelNos = cancelHdrs.Select(c => c.ContractCNo).ToHashSet(StringComparer.OrdinalIgnoreCase);

            var dealCountByCtrKey = new Dictionary<(string ctrNo, string m, string s, string c), int>();
            foreach (var dtl in dealDtls)
            {
                if (!string.Equals(dtl.DeliveryStatus, "A", StringComparison.OrdinalIgnoreCase)) continue;
                if (!dealById.TryGetValue(dtl.DealId, out var dl)) continue;
                if (!string.IsNullOrWhiteSpace(dl.DealerCodeBuyer) || string.IsNullOrWhiteSpace(dl.DlrContractNo)) continue;
                var cNo = dl.DlrContractNo.Trim();
                if (!ctrByNo.ContainsKey(cNo)) continue;

                CarVinMaster? car = null;
                if (!string.IsNullOrWhiteSpace(dtl.CarId)) carByCarId.TryGetValue(dtl.CarId.Trim(), out car);
                if (car is null && !string.IsNullOrWhiteSpace(dtl.VIN)) carByVin.TryGetValue(dtl.VIN.Trim(), out car);
                if (car is null) continue;

                var mc = Clean(car.ModelCode) ?? "";
                var sc = Clean(car.ActualSpec) ?? Clean(car.SpecCode) ?? "";
                var cc = Clean(car.ColorCode) ?? "";
                var key = (cNo.ToUpperInvariant(), mc.ToUpperInvariant(), sc.ToUpperInvariant(), cc.ToUpperInvariant());
                dealCountByCtrKey[key] = dealCountByCtrKey.GetValueOrDefault(key) + 1;
            }

            var cancelQtyByCtrKey = new Dictionary<(string ctrNo, string m, string s, string c), decimal>();
            foreach (var cd in cancelDtls)
            {
                if (!activeCancelNos.Contains(cd.ContractCNo)) continue;
                if (string.IsNullOrWhiteSpace(cd.DlrContractNo)) continue;
                var key = (cd.DlrContractNo.Trim().ToUpperInvariant(), (Clean(cd.ModelCode) ?? "").ToUpperInvariant(),
                    (Clean(cd.SpecCode) ?? "").ToUpperInvariant(), (Clean(cd.ColorCode) ?? "").ToUpperInvariant());
                cancelQtyByCtrKey[key] = cancelQtyByCtrKey.GetValueOrDefault(key) + (cd.Qty ?? 0m);
            }

            var contractBuckets = new Dictionary<(string dl, string m, string s, string c), (int s0014, int s1530, int s3160, int s6190, int s90)>();
            var ctrDtlGrouped = contractDtls
                .Select(d =>
                {
                    var hdr = !string.IsNullOrWhiteSpace(d.DlrContractNo) && ctrByNo.TryGetValue(d.DlrContractNo.Trim(), out var h1)
                        ? h1
                        : (ctrById.TryGetValue(d.ContractId, out var h2) ? h2 : null);
                    return (dtl: d, hdr);
                })
                .Where(x => x.hdr is not null && targetDealers.ContainsKey(x.hdr.DealerCode.Trim()))
                .GroupBy(x => (
                    dl: x.hdr!.DealerCode.Trim().ToUpperInvariant(),
                    ctrNo: x.hdr.DlrContractNo.Trim().ToUpperInvariant(),
                    m: (Clean(x.dtl.ModelCode) ?? "").ToUpperInvariant(),
                    s: (Clean(x.dtl.SpecCode) ?? "").ToUpperInvariant(),
                    c: (Clean(x.dtl.ColorCode) ?? "").ToUpperInvariant()), x => x);

            foreach (var g in ctrDtlGrouped)
            {
                var hdr = g.First().hdr!;
                var qtyCtr = g.Sum(x => x.dtl.Qty);
                var qtyDeal = dealCountByCtrKey.GetValueOrDefault((g.Key.ctrNo, g.Key.m, g.Key.s, g.Key.c));
                var qtyCancel = (int)cancelQtyByCtrKey.GetValueOrDefault((g.Key.ctrNo, g.Key.m, g.Key.s, g.Key.c));
                var remain = qtyCtr - qtyDeal - qtyCancel;
                if (remain <= 0) continue;

                var days = (int)(today - hdr.CreatedDate.Date).TotalDays;
                var bucketKey = (g.Key.dl, g.Key.m, g.Key.s, g.Key.c);
                var cur = contractBuckets.GetValueOrDefault(bucketKey);
                if (days <= 14) cur.s0014 += remain;
                else if (days <= 30) cur.s1530 += remain;
                else if (days <= 60) cur.s3160 += remain;
                else if (days <= 90) cur.s6190 += remain;
                else cur.s90 += remain;
                contractBuckets[bucketKey] = cur;
            }

            // 2) Tính tồn kho xe đại lý: INSTOCK, ONWAY, BUYDEALER, BOChuaXuatKho, BODangMapVIN
            var dealerBuckets = new Dictionary<(string dl, string m, string s, string c), (int instock, int onway, int buydealer, int boChuaXuat, int boMapVin)>();
            void AddDealerBucket(string dl, string m, string s, string c, string stt)
            {
                var k = (dl.Trim().ToUpperInvariant(), m.Trim().ToUpperInvariant(), s.Trim().ToUpperInvariant(), c.Trim().ToUpperInvariant());
                var cur = dealerBuckets.GetValueOrDefault(k);
                switch (stt)
                {
                    case "INSTOCK": cur.instock++; break;
                    case "ONWAY": cur.onway++; break;
                    case "BUYDEALER": cur.buydealer++; break;
                    case "BOChuaXuatKho": cur.boChuaXuat++; break;
                    case "BODangMapVIN": cur.boMapVin++; break;
                }
                dealerBuckets[k] = cur;
            }

            var activeDoByCarOrVin = new Dictionary<string, (DeliveryOrderCar doc, DeliveryOrder hdr)>(StringComparer.OrdinalIgnoreCase);
            foreach (var doc in doCars)
            {
                if (!doById.TryGetValue(doc.DoId, out var hdr)) continue;
                foreach (var key in new[] { Clean(doc.Vin), Clean(doc.DeliveryVIN), Clean(doc.CarId) }.Where(x => x is not null))
                {
                    if (!activeDoByCarOrVin.ContainsKey(key!)) activeDoByCarOrVin[key!] = (doc, hdr);
                }
            }

            var dealDtlsByCarOrVin = new Dictionary<string, List<(DealerDealDetail dtl, DealerDeal deal)>>(StringComparer.OrdinalIgnoreCase);
            foreach (var dtl in dealDtls)
            {
                if (!dealById.TryGetValue(dtl.DealId, out var dl)) continue;
                foreach (var k in new[] { Clean(dtl.CarId), Clean(dtl.VIN) }.Where(x => x is not null).Distinct(StringComparer.OrdinalIgnoreCase))
                {
                    if (!dealDtlsByCarOrVin.TryGetValue(k!, out var list)) dealDtlsByCarOrVin[k!] = list = new();
                    list.Add((dtl, dl));
                }
            }

            var dlvCarsById = dlvConfirmCars.GroupBy(c => c.TranspDlvConfirmId)
                .ToDictionary(g => g.Key, g => g.Select(x => Clean(x.VIN)).Where(v => v is not null).ToList());
            var activeDcnbVins = dlvConfirms
                .Where(m => string.Equals(m.TranspReqType, "CARTRANSPORT", StringComparison.OrdinalIgnoreCase)
                    && ((m.FDlvMnStatus == "A" && m.TDlvMnStatus == "A") || (m.FDlvMnStatus == "A" && m.TDlvMnStatus == "P")))
                .SelectMany(m => dlvCarsById.GetValueOrDefault(m.Id) ?? new List<string?>())
                .Concat(rearrangeDtls
                    .Where(d => d.RearrangeDtlStatus is not ("R" or "C") && !d.RearrangeEndDate.HasValue)
                    .Select(d => Clean(d.VIN)))
                .Where(v => v is not null)
                .ToHashSet(StringComparer.OrdinalIgnoreCase!);

            foreach (var car in cars)
            {
                if ((car.FlagActive ?? "1") != "1") continue;
                if (car.FlagEarlyCancel == "1") continue;
                var mc = Clean(car.ModelCode) ?? "";
                var sc = Clean(car.ActualSpec) ?? Clean(car.SpecCode) ?? "";
                var cc = Clean(car.ColorCode) ?? "";
                if (mc.Length == 0) continue;

                var vKey = Clean(car.VIN);
                var cKey = Clean(car.CarId);

                List<(DealerDealDetail dtl, DealerDeal deal)>? relDeals = null;
                if (cKey is not null) dealDtlsByCarOrVin.TryGetValue(cKey, out relDeals);
                if (relDeals is null && vKey is not null) dealDtlsByCarOrVin.TryGetValue(vKey, out relDeals);

                // Đã bán lẻ tới người tiêu dùng (SellStatus == "F" hoặc DeliveryDate != null với DealerCodeBuyer == null)
                var hasRetail = relDeals?.Any(x => x.deal.FlagInitDeal == "0" && string.IsNullOrWhiteSpace(x.deal.DealerCodeBuyer) && x.dtl.DeliveryDate != null) == true;
                if (hasRetail) continue;

                (DeliveryOrderCar doc, DeliveryOrder hdr)? actDo = null;
                if (cKey is not null && activeDoByCarOrVin.TryGetValue(cKey, out var foundDoByCar)) actDo = foundDoByCar;
                if (actDo is null && vKey is not null && activeDoByCarOrVin.TryGetValue(vKey, out var foundDo)) actDo = foundDo;

                var curDeal = relDeals?.OrderByDescending(x => x.dtl.FlagCurrent == "1").ThenByDescending(x => x.deal.DealDate).FirstOrDefault();
                if (actDo is not null && actDo.Value.doc.DeliveryOutDate != null && actDo.Value.doc.DeliveryOutDate <= today)
                {
                    var ownerDl = Clean(curDeal?.deal.DealerCodeBuyer) ?? Clean(curDeal?.deal.DealerCode) ?? Clean(actDo.Value.hdr.DealerCode) ?? Clean(car.DealerCode);
                    if (ownerDl is null || !targetDealers.ContainsKey(ownerDl)) continue;

                    if (curDeal is not null && curDeal.Value.deal.FlagInitDeal == "0")
                    {
                        if (curDeal.Value.dtl.DeliveryDate != null)
                            AddDealerBucket(ownerDl, mc, sc, cc, "BUYDEALER");
                    }
                    else
                    {
                        var received = actDo.Value.doc.DeliveryEndDate != null || curDeal?.dtl.DeliveryDate != null;
                        AddDealerBucket(ownerDl, mc, sc, cc, received ? "INSTOCK" : "ONWAY");
                    }
                }
                else
                {
                    if (vKey is not null && activeDcnbVins.Contains(vKey)) continue;
                    var dlCode = Clean(car.DealerCode);
                    if (dlCode is null || !targetDealers.ContainsKey(dlCode)) continue;

                    if (actDo is not null && actDo.Value.doc.DeliveryOutDate == null)
                        AddDealerBucket(dlCode, mc, sc, cc, "BOChuaXuatKho");
                    else if (!string.IsNullOrWhiteSpace(vKey) && (car.DeliveryStatus ?? "P") == "P")
                        AddDealerBucket(dlCode, mc, sc, cc, "BODangMapVIN");
                }
            }

            // 3) Kế hoạch dự kiến giao (Rpt_EstimateDeliveryPlan) trong phần còn lại của tháng
            var estBuckets = new Dictionary<(string dl, string m, string s, string extColor), (int qtyPlanMap, int qtyAvailMap)>();
            foreach (var ep in estPlans)
            {
                if (!targetDealers.ContainsKey(ep.DealerCode.Trim())) continue;
                if (ep.Date.Date < today || ep.Date.Date > monthEnd) continue;
                var k = (ep.DealerCode.Trim().ToUpperInvariant(), ep.ModelCode.Trim().ToUpperInvariant(),
                    (Clean(ep.SpecCode) ?? "").ToUpperInvariant(), (Clean(ep.ColorExtCode) ?? "").ToUpperInvariant());
                var cur = estBuckets.GetValueOrDefault(k);
                cur.qtyPlanMap += (int)(ep.Qty ?? 0m);
                cur.qtyAvailMap += (int)(ep.QtyCanMapVIN ?? 0m);
                estBuckets[k] = cur;
            }

            // 4) Hợp nhất toàn bộ bộ khóa có phát sinh (bao gồm Rpt_EstimateDeliveryPlan)
            var colorByExt = colors
                .Where(c => !string.IsNullOrWhiteSpace(c.ColorExtCode))
                .GroupBy(c => $"{c.ModelCode}|{c.ColorExtCode}", StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First().ColorCode, StringComparer.OrdinalIgnoreCase);
            var coveredEstKeys = dealerBuckets.Keys.Union(contractBuckets.Keys)
                .Select(k =>
                {
                    colorMap.TryGetValue($"{k.m}|{k.c}", out var colObj);
                    var ext = (Clean(colObj?.ColorExtCode) ?? k.c).ToUpperInvariant();
                    return (k.dl, k.m, k.s, ext);
                })
                .ToHashSet();
            var extraEstKeys = estBuckets.Keys
                .Where(ek => !coveredEstKeys.Contains(ek))
                .Select(ek =>
                {
                    var cc = colorByExt.TryGetValue($"{ek.m}|{ek.extColor}", out var mappedCc) ? mappedCc.ToUpperInvariant() : ek.extColor;
                    return (dl: ek.dl, m: ek.m, s: ek.s, c: cc);
                });
            var allKeys = dealerBuckets.Keys.Union(contractBuckets.Keys).Union(extraEstKeys).ToHashSet();
            var items = new List<object>();
            int idx = 0;

            foreach (var k in allKeys.OrderBy(x => x.dl).ThenBy(x => x.m).ThenBy(x => x.s).ThenBy(x => x.c))
            {
                if (!targetDealers.TryGetValue(k.dl, out var dlInfo)) continue;
                var dbk = dealerBuckets.GetValueOrDefault(k);
                var cbk = contractBuckets.GetValueOrDefault(k);

                var instock = HasFlag("INSTOCK") ? dbk.instock : 0;
                var onway = HasFlag("ONWAY") ? dbk.onway : 0;
                var buydealer = HasFlag("BUYDEALER") ? dbk.buydealer : 0;
                var boChuaXuat = HasFlag("BOChuaXuatKho") ? dbk.boChuaXuat : 0;
                var boMapVin = HasFlag("BODangMapVIN") ? dbk.boMapVin : 0;
                var totalDealer = instock + onway + buydealer + boChuaXuat + boMapVin;

                var s0014 = HasFlag("Stock0014") ? cbk.s0014 : 0;
                var s1530 = HasFlag("Stock1530") ? cbk.s1530 : 0;
                var s3160 = HasFlag("Stock3160") ? cbk.s3160 : 0;
                var s6190 = HasFlag("Stock6190") ? cbk.s6190 : 0;
                var s90 = HasFlag("StockGrt90") ? cbk.s90 : 0;
                var totalContract = s0014 + s1530 + s3160 + s6190 + s90;

                colorMap.TryGetValue($"{k.m}|{k.c}", out var colObj);
                var extCode = (Clean(colObj?.ColorExtCode) ?? k.c).ToUpperInvariant();
                var ebk = estBuckets.GetValueOrDefault((k.dl, k.m, k.s, extCode));

                var qtyMatchDlCtr = Math.Min(totalDealer, totalContract);
                var qtyCarDealer = Math.Max(0, totalDealer - totalContract);
                var qtyCarContract = Math.Max(0, totalContract - totalDealer);
                var qtyPlanDelivery = ebk.qtyPlanMap + ebk.qtyAvailMap;
                var qtyPlanMap = HasFlag("QtyPlanMap") ? ebk.qtyPlanMap : 0;
                var qtyAvailMap = HasFlag("QtyAvailMap") ? ebk.qtyAvailMap : 0;
                var qtyMatchByMonth = Math.Min(totalDealer + qtyPlanDelivery, totalContract);

                if (totalDealer == 0 && totalContract == 0 && qtyPlanDelivery == 0) continue;

                items.Add(new
                {
                    index = ++idx,
                    areaRootCode = dlInfo.areaRootCode,
                    areaName = dlInfo.areaRootName,
                    dealerCode = dlInfo.dealer.DealerCode,
                    dealerName = dlInfo.dealer.DealerName,
                    htcStaffInCharge = dlInfo.dealer.HTCStaffInCharge ?? "",
                    modelCode = k.m,
                    modelName = modelMap.GetValueOrDefault(k.m, k.m),
                    specCode = k.s,
                    specDescription = specMap.GetValueOrDefault(k.s, k.s),
                    colorExtCode = colObj?.ColorExtCode ?? k.c,
                    colorExtNameVN = colObj?.ColorExtNameVN ?? colObj?.ColorExtName ?? k.c,
                    instock,
                    onway,
                    buydealer,
                    boChuaXuatKho = boChuaXuat,
                    boDangMapVIN = boMapVin,
                    totalDealer,
                    stock0014 = s0014,
                    stock1530 = s1530,
                    stock3160 = s3160,
                    stock6190 = s6190,
                    stockGrt90 = s90,
                    totalContract,
                    qtyMatchDlCtr = HasFlag("QtyMatchDlCtr") ? qtyMatchDlCtr : 0,
                    qtyCarDealer = HasFlag("QtyCarDealer") ? qtyCarDealer : 0,
                    qtyCarContract = HasFlag("QtyCarContract") ? qtyCarContract : 0,
                    qtyPlanMap,
                    qtyAvailMap,
                    qtyPlanDelivery = HasFlag("QtyPlanDelivery") ? qtyPlanDelivery : 0,
                    qtyMatchByMonth = HasFlag("QtyMatchByMonth") ? qtyMatchByMonth : 0
                });
            }

            return Results.Ok(new
            {
                sourceMethod = isWh
                    ? "Rpt_MatchInvDealerAndContract_WH (BizHTC.Report.cs:31460)"
                    : "Rpt_MatchInvDealerAndContract (BizHTC.Report.cs:31237 & RptSQLQuery.cs:18101)",
                checkWH = isWh,
                count = items.Count,
                items
            });
        }).RequireAuthorization();

        // =========================================================================
        // W6-2: BÁO CÁO PHÂN BỔ XE THEO KHU VỰC — FrmRpt_CarAllocationByArea.cs
        // Nguồn LIVE: BizHTC.Report.cs:29549,30158 (Rpt_CarAllocationByArea_Get_Main/_RealTime_Main)
        // =========================================================================

        app.MapGet("/api/mod/reports/car-allocation-by-area", async (
            AppDbContext db, ITenantContext t,
            string? rptMonth,
            bool? checkWH) =>
        {
            var isWh = checkWH == true;
            if (!TryParseMonth(rptMonth, out var monthStart))
            {
                return Results.BadRequest(new
                {
                    error = isWh ? "ErrHTC.Rpt_CarAllocationByArea_Get_WH" : "ErrHTC.Rpt_CarAllocationByArea_Get_Main",
                    message = "Tháng báo cáo không được trống hoặc sai định dạng (yyyy-MM)!"
                });
            }

            var today = DateTime.Today;
            var lastPrevMonth = new DateTime(today.Year, today.Month, 1).AddDays(-1);
            var isRealTime = monthStart > lastPrevMonth;

            var models = await db.CarModelStds.Where(m => m.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var specs = await db.CarSpecs.Where(s => s.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var modelMap = models.GroupBy(m => m.ModelCode, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First().ModelName ?? g.Key, StringComparer.OrdinalIgnoreCase);
            var specMap = specs.GroupBy(s => s.SpecCode, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First().SpecDesc ?? g.Key, StringComparer.OrdinalIgnoreCase);

            var items = new List<object>();
            int idx = 0;

            if (!isRealTime)
            {
                // Đọc snapshot từ Rpt_CarAllocationByArea (BizHTC.Report.cs:30158)
                var snaps = await db.RptCarAllocationByAreas
                    .Where(r => r.OrgId == t.OrgId && r.RptDate.Year == monthStart.Year && r.RptDate.Month == monthStart.Month)
                    .OrderBy(r => r.ModelCode)
                    .ThenBy(r => r.SpecCode)
                    .AsNoTracking().ToListAsync();

                foreach (var r in snaps)
                {
                    var mc = r.ModelCode ?? "";
                    var sc = r.SpecCode ?? "";
                    var slMapVin = r.SLMapVIN ?? 0m;
                    var slTonKho = r.SLTonKhoHT ?? 0m;
                    items.Add(new
                    {
                        index = ++idx,
                        modelCode = mc,
                        modelName = modelMap.GetValueOrDefault(mc, mc),
                        specCode = sc,
                        specDescription = specMap.GetValueOrDefault(sc, sc),
                        rptDate = r.RptDate.ToString("yyyy-MM-dd"),
                        slMapVINAreaMB = r.SLMapVINAreaMB ?? 0m,
                        slMapVINAreaMT = r.SLMapVINAreaMT ?? 0m,
                        slMapVINAreaMN = r.SLMapVINAreaMN ?? 0m,
                        slXePhanBOMB = r.SLXePhanBOMB ?? 0m,
                        slXePhanBOMT = r.SLXePhanBOMT ?? 0m,
                        slXePhanBOMN = r.SLXePhanBOMN ?? 0m,
                        slXeConThieuMB = r.SLXeConThieuMB ?? 0m,
                        slXeConThieuMT = r.SLXeConThieuMT ?? 0m,
                        slXeConThieuMN = r.SLXeConThieuMN ?? 0m,
                        slMapVIN = slMapVin,
                        slTonKhoHT = slTonKho,
                        slTong = slMapVin + slTonKho
                    });
                }
            }
            else
            {
                // Tính RealTime theo BizHTC.Report.cs:29549-29905
                var dtFrom = new DateTime(2022, 4, 1);
                var dtTo = monthStart.AddMonths(1).AddDays(-1).Date.AddHours(23).AddMinutes(59).AddSeconds(59);

                var allocs = await db.CarAllocationByAreas.Where(a => a.OrgId == t.OrgId && a.FlagActive == "1").OrderBy(a => a.ModelCode).ThenBy(a => a.SpecCode).AsNoTracking().ToListAsync();
                var cars = await db.CarVinMasters.Where(c => c.OrgId == t.OrgId).AsNoTracking().ToListAsync();
                var dealers = await db.Dealers.Where(d => d.OrgId == t.OrgId).AsNoTracking().ToListAsync();
                var provinces = await db.MstProvinces.Where(p => p.OrgId == t.OrgId).AsNoTracking().ToListAsync();
                var areas = await db.Areas.Where(a => a.OrgId == t.OrgId).AsNoTracking().ToListAsync();

                var areaByCode = areas.GroupBy(a => a.AreaCode, StringComparer.OrdinalIgnoreCase)
                    .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
                var provByCode = provinces.GroupBy(p => p.ProvinceCode, StringComparer.OrdinalIgnoreCase)
                    .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
                var dlAreaRoot = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (var dl in dealers)
                {
                    var pCode = Clean(dl.ProvinceCode);
                    var aCode = pCode is not null && provByCode.TryGetValue(pCode, out var pr) ? Clean(pr.AreaCode) : null;
                    var rCode = aCode is not null && areaByCode.TryGetValue(aCode, out var ar) ? (Clean(ar.AreaRootCode) ?? ar.AreaCode) : "";
                    dlAreaRoot[dl.DealerCode] = rCode.ToUpperInvariant();
                }

                var mapVinArea = new Dictionary<(string m, string s, string area), int>();
                var mapVinTotal = new Dictionary<(string m, string s), int>();
                var tonKhoHt = new Dictionary<(string m, string s), int>();

                foreach (var c in cars)
                {
                    var mc = (Clean(c.ModelCode) ?? "").ToUpperInvariant();
                    var sc = (Clean(c.ActualSpec) ?? Clean(c.SpecCode) ?? "").ToUpperInvariant();
                    if (mc.Length == 0 || sc.Length == 0) continue;

                    if (!string.IsNullOrWhiteSpace(c.VIN) && !string.IsNullOrWhiteSpace(c.CarId)
                        && c.MapVINDate.HasValue && c.MapVINDate.Value >= dtFrom && c.MapVINDate.Value <= dtTo)
                    {
                        var areaRoot = !string.IsNullOrWhiteSpace(c.DealerCode) && dlAreaRoot.TryGetValue(c.DealerCode.Trim(), out var ar) ? ar : "";
                        mapVinTotal[(mc, sc)] = mapVinTotal.GetValueOrDefault((mc, sc)) + 1;
                        if (areaRoot is "MB" or "MT" or "MN")
                            mapVinArea[(mc, sc, areaRoot)] = mapVinArea.GetValueOrDefault((mc, sc, areaRoot)) + 1;
                    }
                    else if (!string.IsNullOrWhiteSpace(c.VIN) && string.IsNullOrWhiteSpace(c.CarId) && !string.IsNullOrWhiteSpace(c.PackingListNo))
                    {
                        tonKhoHt[(mc, sc)] = tonKhoHt.GetValueOrDefault((mc, sc)) + 1;
                    }
                }

                foreach (var al in allocs)
                {
                    var mc = al.ModelCode.Trim().ToUpperInvariant();
                    var sc = al.SpecCode.Trim().ToUpperInvariant();
                    var slMap = (decimal)mapVinTotal.GetValueOrDefault((mc, sc));
                    var slTon = (decimal)tonKhoHt.GetValueOrDefault((mc, sc));
                    var slTong = slMap + slTon;

                    var mapMB = (decimal)mapVinArea.GetValueOrDefault((mc, sc, "MB"));
                    var mapMT = (decimal)mapVinArea.GetValueOrDefault((mc, sc, "MT"));
                    var mapMN = (decimal)mapVinArea.GetValueOrDefault((mc, sc, "MN"));

                    var pbMB = Math.Round(slTong * al.MBPercent / 100m, 2);
                    var pbMT = Math.Round(slTong * al.MTPercent / 100m, 2);
                    var pbMN = Math.Round(slTong * al.MNPercent / 100m, 2);

                    items.Add(new
                    {
                        index = ++idx,
                        modelCode = al.ModelCode,
                        modelName = modelMap.GetValueOrDefault(mc, al.ModelCode),
                        specCode = al.SpecCode,
                        specDescription = specMap.GetValueOrDefault(sc, al.SpecCode),
                        rptDate = dtTo.ToString("yyyy-MM-dd"),
                        slMapVINAreaMB = mapMB,
                        slMapVINAreaMT = mapMT,
                        slMapVINAreaMN = mapMN,
                        slXePhanBOMB = pbMB,
                        slXePhanBOMT = pbMT,
                        slXePhanBOMN = pbMN,
                        slXeConThieuMB = Math.Round(pbMB - mapMB, 2),
                        slXeConThieuMT = Math.Round(pbMT - mapMT, 2),
                        slXeConThieuMN = Math.Round(pbMN - mapMN, 2),
                        slMapVIN = slMap,
                        slTonKhoHT = slTon,
                        slTong
                    });
                }
            }

            return Results.Ok(new
            {
                sourceMethod = isRealTime
                    ? (isWh ? "Rpt_CarAllocationByArea_Get_RealTime_WH (BizHTC.Report.cs:30033)" : "Rpt_CarAllocationByArea_Get_RealTime_Main (BizHTC.Report.cs:29908)")
                    : (isWh ? "Rpt_CarAllocationByArea_Get_WH (BizHTC.Report.cs:30360)" : "Rpt_CarAllocationByArea_Get_Main (BizHTC.Report.cs:30276)"),
                mode = isRealTime ? "REALTIME" : "SNAPSHOT",
                rptMonth = monthStart.ToString("yyyy-MM"),
                checkWH = isWh,
                count = items.Count,
                items
            });
        }).RequireAuthorization();

        // =========================================================================
        // W6-3: BÁO CÁO CHỨNG CHỈ NHÂN VIÊN BÁN HÀNG — FrmRptSMCertificate.cs
        // Nguồn LIVE: BizHTC.zzzzCode.cs:16621 (Rpt_SMCertificate)
        // =========================================================================

        app.MapGet("/api/mod/reports/sm-certificate", async (
            AppDbContext db, ITenantContext t, ClaimsPrincipal user,
            string? hrMonth,
            string? dealerCode,
            string? userDealerCode) =>
        {
            if (!TryParseMonth(hrMonth, out var monthStart))
            {
                return Results.BadRequest(new
                {
                    error = "ErrHTC.Rpt_SMCertificate",
                    message = "Tháng báo cáo (hrMonth) bắt buộc nhập đúng định dạng yyyy-MM!"
                });
            }

            var (isHtc, effUserDealer) = ResolveDealerScope(user, userDealerCode);
            var reqDealer = Clean(dealerCode);
            if (GuardDealerScope(isHtc, effUserDealer, reqDealer, "ErrHTC") is { } denied)
                return denied;
            var effDealer = (!isHtc && effUserDealer is not null) ? effUserDealer : reqDealer;

            var headers = await db.HrSalesManOfMonths.Where(h => h.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var dtls = await db.HrSalesManOfMonthDtls.Where(d => d.OrgId == t.OrgId && d.SMFlagActive == "1").AsNoTracking().ToListAsync();
            var certs = await db.SalesManTypeCertificates.Where(c => c.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var dealers = await db.Dealers.Where(d => d.OrgId == t.OrgId && d.FlagActive == "1").AsNoTracking().ToListAsync();
            var provinces = await db.MstProvinces.Where(p => p.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var areas = await db.Areas.Where(a => a.OrgId == t.OrgId).AsNoTracking().ToListAsync();

            var validSmTypes = certs
                .Where(c => !string.Equals(Clean(c.CertificateCode), "NONE", StringComparison.OrdinalIgnoreCase))
                .Select(c => c.SMType.Trim())
                .ToHashSet(StringComparer.OrdinalIgnoreCase);

            var validCertPairs = certs
                .Where(c => validSmTypes.Contains(c.SMType.Trim()))
                .Select(c => $"{c.DepartmentCode.Trim().ToUpperInvariant()}|{c.SMType.Trim().ToUpperInvariant()}|{c.CertificateCode.Trim().ToUpperInvariant()}")
                .ToHashSet(StringComparer.OrdinalIgnoreCase);

            var hdrSet = headers
                .Where(h => h.HRMonth.HasValue && h.HRMonth.Value.Year == monthStart.Year && h.HRMonth.Value.Month == monthStart.Month
                    && !SmCertExcludedDealers.Contains(h.DealerCode.Trim()))
                .Select(h => h.DealerCode.Trim())
                .ToHashSet(StringComparer.OrdinalIgnoreCase);

            var dealerMap = dealers.GroupBy(d => d.DealerCode.Trim(), StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
            var provMap = provinces.GroupBy(p => p.ProvinceCode.Trim(), StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => Clean(g.First().AreaCode) ?? "", StringComparer.OrdinalIgnoreCase);
            var areaMap = areas.GroupBy(a => a.AreaCode.Trim(), StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First().AreaName, StringComparer.OrdinalIgnoreCase);

            var groups = new Dictionary<(string dl, string smType), (int total, int certified)>();
            foreach (var d in dtls)
            {
                if (!d.HRMonth.HasValue || d.HRMonth.Value.Year != monthStart.Year || d.HRMonth.Value.Month != monthStart.Month) continue;
                var dlCode = d.DealerCode.Trim();
                if (!hdrSet.Contains(dlCode)) continue;
                if (effDealer is not null && !string.Equals(dlCode, effDealer, StringComparison.OrdinalIgnoreCase)) continue;
                if (!dealerMap.ContainsKey(dlCode)) continue;

                var smType = Clean(d.SMType) ?? "";
                var dept = Clean(d.DepartmentCode) ?? "";
                var certCode = Clean(d.CertificateCode) ?? "NONE";
                if (!validSmTypes.Contains(smType)) continue;
                if (validCertPairs.Count > 0 && !validCertPairs.Contains($"{dept.ToUpperInvariant()}|{smType.ToUpperInvariant()}|{certCode.ToUpperInvariant()}"))
                    continue;

                var k = (dlCode.ToUpperInvariant(), smType.ToUpperInvariant());
                var cur = groups.GetValueOrDefault(k);
                cur.total++;
                if (!string.Equals(certCode, "NONE", StringComparison.OrdinalIgnoreCase)) cur.certified++;
                groups[k] = cur;
            }

            var smTypes = validSmTypes.OrderBy(x => x, StringComparer.OrdinalIgnoreCase).ToList();
            var items = new List<object>();
            var summaryByType = new Dictionary<string, (int total, int certified)>(StringComparer.OrdinalIgnoreCase);
            int idx = 0;

            foreach (var g in groups.OrderBy(x => x.Key.dl).ThenBy(x => x.Key.smType))
            {
                if (g.Value.total == 0) continue;
                var dl = dealerMap[g.Key.dl];
                var aCode = !string.IsNullOrWhiteSpace(dl.ProvinceCode) ? provMap.GetValueOrDefault(dl.ProvinceCode.Trim(), "") : "";
                var aName = aCode.Length > 0 ? areaMap.GetValueOrDefault(aCode, aCode) : "";
                var rate = (int)Math.Round(g.Value.certified * 100m / g.Value.total, 0, MidpointRounding.AwayFromZero);

                var sCur = summaryByType.GetValueOrDefault(g.Key.smType);
                sCur.total += g.Value.total;
                sCur.certified += g.Value.certified;
                summaryByType[g.Key.smType] = sCur;

                items.Add(new
                {
                    index = ++idx,
                    dealerCode = dl.DealerCode,
                    dealerName = dl.DealerName,
                    areaCode = aCode,
                    areaName = aName,
                    smType = g.Key.smType,
                    hrMonth = monthStart.ToString("yyyy-MM-dd"),
                    totalQtySM = g.Value.total,
                    totalQtySMOtherNone = g.Value.certified,
                    rate
                });
            }

            var summary = summaryByType.OrderBy(x => x.Key).Select(kv => new
            {
                smType = kv.Key,
                totalQtySM = kv.Value.total,
                totalQtySMOtherNone = kv.Value.certified,
                rate = kv.Value.total == 0 ? 0 : (int)Math.Round(kv.Value.certified * 100m / kv.Value.total, 0, MidpointRounding.AwayFromZero)
            }).ToList();

            return Results.Ok(new
            {
                sourceMethod = "Rpt_SMCertificate (BizHTC.zzzzCode.cs:16621)",
                hrMonth = monthStart.ToString("yyyy-MM"),
                smTypes,
                count = items.Count,
                items,
                summary
            });
        }).RequireAuthorization();

        // =========================================================================
        // W6-4: BÁO CÁO BIẾN ĐỘNG NHÂN SỰ THEO THÁNG — FrmReportHRSalesManOfMonth.cs
        // Nguồn LIVE: BizHTC.zzzzCode.cs:14509,15921 (Rpt_HRSalesMan_TypeDealer/_TypeArea)
        // =========================================================================

        app.MapGet("/api/mod/reports/hr-salesman-month/lookups", async (
            AppDbContext db, ITenantContext t, ClaimsPrincipal user, string? userDealerCode) =>
        {
            var (isHtc, effUserDealer) = ResolveDealerScope(user, userDealerCode);
            var dealers = await db.Dealers
                .Where(d => d.OrgId == t.OrgId && d.FlagActive == "1")
                .OrderBy(d => d.DealerCode)
                .AsNoTracking().ToListAsync();
            if (!isHtc && effUserDealer is not null)
                dealers = dealers.Where(d => string.Equals(d.DealerCode, effUserDealer, StringComparison.OrdinalIgnoreCase)).ToList();

            var areas = await db.Areas
                .Where(a => a.OrgId == t.OrgId && a.Status == "1")
                .OrderBy(a => a.AreaCode)
                .Select(a => new { a.AreaCode, a.AreaName, a.Level })
                .ToListAsync();

            var smTypes = await db.SalesManTypes
                .Where(s => s.OrgId == t.OrgId && s.FlagActive == "1")
                .OrderBy(s => s.SMType)
                .Select(s => new { s.SMType, smTypeName = s.SMTypeName ?? s.SMType })
                .ToListAsync();

            return Results.Ok(new
            {
                isHtc,
                lockedDealerCode = isHtc ? null : effUserDealer,
                dealers = dealers.Select(d => new { d.DealerCode, d.DealerName }).ToList(),
                areas,
                smTypes
            });
        }).RequireAuthorization();

        app.MapGet("/api/mod/reports/hr-salesman-month", async (
            AppDbContext db, ITenantContext t, ClaimsPrincipal user,
            string? reportType,
            string? dealerCode,
            string? areaCode,
            string? smType,
            string? hrMonthFrom,
            string? hrMonthTo,
            string? userDealerCode) =>
        {
            var mode = string.Equals(Clean(reportType), "AREA", StringComparison.OrdinalIgnoreCase) ? "AREA" : "DEALER";
            var errCode = mode == "AREA" ? "ErrHTC.Rpt_HRSalesMan_TypeArea" : "ErrHTC.Rpt_HRSalesMan_TypeDealer";

            if (!TryParseMonth(hrMonthFrom, out var mFrom) || !TryParseMonth(hrMonthTo, out var mTo))
            {
                return Results.BadRequest(new
                {
                    error = errCode,
                    message = "Chưa nhập tháng bắt đầu / tháng kết thúc tìm kiếm (yyyy-MM)!"
                });
            }

            var monthNumber = (mTo.Month - mFrom.Month) + 12 * (mTo.Year - mFrom.Year);
            if (monthNumber < 0 || monthNumber > 12)
            {
                return Results.BadRequest(new
                {
                    error = errCode,
                    message = monthNumber < 0 ? "Tháng bắt đầu phải nhỏ hơn hoặc bằng tháng kết thúc!" : "Số tháng tìm kiếm không được vượt quá 12 tháng!"
                });
            }

            var reqArea = Clean(areaCode);
            if (mode == "AREA" && reqArea is null)
            {
                return Results.BadRequest(new
                {
                    error = errCode,
                    message = "Chưa chọn khu vực!"
                });
            }

            var (isHtc, effUserDealer) = ResolveDealerScope(user, userDealerCode);
            if (mode == "AREA" && !isHtc)
            {
                return Results.Json(new
                {
                    error = "ErrHTC.CommonAppData_MstDealerCannotAccess",
                    message = $"Tài khoản đại lý {effUserDealer} không được phép tra cứu báo cáo theo khu vực!"
                }, statusCode: 403);
            }
            var reqDealer = Clean(dealerCode);
            if (GuardDealerScope(isHtc, effUserDealer, reqDealer, "ErrHTC") is { } denied)
                return denied;
            var effDealer = (!isHtc && effUserDealer is not null) ? effUserDealer : reqDealer;
            var reqSmType = Clean(smType);

            var headers = await db.HrSalesManOfMonths.Where(h => h.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var dtls = await db.HrSalesManOfMonthDtls.Where(d => d.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var dealers = await db.Dealers.Where(d => d.OrgId == t.OrgId && d.FlagActive == "1").AsNoTracking().ToListAsync();
            var provinces = await db.MstProvinces.Where(p => p.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var areas = await db.Areas.Where(a => a.OrgId == t.OrgId).AsNoTracking().ToListAsync();

            var hdrKeys = headers
                .Where(h => h.HRMonth.HasValue)
                .Select(h => $"{h.DealerCode.Trim().ToUpperInvariant()}|{h.HRMonth!.Value:yyyy-MM}")
                .ToHashSet(StringComparer.OrdinalIgnoreCase);

            var dealerMap = dealers.GroupBy(d => d.DealerCode.Trim(), StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
            var provMap = provinces.GroupBy(p => p.ProvinceCode.Trim(), StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => Clean(g.First().AreaCode) ?? "", StringComparer.OrdinalIgnoreCase);
            var areaMap = areas.GroupBy(a => a.AreaCode.Trim(), StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

            HashSet<string>? allowedAreas = null;
            if (mode == "AREA" && reqArea is not null)
            {
                allowedAreas = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { reqArea };
                foreach (var a in areas)
                {
                    if (string.Equals(Clean(a.AreaRootCode), reqArea, StringComparison.OrdinalIgnoreCase)
                        || string.Equals(Clean(a.AreaCode), reqArea, StringComparison.OrdinalIgnoreCase))
                        allowedAreas.Add(a.AreaCode);
                }
            }

            var noWorkFrom = mFrom.AddMonths(1);
            var noWorkTo = mTo.AddMonths(1);

            // Lưu (monthStr, code, smType) -> (working, noWorking)
            var buckets = new Dictionary<(string month, string code, string smType), (int working, int noWorking)>();

            foreach (var d in dtls)
            {
                if (!d.HRMonth.HasValue) continue;
                var dlCode = d.DealerCode.Trim();
                if (!dealerMap.TryGetValue(dlCode, out var dlObj)) continue;
                if (!hdrKeys.Contains($"{dlCode.ToUpperInvariant()}|{d.HRMonth.Value:yyyy-MM}")) continue;

                if (mode == "DEALER" && effDealer is not null && !string.Equals(dlCode, effDealer, StringComparison.OrdinalIgnoreCase)) continue;
                var dSmType = Clean(d.SMType) ?? "";
                if (reqSmType is not null && !string.Equals(dSmType, reqSmType, StringComparison.OrdinalIgnoreCase)) continue;

                var provCode = Clean(dlObj.ProvinceCode) ?? Clean(d.ProvinceCode) ?? "";
                var dArea = provCode.Length > 0 ? provMap.GetValueOrDefault(provCode, "") : "";
                if (mode == "AREA" && allowedAreas is not null && !allowedAreas.Contains(dArea)) continue;

                var dMonth = new DateTime(d.HRMonth.Value.Year, d.HRMonth.Value.Month, 1);
                var groupCode = mode == "AREA" ? reqArea! : (effDealer is null ? "ALL" : dlObj.DealerCode);
                var smKey = reqSmType is null ? "ALL" : dSmType;

                if (dMonth >= mFrom && dMonth <= mTo && d.SMStatus is "1" or "2")
                {
                    var k = (dMonth.ToString("yyyy-MM-01"), groupCode.ToUpperInvariant(), smKey.ToUpperInvariant());
                    var cur = buckets.GetValueOrDefault(k);
                    cur.working++;
                    buckets[k] = cur;
                }
                else if (dMonth >= noWorkFrom && dMonth <= noWorkTo && d.SMStatus == "0")
                {
                    // Nghỉ việc ở tháng T+1 được quy về kỳ báo cáo T (DATEADD(Month, -1, HRMonth))
                    var repMonth = dMonth.AddMonths(-1);
                    var k = (repMonth.ToString("yyyy-MM-01"), groupCode.ToUpperInvariant(), smKey.ToUpperInvariant());
                    var cur = buckets.GetValueOrDefault(k);
                    cur.noWorking++;
                    buckets[k] = cur;
                }
            }

            var items = new List<object>();
            int idx = 0;
            for (var m = mFrom; m <= mTo; m = m.AddMonths(1))
            {
                var mStr = m.ToString("yyyy-MM-01");
                var matched = buckets.Where(kv => kv.Key.month == mStr).ToList();
                if (matched.Count == 0)
                {
                    var code = mode == "AREA" ? reqArea! : (effDealer ?? "ALL");
                    var name = mode == "AREA"
                        ? (areaMap.GetValueOrDefault(reqArea!, null)?.AreaName ?? reqArea!)
                        : (effDealer is null ? "Tất cả" : (dealerMap.GetValueOrDefault(effDealer)?.DealerName ?? effDealer));
                    items.Add(new
                    {
                        index = ++idx,
                        reportType = mode,
                        code,
                        name,
                        smType = reqSmType ?? "ALL",
                        hrMonth = mStr,
                        totalQtySMWorking = 0,
                        totalQtySMNoWorking = 0,
                        ratio = 0.0
                    });
                }
                else
                {
                    foreach (var kv in matched.OrderBy(x => x.Key.code).ThenBy(x => x.Key.smType))
                    {
                        var w = kv.Value.working;
                        var nw = kv.Value.noWorking;
                        var ratio = w > 0 ? Math.Round(nw * 100.0 / w, 2) : 0.0;
                        var name = mode == "AREA"
                            ? (areaMap.GetValueOrDefault(reqArea!, null)?.AreaName ?? reqArea!)
                            : (kv.Key.code == "ALL" ? "Tất cả" : (dealerMap.GetValueOrDefault(kv.Key.code)?.DealerName ?? kv.Key.code));
                        items.Add(new
                        {
                            index = ++idx,
                            reportType = mode,
                            code = kv.Key.code,
                            name,
                            smType = kv.Key.smType,
                            hrMonth = mStr,
                            totalQtySMWorking = w,
                            totalQtySMNoWorking = nw,
                            ratio
                        });
                    }
                }
            }

            return Results.Ok(new
            {
                sourceMethod = mode == "AREA"
                    ? "Rpt_HRSalesMan_TypeArea_New20230306 (BizHTC.zzzzCode.cs:15921)"
                    : "Rpt_HRSalesMan_TypeDealer_New20230306 (BizHTC.zzzzCode.cs:14509)",
                reportType = mode,
                count = items.Count,
                items
            });
        }).RequireAuthorization();

        // =========================================================================
        // W6-5: BÁO CÁO TỔNG HỢP KẾ HOẠCH KINH DOANH ĐẠI LÝ — FrmBCTongHopKHKinhDoanhDL.cs
        // Nguồn LIVE: BizHTC.zTemp.cs:45692,45947 (Rpt_BusinessPlan_Summary)
        // =========================================================================

        app.MapGet("/api/mod/reports/business-plan-summary/lookups", async (
            AppDbContext db, ITenantContext t, ClaimsPrincipal user, string? userDealerCode) =>
        {
            var (isHtc, effUserDealer) = ResolveDealerScope(user, userDealerCode);
            var dealers = await db.Dealers
                .Where(d => d.OrgId == t.OrgId && d.FlagActive == "1")
                .OrderBy(d => d.DealerCode)
                .AsNoTracking().ToListAsync();
            if (!isHtc && effUserDealer is not null)
                dealers = dealers.Where(d => string.Equals(d.DealerCode, effUserDealer, StringComparison.OrdinalIgnoreCase)).ToList();

            return Results.Ok(new
            {
                isHtc,
                lockedDealerCode = isHtc ? null : effUserDealer,
                dealers = dealers.Select(d => new { d.DealerCode, d.DealerName }).ToList()
            });
        }).RequireAuthorization();

        app.MapGet("/api/mod/reports/business-plan-summary", async (
            AppDbContext db, ITenantContext t, ClaimsPrincipal user,
            string? dealerCode,
            string? status,
            string? version,
            int? yearPlan,
            int? timesPlan,
            bool? getAppCustomer,
            bool? checkWH,
            string? userDealerCode) =>
        {
            var isWh = checkWH == true;
            var appCus = getAppCustomer == true;
            var st = Clean(status);
            var ver = Clean(version);

            if (!yearPlan.HasValue || yearPlan.Value < 2000 || yearPlan.Value > 2100)
            {
                return Results.BadRequest(new
                {
                    error = "ErrHTC.Rpt_BusinessPlan_SummaryX_InvalidYearPlan",
                    message = "Năm kế hoạch không hợp lệ!"
                });
            }

            if (!appCus)
            {
                if (st is null)
                {
                    return Results.BadRequest(new
                    {
                        error = "ErrHTC.Rpt_BusinessPlan_SummaryX_InvalidBusinessPlanStatus",
                        message = "Trạng thái kế hoạch kinh doanh bắt buộc nhập!"
                    });
                }
                if (ver is null)
                {
                    return Results.BadRequest(new
                    {
                        error = isWh ? "ErrHTC.Rpt_BusinessPlan_Summary_WH" : "ErrHTC.Rpt_BusinessPlan_Summary",
                        message = "Phiên bản (INIT/ACTUAL) bắt buộc nhập!"
                    });
                }
                if (!timesPlan.HasValue
                    && !string.Equals(st, "P", StringComparison.OrdinalIgnoreCase)
                    && !(string.Equals(st, "A2", StringComparison.OrdinalIgnoreCase) && string.Equals(ver, "ACTUAL", StringComparison.OrdinalIgnoreCase)))
                {
                    return Results.BadRequest(new
                    {
                        error = "ErrHTC.Rpt_BusinessPlan_SummaryX_InvalidTimesPlan",
                        message = "Lần lập kế hoạch (TimesPlan) bắt buộc nhập!"
                    });
                }
            }

            var (isHtc, effUserDealer) = ResolveDealerScope(user, userDealerCode);
            var reqDealer = Clean(dealerCode);
            if (GuardDealerScope(isHtc, effUserDealer, reqDealer, "ErrHTC") is { } denied)
                return denied;
            var effDealer = (!isHtc && effUserDealer is not null) ? effUserDealer : reqDealer;

            var headers = await db.BusinessPlanHeaders.Where(h => h.OrgId == t.OrgId && h.YearPlan == yearPlan.Value).AsNoTracking().ToListAsync();
            var dtls = await db.BusinessPlanDtls.Where(d => d.OrgId == t.OrgId && d.YearPlan == yearPlan.Value).AsNoTracking().ToListAsync();
            var dealers = await db.Dealers.Where(d => d.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var provinces = await db.MstProvinces.Where(p => p.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var areas = await db.Areas.Where(a => a.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var models = await db.CarModelStds.Where(m => m.OrgId == t.OrgId).AsNoTracking().ToListAsync();

            var dealerMap = dealers.GroupBy(d => d.DealerCode.Trim(), StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
            var provMap = provinces.GroupBy(p => p.ProvinceCode.Trim(), StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => Clean(g.First().AreaCode) ?? "", StringComparer.OrdinalIgnoreCase);
            var areaMap = areas.GroupBy(a => a.AreaCode.Trim(), StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
            var modelMap = models.GroupBy(m => m.ModelCode.Trim(), StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First().ModelName ?? g.Key, StringComparer.OrdinalIgnoreCase);

            var filteredHeaders = headers.Where(h =>
                (effDealer is null || string.Equals(h.DealerCode, effDealer, StringComparison.OrdinalIgnoreCase))
                && (st is null || string.Equals(h.Status, st, StringComparison.OrdinalIgnoreCase))
                && (ver is null || string.Equals(h.Version, ver, StringComparison.OrdinalIgnoreCase))
                && (!timesPlan.HasValue || h.TimesPlan == timesPlan.Value))
                .ToDictionary(h => h.BusinessPlanCode, StringComparer.OrdinalIgnoreCase);

            var pivotMap = new Dictionary<(string dl, string model, string planType), decimal[]>();
            foreach (var dtl in dtls)
            {
                if (!filteredHeaders.TryGetValue(dtl.BusinessPlanCode, out var hdr)) continue;

                void AddSeries(string planType, decimal[] mVals)
                {
                    var k = (hdr.DealerCode.Trim().ToUpperInvariant(), dtl.ModelCode.Trim().ToUpperInvariant(), planType);
                    if (!pivotMap.TryGetValue(k, out var acc)) pivotMap[k] = acc = new decimal[12];
                    for (int i = 0; i < 12; i++) acc[i] += mVals[i];
                }

                AddSeries("RETAIL", new[] { dtl.Rtl_QtyM1, dtl.Rtl_QtyM2, dtl.Rtl_QtyM3, dtl.Rtl_QtyM4, dtl.Rtl_QtyM5, dtl.Rtl_QtyM6, dtl.Rtl_QtyM7, dtl.Rtl_QtyM8, dtl.Rtl_QtyM9, dtl.Rtl_QtyM10, dtl.Rtl_QtyM11, dtl.Rtl_QtyM12 });
                AddSeries("ORDER", new[] { dtl.Ord_QtyM1, dtl.Ord_QtyM2, dtl.Ord_QtyM3, dtl.Ord_QtyM4, dtl.Ord_QtyM5, dtl.Ord_QtyM6, dtl.Ord_QtyM7, dtl.Ord_QtyM8, dtl.Ord_QtyM9, dtl.Ord_QtyM10, dtl.Ord_QtyM11, dtl.Ord_QtyM12 });
                AddSeries("BO", new[] { dtl.BO_QtyM1, dtl.BO_QtyM2, dtl.BO_QtyM3, dtl.BO_QtyM4, dtl.BO_QtyM5, dtl.BO_QtyM6, dtl.BO_QtyM7, dtl.BO_QtyM8, dtl.BO_QtyM9, dtl.BO_QtyM10, dtl.BO_QtyM11, dtl.BO_QtyM12 });
            }

            var items = new List<object>();
            int idx = 0;
            foreach (var kv in pivotMap.OrderBy(x => x.Key.dl).ThenBy(x => x.Key.model).ThenBy(x => x.Key.planType))
            {
                dealerMap.TryGetValue(kv.Key.dl, out var dl);
                var provArea = dl?.ProvinceCode is not null ? provMap.GetValueOrDefault(dl.ProvinceCode.Trim(), "") : "";
                var areaObj = provArea.Length > 0 ? areaMap.GetValueOrDefault(provArea) : null;
                var areaCodeDealer = areaObj is null ? "" : (areaObj.Level == 3 ? (areaObj.AreaRootCode ?? areaObj.AreaCode) : areaObj.AreaCode);
                var areaNameDealer = areaCodeDealer.Length > 0 && areaMap.TryGetValue(areaCodeDealer, out var a2) ? a2.AreaName : areaCodeDealer;
                var m = kv.Value;

                items.Add(new
                {
                    index = ++idx,
                    dealerCode = dl?.DealerCode ?? kv.Key.dl,
                    dealerName = dl?.DealerName ?? kv.Key.dl,
                    areaCodeDealer,
                    areaNameDealer,
                    htcStaffInCharge = dl?.HTCStaffInCharge ?? "",
                    modelCode = kv.Key.model,
                    modelName = modelMap.GetValueOrDefault(kv.Key.model, kv.Key.model),
                    planType = kv.Key.planType,
                    planTypeText = kv.Key.planType switch { "RETAIL" => "Bán lẻ", "ORDER" => "Đặt hàng", _ => "Back-Order" },
                    m01 = m[0], m02 = m[1], m03 = m[2], m04 = m[3], m05 = m[4], m06 = m[5],
                    m07 = m[6], m08 = m[7], m09 = m[8], m10 = m[9], m11 = m[10], m12 = m[11],
                    totalYear = m.Sum()
                });
            }

            return Results.Ok(new
            {
                sourceMethod = isWh ? "Rpt_BusinessPlan_Summary_WH (BizHTC.zTemp.cs:45820)" : "Rpt_BusinessPlan_Summary (BizHTC.zTemp.cs:45692)",
                checkWH = isWh,
                yearPlan = yearPlan.Value,
                count = items.Count,
                items
            });
        }).RequireAuthorization();

        // =========================================================================
        // W6-6 & W6-7: BÁO CÁO TỒN KHO PHỤ TÙNG (ĐẠI LÝ & HTC)
        // - FrmReportStockBalance.cs -> /stock-balance
        // - FrmReportStockBalanceHTC.cs -> /stock-balance-htc
        // Nguồn LIVE: BizCarSv.Inventory.Report.cs:2668,3748
        // =========================================================================

        app.MapGet("/api/mod/reports/stock-balance", async (
            AppDbContext db, ITenantContext t, ClaimsPrincipal user,
            string? dealerCode,
            DateTime? toDate,
            string? partCode,
            bool? sumLocation,
            bool? checkWH,
            string? userDealerCode) =>
        {
            return await ExecuteStockBalanceReportAsync(
                db, t, user, dealerCode, toDate, partCode, sumLocation == true, checkWH == true, userDealerCode, requireDealerParam: false);
        }).RequireAuthorization();

        app.MapGet("/api/mod/reports/stock-balance-htc", async (
            AppDbContext db, ITenantContext t, ClaimsPrincipal user,
            string? dealerCode,
            DateTime? toDate,
            string? partCode,
            bool? sumLocation,
            bool? checkWH,
            string? userDealerCode) =>
        {
            return await ExecuteStockBalanceReportAsync(
                db, t, user, dealerCode, toDate, partCode, sumLocation == true, checkWH == true, userDealerCode, requireDealerParam: true);
        }).RequireAuthorization();

        // =========================================================================
        // W6-8: CẢNH BÁO TỒN KHO TỐI THIỂU TRẠM DỊCH VỤ — FrmRpt_InventoryBalance_StationInvQtyMin.cs
        // Nguồn LIVE: BizCarSv.ZTemp.cs:1151 (Rpt_InventoryBalance_StationInvQtyMin)
        // =========================================================================

        app.MapGet("/api/mod/reports/station-inv-qty-min/lookups", async (
            AppDbContext db, ITenantContext t, ClaimsPrincipal user, string? userDealerCode) =>
        {
            var (isHtc, effUserDealer) = ResolveDealerScope(user, userDealerCode);
            var dealers = await db.Dealers
                .Where(d => d.OrgId == t.OrgId && d.FlagActive == "1")
                .OrderBy(d => d.DealerCode)
                .AsNoTracking().ToListAsync();
            if (!isHtc && effUserDealer is not null)
                dealers = dealers.Where(d => string.Equals(d.DealerCode, effUserDealer, StringComparison.OrdinalIgnoreCase)).ToList();

            var boms = await db.Boms
                .Where(b => b.OrgId == t.OrgId && b.FlagActive == "1")
                .OrderBy(b => b.BomCode)
                .Select(b => new { b.BomCode, bomDesc = b.BOMDesc ?? b.ModelCode })
                .ToListAsync();

            return Results.Ok(new
            {
                isHtc,
                lockedDealerCode = isHtc ? null : effUserDealer,
                dealers = dealers.Select(d => new { d.DealerCode, d.DealerName }).ToList(),
                boms
            });
        }).RequireAuthorization();

        app.MapGet("/api/mod/reports/station-inv-qty-min", async (
            AppDbContext db, ITenantContext t, ClaimsPrincipal user,
            string? dealerCode,
            string? bomCode,
            string? userDealerCode) =>
        {
            var reqBom = Clean(bomCode);
            if (reqBom is null)
            {
                return Results.BadRequest(new
                {
                    error = "ErrCarSv.Rpt_InventoryBalance_StationInvQtyMin",
                    message = "Chưa chọn mã BOM!"
                });
            }

            var (isHtc, effUserDealer) = ResolveDealerScope(user, userDealerCode);
            var reqDealer = Clean(dealerCode);
            if (GuardDealerScope(isHtc, effUserDealer, reqDealer, "ErrCarSv") is { } denied)
                return denied;
            var effDealer = (!isHtc && effUserDealer is not null) ? effUserDealer : reqDealer;

            var bom = await db.Boms.FirstOrDefaultAsync(b => b.OrgId == t.OrgId && b.BomCode == reqBom);
            var bomLines = await db.BomLines.Where(l => l.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var matchedBomLines = bomLines.Where(l =>
                string.Equals(Clean(l.BOMCode), reqBom, StringComparison.OrdinalIgnoreCase)
                || (bom is not null && l.BomId == bom.Id)).ToList();

            var dealers = await db.Dealers.Where(d => d.OrgId == t.OrgId && d.FlagActive == "1").OrderBy(d => d.DealerCode).AsNoTracking().ToListAsync();
            if (effDealer is not null)
                dealers = dealers.Where(d => string.Equals(d.DealerCode, effDealer, StringComparison.OrdinalIgnoreCase)).ToList();

            var svcParts = await db.ServiceParts.Where(p => p.OrgId == t.OrgId && p.FlagActive == "1").AsNoTracking().ToListAsync();
            var partIdToCode = svcParts
                .Where(p => !string.IsNullOrWhiteSpace(p.DealerCode) && !string.IsNullOrWhiteSpace(p.PartID) && !string.IsNullOrWhiteSpace(p.PartCode))
                .GroupBy(p => (p.DealerCode!.Trim().ToUpperInvariant(), p.PartID!.Trim().ToUpperInvariant()))
                .ToDictionary(g => g.Key, g => g.First().PartCode.Trim().ToUpperInvariant());
            var balances = await db.SerInvStockBalances.Where(b => b.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var stockByDealerPart = new Dictionary<(string dl, string partCode), decimal>();
            foreach (var b in balances)
            {
                if (string.IsNullOrWhiteSpace(b.DealerCode) || string.IsNullOrWhiteSpace(b.PartID)) continue;
                var k = (b.DealerCode.Trim().ToUpperInvariant(), b.PartID.Trim().ToUpperInvariant());
                if (!partIdToCode.TryGetValue(k, out var pCode)) continue;
                var dpKey = (k.Item1, pCode);
                stockByDealerPart[dpKey] = stockByDealerPart.GetValueOrDefault(dpKey) + b.InStockQuantity;
            }

            var items = new List<object>();
            int idx = 0;
            foreach (var dl in dealers)
            {
                foreach (var bl in matchedBomLines)
                {
                    var pCode = Clean(bl.PartCode) ?? "";
                    if (pCode.Length == 0) continue;
                    var totalInStock = stockByDealerPart.GetValueOrDefault((dl.DealerCode.Trim().ToUpperInvariant(), pCode.ToUpperInvariant()));
                    items.Add(new
                    {
                        index = ++idx,
                        dealerCode = dl.DealerCode,
                        dealerName = dl.DealerName,
                        companyName = dl.CompanyName ?? dl.DealerName,
                        companyAddress = dl.CompanyAddress ?? dl.Address ?? "",
                        phoneNo = Clean(dl.DealerPhoneNo) ?? dl.Phone ?? "",
                        partCode = pCode,
                        partName = bl.PartName ?? pCode,
                        unit = bl.Unit ?? "",
                        qtyMin = bl.QtyMin,
                        totalInStockQuantity = totalInStock,
                        diffQty = totalInStock - bl.QtyMin,
                        belowMin = totalInStock < bl.QtyMin
                    });
                }
            }

            return Results.Ok(new
            {
                sourceMethod = "Rpt_InventoryBalance_StationInvQtyMin (BizCarSv.ZTemp.cs:1151)",
                bomCode = reqBom,
                count = items.Count,
                items
            });
        }).RequireAuthorization();

        // =========================================================================
        // W6-9: BÁO CÁO TỔNG HỢP DEALER NET PRICE (DNP) — FrmRpt_DealerNetPrice.cs
        // Nguồn LIVE: BizCarSv.Report.Special.Warranty.cs:4415,4597 (V20.2023.Release.V2)
        // =========================================================================

        app.MapGet("/api/mod/reports/dealer-net-price", async (
            AppDbContext db, ITenantContext t,
            DateTime? fromDate,
            DateTime? toDate) =>
        {
            if (fromDate.HasValue && toDate.HasValue && toDate.Value.Date < fromDate.Value.Date)
            {
                return Results.BadRequest(new
                {
                    error = "ErrCarSv.Rpt_DMSSer_DealerNetPrice_PartGet",
                    message = "Ngày bắt đầu phải nhỏ hơn hoặc bằng ngày kết thúc!"
                });
            }

            var (dtStart, dtEnd) = NormalizeDateRange(fromDate, toDate);
            var lastRpt = await db.RptDealerNetPrices
                .Where(r => r.OrgId == t.OrgId)
                .OrderByDescending(r => r.CreatedDateTime)
                .FirstOrDefaultAsync();

            var parts = await db.TstParts.Where(p => p.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var dnpMap = (await db.TstMstPartDnps.Where(d => d.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(d => d.TSTPartCode.Trim(), StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

            var items = new List<object>();
            int idx = 0;
            foreach (var p in parts.OrderBy(x => x.TSTPartCode))
            {
                var wPrice = p.TSTWarrantyPrice ?? 0m;
                if (wPrice <= 0m) continue;

                var luDt = p.LUDTime ?? p.UpdateDateTime ?? p.UpdatedAt;
                if (dtStart.HasValue && luDt < dtStart.Value) continue;
                if (dtEnd.HasValue && luDt > dtEnd.Value) continue;

                if (dnpMap.TryGetValue(p.TSTPartCode.Trim(), out var dnp) && dnp.TSTWarrantyPrice == p.TSTWarrantyPrice)
                    continue;

                var tstPrice = (int)Math.Round(wPrice / 100m, 0, MidpointRounding.AwayFromZero);
                items.Add(new
                {
                    index = ++idx,
                    tstPartCode = p.TSTPartCode,
                    tstPrice,
                    tstPriceBefore = p.TSTPriceBefore ?? 0m,
                    luDTime = p.LUDTime?.ToString("yyyy-MM-dd HH:mm:ss"),
                    luBy = p.LUBy ?? "",
                    vieName = p.VieName ?? "",
                    vat = p.VAT,
                    unit = p.Unit ?? "",
                    dateEffect = p.DateEffect?.ToString("yyyy-MM-dd"),
                    tstCost = p.TSTCost ?? 0m,
                    vieNameHTC = p.VieNameHTC ?? "",
                    tstWarrantyPrice = wPrice,
                    typeCode = p.TypeCode ?? p.PartType ?? "",
                    groupCode = p.GroupCode ?? p.PartGroup ?? "",
                    updateDateTime = p.UpdateDateTime?.ToString("yyyy-MM-dd HH:mm:ss"),
                    updateBy = p.UpdateBy ?? "",
                    minOrderQuantity = p.MinOrderQuantity ?? 0m,
                    remark = p.Remark ?? "",
                    engName = p.EngName ?? "",
                    tstUnit = p.TSTUnit ?? "",
                    tstUrgentPrice = wPrice
                });
            }

            return Results.Ok(new
            {
                sourceMethod = "Rpt_DMSSer_DealerNetPrice_PartGet (BizCarSv.Report.Special.Warranty.cs:4597)",
                lastRptDate = lastRpt?.CreatedDateTime.ToString("yyyy-MM-dd HH:mm:ss"),
                count = items.Count,
                items
            });
        }).RequireAuthorization();

        // =========================================================================
        // W6-10: BÁO CÁO CHI TIẾT ĐƠN HÀNG PHỤ TÙNG — FrmRpt_PartOrderDetail.cs
        // Nguồn LIVE: BizCarSv.Report.Special.Warranty.cs:5316,5384 (V20.2023.Release.V2)
        // =========================================================================

        app.MapGet("/api/mod/reports/part-order-detail", async (
            AppDbContext db, ITenantContext t, ClaimsPrincipal user,
            DateTime? fromDate,
            DateTime? toDate,
            string? dealerCode,
            string? userDealerCode) =>
        {
            if (fromDate.HasValue && toDate.HasValue && toDate.Value.Date < fromDate.Value.Date)
            {
                return Results.BadRequest(new
                {
                    error = "ErrCarSv.Rpt_DMSSer_PartsOrderDetail_PartGet",
                    message = "Ngày bắt đầu phải nhỏ hơn hoặc bằng ngày kết thúc!"
                });
            }

            var (isHtc, effUserDealer) = ResolveDealerScope(user, userDealerCode);
            var reqDealer = Clean(dealerCode);
            if (GuardDealerScope(isHtc, effUserDealer, reqDealer, "ErrCarSv") is { } denied)
                return denied;
            var effDealer = (!isHtc && effUserDealer is not null) ? effUserDealer : reqDealer;

            var (dtStart, dtEnd) = NormalizeDateRange(fromDate, toDate);
            var lastRpt = await db.RptPartsOrderDetails
                .Where(r => r.OrgId == t.OrgId)
                .OrderByDescending(r => r.CreatedDateTime)
                .FirstOrDefaultAsync();

            var orders = await db.OrderParts.Where(o => o.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var lines = await db.OrderPartLines.Where(l => l.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var parts = await db.ServiceParts.Where(p => p.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var sentParts = await db.RptPartsOrderDetailParts.Where(s => s.OrgId == t.OrgId).AsNoTracking().ToListAsync();

            var orderById = orders.ToDictionary(o => o.Id);
            var partById = parts.Where(p => !string.IsNullOrWhiteSpace(p.PartID))
                .GroupBy(p => p.PartID!.Trim(), StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
            var partByCode = parts.GroupBy(p => p.PartCode.Trim(), StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
            var sentKeys = sentParts
                .Select(s => $"{s.OrderPartNo.Trim().ToUpperInvariant()}|{s.PartID.Trim().ToUpperInvariant()}")
                .ToHashSet(StringComparer.OrdinalIgnoreCase);

            var items = new List<object>();
            int idx = 0;

            foreach (var ln in lines)
            {
                if (!orderById.TryGetValue(ln.OrderPartId, out var ord)) continue;
                if (effDealer is not null && !string.Equals(Clean(ord.DealerCode), effDealer, StringComparison.OrdinalIgnoreCase)) continue;
                if (!string.Equals(ord.OrderPartType, "TST", StringComparison.OrdinalIgnoreCase)) continue;
                if (!string.Equals(ord.DeliveryFormCode, "2", StringComparison.OrdinalIgnoreCase)) continue;
                if (ord.SupplierStatus is not ("2" or "4")) continue;
                if ((ln.QtyAppr ?? 0m) != ln.OrderQty) continue;

                var apprDt = ord.ApprovedDate ?? ord.SentAt;
                if (dtStart.HasValue && (!apprDt.HasValue || apprDt.Value < dtStart.Value)) continue;
                if (dtEnd.HasValue && (!apprDt.HasValue || apprDt.Value > dtEnd.Value)) continue;

                ServicePart? sp = null;
                if (!string.IsNullOrWhiteSpace(ln.PartID)) partById.TryGetValue(ln.PartID.Trim(), out sp);
                if (sp is null && !string.IsNullOrWhiteSpace(ln.PartCode)) partByCode.TryGetValue(ln.PartCode.Trim(), out sp);

                var partId = Clean(ln.PartID) ?? Clean(sp?.PartID) ?? Clean(ln.PartCode) ?? "";
                var orderSupplierNo = Clean(ord.OrderSuppierNo) ?? ord.OrderPartNo;
                if (sentKeys.Contains($"{orderSupplierNo.ToUpperInvariant()}|{partId.ToUpperInvariant()}"))
                    continue;

                var priceVat = (int)Math.Round((ln.UPAfterDc ?? 0m) * 0.01m, 0, MidpointRounding.AwayFromZero);
                var amount = Math.Round(ln.Price * (1m + (ln.VAT ?? 0m)), 2, MidpointRounding.AwayFromZero);

                items.Add(new
                {
                    index = ++idx,
                    orderPartNo = orderSupplierNo,
                    partID = partId,
                    partCode = sp?.PartCode ?? ln.PartCode,
                    vieName = sp?.PartName ?? ln.PartName ?? "",
                    engName = sp?.EngName ?? "",
                    unit = sp?.Unit ?? ln.Unit ?? "",
                    dealerCode = ord.DealerCode ?? "",
                    approvedDate = apprDt?.ToString("yyyy-MM-dd HH:mm:ss"),
                    priceVAT = priceVat,
                    quantity = ln.QtyAppr ?? 0m,
                    orderPartType = ord.OrderPartType ?? "",
                    amount
                });
            }

            return Results.Ok(new
            {
                sourceMethod = "Rpt_DMSSer_PartsOrderDetail_PartGet (BizCarSv.Report.Special.Warranty.cs:5384)",
                lastRptDate = lastRpt?.CreatedDateTime.ToString("yyyy-MM-dd HH:mm:ss"),
                count = items.Count,
                items
            });
        }).RequireAuthorization();
    }

    private static async Task<IResult> ExecuteStockBalanceReportAsync(
        AppDbContext db, ITenantContext t, ClaimsPrincipal user,
        string? dealerCode, DateTime? toDate, string? partCode,
        bool sumLocation, bool isWh, string? userDealerCode, bool requireDealerParam)
    {
        var (isHtc, effUserDealer) = ResolveDealerScope(user, userDealerCode);
        var reqDealer = Clean(dealerCode);
        if (GuardDealerScope(isHtc, effUserDealer, reqDealer, "ErrCarSv") is { } denied)
            return denied;

        var effDealer = (!isHtc && effUserDealer is not null) ? effUserDealer : reqDealer;
        if (requireDealerParam && string.IsNullOrWhiteSpace(effDealer))
        {
            var errCode = isWh
                ? (sumLocation ? "ErrCarSv_WH.Ser_InvReportBalanceRpt_SumLocation_WH" : "ErrCarSv_WH.Ser_InvReportBalanceRpt_WH")
                : (sumLocation ? "ErrCarSv.Ser_InvReportBalanceRpt_SumLocation" : "ErrCarSv.Ser_InvReportBalanceRpt");
            return Results.BadRequest(new { error = errCode, message = "Chưa chọn đại lý!" });
        }

        var dtTo = (toDate ?? DateTime.Today).Date;
        var dtToNext = dtTo.AddDays(1);
        var partTokens = (partCode ?? "")
            .Split(new[] { '|', ',', ';' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .ToList();

        var mccParams = await db.MstParams
            .Where(p => p.OrgId == t.OrgId && p.ParamCode == "MCC" && p.ParamType == "MCC")
            .AsNoTracking().ToListAsync();
        var mccByDealer = mccParams.GroupBy(p => p.DealerCode, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => (g.First().ParamValue ?? "").Trim().ToUpperInvariant(), StringComparer.OrdinalIgnoreCase);

        var parts = await db.ServiceParts.Where(p => p.OrgId == t.OrgId && p.FlagActive == "1").ToListAsync();
        var partTypes = await db.SerPartTypes.Where(pt => pt.OrgId == t.OrgId).ToListAsync();
        var locations = await db.SerMstLocations.Where(l => l.OrgId == t.OrgId).AsNoTracking().ToListAsync();
        var instances = await db.PartInstances.Where(pi => pi.OrgId == t.OrgId).ToListAsync();
        var stockIns = await db.ServiceStockIns.Where(si => si.OrgId == t.OrgId).ToListAsync();
        var stockInLines = await db.ServiceStockInLines.Where(l => l.OrgId == t.OrgId).ToListAsync();
        var stockOuts = await db.ServiceStockOuts.Where(so => so.OrgId == t.OrgId).ToListAsync();
        var partStockOuts = await db.PartStockOuts.Where(so => so.OrgId == t.OrgId).ToListAsync();

        var partTypeMap = partTypes.ToDictionary(pt => pt.Id, pt => pt.TypeName);
        var locById = locations.Where(l => !string.IsNullOrWhiteSpace(l.LocationID))
            .GroupBy(l => l.LocationID!.Trim(), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First().LocationCode ?? g.Key, StringComparer.OrdinalIgnoreCase);
        var siById = stockIns.ToDictionary(s => s.Id);
        var soStatusById = stockOuts.ToDictionary(s => s.Id, s => s.Status);
        var psoStatusById = partStockOuts.ToDictionary(s => s.Id, s => s.Status);

        var partByDealerCode = new Dictionary<(string dl, string code), ServicePart>();
        var partByDealerId = new Dictionary<(string dl, string pid), ServicePart>();

        foreach (var p in parts)
        {
            var dl = (Clean(p.DealerCode) ?? "").ToUpperInvariant();
            partByDealerCode[(dl, p.PartCode.Trim().ToUpperInvariant())] = p;
            if (!string.IsNullOrWhiteSpace(p.PartID))
                partByDealerId[(dl, p.PartID.Trim().ToUpperInvariant())] = p;
        }

        // Gom theo (DealerCode, PartCode, LocationID)
        var buckets = new Dictionary<(string dl, string partCode, string locId), (decimal slc, decimal tgc, DateTime? lastIn, ServicePart part)>();
        var today = DateTime.Today;

        foreach (var pi in instances)
        {
            if (pi.Status is "4" or "5") continue;
            if (string.IsNullOrWhiteSpace(pi.LocationID)) continue;
            var dlCode = Clean(pi.DealerCode) ?? "";
            if (effDealer is not null && !string.Equals(dlCode, effDealer, StringComparison.OrdinalIgnoreCase)) continue;

            var dlKey = dlCode.ToUpperInvariant();
            ServicePart? part = null;
            if (!string.IsNullOrWhiteSpace(pi.PartID))
                partByDealerId.TryGetValue((dlKey, pi.PartID.Trim().ToUpperInvariant()), out part);
            if (part is null && !string.IsNullOrWhiteSpace(pi.PartCode))
                partByDealerCode.TryGetValue((dlKey, pi.PartCode.Trim().ToUpperInvariant()), out part);
            if (part is null) continue;

            if (partTokens.Count > 0)
            {
                var matched = sumLocation
                    ? partTokens.Any(tok => part.PartCode.Contains(tok, StringComparison.OrdinalIgnoreCase))
                    : partTokens.Any(tok => string.Equals(part.PartCode, tok, StringComparison.OrdinalIgnoreCase)
                        || part.PartCode.Contains(tok, StringComparison.OrdinalIgnoreCase));
                if (!matched) continue;
            }

            var locKey = Clean(pi.LocationID) ?? "";
            var locCode = locKey.Length > 0 && locById.TryGetValue(locKey, out var lc) ? lc : locKey;
            var inLine = pi.StockInId.HasValue
                ? stockInLines.FirstOrDefault(si => si.ServiceStockInId == pi.StockInId.Value
                    && (
                        (!string.IsNullOrWhiteSpace(si.PartID) && !string.IsNullOrWhiteSpace(part.PartID) && string.Equals(si.PartID.Trim(), part.PartID.Trim(), StringComparison.OrdinalIgnoreCase))
                        || string.Equals(si.PartCode, part.PartCode, StringComparison.OrdinalIgnoreCase)
                    )
                    && (
                        locKey.Length == 0
                        || string.Equals(Clean(si.ActualLocationCode), locKey, StringComparison.OrdinalIgnoreCase)
                        || string.Equals(Clean(si.ActualLocationCode), locCode, StringComparison.OrdinalIgnoreCase)
                    ))
                  ?? stockInLines.FirstOrDefault(si => si.ServiceStockInId == pi.StockInId.Value
                      && string.Equals(si.PartCode, part.PartCode, StringComparison.OrdinalIgnoreCase))
                : null;

            var isFifo = !mccByDealer.TryGetValue(dlCode, out var mccVal) || mccVal == "FIFO";
            var unitIn = inLine?.Price ?? pi.SIPrice ?? 0m;
            var inVat = pi.SIVAT ?? 0m;
            var val = isFifo ? pi.Quantity * unitIn * (1m + inVat * 0.01m) : 0m;

            decimal dQty = 0m, dVal = 0m;
            if (pi.DateIn.HasValue && pi.DateIn.Value < dtToNext)
            {
                dQty += pi.Quantity;
                dVal += val;
            }
            var outCancelled = pi.StockOutId.HasValue
                && ((soStatusById.TryGetValue(pi.StockOutId.Value, out var soSt) && soSt is "4" or "5")
                 || (psoStatusById.TryGetValue(pi.StockOutId.Value, out var psoSt) && psoSt is "4" or "5"));
            if (!outCancelled && pi.Status == "2" && pi.DateOut.HasValue && pi.DateOut.Value < dtToNext)
            {
                dQty -= pi.Quantity;
                dVal -= val;
            }

            DateTime? inDt = pi.StockInId.HasValue && siById.TryGetValue(pi.StockInId.Value, out var siHdr)
                ? (siHdr.StockInDate ?? pi.DateIn)
                : pi.DateIn;

            var bKey = (dlKey, part.PartCode.Trim().ToUpperInvariant(), locKey.ToUpperInvariant());
            if (buckets.TryGetValue(bKey, out var cur))
            {
                var bestIn = (cur.lastIn.HasValue && inDt.HasValue)
                    ? (cur.lastIn.Value >= inDt.Value ? cur.lastIn : inDt)
                    : (cur.lastIn ?? inDt);
                buckets[bKey] = (cur.slc + dQty, cur.tgc + dVal, bestIn, cur.part);
            }
            else
            {
                buckets[bKey] = (dQty, dVal, inDt, part);
            }
        }

        var items = new List<object>();
        decimal totalSlc = 0m, totalTgc = 0m;
        int idx = 0;

        if (!sumLocation)
        {
            foreach (var kv in buckets.Where(x => x.Value.slc != 0m).OrderBy(x => x.Key.dl).ThenBy(x => x.Key.partCode).ThenBy(x => x.Key.locId))
            {
                var p = kv.Value.part;
                var locName = kv.Key.locId.Length > 0 && locById.TryGetValue(kv.Key.locId, out var lc) ? lc : kv.Key.locId;
                var typeName = p.PartTypeID.HasValue && partTypeMap.TryGetValue(p.PartTypeID.Value, out var tn) ? tn : "";
                var age = kv.Value.lastIn.HasValue ? (int?)(today - kv.Value.lastIn.Value.Date).TotalDays : null;
                var slc = Math.Round(kv.Value.slc, 2);
                var tgc = Math.Round(kv.Value.tgc, 2);
                totalSlc += slc;
                totalTgc += tgc;

                items.Add(new
                {
                    index = ++idx,
                    dealerCode = p.DealerCode ?? kv.Key.dl,
                    partID = p.PartID ?? "",
                    partCode = p.PartCode,
                    vieName = p.PartName ?? "",
                    unit = p.Unit ?? "",
                    slc,
                    tgc,
                    location = locName,
                    model = p.Model ?? "",
                    typeName,
                    stockInDate = kv.Value.lastIn?.ToString("yyyy-MM-dd"),
                    ageOfExist = age
                });
            }
        }
        else
        {
            var grouped = buckets.Where(x => x.Value.slc != 0m)
                .GroupBy(x => (x.Key.dl, x.Key.partCode))
                .OrderBy(g => g.Key.dl)
                .ThenBy(g => g.Key.partCode);

            foreach (var g in grouped)
            {
                var p = g.First().Value.part;
                var locs = g.Select(x => x.Key.locId.Length > 0 && locById.TryGetValue(x.Key.locId, out var lc) ? lc : x.Key.locId)
                    .Where(x => !string.IsNullOrWhiteSpace(x))
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .OrderBy(x => x);
                var lastIn = g.Select(x => x.Value.lastIn).Where(x => x.HasValue).Max();
                var age = lastIn.HasValue ? (int?)(today - lastIn.Value.Date).TotalDays : null;
                var typeName = p.PartTypeID.HasValue && partTypeMap.TryGetValue(p.PartTypeID.Value, out var tn) ? tn : "";
                var slc = Math.Round(g.Sum(x => x.Value.slc), 2);
                var tgc = Math.Round(g.Sum(x => x.Value.tgc), 2);
                totalSlc += slc;
                totalTgc += tgc;

                items.Add(new
                {
                    index = ++idx,
                    dealerCode = p.DealerCode ?? g.Key.dl,
                    partID = p.PartID ?? "",
                    partCode = p.PartCode,
                    vieName = p.PartName ?? "",
                    unit = p.Unit ?? "",
                    slc,
                    tgc,
                    location = string.Join(", ", locs),
                    model = p.Model ?? "",
                    typeName,
                    stockInDate = lastIn?.ToString("yyyy-MM-dd"),
                    ageOfExist = age
                });
            }
        }

        var srcMethod = isWh
            ? (sumLocation ? "Ser_InvReportBalanceRpt_SumLocation_WH (BizCarSv.WH.cs)" : "Ser_InvReportBalanceRpt_WH (BizCarSv.WH.cs)")
            : (sumLocation ? "Ser_InvReportBalanceRpt_SumLocation_New20221011 (BizCarSv.Inventory.Report.cs:3748)" : "Ser_InvReportBalanceRpt_New20221011 (BizCarSv.Inventory.Report.cs:2668)");

        return Results.Ok(new
        {
            sourceMethod = srcMethod,
            checkWH = isWh,
            sumLocation,
            toDate = dtTo.ToString("yyyy-MM-dd"),
            count = items.Count,
            totalSlc = Math.Round(totalSlc, 2),
            totalTgc = Math.Round(totalTgc, 2),
            items
        });
    }
}

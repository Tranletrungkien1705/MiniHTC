using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using MiniHTC.Data;
using MiniHTC.Models;

namespace MiniHTC.Services;

/// <summary>
/// Module Reports Wave 5 — port 1:1 10 màn hình báo cáo lõi CHUA_CO hoàn toàn độc lập trong Modules/Reports (0 dòng chạm Program.cs):
/// 1) FrmRptXeNhapKhoVaLapGPS.cs (2010.HTC) — BizHTC.ZTempGPS.cs:9198 (Rpt_CarInStoAndMapGPS) &amp; Biz.HTC.WH.cs:146447
/// 2) FrmRptGiaoXeSaiDDDaiLyDangKy.cs (2010.HTC) — BizHTC.ZTempGPS.cs:8721 (Rpt_CarDeliveryNotAddressDealerRegis) &amp; Biz.HTC.WH.cs:145953
/// 3) FrmRptXeChuyenSaiVungTTChinh.cs (2010.HTC) — BizHTC.ZTempGPS.cs:8982 (Rpt_CarChangeProvinceWhenDelivery) &amp; Biz.HTC.WH.cs:146222
/// 4) FrmBCXeDuDKTaoLXXNhungDangDCNB.cs (2010.HTC) — zTemp.Report.cs:6166,6661 (Rpt_Statistic_DMS40CarDeliveryOrder) &amp; Biz.HTC.WH.cs:166301
/// 5) FrmReportROByDate.cs (2021.1.TCMotor) — BizCarSv.Service.Report.cs:271 (Ser_RO_Sumary) &amp; BizCarSv.WH.cs
/// 6) FrmReportROTotalService.cs (2021.1.TCMotor) — BizCarSv.Service.Report.cs:491 (Ser_RO_Statistic_Service) &amp; BizCarSv.WH.cs
/// 7) FrmReportROTotalServiceByGroup.cs (2021.1.TCMotor) — BizCarSv.Service.Report.cs:663 (Ser_RO_Statistic_Service_ByGroup) &amp; BizCarSv.WH.cs
/// 8) FrmReportTotalRevenue.cs (2021.1.TCMotor) — BizCarSv.Service.Report.cs:2861 (Ser_InvReportRevenueRpt) &amp; BizCarSv.WH.cs
/// 9) FrmReportTotalInsDebit.cs (2021.1.TCMotor) — BizCarSv.Service.Report.cs:2184 (Ser_InvReportInsuranceDebitRpt) &amp; BizCarSv.WH.cs
/// 10) FrmReportTotalReceivableDebit.cs (2021.1.TCMotor) — BizCarSv.Service.Report.cs:2605 (Ser_ReportReceivableDebitRpt) &amp; BizCarSv.WH.cs:9500
/// </summary>
public static class ReportModuleWave5Endpoints
{
    private static readonly HashSet<string> AllowedRoStages = new(StringComparer.OrdinalIgnoreCase)
    {
        "CRE", "PRT", "HRO", "INGA", "RPRD", "CEND", "PAID", "FNS", "REJ", "W4P", "HPA", "NORE"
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

    private static (DateTime? start, DateTime? end) NormalizeDateRange(DateTime? from, DateTime? to, bool preserveTime = false)
    {
        var s = from.HasValue ? (preserveTime ? from.Value : from.Value.Date) : (DateTime?)null;
        var e = to.HasValue ? (preserveTime ? to.Value : to.Value.Date.AddDays(1).AddSeconds(-1)) : (DateTime?)null;
        return (s, e);
    }

    private static string MapRoStatusName(string? status) => (status ?? "").Trim().ToUpperInvariant() switch
    {
        "CRE" or "PRT" or "HRO" => "Chờ sửa",
        "INGA" => "Đang sửa",
        "RPRD" => "Sửa xong",
        "CEND" => "Kiểm tra cuối cùng",
        "PAID" => "Thanh toán xong",
        "FNS" => "Đã giao xe",
        "REJ" => "Lệnh hủy",
        "W4P" or "HPA" or "NORE" => "Hủy, Hẹn lại",
        _ => "Không xác định"
    };

    private static List<string> ParseStatusList(string? statusList) =>
        (statusList ?? "")
            .Split(new[] { '|', ',', ';' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(x => x.ToUpperInvariant())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

    public static void MapReportWave5Endpoints(this WebApplication app)
    {
        // =========================================================================
        // W5-1: BÁO CÁO XE NHẬP KHO VÀ LẮP GPS — FrmRptXeNhapKhoVaLapGPS.cs
        // Nguồn LIVE: BizHTC.ZTempGPS.cs:9198 (Rpt_CarInStoAndMapGPS_New20181115) & Biz.HTC.WH.cs:146447
        // =========================================================================

        app.MapGet("/api/mod/reports/car-in-sto-map-gps", async (
            AppDbContext db, ITenantContext t,
            DateTime? finishDTimeFrom,
            DateTime? finishDTimeTo,
            DateTime? mapDTimeFrom,
            DateTime? mapDTimeTo,
            string? vin,
            string? gpsDvNo,
            bool? checkWH) =>
        {
            var isWh = checkWH == true;
            var errCode = isWh ? "ErrHTC.Rpt_CarInStoAndMapGPS_WH" : "ErrHTC.Rpt_CarInStoAndMapGPS";

            if (!finishDTimeFrom.HasValue)
                return Results.BadRequest(new { error = errCode, message = "Chưa chọn Thời gian nhập kho!" });

            var finTo = finishDTimeTo ?? DateTime.Now;
            if (finTo < finishDTimeFrom.Value)
                return Results.BadRequest(new { error = errCode, message = "Thời gian nhập kho đến không được nhỏ hơn từ!" });
            if (mapDTimeFrom.HasValue && mapDTimeTo.HasValue && mapDTimeTo.Value < mapDTimeFrom.Value)
                return Results.BadRequest(new { error = errCode, message = "Thời gian lắp GPS đến không được nhỏ hơn từ!" });

            var fVin = Clean(vin);
            var fGps = Clean(gpsDvNo);

            var pdis = await db.StoragePdiVins.Where(x => x.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var gpsTx = await db.GpsTransactions.Where(x => x.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var gpsBals = await db.GpsBalances.Where(x => x.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var models = await db.CarModelStds.Where(x => x.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var colors = await db.MstCarColors.Where(x => x.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var specs = await db.CarSpecs.Where(x => x.OrgId == t.OrgId).AsNoTracking().ToListAsync();

            var balByKey = gpsBals
                .GroupBy(b => $"{(b.StorageCode ?? "").Trim().ToUpperInvariant()}|{(b.GpsDvNo ?? "").Trim().ToUpperInvariant()}")
                .ToDictionary(g => g.Key, g => g.First());
            var txByVin = gpsTx
                .Where(x => !string.IsNullOrWhiteSpace(x.Vin))
                .GroupBy(x => x.Vin.Trim().ToUpperInvariant())
                .ToDictionary(g => g.Key, g => g.OrderByDescending(x => x.MapDateTime).ToList());
            var modelMap = models.GroupBy(m => m.ModelCode, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
            var colorMap = colors.GroupBy(c => $"{c.ModelCode}|{c.ColorCode}", StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
            var specMap = specs.GroupBy(s => s.SpecCode, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

            var items = new List<object>();
            var rawRows = new List<(DateTime sortDt, string vin, string gpsDvNo, DateTime? mapDt, DateTime? finDt,
                string modelCode, string modelName, string specCode, string specDesc, string colorCode, string colorExtName, string colorExtNameVN)>();

            foreach (var p in pdis)
            {
                if (!p.FinishDTime.HasValue) continue;
                if (p.FinishDTime.Value < finishDTimeFrom.Value || p.FinishDTime.Value > finTo) continue;
                var vKey = Clean(p.VIN);
                if (vKey is null) continue;
                if (fVin is not null && !string.Equals(vKey, fVin, StringComparison.OrdinalIgnoreCase)) continue;

                txByVin.TryGetValue(vKey.ToUpperInvariant(), out var txList);
                var candidates = (txList is not null && txList.Count > 0) ? txList : new List<GpsTransaction?> { null }!;

                foreach (var tx in candidates)
                {
                    if (mapDTimeFrom.HasValue && (tx is null || tx.MapDateTime < mapDTimeFrom.Value)) continue;
                    if (mapDTimeTo.HasValue && (tx is null || tx.MapDateTime > mapDTimeTo.Value)) continue;

                    string gpsNo = "";
                    if (tx is not null)
                    {
                        var balKey = $"{(tx.StorageCode ?? "").Trim().ToUpperInvariant()}|{(tx.GpsDvNo ?? "").Trim().ToUpperInvariant()}";
                        if (balByKey.TryGetValue(balKey, out var bal)) gpsNo = bal.GpsDvNo;
                        else gpsNo = tx.GpsDvNo;
                    }

                    if (fGps is not null && !string.Equals(gpsNo, fGps, StringComparison.OrdinalIgnoreCase)) continue;

                    modelMap.TryGetValue(p.ModelCode ?? "", out var mc);
                    colorMap.TryGetValue($"{p.ModelCode ?? ""}|{p.ColorCode ?? ""}", out var cc);
                    specMap.TryGetValue(p.SpecCode ?? "", out var sp);

                    rawRows.Add((
                        p.FinishDTime.Value,
                        vKey,
                        gpsNo,
                        string.IsNullOrEmpty(gpsNo) ? null : tx?.MapDateTime,
                        p.FinishDTime,
                        p.ModelCode ?? "",
                        mc?.ModelName ?? "",
                        p.SpecCode ?? "",
                        sp?.SpecDesc ?? "",
                        p.ColorCode ?? "",
                        cc?.ColorExtName ?? "",
                        cc?.ColorExtNameVN ?? ""
                    ));
                }
            }

            var ordered = rawRows.OrderByDescending(r => r.sortDt).ThenBy(r => r.vin, StringComparer.OrdinalIgnoreCase).ToList();
            for (var i = 0; i < ordered.Count; i++)
            {
                var r = ordered[i];
                items.Add(new
                {
                    index = i + 1,
                    vin = r.vin,
                    gpsDvNo = r.gpsDvNo,
                    mapDateTime = r.mapDt?.ToString("yyyy-MM-dd HH:mm:ss") ?? "",
                    finishDTime = r.finDt?.ToString("yyyy-MM-dd HH:mm:ss") ?? "",
                    modelCode = r.modelCode,
                    modelName = r.modelName,
                    specCode = r.specCode,
                    specDescription = r.specDesc,
                    colorCode = r.colorCode,
                    colorExtName = r.colorExtName,
                    colorExtNameVN = r.colorExtNameVN
                });
            }

            return Results.Ok(new
            {
                sourceMethod = isWh
                    ? "Rpt_CarInStoAndMapGPS_WH (Biz.HTC.WH.cs:146447)"
                    : "Rpt_CarInStoAndMapGPS (BizHTC.ZTempGPS.cs:9198)",
                checkWH = isWh,
                count = items.Count,
                items
            });
        }).RequireAuthorization();

        // =========================================================================
        // W5-2: BÁO CÁO GIAO XE SAI ĐỊA ĐIỂM ĐẠI LÝ ĐĂNG KÝ — FrmRptGiaoXeSaiDDDaiLyDangKy.cs
        // Nguồn LIVE: BizHTC.ZTempGPS.cs:8721 (Rpt_CarDeliveryNotAddressDealerRegis_New20181115) & Biz.HTC.WH.cs:145953
        // =========================================================================

        app.MapGet("/api/mod/reports/car-delivery-wrong-addr/dealers", async (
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
                defaultFromDate = DateTime.Today.AddDays(-30).ToString("yyyy-MM-ddT00:00"),
                defaultToDate = DateTime.Now.ToString("yyyy-MM-ddTHH:mm"),
                dealers
            });
        }).RequireAuthorization();

        app.MapGet("/api/mod/reports/car-delivery-wrong-addr", async (
            AppDbContext db, ITenantContext t, ClaimsPrincipal user,
            string? dealerCode,
            string? vin,
            DateTime? fromDate,
            DateTime? toDate,
            bool? checkWH,
            string? userDealerCode) =>
        {
            var isWh = checkWH == true;
            var errCode = isWh
                ? "ErrHTC.Rpt_CarDeliveryNotAddressDealerRegis_WH"
                : "ErrHTC.Rpt_CarDeliveryNotAddressDealerRegis";

            if (fromDate.HasValue && toDate.HasValue && toDate.Value < fromDate.Value)
                return Results.BadRequest(new { error = errCode, message = "Ngày giao xe đến không được nhỏ hơn từ ngày!" });

            var (isHtc, effUserDealer) = ResolveDealerScope(user, userDealerCode);
            var reqDealer = Clean(dealerCode);
            if (string.Equals(reqDealer, "All", StringComparison.OrdinalIgnoreCase)) reqDealer = null;
            if (GuardDealerScope(isHtc, effUserDealer, reqDealer, "ErrHTC") is { } denied)
                return denied;

            var effDealer = (!isHtc && effUserDealer is not null) ? effUserDealer : reqDealer;
            var fVin = Clean(vin);

            var dlvConfirms = await db.TranspDlvConfirms.Where(x => x.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var gpsBalances = await db.GpsBalances.Where(x => x.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var gpsAddrs = await db.GpsDlvMinutesAddresses.Where(x => x.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var dealers = await db.Dealers.Where(x => x.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var cars = await db.CarVinMasters.Where(x => x.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var models = await db.CarModelStds.Where(x => x.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var colors = await db.MstCarColors.Where(x => x.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var specs = await db.CarSpecs.Where(x => x.OrgId == t.OrgId).AsNoTracking().ToListAsync();

            var stogpsSet = gpsBalances
                .Where(b => string.Equals(b.StorageCode, "STOGPS", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(b.GpsDvNo))
                .Select(b => b.GpsDvNo.Trim().ToUpperInvariant())
                .ToHashSet();
            var addrByDlvNo = gpsAddrs
                .Where(a => !string.IsNullOrWhiteSpace(a.DlvMnNo))
                .GroupBy(a => a.DlvMnNo.Trim().ToUpperInvariant())
                .ToDictionary(g => g.Key, g => g.ToList());
            var dealerMap = dealers.GroupBy(d => d.DealerCode, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
            var carByVin = cars.Where(c => !string.IsNullOrWhiteSpace(c.VIN))
                .GroupBy(c => c.VIN.Trim().ToUpperInvariant())
                .ToDictionary(g => g.Key, g => g.First());
            var modelMap = models.GroupBy(m => m.ModelCode, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
            var colorMap = colors.GroupBy(c => $"{c.ModelCode}|{c.ColorCode}", StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
            var specMap = specs.GroupBy(s => s.SpecCode, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

            var rawRows = new List<(DateTime sortDt, string dlvMnNo, string gpsDvNo, string vin, string dealerCode, string dealerName,
                string modelCode, string modelName, string colorCode, string colorExtName, string colorExtNameVN,
                string specCode, string specDescription, DateTime? dlvEndGPSDateTime, string pointRegisCode,
                decimal? mapLon, decimal? mapLat, string gpsAddress)>();

            foreach (var sdm in dlvConfirms)
            {
                if (string.IsNullOrWhiteSpace(sdm.DlvMinutesNo)) continue;
                if (!sdm.DlvEndGPSDateTime.HasValue) continue;
                if (string.IsNullOrWhiteSpace(sdm.GPSDvNo)) continue;
                if (string.Equals(sdm.TranspReqType, "STORAGEREARRANGE", StringComparison.OrdinalIgnoreCase)) continue;
                if (!stogpsSet.Contains(sdm.GPSDvNo.Trim().ToUpperInvariant())) continue;

                if (effDealer is not null && !string.Equals(sdm.DealerCode, effDealer, StringComparison.OrdinalIgnoreCase)) continue;
                if (fromDate.HasValue && sdm.DlvEndGPSDateTime.Value < fromDate.Value) continue;
                if (toDate.HasValue && sdm.DlvEndGPSDateTime.Value > toDate.Value) continue;

                if (!addrByDlvNo.TryGetValue(sdm.DlvMinutesNo.Trim().ToUpperInvariant(), out var addrList)) continue;
                dealerMap.TryGetValue(sdm.DealerCode ?? "", out var md);

                foreach (var ga in addrList)
                {
                    if (!string.IsNullOrWhiteSpace(ga.PointRegisCode)) continue;
                    if (!string.Equals(ga.GPSStatus, "0", StringComparison.OrdinalIgnoreCase)) continue;
                    if (string.IsNullOrWhiteSpace(ga.GPSDvNo) || !stogpsSet.Contains(ga.GPSDvNo.Trim().ToUpperInvariant())) continue;

                    var vKey = Clean(ga.VIN) ?? Clean(sdm.RefOrdNo);
                    if (vKey is null) continue;
                    if (fVin is not null && !vKey.Contains(fVin, StringComparison.OrdinalIgnoreCase)) continue;

                    if (!carByVin.TryGetValue(vKey.ToUpperInvariant(), out var cv)) continue;
                    modelMap.TryGetValue(cv.ModelCode ?? "", out var mc);
                    colorMap.TryGetValue($"{cv.ModelCode ?? ""}|{cv.ColorCode ?? ""}", out var cc);
                    specMap.TryGetValue(cv.SpecCode ?? "", out var sp);

                    rawRows.Add((
                        sdm.DlvEndGPSDateTime.Value,
                        sdm.DlvMinutesNo,
                        sdm.GPSDvNo ?? "",
                        vKey,
                        sdm.DealerCode ?? "",
                        md?.DealerName ?? "",
                        cv.ModelCode ?? "",
                        mc?.ModelName ?? "",
                        cv.ColorCode ?? "",
                        cc?.ColorExtName ?? "",
                        cc?.ColorExtNameVN ?? "",
                        cv.SpecCode ?? "",
                        sp?.SpecDesc ?? "",
                        sdm.DlvEndGPSDateTime,
                        ga.PointRegisCode ?? "",
                        ga.MapLongitude,
                        ga.MapLatitude,
                        ga.GPSAddress ?? ""
                    ));
                }
            }

            var items = rawRows
                .OrderByDescending(r => r.sortDt)
                .Select((r, idx) => new
                {
                    index = idx + 1,
                    dlvMnNo = r.dlvMnNo,
                    gpsDvNo = r.gpsDvNo,
                    vin = r.vin,
                    dealerCode = r.dealerCode,
                    dealerName = r.dealerName,
                    modelCode = r.modelCode,
                    modelName = r.modelName,
                    specCode = r.specCode,
                    specDescription = r.specDescription,
                    colorCode = r.colorCode,
                    colorExtName = r.colorExtName,
                    colorExtNameVN = r.colorExtNameVN,
                    dlvEndGPSDateTime = r.dlvEndGPSDateTime?.ToString("yyyy-MM-dd HH:mm:ss") ?? "",
                    dealerPointRegisCode = r.pointRegisCode,
                    mapLongitude = r.mapLon,
                    mapLatitude = r.mapLat,
                    gpsAddress = r.gpsAddress
                }).ToList();

            return Results.Ok(new
            {
                sourceMethod = isWh
                    ? "Rpt_CarDeliveryNotAddressDealerRegis_WH (Biz.HTC.WH.cs:145953)"
                    : "Rpt_CarDeliveryNotAddressDealerRegis (BizHTC.ZTempGPS.cs:8721)",
                checkWH = isWh,
                count = items.Count,
                items
            });
        }).RequireAuthorization();

        // =========================================================================
        // W5-3: BÁO CÁO XE CHUYỂN SAI VÙNG THỊ TRƯỜNG CHÍNH (TỈNH) — FrmRptXeChuyenSaiVungTTChinh.cs
        // Nguồn LIVE: BizHTC.ZTempGPS.cs:8982 (Rpt_CarChangeProvinceWhenDelivery_New20181115) & Biz.HTC.WH.cs:146222
        // =========================================================================

        app.MapGet("/api/mod/reports/car-change-province/dealers", async (
            AppDbContext db, ITenantContext t, ClaimsPrincipal user, string? userDealerCode) =>
        {
            var (isHtc, effUserDealer) = ResolveDealerScope(user, userDealerCode);
            var dealers = await db.Dealers
                .Where(d => d.OrgId == t.OrgId && (d.FlagActive == "1" || d.FlagActive == null))
                .OrderBy(d => d.DealerCode)
                .Select(d => new { d.DealerCode, d.DealerName, d.ProvinceCode })
                .ToListAsync();
            if (!isHtc && effUserDealer is not null)
                dealers = dealers.Where(d => string.Equals(d.DealerCode, effUserDealer, StringComparison.OrdinalIgnoreCase)).ToList();

            return Results.Ok(new
            {
                isHtc,
                lockedDealerCode = isHtc ? null : effUserDealer,
                defaultFromDate = DateTime.Today.AddDays(-30).ToString("yyyy-MM-ddT00:00"),
                defaultToDate = DateTime.Now.ToString("yyyy-MM-ddTHH:mm"),
                dealers
            });
        }).RequireAuthorization();

        app.MapGet("/api/mod/reports/car-change-province", async (
            AppDbContext db, ITenantContext t, ClaimsPrincipal user,
            string? dealerCode,
            string? vin,
            DateTime? fromDate,
            DateTime? toDate,
            bool? checkWH,
            string? userDealerCode) =>
        {
            var isWh = checkWH == true;
            var errCode = isWh
                ? "ErrHTC.Rpt_CarChangeProvinceWhenDelivery_WH"
                : "ErrHTC.Rpt_CarChangeProvinceWhenDelivery";

            if (fromDate.HasValue && toDate.HasValue && toDate.Value < fromDate.Value)
                return Results.BadRequest(new { error = errCode, message = "Ngày giao xe đến không được nhỏ hơn từ ngày!" });

            var (isHtc, effUserDealer) = ResolveDealerScope(user, userDealerCode);
            var reqDealer = Clean(dealerCode);
            if (string.Equals(reqDealer, "All", StringComparison.OrdinalIgnoreCase)) reqDealer = null;
            if (GuardDealerScope(isHtc, effUserDealer, reqDealer, "ErrHTC") is { } denied)
                return denied;

            var effDealer = (!isHtc && effUserDealer is not null) ? effUserDealer : reqDealer;
            var fVin = Clean(vin);

            var dlvConfirms = await db.TranspDlvConfirms.Where(x => x.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var dlvConfirmCars = await db.TranspDlvConfirmCars.Where(x => x.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var gpsBalances = await db.GpsBalances.Where(x => x.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var cars = await db.CarVinMasters.Where(x => x.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var dealDtls = await db.DealerDealDetails.Where(x => x.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var deals = await db.DealerDeals.Where(x => x.OrgId == t.OrgId && (x.FlagInitDeal == "0" || x.FlagInitDeal == null)).AsNoTracking().ToListAsync();
            var dealers = await db.Dealers.Where(x => x.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var dos = await db.DeliveryOrders.Where(x => x.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var doCars = await db.DeliveryOrderCars.Where(x => x.OrgId == t.OrgId && (x.ConfirmStatus == "A" || x.ConfirmStatus == "F")).AsNoTracking().ToListAsync();
            var changeProvs = await db.RptCarChangeProvinces.Where(x => x.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var mapProvs = await db.MapProvinceGpsDmses.Where(x => x.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var gpsProvs = await db.GpsMstProvinces.Where(x => x.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var mstProvs = await db.MstProvinces.Where(x => x.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var models = await db.CarModelStds.Where(x => x.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var colors = await db.MstCarColors.Where(x => x.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var specs = await db.CarSpecs.Where(x => x.OrgId == t.OrgId).AsNoTracking().ToListAsync();

            var stogpsByGpsVin = gpsBalances
                .Where(b => string.Equals(b.StorageCode, "STOGPS", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(b.GpsDvNo))
                .ToDictionary(b => $"{b.GpsDvNo.Trim().ToUpperInvariant()}|{(b.Vin ?? "").Trim().ToUpperInvariant()}", b => b);
            var carByVin = cars.Where(c => !string.IsNullOrWhiteSpace(c.VIN))
                .GroupBy(c => c.VIN.Trim().ToUpperInvariant())
                .ToDictionary(g => g.Key, g => g.First());
            var dealById = deals.ToDictionary(d => d.Id);
            var dealDtlByCarId = dealDtls.Where(d => !string.IsNullOrWhiteSpace(d.CarId))
                .GroupBy(d => d.CarId.Trim().ToUpperInvariant())
                .ToDictionary(g => g.Key, g => g.OrderByDescending(x => x.FlagCurrent == "1").ThenByDescending(x => x.Id).First());
            var dealerMap = dealers.GroupBy(d => d.DealerCode, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
            var doByNo = dos.GroupBy(d => d.DoNo, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
            var doCarSet = doCars
                .Select(c => $"{c.DoId}|{(c.CarId ?? "").Trim().ToUpperInvariant()}")
                .ToHashSet();
            var doCarVinSet = doCars
                .Select(c => $"{c.DoId}|{(c.Vin ?? "").Trim().ToUpperInvariant()}")
                .ToHashSet();
            var confirmVinsById = dlvConfirmCars.GroupBy(c => c.TranspDlvConfirmId)
                .ToDictionary(g => g.Key, g => g.Select(x => x.VIN).Where(v => !string.IsNullOrWhiteSpace(v)).Distinct(StringComparer.OrdinalIgnoreCase).ToList());
            var chgByVin = changeProvs.Where(x => !string.IsNullOrWhiteSpace(x.VIN))
                .GroupBy(x => x.VIN.Trim().ToUpperInvariant())
                .ToDictionary(g => g.Key, g => g.ToList());
            var mapProvByGps = mapProvs.GroupBy(m => m.GPSProvinceCode, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
            var gpsProvNameMap = gpsProvs.GroupBy(p => p.GPSProvinceCode, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First().GPSProvinceName ?? pKeyFallback(g.Key), StringComparer.OrdinalIgnoreCase);
            var mstProvMap = mstProvs.GroupBy(p => p.ProvinceCode, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First().ProvinceName ?? g.Key, StringComparer.OrdinalIgnoreCase);
            var modelMap = models.GroupBy(m => m.ModelCode, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
            var colorMap = colors.GroupBy(c => $"{c.ModelCode}|{c.ColorCode}", StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
            var specMap = specs.GroupBy(s => s.SpecCode, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

            static string pKeyFallback(string k) => k;

            var rawRows = new List<(DateTime sortDt, string dlvMnNo, string gpsDvNo, string vin, string dealerCode, string dealerName,
                string provCode, string provName, string gpsProvCode, string gpsProvName, string modelCode, string modelName,
                string colorCode, string colorExtName, string colorExtNameVN, string specCode, string specDescription,
                DateTime changeDt, string gpsAddress)>();

            foreach (var sdm in dlvConfirms)
            {
                if (!sdm.DlvEndGPSDateTime.HasValue || string.IsNullOrWhiteSpace(sdm.GPSDvNo)) continue;
                if (effDealer is not null && !string.Equals(sdm.DealerCode, effDealer, StringComparison.OrdinalIgnoreCase)) continue;
                if (fromDate.HasValue && sdm.DlvEndGPSDateTime.Value < fromDate.Value) continue;
                if (toDate.HasValue && sdm.DlvEndGPSDateTime.Value > toDate.Value) continue;

                var vinList = confirmVinsById.TryGetValue(sdm.Id, out var lst) && lst.Count > 0
                    ? lst
                    : (!string.IsNullOrWhiteSpace(sdm.DeliveryOrderNo) || !string.IsNullOrWhiteSpace(sdm.RefOrdNo))
                        ? cars.Where(c => string.Equals(c.DealerCode, sdm.DealerCode, StringComparison.OrdinalIgnoreCase)).Select(c => c.VIN).ToList()
                        : new List<string>();

                foreach (var v in vinList)
                {
                    var vKey = v.Trim().ToUpperInvariant();
                    if (fVin is not null && !vKey.Contains(fVin, StringComparison.OrdinalIgnoreCase)) continue;

                    var gpsVinKey = $"{sdm.GPSDvNo.Trim().ToUpperInvariant()}|{vKey}";
                    if (!stogpsByGpsVin.ContainsKey(gpsVinKey)) continue;
                    if (!carByVin.TryGetValue(vKey, out var cv)) continue;

                    // Đối chiếu DeliveryOrderDetail ConfirmStatus IN ('A','F') — INNER JOIN bắt buộc (BizHTC.ZTempGPS.cs:9090-9093)
                    var refOrder = Clean(sdm.RefOrdNo) ?? Clean(sdm.DeliveryOrderNo);
                    if (refOrder is null || !doByNo.TryGetValue(refOrder, out var doHdr))
                        continue;
                    var carIdKey = (cv.CarId ?? vKey).Trim().ToUpperInvariant();
                    if (!doCarSet.Contains($"{doHdr.Id}|{carIdKey}") && !doCarVinSet.Contains($"{doHdr.Id}|{vKey}"))
                        continue;

                    // Dealer bán lẻ (Dls_DealDetail -> DLS_Deal FlagInitDeal='0' -> Mst_Dealer) hoặc sdm.DealerCode
                    string dealDealerCode = sdm.DealerCode;
                    var lookupCarId = (cv.CarId ?? vKey).Trim().ToUpperInvariant();
                    if (dealDtlByCarId.TryGetValue(lookupCarId, out var dtl) && dealById.TryGetValue(dtl.DealId, out var deal))
                        dealDealerCode = deal.DealerCode;

                    if (!dealerMap.TryGetValue(dealDealerCode ?? "", out var md) || string.IsNullOrWhiteSpace(md.ProvinceCode))
                        continue;

                    var mdProvName = mstProvMap.GetValueOrDefault(md.ProvinceCode, md.ProvinceCode);
                    if (!chgByVin.TryGetValue(vKey, out var chgs)) continue;

                    modelMap.TryGetValue(cv.ModelCode ?? "", out var mc);
                    colorMap.TryGetValue($"{cv.ModelCode ?? ""}|{cv.ColorCode ?? ""}", out var cc);
                    specMap.TryGetValue(cv.SpecCode ?? "", out var sp);

                    foreach (var chg in chgs)
                    {
                        if (!chg.ChangeDateTime.HasValue || chg.ChangeDateTime.Value < sdm.DlvEndGPSDateTime.Value) continue;
                        if (string.IsNullOrWhiteSpace(chg.GPSProvinceCode)) continue;
                        if (!mapProvByGps.TryGetValue(chg.GPSProvinceCode, out var mpMap)) continue;
                        if (string.Equals(mpMap.ProvinceCode, md.ProvinceCode, StringComparison.OrdinalIgnoreCase)) continue;

                        var gpsProvName = gpsProvNameMap.GetValueOrDefault(mpMap.GPSProvinceCode, mpMap.GPSProvinceCode);
                        rawRows.Add((
                            chg.ChangeDateTime.Value,
                            sdm.DlvMinutesNo,
                            sdm.GPSDvNo,
                            cv.VIN,
                            sdm.DealerCode,
                            md.DealerName ?? "",
                            md.ProvinceCode,
                            mdProvName,
                            mpMap.GPSProvinceCode,
                            gpsProvName,
                            cv.ModelCode ?? "",
                            mc?.ModelName ?? "",
                            cv.ColorCode ?? "",
                            cc?.ColorExtName ?? "",
                            cc?.ColorExtNameVN ?? "",
                            cv.SpecCode ?? "",
                            sp?.SpecDesc ?? "",
                            chg.ChangeDateTime.Value,
                            chg.GPSAddress ?? ""
                        ));
                    }
                }
            }

            var items = rawRows
                .OrderByDescending(r => r.sortDt)
                .Select((r, idx) => new
                {
                    index = idx + 1,
                    dlvMnNo = r.dlvMnNo,
                    gpsDvNo = r.gpsDvNo,
                    vin = r.vin,
                    dealerCode = r.dealerCode,
                    dealerName = r.dealerName,
                    provinceCode = r.provCode,
                    provinceName = r.provName,
                    gpsProvinceCode = r.gpsProvCode,
                    gpsProvinceName = r.gpsProvName,
                    modelCode = r.modelCode,
                    modelName = r.modelName,
                    specCode = r.specCode,
                    specDescription = r.specDescription,
                    colorCode = r.colorCode,
                    colorExtName = r.colorExtName,
                    colorExtNameVN = r.colorExtNameVN,
                    changeProvinceDateTime = r.changeDt.ToString("yyyy-MM-dd HH:mm:ss"),
                    gpsAddress = r.gpsAddress
                }).ToList();

            return Results.Ok(new
            {
                sourceMethod = isWh
                    ? "Rpt_CarChangeProvinceWhenDelivery_WH (Biz.HTC.WH.cs:146222)"
                    : "Rpt_CarChangeProvinceWhenDelivery (BizHTC.ZTempGPS.cs:8982)",
                checkWH = isWh,
                count = items.Count,
                items
            });
        }).RequireAuthorization();

        // =========================================================================
        // W5-4: BÁO CÁO XE ĐỦ ĐK TẠO LXX NHƯNG ĐANG ĐCNB — FrmBCXeDuDKTaoLXXNhungDangDCNB.cs
        // Nguồn LIVE: zTemp.Report.cs:6166,6661 (Rpt_Statistic_DMS40CarDeliveryOrder) & RptSQLQuery.cs:11784-12088 & Biz.HTC.WH.cs:166301
        // =========================================================================

        app.MapGet("/api/mod/reports/car-dlv-order-pending-dcnb/dealers", async (
            AppDbContext db, ITenantContext t, ClaimsPrincipal user, string? userDealerCode) =>
        {
            var (isHtc, effUserDealer) = ResolveDealerScope(user, userDealerCode);
            var dealers = await db.Dealers
                .Where(d => d.OrgId == t.OrgId && d.FlagActive == "1")
                .OrderBy(d => d.DealerCode)
                .Select(d => new { d.DealerCode, d.DealerName })
                .ToListAsync();
            if (!isHtc && effUserDealer is not null)
                dealers = dealers.Where(d => string.Equals(d.DealerCode, effUserDealer, StringComparison.OrdinalIgnoreCase)).ToList();

            return Results.Ok(new
            {
                isHtc,
                lockedDealerCode = isHtc ? null : effUserDealer,
                dealers
            });
        }).RequireAuthorization();

        app.MapGet("/api/mod/reports/car-dlv-order-pending-dcnb", async (
            AppDbContext db, ITenantContext t, ClaimsPrincipal user,
            string? dealerCode,
            string? vin,
            bool? checkWH,
            string? userDealerCode) =>
        {
            var isWh = checkWH == true;
            var errCode = isWh
                ? "ErrHTC.Rpt_Statistic_DMS40CarDeliveryOrder_WH"
                : "Rpt_Statistic_DMS40CarDeliveryOrder";

            var (isHtc, effUserDealer) = ResolveDealerScope(user, userDealerCode);
            var reqDealer = Clean(dealerCode);
            if (string.Equals(reqDealer, "All", StringComparison.OrdinalIgnoreCase)) reqDealer = null;
            if (GuardDealerScope(isHtc, effUserDealer, reqDealer, "ErrHTC") is { } denied)
                return denied;

            var effDealer = (!isHtc && effUserDealer is not null) ? effUserDealer : reqDealer;
            var fVin = Clean(vin);
            var today = DateTime.Today;

            var cars = await db.CarVinMasters.Where(x => x.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var dealers = await db.Dealers.Where(x => x.OrgId == t.OrgId && x.FlagActive == "1").AsNoTracking().ToListAsync();
            var doCars = await db.DeliveryOrderCars.Where(x => x.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var grtDtls = await db.BankGuaranteeDtls.Where(x => x.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var pmtPayments = await db.PmtPayments.Where(x => x.OrgId == t.OrgId && (x.PaymentStatus == "A" || x.PaymentStatus == "F")).AsNoTracking().ToListAsync();
            var pmtDtls = await db.PmtPaymentDetails.Where(x => x.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var rearrangeHdrs = await db.StorageRearranges.Where(x => x.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var rearrangeDtls = await db.StorageRearrangeDetails.Where(x => x.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var dlvConfirms = await db.TranspDlvConfirms.Where(x => x.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var dlvConfirmCars = await db.TranspDlvConfirmCars.Where(x => x.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var stoCbDtls = await db.StoCBReqDtls.Where(x => x.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var cbDtls = await db.CBReqDetails.Where(x => x.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var doatConds = await db.DOATConditions.Where(x => x.OrgId == t.OrgId && x.FlagActive == "1").AsNoTracking().ToListAsync();
            var doatModels = await db.DOATConditionModels.Where(x => x.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var sos = await db.SalesOrders.Where(x => x.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var soLines = await db.SalesOrderLines.Where(x => x.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var models = await db.CarModelStds.Where(x => x.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var specs = await db.CarSpecs.Where(x => x.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var colors = await db.MstCarColors.Where(x => x.OrgId == t.OrgId).AsNoTracking().ToListAsync();

            var activeDealerSet = dealers.Select(d => d.DealerCode.Trim().ToUpperInvariant()).ToHashSet();
            var activeDoVins = doCars
                .Where(d => d.ConfirmStatus is "P" or "A" or "F")
                .SelectMany(d => new[] { Clean(d.DeliveryVIN), Clean(d.Vin) })
                .Where(v => v is not null)
                .Select(v => v!.ToUpperInvariant())
                .ToHashSet();

            var grtByCarOrVin = grtDtls
                .Where(g => g.GuaranteeDetailStatus is "P" or "A" or "F")
                .GroupBy(g => (Clean(g.CarId) ?? Clean(g.VIN) ?? "").ToUpperInvariant())
                .ToDictionary(g => g.Key, g => g.ToList());

            var validPaymentNos = pmtPayments.Select(p => p.PaymentNo.Trim().ToUpperInvariant()).ToHashSet();
            var depositPaidByCar = new Dictionary<string, decimal>(StringComparer.OrdinalIgnoreCase);
            var totalPaidByCar = new Dictionary<string, decimal>(StringComparer.OrdinalIgnoreCase);
            foreach (var pd in pmtDtls)
            {
                if (!validPaymentNos.Contains((pd.PaymentNo ?? "").Trim().ToUpperInvariant())) continue;
                var cid = Clean(pd.CarId);
                if (cid is null) continue;
                var amt = pd.Amount ?? 0m;
                totalPaidByCar[cid] = totalPaidByCar.GetValueOrDefault(cid) + amt;
                if (string.IsNullOrWhiteSpace(pd.GuaranteeNo))
                    depositPaidByCar[cid] = depositPaidByCar.GetValueOrDefault(cid) + amt;
            }

            // Các xe có yêu cầu đóng thùng chưa hoàn thành (CBReqDtlStatus in ('P','A') khi chưa xác nhận đóng thùng TypeCB == 'Y')
            var blockedCbVins = stoCbDtls
                .Where(c => c.CBReqDtlStatus is "P" or "A" && !string.IsNullOrWhiteSpace(c.VIN))
                .Select(c => c.VIN.Trim().ToUpperInvariant())
                .Concat(cbDtls
                    .Where(c => c.CBReqDtlStatus is "P" or "A" && !string.IsNullOrWhiteSpace(c.VIN))
                    .Select(c => c.VIN.Trim().ToUpperInvariant()))
                .ToHashSet();

            // Các xe đang ĐCNB dở dang (Sto_StorageRearrangeDetail RearrangeDtlStatus NOT IN ('R','C') && RearrangeEndDate is null)
            var hdrById = rearrangeHdrs.ToDictionary(h => h.Id);
            var activeDcnbByVin = rearrangeDtls
                .Where(d => d.RearrangeDtlStatus is not ("R" or "C") && !d.RearrangeEndDate.HasValue && !string.IsNullOrWhiteSpace(d.VIN))
                .GroupBy(d => d.VIN.Trim().ToUpperInvariant())
                .ToDictionary(g => g.Key, g => g.OrderByDescending(x => x.Id).First());

            // Ngày xuất kho ĐCNB trên Sto_DlvMinutes (FDlvMnStatus/TDlvMnStatus in ('P','P') or ('A','P'))
            var dlvIdToVins = dlvConfirmCars.GroupBy(c => c.TranspDlvConfirmId)
                .ToDictionary(g => g.Key, g => g.Select(x => (x.VIN ?? "").Trim().ToUpperInvariant()).ToHashSet());
            var dcnbOutDateByVin = new Dictionary<string, DateTime?>(StringComparer.OrdinalIgnoreCase);
            foreach (var m in dlvConfirms)
            {
                var stF = (m.FDlvMnStatus ?? "").Trim().ToUpperInvariant();
                var stT = (m.TDlvMnStatus ?? "").Trim().ToUpperInvariant();
                if (!((stF == "P" && stT == "P") || (stF == "A" && stT == "P"))) continue;
                if (!dlvIdToVins.TryGetValue(m.Id, out var vins)) continue;
                foreach (var v in vins)
                    dcnbOutDateByVin.TryAdd(v, m.DlvStartDate);
            }

            // Master DOATCondition (Rule 2) đang hiệu lực
            var activeDoat = doatConds.FirstOrDefault(c => c.EffDateStart.Date <= today && c.EffDateEnd.Date >= today);
            var doatModelSet = activeDoat is null
                ? new HashSet<string>(StringComparer.OrdinalIgnoreCase)
                : doatModels.Where(m => m.DOATConditionId == activeDoat.Id).Select(m => m.ModelCode).ToHashSet(StringComparer.OrdinalIgnoreCase);

            var soByCode = sos.GroupBy(s => s.SoCode, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
            var soLineBySoId = soLines.GroupBy(l => l.SalesOrderId).ToDictionary(g => g.Key, g => g.ToList());
            var modelMap = models.GroupBy(m => m.ModelCode, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
            var specMap = specs.GroupBy(s => s.SpecCode, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
            var colorMap = colors.GroupBy(c => $"{c.ModelCode}|{c.ColorCode}", StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

            var items = new List<object>();
            var idx = 0;
            foreach (var cc in cars.OrderBy(c => c.DealerCode).ThenBy(c => c.VIN))
            {
                var vKey = Clean(cc.VIN);
                if (vKey is null) continue;
                var vUp = vKey.ToUpperInvariant();
                if (fVin is not null && !string.Equals(vUp, fVin.ToUpperInvariant(), StringComparison.OrdinalIgnoreCase)) continue;
                if (effDealer is not null && !string.Equals(cc.DealerCode, effDealer, StringComparison.OrdinalIgnoreCase)) continue;
                if (string.IsNullOrWhiteSpace(cc.DealerCode) || !activeDealerSet.Contains(cc.DealerCode.Trim().ToUpperInvariant())) continue;
                if (cc.FlagActive != "1") continue;
                if (activeDoVins.Contains(vUp)) continue;
                if (blockedCbVins.Contains(vUp) && !string.Equals(Clean(cc.TypeCB), "Y", StringComparison.OrdinalIgnoreCase)) continue;

                // Bắt buộc phải đang có lệnh ĐCNB dở dang (g.CarId is null trên #tbl_Car_Car_Filter_LDC)
                if (!activeDcnbByVin.TryGetValue(vUp, out var dcnbDtl)) continue;

                // Kiểm tra hạn bảo lãnh (pgd.DateExpired is null or >= today for P/A)
                var carKey = (Clean(cc.CarId) ?? vKey).ToUpperInvariant();
                var grts = grtByCarOrVin.GetValueOrDefault(carKey) ?? grtByCarOrVin.GetValueOrDefault(vUp) ?? new List<BankGuaranteeDtl>();
                if (grts.Any(g => g.GuaranteeDetailStatus is "P" or "A" && g.DateExpired.HasValue && g.DateExpired.Value.Date < today))
                    continue;

                var grtValAF = grts.Where(g => g.GuaranteeDetailStatus is "A" or "F").Sum(g => g.GrtValue);
                var depAmt = depositPaidByCar.GetValueOrDefault(cc.CarId ?? vKey);
                var totAmt = totalPaidByCar.GetValueOrDefault(cc.CarId ?? vKey);
                var dutyAF = depAmt + grtValAF;
                var unitPrice = cc.UnitPriceActual ?? 0m;
                var dutyPct = unitPrice > 0m ? Math.Round(dutyAF * 100m / unitPrice, 2) : 0m;
                var pmtPct = unitPrice > 0m ? Math.Round(totAmt * 100m / unitPrice, 2) : 0m;

                // Rule 1: có StoreDate, CQStartDate, TaxPaymentDate & DutyCompletePercent_AF >= 100
                var passRule1 = cc.StoreDate.HasValue && cc.CQStartDate.HasValue && cc.TaxPaymentDate.HasValue && dutyPct >= 100m;

                // Rule 2: DOATCondition đang hiệu lực
                var passRule2 = false;
                if (activeDoat is not null)
                {
                    var okCq = activeDoat.FlagCQEndDate != "1" || cc.CQStartDate.HasValue;
                    var okTax = activeDoat.FlagTaxPaymentDate != "1" || cc.TaxPaymentDate.HasValue;
                    var okModel = activeDoat.FlagModel != "1" || doatModelSet.Contains(cc.ModelCode ?? "");
                    var okPtm = activeDoat.FlagPtmCoc != "1" || (dutyPct >= activeDoat.PtmCocFrom && dutyPct <= activeDoat.PtmCocTo);
                    passRule2 = okCq && okTax && okModel && okPtm;
                }

                if (!passRule1 && !passRule2) continue;

                hdrById.TryGetValue(dcnbDtl.StorageRearrangeId, out var hdr);
                DateTime? carDueDate = null;
                if (!string.IsNullOrWhiteSpace(cc.SOCode) && soByCode.TryGetValue(cc.SOCode, out var so))
                {
                    carDueDate = so.CarDueDate;
                    if (soLineBySoId.TryGetValue(so.Id, out var lines))
                    {
                        var matchedLine = lines.FirstOrDefault(l =>
                            string.Equals(l.ModelCode, cc.ModelCode, StringComparison.OrdinalIgnoreCase) &&
                            string.Equals(l.SpecCode, cc.SpecCode, StringComparison.OrdinalIgnoreCase) &&
                            string.Equals(l.ColorCode, cc.ColorCode, StringComparison.OrdinalIgnoreCase));
                        if (matchedLine?.CarDueDate is not null) carDueDate = matchedLine.CarDueDate;
                    }
                }

                modelMap.TryGetValue(cc.ModelCode ?? "", out var mc);
                specMap.TryGetValue(cc.SpecCode ?? "", out var sp);
                colorMap.TryGetValue($"{cc.ModelCode ?? ""}|{cc.ColorCode ?? ""}", out var col);
                var colCombined = col is not null
                    ? $"{col.ColorExtNameVN ?? col.ColorExtName ?? ""}/{col.ColorIntNameVN ?? col.ColorIntName ?? ""}".Trim('/')
                    : "";

                dcnbOutDateByVin.TryGetValue(vUp, out var sdmDlvStart);

                items.Add(new
                {
                    index = ++idx,
                    dealerCode = cc.DealerCode ?? "",
                    carId = cc.CarId ?? "",
                    vin = cc.VIN,
                    modelCode = cc.ModelCode ?? "",
                    mcm_ModelName = mc?.ModelName ?? "",
                    specCode = cc.SpecCode ?? "",
                    mcs_SpecDescription = sp?.SpecDesc ?? "",
                    colorCode = cc.ColorCode ?? "",
                    mcc_ColorName = colCombined,
                    cqStartDate = cc.CQStartDate?.ToString("yyyy-MM-dd") ?? "",
                    taxPaymentDate = cc.TaxPaymentDate?.ToString("yyyy-MM-dd") ?? "",
                    unitPriceActual = unitPrice,
                    dutyCompletedAmount_AF = dutyAF,
                    pmpdAmountTotal = totAmt,
                    dutyCompletePercent_AF = dutyPct,
                    pmt_Percent = pmtPct,
                    carDueDate = carDueDate?.ToString("yyyy-MM-dd") ?? "",
                    ssr_StorageRearrangeNo = hdr?.SCNo ?? "",
                    ssr_CreatedDate = hdr?.CreatedDate.ToString("yyyy-MM-dd HH:mm:ss") ?? "",
                    sdm_DlvStartDate = sdmDlvStart?.ToString("yyyy-MM-dd HH:mm:ss") ?? ""
                });
            }

            return Results.Ok(new
            {
                sourceMethod = isWh
                    ? "Rpt_Statistic_DMS40CarDeliveryOrder_WH (Biz.HTC.WH.cs:166301)"
                    : "Rpt_Statistic_DMS40CarDeliveryOrder (zTemp.Report.cs:6661)",
                checkWH = isWh,
                errCode,
                count = items.Count,
                items
            });
        }).RequireAuthorization();

        // =========================================================================
        // W5-5: BÁO CÁO LỆNH SỬA CHỮA THEO NGÀY — FrmReportROByDate.cs
        // Nguồn LIVE: BizCarSv.Service.Report.cs:271 (Ser_RO_Sumary) & BizCarSv.WH.cs
        // =========================================================================

        app.MapGet("/api/mod/reports/ro-by-date", async (
            AppDbContext db, ITenantContext t, ClaimsPrincipal user,
            DateTime? fromDate,
            DateTime? toDate,
            string? statusList,
            string? dealerCode,
            bool? checkWH,
            string? userDealerCode) =>
        {
            var isWh = checkWH == true;
            var errCode = isWh ? "ErrCarSv_WH.Ser_RO_Sumary_WH" : "ErrCarSv.Ser_RO_Sumary";

            if (!fromDate.HasValue || !toDate.HasValue)
                return Results.BadRequest(new { error = errCode, message = "Nhập ngày thống kê (từ ngày - đến ngày)!" });
            if (toDate.Value.Date < fromDate.Value.Date)
                return Results.BadRequest(new { error = errCode, message = "Đến ngày không được nhỏ hơn Từ ngày!" });

            var parsedStatuses = ParseStatusList(statusList);
            if (parsedStatuses.Any(s => !AllowedRoStages.Contains(s)))
                return Results.BadRequest(new { error = errCode, message = "Trạng thái RO không hợp lệ!" });

            var (isHtc, effUserDealer) = ResolveDealerScope(user, userDealerCode);
            var reqDealer = Clean(dealerCode);
            if (string.Equals(reqDealer, "All", StringComparison.OrdinalIgnoreCase)) reqDealer = null;
            if (GuardDealerScope(isHtc, effUserDealer, reqDealer, "ErrCarSv") is { } denied)
                return denied;

            var effDealer = (!isHtc && effUserDealer is not null) ? effUserDealer : reqDealer;
            var (dtFrom, dtTo) = NormalizeDateRange(fromDate, toDate);

            var ros = await db.RepairOrders.Where(r => r.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var partItems = await db.RoPartItems.Where(p => p.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var svcItems = await db.RoServiceItems.Where(s => s.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var cars = await db.ServiceCars.Where(c => c.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var models = await db.ServiceModels.Where(m => m.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var tms = await db.ServiceTradeMarks.Where(tm => tm.OrgId == t.OrgId).AsNoTracking().ToListAsync();

            var partSumByRo = partItems
                .GroupBy(p => p.RoId)
                .ToDictionary(g => g.Key, g => g.Sum(p => p.UnitPrice * p.NeedQty * p.Factor * (1m + p.Vat / 100m)));
            var svcSumByRo = svcItems
                .GroupBy(s => s.RoId)
                .ToDictionary(g => g.Key, g => g.Sum(s => s.Price * s.Factor * (1m + s.Vat / 100m)));
            var carByCarId = cars.Where(c => !string.IsNullOrWhiteSpace(c.CarID))
                .GroupBy(c => c.CarID!.Trim(), StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
            var carByPlate = cars.Where(c => !string.IsNullOrWhiteSpace(c.PlateNo))
                .GroupBy(c => c.PlateNo!.Trim(), StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
            var modelById = models.Where(m => !string.IsNullOrWhiteSpace(m.ModelID))
                .GroupBy(m => m.ModelID!.Trim(), StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
            var modelByCode = models.GroupBy(m => m.ModelCode, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
            var tmByCode = tms.GroupBy(x => x.TradeMarkCode, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

            var statusSet = parsedStatuses.ToHashSet(StringComparer.OrdinalIgnoreCase);
            var filtered = ros.Where(r =>
            {
                if (effDealer is not null && !string.Equals(r.DealerCode, effDealer, StringComparison.OrdinalIgnoreCase)) return false;
                if (statusSet.Count > 0 && !statusSet.Contains((r.Status ?? "").Trim())) return false;
                if (!r.CheckInDate.HasValue) return false;
                return r.CheckInDate.Value >= dtFrom!.Value && r.CheckInDate.Value <= dtTo!.Value;
            }).OrderByDescending(r => r.CheckInDate).ThenBy(r => r.RONo).ToList();

            var items = new List<object>();
            decimal totalRevenue = 0m;
            for (var i = 0; i < filtered.Count; i++)
            {
                var ro = filtered[i];
                var pTot = partSumByRo.GetValueOrDefault(ro.Id);
                var sTot = svcSumByRo.GetValueOrDefault(ro.Id);
                var rev = Math.Round(pTot + sTot, 2);
                totalRevenue += rev;

                ServiceCar? car = null;
                if (!string.IsNullOrWhiteSpace(ro.CarID)) carByCarId.TryGetValue(ro.CarID.Trim(), out car);
                if (car is null && !string.IsNullOrWhiteSpace(ro.LicensePlate)) carByPlate.TryGetValue(ro.LicensePlate.Trim(), out car);

                ServiceModel? mdl = null;
                if (!string.IsNullOrWhiteSpace(car?.ModelCode)) modelByCode.TryGetValue(car.ModelCode.Trim(), out mdl);
                if (mdl is null && !string.IsNullOrWhiteSpace(ro.ModelID)) modelById.TryGetValue(ro.ModelID.Trim(), out mdl);

                var tmCode = Clean(car?.TradeMark) ?? Clean(mdl?.TradeMarkCode) ?? Clean(ro.TradeMarkCode) ?? "";
                tmByCode.TryGetValue(tmCode, out var tm);
                var tmNameModel = !string.IsNullOrWhiteSpace(ro.TrademarkNameModel)
                    ? ro.TrademarkNameModel!
                    : string.Join(" - ", new[] { tm?.TradeMarkName ?? tmCode, mdl?.ModelName ?? "" }.Where(x => !string.IsNullOrWhiteSpace(x)));

                items.Add(new
                {
                    index = i + 1,
                    roid = ro.Id,
                    dealerCode = ro.DealerCode ?? "",
                    roNo = "LS-" + ro.RONo,
                    plateNo = Clean(car?.PlateNo) ?? ro.LicensePlate,
                    cusRequest = ro.CusRequest ?? "",
                    checkInDate = ro.CheckInDate?.ToString("yyyy-MM-dd HH:mm") ?? "",
                    assistant = ro.Assistant ?? "",
                    km = ro.Km ?? "",
                    soPhieuThanhToan = ro.RONo,
                    status = ro.Status,
                    statusName = MapRoStatusName(ro.Status),
                    revenue = rev,
                    tradeMarkNameModel = tmNameModel,
                    warrantyRegistrationDate = (car?.WarrantyRegistrationDate ?? ro.WarrantyRegistrationDate)?.ToString("yyyy-MM-dd") ?? ""
                });
            }

            return Results.Ok(new
            {
                sourceMethod = isWh ? "Ser_RO_Sumary_WH (BizCarSv.WH.cs)" : "Ser_RO_Sumary (BizCarSv.Service.Report.cs:271)",
                checkWH = isWh,
                count = items.Count,
                totalRevenue = Math.Round(totalRevenue, 2),
                items
            });
        }).RequireAuthorization();

        // =========================================================================
        // W5-6: BÁO CÁO THỐNG KÊ DỊCH VỤ THEO LỆNH — FrmReportROTotalService.cs
        // Nguồn LIVE: BizCarSv.Service.Report.cs:491 (Ser_RO_Statistic_Service) & BizCarSv.WH.cs
        // =========================================================================

        app.MapGet("/api/mod/reports/ro-total-service", async (
            AppDbContext db, ITenantContext t, ClaimsPrincipal user,
            DateTime? fromDate,
            DateTime? toDate,
            string? statusList,
            string? dealerCode,
            bool? checkWH,
            string? userDealerCode) =>
        {
            var isWh = checkWH == true;
            var errCode = isWh ? "ErrCarSv_WH.Ser_RO_Statistic_Service_WH" : "ErrCarSv.Ser_RO_Statistic_Service";

            if (!fromDate.HasValue || !toDate.HasValue)
                return Results.BadRequest(new { error = errCode, message = "Nhập ngày thống kê (từ ngày - đến ngày)!" });
            if (toDate.Value.Date < fromDate.Value.Date)
                return Results.BadRequest(new { error = errCode, message = "Đến ngày không được nhỏ hơn Từ ngày!" });

            var parsedStatuses = ParseStatusList(statusList);
            if (parsedStatuses.Any(s => !AllowedRoStages.Contains(s)))
                return Results.BadRequest(new { error = errCode, message = "Trạng thái RO không hợp lệ!" });

            var (isHtc, effUserDealer) = ResolveDealerScope(user, userDealerCode);
            var reqDealer = Clean(dealerCode);
            if (string.Equals(reqDealer, "All", StringComparison.OrdinalIgnoreCase)) reqDealer = null;
            if (GuardDealerScope(isHtc, effUserDealer, reqDealer, "ErrCarSv") is { } denied)
                return denied;

            var effDealer = (!isHtc && effUserDealer is not null) ? effUserDealer : reqDealer;
            var (dtFrom, dtTo) = NormalizeDateRange(fromDate, toDate);
            var statusSet = parsedStatuses.ToHashSet(StringComparer.OrdinalIgnoreCase);

            var ros = await db.RepairOrders.Where(r => r.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var svcItems = await db.RoServiceItems.Where(s => s.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var mstSvcs = await db.ServiceMstServices.Where(s => s.OrgId == t.OrgId).AsNoTracking().ToListAsync();

            var mstByCode = mstSvcs.GroupBy(m => m.SerCode, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
            var svcByRo = svcItems.GroupBy(s => s.RoId).ToDictionary(g => g.Key, g => g.ToList());

            var filteredRos = ros.Where(r =>
            {
                if (effDealer is not null && !string.Equals(r.DealerCode, effDealer, StringComparison.OrdinalIgnoreCase)) return false;
                if (statusSet.Count > 0 && !statusSet.Contains((r.Status ?? "").Trim())) return false;
                if (!r.CheckInDate.HasValue) return false;
                return r.CheckInDate.Value >= dtFrom!.Value && r.CheckInDate.Value <= dtTo!.Value;
            }).OrderBy(r => r.RONo).ToList();

            var items = new List<object>();
            decimal totalAmount = 0m;
            var idx = 0;
            foreach (var ro in filteredRos)
            {
                if (!svcByRo.TryGetValue(ro.Id, out var lines)) continue;
                foreach (var si in lines)
                {
                    mstByCode.TryGetValue(si.SerCode, out var ms);
                    var amount = Math.Round((si.Factor * si.Price) + (si.Factor * si.Price * si.Vat * 0.01m), 2);
                    totalAmount += amount;

                    items.Add(new
                    {
                        index = ++idx,
                        roid = ro.Id,
                        dealerCode = ro.DealerCode ?? "",
                        roNo = "LS-" + ro.RONo,
                        plateNo = ro.LicensePlate,
                        checkInDate = ro.CheckInDate?.ToString("yyyy-MM-dd HH:mm") ?? "",
                        serCode = si.SerCode,
                        serName = Clean(ms?.SerName) ?? si.SerName ?? "",
                        factor = si.Factor,
                        price = si.Price,
                        vat = si.Vat,
                        amount,
                        status = ro.Status,
                        statusName = MapRoStatusName(ro.Status)
                    });
                }
            }

            return Results.Ok(new
            {
                sourceMethod = isWh ? "Ser_RO_Statistic_Service_WH (BizCarSv.WH.cs)" : "Ser_RO_Statistic_Service (BizCarSv.Service.Report.cs:491)",
                checkWH = isWh,
                count = items.Count,
                totalAmount = Math.Round(totalAmount, 2),
                items
            });
        }).RequireAuthorization();

        // =========================================================================
        // W5-7: BÁO CÁO THỐNG KÊ DỊCH VỤ THEO TỔ SỬA CHỮA — FrmReportROTotalServiceByGroup.cs
        // Nguồn LIVE: BizCarSv.Service.Report.cs:663 (Ser_RO_Statistic_Service_ByGroup) & BizCarSv.WH.cs
        // =========================================================================

        app.MapGet("/api/mod/reports/ro-total-service-by-group", async (
            AppDbContext db, ITenantContext t, ClaimsPrincipal user,
            DateTime? fromDate,
            DateTime? toDate,
            string? statusList,
            string? dealerCode,
            bool? checkWH,
            string? userDealerCode) =>
        {
            var isWh = checkWH == true;
            var errCode = isWh ? "ErrCarSv_WH.Ser_RO_Statistic_Service_ByGroup_WH" : "ErrCarSv.Ser_RO_Statistic_Service_ByGroup";

            if (!fromDate.HasValue || !toDate.HasValue)
                return Results.BadRequest(new { error = errCode, message = "Nhập ngày thống kê (từ ngày - đến ngày)!" });
            if (toDate.Value.Date < fromDate.Value.Date)
                return Results.BadRequest(new { error = errCode, message = "Đến ngày không được nhỏ hơn Từ ngày!" });

            var parsedStatuses = ParseStatusList(statusList);
            if (parsedStatuses.Any(s => !AllowedRoStages.Contains(s)))
                return Results.BadRequest(new { error = errCode, message = "Trạng thái RO không hợp lệ!" });

            var (isHtc, effUserDealer) = ResolveDealerScope(user, userDealerCode);
            var reqDealer = Clean(dealerCode);
            if (string.Equals(reqDealer, "All", StringComparison.OrdinalIgnoreCase)) reqDealer = null;
            if (GuardDealerScope(isHtc, effUserDealer, reqDealer, "ErrCarSv") is { } denied)
                return denied;

            var effDealer = (!isHtc && effUserDealer is not null) ? effUserDealer : reqDealer;
            var (dtFrom, dtTo) = NormalizeDateRange(fromDate, toDate);
            var statusSet = parsedStatuses.ToHashSet(StringComparer.OrdinalIgnoreCase);

            var ros = await db.RepairOrders.Where(r => r.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var svcItems = await db.RoServiceItems.Where(s => s.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var mstSvcs = await db.ServiceMstServices.Where(s => s.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var itemEngs = await db.RoServiceItemEngineers.Where(x => x.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var engs = await db.ServiceEngineers.Where(e => e.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var groups = await db.GroupRepairs.Where(g => g.OrgId == t.OrgId).AsNoTracking().ToListAsync();

            var mstByCode = mstSvcs.GroupBy(m => m.SerCode, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
            var svcByRo = svcItems.GroupBy(s => s.RoId).ToDictionary(g => g.Key, g => g.ToList());
            var engsByItemId = itemEngs.GroupBy(x => x.RoServiceItemId).ToDictionary(g => g.Key, g => g.ToList());
            var engByNo = engs.GroupBy(e => e.EngineerNo, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
            var groupById = groups.ToDictionary(g => g.Id);

            var filteredRos = ros.Where(r =>
            {
                if (effDealer is not null && !string.Equals(r.DealerCode, effDealer, StringComparison.OrdinalIgnoreCase)) return false;
                if (statusSet.Count > 0 && !statusSet.Contains((r.Status ?? "").Trim())) return false;
                if (!r.CheckInDate.HasValue) return false;
                return r.CheckInDate.Value >= dtFrom!.Value && r.CheckInDate.Value <= dtTo!.Value;
            }).OrderBy(r => r.RONo).ToList();

            var items = new List<object>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            decimal totalAmount = 0m;
            var idx = 0;

            foreach (var ro in filteredRos)
            {
                if (!svcByRo.TryGetValue(ro.Id, out var lines)) continue;
                foreach (var si in lines)
                {
                    mstByCode.TryGetValue(si.SerCode, out var ms);
                    var serName = Clean(ms?.SerName) ?? si.SerName ?? "";
                    var amount = Math.Round((si.Factor * si.Price) + (si.Factor * si.Price * si.Vat * 0.01m), 2);

                    var groupNames = new List<string>();
                    if (engsByItemId.TryGetValue(si.Id, out var assigned) && assigned.Count > 0)
                    {
                        foreach (var a in assigned)
                        {
                            if (engByNo.TryGetValue(a.EngineerNo, out var eng) && eng.GroupRID.HasValue
                                && groupById.TryGetValue(eng.GroupRID.Value, out var grp))
                                groupNames.Add(grp.GroupRName);
                            else
                                groupNames.Add("");
                        }
                    }
                    else if (!string.IsNullOrWhiteSpace(si.Engineer) && engByNo.TryGetValue(si.Engineer.Trim(), out var eng2)
                             && eng2.GroupRID.HasValue && groupById.TryGetValue(eng2.GroupRID.Value, out var grp2))
                    {
                        groupNames.Add(grp2.GroupRName);
                    }
                    else
                    {
                        groupNames.Add("");
                    }

                    foreach (var gName in groupNames.Distinct(StringComparer.OrdinalIgnoreCase))
                    {
                        var dedupKey = $"{ro.Id}|{si.SerCode}|{amount}|{gName}";
                        if (!seen.Add(dedupKey)) continue;
                        totalAmount += amount;
                        items.Add(new
                        {
                            index = ++idx,
                            roid = ro.Id,
                            dealerCode = ro.DealerCode ?? "",
                            roNo = "LS-" + ro.RONo,
                            plateNo = ro.LicensePlate,
                            checkInDate = ro.CheckInDate?.ToString("yyyy-MM-dd HH:mm") ?? "",
                            serCode = si.SerCode,
                            serName,
                            amount,
                            groupRName = string.IsNullOrEmpty(gName) ? "(Chưa phân tổ)" : gName,
                            status = ro.Status,
                            statusName = MapRoStatusName(ro.Status)
                        });
                    }
                }
            }

            return Results.Ok(new
            {
                sourceMethod = isWh ? "Ser_RO_Statistic_Service_ByGroup_WH (BizCarSv.WH.cs)" : "Ser_RO_Statistic_Service_ByGroup (BizCarSv.Service.Report.cs:663)",
                checkWH = isWh,
                count = items.Count,
                totalAmount = Math.Round(totalAmount, 2),
                items
            });
        }).RequireAuthorization();

        // =========================================================================
        // W5-8: BÁO CÁO TỔNG HỢP DOANH THU DỊCH VỤ — FrmReportTotalRevenue.cs
        // Nguồn LIVE: BizCarSv.Service.Report.cs:2861 (Ser_InvReportRevenueRpt) & BizCarSv.WH.cs
        // =========================================================================

        app.MapGet("/api/mod/reports/total-revenue/creators", async (
            AppDbContext db, ITenantContext t, ClaimsPrincipal user, string? userDealerCode) =>
        {
            var (isHtc, effUserDealer) = ResolveDealerScope(user, userDealerCode);
            var users = await db.SysUsers
                .Where(u => u.OrgId == t.OrgId && u.FlagActive == "1")
                .OrderBy(u => u.UserCode)
                .Select(u => new { u.UserCode, u.UserName, u.DealerCode })
                .ToListAsync();
            if (!isHtc && effUserDealer is not null)
                users = users.Where(u => string.Equals(u.DealerCode, effUserDealer, StringComparison.OrdinalIgnoreCase)).ToList();

            return Results.Ok(new { isHtc, lockedDealerCode = isHtc ? null : effUserDealer, users });
        }).RequireAuthorization();

        app.MapGet("/api/mod/reports/total-revenue", async (
            AppDbContext db, ITenantContext t, ClaimsPrincipal user,
            DateTime? fromDate,
            DateTime? toDate,
            string? creator,
            string? dealerCode,
            bool? checkWH,
            string? userDealerCode) =>
        {
            var isWh = checkWH == true;
            var errCode = isWh ? "ErrCarSv_WH.Ser_InvReportRevenueRpt_WH" : "ErrCarSv.Ser_InvReportRevenueRpt";

            if (!fromDate.HasValue || !toDate.HasValue)
                return Results.BadRequest(new { error = errCode, message = "Nhập ngày thống kê (từ ngày - đến ngày)!" });
            if (toDate.Value.Date < fromDate.Value.Date)
                return Results.BadRequest(new { error = errCode, message = "Đến ngày không được nhỏ hơn Từ ngày!" });

            var (isHtc, effUserDealer) = ResolveDealerScope(user, userDealerCode);
            var reqDealer = Clean(dealerCode);
            if (string.Equals(reqDealer, "All", StringComparison.OrdinalIgnoreCase)) reqDealer = null;
            if (GuardDealerScope(isHtc, effUserDealer, reqDealer, "ErrCarSv") is { } denied)
                return denied;

            var effDealer = (!isHtc && effUserDealer is not null) ? effUserDealer : reqDealer;
            var fCreator = Clean(creator);
            var (dtFrom, dtTo) = NormalizeDateRange(fromDate, toDate);

            var ros = await db.RepairOrders.Where(r => r.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var partItems = await db.RoPartItems.Where(p => p.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var svcItems = await db.RoServiceItems.Where(s => s.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var cusDebits = await db.CusDebits.Where(d => d.OrgId == t.OrgId && d.DebitType == "1").AsNoTracking().ToListAsync();
            var cusPays = await db.CusDebitPayments.Where(p => p.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var customers = await db.ServiceCustomers.Where(c => c.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var cars = await db.ServiceCars.Where(c => c.OrgId == t.OrgId).AsNoTracking().ToListAsync();

            var partByRo = partItems.GroupBy(p => p.RoId).ToDictionary(g => g.Key, g => g.ToList());
            var svcByRo = svcItems.GroupBy(s => s.RoId).ToDictionary(g => g.Key, g => g.ToList());
            var payByDebitId = cusPays.GroupBy(p => p.CusDebitId).ToDictionary(g => g.Key, g => g.Sum(x => x.PaymentAmount));
            var debitLeftByRoKey = cusDebits
                .Where(d => !string.IsNullOrWhiteSpace(d.RONo))
                .GroupBy(d => $"{(d.DealerCode ?? "").Trim().ToUpperInvariant()}|{d.RONo!.Trim().ToUpperInvariant()}")
                .ToDictionary(
                    g => g.Key,
                    g => g.Sum(d => Math.Max(0m, d.DebitAmount - Math.Max(d.PaidAmount, payByDebitId.GetValueOrDefault(d.Id)))));
            var cusByCode = customers.GroupBy(c => c.CusCode, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
            var carByCarId = cars.Where(c => !string.IsNullOrWhiteSpace(c.CarID))
                .GroupBy(c => c.CarID!.Trim(), StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

            var filteredRos = ros.Where(r =>
            {
                if (effDealer is not null && !string.Equals(r.DealerCode, effDealer, StringComparison.OrdinalIgnoreCase)) return false;
                if (r.Status is not ("FNS" or "PAID")) return false;
                if (!r.PaidCreatedDate.HasValue) return false;
                if (r.PaidCreatedDate.Value < dtFrom!.Value || r.PaidCreatedDate.Value > dtTo!.Value) return false;
                if (fCreator is not null && !string.Equals(r.Creator, fCreator, StringComparison.OrdinalIgnoreCase)) return false;
                return true;
            }).OrderBy(r => r.RONo).ToList();

            var items = new List<object>();
            decimal totAmount = 0m, totVat = 0m, totSum = 0m, totDebit = 0m, totCash = 0m, totIns = 0m;

            for (var i = 0; i < filteredRos.Count; i++)
            {
                var ro = filteredRos[i];
                var pLines = partByRo.GetValueOrDefault(ro.Id) ?? new List<RoPartItem>();
                var sLines = svcByRo.GetValueOrDefault(ro.Id) ?? new List<RoServiceItem>();

                var ropAmt = pLines.Sum(p => p.Factor * p.NeedQty * p.UnitPrice);
                var ropVat = pLines.Sum(p => p.Factor * p.NeedQty * p.UnitPrice * (p.Vat * 0.01m));
                var rsiAmt = sLines.Sum(s => s.Factor * s.Price);
                var rsiVat = sLines.Sum(s => s.Factor * s.Price * (s.Vat * 0.01m));

                var amount = Math.Round(ropAmt + rsiAmt, 2);
                var amountVAT = Math.Round(ropVat + rsiVat, 2);
                var sumAmount = Math.Round(amount + amountVAT, 2);

                var partIns = pLines.Where(p => string.Equals(p.ExpenseType, "ROINSURANCE", StringComparison.OrdinalIgnoreCase))
                    .Sum(p => p.Factor * p.NeedQty * p.UnitPrice * (1m + p.Vat * 0.01m));
                var svcIns = sLines.Where(s => string.Equals(s.ExpenseType, "ROINSURANCE", StringComparison.OrdinalIgnoreCase))
                    .Sum(s => s.Factor * s.Price * (1m + s.Vat * 0.01m));
                var insAmount = Math.Round(partIns + svcIns, 2);

                var debKey = $"{(ro.DealerCode ?? "").Trim().ToUpperInvariant()}|{ro.RONo.Trim().ToUpperInvariant()}";
                var debitAmount = Math.Round(debitLeftByRoKey.GetValueOrDefault(debKey), 2);
                var revenueCash = Math.Round(sumAmount - debitAmount, 2);

                ServiceCustomer? cus = null;
                if (!string.IsNullOrWhiteSpace(ro.CusID)) cusByCode.TryGetValue(ro.CusID.Trim(), out cus);
                ServiceCar? car = null;
                if (!string.IsNullOrWhiteSpace(ro.CarID)) carByCarId.TryGetValue(ro.CarID.Trim(), out car);

                totAmount += amount; totVat += amountVAT; totSum += sumAmount;
                totDebit += debitAmount; totCash += revenueCash; totIns += insAmount;

                items.Add(new
                {
                    index = i + 1,
                    roid = ro.Id,
                    dealerCode = ro.DealerCode ?? "",
                    roNo = "BG-" + ro.RONo,
                    plateNo = Clean(car?.PlateNo) ?? ro.LicensePlate,
                    checkInDate = ro.CheckInDate?.ToString("yyyy-MM-dd") ?? "",
                    paidCreatedDate = ro.PaidCreatedDate?.ToString("yyyy-MM-dd HH:mm") ?? "",
                    actualDeliveryDate = ro.ActualDeliveryDate?.ToString("yyyy-MM-dd HH:mm") ?? "",
                    cusName = Clean(cus?.CusName) ?? ro.CusName ?? "",
                    phoneNo = Clean(cus?.Tel) ?? Clean(cus?.Mobile) ?? Clean(ro.CusTel) ?? ro.CusMobile ?? "",
                    tradeMarkCode = Clean(car?.TradeMark) ?? ro.TradeMarkCode ?? "",
                    amount,
                    amountVAT,
                    sumAmount,
                    debitAmount,
                    revenueCash,
                    insAmount
                });
            }

            return Results.Ok(new
            {
                sourceMethod = isWh ? "Ser_InvReportRevenueRpt_WH (BizCarSv.WH.cs)" : "Ser_InvReportRevenueRpt (BizCarSv.Service.Report.cs:2861)",
                checkWH = isWh,
                count = items.Count,
                summary = new
                {
                    totalAmount = Math.Round(totAmount, 2),
                    totalAmountVAT = Math.Round(totVat, 2),
                    totalSumAmount = Math.Round(totSum, 2),
                    totalDebitAmount = Math.Round(totDebit, 2),
                    totalRevenueCash = Math.Round(totCash, 2),
                    totalInsAmount = Math.Round(totIns, 2)
                },
                items
            });
        }).RequireAuthorization();

        // =========================================================================
        // W5-9: BÁO CÁO TỔNG HỢP CÔNG NỢ BẢO HIỂM — FrmReportTotalInsDebit.cs
        // Nguồn LIVE: BizCarSv.Service.Report.cs:2184 (Ser_InvReportInsuranceDebitRpt) & BizCarSv.WH.cs
        // =========================================================================

        app.MapGet("/api/mod/reports/total-ins-debit", async (
            AppDbContext db, ITenantContext t, ClaimsPrincipal user,
            DateTime? fromDate,
            DateTime? toDate,
            string? dealerCode,
            bool? checkWH,
            string? userDealerCode) =>
        {
            var isWh = checkWH == true;
            var errCode = isWh ? "ErrCarSv_WH.Ser_InvReportInsuranceDebitRpt_WH" : "ErrCarSv.Ser_InvReportInsuranceDebitRpt";

            if (!fromDate.HasValue || !toDate.HasValue)
                return Results.BadRequest(new { error = errCode, message = "Ngày xem báo cáo không hợp lệ (chưa nhập từ/đến ngày)!" });
            if (toDate.Value.Date < fromDate.Value.Date)
                return Results.BadRequest(new { error = errCode, message = "Ngày xem báo cáo không hợp lệ!" });

            var (isHtc, effUserDealer) = ResolveDealerScope(user, userDealerCode);
            var reqDealer = Clean(dealerCode);
            if (string.Equals(reqDealer, "All", StringComparison.OrdinalIgnoreCase)) reqDealer = null;
            if (GuardDealerScope(isHtc, effUserDealer, reqDealer, "ErrCarSv") is { } denied)
                return denied;

            var effDealer = (!isHtc && effUserDealer is not null) ? effUserDealer : reqDealer;
            var dtFrom = fromDate.Value.Date;
            var dtTo = toDate.Value.Date.AddDays(1).AddSeconds(-1);

            var insList = await db.SerInsurances.Where(i => i.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var insDebits = await db.InsDebits.Where(d => d.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var insPays = await db.InsDebitPayments.Where(p => p.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var cusDebits2 = await db.CusDebits.Where(d => d.OrgId == t.OrgId && d.DebitType == "2").AsNoTracking().ToListAsync();
            var cusPays = await db.CusDebitPayments.Where(p => p.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var ros = await db.RepairOrders.Where(r => r.OrgId == t.OrgId).AsNoTracking().ToListAsync();

            var roByNo = ros.GroupBy(r => r.RONo, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
            var insByNo = insList.GroupBy(i => i.InsNo, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
            var insDebById = insDebits.ToDictionary(d => d.Id);
            var cusDeb2ById = cusDebits2.ToDictionary(d => d.Id);

            string? ResolveInsDebitDealer(InsDebit d)
            {
                if (!string.IsNullOrWhiteSpace(d.RONo) && roByNo.TryGetValue(d.RONo.Trim(), out var ro)) return Clean(ro.DealerCode);
                if (!string.IsNullOrWhiteSpace(d.InsNo) && insByNo.TryGetValue(d.InsNo.Trim(), out var ins)) return Clean(ins.DealerCode);
                return null;
            }

            var beforeDeb = new Dictionary<string, decimal>(StringComparer.OrdinalIgnoreCase);
            var beforePay = new Dictionary<string, decimal>(StringComparer.OrdinalIgnoreCase);
            var periodDeb = new Dictionary<string, decimal>(StringComparer.OrdinalIgnoreCase);
            var periodPay = new Dictionary<string, decimal>(StringComparer.OrdinalIgnoreCase);
            var hasBefore = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var hasPeriod = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (var d in insDebits)
            {
                var iNo = Clean(d.InsNo);
                if (iNo is null) continue;
                var dDealer = ResolveInsDebitDealer(d);
                if (effDealer is not null && !string.Equals(dDealer, effDealer, StringComparison.OrdinalIgnoreCase)) continue;

                var dt = d.DebitDate ?? d.CreatedAt;
                if (dt < dtFrom)
                {
                    beforeDeb[iNo] = beforeDeb.GetValueOrDefault(iNo) + d.DebitAmount;
                    hasBefore.Add(iNo);
                }
                else if (dt <= dtTo)
                {
                    periodDeb[iNo] = periodDeb.GetValueOrDefault(iNo) + d.DebitAmount;
                    hasPeriod.Add(iNo);
                }
            }

            foreach (var p in insPays)
            {
                if (!insDebById.TryGetValue(p.InsDebitId, out var deb)) continue;
                var iNo = Clean(deb.InsNo);
                if (iNo is null) continue;
                var pDealer = Clean(p.DealerCode) ?? ResolveInsDebitDealer(deb);
                if (effDealer is not null && !string.Equals(pDealer, effDealer, StringComparison.OrdinalIgnoreCase)) continue;

                var dt = p.PayDate ?? p.CreatedAt;
                if (dt < dtFrom)
                {
                    beforePay[iNo] = beforePay.GetValueOrDefault(iNo) + p.PaymentAmount;
                }
                else if (dt <= dtTo)
                {
                    periodPay[iNo] = periodPay.GetValueOrDefault(iNo) + p.PaymentAmount;
                }
            }

            foreach (var d in cusDebits2)
            {
                var iNo = Clean(d.InsNo);
                if (iNo is null) continue;
                if (effDealer is not null && !string.Equals(d.DealerCode, effDealer, StringComparison.OrdinalIgnoreCase)) continue;
                var dt = d.DebitDate ?? d.CreatedAt;
                if (dt < dtFrom)
                {
                    beforeDeb[iNo] = beforeDeb.GetValueOrDefault(iNo) + d.DebitAmount;
                    hasBefore.Add(iNo);
                }
                else if (dt <= dtTo)
                {
                    periodDeb[iNo] = periodDeb.GetValueOrDefault(iNo) + d.DebitAmount;
                    hasPeriod.Add(iNo);
                }
            }

            foreach (var p in cusPays)
            {
                if (!cusDeb2ById.TryGetValue(p.CusDebitId, out var deb)) continue;
                var iNo = Clean(deb.InsNo);
                if (iNo is null) continue;
                var pDealer = Clean(p.DealerCode) ?? Clean(deb.DealerCode);
                if (effDealer is not null && !string.Equals(pDealer, effDealer, StringComparison.OrdinalIgnoreCase)) continue;
                var dt = p.PayDate ?? p.CreatedAt;
                if (dt < dtFrom)
                    beforePay[iNo] = beforePay.GetValueOrDefault(iNo) + p.PaymentAmount;
                else if (dt <= dtTo)
                    periodPay[iNo] = periodPay.GetValueOrDefault(iNo) + p.PaymentAmount;
            }

            var allInsNos = hasBefore.Union(hasPeriod, StringComparer.OrdinalIgnoreCase)
                .OrderBy(x => x, StringComparer.OrdinalIgnoreCase)
                .ToList();

            var items = new List<object>();
            decimal sumTgd = 0m, sumPst = 0m, sumPsg = 0m, sumTgc = 0m;
            for (var i = 0; i < allInsNos.Count; i++)
            {
                var iNo = allInsNos[i];
                insByNo.TryGetValue(iNo, out var ins);
                var tgd = Math.Round(beforeDeb.GetValueOrDefault(iNo) - beforePay.GetValueOrDefault(iNo), 2);
                var pst = Math.Round(periodDeb.GetValueOrDefault(iNo), 2);
                var psg = Math.Round(periodPay.GetValueOrDefault(iNo), 2);
                var tgc = Math.Round(tgd + pst - psg, 2);

                sumTgd += tgd; sumPst += pst; sumPsg += psg; sumTgc += tgc;
                items.Add(new
                {
                    index = i + 1,
                    insNo = iNo,
                    insVieName = ins?.InsVieName ?? insDebits.FirstOrDefault(x => string.Equals(x.InsNo, iNo, StringComparison.OrdinalIgnoreCase))?.InsName ?? iNo,
                    address = ins?.Address ?? "",
                    telephone = ins?.Telephone ?? "",
                    tgd,
                    pst,
                    psg,
                    tgc
                });
            }

            return Results.Ok(new
            {
                sourceMethod = isWh ? "Ser_InvReportInsuranceDebitRpt_WH (BizCarSv.WH.cs)" : "Ser_InvReportInsuranceDebitRpt (BizCarSv.Service.Report.cs:2184)",
                checkWH = isWh,
                count = items.Count,
                summary = new
                {
                    totalTGD = Math.Round(sumTgd, 2),
                    totalPST = Math.Round(sumPst, 2),
                    totalPSG = Math.Round(sumPsg, 2),
                    totalTGC = Math.Round(sumTgc, 2)
                },
                items
            });
        }).RequireAuthorization();

        // =========================================================================
        // W5-10: BÁO CÁO TỔNG HỢP CÔNG NỢ PHẢI THU — FrmReportTotalReceivableDebit.cs
        // Nguồn LIVE: BizCarSv.Service.Report.cs:2605 (Ser_ReportReceivableDebitRpt) & BizCarSv.WH.cs:9500
        // =========================================================================

        app.MapGet("/api/mod/reports/total-receivable-debit", async (
            AppDbContext db, ITenantContext t, ClaimsPrincipal user,
            DateTime? toDate,
            string? dealerCode,
            bool? checkWH,
            string? userDealerCode) =>
        {
            var isWh = checkWH == true;
            var errCode = isWh ? "ErrCarSv_WH.Ser_ReportReceivableDebitRpt_WH" : "ErrCarSv.Ser_ReportReceivableDebitRpt";

            if (!toDate.HasValue)
                return Results.BadRequest(new { error = errCode, message = "Nhập ngày thống kê (Tính đến ngày)!" });

            var (isHtc, effUserDealer) = ResolveDealerScope(user, userDealerCode);
            var reqDealer = Clean(dealerCode);
            if (string.Equals(reqDealer, "All", StringComparison.OrdinalIgnoreCase)) reqDealer = null;
            if (GuardDealerScope(isHtc, effUserDealer, reqDealer, "ErrCarSv") is { } denied)
                return denied;

            var effDealer = (!isHtc && effUserDealer is not null) ? effUserDealer : reqDealer;
            var dtTo = toDate.Value.Date.AddDays(1).AddSeconds(-1);

            var insList = await db.SerInsurances.Where(i => i.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var insDebits = await db.InsDebits.Where(d => d.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var insPays = await db.InsDebitPayments.Where(p => p.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var cusDebits = await db.CusDebits.Where(d => d.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var cusPays = await db.CusDebitPayments.Where(p => p.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var customers = await db.ServiceCustomers.Where(c => c.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var ros = await db.RepairOrders.Where(r => r.OrgId == t.OrgId).AsNoTracking().ToListAsync();

            var roByNo = ros.GroupBy(r => r.RONo, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
            var insByNo = insList.GroupBy(i => i.InsNo, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
            var cusByCode = customers.GroupBy(c => c.CusCode, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
            var insDebById = insDebits.ToDictionary(d => d.Id);
            var cusDebById = cusDebits.ToDictionary(d => d.Id);

            string? ResolveInsDebitDealer(InsDebit d)
            {
                if (!string.IsNullOrWhiteSpace(d.RONo) && roByNo.TryGetValue(d.RONo.Trim(), out var ro)) return Clean(ro.DealerCode);
                if (!string.IsNullOrWhiteSpace(d.InsNo) && insByNo.TryGetValue(d.InsNo.Trim(), out var ins)) return Clean(ins.DealerCode);
                return null;
            }

            // 1. Bảo hiểm nợ (InsDebits + CusDebits DebitType='2')
            var insDebSum = new Dictionary<string, decimal>(StringComparer.OrdinalIgnoreCase);
            var insPaySum = new Dictionary<string, decimal>(StringComparer.OrdinalIgnoreCase);

            foreach (var d in insDebits)
            {
                var iNo = Clean(d.InsNo);
                if (iNo is null || (d.DebitDate ?? d.CreatedAt) > dtTo) continue;
                var dd = ResolveInsDebitDealer(d);
                if (effDealer is not null && !string.Equals(dd, effDealer, StringComparison.OrdinalIgnoreCase)) continue;
                insDebSum[iNo] = insDebSum.GetValueOrDefault(iNo) + d.DebitAmount;
            }
            foreach (var p in insPays)
            {
                if ((p.PayDate ?? p.CreatedAt) > dtTo || !insDebById.TryGetValue(p.InsDebitId, out var deb)) continue;
                var iNo = Clean(deb.InsNo);
                if (iNo is null) continue;
                var pd = Clean(p.DealerCode) ?? ResolveInsDebitDealer(deb);
                if (effDealer is not null && !string.Equals(pd, effDealer, StringComparison.OrdinalIgnoreCase)) continue;
                insPaySum[iNo] = insPaySum.GetValueOrDefault(iNo) + p.PaymentAmount;
            }
            foreach (var d in cusDebits.Where(x => x.DebitType == "2"))
            {
                var iNo = Clean(d.InsNo);
                if (iNo is null || (d.DebitDate ?? d.CreatedAt) > dtTo) continue;
                if (effDealer is not null && !string.Equals(d.DealerCode, effDealer, StringComparison.OrdinalIgnoreCase)) continue;
                insDebSum[iNo] = insDebSum.GetValueOrDefault(iNo) + d.DebitAmount;
            }
            foreach (var p in cusPays)
            {
                if ((p.PayDate ?? p.CreatedAt) > dtTo || !cusDebById.TryGetValue(p.CusDebitId, out var deb) || deb.DebitType != "2") continue;
                var iNo = Clean(deb.InsNo);
                if (iNo is null) continue;
                var pd = Clean(p.DealerCode) ?? Clean(deb.DealerCode);
                if (effDealer is not null && !string.Equals(pd, effDealer, StringComparison.OrdinalIgnoreCase)) continue;
                insPaySum[iNo] = insPaySum.GetValueOrDefault(iNo) + p.PaymentAmount;
            }

            // 2. Khách hàng nợ (CusDebits DebitType='1')
            var cusDebSum = new Dictionary<string, decimal>(StringComparer.OrdinalIgnoreCase);
            var cusPaySum = new Dictionary<string, decimal>(StringComparer.OrdinalIgnoreCase);

            foreach (var d in cusDebits.Where(x => x.DebitType == "1"))
            {
                var cId = Clean(d.CusId);
                if (cId is null || (d.DebitDate ?? d.CreatedAt) > dtTo) continue;
                if (effDealer is not null && !string.Equals(d.DealerCode, effDealer, StringComparison.OrdinalIgnoreCase)) continue;
                cusDebSum[cId] = cusDebSum.GetValueOrDefault(cId) + d.DebitAmount;
            }
            foreach (var p in cusPays)
            {
                if ((p.PayDate ?? p.CreatedAt) > dtTo || !cusDebById.TryGetValue(p.CusDebitId, out var deb) || deb.DebitType != "1") continue;
                var cId = Clean(deb.CusId);
                if (cId is null) continue;
                var pd = Clean(p.DealerCode) ?? Clean(deb.DealerCode);
                if (effDealer is not null && !string.Equals(pd, effDealer, StringComparison.OrdinalIgnoreCase)) continue;
                cusPaySum[cId] = cusPaySum.GetValueOrDefault(cId) + p.PaymentAmount;
            }

            var items = new List<object>();
            decimal totalDebit = 0m;
            var idx = 0;

            foreach (var iNo in insDebSum.Keys.OrderBy(x => x, StringComparer.OrdinalIgnoreCase))
            {
                var rem = Math.Round(insDebSum[iNo] - insPaySum.GetValueOrDefault(iNo), 2);
                if (rem == 0m) continue;
                insByNo.TryGetValue(iNo, out var ins);
                totalDebit += rem;
                items.Add(new
                {
                    index = ++idx,
                    code = iNo,
                    itemName = ins?.InsVieName ?? insDebits.FirstOrDefault(x => string.Equals(x.InsNo, iNo, StringComparison.OrdinalIgnoreCase))?.InsName ?? iNo,
                    address = ins?.Address ?? "",
                    phone = ins?.Telephone ?? "",
                    remark = "Bảo hiểm nợ",
                    debitAmount = rem
                });
            }

            foreach (var cId in cusDebSum.Keys.OrderBy(x => x, StringComparer.OrdinalIgnoreCase))
            {
                var rem = Math.Round(cusDebSum[cId] - cusPaySum.GetValueOrDefault(cId), 2);
                if (rem == 0m) continue;
                cusByCode.TryGetValue(cId, out var cus);
                totalDebit += rem;
                items.Add(new
                {
                    index = ++idx,
                    code = cId,
                    itemName = cus?.CusName ?? cusDebits.FirstOrDefault(x => string.Equals(x.CusId, cId, StringComparison.OrdinalIgnoreCase))?.CusName ?? cId,
                    address = cus?.Address ?? "",
                    phone = Clean(cus?.Tel) ?? cus?.Mobile ?? "",
                    remark = "Khách hàng nợ",
                    debitAmount = rem
                });
            }

            return Results.Ok(new
            {
                sourceMethod = isWh ? "Ser_ReportReceivableDebitRpt_WH (BizCarSv.WH.cs:9500)" : "Ser_ReportReceivableDebitRpt (BizCarSv.Service.Report.cs:2605)",
                checkWH = isWh,
                count = items.Count,
                totalDebitAmount = Math.Round(totalDebit, 2),
                items
            });
        }).RequireAuthorization();
    }
}

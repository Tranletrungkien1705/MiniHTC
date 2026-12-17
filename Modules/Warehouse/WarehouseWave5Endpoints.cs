using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using MiniHTC.Data;
using MiniHTC.Models;

namespace MiniHTC.Services;

/// <summary>
/// Endpoints Wave 5 cho Module Warehouse (11 màn hình StoFGPS / Transp Pivot / Tồn kho / Nhập-Xuất-Tồn / Xuất kho canonical từ 2010.HTC).
/// Tách hoàn toàn khỏi Program.cs (0 dòng sửa Program.cs) — chỉ nối 1 dòng từ WarehouseModuleEndpoints.MapWarehouseModuleEndpoints.
/// Toàn bộ route dùng chung AppDbContext (SQLite + PostgreSQL), lọc trước .Take(500), không SumAsync decimal,
/// kiểm tra phạm vi CheckHTCDirect / ResolveDealerScope / CheckDealerAccess, không sinh mã lỗi bịa.
/// </summary>
public static class WarehouseWave5Endpoints
{
    public static void MapWarehouseWave5Endpoints(this WebApplication app)
    {
        var g = app.MapGroup("/api/wh").RequireAuthorization();

        // ===== 1. Quản lý định vị xe tại Đại lý (port 1:1 FrmMngQLDinhViXeTaiDaiLy.cs — Views\StoFGPS) =====
        g.MapGet("/gps/dealer-cars", async (
            AppDbContext db, ITenantContext t, ClaimsPrincipal user,
            string? dealerCode, string? buPattern, string? vin, string? gpsNo,
            string? storageCode, string? syncStatus, int? page, int? pageSize) =>
        {
            var (scopedDealer, scopedBu, accessErr) = ResolveDealerScope(user, dealerCode, buPattern);
            if (accessErr is not null) return accessErr;

            var vinFilter = (vin ?? "").Trim().ToUpperInvariant();
            var gpsFilter = (gpsNo ?? "").Trim().ToUpperInvariant();
            var stoFilter = (storageCode ?? "").Trim().ToUpperInvariant();
            var syncFilter = (syncStatus ?? "").Trim();

            var dlQ = db.Dealers.Where(d => d.OrgId == t.OrgId && d.FlagActive == "1");
            if (scopedDealer.Length > 0) dlQ = dlQ.Where(d => d.DealerCode == scopedDealer);
            if (scopedBu.Length > 0) dlQ = dlQ.Where(d => d.BUCode != null && d.BUCode.StartsWith(scopedBu));
            var allowedDealers = await dlQ
                .ToDictionaryAsync(d => d.DealerCode, StringComparer.OrdinalIgnoreCase);

            var doCarQ = from d in db.DeliveryOrders
                         join dc in db.DeliveryOrderCars on d.Id equals dc.DoId
                         where d.OrgId == t.OrgId && dc.OrgId == t.OrgId
                            && dc.ConfirmStatus == "F" && dc.DeliveryEndDate != null
                         select new { d.DoNo, d.DealerCode, dc.Vin, dc.CarId, dc.StorageCode, dc.DeliveryOutDate, dc.DeliveryEndDate };

            if (vinFilter.Length > 0)
            {
                var pat = LikePattern(vinFilter);
                doCarQ = doCarQ.Where(x => EF.Functions.Like(x.Vin, pat, "\\"));
            }
            if (stoFilter.Length > 0)
                doCarQ = doCarQ.Where(x => x.StorageCode == stoFilter);

            var doCars = await doCarQ.OrderByDescending(x => x.DeliveryEndDate).AsNoTracking().ToListAsync();
            var vins = doCars.Select(x => x.Vin).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            var carIds = doCars.Where(x => !string.IsNullOrWhiteSpace(x.CarId)).Select(x => x.CarId!).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            var doNos = doCars.Select(x => x.DoNo).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

            // Nguồn BizHTC.Veloca.cs:1999-2068: xác định chủ sở hữu ĐL qua Dls_DealDetail (FlagCurrent="1") + DLS_Deal.DealerCodeBuyer + Sto_DlvMinutes (TDlvMnStatus in ('A','F'))
            var activeDeals = (await (from dd in db.DealerDealDetails
                                      join dl in db.DealerDeals on dd.DealId equals dl.Id
                                      where dd.OrgId == t.OrgId && dl.OrgId == t.OrgId
                                         && dd.FlagCurrent == "1"
                                         && carIds.Contains(dd.CarId)
                                      select new { dd.CarId, dl.DealerCodeBuyer, dd.DeliveryStatus, dd.DeliveryDate, dd.Id })
                .ToListAsync())
                .GroupBy(x => x.CarId, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(grp => grp.Key, grp => grp.OrderByDescending(z => z.Id).First(), StringComparer.OrdinalIgnoreCase);

            var dlvMinutesByDo = (await db.TranspDlvConfirms
                .Where(s => s.OrgId == t.OrgId && s.RefOrdNo != null && doNos.Contains(s.RefOrdNo))
                .Select(s => new { s.RefOrdNo, s.TDlvMnStatus })
                .ToListAsync())
                .GroupBy(s => s.RefOrdNo!, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(grp => grp.Key, grp => grp.ToList(), StringComparer.OrdinalIgnoreCase);

            var gpsTxByVin = (await db.GpsTransactions
                .Where(g0 => g0.OrgId == t.OrgId && vins.Contains(g0.Vin))
                .Select(g0 => new { g0.Vin, g0.GpsDvNo, g0.CreateDateTime })
                .ToListAsync())
                .GroupBy(g0 => g0.Vin, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(grp => grp.Key, grp => grp.OrderByDescending(z => z.CreateDateTime).First(), StringComparer.OrdinalIgnoreCase);

            var gpsQ = db.GpsInstalls.Where(x => x.OrgId == t.OrgId && vins.Contains(x.Vin));
            if (syncFilter.Length > 0)
                gpsQ = gpsQ.Where(x => x.SyncStatus == syncFilter);

            var gpsList = await gpsQ.AsNoTracking().ToListAsync();
            var gpsByVin = gpsList
                .GroupBy(x => x.Vin, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(grp => grp.Key, grp => grp.OrderByDescending(z => z.DateActive).First(), StringComparer.OrdinalIgnoreCase);

            var cvmMap = (await db.CarVinMasters.Where(c => c.OrgId == t.OrgId && vins.Contains(c.VIN)).AsNoTracking().ToListAsync())
                .GroupBy(c => c.VIN, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(grp => grp.Key, grp => grp.First(), StringComparer.OrdinalIgnoreCase);
            var models = (await db.CarModelStds.Where(m => m.OrgId == t.OrgId).Select(m => new { m.ModelCode, m.ModelName }).ToListAsync())
                .GroupBy(m => m.ModelCode, StringComparer.OrdinalIgnoreCase).ToDictionary(grp => grp.Key, grp => grp.First().ModelName ?? "", StringComparer.OrdinalIgnoreCase);
            var dlLocals = (await db.DealerStorageLocals.Where(s => s.OrgId == t.OrgId && s.FlagActive == "1").AsNoTracking().ToListAsync())
                .GroupBy(s => s.DealerCode, StringComparer.OrdinalIgnoreCase).ToDictionary(grp => grp.Key, grp => grp.First(), StringComparer.OrdinalIgnoreCase);
            var gpsAddrs = (await db.GpsDlvMinutesAddresses.Where(a => a.OrgId == t.OrgId && vins.Contains(a.VIN)).AsNoTracking().ToListAsync())
                .GroupBy(a => a.VIN, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(grp => grp.Key, grp => grp.OrderByDescending(z => z.DlvEndGPSDateTime).First(), StringComparer.OrdinalIgnoreCase);

            var rows = new List<object>();
            int cntSynced = 0, cntMapped = 0, cntMissingGps = 0;

            foreach (var dc in doCars)
            {
                if (dlvMinutesByDo.TryGetValue(dc.DoNo, out var sdms)
                    && !sdms.Any(s => s.TDlvMnStatus == "A" || s.TDlvMnStatus == "F"))
                    continue;

                string ownerDealer = dc.DealerCode;
                if (!string.IsNullOrWhiteSpace(dc.CarId) && activeDeals.TryGetValue(dc.CarId, out var deal))
                {
                    if (!string.IsNullOrWhiteSpace(deal.DealerCodeBuyer))
                        ownerDealer = deal.DealerCodeBuyer!;
                    else if ((deal.DeliveryStatus == "A" || deal.DeliveryStatus == "F") && deal.DeliveryDate.HasValue)
                        continue; // Đã giao xe bán lẻ tới khách hàng cuối
                }

                if (scopedDealer.Length > 0 && !string.Equals(ownerDealer, scopedDealer, StringComparison.OrdinalIgnoreCase)) continue;
                if (!allowedDealers.TryGetValue(ownerDealer, out var dl)) continue;
                gpsByVin.TryGetValue(dc.Vin, out var gps);
                gpsTxByVin.TryGetValue(dc.Vin, out var gpsTx);
                var resolvedGpsNo = !string.IsNullOrWhiteSpace(gpsTx?.GpsDvNo) ? gpsTx!.GpsDvNo : (gps?.GpsNo ?? "");
                if (gpsFilter.Length > 0 && !resolvedGpsNo.Contains(gpsFilter, StringComparison.OrdinalIgnoreCase)) continue;
                if (syncFilter.Length > 0 && gps is null) continue;

                cvmMap.TryGetValue(dc.Vin, out var cvm);
                dlLocals.TryGetValue(ownerDealer, out var dloc);
                gpsAddrs.TryGetValue(dc.Vin, out var gAddr);

                var mc = cvm?.ModelCode ?? "";
                models.TryGetValue(mc, out var mName);

                if (gps is not null || !string.IsNullOrWhiteSpace(resolvedGpsNo))
                {
                    if (gps?.SyncStatus == "Synced") cntSynced++;
                    if (gps?.MapStatus == "1") cntMapped++;
                }
                else cntMissingGps++;

                rows.Add(new
                {
                    dealerCode = ownerDealer,
                    dealerName = dl.DealerName,
                    localStorageCode = dloc?.StorageCode ?? "",
                    localStorageName = dloc?.StorageName ?? "",
                    vin = dc.Vin,
                    carId = dc.CarId ?? cvm?.CarId ?? "",
                    modelCode = mc,
                    modelName = mName ?? "",
                    specCode = cvm?.ActualSpec ?? cvm?.SpecCode ?? "",
                    colorCode = cvm?.ColorCode ?? "",
                    doNo = dc.DoNo,
                    deliveryOutDate = dc.DeliveryOutDate,
                    deliveryEndDate = dc.DeliveryEndDate,
                    gpsNo = resolvedGpsNo,
                    gpsBoxNo = gps?.GpsBoxNo ?? "",
                    mapStatus = gps?.MapStatus ?? "0",
                    syncStatus = gps?.SyncStatus ?? "None",
                    syncedAt = gps?.SyncedAt,
                    vinAddress = gps?.VinAddress ?? gAddr?.GPSAddress ?? dl.DealerAddress01 ?? dl.Address ?? "",
                    mapLongitude = gAddr?.MapLongitude,
                    mapLatitude = gAddr?.MapLatitude,
                    sellStatus = cvm?.SellStatus ?? "P"
                });
            }

            var total = rows.Count;
            var pg = Math.Max(1, page ?? 1);
            var ps = Math.Clamp(pageSize ?? 50, 1, 500);
            var items = rows.Skip((pg - 1) * ps).Take(ps).ToList();

            return Results.Ok(new
            {
                total,
                page = pg,
                pageSize = ps,
                count = items.Count,
                summary = new { totalCars = total, synced = cntSynced, mapped = cntMapped, missingGps = cntMissingGps },
                items
            });
        });

        // ===== 2. Quản lý lịch trình xe trên đường (port 1:1 FrmMngQLDinhViXeTrenDuong.cs — Views\StoFGPS) =====
        g.MapGet("/gps/on-way-cars", async (
            AppDbContext db, ITenantContext t, ClaimsPrincipal user,
            string? dealerCode, string? buPattern, string? transporterCode, string? dlvMinutesNo,
            string? vin, string? gpsNo, DateTime? fromDate, DateTime? toDate, int? page, int? pageSize) =>
        {
            var (scopedDealer, scopedBu, accessErr) = ResolveDealerScope(user, dealerCode, buPattern);
            if (accessErr is not null) return accessErr;

            var trFilter = (transporterCode ?? "").Trim().ToUpperInvariant();
            var dmFilter = (dlvMinutesNo ?? "").Trim().ToUpperInvariant();
            var vinFilter = (vin ?? "").Trim().ToUpperInvariant();
            var gpsFilter = (gpsNo ?? "").Trim().ToUpperInvariant();

            var dlQ = db.Dealers.Where(d => d.OrgId == t.OrgId);
            if (scopedDealer.Length > 0) dlQ = dlQ.Where(d => d.DealerCode == scopedDealer);
            if (scopedBu.Length > 0) dlQ = dlQ.Where(d => d.BUCode != null && d.BUCode.StartsWith(scopedBu));
            var allowedDealers = await dlQ.ToDictionaryAsync(d => d.DealerCode, StringComparer.OrdinalIgnoreCase);

            var now = DateTime.Now;
            var sdmQ = db.TranspDlvConfirms.Where(s => s.OrgId == t.OrgId
                && s.FDlvMnStatus == "A" && s.TDlvMnStatus == "P"
                && (s.DlvEndDate == null || s.DlvEndDate > now));
            if (scopedDealer.Length > 0) sdmQ = sdmQ.Where(s => s.DealerCode == scopedDealer);
            if (trFilter.Length > 0) sdmQ = sdmQ.Where(s => s.TransporterCode == trFilter);
            if (dmFilter.Length > 0)
            {
                var pat = LikePattern(dmFilter);
                sdmQ = sdmQ.Where(s => EF.Functions.Like(s.DlvMinutesNo, pat, "\\"));
            }
            if (fromDate.HasValue) sdmQ = sdmQ.Where(s => s.DlvStartDate >= fromDate.Value.Date);
            if (toDate.HasValue) sdmQ = sdmQ.Where(s => s.DlvStartDate <= toDate.Value.Date.AddDays(1).AddSeconds(-1));

            var heads = await sdmQ.OrderByDescending(s => s.DlvStartDate).AsNoTracking().ToListAsync();
            var headIds = heads.Select(h => h.Id).ToList();

            var carQ = db.TranspDlvConfirmCars.Where(c => c.OrgId == t.OrgId && headIds.Contains(c.TranspDlvConfirmId));
            if (vinFilter.Length > 0)
            {
                var pat = LikePattern(vinFilter);
                carQ = carQ.Where(c => EF.Functions.Like(c.VIN, pat, "\\"));
            }
            var headCars = await carQ.AsNoTracking().ToListAsync();
            var vins = headCars.Select(c => c.VIN).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

            var gpsInstalls = (await db.GpsInstalls.Where(g => g.OrgId == t.OrgId && vins.Contains(g.Vin)).AsNoTracking().ToListAsync())
                .GroupBy(g => g.Vin, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(grp => grp.Key, grp => grp.OrderByDescending(z => z.DateActive).First(), StringComparer.OrdinalIgnoreCase);
            var transporters = (await db.Transporters.Where(x => x.OrgId == t.OrgId).Select(x => new { x.TransporterCode, x.TransporterName }).ToListAsync())
                .GroupBy(x => x.TransporterCode, StringComparer.OrdinalIgnoreCase).ToDictionary(grp => grp.Key, grp => grp.First().TransporterName ?? "", StringComparer.OrdinalIgnoreCase);
            var provinces = (await db.MstProvinces.Where(p => p.OrgId == t.OrgId).Select(p => new { p.ProvinceCode, p.ProvinceName }).ToListAsync())
                .GroupBy(p => p.ProvinceCode, StringComparer.OrdinalIgnoreCase).ToDictionary(grp => grp.Key, grp => grp.First().ProvinceName ?? "", StringComparer.OrdinalIgnoreCase);
            var gpsAddrs = (await db.GpsDlvMinutesAddresses.Where(a => a.OrgId == t.OrgId && vins.Contains(a.VIN)).AsNoTracking().ToListAsync())
                .GroupBy(a => a.VIN, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(grp => grp.Key, grp => grp.OrderByDescending(z => z.DlvEndGPSDateTime).First(), StringComparer.OrdinalIgnoreCase);

            var hMap = heads.ToDictionary(h => h.Id);
            var rows = new List<object>();
            int cntWithGps = 0;

            foreach (var c in headCars)
            {
                if (!hMap.TryGetValue(c.TranspDlvConfirmId, out var h)) continue;
                if (!string.IsNullOrWhiteSpace(h.DealerCode) && !allowedDealers.ContainsKey(h.DealerCode)) continue;

                allowedDealers.TryGetValue(h.DealerCode ?? "", out var dl);
                transporters.TryGetValue(h.TransporterCode ?? "", out var trName);
                gpsInstalls.TryGetValue(c.VIN, out var gps);
                gpsAddrs.TryGetValue(c.VIN, out var gAddr);

                var fp = c.FProvinceCode ?? h.FProvinceCode ?? "";
                var tp = c.TProvinceCode ?? h.TProvinceCode ?? "";
                provinces.TryGetValue(fp, out var fpName);
                provinces.TryGetValue(tp, out var tpName);

                var gpsDvNo = !string.IsNullOrWhiteSpace(h.GPSDvNo) ? h.GPSDvNo! : (gps?.GpsNo ?? "");
                if (gpsFilter.Length > 0 && !gpsDvNo.Contains(gpsFilter, StringComparison.OrdinalIgnoreCase)) continue;
                if (gpsDvNo.Length > 0) cntWithGps++;

                rows.Add(new
                {
                    dlvMinutesNo = h.DlvMinutesNo,
                    transpReqNo = h.TranspReqNo ?? "",
                    refOrdNo = h.RefOrdNo ?? "",
                    vin = c.VIN,
                    modelCode = c.ModelCode,
                    dealerCode = h.DealerCode,
                    dealerName = dl?.DealerName ?? "",
                    transporterCode = h.TransporterCode,
                    transporterName = trName ?? "",
                    plateNo = h.PlateNo ?? "",
                    driverId = h.DriverId ?? "",
                    fStorageCode = h.FStorageCode ?? "",
                    tStorageCode = h.TStorageCode ?? "",
                    fromProvince = fpName ?? fp,
                    toProvince = tpName ?? tp,
                    dlvStartDate = c.DlvStartDate ?? h.DlvStartDate,
                    expectedDlvEndDate = h.ExpectedDlvEndDate,
                    fDlvMnStatus = h.FDlvMnStatus,
                    tDlvMnStatus = h.TDlvMnStatus,
                    gpsNo = gpsDvNo,
                    vinAddress = gps?.VinAddress ?? h.GPSDvAddress ?? gAddr?.GPSAddress ?? "",
                    mapLongitude = gAddr?.MapLongitude,
                    mapLatitude = gAddr?.MapLatitude,
                    syncStatus = gps?.SyncStatus ?? "None"
                });
            }

            var total = rows.Count;
            var pg = Math.Max(1, page ?? 1);
            var ps = Math.Clamp(pageSize ?? 50, 1, 500);
            var items = rows.Skip((pg - 1) * ps).Take(ps).ToList();

            return Results.Ok(new
            {
                total,
                page = pg,
                pageSize = ps,
                count = items.Count,
                summary = new { onWayTotal = total, withGps = cntWithGps, withoutGps = total - cntWithGps },
                items
            });
        });

        // ===== 3. Báo cáo Pivot Kế hoạch vận tải — TranspClient (port 1:1 FrmTranspPivotTranspPlan.cs — Rpt_PivotTransPlan) =====
        g.MapGet("/reports/transp-pivot-transp-plan", async (
            AppDbContext db, ITenantContext t, ClaimsPrincipal user,
            DateTime? dateFrom, DateTime? dateTo, string? dealerCode, string? transporterCode,
            string? mode, bool? dataWH, int? page, int? pageSize) =>
        {
            var claimTransp = (user.FindFirst("transporter_code")?.Value ?? "").Trim().ToUpperInvariant();
            var reqTransp = (transporterCode ?? "").Trim().ToUpperInvariant();
            if (claimTransp.Length > 0 && reqTransp.Length > 0 && !string.Equals(claimTransp, reqTransp, StringComparison.OrdinalIgnoreCase))
                return Results.BadRequest(new { error = $"Không có quyền truy cập nhà vận tải '{reqTransp}'.", code = "ErrTransporter.Rpt_PivotTransPlanForTransp" });
            var effectiveTransp = claimTransp.Length > 0 ? claimTransp : transporterCode;

            if (!dateFrom.HasValue)
                return Results.BadRequest(new { error = "Hãy nhập ngày từ.", code = "ErrTransporter.Rpt_PivotTransPlanForTransp" });
            if (dateTo.HasValue && dateFrom.Value.Date > dateTo.Value.Date)
                return Results.BadRequest(new { error = "Ngày từ không được lớn hơn ngày đến.", code = "ErrTransporter.Rpt_PivotTransPlanForTransp" });

            return await BuildTranspPlanPivotResultAsync(db, t.OrgId, dateFrom, dateTo, dealerCode, effectiveTransp, null, mode, dataWH, page, pageSize);
        });

        // ===== 4. Báo cáo Pivot Kế hoạch vận tải — ĐVVT xác nhận (port 1:1 FrmPivotTranspPlanF.cs — ReportPivotTranspPlanByStatusDVVT, Stage.Finished='F') =====
        g.MapGet("/reports/pivot-transp-plan-f", async (
            AppDbContext db, ITenantContext t, ClaimsPrincipal user,
            DateTime? dateFrom, DateTime? dateTo, string? dealerCode, string? transporterCode,
            string? mode, bool? dataWH, int? page, int? pageSize) =>
        {
            var claimTransp = (user.FindFirst("transporter_code")?.Value ?? "").Trim().ToUpperInvariant();
            var reqTransp = (transporterCode ?? "").Trim().ToUpperInvariant();
            if (claimTransp.Length > 0 && reqTransp.Length > 0 && !string.Equals(claimTransp, reqTransp, StringComparison.OrdinalIgnoreCase))
                return Results.BadRequest(new { error = $"Không có quyền truy cập nhà vận tải '{reqTransp}'.", code = "ErrTransporter.Rpt_PivotTransPlanForTransp" });
            var effectiveTransp = claimTransp.Length > 0 ? claimTransp : transporterCode;

            if (!dateFrom.HasValue)
                return Results.BadRequest(new { error = "Hãy nhập ngày từ.", code = "ErrTransporter.Rpt_PivotTransPlanForTransp" });
            if (dateTo.HasValue && dateFrom.Value.Date > dateTo.Value.Date)
                return Results.BadRequest(new { error = "Ngày từ không được lớn hơn ngày đến.", code = "ErrTransporter.Rpt_PivotTransPlanForTransp" });

            // Nguồn FrmPivotTranspPlanF truyền cứng strSPTTransporterStatusConditionList = TERP.Constants.Stage.Finished ("F")
            return await BuildTranspPlanPivotResultAsync(db, t.OrgId, dateFrom, dateTo, dealerCode, effectiveTransp, "F", mode, dataWH, page, pageSize);
        });

        // ===== 5. Báo cáo Tồn kho phân tuổi (port 1:1 FrmTonkho.cs — RptStatistic_HTCStock01_New20220321) =====
        g.MapGet("/reports/tonkho", async (
            AppDbContext db, ITenantContext t, ClaimsPrincipal user,
            DateTime? tDate, string? modelCode, string? specCode, string? flagDirect,
            bool? includeDetails, bool? dataWH, int? page, int? pageSize) =>
        {
            var directErr = CheckHTCDirect(user, flagDirect);
            if (directErr is not null) return directErr;

            var asOf = (tDate ?? DateTime.Now).Date;
            var asOfEnd = asOf.AddDays(1).AddSeconds(-1);
            var mcFilter = (modelCode ?? "").Trim().ToUpperInvariant();
            var scFilter = (specCode ?? "").Trim().ToUpperInvariant();

            // #tbl_CDOD_Active: CarId đã xuất kho tính tới tDate
            var shippedCarIds = (await db.DeliveryOrderCars
                .Where(c => c.OrgId == t.OrgId && (c.ConfirmStatus == "A" || c.ConfirmStatus == "F")
                    && c.DeliveryOutDate != null && c.DeliveryOutDate <= asOfEnd && c.CarId != null)
                .Select(c => c.CarId!)
                .Distinct()
                .ToListAsync())
                .ToHashSet(StringComparer.OrdinalIgnoreCase);

            var activeDoCars = await db.DeliveryOrderCars
                .Where(c => c.OrgId == t.OrgId && c.ConfirmStatus != "R" && c.ConfirmStatus != "C")
                .OrderByDescending(c => c.Id)
                .AsNoTracking().ToListAsync();
            var doMap = await db.DeliveryOrders.Where(d => d.OrgId == t.OrgId).ToDictionaryAsync(d => d.Id);

            var inTransitKeys = (await db.TranspDlvConfirms
                .Where(s => s.OrgId == t.OrgId && s.TranspReqType == "CARTRANSPORT"
                    && ((s.FDlvMnStatus == "A" && s.TDlvMnStatus == "A") || (s.FDlvMnStatus == "A" && s.TDlvMnStatus == "P")))
                .Join(db.TranspDlvConfirmCars.Where(c => c.OrgId == t.OrgId), s => s.Id, c => c.TranspDlvConfirmId, (s, c) => new { c.VIN, s.RefOrdNo })
                .AsNoTracking().ToListAsync())
                .Select(x => $"{x.VIN}|{x.RefOrdNo}".ToUpperInvariant())
                .ToHashSet();

            var cvQ = db.CarVinMasters.Where(c => c.OrgId == t.OrgId && (c.FlagActive == null || c.FlagActive == "1"));
            if (mcFilter.Length > 0) cvQ = cvQ.Where(c => c.ModelCode == mcFilter);
            if (scFilter.Length > 0) cvQ = cvQ.Where(c => c.SpecCode == scFilter || c.ActualSpec == scFilter);
            var allCars = await cvQ.AsNoTracking().ToListAsync();

            var specs = (await db.CarSpecs.Where(s => s.OrgId == t.OrgId).Select(s => new { s.SpecCode, s.SpecDesc }).ToListAsync())
                .GroupBy(s => s.SpecCode, StringComparer.OrdinalIgnoreCase).ToDictionary(grp => grp.Key, grp => grp.First().SpecDesc ?? "", StringComparer.OrdinalIgnoreCase);
            var models = (await db.CarModelStds.Where(m => m.OrgId == t.OrgId).Select(m => new { m.ModelCode, m.ModelName }).ToListAsync())
                .GroupBy(m => m.ModelCode, StringComparer.OrdinalIgnoreCase).ToDictionary(grp => grp.Key, grp => grp.First().ModelName ?? "", StringComparer.OrdinalIgnoreCase);

            var doByCarId = activeDoCars
                .Where(c => !string.IsNullOrWhiteSpace(c.CarId))
                .GroupBy(c => c.CarId!, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(grp => grp.Key, grp => grp.First(), StringComparer.OrdinalIgnoreCase);
            var doByVin = activeDoCars
                .Where(c => !string.IsNullOrWhiteSpace(c.Vin))
                .GroupBy(c => c.Vin, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(grp => grp.Key, grp => grp.First(), StringComparer.OrdinalIgnoreCase);

            var detailRows = new List<WhTonKhoDetailRow>();
            foreach (var cv in allCars)
            {
                if (!string.IsNullOrWhiteSpace(cv.CarId) && shippedCarIds.Contains(cv.CarId)) continue;

                DeliveryOrderCar? cdod = null;
                if (!string.IsNullOrWhiteSpace(cv.CarId)) doByCarId.TryGetValue(cv.CarId, out cdod);
                if (cdod is null && !string.IsNullOrWhiteSpace(cv.VIN)) doByVin.TryGetValue(cv.VIN, out cdod);

                string? doNo = null;
                if (cdod is not null && doMap.TryGetValue(cdod.DoId, out var doHdr))
                    doNo = doHdr.DoNo;

                if (doNo is not null && inTransitKeys.Contains($"{cv.VIN}|{doNo}".ToUpperInvariant()))
                    continue;

                bool isNotMapVin = string.IsNullOrWhiteSpace(cv.CarId);
                bool isLxxNotX = !isNotMapVin && doNo is not null && (cdod?.DeliveryOutDate is null || cdod.DeliveryOutDate.Value > asOfEnd);
                bool isMapVinNotLxx = !isNotMapVin && !isLxxNotX && cv.DeliveryStatus == "P" && !string.IsNullOrWhiteSpace(cv.VIN);

                if (!isNotMapVin && !isLxxNotX && !isMapVinNotLxx) continue;

                int? days = cv.StoreDate.HasValue ? (int)(asOf - cv.StoreDate.Value.Date).TotalDays : null;
                int bucket = days is null ? 0
                    : days < 0 ? -1
                    : days <= 14 ? 0
                    : days <= 30 ? 1
                    : days <= 90 ? 2
                    : days <= 180 ? 3
                    : days <= 360 ? 4 : 5;

                var mc = cv.ModelCode ?? "";
                var sc = cv.SpecCode ?? "";
                var asc = cv.ActualSpec ?? sc;
                models.TryGetValue(mc, out var mName);
                specs.TryGetValue(sc, out var sDesc);
                specs.TryGetValue(asc, out var asDesc);

                detailRows.Add(new WhTonKhoDetailRow(
                    cv.VIN, cv.CarId ?? "", mc, mName ?? "", sc, sDesc ?? "", asc, asDesc ?? "",
                    cv.StoreDate, days, bucket,
                    isMapVinNotLxx ? 1 : 0, isLxxNotX ? 1 : 0, isNotMapVin ? 1 : 0));
            }

            var grouped = detailRows
                .GroupBy(r => new { r.CVModelCode, r.CVModelName, r.CVSpecCode, r.CVSpecDescription, r.ActualSpec, r.AC_SpecDescription })
                .OrderBy(grp => grp.Key.CVModelCode).ThenBy(grp => grp.Key.CVSpecCode)
                .Select(grp =>
                {
                    int B(Func<WhTonKhoDetailRow, int> sel, int b) => grp.Where(x => x.Bucket == b).Sum(sel);
                    int m0 = B(x => x.MapVinNotLXX, 0), m1 = B(x => x.MapVinNotLXX, 1), m2 = B(x => x.MapVinNotLXX, 2), m3 = B(x => x.MapVinNotLXX, 3), m4 = B(x => x.MapVinNotLXX, 4), m5 = B(x => x.MapVinNotLXX, 5);
                    int l0 = B(x => x.LXXNotXKho, 0), l1 = B(x => x.LXXNotXKho, 1), l2 = B(x => x.LXXNotXKho, 2), l3 = B(x => x.LXXNotXKho, 3), l4 = B(x => x.LXXNotXKho, 4), l5 = B(x => x.LXXNotXKho, 5);
                    int n0 = B(x => x.NotMapVin, 0), n1 = B(x => x.NotMapVin, 1), n2 = B(x => x.NotMapVin, 2), n3 = B(x => x.NotMapVin, 3), n4 = B(x => x.NotMapVin, 4), n5 = B(x => x.NotMapVin, 5);

                    int totalMap = m0 + m1 + m2 + m3 + m4 + m5;
                    int totalLxx = l0 + l1 + l2 + l3 + l4 + l5;
                    int totalNotMap = n0 + n1 + n2 + n3 + n4 + n5;
                    int totalPbdk = totalMap + totalLxx;
                    int totalAll = totalPbdk + totalNotMap;

                    return new
                    {
                        grp.Key.CVModelCode,
                        grp.Key.CVModelName,
                        grp.Key.CVSpecCode,
                        grp.Key.CVSpecDescription,
                        grp.Key.ActualSpec,
                        grp.Key.AC_SpecDescription,
                        totalAll,
                        totalPbdk,
                        totalTon = totalNotMap,
                        totalMapVinNotLXX = totalMap,
                        totalLXXNotXKho = totalLxx,
                        totalNotMapVin = totalNotMap,
                        pbdk_0_14 = m0 + l0,
                        pbdk_15_30 = m1 + l1,
                        pbdk_31_90 = m2 + l2,
                        pbdk_91_180 = m3 + l3,
                        pbdk_181_360 = m4 + l4,
                        pbdk_361 = m5 + l5,
                        lxx_0_14 = l0,
                        lxx_15_30 = l1,
                        lxx_31_90 = l2,
                        lxx_91_180 = l3,
                        lxx_181_360 = l4,
                        lxx_361 = l5,
                        map_0_14 = m0,
                        map_15_30 = m1,
                        map_31_90 = m2,
                        map_91_180 = m3,
                        map_181_360 = m4,
                        map_361 = m5,
                        notMap_0_14 = n0,
                        notMap_15_30 = n1,
                        notMap_31_90 = n2,
                        notMap_91_180 = n3,
                        notMap_181_360 = n4,
                        notMap_361 = n5,
                        ton_0_14 = n0,
                        ton_15_30 = n1,
                        ton_31_90 = n2,
                        ton_91_180 = n3,
                        ton_181_360 = n4,
                        ton_361 = n5
                    };
                })
                .ToList();

            var total = grouped.Count;
            var pg = Math.Max(1, page ?? 1);
            var ps = Math.Clamp(pageSize ?? 50, 1, 500);
            var items = grouped.Skip((pg - 1) * ps).Take(ps).ToList();

            return Results.Ok(new
            {
                tDate = asOf.ToString("yyyy-MM-dd"),
                dataWH = dataWH ?? false,
                total,
                page = pg,
                pageSize = ps,
                count = items.Count,
                totals = new
                {
                    totalAll = detailRows.Count,
                    totalPbdk = detailRows.Sum(x => x.MapVinNotLXX + x.LXXNotXKho),
                    totalTon = detailRows.Sum(x => x.NotMapVin)
                },
                items,
                details = includeDetails == true ? detailRows : null
            });
        });

        // ===== 6. Báo cáo Pivot Tồn kho chi tiết (port 1:1 FrmPivotTonkho.cs — RptStatistic_HTCStock02_New20230509) =====
        g.MapGet("/reports/pivot-tonkho", async (
            AppDbContext db, ITenantContext t, ClaimsPrincipal user,
            DateTime? tDate, string? modelCode, string? storageCode, string? rangeDate,
            string? flagDirect, bool? dataWH, int? page, int? pageSize) =>
        {
            var directErr = CheckHTCDirect(user, flagDirect);
            if (directErr is not null) return directErr;

            var asOf = (tDate ?? DateTime.Now).Date;
            var mcFilter = (modelCode ?? "").Trim().ToUpperInvariant();
            var stoFilter = (storageCode ?? "").Trim().ToUpperInvariant();
            var rangeFilter = (rangeDate ?? "").Trim();

            var cvQ = db.CarVinMasters.Where(c => c.OrgId == t.OrgId
                && (c.FlagActive == null || c.FlagActive == "1")
                && c.PackingListNo != null && c.CarId == null);
            if (mcFilter.Length > 0) cvQ = cvQ.Where(c => c.ModelCode == mcFilter);
            if (stoFilter.Length > 0) cvQ = cvQ.Where(c => c.StorageCodeCurrent == stoFilter);
            var cvs = await cvQ.AsNoTracking().ToListAsync();

            var pdiQ = db.StoragePdiVins.Where(p => p.OrgId == t.OrgId
                && p.PDIStorageStatus == "P" && p.ModelCode != "HR-CKD" && p.FlagActive == "1");
            if (mcFilter.Length > 0) pdiQ = pdiQ.Where(p => p.ModelCode == mcFilter);
            var pdis = (stoFilter.Length == 0 || stoFilter == "PDI") ? await pdiQ.AsNoTracking().ToListAsync() : new List<StoragePdiVin>();

            var plNos = cvs.Select(c => c.PackingListNo!).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            var pls = (await db.PackingLists.Where(p => p.OrgId == t.OrgId && plNos.Contains(p.PLNo)).AsNoTracking().ToListAsync())
                .GroupBy(p => p.PLNo, StringComparer.OrdinalIgnoreCase).ToDictionary(grp => grp.Key, grp => grp.First(), StringComparer.OrdinalIgnoreCase);

            var models = (await db.CarModelStds.Where(m => m.OrgId == t.OrgId).Select(m => new { m.ModelCode, m.ModelName }).ToListAsync())
                .GroupBy(m => m.ModelCode, StringComparer.OrdinalIgnoreCase).ToDictionary(grp => grp.Key, grp => grp.First().ModelName ?? "", StringComparer.OrdinalIgnoreCase);
            var specs = (await db.CarSpecs.Where(s => s.OrgId == t.OrgId).Select(s => new { s.SpecCode, s.SpecDesc }).ToListAsync())
                .GroupBy(s => s.SpecCode, StringComparer.OrdinalIgnoreCase).ToDictionary(grp => grp.Key, grp => grp.First().SpecDesc ?? "", StringComparer.OrdinalIgnoreCase);
            var colors = (await db.MstCarColors.Where(c => c.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(c => $"{c.ModelCode}|{c.ColorCode}", StringComparer.OrdinalIgnoreCase)
                .ToDictionary(grp => grp.Key, grp => grp.First(), StringComparer.OrdinalIgnoreCase);
            var prices = await db.CarPrices
                .Where(p => p.OrgId == t.OrgId && p.SoType == "P" && p.EffectiveDate <= DateTime.Now)
                .OrderByDescending(p => p.EffectiveDate)
                .AsNoTracking().ToListAsync();

            decimal LookupPrice(string mc, string sc, string cc)
            {
                var p = prices.FirstOrDefault(x => string.Equals(x.ModelCode, mc, StringComparison.OrdinalIgnoreCase)
                    && string.Equals(x.SpecCode, sc, StringComparison.OrdinalIgnoreCase)
                    && string.Equals(x.ColorCode, cc, StringComparison.OrdinalIgnoreCase))
                    ?? prices.FirstOrDefault(x => string.Equals(x.ModelCode, mc, StringComparison.OrdinalIgnoreCase)
                    && string.Equals(x.SpecCode, sc, StringComparison.OrdinalIgnoreCase));
                return p?.Price ?? 0m;
            }

            string CalcRange(DateTime? refDate)
            {
                if (!refDate.HasValue) return "";
                var days = (int)(asOf - refDate.Value.Date).TotalDays;
                if (days < 0) return "";
                if (days <= 14) return "0-14";
                if (days <= 30) return "15-30";
                if (days <= 90) return "31-90";
                if (days <= 180) return "91-180";
                if (days <= 360) return "181-360";
                return ">360";
            }

            var rows = new List<WhPivotTonkhoRow>();

            foreach (var cv in cvs)
            {
                var mc = cv.ModelCode ?? "";
                var sc = cv.SpecCode ?? "";
                var asc = cv.ActualSpec ?? sc;
                var cc = cv.ColorCode ?? "";
                models.TryGetValue(mc, out var mName);
                specs.TryGetValue(sc, out var sDesc);
                specs.TryGetValue(asc, out var asDesc);
                colors.TryGetValue($"{mc}|{cc}", out var col);
                pls.TryGetValue(cv.PackingListNo ?? "", out var pl);

                var rng = CalcRange(cv.CQStartDate);
                if (rangeFilter.Length > 0 && !string.Equals(rng, rangeFilter, StringComparison.OrdinalIgnoreCase)) continue;

                var mstPrice = LookupPrice(mc, asc, cc);
                var unitPrice = mstPrice > 0m ? mstPrice : (cv.UnitPriceActual ?? 0m);
                var prodYear = (cv.ProductionMonth ?? "").Length >= 4 ? cv.ProductionMonth![..4] : (cv.VINYear ?? "");
                var coYear = cv.CODate?.Year.ToString() ?? "";

                rows.Add(new WhPivotTonkhoRow(
                    cv.VIN, mc, mName ?? "", sc, sDesc ?? "", asc, asDesc ?? "",
                    cc, col?.ColorExtNameVN ?? "", cv.StorageCodeCurrent ?? "",
                    prodYear, cv.ProductionYearActual ?? "", coYear, cv.LoaiThung ?? "",
                    rng, cv.FlagRepair ?? "0", cv.RepairRemark ?? "",
                    unitPrice, unitPrice,
                    pl?.ShippingDateStart, pl?.ShippingDateEnd, cv.StoreDate,
                    cv.CQStartDate, cv.CQEndDate, cv.TaxPaymentDate,
                    cv.CustomsClearanceDate, cv.CODate, cv.DRFullDocDate, 1));
            }

            var seenVins = rows.Select(r => r.VIN).ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var pv in pdis)
            {
                if (seenVins.Contains(pv.VIN)) continue;
                var mc = pv.ModelCode ?? "";
                var sc = pv.SpecCode ?? "";
                var cc = pv.ColorCode ?? "";
                models.TryGetValue(mc, out var mName);
                specs.TryGetValue(sc, out var sDesc);
                colors.TryGetValue($"{mc}|{cc}", out var col);

                var rng = CalcRange(pv.FinishDTime);
                if (rangeFilter.Length > 0 && !string.Equals(rng, rangeFilter, StringComparison.OrdinalIgnoreCase)) continue;

                var unitPrice = LookupPrice(mc, sc, cc);
                rows.Add(new WhPivotTonkhoRow(
                    pv.VIN, mc, mName ?? "", sc, sDesc ?? "", sc, sDesc ?? "",
                    cc, col?.ColorExtNameVN ?? "", "PDI",
                    "", "", "", "",
                    rng, "0", pv.Remark ?? "",
                    unitPrice, unitPrice,
                    null, null, pv.FinishDTime,
                    null, null, null, null, null, null, 1));
            }

            var total = rows.Count;
            var totalAmount = rows.Sum(r => r.TotalPrice);
            var pg = Math.Max(1, page ?? 1);
            var ps = Math.Clamp(pageSize ?? 50, 1, 500);
            var items = rows.Skip((pg - 1) * ps).Take(ps).ToList();

            var pivotByStorageModel = rows
                .GroupBy(r => new { r.ModelCode, r.ActualSpec, r.ColorCode, r.ModelName, r.ActualSpecDesc, r.ColorExtNameVN, r.RangeDate })
                .OrderBy(grp => grp.Key.ModelCode).ThenBy(grp => grp.Key.ActualSpec).ThenBy(grp => grp.Key.ColorCode).ThenBy(grp => grp.Key.RangeDate)
                .Select(grp => new
                {
                    cvModelCode = grp.Key.ModelCode,
                    actualSpec = grp.Key.ActualSpec,
                    cvColorCode = grp.Key.ColorCode,
                    modelName = grp.Key.ModelName,
                    ac_SpecDescription = grp.Key.ActualSpecDesc,
                    colorName = grp.Key.ColorExtNameVN,
                    range_Date = grp.Key.RangeDate,
                    total = grp.Count(),
                    totalPrice = grp.Sum(x => x.TotalPrice)
                })
                .ToList();

            return Results.Ok(new
            {
                tDate = asOf.ToString("yyyy-MM-dd"),
                dataWH = dataWH ?? false,
                total,
                totalAmount,
                page = pg,
                pageSize = ps,
                count = items.Count,
                pivotSummary = pivotByStorageModel,
                items
            });
        });

        // ===== 7. Báo cáo Tồn kho Đại lý (port 1:1 FrmTonKhoDL.cs — RptStatistic_GrpDealerInStock02) =====
        g.MapGet("/reports/tonkho-dl", async (
            AppDbContext db, ITenantContext t, ClaimsPrincipal user,
            string? dealerCode, string? buPattern, string? modelCode, string? dutyRange,
            bool? dataWH, int? page, int? pageSize) =>
        {
            var (scopedDealer, scopedBu, accessErr) = ResolveDealerScope(user, dealerCode, buPattern);
            if (accessErr is not null) return accessErr;

            var mcFilter = (modelCode ?? "").Trim().ToUpperInvariant();
            var rngFilter = (dutyRange ?? "").Trim();
            var asOf = DateTime.Now.Date;
            var asOfEnd = asOf.AddDays(1).AddSeconds(-1);

            var dlQ = db.Dealers.Where(d => d.OrgId == t.OrgId && d.FlagActive == "1");
            if (scopedDealer.Length > 0) dlQ = dlQ.Where(d => d.DealerCode == scopedDealer);
            if (scopedBu.Length > 0) dlQ = dlQ.Where(d => d.BUCode != null && d.BUCode.StartsWith(scopedBu));
            var dealers = await dlQ.ToDictionaryAsync(d => d.DealerCode, StringComparer.OrdinalIgnoreCase);

            var shippedCarIds = (await db.DeliveryOrderCars
                .Where(c => c.OrgId == t.OrgId && (c.ConfirmStatus == "A" || c.ConfirmStatus == "F")
                    && c.DeliveryOutDate != null && c.DeliveryOutDate <= asOfEnd && c.CarId != null)
                .Select(c => c.CarId!).Distinct().ToListAsync())
                .ToHashSet(StringComparer.OrdinalIgnoreCase);

            var inTransitKeys = (await db.TranspDlvConfirms
                .Where(s => s.OrgId == t.OrgId && s.TranspReqType == "CARTRANSPORT"
                    && ((s.FDlvMnStatus == "A" && s.TDlvMnStatus == "A") || (s.FDlvMnStatus == "A" && s.TDlvMnStatus == "P")))
                .Join(db.TranspDlvConfirmCars.Where(c => c.OrgId == t.OrgId), s => s.Id, c => c.TranspDlvConfirmId, (s, c) => new { c.VIN, s.RefOrdNo })
                .AsNoTracking().ToListAsync())
                .Select(x => $"{x.VIN}|{x.RefOrdNo}".ToUpperInvariant())
                .ToHashSet();

            var cvQ = db.CarVinMasters.Where(c => c.OrgId == t.OrgId
                && (c.FlagActive == null || c.FlagActive == "1")
                && (c.FlagEarlyCancel == null || c.FlagEarlyCancel == "0")
                && c.DealerCode != null && c.CarId != null);
            if (scopedDealer.Length > 0) cvQ = cvQ.Where(c => c.DealerCode == scopedDealer);
            if (mcFilter.Length > 0) cvQ = cvQ.Where(c => c.ModelCode == mcFilter);

            var cars = await cvQ.AsNoTracking().ToListAsync();
            var carIds = cars.Select(c => c.CarId!).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            var vins = cars.Select(c => c.VIN).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

            var doCars = await db.DeliveryOrderCars
                .Where(c => c.OrgId == t.OrgId && c.CarId != null && carIds.Contains(c.CarId)
                    && c.ConfirmStatus != "R" && c.ConfirmStatus != "C")
                .AsNoTracking().ToListAsync();
            var doHdrs = await db.DeliveryOrders.Where(d => d.OrgId == t.OrgId).ToDictionaryAsync(d => d.Id);

            // Thanh toán & bảo lãnh (tính tổng trên memory, KHÔNG dùng SumAsync decimal; lọc d.GuaranteeNo == null theo RptSQLQuery.cs:5910,5929 để không tính trùng bảo lãnh)
            var pmtRows = await (from d in db.PmtPaymentDetails
                                 join p in db.PmtPayments on d.PaymentNo equals p.PaymentNo
                                 where d.OrgId == t.OrgId && p.OrgId == t.OrgId
                                    && d.CarId != null && carIds.Contains(d.CarId)
                                    && (d.GuaranteeNo == null || d.GuaranteeNo == "")
                                    && (p.PaymentStatus == "A" || p.PaymentStatus == "F")
                                 select new { d.CarId, Amt = d.Amount ?? 0m }).ToListAsync();
            var pmtByCar = pmtRows.GroupBy(x => x.CarId!, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(grp => grp.Key, grp => grp.Sum(x => x.Amt), StringComparer.OrdinalIgnoreCase);

            var grtRows = await (from gd in db.BankGuaranteeDtls
                                 join gr in db.BankGuarantees on gd.GuaranteeId equals gr.Id
                                 where gd.OrgId == t.OrgId && gr.OrgId == t.OrgId
                                    && gd.CarId != null && carIds.Contains(gd.CarId)
                                    && (gd.GuaranteeDetailStatus == "A" || gd.GuaranteeDetailStatus == "F")
                                    && (gr.Status == "A" || gr.Status == "F")
                                 select new { gd.CarId, gd.GrtValue }).ToListAsync();
            var grtByCar = grtRows.GroupBy(x => x.CarId!, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(grp => grp.Key, grp => grp.Sum(x => x.GrtValue), StringComparer.OrdinalIgnoreCase);

            var soLines = await (from sol in db.SalesOrderLines
                                 join so in db.SalesOrders on sol.SalesOrderId equals so.Id
                                 where sol.OrgId == t.OrgId && so.OrgId == t.OrgId
                                 select new { so.SoCode, sol.ModelCode, sol.SpecCode, sol.ColorCode, sol.DepositDutyEndDate, sol.ApprovedDate }).ToListAsync();
            var specs = (await db.CarSpecs.Where(s => s.OrgId == t.OrgId).Select(s => new { s.SpecCode, s.SpecDesc }).ToListAsync())
                .GroupBy(s => s.SpecCode, StringComparer.OrdinalIgnoreCase).ToDictionary(grp => grp.Key, grp => grp.First().SpecDesc ?? "", StringComparer.OrdinalIgnoreCase);
            var models = (await db.CarModelStds.Where(m => m.OrgId == t.OrgId).Select(m => new { m.ModelCode, m.ModelName }).ToListAsync())
                .GroupBy(m => m.ModelCode, StringComparer.OrdinalIgnoreCase).ToDictionary(grp => grp.Key, grp => grp.First().ModelName ?? "", StringComparer.OrdinalIgnoreCase);
            var colors = (await db.MstCarColors.Where(c => c.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(c => $"{c.ModelCode}|{c.ColorCode}", StringComparer.OrdinalIgnoreCase).ToDictionary(grp => grp.Key, grp => grp.First(), StringComparer.OrdinalIgnoreCase);

            var rows = new List<WhTonKhoDlRow>();

            foreach (var c in cars)
            {
                if (shippedCarIds.Contains(c.CarId!)) continue;
                if (!dealers.TryGetValue(c.DealerCode ?? "", out var dl)) continue;

                var cdod = doCars.FirstOrDefault(x => string.Equals(x.CarId, c.CarId, StringComparison.OrdinalIgnoreCase));
                string? doNo = null;
                if (cdod is not null && doHdrs.TryGetValue(cdod.DoId, out var hdr)) doNo = hdr.DoNo;
                if (doNo is not null && inTransitKeys.Contains($"{c.VIN}|{doNo}".ToUpperInvariant())) continue;

                var sol = soLines.FirstOrDefault(l => string.Equals(l.SoCode, c.SOCode, StringComparison.OrdinalIgnoreCase)
                    && string.Equals(l.ModelCode, c.ModelCode, StringComparison.OrdinalIgnoreCase)
                    && string.Equals(l.SpecCode, c.RootSpec ?? c.SpecCode, StringComparison.OrdinalIgnoreCase)
                    && string.Equals(l.ColorCode, c.ColorCode, StringComparison.OrdinalIgnoreCase));

                var dutyEnd = sol?.DepositDutyEndDate ?? c.DepositDutyEndDate;
                int dutyDays = dutyEnd.HasValue ? (int)(asOf - dutyEnd.Value.Date).TotalDays : 0;

                pmtByCar.TryGetValue(c.CarId!, out var paid);
                grtByCar.TryGetValue(c.CarId!, out var grt);
                decimal unitPrice = c.UnitPriceActual ?? 0m;
                decimal dutyPct = unitPrice > 0m ? Math.Round((paid + grt) / unitPrice * 100m, 2) : 0m;

                string pctRange = dutyPct <= 0m ? "0%" : dutyPct < 100m ? "> 0% và < 100%" : "100%";
                string daysRange = !dutyEnd.HasValue ? "00-15"
                    : dutyDays < 0 ? "< 0"
                    : dutyDays <= 15 ? "00-15"
                    : dutyDays <= 30 ? "16-30"
                    : dutyDays <= 45 ? "31-45"
                    : dutyDays <= 60 ? "46-60" : "Trên 61";

                if (rngFilter.Length > 0 && !string.Equals(pctRange, rngFilter, StringComparison.OrdinalIgnoreCase)) continue;

                models.TryGetValue(c.ModelCode ?? "", out var mName);
                specs.TryGetValue(c.SpecCode ?? "", out var sDesc);
                colors.TryGetValue($"{c.ModelCode}|{c.ColorCode}", out var col);

                rows.Add(new WhTonKhoDlRow(
                    c.DealerCode ?? "", dl.DealerName, c.CarId!, c.VIN,
                    c.ModelCode ?? "", mName ?? "", c.SpecCode ?? "", sDesc ?? "",
                    c.ColorCode ?? "", col?.ColorExtNameVN ?? "",
                    c.SOCode ?? "", sol?.ApprovedDate, dutyEnd,
                    dutyDays, daysRange, dutyPct, pctRange,
                    unitPrice, paid, grt, 1));
            }

            var total = rows.Count;
            var pg = Math.Max(1, page ?? 1);
            var ps = Math.Clamp(pageSize ?? 50, 1, 500);
            var items = rows.Skip((pg - 1) * ps).Take(ps).ToList();

            var pivotSummary = rows
                .GroupBy(r => new { r.DealerCode, r.DealerName, r.ModelCode })
                .OrderBy(grp => grp.Key.DealerCode).ThenBy(grp => grp.Key.ModelCode)
                .Select(grp => new { grp.Key.DealerCode, grp.Key.DealerName, grp.Key.ModelCode, total = grp.Count() })
                .ToList();

            return Results.Ok(new
            {
                tDate = asOf.ToString("yyyy-MM-dd"),
                dataWH = dataWH ?? false,
                total,
                page = pg,
                pageSize = ps,
                count = items.Count,
                pivotSummary,
                items
            });
        });

        // ===== 8. Báo cáo Tồn kho 5 ngày / Đại lý Pivot (port 1:1 FrmFiveDealerStockPivot.cs — RptStatistic_GrpDealer03_New20181115) =====
        g.MapGet("/reports/five-dealer-stock-pivot", async (
            AppDbContext db, ITenantContext t, ClaimsPrincipal user,
            string? dealerCode, string? modelCode, string? flagDirect, bool? dataWH, int? page, int? pageSize) =>
        {
            var directErr = CheckHTCDirect(user, flagDirect);
            if (directErr is not null) return directErr;

            var dlFilter = (dealerCode ?? "").Trim().ToUpperInvariant();
            var mcFilter = (modelCode ?? "").Trim().ToUpperInvariant();
            var asOfEnd = DateTime.Now.Date.AddDays(1).AddSeconds(-1);

            var fiveGroupCodes = new[] { "VN009", "VN068", "VN063", "VN012", "VN064", "VS086" };

            // Nguồn RptStatistic_GrpDealer03 + BizHTC.Common.cs:2512-2515: lọc nhóm ('VN009','VN068','VN063','VN012','VN064','VS086'), DeliveryEndDate <= @strTDate và ConfirmStatus = 'F', chưa bán lẻ (DealerCodeBuyer == null && DeliveryStatus in ('A','F') && DeliveryDate != null && DeliveryDate <= asOfEnd)
            var deliveredQ = from d in db.DeliveryOrders
                             join dc in db.DeliveryOrderCars on d.Id equals dc.DoId
                             where d.OrgId == t.OrgId && dc.OrgId == t.OrgId
                                && fiveGroupCodes.Contains(d.DealerCode)
                                && dc.ConfirmStatus == "F" && dc.DeliveryEndDate != null && dc.DeliveryEndDate <= asOfEnd
                             select new { d.DoNo, d.DealerCode, dc.CarId, dc.Vin, dc.ModelCode, dc.ColorCode, dc.DeliveryEndDate };

            if (dlFilter.Length > 0) deliveredQ = deliveredQ.Where(x => x.DealerCode == dlFilter);
            if (mcFilter.Length > 0) deliveredQ = deliveredQ.Where(x => x.ModelCode == mcFilter);

            var delivered = await deliveredQ.AsNoTracking().ToListAsync();
            var carIds = delivered.Select(x => x.CarId ?? x.Vin).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

            var retailedCarIds = (await (from dd in db.DealerDealDetails
                                         join dl in db.DealerDeals on dd.DealId equals dl.Id
                                         where dd.OrgId == t.OrgId && dl.OrgId == t.OrgId
                                            && dl.DealerCodeBuyer == null
                                            && (dd.DeliveryStatus == "A" || dd.DeliveryStatus == "F")
                                            && dd.DeliveryDate != null && dd.DeliveryDate <= asOfEnd
                                            && carIds.Contains(dd.CarId)
                                         select dd.CarId).Distinct().AsNoTracking().ToListAsync())
                .ToHashSet(StringComparer.OrdinalIgnoreCase);

            var dealers = (await db.Dealers.Where(d => d.OrgId == t.OrgId && fiveGroupCodes.Contains(d.DealerCode))
                .Select(d => new { d.DealerCode, d.DealerName }).ToListAsync())
                .GroupBy(d => d.DealerCode, StringComparer.OrdinalIgnoreCase).ToDictionary(grp => grp.Key, grp => grp.First().DealerName, StringComparer.OrdinalIgnoreCase);
            var models = (await db.CarModelStds.Where(m => m.OrgId == t.OrgId).Select(m => new { m.ModelCode, m.ModelName }).ToListAsync())
                .GroupBy(m => m.ModelCode, StringComparer.OrdinalIgnoreCase).ToDictionary(grp => grp.Key, grp => grp.First().ModelName ?? "", StringComparer.OrdinalIgnoreCase);
            var vins = delivered.Select(x => x.Vin).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            var cvMap = (await db.CarVinMasters.Where(c => c.OrgId == t.OrgId && (c.FlagActive == null || c.FlagActive == "1") && vins.Contains(c.VIN)).AsNoTracking().ToListAsync())
                .GroupBy(c => c.VIN, StringComparer.OrdinalIgnoreCase).ToDictionary(grp => grp.Key, grp => grp.First(), StringComparer.OrdinalIgnoreCase);

            var raw = new List<(string DealerCode, string DealerName, string ModelCode, string ModelName, string SpecCode, string ColorCode)>();
            foreach (var row in delivered)
            {
                var key = string.IsNullOrWhiteSpace(row.CarId) ? row.Vin : row.CarId!;
                if (retailedCarIds.Contains(key)) continue;
                if (!cvMap.TryGetValue(row.Vin, out var cv)) continue;

                var dlCode = row.DealerCode;
                var mc = cv.ModelCode ?? row.ModelCode ?? "";
                dealers.TryGetValue(dlCode, out var dlName);
                models.TryGetValue(mc, out var mName);

                raw.Add((dlCode, dlName ?? dlCode, mc, mName ?? "", cv.SpecCode ?? "", cv.ColorCode ?? row.ColorCode ?? ""));
            }

            var grouped = raw
                .GroupBy(x => new { x.DealerCode, x.DealerName, x.ModelCode, x.ModelName, x.SpecCode, x.ColorCode })
                .OrderBy(grp => grp.Key.DealerCode).ThenBy(grp => grp.Key.ModelCode)
                .Select(grp => new
                {
                    mdDealerCode = grp.Key.DealerCode,
                    mdDealerName = grp.Key.DealerName,
                    cvModelCode = grp.Key.ModelCode,
                    cvModelName = grp.Key.ModelName,
                    specCode = grp.Key.SpecCode,
                    colorCode = grp.Key.ColorCode,
                    total = grp.Count()
                })
                .ToList();

            // Right-join nhóm 6 đại lý: điền đủ dòng tổng = 0 nếu đại lý trong phạm vi không có tồn
            var presentDealers = grouped.Select(x => x.mdDealerCode).ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var gc in fiveGroupCodes)
            {
                if (dlFilter.Length > 0 && !string.Equals(gc, dlFilter, StringComparison.OrdinalIgnoreCase)) continue;
                if (presentDealers.Contains(gc)) continue;
                dealers.TryGetValue(gc, out var dlName);
                grouped.Add(new
                {
                    mdDealerCode = gc,
                    mdDealerName = dlName ?? gc,
                    cvModelCode = "",
                    cvModelName = "",
                    specCode = "",
                    colorCode = "",
                    total = 0
                });
            }
            grouped = grouped.OrderBy(x => x.mdDealerCode).ThenBy(x => x.cvModelCode).ToList();

            var total = grouped.Count;
            var pg = Math.Max(1, page ?? 1);
            var ps = Math.Clamp(pageSize ?? 50, 1, 500);
            var items = grouped.Skip((pg - 1) * ps).Take(ps).ToList();

            return Results.Ok(new
            {
                dataWH = dataWH ?? false,
                total,
                totalCars = raw.Count,
                page = pg,
                pageSize = ps,
                count = items.Count,
                items
            });
        });

        // ===== 9. Báo cáo Trạng thái tồn kho ĐN / HP / NB (port 1:1 FrmStatusStockReport.cs — StatusReportStockCollection) =====
        g.MapGet("/reports/status-stock", async (
            AppDbContext db, ITenantContext t, ClaimsPrincipal user,
            DateTime? dateTo, string? dealerCode, string? buPattern, string? modelCode, int? page, int? pageSize) =>
        {
            if (!dateTo.HasValue)
                return Results.BadRequest(new { error = "Hãy nhập thời gian xuất dữ liệu đến.", code = "ErrHTC.RptStatistic_HTCStock01" });

            var (scopedDealer, scopedBu, accessErr) = ResolveDealerScope(user, dealerCode, buPattern);
            if (accessErr is not null) return accessErr;

            var asOfEnd = dateTo.Value.Date.AddDays(1).AddSeconds(-1);
            var mcFilter = (modelCode ?? "").Trim().ToUpperInvariant();

            var shippedVins = (await db.DeliveryOrderCars
                .Where(c => c.OrgId == t.OrgId && (c.ConfirmStatus == "A" || c.ConfirmStatus == "F")
                    && c.DeliveryOutDate != null && c.DeliveryOutDate <= asOfEnd)
                .Select(c => c.Vin).Distinct().ToListAsync())
                .ToHashSet(StringComparer.OrdinalIgnoreCase);

            var cvQ = db.CarVinMasters.Where(c => c.OrgId == t.OrgId && (c.FlagActive == null || c.FlagActive == "1"));
            if (scopedDealer.Length > 0) cvQ = cvQ.Where(c => c.DealerCode == scopedDealer);
            if (mcFilter.Length > 0) cvQ = cvQ.Where(c => c.ModelCode == mcFilter);
            var cars = await cvQ.AsNoTracking().ToListAsync();

            if (scopedBu.Length > 0)
            {
                var buDealers = (await db.Dealers.Where(d => d.OrgId == t.OrgId && d.BUCode != null && d.BUCode.StartsWith(scopedBu))
                    .Select(d => d.DealerCode).ToListAsync()).ToHashSet(StringComparer.OrdinalIgnoreCase);
                cars = cars.Where(c => string.IsNullOrWhiteSpace(c.DealerCode) || buDealers.Contains(c.DealerCode)).ToList();
            }

            var plNos = cars.Where(c => !string.IsNullOrWhiteSpace(c.PackingListNo)).Select(c => c.PackingListNo!).Distinct().ToList();
            var pls = (await db.PackingLists.Where(p => p.OrgId == t.OrgId && plNos.Contains(p.PLNo)).AsNoTracking().ToListAsync())
                .GroupBy(p => p.PLNo, StringComparer.OrdinalIgnoreCase).ToDictionary(grp => grp.Key, grp => grp.First(), StringComparer.OrdinalIgnoreCase);
            var storages = (await db.Storages.Where(s => s.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(s => s.StorageCode, StringComparer.OrdinalIgnoreCase).ToDictionary(grp => grp.Key, grp => grp.First(), StringComparer.OrdinalIgnoreCase);

            string MapRegion(string? storageCode)
            {
                var sc = (storageCode ?? "").Trim().ToUpperInvariant();
                if (sc.Contains("DN") || sc.Contains("DANANG") || sc.StartsWith("KDN")) return "DN";
                if (sc.Contains("HP") || sc.Contains("HAIPHONG") || sc.StartsWith("KHP")) return "HP";
                if (storages.TryGetValue(sc, out var sto))
                {
                    var p = (sto.ProvinceCode ?? "").ToUpperInvariant();
                    if (p.Contains("DN") || p == "48") return "DN";
                    if (p.Contains("HP") || p == "31") return "HP";
                }
                return "NB";
            }

            var groups = new Dictionary<string, WhStatusStockRow>(StringComparer.OrdinalIgnoreCase);

            foreach (var c in cars)
            {
                if (shippedVins.Contains(c.VIN)) continue;
                var mc = c.ModelCode ?? "";
                var sc = c.SpecCode ?? "";
                var key = $"{mc}|{sc}";
                if (!groups.TryGetValue(key, out var acc))
                {
                    acc = new WhStatusStockRow { Model = mc, SpecCode = sc, DealerCode = c.DealerCode ?? "" };
                    groups[key] = acc;
                }

                var reg = MapRegion(c.StorageCodeCurrent ?? c.StorageCodeInit);
                bool isReal = c.StoreDate.HasValue && c.StoreDate.Value <= asOfEnd;
                bool isExp = !isReal && ((c.CQExpectedDate.HasValue && c.CQExpectedDate.Value <= asOfEnd)
                    || (!string.IsNullOrWhiteSpace(c.PackingListNo) && pls.TryGetValue(c.PackingListNo!, out var pl) && pl.ShippingDateEndExpected <= asOfEnd));

                if (isReal)
                {
                    if (reg == "DN") acc.SLTKTT1++;
                    else if (reg == "HP") acc.SLTKTT2++;
                    else acc.SLTKTT3++;
                }
                else if (isExp)
                {
                    if (reg == "DN") acc.SLTKDK1++;
                    else if (reg == "HP") acc.SLTKDK2++;
                    else acc.SLTKDK3++;
                }
            }

            var ordered = groups.Values
                .Where(x => x.AmountRealityTotal > 0 || x.AmountExpecTotal > 0)
                .OrderBy(x => x.Model).ThenBy(x => x.SpecCode)
                .ToList();

            var total = ordered.Count;
            var pg = Math.Max(1, page ?? 1);
            var ps = Math.Clamp(pageSize ?? 50, 1, 500);
            var items = ordered.Skip((pg - 1) * ps).Take(ps).Select((x, i) => new
            {
                index = (pg - 1) * ps + i + 1,
                x.DealerCode,
                x.Model,
                x.SpecCode,
                sltktt1 = x.SLTKTT1,
                sltktt2 = x.SLTKTT2,
                sltktt3 = x.SLTKTT3,
                amountRealityTotal = x.AmountRealityTotal,
                sltkdk1 = x.SLTKDK1,
                sltkdk2 = x.SLTKDK2,
                sltkdk3 = x.SLTKDK3,
                amountExpecTotal = x.AmountExpecTotal
            }).ToList();

            return Results.Ok(new
            {
                dateTo = dateTo.Value.ToString("yyyy-MM-dd"),
                total,
                page = pg,
                pageSize = ps,
                count = items.Count,
                totals = new
                {
                    realityTotal = ordered.Sum(x => x.AmountRealityTotal),
                    expectedTotal = ordered.Sum(x => x.AmountExpecTotal)
                },
                items
            });
        });

        // ===== 10. Báo cáo Nhập Xuất Tồn thế chấp trong kỳ (port 1:1 FrmNhapXuatTon.cs — Rpt_NhapXuatTonTrongKy_New20190213) =====
        g.MapGet("/reports/nhap-xuat-ton", async (
            AppDbContext db, ITenantContext t, ClaimsPrincipal user,
            DateTime? dateFrom, DateTime? dateTo, string? bankCode, string? flagDirect,
            bool? includeDetails, bool? dataWH, int? page, int? pageSize) =>
        {
            var directErr = CheckHTCDirect(user, flagDirect);
            if (directErr is not null) return directErr;

            if (!dateFrom.HasValue)
                return Results.BadRequest(new { error = "Phải chọn ngày báo cáo từ.", code = "ErrHTC.Rpt_NhapXuatTonTrongKy_InvalidDateInput" });

            var fromD = dateFrom.Value.Date;
            var toD = (dateTo ?? DateTime.Now).Date.AddDays(1).AddSeconds(-1);
            if (fromD > toD)
                return Results.BadRequest(new { error = "Ngày từ không được lớn hơn ngày đến.", code = "ErrHTC.Rpt_NhapXuatTonTrongKy_InvalidDateInput" });

            var bkFilter = (bankCode ?? "").Trim().ToUpperInvariant();

            var cvQ = db.CarVinMasters.Where(c => c.OrgId == t.OrgId
                && c.MortageBankCode != null && c.MortageBankCode != ""
                && c.DocumentsStatus == "A");
            if (bkFilter.Length > 0) cvQ = cvQ.Where(c => c.MortageBankCode == bkFilter);
            var cvs = await cvQ.AsNoTracking().ToListAsync();

            var banks = (await db.MstBanks.Where(b => b.OrgId == t.OrgId).Select(b => new { b.BankCode, b.BankName }).ToListAsync())
                .GroupBy(b => b.BankCode, StringComparer.OrdinalIgnoreCase).ToDictionary(grp => grp.Key, grp => grp.First().BankName ?? "", StringComparer.OrdinalIgnoreCase);
            var prices = await db.CarPrices
                .Where(p => p.OrgId == t.OrgId && p.SoType == "P" && p.EffectiveDate <= DateTime.Now)
                .OrderByDescending(p => p.EffectiveDate)
                .AsNoTracking().ToListAsync();
            var specs = (await db.CarSpecs.Where(s => s.OrgId == t.OrgId).Select(s => new { s.SpecCode, s.SpecDesc }).ToListAsync())
                .GroupBy(s => s.SpecCode, StringComparer.OrdinalIgnoreCase).ToDictionary(grp => grp.Key, grp => grp.First().SpecDesc ?? "", StringComparer.OrdinalIgnoreCase);

            var vins = cvs.Select(c => c.VIN).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            var htcInvs = await (from d in db.VatHtcInvoiceDetails
                                 join h in db.VatHtcInvoices on d.HTCInvoiceCode equals h.HTCInvoiceCode
                                 where d.OrgId == t.OrgId && h.OrgId == t.OrgId
                                    && vins.Contains(d.VIN) && h.VatHTCStatus != "R" && h.VatHTCStatus != "C"
                                 select new { d.VIN, h.HTCInvoiceNo }).ToListAsync();
            var tcgInvs = await (from d in db.VatTcgInvoiceDetails
                                 join h in db.VatTcgInvoices on d.TCGInvoiceCode equals h.TCGInvoiceCode
                                 where d.OrgId == t.OrgId && h.OrgId == t.OrgId
                                    && vins.Contains(d.VIN) && h.VatTCGStatus != "R" && h.VatTCGStatus != "C"
                                 select new { d.VIN, h.TCGInvoiceNo }).ToListAsync();
            var htcInvMap = htcInvs.GroupBy(x => x.VIN, StringComparer.OrdinalIgnoreCase).ToDictionary(grp => grp.Key, grp => grp.First().HTCInvoiceNo ?? "", StringComparer.OrdinalIgnoreCase);
            var tcgInvMap = tcgInvs.GroupBy(x => x.VIN, StringComparer.OrdinalIgnoreCase).ToDictionary(grp => grp.Key, grp => grp.First().TCGInvoiceNo ?? "", StringComparer.OrdinalIgnoreCase);
            var plLcMap = (await db.PackingLists.Where(p => p.OrgId == t.OrgId).Select(p => new { p.PLNo, p.LcNo }).ToListAsync())
                .GroupBy(p => p.PLNo, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(grp => grp.Key, grp => grp.First().LcNo ?? "", StringComparer.OrdinalIgnoreCase);

            // RptSQLQuery.cs:9934: IsNull(mcp.UnitPrice, 0) khớp (ModelCode, ActualSpec, ColorCode)
            decimal LookupUnitPrice(CarVinMaster cv)
            {
                var sc = cv.ActualSpec ?? cv.SpecCode ?? "";
                var p = prices.FirstOrDefault(x => string.Equals(x.ModelCode, cv.ModelCode, StringComparison.OrdinalIgnoreCase)
                    && string.Equals(x.SpecCode, sc, StringComparison.OrdinalIgnoreCase)
                    && string.Equals(x.ColorCode, cv.ColorCode, StringComparison.OrdinalIgnoreCase));
                return p?.Price ?? 0m;
            }

            var dtlList = new List<WhNhapXuatTonDetailRow>();
            foreach (var cv in cvs)
            {
                int dauKy = cv.MortageStartDate.HasValue && cv.MortageStartDate.Value < fromD
                    && (!cv.MortageEndDate.HasValue || cv.MortageEndDate.Value > fromD) ? 1 : 0;
                int tang = cv.MortageStartDate.HasValue && cv.MortageStartDate.Value >= fromD && cv.MortageStartDate.Value <= toD ? 1 : 0;
                int giam = cv.MortageStartDate.HasValue && cv.MortageEndDate.HasValue
                    && cv.MortageEndDate.Value >= fromD && cv.MortageEndDate.Value <= toD ? 1 : 0;
                int cuoiKy = cv.MortageStartDate.HasValue && !cv.MortageEndDate.HasValue ? 1 : 0;

                if (dauKy == 0 && tang == 0 && giam == 0 && cuoiKy == 0) continue;

                var unitPrice = LookupUnitPrice(cv);
                specs.TryGetValue(cv.ActualSpec ?? cv.SpecCode ?? "", out var acDesc);
                htcInvMap.TryGetValue(cv.VIN, out var htcNo);
                tcgInvMap.TryGetValue(cv.VIN, out var tcgNo);
                plLcMap.TryGetValue(cv.PackingListNo ?? "", out var lcNo);

                dtlList.Add(new WhNhapXuatTonDetailRow(
                    cv.VIN, cv.MortageBankCode ?? "", dauKy, tang, giam, cuoiKy,
                    unitPrice,
                    dauKy * unitPrice, tang * unitPrice, giam * unitPrice, cuoiKy * unitPrice,
                    cv.EngineNo ?? "", cv.CQNo ?? "", acDesc ?? "", cv.CONo ?? "", cv.DeclarationNo ?? "",
                    cv.DlrCtrNo ?? "", cv.DRFullDocDate, cv.DocumentsStatus ?? "",
                    cv.MortageStartDate, cv.MortageEndDate, cv.DealerCode ?? "",
                    cv.InvoiceNoFactory ?? "", tcgNo ?? "", htcNo ?? "", lcNo ?? ""));
            }

            var grouped = dtlList
                .GroupBy(x => x.MortageBankCode, StringComparer.OrdinalIgnoreCase)
                .OrderBy(grp => grp.Key)
                .Select(grp =>
                {
                    banks.TryGetValue(grp.Key, out var bName);
                    return new
                    {
                        mortageBankCode = grp.Key,
                        bankName = bName ?? grp.Key,
                        soLuongDauKy = grp.Sum(x => x.DauKy),
                        soLuongTang = grp.Sum(x => x.Tang),
                        soLuongGiam = grp.Sum(x => x.Giam),
                        soLuongCuoiKy = grp.Sum(x => x.CuoiKy),
                        giaTriDauKy = grp.Sum(x => x.GiaTriDauKy),
                        giaTriTang = grp.Sum(x => x.GiaTriTang),
                        giaTriGiam = grp.Sum(x => x.GiaTriGiam),
                        giaTriCuoiKy = grp.Sum(x => x.GiaTriCuoiKy)
                    };
                })
                .ToList();

            var total = grouped.Count;
            var pg = Math.Max(1, page ?? 1);
            var ps = Math.Clamp(pageSize ?? 50, 1, 500);
            var items = grouped.Skip((pg - 1) * ps).Take(ps).ToList();

            return Results.Ok(new
            {
                dateFrom = fromD.ToString("yyyy-MM-dd"),
                dateTo = toD.ToString("yyyy-MM-dd"),
                dataWH = dataWH ?? false,
                total,
                page = pg,
                pageSize = ps,
                count = items.Count,
                items,
                details = includeDetails == true ? dtlList : null
            });
        });

        // ===== 11. Báo cáo Xuất kho Pivot (port 1:1 FrmXuatKho.cs — RptStatistic_HTCStockOut01_New20230306) =====
        g.MapGet("/reports/xuat-kho", async (
            AppDbContext db, ITenantContext t, ClaimsPrincipal user,
            string? soCode, string? dealerCode, string? buPattern, string? modelCode,
            DateTime? apprDateFrom, DateTime? apprDateTo,
            DateTime? apprDate2From, DateTime? apprDate2To,
            DateTime? cdoCreatedDateFrom, DateTime? cdoCreatedDateTo,
            DateTime? dlvOutDateFrom, DateTime? dlvOutDateTo,
            DateTime? cdoApprDate2From, DateTime? cdoApprDate2To,
            DateTime? htcInvDateFrom, DateTime? htcInvDateTo,
            bool? dataWH, int? page, int? pageSize) =>
        {
            var dlRaw = string.Equals(dealerCode, "All", StringComparison.OrdinalIgnoreCase) ? null : dealerCode;
            var (scopedDealer, scopedBu, accessErr) = ResolveDealerScope(user, dlRaw, buPattern);
            if (accessErr is not null) return accessErr;

            var soFilter = (soCode ?? "").Trim().ToUpperInvariant();
            var mcFilter = string.Equals(modelCode, "All", StringComparison.OrdinalIgnoreCase) ? "" : (modelCode ?? "").Trim().ToUpperInvariant();

            var dlQ = db.Dealers.Where(d => d.OrgId == t.OrgId);
            if (scopedDealer.Length > 0) dlQ = dlQ.Where(d => d.DealerCode == scopedDealer);
            if (scopedBu.Length > 0) dlQ = dlQ.Where(d => d.BUCode != null && d.BUCode.StartsWith(scopedBu));
            var allowedDealers = await dlQ.ToDictionaryAsync(d => d.DealerCode, StringComparer.OrdinalIgnoreCase);

            var baseQ = from cdo in db.DeliveryOrders
                        join cdod in db.DeliveryOrderCars on cdo.Id equals cdod.DoId
                        where cdo.OrgId == t.OrgId && cdod.OrgId == t.OrgId
                           && (cdod.ConfirmStatus == "A" || cdod.ConfirmStatus == "F")
                        select new { cdo, cdod };

            if (scopedDealer.Length > 0)
                baseQ = baseQ.Where(x => x.cdo.DealerCode == scopedDealer);
            if (mcFilter.Length > 0)
                baseQ = baseQ.Where(x => x.cdod.ModelCode == mcFilter);
            if (cdoCreatedDateFrom.HasValue)
                baseQ = baseQ.Where(x => x.cdo.CreatedAt >= cdoCreatedDateFrom.Value.Date);
            if (cdoCreatedDateTo.HasValue)
                baseQ = baseQ.Where(x => x.cdo.CreatedAt <= cdoCreatedDateTo.Value.Date.AddDays(1).AddSeconds(-1));
            if (dlvOutDateFrom.HasValue)
                baseQ = baseQ.Where(x => x.cdod.DeliveryOutDate >= dlvOutDateFrom.Value.Date);
            if (dlvOutDateTo.HasValue)
                baseQ = baseQ.Where(x => x.cdod.DeliveryOutDate <= dlvOutDateTo.Value.Date.AddDays(1).AddSeconds(-1));
            if (cdoApprDate2From.HasValue)
                baseQ = baseQ.Where(x => x.cdo.Approved2At >= cdoApprDate2From.Value.Date);
            if (cdoApprDate2To.HasValue)
                baseQ = baseQ.Where(x => x.cdo.Approved2At <= cdoApprDate2To.Value.Date.AddDays(1).AddSeconds(-1));

            var doList = await baseQ.OrderByDescending(x => x.cdod.DeliveryOutDate ?? x.cdo.CreatedAt).AsNoTracking().ToListAsync();
            var vins = doList.Select(x => x.cdod.Vin).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

            var cvMap = (await db.CarVinMasters.Where(c => c.OrgId == t.OrgId && (c.FlagActive == null || c.FlagActive == "1") && vins.Contains(c.VIN)).AsNoTracking().ToListAsync())
                .GroupBy(c => c.VIN, StringComparer.OrdinalIgnoreCase).ToDictionary(grp => grp.Key, grp => grp.First(), StringComparer.OrdinalIgnoreCase);

            var sos = (await db.SalesOrders.Where(s => s.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(s => s.SoCode, StringComparer.OrdinalIgnoreCase).ToDictionary(grp => grp.Key, grp => grp.First(), StringComparer.OrdinalIgnoreCase);
            var soLineMap = (await (from sol in db.SalesOrderLines
                                    join so0 in db.SalesOrders on sol.SalesOrderId equals so0.Id
                                    where sol.OrgId == t.OrgId && so0.OrgId == t.OrgId
                                    select new { so0.SoCode, sol.SpecCode, sol.ModelCode, sol.ColorCode, sol.ApprovedDate }).ToListAsync())
                .GroupBy(x => $"{x.SoCode}|{x.SpecCode}|{x.ModelCode}|{x.ColorCode}", StringComparer.OrdinalIgnoreCase)
                .ToDictionary(grp => grp.Key, grp => grp.First().ApprovedDate, StringComparer.OrdinalIgnoreCase);
            var soRoots = (await db.Dms40SoRoots.Where(r => r.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(r => r.SORCode, StringComparer.OrdinalIgnoreCase).ToDictionary(grp => grp.Key, grp => grp.First(), StringComparer.OrdinalIgnoreCase);
            var models = (await db.CarModelStds.Where(m => m.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(m => m.ModelCode, StringComparer.OrdinalIgnoreCase).ToDictionary(grp => grp.Key, grp => grp.First().ModelName ?? "", StringComparer.OrdinalIgnoreCase);
            var specs = (await db.CarSpecs.Where(s => s.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(s => s.SpecCode, StringComparer.OrdinalIgnoreCase).ToDictionary(grp => grp.Key, grp => grp.First().SpecDesc ?? "", StringComparer.OrdinalIgnoreCase);
            var colors = (await db.MstCarColors.Where(c => c.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(c => $"{c.ModelCode}|{c.ColorCode}", StringComparer.OrdinalIgnoreCase).ToDictionary(grp => grp.Key, grp => grp.First(), StringComparer.OrdinalIgnoreCase);
            var provinces = (await db.MstProvinces.Where(p => p.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(p => p.ProvinceCode, StringComparer.OrdinalIgnoreCase).ToDictionary(grp => grp.Key, grp => grp.First().AreaCode ?? "", StringComparer.OrdinalIgnoreCase);
            var areas = (await db.Areas.Where(a => a.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(a => a.AreaCode, StringComparer.OrdinalIgnoreCase).ToDictionary(grp => grp.Key, grp => grp.First(), StringComparer.OrdinalIgnoreCase);

            var htcInvs = await (from d in db.VatHtcInvoiceDetails
                                 join h in db.VatHtcInvoices on d.HTCInvoiceCode equals h.HTCInvoiceCode
                                 where d.OrgId == t.OrgId && h.OrgId == t.OrgId
                                    && vins.Contains(d.VIN) && d.HTCStatusDetail == "F" && h.VatHTCStatus == "F"
                                 select new { d.VIN, h.HTCInvoiceCode, h.HTCInvoiceDate }).ToListAsync();
            var htcInvByVin = htcInvs
                .GroupBy(x => x.VIN, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(grp => grp.Key, grp => grp.OrderByDescending(z => z.HTCInvoiceCode).First(), StringComparer.OrdinalIgnoreCase);

            var rows = new List<WhXuatKhoRow>();
            foreach (var item in doList)
            {
                if (!allowedDealers.TryGetValue(item.cdo.DealerCode, out var dl)) continue;
                if (!cvMap.TryGetValue(item.cdod.Vin, out var cv)) continue;

                var so = !string.IsNullOrWhiteSpace(cv.SOCode) && sos.TryGetValue(cv.SOCode, out var sEnt) ? sEnt : null;
                if (soFilter.Length > 0 && !(cv.SOCode ?? "").Contains(soFilter, StringComparison.OrdinalIgnoreCase)) continue;
                if (apprDate2From.HasValue && (!so?.ApprovedDate2.HasValue ?? true || so!.ApprovedDate2!.Value < apprDate2From.Value.Date)) continue;
                if (apprDate2To.HasValue && (!so?.ApprovedDate2.HasValue ?? true || so!.ApprovedDate2!.Value > apprDate2To.Value.Date.AddDays(1).AddSeconds(-1))) continue;

                soLineMap.TryGetValue($"{cv.SOCode}|{cv.RootSpec ?? cv.SpecCode}|{cv.ModelCode}|{cv.ColorCode}", out var lineApprDate);
                var osodApprDate = lineApprDate ?? so?.ApprovedDate1 ?? so?.ApprovedDate;
                if (apprDateFrom.HasValue && (!osodApprDate.HasValue || osodApprDate.Value < apprDateFrom.Value.Date)) continue;
                if (apprDateTo.HasValue && (!osodApprDate.HasValue || osodApprDate.Value > apprDateTo.Value.Date.AddDays(1).AddSeconds(-1))) continue;

                htcInvByVin.TryGetValue(cv.VIN, out var htcInv);
                if (htcInvDateFrom.HasValue && (!htcInv?.HTCInvoiceDate.HasValue ?? true || htcInv!.HTCInvoiceDate!.Value < htcInvDateFrom.Value.Date)) continue;
                if (htcInvDateTo.HasValue && (!htcInv?.HTCInvoiceDate.HasValue ?? true || htcInv!.HTCInvoiceDate!.Value > htcInvDateTo.Value.Date.AddDays(1).AddSeconds(-1))) continue;

                var mc = cv.ModelCode ?? item.cdod.ModelCode ?? "";
                var asc = cv.ActualSpec ?? cv.SpecCode ?? "";
                var cc = cv.ColorCode ?? item.cdod.ColorCode ?? "";
                models.TryGetValue(mc, out var mName);
                specs.TryGetValue(asc, out var asDesc);
                colors.TryGetValue($"{mc}|{cc}", out var col);

                string area2Code = "";
                if (!string.IsNullOrWhiteSpace(dl.ProvinceCode) && provinces.TryGetValue(dl.ProvinceCode, out var a1Code)
                    && areas.TryGetValue(a1Code, out var a1) && !string.IsNullOrWhiteSpace(a1.AreaRootCode))
                {
                    area2Code = a1.AreaRootCode!;
                }

                string monthOrder = "";
                if (!string.IsNullOrWhiteSpace(so?.SORCode) && soRoots.TryGetValue(so.SORCode, out var sor) && sor.OrderMonth.HasValue)
                    monthOrder = sor.OrderMonth.Value.ToString("yyyy-MM");

                rows.Add(new WhXuatKhoRow(
                    dl.DealerCode, dl.DealerName, cv.SOCode ?? "",
                    so?.ApprovedDate2, so?.ApprovedDate2?.ToString("yyyy-MM") ?? "",
                    cv.VINYear ?? "", item.cdo.Approved2At, item.cdo.Approved2At?.ToString("yyyy-MM") ?? "",
                    item.cdod.DeliveryOutDate, item.cdod.DeliveryOutDate?.ToString("yyyy-MM") ?? "",
                    item.cdod.DeliveryEndDate, item.cdod.StorageCode ?? "",
                    cv.UnitPriceActual ?? item.cdod.UnitPriceActual ?? 0m,
                    cv.VIN, cv.StoreDate, col?.ColorExtNameVN ?? "",
                    osodApprDate, mc, mName ?? "", asDesc ?? "",
                    area2Code, dl.HTCStaffInCharge ?? "",
                    cv.CODate?.Year.ToString() ?? "", monthOrder,
                    htcInv?.HTCInvoiceDate, htcInv?.HTCInvoiceDate?.ToString("yyyy-MM") ?? "",
                    cv.ProductionYearActual ?? "", 1));
            }

            var total = rows.Count;
            var totalRevenue = rows.Sum(r => r.UnitPriceActual);
            var pg = Math.Max(1, page ?? 1);
            var ps = Math.Clamp(pageSize ?? 50, 1, 500);
            var items = rows.Skip((pg - 1) * ps).Take(ps).ToList();

            return Results.Ok(new
            {
                dataWH = dataWH ?? false,
                total,
                totalRevenue,
                page = pg,
                pageSize = ps,
                count = items.Count,
                items
            });
        });
    }

    private static async Task<IResult> BuildTranspPlanPivotResultAsync(
        AppDbContext db, Guid orgId, DateTime? dateFrom, DateTime? dateTo,
        string? dealerCode, string? transporterCode, string? fixedTransporterStatus,
        string? mode, bool? dataWH, int? page, int? pageSize)
    {
        var dlFilter = (dealerCode ?? "").Trim().ToUpperInvariant();
        var trFilter = (transporterCode ?? "").Trim().ToUpperInvariant();
        var m = (mode ?? "ALL").Trim().ToUpperInvariant();

        var models = (await db.CarModelStds.Where(x => x.OrgId == orgId).Select(x => new { x.ModelCode, x.ModelName }).ToListAsync())
            .GroupBy(x => x.ModelCode, StringComparer.OrdinalIgnoreCase).ToDictionary(grp => grp.Key, grp => grp.First().ModelName ?? "", StringComparer.OrdinalIgnoreCase);
        var dealers = (await db.Dealers.Where(x => x.OrgId == orgId).Select(x => new { x.DealerCode, x.DealerName }).ToListAsync())
            .GroupBy(x => x.DealerCode, StringComparer.OrdinalIgnoreCase).ToDictionary(grp => grp.Key, grp => grp.First().DealerName, StringComparer.OrdinalIgnoreCase);
        var transporters = (await db.Transporters.Where(x => x.OrgId == orgId).Select(x => new { x.TransporterCode, x.TransporterName }).ToListAsync())
            .GroupBy(x => x.TransporterCode, StringComparer.OrdinalIgnoreCase).ToDictionary(grp => grp.Key, grp => grp.First().TransporterName ?? "", StringComparer.OrdinalIgnoreCase);
        var provinces = (await db.MstProvinces.Where(x => x.OrgId == orgId).Select(x => new { x.ProvinceCode, x.ProvinceName }).ToListAsync())
            .GroupBy(x => x.ProvinceCode, StringComparer.OrdinalIgnoreCase).ToDictionary(grp => grp.Key, grp => grp.First().ProvinceName ?? "", StringComparer.OrdinalIgnoreCase);
        var districts = (await db.MstDistricts.Where(x => x.OrgId == orgId).Select(x => new { x.ProvinceCode, x.DistrictCode, x.DistrictName }).ToListAsync())
            .GroupBy(x => $"{x.ProvinceCode}|{x.DistrictCode}", StringComparer.OrdinalIgnoreCase)
            .ToDictionary(grp => grp.Key, grp => grp.First().DistrictName ?? "", StringComparer.OrdinalIgnoreCase);

        string JoinLoc(string? pCode, string? dCode, out string pNameOut, out string dNameOut)
        {
            pNameOut = !string.IsNullOrWhiteSpace(pCode) && provinces.TryGetValue(pCode, out var pn) ? pn : (pCode ?? "");
            dNameOut = !string.IsNullOrWhiteSpace(pCode) && !string.IsNullOrWhiteSpace(dCode) && districts.TryGetValue($"{pCode}|{dCode}", out var dn) ? dn : (dCode ?? "");
            return string.IsNullOrEmpty(dNameOut) ? pNameOut : $"{pNameOut} - {dNameOut}";
        }

        var allRows = new List<WhTranspPivotRowW5>();

        if (m is "ALL" or "KH")
        {
            var tpQ = db.TransportPlans.Where(tp => tp.OrgId == orgId);
            if (!string.IsNullOrWhiteSpace(fixedTransporterStatus))
                tpQ = tpQ.Where(tp => tp.TransporterStatus == fixedTransporterStatus);
            if (dlFilter.Length > 0) tpQ = tpQ.Where(tp => tp.DealerCode == dlFilter);
            if (trFilter.Length > 0) tpQ = tpQ.Where(tp => tp.TransporterCode == trFilter);
            if (dateFrom.HasValue) tpQ = tpQ.Where(tp => tp.ExpectedDate >= dateFrom.Value.Date);
            if (dateTo.HasValue) tpQ = tpQ.Where(tp => tp.ExpectedDate <= dateTo.Value.Date.AddDays(1).AddSeconds(-1));

            var plans = await tpQ.OrderByDescending(tp => tp.ExpectedDate).AsNoTracking().ToListAsync();
            foreach (var tp in plans)
            {
                models.TryGetValue(tp.ModelCode ?? "", out var mName);
                dealers.TryGetValue(tp.DealerCode ?? "", out var dName);
                transporters.TryGetValue(tp.TransporterCode ?? "", out var tName);
                var fromJoin = JoinLoc(tp.FProvinceCode, tp.FDistrictCode, out var fProv, out var fDist);
                var toJoin = JoinLoc(tp.TProvinceCode, tp.TDistrictCode, out var tProv, out var tDist);

                allRows.Add(new WhTranspPivotRowW5(
                    !string.IsNullOrWhiteSpace(tp.Vin) ? tp.Vin : tp.VINPlan,
                    tp.ModelCode ?? "", mName ?? "",
                    tp.DealerCode ?? "", dName ?? "",
                    tp.StorageCode ?? "",
                    tp.TransporterCode ?? "", tName ?? "",
                    tp.TransporterStatus,
                    fProv, tProv, fDist, tDist, fromJoin, toJoin,
                    tp.ExpectedDate, "KH", 1));
            }
        }

        if (m is "ALL" or "TT")
        {
            var dlvQ = db.TranspDlvConfirms.Where(s => s.OrgId == orgId
                && s.FDlvMnStatus != "R" && s.FDlvMnStatus != "C"
                && s.TDlvMnStatus != "R" && s.TDlvMnStatus != "C");
            if (dlFilter.Length > 0) dlvQ = dlvQ.Where(s => s.DealerCode == dlFilter);
            if (trFilter.Length > 0) dlvQ = dlvQ.Where(s => s.TransporterCode == trFilter);
            if (dateFrom.HasValue) dlvQ = dlvQ.Where(s => s.DlvStartDate >= dateFrom.Value.Date);
            if (dateTo.HasValue) dlvQ = dlvQ.Where(s => s.DlvStartDate <= dateTo.Value.Date.AddDays(1).AddSeconds(-1));

            var dlvHeads = await dlvQ.OrderByDescending(s => s.DlvStartDate).AsNoTracking().ToListAsync();
            var dlvIds = dlvHeads.Select(s => s.Id).ToList();
            var dlvCars = await db.TranspDlvConfirmCars.Where(c => c.OrgId == orgId && dlvIds.Contains(c.TranspDlvConfirmId)).ToListAsync();
            var dlvVins = dlvCars.Select(c => c.VIN).Distinct().ToList();
            var cvs = (await db.CarVinMasters.Where(v => v.OrgId == orgId && dlvVins.Contains(v.VIN)).ToListAsync())
                .GroupBy(v => v.VIN, StringComparer.OrdinalIgnoreCase).ToDictionary(grp => grp.Key, grp => grp.First(), StringComparer.OrdinalIgnoreCase);

            var hMap = dlvHeads.ToDictionary(h => h.Id);
            foreach (var dc in dlvCars)
            {
                if (!hMap.TryGetValue(dc.TranspDlvConfirmId, out var h)) continue;
                cvs.TryGetValue(dc.VIN, out var cv);
                var mc = cv?.ModelCode ?? dc.ModelCode ?? "";
                models.TryGetValue(mc, out var mName);
                dealers.TryGetValue(h.DealerCode ?? "", out var dName);
                transporters.TryGetValue(h.TransporterCode ?? "", out var tName);
                var fromJoin = JoinLoc(h.FProvinceCode, h.FDistrictCode, out var fProv, out var fDist);
                var toJoin = JoinLoc(h.TProvinceCode, h.TDistrictCode, out var tProv, out var tDist);

                allRows.Add(new WhTranspPivotRowW5(
                    dc.VIN, mc, mName ?? "",
                    h.DealerCode ?? "", dName ?? "",
                    h.FStorageCode ?? "",
                    h.TransporterCode ?? "", tName ?? "",
                    h.FDlvMnStatus,
                    fProv, tProv, fDist, tDist, fromJoin, toJoin,
                    h.DlvStartDate, "TT", 1));
            }
        }

        var total = allRows.Count;
        var pg = Math.Max(1, page ?? 1);
        var ps = Math.Clamp(pageSize ?? 50, 1, 500);
        var items = allRows.Skip((pg - 1) * ps).Take(ps).ToList();

        var pivotSummary = allRows
            .GroupBy(x => new { x.ModelCode, x.ModelName, x.FlagChungChung })
            .OrderBy(grp => grp.Key.ModelCode).ThenBy(grp => grp.Key.FlagChungChung)
            .Select(grp => new { grp.Key.ModelCode, grp.Key.ModelName, grp.Key.FlagChungChung, total = grp.Count() })
            .ToList();

        return Results.Ok(new
        {
            total,
            page = pg,
            pageSize = ps,
            count = items.Count,
            fixedTransporterStatus = fixedTransporterStatus ?? "",
            dataWH = dataWH ?? false,
            pivotSummary,
            items
        });
    }

    private static IResult? CheckHTCDirect(ClaimsPrincipal user, string? flagDirectQuery)
    {
        var claimFlag = user.FindFirst("flag_direct")?.Value;
        var effective = !string.IsNullOrWhiteSpace(flagDirectQuery) ? flagDirectQuery.Trim() : claimFlag;
        if (effective == "0")
            return Results.BadRequest(new { error = "Chỉ người dùng HTC trực tiếp (FlagDirect='1') được phép truy cập.", code = "ErrHTC.CommonAppData_MstDealerInvalidFlagDirect" });
        return null;
    }

    private static (string ScopedDealer, string ScopedBu, IResult? Error) ResolveDealerScope(
        ClaimsPrincipal user, string? dealerCodeQuery, string? buPatternQuery)
    {
        var claimDealer = (user.FindFirst("dealer_code")?.Value ?? "").Trim().ToUpperInvariant();
        var claimBu = (user.FindFirst("bu_pattern")?.Value ?? "").Trim().TrimEnd('%').ToUpperInvariant();
        var reqDealer = (dealerCodeQuery ?? "").Trim().ToUpperInvariant();
        var reqBu = (buPatternQuery ?? "").Trim().TrimEnd('%').ToUpperInvariant();

        if (claimDealer.Length > 0 && claimDealer != "HTC")
        {
            if (reqDealer.Length > 0 && !string.Equals(reqDealer, claimDealer, StringComparison.OrdinalIgnoreCase))
            {
                return ("", "", Results.BadRequest(new
                {
                    error = $"Không có quyền truy cập dữ liệu đại lý '{reqDealer}'.",
                    code = "ErrHTC.CommonAppData_MstDealerCannotAccess",
                    dealerCode = reqDealer
                }));
            }
            return (claimDealer, reqBu.Length > 0 ? reqBu : claimBu, null);
        }

        return (reqDealer, reqBu.Length > 0 ? reqBu : claimBu, null);
    }

    private static string LikePattern(string raw)
    {
        var escaped = raw.Trim()
            .Replace("\\", "\\\\")
            .Replace("%", "\\%")
            .Replace("_", "\\_");
        return $"%{escaped}%";
    }
}

public record WhTranspPivotRowW5(
    string VIN, string ModelCode, string ModelName, string DealerCode, string DealerName,
    string StorageCode, string TransporterCode, string TransporterName, string TransporterStatus,
    string TenTinhGiao, string TenTinhNhan, string TenHuyenGiao, string TenHuyenNhan,
    string TinhGiaoHuyenGiao, string TinhNhanHuyenNhan,
    DateTime? NgayChungChung, string FlagChungChung, int Total);

public record WhTonKhoDetailRow(
    string VIN, string CarId, string CVModelCode, string CVModelName,
    string CVSpecCode, string CVSpecDescription, string ActualSpec, string AC_SpecDescription,
    DateTime? StoreDate, int? MyDays, int Bucket,
    int MapVinNotLXX, int LXXNotXKho, int NotMapVin);

public record WhPivotTonkhoRow(
    string VIN, string ModelCode, string ModelName, string SpecCode, string SpecDescription,
    string ActualSpec, string ActualSpecDesc, string ColorCode, string ColorExtNameVN,
    string StorageCodeCurrent, string ProductionYear, string ProductionYearActual,
    string COYear, string LoaiThung, string RangeDate, string FlagRepair, string RepairRemark,
    decimal UnitPrice, decimal TotalPrice,
    DateTime? ShippingDateStart, DateTime? ShippingDateEnd, DateTime? StoreDate,
    DateTime? CQStartDate, DateTime? CQEndDate, DateTime? TaxPaymentDate,
    DateTime? CustomsClearanceDate, DateTime? CODate, DateTime? DRFullDocDate, int Total);

public record WhTonKhoDlRow(
    string DealerCode, string DealerName, string CarId, string VIN,
    string ModelCode, string ModelName, string SpecCode, string SpecDescription,
    string ColorCode, string ColorExtNameVN, string SOCode,
    DateTime? OSODApprovedDate, DateTime? DepositDutyEndDate,
    int DutyDays, string DutyDaysRange, decimal DutyCompletedPercent, string DutyCompletedPercentRange,
    decimal UnitPriceActual, decimal PaidAmount, decimal GuaranteeValue, int Total);

public sealed class WhStatusStockRow
{
    public string Model { get; set; } = "";
    public string SpecCode { get; set; } = "";
    public string DealerCode { get; set; } = "";
    public int SLTKTT1 { get; set; }
    public int SLTKTT2 { get; set; }
    public int SLTKTT3 { get; set; }
    public int AmountRealityTotal => SLTKTT1 + SLTKTT2 + SLTKTT3;
    public int SLTKDK1 { get; set; }
    public int SLTKDK2 { get; set; }
    public int SLTKDK3 { get; set; }
    public int AmountExpecTotal => SLTKDK1 + SLTKDK2 + SLTKDK3;
}

public record WhNhapXuatTonDetailRow(
    string VIN, string MortageBankCode, int DauKy, int Tang, int Giam, int CuoiKy,
    decimal UnitPrice, decimal GiaTriDauKy, decimal GiaTriTang, decimal GiaTriGiam, decimal GiaTriCuoiKy,
    string EngineNo, string CQNo, string AC_SpecDescription, string CONo, string DeclarationNo,
    string DealerContractNo, DateTime? DRFullDocDate, string DocumentsStatus,
    DateTime? MortageStartDate, DateTime? MortageEndDate, string DealerCode,
    string InvoiceNoFactory, string TCGInvoiceNo, string HTCInvoiceNo, string LcNo);

public record WhXuatKhoRow(
    string DealerCodeDefault, string DealerNameDefault, string SOCode,
    DateTime? OSO_ApprovedDate2, string OSO_ApprovedMonth2, string ProductionYear,
    DateTime? CDO_ApprovedDate2, string CDO_ApprovedDate2Month,
    DateTime? DeliveryOutDate, string CDOD_DeliveryOutMonth, DateTime? DeliveryEndDate,
    string StorageCodeDelivery, decimal UnitPriceActual, string VIN,
    DateTime? StoreDate, string CVColorExtNameVN, DateTime? OSOD_ApprovedDate,
    string CCModelCode, string CVModelName, string CVSpecDescription,
    string MA2_AreaCode, string MD_HTCStaffInCharge, string COYear, string MonthOrder,
    DateTime? HTCInvoiceDate, string HTCInvoiceDateMonth, string ProductionYearActual, int Total);

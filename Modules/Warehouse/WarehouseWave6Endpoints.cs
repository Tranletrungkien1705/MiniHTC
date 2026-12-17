using System.Data;
using System.Data.Common;
using System.Globalization;
using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using MiniHTC.Data;
using MiniHTC.Models;

namespace MiniHTC.Services;

/// <summary>
/// Endpoints Wave 6 FINAL cho Module Warehouse — hoàn tất 9/9 màn hình báo cáo còn lại (chốt 64/64 = 100%):
/// 1. FrmTonPI (GET /api/wh/reports/ton-pi)
/// 2. FrmTon_HoSoNganHang (GET /api/wh/reports/ton-hoso-nganhang)
/// 3. FrmPivotShippingRpt (GET /api/wh/reports/pivot-shipping)
/// 4. FrmBCTongHopXeDaiLy (GET /api/wh/reports/bc-tonghop-xe-daily)
/// 5. FrmRptStockAndSalesDealer (GET /api/wh/reports/stock-and-sales-dealer)
/// 6. FrmBCTongHopKHKinhDoanhDL (GET /api/wh/reports/bc-tonghop-kh-kinhdoanh-dl)
/// 7. FrmBCTongHopSoLieuBH_DH_SX_TK (GET /api/wh/reports/sales-balance-order)
/// 8. FrmBCTongHopSoLieuBH_DH_SX_TK_Detail (GET/POST /api/wh/reports/sales-balance-order/{sboNo} + /update-multi)
/// 9. FrmKHSXTongHopTTHangHoa (GET /api/wh/reports/khsx-tonghop-tt-hanghoa)
/// Cô lập tuyệt đối khỏi Program.cs (0 dòng sửa Program.cs).
/// </summary>
public static class WarehouseWave6Endpoints
{
    public static void MapWarehouseWave6Endpoints(this WebApplication app)
    {
        var g = app.MapGroup("/api/wh").RequireAuthorization();

        // ===== 1. Báo cáo Tồn PI (port 1:1 FrmTonPI.cs — RptStatistic_PIInStock_WH_New20181119) =====
        g.MapGet("/reports/ton-pi", async (
            AppDbContext db, ITenantContext t,
            string? productMonthFrom, string? productMonthTo, DateTime? dateTo,
            string? modelCode, string? contractNo, bool? includeDetails, bool? dataWH,
            int? page, int? pageSize) =>
        {
            var asOf = (dateTo ?? DateTime.Today).Date;
            var pmFrom = NormalizeMonth(productMonthFrom);
            var pmTo = NormalizeMonth(productMonthTo);
            if (!string.IsNullOrEmpty(productMonthFrom) && pmFrom is null)
                return Results.BadRequest(new { error = "Tháng sản xuất từ không hợp lệ (định dạng yyyy-MM).", code = "ErrHTC.RptStatistic_PIInStock_WH" });
            if (!string.IsNullOrEmpty(productMonthTo) && pmTo is null)
                return Results.BadRequest(new { error = "Tháng sản xuất đến không hợp lệ (định dạng yyyy-MM).", code = "ErrHTC.RptStatistic_PIInStock_WH" });
            if (pmFrom is not null && pmTo is not null && string.CompareOrdinal(pmFrom, pmTo) > 0)
                return Results.BadRequest(new { error = "Tháng sản xuất từ phải nhỏ hơn hoặc bằng tháng đến.", code = "ErrHTC.RptStatistic_PIInStock_WH" });

            var mcFilter = (modelCode ?? "").Trim().ToUpperInvariant();
            var coFilter = (contractNo ?? "").Trim().ToUpperInvariant();
            var minCreated = new DateTime(2014, 1, 1);

            var pis = await db.OrdPerformanceInvoices
                .Where(p => p.OrgId == t.OrgId && p.CreatedDate >= minCreated)
                .AsNoTracking().ToListAsync();
            if (pmFrom is not null)
                pis = pis.Where(p => string.CompareOrdinal(NormalizeMonth(p.ProductionMonth) ?? "", pmFrom) >= 0).ToList();
            if (pmTo is not null)
                pis = pis.Where(p => string.CompareOrdinal(NormalizeMonth(p.ProductionMonth) ?? "9999-12", pmTo) <= 0).ToList();

            var refNos = pis.Select(p => p.RefNo).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            var piDtls = await db.OrdPerformanceInvoiceDetails
                .Where(d => d.OrgId == t.OrgId && refNos.Contains(d.RefNo) && (d.Quantity ?? 0m) > 0m)
                .AsNoTracking().ToListAsync();

            if (mcFilter.Length > 0)
                piDtls = piDtls.Where(d => string.Equals(d.ModelCode, mcFilter, StringComparison.OrdinalIgnoreCase)).ToList();
            if (coFilter.Length > 0)
                piDtls = piDtls.Where(d => string.Equals(d.ContractNo, coFilter, StringComparison.OrdinalIgnoreCase)).ToList();

            var woNos = piDtls.Where(d => !string.IsNullOrWhiteSpace(d.WorkOrderNo))
                .Select(d => d.WorkOrderNo!).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

            var cars = await db.CarVinMasters
                .Where(c => c.OrgId == t.OrgId && c.WorkOrderNo != null && woNos.Contains(c.WorkOrderNo)
                    && c.PackingListNo != null && c.PackingListNo != "")
                .AsNoTracking().ToListAsync();
            var plNos = cars.Select(c => c.PackingListNo!).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            var pls = (await db.PackingLists.Where(p => p.OrgId == t.OrgId && plNos.Contains(p.PLNo)).AsNoTracking().ToListAsync())
                .GroupBy(p => p.PLNo, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(grp => grp.Key, grp => grp.First(), StringComparer.OrdinalIgnoreCase);
            var lcNos = pls.Values.Where(p => !string.IsNullOrWhiteSpace(p.LcNo)).Select(p => p.LcNo).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            var lcs = (await db.CtLcs.Where(l => l.OrgId == t.OrgId && lcNos.Contains(l.LCNo)).AsNoTracking().ToListAsync())
                .GroupBy(l => l.LCNo, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(grp => grp.Key, grp => grp.First(), StringComparer.OrdinalIgnoreCase);

            var piLineMatch = piDtls
                .Select(d => $"{(d.ContractNo ?? "").ToUpperInvariant()}|{(d.WorkOrderNo ?? "").ToUpperInvariant()}|{(d.ModelCode ?? "").ToUpperInvariant()}|{(d.SpecCode ?? "").ToUpperInvariant()}|{(d.ColorCode ?? "").ToUpperInvariant()}")
                .ToHashSet(StringComparer.OrdinalIgnoreCase);

            var onShipList = new List<object>();
            var atPortList = new List<object>();
            var onShipCount = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            var atPortCount = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

            foreach (var cv in cars)
            {
                if (!pls.TryGetValue(cv.PackingListNo ?? "", out var pl)) continue;
                if (!lcs.TryGetValue(pl.LcNo, out var lc)) continue;
                var key = $"{lc.ContractNo.ToUpperInvariant()}|{(cv.WorkOrderNo ?? "").ToUpperInvariant()}|{(cv.ModelCode ?? "").ToUpperInvariant()}|{(cv.SpecCode ?? "").ToUpperInvariant()}|{(cv.ColorCode ?? "").ToUpperInvariant()}";
                if (!piLineMatch.Contains(key)) continue;

                if (pl.ShippingDateStart <= asOf && (pl.ShippingDateEnd is null || pl.ShippingDateEnd.Value.Date > asOf))
                {
                    onShipCount[key] = onShipCount.GetValueOrDefault(key) + 1;
                    if (includeDetails == true)
                        onShipList.Add(new { contractNo = lc.ContractNo, cv.WorkOrderNo, cv.VIN, cv.ModelCode, cv.SpecCode, cv.ColorCode, pl.ShippingDateStart, pl.ShippingDateEnd });
                }
                else if (pl.ShippingDateEnd is not null && pl.ShippingDateEnd.Value.Date <= asOf)
                {
                    atPortCount[key] = atPortCount.GetValueOrDefault(key) + 1;
                    if (includeDetails == true)
                        atPortList.Add(new { contractNo = lc.ContractNo, cv.WorkOrderNo, cv.VIN, cv.ModelCode, cv.SpecCode, cv.ColorCode, pl.ShippingDateStart, pl.ShippingDateEnd });
                }
            }

            var colors = (await db.MstCarColors.Where(c => c.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(c => $"{c.ModelCode}|{c.ColorCode}", StringComparer.OrdinalIgnoreCase)
                .ToDictionary(grp => grp.Key, grp => grp.First(), StringComparer.OrdinalIgnoreCase);
            var specs = (await db.CarSpecs.Where(s => s.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(s => s.SpecCode, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(grp => grp.Key, grp => grp.First().SpecDesc ?? "", StringComparer.OrdinalIgnoreCase);

            var grouped = piDtls
                .GroupBy(d => new
                {
                    ContractNo = d.ContractNo ?? "",
                    WorkOrderNo = d.WorkOrderNo ?? "",
                    ModelCode = d.ModelCode ?? "",
                    SpecCode = d.SpecCode ?? "",
                    ColorCode = d.ColorCode ?? ""
                })
                .Select(grp =>
                {
                    var k = $"{grp.Key.ContractNo.ToUpperInvariant()}|{grp.Key.WorkOrderNo.ToUpperInvariant()}|{grp.Key.ModelCode.ToUpperInvariant()}|{grp.Key.SpecCode.ToUpperInvariant()}|{grp.Key.ColorCode.ToUpperInvariant()}";
                    var slPi = grp.Sum(x => x.Quantity ?? 0m);
                    var slTau = (decimal)onShipCount.GetValueOrDefault(k);
                    var slCang = (decimal)atPortCount.GetValueOrDefault(k);
                    var slTon = slPi - slTau - slCang;
                    colors.TryGetValue($"{grp.Key.ModelCode}|{grp.Key.ColorCode}", out var col);
                    specs.TryGetValue(grp.Key.SpecCode, out var specDesc);
                    var extName = col?.ColorExtNameVN ?? col?.ColorExtName ?? "";
                    var intName = col?.ColorIntNameVN ?? col?.ColorIntName ?? "";
                    var colorName = string.IsNullOrEmpty(intName) ? extName : $"{extName}/{intName}";
                    return new
                    {
                        ccoContractNo = grp.Key.ContractNo,
                        wwoWorkOrderNo = grp.Key.WorkOrderNo,
                        modelCode = grp.Key.ModelCode,
                        specCode = grp.Key.SpecCode,
                        specDescription = specDesc ?? "",
                        colorCode = grp.Key.ColorCode,
                        colorName,
                        soLuongPI = slPi,
                        soLuongDaLenTau = slTau,
                        soLuongDaToiCang = slCang,
                        soLuongTonPI = slTon
                    };
                })
                .OrderBy(x => x.ccoContractNo).ThenBy(x => x.wwoWorkOrderNo).ThenBy(x => x.modelCode).ThenBy(x => x.specCode)
                .ToList();

            var totals = new
            {
                soLuongPI = grouped.Sum(x => x.soLuongPI),
                soLuongDaLenTau = grouped.Sum(x => x.soLuongDaLenTau),
                soLuongDaToiCang = grouped.Sum(x => x.soLuongDaToiCang),
                soLuongTonPI = grouped.Sum(x => x.soLuongTonPI)
            };

            var total = grouped.Count;
            var pg = Math.Max(1, page ?? 1);
            var ps = Math.Clamp(pageSize ?? 50, 1, 500);
            var items = grouped.Skip((pg - 1) * ps).Take(ps).ToList();

            return Results.Ok(new
            {
                dateTo = asOf.ToString("yyyy-MM-dd"),
                productMonthFrom = pmFrom ?? "",
                productMonthTo = pmTo ?? "",
                dataWH = dataWH ?? false,
                total,
                page = pg,
                pageSize = ps,
                count = items.Count,
                totals,
                items,
                soLuongPIDtl = includeDetails == true ? piDtls.Select(d => new { d.RefNo, d.ContractNo, d.WorkOrderNo, d.ModelCode, d.SpecCode, d.ColorCode, d.Quantity }).ToList() : null,
                daLenTauDtl = includeDetails == true ? onShipList : null,
                daToiCangDtl = includeDetails == true ? atPortList : null
            });
        });

        // ===== 2. Báo cáo Tồn hồ sơ ngân hàng (port 1:1 FrmTon_HoSoNganHang.cs — Rpt_TonHoSoNganHang_WH_New20181119) =====
        g.MapGet("/reports/ton-hoso-nganhang", async (
            AppDbContext db, ITenantContext t, ClaimsPrincipal user,
            string? mortageBankCode, string? flagDirect, bool? dataWH, int? page, int? pageSize) =>
        {
            var directErr = CheckHTCDirect(user, flagDirect);
            if (directErr is not null) return directErr;

            // Nguồn ép hôm nay (DateTime.Now) thay vì tham số ngày
            var today = DateTime.Today;
            var bankFilter = (mortageBankCode ?? "").Trim().ToUpperInvariant();

            var q = db.CarVinMasters.Where(v => v.OrgId == t.OrgId
                && v.MortageEndDate == null
                && v.DocumentsStatus == "A");
            if (bankFilter.Length > 0)
                q = q.Where(v => v.MortageBankCode == bankFilter);

            var cars = await q.OrderBy(v => v.VIN).AsNoTracking().ToListAsync();
            var vins = cars.Select(c => c.VIN).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

            var invInfo = (await db.CarVinInvoiceInfos.Where(x => x.OrgId == t.OrgId && vins.Contains(x.VIN)).AsNoTracking().ToListAsync())
                .GroupBy(x => x.VIN, StringComparer.OrdinalIgnoreCase).ToDictionary(grp => grp.Key, grp => grp.First(), StringComparer.OrdinalIgnoreCase);
            var banksAll = await db.MstBanks.Where(b => b.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var banks = banksAll.GroupBy(b => b.BankCode, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(grp => grp.Key, grp => grp.First(), StringComparer.OrdinalIgnoreCase);
            var specs = (await db.CarSpecs.Where(s => s.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(s => s.SpecCode, StringComparer.OrdinalIgnoreCase).ToDictionary(grp => grp.Key, grp => grp.First(), StringComparer.OrdinalIgnoreCase);

            var carIds = cars.Where(c => c.CarId != null).Select(c => c.CarId!).Concat(vins).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            var ctrByCarId = (await db.DealerContractDetails
                    .Where(x => x.OrgId == t.OrgId && carIds.Contains(x.CarId) && x.DealerContractNo != null
                        && x.ContractDetailStatus != "R" && x.ContractDetailStatus != "C")
                    .Select(x => new { x.CarId, x.DealerContractNo }).ToListAsync())
                .GroupBy(x => x.CarId, StringComparer.OrdinalIgnoreCase).ToDictionary(grp => grp.Key, grp => grp.First().DealerContractNo, StringComparer.OrdinalIgnoreCase);

            var plNos = cars.Where(c => !string.IsNullOrWhiteSpace(c.PackingListNo)).Select(c => c.PackingListNo!).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            var plByNo = (await db.PackingLists.Where(p => p.OrgId == t.OrgId && plNos.Contains(p.PLNo)).Select(p => new { p.PLNo, p.LcNo }).ToListAsync())
                .GroupBy(p => p.PLNo, StringComparer.OrdinalIgnoreCase).ToDictionary(grp => grp.Key, grp => grp.First(), StringComparer.OrdinalIgnoreCase);

            var htcByVin = (await (from d in db.VatHtcInvoiceDetails
                                   join h in db.VatHtcInvoices on d.HTCInvoiceCode equals h.HTCInvoiceCode
                                   where d.OrgId == t.OrgId && h.OrgId == t.OrgId
                                      && d.HTCStatusDetail != "R" && d.HTCStatusDetail != "C"
                                      && h.VatHTCStatus != "R" && h.VatHTCStatus != "C"
                                      && vins.Contains(d.VIN)
                                   select new { d.VIN, InvoiceNo = string.IsNullOrEmpty(h.HTCInvoiceNo) ? d.HTCInvoiceCode : h.HTCInvoiceNo }).ToListAsync())
                .GroupBy(x => x.VIN, StringComparer.OrdinalIgnoreCase).ToDictionary(grp => grp.Key, grp => grp.First().InvoiceNo, StringComparer.OrdinalIgnoreCase);
            var tcgByVin = (await (from d in db.VatTcgInvoiceDetails
                                   join h in db.VatTcgInvoices on d.TCGInvoiceCode equals h.TCGInvoiceCode
                                   where d.OrgId == t.OrgId && h.OrgId == t.OrgId
                                      && d.TCGStatusDetail != "R" && d.TCGStatusDetail != "C"
                                      && h.VatTCGStatus != "R" && h.VatTCGStatus != "C"
                                      && vins.Contains(d.VIN)
                                   select new { d.VIN, InvoiceNo = string.IsNullOrEmpty(h.TCGInvoiceNo) ? d.TCGInvoiceCode : h.TCGInvoiceNo }).ToListAsync())
                .GroupBy(x => x.VIN, StringComparer.OrdinalIgnoreCase).ToDictionary(grp => grp.Key, grp => grp.First().InvoiceNo, StringComparer.OrdinalIgnoreCase);

            // Giá: SOType='P', EffectiveDate <= today, join theo cv.ActualSpec
            var priceByKey = (await db.CarPrices.Where(p => p.OrgId == t.OrgId && p.SoType == "P" && p.EffectiveDate <= today).AsNoTracking().ToListAsync())
                .GroupBy(p => $"{(p.ModelCode ?? "").ToUpperInvariant()}|{(p.SpecCode ?? "").ToUpperInvariant()}|{(p.ColorCode ?? "").ToUpperInvariant()}")
                .ToDictionary(grp => grp.Key, grp => grp.OrderByDescending(p => p.EffectiveDate).First().Price);

            var detailAll = new List<WhTonHoSoNganHangDetailRow>();
            foreach (var c in cars)
            {
                invInfo.TryGetValue(c.VIN, out var inv);
                var pkey = $"{(c.ModelCode ?? "").ToUpperInvariant()}|{(c.ActualSpec ?? "").ToUpperInvariant()}|{(c.ColorCode ?? "").ToUpperInvariant()}";
                decimal? unitPrice = priceByKey.TryGetValue(pkey, out var pr) ? pr : null;

                int? tuoiHoSo = c.CODate.HasValue ? (int)(today - c.CODate.Value.Date).TotalDays : null;
                int? tuoiTonHS = c.MortageStartDate.HasValue ? (int)(today - c.MortageStartDate.Value.Date).TotalDays : null;

                int b0 = 0, b1 = 0, b2 = 0, b3 = 0, b4 = 0;
                if (tuoiHoSo is int th)
                {
                    if (th is >= 0 and <= 90) b0 = 1;
                    else if (th is >= 91 and <= 180) b1 = 1;
                    else if (th is >= 181 and <= 270) b2 = 1;
                    else if (th is >= 271 and <= 360) b3 = 1;
                    else if (th > 360) b4 = 1;
                }

                string? dlrCtrNo = null;
                if (c.CarId != null && ctrByCarId.TryGetValue(c.CarId, out var cn1)) dlrCtrNo = cn1;
                else if (ctrByCarId.TryGetValue(c.VIN, out var cn2)) dlrCtrNo = cn2;

                string? lcNo = null;
                if (c.PackingListNo != null && plByNo.TryGetValue(c.PackingListNo, out var pck)) lcNo = pck.LcNo;

                htcByVin.TryGetValue(c.VIN, out var htcInv);
                tcgByVin.TryGetValue(c.VIN, out var tcgInv);
                var up = unitPrice ?? 0m;
                var bankCode = string.IsNullOrWhiteSpace(c.MortageBankCode) ? "BLANK" : c.MortageBankCode!;
                var bankName = c.MortageBankCode != null && banks.TryGetValue(c.MortageBankCode, out var bk) ? bk.BankName ?? bankCode : "BLANK";
                var acDesc = c.ActualSpec != null && specs.TryGetValue(c.ActualSpec, out var acSp) ? acSp.SpecDesc : null;
                var spDesc = c.SpecCode != null && specs.TryGetValue(c.SpecCode, out var sp) ? sp.SpecDesc : null;

                detailAll.Add(new WhTonHoSoNganHangDetailRow(
                    c.VIN, c.EngineNo, c.ActualSpec, acDesc, c.SpecCode, spDesc,
                    inv?.CQNo ?? c.CQNo, inv?.CONo ?? c.CONo, c.CODate, c.DeclarationNo,
                    dlrCtrNo, lcNo, c.DRFullDocDate, c.DocumentsStatus,
                    tuoiHoSo, bankCode, bankName, tuoiTonHS, c.MortageStartDate,
                    inv?.InvoiceNoFactory ?? c.InvoiceNoFactory, htcInv, tcgInv, unitPrice,
                    b0, b1, b2, b3, b4,
                    b0 * up, b1 * up, b2 * up, b3 * up, b4 * up));
            }

            var summary = detailAll
                .GroupBy(d => d.MortageBankCode, StringComparer.OrdinalIgnoreCase)
                .Select(grp => new
                {
                    mortageBankCode = grp.Key,
                    bankName = grp.First().BankName,
                    slTuoiHoSo_0_90 = grp.Sum(x => x.SLTuoiHoSo_0_90),
                    slTuoiHoSo_91_180 = grp.Sum(x => x.SLTuoiHoSo_91_180),
                    slTuoiHoSo_181_270 = grp.Sum(x => x.SLTuoiHoSo_181_270),
                    slTuoiHoSo_271_360 = grp.Sum(x => x.SLTuoiHoSo_271_360),
                    slTuoiHoSo_360 = grp.Sum(x => x.SLTuoiHoSo_360),
                    slTuoiHoSo = grp.Sum(x => x.SLTuoiHoSo_0_90 + x.SLTuoiHoSo_91_180 + x.SLTuoiHoSo_181_270 + x.SLTuoiHoSo_271_360 + x.SLTuoiHoSo_360),
                    gtTuoiHoSo_0_90 = grp.Sum(x => x.GTTuoiHoSo_0_90),
                    gtTuoiHoSo_91_180 = grp.Sum(x => x.GTTuoiHoSo_91_180),
                    gtTuoiHoSo_181_270 = grp.Sum(x => x.GTTuoiHoSo_181_270),
                    gtTuoiHoSo_271_360 = grp.Sum(x => x.GTTuoiHoSo_271_360),
                    gtTuoiHoSo_360 = grp.Sum(x => x.GTTuoiHoSo_360),
                    gtTuoiHoSo = grp.Sum(x => x.GTTuoiHoSo_0_90 + x.GTTuoiHoSo_91_180 + x.GTTuoiHoSo_181_270 + x.GTTuoiHoSo_271_360 + x.GTTuoiHoSo_360)
                })
                .OrderBy(x => x.mortageBankCode)
                .ToList();

            var total = detailAll.Count;
            var pg = Math.Max(1, page ?? 1);
            var ps = Math.Clamp(pageSize ?? 50, 1, 500);
            var detailPage = detailAll.Skip((pg - 1) * ps).Take(ps).ToList();

            var mortageBanks = banksAll
                .Where(b => b.FlagMortageBank == "1" && b.FlagActive == "1")
                .OrderBy(b => b.BankCode)
                .Select(b => new { b.BankCode, b.BankName })
                .ToList();

            return Results.Ok(new
            {
                reportDate = today.ToString("yyyy-MM-dd"),
                dataWH = dataWH ?? false,
                summary,
                total,
                page = pg,
                pageSize = ps,
                count = detailPage.Count,
                detail = detailPage,
                mortageBanks
            });
        });

        // ===== 3. Báo cáo Pivot Shipping / Theo dõi tiến độ nhập khẩu (port 1:1 FrmPivotShippingRpt.cs — Car_VIN_Get_WH_New20181119) =====
        g.MapGet("/reports/pivot-shipping", async (
            AppDbContext db, ITenantContext t,
            string? vin, string? plNo, string? contractNo, string? tkhqNo, string? modelCode,
            DateTime? shippingStartFrom, DateTime? shippingStartTo,
            DateTime? shippingEndFrom, DateTime? shippingEndTo,
            DateTime? cqStartFrom, DateTime? cqStartTo,
            DateTime? plCreatedFrom, DateTime? plCreatedTo,
            DateTime? coDateFrom, DateTime? coDateTo,
            string? isConfirmTkng, bool? dataWH, int? page, int? pageSize) =>
        {
            if (shippingStartFrom > shippingStartTo || shippingEndFrom > shippingEndTo
                || cqStartFrom > cqStartTo || plCreatedFrom > plCreatedTo || coDateFrom > coDateTo)
                return Results.BadRequest(new { error = "Khoảng thời gian từ phải nhỏ hơn hoặc bằng thời gian đến.", code = "ErrHTC.Car_VIN_Get" });

            var vinFilter = (vin ?? "").Trim().ToUpperInvariant();
            var plFilter = (plNo ?? "").Trim().ToUpperInvariant();
            var coFilter = (contractNo ?? "").Trim().ToUpperInvariant();
            var tkhqFilter = (tkhqNo ?? "").Trim().ToUpperInvariant();
            var mcFilter = (modelCode ?? "").Trim().ToUpperInvariant();
            var confirmFlag = (isConfirmTkng ?? "").Trim();

            var q = db.CarVinMasters.Where(c => c.OrgId == t.OrgId);
            if (vinFilter.Length > 0)
            {
                var pat = LikePattern(vinFilter);
                q = q.Where(c => EF.Functions.Like(c.VIN, pat, "\\"));
            }
            if (plFilter.Length > 0)
            {
                var pat = LikePattern(plFilter);
                q = q.Where(c => c.PackingListNo != null && EF.Functions.Like(c.PackingListNo, pat, "\\"));
            }
            if (tkhqFilter.Length > 0)
            {
                var pat = LikePattern(tkhqFilter);
                q = q.Where(c => c.DeclarationNo != null && EF.Functions.Like(c.DeclarationNo, pat, "\\"));
            }
            if (mcFilter.Length > 0) q = q.Where(c => c.ModelCode == mcFilter);
            if (cqStartFrom.HasValue) q = q.Where(c => c.CQStartDate >= cqStartFrom.Value.Date);
            if (cqStartTo.HasValue) q = q.Where(c => c.CQStartDate < cqStartTo.Value.Date.AddDays(1));
            if (coDateFrom.HasValue) q = q.Where(c => c.CODate >= coDateFrom.Value.Date);
            if (coDateTo.HasValue) q = q.Where(c => c.CODate < coDateTo.Value.Date.AddDays(1));
            if (confirmFlag == "1") q = q.Where(c => c.CODate != null);
            else if (confirmFlag == "0") q = q.Where(c => c.CODate == null);

            var cars = await q.OrderByDescending(c => c.Id).AsNoTracking().ToListAsync();

            var plNos = cars.Where(c => !string.IsNullOrWhiteSpace(c.PackingListNo)).Select(c => c.PackingListNo!).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            var pls = (await db.PackingLists.Where(p => p.OrgId == t.OrgId && plNos.Contains(p.PLNo)).AsNoTracking().ToListAsync())
                .GroupBy(p => p.PLNo, StringComparer.OrdinalIgnoreCase).ToDictionary(grp => grp.Key, grp => grp.First(), StringComparer.OrdinalIgnoreCase);

            var lcNos = pls.Values.Where(p => !string.IsNullOrWhiteSpace(p.LcNo)).Select(p => p.LcNo).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            var lcs = (await db.CtLcs.Where(l => l.OrgId == t.OrgId && lcNos.Contains(l.LCNo)).AsNoTracking().ToListAsync())
                .GroupBy(l => l.LCNo, StringComparer.OrdinalIgnoreCase).ToDictionary(grp => grp.Key, grp => grp.First(), StringComparer.OrdinalIgnoreCase);

            var declNos = cars.Where(c => !string.IsNullOrWhiteSpace(c.DeclarationNo)).Select(c => c.DeclarationNo!).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            var tkhqs = (await db.CtTkhqs.Where(k => k.OrgId == t.OrgId && declNos.Contains(k.DeclarationNo)).AsNoTracking().ToListAsync())
                .GroupBy(k => k.DeclarationNo, StringComparer.OrdinalIgnoreCase).ToDictionary(grp => grp.Key, grp => grp.First(), StringComparer.OrdinalIgnoreCase);

            var specs = (await db.CarSpecs.Where(s => s.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(s => s.SpecCode, StringComparer.OrdinalIgnoreCase).ToDictionary(grp => grp.Key, grp => grp.First().SpecDesc ?? "", StringComparer.OrdinalIgnoreCase);
            var colors = (await db.MstCarColors.Where(c => c.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(c => $"{c.ModelCode}|{c.ColorCode}", StringComparer.OrdinalIgnoreCase).ToDictionary(grp => grp.Key, grp => grp.First(), StringComparer.OrdinalIgnoreCase);
            var models = await db.CarModelStds.Where(m => m.OrgId == t.OrgId && m.FlagActive == "1")
                .OrderBy(m => m.ModelCode).Select(m => new { m.ModelCode, m.ModelName }).ToListAsync();

            var filtered = new List<WhPivotShippingRow>();
            foreach (var cv in cars)
            {
                pls.TryGetValue(cv.PackingListNo ?? "", out var pl);
                CtLc? lc = null;
                if (pl is not null) lcs.TryGetValue(pl.LcNo, out lc);
                tkhqs.TryGetValue(cv.DeclarationNo ?? "", out var ctt);

                if (coFilter.Length > 0 && (lc is null || !lc.ContractNo.ToUpperInvariant().Contains(coFilter))) continue;
                if (shippingStartFrom.HasValue && (pl is null || pl.ShippingDateStart.Date < shippingStartFrom.Value.Date)) continue;
                if (shippingStartTo.HasValue && (pl is null || pl.ShippingDateStart.Date > shippingStartTo.Value.Date)) continue;
                if (shippingEndFrom.HasValue && (pl?.ShippingDateEnd is null || pl.ShippingDateEnd.Value.Date < shippingEndFrom.Value.Date)) continue;
                if (shippingEndTo.HasValue && (pl?.ShippingDateEnd is null || pl.ShippingDateEnd.Value.Date > shippingEndTo.Value.Date)) continue;
                if (plCreatedFrom.HasValue && (pl is null || pl.CreatedAt.Date < plCreatedFrom.Value.Date)) continue;
                if (plCreatedTo.HasValue && (pl is null || pl.CreatedAt.Date > plCreatedTo.Value.Date)) continue;

                specs.TryGetValue(cv.SpecCode ?? "", out var specDesc);
                specs.TryGetValue(cv.ActualSpec ?? "", out var acDesc);
                colors.TryGetValue($"{cv.ModelCode}|{cv.ColorCode}", out var col);

                var prodMonth = NormalizeMonth(cv.ProductionMonth) ?? "";
                filtered.Add(new WhPivotShippingRow(
                    cv.CarId ?? cv.VIN, cv.VIN, lc?.ContractNo ?? "", prodMonth, cv.VINYear ?? "",
                    cv.PackingListNo ?? "", specDesc ?? "", acDesc ?? "",
                    ctt?.DeclarationNo ?? cv.DeclarationNo ?? "", ctt?.OpenDate,
                    pl?.ShippingDateStart, pl?.ShippingDateEnd, pl?.ShippingDateEndExpected, pl?.PortCode ?? "",
                    cv.StoreDate, cv.StorageCodeInit ?? "", cv.StorageCodeCurrent ?? "",
                    cv.CQStartDate, cv.CQEndDate, cv.CQExpectedDate,
                    cv.CustomsClearanceDate, cv.CODate, ctt?.TaxPaymentDate, cv.DocDeliveryReqDate,
                    cv.EngineNo ?? "", cv.ModelCode ?? "", cv.WorkOrderNo ?? "",
                    cv.ColorCode ?? "", col?.ColorExtCode ?? "", col?.ColorExtNameVN ?? col?.ColorExtName ?? "",
                    col?.ColorIntCode ?? "", col?.ColorIntNameVN ?? col?.ColorIntName ?? "",
                    cv.CarCancelRemark ?? "", 1));
            }

            var pivotSummary = filtered
                .GroupBy(x => new { x.ModelCode, x.ContractNo, x.PackingListNo })
                .OrderBy(grp => grp.Key.ModelCode).ThenBy(grp => grp.Key.ContractNo).ThenBy(grp => grp.Key.PackingListNo)
                .Select(grp => new
                {
                    grp.Key.ModelCode,
                    grp.Key.ContractNo,
                    grp.Key.PackingListNo,
                    total = grp.Count(),
                    hasStoreDate = grp.Count(x => x.StoreDate != null),
                    hasCQ = grp.Count(x => x.CQStartDate != null),
                    hasCO = grp.Count(x => x.CODate != null)
                })
                .ToList();

            var total = filtered.Count;
            var pg = Math.Max(1, page ?? 1);
            var ps = Math.Clamp(pageSize ?? 50, 1, 500);
            var items = filtered.Skip((pg - 1) * ps).Take(ps).ToList();

            return Results.Ok(new
            {
                dataWH = dataWH ?? false,
                total,
                page = pg,
                pageSize = ps,
                count = items.Count,
                pivotSummary,
                items,
                models
            });
        });

        // ===== 4. Báo cáo Tổng hợp xe tại Đại lý (port 1:1 FrmBCTongHopXeDaiLy.cs — Rpt_SummaryCarAtDealerX_New20230306) =====
        g.MapGet("/reports/bc-tonghop-xe-daily", async (
            AppDbContext db, ITenantContext t, ClaimsPrincipal user,
            string? dealerCode, string? areaCode, string? buPattern, bool? isGetDetail, bool? dataWH,
            int? page, int? pageSize) =>
        {
            var (scopedDealer, scopedBu, accessErr) = ResolveDealerScope(user, dealerCode, buPattern);
            if (accessErr is not null) return accessErr;

            var aCode = (areaCode ?? "").Trim().ToUpperInvariant();
            var asOf = DateTime.Today;

            var dealersQ = db.Dealers.Where(d => d.OrgId == t.OrgId && d.FlagActive == "1");
            if (scopedDealer.Length > 0) dealersQ = dealersQ.Where(d => d.DealerCode == scopedDealer);
            if (scopedBu.Length > 0) dealersQ = dealersQ.Where(d => d.BUCode != null && d.BUCode.StartsWith(scopedBu));
            var dealers = await dealersQ.OrderBy(d => d.DealerCode).AsNoTracking().ToListAsync();

            var provinces = await db.MstProvinces.Where(p => p.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var areas = await db.Areas.Where(a => a.OrgId == t.OrgId).AsNoTracking().ToListAsync();

            if (aCode.Length > 0)
            {
                var areaSet = areas.Where(a => string.Equals(a.AreaCode, aCode, StringComparison.OrdinalIgnoreCase)
                        || string.Equals(a.AreaRootCode, aCode, StringComparison.OrdinalIgnoreCase))
                    .Select(a => a.AreaCode).ToHashSet(StringComparer.OrdinalIgnoreCase);
                var provCodes = provinces.Where(p => p.AreaCode != null && areaSet.Contains(p.AreaCode))
                    .Select(p => p.ProvinceCode).ToHashSet(StringComparer.OrdinalIgnoreCase);
                dealers = dealers.Where(d => d.ProvinceCode != null && provCodes.Contains(d.ProvinceCode)).ToList();
            }

            var validDealers = dealers.GroupBy(d => d.DealerCode, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(grp => grp.Key, grp => grp.First(), StringComparer.OrdinalIgnoreCase);

            var allCars = await BuildDealerCarStatusesAsync(db, t.OrgId, asOf, validDealers);

            var models = (await db.CarModelStds.Where(m => m.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(m => m.ModelCode, StringComparer.OrdinalIgnoreCase).ToDictionary(grp => grp.Key, grp => grp.First().ModelName ?? "", StringComparer.OrdinalIgnoreCase);
            var specs = (await db.CarSpecs.Where(s => s.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(s => s.SpecCode, StringComparer.OrdinalIgnoreCase).ToDictionary(grp => grp.Key, grp => grp.First().SpecDesc ?? "", StringComparer.OrdinalIgnoreCase);
            var colors = (await db.MstCarColors.Where(c => c.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(c => $"{c.ModelCode}|{c.ColorCode}", StringComparer.OrdinalIgnoreCase).ToDictionary(grp => grp.Key, grp => grp.First(), StringComparer.OrdinalIgnoreCase);

            var summary = allCars
                .GroupBy(c => new { c.DealerCode, c.ModelCode, c.SpecCode, c.ColorCode, c.StatusChung })
                .Select(grp =>
                {
                    validDealers.TryGetValue(grp.Key.DealerCode, out var dl);
                    models.TryGetValue(grp.Key.ModelCode, out var mName);
                    specs.TryGetValue(grp.Key.SpecCode, out var sDesc);
                    colors.TryGetValue($"{grp.Key.ModelCode}|{grp.Key.ColorCode}", out var col);
                    var colorName = col is null ? grp.Key.ColorCode : $"{col.ColorExtNameVN ?? col.ColorExtName}/{col.ColorIntNameVN ?? col.ColorIntName}";
                    return new
                    {
                        ccDealerCode = grp.Key.DealerCode,
                        ccDealerName = dl?.DealerName ?? grp.Key.DealerCode,
                        modelCode = grp.Key.ModelCode,
                        mcmModelName = mName ?? "",
                        cvActualSpec = grp.Key.SpecCode,
                        mcsSpecDescription = sDesc ?? "",
                        colorCodeCombine = grp.Key.ColorCode,
                        colorNameCombine = colorName,
                        statusChungCode = grp.Key.StatusChung,
                        statusChung = TranslateStatusChung(grp.Key.StatusChung),
                        qty = grp.Count()
                    };
                })
                .OrderBy(x => x.ccDealerCode).ThenBy(x => x.modelCode).ThenBy(x => x.statusChungCode)
                .ToList();

            var total = summary.Count;
            var pg = Math.Max(1, page ?? 1);
            var ps = Math.Clamp(pageSize ?? 50, 1, 500);
            var items = summary.Skip((pg - 1) * ps).Take(ps).ToList();

            var areaLookups = areas.Where(a => a.Level == 2).OrderBy(a => a.AreaCode)
                .Select(a => new { a.AreaCode, a.AreaName }).ToList();
            var dealerLookups = dealers.Select(d => new { d.DealerCode, d.DealerName }).ToList();

            return Results.Ok(new
            {
                asOfDate = asOf.ToString("yyyy-MM-dd"),
                dataWH = dataWH ?? false,
                total,
                totalCars = allCars.Count,
                page = pg,
                pageSize = ps,
                count = items.Count,
                items,
                detail = isGetDetail == true ? allCars : null,
                lookups = new { dealers = dealerLookups, areas = areaLookups }
            });
        });

        // ===== 5. Báo cáo So sánh tồn kho và bán hàng đại lý (port 1:1 FrmRptStockAndSalesDealer.cs — RptStockAndSalesDealerX_V2) =====
        g.MapGet("/reports/stock-and-sales-dealer", async (
            AppDbContext db, ITenantContext t, ClaimsPrincipal user,
            string? statuses, int? qtyMonth, string? dealerCode, string? buPattern, bool? dataWH) =>
        {
            var statusSet = (statuses ?? "INSTOCK,ONWAY,BOChuaXuatKho,BODangMapVIN,BOKhongVINQuaKhu,BOKhongVINHienTai,BOKhongVINTuongLai,BUYDEALER,OrderNotAppr")
                .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            if (statusSet.Count == 0)
                return Results.BadRequest(new { error = "Tổng tình trạng xe trống!", code = "ErrHTC.RptStockAndSalesDealer_Detail_Add" });

            var months = qtyMonth ?? 12;
            if (months is < 3 or > 12)
                return Results.BadRequest(new { error = "Số tháng bình quân bán hàng phải từ 3 đến 12.", code = "ErrHTC.RptStockAndSalesDealer_Detail_Add" });

            var (scopedDealer, scopedBu, accessErr) = ResolveDealerScope(user, dealerCode, buPattern);
            if (accessErr is not null) return accessErr;

            var asOf = DateTime.Today;
            var dlQ = db.Dealers.Where(d => d.OrgId == t.OrgId && d.FlagActive == "1" && d.FlagDirect != "1");
            if (scopedDealer.Length > 0) dlQ = dlQ.Where(d => d.DealerCode == scopedDealer);
            if (scopedBu.Length > 0) dlQ = dlQ.Where(d => d.BUCode != null && d.BUCode.StartsWith(scopedBu));
            var dealers = (await dlQ.OrderBy(d => d.DealerCode).AsNoTracking().ToListAsync())
                .GroupBy(d => d.DealerCode, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(grp => grp.Key, grp => grp.First(), StringComparer.OrdinalIgnoreCase);

            var allCars = await BuildDealerCarStatusesAsync(db, t.OrgId, asOf, dealers);
            var stockByDealerModel = allCars
                .Where(c => statusSet.Contains(c.StatusChung))
                .GroupBy(c => $"{c.DealerCode.ToUpperInvariant()}|{c.ModelCode.ToUpperInvariant()}")
                .ToDictionary(grp => grp.Key, grp => grp.Count(), StringComparer.OrdinalIgnoreCase);

            // Bán lẻ N tháng gần nhất (thay cho Rpt_MasterDataByDealer BANLE theo ghi chú #28443)
            var monthT = new DateTime(asOf.Year, asOf.Month, 1);
            var monthFrom = monthT.AddMonths(-months);
            var retailDeals = await (from dd in db.DealerDealDetails
                                     join d in db.DealerDeals on dd.DealId equals d.Id
                                     join cv in db.CarVinMasters on dd.VIN equals cv.VIN
                                     where dd.OrgId == t.OrgId && d.OrgId == t.OrgId && cv.OrgId == t.OrgId
                                        && d.DealerCodeBuyer == null
                                        && dd.DeliveryDate != null && dd.DeliveryDate >= monthFrom && dd.DeliveryDate < monthT
                                     select new { d.DealerCode, cv.ModelCode }).ToListAsync();
            var salesByDealerModel = retailDeals
                .Where(x => !string.IsNullOrWhiteSpace(x.ModelCode))
                .GroupBy(x => $"{x.DealerCode.ToUpperInvariant()}|{x.ModelCode!.ToUpperInvariant()}")
                .ToDictionary(grp => grp.Key, grp => grp.Count(), StringComparer.OrdinalIgnoreCase);

            var modelList = await db.CarModelStds.Where(m => m.OrgId == t.OrgId && m.FlagActive == "1")
                .OrderBy(m => m.ModelCode).Select(m => new { m.ModelCode, ModelName = m.ModelName ?? m.ModelCode }).ToListAsync();

            var dealerRows = new List<object>();
            var flatRows = new List<object>();

            foreach (var dl in dealers.Values.OrderBy(d => d.DealerCode))
            {
                var perModel = new Dictionary<string, object>();
                double sumTotal = 0;
                double sumAvg = 0;
                foreach (var m in modelList)
                {
                    var key = $"{dl.DealerCode.ToUpperInvariant()}|{m.ModelCode.ToUpperInvariant()}";
                    double qtyTonKho = stockByDealerModel.GetValueOrDefault(key);
                    double qtySaleTotal = salesByDealerModel.GetValueOrDefault(key);
                    double qtySaleAvg = Math.Ceiling(Math.Round(qtySaleTotal / months, 0, MidpointRounding.AwayFromZero));
                    double tiLe = qtySaleAvg == 0 ? 0 : Math.Round(qtyTonKho / qtySaleAvg, 1);
                    perModel[m.ModelCode] = new { qtyTonKho, qtySaleTotal, qtySaleAvg, tiLe };
                    sumTotal += qtyTonKho;
                    sumAvg += qtySaleAvg;
                    if (qtyTonKho > 0 || qtySaleTotal > 0)
                        flatRows.Add(new { dl.DealerCode, dl.DealerName, m.ModelCode, m.ModelName, qtyTonKho, qtySaleTotal, qtySaleAvg, tiLe });
                }
                double tongTiLe = sumAvg == 0 ? 0 : Math.Round(sumTotal / sumAvg, 1);
                dealerRows.Add(new
                {
                    dealerCode = dl.DealerCode,
                    dealerName = dl.DealerName,
                    models = perModel,
                    tongTotal = sumTotal,
                    tongAvg = sumAvg,
                    tongTiLe
                });
            }

            return Results.Ok(new
            {
                qtyMonth = months,
                statuses = statusSet.OrderBy(x => x).ToList(),
                dataWH = dataWH ?? false,
                models = modelList,
                count = dealerRows.Count,
                dealerRows,
                rawRows = flatRows
            });
        });

        // ===== 6. Báo cáo Tổng hợp Kế hoạch kinh doanh Đại lý (port 1:1 FrmBCTongHopKHKinhDoanhDL.cs — Rpt_BusinessPlan_Summary_WH) =====
        g.MapGet("/reports/bc-tonghop-kh-kinhdoanh-dl", async (
            AppDbContext db, ITenantContext t, ClaimsPrincipal user,
            string? dealerCode, string? businessPlanStatus, string? version,
            string? yearPlan, string? timesPlan, bool? getAppCustomer, string? buPattern, bool? dataWH) =>
        {
            var reqDealer = string.Equals((dealerCode ?? "").Trim(), "ALL", StringComparison.OrdinalIgnoreCase) ? "" : dealerCode;
            var (scopedDealer, scopedBu, accessErr) = ResolveDealerScope(user, reqDealer, buPattern);
            if (accessErr is not null) return accessErr;

            var statusEff = getAppCustomer == true ? "A2" : (businessPlanStatus ?? "").Trim().ToUpperInvariant();
            var versionEff = getAppCustomer == true ? "ACTUAL" : (version ?? "").Trim().ToUpperInvariant();
            var timesEff = (timesPlan ?? "").Trim();
            var yearEff = (yearPlan ?? "").Trim();
            if (yearEff.Length >= 4 && int.TryParse(yearEff[..4], out var parsedYear))
                yearEff = parsedYear.ToString(CultureInfo.InvariantCulture);
            else
                parsedYear = 0;

            if (string.IsNullOrEmpty(statusEff))
                return Results.BadRequest(new { error = "Trạng thái kế hoạch không được để trống.", code = "ErrHTC.Rpt_BusinessPlan_SummaryX_InvalidBusinessPlanStatus" });
            if (string.IsNullOrEmpty(versionEff))
                return Results.BadRequest(new { error = "Phiên bản kế hoạch không được để trống.", code = "ErrHTC.Rpt_BusinessPlan_Summary" });
            if (parsedYear <= 0)
                return Results.BadRequest(new { error = "Năm kế hoạch không hợp lệ.", code = "ErrHTC.Rpt_BusinessPlan_SummaryX_InvalidYearPlan" });
            if (string.IsNullOrEmpty(timesEff) && statusEff != "P" && !(statusEff == "A2" && versionEff == "ACTUAL"))
                return Results.BadRequest(new { error = "Lần lập kế hoạch không được để trống.", code = "ErrHTC.Rpt_BusinessPlan_SummaryX_InvalidTimesPlan" });

            var dlQ = db.Dealers.Where(d => d.OrgId == t.OrgId && d.FlagActive == "1");
            if (scopedDealer.Length > 0) dlQ = dlQ.Where(d => d.DealerCode == scopedDealer);
            if (scopedBu.Length > 0) dlQ = dlQ.Where(d => d.BUCode != null && d.BUCode.StartsWith(scopedBu));
            var dealers = await dlQ.OrderBy(d => d.DealerCode).AsNoTracking().ToListAsync();
            var dealersByCode = dealers.GroupBy(d => d.DealerCode, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(grp => grp.Key, grp => grp.First(), StringComparer.OrdinalIgnoreCase);
            var dCodes = dealersByCode.Keys.ToList();

            var bplQ = db.BusinessPlanHeaders.Where(b => b.OrgId == t.OrgId && dCodes.Contains(b.DealerCode)
                && b.Status == statusEff && b.Version == versionEff && b.YearPlan == parsedYear);
            if (!string.IsNullOrEmpty(timesEff) && int.TryParse(timesEff, out var tp))
                bplQ = bplQ.Where(b => b.TimesPlan == tp);

            var headers = await bplQ.AsNoTracking().ToListAsync();
            var headerCodes = headers.Select(h => h.BusinessPlanCode).ToList();
            var dtls = await db.BusinessPlanDtls.Where(d => d.OrgId == t.OrgId && headerCodes.Contains(d.BusinessPlanCode)).AsNoTracking().ToListAsync();

            var provinces = (await db.MstProvinces.Where(p => p.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(p => p.ProvinceCode, StringComparer.OrdinalIgnoreCase).ToDictionary(grp => grp.Key, grp => grp.First(), StringComparer.OrdinalIgnoreCase);
            var areas = (await db.Areas.Where(a => a.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(a => a.AreaCode, StringComparer.OrdinalIgnoreCase).ToDictionary(grp => grp.Key, grp => grp.First(), StringComparer.OrdinalIgnoreCase);
            var carModels = (await db.CarModelStds.Where(m => m.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(m => m.ModelCode, StringComparer.OrdinalIgnoreCase).ToDictionary(grp => grp.Key, grp => grp.First(), StringComparer.OrdinalIgnoreCase);

            var dealerAreaMap = new Dictionary<string, (string? AreaCodeDealer, string? AreaNameDealer, string? HTCStaffInCharge)>(StringComparer.OrdinalIgnoreCase);
            foreach (var d in dealers)
            {
                string? ac = null, an = null;
                if (!string.IsNullOrEmpty(d.ProvinceCode) && provinces.TryGetValue(d.ProvinceCode, out var prov)
                    && !string.IsNullOrEmpty(prov.AreaCode) && areas.TryGetValue(prov.AreaCode, out var ar))
                {
                    ac = ar.Level == 3 ? ar.AreaRootCode : ar.Level == 2 ? ar.AreaCode : null;
                    an = (ac != null && areas.TryGetValue(ac, out var ad)) ? ad.AreaName : ar.AreaName;
                }
                dealerAreaMap[d.DealerCode] = (ac, an, d.HTCStaffInCharge);
            }

            var headersByCode = headers.GroupBy(h => h.BusinessPlanCode, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(grp => grp.Key, grp => grp.First(), StringComparer.OrdinalIgnoreCase);

            var unpivoted = new List<(string PlanType, string ModelCode, string MonthPlan, decimal QtyMonth, BusinessPlanHeader Header)>();
            foreach (var dtl in dtls)
            {
                if (!headersByCode.TryGetValue(dtl.BusinessPlanCode, out var h)) continue;
                var m = dtl.ModelCode ?? "";
                var rtl = new[] { dtl.Rtl_QtyM1, dtl.Rtl_QtyM2, dtl.Rtl_QtyM3, dtl.Rtl_QtyM4, dtl.Rtl_QtyM5, dtl.Rtl_QtyM6, dtl.Rtl_QtyM7, dtl.Rtl_QtyM8, dtl.Rtl_QtyM9, dtl.Rtl_QtyM10, dtl.Rtl_QtyM11, dtl.Rtl_QtyM12 };
                var ord = new[] { dtl.Ord_QtyM1, dtl.Ord_QtyM2, dtl.Ord_QtyM3, dtl.Ord_QtyM4, dtl.Ord_QtyM5, dtl.Ord_QtyM6, dtl.Ord_QtyM7, dtl.Ord_QtyM8, dtl.Ord_QtyM9, dtl.Ord_QtyM10, dtl.Ord_QtyM11, dtl.Ord_QtyM12 };
                var bo = new[] { dtl.BO_QtyM1, dtl.BO_QtyM2, dtl.BO_QtyM3, dtl.BO_QtyM4, dtl.BO_QtyM5, dtl.BO_QtyM6, dtl.BO_QtyM7, dtl.BO_QtyM8, dtl.BO_QtyM9, dtl.BO_QtyM10, dtl.BO_QtyM11, dtl.BO_QtyM12 };
                for (int i = 0; i < 12; i++)
                {
                    var mp = $"MONTHPLAN{(i + 1):D2}";
                    unpivoted.Add(("RETAIL", m, mp, rtl[i], h));
                    unpivoted.Add(("ORDER", m, mp, ord[i], h));
                    unpivoted.Add(("BO", m, mp, bo[i], h));
                }
            }

            var items = unpivoted
                .GroupBy(x =>
                {
                    dealerAreaMap.TryGetValue(x.Header.DealerCode, out var arInfo);
                    dealersByCode.TryGetValue(x.Header.DealerCode, out var dlr);
                    return new
                    {
                        x.PlanType,
                        x.ModelCode,
                        arInfo.AreaCodeDealer,
                        arInfo.AreaNameDealer,
                        HTCStaffInCharge = arInfo.HTCStaffInCharge ?? "",
                        BusinessPlanStatus = x.Header.Status,
                        TimesPlan = x.Header.TimesPlan?.ToString() ?? "",
                        md_DealerCode = x.Header.DealerCode,
                        md_DealerName = dlr?.DealerName ?? "",
                        x.MonthPlan
                    };
                })
                .Select(grp => new
                {
                    planType = grp.Key.PlanType,
                    planTypeName = grp.Key.PlanType switch { "RETAIL" => "Bán lẻ", "ORDER" => "Đặt hàng", _ => "Back-Order" },
                    mcm_ModelCode = grp.Key.ModelCode,
                    mcm_ModelName = carModels.TryGetValue(grp.Key.ModelCode, out var cm) ? cm.ModelName : grp.Key.ModelCode,
                    areaCodeDealer = grp.Key.AreaCodeDealer ?? "",
                    areaNameDealer = grp.Key.AreaNameDealer ?? "",
                    htcStaffInCharge = grp.Key.HTCStaffInCharge,
                    businessPlanStatus = grp.Key.BusinessPlanStatus,
                    timesPlan = grp.Key.TimesPlan,
                    md_DealerCode = grp.Key.md_DealerCode,
                    md_DealerName = grp.Key.md_DealerName,
                    monthPlan = grp.Key.MonthPlan,
                    qtyMonth = grp.Sum(x => x.QtyMonth)
                })
                .OrderBy(x => x.planType).ThenBy(x => x.md_DealerCode).ThenBy(x => x.mcm_ModelCode).ThenBy(x => x.monthPlan)
                .ToList();

            var pivotMatrix = items
                .GroupBy(x => new { x.planType, x.planTypeName, x.md_DealerCode, x.md_DealerName, x.areaNameDealer, x.htcStaffInCharge, x.mcm_ModelCode, x.mcm_ModelName })
                .Select(grp =>
                {
                    var months = Enumerable.Range(1, 12).ToDictionary(m => $"m{m:D2}", m => grp.Where(x => x.monthPlan == $"MONTHPLAN{m:D2}").Sum(x => x.qtyMonth));
                    return new
                    {
                        grp.Key.planType,
                        grp.Key.planTypeName,
                        grp.Key.md_DealerCode,
                        grp.Key.md_DealerName,
                        grp.Key.areaNameDealer,
                        grp.Key.htcStaffInCharge,
                        grp.Key.mcm_ModelCode,
                        grp.Key.mcm_ModelName,
                        months,
                        total = months.Values.Sum()
                    };
                })
                .ToList();

            return Results.Ok(new
            {
                yearPlan = parsedYear,
                businessPlanStatus = statusEff,
                version = versionEff,
                timesPlan = timesEff,
                dataWH = dataWH ?? false,
                count = items.Count,
                BPL_BusinessPlanDtl = items,
                pivotMatrix,
                dealers = dealers.Select(d => new { d.DealerCode, d.DealerName }).ToList()
            });
        });

        // ===== 7. Danh sách Báo cáo tổng hợp số liệu BH-ĐH-SX-TK (port 1:1 FrmBCTongHopSoLieuBH_DH_SX_TK.cs — SalesBalanceOrder_Get) =====
        g.MapGet("/reports/sales-balance-order", async (
            AppDbContext db, ITenantContext t,
            string? sboNo, string? flagIsMonth, DateTime? dateFrom, DateTime? dateTo,
            bool? dataWH, int? page, int? pageSize) =>
        {
            if (dateFrom.HasValue && dateTo.HasValue && dateFrom.Value.Date > dateTo.Value.Date)
                return Results.BadRequest(new { error = "Ngày từ phải nhỏ hơn hoặc bằng ngày đến.", code = "ErrHTC.SalesBalanceOrder_Get" });

            await EnsureSalesBalanceOrderSchemaAsync(db, t.OrgId);

            var all = await ReadSalesBalanceOrderHeadersAsync(db, t.OrgId);
            var sboFilter = (sboNo ?? "").Trim().ToUpperInvariant();
            var fimFilter = (flagIsMonth ?? "").Trim();

            var filtered = all.Where(h =>
            {
                if (sboFilter.Length > 0 && !h.SBONo.ToUpperInvariant().Contains(sboFilter)) return false;
                if (fimFilter.Length > 0 && h.FlagIsMonth != fimFilter) return false;
                if (dateFrom.HasValue && h.CreatedDate.Date < dateFrom.Value.Date) return false;
                if (dateTo.HasValue && h.CreatedDate.Date > dateTo.Value.Date) return false;
                return true;
            }).OrderByDescending(h => h.CreatedDate).ToList();

            var total = filtered.Count;
            var pg = Math.Max(1, page ?? 1);
            var ps = Math.Clamp(pageSize ?? 50, 1, 500);
            var items = filtered.Skip((pg - 1) * ps).Take(ps).Select((h, i) =>
            {
                var reportType = h.FlagIsMonth == "1" ? "Tháng" : "Tuần";
                var monthWeek = h.FlagIsMonth == "1"
                    ? h.PeriodDate.ToString("yyyy-MM", CultureInfo.InvariantCulture)
                    : CultureInfo.InvariantCulture.Calendar.GetWeekOfYear(h.PeriodDate, CalendarWeekRule.FirstFullWeek, DayOfWeek.Monday).ToString(CultureInfo.InvariantCulture);
                return new
                {
                    index = (pg - 1) * ps + i + 1,
                    sboNo = h.SBONo,
                    flagIsMonth = h.FlagIsMonth,
                    reportType,
                    periodDate = h.PeriodDate.ToString("yyyy-MM-dd"),
                    monthWeek,
                    createdDate = h.CreatedDate,
                    h.CreatedBy,
                    h.UpdateDTime,
                    h.UpdateBy
                };
            }).ToList();

            return Results.Ok(new
            {
                dataWH = dataWH ?? false,
                total,
                page = pg,
                pageSize = ps,
                count = items.Count,
                items
            });
        });

        // ===== 8a. Chi tiết Báo cáo BH-ĐH-SX-TK (port 1:1 FrmBCTongHopSoLieuBH_DH_SX_TK_Detail.cs — SalesBalanceOrder_GetX) =====
        g.MapGet("/reports/sales-balance-order/{sboNo}", async (string sboNo, AppDbContext db, ITenantContext t) =>
        {
            await EnsureSalesBalanceOrderSchemaAsync(db, t.OrgId);
            var key = (sboNo ?? "").Trim().ToUpperInvariant();
            var headers = await ReadSalesBalanceOrderHeadersAsync(db, t.OrgId);
            var h = headers.FirstOrDefault(x => string.Equals(x.SBONo, key, StringComparison.OrdinalIgnoreCase));
            if (h is null)
                return Results.NotFound(new { error = $"Không tìm thấy lần báo cáo '{key}'.", code = "ErrHTC.SalesBalanceOrder_Get", sboNo = key });

            var specs = (await db.CarSpecs.Where(s => s.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(s => s.SpecCode, StringComparer.OrdinalIgnoreCase).ToDictionary(grp => grp.Key, grp => grp.First().SpecDesc ?? "", StringComparer.OrdinalIgnoreCase);
            var models = (await db.CarModelStds.Where(m => m.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(m => m.ModelCode, StringComparer.OrdinalIgnoreCase).ToDictionary(grp => grp.Key, grp => grp.First().ModelName ?? "", StringComparer.OrdinalIgnoreCase);

            var rawSpecs = await ReadSalesBalanceOrderDtlsAsync(db, t.OrgId, h.SBONo);
            var enrichedSpecs = BuildSboSpecRows(h, rawSpecs, specs);
            var modelRows = BuildSboModelRows(h, enrichedSpecs, models);

            var reportType = h.FlagIsMonth == "1" ? "Tháng" : "Tuần";
            var monthOrWeek = h.FlagIsMonth == "1"
                ? h.PeriodDate.ToString("yyyy-MM", CultureInfo.InvariantCulture)
                : CultureInfo.InvariantCulture.Calendar.GetWeekOfYear(h.PeriodDate, CalendarWeekRule.FirstFullWeek, DayOfWeek.Monday).ToString(CultureInfo.InvariantCulture);

            return Results.Ok(new
            {
                header = new
                {
                    sboNo = h.SBONo,
                    flagIsMonth = h.FlagIsMonth,
                    reportType,
                    periodDate = h.PeriodDate.ToString("yyyy-MM-dd"),
                    monthOrWeek,
                    h.CreatedDate,
                    h.UpdateDTime,
                    h.UpdateBy
                },
                modelRows,
                specRows = enrichedSpecs
            });
        });

        // ===== 8b. Cập nhật nhiều dòng dự kiến trên báo cáo BH-ĐH-SX-TK (port 1:1 SalesBalanceOrder_UpdateMulti, zTemp.Report.cs:13724) =====
        g.MapPost("/reports/sales-balance-order/{sboNo}/update-multi", async (
            string sboNo, WhSboUpdateMultiDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            await EnsureSalesBalanceOrderSchemaAsync(db, t.OrgId);
            var key = (sboNo ?? "").Trim().ToUpperInvariant();
            var headers = await ReadSalesBalanceOrderHeadersAsync(db, t.OrgId);
            var h = headers.FirstOrDefault(x => string.Equals(x.SBONo, key, StringComparison.OrdinalIgnoreCase));
            if (h is null)
                return Results.NotFound(new { error = $"Không tìm thấy lần báo cáo '{key}'.", code = "ErrHTC.CommonAppData_MstSalesManNotFound", sboNo = key });

            if (dto.Rows is null || dto.Rows.Count == 0)
                return Results.BadRequest(new { error = "Bảng chi tiết cập nhật trống.", code = "ErrHTC.SalesBalanceOrder_CreateMulti_TableBlank" });

            var specKeys = (await db.CarSpecs.Where(s => s.OrgId == t.OrgId).Select(s => new { s.ModelCode, s.SpecCode }).ToListAsync())
                .Select(s => $"{(s.ModelCode ?? "").ToUpperInvariant()}|{s.SpecCode.ToUpperInvariant()}")
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            var existingDtlKeys = (await ReadSalesBalanceOrderDtlsAsync(db, t.OrgId, h.SBONo))
                .Select(d => $"{d.ModelCode.ToUpperInvariant()}|{d.SpecCode.ToUpperInvariant()}")
                .ToHashSet(StringComparer.OrdinalIgnoreCase);

            foreach (var r in dto.Rows)
            {
                var mc = (r.ModelCode ?? "").Trim().ToUpperInvariant();
                var sc = (r.SpecCode ?? "").Trim().ToUpperInvariant();
                var rowKey = $"{mc}|{sc}";
                if (mc.Length == 0 || sc.Length == 0 || (!specKeys.Contains(rowKey) && !existingDtlKeys.Contains(rowKey)))
                    return Results.BadRequest(new { error = $"ModelCode '{mc}' và SpecCode '{sc}' không khớp danh mục.", code = "ErrHTC.SalesBalanceOrder_UpdateMulti" });
                if (r.QtyTargetWholesale < 0)
                    return Results.BadRequest(new { error = "Mục tiêu bán buôn phải >= 0.", code = "ErrHTC.SalesBalanceOrder_UpdateMulti_InvalidQtyTargetWholesale" });
                if (r.QtyExpectedConfirm < 0)
                    return Results.BadRequest(new { error = "SL dự kiến xác nhận thêm trong kỳ phải >= 0.", code = "ErrHTC.SalesBalanceOrder_UpdateMulti_InvalidQtyExpectedConfirm" });
                if (r.QtyExceptedPrm < 0)
                    return Results.BadRequest(new { error = "Ctr KM đề xuất phải >= 0.", code = "ErrHTC.SalesBalanceOrder_UpdateMulti_InvalidQtyExceptedPrm" });
                if (r.QtyPrmAppr < 0)
                    return Results.BadRequest(new { error = "Số lượng duyệt phải >= 0.", code = "ErrHTC.SalesBalanceOrder_UpdateMulti_InvalidQtyPrmAppr" });
            }

            var who = GetActor(user);
            var nowStr = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);

            await using var tx = await db.Database.BeginTransactionAsync();
            try
            {
                var updated = 0;
                foreach (var r in dto.Rows)
                {
                    var sc = r.SpecCode!.Trim().ToUpperInvariant();
                    var mc = r.ModelCode!.Trim().ToUpperInvariant();
                    var rowsAffected = await db.Database.ExecuteSqlRawAsync(
                        """
                        UPDATE "Rpt_SalesBalanceOrderDtl"
                        SET "QtyTargetWholesale" = {0},
                            "QtyExpectedConfirm" = {1},
                            "QtyExceptedPrm" = {2},
                            "QtyPrmAppr" = {3},
                            "QtyOrderDelivered" = "Qty_BOBalance" + {1},
                            "QtyExceptedWholeSales" = CASE WHEN ("QtyFGInvFOut" - ("Qty_BOBalance" + {1})) > 0 THEN ("Qty_BOBalance" + {1}) ELSE "QtyFGInvFOut" END,
                            "QtySalesTarget" = CASE WHEN {4} = 1 THEN {5} ELSE "QtySalesTarget" END,
                            "QtyExceptedCP" = CASE WHEN {4} = 1 THEN {5} * {3} ELSE "QtyExceptedCP" END,
                            "LogLUDateTime" = {6},
                            "LogLUBy" = {7}
                        WHERE "OrgId" = {8} AND UPPER("SBONo") = {9} AND UPPER("ModelCode") = {10} AND UPPER("SpecCode") = {11}
                        """,
                        r.QtyTargetWholesale, r.QtyExpectedConfirm, r.QtyExceptedPrm, r.QtyPrmAppr,
                        h.FlagIsMonth == "0" && r.QtySalesTarget.HasValue ? 1 : 0, r.QtySalesTarget ?? 0d,
                        nowStr, who, t.OrgId.ToString(), h.SBONo.ToUpperInvariant(), mc, sc);
                    updated += rowsAffected;
                }

                await db.Database.ExecuteSqlRawAsync(
                    """
                    UPDATE "Rpt_SalesBalanceOrder"
                    SET "UpdateDTime" = {0}, "UpdateBy" = {1}, "LogLUDateTime" = {0}, "LogLUBy" = {1}
                    WHERE "OrgId" = {2} AND UPPER("SBONo") = {3}
                    """,
                    nowStr, who, t.OrgId.ToString(), h.SBONo.ToUpperInvariant());

                await tx.CommitAsync();
                return Results.Ok(new { sboNo = h.SBONo, updated, updateBy = who, updateDTime = nowStr });
            }
            catch
            {
                await tx.RollbackAsync();
                db.ChangeTracker.Clear();
                throw;
            }
        });

        // ===== 9. Báo cáo KHSX Tổng hợp Tình trạng hàng hóa (port 1:1 FrmKHSXTongHopTTHangHoa.cs — RptWO_OrderAndSchedule_01_WH_New20181119) =====
        g.MapGet("/reports/khsx-tonghop-tt-hanghoa", async (
            AppDbContext db, ITenantContext t, ClaimsPrincipal user,
            DateTime? tDate, string? groupByList, string? soTypeList,
            string? flagDirect, bool? includeDetails, bool? dataWH) =>
        {
            var directErr = CheckHTCDirect(user, flagDirect);
            if (directErr is not null) return directErr;

            const string SEP = "\u0001";
            var asOf = (tDate ?? DateTime.Today).Date;
            var whitelist = new[]
            {
                "mcs_ModelCode", "mcs_SpecCode", "mcs_SpecDescription",
                "mcc_ColorCode", "mcc_ColorExtCode", "mcc_ColorExtNameVN",
                "mcc_ColorIntCode", "mcc_ColorIntNameVN"
            };
            var picked = (groupByList ?? "mcs_SpecDescription")
                .Split(new[] { ',', ';', '|' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(x => x.ToUpperInvariant())
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            var groupCols = whitelist.Where(c => picked.Contains(c.ToUpperInvariant())).ToList();
            if (groupCols.Count == 0)
                return Results.BadRequest(new { error = "Danh sách cột group-by không hợp lệ.", code = "ErrHTC.RptWO_OrderAndSchedule_01_InvalidGroupByList", whitelist });

            var soTypes = (soTypeList ?? "")
                .Split(new[] { ',', ';', '|' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(x => x.ToUpperInvariant())
                .ToHashSet(StringComparer.OrdinalIgnoreCase);

            var cdodActive = (await db.DeliveryOrderCars
                    .Where(x => x.OrgId == t.OrgId && (x.ConfirmStatus == "A" || x.ConfirmStatus == "F")
                        && x.DeliveryOutDate != null && x.DeliveryOutDate <= asOf)
                    .Select(x => x.CarId ?? x.Vin).ToListAsync())
                .ToHashSet(StringComparer.OrdinalIgnoreCase);

            var specs = await db.CarSpecs.Where(s => s.OrgId == t.OrgId).Select(s => new { s.SpecCode, s.ModelCode, s.SpecDesc }).ToListAsync();
            var specByCode = specs.GroupBy(s => s.SpecCode, StringComparer.OrdinalIgnoreCase).ToDictionary(grp => grp.Key, grp => grp.First(), StringComparer.OrdinalIgnoreCase);
            var colors = await db.MstCarColors.Where(c => c.OrgId == t.OrgId)
                .Select(c => new { c.ModelCode, c.ColorCode, c.ColorExtCode, c.ColorExtNameVN, c.ColorIntCode, c.ColorIntNameVN }).ToListAsync();
            var colorByKey = colors.GroupBy(c => $"{(c.ModelCode ?? "").ToUpperInvariant()}{SEP}{(c.ColorCode ?? "").ToUpperInvariant()}")
                .ToDictionary(grp => grp.Key, grp => grp.First(), StringComparer.OrdinalIgnoreCase);

            string? GKey(string? model, string? spec, string? color)
            {
                specByCode.TryGetValue(spec ?? "", out var sp);
                colorByKey.TryGetValue($"{(model ?? "").ToUpperInvariant()}{SEP}{(color ?? "").ToUpperInvariant()}", out var cl);
                if (sp is null || cl is null) return null;
                var parts = groupCols.Select(c => c switch
                {
                    "mcs_ModelCode" => sp.ModelCode ?? "",
                    "mcs_SpecCode" => sp.SpecCode ?? "",
                    "mcs_SpecDescription" => sp.SpecDesc ?? "",
                    "mcc_ColorCode" => cl.ColorCode ?? "",
                    "mcc_ColorExtCode" => cl.ColorExtCode ?? "",
                    "mcc_ColorExtNameVN" => cl.ColorExtNameVN ?? "",
                    "mcc_ColorIntCode" => cl.ColorIntCode ?? "",
                    "mcc_ColorIntNameVN" => cl.ColorIntNameVN ?? "",
                    _ => ""
                });
                return string.Join(SEP, parts);
            }

            var soHeads = await db.SalesOrders.Where(o => o.OrgId == t.OrgId).Select(o => new { o.Id, o.SoCode, o.Status, o.OrderType }).ToListAsync();
            bool SoTypeOk(string? ty) => soTypes.Count == 0 || soTypes.Contains((ty ?? "").ToUpperInvariant());
            var approvedSoNos = soHeads.Where(o => o.Status == "A2" && SoTypeOk(o.OrderType)).Select(o => o.SoCode).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var soNotApprIds = soHeads.Where(o => (o.Status == "P" || o.Status == "A1") && SoTypeOk(o.OrderType)).Select(o => o.Id).ToHashSet();

            var carsAll = await db.CarVinMasters.Where(c => c.OrgId == t.OrgId && (c.FlagActive == null || c.FlagActive == "1")).AsNoTracking().ToListAsync();
            var carsSoApprove = carsAll.Where(c => c.SOCode != null && approvedSoNos.Contains(c.SOCode)
                && !cdodActive.Contains(c.VIN) && (c.CarId == null || !cdodActive.Contains(c.CarId))).ToList();
            var soCarIds = carsSoApprove.Select(c => c.CarId ?? c.VIN).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

            var payDeposits = (await (from d in db.PmtPaymentDetails
                                      join p in db.PmtPayments on d.PaymentNo equals p.PaymentNo
                                      where d.OrgId == t.OrgId && p.OrgId == t.OrgId
                                         && d.CarId != null && soCarIds.Contains(d.CarId)
                                         && p.PaymentStatus == "F"
                                         && (d.GuaranteeNo == null || d.GuaranteeNo == "")
                                      select new { d.CarId, d.Amount }).ToListAsync())
                .GroupBy(x => x.CarId!, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(grp => grp.Key, grp => grp.Sum(x => x.Amount ?? 0m), StringComparer.OrdinalIgnoreCase);

            var grtGrouped = (await (from d in db.BankGuaranteeDtls
                                     join h in db.BankGuarantees on d.GuaranteeId equals h.Id
                                     where d.OrgId == t.OrgId && h.OrgId == t.OrgId
                                        && d.CarId != null && soCarIds.Contains(d.CarId)
                                        && (d.GuaranteeDetailStatus == "A" || d.GuaranteeDetailStatus == "F")
                                        && (h.Status == "A" || h.Status == "F")
                                     select new { d.CarId, d.GrtValue }).ToListAsync())
                .GroupBy(x => x.CarId!, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(grp => grp.Key, grp => grp.Sum(x => x.GrtValue), StringComparer.OrdinalIgnoreCase);

            var sumSoApprove = new Dictionary<string, (decimal C0, decimal C1, decimal C100, decimal CA)>();
            foreach (var c in carsSoApprove)
            {
                var k = GKey(c.ModelCode, c.SpecCode, c.ColorCode);
                if (k is null) continue;
                var cid = c.CarId ?? c.VIN;
                var completed = payDeposits.GetValueOrDefault(cid) + grtGrouped.GetValueOrDefault(cid);
                var price = c.UnitPriceActual ?? 0m;
                decimal c0 = completed <= 0m ? 1m : 0m;
                decimal c1 = completed > 0m && completed < price ? 1m : 0m;
                decimal c100 = completed >= price ? 1m : 0m;
                sumSoApprove.TryGetValue(k, out var acc);
                sumSoApprove[k] = (acc.C0 + c0, acc.C1 + c1, acc.C100 + c100, acc.CA + 1m);
            }

            var soLines = await db.SalesOrderLines.Where(l => l.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var soNotApproveLines = soLines.Where(l => soNotApprIds.Contains(l.SalesOrderId)).ToList();
            var sumSoNotApprove = new Dictionary<string, decimal>();
            foreach (var l in soNotApproveLines)
            {
                var k = GKey(l.ModelCode, l.SpecCode, l.ColorCode);
                if (k is null) continue;
                sumSoNotApprove[k] = sumSoNotApprove.GetValueOrDefault(k) + l.RequestedQuantity;
            }

            var plByNo = (await db.PackingLists.Where(p => p.OrgId == t.OrgId)
                    .Select(p => new { p.PLNo, p.ShippingDateEnd, p.CreatedAt }).ToListAsync())
                .GroupBy(p => p.PLNo, StringComparer.OrdinalIgnoreCase).ToDictionary(grp => grp.Key, grp => grp.First(), StringComparer.OrdinalIgnoreCase);

            var sumInStock = new Dictionary<string, int>();
            var sumAtPort = new Dictionary<string, int>();
            var sumOnShip = new Dictionary<string, int>();
            var inStockCars = new List<object>();
            var atPortCars = new List<object>();
            var onShipCars = new List<object>();

            foreach (var cv in carsAll)
            {
                if (cdodActive.Contains(cv.VIN) || (cv.CarId != null && cdodActive.Contains(cv.CarId))) continue;
                var k = GKey(cv.ModelCode, cv.SpecCode, cv.ColorCode);
                if (k is null) continue;
                if (cv.CQStartDate.HasValue && cv.CQStartDate.Value.Date <= asOf)
                {
                    sumInStock[k] = sumInStock.GetValueOrDefault(k) + 1;
                    if (includeDetails == true) inStockCars.Add(new { cv.VIN, cv.ModelCode, cv.SpecCode, cv.ColorCode, cv.CQStartDate });
                    continue;
                }
                if (cv.PackingListNo is null || !plByNo.TryGetValue(cv.PackingListNo, out var pl)) continue;
                if (pl.ShippingDateEnd.HasValue && pl.ShippingDateEnd.Value.Date <= asOf)
                {
                    sumAtPort[k] = sumAtPort.GetValueOrDefault(k) + 1;
                    if (includeDetails == true) atPortCars.Add(new { cv.VIN, cv.ModelCode, cv.SpecCode, cv.ColorCode, cv.PackingListNo, pl.ShippingDateEnd });
                }
                else if (pl.CreatedAt.Date <= asOf)
                {
                    // Nguồn active dùng ctpl.CreatedDate (không dùng ShippingDateStart)
                    sumOnShip[k] = sumOnShip.GetValueOrDefault(k) + 1;
                    if (includeDetails == true) onShipCars.Add(new { cv.VIN, cv.ModelCode, cv.SpecCode, cv.ColorCode, cv.PackingListNo, pl.CreatedAt });
                }
            }

            // Lịch SX mới nhất là 1 mốc toàn cục Max(CreatedDate) <= asOf
            await EnsureWoWorkOrderSchemaAsync(db);
            var schedLines = await db.WoScheduleLines.Where(l => l.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var latestCreated = schedLines.Where(l => l.CreatedDate != null && l.CreatedDate.Value.Date <= asOf)
                .Select(l => l.CreatedDate!.Value).DefaultIfEmpty().Max();
            var schedLatest = latestCreated == default ? new List<WoScheduleLine>() : schedLines.Where(l => l.CreatedDate == latestCreated).ToList();

            var haveVin = new Dictionary<string, decimal>(StringComparer.OrdinalIgnoreCase);
            foreach (var cv in carsAll)
            {
                if (cv.PackingListNo is null || !plByNo.TryGetValue(cv.PackingListNo, out var pl)) continue;
                if (pl.CreatedAt.Date > asOf) continue;
                var wk = $"{cv.WorkOrderNo ?? ""}{SEP}{cv.SpecCode ?? ""}{SEP}{cv.ModelCode ?? ""}{SEP}{cv.ColorCode ?? ""}";
                haveVin[wk] = haveVin.GetValueOrDefault(wk) + 1m;
            }

            // #tbl_WO_Done + #tbl_WO_DoneButNotFraming (Biz.HTC.WH.cs:161790-161890)
            var doneWoNos = await ReadDoneWorkOrderNosAsync(db, t.OrgId, asOf);
            var donePiDtls = doneWoNos.Count == 0
                ? new List<OrdPerformanceInvoiceDetail>()
                : await db.OrdPerformanceInvoiceDetails
                    .Where(d => d.OrgId == t.OrgId && d.WorkOrderNo != null && doneWoNos.Contains(d.WorkOrderNo))
                    .AsNoTracking().ToListAsync();
            var doneButNotFraming = donePiDtls
                .GroupBy(d => new
                {
                    WorkOrderNo = d.WorkOrderNo ?? "",
                    SpecCode = d.SpecCode ?? "",
                    ModelCode = d.ModelCode ?? "",
                    ColorCode = d.ColorCode ?? ""
                })
                .Select(grp => new
                {
                    grp.Key.WorkOrderNo,
                    grp.Key.SpecCode,
                    grp.Key.ModelCode,
                    grp.Key.ColorCode,
                    SumQty = grp.Sum(x => x.Quantity ?? 0m)
                })
                .Where(x =>
                {
                    var wk = $"{x.WorkOrderNo}{SEP}{x.SpecCode}{SEP}{x.ModelCode}{SEP}{x.ColorCode}";
                    return x.SumQty != haveVin.GetValueOrDefault(wk);
                })
                .ToList();

            var woCombined = schedLatest
                .Select(l => new
                {
                    l.WorkOrderNo,
                    l.ModelCode,
                    l.SpecCode,
                    l.ColorCode,
                    QtyOrder = (decimal)l.QtyOrder,
                    QtyProduct = (decimal)l.QtyProduct,
                    l.QtyRemainOrder
                })
                .Concat(doneButNotFraming.Select(w => new
                {
                    w.WorkOrderNo,
                    w.ModelCode,
                    w.SpecCode,
                    w.ColorCode,
                    QtyOrder = w.SumQty,
                    QtyProduct = w.SumQty,
                    QtyRemainOrder = 0m
                }))
                .ToList();

            var sumWoSch = new Dictionary<string, decimal[]>();
            foreach (var l in woCombined)
            {
                var k = GKey(l.ModelCode, l.SpecCode, l.ColorCode);
                if (k is null) continue;
                var wk = $"{l.WorkOrderNo}{SEP}{l.SpecCode}{SEP}{l.ModelCode}{SEP}{l.ColorCode}";
                var qtyVin = haveVin.GetValueOrDefault(wk);
                decimal qOrder = l.QtyOrder, qProd = l.QtyProduct, qRemOrd = l.QtyRemainOrder;
                // QtyFraming có thể âm (tín hiệu lệch VIN/WO) — tuyệt đối không kẹp về 0
                var row = new[] { qOrder, qProd, qOrder - qProd, qtyVin, qProd - qtyVin, qOrder - qProd - qRemOrd, qRemOrd };
                if (!sumWoSch.TryGetValue(k, out var acc)) sumWoSch[k] = (decimal[])row.Clone();
                else for (int i = 0; i < row.Length; i++) acc[i] += row[i];
            }

            var frame = sumSoApprove.Keys
                .Union(sumSoNotApprove.Keys).Union(sumInStock.Keys)
                .Union(sumAtPort.Keys).Union(sumOnShip.Keys).Union(sumWoSch.Keys)
                .Distinct().OrderBy(k => k, StringComparer.Ordinal).ToList();

            var items = frame.Select(k =>
            {
                var parts = k.Split((char)1);
                var gDict = new Dictionary<string, string?>();
                for (int i = 0; i < groupCols.Count && i < parts.Length; i++) gDict[groupCols[i]] = parts[i];
                sumWoSch.TryGetValue(k, out var w);
                sumSoApprove.TryGetValue(k, out var sa);
                return new
                {
                    groupBy = gDict,
                    mcs_ModelCode = gDict.GetValueOrDefault("mcs_ModelCode"),
                    mcs_SpecCode = gDict.GetValueOrDefault("mcs_SpecCode"),
                    mcs_SpecDescription = gDict.GetValueOrDefault("mcs_SpecDescription"),
                    mcc_ColorCode = gDict.GetValueOrDefault("mcc_ColorCode"),
                    mcc_ColorExtCode = gDict.GetValueOrDefault("mcc_ColorExtCode"),
                    mcc_ColorExtNameVN = gDict.GetValueOrDefault("mcc_ColorExtNameVN"),
                    mcc_ColorIntCode = gDict.GetValueOrDefault("mcc_ColorIntCode"),
                    mcc_ColorIntNameVN = gDict.GetValueOrDefault("mcc_ColorIntNameVN"),
                    pmpd_DutyCompleted_C0 = sa.C0,
                    pmpd_DutyCompleted_C1 = sa.C1,
                    pmpd_DutyCompleted_C100 = sa.C100,
                    pmpd_DutyCompleted_CA = sa.CA,
                    osod_RequestedQty = sumSoNotApprove.GetValueOrDefault(k),
                    cvInStock_Qty = sumInStock.GetValueOrDefault(k),
                    cvAtPort_Qty = sumAtPort.GetValueOrDefault(k),
                    cvOnShip_Qty = sumOnShip.GetValueOrDefault(k),
                    woschd_QtyOrder = w is null ? 0m : w[0],
                    woschd_QtyProduct = w is null ? 0m : w[1],
                    woschd_QtyRemain = w is null ? 0m : w[2],
                    woschd_QtyVIN = w is null ? 0m : w[3],
                    woschd_QtyFraming = w is null ? 0m : w[4],
                    woschd_QtyPlan = w is null ? 0m : w[5],
                    woschd_QtyRemainOrder = w is null ? 0m : w[6]
                };
            }).ToList();

            var soTypesLookup = await db.SalesOrderTypeMsts.Where(x => x.OrgId == t.OrgId && x.Status == "1")
                .OrderBy(x => x.SOType).Select(x => new { x.SOType, x.SOTypeName }).ToListAsync();

            return Results.Ok(new
            {
                asOfDate = asOf.ToString("yyyy-MM-dd"),
                groupByColumns = groupCols,
                latestScheduleDate = latestCreated == default ? (DateTime?)null : latestCreated,
                dataWH = dataWH ?? true,
                count = items.Count,
                items,
                soTypes = soTypesLookup,
                details = includeDetails == true ? new
                {
                    dtRptDtl_SOApprove = carsSoApprove.Select(c => new { c.CarId, c.VIN, c.SOCode, c.ModelCode, c.SpecCode, c.ColorCode }).ToList(),
                    dtRptDtl_SONotApprove = soNotApproveLines.Select(l => new { l.SalesOrderId, l.ModelCode, l.SpecCode, l.ColorCode, l.RequestedQuantity }).ToList(),
                    dtRptDtl_CVInStock = inStockCars,
                    dtRptDtl_CVAtPort = atPortCars,
                    dtRptDtl_CVOnShip = onShipCars,
                    dtRptDtl_WOSchDtl = woCombined.Select(l => new { l.WorkOrderNo, l.ModelCode, l.SpecCode, l.ColorCode, l.QtyOrder, l.QtyProduct, l.QtyRemainOrder }).ToList()
                } : null
            });
        });
    }

    private static async Task<List<WhDealerCarStatusItem>> BuildDealerCarStatusesAsync(
        AppDbContext db, Guid orgId, DateTime asOf, Dictionary<string, Dealer> validDealers)
    {
        var result = new List<WhDealerCarStatusItem>();
        var validCodes = validDealers.Keys.ToHashSet(StringComparer.OrdinalIgnoreCase);

        var cdodCars = await db.DeliveryOrderCars
            .Where(c => c.OrgId == orgId && (c.ConfirmStatus == "A" || c.ConfirmStatus == "F")
                && c.DeliveryOutDate != null && c.DeliveryOutDate <= asOf)
            .Select(c => new { c.CarId, c.Vin, c.DoId, c.DeliveryOutDate })
            .ToListAsync();
        var cdodKeys = cdodCars.Select(c => c.CarId ?? c.Vin).ToHashSet(StringComparer.OrdinalIgnoreCase);

        // Xe thực tế trong hệ thống
        var cars = await db.CarVinMasters
            .Where(v => v.OrgId == orgId && (v.FlagActive == null || v.FlagActive == "1") && (v.FlagEarlyCancel == null || v.FlagEarlyCancel == "0"))
            .ToListAsync();

        var carByKey = new Dictionary<string, CarVinMaster>(StringComparer.OrdinalIgnoreCase);
        foreach (var v in cars)
        {
            if (!string.IsNullOrWhiteSpace(v.CarId)) carByKey.TryAdd(v.CarId, v);
            if (!string.IsNullOrWhiteSpace(v.VIN)) carByKey.TryAdd(v.VIN, v);
        }

        var deals = await db.DealerDeals.Where(d => d.OrgId == orgId).AsNoTracking().ToListAsync();
        var dealMap = deals.ToDictionary(d => d.Id);
        var dealDtls = await db.DealerDealDetails.Where(dd => dd.OrgId == orgId).ToListAsync();
        var dtlsByCar = dealDtls.GroupBy(d => d.CarId, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(grp => grp.Key, grp => grp.ToList(), StringComparer.OrdinalIgnoreCase);

        var soLines = await (from sol in db.SalesOrderLines
                             join so in db.SalesOrders on sol.SalesOrderId equals so.Id
                             where sol.OrgId == orgId && so.OrgId == orgId
                             select new { so.SoCode, sol.ModelCode, sol.SpecCode, sol.ColorCode, sol.ApprovedDate }).ToListAsync();

        var curMonth = asOf.ToString("yyyy-MM", CultureInfo.InvariantCulture);

        foreach (var v in cars)
        {
            var cid = v.CarId ?? v.VIN;
            var isShipped = cdodKeys.Contains(cid) || cdodKeys.Contains(v.VIN);
            string dc;
            string statusChung;
            if (!isShipped)
            {
                dc = v.DealerCode ?? "";
                if (!validCodes.Contains(dc)) continue;

                if (v.DeliveryStatus == "A") statusChung = "BOChuaXuatKho";
                else if (!string.IsNullOrWhiteSpace(v.MappedVin) || !string.IsNullOrWhiteSpace(v.VIN))
                    statusChung = string.Equals(v.DeliveryStatus, "P", StringComparison.OrdinalIgnoreCase) ? "BODangMapVIN" : "BOChuaXuatKho";
                else
                {
                    var sol = soLines.FirstOrDefault(l => string.Equals(l.SoCode, v.SOCode, StringComparison.OrdinalIgnoreCase)
                        && string.Equals(l.ModelCode, v.ModelCode, StringComparison.OrdinalIgnoreCase));
                    var ym = (sol?.ApprovedDate ?? asOf).ToString("yyyy-MM", CultureInfo.InvariantCulture);
                    statusChung = string.CompareOrdinal(ym, curMonth) < 0 ? "BOKhongVINQuaKhu"
                        : string.CompareOrdinal(ym, curMonth) == 0 ? "BOKhongVINHienTai" : "BOKhongVINTuongLai";
                }
            }
            else
            {
                if (!dtlsByCar.TryGetValue(cid, out var dList) && !string.Equals(cid, v.VIN, StringComparison.OrdinalIgnoreCase))
                    dtlsByCar.TryGetValue(v.VIN, out dList);

                var orderedDtls = dList?.OrderByDescending(x => x.Id).ToList();
                // Nếu xe đã giao bán lẻ tới khách cuối (DealerCodeBuyer rỗng & DeliveryDate <= asOf) -> loại khỏi báo cáo (SELLCUSTOMER)
                var hasRetailSold = orderedDtls?.Any(dd =>
                    dealMap.TryGetValue(dd.DealId, out var dHdr)
                    && string.IsNullOrEmpty(dHdr.DealerCodeBuyer)
                    && dd.DeliveryDate is not null
                    && dd.DeliveryDate.Value.Date <= asOf) ?? false;
                if (hasRetailSold) continue;

                // Quy chủ xe theo DLSDDealerCodeOwner (dl.DealerCodeBuyer) của giao dịch sở hữu hiện hành
                DealerDealDetail? ownerDtl = null;
                DealerDeal? ownerDeal = null;
                if (orderedDtls is not null)
                {
                    foreach (var dd in orderedDtls)
                    {
                        if (!dealMap.TryGetValue(dd.DealId, out var dHdr)) continue;
                        if (string.IsNullOrEmpty(dHdr.DealerCodeBuyer)) continue;
                        if (dHdr.FlagInitDeal == "1" || (dd.DeliveryDate is not null && dd.DeliveryDate.Value.Date <= asOf))
                        {
                            ownerDtl = dd;
                            ownerDeal = dHdr;
                            break;
                        }
                    }
                }

                if (ownerDtl is not null && ownerDeal is not null)
                {
                    dc = ownerDeal.DealerCodeBuyer!;
                    if (ownerDeal.FlagInitDeal == "1")
                        statusChung = (ownerDtl.DeliveryDate is not null && ownerDtl.DeliveryDate.Value.Date <= asOf) ? "INSTOCK" : "ONWAY";
                    else
                        statusChung = "BUYDEALER";
                }
                else
                {
                    dc = v.DealerCode ?? "";
                    statusChung = "ONWAY";
                }

                if (!validCodes.Contains(dc)) continue;
            }

            result.Add(new WhDealerCarStatusItem(
                cid, v.VIN, dc, v.ModelCode ?? "", v.ActualSpec ?? v.SpecCode ?? "", v.ColorCode ?? "",
                v.UnitPriceActual ?? 0m, false, statusChung));
        }

        // Gen CarID ảo cho hợp đồng đại lý (CARID.{DlrContractNo}.{00000}) = TotalQty - TotalQtyCancel - TotalQtyDeal
        var contracts = (await db.DlrContracts
                .Where(c => c.OrgId == orgId && c.Status != "C" && c.SalesType != "F6" && c.SalesType != "F7" && c.CreatedDate <= asOf.AddDays(1).AddTicks(-1))
                .AsNoTracking().ToListAsync())
            .Where(c => validCodes.Contains(c.DealerCode)).ToList();
        var ctrIds = contracts.Select(c => c.Id).ToHashSet();
        var ctrNos = contracts.Select(c => c.DlrContractNo).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var ctrDtls = (await db.DlrContractDetails.Where(d => d.OrgId == orgId && d.Qty > 0).ToListAsync())
            .Where(d => ctrIds.Contains(d.ContractId) || (d.DlrContractNo != null && ctrNos.Contains(d.DlrContractNo))).ToList();
        var ctrNoById = contracts.ToDictionary(c => c.Id, c => c.DlrContractNo);

        var approvedCancels = (await db.DlrContractCancels
                .Where(cc => cc.OrgId == orgId && cc.ContractCancelStatus == "A" && (cc.ApprovedDate == null || cc.ApprovedDate <= asOf.AddDays(1).AddTicks(-1)))
                .Select(cc => cc.ContractCNo)
                .ToListAsync())
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var cancelQtyMap = (await db.DlrContractCancelDtls
                .Where(cd => cd.OrgId == orgId && approvedCancels.Contains(cd.ContractCNo) && ctrNos.Contains(cd.DlrContractNo))
                .ToListAsync())
            .GroupBy(cd => $"{cd.DlrContractNo.ToUpperInvariant()}|{(cd.SpecCode ?? "").ToUpperInvariant()}|{(cd.ModelCode ?? "").ToUpperInvariant()}|{(cd.ColorCode ?? "").ToUpperInvariant()}")
            .ToDictionary(grp => grp.Key, grp => grp.Sum(x => x.Qty ?? 0m), StringComparer.OrdinalIgnoreCase);

        var ctrDealIds = deals
            .Where(dd => !string.IsNullOrWhiteSpace(dd.DlrContractNo) && ctrNos.Contains(dd.DlrContractNo) && dd.CreatedDate.Date <= asOf)
            .ToDictionary(dd => dd.Id, dd => dd.DlrContractNo!);
        var ctrDealQtyMap = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var ddd in dealDtls)
        {
            if (!ctrDealIds.TryGetValue(ddd.DealId, out var cNo)) continue;
            if (!carByKey.TryGetValue(ddd.CarId, out var cv)) continue;
            var k = $"{cNo.ToUpperInvariant()}|{(cv.ActualSpec ?? cv.SpecCode ?? "").ToUpperInvariant()}|{(cv.ModelCode ?? "").ToUpperInvariant()}|{(cv.ColorCode ?? "").ToUpperInvariant()}";
            ctrDealQtyMap[k] = ctrDealQtyMap.GetValueOrDefault(k) + 1;
        }

        foreach (var c in contracts)
        {
            var dtls = ctrDtls
                .Where(x => x.ContractId == c.Id || string.Equals(x.DlrContractNo, c.DlrContractNo, StringComparison.OrdinalIgnoreCase))
                .GroupBy(x => new { SpecCode = x.SpecCode ?? "", ModelCode = x.ModelCode ?? "", ColorCode = x.ColorCode ?? "" });
            int nScan = 0;
            foreach (var grp in dtls)
            {
                var cNo = !string.IsNullOrWhiteSpace(grp.First().DlrContractNo) ? grp.First().DlrContractNo! : (ctrNoById.TryGetValue(c.Id, out var cn) ? cn : c.DlrContractNo);
                var k = $"{cNo.ToUpperInvariant()}|{grp.Key.SpecCode.ToUpperInvariant()}|{grp.Key.ModelCode.ToUpperInvariant()}|{grp.Key.ColorCode.ToUpperInvariant()}";
                var totalQty = (decimal)grp.Sum(x => x.Qty);
                var qtyCancel = cancelQtyMap.GetValueOrDefault(k);
                var qtyDeal = (decimal)ctrDealQtyMap.GetValueOrDefault(k);
                int qtyRemain = (int)Math.Max(0m, totalQty - qtyCancel - qtyDeal);
                var first = grp.First();
                for (int i = 0; i < qtyRemain; i++)
                {
                    nScan++;
                    var virtId = $"CARID.{c.DlrContractNo}.{nScan:D5}";
                    result.Add(new WhDealerCarStatusItem(
                        virtId, virtId, c.DealerCode, grp.Key.ModelCode, grp.Key.SpecCode, grp.Key.ColorCode,
                        first.UnitPrice ?? first.Price, true, "DlrContractNoDeal"));
                }
            }
        }

        // Gen CarID ảo cho đơn hàng gốc chưa duyệt hết (CARID.{SORCode}.{00000}) = RequestedQuantity - ApprovedQuantity
        var soRoots = (await db.Dms40SoRoots.Where(r => r.OrgId == orgId && r.Status != "F" && r.Status != "C").AsNoTracking().ToListAsync())
            .Where(r => validCodes.Contains(r.DealerCode)).ToList();
        var rootIds = soRoots.Select(r => r.Id).ToHashSet();
        var rootDtls = (await db.Dms40SoRootDetails.Where(d => d.OrgId == orgId && d.RequestedQuantity > 0).ToListAsync())
            .Where(d => rootIds.Contains(d.SoRootId)).ToList();

        var sorCodes = soRoots.Select(r => r.SORCode).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var genSoToSor = soRoots.Where(r => !string.IsNullOrWhiteSpace(r.GeneratedSoCode))
            .GroupBy(r => r.GeneratedSoCode!, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(grp => grp.Key, grp => grp.First().SORCode, StringComparer.OrdinalIgnoreCase);
        var linkedSos = await db.SalesOrders
            .Where(o => o.OrgId == orgId && ((o.SORCode != null && sorCodes.Contains(o.SORCode)) || genSoToSor.Keys.Contains(o.SoCode)))
            .Select(o => new { o.Id, o.SoCode, o.SORCode })
            .ToListAsync();
        var soIdToSor = new Dictionary<long, string>();
        foreach (var o in linkedSos)
        {
            var sor = !string.IsNullOrWhiteSpace(o.SORCode) ? o.SORCode! : (genSoToSor.TryGetValue(o.SoCode, out var mapped) ? mapped : "");
            if (!string.IsNullOrEmpty(sor)) soIdToSor[o.Id] = sor;
        }
        var soApprQtyMap = new Dictionary<string, decimal>(StringComparer.OrdinalIgnoreCase);
        if (soIdToSor.Count > 0)
        {
            var linkedIds = soIdToSor.Keys.ToList();
            var apprLines = await db.SalesOrderLines
                .Where(l => l.OrgId == orgId && linkedIds.Contains(l.SalesOrderId))
                .Select(l => new { l.SalesOrderId, l.SpecCode, l.ModelCode, l.ColorCode, l.ApprovedQuantity })
                .ToListAsync();
            foreach (var l in apprLines)
            {
                if (!soIdToSor.TryGetValue(l.SalesOrderId, out var sor)) continue;
                var k = $"{sor.ToUpperInvariant()}|{(l.SpecCode ?? "").ToUpperInvariant()}|{(l.ModelCode ?? "").ToUpperInvariant()}|{(l.ColorCode ?? "").ToUpperInvariant()}";
                soApprQtyMap[k] = soApprQtyMap.GetValueOrDefault(k) + (l.ApprovedQuantity ?? 0);
            }
        }

        foreach (var r in soRoots)
        {
            var dtls = rootDtls
                .Where(x => x.SoRootId == r.Id)
                .GroupBy(x => new { SpecCode = x.SpecCode ?? "", ModelCode = x.ModelCode ?? "", ColorCode = x.ColorCode ?? "" });
            int nScan = 0;
            foreach (var grp in dtls)
            {
                var k = $"{r.SORCode.ToUpperInvariant()}|{grp.Key.SpecCode.ToUpperInvariant()}|{grp.Key.ModelCode.ToUpperInvariant()}|{grp.Key.ColorCode.ToUpperInvariant()}";
                var qtyRequest = grp.Sum(x => x.RequestedQuantity);
                var qtyAppr = soApprQtyMap.GetValueOrDefault(k);
                int qtyRemain = (int)Math.Max(0m, qtyRequest - qtyAppr);
                var unitPrice = grp.First().UnitPriceInit;
                for (int i = 0; i < qtyRemain; i++)
                {
                    nScan++;
                    var virtId = $"CARID.{r.SORCode}.{nScan:D5}";
                    result.Add(new WhDealerCarStatusItem(
                        virtId, virtId, r.DealerCode, grp.Key.ModelCode, grp.Key.SpecCode, grp.Key.ColorCode,
                        unitPrice, true, "OrderNotAppr"));
                }
            }
        }

        return result;
    }

    private static string TranslateStatusChung(string code) => code switch
    {
        "SELLCUSTOMER" => "Đã Bán Lẻ",
        "SELLDEALER" => "Đã Bán Ngang",
        "INSTOCK" => "Tại Kho",
        "ONWAY" => "Đang Trên Đường",
        "BUYDEALER" => "Tồn Mua Ngang",
        "UNKNOWN" => "Ngoại lệ",
        "BOChuaXuatKho" => "BO Xe Đã LXX Chưa Xuất Kho",
        "BODangMapVIN" => "BO Xe Đang MAPVIN",
        "BOKhongVINQuaKhu" => "BO tháng N- (Không Vin)",
        "BOKhongVINHienTai" => "BO tháng N (Không Vin)",
        "BOKhongVINTuongLai" => "BO Tháng N + (Không Vin)",
        "OrderNotAppr" => "Đơn hàng chưa xác nhận A2",
        "DlrContractNoDeal" => "HĐ bán lẻ chưa giao xe",
        "EstimateDeliveryPlan" => "Dự kiến giao xe",
        _ => code
    };

    private static async Task EnsureWoWorkOrderSchemaAsync(AppDbContext db)
    {
        await db.Database.ExecuteSqlRawAsync(
            """
            CREATE TABLE IF NOT EXISTS "WO_WorkOrder" (
                "OrgId" TEXT NOT NULL,
                "WorkOrderNo" TEXT NOT NULL,
                "ScheduleEndDate" TEXT NULL,
                "CreatedDate" TEXT NULL,
                "CreatedBy" TEXT NULL,
                "LogLUDateTime" TEXT NULL,
                "LogLUBy" TEXT NULL,
                PRIMARY KEY ("OrgId", "WorkOrderNo")
            );
            """);
    }

    private static async Task<HashSet<string>> ReadDoneWorkOrderNosAsync(AppDbContext db, Guid orgId, DateTime asOf)
    {
        var list = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        await db.Database.OpenConnectionAsync();
        await using var cmd = db.Database.GetDbConnection().CreateCommand();
        cmd.CommandText = """SELECT "WorkOrderNo", "ScheduleEndDate" FROM "WO_WorkOrder" WHERE "OrgId" = @orgId""";
        var p = cmd.CreateParameter();
        p.ParameterName = "@orgId";
        p.Value = orgId.ToString();
        cmd.Parameters.Add(p);

        await using var r = await cmd.ExecuteReaderAsync();
        while (await r.ReadAsync())
        {
            var wo = Convert.ToString(r["WorkOrderNo"]);
            var rawEnd = r["ScheduleEndDate"] is DBNull ? null : Convert.ToString(r["ScheduleEndDate"]);
            if (!string.IsNullOrWhiteSpace(wo) && !string.IsNullOrWhiteSpace(rawEnd)
                && DateTime.TryParse(rawEnd, CultureInfo.InvariantCulture, DateTimeStyles.None, out var endDt)
                && endDt.Date <= asOf)
            {
                list.Add(wo);
            }
        }
        return list;
    }

    private static async Task EnsureSalesBalanceOrderSchemaAsync(AppDbContext db, Guid orgId)
    {
        await db.Database.ExecuteSqlRawAsync(
            """
            CREATE TABLE IF NOT EXISTS "Rpt_SalesBalanceOrder" (
                "OrgId" TEXT NOT NULL,
                "SBONo" TEXT NOT NULL,
                "FlagIsMonth" TEXT NOT NULL,
                "PeriodDate" TEXT NOT NULL,
                "CreatedDate" TEXT NOT NULL,
                "CreatedBy" TEXT NULL,
                "UpdateDTime" TEXT NULL,
                "UpdateBy" TEXT NULL,
                "LogLUDateTime" TEXT NULL,
                "LogLUBy" TEXT NULL,
                PRIMARY KEY ("OrgId", "SBONo")
            );
            """);

        await db.Database.ExecuteSqlRawAsync(
            """
            CREATE TABLE IF NOT EXISTS "Rpt_SalesBalanceOrderDtl" (
                "OrgId" TEXT NOT NULL,
                "SBONo" TEXT NOT NULL,
                "ModelCode" TEXT NOT NULL,
                "SpecCode" TEXT NOT NULL,
                "YAG_T01" REAL NOT NULL DEFAULT 0, "YAG_T02" REAL NOT NULL DEFAULT 0, "YAG_T03" REAL NOT NULL DEFAULT 0, "YAG_T04" REAL NOT NULL DEFAULT 0,
                "YAG_T05" REAL NOT NULL DEFAULT 0, "YAG_T06" REAL NOT NULL DEFAULT 0, "YAG_T07" REAL NOT NULL DEFAULT 0, "YAG_T08" REAL NOT NULL DEFAULT 0,
                "YAG_T09" REAL NOT NULL DEFAULT 0, "YAG_T10" REAL NOT NULL DEFAULT 0, "YAG_T11" REAL NOT NULL DEFAULT 0, "YAG_T12" REAL NOT NULL DEFAULT 0,
                "YN_T01" REAL NOT NULL DEFAULT 0, "YN_T02" REAL NOT NULL DEFAULT 0, "YN_T03" REAL NOT NULL DEFAULT 0, "YN_T04" REAL NOT NULL DEFAULT 0,
                "YN_T05" REAL NOT NULL DEFAULT 0, "YN_T06" REAL NOT NULL DEFAULT 0, "YN_T07" REAL NOT NULL DEFAULT 0, "YN_T08" REAL NOT NULL DEFAULT 0,
                "YN_T09" REAL NOT NULL DEFAULT 0, "YN_T10" REAL NOT NULL DEFAULT 0, "YN_T11" REAL NOT NULL DEFAULT 0, "YN_T12" REAL NOT NULL DEFAULT 0,
                "Total_VinForYearNow" REAL NOT NULL DEFAULT 0,
                "Total_VinForYearAgo" REAL NOT NULL DEFAULT 0,
                "QtyBlance_HTC" REAL NOT NULL DEFAULT 0,
                "QtyBlance_HTMV" REAL NOT NULL DEFAULT 0,
                "QtyBalance_DL" REAL NOT NULL DEFAULT 0,
                "TonCuoiChuaGiao" REAL NOT NULL DEFAULT 0,
                "PHATSINHTRONGKY" REAL NOT NULL DEFAULT 0,
                "PHATSINHCUNGKY" REAL NOT NULL DEFAULT 0,
                "Avg_Sales12M" REAL NOT NULL DEFAULT 0,
                "Max_Sales12M" REAL NOT NULL DEFAULT 0,
                "Min_Sales12M" REAL NOT NULL DEFAULT 0,
                "Sum_Sales12M" REAL NOT NULL DEFAULT 0,
                "Qty_BOBalance" REAL NOT NULL DEFAULT 0,
                "Total_SpecOrder" REAL NOT NULL DEFAULT 0,
                "QTYPLAN_Now" REAL NOT NULL DEFAULT 0,
                "QTYPLAN_Next" REAL NOT NULL DEFAULT 0,
                "QtyLXX_HTC" REAL NOT NULL DEFAULT 0,
                "Total_LXXActual" REAL NOT NULL DEFAULT 0,
                "Total_QtyMN" REAL NOT NULL DEFAULT 0,
                "Total_QtyMAG" REAL NOT NULL DEFAULT 0,
                "QtyForecastingAI" REAL NOT NULL DEFAULT 0,
                "QtySold" REAL NOT NULL DEFAULT 0,
                "QtySalesTarget" REAL NOT NULL DEFAULT 0,
                "QtyTargetWholesale" REAL NOT NULL DEFAULT 0,
                "QtyExpectedConfirm" REAL NOT NULL DEFAULT 0,
                "QtyExceptedPrm" REAL NOT NULL DEFAULT 0,
                "QtyPrmAppr" REAL NOT NULL DEFAULT 0,
                "QtyExceptedCP" REAL NOT NULL DEFAULT 0,
                "QtyFGInvFOut" REAL NOT NULL DEFAULT 0,
                "QtyOrderDelivered" REAL NOT NULL DEFAULT 0,
                "QtyExceptedWholeSales" REAL NOT NULL DEFAULT 0,
                "LogLUDateTime" TEXT NULL,
                "LogLUBy" TEXT NULL,
                PRIMARY KEY ("OrgId", "SBONo", "SpecCode")
            );
            """);

        var existing = await ReadSalesBalanceOrderHeadersAsync(db, orgId);
        if (existing.Count > 0) return;

        var sampleSpecs = await db.CarSpecs
            .Where(s => s.OrgId == orgId && s.FlagActive == "1" && s.ModelCode != null && s.ModelCode != "")
            .OrderBy(s => s.ModelCode).ThenBy(s => s.SpecCode)
            .Take(3)
            .Select(s => new { ModelCode = s.ModelCode!, s.SpecCode })
            .ToListAsync();

        if (sampleSpecs.Count == 0)
            sampleSpecs.Add(new { ModelCode = "ACCENT", SpecCode = "ACC-AT" });

        var now = DateTime.Now;
        var monthPeriod = new DateTime(now.Year, now.Month, 1).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var weekPeriod = now.Date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var created = now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);

        var sboMonth = $"SBO.{now:yyyyMM}.M01";
        var sboWeek = $"SBO.{now:yyyyMM}.W01";

        await db.Database.ExecuteSqlRawAsync(
            """
            INSERT INTO "Rpt_SalesBalanceOrder" ("OrgId", "SBONo", "FlagIsMonth", "PeriodDate", "CreatedDate", "CreatedBy", "LogLUDateTime", "LogLUBy")
            VALUES ({0}, {1}, '1', {2}, {3}, 'system', {3}, 'system'),
                   ({0}, {4}, '0', {5}, {3}, 'system', {3}, 'system');
            """,
            orgId.ToString(), sboMonth, monthPeriod, created, sboWeek, weekPeriod);

        foreach (var (sbo, fim) in new[] { (sboMonth, "1"), (sboWeek, "0") })
        {
            foreach (var sp in sampleSpecs)
            {
                await db.Database.ExecuteSqlRawAsync(
                    """
                    INSERT INTO "Rpt_SalesBalanceOrderDtl" (
                        "OrgId", "SBONo", "ModelCode", "SpecCode",
                        "YAG_T01","YAG_T02","YAG_T03","YAG_T04","YAG_T05","YAG_T06","YAG_T07","YAG_T08","YAG_T09","YAG_T10","YAG_T11","YAG_T12",
                        "YN_T01","YN_T02","YN_T03","YN_T04","YN_T05","YN_T06","YN_T07","YN_T08","YN_T09","YN_T10","YN_T11","YN_T12",
                        "Total_VinForYearNow","Total_VinForYearAgo",
                        "QtyBlance_HTC","QtyBlance_HTMV","QtyBalance_DL","TonCuoiChuaGiao","PHATSINHTRONGKY","PHATSINHCUNGKY",
                        "Avg_Sales12M","Max_Sales12M","Min_Sales12M","Sum_Sales12M",
                        "Qty_BOBalance","Total_SpecOrder","QTYPLAN_Now","QTYPLAN_Next","QtyLXX_HTC","Total_LXXActual",
                        "Total_QtyMN","Total_QtyMAG","QtyForecastingAI","QtySold","QtySalesTarget","QtyTargetWholesale",
                        "QtyExpectedConfirm","QtyExceptedPrm","QtyPrmAppr","QtyExceptedCP","QtyFGInvFOut","QtyOrderDelivered","QtyExceptedWholeSales",
                        "LogLUDateTime","LogLUBy"
                    ) VALUES (
                        {0}, {1}, {2}, {3},
                        10,12,14,11,15,13,12,16,18,17,19,20,
                        15,14,18,16,20,19,21,22,20,23,24,25,
                        237,177,
                        25,8,18,12,30,24,
                        18,25,10,216,
                        6,9,14,20,5,5,
                        22,18,24,14,30,28,
                        4,10,8,240,12,10,10,
                        {4}, 'system'
                    );
                    """,
                    orgId.ToString(), sbo, sp.ModelCode, sp.SpecCode, created);
            }
        }
    }

    private static async Task<List<WhSboHeaderRow>> ReadSalesBalanceOrderHeadersAsync(AppDbContext db, Guid orgId)
    {
        var list = new List<WhSboHeaderRow>();
        await db.Database.OpenConnectionAsync();
        await using var cmd = db.Database.GetDbConnection().CreateCommand();
        cmd.CommandText = """SELECT "SBONo", "FlagIsMonth", "PeriodDate", "CreatedDate", "CreatedBy", "UpdateDTime", "UpdateBy" FROM "Rpt_SalesBalanceOrder" WHERE "OrgId" = @orgId""";
        var p = cmd.CreateParameter();
        p.ParameterName = "@orgId";
        p.Value = orgId.ToString();
        cmd.Parameters.Add(p);

        await using var r = await cmd.ExecuteReaderAsync();
        while (await r.ReadAsync())
        {
            DateTime.TryParse(Convert.ToString(r["PeriodDate"]), CultureInfo.InvariantCulture, DateTimeStyles.None, out var pd);
            DateTime.TryParse(Convert.ToString(r["CreatedDate"]), CultureInfo.InvariantCulture, DateTimeStyles.None, out var cd);
            list.Add(new WhSboHeaderRow(
                Convert.ToString(r["SBONo"]) ?? "",
                Convert.ToString(r["FlagIsMonth"]) ?? "1",
                pd == default ? DateTime.Today : pd,
                cd == default ? DateTime.Now : cd,
                r["CreatedBy"] as string,
                r["UpdateDTime"] as string,
                r["UpdateBy"] as string));
        }
        return list;
    }

    private static async Task<List<WhSboRawDtlRow>> ReadSalesBalanceOrderDtlsAsync(AppDbContext db, Guid orgId, string sboNo)
    {
        var list = new List<WhSboRawDtlRow>();
        await db.Database.OpenConnectionAsync();
        await using var cmd = db.Database.GetDbConnection().CreateCommand();
        cmd.CommandText = """SELECT * FROM "Rpt_SalesBalanceOrderDtl" WHERE "OrgId" = @orgId AND "SBONo" = @sboNo ORDER BY "ModelCode", "SpecCode" """;
        var p1 = cmd.CreateParameter(); p1.ParameterName = "@orgId"; p1.Value = orgId.ToString(); cmd.Parameters.Add(p1);
        var p2 = cmd.CreateParameter(); p2.ParameterName = "@sboNo"; p2.Value = sboNo; cmd.Parameters.Add(p2);

        static double D(DbDataReader r, string col) => r[col] is DBNull ? 0d : Convert.ToDouble(r[col], CultureInfo.InvariantCulture);

        await using var r = await cmd.ExecuteReaderAsync();
        while (await r.ReadAsync())
        {
            var yag = Enumerable.Range(1, 12).Select(i => D(r, $"YAG_T{i:D2}")).ToArray();
            var yn = Enumerable.Range(1, 12).Select(i => D(r, $"YN_T{i:D2}")).ToArray();
            list.Add(new WhSboRawDtlRow(
                Convert.ToString(r["SBONo"]) ?? "",
                Convert.ToString(r["ModelCode"]) ?? "",
                Convert.ToString(r["SpecCode"]) ?? "",
                yag, yn,
                D(r, "Total_VinForYearNow"), D(r, "Total_VinForYearAgo"),
                D(r, "QtyBlance_HTC"), D(r, "QtyBlance_HTMV"), D(r, "QtyBalance_DL"),
                D(r, "TonCuoiChuaGiao"), D(r, "PHATSINHTRONGKY"), D(r, "PHATSINHCUNGKY"),
                D(r, "Avg_Sales12M"), D(r, "Max_Sales12M"), D(r, "Min_Sales12M"), D(r, "Sum_Sales12M"),
                D(r, "Qty_BOBalance"), D(r, "Total_SpecOrder"), D(r, "QTYPLAN_Now"), D(r, "QTYPLAN_Next"),
                D(r, "QtyLXX_HTC"), D(r, "Total_LXXActual"), D(r, "Total_QtyMN"), D(r, "Total_QtyMAG"),
                D(r, "QtyForecastingAI"), D(r, "QtySold"), D(r, "QtySalesTarget"), D(r, "QtyTargetWholesale"),
                D(r, "QtyExpectedConfirm"), D(r, "QtyExceptedPrm"), D(r, "QtyPrmAppr"), D(r, "QtyExceptedCP"),
                D(r, "QtyFGInvFOut"), D(r, "QtyOrderDelivered"), D(r, "QtyExceptedWholeSales")));
        }
        return list;
    }

    private static List<WhSboCalculatedSpecRow> BuildSboSpecRows(
        WhSboHeaderRow h, List<WhSboRawDtlRow> raw, Dictionary<string, string> specs)
    {
        var isMonth = h.FlagIsMonth == "1";
        var pd = h.PeriodDate;
        var daysInMonth = DateTime.DaysInMonth(pd.Year, pd.Month);
        var dayMinus1 = pd.Day - 1;
        var prevMonthIdx = pd.Month; // 1..12

        // Tính trước giá trị trung gian theo từng dòng spec
        var pre = raw.Select(r =>
        {
            var qtyHtcHtmv = r.QtyBlance_HTC + r.QtyBlance_HTMV;
            var qtyHtcHtmvDl = qtyHtcHtmv + r.QtyBalance_DL;
            var totalBalAvg = r.Avg_Sales12M == 0 ? qtyHtcHtmvDl : qtyHtcHtmvDl / r.Avg_Sales12M;
            var totalPg = qtyHtcHtmvDl + r.QTYPLAN_Now;
            var totalPgAvg = r.Avg_Sales12M == 0 ? totalPg : totalPg / r.Avg_Sales12M;
            var contractGrowth = r.PHATSINHCUNGKY == 0 ? 0 : (r.PHATSINHTRONGKY / r.PHATSINHCUNGKY) - 1;
            var salesGrowth = r.Total_QtyMAG == 0 ? 0 : (r.Total_QtyMN / r.Total_QtyMAG) - 1;
            var progContract = isMonth ? r.PHATSINHTRONGKY : (dayMinus1 <= 0 ? 0 : Math.Round((r.PHATSINHTRONGKY / dayMinus1) * daysInMonth, 2));
            var progSales = isMonth ? r.Total_QtyMN : (dayMinus1 <= 0 ? 0 : Math.Round((r.Total_QtyMN / dayMinus1) * daysInMonth, 2));
            var soldBalCtr = r.TonCuoiChuaGiao + r.Total_QtyMN;
            var totalBalDl = isMonth
                ? r.QtyBalance_DL + r.QtySalesTarget + r.QtyTargetWholesale
                : r.QtyBalance_DL + (r.QtyTargetWholesale - r.Total_LXXActual) - (r.QtySalesTarget - r.QtySold);
            var totalBalHtc = isMonth
                ? qtyHtcHtmv + r.QTYPLAN_Now - r.QtyTargetWholesale
                : qtyHtcHtmv + r.QTYPLAN_Now - (r.QtyTargetWholesale - r.Total_LXXActual);
            var totalBalAll = totalBalDl + totalBalHtc;
            var balAllAvg = r.Avg_Sales12M == 0 ? totalBalAll : totalBalAll / r.Avg_Sales12M;
            var balAfterExpOrd = qtyHtcHtmv + r.QTYPLAN_Now - r.Qty_BOBalance;
            var balExcepted = balAfterExpOrd - r.Total_SpecOrder;
            var balHtcNext = balExcepted + r.QTYPLAN_Next;
            var salesMonthAgo = isMonth
                ? r.Total_QtyMN
                : prevMonthIdx == 1 ? r.YAG[11] : r.YN[prevMonthIdx - 2];

            return (r, qtyHtcHtmv, qtyHtcHtmvDl, totalBalAvg, totalPg, totalPgAvg, contractGrowth, salesGrowth,
                progContract, progSales, soldBalCtr, totalBalDl, totalBalHtc, totalBalAll, balAllAvg,
                balAfterExpOrd, balExcepted, balHtcNext, salesMonthAgo);
        }).ToList();

        var sboSum12 = pre.Sum(p => p.r.Sum_Sales12M);
        var sboSalesAgo = pre.Sum(p => p.salesMonthAgo);
        var modelTotals = pre.GroupBy(x => x.r.ModelCode, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(grp => grp.Key, grp =>
            {
                var mSum12 = grp.Sum(x => x.r.Sum_Sales12M);
                var mSalesAgo = grp.Sum(x => x.salesMonthAgo);
                // DistributionTarget cấp Model = SalesRate_Model * 5300 (CommonSQLQuery.cs:1687,1830)
                var mSalesRate = (sboSum12 != 0 && sboSalesAgo != 0)
                    ? Math.Round((mSum12 / sboSum12) * 0.4 + (mSalesAgo / sboSalesAgo) * 0.6, 4)
                    : 0d;
                return new
                {
                    QtyBalanceHTC_HTMV_DL = grp.Sum(x => x.qtyHtcHtmvDl),
                    Sum_Sales12M = mSum12,
                    SalesMonthAgo = mSalesAgo,
                    TotalPG = grp.Sum(x => x.totalPg),
                    DistributionTarget = mSalesRate * 5300d
                };
            }, StringComparer.OrdinalIgnoreCase);

        return pre.Select(x =>
        {
            modelTotals.TryGetValue(x.r.ModelCode, out var f);
            var balRate = (f?.QtyBalanceHTC_HTMV_DL ?? 0) == 0 ? x.qtyHtcHtmvDl : Math.Round(x.qtyHtcHtmvDl / f!.QtyBalanceHTC_HTMV_DL, 4);
            var sr11 = (f?.Sum_Sales12M ?? 0) == 0 ? x.r.Sum_Sales12M : Math.Round(x.r.Sum_Sales12M / f!.Sum_Sales12M, 4);
            var sr1 = (f?.SalesMonthAgo ?? 0) == 0 ? x.salesMonthAgo : Math.Round(x.salesMonthAgo / f!.SalesMonthAgo, 4);
            var sr = (f is not null && f.Sum_Sales12M != 0 && f.SalesMonthAgo != 0) ? Math.Round(sr11 * 0.4 + sr1 * 0.6, 4) : 0d;
            var pr = (f?.TotalPG ?? 0) == 0 ? x.totalPg : Math.Round(x.totalPg / f!.TotalPG, 4);
            var distTarget = sr * (f?.DistributionTarget ?? 0d);
            specs.TryGetValue(x.r.SpecCode, out var specDesc);

            return new WhSboCalculatedSpecRow(
                x.r.SBONo, x.r.ModelCode, x.r.SpecCode, specDesc ?? x.r.SpecCode,
                x.r.YAG, x.r.YN, x.r.Total_VinForYearNow, x.r.Total_VinForYearAgo,
                x.r.QtyBlance_HTC, x.r.QtyBlance_HTMV, x.qtyHtcHtmv, x.r.QtyBalance_DL, x.qtyHtcHtmvDl,
                balRate, Math.Round(x.totalBalAvg, 2), x.r.QTYPLAN_Now, x.totalPg, pr, Math.Round(x.totalPgAvg, 2),
                x.r.TonCuoiChuaGiao, x.r.PHATSINHTRONGKY, x.r.PHATSINHCUNGKY, Math.Round(x.contractGrowth, 4),
                x.r.Total_QtyMN, x.r.Total_QtyMAG, Math.Round(x.salesGrowth, 4),
                x.progContract, x.progSales, x.soldBalCtr,
                x.r.Min_Sales12M, x.r.Avg_Sales12M, x.r.Max_Sales12M, x.r.Sum_Sales12M,
                Math.Round(distTarget, 2), sr, x.r.QtyForecastingAI, x.r.QtySalesTarget, x.r.QtySold,
                x.totalBalDl, x.totalBalHtc, x.totalBalAll, Math.Round(x.balAllAvg, 2),
                x.r.Qty_BOBalance, x.balAfterExpOrd, x.r.Total_SpecOrder, x.r.QtyExpectedConfirm,
                x.balExcepted, x.r.QTYPLAN_Next, x.balHtcNext, x.r.QtyFGInvFOut,
                x.r.QtyOrderDelivered, x.r.QtyExceptedWholeSales, x.r.QtyTargetWholesale,
                x.r.Total_LXXActual, x.r.QtyExceptedPrm, x.r.QtyPrmAppr, x.r.QtyExceptedCP,
                x.salesMonthAgo, sr11, sr1);
        }).ToList();
    }

    private static List<object> BuildSboModelRows(
        WhSboHeaderRow h, List<WhSboCalculatedSpecRow> specRows, Dictionary<string, string> models)
    {
        var m = h.PeriodDate.Month;
        var sboSum12 = specRows.Sum(x => x.Sum_Sales12M);
        var sboSalesAgo = specRows.Sum(x => x.SalesMonthAgo);
        var sboBal = specRows.Sum(x => x.QtyBalanceHTC_HTMV_DL);
        var sboPg = specRows.Sum(x => x.TotalPG);

        return specRows
            .GroupBy(x => x.ModelCode, StringComparer.OrdinalIgnoreCase)
            .OrderBy(grp => grp.Key)
            .Select(grp =>
            {
                var yagSum = Enumerable.Range(0, 12).Select(i => grp.Sum(x => x.YAG[i])).ToArray();
                var ynSum = Enumerable.Range(0, 12).Select(i => grp.Sum(x => x.YN[i])).ToArray();
                double sum12M = 0, max12 = 0, min12 = 0;
                if (m != 1)
                {
                    for (int i = m; i <= 12; i++)
                    {
                        var v = yagSum[i - 1];
                        sum12M += v;
                        if (v > 0) { if (v > max12) max12 = v; if (min12 == 0 || v < min12) min12 = v; }
                    }
                    for (int i = m - 1; i >= 1; i--)
                    {
                        var v = ynSum[i - 1];
                        sum12M += v;
                        if (v > 0) { if (v > max12) max12 = v; if (min12 == 0 || v < min12) min12 = v; }
                    }
                }
                else
                {
                    for (int i = 12; i >= 1; i--)
                    {
                        var v = ynSum[i - 1];
                        sum12M += v;
                        if (v > 0) { if (v > max12) max12 = v; if (min12 == 0 || v < min12) min12 = v; }
                    }
                }
                var avg12 = Math.Round(sum12M / 12d, 2);
                var qtyHtc = grp.Sum(x => x.QtyBlance_HTC);
                var qtyHtmv = grp.Sum(x => x.QtyBlance_HTMV);
                var qtyDl = grp.Sum(x => x.QtyBalance_DL);
                var qtyAllBal = qtyHtc + qtyHtmv + qtyDl;
                var totalPg = grp.Sum(x => x.TotalPG);
                var totalBalAll = grp.Sum(x => x.Total_BalanceALL);
                var sum12Raw = grp.Sum(x => x.Sum_Sales12M);
                var salesAgo = grp.Sum(x => x.SalesMonthAgo);
                var sr11 = sboSum12 == 0 ? sum12Raw : Math.Round(sum12Raw / sboSum12, 4);
                var sr1 = sboSalesAgo == 0 ? salesAgo : Math.Round(salesAgo / sboSalesAgo, 4);
                var srModel = (sboSum12 != 0 && sboSalesAgo != 0)
                    ? Math.Round((sum12Raw / sboSum12) * 0.4 + (salesAgo / sboSalesAgo) * 0.6, 4)
                    : 0d;
                var distTargetModel = Math.Round(srModel * 5300d, 2);
                models.TryGetValue(grp.Key, out var mName);

                return (object)new
                {
                    modelCode = grp.Key,
                    modelName = mName ?? grp.Key,
                    sum_Sales12M = sum12Raw,
                    salesRate_11M = sr11,
                    salesMonthAgo = salesAgo,
                    salesRate_1M = sr1,
                    salesRate = srModel,
                    distributionTarget = distTargetModel,
                    total_VinForYearAgo = grp.Sum(x => x.Total_VinForYearAgo),
                    total_VinForYearNow = grp.Sum(x => x.Total_VinForYearNow),
                    qtyBlance_HTC = qtyHtc,
                    qtyBlance_HTMV = qtyHtmv,
                    qtyBalanceHTC_HTMV = qtyHtc + qtyHtmv,
                    qtyBalance_DL = qtyDl,
                    qtyBalanceHTC_HTMV_DL = qtyAllBal,
                    balanceRate = sboBal == 0 ? qtyAllBal : Math.Round(qtyAllBal / sboBal, 4),
                    totalBalance_Avg_Sales12M = avg12 == 0 ? 0 : Math.Round(qtyAllBal / avg12, 2),
                    qtyplan_Now = grp.Sum(x => x.QTYPLAN_Now),
                    totalPG = totalPg,
                    planRate = sboPg == 0 ? totalPg : Math.Round(totalPg / sboPg, 4),
                    totalPG_Avg_Sales12M = avg12 == 0 ? 0 : Math.Round(totalPg / avg12, 2),
                    avg_Sales12M = avg12,
                    max_Sales12M = max12,
                    min_Sales12M = min12,
                    total_BalanceDL = grp.Sum(x => x.Total_BalanceDL),
                    total_BalanceHTC = grp.Sum(x => x.Total_BalanceHTC),
                    total_BalanceALL = totalBalAll,
                    balanceALL_AvgSales = avg12 == 0 ? 0 : Math.Round(totalBalAll / avg12, 2),
                    qty_BOBalance = grp.Sum(x => x.Qty_BOBalance),
                    balanceAfterExceptedOrder = grp.Sum(x => x.BalanceAfterExceptedOrder),
                    total_SpecOrder = grp.Sum(x => x.Total_SpecOrder),
                    qtyExpectedConfirm = grp.Sum(x => x.QtyExpectedConfirm),
                    balanceExcepted = grp.Sum(x => x.BalanceExcepted),
                    qtyplan_Next = grp.Sum(x => x.QTYPLAN_Next),
                    balanceHTCNext = grp.Sum(x => x.BalanceHTCNext),
                    qtyFGInvFOut = grp.Sum(x => x.QtyFGInvFOut),
                    qtyOrderDelivered = grp.Sum(x => x.QtyOrderDelivered),
                    qtyExceptedWholeSales = grp.Sum(x => x.QtyExceptedWholeSales),
                    qtyTargetWholesale = grp.Sum(x => x.QtyTargetWholesale),
                    total_LXXActual = grp.Sum(x => x.Total_LXXActual),
                    qtyExceptedPrm = grp.Sum(x => x.QtyExceptedPrm),
                    qtyPrmAppr = grp.Sum(x => x.QtyPrmAppr),
                    qtyExceptedCP = grp.Sum(x => x.QtyExceptedCP),
                    qtySalesTarget = grp.Sum(x => x.QtySalesTarget)
                };
            }).ToList();
    }

    private static string? NormalizeMonth(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        var s = raw.Trim();
        if (s.Length >= 7 && s[4] == '-' && int.TryParse(s[..4], out _) && int.TryParse(s.Substring(5, 2), out var m) && m is >= 1 and <= 12)
            return s[..7];
        if (DateTime.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.None, out var dt))
            return dt.ToString("yyyy-MM", CultureInfo.InvariantCulture);
        return null;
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

    private static string GetActor(ClaimsPrincipal user) =>
        user.Identity?.Name ?? user.FindFirst("email")?.Value ?? user.FindFirst("sub")?.Value ?? "system";
}

public record WhTonHoSoNganHangDetailRow(
    string VIN, string? EngineNo, string? ActualSpec, string? AC_SpecDescription,
    string? SpecCode, string? SpecDescription, string? CQNo, string? CONo, DateTime? CODate,
    string? DeclarationNo, string? DealerContractNo, string? LCNo, DateTime? DRFullDocDate,
    string? DocumentsStatus, int? TuoiHoSo, string MortageBankCode, string BankName,
    int? TuoiTonHS, DateTime? MortageStartDate, string? InvoiceNoFactory,
    string? HTCInvoiceNo, string? TCGInvoiceNo, decimal? UnitPrice,
    int SLTuoiHoSo_0_90, int SLTuoiHoSo_91_180, int SLTuoiHoSo_181_270, int SLTuoiHoSo_271_360, int SLTuoiHoSo_360,
    decimal GTTuoiHoSo_0_90, decimal GTTuoiHoSo_91_180, decimal GTTuoiHoSo_181_270, decimal GTTuoiHoSo_271_360, decimal GTTuoiHoSo_360);

public record WhPivotShippingRow(
    string CCCarId, string VIN, string ContractNo, string ProductionMonth, string VINYear,
    string PackingListNo, string SpecDescription, string AC_SpecDescription,
    string CTPLDeclarationNo, DateTime? CTDOpenDate,
    DateTime? CTPLShippingDateStart, DateTime? CTPLShippingDateEnd, DateTime? CTPLShippingDateEndExpected, string CTPLPortCode,
    DateTime? StoreDate, string StorageCodeInit, string StorageCodeCurrent,
    DateTime? CQStartDate, DateTime? CQEndDate, DateTime? CQExpectedDate,
    DateTime? CustomsClearanceDate, DateTime? CODate, DateTime? CTTTaxPaymentDate, DateTime? DocDeliveryReqDate,
    string EngineNo, string ModelCode, string WorkOrderNo,
    string ColorCode, string ColorExtCode, string ColorExtNameVN, string ColorIntCode, string ColorIntName,
    string Remark, int Total);

public record WhDealerCarStatusItem(
    string CarId, string VIN, string DealerCode, string ModelCode, string SpecCode, string ColorCode,
    decimal UnitPriceActual, bool IsVirtual, string StatusChung);

public record WhSboHeaderRow(
    string SBONo, string FlagIsMonth, DateTime PeriodDate, DateTime CreatedDate,
    string? CreatedBy, string? UpdateDTime, string? UpdateBy);

public record WhSboRawDtlRow(
    string SBONo, string ModelCode, string SpecCode, double[] YAG, double[] YN,
    double Total_VinForYearNow, double Total_VinForYearAgo,
    double QtyBlance_HTC, double QtyBlance_HTMV, double QtyBalance_DL,
    double TonCuoiChuaGiao, double PHATSINHTRONGKY, double PHATSINHCUNGKY,
    double Avg_Sales12M, double Max_Sales12M, double Min_Sales12M, double Sum_Sales12M,
    double Qty_BOBalance, double Total_SpecOrder, double QTYPLAN_Now, double QTYPLAN_Next,
    double QtyLXX_HTC, double Total_LXXActual, double Total_QtyMN, double Total_QtyMAG,
    double QtyForecastingAI, double QtySold, double QtySalesTarget, double QtyTargetWholesale,
    double QtyExpectedConfirm, double QtyExceptedPrm, double QtyPrmAppr, double QtyExceptedCP,
    double QtyFGInvFOut, double QtyOrderDelivered, double QtyExceptedWholeSales);

public record WhSboCalculatedSpecRow(
    string SBONo, string ModelCode, string SpecCode, string SpecDescription,
    double[] YAG, double[] YN, double Total_VinForYearNow, double Total_VinForYearAgo,
    double QtyBlance_HTC, double QtyBlance_HTMV, double QtyBalanceHTC_HTMV, double QtyBalance_DL, double QtyBalanceHTC_HTMV_DL,
    double BalanceRate, double TotalBalance_Avg_Sales12M, double QTYPLAN_Now, double TotalPG, double PlanRate, double TotalPG_Avg_Sales12M,
    double TonCuoiChuaGiao, double PhatSinhTrongKy, double PhatSinhCungKy, double Contract_Growth,
    double Total_QtyMN, double Total_QtyMAG, double Sales_Growth,
    double ProGress_Contract, double ProGress_Sales, double Sold_BalanceContract,
    double Min_Sales12M, double Avg_Sales12M, double Max_Sales12M, double Sum_Sales12M,
    double DistributionTarget, double SalesRate, double QtyForecastingAI, double QtySalesTarget, double QtySold,
    double Total_BalanceDL, double Total_BalanceHTC, double Total_BalanceALL, double BalanceALL_AvgSales,
    double Qty_BOBalance, double BalanceAfterExceptedOrder, double Total_SpecOrder, double QtyExpectedConfirm,
    double BalanceExcepted, double QTYPLAN_Next, double BalanceHTCNext, double QtyFGInvFOut,
    double QtyOrderDelivered, double QtyExceptedWholeSales, double QtyTargetWholesale,
    double Total_LXXActual, double QtyExceptedPrm, double QtyPrmAppr, double QtyExceptedCP,
    double SalesMonthAgo, double SalesRate_11M, double SalesRate_1M);

public record WhSboUpdateRowDto(
    string? ModelCode, string? SpecCode,
    double QtyTargetWholesale, double QtyExpectedConfirm, double QtyExceptedPrm, double QtyPrmAppr,
    double? QtySalesTarget);

public record WhSboUpdateMultiDto(List<WhSboUpdateRowDto>? Rows);

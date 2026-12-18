using System.Globalization;
using System.Security.Claims;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using MiniHTC.Data;
using MiniHTC.Models;

namespace MiniHTC.Services;

/// <summary>
/// Module Reports Wave 2 — port 1:1 4 báo cáo lõi CHUA_CO hoàn toàn độc lập trong Modules/Reports (0 sửa Program.cs):
/// 1) FrmRptDatHangHTMV5ThangTiepTheoDetail.cs — Rpt_DuBaoDatHang5THTMV_Get / _UpdateMulti (zTemp.Report.cs:14302, 15342)
/// 2) FrmRpt_PlanRetail.cs — Rpt_PlanRetail_Get / _Approve / _Cancel / _UpApprove / _Update (BizHTC.Report.cs:31692-33830)
/// 3) FrmRpt_Pivot_PlanRetail.cs — PivotGrid đa chiều theo Vùng/Đại lý/Model/Spec/Tháng trên Rpt_PlanRetail
/// 4) FrmReportCollectiveDisplay_KPI.cs — FormattedRptKPIGet / RptKPIGetWithParams (BizCarSv.Service.Report.cs:4199-4490)
/// </summary>
public static class ReportModuleWave2Endpoints
{
    private static string? Clean(string? v) => string.IsNullOrWhiteSpace(v) ? null : v.Trim();

    private static string NormalizeYearMonth(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "";
        var s = raw.Trim();
        if (s.Length >= 7 && Regex.IsMatch(s[..7], @"^\d{4}-\d{2}$"))
            return s[..7];
        if (DateTime.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.None, out var dt))
            return dt.ToString("yyyy-MM");
        return s;
    }

    private static string ResolveMonthOrWeek(string? flagIsMonth, DateTime? createdDate)
    {
        var dt = createdDate ?? DateTime.Now;
        var isMonth = IsMonthFlag(flagIsMonth);
        if (isMonth) return dt.ToString("yyyy-MM");
        var cal = CultureInfo.InvariantCulture.Calendar;
        var wk = cal.GetWeekOfYear(dt, CalendarWeekRule.FirstDay, DayOfWeek.Monday);
        return $"Tuần {wk:00}/{dt:yyyy}";
    }

    private static bool IsMonthFlag(string? flag)
    {
        var s = (flag ?? "").Trim();
        return s == "1"
            || string.Equals(s, "Tháng", StringComparison.OrdinalIgnoreCase)
            || string.Equals(s, "Month", StringComparison.OrdinalIgnoreCase)
            || string.Equals(s, "true", StringComparison.OrdinalIgnoreCase);
    }

    private static string PlanStatusText(string? status) => (status ?? "").Trim().ToUpperInvariant() switch
    {
        "P" => "Mới tạo",
        "A" => "Đã duyệt",
        "C" => "Từ chối",
        var x => x
    };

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

    private static int GetActivePlanQty(PlanRetailDtl d, string? planTimes) => (planTimes ?? "").Trim() switch
    {
        "1" => d.QtyPlan1st > 0 ? d.QtyPlan1st : d.Quantity,
        "2" => d.QtyPlan2nd > 0 ? d.QtyPlan2nd : d.Quantity,
        "3" => d.QtyPlan3rd > 0 ? d.QtyPlan3rd : d.Quantity,
        "4" => d.QtyPlan4th > 0 ? d.QtyPlan4th : d.Quantity,
        "5" => d.QtyPlan5th > 0 ? d.QtyPlan5th : d.Quantity,
        "6" => d.QtyPlan6th > 0 ? d.QtyPlan6th : d.Quantity,
        _ => d.Quantity
    };

    private static int GetDaysFactorForMonth(string planMonth)
    {
        if (planMonth.Length >= 7
            && int.TryParse(planMonth[..4], out var y)
            && int.TryParse(planMonth[5..7], out var m)
            && m >= 1 && m <= 12)
        {
            var now = DateTime.Now;
            if (now.Year == y && now.Month == m) return Math.Max(1, now.Day);
            return DateTime.DaysInMonth(y, m);
        }
        return 30;
    }

    public static void MapModuleReportsWave2(this WebApplication app)
    {
        // =========================================================================
        // CỤM W2-1: DỰ BÁO ĐẶT HÀNG HTMV 5 THÁNG TIẾP THEO (CHI TIẾT)
        // Nguồn: FrmRptDatHangHTMV5ThangTiepTheoDetail.cs (1127 dòng)
        // Biz LIVE: TERP.BizHTC/DMS40/zTemp.Report.cs:14302 (_Get) & :15342 (_UpdateMulti)
        // =========================================================================

        app.MapGet("/api/mod/reports/forecast-5m-htmv/list", async (
            AppDbContext db, ITenantContext t, string? flagIsMonth, string? code) =>
        {
            var q = db.RptDuBaoDatHang5THTMVs.Where(x => x.OrgId == t.OrgId);
            if (Clean(code) is { } cd)
                q = q.Where(x => x.RptDBDH5TCode == cd);
            if (Clean(flagIsMonth) is { } fl)
            {
                var wantMonth = IsMonthFlag(fl);
                q = wantMonth
                    ? q.Where(x => x.FlagIsMonth == "1" || x.FlagIsMonth == "Tháng")
                    : q.Where(x => x.FlagIsMonth == "0" || x.FlagIsMonth == "Tuần");
            }

            var headers = await q.OrderByDescending(x => x.CreatedDate).ThenByDescending(x => x.Id).Take(200).AsNoTracking().ToListAsync();
            var codes = headers.Select(h => h.RptDBDH5TCode).ToList();
            var dtlCounts = await db.RptDuBaoDatHang5THTMVDetails
                .Where(d => d.OrgId == t.OrgId && codes.Contains(d.RptDBDH5TCode))
                .GroupBy(d => d.RptDBDH5TCode)
                .Select(g => new { code = g.Key, cnt = g.Count(), sumChoose = g.Sum(x => x.QtyChoose ?? 0m) })
                .ToDictionaryAsync(x => x.code, StringComparer.OrdinalIgnoreCase);

            var items = headers.Select(h =>
            {
                dtlCounts.TryGetValue(h.RptDBDH5TCode, out var st);
                var isM = IsMonthFlag(h.FlagIsMonth);
                return new
                {
                    id = h.Id,
                    rptDBDH5TCode = h.RptDBDH5TCode,
                    flagIsMonth = isM ? "1" : "0",
                    flagIsMonthText = isM ? "Tháng" : "Tuần",
                    monthOrWeek = ResolveMonthOrWeek(h.FlagIsMonth, h.CreatedDate),
                    createdDate = h.CreatedDate?.ToString("yyyy-MM-dd HH:mm:ss"),
                    createdBy = h.CreatedBy ?? "",
                    updatedDate = h.UpdatedDate?.ToString("yyyy-MM-dd HH:mm:ss"),
                    updatedBy = h.UpdatedBy ?? "",
                    detailCount = st?.cnt ?? 0,
                    totalQtyChoose = Math.Round(st?.sumChoose ?? 0m, 2)
                };
            }).ToList();

            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();

        app.MapGet("/api/mod/reports/forecast-5m-htmv/detail", async (
            AppDbContext db, ITenantContext t, string? rptDBDH5TCode) =>
        {
            var code = Clean(rptDBDH5TCode);
            if (code is null)
                return Results.BadRequest(new
                {
                    error = "ErrHTC.Rpt_DuBaoDatHang5THTMV_Get",
                    message = "Mã báo cáo dự báo đặt hàng 5 tháng (RptDBDH5TCode) không được trống!"
                });

            // Toán tử lọc exact "=" khớp FrmRptDatHangHTMV5ThangTiepTheoDetail.cs:94
            var header = await db.RptDuBaoDatHang5THTMVs
                .FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.RptDBDH5TCode == code);
            if (header is null)
                return Results.NotFound(new
                {
                    error = "ErrHTC.Rpt_DuBaoDatHang5THTMV_Get",
                    message = $"Không tìm thấy báo cáo dự báo đặt hàng mã '{code}'."
                });

            var payload = await BuildForecast5MPayloadAsync(db, t.OrgId, header);
            return Results.Ok(payload);
        }).RequireAuthorization();

        app.MapPost("/api/mod/reports/forecast-5m-htmv/create", async (
            Forecast5MCreateDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            var code = Clean(dto.RptDBDH5TCode);
            if (code is null)
                return Results.BadRequest(new
                {
                    error = "ErrHTC.Rpt_DuBaoDatHang5THTMV_Save",
                    message = "Mã báo cáo (RptDBDH5TCode) bắt buộc nhập!"
                });
            if (dto.Items is null || dto.Items.Count == 0)
                return Results.BadRequest(new
                {
                    error = "ErrHTC.Rpt_DuBaoDatHang5THTMV_UpdateMulti_TableBlank",
                    message = "Lưới dữ liệu chi tiết không được trống!"
                });

            if (await db.RptDuBaoDatHang5THTMVs.AnyAsync(x => x.OrgId == t.OrgId && x.RptDBDH5TCode == code))
                return Results.BadRequest(new
                {
                    error = "ErrHTC.Rpt_DuBaoDatHang5THTMV_Exist",
                    message = $"Báo cáo dự báo đặt hàng '{code}' đã tồn tại!"
                });

            var who = user.Identity?.Name ?? "system";
            var now = DateTime.Now;
            var createdDate = dto.CreatedDate ?? now;
            var flag = IsMonthFlag(dto.FlagIsMonth) ? "1" : "0";

            foreach (var it in dto.Items)
            {
                if (string.IsNullOrWhiteSpace(it.SpecCode) || string.IsNullOrWhiteSpace(it.ModelCode))
                    return Results.BadRequest(new { error = "ErrHTC.Rpt_DuBaoDatHang5THTMV_Save", message = "Mỗi dòng chi tiết phải có ModelCode và SpecCode." });
                if ((it.QtyChoose ?? 0m) < 0m)
                    return Results.BadRequest(new { error = "ErrHTC.Rpt_DuBaoDatHang5THTMV_UpdateMulti_InvalidQtyChoose", message = "Số lượng lựa chọn >= 0" });
                if ((it.QtyPlanMonthN ?? 0m) < 0m)
                    return Results.BadRequest(new { error = "ErrHTC.Rpt_DuBaoDatHang5THTMV_UpdateMulti_InvalidQtyPlanMonthN", message = "Dự báo tháng N+1 >= 0" });
                if ((it.QtyPlanMonthN1 ?? 0m) < 0m)
                    return Results.BadRequest(new { error = "ErrHTC.Rpt_DuBaoDatHang5THTMV_UpdateMulti_InvalidQtyPlanMonthN1", message = "Dự báo tháng N+2 >= 0" });
                if ((it.QtyPlanMonthN2 ?? 0m) < 0m)
                    return Results.BadRequest(new { error = "ErrHTC.Rpt_DuBaoDatHang5THTMV_UpdateMulti_InvalidQtyPlanMonthN2", message = "Dự báo tháng N+3 >= 0" });
                if ((it.QtyPlanMonthN3 ?? 0m) < 0m)
                    return Results.BadRequest(new { error = "ErrHTC.Rpt_DuBaoDatHang5THTMV_UpdateMulti_InvalidQtyPlanMonthN3", message = "Dự báo tháng N+4 >= 0" });
                if ((it.QtyPlanMonthN4 ?? 0m) < 0m)
                    return Results.BadRequest(new { error = "ErrHTC.Rpt_DuBaoDatHang5THTMV_UpdateMulti_InvalidQtyPlanMonthN4", message = "Dự báo tháng N+5 >= 0" });
            }

            var header = new RptDuBaoDatHang5THTMV
            {
                OrgId = t.OrgId,
                RptDBDH5TCode = code,
                FlagIsMonth = flag,
                CreatedDate = createdDate,
                CreatedBy = who,
                UpdatedDate = now,
                UpdatedBy = who,
                LogLUDateTime = now,
                LogLUBy = who
            };
            db.RptDuBaoDatHang5THTMVs.Add(header);

            foreach (var it in dto.Items)
            {
                var stDealer = it.QtyStorageDealer ?? 0m;
                var boDealer = it.QtyBODealer ?? 0m;
                var stHtv = it.QtyStorageHTV ?? 0m;
                var boHtmv = it.QtyBOHTMV ?? 0m;
                var totalStorage = it.TotalStorage ?? (stDealer + boDealer + stHtv + boHtmv);

                db.RptDuBaoDatHang5THTMVDetails.Add(new RptDuBaoDatHang5THTMVDetail
                {
                    OrgId = t.OrgId,
                    RptDBDH5TCode = code,
                    ModelCode = it.ModelCode!.Trim().ToUpperInvariant(),
                    SpecCode = it.SpecCode!.Trim().ToUpperInvariant(),
                    QtySellCusMonth12 = it.QtySellCusMonth12 ?? 0m,
                    QtySellCusMonth6 = it.QtySellCusMonth6 ?? 0m,
                    QtySellCusMonth3 = it.QtySellCusMonth3 ?? 0m,
                    QtySellCusMonth1 = it.QtySellCusMonth1 ?? 0m,
                    QtyChoose = it.QtyChoose ?? 0m,
                    QtyStorageDealer = stDealer,
                    QtyBODealer = boDealer,
                    QtyStorageHTV = stHtv,
                    QtyBOHTMV = boHtmv,
                    TotalStorage = totalStorage,
                    // Đúng nguồn zTemp.Report.cs:15242: TotalBHTB & QtyTBBHMonthN..N4 ghi '0' lúc tạo, luôn tính lại khi đọc
                    TotalBHTB = 0m,
                    QtyPlanMonthN = it.QtyPlanMonthN ?? 0m,
                    QtyPlanMonthN1 = it.QtyPlanMonthN1 ?? 0m,
                    QtyPlanMonthN2 = it.QtyPlanMonthN2 ?? 0m,
                    QtyPlanMonthN3 = it.QtyPlanMonthN3 ?? 0m,
                    QtyPlanMonthN4 = it.QtyPlanMonthN4 ?? 0m,
                    QtyTBBHMonthN = 0m,
                    QtyTBBHMonthN1 = 0m,
                    QtyTBBHMonthN2 = 0m,
                    QtyTBBHMonthN3 = 0m,
                    QtyTBBHMonthN4 = 0m,
                    FlagIsMonth = flag,
                    LogLUDateTime = now,
                    LogLUBy = who
                });
            }
            await db.SaveChangesAsync();

            var payload = await BuildForecast5MPayloadAsync(db, t.OrgId, header);
            return Results.Ok(payload);
        }).RequireAuthorization();

        // Port 1:1 Rpt_DuBaoDatHang5THTMV_UpdateMulti (zTemp.Report.cs:15342-15630 & Frm btnSave_Click/btnImport_Click)
        app.MapPost("/api/mod/reports/forecast-5m-htmv/update-multi", async (
            Forecast5MUpdateMultiDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            var code = Clean(dto.RptDBDH5TCode);
            if (code is null)
                return Results.BadRequest(new
                {
                    error = "ErrHTC.Rpt_DuBaoDatHang5THTMV_UpdateMulti",
                    message = "Mã báo cáo (RptDBDH5TCode) không được trống!"
                });

            if (dto.Items is null || dto.Items.Count == 0)
                return Results.BadRequest(new
                {
                    error = "ErrHTC.Rpt_DuBaoDatHang5THTMV_UpdateMulti_TableBlank",
                    message = "Lưới dữ liệu trống"
                });

            var header = await db.RptDuBaoDatHang5THTMVs
                .FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.RptDBDH5TCode == code);
            if (header is null)
                return Results.NotFound(new
                {
                    error = "ErrHTC.Rpt_DuBaoDatHang5THTMV_UpdateMulti",
                    message = $"Không tìm thấy báo cáo '{code}'."
                });

            var activeSpecs = await db.CarSpecs
                .Where(s => s.OrgId == t.OrgId && s.FlagActive == "1")
                .Select(s => s.SpecCode)
                .ToListAsync();
            var activeSpecSet = new HashSet<string>(activeSpecs, StringComparer.OrdinalIgnoreCase);

            var existingDtls = await db.RptDuBaoDatHang5THTMVDetails
                .Where(d => d.OrgId == t.OrgId && d.RptDBDH5TCode == code)
                .ToListAsync();
            var dtlBySpec = existingDtls
                .Where(d => !string.IsNullOrWhiteSpace(d.SpecCode))
                .GroupBy(d => d.SpecCode!.Trim(), StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

            // Kiểm tra toàn bộ 6 guard số lượng >= 0 & SpecCode theo đúng zTemp.Report.cs:15457-15550
            foreach (var line in dto.Items)
            {
                var specCode = Clean(line.SpecCode)?.ToUpperInvariant();
                if (specCode is null)
                    return Results.BadRequest(new
                    {
                        error = "ErrHTC.Mst_CarSpec_NotFound",
                        message = "Mã Spec (SpecCode) không được trống!"
                    });

                // Nếu bảng Mst_CarSpec có danh mục và Spec không thuộc danh mục active cũng như không có trong bảng chi tiết hiện có
                if (activeSpecSet.Count > 0 && !activeSpecSet.Contains(specCode) && !dtlBySpec.ContainsKey(specCode))
                    return Results.BadRequest(new
                    {
                        error = "ErrHTC.Mst_CarSpec_NotFound",
                        message = $"Mã Spec '{specCode}' không tồn tại hoặc đã ngừng hoạt động!"
                    });

                if (line.QtyChoose is null || line.QtyChoose < 0m)
                    return Results.BadRequest(new { error = "ErrHTC.Rpt_DuBaoDatHang5THTMV_UpdateMulti_InvalidQtyChoose", message = "Số lượng lựa chọn >= 0", specCode });
                if (line.QtyPlanMonthN is null || line.QtyPlanMonthN < 0m)
                    return Results.BadRequest(new { error = "ErrHTC.Rpt_DuBaoDatHang5THTMV_UpdateMulti_InvalidQtyPlanMonthN", message = "Dự báo tháng N+1 >= 0", specCode });
                if (line.QtyPlanMonthN1 is null || line.QtyPlanMonthN1 < 0m)
                    return Results.BadRequest(new { error = "ErrHTC.Rpt_DuBaoDatHang5THTMV_UpdateMulti_InvalidQtyPlanMonthN1", message = "Dự báo tháng N+2 >= 0", specCode });
                if (line.QtyPlanMonthN2 is null || line.QtyPlanMonthN2 < 0m)
                    return Results.BadRequest(new { error = "ErrHTC.Rpt_DuBaoDatHang5THTMV_UpdateMulti_InvalidQtyPlanMonthN2", message = "Dự báo tháng N+3 >= 0", specCode });
                if (line.QtyPlanMonthN3 is null || line.QtyPlanMonthN3 < 0m)
                    return Results.BadRequest(new { error = "ErrHTC.Rpt_DuBaoDatHang5THTMV_UpdateMulti_InvalidQtyPlanMonthN3", message = "Dự báo tháng N+4 >= 0", specCode });
                if (line.QtyPlanMonthN4 is null || line.QtyPlanMonthN4 < 0m)
                    return Results.BadRequest(new { error = "ErrHTC.Rpt_DuBaoDatHang5THTMV_UpdateMulti_InvalidQtyPlanMonthN4", message = "Dự báo tháng N+5 >= 0", specCode });
            }

            var who = user.Identity?.Name ?? "system";
            var now = DateTime.Now;
            var updatedRows = 0;

            foreach (var line in dto.Items)
            {
                var specCode = line.SpecCode!.Trim().ToUpperInvariant();
                if (!dtlBySpec.TryGetValue(specCode, out var dtl)) continue;

                dtl.QtyChoose = line.QtyChoose!.Value;
                dtl.QtyPlanMonthN = line.QtyPlanMonthN!.Value;
                dtl.QtyPlanMonthN1 = line.QtyPlanMonthN1!.Value;
                dtl.QtyPlanMonthN2 = line.QtyPlanMonthN2!.Value;
                dtl.QtyPlanMonthN3 = line.QtyPlanMonthN3!.Value;
                dtl.QtyPlanMonthN4 = line.QtyPlanMonthN4!.Value;
                dtl.LogLUDateTime = now;
                dtl.LogLUBy = who;
                updatedRows++;
            }

            header.UpdatedDate = now;
            header.UpdatedBy = who;
            header.LogLUDateTime = now;
            header.LogLUBy = who;
            await db.SaveChangesAsync();

            var payload = await BuildForecast5MPayloadAsync(db, t.OrgId, header);
            return Results.Ok(new
            {
                updated = updatedRows,
                message = "Cập nhật dự báo đặt hàng 5 tháng thành công!",
                data = payload
            });
        }).RequireAuthorization();

        // =========================================================================
        // CỤM W2-2: QUẢN LÝ DỰ KIẾN BÁN LẺ — FrmRpt_PlanRetail.cs
        // Nguồn LIVE: SalesService.cs:37284 -> BizHTC.Report.cs:31692-33830
        // =========================================================================

        app.MapGet("/api/mod/reports/plan-retail/lookups", async (
            AppDbContext db, ITenantContext t, ClaimsPrincipal user, string? userDealerCode) =>
        {
            var (isHtc, effUserDealer) = ResolveDealerScope(user, userDealerCode);

            var dealers = await db.Dealers
                .Where(d => d.OrgId == t.OrgId && (d.FlagActive == "1" || d.Status == "1"))
                .OrderBy(d => d.DealerCode)
                .AsNoTracking().ToListAsync();

            var areas = await db.Areas
                .Where(a => a.OrgId == t.OrgId)
                .OrderBy(a => a.AreaCode)
                .AsNoTracking().ToListAsync();
            var level2Areas = areas.Where(a => a.Level == 2).ToList();
            if (level2Areas.Count == 0) level2Areas = areas;

            var provinces = await db.MstProvinces.Where(p => p.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var models = await db.CarModelStds
                .Where(m => m.OrgId == t.OrgId && m.FlagActive == "1")
                .OrderBy(m => m.ModelCode)
                .Select(m => new { m.ModelCode, m.ModelName })
                .ToListAsync();
            var specs = await db.CarSpecs
                .Where(s => s.OrgId == t.OrgId && s.FlagActive == "1")
                .OrderBy(s => s.ModelCode).ThenBy(s => s.SpecCode)
                .Select(s => new { s.SpecCode, s.ModelCode, specDescription = s.SpecDesc ?? "" })
                .ToListAsync();

            var staffs = dealers
                .Where(d => isHtc || string.Equals(d.DealerCode, effUserDealer, StringComparison.OrdinalIgnoreCase))
                .Select(d => Clean(d.HTCStaffInCharge))
                .Where(s => s is not null)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(s => s)
                .ToList();

            string? lockedAreaCode = null;
            string? lockedStaff = null;
            if (!isHtc && effUserDealer is not null)
            {
                var curDealer = dealers.FirstOrDefault(d => string.Equals(d.DealerCode, effUserDealer, StringComparison.OrdinalIgnoreCase));
                lockedStaff = Clean(curDealer?.HTCStaffInCharge);
                if (!string.IsNullOrWhiteSpace(curDealer?.ProvinceCode))
                {
                    var prov = provinces.FirstOrDefault(p => string.Equals(p.ProvinceCode, curDealer.ProvinceCode, StringComparison.OrdinalIgnoreCase));
                    var area1 = areas.FirstOrDefault(a => string.Equals(a.AreaCode, prov?.AreaCode, StringComparison.OrdinalIgnoreCase));
                    lockedAreaCode = Clean(area1?.AreaRootCode) ?? Clean(area1?.AreaCode);
                }
            }

            return Results.Ok(new
            {
                isHtc,
                userDealerCode = effUserDealer ?? "HTC",
                lockedDealerCode = isHtc ? null : effUserDealer,
                lockedAreaCode,
                lockedStaff,
                dealers = dealers.Select(d => new { d.DealerCode, d.DealerName, d.ProvinceCode, d.HTCStaffInCharge }),
                areas = level2Areas.Select(a => new { areaCode = a.AreaCode, areaName = a.AreaName, a.AreaRootCode, a.Level }),
                htcStaffs = staffs,
                models,
                specs,
                statuses = new[]
                {
                    new { code = "", name = "Tất cả" },
                    new { code = "P", name = "Mới tạo" },
                    new { code = "A", name = "Đã duyệt" },
                    new { code = "C", name = "Từ chối" }
                }
            });
        }).RequireAuthorization();

        app.MapGet("/api/mod/reports/plan-retail", async (
            AppDbContext db, ITenantContext t, ClaimsPrincipal user,
            string? planMonth,
            string? planTimes,
            string? dealerCode,
            string? areaCode,
            string? htcStaffInCharge,
            string? prStatus,
            string? createDateFrom,
            string? createDateTo,
            string? approveDateFrom,
            string? approveDateTo,
            string? modelCode,
            string? specCode,
            string? userDealerCode) =>
        {
            // Guard nguồn FrmRpt_PlanRetail.cs:798: Tháng dự kiến và Dự kiến lần bắt buộc nhập
            var normMonth = NormalizeYearMonth(planMonth);
            var times = Clean(planTimes);
            if (string.IsNullOrWhiteSpace(normMonth) || times is null)
                return Results.BadRequest(new
                {
                    error = "ErrHTC.Rpt_PlanRetail_Get",
                    message = "Tháng dự kiến và Dự kiến lần bắt buộc phải nhập!"
                });

            DateTime? cFrom = DateTime.TryParse(createDateFrom, out var d1) ? d1.Date : null;
            DateTime? cTo = DateTime.TryParse(createDateTo, out var d2) ? d2.Date.AddDays(1).AddTicks(-1) : null;
            DateTime? aFrom = DateTime.TryParse(approveDateFrom, out var d3) ? d3.Date : null;
            DateTime? aTo = DateTime.TryParse(approveDateTo, out var d4) ? d4.Date.AddDays(1).AddTicks(-1) : null;

            if (cFrom is not null && cTo is not null && cFrom > cTo)
                return Results.BadRequest(new { error = "ErrHTC.Rpt_PlanRetail_Get", message = "Ngày tạo từ phải nhỏ hơn hoặc bằng ngày tạo đến." });
            if (aFrom is not null && aTo is not null && aFrom > aTo)
                return Results.BadRequest(new { error = "ErrHTC.Rpt_PlanRetail_Get", message = "Ngày duyệt từ phải nhỏ hơn hoặc bằng ngày duyệt đến." });

            // Guard đại lý (FrmRpt_PlanRetail.cs:94-98): user không thuộc HTC bị khóa đúng mã đại lý
            var (isHtc, effUserDealer) = ResolveDealerScope(user, userDealerCode);
            var effDealer = isHtc ? Clean(dealerCode)?.ToUpperInvariant() : effUserDealer;
            var effArea = Clean(areaCode)?.ToUpperInvariant();
            var effStaff = Clean(htcStaffInCharge);
            if (string.Equals(effStaff, "Tất cả", StringComparison.OrdinalIgnoreCase)) effStaff = null;
            var effStatus = Clean(prStatus)?.ToUpperInvariant();
            var effModel = Clean(modelCode)?.ToUpperInvariant();
            var effSpec = Clean(specCode)?.ToUpperInvariant();

            var result = await QueryPlanRetailCoreAsync(
                db, t.OrgId, normMonth, times, effDealer, effArea, effStaff, effStatus,
                cFrom, cTo, aFrom, aTo, effModel, effSpec);

            return Results.Ok(new
            {
                isHtc,
                userDealerCode = effUserDealer ?? "HTC",
                planMonth = normMonth,
                planTimes = times,
                count = result.Masters.Count,
                detailCount = result.Details.Count,
                modelCount = result.Models.Count,
                masters = result.Masters,
                details = result.Details,
                models = result.Models
            });
        }).RequireAuthorization();

        // Lưu tạo mới / sửa kế hoạch bán lẻ (port 1:1 Rpt_PlanRetail_Create & _Update với carry-forward + 3 công thức tỷ lệ)
        app.MapPost("/api/mod/reports/plan-retail/save", async (
            PlanRetailWave2SaveDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal user, string? userDealerCode) =>
        {
            var (isHtc, effUserDealer) = ResolveDealerScope(user, userDealerCode);
            var dealer = Clean(dto.DealerCode)?.ToUpperInvariant();
            var month = NormalizeYearMonth(dto.PlanMonth);
            var times = Clean(dto.PlanTimes);

            if (dealer is null)
                return Results.BadRequest(new { error = "ErrHTC.Rpt_PlanRetail_Create", message = "Mã đại lý (DealerCode) bắt buộc nhập!" });
            if (!isHtc && !string.Equals(dealer, effUserDealer, StringComparison.OrdinalIgnoreCase))
                return Results.Json(new
                {
                    error = "ErrHTC.CommonAppData_MstDealerCannotAccess",
                    message = $"Đại lý {effUserDealer} không có quyền lưu kế hoạch bán lẻ của đại lý {dealer}!"
                }, statusCode: 403);
            if (string.IsNullOrWhiteSpace(month) || !Regex.IsMatch(month, @"^\d{4}-\d{2}$"))
                return Results.BadRequest(new { error = "ErrHTC.Rpt_PlanRetail_Create", message = "Tháng dự kiến (PlanMonth) phải theo định dạng YYYY-MM!" });
            if (times is null || times is not ("1" or "2" or "3" or "4" or "5" or "6"))
                return Results.BadRequest(new { error = "ErrHTC.Rpt_PlanRetail_Create", message = "Dự kiến lần (PlanTimes) phải từ 1 đến 6!" });

            var who = user.Identity?.Name ?? "system";
            var now = DateTime.Now;
            PlanRetail? header;

            if (dto.Id is > 0)
            {
                header = await db.PlanRetails.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == dto.Id.Value);
                if (header is null)
                    return Results.NotFound(new { error = "ErrHTC.Rpt_PlanRetail_CheckDB_PlanRetailNotFound", message = "Không tìm thấy kế hoạch bán lẻ!" });
                if (!isHtc && !string.Equals(header.DealerCode, effUserDealer, StringComparison.OrdinalIgnoreCase))
                    return Results.Json(new
                    {
                        error = "ErrHTC.CommonAppData_MstDealerCannotAccess",
                        message = $"Đại lý {effUserDealer} không có quyền sửa kế hoạch bán lẻ của đại lý {header.DealerCode}!"
                    }, statusCode: 403);

                // Guard Rpt_PlanRetail_CheckDB: chỉ cho sửa khi PRStatus thuộc "P, C" (cấm sửa khi "A")
                if (header.PRStatus is not ("P" or "C"))
                    return Results.BadRequest(new
                    {
                        error = "ErrHTC.Rpt_PlanRetail_CheckDB_PRStatusInvalid",
                        message = "Trạng thái dự kiến bán lẻ không hợp lệ! Không được sửa kế hoạch đã duyệt (A).",
                        currentStatus = header.PRStatus
                    });

                // Chống wipe Remark khi partial update
                if (dto.Remark is not null)
                    header.Remark = dto.Remark;
                header.UpdateDTime = now;
                header.UpdateBy = who;
                header.LogLUDateTime = now;
                header.LogLUBy = who;
            }
            else
            {
                if (await db.PlanRetails.AnyAsync(x => x.OrgId == t.OrgId && x.DealerCode == dealer && x.PlanMonth == month && x.PlanTimes == times))
                    return Results.BadRequest(new
                    {
                        error = "ErrHTC.Rpt_PlanRetail_CheckDB_PlanRetailExist",
                        message = $"Kế hoạch bán lẻ tháng {month} lần {times} của đại lý {dealer} đã tồn tại!"
                    });

                header = new PlanRetail
                {
                    OrgId = t.OrgId,
                    DealerCode = dealer,
                    PlanMonth = month,
                    PlanTimes = times,
                    PlanTimesPrev = Clean(dto.PlanTimesPrev),
                    PRStatus = "P",
                    Remark = dto.Remark,
                    CreatedAt = now,
                    CreatedBy = who,
                    LogLUDateTime = now,
                    LogLUBy = who
                };
                db.PlanRetails.Add(header);
                await db.SaveChangesAsync();
            }

            // Carry-forward từ lần kế hoạch ngay trước đã duyệt (A) theo BizHTC.Report.cs:33681-33731
            var prevDict = new Dictionary<string, PlanRetailDtl>(StringComparer.OrdinalIgnoreCase);
            if (int.TryParse(header.PlanTimes, out var curN) && curN > 1)
            {
                var prevTimesStr = (curN - 1).ToString();
                var prevHdr = await db.PlanRetails.FirstOrDefaultAsync(x =>
                    x.OrgId == t.OrgId && x.DealerCode == header.DealerCode && x.PlanMonth == header.PlanMonth
                    && x.PlanTimes == prevTimesStr && x.PRStatus == "A");
                if (prevHdr is not null)
                {
                    var prevDtls = await db.PlanRetailDtls.Where(d => d.OrgId == t.OrgId && d.PlanRetailId == prevHdr.Id).AsNoTracking().ToListAsync();
                    foreach (var pd in prevDtls)
                        prevDict[$"{pd.ModelCode}|{pd.SpecCode}"] = pd;
                }
            }

            if (dto.Lines is not null && dto.Lines.Count > 0)
            {
                var oldDtls = await db.PlanRetailDtls.Where(d => d.OrgId == t.OrgId && d.PlanRetailId == header.Id).ToListAsync();
                var oldModels = await db.PlanRetailModels.Where(m => m.OrgId == t.OrgId && m.PlanRetailId == header.Id).ToListAsync();
                // Bảo toàn BusinessPlanCode cũ theo ModelCode (tránh mất dữ liệu khi cập nhật)
                var oldBpCodeMap = oldModels
                    .Where(m => !string.IsNullOrWhiteSpace(m.ModelCode))
                    .GroupBy(m => m.ModelCode!, StringComparer.OrdinalIgnoreCase)
                    .ToDictionary(g => g.Key, g => g.First().BusinessPlanCode, StringComparer.OrdinalIgnoreCase);
                db.PlanRetailDtls.RemoveRange(oldDtls);
                db.PlanRetailModels.RemoveRange(oldModels);

                var savedDtls = new List<PlanRetailDtl>();
                foreach (var ln in dto.Lines)
                {
                    var mCode = Clean(ln.ModelCode)?.ToUpperInvariant() ?? "";
                    var sCode = Clean(ln.SpecCode)?.ToUpperInvariant() ?? "";
                    if (string.IsNullOrWhiteSpace(mCode) || string.IsNullOrWhiteSpace(sCode)) continue;

                    prevDict.TryGetValue($"{mCode}|{sCode}", out var prev);

                    int p1 = ln.QtyPlan1st ?? 0, p2 = ln.QtyPlan2nd ?? 0, p3 = ln.QtyPlan3rd ?? 0;
                    int p4 = ln.QtyPlan4th ?? 0, p5 = ln.QtyPlan5th ?? 0, p6 = ln.QtyPlan6th ?? 0;
                    int activeQty = (ln.Quantity ?? 0) > 0
                        ? ln.Quantity!.Value
                        : header.PlanTimes switch { "1" => p1, "2" => p2, "3" => p3, "4" => p4, "5" => p5, "6" => p6, _ => 0 };

                    // Gán carry-forward đúng CASE BizHTC.Report.cs:33681-33731
                    if (header.PlanTimes == "1") { p1 = activeQty; p2 = p3 = p4 = p5 = p6 = 0; }
                    else if (header.PlanTimes == "2") { p1 = prev?.QtyPlan1st ?? p1; p2 = activeQty; p3 = p4 = p5 = p6 = 0; }
                    else if (header.PlanTimes == "3") { p1 = prev?.QtyPlan1st ?? p1; p2 = prev?.QtyPlan2nd ?? p2; p3 = activeQty; p4 = p5 = p6 = 0; }
                    else if (header.PlanTimes == "4") { p1 = prev?.QtyPlan1st ?? p1; p2 = prev?.QtyPlan2nd ?? p2; p3 = prev?.QtyPlan3rd ?? p3; p4 = activeQty; p5 = p6 = 0; }
                    else if (header.PlanTimes == "5") { p1 = prev?.QtyPlan1st ?? p1; p2 = prev?.QtyPlan2nd ?? p2; p3 = prev?.QtyPlan3rd ?? p3; p4 = prev?.QtyPlan4th ?? p4; p5 = activeQty; p6 = 0; }
                    else if (header.PlanTimes == "6") { p1 = prev?.QtyPlan1st ?? p1; p2 = prev?.QtyPlan2nd ?? p2; p3 = prev?.QtyPlan3rd ?? p3; p4 = prev?.QtyPlan4th ?? p4; p5 = prev?.QtyPlan5th ?? p5; p6 = activeQty; }

                    var target = ln.QtyCtrSignTarget ?? 0;
                    var newSign = ln.QtyNewSignInMonth ?? 0;
                    var retailed = ln.QtyRetailed ?? 0;
                    var retailCtr = ln.QtyRetailAndCtr ?? 0;

                    // 3 công thức tỷ lệ (%) khớp BizHTC.Report.cs:33732-33774 (Round(..., 1))
                    var newSignPerTarget = (target > 0 && newSign > 0) ? Math.Round(((decimal)newSign / target) * 100m, 1) : 0m;
                    var retailedPerPlan = (activeQty > 0 && retailed > 0) ? Math.Round(((decimal)retailed / activeQty) * 100m, 1) : 0m;
                    var retailAndCtrPerPlan = (activeQty > 0 && retailCtr > 0) ? Math.Round(((decimal)retailCtr / activeQty) * 100m, 1) : 0m;

                    var dtl = new PlanRetailDtl
                    {
                        OrgId = t.OrgId,
                        PlanRetailId = header.Id,
                        ModelCode = mCode,
                        SpecCode = sCode,
                        ColorCode = Clean(ln.ColorCode),
                        Quantity = activeQty,
                        QtyAvailDealer = ln.QtyAvailDealer ?? 0,
                        QtyCtrSignTarget = target,
                        QtyPlan1st = p1,
                        QtyPlan2nd = p2,
                        QtyPlan3rd = p3,
                        QtyPlan4th = p4,
                        QtyPlan5th = p5,
                        QtyPlan6th = p6,
                        QtyNewSignInMonth = newSign,
                        QtyNewSignPerTarget = newSignPerTarget,
                        QtyRetailed = retailed,
                        QtyRetailedPerPlan = retailedPerPlan,
                        QtyRetailAndCtr = retailCtr,
                        QtyRetailAndCtrPerPlan = retailAndCtrPerPlan,
                        LogLUDateTime = now,
                        LogLUBy = who
                    };
                    savedDtls.Add(dtl);
                    db.PlanRetailDtls.Add(dtl);
                }

                // Đồng bộ Rpt_PlanRetailModel theo ModelCode, bảo toàn BusinessPlanCode cũ
                foreach (var g in savedDtls.GroupBy(x => x.ModelCode!))
                {
                    oldBpCodeMap.TryGetValue(g.Key, out var keptBpCode);
                    db.PlanRetailModels.Add(new PlanRetailModel
                    {
                        OrgId = t.OrgId,
                        PlanRetailId = header.Id,
                        ModelCode = g.Key,
                        BusinessPlanCode = keptBpCode,
                        Quantity = g.Sum(x => x.Quantity)
                    });
                }
            }

            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                id = header.Id,
                dealerCode = header.DealerCode,
                planMonth = header.PlanMonth,
                planTimes = header.PlanTimes,
                prStatus = header.PRStatus,
                prStatusName = PlanStatusText(header.PRStatus),
                message = "Lưu kế hoạch bán lẻ thành công!"
            });
        }).RequireAuthorization();

        // Duyệt kế hoạch (port 1:1 Rpt_PlanRetail_Approve — BizHTC.Report.cs:32411, chỉ HTC, cho duyệt từ "P" hoặc "C")
        app.MapPost("/api/mod/reports/plan-retail/{id:long}/approve", async (
            long id, AppDbContext db, ITenantContext t, ClaimsPrincipal user, string? userDealerCode) =>
        {
            var (isHtc, effUserDealer) = ResolveDealerScope(user, userDealerCode);
            if (!isHtc)
                return Results.Json(new
                {
                    error = "ErrHTC.CommonHTCDirectRequired",
                    message = $"Chỉ người dùng HTC mới có quyền duyệt kế hoạch bán lẻ (user hiện tại: {effUserDealer})."
                }, statusCode: 403);

            var h = await db.PlanRetails.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == id);
            if (h is null)
                return Results.NotFound(new { error = "ErrHTC.Rpt_PlanRetail_CheckDB_PlanRetailNotFound", id });

            if (string.IsNullOrWhiteSpace(h.PlanTimes))
                return Results.BadRequest(new { error = "ErrHTC.Rpt_PlanRetail_Approve", message = "Chưa nhập thông tin 'Dự kiến lần'!" });

            // Guard BizHTC.Report.cs:32492: strPRStatusListToCheck = "P, C" (cấm duyệt khi đã "A")
            if (h.PRStatus is not ("P" or "C"))
                return Results.BadRequest(new
                {
                    error = "ErrHTC.Rpt_PlanRetail_CheckDB_PRStatusInvalid",
                    message = "Trạng thái dự kiến bán lẻ không hợp lệ!",
                    currentStatus = h.PRStatus
                });

            var who = user.Identity?.Name ?? "system";
            var now = DateTime.Now;
            h.PRStatus = "A";
            h.ApprovedDate = now;
            h.ApprovedBy = who;
            h.LogLUDateTime = now;
            h.LogLUBy = who;
            await db.SaveChangesAsync();

            return Results.Ok(new
            {
                id = h.Id,
                dealerCode = h.DealerCode,
                planMonth = h.PlanMonth,
                planTimes = h.PlanTimes,
                prStatus = h.PRStatus,
                prStatusName = PlanStatusText(h.PRStatus),
                approveDTime = h.ApprovedDate?.ToString("yyyy-MM-dd HH:mm:ss"),
                approveBy = h.ApprovedBy,
                message = "Duyệt thành công!"
            });
        }).RequireAuthorization();

        // Từ chối kế hoạch (port 1:1 Rpt_PlanRetail_Cancel — BizHTC.Report.cs:32667, chỉ HTC, CHỈ từ "P")
        app.MapPost("/api/mod/reports/plan-retail/{id:long}/reject", async (
            long id, AppDbContext db, ITenantContext t, ClaimsPrincipal user, string? userDealerCode) =>
        {
            var (isHtc, effUserDealer) = ResolveDealerScope(user, userDealerCode);
            if (!isHtc)
                return Results.Json(new
                {
                    error = "ErrHTC.CommonHTCDirectRequired",
                    message = $"Chỉ người dùng HTC mới có quyền từ chối kế hoạch bán lẻ (user hiện tại: {effUserDealer})."
                }, statusCode: 403);

            var h = await db.PlanRetails.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == id);
            if (h is null)
                return Results.NotFound(new { error = "ErrHTC.Rpt_PlanRetail_CheckDB_PlanRetailNotFound", id });

            // Guard BizHTC.Report.cs:32748: strPRStatusListToCheck = TConst.PRStatus.Pending ("P")
            if (h.PRStatus != "P")
                return Results.BadRequest(new
                {
                    error = "ErrHTC.Rpt_PlanRetail_CheckDB_PRStatusInvalid",
                    message = "Dự kiến bán lẻ không hợp lệ! Chỉ được từ chối kế hoạch đang ở trạng thái Mới tạo (P).",
                    currentStatus = h.PRStatus
                });

            var who = user.Identity?.Name ?? "system";
            var now = DateTime.Now;
            h.PRStatus = "C";
            h.CancelDate = now;
            h.CancelBy = who;
            h.LogLUDateTime = now;
            h.LogLUBy = who;
            await db.SaveChangesAsync();

            return Results.Ok(new
            {
                id = h.Id,
                dealerCode = h.DealerCode,
                planMonth = h.PlanMonth,
                planTimes = h.PlanTimes,
                prStatus = h.PRStatus,
                prStatusName = PlanStatusText(h.PRStatus),
                cancelDTime = h.CancelDate?.ToString("yyyy-MM-dd HH:mm:ss"),
                cancelBy = h.CancelBy,
                message = "Từ chối thành công!"
            });
        }).RequireAuthorization();

        // Bỏ duyệt kế hoạch (port 1:1 Rpt_PlanRetail_UpApprove — BizHTC.Report.cs:32923, chỉ HTC, CHỈ từ "A" -> về "P")
        app.MapPost("/api/mod/reports/plan-retail/{id:long}/unapprove", async (
            long id, AppDbContext db, ITenantContext t, ClaimsPrincipal user, string? userDealerCode) =>
        {
            var (isHtc, effUserDealer) = ResolveDealerScope(user, userDealerCode);
            if (!isHtc)
                return Results.Json(new
                {
                    error = "ErrHTC.CommonHTCDirectRequired",
                    message = $"Chỉ người dùng HTC mới có quyền bỏ duyệt kế hoạch bán lẻ (user hiện tại: {effUserDealer})."
                }, statusCode: 403);

            var h = await db.PlanRetails.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == id);
            if (h is null)
                return Results.NotFound(new { error = "ErrHTC.Rpt_PlanRetail_CheckDB_PlanRetailNotFound", id });

            // Guard BizHTC.Report.cs:33007: strPRStatusListToCheck = TConst.PRStatus.Approve ("A")
            if (h.PRStatus != "A")
                return Results.BadRequest(new
                {
                    error = "ErrHTC.Rpt_PlanRetail_CheckDB_PRStatusInvalid",
                    message = "Dự kiến bán lẻ không hợp lệ! Chỉ được bỏ duyệt kế hoạch đã duyệt (A).",
                    currentStatus = h.PRStatus
                });

            var who = user.Identity?.Name ?? "system";
            var now = DateTime.Now;
            h.PRStatus = "P";
            h.CancelDate = now;
            h.CancelBy = who;
            h.LogLUDateTime = now;
            h.LogLUBy = who;
            await db.SaveChangesAsync();

            return Results.Ok(new
            {
                id = h.Id,
                dealerCode = h.DealerCode,
                planMonth = h.PlanMonth,
                planTimes = h.PlanTimes,
                prStatus = h.PRStatus,
                prStatusName = PlanStatusText(h.PRStatus),
                message = "Bỏ duyệt thành công!"
            });
        }).RequireAuthorization();

        // =========================================================================
        // CỤM W2-3: BÁO CÁO PIVOT DỰ KIẾN BÁN LẺ — FrmRpt_Pivot_PlanRetail.cs
        // Nguồn: FrmRpt_Pivot_PlanRetail.cs + Designer.cs (RowArea: ModelCode/SpecDescription; ColumnArea: Area/Dealer)
        // =========================================================================

        app.MapGet("/api/mod/reports/pivot-plan-retail", async (
            AppDbContext db, ITenantContext t, ClaimsPrincipal user,
            string? planMonth,
            string? dealerCode,
            string? areaCode,
            string? htcStaffInCharge,
            string? modelCode,
            string? specCode,
            string? planTimes,
            string? metric,
            string? userDealerCode) =>
        {
            var normMonth = NormalizeYearMonth(planMonth);
            if (string.IsNullOrWhiteSpace(normMonth) || !Regex.IsMatch(normMonth, @"^\d{4}-\d{2}$"))
                return Results.BadRequest(new
                {
                    error = "ErrHTC.Rpt_Pivot_PlanRetail_InvalidMonth",
                    message = "Tháng dự kiến bắt buộc phải nhập đúng định dạng YYYY-MM!"
                });

            var (isHtc, effUserDealer) = ResolveDealerScope(user, userDealerCode);
            var effDealer = isHtc ? Clean(dealerCode)?.ToUpperInvariant() : effUserDealer;
            var effArea = Clean(areaCode)?.ToUpperInvariant();
            var effStaff = Clean(htcStaffInCharge);
            if (string.Equals(effStaff, "Tất cả", StringComparison.OrdinalIgnoreCase)) effStaff = null;
            var effModel = Clean(modelCode)?.ToUpperInvariant();
            var effSpec = Clean(specCode)?.ToUpperInvariant();
            var effTimes = Clean(planTimes);
            var effMetric = (Clean(metric) ?? "Quantity").Trim();

            var core = await QueryPlanRetailCoreAsync(
                db, t.OrgId, normMonth, effTimes, effDealer, effArea, effStaff, null,
                null, null, null, null, effModel, effSpec);

            // Khi không truyền planTimes cụ thể: lấy lần lập cao nhất (latest PlanTimes) cho mỗi Đại lý trong tháng
            var latestMasterIds = effTimes is not null
                ? core.Masters.Select(m => m.Id).ToHashSet()
                : core.Masters
                    .GroupBy(m => m.DealerCode, StringComparer.OrdinalIgnoreCase)
                    .Select(g => g.OrderByDescending(x => int.TryParse(x.PlanTimes, out var pt) ? pt : 0).ThenByDescending(x => x.Id).First().Id)
                    .ToHashSet();

            var filteredDetails = core.Details.Where(d => latestMasterIds.Contains(d.PlanRetailId)).ToList();

            static decimal PickMetric(PlanRetailDtlRow d, string m) => m.ToLowerInvariant() switch
            {
                "qtyplan1st" => d.QtyPlan1st,
                "qtyplan2nd" => d.QtyPlan2nd,
                "qtyplan3rd" => d.QtyPlan3rd,
                "qtyplan4th" => d.QtyPlan4th,
                "qtyplan5th" => d.QtyPlan5th,
                "qtyplan6th" => d.QtyPlan6th,
                "qtyretailed" => d.QtyRetailed,
                "qtyretailandctr" => d.QtyRetailAndCtr,
                "qtyctrsigntarget" => d.QtyCtrSignTarget,
                "qtynewsigninmonth" => d.QtyNewSignInMonth,
                "qtyavaildealer" => d.QtyAvailDealer,
                _ => d.Quantity
            };

            // Cột Pivot (Vùng đại lý cấp 2 -> Đại lý)
            var dealerCols = filteredDetails
                .GroupBy(d => d.DealerCode, StringComparer.OrdinalIgnoreCase)
                .Select(g =>
                {
                    var first = g.First();
                    return new
                    {
                        dealerCode = first.DealerCode,
                        dealerName = first.DealerName,
                        areaCode = first.AreaCode,
                        areaName = first.AreaName,
                        planTimes = first.PlanTimes
                    };
                })
                .OrderBy(c => c.areaCode)
                .ThenBy(c => c.dealerCode)
                .ToList();

            // Dòng Pivot (RowArea: ModelCode -> SpecCode / SpecDescription)
            var pivotRows = filteredDetails
                .GroupBy(d => new { d.ModelCode, d.ModelName, d.SpecCode, d.SpecDescription })
                .OrderBy(g => g.Key.ModelCode)
                .ThenBy(g => g.Key.SpecCode)
                .Select(g =>
                {
                    var byDealer = new Dictionary<string, decimal>(StringComparer.OrdinalIgnoreCase);
                    decimal rowTotal = 0m;
                    foreach (var col in dealerCols)
                    {
                        var val = g.Where(x => string.Equals(x.DealerCode, col.dealerCode, StringComparison.OrdinalIgnoreCase))
                                   .Sum(x => PickMetric(x, effMetric));
                        byDealer[col.dealerCode] = val;
                        rowTotal += val;
                    }
                    return new
                    {
                        modelCode = g.Key.ModelCode,
                        modelName = g.Key.ModelName,
                        specCode = g.Key.SpecCode,
                        specDescription = g.Key.SpecDescription,
                        monthYear = normMonth,
                        values = byDealer,
                        rowTotal
                    };
                })
                .ToList();

            // Tổng con theo Model
            var modelSubtotals = pivotRows
                .GroupBy(r => new { r.modelCode, r.modelName })
                .Select(g =>
                {
                    var byDealer = new Dictionary<string, decimal>(StringComparer.OrdinalIgnoreCase);
                    decimal total = 0m;
                    foreach (var col in dealerCols)
                    {
                        var v = g.Sum(r => r.values.TryGetValue(col.dealerCode, out var x) ? x : 0m);
                        byDealer[col.dealerCode] = v;
                        total += v;
                    }
                    return new { g.Key.modelCode, g.Key.modelName, values = byDealer, total };
                })
                .ToList();

            // Tổng cột theo Đại lý & Vùng
            var columnTotals = new Dictionary<string, decimal>(StringComparer.OrdinalIgnoreCase);
            foreach (var col in dealerCols)
                columnTotals[col.dealerCode] = pivotRows.Sum(r => r.values.TryGetValue(col.dealerCode, out var x) ? x : 0m);

            var areaTotals = dealerCols
                .GroupBy(c => new { c.areaCode, c.areaName })
                .Select(g => new
                {
                    g.Key.areaCode,
                    g.Key.areaName,
                    dealerCount = g.Count(),
                    total = g.Sum(c => columnTotals.TryGetValue(c.dealerCode, out var x) ? x : 0m)
                })
                .ToList();

            var grandTotal = columnTotals.Values.Sum();

            return Results.Ok(new
            {
                isHtc,
                userDealerCode = effUserDealer ?? "HTC",
                planMonth = normMonth,
                planTimes = effTimes ?? "LATEST",
                metric = effMetric,
                columnCount = dealerCols.Count,
                rowCount = pivotRows.Count,
                columns = dealerCols,
                rows = pivotRows,
                modelSubtotals,
                areaTotals,
                columnTotals,
                grandTotal,
                flatDetails = filteredDetails
            });
        }).RequireAuthorization();

        // =========================================================================
        // CỤM W2-4: BÁO CÁO TỔNG HỢP KPI DỊCH VỤ — FrmReportCollectiveDisplay_KPI.cs
        // Nguồn LIVE: DBSerReportKPI.FormattedRptKPIGet -> BizCarSv.Service.Report.cs:4199-4490
        // Bảng: Rpt_KPI (RptKpiLegacy) + Mst_Dealer (FlagDealerHTC = '1') + Sys_User
        // =========================================================================

        app.MapGet("/api/mod/reports/collective-kpi/dealers", async (AppDbContext db, ITenantContext t) =>
        {
            // Nguồn: dealerCollection.GetAllDealerOfHTC() & join dl.FlagDealerHTC = '1'
            var allDealers = await db.Dealers
                .Where(d => d.OrgId == t.OrgId && (d.FlagActive == "1" || d.Status == "1"))
                .OrderBy(d => d.DealerCode)
                .AsNoTracking().ToListAsync();

            var htcDealers = allDealers.Where(d => d.FlagDealerHTC == "1").ToList();
            var list = htcDealers.Count > 0 ? htcDealers : allDealers;

            return Results.Ok(new
            {
                count = list.Count,
                strictHtcFlagCount = htcDealers.Count,
                dealers = list.Select(d => new
                {
                    d.DealerCode,
                    d.DealerName,
                    d.CompanyAddress,
                    flagDealerHTC = d.FlagDealerHTC ?? "0"
                })
            });
        }).RequireAuthorization();

        app.MapGet("/api/mod/reports/collective-kpi", async (
            AppDbContext db, ITenantContext t,
            string? dealerCode,
            string? rptYear,
            string? rptMonth) =>
        {
            // 3 Guard nguồn từ FrmReportCollectiveDisplay_KPI.CheckField() (dòng 268-297)
            var dealer = Clean(dealerCode)?.ToUpperInvariant();
            if (dealer is null)
                return Results.BadRequest(new
                {
                    error = "ErrCarSv.Ser_FormattedRptKPI_Get",
                    message = "Bạn chưa chọn Đại lý. Hãy chọn Đại lý bạn muốn xem báo cáo KPI."
                });

            var yrRaw = Clean(rptYear);
            if (yrRaw is null || !Regex.IsMatch(yrRaw, @"^\d{4}$") || !int.TryParse(yrRaw, out var yrNum) || yrNum < 1900)
                return Results.BadRequest(new
                {
                    error = "ErrCarSv.Ser_FormattedRptKPI_Get",
                    message = "Năm không đúng định dạng."
                });

            var serverNow = DateTime.Now;
            var dtDate = new DateTime(yrNum, 1, 1);
            var dtNowServer = new DateTime(serverNow.Year, serverNow.Month, 1);
            if (dtDate > dtNowServer)
                return Results.BadRequest(new
                {
                    error = "ErrCarSv.Ser_FormattedRptKPI_Get",
                    message = "Năm được nhập vượt quá năm hiện tại."
                });

            // Kiểm tra đại lý (join Mst_Dealer với FlagDealerHTC = '1' khi có dữ liệu FlagDealerHTC)
            var dealerEntity = await db.Dealers
                .FirstOrDefaultAsync(d => d.OrgId == t.OrgId && d.DealerCode == dealer);
            var anyHtcFlag = await db.Dealers.AnyAsync(d => d.OrgId == t.OrgId && d.FlagDealerHTC == "1");
            if (dealerEntity is not null && anyHtcFlag && dealerEntity.FlagDealerHTC != "1")
                return Results.BadRequest(new
                {
                    error = "ErrCarSv.Ser_FormattedRptKPI_Get",
                    message = $"Đại lý '{dealer}' không thuộc mạng lưới đại lý HTC (FlagDealerHTC != '1')."
                });

            // Lọc exact "=" theo DealerCode, RptYear, Status = "1" (Constants.Flag.Active) và tùy chọn RptMonth
            var q = db.RptKpiLegacies.Where(x =>
                x.OrgId == t.OrgId
                && x.DealerCode == dealer
                && x.RptYear == yrRaw
                && (x.Status == "1" || x.Status == null));

            var monthFilter = Clean(rptMonth);
            if (monthFilter is not null)
            {
                var mNorm = int.TryParse(monthFilter, out var mn) ? mn.ToString() : monthFilter;
                q = q.Where(x => x.RptMonth == mNorm || x.RptMonth == monthFilter);
            }

            var rawRows = await q.AsNoTracking().ToListAsync();
            var users = await db.SysUsers
                .Where(u => u.OrgId == t.OrgId)
                .AsNoTracking().ToListAsync();

            var byMonth = new Dictionary<int, RptKpiLegacy>();
            foreach (var r in rawRows.OrderBy(x => int.TryParse(x.RptMonth, out var m) ? m : 99).ThenByDescending(x => x.Id))
            {
                if (int.TryParse(r.RptMonth, out var m) && m >= 1 && m <= 12 && !byMonth.ContainsKey(m))
                    byMonth[m] = r;
            }

            if (byMonth.Count == 0)
            {
                return Results.Ok(new
                {
                    dealerCode = dealer,
                    dealerName = dealerEntity?.DealerName ?? dealer,
                    companyAddress = dealerEntity?.CompanyAddress ?? "",
                    rptYear = yrRaw,
                    hasData = false,
                    message = "Không có dữ liệu.",
                    missingMonthsBeforeCurrent = Array.Empty<int>(),
                    months = Array.Empty<object>(),
                    total = (object?)null
                });
            }

            // Tính đúng 11 công thức SQL nguồn (BizCarSv.Service.Report.cs:4406-4417) + pad đủ 12 tháng + cột TOTAL (:4231-4295)
            decimal lastEmployeeNumber = 0m;
            decimal lastCavityNumber = 0m;
            decimal sumCountCarGJ = 0m, sumCountCarBP = 0m, sumCountCarService = 0m;
            decimal sumAmountGJ = 0m, sumAmountBP = 0m, sumAmountService = 0m;
            decimal sumAmountPart = 0m, sumAmountWork = 0m, sumHourWork = 0m;

            decimal sumAdvisory = 0m, sumEnginer = 0m, sumEnginerBP = 0m, sumStaffOther = 0m;
            decimal sumCavRO = 0m, sumCavBP = 0m, sumCavPark = 0m;
            decimal sumPayGJ = 0m, sumWarrGJ = 0m, sumLocGJ = 0m, sumRepGJ = 0m, sumOthGJ = 0m;
            decimal sumPayBP = 0m, sumWarrBP = 0m, sumInsBP = 0m, sumLocBP = 0m, sumRepBP = 0m, sumOthBP = 0m;
            decimal sumAmtGJPay = 0m, sumAmtGJWarr = 0m, sumAmtGJLoc = 0m;
            decimal sumAmtBPPay = 0m, sumAmtBPWarr = 0m, sumAmtBPLoc = 0m, sumAmtBPIns = 0m;
            decimal sumAmtPartRO = 0m, sumAmtPartSO = 0m, sumAmtOill = 0m;
            decimal sumAmtSvcGJ = 0m, sumAmtSvcBP = 0m;
            decimal sumHourGJ = 0m, sumHourBP = 0m;

            int maxSavedMonth = 0;
            DateTime? maxCreatedDate = null;
            string maxCreatorName = "";
            var missingBeforeCurrent = new List<int>();
            var months = new List<object>();

            for (int m = 1; m <= 12; m++)
            {
                if (byMonth.TryGetValue(m, out var r))
                {
                    var advisory = r.AdvisoryNumber ?? 0m;
                    var enginer = r.EnginerNumber ?? 0m;
                    var enginerBP = r.EnginerBP ?? 0m;
                    var staffOrther = r.StaffOrther ?? 0m;

                    var cavRO = r.CavityRONumber ?? 0m;
                    var cavBP = r.CavityBPNumber ?? 0m;
                    var cavPark = r.CavityParkingNumber ?? 0m;

                    var payGJ = r.CountPaymentGJ ?? 0m;
                    var warrGJ = r.CountWarrantyGJ ?? 0m;
                    var locGJ = r.CountLocalGJ ?? 0m;
                    var repGJ = r.CountRepairedGJ ?? 0m;
                    var othGJ = r.CountOtherGJ ?? 0m;

                    var payBP = r.CountPaymentBP ?? 0m;
                    var warrBP = r.CountWarrantyBP ?? 0m;
                    var insBP = r.CountInsurancePaymentBP ?? 0m;
                    var locBP = r.CountLocalBP ?? 0m;
                    var repBP = r.CountRepairedBP ?? 0m;
                    var othBP = r.CountOrtherBP ?? 0m;

                    var amtGJPay = r.AmountGJPayment ?? 0m;
                    var amtGJWarr = r.AmountGJWarranty ?? 0m;
                    var amtGJLoc = r.AmountGJLocal ?? 0m;

                    var amtBPPay = r.AmountBPPayment ?? 0m;
                    var amtBPWarr = r.AmountBPWarranty ?? 0m;
                    var amtBPLoc = r.AmountBPLocal ?? 0m;
                    var amtBPIns = r.AmountBPPaymentInsurance ?? 0m;

                    var amtPartRO = r.AmountPartRO ?? 0m;
                    var amtPartSO = r.AmountPartSO ?? 0m;
                    var amtOill = r.AmountOill ?? 0m;

                    var amtSvcGJ = r.AmountServiceGJ ?? 0m;
                    var amtSvcBP = r.AmountServiceBP ?? 0m;

                    var hrGJ = r.HourGJ ?? 0m;
                    var hrBP = r.HourBP ?? 0m;

                    // 11 công thức chuẩn SQL BizCarSv.Service.Report.cs:4406-4416
                    var employeeNumber = enginer + advisory + enginerBP + staffOrther;
                    var cavityNumber = cavRO + cavBP + cavPark;
                    var countCarGJ = payGJ + warrGJ + locGJ;
                    var countCarBP = payBP + warrBP + locBP + insBP;
                    var countCarService = countCarGJ + countCarBP;
                    var amountGJ = amtGJWarr + amtGJLoc + amtGJPay;
                    var amountBP = amtBPPay + amtBPWarr + amtBPIns + amtBPLoc;
                    var amountService = amountGJ + amountBP;
                    var amountPart = amtPartRO + amtPartSO + amtOill;
                    var amountWork = amtSvcGJ + amtSvcBP;
                    var hourWork = Math.Round(hrGJ + hrBP, 2);

                    // Quy tắc TOTAL nguồn (:4256-4266):
                    // EmployeeNumber & CavityNumber lấy GIÁ TRỊ THÁNG CÓ DỮ LIỆU CUỐI CÙNG (không cộng dồn!)
                    lastEmployeeNumber = employeeNumber;
                    lastCavityNumber = cavityNumber;
                    sumAdvisory = advisory; sumEnginer = enginer; sumEnginerBP = enginerBP; sumStaffOther = staffOrther;
                    sumCavRO = cavRO; sumCavBP = cavBP; sumCavPark = cavPark;

                    // Các chỉ tiêu lượt xe, doanh thu, giờ công CỘNG DỒN qua các tháng
                    sumCountCarGJ += countCarGJ;
                    sumCountCarBP += countCarBP;
                    sumCountCarService += countCarService;
                    sumAmountGJ += amountGJ;
                    sumAmountBP += amountBP;
                    sumAmountService += amountService;
                    sumAmountPart += amountPart;
                    sumAmountWork += amountWork;
                    sumHourWork += hourWork;

                    sumPayGJ += payGJ; sumWarrGJ += warrGJ; sumLocGJ += locGJ; sumRepGJ += repGJ; sumOthGJ += othGJ;
                    sumPayBP += payBP; sumWarrBP += warrBP; sumInsBP += insBP; sumLocBP += locBP; sumRepBP += repBP; sumOthBP += othBP;
                    sumAmtGJPay += amtGJPay; sumAmtGJWarr += amtGJWarr; sumAmtGJLoc += amtGJLoc;
                    sumAmtBPPay += amtBPPay; sumAmtBPWarr += amtBPWarr; sumAmtBPLoc += amtBPLoc; sumAmtBPIns += amtBPIns;
                    sumAmtPartRO += amtPartRO; sumAmtPartSO += amtPartSO; sumAmtOill += amtOill;
                    sumAmtSvcGJ += amtSvcGJ; sumAmtSvcBP += amtSvcBP;
                    sumHourGJ += hrGJ; sumHourBP += hrBP;

                    var usr = users.FirstOrDefault(u =>
                            string.Equals(u.UserCode, r.RptBy, StringComparison.OrdinalIgnoreCase)
                            && string.Equals(u.DealerCode, r.DealerCode, StringComparison.OrdinalIgnoreCase))
                        ?? users.FirstOrDefault(u => string.Equals(u.UserCode, r.RptBy, StringComparison.OrdinalIgnoreCase));
                    if (m > maxSavedMonth)
                    {
                        maxSavedMonth = m;
                        maxCreatedDate = r.CreatedDate;
                        maxCreatorName = usr?.UserName ?? r.RptBy ?? "";
                    }

                    months.Add(new
                    {
                        autoID = r.AutoID ?? r.Id.ToString(),
                        dealerCode = dealer,
                        rptYear = yrRaw,
                        rptMonth = m.ToString(),
                        rptMonthText = $"Tháng {m}",
                        rptBy = r.RptBy ?? "",
                        userName = usr?.UserName ?? r.RptBy ?? "",
                        status = r.Status ?? "1",
                        createdDate = r.CreatedDate?.ToString("yyyy-MM-dd HH:mm:ss"),
                        isMissing = false,
                        // I. Nhân sự
                        employeeNumber,
                        advisoryNumber = advisory,
                        enginerNumber = enginer,
                        enginerBP,
                        staffOrther,
                        // II. Khoang
                        cavityNumber,
                        cavityRONumber = cavRO,
                        cavityBPNumber = cavBP,
                        cavityParkingNumber = cavPark,
                        // B.1 Lượt xe dịch vụ
                        countCarService,
                        countCarGJ,
                        countPaymentGJ = payGJ,
                        countWarrantyGJ = warrGJ,
                        countLocalGJ = locGJ,
                        countRepairedGJ = repGJ,
                        countOtherGJ = othGJ,
                        countCarBP,
                        countPaymentBP = payBP,
                        countWarrantyBP = warrBP,
                        countInsurancePaymentBP = insBP,
                        countLocalBP = locBP,
                        countRepairedBP = repBP,
                        countOrtherBP = othBP,
                        // B.2 Doanh thu dịch vụ
                        amountService,
                        amountGJ,
                        amountGJPayment = amtGJPay,
                        amountGJWarranty = amtGJWarr,
                        amountGJLocal = amtGJLoc,
                        amountBP,
                        amountBPPayment = amtBPPay,
                        amountBPWarranty = amtBPWarr,
                        amountBPLocal = amtBPLoc,
                        amountBPPaymentInsurance = amtBPIns,
                        // B.3 Doanh thu phụ tùng, dầu nhớt
                        amountPart,
                        amountPartRO = amtPartRO,
                        amountPartSO = amtPartSO,
                        amountOill = amtOill,
                        // B.4 Doanh thu công lao động
                        amountWork,
                        amountServiceGJ = amtSvcGJ,
                        amountServiceBP = amtSvcBP,
                        // B.5 Giờ công thực tế
                        hourWork,
                        hourGJ = Math.Round(hrGJ, 2),
                        hourBP = Math.Round(hrBP, 2)
                    });
                }
                else
                {
                    // Tháng thiếu dữ liệu trước tháng hiện tại của năm hiện tại (FrmReportCollectiveDisplay_KPI.cs:408)
                    if (yrNum < serverNow.Year || m < serverNow.Month)
                        missingBeforeCurrent.Add(m);

                    months.Add(new
                    {
                        autoID = "",
                        dealerCode = dealer,
                        rptYear = yrRaw,
                        rptMonth = m.ToString(),
                        rptMonthText = $"Tháng {m}",
                        rptBy = "",
                        userName = "",
                        status = "",
                        createdDate = (string?)null,
                        isMissing = true,
                        employeeNumber = (decimal?)null,
                        advisoryNumber = (decimal?)null,
                        enginerNumber = (decimal?)null,
                        enginerBP = (decimal?)null,
                        staffOrther = (decimal?)null,
                        cavityNumber = (decimal?)null,
                        cavityRONumber = (decimal?)null,
                        cavityBPNumber = (decimal?)null,
                        cavityParkingNumber = (decimal?)null,
                        countCarService = (decimal?)null,
                        countCarGJ = (decimal?)null,
                        countPaymentGJ = (decimal?)null,
                        countWarrantyGJ = (decimal?)null,
                        countLocalGJ = (decimal?)null,
                        countRepairedGJ = (decimal?)null,
                        countOtherGJ = (decimal?)null,
                        countCarBP = (decimal?)null,
                        countPaymentBP = (decimal?)null,
                        countWarrantyBP = (decimal?)null,
                        countInsurancePaymentBP = (decimal?)null,
                        countLocalBP = (decimal?)null,
                        countRepairedBP = (decimal?)null,
                        countOrtherBP = (decimal?)null,
                        amountService = (decimal?)null,
                        amountGJ = (decimal?)null,
                        amountGJPayment = (decimal?)null,
                        amountGJWarranty = (decimal?)null,
                        amountGJLocal = (decimal?)null,
                        amountBP = (decimal?)null,
                        amountBPPayment = (decimal?)null,
                        amountBPWarranty = (decimal?)null,
                        amountBPLocal = (decimal?)null,
                        amountBPPaymentInsurance = (decimal?)null,
                        amountPart = (decimal?)null,
                        amountPartRO = (decimal?)null,
                        amountPartSO = (decimal?)null,
                        amountOill = (decimal?)null,
                        amountWork = (decimal?)null,
                        amountServiceGJ = (decimal?)null,
                        amountServiceBP = (decimal?)null,
                        hourWork = (decimal?)null,
                        hourGJ = (decimal?)null,
                        hourBP = (decimal?)null
                    });
                }
            }

            var totalRow = new
            {
                autoID = "TOTAL",
                dealerCode = dealer,
                rptYear = yrRaw,
                rptMonth = "0",
                rptMonthText = "TOTAL",
                rptBy = "",
                userName = maxCreatorName,
                status = "1",
                createdDate = maxCreatedDate?.ToString("yyyy-MM-dd HH:mm:ss"),
                isMissing = false,
                employeeNumber = lastEmployeeNumber,
                advisoryNumber = sumAdvisory,
                enginerNumber = sumEnginer,
                enginerBP = sumEnginerBP,
                staffOrther = sumStaffOther,
                cavityNumber = lastCavityNumber,
                cavityRONumber = sumCavRO,
                cavityBPNumber = sumCavBP,
                cavityParkingNumber = sumCavPark,
                countCarService = sumCountCarService,
                countCarGJ = sumCountCarGJ,
                countPaymentGJ = sumPayGJ,
                countWarrantyGJ = sumWarrGJ,
                countLocalGJ = sumLocGJ,
                countRepairedGJ = sumRepGJ,
                countOtherGJ = sumOthGJ,
                countCarBP = sumCountCarBP,
                countPaymentBP = sumPayBP,
                countWarrantyBP = sumWarrBP,
                countInsurancePaymentBP = sumInsBP,
                countLocalBP = sumLocBP,
                countRepairedBP = sumRepBP,
                countOrtherBP = sumOthBP,
                amountService = sumAmountService,
                amountGJ = sumAmountGJ,
                amountGJPayment = sumAmtGJPay,
                amountGJWarranty = sumAmtGJWarr,
                amountGJLocal = sumAmtGJLoc,
                amountBP = sumAmountBP,
                amountBPPayment = sumAmtBPPay,
                amountBPWarranty = sumAmtBPWarr,
                amountBPLocal = sumAmtBPLoc,
                amountBPPaymentInsurance = sumAmtBPIns,
                amountPart = sumAmountPart,
                amountPartRO = sumAmtPartRO,
                amountPartSO = sumAmtPartSO,
                amountOill = sumAmtOill,
                amountWork = sumAmountWork,
                amountServiceGJ = sumAmtSvcGJ,
                amountServiceBP = sumAmtSvcBP,
                hourWork = Math.Round(sumHourWork, 2),
                hourGJ = Math.Round(sumHourGJ, 2),
                hourBP = Math.Round(sumHourBP, 2)
            };

            months.Add(totalRow);

            return Results.Ok(new
            {
                dealerCode = dealer,
                dealerName = dealerEntity?.DealerName ?? dealer,
                companyAddress = dealerEntity?.CompanyAddress ?? "",
                rptYear = yrRaw,
                hasData = true,
                savedMonthCount = byMonth.Count,
                lastSavedMonth = maxSavedMonth,
                lastCreatedDate = maxCreatedDate?.ToString("yyyy-MM-dd HH:mm:ss"),
                lastCreatorName = maxCreatorName,
                missingMonthsBeforeCurrent = missingBeforeCurrent,
                months,
                total = totalRow
            });
        }).RequireAuthorization();

        // Lưu/cập nhật số liệu KPI tháng cho Rpt_KPI (phục vụ nhập liệu & round-trip verify công thức)
        app.MapPost("/api/mod/reports/collective-kpi/save", async (
            CollectiveKpiSaveDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            var dealer = Clean(dto.DealerCode)?.ToUpperInvariant();
            if (dealer is null)
                return Results.BadRequest(new { error = "ErrCarSv.Ser_RptKPI_Save", message = "Mã đại lý (DealerCode) không được trống." });

            var yr = Clean(dto.RptYear);
            if (yr is null || !Regex.IsMatch(yr, @"^\d{4}$") || !int.TryParse(yr, out var yrNum) || yrNum > DateTime.Now.Year)
                return Results.BadRequest(new { error = "ErrCarSv.Ser_RptKPI_Save", message = "Năm báo cáo không hợp lệ hoặc vượt quá năm hiện tại." });

            var mo = Clean(dto.RptMonth);
            if (mo is null || !int.TryParse(mo, out var moNum) || moNum < 1 || moNum > 12)
                return Results.BadRequest(new { error = "ErrCarSv.Ser_RptKPI_Save", message = "Tháng báo cáo phải từ 1 đến 12." });

            var moStr = moNum.ToString();
            var who = Clean(dto.RptBy) ?? user.Identity?.Name ?? "system";
            var now = DateTime.Now;

            var row = await db.RptKpiLegacies.FirstOrDefaultAsync(x =>
                x.OrgId == t.OrgId && x.DealerCode == dealer && x.RptYear == yr && x.RptMonth == moStr);
            var isNew = row is null;
            if (isNew)
            {
                row = new RptKpiLegacy
                {
                    OrgId = t.OrgId,
                    AutoID = $"KPI-{dealer}-{yr}{moNum:00}",
                    DealerCode = dealer,
                    RptYear = yr,
                    RptMonth = moStr,
                    RptBy = who,
                    Status = Clean(dto.Status) ?? "1",
                    CreatedDate = now,
                    AdvisoryNumber = dto.AdvisoryNumber ?? 0m,
                    EnginerNumber = dto.EnginerNumber ?? 0m,
                    EnginerBP = dto.EnginerBP ?? 0m,
                    StaffOrther = dto.StaffOrther ?? 0m,
                    CavityRONumber = dto.CavityRONumber ?? 0m,
                    CavityBPNumber = dto.CavityBPNumber ?? 0m,
                    CavityParkingNumber = dto.CavityParkingNumber ?? 0m,
                    CountPaymentGJ = dto.CountPaymentGJ ?? 0m,
                    CountWarrantyGJ = dto.CountWarrantyGJ ?? 0m,
                    CountLocalGJ = dto.CountLocalGJ ?? 0m,
                    CountRepairedGJ = dto.CountRepairedGJ ?? 0m,
                    CountOtherGJ = dto.CountOtherGJ ?? 0m,
                    CountPaymentBP = dto.CountPaymentBP ?? 0m,
                    CountWarrantyBP = dto.CountWarrantyBP ?? 0m,
                    CountInsurancePaymentBP = dto.CountInsurancePaymentBP ?? 0m,
                    CountLocalBP = dto.CountLocalBP ?? 0m,
                    CountRepairedBP = dto.CountRepairedBP ?? 0m,
                    CountOrtherBP = dto.CountOrtherBP ?? 0m,
                    AmountGJPayment = dto.AmountGJPayment ?? 0m,
                    AmountGJWarranty = dto.AmountGJWarranty ?? 0m,
                    AmountGJLocal = dto.AmountGJLocal ?? 0m,
                    AmountBPPayment = dto.AmountBPPayment ?? 0m,
                    AmountBPWarranty = dto.AmountBPWarranty ?? 0m,
                    AmountBPLocal = dto.AmountBPLocal ?? 0m,
                    AmountBPPaymentInsurance = dto.AmountBPPaymentInsurance ?? 0m,
                    AmountPartRO = dto.AmountPartRO ?? 0m,
                    AmountPartSO = dto.AmountPartSO ?? 0m,
                    AmountOill = dto.AmountOill ?? 0m,
                    AmountServiceGJ = dto.AmountServiceGJ ?? 0m,
                    AmountServiceBP = dto.AmountServiceBP ?? 0m,
                    HourGJ = dto.HourGJ ?? 0m,
                    HourBP = dto.HourBP ?? 0m
                };
                db.RptKpiLegacies.Add(row);
            }
            else
            {
                // Chống wipe cột khi partial update — chỉ cập nhật trường được gửi lên
                if (Clean(dto.RptBy) is { } rb) row!.RptBy = rb;
                if (Clean(dto.Status) is { } st) row!.Status = st;
                if (dto.AdvisoryNumber.HasValue) row!.AdvisoryNumber = dto.AdvisoryNumber.Value;
                if (dto.EnginerNumber.HasValue) row!.EnginerNumber = dto.EnginerNumber.Value;
                if (dto.EnginerBP.HasValue) row!.EnginerBP = dto.EnginerBP.Value;
                if (dto.StaffOrther.HasValue) row!.StaffOrther = dto.StaffOrther.Value;
                if (dto.CavityRONumber.HasValue) row!.CavityRONumber = dto.CavityRONumber.Value;
                if (dto.CavityBPNumber.HasValue) row!.CavityBPNumber = dto.CavityBPNumber.Value;
                if (dto.CavityParkingNumber.HasValue) row!.CavityParkingNumber = dto.CavityParkingNumber.Value;
                if (dto.CountPaymentGJ.HasValue) row!.CountPaymentGJ = dto.CountPaymentGJ.Value;
                if (dto.CountWarrantyGJ.HasValue) row!.CountWarrantyGJ = dto.CountWarrantyGJ.Value;
                if (dto.CountLocalGJ.HasValue) row!.CountLocalGJ = dto.CountLocalGJ.Value;
                if (dto.CountRepairedGJ.HasValue) row!.CountRepairedGJ = dto.CountRepairedGJ.Value;
                if (dto.CountOtherGJ.HasValue) row!.CountOtherGJ = dto.CountOtherGJ.Value;
                if (dto.CountPaymentBP.HasValue) row!.CountPaymentBP = dto.CountPaymentBP.Value;
                if (dto.CountWarrantyBP.HasValue) row!.CountWarrantyBP = dto.CountWarrantyBP.Value;
                if (dto.CountInsurancePaymentBP.HasValue) row!.CountInsurancePaymentBP = dto.CountInsurancePaymentBP.Value;
                if (dto.CountLocalBP.HasValue) row!.CountLocalBP = dto.CountLocalBP.Value;
                if (dto.CountRepairedBP.HasValue) row!.CountRepairedBP = dto.CountRepairedBP.Value;
                if (dto.CountOrtherBP.HasValue) row!.CountOrtherBP = dto.CountOrtherBP.Value;
                if (dto.AmountGJPayment.HasValue) row!.AmountGJPayment = dto.AmountGJPayment.Value;
                if (dto.AmountGJWarranty.HasValue) row!.AmountGJWarranty = dto.AmountGJWarranty.Value;
                if (dto.AmountGJLocal.HasValue) row!.AmountGJLocal = dto.AmountGJLocal.Value;
                if (dto.AmountBPPayment.HasValue) row!.AmountBPPayment = dto.AmountBPPayment.Value;
                if (dto.AmountBPWarranty.HasValue) row!.AmountBPWarranty = dto.AmountBPWarranty.Value;
                if (dto.AmountBPLocal.HasValue) row!.AmountBPLocal = dto.AmountBPLocal.Value;
                if (dto.AmountBPPaymentInsurance.HasValue) row!.AmountBPPaymentInsurance = dto.AmountBPPaymentInsurance.Value;
                if (dto.AmountPartRO.HasValue) row!.AmountPartRO = dto.AmountPartRO.Value;
                if (dto.AmountPartSO.HasValue) row!.AmountPartSO = dto.AmountPartSO.Value;
                if (dto.AmountOill.HasValue) row!.AmountOill = dto.AmountOill.Value;
                if (dto.AmountServiceGJ.HasValue) row!.AmountServiceGJ = dto.AmountServiceGJ.Value;
                if (dto.AmountServiceBP.HasValue) row!.AmountServiceBP = dto.AmountServiceBP.Value;
                if (dto.HourGJ.HasValue) row!.HourGJ = dto.HourGJ.Value;
                if (dto.HourBP.HasValue) row!.HourBP = dto.HourBP.Value;
            }

            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                id = row.Id,
                autoID = row.AutoID,
                dealerCode = row.DealerCode,
                rptYear = row.RptYear,
                rptMonth = row.RptMonth,
                status = row.Status,
                message = $"Đã lưu dữ liệu KPI tháng {moNum}/{yr} cho đại lý {dealer}."
            });
        }).RequireAuthorization();
    }

    // =========================================================================
    // HELPER CỤM W2-1: Dựng đủ 2 lưới Spec & Model + công thức TBBH chuẩn nguồn
    // =========================================================================
    private static async Task<object> BuildForecast5MPayloadAsync(
        AppDbContext db, Guid orgId, RptDuBaoDatHang5THTMV header)
    {
        var dtls = await db.RptDuBaoDatHang5THTMVDetails
            .Where(d => d.OrgId == orgId && d.RptDBDH5TCode == header.RptDBDH5TCode)
            .OrderBy(d => d.ModelCode).ThenBy(d => d.SpecCode)
            .AsNoTracking().ToListAsync();

        var specs = await db.CarSpecs.Where(s => s.OrgId == orgId).ToListAsync();
        var models = await db.CarModelStds.Where(m => m.OrgId == orgId).ToListAsync();
        var specMap = specs.GroupBy(s => s.SpecCode, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        var modelMap = models.GroupBy(m => m.ModelCode, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

        var baseDate = header.CreatedDate ?? DateTime.Now;
        var captions = new
        {
            prevMonth = baseDate.AddMonths(-1).ToString("yyyy-MM"),
            month1 = baseDate.AddMonths(1).ToString("yyyy-MM"),
            month2 = baseDate.AddMonths(2).ToString("yyyy-MM"),
            month3 = baseDate.AddMonths(3).ToString("yyyy-MM"),
            month4 = baseDate.AddMonths(4).ToString("yyyy-MM"),
            month5 = baseDate.AddMonths(5).ToString("yyyy-MM")
        };

        var specRows = new List<ForecastSpecCalcRow>();
        foreach (var d in dtls)
        {
            var mCode = d.ModelCode ?? "";
            var sCode = d.SpecCode ?? "";
            specMap.TryGetValue(sCode, out var sp);
            modelMap.TryGetValue(mCode, out var md);

            decimal g = d.QtyChoose ?? 0m;
            decimal l = d.TotalStorage ?? ((d.QtyStorageDealer ?? 0m) + (d.QtyBODealer ?? 0m) + (d.QtyStorageHTV ?? 0m) + (d.QtyBOHTMV ?? 0m));
            decimal q = d.QtyPlanMonthN ?? 0m;
            decimal r = d.QtyPlanMonthN1 ?? 0m;
            decimal s = d.QtyPlanMonthN2 ?? 0m;
            decimal tt = d.QtyPlanMonthN3 ?? 0m;
            decimal u = d.QtyPlanMonthN4 ?? 0m;

            // Công thức chuẩn WinForms GridViewModelAndSpec_Calc (FrmRptDatHangHTMV5ThangTiepTheoDetail.cs:721-729)
            decimal totalBhtb = g == 0m ? 0m : Math.Round(l / g, 2);
            decimal tbbhNSys = g == 0m ? 0m : Math.Round((l + q) / g - 3m, 2);
            decimal tbbhN1Sys = g == 0m ? 0m : Math.Round((l + q + r) / g - 4m, 2);
            decimal tbbhN2Sys = g == 0m ? 0m : Math.Round((l + q + r + s) / g - 5m, 2);
            decimal tbbhN3Sys = g == 0m ? 0m : Math.Round((l + q + r + s + tt) / g - 6m, 2);
            decimal tbbhN4Sys = g == 0m ? 0m : Math.Round((l + q + r + s + tt + u) / g - 7m, 2);

            // Công thức SQL Biz gốc (zTemp.Report.cs:14539-14568)
            decimal tbbhN = g == 0m ? 0m : Math.Round((l + q) / g - 3m, 2);
            decimal tbbhN1 = g == 0m ? 0m : Math.Round((l + r) / g - 3m, 2);
            decimal tbbhN2 = g == 0m ? 0m : Math.Round((l + s) / g - 3m, 2);
            decimal tbbhN3 = g == 0m ? 0m : Math.Round((l + tt) / g - 3m, 2);
            decimal tbbhN4 = g == 0m ? 0m : Math.Round((l + u) / g - 3m, 2);

            specRows.Add(new ForecastSpecCalcRow(
                d.Id, header.RptDBDH5TCode, mCode, md?.ModelName ?? mCode, sCode, sp?.SpecDesc ?? sCode,
                d.QtySellCusMonth12 ?? 0m, d.QtySellCusMonth6 ?? 0m, d.QtySellCusMonth3 ?? 0m, d.QtySellCusMonth1 ?? 0m,
                g, d.QtyStorageDealer ?? 0m, d.QtyBODealer ?? 0m, d.QtyStorageHTV ?? 0m, d.QtyBOHTMV ?? 0m,
                l, totalBhtb, q, r, s, tt, u, q + r + s + tt + u,
                tbbhNSys, tbbhN1Sys, tbbhN2Sys, tbbhN3Sys, tbbhN4Sys,
                tbbhN, tbbhN1, tbbhN2, tbbhN3, tbbhN4,
                d.FlagIsMonth ?? header.FlagIsMonth ?? "1"
            ));
        }

        // Lưới Model (Rpt_DuBaoDatHang5THTMVDetailForModel) — tổng hợp theo ModelCode
        var modelRows = specRows
            .GroupBy(x => new { x.ModelCode, x.ModelName })
            .OrderBy(g => g.Key.ModelCode)
            .Select(g =>
            {
                var sumChoose = g.Sum(x => x.QtyChoose);
                var sumStorage = g.Sum(x => x.TotalStorage);
                var sumN = g.Sum(x => x.QtyPlanMonthN);
                var sumN1 = g.Sum(x => x.QtyPlanMonthN1);
                var sumN2 = g.Sum(x => x.QtyPlanMonthN2);
                var sumN3 = g.Sum(x => x.QtyPlanMonthN3);
                var sumN4 = g.Sum(x => x.QtyPlanMonthN4);

                return new
                {
                    rptDBDH5TCode = header.RptDBDH5TCode,
                    modelCode = g.Key.ModelCode,
                    modelName = g.Key.ModelName,
                    specCode = " ",
                    qtySellCusMonth12 = Math.Round(g.Sum(x => x.QtySellCusMonth12), 2),
                    qtySellCusMonth6 = Math.Round(g.Sum(x => x.QtySellCusMonth6), 2),
                    qtySellCusMonth3 = Math.Round(g.Sum(x => x.QtySellCusMonth3), 2),
                    qtySellCusMonth1 = Math.Round(g.Sum(x => x.QtySellCusMonth1), 2),
                    qtyChoose = Math.Round(sumChoose, 2),
                    qtyStorageDealer = Math.Round(g.Sum(x => x.QtyStorageDealer), 2),
                    qtyBODealer = Math.Round(g.Sum(x => x.QtyBODealer), 2),
                    qtyStorageHTV = Math.Round(g.Sum(x => x.QtyStorageHTV), 2),
                    qtyBOHTMV = Math.Round(g.Sum(x => x.QtyBOHTMV), 2),
                    totalStorage = Math.Round(sumStorage, 2),
                    // TotalBHTB cộng từ Spec theo WinForms :764 + md_TotalBHTB theo Biz SQL :14603
                    totalBHTB = Math.Round(g.Sum(x => x.TotalBHTB), 2),
                    md_TotalBHTB = sumChoose == 0m ? 0m : Math.Round(sumStorage / sumChoose, 2),
                    qtyPlanMonthN = Math.Round(sumN, 2),
                    qtyPlanMonthN1 = Math.Round(sumN1, 2),
                    qtyPlanMonthN2 = Math.Round(sumN2, 2),
                    qtyPlanMonthN3 = Math.Round(sumN3, 2),
                    qtyPlanMonthN4 = Math.Round(sumN4, 2),
                    totalPlan5M = Math.Round(sumN + sumN1 + sumN2 + sumN3 + sumN4, 2),
                    qtyTBBHMonthNSys = Math.Round(g.Sum(x => x.QtyTBBHMonthNSys), 2),
                    qtyTBBHMonthN1Sys = Math.Round(g.Sum(x => x.QtyTBBHMonthN1Sys), 2),
                    qtyTBBHMonthN2Sys = Math.Round(g.Sum(x => x.QtyTBBHMonthN2Sys), 2),
                    qtyTBBHMonthN3Sys = Math.Round(g.Sum(x => x.QtyTBBHMonthN3Sys), 2),
                    qtyTBBHMonthN4Sys = Math.Round(g.Sum(x => x.QtyTBBHMonthN4Sys), 2),
                    md_QtyTBBHMonthN = sumChoose == 0m ? 0m : Math.Round((sumStorage + sumN) / sumChoose - 3m, 2),
                    md_QtyTBBHMonthN1 = sumChoose == 0m ? 0m : Math.Round((sumStorage + sumN1) / sumChoose - 3m, 2),
                    md_QtyTBBHMonthN2 = sumChoose == 0m ? 0m : Math.Round((sumStorage + sumN2) / sumChoose - 3m, 2),
                    md_QtyTBBHMonthN3 = sumChoose == 0m ? 0m : Math.Round((sumStorage + sumN3) / sumChoose - 3m, 2),
                    md_QtyTBBHMonthN4 = sumChoose == 0m ? 0m : Math.Round((sumStorage + sumN4) / sumChoose - 3m, 2)
                };
            })
            .ToList();

        var isMonth = IsMonthFlag(header.FlagIsMonth);
        return new
        {
            master = new
            {
                id = header.Id,
                rptDBDH5TCode = header.RptDBDH5TCode,
                flagIsMonth = isMonth ? "1" : "0",
                flagIsMonthText = isMonth ? "Tháng" : "Tuần",
                monthOrWeek = ResolveMonthOrWeek(header.FlagIsMonth, header.CreatedDate),
                createdDate = baseDate.ToString("yyyy-MM-dd HH:mm:ss"),
                createdBy = header.CreatedBy ?? "",
                updatedDate = header.UpdatedDate?.ToString("yyyy-MM-dd HH:mm:ss"),
                updatedBy = header.UpdatedBy ?? ""
            },
            captions,
            modelCount = modelRows.Count,
            specCount = specRows.Count,
            tableModel = modelRows,
            tableSpec = specRows.Select(x => new
            {
                x.Id,
                x.RptDBDH5TCode,
                x.ModelCode,
                x.ModelName,
                x.SpecCode,
                specName = x.SpecDescription,
                x.SpecDescription,
                x.QtySellCusMonth12,
                x.QtySellCusMonth6,
                x.QtySellCusMonth3,
                x.QtySellCusMonth1,
                x.QtyChoose,
                x.QtyStorageDealer,
                x.QtyBODealer,
                x.QtyStorageHTV,
                x.QtyBOHTMV,
                x.TotalStorage,
                x.TotalBHTB,
                x.QtyPlanMonthN,
                x.QtyPlanMonthN1,
                x.QtyPlanMonthN2,
                x.QtyPlanMonthN3,
                x.QtyPlanMonthN4,
                total = x.TotalPlan5M,
                x.QtyTBBHMonthNSys,
                x.QtyTBBHMonthN1Sys,
                x.QtyTBBHMonthN2Sys,
                x.QtyTBBHMonthN3Sys,
                x.QtyTBBHMonthN4Sys,
                x.QtyTBBHMonthN,
                x.QtyTBBHMonthN1,
                x.QtyTBBHMonthN2,
                x.QtyTBBHMonthN3,
                x.QtyTBBHMonthN4,
                x.FlagIsMonth
            })
        };
    }

    // =========================================================================
    // HELPER CỤM W2-2 & W2-3: Truy vấn chuẩn 3 bảng Rpt_PlanRetail / Dtl / Model
    // =========================================================================
    private static async Task<PlanRetailQueryResult> QueryPlanRetailCoreAsync(
        AppDbContext db, Guid orgId,
        string normMonth, string? planTimes, string? dealerCode, string? areaCode,
        string? htcStaffInCharge, string? prStatus,
        DateTime? createDateFrom, DateTime? createDateTo,
        DateTime? approveDateFrom, DateTime? approveDateTo,
        string? modelCode, string? specCode)
    {
        // Rpt_PlanRetail.PlanMonth lọc LIKE '%yyyy-MM%' theo SalesService.cs:37346
        var qHdr = db.PlanRetails.Where(x => x.OrgId == orgId && x.PlanMonth.Contains(normMonth));
        if (planTimes is not null) qHdr = qHdr.Where(x => x.PlanTimes == planTimes);
        if (dealerCode is not null) qHdr = qHdr.Where(x => x.DealerCode == dealerCode);
        if (prStatus is not null) qHdr = qHdr.Where(x => x.PRStatus == prStatus);
        if (createDateFrom is not null) qHdr = qHdr.Where(x => x.CreatedAt >= createDateFrom.Value);
        if (createDateTo is not null) qHdr = qHdr.Where(x => x.CreatedAt <= createDateTo.Value);
        if (approveDateFrom is not null) qHdr = qHdr.Where(x => x.ApprovedDate != null && x.ApprovedDate >= approveDateFrom.Value);
        if (approveDateTo is not null) qHdr = qHdr.Where(x => x.ApprovedDate != null && x.ApprovedDate <= approveDateTo.Value);

        var headers = await qHdr.OrderBy(x => x.DealerCode).ThenBy(x => x.PlanMonth).ThenBy(x => x.PlanTimes).AsNoTracking().ToListAsync();
        if (headers.Count == 0)
            return new PlanRetailQueryResult(new(), new(), new());

        var dealers = await db.Dealers.Where(d => d.OrgId == orgId).ToListAsync();
        var provinces = await db.MstProvinces.Where(p => p.OrgId == orgId).ToListAsync();
        var areas = await db.Areas.Where(a => a.OrgId == orgId).AsNoTracking().ToListAsync();
        var modelsMst = await db.CarModelStds.Where(m => m.OrgId == orgId).ToListAsync();
        var specsMst = await db.CarSpecs.Where(s => s.OrgId == orgId).ToListAsync();

        var dealerMap = dealers.GroupBy(d => d.DealerCode, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        var provMap = provinces.GroupBy(p => p.ProvinceCode, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        var areaMap = areas.GroupBy(a => a.AreaCode, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        var modelMap = modelsMst.GroupBy(m => m.ModelCode, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        var specMap = specsMst.GroupBy(s => s.SpecCode, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

        (string areaCodeVal, string areaNameVal, string areaRootCodeVal) ResolveDealerArea(Dealer? dl)
        {
            if (dl is null || string.IsNullOrWhiteSpace(dl.ProvinceCode)) return ("", "", "");
            if (!provMap.TryGetValue(dl.ProvinceCode, out var prov) || string.IsNullOrWhiteSpace(prov.AreaCode)) return ("", "", "");
            if (!areaMap.TryGetValue(prov.AreaCode, out var ar)) return (prov.AreaCode, prov.AreaCode, prov.AreaCode);
            var rootCode = Clean(ar.AreaRootCode) ?? ar.AreaCode;
            var rootName = areaMap.TryGetValue(rootCode, out var rootAr) ? rootAr.AreaName : ar.AreaName;
            return (ar.AreaCode, rootName, rootCode);
        }

        // Lọc theo Vùng đại lý cấp 2 (Mst_Area.AreaRootCode = areaCode) & HTCStaffInCharge (=)
        var filteredHeaders = new List<(PlanRetail Hdr, Dealer? Dl, string AreaCode, string AreaName, string AreaRootCode)>();
        foreach (var h in headers)
        {
            dealerMap.TryGetValue(h.DealerCode, out var dl);
            var (ac, an, aroot) = ResolveDealerArea(dl);
            if (areaCode is not null
                && !string.Equals(aroot, areaCode, StringComparison.OrdinalIgnoreCase)
                && !string.Equals(ac, areaCode, StringComparison.OrdinalIgnoreCase))
                continue;
            if (htcStaffInCharge is not null
                && !string.Equals(Clean(dl?.HTCStaffInCharge), htcStaffInCharge, StringComparison.OrdinalIgnoreCase))
                continue;

            filteredHeaders.Add((h, dl, string.IsNullOrWhiteSpace(aroot) ? ac : aroot, an, aroot));
        }

        if (filteredHeaders.Count == 0)
            return new PlanRetailQueryResult(new(), new(), new());

        var hdrIds = filteredHeaders.Select(x => x.Hdr.Id).ToList();
        var qDtls = db.PlanRetailDtls.Where(d => d.OrgId == orgId && hdrIds.Contains(d.PlanRetailId));
        if (modelCode is not null) qDtls = qDtls.Where(d => d.ModelCode == modelCode);
        if (specCode is not null) qDtls = qDtls.Where(d => d.SpecCode == specCode);
        var dtls = await qDtls.OrderBy(d => d.PlanRetailId).ThenBy(d => d.ModelCode).ThenBy(d => d.SpecCode).ToListAsync();

        // Khi lọc theo ModelCode hoặc SpecCode, chỉ giữ các Master có dòng Detail khớp (INNER JOIN đúng BizHTC.Report.cs:32214)
        if (modelCode is not null || specCode is not null)
        {
            var matchedIds = dtls.Select(d => d.PlanRetailId).ToHashSet();
            filteredHeaders = filteredHeaders.Where(x => matchedIds.Contains(x.Hdr.Id)).ToList();
        }

        var hdrLookup = filteredHeaders.ToDictionary(x => x.Hdr.Id);
        var daysFactor = GetDaysFactorForMonth(normMonth);

        var masterRows = filteredHeaders.Select(x =>
        {
            var h = x.Hdr;
            var myDtls = dtls.Where(d => d.PlanRetailId == h.Id).ToList();
            return new PlanRetailMasterRow(
                h.Id,
                h.DealerCode,
                x.Dl?.DealerName ?? h.DealerCode,
                NormalizeYearMonth(h.PlanMonth),
                h.PlanTimes,
                h.CreatedAt.ToString("yyyy-MM-dd HH:mm:ss"),
                h.ApprovedDate?.ToString("yyyy-MM-dd HH:mm:ss"),
                h.ApprovedBy ?? "",
                h.UpdateDTime?.ToString("yyyy-MM-dd HH:mm:ss"),
                h.PRStatus,
                PlanStatusText(h.PRStatus),
                x.Dl?.HTCStaffInCharge ?? "",
                x.AreaCode,
                x.AreaName,
                h.CancelDate?.ToString("yyyy-MM-dd HH:mm:ss"),
                h.CancelBy ?? "",
                h.Remark ?? "",
                myDtls.Count,
                myDtls.Sum(d => GetActivePlanQty(d, h.PlanTimes))
            );
        }).ToList();

        var dtlRows = new List<PlanRetailDtlRow>();
        foreach (var d in dtls)
        {
            if (!hdrLookup.TryGetValue(d.PlanRetailId, out var hi)) continue;
            var h = hi.Hdr;
            var mCode = d.ModelCode ?? "";
            var sCode = d.SpecCode ?? "";
            modelMap.TryGetValue(mCode, out var md);
            specMap.TryGetValue(sCode, out var sp);

            var activeQty = GetActivePlanQty(d, h.PlanTimes);
            var newSignPerTarget = d.QtyCtrSignTarget > 0 && d.QtyNewSignInMonth > 0
                ? Math.Round(((decimal)d.QtyNewSignInMonth / d.QtyCtrSignTarget) * 100m, 1)
                : d.QtyNewSignPerTarget;
            var retailedPerPlan = activeQty > 0 && d.QtyRetailed > 0
                ? Math.Round(((decimal)d.QtyRetailed / activeQty) * 100m, 1)
                : d.QtyRetailedPerPlan;
            var retailAndCtrPerPlan = activeQty > 0 && d.QtyRetailAndCtr > 0
                ? Math.Round(((decimal)d.QtyRetailAndCtr / activeQty) * 100m, 1)
                : d.QtyRetailAndCtrPerPlan;

            var qtyNewSignInDay = Math.Round((decimal)d.QtyNewSignInMonth / daysFactor, 2);
            var qtyAvgRetailDay = Math.Round((decimal)d.QtyRetailed / daysFactor, 2);
            var qtyCtrMatchCarInv = Math.Max(0, d.QtyRetailAndCtr - d.QtyRetailed);
            var qtyCtrInv = Math.Max(qtyCtrMatchCarInv, d.QtyNewSignInMonth);
            var qtyCtrNoMatchCar = Math.Max(0, qtyCtrInv - qtyCtrMatchCarInv);
            // GAP đã ghi nhận: 3 cột snapshot nguồn (QtyInv, QtyDelivery, QtyBODelivery) chưa có trên entity PlanRetailDtl nên mặc định 0.
            var qtyInv = 0;
            var qtyDelivery = 0;
            var qtyBODelivery = 0;
            var qtyCarNotMatchCtrInv = Math.Max(0, qtyInv - qtyCtrMatchCarInv);
            // Công thức chuẩn RptSQLQuery.cs:20584, 20591-20599: khi activeQty > 0 => cộng thêm QtyRetailed; ngược lại trả 0.
            var qtyPlanInvMonth = activeQty > 0
                ? (qtyInv + qtyDelivery + d.QtyAvailDealer + d.QtyRetailed - activeQty)
                : 0;

            dtlRows.Add(new PlanRetailDtlRow(
                d.Id, d.PlanRetailId, h.DealerCode, hi.Dl?.DealerName ?? h.DealerCode,
                hi.AreaCode, hi.AreaName, NormalizeYearMonth(h.PlanMonth), h.PlanTimes,
                mCode, md?.ModelName ?? mCode, sCode, sp?.SpecDesc ?? sCode,
                activeQty,
                qtyInv, qtyDelivery, qtyBODelivery, d.QtyAvailDealer,
                d.QtyCtrSignTarget, d.QtyNewSignInMonth, qtyNewSignInDay, newSignPerTarget,
                qtyCtrInv, qtyCtrMatchCarInv, qtyCtrNoMatchCar, qtyCarNotMatchCtrInv,
                d.QtyPlan1st, d.QtyPlan2nd, d.QtyPlan3rd, d.QtyPlan4th, d.QtyPlan5th, d.QtyPlan6th,
                d.QtyRetailed, qtyAvgRetailDay, retailedPerPlan,
                d.QtyRetailAndCtr, retailAndCtrPerPlan, qtyPlanInvMonth
            ));
        }

        var keptIds = filteredHeaders.Select(x => x.Hdr.Id).ToList();
        var modelEntities = await db.PlanRetailModels
            .Where(m => m.OrgId == orgId && keptIds.Contains(m.PlanRetailId))
            .ToListAsync();

        var modelRows = dtlRows
            .GroupBy(d => new { d.PlanRetailId, d.DealerCode, d.DealerName, d.PlanMonth, d.PlanTimes, d.ModelCode, d.ModelName })
            .Select(g =>
            {
                var pm = modelEntities.FirstOrDefault(x => x.PlanRetailId == g.Key.PlanRetailId && string.Equals(x.ModelCode, g.Key.ModelCode, StringComparison.OrdinalIgnoreCase));
                return new PlanRetailModelRow(
                    pm?.Id ?? 0,
                    g.Key.PlanRetailId,
                    g.Key.DealerCode,
                    g.Key.DealerName,
                    g.Key.PlanMonth,
                    g.Key.PlanTimes,
                    g.Key.ModelCode,
                    g.Key.ModelName,
                    pm?.BusinessPlanCode ?? "",
                    g.Sum(x => x.Quantity),
                    g.Sum(x => x.QtyPlan1st),
                    g.Sum(x => x.QtyPlan2nd),
                    g.Sum(x => x.QtyPlan3rd),
                    g.Sum(x => x.QtyPlan4th),
                    g.Sum(x => x.QtyPlan5th),
                    g.Sum(x => x.QtyPlan6th),
                    g.Sum(x => x.QtyRetailed),
                    g.Sum(x => x.QtyRetailAndCtr)
                );
            })
            .OrderBy(x => x.DealerCode).ThenBy(x => x.ModelCode)
            .ToList();

        return new PlanRetailQueryResult(masterRows, dtlRows, modelRows);
    }

    private sealed record ForecastSpecCalcRow(
        long Id, string RptDBDH5TCode, string ModelCode, string ModelName, string SpecCode, string SpecDescription,
        decimal QtySellCusMonth12, decimal QtySellCusMonth6, decimal QtySellCusMonth3, decimal QtySellCusMonth1,
        decimal QtyChoose, decimal QtyStorageDealer, decimal QtyBODealer, decimal QtyStorageHTV, decimal QtyBOHTMV,
        decimal TotalStorage, decimal TotalBHTB,
        decimal QtyPlanMonthN, decimal QtyPlanMonthN1, decimal QtyPlanMonthN2, decimal QtyPlanMonthN3, decimal QtyPlanMonthN4,
        decimal TotalPlan5M,
        decimal QtyTBBHMonthNSys, decimal QtyTBBHMonthN1Sys, decimal QtyTBBHMonthN2Sys, decimal QtyTBBHMonthN3Sys, decimal QtyTBBHMonthN4Sys,
        decimal QtyTBBHMonthN, decimal QtyTBBHMonthN1, decimal QtyTBBHMonthN2, decimal QtyTBBHMonthN3, decimal QtyTBBHMonthN4,
        string FlagIsMonth
    );

    private sealed record PlanRetailMasterRow(
        long Id, string DealerCode, string DealerName, string PlanMonth, string PlanTimes,
        string CreateDTime, string? ApproveDTime, string ApproveBy, string? UpdateDTime,
        string PRStatus, string PRStatusName, string HTCStaffInCharge,
        string AreaCode, string AreaName, string? CancelDTime, string CancelBy, string Remark,
        int SpecCount, int TotalQuantity
    );

    private sealed record PlanRetailDtlRow(
        long Id, long PlanRetailId, string DealerCode, string DealerName,
        string AreaCode, string AreaName, string PlanMonth, string PlanTimes,
        string ModelCode, string ModelName, string SpecCode, string SpecDescription,
        int Quantity,
        int QtyInv, int QtyDelivery, int QtyBODelivery, int QtyAvailDealer,
        int QtyCtrSignTarget, int QtyNewSignInMonth, decimal QtyNewSignInDay, decimal QtyNewSignPerTarget,
        int QtyCtrInv, int QtyCtrMatchCarInv, int QtyCtrNoMatchCar, int QtyCarNotMatchCtrInv,
        int QtyPlan1st, int QtyPlan2nd, int QtyPlan3rd, int QtyPlan4th, int QtyPlan5th, int QtyPlan6th,
        int QtyRetailed, decimal QtyAvgRetailDay, decimal QtyRetailedPerPlan,
        int QtyRetailAndCtr, decimal QtyRetailAndCtrPerPlan, int QtyPlanInvMonth
    );

    private sealed record PlanRetailModelRow(
        long Id, long PlanRetailId, string DealerCode, string DealerName, string PlanMonth, string PlanTimes,
        string ModelCode, string ModelName, string BusinessPlanCode,
        int Quantity, int QtyPlan1st, int QtyPlan2nd, int QtyPlan3rd, int QtyPlan4th, int QtyPlan5th, int QtyPlan6th,
        int QtyRetailed, int QtyRetailAndCtr
    );

    private sealed record PlanRetailQueryResult(
        List<PlanRetailMasterRow> Masters,
        List<PlanRetailDtlRow> Details,
        List<PlanRetailModelRow> Models
    );
}

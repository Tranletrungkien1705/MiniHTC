using System.Data;
using System.Data.Common;
using System.Globalization;
using System.Security.Claims;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using MiniHTC.Data;
using MiniHTC.Models;

namespace MiniHTC.Services;

/// <summary>
/// Module Reports Wave 3 — port 1:1 4 màn hình báo cáo lõi CHUA_CO hoàn toàn độc lập trong Modules/Reports (0 dòng chạm Program.cs):
/// 1) FrmRpt_Correct_Repair_Rate.cs — BizCarSv.Service.Report.cs:6212 (Rpt_Correct_Repair_Rate) & :6415 (_WH)
/// 2) FrmReportDisplay_KPI.cs — BizCarSv.Service.Report.cs:3533 (Create), :3870 (Update), :4165 (Get), :4532 (GetReal)
/// 3) FrmRptEstimateDeliveryPlan.cs — zTemp.0.21.PlanDelivery.cs:26, 302; RptSQLQuery.cs:11511; 0.21.PlanDelivery.cs:24
/// 4) FrmRptBaoCaoCanhBaoXeBanLe.cs — BizHTC.ZTempGPS.cs:6840 (Rpt_WarningDealRetail_ForGPS_New20200610) & Biz.HTC.WH.cs:151901 (_WH)
/// </summary>
public static class ReportModuleWave3Endpoints
{
    private static readonly HashSet<string> ShellOilPartCodes = new(StringComparer.OrdinalIgnoreCase)
    {
        "D001", "D002", "D003", "D004", "D005", "D006", "D007", "D008"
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

    private static bool IsActiveInYearMonth(string? startYm, string? finishYm, string targetYm)
    {
        static string? NormYm(string? raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return null;
            var s = raw.Trim();
            if (s.Length >= 7 && Regex.IsMatch(s[..7], @"^\d{4}-\d{2}$")) return s[..7];
            if (DateTime.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.None, out var dt))
                return dt.ToString("yyyy-MM");
            return null;
        }

        var sYm = NormYm(startYm);
        var fYm = NormYm(finishYm);
        if (sYm is null && fYm is null) return true;
        if (sYm is not null && fYm is null) return string.CompareOrdinal(sYm, targetYm) <= 0;
        if (sYm is not null && fYm is not null)
            return string.CompareOrdinal(sYm, targetYm) <= 0 && string.CompareOrdinal(fYm, targetYm) >= 0;
        return string.CompareOrdinal(fYm!, targetYm) >= 0;
    }

    private static bool IsActiveInYearMonth(DateTime? startDt, DateTime? finishDt, string targetYm)
        => IsActiveInYearMonth(startDt?.ToString("yyyy-MM"), finishDt?.ToString("yyyy-MM"), targetYm);

    private static async Task EnsureAutoEstimatePlanLogTableAsync(AppDbContext db)
    {
        var isPg = db.Database.IsNpgsql();
        var ddl = isPg
            ? @"CREATE TABLE IF NOT EXISTS public.""AutoEstimateDeliveryPlanLogs"" (
                    ""Id"" bigserial PRIMARY KEY,
                    ""OrgId"" uuid NOT NULL,
                    ""ATEDPNo"" text NOT NULL,
                    ""CreateDTime"" timestamp NOT NULL,
                    ""CreatedBy"" text NULL,
                    ""RowCount"" integer NOT NULL DEFAULT 0
                )"
            : @"CREATE TABLE IF NOT EXISTS ""AutoEstimateDeliveryPlanLogs"" (
                    ""Id"" INTEGER PRIMARY KEY AUTOINCREMENT,
                    ""OrgId"" TEXT NOT NULL,
                    ""ATEDPNo"" TEXT NOT NULL,
                    ""CreateDTime"" TEXT NOT NULL,
                    ""CreatedBy"" TEXT NULL,
                    ""RowCount"" INTEGER NOT NULL DEFAULT 0
                )";
        try { await db.Database.ExecuteSqlRawAsync(ddl); }
        catch (Exception ex) { Console.Error.WriteLine($"[MiniHTC] ReportModuleWave3Endpoints non-critical fallback: {ex.Message}"); }
    }

    private static async Task<(string? atedpNo, DateTime? createDTime, string? createdBy, int rowCount)> GetLatestEstimateCalcLogAsync(
        AppDbContext db, Guid orgId)
    {
        await EnsureAutoEstimatePlanLogTableAsync(db);
        var conn = db.Database.GetDbConnection();
        var shouldClose = conn.State != ConnectionState.Open;
        if (shouldClose) await conn.OpenAsync();
        try
        {
            using var cmd = conn.CreateCommand();
            var isPg = db.Database.IsNpgsql();
            cmd.CommandText = isPg
                ? @"SELECT ""ATEDPNo"", ""CreateDTime"", ""CreatedBy"", ""RowCount""
                    FROM public.""AutoEstimateDeliveryPlanLogs""
                    WHERE ""OrgId"" = @orgId
                    ORDER BY ""CreateDTime"" DESC, ""Id"" DESC
                    LIMIT 1"
                : @"SELECT ""ATEDPNo"", ""CreateDTime"", ""CreatedBy"", ""RowCount""
                    FROM ""AutoEstimateDeliveryPlanLogs""
                    WHERE ""OrgId"" = @orgId
                    ORDER BY ""CreateDTime"" DESC, ""Id"" DESC
                    LIMIT 1";
            var p = cmd.CreateParameter();
            p.ParameterName = "@orgId";
            p.Value = isPg ? (object)orgId : orgId.ToString();
            cmd.Parameters.Add(p);

            using var reader = await cmd.ExecuteReaderAsync();
            if (await reader.ReadAsync())
            {
                var no = reader.IsDBNull(0) ? null : reader.GetString(0);
                DateTime? dt = null;
                if (!reader.IsDBNull(1))
                {
                    var raw = reader.GetValue(1);
                    dt = raw is DateTime dtv ? dtv : DateTime.TryParse(raw.ToString(), CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed) ? parsed : null;
                }
                var by = reader.IsDBNull(2) ? null : reader.GetString(2);
                var cnt = reader.IsDBNull(3) ? 0 : Convert.ToInt32(reader.GetValue(3));
                return (no, dt, by, cnt);
            }
        }
        finally
        {
            if (shouldClose) await conn.CloseAsync();
        }
        return (null, null, null, 0);
    }

    private static async Task InsertEstimateCalcLogAsync(
        AppDbContext db, Guid orgId, string atedpNo, DateTime createDTime, string createdBy, int rowCount)
    {
        await EnsureAutoEstimatePlanLogTableAsync(db);
        var conn = db.Database.GetDbConnection();
        var shouldClose = conn.State != ConnectionState.Open;
        if (shouldClose) await conn.OpenAsync();
        try
        {
            using var cmd = conn.CreateCommand();
            var isPg = db.Database.IsNpgsql();
            cmd.CommandText = isPg
                ? @"INSERT INTO public.""AutoEstimateDeliveryPlanLogs"" (""OrgId"", ""ATEDPNo"", ""CreateDTime"", ""CreatedBy"", ""RowCount"")
                    VALUES (@orgId, @no, @dt, @by, @cnt)"
                : @"INSERT INTO ""AutoEstimateDeliveryPlanLogs"" (""OrgId"", ""ATEDPNo"", ""CreateDTime"", ""CreatedBy"", ""RowCount"")
                    VALUES (@orgId, @no, @dt, @by, @cnt)";

            void AddParam(string name, object val)
            {
                var p = cmd.CreateParameter();
                p.ParameterName = name;
                p.Value = val;
                cmd.Parameters.Add(p);
            }

            AddParam("@orgId", isPg ? (object)orgId : orgId.ToString());
            AddParam("@no", atedpNo);
            AddParam("@dt", isPg ? (object)createDTime : createDTime.ToString("yyyy-MM-dd HH:mm:ss"));
            AddParam("@by", createdBy);
            AddParam("@cnt", rowCount);
            await cmd.ExecuteNonQueryAsync();
        }
        finally
        {
            if (shouldClose) await conn.CloseAsync();
        }
    }

    public static void MapModuleReportsWave3(this WebApplication app)
    {
        // =========================================================================
        // CỤM W3-1: BÁO CÁO TỈ LỆ SỬA CHỮA ĐÚNG — FrmRpt_Correct_Repair_Rate.cs
        // Nguồn LIVE: BizCarSv.Service.Report.cs:6212 (Rpt_Correct_Repair_Rate) & :6415 (_WH)
        // =========================================================================

        app.MapGet("/api/mod/reports/correct-repair-rate/dealers", async (
            AppDbContext db, ITenantContext t, ClaimsPrincipal user, string? userDealerCode) =>
        {
            var (isHtc, effUserDealer) = ResolveDealerScope(user, userDealerCode);
            var dealers = await db.Dealers
                .Where(d => d.OrgId == t.OrgId && (d.FlagActive == "1" || d.FlagActive == null) && d.Status == "1")
                .OrderBy(d => d.DealerCode)
                .Select(d => new { d.DealerCode, d.DealerName })
                .ToListAsync();

            if (!isHtc && effUserDealer is not null)
                dealers = dealers.Where(d => string.Equals(d.DealerCode, effUserDealer, StringComparison.OrdinalIgnoreCase)).ToList();

            return Results.Ok(new
            {
                isHtc,
                lockedDealerCode = isHtc ? null : effUserDealer,
                defaultDateFrom = DateTime.Today.AddDays(-30).ToString("yyyy-MM-dd"),
                defaultDateTo = DateTime.Today.ToString("yyyy-MM-dd"),
                dealers
            });
        }).RequireAuthorization();

        app.MapGet("/api/mod/reports/correct-repair-rate", async (
            AppDbContext db, ITenantContext t, ClaimsPrincipal user,
            string? dealerCodes,
            DateTime? dateFrom,
            DateTime? dateTo,
            bool? queryFullHistory,
            string? userDealerCode) =>
        {
            var isWh = queryFullHistory == true;
            var errDealer = isWh
                ? "ErrCarSv.Rpt_Correct_Repair_Rate_WH_InvalidDealerCodeConditionList"
                : "ErrCarSv.Rpt_Correct_Repair_Rate_InvalidDealerCodeConditionList";
            var errDate = isWh
                ? "ErrCarSv.Rpt_Correct_Repair_Rate_WH_InvalidCheckInDateConditionList"
                : "ErrCarSv.Rpt_Correct_Repair_Rate_InvalidCheckInDateConditionList";

            // Guard 1: Từ ngày bắt buộc (FrmRpt_Correct_Repair_Rate.cs:119-124 & BizCarSv:6271)
            if (dateFrom is null)
                return Results.BadRequest(new { error = errDate, message = "Phải nhập từ ngày!" });

            // Guard 2: Đại lý & phân quyền đại lý (FrmRpt_Correct_Repair_Rate.cs:58-62, 126-135)
            var (isHtc, effUserDealer) = ResolveDealerScope(user, userDealerCode);
            var requestedDealers = (dealerCodes ?? "")
                .Split(new[] { ',', '|', ';' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(x => x.ToUpperInvariant())
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            if (!isHtc && effUserDealer is not null)
            {
                if (requestedDealers.Count > 0 && requestedDealers.Any(d => !string.Equals(d, effUserDealer, StringComparison.OrdinalIgnoreCase)))
                    return Results.Json(new
                    {
                        error = "ErrCarSv.CommonAppData_MstDealerCannotAccess",
                        message = $"Tài khoản đại lý {effUserDealer} không được phép tra cứu báo cáo của đại lý khác!"
                    }, statusCode: 403);
                requestedDealers = new List<string> { effUserDealer };
            }
            else if (requestedDealers.Count == 0)
            {
                return Results.BadRequest(new { error = errDealer, message = "Phải chọn đại lý!" });
            }

            // Guard 3: Từ ngày <= Đến ngày (FrmRpt_Correct_Repair_Rate.cs:139-148)
            var dtFromStart = dateFrom.Value.Date;
            DateTime? dtToEnd = dateTo.HasValue ? dateTo.Value.Date.AddDays(1).AddSeconds(-1) : null;
            if (dateTo.HasValue && dtFromStart > dateTo.Value.Date)
                return Results.BadRequest(new { error = errDate, message = "Thời gian xem báo cáo không hợp lệ!" });

            var dealerSet = requestedDealers.ToHashSet(StringComparer.OrdinalIgnoreCase);

            // #tbl_Ser_RO: sr.Status in ('FNS'), DealerCode in list, CheckInDate in range (BizCarSv:6290-6298)
            var roQuery = db.RepairOrders
                .Where(sr => sr.OrgId == t.OrgId
                    && sr.Status == "FNS"
                    && sr.CheckInDate != null
                    && sr.CheckInDate >= dtFromStart);
            if (dtToEnd.HasValue)
                roQuery = roQuery.Where(sr => sr.CheckInDate <= dtToEnd.Value);

            var allRos = await roQuery.AsNoTracking().ToListAsync();
            var filteredRos = allRos
                .Where(sr => !string.IsNullOrWhiteSpace(sr.DealerCode) && dealerSet.Contains(sr.DealerCode.Trim()))
                .OrderByDescending(sr => sr.CheckInDate)
                .ThenBy(sr => sr.Id)
                .ToList();

            var receptionNos = filteredRos
                .Where(sr => !string.IsNullOrWhiteSpace(sr.ReceptionFNo))
                .Select(sr => sr.ReceptionFNo!.Trim())
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            var backRepairRecSet = receptionNos.Count == 0
                ? new HashSet<string>(StringComparer.OrdinalIgnoreCase)
                : (await db.Receptions
                    .Where(r => r.OrgId == t.OrgId && r.BackRepairStatus == "1")
                    .Select(r => r.ReceptionFNo)
                    .ToListAsync())
                    .Where(no => !string.IsNullOrWhiteSpace(no))
                    .Select(no => no.Trim())
                    .ToHashSet(StringComparer.OrdinalIgnoreCase);

            // #tbl_Ser_RO_BackRepair: join Ser_ReceptionF where BackRepairStatus = '1' (BizCarSv:6300-6312)
            var backRepairRos = filteredRos
                .Where(sr => !string.IsNullOrWhiteSpace(sr.ReceptionFNo) && backRepairRecSet.Contains(sr.ReceptionFNo.Trim()))
                .ToList();

            var totalRO = filteredRos.Count;
            var totalROBackRepair = backRepairRos.Count;
            var soLuotXeSCD = totalRO - totalROBackRepair;
            // Công thức chuẩn WinForms FrmRpt_Correct_Repair_Rate.cs:193-199
            var tiLeSCD = totalRO > 0 ? Math.Round((double)soLuotXeSCD / totalRO, 2) : 0.0;
            var tiLeSCDPercent = totalRO > 0 ? Math.Round(((double)soLuotXeSCD / totalRO) * 100.0, 2) : 0.0;

            var cars = await db.ServiceCars.Where(c => c.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var carByCarId = cars
                .Where(c => !string.IsNullOrWhiteSpace(c.CarID))
                .GroupBy(c => c.CarID!.Trim(), StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
            var carByVin = cars
                .Where(c => !string.IsNullOrWhiteSpace(c.FrameNo))
                .GroupBy(c => c.FrameNo.Trim(), StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

            var models = await db.CarModelStds.Where(m => m.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var modelMap = models
                .GroupBy(m => m.ModelCode, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First().ModelName ?? g.Key, StringComparer.OrdinalIgnoreCase);

            // 12 cột chi tiết chuẩn FrmRpt_Correct_Repair_Rate.Designer.cs:215-319 & BizCarSv:6319-6339
            var details = backRepairRos.Select((sr, i) =>
            {
                ServiceCar? sc = null;
                if (!string.IsNullOrWhiteSpace(sr.CarID))
                    carByCarId.TryGetValue(sr.CarID.Trim(), out sc);
                if (sc is null && !string.IsNullOrWhiteSpace(sr.Vin))
                    carByVin.TryGetValue(sr.Vin.Trim(), out sc);

                var modelKey = Clean(sc?.ModelCode) ?? Clean(sr.ModelID);
                var modelName = modelKey is not null && modelMap.TryGetValue(modelKey, out var mn)
                    ? mn
                    : (Clean(sr.TrademarkNameModel) ?? modelKey ?? "");

                var roNoDisplay = sr.RONo.StartsWith("BG-", StringComparison.OrdinalIgnoreCase)
                    ? sr.RONo
                    : "BG-" + sr.RONo;

                return new
                {
                    index = i + 1,
                    dealerCode = sr.DealerCode ?? "",
                    roNo = roNoDisplay,
                    cusName = sr.CusName ?? "",
                    plateNo = Clean(sc?.PlateNo) ?? sr.LicensePlate ?? "",
                    frameNo = Clean(sc?.FrameNo) ?? sr.Vin ?? "",
                    modelName,
                    km = sr.Km ?? "",
                    creator = sr.Creator ?? "",
                    checkInDate = sr.CheckInDate?.ToString("yyyy-MM-dd HH:mm:ss"),
                    actualDeliveryDate = sr.ActualDeliveryDate?.ToString("yyyy-MM-dd HH:mm:ss"),
                    cusRequest = sr.CusRequest ?? ""
                };
            }).ToList();

            return Results.Ok(new
            {
                sourceMethod = isWh
                    ? "Rpt_Correct_Repair_Rate_WH (BizCarSv.Service.Report.cs:6415)"
                    : "Rpt_Correct_Repair_Rate (BizCarSv.Service.Report.cs:6212)",
                queryFullHistory = isWh,
                dealerCodes = requestedDealers,
                dateFrom = dtFromStart.ToString("yyyy-MM-dd"),
                dateTo = dateTo?.ToString("yyyy-MM-dd"),
                summary = new
                {
                    totalRO,
                    totalROBackRepair,
                    soLuotXeSCD,
                    tiLeSCD,
                    tiLeSCDFormatted = tiLeSCD.ToString("0.00", CultureInfo.InvariantCulture),
                    tiLeSCDPercent
                },
                count = details.Count,
                details
            });
        }).RequireAuthorization();

        // =========================================================================
        // CỤM W3-2: XEM / NHẬP BÁO CÁO KPI THÁNG ĐẠI LÝ — FrmReportDisplay_KPI.cs
        // Nguồn LIVE: BizCarSv.Service.Report.cs:3533 (Create), :3870 (Update), :4165 (Get), :4532 (GetReal)
        // =========================================================================

        app.MapGet("/api/mod/reports/display-kpi/lookups", async (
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

            var users = await db.SysUsers
                .Where(u => u.OrgId == t.OrgId)
                .OrderBy(u => u.UserCode)
                .Select(u => new { u.UserCode, u.UserName, u.DealerCode })
                .ToListAsync();

            return Results.Ok(new
            {
                isHtc,
                lockedDealerCode = isHtc ? null : effUserDealer,
                serverDate = DateTime.Now.ToString("yyyy-MM-dd"),
                currentYear = DateTime.Now.Year,
                currentMonth = DateTime.Now.Month,
                dealers,
                users
            });
        }).RequireAuthorization();

        static IResult? ValidateDisplayKpiYearMonth(string? yrRaw, string? moRaw, string errCode, out int yrNum, out int moNum)
        {
            yrNum = 0;
            moNum = 0;
            var yr = Clean(yrRaw);
            if (yr is null || yr.Length < 4 || !Regex.IsMatch(yr, @"^\d{4}$") || !int.TryParse(yr, out yrNum))
                return Results.BadRequest(new { error = errCode, message = "Năm không đúng định dạng" });

            var mo = Clean(moRaw);
            if (mo is null || mo == "0" || !int.TryParse(mo, out moNum) || moNum < 1 || moNum > 12)
                return Results.BadRequest(new { error = errCode, message = "Tháng không đúng định dạng." });

            var dtInput = new DateTime(yrNum, moNum, 1);
            var dtNow = new DateTime(DateTime.Now.Year, DateTime.Now.Month, 1);
            if (dtInput > dtNow)
                return Results.BadRequest(new { error = errCode, message = "Thông tin năm, tháng không chính xác." });

            return null;
        }

        // Xem báo cáo KPI đã lưu trong DB (RptKPIGet — FrmReportDisplay_KPI.cs:751)
        app.MapGet("/api/mod/reports/display-kpi", async (
            AppDbContext db, ITenantContext t, ClaimsPrincipal user,
            string? dealerCode, string? rptYear, string? rptMonth, string? userDealerCode) =>
        {
            var err = ValidateDisplayKpiYearMonth(rptYear, rptMonth, "ErrCarSv.Ser_RptKPI_Get", out var yrNum, out var moNum);
            if (err is not null) return err;

            var (isHtc, effUserDealer) = ResolveDealerScope(user, userDealerCode);
            var dealer = Clean(dealerCode)?.ToUpperInvariant();
            if (!isHtc && effUserDealer is not null)
            {
                if (dealer is not null && !string.Equals(dealer, effUserDealer, StringComparison.OrdinalIgnoreCase))
                    return Results.Json(new
                    {
                        error = "ErrCarSv.CommonAppData_MstDealerCannotAccess",
                        message = $"Đại lý {effUserDealer} không có quyền xem KPI của đại lý {dealer}!"
                    }, statusCode: 403);
                dealer = effUserDealer;
            }
            if (dealer is null)
                return Results.BadRequest(new { error = "ErrCarSv.Ser_RptKPI_Get", message = "Phải chọn đại lý!" });

            var yrStr = yrNum.ToString();
            var moStr = moNum.ToString();
            var moPad = moNum.ToString("00");

            var row = await db.RptKpiLegacies
                .Where(x => x.OrgId == t.OrgId
                    && x.DealerCode == dealer
                    && x.RptYear == yrStr
                    && (x.RptMonth == moStr || x.RptMonth == moPad)
                    && (x.Status == "1" || x.Status == null))
                .OrderByDescending(x => x.Id)
                .FirstOrDefaultAsync();

            var dl = await db.Dealers.FirstOrDefaultAsync(d => d.OrgId == t.OrgId && d.DealerCode == dealer);

            if (row is null)
            {
                return Results.Ok(new
                {
                    hasData = false,
                    dealerCode = dealer,
                    dealerName = dl?.DealerName ?? dealer,
                    rptYear = yrStr,
                    rptMonth = moStr,
                    message = $"Không có dữ liệu. Báo cáo KPI tháng {moStr}/{yrStr} chưa được lưu.",
                    data = (object?)null
                });
            }

            var users = await db.SysUsers.Where(u => u.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var usr = users.FirstOrDefault(u =>
                    string.Equals(u.UserCode, row.RptBy, StringComparison.OrdinalIgnoreCase)
                    && string.Equals(u.DealerCode, row.DealerCode, StringComparison.OrdinalIgnoreCase))
                ?? users.FirstOrDefault(u => string.Equals(u.UserCode, row.RptBy, StringComparison.OrdinalIgnoreCase));

            return Results.Ok(new
            {
                hasData = true,
                dealerCode = dealer,
                dealerName = dl?.DealerName ?? dealer,
                rptYear = yrStr,
                rptMonth = moStr,
                sourceMethod = "Ser_RptKPI_Get (BizCarSv.Service.Report.cs:4165)",
                data = ProjectDisplayKpiRow(row, usr?.UserName ?? row.RptBy ?? "")
            });
        }).RequireAuthorization();

        // Xem dữ liệu thực tế tính trực tiếp từ Ser_RO / Ser_Engineer / Ser_Cavity / StockOut (RptKPIGetReal — BizCarSv:4532)
        app.MapGet("/api/mod/reports/display-kpi/real", async (
            AppDbContext db, ITenantContext t, ClaimsPrincipal user,
            string? dealerCode, string? rptYear, string? rptMonth, string? userDealerCode) =>
        {
            var err = ValidateDisplayKpiYearMonth(rptYear, rptMonth, "ErrCarSv.Ser_RptKPI_GetReal", out var yrNum, out var moNum);
            if (err is not null) return err;

            var (isHtc, effUserDealer) = ResolveDealerScope(user, userDealerCode);
            var dealer = Clean(dealerCode)?.ToUpperInvariant();
            if (!isHtc && effUserDealer is not null)
            {
                if (dealer is not null && !string.Equals(dealer, effUserDealer, StringComparison.OrdinalIgnoreCase))
                    return Results.Json(new
                    {
                        error = "ErrCarSv.CommonAppData_MstDealerCannotAccess",
                        message = $"Đại lý {effUserDealer} không có quyền xem dữ liệu thực tế của đại lý {dealer}!"
                    }, statusCode: 403);
                dealer = effUserDealer;
            }
            if (dealer is null)
                return Results.BadRequest(new { error = "ErrCarSv.Ser_RptKPI_GetReal", message = "Phải chọn đại lý!" });

            var yrStr = yrNum.ToString();
            var moPad = moNum.ToString("00");
            var strYearMonth = yrStr[2..4] + moPad;  // YYMM (khớp BizCarSv:4596)
            var strMonth = $"{yrStr}-{moPad}";       // YYYY-MM (khớp BizCarSv:4598)
            var roToken = $"-{strYearMonth}";

            var dl = await db.Dealers.FirstOrDefaultAsync(d => d.OrgId == t.OrgId && d.DealerCode == dealer);

            // #tblEnginer (BizCarSv:4655-4665)
            var engineers = (await db.ServiceEngineers
                .Where(e => e.OrgId == t.OrgId && e.DealerCode == dealer && e.IsActive == "1")
                .AsNoTracking().ToListAsync())
                .Where(e => IsActiveInYearMonth(e.StartWorkDate, e.FinishWorkDate, strMonth))
                .ToList();

            decimal advisoryNumber = engineers.Count(e => e.IsEngineer == "1");
            decimal enginerNumber = engineers.Count(e => e.IsEngineer == "2");
            decimal enginerBP = engineers.Count(e => e.IsEngineer == "3");
            decimal staffOrther = engineers.Count(e => e.IsEngineer == "4");

            // #tblCavity (BizCarSv:4668-4678)
            var cavities = (await db.Cavities
                .Where(c => c.OrgId == t.OrgId && c.DealerCode == dealer && c.FlagActive == "1")
                .AsNoTracking().ToListAsync())
                .Where(c => IsActiveInYearMonth(c.StartUseDate, c.FinishUseDate, strMonth))
                .ToList();

            decimal cavityRONumber = cavities.Count(c => c.CavityType == "1");
            decimal cavityBPNumber = cavities.Count(c => c.CavityType == "2");
            decimal cavityParkingNumber = cavities.Count(c => c.CavityType == "3");

            // #tblserRO (BizCarSv:4613-4620): Status in ('FNS','PAID') and RONo like '%-@RptYearMonth%'
            var ros = (await db.RepairOrders
                .Where(r => r.OrgId == t.OrgId && r.DealerCode == dealer && (r.Status == "FNS" || r.Status == "PAID"))
                .AsNoTracking().ToListAsync())
                .Where(r => r.RONo.Contains(roToken, StringComparison.OrdinalIgnoreCase))
                .ToList();

            var roIds = ros.Select(r => r.Id).ToList();
            var roById = ros.ToDictionary(r => r.Id);

            var roParts = roIds.Count == 0
                ? new List<RoPartItem>()
                : await db.RoPartItems.Where(p => p.OrgId == t.OrgId && roIds.Contains(p.RoId)).AsNoTracking().ToListAsync();
            var roSvcs = roIds.Count == 0
                ? new List<RoServiceItem>()
                : await db.RoServiceItems.Where(s => s.OrgId == t.OrgId && roIds.Contains(s.RoId)).AsNoTracking().ToListAsync();

            // #tblCountService: DISTINCT (DealerCode, RoId, ROType, ExpenseType, IsReRepair) từ Part UNION ALL Service
            var countSet = new HashSet<(long roId, string roType, string expType, string isReRepair)>();
            foreach (var p in roParts)
            {
                if (!roById.TryGetValue(p.RoId, out var ro)) continue;
                countSet.Add((ro.Id, ro.ROType ?? "", (p.ExpenseType ?? "").Trim().ToUpperInvariant(), ro.IsReRepair ?? "0"));
            }
            foreach (var s in roSvcs)
            {
                if (!roById.TryGetValue(s.RoId, out var ro)) continue;
                countSet.Add((ro.Id, ro.ROType ?? "", (s.ExpenseType ?? "").Trim().ToUpperInvariant(), ro.IsReRepair ?? "0"));
            }

            // Lượt xe GJ (ROType = '1') — BizCarSv:4693-4698
            decimal countPaymentGJ = countSet.Count(x => x.roType == "1" && (x.expType == "ROREPAIR" || x.expType == "ROINSURANCE"));
            decimal countWarrantyGJ = countSet.Count(x => x.roType == "1" && x.expType == "ROWARRANTY");
            decimal countRepairedGJ = countSet.Count(x => x.roType == "1" && x.expType == "LOCAL" && x.isReRepair == "1");
            decimal countOtherGJ = countSet.Count(x => x.roType == "1" && x.expType == "LOCAL" && x.isReRepair != "1");
            decimal countLocalGJ = countRepairedGJ + countOtherGJ;

            // Lượt xe BP (ROType = '2') — BizCarSv:4700-4706
            decimal countPaymentBP = countSet.Count(x => x.roType == "2" && x.expType == "ROREPAIR");
            decimal countWarrantyBP = countSet.Count(x => x.roType == "2" && x.expType == "ROWARRANTY");
            decimal countInsurancePaymentBP = countSet.Count(x => x.roType == "2" && x.expType == "ROINSURANCE");
            decimal countRepairedBP = countSet.Count(x => x.roType == "2" && x.expType == "LOCAL" && x.isReRepair == "1");
            decimal countOrtherBP = countSet.Count(x => x.roType == "2" && x.expType == "LOCAL" && x.isReRepair != "1");
            decimal countLocalBP = countRepairedBP + countOrtherBP;

            // Công thức thành tiền dòng phụ tùng & công chuẩn BizCarSv:4733-4945
            static decimal PartLineTotal(RoPartItem p) => p.Factor * p.NeedQty * p.UnitPrice * (1m + p.Vat * 0.01m);
            static decimal SvcLineTotal(RoServiceItem s) => s.Factor * s.Price * (1m + s.Vat * 0.01m);

            decimal SumRev(string roType, params string[] expTypes)
            {
                var expSet = expTypes.ToHashSet(StringComparer.OrdinalIgnoreCase);
                var partSum = roParts
                    .Where(p => roById.TryGetValue(p.RoId, out var ro) && ro.ROType == roType && expSet.Contains((p.ExpenseType ?? "").Trim()))
                    .Sum(PartLineTotal);
                var svcSum = roSvcs
                    .Where(s => roById.TryGetValue(s.RoId, out var ro) && ro.ROType == roType && expSet.Contains((s.ExpenseType ?? "").Trim()))
                    .Sum(SvcLineTotal);
                return Math.Round(partSum + svcSum, 2);
            }

            decimal amountGJPayment = SumRev("1", "ROREPAIR", "ROINSURANCE");
            decimal amountGJWarranty = SumRev("1", "ROWARRANTY");
            decimal amountGJLocal = SumRev("1", "LOCAL");

            decimal amountBPPayment = SumRev("2", "ROREPAIR");
            decimal amountBPWarranty = SumRev("2", "ROWARRANTY");
            decimal amountBPLocal = SumRev("2", "LOCAL");
            decimal amountBPPaymentInsurance = SumRev("2", "ROINSURANCE");

            // Phụ tùng sửa chữa vs Dầu nhớt Shell (D001..D008) — BizCarSv:4866-4906
            decimal amountPartRO = Math.Round(roParts.Where(p => !ShellOilPartCodes.Contains(p.PartCode)).Sum(PartLineTotal), 2);
            decimal amountOillRO = Math.Round(roParts.Where(p => ShellOilPartCodes.Contains(p.PartCode)).Sum(PartLineTotal), 2);

            // Phụ tùng bán lẻ ngoài & Dầu nhớt Shell SO (StockOutType='2', Status='3', StockOutNo like '%-YYMM%') — BizCarSv:4878-4923
            decimal amountPartSO = 0m;
            decimal amountOillSO = 0m;

            var pStockOuts = (await db.PartStockOuts
                .Where(s => s.OrgId == t.OrgId && s.DealerCode == dealer && s.StockOutType == "2" && s.Status == "3")
                .AsNoTracking().ToListAsync())
                .Where(s => s.StockOutNo.Contains(roToken, StringComparison.OrdinalIgnoreCase))
                .ToList();
            if (pStockOuts.Count > 0)
            {
                var pIds = pStockOuts.Select(x => x.Id).ToList();
                var pLines = await db.PartStockOutLines.Where(l => l.OrgId == t.OrgId && pIds.Contains(l.StockOutId)).AsNoTracking().ToListAsync();
                foreach (var l in pLines)
                {
                    var price = l.Price ?? l.PartPrice ?? 0m;
                    var vat = l.PartVAT ?? l.VAT;
                    var amt = l.Quantity * price * (1m + vat * 0.01m);
                    if (ShellOilPartCodes.Contains(l.PartCode)) amountOillSO += amt;
                    else amountPartSO += amt;
                }
            }

            var sStockOuts = (await db.ServiceStockOuts
                .Where(s => s.OrgId == t.OrgId && s.DealerCode == dealer && s.StockOutType == "2" && s.Status == "3")
                .AsNoTracking().ToListAsync())
                .Where(s => s.StockOutNo.Contains(roToken, StringComparison.OrdinalIgnoreCase))
                .ToList();
            if (sStockOuts.Count > 0)
            {
                var sIds = sStockOuts.Select(x => x.Id).ToList();
                var sLines = await db.ServiceStockOutLines.Where(l => l.OrgId == t.OrgId && sIds.Contains(l.ServiceStockOutId)).AsNoTracking().ToListAsync();
                foreach (var l in sLines)
                {
                    var amt = l.Quantity * l.Price * (1m + l.Vat * 0.01m);
                    if (ShellOilPartCodes.Contains(l.PartCode)) amountOillSO += amt;
                    else amountPartSO += amt;
                }
            }

            amountPartSO = Math.Round(amountPartSO, 2);
            decimal amountOill = Math.Round(amountOillRO + amountOillSO, 2);

            // Công lao động GJ & BP (BizCarSv:4926-4946)
            decimal amountServiceGJ = Math.Round(roSvcs.Where(s => roById.TryGetValue(s.RoId, out var ro) && ro.ROType == "1").Sum(SvcLineTotal), 2);
            decimal amountServiceBP = Math.Round(roSvcs.Where(s => roById.TryGetValue(s.RoId, out var ro) && ro.ROType == "2").Sum(SvcLineTotal), 2);

            // Tổng giờ công thực tế GJ & BP (BizCarSv:4720-4729)
            decimal hourGJ = Math.Round(ros.Where(r => r.ROType == "1").Sum(r => r.TotalActHours ?? 0m), 2);
            decimal hourBP = Math.Round(ros.Where(r => r.ROType == "2").Sum(r => r.TotalActHours ?? 0m), 2);

            return Results.Ok(new
            {
                sourceMethod = "Ser_RptKPI_GetReal (BizCarSv.Service.Report.cs:4532)",
                dealerCode = dealer,
                dealerName = dl?.DealerName ?? dealer,
                rptYear = yrStr,
                rptMonth = moNum.ToString(),
                roMatchedCount = ros.Count,
                data = new
                {
                    dealerCode = dealer,
                    rptYear = yrStr,
                    rptMonth = moNum.ToString(),
                    createdDate = DateTime.Now.ToString("yyyy-MM-dd"),
                    rptBy = user.Identity?.Name ?? "system",
                    advisoryNumber,
                    enginerNumber,
                    enginerBP,
                    staffOrther,
                    cavityRONumber,
                    cavityBPNumber,
                    cavityParkingNumber,
                    countPaymentGJ,
                    countWarrantyGJ,
                    countLocalGJ,
                    countRepairedGJ,
                    countOtherGJ,
                    countPaymentBP,
                    countWarrantyBP,
                    countInsurancePaymentBP,
                    countLocalBP,
                    countRepairedBP,
                    countOrtherBP,
                    amountGJPayment,
                    amountGJWarranty,
                    amountGJLocal,
                    amountBPPayment,
                    amountBPWarranty,
                    amountBPLocal,
                    amountBPPaymentInsurance,
                    amountPartRO,
                    amountPartSO,
                    amountOill,
                    amountServiceGJ,
                    amountServiceBP,
                    hourGJ,
                    hourBP
                }
            });
        }).RequireAuthorization();

        // Tạo mới KPI tháng (RptKPICreate — BizCarSv:3533, chặn trùng tháng qua Ser_RptKPI_Exits)
        app.MapPost("/api/mod/reports/display-kpi/create", async (
            DisplayKpiSaveDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal user, string? userDealerCode) =>
        {
            var err = ValidateDisplayKpiYearMonth(dto.RptYear, dto.RptMonth, "ErrCarSv.Ser_RptKPI_Create", out var yrNum, out var moNum);
            if (err is not null) return err;

            var (isHtc, effUserDealer) = ResolveDealerScope(user, userDealerCode);
            var dealer = Clean(dto.DealerCode)?.ToUpperInvariant() ?? (isHtc ? null : effUserDealer);
            if (dealer is null)
                return Results.BadRequest(new { error = "ErrCarSv.Ser_RptKPI_Create", message = "Mã đại lý (DealerCode) không được trống!" });
            if (!isHtc && !string.Equals(dealer, effUserDealer, StringComparison.OrdinalIgnoreCase))
                return Results.Json(new
                {
                    error = "ErrCarSv.CommonAppData_MstDealerCannotAccess",
                    message = $"Đại lý {effUserDealer} không có quyền tạo KPI cho đại lý {dealer}!"
                }, statusCode: 403);

            var yrStr = yrNum.ToString();
            var moStr = moNum.ToString();
            var moPad = moNum.ToString("00");

            // Guard CheckExistRptKPIYearMonth (BizCarSv:3504-3529 -> Ser_RptKPI_Exits)
            if (await db.RptKpiLegacies.AnyAsync(x => x.OrgId == t.OrgId && x.DealerCode == dealer && x.RptYear == yrStr && (x.RptMonth == moStr || x.RptMonth == moPad)))
                return Results.BadRequest(new
                {
                    error = "ErrCarSv.Ser_RptKPI_Exits",
                    message = $"Báo cáo KPI tháng {moStr}/{yrStr} của đại lý {dealer} đã tồn tại!"
                });

            var who = Clean(dto.RptBy) ?? user.Identity?.Name ?? "system";
            var now = dto.CreatedDate ?? DateTime.Now;
            var row = new RptKpiLegacy
            {
                OrgId = t.OrgId,
                AutoID = Clean(dto.AutoID) ?? $"KPI-{dealer}-{yrStr}{moPad}",
                DealerCode = dealer,
                RptYear = yrStr,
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
            await db.SaveChangesAsync();

            return Results.Ok(new
            {
                id = row.Id,
                autoID = row.AutoID,
                dealerCode = row.DealerCode,
                rptYear = row.RptYear,
                rptMonth = row.RptMonth,
                message = "Đã cập nhật thông tin",
                data = ProjectDisplayKpiRow(row, who)
            });
        }).RequireAuthorization();

        // Cập nhật KPI tháng đã lưu (RptKPIUpdate — BizCarSv:3870, chống wipe partial update + CheckExistRptKPI -> Ser_RptKPI_NotFound)
        app.MapPost("/api/mod/reports/display-kpi/update", async (
            DisplayKpiSaveDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal user, string? userDealerCode) =>
        {
            var (isHtc, effUserDealer) = ResolveDealerScope(user, userDealerCode);

            RptKpiLegacy? row = null;
            if (dto.Id is > 0)
                row = await db.RptKpiLegacies.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == dto.Id.Value);
            else if (Clean(dto.AutoID) is { } aid)
                row = await db.RptKpiLegacies.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.AutoID == aid);

            // Guard CheckExistRptKPI (BizCarSv:3492-3499 -> Ser_RptKPI_NotFound)
            if (row is null)
                return Results.NotFound(new { error = "ErrCarSv.Ser_RptKPI_NotFound", message = "Không tìm thấy bản ghi báo cáo KPI để cập nhật!" });

            if (!isHtc && !string.Equals(row.DealerCode, effUserDealer, StringComparison.OrdinalIgnoreCase))
                return Results.Json(new
                {
                    error = "ErrCarSv.CommonAppData_MstDealerCannotAccess",
                    message = $"Đại lý {effUserDealer} không có quyền cập nhật KPI của đại lý {row.DealerCode}!"
                }, statusCode: 403);

            if (Clean(dto.RptBy) is { } rb) row.RptBy = rb;
            if (Clean(dto.Status) is { } st) row.Status = st;
            if (dto.CreatedDate.HasValue) row.CreatedDate = dto.CreatedDate.Value;
            if (dto.AdvisoryNumber.HasValue) row.AdvisoryNumber = dto.AdvisoryNumber.Value;
            if (dto.EnginerNumber.HasValue) row.EnginerNumber = dto.EnginerNumber.Value;
            if (dto.EnginerBP.HasValue) row.EnginerBP = dto.EnginerBP.Value;
            if (dto.StaffOrther.HasValue) row.StaffOrther = dto.StaffOrther.Value;
            if (dto.CavityRONumber.HasValue) row.CavityRONumber = dto.CavityRONumber.Value;
            if (dto.CavityBPNumber.HasValue) row.CavityBPNumber = dto.CavityBPNumber.Value;
            if (dto.CavityParkingNumber.HasValue) row.CavityParkingNumber = dto.CavityParkingNumber.Value;
            if (dto.CountPaymentGJ.HasValue) row.CountPaymentGJ = dto.CountPaymentGJ.Value;
            if (dto.CountWarrantyGJ.HasValue) row.CountWarrantyGJ = dto.CountWarrantyGJ.Value;
            if (dto.CountLocalGJ.HasValue) row.CountLocalGJ = dto.CountLocalGJ.Value;
            if (dto.CountRepairedGJ.HasValue) row.CountRepairedGJ = dto.CountRepairedGJ.Value;
            if (dto.CountOtherGJ.HasValue) row.CountOtherGJ = dto.CountOtherGJ.Value;
            if (dto.CountPaymentBP.HasValue) row.CountPaymentBP = dto.CountPaymentBP.Value;
            if (dto.CountWarrantyBP.HasValue) row.CountWarrantyBP = dto.CountWarrantyBP.Value;
            if (dto.CountInsurancePaymentBP.HasValue) row.CountInsurancePaymentBP = dto.CountInsurancePaymentBP.Value;
            if (dto.CountLocalBP.HasValue) row.CountLocalBP = dto.CountLocalBP.Value;
            if (dto.CountRepairedBP.HasValue) row.CountRepairedBP = dto.CountRepairedBP.Value;
            if (dto.CountOrtherBP.HasValue) row.CountOrtherBP = dto.CountOrtherBP.Value;
            if (dto.AmountGJPayment.HasValue) row.AmountGJPayment = dto.AmountGJPayment.Value;
            if (dto.AmountGJWarranty.HasValue) row.AmountGJWarranty = dto.AmountGJWarranty.Value;
            if (dto.AmountGJLocal.HasValue) row.AmountGJLocal = dto.AmountGJLocal.Value;
            if (dto.AmountBPPayment.HasValue) row.AmountBPPayment = dto.AmountBPPayment.Value;
            if (dto.AmountBPWarranty.HasValue) row.AmountBPWarranty = dto.AmountBPWarranty.Value;
            if (dto.AmountBPLocal.HasValue) row.AmountBPLocal = dto.AmountBPLocal.Value;
            if (dto.AmountBPPaymentInsurance.HasValue) row.AmountBPPaymentInsurance = dto.AmountBPPaymentInsurance.Value;
            if (dto.AmountPartRO.HasValue) row.AmountPartRO = dto.AmountPartRO.Value;
            if (dto.AmountPartSO.HasValue) row.AmountPartSO = dto.AmountPartSO.Value;
            if (dto.AmountOill.HasValue) row.AmountOill = dto.AmountOill.Value;
            if (dto.AmountServiceGJ.HasValue) row.AmountServiceGJ = dto.AmountServiceGJ.Value;
            if (dto.AmountServiceBP.HasValue) row.AmountServiceBP = dto.AmountServiceBP.Value;
            if (dto.HourGJ.HasValue) row.HourGJ = dto.HourGJ.Value;
            if (dto.HourBP.HasValue) row.HourBP = dto.HourBP.Value;

            await db.SaveChangesAsync();

            return Results.Ok(new
            {
                id = row.Id,
                autoID = row.AutoID,
                dealerCode = row.DealerCode,
                rptYear = row.RptYear,
                rptMonth = row.RptMonth,
                message = "Đã cập nhật thông tin",
                data = ProjectDisplayKpiRow(row, row.RptBy ?? "")
            });
        }).RequireAuthorization();

        // Kiểm tra đủ các tháng 1..tháng hiện tại trước khi xuất Excel (exportToExcelByXML — FrmReportDisplay_KPI.cs:343-361)
        app.MapGet("/api/mod/reports/display-kpi/export-check", async (
            AppDbContext db, ITenantContext t, ClaimsPrincipal user,
            string? dealerCode, string? rptYear, string? userDealerCode) =>
        {
            var yr = Clean(rptYear);
            if (yr is null || !Regex.IsMatch(yr, @"^\d{4}$") || !int.TryParse(yr, out var yrNum))
                return Results.BadRequest(new { error = "ErrCarSv.Ser_RptKPI_Export", message = "Năm không đúng định dạng" });

            var (isHtc, effUserDealer) = ResolveDealerScope(user, userDealerCode);
            var dealer = Clean(dealerCode)?.ToUpperInvariant() ?? (isHtc ? null : effUserDealer);
            if (dealer is null)
                return Results.BadRequest(new { error = "ErrCarSv.Ser_RptKPI_Export", message = "Phải chọn đại lý!" });
            if (!isHtc && !string.Equals(dealer, effUserDealer, StringComparison.OrdinalIgnoreCase))
                return Results.Json(new { error = "ErrCarSv.CommonAppData_MstDealerCannotAccess", message = "Không có quyền xuất KPI đại lý khác!" }, statusCode: 403);

            var rows = await db.RptKpiLegacies
                .Where(x => x.OrgId == t.OrgId && x.DealerCode == dealer && x.RptYear == yr && (x.Status == "1" || x.Status == null))
                .AsNoTracking().ToListAsync();

            var byMonth = new Dictionary<int, RptKpiLegacy>();
            foreach (var r in rows)
            {
                if (int.TryParse(Clean(r.RptMonth), out var m) && m is >= 1 and <= 12)
                    byMonth[m] = r;
            }

            // Guard FrmReportDisplay_KPI.cs:345-361: bắt buộc đã lưu đủ từ tháng 1 đến tháng hiện tại (nếu năm hiện tại)
            var requiredUpTo = yrNum == DateTime.Now.Year ? DateTime.Now.Month : 12;
            for (int m = 1; m <= requiredUpTo; m++)
            {
                if (!byMonth.ContainsKey(m))
                {
                    return Results.BadRequest(new
                    {
                        error = "ErrCarSv.Ser_RptKPI_ExportMissingMonth",
                        missingMonth = m,
                        message = $"Dữ liệu báo cáo KPI của tháng {m} chưa được lưu."
                    });
                }
            }

            // RefineDateTableKPI (pad đủ 12 tháng = 0 cho các tháng còn lại trong năm)
            var padded = new List<object>();
            for (int m = 1; m <= 12; m++)
            {
                if (byMonth.TryGetValue(m, out var r))
                    padded.Add(ProjectDisplayKpiRow(r, r.RptBy ?? ""));
                else
                    padded.Add(new
                    {
                        id = 0L, autoID = "", dealerCode = dealer, rptYear = yr, rptMonth = m.ToString(),
                        rptBy = "", userName = "", status = "1", createdDate = (string?)null,
                        advisoryNumber = 0m, enginerNumber = 0m, enginerBP = 0m, staffOrther = 0m,
                        cavityRONumber = 0m, cavityBPNumber = 0m, cavityParkingNumber = 0m,
                        countPaymentGJ = 0m, countWarrantyGJ = 0m, countLocalGJ = 0m, countRepairedGJ = 0m, countOtherGJ = 0m,
                        countPaymentBP = 0m, countWarrantyBP = 0m, countInsurancePaymentBP = 0m, countLocalBP = 0m, countRepairedBP = 0m, countOrtherBP = 0m,
                        amountGJPayment = 0m, amountGJWarranty = 0m, amountGJLocal = 0m,
                        amountBPPayment = 0m, amountBPWarranty = 0m, amountBPLocal = 0m, amountBPPaymentInsurance = 0m,
                        amountPartRO = 0m, amountPartSO = 0m, amountOill = 0m,
                        amountServiceGJ = 0m, amountServiceBP = 0m, hourGJ = 0m, hourBP = 0m
                    });
            }

            var dl = await db.Dealers.FirstOrDefaultAsync(d => d.OrgId == t.OrgId && d.DealerCode == dealer);
            return Results.Ok(new
            {
                dealerCode = dealer,
                dealerName = dl?.DealerName ?? dealer,
                rptYear = yr,
                requiredUpToMonth = requiredUpTo,
                months = padded
            });
        }).RequireAuthorization();

        // =========================================================================
        // CỤM W3-3: BÁO CÁO DỰ KIẾN KẾ HOẠCH GIAO XE ĐẠI LÝ — FrmRptEstimateDeliveryPlan.cs
        // Nguồn LIVE: zTemp.0.21.PlanDelivery.cs:26, 302; RptSQLQuery.cs:11511; 0.21.PlanDelivery.cs:24
        // =========================================================================

        // Lấy thời gian tính báo cáo gần nhất (Auto_EstimateDeliveryPlan_Get_New20181115)
        app.MapGet("/api/mod/reports/estimate-delivery-plan/last-calc", async (
            AppDbContext db, ITenantContext t, ClaimsPrincipal user, string? userDealerCode) =>
        {
            var (isHtc, effUserDealer) = ResolveDealerScope(user, userDealerCode);
            var (atedpNo, createDTime, createdBy, rowCount) = await GetLatestEstimateCalcLogAsync(db, t.OrgId);
            var dealers = await db.Dealers
                .Where(d => d.OrgId == t.OrgId && (d.FlagActive == "1" || d.FlagActive == null))
                .OrderBy(d => d.DealerCode)
                .Select(d => new { d.DealerCode, d.DealerName })
                .ToListAsync();
            if (!isHtc && effUserDealer is not null)
                dealers = dealers.Where(d => string.Equals(d.DealerCode, effUserDealer, StringComparison.OrdinalIgnoreCase)).ToList();

            var today = DateTime.Today;
            var maxDateTo = new DateTime(today.Year, today.Month, 1).AddMonths(2).AddDays(-1);
            return Results.Ok(new
            {
                sourceMethod = "Auto_EstimateDeliveryPlan_Get_New20181115 (zTemp.0.21.PlanDelivery.cs:302)",
                isHtc,
                canCalReport = isHtc,
                lockedDealerCode = isHtc ? null : effUserDealer,
                atedpNo,
                createDTime = createDTime?.ToString("yyyy-MM-dd HH:mm:ss"),
                createdBy,
                rowCount,
                defaultDateFrom = today.ToString("yyyy-MM-dd"),
                defaultDateTo = new DateTime(today.Year, today.Month, DateTime.DaysInMonth(today.Year, today.Month)).ToString("yyyy-MM-dd"),
                maxDateTo = maxDateTo.ToString("yyyy-MM-dd"),
                dealers
            });
        }).RequireAuthorization();

        // Tính báo cáo / lưu kế hoạch dự kiến giao xe (DMS40_Auto_EstimateDeliveyPlan + Rpt_EstimateDeliveryPlan_SaveX_New20191021)
        app.MapPost("/api/mod/reports/estimate-delivery-plan/calculate", async (
            EstimateDeliveryPlanCalcDto? dto, AppDbContext db, ITenantContext t, ClaimsPrincipal user, string? userDealerCode) =>
        {
            var (isHtc, effUserDealer) = ResolveDealerScope(user, userDealerCode);
            if (!isHtc)
                return Results.Json(new
                {
                    error = "ErrHTC.CommonHTCDirectRequired",
                    message = $"Chỉ người dùng HTC mới có quyền chạy Tính báo cáo kế hoạch giao xe (user hiện tại: {effUserDealer})."
                }, statusCode: 403);

            var now = DateTime.Now;
            var today = DateTime.Today;
            var who = user.Identity?.Name ?? "system";
            var atedpNo = $"ATEDP-{now:yyyyMMddHHmmss}";

            var toInsert = new List<RptEstimateDeliveryPlan>();

            if (dto?.Items is not null && dto.Items.Count > 0)
            {
                foreach (var it in dto.Items)
                {
                    var dlCode = Clean(it.DealerCode)?.ToUpperInvariant();
                    var mCode = Clean(it.ModelCode)?.ToUpperInvariant();
                    if (dlCode is null || mCode is null)
                        return Results.BadRequest(new { error = "ErrHTC.Rpt_EstimateDeliveryPlan_SaveX", message = "DealerCode và ModelCode bắt buộc nhập!" });
                    if ((it.Qty ?? 0m) < 0m || (it.QtyCanMapVIN ?? 0m) < 0m)
                        return Results.BadRequest(new { error = "ErrHTC.Rpt_EstimateDeliveryPlan_Save_InvalidQty", message = "Số lượng Qty / QtyCanMapVIN không được âm!" });

                    toInsert.Add(new RptEstimateDeliveryPlan
                    {
                        OrgId = t.OrgId,
                        DealerCode = dlCode,
                        ModelCode = mCode,
                        SpecCode = Clean(it.SpecCode)?.ToUpperInvariant(),
                        ColorExtCode = Clean(it.ColorExtCode)?.ToUpperInvariant(),
                        Date = (it.Date ?? today).Date,
                        ApprovedDate = it.ApprovedDate?.Date,
                        SOCode = Clean(it.SOCode)?.ToUpperInvariant(),
                        QtyCanMapVIN = it.QtyCanMapVIN ?? 0m,
                        Qty = it.Qty ?? 0m,
                        CreatedAt = now
                    });
                }
            }
            else
            {
                // Tự động tổng hợp từ SalesOrders đã duyệt + SalesOrderLines + CarVinMasters khả dụng
                var approvedOrders = await db.SalesOrders
                    .AsNoTracking()
                    .Where(o => o.OrgId == t.OrgId && (o.Status == "A" || o.Status == "A2" || o.Status == "Approved"))
                    .ToListAsync();
                var orderMap = approvedOrders.ToDictionary(o => o.Id);
                var orderIds = approvedOrders.Select(o => o.Id).ToList();

                var lines = orderIds.Count == 0
                    ? new List<SalesOrderLine>()
                    : await db.SalesOrderLines.AsNoTracking().Where(l => l.OrgId == t.OrgId && orderIds.Contains(l.SalesOrderId)).ToListAsync();

                var colors = await db.MstCarColors.Where(c => c.OrgId == t.OrgId).AsNoTracking().ToListAsync();
                var colorExtLookup = colors
                    .GroupBy(c => $"{c.ModelCode}|{c.ColorCode}", StringComparer.OrdinalIgnoreCase)
                    .ToDictionary(g => g.Key, g => g.First().ColorExtCode ?? g.First().ColorCode, StringComparer.OrdinalIgnoreCase);

                var availVins = await db.CarVinMasters
                    .Where(v => v.OrgId == t.OrgId && (v.FlagActive == "1" || v.FlagActive == null) && v.FlagMapVIN != "1")
                    .AsNoTracking().ToListAsync();

                foreach (var ln in lines)
                {
                    if (!orderMap.TryGetValue(ln.SalesOrderId, out var ord)) continue;
                    var qty = (decimal)(ln.ApprovedQuantity ?? ln.RequestedQuantity);
                    if (qty <= 0) continue;

                    var colorKey = $"{ln.ModelCode}|{ln.ColorCode ?? ""}";
                    var colorExt = colorExtLookup.TryGetValue(colorKey, out var ce) ? ce : (ln.ColorCode ?? "");
                    var estDate = (ln.RequestedDate ?? ord.LatestDeliveryDate ?? today).Date;
                    if (estDate < today) estDate = today;

                    var canMap = availVins.Count(v =>
                        string.Equals(v.ModelCode, ln.ModelCode, StringComparison.OrdinalIgnoreCase)
                        && (string.IsNullOrWhiteSpace(ln.SpecCode) || string.Equals(v.SpecCode ?? v.ActualSpec, ln.SpecCode, StringComparison.OrdinalIgnoreCase))
                        && (string.IsNullOrWhiteSpace(ln.ColorCode) || string.Equals(v.ColorCode, ln.ColorCode, StringComparison.OrdinalIgnoreCase)));

                    toInsert.Add(new RptEstimateDeliveryPlan
                    {
                        OrgId = t.OrgId,
                        DealerCode = ord.DealerCode,
                        ModelCode = ln.ModelCode,
                        SpecCode = ln.SpecCode,
                        ColorExtCode = colorExt,
                        Date = estDate,
                        ApprovedDate = (ln.ApprovedDate ?? ord.ApprovedDate ?? ord.ApprovedDate2 ?? ord.CreatedAt).Date,
                        SOCode = ord.SoCode,
                        QtyCanMapVIN = Math.Min(qty, canMap),
                        Qty = qty,
                        CreatedAt = now
                    });
                }
            }

            // Luật chuẩn 0.21.PlanDelivery.cs:174: xóa các dòng có Date >= Today rồi ghi mới
            var existingFuture = await db.RptEstimateDeliveryPlans
                .Where(x => x.OrgId == t.OrgId && x.Date >= today)
                .ToListAsync();
            if (existingFuture.Count > 0)
                db.RptEstimateDeliveryPlans.RemoveRange(existingFuture);

            if (toInsert.Count > 0)
                db.RptEstimateDeliveryPlans.AddRange(toInsert);

            await db.SaveChangesAsync();
            await InsertEstimateCalcLogAsync(db, t.OrgId, atedpNo, now, who, toInsert.Count);

            return Results.Ok(new
            {
                atedpNo,
                createDTime = now.ToString("yyyy-MM-dd HH:mm:ss"),
                rowCount = toInsert.Count,
                message = "Tính báo cáo thành công!"
            });
        }).RequireAuthorization();

        // Tra cứu báo cáo dự kiến kế hoạch giao xe (DMS40_Rpt_EstimateDeliveryPlan_New20181115 / _WH_New20181119)
        app.MapGet("/api/mod/reports/estimate-delivery-plan", async (
            AppDbContext db, ITenantContext t, ClaimsPrincipal user,
            DateTime? dateFrom,
            DateTime? dateTo,
            string? dealerCode,
            bool? dataWH,
            string? userDealerCode) =>
        {
            // Guard 1 & 2: Bắt buộc nhập dateFrom & dateTo (FrmRptEstimateDeliveryPlan.cs:245-261 & zTemp:188)
            if (dateFrom is null)
                return Results.BadRequest(new
                {
                    error = "ErrHTC.DMS40_Rpt_EstimateDeliveryPlan_DateFromIsNotNull",
                    message = "Chưa chọn Ngày dự kiến KTCL từ!"
                });
            if (dateTo is null)
                return Results.BadRequest(new
                {
                    error = "ErrHTC.DMS40_Rpt_EstimateDeliveryPlan_DateToIsNotNull",
                    message = "Chưa chọn Ngày dự kiến KTCL đến!"
                });

            var dtFrom = dateFrom.Value.Date;
            var dtTo = dateTo.Value.Date;
            if (dtTo < dtFrom)
                return Results.BadRequest(new
                {
                    error = "ErrHTC.DMS40_Rpt_EstimateDeliveryPlan_InvalidDateRange",
                    message = "Ngày dự kiến KTCL đến không được nhỏ hơn Ngày dự kiến KTCL từ!"
                });

            // Guard 3: Giới hạn maxDateTo = ngày cuối tháng kế tiếp theo FrmRptEstimateDeliveryPlan.cs:221-225
            var maxDateTo = new DateTime(dtFrom.Year, dtFrom.Month, 1).AddMonths(2).AddDays(-1);
            if (dtTo > maxDateTo)
                return Results.BadRequest(new
                {
                    error = "ErrHTC.DMS40_Rpt_EstimateDeliveryPlan_DateRangeExceeded",
                    message = $"Ngày dự kiến KTCL đến không được vượt quá cuối tháng kế tiếp ({maxDateTo:yyyy-MM-dd})!"
                });

            // Phân quyền đại lý (ReportService.cs:5697-5698: HTC -> "", đại lý -> khóa theo DealerCode)
            var (isHtc, effUserDealer) = ResolveDealerScope(user, userDealerCode);
            var reqDealer = Clean(dealerCode)?.ToUpperInvariant();
            if (!isHtc && effUserDealer is not null)
            {
                if (reqDealer is not null && !string.Equals(reqDealer, effUserDealer, StringComparison.OrdinalIgnoreCase))
                    return Results.Json(new
                    {
                        error = "ErrHTC.CommonAppData_MstDealerCannotAccess",
                        message = $"Đại lý {effUserDealer} không có quyền xem kế hoạch giao xe của đại lý {reqDealer}!"
                    }, statusCode: 403);
                reqDealer = effUserDealer;
            }

            var planQuery = db.RptEstimateDeliveryPlans
                .Where(x => x.OrgId == t.OrgId && x.Date >= dtFrom && x.Date <= dtTo);
            if (reqDealer is not null)
                planQuery = planQuery.Where(x => x.DealerCode == reqDealer);

            var planRows = await planQuery
                .OrderBy(x => x.DealerCode).ThenBy(x => x.ModelCode).ThenBy(x => x.SpecCode).ThenBy(x => x.Date)
                .AsNoTracking().ToListAsync();

            // Khung tháng MapVINDate: ngày đầu -> cuối tháng của dateFrom (zTemp.0.21.PlanDelivery.cs:208-212)
            var mapVinFrom = new DateTime(dtFrom.Year, dtFrom.Month, 1);
            var mapVinTo = mapVinFrom.AddMonths(1).AddDays(-1);

            var dealers = await db.Dealers.Where(d => d.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var provinces = await db.MstProvinces.Where(p => p.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var areas = await db.Areas.Where(a => a.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var models = await db.CarModelStds.Where(m => m.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var specs = await db.CarSpecs.Where(s => s.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var colors = await db.MstCarColors.Where(c => c.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var cars = await db.CarVinMasters.Where(c => c.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var salesOrders = await db.SalesOrders.Where(o => o.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var soLines = await db.SalesOrderLines.Where(l => l.OrgId == t.OrgId).AsNoTracking().ToListAsync();

            var dealerMap = dealers.GroupBy(d => d.DealerCode, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
            var provMap = provinces.GroupBy(p => p.ProvinceCode, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
            var areaMap = areas.GroupBy(a => a.AreaCode, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
            var modelMap = models.GroupBy(m => m.ModelCode, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First().ModelName ?? g.Key, StringComparer.OrdinalIgnoreCase);
            var specMap = specs.GroupBy(s => s.SpecCode, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First().SpecDesc ?? g.Key, StringComparer.OrdinalIgnoreCase);

            var colorByCodeMap = colors
                .GroupBy(c => $"{c.ModelCode}|{c.ColorCode}", StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
            var colorByExtMap = colors
                .Where(c => !string.IsNullOrWhiteSpace(c.ColorExtCode))
                .GroupBy(c => $"{c.ModelCode}|{c.ColorExtCode}", StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

            // Map ApprovedDate từ Ord_SalesOrderDetail (RptSQLQuery.cs:11562-11566)
            var soById = salesOrders.ToDictionary(o => o.Id);
            var soLineApprMap = new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);
            foreach (var ln in soLines)
            {
                if (!soById.TryGetValue(ln.SalesOrderId, out var ord)) continue;
                var apDt = ln.ApprovedDate ?? ord.ApprovedDate ?? ord.ApprovedDate2;
                if (!apDt.HasValue) continue;
                var k = $"{ord.SoCode}|{ln.ModelCode}|{ln.SpecCode ?? ""}|{ln.ColorCode ?? ""}";
                soLineApprMap[k] = apDt.Value.Date;
            }

            // Tính QtyNotMap và QtyMap theo khóa 6 cột (DealerCode, ModelCode, SpecCode, ColorExtCode, ApprovedDate, SOCode) — RptSQLQuery.cs:11551-11678
            string BuildCarKey(string dl, string mc, string sp, string ext, string apDate, string so)
                => $"{dl.ToUpperInvariant()}|{mc.ToUpperInvariant()}|{sp.ToUpperInvariant()}|{ext.ToUpperInvariant()}|{apDate}|{so.ToUpperInvariant()}";

            var notMapCount = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            var mapCount = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

            foreach (var c in cars)
            {
                var dl = Clean(c.DealerCode) ?? "";
                var mc = Clean(c.ModelCode) ?? "";
                var sp = Clean(c.SpecCode) ?? Clean(c.ActualSpec) ?? "";
                var cc = Clean(c.ColorCode) ?? "";
                var ext = colorByCodeMap.TryGetValue($"{mc}|{cc}", out var mcc) && !string.IsNullOrWhiteSpace(mcc.ColorExtCode)
                    ? mcc.ColorExtCode!
                    : cc;
                var so = Clean(c.SOCode) ?? "";
                var rootSp = Clean(c.RootSpec) ?? sp;
                string apDateStr = "";
                if (soLineApprMap.TryGetValue($"{so}|{mc}|{rootSp}|{cc}", out var apDt))
                    apDateStr = apDt.ToString("yyyy-MM-dd");
                else if (soLineApprMap.TryGetValue($"{so}|{mc}|{sp}|{cc}", out var apDt2))
                    apDateStr = apDt2.ToString("yyyy-MM-dd");

                var keyExact = BuildCarKey(dl, mc, sp, ext, apDateStr, so);
                var keyNoAppr = BuildCarKey(dl, mc, sp, ext, "", so);

                var isMapped = !string.IsNullOrWhiteSpace(c.VIN) && !string.Equals(c.FlagMapVIN, "0", StringComparison.OrdinalIgnoreCase);
                if (!isMapped)
                {
                    notMapCount[keyExact] = notMapCount.GetValueOrDefault(keyExact) + 1;
                    if (!string.IsNullOrEmpty(apDateStr))
                        notMapCount[keyNoAppr] = notMapCount.GetValueOrDefault(keyNoAppr) + 1;
                }
                else if (c.MapVINDate.HasValue && c.MapVINDate.Value.Date >= mapVinFrom && c.MapVINDate.Value.Date <= mapVinTo)
                {
                    mapCount[keyExact] = mapCount.GetValueOrDefault(keyExact) + 1;
                    if (!string.IsNullOrEmpty(apDateStr))
                        mapCount[keyNoAppr] = mapCount.GetValueOrDefault(keyNoAppr) + 1;
                }
            }

            // Vùng đại lý cấp 2 chuẩn RptSQLQuery.cs:11682-11714
            (string areaCode, string areaName) ResolveAreaLevel2(Dealer? dl)
            {
                if (dl is null || string.IsNullOrWhiteSpace(dl.ProvinceCode)) return ("", "");
                if (!provMap.TryGetValue(dl.ProvinceCode, out var prov) || string.IsNullOrWhiteSpace(prov.AreaCode)) return ("", "");
                if (!areaMap.TryGetValue(prov.AreaCode, out var ar)) return ("", "");
                var code = ar.Level == 3 ? (ar.AreaRootCode ?? ar.AreaCode) : (ar.Level == 2 ? ar.AreaCode : "");
                if (string.IsNullOrWhiteSpace(code)) return ("", "");
                return areaMap.TryGetValue(code, out var ar2) ? (code, ar2.AreaName) : (code, code);
            }

            // Đủ 18 cột chuẩn FrmRptEstimateDeliveryPlan.cs:94-112 & 471-492
            var rows = planRows.Select(p =>
            {
                dealerMap.TryGetValue(p.DealerCode, out var dl);
                var (areaCodeDealer, areaNameDealer) = ResolveAreaLevel2(dl);
                var mc = p.ModelCode ?? "";
                var sp = p.SpecCode ?? "";
                var ext = p.ColorExtCode ?? "";
                var so = p.SOCode ?? "";
                var apDateStr = p.ApprovedDate?.ToString("yyyy-MM-dd") ?? "";
                var apMonthStr = p.ApprovedDate?.ToString("yyyy-MM") ?? "";

                var keyExact = BuildCarKey(p.DealerCode, mc, sp, ext, apDateStr, so);
                var keyNoAppr = BuildCarKey(p.DealerCode, mc, sp, ext, "", so);

                var qtyMap = mapCount.TryGetValue(keyExact, out var qm) ? qm : mapCount.GetValueOrDefault(keyNoAppr);
                var qtyNotMap = notMapCount.TryGetValue(keyExact, out var qnm) ? qnm : notMapCount.GetValueOrDefault(keyNoAppr);

                var colorNameVn = colorByExtMap.TryGetValue($"{mc}|{ext}", out var cExt)
                    ? (cExt.ColorExtNameVN ?? cExt.ColorExtName ?? ext)
                    : (colorByCodeMap.TryGetValue($"{mc}|{ext}", out var cCd) ? (cCd.ColorExtNameVN ?? cCd.ColorExtName ?? ext) : ext);

                return new EstimateDeliveryPlanRow(
                    p.Id,
                    p.DealerCode,
                    dl?.DealerName ?? p.DealerCode,
                    mc,
                    modelMap.TryGetValue(mc, out var mn) ? mn : mc,
                    sp,
                    specMap.TryGetValue(sp, out var sd) ? sd : sp,
                    ext,
                    colorNameVn,
                    qtyMap,
                    qtyNotMap,
                    p.Date.ToString("yyyy-MM-dd"),
                    p.Qty ?? 0m,
                    p.QtyCanMapVIN ?? 0m,
                    areaCodeDealer,
                    areaNameDealer,
                    dl?.HTCStaffInCharge ?? "",
                    apDateStr,
                    apMonthStr,
                    so
                );
            }).ToList();

            // Pivot Tab 1: Số lượng KTCL dự kiến (Row: Dealer/Model/Spec × Col: Date, Data: Sum(Qty))
            var dates = rows.Select(r => r.Date).Distinct().OrderBy(d => d).ToList();
            var pivotKtcl = rows
                .GroupBy(r => new { r.DealerCode, r.DealerName, r.ModelCode, r.ModelName, r.SpecCode, r.SpecDescription })
                .OrderBy(g => g.Key.DealerCode).ThenBy(g => g.Key.ModelCode).ThenBy(g => g.Key.SpecCode)
                .Select(g =>
                {
                    var byDate = g.GroupBy(x => x.Date).ToDictionary(dg => dg.Key, dg => dg.Sum(x => x.Qty));
                    return new
                    {
                        g.Key.DealerCode,
                        g.Key.DealerName,
                        g.Key.ModelCode,
                        g.Key.ModelName,
                        g.Key.SpecCode,
                        g.Key.SpecDescription,
                        byDate,
                        rowTotal = g.Sum(x => x.Qty)
                    };
                }).ToList();

            var ktclColTotals = dates.ToDictionary(d => d, d => rows.Where(r => r.Date == d).Sum(r => r.Qty));

            // Pivot Tab 2: Số lượng map VIN (Row: Dealer/Model/Spec/Color × Data: QtyMap, QtyNotMap, QtyCanMapVIN)
            var pivotMapVin = rows
                .GroupBy(r => new { r.DealerCode, r.DealerName, r.ModelCode, r.ModelName, r.SpecCode, r.SpecDescription, r.ColorExtCode, r.ColorExtNameVN })
                .OrderBy(g => g.Key.DealerCode).ThenBy(g => g.Key.ModelName).ThenBy(g => g.Key.SpecDescription).ThenBy(g => g.Key.ColorExtNameVN)
                .Select(g => new
                {
                    g.Key.DealerCode,
                    g.Key.DealerName,
                    g.Key.ModelCode,
                    g.Key.ModelName,
                    g.Key.SpecCode,
                    g.Key.SpecDescription,
                    g.Key.ColorExtCode,
                    g.Key.ColorExtNameVN,
                    qtyMap = g.Sum(x => x.QtyMap),
                    qtyNotMap = g.Sum(x => x.QtyNotMap),
                    qtyCanMapVIN = g.Sum(x => x.QtyCanMapVIN),
                    qty = g.Sum(x => x.Qty)
                }).ToList();

            var (atedpNo, createDTime, _, _) = await GetLatestEstimateCalcLogAsync(db, t.OrgId);

            return Results.Ok(new
            {
                sourceMethod = dataWH == true
                    ? "DMS40_Rpt_EstimateDeliveryPlan_WH_New20181119 (Biz.HTC.WH.cs:164543)"
                    : "DMS40_Rpt_EstimateDeliveryPlan_New20181115 (zTemp.0.21.PlanDelivery.cs:26)",
                dataWH = dataWH == true,
                dateFrom = dtFrom.ToString("yyyy-MM-dd"),
                dateTo = dtTo.ToString("yyyy-MM-dd"),
                mapVinDateFrom = mapVinFrom.ToString("yyyy-MM-dd"),
                mapVinDateTo = mapVinTo.ToString("yyyy-MM-dd"),
                atedpNo,
                lastCalDTime = createDTime?.ToString("yyyy-MM-dd HH:mm:ss"),
                count = rows.Count,
                dates,
                rows,
                pivotKtcl,
                ktclColTotals,
                grandTotalQty = rows.Sum(r => r.Qty),
                pivotMapVin,
                grandTotalQtyMap = rows.Sum(r => r.QtyMap),
                grandTotalQtyNotMap = rows.Sum(r => r.QtyNotMap),
                grandTotalQtyCanMapVIN = rows.Sum(r => r.QtyCanMapVIN)
            });
        }).RequireAuthorization();

        // =========================================================================
        // CỤM W3-4: BÁO CÁO CẢNH BÁO XE BÁN LẺ (GPS UNMAP > 24H) — FrmRptBaoCaoCanhBaoXeBanLe.cs
        // Nguồn LIVE: BizHTC.ZTempGPS.cs:6840 (Rpt_WarningDealRetail_ForGPS_New20200610) & Biz.HTC.WH.cs:151901 (_WH)
        // =========================================================================

        app.MapGet("/api/mod/reports/warning-deal-retail", async (
            AppDbContext db, ITenantContext t, ClaimsPrincipal user,
            string? vin,
            DateTime? unMapDateTimeFrom,
            DateTime? unMapDateTimeTo,
            bool? checkWH,
            string? userDealerCode) =>
        {
            var isWh = checkWH == true;
            var errCode = isWh ? "ErrHTC.Rpt_WarningDealRetail_ForGPS_WH" : "ErrHTC.Rpt_WarningDealRetail_ForGPS";

            if (unMapDateTimeFrom.HasValue && unMapDateTimeTo.HasValue && unMapDateTimeTo.Value < unMapDateTimeFrom.Value)
                return Results.BadRequest(new
                {
                    error = errCode,
                    message = "Thời điểm tháo đến không được nhỏ hơn Thời điểm tháo từ!"
                });

            var (isHtc, effUserDealer) = ResolveDealerScope(user, userDealerCode);
            var vinFilter = Clean(vin);

            // B1: #tbl_Sto_StoTransactionGPS_Filter — RefType = 'GPSUNMAPVIN', lọc VINUnMap & UnMapDateTime (BizHTC.ZTempGPS.cs:6918-6949)
            var txList = await db.GpsTransactions
                .Where(g => g.OrgId == t.OrgId && g.RefType == "GPSUNMAPVIN" && g.UnMapDateTime != null)
                .AsNoTracking().ToListAsync();

            var filteredTx = txList.Where(g =>
            {
                var txVin = Clean(g.VINUnMap) ?? Clean(g.Vin);
                if (txVin is null) return false;
                if (vinFilter is not null && !txVin.Contains(vinFilter, StringComparison.OrdinalIgnoreCase))
                    return false;
                if (unMapDateTimeFrom.HasValue && g.UnMapDateTime!.Value < unMapDateTimeFrom.Value)
                    return false;
                if (unMapDateTimeTo.HasValue && g.UnMapDateTime!.Value > unMapDateTimeTo.Value)
                    return false;
                return true;
            }).ToList();

            // B2: #tbl_AutoId_MapOnline — loại bỏ các VIN đã map lại vào thiết bị GPS trong Sto_StoBalanceGPS (BizHTC.ZTempGPS.cs:6953-6980)
            var balances = await db.GpsBalances.Where(b => b.OrgId == t.OrgId && b.Vin != null).AsNoTracking().ToListAsync();
            bool IsRemappedOnline(GpsTransaction tx, string txVin)
            {
                return balances.Any(b =>
                    !string.IsNullOrWhiteSpace(b.Vin)
                    && string.Equals(b.Vin.Trim(), txVin, StringComparison.OrdinalIgnoreCase)
                    && (string.IsNullOrWhiteSpace(tx.StorageCode) || string.IsNullOrWhiteSpace(b.StorageCode)
                        || string.Equals(tx.StorageCode.Trim(), b.StorageCode.Trim(), StringComparison.OrdinalIgnoreCase))
                    && (b.MapStatus == "1" || string.Equals(b.Status, "Mapped", StringComparison.OrdinalIgnoreCase)));
            }

            // #tbl_VIN_Filter: nhóm theo VIN lấy max(UnMapDateTime) & max(AutoId)
            var vinFilterList = filteredTx
                .Select(tx => (tx, vinKey: (Clean(tx.VINUnMap) ?? Clean(tx.Vin))!.ToUpperInvariant()))
                .Where(x => !IsRemappedOnline(x.tx, x.vinKey))
                .GroupBy(x => x.vinKey, StringComparer.OrdinalIgnoreCase)
                .Select(g =>
                {
                    var latest = g.OrderByDescending(x => x.tx.UnMapDateTime).ThenByDescending(x => x.tx.Id).First();
                    return (
                        VIN: g.Key,
                        UnMapDateTime: latest.tx.UnMapDateTime!.Value,
                        AutoId: latest.tx.Id
                    );
                })
                .ToList();

            var cars = await db.CarVinMasters.Where(c => c.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var deals = await db.DealerDeals.Where(d => d.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var dealDtls = await db.DealerDealDetails.Where(d => d.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var dlvMinutes = await db.DlvMinutesSet.Where(d => d.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var transMinutes = await db.TransportMinutes.Where(m => m.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var transMinuteCars = await db.TransportMinutesCars.Where(c => c.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var dealers = await db.Dealers.Where(d => d.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var models = await db.CarModelStds.Where(m => m.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var specs = await db.CarSpecs.Where(s => s.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var colors = await db.MstCarColors.Where(c => c.OrgId == t.OrgId).AsNoTracking().ToListAsync();

            var carByVin = cars
                .Where(c => !string.IsNullOrWhiteSpace(c.VIN))
                .GroupBy(c => c.VIN.Trim(), StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
            var dealById = deals.ToDictionary(d => d.Id);
            var dealByNo = deals.GroupBy(d => d.DealNo, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
            var dealerMap = dealers.GroupBy(d => d.DealerCode, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
            var modelMap = models.GroupBy(m => m.ModelCode, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First().ModelName ?? g.Key, StringComparer.OrdinalIgnoreCase);
            var specMap = specs.GroupBy(s => s.SpecCode, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First().SpecDesc ?? g.Key, StringComparer.OrdinalIgnoreCase);
            var colorMap = colors
                .GroupBy(c => $"{c.ModelCode}|{c.ColorCode}", StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
            var tmById = transMinutes.ToDictionary(m => m.Id);

            var sysDate = DateTime.Today;
            var results = new List<object>();
            int idx = 0;

            foreach (var item in vinFilterList.OrderByDescending(x => x.UnMapDateTime))
            {
                if (!carByVin.TryGetValue(item.VIN, out var car)) continue;
                var carId = Clean(car.CarId);
                if (carId is null) continue; // and cc.CarId is not null (BizHTC.ZTempGPS.cs:7131)

                // Tìm Deal hiện hành (FlagCurrent = '1') để xác định Đại lý (DealerCodeBuyer ?? DealerCode)
                var curDtl = dealDtls.FirstOrDefault(d =>
                    d.FlagCurrent == "1"
                    && (string.Equals(d.CarId, carId, StringComparison.OrdinalIgnoreCase)
                        || string.Equals(d.VIN, item.VIN, StringComparison.OrdinalIgnoreCase)));
                DealerDeal? curDeal = (curDtl is not null && dealById.TryGetValue(curDtl.DealId, out var cd)) ? cd : null;

                var effectiveDealerCode = Clean(curDeal?.DealerCodeBuyer) ?? Clean(curDeal?.DealerCode) ?? Clean(car.DealerCode);
                if (effectiveDealerCode is null) continue; // and md.DealerCode is not null (BizHTC.ZTempGPS.cs:7132)
                if (!isHtc && effUserDealer is not null && !string.Equals(effectiveDealerCode, effUserDealer, StringComparison.OrdinalIgnoreCase))
                    continue;

                // #tbl_VIN_DeliveryDate: giao dịch bán lẻ cuối cùng (FlagInitDeal = '0' AND DealerCodeBuyer IS NULL) — BizHTC.ZTempGPS.cs:6984-7003
                var retailMatch = dealDtls
                    .Where(d => string.Equals(d.CarId, carId, StringComparison.OrdinalIgnoreCase)
                             || string.Equals(d.VIN, item.VIN, StringComparison.OrdinalIgnoreCase))
                    .Select(d => (dtl: d, deal: dealById.TryGetValue(d.DealId, out var dl) ? dl : null))
                    .Where(x => x.deal is not null && x.deal.FlagInitDeal == "0" && string.IsNullOrWhiteSpace(x.deal.DealerCodeBuyer))
                    .OrderByDescending(x => x.dtl.DeliveryDate ?? DateTime.MinValue)
                    .FirstOrDefault();

                DateTime? retailDeliveryDate = retailMatch.dtl?.DeliveryDate;
                string dealNo = retailMatch.deal?.DealNo ?? "";

                // Ngày nhận xe bán ngang (DealNoPrevious) — BizHTC.ZTempGPS.cs:7068-7070
                DateTime? deliveryDateBanNgang = null;
                if (curDtl is not null && !string.IsNullOrWhiteSpace(curDtl.DealNoPrevious)
                    && dealByNo.TryGetValue(curDtl.DealNoPrevious.Trim(), out var prvDeal))
                {
                    var prvDtl = dealDtls.FirstOrDefault(d =>
                        d.DealId == prvDeal.Id
                        && (string.Equals(d.CarId, carId, StringComparison.OrdinalIgnoreCase)
                            || string.Equals(d.VIN, item.VIN, StringComparison.OrdinalIgnoreCase)));
                    deliveryDateBanNgang = prvDtl?.DeliveryDate;
                }

                // #tbl_VIN_DlvMnNo: ngày đại lý nhận xe từ BBGN (Sto_DlvMinutes / TransportMinutes) — BizHTC.ZTempGPS.cs:7020-7067
                DateTime? dlvEndDate = dlvMinutes
                    .Where(m => string.Equals(m.VIN, item.VIN, StringComparison.OrdinalIgnoreCase)
                             && (m.Status is "A" or "F" or "Confirmed"))
                    .OrderByDescending(m => m.CreatedAt)
                    .Select(m => m.DlvEndDate)
                    .FirstOrDefault();

                if (!dlvEndDate.HasValue)
                {
                    dlvEndDate = transMinuteCars
                        .Where(tc => string.Equals(tc.Vin, item.VIN, StringComparison.OrdinalIgnoreCase) && tc.DtlStatus == "A")
                        .Select(tc => tmById.TryGetValue(tc.MinutesId, out var tm) ? tm : null)
                        .Where(tm => tm is not null && (tm.Status is "A" or "F"))
                        .OrderByDescending(tm => tm!.CreatedAt)
                        .Select(tm => tm!.ApprovedDate ?? tm.TransportMinutesDate)
                        .FirstOrDefault();
                }

                // Bắt buộc có ngày đại lý nhận xe (#tbl_DateDelear_Recive inner join Sto_DlvMinutes — BizHTC.ZTempGPS.cs:7062)
                var dealerReciveDate = deliveryDateBanNgang ?? dlvEndDate;
                if (!dealerReciveDate.HasValue) continue;

                // Luật 1 (BizHTC.ZTempGPS.cs:7130): UnMapDateTime >= IsNull(DeliveryDate_BanNgang, DlvEndDate + ' 00:00:00')
                var thresholdReceive = deliveryDateBanNgang ?? dlvEndDate!.Value.Date;
                if (item.UnMapDateTime < thresholdReceive) continue;

                // Luật 2 (BizHTC.ZTempGPS.cs:7129): datediff(HOUR, UnMapDateTime, IsNull(DeliveryDate, @strSysDate)) > 24
                var deliveryDateCalc = retailDeliveryDate ?? sysDate;
                var totalHourCalc = (int)Math.Floor((deliveryDateCalc - item.UnMapDateTime).TotalHours);
                if (totalHourCalc <= 24) continue;

                var mc = Clean(car.ModelCode) ?? "";
                var specCode = Clean(car.ActualSpec) ?? Clean(car.SpecCode) ?? "";
                var cc = Clean(car.ColorCode) ?? "";
                colorMap.TryGetValue($"{mc}|{cc}", out var mcc);
                dealerMap.TryGetValue(effectiveDealerCode, out var dlEntity);

                idx++;
                results.Add(new
                {
                    index = idx,
                    autoId = item.AutoId,
                    md_DealerCode = effectiveDealerCode,
                    md_DealerName = dlEntity?.DealerName ?? effectiveDealerCode,
                    carId,
                    modelCode = mc,
                    modelName = modelMap.TryGetValue(mc, out var mn) ? mn : mc,
                    specDescription = specMap.TryGetValue(specCode, out var sd) ? sd : specCode,
                    colorCode = cc,
                    colorExtName = mcc?.ColorExtName ?? "",
                    colorExtNameVN = mcc?.ColorExtNameVN ?? "",
                    vin = item.VIN,
                    deliveryDate = retailDeliveryDate?.ToString("yyyy-MM-dd HH:mm:ss"),
                    unMapDateTime = item.UnMapDateTime.ToString("yyyy-MM-dd HH:mm:ss"),
                    dealNo,
                    dealerReciveDate = dealerReciveDate.Value.ToString("yyyy-MM-dd"),
                    deliveryDateCalc = deliveryDateCalc.ToString("yyyy-MM-dd HH:mm:ss"),
                    totalHourCalc
                });
            }

            return Results.Ok(new
            {
                sourceMethod = isWh
                    ? "Rpt_WarningDealRetail_ForGPS_WH_New2018119 (Biz.HTC.WH.cs:151901)"
                    : "Rpt_WarningDealRetail_ForGPS_New20200610 (BizHTC.ZTempGPS.cs:6840)",
                checkWH = isWh,
                vin = vinFilter ?? "",
                unMapDateTimeFrom = unMapDateTimeFrom?.ToString("yyyy-MM-dd HH:mm:ss"),
                unMapDateTimeTo = unMapDateTimeTo?.ToString("yyyy-MM-dd HH:mm:ss"),
                count = results.Count,
                items = results
            });
        }).RequireAuthorization();
    }

    private static object ProjectDisplayKpiRow(RptKpiLegacy r, string userName) => new
    {
        id = r.Id,
        autoID = r.AutoID ?? r.Id.ToString(),
        dealerCode = r.DealerCode ?? "",
        rptYear = r.RptYear ?? "",
        rptMonth = r.RptMonth ?? "",
        rptBy = r.RptBy ?? "",
        userName,
        status = r.Status ?? "1",
        createdDate = r.CreatedDate?.ToString("yyyy-MM-dd"),
        advisoryNumber = r.AdvisoryNumber ?? 0m,
        enginerNumber = r.EnginerNumber ?? 0m,
        enginerBP = r.EnginerBP ?? 0m,
        staffOrther = r.StaffOrther ?? 0m,
        cavityRONumber = r.CavityRONumber ?? 0m,
        cavityBPNumber = r.CavityBPNumber ?? 0m,
        cavityParkingNumber = r.CavityParkingNumber ?? 0m,
        countPaymentGJ = r.CountPaymentGJ ?? 0m,
        countWarrantyGJ = r.CountWarrantyGJ ?? 0m,
        countLocalGJ = r.CountLocalGJ ?? 0m,
        countRepairedGJ = r.CountRepairedGJ ?? 0m,
        countOtherGJ = r.CountOtherGJ ?? 0m,
        countPaymentBP = r.CountPaymentBP ?? 0m,
        countWarrantyBP = r.CountWarrantyBP ?? 0m,
        countInsurancePaymentBP = r.CountInsurancePaymentBP ?? 0m,
        countLocalBP = r.CountLocalBP ?? 0m,
        countRepairedBP = r.CountRepairedBP ?? 0m,
        countOrtherBP = r.CountOrtherBP ?? 0m,
        amountGJPayment = r.AmountGJPayment ?? 0m,
        amountGJWarranty = r.AmountGJWarranty ?? 0m,
        amountGJLocal = r.AmountGJLocal ?? 0m,
        amountBPPayment = r.AmountBPPayment ?? 0m,
        amountBPWarranty = r.AmountBPWarranty ?? 0m,
        amountBPLocal = r.AmountBPLocal ?? 0m,
        amountBPPaymentInsurance = r.AmountBPPaymentInsurance ?? 0m,
        amountPartRO = r.AmountPartRO ?? 0m,
        amountPartSO = r.AmountPartSO ?? 0m,
        amountOill = r.AmountOill ?? 0m,
        amountServiceGJ = r.AmountServiceGJ ?? 0m,
        amountServiceBP = r.AmountServiceBP ?? 0m,
        hourGJ = r.HourGJ ?? 0m,
        hourBP = r.HourBP ?? 0m
    };

    private sealed record EstimateDeliveryPlanRow(
        long Id,
        string DealerCode,
        string DealerName,
        string ModelCode,
        string ModelName,
        string SpecCode,
        string SpecDescription,
        string ColorExtCode,
        string ColorExtNameVN,
        int QtyMap,
        int QtyNotMap,
        string Date,
        decimal Qty,
        decimal QtyCanMapVIN,
        string AreaCodeDealer,
        string AreaNameDealer,
        string HTCStaffInCharge,
        string ApprovedDate,
        string ApprovedMonth,
        string SOCode
    );
}

using System.Globalization;
using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using MiniHTC.Data;
using MiniHTC.Models;

namespace MiniHTC.Modules.Sales;

public static class SalesModuleWave5Endpoints
{
    internal static string LikeEsc(string s) => s.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_");

    private static Task<string?> ResolveDealerScopeAsync(ClaimsPrincipal user, AppDbContext db, Guid orgId) =>
        SalesScopeHelper.ResolveDealerScopeAsync(user, db, orgId);

    private static Task<IResult?> CheckDealerAccessAsync(ClaimsPrincipal user, AppDbContext db, Guid orgId, string? targetDealerCode) =>
        SalesScopeHelper.CheckDealerAccessAsync(user, db, orgId, targetDealerCode);

    private static Task<IResult?> CheckHTCDirectAsync(ClaimsPrincipal user, AppDbContext db, Guid orgId) =>
        SalesScopeHelper.CheckHTCDirectAsync(user, db, orgId);

    private static Task<(IResult? Denied, string? EffectiveDealer)> ScopeDealerFilterAsync(
        ClaimsPrincipal user, AppDbContext db, Guid orgId, string? requestedDealerCode) =>
        SalesScopeHelper.ScopeDealerFilterAsync(user, db, orgId, requestedDealerCode);

    private static string CurrentUser(ClaimsPrincipal user) =>
        user.FindFirst("sub")?.Value ?? user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";

    private static IResult Err(string code, string message, int statusCode = 400, object? extra = null) =>
        Results.Json(new { error = code, message, extra }, statusCode: statusCode);

    internal static async Task EnsureWoWorkOrderTableAsync(AppDbContext db)
    {
        var sql = db.Database.IsNpgsql()
            ? """
              CREATE TABLE IF NOT EXISTS public."WO_WorkOrders" (
                "WorkOrderNo" text PRIMARY KEY,
                "CreatedDate" timestamp NOT NULL,
                "CreatedBy" text NULL,
                "ScheduleEndDate" timestamp NULL,
                "LogLUDateTime" timestamp NOT NULL,
                "LogLUBy" text NULL
              )
              """
            : """
              CREATE TABLE IF NOT EXISTS "WO_WorkOrders" (
                "WorkOrderNo" TEXT PRIMARY KEY,
                "CreatedDate" TEXT NOT NULL,
                "CreatedBy" TEXT NULL,
                "ScheduleEndDate" TEXT NULL,
                "LogLUDateTime" TEXT NOT NULL,
                "LogLUBy" TEXT NULL
              )
              """;
        await db.Database.ExecuteSqlRawAsync(sql);
    }

    private sealed record AutoDoEvalCar(
        CarVinMaster Car,
        Dealer Dealer,
        string CarId,
        decimal UnitPriceActual,
        decimal DepositPercent,
        decimal DutyCompletePercent);

    private sealed record AutoDoEvalResult(DOATCondition? ActiveCondition, List<AutoDoEvalCar> Cars);

    private static async Task<AutoDoEvalResult> EvaluateAutoDoEligibleCarsAsync(
        AppDbContext db, Guid orgId, string ruleType, DateTime asOfDate)
    {
        var today = asOfDate.Date;
        DOATCondition? activeCond = null;
        HashSet<string>? allowedModels = null;

        if (ruleType == "RULE2")
        {
            activeCond = await db.DOATConditions
                .Where(c => c.OrgId == orgId && c.FlagActive == "1"
                    && c.EffDateStart <= today && c.EffDateEnd >= today)
                .OrderByDescending(c => c.Id)
                .FirstOrDefaultAsync();
            if (activeCond == null)
                return new AutoDoEvalResult(null, new List<AutoDoEvalCar>());

            if (activeCond.FlagModel == "1")
            {
                allowedModels = (await db.DOATConditionModels
                    .Where(m => m.OrgId == orgId && m.DOATConditionId == activeCond.Id)
                    .Select(m => m.ModelCode.ToUpper())
                    .ToListAsync()).ToHashSet(StringComparer.OrdinalIgnoreCase);
            }
        }

        var autoDealers = (await db.Dealers.Where(d => d.OrgId == orgId && d.FlagAutoLXX == "1").ToListAsync())
            .GroupBy(d => d.DealerCode, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        if (autoDealers.Count == 0)
            return new AutoDoEvalResult(activeCond, new List<AutoDoEvalCar>());

        var cars = await db.CarVinMasters
            .Where(c => c.OrgId == orgId
                && c.VIN != null && c.VIN != ""
                && (c.FlagActive == null || c.FlagActive == "1")
                && c.FlagCarDeliveryOrder == "1"
                && c.DealerCode != null && c.DealerCode != "")
            .ToListAsync();

        var activeDoKeys = (await db.DeliveryOrderCars
            .Where(x => x.OrgId == orgId && (x.ConfirmStatus == "P" || x.ConfirmStatus == "A" || x.ConfirmStatus == "F"))
            .Select(x => new { x.Vin, x.CarId })
            .ToListAsync());
        var doVinSet = activeDoKeys.Where(x => !string.IsNullOrWhiteSpace(x.Vin)).Select(x => x.Vin.ToUpperInvariant()).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var doCarIdSet = activeDoKeys.Where(x => !string.IsNullOrWhiteSpace(x.CarId)).Select(x => x.CarId!.ToUpperInvariant()).ToHashSet(StringComparer.OrdinalIgnoreCase);

        var grtDtls = await (from gd in db.BankGuaranteeDtls.Where(x => x.OrgId == orgId && (x.GuaranteeDetailStatus == "P" || x.GuaranteeDetailStatus == "A" || x.GuaranteeDetailStatus == "F"))
                             join g in db.BankGuarantees.Where(x => x.OrgId == orgId && x.Status != "R" && x.Status != "C") on gd.GuaranteeId equals g.Id
                             select new { gd.CarId, gd.VIN, gd.GuaranteeDetailStatus, g.Status, gd.DateExpired, gd.GrtValue })
            .ToListAsync();

        var specs = (await db.CarSpecs.Where(s => s.OrgId == orgId).AsNoTracking().ToListAsync())
            .GroupBy(s => s.SpecCode, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

        var soTypes = (await db.SalesOrders.Where(s => s.OrgId == orgId).Select(s => new { s.SoCode, s.OrderType }).ToListAsync())
            .GroupBy(s => s.SoCode, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First().OrderType, StringComparer.OrdinalIgnoreCase);

        var carPrices = await db.CarPrices
            .Where(p => p.OrgId == orgId && p.EffectiveDate <= today)
            .AsNoTracking().ToListAsync();

        var openRearrangeVins = (await db.StorageRearrangeDetails
            .Where(d => d.OrgId == orgId && d.RearrangeDtlStatus != "R" && d.RearrangeDtlStatus != "C" && d.RearrangeEndDate == null)
            .Select(d => d.VIN.ToUpper())
            .ToListAsync()).ToHashSet(StringComparer.OrdinalIgnoreCase);

        var openCbVins = (await db.StoCBReqDtls
            .Where(d => d.OrgId == orgId && d.CBReqDtlStatus != "R")
            .Select(d => d.VIN.ToUpper())
            .ToListAsync()).ToHashSet(StringComparer.OrdinalIgnoreCase);

        var depositByCarId = (await (from d in db.PmtPaymentDetails.Where(x => x.OrgId == orgId && x.CarId != null && (x.GuaranteeNo == null || x.GuaranteeNo == ""))
                                     join h in db.PmtPayments.Where(x => x.OrgId == orgId && (x.PaymentStatus == "A" || x.PaymentStatus == "F"))
                                         on d.PaymentNo equals h.PaymentNo
                                     select new { d.CarId, Amt = d.AmountTotal ?? d.Amount ?? 0m }).ToListAsync())
            .GroupBy(x => x.CarId!, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.Sum(z => z.Amt), StringComparer.OrdinalIgnoreCase);

        var result = new List<AutoDoEvalCar>();
        foreach (var c in cars)
        {
            if (string.IsNullOrWhiteSpace(c.MappedVin ?? c.VIN)) continue;
            if (!autoDealers.TryGetValue(c.DealerCode!, out var dlr)) continue;
            if (activeCond != null && activeCond.FlagDealerActive == "1" && dlr.FlagActive == "0") continue;

            var cid = !string.IsNullOrWhiteSpace(c.CarId) ? c.CarId! : c.VIN;
            if (doVinSet.Contains(c.VIN) || doCarIdSet.Contains(cid)) continue;

            // Bảo lãnh trạng thái P/A phải còn hạn (DateExpired >= today)
            var activeGrts = grtDtls.Where(g => string.Equals(g.CarId ?? g.VIN, cid, StringComparison.OrdinalIgnoreCase)
                || string.Equals(g.VIN, c.VIN, StringComparison.OrdinalIgnoreCase)).ToList();
            if (activeGrts.Any(g => g.DateExpired.HasValue && g.DateExpired.Value.Date < today)) continue;

            var actualSpec = !string.IsNullOrWhiteSpace(c.ActualSpec) ? c.ActualSpec! : (c.SpecCode ?? "");
            specs.TryGetValue(actualSpec, out var sp);
            if (sp == null) continue;
            if (!(string.Equals(sp.AssemblyStatus, "CBU", StringComparison.OrdinalIgnoreCase) && c.CustomsClearanceDate.HasValue)
                && !string.Equals(sp.AssemblyStatus, "CKD", StringComparison.OrdinalIgnoreCase))
                continue;

            // Giá thực tế phải khớp với bảng giá Mst_CarPrice hiệu lực mới nhất theo (SOType, Model, Spec, Color)
            if (!c.UnitPriceActual.HasValue || c.UnitPriceActual.Value <= 0) continue;
            var soType = !string.IsNullOrWhiteSpace(c.SOCode) ? soTypes.GetValueOrDefault(c.SOCode!, "") : "";
            var matchedPrice = carPrices
                .Where(p => string.Equals(p.ModelCode, c.ModelCode ?? "", StringComparison.OrdinalIgnoreCase)
                    && string.Equals(p.SpecCode ?? "", c.SpecCode ?? "", StringComparison.OrdinalIgnoreCase)
                    && string.Equals(p.ColorCode ?? "", c.ColorCode ?? "", StringComparison.OrdinalIgnoreCase)
                    && (string.IsNullOrEmpty(soType) || string.IsNullOrEmpty(p.SoType) || string.Equals(p.SoType, soType, StringComparison.OrdinalIgnoreCase)))
                .OrderByDescending(p => p.EffectiveDate)
                .ThenByDescending(p => p.Id)
                .FirstOrDefault();
            if (matchedPrice == null
                || Math.Round(c.UnitPriceActual.Value, 0, MidpointRounding.AwayFromZero)
                    != Math.Round(matchedPrice.Price, 0, MidpointRounding.AwayFromZero))
                continue;

            if (openRearrangeVins.Contains(c.VIN)) continue;
            if (openCbVins.Contains(c.VIN) && !string.Equals(c.TypeCB, "Y", StringComparison.OrdinalIgnoreCase)) continue;

            var depositAmt = depositByCarId.GetValueOrDefault(cid, 0m);
            var grtAfAmt = activeGrts
                .Where(g => g.GuaranteeDetailStatus is "A" or "F" && g.Status is "A" or "F")
                .Sum(g => g.GrtValue);
            var unitPrice = c.UnitPriceActual.Value;
            var depositPct = Math.Round(depositAmt / unitPrice * 100m, 2, MidpointRounding.AwayFromZero);
            var dutyPct = Math.Round((depositAmt + grtAfAmt) / unitPrice * 100m, 2, MidpointRounding.AwayFromZero);

            if (ruleType == "RULE1")
            {
                if (!c.StoreDate.HasValue || !c.CQStartDate.HasValue || !c.TaxPaymentDate.HasValue) continue;
                if (dutyPct < 100m) continue;
            }
            else
            {
                if ((activeCond!.FlagCQEndDate == "1" || activeCond.FlagQCEndDate == "1") && !c.CQStartDate.HasValue) continue;
                if (activeCond.FlagTaxPaymentDate == "1" && !c.TaxPaymentDate.HasValue) continue;
                if (allowedModels != null && !allowedModels.Contains((c.ModelCode ?? "").ToUpperInvariant())) continue;
                if (activeCond.FlagPtmCoc == "1" && (depositPct < activeCond.PtmCocFrom || depositPct > activeCond.PtmCocTo)) continue;
                if ((activeCond.FlagDutyComplete == "1" || activeCond.FlagDutyCompletePercent == "1")
                    && (dutyPct < activeCond.DutyCompleteFrom || dutyPct > activeCond.DutyCompleteTo)) continue;
            }

            result.Add(new AutoDoEvalCar(c, dlr, cid, unitPrice, depositPct, dutyPct));
        }

        return new AutoDoEvalResult(activeCond, result);
    }

    private static async Task<T> RunInTxAsync<T>(AppDbContext db, Func<Task<T>> action)
    {
        if (db.Database.CurrentTransaction != null)
            return await action();
        await using var tx = await db.Database.BeginTransactionAsync();
        try
        {
            var res = await action();
            if (res is System.Runtime.CompilerServices.ITuple tup && tup.Length > 0 && tup[0] is string errCode && !string.IsNullOrEmpty(errCode))
            {
                await tx.RollbackAsync();
                db.ChangeTracker.Clear();
                return res;
            }
            await tx.CommitAsync();
            return res;
        }
        catch
        {
            await tx.RollbackAsync();
            db.ChangeTracker.Clear();
            throw;
        }
    }

    public static WebApplication MapSalesModuleWave5Endpoints(this WebApplication app)
    {
        // =========================================================================
        // 1. FrmMngPO — Quản lý đơn đặt hàng nhà máy HMC (Ord_PurchaseOrder / Detail)
        // =========================================================================
        app.MapGet("/api/sales/po-manage", async (
            AppDbContext db, ITenantContext t, ClaimsPrincipal user,
            string? poCode, string? orderMonthFrom, string? orderMonthTo, string? flagActive) =>
        {
            if (await CheckHTCDirectAsync(user, db, t.OrgId) is { } denied) return denied;

            var q = db.PurchaseOrders.Where(o => o.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(poCode))
            {
                var kw = $"%{LikeEsc(poCode.Trim().ToUpperInvariant())}%";
                q = q.Where(o => EF.Functions.Like(o.POCode.ToUpper(), kw, "\\"));
            }
            if (!string.IsNullOrWhiteSpace(orderMonthFrom))
            {
                var mf = NormalizeMonthFirstDay(orderMonthFrom);
                if (mf != null) q = q.Where(o => string.Compare(o.OrderMonth, mf) >= 0);
            }
            if (!string.IsNullOrWhiteSpace(orderMonthTo))
            {
                var mt = NormalizeMonthFirstDay(orderMonthTo);
                if (mt != null) q = q.Where(o => string.Compare(o.OrderMonth, mt) <= 0);
            }
            if (!string.IsNullOrWhiteSpace(flagActive))
            {
                var fa = flagActive.Trim();
                q = q.Where(o => o.FlagActive == fa);
            }

            var headers = await q.OrderByDescending(o => o.Id).AsNoTracking().ToListAsync();
            var ids = headers.Select(h => h.Id).ToList();
            var lineAgg = ids.Count == 0
                ? new Dictionary<long, (int Lines, int TotalQty)>()
                : (await db.PurchaseOrderLines.Where(l => l.OrgId == t.OrgId && ids.Contains(l.PurchaseOrderId))
                    .Select(l => new { l.PurchaseOrderId, l.Quantity })
                    .ToListAsync())
                    .GroupBy(x => x.PurchaseOrderId)
                    .ToDictionary(g => g.Key, g => (Lines: g.Count(), TotalQty: g.Sum(x => x.Quantity)));

            var items = headers.Select((o, idx) =>
            {
                var agg = lineAgg.GetValueOrDefault(o.Id, (Lines: 0, TotalQty: 0));
                return new
                {
                    index = idx + 1,
                    o.POCode,
                    o.OrderMonth,
                    o.ProductionMonth,
                    o.ExpectedMonth,
                    o.FlagActive,
                    o.CreatedBy,
                    o.CreatedDate,
                    o.LogLUDateTime,
                    o.LogLUBy,
                    lines = agg.Lines,
                    totalQty = agg.TotalQty
                };
            }).ToList();

            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();

        app.MapGet("/api/sales/po-manage/{poCode}/details", async (
            string poCode, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            if (await CheckHTCDirectAsync(user, db, t.OrgId) is { } denied) return denied;
            var code = poCode.Trim().ToUpperInvariant();
            var h = await db.PurchaseOrders.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.POCode == code);
            if (h == null)
                return Results.Json(new { error = "ErrHTC.CommonAppData_OrdPOCodeNotFound", message = $"Không tìm thấy đơn hàng PO '{code}'." }, statusCode: 404);

            var lines = await db.PurchaseOrderLines
                .Where(l => l.OrgId == t.OrgId && l.PurchaseOrderId == h.Id)
                .OrderBy(l => l.Id)
                .AsNoTracking().ToListAsync();

            var specs = (await db.CarSpecs.Where(s => s.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(s => s.SpecCode, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
            var models = (await db.CarModelStds.Where(m => m.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(m => m.ModelCode, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First().ModelName ?? "", StringComparer.OrdinalIgnoreCase);
            var colors = (await db.MstCarColors.Where(c => c.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(c => $"{c.ModelCode}|{c.ColorCode}", StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

            var details = lines.Select((l, idx) =>
            {
                specs.TryGetValue(l.SpecCode, out var sp);
                var mc = !string.IsNullOrWhiteSpace(l.ModelCode) ? l.ModelCode! : (sp?.ModelCode ?? "");
                colors.TryGetValue($"{mc}|{l.ColorCode}", out var col);
                return new
                {
                    index = idx + 1,
                    l.POCode,
                    modelCode = mc,
                    modelName = models.GetValueOrDefault(mc, ""),
                    l.SpecCode,
                    ocnCode = sp?.OCNCode ?? "",
                    specDesc = sp?.SpecDesc ?? "",
                    l.ColorCode,
                    colorNameEL = !string.IsNullOrWhiteSpace(l.ColorName) ? l.ColorName : (col?.ColorExtName ?? ""),
                    colorNameVN = !string.IsNullOrWhiteSpace(l.ColorNameVN) ? l.ColorNameVN : (col?.ColorExtNameVN ?? ""),
                    l.Quantity,
                    l.LogLUDateTime,
                    l.LogLUBy
                };
            }).ToList();

            return Results.Ok(new
            {
                header = new { h.POCode, h.OrderMonth, h.ProductionMonth, h.ExpectedMonth, h.FlagActive, h.CreatedBy, h.CreatedDate, h.LogLUDateTime, h.LogLUBy },
                count = details.Count,
                totalQty = details.Sum(x => x.Quantity),
                items = details
            });
        }).RequireAuthorization();

        app.MapPost("/api/sales/po-manage/cancel", async (
            SalesPoCancelDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            if (await CheckHTCDirectAsync(user, db, t.OrgId) is { } denied) return denied;
            var codes = (dto.POCodes ?? new()).Select(x => (x ?? "").Trim().ToUpperInvariant()).Where(x => x.Length > 0).Distinct().ToList();
            if (codes.Count == 0)
                return Err("ErrHTC.OrderPOCancel", "Chưa chọn đơn hàng PO cần hủy.");

            var who = CurrentUser(user);
            var now = DateTime.Now;
            var (errorCode, errorMsg, cancelled) = await RunInTxAsync(db, async () =>
            {
                var rows = await db.PurchaseOrders.Where(o => o.OrgId == t.OrgId && codes.Contains(o.POCode)).ToListAsync();
                foreach (var c in codes)
                {
                    var row = rows.FirstOrDefault(r => string.Equals(r.POCode, c, StringComparison.OrdinalIgnoreCase));
                    if (row == null)
                        return ("ErrHTC.CommonAppData_OrdPOCodeNotFound", $"Không tìm thấy đơn hàng PO '{c}'.", new List<string>());
                    if (row.FlagActive != "1")
                        return ("ErrHTC.CommonAppData_OrdPOStatusNotMatched", $"Đơn hàng PO '{c}' đã hủy trước đó.", new List<string>());
                    row.FlagActive = "0";
                    row.LogLUDateTime = now;
                    row.LogLUBy = who;
                }
                await db.SaveChangesAsync();
                return ((string?)null, (string?)null, codes);
            });

            if (errorCode != null) return Err(errorCode, errorMsg!);
            return Results.Ok(new { cancelled, count = cancelled.Count, flagActive = "0", logLUDateTime = now, logLUBy = who });
        }).RequireAuthorization();

        // =========================================================================
        // 2. FrmNewPO — Tạo mới đơn đặt hàng nhà máy HMC (Ord_PurchaseOrder)
        // =========================================================================
        app.MapGet("/api/sales/po-new/gen-code", async (
            AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            if (await CheckHTCDirectAsync(user, db, t.OrgId) is { } denied) return denied;
            var now = DateTime.Now;
            var prefix = "PO" + now.ToString("yyMM");
            var countPrefix = await db.PurchaseOrders.CountAsync(o => o.OrgId == t.OrgId && o.POCode.StartsWith(prefix));
            var candidate = $"{prefix}{(countPrefix + 1):000}";
            while (await db.PurchaseOrders.AnyAsync(o => o.OrgId == t.OrgId && o.POCode == candidate))
            {
                countPrefix++;
                candidate = $"{prefix}{(countPrefix + 1):000}";
            }

            var specs = await db.CarSpecs.Where(s => s.OrgId == t.OrgId && s.FlagActive == "1")
                .OrderBy(s => s.ModelCode).ThenBy(s => s.SpecCode)
                .Select(s => new { s.SpecCode, s.ModelCode, s.OCNCode, s.SpecDesc })
                .ToListAsync();
            var models = await db.CarModelStds.Where(m => m.OrgId == t.OrgId && m.FlagActive == "1")
                .Select(m => new { m.ModelCode, m.ModelName }).ToListAsync();
            var colors = await db.MstCarColors.Where(c => c.OrgId == t.OrgId && c.FlagActive == "1")
                .Select(c => new { c.ModelCode, c.ColorCode, c.ColorExtName, c.ColorExtNameVN })
                .ToListAsync();

            return Results.Ok(new
            {
                poCode = candidate,
                orderMonth = now.ToString("yyyy-MM") + "-01",
                productionMonth = now.AddMonths(1).ToString("yyyy-MM") + "-01",
                expectedMonth = now.AddMonths(2).ToString("yyyy-MM") + "-01",
                models,
                specs,
                colors
            });
        }).RequireAuthorization();

        app.MapPost("/api/sales/po-new/create", async (
            SalesNewPoDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            if (await CheckHTCDirectAsync(user, db, t.OrgId) is { } denied) return denied;
            var code = (dto.POCode ?? "").Trim().ToUpperInvariant();
            if (code.Length < 5)
                return Err("ErrHTC.OrderPOCreate_InvalidPOCode", "Số đơn hàng PO phải có ít nhất 5 ký tự.");
            if (await db.PurchaseOrders.AnyAsync(x => x.OrgId == t.OrgId && x.POCode == code))
                return Err("ErrHTC.CommonAppData_OrdPOCodeFound", $"Số đơn hàng PO '{code}' đã tồn tại.");

            var rawLines = (dto.Lines ?? new()).Where(l => !string.IsNullOrWhiteSpace(l.SpecCode)).ToList();
            if (rawLines.Count == 0)
                return Err("ErrHTC.OrderPOCreate_TableDetailBeBlank", "Chi tiết đơn hàng PO không được để trống.");

            var specs = (await db.CarSpecs.AsNoTracking().Where(s => s.OrgId == t.OrgId && s.FlagActive == "1").ToListAsync())
                .GroupBy(s => s.SpecCode, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
            var colors = (await db.MstCarColors.AsNoTracking().Where(c => c.OrgId == t.OrgId && c.FlagActive == "1").ToListAsync())
                .GroupBy(c => $"{c.ModelCode}|{c.ColorCode}", StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

            var now = DateTime.Now;
            var who = CurrentUser(user);
            // Nguồn luôn ép OrderMonth = StandardizeMonth(dtimeTDateTime) trên server
            var orderMonth = now.ToString("yyyy-MM") + "-01";
            var orderDt = DateTime.ParseExact(orderMonth, "yyyy-MM-dd", CultureInfo.InvariantCulture);
            var prodMonth = orderDt.AddMonths(1).ToString("yyyy-MM") + "-01";
            var expMonth = orderDt.AddMonths(2).ToString("yyyy-MM") + "-01";

            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var built = new List<PurchaseOrderLine>();
            foreach (var l in rawLines)
            {
                var spec = l.SpecCode!.Trim().ToUpperInvariant();
                var model = (l.ModelCode ?? "").Trim().ToUpperInvariant();
                var color = (l.ColorCode ?? "").Trim().ToUpperInvariant();
                if (l.Quantity < 0)
                    return Err("ErrHTC.OrderPOCreate_InvalidDetailQuantity", $"Spec '{spec}': số lượng đặt không được âm.");
                if (!specs.TryGetValue(spec, out var sp))
                    return Err("ErrHTC.CommonAppData_MstSpecCodeNotFound", $"Đặc tả xe '{spec}' không tồn tại hoặc đã ngừng hoạt động.");
                var spModel = (sp.ModelCode ?? "").Trim().ToUpperInvariant();
                if (model.Length > 0 && !string.Equals(spModel, model, StringComparison.OrdinalIgnoreCase))
                    return Err("ErrHTC.CommonAppData_MstModelNotMatchWithSpecCode", $"Spec '{spec}' thuộc model '{spModel}', không khớp '{model}'.");
                if (model.Length == 0) model = spModel;

                if (color.Length == 0 || !colors.TryGetValue($"{model}|{color}", out var col))
                    return Err("ErrHTC.CommonAppData_MstModelNotMatchWithColor", $"Màu '{color}' không tồn tại hoặc không thuộc model '{model}'.");

                var key = $"|{code}||{spec}||{model}||{color}|";
                if (!seen.Add(key))
                    return Err("ErrHTC.OrderPOCreate_DuplicateKeyDetail", $"Trùng dòng chi tiết PO ({spec}/{model}/{color}).");

                built.Add(new PurchaseOrderLine
                {
                    OrgId = t.OrgId,
                    POCode = code,
                    SpecCode = spec,
                    ModelCode = model,
                    ColorCode = color,
                    ColorName = !string.IsNullOrWhiteSpace(l.ColorNameEL) ? l.ColorNameEL.Trim() : col?.ColorExtName,
                    ColorNameVN = !string.IsNullOrWhiteSpace(l.ColorNameVN) ? l.ColorNameVN.Trim() : col?.ColorExtNameVN,
                    Quantity = l.Quantity,
                    LogLUDateTime = now,
                    LogLUBy = who
                });
            }

            var header = await RunInTxAsync(db, async () =>
            {
                var po = new PurchaseOrder
                {
                    OrgId = t.OrgId,
                    POCode = code,
                    OrderMonth = orderMonth,
                    ProductionMonth = prodMonth,
                    ExpectedMonth = expMonth,
                    FlagActive = "1",
                    CreatedBy = who,
                    CreatedAt = now,
                    CreatedDate = now,
                    LogLUDateTime = now,
                    LogLUBy = who
                };
                db.PurchaseOrders.Add(po);
                await db.SaveChangesAsync();
                foreach (var b in built)
                {
                    b.PurchaseOrderId = po.Id;
                    db.PurchaseOrderLines.Add(b);
                }
                await db.SaveChangesAsync();
                return po;
            });

            return Results.Ok(new
            {
                header.POCode,
                header.OrderMonth,
                header.ProductionMonth,
                header.ExpectedMonth,
                header.FlagActive,
                header.CreatedBy,
                header.CreatedDate,
                lines = built.Count,
                totalQty = built.Sum(x => x.Quantity)
            });
        }).RequireAuthorization();

        // =========================================================================
        // 3. FrmMngPIHMC — Quản lý PI HMC (Ord_PerformanceInvoice / Detail)
        // =========================================================================
        app.MapGet("/api/sales/pi-hmc", async (
            AppDbContext db, ITenantContext t, ClaimsPrincipal user,
            string? refNo, string? workOrderNo, string? productionMonth, string? orderMonth,
            DateTime? createdDateFrom, DateTime? createdDateTo, bool? checkWH) =>
        {
            if (await CheckHTCDirectAsync(user, db, t.OrgId) is { } denied) return denied;
            var useWh = checkWH == true;

            var q = db.OrdPerformanceInvoices.Where(p => p.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(refNo))
            {
                var kw = $"%{LikeEsc(refNo.Trim().ToUpperInvariant())}%";
                q = q.Where(p => EF.Functions.Like(p.RefNo.ToUpper(), kw, "\\"));
            }
            if (!string.IsNullOrWhiteSpace(productionMonth))
            {
                var pm = NormalizeMonthFirstDay(productionMonth);
                if (pm != null) q = q.Where(p => p.ProductionMonth == pm);
            }
            if (!string.IsNullOrWhiteSpace(orderMonth))
            {
                var om = NormalizeMonthFirstDay(orderMonth);
                if (om != null) q = q.Where(p => p.OrderMonth == om);
            }
            if (createdDateFrom.HasValue)
                q = q.Where(p => p.CreatedDate >= createdDateFrom.Value.Date);
            if (createdDateTo.HasValue)
                q = q.Where(p => p.CreatedDate <= createdDateTo.Value.Date.AddDays(1).AddTicks(-1));
            if (!string.IsNullOrWhiteSpace(workOrderNo))
            {
                var woKw = $"%{LikeEsc(workOrderNo.Trim().ToUpperInvariant())}%";
                q = q.Where(p => db.OrdPerformanceInvoiceDetails.Any(d =>
                    d.OrgId == t.OrgId && d.RefNo == p.RefNo && d.WorkOrderNo != null && EF.Functions.Like(d.WorkOrderNo.ToUpper(), woKw, "\\")));
            }

            var headers = await q.OrderByDescending(p => p.Id).AsNoTracking().ToListAsync();
            var refList = headers.Select(h => h.RefNo).ToList();
            var dtlRows = refList.Count == 0
                ? new List<OrdPerformanceInvoiceDetail>()
                : await db.OrdPerformanceInvoiceDetails.Where(d => d.OrgId == t.OrgId && refList.Contains(d.RefNo)).AsNoTracking().ToListAsync();
            var aggByRef = dtlRows.GroupBy(d => d.RefNo, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => new
                {
                    lines = g.Count(),
                    totalQty = g.Sum(x => x.Quantity ?? 0m),
                    linkedContracts = g.Where(x => !string.IsNullOrWhiteSpace(x.ContractNo)).Select(x => x.ContractNo!).Distinct().ToList()
                }, StringComparer.OrdinalIgnoreCase);

            var items = headers.Select((h, idx) =>
            {
                aggByRef.TryGetValue(h.RefNo, out var agg);
                return new
                {
                    index = idx + 1,
                    h.RefNo,
                    h.ModelCode,
                    h.OrderMonth,
                    h.ProductionMonth,
                    h.ExpectedMonth,
                    h.FlagAutoPL,
                    h.CreatedDate,
                    h.CreatedBy,
                    h.LogLUDateTime,
                    h.LogLUBy,
                    lines = agg?.lines ?? 0,
                    totalQty = agg?.totalQty ?? 0m,
                    linkedContracts = agg?.linkedContracts ?? new List<string>()
                };
            }).ToList();

            return Results.Ok(new { count = items.Count, checkWH = useWh, items });
        }).RequireAuthorization();

        app.MapGet("/api/sales/pi-hmc/{refNo}/details", async (
            string refNo, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            if (await CheckHTCDirectAsync(user, db, t.OrgId) is { } denied) return denied;
            var key = refNo.Trim().ToUpperInvariant();
            var h = await db.OrdPerformanceInvoices.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.RefNo.ToUpper() == key);
            if (h == null)
                return Err("ErrHTC.CommonAppData_OrdPINotFound", $"Không tìm thấy PI '{key}'.", 404);

            var lines = await db.OrdPerformanceInvoiceDetails
                .Where(d => d.OrgId == t.OrgId && d.RefNo.ToUpper() == key)
                .OrderBy(d => d.Id)
                .Select(d => new
                {
                    d.Id,
                    d.RefNo,
                    d.LCTemp,
                    d.SpecCode,
                    d.ModelCode,
                    d.ColorCode,
                    d.WorkOrderNo,
                    d.PortCode,
                    d.PlantCode,
                    quantity = d.Quantity ?? 0m,
                    d.ContractNo,
                    d.LogLUDateTime,
                    d.LogLUBy
                }).ToListAsync();

            return Results.Ok(new
            {
                header = new { h.RefNo, h.ModelCode, h.OrderMonth, h.ProductionMonth, h.ExpectedMonth, h.FlagAutoPL, h.CreatedDate, h.CreatedBy },
                count = lines.Count,
                totalQty = lines.Sum(x => x.quantity),
                items = lines
            });
        }).RequireAuthorization();

        app.MapPost("/api/sales/pi-hmc/delete", async (
            SalesPiDeleteDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            if (await CheckHTCDirectAsync(user, db, t.OrgId) is { } denied) return denied;
            var refNos = (dto.RefNos ?? new()).Select(x => (x ?? "").Trim().ToUpperInvariant()).Where(x => x.Length > 0).Distinct().ToList();
            if (refNos.Count == 0)
                return Err("ErrHTC.OrderPIDelete", "Chưa chọn PI cần xóa.");

            var (errorCode, errorMsg, deleted) = await RunInTxAsync(db, async () =>
            {
                var headers = await db.OrdPerformanceInvoices.Where(p => p.OrgId == t.OrgId && refNos.Contains(p.RefNo.ToUpper())).ToListAsync();
                var details = await db.OrdPerformanceInvoiceDetails.Where(d => d.OrgId == t.OrgId && refNos.Contains(d.RefNo.ToUpper())).ToListAsync();
                foreach (var r in refNos)
                {
                    var h = headers.FirstOrDefault(x => string.Equals(x.RefNo, r, StringComparison.OrdinalIgnoreCase));
                    if (h == null)
                        return ("ErrHTC.CommonAppData_OrdPINotFound", $"Không tìm thấy PI '{r}'.", new List<string>());
                    var dtlOfRef = details.Where(d => string.Equals(d.RefNo, h.RefNo, StringComparison.OrdinalIgnoreCase)).ToList();
                    if (dtlOfRef.Any(d => !string.IsNullOrWhiteSpace(d.ContractNo)))
                        return ("ErrHTC.OrderPIDelete_ExistRefToContract", $"PI '{h.RefNo}' đã gắn hợp đồng ngoại, không thể xóa.", new List<string>());
                    db.OrdPerformanceInvoiceDetails.RemoveRange(dtlOfRef);
                    db.OrdPerformanceInvoices.Remove(h);
                }
                await db.SaveChangesAsync();
                return ((string?)null, (string?)null, refNos);
            });

            if (errorCode != null) return Err(errorCode, errorMsg!);
            return Results.Ok(new { deleted, count = deleted.Count });
        }).RequireAuthorization();

        // =========================================================================
        // 4. FrmUpdatePIDetail — Sửa chi tiết PI HMC (Ord_PerformanceInvoiceDetail)
        // =========================================================================
        app.MapGet("/api/sales/pi-hmc/{refNo}/edit-init", async (
            string refNo, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            if (await CheckHTCDirectAsync(user, db, t.OrgId) is { } denied) return denied;
            var key = refNo.Trim().ToUpperInvariant();
            var h = await db.OrdPerformanceInvoices.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.RefNo.ToUpper() == key);
            if (h == null)
                return Err("ErrHTC.CommonAppData_OrdPINotFound", $"Không tìm thấy PI '{key}'.", 404);

            var lines = await db.OrdPerformanceInvoiceDetails
                .Where(d => d.OrgId == t.OrgId && d.RefNo.ToUpper() == key)
                .OrderBy(d => d.Id)
                .Select(d => new
                {
                    d.Id,
                    d.RefNo,
                    d.LCTemp,
                    d.SpecCode,
                    d.ModelCode,
                    d.ColorCode,
                    d.WorkOrderNo,
                    d.PortCode,
                    d.PlantCode,
                    quantity = d.Quantity ?? 0m,
                    d.ContractNo
                }).ToListAsync();
            var specs = await db.CarSpecs.Where(s => s.OrgId == t.OrgId && s.FlagActive == "1")
                .Select(s => new { s.SpecCode, s.ModelCode, s.SpecDesc }).ToListAsync();
            var colors = await db.MstCarColors.Where(c => c.OrgId == t.OrgId && c.FlagActive == "1")
                .OrderBy(c => c.ModelCode).ThenBy(c => c.ColorCode)
                .Select(c => new { c.ModelCode, c.ColorCode, c.ColorExtName, c.ColorExtNameVN }).ToListAsync();
            var ports = await db.MstPorts.Where(p => p.OrgId == t.OrgId && p.FlagActive == "1")
                .Select(p => new { p.PortCode, p.PortName }).ToListAsync();

            return Results.Ok(new
            {
                header = new { h.RefNo, h.ModelCode, h.OrderMonth, h.ProductionMonth, h.ExpectedMonth, h.FlagAutoPL, h.CreatedDate, h.CreatedBy },
                lines,
                specs,
                colors,
                ports
            });
        }).RequireAuthorization();

        app.MapPost("/api/sales/pi-hmc/{refNo}/save-detail", async (
            string refNo, SalesPiDetailSaveDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            if (await CheckHTCDirectAsync(user, db, t.OrgId) is { } denied) return denied;
            var key = refNo.Trim().ToUpperInvariant();
            var h = await db.OrdPerformanceInvoices.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.RefNo.ToUpper() == key);
            if (h == null)
                return Err("ErrHTC.CommonAppData_OrdPINotFound", $"Không tìm thấy PI '{key}'.", 404);

            var flagAutoPL = (dto.FlagAutoPL ?? "").Trim();
            if (flagAutoPL is not ("0" or "1"))
                return Err("ErrHTC.OrderPIDetailSaveMulti", "FlagAutoPL phải là '0' hoặc '1'.");

            var inputLines = dto.Lines ?? new();
            if (inputLines.Count == 0 && string.Equals(h.FlagAutoPL, flagAutoPL, StringComparison.Ordinal))
                return Err("ErrHTC.OrderPIDetailSaveMulti_TableDetailBeBlank", "Không có dòng chi tiết PI thay đổi.");

            var specs = (await db.CarSpecs.AsNoTracking().Where(s => s.OrgId == t.OrgId && s.FlagActive == "1").ToListAsync())
                .GroupBy(s => s.SpecCode, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
            var colorKeys = (await db.MstCarColors.AsNoTracking().Where(c => c.OrgId == t.OrgId && c.FlagActive == "1")
                .Select(c => new { c.ModelCode, c.ColorCode }).ToListAsync())
                .Select(c => $"{c.ModelCode}|{c.ColorCode}")
                .ToHashSet(StringComparer.OrdinalIgnoreCase);

            await EnsureWoWorkOrderTableAsync(db);
            var now = DateTime.Now;
            var who = CurrentUser(user);

            var (errCode, errMsg, savedCount, deletedCount) = await RunInTxAsync(db, async () =>
            {
                var existing = await db.OrdPerformanceInvoiceDetails
                    .Where(d => d.OrgId == t.OrgId && d.RefNo == h.RefNo)
                    .ToListAsync();

                h.FlagAutoPL = flagAutoPL;
                h.LogLUDateTime = now;
                h.LogLUBy = who;

                var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var ex in existing)
                {
                    var exKey = $"|{h.RefNo}||{ex.LCTemp}||{ex.SpecCode}||{ex.ModelCode}||{ex.ColorCode}|";
                    seen.Add(exKey);
                }

                int upserted = 0, removed = 0;
                var addedWorkOrders = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var item in inputLines)
                {
                    var lcTemp = (item.LCTemp ?? "").Trim();
                    var spec = (item.SpecCode ?? "").Trim().ToUpperInvariant();
                    var color = (item.ColorCode ?? "").Trim().ToUpperInvariant();
                    var wo = (item.WorkOrderNo ?? "").Trim().ToUpperInvariant();
                    var delFlag = string.Equals(item.FlagDelete, "1", StringComparison.Ordinal);

                    if (lcTemp.Length == 0)
                        return ("ErrHTC.OrderPIDetailSave_InvalidLCTemp", "LCTemp không được trống.", 0, 0);
                    if (!specs.TryGetValue(spec, out var sp))
                        return ("ErrHTC.CommonAppData_MstSpecCodeNotFound", $"Spec '{spec}' không tồn tại.", 0, 0);
                    var model = string.IsNullOrWhiteSpace(item.ModelCode) ? (sp.ModelCode ?? "") : item.ModelCode.Trim().ToUpperInvariant();
                    if (!string.IsNullOrWhiteSpace(sp.ModelCode) && !string.Equals(sp.ModelCode, model, StringComparison.OrdinalIgnoreCase))
                        return ("ErrHTC.OrderPIDetailSave_InvalidModelCode", $"Model '{model}' không khớp spec '{spec}'.", 0, 0);

                    var match = existing.FirstOrDefault(x =>
                        string.Equals(x.LCTemp ?? "", lcTemp, StringComparison.OrdinalIgnoreCase)
                        && string.Equals(x.SpecCode ?? "", spec, StringComparison.OrdinalIgnoreCase)
                        && string.Equals(x.ModelCode ?? "", model, StringComparison.OrdinalIgnoreCase)
                        && string.Equals(x.ColorCode ?? "", color, StringComparison.OrdinalIgnoreCase));

                    if (delFlag)
                    {
                        if (match == null)
                            return ("ErrHTC.CommonAppData_OrdPIDetailNotFound", $"Không tìm thấy dòng {lcTemp}/{spec}/{color} để xóa.", 0, 0);
                        if (!string.IsNullOrWhiteSpace(match.ContractNo))
                            return ("ErrHTC.OrderPIDetailSave_CannotDelRefToContract", $"Dòng {lcTemp}/{spec}/{color} đã gắn hợp đồng '{match.ContractNo}', không thể xóa.", 0, 0);
                        db.OrdPerformanceInvoiceDetails.Remove(match);
                        existing.Remove(match);
                        removed++;
                        continue;
                    }

                    if (item.Quantity < 0)
                        return ("ErrHTC.OrderPIDetailSave_InvalidQuantity", $"Số lượng của {spec} không được âm.", 0, 0);

                    if (match != null)
                    {
                        // Canonical OrderPIDetailSaveMulti_New20181119: dòng cũ chỉ sửa Quantity
                        match.Quantity = item.Quantity;
                        match.LogLUDateTime = now;
                        match.LogLUBy = who;
                        upserted++;
                    }
                    else
                    {
                        if (wo.Length < 5)
                            return ("ErrHTC.OrderPIDetailSave_InvalidWorkOrderNo", $"WorkOrderNo của {spec} phải >= 5 ký tự.", 0, 0);
                        if (color.Length == 0 || !colorKeys.Contains($"{model}|{color}"))
                            return ("ErrHTC.CommonAppData_MstModelNotMatchWithColor", $"Màu '{color}' không thuộc model '{model}'.", 0, 0);

                        var k5 = $"|{h.RefNo}||{lcTemp}||{spec}||{model}||{color}|";
                        if (!seen.Add(k5))
                            return ("ErrHTC.OrderPICreate_DuplicateKeyDetail", $"Trùng khóa chi tiết PI {lcTemp}/{spec}/{model}/{color}.", 0, 0);

                        var inheritedContract = existing
                            .Where(x => string.Equals(x.LCTemp ?? "", lcTemp, StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(x.ContractNo))
                            .Select(x => x.ContractNo)
                            .FirstOrDefault();

                        var row = new OrdPerformanceInvoiceDetail
                        {
                            OrgId = t.OrgId,
                            RefNo = h.RefNo,
                            LCTemp = lcTemp,
                            SpecCode = spec,
                            ModelCode = model,
                            ColorCode = color,
                            WorkOrderNo = wo,
                            PortCode = item.PortCode?.Trim(),
                            PlantCode = item.PlantCode?.Trim(),
                            Quantity = item.Quantity,
                            ContractNo = inheritedContract,
                            LogLUDateTime = now,
                            LogLUBy = who
                        };
                        db.OrdPerformanceInvoiceDetails.Add(row);
                        existing.Add(row);
                        addedWorkOrders.Add(wo);
                        upserted++;
                    }
                }

                // Chặn xóa dòng chi tiết cuối cùng của PI
                if (existing.Count == 0)
                    return ("ErrHTC.OrderPICheck_PIDetailBlank", $"Không thể xóa dòng cuối cùng của PI '{h.RefNo}'.", 0, 0);

                await db.SaveChangesAsync();

                // WO_WorkOrder_AddSmart cho tất cả WorkOrder của PI (mới thêm hoặc chưa có trong WO_WorkOrders)
                foreach (var wo in existing.Where(x => !string.IsNullOrWhiteSpace(x.WorkOrderNo)).Select(x => x.WorkOrderNo!.ToUpperInvariant()).Distinct())
                {
                    var insertWoSql = db.Database.IsNpgsql()
                        ? """
                          INSERT INTO public."WO_WorkOrders" ("WorkOrderNo","CreatedDate","CreatedBy","LogLUDateTime","LogLUBy")
                          VALUES (@p0,@p1,@p2,@p3,@p4)
                          ON CONFLICT ("WorkOrderNo") DO NOTHING
                          """
                        : """
                          INSERT OR IGNORE INTO "WO_WorkOrders" ("WorkOrderNo","CreatedDate","CreatedBy","LogLUDateTime","LogLUBy")
                          VALUES (@p0,@p1,@p2,@p3,@p4)
                          """;
                    await db.Database.ExecuteSqlRawAsync(insertWoSql, wo, now.Date, who, now, who);
                }

                // OrderPICheck_01:
                // 1) Không có 2 PI khác RefNo cùng WorkOrderNo
                var myWos = existing.Where(x => !string.IsNullOrWhiteSpace(x.WorkOrderNo))
                    .Select(x => x.WorkOrderNo!.ToUpperInvariant()).Distinct().ToList();
                if (myWos.Count > 0)
                {
                    var conflictWo = await db.OrdPerformanceInvoiceDetails
                        .Where(d => d.OrgId == t.OrgId && d.RefNo != h.RefNo && d.WorkOrderNo != null && myWos.Contains(d.WorkOrderNo.ToUpper()))
                        .Select(d => new { d.RefNo, d.WorkOrderNo })
                        .FirstOrDefaultAsync();
                    if (conflictWo != null)
                        return ("ErrHTC.OrderPICheck_OtherPIButSameWorkOrderNo", $"WorkOrderNo '{conflictWo.WorkOrderNo}' đã thuộc PI '{conflictWo.RefNo}'.", 0, 0);
                }

                // 2) Không có 2 PI khác RefNo cùng (ProductionMonth, LCTemp)
                var myLcs = existing.Where(x => !string.IsNullOrWhiteSpace(x.LCTemp))
                    .Select(x => x.LCTemp!.ToUpperInvariant()).Distinct().ToList();
                if (myLcs.Count > 0 && !string.IsNullOrWhiteSpace(h.ProductionMonth))
                {
                    var conflictLc = await (from d in db.OrdPerformanceInvoiceDetails.Where(x => x.OrgId == t.OrgId && x.RefNo != h.RefNo && x.LCTemp != null)
                                            join pi in db.OrdPerformanceInvoices.Where(x => x.OrgId == t.OrgId && x.ProductionMonth == h.ProductionMonth)
                                                on d.RefNo equals pi.RefNo
                                            where myLcs.Contains(d.LCTemp!.ToUpper())
                                            select new { d.RefNo, d.LCTemp }).FirstOrDefaultAsync();
                    if (conflictLc != null)
                        return ("ErrHTC.OrderPICheck_OtherPIButSameSetPMAndLC", $"LCTemp '{conflictLc.LCTemp}' cùng tháng SX đã thuộc PI '{conflictLc.RefNo}'.", 0, 0);
                }

                // OrderPICheck_QtyPLOverPIByWorkOrder
                if (myWos.Count > 0)
                {
                    var vinByWo = (await db.CarVinMasters
                        .Where(v => v.OrgId == t.OrgId && v.WorkOrderNo != null && myWos.Contains(v.WorkOrderNo.ToUpper()))
                        .Select(v => new { v.WorkOrderNo, v.SpecCode, v.ModelCode, v.ColorCode }).ToListAsync())
                        .GroupBy(v => $"{v.WorkOrderNo}|{v.SpecCode}|{v.ModelCode}|{v.ColorCode}", StringComparer.OrdinalIgnoreCase)
                        .ToDictionary(g => g.Key, g => g.Count(), StringComparer.OrdinalIgnoreCase);

                    var piByWo = (await db.OrdPerformanceInvoiceDetails
                        .Where(d => d.OrgId == t.OrgId && d.WorkOrderNo != null && myWos.Contains(d.WorkOrderNo.ToUpper()))
                        .Select(d => new { d.WorkOrderNo, d.SpecCode, d.ModelCode, d.ColorCode, Qty = d.Quantity ?? 0m }).ToListAsync())
                        .GroupBy(d => $"{d.WorkOrderNo}|{d.SpecCode}|{d.ModelCode}|{d.ColorCode}", StringComparer.OrdinalIgnoreCase)
                        .ToDictionary(g => g.Key, g => g.Sum(z => z.Qty), StringComparer.OrdinalIgnoreCase);

                    foreach (var kv in vinByWo)
                    {
                        var piQty = piByWo.GetValueOrDefault(kv.Key, 0m);
                        if (kv.Value > piQty)
                            return ("ErrHTC.OrderPICheck_QtyPLOverPIByWorkOrder", $"SL VIN ({kv.Value}) theo WO vượt quá SL trên PI ({piQty}) tại '{kv.Key}'.", 0, 0);
                    }
                }

                // OrderPICheck_QtyPLOverPIByContractOversea
                var myContracts = existing.Where(x => !string.IsNullOrWhiteSpace(x.ContractNo))
                    .Select(x => x.ContractNo!.ToUpperInvariant()).Distinct().ToList();
                if (myContracts.Count > 0)
                {
                    var vinByContract = (await (from lc in db.CtLcs.Where(x => x.OrgId == t.OrgId && myContracts.Contains(x.ContractNo.ToUpper()))
                                                join pl in db.PackingLists.Where(x => x.OrgId == t.OrgId) on lc.LCNo equals pl.LcNo
                                                join v in db.CarVinMasters.Where(x => x.OrgId == t.OrgId) on pl.PLNo equals v.PackingListNo
                                                select new { lc.ContractNo, v.SpecCode, v.ModelCode, v.ColorCode }).ToListAsync())
                        .GroupBy(x => $"{x.ContractNo}|{x.SpecCode}|{x.ModelCode}|{x.ColorCode}", StringComparer.OrdinalIgnoreCase)
                        .ToDictionary(g => g.Key, g => g.Count(), StringComparer.OrdinalIgnoreCase);

                    var piByContract = (await db.OrdPerformanceInvoiceDetails
                        .Where(d => d.OrgId == t.OrgId && d.ContractNo != null && myContracts.Contains(d.ContractNo.ToUpper()))
                        .Select(d => new { d.ContractNo, d.SpecCode, d.ModelCode, d.ColorCode, Qty = d.Quantity ?? 0m }).ToListAsync())
                        .GroupBy(d => $"{d.ContractNo}|{d.SpecCode}|{d.ModelCode}|{d.ColorCode}", StringComparer.OrdinalIgnoreCase)
                        .ToDictionary(g => g.Key, g => g.Sum(z => z.Qty), StringComparer.OrdinalIgnoreCase);

                    foreach (var kv in vinByContract)
                    {
                        var piQty = piByContract.GetValueOrDefault(kv.Key, 0m);
                        if (kv.Value > piQty)
                            return ("ErrHTC.OrderPICheck_QtyPLOverPIByContractOversea", $"SL VIN ({kv.Value}) theo HĐ ngoại vượt quá SL trên PI ({piQty}) tại '{kv.Key}'.", 0, 0);
                    }
                }

                // WO_WorkOrder_DelSmart: xóa các WO không còn xuất hiện trong Ord_PerformanceInvoiceDetail
                var delWoSql = db.Database.IsNpgsql()
                    ? """
                      DELETE FROM public."WO_WorkOrders" w
                      WHERE NOT EXISTS (SELECT 1 FROM "OrdPerformanceInvoiceDetails" d WHERE upper(d."WorkOrderNo") = upper(w."WorkOrderNo"))
                      """
                    : """
                      DELETE FROM "WO_WorkOrders"
                      WHERE NOT EXISTS (SELECT 1 FROM "OrdPerformanceInvoiceDetails" d WHERE upper(d."WorkOrderNo") = upper("WO_WorkOrders"."WorkOrderNo"))
                      """;
                await db.Database.ExecuteSqlRawAsync(delWoSql);

                return ((string?)null, (string?)null, upserted, removed);
            });

            if (errCode != null) return Err(errCode, errMsg!);
            return Results.Ok(new { refNo = h.RefNo, flagAutoPL = h.FlagAutoPL, savedCount, deletedCount });
        }).RequireAuthorization();

        // =========================================================================
        // 5. FrmNewCO — Tạo mới hợp đồng ngoại từ LC_Temp của PI (CT_ContractOversea)
        // =========================================================================
        app.MapGet("/api/sales/co-new/pi-lc-temps", async (
            AppDbContext db, ITenantContext t, ClaimsPrincipal user,
            string? refNo, string? orderMonthFrom, string? orderMonthTo) =>
        {
            if (await CheckHTCDirectAsync(user, db, t.OrgId) is { } denied) return denied;

            var q = from d in db.OrdPerformanceInvoiceDetails.Where(x => x.OrgId == t.OrgId && (x.ContractNo == null || x.ContractNo == ""))
                    join h in db.OrdPerformanceInvoices.Where(x => x.OrgId == t.OrgId) on d.RefNo equals h.RefNo into hj
                    from h in hj.DefaultIfEmpty()
                    select new { d, OrderMonth = h != null ? h.OrderMonth : null };

            if (!string.IsNullOrWhiteSpace(refNo))
            {
                var kw = $"%{LikeEsc(refNo.Trim().ToUpperInvariant())}%";
                q = q.Where(x => EF.Functions.Like(x.d.RefNo.ToUpper(), kw, "\\"));
            }
            if (!string.IsNullOrWhiteSpace(orderMonthFrom))
            {
                var mf = NormalizeMonthFirstDay(orderMonthFrom);
                if (mf != null) q = q.Where(x => x.OrderMonth != null && string.Compare(x.OrderMonth, mf) >= 0);
            }
            if (!string.IsNullOrWhiteSpace(orderMonthTo))
            {
                var mt = NormalizeMonthFirstDay(orderMonthTo);
                if (mt != null) q = q.Where(x => x.OrderMonth != null && string.Compare(x.OrderMonth, mt) <= 0);
            }

            var grouped = await q
                .GroupBy(x => new { x.d.RefNo, LCTemp = x.d.LCTemp ?? "", x.OrderMonth })
                .Select(g => new
                {
                    g.Key.RefNo,
                    g.Key.LCTemp,
                    g.Key.OrderMonth,
                    lineCount = g.Count(),
                    totalQty = g.Sum(z => z.d.Quantity ?? 0m)
                })
                .OrderBy(x => x.RefNo).ThenBy(x => x.LCTemp)
                .ToListAsync();

            var items = grouped.Select((x, idx) => new
            {
                index = idx + 1,
                x.RefNo,
                x.LCTemp,
                x.OrderMonth,
                x.lineCount,
                x.totalQty
            }).ToList();

            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();

        app.MapPost("/api/sales/co-new/create", async (
            SalesNewCoDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            if (await CheckHTCDirectAsync(user, db, t.OrgId) is { } denied) return denied;

            var contractNo = (dto.ContractNo ?? "").Trim().ToUpperInvariant();
            if (contractNo.Length < 5)
                return Err("ErrHTC.ContractContractOverseaCreate_InvalidContractNo", "Số hợp đồng ngoại phải có ít nhất 5 ký tự.");
            if (await db.CtContractOverseas.AnyAsync(x => x.OrgId == t.OrgId && x.ContractNo.ToUpper() == contractNo))
                return Err("ErrHTC.CommonAppData_ContractCTOverseaFound", $"Hợp đồng ngoại '{contractNo}' đã tồn tại.");

            var rawItems = (dto.Items ?? new())
                .Where(x => !string.IsNullOrWhiteSpace(x.RefNo) && !string.IsNullOrWhiteSpace(x.LCTemp))
                .ToList();
            if (rawItems.Count == 0)
                return Err("ErrHTC.ContractContractOverseaCreate_TableDetailBeBlank", "Chưa chọn cặp (RefNo, LCTemp) nào.");

            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var pairs = new List<(string RefNo, string LCTemp)>();
            foreach (var it in rawItems)
            {
                var r = it.RefNo!.Trim().ToUpperInvariant();
                var lc = it.LCTemp!.Trim().ToUpperInvariant();
                if (!seen.Add($"{r}|{lc}"))
                    return Err("ErrHTC.ContractContractOverseaCreate_DuplicateKeyDetail", $"Trùng cặp ({r}, {lc}).");
                pairs.Add((r, lc));
            }

            var now = DateTime.Now;
            var who = CurrentUser(user);

            var (errCode, errMsg, linkedCount) = await RunInTxAsync(db, async () =>
            {
                var refSet = pairs.Select(p => p.RefNo).Distinct().ToList();
                var allCandidateLines = await db.OrdPerformanceInvoiceDetails
                    .Where(d => d.OrgId == t.OrgId && refSet.Contains(d.RefNo.ToUpper()))
                    .ToListAsync();

                var matched = new List<OrdPerformanceInvoiceDetail>();
                foreach (var p in pairs)
                {
                    var lines = allCandidateLines.Where(d =>
                        string.Equals(d.RefNo, p.RefNo, StringComparison.OrdinalIgnoreCase)
                        && string.Equals(d.LCTemp ?? "", p.LCTemp, StringComparison.OrdinalIgnoreCase)).ToList();
                    if (lines.Count == 0)
                        return ("ErrHTC.ContractContractOverseaCreate_PILCTempNotFound", $"Không tìm thấy dòng PI ({p.RefNo}, {p.LCTemp}).", 0);
                    var taken = lines.FirstOrDefault(l => !string.IsNullOrWhiteSpace(l.ContractNo));
                    if (taken != null)
                        return ("ErrHTC.ContractContractOverseaCreate_PILCTempBelongToAnotherContract", $"Cặp ({p.RefNo}, {p.LCTemp}) đã thuộc hợp đồng '{taken.ContractNo}'.", 0);
                    matched.AddRange(lines);
                }

                db.CtContractOverseas.Add(new CtContractOversea
                {
                    OrgId = t.OrgId,
                    ContractNo = contractNo,
                    CreatedDate = now,
                    CreatedBy = who,
                    LogLUDateTime = now,
                    LogLUBy = who
                });
                foreach (var l in matched)
                {
                    l.ContractNo = contractNo;
                    l.LogLUDateTime = now;
                    l.LogLUBy = who;
                }
                await db.SaveChangesAsync();
                return ((string?)null, (string?)null, matched.Count);
            });

            if (errCode != null) return Err(errCode, errMsg!);
            return Results.Ok(new { contractNo, pairs = pairs.Count, piLinesLinked = linkedCount, createdDate = now, createdBy = who });
        }).RequireAuthorization();

        // =========================================================================
        // 6. FrmNewDOAuto — Tạo lệnh giao xe tự động DMS40 (Rule1 / Rule2 engine)
        // =========================================================================
        app.MapGet("/api/sales/do-auto/next-no", async (
            AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            if (await CheckHTCDirectAsync(user, db, t.OrgId) is { } denied) return denied;
            var now = DateTime.Now;
            var nextNo = "D4CDO" + now.ToString("yyMMddHHmmss");

            var batches = await db.AutoDoDealers.Where(x => x.OrgId == t.OrgId)
                .GroupBy(x => x.D4CDONo)
                .Select(g => new { d4cdoNo = g.Key, dealers = g.Count() })
                .OrderByDescending(x => x.d4cdoNo)
                .Take(50).ToListAsync();

            var recentOrders = await db.DeliveryOrders
                .Where(o => o.OrgId == t.OrgId && o.D4CDONo != null && o.D4CDONo != "")
                .OrderByDescending(o => o.Id)
                .Take(100)
                .Select(o => new
                {
                    o.DoNo,
                    o.DealerCode,
                    o.D4CDONo,
                    o.D4CDOType,
                    o.Status,
                    o.DeliveryAddress,
                    o.CreatedAt,
                    o.Approved2At,
                    cars = db.DeliveryOrderCars.Count(c => c.OrgId == t.OrgId && c.DoId == o.Id)
                }).ToListAsync();

            return Results.Ok(new { d4cdoNo = nextNo, ruleTypes = new[] { "RULE1", "RULE2" }, stagedBatches = batches, recentOrders });
        }).RequireAuthorization();

        app.MapGet("/api/sales/do-auto/preview", async (
            AppDbContext db, ITenantContext t, ClaimsPrincipal user, string? d4cdoType) =>
        {
            if (await CheckHTCDirectAsync(user, db, t.OrgId) is { } denied) return denied;
            var ruleType = string.IsNullOrWhiteSpace(d4cdoType) ? "RULE1" : d4cdoType.Trim().ToUpperInvariant();
            if (ruleType is not ("RULE1" or "RULE2"))
                return Err("ErrHTC.DMS40_Car_DeliveryOrder_CreateAuto_InvalidD4CDOType", "D4CDOType phải là RULE1 hoặc RULE2.");

            var eval = await EvaluateAutoDoEligibleCarsAsync(db, t.OrgId, ruleType, DateTime.Now);
            var items = eval.Cars.Select((x, idx) => new
            {
                index = idx + 1,
                carId = x.CarId,
                vin = x.Car.VIN,
                dealerCode = x.Dealer.DealerCode,
                dealerName = x.Dealer.DealerName,
                modelCode = x.Car.ModelCode ?? "",
                specCode = x.Car.SpecCode ?? "",
                colorCode = x.Car.ColorCode ?? "",
                storageCode = x.Car.StorageCodeCurrent ?? "",
                unitPriceActual = x.UnitPriceActual,
                depositPercent = x.DepositPercent,
                dutyCompletePercent = x.DutyCompletePercent,
                storeDate = x.Car.StoreDate,
                cqStartDate = x.Car.CQStartDate,
                taxPaymentDate = x.Car.TaxPaymentDate,
                customsClearanceDate = x.Car.CustomsClearanceDate
            }).ToList();

            return Results.Ok(new
            {
                d4cdoType = ruleType,
                activeCondition = eval.ActiveCondition == null ? null : new
                {
                    eval.ActiveCondition.DOATConditionCode,
                    eval.ActiveCondition.EffDateStart,
                    eval.ActiveCondition.EffDateEnd,
                    eval.ActiveCondition.FlagCQEndDate,
                    eval.ActiveCondition.FlagTaxPaymentDate,
                    eval.ActiveCondition.FlagPtmCoc,
                    eval.ActiveCondition.PtmCocFrom,
                    eval.ActiveCondition.PtmCocTo,
                    eval.ActiveCondition.FlagDutyComplete,
                    eval.ActiveCondition.DutyCompleteFrom,
                    eval.ActiveCondition.DutyCompleteTo,
                    eval.ActiveCondition.FlagModel
                },
                count = items.Count,
                dealersCount = eval.Cars.Select(c => c.Dealer.DealerCode).Distinct(StringComparer.OrdinalIgnoreCase).Count(),
                items
            });
        }).RequireAuthorization();

        app.MapPost("/api/sales/do-auto/create", async (
            SalesDoAutoCreateDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            if (await CheckHTCDirectAsync(user, db, t.OrgId) is { } denied) return denied;

            var ruleType = (dto.D4CDOType ?? "").Trim().ToUpperInvariant();
            if (ruleType is not ("RULE1" or "RULE2"))
                return Err("ErrHTC.DMS40_Car_DeliveryOrder_CreateAuto_InvalidD4CDOType", "D4CDOType phải là RULE1 hoặc RULE2.");

            var now = DateTime.Now;
            var who = CurrentUser(user);
            var batchNo = string.IsNullOrWhiteSpace(dto.D4CDONo)
                ? "D4CDO" + now.ToString("yyMMddHHmmss")
                : dto.D4CDONo.Trim().ToUpperInvariant();

            var eval = await EvaluateAutoDoEligibleCarsAsync(db, t.OrgId, ruleType, now);
            if (eval.Cars.Count == 0)
                return Err("ErrHTC.Auto_Car_DeliveryOrder_SaveX_Input_CarDeliveryOrderCarTblNotFound",
                    $"Không có xe nào thỏa điều kiện sinh LXX tự động theo luật '{ruleType}'.");

            var (errCode, errMsg, createdOrders) = await RunInTxAsync(db, async () =>
            {
                // Ghi lại staging Auto_Car_DeliveryOrder_Dealer / Car cho đợt batchNo (idempotent)
                var oldDealers = await db.AutoDoDealers.Where(x => x.OrgId == t.OrgId && x.D4CDONo == batchNo).ToListAsync();
                if (oldDealers.Count > 0) db.AutoDoDealers.RemoveRange(oldDealers);
                var oldCars = await db.AutoDoCars.Where(x => x.OrgId == t.OrgId && x.D4CDONo == batchNo).ToListAsync();
                if (oldCars.Count > 0) db.AutoDoCars.RemoveRange(oldCars);

                var created = new List<object>();
                foreach (var g in eval.Cars.GroupBy(c => c.Dealer.DealerCode, StringComparer.OrdinalIgnoreCase))
                {
                    var dlr = g.First().Dealer;
                    db.AutoDoDealers.Add(new AutoDoDealer
                    {
                        OrgId = t.OrgId,
                        D4CDONo = batchNo,
                        DealerCode = dlr.DealerCode
                    });

                    var doNo = $"DO{now:yyMMddHHmmss}{created.Count:00}";
                    var order = new DeliveryOrder
                    {
                        OrgId = t.OrgId,
                        DoNo = doNo,
                        DealerCode = dlr.DealerCode,
                        DealerName = dlr.DealerName,
                        DeliveryAddress = dlr.DealerAddress01 ?? dlr.Address,
                        Status = "A2",
                        CreatedAt = now,
                        CreatedBy = who,
                        Approved1At = now,
                        ApprovedBy1 = who,
                        Approved2At = now.AddSeconds(2),
                        ApprovedBy2 = who,
                        D4CDONo = batchNo,
                        D4CDOType = ruleType,
                        LogLUDateTime = now,
                        LogLUBy = who
                    };
                    db.DeliveryOrders.Add(order);
                    await db.SaveChangesAsync();

                    foreach (var item in g)
                    {
                        db.AutoDoCars.Add(new AutoDoCar
                        {
                            OrgId = t.OrgId,
                            D4CDONo = batchNo,
                            DealerCode = dlr.DealerCode,
                            CarId = item.CarId,
                            VIN = item.Car.VIN,
                            StorageCode = item.Car.StorageCodeCurrent
                        });

                        db.DeliveryOrderCars.Add(new DeliveryOrderCar
                        {
                            OrgId = t.OrgId,
                            DoId = order.Id,
                            Vin = item.Car.VIN,
                            CarId = item.CarId,
                            ModelCode = item.Car.ModelCode,
                            ColorCode = item.Car.ColorCode,
                            StorageCode = item.Car.StorageCodeCurrent,
                            DealerCode = dlr.DealerCode,
                            DealerName = dlr.DealerName,
                            ConfirmStatus = "P",
                            LogLUDateTime = now,
                            LogLUBy = who
                        });

                        // Side-effect canonical zTemp.0.31.Car.cs:3825-3832
                        item.Car.DeliveryStatus = "A";
                        item.Car.FlagAllowChangeVIN = "0";
                        item.Car.LogLUDateTime = now;
                        item.Car.LogLUBy = who;
                    }
                    await db.SaveChangesAsync();
                    created.Add(new { doNo, dealerCode = dlr.DealerCode, dealerName = dlr.DealerName, cars = g.Count() });
                }

                return ((string?)null, (string?)null, created);
            });

            if (errCode != null) return Err(errCode, errMsg!);
            return Results.Ok(new { d4cdoNo = batchNo, d4cdoType = ruleType, ordersCreated = createdOrders.Count, orders = createdOrders });
        }).RequireAuthorization();

        // =========================================================================
        // 7. FrmMngInsuranceReq — Quản lý yêu cầu bảo hiểm (Ins_InsuranceReq / Dtl)
        // =========================================================================
        app.MapGet("/api/sales/insurance-reqs", async (
            AppDbContext db, ITenantContext t, ClaimsPrincipal user,
            string? insReqNo, string? insCompanyCode, string? insTypeCode, string? status,
            DateTime? createdDateFrom, DateTime? createdDateTo, string? vin, string? refOrdNo, bool? checkWH) =>
        {
            if (await CheckHTCDirectAsync(user, db, t.OrgId) is { } denied) return denied;
            var useWh = checkWH == true;

            var q = db.InsuranceReqs.Where(r => r.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(insReqNo))
            {
                var kw = $"%{LikeEsc(insReqNo.Trim().ToUpperInvariant())}%";
                q = q.Where(r => EF.Functions.Like(r.InsReqNo.ToUpper(), kw, "\\"));
            }
            if (!string.IsNullOrWhiteSpace(insCompanyCode))
            {
                var co = insCompanyCode.Trim().ToUpperInvariant();
                q = q.Where(r => r.InsCompanyCode.ToUpper() == co);
            }
            if (!string.IsNullOrWhiteSpace(insTypeCode))
            {
                var tp = insTypeCode.Trim().ToUpperInvariant();
                q = q.Where(r => r.InsTypeCode.ToUpper() == tp);
            }
            if (!string.IsNullOrWhiteSpace(status))
            {
                var st = status.Trim().ToUpperInvariant();
                q = q.Where(r => r.Status.ToUpper() == st);
            }
            if (createdDateFrom.HasValue)
                q = q.Where(r => (r.CreatedDate ?? r.CreatedAt) >= createdDateFrom.Value.Date);
            if (createdDateTo.HasValue)
                q = q.Where(r => (r.CreatedDate ?? r.CreatedAt) <= createdDateTo.Value.Date.AddDays(1).AddTicks(-1));
            if (!string.IsNullOrWhiteSpace(vin))
            {
                var vkw = $"%{LikeEsc(vin.Trim().ToUpperInvariant())}%";
                q = q.Where(r => db.InsuranceReqDtls.Any(d => d.OrgId == t.OrgId && d.InsuranceReqId == r.Id && EF.Functions.Like(d.VIN.ToUpper(), vkw, "\\")));
            }
            if (!string.IsNullOrWhiteSpace(refOrdNo))
            {
                var rkw = $"%{LikeEsc(refOrdNo.Trim().ToUpperInvariant())}%";
                q = q.Where(r => db.InsuranceReqDtls.Any(d => d.OrgId == t.OrgId && d.InsuranceReqId == r.Id && d.RefOrdNo != null && EF.Functions.Like(d.RefOrdNo.ToUpper(), rkw, "\\")));
            }

            var headers = await q.OrderByDescending(r => r.Id).AsNoTracking().ToListAsync();
            var ids = headers.Select(h => h.Id).ToList();
            var dtlList = ids.Count == 0
                ? new List<InsuranceReqDtl>()
                : await db.InsuranceReqDtls.Where(d => d.OrgId == t.OrgId && ids.Contains(d.InsuranceReqId)).AsNoTracking().ToListAsync();
            var aggMap = dtlList.GroupBy(d => d.InsuranceReqId)
                .ToDictionary(g => g.Key, g => new { cars = g.Count(), totalAmount = g.Sum(x => x.InsAmount) });

            var companies = (await db.MstInsuranceCompanies.Where(c => c.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(c => c.InsCompanyCode, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First().InsCompanyName ?? "", StringComparer.OrdinalIgnoreCase);
            var types = (await db.MstInsuranceTypes.Where(tp => tp.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(tp => $"{tp.InsCompanyCode}|{tp.InsTypeCode}", StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.OrderByDescending(z => z.EffectiveDate).First(), StringComparer.OrdinalIgnoreCase);

            var items = headers.Select((r, idx) =>
            {
                aggMap.TryGetValue(r.Id, out var agg);
                types.TryGetValue($"{r.InsCompanyCode}|{r.InsTypeCode}", out var tp);
                return new
                {
                    index = idx + 1,
                    r.InsReqNo,
                    r.InsCompanyCode,
                    insCompanyName = companies.GetValueOrDefault(r.InsCompanyCode, ""),
                    r.InsTypeCode,
                    insTypeName = tp?.InsTypeName ?? "",
                    r.EffectiveDate,
                    insReqStatus = r.Status,
                    createdDate = r.CreatedDate ?? r.CreatedAt,
                    r.CreatedBy,
                    r.ApprovedDate,
                    r.ApprovedBy,
                    r.Remark,
                    cars = agg?.cars ?? 0,
                    totalInsAmount = agg?.totalAmount ?? 0m
                };
            }).ToList();

            return Results.Ok(new
            {
                count = items.Count,
                checkWH = useWh,
                items,
                companies = companies.Select(kv => new { insCompanyCode = kv.Key, insCompanyName = kv.Value }).ToList(),
                types = types.Values.Select(tp => new { tp.InsCompanyCode, tp.InsTypeCode, tp.InsTypeName }).Distinct().ToList()
            });
        }).RequireAuthorization();

        app.MapGet("/api/sales/insurance-reqs/{no}/details", async (
            string no, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            if (await CheckHTCDirectAsync(user, db, t.OrgId) is { } denied) return denied;
            var key = no.Trim().ToUpperInvariant();
            var h = await db.InsuranceReqs.FirstOrDefaultAsync(r => r.OrgId == t.OrgId && r.InsReqNo.ToUpper() == key);
            if (h == null)
                return Err("ErrHTC.Ins_InsuranceReqGet", $"Không tìm thấy yêu cầu bảo hiểm '{key}'.", 404);

            var dtl = await db.InsuranceReqDtls.Where(d => d.OrgId == t.OrgId && d.InsuranceReqId == h.Id)
                .OrderBy(d => d.Id).AsNoTracking().ToListAsync();
            var vins = dtl.Select(d => d.VIN.ToUpperInvariant()).Distinct().ToList();
            var vinMap = (await db.CarVinMasters.Where(v => v.OrgId == t.OrgId && vins.Contains(v.VIN.ToUpper())).AsNoTracking().ToListAsync())
                .GroupBy(v => v.VIN, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
            var colorMap = (await db.MstCarColors.Where(c => c.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(c => $"{c.ModelCode}|{c.ColorCode}", StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First().ColorExtNameVN ?? g.First().ColorExtName ?? "", StringComparer.OrdinalIgnoreCase);

            var items = dtl.Select((d, idx) =>
            {
                vinMap.TryGetValue(d.VIN, out var vm);
                var mc = vm?.ModelCode ?? "";
                var cc = vm?.ColorCode ?? "";
                return new
                {
                    index = idx + 1,
                    insReqNo = h.InsReqNo,
                    d.VIN,
                    modelCode = mc,
                    specCode = vm?.SpecCode ?? "",
                    colorCode = cc,
                    colorName = colorMap.GetValueOrDefault($"{mc}|{cc}", cc),
                    engineNo = vm?.EngineNo ?? "",
                    d.RefOrdType,
                    d.RefOrdNo,
                    d.LocationFrom,
                    d.LocationTo,
                    d.ProvinceCodeFrom,
                    d.ProvinceCodeTo,
                    d.ExpectedStartDate,
                    d.DeliveryOutDate,
                    d.InsuranceDay,
                    d.Price,
                    d.Rate,
                    d.InsAmount,
                    d.InsReqDtlStatus,
                    d.TransporterCode,
                    d.Remark
                };
            }).ToList();

            return Results.Ok(new
            {
                header = new { h.InsReqNo, h.InsCompanyCode, h.InsTypeCode, insReqStatus = h.Status, h.Remark, h.ApprovedDate, h.ApprovedBy },
                count = items.Count,
                totalInsAmount = items.Sum(x => x.InsAmount),
                items
            });
        }).RequireAuthorization();

        app.MapPost("/api/sales/insurance-reqs/update-details", async (
            SalesInsUpdateDetailsDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            if (await CheckHTCDirectAsync(user, db, t.OrgId) is { } denied) return denied;
            var rows = dto.Items ?? new();
            if (rows.Count == 0)
                return Err("ErrHTC.Ins_InsuranceReqDtlUpdate", "Không có dòng chi tiết nào thay đổi.");

            var now = DateTime.Now;
            var who = CurrentUser(user);

            var (errCode, errMsg, updated) = await RunInTxAsync(db, async () =>
            {
                var reqNos = rows.Select(r => (r.InsReqNo ?? "").Trim().ToUpperInvariant()).Distinct().ToList();
                var headers = await db.InsuranceReqs.Where(r => r.OrgId == t.OrgId && reqNos.Contains(r.InsReqNo.ToUpper())).ToListAsync();
                var headerIds = headers.Select(h => h.Id).ToList();
                var details = await db.InsuranceReqDtls.Where(d => d.OrgId == t.OrgId && headerIds.Contains(d.InsuranceReqId)).ToListAsync();

                int cnt = 0;
                foreach (var r in rows)
                {
                    var no = (r.InsReqNo ?? "").Trim().ToUpperInvariant();
                    var vin = (r.VIN ?? "").Trim().ToUpperInvariant();
                    var h = headers.FirstOrDefault(x => string.Equals(x.InsReqNo, no, StringComparison.OrdinalIgnoreCase));
                    if (h == null)
                        return ("ErrHTC.Ins_InsuranceReqGet", $"Không tìm thấy YCBH '{no}'.", 0);
                    var d = details.FirstOrDefault(x => x.InsuranceReqId == h.Id && string.Equals(x.VIN, vin, StringComparison.OrdinalIgnoreCase));
                    if (d == null)
                        return ("ErrHTC.CommonAppData_Ins_InsuranceReqDtlNotFound", $"Không tìm thấy VIN '{vin}' trong YCBH '{no}'.", 0);
                    if (d.InsReqDtlStatus != "P")
                        return ("ErrHTC.Ins_InsuranceReqDtlUpdate", $"VIN '{vin}' ở trạng thái '{d.InsReqDtlStatus}', chỉ sửa được khi 'P'.", 0);
                    if (r.InsuranceDay <= 0)
                        return ("ErrHTC.Ins_InsuranceReqCreate_InvalidDetailInsuranceDay", $"Số ngày bảo hiểm của VIN '{vin}' phải > 0.", 0);

                    d.InsuranceDay = r.InsuranceDay;
                    if (r.Remark != null) d.Remark = r.Remark.Trim();
                    // Bảo hiểm vật chất (VC / MATERIAL): (Price * Rate * InsuranceDay) / 365 / 100
                    if (h.InsTypeCode.Contains("VC", StringComparison.OrdinalIgnoreCase)
                        || h.InsTypeCode.Contains("MAT", StringComparison.OrdinalIgnoreCase))
                    {
                        d.InsAmount = Math.Round(d.Price * d.Rate * d.InsuranceDay / 365m / 100m, 0, MidpointRounding.AwayFromZero);
                    }
                    else if (r.InsAmount.HasValue && r.InsAmount.Value >= 0)
                    {
                        d.InsAmount = r.InsAmount.Value;
                    }
                    d.LogLUDateTime = now;
                    d.LogLUBy = who;
                    cnt++;
                }
                await db.SaveChangesAsync();
                return ((string?)null, (string?)null, cnt);
            });

            if (errCode != null) return Err(errCode, errMsg!);
            return Results.Ok(new { updated });
        }).RequireAuthorization();

        app.MapPost("/api/sales/insurance-reqs/delete-details", async (
            SalesInsDeleteDetailsDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            if (await CheckHTCDirectAsync(user, db, t.OrgId) is { } denied) return denied;
            var rows = dto.Items ?? new();
            if (rows.Count == 0)
                return Err("ErrHTC.Ins_InsuranceReqDtlDelete", "Chưa chọn dòng bảo hiểm cần xóa.");

            var (errCode, errMsg, deleted) = await RunInTxAsync(db, async () =>
            {
                var reqNos = rows.Select(r => (r.InsReqNo ?? "").Trim().ToUpperInvariant()).Distinct().ToList();
                var headers = await db.InsuranceReqs.Where(r => r.OrgId == t.OrgId && reqNos.Contains(r.InsReqNo.ToUpper())).ToListAsync();
                var headerIds = headers.Select(h => h.Id).ToList();
                var details = await db.InsuranceReqDtls.Where(d => d.OrgId == t.OrgId && headerIds.Contains(d.InsuranceReqId)).ToListAsync();

                int cnt = 0;
                foreach (var r in rows)
                {
                    var no = (r.InsReqNo ?? "").Trim().ToUpperInvariant();
                    var vin = (r.VIN ?? "").Trim().ToUpperInvariant();
                    var h = headers.FirstOrDefault(x => string.Equals(x.InsReqNo, no, StringComparison.OrdinalIgnoreCase));
                    if (h == null)
                        return ("ErrHTC.Ins_InsuranceReqGet", $"Không tìm thấy YCBH '{no}'.", 0);
                    var d = details.FirstOrDefault(x => x.InsuranceReqId == h.Id && string.Equals(x.VIN, vin, StringComparison.OrdinalIgnoreCase));
                    if (d == null)
                        return ("ErrHTC.CommonAppData_Ins_InsuranceReqDtlNotFound", $"Không tìm thấy VIN '{vin}' trong YCBH '{no}'.", 0);
                    if (d.InsReqDtlStatus is not ("P" or "A"))
                        return ("ErrHTC.Ins_InsuranceReqDtlDelete", $"Dòng '{vin}' ở trạng thái '{d.InsReqDtlStatus}' không thể xóa.", 0);
                    db.InsuranceReqDtls.Remove(d);
                    details.Remove(d);
                    cnt++;
                }
                await db.SaveChangesAsync();
                foreach (var h in headers)
                {
                    if (!details.Any(x => x.InsuranceReqId == h.Id))
                        db.InsuranceReqs.Remove(h);
                }
                await db.SaveChangesAsync();
                return ((string?)null, (string?)null, cnt);
            });

            if (errCode != null) return Err(errCode, errMsg!);
            return Results.Ok(new { deleted });
        }).RequireAuthorization();

        app.MapPost("/api/sales/insurance-reqs/delete", async (
            SalesInsDeleteHeadersDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            if (await CheckHTCDirectAsync(user, db, t.OrgId) is { } denied) return denied;
            var nos = (dto.InsReqNos ?? new()).Select(x => (x ?? "").Trim().ToUpperInvariant()).Where(x => x.Length > 0).Distinct().ToList();
            if (nos.Count == 0)
                return Err("ErrHTC.Ins_InsuranceReqDelete", "Chưa chọn YCBH cần xóa.");

            var (errCode, errMsg, deleted) = await RunInTxAsync(db, async () =>
            {
                var headers = await db.InsuranceReqs.Where(r => r.OrgId == t.OrgId && nos.Contains(r.InsReqNo.ToUpper())).ToListAsync();
                foreach (var no in nos)
                {
                    var h = headers.FirstOrDefault(x => string.Equals(x.InsReqNo, no, StringComparison.OrdinalIgnoreCase));
                    if (h == null)
                        return ("ErrHTC.Ins_InsuranceReqGet", $"Không tìm thấy YCBH '{no}'.", 0);
                    if (h.Status is not ("P" or "A"))
                        return ("ErrHTC.Ins_InsuranceReqDelete", $"YCBH '{no}' đang ở '{h.Status}' không thể xóa.", 0);
                }
                var ids = headers.Select(h => h.Id).ToList();
                var dtl = await db.InsuranceReqDtls.Where(d => d.OrgId == t.OrgId && ids.Contains(d.InsuranceReqId)).ToListAsync();
                db.InsuranceReqDtls.RemoveRange(dtl);
                db.InsuranceReqs.RemoveRange(headers);
                await db.SaveChangesAsync();
                return ((string?)null, (string?)null, headers.Count);
            });

            if (errCode != null) return Err(errCode, errMsg!);
            return Results.Ok(new { deleted });
        }).RequireAuthorization();

        app.MapPost("/api/sales/insurance-reqs/{no}/{action}", async (
            string no, string action, SalesInsDecisionDto? dto, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            if (await CheckHTCDirectAsync(user, db, t.OrgId) is { } denied) return denied;
            if (action is not ("approve" or "reject"))
                return Err("ErrHTC.Ins_InsuranceReqApprove", "Action phải là approve hoặc reject.");

            var key = no.Trim().ToUpperInvariant();
            var now = DateTime.Now;
            var who = CurrentUser(user);
            var nextStatus = action == "approve" ? "A" : "R";

            var (errCode, errMsg) = await RunInTxAsync(db, async () =>
            {
                var h = await db.InsuranceReqs.FirstOrDefaultAsync(r => r.OrgId == t.OrgId && r.InsReqNo.ToUpper() == key);
                if (h == null)
                    return ("ErrHTC.Ins_InsuranceReqGet", $"Không tìm thấy YCBH '{key}'.");
                if (h.Status != "P")
                    return ("ErrHTC.Ins_InsuranceReqApprove_InvalidFlagUnapprove", $"YCBH '{key}' đang ở '{h.Status}', chỉ xử lý khi 'P'.");

                h.Status = nextStatus;
                h.ApprovedDate = now;
                h.ApprovedBy = who;
                if (dto?.Remark != null) h.Remark = dto.Remark.Trim();
                h.LogLUDateTime = now;
                h.LogLUBy = who;

                var dtl = await db.InsuranceReqDtls.Where(d => d.OrgId == t.OrgId && d.InsuranceReqId == h.Id).ToListAsync();
                foreach (var d in dtl)
                {
                    // Nguồn chỉ lan InsReqDtlStatus + LogLU*, không ghi thừa ApprovedDate/ApprovedBy xuống detail
                    d.InsReqDtlStatus = nextStatus;
                    d.LogLUDateTime = now;
                    d.LogLUBy = who;
                }
                await db.SaveChangesAsync();
                return ((string?)null, (string?)null);
            });

            if (errCode != null) return Err(errCode, errMsg!);
            return Results.Ok(new { insReqNo = key, status = nextStatus, approvedDate = now, approvedBy = who });
        }).RequireAuthorization();

        // =========================================================================
        // 8. FrmNewRearrangeTranspReq — Tạo & duyệt YCVT nội bộ (StorageRearrange)
        // =========================================================================
        app.MapGet("/api/sales/rearrange-transp-req/init", async (
            AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            if (await CheckHTCDirectAsync(user, db, t.OrgId) is { } denied) return denied;
            var nextNo = "TRR" + DateTime.Now.ToString("yyMMddHHmmss");
            var transporters = await db.Transporters.Where(x => x.OrgId == t.OrgId && x.FlagActive == "1")
                .OrderBy(x => x.TransporterCode)
                .Select(x => new { x.TransporterCode, x.TransporterName, x.TransportContractNo })
                .ToListAsync();

            var recent = await db.TransportRequests
                .Where(r => r.OrgId == t.OrgId && (r.TranspReqNo.StartsWith("TRR") || r.DealerCode == "HTC"))
                .OrderByDescending(r => r.Id)
                .Take(100)
                .Select(r => new
                {
                    r.TranspReqNo,
                    r.TransporterCode,
                    r.TransContractNo,
                    r.Status,
                    r.CreatedDate,
                    r.CreatedBy,
                    r.ApprovedDate,
                    r.ApprovedBy,
                    cars = db.TransportReqCars.Count(c => c.OrgId == t.OrgId && c.ReqId == r.Id)
                }).ToListAsync();

            return Results.Ok(new { transpReqNo = nextNo, transporters, recent });
        }).RequireAuthorization();

        app.MapGet("/api/sales/rearrange-transp-req/search-vin", async (
            AppDbContext db, ITenantContext t, ClaimsPrincipal user,
            string? vin, string? storageRearrangeNo, string? storageCodeFrom, string? storageCodeTo) =>
        {
            if (await CheckHTCDirectAsync(user, db, t.OrgId) is { } denied) return denied;

            // Nguồn chỉ lấy lệnh chuyển kho đã duyệt C2 ('A2') + dòng 'A2' chưa xuất/chưa xong (RearrangeOutDate/EndDate == null)
            var activeTranspVins = (await db.TransportReqCars
                .Where(c => c.OrgId == t.OrgId && (c.TransportReqDtlStatus == "P" || c.TransportReqDtlStatus == "A" || c.TransportReqDtlStatus == "F"))
                .Select(c => c.Vin.ToUpper()).ToListAsync()).ToHashSet(StringComparer.OrdinalIgnoreCase);

            var q = from d in db.StorageRearrangeDetails.Where(x => x.OrgId == t.OrgId
                        && x.RearrangeDtlStatus == "A2"
                        && x.RearrangeOutDate == null
                        && x.RearrangeEndDate == null)
                    join h in db.StorageRearranges.Where(x => x.OrgId == t.OrgId && x.Status == "A2")
                        on d.StorageRearrangeId equals h.Id
                    select new { d, h };

            if (!string.IsNullOrWhiteSpace(vin))
            {
                var vkw = $"%{LikeEsc(vin.Trim().ToUpperInvariant())}%";
                q = q.Where(x => EF.Functions.Like(x.d.VIN.ToUpper(), vkw, "\\"));
            }
            if (!string.IsNullOrWhiteSpace(storageRearrangeNo))
            {
                var skw = $"%{LikeEsc(storageRearrangeNo.Trim().ToUpperInvariant())}%";
                q = q.Where(x => EF.Functions.Like(x.h.SCNo.ToUpper(), skw, "\\"));
            }
            if (!string.IsNullOrWhiteSpace(storageCodeFrom))
            {
                var sf = storageCodeFrom.Trim().ToUpperInvariant();
                q = q.Where(x => x.d.StorageCodeFrom != null && x.d.StorageCodeFrom.ToUpper() == sf);
            }
            if (!string.IsNullOrWhiteSpace(storageCodeTo))
            {
                var st = storageCodeTo.Trim().ToUpperInvariant();
                q = q.Where(x => x.d.StorageCodeTo.ToUpper() == st);
            }

            var rows = (await q.OrderByDescending(x => x.d.Id).AsNoTracking().ToListAsync())
                .Where(x => !activeTranspVins.Contains(x.d.VIN))
                .ToList();
            var vins = rows.Select(x => x.d.VIN.ToUpperInvariant()).Distinct().ToList();
            var vinMap = (await db.CarVinMasters.Where(v => v.OrgId == t.OrgId && vins.Contains(v.VIN.ToUpper())).AsNoTracking().ToListAsync())
                .GroupBy(v => v.VIN, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
            var specs = (await db.CarSpecs.Where(s => s.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(s => s.SpecCode, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First().SpecDesc ?? "", StringComparer.OrdinalIgnoreCase);
            var colors = (await db.MstCarColors.Where(c => c.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(c => $"{c.ModelCode}|{c.ColorCode}", StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

            var items = rows.Select((x, idx) =>
            {
                vinMap.TryGetValue(x.d.VIN, out var vm);
                var mc = vm?.ModelCode ?? "";
                var cc = vm?.ColorCode ?? "";
                var sc = vm?.SpecCode ?? "";
                var ac = vm?.ActualSpec ?? sc;
                colors.TryGetValue($"{mc}|{cc}", out var col);
                return new
                {
                    index = idx + 1,
                    vin = x.d.VIN,
                    carId = vm?.CarId ?? x.d.VIN,
                    storageRearrangeNo = x.h.SCNo,
                    storageCodeFrom = x.d.StorageCodeFrom ?? "",
                    storageCodeTo = x.d.StorageCodeTo,
                    expectedStartDate = x.d.ExpectedStartDate,
                    expectedEndDate = x.d.ExpectedEndDate,
                    modelCode = mc,
                    specCode = sc,
                    specDesc = specs.GetValueOrDefault(sc, ""),
                    acSpecDesc = specs.GetValueOrDefault(ac, ""),
                    colorCode = cc,
                    colorNameTV = col != null ? $"{col.ColorExtNameVN}/{col.ColorIntNameVN}" : "",
                    engineNo = vm?.EngineNo ?? "",
                    serialNo = vm?.SerialNo ?? ""
                };
            }).ToList();

            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();

        app.MapGet("/api/sales/rearrange-transp-req/{no}", async (
            string no, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            if (await CheckHTCDirectAsync(user, db, t.OrgId) is { } denied) return denied;
            var key = no.Trim().ToUpperInvariant();
            var h = await db.TransportRequests.FirstOrDefaultAsync(r => r.OrgId == t.OrgId && r.TranspReqNo.ToUpper() == key);
            if (h == null)
                return Err("ErrHTC.Sto_TranspReqGet", $"Không tìm thấy YCVT nội bộ '{key}'.", 404);

            var cars = await db.TransportReqCars.Where(c => c.OrgId == t.OrgId && c.ReqId == h.Id)
                .OrderBy(c => c.Id)
                .Select(c => new
                {
                    c.Vin,
                    c.CarId,
                    storageRearrangeNo = c.DoNo,
                    c.ColorCode,
                    c.StorageCode,
                    c.SpecDesc,
                    c.DeliveryStartDate,
                    c.EngineNo,
                    c.ModelCode,
                    c.TransportReqDtlStatus
                }).ToListAsync();

            return Results.Ok(new
            {
                header = new { h.TranspReqNo, h.TransporterCode, h.TransContractNo, h.Status, h.CreatedDate, h.CreatedBy, h.ApprovedDate, h.ApprovedBy },
                count = cars.Count,
                items = cars
            });
        }).RequireAuthorization();

        app.MapPost("/api/sales/rearrange-transp-req/create", async (
            SalesNewRearrangeTranspReqDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            if (await CheckHTCDirectAsync(user, db, t.OrgId) is { } denied) return denied;

            var transpCode = (dto.TransporterCode ?? "").Trim().ToUpperInvariant();
            if (transpCode.Length == 0)
                return Err("ErrHTC.Sto_TranspReq_Create_CheckInputMaster", "Chưa chọn đơn vị vận tải.");

            var cars = (dto.Cars ?? new()).Where(c => !string.IsNullOrWhiteSpace(c.VIN)).ToList();
            if (cars.Count == 0)
                return Err("ErrHTC.Sto_TranspReq_Create_TableBlank", "Chưa có xe nào trong yêu cầu vận tải nội bộ.");

            var dup = cars.GroupBy(c => c.VIN!.Trim().ToUpperInvariant()).FirstOrDefault(g => g.Count() > 1);
            if (dup != null)
                return Err("ErrHTC.Sto_TranspReq_Create_CheckInputDetail", $"VIN '{dup.Key}' bị trùng trong danh sách.");

            var now = DateTime.Now;
            var who = CurrentUser(user);
            var reqNo = string.IsNullOrWhiteSpace(dto.TranspReqNo)
                ? "TRR" + now.ToString("yyMMddHHmmss")
                : dto.TranspReqNo.Trim().ToUpperInvariant();
            if (reqNo.Length < 5)
                return Err("ErrHTC.Sto_TranspReq_Create_CheckInputMaster", "Số YCVT nội bộ phải có ít nhất 5 ký tự.");
            if (await db.TransportRequests.AnyAsync(r => r.OrgId == t.OrgId && r.TranspReqNo.ToUpper() == reqNo))
                return Err("ErrHTC.Sto_TranspReq_Create_CheckInputMaster", $"Số YCVT '{reqNo}' đã tồn tại.");

            var transporter = await db.Transporters.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.TransporterCode.ToUpper() == transpCode);
            if (transporter == null || transporter.FlagActive != "1")
                return Err("ErrHTC.Sto_RearrangeTranspReq_Create_TransporterNotExistOrInactive", $"Đơn vị vận tải '{transpCode}' không tồn tại hoặc đã ngừng hoạt động.");
            var transContractNo = dto.TransContractNo ?? transporter.TransportContractNo ?? "";

            var vinList = cars.Select(c => c.VIN!.Trim().ToUpperInvariant()).Distinct().ToList();
            var validRearranges = await (from d in db.StorageRearrangeDetails.Where(x => x.OrgId == t.OrgId
                                             && vinList.Contains(x.VIN.ToUpper())
                                             && x.RearrangeDtlStatus == "A2"
                                             && x.RearrangeOutDate == null
                                             && x.RearrangeEndDate == null)
                                         join h in db.StorageRearranges.Where(x => x.OrgId == t.OrgId && x.Status == "A2")
                                             on d.StorageRearrangeId equals h.Id
                                         select new { d.VIN, h.SCNo, d.StorageCodeTo }).ToListAsync();

            var inActiveReqVins = (await db.TransportReqCars
                .Where(x => x.OrgId == t.OrgId && vinList.Contains(x.Vin.ToUpper())
                    && (x.TransportReqDtlStatus == "P" || x.TransportReqDtlStatus == "A" || x.TransportReqDtlStatus == "F"))
                .Select(x => x.Vin.ToUpper()).ToListAsync()).ToHashSet(StringComparer.OrdinalIgnoreCase);

            foreach (var c in cars)
            {
                var v = c.VIN!.Trim().ToUpperInvariant();
                var rNo = (c.StorageRearrangeNo ?? "").Trim().ToUpperInvariant();
                if (inActiveReqVins.Contains(v))
                    return Err("ErrHTC.Sto_RearrangeTranspReq_Create_CheckOnDB_Detail", $"VIN '{v}' đã thuộc YCVT đang hiệu lực (P/A/F).");
                var matchedR = validRearranges.FirstOrDefault(x =>
                    string.Equals(x.VIN, v, StringComparison.OrdinalIgnoreCase)
                    && (rNo.Length == 0 || string.Equals(x.SCNo, rNo, StringComparison.OrdinalIgnoreCase)));
                if (matchedR == null)
                    return Err("ErrHTC.Sto_RearrangeTranspReq_Create_CheckOnDB_Detail", $"VIN '{v}' không có lệnh chuyển kho 'A2' chưa xuất hợp lệ.");
            }

            var header = await RunInTxAsync(db, async () =>
            {
                var tr = new TransportRequest
                {
                    OrgId = t.OrgId,
                    TranspReqNo = reqNo,
                    DealerCode = "HTC",
                    TransporterCode = transpCode,
                    TransContractNo = transContractNo,
                    Status = "P",
                    CreatedAt = now,
                    CreatedDate = now,
                    CreatedBy = who,
                    LogLUDateTime = now,
                    LogLUBy = who
                };
                db.TransportRequests.Add(tr);
                await db.SaveChangesAsync();

                foreach (var c in cars)
                {
                    var v = c.VIN!.Trim().ToUpperInvariant();
                    var matchedR = validRearranges.First(x => string.Equals(x.VIN, v, StringComparison.OrdinalIgnoreCase));
                    db.TransportReqCars.Add(new TransportReqCar
                    {
                        OrgId = t.OrgId,
                        ReqId = tr.Id,
                        Vin = v,
                        CarId = null,
                        DoNo = !string.IsNullOrWhiteSpace(c.StorageRearrangeNo) ? c.StorageRearrangeNo.Trim().ToUpperInvariant() : matchedR.SCNo,
                        ColorCode = c.ColorCode?.Trim(),
                        StorageCode = c.StorageCodeTo?.Trim() ?? matchedR.StorageCodeTo,
                        SpecDesc = c.SpecDesc?.Trim(),
                        DeliveryStartDate = c.ExpectedStartDate,
                        DealerCode = "HTC",
                        EngineNo = c.EngineNo?.Trim(),
                        ModelCode = c.ModelCode?.Trim(),
                        TransportReqDtlStatus = "P",
                        CreatedDate = now,
                        CreatedBy = who,
                        LogLUDateTime = now,
                        LogLUBy = who
                    });
                }
                await db.SaveChangesAsync();
                return tr;
            });

            return Results.Ok(new { header.TranspReqNo, header.TransporterCode, header.TransContractNo, header.Status, cars = cars.Count });
        }).RequireAuthorization();

        app.MapPost("/api/sales/rearrange-transp-req/{no}/{action}", async (
            string no, string action, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            if (await CheckHTCDirectAsync(user, db, t.OrgId) is { } denied) return denied;
            if (action is not ("approve" or "reject"))
                return Err("ErrHTC.Sto_TranspReq_Approve", "Action phải là approve hoặc reject.");

            var key = no.Trim().ToUpperInvariant();
            var now = DateTime.Now;
            var who = CurrentUser(user);
            var nextStatus = action == "approve" ? "A" : "R";

            var (errCode, errMsg) = await RunInTxAsync(db, async () =>
            {
                var h = await db.TransportRequests.FirstOrDefaultAsync(r => r.OrgId == t.OrgId && r.TranspReqNo.ToUpper() == key);
                if (h == null)
                    return ("ErrHTC.Sto_TranspReq_Approve_CheckOnDB_Master", $"Không tìm thấy YCVT nội bộ '{key}'.");

                if (action == "approve" && h.Status != "P")
                    return ("ErrHTC.Sto_TranspReq_Approve_InvalidSRTReqStatus", $"YCVT '{key}' đang ở '{h.Status}', duyệt yêu cầu trạng thái 'P'.");
                if (action == "reject" && h.Status is not ("P" or "A"))
                    return ("ErrHTC.Sto_TranspReq_Approve_InvalidSRTReqStatus", $"YCVT '{key}' đang ở '{h.Status}', hủy/từ chối yêu cầu trạng thái 'P' hoặc 'A'.");

                var dtl = await db.TransportReqCars.Where(c => c.OrgId == t.OrgId && c.ReqId == h.Id).ToListAsync();
                if (dtl.Count == 0)
                    return ("ErrHTC.Sto_TranspReq_Approve_InvalidNo", $"YCVT '{key}' không có chi tiết xe.");

                if (action == "reject")
                {
                    var dtlVins = dtl.Select(c => c.Vin.ToUpperInvariant()).ToList();
                    var hasDlv = await (from m in db.TranspDlvConfirms.Where(x => x.OrgId == t.OrgId
                                            && x.TranspReqNo == h.TranspReqNo
                                            && (x.FDlvMnStatus == "P" || x.FDlvMnStatus == "A"))
                                        join mc in db.TranspDlvConfirmCars.Where(y => y.OrgId == t.OrgId && dtlVins.Contains(y.VIN.ToUpper()))
                                            on m.Id equals mc.TranspDlvConfirmId
                                        select mc.Id).AnyAsync();
                    if (hasDlv)
                        return ("ErrHTC.Sto_TranspReq_Approve_InvalidStoDLV", $"YCVT '{key}' đã phát sinh biên bản giao nhận (FDlvMnStatus P/A), không thể hủy.");
                }

                // Kiểm tra StorageRearrangeDetail phải đang ở 'A2' và chưa xuất/chưa kết thúc
                var vins = dtl.Select(c => c.Vin.ToUpperInvariant()).Distinct().ToList();
                var validRearr = await (from d in db.StorageRearrangeDetails.Where(x => x.OrgId == t.OrgId
                                            && vins.Contains(x.VIN.ToUpper())
                                            && x.RearrangeDtlStatus == "A2"
                                            && x.RearrangeOutDate == null
                                            && x.RearrangeEndDate == null)
                                        join sr in db.StorageRearranges.Where(x => x.OrgId == t.OrgId && x.Status == "A2")
                                            on d.StorageRearrangeId equals sr.Id
                                        select new { d.VIN, sr.SCNo }).ToListAsync();

                foreach (var c in dtl)
                {
                    var ok = validRearr.Any(x => string.Equals(x.VIN, c.Vin, StringComparison.OrdinalIgnoreCase)
                        && (string.IsNullOrWhiteSpace(c.DoNo) || string.Equals(x.SCNo, c.DoNo, StringComparison.OrdinalIgnoreCase)));
                    if (!ok)
                        return ("ErrHTC.Sto_TranspReq_Approve_InvalidDeliveryDtlStatus_OrInvalidDate_DieuChuyen",
                            $"VIN '{c.Vin}' trong lệnh điều chuyển '{c.DoNo}' không ở trạng thái 'A2' chưa xuất.");
                }

                h.Status = nextStatus;
                h.DecidedAt = now;
                h.ApprovedDate = now;
                h.ApprovedBy = who;
                h.LogLUDateTime = now;
                h.LogLUBy = who;

                foreach (var c in dtl)
                {
                    c.TransportReqDtlStatus = nextStatus;
                    c.LogLUDateTime = now;
                    c.LogLUBy = who;
                }
                await db.SaveChangesAsync();
                return ((string?)null, (string?)null);
            });

            if (errCode != null) return Err(errCode, errMsg!);
            return Results.Ok(new { transpReqNo = key, status = nextStatus, approvedDate = now, approvedBy = who });
        }).RequireAuthorization();

        app.MapDelete("/api/sales/rearrange-transp-req/{no}/cars/{vin}", async (
            string no, string vin, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            if (await CheckHTCDirectAsync(user, db, t.OrgId) is { } denied) return denied;
            var (errCode, errMsg, requestDeleted) = await RearrangeTranspReqMaintenance.DeleteCarAsync(db, t.OrgId, no, vin);
            if (errCode != null)
                return Err(errCode, errMsg!, errCode == "ErrHTC.Sto_TranspReqDtl_Del" ? 404 : 400);
            return Results.Ok(new { transpReqNo = no, vin, deleted = true, requestDeleted });
        }).RequireAuthorization();

        app.MapGet("/api/sales/rearrange-transp-req/{no}/print", async (
            string no, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            if (await CheckHTCDirectAsync(user, db, t.OrgId) is { } denied) return denied;
            var blocks = await RearrangeTranspReqMaintenance.ComposePrintAsync(db, t.OrgId, no);
            return blocks == null
                ? Err("ErrHTC.Sto_TranspReqGet", $"Không tìm thấy YCVT nội bộ '{no}' hoặc phiếu không có xe.", 404)
                : Results.File(Dms40DealerContractPdf.Render(blocks, "YÊU CẦU VẬN TẢI NỘI BỘ " + no), "application/pdf", Dms40DealerContractPdf.FileName(no));
        }).RequireAuthorization();

        // =========================================================================
        // 9.FrmImportETAInDetail — Import ETA chi tiết lịch SX WorkOrder
        // =========================================================================
        app.MapGet("/api/sales/workorder-eta", async (
            AppDbContext db, ITenantContext t, ClaimsPrincipal user,
            DateTime? createdDateFrom, DateTime? createdDateTo, string? workOrderNo, string? modelCode, string? specCode) =>
        {
            if (await CheckHTCDirectAsync(user, db, t.OrgId) is { } denied) return denied;

            var q = db.WoSchedules.Where(s => s.OrgId == t.OrgId);
            if (createdDateFrom.HasValue)
                q = q.Where(s => s.CreatedAt >= createdDateFrom.Value.Date);
            if (createdDateTo.HasValue)
                q = q.Where(s => s.CreatedAt <= createdDateTo.Value.Date.AddDays(1).AddTicks(-1));
            q = WoScheduleMaintenance.FilterByLine(db, t.OrgId, q, workOrderNo, specCode, modelCode);

            var headers = await q.OrderByDescending(s => s.Id).AsNoTracking().ToListAsync();
            var ids = headers.Select(h => h.Id).ToList();
            var lines = ids.Count == 0
                ? new List<WoScheduleLine>()
                : await db.WoScheduleLines.Where(l => l.OrgId == t.OrgId && ids.Contains(l.WoScheduleId)).AsNoTracking().ToListAsync();
            var aggMap = lines.GroupBy(l => l.WoScheduleId)
                .ToDictionary(g => g.Key, g => new
                {
                    lines = g.Count(),
                    totalOrder = g.Sum(x => x.QtyOrder),
                    totalProduct = g.Sum(x => x.QtyProduct),
                    totalRemain = g.Sum(x => x.QtyRemain)
                });

            var items = headers.Select((s, idx) =>
            {
                aggMap.TryGetValue(s.Id, out var agg);
                return new
                {
                    index = idx + 1,
                    s.ScheduleNo,
                    s.CreatedBy,
                    s.Status,
                    s.CreatedAt,
                    lines = agg?.lines ?? 0,
                    totalOrder = agg?.totalOrder ?? 0,
                    totalProduct = agg?.totalProduct ?? 0,
                    totalRemain = agg?.totalRemain ?? 0
                };
            }).ToList();

            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();

        app.MapGet("/api/sales/workorder-eta/{no}/details", async (
            string no, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            if (await CheckHTCDirectAsync(user, db, t.OrgId) is { } denied) return denied;
            var key = no.Trim().ToUpperInvariant();
            var h = await db.WoSchedules.FirstOrDefaultAsync(s => s.OrgId == t.OrgId && s.ScheduleNo.ToUpper() == key);
            if (h == null)
                return Err("ErrHTC.WO_Schedule_Get", $"Không tìm thấy lịch ETA '{key}'.", 404);

            var lines = await db.WoScheduleLines.Where(l => l.OrgId == t.OrgId && l.WoScheduleId == h.Id)
                .OrderBy(l => l.Id).AsNoTracking().ToListAsync();
            var createdDates = lines.Where(l => l.CreatedDate.HasValue).Select(l => l.CreatedDate!.Value).Distinct().ToList();
            var woNos = lines.Select(l => l.WorkOrderNo).Distinct().ToList();
            var etaDates = (createdDates.Count == 0 || woNos.Count == 0)
                ? new List<WoScheduleDetailDate>()
                : await db.WoScheduleDetailDates
                    .Where(d => d.OrgId == t.OrgId && woNos.Contains(d.WorkOrderNo) && d.CreatedDate.HasValue && createdDates.Contains(d.CreatedDate.Value))
                    .AsNoTracking().ToListAsync();

            var items = lines.Select((l, idx) => new
            {
                index = idx + 1,
                l.WorkOrderNo,
                l.ModelCode,
                l.SpecCode,
                l.ColorCode,
                l.QtyOrder,
                l.QtyProduct,
                l.QtyRemain,
                l.QtyCurrProduct,
                l.QtyCurrEstimate,
                qtyCurrTotal = l.QtyCurrProduct + l.QtyCurrEstimate,
                l.QtyCFOrder,
                l.QtyRemainOrder,
                planDates = etaDates
                    .Where(d => d.WorkOrderNo == l.WorkOrderNo
                        && (d.SpecCode ?? "") == l.SpecCode
                        && (d.ColorCode ?? "") == l.ColorCode
                        && (!l.CreatedDate.HasValue || d.CreatedDate == l.CreatedDate.Value))
                    .OrderBy(d => d.PlanDate)
                    .Select(d => new { planDate = d.PlanDate.ToString("yyyy-MM-dd"), d.QtyPlan })
                    .ToList()
            }).ToList();

            return Results.Ok(new
            {
                header = new { h.ScheduleNo, h.CreatedBy, h.Status, h.CreatedAt },
                count = items.Count,
                items
            });
        }).RequireAuthorization();

        app.MapDelete("/api/sales/workorder-eta/{no}", async (
            string no, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            if (await CheckHTCDirectAsync(user, db, t.OrgId) is { } denied) return denied;
            var (errCode, errMsg, reopened) = await WoScheduleMaintenance.DeleteTodayAsync(db, t.OrgId, no, DateTime.Now);
            if (errCode != null)
                return Err(errCode, errMsg!, errCode == "ErrHTC.WO_Schedule_Check_NoExist" ? 404 : 400);
            return Results.Ok(new { scheduleNo = no, deleted = true, reopenedWorkOrders = reopened });
        }).RequireAuthorization();

        app.MapPost("/api/sales/workorder-eta/import", async (
            SalesImportEtaDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            if (await CheckHTCDirectAsync(user, db, t.OrgId) is { } denied) return denied;
            var rows = dto.Lines ?? new();
            if (rows.Count == 0)
                return Err("ErrHTC.WO_Schedule_Add_TableDetailMissing", "Chưa có dòng dữ liệu ETA nào để import.");

            var today = DateTime.Today;
            var now = DateTime.Now;
            var who = CurrentUser(user);

            // Nguồn chỉ cho phép import 1 file trong 1 ngày
            var alreadyToday = await db.WoSchedules.AnyAsync(s => s.OrgId == t.OrgId && s.CreatedAt >= today && s.CreatedAt < today.AddDays(1));
            if (alreadyToday)
                return Err("ErrHTC.WO_Schedule_Add_InvalidCreatedDate", "Dữ liệu ETA hôm nay đã được import, mỗi ngày chỉ import 1 lần.");

            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var l in rows)
            {
                var wo = (l.WorkOrderNo ?? "").Trim().ToUpperInvariant();
                var spec = (l.SpecCode ?? "").Trim().ToUpperInvariant();
                var model = (l.ModelCode ?? "").Trim().ToUpperInvariant();
                var color = (l.ColorCode ?? "").Trim().ToUpperInvariant();
                if (wo.Length == 0 || spec.Length == 0 || model.Length == 0 || color.Length == 0)
                    return Err("ErrHTC.WO_Schedule_Add_InputBlankKeyDetail", "WorkOrderNo/ModelCode/SpecCode/ColorCode không được để trống.");
                if (!seen.Add($"{wo}|{spec}|{model}|{color}"))
                    return Err("ErrHTC.WO_Schedule_Add_InputDuplicateKeyDetail", $"Trùng khóa dòng ({wo}/{spec}/{model}/{color}).");

                if (l.QtyOrder < 0)
                    return Err("ErrHTC.WO_Schedule_Add_InvalidQtyOrder", $"WO '{wo}': QtyOrder không được âm.");
                if (l.QtyProduct < 0 || l.QtyProduct > l.QtyOrder)
                    return Err("ErrHTC.WO_Schedule_Add_InvalidQtyProduct", $"WO '{wo}': QtyProduct phải nằm trong [0, {l.QtyOrder}].");
                if (l.QtyRemain + l.QtyProduct != l.QtyOrder)
                    return Err("ErrHTC.WO_Schedule_Add_InvalidQtyProduct", $"WO '{wo}': QtyRemain + QtyProduct phải bằng QtyOrder.");
                if (l.QtyCurrProduct < 0 || l.QtyCurrProduct > l.QtyOrder)
                    return Err("ErrHTC.WO_Schedule_Add_InvalidQtyCurrProduct", $"WO '{wo}': QtyCurrProduct không hợp lệ.");
                if (l.QtyCurrEstimate < 0 || l.QtyCurrEstimate > l.QtyOrder)
                    return Err("ErrHTC.WO_Schedule_Add_InvalidQtyCurrEstimate", $"WO '{wo}': QtyCurrEstimate không hợp lệ.");
                if (l.QtyCurrEstimate + l.QtyCurrProduct != l.QtyCurrTotal)
                    return Err("ErrHTC.WO_Schedule_Add_InvalidQtyCurrEstimate", $"WO '{wo}': QtyCurrEstimate + QtyCurrProduct phải bằng QtyCurrTotal.");
                if (l.QtyCFOrder < 0 || l.QtyCFOrder > l.QtyOrder)
                    return Err("ErrHTC.WO_Schedule_Add_InvalidQtyCFOrder", $"WO '{wo}': QtyCFOrder không hợp lệ.");
                if (l.QtyRemainOrder < 0)
                    return Err("ErrHTC.WO_Schedule_Add_InvalidQtyRemainOrder", $"WO '{wo}': QtyRemainOrder không được âm.");

                foreach (var pd in l.PlanDates ?? new())
                {
                    if (pd.PlanDate.Date < today)
                        return Err("ErrHTC.WO_Schedule_Add_InvalidPlanDate", $"WO '{wo}': ngày kế hoạch {pd.PlanDate:yyyy-MM-dd} phải >= ngày hệ thống.");
                    if (pd.QtyPlan < 0)
                        return Err("ErrHTC.WO_Schedule_Add_InvalidQtyPlan", $"WO '{wo}': số lượng kế hoạch ngày {pd.PlanDate:yyyy-MM-dd} không được âm.");
                }
            }

            await EnsureWoWorkOrderTableAsync(db);

            // Kiểm tra WO_WorkOrder tồn tại + chưa có ScheduleEndDate
            var reqWos = rows.Select(l => l.WorkOrderNo!.Trim().ToUpperInvariant()).Distinct().ToList();
            var existingWos = new Dictionary<string, DateTime?>(StringComparer.OrdinalIgnoreCase);
            var conn = db.Database.GetDbConnection();
            if (conn.State != System.Data.ConnectionState.Open) await conn.OpenAsync();
            await using (var cmd = conn.CreateCommand())
            {
                cmd.CommandText = db.Database.IsNpgsql()
                    ? """SELECT "WorkOrderNo", "ScheduleEndDate" FROM public."WO_WorkOrders" """
                    : """SELECT "WorkOrderNo", "ScheduleEndDate" FROM "WO_WorkOrders" """;
                await using var rdr = await cmd.ExecuteReaderAsync();
                while (await rdr.ReadAsync())
                {
                    var wno = rdr.IsDBNull(0) ? "" : rdr.GetString(0);
                    DateTime? endDt = rdr.IsDBNull(1) ? null : (rdr.GetFieldType(1) == typeof(DateTime) ? rdr.GetDateTime(1) : DateTime.TryParse(rdr.GetString(1), out var p) ? p : null);
                    if (wno.Length > 0) existingWos[wno] = endDt;
                }
            }

            var piLinesByKey = (await db.OrdPerformanceInvoiceDetails
                .Where(d => d.OrgId == t.OrgId && d.WorkOrderNo != null && reqWos.Contains(d.WorkOrderNo.ToUpper()))
                .Select(d => new { d.WorkOrderNo, d.SpecCode, d.ModelCode, d.ColorCode, Qty = d.Quantity ?? 0m })
                .ToListAsync())
                .GroupBy(d => $"{d.WorkOrderNo}|{d.SpecCode}|{d.ModelCode}|{d.ColorCode}", StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.Sum(z => z.Qty), StringComparer.OrdinalIgnoreCase);

            foreach (var l in rows)
            {
                var wo = l.WorkOrderNo!.Trim().ToUpperInvariant();
                if (!existingWos.TryGetValue(wo, out var woEndDate))
                    return Err("ErrHTC.WO_WorkOrder_Check_NoExist", $"WorkOrderNo '{wo}' không tồn tại trong WO_WorkOrder.");

                var hasPositivePlan = (l.PlanDates ?? new()).Any(pd => pd.QtyPlan > 0);
                if (hasPositivePlan && woEndDate.HasValue)
                    return Err("ErrHTC.WO_Schedule_Add_WorkOrderAlreadyFinished", $"WorkOrderNo '{wo}' đã kết thúc lập lịch (ScheduleEndDate = {woEndDate:yyyy-MM-dd}).");

                var k = $"{wo}|{l.SpecCode!.Trim().ToUpperInvariant()}|{l.ModelCode!.Trim().ToUpperInvariant()}|{l.ColorCode!.Trim().ToUpperInvariant()}";
                if (!piLinesByKey.TryGetValue(k, out var piQty) || l.QtyOrder != piQty)
                    return Err("ErrHTC.WO_Schedule_Add_PIQtyNotMatch", $"WO '{wo}': QtyOrder ({l.QtyOrder}) không khớp SL trên PI ({piQty}).");

                var sumPlan = (l.PlanDates ?? new()).Where(pd => pd.QtyPlan > 0).Sum(pd => pd.QtyPlan);
                var calcRemainOrder = l.QtyOrder - l.QtyProduct - sumPlan;
                if (calcRemainOrder < 0)
                    return Err("ErrHTC.WO_Schedule_Add_InvalidQtyRemainOrder", $"WO '{wo}': QtyRemainOrder tính ra âm ({calcRemainOrder}).");
            }

            var scheduleNo = "WOS" + now.ToString("yyMMddHHmmss");
            var header = await RunInTxAsync(db, async () =>
            {
                var anyRemain = rows.Any(r => r.QtyRemain > 0);
                var s = new WoSchedule
                {
                    OrgId = t.OrgId,
                    ScheduleNo = scheduleNo,
                    CreatedBy = who,
                    Status = anyRemain ? "Open" : "Closed",
                    CreatedAt = now
                };
                db.WoSchedules.Add(s);
                await db.SaveChangesAsync();

                foreach (var l in rows)
                {
                    var wo = l.WorkOrderNo!.Trim().ToUpperInvariant();
                    var spec = l.SpecCode!.Trim().ToUpperInvariant();
                    var model = l.ModelCode!.Trim().ToUpperInvariant();
                    var color = l.ColorCode!.Trim().ToUpperInvariant();
                    var sumPlan = (l.PlanDates ?? new()).Where(pd => pd.QtyPlan > 0).Sum(pd => pd.QtyPlan);
                    var calcRemainOrder = l.QtyOrder - l.QtyProduct - sumPlan;

                    db.WoScheduleLines.Add(new WoScheduleLine
                    {
                        OrgId = t.OrgId,
                        WoScheduleId = s.Id,
                        WorkOrderNo = wo,
                        ModelCode = model,
                        SpecCode = spec,
                        ColorCode = color,
                        QtyOrder = l.QtyOrder,
                        QtyProduct = l.QtyProduct,
                        QtyRemain = l.QtyOrder - l.QtyProduct,
                        CreatedDate = now,
                        QtyRemainOrder = calcRemainOrder,
                        QtyCurrProduct = l.QtyCurrProduct,
                        QtyCurrEstimate = l.QtyCurrEstimate,
                        QtyCFOrder = l.QtyCFOrder
                    });

                    foreach (var pd in l.PlanDates ?? new())
                    {
                        if (pd.QtyPlan <= 0) continue;
                        db.WoScheduleDetailDates.Add(new WoScheduleDetailDate
                        {
                            OrgId = t.OrgId,
                            CreatedDate = now,
                            WorkOrderNo = wo,
                            SpecCode = spec,
                            ModelCode = model,
                            ColorCode = color,
                            PlanDate = pd.PlanDate.Date,
                            QtyPlan = pd.QtyPlan
                        });
                    }
                }
                await db.SaveChangesAsync();

                // Đánh dấu WO_WorkOrder.ScheduleEndDate cho những WO còn mở không có trong đợt schedule hôm nay
                foreach (var kv in existingWos)
                {
                    if (kv.Value == null && !reqWos.Contains(kv.Key))
                    {
                        var updSql = db.Database.IsNpgsql()
                            ? """UPDATE public."WO_WorkOrders" SET "ScheduleEndDate"=@p0, "LogLUDateTime"=@p1, "LogLUBy"=@p2 WHERE upper("WorkOrderNo")=@p3 AND "CreatedDate"<=@p0 AND "ScheduleEndDate" IS NULL"""
                            : """UPDATE "WO_WorkOrders" SET "ScheduleEndDate"=@p0, "LogLUDateTime"=@p1, "LogLUBy"=@p2 WHERE upper("WorkOrderNo")=@p3 AND "CreatedDate"<=@p0 AND "ScheduleEndDate" IS NULL""";
                        await db.Database.ExecuteSqlRawAsync(updSql, today, now, who, kv.Key.ToUpperInvariant());
                    }
                }

                return s;
            });

            return Results.Ok(new { header.ScheduleNo, header.Status, header.CreatedBy, header.CreatedAt, lines = rows.Count });
        }).RequireAuthorization();

        // =========================================================================
        // 10. FrmSearchCar_PayReDiscount — Tìm xe chi trả hoàn chiết khấu đại lý
        // =========================================================================
        app.MapGet("/api/sales/pay-rediscount/search-cars", async (
            AppDbContext db, ITenantContext t, ClaimsPrincipal user,
            string? vin, DateTime? dateFrom, DateTime? dateTo, string? dealerCode) =>
        {
            var (denied, effDealer) = await ScopeDealerFilterAsync(user, db, t.OrgId, dealerCode);
            if (denied != null) return denied;

            var q = from d in db.DealerDealDetails.Where(x => x.OrgId == t.OrgId && x.FlagCurrent == "1")
                    join h in db.DealerDeals.Where(x => x.OrgId == t.OrgId
                        && (x.DealerCodeBuyer == null || x.DealerCodeBuyer == "")
                        && x.CustomerCodeBuyer != null && x.CustomerCodeBuyer != "")
                        on d.DealId equals h.Id
                    select new { d, h };

            if (effDealer != null)
                q = q.Where(x => x.h.DealerCode != null && x.h.DealerCode.ToUpper() == effDealer);
            if (!string.IsNullOrWhiteSpace(vin))
            {
                var vkw = $"%{LikeEsc(vin.Trim().ToUpperInvariant())}%";
                q = q.Where(x => x.d.VIN != null && EF.Functions.Like(x.d.VIN.ToUpper(), vkw, "\\"));
            }
            if (dateFrom.HasValue)
                q = q.Where(x => (x.d.DeliveryDate ?? x.d.CusInvoiceDate ?? x.h.DealDate) >= dateFrom.Value.Date);
            if (dateTo.HasValue)
                q = q.Where(x => (x.d.DeliveryDate ?? x.d.CusInvoiceDate ?? x.h.DealDate) <= dateTo.Value.Date.AddDays(1).AddTicks(-1));

            var usedVins = (await (from l in db.PaymentReqDiscountVins.Where(x => x.OrgId == t.OrgId)
                                   join p in db.PaymentReqDiscounts.Where(x => x.OrgId == t.OrgId && x.Status != "C")
                                       on l.PRDiscountNo equals p.PRDiscountNo
                                   select l.VIN.ToUpper()).AsNoTracking().ToListAsync()).ToHashSet(StringComparer.OrdinalIgnoreCase);

            var raw = await q.OrderByDescending(x => x.d.Id).AsNoTracking().ToListAsync();
            var filtered = raw.Where(x =>
            {
                var v = (x.d.VIN ?? x.d.CarId ?? "").Trim().ToUpperInvariant();
                return v.Length > 0 && !usedVins.Contains(v);
            }).ToList();

            var vins = filtered.Select(x => (x.d.VIN ?? x.d.CarId).Trim().ToUpperInvariant()).Distinct().ToList();
            var vinMap = (await db.CarVinMasters.Where(v => v.OrgId == t.OrgId && vins.Contains(v.VIN.ToUpper())).AsNoTracking().ToListAsync())
                .GroupBy(v => v.VIN, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
            var specs = (await db.CarSpecs.Where(s => s.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(s => s.SpecCode, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
            var doCars = (await db.DeliveryOrderCars.Where(c => c.OrgId == t.OrgId && vins.Contains(c.Vin.ToUpper())).AsNoTracking().ToListAsync())
                .GroupBy(c => c.Vin, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.OrderByDescending(z => z.Id).First(), StringComparer.OrdinalIgnoreCase);
            var smMap = (await db.SalesMen.Where(s => s.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(s => s.SalesManCode, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First().SalesManName, StringComparer.OrdinalIgnoreCase);
            var stMap = (await db.MstDealerSalesTypes.Where(st => st.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(st => st.SalesType, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First().SalesTypeNameVN ?? g.First().SalesTypeName ?? "", StringComparer.OrdinalIgnoreCase);

            var carIds = filtered.Select(x => (vinMap.GetValueOrDefault((x.d.VIN ?? x.d.CarId).Trim().ToUpperInvariant())?.CarId ?? x.d.CarId).Trim().ToUpperInvariant()).Distinct().ToList();
            var pmtRows = carIds.Count == 0
                ? new List<(string CarId, string? GuaranteeNo, string PaymentStatus, decimal Amt, DateTime? PaymentEndDate)>()
                : (await (from pd in db.PmtPaymentDetails.Where(d => d.OrgId == t.OrgId && d.CarId != null && carIds.Contains(d.CarId.ToUpper()))
                          join pm in db.PmtPayments.Where(p => p.OrgId == t.OrgId && (p.PaymentStatus == "A" || p.PaymentStatus == "F"))
                              on pd.PaymentNo equals pm.PaymentNo
                          select new { CarId = pd.CarId!, pd.GuaranteeNo, pm.PaymentStatus, Amt = pd.AmountTotal ?? pd.Amount ?? 0m, pm.PaymentEndDate }).ToListAsync())
                    .Select(x => (x.CarId, x.GuaranteeNo, x.PaymentStatus, x.Amt, x.PaymentEndDate)).ToList();
            var grtRows = carIds.Count == 0
                ? new List<(string Key, decimal GrtValue, DateTime? ApprovedDate)>()
                : (await (from gd in db.BankGuaranteeDtls.Where(g => g.OrgId == t.OrgId && (g.GuaranteeDetailStatus == "A" || g.GuaranteeDetailStatus == "F"))
                          join gh in db.BankGuarantees.Where(g => g.OrgId == t.OrgId && (g.Status == "A" || g.Status == "F")) on gd.GuaranteeId equals gh.Id
                          select new { Key = gd.CarId ?? gd.VIN, gd.GrtValue, gh.ApprovedAt }).ToListAsync())
                    .Select(x => (x.Key, x.GrtValue, ApprovedDate: x.ApprovedAt)).ToList();

            var items = filtered.Select((x, idx) =>
            {
                var v = (x.d.VIN ?? x.d.CarId).Trim().ToUpperInvariant();
                vinMap.TryGetValue(v, out var vm);
                doCars.TryGetValue(v, out var dc);
                var cid = vm?.CarId ?? x.d.CarId ?? v;
                var specCode = vm?.SpecCode ?? "";
                specs.TryGetValue(specCode, out var sp);
                var priceActual = vm?.UnitPriceActual ?? x.d.PriceAFVAT;
                var carPmts = pmtRows.Where(p => string.Equals(p.CarId, cid, StringComparison.OrdinalIgnoreCase)).OrderBy(p => p.PaymentEndDate).ToList();
                var carPmtsF = carPmts.Where(p => p.PaymentStatus == "F").ToList();
                var totalTtcTtblF = carPmtsF.Sum(p => p.Amt);
                DateTime? dutyCompletedDateTtcTtbl = (priceActual > 0 && totalTtcTtblF >= priceActual && carPmtsF.Count > 0)
                    ? carPmtsF.Max(p => p.PaymentEndDate) : null;
                var cocF = carPmtsF.Where(p => string.IsNullOrWhiteSpace(p.GuaranteeNo)).ToList();
                DateTime? cocOnlyCompletedDate = (priceActual > 0 && cocF.Sum(p => p.Amt) >= priceActual && cocF.Count > 0)
                    ? cocF.Max(p => p.PaymentEndDate) : null;
                var cocAF = carPmts.Where(p => string.IsNullOrWhiteSpace(p.GuaranteeNo)).Sum(p => p.Amt);
                var grtAF = grtRows.Where(g => string.Equals(g.Key, cid, StringComparison.OrdinalIgnoreCase) || string.Equals(g.Key, v, StringComparison.OrdinalIgnoreCase)).ToList();
                var dutyDates = carPmts.Where(p => string.IsNullOrWhiteSpace(p.GuaranteeNo) && p.PaymentEndDate.HasValue).Select(p => p.PaymentEndDate!.Value)
                    .Concat(grtAF.Where(g => g.ApprovedDate.HasValue).Select(g => g.ApprovedDate!.Value)).ToList();
                DateTime? dutyCompletedDate = (priceActual > 0 && (cocAF + grtAF.Sum(g => g.GrtValue)) >= priceActual && dutyDates.Count > 0)
                    ? dutyDates.Max() : null;
                var minThreshold = priceActual * (string.Equals(sp?.AssemblyStatus, "CBU", StringComparison.OrdinalIgnoreCase) ? 0.30m : 0.15m);
                DateTime? cmp1Date = null;
                decimal acc = 0m;
                foreach (var p in carPmts.Where(p => string.IsNullOrWhiteSpace(p.GuaranteeNo)))
                {
                    acc += p.Amt;
                    if (priceActual > 0 && acc >= minThreshold && p.PaymentEndDate.HasValue) { cmp1Date = p.PaymentEndDate; break; }
                }

                var sType = x.h.SalesType ?? "";
                return new
                {
                    index = idx + 1,
                    carId = cid,
                    vin = v,
                    dealerCode = x.h.DealerCode ?? "",
                    specCode,
                    specDescription = sp?.SpecDesc ?? "",
                    salesType = sType,
                    salesTypeName = stMap.GetValueOrDefault(sType, sType),
                    deliveryOutDate = dc?.DeliveryOutDate,
                    deliveryEndDate = dc?.DeliveryEndDate,
                    deliveryDate = x.d.DeliveryDate,
                    dlrContractNo = x.h.DlrContractNo ?? dc?.DlrCtrNo ?? "",
                    smName = !string.IsNullOrWhiteSpace(x.h.SalesManCode) ? smMap.GetValueOrDefault(x.h.SalesManCode!, x.h.SalesManCode!) : "",
                    cusInvoiceDate = x.d.CusInvoiceDate,
                    unitPriceActual = priceActual,
                    dutyCompletedDateTTC_TTBL = dutyCompletedDateTtcTtbl,
                    dutyCompletedDate,
                    cocOnly_CompletedDate = cocOnlyCompletedDate,
                    cmp1_PaymentEndDate_CBU30_CKD15 = cmp1Date
                };
            }).ToList();

            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();

        // =========================================================================
        // 11. FrmNewDlr_PDIRequest2 — Đại lý tạo yêu cầu PDI xe v2 (gắn CtrCarId)
        // =========================================================================
        app.MapGet("/api/sales/dlr-pdi-req2/gen-no", async (
            AppDbContext db, ITenantContext t, ClaimsPrincipal user, string? dealerCode) =>
        {
            var (denied, effDealer) = await ScopeDealerFilterAsync(user, db, t.OrgId, dealerCode);
            if (denied != null) return denied;

            var nextNo = "PDIR" + DateTime.Now.ToString("yyMMddHHmmss");

            var doCarsQuery = from dc in db.DeliveryOrderCars.Where(c => c.OrgId == t.OrgId && c.ConfirmStatus == "F")
                              join doHdr in db.DeliveryOrders.Where(o => o.OrgId == t.OrgId) on dc.DoId equals doHdr.Id
                              select new { dc, DealerCode = dc.DealerCode ?? doHdr.DealerCode };
            if (effDealer != null)
                doCarsQuery = doCarsQuery.Where(x => x.DealerCode.ToUpper() == effDealer);

            var activePdiVins = (await db.DlrPdiRequestDetails
                .Where(d => d.OrgId == t.OrgId && d.VIN != null && d.DlrPDIReqDtlStatus != "R")
                .Select(d => d.VIN!.ToUpper()).ToListAsync()).ToHashSet(StringComparer.OrdinalIgnoreCase);

            var confirmedList = await doCarsQuery.OrderByDescending(x => x.dc.Id).AsNoTracking().ToListAsync();
            var candidateVinKeys = confirmedList.Where(x => !string.IsNullOrWhiteSpace(x.dc.Vin)).Select(x => x.dc.Vin.ToUpperInvariant()).Distinct().ToList();
            var activeVinMap = (await db.CarVinMasters.Where(v => v.OrgId == t.OrgId && candidateVinKeys.Contains(v.VIN.ToUpper()) && (v.FlagActive == null || v.FlagActive == "1")).AsNoTracking().ToListAsync())
                .GroupBy(v => v.VIN, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

            var eligibleVins = confirmedList
                .Where(x => !string.IsNullOrWhiteSpace(x.dc.Vin)
                    && !activePdiVins.Contains(x.dc.Vin)
                    && activeVinMap.TryGetValue(x.dc.Vin, out var vm)
                    && (string.IsNullOrWhiteSpace(vm.DealerCode) || string.Equals(vm.DealerCode, x.DealerCode, StringComparison.OrdinalIgnoreCase)))
                .GroupBy(x => x.dc.Vin.ToUpperInvariant())
                .Select(g => g.First())
                .ToList();

            var vinKeys = eligibleVins.Select(x => x.dc.Vin.ToUpperInvariant()).ToList();
            var vinMap = (await db.CarVinMasters.Where(v => v.OrgId == t.OrgId && vinKeys.Contains(v.VIN.ToUpper())).AsNoTracking().ToListAsync())
                .GroupBy(v => v.VIN, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
            var specs = (await db.CarSpecs.Where(s => s.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(s => s.SpecCode, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First().SpecDesc ?? "", StringComparer.OrdinalIgnoreCase);
            var models = (await db.CarModelStds.Where(m => m.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(m => m.ModelCode, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First().ModelName ?? "", StringComparer.OrdinalIgnoreCase);
            var colors = (await db.MstCarColors.Where(c => c.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(c => $"{c.ModelCode}|{c.ColorCode}", StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

            var availableCars = eligibleVins.Select(x =>
            {
                vinMap.TryGetValue(x.dc.Vin, out var vm);
                var mc = vm?.ModelCode ?? x.dc.ModelCode ?? "";
                var sc = vm?.SpecCode ?? "";
                var cc = vm?.ColorCode ?? x.dc.ColorCode ?? "";
                colors.TryGetValue($"{mc}|{cc}", out var col);
                return new
                {
                    vin = x.dc.Vin,
                    dealerCode = x.DealerCode,
                    modelCode = mc,
                    modelName = models.GetValueOrDefault(mc, ""),
                    specCode = sc,
                    specDesc = specs.GetValueOrDefault(sc, ""),
                    colorCode = cc,
                    colorNameVn = col?.ColorExtNameVN ?? "",
                    dlrContractNo = x.dc.DlrCtrNo ?? ""
                };
            }).ToList();

            return Results.Ok(new { dlrPdiReqNo = nextNo, createdDate = DateTime.Now, dealerCode = effDealer ?? "", availableCars });
        }).RequireAuthorization();

        app.MapGet("/api/sales/dlr-pdi-req2/contract-cars", async (
            AppDbContext db, ITenantContext t, ClaimsPrincipal user,
            string? modelCode, string? specCode, string? colorCode, string? dlrContractNo, string? dealerCode) =>
        {
            var (denied, effDealer) = await ScopeDealerFilterAsync(user, db, t.OrgId, dealerCode);
            if (denied != null) return denied;

            var q = from cc in db.DlrContractCars.Where(x => x.OrgId == t.OrgId && x.FlagCancel == "0" && x.FlagDelivery == "0")
                    join ctr in db.DlrContracts.Where(x => x.OrgId == t.OrgId && x.Status == "A")
                        on cc.DlrContractNo equals ctr.DlrContractNo
                    select new { cc, ctr };

            if (effDealer != null)
                q = q.Where(x => x.ctr.DealerCode.ToUpper() == effDealer);
            if (!string.IsNullOrWhiteSpace(dlrContractNo))
            {
                var cno = dlrContractNo.Trim().ToUpperInvariant();
                q = q.Where(x => x.cc.DlrContractNo.ToUpper() == cno);
            }
            if (!string.IsNullOrWhiteSpace(modelCode))
            {
                var mc = modelCode.Trim().ToUpperInvariant();
                q = q.Where(x => x.cc.ModelCode != null && x.cc.ModelCode.ToUpper() == mc);
            }
            if (!string.IsNullOrWhiteSpace(specCode))
            {
                var sc = specCode.Trim().ToUpperInvariant();
                q = q.Where(x => x.cc.SpecCode != null && x.cc.SpecCode.ToUpper() == sc);
            }
            if (!string.IsNullOrWhiteSpace(colorCode))
            {
                var cl = colorCode.Trim().ToUpperInvariant();
                q = q.Where(x => x.cc.ColorCode != null && x.cc.ColorCode.ToUpper() == cl);
            }

            var items = await q.OrderBy(x => x.cc.CtrCarId)
                .Select(x => new
                {
                    x.cc.CtrCarId,
                    x.cc.DlrContractNo,
                    x.cc.ModelCode,
                    x.cc.SpecCode,
                    x.cc.ColorCode,
                    x.cc.DlvExpectedDate,
                    customerName = x.ctr.CustomerName,
                    x.ctr.DealerCode
                }).ToListAsync();

            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();

        app.MapPost("/api/sales/dlr-pdi-req2/create", async (
            SalesNewDlrPdiReq2Dto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            var dealerCode = (dto.DealerCode ?? "").Trim().ToUpperInvariant();
            if (dealerCode.Length == 0)
            {
                dealerCode = await ResolveDealerScopeAsync(user, db, t.OrgId) ?? "";
            }
            if (dealerCode.Length == 0)
                return Err("ErrHTC.CommonAppData_MstDealerNotFound", "Thiếu mã đại lý DealerCode.");

            if (await CheckDealerAccessAsync(user, db, t.OrgId, dealerCode) is { } denied) return denied;

            var dlr = await db.Dealers.FirstOrDefaultAsync(d => d.OrgId == t.OrgId && d.DealerCode.ToUpper() == dealerCode);
            if (dlr == null)
                return Err("ErrHTC.CommonAppData_MstDealerNotFound", $"Không tìm thấy đại lý '{dealerCode}'.");
            if ((dlr.FlagActive ?? dlr.Status) == "0")
                return Err("ErrHTC.CommonAppData_MstDealerInvalidFlagActive", $"Đại lý '{dealerCode}' đã ngừng hoạt động.");

            var cars = (dto.Cars ?? new()).Where(c => !string.IsNullOrWhiteSpace(c.VIN)).ToList();
            if (cars.Count == 0)
                return Err("ErrHTC.DlrPDIRequestCreate_TableDetailBeBlank", "Chưa chọn xe nào cho yêu cầu PDI.");

            var dupVin = cars.GroupBy(c => c.VIN!.Trim().ToUpperInvariant()).FirstOrDefault(g => g.Count() > 1);
            if (dupVin != null)
                return Err("ErrHTC.DlrPDIRequestCreate_DuplicateKeyDetail", $"VIN '{dupVin.Key}' bị trùng.");

            var dupCtr = cars.Where(c => !string.IsNullOrWhiteSpace(c.CtrCarId))
                .GroupBy(c => c.CtrCarId!.Trim().ToUpperInvariant()).FirstOrDefault(g => g.Count() > 1);
            if (dupCtr != null)
                return Err("ErrHTC.DlrPDIRequestCreate_DuplicateCtrCarId", $"CtrCarId '{dupCtr.Key}' bị trùng.");

            var now = DateTime.Now;
            var who = CurrentUser(user);
            var reqNo = string.IsNullOrWhiteSpace(dto.DlrPdiReqNo)
                ? "PDIR" + now.ToString("yyMMddHHmmss")
                : dto.DlrPdiReqNo.Trim().ToUpperInvariant();
            if (reqNo.Length < 5)
                return Err("ErrHTC.DlrPDIRequestCreate_InvalidDlrPDIReqNo", "Số yêu cầu PDI phải có ít nhất 5 ký tự.");

            var flagAcc = string.Equals(dto.FlagAccessory, "1", StringComparison.Ordinal) ? "1" : "0";

            var (errCode, errMsg, created) = await RunInTxAsync(db, async () =>
            {
                if (await db.DlrPdiRequests.AnyAsync(r => r.OrgId == t.OrgId && r.DlrPdiReqNo == reqNo))
                    return ("ErrHTC.CommonAppData_PDIRequestFound", $"Yêu cầu PDI '{reqNo}' đã tồn tại.", (DlrPdiRequest?)null);

                var vinKeys = cars.Select(c => c.VIN!.Trim().ToUpperInvariant()).ToList();
                var vinRows = (await db.CarVinMasters.Where(v => v.OrgId == t.OrgId && vinKeys.Contains(v.VIN.ToUpper())).ToListAsync())
                    .GroupBy(v => v.VIN, StringComparer.OrdinalIgnoreCase)
                    .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

                var confirmedDoVins = (await (from dc in db.DeliveryOrderCars.Where(x => x.OrgId == t.OrgId && vinKeys.Contains(x.Vin.ToUpper()) && x.ConfirmStatus == "F")
                                              join dh in db.DeliveryOrders.Where(o => o.OrgId == t.OrgId) on dc.DoId equals dh.Id
                                              select new { dc.Vin, DealerCode = dc.DealerCode ?? dh.DealerCode }).ToListAsync())
                    .Where(x => string.Equals(x.DealerCode, dealerCode, StringComparison.OrdinalIgnoreCase))
                    .Select(x => x.Vin.ToUpperInvariant())
                    .ToHashSet(StringComparer.OrdinalIgnoreCase);

                var activePdiVins = (await db.DlrPdiRequestDetails
                    .Where(d => d.OrgId == t.OrgId && d.VIN != null && vinKeys.Contains(d.VIN.ToUpper()) && d.DlrPDIReqDtlStatus != "R")
                    .Select(d => d.VIN!.ToUpper()).ToListAsync()).ToHashSet(StringComparer.OrdinalIgnoreCase);

                var ctrCarIds = cars.Where(c => !string.IsNullOrWhiteSpace(c.CtrCarId)).Select(c => c.CtrCarId!.Trim()).ToList();
                var ctrCars = ctrCarIds.Count == 0
                    ? new Dictionary<string, DlrContractCar>(StringComparer.OrdinalIgnoreCase)
                    : (await db.DlrContractCars.Where(c => c.OrgId == t.OrgId && ctrCarIds.Contains(c.CtrCarId)).ToListAsync())
                        .GroupBy(c => c.CtrCarId, StringComparer.OrdinalIgnoreCase)
                        .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
                var ctrNos = ctrCars.Values.Select(c => c.DlrContractNo).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                var activeContracts = (await db.DlrContracts.Where(c => c.OrgId == t.OrgId && ctrNos.Contains(c.DlrContractNo)).ToListAsync())
                    .GroupBy(c => c.DlrContractNo, StringComparer.OrdinalIgnoreCase)
                    .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
                var ctrDetailsByNo = (await db.DlrContractDetails.Where(d => d.OrgId == t.OrgId && d.DlrContractNo != null && ctrNos.Contains(d.DlrContractNo)).ToListAsync())
                    .GroupBy(d => d.DlrContractNo!, StringComparer.OrdinalIgnoreCase)
                    .ToDictionary(g => g.Key, g => g.ToList(), StringComparer.OrdinalIgnoreCase);

                foreach (var c in cars)
                {
                    var v = c.VIN!.Trim().ToUpperInvariant();
                    if (!vinRows.TryGetValue(v, out var vm))
                        return ("ErrHTC.CommonAppData_CarVINNotFound", $"VIN '{v}' không tồn tại trong hệ thống.", (DlrPdiRequest?)null);
                    if ((vm.FlagActive ?? "1") != "1")
                        return ("ErrHTC.CmApp_DealerSales_CarInvalidFlagActive", $"VIN '{v}' đã bị hủy / ngừng hoạt động.", (DlrPdiRequest?)null);
                    if (!string.IsNullOrWhiteSpace(vm.DealerCode) && !string.Equals(vm.DealerCode, dealerCode, StringComparison.OrdinalIgnoreCase))
                        return ("ErrHTC.CmApp_DealerSales_CannotProcessDealWithAnotherDealer", $"VIN '{v}' thuộc đại lý '{vm.DealerCode}', không thuộc '{dealerCode}'.", (DlrPdiRequest?)null);
                    if (!confirmedDoVins.Contains(v))
                        return ("ErrHTC.CmApp_DealerSales_CarInvalidCDODConfirmStatus", $"VIN '{v}' chưa hoàn tất xác nhận giao xe (ConfirmStatus='F') cho đại lý '{dealerCode}'.", (DlrPdiRequest?)null);
                    if (activePdiVins.Contains(v))
                        return ("ErrHTC.DlrPDIRequestCreate_DuplicateKeyDetail", $"VIN '{v}' đang thuộc yêu cầu PDI khác chưa từ chối.", (DlrPdiRequest?)null);

                    if (string.IsNullOrWhiteSpace(c.CtrCarId))
                        return ("ErrHTC.DlrPDIRequestCreate_InvalidCtrCarId", $"VIN '{v}': bắt buộc chọn CtrCarId của hợp đồng bán lẻ.", (DlrPdiRequest?)null);
                    if (!ctrCars.TryGetValue(c.CtrCarId.Trim(), out var cc))
                        return ("ErrHTC.DlrPDIRequestCreate_InvalidCtrCarId", $"CtrCarId '{c.CtrCarId}' không tồn tại.", (DlrPdiRequest?)null);
                    if (string.IsNullOrWhiteSpace(cc.DlrContractNo)
                        || (!string.IsNullOrWhiteSpace(c.DlrContractNo) && !string.Equals(cc.DlrContractNo, c.DlrContractNo.Trim(), StringComparison.OrdinalIgnoreCase)))
                        return ("ErrHTC.DlrPDIRequestCreate_InvalidDlrContractNo", $"CtrCarId '{c.CtrCarId}' không thuộc HĐ '{c.DlrContractNo}'.", (DlrPdiRequest?)null);
                    if (!activeContracts.TryGetValue(cc.DlrContractNo, out var hdrCtr)
                        || hdrCtr.Status != "A"
                        || !string.Equals(hdrCtr.DealerCode, dealerCode, StringComparison.OrdinalIgnoreCase))
                        return ("ErrHTC.DlrPDIRequestCreate_InvalidDlrContractNo", $"Hợp đồng '{cc.DlrContractNo}' chưa duyệt ('A') hoặc không thuộc đại lý '{dealerCode}'.", (DlrPdiRequest?)null);
                    if (cc.FlagCancel != "0" || cc.FlagDelivery != "0")
                        return ("ErrHTC.DlrPDIRequestCreate_InputDetailNotInDlrContract", $"CtrCarId '{c.CtrCarId}' đã hủy hoặc đã giao.", (DlrPdiRequest?)null);

                    var vmModel = vm.ModelCode ?? "";
                    var vmActualSpec = vm.ActualSpec ?? vm.SpecCode ?? "";
                    var vmColor = vm.ColorCode ?? "";
                    var matchDtl = ctrDetailsByNo.GetValueOrDefault(cc.DlrContractNo, new List<DlrContractDetail>())
                        .Any(d => string.Equals(d.ModelCode, vmModel, StringComparison.OrdinalIgnoreCase)
                            && string.Equals(d.SpecCode ?? "", vmActualSpec, StringComparison.OrdinalIgnoreCase)
                            && string.Equals(d.ColorCode ?? "", vmColor, StringComparison.OrdinalIgnoreCase));
                    var matchCtrCar = string.Equals(cc.ModelCode ?? "", vmModel, StringComparison.OrdinalIgnoreCase)
                        && string.Equals(cc.SpecCode ?? "", vmActualSpec, StringComparison.OrdinalIgnoreCase)
                        && string.Equals(cc.ColorCode ?? "", vmColor, StringComparison.OrdinalIgnoreCase);
                    if (!matchDtl && !matchCtrCar)
                        return ("ErrHTC.DlrPDIRequestCreate_InputDetailNotInDlrContract",
                            $"VIN '{v}' ({vmModel}/{vmActualSpec}/{vmColor}) không khớp Model/ActualSpec/ColorCode trên hợp đồng '{cc.DlrContractNo}'.",
                            (DlrPdiRequest?)null);
                }

                var req = new DlrPdiRequest
                {
                    OrgId = t.OrgId,
                    DlrPdiReqNo = reqNo,
                    DealerCode = dealerCode,
                    Status = "P",
                    FlagAccessory = flagAcc,
                    Remark = dto.Remark?.Trim(),
                    CreatedAt = now,
                    CreatedDate = now,
                    CreatedBy = who
                };
                db.DlrPdiRequests.Add(req);
                await db.SaveChangesAsync();

                foreach (var c in cars)
                {
                    var cc = !string.IsNullOrWhiteSpace(c.CtrCarId) ? ctrCars.GetValueOrDefault(c.CtrCarId.Trim()) : null;
                    db.DlrPdiRequestDetails.Add(new DlrPdiRequestDetail
                    {
                        OrgId = t.OrgId,
                        DlrPdiReqId = req.Id,
                        VIN = c.VIN!.Trim().ToUpperInvariant(),
                        CtrCarId = cc?.CtrCarId ?? c.CtrCarId?.Trim(),
                        DlrContractNo = cc?.DlrContractNo ?? c.DlrContractNo?.Trim(),
                        RONo = null,
                        ROCreatedDate = null,
                        ROStatus = "NORE",
                        DlrPDIReqDtlStatus = "P"
                    });
                }
                await db.SaveChangesAsync();
                return ((string?)null, (string?)null, req);
            });

            if (errCode != null) return Err(errCode, errMsg!);
            return Results.Ok(new { created!.DlrPdiReqNo, created.DealerCode, created.Status, created.FlagAccessory, cars = cars.Count, created.CreatedDate });
        }).RequireAuthorization();

        // =========================================================================
        // 12. FrmPrintRedeem — In & kiểm tra đề nghị giải chấp xe (RD_ReqRedeem)
        // =========================================================================
        app.MapGet("/api/sales/redeem-print", async (
            AppDbContext db, ITenantContext t, ClaimsPrincipal user,
            string? reqDMNo, string? mortageBankCode, string? dmReqDtlStatus, string? typeDMReq, string? dealerCode) =>
        {
            var (denied, effDealer) = await ScopeDealerFilterAsync(user, db, t.OrgId, dealerCode);
            if (denied != null) return denied;

            var q = db.RedeemRequests.Where(r => r.OrgId == t.OrgId);
            if (effDealer != null)
                q = q.Where(r => r.DealerCode != null && r.DealerCode.ToUpper() == effDealer);
            if (!string.IsNullOrWhiteSpace(reqDMNo))
            {
                var rkw = $"%{LikeEsc(reqDMNo.Trim().ToUpperInvariant())}%";
                q = q.Where(r => EF.Functions.Like(r.ReqRedeemNo.ToUpper(), rkw, "\\"));
            }
            if (!string.IsNullOrWhiteSpace(mortageBankCode))
            {
                var bk = mortageBankCode.Trim().ToUpperInvariant();
                q = q.Where(r => db.RedeemRequestLines.Any(l => l.OrgId == t.OrgId && l.RequestId == r.Id && l.MortageBankCode != null && l.MortageBankCode.ToUpper() == bk));
            }
            if (!string.IsNullOrWhiteSpace(dmReqDtlStatus))
            {
                var st = dmReqDtlStatus.Trim().ToUpperInvariant();
                q = q.Where(r => db.RedeemRequestLines.Any(l => l.OrgId == t.OrgId && l.RequestId == r.Id && l.DMReqDtlStatus.ToUpper() == st));
            }
            if (!string.IsNullOrWhiteSpace(typeDMReq))
            {
                var tp = typeDMReq.Trim().ToUpperInvariant();
                q = q.Where(r => db.RedeemRequestLines.Any(l => l.OrgId == t.OrgId && l.RequestId == r.Id && l.RedeemType.ToUpper() == tp));
            }

            var headers = await q.OrderByDescending(r => r.Id).AsNoTracking().ToListAsync();
            var ids = headers.Select(h => h.Id).ToList();
            var lines = ids.Count == 0
                ? new List<RedeemRequestLine>()
                : await db.RedeemRequestLines.Where(l => l.OrgId == t.OrgId && ids.Contains(l.RequestId)).AsNoTracking().ToListAsync();
            var aggMap = lines.GroupBy(l => l.RequestId)
                .ToDictionary(g => g.Key, g => new
                {
                    cars = g.Count(),
                    pending = g.Count(x => x.DMReqDtlStatus == "P"),
                    banks = g.Where(x => !string.IsNullOrWhiteSpace(x.MortageBankCode)).Select(x => x.MortageBankCode!).Distinct().ToList()
                });

            var items = headers.Select((h, idx) =>
            {
                aggMap.TryGetValue(h.Id, out var agg);
                return new
                {
                    index = idx + 1,
                    reqDMNo = h.ReqRedeemNo,
                    h.DealerCode,
                    h.Status,
                    createdDate = h.CreatedDate ?? h.CreatedAt,
                    h.CreatedBy,
                    h.Note,
                    cars = agg?.cars ?? 0,
                    carsPending = agg?.pending ?? 0,
                    banks = agg?.banks ?? new List<string>()
                };
            }).ToList();

            var mortageBanks = await db.MstBanks.Where(b => b.OrgId == t.OrgId && b.FlagMortageBank == "1")
                .Select(b => new { b.BankCode, b.BankName }).ToListAsync();

            return Results.Ok(new { count = items.Count, items, mortageBanks });
        }).RequireAuthorization();

        app.MapGet("/api/sales/redeem-print/{no}", async (
            string no, AppDbContext db, ITenantContext t, ClaimsPrincipal user,
            string? mortageBankCode, string? dmReqDtlStatus) =>
        {
            var key = no.Trim().ToUpperInvariant();
            var h = await db.RedeemRequests.FirstOrDefaultAsync(r => r.OrgId == t.OrgId && r.ReqRedeemNo.ToUpper() == key);
            if (h == null)
                return Err("ErrHTC.RD_ReqRedeem_CheckDB_NotFound", $"Không tìm thấy đề nghị giải chấp '{key}'.", 404);

            if (!string.IsNullOrWhiteSpace(h.DealerCode))
            {
                if (await CheckDealerAccessAsync(user, db, t.OrgId, h.DealerCode) is { } denied) return denied;
            }

            var lq = db.RedeemRequestLines.Where(l => l.OrgId == t.OrgId && l.RequestId == h.Id);
            if (!string.IsNullOrWhiteSpace(mortageBankCode))
            {
                var bk = mortageBankCode.Trim().ToUpperInvariant();
                lq = lq.Where(l => l.MortageBankCode != null && l.MortageBankCode.ToUpper() == bk);
            }
            if (!string.IsNullOrWhiteSpace(dmReqDtlStatus))
            {
                var st = dmReqDtlStatus.Trim().ToUpperInvariant();
                lq = lq.Where(l => l.DMReqDtlStatus.ToUpper() == st);
            }

            var lines = await lq.OrderBy(l => l.Id).AsNoTracking().ToListAsync();
            var vins = lines.Where(l => !string.IsNullOrWhiteSpace(l.VIN)).Select(l => l.VIN!.ToUpperInvariant()).Distinct().ToList();
            var vinMap = (await db.CarVinMasters.Where(v => v.OrgId == t.OrgId && vins.Contains(v.VIN.ToUpper())).AsNoTracking().ToListAsync())
                .GroupBy(v => v.VIN, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
            var specs = (await db.CarSpecs.Where(s => s.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(s => s.SpecCode, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First().SpecDesc ?? "", StringComparer.OrdinalIgnoreCase);
            var dealers = (await db.Dealers.Where(d => d.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(d => d.DealerCode, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First().DealerName, StringComparer.OrdinalIgnoreCase);

            var grtRows = vins.Count == 0
                ? new List<(string VIN, string GuaranteeNo, string BankCode, string BankCodeMonitor)>()
                : (await (from gd in db.BankGuaranteeDtls.Where(x => x.OrgId == t.OrgId && vins.Contains(x.VIN.ToUpper()))
                          join g in db.BankGuarantees.Where(x => x.OrgId == t.OrgId) on gd.GuaranteeId equals g.Id
                          select new { gd.VIN, g.GuaranteeNo, g.BankCode, g.BankCodeMonitor }).ToListAsync())
                    .Select(x => (x.VIN, x.GuaranteeNo, x.BankCode, x.BankCodeMonitor)).ToList();
            var grtMap = grtRows.GroupBy(x => x.VIN, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

            var docStatusMap = vins.Count == 0
                ? new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                : (await db.CarDocRequestCars.Where(c => c.OrgId == t.OrgId && vins.Contains(c.CarId.ToUpper()))
                    .Select(c => new { c.CarId, c.DRDtlStatus, c.Id }).ToListAsync())
                    .GroupBy(c => c.CarId, StringComparer.OrdinalIgnoreCase)
                    .ToDictionary(g => g.Key, g => g.OrderByDescending(z => z.Id).First().DRDtlStatus ?? "", StringComparer.OrdinalIgnoreCase);

            var items = lines.Select((l, idx) =>
            {
                var v = l.VIN ?? "";
                vinMap.TryGetValue(v, out var vm);
                grtMap.TryGetValue(v, out var grt);
                var acSpec = vm?.ActualSpec ?? vm?.SpecCode ?? "";
                var dc = l.DealerCode ?? h.DealerCode ?? vm?.DealerCode ?? "";
                var typeLabel = string.Equals(l.RedeemType, "GUARANTEE", StringComparison.OrdinalIgnoreCase) ? "Bảo lãnh" : "Trực tiếp";
                return new
                {
                    index = idx + 1,
                    reqDMNo = h.ReqRedeemNo,
                    vin = v,
                    carId = l.CarId ?? vm?.CarId ?? "",
                    dealerCode = dc,
                    dealerName = dealers.GetValueOrDefault(dc, ""),
                    typeDMReq = l.RedeemType,
                    typeDMReqLabel = typeLabel,
                    mortageBankCode = l.MortageBankCode ?? vm?.MortageBankCode ?? "",
                    pgBankCode = grt.BankCode ?? "",
                    pgBankCodeMonitor = grt.BankCodeMonitor ?? "",
                    guaranteeNo = grt.GuaranteeNo ?? "",
                    coNo = vm?.CONo ?? "",
                    cqNo = vm?.CQNo ?? "",
                    declarationNo = vm?.DeclarationNo ?? "",
                    cvDocumentsStatus = vm?.DocumentsStatus ?? "",
                    engineNo = vm?.EngineNo ?? "",
                    acSpecDescription = specs.GetValueOrDefault(acSpec, ""),
                    l.DRListCode,
                    drDtlStatus = docStatusMap.GetValueOrDefault(v, docStatusMap.GetValueOrDefault(l.CarId ?? "", "")),
                    l.ReqRMNo,
                    l.DMReqDtlStatus,
                    cdrlCreatedDate = l.CDRLCreatedDate,
                    rrrCreatedDate = h.CreatedDate ?? h.CreatedAt,
                    approveDate = l.ApprovedDate,
                    approvedBy = l.ApprovedBy
                };
            }).ToList();

            return Results.Ok(new
            {
                header = new { reqDMNo = h.ReqRedeemNo, h.DealerCode, h.Status, createdDate = h.CreatedDate ?? h.CreatedAt, h.CreatedBy, h.Note },
                count = items.Count,
                items
            });
        }).RequireAuthorization();

        // =========================================================================
        // 13. FrmSearchVinForRedeem — Tra cứu VIN đủ điều kiện giải chấp
        // =========================================================================
        app.MapGet("/api/sales/redeem-search-vins", async (
            AppDbContext db, ITenantContext t, ClaimsPrincipal user,
            string? vin, string? mortageBankCode, DateTime? docReqDateFrom, DateTime? docReqDateTo, string? dealerCode) =>
        {
            var (denied, effDealer) = await ScopeDealerFilterAsync(user, db, t.OrgId, dealerCode);
            if (denied != null) return denied;

            var activeRedeemVins = (await db.RedeemRequestLines
                .Where(l => l.OrgId == t.OrgId && l.VIN != null && l.DMReqDtlStatus != "R" && l.DMReqDtlStatus != "C")
                .Select(l => l.VIN!.ToUpper()).ToListAsync()).ToHashSet(StringComparer.OrdinalIgnoreCase);

            var q = from v in db.CarVinMasters.Where(v => v.OrgId == t.OrgId
                        && v.MortageBankCode != null && v.MortageBankCode != "" && v.MortageBankCode.ToUpper() != "HTC.HO")
                    join cdr in db.CarDocRequestCars.Where(c => c.OrgId == t.OrgId && (c.DRDtlStatus == "A1" || c.DRDtlStatus == "A2"))
                        on v.VIN equals cdr.CarId
                    join cdrh in db.CarDocRequests.Where(h => h.OrgId == t.OrgId && h.Status != "R" && h.Status != "C")
                        on cdr.RequestId equals cdrh.Id
                    select new { vm = v, cdr, cdrh };

            if (effDealer != null)
                q = q.Where(x => x.cdrh.DealerCode != null && x.cdrh.DealerCode.ToUpper() == effDealer);
            if (!string.IsNullOrWhiteSpace(vin))
            {
                var vkw = $"%{LikeEsc(vin.Trim().ToUpperInvariant())}%";
                q = q.Where(x => EF.Functions.Like(x.vm.VIN.ToUpper(), vkw, "\\"));
            }
            if (!string.IsNullOrWhiteSpace(mortageBankCode))
            {
                var bk = mortageBankCode.Trim().ToUpperInvariant();
                q = q.Where(x => x.vm.MortageBankCode != null && x.vm.MortageBankCode.ToUpper() == bk);
            }
            if (docReqDateFrom.HasValue)
                q = q.Where(x => x.cdrh.CreatedAt >= docReqDateFrom.Value.Date);
            if (docReqDateTo.HasValue)
                q = q.Where(x => x.cdrh.CreatedAt <= docReqDateTo.Value.Date.AddDays(1).AddTicks(-1));

            var joinedRows = (await q.OrderByDescending(x => x.cdr.Id).AsNoTracking().ToListAsync())
                .Where(x => !activeRedeemVins.Contains(x.vm.VIN))
                .GroupBy(x => x.vm.VIN, StringComparer.OrdinalIgnoreCase)
                .Select(g => g.First())
                .ToList();
            var vins = joinedRows.Select(x => x.vm.VIN.ToUpperInvariant()).Distinct().ToList();

            var specs = (await db.CarSpecs.Where(s => s.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(s => s.SpecCode, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First().SpecDesc ?? "", StringComparer.OrdinalIgnoreCase);

            var grtMap = vins.Count == 0
                ? new Dictionary<string, (string GuaranteeNo, string BankCode, string BankCodeMonitor, DateTime? DateExpired)>(StringComparer.OrdinalIgnoreCase)
                : (await (from gd in db.BankGuaranteeDtls.Where(x => x.OrgId == t.OrgId && vins.Contains(x.VIN.ToUpper()))
                          join g in db.BankGuarantees.Where(x => x.OrgId == t.OrgId && x.Status != "R" && x.Status != "C") on gd.GuaranteeId equals g.Id
                          select new { gd.VIN, g.GuaranteeNo, g.BankCode, g.BankCodeMonitor, DateExpired = gd.DateExpired ?? g.DateExpired, gd.Id }).ToListAsync())
                    .GroupBy(x => x.VIN, StringComparer.OrdinalIgnoreCase)
                    .ToDictionary(g => g.Key, g =>
                    {
                        var top = g.OrderByDescending(z => z.Id).First();
                        return (top.GuaranteeNo, top.BankCode, top.BankCodeMonitor, top.DateExpired);
                    }, StringComparer.OrdinalIgnoreCase);

            var tmMap = vins.Count == 0
                ? new Dictionary<string, (string MinutesNo, string DtlStatus)>(StringComparer.OrdinalIgnoreCase)
                : (await (from tc in db.TransportMinutesCars.Where(x => x.OrgId == t.OrgId && vins.Contains(x.Vin.ToUpper()))
                          join tm in db.TransportMinutes.Where(x => x.OrgId == t.OrgId) on tc.MinutesId equals tm.Id
                          select new { tc.Vin, MinutesNo = tm.TransportMinutesNo, tc.DtlStatus, tc.Id }).ToListAsync())
                    .GroupBy(x => x.Vin, StringComparer.OrdinalIgnoreCase)
                    .ToDictionary(g => g.Key, g =>
                    {
                        var top = g.OrderByDescending(z => z.Id).First();
                        return (top.MinutesNo, top.DtlStatus);
                    }, StringComparer.OrdinalIgnoreCase);

            var today = DateTime.Today;
            var items = joinedRows.Select((row, idx) =>
            {
                var vm = row.vm;
                grtMap.TryGetValue(vm.VIN, out var grt);
                tmMap.TryGetValue(vm.VIN, out var tm);
                var sc = vm.SpecCode ?? "";
                var ac = vm.ActualSpec ?? sc;
                int? remainDays = grt.DateExpired.HasValue ? (int)(grt.DateExpired.Value.Date - today).TotalDays : null;
                return new
                {
                    index = idx + 1,
                    vin = vm.VIN,
                    carId = vm.CarId ?? vm.VIN,
                    modelCode = vm.ModelCode ?? "",
                    specCode = sc,
                    specDescription = specs.GetValueOrDefault(sc, ""),
                    actualSpec = ac,
                    acSpecDescription = specs.GetValueOrDefault(ac, ""),
                    engineNo = vm.EngineNo ?? "",
                    coNo = vm.CONo ?? "",
                    cqNo = vm.CQNo ?? "",
                    declarationNo = vm.DeclarationNo ?? "",
                    cvDocumentsStatus = vm.DocumentsStatus ?? "",
                    drFullDocDate = vm.DRFullDocDate,
                    mortageBankCode = vm.MortageBankCode ?? "",
                    guaranteeNo = grt.GuaranteeNo ?? "",
                    pgBankCode = grt.BankCode ?? "",
                    pgBankCodeMonitor = grt.BankCodeMonitor ?? "",
                    ngayConLaiBL = remainDays,
                    drListCode = row.cdrh.RequestNo,
                    typeCRR = row.cdrh.TypeCRR,
                    drDtlStatus = row.cdr.DRDtlStatus ?? "",
                    dealerCode = !string.IsNullOrWhiteSpace(row.cdrh.DealerCode) ? row.cdrh.DealerCode : (vm.DealerCode ?? ""),
                    bbbgNo = tm.MinutesNo ?? "",
                    bbbgStatus = tm.DtlStatus ?? ""
                };
            }).ToList();

            var mortageBanks = await db.MstBanks.Where(b => b.OrgId == t.OrgId && b.FlagMortageBank == "1")
                .Select(b => new { b.BankCode, b.BankName }).ToListAsync();

            return Results.Ok(new { count = items.Count, items, mortageBanks });
        }).RequireAuthorization();

        // =========================================================================
        // 14. FrmPrintBarCode — In mã vạch VIN xe (Logistics Barcode Print)
        // =========================================================================
        app.MapGet("/api/sales/print-barcode/vins", async (
            AppDbContext db, ITenantContext t, ClaimsPrincipal user,
            string? vin, string? modelCode, string? storageCode, string? vinsCsv, string? dealerCode) =>
        {
            var (denied, effDealer) = await ScopeDealerFilterAsync(user, db, t.OrgId, dealerCode);
            if (denied != null) return denied;

            var q = db.CarVinMasters.Where(v => v.OrgId == t.OrgId && v.FlagActive != "0");
            if (effDealer != null)
                q = q.Where(v => v.DealerCode != null && v.DealerCode.ToUpper() == effDealer);
            if (!string.IsNullOrWhiteSpace(vinsCsv))
            {
                var set = vinsCsv.Split(new[] { ',', ';', '\n', '\r', ' ' }, StringSplitOptions.RemoveEmptyEntries)
                    .Select(s => s.Trim().ToUpperInvariant()).Distinct().ToList();
                if (set.Count > 0)
                    q = q.Where(v => set.Contains(v.VIN.ToUpper()));
            }
            if (!string.IsNullOrWhiteSpace(vin))
            {
                var vkw = $"%{LikeEsc(vin.Trim().ToUpperInvariant())}%";
                q = q.Where(v => EF.Functions.Like(v.VIN.ToUpper(), vkw, "\\"));
            }
            if (!string.IsNullOrWhiteSpace(modelCode))
            {
                var mc = modelCode.Trim().ToUpperInvariant();
                q = q.Where(v => v.ModelCode != null && v.ModelCode.ToUpper() == mc);
            }
            if (!string.IsNullOrWhiteSpace(storageCode))
            {
                var sc = storageCode.Trim().ToUpperInvariant();
                q = q.Where(v => v.StorageCodeCurrent != null && v.StorageCodeCurrent.ToUpper() == sc);
            }

            var vinRows = await q.OrderByDescending(v => v.Id).AsNoTracking().ToListAsync();
            var specs = (await db.CarSpecs.Where(s => s.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(s => s.SpecCode, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First().SpecDesc ?? "", StringComparer.OrdinalIgnoreCase);

            var items = vinRows.Select((v, idx) => new
            {
                index = idx + 1,
                v.VIN,
                v.CarId,
                v.EngineNo,
                v.ModelCode,
                v.SpecCode,
                specDesc = !string.IsNullOrWhiteSpace(v.SpecCode) ? specs.GetValueOrDefault(v.SpecCode!, "") : "",
                v.ColorCode,
                v.StorageCodeCurrent,
                v.Location,
                v.ProductionMonth,
                v.DealerCode
            }).ToList();

            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();

        return app;
    }

    private static string? NormalizeMonthFirstDay(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        var s = raw.Trim();
        if (DateTime.TryParseExact(s, new[] { "yyyy-MM", "yyyy-MM-dd", "MM-yyyy", "MM/yyyy" },
            CultureInfo.InvariantCulture, DateTimeStyles.None, out var dt))
            return new DateTime(dt.Year, dt.Month, 1).ToString("yyyy-MM-dd");
        if (DateTime.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.None, out var dt2))
            return new DateTime(dt2.Year, dt2.Month, 1).ToString("yyyy-MM-dd");
        return null;
    }
}

public record SalesPoCancelDto(List<string>? POCodes);
public record SalesNewPoLineDto(string? ModelCode, string? SpecCode, string? ColorCode, string? ColorNameEL, string? ColorNameVN, int Quantity);
public record SalesNewPoDto(string? POCode, string? OrderMonth, List<SalesNewPoLineDto>? Lines);
public record SalesPiDeleteDto(List<string>? RefNos);
public record SalesPiDetailLineDto(string? LCTemp, string? SpecCode, string? ModelCode, string? ColorCode, string? WorkOrderNo, string? PortCode, string? PlantCode, decimal Quantity, string? FlagDelete = "0");
public record SalesPiDetailSaveDto(string? FlagAutoPL, List<SalesPiDetailLineDto>? Lines);
public record SalesNewCoPairDto(string? RefNo, string? LCTemp);
public record SalesNewCoDto(string? ContractNo, DateTime? CreatedDate, List<SalesNewCoPairDto>? Items);
public record SalesDoAutoStagedCarDto(string? DealerCode, string? CarId, string? VIN, string? StorageCode = null);
public record SalesDoAutoCreateDto(string? D4CDONo, string? D4CDOType, List<SalesDoAutoStagedCarDto>? StagedCars = null);
public record SalesInsUpdateItemDto(string? InsReqNo, string? VIN, int InsuranceDay, string? Remark = null, decimal? InsAmount = null);
public record SalesInsUpdateDetailsDto(List<SalesInsUpdateItemDto>? Items);
public record SalesInsDeleteItemDto(string? InsReqNo, string? VIN);
public record SalesInsDeleteDetailsDto(List<SalesInsDeleteItemDto>? Items);
public record SalesInsDeleteHeadersDto(List<string>? InsReqNos);
public record SalesInsDecisionDto(string? Remark = null);
public record SalesNewRearrangeCarDto(string? VIN, string? CarId, string? StorageRearrangeNo, string? StorageCodeFrom, string? StorageCodeTo, DateTime? ExpectedStartDate, DateTime? ExpectedEndDate, string? SpecDesc = null, string? EngineNo = null, string? ModelCode = null, string? ColorCode = null);
public record SalesNewRearrangeTranspReqDto(string? TranspReqNo, string? TransporterCode, string? TransContractNo, List<SalesNewRearrangeCarDto>? Cars);
public record SalesEtaPlanDateDto(DateTime PlanDate, decimal QtyPlan);
public record SalesEtaLineDto(string? WorkOrderNo, string? ModelCode, string? SpecCode, string? ColorCode, int QtyOrder, int QtyProduct, int QtyRemain, int QtyCurrProduct, int QtyCurrEstimate, int QtyCurrTotal, int QtyCFOrder, decimal QtyRemainOrder, List<SalesEtaPlanDateDto>? PlanDates = null);
public record SalesImportEtaDto(List<SalesEtaLineDto>? Lines);
public record SalesNewDlrPdiCarDto(string? VIN, string? CtrCarId = null, string? DlrContractNo = null);
public record SalesNewDlrPdiReq2Dto(string? DlrPdiReqNo, string? DealerCode, string? FlagAccessory, string? Remark, List<SalesNewDlrPdiCarDto>? Cars);

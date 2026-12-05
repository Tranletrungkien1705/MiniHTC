using System.Globalization;
using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using MiniHTC.Data;
using MiniHTC.Models;

namespace MiniHTC.Modules.Sales;

public static class SalesModuleWave5Endpoints
{
    private static string LikeEsc(string s) => s.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_");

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

    private static async Task<T> RunInTxAsync<T>(AppDbContext db, Func<Task<T>> action)
    {
        if (db.Database.CurrentTransaction != null)
            return await action();
        await using var tx = await db.Database.BeginTransactionAsync();
        try
        {
            var res = await action();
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

            var headers = await q.OrderByDescending(o => o.Id).Take(500).ToListAsync();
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
                .ToListAsync();

            var specs = (await db.CarSpecs.Where(s => s.OrgId == t.OrgId).ToListAsync())
                .GroupBy(s => s.SpecCode, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
            var models = (await db.CarModelStds.Where(m => m.OrgId == t.OrgId).ToListAsync())
                .GroupBy(m => m.ModelCode, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First().ModelName ?? "", StringComparer.OrdinalIgnoreCase);
            var colors = (await db.MstCarColors.Where(c => c.OrgId == t.OrgId).ToListAsync())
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
                .Take(300).ToListAsync();
            var models = await db.CarModelStds.Where(m => m.OrgId == t.OrgId && m.FlagActive == "1")
                .Select(m => new { m.ModelCode, m.ModelName }).ToListAsync();
            var colors = await db.MstCarColors.Where(c => c.OrgId == t.OrgId && c.FlagActive == "1")
                .Select(c => new { c.ModelCode, c.ColorCode, c.ColorExtName, c.ColorExtNameVN })
                .Take(500).ToListAsync();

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

            var specs = (await db.CarSpecs.Where(s => s.OrgId == t.OrgId && s.FlagActive == "1").ToListAsync())
                .GroupBy(s => s.SpecCode, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
            var colors = (await db.MstCarColors.Where(c => c.OrgId == t.OrgId && c.FlagActive == "1").ToListAsync())
                .GroupBy(c => $"{c.ModelCode}|{c.ColorCode}", StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

            var now = DateTime.Now;
            var who = CurrentUser(user);
            var orderMonth = NormalizeMonthFirstDay(dto.OrderMonth) ?? (now.ToString("yyyy-MM") + "-01");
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

                MstCarColor? col = null;
                if (color.Length > 0 && !colors.TryGetValue($"{model}|{color}", out col))
                    return Err("ErrHTC.CommonAppData_MstModelNotMatchWithColor", $"Màu '{color}' không thuộc model '{model}'.");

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
            DateTime? createdDateFrom, DateTime? createdDateTo) =>
        {
            if (await CheckHTCDirectAsync(user, db, t.OrgId) is { } denied) return denied;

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

            var headers = await q.OrderByDescending(p => p.Id).Take(500).ToListAsync();
            var refList = headers.Select(h => h.RefNo).ToList();
            var dtlRows = refList.Count == 0
                ? new List<OrdPerformanceInvoiceDetail>()
                : await db.OrdPerformanceInvoiceDetails.Where(d => d.OrgId == t.OrgId && refList.Contains(d.RefNo)).ToListAsync();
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

            return Results.Ok(new { count = items.Count, items });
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
                .Select(s => new { s.SpecCode, s.ModelCode, s.SpecDesc }).Take(300).ToListAsync();
            var ports = await db.MstPorts.Where(p => p.OrgId == t.OrgId && p.FlagActive == "1")
                .Select(p => new { p.PortCode, p.PortName }).ToListAsync();

            return Results.Ok(new
            {
                header = new { h.RefNo, h.ModelCode, h.OrderMonth, h.ProductionMonth, h.ExpectedMonth, h.FlagAutoPL, h.CreatedDate, h.CreatedBy },
                lines,
                specs,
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

            var specs = (await db.CarSpecs.Where(s => s.OrgId == t.OrgId && s.FlagActive == "1").ToListAsync())
                .GroupBy(s => s.SpecCode, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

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
                foreach (var item in inputLines)
                {
                    var lcTemp = (item.LCTemp ?? "").Trim();
                    var spec = (item.SpecCode ?? "").Trim().ToUpperInvariant();
                    var color = (item.ColorCode ?? "").Trim().ToUpperInvariant();
                    var wo = (item.WorkOrderNo ?? "").Trim();
                    var delFlag = string.Equals(item.FlagDelete, "1", StringComparison.Ordinal);

                    if (lcTemp.Length == 0)
                        return ("ErrHTC.OrderPIDetailSaveMulti_InvalidLCTemp", "LCTemp không được trống.", 0, 0);
                    if (!specs.TryGetValue(spec, out var sp))
                        return ("ErrHTC.CommonAppData_MstSpecCodeNotFound", $"Spec '{spec}' không tồn tại.", 0, 0);
                    var model = string.IsNullOrWhiteSpace(item.ModelCode) ? (sp.ModelCode ?? "") : item.ModelCode.Trim().ToUpperInvariant();
                    if (!string.IsNullOrWhiteSpace(sp.ModelCode) && !string.Equals(sp.ModelCode, model, StringComparison.OrdinalIgnoreCase))
                        return ("ErrHTC.OrderPIDetailSaveMulti_InvalidModelCode", $"Model '{model}' không khớp spec '{spec}'.", 0, 0);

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
                            return ("ErrHTC.OrderPIDetailSaveMulti_CannotDelRefToContract", $"Dòng {lcTemp}/{spec}/{color} đã gắn hợp đồng '{match.ContractNo}', không thể xóa.", 0, 0);
                        db.OrdPerformanceInvoiceDetails.Remove(match);
                        existing.Remove(match);
                        removed++;
                        continue;
                    }

                    if (item.Quantity < 0)
                        return ("ErrHTC.OrderPIDetailSaveMulti_InvalidQuantity", $"Số lượng của {spec} không được âm.", 0, 0);
                    if (wo.Length < 5)
                        return ("ErrHTC.OrderPIDetailSaveMulti_InvalidWorkOrderNo", $"WorkOrderNo của {spec} phải >= 5 ký tự.", 0, 0);

                    if (match != null)
                    {
                        match.Quantity = item.Quantity;
                        match.WorkOrderNo = wo;
                        match.PortCode = item.PortCode?.Trim();
                        match.PlantCode = item.PlantCode?.Trim();
                        match.LogLUDateTime = now;
                        match.LogLUBy = who;
                        upserted++;
                    }
                    else
                    {
                        var k5 = $"|{h.RefNo}||{lcTemp}||{spec}||{model}||{color}|";
                        if (!seen.Add(k5))
                            return ("ErrHTC.OrderPICreate_DuplicateKeyDetail", $"Trùng khóa chi tiết PI {lcTemp}/{spec}/{model}/{color}.", 0, 0);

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
                            ContractNo = null,
                            LogLUDateTime = now,
                            LogLUBy = who
                        };
                        db.OrdPerformanceInvoiceDetails.Add(row);
                        existing.Add(row);
                        upserted++;
                    }
                }

                await db.SaveChangesAsync();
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
                .Take(500)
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
                    CreatedDate = dto.CreatedDate ?? now,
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
            return Results.Ok(new { contractNo, pairs = pairs.Count, piLinesLinked = linkedCount, createdDate = dto.CreatedDate ?? now, createdBy = who });
        }).RequireAuthorization();

        // =========================================================================
        // 6. FrmNewDOAuto — Tạo lệnh giao xe tự động DMS40 (AutoDoDealer/AutoDoCar)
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

        app.MapPost("/api/sales/do-auto/create", async (
            SalesDoAutoCreateDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            if (await CheckHTCDirectAsync(user, db, t.OrgId) is { } denied) return denied;

            var ruleType = (dto.D4CDOType ?? "").Trim().ToUpperInvariant();
            if (ruleType is not ("RULE1" or "RULE2"))
                return Err("ErrHTC.DMS40_Car_DeliveryOrder_CreateAuto_InvalidD4CDOType", "D4CDOType phải là RULE1 hoặc RULE2.");

            var batchNo = (dto.D4CDONo ?? "").Trim().ToUpperInvariant();
            if (batchNo.Length == 0)
                return Err("ErrHTC.Auto_Car_DeliveryOrder_SaveX_Input_CarDeliveryOrderDealerTblNotFound", "Thiếu mã đợt tự sinh D4CDONo.");

            var now = DateTime.Now;
            var who = CurrentUser(user);

            var (errCode, errMsg, createdOrders) = await RunInTxAsync(db, async () =>
            {
                var dealerCodes = await db.AutoDoDealers
                    .Where(x => x.OrgId == t.OrgId && x.D4CDONo == batchNo)
                    .Select(x => x.DealerCode).Distinct().ToListAsync();

                if (dealerCodes.Count == 0 && dto.StagedCars != null && dto.StagedCars.Count > 0)
                {
                    var groupedByDlr = dto.StagedCars
                        .Where(c => !string.IsNullOrWhiteSpace(c.DealerCode) && !string.IsNullOrWhiteSpace(c.VIN))
                        .GroupBy(c => c.DealerCode!.Trim().ToUpperInvariant())
                        .ToList();
                    if (groupedByDlr.Count == 0)
                        return ("ErrHTC.Auto_Car_DeliveryOrder_SaveX_Input_CarDeliveryOrderCarTblNotFound", "Không có xe hợp lệ trong đợt tự sinh.", new List<object>());

                    foreach (var g in groupedByDlr)
                    {
                        db.AutoDoDealers.Add(new AutoDoDealer { OrgId = t.OrgId, D4CDONo = batchNo, DealerCode = g.Key });
                        foreach (var item in g)
                        {
                            db.AutoDoCars.Add(new AutoDoCar
                            {
                                OrgId = t.OrgId,
                                D4CDONo = batchNo,
                                DealerCode = g.Key,
                                CarId = (item.CarId ?? item.VIN!).Trim().ToUpperInvariant(),
                                VIN = item.VIN!.Trim().ToUpperInvariant(),
                                StorageCode = item.StorageCode?.Trim().ToUpperInvariant()
                            });
                        }
                        dealerCodes.Add(g.Key);
                    }
                    await db.SaveChangesAsync();
                }

                if (dealerCodes.Count == 0)
                    return ("ErrHTC.Auto_Car_DeliveryOrder_SaveX_Input_CarDeliveryOrderDealerTblNotFound", $"Không có đại lý nào được gom cho đợt '{batchNo}'.", new List<object>());

                var dealers = await db.Dealers.Where(d => d.OrgId == t.OrgId && dealerCodes.Contains(d.DealerCode))
                    .ToDictionaryAsync(d => d.DealerCode, d => d, StringComparer.OrdinalIgnoreCase);
                var autoCars = await db.AutoDoCars.Where(c => c.OrgId == t.OrgId && c.D4CDONo == batchNo).ToListAsync();
                var vins = autoCars.Select(c => c.VIN.ToUpperInvariant()).Distinct().ToList();
                var vinMasters = (await db.CarVinMasters.Where(v => v.OrgId == t.OrgId && vins.Contains(v.VIN.ToUpper())).ToListAsync())
                    .GroupBy(v => v.VIN, StringComparer.OrdinalIgnoreCase)
                    .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

                var created = new List<object>();
                foreach (var dc in dealerCodes)
                {
                    if (!dealers.TryGetValue(dc, out var dlr))
                        return ("ErrHTC.CommonAppData_MstDealerNotFound", $"Đại lý '{dc}' không tồn tại.", new List<object>());
                    var dlrCars = autoCars.Where(c => string.Equals(c.DealerCode, dc, StringComparison.OrdinalIgnoreCase)).ToList();
                    if (dlrCars.Count == 0) continue;

                    var doNo = $"DO{now:yyMMddHHmmss}{created.Count:00}";
                    var order = new DeliveryOrder
                    {
                        OrgId = t.OrgId,
                        DoNo = doNo,
                        DealerCode = dc,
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

                    foreach (var c in dlrCars)
                    {
                        vinMasters.TryGetValue(c.VIN, out var vm);
                        db.DeliveryOrderCars.Add(new DeliveryOrderCar
                        {
                            OrgId = t.OrgId,
                            DoId = order.Id,
                            Vin = c.VIN,
                            CarId = !string.IsNullOrWhiteSpace(c.CarId) ? c.CarId : (vm?.CarId ?? c.VIN),
                            ModelCode = vm?.ModelCode,
                            ColorCode = vm?.ColorCode,
                            StorageCode = vm?.StorageCodeCurrent ?? c.StorageCode,
                            DealerCode = dc,
                            DealerName = dlr.DealerName,
                            ConfirmStatus = "P",
                            LogLUDateTime = now,
                            LogLUBy = who
                        });
                    }
                    await db.SaveChangesAsync();
                    created.Add(new { doNo, dealerCode = dc, dealerName = dlr.DealerName, cars = dlrCars.Count });
                }

                if (created.Count == 0)
                    return ("ErrHTC.Auto_Car_DeliveryOrder_SaveX_Input_CarDeliveryOrderCarTblNotFound", $"Đợt '{batchNo}' không có xe nào để sinh LXX.", new List<object>());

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
            DateTime? createdDateFrom, DateTime? createdDateTo, string? vin, string? refOrdNo) =>
        {
            if (await CheckHTCDirectAsync(user, db, t.OrgId) is { } denied) return denied;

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

            var headers = await q.OrderByDescending(r => r.Id).Take(500).ToListAsync();
            var ids = headers.Select(h => h.Id).ToList();
            var dtlList = ids.Count == 0
                ? new List<InsuranceReqDtl>()
                : await db.InsuranceReqDtls.Where(d => d.OrgId == t.OrgId && ids.Contains(d.InsuranceReqId)).ToListAsync();
            var aggMap = dtlList.GroupBy(d => d.InsuranceReqId)
                .ToDictionary(g => g.Key, g => new { cars = g.Count(), totalAmount = g.Sum(x => x.InsAmount) });

            var companies = (await db.MstInsuranceCompanies.Where(c => c.OrgId == t.OrgId).ToListAsync())
                .GroupBy(c => c.InsCompanyCode, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First().InsCompanyName ?? "", StringComparer.OrdinalIgnoreCase);
            var types = (await db.MstInsuranceTypes.Where(tp => tp.OrgId == t.OrgId).ToListAsync())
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
                items,
                companies = companies.Select(kv => new { insCompanyCode = kv.Key, insCompanyName = kv.Value }).ToList()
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
                .OrderBy(d => d.Id).ToListAsync();
            var vins = dtl.Select(d => d.VIN.ToUpperInvariant()).Distinct().ToList();
            var vinMap = (await db.CarVinMasters.Where(v => v.OrgId == t.OrgId && vins.Contains(v.VIN.ToUpper())).ToListAsync())
                .GroupBy(v => v.VIN, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

            var items = dtl.Select((d, idx) =>
            {
                vinMap.TryGetValue(d.VIN, out var vm);
                return new
                {
                    index = idx + 1,
                    insReqNo = h.InsReqNo,
                    d.VIN,
                    modelCode = vm?.ModelCode ?? "",
                    specCode = vm?.SpecCode ?? "",
                    colorCode = vm?.ColorCode ?? "",
                    engineNo = vm?.EngineNo ?? "",
                    d.RefOrdType,
                    d.RefOrdNo,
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
                    d.InsReqDtlStatus = nextStatus;
                    d.ApprovedDate = now;
                    d.ApprovedBy = who;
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

            var q = from d in db.StorageRearrangeDetails.Where(x => x.OrgId == t.OrgId)
                    join h in db.StorageRearranges.Where(x => x.OrgId == t.OrgId && (x.Status == "A2" || x.Status == "A1" || x.Status == "P"))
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

            var rows = await q.OrderByDescending(x => x.d.Id).Take(300).ToListAsync();
            var vins = rows.Select(x => x.d.VIN.ToUpperInvariant()).Distinct().ToList();
            var vinMap = (await db.CarVinMasters.Where(v => v.OrgId == t.OrgId && vins.Contains(v.VIN.ToUpper())).ToListAsync())
                .GroupBy(v => v.VIN, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
            var specs = (await db.CarSpecs.Where(s => s.OrgId == t.OrgId).ToListAsync())
                .GroupBy(s => s.SpecCode, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First().SpecDesc ?? "", StringComparer.OrdinalIgnoreCase);
            var colors = (await db.MstCarColors.Where(c => c.OrgId == t.OrgId).ToListAsync())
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

            var transporter = await db.Transporters.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.TransporterCode.ToUpper() == transpCode);
            var transContractNo = dto.TransContractNo ?? transporter?.TransportContractNo ?? "";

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
                    db.TransportReqCars.Add(new TransportReqCar
                    {
                        OrgId = t.OrgId,
                        ReqId = tr.Id,
                        Vin = c.VIN!.Trim().ToUpperInvariant(),
                        CarId = (c.CarId ?? c.VIN!).Trim().ToUpperInvariant(),
                        DoNo = c.StorageRearrangeNo?.Trim(),
                        ColorCode = c.ColorCode?.Trim(),
                        StorageCode = c.StorageCodeTo?.Trim(),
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
                    return ("ErrHTC.Sto_TranspReqGet", $"Không tìm thấy YCVT nội bộ '{key}'.");
                if (h.Status != "P")
                    return ("ErrHTC.Sto_TranspReq_Approve", $"YCVT '{key}' đang ở '{h.Status}', chỉ xử lý khi 'P'.");

                h.Status = nextStatus;
                h.DecidedAt = now;
                h.ApprovedDate = now;
                h.ApprovedBy = who;
                h.LogLUDateTime = now;
                h.LogLUBy = who;

                var dtl = await db.TransportReqCars.Where(c => c.OrgId == t.OrgId && c.ReqId == h.Id).ToListAsync();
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

        // =========================================================================
        // 9. FrmImportETAInDetail — Import ETA chi tiết lịch SX WorkOrder
        // =========================================================================
        app.MapGet("/api/sales/workorder-eta", async (
            AppDbContext db, ITenantContext t, ClaimsPrincipal user,
            DateTime? createdDateFrom, DateTime? createdDateTo, string? workOrderNo, string? modelCode) =>
        {
            if (await CheckHTCDirectAsync(user, db, t.OrgId) is { } denied) return denied;

            var q = db.WoSchedules.Where(s => s.OrgId == t.OrgId);
            if (createdDateFrom.HasValue)
                q = q.Where(s => s.CreatedAt >= createdDateFrom.Value.Date);
            if (createdDateTo.HasValue)
                q = q.Where(s => s.CreatedAt <= createdDateTo.Value.Date.AddDays(1).AddTicks(-1));
            if (!string.IsNullOrWhiteSpace(workOrderNo))
            {
                var wkw = $"%{LikeEsc(workOrderNo.Trim().ToUpperInvariant())}%";
                q = q.Where(s => db.WoScheduleLines.Any(l => l.OrgId == t.OrgId && l.WoScheduleId == s.Id && EF.Functions.Like(l.WorkOrderNo.ToUpper(), wkw, "\\")));
            }
            if (!string.IsNullOrWhiteSpace(modelCode))
            {
                var mc = modelCode.Trim().ToUpperInvariant();
                q = q.Where(s => db.WoScheduleLines.Any(l => l.OrgId == t.OrgId && l.WoScheduleId == s.Id && l.ModelCode.ToUpper() == mc));
            }

            var headers = await q.OrderByDescending(s => s.Id).Take(300).ToListAsync();
            var ids = headers.Select(h => h.Id).ToList();
            var lines = ids.Count == 0
                ? new List<WoScheduleLine>()
                : await db.WoScheduleLines.Where(l => l.OrgId == t.OrgId && ids.Contains(l.WoScheduleId)).ToListAsync();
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
                .OrderBy(l => l.Id).ToListAsync();
            var createdDates = lines.Where(l => l.CreatedDate.HasValue).Select(l => l.CreatedDate!.Value).Distinct().ToList();
            var woNos = lines.Select(l => l.WorkOrderNo).Distinct().ToList();
            var etaDates = (createdDates.Count == 0 || woNos.Count == 0)
                ? new List<WoScheduleDetailDate>()
                : await db.WoScheduleDetailDates.Where(d => d.OrgId == t.OrgId && woNos.Contains(d.WorkOrderNo)).ToListAsync();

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
                    .Where(d => d.WorkOrderNo == l.WorkOrderNo && (d.SpecCode ?? "") == l.SpecCode && (d.ColorCode ?? "") == l.ColorCode)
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
                        QtyRemainOrder = l.QtyRemainOrder,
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
                    join h in db.DealerDeals.Where(x => x.OrgId == t.OrgId) on d.DealId equals h.Id
                    select new { d, h };

            if (effDealer != null)
                q = q.Where(x => x.h.DealerCode.ToUpper() == effDealer);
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
                                   select l.VIN.ToUpper()).ToListAsync()).ToHashSet(StringComparer.OrdinalIgnoreCase);

            var raw = await q.OrderByDescending(x => x.d.Id).Take(500).ToListAsync();
            var filtered = raw.Where(x =>
            {
                var v = (x.d.VIN ?? x.d.CarId ?? "").Trim().ToUpperInvariant();
                return v.Length > 0 && !usedVins.Contains(v);
            }).ToList();

            var vins = filtered.Select(x => (x.d.VIN ?? x.d.CarId).Trim().ToUpperInvariant()).Distinct().ToList();
            var vinMap = (await db.CarVinMasters.Where(v => v.OrgId == t.OrgId && vins.Contains(v.VIN.ToUpper())).ToListAsync())
                .GroupBy(v => v.VIN, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
            var specs = (await db.CarSpecs.Where(s => s.OrgId == t.OrgId).ToListAsync())
                .GroupBy(s => s.SpecCode, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First().SpecDesc ?? "", StringComparer.OrdinalIgnoreCase);
            var doCars = (await db.DeliveryOrderCars.Where(c => c.OrgId == t.OrgId && vins.Contains(c.Vin.ToUpper())).ToListAsync())
                .GroupBy(c => c.Vin, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.OrderByDescending(z => z.Id).First(), StringComparer.OrdinalIgnoreCase);
            var smMap = (await db.SalesMen.Where(s => s.OrgId == t.OrgId).ToListAsync())
                .GroupBy(s => s.SalesManCode, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First().SalesManName, StringComparer.OrdinalIgnoreCase);

            var items = filtered.Select((x, idx) =>
            {
                var v = (x.d.VIN ?? x.d.CarId).Trim().ToUpperInvariant();
                vinMap.TryGetValue(v, out var vm);
                doCars.TryGetValue(v, out var dc);
                var specCode = vm?.SpecCode ?? "";
                return new
                {
                    index = idx + 1,
                    carId = vm?.CarId ?? x.d.CarId,
                    vin = v,
                    dealerCode = x.h.DealerCode,
                    specCode,
                    specDescription = specs.GetValueOrDefault(specCode, ""),
                    deliveryEndDate = dc?.DeliveryEndDate,
                    deliveryDate = x.d.DeliveryDate,
                    dlrContractNo = x.h.DlrContractNo ?? dc?.DlrCtrNo ?? "",
                    smName = !string.IsNullOrWhiteSpace(x.h.SalesManCode) ? smMap.GetValueOrDefault(x.h.SalesManCode!, x.h.SalesManCode!) : "",
                    cusInvoiceDate = x.d.CusInvoiceDate,
                    unitPriceActual = vm?.UnitPriceActual ?? x.d.PriceAFVAT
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

            var confirmedList = await doCarsQuery.OrderByDescending(x => x.dc.Id).Take(300).ToListAsync();
            var eligibleVins = confirmedList
                .Where(x => !string.IsNullOrWhiteSpace(x.dc.Vin) && !activePdiVins.Contains(x.dc.Vin))
                .GroupBy(x => x.dc.Vin.ToUpperInvariant())
                .Select(g => g.First())
                .ToList();

            var vinKeys = eligibleVins.Select(x => x.dc.Vin.ToUpperInvariant()).ToList();
            var vinMap = (await db.CarVinMasters.Where(v => v.OrgId == t.OrgId && vinKeys.Contains(v.VIN.ToUpper())).ToListAsync())
                .GroupBy(v => v.VIN, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
            var specs = (await db.CarSpecs.Where(s => s.OrgId == t.OrgId).ToListAsync())
                .GroupBy(s => s.SpecCode, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First().SpecDesc ?? "", StringComparer.OrdinalIgnoreCase);
            var models = (await db.CarModelStds.Where(m => m.OrgId == t.OrgId).ToListAsync())
                .GroupBy(m => m.ModelCode, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First().ModelName ?? "", StringComparer.OrdinalIgnoreCase);
            var colors = (await db.MstCarColors.Where(c => c.OrgId == t.OrgId).ToListAsync())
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

            var items = await q.OrderBy(x => x.cc.CtrCarId).Take(200)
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

                var ctrCarIds = cars.Where(c => !string.IsNullOrWhiteSpace(c.CtrCarId)).Select(c => c.CtrCarId!.Trim()).ToList();
                var ctrCars = ctrCarIds.Count == 0
                    ? new Dictionary<string, DlrContractCar>(StringComparer.OrdinalIgnoreCase)
                    : (await db.DlrContractCars.Where(c => c.OrgId == t.OrgId && ctrCarIds.Contains(c.CtrCarId)).ToListAsync())
                        .GroupBy(c => c.CtrCarId, StringComparer.OrdinalIgnoreCase)
                        .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

                foreach (var c in cars)
                {
                    var v = c.VIN!.Trim().ToUpperInvariant();
                    if (!vinRows.ContainsKey(v))
                        return ("ErrHTC.CommonAppData_CarVINNotFound", $"VIN '{v}' không tồn tại trong hệ thống.", (DlrPdiRequest?)null);
                    if (!string.IsNullOrWhiteSpace(c.CtrCarId))
                    {
                        if (!ctrCars.TryGetValue(c.CtrCarId.Trim(), out var cc))
                            return ("ErrHTC.DlrPDIRequestCreate_InvalidCtrCarId", $"CtrCarId '{c.CtrCarId}' không tồn tại.", (DlrPdiRequest?)null);
                        if (!string.IsNullOrWhiteSpace(c.DlrContractNo) && !string.Equals(cc.DlrContractNo, c.DlrContractNo.Trim(), StringComparison.OrdinalIgnoreCase))
                            return ("ErrHTC.DlrPDIRequestCreate_InvalidDlrContractNo", $"CtrCarId '{c.CtrCarId}' không thuộc HĐ '{c.DlrContractNo}'.", (DlrPdiRequest?)null);
                        if (cc.FlagCancel != "0" || cc.FlagDelivery != "0")
                            return ("ErrHTC.DlrPDIRequestCreate_InputDetailNotInDlrContract", $"CtrCarId '{c.CtrCarId}' đã hủy hoặc đã giao.", (DlrPdiRequest?)null);
                    }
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

            var headers = await q.OrderByDescending(r => r.Id).Take(300).ToListAsync();
            var ids = headers.Select(h => h.Id).ToList();
            var lines = ids.Count == 0
                ? new List<RedeemRequestLine>()
                : await db.RedeemRequestLines.Where(l => l.OrgId == t.OrgId && ids.Contains(l.RequestId)).ToListAsync();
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

            var lines = await lq.OrderBy(l => l.Id).ToListAsync();
            var vins = lines.Where(l => !string.IsNullOrWhiteSpace(l.VIN)).Select(l => l.VIN!.ToUpperInvariant()).Distinct().ToList();
            var vinMap = (await db.CarVinMasters.Where(v => v.OrgId == t.OrgId && vins.Contains(v.VIN.ToUpper())).ToListAsync())
                .GroupBy(v => v.VIN, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
            var specs = (await db.CarSpecs.Where(s => s.OrgId == t.OrgId).ToListAsync())
                .GroupBy(s => s.SpecCode, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First().SpecDesc ?? "", StringComparer.OrdinalIgnoreCase);
            var dealers = (await db.Dealers.Where(d => d.OrgId == t.OrgId).ToListAsync())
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

            var q = db.CarVinMasters.Where(v => v.OrgId == t.OrgId
                && v.MortageBankCode != null && v.MortageBankCode != "" && v.MortageBankCode.ToUpper() != "HTC.HO");

            if (effDealer != null)
                q = q.Where(v => v.DealerCode != null && v.DealerCode.ToUpper() == effDealer);
            if (!string.IsNullOrWhiteSpace(vin))
            {
                var vkw = $"%{LikeEsc(vin.Trim().ToUpperInvariant())}%";
                q = q.Where(v => EF.Functions.Like(v.VIN.ToUpper(), vkw, "\\"));
            }
            if (!string.IsNullOrWhiteSpace(mortageBankCode))
            {
                var bk = mortageBankCode.Trim().ToUpperInvariant();
                q = q.Where(v => v.MortageBankCode != null && v.MortageBankCode.ToUpper() == bk);
            }
            if (docReqDateFrom.HasValue)
                q = q.Where(v => v.DocDeliveryReqDate == null || v.DocDeliveryReqDate >= docReqDateFrom.Value.Date);
            if (docReqDateTo.HasValue)
                q = q.Where(v => v.DocDeliveryReqDate == null || v.DocDeliveryReqDate <= docReqDateTo.Value.Date.AddDays(1).AddTicks(-1));

            var vinRows = await q.OrderByDescending(v => v.Id).Take(300).ToListAsync();
            var vins = vinRows.Select(v => v.VIN.ToUpperInvariant()).Distinct().ToList();

            var specs = (await db.CarSpecs.Where(s => s.OrgId == t.OrgId).ToListAsync())
                .GroupBy(s => s.SpecCode, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First().SpecDesc ?? "", StringComparer.OrdinalIgnoreCase);

            var docMap = vins.Count == 0
                ? new Dictionary<string, (string RequestNo, string TypeCRR, string? DRDtlStatus, string DealerCode)>(StringComparer.OrdinalIgnoreCase)
                : (await (from c in db.CarDocRequestCars.Where(x => x.OrgId == t.OrgId && vins.Contains(x.CarId.ToUpper()))
                          join h in db.CarDocRequests.Where(x => x.OrgId == t.OrgId) on c.RequestId equals h.Id
                          select new { c.CarId, h.RequestNo, h.TypeCRR, c.DRDtlStatus, h.DealerCode, c.Id }).ToListAsync())
                    .GroupBy(x => x.CarId, StringComparer.OrdinalIgnoreCase)
                    .ToDictionary(g => g.Key, g =>
                    {
                        var top = g.OrderByDescending(z => z.Id).First();
                        return (top.RequestNo, top.TypeCRR, top.DRDtlStatus, top.DealerCode);
                    }, StringComparer.OrdinalIgnoreCase);

            var grtMap = vins.Count == 0
                ? new Dictionary<string, (string GuaranteeNo, string BankCode, string BankCodeMonitor, DateTime? DateExpired)>(StringComparer.OrdinalIgnoreCase)
                : (await (from gd in db.BankGuaranteeDtls.Where(x => x.OrgId == t.OrgId && vins.Contains(x.VIN.ToUpper()))
                          join g in db.BankGuarantees.Where(x => x.OrgId == t.OrgId) on gd.GuaranteeId equals g.Id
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
            var items = vinRows.Select((vm, idx) =>
            {
                docMap.TryGetValue(vm.VIN, out var doc);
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
                    drListCode = doc.RequestNo ?? "",
                    typeCRR = doc.TypeCRR ?? "",
                    drDtlStatus = doc.DRDtlStatus ?? "",
                    dealerCode = !string.IsNullOrWhiteSpace(doc.DealerCode) ? doc.DealerCode : (vm.DealerCode ?? ""),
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

            var vinRows = await q.OrderByDescending(v => v.Id).Take(300).ToListAsync();
            var specs = (await db.CarSpecs.Where(s => s.OrgId == t.OrgId).ToListAsync())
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

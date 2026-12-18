using System.Globalization;
using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using MiniHTC.Data;
using MiniHTC.Models;

namespace MiniHTC.Modules.Sales;

public static class SalesModuleWave6Endpoints
{
    private static string LikeEsc(string s) => s.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_");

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

    private static async Task<Dictionary<string, decimal>> ComputePaymentTotalsWave6Async(
        AppDbContext db, Guid orgId, List<string> carIds, string[] statuses, bool depositOnly)
    {
        if (carIds.Count == 0) return new Dictionary<string, decimal>(StringComparer.OrdinalIgnoreCase);
        var set = carIds.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var q = from d in db.PmtPaymentDetails.Where(x => x.OrgId == orgId && x.CarId != null)
                join h in db.PmtPayments.Where(x => x.OrgId == orgId && statuses.Contains(x.PaymentStatus))
                    on d.PaymentNo equals h.PaymentNo
                select new { d.CarId, d.GuaranteeNo, Amount = d.AmountTotal ?? d.Amount ?? 0m };
        var rows = await q.AsNoTracking().ToListAsync();
        return rows
            .Where(r => r.CarId != null && set.Contains(r.CarId))
            .Where(r => !depositOnly || string.IsNullOrWhiteSpace(r.GuaranteeNo))
            .GroupBy(r => r.CarId!, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.Sum(x => x.Amount), StringComparer.OrdinalIgnoreCase);
    }

    private static async Task<Dictionary<string, decimal>> ComputeGrtTotalsWave6Async(
        AppDbContext db, Guid orgId, List<string> carIds)
    {
        if (carIds.Count == 0) return new Dictionary<string, decimal>(StringComparer.OrdinalIgnoreCase);
        var set = carIds.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var q = from d in db.BankGuaranteeDtls.Where(x => x.OrgId == orgId && (x.GuaranteeDetailStatus == "A" || x.GuaranteeDetailStatus == "F"))
                join h in db.BankGuarantees.Where(x => x.OrgId == orgId && (x.Status == "A" || x.Status == "F"))
                    on d.GuaranteeId equals h.Id
                select new { Key = d.CarId ?? d.VIN, d.VIN, d.GrtValue };
        var rows = await q.AsNoTracking().ToListAsync();
        var map = new Dictionary<string, decimal>(StringComparer.OrdinalIgnoreCase);
        foreach (var r in rows)
        {
            if (set.Contains(r.Key))
                map[r.Key] = map.GetValueOrDefault(r.Key, 0m) + r.GrtValue;
            if (!string.Equals(r.VIN, r.Key, StringComparison.OrdinalIgnoreCase) && set.Contains(r.VIN))
                map[r.VIN] = map.GetValueOrDefault(r.VIN, 0m) + r.GrtValue;
        }
        return map;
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

    public static WebApplication MapSalesModuleWave6Endpoints(this WebApplication app)
    {
        // =========================================================================
        // 1. FrmMngCO — Quản lý hợp đồng ngoại (CT_ContractOversea / Ord_PerformanceInvoiceDetail)
        // =========================================================================
        app.MapGet("/api/sales/co-manage", async (
            AppDbContext db, ITenantContext t, ClaimsPrincipal user,
            string? contractNo, string? refNo, DateTime? createdDateFrom, DateTime? createdDateTo, bool? checkWH) =>
        {
            if (await CheckHTCDirectAsync(user, db, t.OrgId) is { } denied) return denied;

            var q = db.CtContractOverseas.Where(c => c.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(contractNo))
            {
                var kw = $"%{LikeEsc(contractNo.Trim().ToUpperInvariant())}%";
                q = q.Where(c => EF.Functions.Like(c.ContractNo.ToUpper(), kw, "\\"));
            }
            if (createdDateFrom.HasValue) q = q.Where(c => c.CreatedDate >= createdDateFrom.Value.Date);
            if (createdDateTo.HasValue) q = q.Where(c => c.CreatedDate <= createdDateTo.Value.Date.AddDays(1).AddTicks(-1));
            if (!string.IsNullOrWhiteSpace(refNo))
            {
                var rkw = $"%{LikeEsc(refNo.Trim().ToUpperInvariant())}%";
                var matchedCtr = db.OrdPerformanceInvoiceDetails
                    .Where(d => d.OrgId == t.OrgId && d.ContractNo != null && EF.Functions.Like(d.RefNo.ToUpper(), rkw, "\\"))
                    .Select(d => d.ContractNo!.ToUpper());
                q = q.Where(c => matchedCtr.Contains(c.ContractNo.ToUpper()));
            }

            var headers = await q.OrderByDescending(c => c.Id).AsNoTracking().ToListAsync();
            var cNos = headers.Select(c => c.ContractNo).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            var dtls = cNos.Count == 0
                ? new List<OrdPerformanceInvoiceDetail>()
                : await db.OrdPerformanceInvoiceDetails
                    .Where(d => d.OrgId == t.OrgId && d.ContractNo != null && cNos.Contains(d.ContractNo))
                    .AsNoTracking().ToListAsync();
            var lcs = cNos.Count == 0
                ? new List<CtLc>()
                : await db.CtLcs.Where(l => l.OrgId == t.OrgId && cNos.Contains(l.ContractNo)).AsNoTracking().ToListAsync();

            var items = headers.Select((h, idx) =>
            {
                var lines = dtls.Where(d => string.Equals(d.ContractNo, h.ContractNo, StringComparison.OrdinalIgnoreCase)).ToList();
                var lcCount = lcs.Count(l => string.Equals(l.ContractNo, h.ContractNo, StringComparison.OrdinalIgnoreCase));
                return new
                {
                    index = idx + 1,
                    h.ContractNo,
                    h.CreatedDate,
                    h.CreatedBy,
                    h.LogLUDateTime,
                    h.LogLUBy,
                    detailCount = lines.Count,
                    totalQty = lines.Sum(x => x.Quantity ?? 0m),
                    lcCount
                };
            }).ToList();

            return Results.Ok(new { dataWH = checkWH ?? false, count = items.Count, items });
        }).RequireAuthorization();

        app.MapGet("/api/sales/co-manage/{contractNo}/details", async (
            string contractNo, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            if (await CheckHTCDirectAsync(user, db, t.OrgId) is { } denied) return denied;
            var key = contractNo.Trim().ToUpperInvariant();
            var co = await db.CtContractOverseas.FirstOrDefaultAsync(c => c.OrgId == t.OrgId && c.ContractNo.ToUpper() == key);
            if (co == null)
                return Err("ErrHTC.ContractContractOverseaGet", $"Không tìm thấy hợp đồng ngoại '{key}'.", 404);

            var lines = await db.OrdPerformanceInvoiceDetails
                .Where(d => d.OrgId == t.OrgId && d.ContractNo != null && d.ContractNo.ToUpper() == key)
                .OrderBy(d => d.Id)
                .AsNoTracking().ToListAsync();
            var lcs = await db.CtLcs.Where(l => l.OrgId == t.OrgId && l.ContractNo.ToUpper() == key).AsNoTracking().ToListAsync();

            return Results.Ok(new
            {
                contractNo = co.ContractNo,
                count = lines.Count,
                totalQty = lines.Sum(x => x.Quantity ?? 0m),
                items = lines.Select((d, i) => new
                {
                    index = i + 1,
                    d.RefNo,
                    d.LCTemp,
                    d.ModelCode,
                    d.SpecCode,
                    d.ColorCode,
                    d.WorkOrderNo,
                    d.PortCode,
                    d.PlantCode,
                    quantity = d.Quantity ?? 0m,
                    d.ContractNo
                }).ToList(),
                lcs = lcs.Select(l => new { l.LCNo, l.BankName, l.CreatedDate, l.CreatedBy }).ToList()
            });
        }).RequireAuthorization();

        app.MapPost("/api/sales/co-manage/delete", async (
            SalesCoDeleteDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            if (await CheckHTCDirectAsync(user, db, t.OrgId) is { } denied) return denied;
            var keys = (dto.ContractNos ?? new List<string>())
                .Where(s => !string.IsNullOrWhiteSpace(s))
                .Select(s => s.Trim().ToUpperInvariant())
                .Distinct().ToList();
            if (keys.Count == 0)
                return Err("ErrHTC.ContractContractOverseaDelete", "Chưa chọn hợp đồng ngoại cần xóa.");

            var targets = await db.CtContractOverseas
                .Where(c => c.OrgId == t.OrgId && keys.Contains(c.ContractNo.ToUpper()))
                .ToListAsync();
            if (targets.Count == 0)
                return Err("ErrHTC.ContractContractOverseaDelete", "Không tìm thấy hợp đồng ngoại cần xóa.", 404);

            var targetNos = targets.Select(x => x.ContractNo.ToUpperInvariant()).ToList();
            var usedLc = await db.CtLcs.FirstOrDefaultAsync(l => l.OrgId == t.OrgId && targetNos.Contains(l.ContractNo.ToUpper()));
            if (usedLc != null)
                return Err("ErrHTC.ContractContractOverseaDelete", $"Hợp đồng '{usedLc.ContractNo}' đã phát hành L/C '{usedLc.LCNo}', không thể xóa.");

            var who = CurrentUser(user);
            var now = DateTime.Now;
            return await RunInTxAsync(db, async () =>
            {
                var piDtls = await db.OrdPerformanceInvoiceDetails
                    .Where(d => d.OrgId == t.OrgId && d.ContractNo != null && targetNos.Contains(d.ContractNo.ToUpper()))
                    .ToListAsync();
                foreach (var d in piDtls)
                {
                    d.ContractNo = null;
                    d.LogLUDateTime = now;
                    d.LogLUBy = who;
                }
                db.CtContractOverseas.RemoveRange(targets);
                await db.SaveChangesAsync();
                return Results.Ok(new { deleted = targets.Count, unlinkedPiDetails = piDtls.Count, contractNos = targets.Select(x => x.ContractNo).ToList() });
            });
        }).RequireAuthorization();

        // =========================================================================
        // 2. FrmNewPIHMC — Tạo mới Proforma Invoice (Ord_PerformanceInvoice / Detail)
        // =========================================================================
        app.MapGet("/api/sales/pi-hmc-new/init", async (
            AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            if (await CheckHTCDirectAsync(user, db, t.OrgId) is { } denied) return denied;
            var specs = await db.CarSpecs.Where(s => s.OrgId == t.OrgId && s.FlagActive == "1")
                .OrderBy(s => s.SpecCode)
                .Select(s => new { s.SpecCode, s.ModelCode, s.SpecDesc, s.OCNCode })
                .ToListAsync();
            var colors = await db.MstCarColors.Where(c => c.OrgId == t.OrgId && c.FlagActive == "1")
                .OrderBy(c => c.ModelCode).ThenBy(c => c.ColorCode)
                .Select(c => new { c.ModelCode, c.ColorCode, c.ColorExtName, c.ColorIntName, c.ColorExtNameVN, c.ColorIntNameVN })
                .ToListAsync();
            var ports = await db.MstPorts.Where(p => p.OrgId == t.OrgId && p.FlagActive == "1")
                .Select(p => new { p.PortCode, p.PortName })
                .ToListAsync();
            var prefix = "PI" + DateTime.Now.ToString("yyyyMMdd");
            var count = await db.OrdPerformanceInvoices.CountAsync(x => x.OrgId == t.OrgId && x.RefNo.StartsWith(prefix));
            return Results.Ok(new
            {
                suggestedRefNo = $"{prefix}-{count + 1:000}",
                orderMonth = DateTime.Now.ToString("yyyy-MM"),
                productionMonth = DateTime.Now.AddMonths(1).ToString("yyyy-MM"),
                specs,
                colors,
                ports
            });
        }).RequireAuthorization();

        app.MapPost("/api/sales/pi-hmc-new/create", async (
            SalesNewPiDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            if (await CheckHTCDirectAsync(user, db, t.OrgId) is { } denied) return denied;

            var refNo = (dto.RefNo ?? "").Trim().ToUpperInvariant();
            if (refNo.Length < 5)
                return Err("ErrHTC.OrderPICreate_InvalidPIRefNo", "Số RefNo của PI phải từ 5 ký tự trở lên.");

            var lines = dto.Lines ?? new List<SalesNewPiLineDto>();
            if (lines.Count == 0)
                return Err("ErrHTC.OrderPICreate_TableDetailBeBlank", "Danh sách chi tiết PI không được để trống.");

            var ordMonth = NormalizeMonthFirstDay(dto.OrderMonth) ?? new DateTime(DateTime.Now.Year, DateTime.Now.Month, 1).ToString("yyyy-MM-dd");
            var prodMonth = NormalizeMonthFirstDay(dto.ProductionMonth) ?? new DateTime(DateTime.Now.Year, DateTime.Now.Month, 1).ToString("yyyy-MM-dd");
            var expMonth = NormalizeMonthFirstDay(dto.ExpectedMonth);
            if (expMonth == null && DateTime.TryParse(prodMonth, out var pmDt))
                expMonth = pmDt.AddMonths(1).ToString("yyyy-MM-dd");

            if (await db.OrdPerformanceInvoices.AnyAsync(p => p.OrgId == t.OrgId && p.RefNo.ToUpper() == refNo))
                return Err("ErrHTC.OrderPICreate", $"PI '{refNo}' đã tồn tại trong hệ thống.");

            var specs = (await db.CarSpecs.AsNoTracking().Where(s => s.OrgId == t.OrgId && s.FlagActive == "1").ToListAsync())
                .GroupBy(s => s.SpecCode, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
            var colors = await db.MstCarColors.AsNoTracking().Where(c => c.OrgId == t.OrgId && c.FlagActive == "1").ToListAsync();
            var colorSet = colors.Select(c => $"{c.ModelCode.ToUpperInvariant()}|{c.ColorCode.ToUpperInvariant()}")
                .ToHashSet(StringComparer.Ordinal);

            var seenKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var built = new List<OrdPerformanceInvoiceDetail>();
            var who = CurrentUser(user);
            var now = DateTime.Now;

            foreach (var row in lines)
            {
                var lcTemp = (row.LCTemp ?? "").Trim().ToUpperInvariant();
                if (lcTemp.Length == 0)
                    return Err("ErrHTC.OrderPICreate_InvalidDetailLCTemp", "LCTemp trên dòng PI không được để trống.");
                if (row.Quantity < 0)
                    return Err("ErrHTC.OrderPICreate_InvalidDetailQuantity", "Số lượng đặt hàng trên dòng PI phải >= 0.");

                var sc = (row.SpecCode ?? "").Trim().ToUpperInvariant();
                if (!specs.TryGetValue(sc, out var spec))
                    return Err("ErrHTC.OrderPICreate", $"SpecCode '{sc}' không tồn tại hoặc đã ngừng hiệu lực.");

                var mc = (spec.ModelCode ?? row.ModelCode ?? "").Trim().ToUpperInvariant();
                var cc = (row.ColorCode ?? "").Trim().ToUpperInvariant();
                if (!colorSet.Contains($"{mc}|{cc}"))
                    return Err("ErrHTC.OrderPICreate", $"Cặp Model '{mc}' và Màu '{cc}' không khớp trong danh mục màu.");

                var wo = (row.WorkOrderNo ?? "").Trim().ToUpperInvariant();
                if (wo.Length < 5)
                    return Err("ErrHTC.OrderPICreate_InvalidDetailWorkOrderNo", $"WorkOrderNo '{wo}' phải từ 5 ký tự trở lên.");

                var k = $"|{refNo}||{lcTemp}||{spec.SpecCode}||{mc}||{cc}|";
                if (!seenKeys.Add(k))
                    return Err("ErrHTC.OrderPICreate_DuplicateKeyDetail", $"Trùng dòng chi tiết PI ({lcTemp} / {spec.SpecCode} / {cc}).");

                built.Add(new OrdPerformanceInvoiceDetail
                {
                    OrgId = t.OrgId,
                    RefNo = refNo,
                    LCTemp = lcTemp,
                    SpecCode = spec.SpecCode,
                    ModelCode = mc,
                    ColorCode = cc,
                    WorkOrderNo = wo,
                    PortCode = string.IsNullOrWhiteSpace(row.PortCode) ? null : row.PortCode.Trim().ToUpperInvariant(),
                    PlantCode = string.IsNullOrWhiteSpace(row.PlantCode) ? null : row.PlantCode.Trim().ToUpperInvariant(),
                    Quantity = row.Quantity,
                    ContractNo = null,
                    LogLUDateTime = now,
                    LogLUBy = who
                });
            }

            var myWos = built.Where(x => !string.IsNullOrWhiteSpace(x.WorkOrderNo))
                .Select(x => x.WorkOrderNo!.ToUpperInvariant()).Distinct().ToList();
            if (myWos.Count > 0)
            {
                var dupWo = await db.OrdPerformanceInvoiceDetails.AsNoTracking()
                    .Where(d => d.OrgId == t.OrgId && d.RefNo != refNo && d.WorkOrderNo != null && myWos.Contains(d.WorkOrderNo.ToUpper()))
                    .Select(d => new { d.RefNo, d.WorkOrderNo })
                    .FirstOrDefaultAsync();
                if (dupWo != null)
                    return Err("ErrHTC.OrderPICheck_OtherPIButSameWorkOrderNo", $"WorkOrderNo '{dupWo.WorkOrderNo}' đã thuộc PI '{dupWo.RefNo}'.");
            }

            var myLcs = built.Where(x => !string.IsNullOrWhiteSpace(x.LCTemp))
                .Select(x => x.LCTemp!.ToUpperInvariant()).Distinct().ToList();
            if (myLcs.Count > 0)
            {
                var dupLc = await (from d in db.OrdPerformanceInvoiceDetails.AsNoTracking().Where(x => x.OrgId == t.OrgId && x.RefNo != refNo && x.LCTemp != null)
                                   join p in db.OrdPerformanceInvoices.AsNoTracking().Where(x => x.OrgId == t.OrgId && x.ProductionMonth == prodMonth)
                                       on d.RefNo equals p.RefNo
                                   where myLcs.Contains(d.LCTemp!.ToUpper())
                                   select new { d.RefNo, d.LCTemp }).FirstOrDefaultAsync();
                if (dupLc != null)
                    return Err("ErrHTC.OrderPICheck_OtherPIButSameSetPMAndLC", $"LCTemp '{dupLc.LCTemp}' cùng tháng SX đã thuộc PI '{dupLc.RefNo}'.");
            }

            var headerModel = built.Select(b => b.ModelCode).FirstOrDefault(m => !string.IsNullOrWhiteSpace(m));
            var pi = new OrdPerformanceInvoice
            {
                OrgId = t.OrgId,
                RefNo = refNo,
                ModelCode = headerModel,
                OrderMonth = ordMonth,
                ProductionMonth = prodMonth,
                ExpectedMonth = expMonth,
                FlagAutoPL = dto.FlagAutoPL == "0" ? "0" : "1",
                CreatedDate = now,
                CreatedBy = who,
                LogLUDateTime = now,
                LogLUBy = who
            };

            await SalesModuleWave5Endpoints.EnsureWoWorkOrderTableAsync(db);

            return await RunInTxAsync(db, async () =>
            {
                db.OrdPerformanceInvoices.Add(pi);
                db.OrdPerformanceInvoiceDetails.AddRange(built);
                await db.SaveChangesAsync();

                foreach (var wo in built.Where(x => !string.IsNullOrWhiteSpace(x.WorkOrderNo)).Select(x => x.WorkOrderNo!.ToUpperInvariant()).Distinct())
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

                return Results.Ok(new
                {
                    pi.RefNo,
                    pi.OrderMonth,
                    pi.ProductionMonth,
                    pi.ExpectedMonth,
                    pi.FlagAutoPL,
                    lines = built.Count,
                    totalQty = built.Sum(x => x.Quantity ?? 0m)
                });
            });
        }).RequireAuthorization();

        // =========================================================================
        // 3. FrmMngOrderHtc — Quản lý đơn đặt hàng HTC (Ord_SalesOrder / Detail)
        // =========================================================================
        app.MapGet("/api/sales/order-htc", async (
            AppDbContext db, ITenantContext t, ClaimsPrincipal user,
            string? soCode, string? orderType, string? dealerCode, string? status,
            string? flagPmtDelayDone, DateTime? dateFrom, DateTime? dateTo) =>
        {
            if (await CheckHTCDirectAsync(user, db, t.OrgId) is { } denied) return denied;

            var q = db.SalesOrders.Where(o => o.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(soCode))
            {
                var kw = $"%{LikeEsc(soCode.Trim().ToUpperInvariant())}%";
                q = q.Where(o => EF.Functions.Like(o.SoCode.ToUpper(), kw, "\\"));
            }
            if (!string.IsNullOrWhiteSpace(orderType))
            {
                var ot = orderType.Trim().ToUpperInvariant();
                q = q.Where(o => o.OrderType.ToUpper() == ot);
            }
            if (!string.IsNullOrWhiteSpace(dealerCode))
            {
                var dc = dealerCode.Trim().ToUpperInvariant();
                q = q.Where(o => o.DealerCode.ToUpper() == dc);
            }
            if (!string.IsNullOrWhiteSpace(status))
            {
                var st = status.Trim().ToUpperInvariant();
                q = q.Where(o => o.Status.ToUpper() == st);
            }
            if (!string.IsNullOrWhiteSpace(flagPmtDelayDone))
            {
                var fd = flagPmtDelayDone.Trim();
                q = q.Where(o => (o.FlagPmtDelayDone ?? "0") == fd);
            }
            if (dateFrom.HasValue) q = q.Where(o => o.CreatedAt >= dateFrom.Value.Date);
            if (dateTo.HasValue) q = q.Where(o => o.CreatedAt <= dateTo.Value.Date.AddDays(1).AddTicks(-1));

            var orders = await q.OrderByDescending(o => o.Id).AsNoTracking().ToListAsync();
            var ids = orders.Select(o => o.Id).ToList();
            var lines = ids.Count == 0
                ? new List<SalesOrderLine>()
                : await db.SalesOrderLines.Where(l => l.OrgId == t.OrgId && ids.Contains(l.SalesOrderId)).AsNoTracking().ToListAsync();
            var dealerMap = (await db.Dealers.Where(d => d.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(d => d.DealerCode, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First().DealerName, StringComparer.OrdinalIgnoreCase);

            var items = orders.Select((o, idx) =>
            {
                var oLines = lines.Where(l => l.SalesOrderId == o.Id).ToList();
                return new
                {
                    index = idx + 1,
                    o.SoCode,
                    o.OrderType,
                    o.PayType,
                    o.DealerCode,
                    dealerName = dealerMap.GetValueOrDefault(o.DealerCode, ""),
                    soStatus = o.Status,
                    o.SPCode,
                    o.SORCode,
                    o.ExpectedMonth,
                    o.ProductionMonth,
                    o.ApprovedBy1,
                    o.ApprovedDate1,
                    o.ApprovedBy2,
                    o.ApprovedDate2,
                    flagPmtDelayDone = o.FlagPmtDelayDone ?? "0",
                    o.CreatedAt,
                    o.CreatedBy,
                    lines = oLines.Count,
                    requestedQty = oLines.Sum(l => l.RequestedQuantity),
                    approvedQty = oLines.Sum(l => l.ApprovedQuantity ?? 0)
                };
            }).ToList();

            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();

        app.MapGet("/api/sales/order-htc/{soCode}/details", async (
            string soCode, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            if (await CheckHTCDirectAsync(user, db, t.OrgId) is { } denied) return denied;
            var key = soCode.Trim().ToUpperInvariant();
            var o = await db.SalesOrders.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.SoCode.ToUpper() == key);
            if (o == null)
                return Err("ErrHTC.OrderSO_Upd_02", $"Không tìm thấy đơn hàng '{key}'.", 404);

            var lines = await db.SalesOrderLines.Where(l => l.OrgId == t.OrgId && l.SalesOrderId == o.Id).OrderBy(l => l.Id).AsNoTracking().ToListAsync();
            var specs = (await db.CarSpecs.Where(s => s.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(s => s.SpecCode, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First().SpecDesc ?? "", StringComparer.OrdinalIgnoreCase);
            var colors = await db.MstCarColors.Where(c => c.OrgId == t.OrgId).AsNoTracking().ToListAsync();

            var items = lines.Select((l, i) =>
            {
                var col = colors.FirstOrDefault(c => string.Equals(c.ModelCode, l.ModelCode, StringComparison.OrdinalIgnoreCase)
                    && string.Equals(c.ColorCode, l.ColorCode, StringComparison.OrdinalIgnoreCase));
                return new
                {
                    index = i + 1,
                    l.Id,
                    l.ModelCode,
                    l.SpecCode,
                    specDesc = l.SpecCode != null ? specs.GetValueOrDefault(l.SpecCode, "") : "",
                    l.ColorCode,
                    colorPairVN = col != null ? $"{col.ColorExtNameVN}/{col.ColorIntNameVN}" : "",
                    colorPairEN = col != null ? $"{col.ColorExtName}/{col.ColorIntName}" : "",
                    l.RequestedQuantity,
                    l.RequestedDate,
                    l.ApprovedQuantity,
                    l.ApprovedDate,
                    l.UnitPrice,
                    l.UnitPriceInit,
                    l.DepositDutyEndDate,
                    l.GrtEndDate,
                    l.CarDueDate,
                    l.CarId,
                    l.Remark
                };
            }).ToList();

            return Results.Ok(new { soCode = o.SoCode, soStatus = o.Status, count = items.Count, items });
        }).RequireAuthorization();

        app.MapPost("/api/sales/order-htc/flag-done", async (
            SalesOrderFlagDoneDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            if (await CheckHTCDirectAsync(user, db, t.OrgId) is { } denied) return denied;
            var items = dto.Items ?? new List<SalesOrderFlagDoneItemDto>();
            if (items.Count == 0)
                return Err("ErrHTC.OrderSO_Upd_02", "Chưa có đơn hàng nào thay đổi cờ xử lý phạt trả chậm.");

            var who = CurrentUser(user);
            var now = DateTime.Now;
            var updated = new List<string>();

            return await RunInTxAsync(db, async () =>
            {
                foreach (var it in items)
                {
                    var key = (it.SoCode ?? "").Trim().ToUpperInvariant();
                    var flag = (it.FlagPmtDelayDone ?? "").Trim();
                    if (flag != "0" && flag != "1")
                        return Err("ErrHTC.OrderSO_Upd_02", $"Giá trị FlagPmtDelayDone của '{key}' phải là '0' hoặc '1'.");

                    var so = await db.SalesOrders.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.SoCode.ToUpper() == key);
                    if (so == null)
                        return Err("ErrHTC.OrderSO_Upd_02", $"Không tìm thấy đơn hàng '{key}'.", 404);
                    if (so.Status != "A2")
                        return Err("ErrHTC.OrderSO_Upd_02", $"Đơn hàng '{key}' đang ở trạng thái '{so.Status}', chỉ cập nhật khi đã duyệt cấp 2 ('A2').");

                    so.FlagPmtDelayDone = flag;
                    so.UpdDTime = now;
                    so.UpdBy = who;
                    updated.Add(so.SoCode);
                }
                await db.SaveChangesAsync();
                return Results.Ok(new { count = updated.Count, updated });
            });
        }).RequireAuthorization();

        app.MapPost("/api/sales/order-htc/{soCode}/{action}", async (
            string soCode, string action, SalesOrderDecisionDto? dto, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            if (await CheckHTCDirectAsync(user, db, t.OrgId) is { } denied) return denied;
            var key = soCode.Trim().ToUpperInvariant();
            var act = action.Trim().ToLowerInvariant();
            var so = await db.SalesOrders.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.SoCode.ToUpper() == key);
            if (so == null)
                return Err("ErrHTC.OrderSO_Upd_02", $"Không tìm thấy đơn hàng '{key}'.", 404);

            var who = CurrentUser(user);
            var now = DateTime.Now;
            var lines = await db.SalesOrderLines.Where(l => l.OrgId == t.OrgId && l.SalesOrderId == so.Id).ToListAsync();

            if (act == "approve1")
            {
                if (so.Status != "P")
                    return Err("ErrHTC.OrderSO_Upd_02", $"Đơn hàng '{key}' đang ở '{so.Status}', chỉ duyệt cấp 1 khi 'P'.");

                if (!string.IsNullOrWhiteSpace(dto?.SPCode))
                {
                    var spCode = dto.SPCode.Trim().ToUpperInvariant();
                    var anyPolicy = await db.Masters.AnyAsync(m => m.OrgId == t.OrgId && m.Category == "SalesPolicy");
                    if (anyPolicy)
                    {
                        var pol = await db.Masters.FirstOrDefaultAsync(m => m.OrgId == t.OrgId && m.Category == "SalesPolicy" && m.Code.ToUpper() == spCode);
                        if (pol == null)
                            return Err("ErrHTC.Mst_SalesPolicy_CheckDB_SPCodeNotFound", $"Chính sách bán hàng '{spCode}' không tồn tại.");
                        if (pol.Status != "1")
                            return Err("ErrHTC.Mst_SalesPolicy_CheckDB_FlagActiveNotMatched", $"Chính sách bán hàng '{spCode}' đã ngưng sử dụng.");
                    }
                    so.SPCode = spCode;
                    so.SalesPolicy = spCode;
                }

                if (dto?.ProductionMonth.HasValue == true)
                {
                    var pm = new DateTime(dto.ProductionMonth.Value.Year, dto.ProductionMonth.Value.Month, 1);
                    if (so.OrderMonth.HasValue && pm < new DateTime(so.OrderMonth.Value.Year, so.OrderMonth.Value.Month, 1))
                        return Err("ErrHTC.OrderSOApprove1_InvalidProductionMonth", "Tháng sản xuất phải >= Tháng đặt hàng.");
                    so.ProductionMonth = pm;
                }
                if (dto?.ExpectedMonth.HasValue == true)
                {
                    var em = new DateTime(dto.ExpectedMonth.Value.Year, dto.ExpectedMonth.Value.Month, 1);
                    if (so.OrderMonth.HasValue && em < new DateTime(so.OrderMonth.Value.Year, so.OrderMonth.Value.Month, 1))
                        return Err("ErrHTC.OrderSOApprove1_InvalidExpectedMonth", "Tháng dự kiến giao phải >= Tháng đặt hàng.");
                    so.ExpectedMonth = em;
                }

                if (dto?.Lines != null && dto.Lines.Count > 0)
                {
                    foreach (var inLine in dto.Lines)
                    {
                        var match = lines.FirstOrDefault(l =>
                            (inLine.Id.HasValue && l.Id == inLine.Id.Value) ||
                            (string.Equals(l.ModelCode, inLine.ModelCode, StringComparison.OrdinalIgnoreCase) &&
                             string.Equals(l.SpecCode ?? "", inLine.SpecCode ?? "", StringComparison.OrdinalIgnoreCase) &&
                             string.Equals(l.ColorCode ?? "", inLine.ColorCode ?? "", StringComparison.OrdinalIgnoreCase)));
                        if (match == null)
                            return Err("ErrHTC.OrderSOApprove1_InputDetailNotCorrespondingWithDB", "Chi tiết duyệt đơn không khớp DB.");
                        if (inLine.ApprovedQuantity.HasValue)
                        {
                            if (inLine.ApprovedQuantity.Value < 0)
                                return Err("ErrHTC.OrderSOApprove1_InvalidDetailApprovedQuantity", "Số lượng duyệt phải >= 0.");
                            match.ApprovedQuantity = inLine.ApprovedQuantity.Value;
                        }
                        if (inLine.ApprovedDate.HasValue) match.ApprovedDate = inLine.ApprovedDate.Value;
                        if (inLine.UnitPriceInit.HasValue)
                        {
                            if (inLine.UnitPriceInit.Value < 1m)
                                return Err("ErrHTC.OrderSOApprove1_InvalidDetailUnitPriceInit", "Đơn giá duyệt phải >= 1.");
                            match.UnitPriceInit = inLine.UnitPriceInit.Value;
                        }
                        if (inLine.Remark != null) match.Remark = inLine.Remark.Trim();
                    }
                }

                so.Status = "A1";
                so.Approved1At = now;
                so.ApprovedDate1 = now;
                so.ApprovedDate ??= now;
                so.ApprovedBy1 = who;
                foreach (var l in lines)
                {
                    l.ApprovedQuantity ??= l.RequestedQuantity;
                    l.ApprovedDate ??= l.RequestedDate ?? now;
                    l.UnitPriceInit ??= l.UnitPrice > 0 ? l.UnitPrice : 1m;
                    l.LogLUDateTime = now;
                    l.LogLUBy = who;
                }
            }
            else if (act == "approve2")
            {
                if (so.Status != "A1")
                    return Err("ErrHTC.OrderSO_Upd_02", $"Đơn hàng '{key}' đang ở '{so.Status}', chỉ duyệt cấp 2 khi 'A1'.");

                if (dto?.FlagUnapprove == "1")
                {
                    so.Status = "P";
                    so.ApprovedDate2 = now;
                    so.ApprovedBy2 = who;
                }
                else
                {
                    so.Status = "A2";
                    so.Approved2At = now;
                    so.ApprovedDate2 = now;
                    so.ApprovedBy2 = who;

                    var existingCars = await db.CarVinMasters.CountAsync(c => c.OrgId == t.OrgId && c.SOCode == so.SoCode);
                    if (existingCars == 0)
                    {
                        var counter = await db.SeqCounters.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.SeqTableName == "Seq_Car");
                        if (counter == null)
                        {
                            counter = new SeqCounter { OrgId = t.OrgId, SeqTableName = "Seq_Car", LastValue = 0 };
                            db.SeqCounters.Add(counter);
                        }
                        var ordM = so.OrderMonth ?? so.CreatedAt;
                        foreach (var l in lines)
                        {
                            var qty = l.ApprovedQuantity ?? l.RequestedQuantity;
                            for (int qIdx = 0; qIdx < qty; qIdx++)
                            {
                                counter.LastValue += 1;
                                var seq = counter.LastValue % 100000L;
                                var carId = $"{ordM:yyMM}C{seq:00000}{l.ModelCode}";
                                var priceInit = l.UnitPriceInit ?? (l.UnitPrice > 0 ? l.UnitPrice : 0m);
                                db.CarVinMasters.Add(new CarVinMaster
                                {
                                    OrgId = t.OrgId,
                                    CarId = carId,
                                    VIN = "",
                                    SOCode = so.SoCode,
                                    ModelCode = l.ModelCode,
                                    SpecCode = l.SpecCode,
                                    ColorCode = l.ColorCode,
                                    DealerCode = so.DealerCode,
                                    UnitPriceInit = priceInit,
                                    UnitPriceActual = priceInit,
                                    PaymentStatus = "P",
                                    DeliveryStatus = "P",
                                    SellStatus = "P",
                                    MapVINRanking = "5.0",
                                    FlagAllowChangeVIN = "1",
                                    FlagActive = "1",
                                    CarCancelType = "NONE",
                                    TTCStatus = "0",
                                    CPTCStatus = "0",
                                    CreatedDate = now,
                                    CreatedBy = who,
                                    LogLUDateTime = now,
                                    LogLUBy = who
                                });
                            }
                        }
                    }
                }
            }
            else if (act == "reject")
            {
                if (so.Status != "P" && so.Status != "A1")
                    return Err("ErrHTC.OrderSO_Upd_02", $"Đơn hàng '{key}' đang ở '{so.Status}', không thể từ chối.");
                so.Status = "R";
                so.RejectedAt = now;
                so.RejectReason = dto?.Remark ?? "";
            }
            else
                return Err("ErrHTC.OrderSO_Upd_02", $"Hành động '{action}' không hợp lệ.");

            so.UpdDTime = now;
            so.UpdBy = who;
            await db.SaveChangesAsync();
            return Results.Ok(new { so.SoCode, soStatus = so.Status, so.ApprovedBy1, so.ApprovedBy2, so.ApprovedDate1, so.ApprovedDate2 });
        }).RequireAuthorization();

        // =========================================================================
        // 4. FrmMngLC — Quản lý Thư tín dụng L/C (CT_LC)
        // =========================================================================
        app.MapGet("/api/sales/lc-manage", async (
            AppDbContext db, ITenantContext t, ClaimsPrincipal user,
            string? lcNo, string? contractNo, string? bankName,
            DateTime? createdDateFrom, DateTime? createdDateTo, bool? checkWH) =>
        {
            if (await CheckHTCDirectAsync(user, db, t.OrgId) is { } denied) return denied;

            var q = db.CtLcs.Where(l => l.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(lcNo))
            {
                var kw = $"%{LikeEsc(lcNo.Trim().ToUpperInvariant())}%";
                q = q.Where(l => EF.Functions.Like(l.LCNo.ToUpper(), kw, "\\"));
            }
            if (!string.IsNullOrWhiteSpace(contractNo))
            {
                var ckw = $"%{LikeEsc(contractNo.Trim().ToUpperInvariant())}%";
                q = q.Where(l => EF.Functions.Like(l.ContractNo.ToUpper(), ckw, "\\"));
            }
            if (!string.IsNullOrWhiteSpace(bankName))
            {
                var bkw = $"%{LikeEsc(bankName.Trim().ToUpperInvariant())}%";
                q = q.Where(l => l.BankName != null && EF.Functions.Like(l.BankName.ToUpper(), bkw, "\\"));
            }
            if (createdDateFrom.HasValue) q = q.Where(l => l.CreatedDate >= createdDateFrom.Value.Date);
            if (createdDateTo.HasValue) q = q.Where(l => l.CreatedDate <= createdDateTo.Value.Date.AddDays(1).AddTicks(-1));

            var rows = await q.OrderByDescending(l => l.Id).AsNoTracking().ToListAsync();
            var lcNos = rows.Select(r => r.LCNo.ToUpperInvariant()).ToList();
            var pls = lcNos.Count == 0
                ? new List<PackingList>()
                : await db.PackingLists.Where(p => p.OrgId == t.OrgId && lcNos.Contains(p.LcNo.ToUpper())).AsNoTracking().ToListAsync();

            var items = rows.Select((l, i) => new
            {
                index = i + 1,
                l.LCNo,
                l.ContractNo,
                l.BankName,
                l.CreatedDate,
                l.CreatedBy,
                l.LogLUDateTime,
                l.LogLUBy,
                packingListCount = pls.Count(p => string.Equals(p.LcNo, l.LCNo, StringComparison.OrdinalIgnoreCase))
            }).ToList();

            return Results.Ok(new { dataWH = checkWH ?? false, count = items.Count, items });
        }).RequireAuthorization();

        app.MapPost("/api/sales/lc-manage/create", async (
            SalesCreateLcDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            if (await CheckHTCDirectAsync(user, db, t.OrgId) is { } denied) return denied;
            var lcNo = (dto.LCNo ?? "").Trim().ToUpperInvariant();
            var contractNo = (dto.ContractNo ?? "").Trim().ToUpperInvariant();
            if (lcNo.Length < 5)
                return Err("ErrHTC.ContractLCCreate_InvalidLCNo", "Số L/C phải từ 5 ký tự trở lên.");
            if (string.IsNullOrWhiteSpace(contractNo))
                return Err("ErrHTC.ContractLCCreate_InvalidContractNo", "Số hợp đồng ngoại không được để trống.");
            if (await db.CtLcs.AnyAsync(l => l.OrgId == t.OrgId && l.LCNo.ToUpper() == lcNo))
                return Err("ErrHTC.CommonAppData_ContractLCFound", $"Số L/C '{lcNo}' đã tồn tại.");
            if (!await db.CtContractOverseas.AnyAsync(c => c.OrgId == t.OrgId && c.ContractNo.ToUpper() == contractNo))
                return Err("ErrHTC.ContractLCCreate_InvalidContractNo", $"Không tìm thấy hợp đồng ngoại '{contractNo}'.");

            var who = CurrentUser(user);
            var now = DateTime.Now;
            var entity = new CtLc
            {
                OrgId = t.OrgId,
                LCNo = lcNo,
                ContractNo = contractNo,
                BankName = string.IsNullOrWhiteSpace(dto.BankName) ? "" : dto.BankName.Trim(),
                CreatedDate = now,
                CreatedBy = who,
                LogLUDateTime = now,
                LogLUBy = who
            };
            db.CtLcs.Add(entity);
            await db.SaveChangesAsync();
            return Results.Ok(new { entity.LCNo, entity.ContractNo, entity.BankName, entity.CreatedDate, entity.CreatedBy });
        }).RequireAuthorization();

        app.MapPost("/api/sales/lc-manage/delete", async (
            SalesLcDeleteDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            if (await CheckHTCDirectAsync(user, db, t.OrgId) is { } denied) return denied;
            var keys = (dto.LCNos ?? new List<string>())
                .Where(s => !string.IsNullOrWhiteSpace(s))
                .Select(s => s.Trim().ToUpperInvariant())
                .Distinct().ToList();
            if (keys.Count == 0)
                return Err("ErrHTC.ContractLCDelete", "Chưa chọn L/C cần xóa.");

            var rows = await db.CtLcs.Where(l => l.OrgId == t.OrgId && keys.Contains(l.LCNo.ToUpper())).ToListAsync();
            if (rows.Count == 0)
                return Err("ErrHTC.CommonAppData_ContractLCNotFound", "Không tìm thấy L/C cần xóa.", 404);

            var lcUpper = rows.Select(r => r.LCNo.ToUpperInvariant()).ToList();
            var usedPl = await db.PackingLists.FirstOrDefaultAsync(p => p.OrgId == t.OrgId && lcUpper.Contains(p.LcNo.ToUpper()));
            if (usedPl != null)
                return Err("ErrHTC.ContractLCDelete", $"L/C '{usedPl.LcNo}' đã có Packing List '{usedPl.PLNo}', không thể xóa.");

            db.CtLcs.RemoveRange(rows);
            await db.SaveChangesAsync();
            return Results.Ok(new { deleted = rows.Count, lcNos = rows.Select(r => r.LCNo).ToList() });
        }).RequireAuthorization();

        // =========================================================================
        // 5. FrmMngPL — Quản lý Packing List (CT_PackingList / CT_PackingListDetail / Car_VIN)
        // =========================================================================
        app.MapGet("/api/sales/pl-manage", async (
            AppDbContext db, ITenantContext t, ClaimsPrincipal user,
            string? plNo, string? lcNo, string? contractNo, string? vin,
            string? plStatus, string? portCode, string? plType,
            DateTime? createdDateFrom, DateTime? createdDateTo, bool? checkWH) =>
        {
            if (await CheckHTCDirectAsync(user, db, t.OrgId) is { } denied) return denied;

            var q = db.PackingLists.Where(p => p.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(plNo))
            {
                var kw = $"%{LikeEsc(plNo.Trim().ToUpperInvariant())}%";
                q = q.Where(p => EF.Functions.Like(p.PLNo.ToUpper(), kw, "\\"));
            }
            if (!string.IsNullOrWhiteSpace(lcNo))
            {
                var lkw = $"%{LikeEsc(lcNo.Trim().ToUpperInvariant())}%";
                q = q.Where(p => EF.Functions.Like(p.LcNo.ToUpper(), lkw, "\\"));
            }
            if (!string.IsNullOrWhiteSpace(plStatus))
            {
                var st = plStatus.Trim().ToUpperInvariant();
                q = q.Where(p => p.PLStatus.ToUpper() == st);
            }
            if (!string.IsNullOrWhiteSpace(portCode))
            {
                var pc = portCode.Trim().ToUpperInvariant();
                q = q.Where(p => p.PortCode != null && p.PortCode.ToUpper() == pc);
            }
            if (!string.IsNullOrWhiteSpace(plType))
            {
                var pt = plType.Trim().ToUpperInvariant();
                q = q.Where(p => p.PLType != null && p.PLType.ToUpper() == pt);
            }
            if (createdDateFrom.HasValue) q = q.Where(p => p.CreatedAt >= createdDateFrom.Value.Date);
            if (createdDateTo.HasValue) q = q.Where(p => p.CreatedAt <= createdDateTo.Value.Date.AddDays(1).AddTicks(-1));
            if (!string.IsNullOrWhiteSpace(contractNo))
            {
                var ckw = $"%{LikeEsc(contractNo.Trim().ToUpperInvariant())}%";
                var lcNos = db.CtLcs.Where(l => l.OrgId == t.OrgId && EF.Functions.Like(l.ContractNo.ToUpper(), ckw, "\\"))
                    .Select(l => l.LCNo.ToUpper());
                q = q.Where(p => lcNos.Contains(p.LcNo.ToUpper()));
            }
            if (!string.IsNullOrWhiteSpace(vin))
            {
                var vkw = $"%{LikeEsc(vin.Trim().ToUpperInvariant())}%";
                var plIds = db.PackingListVins.Where(v => v.OrgId == t.OrgId && EF.Functions.Like(v.Vin.ToUpper(), vkw, "\\"))
                    .Select(v => v.PLId);
                q = q.Where(p => plIds.Contains(p.Id));
            }

            var pls = await q.OrderByDescending(p => p.Id).AsNoTracking().ToListAsync();
            var plIdsList = pls.Select(p => p.Id).ToList();
            var plVins = plIdsList.Count == 0
                ? new List<PackingListVin>()
                : await db.PackingListVins.Where(v => v.OrgId == t.OrgId && plIdsList.Contains(v.PLId)).AsNoTracking().ToListAsync();
            var lcContracts = (await db.CtLcs.Where(l => l.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(l => l.LCNo, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First().ContractNo, StringComparer.OrdinalIgnoreCase);

            var items = pls.Select((p, idx) => new
            {
                index = idx + 1,
                p.PLNo,
                p.LcNo,
                contractNo = lcContracts.GetValueOrDefault(p.LcNo, ""),
                p.PortCode,
                p.PLType,
                p.DeclarationNo,
                p.ShippingDateStart,
                p.ShippingDateEndExpected,
                p.ShippingDateEnd,
                p.PLStatus,
                p.CreatedAt,
                p.CreatedBy,
                p.LogLUDateTime,
                p.LogLUBy,
                vinCount = plVins.Count(v => v.PLId == p.Id)
            }).ToList();

            return Results.Ok(new { dataWH = checkWH ?? false, count = items.Count, items });
        }).RequireAuthorization();

        app.MapGet("/api/sales/pl-manage/{plNo}/details", async (
            string plNo, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            if (await CheckHTCDirectAsync(user, db, t.OrgId) is { } denied) return denied;
            var key = plNo.Trim().ToUpperInvariant();
            var pl = await db.PackingLists.FirstOrDefaultAsync(p => p.OrgId == t.OrgId && p.PLNo.ToUpper() == key);
            if (pl == null)
                return Err("ErrHTC.CommonAppData_ContractPackingListNotFound", $"Không tìm thấy Packing List '{key}'.", 404);

            var plVins = await db.PackingListVins.Where(v => v.OrgId == t.OrgId && v.PLId == pl.Id).OrderBy(v => v.Id).AsNoTracking().ToListAsync();
            var vins = plVins.Select(v => v.Vin).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            var carMap = vins.Count == 0
                ? new Dictionary<string, CarVinMaster>(StringComparer.OrdinalIgnoreCase)
                : (await db.CarVinMasters.Where(c => c.OrgId == t.OrgId && vins.Contains(c.VIN)).AsNoTracking().ToListAsync())
                    .GroupBy(c => c.VIN, StringComparer.OrdinalIgnoreCase)
                    .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

            var items = plVins.Select((pv, idx) =>
            {
                carMap.TryGetValue(pv.Vin, out var cv);
                return new
                {
                    index = idx + 1,
                    pl.PLNo,
                    vin = pv.Vin,
                    pv.CrateType,
                    carId = cv?.CarId ?? "",
                    modelCode = cv?.ModelCode ?? "",
                    specCode = cv?.SpecCode ?? "",
                    colorCode = cv?.ColorCode ?? "",
                    engineNo = cv?.EngineNo ?? "",
                    flagRepair = cv?.FlagRepair ?? "0",
                    repairRemark = cv?.RepairRemark ?? "",
                    storageCodeCurrent = cv?.StorageCodeCurrent ?? ""
                };
            }).ToList();

            return Results.Ok(new { pl.PLNo, pl.PLStatus, pl.PLType, count = items.Count, items });
        }).RequireAuthorization();

        app.MapPost("/api/sales/pl-manage/delete", async (
            SalesPlDeleteDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            if (await CheckHTCDirectAsync(user, db, t.OrgId) is { } denied) return denied;
            var keys = (dto.PLNos ?? new List<string>()).Where(s => !string.IsNullOrWhiteSpace(s))
                .Select(s => s.Trim().ToUpperInvariant()).Distinct().ToList();
            if (keys.Count == 0)
                return Err("ErrHTC.ContractPackingListDelete", "Chưa chọn Packing List cần xóa.");

            var pls = await db.PackingLists.Where(p => p.OrgId == t.OrgId && keys.Contains(p.PLNo.ToUpper())).ToListAsync();
            if (pls.Count == 0)
                return Err("ErrHTC.CommonAppData_ContractPackingListNotFound", "Không tìm thấy Packing List.", 404);

            foreach (var pl in pls)
            {
                if (!string.IsNullOrWhiteSpace(pl.DeclarationNo))
                    return Err("ErrHTC.ContractPackingListDelete_PackingListInUse", $"Packing List '{pl.PLNo}' đã gắn Tờ khai '{pl.DeclarationNo}'.");
                if (string.Equals(pl.PLType, "HTMV", StringComparison.OrdinalIgnoreCase) && string.Equals(pl.PLStatus, "F", StringComparison.OrdinalIgnoreCase))
                    return Err("ErrHTC.ContractPackingListDelete_InvalidPLStatus", $"Packing List HTMV '{pl.PLNo}' đã ở trạng thái 'F', không thể xóa.");

                var plVins = await db.PackingListVins.Where(v => v.OrgId == t.OrgId && v.PLId == pl.Id).Select(v => v.Vin).ToListAsync();
                if (plVins.Count > 0)
                {
                    var mapped = await db.CarVinMasters.FirstOrDefaultAsync(c => c.OrgId == t.OrgId && plVins.Contains(c.VIN) && c.MappedVin != null && c.MappedVin != "");
                    if (mapped != null)
                        return Err("ErrHTC.ContractPackingListDelete_VINMapped", $"VIN '{mapped.VIN}' trong PL '{pl.PLNo}' đã map xe '{mapped.CarId}', không thể xóa.");
                }
            }

            return await RunInTxAsync(db, async () =>
            {
                var ids = pls.Select(p => p.Id).ToList();
                var dtl = await db.PackingListVins.Where(v => v.OrgId == t.OrgId && ids.Contains(v.PLId)).ToListAsync();
                db.PackingListVins.RemoveRange(dtl);
                db.PackingLists.RemoveRange(pls);
                await db.SaveChangesAsync();
                return Results.Ok(new { deleted = pls.Count, plNos = pls.Select(p => p.PLNo).ToList() });
            });
        }).RequireAuthorization();

        app.MapPost("/api/sales/pl-manage/{plNo}/approve", async (
            string plNo, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            if (await CheckHTCDirectAsync(user, db, t.OrgId) is { } denied) return denied;
            var key = plNo.Trim().ToUpperInvariant();
            var pl = await db.PackingLists.FirstOrDefaultAsync(p => p.OrgId == t.OrgId && p.PLNo.ToUpper() == key);
            if (pl == null)
                return Err("ErrHTC.CommonAppData_ContractPackingListNotFound", $"Không tìm thấy Packing List '{key}'.", 404);
            if (!string.Equals(pl.PLType, "HTMV", StringComparison.OrdinalIgnoreCase))
                return Err("ErrHTC.ContractPackingListApproved", $"Packing List '{key}' thuộc loại '{pl.PLType}', chỉ duyệt PL HTMV.");
            if (!string.Equals(pl.PLStatus, "P", StringComparison.OrdinalIgnoreCase))
                return Err("ErrHTC.ContractPackingListApproved", $"Packing List '{key}' đang ở '{pl.PLStatus}', chỉ duyệt khi 'P'.");

            var who = CurrentUser(user);
            var now = DateTime.Now;
            return await RunInTxAsync(db, async () =>
            {
                pl.PLStatus = "F";
                pl.LogLUDateTime = now;
                pl.LogLUBy = who;

                var vins = await db.PackingListVins.Where(v => v.OrgId == t.OrgId && v.PLId == pl.Id).Select(v => v.Vin).ToListAsync();
                var pdiDtls = vins.Count == 0
                    ? new List<HtmvPdiDtl>()
                    : await db.HtmvPdiDtls.Where(h => h.OrgId == t.OrgId && vins.Contains(h.VIN)).ToListAsync();
                foreach (var h in pdiDtls)
                {
                    h.PDIStorageStatus = "F";
                    h.LogLUDateTime = now;
                    h.LogLUBy = who;
                }
                await db.SaveChangesAsync();
                return Results.Ok(new { pl.PLNo, pl.PLStatus, updatedPdi = pdiDtls.Count });
            });
        }).RequireAuthorization();

        app.MapPost("/api/sales/pl-manage/update-dates", async (
            SalesPlUpdateDatesDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            if (await CheckHTCDirectAsync(user, db, t.OrgId) is { } denied) return denied;
            var rows = dto.Items ?? new List<SalesPlUpdateDateItemDto>();
            if (rows.Count == 0)
                return Err("ErrHTC.ContractPackingListUpdate", "Không có dòng Packing List nào để cập nhật.");

            var who = CurrentUser(user);
            var now = DateTime.Now;
            var updated = new List<string>();

            return await RunInTxAsync(db, async () =>
            {
                foreach (var r in rows)
                {
                    var key = (r.PLNo ?? "").Trim().ToUpperInvariant();
                    var pl = await db.PackingLists.FirstOrDefaultAsync(p => p.OrgId == t.OrgId && p.PLNo.ToUpper() == key);
                    if (pl == null)
                        return Err("ErrHTC.CommonAppData_ContractPackingListNotFound", $"Không tìm thấy Packing List '{key}'.", 404);

                    if (dto.UpdateExpectedOnly)
                    {
                        if (pl.ShippingDateEnd.HasValue)
                            return Err("ErrHTC.ContractPackingListUpdate", $"PL '{key}' đã có ngày đến cảng thực tế, không thể sửa ngày dự kiến.");
                        if (!r.ShippingDateEndExpected.HasValue)
                            return Err("ErrHTC.ContractPackingListUpdate_ShippingDateExpectedISNull", $"PL '{key}' thiếu ngày DK đến cảng.");
                        if (r.ShippingDateEndExpected.Value.Date < pl.ShippingDateStart.Date)
                            return Err("ErrHTC.ContractPackingListUpdate_InvalidShippingDateExpected", $"PL '{key}' ngày DK đến cảng phải >= ngày lên tàu.");
                        pl.ShippingDateEndExpected = r.ShippingDateEndExpected.Value;
                    }
                    else
                    {
                        if (!r.ShippingDateStart.HasValue || !r.ShippingDateEnd.HasValue)
                            return Err("ErrHTC.ContractPackingListUpdate_InvalidShippingDate", $"PL '{key}' phải nhập đủ cả ngày lên tàu và ngày đến cảng thực tế.");
                        if (r.ShippingDateEnd.Value.Date < r.ShippingDateStart.Value.Date)
                            return Err("ErrHTC.ContractPackingListUpdate_InvalidShippingDate", $"PL '{key}' ngày đến cảng phải >= ngày lên tàu.");
                        pl.ShippingDateStart = r.ShippingDateStart.Value;
                        pl.ShippingDateEnd = r.ShippingDateEnd.Value;
                    }
                    pl.LogLUDateTime = now;
                    pl.LogLUBy = who;
                    updated.Add(pl.PLNo);
                }
                await db.SaveChangesAsync();
                return Results.Ok(new { count = updated.Count, updated });
            });
        }).RequireAuthorization();

        app.MapPost("/api/sales/pl-manage/update-vin-repair", async (
            SalesPlVinRepairDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            if (await CheckHTCDirectAsync(user, db, t.OrgId) is { } denied) return denied;
            var rows = dto.Items ?? new List<SalesPlVinRepairItemDto>();
            if (rows.Count == 0)
                return Err("ErrHTC.CarVINUpdate", "Không có dòng VIN nào để cập nhật.");

            var who = CurrentUser(user);
            var now = DateTime.Now;
            var updated = new List<string>();
            return await RunInTxAsync(db, async () =>
            {
                foreach (var r in rows)
                {
                    var vin = (r.VIN ?? "").Trim().ToUpperInvariant();
                    var fr = (r.FlagRepair ?? "0").Trim();
                    if (fr != "0" && fr != "1")
                        return Err("ErrHTC.CarVINUpdate", $"FlagRepair cho VIN '{vin}' chỉ chấp nhận '0' hoặc '1'.");
                    var cv = await db.CarVinMasters.FirstOrDefaultAsync(c => c.OrgId == t.OrgId && c.VIN.ToUpper() == vin);
                    if (cv == null)
                        return Err("ErrHTC.CarVINUpdate_InvalidVIN", $"Không tìm thấy VIN '{vin}'.", 404);
                    cv.FlagRepair = fr;
                    cv.RepairRemark = r.RepairRemark ?? cv.RepairRemark;
                    cv.LogLUDateTime = now;
                    cv.LogLUBy = who;
                    updated.Add(cv.VIN);
                }
                await db.SaveChangesAsync();
                return Results.Ok(new { count = updated.Count, updated });
            });
        }).RequireAuthorization();

        // =========================================================================
        // 6. Contract\FrmMngDC — Quản lý Hợp đồng đại lý (CT_DealerContract / Detail)
        // =========================================================================
        app.MapGet("/api/sales/dc-manage", async (
            AppDbContext db, ITenantContext t, ClaimsPrincipal user,
            string? dealerContractNo, string? dealerContractNoUser, string? dealerCode,
            string? status, string? carId, string? soCode,
            DateTime? contractDateFrom, DateTime? contractDateTo,
            DateTime? createdDateFrom, DateTime? createdDateTo,
            DateTime? receiptDateFrom, DateTime? receiptDateTo, bool? checkWH) =>
        {
            var (scopeDenied, dcFilter) = await ScopeDealerFilterAsync(user, db, t.OrgId, dealerCode);
            if (scopeDenied != null) return scopeDenied;

            var q = db.DealerContracts.Where(c => c.OrgId == t.OrgId);
            if (dcFilter != null) q = q.Where(c => c.DealerCode == dcFilter);
            if (!string.IsNullOrWhiteSpace(dealerContractNo))
            {
                var kw = $"%{LikeEsc(dealerContractNo.Trim().ToUpperInvariant())}%";
                q = q.Where(c => EF.Functions.Like(c.DealerContractNo.ToUpper(), kw, "\\"));
            }
            if (!string.IsNullOrWhiteSpace(dealerContractNoUser))
            {
                var ukw = $"%{LikeEsc(dealerContractNoUser.Trim().ToUpperInvariant())}%";
                q = q.Where(c => c.DealerContractNoUser != null && EF.Functions.Like(c.DealerContractNoUser.ToUpper(), ukw, "\\"));
            }
            if (!string.IsNullOrWhiteSpace(status))
            {
                var st = status.Trim().ToUpperInvariant();
                q = q.Where(c => c.Status.ToUpper() == st);
            }
            if (contractDateFrom.HasValue) q = q.Where(c => c.ContractDate >= contractDateFrom.Value.Date);
            if (contractDateTo.HasValue) q = q.Where(c => c.ContractDate <= contractDateTo.Value.Date.AddDays(1).AddTicks(-1));
            if (createdDateFrom.HasValue) q = q.Where(c => c.CreatedAt >= createdDateFrom.Value.Date);
            if (createdDateTo.HasValue) q = q.Where(c => c.CreatedAt <= createdDateTo.Value.Date.AddDays(1).AddTicks(-1));
            if (receiptDateFrom.HasValue) q = q.Where(c => c.ReceiptContractDate >= receiptDateFrom.Value.Date);
            if (receiptDateTo.HasValue) q = q.Where(c => c.ReceiptContractDate <= receiptDateTo.Value.Date.AddDays(1).AddTicks(-1));

            if (!string.IsNullOrWhiteSpace(carId) || !string.IsNullOrWhiteSpace(soCode))
            {
                var ckw = !string.IsNullOrWhiteSpace(carId) ? $"%{LikeEsc(carId.Trim().ToUpperInvariant())}%" : null;
                var skw = !string.IsNullOrWhiteSpace(soCode) ? $"%{LikeEsc(soCode.Trim().ToUpperInvariant())}%" : null;
                var matchedIds = from d in db.DealerContractDetails.Where(x => x.OrgId == t.OrgId)
                                 where (ckw == null || EF.Functions.Like(d.CarId.ToUpper(), ckw, "\\"))
                                    && (skw == null || db.CarVinMasters.Any(cv => cv.OrgId == t.OrgId
                                        && (cv.CarId == d.CarId || cv.VIN == d.CarId)
                                        && cv.SOCode != null && EF.Functions.Like(cv.SOCode.ToUpper(), skw, "\\")))
                                 select d.DealerContractId;
                q = q.Where(c => matchedIds.Contains(c.Id));
            }

            var list = await q.OrderByDescending(c => c.Id).AsNoTracking().ToListAsync();
            var ids = list.Select(c => c.Id).ToList();
            var dtls = ids.Count == 0
                ? new List<DealerContractDetail>()
                : await db.DealerContractDetails.Where(d => d.OrgId == t.OrgId && ids.Contains(d.DealerContractId)).AsNoTracking().ToListAsync();
            var dealers = (await db.Dealers.Where(d => d.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(d => d.DealerCode, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First().DealerName, StringComparer.OrdinalIgnoreCase);

            var items = list.Select((c, idx) => new
            {
                index = idx + 1,
                c.DealerContractNo,
                c.DealerContractNoUser,
                c.DealerContractRoot,
                c.DealerCode,
                dealerName = dealers.GetValueOrDefault(c.DealerCode, ""),
                c.ContractDate,
                c.ReceiptContractDate,
                c.TotalAmount,
                contractStatus = c.Status,
                c.CreatedAt,
                c.ApprovedAt,
                c.ApprovedBy,
                c.Remark,
                carCount = dtls.Count(d => d.DealerContractId == c.Id)
            }).ToList();

            return Results.Ok(new { dataWH = checkWH ?? false, count = items.Count, items });
        }).RequireAuthorization();

        app.MapGet("/api/sales/dc-manage/{dcNo}/details", async (
            string dcNo, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            var key = dcNo.Trim().ToUpperInvariant();
            var dc = await db.DealerContracts.FirstOrDefaultAsync(c => c.OrgId == t.OrgId && c.DealerContractNo.ToUpper() == key);
            if (dc == null)
                return Err("ErrHTC.CommonAppData_ContractDealerContractNotFound", $"Không tìm thấy hợp đồng đại lý '{key}'.", 404);
            if (await CheckDealerAccessAsync(user, db, t.OrgId, dc.DealerCode) is { } denied) return denied;

            var dtls = await db.DealerContractDetails.Where(d => d.OrgId == t.OrgId && d.DealerContractId == dc.Id).OrderBy(d => d.Id).AsNoTracking().ToListAsync();
            var carIds = dtls.Select(d => d.CarId).Distinct().ToList();
            var cars = carIds.Count == 0
                ? new List<CarVinMaster>()
                : await db.CarVinMasters.Where(c => c.OrgId == t.OrgId && ((c.CarId != null && carIds.Contains(c.CarId)) || carIds.Contains(c.VIN))).AsNoTracking().ToListAsync();
            var specs = (await db.CarSpecs.Where(s => s.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(s => s.SpecCode, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First().SpecDesc ?? "", StringComparer.OrdinalIgnoreCase);
            var colors = await db.MstCarColors.Where(c => c.OrgId == t.OrgId).AsNoTracking().ToListAsync();

            var items = dtls.Select((d, idx) =>
            {
                var cv = cars.FirstOrDefault(c => string.Equals(c.CarId, d.CarId, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(c.VIN, d.CarId, StringComparison.OrdinalIgnoreCase));
                var col = cv != null ? colors.FirstOrDefault(x => string.Equals(x.ModelCode, cv.ModelCode, StringComparison.OrdinalIgnoreCase)
                    && string.Equals(x.ColorCode, cv.ColorCode, StringComparison.OrdinalIgnoreCase)) : null;
                return new
                {
                    index = idx + 1,
                    dc.DealerContractNo,
                    d.CarId,
                    vin = cv?.VIN ?? "",
                    soCode = cv?.SOCode ?? "",
                    modelCode = cv?.ModelCode ?? "",
                    specCode = cv?.SpecCode ?? "",
                    specDesc = cv?.SpecCode != null ? specs.GetValueOrDefault(cv.SpecCode, "") : "",
                    colorCode = cv?.ColorCode ?? "",
                    colorPairVN = col != null ? $"{col.ColorExtNameVN}/{col.ColorIntNameVN}" : "",
                    d.UnitPrice,
                    d.ContractDetailStatus
                };
            }).ToList();

            return Results.Ok(new { dc.DealerContractNo, contractStatus = dc.Status, dc.TotalAmount, count = items.Count, items });
        }).RequireAuthorization();

        app.MapPost("/api/sales/dc-manage/update-receipt", async (
            SalesDcUpdateReceiptDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            if (await CheckHTCDirectAsync(user, db, t.OrgId) is { } denied) return denied;
            var rows = dto.Items ?? new List<SalesDcUpdateReceiptItemDto>();
            if (rows.Count == 0)
                return Err("ErrHTC.ContractDealerContractUpdate_TableNotNull", "Không có thay đổi ngày nhận hợp đồng.");

            var updated = new List<string>();
            return await RunInTxAsync(db, async () =>
            {
                foreach (var r in rows)
                {
                    var key = (r.DealerContractNo ?? "").Trim().ToUpperInvariant();
                    var dc = await db.DealerContracts.FirstOrDefaultAsync(c => c.OrgId == t.OrgId && c.DealerContractNo.ToUpper() == key);
                    if (dc == null)
                        return Err("ErrHTC.CommonAppData_ContractDealerContractNotFound", $"Không tìm thấy hợp đồng '{key}'.", 404);
                    dc.ReceiptContractDate = r.ReceiptContractDate;
                    updated.Add(dc.DealerContractNo);
                }
                await db.SaveChangesAsync();
                return Results.Ok(new { count = updated.Count, updated });
            });
        }).RequireAuthorization();

        app.MapPost("/api/sales/dc-manage/{dcNo}/{action}", async (
            string dcNo, string action, SalesDcDecisionDto? dto, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            if (await CheckHTCDirectAsync(user, db, t.OrgId) is { } denied) return denied;
            var key = dcNo.Trim().ToUpperInvariant();
            var act = action.Trim().ToLowerInvariant();
            var dc = await db.DealerContracts.FirstOrDefaultAsync(c => c.OrgId == t.OrgId && c.DealerContractNo.ToUpper() == key);
            if (dc == null)
                return Err("ErrHTC.CommonAppData_ContractDealerContractNotFound", $"Không tìm thấy hợp đồng '{key}'.", 404);

            var who = CurrentUser(user);
            var now = DateTime.Now;
            var dtls = await db.DealerContractDetails.Where(d => d.OrgId == t.OrgId && d.DealerContractId == dc.Id).ToListAsync();
            var dtlCarIds = dtls.Select(d => d.CarId).Where(s => !string.IsNullOrWhiteSpace(s)).ToList();
            var cars = dtlCarIds.Count == 0
                ? new List<CarVinMaster>()
                : await db.CarVinMasters.Where(c => c.OrgId == t.OrgId && ((c.CarId != null && dtlCarIds.Contains(c.CarId)) || dtlCarIds.Contains(c.VIN))).ToListAsync();

            if (act == "approve")
            {
                if (dc.Status != "P")
                    return Err("ErrHTC.CommonAppData_ContractDealerContractStatusNotMatched", $"Hợp đồng '{key}' đang ở '{dc.Status}', chỉ duyệt khi 'P'.");
                var noUser = !string.IsNullOrWhiteSpace(dto?.DealerContractNoUser)
                    ? dto!.DealerContractNoUser!.Trim()
                    : (dc.DealerContractNoUser ?? "");
                if (!string.IsNullOrWhiteSpace(dto?.DealerContractNoUser) && noUser.Length < 5)
                    return Err("ErrHTC.ContractDealerContractCreate_InvalidDealerContractNoUser", "Số hợp đồng người dùng phải từ 5 ký tự trở lên.");
                if (!string.IsNullOrWhiteSpace(noUser)) dc.DealerContractNoUser = noUser;
                if (dto?.ContractDate.HasValue == true) dc.ContractDate = dto.ContractDate.Value;
                dc.Status = "A";
                dc.ApprovedAt = now;
                dc.ApprovedBy = who;
                if (!string.IsNullOrWhiteSpace(dto?.Remark)) dc.Remark = dto.Remark.Trim();
                foreach (var d in dtls) d.ContractDetailStatus = "A";
                foreach (var cv in cars)
                {
                    cv.DlrCtrNo = dc.DealerContractNo;
                    cv.FlagDealerContractDMS40 = "0";
                    cv.LogLUDateTime = now;
                    cv.LogLUBy = who;
                }
            }
            else if (act == "reject")
            {
                if (dc.Status != "P")
                    return Err("ErrHTC.CommonAppData_ContractDealerContractStatusNotMatched", $"Hợp đồng '{key}' đang ở '{dc.Status}', chỉ từ chối khi 'P'.");
                dc.Status = "R";
                dc.ApprovedAt = now;
                dc.ApprovedBy = who;
                if (!string.IsNullOrWhiteSpace(dto?.Remark)) dc.Remark = dto.Remark.Trim();
                foreach (var d in dtls) d.ContractDetailStatus = "R";
                foreach (var cv in cars)
                {
                    cv.DlrCtrNo = null;
                    cv.LogLUDateTime = now;
                    cv.LogLUBy = who;
                }
            }
            else if (act == "cancel")
            {
                if (dc.Status != "A")
                    return Err("ErrHTC.CommonAppData_ContractDealerContractStatusNotMatched", $"Hợp đồng '{key}' đang ở '{dc.Status}', chỉ hủy khi đã duyệt ('A').");
                dc.Status = "C";
                dc.ApprovedAt = now;
                dc.ApprovedBy = who;
                if (!string.IsNullOrWhiteSpace(dto?.Remark)) dc.Remark = dto.Remark.Trim();
                foreach (var d in dtls) d.ContractDetailStatus = "C";
                foreach (var cv in cars)
                {
                    cv.DlrCtrNo = null;
                    cv.LogLUDateTime = now;
                    cv.LogLUBy = who;
                }
            }
            else
                return Err("ErrHTC.ContractDealerContractApprove_InvalidFlagUnapprove", $"Hành động '{action}' không hợp lệ.");

            await db.SaveChangesAsync();
            return Results.Ok(new { dc.DealerContractNo, contractStatus = dc.Status, dc.ApprovedAt, dc.ApprovedBy });
        }).RequireAuthorization();

        // =========================================================================
        // 7. FrmMstPolicy_Mng — Quản lý Chính sách bán hàng (SPL_SalesPolicyMst / Detail)
        // =========================================================================
        app.MapGet("/api/sales/mst-policy", async (
            AppDbContext db, ITenantContext t, ClaimsPrincipal user,
            string? spsrCode, string? spNo, string? spsrType,
            string? formBusinessSupportCode, string? modelCode,
            DateTime? startDate, DateTime? endDate, bool? checkWH) =>
        {
            if (await CheckHTCDirectAsync(user, db, t.OrgId) is { } denied) return denied;

            var q = db.SalesPolicyMsts.Where(p => p.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(spsrCode))
            {
                var kw = $"%{LikeEsc(spsrCode.Trim().ToUpperInvariant())}%";
                q = q.Where(p => EF.Functions.Like(p.SPSRCode.ToUpper(), kw, "\\"));
            }
            if (!string.IsNullOrWhiteSpace(spNo))
            {
                var nkw = $"%{LikeEsc(spNo.Trim().ToUpperInvariant())}%";
                q = q.Where(p => EF.Functions.Like(p.SPNo.ToUpper(), nkw, "\\"));
            }
            if (!string.IsNullOrWhiteSpace(spsrType))
            {
                var tp = spsrType.Trim().ToUpperInvariant();
                q = q.Where(p => p.SPSRType != null && p.SPSRType.ToUpper() == tp);
            }
            if (!string.IsNullOrWhiteSpace(formBusinessSupportCode))
            {
                var fb = formBusinessSupportCode.Trim().ToUpperInvariant();
                q = q.Where(p => p.FormBusinessSupportCode != null && p.FormBusinessSupportCode.ToUpper() == fb);
            }
            if (startDate.HasValue) q = q.Where(p => p.StartDate >= startDate.Value.Date);
            if (endDate.HasValue) q = q.Where(p => p.EndDate <= endDate.Value.Date.AddDays(1).AddTicks(-1));
            if (!string.IsNullOrWhiteSpace(modelCode))
            {
                var mc = modelCode.Trim().ToUpperInvariant();
                var eligibleCodes = db.SalesPolicyEligibilities
                    .Where(e => e.OrgId == t.OrgId && e.ModelCode.ToUpper() == mc)
                    .Select(e => e.SPSRCode.ToUpper());
                q = q.Where(p => eligibleCodes.Contains(p.SPSRCode.ToUpper()));
            }

            var list = await q.OrderByDescending(p => p.Id).AsNoTracking().ToListAsync();
            var ids = list.Select(p => p.Id).ToList();
            var dtls = ids.Count == 0
                ? new List<SalesPolicyMstDetail>()
                : await db.SalesPolicyMstDetails.Where(d => d.OrgId == t.OrgId && ids.Contains(d.PolicyId)).AsNoTracking().ToListAsync();

            var items = list.Select((p, idx) => new
            {
                index = idx + 1,
                p.SPSRCode,
                p.SPNo,
                p.SPSRType,
                p.SPSRRoot,
                p.FormBusinessSupportCode,
                p.StartDate,
                p.EndDate,
                p.FlagMstValid,
                p.Remark,
                p.FilePath,
                fileName = string.IsNullOrWhiteSpace(p.FilePath) ? "" : Path.GetFileName(p.FilePath),
                p.CreatedAt,
                detailCount = dtls.Count(d => d.PolicyId == p.Id)
            }).ToList();

            return Results.Ok(new { dataWH = checkWH ?? false, count = items.Count, items });
        }).RequireAuthorization();

        app.MapGet("/api/sales/mst-policy/{spsrCode}/details", async (
            string spsrCode, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            if (await CheckHTCDirectAsync(user, db, t.OrgId) is { } denied) return denied;
            var key = spsrCode.Trim().ToUpperInvariant();
            var p = await db.SalesPolicyMsts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.SPSRCode.ToUpper() == key);
            if (p == null)
                return Err("ErrHTC.SPL_SalesPolicyMst_Get", $"Không tìm thấy chính sách '{key}'.", 404);

            var dtls = await db.SalesPolicyMstDetails.Where(d => d.OrgId == t.OrgId && d.PolicyId == p.Id).OrderBy(d => d.Id).AsNoTracking().ToListAsync();
            var eligs = await db.SalesPolicyEligibilities.Where(e => e.OrgId == t.OrgId && e.SPSRCode.ToUpper() == key).AsNoTracking().ToListAsync();

            return Results.Ok(new
            {
                p.SPSRCode,
                p.SPNo,
                p.FlagMstValid,
                count = dtls.Count,
                items = dtls.Select((d, i) => new
                {
                    index = i + 1,
                    d.Id,
                    d.DealerCode,
                    d.YearOfManufacture,
                    d.AmountSupport,
                    d.Remark
                }).ToList(),
                eligibilities = eligs.Select(e => new { e.ModelCode, e.SpecCode, e.DealerCode }).ToList()
            });
        }).RequireAuthorization();

        app.MapPost("/api/sales/mst-policy/update-flag-valid", async (
            SalesPolicyFlagValidDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            if (await CheckHTCDirectAsync(user, db, t.OrgId) is { } denied) return denied;
            var rows = dto.Items ?? new List<SalesPolicyFlagValidItemDto>();
            if (rows.Count == 0)
                return Err("ErrHTC.SPL_SalesPolicyMst_UpdateFlagMstValidSpecial", "Không có chính sách nào được thay đổi trạng thái.");

            var updated = new List<string>();
            return await RunInTxAsync(db, async () =>
            {
                foreach (var r in rows)
                {
                    var key = (r.SPSRCode ?? "").Trim().ToUpperInvariant();
                    var fv = (r.FlagMstValid ?? "").Trim();
                    if (fv != "0" && fv != "1")
                        return Err("ErrHTC.SPL_SalesPolicyMst_Update_InvalidFlagMstValid", $"Trạng thái '{fv}' của '{key}' chỉ nhận '0' hoặc '1'.");

                    var p = await db.SalesPolicyMsts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.SPSRCode.ToUpper() == key);
                    if (p == null)
                        return Err("ErrHTC.SPL_SalesPolicyMst_UpdateFlagMstValidSpecial", $"Không tìm thấy chính sách '{key}'.", 404);
                    p.FlagMstValid = fv;
                    updated.Add(p.SPSRCode);
                }
                await db.SaveChangesAsync();
                return Results.Ok(new { count = updated.Count, updated });
            });
        }).RequireAuthorization();

        app.MapPost("/api/sales/mst-policy/delete", async (
            SalesPolicyDeleteDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            if (await CheckHTCDirectAsync(user, db, t.OrgId) is { } denied) return denied;
            var keys = (dto.SPSRCodes ?? new List<string>()).Where(s => !string.IsNullOrWhiteSpace(s))
                .Select(s => s.Trim().ToUpperInvariant()).Distinct().ToList();
            if (keys.Count == 0)
                return Err("ErrHTC.SPL_SalesPolicyMst_Delete", "Chưa chọn chính sách cần xóa.");

            var policies = await db.SalesPolicyMsts.Where(p => p.OrgId == t.OrgId && keys.Contains(p.SPSRCode.ToUpper())).ToListAsync();
            if (policies.Count == 0)
                return Err("ErrHTC.SPL_SalesPolicyMst_Delete_InvalidSalesPolicy", "Không tìm thấy chính sách cần xóa.", 404);

            foreach (var p in policies)
            {
                var code = p.SPSRCode.ToUpperInvariant();
                if (await db.SPSupportRetails.AnyAsync(s => s.OrgId == t.OrgId && s.SPSRCode.ToUpper() == code))
                    return Err("ErrHTC.SPL_SalesPolicyMst_Delete_ExistsSPL_SPSupportRetail", $"Chính sách '{p.SPSRCode}' đã phát sinh hỗ trợ bán lẻ, không thể xóa.");
                if (await db.SalesPolicyMsts.AnyAsync(c => c.OrgId == t.OrgId && c.SPSRRoot != null && c.SPSRRoot.ToUpper() == code && c.Id != p.Id))
                    return Err("ErrHTC.SPL_SalesPolicyMst_Update_IsSPSRRootInOtherSPSRCode", $"Chính sách '{p.SPSRCode}' đang làm chính sách gốc cho chính sách khác.");
                if (await db.PaymentReqDiscounts.AnyAsync(d => d.OrgId == t.OrgId && d.SPCode.ToUpper() == code))
                    return Err("ErrHTC.SPL_SalesPolicyMst_Delete_InvalidSalesPolicy", $"Chính sách '{p.SPSRCode}' đã gắn đề nghị chiết khấu.");
            }

            return await RunInTxAsync(db, async () =>
            {
                var ids = policies.Select(p => p.Id).ToList();
                var dtls = await db.SalesPolicyMstDetails.Where(d => d.OrgId == t.OrgId && ids.Contains(d.PolicyId)).ToListAsync();
                var eligs = await db.SalesPolicyEligibilities.Where(e => e.OrgId == t.OrgId && keys.Contains(e.SPSRCode.ToUpper())).ToListAsync();
                db.SalesPolicyMstDetails.RemoveRange(dtls);
                db.SalesPolicyEligibilities.RemoveRange(eligs);
                db.SalesPolicyMsts.RemoveRange(policies);
                await db.SaveChangesAsync();
                return Results.Ok(new { deleted = policies.Count, spsrCodes = policies.Select(p => p.SPSRCode).ToList() });
            });
        }).RequireAuthorization();

        // =========================================================================
        // 8. FrmMngDO — Quản lý Lệnh giao xe (Car_DeliveryOrder / Car_DeliveryOrderDetail)
        // =========================================================================
        app.MapGet("/api/sales/do-manage", async (
            AppDbContext db, ITenantContext t, ClaimsPrincipal user,
            string? doNo, string? dealerCode, string? soCode, string? status,
            string? confirmStatus, string? carId, string? vin,
            DateTime? createdDateFrom, DateTime? createdDateTo, bool? checkWH) =>
        {
            var (scopeDenied, dcFilter) = await ScopeDealerFilterAsync(user, db, t.OrgId, dealerCode);
            if (scopeDenied != null) return scopeDenied;

            var q = db.DeliveryOrders.Where(d => d.OrgId == t.OrgId);
            if (dcFilter != null) q = q.Where(d => d.DealerCode == dcFilter);
            if (!string.IsNullOrWhiteSpace(doNo))
            {
                var kw = $"%{LikeEsc(doNo.Trim().ToUpperInvariant())}%";
                q = q.Where(d => EF.Functions.Like(d.DoNo.ToUpper(), kw, "\\"));
            }
            if (!string.IsNullOrWhiteSpace(status))
            {
                var st = status.Trim().ToUpperInvariant();
                q = q.Where(d => d.Status.ToUpper() == st);
            }
            if (createdDateFrom.HasValue) q = q.Where(d => d.CreatedAt >= createdDateFrom.Value.Date);
            if (createdDateTo.HasValue) q = q.Where(d => d.CreatedAt <= createdDateTo.Value.Date.AddDays(1).AddTicks(-1));

            if (!string.IsNullOrWhiteSpace(vin) || !string.IsNullOrWhiteSpace(carId) || !string.IsNullOrWhiteSpace(confirmStatus) || !string.IsNullOrWhiteSpace(soCode))
            {
                var vkw = !string.IsNullOrWhiteSpace(vin) ? $"%{LikeEsc(vin.Trim().ToUpperInvariant())}%" : null;
                var ckw = !string.IsNullOrWhiteSpace(carId) ? $"%{LikeEsc(carId.Trim().ToUpperInvariant())}%" : null;
                var skw = !string.IsNullOrWhiteSpace(soCode) ? $"%{LikeEsc(soCode.Trim().ToUpperInvariant())}%" : null;
                var cs = !string.IsNullOrWhiteSpace(confirmStatus) ? confirmStatus.Trim().ToUpperInvariant() : null;
                var matchedDoIds = from c in db.DeliveryOrderCars.Where(x => x.OrgId == t.OrgId)
                                   where (vkw == null || EF.Functions.Like(c.Vin.ToUpper(), vkw, "\\"))
                                      && (ckw == null || (c.CarId != null && EF.Functions.Like(c.CarId.ToUpper(), ckw, "\\")))
                                      && (cs == null || c.ConfirmStatus.ToUpper() == cs)
                                      && (skw == null || db.CarVinMasters.Any(cv => cv.OrgId == t.OrgId
                                            && (cv.VIN == c.Vin || (c.CarId != null && cv.CarId == c.CarId))
                                            && cv.SOCode != null && EF.Functions.Like(cv.SOCode.ToUpper(), skw, "\\")))
                                   select c.DoId;
                q = q.Where(d => matchedDoIds.Contains(d.Id));
            }

            var orders = await q.OrderByDescending(d => d.Id).AsNoTracking().ToListAsync();
            var ids = orders.Select(d => d.Id).ToList();
            var lines = ids.Count == 0
                ? new List<DeliveryOrderCar>()
                : await db.DeliveryOrderCars.Where(c => c.OrgId == t.OrgId && ids.Contains(c.DoId)).AsNoTracking().ToListAsync();
            var dealerMap = (await db.Dealers.Where(d => d.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(d => d.DealerCode, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First().DealerName, StringComparer.OrdinalIgnoreCase);

            var items = orders.Select((o, idx) => new
            {
                index = idx + 1,
                o.DoNo,
                o.DealerCode,
                dealerName = !string.IsNullOrWhiteSpace(o.DealerName) ? o.DealerName : dealerMap.GetValueOrDefault(o.DealerCode, ""),
                deliveryOrderStatus = o.Status,
                o.DeliveryAddress,
                o.D4CDONo,
                o.D4CDOType,
                o.CreatedAt,
                o.CreatedBy,
                o.Approved1At,
                o.ApprovedBy1,
                o.Approved2At,
                o.ApprovedBy2,
                carCount = lines.Count(c => c.DoId == o.Id)
            }).ToList();

            return Results.Ok(new { dataWH = checkWH ?? false, count = items.Count, items });
        }).RequireAuthorization();

        app.MapGet("/api/sales/do-manage/{doNo}/details", async (
            string doNo, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            var key = doNo.Trim().ToUpperInvariant();
            var d = await db.DeliveryOrders.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DoNo.ToUpper() == key);
            if (d == null)
                return Err("ErrHTC.CommonAppData_CarDeliveryOrderNotFound", $"Không tìm thấy lệnh giao xe '{key}'.", 404);
            if (await CheckDealerAccessAsync(user, db, t.OrgId, d.DealerCode) is { } denied) return denied;

            var lines = await db.DeliveryOrderCars.Where(c => c.OrgId == t.OrgId && c.DoId == d.Id).OrderBy(c => c.Id).AsNoTracking().ToListAsync();
            var vins = lines.Select(c => c.Vin).Distinct().ToList();
            var carIds = lines.Select(c => c.CarId ?? c.Vin).Distinct().ToList();
            var cars = vins.Count == 0
                ? new List<CarVinMaster>()
                : await db.CarVinMasters.Where(c => c.OrgId == t.OrgId && (vins.Contains(c.VIN) || (c.CarId != null && carIds.Contains(c.CarId)))).AsNoTracking().ToListAsync();
            var specs = (await db.CarSpecs.Where(s => s.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(s => s.SpecCode, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First().SpecDesc ?? "", StringComparer.OrdinalIgnoreCase);

            var items = lines.Select((l, idx) =>
            {
                var cv = cars.FirstOrDefault(c => string.Equals(c.VIN, l.Vin, StringComparison.OrdinalIgnoreCase)
                    || (l.CarId != null && string.Equals(c.CarId, l.CarId, StringComparison.OrdinalIgnoreCase)));
                return new
                {
                    index = idx + 1,
                    d.DoNo,
                    carId = l.CarId ?? cv?.CarId ?? "",
                    l.Vin,
                    engineNo = cv?.EngineNo ?? "",
                    modelCode = l.ModelCode ?? cv?.ModelCode ?? "",
                    specCode = cv?.SpecCode ?? "",
                    specDesc = cv?.SpecCode != null ? specs.GetValueOrDefault(cv.SpecCode, "") : "",
                    colorCode = l.ColorCode ?? cv?.ColorCode ?? "",
                    l.StorageCode,
                    soCode = cv?.SOCode ?? "",
                    l.DeliveryExpectDate,
                    l.DeliveryStartDate,
                    l.DeliveryOutDate,
                    l.DeliveryEndDate,
                    l.ConfirmStatus,
                    l.ConfirmDate,
                    l.ConfirmBy,
                    l.ConfirmRemark,
                    l.DeliveryRemark,
                    l.PaymentPercent,
                    l.GrtPercent,
                    l.BankGrtNo,
                    unitPriceActual = l.UnitPriceActual ?? cv?.UnitPriceActual ?? 0m
                };
            }).ToList();

            return Results.Ok(new { d.DoNo, deliveryOrderStatus = d.Status, d.DealerCode, count = items.Count, items });
        }).RequireAuthorization();

        app.MapPost("/api/sales/do-manage/{doNo}/{action}", async (
            string doNo, string action, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            if (await CheckHTCDirectAsync(user, db, t.OrgId) is { } denied) return denied;
            var key = doNo.Trim().ToUpperInvariant();
            var act = action.Trim().ToLowerInvariant();
            var d = await db.DeliveryOrders.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DoNo.ToUpper() == key);
            if (d == null)
                return Err("ErrHTC.CommonAppData_CarDeliveryOrderNotFound", $"Không tìm thấy LXX '{key}'.", 404);

            var who = CurrentUser(user);
            var now = DateTime.Now;
            var lines = await db.DeliveryOrderCars.Where(c => c.OrgId == t.OrgId && c.DoId == d.Id).ToListAsync();

            if (act == "approve1")
            {
                if (d.Status != "P")
                    return Err("ErrHTC.CarDeliveryOrderApprove1_InvalidFlagUnapprove", $"LXX '{key}' đang ở '{d.Status}', chỉ duyệt cấp 1 khi 'P'.");
                d.Status = "A1";
                d.Approved1At = now;
                d.ApprovedBy1 = who;
            }
            else if (act == "approve2")
            {
                if (d.Status != "A1")
                    return Err("ErrHTC.CarDeliveryOrderApprove2_InvalidFlagUnapprove", $"LXX '{key}' đang ở '{d.Status}', chỉ duyệt cấp 2 khi 'A1'.");
                d.Status = "A2";
                d.Approved2At = now;
                d.ApprovedBy2 = who;
                foreach (var l in lines.Where(x => x.ConfirmStatus == "P"))
                {
                    l.ConfirmStatus = "A";
                    l.LogLUDateTime = now;
                    l.LogLUBy = who;
                }
            }
            else if (act == "reject")
            {
                if (d.Status != "P" && d.Status != "A1")
                    return Err("ErrHTC.CarDeliveryOrderApprove1_InvalidFlagUnapprove", $"LXX '{key}' đang ở '{d.Status}', không thể từ chối.");
                d.Status = "R";
            }
            else
                return Err("ErrHTC.CarDeliveryOrderApprove1", $"Hành động '{action}' không hợp lệ.");

            await db.SaveChangesAsync();
            return Results.Ok(new { d.DoNo, deliveryOrderStatus = d.Status, d.ApprovedBy1, d.ApprovedBy2 });
        }).RequireAuthorization();

        app.MapPost("/api/sales/do-manage/update-details", async (
            SalesDoUpdateDetailsDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            if (await CheckHTCDirectAsync(user, db, t.OrgId) is { } denied) return denied;
            var rows = dto.Items ?? new List<SalesDoUpdateDetailItemDto>();
            if (rows.Count == 0)
                return Err("ErrHTC.CarDeliveryOrderDetailUpdate", "Không có dòng lệnh giao xe nào để cập nhật.");

            var who = CurrentUser(user);
            var now = DateTime.Now;
            var updated = new List<string>();
            return await RunInTxAsync(db, async () =>
            {
                foreach (var r in rows)
                {
                    var doKey = (r.DoNo ?? "").Trim().ToUpperInvariant();
                    var cid = (r.CarId ?? "").Trim().ToUpperInvariant();
                    var header = await db.DeliveryOrders.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DoNo.ToUpper() == doKey);
                    if (header == null)
                        return Err("ErrHTC.CommonAppData_CarDeliveryOrderNotFound", $"Không tìm thấy LXX '{doKey}'.", 404);
                    var line = await db.DeliveryOrderCars.FirstOrDefaultAsync(c => c.OrgId == t.OrgId && c.DoId == header.Id
                        && ((c.CarId != null && c.CarId.ToUpper() == cid) || c.Vin.ToUpper() == cid));
                    if (line == null)
                        return Err("ErrHTC.CarDeliveryOrderDetailUpdate_DeliveryOrderDetailNotFound", $"Không tìm thấy xe '{cid}' trong LXX '{doKey}'.", 404);
                    if (line.ConfirmStatus != "P" && line.ConfirmStatus != "A")
                        return Err("ErrHTC.CommonAppData_CarDeliveryOrderDetailConfirmStatusNotMatched", $"Xe '{cid}' ở trạng thái '{line.ConfirmStatus}', chỉ sửa khi 'P' hoặc 'A'.");
                    if (r.DeliveryOutDate.HasValue && r.DeliveryOutDate.Value.Date > DateTime.Today)
                        return Err("ErrHTC.CarDeliveryOrderDetailUpdate_InvalidDeliveryOutDate", $"Ngày xuất kho của '{cid}' không được lớn hơn ngày hiện tại.");
                    if (r.DeliveryOutDate.HasValue && line.DeliveryEndDate.HasValue && r.DeliveryOutDate.Value.Date > line.DeliveryEndDate.Value.Date)
                        return Err("ErrHTC.CarDeliveryOrderDetailUpdate_InvalidDeliveryOutDate", $"Ngày xuất kho của '{cid}' phải <= ngày nhận xe.");

                    if (r.DeliveryStartDate.HasValue) line.DeliveryStartDate = r.DeliveryStartDate.Value;
                    if (r.DeliveryOutDate.HasValue) line.DeliveryOutDate = r.DeliveryOutDate.Value;
                    if (r.DeliveryExpectDate.HasValue) line.DeliveryExpectDate = r.DeliveryExpectDate.Value;
                    if (r.DeliveryRemark != null) line.DeliveryRemark = r.DeliveryRemark.Trim();
                    line.LogLUDateTime = now;
                    line.LogLUBy = who;
                    updated.Add(line.CarId ?? line.Vin);
                }
                await db.SaveChangesAsync();
                return Results.Ok(new { count = updated.Count, updated });
            });
        }).RequireAuthorization();

        app.MapPost("/api/sales/do-manage/confirm-details", async (
            SalesDoConfirmDetailsDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            if (await CheckHTCDirectAsync(user, db, t.OrgId) is { } denied) return denied;
            var rows = dto.Items ?? new List<SalesDoConfirmDetailItemDto>();
            if (rows.Count == 0)
                return Err("ErrHTC.CarDeliveryOrderDetailConfirm", "Chưa có dòng xe nào để xác nhận giao.");

            var who = CurrentUser(user);
            var now = DateTime.Now;
            var confirmed = new List<string>();
            return await RunInTxAsync(db, async () =>
            {
                foreach (var r in rows)
                {
                    var doKey = (r.DoNo ?? "").Trim().ToUpperInvariant();
                    var cid = (r.CarId ?? "").Trim().ToUpperInvariant();
                    var header = await db.DeliveryOrders.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DoNo.ToUpper() == doKey);
                    if (header == null)
                        return Err("ErrHTC.CommonAppData_CarDeliveryOrderNotFound", $"Không tìm thấy LXX '{doKey}'.", 404);
                    var line = await db.DeliveryOrderCars.FirstOrDefaultAsync(c => c.OrgId == t.OrgId && c.DoId == header.Id
                        && ((c.CarId != null && c.CarId.ToUpper() == cid) || c.Vin.ToUpper() == cid));
                    if (line == null)
                        return Err("ErrHTC.CarDeliveryOrderDetailConfirm_DeliveryOrderDetailNotFound", $"Không tìm thấy xe '{cid}' trong LXX '{doKey}'.", 404);
                    if (line.ConfirmStatus != "A")
                        return Err("ErrHTC.CommonAppData_CarDeliveryOrderDetailConfirmStatusNotMatched", $"Xe '{cid}' đang ở '{line.ConfirmStatus}', chỉ xác nhận giao khi 'A'.");
                    if (!line.DeliveryOutDate.HasValue)
                        return Err("ErrHTC.Sto_DlvMinutes_Confirm_InvalidDeliveryOutDate", $"Xe '{cid}' chưa có ngày xuất kho.");
                    if (!r.DeliveryEndDate.HasValue)
                        return Err("ErrHTC.CarDeliveryOrderDetailConfirm_InvalidDeliveryEndDate", $"Xe '{cid}' chưa chọn ngày nhận xe.");
                    if (r.DeliveryEndDate.Value.Date > DateTime.Today)
                        return Err("ErrHTC.CarDeliveryOrderDetailConfirm_InvalidDeliveryEndDate", $"Ngày nhận xe của '{cid}' không được lớn hơn ngày hiện tại.");
                    if (r.DeliveryEndDate.Value.Date < line.DeliveryOutDate.Value.Date)
                        return Err("ErrHTC.CarDeliveryOrderDetailConfirm_InvalidDeliveryEndDate", $"Ngày nhận xe của '{cid}' phải >= ngày xuất kho.");

                    line.DeliveryEndDate = r.DeliveryEndDate.Value;
                    line.ConfirmStatus = "F";
                    line.ConfirmDate = now;
                    line.ConfirmBy = who;
                    line.ConfirmRemark = r.ConfirmRemark ?? line.ConfirmRemark;
                    line.LogLUDateTime = now;
                    line.LogLUBy = who;

                    var cv = await db.CarVinMasters.FirstOrDefaultAsync(c => c.OrgId == t.OrgId
                        && (c.VIN == line.Vin || (line.CarId != null && c.CarId == line.CarId)));
                    if (cv != null)
                    {
                        cv.DeliveryStatus = "F";
                        cv.LogLUDateTime = now;
                        cv.LogLUBy = who;
                    }
                    confirmed.Add(line.CarId ?? line.Vin);
                }
                await db.SaveChangesAsync();
                return Results.Ok(new { count = confirmed.Count, confirmed });
            });
        }).RequireAuthorization();

        app.MapPost("/api/sales/do-manage/{doNo}/delete-details", async (
            string doNo, SalesDoDeleteDetailsDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            if (await CheckHTCDirectAsync(user, db, t.OrgId) is { } denied) return denied;
            var key = doNo.Trim().ToUpperInvariant();
            var carIds = (dto.CarIds ?? new List<string>()).Where(s => !string.IsNullOrWhiteSpace(s))
                .Select(s => s.Trim().ToUpperInvariant()).Distinct().ToList();
            if (carIds.Count == 0)
                return Err("ErrHTC.CarDeliveryOrderDetailDelete", "Chưa chọn xe cần xóa khỏi LXX.");

            var header = await db.DeliveryOrders.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DoNo.ToUpper() == key);
            if (header == null)
                return Err("ErrHTC.CommonAppData_CarDeliveryOrderNotFound", $"Không tìm thấy LXX '{key}'.", 404);

            var allLines = await db.DeliveryOrderCars.Where(c => c.OrgId == t.OrgId && c.DoId == header.Id).ToListAsync();
            var toDelete = allLines.Where(l => carIds.Contains((l.CarId ?? l.Vin).ToUpperInvariant()) || carIds.Contains(l.Vin.ToUpperInvariant())).ToList();
            if (toDelete.Count == 0)
                return Err("ErrHTC.CommonAppData_CarDeliveryOrderDetailNotFound", "Không tìm thấy chi tiết xe cần xóa.", 404);

            foreach (var l in toDelete)
            {
                var cid = l.CarId ?? l.Vin;
                var hasTr = await db.TransportReqCars.AnyAsync(x => x.OrgId == t.OrgId
                    && (x.CarId == cid || x.Vin == l.Vin)
                    && x.DoNo == header.DoNo
                    && x.TransportReqDtlStatus != "R" && x.TransportReqDtlStatus != "C");
                if (hasTr)
                    return Err("ErrHTC.CarDeliveryOrderDetailDelete_ExistTranspReqNo", $"Xe '{cid}' đã lập yêu cầu vận tải, không thể xóa.");

                if (header.Status == "A2" && await db.VatHtcInvoiceDetails.AnyAsync(v => v.OrgId == t.OrgId && v.VIN == l.Vin))
                    return Err("ErrHTC.CarDeliveryOrderDetailDelete_ExistInvoiceListCode", $"Xe '{l.Vin}' đã xuất hóa đơn HTC.");

                if ((l.ConfirmStatus == "A" || l.ConfirmStatus == "F")
                    && await db.DocReqCars.AnyAsync(d => d.OrgId == t.OrgId && (d.CarId == cid || d.Vin == l.Vin) && d.DRDtlStatus != "R" && d.DRDtlStatus != "C"))
                    return Err("ErrHTC.CarDeliveryOrderDetailDelete_ExistCar_DocReqDtl", $"Xe '{cid}' đã có đề nghị giao hồ sơ.");

                if (await db.InsuranceReqDtls.AnyAsync(i => i.OrgId == t.OrgId && i.VIN == l.Vin && i.InsReqDtlStatus != "R" && i.InsReqDtlStatus != "C"))
                    return Err("ErrHTC.CarDeliveryOrderDetailDelete_ExistIns_InsuranceReqDtl", $"Xe '{l.Vin}' đã có yêu cầu bảo hiểm.");
            }

            var who = CurrentUser(user);
            var now = DateTime.Now;
            return await RunInTxAsync(db, async () =>
            {
                var cids = toDelete.Select(x => x.CarId ?? x.Vin).ToList();
                var vins = toDelete.Select(x => x.Vin).ToList();
                var cars = await db.CarVinMasters.Where(c => c.OrgId == t.OrgId && (vins.Contains(c.VIN) || (c.CarId != null && cids.Contains(c.CarId)))).ToListAsync();
                foreach (var cv in cars)
                {
                    cv.DeliveryStatus = "P";
                    cv.FlagAllowChangeVIN = "1";
                    cv.LogLUDateTime = now;
                    cv.LogLUBy = who;
                }
                db.DeliveryOrderCars.RemoveRange(toDelete);
                await db.SaveChangesAsync();

                var remaining = await db.DeliveryOrderCars.CountAsync(c => c.OrgId == t.OrgId && c.DoId == header.Id);
                var headerDeleted = false;
                if (remaining == 0)
                {
                    db.DeliveryOrders.Remove(header);
                    await db.SaveChangesAsync();
                    headerDeleted = true;
                }
                return Results.Ok(new { doNo = header.DoNo, deleted = toDelete.Count, remaining, headerDeleted });
            });
        }).RequireAuthorization();

        // =========================================================================
        // 9. FrmMngSetupConditionForDOAuto — Quản lý Điều kiện tạo DO tự động (Mst_DOATCondition)
        // =========================================================================
        app.MapGet("/api/sales/doat-condition-manage", async (
            AppDbContext db, ITenantContext t, ClaimsPrincipal user,
            string? code, string? flagActive) =>
        {
            if (await CheckHTCDirectAsync(user, db, t.OrgId) is { } denied) return denied;

            var q = db.DOATConditions.Where(c => c.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(code))
            {
                var kw = $"%{LikeEsc(code.Trim().ToUpperInvariant())}%";
                q = q.Where(c => EF.Functions.Like(c.DOATConditionCode.ToUpper(), kw, "\\"));
            }
            if (!string.IsNullOrWhiteSpace(flagActive))
            {
                var fa = flagActive.Trim();
                q = q.Where(c => c.FlagActive == fa);
            }

            var list = await q.OrderByDescending(c => c.Id).AsNoTracking().ToListAsync();
            var ids = list.Select(c => c.Id).ToList();
            var models = ids.Count == 0
                ? new List<DOATConditionModel>()
                : await db.DOATConditionModels.Where(m => m.OrgId == t.OrgId && ids.Contains(m.DOATConditionId)).AsNoTracking().ToListAsync();

            var items = list.Select((c, idx) => new
            {
                index = idx + 1,
                c.DOATConditionCode,
                c.EffDateStart,
                c.EffDateEnd,
                c.FlagActive,
                c.FlagLXX,
                c.FlagLDC,
                c.FlagYCDT,
                c.FlagMapVIN,
                c.FlagDealerActive,
                c.FlagQCEndDate,
                c.FlagTaxPaymentDate,
                c.FlagDutyCompletePercent,
                c.FlagPtmCoc,
                c.PtmCocFrom,
                c.PtmCocTo,
                c.FlagDutyComplete,
                c.DutyCompleteFrom,
                c.DutyCompleteTo,
                c.FlagModel,
                c.CreatedAt,
                c.CreatedBy,
                modelCount = models.Count(m => m.DOATConditionId == c.Id)
            }).ToList();

            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();

        app.MapGet("/api/sales/doat-condition-manage/{code}", async (
            string code, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            if (await CheckHTCDirectAsync(user, db, t.OrgId) is { } denied) return denied;
            var key = code.Trim().ToUpperInvariant();
            var c = await db.DOATConditions.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DOATConditionCode.ToUpper() == key);
            if (c == null)
                return Err("ErrHTC.Mst_DOATCondition_CheckDB_MstDOATConditionNotFound", $"Không tìm thấy điều kiện '{key}'.", 404);

            var models = await db.DOATConditionModels.Where(m => m.OrgId == t.OrgId && m.DOATConditionId == c.Id).AsNoTracking().ToListAsync();
            var hists = await db.DOATConditionHists.Where(h => h.OrgId == t.OrgId && h.DOATConditionCode.ToUpper() == key)
                .OrderByDescending(h => h.Id).Take(20).AsNoTracking().ToListAsync();
            return Results.Ok(new { condition = c, models, hists });
        }).RequireAuthorization();

        app.MapPost("/api/sales/doat-condition-manage", async (
            SalesDoatConditionAddDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            if (await CheckHTCDirectAsync(user, db, t.OrgId) is { } denied) return denied;
            if (dto.EffDateEnd.Date < dto.EffDateStart.Date)
                return Err("ErrHTC.Mst_DOATCondition_Add_InvalidEffDateEndAfterEffDateStart", "Ngày kết thúc hiệu lực phải >= Ngày bắt đầu.");
            if (dto.PtmCocFrom < 0 || dto.PtmCocTo > 100 || dto.PtmCocFrom > dto.PtmCocTo)
                return Err("ErrHTC.Mst_DOATCondition_Add_InvalidVal", "Khoảng % thanh toán cọc phải nằm trong 0..100.");
            if (dto.DutyCompleteFrom < 0 || dto.DutyCompleteTo > 100 || dto.DutyCompleteFrom > dto.DutyCompleteTo)
                return Err("ErrHTC.Mst_DOATCondition_Add_InvalidDutyCompleteVal", "Khoảng % hoàn thành nghĩa vụ phải nằm trong 0..100.");

            var who = CurrentUser(user);
            var now = DateTime.Now;
            var code = string.IsNullOrWhiteSpace(dto.DOATConditionCode)
                ? $"DOAT{now:yyyyMMdd}-{await db.DOATConditions.CountAsync(x => x.OrgId == t.OrgId) + 1:000}"
                : dto.DOATConditionCode.Trim().ToUpperInvariant();

            if (await db.DOATConditions.AnyAsync(x => x.OrgId == t.OrgId && x.DOATConditionCode.ToUpper() == code))
                return Err("ErrHTC.Mst_DOATCondition_CheckDB_MstDOATConditionExist", $"Mã điều kiện '{code}' đã tồn tại.");

            var flagActive = dto.FlagActive == "0" ? "0" : "1";
            if (flagActive == "1")
            {
                var prevActive = await db.DOATConditions.Where(x => x.OrgId == t.OrgId && x.FlagActive == "1").ToListAsync();
                foreach (var old in prevActive)
                {
                    old.FlagActive = "0";
                    old.LogLUDateTime = now;
                    old.LogLUBy = who;
                }
            }

            var entity = new DOATCondition
            {
                OrgId = t.OrgId,
                DOATConditionCode = code,
                EffDateStart = dto.EffDateStart.Date,
                EffDateEnd = dto.EffDateEnd.Date,
                FlagCQEndDate = dto.FlagQCEndDate == "1" ? "1" : "0",
                FlagQCEndDate = dto.FlagQCEndDate == "1" ? "1" : "0",
                FlagTaxPaymentDate = dto.FlagTaxPaymentDate == "1" ? "1" : "0",
                FlagPtmCoc = dto.FlagPtmCoc == "1" ? "1" : "0",
                PtmCocFrom = dto.PtmCocFrom,
                PtmCocTo = dto.PtmCocTo,
                FlagDutyComplete = dto.FlagDutyComplete == "1" ? "1" : "0",
                DutyCompleteFrom = dto.DutyCompleteFrom,
                DutyCompleteTo = dto.DutyCompleteTo,
                FlagDutyCompletePercent = dto.FlagDutyComplete == "1" ? "1" : "0",
                FlagModel = (dto.Models != null && dto.Models.Count > 0) ? "1" : "0",
                FlagLXX = dto.FlagLXX == "0" ? "0" : "1",
                FlagLDC = dto.FlagLDC == "0" ? "0" : "1",
                FlagYCDT = dto.FlagYCDT == "0" ? "0" : "1",
                FlagMapVIN = dto.FlagMapVIN == "0" ? "0" : "1",
                FlagDealerActive = dto.FlagDealerActive == "0" ? "0" : "1",
                FlagActive = flagActive,
                CreatedAt = now,
                CreatedBy = who,
                LogLUDateTime = now,
                LogLUBy = who
            };

            return await RunInTxAsync(db, async () =>
            {
                db.DOATConditions.Add(entity);
                await db.SaveChangesAsync();

                if (dto.Models != null && dto.Models.Count > 0)
                {
                    foreach (var m in dto.Models)
                    {
                        if (string.IsNullOrWhiteSpace(m.ModelCode)) continue;
                        db.DOATConditionModels.Add(new DOATConditionModel
                        {
                            OrgId = t.OrgId,
                            DOATConditionId = entity.Id,
                            ModelCode = m.ModelCode.Trim().ToUpperInvariant(),
                            PmtMethodNo = string.IsNullOrWhiteSpace(m.PmtMethodNo) ? null : m.PmtMethodNo.Trim().ToUpperInvariant(),
                            DutyCompletePercentFrom = m.DutyCompletePercentFrom,
                            DutyCompletePercentTo = m.DutyCompletePercentTo
                        });
                    }
                }

                db.DOATConditionHists.Add(new DOATConditionHist
                {
                    OrgId = t.OrgId,
                    DOATConditionCode = entity.DOATConditionCode,
                    EffDateStart = entity.EffDateStart,
                    EffDateEnd = entity.EffDateEnd,
                    CreateDTime = now,
                    CreateBy = who,
                    FlagLXX = entity.FlagLXX,
                    FlagLDC = entity.FlagLDC,
                    FlagYCDT = entity.FlagYCDT,
                    FlagMapVIN = entity.FlagMapVIN,
                    FlagDealerActive = entity.FlagDealerActive,
                    FlagQCEndDate = entity.FlagQCEndDate,
                    FlagTaxPaymentDate = entity.FlagTaxPaymentDate,
                    FlagDutyCompletePercent = entity.FlagDutyCompletePercent,
                    CreateHstDateTime = now,
                    CreateHstBy = who,
                    FlagActive = entity.FlagActive,
                    LogLUDateTime = now,
                    LogLUBy = who,
                    FunctionName = "MST_DOATCONDITION_ADD",
                    RefType = "ADD"
                });
                await db.SaveChangesAsync();
                return Results.Ok(new { entity.DOATConditionCode, entity.FlagActive, entity.EffDateStart, entity.EffDateEnd });
            });
        }).RequireAuthorization();

        app.MapPost("/api/sales/doat-condition-manage/{code}/toggle-active", async (
            string code, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            if (await CheckHTCDirectAsync(user, db, t.OrgId) is { } denied) return denied;
            var key = code.Trim().ToUpperInvariant();
            var entity = await db.DOATConditions.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DOATConditionCode.ToUpper() == key);
            if (entity == null)
                return Err("ErrHTC.Mst_DOATCondition_CheckDB_MstDOATConditionNotFound", $"Không tìm thấy điều kiện '{key}'.", 404);

            var next = entity.FlagActive == "1" ? "0" : "1";
            if (next == "1")
            {
                var others = await db.DOATConditions.Where(x => x.OrgId == t.OrgId && x.FlagActive == "1" && x.Id != entity.Id).ToListAsync();
                foreach (var o in others)
                {
                    o.FlagActive = "0";
                    o.LogLUDateTime = DateTime.Now;
                    o.LogLUBy = CurrentUser(user);
                }
            }

            var who = CurrentUser(user);
            var now = DateTime.Now;
            entity.FlagActive = next;
            entity.LogLUDateTime = now;
            entity.LogLUBy = who;
            db.DOATConditionHists.Add(new DOATConditionHist
            {
                OrgId = t.OrgId,
                DOATConditionCode = entity.DOATConditionCode,
                EffDateStart = entity.EffDateStart,
                EffDateEnd = entity.EffDateEnd,
                CreateDTime = entity.CreatedAt,
                CreateBy = entity.CreatedBy,
                FlagLXX = entity.FlagLXX,
                FlagLDC = entity.FlagLDC,
                FlagYCDT = entity.FlagYCDT,
                FlagMapVIN = entity.FlagMapVIN,
                FlagDealerActive = entity.FlagDealerActive,
                FlagQCEndDate = entity.FlagQCEndDate,
                FlagTaxPaymentDate = entity.FlagTaxPaymentDate,
                FlagDutyCompletePercent = entity.FlagDutyCompletePercent,
                CreateHstDateTime = now,
                CreateHstBy = who,
                FlagActive = entity.FlagActive,
                LogLUDateTime = now,
                LogLUBy = who
            });
            await db.SaveChangesAsync();
            return Results.Ok(new { entity.DOATConditionCode, entity.FlagActive });
        }).RequireAuthorization();

        // =========================================================================
        // 10. FrmNewDocReqDealer — Đại lý tạo mới đề nghị giao hồ sơ xe (Car_DocReqList / Dtl)
        // =========================================================================
        app.MapGet("/api/sales/doc-req-dealer-new/gen-no", async (
            AppDbContext db, ITenantContext t) =>
        {
            var prefix = "DR" + DateTime.Now.ToString("yyyyMMdd");
            var existing = await db.DocReqs
                .Where(x => x.OrgId == t.OrgId && x.DocReqNo.StartsWith(prefix))
                .Select(x => x.DocReqNo).ToListAsync();
            return Results.Ok(new { drListCode = $"{prefix}{existing.Count + 1:000}" });
        }).RequireAuthorization();

        app.MapGet("/api/sales/doc-req-dealer-new/eligible-cars", async (
            AppDbContext db, ITenantContext t, ClaimsPrincipal user,
            string? dealerCode, string? vin, string? carId, string? modelCode) =>
        {
            var (scopeDenied, dcFilter) = await ScopeDealerFilterAsync(user, db, t.OrgId, dealerCode);
            if (scopeDenied != null) return scopeDenied;

            var q = db.CarVinMasters.Where(c => c.OrgId == t.OrgId && (c.FlagActive == null || c.FlagActive == "1") && c.MortageStartDate != null);
            if (dcFilter != null) q = q.Where(c => c.DealerCode == dcFilter);
            if (!string.IsNullOrWhiteSpace(vin))
            {
                var vkw = $"%{LikeEsc(vin.Trim().ToUpperInvariant())}%";
                q = q.Where(c => EF.Functions.Like(c.VIN.ToUpper(), vkw, "\\"));
            }
            if (!string.IsNullOrWhiteSpace(carId))
            {
                var ckw = $"%{LikeEsc(carId.Trim().ToUpperInvariant())}%";
                q = q.Where(c => c.CarId != null && EF.Functions.Like(c.CarId.ToUpper(), ckw, "\\"));
            }
            if (!string.IsNullOrWhiteSpace(modelCode))
            {
                var mc = modelCode.Trim().ToUpperInvariant();
                q = q.Where(c => c.ModelCode != null && c.ModelCode.ToUpper() == mc);
            }

            var nonTcgDealers = (await db.Dealers.Where(d => d.OrgId == t.OrgId && d.FlagTCG != "1")
                .Select(d => d.DealerCode).ToListAsync()).ToHashSet(StringComparer.OrdinalIgnoreCase);

            var activeDocKeys = (await db.DocReqCars
                .Where(d => d.OrgId == t.OrgId && d.DRDtlStatus != "R" && d.DRDtlStatus != "C")
                .Select(d => new { d.CarId, d.Vin }).ToListAsync())
                .SelectMany(d => new[] { d.CarId, d.Vin })
                .Where(s => !string.IsNullOrWhiteSpace(s))
                .Select(s => s!)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);

            var doA2FKeys = (await (from l in db.DeliveryOrderCars.Where(x => x.OrgId == t.OrgId)
                                    join h in db.DeliveryOrders.Where(x => x.OrgId == t.OrgId && (x.Status == "A2" || x.Status == "F"))
                                        on l.DoId equals h.Id
                                    select l.CarId ?? l.Vin).AsNoTracking().ToListAsync()).ToHashSet(StringComparer.OrdinalIgnoreCase);

            var pool = await q.OrderByDescending(c => c.Id).AsNoTracking().ToListAsync();
            var filtered = pool.Where(c =>
            {
                if (string.IsNullOrWhiteSpace(c.DealerCode) || !nonTcgDealers.Contains(c.DealerCode)) return false;
                var k = c.CarId ?? c.VIN;
                return !activeDocKeys.Contains(k) && !activeDocKeys.Contains(c.VIN)
                    && (doA2FKeys.Contains(k) || doA2FKeys.Contains(c.VIN));
            }).ToList();

            var carKeys = filtered.Select(c => c.CarId ?? c.VIN).Distinct().ToList();
            var pmtMap = await ComputePaymentTotalsWave6Async(db, t.OrgId, carKeys, new[] { "A", "F" }, false);
            var grtMap = await ComputeGrtTotalsWave6Async(db, t.OrgId, carKeys);

            var items = new List<object>();
            int idx = 0;
            foreach (var c in filtered)
            {
                var k = c.CarId ?? c.VIN;
                var price = c.UnitPriceActual ?? 0m;
                var pmt = pmtMap.GetValueOrDefault(k, 0m);
                var grt = grtMap.GetValueOrDefault(k, grtMap.GetValueOrDefault(c.VIN, 0m));
                if (price > 0 && pmt + grt < price) continue;
                idx++;
                items.Add(new
                {
                    index = idx,
                    carId = k,
                    c.VIN,
                    c.DealerCode,
                    c.ModelCode,
                    c.SpecCode,
                    c.ColorCode,
                    c.EngineNo,
                    c.SOCode,
                    unitPriceActual = price,
                    paymentTotal = pmt,
                    grtValue = grt,
                    grtPercent = price > 0 ? Math.Round(grt * 100m / price, 2) : 0m,
                    paymentPercent = price > 0 ? Math.Round(pmt * 100m / price, 2) : 0m,
                    amountNeg = pmt - price
                });
            }

            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();

        app.MapPost("/api/sales/doc-req-dealer-new/create", async (
            SalesNewDocReqDealerDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            var dealerCode = (dto.DealerCode ?? "").Trim().ToUpperInvariant();
            if (await CheckDealerAccessAsync(user, db, t.OrgId, dealerCode) is { } denied) return denied;
            var dealer = await db.Dealers.FirstOrDefaultAsync(d => d.OrgId == t.OrgId && d.DealerCode.ToUpper() == dealerCode);
            if (dealer == null)
                return Err("ErrHTC.CommonAppData_MstDealerNotFound", $"Không tìm thấy đại lý '{dealerCode}'.");
            if (dealer.FlagTCG == "1")
                return Err("ErrHTC.CarDocReqCreateDealer_NotDealerTCG", $"Đại lý '{dealerCode}' là đại lý TCG, dùng luồng đề nghị TCG.");

            var code = (dto.DRListCode ?? "").Trim().ToUpperInvariant();
            if (code.Length < 5)
                return Err("ErrHTC.CarDocReqCreateDealer_InvalidDRListCode", "Số đề nghị giấy tờ xe phải từ 5 ký tự trở lên.");
            if (await db.DocReqs.AnyAsync(r => r.OrgId == t.OrgId && r.DocReqNo.ToUpper() == code))
                return Err("ErrHTC.CarDocReqCreateDealer_InvalidDocRequestNo", $"Số đề nghị '{code}' đã tồn tại.");

            var typeCrr = string.IsNullOrWhiteSpace(dto.TypeCRR) ? "DEALER" : dto.TypeCRR.Trim().ToUpperInvariant();
            if (typeCrr != "DEALER" && typeCrr != "SPECIAL")
                return Err("ErrHTC.CarDocReqCreateDealer_InvalidTypeCRR", $"Loại đề nghị '{typeCrr}' không hợp lệ (DEALER/SPECIAL).");

            if (!string.IsNullOrWhiteSpace(dto.LetterRepresentationNo) && (!dto.LoanSupportDay.HasValue || dto.LoanSupportDay.Value < 0))
                return Err("ErrHTC.CarDocReqCreateDealer_InvalidLoanSupportDay", "Đã nhập Số tờ trình thì Thời gian hỗ trợ vay vốn phải >= 0.");

            var cars = dto.Cars ?? new List<SalesNewDocReqDealerCarDto>();
            if (cars.Count == 0)
                return Err("ErrHTC.CarDocReqCreateDealer_TableDetailBeBlank", "Chưa chọn chi tiết xe cho đề nghị hồ sơ.");

            var doA2FKeys = (await (from l in db.DeliveryOrderCars.Where(x => x.OrgId == t.OrgId)
                                    join h in db.DeliveryOrders.Where(x => x.OrgId == t.OrgId && (x.Status == "A2" || x.Status == "F"))
                                        on l.DoId equals h.Id
                                    select l.CarId ?? l.Vin).ToListAsync()).ToHashSet(StringComparer.OrdinalIgnoreCase);

            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var who = CurrentUser(user);
            var now = DateTime.Now;
            var built = new List<DocReqCar>();
            var matchedCars = new List<CarVinMaster>();

            foreach (var row in cars)
            {
                var key = (row.CarId ?? row.VIN ?? "").Trim().ToUpperInvariant();
                if (string.IsNullOrEmpty(key) || !seen.Add(key))
                    return Err("ErrHTC.CarDocReqCreateDealer_DuplicateKeyDetail", $"Xe '{key}' bị trùng hoặc trống.");

                var cv = await db.CarVinMasters.FirstOrDefaultAsync(c => c.OrgId == t.OrgId
                    && ((c.CarId != null && c.CarId.ToUpper() == key) || c.VIN.ToUpper() == key));
                if (cv == null)
                    return Err("ErrHTC.CommonAppData_CarDocReqCreateDealer_CarIdNotFound", $"Không tìm thấy xe '{key}'.");

                // Chặn cross-dealer IDOR: đại lý chỉ được lập ĐNGT cho xe thuộc chính đại lý đó
                if (!string.Equals(cv.DealerCode ?? "", dealer.DealerCode, StringComparison.OrdinalIgnoreCase))
                    return Err("ErrHTC.CarDocReqCreateDealer_CarIdCantCreatDocReq", $"Xe '{key}' thuộc đại lý '{cv.DealerCode}', không thuộc '{dealer.DealerCode}'.", 403);

                if (!cv.MortageStartDate.HasValue)
                    return Err("ErrHTC.CommonAppData_CarDocReqCreateDealer_MortageStartDateNotAllowNull", $"Xe '{key}' chưa có ngày bắt đầu thế chấp.");

                var kCarId = cv.CarId ?? cv.VIN;
                if (!doA2FKeys.Contains(kCarId) && !doA2FKeys.Contains(cv.VIN))
                    return Err("ErrHTC.CarDocReqCreateDealer_NotFoundCDODA2", $"Xe '{kCarId}' chưa có lệnh giao xe đã duyệt ('A2'/'F').");

                var inActive = await db.DocReqCars.AnyAsync(d => d.OrgId == t.OrgId
                    && (d.CarId == kCarId || d.Vin == cv.VIN)
                    && d.DRDtlStatus != "R" && d.DRDtlStatus != "C");
                if (inActive && typeCrr != "SPECIAL")
                    return Err("ErrHTC.CarDocReqCreateDealer_CarIdBelongToAnotherDocReq", $"Xe '{kCarId}' đã nằm trong đề nghị giấy tờ khác.");

                matchedCars.Add(cv);
                built.Add(new DocReqCar
                {
                    OrgId = t.OrgId,
                    CarId = kCarId,
                    Vin = cv.VIN,
                    ModelCode = cv.ModelCode,
                    ColorCode = cv.ColorCode,
                    EngineNo = cv.EngineNo,
                    DealerCode = dealer.DealerCode,
                    DRListCode = code,
                    RequestNo = code,
                    DRDtlStatus = "P",
                    BankApprStatus = "P",
                    BankCode = cv.HandOverBankCode ?? cv.MortageBankCode,
                    AmountTotal = cv.UnitPriceActual ?? 0m,
                    UnitPriceActual = cv.UnitPriceActual,
                    LetterRepresentationNo = dto.LetterRepresentationNo?.Trim(),
                    LetterRepresentationDate = dto.LetterRepresentationDate,
                    LoanSupportDay = dto.LoanSupportDay,
                    DealerCodeInvoice = string.IsNullOrWhiteSpace(row.DealerCodeInvoice) ? dealerCode : row.DealerCodeInvoice.Trim().ToUpperInvariant(),
                    Remark = row.Remark,
                    LogLUDateTime = now,
                    LogLUBy = who
                });
            }

            if (typeCrr == "DEALER")
            {
                var carKeys = matchedCars.Select(c => c.CarId ?? c.VIN).Distinct().ToList();
                var pmtMap = await ComputePaymentTotalsWave6Async(db, t.OrgId, carKeys, new[] { "A", "F" }, false);
                var grtMap = await ComputeGrtTotalsWave6Async(db, t.OrgId, carKeys);
                foreach (var cv in matchedCars)
                {
                    var k = cv.CarId ?? cv.VIN;
                    var price = cv.UnitPriceActual ?? 0m;
                    var pmt = pmtMap.GetValueOrDefault(k, 0m);
                    var grt = grtMap.GetValueOrDefault(k, grtMap.GetValueOrDefault(cv.VIN, 0m));
                    if (price > 0 && pmt + grt < price)
                        return Err("ErrHTC.CarDocReqCreateDealer_CarIdNotDutyCompleted", $"Xe '{k}' chưa hoàn thành đủ 100% thanh toán/bảo lãnh.");
                }
            }

            var req = new DocReq
            {
                OrgId = t.OrgId,
                DocReqNo = code,
                DealerCode = dealer.DealerCode,
                TypeCRR = typeCrr,
                Status = "P",
                LetterRepresentationNo = dto.LetterRepresentationNo?.Trim(),
                LetterRepresentationDate = dto.LetterRepresentationDate,
                LoanSupportDay = dto.LoanSupportDay,
                Remark = dto.ReceivedPerson,
                CreatedBy = who,
                CreatedAt = now,
                LogLUDateTime = now,
                LogLUBy = who
            };

            return await RunInTxAsync(db, async () =>
            {
                db.DocReqs.Add(req);
                await db.SaveChangesAsync();
                foreach (var line in built) line.DocReqId = req.Id;
                db.DocReqCars.AddRange(built);
                await db.SaveChangesAsync();
                return Results.Ok(new { drListCode = req.DocReqNo, req.DealerCode, req.TypeCRR, status = req.Status, lines = built.Count, req.LetterRepresentationNo, req.LetterRepresentationDate, req.LoanSupportDay });
            });
        }).RequireAuthorization();

        // =========================================================================
        // 11. FrmMngDocReq — Quản lý đề nghị giao hồ sơ (HTC) (Car_DocReqList / Dtl)
        // =========================================================================
        app.MapGet("/api/sales/doc-req-manage", async (
            AppDbContext db, ITenantContext t, ClaimsPrincipal user,
            string? drListCode, string? dealerCode, string? drListStatus, string? drDtlStatus,
            string? typeCRR, string? vin, string? carId,
            DateTime? createdDateFrom, DateTime? createdDateTo, bool? checkWH) =>
        {
            if (await CheckHTCDirectAsync(user, db, t.OrgId) is { } denied) return denied;

            var q = db.DocReqs.Where(r => r.OrgId == t.OrgId && r.TypeCRR != "DEALERTCG");
            if (!string.IsNullOrWhiteSpace(drListCode))
            {
                var kw = $"%{LikeEsc(drListCode.Trim().ToUpperInvariant())}%";
                q = q.Where(r => EF.Functions.Like(r.DocReqNo.ToUpper(), kw, "\\"));
            }
            if (!string.IsNullOrWhiteSpace(dealerCode))
            {
                var dc = dealerCode.Trim().ToUpperInvariant();
                q = q.Where(r => r.DealerCode.ToUpper() == dc);
            }
            if (!string.IsNullOrWhiteSpace(drListStatus))
            {
                var st = drListStatus.Trim().ToUpperInvariant();
                q = q.Where(r => r.Status.ToUpper() == st);
            }
            if (!string.IsNullOrWhiteSpace(typeCRR))
            {
                var tc = typeCRR.Trim().ToUpperInvariant();
                q = q.Where(r => r.TypeCRR.ToUpper() == tc);
            }
            if (createdDateFrom.HasValue) q = q.Where(r => r.CreatedAt >= createdDateFrom.Value.Date);
            if (createdDateTo.HasValue) q = q.Where(r => r.CreatedAt <= createdDateTo.Value.Date.AddDays(1).AddTicks(-1));

            if (!string.IsNullOrWhiteSpace(vin) || !string.IsNullOrWhiteSpace(carId) || !string.IsNullOrWhiteSpace(drDtlStatus))
            {
                var vkw = !string.IsNullOrWhiteSpace(vin) ? $"%{LikeEsc(vin.Trim().ToUpperInvariant())}%" : null;
                var ckw = !string.IsNullOrWhiteSpace(carId) ? $"%{LikeEsc(carId.Trim().ToUpperInvariant())}%" : null;
                var ds = !string.IsNullOrWhiteSpace(drDtlStatus) ? drDtlStatus.Trim().ToUpperInvariant() : null;
                var matchedIds = from d in db.DocReqCars.Where(x => x.OrgId == t.OrgId)
                                 where (ds == null || d.DRDtlStatus.ToUpper() == ds)
                                    && (ckw == null || (d.CarId != null && EF.Functions.Like(d.CarId.ToUpper(), ckw, "\\")))
                                    && (vkw == null || EF.Functions.Like(d.Vin.ToUpper(), vkw, "\\"))
                                 select d.DocReqId;
                q = q.Where(r => matchedIds.Contains(r.Id));
            }

            var heads = await q.OrderByDescending(r => r.Id).AsNoTracking().ToListAsync();
            var ids = heads.Select(h => h.Id).ToList();
            var dtls = ids.Count == 0
                ? new List<DocReqCar>()
                : await db.DocReqCars.Where(c => c.OrgId == t.OrgId && ids.Contains(c.DocReqId)).AsNoTracking().ToListAsync();
            var keys = dtls.SelectMany(c => new[] { c.CarId ?? "", c.Vin }).Where(s => !string.IsNullOrWhiteSpace(s)).Distinct().ToList();
            var cars = keys.Count == 0
                ? new List<CarVinMaster>()
                : await db.CarVinMasters.Where(v => v.OrgId == t.OrgId && (keys.Contains(v.VIN) || (v.CarId != null && keys.Contains(v.CarId)))).AsNoTracking().ToListAsync();
            var pmtMap = await ComputePaymentTotalsWave6Async(db, t.OrgId, keys, new[] { "A", "F" }, false);
            var grtMap = await ComputeGrtTotalsWave6Async(db, t.OrgId, keys);

            var masters = heads.Select((h, i) => new
            {
                index = i + 1,
                drListCode = h.DocReqNo,
                h.DealerCode,
                h.TypeCRR,
                drListStatus = h.Status,
                createdDate = h.CreatedAt,
                h.ApprovedDate1,
                h.ApprovedBy1,
                h.ApprovedDate2,
                h.ApprovedBy2,
                h.LetterRepresentationNo,
                h.LetterRepresentationDate,
                h.LoanSupportDay,
                h.CancelDate,
                h.CancelBy,
                carCount = dtls.Count(d => d.DocReqId == h.Id)
            }).ToList();

            var details = dtls.Select(d =>
            {
                var h = heads.First(x => x.Id == d.DocReqId);
                var cv = cars.FirstOrDefault(v => string.Equals(v.VIN, d.Vin, StringComparison.OrdinalIgnoreCase)
                    || (d.CarId != null && string.Equals(v.CarId, d.CarId, StringComparison.OrdinalIgnoreCase)));
                var cid = d.CarId ?? cv?.CarId ?? d.Vin;
                var price = cv?.UnitPriceActual ?? d.UnitPriceActual ?? 0m;
                var paid = pmtMap.GetValueOrDefault(cid, pmtMap.GetValueOrDefault(d.Vin, 0m));
                var grt = grtMap.GetValueOrDefault(cid, grtMap.GetValueOrDefault(d.Vin, 0m));
                return new
                {
                    drListCode = h.DocReqNo,
                    carId = cid,
                    vin = !string.IsNullOrWhiteSpace(d.Vin) ? d.Vin : (cv?.VIN ?? cid),
                    modelCode = d.ModelCode ?? cv?.ModelCode ?? "",
                    specCode = cv?.SpecCode ?? "",
                    colorCode = d.ColorCode ?? cv?.ColorCode ?? "",
                    soCode = d.SoCode ?? cv?.SOCode ?? "",
                    drDtlStatus = d.DRDtlStatus,
                    bankApprStatus = d.BankApprStatus ?? "P",
                    unitPriceActual = price,
                    paymentPercent = price > 0 ? Math.Round(paid * 100m / price, 2) : 0m,
                    grtPercent = price > 0 ? Math.Round(grt * 100m / price, 2) : 0m,
                    bankCode = d.BankCode ?? cv?.HandOverBankCode ?? cv?.MortageBankCode ?? "",
                    d.ApprovedDate1,
                    d.ApprovedDate2,
                    d.RejectDate,
                    d.CancelDate,
                    d.Remark
                };
            }).ToList();

            return Results.Ok(new { dataWH = checkWH ?? false, count = masters.Count, items = masters, details });
        }).RequireAuthorization();

        app.MapPost("/api/sales/doc-req-manage/{no}/approve1", async (
            string no, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            if (await CheckHTCDirectAsync(user, db, t.OrgId) is { } denied) return denied;
            var key = no.Trim().ToUpperInvariant();
            var r = await db.DocReqs.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DocReqNo.ToUpper() == key);
            if (r == null)
                return Err("ErrHTC.Car_DocReqList_Get", $"Không tìm thấy đề nghị '{key}'.", 404);
            if (r.Status != "P")
                return Err("ErrHTC.CarDocReqApprove1", $"Đề nghị '{key}' đang ở '{r.Status}', chỉ duyệt cấp 1 khi 'P'.");

            var who = CurrentUser(user);
            var now = DateTime.Now;
            var isNormal = string.Equals(r.TypeCRR, "NORMAL", StringComparison.OrdinalIgnoreCase);
            return await RunInTxAsync(db, async () =>
            {
                r.ApprovedDate1 = now;
                r.ApprovedBy1 = who;
                if (isNormal) { r.Status = "A2"; r.ApprovedDate2 = now; r.ApprovedBy2 = who; }
                else r.Status = "A1";
                r.LogLUDateTime = now;
                r.LogLUBy = who;

                var lines = await db.DocReqCars.Where(x => x.OrgId == t.OrgId && x.DocReqId == r.Id).ToListAsync();
                foreach (var l in lines)
                {
                    l.DRDtlStatus = r.Status;
                    l.ApprovedDate1 = now; l.ApprovedBy1 = who;
                    if (isNormal) { l.ApprovedDate2 = now; l.ApprovedBy2 = who; }
                    l.LogLUDateTime = now; l.LogLUBy = who;
                }
                await db.SaveChangesAsync();
                return Results.Ok(new { drListCode = r.DocReqNo, drListStatus = r.Status, lines = lines.Count });
            });
        }).RequireAuthorization();

        app.MapPost("/api/sales/doc-req-manage/{no}/bank-approve", async (
            string no, SalesDocReqVinsDto? dto, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            if (await CheckHTCDirectAsync(user, db, t.OrgId) is { } denied) return denied;
            var key = no.Trim().ToUpperInvariant();
            var r = await db.DocReqs.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DocReqNo.ToUpper() == key);
            if (r == null)
                return Err("ErrHTC.Car_DocReqList_Get", $"Không tìm thấy đề nghị '{key}'.", 404);

            var allLines = await db.DocReqCars.Where(x => x.OrgId == t.OrgId && x.DocReqId == r.Id).ToListAsync();
            var keys = (dto?.CarIds ?? new List<string>()).Where(s => !string.IsNullOrWhiteSpace(s))
                .Select(s => s.Trim().ToUpperInvariant()).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var selected = keys.Count == 0
                ? allLines
                : allLines.Where(l => keys.Contains((l.CarId ?? l.Vin).ToUpperInvariant()) || keys.Contains(l.Vin.ToUpperInvariant())).ToList();
            if (selected.Count == 0)
                return Err("ErrHTC.Car_DocReqDtl_BankAppr_MultiX_DocReqDtlTblInvalid", "Không có xe hợp lệ để ngân hàng phê duyệt.");

            var who = CurrentUser(user);
            var now = DateTime.Now;
            foreach (var l in selected)
            {
                if (l.DRDtlStatus != "A1" && l.DRDtlStatus != "P")
                    return Err("ErrHTC.Car_DocReqDtl_CheckDB_BankApprStatusStatusNotMatched", $"Xe '{l.CarId ?? l.Vin}' đang ở '{l.DRDtlStatus}', không thể duyệt ngân hàng.");
                l.BankApprStatus = "A";
                l.BankApprDTime = now;
                l.BankApprBy = who;
                l.LogLUDateTime = now;
                l.LogLUBy = who;
            }
            await db.SaveChangesAsync();
            return Results.Ok(new { drListCode = r.DocReqNo, bankApproved = selected.Count });
        }).RequireAuthorization();

        app.MapPost("/api/sales/doc-req-manage/{no}/approve2-lines", async (
            string no, SalesDocReqVinsDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            if (await CheckHTCDirectAsync(user, db, t.OrgId) is { } denied) return denied;
            var key = no.Trim().ToUpperInvariant();
            var keys = (dto.CarIds ?? new List<string>()).Where(s => !string.IsNullOrWhiteSpace(s))
                .Select(s => s.Trim().ToUpperInvariant()).Distinct().ToList();
            if (keys.Count == 0)
                return Err("ErrHTC.CarDocReqDtlApprove2", "Chưa chọn xe cần duyệt cấp 2.");

            var r = await db.DocReqs.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DocReqNo.ToUpper() == key);
            if (r == null)
                return Err("ErrHTC.CarDocReqDtlApprove2", $"Không tìm thấy đề nghị '{key}'.", 404);

            var allLines = await db.DocReqCars.Where(x => x.OrgId == t.OrgId && x.DocReqId == r.Id).ToListAsync();
            var selected = allLines.Where(l => keys.Contains((l.CarId ?? l.Vin).ToUpperInvariant()) || keys.Contains(l.Vin.ToUpperInvariant())).ToList();
            if (selected.Count == 0)
                return Err("ErrHTC.Car_DocReqDtlNotFound", "Không tìm thấy xe thuộc đề nghị.", 404);
            foreach (var l in selected)
            {
                if (l.DRDtlStatus != "A1")
                    return Err("ErrHTC.CommonAppData_Car_DocReqDtl_DRDtlStatusNotMatched", $"Xe '{l.CarId ?? l.Vin}' đang ở '{l.DRDtlStatus}', chỉ duyệt cấp 2 từ 'A1'.");
            }

            var who = CurrentUser(user);
            var now = DateTime.Now;
            return await RunInTxAsync(db, async () =>
            {
                foreach (var l in selected)
                {
                    l.DRDtlStatus = "A2";
                    l.ApprovedDate2 = now;
                    l.ApprovedBy2 = who;
                    l.LogLUDateTime = now;
                    l.LogLUBy = who;
                }
                if (allLines.All(x => x.DRDtlStatus == "A2" || x.DRDtlStatus == "R" || x.DRDtlStatus == "C"))
                {
                    if (allLines.Any(x => x.DRDtlStatus == "A2"))
                    {
                        r.Status = "A2";
                        r.ApprovedDate2 = now;
                        r.ApprovedBy2 = who;
                    }
                }
                await db.SaveChangesAsync();
                return Results.Ok(new { drListCode = r.DocReqNo, drListStatus = r.Status, approved = selected.Count });
            });
        }).RequireAuthorization();

        app.MapPost("/api/sales/doc-req-manage/approve2-auto", async (
            AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            if (await CheckHTCDirectAsync(user, db, t.OrgId) is { } denied) return denied;
            var heads = await db.DocReqs.Where(r => r.OrgId == t.OrgId && (r.TypeCRR == "DEALER" || r.TypeCRR == "SPECIAL") && r.Status == "A1").ToListAsync();
            var ids = heads.Select(h => h.Id).ToList();
            var lines = ids.Count == 0
                ? new List<DocReqCar>()
                : await db.DocReqCars.Where(l => l.OrgId == t.OrgId && ids.Contains(l.DocReqId) && l.DRDtlStatus == "A1" && l.BankApprStatus == "A").ToListAsync();
            if (lines.Count == 0)
                return Results.Ok(new { approved = 0, headersUpdated = 0 });

            var keys = lines.SelectMany(l => new[] { l.CarId ?? "", l.Vin }).Where(s => !string.IsNullOrWhiteSpace(s)).Distinct().ToList();
            var cars = await db.CarVinMasters.AsNoTracking().Where(c => c.OrgId == t.OrgId && (keys.Contains(c.VIN) || (c.CarId != null && keys.Contains(c.CarId)))).ToListAsync();
            var pmtMap = await ComputePaymentTotalsWave6Async(db, t.OrgId, keys, new[] { "A", "F" }, false);

            var who = CurrentUser(user);
            var now = DateTime.Now;
            int countLines = 0;
            foreach (var l in lines)
            {
                var cv = cars.FirstOrDefault(c => string.Equals(c.VIN, l.Vin, StringComparison.OrdinalIgnoreCase) || (l.CarId != null && string.Equals(c.CarId, l.CarId, StringComparison.OrdinalIgnoreCase)));
                var price = cv?.UnitPriceActual ?? l.UnitPriceActual ?? 0m;
                var cid = l.CarId ?? cv?.CarId ?? l.Vin;
                var paid = pmtMap.GetValueOrDefault(cid, pmtMap.GetValueOrDefault(l.Vin, 0m));
                if (price > 0 && paid >= price)
                {
                    l.DRDtlStatus = "A2";
                    l.ApprovedDate2 = now;
                    l.ApprovedBy2 = who;
                    l.LogLUDateTime = now;
                    l.LogLUBy = who;
                    countLines++;
                }
            }
            int countHeads = 0;
            foreach (var h in heads)
            {
                var hLines = await db.DocReqCars.AsNoTracking().Where(l => l.OrgId == t.OrgId && l.DocReqId == h.Id).ToListAsync();
                if (hLines.Count > 0 && hLines.All(x => x.DRDtlStatus == "A2" || x.DRDtlStatus == "R" || x.DRDtlStatus == "C") && hLines.Any(x => x.DRDtlStatus == "A2"))
                {
                    h.Status = "A2";
                    h.ApprovedDate2 = now;
                    h.ApprovedBy2 = who;
                    countHeads++;
                }
            }
            await db.SaveChangesAsync();
            return Results.Ok(new { approved = countLines, headersUpdated = countHeads });
        }).RequireAuthorization();

        app.MapPost("/api/sales/doc-req-manage/{no}/reject-lines", async (
            string no, SalesDocReqVinsDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            if (await CheckHTCDirectAsync(user, db, t.OrgId) is { } denied) return denied;
            var key = no.Trim().ToUpperInvariant();
            var keys = (dto.CarIds ?? new List<string>()).Where(s => !string.IsNullOrWhiteSpace(s))
                .Select(s => s.Trim().ToUpperInvariant()).Distinct().ToList();
            if (keys.Count == 0)
                return Err("ErrHTC.CarDocReqDtlReject", "Chưa chọn xe cần từ chối.");

            var r = await db.DocReqs.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DocReqNo.ToUpper() == key);
            if (r == null)
                return Err("ErrHTC.Car_DocReqDtlNotFound", $"Không tìm thấy đề nghị '{key}'.", 404);

            var allLines = await db.DocReqCars.Where(x => x.OrgId == t.OrgId && x.DocReqId == r.Id).ToListAsync();
            var selected = allLines.Where(l => keys.Contains((l.CarId ?? l.Vin).ToUpperInvariant()) || keys.Contains(l.Vin.ToUpperInvariant())).ToList();
            if (selected.Count == 0)
                return Err("ErrHTC.Car_DocReqDtlNotFound", "Không tìm thấy xe cần từ chối.", 404);

            foreach (var l in selected)
            {
                if (l.DRDtlStatus != "A2")
                    return Err("ErrHTC.CommonAppData_Car_DocReqDtl_DRDtlStatusNotMatched", $"Xe '{l.CarId ?? l.Vin}' đang ở '{l.DRDtlStatus}', chỉ từ chối từ 'A2'.");
                if (string.Equals(r.TypeCRR, "NORMAL", StringComparison.OrdinalIgnoreCase))
                {
                    var hasSpecial = await (from d in db.DocReqCars.Where(x => x.OrgId == t.OrgId && x.DocReqId != r.Id && x.DRDtlStatus != "R" && x.DRDtlStatus != "C")
                                            join h in db.DocReqs.Where(x => x.OrgId == t.OrgId && x.TypeCRR == "SPECIAL") on d.DocReqId equals h.Id
                                            where d.Vin == l.Vin || (l.CarId != null && d.CarId == l.CarId)
                                            select d.Id).AnyAsync();
                    if (hasSpecial)
                        return Err("ErrHTC.CarDocReqDtlReject_ExistAnotherSpecial", $"Xe '{l.CarId ?? l.Vin}' đang tồn tại đề nghị SPECIAL hiệu lực, không thể từ chối NORMAL.");
                }
            }

            var who = CurrentUser(user);
            var now = DateTime.Now;
            foreach (var l in selected)
            {
                l.DRDtlStatus = "R";
                l.RejectDate = now;
                l.RejectBy = who;
                if (!string.IsNullOrWhiteSpace(dto.Remark)) l.Remark = dto.Remark.Trim();
                l.LogLUDateTime = now;
                l.LogLUBy = who;
            }
            if (allLines.All(x => x.DRDtlStatus == "R" || x.DRDtlStatus == "C"))
            {
                r.Status = "R";
                if (!string.IsNullOrWhiteSpace(dto.Remark)) r.Remark = dto.Remark.Trim();
            }
            await db.SaveChangesAsync();
            return Results.Ok(new { drListCode = r.DocReqNo, drListStatus = r.Status, rejected = selected.Count });
        }).RequireAuthorization();

        app.MapPost("/api/sales/doc-req-manage/{no}/cancel", async (
            string no, SalesDocReqVinsDto? dto, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            if (await CheckHTCDirectAsync(user, db, t.OrgId) is { } denied) return denied;
            var key = no.Trim().ToUpperInvariant();
            var r = await db.DocReqs.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DocReqNo.ToUpper() == key);
            if (r == null)
                return Err("ErrHTC.CommonAppData_DocReqNotFound", $"Không tìm thấy đề nghị '{key}'.", 404);
            if (r.Status != "P" && r.Status != "A1")
                return Err("ErrHTC.CommonAppData_DRListStatusNotMatched", $"Đề nghị '{key}' đang ở '{r.Status}', chỉ hủy khi 'P' hoặc 'A1'.");

            var allLines = await db.DocReqCars.Where(x => x.OrgId == t.OrgId && x.DocReqId == r.Id).ToListAsync();
            if (string.Equals(r.TypeCRR, "NORMAL", StringComparison.OrdinalIgnoreCase))
            {
                var vins = allLines.Select(l => l.Vin).Distinct().ToList();
                if (vins.Count > 0)
                {
                    var hasSpec = await (from d in db.DocReqCars.Where(x => x.OrgId == t.OrgId && x.DocReqId != r.Id && vins.Contains(x.Vin) && x.DRDtlStatus != "R" && x.DRDtlStatus != "C")
                                         join h in db.DocReqs.Where(x => x.OrgId == t.OrgId && x.TypeCRR == "SPECIAL") on d.DocReqId equals h.Id
                                         select d.Id).AnyAsync();
                    if (hasSpec)
                        return Err("ErrHTC.CarDocReqListCancel_ExistAnotherSpecial", $"Đề nghị '{key}' có xe thuộc đề nghị SPECIAL hiệu lực.");
                }
            }

            var who = CurrentUser(user);
            var now = DateTime.Now;
            r.Status = "C";
            r.CancelDate = now;
            r.CancelBy = who;
            if (!string.IsNullOrWhiteSpace(dto?.Remark)) r.Remark = dto.Remark.Trim();
            foreach (var l in allLines)
            {
                l.DRDtlStatus = "C";
                l.CancelDate = now;
                l.CancelBy = who;
                l.LogLUDateTime = now;
                l.LogLUBy = who;
            }
            await db.SaveChangesAsync();
            return Results.Ok(new { drListCode = r.DocReqNo, drListStatus = r.Status, cancelledLines = allLines.Count });
        }).RequireAuthorization();

        app.MapPost("/api/sales/doc-req-manage/{no}/cancel-lines", async (
            string no, SalesDocReqVinsDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            if (await CheckHTCDirectAsync(user, db, t.OrgId) is { } denied) return denied;
            var key = no.Trim().ToUpperInvariant();
            var keys = (dto.CarIds ?? new List<string>()).Where(s => !string.IsNullOrWhiteSpace(s))
                .Select(s => s.Trim().ToUpperInvariant()).Distinct().ToList();
            if (keys.Count == 0)
                return Err("ErrHTC.CarDocReqDtlCancel", "Chưa chọn xe cần hủy.");

            var r = await db.DocReqs.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DocReqNo.ToUpper() == key);
            if (r == null)
                return Err("ErrHTC.Car_DocReqDtlNotFound", $"Không tìm thấy đề nghị '{key}'.", 404);

            var allLines = await db.DocReqCars.Where(x => x.OrgId == t.OrgId && x.DocReqId == r.Id).ToListAsync();
            var selected = allLines.Where(l => keys.Contains((l.CarId ?? l.Vin).ToUpperInvariant()) || keys.Contains(l.Vin.ToUpperInvariant())).ToList();
            if (selected.Count == 0)
                return Err("ErrHTC.Car_DocReqDtlNotFound", "Không tìm thấy xe cần hủy.", 404);

            foreach (var l in selected)
            {
                if (l.DRDtlStatus != "A1" && l.DRDtlStatus != "A2")
                    return Err("ErrHTC.CommonAppData_Car_DocReqDtl_DRDtlStatusNotMatched", $"Xe '{l.CarId ?? l.Vin}' ở '{l.DRDtlStatus}', chỉ hủy dòng khi 'A1'/'A2'.");
                if (string.Equals(r.TypeCRR, "NORMAL", StringComparison.OrdinalIgnoreCase))
                {
                    var hasSpec = await (from d in db.DocReqCars.Where(x => x.OrgId == t.OrgId && x.DocReqId != r.Id && x.DRDtlStatus != "R" && x.DRDtlStatus != "C")
                                         join h in db.DocReqs.Where(x => x.OrgId == t.OrgId && x.TypeCRR == "SPECIAL") on d.DocReqId equals h.Id
                                         where d.Vin == l.Vin || (l.CarId != null && d.CarId == l.CarId)
                                         select d.Id).AnyAsync();
                    if (hasSpec)
                        return Err("ErrHTC.CarDocReqDtlCancel_ExistAnotherSpecial", $"Xe '{l.CarId ?? l.Vin}' đang có đề nghị SPECIAL hiệu lực.");
                }
            }

            var who = CurrentUser(user);
            var now = DateTime.Now;
            foreach (var l in selected)
            {
                l.DRDtlStatus = "C";
                l.CancelDate = now;
                l.CancelBy = who;
                if (!string.IsNullOrWhiteSpace(dto.Remark)) l.Remark = dto.Remark.Trim();
                l.LogLUDateTime = now;
                l.LogLUBy = who;
            }
            if (allLines.All(x => x.DRDtlStatus == "C" || x.DRDtlStatus == "R"))
            {
                r.Status = "C";
                r.CancelDate = now;
                r.CancelBy = who;
            }
            await db.SaveChangesAsync();
            return Results.Ok(new { drListCode = r.DocReqNo, drListStatus = r.Status, cancelled = selected.Count });
        }).RequireAuthorization();

        app.MapPost("/api/sales/doc-req-manage/{no}/delete-lines", async (
            string no, SalesDocReqVinsDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            if (await CheckHTCDirectAsync(user, db, t.OrgId) is { } denied) return denied;
            var key = no.Trim().ToUpperInvariant();
            var keys = (dto.CarIds ?? new List<string>()).Where(s => !string.IsNullOrWhiteSpace(s))
                .Select(s => s.Trim().ToUpperInvariant()).Distinct().ToList();
            if (keys.Count == 0)
                return Err("ErrHTC.Car_DocReqDtlNotFound", "Chưa chọn xe cần xóa.", 400);

            var r = await db.DocReqs.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DocReqNo.ToUpper() == key);
            if (r == null)
                return Err("ErrHTC.CommonAppData_DocReqNotFound", $"Không tìm thấy đề nghị '{key}'.", 404);

            var allLines = await db.DocReqCars.Where(x => x.OrgId == t.OrgId && x.DocReqId == r.Id).ToListAsync();
            var selected = allLines.Where(l => keys.Contains((l.CarId ?? l.Vin).ToUpperInvariant()) || keys.Contains(l.Vin.ToUpperInvariant())).ToList();
            if (selected.Count == 0)
                return Err("ErrHTC.Car_DocReqDtlNotFound", "Không tìm thấy xe cần xóa.", 404);

            foreach (var l in selected)
            {
                if (l.DRDtlStatus != "P")
                    return Err("ErrHTC.CommonAppData_Car_DocReqDtl_DRDtlStatusNotMatched", $"Xe '{l.CarId ?? l.Vin}' ở '{l.DRDtlStatus}', chỉ xóa dòng khi 'P'.");
                if (string.Equals(r.TypeCRR, "NORMAL", StringComparison.OrdinalIgnoreCase))
                {
                    var hasSpec = await (from d in db.DocReqCars.Where(x => x.OrgId == t.OrgId && x.DocReqId != r.Id && x.DRDtlStatus != "R" && x.DRDtlStatus != "C")
                                         join h in db.DocReqs.Where(x => x.OrgId == t.OrgId && x.TypeCRR == "SPECIAL") on d.DocReqId equals h.Id
                                         where d.Vin == l.Vin || (l.CarId != null && d.CarId == l.CarId)
                                         select d.Id).AnyAsync();
                    if (hasSpec)
                        return Err("ErrHTC.CarDocReqDtlDelete_ExistAnotherSpecial", $"Xe '{l.CarId ?? l.Vin}' đang có đề nghị SPECIAL hiệu lực.");
                }
            }

            db.DocReqCars.RemoveRange(selected);
            var remain = allLines.Count - selected.Count;
            if (remain == 0) db.DocReqs.Remove(r);
            await db.SaveChangesAsync();
            return Results.Ok(new { drListCode = key, deleted = selected.Count, headerDeleted = remain == 0 });
        }).RequireAuthorization();

        // =========================================================================
        // 12. FrmMngDocReqTCG — Quản lý Đề nghị giấy tờ xe TCG (Car_DocReqTCGList / Dtl)
        // =========================================================================
        app.MapGet("/api/sales/doc-req-tcg-manage", async (
            AppDbContext db, ITenantContext t, ClaimsPrincipal user,
            string? drListCode, string? drListStatus, string? drDtlStatus,
            string? carId, string? vin,
            DateTime? createdDateFrom, DateTime? createdDateTo, bool? checkWH) =>
        {
            if (await CheckHTCDirectAsync(user, db, t.OrgId) is { } denied) return denied;

            var q = db.DocReqs.Where(x => x.OrgId == t.OrgId && x.TypeCRR == "DEALERTCG");
            if (!string.IsNullOrWhiteSpace(drListCode))
            {
                var kw = $"%{LikeEsc(drListCode.Trim().ToUpperInvariant())}%";
                q = q.Where(x => EF.Functions.Like(x.DocReqNo.ToUpper(), kw, "\\"));
            }
            if (!string.IsNullOrWhiteSpace(drListStatus))
            {
                var st = drListStatus.Trim().ToUpperInvariant();
                q = q.Where(x => x.Status.ToUpper() == st);
            }
            if (createdDateFrom.HasValue) q = q.Where(x => x.CreatedAt >= createdDateFrom.Value.Date);
            if (createdDateTo.HasValue) q = q.Where(x => x.CreatedAt <= createdDateTo.Value.Date.AddDays(1).AddTicks(-1));

            if (!string.IsNullOrWhiteSpace(vin) || !string.IsNullOrWhiteSpace(carId) || !string.IsNullOrWhiteSpace(drDtlStatus))
            {
                var vkw = !string.IsNullOrWhiteSpace(vin) ? $"%{LikeEsc(vin.Trim().ToUpperInvariant())}%" : null;
                var ckw = !string.IsNullOrWhiteSpace(carId) ? $"%{LikeEsc(carId.Trim().ToUpperInvariant())}%" : null;
                var ds = !string.IsNullOrWhiteSpace(drDtlStatus) ? drDtlStatus.Trim().ToUpperInvariant() : null;
                var matched = from d in db.DocReqCars.Where(x => x.OrgId == t.OrgId)
                              where (ds == null || d.DRDtlStatus.ToUpper() == ds)
                                 && (vkw == null || EF.Functions.Like(d.Vin.ToUpper(), vkw, "\\"))
                                 && (ckw == null || (d.CarId != null && EF.Functions.Like(d.CarId.ToUpper(), ckw, "\\")))
                              select d.DocReqId;
                q = q.Where(x => matched.Contains(x.Id));
            }

            var heads = await q.OrderByDescending(x => x.Id).AsNoTracking().ToListAsync();
            var ids = heads.Select(h => h.Id).ToList();
            var dtls = ids.Count == 0
                ? new List<DocReqCar>()
                : await db.DocReqCars.Where(c => c.OrgId == t.OrgId && ids.Contains(c.DocReqId)).AsNoTracking().ToListAsync();
            var keys = dtls.Select(c => c.CarId ?? c.Vin).Distinct().ToList();
            var vins = dtls.Select(c => c.Vin).Distinct().ToList();
            var cars = vins.Count == 0
                ? new List<CarVinMaster>()
                : await db.CarVinMasters.Where(v => v.OrgId == t.OrgId && vins.Contains(v.VIN)).AsNoTracking().ToListAsync();
            var pmtMap = await ComputePaymentTotalsWave6Async(db, t.OrgId, keys, new[] { "A", "F" }, false);
            var depMap = await ComputePaymentTotalsWave6Async(db, t.OrgId, keys, new[] { "A", "F" }, true);
            var grtMap = await ComputeGrtTotalsWave6Async(db, t.OrgId, keys);

            var masters = heads.Select((h, i) => new
            {
                index = i + 1,
                drListCode = h.DocReqNo,
                h.DealerCode,
                createdDate = h.CreatedAt,
                h.CreatedBy,
                drListStatus = h.Status,
                h.ApprovedDate2,
                h.ApprovedBy2,
                carCount = dtls.Count(d => d.DocReqId == h.Id)
            }).ToList();

            var details = dtls.Select(d =>
            {
                var h = heads.First(x => x.Id == d.DocReqId);
                var cv = cars.FirstOrDefault(v => string.Equals(v.VIN, d.Vin, StringComparison.OrdinalIgnoreCase));
                var cid = d.CarId ?? cv?.CarId ?? d.Vin;
                var price = d.UnitPriceActual ?? cv?.UnitPriceActual ?? 0m;
                var paid = pmtMap.GetValueOrDefault(cid, pmtMap.GetValueOrDefault(d.Vin, 0m));
                var dep = depMap.GetValueOrDefault(cid, depMap.GetValueOrDefault(d.Vin, 0m));
                var grt = grtMap.GetValueOrDefault(cid, grtMap.GetValueOrDefault(d.Vin, 0m));
                return new
                {
                    drListCode = h.DocReqNo,
                    dealerCode = d.DealerCode ?? h.DealerCode,
                    soCode = d.SoCode ?? cv?.SOCode ?? "",
                    carId = cid,
                    vin = d.Vin,
                    engineNo = d.EngineNo ?? cv?.EngineNo ?? "",
                    modelCode = d.ModelCode ?? cv?.ModelCode ?? "",
                    description = d.Description ?? "",
                    colorCode = d.ColorCode ?? cv?.ColorCode ?? "",
                    colorNameVN = d.ColorNameVN ?? "",
                    drDtlStatus = d.DRDtlStatus,
                    unitPriceActual = price,
                    paymentPercent = price > 0 ? Math.Round(paid * 100m / price, 2) : 0m,
                    paymentDepositPercent = price > 0 ? Math.Round(dep * 100m / price, 2) : 0m,
                    grtPercent = price > 0 ? Math.Round(grt * 100m / price, 2) : 0m,
                    bankCode = d.BankCode ?? cv?.HandOverBankCode ?? "",
                    declarationNo = d.DeclarationNo ?? cv?.DeclarationNo ?? "",
                    coDate = d.CODate ?? cv?.CODate,
                    drFullDocDate = d.DRFullDocDate ?? cv?.DRFullDocDate,
                    documentsStatus = d.DocumentsStatus ?? cv?.DocumentsStatus ?? "",
                    d.ApprovedDate1,
                    d.ApprovedDate2,
                    d.ApprovedBy2,
                    d.CancelDate,
                    d.CancelBy,
                    d.Remark
                };
            }).ToList();

            return Results.Ok(new { dataWH = checkWH ?? false, count = masters.Count, items = masters, details });
        }).RequireAuthorization();

        app.MapPost("/api/sales/doc-req-tcg-manage/{no}/approve2-lines", async (
            string no, SalesDocReqTcgApproveDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            if (await CheckHTCDirectAsync(user, db, t.OrgId) is { } denied) return denied;
            var key = no.Trim().ToUpperInvariant();
            var vins = (dto.Vins ?? new List<string>()).Where(s => !string.IsNullOrWhiteSpace(s))
                .Select(s => s.Trim().ToUpperInvariant()).Distinct().ToList();
            if (vins.Count == 0)
                return Err("ErrHTC.CarDocReqTCGDtlApprove2", "Chưa chọn VIN cần duyệt đề nghị TCG.");

            var doc = await db.DocReqs.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DocReqNo.ToUpper() == key && x.TypeCRR == "DEALERTCG");
            if (doc == null)
                return Err("ErrHTC.Car_DocReqTCGList_Get", $"Không tìm thấy đề nghị TCG '{key}'.", 404);

            var allLines = await db.DocReqCars.Where(c => c.OrgId == t.OrgId && c.DocReqId == doc.Id).ToListAsync();
            var selected = allLines.Where(c => vins.Contains(c.Vin.ToUpperInvariant())).ToList();
            if (selected.Count == 0)
                return Err("ErrHTC.Car_DocReqTCGDtlNotFound", "Không tìm thấy VIN thuộc đề nghị TCG.", 404);

            foreach (var l in selected)
            {
                if (l.DRDtlStatus != "P")
                    return Err("ErrHTC.CommonAppData_Car_DocReqDtl_DRDtlStatusNotMatched", $"VIN '{l.Vin}' đang ở '{l.DRDtlStatus}', chỉ duyệt TCG từ 'P'.");
            }

            var who = CurrentUser(user);
            var now = DateTime.Now;
            return await RunInTxAsync(db, async () =>
            {
                foreach (var l in selected)
                {
                    l.DRDtlStatus = "A2";
                    l.DRTCGDtlStatus = "A2";
                    l.ApprovedDate1 = now;
                    l.ApprovedBy1 = who;
                    l.ApprovedDate2 = now;
                    l.ApprovedBy2 = who;
                    l.LogLUDateTime = now;
                    l.LogLUBy = who;
                }
                if (allLines.All(x => x.DRDtlStatus == "A2" || x.DRDtlStatus == "C" || x.DRDtlStatus == "R") && allLines.Any(x => x.DRDtlStatus == "A2"))
                {
                    doc.Status = "A2";
                    doc.ApprovedDate2 = now;
                    doc.ApprovedBy2 = who;
                }
                await db.SaveChangesAsync();
                return Results.Ok(new { drListCode = doc.DocReqNo, drListStatus = doc.Status, approved = selected.Count });
            });
        }).RequireAuthorization();

        // =========================================================================
        // 13. DlvMinutes\FrmHTCMngDlvMinutes — HTC Quản lý Biên bản giao nhận xe (Sto_DlvMinutes)
        // =========================================================================
        app.MapGet("/api/sales/htc-dlv-minutes", async (
            AppDbContext db, ITenantContext t, ClaimsPrincipal user,
            string? dlvMinutesNo, string? dealerCode, string? transporterCode,
            string? fDlvMnStatus, string? tDlvMnStatus, string? transpReqType,
            string? vin, DateTime? createdDateFrom, DateTime? createdDateTo, bool? checkWH) =>
        {
            if (await CheckHTCDirectAsync(user, db, t.OrgId) is { } denied) return denied;

            var q = db.TranspDlvConfirms.Where(m => m.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(dlvMinutesNo))
            {
                var kw = $"%{LikeEsc(dlvMinutesNo.Trim().ToUpperInvariant())}%";
                q = q.Where(m => EF.Functions.Like(m.DlvMinutesNo.ToUpper(), kw, "\\"));
            }
            if (!string.IsNullOrWhiteSpace(dealerCode))
            {
                var dc = dealerCode.Trim().ToUpperInvariant();
                q = q.Where(m => m.DealerCode.ToUpper() == dc);
            }
            if (!string.IsNullOrWhiteSpace(transporterCode))
            {
                var tc = transporterCode.Trim().ToUpperInvariant();
                q = q.Where(m => m.TransporterCode.ToUpper() == tc);
            }
            if (!string.IsNullOrWhiteSpace(fDlvMnStatus))
            {
                var fs = fDlvMnStatus.Trim().ToUpperInvariant();
                q = q.Where(m => m.FDlvMnStatus.ToUpper() == fs);
            }
            if (!string.IsNullOrWhiteSpace(tDlvMnStatus))
            {
                var ts = tDlvMnStatus.Trim().ToUpperInvariant();
                q = q.Where(m => m.TDlvMnStatus.ToUpper() == ts);
            }
            if (!string.IsNullOrWhiteSpace(transpReqType))
            {
                var rt = transpReqType.Trim().ToUpperInvariant();
                q = q.Where(m => m.TranspReqType != null && m.TranspReqType.ToUpper() == rt);
            }
            if (createdDateFrom.HasValue) q = q.Where(m => m.CreatedAt >= createdDateFrom.Value.Date);
            if (createdDateTo.HasValue) q = q.Where(m => m.CreatedAt <= createdDateTo.Value.Date.AddDays(1).AddTicks(-1));
            if (!string.IsNullOrWhiteSpace(vin))
            {
                var vkw = $"%{LikeEsc(vin.Trim().ToUpperInvariant())}%";
                var matchedIds = db.TranspDlvConfirmCars.Where(c => c.OrgId == t.OrgId && EF.Functions.Like(c.VIN.ToUpper(), vkw, "\\"))
                    .Select(c => c.TranspDlvConfirmId);
                q = q.Where(m => matchedIds.Contains(m.Id));
            }

            var heads = await q.OrderByDescending(m => m.Id).AsNoTracking().ToListAsync();
            var ids = heads.Select(h => h.Id).ToList();
            var cars = ids.Count == 0
                ? new List<TranspDlvConfirmCar>()
                : await db.TranspDlvConfirmCars.Where(c => c.OrgId == t.OrgId && ids.Contains(c.TranspDlvConfirmId)).AsNoTracking().ToListAsync();
            var checks = ids.Count == 0
                ? new List<DlvMinutesCheckItem>()
                : await db.DlvMinutesCheckItems.AsNoTracking().Where(c => c.OrgId == t.OrgId && ids.Contains(c.TranspDlvConfirmId)).ToListAsync();
            var transporters = (await db.Transporters.Where(x => x.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(x => x.TransporterCode, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First().TransporterName ?? "", StringComparer.OrdinalIgnoreCase);

            string? FStat(List<DlvMinutesCheckItem> list, string grp, string code) =>
                list.FirstOrDefault(x => string.Equals(x.ItemGroup, grp, StringComparison.OrdinalIgnoreCase) && string.Equals(x.ItemCode, code, StringComparison.OrdinalIgnoreCase))?.FStatus ?? "OK";

            var items = heads.Select((h, idx) =>
            {
                var hCars = cars.Where(c => c.TranspDlvConfirmId == h.Id).ToList();
                var hChecks = checks.Where(c => c.TranspDlvConfirmId == h.Id).ToList();
                var firstVin = hCars.FirstOrDefault()?.VIN ?? "";
                return new
                {
                    index = idx + 1,
                    h.DlvMinutesNo,
                    DlvMnNo = h.DlvMinutesNo,
                    h.DealerCode,
                    h.TransporterCode,
                    transporterName = transporters.GetValueOrDefault(h.TransporterCode, ""),
                    h.TranspReqNo,
                    h.TranspReqType,
                    h.DeliveryOrderNo,
                    h.RefOrdNo,
                    h.FDlvMnStatus,
                    h.TDlvMnStatus,
                    h.FStorageCode,
                    h.TStorageCode,
                    h.DlvStartDate,
                    h.DlvEndDate,
                    h.ExpectedDlvEndDate,
                    h.PlateNo,
                    h.DriverId,
                    h.TPlateNo,
                    h.TDriverId,
                    h.TDriverName,
                    h.TFVCode,
                    h.TPVCode,
                    h.TFValSys,
                    h.TFValReal,
                    h.TPValSys,
                    h.TPValReal,
                    h.FRemark,
                    h.TRemark,
                    h.TFRemark,
                    h.FApprovedDate,
                    h.FApprovedBy,
                    h.TApprovedDate,
                    h.TApprovedBy,
                    h.CreatedAt,
                    CreatedDate = h.CreatedAt,
                    VIN = firstVin,
                    CarId = firstVin,
                    FStatus_DA_CDGuaranty = FStat(hChecks, "DA", "CDGuaranty"),
                    FStatus_DA_GuarantyBooklet = FStat(hChecks, "DA", "GuarantyBooklet"),
                    FStatus_DA_OriginalCertificate = FStat(hChecks, "DA", "OriginalCertificate"),
                    FStatus_DA_OriginalInvoice = FStat(hChecks, "DA", "OriginalInvoice"),
                    FStatus_DA_StampedInvoice = FStat(hChecks, "DA", "StampedInvoice"),
                    FStatus_DA_UserManual = FStat(hChecks, "DA", "UserManual"),
                    FStatus_IS_AirCondition = FStat(hChecks, "IS", "AirCondition"),
                    FStatus_IS_CigarLighter = FStat(hChecks, "IS", "CigarLighter"),
                    FStatus_IS_FloorPanel = FStat(hChecks, "IS", "FloorPanel"),
                    FStatus_IS_InstrumentPanel = FStat(hChecks, "IS", "InstrumentPanel"),
                    FStatus_IS_Mirror = FStat(hChecks, "IS", "Mirror"),
                    FStatus_IS_RadioCD = FStat(hChecks, "IS", "RadioCD"),
                    FStatus_IS_RoofLamps = FStat(hChecks, "IS", "RoofLamps"),
                    FStatus_IS_RoofMat = FStat(hChecks, "IS", "RoofMat"),
                    FStatus_IS_Seats = FStat(hChecks, "IS", "Seats"),
                    FStatus_IS_Sunvisor = FStat(hChecks, "IS", "Sunvisor"),
                    FStatus_IS_Switchs = FStat(hChecks, "IS", "Switchs"),
                    FStatus_IS_TrimPanel = FStat(hChecks, "IS", "TrimPanel"),
                    FStatus_OS_Antenna = FStat(hChecks, "OS", "Antenna"),
                    FStatus_OS_Chassis = FStat(hChecks, "OS", "Chassis"),
                    FStatus_OS_Glass = FStat(hChecks, "OS", "Glass"),
                    FStatus_OS_LightSystem = FStat(hChecks, "OS", "LightSystem"),
                    FStatus_OS_Logo = FStat(hChecks, "OS", "Logo"),
                    FStatus_OS_Mirrors = FStat(hChecks, "OS", "Mirrors"),
                    FStatus_OS_Moulding = FStat(hChecks, "OS", "Moulding"),
                    FStatus_OS_Paint = FStat(hChecks, "OS", "Paint"),
                    FStatus_OS_Wipers = FStat(hChecks, "OS", "Wipers"),
                    FStatus_SP_KeyEnvelope = FStat(hChecks, "SP", "KeyEnvelope"),
                    FStatus_SP_SpareWheel = FStat(hChecks, "SP", "SpareWheel"),
                    FStatus_SP_ToolBag = FStat(hChecks, "SP", "ToolBag"),
                    FStatus_SP_WheelCover = FStat(hChecks, "SP", "WheelCover"),
                    carCount = hCars.Count,
                    vins = string.Join(", ", hCars.Select(c => c.VIN))
                };
            }).ToList();

            return Results.Ok(new { dataWH = checkWH ?? false, count = items.Count, items });
        }).RequireAuthorization();

        app.MapGet("/api/sales/htc-dlv-minutes/{no}", async (
            string no, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            if (await CheckHTCDirectAsync(user, db, t.OrgId) is { } denied) return denied;
            var key = no.Trim().ToUpperInvariant();
            var m = await db.TranspDlvConfirms.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DlvMinutesNo.ToUpper() == key);
            if (m == null)
                return Err("ErrHTC.Sto_DlvMinutes_CommonAppData_DlvNoNotFound", $"Không tìm thấy biên bản '{key}'.", 404);

            var cars = await db.TranspDlvConfirmCars.Where(c => c.OrgId == t.OrgId && c.TranspDlvConfirmId == m.Id).AsNoTracking().ToListAsync();
            var checks = await db.DlvMinutesCheckItems.Where(c => c.OrgId == t.OrgId && c.TranspDlvConfirmId == m.Id).AsNoTracking().ToListAsync();
            return Results.Ok(new { header = m, cars, checks });
        }).RequireAuthorization();

        app.MapPost("/api/sales/htc-dlv-minutes/{no}/approve-f", async (
            string no, SalesDcDecisionDto? dto, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            if (await CheckHTCDirectAsync(user, db, t.OrgId) is { } denied) return denied;
            var key = no.Trim().ToUpperInvariant();
            var m = await db.TranspDlvConfirms.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DlvMinutesNo.ToUpper() == key);
            if (m == null)
                return Err("ErrHTC.Sto_DlvMinutes_CommonAppData_DlvNoNotFound", $"Không tìm thấy biên bản '{key}'.", 404);
            if (m.FDlvMnStatus != "P")
                return Err("ErrHTC.Sto_DlvMinutes_Approve_CheckOnDB_Master", $"Biên bản '{key}' đang ở FDlvMnStatus='{m.FDlvMnStatus}', chỉ duyệt/từ chối phía giao khi 'P'.");

            var isReject = string.Equals(dto?.FlagUnapprove, "1", StringComparison.OrdinalIgnoreCase)
                || string.Equals(dto?.Action, "R", StringComparison.OrdinalIgnoreCase);
            var who = CurrentUser(user);
            var now = DateTime.Now;
            m.FDlvMnStatus = isReject ? "R" : "A";
            m.FApprovedDate = now;
            m.FApprovedBy = who;
            if (!string.IsNullOrWhiteSpace(dto?.Remark)) m.Remark = dto.Remark.Trim();
            m.LogLUDateTime = now;
            m.LogLUBy = who;
            await db.SaveChangesAsync();
            return Results.Ok(new { m.DlvMinutesNo, m.FDlvMnStatus, m.TDlvMnStatus, m.FApprovedDate, m.FApprovedBy });
        }).RequireAuthorization();

        app.MapPost("/api/sales/htc-dlv-minutes/{no}/input-fee", async (
            string no, SalesHtcDlvInputFeeDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            if (await CheckHTCDirectAsync(user, db, t.OrgId) is { } denied) return denied;
            var key = no.Trim().ToUpperInvariant();
            var flag = (dto.FlagFeeOrPer ?? "").Trim().ToUpperInvariant();
            if (flag != "FEE" && flag != "PER")
                return Err("ErrHTC.Sto_DlvMinutes_InputFee_InvalidFeeOrPer", "FlagFeeOrPer chỉ chấp nhận 'FEE' hoặc 'PER'.");

            var m = await db.TranspDlvConfirms.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DlvMinutesNo.ToUpper() == key);
            if (m == null)
                return Err("ErrHTC.Sto_DlvMinutes_CommonAppData_DlvNoNotFound", $"Không tìm thấy biên bản '{key}'.", 404);

            var who = CurrentUser(user);
            var now = DateTime.Now;
            if (flag == "FEE")
            {
                if (!dto.TFValReal.HasValue || dto.TFValReal.Value < 0)
                    return Err("ErrHTC.Sto_DlvMinutes_InputFee_InvalidTFValReal", "Cước phí thực tế (TFValReal) phải >= 0.");
                m.TFValReal = dto.TFValReal.Value;
            }
            else
            {
                if (m.FDlvMnStatus != "A" || m.TDlvMnStatus != "A")
                    return Err("ErrHTC.Sto_DlvMinutes_InputFee_CheckOnDB_Master", "Chỉ nhập phạt thực tế (PER) khi cả hai phía F và T đều đã duyệt ('A').");
                if (!dto.TPValReal.HasValue || dto.TPValReal.Value < 0)
                    return Err("ErrHTC.Sto_DlvMinutes_InputFee_InvalidTPValReal", "Phí phạt thực tế (TPValReal) phải >= 0.");
                m.TPValReal = dto.TPValReal.Value;
            }
            if (dto.TFRemark != null) m.TFRemark = dto.TFRemark.Trim();
            m.TFInputDate = now;
            m.TFInputBy = who;
            m.LogLUDateTime = now;
            m.LogLUBy = who;
            await db.SaveChangesAsync();
            return Results.Ok(new { m.DlvMinutesNo, m.TFValReal, m.TPValReal, m.TFRemark, m.TFInputDate, m.TFInputBy });
        }).RequireAuthorization();

        app.MapDelete("/api/sales/htc-dlv-minutes/{no}", async (
            string no, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            if (await CheckHTCDirectAsync(user, db, t.OrgId) is { } denied) return denied;
            var key = no.Trim().ToUpperInvariant();
            var m = await db.TranspDlvConfirms.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DlvMinutesNo.ToUpper() == key);
            if (m == null)
                return Err("ErrHTC.Sto_DlvMinutes_CommonAppData_DlvNoNotFound", $"Không tìm thấy biên bản '{key}'.", 404);
            if ((m.FDlvMnStatus != "P" && m.FDlvMnStatus != "A") || m.TDlvMnStatus != "P")
                return Err("ErrHTC.Sto_DlvMinutes_Del_DeliveryFinished", $"Biên bản '{key}' ở trạng thái F='{m.FDlvMnStatus}', T='{m.TDlvMnStatus}', chỉ xóa khi F in ('P','A') và T='P'.");

            var who = CurrentUser(user);
            var now = DateTime.Now;
            return await RunInTxAsync(db, async () =>
            {
                var cars = await db.TranspDlvConfirmCars.Where(c => c.OrgId == t.OrgId && c.TranspDlvConfirmId == m.Id).ToListAsync();
                var checks = await db.DlvMinutesCheckItems.Where(c => c.OrgId == t.OrgId && c.TranspDlvConfirmId == m.Id).ToListAsync();
                db.DlvMinutesHisDels.Add(new DlvMinutesHisDel
                {
                    OrgId = t.OrgId,
                    DlvMinutesNo = m.DlvMinutesNo,
                    DealerCode = m.DealerCode,
                    TransporterCode = m.TransporterCode,
                    FDlvMnStatus = m.FDlvMnStatus,
                    TDlvMnStatus = m.TDlvMnStatus,
                    ConfirmStatus = m.ConfirmStatus,
                    DlvStartDate = m.DlvStartDate,
                    DlvEndDate = m.DlvEndDate,
                    FProvinceCode = m.FProvinceCode,
                    FDistrictCode = m.FDistrictCode,
                    TProvinceCode = m.TProvinceCode,
                    TDistrictCode = m.TDistrictCode,
                    Remark = m.Remark,
                    CarCount = cars.Count,
                    DelDTime = now,
                    DelBy = who
                });
                db.DlvMinutesCheckItems.RemoveRange(checks);
                db.TranspDlvConfirmCars.RemoveRange(cars);
                db.TranspDlvConfirms.Remove(m);
                await db.SaveChangesAsync();
                return Results.Ok(new { deleted = true, dlvMinutesNo = m.DlvMinutesNo });
            });
        }).RequireAuthorization();

        // =========================================================================
        // 14. FrmCapNhatTTHuyXe — Cập nhật trạng thái hủy / phục hồi xe chưa MapVIN
        // =========================================================================
        app.MapGet("/api/sales/car-cancel-status/lookup", async (
            AppDbContext db, ITenantContext t, ClaimsPrincipal user, string? carIds) =>
        {
            if (await CheckHTCDirectAsync(user, db, t.OrgId) is { } denied) return denied;
            var rawIds = (carIds ?? "").Split(new[] { ',', ';', '\n', '\r', ' ' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(s => s.Trim().ToUpperInvariant()).Distinct().ToList();
            if (rawIds.Count == 0)
            {
                var sample = await db.CarVinMasters.Where(c => c.OrgId == t.OrgId && c.CarId != null)
                    .OrderByDescending(c => c.Id).Take(100)
                    .Select(c => new
                    {
                        carId = c.CarId!,
                        c.VIN,
                        c.MappedVin,
                        c.ModelCode,
                        c.SpecCode,
                        c.ColorCode,
                        c.DealerCode,
                        flagActive = c.FlagActive ?? "1",
                        c.CarCancelType,
                        c.CarCancelRemark,
                        c.CarCancelDate
                    }).ToListAsync();
                return Results.Ok(new { count = sample.Count, items = sample });
            }

            var cars = await db.CarVinMasters
                .Where(c => c.OrgId == t.OrgId && c.CarId != null && rawIds.Contains(c.CarId.ToUpper()))
                .AsNoTracking().ToListAsync();
            var items = rawIds.Select((cid, idx) =>
            {
                var c = cars.FirstOrDefault(x => string.Equals(x.CarId, cid, StringComparison.OrdinalIgnoreCase));
                return new
                {
                    index = idx + 1,
                    carId = cid,
                    found = c != null,
                    vin = c?.VIN ?? "",
                    mappedVin = c?.MappedVin ?? "",
                    modelCode = c?.ModelCode ?? "",
                    specCode = c?.SpecCode ?? "",
                    colorCode = c?.ColorCode ?? "",
                    dealerCode = c?.DealerCode ?? "",
                    flagActive = c?.FlagActive ?? "",
                    carCancelType = c?.CarCancelType ?? "",
                    carCancelRemark = c?.CarCancelRemark ?? "",
                    carCancelDate = c?.CarCancelDate
                };
            }).ToList();

            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();

        app.MapPost("/api/sales/car-cancel-status/cancel", async (
            SalesCarCancelSpecialDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            if (await CheckHTCDirectAsync(user, db, t.OrgId) is { } denied) return denied;
            var carIds = (dto.CarIds ?? new List<string>()).Where(s => !string.IsNullOrWhiteSpace(s))
                .Select(s => s.Trim().ToUpperInvariant()).ToList();
            if (carIds.Count == 0)
                return Err("ErrHTC.Car_Car_UpdSpecial_HuyXe_Input_PDI_CarTblInvalid", "Lưới dữ liệu xe trống.");
            var dup = carIds.GroupBy(x => x, StringComparer.OrdinalIgnoreCase).FirstOrDefault(g => g.Count() > 1);
            if (dup != null)
                return Err("ErrHTC.Car_Car_UpdSpecial_HuyXe", $"Xe '{dup.Key}' bị lặp trong danh sách.");

            var cars = await db.CarVinMasters.Where(c => c.OrgId == t.OrgId && c.CarId != null && carIds.Contains(c.CarId.ToUpper())).ToListAsync();
            var who = CurrentUser(user);
            var now = DateTime.Now;
            var updated = new List<string>();

            return await RunInTxAsync(db, async () =>
            {
                foreach (var cid in carIds)
                {
                    var cv = cars.FirstOrDefault(c => string.Equals(c.CarId, cid, StringComparison.OrdinalIgnoreCase));
                    if (cv == null)
                        return Err("ErrHTC.Car_Car_UpdSpecial_HuyXe_Input_PDI_CarTblNotFound", $"Xe '{cid}' không có trong hệ thống.", 404);
                    if ((cv.FlagActive ?? "1") != "1")
                        return Err("ErrHTC.Car_Car_UpdSpecial_HuyXe_NotAllowUpdate", $"Xe '{cid}' không ở trạng thái hiệu lực (FlagActive='1').");
                    if (!string.IsNullOrWhiteSpace(cv.MappedVin))
                        return Err("ErrHTC.Car_Car_UpdSpecial_HuyXe_NotAllowUpdate", $"Xe '{cid}' đã map VIN '{cv.MappedVin}', không thể hủy đặc biệt.");

                    cv.FlagActive = "0";
                    cv.CarCancelRemark = string.IsNullOrWhiteSpace(dto.Remark) ? "Huy Xe upd for MapVIN support" : dto.Remark.Trim();
                    cv.CarCancelDate = now.Date;
                    cv.CarCancelBy = who;
                    cv.CarCancelType = "NONE";
                    cv.LogLUDateTime = now;
                    cv.LogLUBy = who;
                    updated.Add(cv.CarId!);
                }
                await db.SaveChangesAsync();
                return Results.Ok(new { count = updated.Count, updated, flagActive = "0" });
            });
        }).RequireAuthorization();

        app.MapPost("/api/sales/car-cancel-status/activate", async (
            SalesCarCancelSpecialDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            if (await CheckHTCDirectAsync(user, db, t.OrgId) is { } denied) return denied;
            var carIds = (dto.CarIds ?? new List<string>()).Where(s => !string.IsNullOrWhiteSpace(s))
                .Select(s => s.Trim().ToUpperInvariant()).ToList();
            if (carIds.Count == 0)
                return Err("ErrHTC.Car_Car_UpdSpecial_PhucHoi_Input_PDI_CarTblInvalid", "Lưới dữ liệu xe trống.");
            var dup = carIds.GroupBy(x => x, StringComparer.OrdinalIgnoreCase).FirstOrDefault(g => g.Count() > 1);
            if (dup != null)
                return Err("ErrHTC.Car_Car_UpdSpecial_PhucHoi", $"Xe '{dup.Key}' bị lặp trong danh sách.");

            var cars = await db.CarVinMasters.Where(c => c.OrgId == t.OrgId && c.CarId != null && carIds.Contains(c.CarId.ToUpper())).ToListAsync();
            var who = CurrentUser(user);
            var now = DateTime.Now;
            var updated = new List<string>();

            return await RunInTxAsync(db, async () =>
            {
                foreach (var cid in carIds)
                {
                    var cv = cars.FirstOrDefault(c => string.Equals(c.CarId, cid, StringComparison.OrdinalIgnoreCase));
                    if (cv == null)
                        return Err("ErrHTC.Car_Car_UpdSpecial_PhucHoi_Input_PDI_CarTblNotFound", $"Xe '{cid}' không có trong hệ thống.", 404);
                    if (cv.FlagActive != "0")
                        return Err("ErrHTC.Car_Car_UpdSpecial_PhucHoi_NotAllowUpdate", $"Xe '{cid}' không ở trạng thái đã hủy (FlagActive='0').");
                    if (!string.IsNullOrWhiteSpace(cv.MappedVin))
                        return Err("ErrHTC.Car_Car_UpdSpecial_PhucHoi_NotAllowUpdate", $"Xe '{cid}' đã map VIN '{cv.MappedVin}', không thể phục hồi đặc biệt.");

                    cv.FlagActive = "1";
                    cv.CarCancelRemark = null;
                    cv.CarCancelDate = null;
                    cv.CarCancelBy = null;
                    cv.CarCancelType = "NONE";
                    cv.LogLUDateTime = now;
                    cv.LogLUBy = who;
                    updated.Add(cv.CarId!);
                }
                await db.SaveChangesAsync();
                return Results.Ok(new { count = updated.Count, updated, flagActive = "1" });
            });
        }).RequireAuthorization();

        // =========================================================================
        // 15. SalesDealer\FrmMngSalesManViolateHTC — HTC Quản lý vi phạm NVBH (HR_SalesManViolate)
        // =========================================================================
        app.MapGet("/api/sales/salesman-violate-htc", async (
            AppDbContext db, ITenantContext t, ClaimsPrincipal user,
            string? smHyundaiCode, string? smName, string? identityCardNo, string? smPhoneNo,
            string? dealerCode, int? violateNumber, string? violateType,
            DateTime? endDateFrom, DateTime? endDateTo) =>
        {
            if (await CheckHTCDirectAsync(user, db, t.OrgId) is { } denied) return denied;

            var q = db.SalesManViolates.Where(v => v.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(dealerCode))
            {
                var dc = dealerCode.Trim().ToUpperInvariant();
                q = q.Where(v => v.DealerCode.ToUpper() == dc);
            }
            if (violateNumber.HasValue)
                q = q.Where(v => v.ViolateNumber == violateNumber.Value);
            if (!string.IsNullOrWhiteSpace(violateType))
            {
                var vt = violateType.Trim().ToUpperInvariant();
                q = q.Where(v => v.ViolateTypeId.ToUpper() == vt);
            }
            if (!string.IsNullOrWhiteSpace(smName))
            {
                var nkw = $"%{LikeEsc(smName.Trim().ToUpperInvariant())}%";
                q = q.Where(v => v.SalesManName != null && EF.Functions.Like(v.SalesManName.ToUpper(), nkw, "\\"));
            }
            if (!string.IsNullOrWhiteSpace(identityCardNo))
            {
                var ikw = $"%{LikeEsc(identityCardNo.Trim().ToUpperInvariant())}%";
                q = q.Where(v => v.IdentityCardNo != null && EF.Functions.Like(v.IdentityCardNo.ToUpper(), ikw, "\\"));
            }
            if (!string.IsNullOrWhiteSpace(smPhoneNo))
            {
                var pkw = $"%{LikeEsc(smPhoneNo.Trim().ToUpperInvariant())}%";
                q = q.Where(v => v.PhoneNo != null && EF.Functions.Like(v.PhoneNo.ToUpper(), pkw, "\\"));
            }
            if (endDateFrom.HasValue) q = q.Where(v => v.ViolateDateEnd >= endDateFrom.Value.Date);
            if (endDateTo.HasValue) q = q.Where(v => v.ViolateDateEnd <= endDateTo.Value.Date.AddDays(1).AddTicks(-1));
            if (!string.IsNullOrWhiteSpace(smHyundaiCode))
            {
                var hkw = $"%{LikeEsc(smHyundaiCode.Trim().ToUpperInvariant())}%";
                var smCodes = db.SalesMen.Where(s => s.OrgId == t.OrgId && s.SMHyundaiCode != null && EF.Functions.Like(s.SMHyundaiCode.ToUpper(), hkw, "\\"))
                    .Select(s => s.SalesManCode.ToUpper());
                q = q.Where(v => smCodes.Contains(v.SalesManCode.ToUpper()));
            }

            var list = await q.OrderByDescending(v => v.Id).AsNoTracking().ToListAsync();
            var smMap = (await db.SalesMen.Where(s => s.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(s => s.SalesManCode, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
            var violateTypes = (await db.MstViolateTypes.Where(vt => vt.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(vt => vt.ViolateTypeId, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First().ViolateTypeName, StringComparer.OrdinalIgnoreCase);

            var items = list.Select((v, idx) =>
            {
                smMap.TryGetValue(v.SalesManCode, out var sm);
                return new
                {
                    index = idx + 1,
                    v.Id,
                    v.SalesManCode,
                    smHyundaiCode = sm?.SMHyundaiCode ?? "",
                    salesManName = v.SalesManName ?? sm?.SalesManName ?? "",
                    v.DealerCode,
                    smDateOfBirth = v.SmDateOfBirth ?? sm?.DateOfBirth?.ToString("yyyy-MM-dd") ?? "",
                    identityCardNo = v.IdentityCardNo ?? sm?.IdentityCardNo ?? "",
                    phoneNo = v.PhoneNo ?? sm?.Phone ?? "",
                    smType = v.SMType ?? sm?.SalesType ?? "",
                    smStatus = sm?.SMStatus ?? "",
                    v.ViolateTypeId,
                    violateTypeName = violateTypes.GetValueOrDefault(v.ViolateTypeId, v.ViolateTypeId),
                    v.ViolateNumber,
                    v.ViolateDateStart,
                    v.ViolateDateEnd,
                    v.Remark,
                    updateBy = v.LogLUBy ?? "",
                    updateDTime = v.LogLUDateTime ?? v.CreatedAt
                };
            }).ToList();

            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();

        app.MapPost("/api/sales/salesman-violate-htc/create", async (
            SalesManViolateCreateDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            if (await CheckHTCDirectAsync(user, db, t.OrgId) is { } denied) return denied;
            var smCode = (dto.SalesManCode ?? "").Trim().ToUpperInvariant();
            var dealerCode = (dto.DealerCode ?? "").Trim().ToUpperInvariant();
            var vType = (dto.ViolateTypeId ?? "").Trim().ToUpperInvariant();

            var dlr = await db.Dealers.FirstOrDefaultAsync(d => d.OrgId == t.OrgId && d.DealerCode.ToUpper() == dealerCode && d.FlagActive == "1");
            if (dlr == null)
                return Err("ErrHTC.CommonAppData_MstDealerNotFound", $"Đại lý '{dealerCode}' không tồn tại hoặc đã ngừng hoạt động.");

            var sm = await db.SalesMen.FirstOrDefaultAsync(s => s.OrgId == t.OrgId && s.SalesManCode.ToUpper() == smCode && s.Status == "1");
            if (sm == null)
                return Err("ErrHTC.HR_SalesManViolate_Create_SaleManNotExist", $"Không tìm thấy NVBH đang hoạt động '{smCode}'.", 404);
            if (!string.Equals(sm.DealerCode ?? "", dealerCode, StringComparison.OrdinalIgnoreCase))
                return Err("ErrHTC.HR_SalesManViolate_Create_DealerCodeIsNotOfSaleMan", $"NVBH '{smCode}' không thuộc đại lý '{dealerCode}'.");
            if (vType != "TT" && vType != "VV" && !await db.MstViolateTypes.AnyAsync(vt => vt.OrgId == t.OrgId && vt.ViolateTypeId.ToUpper() == vType))
                return Err("ErrHTC.HR_SalesManViolate_Create_ViolateTypeNotExist", $"Loại vi phạm '{vType}' không tồn tại.");
            if (!dto.ViolateDateStart.HasValue)
                return Err("ErrHTC.HR_SalesManViolate_Create_ViolateDateStartInvalid", "Chưa nhập ngày bắt đầu chế tài.");
            if (vType == "TT")
            {
                if (!dto.ViolateDateEnd.HasValue || dto.ViolateDateEnd.Value.Date <= DateTime.Today || dto.ViolateDateEnd.Value.Date < dto.ViolateDateStart.Value.Date)
                    return Err("ErrHTC.HR_SalesManViolate_Create_ViolateDateStartAndDateEndInvalid", "Vi phạm tạm thời (TT) bắt buộc Ngày kết thúc > Hôm nay và >= Ngày bắt đầu.");
            }
            if (await db.SalesManViolates.AnyAsync(v => v.OrgId == t.OrgId && v.SalesManCode.ToUpper() == smCode && v.ViolateTypeId == "VV"))
                return Err("ErrHTC.HR_SalesManViolate_Create_SaleManVVExist", $"NVBH '{smCode}' đã có chế tài vĩnh viễn (VV).");

            var allForSm = await db.SalesManViolates.Where(v => v.OrgId == t.OrgId && v.SalesManCode.ToUpper() == smCode).AsNoTracking().ToListAsync();
            var maxPrev = allForSm.OrderByDescending(x => x.ViolateNumber).FirstOrDefault();
            if (maxPrev != null && maxPrev.ViolateDateEnd.HasValue && dto.ViolateDateStart.Value.Date <= maxPrev.ViolateDateEnd.Value.Date)
                return Err("ErrHTC.HR_SalesManViolate_Create_ViolateDateStartInvalid", $"Ngày bắt đầu vi phạm phải > ngày kết thúc lần trước ({maxPrev.ViolateDateEnd:yyyy-MM-dd}).");

            var nextNum = allForSm.Count == 0 ? 1 : allForSm.Max(v => v.ViolateNumber) + 1;

            var who = CurrentUser(user);
            var now = DateTime.Now;
            var entity = new SalesManViolate
            {
                OrgId = t.OrgId,
                SalesManCode = sm.SalesManCode,
                SalesManName = sm.SalesManName,
                DealerCode = sm.DealerCode ?? dealerCode,
                ViolateTypeId = vType,
                ViolateNumber = nextNum,
                ViolateDateStart = dto.ViolateDateStart.Value.Date,
                ViolateDateEnd = vType == "VV" ? null : dto.ViolateDateEnd?.Date,
                IdentityCardNo = sm.IdentityCardNo,
                PhoneNo = sm.Phone,
                SMType = sm.SalesType,
                SmDateOfBirth = sm.DateOfBirth?.ToString("yyyy-MM-dd"),
                Remark = dto.Remark?.Trim(),
                CreatedAt = now,
                LogLUDateTime = now,
                LogLUBy = who
            };
            db.SalesManViolates.Add(entity);
            await db.SaveChangesAsync();
            return Results.Ok(new { entity.Id, entity.SalesManCode, entity.ViolateTypeId, entity.ViolateNumber, entity.ViolateDateStart, entity.ViolateDateEnd });
        }).RequireAuthorization();

        app.MapPost("/api/sales/salesman-violate-htc/update", async (
            SalesManViolateUpdateDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            if (await CheckHTCDirectAsync(user, db, t.OrgId) is { } denied) return denied;
            var rows = dto.Items ?? new List<SalesManViolateUpdateItemDto>();
            if (rows.Count == 0)
                return Err("ErrHTC.HR_SalesManViolate_Update", "Không có dữ liệu vi phạm nào thay đổi.");

            var who = CurrentUser(user);
            var now = DateTime.Now;
            var updated = new List<string>();

            return await RunInTxAsync(db, async () =>
            {
                foreach (var r in rows)
                {
                    var smCode = (r.SalesManCode ?? "").Trim().ToUpperInvariant();
                    var v = await db.SalesManViolates.FirstOrDefaultAsync(x => x.OrgId == t.OrgId
                        && x.SalesManCode.ToUpper() == smCode && x.ViolateNumber == r.ViolateNumber);
                    if (v == null)
                        return Err("ErrHTC.HR_SalesManViolate_Update_SalesManViolateNotExist", $"Không tìm thấy vi phạm '{smCode}' lần {r.ViolateNumber}.", 404);

                    var allForSm = await db.SalesManViolates.Where(x => x.OrgId == t.OrgId && x.SalesManCode.ToUpper() == smCode).AsNoTracking().ToListAsync();
                    var maxNum = allForSm.Max(x => x.ViolateNumber);
                    if (maxNum != r.ViolateNumber)
                        return Err("ErrHTC.HR_SalesManViolate_Update_ViolateUpdateInvalid", $"Chỉ được sửa vi phạm lần lớn nhất ({maxNum}) của NVBH '{smCode}'.");

                    if (string.Equals(v.ViolateTypeId, "VV", StringComparison.OrdinalIgnoreCase))
                    {
                        var maxPrev = allForSm.Where(x => x.ViolateNumber < v.ViolateNumber).OrderByDescending(x => x.ViolateNumber).FirstOrDefault();
                        if (maxPrev != null && r.ViolateDateStart.HasValue && maxPrev.ViolateDateEnd.HasValue && r.ViolateDateStart.Value.Date <= maxPrev.ViolateDateEnd.Value.Date)
                            return Err("ErrHTC.HR_SalesManViolate_Update_ViolateDateStartVVInvalid", "Ngày bắt đầu vĩnh viễn phải sau ngày kết thúc vi phạm tạm thời trước đó.");
                        v.ViolateDateEnd = null;
                    }
                    else
                    {
                        if (r.ViolateDateEnd.HasValue && r.ViolateDateEnd.Value.Date <= DateTime.Today)
                            return Err("ErrHTC.HR_SalesManViolate_Update_ViolateDateStartAndDateEndInvalid", "Ngày kết thúc phải > ngày hiện tại.");
                        var effStart = r.ViolateDateStart ?? v.ViolateDateStart;
                        var effEnd = r.ViolateDateEnd ?? v.ViolateDateEnd;
                        if (effStart.HasValue && effEnd.HasValue && effEnd.Value.Date < effStart.Value.Date)
                            return Err("ErrHTC.HR_SalesManViolate_Update_ViolateDateStartAndDateEndInvalid", "Ngày kết thúc phải >= Ngày bắt đầu.");
                        if (r.ViolateDateEnd.HasValue) v.ViolateDateEnd = r.ViolateDateEnd.Value.Date;
                    }
                    if (r.ViolateDateStart.HasValue) v.ViolateDateStart = r.ViolateDateStart.Value.Date;
                    if (r.Remark != null) v.Remark = r.Remark.Trim();
                    v.LogLUDateTime = now;
                    v.LogLUBy = who;
                    updated.Add($"{v.SalesManCode}#{v.ViolateNumber}");
                }
                await db.SaveChangesAsync();
                return Results.Ok(new { count = updated.Count, updated });
            });
        }).RequireAuthorization();

        return app;
    }
}

public record SalesCoDeleteDto(List<string>? ContractNos);
public record SalesNewPiLineDto(string? LCTemp, string? SpecCode, string? ModelCode, string? ColorCode, string? WorkOrderNo, string? PortCode, string? PlantCode, decimal Quantity);
public record SalesNewPiDto(string? RefNo, string? OrderMonth, string? ProductionMonth, string? ExpectedMonth, string? FlagAutoPL = "1", List<SalesNewPiLineDto>? Lines = null);
public record SalesOrderFlagDoneItemDto(string? SoCode, string? FlagPmtDelayDone);
public record SalesOrderFlagDoneDto(List<SalesOrderFlagDoneItemDto>? Items);
public record SalesOrderApproveLineDto(long? Id = null, string? SpecCode = null, string? ModelCode = null, string? ColorCode = null, int? ApprovedQuantity = null, DateTime? ApprovedDate = null, decimal? UnitPriceInit = null, string? Remark = null);
public record SalesOrderDecisionDto(string? SPCode = null, string? Remark = null, string? FlagUnapprove = "0", DateTime? ProductionMonth = null, DateTime? ExpectedMonth = null, List<SalesOrderApproveLineDto>? Lines = null);
public record SalesCreateLcDto(string? LCNo, string? ContractNo, string? BankName);
public record SalesLcDeleteDto(List<string>? LCNos);
public record SalesPlDeleteDto(List<string>? PLNos);
public record SalesPlUpdateDateItemDto(string? PLNo, DateTime? ShippingDateStart = null, DateTime? ShippingDateEnd = null, DateTime? ShippingDateEndExpected = null);
public record SalesPlUpdateDatesDto(bool UpdateExpectedOnly = false, List<SalesPlUpdateDateItemDto>? Items = null);
public record SalesPlVinRepairItemDto(string? VIN, string? FlagRepair, string? RepairRemark = null);
public record SalesPlVinRepairDto(List<SalesPlVinRepairItemDto>? Items);
public record SalesDcUpdateReceiptItemDto(string? DealerContractNo, DateTime? ReceiptContractDate);
public record SalesDcUpdateReceiptDto(List<SalesDcUpdateReceiptItemDto>? Items);
public record SalesDcDecisionDto(string? Remark = null, string? DealerContractNoUser = null, DateTime? ContractDate = null, string? FlagUnapprove = "0", string? Action = null);
public record SalesPolicyFlagValidItemDto(string? SPSRCode, string? FlagMstValid);
public record SalesPolicyFlagValidDto(List<SalesPolicyFlagValidItemDto>? Items);
public record SalesPolicyDeleteDto(List<string>? SPSRCodes);
public record SalesDoUpdateDetailItemDto(string? DoNo, string? CarId, DateTime? DeliveryStartDate = null, DateTime? DeliveryOutDate = null, DateTime? DeliveryExpectDate = null, string? DeliveryRemark = null);
public record SalesDoUpdateDetailsDto(List<SalesDoUpdateDetailItemDto>? Items);
public record SalesDoConfirmDetailItemDto(string? DoNo, string? CarId, DateTime? DeliveryEndDate, string? ConfirmRemark = null);
public record SalesDoConfirmDetailsDto(List<SalesDoConfirmDetailItemDto>? Items);
public record SalesDoDeleteDetailsDto(List<string>? CarIds);
public record SalesDoatConditionModelDto(string? ModelCode, string? PmtMethodNo = null, decimal DutyCompletePercentFrom = 0, decimal DutyCompletePercentTo = 100);
public record SalesDoatConditionAddDto(string? DOATConditionCode, DateTime EffDateStart, DateTime EffDateEnd, string? FlagActive = "1", string? FlagLXX = "1", string? FlagLDC = "1", string? FlagYCDT = "1", string? FlagMapVIN = "1", string? FlagDealerActive = "1", string? FlagQCEndDate = "0", string? FlagTaxPaymentDate = "0", string? FlagPtmCoc = "0", decimal PtmCocFrom = 0, decimal PtmCocTo = 100, string? FlagDutyComplete = "0", decimal DutyCompleteFrom = 0, decimal DutyCompleteTo = 100, List<SalesDoatConditionModelDto>? Models = null);
public record SalesNewDocReqDealerCarDto(string? CarId, string? VIN = null, string? DealerCodeInvoice = null, string? Remark = null);
public record SalesNewDocReqDealerDto(string? DRListCode, string? DealerCode, string? TypeCRR = "DEALER", string? ReceivedPerson = null, string? ReceivedAddress = null, string? LetterRepresentationNo = null, DateTime? LetterRepresentationDate = null, int? LoanSupportDay = null, List<SalesNewDocReqDealerCarDto>? Cars = null);
public record SalesDocReqVinsDto(List<string>? CarIds, string? Remark = null);
public record SalesDocReqTcgApproveDto(List<string>? Vins);
public record SalesHtcDlvInputFeeDto(string? FlagFeeOrPer, decimal? TFValReal = null, decimal? TPValReal = null, string? TFRemark = null);
public record SalesCarCancelSpecialDto(List<string>? CarIds, string? Remark = null);
public record SalesManViolateCreateDto(string? SalesManCode, string? DealerCode, string? ViolateTypeId, DateTime? ViolateDateStart, DateTime? ViolateDateEnd = null, string? Remark = null);
public record SalesManViolateUpdateItemDto(string? SalesManCode, int ViolateNumber, DateTime? ViolateDateStart = null, DateTime? ViolateDateEnd = null, string? Remark = null);
public record SalesManViolateUpdateDto(List<SalesManViolateUpdateItemDto>? Items);

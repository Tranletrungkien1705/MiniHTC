using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using MiniHTC.Data;
using MiniHTC.Models;

namespace MiniHTC.Services;

/// <summary>
/// Endpoints Wave 2 cho Module Warehouse (10 màn hình canonical từ 2010.HTC).
/// Tách hoàn toàn khỏi Program.cs — chỉ được gọi từ WarehouseModuleEndpoints.MapWarehouseModuleEndpoints.
/// Dùng chung AppDbContext (SQLite + PostgreSQL) và mã lỗi chuẩn ErrHTC.*.
/// </summary>
public static class WarehouseWave2Endpoints
{
    private static readonly HashSet<string> ValidAutoMapSteps = new(StringComparer.OrdinalIgnoreCase)
    {
        "QuotaMain", "ForSONGMain", "ForNewSpecMain", "ForNewDealerMain", "Main", "SpecialMain",
        "QuotaRemain1", "ForSONGRemain1", "ForNewSpecRemain1", "ForNewDealerRemain1", "Remain1", "SpecialRemain1",
        "QuotaRemain2", "ForSONGRemain2", "ForNewSpecRemain2", "ForNewDealerRemain2", "Remain2", "SpecialRemain2",
        "SONGFirst", "BO", "BOSave"
    };

    public static void MapWarehouseWave2Endpoints(this WebApplication app)
    {
        var g = app.MapGroup("/api/wh").RequireAuthorization();

        // ===== 1. Báo cáo định mức tồn tối thiểu (port 1:1 FrmSt_MinInvBalance_ViewRpt.cs — St_MinInvBalance_Get / St_MinInvBalanceBySpec) =====
        g.MapGet("/st-mininvbalance/view-rpt", async (AppDbContext db, ITenantContext t, string? dealerCode, string? modelCode) =>
        {
            var dlFilter = (dealerCode ?? "").Trim().ToUpperInvariant();
            var mdlFilter = (modelCode ?? "").Trim().ToUpperInvariant();

            // Lọc trước .Take(500) + mở dòng theo từng Mst_Dealer FlagActive='1' khi FlagAllDealer='1' (0.01.Master.cs:10878-10894)
            var activeHeaders = await db.MinInvBalances
                .Where(x => x.OrgId == t.OrgId && x.FlagActive == "1")
                .OrderBy(x => x.StMinInvNo)
                .AsNoTracking().ToListAsync();

            var activeDealers = await db.Dealers
                .Where(d => d.OrgId == t.OrgId && d.FlagActive == "1")
                .OrderBy(d => d.DealerCode)
                .Select(d => d.DealerCode)
                .ToListAsync();
            var activeDealerSet = activeDealers.ToHashSet(StringComparer.OrdinalIgnoreCase);

            var nos = activeHeaders.Select(h => h.StMinInvNo).Where(n => !string.IsNullOrWhiteSpace(n)).ToList();

            var specRows = (await db.StMinInvBalanceSpecs
                    .Where(x => x.OrgId == t.OrgId && nos.Contains(x.StMinInvNo))
                    .AsNoTracking().ToListAsync())
                .GroupBy(x => x.StMinInvNo, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(grp => grp.Key, grp => grp.Select(s => s.SpecCode).Distinct(StringComparer.OrdinalIgnoreCase).ToList(), StringComparer.OrdinalIgnoreCase);

            var dealerRows = (await db.StMinInvBalanceDealers
                    .Where(x => x.OrgId == t.OrgId && nos.Contains(x.StMinInvNo))
                    .AsNoTracking().ToListAsync())
                .GroupBy(x => x.StMinInvNo, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(grp => grp.Key, grp => grp.Select(d => d.DealerCode).Distinct(StringComparer.OrdinalIgnoreCase).ToList(), StringComparer.OrdinalIgnoreCase);

            var specDict = (await db.CarSpecs.Where(s => s.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(s => s.SpecCode, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(grp => grp.Key, grp => grp.First(), StringComparer.OrdinalIgnoreCase);

            var rows = new List<object>();
            int idx = 0;
            foreach (var h in activeHeaders)
            {
                List<string> effectiveDealers;
                if (h.FlagAllDealer == "1")
                {
                    effectiveDealers = activeDealers;
                }
                else
                {
                    effectiveDealers = dealerRows.TryGetValue(h.StMinInvNo, out var dlFound) && dlFound.Count > 0
                        ? dlFound
                        : (h.DealerList ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
                }

                if (dlFilter.Length > 0)
                {
                    if (h.FlagAllDealer == "1" ? !activeDealerSet.Contains(dlFilter) : !effectiveDealers.Any(x => string.Equals(x, dlFilter, StringComparison.OrdinalIgnoreCase)))
                        continue;
                }

                var listDealerText = dlFilter.Length > 0
                    ? dlFilter
                    : string.Join(", ", effectiveDealers);

                var sList = specRows.TryGetValue(h.StMinInvNo, out var spFound) && spFound.Count > 0
                    ? spFound
                    : (h.SpecMix ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();

                var matchedAny = false;
                foreach (var sc in sList)
                {
                    specDict.TryGetValue(sc, out var sp);
                    var mdl = sp?.ModelCode ?? "";
                    if (mdlFilter.Length > 0 && !string.Equals(mdl, mdlFilter, StringComparison.OrdinalIgnoreCase))
                        continue;

                    if (!matchedAny) { idx++; matchedAny = true; }
                    rows.Add(new
                    {
                        index = idx,
                        stMinInvNo = h.StMinInvNo,
                        modelCode = mdl,
                        specCode = sc,
                        specDescription = sp?.SpecDesc ?? sc,
                        totalQty = h.TotalQty,
                        listDealer = listDealerText,
                        dealerCount = effectiveDealers.Count,
                        flagAllDealer = h.FlagAllDealer,
                        remark = h.Remark
                    });
                    if (rows.Count >= 500) break;
                }
                if (rows.Count >= 500) break;
            }

            return Results.Ok(new { count = rows.Count, items = rows });
        });

        // ===== 2. Quản lý & báo cáo tồn kho tối thiểu (port 1:1 FrmReportMinInventory.cs — Mst_MinInventory_Get/CreateMulti/Update/Delete) =====
        g.MapGet("/mst-min-inventory/lookups", async (AppDbContext db, ITenantContext t) =>
        {
            var models = await db.CarModelStds
                .Where(m => m.OrgId == t.OrgId && m.FlagActive == "1")
                .OrderBy(m => m.ModelCode)
                .Select(m => new { m.ModelCode, m.ModelName })
                .ToListAsync();
            var specs = await db.CarSpecs
                .Where(s => s.OrgId == t.OrgId && s.FlagActive == "1")
                .OrderBy(s => s.ModelCode).ThenBy(s => s.SpecCode)
                .Select(s => new { s.SpecCode, s.SpecDesc, s.ModelCode })
                .ToListAsync();
            return Results.Ok(new { models, specs });
        });

        g.MapGet("/mst-min-inventory", async (AppDbContext db, ITenantContext t, string? modelCode, string? specCode, string? flagActive) =>
        {
            var q = db.MstMinInventories.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(modelCode))
            {
                var m = modelCode.Trim().ToUpperInvariant();
                q = q.Where(x => x.ModelCode == m);
            }
            if (!string.IsNullOrWhiteSpace(specCode))
            {
                var s = specCode.Trim().ToUpperInvariant();
                q = q.Where(x => x.SpecCode == s);
            }
            if (!string.IsNullOrWhiteSpace(flagActive))
            {
                var fa = flagActive.Trim();
                q = q.Where(x => x.FlagActive == fa);
            }

            var list = await q.OrderBy(x => x.ModelCode).ThenBy(x => x.SpecCode).Take(500).AsNoTracking().ToListAsync();
            var modelNames = (await db.CarModelStds.Where(m => m.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(m => m.ModelCode, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(grp => grp.Key, grp => grp.First().ModelName ?? "", StringComparer.OrdinalIgnoreCase);
            var specDescs = (await db.CarSpecs.Where(s => s.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(s => $"{(s.ModelCode ?? "").ToUpperInvariant()}|{s.SpecCode.ToUpperInvariant()}")
                .ToDictionary(grp => grp.Key, grp => grp.First().SpecDesc ?? "");

            var items = list.Select((x, i) =>
            {
                modelNames.TryGetValue(x.ModelCode ?? "", out var mName);
                specDescs.TryGetValue($"{(x.ModelCode ?? "").ToUpperInvariant()}|{x.SpecCode.ToUpperInvariant()}", out var sDesc);
                return new
                {
                    index = i + 1,
                    x.Id,
                    x.ModelCode,
                    modelName = mName ?? "",
                    x.SpecCode,
                    specDescription = sDesc ?? "",
                    x.QtyInv,
                    x.FlagActive,
                    x.CreatedDate,
                    x.CreatedBy,
                    x.LogLUDateTime,
                    x.LogLUBy
                };
            }).ToList();

            return Results.Ok(new { count = items.Count, items });
        });

        g.MapPost("/mst-min-inventory/create-multi", async (WhMstMinInvCreateMultiDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            var rows = dto.Items ?? new List<WhMstMinInvItemDto>();
            if (rows.Count == 0)
                return Results.BadRequest(new { error = "Danh sách tồn kho tối thiểu trống.", code = "ErrHTC.Mst_MinInventory_CreateMulti_TableBlank" });

            var models = (await db.CarModelStds.Where(m => m.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(m => m.ModelCode, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(grp => grp.Key, grp => grp.First(), StringComparer.OrdinalIgnoreCase);
            var specs = (await db.CarSpecs.Where(s => s.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(s => $"{(s.ModelCode ?? "").ToUpperInvariant()}|{s.SpecCode.ToUpperInvariant()}")
                .ToDictionary(grp => grp.Key, grp => grp.First());

            var actor = GetActor(user);
            var now = DateTime.Now;
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            await using var tx = await db.Database.BeginTransactionAsync();
            try
            {
                var added = new List<object>();
                foreach (var row in rows)
                {
                    var modelCode = (row.ModelCode ?? "").Trim().ToUpperInvariant();
                    var specCode = (row.SpecCode ?? "").Trim().ToUpperInvariant();
                    if (modelCode.Length == 0)
                        return Results.BadRequest(new { error = "ModelCode không được để trống.", code = "ErrHTC.Mst_MinInventory_CreateMulti_InvalidModelCode" });
                    if (specCode.Length == 0)
                        return Results.BadRequest(new { error = "SpecCode không được để trống.", code = "ErrHTC.Mst_MinInventory_CreateMulti_InvalidSpecCode" });
                    if (row.QtyInv is null || row.QtyInv < 0 || row.QtyInv != Math.Floor(row.QtyInv.Value))
                        return Results.BadRequest(new { error = "Số lượng tồn tối thiểu phải là số nguyên >= 0.", code = "ErrHTC.Mst_MinInventory_CreateMulti_InvalidQtyInv" });

                    if (!models.TryGetValue(modelCode, out var mdl))
                        return Results.BadRequest(new { error = $"Không tìm thấy Model '{modelCode}'.", code = "ErrHTC.CommonAppData_MstCarModelNotFound", modelCode });
                    if (mdl.FlagActive != "1")
                        return Results.BadRequest(new { error = $"Model '{modelCode}' không hoạt động.", code = "ErrHTC.CommonAppData_InvalidFlagActiveMstCarModelNotMatch", modelCode });

                    if (!specs.TryGetValue($"{modelCode}|{specCode}", out var sp) && !specs.TryGetValue($"|{specCode}", out sp))
                        return Results.BadRequest(new { error = $"Không tìm thấy Spec '{specCode}' cho Model '{modelCode}'.", code = "ErrHTC.CommonAppData_MstCarSpecNotFound", modelCode, specCode });
                    if (sp.FlagActive != "1")
                        return Results.BadRequest(new { error = $"Spec '{specCode}' không hoạt động.", code = "ErrHTC.CommonAppData_InvalidFlagActiveMstCarSpecNotMatch", specCode });

                    var key = $"{modelCode}|{specCode}";
                    if (!seen.Add(key) || await db.MstMinInventories.AnyAsync(x => x.OrgId == t.OrgId && x.ModelCode == modelCode && x.SpecCode == specCode))
                        return Results.BadRequest(new { error = $"Định mức ({modelCode}, {specCode}) đã tồn tại.", code = "ErrHTC.CommonAppData_MstMinInventoryExist", modelCode, specCode });

                    var fa = string.IsNullOrWhiteSpace(row.FlagActive) ? "1" : (row.FlagActive.Trim() == "0" ? "0" : "1");
                    var ent = new MstMinInventory
                    {
                        OrgId = t.OrgId,
                        ModelCode = modelCode,
                        SpecCode = specCode,
                        QtyInv = row.QtyInv.Value,
                        FlagActive = fa,
                        CreatedDate = now,
                        CreatedBy = actor,
                        LogLUDateTime = now,
                        LogLUBy = actor
                    };
                    db.MstMinInventories.Add(ent);
                    added.Add(new { ent.ModelCode, ent.SpecCode, ent.QtyInv, ent.FlagActive });
                }

                await db.SaveChangesAsync();
                await tx.CommitAsync();
                return Results.Ok(new { count = added.Count, items = added });
            }
            catch
            {
                await tx.RollbackAsync();
                throw;
            }
        });

        g.MapPut("/mst-min-inventory", async (WhMstMinInvUpdateDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            var modelCode = (dto.ModelCode ?? "").Trim().ToUpperInvariant();
            var specCode = (dto.SpecCode ?? "").Trim().ToUpperInvariant();
            var ent = await db.MstMinInventories.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.ModelCode == modelCode && x.SpecCode == specCode);
            if (ent is null)
                return Results.NotFound(new { error = $"Không tìm thấy định mức ({modelCode}, {specCode}).", code = "ErrHTC.CommonAppData_MstMinInventoryNotFound", modelCode, specCode });

            if (dto.QtyInv is not null)
            {
                if (dto.QtyInv < 0 || dto.QtyInv != Math.Floor(dto.QtyInv.Value))
                    return Results.BadRequest(new { error = "Số lượng tồn tối thiểu phải là số nguyên >= 0.", code = "ErrHTC.Mst_MinInventory_CreateMulti_InvalidQtyInv" });
                ent.QtyInv = dto.QtyInv.Value;
            }
            if (dto.FlagActive is not null)
            {
                var fa = dto.FlagActive.Trim();
                if (fa != "0" && fa != "1")
                    return Results.BadRequest(new { error = "FlagActive chỉ nhận '0' hoặc '1'.", code = "ErrHTC.Mst_MinInventory_Update" });
                ent.FlagActive = fa;
            }

            ent.LogLUDateTime = DateTime.Now;
            ent.LogLUBy = GetActor(user);
            await db.SaveChangesAsync();

            return Results.Ok(new { ent.ModelCode, ent.SpecCode, ent.QtyInv, ent.FlagActive, ent.CreatedDate, ent.CreatedBy, ent.LogLUDateTime, ent.LogLUBy });
        });

        g.MapDelete("/mst-min-inventory/{modelCode}/{specCode}", async (string modelCode, string specCode, AppDbContext db, ITenantContext t) =>
        {
            var m = modelCode.Trim().ToUpperInvariant();
            var s = specCode.Trim().ToUpperInvariant();
            var ent = await db.MstMinInventories.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.ModelCode == m && x.SpecCode == s);
            if (ent is null)
                return Results.NotFound(new { error = $"Không tìm thấy định mức ({m}, {s}).", code = "ErrHTC.CommonAppData_MstMinInventoryNotFound", modelCode = m, specCode = s });
            if (ent.FlagActive != "1")
                return Results.BadRequest(new { error = $"Định mức ({m}, {s}) đã ngưng hoạt động (FlagActive != '1').", code = "ErrHTC.CommonAppData_InvalidFlagActiveMstMinInventoryNotMatch", modelCode = m, specCode = s });

            db.MstMinInventories.Remove(ent);
            await db.SaveChangesAsync();
            return Results.Ok(new { deleted = true, modelCode = m, specCode = s });
        });

        // ===== 3. Chạy job Map VIN tự động (port 1:1 FrmMapVINTuDong.cs — DMS40_Auto_MapVIN_* & Auto_MapVIN_BO_Save) =====
        g.MapGet("/mapvin-tudong/status", async (AppDbContext db, ITenantContext t) =>
        {
            var supplyFlags = await db.MapVinSupplyDistSums
                .Where(x => x.OrgId == t.OrgId)
                .OrderBy(x => x.SPDBSCode)
                .Select(x => new { x.SPDBSCode, x.SPDBSName, x.FlagActive })
                .ToListAsync();

            var anyInactive = supplyFlags.Count > 0 && supplyFlags.Any(x => x.FlagActive == "0");
            var running = await db.AutoMapVins
                .Where(x => x.OrgId == t.OrgId && x.ProcessDTime == null)
                .OrderByDescending(x => x.ATMVNo)
                .Select(x => new { x.ATMVNo, x.ATMVType, x.CreatedAt, x.CreatedBy })
                .FirstOrDefaultAsync();

            var latest = await db.AutoMapVins
                .Where(x => x.OrgId == t.OrgId)
                .OrderByDescending(x => x.Id)
                .Take(20)
                .Select(x => new { x.ATMVNo, x.ATMVType, x.ProcessDTime, x.CreatedAt, x.CreatedBy })
                .ToListAsync();

            var suggestedNo = running?.ATMVNo ?? ("ATMV" + DateTime.Now.ToString("yyMMddHHmmss"));
            return Results.Ok(new
            {
                suggestedATMVNo = suggestedNo,
                remainJobsEnabled = !anyInactive,
                supplyDistSums = supplyFlags,
                running,
                recentRuns = latest
            });
        });

        g.MapPost("/mapvin-tudong/run-step", async (WhAutoMapStepDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            var step = (dto.Step ?? "").Trim();
            if (!ValidAutoMapSteps.Contains(step))
                return Results.BadRequest(new { error = $"Bước chạy '{step}' không hợp lệ.", code = "ErrHTC.DMS40_Auto_MapVIN" });

            var atmvNo = (dto.ATMVNo ?? "").Trim().ToUpperInvariant();
            if (atmvNo.Length == 0)
                return Results.BadRequest(new { error = "Số Map VIN (ATMVNo) trống.", code = "ErrHTC.DMS40_Auto_MapVIN_InvalidATMVNo" });

            // Guard 1:1 FrmMapVINTuDong.InitControl: các bước vét Remain1/Remain2 bị khóa nếu bất kỳ dòng Mst_MapVINSupplyDistributionSum có FlagActive = '0'
            if (step.Contains("Remain", StringComparison.OrdinalIgnoreCase))
            {
                var supplyFlags = await db.MapVinSupplyDistSums.Where(x => x.OrgId == t.OrgId).AsNoTracking().ToListAsync();
                if (supplyFlags.Count > 0 && supplyFlags.Any(x => x.FlagActive == "0"))
                    return Results.BadRequest(new
                    {
                        error = "Tồn tại kỳ phân phối nguồn cung chưa kích hoạt (Mst_MapVINSupplyDistributionSum.FlagActive = '0') để chạy job vét.",
                        code = "ErrHTC.DMS40_Auto_MapVIN_ProcessX_Demand1_InvalidSupplyDistributionSumNotFound"
                    });
            }

            // Guard khóa loại trừ ProcessDTime is null (0.20.MapVIN.2024.cs:128)
            var running = await db.AutoMapVins
                .Where(a => a.OrgId == t.OrgId && a.ProcessDTime == null)
                .OrderByDescending(a => a.ATMVNo)
                .FirstOrDefaultAsync();
            if (running is not null)
                return Results.BadRequest(new
                {
                    error = $"Đang có lượt chạy '{running.ATMVNo}' chưa hoàn tất (ProcessDTime is null).",
                    code = "ErrHTC.DMS40_Auto_MapVIN_InvalidOtherProcessing",
                    runningATMVNo = running.ATMVNo,
                    runningATMVType = running.ATMVType
                });

            var actor = GetActor(user);
            var now = DateTime.Now;
            int mappedCount = 0;
            int quotaProcessed = 0;
            var mappedPairs = new List<object>();

            await using var tx = await db.Database.BeginTransactionAsync();
            try
            {
                var allVins = await db.CarVinMasters
                    .Where(x => x.OrgId == t.OrgId && (x.FlagActive ?? "1") == "1")
                    .OrderBy(x => x.MapVINRanking ?? "999999")
                    .ThenBy(x => x.Id)
                    .ToListAsync();

                var usedVins = allVins
                    .Where(x => !string.IsNullOrWhiteSpace(x.MappedVin))
                    .Select(x => x.MappedVin!)
                    .ToHashSet(StringComparer.OrdinalIgnoreCase);

                var unmappedCars = allVins
                    .Where(c => string.IsNullOrWhiteSpace(c.MappedVin)
                        && (c.VINFreeStatus ?? "1") == "1"
                        && (c.FlagMapVIN ?? "1") != "0"
                        && (c.FlagEarlyCancel ?? "0") != "1"
                        && (c.FlagAllowChangeVIN ?? "1") == "1")
                    .ToList();

                if (step.StartsWith("Quota", StringComparison.OrdinalIgnoreCase) || string.Equals(step, "BOSave", StringComparison.OrdinalIgnoreCase))
                {
                    // Tính nhu cầu / quota thực tế theo (DealerCode, SpecCode) từ xe chờ map và ghi vào MngQuotas
                    var existingQuotas = await db.MngQuotas.Where(q => q.OrgId == t.OrgId).ToListAsync();
                    var groups = unmappedCars
                        .Where(c => !string.IsNullOrWhiteSpace(c.DealerCode) && !string.IsNullOrWhiteSpace(c.SpecCode))
                        .GroupBy(c => new { DealerCode = c.DealerCode!.ToUpperInvariant(), SpecCode = c.SpecCode!.ToUpperInvariant() })
                        .ToList();

                    foreach (var grp in groups)
                    {
                        var mq = existingQuotas.FirstOrDefault(q =>
                            string.Equals(q.DealerCode, grp.Key.DealerCode, StringComparison.OrdinalIgnoreCase)
                            && string.Equals(q.SpecCode, grp.Key.SpecCode, StringComparison.OrdinalIgnoreCase));
                        if (mq is null)
                        {
                            mq = new MngQuota
                            {
                                OrgId = t.OrgId,
                                DealerCode = grp.Key.DealerCode,
                                SpecCode = grp.Key.SpecCode,
                                QtyQuota = grp.Count(),
                                FlagActive = "1",
                                UpdateDTime = now,
                                UpdateBy = actor,
                                LogLUDateTime = now,
                                LogLUBy = actor
                            };
                            db.MngQuotas.Add(mq);
                        }
                        else
                        {
                            mq.QtyQuota = grp.Count();
                            mq.FlagActive = "1";
                            mq.UpdateDTime = now;
                            mq.UpdateBy = actor;
                            mq.LogLUDateTime = now;
                            mq.LogLUBy = actor;
                        }
                        quotaProcessed++;
                    }
                }
                else
                {
                    // Chạy bước ghép VIN tự động thực trên Car_Car & Car_VIN theo cặp (ModelCode, SpecCode, ColorCode)
                    var freeVins = allVins
                        .Where(v => !string.IsNullOrWhiteSpace(v.VIN)
                            && (v.VINFreeStatus ?? "1") == "1"
                            && string.IsNullOrWhiteSpace(v.MappedVin)
                            && !usedVins.Contains(v.VIN))
                        .OrderBy(v => v.StoreDate ?? v.CreatedDate ?? now)
                        .ThenBy(v => v.VIN)
                        .ToList();

                    IEnumerable<CarVinMaster> targetCars = unmappedCars;
                    if (step.Contains("SONG", StringComparison.OrdinalIgnoreCase))
                        targetCars = unmappedCars.Where(c => !string.IsNullOrWhiteSpace(c.SOCode));
                    else if (string.Equals(step, "BO", StringComparison.OrdinalIgnoreCase))
                        targetCars = unmappedCars.Where(c => !string.IsNullOrWhiteSpace(c.DealerCode));

                    var quotas = await db.MngQuotas.Where(q => q.OrgId == t.OrgId && q.FlagActive == "1").ToListAsync();

                    foreach (var car in targetCars)
                    {
                        var vinRow = freeVins.FirstOrDefault(v =>
                            v.Id != car.Id
                            && string.Equals(v.ModelCode, car.ModelCode, StringComparison.OrdinalIgnoreCase)
                            && string.Equals(v.SpecCode, car.SpecCode, StringComparison.OrdinalIgnoreCase)
                            && string.Equals(v.ColorCode, car.ColorCode, StringComparison.OrdinalIgnoreCase));

                        if (vinRow is null) continue;

                        freeVins.Remove(vinRow);
                        usedVins.Add(vinRow.VIN);

                        car.MappedVin = vinRow.VIN;
                        car.VINFreeStatus = "0";
                        car.MapVINDate = now;
                        car.MapVINBy = actor;
                        car.MapVINType = step.ToUpperInvariant();
                        car.MapVINStorage = vinRow.StorageCodeCurrent;
                        car.LogLUDateTime = now;
                        car.LogLUBy = actor;

                        vinRow.VINFreeStatus = "0";
                        vinRow.FlagisHTC = "1";
                        vinRow.MapVINDate = now;
                        vinRow.MapVINBy = actor;
                        vinRow.LogLUDateTime = now;
                        vinRow.LogLUBy = actor;

                        var mq = quotas.FirstOrDefault(q =>
                            string.Equals(q.DealerCode, car.DealerCode, StringComparison.OrdinalIgnoreCase)
                            && string.Equals(q.SpecCode, car.SpecCode, StringComparison.OrdinalIgnoreCase)
                            && q.QtyQuota > 0);
                        if (mq is not null)
                        {
                            mq.QtyQuota -= 1;
                            mq.LogLUDateTime = now;
                            mq.LogLUBy = actor;
                        }

                        mappedCount++;
                        mappedPairs.Add(new
                        {
                            carId = car.CarId ?? car.VIN,
                            vin = vinRow.VIN,
                            car.ModelCode,
                            car.SpecCode,
                            car.ColorCode
                        });
                    }
                }

                var run = new AutoMapVin
                {
                    OrgId = t.OrgId,
                    ATMVNo = atmvNo,
                    ATMVType = step,
                    ProcessDTime = dto.KeepLock == true ? null : now,
                    CreatedAt = now,
                    CreatedBy = actor
                };
                db.AutoMapVins.Add(run);
                await db.SaveChangesAsync();
                await tx.CommitAsync();

                return Results.Ok(new
                {
                    atmvNo = run.ATMVNo,
                    step = run.ATMVType,
                    processDTime = run.ProcessDTime,
                    createdAt = run.CreatedAt,
                    createdBy = run.CreatedBy,
                    locked = run.ProcessDTime is null,
                    mappedCount,
                    quotaProcessed,
                    mappedPairs
                });
            }
            catch
            {
                await tx.RollbackAsync();
                db.ChangeTracker.Clear();
                throw;
            }
        });

        g.MapPost("/mapvin-tudong/complete", async (WhAutoMapStepDto dto, AppDbContext db, ITenantContext t) =>
        {
            var atmvNo = (dto.ATMVNo ?? "").Trim().ToUpperInvariant();
            if (atmvNo.Length == 0)
                return Results.BadRequest(new { error = "Số Map VIN (ATMVNo) trống.", code = "ErrHTC.DMS40_Auto_MapVIN_InvalidATMVNo" });

            var run = await db.AutoMapVins
                .Where(a => a.OrgId == t.OrgId && a.ATMVNo == atmvNo && a.ProcessDTime == null)
                .OrderByDescending(a => a.Id)
                .FirstOrDefaultAsync();
            if (run is null)
                return Results.NotFound(new { error = $"Không tìm thấy lượt chạy đang mở '{atmvNo}'.", code = "ErrHTC.DMS40_Auto_MapVIN_InvalidATMVNo" });

            run.ProcessDTime = DateTime.Now;
            await db.SaveChangesAsync();
            return Results.Ok(new { run.ATMVNo, run.ATMVType, run.ProcessDTime });
        });

        // ===== 4. Map VIN thủ công (port 1:1 FrmVinMap.cs — CarVINMap_New20210923 + CarCarUpdate01) =====
        g.MapGet("/vin-map/avail-vins", async (AppDbContext db, ITenantContext t, string? specCode, string? modelCode, string? colorCode, string? storageCode, string? q) =>
        {
            // Loại usedVins TRƯỚC .Take(500) để không bị cắt mất VIN rảnh khi DB > 500 dòng
            var usedVins = await db.CarVinMasters
                .Where(c => c.OrgId == t.OrgId && c.MappedVin != null && c.MappedVin != "")
                .Select(c => c.MappedVin!)
                .Distinct()
                .ToListAsync();

            var query = db.CarVinMasters.Where(v =>
                v.OrgId == t.OrgId
                && (v.FlagActive ?? "1") == "1"
                && (v.VINFreeStatus ?? "1") == "1"
                && string.IsNullOrEmpty(v.MappedVin));

            if (usedVins.Count > 0)
                query = query.Where(v => !usedVins.Contains(v.VIN));

            if (!string.IsNullOrWhiteSpace(specCode))
            {
                var sp = specCode.Trim().ToUpperInvariant();
                query = query.Where(v => v.SpecCode == sp);
            }
            if (!string.IsNullOrWhiteSpace(modelCode))
            {
                var md = modelCode.Trim().ToUpperInvariant();
                query = query.Where(v => v.ModelCode == md);
            }
            if (!string.IsNullOrWhiteSpace(colorCode))
            {
                var cl = colorCode.Trim().ToUpperInvariant();
                query = query.Where(v => v.ColorCode == cl);
            }
            if (!string.IsNullOrWhiteSpace(storageCode))
            {
                var st = storageCode.Trim().ToUpperInvariant();
                query = query.Where(v => v.StorageCodeCurrent == st);
            }
            if (!string.IsNullOrWhiteSpace(q))
            {
                var kw = q.Trim().ToUpperInvariant();
                query = query.Where(v => v.VIN.Contains(kw) || (v.PackingListNo != null && v.PackingListNo.Contains(kw)));
            }

            var vins = await query.OrderBy(v => v.VIN).Take(500).AsNoTracking().ToListAsync();

            var specs = (await db.CarSpecs.Where(s => s.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(s => s.SpecCode, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(grp => grp.Key, grp => grp.First().SpecDesc ?? "", StringComparer.OrdinalIgnoreCase);

            var items = vins.Select((v, i) =>
            {
                specs.TryGetValue(v.SpecCode ?? "", out var desc);
                return new
                {
                    index = i + 1,
                    vin = v.VIN,
                    packingListNo = v.PackingListNo,
                    v.ModelCode,
                    v.SpecCode,
                    specDesc = desc ?? "",
                    v.ColorCode,
                    workOrderNo = v.WorkOrderNo,
                    storageCodeCurrent = v.StorageCodeCurrent,
                    v.ProductionMonth,
                    v.EngineNo,
                    v.TypeCB,
                    v.ActualSpec,
                    v.LoaiThung
                };
            }).ToList();

            return Results.Ok(new { count = items.Count, items });
        });

        g.MapGet("/vin-map/cars", async (AppDbContext db, ITenantContext t, string? dealerCode, string? soCode, string? carId, string? specCode, string? orderMonth, DateTime? createdFrom, DateTime? createdTo, string? unmappedOnly) =>
        {
            var query = db.CarVinMasters.Where(c => c.OrgId == t.OrgId && (c.FlagActive ?? "1") == "1");
            if (!string.IsNullOrWhiteSpace(dealerCode))
            {
                var dl = dealerCode.Trim().ToUpperInvariant();
                query = query.Where(c => c.DealerCode == dl);
            }
            if (!string.IsNullOrWhiteSpace(soCode))
            {
                var so = soCode.Trim().ToUpperInvariant();
                query = query.Where(c => c.SOCode != null && c.SOCode.Contains(so));
            }
            if (!string.IsNullOrWhiteSpace(carId))
            {
                var cid = carId.Trim().ToUpperInvariant();
                query = query.Where(c => (c.CarId != null && c.CarId.Contains(cid)) || c.VIN.Contains(cid));
            }
            if (!string.IsNullOrWhiteSpace(specCode))
            {
                var sp = specCode.Trim().ToUpperInvariant();
                query = query.Where(c => c.SpecCode == sp);
            }
            if (!string.IsNullOrWhiteSpace(orderMonth))
            {
                var om = orderMonth.Trim();
                query = query.Where(c => c.ProductionMonth == om);
            }
            if (createdFrom.HasValue)
            {
                var d0 = createdFrom.Value.Date;
                query = query.Where(c => c.CreatedDate != null && c.CreatedDate >= d0);
            }
            if (createdTo.HasValue)
            {
                var d1 = createdTo.Value.Date.AddDays(1).AddSeconds(-1);
                query = query.Where(c => c.CreatedDate != null && c.CreatedDate <= d1);
            }
            if (unmappedOnly == "1")
                query = query.Where(c => (c.VINFreeStatus ?? "1") == "1" && (c.MappedVin == null || c.MappedVin == ""));

            var cars = await query.OrderByDescending(c => c.Id).Take(500).AsNoTracking().ToListAsync();
            var specs = (await db.CarSpecs.Where(s => s.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(s => s.SpecCode, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(grp => grp.Key, grp => grp.First().SpecDesc ?? "", StringComparer.OrdinalIgnoreCase);
            var colors = await db.MstCarColors.Where(cl => cl.OrgId == t.OrgId).AsNoTracking().ToListAsync();

            var items = cars.Select((c, i) =>
            {
                specs.TryGetValue(c.SpecCode ?? "", out var desc);
                var col = colors.FirstOrDefault(cl => cl.ColorCode == c.ColorCode && (cl.ModelCode == c.ModelCode || string.IsNullOrEmpty(c.ModelCode)));
                return new
                {
                    index = i + 1,
                    carId = c.CarId ?? c.VIN,
                    vin = c.MappedVin ?? (c.VINFreeStatus == "0" ? c.VIN : null),
                    rawVin = c.VIN,
                    c.PackingListNo,
                    c.ModelCode,
                    c.SpecCode,
                    c.ActualSpec,
                    specDesc = desc ?? "",
                    c.ColorCode,
                    colorPairVn = col is null ? c.ColorCode : $"{col.ColorExtNameVN}/{col.ColorIntNameVN}",
                    colorPairEn = col is null ? c.ColorCode : $"{col.ColorExtName}/{col.ColorIntName}",
                    c.DealerCode,
                    c.SOCode,
                    c.MapVINRanking,
                    c.WorkOrderNoTemp,
                    c.ProductionMonth,
                    c.EngineNo,
                    c.TypeCB,
                    c.LoaiThung,
                    c.FlagAllowChangeVIN,
                    c.FlagMapVIN,
                    c.FlagEarlyCancel,
                    c.FlagTestCar,
                    c.VINFreeStatus,
                    c.MapVINDate,
                    c.MapVINBy,
                    c.MapVINType,
                    c.MapVINStorage
                };
            }).ToList();

            return Results.Ok(new { count = items.Count, items });
        });

        g.MapPost("/vin-map/map", async (WhCarVinMapDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            var pairs = dto.Items ?? new List<WhCarVinPairDto>();
            if (pairs.Count == 0)
                return Results.BadRequest(new { error = "Bảng chi tiết xe ghép VIN trống.", code = "ErrHTC.CarVINMap_TableDetailBeBlank" });

            var runningAuto = await db.AutoMapVins
                .Where(a => a.OrgId == t.OrgId && a.ProcessDTime == null)
                .OrderByDescending(a => a.ATMVNo)
                .FirstOrDefaultAsync();
            if (runningAuto is not null)
                return Results.BadRequest(new { error = $"Đang có lượt Map VIN tự động '{runningAuto.ATMVNo}' chạy dở.", code = "ErrHTC.DMS40_Auto_MapVIN_InvalidOtherProcessing" });

            var seenVin = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var seenCarId = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var actor = GetActor(user);
            var now = DateTime.Now;

            await using var tx = await db.Database.BeginTransactionAsync();
            try
            {
                var mappedList = new List<object>();
                foreach (var p in pairs)
                {
                    var carKey = (p.CarId ?? "").Trim().ToUpperInvariant();
                    var vinKey = (p.Vin ?? "").Trim().ToUpperInvariant();
                    if (!seenVin.Add(vinKey))
                        return Results.BadRequest(new { error = $"Trùng VIN '{vinKey}' trong danh sách.", code = "ErrHTC.CarVINMap_DuplicateKeyDetailVIN", vin = vinKey });
                    if (!seenCarId.Add(carKey))
                        return Results.BadRequest(new { error = $"Trùng CarId '{carKey}' trong danh sách.", code = "ErrHTC.CarVINMap_DuplicateKeyDetailCarId", carId = carKey });

                    var car = await db.CarVinMasters.FirstOrDefaultAsync(c =>
                        c.OrgId == t.OrgId && ((c.CarId != null && c.CarId.ToUpper() == carKey) || c.VIN == carKey));
                    if (car is null)
                        return Results.NotFound(new { error = $"Không tìm thấy xe '{carKey}'.", code = "ErrHTC.CommonAppData_CarCarIdNotFound", carId = carKey });
                    if ((car.FlagActive ?? "1") != "1")
                        return Results.BadRequest(new { error = $"Xe '{carKey}' không ở trạng thái hoạt động.", code = "ErrHTC.CommonAppData_CarInvalidFlagActive", carId = carKey });
                    if ((car.FlagAllowChangeVIN ?? "1") != "1")
                        return Results.BadRequest(new { error = $"Xe '{carKey}' bị chặn đổi/map VIN (FlagAllowChangeVIN = '0').", code = "ErrHTC.CarVINUnmap_UnableToUnmapVIN", carId = carKey });
                    if (!string.IsNullOrWhiteSpace(car.MappedVin) || car.VINFreeStatus == "0")
                        return Results.BadRequest(new { error = $"Xe '{carKey}' đã được map VIN.", code = "ErrHTC.CarCarUpdate01_VINMapped", carId = carKey });

                    var vinRow = await db.CarVinMasters.FirstOrDefaultAsync(v => v.OrgId == t.OrgId && v.VIN == vinKey);
                    if (vinRow is null)
                        return Results.NotFound(new { error = $"Không tìm thấy VIN '{vinKey}'.", code = "ErrHTC.CarVINMap", vin = vinKey });
                    if (vinRow.Id != car.Id && (vinRow.VINFreeStatus == "0" || await db.CarVinMasters.AnyAsync(c => c.OrgId == t.OrgId && c.MappedVin == vinKey)))
                        return Results.BadRequest(new { error = $"VIN '{vinKey}' đã được sử dụng.", code = "ErrHTC.CarVINMap_DuplicateKeyDetailVIN", vin = vinKey });

                    car.MappedVin = vinKey;
                    car.VINFreeStatus = "0";
                    car.MapVINDate = now;
                    car.MapVINBy = actor;
                    car.MapVINType = "MANUAL";
                    car.MapVINStorage = vinRow.StorageCodeCurrent;
                    car.LogLUDateTime = now;
                    car.LogLUBy = actor;

                    // Đồng bộ FlagisHTC sang Car_VIN & trừ Mng_Quota khi map (CarVINMap_New20210923)
                    vinRow.VINFreeStatus = "0";
                    vinRow.FlagisHTC = "1";
                    vinRow.MapVINDate = now;
                    vinRow.MapVINBy = actor;
                    vinRow.LogLUDateTime = now;
                    vinRow.LogLUBy = actor;

                    if (!string.IsNullOrWhiteSpace(car.DealerCode) && !string.IsNullOrWhiteSpace(car.SpecCode))
                    {
                        var mq = await db.MngQuotas.FirstOrDefaultAsync(q =>
                            q.OrgId == t.OrgId && q.FlagActive == "1"
                            && q.DealerCode == car.DealerCode && q.SpecCode == car.SpecCode && q.QtyQuota > 0);
                        if (mq is not null)
                        {
                            mq.QtyQuota -= 1;
                            mq.LogLUDateTime = now;
                            mq.LogLUBy = actor;
                        }
                    }

                    mappedList.Add(new { carId = car.CarId ?? car.VIN, vin = vinKey, car.MapVINDate, car.MapVINBy, car.MapVINType, car.MapVINStorage });
                }

                await db.SaveChangesAsync();
                await tx.CommitAsync();
                return Results.Ok(new { count = mappedList.Count, items = mappedList });
            }
            catch
            {
                await tx.RollbackAsync();
                throw;
            }
        });

        g.MapPost("/vin-map/ranking", async (WhCarRankingDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            var carKey = (dto.CarId ?? "").Trim().ToUpperInvariant();
            var car = await db.CarVinMasters.FirstOrDefaultAsync(c =>
                c.OrgId == t.OrgId && ((c.CarId != null && c.CarId.ToUpper() == carKey) || c.VIN == carKey));
            if (car is null)
                return Results.NotFound(new { error = $"Không tìm thấy xe '{carKey}'.", code = "ErrHTC.CommonAppData_CarCarIdNotFound" });
            if ((car.FlagActive ?? "1") != "1")
                return Results.BadRequest(new { error = $"Xe '{carKey}' không hoạt động.", code = "ErrHTC.CommonAppData_CarInvalidFlagActive" });
            if (!string.IsNullOrWhiteSpace(car.MappedVin) || car.VINFreeStatus == "0")
                return Results.BadRequest(new { error = $"Xe '{carKey}' đã map VIN — không sửa được MapVINRanking.", code = "ErrHTC.CarCarUpdate01_VINMapped" });

            car.MapVINRanking = (dto.MapVINRanking ?? "").Trim();
            car.LogLUDateTime = DateTime.Now;
            car.LogLUBy = GetActor(user);
            await db.SaveChangesAsync();
            return Results.Ok(new { carId = car.CarId ?? car.VIN, car.MapVINRanking, car.LogLUDateTime, car.LogLUBy });
        });

        // ===== 5. Gỡ & chặn Map VIN (port 1:1 FrmVinUnmap.cs — CarVINUnmap_New20210923 + CarCarUpdate01) =====
        g.MapGet("/vin-unmap/cars", async (AppDbContext db, ITenantContext t, string? vin, string? carId, string? dealerCode) =>
        {
            var query = db.CarVinMasters.Where(c =>
                c.OrgId == t.OrgId
                && (c.FlagActive ?? "1") == "1"
                && ((!string.IsNullOrEmpty(c.MappedVin)) || c.VINFreeStatus == "0"));

            if (!string.IsNullOrWhiteSpace(vin))
            {
                var v = vin.Trim().ToUpperInvariant();
                query = query.Where(c => (c.MappedVin != null && c.MappedVin.Contains(v)) || c.VIN.Contains(v));
            }
            if (!string.IsNullOrWhiteSpace(carId))
            {
                var cid = carId.Trim().ToUpperInvariant();
                query = query.Where(c => (c.CarId != null && c.CarId.Contains(cid)) || c.VIN.Contains(cid));
            }
            if (!string.IsNullOrWhiteSpace(dealerCode))
            {
                var dl = dealerCode.Trim().ToUpperInvariant();
                query = query.Where(c => c.DealerCode == dl);
            }

            var cars = await query.OrderByDescending(c => c.MapVINDate ?? c.LogLUDateTime).Take(500).AsNoTracking().ToListAsync();
            var specs = (await db.CarSpecs.Where(s => s.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(s => s.SpecCode, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(grp => grp.Key, grp => grp.First().SpecDesc ?? "", StringComparer.OrdinalIgnoreCase);
            var colors = await db.MstCarColors.Where(cl => cl.OrgId == t.OrgId).AsNoTracking().ToListAsync();

            var items = cars.Select((c, i) =>
            {
                specs.TryGetValue(c.SpecCode ?? "", out var desc);
                var col = colors.FirstOrDefault(cl => cl.ColorCode == c.ColorCode && (cl.ModelCode == c.ModelCode || string.IsNullOrEmpty(c.ModelCode)));
                return new
                {
                    index = i + 1,
                    carId = c.CarId ?? c.VIN,
                    vin = c.MappedVin ?? c.VIN,
                    c.PackingListNo,
                    c.ModelCode,
                    c.SpecCode,
                    specDesc = desc ?? "",
                    c.ColorCode,
                    colorPairVn = col is null ? c.ColorCode : $"{col.ColorExtNameVN}/{col.ColorIntNameVN}",
                    colorPairEn = col is null ? c.ColorCode : $"{col.ColorExtName}/{col.ColorIntName}",
                    c.DealerCode,
                    c.SOCode,
                    c.MapVINRanking,
                    c.FlagMapVIN,
                    c.FlagEarlyCancel,
                    c.FlagAllowChangeVIN,
                    c.MapVINDate,
                    c.MapVINType
                };
            }).ToList();

            return Results.Ok(new { count = items.Count, items });
        });

        g.MapPost("/vin-unmap/unmap", async (WhCarIdListDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            var ids = (dto.CarIds ?? new List<string>())
                .Where(x => !string.IsNullOrWhiteSpace(x))
                .Select(x => x.Trim().ToUpperInvariant())
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
            if (ids.Count == 0)
                return Results.BadRequest(new { error = "Danh sách mã xe cần gỡ VIN trống.", code = "ErrHTC.CarVINUnmap_InvalidCarIdList" });

            var actor = GetActor(user);
            var now = DateTime.Now;
            await using var tx = await db.Database.BeginTransactionAsync();
            try
            {
                var unmapped = new List<object>();
                foreach (var cid in ids)
                {
                    var car = await db.CarVinMasters.FirstOrDefaultAsync(c =>
                        c.OrgId == t.OrgId && ((c.CarId != null && c.CarId.ToUpper() == cid) || c.VIN == cid));
                    if (car is null)
                        return Results.NotFound(new { error = $"Không tìm thấy xe '{cid}'.", code = "ErrHTC.CommonAppData_CarCarIdNotFound", carId = cid });

                    if ((car.FlagActive ?? "1") != "1" || (car.FlagAllowChangeVIN ?? "1") != "1")
                        return Results.BadRequest(new { error = $"Xe '{cid}' không được phép gỡ Map VIN.", code = "ErrHTC.CarVINUnmap_UnableToUnmapVIN", carId = cid });

                    // Chặn xe chưa từng map VIN
                    if (string.IsNullOrWhiteSpace(car.MappedVin) && car.VINFreeStatus != "0")
                        return Results.BadRequest(new { error = $"Xe '{cid}' chưa được Map VIN.", code = "ErrHTC.CarVINUnmap_UnableToUnmapVIN", carId = cid });

                    var effectiveVin = (car.MappedVin ?? car.VIN).ToUpperInvariant();
                    if (!string.IsNullOrWhiteSpace(effectiveVin))
                    {
                        // Kiểm ĐNHS trên CẢ Car_DocReqDtl (DocReqCars) lẫn CarDocRequestCars (Biz.HTC.WH.cs:62143)
                        var docReqCar = await db.DocReqCars.FirstOrDefaultAsync(d =>
                            d.OrgId == t.OrgId && d.Vin == effectiveVin && d.DRDtlStatus != "R" && d.DRDtlStatus != "C");
                        var docReq = await db.CarDocRequestCars.FirstOrDefaultAsync(d =>
                            d.OrgId == t.OrgId && (d.CarId == effectiveVin || d.CarId == (car.CarId ?? cid)) && d.DRDtlStatus != "R" && d.DRDtlStatus != "C");
                        if (docReqCar is not null || docReq is not null)
                            return Results.BadRequest(new { error = $"Xe '{cid}' / VIN '{effectiveVin}' đã có đề nghị hồ sơ đang hiệu lực.", code = "ErrHTC.CarVINUnmap_ExistCarDocReq", carId = cid, vin = effectiveVin });

                        var grtClaim = await db.GrtClaimDetails.FirstOrDefaultAsync(g2 =>
                            g2.OrgId == t.OrgId && g2.VIN == effectiveVin && (g2.VinSignStatus == "A" || g2.VinSignStatus == "P"));
                        if (grtClaim is not null)
                            return Results.BadRequest(new { error = $"Xe '{cid}' / VIN '{effectiveVin}' đã có công văn bảo lãnh trạng thái A/P.", code = "ErrHTC.CarVINUnmap_ExistGrtClaimDetail", carId = cid, vin = effectiveVin });

                        var vinRow = await db.CarVinMasters.FirstOrDefaultAsync(v => v.OrgId == t.OrgId && v.VIN == effectiveVin);
                        if (vinRow is not null)
                        {
                            // Chỉ cập nhật MortageEndDate & FlagisHTC trên bản ghi Car_VIN (Biz.HTC.WH.cs:62225-62235)
                            vinRow.VINFreeStatus = "1";
                            vinRow.MortageEndDate = null;
                            vinRow.FlagisHTC = "0";
                            vinRow.LogLUDateTime = now;
                            vinRow.LogLUBy = actor;
                        }
                    }

                    // Hoàn Mng_Quota nếu có cấu hình hạn mức (DealerCode, SpecCode)
                    if (!string.IsNullOrWhiteSpace(car.DealerCode) && !string.IsNullOrWhiteSpace(car.SpecCode))
                    {
                        var mq = await db.MngQuotas.FirstOrDefaultAsync(q =>
                            q.OrgId == t.OrgId && q.FlagActive == "1"
                            && q.DealerCode == car.DealerCode && q.SpecCode == car.SpecCode);
                        if (mq is not null)
                        {
                            mq.QtyQuota += 1;
                            mq.LogLUDateTime = now;
                            mq.LogLUBy = actor;
                        }
                    }

                    // Chỉ clear liên kết VIN trên Car_Car — KHÔNG ghi FlagisHTC='0' lên Car_Car khi khác dòng Car_VIN
                    car.MappedVin = null;
                    car.VINFreeStatus = "1";
                    car.MapVINDate = null;
                    car.MapVINBy = null;
                    car.MapVINType = "NONE";
                    car.MapVINStorage = null;
                    car.LogLUDateTime = now;
                    car.LogLUBy = actor;

                    unmapped.Add(new { carId = car.CarId ?? car.VIN, unmappedVin = effectiveVin });
                }

                await db.SaveChangesAsync();
                await tx.CommitAsync();
                return Results.Ok(new { count = unmapped.Count, items = unmapped });
            }
            catch
            {
                await tx.RollbackAsync();
                throw;
            }
        });

        g.MapPost("/vin-unmap/disable-map", async (WhCarIdListDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            var ids = (dto.CarIds ?? new List<string>())
                .Where(x => !string.IsNullOrWhiteSpace(x))
                .Select(x => x.Trim().ToUpperInvariant())
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
            if (ids.Count == 0)
                return Results.BadRequest(new { error = "Hãy chọn xe chặn map VIN.", code = "ErrHTC.CarCarUpdate01" });

            var actor = GetActor(user);
            var now = DateTime.Now;
            await using var tx = await db.Database.BeginTransactionAsync();
            try
            {
                var updated = new List<string>();
                foreach (var cid in ids)
                {
                    var car = await db.CarVinMasters.FirstOrDefaultAsync(c =>
                        c.OrgId == t.OrgId && ((c.CarId != null && c.CarId.ToUpper() == cid) || c.VIN == cid));
                    if (car is null)
                        return Results.NotFound(new { error = $"Không tìm thấy xe '{cid}'.", code = "ErrHTC.CommonAppData_CarCarIdNotFound", carId = cid });
                    if ((car.FlagActive ?? "1") != "1")
                        return Results.BadRequest(new { error = $"Xe '{cid}' không hoạt động.", code = "ErrHTC.CommonAppData_CarInvalidFlagActive", carId = cid });
                    if (!string.IsNullOrWhiteSpace(car.MappedVin) || car.VINFreeStatus == "0")
                        return Results.BadRequest(new { error = $"Xe '{cid}' đã map VIN — không thể chặn map VIN.", code = "ErrHTC.CarCarUpdate01_VINMapped", carId = cid });

                    car.FlagAllowChangeVIN = "0";
                    car.LogLUDateTime = now;
                    car.LogLUBy = actor;
                    updated.Add(car.CarId ?? car.VIN);
                }

                await db.SaveChangesAsync();
                await tx.CommitAsync();
                return Results.Ok(new { count = updated.Count, carIds = updated });
            }
            catch
            {
                await tx.RollbackAsync();
                throw;
            }
        });

        // ===== 6. Danh sách Fake VIN chờ lên kế hoạch vận chuyển (port 1:1 FrmTPListFakeVin.cs — GetTFVCode + Sto_TranspPlan) =====
        g.MapGet("/tp-fake-vins", async (AppDbContext db, ITenantContext t, string? modelCode, string? specCode, string? dealerCode) =>
        {
            var query = db.TransportPlans.Where(p =>
                p.OrgId == t.OrgId
                && (p.Vin == null || p.Vin == "" || p.FlagRealVin == "0"));

            if (!string.IsNullOrWhiteSpace(modelCode))
            {
                var md = modelCode.Trim().ToUpperInvariant();
                query = query.Where(p => p.ModelCode == md);
            }
            if (!string.IsNullOrWhiteSpace(specCode))
            {
                var sp = specCode.Trim().ToUpperInvariant();
                query = query.Where(p => p.SpecCode == sp);
            }
            if (!string.IsNullOrWhiteSpace(dealerCode))
            {
                var dl = dealerCode.Trim().ToUpperInvariant();
                query = query.Where(p => p.DealerCode == dl);
            }

            var plans = await query.OrderByDescending(p => p.Id).Take(500).AsNoTracking().ToListAsync();
            var refNos = plans.Where(p => !string.IsNullOrWhiteSpace(p.RefNo)).Select(p => p.RefNo!).Distinct().ToList();
            var opiDtls = refNos.Count == 0
                ? new List<OrdPerformanceInvoiceDetail>()
                : await db.OrdPerformanceInvoiceDetails.Where(d => d.OrgId == t.OrgId && refNos.Contains(d.RefNo)).AsNoTracking().ToListAsync();

            var items = plans.Select((p, i) =>
            {
                var od = opiDtls.FirstOrDefault(d =>
                    string.Equals(d.RefNo, p.RefNo, StringComparison.OrdinalIgnoreCase)
                    && (string.IsNullOrWhiteSpace(p.ModelCode) || string.Equals(d.ModelCode, p.ModelCode, StringComparison.OrdinalIgnoreCase))
                    && (string.IsNullOrWhiteSpace(p.SpecCode) || string.Equals(d.SpecCode, p.SpecCode, StringComparison.OrdinalIgnoreCase))
                    && (string.IsNullOrWhiteSpace(p.ColorCode) || string.Equals(d.ColorCode, p.ColorCode, StringComparison.OrdinalIgnoreCase)));
                return new
                {
                    index = i + 1,
                    vinPlan = p.VINPlan,
                    refNo = p.RefNo ?? "",
                    lcTemp = od?.LCTemp ?? "",
                    workOrderNo = od?.WorkOrderNo ?? "",
                    modelCode = p.ModelCode,
                    specCode = p.SpecCode ?? "",
                    colorCode = p.ColorCode ?? "",
                    dealerCode = p.DealerCode,
                    storageCode = p.StorageCode ?? "",
                    p.CQStartDate,
                    p.ExpectedDate,
                    tpStatus = p.TPStatus,
                    flagRealVin = (string.IsNullOrEmpty(p.Vin) ? "0" : "1"),
                    p.CreatedDate,
                    p.CreatedBy
                };
            }).ToList();

            return Results.Ok(new { count = items.Count, items });
        });

        g.MapPost("/tp-fake-vins/gen-code", async (AppDbContext db, ITenantContext t) =>
        {
            const string seqName = "Seq_TFVCode";
            await using var tx = await db.Database.BeginTransactionAsync();
            try
            {
                var seq = await db.SeqCounters.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.SeqTableName == seqName);
                if (seq is null)
                {
                    seq = new SeqCounter { OrgId = t.OrgId, SeqTableName = seqName, LastValue = 0 };
                    db.SeqCounters.Add(seq);
                }
                seq.LastValue += 1;
                await db.SaveChangesAsync();
                await tx.CommitAsync();

                var tfvCode = $"TFV{DateTime.Now:yyMMdd}{seq.LastValue:D4}";
                return Results.Ok(new { tfvCode, seqValue = seq.LastValue });
            }
            catch
            {
                await tx.RollbackAsync();
                db.ChangeTracker.Clear();
                throw;
            }
        });

        g.MapPost("/tp-fake-vins/stage", async (WhFakeVinStageDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            var modelCode = (dto.ModelCode ?? "").Trim().ToUpperInvariant();
            if (modelCode.Length == 0 || !await db.CarModelStds.AnyAsync(m => m.OrgId == t.OrgId && m.ModelCode == modelCode && m.FlagActive == "1"))
                return Results.BadRequest(new { error = $"ModelCode '{modelCode}' không tồn tại hoặc ngưng hoạt động.", code = "ErrHTC.Sto_TranspPlanCreate_InvalidModelCode" });

            var storageCode = (dto.StorageCode ?? "").Trim().ToUpperInvariant();
            if (storageCode.Length == 0 || !await db.Storages.AnyAsync(s => s.OrgId == t.OrgId && s.StorageCode == storageCode && s.FlagActive == "1"))
                return Results.BadRequest(new { error = $"Kho '{storageCode}' không tồn tại hoặc ngưng hoạt động.", code = "ErrHTC.Sto_TranspPlanCreate_InvalidStorageCode" });

            // Không ép DealerCode bắt buộc; nếu có nhập thì kiểm tồn tại trong Mst_Dealer
            var dealerCode = (dto.DealerCode ?? "").Trim().ToUpperInvariant();
            if (dealerCode.Length > 0 && !await db.Dealers.AnyAsync(d => d.OrgId == t.OrgId && d.DealerCode == dealerCode))
                return Results.BadRequest(new { error = $"Đại lý '{dealerCode}' không tồn tại.", code = "ErrHTC.Sto_TranspPlanCreate_InvalidDealerCode" });

            // Đủ bộ guard ExpectedDate theo Sto_TranspPlanCreate
            if (!dto.ExpectedDate.HasValue)
                return Results.BadRequest(new { error = "Chưa nhập Ngày giao dự kiến (ExpectedDate).", code = "ErrHTC.Sto_TranspPlanCreate_InvalidExpectedDateNull" });
            if (dto.ExpectedDate.Value.Date < DateTime.Today)
                return Results.BadRequest(new { error = "Ngày giao dự kiến nhỏ hơn ngày hiện tại.", code = "ErrHTC.Sto_TranspPlanCreate_InvalidDate_DateNow" });
            if (dto.CQStartDate.HasValue && dto.ExpectedDate.Value.Date < dto.CQStartDate.Value.Date)
                return Results.BadRequest(new { error = "Ngày giao dự kiến nhỏ hơn CQStartDate.", code = "ErrHTC.Sto_TranspPlanCreate_InvalidDate" });

            var vinPlan = (dto.VINPlan ?? "").Trim().ToUpperInvariant();
            if (vinPlan.Length == 0)
                vinPlan = "FVIN" + DateTime.Now.ToString("yyMMddHHmmss");

            var expDate = dto.ExpectedDate.Value.Date;
            var exists = await db.TransportPlans.AnyAsync(p => p.OrgId == t.OrgId && p.VINPlan == vinPlan && p.ExpectedDate != null && p.ExpectedDate.Value.Date == expDate);
            if (exists)
                return Results.BadRequest(new { error = $"VINPlan '{vinPlan}' với ngày dự kiến '{expDate:yyyy-MM-dd}' đã tồn tại.", code = "ErrHTC.Sto_TranspPlanCreate_ExistVINandExpectedate" });

            var actor = GetActor(user);
            var now = DateTime.Now;
            var plan = new TransportPlan
            {
                OrgId = t.OrgId,
                VINPlan = vinPlan,
                Vin = null,
                FlagRealVin = "0",
                ModelCode = modelCode,
                SpecCode = string.IsNullOrWhiteSpace(dto.SpecCode) ? null : dto.SpecCode.Trim().ToUpperInvariant(),
                ColorCode = string.IsNullOrWhiteSpace(dto.ColorCode) ? null : dto.ColorCode.Trim().ToUpperInvariant(),
                DealerCode = dealerCode,
                StorageCode = storageCode.Length == 0 ? null : storageCode,
                RefNo = dto.RefNo,
                CQStartDate = dto.CQStartDate?.Date,
                ExpectedDate = expDate,
                TPStatus = "P",
                TPType = "FAKEVIN",
                CreatedDate = now,
                CreatedBy = actor,
                LogLUDateTime = now,
                LogLUBy = actor
            };
            db.TransportPlans.Add(plan);
            await db.SaveChangesAsync();

            return Results.Ok(new
            {
                plan.VINPlan,
                plan.ModelCode,
                plan.SpecCode,
                plan.ColorCode,
                plan.DealerCode,
                plan.StorageCode,
                plan.RefNo,
                plan.CQStartDate,
                plan.ExpectedDate,
                plan.TPStatus,
                flagRealVin = "0",
                plan.CreatedDate
            });
        });

        // ===== 7. Tạo & Duyệt YCVT đóng thùng (port 1:1 FrmNewRearCBTranspReq.cs — Sto_TranspReq_Create_New20181119 & Approve) =====
        g.MapGet("/rearcb-transpreqs/lookups", async (AppDbContext db, ITenantContext t) =>
        {
            var transporters = await db.Transporters
                .Where(tr => tr.OrgId == t.OrgId && tr.FlagActive == "1")
                .OrderBy(tr => tr.TransporterCode)
                .Select(tr => new { tr.TransporterCode, tr.TransporterName, tr.TransportContractNo })
                .ToListAsync();

            var nextNo = "RCB" + DateTime.Now.ToString("yyMMddHHmmss");
            return Results.Ok(new { suggestedTranspReqNo = nextNo, transporters });
        });

        g.MapGet("/rearcb-transpreqs", async (AppDbContext db, ITenantContext t, string? status, string? transporterCode) =>
        {
            var query = db.RetrieveRequests.Where(r => r.OrgId == t.OrgId && r.TranspReqType == "StorageRearrCB");
            if (!string.IsNullOrWhiteSpace(status))
            {
                var st = status.Trim().ToUpperInvariant();
                query = query.Where(r => r.TranspReqStatus == st);
            }
            if (!string.IsNullOrWhiteSpace(transporterCode))
            {
                var tc = transporterCode.Trim().ToUpperInvariant();
                query = query.Where(r => r.TransporterCode == tc);
            }

            var headers = await query.OrderByDescending(r => r.Id).Take(500).AsNoTracking().ToListAsync();
            var reqIds = headers.Select(h => h.Id).ToList();
            var carCounts = (await db.RetrieveReqCars
                    .Where(c => c.OrgId == t.OrgId && reqIds.Contains(c.ReqId))
                    .Select(c => c.ReqId)
                    .ToListAsync())
                .GroupBy(id => id)
                .ToDictionary(grp => grp.Key, grp => grp.Count());

            var items = headers.Select(r => new
            {
                r.TranspReqNo,
                r.TransporterCode,
                r.TransportContractNo,
                r.DealerCode,
                r.TranspReqStatus,
                r.TranspReqType,
                r.CreatedDate,
                r.CreatedBy,
                r.ApprovedDate,
                r.ApprovedBy,
                cars = carCounts.TryGetValue(r.Id, out var cnt) ? cnt : 0
            }).ToList();

            return Results.Ok(new { count = items.Count, items });
        });

        g.MapGet("/rearcb-transpreqs/{no}", async (string no, AppDbContext db, ITenantContext t) =>
        {
            var key = no.Trim().ToUpperInvariant();
            var r = await db.RetrieveRequests.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.TranspReqNo == key && x.TranspReqType == "StorageRearrCB");
            if (r is null)
                return Results.NotFound(new { error = $"Không tìm thấy YCVT đóng thùng '{key}'.", code = "ErrHTC.Sto_TranspReq_Approve_InvalidNo", transpReqNo = key });

            var cars = await db.RetrieveReqCars
                .Where(c => c.OrgId == t.OrgId && c.ReqId == r.Id)
                .OrderBy(c => c.Id)
                .Select(c => new
                {
                    c.Vin,
                    stoRearCBNo = c.RefOrdNo,
                    storageCodeTo = c.StorageCode,
                    c.TranspReqDtlStatus,
                    c.TranspReqType,
                    c.CarId,
                    c.LogLUDateTime,
                    c.LogLUBy
                })
                .AsNoTracking().ToListAsync();

            return Results.Ok(new
            {
                r.TranspReqNo,
                r.TransporterCode,
                r.TransportContractNo,
                r.DealerCode,
                r.TranspReqStatus,
                r.TranspReqType,
                r.CreatedDate,
                r.CreatedBy,
                r.ApprovedDate,
                r.ApprovedBy,
                cars
            });
        });

        g.MapPost("/rearcb-transpreqs", async (WhRearCBTranspReqCreateDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            var reqNo = (dto.TranspReqNo ?? "").Trim().ToUpperInvariant();
            if (reqNo.Length < 3)
                return Results.BadRequest(new { error = "Số YCVT đóng thùng không hợp lệ.", code = "ErrHTC.Sto_RearrangeTranspReq_Create_InvalidSRTReqNo" });

            var transpCode = (dto.TransporterCode ?? "").Trim().ToUpperInvariant();
            var transporter = await db.Transporters.FirstOrDefaultAsync(tr => tr.OrgId == t.OrgId && tr.TransporterCode == transpCode);
            if (transporter is null || transporter.FlagActive != "1")
                return Results.BadRequest(new { error = $"Đơn vị vận tải '{transpCode}' không tồn tại hoặc ngưng hoạt động.", code = "ErrHTC.Sto_RearrangeTranspReq_Create_TransporterNotExistOrInactive" });

            var cars = dto.Cars ?? new List<WhRearCBTranspReqCarDto>();
            if (cars.Count == 0)
                return Results.BadRequest(new { error = "Danh sách xe đóng thùng trống.", code = "ErrHTC.Sto_TranspReq_Create_TableBlank" });

            if (await db.RetrieveRequests.AnyAsync(r => r.OrgId == t.OrgId && r.TranspReqNo == reqNo))
                return Results.BadRequest(new { error = $"Số YCVT '{reqNo}' đã tồn tại.", code = "ErrHTC.Sto_RearrangeTranspReq_Create_ExistTranspReqNo", transpReqNo = reqNo });

            var seenVin = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var actor = GetActor(user);
            var now = DateTime.Now;

            await using var tx = await db.Database.BeginTransactionAsync();
            try
            {
                var header = new RetrieveRequest
                {
                    OrgId = t.OrgId,
                    TranspReqNo = reqNo,
                    DealerCode = string.IsNullOrWhiteSpace(dto.DealerCode) ? "" : dto.DealerCode.Trim().ToUpperInvariant(),
                    TransporterCode = transpCode,
                    TransportContractNo = dto.TransportContractNo ?? transporter.TransportContractNo ?? "",
                    TranspReqStatus = "P",
                    TranspReqType = "StorageRearrCB",
                    CreatedDate = now,
                    CreatedBy = actor,
                    LogLUDateTime = now,
                    LogLUBy = actor
                };
                db.RetrieveRequests.Add(header);
                await db.SaveChangesAsync();

                foreach (var c in cars)
                {
                    var vin = (c.Vin ?? "").Trim().ToUpperInvariant();
                    var rearNo = (c.StoRearCBNo ?? "").Trim().ToUpperInvariant();
                    if (vin.Length == 0 || !seenVin.Add(vin))
                        return Results.BadRequest(new { error = $"VIN '{vin}' rỗng hoặc bị trùng.", code = "ErrHTC.Sto_TranspReq_Create_CheckInputDetail", vin });

                    // Kiểm tra cả header RearCBStatus == 'A' và dòng RearCBDtlStatus == 'A' (Biz.HTC.WH.cs:107220)
                    var rearValid = await (from d in db.StoRearCBDtls
                                           join h in db.StoRearCBs on d.StoRearCBId equals h.Id
                                           where d.OrgId == t.OrgId && h.OrgId == t.OrgId
                                                 && d.VIN == vin && d.RearCBDtlStatus == "A" && h.RearCBStatus == "A"
                                                 && (rearNo.Length == 0 || h.StoRearCBNo == rearNo)
                                           select new { h.StoRearCBNo, d.StorageCodeTo }).FirstOrDefaultAsync();
                    if (rearValid is null)
                        return Results.BadRequest(new { error = $"VIN '{vin}' chưa có lệnh đóng thùng đang hiệu lực (RearCBStatus = 'A' & RearCBDtlStatus = 'A').", code = "ErrHTC.Sto_TranspReq_Create_InvalidSRCRearCBDtlStatus_OrInvalidDate", vin });

                    var inUse = await db.RetrieveReqCars.AnyAsync(rc =>
                        rc.OrgId == t.OrgId && rc.Vin == vin && (rc.TranspReqDtlStatus == "P" || rc.TranspReqDtlStatus == "A" || rc.TranspReqDtlStatus == "F"));
                    if (inUse)
                        return Results.BadRequest(new { error = $"VIN '{vin}' đang nằm trong YCVT khác.", code = "ErrHTC.Sto_TranspReq_Create_VINInUse_DC", vin });

                    var oldUnfinished = await db.TransportReqCars.AnyAsync(tc =>
                        tc.OrgId == t.OrgId && tc.Vin == vin && (tc.TransportReqDtlStatus == "P" || tc.TransportReqDtlStatus == "A"));
                    if (oldUnfinished)
                        return Results.BadRequest(new { error = $"VIN '{vin}' có YCVT luồng cũ chưa kết thúc.", code = "ErrHTC.Sto_TranspReq_Create_FinishedOther", vin });

                    db.RetrieveReqCars.Add(new RetrieveReqCar
                    {
                        OrgId = t.OrgId,
                        ReqId = header.Id,
                        Vin = vin,
                        StorageCode = string.IsNullOrWhiteSpace(c.StorageCodeTo) ? rearValid.StorageCodeTo : c.StorageCodeTo.Trim().ToUpperInvariant(),
                        TranspReqDtlStatus = "P",
                        TranspReqType = "STORAGEREARRCB",
                        RefOrdNo = rearNo.Length > 0 ? rearNo : rearValid.StoRearCBNo,
                        CarId = null, // 1:1 Biz.HTC.WH.cs:107065
                        LogLUDateTime = now,
                        LogLUBy = actor
                    });
                }

                await db.SaveChangesAsync();
                await tx.CommitAsync();
                return Results.Ok(new { header.TranspReqNo, header.TransporterCode, header.TransportContractNo, header.TranspReqStatus, cars = cars.Count });
            }
            catch
            {
                await tx.RollbackAsync();
                throw;
            }
        });

        g.MapPost("/rearcb-transpreqs/{no}/{action}", async (string no, string action, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            var act = action.Trim().ToLowerInvariant();
            if (act is not ("approve" or "reject"))
                return Results.BadRequest(new { error = "Hành động chỉ nhận approve hoặc reject.", code = "ErrHTC.Sto_TranspReq_Approve" });

            var key = no.Trim().ToUpperInvariant();
            var r = await db.RetrieveRequests.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.TranspReqNo == key && x.TranspReqType == "StorageRearrCB");
            if (r is null)
                return Results.NotFound(new { error = $"Không tìm thấy YCVT đóng thùng '{key}'.", code = "ErrHTC.Sto_TranspReq_Approve_InvalidNo", transpReqNo = key });

            var bApprove = act == "approve";
            if (bApprove && r.TranspReqStatus != "P")
                return Results.BadRequest(new { error = $"YCVT '{key}' đang ở trạng thái '{r.TranspReqStatus}', chỉ duyệt khi là 'P'.", code = "ErrHTC.Sto_TranspReq_Approve_InvalidSRTReqStatus" });
            if (!bApprove && r.TranspReqStatus is not ("P" or "A"))
                return Results.BadRequest(new { error = $"YCVT '{key}' đang ở trạng thái '{r.TranspReqStatus}', không thể từ chối/hủy.", code = "ErrHTC.Sto_TranspReq_Approve_InvalidSRTReqStatus" });

            var cars = await db.RetrieveReqCars.Where(c => c.OrgId == t.OrgId && c.ReqId == r.Id).ToListAsync();
            if (!bApprove)
            {
                var vins = cars.Select(c => c.Vin).ToList();
                var dlv = await db.TranspDlvConfirms.Where(m =>
                        m.OrgId == t.OrgId && m.TranspReqNo == r.TranspReqNo
                        && (m.FDlvMnStatus == "P" || m.FDlvMnStatus == "A")
                        && db.TranspDlvConfirmCars.Any(c => c.OrgId == t.OrgId && c.TranspDlvConfirmId == m.Id && vins.Contains(c.VIN)))
                    .Select(m => m.DlvMinutesNo)
                    .FirstOrDefaultAsync();
                if (dlv is not null)
                    return Results.BadRequest(new { error = $"Đã tồn tại biên bản giao nhận '{dlv}', không thể từ chối.", code = "ErrHTC.Sto_TranspReq_Approve_InvalidStoDLV", dlvMinutesNo = dlv });
            }

            var actor = GetActor(user);
            var now = DateTime.Now;
            var target = bApprove ? "A" : "R";

            await using var tx = await db.Database.BeginTransactionAsync();
            try
            {
                r.TranspReqStatus = target;
                r.ApprovedDate = now;
                r.ApprovedBy = actor;
                r.LogLUDateTime = now;
                r.LogLUBy = actor;
                foreach (var c in cars)
                {
                    c.TranspReqDtlStatus = target;
                    c.LogLUDateTime = now;
                    c.LogLUBy = actor;
                }
                await db.SaveChangesAsync();
                await tx.CommitAsync();
                return Results.Ok(new { r.TranspReqNo, r.TranspReqStatus, r.ApprovedDate, r.ApprovedBy, cars = cars.Count });
            }
            catch
            {
                await tx.RollbackAsync();
                throw;
            }
        });

        // ===== 8. Phục hồi map thiết bị GPS đã Unmap (port 1:1 FrmUnmapRecover.cs — Sto_StoBalanceGPS_RecoverMap_New20181119, Biz.HTC.WH.cs:180898-180928) =====
        g.MapGet("/unmap-recover/lookup", async (AppDbContext db, ITenantContext t, string? gpsDvNo) =>
        {
            var dv = (gpsDvNo ?? "").Trim().ToUpperInvariant();
            if (dv.Length == 0)
                return Results.BadRequest(new { error = "Số GPS ID trống.", code = "ErrHTC.Sto_StoBalanceGPS_CheckDB_StoBalanceGPSNotFound" });

            var bal = await db.GpsInstalls.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.GpsNo == dv && x.StorageCode == "STOGPS");
            if (bal is null)
                return Results.NotFound(new { error = $"Thiết bị '{dv}' không được khai báo trong kho STOGPS.", code = "ErrHTC.Sto_StoBalanceGPS_CheckDB_StoBalanceGPSNotFound", gpsDvNo = dv });

            return Results.Ok(new
            {
                gpsDvNo = bal.GpsNo,
                bal.StorageCode,
                vin = bal.VinReal ?? bal.Vin,
                vinUnmap = bal.VinUnMap,
                bal.MapStatus,
                bal.InStatus,
                bal.BlockStatus,
                status = bal.MapStatus == "1" ? "Mapped" : "Unmapped",
                unMapDateTime = bal.UnMappedAt,
                unMapBy = bal.UnMapBy
            });
        });

        g.MapPost("/unmap-recover", async (WhUnmapRecoverDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            var dv = (dto.GpsDvNo ?? "").Trim().ToUpperInvariant();
            if (dv.Length == 0)
                return Results.BadRequest(new { error = "Số GPS ID trống.", code = "ErrHTC.Sto_StoBalanceGPS_RecoverMap" });

            var bal = await db.GpsInstalls.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.GpsNo == dv && x.StorageCode == "STOGPS");
            if (bal is null)
                return Results.NotFound(new { error = $"Thiết bị '{dv}' không tồn tại trong kho STOGPS.", code = "ErrHTC.Sto_StoBalanceGPS_CheckDB_StoBalanceGPSNotFound", gpsDvNo = dv });
            if (bal.BlockStatus != "0")
                return Results.BadRequest(new { error = $"Thiết bị '{dv}' đang bị khóa (BlockStatus = '{bal.BlockStatus}').", code = "ErrHTC.Sto_StoBalanceGPS_CheckDB_InvalidBlockStatusNotMatch" });
            if (bal.InStatus != "0")
                return Results.BadRequest(new { error = $"Thiết bị '{dv}' đang ở trạng thái nhập kho (InStatus = '{bal.InStatus}').", code = "ErrHTC.Sto_StoBalanceGPS_CheckDB_InvalidInStatusNotMatch" });
            if (bal.MapStatus != "0")
                return Results.BadRequest(new { error = $"Thiết bị '{dv}' đang được map với VIN '{bal.VinReal ?? bal.Vin}'.", code = "ErrHTC.Sto_StoBalanceGPS_CheckDB_InvalidMapStatusNotMatch", vin = bal.VinReal ?? bal.Vin });

            var targetVin = (bal.VinUnMap ?? "").Trim().ToUpperInvariant();
            if (targetVin.Length == 0)
                return Results.BadRequest(new { error = $"Thiết bị '{dv}' chưa có VINUnMap để phục hồi.", code = "ErrHTC.mySto_StoBalanceGPS_RecoverMapX_GPSNotUnMapVIN" });

            var unmapTx = await db.GpsTransactions
                .Where(x => x.OrgId == t.OrgId && x.GpsDvNo == dv && (x.StorageCode == null || x.StorageCode == "STOGPS")
                    && (x.UnMapDateTime != null || x.RefType == "GPSUNMAPVIN"))
                .OrderByDescending(x => x.Id)
                .FirstOrDefaultAsync();

            var unmapTime = bal.UnMappedAt ?? unmapTx?.UnMapDateTime;
            var newerTx = await db.GpsTransactions
                .Where(x => x.OrgId == t.OrgId && x.GpsDvNo == dv
                    && ((unmapTx != null && x.Id > unmapTx.Id) || (unmapTx == null && unmapTime != null && x.CreateDateTime > unmapTime)))
                .OrderByDescending(x => x.Id)
                .FirstOrDefaultAsync();
            if (newerTx is not null)
                return Results.BadRequest(new { error = $"Đã phát sinh giao dịch khác sau lần unmap của thiết bị '{dv}'.", code = "ErrHTC.mySto_StoBalanceGPS_RecoverMapX_InvalidExistBizOrther" });

            var who = GetActor(user);
            var now = DateTime.Now;
            await using var tx = await db.Database.BeginTransactionAsync();
            try
            {
                // 1:1 Biz.HTC.WH.cs:180898-180905: khôi phục VIN/VINReal, xóa VINUnMap/UnMappedAt/UnMapBy, bật MapStatus='1'
                bal.Vin = targetVin;
                bal.VinReal = targetVin;
                bal.VinUnMap = null;
                bal.UnMappedAt = null;
                bal.UnMapBy = null;
                bal.MapStatus = "1";
                bal.LogLUDateTime = now;
                bal.LogLUBy = who;

                // 1:1 Biz.HTC.WH.cs:180916-180928: XÓA dòng Sto_StoTransactionGPS Unmap
                if (unmapTx is not null)
                    db.GpsTransactions.Remove(unmapTx);

                await db.SaveChangesAsync();
                await tx.CommitAsync();
                return Results.Ok(new { gpsDvNo = bal.GpsNo, vin = bal.VinReal, bal.StorageCode, bal.MapStatus, bal.LogLUDateTime, bal.LogLUBy });
            }
            catch
            {
                await tx.RollbackAsync();
                throw;
            }
        });

        // ===== 9. Báo cáo xe nhập kho và lắp GPS (port 1:1 FrmRptXeNhapKhoVaLapGPS.cs — Rpt_CarInStoAndMapGPS) =====
        g.MapGet("/reports/car-in-sto-and-map-gps", async (
            AppDbContext db, ITenantContext t,
            DateTime? finishFrom, DateTime? finishTo, DateTime? mapFrom, DateTime? mapTo,
            string? vin, string? gpsDvNo, bool? dataWH) =>
        {
            if (finishFrom is null || finishFrom.Value.Date < new DateTime(2018, 10, 1))
                return Results.BadRequest(new { error = "Thời gian nhập kho phải >= 2018-10-01!", code = "ErrHTC.Rpt_CarInStoAndMapGPS" });

            var f0 = finishFrom.Value;
            var f1 = finishTo ?? DateTime.Now;
            var vFilter = (vin ?? "").Trim().ToUpperInvariant();
            var gFilter = (gpsDvNo ?? "").Trim().ToUpperInvariant();

            // Dùng db.GpsInstalls + so sánh chính xác (=) & lọc mapFrom/mapTo/gpsDvNo TRƯỚC .Take(500)
            var joinedQuery = from p in db.StoragePdiVins
                              join g0 in db.GpsInstalls on new { p.OrgId, VIN = p.VIN } equals new { g0.OrgId, VIN = (g0.VinReal ?? g0.Vin) } into gj
                              from gi in gj.DefaultIfEmpty()
                              where p.OrgId == t.OrgId && p.FinishDTime != null && p.FinishDTime >= f0 && p.FinishDTime <= f1
                              select new
                              {
                                  p.VIN,
                                  p.FinishDTime,
                                  p.ModelCode,
                                  p.SpecCode,
                                  p.ColorCode,
                                  GpsDvNo = gi != null ? gi.GpsNo : null,
                                  StorageCode = gi != null ? gi.StorageCode : null,
                                  MapDateTime = gi != null ? gi.MappedAt : null
                              };

            if (vFilter.Length > 0)
                joinedQuery = joinedQuery.Where(x => x.VIN == vFilter);
            if (gFilter.Length > 0)
                joinedQuery = joinedQuery.Where(x => x.GpsDvNo == gFilter);
            if (mapFrom.HasValue)
                joinedQuery = joinedQuery.Where(x => x.MapDateTime != null && x.MapDateTime >= mapFrom.Value);
            if (mapTo.HasValue)
                joinedQuery = joinedQuery.Where(x => x.MapDateTime != null && x.MapDateTime <= mapTo.Value);

            var rows = await joinedQuery.OrderByDescending(x => x.FinishDTime).Take(500).AsNoTracking().ToListAsync();

            var models = (await db.CarModelStds.Where(m => m.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(m => m.ModelCode, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(grp => grp.Key, grp => grp.First().ModelName ?? "", StringComparer.OrdinalIgnoreCase);
            var specs = (await db.CarSpecs.Where(s => s.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(s => s.SpecCode, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(grp => grp.Key, grp => grp.First().SpecDesc ?? "", StringComparer.OrdinalIgnoreCase);
            var colors = await db.MstCarColors.Where(cl => cl.OrgId == t.OrgId).AsNoTracking().ToListAsync();

            var result = rows.Select(x =>
            {
                models.TryGetValue(x.ModelCode ?? "", out var mName);
                specs.TryGetValue(x.SpecCode ?? "", out var sDesc);
                var col = colors.FirstOrDefault(cl => cl.ColorCode == x.ColorCode && (cl.ModelCode == x.ModelCode || string.IsNullOrEmpty(x.ModelCode)));
                return new
                {
                    vin = x.VIN,
                    gpsDvNo = x.GpsDvNo ?? "",
                    storageCode = x.StorageCode ?? "",
                    mapDateTime = x.MapDateTime,
                    finishDTime = x.FinishDTime,
                    x.ModelCode,
                    modelName = mName ?? "",
                    x.SpecCode,
                    specDescription = sDesc ?? "",
                    x.ColorCode,
                    colorExtNameVN = col?.ColorExtNameVN ?? col?.ColorExtName ?? ""
                };
            }).ToList();

            return Results.Ok(new { count = result.Count, dataWH = dataWH ?? false, items = result });
        });

        // ===== 10. Báo cáo thiết bị đã tháo (Unmap) chưa nhập kho (port 1:1 FrmRptThietBiUnMapChuaNhapKho.cs — Rpt_GPSDvUnMapButNotInSto_ForGPS) =====
        g.MapGet("/reports/gps-unmap-not-in-sto", async (
            AppDbContext db, ITenantContext t,
            string? gpsDvNo, DateTime? fromDate, DateTime? toDate, bool? dataWH) =>
        {
            var dvFilter = (gpsDvNo ?? "").Trim().ToUpperInvariant();
            var d0 = fromDate?.Date;
            var d1 = toDate?.Date.AddDays(1).AddSeconds(-1);

            // Dùng db.GpsInstalls + lọc fromDate/toDate TRƯỚC .Take(500)
            var balQuery = db.GpsInstalls.Where(b =>
                b.OrgId == t.OrgId
                && b.MapStatus == "0"
                && b.InStatus == "0"
                && b.UnMappedAt != null);
            if (dvFilter.Length > 0) balQuery = balQuery.Where(b => b.GpsNo.Contains(dvFilter));
            if (d0.HasValue) balQuery = balQuery.Where(b => b.UnMappedAt >= d0.Value);
            if (d1.HasValue) balQuery = balQuery.Where(b => b.UnMappedAt <= d1.Value);

            var bals = await balQuery.OrderBy(b => b.GpsNo).Take(500).AsNoTracking().ToListAsync();
            var dvKeys = bals.Select(b => b.GpsNo).ToList();

            // Lọc giao dịch RefType == "GPSMAPVIN" theo (StorageCode, GPSDvNo) (BizHTC.ZTempGPS.cs:8300-8306)
            var mapTxs = await db.GpsTransactions
                .Where(tx => tx.OrgId == t.OrgId && tx.RefType == "GPSMAPVIN" && dvKeys.Contains(tx.GpsDvNo))
                .OrderByDescending(tx => tx.UnMapDateTime ?? tx.MapDateTime)
                .AsNoTracking().ToListAsync();

            var carsByVin = (await db.CarVinMasters.Where(c => c.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(c => c.VIN, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(grp => grp.Key, grp => grp.First(), StringComparer.OrdinalIgnoreCase);

            // Lấy đại lý qua Dls_DealDetail (FlagCurrent='1') -> DLS_Deal (FlagInitDeal='0') (BizHTC.ZTempGPS.cs:8328-8335)
            var currentDealDtls = await db.DealerDealDetails
                .Where(dd => dd.OrgId == t.OrgId && dd.FlagCurrent == "1")
                .AsNoTracking().ToListAsync();
            var validDeals = (await db.DealerDeals
                    .Where(d => d.OrgId == t.OrgId && (d.FlagInitDeal == null || d.FlagInitDeal == "0"))
                    .AsNoTracking().ToListAsync())
                .ToDictionary(d => d.Id);

            var items = new List<object>();
            foreach (var b in bals)
            {
                var hasMapTx = mapTxs.Any(tx =>
                    string.Equals(tx.GpsDvNo, b.GpsNo, StringComparison.OrdinalIgnoreCase)
                    && (string.IsNullOrWhiteSpace(b.StorageCode) || string.Equals(tx.StorageCode, b.StorageCode, StringComparison.OrdinalIgnoreCase)));
                if (!hasMapTx && mapTxs.Count > 0)
                    continue;

                var unmapVin = (b.VinUnMap ?? "").Trim().ToUpperInvariant();
                if (unmapVin.Length == 0 || !carsByVin.TryGetValue(unmapVin, out var car))
                    continue;

                var carId = car.CarId ?? car.VIN;
                var dealDtl = currentDealDtls.FirstOrDefault(dd =>
                    string.Equals(dd.CarId, carId, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(dd.CarId, unmapVin, StringComparison.OrdinalIgnoreCase));
                var dealerCode = "";
                if (dealDtl is not null && validDeals.TryGetValue(dealDtl.DealId, out var deal))
                    dealerCode = deal.DealerCode;
                if (string.IsNullOrWhiteSpace(dealerCode))
                    dealerCode = car.DealerCode ?? "";

                items.Add(new
                {
                    b.StorageCode,
                    gpsDvNo = b.GpsNo,
                    vin = unmapVin,
                    unMapDateTime = b.UnMappedAt,
                    unMapBy = b.UnMapBy ?? "",
                    md_DealerCode = dealerCode
                });
            }

            return Results.Ok(new { count = items.Count, dataWH = dataWH ?? false, items });
        });
    }

    private static string GetActor(ClaimsPrincipal user) =>
        user.Identity?.Name ?? user.FindFirst("email")?.Value ?? user.FindFirst("sub")?.Value ?? "system";
}

public record WhMstMinInvItemDto(string? ModelCode, string? SpecCode, decimal? QtyInv, string? FlagActive);
public record WhMstMinInvCreateMultiDto(List<WhMstMinInvItemDto>? Items);
public record WhMstMinInvUpdateDto(string? ModelCode, string? SpecCode, decimal? QtyInv, string? FlagActive);
public record WhAutoMapStepDto(string? ATMVNo, string? Step, bool? KeepLock);
public record WhCarVinPairDto(string? CarId, string? Vin);
public record WhCarVinMapDto(List<WhCarVinPairDto>? Items);
public record WhCarRankingDto(string? CarId, string? MapVINRanking);
public record WhCarIdListDto(List<string>? CarIds);
public record WhFakeVinStageDto(string? VINPlan, string? ModelCode, string? SpecCode, string? ColorCode, string? DealerCode, string? StorageCode, string? RefNo, DateTime? CQStartDate, DateTime? ExpectedDate);
public record WhRearCBTranspReqCarDto(string? Vin, string? StoRearCBNo, string? StorageCodeTo);
public record WhRearCBTranspReqCreateDto(string? TranspReqNo, string? TransporterCode, string? TransportContractNo, string? DealerCode, List<WhRearCBTranspReqCarDto>? Cars);
public record WhUnmapRecoverDto(string? GpsDvNo, string? StorageCode);

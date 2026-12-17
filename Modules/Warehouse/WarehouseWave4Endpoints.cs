using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using MiniHTC.Data;
using MiniHTC.Models;

namespace MiniHTC.Services;

/// <summary>
/// Endpoints Wave 4 cho Module Warehouse (12 màn hình Kho / Auto-MapVIN / StoFGPS / Pivot Storage-Transport canonical từ 2010.HTC).
/// Tách hoàn toàn khỏi Program.cs (0 dòng sửa Program.cs) — chỉ nối 1 dòng từ WarehouseModuleEndpoints.MapWarehouseModuleEndpoints.
/// Toàn bộ route dùng chung AppDbContext (SQLite + PostgreSQL), lọc trước .Take(500), không SumAsync decimal, transaction + RollbackAsync + ChangeTracker.Clear().
/// </summary>
public static class WarehouseWave4Endpoints
{
    public static void MapWarehouseWave4Endpoints(this WebApplication app)
    {
        var g = app.MapGroup("/api/wh").RequireAuthorization();

        // ===== 1. Tạo mới Định mức tồn tối thiểu (port 1:1 Frm_St_MinInvBalance_Add.cs — St_MinInvBalance_AddX) =====
        g.MapGet("/st-mininvbalance/add-lookups", async (AppDbContext db, ITenantContext t) =>
        {
            var specs = await db.CarSpecs
                .Where(s => s.OrgId == t.OrgId && s.FlagActive == "1")
                .OrderBy(s => s.ModelCode).ThenBy(s => s.SpecCode)
                .Select(s => new { s.SpecCode, s.SpecDesc, s.ModelCode })
                .ToListAsync();

            var dealers = await db.Dealers
                .Where(d => d.OrgId == t.OrgId && d.FlagActive == "1")
                .OrderBy(d => d.DealerCode)
                .Select(d => new { d.DealerCode, d.DealerName })
                .ToListAsync();

            var now = DateTime.Now;
            var suggestedNo = "MIN" + now.ToString("yyMMddHHmmss");
            while (await db.MinInvBalances.AnyAsync(x => x.OrgId == t.OrgId && x.StMinInvNo == suggestedNo))
                suggestedNo = "MIN" + now.ToString("yyMMddHHmmss") + Random.Shared.Next(10, 99);

            return Results.Ok(new { suggestedNo, specs, dealers });
        });

        g.MapPost("/st-mininvbalance/add", async (WhMinInvAddDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            if (dto.TotalQty <= 0)
                return Results.BadRequest(new { error = "Tổng số lượng tồn tối thiểu phải > 0.", code = "ErrHTC.St_MinInvBalance_Add_InvalidTotalQty" });

            var allDealer = (dto.FlagAllDealer ?? "0").Trim() == "1" ? "1" : "0";
            var specs = (dto.Specs ?? new()).Select(x => (x ?? "").Trim().ToUpperInvariant()).Where(x => x.Length > 0).Distinct().ToList();
            var dealers = (dto.Dealers ?? new()).Select(x => (x ?? "").Trim().ToUpperInvariant()).Where(x => x.Length > 0).Distinct().ToList();

            if (specs.Count == 0)
                return Results.BadRequest(new { error = "Chưa chọn Spec xe nào.", code = "ErrHTC.St_MinInvBalance_Add_Input_MinInvBalanceSpecTblInvalid" });
            if (allDealer == "0" && dealers.Count == 0)
                return Results.BadRequest(new { error = "Chưa chọn Đại lý áp dụng (hoặc bật Toàn bộ đại lý).", code = "ErrHTC.St_MinInvBalance_Add_Input_MinInvBalanceDealerTblInvalid" });

            var specMap = await db.CarSpecs
                .Where(s => s.OrgId == t.OrgId && specs.Contains(s.SpecCode))
                .ToDictionaryAsync(s => s.SpecCode, StringComparer.OrdinalIgnoreCase);
            foreach (var sp in specs)
            {
                if (!specMap.TryGetValue(sp, out var spEnt))
                    return Results.BadRequest(new { error = $"Mã Spec '{sp}' không tồn tại.", code = "ErrHTC.CommonAppData_MstCarSpecNotFound", specCode = sp });
                if (spEnt.FlagActive != "1")
                    return Results.BadRequest(new { error = $"Mã Spec '{sp}' đang ngưng hoạt động.", code = "ErrHTC.CommonAppData_InvalidFlagActiveMstCarSpecNotMatch", specCode = sp });
            }

            if (allDealer == "0")
            {
                var dealerMap = await db.Dealers
                    .Where(d => d.OrgId == t.OrgId && dealers.Contains(d.DealerCode))
                    .ToDictionaryAsync(d => d.DealerCode, StringComparer.OrdinalIgnoreCase);
                foreach (var dl in dealers)
                {
                    if (!dealerMap.TryGetValue(dl, out var dlEnt))
                        return Results.BadRequest(new { error = $"Mã Đại lý '{dl}' không tồn tại.", code = "ErrHTC.CommonAppData_MstDealerNotFound", dealerCode = dl });
                    if (dlEnt.FlagActive != "1")
                        return Results.BadRequest(new { error = $"Mã Đại lý '{dl}' đang ngưng hoạt động.", code = "ErrHTC.CommonAppData_InvalidFlagActiveMstDealerNotMatch", dealerCode = dl });
                }
            }

            var conflict = await FindMinInvRuleConflictW4Async(db, t.OrgId, specs, allDealer, dealers);
            if (conflict is not null)
                return Results.BadRequest(new
                {
                    error = $"Spec '{conflict.Value.SpecCode}' + Đại lý '{conflict.Value.DealerCode}' đã tồn tại ở định mức '{conflict.Value.ExistingNo}'.",
                    code = "ErrHTC.St_MinInvBalance_Add_MapSpecCodeAndDealerExisted",
                    specCode = conflict.Value.SpecCode,
                    dealerCode = conflict.Value.DealerCode,
                    existingNo = conflict.Value.ExistingNo
                });

            var now = DateTime.Now;
            var who = GetActor(user);
            var stNo = (dto.StMinInvNo ?? "").Trim().ToUpperInvariant();
            if (stNo.Length == 0)
            {
                stNo = "MIN" + now.ToString("yyMMddHHmmss");
                while (await db.MinInvBalances.AnyAsync(x => x.OrgId == t.OrgId && x.StMinInvNo == stNo))
                    stNo = "MIN" + now.ToString("yyMMddHHmmss") + Random.Shared.Next(10, 99);
            }
            else if (await db.MinInvBalances.AnyAsync(x => x.OrgId == t.OrgId && x.StMinInvNo == stNo))
            {
                return Results.BadRequest(new { error = $"Số định mức '{stNo}' đã tồn tại.", code = "ErrHTC.St_MinInvBalance_CheckDB_StMinInvExist", stMinInvNo = stNo });
            }

            await using var tx = await db.Database.BeginTransactionAsync();
            try
            {
                db.MinInvBalances.Add(new MinInvBalance
                {
                    OrgId = t.OrgId,
                    StMinInvNo = stNo,
                    TotalQty = dto.TotalQty,
                    FlagAllDealer = allDealer,
                    CreateDTime = now,
                    CreateBy = who,
                    Remark = dto.Remark,
                    FlagActive = "1",
                    LogLUDateTime = now,
                    LogLUBy = who,
                    SpecMix = string.Join(",", specs),
                    DealerList = allDealer == "1" ? "" : string.Join(",", dealers),
                    UpdatedAt = now
                });

                foreach (var sp in specs)
                {
                    db.StMinInvBalanceSpecs.Add(new StMinInvBalanceSpec
                    {
                        OrgId = t.OrgId,
                        StMinInvNo = stNo,
                        SpecCode = sp,
                        LogLUDateTime = now,
                        LogLUBy = who
                    });
                }

                if (allDealer == "0")
                {
                    foreach (var dl in dealers)
                    {
                        db.StMinInvBalanceDealers.Add(new StMinInvBalanceDealer
                        {
                            OrgId = t.OrgId,
                            StMinInvNo = stNo,
                            DealerCode = dl,
                            LogLUDateTime = now,
                            LogLUBy = who
                        });
                    }
                }

                await db.SaveChangesAsync();
                await tx.CommitAsync();
            }
            catch
            {
                await tx.RollbackAsync();
                db.ChangeTracker.Clear();
                throw;
            }

            return Results.Ok(new
            {
                stMinInvNo = stNo,
                totalQty = dto.TotalQty,
                flagAllDealer = allDealer,
                flagActive = "1",
                specCount = specs.Count,
                dealerCount = allDealer == "1" ? 0 : dealers.Count,
                specs,
                dealers
            });
        });

        // ===== 2. Tỷ lệ phân bổ Map VIN theo kho toàn quốc (port 1:1 FrmAuto_MapVIN_StorageRate.cs — Auto_MapVIN_StorageRate) =====
        g.MapGet("/auto-mapvin-storage-rates/lookups", async (AppDbContext db, ITenantContext t) =>
        {
            var storages = await db.Storages
                .Where(s => s.OrgId == t.OrgId && s.FlagActive == "1")
                .OrderBy(s => s.StorageCode)
                .Select(s => new { s.StorageCode, s.StorageName })
                .ToListAsync();

            var models = await db.CarModelStds
                .Where(m => m.OrgId == t.OrgId && m.FlagActive == "1")
                .OrderBy(m => m.ModelCode)
                .Select(m => new { m.ModelCode, m.ModelName })
                .ToListAsync();

            var specs = await db.CarSpecs
                .Where(s => s.OrgId == t.OrgId && s.FlagActive == "1")
                .OrderBy(s => s.ModelCode).ThenBy(s => s.SpecCode)
                .Select(s => new { s.ModelCode, s.SpecCode, s.SpecDesc })
                .ToListAsync();

            var colorExts = (await db.MstCarColors
                .Where(c => c.OrgId == t.OrgId && c.FlagActive == "1" && c.ColorExtCode != null && c.ColorExtCode != "")
                .OrderBy(c => c.ModelCode).ThenBy(c => c.ColorExtCode)
                .Select(c => new { c.ModelCode, c.ColorExtCode, c.ColorExtName, c.ColorExtNameVN })
                .ToListAsync())
                .GroupBy(c => (c.ModelCode ?? "") + "|#|" + (c.ColorExtCode ?? ""))
                .Select(grp => grp.First())
                .ToList();

            return Results.Ok(new { storages, models, specs, colorExts });
        });

        g.MapGet("/auto-mapvin-storage-rates", async (
            AppDbContext db, ITenantContext t,
            string? storageCode, string? modelCode, string? specCode, string? colorExtCode,
            int? page, int? pageSize) =>
        {
            var q = db.AutoMapVinStorageRates.Where(r => r.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(storageCode))
            {
                var sc = storageCode.Trim().ToUpperInvariant();
                q = q.Where(r => r.StorageCode == sc);
            }
            if (!string.IsNullOrWhiteSpace(modelCode))
            {
                var mc = modelCode.Trim().ToUpperInvariant();
                q = q.Where(r => r.ModelCode == mc);
            }
            if (!string.IsNullOrWhiteSpace(specCode))
            {
                var sp = specCode.Trim().ToUpperInvariant();
                q = q.Where(r => r.SpecCode == sp);
            }
            if (!string.IsNullOrWhiteSpace(colorExtCode))
            {
                var ce = colorExtCode.Trim().ToUpperInvariant();
                q = q.Where(r => r.ColorExtCode == ce);
            }

            var total = await q.CountAsync();
            var pg = Math.Max(1, page ?? 1);
            var ps = Math.Clamp(pageSize ?? 50, 1, 500);
            var rows = await q
                .OrderBy(r => r.StorageCode).ThenBy(r => r.ModelCode).ThenBy(r => r.SpecCode).ThenBy(r => r.ColorExtCode)
                .Skip((pg - 1) * ps)
                .Take(ps)
                .AsNoTracking().ToListAsync();

            var models = (await db.CarModelStds.Where(m => m.OrgId == t.OrgId).Select(m => new { m.ModelCode, m.ModelName }).ToListAsync())
                .GroupBy(m => m.ModelCode, StringComparer.OrdinalIgnoreCase).ToDictionary(grp => grp.Key, grp => grp.First().ModelName, StringComparer.OrdinalIgnoreCase);
            var specs = (await db.CarSpecs.Where(s => s.OrgId == t.OrgId).Select(s => new { s.ModelCode, s.SpecCode, s.SpecDesc }).ToListAsync())
                .GroupBy(s => (s.ModelCode ?? "") + "|#|" + s.SpecCode, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(grp => grp.Key, grp => grp.First().SpecDesc, StringComparer.OrdinalIgnoreCase);
            // Distinct (ModelCode, ColorExtCode) trước khi join để không nở dòng theo màu nội thất
            var colors = (await db.MstCarColors.Where(c => c.OrgId == t.OrgId)
                    .Select(c => new { c.ModelCode, c.ColorExtCode, c.ColorExtName, c.ColorExtNameVN }).ToListAsync())
                .GroupBy(c => (c.ModelCode ?? "") + "|#|" + (c.ColorExtCode ?? ""), StringComparer.OrdinalIgnoreCase)
                .ToDictionary(grp => grp.Key, grp => grp.First(), StringComparer.OrdinalIgnoreCase);

            var items = rows.Select((r, idx) =>
            {
                models.TryGetValue(r.ModelCode, out var mn);
                specs.TryGetValue(r.ModelCode + "|#|" + r.SpecCode, out var sd);
                colors.TryGetValue(r.ModelCode + "|#|" + r.ColorExtCode, out var cc);
                return new
                {
                    index = (pg - 1) * ps + idx + 1,
                    r.Id,
                    r.StorageCode,
                    r.ModelCode,
                    modelName = mn,
                    r.SpecCode,
                    specDescription = sd,
                    r.ColorExtCode,
                    colorExtName = cc?.ColorExtName,
                    colorExtNameVN = cc?.ColorExtNameVN,
                    r.MBVal,
                    r.MTVal,
                    r.MNVal,
                    r.LogLUDateTime,
                    r.LogLUBy
                };
            }).ToList();

            return Results.Ok(new { total, page = pg, pageSize = ps, count = items.Count, items });
        });

        g.MapPost("/auto-mapvin-storage-rates/save", async (
            WhAutoMapVinStorageRateSaveDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            if (dto.Rows is null)
                return Results.BadRequest(new { error = "Thiếu bảng dữ liệu tỷ lệ phân bổ theo kho.", code = "ErrHTC.Auto_MapVIN_StorageRate_Save_Input_Auto_MapVIN_StorageRateTblNotFound" });

            var isDelete = (dto.FlagIsDelete ?? "0").Trim() == "1";
            var storages = (await db.Storages.Where(s => s.OrgId == t.OrgId).Select(s => s.StorageCode).ToListAsync()).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var models = (await db.CarModelStds.Where(m => m.OrgId == t.OrgId).Select(m => m.ModelCode).ToListAsync()).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var specKeys = (await db.CarSpecs.Where(s => s.OrgId == t.OrgId).Select(s => new { s.ModelCode, s.SpecCode }).ToListAsync())
                .Select(s => (s.ModelCode ?? "") + "|#|" + s.SpecCode).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var colorKeys = (await db.MstCarColors.Where(c => c.OrgId == t.OrgId).Select(c => new { c.ModelCode, c.ColorExtCode }).ToListAsync())
                .Select(c => (c.ModelCode ?? "") + "|#|" + (c.ColorExtCode ?? "")).ToHashSet(StringComparer.OrdinalIgnoreCase);

            var normalized = new List<(string StorageCode, string ModelCode, string SpecCode, string ColorExtCode, decimal MBVal, decimal MTVal, decimal MNVal)>();
            foreach (var r in dto.Rows)
            {
                var sc = (r.StorageCode ?? "").Trim().ToUpperInvariant();
                var mc = (r.ModelCode ?? "").Trim().ToUpperInvariant();
                var sp = (r.SpecCode ?? "").Trim().ToUpperInvariant();
                var ce = (r.ColorExtCode ?? "").Trim().ToUpperInvariant();
                if (!storages.Contains(sc))
                    return Results.BadRequest(new { error = $"Mã kho '{sc}' không hợp lệ.", code = "ErrHTC.Auto_MapVIN_StorageRate_Save_InvalidStorageCode", storageCode = sc });
                if (!models.Contains(mc))
                    return Results.BadRequest(new { error = $"Mã Model '{mc}' không hợp lệ.", code = "ErrHTC.Auto_MapVIN_StorageRate_Save_InvalidModelCode", modelCode = mc });
                if (!specKeys.Contains(mc + "|#|" + sp))
                    return Results.BadRequest(new { error = $"Mã Spec '{sp}' không khớp Model '{mc}'.", code = "ErrHTC.Auto_MapVIN_StorageRate_Save_InvalidSpecCode", modelCode = mc, specCode = sp });
                if (!colorKeys.Contains(mc + "|#|" + ce))
                    return Results.BadRequest(new { error = $"Mã màu ngoại thất '{ce}' không khớp Model '{mc}'.", code = "ErrHTC.Auto_MapVIN_StorageRate_Save_InvalidColorExtCode", modelCode = mc, colorExtCode = ce });

                var mb = r.MBVal ?? 0m;
                var mt = r.MTVal ?? 0m;
                var mn = r.MNVal ?? 0m;
                if (!isDelete && (mb < 0m || mt < 0m || mn < 0m || mb + mt + mn != 100m))
                    return Results.BadRequest(new
                    {
                        error = "Tỷ lệ MB/MT/MN phải >= 0 và có tổng bằng 100% (zTemp.0.20.MapVIN.cs:77525).",
                        code = "ErrHTC.Auto_MapVIN_StorageRate_Save_InvalidValue",
                        mb, mt, mn, sum = mb + mt + mn
                    });
                normalized.Add((sc, mc, sp, ce, mb, mt, mn));
            }

            var who = GetActor(user);
            var now = DateTime.Now;
            var keySet = normalized.Select(x => (x.StorageCode, x.ModelCode, x.SpecCode, x.ColorExtCode)).ToHashSet();

            await using var tx = await db.Database.BeginTransactionAsync();
            try
            {
                var existing = await db.AutoMapVinStorageRates.Where(x => x.OrgId == t.OrgId).ToListAsync();
                var toDelete = existing.Where(x => keySet.Contains((x.StorageCode.ToUpperInvariant(), x.ModelCode.ToUpperInvariant(), x.SpecCode.ToUpperInvariant(), x.ColorExtCode.ToUpperInvariant()))).ToList();
                db.AutoMapVinStorageRates.RemoveRange(toDelete);

                var inserted = 0;
                if (!isDelete)
                {
                    foreach (var item in normalized)
                    {
                        db.AutoMapVinStorageRates.Add(new AutoMapVinStorageRate
                        {
                            OrgId = t.OrgId,
                            StorageCode = item.StorageCode,
                            ModelCode = item.ModelCode,
                            SpecCode = item.SpecCode,
                            ColorExtCode = item.ColorExtCode,
                            MBVal = item.MBVal,
                            MTVal = item.MTVal,
                            MNVal = item.MNVal,
                            LogLUDateTime = now,
                            LogLUBy = who
                        });
                        inserted++;
                    }
                }

                await db.SaveChangesAsync();
                await tx.CommitAsync();
                return Results.Ok(new { flagIsDelete = isDelete ? "1" : "0", deleted = toDelete.Count, inserted });
            }
            catch
            {
                await tx.RollbackAsync();
                db.ChangeTracker.Clear();
                throw;
            }
        });

        // ===== 3. Kho ảo chia nguồn Map VIN tự động (port 1:1 FrmMst_Kho_Ao_MapVin.cs — Mst_MapVINSupplyDistributionSum) =====
        g.MapGet("/mst-kho-ao-mapvin", async (
            AppDbContext db, ITenantContext t, string? q, string? flagActive, int? page, int? pageSize) =>
        {
            var query = db.MapVinSupplyDistSums.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(q))
            {
                var pat = LikePattern(q);
                query = query.Where(x => EF.Functions.Like(x.SPDBSCode, pat, "\\")
                    || (x.SPDBSName != null && EF.Functions.Like(x.SPDBSName, pat, "\\")));
            }
            if (!string.IsNullOrWhiteSpace(flagActive))
            {
                var fa = flagActive.Trim();
                query = query.Where(x => x.FlagActive == fa);
            }

            var total = await query.CountAsync();
            var pg = Math.Max(1, page ?? 1);
            var ps = Math.Clamp(pageSize ?? 50, 1, 500);
            var items = await query
                .OrderBy(x => x.SPDBSCode)
                .Skip((pg - 1) * ps)
                .Take(ps)
                .Select(x => new
                {
                    x.Id,
                    x.SPDBSCode,
                    x.SPDBSName,
                    x.FlagActive,
                    x.LogLUDateTime,
                    x.LogLUBy
                })
                .ToListAsync();

            return Results.Ok(new { total, page = pg, pageSize = ps, count = items.Count, items });
        });

        g.MapPost("/mst-kho-ao-mapvin", async (
            WhKhoAoMapVinCreateDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            var code = (dto.SPDBSCode ?? "").Trim().ToUpperInvariant();
            if (code.Length == 0)
                return Results.BadRequest(new { error = "Mã nhóm kho ảo (SPDBSCode) không được để trống.", code = "ErrHTC.CommonSaveMasterData" });

            var existed = await db.MapVinSupplyDistSums.AnyAsync(x => x.OrgId == t.OrgId && x.SPDBSCode == code);
            if (existed)
                return Results.BadRequest(new { error = $"Mã nhóm kho ảo '{code}' đã tồn tại.", code = "ErrHTC.Mst_MapVINSupplyDistributionSum_CheckDB_MapVINSupplyDistributionSumNotExist", spdbsCode = code });

            var flag = (dto.FlagActive ?? "1").Trim();
            if (flag != "0" && flag != "1")
                return Results.BadRequest(new { error = "FlagActive chỉ nhận '0' hoặc '1'.", code = "ErrHTC.Mst_MapVINSupplyDistributionSum_CheckDB_InvalidFlagActiveNotMatch" });

            var ent = new MapVinSupplyDistSum
            {
                OrgId = t.OrgId,
                SPDBSCode = code,
                SPDBSName = (dto.SPDBSName ?? "").Trim(),
                FlagActive = flag,
                LogLUDateTime = DateTime.Now,
                LogLUBy = GetActor(user)
            };
            db.MapVinSupplyDistSums.Add(ent);
            await db.SaveChangesAsync();
            return Results.Ok(new { ent.Id, ent.SPDBSCode, ent.SPDBSName, ent.FlagActive, ent.LogLUDateTime, ent.LogLUBy });
        });

        // Partial PUT anti-wipe: SPDBSCode bất biến, chỉ sửa SPDBSName / FlagActive
        g.MapPut("/mst-kho-ao-mapvin/{spdbsCode}", async (
            string spdbsCode, WhKhoAoMapVinUpdateDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            var key = (spdbsCode ?? "").Trim().ToUpperInvariant();
            var ent = await db.MapVinSupplyDistSums.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.SPDBSCode == key);
            if (ent is null)
                return Results.NotFound(new { error = $"Không tìm thấy kho ảo '{key}'.", code = "ErrHTC.Mst_MapVINSupplyDistributionSum_CheckDB_MapVINSupplyDistributionSumNotFound", spdbsCode = key });

            if (dto.SPDBSName is not null)
                ent.SPDBSName = dto.SPDBSName.Trim();
            if (dto.FlagActive is not null)
            {
                var fa = dto.FlagActive.Trim();
                if (fa != "0" && fa != "1")
                    return Results.BadRequest(new { error = "FlagActive chỉ nhận '0' hoặc '1'.", code = "ErrHTC.Mst_MapVINSupplyDistributionSum_CheckDB_InvalidFlagActiveNotMatch" });
                ent.FlagActive = fa;
            }
            ent.LogLUDateTime = DateTime.Now;
            ent.LogLUBy = GetActor(user);
            await db.SaveChangesAsync();

            return Results.Ok(new { ent.Id, ent.SPDBSCode, ent.SPDBSName, ent.FlagActive, ent.LogLUDateTime, ent.LogLUBy });
        });

        // ===== 4. Cấu hình Cầu Map VIN tự động (port 1:1 FrmMngConfig_MapVINCarCarInput.cs + FrmConfig_MapVINCarCarInput.cs) =====
        g.MapGet("/config-mapvin-carinput/lookups", async (AppDbContext db, ITenantContext t) =>
        {
            var models = await db.CarModelStds
                .Where(m => m.OrgId == t.OrgId && m.FlagActive == "1")
                .OrderBy(m => m.ModelCode)
                .Select(m => new { m.ModelCode, m.ModelName })
                .ToListAsync();

            var paymentTypes = await db.Masters
                .Where(m => m.OrgId == t.OrgId && m.Status == "1" && (m.Category == "DlrCtr_PaymentType" || m.Category == "PaymentType"))
                .OrderBy(m => m.Code)
                .Select(m => new { code = m.Code, name = m.Name })
                .ToListAsync();

            var now = DateTime.Now;
            var suggestedCode = "CFG" + now.ToString("yyMMddHHmmss");
            while (await db.ConfigMapVinCarCarInputs.AnyAsync(x => x.OrgId == t.OrgId && x.CfgATMVIpCode == suggestedCode))
                suggestedCode = "CFG" + now.ToString("yyMMddHHmmss") + Random.Shared.Next(10, 99);

            return Results.Ok(new { suggestedCode, models, paymentTypes });
        });

        g.MapGet("/config-mapvin-carinput", async (
            AppDbContext db, ITenantContext t,
            string? cfgATMVIpCode, string? modelCode, string? flagActive, DateTime? effDateFrom, DateTime? effDateTo,
            int? page, int? pageSize) =>
        {
            var q = db.ConfigMapVinCarCarInputs.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(cfgATMVIpCode))
            {
                var c = cfgATMVIpCode.Trim().ToUpperInvariant();
                q = q.Where(x => x.CfgATMVIpCode == c);
            }
            if (!string.IsNullOrWhiteSpace(modelCode))
            {
                var m = modelCode.Trim().ToUpperInvariant();
                q = q.Where(x => x.ModelCode == m);
            }
            if (!string.IsNullOrWhiteSpace(flagActive))
            {
                var fa = flagActive.Trim();
                q = q.Where(x => x.FlagActive == fa);
            }
            if (effDateFrom.HasValue)
                q = q.Where(x => x.EffDateStart >= effDateFrom.Value.Date);
            if (effDateTo.HasValue)
                q = q.Where(x => x.EffDateStart <= effDateTo.Value.Date);

            var total = await q.CountAsync();
            var pg = Math.Max(1, page ?? 1);
            var ps = Math.Clamp(pageSize ?? 50, 1, 500);
            var headers = await q
                .OrderBy(x => x.ModelCode).ThenByDescending(x => x.EffDateStart)
                .Skip((pg - 1) * ps)
                .Take(ps)
                .AsNoTracking().ToListAsync();

            var codes = headers.Select(h => h.CfgATMVIpCode).Distinct().ToList();
            var dtls = await db.ConfigMapVinCarCarInputDtls
                .Where(d => d.OrgId == t.OrgId && codes.Contains(d.CfgATMVIpCode))
                .AsNoTracking().ToListAsync();

            var items = headers.Select(h => new
            {
                h.Id,
                h.CfgATMVIpCode,
                h.ModelCode,
                h.EffDateStart,
                h.EffDateEnd,
                h.CreateDTime,
                h.CreateBy,
                h.FlagActive,
                h.LogLUDateTime,
                h.LogLUBy,
                lineCount = dtls.Count(d => d.CfgATMVIpCode == h.CfgATMVIpCode && d.ModelCode == h.ModelCode)
            }).ToList();

            return Results.Ok(new { total, page = pg, pageSize = ps, count = items.Count, items });
        });

        g.MapGet("/config-mapvin-carinput/{code}/{model}", async (string code, string model, AppDbContext db, ITenantContext t) =>
        {
            var cKey = (code ?? "").Trim().ToUpperInvariant();
            var mKey = (model ?? "").Trim().ToUpperInvariant();
            var h = await db.ConfigMapVinCarCarInputs.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.CfgATMVIpCode == cKey && x.ModelCode == mKey);
            if (h is null)
                return Results.NotFound(new { error = $"Không tìm thấy cấu hình '{cKey}' / '{mKey}'.", code = "ErrHTC.Config_MapVINCarCarInput_CheckDB_CfgATMVIpCodeNotFound" });

            var lines = await db.ConfigMapVinCarCarInputDtls
                .Where(d => d.OrgId == t.OrgId && d.CfgATMVIpCode == cKey && d.ModelCode == mKey)
                .OrderBy(d => d.DCPType)
                .Select(d => new
                {
                    d.Id,
                    d.DCPType,
                    d.ValPmtDepositPercentFrom,
                    d.ValPmtDepositPercentTo,
                    d.FlagIsExistGuarantee,
                    d.FlagActive,
                    d.LogLUDateTime,
                    d.LogLUBy
                })
                .AsNoTracking().ToListAsync();

            return Results.Ok(new { header = h, count = lines.Count, lines });
        });

        g.MapPost("/config-mapvin-carinput", async (
            WhConfigMapVinCarInputAddDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            var cfgCode = (dto.CfgATMVIpCode ?? "").Trim().ToUpperInvariant();
            if (cfgCode.Length == 0)
                return Results.BadRequest(new { error = "Chưa có mã thiết lập CfgATMVIpCode.", code = "ErrHTC.Config_MapVINCarCarInput_Add" });

            var modelsInput = (dto.ModelCodes ?? new()).Select(x => (x ?? "").Trim().ToUpperInvariant()).Where(x => x.Length > 0).Distinct().ToList();
            if (modelsInput.Count == 0 && !string.IsNullOrWhiteSpace(dto.ModelCode))
                modelsInput.Add(dto.ModelCode.Trim().ToUpperInvariant());
            if (modelsInput.Count == 0)
                return Results.BadRequest(new { error = "Chưa chọn Model xe áp dụng.", code = "ErrHTC.CommonAppData_MstCarModelNotFound" });

            if (dto.EffDateStart is null)
                return Results.BadRequest(new { error = "Ngày bắt đầu hiệu lực không được để trống.", code = "ErrHTC.Config_MapVINCarCarInput_Add_InvalidEffDateStart" });

            var effStart = dto.EffDateStart.Value.Date;
            var sysToday = DateTime.Now.Date;
            if (effStart < sysToday.AddDays(1))
                return Results.BadRequest(new
                {
                    error = "Ngày bắt đầu hiệu lực phải từ ngày mai trở đi (guard nguồn dtimeSys.AddDays(1)).",
                    code = "ErrHTC.Config_MapVINCarCarInput_Add_InvalidEffDateStartAfterSysDate",
                    effDateStart = effStart,
                    minAllowed = sysToday.AddDays(1)
                });

            var lines = (dto.Lines ?? new()).Where(l => !string.IsNullOrWhiteSpace(l.DCPType)).ToList();
            if (lines.Count == 0)
                return Results.BadRequest(new { error = "Phải có ít nhất 1 dòng loại thanh toán trong cấu hình.", code = "ErrHTC.Config_MapVINCarCarInput_Add_Input_MapVINCarCarInputDtlNotFound" });

            var validPaymentTypes = (await db.Masters
                    .Where(m => m.OrgId == t.OrgId && m.Status == "1" && (m.Category == "DlrCtr_PaymentType" || m.Category == "PaymentType"))
                    .Select(m => m.Code)
                    .ToListAsync())
                .ToHashSet(StringComparer.OrdinalIgnoreCase);

            foreach (var l in lines)
            {
                var dcp = l.DCPType!.Trim().ToUpperInvariant();
                if (validPaymentTypes.Count > 0 && !validPaymentTypes.Contains(dcp))
                    return Results.BadRequest(new { error = $"Loại thanh toán '{dcp}' không tồn tại trong DlrCtr_PaymentType.", code = "ErrHTC.Config_MapVINCarCarInput_Add_Input_MapVINCarCarInputDtlInvalid", dcpType = dcp });
                if (l.ValPmtDepositPercentFrom < 0m || l.ValPmtDepositPercentFrom > 100m
                    || l.ValPmtDepositPercentTo < 0m || l.ValPmtDepositPercentTo > 100m)
                    return Results.BadRequest(new { error = "Tỷ lệ đặt cọc phải nằm trong [0, 100].", code = "ErrHTC.Config_MapVINCarCarInput_Add_InvalidValue" });
                var gFlag = (l.FlagIsExistGuarantee ?? "0").Trim();
                if (gFlag != "0" && gFlag != "1")
                    return Results.BadRequest(new { error = "FlagIsExistGuarantee chỉ nhận '0' hoặc '1'.", code = "ErrHTC.Config_MapVINCarCarInput_Add_InvalidValue" });
            }

            var modelEntities = await db.CarModelStds
                .Where(m => m.OrgId == t.OrgId && modelsInput.Contains(m.ModelCode))
                .ToDictionaryAsync(m => m.ModelCode, StringComparer.OrdinalIgnoreCase);

            foreach (var mc in modelsInput)
            {
                if (!modelEntities.TryGetValue(mc, out var mEnt))
                    return Results.BadRequest(new { error = $"Model '{mc}' không tồn tại.", code = "ErrHTC.CommonAppData_MstCarModelNotFound", modelCode = mc });
                if (mEnt.FlagActive != "1")
                    return Results.BadRequest(new { error = $"Model '{mc}' đang ngưng hoạt động.", code = "ErrHTC.CommonAppData_InvalidFlagActiveMstCarModelNotMatch", modelCode = mc });
                if (await db.ConfigMapVinCarCarInputs.AnyAsync(x => x.OrgId == t.OrgId && x.CfgATMVIpCode == cfgCode && x.ModelCode == mc))
                    return Results.BadRequest(new
                    {
                        error = $"Cấu hình '{cfgCode}' cho Model '{mc}' đã tồn tại.",
                        code = "ErrHTC.Config_MapVINCarCarInput_Add_MoreThanOneCfgATMVIpCodeActive",
                        cfgATMVIpCode = cfgCode,
                        modelCode = mc
                    });
                if (await db.ConfigMapVinCarCarInputs.AnyAsync(x => x.OrgId == t.OrgId && x.ModelCode == mc && x.EffDateStart == effStart && x.FlagActive == "1"))
                    return Results.BadRequest(new
                    {
                        error = $"Model '{mc}' đã có cấu hình hiệu lực từ '{effStart:yyyy-MM-dd}'.",
                        code = "ErrHTC.Config_MapVINCarCarInput_Add_MoreThanOneCfgATMVIpCodeActive",
                        modelCode = mc,
                        effDateStart = effStart
                    });
            }

            var who = GetActor(user);
            var now = DateTime.Now;
            var dateMax = new DateTime(2100, 1, 1);

            await using var tx = await db.Database.BeginTransactionAsync();
            try
            {
                foreach (var mc in modelsInput)
                {
                    db.ConfigMapVinCarCarInputs.Add(new ConfigMapVinCarCarInput
                    {
                        OrgId = t.OrgId,
                        CfgATMVIpCode = cfgCode,
                        ModelCode = mc,
                        EffDateStart = effStart,
                        EffDateEnd = dateMax,
                        CreateDTime = now,
                        CreateBy = who,
                        FlagActive = "1",
                        LogLUDateTime = now,
                        LogLUBy = who
                    });

                    foreach (var l in lines)
                    {
                        db.ConfigMapVinCarCarInputDtls.Add(new ConfigMapVinCarCarInputDtl
                        {
                            OrgId = t.OrgId,
                            CfgATMVIpCode = cfgCode,
                            ModelCode = mc,
                            DCPType = l.DCPType!.Trim().ToUpperInvariant(),
                            ValPmtDepositPercentFrom = l.ValPmtDepositPercentFrom,
                            ValPmtDepositPercentTo = l.ValPmtDepositPercentTo,
                            FlagIsExistGuarantee = (l.FlagIsExistGuarantee ?? "0").Trim(),
                            FlagActive = "1",
                            LogLUDateTime = now,
                            LogLUBy = who
                        });
                    }
                }
                await db.SaveChangesAsync();

                // Dựng lại dây chuyền EffDateEnd cho từng ModelCode theo đúng logic nguồn
                foreach (var mc in modelsInput)
                {
                    var chain = await db.ConfigMapVinCarCarInputs
                        .Where(x => x.OrgId == t.OrgId && x.ModelCode == mc && x.FlagActive == "1")
                        .OrderBy(x => x.EffDateStart)
                        .ToListAsync();
                    for (var i = 0; i + 1 < chain.Count; i++)
                    {
                        if (chain[i + 1].EffDateStart.HasValue)
                            chain[i].EffDateEnd = chain[i + 1].EffDateStart!.Value.AddDays(-1);
                    }
                    if (chain.Count > 0)
                        chain[^1].EffDateEnd = dateMax;
                }

                await db.SaveChangesAsync();
                await tx.CommitAsync();
                return Results.Ok(new { cfgATMVIpCode = cfgCode, models = modelsInput, effDateStart = effStart, effDateEnd = dateMax, lineCount = lines.Count });
            }
            catch
            {
                await tx.RollbackAsync();
                db.ChangeTracker.Clear();
                throw;
            }
        });

        g.MapPost("/config-mapvin-carinput/{code}/{model}/deactivate", async (
            string code, string model, WhDeactivateFlagDto? dto, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            var cKey = (code ?? "").Trim().ToUpperInvariant();
            var mKey = (model ?? "").Trim().ToUpperInvariant();
            var flag = (dto?.FlagActive ?? "0").Trim();
            if (flag != "0")
                return Results.BadRequest(new { error = "Lệnh cập nhật chỉ cho phép chuyển FlagActive = '0' (ngưng hiệu lực).", code = "ErrHTC.Config_MapVINCarCarInput_Update_InvalidValue" });

            var h = await db.ConfigMapVinCarCarInputs.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.CfgATMVIpCode == cKey && x.ModelCode == mKey);
            if (h is null)
                return Results.NotFound(new { error = $"Không tìm thấy cấu hình '{cKey}' / '{mKey}'.", code = "ErrHTC.Config_MapVINCarCarInput_CheckDB_CfgATMVIpCodeNotFound" });

            var who = GetActor(user);
            var now = DateTime.Now;
            await using var tx = await db.Database.BeginTransactionAsync();
            try
            {
                h.FlagActive = "0";
                h.LogLUDateTime = now;
                h.LogLUBy = who;
                var dtls = await db.ConfigMapVinCarCarInputDtls
                    .Where(d => d.OrgId == t.OrgId && d.CfgATMVIpCode == cKey && d.ModelCode == mKey)
                    .ToListAsync();
                foreach (var d in dtls)
                {
                    d.FlagActive = "0";
                    d.LogLUDateTime = now;
                    d.LogLUBy = who;
                }
                await db.SaveChangesAsync();
                await tx.CommitAsync();
                return Results.Ok(new { h.CfgATMVIpCode, h.ModelCode, h.FlagActive, h.LogLUDateTime, h.LogLUBy });
            }
            catch
            {
                await tx.RollbackAsync();
                db.ChangeTracker.Clear();
                throw;
            }
        });

        // ===== 5. Thiết lập Map VIN cho sản phẩm/Spec mới (port 1:1 FrmMstSetUpMapVinForNewProducts.cs + FrmSetUpMapVinForNewProducts.cs) =====
        g.MapGet("/mst-atmv-new-spec/lookups", async (AppDbContext db, ITenantContext t) =>
        {
            var specs = await db.CarSpecs
                .Where(s => s.OrgId == t.OrgId && s.FlagActive == "1")
                .OrderBy(s => s.ModelCode).ThenBy(s => s.SpecCode)
                .Select(s => new { s.ModelCode, s.SpecCode, s.SpecDesc })
                .ToListAsync();
            var modelSet = specs.Select(s => s.ModelCode).Where(m => !string.IsNullOrWhiteSpace(m)).ToHashSet(StringComparer.OrdinalIgnoreCase);

            var models = (await db.CarModelStds
                .Where(m => m.OrgId == t.OrgId && m.FlagActive == "1")
                .OrderBy(m => m.ModelCode)
                .Select(m => new { m.ModelCode, m.ModelName })
                .ToListAsync())
                .Where(m => modelSet.Contains(m.ModelCode))
                .ToList();

            var now = DateTime.Now;
            var suggestedCode = "ATMVNS" + now.ToString("yyMMddHHmmss");
            while (await db.MstAtmvNewSpecs.AnyAsync(x => x.OrgId == t.OrgId && x.ATMVNSCode == suggestedCode))
                suggestedCode = "ATMVNS" + now.ToString("yyMMddHHmmss") + Random.Shared.Next(10, 99);

            return Results.Ok(new { suggestedCode, models, specs });
        });

        g.MapGet("/mst-atmv-new-spec", async (
            AppDbContext db, ITenantContext t, string? atmvnsCode, string? flagActive, int? page, int? pageSize) =>
        {
            var q = db.MstAtmvNewSpecs.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(atmvnsCode))
            {
                var c = atmvnsCode.Trim().ToUpperInvariant();
                q = q.Where(x => x.ATMVNSCode == c);
            }
            if (!string.IsNullOrWhiteSpace(flagActive))
            {
                var fa = flagActive.Trim();
                q = q.Where(x => x.FlagActive == fa);
            }

            var total = await q.CountAsync();
            var pg = Math.Max(1, page ?? 1);
            var ps = Math.Clamp(pageSize ?? 50, 1, 500);
            var headers = await q
                .OrderByDescending(x => x.Id)
                .Skip((pg - 1) * ps)
                .Take(ps)
                .AsNoTracking().ToListAsync();

            var codes = headers.Select(h => h.ATMVNSCode).ToList();
            var dtls = await db.MstAtmvNewSpecDtls
                .Where(d => d.OrgId == t.OrgId && codes.Contains(d.ATMVNSCode))
                .AsNoTracking().ToListAsync();

            var items = headers.Select(h => new
            {
                h.Id,
                h.ATMVNSCode,
                h.CreateDTime,
                h.CreateBy,
                h.FlagActive,
                h.LogLUDateTime,
                h.LogLUBy,
                specCount = dtls.Count(d => d.ATMVNSCode == h.ATMVNSCode)
            }).ToList();

            return Results.Ok(new { total, page = pg, pageSize = ps, count = items.Count, items });
        });

        g.MapGet("/mst-atmv-new-spec/{code}", async (string code, AppDbContext db, ITenantContext t) =>
        {
            var key = (code ?? "").Trim().ToUpperInvariant();
            var h = await db.MstAtmvNewSpecs.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.ATMVNSCode == key);
            if (h is null)
                return Results.NotFound(new { error = $"Không tìm thấy thiết lập '{key}'.", code = "ErrHTC.Mst_ATMV_NewSpec_CheckDB_ATMVNewSpecNotFound" });

            var dtls = await db.MstAtmvNewSpecDtls
                .Where(d => d.OrgId == t.OrgId && d.ATMVNSCode == key)
                .OrderBy(d => d.SpecCode)
                .AsNoTracking().ToListAsync();

            var specs = (await db.CarSpecs.Where(s => s.OrgId == t.OrgId).Select(s => new { s.SpecCode, s.ModelCode, s.SpecDesc }).ToListAsync())
                .GroupBy(s => s.SpecCode, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(grp => grp.Key, grp => grp.First(), StringComparer.OrdinalIgnoreCase);

            var lines = dtls.Select(d =>
            {
                specs.TryGetValue(d.SpecCode, out var sp);
                return new
                {
                    d.Id,
                    d.ATMVNSCode,
                    modelCode = sp?.ModelCode ?? "",
                    d.SpecCode,
                    specDescription = sp?.SpecDesc ?? "",
                    d.QtyMap,
                    d.EffDateStart,
                    d.EffDateEnd,
                    d.LogLUDateTime,
                    d.LogLUBy
                };
            }).ToList();

            return Results.Ok(new { header = h, count = lines.Count, lines });
        });

        g.MapPost("/mst-atmv-new-spec", async (
            WhAtmvNewSpecAddDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            var code = (dto.ATMVNSCode ?? "").Trim().ToUpperInvariant();
            if (code.Length == 0)
                return Results.BadRequest(new { error = "Mã thiết lập ATMVNSCode không được để trống.", code = "ErrHTC.Mst_ATMV_NewSpec_Add" });

            if (await db.MstAtmvNewSpecs.AnyAsync(x => x.OrgId == t.OrgId && x.ATMVNSCode == code))
                return Results.BadRequest(new { error = $"Mã thiết lập '{code}' đã tồn tại.", code = "ErrHTC.Mst_ATMV_NewSpec_CheckDB_ATMVNewSpecExist", atmvnsCode = code });

            var lines = (dto.Lines ?? new()).Where(l => !string.IsNullOrWhiteSpace(l.SpecCode)).ToList();
            if (lines.Count == 0)
                return Results.BadRequest(new { error = "Phải có ít nhất 1 Spec sản phẩm mới.", code = "ErrHTC.Mst_ATMV_NewSpec_Add_Input_ATMVNewSpecDtlNotFound" });

            var specMap = await db.CarSpecs
                .Where(s => s.OrgId == t.OrgId)
                .ToDictionaryAsync(s => s.SpecCode, StringComparer.OrdinalIgnoreCase);

            var normalized = new List<(string SpecCode, DateTime EffDateStart, DateTime EffDateEnd, int QtyMap)>();
            foreach (var l in lines)
            {
                var sp = l.SpecCode!.Trim().ToUpperInvariant();
                if (!specMap.TryGetValue(sp, out var spEnt))
                    return Results.BadRequest(new { error = $"Mã Spec '{sp}' không tồn tại.", code = "ErrHTC.CommonAppData_MstCarSpecNotFound", specCode = sp });
                if (spEnt.FlagActive != "1")
                    return Results.BadRequest(new { error = $"Mã Spec '{sp}' đang ngưng hoạt động.", code = "ErrHTC.CommonAppData_InvalidFlagActiveMstCarSpecNotMatch", specCode = sp });
                if (l.EffDateStart is null)
                    return Results.BadRequest(new { error = $"Spec '{sp}': thiếu ngày bắt đầu hiệu lực.", code = "ErrHTC.Mst_ATMV_NewSpec_Add_InvalidEffDateStart", specCode = sp });
                if (l.EffDateEnd is null)
                    return Results.BadRequest(new { error = $"Spec '{sp}': thiếu ngày kết thúc hiệu lực.", code = "ErrHTC.Mst_ATMV_NewSpec_Add_InvalidEffDateEnd", specCode = sp });
                if (l.EffDateStart.Value.Date > l.EffDateEnd.Value.Date)
                    return Results.BadRequest(new { error = $"Spec '{sp}': ngày bắt đầu không được lớn hơn ngày kết thúc.", code = "ErrHTC.Mst_ATMV_NewSpec_Add_InvalidEffDateEndAfterEffDateStart", specCode = sp });
                if (l.QtyMap <= 0)
                    return Results.BadRequest(new { error = $"Spec '{sp}': QtyMap phải > 0.", code = "ErrHTC.Mst_ATMV_NewSpec_Add_InvalidValue", specCode = sp, qtyMap = l.QtyMap });

                normalized.Add((sp, l.EffDateStart.Value.Date, l.EffDateEnd.Value.Date, l.QtyMap));
            }

            var who = GetActor(user);
            var now = DateTime.Now;
            var oldActiveSpecs = await db.MstAtmvNewSpecs
                .Where(x => x.OrgId == t.OrgId && x.ATMVNSCode != code && x.FlagActive == "1")
                .ToListAsync();

            await using var tx = await db.Database.BeginTransactionAsync();
            try
            {
                // 0.01.Master.cs:458-508: tự tắt FlagActive = '0' cho các mã cũ trước khi ghi bản mới Active = '1'
                foreach (var old in oldActiveSpecs)
                {
                    old.FlagActive = "0";
                    old.LogLUDateTime = now;
                    old.LogLUBy = who;
                }

                db.MstAtmvNewSpecs.Add(new MstAtmvNewSpec
                {
                    OrgId = t.OrgId,
                    ATMVNSCode = code,
                    CreateDTime = now,
                    CreateBy = who,
                    FlagActive = "1",
                    LogLUDateTime = now,
                    LogLUBy = who
                });

                foreach (var n in normalized)
                {
                    db.MstAtmvNewSpecDtls.Add(new MstAtmvNewSpecDtl
                    {
                        OrgId = t.OrgId,
                        ATMVNSCode = code,
                        SpecCode = n.SpecCode,
                        EffDateStart = n.EffDateStart,
                        EffDateEnd = n.EffDateEnd,
                        QtyMap = n.QtyMap,
                        LogLUDateTime = now,
                        LogLUBy = who
                    });
                }

                await db.SaveChangesAsync();
                var activeCnt = await db.MstAtmvNewSpecs.CountAsync(x => x.OrgId == t.OrgId && x.FlagActive == "1");
                if (activeCnt >= 2)
                {
                    await tx.RollbackAsync();
                    db.ChangeTracker.Clear();
                    return Results.BadRequest(new { error = "Tại một thời điểm chỉ được 1 mã thiết lập sản phẩm mới hiệu lực (FlagActive='1').", code = "ErrHTC.Mst_ATMV_NewSpec_Add_MoreThanOneATMVNSCodeActive" });
                }
                await tx.CommitAsync();
                return Results.Ok(new { atmvnsCode = code, flagActive = "1", specCount = normalized.Count });
            }
            catch
            {
                await tx.RollbackAsync();
                db.ChangeTracker.Clear();
                throw;
            }
        });

        g.MapPost("/mst-atmv-new-spec/{code}/deactivate", async (
            string code, WhDeactivateFlagDto? dto, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            var key = (code ?? "").Trim().ToUpperInvariant();
            var h = await db.MstAtmvNewSpecs.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.ATMVNSCode == key);
            if (h is null)
                return Results.NotFound(new { error = $"Không tìm thấy thiết lập '{key}'.", code = "ErrHTC.Mst_ATMV_NewSpec_CheckDB_ATMVNewSpecNotFound" });

            var flag = (dto?.FlagActive ?? "0").Trim();
            if (flag != "0")
                return Results.BadRequest(new { error = "Mst_ATMV_NewSpec_Update chỉ cho phép tắt FlagActive = '0'.", code = "ErrHTC.Mst_ATMV_NewSpec_Update_InvalidFlagActive" });

            h.FlagActive = "0";
            h.LogLUDateTime = DateTime.Now;
            h.LogLUBy = GetActor(user);
            await db.SaveChangesAsync();
            return Results.Ok(new { h.ATMVNSCode, h.FlagActive, h.LogLUDateTime, h.LogLUBy });
        });

        // ===== 6. Chi tiết lượt chạy Map VIN tự động (port 1:1 FrmMapVINDetail.cs — Auto_MapVIN_Get) =====
        g.MapGet("/mapvin-detail", async (
            AppDbContext db, ITenantContext t,
            string? atmvNo, string? atmvType, DateTime? createDate, string? onlyRunning,
            int? page, int? pageSize) =>
        {
            var q = db.AutoMapVins.Where(a => a.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(atmvNo))
            {
                var no = atmvNo.Trim().ToUpperInvariant();
                q = q.Where(a => a.ATMVNo == no);
            }
            if (!string.IsNullOrWhiteSpace(atmvType))
            {
                var tp = atmvType.Trim().ToUpperInvariant();
                q = q.Where(a => a.ATMVType == tp);
            }
            if (createDate.HasValue)
            {
                var d0 = createDate.Value.Date;
                var d1 = d0.AddDays(1);
                q = q.Where(a => a.CreatedAt >= d0 && a.CreatedAt < d1);
            }
            if (onlyRunning == "1")
                q = q.Where(a => a.ProcessDTime == null);

            var total = await q.CountAsync();
            var pg = Math.Max(1, page ?? 1);
            var ps = Math.Clamp(pageSize ?? 50, 1, 500);
            var items = await q
                .OrderByDescending(a => a.ATMVNo)
                .Skip((pg - 1) * ps)
                .Take(ps)
                .Select(a => new
                {
                    a.Id,
                    a.ATMVNo,
                    a.ATMVType,
                    a.ProcessDTime,
                    a.CreatedAt,
                    a.CreatedBy
                })
                .ToListAsync();

            return Results.Ok(new { total, page = pg, pageSize = ps, count = items.Count, items });
        });

        g.MapGet("/mapvin-detail/{atmvNo}", async (string atmvNo, AppDbContext db, ITenantContext t) =>
        {
            var key = (atmvNo ?? "").Trim().ToUpperInvariant();
            var run = await db.AutoMapVins.FirstOrDefaultAsync(a => a.OrgId == t.OrgId && a.ATMVNo == key);
            if (run is null)
                return Results.NotFound(new { error = $"Không tìm thấy lượt chạy '{key}'.", code = "ErrHTC.Auto_MapVIN_Get", atmvNo = key });

            // Lọc chính xác theo ATMVNo (không trộn các lượt chạy khác cùng ngày)
            var mappedCars = await db.CarVinMasters
                .Where(c => c.OrgId == t.OrgId && c.MappedVin != null && c.MappedVin != ""
                    && c.MapVINBy == key)
                .OrderBy(c => c.MapVINRanking ?? "ZZZZZZ").ThenBy(c => c.CarId)
                .Select(c => new
                {
                    c.CarId,
                    c.SOCode,
                    c.DealerCode,
                    c.ModelCode,
                    c.SpecCode,
                    c.ColorCode,
                    c.MappedVin,
                    c.MapVINDate,
                    c.MapVINBy,
                    c.MapVINType,
                    c.MapVINStorage,
                    c.MapVINRanking
                })
                .AsNoTracking().ToListAsync();

            return Results.Ok(new
            {
                run,
                mappedCount = mappedCars.Count,
                Auto_MapVIN_Car_Car = mappedCars.Select(x => new { x.CarId, x.SOCode, x.DealerCode, x.ModelCode, x.SpecCode, x.ColorCode, x.MapVINRanking }),
                Auto_MapVIN_Car_VIN = mappedCars.Select(x => new { VIN = x.MappedVin, x.ModelCode, x.SpecCode, x.ColorCode, x.MapVINStorage, x.MapVINDate }),
                Auto_MapVIN_Car_VINHist = mappedCars,
                Auto_MApVIN_SortApproveDateHist = mappedCars.Where(x => x.MapVINRanking != null).ToList()
            });
        });

        // ===== 7. Báo cáo GPS giao xe sai địa điểm đại lý đăng ký (port 1:1 FrmRptGiaoXeSaiDDDaiLyDangKy.cs — Rpt_CarDeliveryNotAddressDealerRegis_WH_New20181119) =====
        g.MapGet("/reports/giao-xe-sai-dd-dl", async (
            AppDbContext db, ITenantContext t,
            string? dealerCode, string? vin, DateTime? fromDate, DateTime? toDate, bool? dataWH,
            int? page, int? pageSize) =>
        {
            var dlFilter = (dealerCode ?? "").Trim().ToUpperInvariant();
            var vinFilter = (vin ?? "").Trim().ToUpperInvariant();

            var sdmQuery = db.TranspDlvConfirms
                .Where(s => s.OrgId == t.OrgId && s.TranspReqType != "STORAGEREARRANGE" && s.DlvEndGPSDateTime != null);
            if (dlFilter.Length > 0)
                sdmQuery = sdmQuery.Where(s => s.DealerCode == dlFilter);
            if (fromDate.HasValue)
                sdmQuery = sdmQuery.Where(s => s.DlvEndGPSDateTime >= fromDate.Value);
            if (toDate.HasValue)
                sdmQuery = sdmQuery.Where(s => s.DlvEndGPSDateTime <= toDate.Value.Date.AddDays(1).AddSeconds(-1));

            var sdms = await sdmQuery.OrderByDescending(s => s.DlvEndGPSDateTime).AsNoTracking().ToListAsync();
            var dlvNos = sdms.Select(s => s.DlvMinutesNo).Where(n => !string.IsNullOrWhiteSpace(n)).Distinct().ToList();

            var gpsAddrQuery = db.GpsDlvMinutesAddresses
                .Where(g => g.OrgId == t.OrgId && dlvNos.Contains(g.DlvMnNo)
                    && (g.PointRegisCode == null || g.PointRegisCode == "")
                    && (g.GPSStatus == "0" || g.GPSStatus == null));
            if (vinFilter.Length > 0)
            {
                var pat = LikePattern(vinFilter);
                gpsAddrQuery = gpsAddrQuery.Where(g => EF.Functions.Like(g.VIN, pat, "\\"));
            }
            var gpsAddrs = await gpsAddrQuery.AsNoTracking().ToListAsync();

            var stoGpsSet = (await db.GpsInstalls
                .Where(g => g.OrgId == t.OrgId && g.StorageCode == "STOGPS" && g.GpsNo != null)
                .Select(g => g.GpsNo!)
                .ToListAsync())
                .ToHashSet(StringComparer.OrdinalIgnoreCase);

            var dealers = (await db.Dealers.Where(d => d.OrgId == t.OrgId).Select(d => new { d.DealerCode, d.DealerName }).ToListAsync())
                .GroupBy(d => d.DealerCode, StringComparer.OrdinalIgnoreCase).ToDictionary(grp => grp.Key, grp => grp.First().DealerName, StringComparer.OrdinalIgnoreCase);
            var vins = gpsAddrs.Select(g => g.VIN).Distinct().ToList();
            var cvs = (await db.CarVinMasters.Where(c => c.OrgId == t.OrgId && vins.Contains(c.VIN)).AsNoTracking().ToListAsync())
                .GroupBy(c => c.VIN, StringComparer.OrdinalIgnoreCase).ToDictionary(grp => grp.Key, grp => grp.First(), StringComparer.OrdinalIgnoreCase);
            var models = (await db.CarModelStds.Where(m => m.OrgId == t.OrgId).Select(m => new { m.ModelCode, m.ModelName }).ToListAsync())
                .GroupBy(m => m.ModelCode, StringComparer.OrdinalIgnoreCase).ToDictionary(grp => grp.Key, grp => grp.First().ModelName, StringComparer.OrdinalIgnoreCase);
            var specs = (await db.CarSpecs.Where(s => s.OrgId == t.OrgId).Select(s => new { s.SpecCode, s.SpecDesc }).ToListAsync())
                .GroupBy(s => s.SpecCode, StringComparer.OrdinalIgnoreCase).ToDictionary(grp => grp.Key, grp => grp.First().SpecDesc, StringComparer.OrdinalIgnoreCase);
            var colors = (await db.MstCarColors.Where(c => c.OrgId == t.OrgId)
                .Select(c => new { c.ModelCode, c.ColorCode, c.ColorExtName, c.ColorExtNameVN }).ToListAsync())
                .GroupBy(c => $"{c.ModelCode}|{c.ColorCode}", StringComparer.OrdinalIgnoreCase).ToDictionary(grp => grp.Key, grp => grp.First(), StringComparer.OrdinalIgnoreCase);

            var sdmMap = sdms.GroupBy(s => s.DlvMinutesNo, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(grp => grp.Key, grp => grp.First(), StringComparer.OrdinalIgnoreCase);

            var allRows = new List<object>();
            foreach (var gAddr in gpsAddrs)
            {
                if (!sdmMap.TryGetValue(gAddr.DlvMnNo, out var sdm)) continue;
                var gpsNo = (gAddr.GPSDvNo ?? sdm.GPSDvNo ?? "").Trim();
                if (gpsNo.Length == 0 || !stoGpsSet.Contains(gpsNo)) continue;

                var dlCode = sdm.DealerCode ?? gAddr.DealerCode ?? "";
                dealers.TryGetValue(dlCode, out var dlName);
                cvs.TryGetValue(gAddr.VIN, out var cv);
                var mc = cv?.ModelCode ?? "";
                var sc = cv?.SpecCode ?? "";
                var cc = cv?.ColorCode ?? "";
                models.TryGetValue(mc, out var mName);
                specs.TryGetValue(sc, out var sDesc);
                colors.TryGetValue($"{mc}|{cc}", out var col);

                allRows.Add(new
                {
                    dlvMnNo = sdm.DlvMinutesNo,
                    gpsDvNo = gpsNo,
                    dealerCode = dlCode,
                    dealerName = dlName ?? "",
                    vin = gAddr.VIN,
                    modelCode = mc,
                    modelName = mName ?? "",
                    specCode = sc,
                    specDescription = sDesc ?? "",
                    colorCode = cc,
                    colorExtName = col?.ColorExtName ?? "",
                    colorExtNameVN = col?.ColorExtNameVN ?? "",
                    gpsAddress = gAddr.GPSAddress ?? "",
                    mapLongitude = gAddr.MapLongitude,
                    mapLatitude = gAddr.MapLatitude,
                    dlvEndGPSDateTime = sdm.DlvEndGPSDateTime
                });
            }

            var total = allRows.Count;
            var pg = Math.Max(1, page ?? 1);
            var ps = Math.Clamp(pageSize ?? 50, 1, 500);
            var items = allRows.Skip((pg - 1) * ps).Take(ps).ToList();

            return Results.Ok(new { total, page = pg, pageSize = ps, count = items.Count, dataWH = dataWH ?? false, items });
        });

        // ===== 8. Báo cáo GPS xe chuyển sai vùng thị trường chính (port 1:1 FrmRptXeChuyenSaiVungTTChinh.cs — Rpt_CarChangeProvinceWhenDelivery_WH_New20181119) =====
        g.MapGet("/reports/xe-chuyen-sai-vung", async (
            AppDbContext db, ITenantContext t,
            string? dealerCode, string? vin, DateTime? fromDate, DateTime? toDate, bool? dataWH,
            int? page, int? pageSize) =>
        {
            var dlFilter = (dealerCode ?? "").Trim().ToUpperInvariant();
            var vinFilter = (vin ?? "").Trim().ToUpperInvariant();

            var sdmQuery = db.TranspDlvConfirms.Where(h => h.OrgId == t.OrgId && h.DlvEndGPSDateTime != null);
            if (dlFilter.Length > 0) sdmQuery = sdmQuery.Where(h => h.DealerCode == dlFilter);
            if (fromDate.HasValue) sdmQuery = sdmQuery.Where(h => h.DlvEndGPSDateTime >= fromDate.Value);
            if (toDate.HasValue) sdmQuery = sdmQuery.Where(h => h.DlvEndGPSDateTime <= toDate.Value.Date.AddDays(1).AddSeconds(-1));

            var heads = await sdmQuery.OrderByDescending(h => h.DlvEndGPSDateTime).AsNoTracking().ToListAsync();
            var headIds = heads.Select(h => h.Id).ToList();
            var headCars = await db.TranspDlvConfirmCars
                .Where(c => c.OrgId == t.OrgId && headIds.Contains(c.TranspDlvConfirmId))
                .AsNoTracking().ToListAsync();

            var allVins = headCars.Select(c => c.VIN)
                .Where(v => vinFilter.Length == 0 || v.ToUpperInvariant().Contains(vinFilter))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            var gpsInstalls = await db.GpsInstalls
                .Where(g => g.OrgId == t.OrgId && g.StorageCode == "STOGPS" && g.Vin != null && allVins.Contains(g.Vin))
                .AsNoTracking().ToListAsync();
            var changes = await db.RptCarChangeProvinces
                .Where(x => x.OrgId == t.OrgId && allVins.Contains(x.VIN))
                .AsNoTracking().ToListAsync();
            var cars = await db.CarVinMasters
                .Where(c => c.OrgId == t.OrgId && allVins.Contains(c.VIN))
                .AsNoTracking().ToListAsync();

            var maps = await db.MapProvinceGpsDmses.Where(x => x.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var gpsProvinces = await db.GpsMstProvinces.Where(x => x.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var dealers = await db.Dealers.Where(d => d.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var provinces = await db.MstProvinces.Where(p => p.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var models = await db.CarModelStds.Where(m => m.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var specs = await db.CarSpecs.Where(s => s.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var colors = await db.MstCarColors.Where(c => c.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var dos = await db.DeliveryOrders.Where(o => o.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var doCars = await db.DeliveryOrderCars.Where(c => c.OrgId == t.OrgId && allVins.Contains(c.Vin)).AsNoTracking().ToListAsync();
            var dealDtls = await db.DealerDealDetails.Where(d => d.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var dealMap = await db.DealerDeals.Where(d => d.OrgId == t.OrgId && d.FlagInitDeal == "0").AsNoTracking().ToListAsync();

            var allRows = new List<object>();
            foreach (var h in heads)
            {
                foreach (var hc in headCars.Where(c => c.TranspDlvConfirmId == h.Id))
                {
                    if (vinFilter.Length > 0 && !hc.VIN.ToUpperInvariant().Contains(vinFilter)) continue;
                    if (!gpsInstalls.Any(g => string.Equals(g.GpsNo, h.GPSDvNo, StringComparison.OrdinalIgnoreCase)
                                           && string.Equals(g.Vin, hc.VIN, StringComparison.OrdinalIgnoreCase)))
                        continue;

                    var car = cars.FirstOrDefault(c => string.Equals(c.VIN, hc.VIN, StringComparison.OrdinalIgnoreCase));
                    if (car is null) continue;

                    var doId = dos.FirstOrDefault(o => string.Equals(o.DoNo, h.RefOrdNo, StringComparison.OrdinalIgnoreCase))?.Id;
                    var dline = doId is null ? null : doCars.FirstOrDefault(c => c.DoId == doId && string.Equals(c.Vin, hc.VIN, StringComparison.OrdinalIgnoreCase));
                    if (dline is null || (dline.ConfirmStatus != "A" && dline.ConfirmStatus != "F")) continue;

                    var carKey = car.CarId ?? hc.VIN;
                    var dtl = dealDtls.FirstOrDefault(d => string.Equals(d.CarId, hc.VIN, StringComparison.OrdinalIgnoreCase)
                                                        || string.Equals(d.CarId, carKey, StringComparison.OrdinalIgnoreCase));
                    var deal = dtl is null ? null : dealMap.FirstOrDefault(x => x.Id == dtl.DealId);
                    var targetDealer = deal?.DealerCode;
                    if (string.IsNullOrWhiteSpace(targetDealer)) continue;
                    var dl = dealers.FirstOrDefault(d => string.Equals(d.DealerCode, targetDealer, StringComparison.OrdinalIgnoreCase));
                    if (dl is null) continue;
                    var prov = provinces.FirstOrDefault(p => string.Equals(p.ProvinceCode, dl.ProvinceCode, StringComparison.OrdinalIgnoreCase));
                    if (prov is null) continue;

                    var mo = models.FirstOrDefault(m => string.Equals(m.ModelCode, car.ModelCode, StringComparison.OrdinalIgnoreCase));
                    var sp = specs.FirstOrDefault(s => string.Equals(s.SpecCode, car.SpecCode, StringComparison.OrdinalIgnoreCase));
                    var co = colors.FirstOrDefault(c => string.Equals(c.ModelCode, car.ModelCode, StringComparison.OrdinalIgnoreCase)
                                                     && string.Equals(c.ColorCode, car.ColorCode, StringComparison.OrdinalIgnoreCase));

                    foreach (var ch in changes.Where(c => string.Equals(c.VIN, hc.VIN, StringComparison.OrdinalIgnoreCase)))
                    {
                        var map = maps.FirstOrDefault(x => string.Equals(x.GPSProvinceCode, ch.GPSProvinceCode, StringComparison.OrdinalIgnoreCase));
                        if (map is null) continue;
                        if (string.Equals(map.ProvinceCode, dl.ProvinceCode, StringComparison.OrdinalIgnoreCase)) continue;
                        if (ch.ChangeDateTime is null || ch.ChangeDateTime < h.DlvEndGPSDateTime) continue;
                        var gp = gpsProvinces.FirstOrDefault(x => string.Equals(x.GPSProvinceCode, ch.GPSProvinceCode, StringComparison.OrdinalIgnoreCase));

                        allRows.Add(new
                        {
                            dlvMnNo = h.DlvMinutesNo,
                            gpsDvNo = h.GPSDvNo ?? "",
                            dealerCode = targetDealer ?? "",
                            dealerName = dl.DealerName ?? "",
                            provinceCode = dl.ProvinceCode ?? "",
                            provinceName = prov.ProvinceName ?? "",
                            gpsProvinceCode = map.GPSProvinceCode,
                            gpsProvinceName = gp?.GPSProvinceName ?? map.GPSProvinceCode,
                            vin = hc.VIN,
                            modelCode = car.ModelCode ?? "",
                            modelName = mo?.ModelName ?? "",
                            specCode = car.SpecCode ?? "",
                            specDescription = sp?.SpecDesc ?? "",
                            colorCode = car.ColorCode ?? "",
                            colorExtName = co?.ColorExtName ?? "",
                            colorExtNameVN = co?.ColorExtNameVN ?? "",
                            gpsAddress = ch.GPSAddress ?? "",
                            changeProvinceDateTime = ch.ChangeDateTime,
                            dlvEndGPSDateTime = h.DlvEndGPSDateTime
                        });
                    }
                }
            }

            var total = allRows.Count;
            var pg = Math.Max(1, page ?? 1);
            var ps = Math.Clamp(pageSize ?? 50, 1, 500);
            var items = allRows.Skip((pg - 1) * ps).Take(ps).ToList();

            return Results.Ok(new { total, page = pg, pageSize = ps, count = items.Count, dataWH = dataWH ?? false, items });
        });

        // ===== 9. Báo cáo tổng hợp xe lắp/tháo GPS tại đại lý (port 1:1 FrmBCTongHopXeDaiLy_GPS.cs — Rpt_CarMapGPSAtDealer_Summary) =====
        g.MapGet("/reports/tonghop-xe-dl-gps", async (
            AppDbContext db, ITenantContext t, string? dealerCode, int? page, int? pageSize) =>
        {
            var filterDealer = (dealerCode ?? "").Trim().ToUpperInvariant();
            var dealerQ = db.Dealers.Where(x => x.OrgId == t.OrgId && x.FlagActive == "1");
            if (filterDealer.Length > 0)
                dealerQ = dealerQ.Where(x => x.DealerCode == filterDealer);

            var allDealers = await dealerQ.OrderBy(x => x.DealerCode).AsNoTracking().ToListAsync();
            var total = allDealers.Count;
            var pg = Math.Max(1, page ?? 1);
            var ps = Math.Clamp(pageSize ?? 100, 1, 500);

            var txs = await db.GpsTransactions
                .Where(x => x.OrgId == t.OrgId && x.Vin != null && x.Vin != "")
                .Select(x => new { x.Vin, x.Id, x.RefType, x.UnMapDateTime })
                .ToListAsync();
            var gpsStateByVin = txs
                .GroupBy(x => x.Vin!.Trim().ToUpperInvariant())
                .ToDictionary(grp => grp.Key, grp =>
                {
                    var latest = grp.OrderByDescending(x => x.Id).First();
                    var lastMap = grp.Where(x => x.RefType == "GPSMAPVIN").OrderByDescending(x => x.Id).FirstOrDefault();
                    var lastUnMap = grp.Where(x => x.RefType == "GPSUNMAPVIN").OrderByDescending(x => x.Id).FirstOrDefault();
                    return new
                    {
                        AutoIdLastest = latest.Id,
                        AutoIdMap = lastMap?.Id,
                        AutoIdUnMap = lastUnMap?.Id,
                        LastUnMapDateTime = lastUnMap?.UnMapDateTime,
                        LatestUnMapDateTime = latest.UnMapDateTime
                    };
                });

            bool IsMapped(string v) => gpsStateByVin.TryGetValue(v, out var st)
                && st.AutoIdMap.HasValue && st.AutoIdLastest == st.AutoIdMap.Value
                && st.LatestUnMapDateTime is null
                && (!st.AutoIdUnMap.HasValue || st.AutoIdMap.Value > st.AutoIdUnMap.Value);
            bool IsUnmapped(string v) => gpsStateByVin.TryGetValue(v, out var st)
                && st.AutoIdUnMap.HasValue && st.AutoIdLastest == st.AutoIdUnMap.Value;
            bool IsUnmappedWithDate(string v) => IsUnmapped(v)
                && gpsStateByVin.TryGetValue(v, out var st) && st.LastUnMapDateTime.HasValue;

            // 1) QtyMapGPSOnWay
            var dlvOnWay = await (
                from tc in db.TranspDlvConfirmCars
                join th in db.TranspDlvConfirms on tc.TranspDlvConfirmId equals th.Id
                where tc.OrgId == t.OrgId && th.OrgId == t.OrgId
                    && th.TranspReqType == "CARTRANSPORT" && th.FDlvMnStatus == "A" && th.TDlvMnStatus == "P"
                select new { tc.VIN, th.DealerCode }
            ).AsNoTracking().ToListAsync();
            var doCarsValidSet = (await db.DeliveryOrderCars
                .Where(x => x.OrgId == t.OrgId && x.ConfirmStatus != "R" && x.ConfirmStatus != "C")
                .Select(x => x.Vin).ToListAsync())
                .Select(v => v.Trim().ToUpperInvariant()).ToHashSet();

            var onWayByDealer = dlvOnWay
                .Where(x => !string.IsNullOrWhiteSpace(x.VIN)
                    && doCarsValidSet.Contains(x.VIN.Trim().ToUpperInvariant())
                    && IsMapped(x.VIN.Trim().ToUpperInvariant()))
                .GroupBy(x => x.DealerCode ?? "", StringComparer.OrdinalIgnoreCase)
                .ToDictionary(grp => grp.Key, grp => grp.Select(x => x.VIN.Trim().ToUpperInvariant()).Distinct().Count(), StringComparer.OrdinalIgnoreCase);

            // 2-4) Tồn kho đại lý (#tblCarInStock) — join CarVinMasters (CarId -> VIN)
            var doById = await db.DeliveryOrders.Where(x => x.OrgId == t.OrgId).ToDictionaryAsync(x => x.Id, x => x.DoNo);
            var doCarsEnd = await db.DeliveryOrderCars
                .Where(x => x.OrgId == t.OrgId && x.DeliveryEndDate != null && x.ConfirmStatus != "R" && x.ConfirmStatus != "C")
                .Select(x => new { x.DoId, x.Vin, x.CarId }).ToListAsync();
            var dlvArrived = (await (
                from tc in db.TranspDlvConfirmCars
                join th in db.TranspDlvConfirms on tc.TranspDlvConfirmId equals th.Id
                where tc.OrgId == t.OrgId && th.OrgId == t.OrgId
                    && th.TranspReqType == "CARTRANSPORT" && (th.TDlvMnStatus == "A" || th.TDlvMnStatus == "F")
                select new { tc.VIN, th.RefOrdNo }
            ).AsNoTracking().ToListAsync())
                .Where(x => !string.IsNullOrWhiteSpace(x.VIN) && !string.IsNullOrWhiteSpace(x.RefOrdNo))
                .Select(x => (vin: x.VIN.Trim().ToUpperInvariant(), refOrdNo: x.RefOrdNo!.Trim().ToUpperInvariant()))
                .ToHashSet();

            var carsInStockVin = doCarsEnd
                .Where(x => !string.IsNullOrWhiteSpace(x.Vin) && doById.TryGetValue(x.DoId, out var doNo)
                    && dlvArrived.Contains((x.Vin.Trim().ToUpperInvariant(), doNo.Trim().ToUpperInvariant())))
                .Select(x => x.Vin.Trim().ToUpperInvariant())
                .ToHashSet();

            var vinByCarId = (await db.CarVinMasters
                    .Where(c => c.OrgId == t.OrgId && c.CarId != null && c.CarId != "")
                    .Select(c => new { c.CarId, c.VIN })
                    .ToListAsync())
                .GroupBy(c => c.CarId!.Trim().ToUpperInvariant())
                .ToDictionary(grp => grp.Key, grp => grp.First().VIN.Trim().ToUpperInvariant());

            var dealDetails = await db.DealerDealDetails.Where(x => x.OrgId == t.OrgId && x.FlagCurrent == "1").AsNoTracking().ToListAsync();
            var dealsById = await db.DealerDeals.Where(x => x.OrgId == t.OrgId).ToDictionaryAsync(x => x.Id);

            var inStockByDl = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            var mapInStockByDl = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            var unmapInStockByDl = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            var noInFormByDl = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

            foreach (var ddd in dealDetails)
            {
                if (!dealsById.TryGetValue(ddd.DealId, out var dd)) continue;
                var rawCarKey = (ddd.CarId ?? "").Trim().ToUpperInvariant();
                var vinKey = !string.IsNullOrWhiteSpace(ddd.VIN) ? ddd.VIN.Trim().ToUpperInvariant()
                    : (rawCarKey.Length > 0 && vinByCarId.TryGetValue(rawCarKey, out var mappedVin) ? mappedVin : rawCarKey);
                if (vinKey.Length == 0) continue;

                if (!string.IsNullOrWhiteSpace(dd.DealerCodeBuyer) && carsInStockVin.Contains(vinKey))
                {
                    inStockByDl[dd.DealerCodeBuyer] = inStockByDl.GetValueOrDefault(dd.DealerCodeBuyer) + 1;
                    if (IsMapped(vinKey)) mapInStockByDl[dd.DealerCodeBuyer] = mapInStockByDl.GetValueOrDefault(dd.DealerCodeBuyer) + 1;
                    else if (IsUnmapped(vinKey)) unmapInStockByDl[dd.DealerCodeBuyer] = unmapInStockByDl.GetValueOrDefault(dd.DealerCodeBuyer) + 1;
                }

                // 5) Đã bán lẻ (FlagInitDeal='0' + CustomerCodeBuyer != null) + Unmap (UnMapDateTime != null) nhưng chưa nhập lại kho
                if (dd.FlagInitDeal == "0" && !string.IsNullOrWhiteSpace(dd.CustomerCodeBuyer) && IsUnmappedWithDate(vinKey))
                {
                    noInFormByDl[dd.DealerCode] = noInFormByDl.GetValueOrDefault(dd.DealerCode) + 1;
                }
            }

            var allItems = allDealers.Select((d, idx) => new
            {
                index = idx + 1,
                d.DealerCode,
                d.DealerName,
                qtyMapGPSOnWay = onWayByDealer.GetValueOrDefault(d.DealerCode, 0),
                qtyMapGPSAndNoMapInStock = inStockByDl.GetValueOrDefault(d.DealerCode, 0),
                qtyMapGPSInStock = mapInStockByDl.GetValueOrDefault(d.DealerCode, 0),
                qtyUnMapGPSInStock = unmapInStockByDl.GetValueOrDefault(d.DealerCode, 0),
                qtyUnMapGPSNoInForm = noInFormByDl.GetValueOrDefault(d.DealerCode, 0)
            }).ToList();

            var items = allItems.Skip((pg - 1) * ps).Take(ps).ToList();

            return Results.Ok(new
            {
                total,
                page = pg,
                pageSize = ps,
                count = items.Count,
                totals = new
                {
                    qtyMapGPSOnWay = allItems.Sum(x => x.qtyMapGPSOnWay),
                    qtyMapGPSAndNoMapInStock = allItems.Sum(x => x.qtyMapGPSAndNoMapInStock),
                    qtyMapGPSInStock = allItems.Sum(x => x.qtyMapGPSInStock),
                    qtyUnMapGPSInStock = allItems.Sum(x => x.qtyUnMapGPSInStock),
                    qtyUnMapGPSNoInForm = allItems.Sum(x => x.qtyUnMapGPSNoInForm)
                },
                items
            });
        });

        // ===== 10. Báo cáo Pivot Kho xe sau PDI (port 1:1 FrmPivotPDI.cs — PDI_VIN_Get) =====
        g.MapGet("/reports/pivot-pdi", async (
            AppDbContext db, ITenantContext t,
            string? pdiStorageStatus, string? modelCode, string? vin, bool? dataWH,
            int? page, int? pageSize) =>
        {
            var st = string.IsNullOrWhiteSpace(pdiStorageStatus) ? "P" : pdiStorageStatus.Trim().ToUpperInvariant();
            var q = db.StoragePdiVins.Where(p => p.OrgId == t.OrgId);
            if (st != "ALL")
                q = q.Where(p => p.PDIStorageStatus == st);
            if (!string.IsNullOrWhiteSpace(modelCode))
            {
                var mc = modelCode.Trim().ToUpperInvariant();
                q = q.Where(p => p.ModelCode == mc);
            }
            if (!string.IsNullOrWhiteSpace(vin))
            {
                var pat = LikePattern(vin);
                q = q.Where(p => EF.Functions.Like(p.VIN, pat, "\\"));
            }

            var allRows = await q.OrderBy(p => p.VIN).AsNoTracking().ToListAsync();
            var total = allRows.Count;
            var pg = Math.Max(1, page ?? 1);
            var ps = Math.Clamp(pageSize ?? 50, 1, 500);
            var rows = allRows.Skip((pg - 1) * ps).Take(ps).ToList();

            var models = (await db.CarModelStds.Where(m => m.OrgId == t.OrgId).Select(m => new { m.ModelCode, m.ModelName }).ToListAsync())
                .GroupBy(m => m.ModelCode, StringComparer.OrdinalIgnoreCase).ToDictionary(grp => grp.Key, grp => grp.First().ModelName, StringComparer.OrdinalIgnoreCase);
            var specs = (await db.CarSpecs.Where(s => s.OrgId == t.OrgId).Select(s => new { s.SpecCode, s.SpecDesc }).ToListAsync())
                .GroupBy(s => s.SpecCode, StringComparer.OrdinalIgnoreCase).ToDictionary(grp => grp.Key, grp => grp.First().SpecDesc, StringComparer.OrdinalIgnoreCase);
            var colors = (await db.MstCarColors.Where(c => c.OrgId == t.OrgId)
                .Select(c => new { c.ModelCode, c.ColorCode, c.ColorExtNameVN, c.ColorIntNameVN, c.ColorExtName, c.ColorIntName }).ToListAsync())
                .GroupBy(c => $"{c.ModelCode}|{c.ColorCode}", StringComparer.OrdinalIgnoreCase).ToDictionary(grp => grp.Key, grp => grp.First(), StringComparer.OrdinalIgnoreCase);

            var items = rows.Select(p =>
            {
                models.TryGetValue(p.ModelCode ?? "", out var mName);
                specs.TryGetValue(p.SpecCode ?? "", out var sDesc);
                colors.TryGetValue($"{p.ModelCode}|{p.ColorCode}", out var col);
                var cName = col is null ? "" : $"{col.ColorExtNameVN ?? col.ColorExtName ?? ""}/{col.ColorIntNameVN ?? col.ColorIntName ?? ""}".Trim('/');
                return new
                {
                    p.VIN,
                    p.OrderNoMMS,
                    p.OrdMonthMMS,
                    p.OrderNoMMSDelivery,
                    p.OrdMonthMMSDelivery,
                    p.OrderMonthActual,
                    p.ModelCode,
                    modelName = mName ?? "",
                    p.SpecCode,
                    specDescription = sDesc ?? "",
                    p.ColorCode,
                    colorName = cName,
                    p.FlagActive,
                    p.PDIStorageStatus,
                    p.FinishDTime,
                    p.Remark,
                    total = 1
                };
            }).ToList();

            var pivotSummary = allRows
                .GroupBy(x => new
                {
                    modelCode = x.ModelCode ?? "",
                    modelName = models.TryGetValue(x.ModelCode ?? "", out var mn) ? mn ?? "" : "",
                    status = x.PDIStorageStatus ?? ""
                })
                .OrderBy(grp => grp.Key.modelCode).ThenBy(grp => grp.Key.status)
                .Select(grp => new { grp.Key.modelCode, grp.Key.modelName, pdiStorageStatus = grp.Key.status, total = grp.Count() })
                .ToList();

            return Results.Ok(new { total, page = pg, pageSize = ps, count = items.Count, dataWH = dataWH ?? false, pivotSummary, items });
        });

        // ===== 11. Báo cáo Pivot Tình trạng đóng thùng (port 1:1 FrmPivotRearrangeCB.cs — RptPivot_RearrangeCB) =====
        g.MapGet("/reports/pivot-rearrange-cb", async (
            AppDbContext db, ITenantContext t,
            DateTime? tDate, string? storageCodeTo, string? loaiThung, bool? dataWH,
            int? page, int? pageSize) =>
        {
            var asOf = (tDate ?? DateTime.Today).Date;
            var stoFilter = (storageCodeTo ?? "").Trim().ToUpperInvariant();
            var ltFilter = (loaiThung ?? "").Trim().ToUpperInvariant();

            var heads = (await db.StoRearCBs.Where(h => h.OrgId == t.OrgId && h.RearCBStatus == "A").AsNoTracking().ToListAsync())
                .ToDictionary(h => h.Id);
            var headIds = heads.Keys.ToList();

            var dtlQuery = db.StoRearCBDtls
                .Where(l => l.OrgId == t.OrgId && headIds.Contains(l.StoRearCBId) && l.RearCBDtlStatus == "A");
            if (stoFilter.Length > 0)
                dtlQuery = dtlQuery.Where(l => l.StorageCodeTo == stoFilter);

            var lines = await dtlQuery.AsNoTracking().ToListAsync();
            var vins = lines.Select(l => l.VIN).Distinct().ToList();
            var cvs = (await db.CarVinMasters.Where(v => v.OrgId == t.OrgId && vins.Contains(v.VIN) && v.TypeCB == "N").AsNoTracking().ToListAsync())
                .GroupBy(v => v.VIN, StringComparer.OrdinalIgnoreCase).ToDictionary(grp => grp.Key, grp => grp.First(), StringComparer.OrdinalIgnoreCase);

            var specs = (await db.CarSpecs.Where(s => s.OrgId == t.OrgId).Select(s => new { s.SpecCode, s.SpecDesc }).ToListAsync())
                .GroupBy(s => s.SpecCode, StringComparer.OrdinalIgnoreCase).ToDictionary(grp => grp.Key, grp => grp.First().SpecDesc, StringComparer.OrdinalIgnoreCase);
            var colors = (await db.MstCarColors.Where(c => c.OrgId == t.OrgId).Select(c => new { c.ModelCode, c.ColorCode, c.ColorExtNameVN }).ToListAsync())
                .GroupBy(c => $"{c.ModelCode}|{c.ColorCode}", StringComparer.OrdinalIgnoreCase).ToDictionary(grp => grp.Key, grp => grp.First().ColorExtNameVN, StringComparer.OrdinalIgnoreCase);
            var cbReqHeads = (await db.StoCBReqs.Where(h => h.OrgId == t.OrgId).AsNoTracking().ToListAsync()).ToDictionary(h => h.Id);
            var cbReqLines = await db.StoCBReqDtls.Where(d => d.OrgId == t.OrgId && vins.Contains(d.VIN)).AsNoTracking().ToListAsync();

            var allRows = new List<WhPivotRearrangeCbRow>();
            foreach (var l in lines)
            {
                if (!cvs.TryGetValue(l.VIN, out var cv)) continue;
                var head = heads[l.StoRearCBId];
                int? rangeDate = head.ApprovedDate is null ? null : (int)(asOf - head.ApprovedDate.Value.Date).TotalDays;
                string rangeLabel = rangeDate switch
                {
                    null => "00-15",
                    < 0 => "      < 0",
                    <= 5 => "     0-5",
                    <= 10 => "    6-10",
                    <= 15 => "   11-15",
                    <= 20 => "  16-20",
                    <= 25 => " 21-25",
                    _ => "Trên 25"
                };

                string? lt = null;
                if (!string.IsNullOrWhiteSpace(l.CBReqNo))
                {
                    var d = cbReqLines.FirstOrDefault(x => string.Equals(x.VIN, l.VIN, StringComparison.OrdinalIgnoreCase)
                        && cbReqHeads.TryGetValue(x.StoCBReqId, out var cbh)
                        && string.Equals(cbh.CBReqNo, l.CBReqNo, StringComparison.OrdinalIgnoreCase));
                    lt = d?.LoaiThung;
                }
                var finalLt = lt ?? l.TenLoaiThung ?? cv.LoaiThung ?? "";
                if (ltFilter.Length > 0 && !finalLt.ToUpperInvariant().Contains(ltFilter)) continue;

                specs.TryGetValue(cv.ActualSpec ?? cv.SpecCode ?? "", out var spDesc);
                colors.TryGetValue($"{cv.ModelCode}|{cv.ColorCode}", out var colorExtVn);

                allRows.Add(new WhPivotRearrangeCbRow(
                    head.StoRearCBNo,
                    l.StorageCodeTo ?? "",
                    l.VIN,
                    cv.ModelCode ?? "",
                    spDesc ?? "",
                    colorExtVn ?? "",
                    finalLt,
                    head.ApprovedDate,
                    rangeDate,
                    rangeLabel,
                    1
                ));
            }

            var total = allRows.Count;
            var pg = Math.Max(1, page ?? 1);
            var ps = Math.Clamp(pageSize ?? 50, 1, 500);
            var items = allRows.Skip((pg - 1) * ps).Take(ps).ToList();

            var pivotSummary = allRows
                .GroupBy(x => new { x.StorageCodeTo, x.RangeDateLabel })
                .OrderBy(grp => grp.Key.StorageCodeTo).ThenBy(grp => grp.Key.RangeDateLabel)
                .Select(grp => new { grp.Key.StorageCodeTo, rangeDate = grp.Key.RangeDateLabel, total = grp.Count() })
                .ToList();

            return Results.Ok(new { asOf, total, page = pg, pageSize = ps, count = items.Count, dataWH = dataWH ?? false, pivotSummary, items });
        });

        // ===== 12. Báo cáo Pivot Kế hoạch vận tải (port 1:1 FrmPivotTranspPlan.cs — Rpt_PivotTransPlan_WH_New20181119) =====
        g.MapGet("/reports/pivot-transp-plan", async (
            AppDbContext db, ITenantContext t,
            DateTime? dateFrom, DateTime? dateTo, string? dealerCode, string? transporterStatus, string? mode, bool? dataWH,
            int? page, int? pageSize) =>
        {
            if (dateFrom.HasValue && dateTo.HasValue && dateFrom.Value.Date > dateTo.Value.Date)
                return Results.BadRequest(new { error = "Ngày bắt đầu không được lớn hơn ngày kết thúc.", code = "ErrHTC.Rpt_PivotTransPlan_InvalidInputTPExpectedDate" });

            var dlFilter = (dealerCode ?? "").Trim().ToUpperInvariant();
            var trStFilter = (transporterStatus ?? "").Trim().ToUpperInvariant();
            var m = (mode ?? "ALL").Trim().ToUpperInvariant();

            var dealers = (await db.Dealers.Where(d => d.OrgId == t.OrgId).Select(d => new { d.DealerCode, d.DealerName }).ToListAsync())
                .GroupBy(d => d.DealerCode, StringComparer.OrdinalIgnoreCase).ToDictionary(grp => grp.Key, grp => grp.First().DealerName, StringComparer.OrdinalIgnoreCase);
            var models = (await db.CarModelStds.Where(x => x.OrgId == t.OrgId).Select(x => new { x.ModelCode, x.ModelName }).ToListAsync())
                .GroupBy(x => x.ModelCode, StringComparer.OrdinalIgnoreCase).ToDictionary(grp => grp.Key, grp => grp.First().ModelName, StringComparer.OrdinalIgnoreCase);
            var transporters = (await db.Transporters.Where(x => x.OrgId == t.OrgId).Select(x => new { x.TransporterCode, x.TransporterName }).ToListAsync())
                .GroupBy(x => x.TransporterCode, StringComparer.OrdinalIgnoreCase).ToDictionary(grp => grp.Key, grp => grp.First().TransporterName, StringComparer.OrdinalIgnoreCase);
            var provinces = (await db.MstProvinces.Where(x => x.OrgId == t.OrgId).Select(x => new { x.ProvinceCode, x.ProvinceName }).ToListAsync())
                .GroupBy(x => x.ProvinceCode, StringComparer.OrdinalIgnoreCase).ToDictionary(grp => grp.Key, grp => grp.First().ProvinceName, StringComparer.OrdinalIgnoreCase);
            var districts = (await db.MstDistricts.Where(x => x.OrgId == t.OrgId).Select(x => new { x.ProvinceCode, x.DistrictCode, x.DistrictName }).ToListAsync())
                .GroupBy(x => $"{x.ProvinceCode}|{x.DistrictCode}", StringComparer.OrdinalIgnoreCase).ToDictionary(grp => grp.Key, grp => grp.First().DistrictName, StringComparer.OrdinalIgnoreCase);

            string JoinLoc(string? pCode, string? dCode)
            {
                var pName = !string.IsNullOrWhiteSpace(pCode) && provinces.TryGetValue(pCode, out var pn) ? pn : (pCode ?? "");
                var dName = !string.IsNullOrWhiteSpace(pCode) && !string.IsNullOrWhiteSpace(dCode) && districts.TryGetValue($"{pCode}|{dCode}", out var dn) ? dn : (dCode ?? "");
                return string.IsNullOrEmpty(dName) ? pName : $"{pName} - {dName}";
            }

            var allRows = new List<WhPivotTranspPlanRow>();

            if (m is "ALL" or "KH")
            {
                var tpQ = db.TransportPlans.Where(tp => tp.OrgId == t.OrgId);
                if (dlFilter.Length > 0) tpQ = tpQ.Where(tp => tp.DealerCode == dlFilter);
                if (trStFilter.Length > 0) tpQ = tpQ.Where(tp => tp.TransporterStatus == trStFilter);
                if (dateFrom.HasValue) tpQ = tpQ.Where(tp => tp.ExpectedDate >= dateFrom.Value.Date);
                if (dateTo.HasValue) tpQ = tpQ.Where(tp => tp.ExpectedDate <= dateTo.Value.Date.AddDays(1).AddSeconds(-1));

                var plans = await tpQ.OrderByDescending(tp => tp.ExpectedDate).AsNoTracking().ToListAsync();
                foreach (var tp in plans)
                {
                    models.TryGetValue(tp.ModelCode ?? "", out var mName);
                    dealers.TryGetValue(tp.DealerCode ?? "", out var dName);
                    transporters.TryGetValue(tp.TransporterCode ?? "", out var tName);
                    allRows.Add(new WhPivotTranspPlanRow(
                        !string.IsNullOrWhiteSpace(tp.Vin) ? tp.Vin : tp.VINPlan,
                        tp.ModelCode ?? "",
                        mName ?? "",
                        tp.DealerCode ?? "",
                        dName ?? "",
                        tp.StorageCode ?? "",
                        tp.TransporterCode ?? "",
                        tName ?? "",
                        JoinLoc(tp.FProvinceCode, tp.FDistrictCode),
                        JoinLoc(tp.TProvinceCode, tp.TDistrictCode),
                        tp.ExpectedDate,
                        "KH",
                        1
                    ));
                }
            }

            if (m is "ALL" or "TT")
            {
                var dlvQ = db.TranspDlvConfirms.Where(s => s.OrgId == t.OrgId
                    && s.FDlvMnStatus != "R" && s.FDlvMnStatus != "C"
                    && s.TDlvMnStatus != "R" && s.TDlvMnStatus != "C");
                if (dlFilter.Length > 0) dlvQ = dlvQ.Where(s => s.DealerCode == dlFilter);
                if (dateFrom.HasValue) dlvQ = dlvQ.Where(s => s.DlvStartDate >= dateFrom.Value.Date);
                if (dateTo.HasValue) dlvQ = dlvQ.Where(s => s.DlvStartDate <= dateTo.Value.Date.AddDays(1).AddSeconds(-1));

                var dlvHeads = await dlvQ.OrderByDescending(s => s.DlvStartDate).AsNoTracking().ToListAsync();
                var dlvIds = dlvHeads.Select(s => s.Id).ToList();
                var dlvCars = await db.TranspDlvConfirmCars.Where(c => c.OrgId == t.OrgId && dlvIds.Contains(c.TranspDlvConfirmId)).AsNoTracking().ToListAsync();
                var dlvVins = dlvCars.Select(c => c.VIN).Distinct().ToList();
                var cvs = (await db.CarVinMasters.Where(v => v.OrgId == t.OrgId && dlvVins.Contains(v.VIN)).AsNoTracking().ToListAsync())
                    .GroupBy(v => v.VIN, StringComparer.OrdinalIgnoreCase).ToDictionary(grp => grp.Key, grp => grp.First(), StringComparer.OrdinalIgnoreCase);

                var hMap = dlvHeads.ToDictionary(h => h.Id);
                foreach (var dc in dlvCars)
                {
                    if (!hMap.TryGetValue(dc.TranspDlvConfirmId, out var h)) continue;
                    cvs.TryGetValue(dc.VIN, out var cv);
                    var mc = cv?.ModelCode ?? "";
                    models.TryGetValue(mc, out var mName);
                    dealers.TryGetValue(h.DealerCode ?? "", out var dName);
                    transporters.TryGetValue(h.TransporterCode ?? "", out var tName);

                    allRows.Add(new WhPivotTranspPlanRow(
                        dc.VIN,
                        mc,
                        mName ?? "",
                        h.DealerCode ?? "",
                        dName ?? "",
                        h.FStorageCode ?? "",
                        h.TransporterCode ?? "",
                        tName ?? "",
                        JoinLoc(h.FProvinceCode, h.FDistrictCode),
                        JoinLoc(h.TProvinceCode, h.TDistrictCode),
                        h.DlvStartDate,
                        "TT",
                        1
                    ));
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

            return Results.Ok(new { total, page = pg, pageSize = ps, count = items.Count, dataWH = dataWH ?? false, pivotSummary, items });
        });
    }

    private static string GetActor(ClaimsPrincipal user) =>
        user.Identity?.Name ?? user.FindFirst("email")?.Value ?? user.FindFirst("sub")?.Value ?? "system";

    private static string LikePattern(string raw)
    {
        var escaped = raw.Trim()
            .Replace("\\", "\\\\")
            .Replace("%", "\\%")
            .Replace("_", "\\_");
        return $"%{escaped}%";
    }

    private static async Task<(string SpecCode, string DealerCode, string ExistingNo)?> FindMinInvRuleConflictW4Async(
        AppDbContext db, Guid orgId, List<string> targetSpecs, string targetAllDealer, List<string> targetDealers)
    {
        var activeHeaders = await db.MinInvBalances
            .Where(x => x.OrgId == orgId && x.FlagActive == "1")
            .AsNoTracking().ToListAsync();
        if (activeHeaders.Count == 0) return null;

        var nos = activeHeaders.Select(h => h.StMinInvNo).Where(n => !string.IsNullOrWhiteSpace(n)).ToList();
        var targetSpecSet = targetSpecs.ToHashSet(StringComparer.OrdinalIgnoreCase);

        var specRows = await db.StMinInvBalanceSpecs
            .Where(x => x.OrgId == orgId && nos.Contains(x.StMinInvNo))
            .ToListAsync();
        var dealerRows = await db.StMinInvBalanceDealers
            .Where(x => x.OrgId == orgId && nos.Contains(x.StMinInvNo))
            .AsNoTracking().ToListAsync();
        var activeAllDealers = await db.Dealers
            .Where(d => d.OrgId == orgId && d.FlagActive == "1")
            .Select(d => d.DealerCode)
            .ToListAsync();

        var newDealers = targetAllDealer == "1"
            ? activeAllDealers.ToHashSet(StringComparer.OrdinalIgnoreCase)
            : targetDealers.ToHashSet(StringComparer.OrdinalIgnoreCase);

        foreach (var hdr in activeHeaders)
        {
            var hdrSpecs = specRows.Where(s => s.StMinInvNo == hdr.StMinInvNo).Select(s => s.SpecCode).ToList();
            if (hdrSpecs.Count == 0 && !string.IsNullOrWhiteSpace(hdr.SpecMix))
                hdrSpecs = hdr.SpecMix.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();

            var matchedSpecs = hdrSpecs.Where(sp => targetSpecSet.Contains(sp)).ToList();
            if (matchedSpecs.Count == 0) continue;

            IEnumerable<string> existingDealers;
            if (hdr.FlagAllDealer == "1")
            {
                existingDealers = activeAllDealers;
            }
            else
            {
                var dList = dealerRows.Where(d => d.StMinInvNo == hdr.StMinInvNo).Select(d => d.DealerCode).ToList();
                if (dList.Count == 0 && !string.IsNullOrWhiteSpace(hdr.DealerList))
                    dList = hdr.DealerList.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
                existingDealers = dList;
            }

            foreach (var ed in existingDealers)
            {
                if (newDealers.Contains(ed))
                    return (matchedSpecs[0], ed, hdr.StMinInvNo);
            }
        }
        return null;
    }
}

public record WhMinInvAddDto(string? StMinInvNo, int TotalQty, string? FlagAllDealer, List<string>? Specs, List<string>? Dealers, string? Remark);
public record WhAutoMapVinStorageRateRowDto(string? StorageCode, string? ModelCode, string? SpecCode, string? ColorExtCode, decimal? MBVal, decimal? MTVal, decimal? MNVal);
public record WhAutoMapVinStorageRateSaveDto(string? FlagIsDelete, List<WhAutoMapVinStorageRateRowDto>? Rows);
public record WhKhoAoMapVinCreateDto(string? SPDBSCode, string? SPDBSName, string? FlagActive);
public record WhKhoAoMapVinUpdateDto(string? SPDBSName, string? FlagActive);
public record WhConfigMapVinCarInputLineDto(string? DCPType, decimal ValPmtDepositPercentFrom, decimal ValPmtDepositPercentTo, string? FlagIsExistGuarantee);
public record WhConfigMapVinCarInputAddDto(string? CfgATMVIpCode, string? ModelCode, List<string>? ModelCodes, DateTime? EffDateStart, List<WhConfigMapVinCarInputLineDto>? Lines);
public record WhDeactivateFlagDto(string? FlagActive);
public record WhAtmvNewSpecLineDto(string? SpecCode, DateTime? EffDateStart, DateTime? EffDateEnd, int QtyMap);
public record WhAtmvNewSpecAddDto(string? ATMVNSCode, List<WhAtmvNewSpecLineDto>? Lines);
public record WhPivotRearrangeCbRow(string StoRearCBNo, string StorageCodeTo, string VIN, string ModelCode, string SpecDescription, string ColorExtNameVN, string SCDLoaiThung, DateTime? ApprovedDate, int? RangeDate, string RangeDateLabel, int Total);
public record WhPivotTranspPlanRow(string VIN, string ModelCode, string ModelName, string DealerCode, string DealerName, string StorageCode, string TransporterCode, string TransporterName, string TinhGiaoHuyenGiao, string TinhNhanHuyenNhan, DateTime? NgayChungChung, string FlagChungChung, int Total);

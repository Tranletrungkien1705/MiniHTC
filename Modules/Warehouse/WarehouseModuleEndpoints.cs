using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using MiniHTC.Data;
using MiniHTC.Models;

namespace MiniHTC.Services;

/// <summary>
/// Endpoints bổ sung cho Module Warehouse (Wave 1 — 12 màn hình canonical).
/// Tất cả route nằm dưới /api/wh/... để không xung đột với Program.cs hiện hữu,
/// dùng chung bảng thực thể của AppDbContext (SQLite + PostgreSQL).
/// </summary>
public static class WarehouseModuleEndpoints
{
    public static void MapWarehouseModuleEndpoints(this WebApplication app)
    {
        var g = app.MapGroup("/api/wh").RequireAuthorization();

        // ===== 1 & 2. Định mức tồn tối thiểu — Lookups + Copy + Update Dealers (port 1:1 Frm_St_MinInvBalance_Copy / Update) =====
        g.MapGet("/st-mininvbalance/lookups", async (AppDbContext db, ITenantContext t) =>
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

            var headers = await db.MinInvBalances
                .Where(x => x.OrgId == t.OrgId)
                .OrderByDescending(x => x.Id)
                .Take(300)
                .AsNoTracking().ToListAsync();

            var nos = headers.Where(h => !string.IsNullOrWhiteSpace(h.StMinInvNo))
                .Select(h => h.StMinInvNo).ToList();

            var specMap = (await db.StMinInvBalanceSpecs
                    .Where(x => x.OrgId == t.OrgId && nos.Contains(x.StMinInvNo))
                    .AsNoTracking().ToListAsync())
                .GroupBy(x => x.StMinInvNo, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(grp => grp.Key, grp => grp.Select(x => x.SpecCode).ToList(), StringComparer.OrdinalIgnoreCase);

            var dealerMap = (await db.StMinInvBalanceDealers
                    .Where(x => x.OrgId == t.OrgId && nos.Contains(x.StMinInvNo))
                    .AsNoTracking().ToListAsync())
                .GroupBy(x => x.StMinInvNo, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(grp => grp.Key, grp => grp.Select(x => x.DealerCode).ToList(), StringComparer.OrdinalIgnoreCase);

            var items = headers.Select(h =>
            {
                var sp = !string.IsNullOrWhiteSpace(h.StMinInvNo) && specMap.TryGetValue(h.StMinInvNo, out var sList) && sList.Count > 0
                    ? sList
                    : (h.SpecMix ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
                var dl = !string.IsNullOrWhiteSpace(h.StMinInvNo) && dealerMap.TryGetValue(h.StMinInvNo, out var dList) && dList.Count > 0
                    ? dList
                    : (h.DealerList ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
                return new
                {
                    h.Id,
                    h.StMinInvNo,
                    h.TotalQty,
                    h.FlagAllDealer,
                    h.FlagActive,
                    h.Remark,
                    h.CreateDTime,
                    h.CreateBy,
                    h.LogLUDateTime,
                    h.LogLUBy,
                    specs = sp,
                    dealers = dl
                };
            }).ToList();

            return Results.Ok(new { specs, dealers, items });
        });

        g.MapGet("/st-mininvbalance/{no}", async (string no, AppDbContext db, ITenantContext t) =>
        {
            var key = (no ?? "").Trim().ToUpperInvariant();
            var h = await db.MinInvBalances.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.StMinInvNo == key);
            if (h is null)
                return Results.NotFound(new { error = "Không tìm thấy định mức tồn tối thiểu.", code = "ErrHTC.St_MinInvBalance_CheckDB_StMinInvNotFound", stMinInvNo = key });

            var specs = await db.StMinInvBalanceSpecs
                .Where(x => x.OrgId == t.OrgId && x.StMinInvNo == key)
                .OrderBy(x => x.SpecCode)
                .Select(x => x.SpecCode)
                .ToListAsync();
            if (specs.Count == 0 && !string.IsNullOrWhiteSpace(h.SpecMix))
                specs = h.SpecMix.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();

            var dealers = await db.StMinInvBalanceDealers
                .Where(x => x.OrgId == t.OrgId && x.StMinInvNo == key)
                .OrderBy(x => x.DealerCode)
                .Select(x => x.DealerCode)
                .ToListAsync();
            if (dealers.Count == 0 && !string.IsNullOrWhiteSpace(h.DealerList))
                dealers = h.DealerList.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();

            return Results.Ok(new
            {
                h.Id,
                h.StMinInvNo,
                h.TotalQty,
                h.FlagAllDealer,
                h.FlagActive,
                h.Remark,
                h.CreateDTime,
                h.CreateBy,
                h.InactiveDTime,
                h.InactiveBy,
                h.LogLUDateTime,
                h.LogLUBy,
                specs,
                dealers
            });
        });

        // Port 1:1 St_MinInvBalance_AddX (0.01.Master.cs:10127) — dùng cho Frm_St_MinInvBalance_Copy
        g.MapPost("/st-mininvbalance/copy", async (WhMinInvCopyDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            if (dto.TotalQty <= 0)
                return Results.BadRequest(new { error = "Tổng số lượng tồn tối thiểu không hợp lệ.", code = "ErrHTC.St_MinInvBalance_Add_InvalidTotalQty" });

            var allDealer = (dto.FlagAllDealer ?? "0").Trim() == "1" ? "1" : "0";
            var specs = (dto.Specs ?? new()).Select(x => (x ?? "").Trim().ToUpperInvariant()).Where(x => x.Length > 0).Distinct().ToList();
            var dealers = (dto.Dealers ?? new()).Select(x => (x ?? "").Trim().ToUpperInvariant()).Where(x => x.Length > 0).Distinct().ToList();

            if (specs.Count == 0)
                return Results.BadRequest(new { error = "Không có Spec nào được chọn.", code = "ErrHTC.St_MinInvBalance_Add_Input_MinInvBalanceSpecTblInvalid" });
            if (allDealer == "0" && dealers.Count == 0)
                return Results.BadRequest(new { error = "Không có Đại lý nào được chọn.", code = "ErrHTC.St_MinInvBalance_Add_Input_MinInvBalanceDealerTblInvalid" });

            // Kiểm tra quy tắc 1 Spec + 1 Đại lý chỉ có 1 Rule đang hiệu lực (0.01.Master.cs:10554)
            var conflict = await FindMinInvRuleConflictAsync(db, t.OrgId, null, specs, allDealer, dealers);
            if (conflict is not null)
                return Results.BadRequest(new
                {
                    error = $"Spec '{conflict.Value.SpecCode}' + Đại lý '{conflict.Value.DealerCode}' đã tồn tại trong định mức '{conflict.Value.ExistingNo}'.",
                    code = "ErrHTC.St_MinInvBalance_Add_MapSpecCodeAndDealerExisted",
                    specCode = conflict.Value.SpecCode,
                    dealerCode = conflict.Value.DealerCode,
                    existingNo = conflict.Value.ExistingNo
                });

            var who = GetActor(user);
            var now = DateTime.Now;
            var newNo = "MIN" + now.ToString("yyMMddHHmmss");
            while (await db.MinInvBalances.AnyAsync(x => x.OrgId == t.OrgId && x.StMinInvNo == newNo))
                newNo = "MIN" + now.ToString("yyMMddHHmmss") + Random.Shared.Next(10, 99);

            db.MinInvBalances.Add(new MinInvBalance
            {
                OrgId = t.OrgId,
                StMinInvNo = newNo,
                TotalQty = dto.TotalQty,
                FlagAllDealer = allDealer,
                CreateDTime = now,
                CreateBy = who,
                Remark = dto.Remark,
                FlagActive = "1",
                LogLUDateTime = now,
                LogLUBy = who
            });

            foreach (var sp in specs)
                db.StMinInvBalanceSpecs.Add(new StMinInvBalanceSpec
                {
                    OrgId = t.OrgId,
                    StMinInvNo = newNo,
                    SpecCode = sp,
                    LogLUDateTime = now,
                    LogLUBy = who
                });

            if (allDealer == "0")
            {
                foreach (var dl in dealers)
                    db.StMinInvBalanceDealers.Add(new StMinInvBalanceDealer
                    {
                        OrgId = t.OrgId,
                        StMinInvNo = newNo,
                        DealerCode = dl,
                        LogLUDateTime = now,
                        LogLUBy = who
                    });
            }

            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                stMinInvNo = newNo,
                sourceStMinInvNo = dto.SourceStMinInvNo,
                totalQty = dto.TotalQty,
                flagAllDealer = allDealer,
                specsCount = specs.Count,
                dealersCount = allDealer == "1" ? 0 : dealers.Count
            });
        });

        // Port 1:1 St_MinInvBalance_UpdateX (0.01.Master.cs:11683) — CHỈ cập nhật FlagAllDealer + StMinInvBalanceDealer, chống xóa mất TotalQty/Spec
        g.MapPut("/st-mininvbalance/{no}/dealers", async (string no, WhMinInvUpdateDealersDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            var key = (no ?? "").Trim().ToUpperInvariant();
            var h = await db.MinInvBalances.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.StMinInvNo == key);
            if (h is null)
                return Results.NotFound(new { error = "Không tìm thấy định mức.", code = "ErrHTC.St_MinInvBalance_CheckDB_StMinInvNotFound", stMinInvNo = key });
            if (h.FlagActive != "1")
                return Results.BadRequest(new { error = "Định mức đã ngừng hiệu lực, không thể cập nhật.", code = "ErrHTC.St_MinInvBalance_CheckDB_FlagActiveNotMatched", stMinInvNo = key });

            var allDealer = (dto.FlagAllDealer ?? h.FlagAllDealer ?? "0").Trim() == "1" ? "1" : "0";
            var dealers = (dto.Dealers ?? new()).Select(x => (x ?? "").Trim().ToUpperInvariant()).Where(x => x.Length > 0).Distinct().ToList();
            if (allDealer == "0" && dealers.Count == 0)
                return Results.BadRequest(new { error = "Không có Đại lý nào được chọn.", code = "ErrHTC.St_MinInvBalance_Update_Input_MinInvBalanceDealerTblInvalid" });

            var existingSpecs = await db.StMinInvBalanceSpecs
                .Where(x => x.OrgId == t.OrgId && x.StMinInvNo == key)
                .Select(x => x.SpecCode)
                .ToListAsync();
            if (existingSpecs.Count == 0 && !string.IsNullOrWhiteSpace(h.SpecMix))
                existingSpecs = h.SpecMix.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();

            var conflict = await FindMinInvRuleConflictAsync(db, t.OrgId, key, existingSpecs, allDealer, dealers);
            if (conflict is not null)
                return Results.BadRequest(new
                {
                    error = $"Spec '{conflict.Value.SpecCode}' + Đại lý '{conflict.Value.DealerCode}' đã tồn tại trong định mức '{conflict.Value.ExistingNo}'.",
                    code = "ErrHTC.St_MinInvBalance_Add_MapSpecCodeAndDealerExisted",
                    specCode = conflict.Value.SpecCode,
                    dealerCode = conflict.Value.DealerCode,
                    existingNo = conflict.Value.ExistingNo
                });

            var who = GetActor(user);
            var now = DateTime.Now;
            // Anti-wipe: KHÔNG ghi đè TotalQty, Remark, CreateDTime, CreateBy hay StMinInvBalanceSpecs
            h.FlagAllDealer = allDealer;
            h.LogLUDateTime = now;
            h.LogLUBy = who;

            var oldDealers = await db.StMinInvBalanceDealers
                .Where(x => x.OrgId == t.OrgId && x.StMinInvNo == key)
                .ToListAsync();
            db.StMinInvBalanceDealers.RemoveRange(oldDealers);

            if (allDealer == "0")
            {
                foreach (var dl in dealers)
                    db.StMinInvBalanceDealers.Add(new StMinInvBalanceDealer
                    {
                        OrgId = t.OrgId,
                        StMinInvNo = key,
                        DealerCode = dl,
                        LogLUDateTime = now,
                        LogLUBy = who
                    });
            }

            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                stMinInvNo = key,
                h.TotalQty,
                h.FlagAllDealer,
                specsCount = existingSpecs.Count,
                dealersCount = allDealer == "1" ? 0 : dealers.Count,
                h.LogLUDateTime,
                h.LogLUBy
            });
        });

        // ===== 3. Lookup cho FrmAuto_MapVIN_Storage_Available (Auto_MapVIN_DistributionSumRate) =====
        g.MapGet("/auto-mapvin-distsum-rates/lookups", async (AppDbContext db, ITenantContext t) =>
        {
            var models = await db.CarModelStds
                .Where(m => m.OrgId == t.OrgId)
                .OrderBy(m => m.ModelCode)
                .Select(m => new { m.ModelCode, m.ModelName })
                .ToListAsync();

            var specs = await db.CarSpecs
                .Where(s => s.OrgId == t.OrgId && s.FlagActive == "1")
                .OrderBy(s => s.ModelCode).ThenBy(s => s.SpecCode)
                .Select(s => new { s.ModelCode, s.SpecCode, s.SpecDesc })
                .ToListAsync();

            var colors = (await db.MstCarColors
                    .Where(c => c.OrgId == t.OrgId && c.FlagActive == "1" && c.ColorExtCode != null && c.ColorExtCode != "")
                    .Select(c => new { c.ModelCode, c.ColorExtCode, c.ColorExtName, c.ColorExtNameVN })
                    .ToListAsync())
                .GroupBy(c => (c.ModelCode, c.ColorExtCode!))
                .Select(grp => grp.First())
                .OrderBy(c => c.ModelCode).ThenBy(c => c.ColorExtCode)
                .ToList();

            return Results.Ok(new { models, specs, colors });
        });

        // ===== 3b. Lưu tỷ lệ phân bổ tổng MapVIN (3 miền) — bắt buộc MBVal+MTVal+MNVal == 100 (Biz LIVE zTemp.0.20.MapVIN.cs:78566-78580) =====
        g.MapPost("/mapvin-distsum-rates/save", async (
            WhAutoMapVinDistSumRateSaveDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            if (dto.Rows is null)
                return Results.BadRequest(new { error = "Bảng Auto_MapVIN_DistributionSumRate trống.", code = "ErrHTC.Auto_MapVIN_DistributionSumRate_Save_Input_Auto_MapVIN_DistributionSumRateTblNotFound" });

            var isDelete = (dto.FlagIsDelete ?? "0").Trim() == "1";
            var by = GetActor(user);
            var now = DateTime.Now;

            var models = (await db.CarModelStds.Where(m => m.OrgId == t.OrgId).Select(m => m.ModelCode).ToListAsync())
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            var specKeys = (await db.CarSpecs.Where(s => s.OrgId == t.OrgId).Select(s => new { s.ModelCode, s.SpecCode }).ToListAsync())
                .Select(s => (s.ModelCode ?? "") + "|#|" + s.SpecCode)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            var colorKeys = (await db.MstCarColors.Where(c => c.OrgId == t.OrgId).Select(c => new { c.ModelCode, c.ColorExtCode }).ToListAsync())
                .Select(c => (c.ModelCode ?? "") + "|#|" + (c.ColorExtCode ?? ""))
                .ToHashSet(StringComparer.OrdinalIgnoreCase);

            foreach (var r in dto.Rows)
            {
                var mc = (r.ModelCode ?? "").Trim();
                var sp = (r.SpecCode ?? "").Trim();
                var ce = (r.ColorExtCode ?? "").Trim();
                if (!models.Contains(mc))
                    return Results.BadRequest(new { error = $"ModelCode '{mc}' không hợp lệ.", code = "ErrHTC.Auto_MapVIN_DistributionSumRate_Save_InvalidModelCode", modelCode = mc });
                if (!specKeys.Contains(mc + "|#|" + sp))
                    return Results.BadRequest(new { error = $"SpecCode '{sp}' không hợp lệ cho Model '{mc}'.", code = "ErrHTC.Auto_MapVIN_DistributionSumRate_Save_InvalidSpecCode", modelCode = mc, specCode = sp });
                if (!colorKeys.Contains(mc + "|#|" + ce))
                    return Results.BadRequest(new { error = $"ColorExtCode '{ce}' không hợp lệ cho Model '{mc}'.", code = "ErrHTC.Auto_MapVIN_DistributionSumRate_Save_InvalidColorExtCode", modelCode = mc, colorExtCode = ce });

                var mb = r.MBVal ?? 0m;
                var mt = r.MTVal ?? 0m;
                var mn = r.MNVal ?? 0m;
                if (!isDelete && (mb < 0m || mt < 0m || mn < 0m || mb + mt + mn != 100m))
                    return Results.BadRequest(new
                    {
                        error = $"Tổng tỷ lệ phân bổ 3 miền (MB={mb}, MT={mt}, MN={mn}) phải bằng đúng 100%.",
                        code = "ErrHTC.Auto_MapVIN_DistributionSumRate_Save_InvalidValue",
                        mbVal = mb, mtVal = mt, mnVal = mn
                    });
            }

            await using var tx = await db.Database.BeginTransactionAsync();
            try
            {
                var keys = dto.Rows.Select(r => ((r.ModelCode ?? "").Trim(), (r.SpecCode ?? "").Trim(), (r.ColorExtCode ?? "").Trim()))
                    .ToHashSet();
                var existing = await db.AutoMapVinDistSumRates.Where(x => x.OrgId == t.OrgId).ToListAsync();
                var toDelete = existing.Where(x => keys.Contains((x.ModelCode, x.SpecCode, x.ColorExtCode))).ToList();
                db.AutoMapVinDistSumRates.RemoveRange(toDelete);

                var inserted = 0;
                if (!isDelete)
                {
                    foreach (var r in dto.Rows)
                    {
                        db.AutoMapVinDistSumRates.Add(new AutoMapVinDistSumRate
                        {
                            OrgId = t.OrgId,
                            ModelCode = (r.ModelCode ?? "").Trim(),
                            SpecCode = (r.SpecCode ?? "").Trim(),
                            ColorExtCode = (r.ColorExtCode ?? "").Trim(),
                            MBVal = r.MBVal ?? 0m,
                            MTVal = r.MTVal ?? 0m,
                            MNVal = r.MNVal ?? 0m,
                            LogLUDateTime = now,
                            LogLUBy = by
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

        // ===== 8b. Tìm VIN tạo Đề nghị giải chấp — bổ sung cột MMSDocReqIdx (STT nội bộ, FrmCar_VIN_Get_ForReqRedeem.cs:315) =====
        g.MapGet("/reports/car-vin-for-req-redeem", async (
            AppDbContext db, ITenantContext t,
            string? vin, string? engineNo, string? cqNo, string? coNo, string? mortageBankCode, string? dealerCode,
            string? guaranteeNo, string? transportMinutesNo, string? dateExpired, string? transportMinutesStatus,
            string? documentsStatus, string? mortageEndDate, string? typeCRR, string? bankCodeMonitor) =>
        {
            if (mortageEndDate == "0" || mortageEndDate == "1")
                return Results.Ok(new { count = 0, items = Array.Empty<object>() });

            var typeCRRSet = (typeCRR ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries)
                .Select(x => x.Trim()).Where(x => x.Length > 0).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var tmStatusSet = (transportMinutesStatus ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries)
                .Select(x => x.Trim()).Where(x => x.Length > 0).ToHashSet(StringComparer.OrdinalIgnoreCase);

            var liveMortgage = await db.ReqMortgageCars.Where(x => x.OrgId == t.OrgId && x.RMDtlStatus == "A").AsNoTracking().ToListAsync();
            var vinsWithMortgage = liveMortgage.Select(x => x.VIN).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

            var q = db.CarVinMasters.Where(c => c.OrgId == t.OrgId && c.CarId != null && vinsWithMortgage.Contains(c.VIN));
            if (!string.IsNullOrWhiteSpace(vin)) q = q.Where(c => c.VIN == vin.Trim());
            if (!string.IsNullOrWhiteSpace(engineNo)) q = q.Where(c => c.EngineNo == engineNo.Trim());
            if (!string.IsNullOrWhiteSpace(cqNo)) q = q.Where(c => c.CQNo == cqNo.Trim());
            if (!string.IsNullOrWhiteSpace(coNo)) q = q.Where(c => c.CONo == coNo.Trim());
            if (!string.IsNullOrWhiteSpace(mortageBankCode)) q = q.Where(c => c.MortageBankCode == mortageBankCode.Trim());
            if (!string.IsNullOrWhiteSpace(documentsStatus)) q = q.Where(c => c.DocumentsStatus == documentsStatus.Trim());
            if (!string.IsNullOrWhiteSpace(dealerCode)) q = q.Where(c => c.DealerCode == dealerCode.Trim());
            var cars = await q.AsNoTracking().ToListAsync();

            var vins0 = cars.Select(c => c.VIN).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            var docReqCarsByVin = (await db.DocReqCars.Where(x => x.OrgId == t.OrgId && vins0.Contains(x.Vin)).AsNoTracking().ToListAsync())
                .GroupBy(x => x.Vin, StringComparer.OrdinalIgnoreCase).ToDictionary(grp => grp.Key, grp => grp.ToList(), StringComparer.OrdinalIgnoreCase);
            var docReqHdrAll = (await db.DocReqs.Where(h => h.OrgId == t.OrgId).AsNoTracking().ToListAsync()).ToDictionary(h => h.Id);
            cars = cars.Where(c => docReqCarsByVin.ContainsKey(c.VIN)).ToList();

            var carIds = cars.Select(c => c.CarId!).Distinct().ToList();
            var grt = await (from gd in db.BankGuaranteeDtls
                             where gd.OrgId == t.OrgId && gd.GuaranteeDetailStatus == "A"
                             join h in db.BankGuarantees on gd.GuaranteeId equals h.Id
                             where h.OrgId == t.OrgId && h.Status == "A"
                             select new { gd, h }).ToListAsync();
            var grtByVin = grt.GroupBy(x => x.gd.VIN, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(grp => grp.Key, grp => grp.First(), StringComparer.OrdinalIgnoreCase);
            if (!string.IsNullOrWhiteSpace(guaranteeNo))
                cars = cars.Where(c => grtByVin.TryGetValue(c.VIN, out var gv) && gv.h.GuaranteeNo == guaranteeNo.Trim()).ToList();
            if (!string.IsNullOrWhiteSpace(bankCodeMonitor))
                cars = cars.Where(c => grtByVin.TryGetValue(c.VIN, out var gv) && gv.h.BankCodeMonitor == bankCodeMonitor.Trim()).ToList();
            if (dateExpired == "0") cars = cars.Where(c => grtByVin.TryGetValue(c.VIN, out var gv) && gv.gd.DateExpired != null).ToList();
            else if (dateExpired == "1") cars = cars.Where(c => !grtByVin.TryGetValue(c.VIN, out var gv) || gv.gd.DateExpired == null).ToList();

            var transp = await db.TransportMinutesCars.Where(x => x.OrgId == t.OrgId && x.CarId != null && carIds.Contains(x.CarId)).AsNoTracking().ToListAsync();
            var transpHdr = (await db.TransportMinutes.Where(x => x.OrgId == t.OrgId).AsNoTracking().ToListAsync()).ToDictionary(x => x.Id);
            var transpByCarId = transp.GroupBy(x => x.CarId!).ToDictionary(grp => grp.Key, grp => grp.Select(x =>
                transpHdr.TryGetValue(x.MinutesId, out var h) ? h : null).Where(h => h != null).Select(h => h!).ToList());
            if (!string.IsNullOrWhiteSpace(transportMinutesNo))
                cars = cars.Where(c => transpByCarId.TryGetValue(c.CarId!, out var tl) && tl.Any(h => h.TransportMinutesNo == transportMinutesNo.Trim())).ToList();
            if (tmStatusSet.Count > 0)
                cars = cars.Where(c => transpByCarId.TryGetValue(c.CarId!, out var tl) && tl.Any(h => tmStatusSet.Contains(h.Status))).ToList();

            var specs = (await db.CarSpecs.Where(s => s.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(s => s.SpecCode).ToDictionary(grp => grp.Key, grp => grp.First());
            var dealers = (await db.Dealers.Where(d => d.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(d => d.DealerCode).ToDictionary(grp => grp.Key, grp => grp.First());
            var today = DateTime.Today;

            var rows = new List<object>();
            foreach (var c in cars)
            {
                var docRows = docReqCarsByVin[c.VIN];
                var qualifying = docRows.Where(dr => docReqHdrAll.TryGetValue(dr.DocReqId, out var h) && h != null
                        && ((dr.DRDtlStatus == "A2" && h.TypeCRR == "NORMAL")
                            || (dr.DRDtlStatus == "A1" && (h.TypeCRR == "DEALER" || h.TypeCRR == "SPECIAL"))))
                    .Select(dr => (dr.DRDtlStatus, TypeCRR: docReqHdrAll[dr.DocReqId].TypeCRR)).ToList();
                string? typeDMReq = null;
                if (qualifying.Count == 1)
                    typeDMReq = qualifying[0].TypeCRR == "NORMAL" ? "GUARANTEE" : "DIRECT";
                else if (qualifying.Count == 2
                         && qualifying.Any(x => x.TypeCRR == "NORMAL" && x.DRDtlStatus == "A2")
                         && qualifying.Any(x => x.TypeCRR == "SPECIAL" && x.DRDtlStatus == "A1"))
                    typeDMReq = "DIRECT";

                if (typeCRRSet.Count > 0 && !docRows.Any(dr => docReqHdrAll.TryGetValue(dr.DocReqId, out var h) && h != null && typeCRRSet.Contains(h.TypeCRR)))
                    continue;

                var first = docRows.FirstOrDefault(dr => docReqHdrAll.ContainsKey(dr.DocReqId));
                var firstHdr = first != null ? docReqHdrAll[first.DocReqId] : null;
                specs.TryGetValue(c.SpecCode ?? "", out var mcs);
                dealers.TryGetValue(c.DealerCode ?? "", out var md);
                grtByVin.TryGetValue(c.VIN, out var gv2);
                var reqMort = liveMortgage.FirstOrDefault(x => string.Equals(x.VIN, c.VIN, StringComparison.OrdinalIgnoreCase));
                transpByCarId.TryGetValue(c.CarId!, out var tmList);
                var tm0 = tmList?.FirstOrDefault();
                int qtyGrtDateRemain = gv2 != null && gv2.gd.DateExpired != null
                    ? Math.Max(0, (int)(today - gv2.gd.DateExpired.Value.Date).TotalDays) : 0;

                rows.Add(new
                {
                    c.VIN,
                    c.SpecCode,
                    SpecDescription = mcs?.SpecDesc,
                    c.ModelCode,
                    c.EngineNo,
                    c.CQNo,
                    c.CONo,
                    c.DeclarationNo,
                    c.MortageBankCode,
                    c.CarId,
                    c.DealerCode,
                    DealerName = md?.DealerName,
                    DRDtlStatus = first?.DRDtlStatus,
                    GuaranteeNo = gv2?.h.GuaranteeNo,
                    BankCode = gv2?.h.BankCode,
                    QtyGrtDateRemain = qtyGrtDateRemain,
                    BankCodeMonitor = gv2?.h.BankCodeMonitor,
                    c.DRFullDocDate,
                    c.DocumentsStatus,
                    TypeCRR = firstHdr?.TypeCRR,
                    DRListStatus = firstHdr?.Status,
                    TransportMinutesNo = tm0?.TransportMinutesNo,
                    TransportMinutesStatus = tm0?.Status,
                    c.OrderNoMnfPlMMS,
                    ReqRMNo = reqMort?.ReqMortgageId,
                    TypeDMReq = typeDMReq,
                    mmsDocReqIdx = c.MMSDocReqIdx ?? reqMort?.MMSDocReqIdx
                });
            }

            return Results.Ok(new { count = rows.Count, items = rows });
        });

        // ===== 5. Báo cáo lịch sử đổi màu xe theo CarID (port 1:1 FrmBC_LichSuDoiMauCarID.cs — Rpt_CarColorChangeHistory) =====
        g.MapGet("/reports/car-colorchange-history", async (
            AppDbContext db, ITenantContext t,
            DateTime? changeDateFrom, DateTime? changeDateTo,
            string? carId, string? soCode, string? dealerCode,
            bool? dataWH, string? cols, int? recordStart, int? recordCount) =>
        {
            var q = db.CarColorChanges.Where(c => c.OrgId == t.OrgId);
            if (changeDateFrom.HasValue)
            {
                var d0 = changeDateFrom.Value.Date;
                q = q.Where(c => c.ChangedAt >= d0);
            }
            if (changeDateTo.HasValue)
            {
                var d1 = changeDateTo.Value.Date.AddDays(1);
                q = q.Where(c => c.ChangedAt < d1);
            }
            if (!string.IsNullOrWhiteSpace(carId))
            {
                var cid = carId.Trim().ToUpperInvariant();
                q = q.Where(c => c.CarId != null && c.CarId.ToUpper().Contains(cid));
            }
            if (!string.IsNullOrWhiteSpace(soCode))
            {
                var so = soCode.Trim().ToUpperInvariant();
                q = q.Where(c => c.SOCode != null && c.SOCode.ToUpper().Contains(so));
            }
            if (!string.IsNullOrWhiteSpace(dealerCode))
            {
                var dc = dealerCode.Trim().ToUpperInvariant();
                q = q.Where(c => c.DealerCode == dc);
            }

            var all = await q.OrderBy(c => c.Id).AsNoTracking().ToListAsync();
            var myCount = all.Count;
            var start = recordStart ?? 0;
            var take = recordCount is > 0 ? recordCount.Value : myCount;
            var page = all.Skip(start).Take(take).ToList();

            var colors = await db.MstCarColors.Where(cl => cl.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var models = await db.CarModelStds.Where(m => m.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var specs = await db.CarSpecs.Where(s => s.OrgId == t.OrgId).AsNoTracking().ToListAsync();

            var items = page.Select((c, idx) =>
            {
                var oldCol = colors.FirstOrDefault(cl => cl.ColorCode == c.ColorCodeOld && (cl.ModelCode == c.ModelCode || string.IsNullOrEmpty(c.ModelCode)));
                var newCol = colors.FirstOrDefault(cl => cl.ColorCode == c.ColorCodeNew && (cl.ModelCode == c.ModelCode || string.IsNullOrEmpty(c.ModelCode)));
                var mdl = models.FirstOrDefault(m => m.ModelCode == c.ModelCode);
                var spc = specs.FirstOrDefault(s => s.SpecCode == c.SpecCode && (s.ModelCode == c.ModelCode || string.IsNullOrEmpty(c.ModelCode)));

                static string FormatColorName(MstCarColor? col, string? fallback)
                {
                    if (col is null) return fallback ?? "";
                    var ext = col.ColorExtNameVN ?? col.ColorExtName ?? fallback ?? "";
                    return string.IsNullOrEmpty(col.ColorIntNameVN) ? ext : $"{ext}/{col.ColorIntNameVN}";
                }

                return new
                {
                    index = start + idx + 1,
                    c.DealerCode,
                    carID = c.CarId,
                    c.SOCode,
                    c.ModelCode,
                    modelName = c.ModelName ?? mdl?.ModelName,
                    c.SpecCode,
                    specDecs = c.SpecDescription ?? spc?.SpecDesc,
                    oldColorCode = c.ColorCodeOld,
                    oldColorName = FormatColorName(oldCol, c.ColorCodeOld),
                    newColorCode = c.ColorCodeNew,
                    newColorName = FormatColorName(newCol, c.ColorCodeNew),
                    changeDate = c.ChangedAt,
                    c.ChangeBy
                };
            }).ToList();

            return Results.Ok(new
            {
                MyCount = myCount,
                count = items.Count,
                dataWH = dataWH ?? false,
                Rpt_CarColorChangeHistory = items
            });
        });

        // ===== 9. Hủy xe & cập nhật cờ (port 1:1 FrmCarCancel.cs — GetCarItems + CarCarUpdate02) =====
        g.MapGet("/car-cancel/cars", async (AppDbContext db, ITenantContext t, string? q, string? carIds, string? flagActive) =>
        {
            var statusFilter = (flagActive ?? "1").Trim().ToUpperInvariant();
            var idList = (carIds ?? "")
                .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);

            var carsQuery = db.CarVinMasters.Where(c => c.OrgId == t.OrgId);
            if (statusFilter != "ALL")
                carsQuery = carsQuery.Where(c => (c.FlagActive ?? "1") == statusFilter);

            if (idList.Count > 0)
            {
                var upperIds = idList.Select(x => x.ToUpperInvariant()).ToList();
                carsQuery = carsQuery.Where(c =>
                    (c.CarId != null && upperIds.Contains(c.CarId.ToUpper()))
                    || upperIds.Contains(c.VIN.ToUpper()));
            }
            else if (!string.IsNullOrWhiteSpace(q))
            {
                var kw = q.Trim().ToUpperInvariant();
                carsQuery = carsQuery.Where(c =>
                    (c.CarId != null && c.CarId.ToUpper().Contains(kw))
                    || c.VIN.ToUpper().Contains(kw)
                    || (c.SOCode != null && c.SOCode.ToUpper().Contains(kw)));
            }

            var cars = await carsQuery.OrderByDescending(c => c.Id).Take(500).AsNoTracking().ToListAsync();

            var specs = (await db.CarSpecs.Where(s => s.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(s => s.SpecCode).ToDictionary(grp => grp.Key, grp => grp.First().SpecDesc);
            var colors = await db.MstCarColors.Where(cl => cl.OrgId == t.OrgId).AsNoTracking().ToListAsync();

            var carKeys = cars.Select(c => !string.IsNullOrWhiteSpace(c.CarId) ? c.CarId! : c.VIN).Distinct().ToList();
            var paidByCar = (await (from pd in db.PmtPaymentDetails
                                    join p in db.PmtPayments on pd.PaymentNo equals p.PaymentNo
                                    where pd.OrgId == t.OrgId && p.OrgId == t.OrgId
                                          && (p.PaymentStatus == "A" || p.PaymentStatus == "F")
                                          && pd.CarId != null && carKeys.Contains(pd.CarId)
                                    select new { pd.CarId, pd.Amount }).ToListAsync())
                .GroupBy(x => x.CarId!)
                .ToDictionary(grp => grp.Key, grp => grp.Sum(x => x.Amount ?? 0m));

            var mappedVinSet = cars.Where(c => !string.IsNullOrWhiteSpace(c.MappedVin)).Select(c => c.MappedVin!).Distinct().ToList();
            var vinCars = mappedVinSet.Count == 0
                ? new Dictionary<string, CarVinMaster>(StringComparer.OrdinalIgnoreCase)
                : (await db.CarVinMasters.Where(v => v.OrgId == t.OrgId && mappedVinSet.Contains(v.VIN)).AsNoTracking().ToListAsync())
                    .GroupBy(v => v.VIN, StringComparer.OrdinalIgnoreCase)
                    .ToDictionary(grp => grp.Key, grp => grp.First(), StringComparer.OrdinalIgnoreCase);

            var items = cars.Select(c =>
            {
                var key = !string.IsNullOrWhiteSpace(c.CarId) ? c.CarId! : c.VIN;
                var paid = paidByCar.TryGetValue(key, out var amt) ? amt : 0m;
                var pct = (c.UnitPriceActual ?? 0m) > 0m ? Math.Round(paid * 100m / c.UnitPriceActual!.Value, 0) : 0m;
                var col = colors.FirstOrDefault(cl => cl.ColorCode == c.ColorCode && (cl.ModelCode == c.ModelCode || string.IsNullOrEmpty(c.ModelCode)));
                var colorName = col is null ? c.ColorCode : $"{col.ColorExtNameVN ?? col.ColorExtName}/{col.ColorIntNameVN}";
                specs.TryGetValue(c.SpecCode ?? "", out var desc);

                CarVinMaster? vinCar = null;
                if (!string.IsNullOrWhiteSpace(c.MappedVin)) vinCars.TryGetValue(c.MappedVin, out vinCar);
                var cVinCode = vinCar?.ColorCode ?? (string.IsNullOrWhiteSpace(c.MappedVin) ? null : c.ColorCode);
                var vinCol = string.IsNullOrWhiteSpace(cVinCode) ? null
                    : colors.FirstOrDefault(cl => cl.ColorCode == cVinCode && (cl.ModelCode == (vinCar?.ModelCode ?? c.ModelCode) || string.IsNullOrEmpty(c.ModelCode)));
                var cVinName = vinCol is null ? cVinCode : $"{vinCol.ColorExtNameVN ?? vinCol.ColorExtName}/{vinCol.ColorIntNameVN}";

                return new
                {
                    carId = key,
                    vin = c.VIN,
                    c.ModelCode,
                    c.SpecCode,
                    description = desc,
                    c.ColorCode,
                    colorName,
                    colorVinCode = cVinCode,
                    colorVinName = cVinName,
                    c.SOCode,
                    paymentPercent = pct,
                    c.CarCancelRemark,
                    flagMapVIN = c.FlagMapVIN ?? "0",
                    flagEarlyCancel = c.FlagEarlyCancel ?? "0",
                    flagCarDeliveryOrder = c.FlagCarDeliveryOrder ?? "0",
                    flagTestCar = c.FlagTestCar ?? "0",
                    flagActive = c.FlagActive ?? "1",
                    c.CarCancelType,
                    c.MappedVin
                };
            }).ToList();

            return Results.Ok(new { count = items.Count, items });
        });

        g.MapPost("/car-cancel/update-flags", async (WhCarUpdateFlagsDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            var id = (dto.CarId ?? "").Trim();
            if (id.Length == 0)
                return Results.BadRequest(new { error = "Thiếu CarId/VIN.", code = "ErrHTC.CommonAppData_CarCarIdNotFound" });

            var car = await db.CarVinMasters.FirstOrDefaultAsync(c =>
                c.OrgId == t.OrgId && ((c.CarId != null && c.CarId == id) || c.VIN == id.ToUpperInvariant()));
            if (car is null)
                return Results.NotFound(new { error = $"Không tìm thấy xe '{id}'.", code = "ErrHTC.CommonAppData_CarCarIdNotFound", carId = id });
            if ((car.FlagActive ?? "1") != "1")
                return Results.BadRequest(new { error = $"Xe '{id}' không ở trạng thái hoạt động.", code = "ErrHTC.CommonAppData_CarInvalidFlagActive", carId = id });

            static string? StdFlag(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
            var flagMapVIN = StdFlag(dto.FlagMapVIN);
            var flagEarlyCancel = StdFlag(dto.FlagEarlyCancel);
            var flagCarDeliveryOrder = StdFlag(dto.FlagCarDeliveryOrder);
            var flagTestCar = StdFlag(dto.FlagTestCar);

            foreach (var (name, val) in new[] { ("FlagMapVIN", flagMapVIN), ("FlagEarlyCancel", flagEarlyCancel), ("FlagCarDeliveryOrder", flagCarDeliveryOrder), ("FlagTestCar", flagTestCar) })
            {
                if (val is not null && val != "0" && val != "1")
                    return Results.BadRequest(new { error = $"{name} chỉ nhận giá trị '0' hoặc '1'.", code = "ErrHTC.CarCarUpdate02" });
            }

            // Guard bất đối xứng 1:1 CarCarUpdate02_New20230306 (ERP.V15.DataWH.Release.20220125\TERP.BizHTC\DataWH\Biz.HTC.WH.My.cs:27394-27553)
            var nextMap = flagMapVIN ?? car.FlagMapVIN;
            var nextEarly = flagEarlyCancel ?? car.FlagEarlyCancel;
            if (!string.IsNullOrWhiteSpace(car.MappedVin) && nextMap != "1" && nextEarly != "0")
                return Results.BadRequest(new
                {
                    error = "Xe đã ghép VIN chỉ được tắt cờ FlagMapVIN khi FlagEarlyCancel = '0'.",
                    code = "ErrHTC.CarCarUpdate02_CarIdMappedVIN_InvalidFlagMapVINorFlagEarlyCancel",
                    carId = id,
                    vinMapped = car.MappedVin
                });

            if (dto.CarCancelRemark is not null) car.CarCancelRemark = dto.CarCancelRemark;
            if (flagMapVIN is not null) car.FlagMapVIN = flagMapVIN;
            if (flagEarlyCancel is not null) car.FlagEarlyCancel = flagEarlyCancel;
            if (flagCarDeliveryOrder is not null) car.FlagCarDeliveryOrder = flagCarDeliveryOrder;
            if (flagTestCar is not null) car.FlagTestCar = flagTestCar;
            car.LogLUDateTime = DateTime.Now;
            car.LogLUBy = GetActor(user);

            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                carId = car.CarId ?? car.VIN,
                vin = car.VIN,
                car.CarCancelRemark,
                car.FlagMapVIN,
                car.FlagEarlyCancel,
                car.FlagCarDeliveryOrder,
                car.FlagTestCar,
                car.LogLUDateTime,
                car.LogLUBy
            });
        });

        // ===== 9b. Hủy xe chuẩn mã lỗi ErrHTC.* (port 1:1 CarCarCancel_New20181119, Biz.HTC.WH.cs:58285) =====
        g.MapPost("/cancels", async (WhCarCancelDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            var rawKey = !string.IsNullOrWhiteSpace(dto.CarId) ? dto.CarId.Trim() : (dto.Vin ?? "").Trim();
            if (rawKey.Length == 0)
                return Results.BadRequest(new { error = "Thiếu CarId xe cần hủy.", code = "ErrHTC.CommonAppData_CarCarIdNotFound" });
            if (string.IsNullOrWhiteSpace(dto.CancelTypeCode) || dto.CancelTypeCode.Trim().ToUpperInvariant() == "NONE")
                return Results.BadRequest(new { error = "Cần loại hủy (CancelTypeCode) hợp lệ.", code = "ErrHTC.CarCarCancel_InvalidCarCancelType" });

            var keyUp = rawKey.ToUpperInvariant();
            var cvmC = await db.CarVinMasters.FirstOrDefaultAsync(x =>
                x.OrgId == t.OrgId && ((x.CarId != null && x.CarId.ToUpper() == keyUp) || x.VIN == keyUp));
            if (cvmC is null)
                return Results.NotFound(new { error = $"Không tìm thấy xe {rawKey}.", code = "ErrHTC.CommonAppData_CarCarIdNotFound", carId = rawKey });
            if ((cvmC.FlagActive ?? "1") != "1")
                return Results.BadRequest(new { error = $"Xe {rawKey} đang không hoạt động — không huỷ lại được.", code = "ErrHTC.CommonAppData_CarInvalidFlagActive", carId = rawKey });
            if ((cvmC.PaymentStatus ?? "P") != "P")
                return Results.BadRequest(new { error = $"Xe {rawKey} có PaymentStatus = '{cvmC.PaymentStatus}', chỉ hủy khi 'P'.", code = "ErrHTC.CommonAppData_CarInvalidPaymentStatus", carId = rawKey });
            if ((cvmC.DeliveryStatus ?? "P") != "P")
                return Results.BadRequest(new { error = $"Xe {rawKey} có DeliveryStatus = '{cvmC.DeliveryStatus}', chỉ hủy khi 'P'.", code = "ErrHTC.CommonAppData_CarInvalidDeliveryStatus", carId = rawKey });
            if ((cvmC.VINFreeStatus ?? "1") != "1" || !string.IsNullOrWhiteSpace(cvmC.MappedVin))
                return Results.BadRequest(new { error = $"Xe {rawKey} đã được map VIN — không hủy được.", code = "ErrHTC.CommonAppData_CarVINNotFree", carId = rawKey });

            var carIdC = string.IsNullOrWhiteSpace(cvmC.CarId) ? cvmC.VIN : cvmC.CarId!;
            var paidC = (await (from d in db.PmtPaymentDetails
                                join p in db.PmtPayments on d.PaymentNo equals p.PaymentNo
                                where d.OrgId == t.OrgId && p.OrgId == t.OrgId && d.CarId == carIdC && (p.PaymentStatus == "A" || p.PaymentStatus == "F")
                                select d.Amount).ToListAsync()).Sum(a => a ?? 0m);
            if (paidC != 0m)
                return Results.BadRequest(new { error = $"Xe {rawKey} đã phát sinh thanh toán — tổng thanh toán phải bằng 0.", code = "ErrHTC.CarCarCancel_PaymentMustBeZero", AmountTotal = paidC });

            if (await db.DeliveryOrderCars.AnyAsync(x =>
                x.OrgId == t.OrgId
                && ((x.CarId != null && x.CarId == carIdC) || x.Vin == cvmC.VIN)
                && (x.ConfirmStatus == "P" || x.ConfirmStatus == "A" || x.ConfirmStatus == "F")))
                return Results.BadRequest(new { error = $"Xe {rawKey} đang nằm trong lệnh giao xe (P/A/F) — không huỷ được.", code = "ErrHTC.CarCarCancel_CarDeliveryOrderExisting" });

            var code = "HX" + DateTime.Now.ToString("yyMMddHHmmss");
            var who = GetActor(user);
            var now = DateTime.Now;
            var c = new CarCancel
            {
                OrgId = t.OrgId,
                Code = code,
                Vin = cvmC.VIN,
                CancelTypeCode = dto.CancelTypeCode.Trim(),
                CarCancelRemark = dto.CarCancelRemark,
                FlagEarlyCancel = dto.FlagEarlyCancel,
                FlagMapVIN = dto.FlagMapVIN,
                Status = "Requested",
                CreatedBy = who,
                LogLUDateTime = now,
                LogLUBy = who
            };

            await using var tx = await db.Database.BeginTransactionAsync();
            try
            {
                db.CarCancels.Add(c);
                cvmC.FlagActive = "0";
                cvmC.CarCancelType = dto.CancelTypeCode.Trim();
                cvmC.CarCancelRemark = dto.CarCancelRemark;
                cvmC.CarCancelDate = now;
                cvmC.CarCancelBy = who;
                cvmC.LogLUDateTime = now;
                cvmC.LogLUBy = who;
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
                c.Code, carId = carIdC, c.Vin, status = c.Status, flagActive = cvmC.FlagActive,
                cvmC.CarCancelType, cvmC.CarCancelDate, cvmC.CarCancelBy,
                c.CreatedBy, c.LogLUDateTime, c.LogLUBy
            });
        });

        // ===== 11 & 12. Báo cáo xe đã xuất kho nhưng chưa hoàn tất nghĩa vụ giao dịch (port 1:1 FrmCarDeliOutButNotDuty / BySpec) =====
        g.MapGet("/reports/car-deli-out-but-not-duty", async (
            AppDbContext db, ITenantContext t,
            DateTime? dateFrom, DateTime? dateTo, DateTime? tDate,
            string? groupBy, bool? dataWH, string? buPattern) =>
        {
            var asOf = (tDate ?? DateTime.Now).Date;
            var pattern = string.IsNullOrWhiteSpace(buPattern) ? null : buPattern.Trim().TrimEnd('%').ToUpperInvariant();
            var mode = (groupBy ?? "dealer").Trim().ToLowerInvariant() == "spec" ? "spec" : "dealer";

            var dealers = await db.Dealers.Where(d => d.OrgId == t.OrgId)
                .Select(d => new { d.DealerCode, d.DealerName, d.BUCode }).ToListAsync();
            var dealerMap = dealers.GroupBy(d => d.DealerCode).ToDictionary(grp => grp.Key, grp => grp.First());
            var scope = dealers
                .Where(d => pattern is null || (d.BUCode ?? "").ToUpperInvariant().StartsWith(pattern))
                .Select(d => d.DealerCode).ToHashSet();

            var specsMap = (await db.CarSpecs.Where(s => s.OrgId == t.OrgId)
                    .Select(s => new { s.SpecCode, s.SpecDesc }).ToListAsync())
                .GroupBy(s => s.SpecCode).ToDictionary(grp => grp.Key, grp => grp.First().SpecDesc);

            var cdod = await db.DeliveryOrderCars
                .Where(x => x.OrgId == t.OrgId && (x.ConfirmStatus == "A" || x.ConfirmStatus == "F")
                            && x.DeliveryOutDate != null && x.DeliveryOutDate <= asOf)
                .Select(x => new { CarId = x.CarId ?? "", Key = x.CarId ?? x.Vin, x.Vin, x.DeliveryOutDate, x.DoId })
                .ToListAsync();

            var carsQuery = db.CarVinMasters.Where(c => c.OrgId == t.OrgId);
            if (dateFrom.HasValue)
            {
                var d0 = dateFrom.Value.Date;
                carsQuery = carsQuery.Where(c => (c.CreatedDate ?? c.LogLUDateTime) >= d0);
            }
            if (dateTo.HasValue)
            {
                var d1 = dateTo.Value.Date.AddDays(1);
                carsQuery = carsQuery.Where(c => (c.CreatedDate ?? c.LogLUDateTime) < d1);
            }
            // Join theo CarId 1:1 RptSQLQuery.cs:37058 (chỉ fallback VIN khi CarId null nếu cần, ưu tiên CarId thật)
            var byCarId = (await carsQuery.Where(c => c.CarId != null && c.CarId != "").AsNoTracking().ToListAsync())
                .GroupBy(c => c.CarId!, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(grp => grp.Key, grp => grp.First(), StringComparer.OrdinalIgnoreCase);

            var rows = cdod
                .Where(x => x.CarId.Length > 0 && byCarId.ContainsKey(x.CarId))
                .Select(x => new { Cdod = x, Car = byCarId[x.CarId] })
                .Where(z => z.Car.DealerCode != null && scope.Contains(z.Car.DealerCode))
                .ToList();

            var carIds = rows.Select(x => x.Cdod.Key).Distinct().ToList();
            var payDeposits = (await (from pd in db.PmtPaymentDetails
                                      join p in db.PmtPayments on pd.PaymentNo equals p.PaymentNo
                                      where pd.OrgId == t.OrgId && p.OrgId == t.OrgId
                                            && p.PaymentStatus == "F"
                                            && pd.GuaranteeNo == null
                                            && pd.CarId != null && carIds.Contains(pd.CarId)
                                      select new { pd.CarId, pd.Amount }).ToListAsync())
                .GroupBy(x => x.CarId!)
                .ToDictionary(grp => grp.Key, grp => grp.Sum(x => x.Amount ?? 0m));

            var grts = (await (from gd in db.BankGuaranteeDtls
                               join h in db.BankGuarantees on gd.GuaranteeId equals h.Id
                               where gd.OrgId == t.OrgId && h.OrgId == t.OrgId
                                     && (gd.GuaranteeDetailStatus == "A" || gd.GuaranteeDetailStatus == "F")
                                     && (h.Status == "A" || h.Status == "F")
                                     && gd.CarId != null && carIds.Contains(gd.CarId)
                               select new { gd.CarId, gd.GrtValue }).ToListAsync())
                .GroupBy(x => x.CarId!)
                .ToDictionary(grp => grp.Key, grp => grp.Sum(x => x.GrtValue));

            static (int b1, int b2, int b3, int b4, int b5, int b6) Buckets(int d) => (
                d is >= 1 and <= 15 ? 1 : 0,
                d is >= 16 and <= 30 ? 1 : 0,
                d is >= 31 and <= 60 ? 1 : 0,
                d is >= 61 and <= 180 ? 1 : 0,
                d is >= 181 and <= 360 ? 1 : 0,
                d >= 361 ? 1 : 0);

            var detailAll = rows.Select(z =>
            {
                var days = (int)(asOf - z.Cdod.DeliveryOutDate!.Value.Date).TotalDays;
                var (b1, b2, b3, b4, b5, b6) = Buckets(days);
                var depAmt = payDeposits.TryGetValue(z.Cdod.Key, out var dep) ? dep : 0m;
                var grtVal = grts.TryGetValue(z.Cdod.Key, out var gv) ? gv : 0m;
                var dutyCompletedAmount = depAmt + grtVal;
                var unitPrice = z.Car.UnitPriceActual ?? 0m;
                decimal? dutyCompletedPercent = unitPrice == 0m ? null : Math.Round(dutyCompletedAmount * 100m / unitPrice, 1);

                dealerMap.TryGetValue(z.Car.DealerCode ?? "", out var dlInfo);
                specsMap.TryGetValue(z.Car.SpecCode ?? "", out var spDesc);

                return new
                {
                    carId = z.Cdod.Key,
                    vin = z.Car.VIN,
                    modelCode = z.Car.ModelCode,
                    specCode = z.Car.SpecCode ?? "",
                    specDescription = spDesc,
                    colorCode = z.Car.ColorCode,
                    dealerCode = z.Car.DealerCode ?? "",
                    dealerName = dlInfo?.DealerName,
                    deliveryOutDate = z.Cdod.DeliveryOutDate,
                    daysOut = days,
                    type1_15 = b1,
                    type16_30 = b2,
                    type31_60 = b3,
                    type61_180 = b4,
                    type181_360 = b5,
                    type361 = b6,
                    totalBucket = b1 + b2 + b3 + b4 + b5 + b6,
                    paymentDeposit = depAmt,
                    guaranteeValue = grtVal,
                    dutyCompletedAmount,
                    dutyCompletedPercent
                };
            }).ToList();

            var notDutyRows = detailAll.Where(x => x.dutyCompletedPercent != null && x.dutyCompletedPercent < 100m).ToList();

            var summary = mode == "spec"
                ? notDutyRows.GroupBy(x => x.specCode).OrderBy(grp => grp.Key).Select(grp => new
                {
                    code = grp.Key,
                    name = grp.First().specDescription ?? "",
                    sum1_15 = grp.Sum(x => x.type1_15),
                    sum16_30 = grp.Sum(x => x.type16_30),
                    sum31_60 = grp.Sum(x => x.type31_60),
                    sum61_180 = grp.Sum(x => x.type61_180),
                    sum181_360 = grp.Sum(x => x.type181_360),
                    sum361 = grp.Sum(x => x.type361),
                    totalCar = grp.Sum(x => x.totalBucket)
                }).ToList()
                : notDutyRows.GroupBy(x => x.dealerCode).OrderBy(grp => grp.Key).Select(grp => new
                {
                    code = grp.Key,
                    name = grp.First().dealerName ?? "",
                    sum1_15 = grp.Sum(x => x.type1_15),
                    sum16_30 = grp.Sum(x => x.type16_30),
                    sum31_60 = grp.Sum(x => x.type31_60),
                    sum61_180 = grp.Sum(x => x.type61_180),
                    sum181_360 = grp.Sum(x => x.type181_360),
                    sum361 = grp.Sum(x => x.type361),
                    totalCar = grp.Sum(x => x.totalBucket)
                }).ToList();

            return Results.Ok(new
            {
                asOfDate = asOf,
                groupBy = mode,
                dataWH = dataWH ?? false,
                count = summary.Count,
                notDutyCount = notDutyRows.Count,
                summary,
                detail = notDutyRows
            });
        });

        app.MapWarehouseWave2Endpoints();
        app.MapWarehouseWave3Endpoints();
        app.MapWarehouseWave4Endpoints();
        app.MapWarehouseWave5Endpoints();
        app.MapWarehouseWave6Endpoints();
    }

    private static string GetActor(ClaimsPrincipal user) =>
        user.Identity?.Name ?? user.FindFirst("email")?.Value ?? user.FindFirst("sub")?.Value ?? "system";

    private static async Task<(string SpecCode, string DealerCode, string ExistingNo)?> FindMinInvRuleConflictAsync(
        AppDbContext db, Guid orgId, string? excludeNo, List<string> targetSpecs, string targetAllDealer, List<string> targetDealers)
    {
        var activeHeaders = await db.MinInvBalances
            .Where(x => x.OrgId == orgId && x.FlagActive == "1" && (excludeNo == null || x.StMinInvNo != excludeNo))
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

        var newDealers = targetAllDealer == "1" ? activeAllDealers.ToHashSet(StringComparer.OrdinalIgnoreCase)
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

public record WhMinInvCopyDto(string? SourceStMinInvNo, int TotalQty, string? FlagAllDealer, List<string>? Specs, List<string>? Dealers, string? Remark);
public record WhMinInvUpdateDealersDto(string? FlagAllDealer, List<string>? Dealers);
public record WhCarUpdateFlagsDto(string? CarId, string? CarCancelRemark, string? FlagMapVIN, string? FlagEarlyCancel, string? FlagCarDeliveryOrder, string? FlagTestCar);
public record WhAutoMapVinDistSumRateRowDto(string? ModelCode, string? SpecCode, string? ColorExtCode, decimal? MBVal, decimal? MTVal, decimal? MNVal);
public record WhAutoMapVinDistSumRateSaveDto(string? FlagIsDelete, List<WhAutoMapVinDistSumRateRowDto>? Rows);
public record WhCarCancelDto(string? CarId, string? Vin, string? CancelTypeCode, string? CarCancelRemark, string? FlagEarlyCancel, string? FlagMapVIN);

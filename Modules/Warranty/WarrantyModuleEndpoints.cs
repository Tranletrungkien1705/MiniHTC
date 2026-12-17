using System.Security.Claims;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using MiniHTC.Data;
using MiniHTC.Models;

namespace MiniHTC.Services;

/// <summary>
/// Module Bảo hành / Bulletin / Bảo trì xe kho / CSKH (12 màn canonical từ 2010.HTC & 2021.1.TCMotor).
/// Tách độc lập hoàn toàn với Program.cs — chỉ gắn 1 dòng `app.MapWarrantyModuleEndpoints();`.
/// </summary>
public static class WarrantyModuleEndpoints
{
    private static readonly Regex BulletinNoSpecialRegex = new(@"[~`!@#$%^&*()+=[\]{}\\|;:'"",<>/?]", RegexOptions.Compiled);
    private static readonly Regex VinFormatRegex = new(@"^[a-zA-Z][\w\.-]*[a-zA-Z0-9]*[0-9]$", RegexOptions.Compiled);

    private static string Who(ClaimsPrincipal user) =>
        user.Identity?.Name ?? user.FindFirst("email")?.Value ?? user.FindFirst("sub")?.Value ?? "system";

    private static string Norm(string? s) => (s ?? "").Trim().ToUpperInvariant();

    /// <summary>
    /// Đảm bảo index/schema phụ trợ tồn tại idempotent cho cả SQLite và PostgreSQL.
    /// </summary>
    internal static void EnsureWarrantyIndexes(WebApplication app)
    {
        try
        {
            using var scope = app.Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var stmts = db.Database.IsNpgsql()
                ? new[]
                {
                    "CREATE INDEX IF NOT EXISTS \"IX_War_BulletinVin_Org_No\" ON public.\"BulletinVins\" (\"OrgId\", \"BulletinNo\")",
                    "CREATE INDEX IF NOT EXISTS \"IX_War_BulletinDtl_Org_No\" ON public.\"BulletinDtls\" (\"OrgId\", \"BulletinNo\")",
                    "CREATE INDEX IF NOT EXISTS \"IX_War_CustomerCareMaint_Org_No\" ON public.\"CustomerCareMaintances\" (\"OrgId\", \"CareNo\")"
                }
                : new[]
                {
                    "CREATE INDEX IF NOT EXISTS \"IX_War_BulletinVin_Org_No\" ON \"BulletinVins\" (\"OrgId\", \"BulletinNo\")",
                    "CREATE INDEX IF NOT EXISTS \"IX_War_BulletinDtl_Org_No\" ON \"BulletinDtls\" (\"OrgId\", \"BulletinNo\")",
                    "CREATE INDEX IF NOT EXISTS \"IX_War_CustomerCareMaint_Org_No\" ON \"CustomerCareMaintances\" (\"OrgId\", \"CareNo\")"
                };
            foreach (var sql in stmts)
            {
                try { db.Database.ExecuteSqlRaw(sql); } catch (Exception ex) { Console.Error.WriteLine($"[MiniHTC] WarrantyModuleEndpoints non-critical fallback: {ex.Message}"); }
            }
        }
        catch (Exception ex) { Console.Error.WriteLine($"[MiniHTC] WarrantyModuleEndpoints non-critical fallback: {ex.Message}"); }
    }

    private static async Task<List<WarrantyChartRow>> ComputeWarrantyChartRowsAsync(
        AppDbContext db, Guid orgId, DateTime dateFrom, DateTime dateTo)
    {
        var claims = await db.ServiceWarrantyClaims
            .Where(c => c.OrgId == orgId && c.CreatedAt >= dateFrom && c.CreatedAt <= dateTo)
            .Select(c => new { c.Id, c.DealerCode, c.Vin, c.CarID, c.ModelID, c.CreatedAt })
            .ToListAsync();
        if (claims.Count == 0) return new();

        var claimIds = claims.Select(c => c.Id).ToList();
        var partItems = await db.WarrantyClaimPartItems
            .Where(p => p.OrgId == orgId && claimIds.Contains(p.ClaimId) && p.WarrantyStatus == "ACCE")
            .Select(p => new { p.ClaimId, p.Factor, p.Price, p.Quantity, p.Vat })
            .ToListAsync();
        var partMap = partItems
            .GroupBy(p => p.ClaimId)
            .ToDictionary(g => g.Key, g => g.Sum(p => p.Factor * p.Price * p.Quantity * (1m + p.Vat * 0.01m)));

        var serItems = await db.WarrantyClaimServiceItems
            .Where(s => s.OrgId == orgId && claimIds.Contains(s.ClaimId) && s.WarrantyStatus == "ACCE")
            .Select(s => new { s.ClaimId, s.Factor, s.Price, s.VAT })
            .ToListAsync();
        var serMap = serItems
            .GroupBy(s => s.ClaimId)
            .ToDictionary(g => g.Key, g => g.Sum(s => (s.Factor ?? 1m) * (s.Price ?? 0m) * (1m + (s.VAT ?? 0m) * 0.01m)));

        var cars = await db.ServiceCars.Where(c => c.OrgId == orgId)
            .Select(c => new { c.FrameNo, c.CarID, c.ModelCode }).ToListAsync();
        var carByVin = cars.GroupBy(c => Norm(c.FrameNo)).ToDictionary(g => g.Key, g => g.First());
        var carById = cars.Where(c => !string.IsNullOrWhiteSpace(c.CarID))
            .GroupBy(c => c.CarID!).ToDictionary(g => g.Key, g => g.First());

        var vinOrgs = await db.MstVinModelOrginals.Where(v => v.OrgId == orgId && v.FlagActive == "1")
            .Select(v => new { v.VINCode, v.ModelCode, v.OrginalCode }).ToListAsync();
        var vinOrgMap = vinOrgs.GroupBy(v => Norm(v.VINCode)).ToDictionary(g => g.Key, g => g.First());

        return claims.Select(c =>
        {
            var vin = Norm(c.Vin);
            if (vin.Length == 0 && !string.IsNullOrWhiteSpace(c.CarID) && carById.TryGetValue(c.CarID, out var cb))
                vin = Norm(cb.FrameNo);

            string? orginal = null;
            string? modelCarSv = null;
            if (vin.Length >= 5 && vinOrgMap.TryGetValue(vin[..5], out var m5))
            {
                orginal = m5.OrginalCode;
                modelCarSv = m5.ModelCode;
            }
            else if (vin.Length >= 4 && vinOrgMap.TryGetValue(vin[..4], out var m4))
            {
                orginal = m4.OrginalCode;
                modelCarSv = m4.ModelCode;
            }
            if (string.IsNullOrWhiteSpace(modelCarSv))
            {
                if (vin.Length > 0 && carByVin.TryGetValue(vin, out var cv)) modelCarSv = cv.ModelCode;
                else modelCarSv = c.ModelID;
            }

            return new WarrantyChartRow(
                c.DealerCode ?? "",
                c.CreatedAt.ToString("yyyy-MM"),
                orginal,
                modelCarSv,
                partMap.TryGetValue(c.Id, out var ap) ? ap : 0m,
                serMap.TryGetValue(c.Id, out var asv) ? asv : 0m
            );
        }).ToList();
    }

    public static void MapWarrantyModuleEndpoints(this WebApplication app)
    {
        if (!DbUtil.ShouldDeferSeed(app.Configuration, app.Environment))
            EnsureWarrantyIndexes(app);
        app.MapWarrantyWave2Endpoints();
        app.MapWarrantyWave3Endpoints();
        app.MapWarrantyWave4Endpoints();
        app.MapWarrantyWave5Endpoints();

        var war = app.MapGroup("/api/war").RequireAuthorization();

        // =========================================================================
        // MÀN 1: FrmBaoCaoThiPhanBaoLanh_ChoVayDaiLy_ChiTietBLTheoDaiLy.cs (2010.HTC)
        // Nguồn: Rpt_PmtGuaranteeBankMarketSum_01_Dealer (RptSQLQuery.cs:13649) + PivotGrid form
        // =========================================================================
        war.MapGet("/baocao-thiphan-bl-chitiet-dl", async (
            AppDbContext db, ITenantContext t,
            string? monthFrom, string? monthTo, string? bankCode, string? dealerCode, string? guaranteeType) =>
        {
            DateTime? dtFrom = null, dtTo = null;
            if (!string.IsNullOrWhiteSpace(monthFrom))
            {
                if (!DateTime.TryParse((monthFrom.Trim().Length == 7 ? monthFrom.Trim() + "-01" : monthFrom.Trim()), out var df))
                    return Results.BadRequest(new { error = "Từ tháng không hợp lệ (yyyy-MM)." });
                dtFrom = new DateTime(df.Year, df.Month, 1);
            }
            if (!string.IsNullOrWhiteSpace(monthTo))
            {
                if (!DateTime.TryParse((monthTo.Trim().Length == 7 ? monthTo.Trim() + "-01" : monthTo.Trim()), out var dt))
                    return Results.BadRequest(new { error = "Đến tháng không hợp lệ (yyyy-MM)." });
                dtTo = new DateTime(dt.Year, dt.Month, 1).AddMonths(1).AddDays(-1);
            }
            if (dtFrom.HasValue && dtTo.HasValue && dtFrom.Value.AddMonths(24) < dtTo.Value)
                return Results.BadRequest(new { error = "Thời gian tìm kiếm không được vượt quá 24 tháng!" });

            var activeDtlGrtIds = await db.BankGuaranteeDtls
                .Where(d => d.OrgId == t.OrgId && d.GuaranteeDetailStatus == "A")
                .Select(d => d.GuaranteeId)
                .Distinct()
                .ToListAsync();
            var grtQ = db.BankGuarantees.Where(g => g.OrgId == t.OrgId && g.Status == "A" && activeDtlGrtIds.Contains(g.Id));
            if (dtFrom.HasValue) grtQ = grtQ.Where(g => g.DateOpen >= dtFrom.Value);
            if (dtTo.HasValue) grtQ = grtQ.Where(g => g.DateOpen <= dtTo.Value);
            if (!string.IsNullOrWhiteSpace(guaranteeType))
            {
                var gt = Norm(guaranteeType);
                grtQ = grtQ.Where(g => g.GuaranteeType == gt);
            }
            if (!string.IsNullOrWhiteSpace(dealerCode))
            {
                var dl = Norm(dealerCode);
                grtQ = grtQ.Where(g => g.DealerCode == dl);
            }

            var banks = await db.MstBanks.Where(b => b.OrgId == t.OrgId)
                .Select(b => new { b.BankCode, b.BankName, b.BankCodeParent })
                .ToListAsync();
            var bankMap = banks.GroupBy(b => b.BankCode).ToDictionary(g => g.Key, g => g.First());

            var dealers = await db.Dealers.Where(d => d.OrgId == t.OrgId)
                .Select(d => new { d.DealerCode, d.DealerName })
                .ToListAsync();
            var dealerMap = dealers.GroupBy(d => d.DealerCode).ToDictionary(g => g.Key, g => g.First().DealerName);

            var raw = await grtQ.Select(g => new
            {
                g.BankCode,
                g.DealerCode,
                g.DateOpen,
                g.TotalAmount,
                Fee = g.Fee ?? 0m
            }).ToListAsync();

            var bkFilter = string.IsNullOrWhiteSpace(bankCode) ? null : Norm(bankCode);
            var enriched = raw.Select(g =>
            {
                var parentCode = bankMap.TryGetValue(g.BankCode, out var bInfo) && !string.IsNullOrWhiteSpace(bInfo.BankCodeParent)
                    ? bInfo.BankCodeParent!
                    : g.BankCode;
                return new
                {
                    BankCodeParent = parentCode,
                    DealerCode = g.DealerCode,
                    DealerName = dealerMap.TryGetValue(g.DealerCode, out var dn) ? dn : g.DealerCode,
                    MonthOpen = g.DateOpen.HasValue ? g.DateOpen.Value.ToString("yyyy-MM") : "(chưa rõ)",
                    g.TotalAmount,
                    TotalAmountFee = Math.Round(g.TotalAmount * g.Fee / 100m, 2)
                };
            }).Where(x => bkFilter is null || x.BankCodeParent == bkFilter).ToList();

            var totalAllByMonthDealer = enriched
                .GroupBy(x => new { x.MonthOpen, x.DealerCode })
                .ToDictionary(g => (g.Key.MonthOpen, g.Key.DealerCode), g => g.Sum(x => x.TotalAmount));

            var grandTotal = enriched.Sum(x => x.TotalAmount);

            var rows = enriched
                .GroupBy(x => new { x.BankCodeParent, x.DealerCode, x.DealerName, x.MonthOpen })
                .Select(g =>
                {
                    var totalAmount = g.Sum(x => x.TotalAmount);
                    var totalAmountFee = g.Sum(x => x.TotalAmountFee);
                    var totalDealerMonth = totalAllByMonthDealer.TryGetValue((g.Key.MonthOpen, g.Key.DealerCode), out var tm) ? tm : 0m;
                    var marketPercent = totalDealerMonth != 0m ? Math.Round(totalAmount * 100m / totalDealerMonth, 2) : 0m;
                    var feeAvg = totalAmount != 0m ? Math.Round(totalAmountFee * 100m / totalAmount, 2) : 0m;
                    var bankName = bankMap.TryGetValue(g.Key.BankCodeParent, out var pb) ? pb.BankName : g.Key.BankCodeParent;
                    return new
                    {
                        bankCodeParent = g.Key.BankCodeParent,
                        bankName,
                        dealerCode = g.Key.DealerCode,
                        dealerName = g.Key.DealerName,
                        monthOpen = g.Key.MonthOpen,
                        totalAmount,
                        totalAmountFee,
                        marketPercent,
                        feeAvg
                    };
                })
                .OrderBy(r => r.dealerCode).ThenBy(r => r.bankCodeParent).ThenBy(r => r.monthOpen)
                .ToList();

            var grandFee = enriched.Sum(x => x.TotalAmountFee);
            return Results.Ok(new
            {
                count = rows.Count,
                grandTotalAmount = grandTotal,
                grandTotalFee = grandFee,
                grandAvgFee = grandTotal != 0m ? Math.Round(grandFee * 100m / grandTotal, 2) : 0m,
                rows
            });
        });

        // =========================================================================
        // MÀN 2: FrmMaintenanceSlipDetail.cs (2010.HTC/Maintenance)
        // Bảng: StoF_Maintain, StoF_MaintainMain, StoF_MaintainMix, Mst_MaintainTaskItem, VIN_MaintainPeriod
        // =========================================================================
        war.MapGet("/maint-slip-detail/init", async (AppDbContext db, ITenantContext t) =>
        {
            var nextNo = "SFM" + DateTime.Now.ToString("yyMMddHHmmss");
            var tasks = await db.MstMaintainTaskItems
                .Where(x => x.OrgId == t.OrgId && x.FlagActive == "1")
                .OrderBy(x => x.MtnTkCode).ThenBy(x => x.ViewIdx).ThenBy(x => x.MtnTkItemCode)
                .Select(x => new
                {
                    x.MtnTkCode,
                    mtnTkType = x.MtnTkCode.StartsWith("TK") ? "TK" : "DK",
                    x.MtnTkItemCode,
                    x.MtnTkItemName,
                    x.ViewIdx
                }).ToListAsync();
            var mtnTypes = await db.MstMaintainTypes
                .Where(x => x.OrgId == t.OrgId && x.FlagActive == "1")
                .Select(x => new { x.MtnTp, x.ModelCode, x.MtnTpName, x.MtnTimes })
                .OrderBy(x => x.MtnTp).ThenBy(x => x.MtnTimes)
                .ToListAsync();
            return Results.Ok(new { suggestedNo = nextNo, date = DateTime.Now.ToString("yyyy-MM-dd"), tasks, mtnTypes });
        });

        war.MapGet("/maint-slip-detail/calc", async (AppDbContext db, ITenantContext t, string? stoFMtnType, int? qtyVin) =>
        {
            var tp = Norm(stoFMtnType);
            if (string.IsNullOrWhiteSpace(tp))
                return Results.BadRequest(new { error = "Chưa chọn loại bảo dưỡng.", code = "ErrHTC.StoF_Maintain_Save_InvalidStoFMtnType" });
            var qty = qtyVin ?? 0;
            if (qty <= 0)
                return Results.BadRequest(new { error = "Số lượng xe phải lớn hơn 0." });

            var vins = await db.CarVinMasters
                .Where(v => v.OrgId == t.OrgId && (v.FlagActive == null || v.FlagActive == "1"))
                .OrderBy(v => v.StoreDate).ThenBy(v => v.VIN)
                .Select(v => new
                {
                    v.VIN,
                    v.ModelCode,
                    v.SpecCode,
                    v.StoreDate,
                    StorageDate = v.StoreDate.HasValue ? v.StoreDate.Value.ToString("yyyy-MM-dd") : "",
                    Location = v.Location ?? v.StorageCodeCurrent ?? "HTMV"
                }).ToListAsync();

            var vinKeys = vins.Select(v => v.VIN).ToList();
            var histTimes = await db.CarMaintenances
                .Where(m => m.OrgId == t.OrgId && vinKeys.Contains(m.Vin))
                .GroupBy(m => m.Vin)
                .Select(g => new { Vin = g.Key, MaxTimes = g.Max(x => x.MtnTimes) })
                .ToListAsync();
            var timesMap = histTimes.ToDictionary(x => x.Vin, x => x.MaxTimes);
            var today = DateTime.Now.Date;

            var computed = vins.Select(v =>
            {
                var currTimes = timesMap.TryGetValue(v.VIN, out var ct) ? ct : 0;
                var nextTimes = currTimes + 1;
                var nextDue = v.StoreDate.HasValue ? v.StoreDate.Value.Date.AddDays(30 * nextTimes) : today;
                return new
                {
                    v.VIN,
                    v.ModelCode,
                    v.SpecCode,
                    v.StorageDate,
                    v.Location,
                    currTimes,
                    nextTimes,
                    nextDue
                };
            })
            .OrderBy(x => x.nextDue)
            .ThenBy(x => x.VIN)
            .Take(qty)
            .ToList();

            var rows = computed.Select((v, idx) => new
            {
                stt = idx + 1,
                vinNo = v.VIN,
                modelCode = v.ModelCode ?? "",
                specCode = v.SpecCode ?? "",
                storageDate = v.StorageDate,
                location = v.Location,
                mtnTp = tp == "PERMANENT" ? "PERMANENT" : tp,
                mtnTimesCurr = v.currTimes,
                mtnTimesNext = v.nextTimes,
                dueDate = v.nextDue.ToString("yyyy-MM-dd"),
                isDue = v.nextDue <= today
            }).ToList();

            return Results.Ok(new { count = rows.Count, stoFMtnType = tp, rows });
        });

        war.MapPost("/maint-slip-detail/import-calc", async (MaintSlipImportDto dto, AppDbContext db, ITenantContext t) =>
        {
            var tp = Norm(dto.StoFMtnType);
            if (string.IsNullOrWhiteSpace(tp))
                return Results.BadRequest(new { error = "Chưa chọn loại bảo dưỡng.", code = "ErrHTC.VIN_MaintainPeriod_CalcForImportVINMtn_InvalidMtnTypeInput" });
            var vinList = (dto.Vins ?? new()).Select(Norm).Where(v => v.Length > 0).Distinct().ToList();
            if (vinList.Count == 0)
                return Results.BadRequest(new { error = "Danh sách VIN import trống.", code = "ErrHTC.VIN_MaintainPeriod_CalcForImportVINMtntblTableBlank" });

            var found = await db.CarVinMasters
                .Where(v => v.OrgId == t.OrgId && vinList.Contains(v.VIN))
                .Select(v => new { v.VIN, v.ModelCode, v.StoreDate, v.Location, v.StorageCodeCurrent })
                .ToListAsync();
            var map = found.GroupBy(x => x.VIN).ToDictionary(g => g.Key, g => g.First());

            var rows = vinList.Select((vin, idx) =>
            {
                map.TryGetValue(vin, out var info);
                return new
                {
                    stt = idx + 1,
                    vinNo = vin,
                    modelCode = info?.ModelCode ?? "",
                    storageDate = info?.StoreDate.HasValue == true ? info.StoreDate.Value.ToString("yyyy-MM-dd") : "",
                    location = info?.Location ?? info?.StorageCodeCurrent ?? "",
                    mtnTp = tp,
                    foundInMaster = info != null
                };
            }).ToList();

            return Results.Ok(new { count = rows.Count, rows });
        });

        war.MapPost("/maint-slip-detail/save", async (MaintSlipDetailSaveDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            var mtnType = Norm(dto.StoFMtnType);
            if (string.IsNullOrWhiteSpace(mtnType))
                return Results.BadRequest(new { error = "Loại bảo dưỡng không hợp lệ.", code = "ErrHTC.StoF_Maintain_Save_InvalidStoFMtnType" });

            var mains = (dto.Mains ?? new()).Where(x => !string.IsNullOrWhiteSpace(x.VIN)).ToList();
            if (mains.Count == 0)
                return Results.BadRequest(new { error = "Danh sách xe (StoF_MaintainMain) không được trống.", code = "ErrHTC.StoF_Maintain_Save_StoFMaintainMainTableBlank" });

            var mixes = (dto.Mixes ?? new()).Where(x => !string.IsNullOrWhiteSpace(x.VIN) && !string.IsNullOrWhiteSpace(x.MtnTkItemCode)).ToList();
            if (mixes.Count == 0)
                return Results.BadRequest(new { error = "Chi tiết hạng mục (StoF_MaintainMix) không được trống.", code = "ErrHTC.StoF_Maintain_Save_StoFMaintainMixTableBlank" });

            var dupVin = mains.GroupBy(x => Norm(x.VIN)).FirstOrDefault(g => g.Count() > 1);
            if (dupVin != null)
                return Results.BadRequest(new { error = $"Số VIN {dupVin.Key} bị trùng trong phiếu." });

            var who = Who(user);
            var now = DateTime.Now;
            var sfMtnNo = string.IsNullOrWhiteSpace(dto.SfMtnNo) ? "SFM" + now.ToString("yyMMddHHmmss") : Norm(dto.SfMtnNo);

            var existing = await db.StoFMaintains.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.SfMtnNo == sfMtnNo);
            if (existing != null && existing.MtnStatus != "P")
                return Results.BadRequest(new { error = "Phiếu đã duyệt, không được sửa.", code = "ErrHTC.StoF_Maintain_Save_InvalidMtnStatus" });

            await using var tx = await db.Database.BeginTransactionAsync();
            try
            {
                if (existing is null)
                {
                    existing = new StoFMaintain
                    {
                        OrgId = t.OrgId,
                        SfMtnNo = sfMtnNo,
                        MtnType = mtnType,
                        Status = "Draft",
                        MtnStatus = "P",
                        MtnEvalStatus = "P",
                        QtyVIN = mains.Count,
                        CreateDateTime = now,
                        CreateBy = who,
                        LUDateTime = now,
                        LUBy = who,
                        Remark = dto.Remark,
                        LogLUDateTime = now,
                        LogLUBy = who
                    };
                    db.StoFMaintains.Add(existing);
                    await db.SaveChangesAsync();
                }
                else
                {
                    existing.MtnType = mtnType;
                    existing.QtyVIN = mains.Count;
                    existing.LUDateTime = now;
                    existing.LUBy = who;
                    if (dto.Remark is not null) existing.Remark = dto.Remark;
                    existing.LogLUDateTime = now;
                    existing.LogLUBy = who;
                    db.StoFMaintainMains.RemoveRange(await db.StoFMaintainMains.Where(x => x.OrgId == t.OrgId && x.StoFMaintainId == existing.Id).ToListAsync());
                    db.StoFMaintainMixes.RemoveRange(await db.StoFMaintainMixes.Where(x => x.OrgId == t.OrgId && x.SF_MtnNo == sfMtnNo).ToListAsync());
                }

                foreach (var c in mains)
                {
                    db.StoFMaintainMains.Add(new StoFMaintainMain
                    {
                        OrgId = t.OrgId,
                        StoFMaintainId = existing.Id,
                        SfMtnNo = sfMtnNo,
                        VIN = Norm(c.VIN),
                        MtnTp = string.IsNullOrWhiteSpace(c.MtnTp) ? mtnType : Norm(c.MtnTp),
                        ModelCode = c.ModelCode?.Trim(),
                        UserCodeMtn = c.UserCodeMtn?.Trim(),
                        StorageCodeInit = c.StorageCodeInit?.Trim(),
                        StorageCodeCurrent = c.StorageCodeCurrent?.Trim(),
                        BeforeMtnStatusMain = string.IsNullOrWhiteSpace(c.BeforeMtnStatusMain) ? "1" : c.BeforeMtnStatusMain.Trim(),
                        AfterMtnStatusMain = string.IsNullOrWhiteSpace(c.AfterMtnStatusMain) ? "1" : c.AfterMtnStatusMain.Trim(),
                        MtnStatusMain = "P",
                        MtnExtStatusMain = "NG",
                        MapLatitude = c.MapLatitude ?? 0m,
                        MapLongitude = c.MapLongitude ?? 0m,
                        Remark = c.Remark,
                        LogLUDateTime = now,
                        LogLUBy = who
                    });
                }

                foreach (var mx in mixes)
                {
                    db.StoFMaintainMixes.Add(new StoFMaintainMix
                    {
                        OrgId = t.OrgId,
                        SF_MtnNo = sfMtnNo,
                        VIN = Norm(mx.VIN),
                        MtnTp = string.IsNullOrWhiteSpace(mx.MtnTp) ? mtnType : Norm(mx.MtnTp),
                        ModelCode = mx.ModelCode?.Trim(),
                        MtnTkCode = Norm(mx.MtnTkCode),
                        MtnTkItemCode = Norm(mx.MtnTkItemCode),
                        MtnVal = mx.MtnVal ?? "",
                        MtnStatusMix = "P",
                        Remark = mx.Remark,
                        LogLUDateTime = now,
                        LogLUBy = who
                    });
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
                sfMtnNo,
                mtnType = existing.MtnType,
                qtyVIN = existing.QtyVIN,
                mains = mains.Count,
                mixes = mixes.Count,
                mtnStatus = existing.MtnStatus,
                mtnEvalStatus = existing.MtnEvalStatus
            });
        });

        war.MapGet("/maint-slip-detail/{sfMtnNo}", async (string sfMtnNo, AppDbContext db, ITenantContext t) =>
        {
            var no = Norm(sfMtnNo);
            var h = await db.StoFMaintains.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.SfMtnNo == no);
            if (h is null) return Results.NotFound(new { sfMtnNo = no });
            var mains = await db.StoFMaintainMains.Where(x => x.OrgId == t.OrgId && x.StoFMaintainId == h.Id)
                .Select(x => new
                {
                    x.VIN, x.MtnTp, x.ModelCode, x.UserCodeMtn, x.StorageCodeInit, x.StorageCodeCurrent,
                    x.BeforeMtnStatusMain, x.AfterMtnStatusMain, x.MtnStatusMain, x.Remark
                }).ToListAsync();
            var mixes = await db.StoFMaintainMixes.Where(x => x.OrgId == t.OrgId && x.SF_MtnNo == no)
                .Select(x => new
                {
                    x.VIN, x.MtnTp, x.ModelCode, x.MtnTkCode, x.MtnTkItemCode, x.MtnVal, x.MtnStatusMix
                }).ToListAsync();
            return Results.Ok(new { header = h, mains, mixes });
        });

        // =========================================================================
        // MÀN 3: FrmMngGrtClaim.cs (TERP.BankClient, 2010.HTC)
        // Nguồn: Pmt_GrtClaim_GetX_New20190313 (Biz.HTC.WH.My.cs:5848)
        // =========================================================================
        war.MapGet("/grt-claim/lookups", async (AppDbContext db, ITenantContext t) =>
        {
            var dealers = await db.Dealers.Where(d => d.OrgId == t.OrgId)
                .OrderBy(d => d.DealerCode)
                .Select(d => new { d.DealerCode, d.DealerName }).ToListAsync();
            var banks = await db.MstBanks.Where(b => b.OrgId == t.OrgId && b.FlagActive == "1")
                .OrderBy(b => b.BankCode)
                .Select(b => new { b.BankCode, b.BankName, b.FlagMonitorBank }).ToListAsync();
            var monitorBanks = banks.Where(b => b.FlagMonitorBank == "1").ToList();
            return Results.Ok(new { dealers, banks, monitorBanks });
        });

        war.MapGet("/grt-claim/search", async (
            AppDbContext db, ITenantContext t,
            string? grtClaimNo, string? dealerCode,
            DateTime? createdDateFrom, DateTime? createdDateTo,
            DateTime? signDateFrom, DateTime? signDateTo,
            string? carId, string? bankCodeMonitor, string? bankCode,
            string? guaranteeNo, string? bankGuaranteeNo, string? vin, string? dlrContractNo) =>
        {
            var hq = db.GrtClaims.Where(g => g.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(grtClaimNo))
            {
                var gcNo = Norm(grtClaimNo);
                hq = hq.Where(g => g.GrtClaimNo.ToUpper().Contains(gcNo));
            }
            if (!string.IsNullOrWhiteSpace(dealerCode))
            {
                var dl = Norm(dealerCode);
                hq = hq.Where(g => g.DealerCode.ToUpper() == dl);
            }
            if (createdDateFrom.HasValue) hq = hq.Where(g => g.CreatedAt >= createdDateFrom.Value.Date);
            if (createdDateTo.HasValue) hq = hq.Where(g => g.CreatedAt < createdDateTo.Value.Date.AddDays(1));
            if (signDateFrom.HasValue) hq = hq.Where(g => g.SignDate != null && g.SignDate >= signDateFrom.Value.Date);
            if (signDateTo.HasValue) hq = hq.Where(g => g.SignDate != null && g.SignDate < signDateTo.Value.Date.AddDays(1));

            bool hasDetailFilter = !string.IsNullOrWhiteSpace(carId) || !string.IsNullOrWhiteSpace(bankCodeMonitor)
                || !string.IsNullOrWhiteSpace(bankCode) || !string.IsNullOrWhiteSpace(guaranteeNo)
                || !string.IsNullOrWhiteSpace(bankGuaranteeNo) || !string.IsNullOrWhiteSpace(vin)
                || !string.IsNullOrWhiteSpace(dlrContractNo);

            var grts = await db.BankGuarantees.Where(g => g.OrgId == t.OrgId && g.Status == "A").AsNoTracking().ToListAsync();
            var grtMap = grts.ToDictionary(g => g.Id, g => g);
            var grtDtls = await db.BankGuaranteeDtls.Where(d => d.OrgId == t.OrgId && d.GuaranteeDetailStatus == "A").AsNoTracking().ToListAsync();
            var grtDtlByVin = grtDtls.Where(d => !string.IsNullOrWhiteSpace(d.VIN))
                .GroupBy(d => Norm(d.VIN)).ToDictionary(g => g.Key, g => g.First());

            if (hasDetailFilter)
            {
                var allCandidateIds = await hq.Select(h => h.Id).ToListAsync();
                var allDtls = await db.GrtClaimDetails
                    .Where(d => d.OrgId == t.OrgId && allCandidateIds.Contains(d.GrtClaimId))
                    .AsNoTracking().ToListAsync();
                var allVins = allDtls.Select(d => Norm(d.VIN)).Distinct().ToList();
                var allCars = await db.CarVinMasters.Where(c => c.OrgId == t.OrgId && allVins.Contains(c.VIN))
                    .ToDictionaryAsync(c => c.VIN);

                var matchedClaimIds = allDtls.Where(d =>
                {
                    var v = Norm(d.VIN);
                    allCars.TryGetValue(v, out var car);
                    grtDtlByVin.TryGetValue(v, out var gd);
                    BankGuarantee? gh = null;
                    if (gd != null) grtMap.TryGetValue(gd.GuaranteeId, out gh);
                    var bkCode = gh?.BankCode ?? d.BankCode ?? "";
                    var carIdVal = gd?.CarId ?? car?.CarId ?? "";
                    var grtNoVal = gh?.GuaranteeNo ?? "";
                    var bkGrtNoVal = gh?.BankGuaranteeNo ?? "";
                    var monVal = gh?.BankCodeMonitor ?? "";
                    var ctrVal = car?.DlrCtrNo ?? gd?.DlrCtrNo ?? "";
                    return (string.IsNullOrWhiteSpace(carId) || carIdVal.Contains(carId.Trim(), StringComparison.OrdinalIgnoreCase))
                        && (string.IsNullOrWhiteSpace(bankCodeMonitor) || Norm(monVal) == Norm(bankCodeMonitor))
                        && (string.IsNullOrWhiteSpace(bankCode) || Norm(bkCode) == Norm(bankCode))
                        && (string.IsNullOrWhiteSpace(guaranteeNo) || grtNoVal.Contains(guaranteeNo.Trim(), StringComparison.OrdinalIgnoreCase))
                        && (string.IsNullOrWhiteSpace(bankGuaranteeNo) || bkGrtNoVal.Contains(bankGuaranteeNo.Trim(), StringComparison.OrdinalIgnoreCase))
                        && (string.IsNullOrWhiteSpace(vin) || v.Contains(Norm(vin)))
                        && (string.IsNullOrWhiteSpace(dlrContractNo) || ctrVal.Contains(dlrContractNo.Trim(), StringComparison.OrdinalIgnoreCase));
                }).Select(d => d.GrtClaimId).Distinct().ToList();

                hq = hq.Where(h => matchedClaimIds.Contains(h.Id));
            }

            var headers = await hq.OrderByDescending(g => g.Id).Take(500).AsNoTracking().ToListAsync();
            var headerIds = headers.Select(h => h.Id).ToList();

            var details = await db.GrtClaimDetails
                .Where(d => d.OrgId == t.OrgId && headerIds.Contains(d.GrtClaimId))
                .AsNoTracking().ToListAsync();

            var dealers = await db.Dealers.Where(d => d.OrgId == t.OrgId)
                .Select(d => new { d.DealerCode, d.DealerName }).ToListAsync();
            var dealerMap = dealers.GroupBy(d => d.DealerCode).ToDictionary(g => g.Key, g => g.First().DealerName);

            var banks = await db.MstBanks.Where(b => b.OrgId == t.OrgId)
                .Select(b => new { b.BankCode, b.BankName }).ToListAsync();
            var bankMap = banks.GroupBy(b => b.BankCode).ToDictionary(g => g.Key, g => g.First().BankName);

            var vins = details.Select(d => Norm(d.VIN)).Distinct().ToList();
            var carMasters = await db.CarVinMasters.Where(c => c.OrgId == t.OrgId && vins.Contains(c.VIN)).AsNoTracking().ToListAsync();
            var carByVin = carMasters.GroupBy(c => c.VIN).ToDictionary(g => g.Key, g => g.First());

            var specs = await db.CarSpecs.Where(s => s.OrgId == t.OrgId)
                .Select(s => new { s.SpecCode, s.SpecDesc }).ToListAsync();
            var specMap = specs.GroupBy(s => s.SpecCode).ToDictionary(g => g.Key, g => g.First().SpecDesc);

            var colors = await db.MstCarColors.Where(c => c.OrgId == t.OrgId)
                .Select(c => new { c.ModelCode, c.ColorCode, c.ColorExtNameVN, c.ColorIntNameVN }).ToListAsync();
            var colorMap = colors.GroupBy(c => (c.ModelCode, c.ColorCode))
                .ToDictionary(g => g.Key, g => $"{g.First().ColorExtNameVN}/{g.First().ColorIntNameVN}".Trim('/'));

            // Join & filter 1:1 theo Pmt_GrtClaim_GetX_New20190313
            var detailRows = details.Select(d =>
            {
                var v = Norm(d.VIN);
                carByVin.TryGetValue(v, out var car);
                grtDtlByVin.TryGetValue(v, out var gd);
                BankGuarantee? gh = null;
                if (gd != null) grtMap.TryGetValue(gd.GuaranteeId, out gh);

                var bkCode = gh?.BankCode ?? d.BankCode ?? "";
                var modelCode = car?.ModelCode ?? "";
                var colorCode = car?.ColorCode ?? "";
                var specCode = car?.SpecCode ?? "";
                var carIdVal = gd?.CarId ?? car?.CarId ?? "";

                return new
                {
                    d.GrtClaimId,
                    carId = carIdVal,
                    vin = v,
                    modelCode,
                    specCode,
                    specDesc = specMap.TryGetValue(specCode, out var sd) ? sd : "",
                    colorCode,
                    colorName = colorMap.TryGetValue((modelCode, colorCode), out var cn) ? cn : "",
                    unitPriceActual = car?.UnitPriceActual ?? d.UnitPrice,
                    guaranteeNo = gh?.GuaranteeNo ?? "",
                    bankGuaranteeNo = gh?.BankGuaranteeNo ?? "",
                    dateStart = gd?.DateStart,
                    dateOpen = gh?.DateOpen,
                    dateEnd = gd?.DateEnd,
                    grtValue = gd?.GrtValue ?? d.UnitPrice,
                    bankCode = bkCode,
                    bankName = bankMap.TryGetValue(bkCode, out var bn) ? bn : bkCode,
                    bankCodeMonitor = gh?.BankCodeMonitor ?? "",
                    dlrCtrNo = car?.DlrCtrNo ?? gd?.DlrCtrNo ?? "",
                    flagDealerContractDMS40 = car?.FlagDealerContractDMS40 ?? gd?.FlagDealerContractDMS40 ?? "0",
                    vinSignStatus = d.VinSignStatus
                };
            }).ToList();

            var filteredHeaderIds = headers.Select(h => h.Id).ToHashSet();

            var masterRows = headers.Where(h => filteredHeaderIds.Contains(h.Id)).Select(h =>
            {
                var fn = string.IsNullOrWhiteSpace(h.FileSigned) ? "" : Path.GetFileName(h.FileSigned.Trim());
                return new
                {
                    h.Id,
                    h.GrtClaimNo,
                    h.DealerCode,
                    dealerName = dealerMap.TryGetValue(h.DealerCode, out var dn) ? dn : h.DealerCode,
                    createdDate = h.CreatedAt,
                    h.SignDate,
                    h.SignStatus,
                    h.FileSigned,
                    fileName = fn,
                    h.FlagisHTC,
                    h.Remark,
                    cars = detailRows.Count(d => d.GrtClaimId == h.Id),
                    totalGrtValue = detailRows.Where(d => d.GrtClaimId == h.Id).Sum(d => d.grtValue)
                };
            }).ToList();

            var outDetails = detailRows.Where(d => filteredHeaderIds.Contains(d.GrtClaimId)).ToList();
            return Results.Ok(new { count = masterRows.Count, masters = masterRows, details = outDetails });
        });

        // =========================================================================
        // MÀN 4: FrmBulletinDealerSearch.cs (2021.1.TCMotor/Bulletin)
        // Nguồn: Blt_Bulletin_Get_byVin_New20221114
        // =========================================================================
        war.MapGet("/bulletin-dealer/search", async (AppDbContext db, ITenantContext t, string? vin, string? status) =>
        {
            var vinQ = Norm(vin);
            if (string.IsNullOrWhiteSpace(vinQ))
                return Results.BadRequest(new { error = "Số VIN bắt buộc nhập.", code = "ErrCarSv.Blt_Bulletin_VinEmpty" });

            var linkQ = db.BulletinVins.Where(v => v.OrgId == t.OrgId && v.VinNo == vinQ);
            if (!string.IsNullOrWhiteSpace(status))
            {
                var st = Norm(status);
                linkQ = linkQ.Where(v => (v.Status == null || v.Status == "" ? "P" : v.Status) == st);
            }
            else
            {
                // Mặc định form FrmBulletinDealerSearch truyền Constants.Blt_Bulletin_Status.P
                linkQ = linkQ.Where(v => v.Status == null || v.Status == "" || v.Status == "P");
            }

            var links = await linkQ.AsNoTracking().ToListAsync();
            var bNos = links.Select(l => l.BulletinNo).Distinct().ToList();
            var today = DateTime.Today;

            var bulletins = await db.Bulletins
                .Where(b => b.OrgId == t.OrgId && bNos.Contains(b.BulletinNo) && b.FlagActive == "1"
                            && (b.DateExpired == null || b.DateExpired >= today))
                .AsNoTracking().ToListAsync();
            var bMap = bulletins.ToDictionary(b => b.BulletinNo, b => b);

            var rows = links.Where(l => bMap.ContainsKey(l.BulletinNo)).Select(l =>
            {
                var b = bMap[l.BulletinNo];
                return new
                {
                    b.Id,
                    b.BulletinNo,
                    b.BulletinNoHMC,
                    b.Remark,
                    b.FileNameAttachment,
                    b.FileAttachment,
                    b.DateExpired,
                    b.CreateDate,
                    vinNo = l.VinNo,
                    dealerCode = l.DealerCode ?? "",
                    status = string.IsNullOrWhiteSpace(l.Status) ? "P" : l.Status
                };
            }).OrderByDescending(r => r.CreateDate).ThenBy(r => r.BulletinNo).ToList();

            return Results.Ok(new { count = rows.Count, vin = vinQ, rows });
        });

        war.MapPost("/bulletin-dealer/{bulletinNo}/vins/{vin}/status", async (
            string bulletinNo, string vin, WarBulletinVinStatusDto dto,
            AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            var no = Norm(bulletinNo);
            var v = Norm(vin);
            var st = Norm(dto.Status);
            if (st is not ("P" or "F"))
                return Results.BadRequest(new { error = "Trạng thái VIN bản tin chỉ nhận P hoặc F." });

            var link = await db.BulletinVins.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.BulletinNo == no && x.VinNo == v);
            if (link is null) return Results.NotFound(new { error = "Không tìm thấy dòng VIN trong bản tin.", code = "ErrCarSv.Blt_Bulletin_NotFound" });

            link.Status = st;
            if (!string.IsNullOrWhiteSpace(dto.DealerCode)) link.DealerCode = Norm(dto.DealerCode);
            link.LogLUDateTime = DateTime.Now;
            link.LogLUBy = Who(user);
            await db.SaveChangesAsync();
            return Results.Ok(new { link.BulletinNo, link.VinNo, link.DealerCode, link.Status, link.LogLUDateTime, link.LogLUBy });
        });

        // =========================================================================
        // MÀN 5: FrmBulletinHTCModify.cs (2021.1.TCMotor/Bulletin)
        // Nguồn: Blt_BulletinUpdate_20210224 & Blt_Bullentin_Delete
        // =========================================================================
        war.MapGet("/bulletin-modify/{bulletinNo}", async (string bulletinNo, AppDbContext db, ITenantContext t) =>
        {
            var no = Norm(bulletinNo);
            var b = await db.Bulletins.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.BulletinNo == no);
            if (b is null) return Results.NotFound(new { error = "Bản tin kỹ thuật không tồn tại.", code = "ErrCarSv.Blt_Bulletin_NotFound" });
            var vins = await db.BulletinVins.Where(v => v.OrgId == t.OrgId && v.BulletinNo == no)
                .OrderBy(v => v.VinNo)
                .Select(v => new { v.VinNo, v.DealerCode, v.Status, v.LogLUDateTime, v.LogLUBy }).ToListAsync();
            var details = await db.BulletinDtls.Where(d => d.OrgId == t.OrgId && d.BulletinNo == no)
                .OrderBy(d => d.SerCode).ThenBy(d => d.PartCode)
                .Select(d => new { d.SerCode, d.SerName, d.PartCode, d.PartName }).ToListAsync();
            return Results.Ok(new { bulletin = b, vins, details });
        });

        war.MapPut("/bulletin-modify/{bulletinNo}", async (
            string bulletinNo, WarBulletinModifyDto dto,
            AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            var keyNo = Norm(bulletinNo);
            var b = await db.Bulletins.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.BulletinNo == keyNo);
            if (b is null)
                return Results.NotFound(new { error = "Bản tin kỹ thuật không tồn tại.", code = "ErrCarSv.Blt_Bulletin_NotFound" });

            var newNo = Norm(string.IsNullOrWhiteSpace(dto.BulletinNo) ? keyNo : dto.BulletinNo);
            if (string.IsNullOrWhiteSpace(newNo))
                return Results.BadRequest(new { error = "Số bản tin kỹ thuật không được trống." });
            if (BulletinNoSpecialRegex.IsMatch(newNo))
                return Results.BadRequest(new { error = "Số bản tin kỹ thuật không được nhập ký tự đặc biệt." });
            if (newNo != keyNo && await db.Bulletins.AnyAsync(x => x.OrgId == t.OrgId && x.BulletinNo == newNo))
                return Results.BadRequest(new { error = "Số bản tin kỹ thuật đã tồn tại.", code = "ErrCarSv.Blt_BulletinNo_Exist" });

            if (string.IsNullOrWhiteSpace(dto.BulletinNoHMC))
                return Results.BadRequest(new { error = "Số bản tin HMC không được trống.", code = "ErrCarSv.Blt_Bulletin_InvalidBulletinNoHMC" });
            if (!dto.DateExpired.HasValue)
                return Results.BadRequest(new { error = "Ngày hết hạn bản tin không được trống." });
            if (string.IsNullOrWhiteSpace(dto.FileNameAttachment))
                return Results.BadRequest(new { error = "File đính kèm không được trống." });

            var vinLines = dto.Vins ?? new();
            if (vinLines.Count == 0)
                return Results.BadRequest(new { error = "Danh sách VIN chưa được nhập.", code = "ErrCarSv.Blt_Bulletin_DetailEmpty" });
            foreach (var vl in vinLines)
            {
                var v = (vl.VinNo ?? "").Trim();
                if (v.Length == 0)
                    return Results.BadRequest(new { error = "Số VIN chưa được nhập.", code = "ErrCarSv.Blt_Bulletin_VinEmpty" });
                if (v.Length != 17 || !VinFormatRegex.IsMatch(v))
                    return Results.BadRequest(new { error = $"Số vin {v} sai định dạng (phải đủ 17 ký tự chữ/số hợp lệ)." });
            }
            var dupVin = vinLines.GroupBy(x => Norm(x.VinNo)).FirstOrDefault(g => g.Count() > 1);
            if (dupVin != null)
                return Results.BadRequest(new { error = $"Số vin {dupVin.Key} đã bị trùng.", code = "ErrCarSv.Blt_Bulletin_VinNoDuplicate" });

            var dtlLines = dto.Details ?? new();
            if (dtlLines.Count == 0)
                return Results.BadRequest(new { error = "Danh sách công việc chưa được nhập.", code = "ErrCarSv.Blt_Bulletin_DtlEmpty" });
            foreach (var dl in dtlLines)
            {
                if (string.IsNullOrWhiteSpace(dl.SerCode))
                    return Results.BadRequest(new { error = "Mã công việc không được trống!", code = "ErrCarSv.Blt_Bulletin_SerCodeEmpty" });
            }
            var dupSer = dtlLines.GroupBy(x => (Norm(x.SerCode), Norm(x.PartCode))).FirstOrDefault(g => g.Count() > 1);
            if (dupSer != null)
                return Results.BadRequest(new { error = $"Mã công việc {dupSer.Key.Item1} và mã phụ tùng {dupSer.Key.Item2} đã bị trùng!" });

            var who = Who(user);
            var now = DateTime.Now;
            b.BulletinNo = newNo;
            b.BulletinNoHMC = dto.BulletinNoHMC.Trim();
            if (dto.Remark is not null) b.Remark = string.IsNullOrWhiteSpace(dto.Remark) ? null : dto.Remark.Trim();
            b.DateExpired = dto.DateExpired;
            if (dto.CreateDate.HasValue) b.CreateDate = dto.CreateDate;
            b.FileNameAttachment = dto.FileNameAttachment.Trim();
            // Anti-wipe: chỉ ghi đè FileAttachment khi client có gửi nội dung mới
            if (!string.IsNullOrEmpty(dto.FileAttachment)) b.FileAttachment = dto.FileAttachment;
            if (!string.IsNullOrWhiteSpace(dto.FlagActive) && dto.FlagActive.Trim() is ("0" or "1"))
                b.FlagActive = dto.FlagActive.Trim();
            b.LogLUDateTime = now;
            b.LogLUBy = who;

            db.BulletinDtls.RemoveRange(await db.BulletinDtls.Where(x => x.OrgId == t.OrgId && x.BulletinNo == keyNo).ToListAsync());
            db.BulletinVins.RemoveRange(await db.BulletinVins.Where(x => x.OrgId == t.OrgId && x.BulletinNo == keyNo).ToListAsync());

            foreach (var dl in dtlLines)
            {
                db.BulletinDtls.Add(new BulletinDtl
                {
                    OrgId = t.OrgId,
                    BulletinNo = newNo,
                    SerCode = dl.SerCode!.Trim(),
                    SerName = dl.SerName?.Trim(),
                    PartCode = (dl.PartCode ?? "").Trim(),
                    PartName = dl.PartName?.Trim()
                });
            }
            foreach (var vl in vinLines)
            {
                db.BulletinVins.Add(new BulletinVin
                {
                    OrgId = t.OrgId,
                    BulletinNo = newNo,
                    VinNo = Norm(vl.VinNo),
                    DealerCode = string.IsNullOrWhiteSpace(vl.DealerCode) ? null : Norm(vl.DealerCode),
                    Status = string.IsNullOrWhiteSpace(vl.Status) ? "P" : Norm(vl.Status),
                    LogLUDateTime = now,
                    LogLUBy = who
                });
            }

            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                b.BulletinNo, b.BulletinNoHMC, b.DateExpired, b.FileNameAttachment, b.FlagActive,
                vins = vinLines.Count, details = dtlLines.Count, b.LogLUDateTime, b.LogLUBy
            });
        });

        war.MapDelete("/bulletin-modify/{bulletinNo}", async (string bulletinNo, AppDbContext db, ITenantContext t) =>
        {
            var no = Norm(bulletinNo);
            var b = await db.Bulletins.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.BulletinNo == no);
            if (b is null)
                return Results.NotFound(new { error = "Bản tin kỹ thuật không tồn tại.", code = "ErrCarSv.Blt_Bulletin_NotFound" });

            var vins = await db.BulletinVins.Where(x => x.OrgId == t.OrgId && x.BulletinNo == no).ToListAsync();
            if (vins.Any(v => v.Status == "F" && !string.IsNullOrWhiteSpace(v.DealerCode)))
                return Results.BadRequest(new { error = "Bản tin đã được sử dụng (có VIN Status=F). Không được phép xóa.", code = "ErrCarSv.Blt_Bulletin_NotDelete" });

            if (await db.WarrantyClaimServiceItems.AnyAsync(s => s.OrgId == t.OrgId && s.BulletinID == b.Id))
                return Results.BadRequest(new { error = "Bản tin đã gắn vào đề nghị bảo hành. Không được phép xóa.", code = "ErrCarSv.Blt_Bulletin_NotDelete" });

            var dtls = await db.BulletinDtls.Where(x => x.OrgId == t.OrgId && x.BulletinNo == no).ToListAsync();
            db.BulletinVins.RemoveRange(vins);
            db.BulletinDtls.RemoveRange(dtls);
            db.Bulletins.Remove(b);
            await db.SaveChangesAsync();
            return Results.Ok(new { deleted = no, vinsDeleted = vins.Count, dtlsDeleted = dtls.Count });
        });

        // =========================================================================
        // MÀN 6: FrmBulletinHTCSearch.cs (2021.1.TCMotor/Bulletin)
        // Nguồn: Blt_BulletinSearch (master + VIN detail + service/part detail)
        // =========================================================================
        war.MapGet("/bulletin-htc/search", async (
            AppDbContext db, ITenantContext t,
            string? bulletinNo, string? vin, DateTime? createDateFrom, DateTime? createDateTo, bool? includeInactive) =>
        {
            var q = db.Bulletins.Where(b => b.OrgId == t.OrgId);
            if (includeInactive != true) q = q.Where(b => b.FlagActive == "1");
            if (!string.IsNullOrWhiteSpace(bulletinNo))
            {
                var bq = Norm(bulletinNo);
                q = q.Where(b => b.BulletinNo.ToUpper().Contains(bq));
            }
            if (createDateFrom.HasValue) q = q.Where(b => b.CreateDate >= createDateFrom.Value.Date);
            if (createDateTo.HasValue) q = q.Where(b => b.CreateDate < createDateTo.Value.Date.AddDays(1));

            var vinQ = Norm(vin);
            if (vinQ.Length > 0)
            {
                var matchedNos = await db.BulletinVins
                    .Where(v => v.OrgId == t.OrgId && v.VinNo.ToUpper().Contains(vinQ))
                    .Select(v => v.BulletinNo).Distinct().ToListAsync();
                q = q.Where(b => matchedNos.Contains(b.BulletinNo));
            }

            var bulletins = await q.OrderByDescending(b => b.CreateDate).ThenByDescending(b => b.Id).Take(500).AsNoTracking().ToListAsync();

            var bNos = bulletins.Select(b => b.BulletinNo).ToList();
            var vinRows = await db.BulletinVins.Where(v => v.OrgId == t.OrgId && bNos.Contains(v.BulletinNo))
                .Select(v => new { v.BulletinNo, v.VinNo, v.DealerCode, v.Status }).ToListAsync();
            var dtlRows = await db.BulletinDtls.Where(d => d.OrgId == t.OrgId && bNos.Contains(d.BulletinNo))
                .Select(d => new { d.BulletinNo, d.SerCode, d.SerName, d.PartCode, d.PartName }).ToListAsync();

            return Results.Ok(new
            {
                count = bulletins.Count,
                bulletins = bulletins.Select((b, idx) => new
                {
                    index = idx + 1,
                    b.Id, b.BulletinNo, b.BulletinNoHMC, b.CreateDate, b.DateExpired,
                    b.Remark, b.FileNameAttachment, b.FileAttachment, b.FlagActive, b.UserCreate,
                    vinCount = vinRows.Count(v => v.BulletinNo == b.BulletinNo),
                    dtlCount = dtlRows.Count(d => d.BulletinNo == b.BulletinNo)
                }),
                vins = vinRows,
                details = dtlRows
            });
        });

        // =========================================================================
        // MÀN 7: FrmCamp_CustomerList.cs (2021.1.TCMotor/Admin)
        // Nguồn: SerCustomerCarGetPaging_Camp (Ser_CustomerCar_Get) + FrmCampaignCreate.InsertCustomerList
        // =========================================================================
        war.MapGet("/camp-customers/search", async (
            AppDbContext db, ITenantContext t,
            string? cusName, string? plateNo, string? cusAddress, string? tradeMarkCode, string? modelId,
            int page = 1, int pageSize = 20) =>
        {
            if (page < 1) page = 1;
            if (pageSize < 1 || pageSize > 200) pageSize = 20;

            var cusQ = db.ServiceCustomers.Where(c => c.OrgId == t.OrgId && c.FlagActive == "1");
            if (!string.IsNullOrWhiteSpace(cusName)) cusQ = cusQ.Where(c => c.CusName.Contains(cusName.Trim()));
            if (!string.IsNullOrWhiteSpace(cusAddress)) cusQ = cusQ.Where(c => c.Address != null && c.Address.Contains(cusAddress.Trim()));

            var custs = await cusQ.AsNoTracking().ToListAsync();
            var cars = await db.ServiceCars.Where(c => c.OrgId == t.OrgId && c.FlagActive == "1").AsNoTracking().ToListAsync();
            var models = await db.ServiceModels.Where(m => m.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var modelByCode = models.GroupBy(m => m.ModelCode).ToDictionary(g => g.Key, g => g.First());

            var joined = (from cu in custs
                          join car in cars on cu.CusCode equals car.CusID into cj
                          from car in cj.DefaultIfEmpty()
                          select new
                          {
                              cusID = cu.CusCode,
                              cusName = cu.CusName,
                              dob = cu.DOB.HasValue ? cu.DOB.Value.ToString("yyyy-MM-dd") : "",
                              address = cu.Address ?? "",
                              mobile = cu.Mobile ?? "",
                              email = cu.Email ?? "",
                              contName = cu.ContName ?? "",
                              contTel = cu.ContTel ?? "",
                              cusMobile = cu.ContMobile ?? "",
                              contEmail = cu.ContEmail ?? "",
                              carID = car?.CarID ?? "",
                              plateNo = car?.PlateNo ?? "",
                              tradeMarkCode = car?.TradeMark ?? "",
                              modelCode = car?.ModelCode ?? "",
                              modelName = car?.ModelCode != null && modelByCode.TryGetValue(car.ModelCode, out var sm)
                                  ? (sm.ModelName ?? car.ModelCode) : (car?.ModelCode ?? "")
                          }).ToList();

            if (!string.IsNullOrWhiteSpace(plateNo))
                joined = joined.Where(x => x.plateNo.Contains(plateNo.Trim(), StringComparison.OrdinalIgnoreCase)).ToList();
            if (!string.IsNullOrWhiteSpace(tradeMarkCode))
            {
                var tm = Norm(tradeMarkCode);
                joined = joined.Where(x => Norm(x.tradeMarkCode) == tm).ToList();
            }
            if (!string.IsNullOrWhiteSpace(modelId))
            {
                var md = Norm(modelId);
                joined = joined.Where(x => Norm(x.modelCode) == md || Norm(x.modelName) == md).ToList();
            }

            var totalCount = joined.Count;
            var pageCount = (int)Math.Ceiling(totalCount / (double)pageSize);
            var items = joined.OrderBy(x => x.cusName).Skip((page - 1) * pageSize).Take(pageSize).ToList();

            var tradeMarks = cars.Select(c => c.TradeMark).Where(x => !string.IsNullOrWhiteSpace(x)).Distinct().OrderBy(x => x).ToList();
            var modelOpts = models.Select(m => new { m.ModelCode, m.ModelName, m.TradeMarkCode }).OrderBy(m => m.ModelCode).ToList();
            var campaigns = await db.Campaigns.Where(c => c.OrgId == t.OrgId).OrderByDescending(c => c.Id)
                .Select(c => new { c.CamNo, c.CamName }).Take(50).ToListAsync();

            return Results.Ok(new { page, pageSize, totalCount, pageCount, items, tradeMarks, models = modelOpts, campaigns });
        });

        war.MapPost("/camp-customers/assign", async (WarCampCustomerAssignDto dto, AppDbContext db, ITenantContext t) =>
        {
            var rows = (dto.Customers ?? new()).Where(x => !string.IsNullOrWhiteSpace(x.CusID)).ToList();
            if (rows.Count == 0)
                return Results.BadRequest(new { error = "Chưa chọn khách hàng" });

            var camNo = Norm(dto.CamNo);
            if (string.IsNullOrWhiteSpace(camNo))
                return Results.BadRequest(new { error = "Chưa chọn chiến dịch (CamNo)." });

            var cam = await db.Campaigns.FirstOrDefaultAsync(c => c.OrgId == t.OrgId && c.CamNo == camNo);
            if (cam is null) return Results.NotFound(new { error = $"Không tìm thấy chiến dịch {camNo}." });

            int added = 0;
            foreach (var r in rows)
            {
                var exists = await db.CampaignContacts.AnyAsync(c =>
                    c.OrgId == t.OrgId && c.CampaignId == cam.Id && c.CusID == r.CusID && c.CarID == r.CarID);
                if (exists) continue;
                db.CampaignContacts.Add(new CampaignContact
                {
                    OrgId = t.OrgId,
                    CampaignId = cam.Id,
                    CusID = r.CusID,
                    CarID = r.CarID,
                    PlateNo = r.PlateNo,
                    CusName = r.CusName,
                    Address = r.Address,
                    TradeMarkCode = r.TradeMarkCode,
                    ModelName = r.ModelName,
                    Mobile = r.Mobile,
                    Email = r.Email,
                    ContName = r.ContName,
                    ContTel = r.ContTel,
                    ContMobile = r.ContMobile,
                    ContEmail = r.ContEmail,
                    DOB = DateTime.TryParse(r.DOB, out var dob) ? dob : null,
                    ContactStatus = "2" // nguồn: "2" Chưa liên hệ
                });
                added++;
            }
            await db.SaveChangesAsync();
            return Results.Ok(new { camNo, selected = rows.Count, added });
        });

        // =========================================================================
        // MÀN 8, 9, 10: FrmChartWarrantyArea / FrmChartWarrantyModel / FrmChartWarrantyMonth
        // Nguồn: Rpt_DMSSer_Chart_ThongKeBaoHanh (BizCarSv.Report.Special.Warranty.cs:2721)
        // =========================================================================
        war.MapGet("/chart-warranty/area", async (AppDbContext db, ITenantContext t, string? month, bool? fullHistory) =>
        {
            if (string.IsNullOrWhiteSpace(month) || !DateTime.TryParse(month.Trim() + "-01", out var mDate))
                return Results.BadRequest(new { error = "Tháng bắt buộc nhập (yyyy-MM).", code = "ErrCarSv.Rpt_DMSSer_Chart_ThongKeBaoHanh_InputReportDate" });

            var dtFrom = new DateTime(mDate.Year, mDate.Month, 1);
            var dtTo = dtFrom.AddMonths(1).AddDays(-1).AddHours(23).AddMinutes(59).AddSeconds(59);
            var raw = await ComputeWarrantyChartRowsAsync(db, t.OrgId, dtFrom, dtTo);

            var rows = raw.Where(r => !string.IsNullOrWhiteSpace(r.Orginal) && r.Orginal != "Unknown")
                .GroupBy(r => r.Orginal!)
                .Select(g =>
                {
                    var part = Math.Round(g.Sum(x => x.AmountPart), 0);
                    var svc = Math.Round(g.Sum(x => x.AmountService), 0);
                    return new { orginal = g.Key, totalAmount_Part = part, totalAmount_Service = svc, totalAmount = part + svc };
                })
                .OrderBy(r => r.orginal).ToList();
            return Results.Ok(new { month = dtFrom.ToString("yyyy-MM"), fullHistory = fullHistory ?? false, count = rows.Count, rows });
        });

        war.MapGet("/chart-warranty/model", async (AppDbContext db, ITenantContext t, string? month, bool? fullHistory) =>
        {
            if (string.IsNullOrWhiteSpace(month) || !DateTime.TryParse(month.Trim() + "-01", out var mDate))
                return Results.BadRequest(new { error = "Tháng bắt buộc nhập (yyyy-MM).", code = "ErrCarSv.Rpt_DMSSer_Chart_ThongKeBaoHanh_InputReportDate" });

            var dtFrom = new DateTime(mDate.Year, mDate.Month, 1);
            var dtTo = dtFrom.AddMonths(1).AddDays(-1).AddHours(23).AddMinutes(59).AddSeconds(59);
            var raw = await ComputeWarrantyChartRowsAsync(db, t.OrgId, dtFrom, dtTo);

            var rows = raw.Where(r => !string.IsNullOrWhiteSpace(r.ModelCarSv))
                .GroupBy(r => r.ModelCarSv!)
                .Select(g =>
                {
                    var part = Math.Round(g.Sum(x => x.AmountPart), 0);
                    var svc = Math.Round(g.Sum(x => x.AmountService), 0);
                    return new { model_CarSv = g.Key, totalAmount_Part = part, totalAmount_Service = svc, totalAmount = part + svc };
                })
                .OrderBy(r => r.model_CarSv).ToList();
            return Results.Ok(new { month = dtFrom.ToString("yyyy-MM"), fullHistory = fullHistory ?? false, count = rows.Count, rows });
        });

        war.MapGet("/chart-warranty/month", async (AppDbContext db, ITenantContext t, string? monthFrom, string? monthTo, bool? fullHistory) =>
        {
            if (string.IsNullOrWhiteSpace(monthFrom) || !DateTime.TryParse(monthFrom.Trim() + "-01", out var mf))
                return Results.BadRequest(new { error = "Từ tháng bắt buộc nhập (yyyy-MM).", code = "ErrCarSv.Rpt_DMSSer_Chart_ThongKeBaoHanh_InputReportDate" });
            if (string.IsNullOrWhiteSpace(monthTo) || !DateTime.TryParse(monthTo.Trim() + "-01", out var mt))
                return Results.BadRequest(new { error = "Đến tháng bắt buộc nhập (yyyy-MM).", code = "ErrCarSv.Rpt_DMSSer_Chart_ThongKeBaoHanh_InputReportDate" });

            var dtFrom = new DateTime(mf.Year, mf.Month, 1);
            var dtTo = new DateTime(mt.Year, mt.Month, 1).AddMonths(1).AddDays(-1).AddHours(23).AddMinutes(59).AddSeconds(59);
            if ((dtTo - dtFrom).TotalDays > 367)
                return Results.BadRequest(new { error = "Không xem báo cáo quá 12 tháng" });

            var raw = await ComputeWarrantyChartRowsAsync(db, t.OrgId, dtFrom, dtTo);

            var rows = raw
                .GroupBy(r => r.CreatedMonth)
                .Select(g =>
                {
                    var part = Math.Round(g.Sum(x => x.AmountPart), 0);
                    var svc = Math.Round(g.Sum(x => x.AmountService), 0);
                    return new { createdMonth = g.Key, totalAmount_Part = part, totalAmount_Service = svc, totalAmount = part + svc };
                })
                .OrderBy(r => r.createdMonth).ToList();
            return Results.Ok(new { monthFrom = dtFrom.ToString("yyyy-MM"), monthTo = mt.ToString("yyyy-MM"), fullHistory = fullHistory ?? false, count = rows.Count, rows });
        });

        // =========================================================================
        // MÀN 11: FrmCSCCustomerCareMaintance.cs (2021.1.TCMotor/Customer)
        // Nguồn: Ser_CustomerCareMaintance (BizCarSv.Customer.cs:16472)
        // =========================================================================
        war.MapGet("/csc-maintance/list", async (AppDbContext db, ITenantContext t, string? q, string? status) =>
        {
            var cq = db.CustomerCares.Where(c => c.OrgId == t.OrgId && c.CareType == "man");
            if (!string.IsNullOrWhiteSpace(status)) cq = cq.Where(c => c.Status == Norm(status));
            if (!string.IsNullOrWhiteSpace(q))
            {
                var qq = q.Trim();
                cq = cq.Where(c => c.CareNo.Contains(qq) || (c.CusName != null && c.CusName.Contains(qq)) || (c.PlateNo != null && c.PlateNo.Contains(qq)));
            }
            var cares = await cq.OrderByDescending(c => c.Id).Take(200).AsNoTracking().ToListAsync();
            var careNos = cares.Select(c => c.CareNo).ToList();
            var maints = await db.CustomerCareMaintances.Where(m => m.OrgId == t.OrgId && careNos.Contains(m.CareNo)).AsNoTracking().ToListAsync();
            var maintMap = maints.GroupBy(m => m.CareNo).ToDictionary(g => g.Key, g => g.First());

            var cars = await db.ServiceCars.Where(c => c.OrgId == t.OrgId)
                .Select(c => new { c.CarID, c.FrameNo, c.PlateNo }).ToListAsync();
            var carById = cars.Where(c => !string.IsNullOrWhiteSpace(c.CarID))
                .GroupBy(c => c.CarID!).ToDictionary(g => g.Key, g => g.First());

            var items = cares.Select(c =>
            {
                maintMap.TryGetValue(c.CareNo, out var mt);
                var frameNo = (!string.IsNullOrWhiteSpace(c.CarID) && carById.TryGetValue(c.CarID, out var fc)) ? fc.FrameNo : "";
                return new
                {
                    c.CareNo,
                    c.CareType,
                    c.Status,
                    c.CusName,
                    c.PlateNo,
                    frameNo,
                    c.CusPhone,
                    c.IsCall,
                    c.IsFeedback,
                    dateAppointment = mt?.DateAppointment ?? "",
                    contactDate = (mt?.ContactDate ?? c.ContactDate)?.ToString("yyyy-MM-dd") ?? "",
                    note = mt?.Note ?? c.Note ?? ""
                };
            }).ToList();
            return Results.Ok(new { count = items.Count, items });
        });

        war.MapPost("/csc-maintance/{careNo}", async (
            string careNo, WarCscMaintanceDto dto,
            AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            var no = Norm(careNo);
            var care = await db.CustomerCares.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.CareNo == no);
            if (care is null) return Results.NotFound(new { error = $"Không tìm thấy phiếu CSKH {no}." });

            var st = Norm(dto.Status);
            if (st is not ("CINFB" or "CIFB" or "REJ"))
                return Results.BadRequest(new { error = "Trạng thái chỉ nhận CINFB | CIFB | REJ.", code = "ErrCarSv.Ser_CustomerCareMaintance" });

            var who = Who(user);
            var now = DateTime.Now;
            var row = await db.CustomerCareMaintances.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.CareNo == no);
            var isNew = row is null;
            if (row is null)
            {
                row = new CustomerCareMaintance { OrgId = t.OrgId, CareNo = no, CreatedAt = now };
                db.CustomerCareMaintances.Add(row);
            }
            if (dto.DateAppointment is not null) row.DateAppointment = dto.DateAppointment;
            if (dto.ContactDate.HasValue) row.ContactDate = dto.ContactDate; // giữ nguyên nếu rỗng
            if (dto.Note is not null) row.Note = dto.Note;
            if (!isNew) { row.UpdatedAt = now; row.UpdatedBy = who; }

            care.Status = st;
            if (dto.ContactDate.HasValue) { care.ContactDate = dto.ContactDate; care.ContactedAt = now; }
            if (st == "CINFB") { care.IsCall = "1"; care.IsFeedback = "0"; }
            else if (st == "CIFB") { care.IsCall = "1"; care.IsFeedback = "1"; }

            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                care.CareNo,
                status = care.Status,
                care.IsCall,
                care.IsFeedback,
                row.DateAppointment,
                contactDate = row.ContactDate?.ToString("yyyy-MM-dd") ?? "",
                row.Note,
                created = isNew
            });
        });

        // =========================================================================
        // MÀN 12: FrmCustomerMainternanceSearch.cs (2021.1.TCMotor/Customer)
        // Danh sách khách hàng sắp đến hạn bảo dưỡng + Thêm vào DS CSKH
        // =========================================================================
        war.MapGet("/cus-maint-search", async (
            AppDbContext db, ITenantContext t,
            string? cusName, string? phone, string? tradeMarkCode, string? modelCode) =>
        {
            var custs = await db.ServiceCustomers.Where(c => c.OrgId == t.OrgId && c.FlagActive == "1").AsNoTracking().ToListAsync();
            var cars = await db.ServiceCars.Where(c => c.OrgId == t.OrgId && c.FlagActive == "1").AsNoTracking().ToListAsync();
            var ros = await db.RepairOrders.Where(r => r.OrgId == t.OrgId && r.ReminderMaintanceDate != null)
                .OrderByDescending(r => r.ReminderMaintanceDate).AsNoTracking().ToListAsync();
            var models = await db.ServiceModels.Where(m => m.OrgId == t.OrgId).AsNoTracking().ToListAsync();

            var roByVin = ros.Where(r => !string.IsNullOrWhiteSpace(r.Vin))
                .GroupBy(r => Norm(r.Vin)).ToDictionary(g => g.Key, g => g.First());
            var modelByCode = models.GroupBy(m => m.ModelCode).ToDictionary(g => g.Key, g => g.First());

            var items = (from cu in custs
                         join car in cars on cu.CusCode equals car.CusID into cj
                         from car in cj.DefaultIfEmpty()
                         let vinKey = Norm(car?.FrameNo)
                         let remDate = (vinKey.Length > 0 && roByVin.TryGetValue(vinKey, out var r0) ? r0.ReminderMaintanceDate : null)
                                       ?? car?.WarrantyExpiresDate
                                       ?? car?.CurrentServiceDate?.AddMonths(6)
                         select new
                         {
                             cusID = cu.CusCode,
                             cusName = cu.CusName,
                             dob = cu.DOB.HasValue ? cu.DOB.Value.ToString("yyyy-MM-dd") : "",
                             phone = cu.Mobile ?? cu.Tel ?? "",
                             carID = car?.CarID ?? "",
                             plateNo = car?.PlateNo ?? "",
                             frameNo = car?.FrameNo ?? "",
                             tradeMarkCode = car?.TradeMark ?? "",
                             modelCode = car?.ModelCode ?? "",
                             modelName = car?.ModelCode != null && modelByCode.TryGetValue(car.ModelCode, out var sm)
                                 ? (sm.ModelName ?? car.ModelCode) : (car?.ModelCode ?? ""),
                             reminderMaintanceDate = remDate.HasValue ? remDate.Value.ToString("yyyy-MM-dd") : ""
                         }).ToList();

            if (!string.IsNullOrWhiteSpace(cusName))
                items = items.Where(x => x.cusName.Contains(cusName.Trim(), StringComparison.OrdinalIgnoreCase)).ToList();
            if (!string.IsNullOrWhiteSpace(phone))
                items = items.Where(x => x.phone.Contains(phone.Trim(), StringComparison.OrdinalIgnoreCase)).ToList();
            if (!string.IsNullOrWhiteSpace(tradeMarkCode))
            {
                var tm = Norm(tradeMarkCode);
                items = items.Where(x => Norm(x.tradeMarkCode) == tm).ToList();
            }
            if (!string.IsNullOrWhiteSpace(modelCode))
            {
                var md = Norm(modelCode);
                items = items.Where(x => Norm(x.modelCode) == md).ToList();
            }

            var tradeMarks = cars.Select(c => c.TradeMark).Where(x => !string.IsNullOrWhiteSpace(x)).Distinct().OrderBy(x => x).ToList();
            var modelOpts = models.Select(m => new { m.ModelCode, m.ModelName, m.TradeMarkCode }).OrderBy(m => m.ModelCode).ToList();

            return Results.Ok(new { count = items.Count, items, tradeMarks, models = modelOpts });
        });

        war.MapPost("/cus-maint-search/add-to-care", async (WarCusMaintAddDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            var rows = (dto.Customers ?? new()).Where(x => !string.IsNullOrWhiteSpace(x.CusID) || !string.IsNullOrWhiteSpace(x.CusName)).ToList();
            if (rows.Count == 0)
                return Results.BadRequest(new { error = "Chưa chọn khách hàng để thêm vào danh sách." });

            var who = Who(user);
            var now = DateTime.Now;
            int added = 0;
            foreach (var r in rows)
            {
                var careNo = $"MAN{now:yyMMddHHmmss}_{Guid.NewGuid().ToString("N")[..4].ToUpperInvariant()}";
                var care = new CustomerCare
                {
                    OrgId = t.OrgId,
                    CareNo = careNo,
                    CareType = "man",
                    CusID = r.CusID,
                    CarID = r.CarID,
                    PlateNo = r.PlateNo,
                    CusName = r.CusName,
                    CusPhone = r.Phone,
                    ContactDate = DateTime.TryParse(r.ReminderMaintanceDate, out var rd) ? rd : now.AddDays(3),
                    Status = "PEND",
                    IsCall = "0",
                    IsFeedback = "0",
                    Note = "Thêm từ danh sách khách hàng sắp đến hạn bảo dưỡng",
                    CreatedAt = now
                };
                db.CustomerCares.Add(care);
                db.CustomerCareMaintances.Add(new CustomerCareMaintance
                {
                    OrgId = t.OrgId,
                    CareNo = careNo,
                    DateAppointment = r.ReminderMaintanceDate,
                    Note = care.Note,
                    CreatedAt = now,
                    UpdatedBy = who
                });
                added++;
            }
            await db.SaveChangesAsync();
            return Results.Ok(new { added });
        });
    }
}

record WarrantyChartRow(string DealerCode, string CreatedMonth, string? Orginal, string? ModelCarSv, decimal AmountPart, decimal AmountService);
record MaintSlipImportDto(string? StoFMtnType, List<string>? Vins);
record MaintSlipMainRowDto(string? VIN, string? MtnTp, string? ModelCode, string? UserCodeMtn, string? StorageCodeInit, string? StorageCodeCurrent, string? BeforeMtnStatusMain, string? AfterMtnStatusMain, decimal? MapLatitude, decimal? MapLongitude, string? Remark);
record MaintSlipMixRowDto(string? VIN, string? MtnTp, string? ModelCode, string? MtnTkCode, string? MtnTkItemCode, string? MtnVal, string? Remark);
record MaintSlipDetailSaveDto(string? SfMtnNo, string? StoFMtnType, string? Remark, List<MaintSlipMainRowDto>? Mains, List<MaintSlipMixRowDto>? Mixes);
record WarBulletinVinStatusDto(string? Status, string? DealerCode);
record WarBulletinVinRowDto(string? VinNo, string? DealerCode, string? Status);
record WarBulletinDtlRowDto(string? SerCode, string? SerName, string? PartCode, string? PartName);
record WarBulletinModifyDto(string? BulletinNo, string? BulletinNoHMC, string? Remark, DateTime? DateExpired, DateTime? CreateDate, string? FileNameAttachment, string? FileAttachment, string? FlagActive, List<WarBulletinVinRowDto>? Vins, List<WarBulletinDtlRowDto>? Details);
record WarCampCustomerRowDto(string? CusID, string? CarID, string? PlateNo, string? CusName, string? DOB, string? Address, string? TradeMarkCode, string? ModelName, string? Mobile, string? Email, string? ContName, string? ContTel, string? ContMobile, string? ContEmail);
record WarCampCustomerAssignDto(string? CamNo, List<WarCampCustomerRowDto>? Customers);
record WarCscMaintanceDto(string? DateAppointment, DateTime? ContactDate, string? Note, string? Status);
record WarCusMaintRowDto(string? CusID, string? CarID, string? PlateNo, string? CusName, string? Phone, string? ReminderMaintanceDate);
record WarCusMaintAddDto(List<WarCusMaintRowDto>? Customers);

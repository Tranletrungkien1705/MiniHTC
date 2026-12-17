using System.Data;
using System.Globalization;
using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using MiniHTC.Data;
using MiniHTC.Models;

namespace MiniHTC.Modules.Sales;

public static class SalesModuleWave4Endpoints
{
    private static string LikeEsc(string s) => s.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_");

    private static Task<string?> ResolveDealerScopeAsync(ClaimsPrincipal user, AppDbContext db, Guid orgId) =>
        SalesScopeHelper.ResolveDealerScopeAsync(user, db, orgId);

    private static Task<IResult?> CheckDealerAccessAsync(ClaimsPrincipal user, AppDbContext db, Guid orgId, string? targetDealerCode) =>
        SalesScopeHelper.CheckDealerAccessAsync(user, db, orgId, targetDealerCode);

    private static Task<IResult?> CheckHTCDirectAsync(ClaimsPrincipal user, AppDbContext db, Guid orgId) =>
        SalesScopeHelper.CheckHTCDirectAsync(user, db, orgId);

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

    public static WebApplication MapSalesModuleWave4Endpoints(this WebApplication app)
    {
        // =========================================================================
        // 1. FrmMngDMS40_DlrCtr_CancelBankMDDealer — ĐL quản lý hủy NH phát hành BLMD
        //    (DMS40_CT_DealerContractCancelBankMD / DMS40_DlrCtr_CancelBankMD)
        // =========================================================================
        app.MapGet("/api/sales/dms40-cancel-bank-md-dealer", async (
            AppDbContext db, ITenantContext t, ClaimsPrincipal user,
            string? cancelBankMDNo, string? dlrCtrNo, string? bankCodeMD,
            string? cancelBankMDStatus, DateTime? createDTimeFrom, DateTime? createDTimeTo,
            string? dealerCode, bool? checkWH) =>
        {
            var scope = await ResolveDealerScopeAsync(user, db, t.OrgId);
            if (scope != null && !string.IsNullOrWhiteSpace(dealerCode)
                && !string.Equals(scope, dealerCode.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                return Results.Json(new
                {
                    error = "ErrHTC.CommonAppData_MstDealerCannotAccess",
                    message = $"Tài khoản đại lý '{scope}' không có quyền truy cập dữ liệu đại lý '{dealerCode.Trim()}'."
                }, statusCode: 403);
            }

            var targetDealer = scope ?? (string.IsNullOrWhiteSpace(dealerCode) ? null : dealerCode.Trim().ToUpperInvariant());

            var q = from m in db.DmsCancelBankMDs.Where(x => x.OrgId == t.OrgId && x.FlagIsDelete != "1")
                    join c in db.DmsDealerContracts.Where(x => x.OrgId == t.OrgId)
                        on m.DlrCtrNo equals c.DlrCtrNo into cj
                    from c in cj.DefaultIfEmpty()
                    select new { m, DealerCode = c != null ? c.DealerCode : "" };

            if (targetDealer != null)
                q = q.Where(x => x.DealerCode.ToUpper() == targetDealer);

            if (!string.IsNullOrWhiteSpace(cancelBankMDNo))
            {
                var kw = $"%{LikeEsc(cancelBankMDNo.Trim())}%";
                q = q.Where(x => EF.Functions.Like(x.m.CancelBankMDNo, kw, "\\"));
            }
            if (!string.IsNullOrWhiteSpace(dlrCtrNo))
            {
                var kw = $"%{LikeEsc(dlrCtrNo.Trim())}%";
                q = q.Where(x => EF.Functions.Like(x.m.DlrCtrNo, kw, "\\"));
            }
            if (!string.IsNullOrWhiteSpace(bankCodeMD))
            {
                var bk = bankCodeMD.Trim().ToUpperInvariant();
                q = q.Where(x => x.m.BankCodeMD != null && x.m.BankCodeMD.ToUpper() == bk);
            }
            if (!string.IsNullOrWhiteSpace(cancelBankMDStatus))
            {
                var st = cancelBankMDStatus.Trim().ToUpperInvariant();
                q = q.Where(x => x.m.CancelBankMDStatus.ToUpper() == st);
            }
            if (createDTimeFrom.HasValue)
                q = q.Where(x => x.m.CreatedAt >= createDTimeFrom.Value.Date);
            if (createDTimeTo.HasValue)
                q = q.Where(x => x.m.CreatedAt <= createDTimeTo.Value.Date.AddDays(1).AddTicks(-1));

            var rows = await q.OrderByDescending(x => x.m.Id).Take(500).AsNoTracking().ToListAsync();
            var banks = (await db.MstBanks.Where(b => b.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(b => b.BankCode, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First().BankName ?? "", StringComparer.OrdinalIgnoreCase);

            var items = rows.Select((x, idx) => new
            {
                index = idx + 1,
                x.m.CancelBankMDNo,
                x.m.DlrCtrNo,
                dealerCode = x.DealerCode,
                createDTime = x.m.CreatedAt,
                x.m.BankCodeMD,
                mbBankName = !string.IsNullOrWhiteSpace(x.m.BankCodeMD) ? banks.GetValueOrDefault(x.m.BankCodeMD!) ?? "" : "",
                x.m.CancelBankMDStatus,
                x.m.RemarkDlr,
                x.m.RemarkBank,
                x.m.Remark,
                x.m.ApproveDateTime,
                x.m.FinishDTime,
                x.m.RejectDTime
            }).ToList();

            return Results.Ok(new { checkWH = checkWH ?? false, count = items.Count, items });
        }).RequireAuthorization();

        app.MapPost("/api/sales/dms40-cancel-bank-md-dealer/{no}/delete", async (
            string no, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            var code = (no ?? "").Trim().ToUpperInvariant();
            return await RunInTxAsync(db, async () =>
            {
                var m = await db.DmsCancelBankMDs.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.CancelBankMDNo.ToUpper() == code && x.FlagIsDelete != "1");
                if (m == null)
                    return Results.NotFound(new { error = "ErrHTC.DMS40_DlrCtr_CancelBankMD_CheckDB_DlrCtr_CancelBankMDNotFound", message = $"Không tìm thấy biên bản hủy NHBL '{no}'." });

                var ctr = await db.DmsDealerContracts.FirstOrDefaultAsync(c => c.OrgId == t.OrgId && c.DlrCtrNo == m.DlrCtrNo);
                if (ctr == null)
                    return Results.NotFound(new { error = "ErrHTC.CommonAppData_ContractDealerContractNotFound", message = $"Không tìm thấy hợp đồng đại lý '{m.DlrCtrNo}'." });
                if (await CheckDealerAccessAsync(user, db, t.OrgId, ctr.DealerCode) is { } denied)
                    return denied;

                if (m.CancelBankMDStatus != "P" && m.CancelBankMDStatus != "R")
                    return Results.BadRequest(new
                    {
                        error = "ErrHTC.DMS40_DlrCtr_CancelBankMD_Save_InvalidCancelBankMDStatus",
                        message = $"Không thể xóa khi trạng thái hủy ngân hàng bảo lãnh là '{m.CancelBankMDStatus}' (chỉ xóa được khi P hoặc R)."
                    });

                var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
                var now = DateTime.Now;
                m.FlagIsDelete = "1";
                m.LUDTime = now;
                m.LUBy = who;
                m.LogLUDateTime = now;
                m.LogLUBy = who;
                await db.SaveChangesAsync();

                return Results.Ok(new { deleted = true, m.CancelBankMDNo, m.DlrCtrNo, m.CancelBankMDStatus });
            });
        }).RequireAuthorization();

        // =========================================================================
        // 2. FrmMngDMS40_DlrCtr_CancelBankMDHtc — HTC quản lý & duyệt hủy NHBL MD
        // =========================================================================
        app.MapGet("/api/sales/dms40-cancel-bank-md-htc", async (
            AppDbContext db, ITenantContext t, ClaimsPrincipal user,
            string? cancelBankMDNo, string? dlrCtrNo, string? dealerCode, string? bankCodeMD,
            string? cancelBankMDStatus, DateTime? createDTimeFrom, DateTime? createDTimeTo, bool? checkWH) =>
        {
            if (await CheckHTCDirectAsync(user, db, t.OrgId) is { } denied)
                return denied;

            var allowedDefault = new[] { "P", "A", "R", "F" };

            var q = from m in db.DmsCancelBankMDs.Where(x => x.OrgId == t.OrgId && x.FlagIsDelete != "1")
                    join c in db.DmsDealerContracts.Where(x => x.OrgId == t.OrgId)
                        on m.DlrCtrNo equals c.DlrCtrNo into cj
                    from c in cj.DefaultIfEmpty()
                    select new { m, DealerCode = c != null ? c.DealerCode : "" };

            if (!string.IsNullOrWhiteSpace(cancelBankMDNo))
            {
                var kw = $"%{LikeEsc(cancelBankMDNo.Trim())}%";
                q = q.Where(x => EF.Functions.Like(x.m.CancelBankMDNo, kw, "\\"));
            }
            if (!string.IsNullOrWhiteSpace(dlrCtrNo))
            {
                var kw = $"%{LikeEsc(dlrCtrNo.Trim())}%";
                q = q.Where(x => EF.Functions.Like(x.m.DlrCtrNo, kw, "\\"));
            }
            if (!string.IsNullOrWhiteSpace(dealerCode))
            {
                var dc = dealerCode.Trim().ToUpperInvariant();
                q = q.Where(x => x.DealerCode.ToUpper() == dc);
            }
            if (!string.IsNullOrWhiteSpace(bankCodeMD))
            {
                var bk = bankCodeMD.Trim().ToUpperInvariant();
                q = q.Where(x => x.m.BankCodeMD != null && x.m.BankCodeMD.ToUpper() == bk);
            }
            if (!string.IsNullOrWhiteSpace(cancelBankMDStatus))
            {
                var st = cancelBankMDStatus.Trim().ToUpperInvariant();
                q = q.Where(x => x.m.CancelBankMDStatus.ToUpper() == st);
            }
            else
            {
                q = q.Where(x => allowedDefault.Contains(x.m.CancelBankMDStatus));
            }
            if (createDTimeFrom.HasValue)
                q = q.Where(x => x.m.CreatedAt >= createDTimeFrom.Value.Date);
            if (createDTimeTo.HasValue)
                q = q.Where(x => x.m.CreatedAt <= createDTimeTo.Value.Date.AddDays(1).AddTicks(-1));

            var rows = await q.OrderByDescending(x => x.m.Id).Take(500).AsNoTracking().ToListAsync();
            var banks = (await db.MstBanks.Where(b => b.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(b => b.BankCode, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First().BankName ?? "", StringComparer.OrdinalIgnoreCase);

            var items = rows.Select((x, idx) => new
            {
                index = idx + 1,
                x.m.CancelBankMDNo,
                x.m.DlrCtrNo,
                dealerCode = x.DealerCode,
                createDTime = x.m.CreatedAt,
                x.m.BankCodeMD,
                mbBankName = !string.IsNullOrWhiteSpace(x.m.BankCodeMD) ? banks.GetValueOrDefault(x.m.BankCodeMD!) ?? "" : "",
                x.m.CancelBankMDStatus,
                x.m.RemarkDlr,
                x.m.RemarkBank,
                x.m.Remark,
                x.m.ApproveDateTime,
                x.m.FinishDTime,
                x.m.FinishBy,
                x.m.RejectDTime,
                x.m.RejectBy
            }).ToList();

            return Results.Ok(new { checkWH = checkWH ?? false, count = items.Count, items });
        }).RequireAuthorization();

        app.MapPost("/api/sales/dms40-cancel-bank-md-htc/approve", async (
            SalesCancelBankMDHtcApproveDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            var htcDenied = await CheckHTCDirectAsync(user, db, t.OrgId);
            if (htcDenied != null) return htcDenied;
            var nos = (dto.CancelBankMDNos ?? new List<string>())
                .Select(x => (x ?? "").Trim().ToUpperInvariant())
                .Where(x => x.Length > 0)
                .Distinct()
                .ToList();
            if (nos.Count == 0)
                return Results.BadRequest(new { error = "ErrHTC.DMS40_DlrCtr_CancelBankMD_Finish", message = "Chưa chọn biên bản hủy NHBL để duyệt." });

            return await RunInTxAsync(db, async () =>
            {
                var rows = await db.DmsCancelBankMDs
                    .Where(m => m.OrgId == t.OrgId && m.FlagIsDelete != "1" && nos.Contains(m.CancelBankMDNo.ToUpper()))
                    .ToListAsync();
                if (rows.Count != nos.Count)
                    return Results.NotFound(new { error = "ErrHTC.DMS40_DlrCtr_CancelBankMD_CheckDB_DlrCtr_CancelBankMDNotFound", message = "Có biên bản hủy NHBL không tồn tại." });

                var invalid = rows.FirstOrDefault(m => m.CancelBankMDStatus != "A");
                if (invalid != null)
                    return Results.BadRequest(new
                    {
                        error = "ErrHTC.DMS40_DlrCtr_CancelBankMD_CheckDB_StatusNotMatched",
                        message = $"Trạng thái của mã hủy NHBL '{invalid.CancelBankMDNo}' là '{invalid.CancelBankMDStatus}' không hợp lệ (phải là 'A' — Ngân hàng đã duyệt)."
                    });

                var ctrNos = rows.Select(r => r.DlrCtrNo).Distinct().ToList();
                var ctrs = await db.DmsDealerContracts
                    .Where(c => c.OrgId == t.OrgId && (ctrNos.Contains(c.DlrCtrNo) || (c.DlrCtrNoParent != null && ctrNos.Contains(c.DlrCtrNoParent))))
                    .ToListAsync();

                var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
                var now = DateTime.Now;
                foreach (var m in rows)
                {
                    m.CancelBankMDStatus = "F";
                    m.FinishDTime = now;
                    m.FinishBy = who;
                    if (dto.RemarkDlr != null) m.RemarkDlr = dto.RemarkDlr.Trim();
                    m.LUDTime = now;
                    m.LUBy = who;
                    m.LogLUDateTime = now;
                    m.LogLUBy = who;
                }
                foreach (var c in ctrs)
                {
                    c.BankCodeMD = null;
                    c.LogLUDateTime = now;
                    c.LogLUBy = who;
                }
                await db.SaveChangesAsync();
                return Results.Ok(new { approved = rows.Count, cancelBankMDNos = rows.Select(r => r.CancelBankMDNo).ToList() });
            });
        }).RequireAuthorization();

        app.MapPost("/api/sales/dms40-cancel-bank-md-htc/{no}/reject", async (
            string no, SalesCancelBankMDHtcRejectDto? dto, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            var htcDenied = await CheckHTCDirectAsync(user, db, t.OrgId);
            if (htcDenied != null) return htcDenied;
            var code = (no ?? "").Trim().ToUpperInvariant();
            return await RunInTxAsync(db, async () =>
            {
                var m = await db.DmsCancelBankMDs.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.FlagIsDelete != "1" && x.CancelBankMDNo.ToUpper() == code);
                if (m == null)
                    return Results.NotFound(new { error = "ErrHTC.DMS40_DlrCtr_CancelBankMD_CheckDB_DlrCtr_CancelBankMDNotFound", message = $"Không tìm thấy biên bản hủy NHBL '{no}'." });

                if (m.CancelBankMDStatus != "A")
                    return Results.BadRequest(new
                    {
                        error = "ErrHTC.DMS40_DlrCtr_CancelBankMD_CheckDB_StatusNotMatched",
                        message = $"Trạng thái của mã hủy NHBL '{m.CancelBankMDNo}' là '{m.CancelBankMDStatus}' không hợp lệ để từ chối (phải là 'A')."
                    });

                var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
                var now = DateTime.Now;
                m.CancelBankMDStatus = "R";
                m.RejectDTime = now;
                m.RejectBy = who;
                if (dto?.RemarkDlr != null) m.RemarkDlr = dto.RemarkDlr.Trim();
                m.LUDTime = now;
                m.LUBy = who;
                m.LogLUDateTime = now;
                m.LogLUBy = who;
                await db.SaveChangesAsync();
                return Results.Ok(new { rejected = true, m.CancelBankMDNo, m.CancelBankMDStatus, m.RejectDTime, m.RejectBy });
            });
        }).RequireAuthorization();

        // =========================================================================
        // 3. FrmMstCarDriverTestDealer — Đại lý quản lý xe lái thử (Mst_CarDriverTest)
        // =========================================================================
        app.MapGet("/api/sales/car-driver-tests-dealer", async (
            AppDbContext db, ITenantContext t, ClaimsPrincipal user,
            string? dealerCode, string? flagActive, string? q) =>
        {
            var scope = await ResolveDealerScopeAsync(user, db, t.OrgId);
            if (scope != null && !string.IsNullOrWhiteSpace(dealerCode)
                && !string.Equals(scope, dealerCode.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                return Results.Json(new
                {
                    error = "ErrHTC.CommonAppData_MstDealerCannotAccess",
                    message = $"Tài khoản đại lý '{scope}' không có quyền xem xe lái thử của đại lý '{dealerCode.Trim()}'."
                }, statusCode: 403);
            }

            var qy = db.CarDriverTests.Where(x => x.OrgId == t.OrgId);
            var targetDealer = scope ?? (string.IsNullOrWhiteSpace(dealerCode) ? null : dealerCode.Trim().ToUpperInvariant());
            if (targetDealer != null)
                qy = qy.Where(x => x.DealerCode.ToUpper() == targetDealer);

            if (!string.IsNullOrWhiteSpace(flagActive))
                qy = qy.Where(x => x.FlagActive == flagActive.Trim());

            if (!string.IsNullOrWhiteSpace(q))
            {
                var kw = $"%{LikeEsc(q.Trim())}%";
                qy = qy.Where(x => EF.Functions.Like(x.DrvTestPlateNo, kw, "\\")
                    || (x.DrvTestVIN != null && EF.Functions.Like(x.DrvTestVIN, kw, "\\"))
                    || (x.DrvTestEngineNo != null && EF.Functions.Like(x.DrvTestEngineNo, kw, "\\"))
                    || EF.Functions.Like(x.ModelCode, kw, "\\")
                    || EF.Functions.Like(x.SpecCode, kw, "\\"));
            }

            var rows = await qy.OrderByDescending(x => x.Id).Take(500).AsNoTracking().ToListAsync();
            var dealers = (await db.Dealers.Where(d => d.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(d => d.DealerCode, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First().DealerName, StringComparer.OrdinalIgnoreCase);
            var models = (await db.CarModelStds.Where(m => m.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(m => m.ModelCode, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First().ModelName ?? "", StringComparer.OrdinalIgnoreCase);
            var specs = (await db.CarSpecs.Where(s => s.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(s => s.SpecCode, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
            var colors = (await db.MstCarColors.Where(c => c.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(c => $"{c.ModelCode}|{c.ColorCode}", StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

            var items = rows.Select((x, idx) =>
            {
                specs.TryGetValue(x.SpecCode, out var sp);
                colors.TryGetValue($"{x.ModelCode}|{x.ColorCode}", out var cl);
                return new
                {
                    index = idx + 1,
                    x.DrvTestPlateNo,
                    x.DealerCode,
                    dealerName = dealers.GetValueOrDefault(x.DealerCode) ?? "",
                    x.ModelCode,
                    modelName = models.GetValueOrDefault(x.ModelCode) ?? "",
                    x.SpecCode,
                    specDesc = sp?.SpecDesc ?? "",
                    ocnCode = sp?.OCNCode ?? "",
                    x.ColorCode,
                    colorVn = cl != null ? $"{cl.ColorExtNameVN}/{cl.ColorIntNameVN}" : "",
                    colorEn = cl != null ? $"{cl.ColorExtName}/{cl.ColorIntName}" : "",
                    x.DrvTestVIN,
                    x.DrvTestEngineNo,
                    x.CarDrvTestGPS,
                    x.Price,
                    x.AmountSupport1,
                    x.DateSupport1,
                    x.AmountSupport2,
                    x.DateSupport2,
                    x.ClaimNoSupport,
                    x.FlagActive,
                    x.Remark,
                    x.CreatedDate
                };
            }).ToList();

            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();

        app.MapPost("/api/sales/car-driver-tests-dealer/save", async (
            SalesCarDriverTestDealerSaveDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            var action = (dto.Action ?? "SAVE").Trim().ToUpperInvariant();
            var plate = (dto.DrvTestPlateNo ?? "").Trim().ToUpperInvariant();
            if (plate.Length < 7 || plate.Length > 10)
            {
                return Results.BadRequest(new
                {
                    error = action == "CREATE" ? "ErrHTC.Mst_CarDrvTestCreate_InvalidPlateNo" : "ErrHTC.Mst_CarDrvTestUpdate_PlateNoNotFound",
                    message = "Biển số xe lái thử phải từ 7 đến 10 ký tự."
                });
            }

            static bool BadMoney(string? s) => !string.IsNullOrWhiteSpace(s) && !decimal.TryParse(s.Trim(), NumberStyles.Number, CultureInfo.InvariantCulture, out _);
            static decimal ParseMoney(string? s) => string.IsNullOrWhiteSpace(s) ? 0m : decimal.Parse(s.Trim(), NumberStyles.Number, CultureInfo.InvariantCulture);

            var scope = await ResolveDealerScopeAsync(user, db, t.OrgId);
            var targetDealer = scope ?? (dto.DealerCode ?? "").Trim().ToUpperInvariant();
            if (await CheckDealerAccessAsync(user, db, t.OrgId, targetDealer) is { } denied)
                return denied;

            if (!string.IsNullOrWhiteSpace(targetDealer))
            {
                var dlrRow = await db.Dealers.AsNoTracking().FirstOrDefaultAsync(d => d.OrgId == t.OrgId && d.DealerCode.ToUpper() == targetDealer);
                if (dlrRow == null)
                    return Results.BadRequest(new { error = "ErrHTC.CommonAppData_MstDealerNotFound", message = $"Không tìm thấy đại lý '{targetDealer}'." });
                if ((dlrRow.FlagActive ?? dlrRow.Status) == "0")
                    return Results.BadRequest(new { error = "ErrHTC.CommonAppData_MstDealerInvalidFlagActive", message = $"Đại lý '{targetDealer}' đã ngừng hoạt động." });
            }

            return await RunInTxAsync(db, async () =>
            {
                var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
                var now = DateTime.Now;
                var existing = await db.CarDriverTests.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DrvTestPlateNo.ToUpper() == plate);

                if (action == "DELETE")
                {
                    if (existing == null)
                        return Results.NotFound(new { error = "ErrHTC.Mst_CarDrvTestUpdate_PlateNoNotFound", message = $"Không tìm thấy biển số '{plate}'." });
                    if (await CheckDealerAccessAsync(user, db, t.OrgId, existing.DealerCode) is { } deniedDel)
                        return deniedDel;
                    existing.FlagActive = "0";
                    existing.LogLUDateTime = now;
                    existing.LogLUBy = who;
                    await db.SaveChangesAsync();
                    return Results.Ok(new { deleted = true, existing.DrvTestPlateNo, existing.FlagActive });
                }

                async Task<IResult?> ValidateMasterAsync(string? modelIn, string? specIn, string? colorIn)
                {
                    var mc = (modelIn ?? "").Trim().ToUpperInvariant();
                    var sc = (specIn ?? "").Trim().ToUpperInvariant();
                    var cc = (colorIn ?? "").Trim().ToUpperInvariant();
                    if (!string.IsNullOrEmpty(sc))
                    {
                        var sp = await db.CarSpecs.AsNoTracking().FirstOrDefaultAsync(s => s.OrgId == t.OrgId && s.SpecCode.ToUpper() == sc && s.FlagActive == "1");
                        if (sp == null)
                            return Results.BadRequest(new { error = "ErrHTC.CommonAppData_MstSpecCodeNotFound", message = $"Spec '{sc}' không tồn tại." });
                        if (!string.IsNullOrEmpty(mc) && !string.Equals(sp.ModelCode, mc, StringComparison.OrdinalIgnoreCase))
                            return Results.BadRequest(new { error = "ErrHTC.CommonAppData_MstModelNotMatchWithSpecCode", message = $"Spec '{sc}' không khớp model '{mc}'." });
                        if (string.IsNullOrEmpty(mc)) mc = sp.ModelCode ?? "";
                    }
                    if (!string.IsNullOrEmpty(mc) && !string.IsNullOrEmpty(cc))
                    {
                        var okCol = await db.MstCarColors.AsNoTracking().AnyAsync(c => c.OrgId == t.OrgId && c.ModelCode.ToUpper() == mc && c.ColorCode.ToUpper() == cc && c.FlagActive == "1");
                        if (!okCol)
                            return Results.BadRequest(new { error = "ErrHTC.CommonAppData_MstModelNotMatchWithColor", message = $"Màu '{cc}' không khớp model '{mc}'." });
                    }
                    return null;
                }

                if (existing == null || action == "CREATE")
                {
                    if (existing != null)
                        return Results.BadRequest(new { error = "ErrHTC.Mst_CarDrvTestCreate", message = $"Biển số '{plate}' đã tồn tại." });

                    if (BadMoney(dto.Price))
                        return Results.BadRequest(new { error = "ErrHTC.Mst_CarDrvTestCreate_InvalidPrice", message = "Giá xe phải là số hợp lệ." });
                    if (BadMoney(dto.AmountSupport1))
                        return Results.BadRequest(new { error = "ErrHTC.Mst_CarDrvTestCreate_InvalidAmountSupport1", message = "Số tiền hỗ trợ 1 phải là số hợp lệ." });
                    if (BadMoney(dto.AmountSupport2))
                        return Results.BadRequest(new { error = "ErrHTC.Mst_CarDrvTestCreate_InvalidAmountSupport2", message = "Số tiền hỗ trợ 2 phải là số hợp lệ." });

                    var vin = (dto.DrvTestVIN ?? "").Trim().ToUpperInvariant();
                    if (vin.Length < 17)
                        return Results.BadRequest(new { error = "ErrHTC.Mst_CarDrvTestCreate_InvalidVIN", message = "Số VIN xe lái thử phải tối thiểu 17 ký tự." });
                    if (await db.CarDriverTests.AnyAsync(x => x.OrgId == t.OrgId && x.DrvTestVIN.ToUpper() == vin))
                        return Results.BadRequest(new { error = "ErrHTC.Mst_CarDrvTestCreate", message = $"VIN '{vin}' đã đăng ký ở xe lái thử khác." });

                    var engineNo = (dto.DrvTestEngineNo ?? "").Trim();
                    if (string.IsNullOrEmpty(engineNo))
                        return Results.BadRequest(new { error = "ErrHTC.Mst_CarDrvTestCreate_InvalidEngineNo", message = "Số máy không được để trống." });

                    if (string.IsNullOrEmpty(targetDealer))
                        return Results.BadRequest(new { error = "ErrHTC.Mst_CarDrvTestCreate", message = "Thiếu mã đại lý." });

                    if (await ValidateMasterAsync(dto.ModelCode, dto.SpecCode, dto.ColorCode) is { } badMst)
                        return badMst;

                    var row = new CarDriverTest
                    {
                        OrgId = t.OrgId,
                        DrvTestPlateNo = plate,
                        DealerCode = targetDealer,
                        DrvTestVIN = vin,
                        DrvTestEngineNo = engineNo,
                        ModelCode = (dto.ModelCode ?? "").Trim().ToUpperInvariant(),
                        SpecCode = (dto.SpecCode ?? "").Trim().ToUpperInvariant(),
                        ColorCode = (dto.ColorCode ?? "").Trim().ToUpperInvariant(),
                        CarDrvTestGPS = dto.CarDrvTestGPS?.Trim(),
                        Remark = dto.Remark?.Trim(),
                        FlagActive = string.IsNullOrWhiteSpace(dto.FlagActive) ? "1" : dto.FlagActive.Trim(),
                        Price = ParseMoney(dto.Price),
                        AmountSupport1 = ParseMoney(dto.AmountSupport1),
                        AmountSupport2 = ParseMoney(dto.AmountSupport2),
                        DateSupport1 = dto.DateSupport1,
                        DateSupport2 = dto.DateSupport2,
                        ClaimNoSupport = dto.ClaimNoSupport?.Trim(),
                        CreatedAt = now,
                        CreatedDate = now,
                        CreatedBy = who,
                        LogLUDateTime = now,
                        LogLUBy = who
                    };
                    db.CarDriverTests.Add(row);
                    await db.SaveChangesAsync();
                    return Results.Ok(new { created = true, row.DrvTestPlateNo, row.DrvTestVIN, row.DealerCode, row.FlagActive });
                }

                // Update: kiểm trùng VIN nếu truyền lên và kiểm master spec/color
                if (await CheckDealerAccessAsync(user, db, t.OrgId, existing.DealerCode) is { } deniedUpd)
                    return deniedUpd;

                if (BadMoney(dto.Price))
                    return Results.BadRequest(new { error = "ErrHTC.Mst_CarDrvTestUpdate_InvalidPrice", message = "Giá xe phải là số hợp lệ." });
                if (BadMoney(dto.AmountSupport1))
                    return Results.BadRequest(new { error = "ErrHTC.Mst_CarDrvTestUpdate_InvalidAmountSupport1", message = "Số tiền hỗ trợ 1 phải là số hợp lệ." });
                if (BadMoney(dto.AmountSupport2))
                    return Results.BadRequest(new { error = "ErrHTC.Mst_CarDrvTestUpdate_InvalidAmountSupport2", message = "Số tiền hỗ trợ 2 phải là số hợp lệ." });

                if (!string.IsNullOrWhiteSpace(dto.DrvTestVIN))
                {
                    var updVin = dto.DrvTestVIN.Trim().ToUpperInvariant();
                    if (!string.Equals(updVin, existing.DrvTestVIN, StringComparison.OrdinalIgnoreCase)
                        && await db.CarDriverTests.AnyAsync(x => x.OrgId == t.OrgId && x.Id != existing.Id && x.DrvTestVIN.ToUpper() == updVin))
                    {
                        return Results.BadRequest(new { error = "ErrHTC.Mst_CarDrvTestUpdate", message = $"VIN '{updVin}' đã tồn tại ở xe lái thử khác." });
                    }
                }
                if (await ValidateMasterAsync(dto.ModelCode ?? existing.ModelCode, dto.SpecCode ?? existing.SpecCode, dto.ColorCode ?? existing.ColorCode) is { } badUpdMst)
                    return badUpdMst;

                if (!string.IsNullOrWhiteSpace(dto.DealerCode) && scope == null) existing.DealerCode = dto.DealerCode.Trim().ToUpperInvariant();
                if (dto.SpecCode != null) existing.SpecCode = dto.SpecCode.Trim().ToUpperInvariant();
                if (dto.ColorCode != null) existing.ColorCode = dto.ColorCode.Trim().ToUpperInvariant();
                if (dto.DrvTestEngineNo != null) existing.DrvTestEngineNo = dto.DrvTestEngineNo.Trim();
                if (dto.FlagActive != null) existing.FlagActive = dto.FlagActive.Trim();
                if (dto.Remark != null) existing.Remark = dto.Remark.Trim();
                if (dto.CarDrvTestGPS != null) existing.CarDrvTestGPS = dto.CarDrvTestGPS.Trim();
                if (dto.Price != null) existing.Price = ParseMoney(dto.Price);
                if (dto.AmountSupport1 != null) existing.AmountSupport1 = ParseMoney(dto.AmountSupport1);
                if (dto.AmountSupport2 != null) existing.AmountSupport2 = ParseMoney(dto.AmountSupport2);
                if (dto.DateSupport1.HasValue) existing.DateSupport1 = dto.DateSupport1;
                if (dto.DateSupport2.HasValue) existing.DateSupport2 = dto.DateSupport2;
                if (dto.ClaimNoSupport != null) existing.ClaimNoSupport = dto.ClaimNoSupport.Trim();
                existing.LogLUDateTime = now;
                existing.LogLUBy = who;

                await db.SaveChangesAsync();
                return Results.Ok(new { updated = true, existing.DrvTestPlateNo, existing.DrvTestVIN, existing.DealerCode, existing.FlagActive });
            });
        }).RequireAuthorization();

        // =========================================================================
        // 4. FrmPrintRetailContractHTC — In & cập nhật mẫu/điều khoản HĐ bán lẻ
        //    (Dlr_Contract / Dlr_ContractDtl / Dlr_Mst_DealerContractForm)
        // =========================================================================
        app.MapGet("/api/sales/print-retail-contracts", async (
            AppDbContext db, ITenantContext t, ClaimsPrincipal user,
            string? dlrContractNo, string? dealerCode, string? status, string? q,
            DateTime? dateFrom, DateTime? dateTo) =>
        {
            var scope = await ResolveDealerScopeAsync(user, db, t.OrgId);
            if (scope != null && !string.IsNullOrWhiteSpace(dealerCode)
                && !string.Equals(scope, dealerCode.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                return Results.Json(new
                {
                    error = "ErrHTC.CommonAppData_MstDealerCannotAccess",
                    message = $"Tài khoản đại lý '{scope}' không có quyền xem hợp đồng của đại lý '{dealerCode.Trim()}'."
                }, statusCode: 403);
            }

            var qy = db.DlrContracts.Where(c => c.OrgId == t.OrgId && c.FlagActive == "1");
            var targetDealer = scope ?? (string.IsNullOrWhiteSpace(dealerCode) ? null : dealerCode.Trim().ToUpperInvariant());
            if (targetDealer != null)
                qy = qy.Where(c => c.DealerCode.ToUpper() == targetDealer);

            if (!string.IsNullOrWhiteSpace(dlrContractNo))
                qy = qy.Where(c => c.DlrContractNo.ToUpper() == dlrContractNo.Trim().ToUpperInvariant());

            if (!string.IsNullOrWhiteSpace(status))
                qy = qy.Where(c => c.Status == status.Trim());

            if (!string.IsNullOrWhiteSpace(q))
            {
                var kw = $"%{LikeEsc(q.Trim())}%";
                qy = qy.Where(c => EF.Functions.Like(c.DlrContractNo, kw, "\\")
                    || EF.Functions.Like(c.DlrContractNoUser, kw, "\\")
                    || EF.Functions.Like(c.CustomerName, kw, "\\"));
            }
            if (dateFrom.HasValue)
                qy = qy.Where(c => c.CreatedAt >= dateFrom.Value.Date);
            if (dateTo.HasValue)
                qy = qy.Where(c => c.CreatedAt <= dateTo.Value.Date.AddDays(1).AddTicks(-1));

            var rows = await qy.OrderByDescending(c => c.Id).Take(500).AsNoTracking().ToListAsync();
            var items = rows.Select((c, idx) => new
            {
                index = idx + 1,
                c.DlrContractNo,
                c.DlrContractNoUser,
                c.DealerCode,
                c.CustomerCode,
                c.CustomerName,
                c.SalesManCode,
                c.SalesType,
                c.ContractFNo,
                c.Status,
                c.ContractDate,
                c.CreatedAt,
                c.TotalAmount,
                c.LastestFormDateTime
            }).ToList();

            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();

        app.MapGet("/api/sales/print-retail-contracts/{no}", async (
            string no, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            var code = (no ?? "").Trim().ToUpperInvariant();
            var c = await db.DlrContracts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DlrContractNo.ToUpper() == code);
            if (c == null)
                return Results.NotFound(new { error = "ErrHTC.Dlr_Contract_DlrContractNoNotFound", message = $"Không tìm thấy hợp đồng bán lẻ '{no}'." });

            if (await CheckDealerAccessAsync(user, db, t.OrgId, c.DealerCode) is { } denied)
                return denied;

            var dealer = await db.Dealers.FirstOrDefaultAsync(d => d.OrgId == t.OrgId && d.DealerCode == c.DealerCode);
            var customer = await db.DealerCustomers.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.CustomerCode == c.CustomerCode);
            var forms = await db.DealerContractForms
                .Where(f => f.OrgId == t.OrgId && f.FlagActive == "1" && (f.DealerCode == c.DealerCode || f.DealerCode == ""))
                .OrderBy(f => f.ContractFNo)
                .Select(f => new { f.ContractFNo, f.ContractFName, f.DealerCode })
                .ToListAsync();

            var dtlRows = await db.DlrContractDetails
                .Where(d => d.OrgId == t.OrgId && d.DlrContractNo == c.DlrContractNo)
                .OrderBy(d => d.Id)
                .AsNoTracking().ToListAsync();

            var models = (await db.CarModelStds.Where(m => m.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(m => m.ModelCode, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First().ModelName ?? "", StringComparer.OrdinalIgnoreCase);
            var specs = (await db.CarSpecs.Where(s => s.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(s => s.SpecCode, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First().SpecDesc ?? "", StringComparer.OrdinalIgnoreCase);
            var colors = (await db.MstCarColors.Where(x => x.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(x => $"{x.ModelCode}|{x.ColorCode}", StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

            var lines = dtlRows.Select((d, idx) =>
            {
                colors.TryGetValue($"{d.ModelCode}|{d.ColorCode}", out var cl);
                var unitPrice = d.UnitPrice ?? d.Price;
                return new
                {
                    index = idx + 1,
                    d.ModelCode,
                    modelName = models.GetValueOrDefault(d.ModelCode) ?? "",
                    d.SpecCode,
                    specDes = d.SpecCode != null ? specs.GetValueOrDefault(d.SpecCode) ?? "" : "",
                    d.ColorCode,
                    colorPairVn = cl != null ? $"{cl.ColorExtNameVN}/{cl.ColorIntNameVN}" : "",
                    colorPairEn = cl != null ? $"{cl.ColorExtName}/{cl.ColorIntName}" : "",
                    productionYear = d.ProductionYear ?? "",
                    originCar = string.IsNullOrWhiteSpace(d.OriginCar) ? "Việt Nam" : d.OriginCar,
                    d.Qty,
                    unitPrice,
                    totalUnitPrice = d.Qty * unitPrice
                };
            }).ToList();

            var totalAmount = lines.Sum(l => l.totalUnitPrice);

            return Results.Ok(new
            {
                contract = new
                {
                    c.DlrContractNo,
                    c.DlrContractNoUser,
                    c.DealerCode,
                    c.CreatedDate,
                    c.ContractDate,
                    c.Status,
                    c.FlagActive,
                    c.ContractFNo,
                    c.Note,
                    c.Promotion,
                    c.TimePayment,
                    c.MethodPayment,
                    c.TimeAndAddressDelivery,
                    c.TimeOwnerTransfer,
                    c.RightAndResponsibilityPartySeller,
                    c.RightAndResponsibilityPartyBuyer,
                    warrantly = string.IsNullOrWhiteSpace(c.Warrantly)
                        ? "Bảo hành 50.000 km hoặc 24 tháng kể từ ngày nhận xe, tùy điều kiện nào đến trước."
                        : c.Warrantly,
                    c.OtherTerms,
                    c.Remark,
                    dlrDirectorName = c.DlrDirectorName ?? "",
                    dlrPosition = string.IsNullOrWhiteSpace(c.DlrPosition) ? "Giám đốc" : c.DlrPosition,
                    dlrNote = string.IsNullOrWhiteSpace(c.DlrNote) ? "(VB ủy quyền số:.............Ngày .../../... Của.....)" : c.DlrNote,
                    cusAccountBank = c.CusAccountBank ?? "",
                    c.LastestFormDateTime,
                    totalAmount
                },
                dealer = dealer == null ? null : new
                {
                    dealer.DealerCode,
                    dealer.DealerName,
                    companyName = dealer.CompanyName ?? dealer.DealerName,
                    companyAddress = dealer.CompanyAddress ?? dealer.Address ?? "",
                    address = dealer.Address ?? dealer.CompanyAddress ?? "",
                    signer = dealer.CtrNoSigner ?? dealer.Signer ?? dealer.DirectorName ?? "",
                    signerPosition = dealer.CtrNoSignerPosition ?? dealer.SignerPosition ?? "Giám đốc",
                    phone = dealer.Phone ?? dealer.DealerPhoneNo ?? "",
                    fax = dealer.Fax ?? dealer.DealerFaxNo ?? "",
                    dealer.TaxCode
                },
                customer = customer == null ? new { FullName = c.CustomerName, Address = "", PhoneNo = "", IDCardNo = c.IDCardNo } : new { customer.FullName, customer.Address, customer.PhoneNo, IDCardNo = customer.IDCardNo ?? c.IDCardNo },
                forms,
                lines
            });
        }).RequireAuthorization();

        app.MapPost("/api/sales/print-retail-contracts/{no}/update-form", async (
            string no, SalesPrintRetailContractUpdateDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            var code = (no ?? "").Trim().ToUpperInvariant();
            if (dto.Lines == null || dto.Lines.Count == 0)
                return Results.BadRequest(new { error = "ErrHTC.Dlr_Contract_UpdContractF_TableDetailBeBlank", message = "Bảng chi tiết xe hợp đồng không được để trống." });

            return await RunInTxAsync(db, async () =>
            {
                var c = await db.DlrContracts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DlrContractNo.ToUpper() == code);
                if (c == null)
                    return Results.NotFound(new { error = "ErrHTC.Dlr_Contract_DlrContractNoNotFound", message = $"Không tìm thấy hợp đồng bán lẻ '{no}'." });

                if (c.FlagActive != "1")
                    return Results.BadRequest(new { error = "ErrHTC.Dlr_Contract_InvalidFlagActiveNotMatch", message = $"Hợp đồng '{c.DlrContractNo}' không ở trạng thái hoạt động." });

                if (await CheckDealerAccessAsync(user, db, t.OrgId, c.DealerCode) is { } denied)
                    return denied;

                if (string.IsNullOrWhiteSpace(dto.ContractFNo))
                    return Results.BadRequest(new { error = "ErrHTC.Dlr_Contract_UpdContractF", message = "Chưa chọn mẫu hợp đồng (ContractFNo)." });

                var fno = dto.ContractFNo.Trim().ToUpperInvariant();
                var formOk = await db.DealerContractForms.AnyAsync(f =>
                    f.OrgId == t.OrgId && f.FlagActive == "1"
                    && f.ContractFNo.ToUpper() == fno
                    && (f.DealerCode == c.DealerCode || f.DealerCode == ""));
                if (!formOk)
                    return Results.BadRequest(new { error = "ErrHTC.Dlr_Contract_UpdContractF", message = $"Mẫu hợp đồng '{dto.ContractFNo}' không tồn tại hoặc đã ngừng sử dụng." });
                c.ContractFNo = dto.ContractFNo.Trim();

                var dtlRows = await db.DlrContractDetails.Where(d => d.OrgId == t.OrgId && d.DlrContractNo == c.DlrContractNo).ToListAsync();
                var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
                var now = DateTime.Now;

                foreach (var line in dto.Lines)
                {
                    var mc = (line.ModelCode ?? "").Trim().ToUpperInvariant();
                    var sc = (line.SpecCode ?? "").Trim().ToUpperInvariant();
                    var cc = (line.ColorCode ?? "").Trim().ToUpperInvariant();
                    if (string.IsNullOrWhiteSpace(line.ProductionYear))
                        return Results.BadRequest(new { error = "ErrHTC.Dlr_Contract_UpdContractF", message = $"Thiếu năm sản xuất cho ({mc}/{sc}/{cc})." });
                    if (string.IsNullOrWhiteSpace(line.OriginCar))
                        return Results.BadRequest(new { error = "ErrHTC.Dlr_Contract_UpdContractF", message = $"Thiếu xuất xứ xe cho ({mc}/{sc}/{cc})." });
                    if (line.UnitPrice.HasValue && line.UnitPrice.Value < 0m)
                        return Results.BadRequest(new { error = "ErrHTC.Dlr_Contract_UpdContractF", message = $"Đơn giá của ({mc}/{sc}/{cc}) không được âm." });

                    var matched = dtlRows.FirstOrDefault(d =>
                        string.Equals(d.ModelCode, mc, StringComparison.OrdinalIgnoreCase)
                        && string.Equals(d.SpecCode ?? "", sc, StringComparison.OrdinalIgnoreCase)
                        && string.Equals(d.ColorCode ?? "", cc, StringComparison.OrdinalIgnoreCase));
                    if (matched == null)
                        return Results.BadRequest(new { error = "ErrHTC.Dlr_Contract_UpdContractF", message = $"Không tìm thấy dòng chi tiết ({mc}/{sc}/{cc}) trong hợp đồng '{c.DlrContractNo}'." });

                    matched.ProductionYear = line.ProductionYear.Trim();
                    matched.OriginCar = line.OriginCar.Trim();
                    if (line.UnitPrice.HasValue) matched.UnitPrice = line.UnitPrice.Value;
                    matched.LogLUDateTime = now;
                    matched.LogLUBy = who;
                }

                if (dto.Note != null) c.Note = dto.Note.Trim();
                if (dto.Promotion != null) c.Promotion = dto.Promotion.Trim();
                if (dto.TimePayment != null) c.TimePayment = dto.TimePayment.Trim();
                if (dto.MethodPayment != null) c.MethodPayment = dto.MethodPayment.Trim();
                if (dto.TimeAndAddressDelivery != null) c.TimeAndAddressDelivery = dto.TimeAndAddressDelivery.Trim();
                if (dto.TimeOwnerTransfer != null) c.TimeOwnerTransfer = dto.TimeOwnerTransfer.Trim();
                if (dto.RightAndResponsibilityPartySeller != null) c.RightAndResponsibilityPartySeller = dto.RightAndResponsibilityPartySeller.Trim();
                if (dto.RightAndResponsibilityPartyBuyer != null) c.RightAndResponsibilityPartyBuyer = dto.RightAndResponsibilityPartyBuyer.Trim();
                if (dto.Warrantly != null) c.Warrantly = dto.Warrantly.Trim();
                if (dto.OtherTerms != null) c.OtherTerms = dto.OtherTerms.Trim();
                if (dto.Remark != null) c.Remark = dto.Remark.Trim();
                if (dto.DlrDirectorName != null) c.DlrDirectorName = dto.DlrDirectorName.Trim();
                if (dto.DlrPosition != null) c.DlrPosition = dto.DlrPosition.Trim();
                if (dto.DlrNote != null) c.DlrNote = dto.DlrNote.Trim();
                if (dto.CusAccountBank != null) c.CusAccountBank = dto.CusAccountBank.Trim();

                c.LastestFormDateTime = now;
                c.TotalAmount = dtlRows.Sum(d => d.Qty * (d.UnitPrice ?? d.Price));
                c.LogLUDateTime = now;
                c.LogLUBy = who;

                await db.SaveChangesAsync();
                return Results.Ok(new { updated = true, c.DlrContractNo, c.ContractFNo, c.TotalAmount, c.LastestFormDateTime });
            });
        }).RequireAuthorization();

        // =========================================================================
        // 5. FrmBCTongHopKHKinhDoanhDL — Báo cáo tổng hợp Kế hoạch kinh doanh ĐL
        //    (Rpt_BusinessPlan_SummaryX — BPL_BusinessPlan / BPL_BusinessPlanDtl)
        // =========================================================================
        app.MapGet("/api/sales/reports/business-plan-summary", async (
            AppDbContext db, ITenantContext t, ClaimsPrincipal user,
            int? yearPlan, string? dealerCode, string? status, string? version, string? timesPlan, bool? getAppCustomer) =>
        {
            var scope = await ResolveDealerScopeAsync(user, db, t.OrgId);
            if (scope != null && !string.IsNullOrWhiteSpace(dealerCode)
                && !string.Equals(dealerCode.Trim(), "ALL", StringComparison.OrdinalIgnoreCase)
                && !string.Equals(scope, dealerCode.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                return Results.Json(new
                {
                    error = "ErrHTC.CommonAppData_MstDealerCannotAccess",
                    message = $"Tài khoản đại lý '{scope}' không có quyền xem kế hoạch kinh doanh của đại lý '{dealerCode.Trim()}'."
                }, statusCode: 403);
            }

            var effYear = yearPlan ?? DateTime.Now.Year;
            if (effYear < 2000 || effYear > 2100)
                return Results.BadRequest(new { error = "ErrHTC.Rpt_BusinessPlan_SummaryX_InvalidYearPlan", message = "Năm kế hoạch không hợp lệ." });

            var appCust = getAppCustomer ?? false;
            var st = (status ?? "").Trim().ToUpperInvariant();
            var ver = (version ?? "").Trim().ToUpperInvariant();
            var tp = (timesPlan ?? "").Trim();

            if (!appCust)
            {
                if (string.IsNullOrEmpty(st))
                    return Results.BadRequest(new { error = "ErrHTC.Rpt_BusinessPlan_SummaryX_InvalidBusinessPlanStatus", message = "Chưa chọn trạng thái kế hoạch." });

                if (string.IsNullOrEmpty(tp)
                    && !string.Equals(st, "P", StringComparison.OrdinalIgnoreCase)
                    && !(string.Equals(st, "A2", StringComparison.OrdinalIgnoreCase) && string.Equals(ver, "ACTUAL", StringComparison.OrdinalIgnoreCase)))
                {
                    return Results.BadRequest(new { error = "ErrHTC.Rpt_BusinessPlan_SummaryX_InvalidTimesPlan", message = "Chưa chọn lần lập kế hoạch (TimesPlan)." });
                }
            }

            var targetDealer = scope ?? (string.IsNullOrWhiteSpace(dealerCode) || string.Equals(dealerCode.Trim(), "ALL", StringComparison.OrdinalIgnoreCase)
                ? null : dealerCode.Trim().ToUpperInvariant());

            var hq = db.BusinessPlanHeaders.Where(h => h.OrgId == t.OrgId && h.YearPlan == effYear);
            if (targetDealer != null) hq = hq.Where(h => h.DealerCode.ToUpper() == targetDealer);
            if (!string.IsNullOrEmpty(st)) hq = hq.Where(h => h.Status.ToUpper() == st);
            if (!string.IsNullOrEmpty(ver)) hq = hq.Where(h => h.Version.ToUpper() == ver);
            if (!string.IsNullOrEmpty(tp) && int.TryParse(tp, out var tpNum))
                hq = hq.Where(h => h.TimesPlan == tpNum);

            var headers = await hq.OrderBy(h => h.DealerCode).ThenBy(h => h.BusinessPlanCode).AsNoTracking().ToListAsync();
            var bpCodes = headers.Select(h => h.BusinessPlanCode).Distinct().ToList();
            var dtls = bpCodes.Count == 0
                ? new List<BusinessPlanDtl>()
                : await db.BusinessPlanDtls.Where(d => d.OrgId == t.OrgId && bpCodes.Contains(d.BusinessPlanCode)).AsNoTracking().ToListAsync();

            var dealers = (await db.Dealers.Where(d => d.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(d => d.DealerCode, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
            var provMap = (await db.MstProvinces.Where(p => p.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(p => p.ProvinceCode, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First().AreaCode ?? "", StringComparer.OrdinalIgnoreCase);
            var areaMap = (await db.Areas.Where(a => a.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(a => a.AreaCode, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
            var models = (await db.CarModelStds.Where(m => m.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(m => m.ModelCode, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First().ModelName ?? "", StringComparer.OrdinalIgnoreCase);

            var hdrMap = headers.ToDictionary(h => h.BusinessPlanCode, StringComparer.OrdinalIgnoreCase);

            var items = new List<object>();
            foreach (var d in dtls)
            {
                if (!hdrMap.TryGetValue(d.BusinessPlanCode, out var h)) continue;
                dealers.TryGetValue(h.DealerCode, out var dlr);
                var areaName = "";
                if (dlr?.ProvinceCode != null && provMap.TryGetValue(dlr.ProvinceCode, out var ac) && areaMap.TryGetValue(ac, out var ar))
                {
                    if (ar.Level == 3 && !string.IsNullOrWhiteSpace(ar.AreaRootCode) && areaMap.TryGetValue(ar.AreaRootCode, out var root))
                        areaName = root.AreaName;
                    else
                        areaName = ar.AreaName;
                }
                var modelName = models.GetValueOrDefault(d.ModelCode) ?? "";

                var rtlMonths = new[] { d.Rtl_QtyM1, d.Rtl_QtyM2, d.Rtl_QtyM3, d.Rtl_QtyM4, d.Rtl_QtyM5, d.Rtl_QtyM6, d.Rtl_QtyM7, d.Rtl_QtyM8, d.Rtl_QtyM9, d.Rtl_QtyM10, d.Rtl_QtyM11, d.Rtl_QtyM12 };
                var ordMonths = new[] { d.Ord_QtyM1, d.Ord_QtyM2, d.Ord_QtyM3, d.Ord_QtyM4, d.Ord_QtyM5, d.Ord_QtyM6, d.Ord_QtyM7, d.Ord_QtyM8, d.Ord_QtyM9, d.Ord_QtyM10, d.Ord_QtyM11, d.Ord_QtyM12 };
                var boMonths = new[] { d.BO_QtyM1, d.BO_QtyM2, d.BO_QtyM3, d.BO_QtyM4, d.BO_QtyM5, d.BO_QtyM6, d.BO_QtyM7, d.BO_QtyM8, d.BO_QtyM9, d.BO_QtyM10, d.BO_QtyM11, d.BO_QtyM12 };

                void PushPlanRow(string planType, decimal[] m)
                {
                    items.Add(new
                    {
                        h.BusinessPlanCode,
                        h.YearPlan,
                        h.Status,
                        h.Version,
                        h.TimesPlan,
                        dealerCode = h.DealerCode,
                        dealerName = dlr?.DealerName ?? "",
                        areaNameDealer = areaName,
                        htcStaffInCharge = h.HTCStaffInCharge ?? dlr?.HTCStaffInCharge ?? "",
                        d.ModelCode,
                        modelName,
                        planType,
                        m1 = m[0], m2 = m[1], m3 = m[2], m4 = m[3], m5 = m[4], m6 = m[5],
                        m7 = m[6], m8 = m[7], m9 = m[8], m10 = m[9], m11 = m[10], m12 = m[11],
                        total = m.Sum()
                    });
                }

                PushPlanRow("RETAIL", rtlMonths);
                PushPlanRow("ORDER", ordMonths);
                PushPlanRow("BO", boMonths);
            }

            return Results.Ok(new { yearPlan = effYear, count = items.Count, items });
        }).RequireAuthorization();

        // =========================================================================
        // 6-8. FrmRetailByDealer / FrmRetailBySpec / FrmPivotRetailContract
        //      (Rpt_DlrContractGet — Dlr_Contract / Dlr_ContractDtl / DLS_Deal)
        // =========================================================================
        static IResult? ValidateRetailContractDates(
            DateTime? deliveryDateFrom, DateTime? deliveryDateTo,
            DateTime? createDateFrom, DateTime? createDateTo,
            DateTime? dateBegin,
            out DateTime delivFrom, out DateTime delivTo,
            out DateTime crtFrom, out DateTime crtTo, out DateTime beginDt)
        {
            delivFrom = (deliveryDateFrom ?? new DateTime(2000, 1, 1)).Date;
            delivTo = (deliveryDateTo ?? new DateTime(2099, 12, 31)).Date;
            crtFrom = (createDateFrom ?? new DateTime(2000, 1, 1)).Date;
            crtTo = (createDateTo ?? new DateTime(2099, 12, 31)).Date;
            beginDt = (dateBegin ?? crtFrom).Date;

            if (delivFrom > delivTo)
                return Results.BadRequest(new { error = "ErrHTC.RptPivot_DlrContractGet_InvalidInputDeliveryDate", message = "Ngày giao xe từ phải <= Ngày giao xe đến." });
            if (crtFrom > crtTo)
                return Results.BadRequest(new { error = "ErrHTC.RptPivot_DlrContractGet_InvalidInputCreateDate", message = "Ngày tạo HĐ từ phải <= Ngày tạo HĐ đến." });
            if (beginDt > crtFrom)
                return Results.BadRequest(new { error = "ErrHTC.RptPivot_DlrContractGet_BeginDateAfterCreateDateFrom", message = "Ngày dữ liệu gốc không được lớn hơn Ngày tạo HĐ từ." });
            if (beginDt > delivFrom)
                return Results.BadRequest(new { error = "ErrHTC.RptPivot_DlrContractGet_InvalidInputBeginDate", message = "Ngày dữ liệu gốc không được lớn hơn Ngày giao xe từ." });
            return null;
        }

        async Task<(List<RetailContractCalcRow> rows, string? errResult)> BuildRetailContractRowsAsync(
            AppDbContext db, ITenantContext t, ClaimsPrincipal user,
            DateTime delivFrom, DateTime delivTo, DateTime crtFrom, DateTime crtTo, DateTime beginDt,
            string? dealerCode, string? areaCode)
        {
            var scope = await ResolveDealerScopeAsync(user, db, t.OrgId);
            if (scope != null && !string.IsNullOrWhiteSpace(dealerCode)
                && !string.Equals(dealerCode.Trim(), "ALL", StringComparison.OrdinalIgnoreCase)
                && !string.Equals(scope, dealerCode.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                return (new List<RetailContractCalcRow>(), "FORBID:" + dealerCode.Trim());
            }

            var targetDealer = scope ?? (string.IsNullOrWhiteSpace(dealerCode) || string.Equals(dealerCode.Trim(), "ALL", StringComparison.OrdinalIgnoreCase)
                ? null : dealerCode.Trim().ToUpperInvariant());
            var targetArea = string.IsNullOrWhiteSpace(areaCode) ? null : areaCode.Trim().ToUpperInvariant();

            var dealers = await db.Dealers.Where(d => d.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var provMap = (await db.MstProvinces.Where(p => p.OrgId == t.OrgId).ToListAsync())
                .GroupBy(p => p.ProvinceCode, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
            var areaMap = (await db.Areas.Where(a => a.OrgId == t.OrgId).ToListAsync())
                .GroupBy(a => a.AreaCode, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First().AreaName, StringComparer.OrdinalIgnoreCase);

            var validDealers = dealers
                .Where(d => !string.Equals(d.DealerCode, "HTC", StringComparison.OrdinalIgnoreCase)
                         && !string.Equals(d.DealerCode, "HTC.Public", StringComparison.OrdinalIgnoreCase))
                .Where(d => targetDealer == null || string.Equals(d.DealerCode, targetDealer, StringComparison.OrdinalIgnoreCase))
                .Where(d => targetArea == null || (d.ProvinceCode != null && provMap.TryGetValue(d.ProvinceCode, out var pv) && string.Equals(pv.AreaCode, targetArea, StringComparison.OrdinalIgnoreCase)))
                .ToDictionary(d => d.DealerCode, d => d, StringComparer.OrdinalIgnoreCase);

            var ctrs = (await db.DlrContracts
                .Where(c => c.OrgId == t.OrgId && c.DealerCodeBuyer == null && (c.Status == "A" || c.Status == "F") && (c.ApproveDTime ?? c.CreatedAt) >= beginDt)
                .AsNoTracking().ToListAsync())
                .Where(c => validDealers.ContainsKey(c.DealerCode))
                .ToList();

            var ctrMap = ctrs.ToDictionary(c => c.DlrContractNo, c => c, StringComparer.OrdinalIgnoreCase);
            var ctrNos = ctrs.Select(c => c.DlrContractNo).Distinct().ToList();
            if (ctrNos.Count == 0)
                return (new List<RetailContractCalcRow>(), null);

            var dtls = await db.DlrContractDetails
                .Where(d => d.OrgId == t.OrgId && d.DlrContractNo != null && ctrNos.Contains(d.DlrContractNo))
                .ToListAsync();

            var deals = await db.DealerDeals
                .Where(dd => dd.OrgId == t.OrgId && dd.DlrContractNo != null && ctrNos.Contains(dd.DlrContractNo) && dd.DealerCodeBuyer == null)
                .AsNoTracking().ToListAsync();
            var dealIds = deals.Select(d => d.Id).ToHashSet();
            var dealDtls = await db.DealerDealDetails
                .Where(dd => dd.OrgId == t.OrgId && dealIds.Contains(dd.DealId) && dd.DeliveryStatus == "A")
                .ToListAsync();
            var dealById = deals.ToDictionary(d => d.Id, d => d);

            var cancels = await db.DlrContractCancels
                .Where(c => c.OrgId == t.OrgId && c.ContractCancelStatus == "A" && c.CreatedDate >= beginDt)
                .AsNoTracking().ToListAsync();
            var cancelByNo = cancels.ToDictionary(c => c.ContractCNo, c => c, StringComparer.OrdinalIgnoreCase);
            var cancelSet = cancels.Select(c => c.ContractCNo).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var cancelDtls = (await db.DlrContractCancelDtls.Where(cd => cd.OrgId == t.OrgId && cancelSet.Contains(cd.ContractCNo)).ToListAsync())
                .Where(cd => ctrNos.Contains(cd.DlrContractNo, StringComparer.OrdinalIgnoreCase))
                .ToList();
            var cancelCars = (await db.DlrContractCancelCars.Where(cc => cc.OrgId == t.OrgId && cancelSet.Contains(cc.ContractCNo)).ToListAsync())
                .Where(cc => ctrNos.Contains(cc.DlrContractNo, StringComparer.OrdinalIgnoreCase))
                .ToList();

            var cars = (await db.CarVinMasters.Where(c => c.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(c => string.IsNullOrWhiteSpace(c.CarId) ? c.VIN : c.CarId, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
            var specs = (await db.CarSpecs.Where(s => s.OrgId == t.OrgId).ToListAsync())
                .GroupBy(s => s.SpecCode, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First().SpecDesc ?? "", StringComparer.OrdinalIgnoreCase);
            var colors = (await db.MstCarColors.Where(x => x.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(x => $"{x.ModelCode}|{x.ColorCode}", StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
            var salesmen = (await db.SalesMen.Where(s => s.OrgId == t.OrgId).ToListAsync())
                .GroupBy(s => s.SalesManCode, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First().SalesManName, StringComparer.OrdinalIgnoreCase);
            var custs = (await db.DealerCustomers.Where(c => c.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(c => c.CustomerCode, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
            var banks = (await db.MstBanks.Where(b => b.OrgId == t.OrgId).ToListAsync())
                .GroupBy(b => b.BankCode, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First().BankName ?? "", StringComparer.OrdinalIgnoreCase);
            var salesTypes = (await db.MstDealerSalesTypes.Where(s => s.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(s => s.SalesType, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First().SalesTypeNameVN ?? g.Key, StringComparer.OrdinalIgnoreCase);
            var distMap = (await db.MstDistricts.Where(d => d.OrgId == t.OrgId).ToListAsync())
                .GroupBy(d => d.DistrictCode, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First().DistrictName ?? "", StringComparer.OrdinalIgnoreCase);

            var crtEnd = crtTo.AddDays(1).AddTicks(-1);
            var delivEnd = delivTo.AddDays(1).AddTicks(-1);

            var result = new List<RetailContractCalcRow>();
            foreach (var d in dtls)
            {
                if (d.DlrContractNo == null || !ctrMap.TryGetValue(d.DlrContractNo, out var c)) continue;
                validDealers.TryGetValue(c.DealerCode, out var dlr);
                var apprDt = c.ApproveDTime ?? c.CreatedAt;

                var matchingDtls = dealDtls.Where(dd =>
                {
                    if (!dealById.TryGetValue(dd.DealId, out var hdr)) return false;
                    if (!string.Equals(hdr.DlrContractNo, c.DlrContractNo, StringComparison.OrdinalIgnoreCase)) return false;
                    if (!cars.TryGetValue(dd.CarId, out var car)) return true;
                    return string.Equals(car.ModelCode, d.ModelCode, StringComparison.OrdinalIgnoreCase)
                        && string.Equals(car.SpecCode ?? "", d.SpecCode ?? "", StringComparison.OrdinalIgnoreCase)
                        && string.Equals(car.ColorCode ?? "", d.ColorCode ?? "", StringComparison.OrdinalIgnoreCase);
                }).ToList();

                var matchingCancels = cancelDtls.Where(cd =>
                    string.Equals(cd.DlrContractNo, c.DlrContractNo, StringComparison.OrdinalIgnoreCase)
                    && string.Equals(cd.ModelCode ?? "", d.ModelCode, StringComparison.OrdinalIgnoreCase)
                    && string.Equals(cd.SpecCode ?? "", d.SpecCode ?? "", StringComparison.OrdinalIgnoreCase)
                    && string.Equals(cd.ColorCode ?? "", d.ColorCode ?? "", StringComparison.OrdinalIgnoreCase)).ToList();

                var matchingCancelCars = cancelCars.Where(cc =>
                    string.Equals(cc.DlrContractNo, c.DlrContractNo, StringComparison.OrdinalIgnoreCase)
                    && string.Equals(cc.ModelCode ?? "", d.ModelCode, StringComparison.OrdinalIgnoreCase)
                    && string.Equals(cc.SpecCode ?? "", d.SpecCode ?? "", StringComparison.OrdinalIgnoreCase)
                    && string.Equals(cc.ColorCode ?? "", d.ColorCode ?? "", StringComparison.OrdinalIgnoreCase)).ToList();

                var dauKy = apprDt < crtFrom ? d.Qty : 0;
                var phatSinh = apprDt >= crtFrom && apprDt <= crtEnd ? d.Qty : 0;

                var giaoTruoc = matchingDtls.Count(dd => dd.DeliveryDate != null && dd.DeliveryDate < delivFrom);
                var giaoTrongKy = matchingDtls.Count(dd => dd.DeliveryDate != null && dd.DeliveryDate >= delivFrom && dd.DeliveryDate <= delivEnd);

                DateTime CancelTime(string cno, DateTime fallback) =>
                    cancelByNo.TryGetValue(cno, out var ch) ? (ch.ApprovedDate ?? ch.CreatedDate) : fallback;

                var huyTruoc = (int)matchingCancels.Where(cd => CancelTime(cd.ContractCNo, cd.LogLUDateTime) < crtFrom).Sum(cd => cd.Qty ?? 0m);
                var huyTrongKy = (int)matchingCancels.Where(cd => { var ct = CancelTime(cd.ContractCNo, cd.LogLUDateTime); return ct >= crtFrom && ct <= crtEnd; }).Sum(cd => cd.Qty ?? 0m);

                var huyTrongKyRc1 = matchingCancelCars.Count(cc =>
                {
                    var ct = CancelTime(cc.ContractCNo, cc.LogLUDateTime);
                    return ct >= crtFrom && ct <= crtEnd && string.Equals(cc.CtrCType, "RC1", StringComparison.OrdinalIgnoreCase);
                });
                var effectiveHuyPS = apprDt >= crtFrom && apprDt <= crtEnd ? (huyTrongKyRc1 > 0 ? huyTrongKyRc1 : huyTrongKy) : 0;
                var effectiveHuyRC = apprDt < crtFrom ? (huyTrongKyRc1 > 0 ? huyTrongKyRc1 : huyTrongKy) : 0;

                var tonDau = Math.Max(0, dauKy - giaoTruoc - huyTruoc);
                var tonCuoi = Math.Max(0, tonDau + phatSinh - giaoTrongKy - huyTrongKy);

                if (tonDau == 0 && phatSinh == 0 && giaoTrongKy == 0 && huyTrongKy == 0)
                    continue;

                custs.TryGetValue(c.CustomerCode, out var cust);
                var provName = cust?.ProvinceCode != null && provMap.TryGetValue(cust.ProvinceCode, out var cpv) ? cpv.ProvinceName ?? "" : "";
                var distName = cust?.DistrictCode != null ? distMap.GetValueOrDefault(cust.DistrictCode) ?? "" : "";
                var dlrAreaName = dlr?.ProvinceCode != null && provMap.TryGetValue(dlr.ProvinceCode, out var dpv) && dpv.AreaCode != null
                    ? areaMap.GetValueOrDefault(dpv.AreaCode) ?? "" : "";
                colors.TryGetValue($"{d.ModelCode}|{d.ColorCode}", out var cl);

                result.Add(new RetailContractCalcRow
                {
                    DlrContractNo = c.DlrContractNo,
                    DealerCode = c.DealerCode,
                    DealerName = dlr?.DealerName ?? "",
                    AreaNameDealer = dlrAreaName,
                    HTCStaffInCharge = dlr?.HTCStaffInCharge ?? "",
                    ModelCode = d.ModelCode,
                    SpecCode = d.SpecCode ?? "",
                    SpecDescription = d.SpecCode != null ? specs.GetValueOrDefault(d.SpecCode) ?? "" : "",
                    ColorCode = d.ColorCode ?? "",
                    ColorExtCode = cl?.ColorExtCode ?? d.ColorCode ?? "",
                    ColorExtNameVn = cl?.ColorExtNameVN ?? "",
                    SMName = salesmen.GetValueOrDefault(c.SalesManCode) ?? c.SalesManCode,
                    CustomerName = cust?.FullName ?? c.CustomerName,
                    CustomerAddress = cust?.Address ?? "",
                    BankName = !string.IsNullOrWhiteSpace(c.BankCode) ? banks.GetValueOrDefault(c.BankCode!) ?? c.BankCode! : "Trả thẳng",
                    SalesTypeNameVN = salesTypes.GetValueOrDefault(c.SalesType) ?? c.SalesType,
                    ProvinceName = provName,
                    DistrictName = distName,
                    UnitPrice = d.UnitPrice ?? d.Price,
                    CreatedDate = apprDt,
                    TonDauChuaGiao = tonDau,
                    PhatSinhTrongKy = phatSinh,
                    GiaoXeTrongKy = giaoTrongKy,
                    SoLuongHuy = huyTrongKy,
                    SoLuongHuyPS = effectiveHuyPS,
                    SoLuongHuyRC = effectiveHuyRC,
                    TonCuoiChuaGiao = tonCuoi
                });
            }

            return (result, null);
        }

        // 6. FrmRetailByDealer
        app.MapGet("/api/sales/reports/retail-by-dealer", async (
            AppDbContext db, ITenantContext t, ClaimsPrincipal user,
            DateTime? deliveryDateFrom, DateTime? deliveryDateTo,
            DateTime? createDateFrom, DateTime? createDateTo,
            DateTime? dateBegin, string? dealerCode, string? areaCode, bool? checkWH) =>
        {
            if (ValidateRetailContractDates(deliveryDateFrom, deliveryDateTo, createDateFrom, createDateTo, dateBegin,
                out var delivFrom, out var delivTo, out var crtFrom, out var crtTo, out var beginDt) is { } bad)
                return bad;

            var (rows, err) = await BuildRetailContractRowsAsync(db, t, user, delivFrom, delivTo, crtFrom, crtTo, beginDt, dealerCode, areaCode);
            if (err != null)
                return Results.Json(new { error = "ErrHTC.CommonAppData_MstDealerCannotAccess", message = "Không có quyền truy cập đại lý khác." }, statusCode: 403);

            var items = rows.GroupBy(r => r.DealerCode, StringComparer.OrdinalIgnoreCase)
                .Select(g => new
                {
                    dealerCode = g.Key,
                    dealerName = g.First().DealerName,
                    tonDauChuaGiao = g.Sum(x => x.TonDauChuaGiao),
                    phatSinhTrongKy = g.Sum(x => x.PhatSinhTrongKy),
                    giaoXeTrongKy = g.Sum(x => x.GiaoXeTrongKy),
                    soLuongHuy = g.Sum(x => x.SoLuongHuy),
                    tonCuoiChuaGiao = g.Sum(x => x.TonCuoiChuaGiao)
                })
                .OrderBy(x => x.dealerCode)
                .ToList();

            return Results.Ok(new { checkWH = checkWH ?? false, count = items.Count, items });
        }).RequireAuthorization();

        // 7. FrmRetailBySpec
        app.MapGet("/api/sales/reports/retail-by-spec", async (
            AppDbContext db, ITenantContext t, ClaimsPrincipal user,
            DateTime? deliveryDateFrom, DateTime? deliveryDateTo,
            DateTime? createDateFrom, DateTime? createDateTo,
            DateTime? dateBegin, string? dealerCode, string? areaCode, bool? checkWH) =>
        {
            if (ValidateRetailContractDates(deliveryDateFrom, deliveryDateTo, createDateFrom, createDateTo, dateBegin,
                out var delivFrom, out var delivTo, out var crtFrom, out var crtTo, out var beginDt) is { } bad)
                return bad;

            var (rows, err) = await BuildRetailContractRowsAsync(db, t, user, delivFrom, delivTo, crtFrom, crtTo, beginDt, dealerCode, areaCode);
            if (err != null)
                return Results.Json(new { error = "ErrHTC.CommonAppData_MstDealerCannotAccess", message = "Không có quyền truy cập đại lý khác." }, statusCode: 403);

            var items = rows.GroupBy(r => new { r.ModelCode, r.SpecCode, r.SpecDescription })
                .Select(g => new
                {
                    modelCode = g.Key.ModelCode,
                    specCode = g.Key.SpecCode,
                    specDesc = g.Key.SpecDescription,
                    tonDauChuaGiao = g.Sum(x => x.TonDauChuaGiao),
                    phatSinhTrongKy = g.Sum(x => x.PhatSinhTrongKy),
                    giaoXeTrongKy = g.Sum(x => x.GiaoXeTrongKy),
                    soLuongHuy = g.Sum(x => x.SoLuongHuy),
                    tonCuoiChuaGiao = g.Sum(x => x.TonCuoiChuaGiao)
                })
                .OrderBy(x => x.modelCode).ThenBy(x => x.specCode)
                .ToList();

            return Results.Ok(new { checkWH = checkWH ?? false, count = items.Count, items });
        }).RequireAuthorization();

        // 8. FrmPivotRetailContract
        app.MapGet("/api/sales/reports/pivot-retail-contract", async (
            AppDbContext db, ITenantContext t, ClaimsPrincipal user,
            DateTime? deliveryDateFrom, DateTime? deliveryDateTo,
            DateTime? createDateFrom, DateTime? createDateTo,
            DateTime? dateBegin, string? dealerCode, string? areaCode, bool? checkWH) =>
        {
            if (ValidateRetailContractDates(deliveryDateFrom, deliveryDateTo, createDateFrom, createDateTo, dateBegin,
                out var delivFrom, out var delivTo, out var crtFrom, out var crtTo, out var beginDt) is { } bad)
                return bad;

            var (rows, err) = await BuildRetailContractRowsAsync(db, t, user, delivFrom, delivTo, crtFrom, crtTo, beginDt, dealerCode, areaCode);
            if (err != null)
                return Results.Json(new { error = "ErrHTC.CommonAppData_MstDealerCannotAccess", message = "Không có quyền truy cập đại lý khác." }, statusCode: 403);

            var items = rows.OrderBy(r => r.DealerCode).ThenBy(r => r.ModelCode).ThenBy(r => r.SpecCode).ToList();
            return Results.Ok(new { checkWH = checkWH ?? false, count = items.Count, items });
        }).RequireAuthorization();

        // =========================================================================
        // 9-10. FrmPivotRevenueByDealer / FrmPivotRevenueBySpec (Rpt_Revenue_HTCInvoice)
        // =========================================================================
        async Task<(List<RevenueRow> rows, IResult? err)> LoadRevenueRowsAsync(AppDbContext db, ITenantContext t, ClaimsPrincipal user, int? year)
        {
            if (await CheckHTCDirectAsync(user, db, t.OrgId) is { } denied)
                return (new List<RevenueRow>(), denied);

            if (!year.HasValue || year.Value < 2000 || year.Value > DateTime.Now.Year)
                return (new List<RevenueRow>(), Results.BadRequest(new { error = "ErrHTC.RptStatistic_DealerStock_21_InvalidInput", message = "Năm thống kê không hợp lệ." }));

            var dFrom = new DateTime(year.Value, 1, 1);
            var dTo = new DateTime(year.Value, 12, 31, 23, 59, 59);

            var joined = await (from d in db.VatHtcInvoiceDetails.Where(x => x.OrgId == t.OrgId && x.HTCStatusDetail == "F")
                                join h in db.VatHtcInvoices.Where(x => x.OrgId == t.OrgId && x.VatHTCStatus == "F"
                                    && x.HTCInvoiceDate != null && x.HTCInvoiceDate >= dFrom && x.HTCInvoiceDate <= dTo)
                                    on d.HTCInvoiceCode equals h.HTCInvoiceCode
                                select new
                                {
                                    d.VIN,
                                    d.HTCUnitPrice,
                                    d.HTCVAT,
                                    d.ActualSpec,
                                    d.SpecCode,
                                    h.DealerCode,
                                    h.HTCInvoiceDate
                                }).ToListAsync();

            var vins = joined.Select(x => x.VIN).Distinct().ToList();
            var carMap = vins.Count == 0
                ? new Dictionary<string, CarVinMaster>(StringComparer.OrdinalIgnoreCase)
                : (await db.CarVinMasters.Where(c => c.OrgId == t.OrgId && vins.Contains(c.VIN)).ToListAsync())
                    .GroupBy(c => c.VIN, StringComparer.OrdinalIgnoreCase)
                    .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

            var dealers = (await db.Dealers.Where(d => d.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(d => d.DealerCode, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

            var specs = (await db.CarSpecs.Where(s => s.OrgId == t.OrgId).ToListAsync())
                .GroupBy(s => s.SpecCode, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

            var list = new List<RevenueRow>();
            foreach (var r in joined)
            {
                carMap.TryGetValue(r.VIN, out var cv);
                var dc = r.DealerCode ?? cv?.DealerCode ?? "";
                dealers.TryGetValue(dc, out var dlr);
                var actSpec = r.ActualSpec ?? cv?.ActualSpec ?? r.SpecCode ?? cv?.SpecCode ?? "";
                specs.TryGetValue(actSpec, out var sp);

                var unitPrice = r.HTCUnitPrice ?? 0m;
                var vat = r.HTCVAT ?? 0m;
                var rev = vat >= 0m ? Math.Round(unitPrice / ((vat / 100m) + 1m), 0) : unitPrice;

                list.Add(new RevenueRow
                {
                    DealerCode = dc,
                    DealerName = dlr?.DealerName ?? "",
                    CompanyName = dlr?.CompanyName ?? dlr?.DealerName ?? "",
                    ModelCode = cv?.ModelCode ?? sp?.ModelCode ?? "",
                    ActualSpec = actSpec,
                    SpecDesc = sp?.SpecDesc ?? "",
                    AssemblyStatus = sp?.AssemblyStatus ?? "",
                    Month = r.HTCInvoiceDate!.Value.Month,
                    Revenue = rev
                });
            }

            return (list, null);
        }

        // 9. FrmPivotRevenueByDealer
        app.MapGet("/api/sales/reports/pivot-revenue-by-dealer", async (
            AppDbContext db, ITenantContext t, ClaimsPrincipal user, int? year, bool? checkWH) =>
        {
            var (rows, err) = await LoadRevenueRowsAsync(db, t, user, year);
            if (err != null) return err;

            var items = rows.GroupBy(r => r.DealerCode, StringComparer.OrdinalIgnoreCase)
                .Select(g =>
                {
                    var sl = new int[12];
                    var dt = new decimal[12];
                    foreach (var x in g)
                    {
                        var m = x.Month - 1;
                        if (m >= 0 && m < 12) { sl[m]++; dt[m] += x.Revenue; }
                    }
                    return new
                    {
                        dealerCode = g.Key,
                        dealerName = g.First().DealerName,
                        companyName = g.First().CompanyName,
                        soluong_01 = sl[0], soluong_02 = sl[1], soluong_03 = sl[2], soluong_04 = sl[3],
                        soluong_05 = sl[4], soluong_06 = sl[5], soluong_07 = sl[6], soluong_08 = sl[7],
                        soluong_09 = sl[8], soluong_10 = sl[9], soluong_11 = sl[10], soluong_12 = sl[11],
                        soluong = sl.Sum(),
                        tongdoanhthu_01 = dt[0], tongdoanhthu_02 = dt[1], tongdoanhthu_03 = dt[2], tongdoanhthu_04 = dt[3],
                        tongdoanhthu_05 = dt[4], tongdoanhthu_06 = dt[5], tongdoanhthu_07 = dt[6], tongdoanhthu_08 = dt[7],
                        tongdoanhthu_09 = dt[8], tongdoanhthu_10 = dt[9], tongdoanhthu_11 = dt[10], tongdoanhthu_12 = dt[11],
                        tongdoanhthu = dt.Sum()
                    };
                })
                .OrderBy(x => x.dealerCode)
                .ToList();

            return Results.Ok(new { year = year!.Value, checkWH = checkWH ?? false, count = items.Count, items });
        }).RequireAuthorization();

        // 10. FrmPivotRevenueBySpec
        app.MapGet("/api/sales/reports/pivot-revenue-by-spec", async (
            AppDbContext db, ITenantContext t, ClaimsPrincipal user, int? year, bool? checkWH) =>
        {
            var (rows, err) = await LoadRevenueRowsAsync(db, t, user, year);
            if (err != null) return err;

            var items = rows.GroupBy(r => new { r.ModelCode, r.ActualSpec, r.SpecDesc, r.AssemblyStatus })
                .Select(g =>
                {
                    var sl = new int[12];
                    var dt = new decimal[12];
                    foreach (var x in g)
                    {
                        var m = x.Month - 1;
                        if (m >= 0 && m < 12) { sl[m]++; dt[m] += x.Revenue; }
                    }
                    return new
                    {
                        modelCode = g.Key.ModelCode,
                        actualSpec = g.Key.ActualSpec,
                        specDesc = g.Key.SpecDesc,
                        assemblyStatus = g.Key.AssemblyStatus,
                        soluong_01 = sl[0], soluong_02 = sl[1], soluong_03 = sl[2], soluong_04 = sl[3],
                        soluong_05 = sl[4], soluong_06 = sl[5], soluong_07 = sl[6], soluong_08 = sl[7],
                        soluong_09 = sl[8], soluong_10 = sl[9], soluong_11 = sl[10], soluong_12 = sl[11],
                        soluong = sl.Sum(),
                        tongdoanhthu_01 = dt[0], tongdoanhthu_02 = dt[1], tongdoanhthu_03 = dt[2], tongdoanhthu_04 = dt[3],
                        tongdoanhthu_05 = dt[4], tongdoanhthu_06 = dt[5], tongdoanhthu_07 = dt[6], tongdoanhthu_08 = dt[7],
                        tongdoanhthu_09 = dt[8], tongdoanhthu_10 = dt[9], tongdoanhthu_11 = dt[10], tongdoanhthu_12 = dt[11],
                        tongdoanhthu = dt.Sum()
                    };
                })
                .OrderBy(x => x.modelCode).ThenBy(x => x.actualSpec)
                .ToList();

            return Results.Ok(new { year = year!.Value, checkWH = checkWH ?? false, count = items.Count, items });
        }).RequireAuthorization();

        // =========================================================================
        // 11. FrmSalesReportByModel — Báo cáo bán hàng theo Model (ngày 01..31)
        //     (RptStatistic_HTCStockOut02 — Car_Car / Car_DeliveryOrderDetail)
        // =========================================================================
        app.MapGet("/api/sales/reports/sales-by-model", async (
            AppDbContext db, ITenantContext t, ClaimsPrincipal user, string? month, bool? checkWH) =>
        {
            if (await CheckHTCDirectAsync(user, db, t.OrgId) is { } denied)
                return denied;

            if (string.IsNullOrWhiteSpace(month)
                || !DateTime.TryParseExact(month.Trim() + "-01", "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var mStart))
            {
                return Results.BadRequest(new { error = "ErrHTC.RptStatistic_HTCStockOut02", message = "Tháng báo cáo phải đúng định dạng yyyy-MM." });
            }

            var mEnd = mStart.AddMonths(1).AddDays(-1).AddDays(1).AddTicks(-1);
            var dods = await db.DeliveryOrderCars
                .Where(x => x.OrgId == t.OrgId
                    && x.DeliveryOutDate != null
                    && x.DeliveryOutDate >= mStart && x.DeliveryOutDate <= mEnd
                    && (x.ConfirmStatus == "A" || x.ConfirmStatus == "F"))
                .AsNoTracking().ToListAsync();

            var vins = dods.Select(x => x.Vin).Distinct().ToList();
            var cars = vins.Count == 0
                ? new Dictionary<string, CarVinMaster>(StringComparer.OrdinalIgnoreCase)
                : (await db.CarVinMasters.Where(c => c.OrgId == t.OrgId && c.FlagActive == "1" && vins.Contains(c.VIN)).AsNoTracking().ToListAsync())
                    .GroupBy(c => c.VIN, StringComparer.OrdinalIgnoreCase)
                    .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

            var models = (await db.CarModelStds.Where(m => m.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(m => m.ModelCode, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First().ModelName ?? "", StringComparer.OrdinalIgnoreCase);

            var details = new List<object>();
            var byModel = new Dictionary<string, int[]>(StringComparer.OrdinalIgnoreCase);

            foreach (var d in dods)
            {
                if (!cars.TryGetValue(d.Vin, out var cv)) continue;
                var mc = cv.ModelCode ?? d.ModelCode ?? "UNKNOWN";
                var day = d.DeliveryOutDate!.Value.Day;
                if (!byModel.TryGetValue(mc, out var days))
                {
                    days = new int[31];
                    byModel[mc] = days;
                }
                if (day >= 1 && day <= 31) days[day - 1]++;

                details.Add(new
                {
                    d.Vin,
                    d.CarId,
                    modelCode = mc,
                    modelName = models.GetValueOrDefault(mc) ?? "",
                    dealerCode = cv?.DealerCode ?? "",
                    deliveryOutDate = d.DeliveryOutDate,
                    day
                });
            }

            var items = byModel.OrderBy(kv => kv.Key)
                .Select(kv =>
                {
                    var d = kv.Value;
                    return new
                    {
                        modelCode = kv.Key,
                        modelName = models.GetValueOrDefault(kv.Key) ?? "",
                        total = d.Sum(),
                        d01 = d[0], d02 = d[1], d03 = d[2], d04 = d[3], d05 = d[4], d06 = d[5], d07 = d[6], d08 = d[7],
                        d09 = d[8], d10 = d[9], d11 = d[10], d12 = d[11], d13 = d[12], d14 = d[13], d15 = d[14], d16 = d[15],
                        d17 = d[16], d18 = d[17], d19 = d[18], d20 = d[19], d21 = d[20], d22 = d[21], d23 = d[22], d24 = d[23],
                        d25 = d[24], d26 = d[25], d27 = d[26], d28 = d[27], d29 = d[28], d30 = d[29], d31 = d[30]
                    };
                }).ToList();

            return Results.Ok(new { month = mStart.ToString("yyyy-MM"), checkWH = checkWH ?? false, count = items.Count, items, details });
        }).RequireAuthorization();

        // =========================================================================
        // 12. FrmRptBaoCaoCanhBaoXeBanLe — Báo cáo cảnh báo xe bán lẻ (GPS unmap)
        //     (Rpt_WarningDealRetail_ForGPS — Sto_StoTransactionGPS / DLS_Deal)
        // =========================================================================
        app.MapGet("/api/sales/reports/warning-deal-retail", async (
            AppDbContext db, ITenantContext t, ClaimsPrincipal user,
            string? vin, DateTime? unMapDateTimeFrom, DateTime? unMapDateTimeTo, bool? checkWH) =>
        {
            if (unMapDateTimeFrom.HasValue && unMapDateTimeTo.HasValue && unMapDateTimeFrom.Value > unMapDateTimeTo.Value)
                return Results.BadRequest(new { error = "ErrHTC.Rpt_WarningDealRetail_ForGPS", message = "Thời gian tháo thiết bị từ phải <= đến." });

            var scope = await ResolveDealerScopeAsync(user, db, t.OrgId);

            var gq = db.GpsTransactions.Where(g => g.OrgId == t.OrgId && g.RefType == "GPSUNMAPVIN");
            if (!string.IsNullOrWhiteSpace(vin))
            {
                var kw = $"%{LikeEsc(vin.Trim())}%";
                gq = gq.Where(g => (g.VINUnMap != null && EF.Functions.Like(g.VINUnMap, kw, "\\")) || EF.Functions.Like(g.Vin, kw, "\\"));
            }
            if (unMapDateTimeFrom.HasValue)
                gq = gq.Where(g => (g.UnMapDateTime ?? g.MapDateTime) >= unMapDateTimeFrom.Value.Date);
            if (unMapDateTimeTo.HasValue)
            {
                var endTo = unMapDateTimeTo.Value.Date.AddDays(1).AddTicks(-1);
                gq = gq.Where(g => (g.UnMapDateTime ?? g.MapDateTime) <= endTo);
            }

            var txRows = await gq.OrderByDescending(g => g.Id).AsNoTracking().ToListAsync();

            var activeMappedVins = (await db.GpsBalances
                .Where(b => b.OrgId == t.OrgId && b.Vin != null && b.MapStatus == "1")
                .Select(b => b.Vin!)
                .ToListAsync())
                .ToHashSet(StringComparer.OrdinalIgnoreCase);

            var unmappedLatest = txRows
                .Select(x => new { Vin = (x.VINUnMap ?? x.Vin).Trim(), Tx = x })
                .Where(x => !string.IsNullOrWhiteSpace(x.Vin) && !activeMappedVins.Contains(x.Vin))
                .GroupBy(x => x.Vin, StringComparer.OrdinalIgnoreCase)
                .Select(g => new
                {
                    Vin = g.Key,
                    UnMapDateTime = g.Max(z => z.Tx.UnMapDateTime ?? z.Tx.MapDateTime)
                })
                .ToList();

            var targetVins = unmappedLatest.Select(x => x.Vin).Distinct().ToList();
            var cars = targetVins.Count == 0
                ? new Dictionary<string, CarVinMaster>(StringComparer.OrdinalIgnoreCase)
                : (await db.CarVinMasters.Where(c => c.OrgId == t.OrgId && targetVins.Contains(c.VIN)).AsNoTracking().ToListAsync())
                    .GroupBy(c => c.VIN, StringComparer.OrdinalIgnoreCase)
                    .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

            var carIds = cars.Values.Select(c => string.IsNullOrWhiteSpace(c.CarId) ? c.VIN : c.CarId!).Distinct().ToList();
            var dealDtls = carIds.Count == 0
                ? new List<DealerDealDetail>()
                : await db.DealerDealDetails.Where(dd => dd.OrgId == t.OrgId && dd.FlagCurrent == "1" && carIds.Contains(dd.CarId)).AsNoTracking().ToListAsync();
            var dealIds = dealDtls.Select(dd => dd.DealId).Distinct().ToList();
            var deals = dealIds.Count == 0
                ? new Dictionary<long, DealerDeal>()
                : (await db.DealerDeals.Where(d => d.OrgId == t.OrgId && dealIds.Contains(d.Id) && d.FlagInitDeal == "0" && d.DealerCodeBuyer == null).AsNoTracking().ToListAsync())
                    .ToDictionary(d => d.Id, d => d);

            var dlrRecMap = targetVins.Count == 0
                ? new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase)
                : (await (from tc in db.TranspDlvConfirmCars.Where(x => x.OrgId == t.OrgId && targetVins.Contains(x.VIN))
                          join tm in db.TranspDlvConfirms.Where(x => x.OrgId == t.OrgId
                              && (x.FDlvMnStatus == "A" || x.FDlvMnStatus == "F")
                              && (x.TDlvMnStatus == "A" || x.TDlvMnStatus == "F")
                              && (x.TranspReqType == null || (x.TranspReqType != "STORAGEREARRANGE" && x.TranspReqType != "CARRETRIEVE" && x.TranspReqType != "STORAGEREARRCB"))
                              && x.DlvEndDate != null)
                              on tc.TranspDlvConfirmId equals tm.Id
                          select new { tc.VIN, DlvEndDate = tm.DlvEndDate!.Value }).ToListAsync())
                    .GroupBy(x => x.VIN, StringComparer.OrdinalIgnoreCase)
                    .ToDictionary(g => g.Key, g => g.Max(z => z.DlvEndDate), StringComparer.OrdinalIgnoreCase);

            var specs = (await db.CarSpecs.Where(s => s.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(s => s.SpecCode, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First().SpecDesc ?? "", StringComparer.OrdinalIgnoreCase);
            var models = (await db.CarModelStds.Where(m => m.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(m => m.ModelCode, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First().ModelName ?? "", StringComparer.OrdinalIgnoreCase);
            var colors = (await db.MstCarColors.Where(c => c.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(c => $"{c.ModelCode}|{c.ColorCode}", StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

            var today = DateTime.Today;
            var items = new List<object>();
            var stt = 0;
            foreach (var u in unmappedLatest)
            {
                cars.TryGetValue(u.Vin, out var cv);
                var cid = cv != null && !string.IsNullOrWhiteSpace(cv.CarId) ? cv.CarId! : u.Vin;
                var dd = dealDtls.FirstOrDefault(x => string.Equals(x.CarId, cid, StringComparison.OrdinalIgnoreCase));
                DealerDeal? deal = (dd != null && deals.TryGetValue(dd.DealId, out var dHdr)) ? dHdr : null;
                var dlrCode = deal?.DealerCode ?? cv?.DealerCode ?? "";
                if (string.IsNullOrWhiteSpace(dlrCode))
                    continue;
                if (scope != null && !string.Equals(dlrCode, scope, StringComparison.OrdinalIgnoreCase))
                    continue;

                var delivDateRef = dd?.DeliveryDate ?? today;
                if ((delivDateRef - u.UnMapDateTime).TotalHours <= 24)
                    continue;
                if (dlrRecMap.TryGetValue(u.Vin, out var recDt) && u.UnMapDateTime < recDt.Date)
                    continue;

                var mc = cv?.ModelCode ?? "";
                var sc = cv?.ActualSpec ?? cv?.SpecCode ?? "";
                var cc = cv?.ColorCode ?? "";
                colors.TryGetValue($"{mc}|{cc}", out var cl);

                stt++;
                items.Add(new
                {
                    index = stt,
                    md_dealercode = dlrCode,
                    carId = cid,
                    modelCode = mc,
                    modelName = models.GetValueOrDefault(mc) ?? "",
                    specDescription = specs.GetValueOrDefault(sc) ?? "",
                    colorCode = cc,
                    colorExtName = cl?.ColorExtName ?? "",
                    colorExtNameVn = cl?.ColorExtNameVN ?? "",
                    vin = u.Vin,
                    deliveryDate = dd?.DeliveryDate,
                    unMapDateTime = u.UnMapDateTime
                });
            }

            return Results.Ok(new { checkWH = checkWH ?? false, count = items.Count, items });
        }).RequireAuthorization();

        return app;
    }

    private sealed class RetailContractCalcRow
    {
        public string DlrContractNo { get; set; } = "";
        public string DealerCode { get; set; } = "";
        public string DealerName { get; set; } = "";
        public string AreaNameDealer { get; set; } = "";
        public string HTCStaffInCharge { get; set; } = "";
        public string ModelCode { get; set; } = "";
        public string SpecCode { get; set; } = "";
        public string SpecDescription { get; set; } = "";
        public string ColorCode { get; set; } = "";
        public string ColorExtCode { get; set; } = "";
        public string ColorExtNameVn { get; set; } = "";
        public string SMName { get; set; } = "";
        public string CustomerName { get; set; } = "";
        public string CustomerAddress { get; set; } = "";
        public string BankName { get; set; } = "";
        public string SalesTypeNameVN { get; set; } = "";
        public string ProvinceName { get; set; } = "";
        public string DistrictName { get; set; } = "";
        public decimal UnitPrice { get; set; }
        public DateTime CreatedDate { get; set; }
        public int TonDauChuaGiao { get; set; }
        public int PhatSinhTrongKy { get; set; }
        public int GiaoXeTrongKy { get; set; }
        public int SoLuongHuy { get; set; }
        public int SoLuongHuyPS { get; set; }
        public int SoLuongHuyRC { get; set; }
        public int TonCuoiChuaGiao { get; set; }
    }

    private sealed class RevenueRow
    {
        public string DealerCode { get; set; } = "";
        public string DealerName { get; set; } = "";
        public string CompanyName { get; set; } = "";
        public string ModelCode { get; set; } = "";
        public string ActualSpec { get; set; } = "";
        public string SpecDesc { get; set; } = "";
        public string AssemblyStatus { get; set; } = "";
        public int Month { get; set; }
        public decimal Revenue { get; set; }
    }
}

public record SalesCancelBankMDHtcApproveDto(List<string>? CancelBankMDNos, string? RemarkDlr = null);
public record SalesCancelBankMDHtcRejectDto(string? RemarkDlr = null);

public record SalesCarDriverTestDealerSaveDto(
    string? Action,
    string? DrvTestPlateNo,
    string? DealerCode = null,
    string? ModelCode = null,
    string? SpecCode = null,
    string? ColorCode = null,
    string? DrvTestVIN = null,
    string? DrvTestEngineNo = null,
    string? CarDrvTestGPS = null,
    string? Price = null,
    string? AmountSupport1 = null,
    DateTime? DateSupport1 = null,
    string? AmountSupport2 = null,
    DateTime? DateSupport2 = null,
    string? ClaimNoSupport = null,
    string? FlagActive = null,
    string? Remark = null);

public record SalesPrintRetailContractLineDto(
    string? ModelCode,
    string? SpecCode,
    string? ColorCode,
    string? ProductionYear = null,
    string? OriginCar = null,
    decimal? UnitPrice = null);

public record SalesPrintRetailContractUpdateDto(
    string? ContractFNo,
    string? Note = null,
    string? Promotion = null,
    string? TimePayment = null,
    string? MethodPayment = null,
    string? TimeAndAddressDelivery = null,
    string? TimeOwnerTransfer = null,
    string? RightAndResponsibilityPartySeller = null,
    string? RightAndResponsibilityPartyBuyer = null,
    string? Warrantly = null,
    string? OtherTerms = null,
    string? Remark = null,
    string? DlrDirectorName = null,
    string? DlrPosition = null,
    string? DlrNote = null,
    string? CusAccountBank = null,
    List<SalesPrintRetailContractLineDto>? Lines = null);

internal static class SalesScopeHelper
{
    private static bool IsAdmin(ClaimsPrincipal user) =>
        user.IsInRole("admin")
        || string.Equals(user.FindFirst("role")?.Value, "admin", StringComparison.OrdinalIgnoreCase);

    private static async Task<(string? DealerCode, string? FlagDirect, bool IsSysAdmin)> GetUserContextAsync(
        ClaimsPrincipal user, AppDbContext db, Guid orgId)
    {
        if (IsAdmin(user)) return (null, "1", true);
        var fd = user.FindFirst("flag_direct")?.Value ?? user.FindFirst("FlagDirect")?.Value;
        var dc = user.FindFirst("dealer_code")?.Value ?? user.FindFirst("DealerCode")?.Value;
        var sub = (user.FindFirst("sub")?.Value ?? user.Identity?.Name ?? "").Trim();
        if (sub.Length > 0)
        {
            var su = await db.SysUsers.AsNoTracking()
                .FirstOrDefaultAsync(u => u.OrgId == orgId && u.FlagActive == "1" && u.UserCode.ToUpper() == sub.ToUpperInvariant());
            if (su != null)
            {
                if (su.FlagSysAdmin == "1") return (null, "1", true);
                if (string.IsNullOrWhiteSpace(dc) && !string.IsNullOrWhiteSpace(su.DealerCode))
                    dc = su.DealerCode;
            }
        }
        var normDc = string.IsNullOrWhiteSpace(dc) ? null : dc.Trim().ToUpperInvariant();
        if (normDc != null && fd == null)
        {
            var dlr = await db.Dealers.AsNoTracking()
                .FirstOrDefaultAsync(d => d.OrgId == orgId && d.DealerCode.ToUpper() == normDc);
            if (dlr != null) fd = dlr.FlagDirect;
        }
        return (normDc, fd, false);
    }

    public static async Task<string?> ResolveDealerScopeAsync(ClaimsPrincipal user, AppDbContext db, Guid orgId)
    {
        var (dc, fd, isSysAdmin) = await GetUserContextAsync(user, db, orgId);
        if (isSysAdmin) return null;
        if (fd == "1" || string.Equals(dc, "HTC", StringComparison.OrdinalIgnoreCase))
            return null;
        return dc;
    }

    public static async Task<IResult?> CheckDealerAccessAsync(
        ClaimsPrincipal user, AppDbContext db, Guid orgId, string? targetDealerCode)
    {
        var scope = await ResolveDealerScopeAsync(user, db, orgId);
        if (scope == null) return null;
        var target = (targetDealerCode ?? "").Trim().ToUpperInvariant();
        if (!string.Equals(scope, target, StringComparison.Ordinal))
            return Results.Json(new
            {
                error = "ErrHTC.CommonAppData_MstDealerCannotAccess",
                message = $"Tài khoản đại lý '{scope}' không có quyền thao tác dữ liệu của đại lý '{target}'."
            }, statusCode: 403);
        return null;
    }

    public static async Task<IResult?> CheckHTCDirectAsync(ClaimsPrincipal user, AppDbContext db, Guid orgId)
    {
        var (dc, fd, isSysAdmin) = await GetUserContextAsync(user, db, orgId);
        if (isSysAdmin) return null;
        var role = user.FindFirst("role")?.Value ?? "";
        if (fd == "0" || string.Equals(role, "dealer", StringComparison.OrdinalIgnoreCase)
            || (dc != null && !string.Equals(dc, "HTC", StringComparison.OrdinalIgnoreCase) && fd != "1"))
        {
            return Results.Json(new
            {
                error = "ErrHTC.CommonAppData_MstDealerInvalidFlagDirect",
                message = $"Tài khoản '{dc ?? role}' không có quyền thực hiện nghiệp vụ HTC trực tiếp."
            }, statusCode: 403);
        }
        return null;
    }

    public static async Task<(IResult? Denied, string? EffectiveDealer)> ScopeDealerFilterAsync(
        ClaimsPrincipal user, AppDbContext db, Guid orgId, string? requestedDealerCode)
    {
        var scope = await ResolveDealerScopeAsync(user, db, orgId);
        var req = string.IsNullOrWhiteSpace(requestedDealerCode) ? null : requestedDealerCode.Trim().ToUpperInvariant();
        if (scope != null && req != null && !string.Equals(scope, req, StringComparison.Ordinal))
        {
            return (Results.Json(new
            {
                error = "ErrHTC.CommonAppData_MstDealerCannotAccess",
                message = $"Tài khoản đại lý '{scope}' không có quyền xem dữ liệu của đại lý '{req}'."
            }, statusCode: 403), scope);
        }
        return (null, scope ?? req);
    }
}

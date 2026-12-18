using System.Data;
using System.Data.Common;
using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using MiniHTC.Data;
using MiniHTC.Models;

namespace MiniHTC.Modules.Sales;

public static class SalesModuleWave2Endpoints
{
    private static readonly SemaphoreSlim Wave2SchemaLock = new(1, 1);
    private static readonly HashSet<string> Wave2EnsuredConnections = new(StringComparer.Ordinal);

    private static string LikeEsc(string s) => s.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_");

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

    public static WebApplication MapSalesModuleWave2Endpoints(this WebApplication app)
    {
        // =========================================================================
        // 1. FrmAdjustQuota — Điều chỉnh hạn mức Quota (Mng_Quota / Mng_QuotaHis)
        // =========================================================================
        app.MapGet("/api/sales/adjust-quota", async (
            AppDbContext db, ITenantContext t, ClaimsPrincipal user, string? dealerCode, string? specCode, string? q) =>
        {
            var (scopeDenied, dcFilter) = await SalesScopeHelper.ScopeDealerFilterAsync(user, db, t.OrgId, dealerCode);
            if (scopeDenied != null) return scopeDenied;

            var qy = db.MngQuotas.Where(x => x.OrgId == t.OrgId);
            if (dcFilter != null)
            {
                qy = qy.Where(x => x.DealerCode == dcFilter);
            }
            if (!string.IsNullOrWhiteSpace(specCode))
            {
                var sc = specCode.Trim().ToUpperInvariant();
                qy = qy.Where(x => x.SpecCode == sc);
            }
            if (!string.IsNullOrWhiteSpace(q))
            {
                var kw = $"%{LikeEsc(q.Trim())}%";
                qy = qy.Where(x => EF.Functions.Like(x.DealerCode, kw, "\\") || EF.Functions.Like(x.SpecCode, kw, "\\"));
            }
            var rows = await qy.OrderBy(x => x.DealerCode).ThenBy(x => x.SpecCode).Take(500).AsNoTracking().ToListAsync();

            var dealers = await db.Dealers.Where(d => d.OrgId == t.OrgId).ToDictionaryAsync(d => d.DealerCode, d => d.DealerName);
            var specs = await db.CarSpecs.Where(s => s.OrgId == t.OrgId).ToDictionaryAsync(s => s.SpecCode, s => s);
            var hq = db.MngQuotaHiss.Where(h => h.OrgId == t.OrgId);
            if (dcFilter != null) hq = hq.Where(h => h.DealerCode == dcFilter);
            var history = await hq
                .OrderByDescending(h => h.Id).Take(200)
                .Select(h => new
                {
                    h.VesionCode, h.DealerCode, h.SpecCode, h.QtyQuota, h.FlagActive,
                    h.FunctionName, h.UpdateDTime, h.UpdateBy, h.LogLUDateTime, h.LogLUBy
                }).ToListAsync();

            var items = rows.Select((x, i) =>
            {
                specs.TryGetValue(x.SpecCode, out var sp);
                return new
                {
                    index = i + 1,
                    x.DealerCode,
                    dealerName = dealers.GetValueOrDefault(x.DealerCode) ?? "",
                    x.SpecCode,
                    modelCode = sp?.ModelCode ?? "",
                    specDesc = sp?.SpecDesc ?? "",
                    x.QtyQuota,
                    x.FlagActive,
                    x.UpdateDTime,
                    x.UpdateBy,
                    x.LogLUDateTime,
                    x.LogLUBy
                };
            }).ToList();

            return Results.Ok(new { count = items.Count, items, history });
        }).RequireAuthorization();

        app.MapPost("/api/sales/adjust-quota", async (
            SalesAdjustQuotaDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            var htcDenied = await SalesScopeHelper.CheckHTCDirectAsync(user, db, t.OrgId);
            if (htcDenied != null) return htcDenied;

            var dealerCode = (dto.DealerCode ?? "").Trim().ToUpperInvariant();
            var specCode = (dto.SpecCode ?? "").Trim().ToUpperInvariant();
            var maThucHien = (dto.MaThucHien ?? "").Trim();

            if (string.IsNullOrEmpty(dealerCode) || string.IsNullOrEmpty(specCode))
                return Results.BadRequest(new { error = "ErrHTC.Mng_Quota_UpdMulti_Input_InvalidValue", message = "Cần nhập Mã đại lý và Mã spec." });

            if (!dto.QtyQuota.HasValue && !dto.DeltaQty.HasValue)
                return Results.BadRequest(new { error = "ErrHTC.Mng_Quota_UpdMulti_Input_InvalidValue", message = "Cần nhập Số lượng điều chỉnh." });

            var row = await db.MngQuotas.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DealerCode == dealerCode && x.SpecCode == specCode);
            if (row == null)
                return Results.NotFound(new { error = "ErrHTC.Mng_Quota_CheckDB_QuotaNotFound", message = $"Không tìm thấy hạn mức cho {dealerCode}/{specCode}." });

            var nextQty = dto.QtyQuota ?? (row.QtyQuota + (dto.DeltaQty ?? 0m));
            if (nextQty < 0m)
                return Results.BadRequest(new { error = "ErrHTC.Mng_Quota_UpdMulti_Input_InvalidValue", message = "Số lượng hạn mức sau điều chỉnh phải >= 0." });

            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var now = DateTime.Now;
            var version = now.ToString("yyyy-MM-dd HH:mm:ss");

            return await RunInTxAsync(db, async () =>
            {
                // Theo Mng_Quota_UpdMultiX_New20230306: ép FlagActive = "1" khi cập nhật và ghi snapshot vào Mng_QuotaHis
                row.QtyQuota = nextQty;
                row.FlagActive = "1";
                row.UpdateDTime = now;
                row.UpdateBy = string.IsNullOrEmpty(maThucHien) ? who : $"{who} ({maThucHien})";
                row.LogLUDateTime = now;
                row.LogLUBy = who;

                db.MngQuotaHiss.Add(new MngQuotaHis
                {
                    OrgId = t.OrgId,
                    VesionCode = version,
                    DealerCode = dealerCode,
                    SpecCode = specCode,
                    QtyQuota = row.QtyQuota,
                    FlagActive = row.FlagActive,
                    FunctionName = "Mng_Quota_UpdMultiX",
                    UpdateDTime = row.UpdateDTime,
                    UpdateBy = row.UpdateBy,
                    LogLUDateTime = now,
                    LogLUBy = who
                });

                await db.SaveChangesAsync();
                return Results.Ok(new
                {
                    row.DealerCode,
                    row.SpecCode,
                    row.QtyQuota,
                    row.FlagActive,
                    version,
                    maThucHien,
                    row.UpdateDTime,
                    row.UpdateBy
                });
            });
        }).RequireAuthorization();

        // =========================================================================
        // 2. FrmCustomerBase — Quản lý nguồn khách hàng (Mst_CustomerBase)
        // =========================================================================
        app.MapGet("/api/sales/customer-bases", async (
            AppDbContext db, ITenantContext t, string? customerBaseCode, string? q, string? flagActive) =>
        {
            await EnsureSalesWave2TablesAsync(db, t.OrgId);
            var conn = db.Database.GetDbConnection();
            if (conn.State != ConnectionState.Open) await conn.OpenAsync();
            var pg = db.Database.IsNpgsql();

            var codeFilter = string.IsNullOrWhiteSpace(customerBaseCode) ? null : customerBaseCode.Trim().ToUpperInvariant();
            var qFilter = string.IsNullOrWhiteSpace(q) ? null : q.Trim().ToLowerInvariant();
            var activeFilter = string.IsNullOrWhiteSpace(flagActive) ? null : flagActive.Trim();

            var rows = new List<Dictionary<string, object?>>();
            using var cmd = conn.CreateCommand();
            var sql = "SELECT \"CustomerBaseCode\", \"CustomerBaseName\", \"FlagActive\", COALESCE(\"LogLUDateTime\", \"LogLUDate\"), \"LogLUBy\" FROM \"MstCustomerBases\" WHERE \"OrgId\" = @org";
            AddParam(cmd, "@org", pg ? t.OrgId : t.OrgId.ToString());
            if (codeFilter != null)
            {
                sql += " AND UPPER(\"CustomerBaseCode\") = @codeF";
                AddParam(cmd, "@codeF", codeFilter);
            }
            if (activeFilter != null)
            {
                sql += " AND \"FlagActive\" = @actF";
                AddParam(cmd, "@actF", activeFilter);
            }
            if (qFilter != null)
            {
                sql += " AND (LOWER(\"CustomerBaseCode\") LIKE @kw ESCAPE '\\' OR LOWER(\"CustomerBaseName\") LIKE @kw ESCAPE '\\')";
                AddParam(cmd, "@kw", $"%{LikeEsc(qFilter)}%");
            }
            sql += " ORDER BY \"CustomerBaseCode\" ASC LIMIT 500";
            cmd.CommandText = sql;
            using var rdr = await cmd.ExecuteReaderAsync();
            var idx = 0;
            while (await rdr.ReadAsync())
            {
                var code = rdr.IsDBNull(0) ? "" : rdr.GetString(0);
                var name = rdr.IsDBNull(1) ? "" : rdr.GetString(1);
                var active = rdr.IsDBNull(2) ? "1" : rdr.GetString(2);
                var luDate = rdr.IsDBNull(3) ? null : rdr.GetValue(3)?.ToString();
                var luBy = rdr.IsDBNull(4) ? null : rdr.GetValue(4)?.ToString();

                rows.Add(new Dictionary<string, object?>
                {
                    ["index"] = ++idx,
                    ["customerBaseCode"] = code,
                    ["customerBaseName"] = name,
                    ["flagActive"] = active,
                    ["logLUDateTime"] = luDate,
                    ["logLUDate"] = luDate,
                    ["logLUBy"] = luBy
                });
            }

            return Results.Ok(new { count = rows.Count, items = rows });
        }).RequireAuthorization();

        app.MapPost("/api/sales/customer-bases", async (
            SalesCustomerBaseDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            var code = (dto.CustomerBaseCode ?? "").Trim().ToUpperInvariant();
            var name = (dto.CustomerBaseName ?? "").Trim();
            if (string.IsNullOrEmpty(code) || string.IsNullOrEmpty(name))
                return Results.BadRequest(new { error = "ErrHTC.CommonAppData_BizCheckUKKeyBeNull", message = "Cần nhập Mã nguồn khách hàng và Tên nguồn khách hàng." });

            await EnsureSalesWave2TablesAsync(db, t.OrgId);
            var conn = db.Database.GetDbConnection();
            if (conn.State != ConnectionState.Open) await conn.OpenAsync();
            var pg = db.Database.IsNpgsql();
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var now = DateTime.Now;

            using var chk = conn.CreateCommand();
            chk.CommandText = "SELECT \"FlagActive\" FROM \"MstCustomerBases\" WHERE \"OrgId\" = @org AND \"CustomerBaseCode\" = @code LIMIT 1";
            AddParam(chk, "@org", pg ? t.OrgId : t.OrgId.ToString());
            AddParam(chk, "@code", code);
            var existingFlagObj = await chk.ExecuteScalarAsync();
            var exists = existingFlagObj != null && existingFlagObj != DBNull.Value;

            if (exists && dto.CreateOnly == true)
                return Results.Conflict(new { error = "ErrHTC.CommonAppData_BizCheckUKKeyNotUnique", message = $"Mã nguồn khách hàng '{code}' đã tồn tại." });

            // Partial update anti-wipe: giữ nguyên FlagActive hiện hữu nếu không truyền vào khi cập nhật
            var flagActive = !string.IsNullOrWhiteSpace(dto.FlagActive)
                ? (dto.FlagActive.Trim() == "0" ? "0" : "1")
                : (exists ? (existingFlagObj?.ToString() == "0" ? "0" : "1") : "1");

            using var cmd = conn.CreateCommand();
            if (exists)
            {
                cmd.CommandText = "UPDATE \"MstCustomerBases\" SET \"CustomerBaseName\" = @name, \"FlagActive\" = @active, \"LogLUDateTime\" = @luDate, \"LogLUDate\" = @luDate, \"LogLUBy\" = @luBy WHERE \"OrgId\" = @org AND \"CustomerBaseCode\" = @code";
            }
            else
            {
                cmd.CommandText = "INSERT INTO \"MstCustomerBases\" (\"OrgId\", \"CustomerBaseCode\", \"CustomerBaseName\", \"FlagActive\", \"LogLUDateTime\", \"LogLUDate\", \"LogLUBy\") VALUES (@org, @code, @name, @active, @luDate, @luDate, @luBy)";
            }
            AddParam(cmd, "@org", pg ? t.OrgId : t.OrgId.ToString());
            AddParam(cmd, "@code", code);
            AddParam(cmd, "@name", name);
            AddParam(cmd, "@active", flagActive);
            AddParam(cmd, "@luDate", pg ? now : now.ToString("yyyy-MM-dd HH:mm:ss"));
            AddParam(cmd, "@luBy", who);
            await cmd.ExecuteNonQueryAsync();

            return Results.Ok(new { customerBaseCode = code, customerBaseName = name, flagActive, logLUDateTime = now, logLUDate = now, logLUBy = who });
        }).RequireAuthorization();

        // =========================================================================
        // 3. FrmDMS40_CT_DealerContractHTC — Tạo hợp đồng điều chỉnh (DMS40)
        //    Port 1:1 DMS40_CT_DealerContract_SaveAdjust_New20181115 / SaveAdjustX_New20190523
        // =========================================================================
        app.MapGet("/api/sales/dms40-dealer-contracts/eligible-parents", async (
            AppDbContext db, ITenantContext t, ClaimsPrincipal user, string? dealerCode, string? q) =>
        {
            var (scopeDenied, dcFilter) = await SalesScopeHelper.ScopeDealerFilterAsync(user, db, t.OrgId, dealerCode);
            if (scopeDenied != null) return scopeDenied;

            var qy = db.DmsDealerContracts.Where(c => c.OrgId == t.OrgId
                && c.DlrSignStatus == "A" && c.HTCSignStatus == "A2" && c.DlrCtrStatus == "S");
            if (dcFilter != null)
            {
                qy = qy.Where(c => c.DealerCode == dcFilter);
            }
            if (!string.IsNullOrWhiteSpace(q))
            {
                var kw = $"%{LikeEsc(q.Trim())}%";
                qy = qy.Where(c => EF.Functions.Like(c.DlrCtrNo, kw, "\\") || EF.Functions.Like(c.DealerCode, kw, "\\"));
            }
            var items = await qy.OrderByDescending(c => c.Id).Take(200)
                .Select(c => new
                {
                    c.DlrCtrNo, c.DealerCode, c.DCPType, c.ContractDate, c.BankCodeMD,
                    c.DlrSignStatus, c.HTCSignStatus, c.DlrCtrStatus, c.FlagDlrCtrAdjust,
                    c.TotalAmount, c.CreateDTime
                }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();

        app.MapGet("/api/sales/dms40-dealer-contracts/generate-adjust-no", async (
            AppDbContext db, ITenantContext t, string parentNo) =>
        {
            var pNo = (parentNo ?? "").Trim().ToUpperInvariant();
            if (string.IsNullOrEmpty(pNo))
                return Results.BadRequest(new { error = "ErrHTC.DMS40_CT_DealerContract_SaveAdjustX_InvalidValue", message = "Cần số hợp đồng gốc." });

            var seq = await db.DmsDealerContracts.CountAsync(x => x.OrgId == t.OrgId && x.DlrCtrNoParent == pNo) + 1;
            var candidate = $"{pNo}/DC.{seq:00}";
            while (await db.DmsDealerContracts.AnyAsync(x => x.OrgId == t.OrgId && x.DlrCtrNo == candidate))
            {
                seq++;
                candidate = $"{pNo}/DC.{seq:00}";
            }
            return Results.Ok(new { dlrCtrNo = candidate, dlrCtrNoParent = pNo });
        }).RequireAuthorization();

        app.MapPost("/api/sales/dms40-dealer-contracts/save-adjust", async (
            SalesDms40ContractSaveAdjustDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            var isDelete = (dto.FlagIsDelete ?? "0").Trim() == "1";
            var no = (dto.DlrCtrNo ?? "").Trim().ToUpperInvariant();
            var parentNo = (dto.DlrCtrNoParent ?? "").Trim().ToUpperInvariant();
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var now = DateTime.Now;

            var existing = string.IsNullOrEmpty(no) ? null :
                await db.DmsDealerContracts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DlrCtrNo == no);

            if (isDelete)
            {
                if (existing == null)
                    return Results.Ok(new { dlrCtrNo = no, deleted = 0 });

                var denied = await SalesScopeHelper.CheckDealerAccessAsync(user, db, t.OrgId, existing.DealerCode);
                if (denied != null) return denied;

                // Nguồn SaveAdjustX: đòi đủ cả 3 trạng thái P / P / NS
                if (existing.DlrSignStatus != "P" || existing.HTCSignStatus != "P" || existing.DlrCtrStatus != "NS")
                    return Results.BadRequest(new { error = "ErrHTC.DMS40_CT_DealerContract_SaveAdjustX_InvalidDlrSignStatus", message = "Trạng thái hợp đồng điều chỉnh không cho phép xóa (đòi P / P / NS)." });

                return await RunInTxAsync(db, async () =>
                {
                    var deadLines = await db.DmsDealerContractDtls.Where(l => l.OrgId == t.OrgId && l.DlrCtrNo == existing.DlrCtrNo).ToListAsync();
                    db.DmsDealerContractDtls.RemoveRange(deadLines);
                    db.DmsDealerContracts.Remove(existing);
                    await db.SaveChangesAsync();
                    return Results.Ok(new { dlrCtrNo = existing.DlrCtrNo, deleted = 1, lines = deadLines.Count });
                });
            }

            if (existing != null && (existing.DlrSignStatus != "P" || existing.HTCSignStatus != "P" || existing.DlrCtrStatus != "NS"))
                return Results.BadRequest(new { error = "ErrHTC.DMS40_CT_DealerContract_SaveAdjustX_InvalidDlrSignStatus", message = $"Hợp đồng '{no}' không ở trạng thái chờ ký (P / P / NS)." });

            if (string.IsNullOrEmpty(parentNo))
                return Results.BadRequest(new { error = "ErrHTC.DMS40_CT_DealerContract_SaveAdjustX_InvalidValue", message = "Chưa chọn số hợp đồng gốc." });

            var parent = await db.DmsDealerContracts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DlrCtrNo == parentNo);
            if (parent == null)
                return Results.BadRequest(new { error = "ErrHTC.DMS40_CT_DealerContract_CheckDB_CT_DealerContractNotFound", message = $"Không tìm thấy hợp đồng gốc '{parentNo}'." });
            var deniedParent = await SalesScopeHelper.CheckDealerAccessAsync(user, db, t.OrgId, parent.DealerCode);
            if (deniedParent != null) return deniedParent;
            if (parent.DlrSignStatus != "A" || parent.HTCSignStatus != "A2" || parent.DlrCtrStatus != "S")
                return Results.BadRequest(new { error = "ErrHTC.DMS40_CT_DealerContract_CheckDB_StatusNotMatched", message = $"Hợp đồng gốc '{parentNo}' phải đã ký đủ (A / A2 / S)." });

            // Check biên bản hủy chưa hủy
            var checkCancelMinute = await db.DmsCancelMinutesSet
                .FirstOrDefaultAsync(m => m.OrgId == t.OrgId && m.DlrCtrNo == parentNo && m.CancelMinutesStatus != "C");
            if (checkCancelMinute != null)
                return Results.BadRequest(new { error = "ErrHTC.DMS40_CT_DealerContract_SaveAdjustX_ExistCancelMinutesNoNotCancel", message = $"Hợp đồng '{parentNo}' đã có biên bản hủy '{checkCancelMinute.CancelMinutesNo}' chưa hủy." });

            // Check hợp đồng điều chỉnh đang tồn tại khác
            var existAdjust = await db.DmsDealerContracts
                .FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DlrCtrNoParent == parentNo && x.FlagDlrCtrAdjust == "1" && x.DlrCtrStatus != "C" && x.DlrCtrNo != no);
            if (existAdjust != null)
                return Results.BadRequest(new { error = "ErrHTC.DMS40_CT_DealerContract_SaveAdjustX_ExistCT_DealerContractAdjustNoNotCancel", message = $"Hợp đồng gốc '{parentNo}' đã có hợp đồng điều chỉnh '{existAdjust.DlrCtrNo}' chưa hủy." });

            var linesIn = dto.Lines ?? new List<SalesDms40ContractLineDto>();
            if (linesIn.Count == 0)
                return Results.BadRequest(new { error = "ErrHTC.DMS40_CT_DealerContract_SaveAdjustX_Input_DMS40_CT_DealerContractDetailTblNotFound", message = "Lưới danh sách xe trống!" });

            if (string.IsNullOrEmpty(no))
            {
                var seq = await db.DmsDealerContracts.CountAsync(x => x.OrgId == t.OrgId && x.DlrCtrNoParent == parentNo) + 1;
                no = $"{parentNo}/DC.{seq:00}";
            }

            string? pmTermNo = null;
            PaymentTerm? pmTerm = null;
            string? firstSoType = null;
            var seenCarIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var built = new List<DmsDealerContractDtl>();

            foreach (var l in linesIn)
            {
                if (string.IsNullOrWhiteSpace(l.CarId))
                    return Results.BadRequest(new { error = "ErrHTC.DMS40_CT_DealerContract_SaveAdjustX_Input_DMS40_CT_DealerContractDetailTblInvalid", message = "Dòng xe thiếu CarId." });
                if (string.IsNullOrWhiteSpace(l.OriginNo))
                    return Results.BadRequest(new { error = "ErrHTC.DMS40_CT_DealerContract_SaveAdjustX_InvalidValue", message = "Chưa nhập xuất xứ!" });
                if ((l.ProductionYear ?? 0) <= 0)
                    return Results.BadRequest(new { error = "ErrHTC.DMS40_CT_DealerContract_SaveAdjustX_InvalidValue", message = "Năm sản xuất phải > 0." });
                if ((l.Remark ?? "").Length > 400)
                    return Results.BadRequest(new { error = "ErrHTC.DMS40_CT_DealerContract_SaveAdjustX_InvalidValue", message = "Ghi chú không được vượt quá 400 ký tự." });

                var carId = l.CarId.Trim().ToUpperInvariant();
                if (!seenCarIds.Add(carId))
                    return Results.BadRequest(new { error = "ErrHTC.DMS40_CT_DealerContract_SaveAdjustX_Input_DMS40_CT_DealerContractDetailTblInvalid", message = $"Trùng CarId '{carId}' trong chi tiết hợp đồng." });

                var car = await db.CarVinMasters.FirstOrDefaultAsync(v => v.OrgId == t.OrgId && (v.VIN == carId || v.CarId == carId));
                if (car == null)
                    return Results.BadRequest(new { error = "ErrHTC.CommonAppData_CarCarIdNotFound", message = $"Không tìm thấy xe '{carId}'." });

                var soLine = await db.SalesOrderLines.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && (x.CarId == carId || x.CarId == car.VIN));
                if (soLine == null)
                    return Results.BadRequest(new { error = "ErrHTC.CommonAppData_OrdSOCodeNotFound", message = $"Xe '{carId}' chưa gắn vào Ord_SalesOrderDetail." });

                var soHead = await db.SalesOrders.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == soLine.SalesOrderId);
                var soType = soHead?.OrderType ?? "";
                if (firstSoType == null) firstSoType = soType;
                else if (!string.Equals(firstSoType, soType, StringComparison.OrdinalIgnoreCase))
                    return Results.BadRequest(new { error = "ErrHTC.DMS40_CT_DealerContract_SaveAdjustX_InvalidOneSOType", message = $"Xe '{carId}' thuộc loại đơn hàng '{soType}', khác loại '{firstSoType}'." });

                var eff = soLine.ApprovedDate ?? now;
                var terms = await db.PaymentTerms.Where(x => x.OrgId == t.OrgId && x.FlagActive == "1"
                    && x.SpecCode == car.SpecCode
                    && x.EffectiveDateFrom <= eff && x.EffectiveDateTo >= eff).AsNoTracking().ToListAsync();
                if (terms.Count == 0 && !string.IsNullOrWhiteSpace(car.ModelCode))
                {
                    terms = await db.PaymentTerms.Where(x => x.OrgId == t.OrgId && x.FlagActive == "1"
                        && x.ModelCode == car.ModelCode
                        && x.EffectiveDateFrom <= eff && x.EffectiveDateTo >= eff).AsNoTracking().ToListAsync();
                }
                if (terms.Count != 1)
                    return Results.BadRequest(new { error = "ErrHTC.DMS40_CT_DealerContract_SaveAdjustX_Input_InvalidPaymentTerm", message = $"Xe '{carId}' tìm thấy {terms.Count} điều khoản thanh toán hiệu lực (đòi đúng 1)." });

                var term = terms[0];
                if (pmTermNo == null) { pmTermNo = term.PMTermNo; pmTerm = term; }
                else if (pmTermNo != term.PMTermNo)
                    return Results.BadRequest(new { error = "ErrHTC.DMS40_CT_DealerContract_SaveAdjustX_Input_PaymentTermNotMatch", message = $"Điều khoản thanh toán '{term.PMTermNo}' không khớp '{pmTermNo}'." });

                built.Add(new DmsDealerContractDtl
                {
                    OrgId = t.OrgId,
                    DlrCtrNo = no,
                    CarId = carId,
                    OriginNo = l.OriginNo.Trim(),
                    ProductionYear = l.ProductionYear ?? now.Year,
                    UnitPrice = l.UnitPrice ?? car.UnitPriceActual ?? 0m,
                    ApprovedDate = soLine.ApprovedDate ?? now.Date,
                    DlrCtrStatusDtl = "NS",
                    FlagDepositPmt = pmTerm?.FlagDepositPmt ?? "0",
                    Remark = (l.Remark ?? "").Trim(),
                    LogLUDateTime = now,
                    LogLUBy = who
                });
            }

            return await RunInTxAsync(db, async () =>
            {
                var c = existing ?? new DmsDealerContract { OrgId = t.OrgId, DlrCtrNo = no };
                c.DlrCtrNoParent = parent.DlrCtrNo;
                c.DCPType = parent.DCPType;
                c.DealerCode = parent.DealerCode;
                c.BankCodeMD = parent.BankCodeMD;
                c.ContractDate = now.Date;
                c.TotalAmount = 0m; // SaveAdjustX khởi tạo TotalAmount = 0.0
                c.CreateDTime ??= now;
                c.CreateBy ??= who;
                c.LUDTime = now;
                c.LUBy = who;
                c.DlrApprDTime = null; c.DlrApprBy = null;
                c.HTCAppr1DTime = null; c.HTCAppr1By = null;
                c.HTCAppr2DTime = null; c.HTCAppr2By = null;
                c.RejectDTime = null; c.RejectBy = null;
                c.CancelDTime = null; c.CancelBy = null;
                c.FlagDlrCtrAdjust = "1";
                c.DlrSignStatus = "P";
                c.HTCSignStatus = "P";
                c.DlrCtrStatus = "NS";
                c.Remark = (dto.Remark ?? "").Trim();
                c.PMTermNo = pmTermNo ?? parent.PMTermNo;
                c.DepositPercent = pmTerm?.DepositPercent ?? parent.DepositPercent;
                c.GuaranteePercent = pmTerm?.GuaranteePercent ?? parent.GuaranteePercent;
                c.GuaranteeDays = pmTerm?.GuaranteeDays ?? parent.GuaranteeDays;
                c.DepositDutyEndDays = pmTerm?.DepositDutyEndDays ?? parent.DepositDutyEndDays;
                c.GuaranteeEndDays = pmTerm?.GuaranteeEndDays ?? parent.GuaranteeEndDays;
                c.LogLUDateTime = now;
                c.LogLUBy = who;
                if (existing == null) db.DmsDealerContracts.Add(c);

                var oldLines = await db.DmsDealerContractDtls.Where(l => l.OrgId == t.OrgId && l.DlrCtrNo == no).ToListAsync();
                if (oldLines.Count > 0) db.DmsDealerContractDtls.RemoveRange(oldLines);
                db.DmsDealerContractDtls.AddRange(built);
                await db.SaveChangesAsync();

                return Results.Ok(new
                {
                    c.DlrCtrNo, c.DlrCtrNoParent, c.DealerCode, c.DCPType, c.BankCodeMD,
                    c.ContractDate, c.FlagDlrCtrAdjust, c.DlrSignStatus, c.HTCSignStatus, c.DlrCtrStatus,
                    lines = built.Count
                });
            });
        }).RequireAuthorization();

        // =========================================================================
        // 4. FrmImportPlanTransport — Lên kế hoạch vận tải (Sto_TranspPlan)
        //    Port 1:1 Sto_TranspPlanCreate_warning_New20181119 & Sto_TranspPlanCreate_New20181119
        // =========================================================================
        app.MapGet("/api/sales/transp-plans/import-list", async (
            AppDbContext db, ITenantContext t, ClaimsPrincipal user, string? flagRealVin, string? modelCode, string? dealerCode) =>
        {
            var (scopeDenied, dcFilter) = await SalesScopeHelper.ScopeDealerFilterAsync(user, db, t.OrgId, dealerCode);
            if (scopeDenied != null) return scopeDenied;

            var q = db.TransportPlans.Where(p => p.OrgId == t.OrgId);
            if (flagRealVin == "1") q = q.Where(p => p.Vin != null && p.Vin != "");
            else if (flagRealVin == "0" || flagRealVin == "2") q = q.Where(p => p.Vin == null || p.Vin == "");
            if (!string.IsNullOrWhiteSpace(modelCode))
            {
                var mc = modelCode.Trim().ToUpperInvariant();
                q = q.Where(p => p.ModelCode == mc);
            }
            if (dcFilter != null)
            {
                q = q.Where(p => p.DealerCode == dcFilter);
            }
            var items = await q.OrderByDescending(p => p.Id).Take(300).Select(p => new
            {
                p.VINPlan,
                p.Vin,
                FlagRealVin = (p.Vin == null || p.Vin == "") ? "0" : "1",
                p.ModelCode,
                p.SpecCode,
                p.ColorCode,
                p.StorageCode,
                p.DealerCode,
                p.CQStartDate,
                p.ExpectedDate,
                p.RefNo,
                p.CarId,
                p.TPStatus,
                p.TransporterStatus,
                p.CreatedDate,
                p.CreatedBy
            }).ToListAsync();

            var storages = await db.Storages.Where(s => s.OrgId == t.OrgId).OrderBy(s => s.StorageCode)
                .Select(s => new { s.StorageCode, s.StorageName }).ToListAsync();

            return Results.Ok(new { count = items.Count, items, storages });
        }).RequireAuthorization();

        app.MapPost("/api/sales/transp-plans/import-warning", async (
            SalesImportTranspPlanDto dto, AppDbContext db, ITenantContext t) =>
        {
            var rows = dto.Rows ?? new List<SalesImportTranspPlanRowDto>();
            if (rows.Count == 0)
                return Results.BadRequest(new { error = "ErrHTC.Sto_TranspPlanCreate_TableBeBlank", message = "Bảng dữ liệu KHVT trống." });

            var carIds = rows.Where(r => !string.IsNullOrWhiteSpace(r.CarId))
                .Select(r => r.CarId!.Trim().ToUpperInvariant()).Distinct().ToList();
            var cars = carIds.Count == 0 ? new List<CarVinMaster>() :
                await db.CarVinMasters.Where(c => c.OrgId == t.OrgId && (carIds.Contains(c.VIN) || (c.CarId != null && carIds.Contains(c.CarId)))).AsNoTracking().ToListAsync();

            var warnings = new List<object>();
            foreach (var r in rows)
            {
                var cid = (r.CarId ?? "").Trim().ToUpperInvariant();
                if (string.IsNullOrEmpty(cid)) continue;
                var car = cars.FirstOrDefault(c => string.Equals(c.CarId ?? c.VIN, cid, StringComparison.OrdinalIgnoreCase) || string.Equals(c.VIN, cid, StringComparison.OrdinalIgnoreCase));
                if (car == null) continue;

                var mRow = (r.ModelCode ?? "").Trim();
                var sRow = (r.SpecCode ?? "").Trim();
                var cRow = (r.ColorCode ?? "").Trim();
                if (!string.Equals(mRow, car.ModelCode ?? "", StringComparison.OrdinalIgnoreCase)
                    || !string.Equals(sRow, car.SpecCode ?? "", StringComparison.OrdinalIgnoreCase)
                    || !string.Equals(cRow, car.ColorCode ?? "", StringComparison.OrdinalIgnoreCase))
                {
                    warnings.Add(new
                    {
                        error = "ErrHTC.Sto_TranspPlanCreate_w_ConflickCarID_PIdtl",
                        vinPlan = r.VINPlan ?? r.Vin ?? "",
                        carId = cid,
                        plan = new { modelCode = mRow, specCode = sRow, colorCode = cRow },
                        actual = new { modelCode = car.ModelCode ?? "", specCode = car.SpecCode ?? "", colorCode = car.ColorCode ?? "" }
                    });
                }
            }

            return Results.Ok(new { hasWarning = warnings.Count > 0, count = warnings.Count, warnings });
        }).RequireAuthorization();

        app.MapPost("/api/sales/transp-plans/import", async (
            SalesImportTranspPlanDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            var rows = dto.Rows ?? new List<SalesImportTranspPlanRowDto>();
            if (rows.Count == 0)
                return Results.BadRequest(new { error = "ErrHTC.Sto_TranspPlanCreate_TableBeBlank", message = "Bảng dữ liệu KHVT trống." });

            var today = DateTime.Today;
            var now = DateTime.Now;
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var seenKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var existingPlans = await db.TransportPlans.Where(p => p.OrgId == t.OrgId)
                .Select(p => new { p.VINPlan, p.ExpectedDate }).ToListAsync();
            var toInsert = new List<TransportPlan>();

            foreach (var r in rows)
            {
                var vin = (r.Vin ?? "").Trim().ToUpperInvariant();
                if (vin.Contains(' '))
                    return Results.BadRequest(new { error = "ErrHTC.Sto_TranspPlanCreate_InvalidVin_Model", message = "VIN không được có dấu cách." });

                var frv = (r.FlagRealVin ?? "0").Trim();
                if (frv != "0" && frv != "1")
                    return Results.BadRequest(new { error = "ErrHTC.Sto_TranspPlanCreate", message = "FlagRealVin chỉ nhận giá trị 0 hoặc 1." });

                var vinPlan = string.IsNullOrWhiteSpace(r.VINPlan) ? vin : r.VINPlan.Trim().ToUpperInvariant();
                if (string.IsNullOrEmpty(vinPlan))
                    return Results.BadRequest(new { error = "ErrHTC.Sto_TranspPlanCreate", message = "Thiếu VINPlan." });

                var modelCode = (r.ModelCode ?? "").Trim().ToUpperInvariant();
                if (string.IsNullOrEmpty(modelCode))
                    return Results.BadRequest(new { error = "ErrHTC.Sto_TranspPlanCreate_InvalidModelCode", message = $"Dòng {vinPlan} thiếu ModelCode." });

                if (!r.ExpectedDate.HasValue || r.ExpectedDate.Value == DateTime.MinValue)
                    return Results.BadRequest(new { error = "ErrHTC.Sto_TranspPlanCreate_InvalidExpectedDateNull", message = $"Dòng {vinPlan} thiếu ExpectedDate." });

                var expDate = r.ExpectedDate.Value.Date;
                if (r.CQStartDate.HasValue && r.CQStartDate.Value.Date > expDate)
                    return Results.BadRequest(new { error = "ErrHTC.Sto_TranspPlanCreate_InvalidDate", message = $"Dòng {vinPlan}: ExpectedDate phải >= CQStartDate." });

                if (expDate < today)
                    return Results.BadRequest(new { error = "ErrHTC.Sto_TranspPlanCreate_InvalidDate_DateNow", message = $"Dòng {vinPlan}: ExpectedDate phải >= ngày hiện tại." });

                var storageCode = (r.StorageCode ?? "").Trim().ToUpperInvariant();
                if (string.IsNullOrEmpty(storageCode))
                    return Results.BadRequest(new { error = "ErrHTC.Sto_TranspPlanCreate_InvalidStorageCode", message = $"Dòng {vinPlan} thiếu StorageCode." });
                if (!await db.Storages.AnyAsync(s => s.OrgId == t.OrgId && s.StorageCode == storageCode && s.FlagActive == "1"))
                    return Results.BadRequest(new { error = "ErrHTC.Sto_TranspPlanCreate_InvalidStorageCode", message = $"Kho '{storageCode}' không tồn tại hoặc ngừng hoạt động." });

                var carId = string.IsNullOrWhiteSpace(r.CarId) ? null : r.CarId.Trim().ToUpperInvariant();
                if (!string.IsNullOrEmpty(carId))
                {
                    if (!await db.CarVinMasters.AnyAsync(c => c.OrgId == t.OrgId && (c.CarId == carId || c.VIN == carId)))
                        return Results.BadRequest(new { error = "ErrHTC.CommonAppData_CarCarIdNotFound", message = $"Không tìm thấy CarId '{carId}' trong Car_VIN." });
                }

                if (frv == "1")
                {
                    var matchVin = await db.CarVinMasters.AnyAsync(c => c.OrgId == t.OrgId && c.VIN == vin && c.ModelCode == modelCode);
                    if (!matchVin)
                        return Results.BadRequest(new { error = "ErrHTC.Sto_TranspPlanCreate_InvalidVin_Model", message = $"VIN '{vin}' không khớp ModelCode '{modelCode}' trong Car_VIN." });
                }

                var key = $"|{vinPlan}||{expDate:yyyy-MM-dd}|";
                if (!seenKeys.Add(key))
                    return Results.BadRequest(new { error = "ErrHTC.Sto_TranspPlanCreate_DuplicateKeyDetail", message = $"Trùng khóa trong lô: {vinPlan} / {expDate:yyyy-MM-dd}." });

                if (existingPlans.Any(e => string.Equals(e.VINPlan, vinPlan, StringComparison.OrdinalIgnoreCase) && e.ExpectedDate?.Date == expDate))
                    return Results.BadRequest(new { error = "ErrHTC.Sto_TranspPlanCreate_ExistVINandExpectedate", message = $"Đã tồn tại KHVT cho {vinPlan} ngày {expDate:yyyy-MM-dd}." });

                toInsert.Add(new TransportPlan
                {
                    OrgId = t.OrgId,
                    VINPlan = vinPlan,
                    Vin = frv == "1" ? vin : null,
                    FlagRealVin = frv,
                    RefNo = (r.RefNo ?? "").Trim(),
                    SpecCode = string.IsNullOrWhiteSpace(r.ActualSpec) ? (r.SpecCode ?? "").Trim().ToUpperInvariant() : r.ActualSpec.Trim().ToUpperInvariant(),
                    ModelCode = modelCode,
                    ColorCode = (r.ColorCode ?? "").Trim().ToUpperInvariant(),
                    StorageCode = storageCode,
                    DealerCode = (r.DealerCode ?? "").Trim().ToUpperInvariant(),
                    CQStartDate = r.CQStartDate?.Date,
                    ExpectedDate = expDate,
                    TPStatus = "P",
                    TransporterStatus = "P",
                    CarId = carId,
                    CreatedDate = now,
                    CreatedBy = who,
                    LogLUDateTime = now,
                    LogLUBy = who
                });
            }

            return await RunInTxAsync(db, async () =>
            {
                db.TransportPlans.AddRange(toInsert);
                await db.SaveChangesAsync();
                return Results.Ok(new { imported = toInsert.Count, items = toInsert.Select(x => new { x.VINPlan, x.Vin, x.ModelCode, x.StorageCode, x.ExpectedDate, x.TPStatus }) });
            });
        }).RequireAuthorization();

        // =========================================================================
        // 5. FrmMngCancelRetailContract — Quản lý đề nghị hủy hợp đồng bán lẻ
        //    Port 1:1 Dlr_ContractCancel_Get / Save / ApproveMulti / CancelMulti
        // =========================================================================
        app.MapGet("/api/sales/cancel-retail-contracts", async (
            AppDbContext db, ITenantContext t, ClaimsPrincipal user,
            string? contractCNo, string? dlrContractNo, string? dealerCode,
            string? modelCode, string? ctrCTDNo, string? status, string? carId,
            DateTime? dateFrom, DateTime? dateTo) =>
        {
            var (scopeDenied, dcFilter) = await SalesScopeHelper.ScopeDealerFilterAsync(user, db, t.OrgId, dealerCode);
            if (scopeDenied != null) return scopeDenied;

            var q = db.DlrContractCancels.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(contractCNo))
            {
                var k = $"%{LikeEsc(contractCNo.Trim())}%";
                q = q.Where(x => EF.Functions.Like(x.ContractCNo, k, "\\"));
            }
            if (dcFilter != null)
            {
                q = q.Where(x => x.DealerCode == dcFilter);
            }
            if (!string.IsNullOrWhiteSpace(status))
            {
                var st = status.Trim().ToUpperInvariant();
                q = q.Where(x => x.ContractCancelStatus == st);
            }
            if (dateFrom.HasValue) q = q.Where(x => x.CreatedDate >= dateFrom.Value.Date);
            if (dateTo.HasValue) q = q.Where(x => x.CreatedDate <= dateTo.Value.Date.AddDays(1).AddSeconds(-1));

            // Lọc chi tiết trên IQueryable TRƯỚC .Take(300)
            if (!string.IsNullOrWhiteSpace(dlrContractNo))
            {
                var k = $"%{LikeEsc(dlrContractNo.Trim())}%";
                var nosQ = db.DlrContractCancelDtls.Where(d => d.OrgId == t.OrgId && EF.Functions.Like(d.DlrContractNo, k, "\\")).Select(d => d.ContractCNo);
                q = q.Where(x => nosQ.Contains(x.ContractCNo));
            }
            if (!string.IsNullOrWhiteSpace(modelCode))
            {
                var mc = modelCode.Trim().ToUpperInvariant();
                var nosQ = db.DlrContractCancelDtls.Where(d => d.OrgId == t.OrgId && d.ModelCode != null && d.ModelCode.ToUpper() == mc).Select(d => d.ContractCNo);
                q = q.Where(x => nosQ.Contains(x.ContractCNo));
            }
            if (!string.IsNullOrWhiteSpace(ctrCTDNo))
            {
                var ct = ctrCTDNo.Trim().ToUpperInvariant();
                var nosQ = db.DlrContractCancelCars.Where(c => c.OrgId == t.OrgId && c.CtrCTDNo != null && c.CtrCTDNo.ToUpper() == ct).Select(c => c.ContractCNo);
                q = q.Where(x => nosQ.Contains(x.ContractCNo));
            }
            if (!string.IsNullOrWhiteSpace(carId))
            {
                var k = $"%{LikeEsc(carId.Trim())}%";
                var nosQ = db.DlrContractCancelCars.Where(c => c.OrgId == t.OrgId && EF.Functions.Like(c.CtrCarId, k, "\\")).Select(c => c.ContractCNo);
                q = q.Where(x => nosQ.Contains(x.ContractCNo));
            }

            var heads = await q.OrderByDescending(x => x.Id).Take(300).AsNoTracking().ToListAsync();
            var nos = heads.Select(h => h.ContractCNo).ToList();

            var dtls = await db.DlrContractCancelDtls.Where(d => d.OrgId == t.OrgId && nos.Contains(d.ContractCNo)).AsNoTracking().ToListAsync();
            var cars = await db.DlrContractCancelCars.Where(c => c.OrgId == t.OrgId && nos.Contains(c.ContractCNo)).AsNoTracking().ToListAsync();

            var finalNos = heads.Select(h => h.ContractCNo).ToHashSet();
            var dealers = await db.Dealers.Where(d => d.OrgId == t.OrgId).ToDictionaryAsync(d => d.DealerCode, d => d);
            var models = (await db.CarModelStds.Where(m => m.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(m => m.ModelCode).ToDictionary(g => g.Key, g => g.First().ModelName ?? "");
            var specs = (await db.CarSpecs.Where(s => s.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(s => s.SpecCode).ToDictionary(g => g.Key, g => g.First().SpecDesc ?? "");
            var reasons = await db.CtrCancelTypeDtls.Where(r => r.OrgId == t.OrgId)
                .ToDictionaryAsync(r => r.CtrCTDNo, r => r.CtrCTDName ?? "");
            var ctrNos = dtls.Where(d => finalNos.Contains(d.ContractCNo)).Select(d => d.DlrContractNo).Distinct().ToList();
            var contracts = (await db.DlrContracts.Where(c => c.OrgId == t.OrgId && ctrNos.Contains(c.DlrContractNo)).AsNoTracking().ToListAsync())
                .ToDictionary(c => c.DlrContractNo, c => c);

            var items = heads.Select((h, i) =>
            {
                dealers.TryGetValue(h.DealerCode, out var dl);
                return new
                {
                    index = i + 1,
                    h.ContractCNo,
                    h.DealerCode,
                    dealerName = dl?.DealerName ?? "",
                    htcStaffInCharge = dl?.HTCStaffInCharge ?? "",
                    h.CreatedDate,
                    h.ApprovedDate,
                    h.ContractCancelStatus,
                    h.Remark,
                    h.CreatedBy,
                    h.ApprovedBy
                };
            }).ToList();

            var detailsOut = dtls.Where(d => finalNos.Contains(d.ContractCNo)).Select(d =>
            {
                contracts.TryGetValue(d.DlrContractNo, out var ctr);
                return new
                {
                    d.ContractCNo,
                    d.DlrContractNo,
                    dlrContractNoUser = ctr?.DlrContractNoUser ?? "",
                    dcCreatedDate = ctr?.CreatedDate,
                    d.ModelCode,
                    modelName = d.ModelCode != null ? models.GetValueOrDefault(d.ModelCode) ?? "" : "",
                    d.SpecCode,
                    specDesc = d.SpecCode != null ? specs.GetValueOrDefault(d.SpecCode) ?? "" : "",
                    d.ColorCode,
                    d.Qty,
                    d.ContractUpdateType,
                    d.ContractCancelDtlStatus,
                    d.Remark,
                    customerCode = ctr?.CustomerCode ?? "",
                    customerName = ctr?.CustomerName ?? "",
                    bankCode = ctr?.BankCode ?? ""
                };
            }).ToList();

            var carsOut = cars.Where(c => finalNos.Contains(c.ContractCNo)).Select(c => new
            {
                c.ContractCNo,
                c.DlrContractNo,
                c.CtrCarId,
                c.ModelCode,
                modelName = c.ModelCode != null ? models.GetValueOrDefault(c.ModelCode) ?? "" : "",
                c.SpecCode,
                specDesc = c.SpecCode != null ? specs.GetValueOrDefault(c.SpecCode) ?? "" : "",
                c.ColorCode,
                c.DlvExpectedDate,
                c.CtrCType,
                c.CtrCTDNo,
                ctrCTDName = c.CtrCTDNo != null ? reasons.GetValueOrDefault(c.CtrCTDNo) ?? "" : "",
                c.Remark
            }).ToList();

            return Results.Ok(new { count = items.Count, items, details = detailsOut, cars = carsOut });
        }).RequireAuthorization();

        app.MapPost("/api/sales/cancel-retail-contracts/approve-multi", async (
            SalesContractCancelMultiDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
            await SetRetailCancelStatusAsync(dto, "A", db, t, user)).RequireAuthorization();

        app.MapPost("/api/sales/cancel-retail-contracts/cancel-multi", async (
            SalesContractCancelMultiDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
            await SetRetailCancelStatusAsync(dto, "C", db, t, user)).RequireAuthorization();

        app.MapPost("/api/sales/cancel-retail-contracts/{no}/delete", async (
            string no, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            var key = no.Trim().ToUpperInvariant();
            var head = await db.DlrContractCancels.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.ContractCNo == key);
            if (head == null)
                return Results.Ok(new { contractCNo = key, deleted = 0 });
            var denied = await SalesScopeHelper.CheckDealerAccessAsync(user, db, t.OrgId, head.DealerCode);
            if (denied != null) return denied;
            if (head.ContractCancelStatus == "A")
                return Results.BadRequest(new { error = "ErrHTC.Dlr_ContractCancel_ApproveMulti_Input_ContractCancelTblInvalid", message = "Không thể xóa Đề nghị hủy trạng thái 'A'." });

            return await RunInTxAsync(db, async () =>
            {
                var dtls = await db.DlrContractCancelDtls.Where(d => d.OrgId == t.OrgId && d.ContractCNo == head.ContractCNo).ToListAsync();
                var cars = await db.DlrContractCancelCars.Where(c => c.OrgId == t.OrgId && c.ContractCNo == head.ContractCNo).ToListAsync();
                db.DlrContractCancelCars.RemoveRange(cars);
                db.DlrContractCancelDtls.RemoveRange(dtls);
                db.DlrContractCancels.Remove(head);
                await db.SaveChangesAsync();
                return Results.Ok(new { contractCNo = head.ContractCNo, deleted = 1 });
            });
        }).RequireAuthorization();

        // =========================================================================
        // 6 & 7. FrmMngDMS40_CT_DealerContractDealer & FrmMngDMS40_CT_DealerContractHtc
        // =========================================================================
        app.MapGet("/api/sales/dms40-dealer-contracts/manage", async (
            AppDbContext db, ITenantContext t, ClaimsPrincipal user,
            string? dealerCode, string? dlrCtrNo, string? carId,
            string? dlrSignStatus, string? htcSignStatus, string? dlrCtrStatus,
            string? bankCodeMD, string? flagDlrCtrAdjust, string? dcpType,
            DateTime? contractDateFrom, DateTime? contractDateTo,
            DateTime? createDTimeFrom, DateTime? createDTimeTo) =>
        {
            var (scopeDenied, dcFilter) = await SalesScopeHelper.ScopeDealerFilterAsync(user, db, t.OrgId, dealerCode);
            if (scopeDenied != null) return scopeDenied;

            var q = db.DmsDealerContracts.Where(c => c.OrgId == t.OrgId);
            if (dcFilter != null)
            {
                q = q.Where(c => c.DealerCode == dcFilter);
            }
            if (!string.IsNullOrWhiteSpace(dlrCtrNo))
            {
                var k = $"%{LikeEsc(dlrCtrNo.Trim())}%";
                q = q.Where(c => EF.Functions.Like(c.DlrCtrNo, k, "\\"));
            }
            if (!string.IsNullOrWhiteSpace(dlrSignStatus)) q = q.Where(c => c.DlrSignStatus == dlrSignStatus.Trim());
            if (!string.IsNullOrWhiteSpace(htcSignStatus)) q = q.Where(c => c.HTCSignStatus == htcSignStatus.Trim());
            if (!string.IsNullOrWhiteSpace(dlrCtrStatus)) q = q.Where(c => c.DlrCtrStatus == dlrCtrStatus.Trim());
            if (!string.IsNullOrWhiteSpace(bankCodeMD)) q = q.Where(c => c.BankCodeMD == bankCodeMD.Trim());
            if (!string.IsNullOrWhiteSpace(flagDlrCtrAdjust)) q = q.Where(c => c.FlagDlrCtrAdjust == flagDlrCtrAdjust.Trim());
            if (!string.IsNullOrWhiteSpace(dcpType)) q = q.Where(c => c.DCPType == dcpType.Trim());
            if (contractDateFrom.HasValue) q = q.Where(c => c.ContractDate >= contractDateFrom.Value.Date);
            if (contractDateTo.HasValue) q = q.Where(c => c.ContractDate <= contractDateTo.Value.Date);
            if (createDTimeFrom.HasValue) q = q.Where(c => c.CreateDTime >= createDTimeFrom.Value.Date);
            if (createDTimeTo.HasValue) q = q.Where(c => c.CreateDTime <= createDTimeTo.Value.Date.AddDays(1).AddSeconds(-1));
            if (!string.IsNullOrWhiteSpace(carId))
            {
                var cid = $"%{LikeEsc(carId.Trim())}%";
                var nos = db.DmsDealerContractDtls.Where(l => l.OrgId == t.OrgId && EF.Functions.Like(l.CarId, cid, "\\")).Select(l => l.DlrCtrNo);
                q = q.Where(c => nos.Contains(c.DlrCtrNo));
            }

            var list = await q.OrderByDescending(c => c.Id).Take(300).AsNoTracking().ToListAsync();
            var ctrNos = list.Select(c => c.DlrCtrNo).ToList();
            var lineCounts = await db.DmsDealerContractDtls.Where(l => l.OrgId == t.OrgId && ctrNos.Contains(l.DlrCtrNo))
                .GroupBy(l => l.DlrCtrNo).ToDictionaryAsync(g => g.Key, g => g.Count());
            var cancelMinutes = (await db.DmsCancelMinutesSet.Where(m => m.OrgId == t.OrgId && ctrNos.Contains(m.DlrCtrNo) && m.CancelMinutesStatus != "C")
                .AsNoTracking().ToListAsync()).GroupBy(m => m.DlrCtrNo).ToDictionary(g => g.Key, g => g.First().CancelMinutesNo);

            var items = list.Select((c, idx) => new
            {
                index = idx + 1,
                c.DlrCtrNo,
                c.DealerCode,
                c.CreateDTime,
                c.ContractDate,
                c.DlrApprDTime,
                c.HTCAppr1DTime,
                c.HTCAppr2DTime,
                c.DlrSignStatus,
                c.HTCSignStatus,
                c.DlrCtrStatus,
                c.FlagDlrCtrAdjust,
                c.BankCodeMD,
                c.DlrCtrNoParent,
                cancelMinutesNo = cancelMinutes.GetValueOrDefault(c.DlrCtrNo) ?? "",
                c.DCPType,
                c.FilePath,
                c.Remark,
                c.TotalAmount,
                lines = lineCounts.GetValueOrDefault(c.DlrCtrNo, 0)
            }).ToList();

            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();

        app.MapPost("/api/sales/dms40-dealer-contracts/{no}/dlr-approve", async (
            string no, SalesDms40SignDto? dto, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            var key = no.Trim().ToUpperInvariant();
            var c = await db.DmsDealerContracts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DlrCtrNo.ToUpper() == key);
            if (c == null)
                return Results.NotFound(new { error = "ErrHTC.DMS40_CT_DealerContract_CheckDB_CT_DealerContractNotFound", dlrCtrNo = key });
            var denied = await SalesScopeHelper.CheckDealerAccessAsync(user, db, t.OrgId, c.DealerCode);
            if (denied != null) return denied;

            if (c.DlrSignStatus != "P")
                return Results.BadRequest(new { error = "ErrHTC.DMS40_CT_DealerContract_CheckDB_DlrSignStatusNotMatched", message = $"DlrSignStatus='{c.DlrSignStatus}', chỉ ký khi 'P'." });
            if (c.DlrCtrStatus != "NS")
                return Results.BadRequest(new { error = "ErrHTC.DMS40_CT_DealerContract_CheckDB_StatusNotMatched", message = $"DlrCtrStatus='{c.DlrCtrStatus}', chỉ ký khi 'NS'." });

            var isAdjust = c.FlagDlrCtrAdjust == "1";
            if (!isAdjust && c.HTCSignStatus != "P")
                return Results.BadRequest(new { error = "ErrHTC.DMS40_CT_DealerContract_DlrApprove_InvalidValue", message = "HĐ thường: bên B ký khi bên A còn chờ (P)." });
            if (isAdjust && c.HTCSignStatus != "A2")
                return Results.BadRequest(new { error = "ErrHTC.DMS40_CT_DealerContract_DlrApproveAdjust_InvalidValue", message = "HĐ điều chỉnh: bên B chỉ ký sau khi bên A duyệt cấp 2 (A2)." });

            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var now = DateTime.Now;
            return await RunInTxAsync(db, async () =>
            {
                c.DlrSignStatus = "A";
                c.DlrApprDTime = now;
                c.DlrApprBy = who;
                c.LUDTime = now;
                c.LUBy = who;
                if (!string.IsNullOrWhiteSpace(dto?.FilePath)) c.FilePath = dto.FilePath.Trim();

                var dtls = await db.DmsDealerContractDtls.Where(l => l.OrgId == t.OrgId && l.DlrCtrNo == c.DlrCtrNo).ToListAsync();
                if (!isAdjust)
                {
                    foreach (var l in dtls) { l.DlrCtrStatusDtl = "A"; l.LogLUDateTime = now; l.LogLUBy = who; }
                }
                else
                {
                    c.DlrCtrStatus = "S";
                    if (dto?.Remark != null) c.Remark = dto.Remark.Trim();
                    foreach (var l in dtls) { l.DlrCtrStatusDtl = "S"; l.LogLUDateTime = now; l.LogLUBy = who; }

                    if (!string.IsNullOrWhiteSpace(c.DlrCtrNoParent))
                    {
                        var parent = await db.DmsDealerContracts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DlrCtrNo == c.DlrCtrNoParent);
                        if (parent != null)
                        {
                            parent.DlrCtrStatus = "AJ"; parent.LUDTime = now; parent.LUBy = who;
                            parent.LogLUDateTime = now; parent.LogLUBy = who;
                            var pDtls = await db.DmsDealerContractDtls.Where(l => l.OrgId == t.OrgId && l.DlrCtrNo == parent.DlrCtrNo).ToListAsync();
                            foreach (var l in pDtls) { l.DlrCtrStatusDtl = "AJ"; l.LogLUDateTime = now; l.LogLUBy = who; }
                        }
                    }
                }
                c.LogLUDateTime = now; c.LogLUBy = who;
                await db.SaveChangesAsync();
                return Results.Ok(new { c.DlrCtrNo, c.DlrSignStatus, c.HTCSignStatus, c.DlrCtrStatus, adjust = isAdjust });
            });
        }).RequireAuthorization();

        app.MapPost("/api/sales/dms40-dealer-contracts/{no}/dlr-cancel", async (
            string no, SalesDms40SignDto? dto, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            var key = no.Trim().ToUpperInvariant();
            var c = await db.DmsDealerContracts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DlrCtrNo.ToUpper() == key);
            if (c == null)
                return Results.NotFound(new { error = "ErrHTC.DMS40_CT_DealerContract_CheckDB_CT_DealerContractNotFound", dlrCtrNo = key });
            var denied = await SalesScopeHelper.CheckDealerAccessAsync(user, db, t.OrgId, c.DealerCode);
            if (denied != null) return denied;

            if (c.DlrSignStatus != "A" || c.HTCSignStatus != "P" || c.DlrCtrStatus != "NS")
                return Results.BadRequest(new { error = "ErrHTC.DMS40_CT_DealerContract_DlrCancel_InvalidValue", message = "Chỉ đại lý hủy được khi Dlr='A', HTC='P', Status='NS'." });

            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var now = DateTime.Now;
            return await RunInTxAsync(db, async () =>
            {
                c.DlrSignStatus = "C";
                c.DlrCtrStatus = "C";
                c.CancelDTime = now;
                c.CancelBy = who;
                c.LUDTime = now; c.LUBy = who;
                c.LogLUDateTime = now; c.LogLUBy = who;
                if (dto?.Remark != null) c.Remark = dto.Remark.Trim();

                var dtls = await db.DmsDealerContractDtls.Where(l => l.OrgId == t.OrgId && l.DlrCtrNo == c.DlrCtrNo).ToListAsync();
                foreach (var l in dtls) { l.DlrCtrStatusDtl = "C"; l.LogLUDateTime = now; l.LogLUBy = who; }

                await db.SaveChangesAsync();
                return Results.Ok(new { c.DlrCtrNo, c.DlrSignStatus, c.DlrCtrStatus });
            });
        }).RequireAuthorization();

        app.MapPost("/api/sales/dms40-dealer-contracts/{no}/delete", async (
            string no, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            var key = no.Trim().ToUpperInvariant();
            var c = await db.DmsDealerContracts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DlrCtrNo.ToUpper() == key);
            if (c == null)
                return Results.Ok(new { dlrCtrNo = key, deleted = 0 });
            var denied = await SalesScopeHelper.CheckDealerAccessAsync(user, db, t.OrgId, c.DealerCode);
            if (denied != null) return denied;

            if (c.DlrSignStatus != "P" || c.HTCSignStatus != "P" || c.DlrCtrStatus != "NS")
                return Results.BadRequest(new { error = "ErrHTC.DMS40_CT_DealerContract_Save_InvalidDlrSignStatus", message = "Chỉ xóa được hợp đồng ở trạng thái P / P / NS." });

            return await RunInTxAsync(db, async () =>
            {
                var dtls = await db.DmsDealerContractDtls.Where(l => l.OrgId == t.OrgId && l.DlrCtrNo == c.DlrCtrNo).ToListAsync();
                db.DmsDealerContractDtls.RemoveRange(dtls);
                db.DmsDealerContracts.Remove(c);
                await db.SaveChangesAsync();
                return Results.Ok(new { dlrCtrNo = c.DlrCtrNo, deleted = 1 });
            });
        }).RequireAuthorization();

        app.MapPost("/api/sales/dms40-dealer-contracts/{no}/select-bank-md", async (
            string no, SalesDms40SelectBankDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            var key = no.Trim().ToUpperInvariant();
            var c = await db.DmsDealerContracts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DlrCtrNo.ToUpper() == key);
            if (c == null)
                return Results.NotFound(new { error = "ErrHTC.DMS40_CT_DealerContract_CheckDB_CT_DealerContractNotFound", dlrCtrNo = key });
            var denied = await SalesScopeHelper.CheckDealerAccessAsync(user, db, t.OrgId, c.DealerCode);
            if (denied != null) return denied;

            if (c.DlrSignStatus != "A" || c.HTCSignStatus != "A2" || c.DlrCtrStatus != "S")
                return Results.BadRequest(new { error = "ErrHTC.DMS40_CT_DealerContract_CheckDB_StatusNotMatched", message = "Chỉ chọn NH bảo lãnh MD cho HĐ đã ký đủ (A / A2 / S)." });
            if (!string.IsNullOrWhiteSpace(c.BankCodeMD))
                return Results.BadRequest(new { error = "ErrHTC.DMS40_CT_DealerContract_Update_InvalidExistBankCodeMD", message = $"HĐ đã có ngân hàng '{c.BankCodeMD}'." });

            var bank = (dto.BankCodeMD ?? "").Trim().ToUpperInvariant();
            if (string.IsNullOrEmpty(bank))
                return Results.BadRequest(new { error = "ErrHTC.CommonAppData_BankCodeNotFound", message = "Chưa chọn ngân hàng." });

            var bd = await db.DealerBanks.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.BankCode == bank && x.DealerCode == c.DealerCode && x.FlagActive == "1" && x.FlagBankGrt == "1");
            if (bd == null)
                return Results.BadRequest(new { error = "ErrHTC.CommonAppData_BankCodeNotFound", message = $"Ngân hàng '{bank}' không hợp lệ hoặc không được phép bảo lãnh cho đại lý '{c.DealerCode}'." });

            if (await db.DmsCancelMinutesSet.AnyAsync(m => m.OrgId == t.OrgId && m.DlrCtrNo == c.DlrCtrNo && m.CancelMinutesStatus != "C"))
                return Results.BadRequest(new { error = "ErrHTC.DMS40_CT_DealerContract_Update_ExistCancelMinutesNoNotCancel", message = "HĐ còn biên bản hủy chưa hủy." });
            if (await db.DmsDealerContracts.AnyAsync(x => x.OrgId == t.OrgId && x.DlrCtrNoParent == c.DlrCtrNo && x.DlrCtrStatus != "C"))
                return Results.BadRequest(new { error = "ErrHTC.DMS40_CT_DealerContract_Update_ExistDlrCtrStatusNoNotCancel", message = "HĐ còn hợp đồng điều chỉnh chưa hủy." });

            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var now = DateTime.Now;
            return await RunInTxAsync(db, async () =>
            {
                c.BankCodeMD = bank;
                c.LUDTime = now;
                c.LUBy = who;
                c.LogLUDateTime = now;
                c.LogLUBy = who;
                await db.SaveChangesAsync();
                return Results.Ok(new { c.DlrCtrNo, c.BankCodeMD });
            });
        }).RequireAuthorization();

        app.MapPost("/api/sales/dms40-dealer-contracts/{no}/htc-approve1", async (
            string no, SalesDms40SignDto? dto, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            var htcDenied = await SalesScopeHelper.CheckHTCDirectAsync(user, db, t.OrgId);
            if (htcDenied != null) return htcDenied;

            var key = no.Trim().ToUpperInvariant();
            var c = await db.DmsDealerContracts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DlrCtrNo.ToUpper() == key);
            if (c == null)
                return Results.NotFound(new { error = "ErrHTC.DMS40_CT_DealerContract_CheckDB_CT_DealerContractNotFound", dlrCtrNo = key });

            var isAdjust = c.FlagDlrCtrAdjust == "1";
            if (c.DlrCtrStatus != "NS" || c.HTCSignStatus != "P")
                return Results.BadRequest(new { error = isAdjust ? "ErrHTC.DMS40_CT_DealerContract_HTCApprove1Adjust" : "ErrHTC.DMS40_CT_DealerContract_HTCApprove1", message = "Trạng thái hợp đồng không hợp lệ để duyệt cấp 1." });
            if (!isAdjust && c.DlrSignStatus != "A")
                return Results.BadRequest(new { error = "ErrHTC.DMS40_CT_DealerContract_HTCApprove1", message = "HĐ thường: đại lý phải ký (A) trước." });
            if (isAdjust && c.DlrSignStatus != "P")
                return Results.BadRequest(new { error = "ErrHTC.DMS40_CT_DealerContract_HTCApprove1Adjust", message = "HĐ điều chỉnh: đại lý phải ở trạng thái P." });

            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var now = DateTime.Now;
            return await RunInTxAsync(db, async () =>
            {
                c.HTCSignStatus = "A1";
                c.HTCAppr1DTime = now;
                c.HTCAppr1By = who;
                c.LUDTime = now; c.LUBy = who;
                if (dto?.Remark != null) c.Remark = dto.Remark.Trim();
                c.LogLUDateTime = now; c.LogLUBy = who;
                await db.SaveChangesAsync();
                return Results.Ok(new { c.DlrCtrNo, c.DlrSignStatus, c.HTCSignStatus, c.DlrCtrStatus });
            });
        }).RequireAuthorization();

        app.MapPost("/api/sales/dms40-dealer-contracts/{no}/htc-approve2", async (
            string no, SalesDms40SignDto? dto, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            var htcDenied = await SalesScopeHelper.CheckHTCDirectAsync(user, db, t.OrgId);
            if (htcDenied != null) return htcDenied;

            var key = no.Trim().ToUpperInvariant();
            var c = await db.DmsDealerContracts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DlrCtrNo.ToUpper() == key);
            if (c == null)
                return Results.NotFound(new { error = "ErrHTC.DMS40_CT_DealerContract_CheckDB_CT_DealerContractNotFound", dlrCtrNo = key });

            var isAdjust = c.FlagDlrCtrAdjust == "1";
            if (c.DlrCtrStatus != "NS" || c.HTCSignStatus != "A1")
                return Results.BadRequest(new { error = isAdjust ? "ErrHTC.DMS40_CT_DealerContract_HTCApprove2Adjust" : "ErrHTC.DMS40_CT_DealerContract_HTCApprove2", message = "Phải duyệt cấp 1 (A1) trước khi ký cấp 2." });
            if (!isAdjust && c.DlrSignStatus != "A")
                return Results.BadRequest(new { error = "ErrHTC.DMS40_CT_DealerContract_HTCApprove2", message = "HĐ thường: đại lý phải ký (A) trước." });
            if (isAdjust && c.DlrSignStatus != "P")
                return Results.BadRequest(new { error = "ErrHTC.DMS40_CT_DealerContract_HTCApprove2Adjust", message = "HĐ điều chỉnh: đại lý phải ở trạng thái P." });

            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var now = DateTime.Now;
            return await RunInTxAsync(db, async () =>
            {
                c.HTCSignStatus = "A2";
                c.HTCAppr2DTime = now;
                c.HTCAppr2By = who;
                c.LUDTime = now; c.LUBy = who;
                if (!string.IsNullOrWhiteSpace(dto?.FilePath)) c.FilePath = dto.FilePath.Trim();
                if (dto?.Remark != null) c.Remark = dto.Remark.Trim();

                if (!isAdjust)
                {
                    c.DlrCtrStatus = "S";
                    var dtls = await db.DmsDealerContractDtls.Where(l => l.OrgId == t.OrgId && l.DlrCtrNo == c.DlrCtrNo).ToListAsync();
                    foreach (var l in dtls) { l.DlrCtrStatusDtl = "S"; l.LogLUDateTime = now; l.LogLUBy = who; }

                    var carIds = dtls.Select(l => l.CarId).Distinct().ToList();
                    var cars = await db.CarVinMasters.Where(v => v.OrgId == t.OrgId && (carIds.Contains(v.VIN) || (v.CarId != null && carIds.Contains(v.CarId)))).ToListAsync();
                    foreach (var car in cars)
                    {
                        car.DlrCtrNo = c.DlrCtrNo;
                        car.FlagDealerContractDMS40 = "1";
                        car.LogLUDateTime = now; car.LogLUBy = who;
                    }

                    // Cập nhật hạn đặt cọc & bảo lãnh trên đơn hàng SO liên quan theo DepositDutyEndDays / GuaranteeEndDays
                    if ((c.DepositDutyEndDays ?? 0) > 0 || (c.GuaranteeEndDays ?? 0) > 0)
                    {
                        var allCarKeys = carIds.Concat(cars.Select(v => v.VIN)).Distinct().ToList();
                        var soLines = await db.SalesOrderLines.Where(l => l.OrgId == t.OrgId && l.CarId != null && allCarKeys.Contains(l.CarId)).ToListAsync();
                        var soIds = soLines.Select(l => l.SalesOrderId).Distinct().ToList();
                        var soCodes = cars.Where(v => !string.IsNullOrWhiteSpace(v.SOCode)).Select(v => v.SOCode!).Distinct().ToList();
                        var sos = await db.SalesOrders.Where(o => o.OrgId == t.OrgId && (soIds.Contains(o.Id) || soCodes.Contains(o.SoCode))).ToListAsync();
                        foreach (var so in sos)
                        {
                            if ((c.DepositDutyEndDays ?? 0) > 0 && so.DepositDutyEndDate == null)
                                so.DepositDutyEndDate = now.Date.AddDays(c.DepositDutyEndDays!.Value);
                            if ((c.GuaranteeEndDays ?? 0) > 0 && so.GrtEndDate == null)
                                so.GrtEndDate = now.Date.AddDays(c.GuaranteeEndDays!.Value);
                        }
                    }
                }
                c.LogLUDateTime = now; c.LogLUBy = who;
                await db.SaveChangesAsync();
                return Results.Ok(new { c.DlrCtrNo, c.DlrSignStatus, c.HTCSignStatus, c.DlrCtrStatus, adjust = isAdjust });
            });
        }).RequireAuthorization();

        app.MapPost("/api/sales/dms40-dealer-contracts/{no}/htc-reject", async (
            string no, SalesDms40SignDto? dto, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            var htcDenied = await SalesScopeHelper.CheckHTCDirectAsync(user, db, t.OrgId);
            if (htcDenied != null) return htcDenied;

            var key = no.Trim().ToUpperInvariant();
            var c = await db.DmsDealerContracts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DlrCtrNo.ToUpper() == key);
            if (c == null)
                return Results.NotFound(new { error = "ErrHTC.DMS40_CT_DealerContract_CheckDB_CT_DealerContractNotFound", dlrCtrNo = key });

            var isAdjust = c.FlagDlrCtrAdjust == "1";
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var now = DateTime.Now;

            if (!isAdjust)
            {
                if (c.DlrSignStatus != "A" || c.DlrCtrStatus != "NS" || (c.HTCSignStatus != "P" && c.HTCSignStatus != "A1"))
                    return Results.BadRequest(new { error = "ErrHTC.DMS40_CT_DealerContract_HTCReject", message = "HĐ thường chỉ từ chối khi Dlr='A', Status='NS', HTC='P'/'A1'." });
            }
            else
            {
                if (c.DlrSignStatus != "P" || (c.HTCSignStatus != "A1" && c.HTCSignStatus != "A2") || (c.DlrCtrStatus != "NS" && c.DlrCtrStatus != "S"))
                    return Results.BadRequest(new { error = "ErrHTC.DMS40_CT_DealerContract_HTCRejectAdjust", message = "HĐ điều chỉnh chỉ từ chối sau khi HTC đã duyệt A1/A2." });
            }

            return await RunInTxAsync(db, async () =>
            {
                string nextDtlStatus;
                if (!isAdjust)
                {
                    c.HTCSignStatus = "R";
                    c.DlrCtrStatus = "C";
                    nextDtlStatus = "C";
                }
                else
                {
                    if (c.HTCSignStatus == "A1") { c.HTCSignStatus = "P"; c.DlrCtrStatus = "NS"; nextDtlStatus = "NS"; }
                    else { c.HTCSignStatus = "R"; c.DlrCtrStatus = "C"; nextDtlStatus = "C"; }
                }

                c.RejectDTime = now;
                c.RejectBy = who;
                c.LUDTime = now; c.LUBy = who;
                if (dto?.Remark != null) c.Remark = dto.Remark.Trim();
                c.LogLUDateTime = now; c.LogLUBy = who;

                var dtls = await db.DmsDealerContractDtls.Where(l => l.OrgId == t.OrgId && l.DlrCtrNo == c.DlrCtrNo).ToListAsync();
                foreach (var l in dtls) { l.DlrCtrStatusDtl = nextDtlStatus; l.LogLUDateTime = now; l.LogLUBy = who; }

                await db.SaveChangesAsync();
                return Results.Ok(new { c.DlrCtrNo, c.DlrSignStatus, c.HTCSignStatus, c.DlrCtrStatus });
            });
        }).RequireAuthorization();

        // =========================================================================
        // 8. FrmMngDMS40_DlrCtr_CancelMinutesDealer — Quản lý BB hủy HĐ (Đại lý)
        // =========================================================================
        app.MapGet("/api/sales/dms40-cancel-minutes", async (
            AppDbContext db, ITenantContext t, ClaimsPrincipal user,
            string? cancelMinutesNo, string? dlrCtrNo, string? dealerCode,
            string? dlrSignCcMnStatus, string? htcSignCcMnStatus, string? cancelMinutesStatus,
            DateTime? createDTimeFrom, DateTime? createDTimeTo) =>
        {
            var (scopeDenied, dcFilter) = await SalesScopeHelper.ScopeDealerFilterAsync(user, db, t.OrgId, dealerCode);
            if (scopeDenied != null) return scopeDenied;

            var q = db.DmsCancelMinutesSet.Where(m => m.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(cancelMinutesNo))
            {
                var k = $"%{LikeEsc(cancelMinutesNo.Trim())}%";
                q = q.Where(m => EF.Functions.Like(m.CancelMinutesNo, k, "\\"));
            }
            if (!string.IsNullOrWhiteSpace(dlrCtrNo))
            {
                var k = $"%{LikeEsc(dlrCtrNo.Trim())}%";
                q = q.Where(m => EF.Functions.Like(m.DlrCtrNo, k, "\\"));
            }
            if (dcFilter != null)
            {
                q = q.Where(m => m.DealerCode == dcFilter);
            }
            if (!string.IsNullOrWhiteSpace(dlrSignCcMnStatus)) q = q.Where(m => m.DlrSignCcMnStatus == dlrSignCcMnStatus.Trim());
            if (!string.IsNullOrWhiteSpace(htcSignCcMnStatus)) q = q.Where(m => m.HTCSignCcMnStatus == htcSignCcMnStatus.Trim());
            if (!string.IsNullOrWhiteSpace(cancelMinutesStatus)) q = q.Where(m => m.CancelMinutesStatus == cancelMinutesStatus.Trim());
            if (createDTimeFrom.HasValue) q = q.Where(m => m.CreateDTime >= createDTimeFrom.Value.Date);
            if (createDTimeTo.HasValue) q = q.Where(m => m.CreateDTime <= createDTimeTo.Value.Date.AddDays(1).AddSeconds(-1));

            var list = await q.OrderByDescending(m => m.Id).Take(300).AsNoTracking().ToListAsync();
            var items = list.Select((m, idx) => new
            {
                index = idx + 1,
                m.CancelMinutesNo,
                m.DlrCtrNo,
                m.DealerCode,
                m.CreateDTime,
                m.DlrApprDTime,
                m.HTCAppr1DTime,
                m.HTCAppr2DTime,
                m.DlrSignCcMnStatus,
                m.HTCSignCcMnStatus,
                m.CancelMinutesStatus,
                m.FileName,
                m.FilePath,
                m.Remark
            }).ToList();

            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();

        app.MapPost("/api/sales/dms40-cancel-minutes", async (
            SalesCancelMinuteCreateDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            var ctrNo = (dto.DlrCtrNo ?? "").Trim().ToUpperInvariant();
            if (string.IsNullOrEmpty(ctrNo))
                return Results.BadRequest(new { error = "ErrHTC.DMS40_DlrCtr_CancelMinutes_Save_InvalidValue", message = "Cần số hợp đồng DMS40." });

            var ctr = await db.DmsDealerContracts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DlrCtrNo.ToUpper() == ctrNo);
            if (ctr == null)
                return Results.NotFound(new { error = "ErrHTC.CommonAppData_ContractDealerContractNotFound", dlrCtrNo = ctrNo });
            var denied = await SalesScopeHelper.CheckDealerAccessAsync(user, db, t.OrgId, ctr.DealerCode);
            if (denied != null) return denied;
            if (ctr.DlrSignStatus != "A" || ctr.HTCSignStatus != "A2" || ctr.DlrCtrStatus != "S")
                return Results.BadRequest(new { error = "ErrHTC.DMS40_CT_DealerContract_CheckDB_StatusNotMatched", message = "Chỉ lập biên bản hủy cho hợp đồng đã ký đủ (A / A2 / S)." });

            if (!string.IsNullOrWhiteSpace(ctr.BankCodeMD))
                return Results.BadRequest(new { error = "ErrHTC.DMS40_DlrCtr_CancelMinutes_Update_InvalidExistBankCodeMD", message = $"Hợp đồng '{ctr.DlrCtrNo}' đã có ngân hàng bảo lãnh MD '{ctr.BankCodeMD}', không thể lập BB hủy." });

            if (await db.DmsDealerContracts.AnyAsync(x => x.OrgId == t.OrgId && x.DlrCtrNoParent == ctr.DlrCtrNo && x.DlrCtrStatus != "C"))
                return Results.BadRequest(new { error = "ErrHTC.DMS40_CT_DealerContract_SaveAdjustX_ExistCT_DealerContractAdjustNoNotCancel", message = "Hợp đồng đã có hợp đồng điều chỉnh chưa hủy." });

            if (await db.DmsCancelMinutesSet.AnyAsync(m => m.OrgId == t.OrgId && m.DlrCtrNo == ctr.DlrCtrNo && m.CancelMinutesStatus != "C"))
                return Results.BadRequest(new { error = "ErrHTC.DMS40_DlrCtr_CancelMinutes_Save_ExistCancelMinutesNoNotCancel", message = "Hợp đồng đã có biên bản hủy chưa hủy." });

            var ctrCarIds = await db.DmsDealerContractDtls.Where(l => l.OrgId == t.OrgId && l.DlrCtrNo == ctr.DlrCtrNo).Select(l => l.CarId).Distinct().ToListAsync();
            var vins = await db.CarVinMasters.Where(v => v.OrgId == t.OrgId && (ctrCarIds.Contains(v.VIN) || (v.CarId != null && ctrCarIds.Contains(v.CarId)))).Select(v => v.VIN).ToListAsync();
            var allKeys = ctrCarIds.Concat(vins).Distinct().ToList();

            if (await db.DeliveryOrderCars.AnyAsync(d => d.OrgId == t.OrgId && d.ConfirmStatus != "C"
                && (d.DlrCtrNo == ctr.DlrCtrNo || (d.CarId != null && allKeys.Contains(d.CarId)) || allKeys.Contains(d.Vin))))
                return Results.BadRequest(new { error = "ErrHTC.DMS40_DlrCtr_CancelMinutes_Save", message = "Hợp đồng/xe đã phát sinh lệnh giao (DeliveryOrder) chưa hủy." });

            if (await db.BankGuaranteeDtls.AnyAsync(g => g.OrgId == t.OrgId && g.GuaranteeDetailStatus != "C" && g.GuaranteeDetailStatus != "R"
                && (g.DlrCtrNo == ctr.DlrCtrNo || (g.CarId != null && allKeys.Contains(g.CarId)) || allKeys.Contains(g.VIN))))
                return Results.BadRequest(new { error = "ErrHTC.DMS40_DlrCtr_CancelMinutes_Save", message = "Hợp đồng/xe đang có bảo lãnh ngân hàng hiệu lực." });

            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var now = DateTime.Now;
            var seq = await db.DmsCancelMinutesSet.CountAsync(m => m.OrgId == t.OrgId && m.DlrCtrNo == ctr.DlrCtrNo) + 1;
            var no = string.IsNullOrWhiteSpace(dto.CancelMinutesNo) ? $"{ctr.DlrCtrNo}.{seq}" : dto.CancelMinutesNo.Trim().ToUpperInvariant();

            return await RunInTxAsync(db, async () =>
            {
                var m = new DmsCancelMinutes
                {
                    OrgId = t.OrgId,
                    CancelMinutesNo = no,
                    DlrCtrNo = ctr.DlrCtrNo,
                    DealerCode = ctr.DealerCode,
                    FileName = dto.FileName,
                    FilePath = dto.FilePath,
                    Remark = dto.Remark,
                    FlagIsDelete = "0",
                    CancelMinutesStatus = "NS",
                    DlrSignCcMnStatus = "P",
                    HTCSignCcMnStatus = "P",
                    CreateDTime = now,
                    CreateBy = who,
                    LUDTime = now,
                    LUBy = who,
                    LogLUDateTime = now,
                    LogLUBy = who
                };
                db.DmsCancelMinutesSet.Add(m);
                await db.SaveChangesAsync();
                return Results.Ok(new { m.CancelMinutesNo, m.DlrCtrNo, m.DealerCode, m.DlrSignCcMnStatus, m.HTCSignCcMnStatus, m.CancelMinutesStatus });
            });
        }).RequireAuthorization();

        app.MapPost("/api/sales/dms40-cancel-minutes/{no}/{action}", async (
            string no, string action, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            if (action is not ("dlr-approve" or "dlr-cancel" or "delete"))
                return Results.BadRequest(new { error = "ErrHTC.DMS40_DlrCtr_CancelMinutes_Save_InvalidValue", message = "Hành động phải là dlr-approve|dlr-cancel|delete." });

            var key = no.Trim().ToUpperInvariant();
            var m = await db.DmsCancelMinutesSet.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.CancelMinutesNo.ToUpper() == key);
            if (m == null)
                return Results.NotFound(new { error = "ErrHTC.DMS40_DlrCtr_CancelMinutes_CheckDB_DlrCtr_CancelMinutesNotFound", cancelMinutesNo = key });
            var denied = await SalesScopeHelper.CheckDealerAccessAsync(user, db, t.OrgId, m.DealerCode);
            if (denied != null) return denied;

            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var now = DateTime.Now;

            if (action == "delete")
            {
                if (m.DlrSignCcMnStatus != "P" || m.HTCSignCcMnStatus != "P" || m.CancelMinutesStatus != "NS")
                    return Results.BadRequest(new { error = "ErrHTC.DMS40_DlrCtr_CancelMinutes_Save_InvalidDlrSignCcMnStatus", message = "Trạng thái biên bản không hợp lệ để xóa (đòi P / P / NS)." });
                return await RunInTxAsync(db, async () =>
                {
                    db.DmsCancelMinutesSet.Remove(m);
                    await db.SaveChangesAsync();
                    return Results.Ok(new { cancelMinutesNo = m.CancelMinutesNo, deleted = 1 });
                });
            }

            return await RunInTxAsync(db, async () =>
            {
                if (action == "dlr-approve")
                {
                    if (m.DlrSignCcMnStatus != "P" || m.HTCSignCcMnStatus != "P" || m.CancelMinutesStatus != "NS")
                        return Results.BadRequest(new { error = "ErrHTC.DMS40_DlrCtr_CancelMinutes_DlrApprove_InvalidValue", message = "Chỉ ký đại lý khi P / P / NS." });
                    m.DlrSignCcMnStatus = "A";
                    m.DlrApprDTime = now; m.DlrApprBy = who;
                }
                else // dlr-cancel
                {
                    if (m.DlrSignCcMnStatus != "A" || m.HTCSignCcMnStatus != "P" || m.CancelMinutesStatus != "NS")
                        return Results.BadRequest(new { error = "ErrHTC.DMS40_DlrCtr_CancelMinutes_DlrCancel_InvalidValue", message = "Chỉ hủy biên bản khi Dlr='A', HTC='P', Status='NS'." });
                    m.DlrSignCcMnStatus = "C";
                    m.CancelMinutesStatus = "C";
                    m.CancelDTime = now; m.CancelBy = who;
                }

                m.LUDTime = now; m.LUBy = who;
                m.LogLUDateTime = now; m.LogLUBy = who;
                await db.SaveChangesAsync();
                return Results.Ok(new { m.CancelMinutesNo, m.DlrSignCcMnStatus, m.HTCSignCcMnStatus, m.CancelMinutesStatus });
            });
        }).RequireAuthorization();

        // =========================================================================
        // 9. FrmMngDocReqDealer — Quản lý đề nghị hồ sơ xe (Đại lý)
        // =========================================================================
        app.MapGet("/api/sales/doc-req-dealer", async (
            AppDbContext db, ITenantContext t, ClaimsPrincipal user,
            string? drListCode, string? drListStatus, DateTime? createdDateFrom, DateTime? createdDateTo,
            string? carId, string? vin, string? dealerCode, string? bankCode) =>
        {
            var (scopeDenied, dcFilter) = await SalesScopeHelper.ScopeDealerFilterAsync(user, db, t.OrgId, dealerCode);
            if (scopeDenied != null) return scopeDenied;

            var q = db.CarDocRequests.Where(r => r.OrgId == t.OrgId && r.TypeCRR != "DEALERTCG");
            if (!string.IsNullOrWhiteSpace(drListCode))
            {
                var k = $"%{LikeEsc(drListCode.Trim())}%";
                q = q.Where(r => EF.Functions.Like(r.RequestNo, k, "\\"));
            }
            if (!string.IsNullOrWhiteSpace(drListStatus))
            {
                var st = drListStatus.Trim().ToUpperInvariant();
                q = q.Where(r => r.Status == st);
            }
            if (dcFilter != null)
            {
                q = q.Where(r => r.DealerCode == dcFilter);
            }
            if (createdDateFrom.HasValue) q = q.Where(r => r.CreatedAt >= createdDateFrom.Value.Date);
            if (createdDateTo.HasValue) q = q.Where(r => r.CreatedAt <= createdDateTo.Value.Date.AddDays(1).AddSeconds(-1));

            // Lọc theo VIN / CarId / BankCode trên IQueryable TRƯỚC .Take(300)
            if (!string.IsNullOrWhiteSpace(vin) || !string.IsNullOrWhiteSpace(carId) || !string.IsNullOrWhiteSpace(bankCode))
            {
                var vinPat = !string.IsNullOrWhiteSpace(vin) ? $"%{LikeEsc(vin.Trim())}%" : null;
                var cidPat = !string.IsNullOrWhiteSpace(carId) ? $"%{LikeEsc(carId.Trim())}%" : null;
                var bankUp = !string.IsNullOrWhiteSpace(bankCode) ? bankCode.Trim().ToUpperInvariant() : null;
                var matchedReqIds = from d in db.CarDocRequestCars.Where(x => x.OrgId == t.OrgId)
                                    where db.CarVinMasters.Any(cv => cv.OrgId == t.OrgId
                                        && (cv.VIN == d.CarId || cv.CarId == d.CarId)
                                        && (vinPat == null || EF.Functions.Like(cv.VIN, vinPat, "\\"))
                                        && (cidPat == null || EF.Functions.Like(cv.CarId ?? cv.VIN, cidPat, "\\"))
                                        && (bankUp == null || ((cv.HandOverBankCode != null && cv.HandOverBankCode.ToUpper() == bankUp)
                                            || (cv.MortageBankCode != null && cv.MortageBankCode.ToUpper() == bankUp))))
                                       || (bankUp == null
                                           && !db.CarVinMasters.Any(cv => cv.OrgId == t.OrgId && (cv.VIN == d.CarId || cv.CarId == d.CarId))
                                           && (vinPat == null || EF.Functions.Like(d.CarId, vinPat, "\\"))
                                           && (cidPat == null || EF.Functions.Like(d.CarId, cidPat, "\\")))
                                    select d.RequestId;
                q = q.Where(r => matchedReqIds.Contains(r.Id));
            }

            var heads = await q.OrderByDescending(r => r.Id).Take(300).AsNoTracking().ToListAsync();
            var headIds = heads.Select(h => h.Id).ToList();
            var dtls = await db.CarDocRequestCars.Where(c => c.OrgId == t.OrgId && headIds.Contains(c.RequestId)).AsNoTracking().ToListAsync();

            var carKeys = dtls.Select(c => c.CarId).Distinct().ToList();
            var cars = await db.CarVinMasters.Where(v => v.OrgId == t.OrgId && (carKeys.Contains(v.VIN) || (v.CarId != null && carKeys.Contains(v.CarId)))).AsNoTracking().ToListAsync();

            var finalIds = heads.Select(h => h.Id).ToHashSet();
            var pmtMap = await ComputePaymentTotalsWave2Async(db, t.OrgId, carKeys, new[] { "A", "F" }, false);
            var specs = (await db.CarSpecs.Where(s => s.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(s => s.SpecCode).ToDictionary(g => g.Key, g => g.First().SpecDesc ?? "");
            var colors = await db.MstCarColors.Where(c => c.OrgId == t.OrgId).AsNoTracking().ToListAsync();

            var masters = heads.Select((h, i) => new
            {
                index = i + 1,
                drListCode = h.RequestNo,
                h.DealerCode,
                h.TypeCRR,
                createdDate = h.CreatedAt,
                drListStatus = h.Status,
                h.ApprovedDate1,
                h.ApprovedBy1,
                h.ApprovedDate2,
                h.ApprovedBy2,
                h.ReceivedPerson,
                h.ReceivedAddress
            }).ToList();

            var detailsOut = dtls.Where(d => finalIds.Contains(d.RequestId)).Select(d =>
            {
                var h = heads.First(x => x.Id == d.RequestId);
                var cv = cars.FirstOrDefault(v => string.Equals(v.VIN, d.CarId, StringComparison.OrdinalIgnoreCase) || string.Equals(v.CarId, d.CarId, StringComparison.OrdinalIgnoreCase));
                var price = cv?.UnitPriceActual ?? 0m;
                var paid = pmtMap.GetValueOrDefault(cv?.CarId ?? d.CarId, pmtMap.GetValueOrDefault(d.CarId, 0m));
                var pmtPct = price > 0 ? Math.Round(paid * 100m / price, 2) : 0m;
                var col = cv != null ? colors.FirstOrDefault(x => x.ModelCode == cv.ModelCode && x.ColorCode == cv.ColorCode) : null;
                return new
                {
                    drListCode = h.RequestNo,
                    soCode = cv?.SOCode ?? "",
                    carId = cv?.CarId ?? d.CarId,
                    vin = cv?.VIN ?? d.CarId,
                    engineNo = cv?.EngineNo ?? "",
                    modelCode = cv?.ModelCode ?? "",
                    specCode = cv?.SpecCode ?? "",
                    description = cv?.SpecCode != null ? specs.GetValueOrDefault(cv.SpecCode) ?? "" : "",
                    colorCode = cv?.ColorCode ?? "",
                    colorNameVN = col != null ? $"{col.ColorExtNameVN}/{col.ColorIntNameVN}" : "",
                    drDtlStatus = d.DRDtlStatus ?? h.Status,
                    unitPriceActual = price,
                    paymentPercent = pmtPct,
                    bankCode = cv?.HandOverBankCode ?? cv?.MortageBankCode ?? "",
                    declarationNo = cv?.DeclarationNo ?? "",
                    coDate = cv?.CODate,
                    mortageEndDate = cv?.MortageEndDate,
                    drFullDocDate = cv?.DRFullDocDate,
                    documentsStatus = cv?.DocumentsStatus ?? "",
                    customsClearanceDate = cv?.CustomsClearanceDate,
                    billNo = cv?.BillNo ?? "",
                    statusMortageEnd = cv?.StatusMortageEnd ?? "",
                    d.Remark
                };
            }).ToList();

            return Results.Ok(new { count = masters.Count, items = masters, details = detailsOut });
        }).RequireAuthorization();

        app.MapPost("/api/sales/doc-req-dealer/{no}/approve1", async (
            string no, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            var htcDenied = await SalesScopeHelper.CheckHTCDirectAsync(user, db, t.OrgId);
            if (htcDenied != null) return htcDenied;

            var key = no.Trim().ToUpperInvariant();
            var r = await db.CarDocRequests.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.RequestNo == key);
            if (r == null)
                return Results.NotFound(new { error = "ErrHTC.CommonAppData_DocReqNotFound", requestNo = key });
            if (r.Status != "P")
                return Results.BadRequest(new { error = "ErrHTC.CommonAppData_DRListStatusNotMatched", message = $"Đề nghị đang '{r.Status}', chỉ duyệt cấp 1 khi 'P'." });

            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var now = DateTime.Now;
            var isNormal = string.Equals(r.TypeCRR, "NORMAL", StringComparison.OrdinalIgnoreCase);
            return await RunInTxAsync(db, async () =>
            {
                r.ApprovedDate1 = now; r.ApprovedBy1 = who;
                if (isNormal) { r.Status = "A2"; r.ApprovedDate2 = now; r.ApprovedBy2 = who; }
                else r.Status = "A1";

                var lines = await db.CarDocRequestCars.Where(x => x.OrgId == t.OrgId && x.RequestId == r.Id).ToListAsync();
                foreach (var l in lines)
                {
                    l.DRDtlStatus = r.Status;
                    l.ApprovedDate1 = now; l.ApprovedBy1 = who;
                    if (isNormal) { l.ApprovedDate2 = now; l.ApprovedBy2 = who; }
                    l.LogLUDateTime = now; l.LogLUBy = who;
                }
                await db.SaveChangesAsync();
                return Results.Ok(new { drListCode = r.RequestNo, status = r.Status, r.TypeCRR, lines = lines.Count });
            });
        }).RequireAuthorization();

        app.MapPost("/api/sales/doc-req-dealer/{no}/cancel", async (
            string no, SalesDocReqActionDto? dto, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            var key = no.Trim().ToUpperInvariant();
            var r = await db.CarDocRequests.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.RequestNo == key);
            if (r == null)
                return Results.NotFound(new { error = "ErrHTC.CommonAppData_DocReqNotFound", requestNo = key });
            var denied = await SalesScopeHelper.CheckDealerAccessAsync(user, db, t.OrgId, r.DealerCode);
            if (denied != null) return denied;
            if (r.Status != "P")
                return Results.BadRequest(new { error = "ErrHTC.CommonAppData_DRListStatusNotMatched", message = "Chỉ hủy được đề nghị đang chờ duyệt (P)." });

            var lines = await db.CarDocRequestCars.Where(x => x.OrgId == t.OrgId && x.RequestId == r.Id).ToListAsync();
            var vins = lines.Select(x => x.CarId).ToList();

            if (string.Equals(r.TypeCRR, "NORMAL", StringComparison.OrdinalIgnoreCase))
            {
                var specialIds = db.CarDocRequests.Where(h => h.OrgId == t.OrgId && h.Id != r.Id && h.TypeCRR == "SPECIAL" && h.Status != "R" && h.Status != "C").Select(h => h.Id);
                var blk = await db.CarDocRequestCars.Where(c => c.OrgId == t.OrgId && vins.Contains(c.CarId) && specialIds.Contains(c.RequestId)).Select(c => c.CarId).FirstOrDefaultAsync();
                if (blk != null)
                    return Results.BadRequest(new { error = "ErrHTC.CarDocReqListCancel_ExistAnotherSpecial", message = $"Xe {blk} còn đề nghị SPECIAL chưa hủy." });
            }

            if (await db.ReqRedeemDtls.AnyAsync(x => x.OrgId == t.OrgId && x.VIN != null && vins.Contains(x.VIN) && x.DRListCode == key && x.DMReqDtlStatus != "R" && x.DMReqDtlStatus != "C"))
                return Results.BadRequest(new { error = "ErrHTC.CarDocReqListCancel_ExistRedeem", message = "Đã tồn tại đề nghị giải chấp cho xe trong danh sách." });
            if (await db.ReqInvoiceDtls.AnyAsync(x => x.OrgId == t.OrgId && x.VIN != null && vins.Contains(x.VIN) && x.RDReqIvDtlStatus != "R" && x.RDReqIvDtlStatus != "C"))
                return Results.BadRequest(new { error = "ErrHTC.CarDocReqListCancel_ExistRDInvoice", message = "Đã tồn tại đề nghị hóa đơn giải chấp cho xe trong danh sách." });

            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var now = DateTime.Now;
            return await RunInTxAsync(db, async () =>
            {
                r.Status = "C";
                foreach (var l in lines)
                {
                    l.DRDtlStatus = "C"; l.CancelDate = now; l.CancelBy = who;
                    if (dto?.Remark != null) l.Remark = dto.Remark.Trim();
                    l.LogLUDateTime = now; l.LogLUBy = who;
                }
                await db.SaveChangesAsync();
                return Results.Ok(new { drListCode = r.RequestNo, status = r.Status, carsCancelled = lines.Count });
            });
        }).RequireAuthorization();

        app.MapPost("/api/sales/doc-req-dealer/{no}/delete", async (
            string no, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            var key = no.Trim().ToUpperInvariant();
            var r = await db.CarDocRequests.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.RequestNo == key && x.TypeCRR != "DEALERTCG");
            if (r == null)
                return Results.Ok(new { drListCode = key, deleted = 0 });
            var denied = await SalesScopeHelper.CheckDealerAccessAsync(user, db, t.OrgId, r.DealerCode);
            if (denied != null) return denied;
            if (r.Status != "P")
                return Results.BadRequest(new { error = "ErrHTC.CommonAppData_DRListStatusNotMatched", message = $"Đề nghị đang '{r.Status}', chỉ xóa master khi đang chờ duyệt (P)." });

            return await RunInTxAsync(db, async () =>
            {
                var lines = await db.CarDocRequestCars.Where(x => x.OrgId == t.OrgId && x.RequestId == r.Id).ToListAsync();
                db.CarDocRequestCars.RemoveRange(lines);
                db.CarDocRequests.Remove(r);
                await db.SaveChangesAsync();
                return Results.Ok(new { drListCode = r.RequestNo, deleted = 1, deletedCars = lines.Count });
            });
        }).RequireAuthorization();

        app.MapPost("/api/sales/doc-req-dealer/{no}/cars/cancel", async (
            string no, SalesDocReqCarsActionDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            var key = no.Trim().ToUpperInvariant();
            var vins = (dto.Vins ?? new List<string>()).Where(v => !string.IsNullOrWhiteSpace(v))
                .Select(v => v.Trim().ToUpperInvariant()).Distinct().ToList();
            if (vins.Count == 0)
                return Results.BadRequest(new { error = "ErrHTC.CarDocReqDtlCancel_TblVINTblNotFound", message = "Chưa chọn xe để hủy." });

            var r = await db.CarDocRequests.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.RequestNo == key);
            if (r == null)
                return Results.NotFound(new { error = "ErrHTC.CommonAppData_DocReqNotFound", requestNo = key });
            var denied = await SalesScopeHelper.CheckDealerAccessAsync(user, db, t.OrgId, r.DealerCode);
            if (denied != null) return denied;

            var allLines = await db.CarDocRequestCars.Where(x => x.OrgId == t.OrgId && x.RequestId == r.Id).ToListAsync();
            var lines = allLines.Where(x => vins.Contains(x.CarId)).ToList();
            foreach (var vin in vins)
            {
                var line = lines.FirstOrDefault(x => x.CarId == vin);
                if (line == null)
                    return Results.BadRequest(new { error = "ErrHTC.CommonAppData_Car_DocReqDtlNotFound", message = $"Xe {vin} không thuộc đề nghị {key}." });

                if (string.Equals(r.TypeCRR, "NORMAL", StringComparison.OrdinalIgnoreCase))
                {
                    var spIds = db.CarDocRequests.Where(h => h.OrgId == t.OrgId && h.Id != r.Id && h.TypeCRR != "NORMAL" && h.Status != "R" && h.Status != "C").Select(h => h.Id);
                    if (await db.CarDocRequestCars.AnyAsync(c => c.OrgId == t.OrgId && c.CarId == vin && c.DRDtlStatus != "R" && c.DRDtlStatus != "C" && spIds.Contains(c.RequestId)))
                        return Results.BadRequest(new { error = "ErrHTC.CarDocReqDtlCancel_ExistAnotherSpecial", message = $"Xe {vin} còn đề nghị SPECIAL." });
                }

                if (await db.VatInvoiceCars.AnyAsync(x => x.OrgId == t.OrgId && x.VIN == vin)
                    || await db.VatTcgInvoiceDetails.AnyAsync(x => x.OrgId == t.OrgId && x.VIN == vin))
                    return Results.BadRequest(new { error = "ErrHTC.CarDocReqDtlCancel_ExistInvoice", message = $"Xe {vin} đã có hóa đơn." });

                if (await db.ReqRedeemDtls.AnyAsync(x => x.OrgId == t.OrgId && x.VIN == vin && x.DRListCode == key && x.DMReqDtlStatus != "R" && x.DMReqDtlStatus != "C"))
                    return Results.BadRequest(new { error = "ErrHTC.CarDocReqDtlCancel_ExistRedeem", message = $"Xe {vin} đã có đề nghị giải chấp." });

                if (await db.ReqInvoiceDtls.AnyAsync(x => x.OrgId == t.OrgId && x.VIN == vin && x.RDReqIvDtlStatus != "R" && x.RDReqIvDtlStatus != "C"))
                    return Results.BadRequest(new { error = "ErrHTC.CarDocReqDtlCancel_ExistRDInvoice", message = $"Xe {vin} đã có đề nghị hóa đơn giải chấp." });
            }

            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var now = DateTime.Now;
            return await RunInTxAsync(db, async () =>
            {
                foreach (var l in lines)
                {
                    l.DRDtlStatus = "C"; l.CancelDate = now; l.CancelBy = who;
                    if (dto.Remark != null) l.Remark = dto.Remark.Trim();
                    l.LogLUDateTime = now; l.LogLUBy = who;
                }
                if (allLines.Count > 0 && allLines.All(x => x.DRDtlStatus == "C"))
                    r.Status = "C";

                await db.SaveChangesAsync();
                return Results.Ok(new { drListCode = key, headerStatus = r.Status, cancelled = lines.Count, vins });
            });
        }).RequireAuthorization();

        app.MapPost("/api/sales/doc-req-dealer/{no}/cars/delete", async (
            string no, SalesDocReqCarsActionDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            var key = no.Trim().ToUpperInvariant();
            var vins = (dto.Vins ?? new List<string>()).Where(v => !string.IsNullOrWhiteSpace(v))
                .Select(v => v.Trim().ToUpperInvariant()).Distinct().ToList();
            if (vins.Count == 0)
                return Results.BadRequest(new { error = "ErrHTC.CarDocReqDtlCancel_TblVINTblNotFound", message = "Chưa chọn xe để xóa." });

            var r = await db.CarDocRequests.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.RequestNo == key);
            if (r == null)
                return Results.NotFound(new { error = "ErrHTC.CommonAppData_DocReqNotFound", requestNo = key });
            var denied = await SalesScopeHelper.CheckDealerAccessAsync(user, db, t.OrgId, r.DealerCode);
            if (denied != null) return denied;
            if (r.Status is not ("P" or "A1" or "A2" or "F"))
                return Results.BadRequest(new { error = "ErrHTC.CommonAppData_DRListStatusNotMatched", message = $"Trạng thái đề nghị '{r.Status}' không hợp lệ để xóa chi tiết." });

            var lines = await db.CarDocRequestCars.Where(x => x.OrgId == t.OrgId && x.RequestId == r.Id && vins.Contains(x.CarId)).ToListAsync();
            foreach (var vin in vins)
            {
                var line = lines.FirstOrDefault(x => x.CarId == vin);
                if (line == null)
                    return Results.BadRequest(new { error = "ErrHTC.CommonAppData_Car_DocReqDtlNotFound", message = $"Xe {vin} không thuộc đề nghị {key}." });
                if (line.DRDtlStatus != "C")
                    return Results.BadRequest(new { error = "ErrHTC.CarDocReqDetailDelete_DRDtlStatusInValid", message = $"Chỉ xóa được dòng đã hủy (C), dòng {vin} đang ở '{line.DRDtlStatus}'." });
                if (await db.VatInvoiceCars.AnyAsync(x => x.OrgId == t.OrgId && x.VIN == vin)
                    || await db.VatTcgInvoiceDetails.AnyAsync(x => x.OrgId == t.OrgId && x.VIN == vin))
                    return Results.BadRequest(new { error = "ErrHTC.CarDocReqDtlDelete_ExistInvoice", message = $"Xe {vin} đã có hóa đơn." });
                if (await db.ReqRedeemDtls.AnyAsync(x => x.OrgId == t.OrgId && x.VIN == vin && x.DRListCode == key && x.DMReqDtlStatus != "R" && x.DMReqDtlStatus != "C"))
                    return Results.BadRequest(new { error = "ErrHTC.Car_DocReqDtlDelete_ExistRedeem", message = $"Xe {vin} đã có đề nghị giải chấp." });
                if (await db.ReqInvoiceDtls.AnyAsync(x => x.OrgId == t.OrgId && x.VIN == vin && x.RDReqIvDtlStatus != "R" && x.RDReqIvDtlStatus != "C"))
                    return Results.BadRequest(new { error = "ErrHTC.Car_DocReqDtlDelete_ExistRDInvoice", message = $"Xe {vin} đã có đề nghị hóa đơn." });
            }

            return await RunInTxAsync(db, async () =>
            {
                db.CarDocRequestCars.RemoveRange(lines);
                await db.SaveChangesAsync();
                var remain = await db.CarDocRequestCars.CountAsync(x => x.OrgId == t.OrgId && x.RequestId == r.Id);
                var headerDeleted = false;
                if (remain == 0) { db.CarDocRequests.Remove(r); await db.SaveChangesAsync(); headerDeleted = true; }
                return Results.Ok(new { drListCode = key, deleted = lines.Count, remainingCars = remain, headerDeleted });
            });
        }).RequireAuthorization();

        // =========================================================================
        // 10. FrmMngDocReqDealerTCG — Quản lý đề nghị giấy tờ xe TCG (Đại lý)
        // =========================================================================
        app.MapGet("/api/sales/doc-req-dealer-tcg", async (
            AppDbContext db, ITenantContext t, ClaimsPrincipal user,
            string? drListCode, string? drListStatus, DateTime? createdDateFrom, DateTime? createdDateTo,
            string? carId, string? vin) =>
        {
            var scope = await SalesScopeHelper.ResolveDealerScopeAsync(user, db, t.OrgId);
            var q = db.DocReqs.Where(x => x.OrgId == t.OrgId && x.TypeCRR == "DEALERTCG");
            if (scope != null)
                q = q.Where(x => x.DealerCode == scope);
            if (!string.IsNullOrWhiteSpace(drListCode))
            {
                var k = $"%{LikeEsc(drListCode.Trim())}%";
                q = q.Where(x => EF.Functions.Like(x.DocReqNo, k, "\\"));
            }
            if (!string.IsNullOrWhiteSpace(drListStatus))
            {
                var st = drListStatus.Trim().ToUpperInvariant();
                q = q.Where(x => x.Status == st);
            }
            if (createdDateFrom.HasValue) q = q.Where(x => x.CreatedAt >= createdDateFrom.Value.Date);
            if (createdDateTo.HasValue) q = q.Where(x => x.CreatedAt <= createdDateTo.Value.Date.AddDays(1).AddSeconds(-1));

            // Lọc VIN / CarId trên IQueryable TRƯỚC .Take(300)
            if (!string.IsNullOrWhiteSpace(vin) || !string.IsNullOrWhiteSpace(carId))
            {
                var vinPat = !string.IsNullOrWhiteSpace(vin) ? $"%{LikeEsc(vin.Trim())}%" : null;
                var cidPat = !string.IsNullOrWhiteSpace(carId) ? $"%{LikeEsc(carId.Trim())}%" : null;
                var matchedIds = from d in db.DocReqCars.Where(x => x.OrgId == t.OrgId)
                                 where (vinPat == null || EF.Functions.Like(d.Vin, vinPat, "\\"))
                                    && (cidPat == null
                                        || (d.CarId != null && EF.Functions.Like(d.CarId, cidPat, "\\"))
                                        || db.CarVinMasters.Any(v => v.OrgId == t.OrgId && v.VIN == d.Vin && v.CarId != null && EF.Functions.Like(v.CarId, cidPat, "\\"))
                                        || (d.CarId == null && EF.Functions.Like(d.Vin, cidPat, "\\")))
                                 select d.DocReqId;
                q = q.Where(x => matchedIds.Contains(x.Id));
            }

            var heads = await q.OrderByDescending(x => x.Id).Take(300).AsNoTracking().ToListAsync();
            var headIds = heads.Select(h => h.Id).ToList();
            var dtls = await db.DocReqCars.Where(c => c.OrgId == t.OrgId && headIds.Contains(c.DocReqId)).AsNoTracking().ToListAsync();
            var vinKeys = dtls.Select(c => c.Vin).Distinct().ToList();
            var cars = await db.CarVinMasters.Where(v => v.OrgId == t.OrgId && vinKeys.Contains(v.VIN)).AsNoTracking().ToListAsync();

            var finalIds = heads.Select(h => h.Id).ToHashSet();
            var carIdsForPmt = dtls.Select(d => d.CarId ?? d.Vin).Distinct().ToList();
            var pmtMap = await ComputePaymentTotalsWave2Async(db, t.OrgId, carIdsForPmt, new[] { "A", "F" }, false);
            var depMap = await ComputePaymentTotalsWave2Async(db, t.OrgId, carIdsForPmt, new[] { "A", "F" }, true);

            var masters = heads.Select((h, i) => new
            {
                index = i + 1,
                drListCode = h.DocReqNo,
                h.DealerCode,
                createdDate = h.CreatedAt,
                drListStatus = h.Status,
                h.ApprovedDate2,
                h.ApprovedBy2
            }).ToList();

            var detailsOut = dtls.Where(d => finalIds.Contains(d.DocReqId)).Select(d =>
            {
                var h = heads.First(x => x.Id == d.DocReqId);
                var cv = cars.FirstOrDefault(v => v.VIN == d.Vin);
                var price = d.UnitPriceActual ?? cv?.UnitPriceActual ?? 0m;
                var cid = d.CarId ?? cv?.CarId ?? d.Vin;
                var paid = pmtMap.GetValueOrDefault(cid, pmtMap.GetValueOrDefault(d.Vin, 0m));
                var depPaid = depMap.GetValueOrDefault(cid, depMap.GetValueOrDefault(d.Vin, 0m));
                var pmtPct = price > 0 ? Math.Round(paid * 100m / price, 2) : 0m;
                var depPct = price > 0 ? Math.Round(depPaid * 100m / price, 2) : 0m;
                return new
                {
                    drListCode = h.DocReqNo,
                    soCode = d.SoCode ?? cv?.SOCode ?? "",
                    carId = cid,
                    vin = d.Vin,
                    engineNo = d.EngineNo ?? cv?.EngineNo ?? "",
                    modelCode = d.ModelCode ?? cv?.ModelCode ?? "",
                    description = d.Description ?? "",
                    colorCode = d.ColorCode ?? cv?.ColorCode ?? "",
                    colorNameVN = d.ColorNameVN ?? "",
                    drDtlStatus = d.DRDtlStatus,
                    amountTotal = d.AmountTotal,
                    amountNeg = d.AmountNeg ?? 0m,
                    paymentPercent = pmtPct,
                    paymentDepositPercent = depPct,
                    bankCode = d.BankCode ?? cv?.HandOverBankCode ?? "",
                    declarationNo = d.DeclarationNo ?? cv?.DeclarationNo ?? "",
                    coDate = d.CODate ?? cv?.CODate,
                    drFullDocDate = d.DRFullDocDate ?? cv?.DRFullDocDate,
                    documentsStatus = d.DocumentsStatus ?? cv?.DocumentsStatus ?? "",
                    d.Remark
                };
            }).ToList();

            return Results.Ok(new { count = masters.Count, items = masters, details = detailsOut });
        }).RequireAuthorization();

        app.MapPost("/api/sales/doc-req-dealer-tcg/{no}/cars/delete", async (
            string no, SalesDocReqCarsActionDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            var key = no.Trim().ToUpperInvariant();
            var vins = (dto.Vins ?? new List<string>()).Where(v => !string.IsNullOrWhiteSpace(v))
                .Select(v => v.Trim().ToUpperInvariant()).Distinct().ToList();
            if (vins.Count == 0)
                return Results.BadRequest(new { error = "ErrHTC.Car_DocReqTCGDtlDelete_ByDealer_TableDetailBeBlank", message = "Chưa chọn xe để xóa." });
            var dup = vins.GroupBy(v => v).FirstOrDefault(g => g.Count() > 1);
            if (dup != null)
                return Results.BadRequest(new { error = "ErrHTC.Car_DocReqTCGDtlDelete_ByDealer_DuplicateKeyDetail", message = $"VIN '{dup.Key}' bị trùng." });

            var d = await db.DocReqs.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DocReqNo == key && x.TypeCRR == "DEALERTCG");
            if (d == null)
                return Results.NotFound(new { error = "ErrHTC.CommonAppData_Car_DocReqDtlNotFound", requestNo = key });
            var denied = await SalesScopeHelper.CheckDealerAccessAsync(user, db, t.OrgId, d.DealerCode);
            if (denied != null) return denied;
            if (d.Status != "P")
                return Results.BadRequest(new { error = "ErrHTC.CommonAppData_Car_DocReqDtl_DRDtlStatusNotMatched", message = $"Đề nghị TCG đang '{d.Status}', chỉ xóa khi đang chờ duyệt (P)." });

            var lines = await db.DocReqCars.Where(x => x.OrgId == t.OrgId && x.DocReqId == d.Id && vins.Contains(x.Vin)).ToListAsync();
            foreach (var vin in vins)
            {
                var line = lines.FirstOrDefault(x => x.Vin == vin);
                if (line == null)
                    return Results.BadRequest(new { error = "ErrHTC.CommonAppData_Car_DocReqDtlNotFound", message = $"Xe {vin} không thuộc đề nghị TCG {key}." });
                if (line.DRDtlStatus != "P")
                    return Results.BadRequest(new { error = "ErrHTC.CommonAppData_Car_DocReqDtl_DRDtlStatusNotMatched", message = $"Xe {vin} đang ở '{line.DRDtlStatus}', chỉ xóa dòng đang chờ duyệt (P)." });
            }

            return await RunInTxAsync(db, async () =>
            {
                db.DocReqCars.RemoveRange(lines);
                await db.SaveChangesAsync();

                var remain = await db.DocReqCars.CountAsync(x => x.OrgId == t.OrgId && x.DocReqId == d.Id);
                var headerDeleted = false;
                if (remain == 0)
                {
                    db.DocReqs.Remove(d);
                    await db.SaveChangesAsync();
                    headerDeleted = true;
                }
                return Results.Ok(new { drListCode = key, deleted = lines.Count, remainingCars = remain, headerDeleted });
            });
        }).RequireAuthorization();

        // =========================================================================
        // 11. FrmMngHMCOrder — Quản lý đặt hàng HMC (Ord_POCommand / Ord_POCommandDetail)
        // =========================================================================
        app.MapGet("/api/sales/hmc-orders", async (
            AppDbContext db, ITenantContext t, ClaimsPrincipal user,
            string? poCmdCode, string? orderMonthFrom, string? orderMonthTo, string? flagActive) =>
        {
            var htcDenied = await SalesScopeHelper.CheckHTCDirectAsync(user, db, t.OrgId);
            if (htcDenied != null) return htcDenied;
            var q = db.POCommands.Where(o => o.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(poCmdCode))
            {
                var k = $"%{LikeEsc(poCmdCode.Trim())}%";
                q = q.Where(o => EF.Functions.Like(o.PoCmdCode, k, "\\"));
            }
            if (!string.IsNullOrWhiteSpace(flagActive))
                q = q.Where(o => o.FlagActive == flagActive.Trim());

            var allHeads = await q.OrderByDescending(o => o.Id).AsNoTracking().ToListAsync();
            if (!string.IsNullOrWhiteSpace(orderMonthFrom))
            {
                var mf = orderMonthFrom.Trim();
                allHeads = allHeads.Where(o => string.Compare(o.OrderMonth ?? "", mf, StringComparison.Ordinal) >= 0).ToList();
            }
            if (!string.IsNullOrWhiteSpace(orderMonthTo))
            {
                var mt = orderMonthTo.Trim();
                allHeads = allHeads.Where(o => string.Compare(o.OrderMonth ?? "", mt, StringComparison.Ordinal) <= 0).ToList();
            }
            var heads = allHeads.Take(300).ToList();
            var ids = heads.Select(h => h.Id).ToList();
            var lines = await db.POCommandLines.Where(l => l.OrgId == t.OrgId && ids.Contains(l.PoCmdId)).AsNoTracking().ToListAsync();
            var specs = (await db.CarSpecs.Where(s => s.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(s => s.SpecCode).ToDictionary(g => g.Key, g => g.First().SpecDesc ?? "");
            var colors = await db.MstCarColors.Where(c => c.OrgId == t.OrgId).AsNoTracking().ToListAsync();

            var items = heads.Select((o, i) => new
            {
                index = i + 1,
                o.PoCmdCode,
                o.OrderMonth,
                o.ProductionMonth,
                o.ExpectedMonth,
                o.FlagActive,
                o.CreatedDate,
                o.CreatedBy,
                lineCount = lines.Count(l => l.PoCmdId == o.Id),
                totalQty = lines.Where(l => l.PoCmdId == o.Id).Sum(l => l.Quantity)
            }).ToList();

            var details = lines.Select(l =>
            {
                var h = heads.First(x => x.Id == l.PoCmdId);
                var col = colors.FirstOrDefault(c => c.ModelCode == l.ModelCode && c.ColorCode == l.ColorCode);
                var colorEn = col != null ? $"{col.ColorExtName}/{col.ColorIntName}" : (l.ColorCode ?? "");
                return new
                {
                    poCmdCode = h.PoCmdCode,
                    l.SpecCode,
                    specDesc = l.SpecDesc ?? specs.GetValueOrDefault(l.SpecCode) ?? "",
                    l.ModelCode,
                    l.ColorCode,
                    fieldCoupleColorEn = colorEn,
                    l.PortCode,
                    lcTemp = l.LCTemp,
                    l.Quantity,
                    l.PlantCode
                };
            }).ToList();

            return Results.Ok(new { count = items.Count, items, details });
        }).RequireAuthorization();

        app.MapPost("/api/sales/hmc-orders", async (
            SalesHmcOrderCreateDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            var htcDenied = await SalesScopeHelper.CheckHTCDirectAsync(user, db, t.OrgId);
            if (htcDenied != null) return htcDenied;

            var code = (dto.PoCmdCode ?? "").Trim().ToUpperInvariant();
            if (code.Length < 5)
                return Results.BadRequest(new { error = "ErrHTC.OrderPOCommandCreate_InvalidPOCommandCode", message = "Số đơn hàng HMC phải >= 5 ký tự." });
            if (await db.POCommands.AnyAsync(x => x.OrgId == t.OrgId && x.PoCmdCode == code))
                return Results.BadRequest(new { error = "ErrHTC.CommonAppData_OrdPOCommandCodeFound", message = $"Số đơn hàng '{code}' đã tồn tại." });

            var linesIn = (dto.Lines ?? new List<SalesHmcOrderLineDto>()).Where(l => !string.IsNullOrWhiteSpace(l.SpecCode)).ToList();
            if (linesIn.Count == 0)
                return Results.BadRequest(new { error = "ErrHTC.OrderPOCommandCreate_TableDetailBeBlank", message = "Chi tiết đơn hàng HMC trống." });

            var now = DateTime.Now;
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var orderMonth = string.IsNullOrWhiteSpace(dto.OrderMonth) ? now.ToString("yyyy-MM-01") : dto.OrderMonth.Trim();
            var prodMonth = now.AddMonths(1).ToString("yyyy-MM-01");
            var expMonth = now.AddMonths(2).ToString("yyyy-MM-01");

            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var built = new List<POCommandLine>();
            foreach (var l in linesIn)
            {
                if (l.Quantity < 0)
                    return Results.BadRequest(new { error = "ErrHTC.OrderPOCommandCreate_InvalidDetailQuantity", message = "Số lượng đặt không được âm." });

                var spec = l.SpecCode!.Trim().ToUpperInvariant();
                var sp = await db.CarSpecs.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.SpecCode == spec && x.FlagActive == "1");
                if (sp == null)
                    return Results.BadRequest(new { error = "ErrHTC.CommonAppData_MstSpecCodeNotFound", message = $"Không tìm thấy Spec '{spec}'." });

                var model = sp.ModelCode ?? "";
                var color = (l.ColorCode ?? "").Trim().ToUpperInvariant();
                if (!string.IsNullOrEmpty(color))
                {
                    var matchColor = await db.MstCarColors.AnyAsync(c => c.OrgId == t.OrgId && c.ModelCode == model && c.ColorCode == color && c.FlagActive == "1");
                    if (!matchColor)
                        return Results.BadRequest(new { error = "ErrHTC.OrderPOCommandCreate", message = $"Màu '{color}' không hợp lệ cho Model '{model}'." });
                }
                var lc = (l.LCTemp ?? "").Trim().ToUpperInvariant();
                var key = $"|{code}||{lc}||{spec}||{model}||{color}|";
                if (!seen.Add(key))
                    return Results.BadRequest(new { error = "ErrHTC.OrderPOCommandCreate_DuplicateKeyDetail", message = $"Trùng dòng đặt hàng: {spec}/{color}/{lc}." });

                built.Add(new POCommandLine
                {
                    OrgId = t.OrgId,
                    SpecCode = spec,
                    SpecDesc = sp.SpecDesc,
                    ModelCode = model,
                    ColorCode = color,
                    PortCode = l.PortCode,
                    PlantCode = l.PlantCode,
                    LCTemp = lc,
                    Quantity = l.Quantity,
                    LogLUDateTime = now,
                    LogLUBy = who
                });
            }

            return await RunInTxAsync(db, async () =>
            {
                var po = new POCommand
                {
                    OrgId = t.OrgId,
                    PoCmdCode = code,
                    OrderMonth = orderMonth,
                    ProductionMonth = prodMonth,
                    ExpectedMonth = expMonth,
                    FlagActive = "1",
                    Status = "Draft",
                    CreatedBy = who,
                    CreatedAt = now,
                    CreatedDate = now,
                    LogLUDateTime = now,
                    LogLUBy = who
                };
                db.POCommands.Add(po);
                await db.SaveChangesAsync();
                foreach (var b in built) { b.PoCmdId = po.Id; db.POCommandLines.Add(b); }
                await db.SaveChangesAsync();

                return Results.Ok(new { po.PoCmdCode, po.OrderMonth, po.FlagActive, lines = built.Count, totalQty = built.Sum(x => x.Quantity) });
            });
        }).RequireAuthorization();

        app.MapPost("/api/sales/hmc-orders/{code}/cancel", async (
            string code, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            var htcDenied = await SalesScopeHelper.CheckHTCDirectAsync(user, db, t.OrgId);
            if (htcDenied != null) return htcDenied;

            var key = code.Trim().ToUpperInvariant();
            var o = await db.POCommands.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.PoCmdCode == key);
            if (o == null)
                return Results.NotFound(new { error = "ErrHTC.CommonAppData_OrdPOCommandCodeNotFound", poCmdCode = key });
            if (o.FlagActive != "1")
                return Results.BadRequest(new { error = "ErrHTC.CommonAppData_OrdPOCommandStatusNotMatched", message = $"Đơn hàng '{key}' đã ngừng hiệu lực." });

            return await RunInTxAsync(db, async () =>
            {
                o.FlagActive = "0";
                o.LogLUDateTime = DateTime.Now;
                o.LogLUBy = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
                await db.SaveChangesAsync();
                return Results.Ok(new { o.PoCmdCode, o.FlagActive, o.LogLUDateTime, o.LogLUBy });
            });
        }).RequireAuthorization();

        // =========================================================================
        // 12. FrmMngOrderDealer — Quản lý đơn đặt hàng Đại lý (Ord_SalesOrder / Ord_SalesOrderDetail)
        // =========================================================================
        app.MapGet("/api/sales/order-dealers", async (
            AppDbContext db, ITenantContext t, ClaimsPrincipal user,
            string? soCode, string? soType, string? soStatus, string? dealerCode,
            DateTime? dateFrom, DateTime? dateTo) =>
        {
            var (scopeDenied, dcFilter) = await SalesScopeHelper.ScopeDealerFilterAsync(user, db, t.OrgId, dealerCode);
            if (scopeDenied != null) return scopeDenied;

            var q = db.SalesOrders.Where(o => o.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(soCode))
            {
                var k = $"%{LikeEsc(soCode.Trim())}%";
                q = q.Where(o => EF.Functions.Like(o.SoCode, k, "\\"));
            }
            if (!string.IsNullOrWhiteSpace(soType))
            {
                var tp = soType.Trim().ToUpperInvariant();
                if (tp == "P" || tp == "PLAN") q = q.Where(o => o.OrderType == "P" || o.OrderType == "Plan");
                else if (tp == "U" || tp == "UNPLAN") q = q.Where(o => o.OrderType == "U" || o.OrderType == "UnPlan");
                else q = q.Where(o => o.OrderType == soType.Trim());
            }
            if (!string.IsNullOrWhiteSpace(soStatus))
            {
                var st = soStatus.Trim().ToUpperInvariant();
                q = q.Where(o => o.Status == st);
            }
            if (dcFilter != null)
            {
                q = q.Where(o => o.DealerCode == dcFilter);
            }
            if (dateFrom.HasValue) q = q.Where(o => o.CreatedAt >= dateFrom.Value.Date);
            if (dateTo.HasValue) q = q.Where(o => o.CreatedAt <= dateTo.Value.Date.AddDays(1).AddSeconds(-1));

            var heads = await q.OrderByDescending(o => o.Id).Take(300).AsNoTracking().ToListAsync();
            var ids = heads.Select(h => h.Id).ToList();
            var lines = await db.SalesOrderLines.Where(l => l.OrgId == t.OrgId && ids.Contains(l.SalesOrderId)).AsNoTracking().ToListAsync();
            var models = (await db.CarModelStds.Where(m => m.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(m => m.ModelCode).ToDictionary(g => g.Key, g => g.First().ModelName ?? "");
            var specs = (await db.CarSpecs.Where(s => s.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(s => s.SpecCode).ToDictionary(g => g.Key, g => g.First());
            var colors = await db.MstCarColors.Where(c => c.OrgId == t.OrgId).AsNoTracking().ToListAsync();

            var items = heads.Select((o, i) => new
            {
                index = i + 1,
                o.SoCode,
                o.OrderType,
                o.PayType,
                o.DealerCode,
                dateCreated = o.CreatedDate ?? o.CreatedAt,
                soStatus = o.Status,
                o.ExpectedMonth,
                lineCount = lines.Count(l => l.SalesOrderId == o.Id),
                requestedQty = lines.Where(l => l.SalesOrderId == o.Id).Sum(l => l.RequestedQuantity),
                approvedQty = lines.Where(l => l.SalesOrderId == o.Id).Sum(l => l.ApprovedQuantity ?? 0)
            }).ToList();

            var details = lines.Select(l =>
            {
                var o = heads.First(x => x.Id == l.SalesOrderId);
                CarSpec? sp = l.SpecCode != null ? specs.GetValueOrDefault(l.SpecCode) : null;
                var col = colors.FirstOrDefault(c => c.ModelCode == l.ModelCode && c.ColorCode == l.ColorCode);
                return new
                {
                    soCode = o.SoCode,
                    l.ModelCode,
                    modelName = models.GetValueOrDefault(l.ModelCode) ?? "",
                    l.SpecCode,
                    specDesc = sp?.SpecDesc ?? "",
                    ocnCode = sp?.OCNCode ?? "",
                    l.ColorCode,
                    colorPairVn = col != null ? $"{col.ColorExtNameVN}/{col.ColorIntNameVN}" : (l.ColorCode ?? ""),
                    colorPairEn = col != null ? $"{col.ColorExtName}/{col.ColorIntName}" : (l.ColorCode ?? ""),
                    l.RequestedQuantity,
                    l.ApprovedQuantity,
                    l.ApprovedDate,
                    l.Remark,
                    l.DepositDutyEndDate
                };
            }).ToList();

            return Results.Ok(new { count = items.Count, items, details });
        }).RequireAuthorization();

        app.MapPost("/api/sales/order-dealers", async (
            SalesOrderDealerCreateDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            var dealer = (dto.DealerCode ?? "").Trim().ToUpperInvariant();
            if (string.IsNullOrEmpty(dealer))
                return Results.BadRequest(new { error = "ErrHTC.CommonAppData_MstDealerNotFound", message = "Cần mã đại lý." });
            var denied = await SalesScopeHelper.CheckDealerAccessAsync(user, db, t.OrgId, dealer);
            if (denied != null) return denied;
            if (!await db.Dealers.AnyAsync(d => d.OrgId == t.OrgId && d.DealerCode == dealer && d.FlagActive == "1"))
                return Results.BadRequest(new { error = "ErrHTC.CommonAppData_MstDealerNotFound", message = $"Đại lý '{dealer}' không tồn tại hoặc ngừng hoạt động." });

            var rawType = string.IsNullOrWhiteSpace(dto.OrderType) ? "P" : dto.OrderType.Trim();
            var type = rawType.ToUpperInvariant() switch
            {
                "P" or "PLAN" => "P",
                "U" or "UNPLAN" => "U",
                _ => ""
            };
            if (string.IsNullOrEmpty(type))
                return Results.BadRequest(new { error = "ErrHTC.OrderSOCreate", message = $"Loại đơn hàng '{rawType}' không hợp lệ (chỉ nhận P hoặc U)." });
            var linesIn = (dto.Lines ?? new List<SalesOrderDealerLineDto>()).Where(l => !string.IsNullOrWhiteSpace(l.ModelCode)).ToList();
            if (linesIn.Count == 0)
                return Results.BadRequest(new { error = "ErrHTC.OrderSOCreate_TableDetailBeBlank", message = "Đơn đặt hàng phải có ít nhất 1 dòng." });
            if (linesIn.Any(l => l.RequestedQuantity <= 0))
                return Results.BadRequest(new { error = "ErrHTC.OrderSOCreate_InvalidDetailRequestedQuantity", message = "Số lượng yêu cầu phải > 0." });
            if (linesIn.Any(l => (l.UnitPrice ?? 0m) < 1.0m))
                return Results.BadRequest(new { error = "ErrHTC.OrderSOCreate_InvalidDetailUnitPriceInit", message = "Đơn giá xe phải >= 1." });

            var dup = linesIn.GroupBy(l => $"{l.ModelCode?.Trim().ToUpperInvariant()}|{l.SpecCode?.Trim().ToUpperInvariant()}|{l.ColorCode?.Trim().ToUpperInvariant()}").FirstOrDefault(g => g.Count() > 1);
            if (dup != null)
                return Results.BadRequest(new { error = "ErrHTC.OrderSOCreate_DuplicateKeyDetail", message = $"Trùng dòng đơn hàng: {dup.Key}." });

            foreach (var l in linesIn)
            {
                var mCode = l.ModelCode!.Trim().ToUpperInvariant();
                var sCode = l.SpecCode?.Trim().ToUpperInvariant();
                var cCode = l.ColorCode?.Trim().ToUpperInvariant();
                var specOk = string.IsNullOrEmpty(sCode)
                    ? await db.CarSpecs.AnyAsync(s => s.OrgId == t.OrgId && s.ModelCode == mCode && s.FlagActive == "1")
                    : await db.CarSpecs.AnyAsync(s => s.OrgId == t.OrgId && s.ModelCode == mCode && s.SpecCode == sCode && s.FlagActive == "1");
                if (!specOk)
                    return Results.BadRequest(new { error = "ErrHTC.OrderSOCreate", message = $"Model/Spec '{mCode}/{sCode}' không hợp lệ hoặc ngừng hiệu lực." });
                if (!string.IsNullOrEmpty(cCode))
                {
                    var colorOk = await db.MstCarColors.AnyAsync(c => c.OrgId == t.OrgId && c.ModelCode == mCode && c.ColorCode == cCode && c.FlagActive == "1");
                    if (!colorOk)
                        return Results.BadRequest(new { error = "ErrHTC.OrderSOCreate", message = $"Màu '{cCode}' không khớp Model '{mCode}'." });
                }
            }

            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var now = DateTime.Now;
            var soCode = string.IsNullOrWhiteSpace(dto.SoCode)
                ? (type == "P" ? "SOP" : "SOU") + now.ToString("yyMMddHHmmssfff")
                : dto.SoCode.Trim().ToUpperInvariant();

            return await RunInTxAsync(db, async () =>
            {
                var o = new SalesOrder
                {
                    OrgId = t.OrgId,
                    SoCode = soCode,
                    OrderType = type,
                    PayType = dto.PayType ?? "VONDAILY",
                    DealerCode = dealer,
                    Status = "P",
                    ExpectedMonth = dto.ExpectedMonth ?? now.AddMonths(1).Date,
                    CreatedAt = now,
                    CreatedDate = now,
                    CreatedBy = who
                };
                db.SalesOrders.Add(o);
                await db.SaveChangesAsync();

                foreach (var l in linesIn)
                {
                    db.SalesOrderLines.Add(new SalesOrderLine
                    {
                        OrgId = t.OrgId,
                        SalesOrderId = o.Id,
                        ModelCode = l.ModelCode!.Trim().ToUpperInvariant(),
                        SpecCode = l.SpecCode?.Trim().ToUpperInvariant(),
                        ColorCode = l.ColorCode?.Trim().ToUpperInvariant(),
                        YearProduction = l.YearProduction ?? now.Year.ToString(),
                        RequestedQuantity = l.RequestedQuantity,
                        UnitPrice = l.UnitPrice ?? 0m,
                        Remark = l.Remark,
                        CreatedDate = now,
                        CreatedBy = who,
                        LogLUDateTime = now,
                        LogLUBy = who
                    });
                }
                await db.SaveChangesAsync();
                return Results.Ok(new { o.SoCode, o.DealerCode, o.OrderType, status = o.Status, lines = linesIn.Count });
            });
        }).RequireAuthorization();

        app.MapPost("/api/sales/order-dealers/cancel", async (
            SalesOrderDealerCancelDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            var codes = (dto.SoCodes ?? new List<string>()).Where(s => !string.IsNullOrWhiteSpace(s))
                .Select(s => s.Trim().ToUpperInvariant()).Distinct().ToList();
            if (codes.Count == 0)
                return Results.BadRequest(new { error = "ErrHTC.OrderSOCancel", message = "Hãy chọn đơn hàng cần hủy." });

            var orders = await db.SalesOrders.Where(o => o.OrgId == t.OrgId && codes.Contains(o.SoCode)).ToListAsync();
            var dealerCodes = orders.Select(o => o.DealerCode).Distinct().ToList();
            var dealers = await db.Dealers.Where(d => d.OrgId == t.OrgId && dealerCodes.Contains(d.DealerCode))
                .ToDictionaryAsync(d => d.DealerCode, d => d);

            return await RunInTxAsync(db, async () =>
            {
                var results = new List<object>();
                var cancelled = 0;
                foreach (var code in codes)
                {
                    var o = orders.FirstOrDefault(x => x.SoCode == code);
                    if (o == null)
                    {
                        results.Add(new { soCode = code, ok = false, error = "ErrHTC.CommonAppData_OrdSOCodeNotFound", message = "Không tìm thấy đơn hàng." });
                        continue;
                    }
                    var denied = await SalesScopeHelper.CheckDealerAccessAsync(user, db, t.OrgId, o.DealerCode);
                    if (denied != null)
                    {
                        results.Add(new { soCode = code, ok = false, error = "ErrHTC.CommonAppData_MstDealerCannotAccess", message = $"Không có quyền hủy đơn của đại lý '{o.DealerCode}'." });
                        continue;
                    }
                    if (o.Status != "P")
                    {
                        results.Add(new { soCode = code, ok = false, error = "ErrHTC.CommonAppData_OrdSOStatusNotMatched", message = $"Đơn đang '{o.Status}', chỉ hủy khi 'P'." });
                        continue;
                    }
                    if (!dealers.ContainsKey(o.DealerCode))
                    {
                        results.Add(new { soCode = code, ok = false, error = "ErrHTC.CommonAppData_MstDealerNotFound", message = $"Không tìm thấy đại lý '{o.DealerCode}'." });
                        continue;
                    }
                    o.Status = "C";
                    cancelled++;
                    results.Add(new { soCode = code, ok = true, status = "C" });
                }

                if (cancelled == 0 && codes.Count == 1)
                    return Results.BadRequest(results[0]);

                await db.SaveChangesAsync();
                return Results.Ok(new { total = codes.Count, cancelled, results });
            });
        }).RequireAuthorization();

        return app;
    }

    private static async Task<IResult> SetRetailCancelStatusAsync(
        SalesContractCancelMultiDto dto, string target, AppDbContext db, ITenantContext t, ClaimsPrincipal user)
    {
        if (target == "A")
        {
            var htcDenied = await SalesScopeHelper.CheckHTCDirectAsync(user, db, t.OrgId);
            if (htcDenied != null) return htcDenied;
        }
        var nos = (dto.ContractCNos ?? new List<string>()).Select(x => (x ?? "").Trim().ToUpperInvariant())
            .Where(x => x.Length > 0).Distinct().ToList();
        if (nos.Count == 0)
            return Results.BadRequest(new
            {
                error = target == "A"
                    ? "ErrHTC.Dlr_ContractCancel_ApproveMulti_Input_ContractCancelTblNotFound"
                    : "ErrHTC.Dlr_ContractCancel_CancelMulti_Input_ContractCancelTblNotFound",
                message = "Chưa chọn đề nghị hủy."
            });

        var rows = await db.DlrContractCancels.Where(x => x.OrgId == t.OrgId && nos.Contains(x.ContractCNo.ToUpper())).ToListAsync();
        if (rows.Count != nos.Count || rows.Any(r => r.ContractCancelStatus != "P"))
            return Results.BadRequest(new
            {
                error = target == "A"
                    ? "ErrHTC.Dlr_ContractCancel_ApproveMulti_Input_ContractCancelTblInvalid"
                    : "ErrHTC.Dlr_ContractCancel_CancelMulti_Input_ContractCancelTblInvalid",
                message = "Đề nghị hủy không tồn tại hoặc không ở trạng thái 'P'."
            });

        if (target == "C")
        {
            foreach (var r in rows)
            {
                var denied = await SalesScopeHelper.CheckDealerAccessAsync(user, db, t.OrgId, r.DealerCode);
                if (denied != null) return denied;
            }
        }

        var dtls = await db.DlrContractCancelDtls.Where(d => d.OrgId == t.OrgId && nos.Contains(d.ContractCNo.ToUpper())).ToListAsync();
        List<DlrContractCancelCar> cancelCars = new();
        if (target == "A")
        {
            cancelCars = await db.DlrContractCancelCars.Where(c => c.OrgId == t.OrgId && nos.Contains(c.ContractCNo.ToUpper())).AsNoTracking().ToListAsync();
            var chkCtrNos = cancelCars.Select(c => c.DlrContractNo).Concat(dtls.Select(d => d.DlrContractNo))
                .Where(x => !string.IsNullOrWhiteSpace(x)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            if (chkCtrNos.Count > 0)
            {
                var ctrDtls = await db.DlrContractDetails.Where(d => d.OrgId == t.OrgId && d.DlrContractNo != null && chkCtrNos.Contains(d.DlrContractNo)).ToListAsync();
                var approvedCancels = await (from d in db.DlrContractCancelDtls.Where(x => x.OrgId == t.OrgId && chkCtrNos.Contains(x.DlrContractNo))
                                             join h in db.DlrContractCancels.Where(x => x.OrgId == t.OrgId && x.ContractCancelStatus == "A")
                                                 on d.ContractCNo equals h.ContractCNo
                                             select d).AsNoTracking().ToListAsync();
                var deliveredCars = await (from dd in db.DealerDealDetails.Where(x => x.OrgId == t.OrgId && x.DeliveryStatus != "C" && x.DeliveryStatus != "R")
                                           join dh in db.DealerDeals.Where(x => x.OrgId == t.OrgId && x.DlrContractNo != null && chkCtrNos.Contains(x.DlrContractNo))
                                               on dd.DealId equals dh.Id
                                           join cv in db.CarVinMasters.Where(x => x.OrgId == t.OrgId)
                                               on dd.CarId equals cv.CarId ?? cv.VIN into cvJ
                                           from cv in cvJ.DefaultIfEmpty()
                                           select new
                                           {
                                               dh.DlrContractNo,
                                               SpecCode = cv != null ? (cv.ActualSpec ?? cv.SpecCode ?? "") : "",
                                               ModelCode = cv != null ? (cv.ModelCode ?? "") : "",
                                               ColorCode = cv != null ? (cv.ColorCode ?? "") : ""
                                           }).ToListAsync();

                foreach (var cd in ctrDtls)
                {
                    bool KeyMatch(string? sc, string? mc, string? cc) =>
                        string.Equals(cd.ModelCode ?? "", mc ?? "", StringComparison.OrdinalIgnoreCase)
                        && (string.IsNullOrEmpty(cd.SpecCode) || string.Equals(cd.SpecCode, sc ?? "", StringComparison.OrdinalIgnoreCase))
                        && (string.IsNullOrEmpty(cd.ColorCode) || string.Equals(cd.ColorCode, cc ?? "", StringComparison.OrdinalIgnoreCase));

                    var qtyCancelA = approvedCancels
                        .Where(x => string.Equals(x.DlrContractNo, cd.DlrContractNo, StringComparison.OrdinalIgnoreCase) && KeyMatch(x.SpecCode, x.ModelCode, x.ColorCode))
                        .Sum(x => x.Qty)
                        + dtls
                        .Where(x => string.Equals(x.DlrContractNo, cd.DlrContractNo, StringComparison.OrdinalIgnoreCase) && KeyMatch(x.SpecCode, x.ModelCode, x.ColorCode))
                        .Sum(x => x.Qty);
                    var qtyDeliv = deliveredCars
                        .Count(x => string.Equals(x.DlrContractNo, cd.DlrContractNo, StringComparison.OrdinalIgnoreCase)
                            && (string.IsNullOrEmpty(x.ModelCode) || KeyMatch(x.SpecCode, x.ModelCode, x.ColorCode)));
                    if ((cd.Qty - qtyCancelA) < qtyDeliv)
                    {
                        return Results.BadRequest(new
                        {
                            error = "ErrHTC.Dlr_ContractDetail_Save_ExistDealNotAllowUpdate",
                            message = $"Hợp đồng '{cd.DlrContractNo}' ({cd.ModelCode}/{cd.SpecCode}/{cd.ColorCode}) có SL còn lại sau hủy ({cd.Qty - qtyCancelA}) nhỏ hơn SL đã giao ({qtyDeliv})."
                        });
                    }
                }
            }
        }

        var now = DateTime.Now;
        var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
        return await RunInTxAsync(db, async () =>
        {
            foreach (var r in rows)
            {
                r.ContractCancelStatus = target;
                r.ApprovedDate = now;
                r.ApprovedBy = who;
                r.LogLUDateTime = now;
                r.LogLUBy = who;
            }
            foreach (var d in dtls)
            {
                d.ContractCancelDtlStatus = target;
                d.LogLUDateTime = now;
                d.LogLUBy = who;
            }

            if (target == "A")
            {
                var affectedCtrNos = cancelCars.Select(c => c.DlrContractNo).Concat(dtls.Select(d => d.DlrContractNo))
                    .Where(x => !string.IsNullOrWhiteSpace(x)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                if (affectedCtrNos.Count > 0)
                {
                    var ctrCars = await db.DlrContractCars.Where(c => c.OrgId == t.OrgId && affectedCtrNos.Contains(c.DlrContractNo)).ToListAsync();
                    var cancelKeySet = cancelCars.Select(c => $"{c.DlrContractNo}|{c.CtrCarId}".ToUpperInvariant()).ToHashSet();
                    foreach (var cc in ctrCars)
                    {
                        if (cancelKeySet.Contains($"{cc.DlrContractNo}|{cc.CtrCarId}".ToUpperInvariant()))
                        {
                            cc.FlagCancel = "1";
                            cc.LogLUDateTime = now;
                            cc.LogLUBy = who;
                        }
                    }

                    // Nếu toàn bộ xe trên HĐ bán lẻ đã hủy hoặc đã giao -> chốt FlagDealFinish = "1"
                    var ctrs = await db.DlrContracts.Where(c => c.OrgId == t.OrgId && affectedCtrNos.Contains(c.DlrContractNo)).ToListAsync();
                    foreach (var ctr in ctrs)
                    {
                        var carsOfCtr = ctrCars.Where(c => string.Equals(c.DlrContractNo, ctr.DlrContractNo, StringComparison.OrdinalIgnoreCase)).ToList();
                        if (carsOfCtr.Count > 0 && !carsOfCtr.Any(c => c.FlagCancel == "0" && c.FlagDelivery == "0"))
                        {
                            ctr.FlagDealFinish = "1";
                            ctr.LogLUDateTime = now;
                            ctr.LogLUBy = who;
                        }
                    }
                }
            }

            await db.SaveChangesAsync();
            return Results.Ok(new { count = rows.Count, status = target, detailsSynced = dtls.Count });
        });
    }

    private static async Task<Dictionary<string, decimal>> ComputePaymentTotalsWave2Async(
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

    private static void AddParam(DbCommand cmd, string name, object value)
    {
        var p = cmd.CreateParameter();
        p.ParameterName = name;
        p.Value = value;
        cmd.Parameters.Add(p);
    }

    private static async Task EnsureSalesWave2TablesAsync(AppDbContext db, Guid orgId)
    {
        var conn = db.Database.GetDbConnection();
        var key = (conn.ConnectionString ?? "") + "|" + orgId;
        if (Wave2EnsuredConnections.Contains(key)) return;

        await Wave2SchemaLock.WaitAsync();
        try
        {
            if (Wave2EnsuredConnections.Contains(key)) return;
            if (conn.State != ConnectionState.Open) await conn.OpenAsync();
            var pg = db.Database.IsNpgsql();

            var ddl = pg
                ? "CREATE TABLE IF NOT EXISTS public.\"MstCustomerBases\" (\"Id\" bigint GENERATED BY DEFAULT AS IDENTITY PRIMARY KEY, \"OrgId\" uuid NOT NULL, \"CustomerBaseCode\" text NOT NULL DEFAULT '', \"CustomerBaseName\" text NOT NULL DEFAULT '', \"FlagActive\" text NOT NULL DEFAULT '1', \"LogLUDateTime\" timestamp NULL, \"LogLUDate\" timestamp NULL, \"LogLUBy\" text NULL)"
                : "CREATE TABLE IF NOT EXISTS \"MstCustomerBases\" (\"Id\" INTEGER PRIMARY KEY AUTOINCREMENT, \"OrgId\" TEXT NOT NULL, \"CustomerBaseCode\" TEXT NOT NULL DEFAULT '', \"CustomerBaseName\" TEXT NOT NULL DEFAULT '', \"FlagActive\" TEXT NOT NULL DEFAULT '1', \"LogLUDateTime\" TEXT NULL, \"LogLUDate\" TEXT NULL, \"LogLUBy\" TEXT NULL)";

            using (var cmd = conn.CreateCommand())
            {
                cmd.CommandText = ddl;
                await cmd.ExecuteNonQueryAsync();
            }

            if (pg)
            {
                using var alt = conn.CreateCommand();
                alt.CommandText = "ALTER TABLE public.\"MstCustomerBases\" ADD COLUMN IF NOT EXISTS \"LogLUDateTime\" timestamp NULL";
                await alt.ExecuteNonQueryAsync();
            }
            else
            {
                var hasCol = false;
                using (var chk = conn.CreateCommand())
                {
                    chk.CommandText = "PRAGMA table_info(\"MstCustomerBases\")";
                    using var rdr = await chk.ExecuteReaderAsync();
                    while (await rdr.ReadAsync())
                    {
                        if (string.Equals(rdr.GetString(1), "LogLUDateTime", StringComparison.OrdinalIgnoreCase))
                        {
                            hasCol = true;
                            break;
                        }
                    }
                }
                if (!hasCol)
                {
                    using var alt = conn.CreateCommand();
                    alt.CommandText = "ALTER TABLE \"MstCustomerBases\" ADD COLUMN \"LogLUDateTime\" TEXT NULL";
                    await alt.ExecuteNonQueryAsync();
                }
            }

            using (var cntCmd = conn.CreateCommand())
            {
                cntCmd.CommandText = "SELECT COUNT(1) FROM \"MstCustomerBases\" WHERE \"OrgId\" = @org";
                AddParam(cntCmd, "@org", pg ? orgId : orgId.ToString());
                var cnt = Convert.ToInt64(await cntCmd.ExecuteScalarAsync());
                if (cnt == 0)
                {
                    var seeds = new[]
                    {
                        ("SHOWROOM", "Khách hàng đến Showroom"),
                        ("HOTLINE", "Khách hàng qua Hotline"),
                        ("REFERRAL", "Khách hàng giới thiệu"),
                        ("ONLINE", "Khách hàng Online / Website"),
                        ("EVENT", "Khách hàng Sự kiện / Lái thử"),
                        ("FLEET", "Khách hàng Lô / Doanh nghiệp")
                    };
                    var now = DateTime.Now;
                    foreach (var (code, name) in seeds)
                    {
                        using var ins = conn.CreateCommand();
                        ins.CommandText = "INSERT INTO \"MstCustomerBases\" (\"OrgId\", \"CustomerBaseCode\", \"CustomerBaseName\", \"FlagActive\", \"LogLUDateTime\", \"LogLUDate\", \"LogLUBy\") VALUES (@org, @code, @name, '1', @dt, @dt, 'system')";
                        AddParam(ins, "@org", pg ? orgId : orgId.ToString());
                        AddParam(ins, "@code", code);
                        AddParam(ins, "@name", name);
                        AddParam(ins, "@dt", pg ? now : now.ToString("yyyy-MM-dd HH:mm:ss"));
                        await ins.ExecuteNonQueryAsync();
                    }
                }
            }

            Wave2EnsuredConnections.Add(key);
        }
        finally
        {
            Wave2SchemaLock.Release();
        }
    }
}

public record SalesAdjustQuotaDto(string? DealerCode, string? SpecCode, decimal? QtyQuota = null, decimal? DeltaQty = null, string? MaThucHien = null);
public record SalesCustomerBaseDto(string? CustomerBaseCode, string? CustomerBaseName, string? FlagActive = null, bool? CreateOnly = false);
public record SalesDms40ContractSaveAdjustDto(string? FlagIsDelete, string? DlrCtrNo, string? DlrCtrNoParent, string? Remark, List<SalesDms40ContractLineDto>? Lines);
public record SalesImportTranspPlanRowDto(string? VINPlan, string? Vin, string? FlagRealVin, string? ModelCode, string? SpecCode, string? ActualSpec, string? ColorCode, string? StorageCode, string? DealerCode, DateTime? CQStartDate, DateTime? ExpectedDate, string? RefNo, string? CarId);
public record SalesImportTranspPlanDto(List<SalesImportTranspPlanRowDto>? Rows);
public record SalesContractCancelMultiDto(List<string>? ContractCNos);
public record SalesDms40SignDto(string? FilePath = null, string? Remark = null);
public record SalesDms40SelectBankDto(string? BankCodeMD);
public record SalesCancelMinuteCreateDto(string? CancelMinutesNo, string? DlrCtrNo, string? FileName = null, string? FilePath = null, string? Remark = null);
public record SalesDocReqActionDto(string? Remark = null);
public record SalesDocReqCarsActionDto(List<string>? Vins, string? Remark = null);
public record SalesHmcOrderLineDto(string? SpecCode, string? ColorCode = null, string? PortCode = null, string? PlantCode = null, string? LCTemp = null, int Quantity = 1);
public record SalesHmcOrderCreateDto(string? PoCmdCode, string? OrderMonth = null, List<SalesHmcOrderLineDto>? Lines = null);
public record SalesOrderDealerLineDto(string? ModelCode, string? SpecCode = null, string? ColorCode = null, string? YearProduction = null, int RequestedQuantity = 1, decimal? UnitPrice = null, string? Remark = null);
public record SalesOrderDealerCreateDto(string? SoCode, string? DealerCode, string? OrderType = "Plan", string? PayType = "VONDAILY", DateTime? ExpectedMonth = null, List<SalesOrderDealerLineDto>? Lines = null);
public record SalesOrderDealerCancelDto(List<string>? SoCodes);

using System.Data;
using System.Globalization;
using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using MiniHTC.Data;
using MiniHTC.Models;

namespace MiniHTC.Modules.Sales;

public static class SalesModuleWave3Endpoints
{
    private static string LikeEsc(string s) => s.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_");

    public static WebApplication MapSalesModuleWave3Endpoints(this WebApplication app)
    {
        // =========================================================================
        // 1. FrmMngDMS40_DlrCtr_CancelMinutesHtc — HTC Quản lý BB hủy HĐ DMS40
        // =========================================================================
        app.MapGet("/api/sales/dms40-cancel-minutes-htc", async (
            AppDbContext db, ITenantContext t, ClaimsPrincipal user,
            string? cancelMinutesNo, string? dlrCtrNo, string? dealerCode,
            string? dlrSignCcMnStatus, string? htcSignCcMnStatus, string? cancelMinutesStatus,
            DateTime? createDTimeFrom, DateTime? createDTimeTo, bool? checkWH) =>
        {
            if (await SalesScopeHelper.CheckHTCDirectAsync(user, db, t.OrgId) is { } denied)
                return denied;

            var q = db.DmsCancelMinutesSet.Where(m => m.OrgId == t.OrgId && m.FlagIsDelete != "1");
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
            if (!string.IsNullOrWhiteSpace(dealerCode))
            {
                var dc = dealerCode.Trim().ToUpperInvariant();
                q = q.Where(m => m.DealerCode != null && m.DealerCode.ToUpper() == dc);
            }
            if (!string.IsNullOrWhiteSpace(dlrSignCcMnStatus))
                q = q.Where(m => m.DlrSignCcMnStatus == dlrSignCcMnStatus.Trim());
            if (!string.IsNullOrWhiteSpace(htcSignCcMnStatus))
                q = q.Where(m => m.HTCSignCcMnStatus == htcSignCcMnStatus.Trim());
            if (!string.IsNullOrWhiteSpace(cancelMinutesStatus))
                q = q.Where(m => m.CancelMinutesStatus == cancelMinutesStatus.Trim());
            if (createDTimeFrom.HasValue)
                q = q.Where(m => m.CreateDTime >= createDTimeFrom.Value.Date);
            if (createDTimeTo.HasValue)
                q = q.Where(m => m.CreateDTime <= createDTimeTo.Value.Date.AddDays(1).AddTicks(-1));

            var list = await q.OrderByDescending(m => m.Id).Take(300).AsNoTracking().ToListAsync();
            var dealers = await db.Dealers.Where(d => d.OrgId == t.OrgId)
                .ToDictionaryAsync(d => d.DealerCode, d => d.DealerName, StringComparer.OrdinalIgnoreCase);

            var items = list.Select((m, idx) => new
            {
                index = idx + 1,
                m.CancelMinutesNo,
                m.DlrCtrNo,
                m.DealerCode,
                dealerName = m.DealerCode != null ? dealers.GetValueOrDefault(m.DealerCode) ?? "" : "",
                m.CreateDTime,
                m.CreateBy,
                m.DlrApprDTime,
                m.DlrApprBy,
                m.HTCAppr1DTime,
                m.HTCAppr1By,
                m.HTCAppr2DTime,
                m.HTCAppr2By,
                m.RejectDTime,
                m.RejectBy,
                m.DlrSignCcMnStatus,
                m.HTCSignCcMnStatus,
                m.CancelMinutesStatus,
                m.FileName,
                m.FilePath,
                m.Remark
            }).ToList();

            return Results.Ok(new { checkWH = checkWH ?? false, count = items.Count, items });
        }).RequireAuthorization();

        app.MapPost("/api/sales/dms40-cancel-minutes-htc/htc-appr1", async (
            SalesDms40CancelHtcBatchDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            var htcDenied = await SalesScopeHelper.CheckHTCDirectAsync(user, db, t.OrgId);
            if (htcDenied != null) return htcDenied;

            var nos = (dto.CancelMinutesNos ?? new List<string>())
                .Select(x => (x ?? "").Trim().ToUpperInvariant())
                .Where(x => x.Length > 0)
                .Distinct()
                .ToList();
            if (nos.Count == 0)
                return Results.BadRequest(new { error = "ErrHTC.DMS40_DlrCtr_CancelMinutes_HTCAppr1", message = "Chưa chọn biên bản hủy để duyệt A1." });

            var rows = await db.DmsCancelMinutesSet
                .Where(m => m.OrgId == t.OrgId && nos.Contains(m.CancelMinutesNo.ToUpper()))
                .ToListAsync();
            if (rows.Count != nos.Count)
                return Results.NotFound(new { error = "ErrHTC.DMS40_DlrCtr_CancelMinutes_CheckDB_DlrCtr_CancelMinutesNotFound", message = "Có biên bản hủy không tồn tại." });

            var invalid = rows.FirstOrDefault(m => m.DlrSignCcMnStatus != "A" || m.HTCSignCcMnStatus != "P" || m.CancelMinutesStatus != "NS");
            if (invalid != null)
                return Results.BadRequest(new
                {
                    error = "ErrHTC.DMS40_DlrCtr_CancelMinutes_HTCAppr1",
                    message = $"Biên bản '{invalid.CancelMinutesNo}' có trạng thái ({invalid.DlrSignCcMnStatus}/{invalid.HTCSignCcMnStatus}/{invalid.CancelMinutesStatus}) không hợp lệ để duyệt A1 (cần A/P/NS)."
                });

            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var now = DateTime.Now;
            await using var tx = await db.Database.BeginTransactionAsync();
            try
            {
                foreach (var m in rows)
                {
                    m.HTCSignCcMnStatus = "A1";
                    m.HTCAppr1DTime = now;
                    m.HTCAppr1By = who;
                    if (dto.Remark != null) m.Remark = dto.Remark.Trim();
                    m.LUDTime = now;
                    m.LUBy = who;
                    m.LogLUDateTime = now;
                    m.LogLUBy = who;
                }
                await db.SaveChangesAsync();
                await tx.CommitAsync();
                return Results.Ok(new { approved1 = rows.Count, cancelMinutesNos = rows.Select(r => r.CancelMinutesNo).ToList() });
            }
            catch
            {
                await tx.RollbackAsync();
                db.ChangeTracker.Clear();
                throw;
            }
        }).RequireAuthorization();

        app.MapPost("/api/sales/dms40-cancel-minutes-htc/htc-appr2", async (
            SalesDms40CancelHtcBatchDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            var htcDenied = await SalesScopeHelper.CheckHTCDirectAsync(user, db, t.OrgId);
            if (htcDenied != null) return htcDenied;

            var nos = (dto.CancelMinutesNos ?? new List<string>())
                .Select(x => (x ?? "").Trim().ToUpperInvariant())
                .Where(x => x.Length > 0)
                .Distinct()
                .ToList();
            if (nos.Count == 0)
                return Results.BadRequest(new { error = "ErrHTC.DMS40_DlrCtr_CancelMinutes_HTCAppr2", message = "Chưa chọn biên bản hủy để ký A2." });

            var rows = await db.DmsCancelMinutesSet
                .Where(m => m.OrgId == t.OrgId && nos.Contains(m.CancelMinutesNo.ToUpper()))
                .ToListAsync();
            if (rows.Count != nos.Count)
                return Results.NotFound(new { error = "ErrHTC.DMS40_DlrCtr_CancelMinutes_CheckDB_DlrCtr_CancelMinutesNotFound", message = "Có biên bản hủy không tồn tại." });

            var invalid = rows.FirstOrDefault(m => m.DlrSignCcMnStatus != "A" || m.HTCSignCcMnStatus != "A1" || m.CancelMinutesStatus != "NS");
            if (invalid != null)
                return Results.BadRequest(new
                {
                    error = "ErrHTC.DMS40_DlrCtr_CancelMinutes_HTCAppr2",
                    message = $"Biên bản '{invalid.CancelMinutesNo}' phải ở trạng thái (Dlr=A, HTC=A1, Status=NS) mới được ký A2."
                });

            var ctrNos = rows.Select(r => r.DlrCtrNo.ToUpperInvariant()).Distinct().ToList();
            var ctrs = await db.DmsDealerContracts
                .Where(c => c.OrgId == t.OrgId && ctrNos.Contains(c.DlrCtrNo.ToUpper()))
                .ToListAsync();

            foreach (var r in rows)
            {
                var ctr = ctrs.FirstOrDefault(c => c.DlrCtrNo.Equals(r.DlrCtrNo, StringComparison.OrdinalIgnoreCase));
                if (ctr == null || ctr.DlrSignStatus != "A" || ctr.HTCSignStatus != "A2" || ctr.DlrCtrStatus != "S")
                    return Results.BadRequest(new
                    {
                        error = "ErrHTC.DMS40_CT_DealerContract_CheckDB_StatusNotMatched",
                        message = $"Hợp đồng '{r.DlrCtrNo}' chưa ở trạng thái đã ký (A/A2/S)."
                    });
            }

            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var now = DateTime.Now;
            foreach (var m in rows)
            {
                var signed = dto.SignedFiles?.FirstOrDefault(f => string.Equals(f?.CancelMinutesNo?.Trim(), m.CancelMinutesNo, StringComparison.OrdinalIgnoreCase));
                var signError = await DmsCancelMinutesHtcSigner.SignAsync(db, t.OrgId, m, signed?.UploadFileAsBase64String, dto.Remark, who, now);
                if (signError != null)
                    return Results.BadRequest(new { error = "ErrHTC.DMS40_DlrCtr_CancelMinutes_HTCAppr2", message = signError });
            }

            await using var tx = await db.Database.BeginTransactionAsync();
            try
            {
                foreach (var m in rows)
                {
                    // FilePath không nhận từ client: tệp ký chồng nằm đúng đường dẫn tệp đại lý.
                    if (!string.IsNullOrWhiteSpace(dto.FileName)) m.FileName = dto.FileName.Trim();

                    var ctr = ctrs.First(c => c.DlrCtrNo.Equals(m.DlrCtrNo, StringComparison.OrdinalIgnoreCase));
                    ctr.DlrCtrStatus = "C";
                    ctr.CancelDTime = now;
                    ctr.CancelBy = who;
                    if (dto.Remark != null) ctr.Remark = dto.Remark.Trim();
                }

                // Giải phóng DlrCtrNo trên CarVinMaster thuộc hợp đồng đã hủy
                var rawCtrNos = ctrs.Select(c => c.DlrCtrNo).ToList();
                var cars = await db.CarVinMasters
                    .Where(v => v.OrgId == t.OrgId && v.DlrCtrNo != null && rawCtrNos.Contains(v.DlrCtrNo))
                    .ToListAsync();
                foreach (var v in cars)
                {
                    v.DlrCtrNo = null;
                    v.FlagDealerContractDMS40 = "0";
                    v.LogLUDateTime = now;
                    v.LogLUBy = who;
                }

                await db.SaveChangesAsync();
                await tx.CommitAsync();
                return Results.Ok(new { signed = rows.Count, contractsCancelled = ctrs.Count, carsReleased = cars.Count });
            }
            catch
            {
                await tx.RollbackAsync();
                db.ChangeTracker.Clear();
                throw;
            }
        }).RequireAuthorization();

        app.MapPost("/api/sales/dms40-cancel-minutes-htc/reject", async (
            SalesDms40CancelHtcActionDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            var htcDenied = await SalesScopeHelper.CheckHTCDirectAsync(user, db, t.OrgId);
            if (htcDenied != null) return htcDenied;

            var key = (dto.CancelMinutesNo ?? "").Trim().ToUpperInvariant();
            if (string.IsNullOrEmpty(key))
                return Results.BadRequest(new { error = "ErrHTC.DMS40_DlrCtr_CancelMinutes_Reject", message = "Thiếu số biên bản hủy." });

            var m = await db.DmsCancelMinutesSet
                .FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.CancelMinutesNo.ToUpper() == key);
            if (m == null)
                return Results.NotFound(new { error = "ErrHTC.DMS40_DlrCtr_CancelMinutes_CheckDB_DlrCtr_CancelMinutesNotFound", cancelMinutesNo = key });

            if (m.DlrSignCcMnStatus != "A" || (m.HTCSignCcMnStatus != "P" && m.HTCSignCcMnStatus != "A1") || m.CancelMinutesStatus != "NS")
                return Results.BadRequest(new
                {
                    error = "ErrHTC.DMS40_DlrCtr_CancelMinutes_Reject",
                    message = $"Biên bản '{m.CancelMinutesNo}' có trạng thái không hợp lệ để từ chối (cần Dlr=A, HTC=P/A1, Status=NS)."
                });

            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var now = DateTime.Now;
            await using var tx = await db.Database.BeginTransactionAsync();
            try
            {
                m.HTCSignCcMnStatus = "R";
                m.CancelMinutesStatus = "C";
                m.RejectDTime = now;
                m.RejectBy = who;
                if (dto.Remark != null) m.Remark = dto.Remark.Trim();
                m.LUDTime = now;
                m.LUBy = who;
                m.LogLUDateTime = now;
                m.LogLUBy = who;
                await db.SaveChangesAsync();
                await tx.CommitAsync();
                return Results.Ok(new { m.CancelMinutesNo, m.DlrSignCcMnStatus, m.HTCSignCcMnStatus, m.CancelMinutesStatus });
            }
            catch
            {
                await tx.RollbackAsync();
                db.ChangeTracker.Clear();
                throw;
            }
        }).RequireAuthorization();

        // =========================================================================
        // 2. FrmNewCancelRetailContract — Tạo mới Đề nghị hủy Hợp đồng bán lẻ
        // =========================================================================
        app.MapGet("/api/sales/cancel-retail-contracts/gen-no", async (AppDbContext db, ITenantContext t) =>
        {
            var prefix = "HCC" + DateTime.Now.ToString("yyyyMMdd");
            var existing = await db.DlrContractCancels
                .Where(x => x.OrgId == t.OrgId && x.ContractCNo.StartsWith(prefix))
                .Select(x => x.ContractCNo)
                .ToListAsync();
            var next = existing.Count + 1;
            var code = $"{prefix}-{next:000}";
            while (existing.Any(e => e.Equals(code, StringComparison.OrdinalIgnoreCase)))
            {
                next++;
                code = $"{prefix}-{next:000}";
            }
            return Results.Ok(new { contractCNo = code });
        }).RequireAuthorization();

        app.MapGet("/api/sales/cancel-retail-contracts/cancel-reasons", async (AppDbContext db, ITenantContext t) =>
        {
            var items = await db.CtrCancelTypeDtls
                .Where(x => x.OrgId == t.OrgId && x.FlagActive == "1")
                .OrderBy(x => x.CtrCTDNo)
                .Select(x => new { x.CtrCTDNo, x.CtrCTDName, x.CtrCancelTypeCode })
                .Take(500)
                .ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();

        app.MapPost("/api/sales/cancel-retail-contracts/create", async (
            SalesNewCancelRetailContractDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            var carLines = dto.Cars ?? new List<SalesNewCancelRetailCarDto>();
            if (carLines.Count == 0)
                return Results.BadRequest(new { error = "ErrHTC.Dlr_ContractCancel_Save_Input_ContractCancelCarTblInvalid", message = "Chưa chọn CarID hợp đồng cần hủy." });

            var dealerCode = (dto.DealerCode ?? "").Trim().ToUpperInvariant();
            var denied = await SalesScopeHelper.CheckDealerAccessAsync(user, db, t.OrgId, dealerCode);
            if (denied != null) return denied;
            var dealer = await db.Dealers.FirstOrDefaultAsync(d => d.OrgId == t.OrgId && d.DealerCode.ToUpper() == dealerCode && d.FlagActive == "1");
            if (dealer == null)
                return Results.BadRequest(new { error = "ErrHTC.CommonAppData_MstDealerNotFound", message = $"Không tìm thấy đại lý '{dealerCode}'." });

            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var now = DateTime.Now;
            var no = (dto.ContractCNo ?? "").Trim().ToUpperInvariant();
            if (string.IsNullOrEmpty(no))
                no = $"HCC{now:yyyyMMdd}-{await db.DlrContractCancels.CountAsync(x => x.OrgId == t.OrgId) + 1:000}";

            var dupCar = carLines
                .GroupBy(c => $"{(c.DlrContractNo ?? "").Trim().ToUpperInvariant()}|{(c.CtrCarId ?? "").Trim().ToUpperInvariant()}")
                .FirstOrDefault(g => g.Count() > 1);
            if (dupCar != null)
                return Results.BadRequest(new { error = "ErrHTC.Dlr_ContractCancel_Save_Input_ContractCancelCarTblInvalid", message = $"Trùng xe hợp đồng '{dupCar.Key}'." });

            var existingHead = await db.DlrContractCancels.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.ContractCNo.ToUpper() == no);
            if (existingHead != null && existingHead.ContractCancelStatus == "A")
                return Results.BadRequest(new { error = "ErrHTC.Dlr_ContractCancel_Save_InvalidContractCancelStatus", message = "Phiếu hủy đã duyệt 'A', không thể ghi đè." });

            var ctrNos = carLines.Select(c => (c.DlrContractNo ?? "").Trim().ToUpperInvariant()).Where(s => s.Length > 0).Distinct().ToList();
            var contracts = await db.DlrContracts
                .Where(c => c.OrgId == t.OrgId && ctrNos.Contains(c.DlrContractNo.ToUpper()))
                .ToListAsync();
            var contractCars = await db.DlrContractCars
                .Where(c => c.OrgId == t.OrgId && ctrNos.Contains(c.DlrContractNo.ToUpper()))
                .ToListAsync();
            var reasonMap = await db.CtrCancelTypeDtls
                .Where(r => r.OrgId == t.OrgId)
                .ToDictionaryAsync(r => r.CtrCTDNo, r => r, StringComparer.OrdinalIgnoreCase);

            // Kiểm tra chưa tồn tại phiếu hủy trạng thái 'P' khác cho cùng CtrCarId hoặc bộ (DlrContractNo, SpecCode, ModelCode, ColorCode)
            var reqCarIds = carLines.Select(c => (c.CtrCarId ?? "").Trim().ToUpperInvariant()).ToList();
            var pendingCancelCars = await (from c in db.DlrContractCancelCars.Where(x => x.OrgId == t.OrgId && reqCarIds.Contains(x.CtrCarId.ToUpper()))
                                           join h in db.DlrContractCancels.Where(x => x.OrgId == t.OrgId && x.ContractCancelStatus == "P" && x.ContractCNo != no)
                                               on c.ContractCNo equals h.ContractCNo
                                           select c.CtrCarId).ToListAsync();
            if (pendingCancelCars.Count > 0)
                return Results.BadRequest(new { error = "ErrHTC.Dlr_ContractCancel_Save_ExistContractCancelStatusP", message = $"Xe '{pendingCancelCars[0]}' đang nằm trong phiếu hủy chờ duyệt (P)." });

            var pendingDtlCombos = await (from d in db.DlrContractCancelDtls.Where(x => x.OrgId == t.OrgId && ctrNos.Contains(x.DlrContractNo.ToUpper()))
                                          join h in db.DlrContractCancels.Where(x => x.OrgId == t.OrgId && x.ContractCancelStatus == "P" && x.ContractCNo != no)
                                              on d.ContractCNo equals h.ContractCNo
                                          select new { d.DlrContractNo, d.SpecCode, d.ModelCode, d.ColorCode }).ToListAsync();
            var matchedCombo = carLines.Select(row =>
            {
                var cNo = (row.DlrContractNo ?? "").Trim().ToUpperInvariant();
                var cid = (row.CtrCarId ?? "").Trim().ToUpperInvariant();
                var cCarMatch = contractCars.FirstOrDefault(x => x.DlrContractNo.Equals(cNo, StringComparison.OrdinalIgnoreCase) && x.CtrCarId.Equals(cid, StringComparison.OrdinalIgnoreCase));
                return cCarMatch == null ? null : new { cCarMatch.DlrContractNo, cCarMatch.SpecCode, cCarMatch.ModelCode, cCarMatch.ColorCode };
            }).FirstOrDefault(x => x != null && pendingDtlCombos.Any(p =>
                string.Equals(p.DlrContractNo, x.DlrContractNo, StringComparison.OrdinalIgnoreCase)
                && string.Equals(p.SpecCode ?? "", x.SpecCode ?? "", StringComparison.OrdinalIgnoreCase)
                && string.Equals(p.ModelCode ?? "", x.ModelCode ?? "", StringComparison.OrdinalIgnoreCase)
                && string.Equals(p.ColorCode ?? "", x.ColorCode ?? "", StringComparison.OrdinalIgnoreCase)));
            if (matchedCombo != null)
                return Results.BadRequest(new { error = "ErrHTC.Dlr_ContractCancel_Save_ExistContractCancelStatusP", message = $"Hợp đồng '{matchedCombo.DlrContractNo}' ({matchedCombo.ModelCode}/{matchedCombo.SpecCode}/{matchedCombo.ColorCode}) đang nằm trong phiếu hủy chờ duyệt (P)." });

            var builtCars = new List<DlrContractCancelCar>();
            foreach (var row in carLines)
            {
                var cNo = (row.DlrContractNo ?? "").Trim().ToUpperInvariant();
                var cid = (row.CtrCarId ?? "").Trim().ToUpperInvariant();
                var rCode = (row.CtrCTDNo ?? "").Trim();

                var ctr = contracts.FirstOrDefault(x => x.DlrContractNo.Equals(cNo, StringComparison.OrdinalIgnoreCase));
                if (ctr == null)
                    return Results.BadRequest(new { error = "ErrHTC.Dlr_Contract_CheckDB_ContractNotFound", message = $"Không tìm thấy hợp đồng '{cNo}'." });
                if (ctr.FlagActive != "1")
                    return Results.BadRequest(new { error = "ErrHTC.Dlr_Contract_CheckDB_FlagActiveNotMatched", message = $"Hợp đồng '{cNo}' không còn hiệu lực." });
                if (ctr.Status != "A")
                    return Results.BadRequest(new { error = "ErrHTC.Dlr_Contract_CheckDB_DlrCtrStatusNotMatched", message = $"Hợp đồng '{cNo}' ở trạng thái '{ctr.Status}', cần trạng thái 'A'." });

                var cCar = contractCars.FirstOrDefault(x => x.DlrContractNo.Equals(cNo, StringComparison.OrdinalIgnoreCase) && x.CtrCarId.Equals(cid, StringComparison.OrdinalIgnoreCase));
                if (cCar == null)
                    return Results.BadRequest(new { error = "ErrHTC.Dlr_ContractCancel_Save_Input_ContractCancelCarTblInvalid", message = $"Không tìm thấy CtrCarId '{cid}' thuộc hợp đồng '{cNo}'." });
                if (cCar.FlagCancel == "1")
                    return Results.BadRequest(new { error = "ErrHTC.Dlr_ContractCancel_CheckDB_FlagCancelNotMatched", message = $"Xe '{cid}' đã được hủy trước đó." });
                if (cCar.FlagDelivery == "1")
                    return Results.BadRequest(new { error = "ErrHTC.Dlr_ContractCancel_CheckDB_FlagDeliveryNotMatched", message = $"Xe '{cid}' đã giao cho khách hàng." });

                if (string.IsNullOrEmpty(rCode) || !reasonMap.TryGetValue(rCode, out var reason))
                    return Results.BadRequest(new { error = "ErrHTC.Dlr_ContractCancel_Save_InvalidCtrCTDNo", message = $"CarID '{cid}' chưa chọn Lý do hủy hợp lệ." });

                var cType = reason.CtrCancelTypeCode ?? "";
                if (cType.Equals("RC5", StringComparison.OrdinalIgnoreCase) && string.IsNullOrWhiteSpace(row.Remark))
                    return Results.BadRequest(new { error = "ErrHTC.Dlr_ContractCancel_Save_RemarkInvalid", message = $"CarID '{cid}' có mã lý do 'RC5' nên bắt buộc nhập Ghi chú hủy." });

                builtCars.Add(new DlrContractCancelCar
                {
                    OrgId = t.OrgId,
                    ContractCNo = no,
                    DlrContractNo = ctr.DlrContractNo,
                    SpecCode = cCar.SpecCode,
                    ModelCode = cCar.ModelCode,
                    ColorCode = cCar.ColorCode,
                    CtrCarId = cCar.CtrCarId,
                    DlvExpectedDate = cCar.DlvExpectedDate,
                    CtrCType = cType,
                    CtrCTDNo = reason.CtrCTDNo,
                    Remark = row.Remark?.Trim(),
                    LogLUDateTime = now,
                    LogLUBy = who
                });
            }

            await using var tx = await db.Database.BeginTransactionAsync();
            try
            {
                if (existingHead == null)
                {
                    db.DlrContractCancels.Add(new DlrContractCancel
                    {
                        OrgId = t.OrgId,
                        ContractCNo = no,
                        DealerCode = dealer.DealerCode,
                        ContractCancelStatus = "P",
                        Remark = dto.Remark?.Trim(),
                        CreatedDate = now,
                        CreatedBy = who,
                        LUDateTime = now,
                        LUBy = who,
                        LogLUDateTime = now,
                        LogLUBy = who
                    });
                }
                else
                {
                    existingHead.DealerCode = dealer.DealerCode;
                    existingHead.ContractCancelStatus = "P";
                    if (dto.Remark != null) existingHead.Remark = dto.Remark.Trim();
                    existingHead.LUDateTime = now;
                    existingHead.LUBy = who;
                    existingHead.LogLUDateTime = now;
                    existingHead.LogLUBy = who;

                    var oldCars = await db.DlrContractCancelCars.Where(c => c.OrgId == t.OrgId && c.ContractCNo == existingHead.ContractCNo).ToListAsync();
                    var oldDtls = await db.DlrContractCancelDtls.Where(d => d.OrgId == t.OrgId && d.ContractCNo == existingHead.ContractCNo).ToListAsync();
                    db.DlrContractCancelCars.RemoveRange(oldCars);
                    db.DlrContractCancelDtls.RemoveRange(oldDtls);
                }

                db.DlrContractCancelCars.AddRange(builtCars);

                var groupedDtls = builtCars
                    .GroupBy(c => new { c.DlrContractNo, c.SpecCode, c.ModelCode, c.ColorCode })
                    .Select(g => new DlrContractCancelDtl
                    {
                        OrgId = t.OrgId,
                        ContractCNo = no,
                        DlrContractNo = g.Key.DlrContractNo,
                        SpecCode = g.Key.SpecCode,
                        ModelCode = g.Key.ModelCode,
                        ColorCode = g.Key.ColorCode,
                        Qty = g.Count(),
                        ContractCancelDtlStatus = "P",
                        LogLUDateTime = now,
                        LogLUBy = who
                    }).ToList();
                db.DlrContractCancelDtls.AddRange(groupedDtls);

                await db.SaveChangesAsync();
                await tx.CommitAsync();
                return Results.Ok(new { contractCNo = no, dealerCode = dealer.DealerCode, status = "P", details = groupedDtls.Count, cars = builtCars.Count });
            }
            catch
            {
                await tx.RollbackAsync();
                db.ChangeTracker.Clear();
                throw;
            }
        }).RequireAuthorization();

        // =========================================================================
        // 3. FrmSearchRetailContract — Tra cứu Hợp đồng bán lẻ & Xe hợp đồng
        // =========================================================================
        app.MapGet("/api/sales/retail-contracts/search", async (
            AppDbContext db, ITenantContext t, ClaimsPrincipal user,
            string? dlrContractNo, string? dlrContractNoUser, string? dealerCode,
            string? cusName, string? idCardNo, string? smCode, string? modelCode,
            string? status, string? flagDealFinish, DateTime? dateFrom, DateTime? dateTo, bool? onlyRemain) =>
        {
            var (scopeDenied, dcFilter) = await SalesScopeHelper.ScopeDealerFilterAsync(user, db, t.OrgId, dealerCode);
            if (scopeDenied != null) return scopeDenied;

            var q = db.DlrContracts.Where(c => c.OrgId == t.OrgId && c.FlagActive == "1");
            if (!string.IsNullOrWhiteSpace(dlrContractNo))
            {
                var k = $"%{LikeEsc(dlrContractNo.Trim())}%";
                q = q.Where(c => EF.Functions.Like(c.DlrContractNo, k, "\\"));
            }
            if (!string.IsNullOrWhiteSpace(dlrContractNoUser))
            {
                var k = $"%{LikeEsc(dlrContractNoUser.Trim())}%";
                q = q.Where(c => EF.Functions.Like(c.DlrContractNoUser, k, "\\"));
            }
            if (dcFilter != null)
            {
                q = q.Where(c => c.DealerCode.ToUpper() == dcFilter);
            }
            if (!string.IsNullOrWhiteSpace(cusName))
            {
                var k = $"%{LikeEsc(cusName.Trim())}%";
                q = q.Where(c => EF.Functions.Like(c.CustomerName, k, "\\"));
            }
            if (!string.IsNullOrWhiteSpace(idCardNo))
            {
                var k = $"%{LikeEsc(idCardNo.Trim())}%";
                q = q.Where(c => EF.Functions.Like(c.IDCardNo, k, "\\"));
            }
            if (!string.IsNullOrWhiteSpace(smCode))
            {
                var k = smCode.Trim().ToUpperInvariant();
                q = q.Where(c => c.SalesManCode.ToUpper() == k);
            }
            if (!string.IsNullOrWhiteSpace(status))
            {
                var st = status.Trim().ToUpperInvariant();
                q = q.Where(c => c.Status == st);
            }
            if (!string.IsNullOrWhiteSpace(flagDealFinish))
            {
                var fdf = flagDealFinish.Trim();
                q = q.Where(c => c.FlagDealFinish == fdf);
            }
            if (dateFrom.HasValue) q = q.Where(c => c.CreatedAt >= dateFrom.Value.Date);
            if (dateTo.HasValue) q = q.Where(c => c.CreatedAt <= dateTo.Value.Date.AddDays(1).AddTicks(-1));

            // Lọc modelCode và onlyRemain trên IQueryable TRƯỚC .Take(300)
            if (!string.IsNullOrWhiteSpace(modelCode))
            {
                var mc = modelCode.Trim().ToUpperInvariant();
                var ctrNosModel = db.DlrContractDetails.Where(d => d.OrgId == t.OrgId && d.DlrContractNo != null && d.ModelCode.ToUpper() == mc).Select(d => d.DlrContractNo!);
                q = q.Where(c => ctrNosModel.Contains(c.DlrContractNo));
            }
            var remainOnly = onlyRemain ?? true;
            if (remainOnly)
            {
                q = q.Where(c =>
                    db.DlrContractCars.Any(cc => cc.OrgId == t.OrgId && cc.DlrContractNo == c.DlrContractNo && cc.FlagCancel == "0" && cc.FlagDelivery == "0")
                    || !db.DlrContractCars.Any(cc => cc.OrgId == t.OrgId && cc.DlrContractNo == c.DlrContractNo));
            }

            var contracts = await q.OrderByDescending(c => c.Id).Take(300).AsNoTracking().ToListAsync();
            var cNos = contracts.Select(c => c.DlrContractNo).ToList();

            var dtls = await db.DlrContractDetails.Where(d => d.OrgId == t.OrgId && d.DlrContractNo != null && cNos.Contains(d.DlrContractNo)).AsNoTracking().ToListAsync();
            var cCars = await db.DlrContractCars.Where(c => c.OrgId == t.OrgId && cNos.Contains(c.DlrContractNo)).AsNoTracking().ToListAsync();

            if (!string.IsNullOrWhiteSpace(modelCode))
            {
                var mc = modelCode.Trim().ToUpperInvariant();
                dtls = dtls.Where(d => d.ModelCode.Equals(mc, StringComparison.OrdinalIgnoreCase)).ToList();
                cCars = cCars.Where(c => string.Equals(c.ModelCode, mc, StringComparison.OrdinalIgnoreCase)).ToList();
            }

            var models = (await db.CarModelStds.Where(m => m.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(m => m.ModelCode, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First().ModelName ?? "", StringComparer.OrdinalIgnoreCase);
            var specs = (await db.CarSpecs.Where(s => s.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(s => s.SpecCode, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First().SpecDesc ?? "", StringComparer.OrdinalIgnoreCase);
            var colors = await db.MstCarColors.Where(c => c.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var smMap = (await db.SalesMen.Where(s => s.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(s => s.SalesManCode, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First().SalesManName, StringComparer.OrdinalIgnoreCase);
            var custMap = (await db.DealerCustomers.Where(c => c.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(c => c.CustomerCode, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

            var cMap = contracts.ToDictionary(c => c.DlrContractNo, c => c, StringComparer.OrdinalIgnoreCase);

            var items = new List<object>();
            var idx = 0;
            foreach (var d in dtls)
            {
                if (d.DlrContractNo == null || !cMap.TryGetValue(d.DlrContractNo, out var ctr)) continue;
                var lineCars = cCars.Where(x => x.DlrContractNo.Equals(d.DlrContractNo, StringComparison.OrdinalIgnoreCase)
                    && string.Equals(x.ModelCode, d.ModelCode, StringComparison.OrdinalIgnoreCase)
                    && (string.IsNullOrEmpty(d.SpecCode) || string.Equals(x.SpecCode, d.SpecCode, StringComparison.OrdinalIgnoreCase))
                    && (string.IsNullOrEmpty(d.ColorCode) || string.Equals(x.ColorCode, d.ColorCode, StringComparison.OrdinalIgnoreCase))).ToList();
                var qtyCancel = lineCars.Count(x => x.FlagCancel == "1");
                var qtyDlv = lineCars.Count(x => x.FlagDelivery == "1");
                var qtyRemain = lineCars.Count > 0 ? lineCars.Count(x => x.FlagCancel == "0" && x.FlagDelivery == "0") : d.Qty;
                if (remainOnly && qtyRemain <= 0) continue;

                custMap.TryGetValue(ctr.CustomerCode, out var cust);
                var col = colors.FirstOrDefault(c => c.ModelCode.Equals(d.ModelCode, StringComparison.OrdinalIgnoreCase)
                    && string.Equals(c.ColorCode, d.ColorCode, StringComparison.OrdinalIgnoreCase));
                items.Add(new
                {
                    index = ++idx,
                    dlrContractNo = ctr.DlrContractNo,
                    dlrContractNoUser = ctr.DlrContractNoUser,
                    createdDate = ctr.CreatedAt,
                    ctr.DealerCode,
                    ctr.Status,
                    ctr.FlagDealFinish,
                    d.ModelCode,
                    modelName = models.GetValueOrDefault(d.ModelCode) ?? "",
                    d.SpecCode,
                    specDesc = d.SpecCode != null ? specs.GetValueOrDefault(d.SpecCode) ?? "" : "",
                    d.ColorCode,
                    colorName = col != null ? $"{col.ColorExtNameVN}/{col.ColorIntNameVN}" : (d.ColorCode ?? ""),
                    qty = d.Qty,
                    qtyCancel,
                    qtyDelivery = qtyDlv,
                    qtyRemain,
                    customerCode = ctr.CustomerCode,
                    customerName = cust?.FullName ?? ctr.CustomerName,
                    customerAddress = cust?.Address ?? "",
                    customerPhone = cust?.PhoneNo ?? "",
                    idCardNo = cust?.IDCardNo ?? ctr.IDCardNo,
                    dateOfBirth = cust?.DateOfBirth ?? ctr.DateOfBirth,
                    smCode = ctr.SalesManCode,
                    smName = smMap.GetValueOrDefault(ctr.SalesManCode) ?? ""
                });
            }

            var carsOut = cCars
                .Where(c => !remainOnly || (c.FlagCancel == "0" && c.FlagDelivery == "0"))
                .Select((c, i) =>
                {
                    var col = colors.FirstOrDefault(x => string.Equals(x.ModelCode, c.ModelCode, StringComparison.OrdinalIgnoreCase)
                        && string.Equals(x.ColorCode, c.ColorCode, StringComparison.OrdinalIgnoreCase));
                    return new
                    {
                        index = i + 1,
                        c.CtrCarId,
                        c.DlrContractNo,
                        c.ModelCode,
                        modelName = c.ModelCode != null ? models.GetValueOrDefault(c.ModelCode) ?? "" : "",
                        c.SpecCode,
                        specDesc = c.SpecCode != null ? specs.GetValueOrDefault(c.SpecCode) ?? "" : "",
                        c.ColorCode,
                        colorPairVn = col != null ? $"{col.ColorExtNameVN}/{col.ColorIntNameVN}" : "",
                        colorPairEn = col != null ? $"{col.ColorExtName}/{col.ColorIntName}" : "",
                        c.DlvExpectedDate,
                        c.FlagCancel,
                        c.FlagDelivery,
                        c.UnitPrice
                    };
                }).ToList();

            return Results.Ok(new { count = items.Count, items, cars = carsOut });
        }).RequireAuthorization();

        // =========================================================================
        // 4. FrmNewDocReqDealerTCG — Tạo mới Đề nghị cấp hồ sơ xe TCG
        // =========================================================================
        app.MapGet("/api/sales/doc-req-dealer-tcg/gen-no", async (AppDbContext db, ITenantContext t) =>
        {
            var prefix = "DRTCG" + DateTime.Now.ToString("yyyyMMdd");
            var existing = await db.DocReqs
                .Where(x => x.OrgId == t.OrgId && x.DocReqNo.StartsWith(prefix))
                .Select(x => x.DocReqNo)
                .ToListAsync();
            var next = existing.Count + 1;
            var code = $"{prefix}-{next:000}";
            while (existing.Any(e => e.Equals(code, StringComparison.OrdinalIgnoreCase)))
            {
                next++;
                code = $"{prefix}-{next:000}";
            }
            return Results.Ok(new { drListCode = code });
        }).RequireAuthorization();

        app.MapGet("/api/sales/doc-req-dealer-tcg/eligible-cars", async (
            AppDbContext db, ITenantContext t, ClaimsPrincipal user, string? dealerCode, string? vin, string? carId, string? modelCode) =>
        {
            var (scopeDenied, dcFilter) = await SalesScopeHelper.ScopeDealerFilterAsync(user, db, t.OrgId, dealerCode);
            if (scopeDenied != null) return scopeDenied;

            var cq = db.CarVinMasters.Where(c => c.OrgId == t.OrgId && c.CarCancelDate == null);
            if (dcFilter != null)
            {
                cq = cq.Where(c => c.DealerCode != null && c.DealerCode.ToUpper() == dcFilter);
            }
            if (!string.IsNullOrWhiteSpace(vin))
            {
                var v = $"%{LikeEsc(vin.Trim())}%";
                cq = cq.Where(c => EF.Functions.Like(c.VIN, v, "\\"));
            }
            if (!string.IsNullOrWhiteSpace(carId))
            {
                var cid = $"%{LikeEsc(carId.Trim())}%";
                cq = cq.Where(c => c.CarId != null && EF.Functions.Like(c.CarId, cid, "\\"));
            }
            if (!string.IsNullOrWhiteSpace(modelCode))
            {
                var mc = modelCode.Trim().ToUpperInvariant();
                cq = cq.Where(c => c.ModelCode != null && c.ModelCode.ToUpper() == mc);
            }

            // Lọc activeTcgVins, hasTcgGrt, hasDoA2 trên IQueryable TRƯỚC .Take(300)
            var activeTcgVinsQ = from d in db.DocReqCars.Where(x => x.OrgId == t.OrgId && x.DRDtlStatus != "C" && x.DRDtlStatus != "R")
                                 join h in db.DocReqs.Where(x => x.OrgId == t.OrgId && x.TypeCRR == "DEALERTCG" && x.Status != "C" && x.Status != "R")
                                     on d.DocReqId equals h.Id
                                 select d.Vin;
            var tcgGrtCarIdsQ = from d in db.BankGuaranteeDtls.Where(x => x.OrgId == t.OrgId && x.CarId != null && x.GuaranteeDetailStatus == "A")
                                join h in db.BankGuarantees.Where(x => x.OrgId == t.OrgId && x.BankCode == "TCGBANK" && x.Status != "R" && x.Status != "C")
                                    on d.GuaranteeId equals h.Id
                                select d.CarId!;
            var doApprovedQ = from d in db.DeliveryOrderCars.Where(x => x.OrgId == t.OrgId)
                              join h in db.DeliveryOrders.Where(x => x.OrgId == t.OrgId && (x.Status == "A2" || x.Status == "F"))
                                  on d.DoId equals h.Id
                              select new { d.Vin, d.CarId };
            cq = cq.Where(c => !activeTcgVinsQ.Contains(c.VIN)
                && tcgGrtCarIdsQ.Contains(c.CarId ?? c.VIN)
                && doApprovedQ.Any(d => d.Vin == c.VIN || (d.CarId != null && d.CarId == (c.CarId ?? c.VIN))));

            var cars = await cq.OrderByDescending(c => c.Id).Take(300).AsNoTracking().ToListAsync();
            var carIds = cars.Select(c => c.CarId ?? c.VIN).Distinct().ToList();
            var vins = cars.Select(c => c.VIN).Distinct().ToList();

            var doApprovedKeys = await (from d in db.DeliveryOrderCars.Where(x => x.OrgId == t.OrgId && (vins.Contains(x.Vin) || (x.CarId != null && carIds.Contains(x.CarId))))
                                        join h in db.DeliveryOrders.Where(x => x.OrgId == t.OrgId && (x.Status == "A2" || x.Status == "F"))
                                            on d.DoId equals h.Id
                                        select new { d.Vin, d.CarId, d.DeliveryEndDate }).ToListAsync();

            var tcgGrts = await (from d in db.BankGuaranteeDtls.Where(x => x.OrgId == t.OrgId && x.CarId != null && carIds.Contains(x.CarId) && x.GuaranteeDetailStatus == "A")
                                 join h in db.BankGuarantees.Where(x => x.OrgId == t.OrgId && x.BankCode == "TCGBANK")
                                     on d.GuaranteeId equals h.Id
                                 select new { d.CarId, d.GrtValue, d.GuaranteeDetailStatus, h.BankGuaranteeNo, h.BankCode }).ToListAsync();

            var specs = (await db.CarSpecs.Where(s => s.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(s => s.SpecCode, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First().SpecDesc ?? "", StringComparer.OrdinalIgnoreCase);
            var colors = await db.MstCarColors.Where(c => c.OrgId == t.OrgId).AsNoTracking().ToListAsync();

            var items = cars.Select((c, i) =>
            {
                var cid = c.CarId ?? c.VIN;
                var grt = tcgGrts.FirstOrDefault(g => string.Equals(g.CarId, cid, StringComparison.OrdinalIgnoreCase));
                var dlv = doApprovedKeys.FirstOrDefault(d => d.Vin.Equals(c.VIN, StringComparison.OrdinalIgnoreCase) || string.Equals(d.CarId, cid, StringComparison.OrdinalIgnoreCase));
                var col = colors.FirstOrDefault(x => string.Equals(x.ModelCode, c.ModelCode, StringComparison.OrdinalIgnoreCase) && string.Equals(x.ColorCode, c.ColorCode, StringComparison.OrdinalIgnoreCase));
                var price = c.UnitPriceActual ?? 0m;
                var grtVal = grt?.GrtValue ?? 0m;
                return new
                {
                    index = i + 1,
                    carId = cid,
                    vin = c.VIN,
                    c.DealerCode,
                    c.ModelCode,
                    c.SpecCode,
                    description = c.SpecCode != null ? specs.GetValueOrDefault(c.SpecCode) ?? "" : "",
                    c.ColorCode,
                    colorNameVn = col != null ? $"{col.ColorExtNameVN}/{col.ColorIntNameVN}" : "",
                    c.EngineNo,
                    unitPriceActual = price,
                    guaranteeValue = grtVal,
                    grtPercent = price > 0m ? Math.Round(grtVal * 100m / price, 2) : 0m,
                    bankGuaranteeNo = grt?.BankGuaranteeNo ?? "",
                    hasTcgGrt = grt != null,
                    hasDoA2 = dlv != null,
                    doDeliveryEndDate = dlv?.DeliveryEndDate
                };
            }).ToList();

            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();

        app.MapPost("/api/sales/doc-req-dealer-tcg", async (
            SalesNewDocReqTcgDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            var code = (dto.DRListCode ?? "").Trim().ToUpperInvariant();
            if (code.Length < 5)
                return Results.BadRequest(new { error = "ErrHTC.CarDocReqTCGCreateDealer_InvalidDRTCGListCode", message = "Số đề nghị giấy tờ TCG phải >= 5 ký tự." });

            var lines = dto.Cars ?? new List<SalesNewDocReqTcgCarDto>();
            if (lines.Count == 0)
                return Results.BadRequest(new { error = "ErrHTC.CarDocReqTCGCreateDealer_TableDetailBeBlank", message = "Chưa có chi tiết xe." });

            var vins = lines.Select(l => (l.Vin ?? "").Trim().ToUpperInvariant()).ToList();
            var dup = vins.GroupBy(v => v).FirstOrDefault(g => g.Count() > 1);
            if (dup != null)
                return Results.BadRequest(new { error = "ErrHTC.CarDocReqTCGCreateDealer_DuplicateKeyDetail", message = $"VIN '{dup.Key}' bị trùng trong danh sách." });

            if (await db.DocReqs.AnyAsync(d => d.OrgId == t.OrgId && d.DocReqNo.ToUpper() == code))
                return Results.Conflict(new { error = "ErrHTC.CarDocReqTCGCreateDealer_InvalidDRTCGListCode", message = $"Số đề nghị '{code}' đã tồn tại." });

            var cars = await db.CarVinMasters.Where(c => c.OrgId == t.OrgId && vins.Contains(c.VIN.ToUpper())).AsNoTracking().ToListAsync();
            var carIds = cars.Select(c => c.CarId ?? c.VIN).Distinct().ToList();

            var activeTcgVins = (await (from d in db.DocReqCars.Where(x => x.OrgId == t.OrgId && vins.Contains(x.Vin.ToUpper()) && x.DRDtlStatus != "C" && x.DRDtlStatus != "R")
                                        join h in db.DocReqs.Where(x => x.OrgId == t.OrgId && x.TypeCRR == "DEALERTCG" && x.Status != "C" && x.Status != "R")
                                            on d.DocReqId equals h.Id
                                        select d.Vin).ToListAsync()).ToHashSet(StringComparer.OrdinalIgnoreCase);

            var grtRows = await (from d in db.BankGuaranteeDtls.Where(x => x.OrgId == t.OrgId && x.CarId != null && carIds.Contains(x.CarId) && x.GuaranteeDetailStatus != "R" && x.GuaranteeDetailStatus != "C")
                                 join h in db.BankGuarantees.Where(x => x.OrgId == t.OrgId && (x.Status == "A" || x.Status == "F")) on d.GuaranteeId equals h.Id
                                 select new { d.CarId, d.GuaranteeDetailStatus, d.GrtValue, h.BankCode }).ToListAsync();

            var doRows = await (from d in db.DeliveryOrderCars.Where(x => x.OrgId == t.OrgId && (vins.Contains(x.Vin.ToUpper()) || (x.CarId != null && carIds.Contains(x.CarId))))
                                join h in db.DeliveryOrders.Where(x => x.OrgId == t.OrgId && (x.Status == "A2" || x.Status == "F"))
                                    on d.DoId equals h.Id
                                select new { d.Vin, d.CarId }).ToListAsync();

            var builtCars = new List<DocReqCar>();
            string firstDealer = "";
            foreach (var row in lines)
            {
                var v = (row.Vin ?? "").Trim().ToUpperInvariant();
                var cidInput = (row.CarId ?? "").Trim().ToUpperInvariant();
                var dCodeInput = (row.DealerCode ?? "").Trim().ToUpperInvariant();

                var car = cars.FirstOrDefault(c => c.VIN.Equals(v, StringComparison.OrdinalIgnoreCase)
                    && (string.IsNullOrEmpty(cidInput) || string.Equals(c.CarId ?? c.VIN, cidInput, StringComparison.OrdinalIgnoreCase))
                    && (string.IsNullOrEmpty(dCodeInput) || string.Equals(c.DealerCode, dCodeInput, StringComparison.OrdinalIgnoreCase)));
                if (car == null)
                    return Results.BadRequest(new { error = "ErrHTC.CommonAppData_CarDocReqTCGCreateDealer_CarIdNotFound", message = $"Không tìm thấy xe VIN '{v}' / CarId '{cidInput}' thuộc đại lý '{dCodeInput}'." });

                var targetDlr = (car.DealerCode ?? dCodeInput).Trim().ToUpperInvariant();
                var denied = await SalesScopeHelper.CheckDealerAccessAsync(user, db, t.OrgId, targetDlr);
                if (denied != null) return denied;

                var cid = car.CarId ?? car.VIN;
                if (activeTcgVins.Contains(car.VIN))
                    return Results.BadRequest(new { error = "ErrHTC.CarDocReqTCGCreateDealer_CarIdBelongToAnotherDocReq", message = $"Xe '{cid}' đã thuộc một Đề nghị HS TCG khác." });

                var carGrts = grtRows.Where(g => string.Equals(g.CarId, cid, StringComparison.OrdinalIgnoreCase)).ToList();
                if (carGrts.Count == 0)
                    return Results.BadRequest(new { error = "ErrHTC.CarDocReqTCGCreateDealer_InvalidGuarantee", message = $"Xe '{cid}' chưa có bảo lãnh hợp lệ." });
                if (carGrts.Any(g => g.GuaranteeDetailStatus != "A"))
                    return Results.BadRequest(new { error = "ErrHTC.CarDocReqTCGCreateDealer_InvalidGuaranteeDetailStatus", message = $"Bảo lãnh của xe '{cid}' chưa ở trạng thái 'A'." });
                if (carGrts.Any(g => g.BankCode != "TCGBANK"))
                    return Results.BadRequest(new { error = "ErrHTC.CarDocReqTCGCreateDealer_GuaranteeDetail_InvalidBackCode", message = $"Xe '{cid}' phải thuộc ngân hàng bảo lãnh 'TCGBANK'." });

                var hasDo = doRows.Any(d => d.Vin.Equals(car.VIN, StringComparison.OrdinalIgnoreCase) || string.Equals(d.CarId, cid, StringComparison.OrdinalIgnoreCase));
                if (!hasDo)
                    return Results.BadRequest(new { error = "ErrHTC.CarDocReqTCGCreateDealer_NotFoundCDODA2", message = $"Xe '{cid}' chưa có Lệnh xuất xe (A2/F)." });

                if (string.IsNullOrEmpty(firstDealer)) firstDealer = targetDlr;
                builtCars.Add(new DocReqCar
                {
                    OrgId = t.OrgId,
                    Vin = car.VIN,
                    CarId = cid,
                    DealerCode = targetDlr,
                    ModelCode = car.ModelCode,
                    ColorCode = car.ColorCode,
                    EngineNo = car.EngineNo,
                    SoCode = car.SOCode,
                    UnitPriceActual = car.UnitPriceActual,
                    AmountTotal = car.UnitPriceActual ?? 0m,
                    DRDtlStatus = "P",
                    DRListCode = code,
                    Remark = row.Remark?.Trim(),
                    LogLUDateTime = DateTime.Now,
                    LogLUBy = user.Identity?.Name ?? "system"
                });
            }

            // Luật 3 ngày làm việc (Biz.HTC.WH.cs:79678-79828):
            // Nếu đại lý có ĐNGT TCG ở trạng thái A1 quá 3 ngày làm việc (>= 4 ngày làm việc tới hiện tại) -> mọi xe tạo mới phải hoàn thành nghĩa vụ thanh toán 100%
            var oldestA1Date = await (from d in db.DocReqCars.Where(x => x.OrgId == t.OrgId && x.DRDtlStatus == "A1")
                                      join h in db.DocReqs.Where(x => x.OrgId == t.OrgId && x.TypeCRR == "DEALERTCG" && x.DealerCode.ToUpper() == firstDealer)
                                          on d.DocReqId equals h.Id
                                      select (DateTime?)(d.ApprovedDate1 ?? h.CreatedAt)).OrderBy(dt => dt).FirstOrDefaultAsync();
            if (oldestA1Date.HasValue)
            {
                var startD = oldestA1Date.Value.Date;
                var endD = DateTime.Now.Date;
                var calRows = await db.MstCalendars.Where(c => c.OrgId == t.OrgId && c.CalendarType == "WorkingDay" && c.StatusValue == "0" && c.Date >= startD && c.Date <= endD).CountAsync();
                int workingDays;
                if (calRows > 0 || await db.MstCalendars.AnyAsync(c => c.OrgId == t.OrgId && c.CalendarType == "WorkingDay"))
                {
                    workingDays = calRows;
                }
                else
                {
                    workingDays = 0;
                    for (var cur = startD; cur <= endD; cur = cur.AddDays(1))
                        if (cur.DayOfWeek != DayOfWeek.Saturday && cur.DayOfWeek != DayOfWeek.Sunday) workingDays++;
                }

                if (workingDays >= 4)
                {
                    var pmtDepositMap = await (from pd in db.PmtPaymentDetails.Where(x => x.OrgId == t.OrgId && x.CarId != null && carIds.Contains(x.CarId) && x.GuaranteeNo == null)
                                               join p in db.PmtPayments.Where(x => x.OrgId == t.OrgId && x.PaymentStatus == "F")
                                                   on pd.PaymentNo equals p.PaymentNo
                                               select new { pd.CarId, Amount = pd.AmountTotal ?? pd.Amount ?? 0m }).ToListAsync();
                    foreach (var built in builtCars)
                    {
                        var cid = built.CarId ?? built.Vin;
                        var price = built.UnitPriceActual ?? 0m;
                        var depPaid = pmtDepositMap.Where(x => string.Equals(x.CarId, cid, StringComparison.OrdinalIgnoreCase)).Sum(x => x.Amount);
                        var grtVal = grtRows.Where(g => string.Equals(g.CarId, cid, StringComparison.OrdinalIgnoreCase) && g.GuaranteeDetailStatus == "F").Sum(g => g.GrtValue);
                        var dutyPct = price > 0m ? ((depPaid + grtVal) * 100m / price) : 0m;
                        if (dutyPct < 100m)
                        {
                            return Results.BadRequest(new
                            {
                                error = "ErrHTC.CarDocReqTCGCreateDealer_CarIdNotDutyCompleted01",
                                message = $"Đại lý '{firstDealer}' có ĐNGT TCG A1 quá 3 ngày làm việc ({workingDays} ngày); xe '{cid}' mới hoàn thành {dutyPct:0.##}% nghĩa vụ thanh toán (< 100%)."
                            });
                        }
                    }
                }
            }

            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var now = DateTime.Now;
            await using var tx = await db.Database.BeginTransactionAsync();
            try
            {
                var head = new DocReq
                {
                    OrgId = t.OrgId,
                    DocReqNo = code,
                    DealerCode = firstDealer,
                    Status = "P",
                    TypeCRR = "DEALERTCG",
                    CreatedAt = now,
                    CreatedBy = who,
                    Remark = dto.Remark?.Trim(),
                    DRTCGListCode = code,
                    DRTCGListStatus = "P"
                };
                db.DocReqs.Add(head);
                await db.SaveChangesAsync();

                foreach (var c in builtCars) c.DocReqId = head.Id;
                db.DocReqCars.AddRange(builtCars);
                await db.SaveChangesAsync();
                await tx.CommitAsync();

                return Results.Ok(new { drListCode = code, status = "P", typeCRR = "DEALERTCG", dealerCode = firstDealer, cars = builtCars.Count });
            }
            catch
            {
                await tx.RollbackAsync();
                db.ChangeTracker.Clear();
                throw;
            }
        }).RequireAuthorization();

        // =========================================================================
        // 5. FrmSearchSO — Tra cứu Đơn đặt hàng SO (Ord_SalesOrder)
        // =========================================================================
        app.MapGet("/api/sales/search-so", async (
            AppDbContext db, ITenantContext t, ClaimsPrincipal user,
            string? soCode, string? dealerCode, string? status, string? orderType,
            DateTime? createdFrom, DateTime? createdTo, DateTime? approvedFrom, DateTime? approvedTo) =>
        {
            var (scopeDenied, dcFilter) = await SalesScopeHelper.ScopeDealerFilterAsync(user, db, t.OrgId, dealerCode);
            if (scopeDenied != null) return scopeDenied;

            var q = db.SalesOrders.Where(o => o.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(soCode))
            {
                var k = $"%{LikeEsc(soCode.Trim())}%";
                q = q.Where(o => EF.Functions.Like(o.SoCode, k, "\\"));
            }
            if (dcFilter != null)
            {
                q = q.Where(o => o.DealerCode.ToUpper() == dcFilter);
            }
            if (!string.IsNullOrWhiteSpace(status))
            {
                var st = status.Trim().ToUpperInvariant();
                q = q.Where(o => o.Status == st);
            }
            if (!string.IsNullOrWhiteSpace(orderType))
            {
                var ot = orderType.Trim();
                q = q.Where(o => o.OrderType == ot);
            }
            if (createdFrom.HasValue) q = q.Where(o => o.CreatedAt >= createdFrom.Value.Date);
            if (createdTo.HasValue) q = q.Where(o => o.CreatedAt <= createdTo.Value.Date.AddDays(1).AddTicks(-1));
            if (approvedFrom.HasValue) q = q.Where(o => o.ApprovedDate != null && o.ApprovedDate >= approvedFrom.Value.Date);
            if (approvedTo.HasValue) q = q.Where(o => o.ApprovedDate != null && o.ApprovedDate <= approvedTo.Value.Date.AddDays(1).AddTicks(-1));

            var orders = await q.OrderByDescending(o => o.Id).Take(300).AsNoTracking().ToListAsync();
            var ids = orders.Select(o => o.Id).ToList();
            var lines = await db.SalesOrderLines.Where(l => l.OrgId == t.OrgId && ids.Contains(l.SalesOrderId)).AsNoTracking().ToListAsync();
            var dealers = await db.Dealers.Where(d => d.OrgId == t.OrgId)
                .ToDictionaryAsync(d => d.DealerCode, d => d.DealerName, StringComparer.OrdinalIgnoreCase);

            var items = orders.Select((o, i) =>
            {
                var ls = lines.Where(l => l.SalesOrderId == o.Id).ToList();
                return new
                {
                    index = i + 1,
                    soCode = o.SoCode,
                    o.DealerCode,
                    dealerName = dealers.GetValueOrDefault(o.DealerCode) ?? "",
                    o.OrderType,
                    o.PayType,
                    o.Status,
                    o.SPCode,
                    createdDate = o.CreatedAt,
                    approvedDate = o.ApprovedDate ?? o.ApprovedDate2 ?? o.Approved2At,
                    o.DepositDutyEndDate,
                    o.GrtEndDate,
                    o.CarDueDate,
                    lineCount = ls.Count,
                    requestedQty = ls.Sum(l => l.RequestedQuantity),
                    approvedQty = ls.Sum(l => l.ApprovedQuantity ?? 0)
                };
            }).ToList();

            var orderById = orders.ToDictionary(o => o.Id, o => o.SoCode);
            var details = lines.Select(l => new
            {
                soCode = orderById.GetValueOrDefault(l.SalesOrderId) ?? "",
                l.ModelCode,
                l.SpecCode,
                l.ColorCode,
                l.YearProduction,
                l.RequestedQuantity,
                l.ApprovedQuantity,
                l.UnitPrice,
                l.UnitPriceInit,
                l.ApprovedDate,
                l.Remark
            }).ToList();

            return Results.Ok(new { count = items.Count, items, details });
        }).RequireAuthorization();

        // =========================================================================
        // 6. FrmPivotSo — Tổng hợp Pivot Đơn đặt hàng (Ord_SalesOrderDetail)
        // =========================================================================
        app.MapGet("/api/sales/pivot-so", async (
            AppDbContext db, ITenantContext t, ClaimsPrincipal user,
            string? soCode, string? dealerCode, string? orderType, string? soStatus,
            DateTime? dateFrom, DateTime? dateTo, DateTime? monthOrderFrom, DateTime? monthOrderTo) =>
        {
            var (scopeDenied, dcFilter) = await SalesScopeHelper.ScopeDealerFilterAsync(user, db, t.OrgId, dealerCode);
            if (scopeDenied != null) return scopeDenied;

            var q = db.SalesOrders.Where(o => o.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(soCode))
            {
                var k = $"%{LikeEsc(soCode.Trim())}%";
                q = q.Where(o => EF.Functions.Like(o.SoCode, k, "\\") || (o.SORCode != null && EF.Functions.Like(o.SORCode, k, "\\")));
            }
            if (dcFilter != null)
            {
                q = q.Where(o => o.DealerCode.ToUpper() == dcFilter);
            }
            if (!string.IsNullOrWhiteSpace(orderType))
            {
                var ot = orderType.Trim().ToUpperInvariant();
                if (ot == "P" || ot == "PLAN") q = q.Where(o => o.OrderType == "P" || o.OrderType == "Plan");
                else if (ot == "U" || ot == "UNPLAN") q = q.Where(o => o.OrderType == "U" || o.OrderType == "UnPlan");
                else q = q.Where(o => o.OrderType == orderType.Trim());
            }
            if (!string.IsNullOrWhiteSpace(soStatus))
                q = q.Where(o => o.Status == soStatus.Trim().ToUpperInvariant());
            if (dateFrom.HasValue) q = q.Where(o => o.CreatedAt >= dateFrom.Value.Date);
            if (dateTo.HasValue) q = q.Where(o => o.CreatedAt <= dateTo.Value.Date.AddDays(1).AddTicks(-1));
            if (monthOrderFrom.HasValue)
            {
                var mf = new DateTime(monthOrderFrom.Value.Year, monthOrderFrom.Value.Month, 1);
                q = q.Where(o => (o.OrderMonth ?? o.CreatedAt) >= mf);
            }
            if (monthOrderTo.HasValue)
            {
                var mt = new DateTime(monthOrderTo.Value.Year, monthOrderTo.Value.Month, 1).AddMonths(1).AddTicks(-1);
                q = q.Where(o => (o.OrderMonth ?? o.CreatedAt) <= mt);
            }

            var orders = await q.OrderByDescending(o => o.Id).Take(500).AsNoTracking().ToListAsync();
            var ids = orders.Select(o => o.Id).ToList();
            var lines = await db.SalesOrderLines.Where(l => l.OrgId == t.OrgId && ids.Contains(l.SalesOrderId)).AsNoTracking().ToListAsync();

            var dealers = (await db.Dealers.Where(d => d.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(d => d.DealerCode, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
            var provMap = (await db.MstProvinces.Where(p => p.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(p => p.ProvinceCode, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First().AreaCode ?? "", StringComparer.OrdinalIgnoreCase);
            var models = (await db.CarModelStds.Where(m => m.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(m => m.ModelCode, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First().ModelName ?? "", StringComparer.OrdinalIgnoreCase);
            var specs = (await db.CarSpecs.Where(s => s.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(s => s.SpecCode, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
            var colors = await db.MstCarColors.Where(c => c.OrgId == t.OrgId).AsNoTracking().ToListAsync();

            var orderById = orders.ToDictionary(o => o.Id, o => o);

            var raw = lines.Select(l =>
            {
                var o = orderById[l.SalesOrderId];
                dealers.TryGetValue(o.DealerCode, out var dl);
                CarSpec? sp = l.SpecCode != null ? specs.GetValueOrDefault(l.SpecCode) : null;
                var col = colors.FirstOrDefault(c => c.ModelCode.Equals(l.ModelCode, StringComparison.OrdinalIgnoreCase)
                    && string.Equals(c.ColorCode, l.ColorCode, StringComparison.OrdinalIgnoreCase));
                var rq = l.RequestedQuantity;
                var aprv = l.ApprovedQuantity ?? 0;
                var cancelQty = (o.Status == "F" || o.Status == "C") ? Math.Max(0, rq - aprv) : 0;
                var unapproved = Math.Max(0, rq - aprv - cancelQty);
                var price = l.UnitPriceInit ?? l.UnitPrice;
                var totalAmt = price * rq;
                var areaCode = (dl?.ProvinceCode != null && provMap.TryGetValue(dl.ProvinceCode, out var ac)) ? ac : "";

                return new
                {
                    o.SoCode,
                    sorCode = o.SORCode ?? "",
                    o.DealerCode,
                    dealerName = dl?.DealerName ?? "",
                    areaCode,
                    htcStaffInCharge = dl?.HTCStaffInCharge ?? "",
                    soType = o.OrderType,
                    spCode = o.SPCode ?? "",
                    sorStatus = o.Status,
                    monthOrder = (o.OrderMonth ?? o.CreatedAt).ToString("yyyy-MM"),
                    createDate = o.CreatedAt,
                    aprvDate = l.ApprovedDate ?? o.ApprovedDate,
                    l.ModelCode,
                    modelName = models.GetValueOrDefault(l.ModelCode) ?? "",
                    specCode = l.SpecCode ?? "",
                    description = sp?.SpecDesc ?? "",
                    ocnCode = sp?.OCNCode ?? "",
                    colorCode = l.ColorCode ?? "",
                    colorPairVn = col != null ? $"{col.ColorExtNameVN}/{col.ColorIntNameVN}" : "",
                    rqQuantity = rq,
                    aprvQuantity = aprv,
                    cancelQuantityTotal = cancelQty,
                    unApprovedQuantityTotal = unapproved,
                    unitPrice = price,
                    totalAmount = totalAmt
                };
            }).ToList();

            var summary = raw.GroupBy(r => new { r.DealerCode, r.dealerName, r.ModelCode, r.specCode, r.colorCode, r.sorStatus })
                .Select((g, i) => new
                {
                    index = i + 1,
                    g.Key.DealerCode,
                    g.Key.dealerName,
                    g.Key.ModelCode,
                    modelName = g.First().modelName,
                    g.Key.specCode,
                    description = g.First().description,
                    g.Key.colorCode,
                    colorPairVn = g.First().colorPairVn,
                    status = g.Key.sorStatus,
                    rqQuantity = g.Sum(x => x.rqQuantity),
                    aprvQuantity = g.Sum(x => x.aprvQuantity),
                    cancelQuantityTotal = g.Sum(x => x.cancelQuantityTotal),
                    unApprovedQuantityTotal = g.Sum(x => x.unApprovedQuantityTotal),
                    totalAmount = g.Sum(x => x.totalAmount)
                })
                .OrderBy(x => x.DealerCode).ThenBy(x => x.ModelCode).ThenBy(x => x.specCode)
                .ToList();

            return Results.Ok(new
            {
                count = summary.Count,
                totalRequested = raw.Sum(x => x.rqQuantity),
                totalApproved = raw.Sum(x => x.aprvQuantity),
                totalCancelled = raw.Sum(x => x.cancelQuantityTotal),
                totalAmount = raw.Sum(x => x.totalAmount),
                items = summary,
                details = raw
            });
        }).RequireAuthorization();

        // =========================================================================
        // 7. FrmTaoMoiKHKinhDoanh — Tạo mới Kế hoạch kinh doanh (BPL_BusinessPlan)
        // =========================================================================
        app.MapGet("/api/sales/business-plans/models", async (AppDbContext db, ITenantContext t) =>
        {
            var models = await db.CarModelStds
                .Where(m => m.OrgId == t.OrgId && m.FlagActive == "1")
                .OrderByDescending(m => m.FlagBusinessPlan)
                .ThenBy(m => m.ModelCode)
                .Take(500)
                .Select(m => new { m.ModelCode, m.ModelName, m.FlagBusinessPlan })
                .ToListAsync();
            return Results.Ok(new { count = models.Count, items = models });
        }).RequireAuthorization();

        app.MapGet("/api/sales/business-plans/list", async (
            AppDbContext db, ITenantContext t, ClaimsPrincipal user, string? dealerCode, int? yearPlan, string? businessPlanCode) =>
        {
            var (scopeDenied, dcFilter) = await SalesScopeHelper.ScopeDealerFilterAsync(user, db, t.OrgId, dealerCode);
            if (scopeDenied != null) return scopeDenied;

            var q = db.BusinessPlanHeaders.Where(h => h.OrgId == t.OrgId);
            if (dcFilter != null)
            {
                q = q.Where(h => h.DealerCode.ToUpper() == dcFilter);
            }
            if (yearPlan.HasValue) q = q.Where(h => h.YearPlan == yearPlan.Value);
            if (!string.IsNullOrWhiteSpace(businessPlanCode))
            {
                var bp = $"%{LikeEsc(businessPlanCode.Trim())}%";
                q = q.Where(h => EF.Functions.Like(h.BusinessPlanCode, bp, "\\"));
            }

            var headers = await q.OrderByDescending(h => h.Id).Take(300).AsNoTracking().ToListAsync();
            var codes = headers.Select(h => h.BusinessPlanCode).ToList();
            var dtls = await db.BusinessPlanDtls.Where(d => d.OrgId == t.OrgId && codes.Contains(d.BusinessPlanCode)).AsNoTracking().ToListAsync();

            var items = headers.Select((h, i) =>
            {
                var ds = dtls.Where(d => d.BusinessPlanCode == h.BusinessPlanCode).ToList();
                var rtlSum = ds.Sum(d => d.Rtl_QtyM1 + d.Rtl_QtyM2 + d.Rtl_QtyM3 + d.Rtl_QtyM4 + d.Rtl_QtyM5 + d.Rtl_QtyM6 +
                                         d.Rtl_QtyM7 + d.Rtl_QtyM8 + d.Rtl_QtyM9 + d.Rtl_QtyM10 + d.Rtl_QtyM11 + d.Rtl_QtyM12);
                var ordSum = ds.Sum(d => d.Ord_QtyM1 + d.Ord_QtyM2 + d.Ord_QtyM3 + d.Ord_QtyM4 + d.Ord_QtyM5 + d.Ord_QtyM6 +
                                         d.Ord_QtyM7 + d.Ord_QtyM8 + d.Ord_QtyM9 + d.Ord_QtyM10 + d.Ord_QtyM11 + d.Ord_QtyM12);
                var boSum = ds.Sum(d => d.BO_QtyM1 + d.BO_QtyM2 + d.BO_QtyM3 + d.BO_QtyM4 + d.BO_QtyM5 + d.BO_QtyM6 +
                                        d.BO_QtyM7 + d.BO_QtyM8 + d.BO_QtyM9 + d.BO_QtyM10 + d.BO_QtyM11 + d.BO_QtyM12);
                return new
                {
                    index = i + 1,
                    h.BusinessPlanCode,
                    h.DealerCode,
                    h.YearPlan,
                    h.Version,
                    h.Status,
                    h.CreatedAt,
                    modelCount = ds.Count,
                    rtlTotal = rtlSum,
                    ordTotal = ordSum,
                    boTotal = boSum
                };
            }).ToList();

            return Results.Ok(new { count = items.Count, items, details = dtls });
        }).RequireAuthorization();

        app.MapPost("/api/sales/business-plans/create", async (
            SalesCreateBusinessPlanDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            var code = (dto.BusinessPlanCode ?? "").Trim().ToUpperInvariant();
            if (code.Length < 5)
                return Results.BadRequest(new { error = "ErrHTC.BPL_BusinessPlan_Create_InvalidBusinessPlanCode", message = "Mã kế hoạch kinh doanh phải >= 5 ký tự." });

            if (!dto.YearPlan.HasValue || dto.YearPlan.Value < 2000 || dto.YearPlan.Value > 2100)
                return Results.BadRequest(new { error = "ErrHTC.BPL_BusinessPlan_Create_InvalidYearPlan", message = "Năm kế hoạch không hợp lệ." });

            var dealerCode = (dto.DealerCode ?? "").Trim().ToUpperInvariant();
            var denied = await SalesScopeHelper.CheckDealerAccessAsync(user, db, t.OrgId, dealerCode);
            if (denied != null) return denied;
            var dealer = await db.Dealers.FirstOrDefaultAsync(d => d.OrgId == t.OrgId && d.DealerCode.ToUpper() == dealerCode && d.FlagActive == "1");
            if (dealer == null)
                return Results.BadRequest(new { error = "ErrHTC.CommonAppData_MstDealerNotFound", message = $"Không tìm thấy đại lý '{dealerCode}'." });

            var lines = dto.Lines ?? new List<SalesBusinessPlanLineDto>();
            if (lines.Count == 0)
                return Results.BadRequest(new { error = "ErrHTC.BPL_BusinessPlan_Create_TableDetailBeBlank", message = "Chưa nhập chi tiết kế hoạch theo Model." });

            if (await db.BusinessPlanHeaders.AnyAsync(h => h.OrgId == t.OrgId && (h.BusinessPlanCode.ToUpper() == code || (h.DealerCode.ToUpper() == dealerCode && h.YearPlan == dto.YearPlan.Value))))
                return Results.BadRequest(new { error = "ErrHTC.BPL_BusinessPlan_Create_ExistBusinessPlanDealer", message = $"Đại lý '{dealerCode}' đã có kế hoạch năm {dto.YearPlan.Value} hoặc trùng mã '{code}'." });

            var modelMap = (await db.CarModelStds.AsNoTracking().Where(m => m.OrgId == t.OrgId).ToListAsync())
                .GroupBy(m => m.ModelCode, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

            var dtls = new List<BusinessPlanDtl>();
            foreach (var l in lines)
            {
                var mc = (l.ModelCode ?? "").Trim().ToUpperInvariant();
                if (!modelMap.TryGetValue(mc, out var model))
                    return Results.BadRequest(new { error = "ErrHTC.BPL_BusinessPlan_Create_ModelCodeInvalid", message = $"Mã Model '{mc}' không tồn tại." });
                if (model.FlagBusinessPlan == "0" && dto.EnforceFlagBusinessPlan != false)
                    return Results.BadRequest(new { error = "ErrHTC.BPL_BusinessPlan_Create_FlagBusinessPlanInvalid", message = $"Model '{mc}' không bật cờ FlagBusinessPlan." });

                var nums = new[]
                {
                    l.Rtl_TotalQtyDeal, l.Rtl_QtyM1, l.Rtl_QtyM2, l.Rtl_QtyM3, l.Rtl_QtyM4, l.Rtl_QtyM5, l.Rtl_QtyM6,
                    l.Rtl_QtyM7, l.Rtl_QtyM8, l.Rtl_QtyM9, l.Rtl_QtyM10, l.Rtl_QtyM11, l.Rtl_QtyM12,
                    l.Ord_QtyM1, l.Ord_QtyM2, l.Ord_QtyM3, l.Ord_QtyM4, l.Ord_QtyM5, l.Ord_QtyM6,
                    l.Ord_QtyM7, l.Ord_QtyM8, l.Ord_QtyM9, l.Ord_QtyM10, l.Ord_QtyM11, l.Ord_QtyM12,
                    l.BO_TotalQtyBO, l.BO_QtyM1, l.BO_QtyM2, l.BO_QtyM3, l.BO_QtyM4, l.BO_QtyM5, l.BO_QtyM6,
                    l.BO_QtyM7, l.BO_QtyM8, l.BO_QtyM9, l.BO_QtyM10, l.BO_QtyM11, l.BO_QtyM12
                };
                if (nums.Any(v => v < 0m))
                    return Results.BadRequest(new { error = "ErrHTC.BPL_BusinessPlan_Create_InvalidQtyInput", message = $"Số lượng kế hoạch của Model '{mc}' phải >= 0." });

                var rtlSum = l.Rtl_QtyM1 + l.Rtl_QtyM2 + l.Rtl_QtyM3 + l.Rtl_QtyM4 + l.Rtl_QtyM5 + l.Rtl_QtyM6 +
                             l.Rtl_QtyM7 + l.Rtl_QtyM8 + l.Rtl_QtyM9 + l.Rtl_QtyM10 + l.Rtl_QtyM11 + l.Rtl_QtyM12;
                var ordSum = l.Ord_QtyM1 + l.Ord_QtyM2 + l.Ord_QtyM3 + l.Ord_QtyM4 + l.Ord_QtyM5 + l.Ord_QtyM6 +
                             l.Ord_QtyM7 + l.Ord_QtyM8 + l.Ord_QtyM9 + l.Ord_QtyM10 + l.Ord_QtyM11 + l.Ord_QtyM12;
                var boSum = l.BO_QtyM1 + l.BO_QtyM2 + l.BO_QtyM3 + l.BO_QtyM4 + l.BO_QtyM5 + l.BO_QtyM6 +
                            l.BO_QtyM7 + l.BO_QtyM8 + l.BO_QtyM9 + l.BO_QtyM10 + l.BO_QtyM11 + l.BO_QtyM12;

                dtls.Add(new BusinessPlanDtl
                {
                    OrgId = t.OrgId,
                    BusinessPlanCode = code,
                    YearPlan = dto.YearPlan.Value,
                    ModelCode = model.ModelCode,
                    BusinessPlanDtlStatus = "P",
                    VersionDtl = "INIT",
                    Rtl_TotalQtyDeal = l.Rtl_TotalQtyDeal,
                    BO_TotalQtyBO = l.BO_TotalQtyBO,
                    Rtl_QtyM = rtlSum,
                    Ord_QtyM = ordSum,
                    BO_QtyM = boSum,
                    Rtl_QtyM1 = l.Rtl_QtyM1, Rtl_QtyM2 = l.Rtl_QtyM2, Rtl_QtyM3 = l.Rtl_QtyM3, Rtl_QtyM4 = l.Rtl_QtyM4,
                    Rtl_QtyM5 = l.Rtl_QtyM5, Rtl_QtyM6 = l.Rtl_QtyM6, Rtl_QtyM7 = l.Rtl_QtyM7, Rtl_QtyM8 = l.Rtl_QtyM8,
                    Rtl_QtyM9 = l.Rtl_QtyM9, Rtl_QtyM10 = l.Rtl_QtyM10, Rtl_QtyM11 = l.Rtl_QtyM11, Rtl_QtyM12 = l.Rtl_QtyM12,
                    Ord_QtyM1 = l.Ord_QtyM1, Ord_QtyM2 = l.Ord_QtyM2, Ord_QtyM3 = l.Ord_QtyM3, Ord_QtyM4 = l.Ord_QtyM4,
                    Ord_QtyM5 = l.Ord_QtyM5, Ord_QtyM6 = l.Ord_QtyM6, Ord_QtyM7 = l.Ord_QtyM7, Ord_QtyM8 = l.Ord_QtyM8,
                    Ord_QtyM9 = l.Ord_QtyM9, Ord_QtyM10 = l.Ord_QtyM10, Ord_QtyM11 = l.Ord_QtyM11, Ord_QtyM12 = l.Ord_QtyM12,
                    BO_QtyM1 = l.BO_QtyM1, BO_QtyM2 = l.BO_QtyM2, BO_QtyM3 = l.BO_QtyM3, BO_QtyM4 = l.BO_QtyM4,
                    BO_QtyM5 = l.BO_QtyM5, BO_QtyM6 = l.BO_QtyM6, BO_QtyM7 = l.BO_QtyM7, BO_QtyM8 = l.BO_QtyM8,
                    BO_QtyM9 = l.BO_QtyM9, BO_QtyM10 = l.BO_QtyM10, BO_QtyM11 = l.BO_QtyM11, BO_QtyM12 = l.BO_QtyM12
                });
            }

            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var now = DateTime.Now;
            await using var tx = await db.Database.BeginTransactionAsync();
            try
            {
                db.BusinessPlanHeaders.Add(new BusinessPlanHeader
                {
                    OrgId = t.OrgId,
                    BusinessPlanCode = code,
                    DealerCode = dealer.DealerCode,
                    YearPlan = dto.YearPlan.Value,
                    Version = "INIT",
                    Status = "P",
                    HTCStaffInCharge = dealer.HTCStaffInCharge,
                    CreatedAt = now,
                    CreatedBy = who,
                    LogLUDateTime = now,
                    LogLUBy = who
                });
                db.BusinessPlanDtls.AddRange(dtls);
                await db.SaveChangesAsync();
                await tx.CommitAsync();
                return Results.Ok(new { businessPlanCode = code, dealerCode = dealer.DealerCode, yearPlan = dto.YearPlan.Value, status = "P", lines = dtls.Count });
            }
            catch
            {
                await tx.RollbackAsync();
                db.ChangeTracker.Clear();
                throw;
            }
        }).RequireAuthorization();

        // =========================================================================
        // 8. FrmDeliveredCarByModel — Báo cáo Xe đã giao theo Model
        // =========================================================================
        app.MapGet("/api/sales/reports/delivered-car-by-model", async (
            AppDbContext db, ITenantContext t, ClaimsPrincipal user,
            string? areaCode, string? dealerCode, DateTime? tDate, bool? dataWH) =>
        {
            var (scopeDenied, dcFilter) = await SalesScopeHelper.ScopeDealerFilterAsync(user, db, t.OrgId, dealerCode);
            if (scopeDenied != null) return scopeDenied;

            var asOf = (tDate ?? DateTime.Now).Date;
            var asOfEnd = asOf.AddDays(1).AddTicks(-1);
            var monthN = new DateTime(asOf.Year, asOf.Month, 1);
            var monthN1 = monthN.AddMonths(-1);
            var monthN2 = monthN.AddMonths(-2);
            var yearStart = new DateTime(asOf.Year, 1, 1);

            var provMap = (await db.MstProvinces.Where(p => p.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(p => p.ProvinceCode, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First().AreaCode ?? "", StringComparer.OrdinalIgnoreCase);
            var areaMap = (await db.Areas.Where(a => a.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(a => a.AreaCode, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First().AreaRootCode ?? g.First().AreaCode, StringComparer.OrdinalIgnoreCase);

            string AreaOf(string? prov)
            {
                if (string.IsNullOrWhiteSpace(prov)) return "";
                if (!provMap.TryGetValue(prov, out var ac) || string.IsNullOrWhiteSpace(ac)) return "";
                return areaMap.TryGetValue(ac, out var r) && !string.IsNullOrWhiteSpace(r) ? r : ac;
            }

            var areaFilter = string.IsNullOrWhiteSpace(areaCode) ? null : areaCode.Trim().ToUpperInvariant();

            var dealers = (await db.Dealers.Where(d => d.OrgId == t.OrgId && d.FlagActive == "1").AsNoTracking().ToListAsync())
                .Where(d => dcFilter == null || d.DealerCode.Equals(dcFilter, StringComparison.OrdinalIgnoreCase))
                .Where(d => areaFilter == null || AreaOf(d.ProvinceCode).Equals(areaFilter, StringComparison.OrdinalIgnoreCase))
                .ToList();
            var dealerSet = dealers.Select(d => d.DealerCode).ToHashSet(StringComparer.OrdinalIgnoreCase);

            var cars = (await db.CarVinMasters.Where(c => c.OrgId == t.OrgId
                && (c.CreatedDate == null || c.CreatedDate <= asOfEnd)
                && (c.CarCancelDate == null || c.CarCancelDate > asOfEnd)).AsNoTracking().ToListAsync())
                .Where(c => c.DealerCode != null && dealerSet.Contains(c.DealerCode))
                .ToList();

            var dods = await db.DeliveryOrderCars.Where(d => d.OrgId == t.OrgId && (d.ConfirmStatus == "A" || d.ConfirmStatus == "F")).AsNoTracking().ToListAsync();
            var vinOutedInVms = (await db.VinMyStatuses.Where(v => v.OrgId == t.OrgId && v.DeliveryOutDate != null && v.DeliveryOutDate <= asOfEnd)
                .Select(v => v.VIN).ToListAsync()).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var soldCarIds = (await (from f in db.DealerDealDetails.Where(x => x.OrgId == t.OrgId && (x.DeliveryStatus == "A" || x.DeliveryStatus == "F"))
                                     join d in db.DealerDeals.Where(x => x.OrgId == t.OrgId && (x.DealerCodeBuyer == null || x.DealerCodeBuyer == "")) on f.DealId equals d.Id
                                     where (f.DeliveryDate ?? d.DealDate) <= asOfEnd
                                     select f.CarId).AsNoTracking().ToListAsync()).ToHashSet(StringComparer.OrdinalIgnoreCase);

            var outInMonth = dods.Where(d => d.DeliveryOutDate != null && d.DeliveryOutDate >= monthN && d.DeliveryOutDate <= asOfEnd)
                .Select(d => d.CarId ?? d.Vin).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var outInYear = dods.Where(d => d.DeliveryOutDate != null && d.DeliveryOutDate >= yearStart && d.DeliveryOutDate <= asOfEnd)
                .Select(d => d.CarId ?? d.Vin).ToHashSet(StringComparer.OrdinalIgnoreCase);
            // #tbl_CDOD_Active: Xe đã có LXX (ConfirmStatus in A,F) và chưa xuất kho hoặc xuất kho <= asOfEnd
            var activeCdodKeys = dods.Where(d => d.DeliveryOutDate == null || d.DeliveryOutDate <= asOfEnd)
                .SelectMany(d => new[] { d.CarId ?? "", d.Vin ?? "" }).Where(x => x.Length > 0).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var dealerReceived = dods.Where(d => d.ConfirmStatus == "F" && d.DeliveryEndDate != null && d.DeliveryEndDate <= asOfEnd)
                .Select(d => d.CarId ?? d.Vin).ToHashSet(StringComparer.OrdinalIgnoreCase);

            var orders = (await db.SalesOrders.Where(o => o.OrgId == t.OrgId && o.Status == "A2").AsNoTracking().ToListAsync())
                .Where(o => dealerSet.Contains(o.DealerCode)).ToList();
            var orderByCode = orders.GroupBy(o => o.SoCode, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
            var orderIds = orders.Select(o => o.Id).ToHashSet();
            var orderLines = (await db.SalesOrderLines.Where(l => l.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .Where(l => orderIds.Contains(l.SalesOrderId)).ToList();
            var mappedPerKey = cars.Where(c => !string.IsNullOrWhiteSpace(c.SOCode))
                .GroupBy(c => $"{c.SOCode}|{c.SpecCode ?? c.ModelCode ?? ""}", StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.Count(), StringComparer.OrdinalIgnoreCase);

            var specs = (await db.CarSpecs.Where(s => s.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(s => s.SpecCode, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

            var allSpecKeys = cars.Select(c => new { ModelCode = c.ModelCode ?? "", SpecCode = c.SpecCode ?? c.ModelCode ?? "" })
                .Concat(orderLines.Select(l => new { ModelCode = l.ModelCode ?? "", SpecCode = l.SpecCode ?? l.ModelCode ?? "" }))
                .GroupBy(x => x.SpecCode, StringComparer.OrdinalIgnoreCase)
                .Select(g => g.First())
                .OrderBy(x => x.ModelCode).ThenBy(x => x.SpecCode)
                .ToList();

            int FreeBoForSpec(string specKey, DateTime monthStart)
            {
                var nextM = monthStart.AddMonths(1);
                // 1) CarVinMaster chưa gán VIN (VIN is null/empty) & chưa có CDOD
                var unmappedCarRows = cars.Count(c =>
                    string.Equals(c.SpecCode ?? c.ModelCode ?? "", specKey, StringComparison.OrdinalIgnoreCase)
                    && string.IsNullOrWhiteSpace(c.VIN)
                    && !activeCdodKeys.Contains(c.CarId ?? "")
                    && !string.IsNullOrWhiteSpace(c.SOCode)
                    && orderByCode.TryGetValue(c.SOCode!, out var so)
                    && (so.OrderMonth ?? so.CreatedAt) >= monthStart
                    && (so.OrderMonth ?? so.CreatedAt) < nextM);

                // 2) OrderLine đã duyệt A2 nhưng chưa sinh CarVinMaster đủ số lượng
                var sos = orders.Where(o => (o.OrderMonth ?? o.CreatedAt) >= monthStart && (o.OrderMonth ?? o.CreatedAt) < nextM).ToList();
                int bo = unmappedCarRows;
                foreach (var o in sos)
                {
                    var req = orderLines.Where(l => l.SalesOrderId == o.Id && string.Equals(l.SpecCode ?? l.ModelCode ?? "", specKey, StringComparison.OrdinalIgnoreCase))
                        .Sum(l => l.ApprovedQuantity ?? l.RequestedQuantity);
                    var mapped = mappedPerKey.TryGetValue($"{o.SoCode}|{specKey}", out var mc) ? mc : 0;
                    if (req > mapped) bo += (req - mapped);
                }
                return bo;
            }

            var items = allSpecKeys.Select(sk =>
            {
                var sCars = cars.Where(c => string.Equals(c.SpecCode ?? c.ModelCode ?? "", sk.SpecCode, StringComparison.OrdinalIgnoreCase)).ToList();
                var mtd = sCars.Count(c => outInMonth.Contains(c.CarId ?? c.VIN));
                var ytd = sCars.Count(c => outInYear.Contains(c.CarId ?? c.VIN));
                var dlrStock = sCars.Count(c => dealerReceived.Contains(c.CarId ?? c.VIN) && !soldCarIds.Contains(c.CarId ?? c.VIN));
                var boMapVin = sCars.Count(c => !string.IsNullOrWhiteSpace(c.VIN)
                    && !activeCdodKeys.Contains(c.CarId ?? c.VIN)
                    && !activeCdodKeys.Contains(c.VIN)
                    && !vinOutedInVms.Contains(c.VIN));
                var boFreeN2 = FreeBoForSpec(sk.SpecCode, monthN2);
                var boFreeN1 = FreeBoForSpec(sk.SpecCode, monthN1);
                var boFreeN = FreeBoForSpec(sk.SpecCode, monthN);
                var boTotal = boMapVin + boFreeN2 + boFreeN1 + boFreeN;
                var stockAndBo = dlrStock + boTotal;
                specs.TryGetValue(sk.SpecCode, out var sp);
                return new
                {
                    CCMODELCODE = sk.ModelCode,
                    CCSPECCODE = sk.SpecCode,
                    SPEC_DESC = sp?.SpecDesc ?? sk.SpecCode,
                    Z_CAR_DLV_INMONTH = mtd,
                    Z_CAR_DLV_INYEAR = ytd,
                    Z_CAR_DEALERINSTOCK = dlrStock,
                    Z_CAR_BO_MAPVIN = boMapVin,
                    Z_CAR_BO_FREEN2 = boFreeN2,
                    Z_CAR_BO_FREEN1 = boFreeN1,
                    Z_CAR_BO_FREEN = boFreeN,
                    Z_CAR_BO = boTotal,
                    Z_CAR_DLSINSTOCKANDBO = stockAndBo,
                    FIELD_DP_DELIVERED_AND_MAPPED = mtd + boMapVin,
                    FIELD_DP_YTD_AND_BO = ytd + boTotal
                };
            })
            .Where(x => x.Z_CAR_DLV_INYEAR + x.Z_CAR_DEALERINSTOCK + x.Z_CAR_BO > 0)
            .ToList();

            var detail = cars.Select(c =>
            {
                var k = c.CarId ?? c.VIN;
                return new
                {
                    CCDealerCode = c.DealerCode,
                    c.VIN,
                    c.ModelCode,
                    c.SpecCode,
                    c.ColorCode,
                    InMonth = outInMonth.Contains(k) ? 1 : 0,
                    InYear = outInYear.Contains(k) ? 1 : 0,
                    InStock = (dealerReceived.Contains(k) && !soldCarIds.Contains(k)) ? 1 : 0,
                    BoMapVin = (!string.IsNullOrWhiteSpace(c.VIN) && !activeCdodKeys.Contains(k) && !activeCdodKeys.Contains(c.VIN) && !vinOutedInVms.Contains(c.VIN)) ? 1 : 0
                };
            }).ToList();

            return Results.Ok(new { asOfDate = asOf, dataWH = dataWH ?? false, count = items.Count, items, detail });
        }).RequireAuthorization();

        // =========================================================================
        // 9. FrmBaoCaoCongNoChiTietDaiLy — Báo cáo công nợ chi tiết đại lý
        // =========================================================================
        app.MapGet("/api/sales/reports/dealer-debt-detail", async (
            AppDbContext db, ITenantContext t, ClaimsPrincipal user,
            string? dealerCode, string? flagIsHTC, int? dateYear, DateTime? dateFrom, DateTime? dateTo, bool? dataWH) =>
        {
            var (scopeDenied, dcFilter) = await SalesScopeHelper.ScopeDealerFilterAsync(user, db, t.OrgId, dealerCode);
            if (scopeDenied != null) return scopeDenied;

            if (dateFrom.HasValue && dateTo.HasValue && dateFrom.Value.Date > dateTo.Value.Date)
                return Results.BadRequest(new { error = "ErrHTC.Rpt_PmtPaymentDtl_ByDealer", message = "Từ ngày phải <= Đến ngày." });

            var refYear = dateYear ?? dateFrom?.Year ?? DateTime.Now.Year;
            var dFrom = (dateFrom ?? new DateTime(refYear, dateYear.HasValue ? 1 : DateTime.Now.Month, 1)).Date;
            var dTo = (dateTo ?? (dateYear.HasValue ? new DateTime(refYear, 12, 31) : DateTime.Now)).Date.AddDays(1).AddTicks(-1);

            var carQ = db.CarVinMasters.Where(c => c.OrgId == t.OrgId && c.CarCancelDate == null && c.DealerCode != null && c.DealerCode != "");
            if (dcFilter != null) carQ = carQ.Where(c => c.DealerCode!.ToUpper() == dcFilter);
            if (!string.IsNullOrWhiteSpace(flagIsHTC))
            {
                var fhtc = flagIsHTC.Trim().ToUpperInvariant();
                if (fhtc == "HTC") carQ = carQ.Where(c => c.FlagisHTC == "1");
                else if (fhtc == "HTV") carQ = carQ.Where(c => c.FlagisHTC == "2");
            }
            if (dateYear.HasValue)
            {
                var yrEnd = new DateTime(dateYear.Value, 12, 31, 23, 59, 59);
                carQ = carQ.Where(c => c.CreatedDate == null || c.CreatedDate <= yrEnd);
            }
            // Báo cáo công nợ không giới hạn .Take(500)
            var cars = await carQ.OrderBy(c => c.DealerCode).ThenBy(c => c.VIN).AsNoTracking().ToListAsync();
            var carIds = cars.Select(c => c.CarId ?? c.VIN).Distinct().ToList();
            var vins = cars.Select(c => c.VIN).Distinct().ToList();

            var specs = (await db.CarSpecs.Where(s => s.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(s => s.SpecCode, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First().SpecDesc ?? "", StringComparer.OrdinalIgnoreCase);
            var sos = (await db.SalesOrders.Where(o => o.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(o => o.SoCode, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
            var dods = (await db.DeliveryOrderCars.Where(d => d.OrgId == t.OrgId && (vins.Contains(d.Vin) || (d.CarId != null && carIds.Contains(d.CarId)))).AsNoTracking().ToListAsync())
                .GroupBy(d => d.CarId ?? d.Vin, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

            var invHtc = (await (from d in db.VatHtcInvoiceDetails.Where(x => x.OrgId == t.OrgId && vins.Contains(x.VIN))
                                 join h in db.VatHtcInvoices.Where(x => x.OrgId == t.OrgId && x.VatHTCStatus != "C" && x.VatHTCStatus != "R")
                                     on d.HTCInvoiceCode equals h.HTCInvoiceCode
                                 select new { d.VIN, h.HTCInvoiceDate, h.HTCInvoiceNo }).ToListAsync())
                .GroupBy(x => x.VIN, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

            var pmtRows = await (from d in db.PmtPaymentDetails.Where(x => x.OrgId == t.OrgId && x.CarId != null && carIds.Contains(x.CarId))
                                 join h in db.PmtPayments.Where(x => x.OrgId == t.OrgId && (x.PaymentStatus == "A" || x.PaymentStatus == "F"))
                                     on d.PaymentNo equals h.PaymentNo
                                 select new
                                 {
                                     d.CarId,
                                     d.GuaranteeNo,
                                     Amount = d.AmountTotal ?? d.Amount ?? 0m,
                                     h.PaymentType,
                                     h.Funds,
                                     PmtDate = h.PaymentEndDate ?? h.ApprovedDate ?? h.CreatedDate,
                                     h.PaymentNo
                                 }).ToListAsync();

            var grtRows = await (from d in db.BankGuaranteeDtls.Where(x => x.OrgId == t.OrgId && x.CarId != null && carIds.Contains(x.CarId) && x.GuaranteeDetailStatus != "R" && x.GuaranteeDetailStatus != "C")
                                 join h in db.BankGuarantees.Where(x => x.OrgId == t.OrgId && (x.Status == "A" || x.Status == "F"))
                                     on d.GuaranteeId equals h.Id
                                 select new { d.CarId, d.GrtValue, d.DateStart, d.DateExpired, h.BankCode, h.GuaranteeNo }).ToListAsync();

            var docReqs = (await db.DocReqCars.Where(x => x.OrgId == t.OrgId && vins.Contains(x.Vin) && x.LoanSupportDateEnd != null).AsNoTracking().ToListAsync())
                .GroupBy(x => x.Vin, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First().LoanSupportDateEnd, StringComparer.OrdinalIgnoreCase);

            var detailPmt = new List<object>();
            var items = cars.Select((c, idx) =>
            {
                var cid = c.CarId ?? c.VIN;
                SalesOrder? so = !string.IsNullOrWhiteSpace(c.SOCode) ? sos.GetValueOrDefault(c.SOCode!) : null;
                var aprvDate = so?.ApprovedDate ?? so?.ApprovedDate2 ?? so?.Approved2At;
                dods.TryGetValue(cid, out var dod);
                if (dod == null) dods.TryGetValue(c.VIN, out dod);
                invHtc.TryGetValue(c.VIN, out var inv);

                var carPmts = pmtRows.Where(p => string.Equals(p.CarId, cid, StringComparison.OrdinalIgnoreCase)).ToList();
                foreach (var p in carPmts)
                {
                    detailPmt.Add(new
                    {
                        DealerCode = c.DealerCode,
                        CarId = cid,
                        p.PaymentNo,
                        p.PaymentType,
                        p.Funds,
                        p.GuaranteeNo,
                        p.PmtDate,
                        p.Amount
                    });
                }

                var price = c.UnitPriceActual ?? 0m;
                var paidBeginBefore = carPmts.Where(p => p.PmtDate < dFrom && (aprvDate == null || p.PmtDate < aprvDate.Value)).Sum(p => p.Amount);
                var paidBeginAfter = carPmts.Where(p => p.PmtDate < dFrom && aprvDate != null && p.PmtDate >= aprvDate.Value).Sum(p => p.Amount);
                var paidIn = carPmts.Where(p => p.PmtDate >= dFrom && p.PmtDate <= dTo).Sum(p => p.Amount);
                var totalPaidEnd = paidBeginBefore + paidBeginAfter + paidIn;
                var beginNoPmt = Math.Max(0m, price - (paidBeginBefore + paidBeginAfter));

                var cocVtc = carPmts.Where(p => p.PmtDate <= dTo && string.IsNullOrWhiteSpace(p.GuaranteeNo) && (string.IsNullOrWhiteSpace(p.Funds) || string.Equals(p.Funds, "1", StringComparison.OrdinalIgnoreCase))).Sum(p => p.Amount);
                var cocVv = carPmts.Where(p => p.PmtDate <= dTo && string.IsNullOrWhiteSpace(p.GuaranteeNo) && string.Equals(p.Funds, "0", StringComparison.OrdinalIgnoreCase)).Sum(p => p.Amount);
                var grtPaid = carPmts.Where(p => p.PmtDate <= dTo && !string.IsNullOrWhiteSpace(p.GuaranteeNo)).Sum(p => p.Amount);

                var carGrts = grtRows.Where(g => string.Equals(g.CarId, cid, StringComparison.OrdinalIgnoreCase)).ToList();
                var grtValTotal = carGrts.Sum(g => g.GrtValue);
                var grtVal = carGrts.Where(g => !string.Equals(g.BankCode, "TCGBANK", StringComparison.OrdinalIgnoreCase)).Sum(g => g.GrtValue);
                var grtValTcg = carGrts.Where(g => string.Equals(g.BankCode, "TCGBANK", StringComparison.OrdinalIgnoreCase)).Sum(g => g.GrtValue);
                var grtNoDateStart = carGrts.Where(g => g.DateStart == null || g.DateStart > dTo).Sum(g => g.GrtValue);
                var grtNoDateStartNoInv = carGrts.Where(g => (g.DateStart == null || g.DateStart > dTo) && (inv?.HTCInvoiceDate == null || inv.HTCInvoiceDate > dTo)).Sum(g => g.GrtValue);
                var grtNoDateStartInv = carGrts.Where(g => (g.DateStart == null || g.DateStart > dTo) && inv?.HTCInvoiceDate != null && inv.HTCInvoiceDate <= dTo).Sum(g => g.GrtValue);
                var firstGrt = carGrts.FirstOrDefault();

                var beginAprv = (aprvDate != null && aprvDate < dFrom) ? aprvDate : null;
                var inAprv = (aprvDate >= dFrom && aprvDate <= dTo) ? aprvDate : null;
                var beginOut = (dod?.DeliveryOutDate != null && dod.DeliveryOutDate < dFrom) ? dod.DeliveryOutDate : null;
                var inOut = (dod?.DeliveryOutDate >= dFrom && dod.DeliveryOutDate <= dTo) ? dod.DeliveryOutDate : null;
                var beginInv = (inv?.HTCInvoiceDate != null && inv.HTCInvoiceDate < dFrom) ? inv.HTCInvoiceDate : null;
                var inInv = (inv?.HTCInvoiceDate >= dFrom && inv.HTCInvoiceDate <= dTo) ? inv.HTCInvoiceDate : null;
                var beginMort = (c.MortageEndDate != null && c.MortageEndDate < dFrom) ? c.MortageEndDate : null;
                var inMort = (c.MortageEndDate >= dFrom && c.MortageEndDate <= dTo) ? c.MortageEndDate : null;

                return new
                {
                    stt = idx + 1,
                    CC_DEALERCODE = c.DealerCode ?? "",
                    CARID = cid,
                    VIN = c.VIN,
                    MCS_SPECDESCRIPTION = c.SpecCode != null ? specs.GetValueOrDefault(c.SpecCode) ?? "" : "",
                    OSOD_SOCODE = c.SOCode ?? "",
                    PERIODBEGIN_OSOD_APPROVEDDATE = beginAprv,
                    PERIODBEGIN_CDOD_DELIVERYOUTDATE = beginOut,
                    PERIODBEGIN_VHI_HTCINVOICEDATE = beginInv,
                    PERIODBEGIN_CV_MORTAGEENDDATE = beginMort,
                    UNITPRICEACTUAL = price,
                    TOTALAMONTBEGINBEFOREDATEAPPR = paidBeginBefore,
                    TOTALAMONTBEGINAFTERDATEAPPR = paidBeginAfter,
                    PERIODBEGIN_NOPMT = beginNoPmt,
                    PERIODIN_APPROVEDDATE = inAprv,
                    PERIODIN_CDOD_DELIVERYOUTDATE = inOut,
                    PERIODIN_VHI_HTCINVOICEDATE = inInv,
                    PERIODIN_CV_MORTAGEENDDATE = inMort,
                    TOTALAMOUNTIN = paidIn,
                    PERIODEND_OSOD_APPROVEDDATE = beginAprv ?? inAprv,
                    PERIODEND_CDOD_DELIVERYOUTDATE = beginOut ?? inOut,
                    PERIODEND_VHI_HTCINVOICEDATE = beginInv ?? inInv,
                    PERIODEND_CV_MORTAGEENDDATE = beginMort ?? inMort,
                    PERIODEND_TOTALAMONT = totalPaidEnd,
                    PERIODEND_TOTALPMTCOC = cocVtc + cocVv,
                    PERIODEND_TOTALPMTCOC_VTC = cocVtc,
                    PERIODEND_TOTALPMTCOC_VV = cocVv,
                    PERIODEND_TOTALAMONTGUARANTEE = grtPaid,
                    GUARANTEEVALUE = grtValTotal,
                    PERIODEND_TOTALNOPMTCOC = Math.Max(0m, price - (cocVtc + cocVv) - grtValTotal),
                    DEPOSITDUTYENDDATE = so?.DepositDutyEndDate,
                    PERIODEND_NODATESTARTGUARANTEEVALUE = grtNoDateStart,
                    PERIODEND_NODATESTARTGUARANTEEVALUE_NOHTCINVOICEDATE = grtNoDateStartNoInv,
                    PERIODEND_NODATESTARTGUARANTEEVALUE_HTCINVOICEDATE = grtNoDateStartInv,
                    PERIODEND_GUARANTEEVALUE = grtVal,
                    DATESTART = firstGrt?.DateStart,
                    DATEEXPIRED = firstGrt?.DateExpired,
                    PERIODEND_GUARANTEEVALUETCG = grtValTcg,
                    LOANSUPPORTDATEEND = docReqs.GetValueOrDefault(c.VIN)
                };
            }).ToList();

            return Results.Ok(new
            {
                dateFrom = dFrom,
                dateTo = dTo,
                dataWH = dataWH ?? false,
                count = items.Count,
                items,
                detail = detailPmt
            });
        }).RequireAuthorization();

        // =========================================================================
        // 10. FrmSearchSalesMan — Tra cứu nhân sự bán hàng & Chốt tháng NVBH
        // =========================================================================
        app.MapGet("/api/sales/search-salesmen", async (
            AppDbContext db, ITenantContext t, ClaimsPrincipal user,
            string? dealerCode, string? month, string? smCode, string? smName, string? smType, string? flagActive) =>
        {
            var (scopeDenied, dcFilter) = await SalesScopeHelper.ScopeDealerFilterAsync(user, db, t.OrgId, dealerCode);
            if (scopeDenied != null) return scopeDenied;

            DateTime? monthStart = null;
            DateTime? monthEnd = null;
            if (!string.IsNullOrWhiteSpace(month))
            {
                if (!DateTime.TryParseExact(month.Trim() + "-01", "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var mDt))
                    return Results.BadRequest(new { error = "ErrHTC.HR_SalesManOfMonth_ApprAuto", message = "Tháng phải đúng định dạng yyyy-MM." });
                monthStart = mDt;
                monthEnd = mDt.AddMonths(1).AddDays(-1);
            }

            var q = db.SalesMen.Where(s => s.OrgId == t.OrgId);
            if (dcFilter != null)
            {
                q = q.Where(s => s.DealerCode != null && s.DealerCode.ToUpper() == dcFilter);
            }
            if (!string.IsNullOrWhiteSpace(smCode))
            {
                var k = $"%{LikeEsc(smCode.Trim())}%";
                q = q.Where(s => EF.Functions.Like(s.SalesManCode, k, "\\"));
            }
            if (!string.IsNullOrWhiteSpace(smName))
            {
                var k = $"%{LikeEsc(smName.Trim())}%";
                q = q.Where(s => EF.Functions.Like(s.SalesManName, k, "\\"));
            }
            if (!string.IsNullOrWhiteSpace(smType))
            {
                var st = smType.Trim().ToUpperInvariant();
                q = q.Where(s => s.SalesType != null && s.SalesType.ToUpper() == st);
            }
            if (!string.IsNullOrWhiteSpace(flagActive))
                q = q.Where(s => s.Status == flagActive.Trim());
            if (monthEnd.HasValue && monthStart.HasValue)
            {
                q = q.Where(s => (s.StartDate == null || s.StartDate <= monthEnd.Value)
                              && (s.EndDate == null || s.EndDate >= monthStart.Value));
            }

            var rows = await q.OrderBy(s => s.DealerCode).ThenBy(s => s.SalesManCode).Take(500).AsNoTracking().ToListAsync();
            var hyundaiCodes = rows.Where(r => !string.IsNullOrWhiteSpace(r.SMHyundaiCode)).Select(r => r.SMHyundaiCode!).Distinct().ToList();
            var certs = await db.SalesManCertificates
                .Where(c => c.OrgId == t.OrgId && c.FlagActive == "1" && hyundaiCodes.Contains(c.SMHyundaiCode))
                .AsNoTracking().ToListAsync();
            var trains = await db.TrainingParticipants
                .Where(p => p.OrgId == t.OrgId && p.FlagActive == "1" && p.SMHyundaiCode != null && hyundaiCodes.Contains(p.SMHyundaiCode))
                .AsNoTracking().ToListAsync();
            var inactiveHist = await db.SalesManHistoryInactives
                .Where(h => h.OrgId == t.OrgId && h.SMHyundaiCode != null && hyundaiCodes.Contains(h.SMHyundaiCode))
                .AsNoTracking().ToListAsync();
            var provMap = (await db.MstProvinces.Where(p => p.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(p => p.ProvinceCode, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First().ProvinceName ?? "", StringComparer.OrdinalIgnoreCase);

            var now = DateTime.Today;
            var items = rows.Select((s, idx) =>
            {
                var myCerts = string.IsNullOrWhiteSpace(s.SMHyundaiCode)
                    ? new List<SalesManCertificate>()
                    : certs.Where(c => c.SMHyundaiCode.Equals(s.SMHyundaiCode, StringComparison.OrdinalIgnoreCase)).ToList();
                var myTrains = string.IsNullOrWhiteSpace(s.SMHyundaiCode)
                    ? new List<TrainingParticipant>()
                    : trains.Where(p => string.Equals(p.SMHyundaiCode, s.SMHyundaiCode, StringComparison.OrdinalIgnoreCase)).ToList();
                var dlrHist = string.IsNullOrWhiteSpace(s.SMHyundaiCode)
                    ? new List<string>()
                    : inactiveHist.Where(h => string.Equals(h.SMHyundaiCode, s.SMHyundaiCode, StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(h.DealerCode))
                        .Select(h => h.DealerCode!).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                var yrs = s.StartDate.HasValue ? Math.Round(((s.EndDate ?? now) - s.StartDate.Value).TotalDays / 365.25, 1) : 0.0;
                return new
                {
                    index = idx + 1,
                    smCode = s.SalesManCode,
                    smName = s.SalesManName,
                    s.StartDate,
                    s.EndDate,
                    flagActive = s.Status,
                    s.SMStatus,
                    smEmail = s.Email,
                    s.DealerCode,
                    smPhoneNo = s.Phone,
                    smGender = s.Gender,
                    smDateOfBirth = s.DateOfBirth,
                    smAddress = s.Address,
                    s.ProvinceCode,
                    provinceName = s.ProvinceCode != null ? provMap.GetValueOrDefault(s.ProvinceCode) ?? "" : "",
                    s.QualificationCode,
                    smSpecialized = s.Specialized,
                    s.DepartmentCode,
                    smPosition = s.Position,
                    smType = s.SalesType,
                    s.CertificateCode,
                    s.SMHyundaiCode,
                    listDealerHyundai = string.Join(", ", dlrHist),
                    s.IdentityCardNo,
                    yearsOfService = yrs,
                    totalCertificate = myCerts.Count,
                    certificateEndDate = myCerts.Where(c => c.EffEndDate != null).Select(c => c.EffEndDate).OrderByDescending(d => d).FirstOrDefault(),
                    totalTraining = myTrains.Count
                };
            }).ToList();

            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();

        app.MapPost("/api/sales/search-salesmen/close-month", async (
            SalesCloseMonthDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            var htcDenied = await SalesScopeHelper.CheckHTCDirectAsync(user, db, t.OrgId);
            if (htcDenied != null) return htcDenied;

            if (string.IsNullOrWhiteSpace(dto.HRMonth) ||
                !DateTime.TryParseExact(dto.HRMonth.Trim() + "-01", "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var hrMonth))
                return Results.BadRequest(new { error = "ErrHTC.HR_SalesManOfMonth_ApprAuto", message = "HRMonth phải đúng định dạng yyyy-MM." });

            var monthEnd = hrMonth.AddMonths(1).AddDays(-1);
            var q = db.SalesMen.Where(s => s.OrgId == t.OrgId && (s.StartDate == null || s.StartDate <= monthEnd));
            if (!string.IsNullOrWhiteSpace(dto.DealerCode))
            {
                var dc = dto.DealerCode.Trim().ToUpperInvariant();
                q = q.Where(s => s.DealerCode != null && s.DealerCode.ToUpper() == dc);
            }
            var staff = await q.ToListAsync();
            var hyCodes = staff.Where(s => !string.IsNullOrWhiteSpace(s.SMHyundaiCode)).Select(s => s.SMHyundaiCode!).Distinct().ToList();
            var allCerts = hyCodes.Count == 0 ? new List<SalesManCertificate>()
                : await db.SalesManCertificates.Where(c => c.OrgId == t.OrgId && c.FlagActive == "1" && hyCodes.Contains(c.SMHyundaiCode)).ToListAsync();
            var allInactive = hyCodes.Count == 0 ? new List<SalesManHistoryInactive>()
                : await db.SalesManHistoryInactives.Where(h => h.OrgId == t.OrgId && h.SMHyundaiCode != null && hyCodes.Contains(h.SMHyundaiCode)).ToListAsync();

            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var now = DateTime.Now;

            await using var tx = await db.Database.BeginTransactionAsync();
            try
            {
                var oldMst = await db.HrSalesManOfMonths.Where(x => x.OrgId == t.OrgId && x.HRMonth == hrMonth
                    && (string.IsNullOrWhiteSpace(dto.DealerCode) || x.DealerCode.ToUpper() == dto.DealerCode.Trim().ToUpper())).ToListAsync();
                var oldDtl = await db.HrSalesManOfMonthDtls.Where(x => x.OrgId == t.OrgId && x.HRMonth == hrMonth
                    && (string.IsNullOrWhiteSpace(dto.DealerCode) || x.DealerCode.ToUpper() == dto.DealerCode.Trim().ToUpper())).ToListAsync();
                db.HrSalesManOfMonthDtls.RemoveRange(oldDtl);
                db.HrSalesManOfMonths.RemoveRange(oldMst);

                var byDealer = staff.Where(s => !string.IsNullOrWhiteSpace(s.DealerCode))
                    .GroupBy(s => s.DealerCode!, StringComparer.OrdinalIgnoreCase).ToList();

                int snapCount = 0;
                foreach (var g in byDealer)
                {
                    var working = g.Where(s =>
                        (s.SMStatus is "1" or "2" or "3")
                        && (s.StartDate == null || s.StartDate <= hrMonth)
                        && (s.EndDate == null || s.EndDate >= monthEnd)).ToList();
                    var noWorking = g.Where(s =>
                        s.SMStatus == "0"
                        && (s.StartDate == null || s.StartDate < hrMonth)
                        && s.EndDate != null && s.EndDate > hrMonth && s.EndDate <= monthEnd).ToList();

                    db.HrSalesManOfMonths.Add(new HrSalesManOfMonth
                    {
                        OrgId = t.OrgId,
                        DealerCode = g.Key,
                        HRMonth = hrMonth,
                        QtySMWorking = working.Count,
                        QtySMNoWorking = noWorking.Count,
                        CreatedDateTime = now,
                        CreatedBy = who,
                        LogLUDateTime = now,
                        LogLUBy = who
                    });

                    var unionStaff = working.Concat(noWorking)
                        .GroupBy(s => s.SalesManCode, StringComparer.OrdinalIgnoreCase)
                        .Select(sg => sg.First())
                        .ToList();
                    foreach (var s in unionStaff)
                    {
                        var curDays = (s.EndDate == null && s.StartDate.HasValue)
                            ? (decimal)Math.Max(0, (now.Date - s.StartDate.Value.Date).Days)
                            : 0m;
                        var refEnd = s.EndDate ?? now;
                        var oldDays = string.IsNullOrWhiteSpace(s.SMHyundaiCode) ? 0m
                            : allInactive.Where(h => string.Equals(h.SMHyundaiCode, s.SMHyundaiCode, StringComparison.OrdinalIgnoreCase)
                                && h.SMStartDate.HasValue && h.SMEndDate.HasValue && h.SMEndDate.Value <= refEnd)
                                .Sum(h => (decimal)Math.Max(0, (h.SMEndDate!.Value.Date - h.SMStartDate!.Value.Date).Days));
                        var dlrHistList = string.IsNullOrWhiteSpace(s.SMHyundaiCode) ? ""
                            : string.Join(", ", allInactive.Where(h => string.Equals(h.SMHyundaiCode, s.SMHyundaiCode, StringComparison.OrdinalIgnoreCase)
                                && !string.IsNullOrWhiteSpace(h.DealerCode)
                                && (s.StartDate == null || h.SMStartDate == null || h.SMStartDate <= s.StartDate))
                                .Select(h => h.DealerCode!).Distinct(StringComparer.OrdinalIgnoreCase));
                        var effEndCert = string.IsNullOrWhiteSpace(s.SMHyundaiCode) ? (DateTime?)null
                            : allCerts.Where(c => string.Equals(c.SMHyundaiCode, s.SMHyundaiCode, StringComparison.OrdinalIgnoreCase)
                                && c.EffEndDate != null && c.EffEndDate >= now)
                                .Select(c => c.EffEndDate).OrderByDescending(d => d).FirstOrDefault();

                        db.HrSalesManOfMonthDtls.Add(new HrSalesManOfMonthDtl
                        {
                            OrgId = t.OrgId,
                            HRMonth = hrMonth,
                            DealerCode = g.Key,
                            SMCode = s.SalesManCode,
                            SMName = s.SalesManName,
                            SMGender = s.Gender,
                            SMDateOfBirth = s.DateOfBirth,
                            SMPhoneNo = s.Phone,
                            SMEmail = s.Email,
                            SMAddress = s.Address,
                            ProvinceCode = s.ProvinceCode,
                            QualificationCode = s.QualificationCode,
                            SMSpecialized = s.Specialized,
                            SMStartDate = s.StartDate,
                            SMEndDate = s.EndDate,
                            DepartmentCode = s.DepartmentCode,
                            SMPosition = s.Position,
                            SMType = s.SalesType,
                            CertificateCode = effEndCert != null ? s.CertificateCode : (string.IsNullOrWhiteSpace(s.CertificateCode) ? null : "NONE"),
                            EffEndCertificate = effEndCert,
                            DaysOfService = curDays + oldDays,
                            ListDealerHyundai = string.IsNullOrEmpty(dlrHistList) ? null : dlrHistList,
                            SMFlagActive = s.Status,
                            SMStatus = s.SMStatus,
                            SMHyundaiCode = s.SMHyundaiCode,
                            IdentityCardNo = s.IdentityCardNo,
                            LogLUDateTime = now,
                            LogLUBy = who
                        });
                        snapCount++;
                    }
                }

                await db.SaveChangesAsync();
                await tx.CommitAsync();
                return Results.Ok(new { hrMonth = hrMonth.ToString("yyyy-MM"), dealers = byDealer.Count, snapshots = snapCount });
            }
            catch
            {
                await tx.RollbackAsync();
                db.ChangeTracker.Clear();
                throw;
            }
        }).RequireAuthorization();

        return app;
    }
}

public record SalesDms40CancelHtcBatchDto(List<string>? CancelMinutesNos, string? FileName = null, string? FilePath = null, string? Remark = null, List<SalesCancelMinutesSignedFileDto>? SignedFiles = null);
public record SalesDms40CancelHtcActionDto(string? CancelMinutesNo, string? Remark = null);
public record SalesNewCancelRetailCarDto(string? DlrContractNo, string? CtrCarId, string? CtrCTDNo, string? Remark = null);
public record SalesNewCancelRetailContractDto(string? ContractCNo, string? DealerCode, string? Remark = null, List<SalesNewCancelRetailCarDto>? Cars = null);
public record SalesNewDocReqTcgCarDto(string? Vin, string? CarId = null, string? DealerCode = null, string? Remark = null);
public record SalesNewDocReqTcgDto(string? DRListCode, string? Remark = null, List<SalesNewDocReqTcgCarDto>? Cars = null);
public record SalesBusinessPlanLineDto(
    string? ModelCode,
    decimal Rtl_TotalQtyDeal = 0, decimal Rtl_QtyM1 = 0, decimal Rtl_QtyM2 = 0, decimal Rtl_QtyM3 = 0, decimal Rtl_QtyM4 = 0,
    decimal Rtl_QtyM5 = 0, decimal Rtl_QtyM6 = 0, decimal Rtl_QtyM7 = 0, decimal Rtl_QtyM8 = 0, decimal Rtl_QtyM9 = 0,
    decimal Rtl_QtyM10 = 0, decimal Rtl_QtyM11 = 0, decimal Rtl_QtyM12 = 0,
    decimal Ord_QtyM1 = 0, decimal Ord_QtyM2 = 0, decimal Ord_QtyM3 = 0, decimal Ord_QtyM4 = 0, decimal Ord_QtyM5 = 0,
    decimal Ord_QtyM6 = 0, decimal Ord_QtyM7 = 0, decimal Ord_QtyM8 = 0, decimal Ord_QtyM9 = 0, decimal Ord_QtyM10 = 0,
    decimal Ord_QtyM11 = 0, decimal Ord_QtyM12 = 0,
    decimal BO_TotalQtyBO = 0, decimal BO_QtyM1 = 0, decimal BO_QtyM2 = 0, decimal BO_QtyM3 = 0, decimal BO_QtyM4 = 0,
    decimal BO_QtyM5 = 0, decimal BO_QtyM6 = 0, decimal BO_QtyM7 = 0, decimal BO_QtyM8 = 0, decimal BO_QtyM9 = 0,
    decimal BO_QtyM10 = 0, decimal BO_QtyM11 = 0, decimal BO_QtyM12 = 0);
public record SalesCreateBusinessPlanDto(string? BusinessPlanCode, string? DealerCode, int? YearPlan, bool? EnforceFlagBusinessPlan = true, List<SalesBusinessPlanLineDto>? Lines = null);
public record SalesCloseMonthDto(string? HRMonth, string? DealerCode = null);
